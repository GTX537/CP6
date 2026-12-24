using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1
{
    internal async Task RequireInspection(OperationsAccessV1 reader, string? action, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || reader.ActorId != await authority.CurrentSubjectAsync(ct)) throw Hidden();
        await RequireAction(reader.ActorId, "query", ct);
        await RequireAction(reader.ActorId, "inspection.read", ct);
        if (action != null) await RequireAction(reader.ActorId, action, ct);
    }

    internal async Task<GoodsReceiptViewV1> ReadScopeVersion(OperationsAccessV1 reader, Guid id, long version, CancellationToken ct)
    {
        var current = await ReadReceiptHistoryWithinOwnerAsync(reader, id, ct);
        if (current.StockOperation == null) throw Hidden();
        var cut = await store.Capture(ct);
        var receipt = await ReceiptForRead(id, reader.ActorId, cut, ct);
        var facts = await store.Facts(id, cut, ct);
        if (version != 1 && !facts.Any(f => f.Kind == "VOID" && f.Revision == version)) throw Hidden();
        return View(receipt, facts.Where(f => f.Kind != "VOID" || f.Revision <= version).ToArray());
    }

    internal async Task<GoodsReceiptViewV1> LockedScope(ReceiptAdmission held, string cut, CancellationToken ct)
    {
        await RequireReceiptAdmission(held, held.Actor, ct);
        var receipt = Read<GoodsReceiptFrozenV1>((await store.Receipt(held.Receipt, cut, ct) ?? throw Hidden()).Body);
        var facts = await store.Facts(receipt.Id, cut, ct);
        if (receipt.PoId != held.Order.Order || receipt.Environment != held.Lease.Snapshot.EnvironmentId ||
            receipt.Id != held.Receipt || receipt.ArrivalId != held.Arrival || !facts.Any(f => f.Kind == "RECEIVED"))
            throw Hidden();
        return View(receipt, facts);
    }

    // 完整作废只证明空范围。普通非空验收仍须经 IQC 的实收和专业当前门。
    internal async Task RequireEmptyScope(ReceiptAdmission held, GoodsReceiptViewV1 view, CancellationToken ct)
    {
        if (view.Scope.Any(s => s.Effective.Length != 0 || s.Excluded.Length == 0) || view.Commercial != "VOID_SUCCESSOR" ||
            professional is not IGoodsReceiptAdmissionProfessionalSourceV1 source) throw Hidden();
        await po.RequireReceiptDisclosureForAdmissionAsync(held.Order, held.Actor, held.Reader.AtCommit, ct);
        await Check(ct);
        held.Reader.AtCommit(Check);
        async Task Check(CancellationToken t)
        {
            var cut = await store.Capture(t);
            var arrival = Read<GoodsReceiptArrivalV1>((await store.Arrival(held.Arrival, cut, t) ?? throw Hidden()).Body);
            if (!await source.CanReadArrivalForAdmissionAsync(db, held.Actor, arrival.Evidence, t)) throw Hidden();
            foreach (var fact in await store.Facts(held.Receipt, cut, t))
            {
                if (fact.Kind == "RECEIVED") continue;
                var reference = fact.Kind == "VOID" ? Read<StoredVoid>(fact.Body).Correction :
                    Read<StoredGrant>(fact.Body).ProfessionalEvidence;
                if (!await source.CanReadReceiptEvidenceForAdmissionAsync(db, held.Actor, reference, t)) throw Hidden();
            }
        }
    }
}
