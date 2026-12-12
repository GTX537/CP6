using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.ErpIntegration;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Tests.Erp.CommercialOriginalWireTests;

namespace CP6.Tests.Erp;

public sealed partial class CommercialIntakePostgreSqlTests
{
    private static IcOriginalQueryV1 S13() =>
        JsonSerializer.Deserialize<IcOriginalQueryV1>(FixtureBytes("ic-S13"), CommercialCanonicalV1.Json)!;

    [CurrentPermissionPostgresFact]
    public async Task Delayed_alias_worker_rechecks_current_version_and_original_directory_keeps_both_workers()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        var alias = Variant("MAIN-CN-01");
        Assert.Equal("RECEIVED", await f.Owner.ReceiveAsync(f.Caller, alias));
        var entered = new TaskCompletionSource<IcProtectionGrantV1>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Source.AfterGrant = g =>
        {
            entered.SetResult(g);
            return release.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };
        var op = Guid.NewGuid();
        var work = f.Owner.DecideAsync(f.Actor, op, first.EditEtag, Decision(first, true));
        var grant = await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        try
        {
            f.Source.AfterGrant = null;
            await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
            f.Db.Clock.Utc = Start.AddMinutes(3);
            Assert.Equal("RECEIVED", await f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff-supplement")));
        }
        finally { release.TrySetResult(); }
        Assert.Equal("STALE", (await Assert.ThrowsAsync<CommercialProtocolException>(() => work)).Code);
        Assert.Equal("DECIDED", await f.Owner.ReceiveAsync(f.Caller, alias));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1 where state='DECIDED'"));
        var facts = await f.Owner.InspectAsync(f.Caller, S13());
        Assert.Equal(2, facts.Aliases.Length);
        Assert.Equal(2, facts.Workers.Length);
        Assert.Equal("READY", facts.Workers.Single(x => x.OperationId == op).State);
        Assert.Equal("PENDING", Assert.Single(facts.Dispatches).State);
        Assert.False(facts.Results.NoEffectProven);
        var terminal = await f.Db.Owner.AbortAsync(grant.Execution, "SOURCE_REVOKE_REQUESTED", CommercialProtectionScenario.Decision);
        Assert.Equal("SETTLED", (await f.Db.Owner.SettleAsync("CRM_HO", grant.ProtectionKey, grant.Execution, terminal.State.Terminal!)).Knowledge);
        Assert.Equal("ABORTED", (await f.Owner.InspectAsync(f.Caller, S13())).Workers.Single(x => x.OperationId == op).State);
        Assert.Equal("UNPROVEN", (await f.Owner.ReadAsync(f.Actor, op)).Knowledge);
        Assert.Equal("2", Assert.Single((await f.Owner.QueryAsync(f.Actor, Pending)).Items).Locator.RequestVersion);
    }

    [CurrentPermissionPostgresFact]
    public async Task Original_alias_and_outbox_cannot_be_rewritten_or_reassigned_in_native_schema()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx, true));
        await using var db = await f.Db.OpenAsync();
        foreach (var sql in new[]
        {
            "update erp_integration.ic_inbox_v1 set body_hash='other'",
            "update erp_integration.ic_inbox_v1 set state='RECEIVED'",
            "update erp_integration.ic_command_v1 set fingerprint='other'",
            "update erp_integration.ic_outbox_v1 set v=2",
            "update erp_integration.ic_result_v1 set original_cipher='bad'::bytea"
        })
        {
            await using var tx = await db.BeginTransactionAsync();
            await using var command = new NpgsqlCommand(sql, db, tx);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Contains(ex.SqlState, new[] { "23514", "23503" });
            await tx.RollbackAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Registered_owner_transaction_and_cut_preserve_all_101_originals_and_reject_mixed_pages()
    {
        var f = await Seed();
        f.Source.InitialMissing = [];
        var first = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first));
        var q = S13();
        var plan = new IcCutQueryV1(Guid.NewGuid(), new string('b', 64), q, []);
        var original = await f.Owner.CutAsync(f.Caller, plan, default);
        Assert.Equal(1, original.Cut!.ResultCount);
        var route = FixtureRoute("quote");
        f.Db.Clock.Utc = Start.AddSeconds(30);
        async Task Register(NpgsqlConnection db, NpgsqlTransaction tx, int n)
        {
            var body = JsonNode.Parse(FixtureBytes("quote"))!;
            body["eventId"] = $"quote-{n}";
            body["quoteKey"] = $"Q-{n}";
            body["mainReceiptId"] = $"R-{n}";
            body["ownerRecordedAt"] = "2026-09-30T10:05:20.000Z";
            var bytes = Data(body);
            var result = CommercialOriginalV1.Capture(route, CommercialOriginalV1.Hash(bytes), bytes);
            await f.Owner.RegisterWithinAsync(db, tx, result, new(route.Authority, "1", "fixture-writers-v1",
                result.BodyHash, "MAIN_QUOTE", "scope-1", route.Epoch));
        }
        await using var db = await f.Db.OpenAsync();
        await using (var tx = await db.BeginTransactionAsync())
        {
            await Register(db, tx, 0);
            await tx.RollbackAsync();
        }
        Assert.Equal("UNCHANGED", (await f.Owner.RecheckAsync(f.Caller, new(original.Cut), default)).Knowledge);
        await using (var tx = await db.BeginTransactionAsync())
        {
            for (int n = 0; n < 100; n++) await Register(db, tx, n);
            await tx.CommitAsync();
        }
        Assert.Equal("ADVANCED", (await f.Owner.RecheckAsync(f.Caller, new(original.Cut), default)).Knowledge);
        var cut = (await f.Owner.CutAsync(f.Caller, plan, default)).Cut!;
        Assert.Equal(101, cut.ResultCount);
        var page = await f.Owner.PageAsync(f.Caller, new(cut.CutId, q, null, 100), default);
        Assert.Equal(100, page.Page.Results.Length);
        Assert.NotNull(page.NextToken);
        var query = new IcCutPageQueryV1(cut.CutId, q, page.NextToken, 100);
        var last = await f.Owner.PageAsync(f.Caller, query, default);
        Assert.Single(last.Page.Results);
        Assert.Equal("2", last.PageSequence);
        Assert.Null(last.NextToken);
        Assert.Equal(101, page.Page.Results.Concat(last.Page.Results).Select(x => x.BodyHash).Distinct().Count());
        Assert.NotNull((await f.Owner.InspectAsync(f.Caller, q)).ResponsibilityGroup);
        f.Source.Scope = "next";
        Assert.Equal("CURSOR_STALE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.PageAsync(f.Caller, query, default))).Code);
        f.Source.Scope = "scope-1";
        await using (var tx = await db.BeginTransactionAsync())
        {
            await Register(db, tx, 100);
            await tx.CommitAsync();
        }
        Assert.Equal("CURSOR_STALE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.PageAsync(f.Caller, query, default))).Code);
        f.Source.Complete = false;
        Assert.Equal("UNPROVEN", (await f.Owner.CutAsync(f.Caller, plan, default)).Knowledge);
        Assert.Equal("UNPROVEN", (await f.Owner.OriginalsAsync(f.Caller, q)).Observation);
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Exact_waiting_interval_lease_and_conflict_are_durable_and_no_alias_can_replace_an_intent()
    {
        var f = await Seed();
        f.Db.Clock.Utc = Start.AddMinutes(3);
        var supplement = JsonNode.Parse(FixtureBytes("handoff-supplement"))!;
        supplement["supersession"]!["priorMainReceiptId"] = "WRONG";
        var id = supplement["eventId"]!.GetValue<Guid>();
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ReceiveAsync(f.Caller, Data(supplement)));
        Assert.Equal(1, await f.Db.CountAsync("""
            select count(*) from erp_integration.ic_inbox_v1
            where v=2 and missing_from=1 and missing_to=1 and next_attempt is not null and attempts=0
            """));
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(1);
        await Task.WhenAll(f.Owner.ResumeWaitingAsync(f.Caller, id), f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1 where attempts=1"));
        f.Db.Clock.Utc = Start;
        var ctx = await f.Open("handoff");
        var bad = JsonNode.Parse(FixtureBytes("handoff"))!;
        bad["eventId"] = Guid.NewGuid();
        bad["originalIntentId"] = Guid.NewGuid();
        Assert.Equal("REQUEST_CONTENT_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, Data(bad)));
        bad["handoffId"] = Guid.NewGuid();
        bad["originalIntentId"] = FixtureOriginal("handoff").Coordinates.Source.IntentId;
        Assert.Equal("INTENT_BINDING_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, Data(bad)));
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx, true));
        f.Db.Clock.Utc = Start.AddMinutes(5);
        Assert.Equal("PREDECESSOR_CONFLICT", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal("CONFLICT", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal(1, await f.Db.CountAsync("""
            select count(*) from erp_integration.ic_inbox_v1 where state='CONFLICT' and next_attempt is null
             and lease_until is null and safe_code='PREDECESSOR_CONFLICT'
            """));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Actual_missing_set_and_live_field_mask_are_required_and_unknown_commit_recovers_without_client_body()
    {
        var f = await Seed();
        f.Source.InitialMissing = ["DECISION_PATH_DETAIL", "DECISION_PATH_OWNER"];
        var context = await f.Open("handoff");
        var op = Guid.NewGuid();
        Assert.Equal("COMMAND_INVALID", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, op, context.EditEtag, Decision(context, true)))).Code);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_command_v1"));
        var body = JsonNode.Parse(Decision(context, true))!;
        body["missingFieldCodes"] = JsonSerializer.SerializeToNode(f.Source.InitialMissing);
        f.Source.FailPublication = true;
        Assert.Equal("SIMULATED_ROLLBACK", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, op, context.EditEtag, Data(body)))).Code);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from cp6_main_owner_v1.operations where owner='Main.Commercial.Intake'"));
        f.Source.FailPublication = false;
        var worker = new CommercialIntakeService(new Queue(f.Db.Connection), Protection(f.Db), f.Source, f.Db.Clock);
        var recovered = await ((ICommercialIntakeV1)worker).ResumeDecisionAsync(f.Actor, op);
        Assert.Equal("COMMITTED", recovered.State);
        Assert.True((await f.Owner.ResumeDecisionAsync(f.Actor, op)).Replayed);
        var item = Assert.Single((await f.Owner.OriginalsAsync(f.Caller, S13())).Results);
        var result = JsonNode.Parse(Convert.FromBase64String(item.OriginalBodyBase64))!;
        Assert.Equal(f.Source.InitialMissing, result["missingFieldCodes"]!.Deserialize<string[]>());
    }
}
