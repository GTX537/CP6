using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.ErpIntegration;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Tests.Erp.CommercialOriginalWireTests;

namespace CP6.Tests.Erp;

public sealed partial class CommercialIntakePostgreSqlTests
{
    private static T Vector<T>(string name) => JsonSerializer.Deserialize<T>(FixtureBytes("ic-" + name), CommercialCanonicalV1.Json)!;

    [Fact]
    public void R1_vectors_preserve_detail_context_digest_and_both_commands()
    {
        var detail = Vector<IcRequestDetailV1>("F01-05");
        var encoded = JsonNode.Parse(FixtureBytes("ic-F01-05"))!;
        encoded["reference"]!.AsObject().Remove("detailDigest");
        Assert.Equal(detail.Reference.DetailDigest, Digest("IC-DETAIL-1", encoded));
        Assert.Equal(FixtureOriginal("handoff-supplement").BodyHash, detail.Reference.RequestBodyHash);
        var query = Vector<IcContextQueryV1>("IC01");
        var context = Vector<IcContextV1>("IC02");
        Assert.Equal(detail.Reference, query.Detail);
        Assert.Equal(query.Detail, context.Detail);
        var hash = Digest("IC-INTAKE-CONTEXT-1", JsonSerializer.SerializeToElement(context, CommercialCanonicalV1.Json),
            omitRoot: ["contextHash", "editEtag"]);
        Assert.Equal(context.ContextHash, hash);
        Assert.Equal(hash, Vector<IcDecisionV1>("IC03").ContextHash);
        Assert.Equal(hash, Vector<IcDecisionV1>("IC08").ContextHash);
        Assert.True(detail.SubmittedAt <= detail.ReceivedAt && detail.ReceivedAt <= detail.AsOf &&
            detail.AsOf <= context.SourceObservation.ObservedAt);
    }

    [CurrentPermissionPostgresFact]
    public async Task F04_other_legal_original_conflicts_before_a_second_slot_or_intake()
    {
        var f = await Seed();
        await f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff"));
        f.Db.Clock.Utc = Start.AddMinutes(4);
        f.Source.Route = f.Source.Route with { LegalEntityKey = "MAIN-CN-02" };
        f.Source.Legal = ["MAIN-CN-02"];
        Assert.Equal("HANDOFF_IDENTITY_BINDING_CONFLICT", await f.Owner.ReceiveAsync(f.Caller, FixtureBytes("ic-F04-N01")));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_handoff_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1 where legal='MAIN-CN-02'"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task S30_to_S34_uses_live_references_over_original_F01_and_IC_decision_payloads()
    {
        var f = await Seed();
        var filter = Vector<IcCandidateQueryV1>("F01-01");
        Assert.Empty((await f.Owner.QueryAsync(f.Actor, filter)).Items);
        Assert.Equal("NOT_OBSERVED", (await f.Owner.OriginalsAsync(f.Caller, S13())).Observation);
        var first = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
        var old = await f.Owner.OriginalsAsync(f.Caller, S13());
        Assert.Equal(Data(Vector<JsonElement>("S16")), Convert.FromBase64String(Assert.Single(old.Results).OriginalBodyBase64));
        var second = FixtureOriginal("handoff-supplement");
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(1);
        await f.Db.PublishAsync(second);
        Assert.Equal("RECEIVED", await f.Owner.ReceiveAsync(f.Caller, second.OriginalBytes()));
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(4);
        var item = Assert.Single((await f.Owner.QueryAsync(f.Actor, filter)).Items);
        Assert.Equal(Assert.Single(Vector<IcCandidatePageV1>("F01-03").Items), item);
        var expected = Vector<IcRequestDetailV1>("F01-05");
        Assert.Equal(expected.Locator, item.Locator);
        Assert.Equal(expected.Reference.RequestBodyHash, item.RequestBodyHash);
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(5);
        var select = new IcDetailQueryV1(item.Locator.HandoffId, item.Locator.RequestVersion, item.RequestBodyHash);
        f.Source.Visible = Sections[1..];
        var redacted = await f.Owner.DetailAsync(f.Actor, select);
        Assert.Equal(Vector<IcRequestDetailV1>("F01-06").Requirement, redacted.Requirement);
        Assert.False(redacted.DecisionContentComplete);
        Assert.DoesNotContain("PREPARE_DECISION", redacted.AvailableActions);
        f.Source.Visible = Sections.Except(["requestedBy"]).ToArray();
        var detail = await f.Owner.DetailAsync(f.Actor, select);
        Assert.Equal(Data(expected with { Reference = detail.Reference }), Data(detail));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        var query = Vector<IcContextQueryV1>("IC01") with { Detail = detail.Reference };
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(12);
        f.Source.ObservedAt = Start.AddMinutes(3).AddSeconds(10);
        var context = await f.Owner.ContextAsync(f.Actor, query);
        Assert.Equal(f.Source.ObservedAt, context.SourceObservation.ObservedAt);
        Assert.Equal(Digest("IC-INTAKE-CONTEXT-1", JsonSerializer.SerializeToElement(context, CommercialCanonicalV1.Json),
            omitRoot: ["contextHash", "editEtag"]), context.ContextHash);
        var op = Guid.Parse("f1000000-0000-4000-8000-000000000002");
        byte[] Bind(string name) => Data(Vector<IcDecisionV1>(name) with
        { ContextId = context.ContextId, ContextHash = context.ContextHash });
        f.Db.Clock.Utc = Start.AddMinutes(4);
        var answer = await f.Owner.DecideAsync(f.Actor, op, context.EditEtag, Bind("IC03"));
        Assert.Equal("INTAKE-SUP-2", answer.IntakeId);
        Assert.Equal("COMMAND_CONFLICT", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, op, context.EditEtag, Bind("IC08")))).Code);
        var q = S13() with { Request = new("COMMERCIAL", item.Locator.HandoffId, "2", item.Locator.IntentDigest) };
        var result = Assert.Single((await f.Owner.OriginalsAsync(f.Caller, q)).Results);
        Assert.Equal(Data(Vector<JsonElement>("S34")), Convert.FromBase64String(result.OriginalBodyBase64));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1 where v=2"));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_intake_v1 where v=2"));
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task F02_original_control_blocks_grant_before_v2_decision_and_abort_first_cannot_reopen()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
        var revoke = Vector<JsonElement>("F02-05");
        var abort = Vector<JsonElement>("F02-N01");
        var denied = Vector<IcProtectionReadV1>("F02-N04");
        var expected = Vector<IcExecutionReadV1>("F02-N02");
        var second = FixtureOriginal("handoff-supplement");
        var request = revoke.GetProperty("subject");
        Assert.Equal(second.BodyHash, request.GetProperty("originalBodyHash").GetString());
        Assert.Equal(second.Coordinates.Source, request.GetProperty("source").Deserialize<CommercialSourceHandoffV1>(CommercialCanonicalV1.Json));
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(1);
        f.Source.Watermark = revoke.GetProperty("expectedControlWatermark").GetString()!;
        await using (var db = await f.Db.OpenAsync())
        await using (var tx = await db.BeginTransactionAsync())
        {
            await using var fact = new Npgsql.NpgsqlCommand("insert into ic_fixture.source_fact values(@t,@hash)", db, tx);
            fact.Parameters.AddWithValue("t", FixtureTenant);
            fact.Parameters.AddWithValue("hash", second.BodyHash);
            await fact.ExecuteNonQueryAsync();
            await f.Db.Owner.PublishWithinAsync(db, tx, second,
                new("CRM_HO", "1", "fixture-writers-v1", f.Source.Watermark, "purpose-2", "policy-1", null));
            await tx.CommitAsync();
        }
        await f.Owner.ReceiveAsync(f.Caller, second.OriginalBytes());
        var h = second.Coordinates.Source.HandoffId;
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(5);
        var detail = await f.Owner.DetailAsync(f.Actor, new(h, "2", second.BodyHash));
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(10);
        var ctx = await f.Owner.ContextAsync(f.Actor, new(h, "2", detail.Reference));
        var op = expected.Execution.OperationId;
        IcProtectionGrantV1? held = null;
        f.Source.AfterGrant = async grant =>
        {
            held = grant;
            Assert.Equal(expected.Execution.ExecutionGeneration, grant.Execution.ExecutionGeneration);
            var block = await f.Db.Owner.RevokeAsync(FixtureTenant, grant.ProtectedControls.Single(x => x.Kind == "SUBJECT"),
                new(revoke.GetProperty("revocationId").GetGuid(), "subject-3", revoke.GetProperty("reasonCode").GetString()!,
                    revoke.GetProperty("decision").Deserialize<IcEvidenceRefV1>(CommercialCanonicalV1.Json)!));
            Assert.Equal("BLOCKED", block.NewGrants);
            Assert.Equal("PENDING_TERMINAL", block.ExistingGrants);
            f.Db.Clock.Utc = denied.AsOf;
            f.Source.AfterGrant = null;
            var ex = await Assert.ThrowsAsync<CommercialProtocolException>(() =>
                f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx)));
            Assert.Equal("SOURCE_DENIED", ex.Code);
            Assert.Equal(denied.Knowledge, f.Source.LastPrepare!.Knowledge);
            Assert.Null(f.Source.LastPrepare.Grant);
            Assert.True(f.Source.LastPrepare.NewGrantsBlocked);
            f.Db.Clock.Utc = expected.Terminal!.RecordedAt;
            var consumer = new CommercialProtectionOwnerV1(new Queue(f.Db.Connection), Protection(f.Db),
                f.Source, f.Source, f.Db.Clock);
            var final = await consumer.AbortAsync(grant.Execution, abort.GetProperty("reasonCode").GetString()!,
                abort.GetProperty("sourceDecision").Deserialize<IcEvidenceRefV1>(CommercialCanonicalV1.Json)!);
            Assert.Equal(expected.State, final.State.State);
            Assert.Equal(expected.Terminal.AbortCode, final.State.Terminal!.AbortCode);
            Assert.Equal("SETTLED", (await f.Db.Owner.SettleAsync("CRM_HO", grant.ProtectionKey, grant.Execution, final.State.Terminal)).Knowledge);
        };
        for (int attempt = 0; attempt < 2; attempt++)
            Assert.Equal("EXECUTION_ABORTED", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
                f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, Decision(ctx)))).Code);
        Assert.NotNull(held);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1 where v=2"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1 where v=2"));
    }
}
