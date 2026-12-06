using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

/// <summary>采用 Main 原命令日志，恢复月结及反结账已提交的准确原结果。</summary>
public sealed class FiscalPeriodOperationV1(CP6Context db, FiscalPeriodReadGateV1 read, ICurrentPermissionContext permissions)
{
    private const string Owner = "Finance.FiscalPeriod";
    private const string Contract = "Finance.FiscalPeriod.v1";

    public sealed record Result([property: JsonRequired] Guid CommandId, [property: JsonRequired] Guid PeriodId,
        [property: JsonRequired] string Action, [property: JsonRequired] PeriodStatus Status);

    public async Task<Result?> FindAsync(Guid periodId, Guid commandId, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return null;
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var visible = await read.OpenAsync(null, ct);
        if (!await visible.AnyAsync(row => row.Id == periodId, ct)) return null;

        var actor = (await permissions.GetAsync()).UserId;
        var original = await new MainOwnerOperationJournalV1(db).Read(Owner, commandId, ct);
        var result = Owns(original, actor, periodId) ? Decode(original!, commandId, periodId) : null;
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<(FinResult Status, Result? Original)> ApplyAsync(Guid periodId, Guid commandId, string action,
        Func<Task<FinResult>> apply, CancellationToken ct)
    {
        if (commandId == Guid.Empty || action is not ("close" or "reopen"))
            return (FinResult.Fail("PERIOD_COMMAND_KEY_INVALID"), null);
        var visible = await read.OpenAsync(action, ct);
        if (!await visible.AnyAsync(row => row.Id == periodId, ct)) return (FinResult.Fail(FiscalPeriodReadGateV1.MissingCode), null);

        var actor = (await permissions.GetAsync()).UserId;
        var input = MainOwnerOperationJournalV1.Encode(new { PeriodId = periodId, Action = action });
        var journal = new MainOwnerOperationJournalV1(db);
        var original = await journal.Read(Owner, commandId, ct);
        if (original is not null)
        {
            if (!Owns(original, actor, periodId)) return (FinResult.Fail(FiscalPeriodReadGateV1.MissingCode), null);
            if (!MainOwnerOperationJournalV1.Matches(original, input)) return (FinResult.Fail("PERIOD_COMMAND_KEY_REUSED"), null);
            return (FinResult.Pass(), Decode(original, commandId, periodId));
        }

        var applied = await apply();
        if (!applied.Ok) return (applied, null);

        var status = await db.FiscalPeriods.AsNoTracking().Where(row => row.Id == periodId).Select(row => row.Status).SingleAsync(ct);
        var result = new Result(commandId, periodId, action, status);
        await journal.Store(Owner, Contract, commandId, actor, input, result, [periodId], new
        {
            Action = action, PeriodId = periodId, Status = status.ToString(), RecordedAtUtc = DateTimeOffset.UtcNow,
        }, ct);
        return (applied, result);
    }

    private static bool Owns(MainOwnerOperationJournalV1.Original? original, Guid actor, Guid periodId) =>
        original is { Contract: Contract, State: "COMMITTED" } && original.Actor == actor
        && original.Objects is [var id] && id == periodId;

    private static Result Decode(MainOwnerOperationJournalV1.Original original, Guid commandId, Guid periodId)
    {
        Result? result;
        try { result = JsonSerializer.Deserialize<Result>(original.Result); }
        catch (JsonException error) { throw new InvalidOperationException("PERIOD_ORIGINAL_UNAVAILABLE", error); }
        if (result is null || result.CommandId != commandId || result.PeriodId != periodId
            || (result.Action, result.Status) is not (("close", PeriodStatus.Closed) or ("reopen", PeriodStatus.Open)))
            throw new InvalidOperationException("PERIOD_ORIGINAL_UNAVAILABLE");
        return result;
    }
}
