using CP6.Core.Services.ErpIntegration;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Tests.Erp.CommercialOriginalWireTests;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionV1;

namespace CP6.Tests.Erp;

public sealed partial class CommercialIntakePostgreSqlTests
{
    private async Task ChangeAction(Flow f, string action)
    {
        await using var core = fixture.Context(f.Actor.TenantId, new NpgsqlConnectionStringBuilder(f.Db.Connection).Database!);
        var menu = await core.Sys_Menus.SingleAsync(x => x.MenuKey == "commercial-intake");
        Assert.Equal(1, await core.Sys_MenuActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == action)
            .ExecuteUpdateAsync(update => update.SetProperty(a => a.ActionCode, "disabled-" + action)));
    }

    [CurrentPermissionPostgresFact]
    public async Task Local_IAM_revocation_after_prepare_prevents_final_business_writes()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        f.Source.BeforeGrant = () => ChangeAction(f, "decide");
        var ex = await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx, true)));
        Assert.Equal("FORBIDDEN", ex.Code);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Lost_reply_can_recover_after_decide_revocation_but_not_result_revocation()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var op = Guid.NewGuid();
        var body = Decision(ctx, true);
        await f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, body);
        await ChangeAction(f, "decide");
        f.Db.Clock.Utc = Start.AddMinutes(30);
        var recovered = await f.Owner.ReadAsync(f.Actor, op);
        Assert.Equal("FOUND", recovered.Knowledge);
        Assert.Equal("IR-NEEDS-V1", recovered.Result!.MainReceiptId);
        Assert.True((await f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, body)).Replayed);
        await ChangeAction(f, "result");
        Assert.Equal("FORBIDDEN", (await Assert.ThrowsAsync<CommercialProtocolException>(() => f.Owner.ReadAsync(f.Actor, op))).Code);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_result_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Source_revocation_first_denies_new_grant_and_business_outbox()
    {
        var f = await Seed();
        var context = await f.Open("handoff");
        var participant = new IcParticipantV1("CRM_HO", Subject(FixtureOriginal("handoff")), MainIntakeNewEffect);
        var control = new IcSourceControlRefV1("SUBJECT", "CRM_HO", NaturalSubjectKey(participant), "subject-1");
        var decision = CommercialProtectionScenario.Decision;
        var revoked = await f.Db.Owner.RevokeAsync(FixtureTenant, control, new(Guid.NewGuid(), "subject-2", "revoke", decision));
        Assert.Equal("BLOCKED", revoked.NewGrants);
        Assert.Equal("SOURCE_DENIED", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), context.EditEtag, Decision(context, true)))).Code);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Abort_before_late_worker_commits_nothing_and_cannot_reopen()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var op = Guid.NewGuid();
        f.Source.AfterGrant = async grant =>
        {
            var aborted = await f.Db.Owner.AbortAsync(grant.Execution, "SOURCE_REVOKE_REQUESTED", CommercialProtectionScenario.Decision);
            Assert.Equal("ABORTED", aborted.State.State);
            Assert.Equal("SETTLED", (await f.Db.Owner.SettleAsync("CRM_HO", grant.ProtectionKey, grant.Execution, aborted.State.Terminal!)).Knowledge);
        };
        for (var i = 0; i < 2; i++)
            Assert.Equal("EXECUTION_ABORTED", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
                f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, Decision(ctx, true)))).Code);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_result_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Fault_after_business_writes_rolls_back_and_retries_original_execution()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var op = Guid.NewGuid();
        var body = Decision(ctx, true);
        f.Source.FailPublication = true;
        Assert.Equal("SIMULATED_ROLLBACK", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, body))).Code);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_result_v1"));
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
        Assert.Equal("READY", (await f.Db.Owner.ReadExecutionAsync(f.Source.Execution!)).State.State);
        f.Source.FailPublication = false;
        Assert.Equal("COMMITTED", (await f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, body)).State);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
    }
}
