using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed partial class InventoryValuationOwnerV1
{
    private const string WaitingContract = "FIN-INV-MEASUREMENT-PENDING/1";
    private sealed record WaitingRow(Guid Ledger, Guid Work, Guid Command, Guid Actor, long Revision,
        byte[] Prepared, byte[] Source);
    private sealed record WaitingWork(Guid Ledger, Guid Work, Guid Command, JsonElement Prepared, JsonElement Checkpoint);

    private static JsonElement WaitingCheckpoint(Guid commandId, Guid uowId, JsonElement prepared) =>
        Element(new { state = "PENDING", commandId, uowId, sourceRevision = prepared.GetProperty("sourceRevision"),
            proof = prepared.GetProperty("proof"), bindingDigest = prepared.GetProperty("bindingDigest"),
            originsDigest = Hash(prepared.GetProperty("origins")), planDigest = Hash(prepared.GetProperty("plan")) });

    // 按业务号持锁后登记。操作账的 COMMITTED 仅表示待证工作已提交，不产生计量效果或消耗。
    private async Task<JsonElement> RegisterWaiting(Session s, Guid command, MeasureFrame frame, JsonElement body, CancellationToken ct)
    {
        var i = frame.Input;
        if (i.NegativeRule != "PENDING_MISSING_LAYERS" || frame.Calculation.Plan is not
            { State: "PENDING", Reason: "PENDING_MISSING_LAYERS", PoolAfter: null, Uses.Length: 0, Lines.Length: 0 }) throw Stale();
        var uow = Guid.NewGuid();
        var checkpoint = WaitingCheckpoint(command, uow, frame.Prepared);
        var durable = Element(new { kind = "PENDING", prepared = frame.Prepared, checkpoint });
        await new MainOwnerOperationJournalV1(db).Store(Owner, WaitingContract, command, s.Actor, Bytes(body), durable,
            [i.Ledger, i.WorkId], new { uow, i.Revision, i.PoolKey, s.Reader.ReadScopeVersion }, ct);
        return durable;
    }

    // 工作号和命令号是两个入口。试算没有匹配的已提交操作，不得从准备表推断已登记。
    private async Task<WaitingWork?> Waiting(Session s, Guid? ledger, Guid? work, Guid? command, CancellationToken ct)
    {
        var ledgers = s.Books.Select(b => b.Id).ToArray();
        var row = await db.Database.SqlQuery<WaitingRow>($"""
            SELECT p.ledger_id AS "Ledger",p.work_id AS "Work",p.command_id AS "Command",p.actor_id AS "Actor",
              p.revision AS "Revision",p.original AS "Prepared",i.original AS "Source"
            FROM cp6_fin_inv_v1.measure_preparations p
            JOIN cp6_fin_inv_v1.measure_inputs i USING(tenant_id,environment_id,ledger_id,work_id,revision)
            JOIN cp6_main_owner_v1.operations o ON o.tenant_id=p.tenant_id AND o.operation_id=p.command_id
              AND o.owner={Owner} AND o.contract={WaitingContract}
            WHERE p.tenant_id={Tenant} AND p.environment_id={fence.EnvironmentId} AND p.ledger_id=ANY({ledgers})
              AND p.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND i.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND o.xmin IS DISTINCT FROM pg_current_xact_id_if_assigned()::xid
              AND (p.command_id={command} OR ({!command.HasValue} AND p.ledger_id={ledger} AND p.work_id={work}))
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        if (row.Actor != s.Actor || ledger.HasValue && (row.Ledger != ledger || row.Work != work)) throw Hidden();
        var journal = await new MainOwnerOperationJournalV1(db).ReadCommitted(Owner, row.Command, ct) ?? throw Corrupt();
        var durable = JsonSerializer.Deserialize<JsonElement>(journal.Result);
        var prepared = JsonSerializer.Deserialize<JsonElement>(row.Prepared);
        var registration = prepared.GetProperty("registration");
        var checkpoint = durable.GetProperty("checkpoint");
        var uow = checkpoint.GetProperty("uowId").GetGuid();
        var input = ReadWire<MeasureInputV1>(row.Source);
        var proof = Ref("MAIN-FINANCE", Id(row.Work), row.Revision.ToString(CultureInfo.InvariantCulture), input);
        if (input.Tenant != Tenant || input.Environment != fence.EnvironmentId || input.Ledger != row.Ledger ||
            input.WorkId != row.Work || input.Revision != row.Revision || input.NegativeRule != "PENDING_MISSING_LAYERS" ||
            journal.Actor != s.Actor || journal.Contract != WaitingContract || journal.State != "COMMITTED" ||
            !journal.Objects.SequenceEqual([row.Ledger, row.Work]) || journal.Input == null ||
            !MainOwnerOperationJournalV1.Matches(journal, journal.Input) ||
            !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(journal.Input), registration) ||
            !JsonElement.DeepEquals(Element(proof), prepared.GetProperty("proof")) ||
            !JsonElement.DeepEquals(prepared, durable.GetProperty("prepared")) || durable.GetProperty("kind").GetString() != "PENDING" ||
            prepared.GetProperty("plan").GetProperty("state").GetString() != "PENDING" ||
            registration.GetProperty("binding").GetProperty("commandId").GetGuid() != row.Command ||
            Hash(registration.GetProperty("binding")) != prepared.GetProperty("bindingDigest").GetString() ||
            uow == Guid.Empty || !JsonElement.DeepEquals(checkpoint, WaitingCheckpoint(row.Command, uow, prepared))) throw Corrupt();
        return new(row.Ledger, row.Work, row.Command, prepared, checkpoint);
    }

    private async Task<JsonElement> ReadWaiting(Session s, WaitingWork waiting, JsonElement? scope, JsonElement? replay,
        CancellationToken ct)
    {
        var prepared = waiting.Prepared;
        var registration = prepared.GetProperty("registration");
        var trusted = registration.GetProperty("binding").GetProperty("scope");
        await RequireMeasurementRead(s, waiting.Ledger, trusted, prepared, scope, replay, ct);
        if (replay.HasValue && !JsonElement.DeepEquals(replay.Value, registration)) throw Stale("COMMAND_BINDING_CONFLICT");
        var completed = await Applied(waiting.Ledger, waiting.Work, ct);
        string status;
        long currentRevision;
        if (completed is { } next)
        {
            var terminal = await ReadTerminal(s, next, trusted, null, waiting.Ledger, waiting.Work, ct);
            var request = terminal.GetProperty("prepared").GetProperty("request");
            if (request.GetProperty("expected").GetProperty("pendingCommandId").GetGuid() != waiting.Command) throw Corrupt();
            currentRevision = terminal.GetProperty("current").GetProperty("currentRevision").GetInt64();
            status = terminal.GetProperty("result").GetProperty("plan").GetProperty("state").GetString()!;
        }
        else
        {
            var snapshot = await db.Database.SqlQueryRaw<string>("""SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync(ct);
            var head = await MeasureInput(waiting.Ledger, waiting.Work, snapshot, ct) ?? throw Hidden();
            var input = ReadWire<MeasureInputV1>(head.Original);
            if (input.Tenant != Tenant || input.Environment != fence.EnvironmentId || input.Ledger != waiting.Ledger ||
                input.WorkId != waiting.Work || !JsonElement.DeepEquals(Element(input.Scope), trusted)) throw Hidden();
            currentRevision = head.Revision;
            status = currentRevision == prepared.GetProperty("sourceRevision").GetInt64() &&
                input.Qualification == "QUALIFIED" && input.ExpiresAt > await Now(ct) ? "PENDING" : "CORRECTION_PENDING";
        }
        return Element(new { kind = "PENDING", prepared, waiting.Checkpoint,
            current = new { status, currentRevision, completedCommandId = completed } });
    }
}
