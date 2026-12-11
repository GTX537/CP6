using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

internal sealed class IqcQualityResultReaderV1(CP6Context db, OperationsOwnerV1 owner) : IQualityConsumerResultSourceV1
{
    public string Consumer => IqcInspectionOwnerV1.Protocol;
    public string EffectContract => "QA-IQC-01/R5";

    public async Task<bool> HoldEffectWriterAsync(CP6Context transaction, Guid actor, Guid environment, string mode,
        QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        if (!Matches(transaction, effect, mode) || environment == Guid.Empty) return false;
        var gate = await owner.AuthorityAsync(OperationsOwnerV1.InboundQc, "add", ct);
        return gate.Actor.UserId == actor && gate.Scope is 1 or 5;
    }

    public async Task<QualityConsumerResultCutV1?> ReadAuthorizedResultAsync(CP6Context transaction, Guid actor,
        Guid environment, string mode, QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        if (!Matches(transaction, effect, mode) || !Guid.TryParseExact(effect.OwnerIntentKey, "D", out var key)) return null;
        var operation = await new MainOwnerOperationJournalV1(db).Read(IqcInspectionOwnerV1.JournalOwner(actor), key, ct);
        if (operation?.State != "COMMITTED" || operation.Actor != actor || operation.Contract != Consumer ||
            operation.Objects is not [var taskId] || operation.Input == null ||
            operation.Digest != MainOwnerOperationJournalV1.Digest(operation.Input)) return null;
        var receipt = JsonSerializer.Deserialize<IqcTaskReceiptV1>(operation.Result);
        var row = await new IqcInspectionStoreV1(db, environment).WrittenTaskAsync(taskId, ct);
        if (receipt is not { State: "CREATED", Action: "REGISTER", Revision: 1 } || receipt.RequestKey != key ||
            receipt.TaskId != taskId || row == null) return null;
        var task = IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>(row);
        if (task.Actor != actor || task.Id != taskId || task.Environment != environment ||
            receipt.ReceiptId != task.Receipt || receipt.PartId != task.Part || effect.PartKey != task.Part.ToString("D") ||
            !GoodsReceiptProviderV1.MatchesPurchaseSource(task.Source, effect.Source)) return null;
        var context = task.Context;
        var proof = new QualityConsumerProofV1(effect, operation.Digest!, context.Mapping.LocalUnit, context.LocalRanges,
            context.CanonicalRanges, [new(Consumer, task.Id, "1", row.Digest)]);
        return new(proof, db.Database.CurrentTransaction!, db.CurrentTenantId, environment, mode);
    }

    private bool Matches(CP6Context transaction, QualityEffectIdentityV1 effect, string mode) =>
        ReferenceEquals(db, transaction) && db.Database.CurrentTransaction != null &&
        mode == "REAL" && effect.Consumer == Consumer && effect.Kind == "TASK_CONTEXT_BIND" && effect.StockAction == null;
}
