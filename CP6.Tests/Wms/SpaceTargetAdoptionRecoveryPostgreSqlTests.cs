using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{

    [CurrentPermissionPostgresFact]
    public async Task WP1050_lost_prepare_wrong_receipt_original_key_recovery_and_seal_fence()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher { Lost = true };
        var w = p.Cut.WarehouseId;
        var service = Adoptions(h, source);
        var d = Delivery(source, Publication(p), p.Cut.OperationId);
        var received = await service.ReceiveAsync(w, d);
        var command = AdoptionCommand(received);
        var waiting = await service.CommandAsync(w, command);
        Assert.Equal("PREPARING", waiting.State);
        Assert.Equal("LOOKUP_PROTECTION", waiting.Next!.Kind);
        Assert.Single(source.Guards);
        await NoDirectoryEffects(h);
        Assert.Equal(2, (await SpaceBinIsolationV1.FindAsync(h.Db,
            p.Lines.Select(x => (x.Next.Id, p.WarehouseCode, x.Next.LocationCode)), default)).Count);
        source.Lost = false;
        source.Invalid = true;
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CommandAsync(w, AdoptionCommand(waiting)))).Status);
        Assert.Equal(source.Calls[0], source.Calls[1]);
        var latest = await service.OperationAsync(w, command.OperationId);
        var sealedView = await service.CommandAsync(w, AdoptionCommand(latest, abandon: true));
        Assert.Equal("SEALED_NO_EFFECT", sealedView.State);
        Assert.NotNull(sealedView.Closure);
        Assert.Null(sealedView.Receipt);
        source.Invalid = false;
        var released = await service.CommandAsync(w, AdoptionCommand(sealedView));
        Assert.Equal("RELEASED", released.PostCommit);
        Assert.Contains(Assert.Single(source.Guards).Key, source.Closed);
        var other = await service.ReceiveAsync(w, d with { OperationId = Guid.NewGuid(), Alias = "SIMULATED-NEW" });
        Assert.Equal(released.Closure, other.Closure);
        var late = await service.CommandAsync(w, command with { OperationId = Guid.NewGuid() });
        Assert.Equal(released.Closure, late.Closure);
        await NoDirectoryEffects(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_revoke_stale_definition_foreign_context_and_absent_source_are_fenced()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var w = p.Cut.WarehouseId;
        var service = Adoptions(h, source);
        var d = Delivery(source, Publication(p), p.Cut.OperationId);
        var view = await service.ReceiveAsync(w, d);
        var c = AdoptionCommand(view);
        await using var other = await Seed();
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Adoptions(other, source).ReceiveAsync(w, d));
        var mixed = new SpaceTargetAdoptionService(h.Db, LocationDraftAuthority(h), SpaceTargets(h), LocationDrafts(h), ScopeFence(other), source);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => mixed.CommandAsync(w, c));
        Assert.Equal("SPACE_ADOPTION_SOURCE_UNAVAILABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Adoptions(h).CommandAsync(w, c))).Message);
        source.Revoked = true;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(w, c));
        source.Revoked = false;
        await RevokeTransferAction(h, "wms-warehouse", "space-adopt");
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CommandAsync(w, c))).Status);
        await EngineeringAction(h, "wms-warehouse", "space-adopt");
        var current = await SpaceTargets(h).ReadAsync(w, p.Cut.TargetId);
        await SpaceTargets(h).PublishAsync(w, current.TargetId, new(Guid.NewGuid(), current.Definition,
            current.MemberIds, current.Mappings.Select(x => x with { OperationalLocationId = null }).ToArray()));
        Assert.Equal("STALE", (await service.PrecheckAsync(w, c.CanonicalId)).Check);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(w, c))).Status);
        Assert.Empty(source.Calls);
        await NoDirectoryEffects(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_mixed_reuse_preserves_native_controls_delta_keeps_omitted_anchor_and_prior_head_wins()
    {
        await using var h = await Seed();
        var setup = await LocationDraftSetup(h);
        var w = setup.Warehouse;
        var old = await LocationDrafts(h).CreateAsync(w, setup.Command);
        var ids = await TargetSources(h, w, 2);
        var p = await DirectoryPlan(h, w, ids, [new(ids[0], ids[0], "REUSE_EXISTING", old.LocationId, null),
            Planned(ids[1], "SIMULATED-NEW")]);
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        async Task<string> Snapshot() => await h.Db.Database.SqlQuery<string>($"""
            SELECT cp6_space_bin_v1.native_snapshot({h.Tenant},{old.LocationId})::text AS "Value"
            """).SingleAsync();
        var before = await Snapshot();
        var pub = Publication(p);
        var ready = await service.ReceiveAsync(w, Delivery(source, pub, p.Cut.OperationId));
        var competitor = await service.ReceiveAsync(w, Delivery(source, pub with { PublicationRef = "COMPETITOR",
            PublicationVersion = "VX" }, p.Cut.OperationId));
        var first = await service.CommandAsync(w, AdoptionCommand(ready));
        Assert.Equal("REUSED_EXISTING", first.Receipt!.WriteSet[0].Effect);
        Assert.Equal(before, await Snapshot());
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CommandAsync(w, AdoptionCommand(competitor)))).Status);
        var anchor = await h.Db.WmsBins.AsNoTracking().SingleAsync(x => x.Id == ids[0]);
        var prior = await SpaceTargets(h).ReadAsync(w, p.Cut.TargetId);
        await h.Db.Space_Locations.Where(x => x.Id == ids[1]).ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, 4));
        var after = await DirectoryPlan(h, w, ids, prior.Mappings.Select(x => x with
            { Mode = "REUSE_EXISTING", PlannedCreation = null }).ToArray(), prior);
        var next = Publication(after);
        var delta = next with { Kind = "DELTA", BaseReceipt = first.Receipt.Reference.Id,
            BaseLayout = pub.Layout, Layout = "LAYOUT-4", Items = next.Items.Where(x => x.SourceId == ids[1]).ToArray() };
        var full = delta with { Kind = "FULL_SNAPSHOT", PublicationRef = "MISSING" };
        var missing = await service.ReceiveAsync(w, Delivery(source, full, after.Cut.OperationId));
        Assert.Equal("MISSING_FROM_SNAPSHOT", missing.Check);
        Assert.Null(missing.Next);
        var change = await service.ReceiveAsync(w, Delivery(source, delta, after.Cut.OperationId));
        var applied = await service.CommandAsync(w, AdoptionCommand(change));
        Assert.Equal(new[] { "CHECK", "UPDATE" }, applied.Receipt!.WriteSet.Select(x => x.Action).Order());
        Assert.Equal(anchor.RowVersion, (await h.Db.WmsBins.AsNoTracking().SingleAsync(x => x.Id == ids[0])).RowVersion);
        Assert.Equal(before, await Snapshot());
    }
}
