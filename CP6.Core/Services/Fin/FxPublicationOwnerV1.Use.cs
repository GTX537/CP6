using System.Data;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Fin.FxPublicationRules;

namespace CP6.Core.Services.Fin;

public sealed record FxUseCommandV1(Guid ContextToken, Guid SelectionId, Guid CommandId, Guid EffectKey);

internal sealed record FxConsumerRouteV1(string Owner, string Route, string Purpose);

internal sealed record FxConsumerResultV1(Guid Id, string BusinessKey, string Version);

public sealed partial class FxPublicationOwnerV1
{
    private const string UseContract = "FIN-FX-USE/1";
    private sealed record Registration(Guid Id, string Revision);
    private sealed record OriginalUseRow(Guid Id, byte[] Use, byte[] Result, byte[] Binding);

    internal sealed record Used(Guid OriginalCommandId, FxConsumerResultV1 Result, string AmountUsage, string Rate, FxExactRef UseRef);
    internal sealed record UseStart(Used? Original, PendingUse? Pending);

    internal sealed record PendingUse(Guid Ledger, Guid Subject, FinanceScopeV1 Scope, NpgsqlTransaction Transaction,
        Guid Context, Guid Id, Guid ResultId, Guid Command, FxConsumerRouteV1 Consumer, string Uow,
        string AmountUsage, string Rate, FxExactRef UseRef, byte[] OriginalBody);

    internal bool Owns(CP6Context context) => ReferenceEquals(context, db);

    private async Task<Frame> OpenFrame(Guid context,UserPermissionContext current,CancellationToken ct)
    {
        Allow(current,"read","source-read");
        var ledger=await scope.RequireContextAsync(context,current.UserId,ct);
        var store=new FxPublicationStoreV1(db,ledger.Id);
        await store.Gate(ct);
        await PinUseContext(ledger.Id,current.UserId,context,ct);
        return new(context,current,ledger,store,ledger.Scope(db.CurrentTenantId));
    }

    internal async Task<string> ReadRateInConsumer(Guid context,Guid actor,Guid root,FxExactRef expected,
        string legal,string mode,CancellationToken ct)
    {
        _=NativeTransaction();
        var frame=await OpenFrame(context,await PostgreSqlPermissionReader.ReadAsync(db,actor,ct),ct);
        Allow(frame.Actor,"history");
        Require(frame.Scope.LegalEntityKey==legal && frame.Scope.Mode==mode,"NOT_FOUND_OR_NOT_VISIBLE",404);
        _=await WorkflowFor(frame,root,ct);
        var version=await frame.Store.Latest<FxVersion>(root,"RATE",expected.Id,ct) ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        Require(Reference(version.Id,version.Sequence,"RATE_VERSION",version)==expected,"NOT_FOUND_OR_NOT_VISIBLE",404);
        return version.Content.Rate;
    }

    internal async Task<Used> ReadBoundInConsumer(Guid context,Guid actor,FxConsumerRouteV1 consumer,Guid command,
        CancellationToken ct)
    {
        _=NativeTransaction();
        var frame=await OpenFrame(context,await PostgreSqlPermissionReader.ReadAsync(db,actor,ct),ct);
        Allow(frame.Actor,"history");
        var original=await ReadUseOriginal(frame.Ledger.Id,actor,consumer,command,ct) ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        return DecodeUse(original,frame.Scope);
    }

    internal async Task RequireChosenHistory(Guid context,Guid actor,Guid selection,FxExactRef version,CancellationToken ct)
    {
        _=NativeTransaction();
        var frame=await OpenFrame(context,await PostgreSqlPermissionReader.ReadAsync(db,actor,ct),ct);
        Allow(frame.Actor,"history");
        var observed=await frame.Store.ReadUseSelection<UseSelection>(selection,context,actor,ct,requireCurrent:false);
        Require(observed?.Rate==version,"NOT_FOUND_OR_NOT_VISIBLE",404);
    }

    internal async Task RequireChosenVersion(PendingUse use,Guid selection,FxExactRef expected,CancellationToken ct)
    {
        Require(ReferenceEquals(NativeTransaction(),use.Transaction),"ADOPTION_UNPROVEN",503);
        var original=await new FxPublicationStoreV1(db,use.Ledger).ReadUseSelection<UseSelection>(selection,use.Context,use.Subject,ct);
        Require(original.Rate==expected,"RATE_SELECTION_STALE",412);
    }

    public async Task<object> OriginalOrderUse(Guid context, Guid command, OrderReadOwnerV1 orderRead,
        Func<CancellationToken, Task<Guid>> actor, CancellationToken ct)
    {
        Require(orderRead.Owns(db), "AUTHORITY_FENCE_UNAVAILABLE", 503);
        try
        {
            return await With(context, actor, async (frame, token) =>
            {
                Require(Can(frame.Actor, "history"), "NOT_FOUND_OR_NOT_VISIBLE", 404);
                return await orderRead.ParticipateOrderReadAsync<object>(async (access, readToken) =>
                {
                    OrderReadOwnerV1.RequireFullFields(access);
                    var original = await ReadUseOriginal(frame.Ledger.Id, frame.Actor.UserId, OrderService.OrderCreateFxRoute, command, readToken)
                        ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE", 404);
                    var saved = DecodeUse(original, frame.Scope);
                    await orderRead.RequireWholeOrderAsync(access, saved.Result.BusinessKey, false, readToken, saved.Result.Id);
                    return new { kind = "USED", commandId = command, receipt = saved };
                }, token);
            }, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404 || error.Message == "OWNER_SCOPE_MAPPING_UNAVAILABLE")
        { throw Error("NOT_FOUND_OR_NOT_VISIBLE", 404); }
    }

    internal async Task<bool> IsBusinessRateRegistered(string? currency, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || string.IsNullOrWhiteSpace(currency)) return false;
        Require(db.Database.CurrentTransaction?.GetDbTransaction() is NpgsqlTransaction, "ADOPTION_UNPROVEN", 503);
        var tenant = db.CurrentTenantId;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_fin_fx_v1.gate({tenant})", ct);
        return await db.Database.SqlQuery<bool>($"""
            SELECT cp6_fin_fx_v1.legacy_registered({tenant},{currency.Trim().ToUpperInvariant()},NULL,false) AS "Value"
            """).SingleAsync(ct);
    }

    private NpgsqlTransaction NativeTransaction()
    {
        var tx = db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction;
        Require(db.Database.IsNpgsql() && tx is { IsolationLevel: IsolationLevel.Serializable }
            && ReferenceEquals(tx.Connection, db.Database.GetDbConnection()), "ADOPTION_UNPROVEN", 503);
        return tx!;
    }

    internal async Task<UseStart> BeginUse(FxUseCommandV1 command, FxConsumerRouteV1 consumer, Guid actor, string subjectKey,
        string? currency, DateOnly date, byte[] businessIntent, CancellationToken ct)
    {
        var tx = NativeTransaction();
        Require(command.CommandId != Guid.Empty && command.EffectKey != Guid.Empty && command.SelectionId != Guid.Empty,
            "FX_USE_INTENT_REQUIRED", 400);
        var current = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
        Allow(current, "read", "source-read", "resolve");
        var ledger = await scope.RequireContextAsync(command.ContextToken, actor, ct);
        var tenant = db.CurrentTenantId;
        var ledgerId = ledger.Id;
        var financeScope = ledger.Scope(tenant);
        var store = new FxPublicationStoreV1(db, ledgerId);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_fin_fx_v1.use_gate({tenant})", ct);
        await PinUseContext(ledgerId, actor, command.ContextToken, ct);
        var originalBody = MainOwnerOperationJournalV1.Encode(new
        {
            financeScope, consumer, subjectKey, command.EffectKey, command.SelectionId, businessIntent
        });
        var saved = await ReadUseOriginal(ledgerId, actor, consumer, command.CommandId, ct, command.EffectKey);
        if (saved is not null)
        {
            using var original = JsonDocument.Parse(saved.Binding);
            Require(original.RootElement.GetProperty("originalBody").GetBytesFromBase64().AsSpan().SequenceEqual(originalBody),
                "OPERATION_INPUT_CONFLICT", 409);
            return new(DecodeUse(saved, financeScope), null);
        }

        var selection = await store.ReadUseSelection<UseSelection>(command.SelectionId, command.ContextToken, actor, ct);
        Require(selection.Query.Purpose == consumer.Purpose, "USE_PURPOSE_DENIED");
        Require(selection.Query.QuoteCurrency == currency && selection.Query.BaseCurrency == ledger.Currency &&
            selection.Query.BusinessDate == date, "CURRENCY_SCOPE_MISMATCH");
        var registration = await db.Database.SqlQuery<Registration>($"""
            SELECT id AS "Id", revision::text AS "Revision" FROM cp6_fin_fx_v1.consumer_registrations
            WHERE tenant_id={tenant} AND ledger_id={ledgerId} AND route_key={consumer.Route} AND subject_key={subjectKey}
              AND policy_id={selection.Query.PolicyId} AND purpose={consumer.Purpose} AND enabled
            """).SingleOrDefaultAsync(ct) ?? throw Error("ADOPTION_UNPROVEN", 422);
        var frame = new Frame(command.ContextToken, current, ledger, store, financeScope);
        var chosen = await ChooseCurrent(frame, selection.Query, ct);
        Require(chosen == selection, "RATE_SELECTION_STALE", 412);
        var effectExists = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_fin_fx_v1.consumer_intents WHERE tenant_id={tenant} AND ledger_id={ledgerId}
              AND owner={consumer.Owner} AND effect_key={command.EffectKey} AND purpose={consumer.Purpose}) AS "Value"
            """).SingleAsync(ct);
        Require(!effectExists, "FX_EFFECT_CONFLICT", 409);

        var id = Guid.NewGuid();
        var resultId = Guid.NewGuid();
        var uow = await db.Database.SqlQuery<string>($"SELECT pg_current_xact_id()::text AS \"Value\"").SingleAsync(ct);
        var resultIdentity = new { consumer.Owner, Id = resultId, Version = "1" };
        var intent = MainOwnerOperationJournalV1.Encode(new
        {
            financeScope, uow, commandId = command.CommandId, actor, intent = originalBody, registration, resultIdentity
        });
        var intentRef = UseReference(consumer.Owner, id, "FX_CONSUMER_INTENT", intent);
        const string amountUsage = "REFERENCE_ONLY";
        var use = MainOwnerOperationJournalV1.Encode(new
        {
            schema = UseContract, financeScope, id, uow, consumer, intentRef, command.EffectKey, registration,
            selection, selectionDigest = MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(selection)),
            resultIdentity, direction = "BASE_PER_ONE_QUOTE", amountUsage, usedAt = DateTimeOffset.UtcNow
        });
        var useRef = UseReference("FIN-FX-01", id, "BUSINESS_RATE_USE", use);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.consumer_intents
                (tenant_id,ledger_id,id,owner,route_key,actor_id,command_id,effect_key,purpose,selection_id,result_id,body,digest)
            VALUES ({tenant},{ledgerId},{id},{consumer.Owner},{consumer.Route},{actor},{command.CommandId},{command.EffectKey},
                {consumer.Purpose},{command.SelectionId},{resultId},{intent},{intentRef.Digest});
            INSERT INTO cp6_fin_fx_v1.business_uses(tenant_id,ledger_id,id,body,digest)
            VALUES ({tenant},{ledgerId},{id},{use},{useRef.Digest})
            """, ct);
        return new(null, new(ledgerId, actor, financeScope, tx, command.ContextToken, id, resultId, command.CommandId,
            consumer, uow, amountUsage, selection.RateValue, useRef, originalBody));
    }

    internal async Task BindUse(PendingUse use, FxConsumerResultV1 result, CancellationToken ct)
    {
        Require(ReferenceEquals(NativeTransaction(), use.Transaction) && result.Id == use.ResultId &&
            !string.IsNullOrEmpty(result.BusinessKey) && !string.IsNullOrEmpty(result.Version), "ADOPTION_UNPROVEN", 503);
        var tenant = db.CurrentTenantId;
        var ledger = await scope.RequireContextAsync(use.Context, use.Subject, ct);
        Require(ledger.Id == use.Ledger && ledger.Scope(tenant) == use.Scope, "FX_SCOPE_STALE", 412);
        await PinUseContext(use.Ledger, use.Subject, use.Context, ct);

        var body = MainOwnerOperationJournalV1.Encode(new { use.Scope, use.Uow, result, use.UseRef });
        var resultRef = UseReference(use.Consumer.Owner, use.ResultId, "FX_CONSUMER_RESULT", body);
        var binding = MainOwnerOperationJournalV1.Encode(new
        {
            use.Scope, use.Uow, use.UseRef, resultRef, originalBody = use.OriginalBody,
            receipt = new Used(use.Command, result, use.AmountUsage, use.Rate, use.UseRef), recordedAt = DateTimeOffset.UtcNow
        });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.consumer_results(tenant_id,ledger_id,id,body,digest)
            VALUES ({tenant},{use.Ledger},{use.Id},{body},{resultRef.Digest});
            INSERT INTO cp6_fin_fx_v1.use_bindings(tenant_id,ledger_id,id,body,digest)
            VALUES ({tenant},{use.Ledger},{use.Id},{binding},{MainOwnerOperationJournalV1.Digest(binding)})
            """, ct);
    }

    private Task<OriginalUseRow?> ReadUseOriginal(Guid ledger, Guid actor, FxConsumerRouteV1 consumer, Guid command,
        CancellationToken ct, Guid? effect = null) =>
        db.Database.SqlQuery<OriginalUseRow>($"""
            SELECT i.id AS "Id", u.body AS "Use", r.body AS "Result", b.body AS "Binding"
            FROM cp6_fin_fx_v1.consumer_intents i JOIN cp6_fin_fx_v1.business_uses u USING(tenant_id,ledger_id,id,uow)
            JOIN cp6_fin_fx_v1.consumer_results r USING(tenant_id,ledger_id,id,uow)
            JOIN cp6_fin_fx_v1.use_bindings b USING(tenant_id,ledger_id,id,uow)
            WHERE i.tenant_id={db.CurrentTenantId} AND i.ledger_id={ledger} AND i.owner={consumer.Owner}
              AND i.route_key={consumer.Route} AND i.actor_id={actor}
              AND (i.command_id={command} OR i.effect_key=CAST({effect} AS uuid) AND i.purpose={consumer.Purpose})
            ORDER BY (i.command_id={command}) DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    private static Used DecodeUse(OriginalUseRow saved, FinanceScopeV1 expectedScope)
    {
        using var binding = JsonDocument.Parse(saved.Binding);
        Require(binding.RootElement.GetProperty("Scope").Deserialize<FinanceScopeV1>() == expectedScope,
            "NOT_FOUND_OR_NOT_VISIBLE", 404);
        var receipt = binding.RootElement.GetProperty("receipt").Deserialize<Used>() ?? throw Error("FX_HISTORY_UNPROVEN", 503);
        var resultRef = binding.RootElement.GetProperty("resultRef").Deserialize<FxExactRef>();
        Require(receipt.UseRef.Id == saved.Id && MainOwnerOperationJournalV1.Digest(saved.Use) == receipt.UseRef.Digest &&
            resultRef?.Id == receipt.Result.Id && resultRef.Digest == MainOwnerOperationJournalV1.Digest(saved.Result),
            "FX_HISTORY_UNPROVEN", 503);
        return receipt;
    }

    private async Task PinUseContext(Guid ledger, Guid actor, Guid context, CancellationToken ct)
    {
        var pinned = await db.Database.SqlQuery<bool>($"""
            SELECT cp6_fin_fx_v1.pin_context({db.CurrentTenantId},{ledger},{actor},{context}) IS TRUE AS "Value"
            """).SingleAsync(ct);
        Require(pinned, "FX_SCOPE_STALE", 412);
    }

    private static async Task<UseSelection> ChooseCurrent(Frame frame, FxResolutionQuery query, CancellationToken ct)
    {
        try { return (await Choose(frame, query, ct)).Proof; }
        catch (OrderPriceCorrectionException error) when (error.Message is "POLICY_UNPROVEN" or "RATE_SUSPENDED"
            or "STALE_RATE" or "MISSING_RATE" or "AMBIGUOUS_RATE" or "SOURCE_UNPROVEN")
        { throw Error("RATE_SELECTION_STALE", 412); }
    }

    private static FxExactRef UseReference(string owner, Guid id, string purpose, byte[] body) =>
        new(owner, id, "1", MainOwnerOperationJournalV1.Digest(body), purpose);
}
