using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

// 只由 GR 在已核实本次纠错原件、持有原采购根后调用。失效不签发任何新质量接受。
internal static class IqcSourceBarrierV1
{
    internal static async Task ReopenAsync(CP6Context db, Guid actor, GoodsReceiptFrozenV1 receipt,
        GoodsReceiptLineScopeV1[] previous, GoodsReceiptLineScopeV1[] successor, FulfilmentRefV1 correction,
        long scopeRevision, CancellationToken ct)
    {
        var environment = receipt.Environment;
        var affected = successor.Where(next => !Same(previous.Single(p => p.PartId == next.PartId), next))
            .Select(p => p.PartId).ToArray();
        var registered = await db.Database.SqlQuery<Guid>($"""
            SELECT part_id AS "Value" FROM cp6_wms_iqc_v1.receipt_dependencies
              WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND receipt_id={receipt.Id}
                AND part_id=ANY({affected})
            """).Distinct().ToArrayAsync(ct);
        if (registered.Length == 0) return;
        var inspections = new IqcInspectionStoreV1(db, environment);
        var dispositions = new IqcDispositionStoreV1(db, environment);
        var store = new QualityCurrentStoreV1(db, environment, "REAL");
        var roots = new List<(IqcFrozenTaskV1 Task, QualityFamilyKeyV1 Key)>();
        foreach (var part in registered.OrderBy(p => p.ToString("D"), StringComparer.Ordinal))
        {
            var task = IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>(
                await inspections.LeafAsync(receipt.Id, part, ct) ?? throw Error("IQC_SOURCE_LINK_UNKNOWN", 503));
            if (task.Part != part || task.Receipt != receipt.Id || task.Environment != environment ||
                task.Context.Mapping.Domain.Id != part || task.Context.Mapping.Domain.Owner != GoodsReceiptWireV1.Producer ||
                !GoodsReceiptProviderV1.MatchesPurchaseSource(task.Source, receipt.Parts.Single(p => p.Id == part).Source))
                throw Error("IQC_SOURCE_LINK_UNKNOWN", 503);
            roots.Add((task, new(task.Context.Mapping.Domain, "IQC")));
        }
        // 不使用已失效的专业资格取得正向准入。按同一目录、目录版本门和任务根推进屏障。
        foreach (var root in roots) await store.HoldDirectory(root.Key, true, ct);
        await new QualityPolicyStoreV1(db, environment, "REAL").Lock(false, ct);
        foreach (var root in roots) await inspections.HoldTask(root.Task.Part, ct);
        foreach (var (task, key) in roots)
        {
            if ((await inspections.LeafAsync(receipt.Id, task.Part, ct))?.Digest != IqcEvidenceV1.Digest(task))
                throw Error("IQC_SOURCE_LINK_UNKNOWN", 503);
            var history = await dispositions.Read(task.Id, ct);
            if (history.Latest == null && task.Cycle == null) throw Error("IQC_SOURCE_LINK_UNKNOWN", 503);
            var row = await store.Directory(key, null, ct) ?? throw Error("FAMILY_CURRENT_UNAVAILABLE");
            var cut = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row.Body, row.Digest);
            var head = cut.Heads.SingleOrDefault(h => h.FamilyId == task.Context.FamilyId);
            if (head == null || cut.Key != key || cut.LegacyBackfill is not ("COMPLETE" or "NOT_REQUIRED_PROVEN"))
                throw Error("FAMILY_PROOF_INCOMPLETE");
            var id = GoodsReceiptWireV1.StableId(new { task.Id, correction, scopeRevision });
            var change = new { correction, scopeRevision, task.Id, previous = previous.Single(s => s.PartId == task.Part),
                successor = successor.Single(s => s.PartId == task.Part), prior = row.Digest };
            var cause = task.Context.Mapping.SourceMapping;
            var revision = checked(cut.Revision + 1);
            var transferred = head.Obligations.Where(o => o.State == "TRANSFERRED").ToArray();
            var reassess = IqcPartitionV1.Except(head.Ranges, transferred.SelectMany(o => o.Ranges).ToArray());
            var obligations = transferred.ToList();
            if (reassess.Length != 0)
                obligations.Add(new($"{id:D}/reassess", "SOURCE_REASSESS", "OPEN", reassess, cause, null, []));
            var reopened = head with
            {
                State = reassess.Length == 0 ? "WITHDRAWN" : "OPEN",
                Revision = checked(head.Revision + 1), PreviousDigest = Digest(head),
                Disposition = null, Cause = cause, Obligations = obligations.ToArray()
            };
            var next = cut with { Revision = revision, Heads = cut.Heads.Select(h => h == head ? reopened : h).ToArray() };
            await store.Append(next, actor, IqcQualityNoticeV1.Owner, id.ToString("D"), Digest(change),
                MainOwnerOperationJournalV1.Encode(cause), ct);
            var snapshot = (await inspections.Read(task, ct)).Snapshot();
            var current = checked(history.Revision + 1);
            await dispositions.Append(new(id, actor, task.Id, current, "REOPEN", null, null, null,
                "SOURCE_CORRECTION", revision, change.successor, correction), ct);
            if (history.Current?.Decision is { } old)
                await dispositions.Wake(new(Guid.NewGuid(), task.Id, current, old.Reference, "SOURCE_CORRECTION",
                    snapshot.Digest, revision, await dispositions.Uses(task.Id, ct)), ct);
        }
    }

    private static bool Same(GoodsReceiptLineScopeV1 first, GoodsReceiptLineScopeV1 second)
    {
        static IEnumerable<(decimal, decimal)> Spans(FulfilmentRangeV1[] spans) => spans.Select(r =>
            (InboundReceiptContractV1.Quantity(r.From), InboundReceiptContractV1.Quantity(r.To))).OrderBy(r => r.Item1);
        return Spans(first.Effective).SequenceEqual(Spans(second.Effective)) &&
            Spans(first.Excluded).SequenceEqual(Spans(second.Excluded));
    }
}
