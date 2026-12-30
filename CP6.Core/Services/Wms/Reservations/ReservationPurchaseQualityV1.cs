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
    private HashSet<Guid> pools = [];
    private StockIqcRestrictionsV1? source;
    internal StockIqcUseV1? Participant { get; private set; }
    internal IqcInspectionOwnerV1.ReservationBatch? Batch { get; private set; }
    internal bool Active => inspected is { Count: > 0 };
    internal bool Inspected(Guid root) => inspected?.Contains(root) == true;
    private static OrderPriceCorrectionException Unknown() => new("STOCK_RESTRICTION_COVERAGE_UNKNOWN", 409);

    internal async Task Hold(RsvRequest request, StockReservationPoolV1 pool, CancellationToken ct,
        RsvPreparation? preparation = null, StockPostingSourceCutV1? address = null)
    {
        var roots = pool.Members.SelectMany(m => m.Roots).Distinct().ToArray();
        if (roots.Length == 0) return;
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var pending = await StockQuantityControlV1.PendingPurchaseRoots(db, cut)
            .Where(id => roots.Contains(id)).Distinct().ToArrayAsync(ct);
        if (inspected != null)
        {
            if (!inspected.SetEquals(pending)) throw Unknown();
            return;
        }
        inspected = pending.ToHashSet();
        if (!Active) return;
        pools = pool.Members.Where(m => m.Roots.Any(Inspected)).Select(m => m.RowId).ToHashSet();
        Participant = resolve?.Invoke();
        source = request.Mode == "REAL" ? Participant?.ReservationSource(db, request.Environment) : null;
        if (step == "reservation") return;
        if (source == null || Participant == null) throw Unknown();
        var input = request.Source;
        var use = new ReturnStockUseV1("RESERVE", input.Dimensions.OriginPurposeRef, input.DemandRef,
            input.Dimensions.TechnicalIdentity.RevisionRef);
        try
        {
            Batch = await Participant.HoldReservation(reader, pending, use, address, preparation?.Command,
                preparation?.Plan.Spans ?? [], ct);
        }
        catch (OrderPriceCorrectionException e) when (step == "plan" && e.Message == "IQC_CYCLE_EXPIRED")
        {
            throw Unknown();
        }
    }

    public async Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context context, OperationsAccessV1 actor,
        StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
    {
        if (!ReferenceEquals(db, context) || !ReferenceEquals(reader, actor)) throw RsvRules.Hidden();
        if (!pools.Contains(question.PoolId)) return await original.ReadAsync(db, reader, question, cut, ct);
        if (source == null) return [];
        return Batch == null ? await source.ReadAsync(db, reader, question, cut, ct)
            : await source.ReadCoverage(db, reader, question, cut, Batch, ct);
    }
}
