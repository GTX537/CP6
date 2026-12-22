using System.Text.Json;
using CP6.Core.Services.Integration;
using static CP6.Core.Services.Wms.Replenish.ReplenishPlanningValuesV1;
using Store = CP6.Core.Services.Wms.Replenish.ReplenishPlanningStoreV1;

namespace CP6.Core.Services.Wms.Replenish;

public sealed partial class ReplenishPlanningOwnerV1
{
    private Guid DecisionId(Guid actor,string commandKey) =>
        Guid.ParseExact(Hash(new { scope.EnvironmentId, actor, commandKey })[..32],"N");

    private async Task<T> RecordDecision<T>(OperationsAccessV1 access,string key,byte[] input,Guid id,T result,CancellationToken ct)
    {
        var request = JsonSerializer.Deserialize<JsonElement>(input);
        var action = request.GetProperty("kind").GetString()!;
        RepDecisionV1 Proof(RepRefV1 reference) => new(key,action,request.GetProperty("input"),reference);
        object confirmed = result switch
        {
            RepSuggestionV1 s => s with { Decision=Proof(s.Ref) },
            RepBatchV1 b => b with { Decision=Proof(b.Ref) },
            _ => throw Error("REP_RESULT_INVALID",503)
        };
        var original = JsonSerializer.Deserialize<JsonElement>(Bytes(confirmed));
        await new MainOwnerOperationJournalV1(db).Store(Owner,"REP/PLANNING/1",DecisionId(access.ActorId,key),
            access.ActorId,input,original,[id],new { scope.EnvironmentId, action, id, access.ReadScopeVersion },ct);
        return (T)confirmed;
    }

    private async Task VerifyDecision(Guid actor,string key,Store.SavedCommand command,byte[]? input,CancellationToken ct)
    {
        var result = JsonSerializer.Deserialize<JsonElement>(command.Body);
        // 历史不可变命令保留原摘要合同，不为它们倒签新回执。
        if (!result.TryGetProperty("decision",out _)) return;
        var original = await new MainOwnerOperationJournalV1(db).ReadCommitted(Owner,DecisionId(actor,key),ct);
        if (original is not { State:"COMMITTED", Contract:"REP/PLANNING/1", Input:not null } ||
            original.Actor!=actor || original.Digest!=command.InputDigest || !original.Objects.SequenceEqual([command.ResultId]) ||
            !original.Result.AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(result)))
            throw Hidden();
        if (input!=null && !MainOwnerOperationJournalV1.Matches(original,input)) throw Error("REP_COMMAND_CONFLICT",409);
    }
}
