using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;

namespace CP6.Core.Services.Mes;

public sealed partial class WorkOrderReleaseOwnerV1
{
    // 只在同一 WO 读门和原生事务内给出控制头，不以 PENDING 交接代替材料承接回执。
    internal static async Task<(Guid? Release, Guid? Suspension)> MaterialControl(
        CP6Context db, MatBinding binding, CancellationToken ct)
    {
        var journal = new MainOwnerOperationJournalV1(db);
        var root = binding.RootWorkOrderId;
        async Task<Guid?> Control(string name)
        {
            var record = await journal.ReadCommitted(name, root, ct);
            if (record == null) return null;
            if (record.Contract != name || record.State != "COMMITTED" || !record.Objects.SequenceEqual([root]) ||
                record.Input == null || !MainOwnerOperationJournalV1.Matches(record, record.Input)) throw MaterialValuesV1.Unavailable();
            var id = JsonSerializer.Deserialize<Guid>(record.Result);
            return id == Guid.Empty ? throw MaterialValuesV1.Unavailable() : id;
        }
        var release = await Control(RootJournal);
        var suspension = await Control(SuspendRootJournal);
        if (release != null)
        {
            var row = await journal.ReadCommitted(ReleaseJournal, release.Value, ct) ?? throw MaterialValuesV1.Unavailable();
            var result = JsonSerializer.Deserialize<WorkOrderReleaseReceiptV1>(row.Result);
            if (result?.OperationId != release || result.Roots.Count(r => r.RootId == root &&
                r.SnapshotId == binding.SnapshotId && r.SnapshotDigest == binding.SnapshotDigest) != 1)
                throw MaterialValuesV1.Unavailable();
        }
        if (suspension != null)
        {
            var row = await journal.ReadCommitted(SuspendJournal, suspension.Value, ct) ?? throw MaterialValuesV1.Unavailable();
            var result = JsonSerializer.Deserialize<WorkOrderReleaseControlReceiptV1>(row.Result);
            if (release == null || result?.OperationId != suspension || result.ReleaseOperationId != release ||
                result.RootId != root || result.SnapshotId != binding.SnapshotId) throw MaterialValuesV1.Unavailable();
        }
        return (release, suspension);
    }
}
