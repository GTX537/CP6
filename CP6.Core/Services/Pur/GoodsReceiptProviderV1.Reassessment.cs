using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed record GoodsReceiptRangeResolutionV1(Guid Receipt, Guid Part, string BusinessVersion, long ScopeVersion,
    long ChangedAt, string OriginalTag, string ScopeTag, FulfilmentRefV1 Grant, FulfilmentRefV1 Correction,
    GoodsReceiptLineScopeV1 Previous, GoodsReceiptLineScopeV1 Current, GoodsReceiptLineAmountsV1 Physical,
    ReturnStockWireSourceV1 Source, Guid Operation, string OriginalDigest);

public sealed partial class GoodsReceiptProviderV1
{
    internal sealed record ReassessmentSource(GoodsReceiptRangeResolutionV1 Range, GoodsReceiptPolicyLeafV1 Basis,
        IInboundReceiptSourceV1 Inbound);
    private sealed record CorrectedGrant(PostedGrant Posted, GoodsReceiptRangeResolutionV1 Range, GoodsReceiptPolicyLeafV1 Basis);

    internal Task<ReceiptAdmission> ReadReceiptForReassessmentOptionsAsync(OperationsAccessV1 reader,
        ScopeAuthorizationFenceV1 fence, ScopeAuthorizationLeaseV1 lease, Guid receiptId, CancellationToken ct) =>
        ReceiptForAdmission(reader, fence, lease, receiptId, true, ct);

    // 只用于重评的原件披露。普通准入仍将所有事实交给整叶校验。
    internal async Task<ReassessmentSource> HoldCorrectedGrant(ReceiptAdmission held, Guid part, CancellationToken ct)
    {
        var checks = new List<Func<CancellationToken, Task>>();
        var original = await ReadCorrectedGrant(held, part, checks.Add, ct);
        var stamp = Stamp(original);
        held.Reader.AtCommit(async t =>
        {
            await held.Fence.ValidateAsync(held.Lease, t);
            var final = await ReadCorrectedGrant(held, part, _ => { }, t);
            if (Stamp(final) != stamp || final.Basis.Commercial != original.Basis.Commercial) throw Hidden();
            foreach (var check in checks) await check(t);
        });
        return new(original.Range, original.Basis, new ReceiptAdmissionSource(this, held, original.Posted));

        static string Stamp(CorrectedGrant value) =>
            IqcEvidenceV1.Digest(new { value.Range, value.Basis.Part, value.Basis.Population, value.Basis.Mapping });
    }

    private async Task<CorrectedGrant> ReadCorrectedGrant(ReceiptAdmission held, Guid part,
        Action<Func<CancellationToken, Task>> atCommit, CancellationToken ct)
    {
        var (receipt, grant, facts) = await DisclosePostedFacts(held, held.Actor, atCommit, ct);
        if (professional is not IGoodsReceiptAdmissionProfessionalSourceV1 source) throw Hidden();
        var posted = ValidatePostedGrant(receipt, grant, facts.Where(f => f.Kind != "VOID").ToArray());
        var traced = await TraceAdmissionScope(posted, facts, part, held.Actor, ct);
        var range = traced.Last ?? throw Hidden();
        if (range.Current.Effective.Length == 0 || range.Current.Excluded.Length == 0) throw Hidden();
        var leaf = traced.Leaf;
        var basis = await source.HoldQualitySourceForAdmissionAsync(db, held.Actor, receipt, leaf.Part, ct);
        if (basis == null || basis.Part != part || ValidateQualityLeaf(receipt, leaf.Part, basis, receipt.Environment, "REAL") == null)
            throw Hidden();
        return new(posted, range, basis);
    }
}
