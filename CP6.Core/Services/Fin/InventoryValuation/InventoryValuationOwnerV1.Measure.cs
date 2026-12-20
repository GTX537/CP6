using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed partial class InventoryValuationOwnerV1
{
    private const string MeasureContract = "FIN-INV-MEASUREMENT/1";
    private sealed record Intent(Guid Ledger, Guid Work, DateTimeOffset At, string Snapshot, byte[] Original);

    private async Task<Guid?> Applied(Guid ledger, Guid work, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid?>($"""
            SELECT command_id AS "Value" FROM cp6_fin_inv_v1.measure_results
            WHERE tenant_id={Tenant} AND ledger_id={ledger} AND work_id={work}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);

    public async Task<JsonElement> PrepareMeasurementAsync(Guid ledger, Guid work, CancellationToken ct)
    {
        var result = await Transaction(false, async s =>
        {
            s.Ledger(ledger);
            await PinWork(work, ct);
            var existing = await Applied(ledger, work, ct);
            if (existing.HasValue) return (existing, default(JsonElement));
            owner.RequireOriginalFinanceActor();
            _ = await s.Reader.ActionAsync(OperationsOwnerV1.FinCost, "inventory-measure", ct);
            var command = Guid.NewGuid();
            var cut = await db.Database.SqlQueryRaw<Cut>("""
                SELECT pg_current_snapshot()::text AS "Snapshot",clock_timestamp() AS "At"
                """).SingleAsync(ct);
            var waiting = await Waiting(s, ledger, work, null, ct);
            var frame = await ResolveMeasurement(s, ledger, work, command, cut, waiting, ct);
            if (waiting != null && frame.Calculation.Plan.State == "PENDING")
                return ((Guid?)waiting.Command, default(JsonElement));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_inv_v1.measure_preparations(tenant_id,environment_id,ledger_id,work_id,revision,
                  actor_id,command_id,observed_at,knowledge_cut,original)
                VALUES({Tenant},{fence.EnvironmentId},{ledger},{work},{frame.Input.Revision},{s.Actor},{command},
                  {cut.At},{cut.Snapshot}::pg_snapshot,{Bytes(frame.Prepared)})
                """, ct);
            return (existing, frame.Prepared);
        }, ct);
        if (result.Item1 is { } original) return await ReadMeasurement(original, null, null, ledger, work, ct);
        return Element(new { kind = "PREPARED", prepared = result.Item2 });
    }

    public async Task<JsonElement> MeasureAsync(JsonElement input, CancellationToken ct)
    {
        var body = Parse(input);
        if (!body.TryGetProperty("binding", out var binding)) throw Invalid();
        var command = Uuid(binding, "commandId");
        var response = await Transaction<JsonElement?>(false, async s =>
        {
            var ledgers = s.Books.Select(b => b.Id).ToArray();
            var intent = await db.Database.SqlQuery<Intent>($"""
                SELECT ledger_id AS "Ledger", work_id AS "Work", observed_at AS "At",
                    knowledge_cut::text AS "Snapshot",original AS "Original"
                FROM cp6_fin_inv_v1.measure_preparations WHERE tenant_id={Tenant} AND environment_id={fence.EnvironmentId}
                  AND ledger_id=ANY({ledgers}) AND actor_id={s.Actor} AND command_id={command}
                  AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                """).SingleOrDefaultAsync(ct) ?? throw Hidden();
            s.Ledger(intent.Ledger);
            if (Uuid(body, "ledgerId") != intent.Ledger || Uuid(body, "workId") != intent.Work ||
                !binding.TryGetProperty("scope", out var assertedScope)) throw Hidden();
            await PinWork(intent.Work, ct);
            if (await Applied(intent.Ledger, intent.Work, ct) != null) return null;
            var waiting = await Waiting(s, intent.Ledger, intent.Work, null, ct);
            if (waiting?.Command == command) return null;
            owner.RequireOriginalFinanceActor();
            _ = await s.Reader.ActionAsync(OperationsOwnerV1.FinCost, "inventory-measure", ct);
            var cut = new Cut(intent.Snapshot, intent.At);
            var prior = JsonSerializer.Deserialize<JsonElement>(intent.Original);
            var frame = await ResolveMeasurement(s, intent.Ledger, intent.Work, command, cut, waiting, ct);
            if (!JsonElement.DeepEquals(assertedScope, Element(frame.Input.Scope))) throw Hidden();
            var register = prior.GetProperty("plan").GetProperty("state").GetString() == "PENDING";
            if (register && waiting != null) throw Stale("BUSINESS_EFFECT_CONFLICT");
            if (!prior.TryGetProperty(register ? "registration" : "request", out var expected) ||
                !JsonElement.DeepEquals(body, expected)) throw Stale("COMMAND_BINDING_CONFLICT");
            if (!JsonElement.DeepEquals(prior, frame.Prepared)) throw Stale();
            if (register) return await RegisterWaiting(s, command, frame, body, ct);
            if (frame.Calculation.Plan.Reason != null) throw Stale();
            return await StoreMeasurement(s, command, frame, body, ct);
        }, ct);
        if (response.HasValue) return response.Value;
        return await ReadMeasurement(command, null, body, Uuid(body, "ledgerId"), Uuid(body, "workId"), ct);
    }

    private async Task<JsonElement> StoreMeasurement(Session s, Guid command, MeasureFrame frame, JsonElement body, CancellationToken ct)
    {
        var i = frame.Input;
        var plan = frame.Calculation.Plan;
        var snapshot = plan.PoolAfter ?? throw Stale();
        var uow = Guid.NewGuid();
        var effect = Guid.NewGuid();
        var terminalAt = await Now(ct);
        var stable = Hash(new { i.Tenant, i.Ledger, i.WorkId, purpose = "INVENTORY_MEASUREMENT" });
        var proof = frame.Prepared.GetProperty("proof");
        var bindingDigest = Hash(body.GetProperty("binding"));
        var result = Sealed(new { effectId = effect, stableEffectKey = stable, ledgerId = i.Ledger, i.WorkId,
            proof, plan, planDigest = Hash(plan), uowId = uow, terminalAt }, "resultDigest");
        var digest = result.GetProperty("resultDigest").GetString()!;
        var receipt = Element(new { receiptId = Guid.NewGuid(), commandId = command, bindingDigest, resultDigest = digest,
            resultRef = new FulfilmentRefV1(Owner, Id(effect), "1", digest), uowId = uow, terminalAt });
        var checkpoint = new { command, uow, effect, bindingDigest, state = "COMMITTED" };
        var durable = Element(new { kind = "TERMINAL", prepared = frame.Prepared, result, receipt });
        var original = Bytes(body);
        await AdvancePool(i.Ledger, snapshot, frame.Calculation.After, uow, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_inv_v1.measure_results(tenant_id,ledger_id,work_id,command_id,actor_id,uow_id,effect_id,
              stable_key,occurred_at,pool_key,pool_revision,original,receipt,result,checkpoint)
            VALUES({Tenant},{i.Ledger},{i.WorkId},{command},{s.Actor},{uow},{effect},{stable},{i.OccurredAt},
              {i.PoolKey},{snapshot.RevisionNumber},{original},{Bytes(receipt)},{Bytes(result)},{Bytes(checkpoint)})
            """, ct);
        foreach (var use in plan.Uses.Where(u => u.ReceiptId != Guid.Empty))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_inv_v1.measure_uses(tenant_id,ledger_id,effect_id,uow_id,layer_id,layer_version,original)
                VALUES({Tenant},{i.Ledger},{effect},{uow},{use.LayerId},{use.LayerVersion},{Bytes(use)})
                """, ct);
        var notice = new { kind = "INVENTORY_MEASURED", effectId = effect, i.WorkId, i.Ledger, uowId = uow,
            resultDigest = digest, plan.State, plan.Variance, varianceCandidate = plan.Lines.Where(l => l.Kind == "VARIANCE").ToArray() };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_inv_v1.measure_outbox VALUES({Tenant},{i.Ledger},{effect},{uow},{Bytes(notice)})
            """, ct);
        await new MainOwnerOperationJournalV1(db).Store(Owner, MeasureContract, command, s.Actor, original, durable,
            [i.Ledger, i.WorkId, effect], new { uow, bindingDigest, i.Revision, stable, s.Reader.ReadScopeVersion }, ct);
        return durable;
    }

    public Task<JsonElement> OriginalMeasurementAsync(JsonElement input, CancellationToken ct)
    {
        var body = Parse(input);
        if (body.EnumerateObject().Count() != 2 || !body.TryGetProperty("scope", out var scope)) throw Invalid();
        return ReadMeasurement(Uuid(body, "commandId"), scope, null, null, null, ct);
    }

    private sealed record MeasureStored(Guid Ledger, Guid Work, Guid Command, Guid Effect, Guid Uow, byte[] Original,
        byte[] Prepared, byte[] Receipt, byte[] Result, byte[] Checkpoint, long SourceRevision, long CurrentRevision,
        long PoolRevision, byte[] CurrentInput);

    private Task<JsonElement> ReadMeasurement(Guid command, JsonElement? scope, JsonElement? replay, Guid? ledger,
        Guid? work, CancellationToken ct) => Transaction(true, async s =>
    {
        var waiting = await Waiting(s, ledger, work, command, ct);
        if (waiting != null) return await ReadWaiting(s, waiting, scope, replay, ct);
        return await ReadTerminal(s, command, scope, replay, ledger, work, ct);
    }, ct);

    private async Task<JsonElement> ReadTerminal(Session s, Guid command, JsonElement? scope, JsonElement? replay,
        Guid? ledger, Guid? work, CancellationToken ct)
    {
        var ledgers = s.Books.Select(b => b.Id).ToArray();
        var row = await db.Database.SqlQuery<MeasureStored>($"""
            SELECT r.ledger_id AS "Ledger", r.work_id AS "Work", r.command_id AS "Command", r.effect_id AS "Effect",
              r.uow_id AS "Uow", r.original AS "Original", p.original AS "Prepared", r.receipt AS "Receipt",
              r.result AS "Result", r.checkpoint AS "Checkpoint", p.revision AS "SourceRevision",
              a.revision AS "CurrentRevision", a.original AS "CurrentInput", h.revision AS "PoolRevision"
            FROM cp6_fin_inv_v1.measure_results r
            JOIN cp6_fin_inv_v1.measure_preparations p USING(tenant_id,ledger_id,work_id,command_id,actor_id)
            JOIN cp6_fin_inv_v1.pool_heads h USING(tenant_id,ledger_id,pool_key)
            JOIN LATERAL (SELECT revision,original FROM cp6_fin_inv_v1.measure_inputs x
              WHERE (x.tenant_id,x.ledger_id,x.environment_id,x.work_id)=(p.tenant_id,p.ledger_id,p.environment_id,p.work_id)
                AND x.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() ORDER BY revision DESC LIMIT 1) a ON true
            WHERE r.tenant_id={Tenant} AND r.actor_id={s.Actor} AND r.ledger_id=ANY({ledgers})
              AND p.environment_id={fence.EnvironmentId} AND r.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND (r.command_id={command} OR (r.ledger_id={ledger} AND r.work_id={work}))
            """).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var body = JsonSerializer.Deserialize<JsonElement>(row.Original);
        var binding = body.GetProperty("binding");
        var trusted = binding.GetProperty("scope");
        if (ledger != null && (ledger != row.Ledger || work != row.Work)) throw Hidden();
        var prepared = JsonSerializer.Deserialize<JsonElement>(row.Prepared);
        var plan = prepared.GetProperty("plan");
        await RequireMeasurementRead(s, row.Ledger, trusted, prepared, scope, replay, ct);
        if (command != row.Command) throw Stale("BUSINESS_EFFECT_CONFLICT");
        if (replay != null && !JsonElement.DeepEquals(replay.Value, body)) throw Stale("COMMAND_BINDING_CONFLICT");
        var journal = await new MainOwnerOperationJournalV1(db).ReadCommitted(Owner, command, ct) ?? throw Corrupt();
        var durable = JsonSerializer.Deserialize<JsonElement>(journal.Result);
        var receipt = JsonSerializer.Deserialize<JsonElement>(row.Receipt);
        var result = JsonSerializer.Deserialize<JsonElement>(row.Result);
        var checkpoint = JsonSerializer.Deserialize<JsonElement>(row.Checkpoint);
        var digest = Hash(result.EnumerateObject().Where(p => p.Name != "resultDigest").ToDictionary(p => p.Name, p => p.Value));
        if (journal.Actor != s.Actor || journal.Contract != MeasureContract || journal.State != "COMMITTED" ||
            !journal.Objects.SequenceEqual([row.Ledger, row.Work, row.Effect]) || !MainOwnerOperationJournalV1.Matches(journal, row.Original) ||
            !JsonElement.DeepEquals(durable.GetProperty("prepared"), prepared) || !JsonElement.DeepEquals(prepared.GetProperty("request"), body) ||
            !JsonElement.DeepEquals(durable.GetProperty("result"), result) || !JsonElement.DeepEquals(durable.GetProperty("receipt"), receipt) ||
            !JsonElement.DeepEquals(plan, result.GetProperty("plan")) || Hash(plan) != result.GetProperty("planDigest").GetString() ||
            digest != result.GetProperty("resultDigest").GetString() || digest != receipt.GetProperty("resultDigest").GetString() ||
            !JsonElement.DeepEquals(receipt.GetProperty("resultRef"), Element(new FulfilmentRefV1(Owner, Id(row.Effect), "1", digest))) ||
            result.GetProperty("effectId").GetGuid() != row.Effect || receipt.GetProperty("commandId").GetGuid() != command ||
            Hash(binding) != receipt.GetProperty("bindingDigest").GetString() || checkpoint.GetProperty("state").GetString() != "COMMITTED" ||
            checkpoint.GetProperty("command").GetGuid() != command || checkpoint.GetProperty("effect").GetGuid() != row.Effect ||
            checkpoint.GetProperty("bindingDigest").GetString() != Hash(binding) || checkpoint.GetProperty("uow").GetGuid() != row.Uow ||
            receipt.GetProperty("uowId").GetGuid() != row.Uow || result.GetProperty("uowId").GetGuid() != row.Uow) throw Corrupt();
        var current = ReadWire<MeasureInputV1>(row.CurrentInput);
        if (current.Tenant != Tenant || current.Ledger != row.Ledger || current.WorkId != row.Work ||
            current.Environment != fence.EnvironmentId || !JsonElement.DeepEquals(Element(current.Scope), trusted)) throw Hidden();
        var status = row.CurrentRevision != row.SourceRevision || current.Qualification != "QUALIFIED" ||
            current.ExpiresAt <= await Now(ct) ? "CORRECTION_PENDING" : "CURRENT";
        return Element(new { kind = "TERMINAL", prepared, receipt, result,
            current = new { status, row.CurrentRevision, row.PoolRevision } });
    }

    private async Task RequireMeasurementRead(Session s, Guid ledger, JsonElement trusted, JsonElement prepared,
        JsonElement? scope, JsonElement? replay, CancellationToken ct)
    {
        var book = s.Ledger(ledger);
        if (scope is { } actual && !JsonElement.DeepEquals(trusted, actual) ||
            trusted.GetProperty("tenantKey").GetGuid() != Tenant || trusted.GetProperty("companyKey").GetString() != book.LegalEntityKey ||
            trusted.GetProperty("ledgerKey").GetString() != book.LedgerKey ||
            replay is { } retried && !JsonElement.DeepEquals(retried.GetProperty("binding").GetProperty("scope"), trusted)) throw Hidden();
        foreach (var group in prepared.GetProperty("origins").EnumerateArray().GroupBy(x => x.GetProperty("receiptId").GetGuid()))
        {
            if (group.Key == Guid.Empty) throw Corrupt();
            var gr = await purchase.ReadReceiptHistoryWithinOwnerAsync(s.Reader, group.Key, ct);
            var request = await new InboundReceiptStoreV1(db).ByPurchase(gr.Id, ct) ?? throw Hidden();
            var posted = await inbound.QueryWithinOwnerAsync(s.Reader, request.Id, purchase, ct);
            if (request.EnvironmentId != fence.EnvironmentId || posted is not { Status: "POSTED", StockResult.Result.Roots: { } roots } ||
                posted.StockResult.OperationId != gr.StockOperation || group.Any(use => !roots.Any(root =>
                    Guid.TryParse(root.LineKey, out var id) && id == use.GetProperty("partId").GetGuid()))) throw Hidden();
        }
    }
}
