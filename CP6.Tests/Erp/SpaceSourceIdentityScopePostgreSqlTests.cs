using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Space;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_approved_reuse_of_real_B_and_L_keeps_long_S_and_existing_controls()
    {
        await using var h = await Seed();
        await GrantMaster(h);
        await EngineeringAction(h, "space-site", "query");
        await EngineeringAction(h, "space-site", "edit");
        var warehouse = new Warehouse { WarehouseCd = "OLD", WarehouseName = "模拟原仓" };
        var site = new Space_Site { SiteCode = "ORIGIN", SiteName = "模拟旧站点", WarehouseCd = "OLD" };
        h.Db.Warehouses.Add(warehouse);
        h.Db.Space_Sites.Add(site);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var source = Assert.Single(await TargetSources(h, warehouse.Id, knownSite: site.Id));
        var code = new string('S', 31);
        await h.Db.Space_Locations.Where(x => x.Id == source).ExecuteUpdateAsync(s => s.SetProperty(x => x.LocationCode, code));
        var anchor = new Location { WarehouseCd = "OLD", LocationCd = "OWNER-L", IsBlocked = true,
            CapacityQty = 15m, ReservedCapacityQty = 12.315m, IsPickable = false };
        h.Db.Locations.Add(anchor);
        h.Db.WmsBins.Add(new WmsBin { Id = source, WarehouseCd = "OLD", LocationCode = "LEGACY-B", Version = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var service = Identities(h);
        var row = Assert.Single((await service.ListAsync(site.Id)).Items);
        Assert.Equal("MAPPING_UNPROVEN", row.MappingState);
        var target = Guid.NewGuid();
        var wms = SpaceTargets(h);
        var definition = await wms.PublishAsync(warehouse.Id, target, new(Guid.NewGuid(), null, [source],
            [new SpaceTargetMappingV1(source, source, "REUSE_EXISTING", anchor.Id, null)]));
        var approved = await wms.CheckAsync(warehouse.Id, target, new(Guid.NewGuid(), definition.Definition, "ADOPT", [source]));
        var member = Assert.Single(approved.Members);
        var saved = await service.RecordAsync(new(Guid.NewGuid(), h.Tenant, site.Id, source, row.FloorId,
            row.NativeEtag, row.ItemDigest, "SIMULATED/SPACE/owner/7", "22", "7", "6", new string('a', 64), member.MappingDecision));
        Assert.Equal(saved, await service.RevisionAsync(site.Id, source, "7"));
        Assert.Equal(code, saved.LocationCode);
        Assert.Equal(member.BinId, saved.Mapping!.BinId);
        Assert.Equal(anchor.Id, saved.Mapping.OperationalLocationId);
        Assert.Equal("REUSE_EXISTING", saved.Mapping.Mode);
        var actual = await h.Db.Locations.AsNoTracking().SingleAsync(l => l.Id == anchor.Id);
        Assert.Equal("OWNER-L", actual.LocationCd);
        Assert.True(actual.IsBlocked);
        Assert.False(actual.IsPickable);
        Assert.Equal(12.315m, actual.ReservedCapacityQty);
        Assert.Equal("LEGACY-B", (await h.Db.WmsBins.AsNoTracking().SingleAsync(b => b.Id == source)).LocationCode);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_missing_mapping_never_queries_wms_and_unplaced_has_no_inferred_site()
    {
        var probe = new CommandHook();
        await using var h = await Seed(probe);
        var (site, _, source, input) = await SourceOriginal(h);
        h.Db.Space_Locations.Add(new() { FloorId = null, LocationCode = "UNPLACED" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var service = Identities(h);
        await service.RecordAsync(input);
        var queries = 0;
        probe.Before = cmd =>
        {
            queries++;
            Assert.DoesNotMatch("(?i)FROM\\s+(?:public\\.)?(?:\"T_(Warehouse|WmsBin|Location|Stock)\"|cp6_wms_space_target_v1)", cmd.CommandText);
            return Task.CompletedTask;
        };
        var page = await service.ListAsync(site);
        var row = Assert.Single(page.Items);
        Assert.Equal(source, row.SourceLocationId);
        Assert.Null(row.Mapping);
        Assert.Equal("UNPROVEN", row.LegalEntityState);
        Assert.False(row.PublicationEligible);
        Assert.True(queries > 0);
        probe.Before = null;
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_native_tag_replay_on_another_source_and_late_revocation_leave_no_journal()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var (site, _, source, input) = await SourceOriginal(h);
        var service = Identities(h);
        var other = Guid.NewGuid();
        h.Db.Space_Locations.Add(new() { Id = other, FloorId = input.FloorId, LocationCode = "OTHER", Version = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var wrong = input with { SourceLocationId = other };
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.RecordAsync(wrong))).Status);
        var menu = await h.Db.Sys_Menus.Where(x => x.MenuKey == "space-site").Select(x => x.MenuId).SingleAsync();
        var revoked = false;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_space_source_v1.observations")) return;
            await using var revoke = new NpgsqlCommand("""
                DELETE FROM public."Sys_RoleAction" a
                WHERE a."MenuId"=@menu
                  AND a."TenantId"=@tenant AND a."RoleId"=72 AND a."ActionCode"='edit'
                """, (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
            revoke.Parameters.AddWithValue("tenant", h.Tenant);
            revoke.Parameters.AddWithValue("menu", menu);
            revoked = await revoke.ExecuteNonQueryAsync() == 1;
        };
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.RecordAsync(input));
        Assert.True(revoked);
        Assert.Equal(404, hidden.Status);
        hook.Before = null;
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.OriginalAsync(site, source, input.OperationId))).Status);
        Assert.Equal("7", (await service.RecordAsync(input)).SourceLocationRevision);
    }
}
