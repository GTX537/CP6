using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

internal static partial class StockSourceFactsV1
{
    internal const int Limit = 20_000;
    private const string PendingBookUnproven = "STOCK_BOOK_PENDING_UNPROVEN";
    internal sealed record Dataset(StockSourceFactV1[] Facts, StockSourcePoolFrontierV1[] Frontier,
        string? Gap, Guid[] DisclosurePools, Guid[] DisclosureMovements, StockNativeSourceHeadV1[] DisclosureSources);
    private sealed record MovementRow(Guid PoolId, Guid Id, long Sequence, byte[] RowVersion, Guid OriginalId,
        string OriginalOwner, string Producer, string ExecutionKey, string WriteKind, string ResultDigest,
        string DimensionDigest, string? LineKey, int? Ordinal, string? LegKind, decimal? Quantity, string? UnitDigest,
        DateTime TransactionAt, decimal? Price, bool Physical, string? OppositeKind, decimal? OppositeQuantity,
        long? Ticks, string? PriorOwner, Guid? PriorId, string? PriorLine, long? PriorTicks);
    private sealed record RootRow(Guid RootId, Guid OriginalId, string OriginalOwner, string LineKey, byte[] Dimensions, byte[] Source);
    private sealed record RelatedMovement(Guid Id, Guid PoolId);
    private sealed record ClaimPool(Guid ClaimId, Guid PoolId);
    private sealed record MovementRange(Guid MovementId, int Ordinal, Guid RootId, decimal Start, decimal End, string Account);

    internal static async Task<Dataset> Read(CP6Context db, OperationsAccessV1 reader,
        StockCommittedCutV1 cut, StockCommittedCutV1.PoolRow[] pools, StockSourceCutRequestV1 request,
        IStockRestrictionCutSourceV1? provider, bool allowUnexplainedBook, CancellationToken ct)
    {
        var snapshot = cut.For(db);
        var movements = await ReadMovements(db, request.PoolIds, snapshot, reader.PriceReadable, ct);
        if (movements.Length > Limit) return Gap(request.PoolIds, "STOCK_SOURCE_LIMIT");
        var legacy = pools.SelectMany(pool => pool.UnexplainedMovements ?? []).Take(Limit + 1).ToArray();
        if (legacy.Length > Limit) return Gap(request.PoolIds, "STOCK_SOURCE_LIMIT");
        var originals = movements.Select(m => (m.OriginalOwner, m.OriginalId)).Distinct().ToArray();
        var originalOwners = originals.Select(m => m.OriginalOwner).ToArray();
        var originalIds = originals.Select(m => m.OriginalId).ToArray();
        var related = await db.Database.SqlQuery<RelatedMovement>($"""
            SELECT w.movement_id AS "Id",w.pool_id AS "PoolId"
            FROM cp6_stock_posting_v1.pool_writes w
            LEFT JOIN cp6_stock_posting_v1.legs l ON (l.tenant_id,l.movement_id)=(w.tenant_id,w.movement_id)
            JOIN cp6_stock_posting_v1.executions e ON (e.tenant_id,e.terminal_id)=(w.tenant_id,w.original_id)
              AND e.terminal_owner=CASE WHEN w.owner='WMS_DISPOSITION' THEN l.terminal_owner ELSE w.owner END
            JOIN unnest({originalOwners},{originalIds}) o(owner,original_id)
              ON (o.owner,o.original_id)=(e.terminal_owner,e.terminal_id)
            WHERE w.tenant_id={db.CurrentTenantId}
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            """).Take(Limit + 1).ToArrayAsync(ct);
        if (related.Length > Limit) return Gap(request.PoolIds, "STOCK_SOURCE_LIMIT");

        var movementIds = movements.Select(m => m.Id).ToArray();
        var ranges = await db.Database.SqlQuery<MovementRange>($"""
            SELECT l.movement_id AS "MovementId",r.ordinal AS "Ordinal",r.root_id AS "RootId",r.range_from AS "Start",
              r.range_to AS "End",r.account_digest AS "Account"
            FROM cp6_stock_posting_v1.root_legs r
            JOIN cp6_stock_posting_v1.legs l USING (tenant_id,terminal_owner,terminal_id,line_key)
            WHERE r.tenant_id={db.CurrentTenantId} AND l.movement_id=ANY({movementIds})
            """).Take(Limit + 1).ToArrayAsync(ct);
        if (ranges.Length > Limit) return Gap(request.PoolIds, "STOCK_SOURCE_LIMIT");
        var rangesByMovement = ranges.ToLookup(r => r.MovementId);
        var movementsByPool = movements.Select(m => Explain(db.CurrentTenantId, m, rangesByMovement[m.Id]))
            .ToLookup(m => m.Row.PoolId);
        var restating = request.Evaluation != "CURRENT";
        var claims = restating ? [] : await ReadClaimIds(db, request.PoolIds, snapshot, ct);
        if (claims.Length > Limit) return Gap(request.PoolIds, "STOCK_SOURCE_LIMIT");
        var disclosurePools = request.PoolIds.Concat(related.Select(m => m.PoolId)).ToHashSet();
        var disclosureMovements = movementIds.Concat(related.Select(m => m.Id)).Concat(legacy)
            .Distinct().Order().ToArray();
        var facts = new List<StockSourceFactV1>();
        var sources = new List<StockNativeSourceHeadV1>();
        var frontiers = new List<StockSourcePoolFrontierV1>();
        string? gap = null;

        foreach (var pool in pools.OrderBy(p => p.Id))
        {
            var originalMovements = movementsByPool[pool.Id].OrderBy(m => m.Row.Sequence).ToArray();
            var last = originalMovements.LastOrDefault()?.Row;
            frontiers.Add(new(pool.Id, last?.Sequence.ToString(CultureInfo.InvariantCulture), last?.Id,
                last is null ? null : Convert.ToBase64String(last.RowVersion)));

            // 知识向量先于业务日期筛选。即使最新流水在业务日之后，仍必须保留它的原生水位。
            if (request.Evaluation == "PLANNED")
            {
                const string planningGap = "STOCK_EFFECTIVE_CUT_UNPROVEN";
                facts.Add(new(pool.Id, "POOL", Pool: PoolFact(pool, null, "UNKNOWN",
                    StockAvailabilityProjectionV1.Unknown(pool.Id, planningGap))));
                gap ??= planningGap;
                continue;
            }
            if (restating)
            {
                var reason = await Restate(db, cut, pool, originalMovements, request.EffectiveAt!.Value, facts, ct);
                gap ??= reason;
                continue;
            }

            var use = request.RequestedUse;
            var question = new StockAvailabilityQuestionV1(pool.Id, use?.Action ?? "", use?.PurposeRef.Id ?? "", use);
            var pendingWithoutUndo = pool.PendingVersion && !pool.HasStagedWrite;
            var inspection = pendingWithoutUndo
                ? new StockAvailabilityFactsV1(StockAvailabilityProjectionV1.Unknown(pool.Id, PendingBookUnproven), [], [])
                : await StockAvailabilityProjectionV1.Inspect(db, reader, question,
                    new(cut, pool.Physical, pool.Allocated), use is null ? null : provider, ct);
            var availability = inspection.Availability;
            var coverage = inspection.Restrictions;
            if (use is null)
                availability = new(pool.Id, "NOT_EVALUATED", null, null, null, null, null, null, "STOCK_USE_REQUIRED");
            else if (availability.Status == "COMPLETE" &&
                coverage.Any(c => c.NativeHead is not { } head || head.NativeRef != c.CompleteSource || !Valid(head)))
                availability = StockAvailabilityProjectionV1.Unknown(pool.Id, "STOCK_NATIVE_SOURCE_HEAD_UNPROVEN");

            var rootIds = inspection.Slices.Select(s => s.Span.RootId)
                .Concat(originalMovements.SelectMany(m => m.Native.RootRanges).Select(r => r.RootId))
                .Distinct().Order().ToArray();
            var roots = await ReadRoots(db, rootIds, snapshot, ct);
            var units = roots.Select(root => root.Dimensions.BaseUomRef).Distinct().ToArray();
            var unexplained = pool.UnexplainedMovements is { Length: > 0 } || originalMovements.Any(m => !m.Balanced);
            if (roots.Length != rootIds.Length || last is null || units.Length > 1 || unexplained)
                availability = StockAvailabilityProjectionV1.Unknown(pool.Id, "STOCK_NATIVE_HISTORY_UNPROVEN");
            // 旧账面余额与原生区间不一致时，仅披露已证实原件，不能把兼容余额作为完整数量。
            var bookProven = !pendingWithoutUndo && last is not null && !unexplained && roots.Length == rootIds.Length && units.Length <= 1 &&
                inspection.Availability.Reason is not
                ("STOCK_POOL_COVERAGE_UNKNOWN" or "STOCK_ROOT_POSITION_MISMATCH" or "STOCK_CLAIM_LEDGER_MISMATCH");
            var bookCoverage = bookProven ? "COMPLETE" : allowUnexplainedBook ? "UNEXPLAINED" : "UNKNOWN";
            if (pool.PendingVersion && !bookProven)
            {
                bookCoverage = "UNKNOWN";
                availability = StockAvailabilityProjectionV1.Unknown(pool.Id, PendingBookUnproven);
            }
            gap ??= availability.Status == "COMPLETE" ? null : availability.Reason;
            facts.Add(new(pool.Id, "POOL", Pool: PoolFact(pool, units.Length == 1 ? units[0] : null, bookCoverage,
                availability)));
            facts.AddRange(roots.Select(root => new StockSourceFactV1(pool.Id, "ROOT", Root: root)));
            facts.AddRange(inspection.Slices.Select(slice => new StockSourceFactV1(pool.Id, "SLICE", Slice: slice)));
            foreach (var movement in originalMovements)
                movement.AppendTo(facts);
            if (availability.Status != "COMPLETE") continue;
            foreach (var item in coverage.OrderBy(c => c.Kind))
            {
                var head = item.NativeHead!;
                sources.Add(head);
                var spans = item.Blocked.OrderBy(s => s.RootId).ThenBy(s => StockRmaPostingV1.Number(s.From))
                    .ThenBy(s => StockRmaPostingV1.Number(s.To)).ToArray();
                facts.Add(new(pool.Id, "RESTRICTION", Restriction: new(item.Kind.ToString(), head, spans)));
            }
        }

        foreach (var claim in claims.GroupBy(c => c.ClaimId).OrderBy(c => c.Key))
        {
            var affected = await StockClaimBalanceV1.AffectedPools(db, claim.Key, cut, ct);
            disclosurePools.UnionWith(affected);
            var revision = await StockQuantityControlV1.CurrentRevision(db, claim.Key, ct, cut);
            var balance = await StockClaimBalanceV1.Read(db, claim.Key, cut, ct);
            if (revision == 0 || balance is null || affected.Length == 0)
            {
                gap ??= "STOCK_CLAIM_LEDGER_MISMATCH";
                continue;
            }
            var position = claim.Min(c => c.PoolId);
            facts.Add(new(position, "CLAIM", Claim: new(claim.Key, revision.ToString(CultureInfo.InvariantCulture),
                Text(balance.Granted), Text(balance.Unbacked), Text(balance.ReservedUnallocated), Text(balance.AllocatedUnpicked),
                Text(balance.PickedNotIssued), Text(balance.ConsumedNet), Text(balance.ReleasedNet))));
        }
        if (facts.Count > Limit) return Gap(request.PoolIds, "STOCK_SOURCE_LIMIT");
        if (gap is not null)
        {
            // 聚合量依赖完整的根、Claim 和限制。任何一轴有缺口时，保留原事实，撤下可用量。
            for (var i = 0; i < facts.Count; i++)
            {
                var fact = facts[i];
                if (fact.Pool is { Availability.Status: "COMPLETE" } pool)
                    facts[i] = fact with { Pool = pool with { Availability = StockAvailabilityProjectionV1.Unknown(fact.PoolId, gap) } };
            }
        }

        return new(facts.ToArray(), frontiers.ToArray(), gap, disclosurePools.Order().ToArray(), disclosureMovements,
            sources.Distinct().ToArray());
    }

    private static Dataset Gap(Guid[] pools, string reason) => new([], [], reason, pools, [], []);
    private static string Text(decimal value) => value.ToString("0.00000000", CultureInfo.InvariantCulture);
    private static StockSourcePoolV1 PoolFact(StockCommittedCutV1.PoolRow pool, ReturnStockCodeV1? unit,
        string bookCoverage, StockAvailabilityV1 availability) =>
        new(pool.Warehouse, pool.Location, pool.Product, pool.Lot, pool.OwnerType, pool.OwnerCode, unit?.Id ?? pool.Unit,
            unit, bookCoverage == "UNKNOWN" ? null : Text(pool.Physical), bookCoverage == "UNKNOWN" ? null : Text(pool.Allocated),
            bookCoverage, availability);

    private static bool Valid(StockNativeSourceHeadV1 source) =>
        !string.IsNullOrWhiteSpace(source.Schema) && !string.IsNullOrWhiteSpace(source.DigestDomain) &&
        !string.IsNullOrWhiteSpace(source.Stream) && !string.IsNullOrWhiteSpace(source.Frontier);

    private static Task<MovementRow[]> ReadMovements(CP6Context db, Guid[] pools, string snapshot, bool priceReadable, CancellationToken ct) =>
        db.Database.SqlQuery<MovementRow>($"""
            SELECT w.pool_id AS "PoolId",t."Id" AS "Id",s.sequence AS "Sequence",w.row_version AS "RowVersion",
                e.terminal_id AS "OriginalId",e.terminal_owner AS "OriginalOwner",e.producer AS "Producer",
                e.execution_key AS "ExecutionKey",e.write_kind AS "WriteKind",e.result_digest AS "ResultDigest",
                w.dimension_digest AS "DimensionDigest",l.line_key AS "LineKey",l.ordinal AS "Ordinal",
                l.kind AS "LegKind",l.delta AS "Quantity",l.unit_digest AS "UnitDigest",t."TxnDateTime" AS "TransactionAt",
                CASE WHEN {priceReadable} THEN t."UnitPrice" END AS "Price",t."TxnType" NOT IN ('RSV','UNRSV') AS "Physical",
                other.kind AS "OppositeKind", other.delta AS "OppositeQuantity", f.effective_utc_ticks AS "Ticks",
                f.reverses_owner AS "PriorOwner", f.reverses_id AS "PriorId", f.reverses_line_key AS "PriorLine",
                prior.effective_utc_ticks AS "PriorTicks"
            FROM cp6_stock_posting_v1.pool_writes w
            LEFT JOIN cp6_stock_posting_v1.legs l ON (l.tenant_id,l.movement_id,l.terminal_id)=(w.tenant_id,w.movement_id,w.original_id)
            JOIN cp6_stock_posting_v1.executions e ON (e.tenant_id,e.terminal_id)=(w.tenant_id,w.original_id)
              AND e.terminal_owner=CASE WHEN w.owner='WMS_DISPOSITION' THEN l.terminal_owner ELSE w.owner END
            JOIN cp6_stock_return_v1.movement_sequences s ON (s.tenant_id,s.pool_id,s.movement_id)=(w.tenant_id,w.pool_id,w.movement_id)
            JOIN public."T_StockTransaction" t ON (t."TenantId",t."Id")=(w.tenant_id,w.movement_id)
            LEFT JOIN cp6_stock_posting_v1.legs other ON
              (other.tenant_id,other.terminal_owner,other.terminal_id,other.line_key,other.ordinal)=
              (l.tenant_id,e.terminal_owner,l.terminal_id,l.line_key,l.opposite)
            LEFT JOIN cp6_stock_posting_v1.line_effects f ON (f.tenant_id,f.terminal_owner,f.terminal_id,f.line_key)=
              (l.tenant_id,e.terminal_owner,l.terminal_id,l.line_key)
              AND f.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(f.writer_xid,{snapshot}::pg_snapshot)
            LEFT JOIN cp6_stock_posting_v1.line_effects prior ON
              (prior.tenant_id,prior.terminal_owner,prior.terminal_id,prior.line_key)=
              (f.tenant_id,f.reverses_owner,f.reverses_id,f.reverses_line_key)
              AND prior.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(prior.writer_xid,{snapshot}::pg_snapshot)
            WHERE w.tenant_id={db.CurrentTenantId} AND w.pool_id=ANY({pools})
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            """).Take(Limit + 1).ToArrayAsync(ct);

    private static Task<ClaimPool[]> ReadClaimIds(CP6Context db, Guid[] pools, string snapshot, CancellationToken ct) =>
        db.Database.SqlQuery<ClaimPool>($"""
            SELECT DISTINCT a.subject_id AS "ClaimId",(p.value->>'poolId')::uuid AS "PoolId"
            FROM cp6_stock_posting_v1.action_results a
            JOIN cp6_stock_posting_v1.executions e USING (tenant_id,terminal_owner,terminal_id)
            CROSS JOIN LATERAL jsonb_array_elements(convert_from(a.body,'UTF8')::jsonb->'pools') p(value)
            WHERE a.tenant_id={db.CurrentTenantId} AND starts_with(e.write_kind,'CLAIM_')
              AND (p.value->>'poolId')::uuid=ANY({pools})
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            """).Take(Limit + 1).ToArrayAsync(ct);

    private static async Task<StockSourceRootV1[]> ReadRoots(CP6Context db, Guid[] roots, string snapshot, CancellationToken ct)
    {
        if (roots.Length == 0) return [];
        var rows = await db.Database.SqlQuery<RootRow>($"""
            SELECT r.root_id AS "RootId",r.terminal_id AS "OriginalId",r.terminal_owner AS "OriginalOwner",
                r.line_key AS "LineKey",r.dimensions AS "Dimensions",r.source_basis AS "Source"
            FROM cp6_stock_posting_v1.root_identities r
            JOIN cp6_stock_posting_v1.executions e USING (tenant_id,terminal_owner,terminal_id)
            WHERE r.tenant_id={db.CurrentTenantId} AND r.root_id=ANY({roots})
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            ORDER BY r.root_id
            """).ToArrayAsync(ct);
        return rows.Select(r => new StockSourceRootV1(r.RootId,
            JsonSerializer.Deserialize<ReturnStockDimensionsV1>(r.Dimensions, RmaFormalStoreV1.Json)!,
            JsonSerializer.Deserialize<FulfilmentRefV1>(r.Source, RmaFormalStoreV1.Json)!, r.OriginalId, r.OriginalOwner, r.LineKey)).ToArray();
    }
}
