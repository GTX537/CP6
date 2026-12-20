using System.Data;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed partial class InventoryValuationOwnerV1
{
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 owner;
    private readonly ScopeAuthorizationFenceV1 fence;
    private readonly GoodsReceiptProviderV1 purchase;
    private readonly InboundReceiptProtocolV1 inbound;
    private readonly ManufacturingFinanceScopeV1 finance;
    private Guid Tenant => db.CurrentTenantId;

    internal InventoryValuationOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
        GoodsReceiptProviderV1 purchase, InboundReceiptProtocolV1 inbound, ManufacturingFinanceScopeV1 finance) =>
        (this.db, this.owner, this.fence, this.purchase, this.inbound, this.finance) = (db, owner, fence, purchase, inbound, finance);

    public static void Register(IServiceCollection services) =>
        services.AddScoped(sp => new InventoryValuationOwnerV1(sp.GetRequiredService<CP6Context>(),
            sp.GetRequiredService<OperationsOwnerV1>(), sp.GetRequiredService<ScopeAuthorizationFenceV1>(),
            sp.GetRequiredService<GoodsReceiptProviderV1>(), ((InboundService)sp.GetRequiredService<IInboundService>()).ReceiptProtocol,
            sp.GetRequiredService<ManufacturingFinanceScopeV1>()));

    private sealed record Session(OperationsAccessV1 Reader, ScopeAuthorizationLeaseV1? Lease,
        ManufacturingFinanceScopeV1.LedgerRow[] Books)
    {
        internal Guid Actor => Reader.ActorId;
        internal Guid? Selected { get; private set; }
        internal ManufacturingFinanceScopeV1.LedgerRow Ledger(Guid id)
        {
            var book = Books.SingleOrDefault(x => x.Id == id) ?? throw Hidden();
            Selected = id;
            return book;
        }
    }

    private async Task<T> Transaction<T>(bool history, Func<Session, Task<T>> action, CancellationToken ct)
    {
        if (!owner.Owns(db) || !fence.Owns(db) || !db.Database.IsNpgsql() || Tenant == Guid.Empty ||
            db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges())
            throw new OrderPriceCorrectionException("OWNER_PARTICIPANT_UNPROVEN", 503);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(
                    history ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted, ct);
                if (history) await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
                var lease = history ? null : await fence.AcquireAsync(ct);
                var gate = await owner.AuthorityAsync(OperationsOwnerV1.FinCost, "inventory-read", ct);
                if (gate.Scope != 5) throw Hidden();
                var reader = new OperationsAccessV1(db, owner, gate);
                (await reader.SourceAsync(OperationsOwnerV1.Receipt, ct)).RequirePriceRead();
                (await reader.SourceAsync(OperationsOwnerV1.Stock, ct)).RequirePriceRead();
                var books = await finance.ListAsync(reader.ActorId, ct);
                if (books.Length == 0) throw Hidden();
                var session = new Session(reader, lease, books);
                var result = await action(session);
                // 采购回调会先比较 Scope 修订。最终披露权已丢失时，不能先返回能区分原件的版本冲突。
                var finalRead = await owner.AuthorityAsync(OperationsOwnerV1.FinCost, "inventory-read", ct);
                if (finalRead.Actor.UserId != reader.ActorId || finalRead.Scope != 5 ||
                    session.Selected is { } selected && !await finance.CanUseLedgerAsync(selected, reader.ActorId, ct)) throw Hidden();
                await owner.ValidateFinalAuthorityAsync(reader, reader.ActorId, ct);
                if (lease != null) await fence.ValidateAsync(lease, ct);
                ct.ThrowIfCancellationRequested();
                if (history) await tx.RollbackAsync(ct);
                else
                {
                    try { await tx.CommitAsync(ct); }
                    catch (Exception e) when (e.GetBaseException() is not PostgresException)
                    { throw new OrderPriceCorrectionException("RESULT_UNKNOWN", 503, e); }
                }
                return result;
            }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
            catch (ScopeAuthorizationExceptionV1 e) { throw new OrderPriceCorrectionException(e.Message, e.Status, e); }
            catch (Exception e) when (e.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" or "55P03" })
            {
                if (attempt >= 1) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, e);
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    public Task<JsonElement> OptionsAsync(CancellationToken ct) => Transaction(true, s =>
        Task.FromResult(Element(s.Books.Select(b => new { b.Id, b.LegalEntityKey, b.LedgerKey, b.Currency }))), ct);

    private async Task RequireBook(Session s, ManufacturingFinanceScopeV1.LedgerRow book, CancellationToken ct)
    {
        // 等待上游持门后，锁定当前成员与账套，不能只信首次定位结果。
        var authorized = await db.Database.SqlQuery<Guid>($"""
            SELECT l.id AS "Value" FROM cp6_fin_mfg_v1.ledgers l JOIN cp6_fin_mfg_v1.members m
              ON (l.tenant_id,l.id)=(m.tenant_id,m.ledger_id)
            WHERE l.tenant_id={Tenant} AND l.environment_id={book.EnvironmentId} AND l.id={book.Id}
              AND l.legal_entity_key={book.LegalEntityKey} AND l.ledger_key={book.LedgerKey}
              AND l.currency={book.Currency} AND l.enabled AND l.mode='REAL' AND m.subject_id={s.Actor} AND m.enabled
            FOR SHARE OF l,m
            """).SingleOrDefaultAsync(ct);
        if (authorized != book.Id || !Guid.TryParse(book.EnvironmentId, out var environment) || environment != fence.EnvironmentId)
            throw Hidden();
    }

    private sealed record Preparation(Guid Ledger, Guid Receipt, Guid Part, DateTimeOffset At, string Cut, string Digest);
    private sealed record Cut(string Snapshot, DateTimeOffset At);

    public async Task<InventoryPreparationV1> PrepareAsync(Guid ledger, Guid receipt, Guid part, CancellationToken ct)
    {
        var (prepared, current, scope, actor) = await Transaction(false, async s =>
        {
            var book = s.Ledger(ledger);
            var source = await HoldSource(s, book, receipt, part, ct);
            var command = Guid.NewGuid();
            var cut = await db.Database.SqlQueryRaw<Cut>("""
                SELECT pg_current_snapshot()::text AS "Snapshot",clock_timestamp() AS "At"
                """).SingleAsync(ct);
            var frame = await Resolve(s, book, source, cut, command, ct, preparing: true);
            var result = frame.Preparation;
            if (result.Operation != null)
            {
                owner.RequireOriginalFinanceActor();
                _ = await s.Reader.ActionAsync(OperationsOwnerV1.FinCost, Action(result.Operation), ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_fin_inv_v1.preparations
                      (tenant_id,ledger_id,receipt_id,part_id,actor_id,command_id,observed_at,knowledge_cut,binding_digest)
                    VALUES({Tenant},{ledger},{receipt},{part},{s.Actor},{command},{cut.At},{cut.Snapshot}::pg_snapshot,{result.BindingDigest})
                    """, ct);
            }
            return (result, frame.Current, source.Scope, s.Actor);
        }, ct);
        if (current == null) return prepared;
        // 原件必须参加独立的历史披露事务。用观察或效果的原 UoW 定位，不能按时间取最后一条重放。
        var history = await Transaction(true, s => ReceiptHistory(s, prepared, current, scope, actor, ct), ct);
        return prepared with { History = history };
    }

    private static string Action(string operation) => operation switch
    {
        "INV-C01" => "inventory-register",
        "INV-C02" => "inventory-value",
        _ => throw Invalid()
    };

    public async Task<JsonElement> ExecuteAsync(string operation, JsonElement input, CancellationToken ct)
    {
        var body = Parse(input);
        if (!body.TryGetProperty("binding", out var binding)) throw Invalid();
        var command = Uuid(binding, "commandId");
        var result = await Transaction<JsonElement?>(false, async s =>
        {
            var prepared = await db.Database.SqlQuery<Preparation>($"""
                SELECT ledger_id AS "Ledger",receipt_id AS "Receipt",part_id AS "Part",observed_at AS "At",
                  knowledge_cut::text AS "Cut",binding_digest AS "Digest"
                FROM cp6_fin_inv_v1.preparations WHERE tenant_id={Tenant} AND actor_id={s.Actor} AND command_id={command}
                  AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                """).SingleOrDefaultAsync(ct) ?? throw Hidden();
            var book = s.Ledger(prepared.Ledger);
            if (await Existing(s, command, book.Id, ct)) return null;
            owner.RequireOriginalFinanceActor();
            _ = await s.Reader.ActionAsync(OperationsOwnerV1.FinCost, Action(operation), ct);
            var source = await HoldSource(s, book, prepared.Receipt, prepared.Part, ct);
            if (operation == "INV-C02" && binding.TryGetProperty("scope", out var declared) &&
                !JsonElement.DeepEquals(declared, Element(source.Scope))) throw Hidden();
            if (operation == "INV-C01" && binding.TryGetProperty("scope", out var asserted) &&
                !JsonElement.DeepEquals(asserted, Element(source.Scope)))
            {
                var corrected = System.Text.Json.Nodes.JsonNode.Parse(binding.GetRawText())!.AsObject();
                corrected["scope"] = System.Text.Json.Nodes.JsonNode.Parse(Element(source.Scope).GetRawText());
                if (asserted.ValueKind != JsonValueKind.Object || asserted.EnumerateObject().Count() != 4 ||
                    !Element(source.Scope).EnumerateObject().All(k => asserted.TryGetProperty(k.Name, out var v) &&
                        v.ValueKind == JsonValueKind.String && IsId(v.GetString())) || Hash(corrected) != prepared.Digest ||
                    !InventoryFailureV1.MatchesBody(body)) throw Invalid();
                return await InventoryFailureV1.Store(db, s.Actor, command, source.Target, source.Scope, body, await Now(ct), ct);
            }
            if (Hash(binding) != prepared.Digest) throw Stale("COMMAND_BINDING_CONFLICT");
            var cut = new Cut(prepared.Cut, prepared.At);
            var frame = await Resolve(s, book, source, cut, command, ct);
            if (frame.Preparation.Operation != operation || frame.Preparation.Request is not { } expected ||
                !JsonElement.DeepEquals(expected, body))
            {
                if (operation == "INV-C02" && frame.Preparation.EffectId != null)
                    return await Converge(s, frame, command, body, ct);
                if (frame.Preparation.Request is { } canonical && canonical.TryGetProperty("portion", out var portion) &&
                    (!body.TryGetProperty("portion", out var incoming) || !JsonElement.DeepEquals(portion, incoming)))
                    throw new OrderPriceCorrectionException("INV_GATE_PORTION_KEY_UNRESOLVED", 422);
                throw Stale();
            }
            return await Apply(s, frame, command, body, ct);
        }, ct);
        if (result.HasValue) return result.Value;
        return await Read(command, null, operation, body, false, ct);
    }
}
