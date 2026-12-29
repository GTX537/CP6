using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1
{
    internal sealed record CommercialGrant(IInboundReceiptSourceV1 Inbound,
        Dictionary<Guid, StockScope> Scopes, Dictionary<Guid, GoodsReceiptPolicyLeafV1> Bases);

    // 仅供已经披露的整单验收快照使用。读和写共用原坐标追溯，不从净量反推旧范围。
    internal async Task<Dictionary<Guid, StockScope>?> ReadCommercialScopes(OperationsAccessV1 reader,
        GoodsReceiptViewV1 view, string cut, CancellationToken ct)
    {
        if (view.Commercial != "VOID_SUCCESSOR" || view.Scope.All(s => s.Effective.Length == 0)) return null;
        if (!reader.OwnsContext(db)) throw Hidden();
        var row = await store.Receipt(view.Id, cut, ct) ?? throw Hidden();
        var receipt = Read<GoodsReceiptFrozenV1>(row.Body);
        var facts = await store.Facts(view.Id, cut, ct);
        var grant = Read<StoredGrant>((facts.SingleOrDefault(f => f.Kind == "GRANT") ?? throw Hidden()).Body);
        var posted = ValidatePostedGrant(receipt, grant, facts.Where(f => f.Kind != "VOID").ToArray());
        if (receipt.Id != view.Id || row.Digest != receipt.IntentHash || View(receipt, facts).ScopeTag != view.ScopeTag)
            throw Hidden();
        var inspected = grant.StockLines.Where(l => l.QualityState == "PENDING")
            .Select(l => Guid.Parse(l.LineKey)).ToHashSet();
        return view.Scope.Where(s => s.Effective.Length != 0 && inspected.Contains(s.PartId))
            .ToDictionary(s => s.PartId, s => TraceStockScope(posted, facts, s.PartId));
    }

    // 只交给商业只读参加者。普通入库和移动仍用包含全部 VOID 的整单校验。
    internal async Task<CommercialGrant> HoldCommercialGrant(ReceiptAdmission held, GoodsReceiptViewV1 view,
        CancellationToken ct)
    {
        if (held.ReassessmentOptionsOnly || view.Id != held.Receipt || view.Commercial != "VOID_SUCCESSOR" ||
            professional is not IGoodsReceiptAdmissionProfessionalSourceV1 source) throw Hidden();
        var checks = new List<Func<CancellationToken, Task>>();
        var original = await Load(checks.Add, ct);
        var stamp = Stamp(original);
        held.Reader.AtCommit(async t =>
        {
            await held.Fence.ValidateAsync(held.Lease, t);
            var final = await Load(_ => { }, t);
            if (Stamp(final) != stamp || original.Bases.Any(p => final.Bases[p.Key].Commercial != p.Value.Commercial))
                throw Hidden();
            foreach (var check in checks) await check(t);
        });
        return original;

        static string Stamp(CommercialGrant value) => Hash(value.Scopes.OrderBy(p => p.Key).Select(p =>
            new { p.Key, p.Value.Digest, value.Bases[p.Key].Population, value.Bases[p.Key].Mapping }).ToArray());

        async Task<CommercialGrant> Load(Action<Func<CancellationToken, Task>> register, CancellationToken t)
        {
            var (receipt, grant, facts) = await DisclosePostedFacts(held, held.Actor, register, t);
            var posted = ValidatePostedGrant(receipt, grant, facts.Where(f => f.Kind != "VOID").ToArray());
            if (View(receipt, facts).ScopeTag != view.ScopeTag) throw Hidden();
            var scopes = new Dictionary<Guid, StockScope>();
            var bases = new Dictionary<Guid, GoodsReceiptPolicyLeafV1>();
            foreach (var line in view.Scope.Where(s => s.Effective.Length != 0).OrderBy(s => s.PartId))
            {
                var trace = await TraceAdmissionScope(posted, facts, line.PartId, held.Actor, t);
                var part = trace.Leaf.Part;
                var raw = await source.HoldQualitySourceForAdmissionAsync(db, held.Actor, receipt, part, t);
                if (raw == null || raw.Part != part.Id ||
                    ValidateQualityLeaf(receipt, part, raw, receipt.Environment, "REAL") == null) throw Hidden();
                scopes.Add(part.Id, trace);
                bases.Add(part.Id, raw);
            }
            if (scopes.Count == 0) throw Hidden();
            return new(new ReceiptAdmissionSource(this, held, posted), scopes, bases);
        }
    }
}
