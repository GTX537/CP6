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
    public async Task S_frozen_root_rejects_new_event_from_another_generation_and_keeps_original_alias()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        var route = f.Source.Route;
        f.Source.Route = route with { RouteVersion = "fixture-other-route", Epoch = "other-epoch" };
        Assert.Equal("HANDOFF_ROUTE_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, Variant("MAIN-CN-01")));
        f.Db.Clock.Utc = Start.AddMinutes(3);
        Assert.Equal("HANDOFF_ROUTE_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff-supplement")));
        Assert.Single((await f.Owner.QueryAsync(f.Actor, Pending with { States = [] })).Items);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_quarantine_v1"));
        f.Source.Route = route;
        var view = await f.Owner.InspectAsync(f.Caller, S13());
        Assert.Equal(first.Detail.RequestBodyHash, Assert.Single(view.Aliases).BodyHash);
        Assert.Equal("HANDOFF_ROUTE_CONFLICT", Assert.Single(view.Quarantines).SafeCode);
        Assert.Equal("RECEIVED", await f.Owner.ReceiveAsync(f.Caller, Variant("MAIN-CN-01")));
        Assert.Equal(2, (await f.Owner.InspectAsync(f.Caller, S13())).Aliases.Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task S_frozen_quarantined_event_cannot_be_rewritten_into_a_new_request()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        var id = Guid.NewGuid();
        var invalid = JsonNode.Parse(Variant("MAIN-CN-01", id))!;
        invalid["originalIntentId"] = Guid.NewGuid();
        for (var n = 0; n < 2; n++)
            Assert.Equal("REQUEST_CONTENT_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, Data(invalid)));
        Assert.Equal("EVENT_BODY_CONFLICT", await f.Owner.ReceiveAsync(f.Caller,
            Variant("MAIN-CN-01", id, h: Guid.NewGuid())));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_handoff_v1"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_quarantine_v1"));
        Assert.Equal(first.Locator, Assert.Single((await f.Owner.QueryAsync(f.Actor, Pending)).Items).Locator);
    }

    [CurrentPermissionPostgresFact]
    public async Task S_frozen_conflict_cannot_be_hidden_by_a_still_waiting_transport_alias()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        var input = JsonNode.Parse(FixtureBytes("handoff-supplement"))!;
        input["supersession"]!["priorMainReceiptId"] = "WRONG";
        f.Db.Clock.Utc = Start.AddMinutes(3);
        var id = input["eventId"]!.GetValue<Guid>();
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ReceiveAsync(f.Caller, Data(input)));
        input["eventId"] = Guid.NewGuid();
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ReceiveAsync(f.Caller, Data(input)));
        var q = S13() with { Request = new("COMMERCIAL", first.Locator.HandoffId, "2", input["intentDigest"]!.GetValue<string>()) };
        var initial = await f.Owner.InspectAsync(f.Caller, q);
        Assert.Equal("IN_PROGRESS", initial.Results.Observation);
        Assert.Equal(2, initial.Aliases.Length);
        Assert.All(initial.Aliases, x => Assert.Equal("WAITING_PREDECESSOR", x.State));
        f.Db.Clock.Utc = Start;
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
        f.Db.Clock.Utc = Start.AddMinutes(4);
        Assert.Equal("PREDECESSOR_CONFLICT", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        var after = await f.Owner.InspectAsync(f.Caller, q);
        Assert.Equal("UNPROVEN", after.Results.Observation);
        Assert.False(after.Results.NoEffectProven);
        Assert.Contains(after.Aliases, x => x.State == "WAITING_PREDECESSOR");
        Assert.Contains(after.Aliases, x => x.State == "CONFLICT");
        Assert.Equal("PREDECESSOR_CONFLICT", await f.Owner.ResumeWaitingAsync(f.Caller, input["eventId"]!.GetValue<Guid>()));
        var final = await f.Owner.InspectAsync(f.Caller, q);
        Assert.All(final.Aliases, x => Assert.Equal("CONFLICT", x.State));
        Assert.Equal(2, final.Quarantines.Length);
        Assert.Single((await f.Owner.QueryAsync(f.Actor, Pending with { States = ["CONFLICT"] })).Items);
    }

    [CurrentPermissionPostgresFact]
    public async Task S_transport_distinct_frozen_deliveries_keep_separate_conflict_evidence_and_one_effect()
    {
        var f = await Seed();
        var original = FixtureOriginal("handoff");
        var ctx = await f.Open("handoff");
        var route = original.Route;
        var bytes = original.OriginalBytes();
        var version = route with { RouteVersion = "fixture-verified-route-2" };
        var epoch = route with { Epoch = "fixture-verified-epoch-2", RouteVersion = "fixture-verified-route-3" };
        foreach (var other in new[] { version, epoch })
        {
            f.Source.Route = other;
            for (var n = 0; n < 2; n++)
                Assert.Equal("EVENT_BODY_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, bytes));
        }
        f.Source.Route = route;
        Assert.Equal("RECEIVED", await f.Owner.ReceiveAsync(f.Caller, bytes));
        Assert.Equal("EVENT_BODY_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, [.. bytes, 32]));
        Assert.Equal(3, await f.Db.CountAsync("select count(*) from erp_integration.ic_quarantine_v1"));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1"));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1"));
        var directory = await f.Owner.InspectAsync(f.Caller, S13());
        var alias = Assert.Single(directory.Aliases);
        Assert.Equal(original.BodyHash, alias.BodyHash);
        Assert.Equal(route.Epoch, alias.Trust.Epoch);
        var detail = JsonSerializer.SerializeToElement(directory, CommercialCanonicalV1.Json);
        Assert.Equal(route.RouteVersion, detail.GetProperty("aliases")[0].GetProperty("routeVersion").GetString());
        var conflicts = detail.GetProperty("quarantines").EnumerateArray().ToArray();
        Assert.Equal(3, conflicts.Length);
        foreach (var other in new[] { route, version, epoch })
        {
            var issue = Assert.Single(conflicts, x => x.GetProperty("routeVersion").ValueEquals(other.RouteVersion));
            Assert.Equal(alias.EventId, issue.GetProperty("eventId").GetGuid());
            Assert.Equal("EVENT_BODY_CONFLICT", issue.GetProperty("safeCode").GetString());
            Assert.Equal(other.Epoch, issue.GetProperty("trust").GetProperty("epoch").GetString());
            Assert.Equal(other == route ? CommercialOriginalV1.Hash([.. bytes, 32]) : original.BodyHash,
                issue.GetProperty("bodyHash").GetString());
            Assert.False(issue.TryGetProperty("body", out _));
        }
        Assert.Empty((await f.Owner.QueryAsync(f.Actor, Pending with { States = ["CONFLICT"] })).Items);
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx, true));
        Assert.Equal("DECIDED", await f.Owner.ReceiveAsync(f.Caller, bytes));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
        Assert.Single((await f.Owner.OriginalsAsync(f.Caller, S13())).Results);
    }

    [CurrentPermissionPostgresFact]
    public async Task S_transport_lease_never_reassigns_frozen_event_to_a_new_epoch()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        f.Db.Clock.Utc = Start.AddMinutes(3);
        var input = FixtureOriginal("handoff-supplement");
        var id = Guid.Parse(input.Coordinates.EventId);
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ReceiveAsync(f.Caller, input.OriginalBytes()));
        f.Db.Clock.Utc = Start;
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
        f.Db.Clock.Utc = Start.AddMinutes(4);
        f.Source.Route = input.Route with { Epoch = "different-epoch", RouteVersion = "fixture-verified-route-2" };
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1 where v=2"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_quarantine_v1"));
        Assert.Equal("EVENT_BODY_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, input.OriginalBytes()));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_quarantine_v1"));
        f.Source.Route = input.Route;
        f.Db.Clock.Utc = f.Db.Clock.Utc.AddSeconds(31);
        Assert.Equal("RECEIVED", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        var q = S13() with { Request = new("COMMERCIAL", first.Locator.HandoffId, "2", input.Coordinates.Source.IntentDigest) };
        var facts = await f.Owner.InspectAsync(f.Caller, q);
        var original = Assert.Single(facts.Aliases);
        Assert.Equal(input.Route.Epoch, original.Trust.Epoch);
        Assert.Equal(input.BodyHash, original.BodyHash);
        Assert.Equal("RECEIVED", original.State);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1 where v=2"));
    }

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

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Revised_command_canonical_replay_preserves_raw_execution_and_checks_current_result_right()
    {
        var f = await Seed();
        var context = await f.Open("handoff");
        var op = Guid.NewGuid();
        var body = Decision(context, true);
        var formatted = JsonSerializer.SerializeToUtf8Bytes(JsonNode.Parse(body),
            new JsonSerializerOptions { WriteIndented = true });
        Assert.False(body.AsSpan().SequenceEqual(formatted));
        f.Source.FailPublication = true;
        Assert.Equal("SIMULATED_ROLLBACK", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, op, context.EditEtag, formatted))).Code);
        var original = f.Source.Execution;
        f.Source.FailPublication = false;
        var result = await f.Owner.DecideAsync(f.Actor, op, context.EditEtag, body);
        Assert.Equal(original, f.Source.Execution);
        await ChangeAction(f, "decide");
        f.Db.Clock.Utc = Start.AddHours(1);
        var reordered = JsonSerializer.SerializeToUtf8Bytes(JsonNode.Parse(body)!.AsObject().Reverse().ToDictionary());
        Assert.Equal(result with { Replayed = true }, await f.Owner.DecideAsync(f.Actor, op, context.EditEtag, reordered));
        var different = JsonNode.Parse(body)!;
        different["decisionEvidence"]![0]!["proofRef"] = "CHANGED";
        foreach (var (tag, data) in new[] { ("\"another\"", body), (context.EditEtag, Data(different)) })
            Assert.Equal("COMMAND_CONFLICT", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
                f.Owner.DecideAsync(f.Actor, op, tag, data))).Code);
        await ChangeAction(f, "result");
        Assert.Equal("FORBIDDEN", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, op, context.EditEtag, body))).Code);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_execution_v1"));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_command_two_actors_reuse_uuid_without_sharing_executions_or_receipts()
    {
        var f = await Seed();
        await using var core = fixture.Context(FixtureTenant, new NpgsqlConnectionStringBuilder(f.Db.Connection).Database!);
        var peer = new IcOperatorV1(FixtureTenant, Guid.NewGuid());
        core.Sys_Users.Add(new() { Id = peer.Actor, UserName = "second", RoleId = 72, Password = "模拟凭据" });
        await core.SaveChangesAsync();
        var ctx = await f.Open("handoff");
        var op = Guid.NewGuid();
        var first = await f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, Decision(ctx, true));
        Assert.Equal("NOT_OBSERVED", (await f.Owner.ReadAsync(peer, op)).Knowledge);
        Assert.Equal("REQUEST_NOT_AVAILABLE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.ResumeDecisionAsync(peer, op))).Code);
        f.Db.Clock.Utc = Start.AddMinutes(4);
        var second = await (f with { Actor = peer }).Open("handoff-supplement");
        var answer = await f.Owner.DecideAsync(peer, op, second.EditEtag, Decision(second));
        Assert.Equal(op, answer.OperationId);
        Assert.Equal("2", answer.Locator.RequestVersion);
        Assert.Equal(first, (await f.Owner.ReadAsync(f.Actor, op)).Result);
        Assert.Equal(answer, (await f.Owner.ReadAsync(peer, op)).Result);
        Assert.Equal(2, await f.Db.CountAsync("select count(distinct operation_id) from erp_integration.ic_execution_v1 where state='COMMITTED'"));
        Assert.Equal(2, await f.Db.CountAsync("select count(distinct actor_id) from cp6_main_owner_v1.operations where owner='Main.Commercial.Intake'"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
    }

    // 只拒绝命令认证材料的独立保护用途，其他密文仍可由原模拟提供者打开。
    private sealed class MissingCommandMaterial(Microsoft.AspNetCore.DataProtection.IDataProtectionProvider provider)
        : Microsoft.AspNetCore.DataProtection.IDataProtector
    {
        public Microsoft.AspNetCore.DataProtection.IDataProtector CreateProtector(string purpose) =>
            purpose == "command-mac-v1" ? throw new System.Security.Cryptography.CryptographicException()
                : new MissingCommandMaterial(provider.CreateProtector(purpose));

        public byte[] Protect(byte[] plaintext) =>
            ((Microsoft.AspNetCore.DataProtection.IDataProtector)provider).Protect(plaintext);
        public byte[] Unprotect(byte[] protectedData) =>
            ((Microsoft.AspNetCore.DataProtection.IDataProtector)provider).Unprotect(protectedData);
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_command_old_mac_unavailable_cannot_replay_or_resume_a_committed_result()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var op = Guid.NewGuid();
        var input = Decision(ctx, true);
        var answer = await f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, input);
        var lost = new CommercialIntakeService(new Queue(f.Db.Connection),
            new MissingCommandMaterial(Protection(f.Db)), f.Source, f.Db.Clock);
        var read = await lost.ReadAsync(f.Actor, op);
        Assert.Equal("UNPROVEN", read.Knowledge);
        Assert.Null(read.Result);
        Assert.False(read.NoEffectProven);
        Assert.Equal("ORIGINAL_UNPROVEN", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            lost.DecideAsync(f.Actor, op, ctx.EditEtag, input))).Code);
        Assert.Equal("ORIGINAL_UNPROVEN", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            lost.ResumeDecisionAsync(f.Actor, op))).Code);
        Assert.Equal(answer, (await f.Owner.ReadAsync(f.Actor, op)).Result);
        Assert.Equal(1, await f.Db.CountAsync("""
            select count(*) from erp_integration.ic_command_v1
             where key_version is not null and fingerprint ~ '^[0-9a-f]{64}$' and octet_length(mac_cipher)>32
            """));
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_command_retries_only_confirmed_pg_rollbacks_and_bounds_attempts()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var op = Guid.NewGuid();
        await using var db = await f.Db.OpenAsync();
        // 序列在事务回滚后保留尝试数。首次三次均失败，人工恢复时再经历一次回滚。
        await CurrentPermissionPostgresFixture.Sql(db, """
            CREATE SEQUENCE ic_fixture.attempt;
            CREATE FUNCTION ic_fixture.retry() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE n bigint := nextval('ic_fixture.attempt');
            BEGIN
                IF n <= 4 THEN
                    IF n%2=0 THEN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40P01'; END IF;
                    RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001';
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER retry BEFORE INSERT ON erp_integration.ic_outbox_v1
                FOR EACH ROW EXECUTE FUNCTION ic_fixture.retry();
            """);
        var failure = await Assert.ThrowsAsync<PostgresException>(() =>
            f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, Decision(ctx, true)));
        Assert.Equal("40001", failure.SqlState);
        Assert.Equal(3, await f.Db.CountAsync("select last_value from ic_fixture.attempt"));
        Assert.Equal("IN_PROGRESS", (await f.Owner.ReadAsync(f.Actor, op)).Knowledge);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from cp6_main_owner_v1.operations where owner='Main.Commercial.Intake'"));
        Assert.Equal(op, (await f.Owner.ResumeDecisionAsync(f.Actor, op)).OperationId);
        Assert.Equal(5, await f.Db.CountAsync("select last_value from ic_fixture.attempt"));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_execution_v1"));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
    }
}


public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Revised_waiting_backoff_stops_after_twenty_and_exposes_owner_work()
    {
        var f = await Seed();
        f.Db.Clock.Utc = Start.AddMinutes(4);
        var input = FixtureOriginal("handoff-supplement");
        var id = Guid.Parse(input.Coordinates.EventId);
        await f.Owner.ReceiveAsync(f.Caller, input.OriginalBytes());
        for (var n = 1; n <= 20; n++)
        {
            var seconds = n switch { 1 => 1, 2 => 5, 3 => 30, 4 => 120, _ => 600 };
            f.Db.Clock.Utc = f.Db.Clock.Utc.AddSeconds(seconds - 1);
            Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ResumeWaitingAsync(f.Caller, id));
            Assert.Equal(n - 1, await f.Db.CountAsync("select attempts::bigint from erp_integration.ic_inbox_v1"));
            f.Db.Clock.Utc = f.Db.Clock.Utc.AddSeconds(1);
            var result = await Task.WhenAll(f.Owner.ResumeWaitingAsync(f.Caller, id), f.Owner.ResumeWaitingAsync(f.Caller, id));
            Assert.Contains(n == 20 ? "DEAD" : "WAITING_PREDECESSOR", result);
            Assert.Equal(n, await f.Db.CountAsync("select attempts::bigint from erp_integration.ic_inbox_v1"));
        }
        f.Db.Clock.Utc = f.Db.Clock.Utc.AddHours(1);
        Assert.Equal("DEAD", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal("DEAD", await f.Owner.ReceiveAsync(f.Caller, input.OriginalBytes()));
        Assert.Equal(1, await f.Db.CountAsync("""
            select count(*) from erp_integration.ic_inbox_v1 where state='DEAD' and attempts=20 and missing_from=1
              and missing_to=1 and lease_until is null and next_attempt is null and octet_length(original_cipher)>0
            """));
        var directory = (IIntegrationOpsSourceV1)f.Owner;
        var now = f.Db.Clock.Utc;
        var record = Assert.Single((await directory.ReadAsync(FixtureTenant, f.Actor.Actor, new(Start, now, now), null, 10, default))!);
        Assert.Equal("DEAD", record.NativeStatus);
        Assert.Equal(20, record.AttemptCount);
        Assert.Equal("PREDECESSOR_REVIEW_REQUIRED", record.SafeCode);
        var q = S13() with { Request = new("COMMERCIAL", input.Coordinates.Source.HandoffId, "2", input.Coordinates.Source.IntentDigest) };
        var facts = await f.Owner.InspectAsync(f.Caller, q);
        Assert.Equal(input.BodyHash, Assert.Single(facts.Aliases).BodyHash);
        Assert.Equal("UNPROVEN", facts.Results.Observation);
        var alias = JsonSerializer.SerializeToElement(Assert.Single(facts.Aliases), CommercialCanonicalV1.Json);
        Assert.True(alias.TryGetProperty("waiting", out var review), "内部目录未保留人工复核责任");
        Assert.Equal("Main.Commercial.Intake", review.GetProperty("ownerId").GetString());
        Assert.Equal("CONTACT_OWNER", review.GetProperty("nextAction").GetString());
        Assert.Equal("PREDECESSOR_REVIEW_REQUIRED", review.GetProperty("safeCode").GetString());
        Assert.Equal("1", review.GetProperty("missingFrom").GetString());
        Assert.Equal("1", review.GetProperty("missingTo").GetString());
        Assert.Equal(20, review.GetProperty("attempts").GetInt32());
        Assert.Equal(JsonValueKind.Null, review.GetProperty("leaseUntil").ValueKind);
        Assert.Equal(JsonValueKind.Null, review.GetProperty("nextAttemptAt").ValueKind);
        Assert.False(facts.Results.NoEffectProven);
        Assert.Empty(facts.Dispatches);
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_waiting_gap_shrinks_only_after_actual_predecessor_decisions()
    {
        var f = await Seed();
        f.Db.Clock.Utc = Start.AddMinutes(4);
        var later = JsonNode.Parse(FixtureBytes("handoff-supplement"))!;
        later["requestVersion"] = "4";
        later["supersession"]!["toRequestVersion"] = "4";
        later["previousRequestVersion"] = "3";
        later["supersession"]!["fromRequestVersion"] = "3";
        later["supersession"]!["expectedHandoffSlotVersion"] = "3";
        later["supersession"]!["committedHandoffSlotVersion"] = "4";
        var id = later["eventId"]!.GetValue<Guid>();
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ReceiveAsync(f.Caller, Data(later)));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1 where v=4 and missing_from=1 and missing_to=3"));
        f.Db.Clock.Utc = Start;
        var ctx = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx, true));
        f.Db.Clock.Utc = Start.AddMinutes(5);
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1 where v=4 and missing_from=2 and missing_to=3"));
        var q = S13() with { Request = new("COMMERCIAL", ctx.Locator.HandoffId, "4", later["intentDigest"]!.GetValue<string>()) };
        var alias = JsonSerializer.SerializeToElement(Assert.Single((await f.Owner.InspectAsync(f.Caller, q)).Aliases), CommercialCanonicalV1.Json);
        Assert.True(alias.TryGetProperty("waiting", out var wait), "内部目录未列实际缺失区间");
        Assert.Equal("2", wait.GetProperty("missingFrom").GetString());
        Assert.Equal("3", wait.GetProperty("missingTo").GetString());
        Assert.Equal(1, wait.GetProperty("attempts").GetInt32());
        Assert.Equal(f.Db.Clock.Utc.AddSeconds(5), wait.GetProperty("nextAttemptAt").GetDateTimeOffset());
        Assert.Equal("NONE", wait.GetProperty("nextAction").GetString());
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_waiting_expired_lease_cannot_promote_even_if_predecessor_arrived()
    {
        var f = await Seed();
        f.Db.Clock.Utc = Start.AddMinutes(4);
        var next = FixtureOriginal("handoff-supplement");
        var id = Guid.Parse(next.Coordinates.EventId);
        await f.Owner.ReceiveAsync(f.Caller, next.OriginalBytes());
        f.Db.Clock.Utc = Start;
        var ctx = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx, true));
        f.Db.Clock.Utc = Start.AddMinutes(5);
        f.Source.OnVerify = () => f.Db.Clock.Utc = f.Db.Clock.Utc.AddSeconds(31);
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1 where v=2"));
        f.Source.OnVerify = null;
        Assert.Equal("RECEIVED", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1 where v=2 and attempts=2 and lease_until is null"));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1 where v=2"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_waiting_evidence_requires_proven_complete_purpose_owners_before_grant()
    {
        var f = await Seed();
        var source = JsonNode.Parse(FixtureBytes("handoff"))!;
        source["intent"]!["evidenceRefs"] = JsonSerializer.SerializeToNode(new[]
        {
            new { owner = "ATTACHMENT", key = "e1", version = "1", usePurpose = "COMMERCIAL_HANDOFF" }
        });
        source["intentDigest"] = Digest("OPP-INTENT-CANON-1", JsonSerializer.SerializeToElement(source["intent"]));
        var raw = Data(source);
        var wire = CommercialOriginalV1.Capture(f.Source.Route, CommercialOriginalV1.Hash(raw), raw);
        await f.Db.PublishAsync(wire);
        Assert.Equal("RECEIVED", await f.Owner.ReceiveAsync(f.Caller, raw));
        var h = wire.Coordinates.Source.HandoffId;
        var detail = await f.Owner.DetailAsync(f.Actor, new(h, "1", wire.BodyHash));
        Assert.Equal("PARTICIPANTS_INCOMPLETE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.ContextAsync(f.Actor, new(h, "1", detail.Reference)))).Code);
        Assert.DoesNotContain("PREPARE_DECISION", detail.AvailableActions);
        Assert.Null(f.Source.LastPrepare);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_execution_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Revised_race_lost_prepare_ack_reads_original_grant_before_resuming()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var op = Guid.NewGuid();
        var calls = 0;
        f.Source.AfterGrant = _ =>
        {
            if (++calls == 1) throw new TimeoutException();
            return Task.CompletedTask;
        };
        await Assert.ThrowsAsync<TimeoutException>(() => f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, Decision(ctx, true)));
        Assert.Equal("IN_PROGRESS", (await f.Owner.ReadAsync(f.Actor, op)).Knowledge);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_grant_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        Assert.Equal(op, (await f.Owner.ResumeDecisionAsync(f.Actor, op)).OperationId);
        Assert.Equal(1, calls);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_race_after_lease_takeover_late_worker_cannot_replace_new_wait()
    {
        var f = await Seed();
        f.Db.Clock.Utc = Start.AddMinutes(4);
        var input = FixtureOriginal("handoff-supplement");
        var id = Guid.Parse(input.Coordinates.EventId);
        await f.Owner.ReceiveAsync(f.Caller, input.OriginalBytes());
        f.Db.Clock.Utc = Start.AddMinutes(5);
        using var resume = new ManualResetEventSlim();
        var claimed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = new Queue(f.Db.Connection, () =>
        {
            if (claimed.TrySetResult() && !resume.Wait(TimeSpan.FromSeconds(45))) throw new TimeoutException();
        });
        var old = new CommercialIntakeService(stalled, Protection(f.Db), f.Source, f.Db.Clock);
        var delayed = Task.Run(() => old.ResumeWaitingAsync(f.Caller, id));
        try
        {
            await claimed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            f.Db.Clock.Utc = Start.AddMinutes(6);
            Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ResumeWaitingAsync(f.Caller, id));
            Assert.Equal(2, await f.Db.CountAsync("select attempts::bigint from erp_integration.ic_inbox_v1"));
            // 旧处理者恢复时前驱已经成立，但新租约已经安排了自己的复查时间。
            f.Db.Clock.Utc = Start;
            var ctx = await f.Open("handoff");
            await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx, true));
            f.Db.Clock.Utc = Start.AddMinutes(6).AddSeconds(1);
        }
        finally { resume.Set(); }
        Assert.Equal("WAITING_PREDECESSOR", await delayed);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1 where v=2"));
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ReceiveAsync(f.Caller, input.OriginalBytes()));
        f.Db.Clock.Utc = Start.AddMinutes(7);
        Assert.Equal("RECEIVED", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal(3, await f.Db.CountAsync("select attempts::bigint from erp_integration.ic_inbox_v1 where v=2"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_race_last_claim_interruption_retains_original_and_never_starts_an_extra_attempt()
    {
        var f = await Seed();
        f.Db.Clock.Utc = Start.AddMinutes(4);
        var input = FixtureOriginal("handoff-supplement");
        var id = Guid.Parse(input.Coordinates.EventId);
        await f.Owner.ReceiveAsync(f.Caller, input.OriginalBytes());
        for (int n = 0; n < 19; n++)
        {
            f.Db.Clock.Utc = f.Db.Clock.Utc.AddMinutes(11);
            Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        }
        f.Db.Clock.Utc = f.Db.Clock.Utc.AddMinutes(11);
        f.Source.OnVerify = () => throw new TimeoutException();
        await Assert.ThrowsAsync<TimeoutException>(() => f.Owner.ResumeWaitingAsync(f.Caller, id));
        f.Db.Clock.Utc = f.Db.Clock.Utc.AddMinutes(1);
        f.Source.OnVerify = null;
        Assert.Equal("DEAD", await f.Owner.ResumeWaitingAsync(f.Caller, id));
        Assert.Equal(1, await f.Db.CountAsync("""
            select count(*) from erp_integration.ic_inbox_v1 where state='DEAD' and attempts=20 and missing_from=1
            and missing_to=1 and lease_until is null and next_attempt is null and octet_length(original_cipher)>0
            """));
    }
}
