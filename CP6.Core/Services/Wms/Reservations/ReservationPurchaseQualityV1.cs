using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.Reservations;

// 每次外层事务新建。仅在完整候选池确有采购待检根时解析请求中的质量参加者。
internal sealed class ReservationPurchaseQualityV1(CP6Context db, OperationsAccessV1 reader,
    IReservationAuthorityV1 original, Func<StockIqcUseV1?>? resolve, string step) : IStockRestrictionSourceV1
{
    private HashSet<Guid>? inspected;
    private readonly HashSet<Guid> pools = [];
    private readonly HashSet<Guid> mixed = [];
    private readonly HashSet<Guid> empty = [];
    private StockIqcRestrictionsV1? source;
    internal StockIqcUseV1? Participant { get; private set; }
    internal IqcInspectionOwnerV1.ReservationBatch? Batch { get; private set; }
    internal bool Active => inspected is { Count: > 0 };
    internal bool Inspected(Guid root) => inspected?.Contains(root) == true;
    internal bool PurchaseRow(Guid row) => pools.Contains(row) || empty.Contains(row);
    internal bool Mixed(Guid row) => mixed.Contains(row);
    internal bool Unproven(Guid root) => Batch == null || Batch.Unknown.ContainsKey(root);
    private static OrderPriceCorrectionException Unknown() => new("STOCK_RESTRICTION_COVERAGE_UNKNOWN", 409);

    // 单独冻结已披露的采购质量头。整行资格还含路由、位置和外部限制，不能用它推断质量变化。
    internal static RsvDependency? Inspection(StockReservationRowV1 row, StockRestrictionCoverageV1[] coverage)
    {
        var proof = coverage.SingleOrDefault(x => x.Kind == StockRestrictionKindV1.Quality);
        if (proof?.CompleteSource is not { Owner: StockIqcStoreV1.Consumer } reference ||
            !RsvRules.Ref(reference) || proof.NativeHead?.NativeRef != reference) return null;
        return new("IQC", row.RowId.ToString("D"), row.Revision, RsvRules.Hash("RSV-IQC-1",
            new { reference, proof.Blocked, proof.NativeHead }));
    }

    internal async Task<bool> ChangedSinceFreeze(RsvSource input, RsvPlan frozen, CancellationToken ct)
    {
        if (Batch == null) return false;
        var expected = frozen.Dependencies.Where(x => x.Kind == "IQC").ToDictionary(x => x.Key);
        if (expected.Count == 0) return false;
        var use = new StockRequestedUseV1("RESERVE", input.Dimensions.OriginPurposeRef, input.DemandRef,
            input.Dimensions.TechnicalIdentity.RevisionRef);
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var changed = false;
        foreach (var row in frozen.Pool.Members)
        {
            if (!expected.Remove(row.RowId.ToString("D"), out var prior)) continue;
            if (!pools.Contains(row.RowId)) return false;
            var question = new StockAvailabilityQuestionV1(row.RowId, use.Action, use.PurposeRef.Id, use);
            var actual = Inspection(row, await ReadAsync(db, reader, question, cut, ct));
            // 外部限制暂缺时没有可比较的原件，交回正常准入路径，不能登记终态。
            if (actual == null) return false;
            changed |= actual != prior;
        }
        return changed && expected.Count == 0;
    }

    internal async Task Hold(RsvRequest request, StockReservationPoolV1 pool, CancellationToken ct,
        RsvPreparation? preparation = null, StockPostingSourceCutV1? address = null)
    {
        if (inspected != null) return;
        var roots = pool.Members.SelectMany(m => m.Roots).Distinct().ToArray();
        inspected = [];
        if (roots.Length == 0) return;
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var pending = await StockQuantityControlV1.PendingPurchaseRoots(db, cut)
            .Where(id => roots.Contains(id)).ToHashSetAsync(ct);
        // 成员向量包含历史根，只有当前在本行的实物才参加采购准入。整池账实校验仍由 Inspect 执行。
        foreach (var member in pool.Members.Where(m => m.Roots.Any(pending.Contains)))
        {
            var positions = await StockAvailabilityProjectionV1.Physical(db, member.RowId, cut, ct);
            var live = positions.Where(x => x.Pool == member.RowId).Select(x => x.Root).ToHashSet();
            if (live.Count == 0) empty.Add(member.RowId);
            if (!live.Overlaps(pending)) continue;
            pools.Add(member.RowId);
            if (!live.IsSubsetOf(pending)) mixed.Add(member.RowId);
            inspected.UnionWith(live.Where(pending.Contains));
        }
        if (!Active) return;
        Participant = resolve?.Invoke();
        source = request.Mode == "REAL" ? Participant?.ReservationSource(db, request.Environment) : null;
        if (step == "reservation" || source == null || Participant == null) return;
        var input = request.Source;
        var use = new ReturnStockUseV1("RESERVE", input.Dimensions.OriginPurposeRef, input.DemandRef,
            input.Dimensions.TechnicalIdentity.RevisionRef);
        try
        {
            Batch = await Participant.HoldReservation(reader, inspected.Order().ToArray(), use, address, preparation?.Command,
                preparation?.Plan.Spans ?? [], ct);
        }
        catch (OrderPriceCorrectionException e) when (step == "plan" && e.Message == "IQC_CYCLE_EXPIRED")
        {
            throw Unknown();
        }
    }

    internal Task<StockRestrictionCoverageV1[]> Current(Guid root, StockAvailabilityQuestionV1 question,
        StockCommittedCutV1 cut, CancellationToken ct) =>
        !Inspected(root) ? original.ReadAsync(db, reader, question, cut, ct) :
        source == null ? Task.FromResult<StockRestrictionCoverageV1[]>([]) :
        source.ReadCoverage(db, reader, question, cut, null, ct, root);

    public async Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context context, OperationsAccessV1 actor,
        StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
    {
        if (!ReferenceEquals(db, context) || !ReferenceEquals(reader, actor)) throw RsvRules.Hidden();
        if (empty.Contains(question.PoolId)) return [];
        if (!pools.Contains(question.PoolId)) return await original.ReadAsync(db, reader, question, cut, ct);
        if (source == null) return [];
        if (Batch == null) throw Unknown();
        return await source.ReadCoverage(db, reader, question, cut, Batch, ct);
    }
}
