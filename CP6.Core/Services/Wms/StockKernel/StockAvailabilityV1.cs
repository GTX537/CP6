using System.Numerics;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.StockKernel.StockDirectMoveValuesV1;

namespace CP6.Core.Services.Wms.StockKernel;

public sealed record StockAvailabilityV1(Guid PoolId, string Status, string? PhysicalQuantity, string? OpenBacked,
    string? EligibleBeforeClaims, string? BlockedUnion, string? Overlap, string? FreeForNewClaim, string? Reason);

internal enum StockRestrictionKindV1 { Quality, Recall, Stocktake, Technical, Location }

internal sealed record StockAvailabilityQuestionV1(Guid PoolId, string Action, string Purpose,
    StockRequestedUseV1? RequestedUse = null);

internal sealed record StockRestrictionCoverageV1(StockRestrictionKindV1 Kind, StockAvailabilityQuestionV1 Question,
    StockCommittedCutV1 Cut, FulfilmentRefV1? CompleteSource, ReturnStockSpanV1[] Blocked,
    StockNativeSourceHeadV1? NativeHead = null);

// 专业 Owner 在同一事务和切点列出完整范围。只给一笔总量、已收件或旧投影不能出具完整证明。
internal interface IStockRestrictionSourceV1
{
    Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 reader,
        StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct);
}

internal interface IStockRestrictionCutSourceV1 : IStockRestrictionSourceV1
{
    // 指定用途的当前授权与专业来源原件的披露权独立复核。
    Task<bool> CanUseAsync(CP6Context db, OperationsAccessV1 reader, StockRequestedUseV1 use, Guid[] poolIds,
        CancellationToken ct);

    Task<bool> CanDiscloseAsync(CP6Context db, OperationsAccessV1 reader, StockNativeSourceHeadV1 source,
        CancellationToken ct);
}

internal sealed record StockAvailabilityFactsV1(StockAvailabilityV1 Availability, StockSourceSliceV1[] Slices,
    StockRestrictionCoverageV1[] Restrictions);

internal static class StockAvailabilityProjectionV1
{
    private enum Coverage { Physical, Claim, Hold, Quality, Recall, Stocktake, Technical, Location }
    private sealed record Point(BigInteger At, Coverage Coverage, int Change);
    internal sealed record Located(Guid Pool, Guid Root, decimal Start, decimal End, long Balance, bool MissingTime);

    internal static StockAvailabilityV1 Unknown(Guid pool, string reason)
        => new(pool, "UNKNOWN", null, null, null, null, null, null, reason);

    internal static async Task<StockAvailabilityV1> Read(CP6Context db, OperationsAccessV1 reader,
        StockAvailabilityQuestionV1 question, StockCommittedCutV1.PoolAmounts book, IStockRestrictionSourceV1 provider,
        CancellationToken ct)
        => (await Inspect(db, reader, question, book, provider, ct, retainDetails: false)).Availability;

    internal static async Task<StockAvailabilityFactsV1> Inspect(CP6Context db, OperationsAccessV1 reader,
        StockAvailabilityQuestionV1 question, StockCommittedCutV1.PoolAmounts book, IStockRestrictionSourceV1? provider,
        CancellationToken ct, bool retainDetails = true)
    {
        if (!reader.OwnsContext(db)) throw RmaFormalStoreV1.Error("NATIVE_QUANTITY_UOW_REQUIRED", 503);
        StockAvailabilityFactsV1 Unproven(string reason) => new(Unknown(question.PoolId, reason), [], []);
        var cut = book.Cut;
        var positions = await Physical(db, question.PoolId, cut, ct);
        if (positions.Any(p => p.Balance != 1)) return Unproven("STOCK_ROOT_POSITION_MISMATCH");
        var physical = positions.Where(p => p.Pool == question.PoolId)
            .Select(p => new ReturnStockSpanV1(p.Root, RmaRangeSetV1.Text(p.Start), RmaRangeSetV1.Text(p.End))).ToArray();
        var otherLocations = positions.Where(p => p.Pool != question.PoolId);
        if (otherLocations.Any(p => physical.Any(s => s.RootId == p.Root &&
            StockRmaPostingV1.Number(s.From) < p.End && StockRmaPostingV1.Number(s.To) > p.Start)))
            return Unproven("STOCK_ROOT_POSITION_MISMATCH");
        var claimed = new List<ReturnStockSpanV1>();
        var held = new List<ReturnStockSpanV1>();
        var detail = new List<StockSourceSliceV1>();
        foreach (var range in physical)
        {
            StockControlSliceV1[] slices;
            try { slices = await StockControlRangesV1.Read(db, range, ct, cut); }
            catch (OrderPriceCorrectionException error) when (error.Message == "STOCK_CLAIM_LEDGER_MISMATCH")
            { return Unproven("STOCK_CLAIM_LEDGER_MISMATCH"); }
            foreach (var slice in slices)
            {
                var claimCount = slice.Current.Count(c => c.State != "HOLD");
                if (claimCount > 1) return Unproven("STOCK_CLAIM_LEDGER_MISMATCH");
                var span = new ReturnStockSpanV1(range.RootId, RmaRangeSetV1.Text(slice.Start), RmaRangeSetV1.Text(slice.End));
                if (claimCount == 1) claimed.Add(span);
                if (slice.Current.Any(c => c.State == "HOLD")) held.Add(span);
                if (retainDetails)
                    detail.Add(new(span, slice.Current.OrderBy(c => c.Subject).ThenBy(c => c.Binding)
                        .ThenBy(c => c.State, StringComparer.Ordinal).Select(c => new StockSourceControlV1(c.Subject, c.Binding, c.State)).ToArray()));
            }
        }
        // 兼容投影缺根、仍显示已消费的 Claim，或含未经解释的旧写者时，不能用于推断可用量。
        if (book.Physical < 0 || book.Allocated < 0 ||
            Measure(physical) != Number(RmaRangeSetV1.Text(book.Physical), total: true) ||
            Measure(claimed) != Number(RmaRangeSetV1.Text(book.Allocated), total: true))
            return Unproven("STOCK_POOL_COVERAGE_UNKNOWN");

        var coverage = provider is null ? [] : await provider.ReadAsync(db, reader, question, cut, ct);
        var availability = Project(question, cut, physical, claimed, held, coverage);
        return new(availability, detail.OrderBy(s => s.Span.RootId)
            .ThenBy(s => StockRmaPostingV1.Number(s.Span.From)).ToArray(),
            availability.Status == "COMPLETE" ? coverage : []);
    }

    internal static Task<Located[]> Physical(CP6Context db, Guid pool, StockCommittedCutV1 cut, CancellationToken ct,
        long? through = null)
    {
        var snapshot = cut.For(db);
        return db.Database.SqlQuery<Located>($"""
            WITH target_roots AS (
              SELECT DISTINCT r.root_id
              FROM cp6_stock_posting_v1.pool_writes w
              JOIN cp6_stock_posting_v1.legs l USING(tenant_id,movement_id)
              JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
              JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
              WHERE w.tenant_id={db.CurrentTenantId} AND w.pool_id={pool}
                AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            ), edges AS (
              SELECT w.pool_id,r.root_id,p.coordinate,sum(p.change) AS step,
                bool_or({through}::bigint IS NOT NULL AND f.effective_utc_ticks IS NULL) AS missing
              FROM target_roots t
              JOIN cp6_stock_posting_v1.root_legs r USING(root_id)
              JOIN cp6_stock_posting_v1.legs l USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
              JOIN cp6_stock_posting_v1.pool_writes w USING(tenant_id,movement_id)
              JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
              LEFT JOIN cp6_stock_posting_v1.line_effects f ON {through}::bigint IS NOT NULL
                AND (f.tenant_id,f.terminal_owner,f.terminal_id,f.line_key)=(r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key)
                AND f.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(f.writer_xid,{snapshot}::pg_snapshot)
              CROSS JOIN LATERAL (VALUES
                (r.range_from, CASE WHEN r.ordinal=0 THEN -1 ELSE 1 END),
                (r.range_to, CASE WHEN r.ordinal=0 THEN 1 ELSE -1 END)) p(coordinate,change)
              WHERE r.tenant_id={db.CurrentTenantId}
                AND (f.effective_utc_ticks IS NULL OR f.effective_utc_ticks<={through}::bigint)
                AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
              GROUP BY w.pool_id,r.root_id,p.coordinate
            ), segments AS (
              SELECT pool_id,root_id,coordinate,lead(coordinate) OVER w AS next_coordinate,sum(step) OVER w AS balance,
                bool_or(missing) OVER (PARTITION BY root_id) AS missing_time
              FROM edges WINDOW w AS (PARTITION BY pool_id,root_id ORDER BY coordinate)
            )
            SELECT pool_id AS "Pool",root_id AS "Root",coordinate AS "Start",next_coordinate AS "End",balance::bigint AS "Balance",missing_time AS "MissingTime"
            FROM segments WHERE (balance<>0 OR missing_time) AND next_coordinate IS NOT NULL
            """).ToArrayAsync(ct);
    }

    private static BigInteger Measure(IEnumerable<ReturnStockSpanV1> spans)
        => spans.Aggregate(BigInteger.Zero, (quantity, span) => quantity + Number(span.To) - Number(span.From));

    internal static StockAvailabilityV1 Project(StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut,
        ReturnStockSpanV1[] physical, IReadOnlyCollection<ReturnStockSpanV1> claimed,
        IReadOnlyCollection<ReturnStockSpanV1> held, StockRestrictionCoverageV1[] coverage)
    {
        if (coverage.Length != Enum.GetValues<StockRestrictionKindV1>().Length ||
            !coverage.Select(c => c.Kind).ToHashSet().SetEquals(Enum.GetValues<StockRestrictionKindV1>()) ||
            coverage.Any(c => c.Question != question || c.Cut != cut || c.CompleteSource is not { Digest.Length: 64 } proof ||
                string.IsNullOrWhiteSpace(proof.Owner) || string.IsNullOrWhiteSpace(proof.Id) ||
                string.IsNullOrWhiteSpace(proof.Version) || !proof.Digest.All(Uri.IsHexDigit)))
            return Unknown(question.PoolId, "STOCK_RESTRICTION_COVERAGE_UNKNOWN");

        var ranges = physical.Select(s => (Span: s, Coverage: Coverage.Physical))
            .Concat(claimed.Select(s => (Span: s, Coverage: Coverage.Claim)))
            .Concat(held.Select(s => (Span: s, Coverage: Coverage.Hold)))
            .Concat(coverage.SelectMany(c => c.Blocked.Select(s => (Span: s, Coverage: c.Kind switch
            {
                StockRestrictionKindV1.Quality => Coverage.Quality,
                StockRestrictionKindV1.Recall => Coverage.Recall,
                StockRestrictionKindV1.Stocktake => Coverage.Stocktake,
                StockRestrictionKindV1.Technical => Coverage.Technical,
                _ => Coverage.Location
            }))));
        BigInteger onHand = 0, open = 0, blocked = 0, restricted = 0, overlap = 0;
        foreach (var root in ranges.GroupBy(r => r.Span.RootId))
        {
            var events = new List<Point>();
            foreach (var (span, kind) in root)
            {
                var start = Number(span.From);
                var end = Number(span.To);
                if (root.Key == Guid.Empty || end <= start)
                    return Unknown(question.PoolId, "STOCK_ROOT_POSITION_MISMATCH");
                events.Add(new(start, kind, 1));
                events.Add(new(end, kind, -1));
            }
            var counts = new int[Enum.GetValues<Coverage>().Length];
            BigInteger previous = 0;
            foreach (var boundary in events.GroupBy(e => e.At).OrderBy(g => g.Key))
            {
                var size = boundary.Key - previous;
                var inPool = counts[(int)Coverage.Physical];
                var reserved = counts[(int)Coverage.Claim];
                var restrictions = counts.Skip((int)Coverage.Hold).Count(n => n > 0);
                if (size > 0)
                {
                    if (inPool > 1 || reserved > 1 || inPool == 0 && (reserved > 0 || restrictions > 0))
                        return Unknown(question.PoolId, "STOCK_POOL_COVERAGE_UNKNOWN");
                    if (inPool == 1)
                    {
                        onHand += size;
                        if (reserved == 1) open += size;
                        if (restrictions > 0) restricted += size;
                        if (reserved + restrictions > 0) blocked += size;
                        if (reserved + restrictions > 1) overlap += size;
                    }
                }
                foreach (var edge in boundary) counts[(int)edge.Coverage] += edge.Change;
                previous = boundary.Key;
            }
        }
        return new(question.PoolId, "COMPLETE", Text(onHand), Text(open), Text(onHand - restricted),
            Text(blocked), Text(overlap), Text(onHand - blocked), null);
    }
}
