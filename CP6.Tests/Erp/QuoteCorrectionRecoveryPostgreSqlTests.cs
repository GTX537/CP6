using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0411R1C_Intake_correction_checks_control_and_expiry_before_publication()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var intake = new QuoteIntake(bridge, http);
        var f = await PublishOffer(h, await DirectSeal(h, intake: intake, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var source = new AssessmentFixture();
        var owner = DirectOwner(h, f.Fixture, source: intake, evidence: f.Source, assessments: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(f.Root, 1, (await AcceptancePlan(f, c)).Request, default));
        var colleague = new CP6.Entity.DomainModels.Sys.Sys_User { UserName = "quote-corrector", RoleId = 72 };
        h.Db.Sys_Users.Add(colleague);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        f.Fixture.Quote.Host.AdditionalOperator = colleague.Id;
        var second = DirectOwner(DecisionActor(h, colleague.Id), f.Fixture, source: intake, evidence: f.Source, assessments: source);
        // 估算目录默认只读本人。先证实第二人不能越权读原评估，再在隔离夹具授予所需范围。
        var restricted = AcceptanceApi(second, Guid.NewGuid(), first.ControlTag);
        var unreadable = source.Prepare(f, first, first.Fact, false);
        Assert.Equal(AcceptanceRefusal(restricted, await restricted.Assessment(f.Root, unreadable, default), 404),
            AcceptanceRefusal(restricted, await restricted.Assessment(f.Root, unreadable with { AssessmentId = Guid.NewGuid() }, default), 404));
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = EstimateSheetPriceOwnerV2.Resource, ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        async Task Check(QuoteFactCorrectionInputV1 plan, string reason)
        {
            var api = CorrectApi(owner, plan);
            var reply = AcceptanceData<QuoteFactCorrectionCheckV1>(api, await api.CheckCorrection(f.Root, plan, default));
            Assert.Equal(("REJECTED", reason), (reply.Knowledge, reply.Reason));
            Assert.Null(reply.Result);
        }
        var fact = first.Fact;
        foreach (var restore in new[] { false, true })
        {
            var query = source.Prepare(f, first, fact, restore);
            var old = await CorrectionPlan(owner, first, query);
            var other = await CorrectionPlan(second, first, query);
            if (restore)
            {
                clock.FinalClock = old.ExpiresAt;
                f.Source.Authorized = false;
                await Check(old, "CORRECTION_PLAN_EXPIRED");
                f.Source.Authorized = true;
                clock.FinalClock = null;
            }
            var completed = await Correct(second, other);
            Assert.Equal(colleague.Id, completed.RecordedBy);
            fact = completed.Fact;
            await Check(old, "CORRECTION_PLAN_STALE");
            clock.FinalClock = old.ExpiresAt;
            await Check(old, "CORRECTION_PLAN_STALE");
            clock.FinalClock = null;
        }
        Assert.Equal(fact, (await owner.CurrentAcceptance(f.Root, 1, default)).Fact);
        // 本人旧预览号失去签发读权后，试办与空号一样，实际写仍不得覆盖原件。
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.ActionCode == "issue")
            .ExecuteUpdateAsync(update => update.SetProperty(r => r.ActionCode, "inactive-issue")) > 0);
        var read = AcceptanceData<QuoteCorrectionReadV1>(c, await c.Assessment(f.Root, source.Prepare(f, first, fact, false), default));
        foreach (var key in new[] { f.PreviewKey, Guid.NewGuid() })
        {
            var plan = AcceptanceData<QuoteFactCorrectionInputV1>(c,
                await c.PreviewCorrection(f.Root, new(read.ReadId, key), default));
            var api = CorrectApi(owner, plan);
            Assert.Equal("NOT_OBSERVED", AcceptanceData<QuoteFactCorrectionCheckV1>(api,
                await api.CheckCorrection(f.Root, plan, default)).Knowledge);
            if (key == f.PreviewKey) AcceptanceRefusal(api, await api.Correct(f.Root, plan, default), 404);
        }
        Assert.Equal(fact, (await owner.CurrentAcceptance(f.Root, 1, default)).Fact);
        Assert.Equal(2, await UseReceiptCount(h));
    }
}
