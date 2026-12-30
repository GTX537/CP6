using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1
{
    // 仅供初检库存应用复核未变叶。其他入库、使用和移动入口仍按整单准入。
    internal sealed record StockLeafAdmission(ReceiptAdmission Original, Guid Part)
        : ReceiptAdmission(Original.Provider, Original.Fence, Original.Lease, Original.Reader,
            Original.Receipt, Original.Arrival, Original.Order);

    internal sealed record StockScope(GoodsReceiptDiscoveryLeafV1 Leaf, long Revision, string Digest,
        GoodsReceiptRangeResolutionV1[] Changes)
    {
        internal GoodsReceiptRangeResolutionV1? Last => Changes.LastOrDefault();
    }

    // 库存收件、写入终检和历史回读共用不可变实收。只读已经提交的原叶，不在库存锁后回取采购写锁。
    internal static async Task<StockIqcScaleV1> StockScale(CP6Context context, IqcFrozenTaskV1 task,
        string cut, CancellationToken ct)
    {
        var originals = new GoodsReceiptStoreV1(context);
        var row = await originals.Receipt(task.Receipt, cut, ct) ?? throw Hidden();
        var receipt = Read<GoodsReceiptFrozenV1>(row.Body);
        var facts = (await originals.Facts(task.Receipt, cut, ct)).Where(f => f.Kind != "VOID").ToArray();
        var grant = Read<StoredGrant>((facts.SingleOrDefault(f => f.Kind == "GRANT") ?? throw Hidden()).Body);
        var posted = ValidatePostedGrant(receipt, grant, facts);
        var leaf = PostedLeaves(posted, View(receipt, facts)).SingleOrDefault(l => l.Part.Id == task.Part) ?? throw Hidden();
        if (row.Digest != receipt.IntentHash || receipt.Environment != task.Environment ||
            leaf.ReceiptId != task.Receipt || leaf.StockOperation != task.StockOperation ||
            !MatchesPurchaseSource(leaf.Part.Source, task.Source) || leaf.Amount.Quality != "PENDING" ||
            leaf.Part.Unit != task.Unit || Quantity(leaf.Part.Quantity) != Quantity(task.Context.Mapping.LocalExtent))
            throw Hidden();
        return StockIqcScaleV1.For(task, leaf.Amount);
    }

    private static StockScope TraceStockScope(PostedGrant posted, Fact[] facts, Guid part)
    {
        var receipt = posted.Receipt;
        var grant = posted.Grant;
        var original = View(receipt, facts.Where(f => f.Kind != "VOID").ToArray());
        var leaf = PostedLeaves(posted, original).SingleOrDefault(l => l.Part.Id == part) ?? throw Hidden();
        if (leaf.Amount.Quality != "PENDING" || !Reference(grant.Reference)) throw Hidden();
        var maxima = grant.Manifest.Parts.ToDictionary(p => Guid.Parse(p.ClientLineKey), p => Quantity(p.BaseQuantity));
        var previous = original.Scope;
        var changes = new List<GoodsReceiptRangeResolutionV1>();
        long version = 1;
        foreach (var fact in facts.Where(f => f.Kind == "VOID"))
        {
            var saved = Read<StoredVoid>(fact.Body);
            if (fact.Revision != ++version || !Reference(saved.Correction)) throw Hidden();
            var next = ValidateVoid(receipt, previous, saved.Scope, maxima);
            if (Hash(next) != Hash(saved.Scope)) throw Hidden();
            var old = previous.Single(s => s.PartId == part);
            var current = next.Single(s => s.PartId == part);
            if (Hash(old) != Hash(current))
            {
                var prefix = facts.Where(f => f.Kind != "VOID" || f.Revision <= version).ToArray();
                changes.Add(new(receipt.Id, part, original.BusinessVersion, version, version, original.ScopeTag,
                    View(receipt, prefix).ScopeTag, grant.Reference, saved.Correction, old, current, leaf.Amount,
                    leaf.Part.Source, posted.Stock.OperationId,
                    Hash(new { receipt.IntentHash, grant.StockPlan, posted.Stock, facts = prefix })));
            }
            previous = next;
        }
        return new(leaf, version, Hash(new { receipt.IntentHash, grant.StockPlan, posted.Stock, facts }), changes.ToArray());
    }

    private async Task<StockScope> TraceAdmissionScope(PostedGrant posted, Fact[] facts, Guid part, Guid actor,
        CancellationToken ct)
    {
        if (professional is not IGoodsReceiptAdmissionProfessionalSourceV1 source ||
            await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_pur_gr_v1.facts WHERE tenant_id={db.CurrentTenantId}
                    AND root_id={posted.Receipt.Id} AND writer_xid=pg_catalog.pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(ct)) throw Hidden();
        foreach (var fact in facts.Where(f => f.Kind == "VOID"))
            if (!await source.CanReadReceiptEvidenceForAdmissionAsync(db, actor, Read<StoredVoid>(fact.Body).Correction, ct))
                throw Hidden();
        return TraceStockScope(posted, facts, part);
    }

    internal async Task<StockScope> ReadStockScopeAsync(OperationsAccessV1 reader, IqcFrozenTaskV1 root,
        StockCommittedCutV1 cut, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || root.Cycle != null ||
            db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw Hidden();
        var (receipt, grant) = await ReadGrant(db, reader, root.Receipt, ct) ?? throw Hidden();
        if (receipt.Environment != root.Environment) throw Hidden();
        var facts = await store.Facts(receipt.Id, cut.For(db), ct);
        var posted = ValidatePostedGrant(receipt, grant, facts.Where(f => f.Kind != "VOID").ToArray());
        var proof = TraceStockScope(posted, facts, root.Part);
        if (proof.Leaf.Amount.PhysicalRoot != root.StockRoot || proof.Leaf.StockOperation != root.StockOperation ||
            proof.Leaf.ScopeTag != root.ScopeTag || !MatchesPurchaseSource(proof.Leaf.Part.Source, root.Source) ||
            Quantity(proof.Leaf.Part.Quantity) != Quantity(root.Quantity)) throw Hidden();
        return proof;
    }

    internal async Task<GoodsReceiptPolicyLeafV1?> ReadStockBasisAsync(OperationsAccessV1 reader,
        IqcFrozenTaskV1 root, StockScope proof, CancellationToken ct)
    {
        if (professional == null || db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable ||
            proof.Leaf.Part.Id != root.Part || proof.Leaf.StockOperation != root.StockOperation ||
            await ReadGrant(db, reader, root.Receipt, ct) is not { } source || source.Receipt.Environment != root.Environment)
            return null;
        var raw = await professional.HoldQualitySourceAsync(db, reader.ActorId, source.Receipt, proof.Leaf.Part, ct);
        return raw == null ? null : ValidateQualityLeaf(source.Receipt, proof.Leaf.Part, raw, root.Environment, "REAL");
    }
}
