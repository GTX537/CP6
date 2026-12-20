using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<ResidualHandoffV1> MaterialPair(MaterialCase x, MaterialContextV1 context, string scenario)
    {
        async Task<ResidualHandoffV1> Capture(string mode)
        {
            var intent = context.Request(mode, scenario + "-" + mode);
            var handoff = await x.Owner.ReadAsync(x.Id, intent, default);
            var original = await x.Owner.OriginalAsync(x.Id, intent.RequestKey, default);
            Assert.Equal(MaterialValuesV1.Bytes(handoff), MaterialValuesV1.Bytes(original));
            if (Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT") is { } root)
                await File.WriteAllBytesAsync(Path.Combine(root, $"wp0805-{intent.RequestKey}.json"),
                    MaterialValuesV1.Bytes(new { context, intent, handoff, original, receipt = x.Receipt }));
            Assert.Equal(context.Knowledge, handoff.Knowledge);
            Assert.Equal(context.AsKnownCut, handoff.OwnerVector);
            Assert.Equal(context.ObservationRef.Ref, handoff.NativeRemainingBasisRef.Ref);
            Assert.Equal(MaterialValuesV1.Digest(context.AsKnownCut), context.ObservationRef.Ref.Id);
            Assert.True(MaterialValuesV1.Equal(context.MissingScopes, handoff.Coverage.MissingScopes));
            Assert.Equal(context.Knowledge == "KNOWN", context.MissingItems.Length == 0);
            Assert.Equal(context.Protections, handoff.ProtectionBindings);
            Assert.Contains(handoff.ProtectionBindings, p => p.Ref.Id == x.Claim.ToString("D"));
            Assert.Equal(handoff.OffsetCoverageMembers.Select(m => m.MemberId), handoff.ExcludeFromFurtherNettingSet);
            if (context.Knowledge != "KNOWN")
            {
                Assert.Equal(context.Knowledge, handoff.Coverage.State);
                Assert.Null(handoff.InputQuantity);
                Assert.False(handoff.CanCloseMaterialResponsibility);
                Assert.False(handoff.EligibleForFormalSeal);
                Assert.Equal(["DIAGNOSTIC"], handoff.AllowedUses);
                Assert.True(SameScope(context.Binding.ExecutionScope, Assert.Single(handoff.Coverage.MissingScopes)));
            }
            return handoff;
        }
        var net = await Capture("NET_RESIDUAL");
        var gross = await Capture("GROSS_WITH_EXPLICIT_OFFSETS");
        Assert.Equal(net.NativeRemainingBasisRef, gross.NativeRemainingBasisRef);
        Assert.Equal(net.Offsets.Select(o => o.OffsetId), net.AlreadyAppliedOffsetSet);
        Assert.Empty(gross.AlreadyAppliedOffsetSet);
        Assert.True(MaterialValuesV1.Equal(net.Offsets, gross.Offsets));
        Assert.True(MaterialValuesV1.Equal(net.OffsetCoverageMembers, gross.OffsetCoverageMembers));
        Assert.True(MaterialValuesV1.Equal(net.UnresolvedActions, gross.UnresolvedActions));
        if (context.Knowledge == "KNOWN")
        {
            Assert.True(net.EligibleForFormalSeal && gross.EligibleForFormalSeal);
            Assert.Equal(MaterialValuesV1.Number(gross.InputQuantity!.Value)
                - gross.OffsetCoverageMembers.Sum(m => MaterialValuesV1.Number(m.Quantity.Value)),
                MaterialValuesV1.Number(net.InputQuantity!.Value));
        }
        return net;
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_cross_page_pending_keeps_originals_without_duplicating_or_choosing_conflicting_actions()
    {
        await using var h = await Seed();
        var x = await MaterialScenario(h);
        var binding = x.Head.Transition.Binding;
        var action = new MaterialPendingV1(Guid.NewGuid(), "RETURN", new("10", binding.UnitRef), binding.ExecutionScope, null);
        x.Source.Pending = [action];
        async Task Check(string scenario, MaterialPendingV1 other, bool same)
        {
            x.Source.SecondPagePending = [other];
            var context = await x.Owner.ContextAsync(x.Id, default);
            Assert.Equal("UNKNOWN", context.Knowledge);
            var read = await MaterialPair(x, context, scenario);
            var stored = await MaterialLedgerV1.Original(h.Db, "PLANNING", scenario + "-NET_RESIDUAL", default);
            var raw = Decode<MaterialSourceWindowV1>(stored!.Source);
            var native = Decode<RemainingBasisV1>(stored.Native);
            Assert.True(MaterialValuesV1.Equal(new[] { action, other },
                raw.Pages.OrderBy(p => p.Sequence).SelectMany(p => p.Pending).ToArray()));
            Assert.Equal(read.ProtectionBindings, native.ProtectionBindings);
            Assert.Equal(same ? 1 : 0, read.UnresolvedActions.Length);
            Assert.Equal(read.UnresolvedActions.Select(a => a.ActionId), native.UnresolvedActions.Select(a => a.ActionId));
            Assert.True(MaterialValuesV1.Equal(context.Pending, read.UnresolvedActions));
            Assert.Contains(context.MissingItems, item => item.Contains(action.ActionId.ToString("D")));
            if (same)
            {
                Assert.True(MaterialValuesV1.Equal(action, Assert.Single(read.UnresolvedActions)));
                var invalid = read with { UnresolvedActions = [action, action] };
                Assert.Equal(503, Assert.Throws<OrderPriceCorrectionException>(() =>
                    MaterialResidualV1.ValidateProjection(invalid, native)).Status);
            }
            Assert.Equal("OWNER_CUT_UNAVAILABLE", await Denied(() => x.Owner.RemainingAsync(x.Id,
                new(context.MaterialRevision, context.AsKnownCut), default), 503));
        }
        await Check("repeat", action, true);
        await Check("conflict", action with { NativeKind = "CONSUME" }, false);
        await Check("unconfirmed", action with { PotentialQuantity = null }, false);
        x.Source.SecondPagePending = [];
        var single = await x.Owner.ContextAsync(x.Id, default);
        Assert.Equal("PARTIAL", single.Knowledge);
        Assert.Equal(action.ActionId, Assert.Single((await x.Owner.RemainingAsync(x.Id,
            new(single.MaterialRevision, single.AsKnownCut), default)).UnresolvedActions).ActionId);
        var partial = await MaterialPair(x, single, "partial");
        Assert.Equal(action.ActionId, Assert.Single(partial.UnresolvedActions).ActionId);
        Assert.Equal("UNKNOWN", (await x.Owner.OriginalAsync(x.Id, "repeat-NET_RESIDUAL", default)).Knowledge);
    }

    [CurrentPermissionPostgresFact]
    public Task Wp0805_over_total_does_not_issue_negative_coverage() => CheckMaterialExcess("0");

    [CurrentPermissionPostgresFact]
    public Task Wp0805_over_share_cannot_borrow_from_retained_responsibility() => CheckMaterialExcess("30");

    private async Task CheckMaterialExcess(string retained)
    {
        await using var h = await Seed();
        var x = await MaterialScenario(h, "10", retained);
        var context = await x.Owner.ContextAsync(x.Id, default);
        Assert.Equal("UNKNOWN", context.Knowledge);
        Assert.Null(context.Net);
        var read = await MaterialPair(x, context, "excess-" + retained);
        Assert.Equal("10", read.ResponsibilitySlices.Single(s => s.ShareKey == "to-wo").GrossQuantity.Value);
        Assert.Empty(read.Offsets);
        Assert.Empty(read.OffsetCoverageMembers);
        var key = "excess-" + retained + "-NET_RESIDUAL";
        var stored = await MaterialLedgerV1.Original(h.Db, "PLANNING", key, default);
        Assert.Equal(x.Claim, Assert.Single(Decode<MaterialSourceWindowV1>(stored!.Source).Pages.SelectMany(p => p.Claims)).ClaimId);
        var native = Decode<RemainingBasisV1>(stored.Native);
        var claim = Assert.Single(native.ReservationProtectionRefs);
        Assert.Equal(x.Claim.ToString("D"), claim.Ref.Id);
        Assert.Contains(context.MissingItems, item => item.Contains("覆盖量超过毛责任"));
        var invalid = read with { OffsetCoverageMembers = [
            new("excess", "to-wo", new("20", context.Binding.UnitRef), context.Binding.ExecutionScope, claim)] };
        Assert.Equal(503, Assert.Throws<OrderPriceCorrectionException>(() =>
            MaterialResidualV1.ValidateProjection(invalid, native)).Status);
        Assert.Equal("OWNER_CUT_UNAVAILABLE", await Denied(() => x.Owner.RemainingAsync(x.Id,
            new(context.MaterialRevision, context.AsKnownCut), default), 503));
        x.Restrictions.Sequence++;
        x.Restrictions.QualitySpans = [new(x.StockRoot, "10", "20")];
        Assert.Equal("OWNER_CUT_UNAVAILABLE", await Denied(() => x.Owner.ReadAsync(x.Id,
            context.Request("NET_RESIDUAL", "stale-excess"), default), 503));
        var current = await x.Owner.ContextAsync(x.Id, default);
        Assert.Equal(retained, current.Net!.Value);
        Assert.Equal("20", current.Reserved!.Value);
        Assert.True((await x.Owner.ReadAsync(x.Id, current.Request("NET_RESIDUAL", "restored"), default)).EligibleForFormalSeal);
        Assert.Equal(read.CaptureRef, (await x.Owner.OriginalAsync(x.Id, key, default)).CaptureRef);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_half_of_reserved_twenty_becomes_restricted_only_new_cut_admits_fifty()
    {
        await using var h = await Seed();
        var x = await MaterialScenario(h);
        x.Restrictions.QualitySpans = [new(x.StockRoot, "20", "45")];
        var before = await x.Owner.ContextAsync(x.Id, default);
        Assert.Equal("20", before.Reserved!.Value);
        var old = await MaterialPair(x, before, "before");
        Assert.Equal("40", old.InputQuantity!.Value);
        Assert.Equal("20", Assert.Single(old.OffsetCoverageMembers).Quantity.Value);
        x.Restrictions.Sequence++;
        x.Restrictions.QualitySpans = [new(x.StockRoot, "10", "20"), new(x.StockRoot, "20", "45")];
        Assert.Equal("OWNER_CUT_UNAVAILABLE", await Denied(() => x.Owner.ReadAsync(x.Id,
            before.Request("NET_RESIDUAL", "stale-hold"), default), 503));
        Assert.Equal("OWNER_CUT_UNAVAILABLE", await Denied(() => x.Owner.RemainingAsync(x.Id,
            new(before.MaterialRevision, before.AsKnownCut), default), 503));
        var after = Assert.Single(await x.Owner.ListAsync(x.Receipt.WorkOrderId, x.Receipt.SnapshotId, default));
        Assert.NotEqual(before.AsKnownCut, after.AsKnownCut);
        Assert.NotEqual(before.ObservationRef, after.ObservationRef);
        Assert.Equal("20", after.Reserved!.Value);
        var current = await MaterialPair(x, after, "after");
        Assert.Equal("50", current.InputQuantity!.Value);
        Assert.Equal("10", Assert.Single(current.OffsetCoverageMembers).Quantity.Value);
        Assert.Equal(old.ProtectionBindings, current.ProtectionBindings);
        Assert.Equal("40", (await x.Owner.OriginalAsync(x.Id, "before-NET_RESIDUAL", default)).InputQuantity!.Value);
        Assert.Equal(current.CaptureRef, (await x.Owner.OriginalAsync(x.Id, "after-NET_RESIDUAL", default)).CaptureRef);
    }
}
