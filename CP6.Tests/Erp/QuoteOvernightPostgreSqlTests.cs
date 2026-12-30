using CP6.Core.Services.Erp;
using CP6.Tests.Platform;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public Task WP0411R1C_Manual_approval_next_day_seals_saved_sources() => OvernightApproval(false);

    [CurrentPermissionPostgresFact]
    public Task WP0411R1C_Intake_approval_next_day_seals_with_fresh_mapping() => OvernightApproval(true);

    private async Task OvernightApproval(bool fromIntake)
    {
        var clock = new QuoteWriteProbe { BeforeFirstUse = true };
        await using var h = await Seed(clock);
        await using var bridge = fromIntake ? await MappingOwnerFixture.Start(h.Tenant, DirectLegal) : null;
        using var http = new HttpClient();
        var intake = bridge == null ? null : new QuoteIntake(bridge, http) { Until = DateTimeOffset.UtcNow.AddDays(2) };
        void Tomorrow(DemoQuote q)
        {
            // 送审后推进应用钟和报价库时，隔离账户来源在次日重新签认。
            // 库时按微秒传输。冻结前先对齐精度，避免截断后早于工程观察几个 Tick。
            q.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(q.Clock.Now.AddDays(1).ToUnixTimeMilliseconds());
            clock.FinalClock = q.Clock.Now;
            if (bridge != null) bridge.AccountReadAt = q.Clock.Now.AddSeconds(-1);
        }
        async Task<QuoteReceiptV1> Seal(DemoQuote q, QuoteReceiptV1 approved)
        {
            Assert.True(approved.State.SelectionExpiresAt < q.Clock.Now.AddHours(-23));
            if (intake == null) return await SealOffer(q, approved);
            var command = SealRequest(approved);
            var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Owner.WriteOfferAsync(Guid.NewGuid(), approved.ETag, command));
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", missing.Message);
            var ws = MappingService(h, h.Db, q.Protection, intake.Mapping, q.Clock);
            var api = RenewalController(ws);
            var renewal = new BpMappingRenewalCommandV1(Guid.NewGuid(), DirectLegal, intake.Account,
                q.Body.Customer!.Id, 1, intake.Semantic);
            api.Request.Headers["Idempotency-Key"] = renewal.CommandId.ToString("D");
            var proofId = RenewalResponse(api, await api.MappingRenewal(RenewalBody(renewal), default)).GetProperty("proofId").GetGuid();
            var sealedResult = await q.Owner.WriteOfferAsync(Guid.NewGuid(), approved.ETag, WithProof(command, proofId));
            Assert.Equal("DRAFT", sealedResult.Control!.Status);
            var result = await q.Owner.ReadAsync(q.Root);
            Assert.Equal(proofId, result.State.Version!.Content.MappingRenewalId);
            return result;
        }
        var f = await DirectSeal(h, intake: intake, saveOffer: SaveOffer, sealOffer: Seal, afterSubmit: Tomorrow);
        Assert.Equal("SEALED", f.Seal.State.Phase);
        Assert.True(clock.ClockReads > 0);
        Assert.Equal(clock.FinalClock, f.Seal.State.Version!.Content.Engineering.ObservedAt);
        Assert.True(f.Seal.State.SelectionExpiresAt < f.Seal.State.Version!.Content.SealedAt.AddHours(-23));
        if (intake != null)
        {
            // 仍在次日，原观察已失效。新稿必须明确选用刚办理的证明才能重新选源和保存。
            var q = f.Quote;
            var edit = AcceptanceApi(q.Owner, Guid.NewGuid(), f.Seal.ETag);
            AcceptanceData<QuoteActionReceiptV1>(edit, await edit.Negotiate(q.Root, 1, new("次日再谈"), default));
            var draft = await q.Owner.ReadAsync(q.Root);
            var lookup = new QuoteOfferLookupV1("INTAKE", q.Body, intake.Handoff);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.LookupOfferAsync(q.Root, draft.ETag, lookup));
            var proofId = f.Seal.State.Version.Content.MappingRenewalId!.Value;
            var selected = await q.Owner.LookupOfferAsync(q.Root, draft.ETag, WithProof(lookup, proofId));
            var save = new QuoteOfferRequestV1("SAVE", q.Root, "次日选源", q.Body, selected.Context);
            var result = await q.Owner.WriteOfferAsync(Guid.NewGuid(), draft.ETag, WithProof(save, proofId));
            Assert.Equal("COMMITTED", result.Outcome);
            Assert.Equal(proofId, result.Request.MappingRenewalId);
        }
    }
}
