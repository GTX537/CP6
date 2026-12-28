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
        if (professional is not IGoodsReceiptAdmissionProfessionalSourceV1 source ||
            await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_pur_gr_v1.facts WHERE tenant_id={db.CurrentTenantId}
                    AND root_id={receipt.Id} AND writer_xid=pg_catalog.pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(ct)) throw Hidden();
        var initial = facts.Where(f => f.Kind != "VOID").ToArray();
        var posted = ValidatePostedGrant(receipt, grant, initial);
        var original = View(receipt, initial);
        var leaf = PostedLeaves(posted, original).SingleOrDefault(l => l.Part.Id == part) ?? throw Hidden();
        var maxima = grant.Manifest.Parts.ToDictionary(p => Guid.Parse(p.ClientLineKey), p => Quantity(p.BaseQuantity));
        var previous = original.Scope;
        long version = 1;
        long changedAt = 0;
        GoodsReceiptLineScopeV1? prior = null;
        FulfilmentRefV1? correction = null;
        foreach (var fact in facts.Where(f => f.Kind == "VOID"))
        {
            var saved = Read<StoredVoid>(fact.Body);
            if (fact.Revision != ++version || !Reference(saved.Correction) ||
                !await source.CanReadReceiptEvidenceForAdmissionAsync(db, held.Actor, saved.Correction, ct)) throw Hidden();
            var next = ValidateVoid(receipt, previous, saved.Scope, maxima);
            if (Hash(next) != Hash(saved.Scope)) throw Hidden();
            var old = previous.Single(s => s.PartId == part);
            if (Hash(old) != Hash(next.Single(s => s.PartId == part)))
            {
                prior = old;
                correction = saved.Correction;
                changedAt = version;
            }
            previous = next;
        }
        var current = previous.Single(s => s.PartId == part);
        if (prior == null || correction == null || current.Effective.Length == 0 || current.Excluded.Length == 0 ||
            leaf.Amount.Quality != "PENDING" || !Reference(grant.Reference)) throw Hidden();
        var basis = await source.HoldQualitySourceForAdmissionAsync(db, held.Actor, receipt, leaf.Part, ct);
        if (basis == null || basis.Part != part || ValidateQualityLeaf(receipt, leaf.Part, basis, receipt.Environment, "REAL") == null)
            throw Hidden();
        // 整单仍逐版验到最新。本叶的批准锚定最后改变它的那版原件，其他叶后来的更正不改变其槽号和证明。
        var prefix = facts.Where(f => f.Kind != "VOID" || f.Revision <= changedAt).ToArray();
        var range = new GoodsReceiptRangeResolutionV1(receipt.Id, part, original.BusinessVersion, changedAt, changedAt,
            original.ScopeTag, View(receipt, prefix).ScopeTag, grant.Reference, correction, prior, current, leaf.Amount,
            leaf.Part.Source, posted.Stock.OperationId, Hash(new { receipt.IntentHash, grant.StockPlan, posted.Stock, facts = prefix }));
        return new(posted, range, basis);
    }
}
