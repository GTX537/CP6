using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed partial class InventoryValuationOwnerV1
{
    private sealed record Stored(Guid Ledger, Guid ReceiptId, Guid Part, Guid Uow, string Scope, string Binding,
        string Operation, byte[] Body, string State, byte[] Checkpoint, byte[]? Receipt, byte[]? Result,
        Guid? Effect, byte[]? Value, string? Digest);

    private Task<bool> Existing(Session session, Guid command, Guid ledger, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_fin_inv_v1.commands WHERE tenant_id={Tenant} AND ledger_id={ledger}
              AND actor_id={session.Actor} AND command_id={command}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              UNION ALL SELECT FROM cp6_fin_inv_v1.failed_history WHERE tenant_id={Tenant} AND command_id={command}
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct);

    public Task<JsonElement> QueryAsync(JsonElement input, CancellationToken ct) => Query(input, true, ct);
    public Task<JsonElement> OriginalAsync(JsonElement input, CancellationToken ct) => Query(input, false, ct);

    private Task<JsonElement> Query(JsonElement input, bool query, CancellationToken ct)
    {
        var body = Parse(input);
        if (body.EnumerateObject().Count() != 2 || !body.TryGetProperty("scope", out var scope)) throw Invalid();
        return Read(Uuid(body, "commandId"), scope, null, null, query, ct);
    }

    private Task<JsonElement> Read(Guid command, JsonElement? scope, string? operation, JsonElement? replay,
        bool query, CancellationToken ct) => Transaction(true, session =>
            ReadWithin(session, command, scope, operation, replay, query, ct), ct);

    private async Task<JsonElement> ReadWithin(Session session, Guid command, JsonElement? scope, string? operation,
        JsonElement? replay, bool query, CancellationToken ct)
    {
        var ledgers = session.Books.Select(b => b.Id).ToArray();
        var row = await db.Database.SqlQuery<Stored>($"""
            SELECT c.ledger_id AS "Ledger",c.receipt_id AS "ReceiptId",c.part_id AS "Part",c.uow_id AS "Uow",
              c.scope_digest AS "Scope",c.binding_digest AS "Binding",c.operation AS "Operation",c.original AS "Body",
              k.state AS "State",k.original AS "Checkpoint",s.receipt AS "Receipt",s.result AS "Result",
              s.effect_id AS "Effect",e.result AS "Value",e.result_digest AS "Digest"
            FROM cp6_fin_inv_v1.commands c
            JOIN cp6_fin_inv_v1.checkpoints k USING(tenant_id,ledger_id,command_id,uow_id)
            LEFT JOIN cp6_fin_inv_v1.terminal_slots s USING(tenant_id,ledger_id,command_id,uow_id)
            LEFT JOIN cp6_fin_inv_v1.effects e ON (e.tenant_id,e.ledger_id,e.effect_id,e.part_id)=
              (c.tenant_id,c.ledger_id,s.effect_id,c.part_id)
            WHERE c.tenant_id={Tenant} AND c.ledger_id=ANY({ledgers}) AND c.command_id={command}
              AND c.actor_id={session.Actor} AND c.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (row == null) return await ReadFailure(session, command, scope, operation, replay, query, ct);
        var book = session.Ledger(row.Ledger);
        var gr = await purchase.ReadReceiptHistoryWithinOwnerAsync(session.Reader, row.ReceiptId, ct);
        var request = await new InboundReceiptStoreV1(db).ByPurchase(gr.Id, ct) ?? throw Hidden();
        var posted = await inbound.QueryWithinOwnerAsync(session.Reader, request.Id, purchase, ct);
        if (posted is not { Status: "POSTED", StockResult.Result.Roots: { } roots } ||
            posted.StockResult.OperationId != gr.StockOperation || !roots.Any(x => Guid.TryParse(x.LineKey, out var id) && id == row.Part))
            throw Hidden();
        var body = JsonSerializer.Deserialize<JsonElement>(row.Body);
        var binding = body.GetProperty("binding");
        var trusted = binding.GetProperty("scope");
        if (scope is { } requested && !JsonElement.DeepEquals(requested, trusted) ||
            trusted.GetProperty("tenantKey").GetGuid() != Tenant || trusted.GetProperty("companyKey").GetString() != book.LegalEntityKey ||
            trusted.GetProperty("ledgerKey").GetString() != book.LedgerKey || request.EnvironmentId != fence.EnvironmentId)
            throw Hidden();
        if (operation != null && (operation != row.Operation || !JsonElement.DeepEquals(body, replay!.Value)))
            throw Stale("COMMAND_BINDING_CONFLICT");
        var journal = await new MainOwnerOperationJournalV1(db).ReadCommitted(Owner, command, ct) ?? throw Corrupt();
        if (journal.Actor != session.Actor || journal.Contract != row.Operation || journal.State != "COMMITTED" ||
            !journal.Objects.SequenceEqual([row.Ledger, gr.Id, row.Part]) || !MainOwnerOperationJournalV1.Matches(journal, row.Body) ||
            Hash(binding) != row.Binding || Hash(trusted) != row.Scope || Uuid(binding, "commandId") != command) throw Corrupt();
        var durable = JsonSerializer.Deserialize<JsonElement>(journal.Result);
        var checkpoint = JsonSerializer.Deserialize<JsonElement>(row.Checkpoint);
        if (row.State == "WAITING_DEPENDENCY")
        {
            if (row.Receipt != null || row.Result != null || checkpoint.GetProperty("workId").GetGuid() != row.Uow ||
                !JsonElement.DeepEquals(durable.GetProperty("work"), checkpoint)) throw Corrupt();
            return query ? Element(new { status = "PENDING", bindingDigest = row.Binding, work = checkpoint, query = QueryPath }) : durable;
        }
        if (row.Receipt == null || row.Result == null) throw Corrupt();
        var receipt = JsonSerializer.Deserialize<JsonElement>(row.Receipt);
        var result = JsonSerializer.Deserialize<JsonElement>(row.Result);
        if (!JsonElement.DeepEquals(receipt, durable.GetProperty("receipt")) || !JsonElement.DeepEquals(result, durable.GetProperty("result")) ||
            receipt.GetProperty("commandId").GetGuid() != command || receipt.GetProperty("bindingDigest").GetString() != row.Binding ||
            receipt.GetProperty("uowId").GetGuid() != row.Uow || checkpoint.GetProperty("uowId").GetGuid() != row.Uow ||
            receipt.GetProperty("resultDigest").GetString() != result.GetProperty("resultDigest").GetString() ||
            row.Operation == "INV-C02" && (row.Value == null || !row.Value.AsSpan().SequenceEqual(row.Result) ||
                row.Digest != result.GetProperty("resultDigest").GetString() || row.Effect != result.GetProperty("effectId").GetGuid() ||
                result.GetProperty("portionKey").GetGuid() != row.Part) ||
            row.Operation == "INV-C01" && (result.GetProperty("uowId").GetGuid() != row.Uow ||
                !JsonElement.DeepEquals(result.GetProperty("sourceFactRef"), receipt.GetProperty("sourceFactRef"))))
            throw Corrupt();
        return query ? Element(new { status = "COMMITTED", bindingDigest = row.Binding, receipt }) :
            Element(new { kind = "TERMINAL", result, receipt, invocation = Invocation(true) });
    }

    private sealed record HistoryRow(Guid Command, string Binding, byte[] Body, byte[]? Candidate);

    private async Task<InventoryReceiptHistoryV1?> ReceiptHistory(Session session, InventoryPreparationV1 p,
        Current current, InventoryScopeV1 scope, Guid actor, CancellationToken ct)
    {
        if (session.Actor != actor) throw Hidden();
        session.Ledger(p.LedgerId);
        var operation = current.Effect.HasValue ? "INV-C02" : "INV-C01";
        var row = await db.Database.SqlQuery<HistoryRow>($"""
            SELECT c.command_id AS "Command",c.binding_digest AS "Binding",c.original AS "Body",
              l.grni_candidate AS "Candidate"
            FROM cp6_fin_inv_v1.commands c
            LEFT JOIN cp6_fin_inv_v1.layers l ON (l.tenant_id,l.ledger_id,l.uow_id)=(c.tenant_id,c.ledger_id,c.uow_id)
              AND l.effect_id={current.Effect}
            WHERE c.tenant_id={Tenant} AND c.ledger_id={p.LedgerId} AND c.receipt_id={p.ReceiptId}
              AND c.part_id={p.PartId} AND c.uow_id={current.Uow} AND c.operation={operation}
              AND c.actor_id={session.Actor} AND c.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        // 沿用原键的本人披露限制，其他经办人仍可按当前授予的动作续办。
        if (row == null) return null;
        var request = JsonSerializer.Deserialize<JsonElement>(row.Body);
        var outcome = await ReadWithin(session, row.Command, Element(scope), operation, request, false, ct);
        var title = request.GetProperty("ownership");
        if (!JsonElement.DeepEquals(request.GetProperty("portion"), p.Portion) ||
            !JsonElement.DeepEquals(title, JsonSerializer.Deserialize<JsonElement>(current.Ownership))) throw Corrupt();
        var titleRef = Ref(Owner, title.GetProperty("snapshotId").GetString()!,
            current.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), title);
        JsonElement? candidate = null;
        if (current.Effect is { } effect)
        {
            var grni = JsonSerializer.Deserialize<JsonElement>(row.Candidate ?? throw Corrupt());
            var result = outcome.GetProperty("result");
            var lines = result.GetProperty("lines");
            if (result.GetProperty("effectId").GetGuid() != effect || result.GetProperty("uowId").GetGuid() != current.Uow ||
                lines.GetArrayLength() != 1 || lines[0].GetProperty("lineKey").GetGuid() != p.PartId ||
                grni.GetProperty("kind").GetString() != "GRNI_CANDIDATE" || grni.GetProperty("effectId").GetGuid() != effect ||
                grni.GetProperty("uowId").GetGuid() != current.Uow ||
                grni.GetProperty("layerId").GetGuid() != lines[0].GetProperty("layerRef").GetProperty("id").GetGuid() ||
                !JsonElement.DeepEquals(grni.GetProperty("amount"), lines[0].GetProperty("roundedAmount")) ||
                !JsonElement.DeepEquals(grni.GetProperty("portionRef"), Element(p.PortionRef)) ||
                !JsonElement.DeepEquals(grni.GetProperty("sourceRef"), Element(p.SourceFactRef))) throw Corrupt();
            candidate = grni;
        }
        return new(operation, row.Binding, request, titleRef, outcome, candidate);
    }
}
