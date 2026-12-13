using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.ErpIntegration;
using static CP6.Tests.Erp.CommercialOriginalWireTests;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;

namespace CP6.Tests.Erp;

public sealed partial class CommercialIntakePostgreSqlTests
{
    private static byte[] Variant(string legal, Guid? eventId = null, Guid? tenant = null, Guid? h = null)
    {
        var body = JsonNode.Parse(FixtureBytes("handoff"))!;
        body["eventId"] = eventId ?? Guid.NewGuid();
        body["tenantId"] = tenant ?? FixtureTenant;
        body["intent"]!["tenantId"] = tenant ?? FixtureTenant;
        body["intent"]!["targetLegalEntityKey"] = legal;
        if (h != null)
        {
            body["handoffId"] = h;
            body["originalIntentId"] = Guid.NewGuid();
        }
        body["intentDigest"] = Digest("OPP-INTENT-CANON-1", JsonSerializer.SerializeToElement(body["intent"]));
        return Data(body);
    }

    [CurrentPermissionPostgresFact]
    public async Task Same_event_other_body_and_cross_legal_binding_never_replace_the_root()
    {
        var f = await Seed();
        var original = FixtureOriginal("handoff");
        var bytes = original.OriginalBytes();
        var results = await Task.WhenAll(f.Owner.ReceiveAsync(f.Caller, bytes),
            f.Owner.ReceiveAsync(f.Caller, Variant("MAIN-CN-01")));
        Assert.All(results, s => Assert.Equal("RECEIVED", s));
        Assert.Equal("EVENT_BODY_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, [.. bytes, 32]));
        f.Source.Legal = ["MAIN-CN-02"];
        f.Source.Route = f.Source.Route with { LegalEntityKey = "MAIN-CN-02" };
        Assert.Equal("HANDOFF_IDENTITY_BINDING_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, Variant("MAIN-CN-02")));
        Assert.Empty((await f.Owner.QueryAsync(f.Actor, Pending)).Items);
        Assert.Equal("REQUEST_NOT_AVAILABLE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DetailAsync(f.Actor, new(original.Coordinates.Source.HandoffId, "1", original.BodyHash)))).Code);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_quarantine_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Hidden_requirement_and_drift_cannot_authorize_a_decision()
    {
        var f = await Seed();
        var context = await f.Open("handoff");
        f.Source.Visible = Sections[1..];
        var key = context.Locator;
        var hidden = await f.Owner.DetailAsync(f.Actor, new(key.HandoffId, key.RequestVersion, context.Detail.RequestBodyHash));
        Assert.False(hidden.DecisionContentComplete);
        Assert.Equal("REDACTED", hidden.Requirement.Visibility);
        Assert.Null(hidden.Requirement.Value);
        Assert.DoesNotContain("PREPARE_DECISION", hidden.AvailableActions);
        await Assert.ThrowsAsync<CommercialProtocolException>(() => f.Owner.ContextAsync(f.Actor, new(key.HandoffId, "1", hidden.Reference)));
        f.Source.Visible = Sections;
        f.Source.Field = "field-2";
        await Assert.ThrowsAsync<CommercialProtocolException>(() => f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), context.EditEtag, Decision(context, true)));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Current_nested_IAM_field_denial_and_opaque_object_errors_cannot_be_bypassed_with_old_detail()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var key = new IcDetailQueryV1(ctx.Locator.HandoffId, "1", ctx.Detail.RequestBodyHash);
        var before = new IcContextQueryV1(key.HandoffId, "1", ctx.Detail);
        Assert.Equal("REQUEST_NOT_AVAILABLE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DetailAsync(f.Actor, key with { HandoffId = Guid.NewGuid() }))).Code);
        Assert.Equal("ORIGINAL_REQUEST_CHANGED", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DetailAsync(f.Actor, key with { ExpectedRequestBodyHash = new string('0', 64) }))).Code);
        await using var core = fixture.Context(FixtureTenant, new Npgsql.NpgsqlConnectionStringBuilder(f.Db.Connection).Database!);
        core.Sys_RoleFieldPerms.Add(new()
        {
            RoleId = 72,
            ResourceKey = "commercial-intake",
            FieldName = "requirement.lines",
            Access = 3
        });
        await core.SaveChangesAsync();
        var masked = await f.Owner.DetailAsync(f.Actor, key);
        Assert.Equal("REDACTED", masked.Requirement.Visibility);
        Assert.Null(masked.Requirement.Value);
        Assert.False(masked.DecisionContentComplete);
        Assert.Equal("STALE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.ContextAsync(f.Actor, before))).Code);
        Assert.Equal("STALE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx, true)))).Code);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_execution_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wrong_consumer_or_source_time_or_stale_minimum_cannot_prove_an_empty_directory()
    {
        var f = await Seed();
        f.Source.Route = f.Source.Route with { Consumer = "OTHER" };
        Assert.Equal("FORBIDDEN", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff")))).Code);
        f.Source.Route = FixtureRoute("handoff");
        Assert.Equal("SOURCE_TIME_INVALID", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff-supplement")))).Code);
        var route = FixtureRoute("quote");
        var key = FixtureOriginal("quote").Coordinates;
        var q = new IcCutQueryV1(Guid.NewGuid(), new string('c', 64), S13(),
            [new(new(route.Producer, route.Contract, route.Epoch), key.BusinessKey, key.Ordinal, key.BusinessDigest)]);
        Assert.Equal("UNPROVEN", (await f.Owner.CutAsync(f.Caller, q, default)).Knowledge);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1"));
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Writer_coverage_and_disclosure_must_still_hold_at_the_final_fence()
    {
        var f = await Seed();
        var context = await f.Open("handoff");
        var op = Guid.NewGuid();
        f.Source.AfterGrant = _ =>
        {
            f.Source.Complete = false;
            return Task.CompletedTask;
        };
        var failure = await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, op, context.EditEtag, Decision(context, true)));
        Assert.Equal("STALE", failure.Code);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
        f.Source.Complete = true;
        f.Source.AfterGrant = null;
        await f.Owner.ResumeDecisionAsync(f.Actor, op);
        var cut = (await f.Owner.CutAsync(f.Caller, new(Guid.NewGuid(), new string('d', 64), S13(), []), default)).Cut!;
        Assert.Equal("UNCHANGED", (await f.Owner.RecheckAsync(f.Caller, new(cut), default)).Knowledge);
        f.Source.Legal = ["MAIN-CN-02"];
        Assert.Equal("REQUEST_NOT_AVAILABLE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.InspectAsync(f.Caller, S13()))).Code);
        Assert.Equal("FORBIDDEN", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.ReadAsync(f.Actor, op))).Code);
    }

    [CurrentPermissionPostgresFact]
    public async Task Unknown_scope_and_forged_proof_cannot_turn_a_read_into_authorized_disclosure()
    {
        var f = await Seed();
        var query = S13();
        f.Source.WrongSigner = true;
        Assert.Equal("ORIGINAL_UNPROVEN", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.OriginalsAsync(f.Caller, query))).Code);
        f.Source.WrongSigner = false;
        f.Source.Field = "";
        var original = FixtureOriginal("handoff");
        await f.Owner.ReceiveAsync(f.Caller, original.OriginalBytes());
        var detail = await f.Owner.DetailAsync(f.Actor, new(query.Request.HandoffId, "1", original.BodyHash));
        Assert.Equal("UNPROVEN", detail.Requirement.Visibility);
        Assert.Null(detail.Requirement.Value);
        Assert.False(detail.DecisionContentComplete);
        Assert.DoesNotContain("PREPARE_DECISION", detail.AvailableActions);
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Revised_authorities_unregistered_permission_issuer_cannot_use_ordinary_ho_grant()
    {
        var f = await Seed();
        var payload = JsonNode.Parse(FixtureBytes("handoff"))!;
        payload["sourcePermissionEvidence"]!["authority"] = "OTHER_OWNER";
        var bytes = Data(payload);
        var wire = CommercialOriginalV1.Capture(f.Source.Route, CommercialOriginalV1.Hash(bytes), bytes);
        await f.Db.PublishAsync(wire);
        await f.Owner.ReceiveAsync(f.Caller, bytes);
        var h = wire.Coordinates.Source.HandoffId;
        var detail = await f.Owner.DetailAsync(f.Actor, new(h, "1", wire.BodyHash));
        Assert.Equal("PARTICIPANTS_INCOMPLETE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.ContextAsync(f.Actor, new(h, "1", detail.Reference)))).Code);
        Assert.Null(f.Source.LastPrepare);
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_authorities_decision_proof_cannot_borrow_other_owner()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var payload = JsonNode.Parse(Decision(ctx, true))!;
        payload["decisionEvidence"]![0]!["authority"] = "ANOTHER";
        Assert.Equal("PARTICIPANTS_INCOMPLETE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Data(payload)))).Code);
        Assert.Null(f.Source.LastPrepare);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_command_v1"));
    }
}
