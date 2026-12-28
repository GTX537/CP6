using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Wms;
using static CP6.Core.Services.Wms.StockKernel.StockDirectMoveValuesV1;

namespace CP6.Core.Services.Wms.StockKernel;

// 仅核库存原生限制。切点随外层事务和本次持锁代次失效，不能独立证明其他 Owner 已准入。
internal sealed class StockMoveRestrictionsV1
{
    private readonly CP6Context db;
    private readonly Guid[] roots;
    private readonly Guid[] claims;
    private readonly Func<CancellationToken, Task> requireLocks;
    internal StockCommittedCutV1 Committed { get; }
    internal StockCommittedCutV1.PoolRow[] Pools { get; }

    private StockMoveRestrictionsV1(CP6Context db, Guid[] roots, Guid[] claims, Func<CancellationToken, Task> requireLocks,
        StockCommittedCutV1 committed, StockCommittedCutV1.PoolRow[] pools)
        => (this.db, this.roots, this.claims, this.requireLocks, Committed, Pools) =
            (db, roots, claims, requireLocks, committed, pools);

    internal static async Task<StockMoveRestrictionsV1> Capture(CP6Context db, IQueryable<Stock> readable, Guid[] pools,
        Guid[] roots, Guid[] claims, Func<CancellationToken, Task> requireLocks, CancellationToken ct)
    {
        // 500 行，每行最多两个实际地点。只读已有池，空目标的可新建性由地点准入另证。
        var ids = pools.Distinct().Order().ToArray();
        if (ids.Length > 1000) throw StockMoveLockPlanV1.TooLarge();
        if (ids.Contains(Guid.Empty)) throw StockBirthDisclosureV1.Hidden();
        if (ids.Length == 0)
            return new(db, roots, claims, requireLocks, await StockCommittedCutV1.Capture(db, ct), []);
        var (cut, rows) = await StockCommittedCutV1.CapturePools(db,
            readable.Where(s => s.TenantId == db.CurrentTenantId && !s.IsDeleted), ids, ct, includeHistory: true);
        if (cut == null || !ids.SequenceEqual(rows.Select(row => row.Id).Order())) throw StockBirthDisclosureV1.Hidden();
        if (rows.Any(row => row.PendingVersion || row.HasStagedWrite || row.UnexplainedMovements is not { Length: 0 }))
            throw Error("STOCK_POOL_VERSION_CONFLICT");
        return new(db, roots, claims, requireLocks, cut, rows.OrderBy(row => row.Id).ToArray());
    }

    internal async Task Check((StockPostingLineEffectV1 Effect, StockPostingClaimV1[] Claims)[] lines, CancellationToken ct)
    {
        await requireLocks(ct);
        if (lines.Length > 500 || lines.Sum(l => (long)l.Effect.Spans.Length) > 2000)
            throw StockMoveLockPlanV1.TooLarge();
        var spans = lines.SelectMany(l => l.Effect.Spans).ToLookup(s => s.RootId);
        if (lines.Any(l => l.Effect.Spans.Length == 0) ||
            !roots.SequenceEqual(spans.Select(g => g.Key).Order()) ||
            !claims.SequenceEqual(lines.SelectMany(l => l.Claims).Select(c => c.ClaimId).Distinct().Order()))
            throw StockProfileRegistryV1.Unproven();

        // 同一根可以跨行、跨池，但同一个半开区间只能归属一次。
        if (spans.Any(Overlaps)) throw Error("STOCK_ROOT_POSITION_MISMATCH");
        foreach (var (effect, retained) in lines)
        {
            if (retained.DistinctBy(c => (c.ClaimId, c.BindingId)).Count() != retained.Length ||
                retained.SelectMany(c => c.Spans).GroupBy(s => s.RootId).Any(Overlaps) ||
                retained.Any(c => c.BindingId == Guid.Empty || c.State is not ("RESERVED" or "ALLOCATED" or "PICKED") ||
                    c.Spans.Length == 0 || c.Spans.Any(s =>
                        !effect.Spans.Any(r => r.RootId == s.RootId && Number(r.From) <= Number(s.From) &&
                            Number(r.To) >= Number(s.To)))))
                throw Error("STOCK_CLAIM_BINDING_MISMATCH");
            await StockControlRangesV1.CheckPosting(db, effect, retained, ct, Committed);
        }
    }

    private static bool Overlaps(IEnumerable<ReturnStockSpanV1> spans)
    {
        var end = System.Numerics.BigInteger.Zero;
        foreach (var (from, to) in spans.Select(s => (From: Number(s.From), To: Number(s.To))).OrderBy(s => s.From))
        {
            if (from < end || from >= to) return true;
            end = to;
        }
        return false;
    }
}
