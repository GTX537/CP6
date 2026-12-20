using System.Data;
using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0805_real_wo_and_stock_keep_twenty_excluded_and_protected_in_both_modes()
    {
        await using var h = await Seed();
        var x = await MaterialScenario(h);
        var item = await x.Owner.ContextAsync(x.Id, default);
        Assert.NotEqual(x.Id, item.Binding.MaterialLineId);
        Assert.NotEqual(x.Id, x.Position);
        Assert.NotEqual(item.Binding.MaterialLineId, x.Position);
        Assert.Equal(x.Operation, item.Binding.OperationId);
        Assert.Equal("60", item.Planned.Value);
        Assert.Equal(x.Id,Assert.Single(await x.Owner.ListAsync(x.Receipt.WorkOrderId, x.Receipt.SnapshotId, default))
            .Binding.MaterialObligationId);
        Assert.Equal("CONSUME", x.Restrictions.LastRequest!.Action);
        Assert.Equal(item.Demand, x.Restrictions.LastRequest.DemandRef);
        Assert.Equal(item.Technical, x.Restrictions.LastRequest.TechnicalRequirementRef);
        var ask = item.Request("NET_RESIDUAL", "capture-1");
        var net = await x.Owner.ReadAsync(x.Id, ask, default);
        Assert.True(net.EligibleForFormalSeal);
        Assert.Equal("40", net.InputQuantity!.Value);
        Assert.False(net.CanCloseMaterialResponsibility);
        Assert.Equal("20", Assert.Single(net.OffsetCoverageMembers).Quantity.Value);
        Assert.Equal(net.Offsets.Select(o => o.OffsetId), net.AlreadyAppliedOffsetSet);
        Assert.Equal(net.OffsetCoverageMembers.Select(o => o.MemberId), net.ExcludeFromFurtherNettingSet);
        Assert.Contains(net.ProtectionBindings, p => p.Ref.Id == x.Claim.ToString("D"));
        Assert.Equal(net.CaptureRef, (await x.Owner.ReadAsync(x.Id, ask, default)).CaptureRef);
        var gross = await x.Owner.ReadAsync(x.Id, item.Request("GROSS_WITH_EXPLICIT_OFFSETS", "capture-2"), default);
        Assert.Equal("60", gross.InputQuantity!.Value);
        Assert.Empty(gross.AlreadyAppliedOffsetSet);
        Assert.Equal(net.ExcludeFromFurtherNettingSet, gross.ExcludeFromFurtherNettingSet);
        Assert.Equal(net.ProtectionBindings, gross.ProtectionBindings);
        Assert.Equal(net.NativeRemainingBasisRef, gross.NativeRemainingBasisRef);
        Assert.Equal("REQUEST_KEY_CONFLICT", await Denied(() => x.Owner.ReadAsync(x.Id,
            ask with { BasisKind = "GROSS_WITH_EXPLICIT_OFFSETS" }, default), 409));
        x.Restrictions.Sequence++;
        Assert.Equal("OWNER_CUT_UNAVAILABLE", await Denied(() => x.Owner.ReadAsync(x.Id,
            ask with { RequestKey = "stale-cut" }, default), 503));
        Assert.Equal(net.CaptureRef, (await x.Owner.OriginalAsync(x.Id, ask.RequestKey, default)).CaptureRef);
        x.Restrictions.Disclose = false;
        Assert.Equal("NOT_FOUND", await Denied(() => x.Owner.OriginalAsync(x.Id, ask.RequestKey, default), 404));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_transfer_replaces_only_fifty_and_unresolved_never_releases_protection()
    {
        await using var h = await Seed();
        var x = await MaterialScenario(h, "50", "30");
        var context = await x.Owner.ContextAsync(x.Id, default);
        var read = await x.Owner.ReadAsync(x.Id, context.Request("GROSS_WITH_EXPLICIT_OFFSETS", "split"), default);
        Assert.Equal("80", read.InputQuantity!.Value);
        Assert.Equal(["50","30"], read.ResponsibilitySlices.Select(s => s.GrossQuantity.Value).ToArray());
        Assert.Equal(2, read.ResponsibilitySlices.Select(s => s.CurrentRepresentativeRef).Distinct().Count());
        Assert.Equal("60", (await x.Owner.ReadAsync(x.Id, context.Request("NET_RESIDUAL", "split-net"), default)).InputQuantity!.Value);
        x.Source.Pending = [new(Guid.NewGuid(), "RETURN", null, context.Binding.ExecutionScope, null)];
        var pending = await x.Owner.ContextAsync(x.Id, default);
        var diagnostic = await x.Owner.ReadAsync(x.Id, pending.Request("NET_RESIDUAL", "pending"), default);
        Assert.False(diagnostic.EligibleForFormalSeal);
        Assert.Null(diagnostic.InputQuantity);
        Assert.NotEmpty(diagnostic.ProtectionBindings);
        Assert.False(diagnostic.CanCloseMaterialResponsibility);
        x.Source.Pending = [];
        x.Restrictions.Complete = false;
        var unknown = await x.Owner.ContextAsync(x.Id, default);
        Assert.False((await x.Owner.ReadAsync(x.Id, unknown.Request("NET_RESIDUAL", "missing"), default)).EligibleForFormalSeal);
    }
}
