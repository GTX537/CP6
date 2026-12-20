using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

// 拒绝原件保留请求自报范围，索引和查询只使用当前主体实际可见的分区。
internal static class InventoryFailureV1
{
    private sealed record Entry(string Name, byte[] Body);
    private static JsonElement Row(object row) => JsonSerializer.SerializeToElement(row);
    private static string Canonical(object value) => Encoding.UTF8.GetString(FinanceCostCommandCanonicalV1.Bytes(value));
    internal static bool MatchesBody(JsonElement input)
    {
        var content = input.EnumerateObject().Where(p => p.Name != "binding").ToDictionary(p => p.Name, p => p.Value);
        var binding = input.GetProperty("binding");
        return content.TryGetValue("expected", out var expected) &&
            Hash(new { operation = "INV-C01", bodyWithoutBinding = content }) == binding.GetProperty("bodyDigest").GetString() &&
            Hash(expected) == binding.GetProperty("expectedDigest").GetString();
    }

    private static Dictionary<string, JsonElement> Create(JsonElement trusted, JsonElement request,
        Guid command, Guid failure, Guid receipt, Guid uow, DateTimeOffset at, out JsonElement query)
    {
        var binding = request.GetProperty("binding");
        var asserted = binding.GetProperty("scope");
        var mismatch = trusted.EnumerateObject().FirstOrDefault(p =>
            !asserted.TryGetProperty(p.Name, out var raw) || !JsonElement.DeepEquals(p.Value, raw));
        if (JsonElement.DeepEquals(asserted, trusted) || Uuid(binding, "commandId") != command || !MatchesBody(request))
            throw Corrupt();
        var problem = new { status = 422, code = "SCOPE_CONFLICT", retry = "NONE", originalQuery = (string?)null,
            traceId = Id(failure), issues = new[] { new { path = "/binding/scope/" + mismatch.Name, code = "TRUSTED_SCOPE_MISMATCH" } } };
        var scope = Hash(trusted);
        var digest = Hash(problem);
        var bound = Hash(binding);
        var target = $"failure/{command:D}";
        var resultRef = new FulfilmentRefV1(Owner, target, "1", digest);
        var receiptBody = new { receiptId = receipt, commandId = command, bindingDigest = bound, resultRef, resultDigest = digest,
            uowId = uow, terminalAt = at };
        query = Element(new { status = "FAILED_NO_EFFECT", bindingDigest = bound, problem, receipt = receiptBody });
        return new()
        {
            ["CommandBinding"] = Row(new { ScopeDigest = scope, CommandId = command, BindingDigest = bound,
                CanonicalCommandBindingUtf8 = Canonical(binding) }),
            ["ObjectIdentity"] = Row(new { ScopeDigest = scope, ObjectType = "CommandFailure", ObjectId = target, InternalId = failure }),
            ["CommandTerminalSlot"] = Row(new { ScopeDigest = scope, CommandId = command, ReceiptKind = "TERMINAL",
                ReceiptId = receipt, BindingDigest = bound, ResultDigest = digest, UowId = uow, TerminalAt = at, State = "FAILED_NO_EFFECT" }),
            ["TerminalCommandReceipt"] = Row(new { ScopeDigest = scope, CommandId = command, ReceiptKind = "TERMINAL",
                ReceiptId = receipt, ResultObjectId = target, BindingDigest = bound, ResultDigest = digest,
                UowId = uow, TerminalAt = at, State = "FAILED_NO_EFFECT" }),
            ["CommandFailure"] = Row(new { FailureId = failure, ScopeDigest = scope, RequestScopeDigest = Hash(asserted),
                CommandId = command, CanonicalRequestUtf8 = Canonical(request), CanonicalCommandBindingUtf8 = Canonical(binding),
                CommandBindingDigest = bound, RequestBodyDigest = binding.GetProperty("bodyDigest"),
                ExpectedDigest = binding.GetProperty("expectedDigest"), ProblemCode = problem.code, CanonicalProblemUtf8 = Canonical(problem),
                ProblemDigest = digest, QueryIdentityDigest = Hash(new { scope = trusted, commandId = command }), RecordedAt = at,
                ObjectType = "CommandFailure", ObjectId = target, FailureState = "FAILED_NO_EFFECT",
                ReceiptKind = "TERMINAL", ReceiptId = receipt, FailureUowId = uow, TerminalAt = at }),
            ["Audit"] = Row(new { ScopeDigest = scope, CommandId = command, ReceiptId = receipt,
                ObjectId = target, BindingDigest = bound, ResultDigest = digest, RecordedAt = at })
        };
    }

    internal static async Task<JsonElement> Store(CP6Context db, Guid actor, Guid command, ReceiptEvidenceTargetV1 target,
        InventoryScopeV1 scope, JsonElement input, DateTimeOffset at, CancellationToken ct)
    {
        var rows = Create(Element(scope), input, command, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), at, out var query);
        foreach (var (name, row) in rows)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_inv_v1.failed_history(tenant_id,command_id,table_name,original)
                VALUES({db.CurrentTenantId},{command},{name},{Bytes(row)})
                """, ct);
        await new MainOwnerOperationJournalV1(db).Store(Owner, "INV-C01", command, actor, Encoding.UTF8.GetBytes(input.GetRawText()),
            query, [target.Ledger, target.Receipt, target.Part], rows["Audit"], ct);
        return Outcome(query, false);
    }

    internal static JsonElement Outcome(JsonElement query, bool replayed) => Element(new
    {
        kind = "FAILED_NO_EFFECT", problem = query.GetProperty("problem"), originalReceipt = (object?)null,
        invocation = new { replayed, persisted = false, originalReceiptQuery = QueryPath }
    });

    internal static async Task<Dictionary<string, JsonElement>> Rows(CP6Context db, Guid command, CancellationToken ct) =>
        (await db.Database.SqlQuery<Entry>($"""
            SELECT table_name AS "Name",original AS "Body" FROM cp6_fin_inv_v1.failed_history
            WHERE tenant_id={db.CurrentTenantId} AND command_id={command}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).ToArrayAsync(ct)).ToDictionary(r => r.Name, r => JsonSerializer.Deserialize<JsonElement>(r.Body));

    internal static JsonElement Rebuild(Dictionary<string, JsonElement> rows, JsonElement trusted, Guid command)
    {
        try
        {
            var failure = rows["CommandFailure"];
            var request = JsonSerializer.Deserialize<JsonElement>(failure.GetProperty("CanonicalRequestUtf8").GetString()!);
            var expected = Create(trusted, request, command, rows["ObjectIdentity"].GetProperty("InternalId").GetGuid(),
                rows["CommandTerminalSlot"].GetProperty("ReceiptId").GetGuid(),
                failure.GetProperty("FailureUowId").GetGuid(), failure.GetProperty("RecordedAt").GetDateTimeOffset(), out var query);
            if (rows.Count != expected.Count || expected.Any(r => !JsonElement.DeepEquals(r.Value, rows[r.Key]))) throw Corrupt();
            return query;
        }
        catch (Exception e) when (e is KeyNotFoundException or FormatException or JsonException or ArgumentException ||
            e.GetType() == typeof(InvalidOperationException)) { throw Corrupt(); }
    }
}

public sealed partial class InventoryValuationOwnerV1
{
    private async Task<JsonElement> ReadFailure(Session session, Guid command, JsonElement? scope, string? operation,
        JsonElement? replay, bool query, CancellationToken ct)
    {
        var stored = await new MainOwnerOperationJournalV1(db).ReadCommitted(Owner, command, ct);
        if (stored == null || stored.Actor != session.Actor || stored.Contract != "INV-C01" || stored.Input == null ||
            stored.Objects is not [var ledger, var receipt, var part]) throw Hidden();
        var book = session.Ledger(ledger);
        var gr = await purchase.ReadReceiptHistoryWithinOwnerAsync(session.Reader, receipt, ct);
        var request = await new InboundReceiptStoreV1(db).ByPurchase(gr.Id, ct) ?? throw Hidden();
        var posted = await inbound.QueryWithinOwnerAsync(session.Reader, request.Id, purchase, ct);
        if (posted.Status != "POSTED" || posted.StockResult?.OperationId != gr.StockOperation ||
            request.EnvironmentId != fence.EnvironmentId || !gr.Parts.Any(p => p.Id == part)) throw Hidden();
        var frozen = await new GoodsReceiptStoreV1(db).Receipt(receipt, await new GoodsReceiptStoreV1(db).Capture(ct), ct)
            ?? throw Hidden();
        var site = GoodsReceiptStoreV1.Read<GoodsReceiptFrozenV1>(frozen.Body).Site;
        var trusted = Element(new InventoryScopeV1(Id(Tenant), book.LegalEntityKey, book.LedgerKey, site));
        if (scope.HasValue && !JsonElement.DeepEquals(scope.Value, trusted)) throw Hidden();
        var original = InventoryFailureV1.Rebuild(await InventoryFailureV1.Rows(db, command, ct), trusted, command);
        if (!JsonElement.DeepEquals(original, JsonSerializer.Deserialize<JsonElement>(stored.Result))) throw Corrupt();
        if (operation != null && (operation != stored.Contract ||
            !JsonElement.DeepEquals(replay!.Value, JsonSerializer.Deserialize<JsonElement>(stored.Input)))) throw Stale("COMMAND_BINDING_CONFLICT");
        return query ? original : InventoryFailureV1.Outcome(original, true);
    }
}
