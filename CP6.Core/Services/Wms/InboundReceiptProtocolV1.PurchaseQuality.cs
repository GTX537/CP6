using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

internal sealed record InboundPurchaseInspectionSourceV1(
    Guid Receipt, FulfilmentRefV1 InboundRequest, string ReceiptNo, Guid StockOperation,
    Guid StockRoot, string StockQuantity, GoodsReceiptPolicyLeafV1 Basis);

internal sealed record PurchaseQualityNoticeOriginalV1(
    Guid Tenant, Guid Environment, IDbContextTransaction Transaction, Guid Receipt, Guid Part,
    ReturnStockWireSourceV1 Source, FulfilmentRefV1 Decision, byte[] Original);

internal interface IPurchaseQualityNoticeSourceV1
{
    Task<PurchaseQualityNoticeOriginalV1?> HoldReadableOriginalAsync(CP6Context context, OperationsAccessV1 reader,
        FulfilmentRefV1 decision, CancellationToken ct);
}

internal sealed record PurchaseQualityNoticeReceiptV1(Guid Receipt, Guid Part, FulfilmentRefV1 Decision, string Status);

public sealed partial class InboundReceiptProtocolV1
{
    private const string PurchaseNoticeContract = "WMS_IN/PURCHASE-QUALITY-NOTICE/1";

    internal async Task<GoodsReceiptProviderV1.ReassessmentSource> HoldReassessmentAsync(
        GoodsReceiptProviderV1.ReceiptAdmission held, IqcFrozenTaskV1 task, CancellationToken ct,
        StockKernel.StockPostingSourceCutV1? participant = null)
    {
        var reader = held.Reader;
        RequireAccess(reader);
        var request = await store.ByPurchase(held.Receipt, ct) ?? throw Hidden();
        if (request.SourceKind != "PURCHASE" || request.EnvironmentId != held.Lease.Snapshot.EnvironmentId ||
            request.EnvironmentId != task.Environment || task.Receipt != held.Receipt) throw Hidden();
        var plan = Fact(await Facts(request, ct), StockPlan)?.Read<InboundFrozenPlanV1>() ?? throw Hidden();
        var address = await held.Provider.LocateStockForAdmissionAsync(held, reader, plan.StockPlanRef, ct) ?? throw Hidden();
        var keys = plan.Ranges.Select(r => InboundReceiptContractV1.SourceKey(
            request.EnvironmentId, request.SourceKind, r)).ToArray();
        if (held.ReassessmentOptionsOnly)
        {
            // 只读已登记的根。下方按原请求复查不可变的 POSTED 终态和库存原件，不登记别名。
            if (!await store.HasSources(keys, ct)) throw Hidden();
        }
        else
        {
            await StockKernel.StockPostingSourceLedgerV1.Precollect(db,
                participant == null ? [address] : [address, participant], ct);
            await store.HoldSources(keys, ct);
            await store.HoldRequest(request.Id, ct);
        }
        var corrected = await held.Provider.HoldCorrectedGrant(held, task.Part, ct);
        var result = await QueryWithinOwnerAsync(reader, request.Id, corrected.Inbound, ct);
        var posted = IqcPurchaseSourceV1.Posted(result, task.Part) ?? throw Hidden();
        var range = corrected.Range;
        if (result.StockPlanRef != plan.StockPlanRef || !posted.Matches(range.Operation, range.Physical) ||
            posted.Request != task.InboundRequest || posted.Operation != task.StockOperation || posted.Root.RootId != task.StockRoot ||
            task.ScopeTag != range.OriginalTag || !GoodsReceiptProviderV1.MatchesPurchaseSource(range.Source, task.Source))
            throw Hidden();
        return corrected;
    }

    internal Task<InboundPurchaseInspectionSourceV1> HoldPurchaseInspectionSourceWithinOwnerAsync(
        OperationsAccessV1 parent, Guid receipt, Guid part, CancellationToken ct) => WithReader(parent, async reader =>
    {
        var source = PurchaseSource();
        var row = await store.ByPurchase(receipt, ct) ?? throw Hidden();
        var result = await ReadOriginal(reader, row, await Facts(row, ct), source, ct);
        if (result is not { Status: "POSTED", ReceiptNo: { } receiptNo, RequestRef: { } request,
            StockResult: { Status: "SUCCEEDED", Result: { } stock } }) throw Hidden();
        var root = stock.Roots.SingleOrDefault(item => Guid.TryParse(item.LineKey, out var id) && id == part)
            ?? throw Hidden();
        var basis = await source.HoldActualQualityBasisWithinOwnerAsync(reader, row.EnvironmentId, receipt, part, ct)
            ?? throw Hidden();
        return new InboundPurchaseInspectionSourceV1(receipt, request, receiptNo, result.StockResult.OperationId,
            root.RootId, root.Quantity, basis);
    }, ct);

    internal Task<PurchaseQualityNoticeReceiptV1> ReceivePurchaseQualityNoticeWithinOwnerAsync(OperationsAccessV1 parent,
        Guid receipt, Guid part, FulfilmentRefV1 decision, IPurchaseQualityNoticeSourceV1 producer,
        CancellationToken ct) => WithReader(parent, async reader =>
    {
        var originalPart = await PurchaseSource().ReadPurchasePartWithinOwnerAsync(reader, receipt, part, ct);
        var original = await producer.HoldReadableOriginalAsync(db, reader, decision, ct) ?? throw Hidden();
        var environment = await store.Environment(ct);
        if (original.Tenant != db.CurrentTenantId || original.Environment != environment ||
            !ReferenceEquals(original.Transaction, db.Database.CurrentTransaction) || original.Receipt != receipt ||
            original.Part != part || !GoodsReceiptProviderV1.MatchesPurchaseSource(originalPart.Source, original.Source) ||
            !Reference(original.Decision) || !SameReference(original.Decision, decision) ||
            original.Original is not { Length: > 0 and <= MaxPurchaseBytes })
            throw Hidden();
        var reference = GoodsReceiptWireV1.CanonicalReference(original.Decision);
        var id = GoodsReceiptWireV1.StableId(new { environment, receipt, part, reference.Owner, reference.Id, reference.Version });
        var input = MainOwnerOperationJournalV1.Encode(new
        {
            receipt, part, originalPart.Source, decision = reference, original.Original
        });
        var journal = new MainOwnerOperationJournalV1(db);
        if (await journal.Read(PurchaseNoticeContract, id, ct) is { } prior)
        {
            if (!MainOwnerOperationJournalV1.Matches(prior, input)) throw Error("IN_QUALITY_NOTICE_CONFLICT", 409);
            return JsonSerializer.Deserialize<PurchaseQualityNoticeReceiptV1>(prior.Result)
                ?? throw Error("IN_ORIGINAL_INVALID", 503);
        }
        var writer = await Writer(reader, ct);
        var accepted = new PurchaseQualityNoticeReceiptV1(receipt, part, reference, "RECEIVED");
        // 原专业决定仅入接收账。同一业务身份重放不产生质检、Lot 或库存应用结果。
        await journal.Store(PurchaseNoticeContract, PurchaseNoticeContract, id, writer.ActorId,
            input, accepted, [receipt, part], new { receipt, part, reference }, ct);
        return accepted;
    }, ct);
}
