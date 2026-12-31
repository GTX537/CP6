using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 取 PostgreSQL 能表示的第一个到期时点，避免把不足一微秒的尾数截到有效期内。
    private static DateTimeOffset PreviewDeadline(DateTimeOffset until) => until.AddTicks((10 - until.Ticks % 10) % 10);

    [CurrentPermissionPostgresFact]
    public Task WP0412B4_A1_Expired_quote_is_not_missing_sources() => PreviewRejection("QUOTE_EXPIRED", "重新确认");

    [CurrentPermissionPostgresFact]
    public Task WP0412B4_A2_Disabled_approver_is_not_hidden_from_authorized_operator() =>
        PreviewRejection("QUOTE_APPROVER_DISABLED", "审批负责人");

    [CurrentPermissionPostgresFact]
    public Task WP0412B4_A3_Approver_lost_confirm_but_operator_kept_access() =>
        PreviewRejection("QUOTE_APPROVER_INELIGIBLE", "审批负责人");

    [CurrentPermissionPostgresFact]
    public Task WP0412B4_A4_Disabled_salesperson_is_distinct_from_lost_operator_access() =>
        PreviewRejection("QUOTE_SALESPERSON_DISABLED", "销售负责人");

    private async Task PreviewRejection(string reason, string advice)
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        var f = await PreviewSample(h);
        var q = f.Offer.Fixture.Quote;
        var owner = PreviewOwner(h, f, new());
        var body = await PreviewInput(owner, f);
        var api = IntentApi(owner, Guid.NewGuid());
        async Task<byte[]> Hidden(Guid root, QuoteOrderSourcePreviewInputV1 request) =>
            Encoding.UTF8.GetBytes(AcceptanceRefusal(api, await api.PreviewOrderSource(root, 1, request, default), 404));
        var absent = await Hidden(Guid.NewGuid(), body);
        switch (reason)
        {
            case "QUOTE_EXPIRED":
                clock.FinalClock = PreviewDeadline(f.Seal.Content.Sources.ValidUntil);
                Assert.True(clock.FinalClock < f.Seal.Content.Body.ValidUntilUtc);
                Assert.Contains("QUOTE_SOURCE_EXPIRED", AcceptanceRefusal(api,
                    await api.PreviewOrderSource(f.Root, 1, body, default), 409));
                clock.FinalClock = PreviewDeadline(f.Seal.Content.Body.ValidUntilUtc!.Value);
                break;
            case "QUOTE_APPROVER_DISABLED":
                Assert.Equal(1, await h.Db.Sys_Users.Where(u => u.Id == q.Reviewer)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.Enable, false)));
                break;
            case "QUOTE_APPROVER_INELIGIBLE":
                var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
                h.Db.Sys_RoleActions.Add(new() { RoleId = 73, MenuId = menu.MenuId, ActionCode = "query" });
                h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 73, ResourceKey = FormalQuoteOwnerV1.Resource, ScopeType = 5 });
                await h.Db.SaveChangesAsync();
                h.Db.ChangeTracker.Clear();
                Assert.Equal(1, await h.Db.Sys_UserRoles.Where(r => r.UserId == q.Reviewer && r.RoleId == 72)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.RoleId, 73)));
                break;
            default:
                Assert.Equal(1, await h.Db.MasterStaffs.Where(s => s.TenantId == h.Tenant &&
                    s.StaffCd == q.Body.StaffCd && s.BaseCd == q.Body.BaseCd)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));
                break;
        }
        Assert.Equal(absent, await Hidden(f.Root, body with { ExpectedPlanId = Guid.NewGuid() }));
        var refusal = AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, body, default), 409);
        var response = JsonSerializer.Deserialize<JsonElement>(refusal);
        Assert.Equal(reason, response.GetProperty("code").GetString());
        Assert.Contains(advice, response.GetProperty("message").GetString());
        Assert.True(response.GetProperty("noEffectProven").GetBoolean());
        await DropIntentAction(h, "customer.evidence.read");
        Assert.Equal(absent, await Hidden(f.Root, body));
        await DropIntentAction(h, "order-source.preview");
        Assert.Equal(absent, await Hidden(f.Root, body));
        Assert.Empty((await PreviewBook(h, f)).Previews);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B4_B1_Stable_customer_evidence_ignores_lease_refresh_but_checks_final_expiry()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        var f = await PreviewSample(h);
        var sales = new SimulatedSalesCreation();
        var owner = PreviewOwner(h, f, sales);
        var input = await PreviewInput(owner, f);
        var manual = IntentApi(owner, Guid.NewGuid());
        Assert.Contains("QUOTE_COMMAND_INVALID", AcceptanceRefusal(manual, await manual.PreviewOrderSource(f.Root, 1,
            WithRenewal(input, Guid.NewGuid()), default), 400));
        Assert.False(JsonSerializer.SerializeToElement(input, JsonSerializerOptions.Web).TryGetProperty("mappingRenewalId", out _));
        var first = await owner.PreviewOrderSource(f.Root, 1, input, IntentHeaders(Guid.NewGuid()), default);
        var check = input with { ExpectedPlanId = first.Preview!.PlanId };
        f.Offer.Source.Expires = DateTimeOffset.UtcNow.AddMinutes(13);
        var api = IntentApi(owner, Guid.NewGuid());
        AcceptanceData<QuoteIntentCommandV1>(api, await api.PreviewOrderSource(f.Root, 1, check, default));
        var late = IntentApi(owner, Guid.NewGuid());
        sales.BeforeFinal = () => clock.FinalClock = PreviewDeadline(f.Offer.Source.Expires);
        Assert.Contains("CUSTOMER_EVIDENCE_CHANGED", AcceptanceRefusal(late,
            await late.PreviewOrderSource(f.Root, 1, check, default), 412));
        clock.FinalClock = null;
        sales.BeforeFinal = () => clock.FinalClock = PreviewDeadline(f.Seal.Content.Body.ValidUntilUtc!.Value);
        Assert.Contains("QUOTE_EXPIRED", AcceptanceRefusal(late,
            await late.PreviewOrderSource(f.Root, 1, check, default), 409));
        Assert.Equal(2, (await PreviewBook(h, f)).Previews.Length);
    }

    private static QuoteOrderSourcePreviewInputV1 WithRenewal(QuoteOrderSourcePreviewInputV1 input, Guid id) =>
        JsonSerializer.SerializeToElement(new { input.OrderIntentId, input.SalesOrganization, input.ExpectedPlanId,
            mappingRenewalId = id.ToString("D").ToUpperInvariant() }, JsonSerializerOptions.Web)
            .Deserialize<QuoteOrderSourcePreviewInputV1>(JsonSerializerOptions.Web)!;

    [CurrentPermissionPostgresFact]
    public async Task WP0412B4_B2_Intake_requires_explicit_current_renewal_and_pins_it_to_plan()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal, new Uri(OwnedHttpPort.Url()).Port);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http) { NeedReplacement = true };
        var other = new QuoteIntake(bridge, http, Guid.NewGuid());
        source.AfterLink = async workspace =>
        {
            bridge.Account(other.Account, "00004104");
            other.Observation = await ObserveAccount(workspace, other.Account);
            var partner = source.Replacement;
            var linked = await QuoteIntake.Apply(workspace, await other.Preview(h, workspace, "LINK", partner.Id, partner.Code));
            other.Semantic = linked.GetProperty("receipt").GetProperty("mapping").GetProperty("semanticHash").GetString()!;
            await other.Guard(h, true);
        };
        var fixture = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var offer = await PublishOffer(h, fixture, new());
        var c = AcceptanceApi(DirectOwner(h, fixture, source: source, evidence: offer.Source), Guid.NewGuid(), offer.Issued.IssuedTag);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(offer.Root, 1, (await AcceptancePlan(offer, c)).Request, default));
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.prepare");
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.read");
        var f = await GrantPreview(h, new(offer, accepted));
        var sales = new SimulatedSalesCreation();
        var owner = DirectOwner(h, f.Offer.Fixture, source: source, evidence: offer.Source, salesCreation: sales);
        var input = await PreviewInput(owner, f);
        var old = await h.Db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT expires_at AS "Value" FROM main_bp.mapping_account_observations
            WHERE tenant_id={h.Tenant} AND observation_id={source.Observation}
            """).SingleAsync();
        async Task Refuse(QuoteOrderSourcePreviewInputV1 body, string code, int status = 409)
        {
            var api = IntentApi(owner, Guid.NewGuid());
            var response = AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, body, default), status);
            Assert.Equal(code, JsonSerializer.Deserialize<JsonElement>(response).GetProperty("code").GetString());
        }
        clock.FinalClock = old;
        await Refuse(input, "QUOTE_MAPPING_EXPIRED");
        clock.FinalClock = accepted.RecordedAt.AddMinutes(10).AddMilliseconds(1);
        var workspace = MappingService(h, h.Db, fixture.Quote.Protection, source.Mapping);
        var foreign = await workspace.RenewMappingAsync(new(Guid.NewGuid(), DirectLegal, other.Account,
            source.Replacement.Id, 1, other.Semantic));
        var proof = await workspace.RenewMappingAsync(RenewalFor(fixture, source));
        var next = await workspace.RenewMappingAsync(RenewalFor(fixture, source));
        await Refuse(input, "QUOTE_MAPPING_EXPIRED");
        await Refuse(WithRenewal(input, foreign.ProofId), "QUOTE_MAPPING_RENEWAL_INVALID");
        await Refuse(WithRenewal(input, Guid.NewGuid()), "QUOTE_MAPPING_RENEWAL_INVALID");
        await Refuse(WithRenewal(input, Guid.Empty), "QUOTE_COMMAND_INVALID", 400);
        var selected = WithRenewal(input, proof.ProofId);
        var first = await owner.PreviewOrderSource(f.Root, 1, selected, IntentHeaders(Guid.NewGuid()), default);
        var original = Assert.Single((await PreviewBook(h, f)).Previews);
        Assert.Contains(original.Expected.Sources, s => s.Scope == "MAPPING_RENEWAL" &&
            s.Watermark == proof.ProofId.ToString("D") && s.Proof == proof.Reference.Digest);
        var check = selected with { ExpectedPlanId = first.Preview!.PlanId };
        await Refuse(WithRenewal(check, next.ProofId), "QUOTE_PREVIEW_RENEWAL_CHANGED", 412);
        var sameKey = IntentApi(owner, first.CommandKey);
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(sameKey, await sameKey.PreviewOrderSource(f.Root, 1,
            WithRenewal(input, next.ProofId), default), 409));
        await owner.PreviewOrderSource(f.Root, 1, check, IntentHeaders(Guid.NewGuid()), default);
        sales.BeforeFinal = () => clock.FinalClock = proof.ExpiresAt;
        await Refuse(check, "QUOTE_MAPPING_RENEWAL_EXPIRED");
        Assert.Equal(proof.ExpiresAt, clock.FinalClock);
        await Refuse(selected, "QUOTE_MAPPING_RENEWAL_EXPIRED");
        Assert.Equal(Digest(first), Digest(await owner.RecoverCommand(first.CommandKey, default)));
        Assert.Equal(2, (await PreviewBook(h, f)).Previews.Length);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B4_B3_Replace_acceptance_renewal_without_rewriting_history_or_importing_another_quote()
    {
        using var http = new HttpClient();
        await using var other = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(other.Tenant, DirectLegal, new Uri(OwnedHttpPort.Url()).Port);
        var foreign = new QuoteIntake(bridge, http);
        var otherQuote = await DirectSeal(other, intake: foreign);
        var otherProof = await MappingService(other, other.Db, otherQuote.Quote.Protection, foreign.Mapping)
            .RenewMappingAsync(RenewalFor(otherQuote, foreign));

        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        await using var local = await MappingOwnerFixture.Start(h.Tenant, DirectLegal, new Uri(OwnedHttpPort.Url()).Port);
        var source = new QuoteIntake(local, http);
        var fixture = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var offer = await PublishOffer(h, fixture, new());
        var workspace = MappingService(h, h.Db, fixture.Quote.Protection, source.Mapping);
        var old = await workspace.RenewMappingAsync(RenewalFor(fixture, source));
        var c = AcceptanceApi(DirectOwner(h, fixture, source: source, evidence: offer.Source), Guid.NewGuid(), offer.Issued.IssuedTag);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(offer.Root, 1, (await AcceptancePlan(offer, c, old.ProofId)).Request, default));
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.prepare");
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.read");
        var f = await GrantPreview(h, new(offer, accepted));
        var owner = DirectOwner(h, f.Offer.Fixture, source: source, evidence: offer.Source, salesCreation: new SimulatedSalesCreation());
        var input = await PreviewInput(owner, f);
        var prior = await owner.PreviewOrderSource(f.Root, 1, input, IntentHeaders(Guid.NewGuid()), default);
        var next = await workspace.RenewMappingAsync(RenewalFor(fixture, source));
        clock.FinalClock = old.ExpiresAt;
        var api = IntentApi(owner, Guid.NewGuid());
        Assert.Contains("QUOTE_MAPPING_EXPIRED", AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, input, default), 409));
        Assert.NotEqual(otherQuote.Quote.Root, f.Root);
        Assert.Contains("QUOTE_MAPPING_RENEWAL_INVALID", AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1,
            WithRenewal(input, otherProof.ProofId), default), 409));
        var selected = WithRenewal(input, next.ProofId);
        Assert.Contains("QUOTE_PREVIEW_RENEWAL_CHANGED", AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1,
            selected with { ExpectedPlanId = prior.Preview!.PlanId }, default), 412));
        var saved = AcceptanceData<QuoteIntentCommandV1>(api, await api.PreviewOrderSource(f.Root, 1, selected, default));
        Assert.Equal(Digest(saved), Digest(await owner.RecoverCommand(saved.CommandKey, default)));
        Assert.Equal(Digest(accepted), Digest(await owner.RecoverCommand(accepted.CommandKey, default)));
        Assert.Equal(2, await UseReceiptCount(h));
        await DropIntentAction(h, "customer.decide");
        var denied = IntentApi(owner, Guid.NewGuid());
        Assert.Equal(AcceptanceRefusal(denied, await denied.PreviewOrderSource(Guid.NewGuid(), 1, selected, default), 404),
            AcceptanceRefusal(denied, await denied.PreviewOrderSource(f.Root, 1, selected, default), 404));
    }
}
