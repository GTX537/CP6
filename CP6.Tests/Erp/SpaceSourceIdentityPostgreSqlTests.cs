using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static SpaceSourceIdentityService Identities(Harness h, CP6Context? other = null) =>
        new(other ?? h.Db, LocationDraftAuthority(h, other),
            new SpaceTargetDefinitionService(other ?? h.Db, LocationDraftAuthority(h, other), LocationDrafts(h, other)));

    private static async Task<(Guid Site, Guid Warehouse, Guid Source, SpaceNativeOriginalV1 Input)> SourceOriginal(
        Harness h, string revision = "7")
    {
        var setup = await LocationDraftSetup(h);
        await EngineeringAction(h, "space-site", "edit");
        var site = (await LocationDrafts(h).ContextAsync(setup.Warehouse)).SiteRef.Id;
        var source = Assert.Single(await TargetSources(h, setup.Warehouse));
        var row = Assert.Single((await Identities(h).ListAsync(site)).Items);
        // 模拟经核实的历史源原件。旧发布号为 3，与原生版本和源位置修订均不同。
        var input = new SpaceNativeOriginalV1(Guid.NewGuid(), h.Tenant, site, source, row.FloorId, row.NativeEtag,
            row.ItemDigest, "SIMULATED/SPACE/legacy/7", "57", revision, (long.Parse(revision) - 1).ToString(),
            new string('a', 64), null);
        return (site, setup.Warehouse, source, input);
    }

    private static async Task<SpaceTargetPrecheckV1> SourceApproval(Harness h, Guid warehouse, Guid source)
    {
        var service = SpaceTargets(h);
        var target = Guid.NewGuid();
        var definition = await service.PublishAsync(warehouse, target,
            new(Guid.NewGuid(), null, [source], [Planned(source, "EXPLICIT-L")]));
        return await service.CheckAsync(warehouse, target, new(Guid.NewGuid(), definition.Definition, "ADOPT", [source]));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_r7_never_follows_r8_and_unchanged_clone_keeps_revision()
    {
        await using var h = await Seed();
        var (site, warehouse, source, input) = await SourceOriginal(h);
        var precheck = await SourceApproval(h, warehouse, source);
        var approved = Assert.Single(precheck.Members);
        var service = Identities(h);
        input = input with { Decision = approved.MappingDecision };
        var first = await service.RecordAsync(input);
        Assert.Equal("7", first.SourceLocationRevision);
        Assert.Equal("57", first.NativeVersion);
        Assert.Equal("3", first.PublishVersion);
        Assert.Equal(approved.MappingDecision, first.Mapping!.Decision);
        Assert.Equal(source, first.Mapping.BinId);
        Assert.Equal(approved.OperationalLocationId, first.Mapping.OperationalLocationId);
        Assert.False(first.PublicationEligible);
        var clone = await service.RecordAsync(input with { OperationId = Guid.NewGuid(), NativeLocator = "SIMULATED/clone" });
        Assert.Equal("7", clone.SourceLocationRevision);
        Assert.Equal(first.ItemDigest, clone.ItemDigest);
        Assert.Equal("RECORDED", (await service.RevisionAsync(site, source, "7")).MappingState);

        await h.Db.Space_Locations.Where(x => x.Id == source).ExecuteUpdateAsync(s =>
            s.SetProperty(x => x.LocationCode, new string('Y', 31)));
        var changed = Assert.Single((await service.ListAsync(site)).Items);
        Assert.Null(changed.SourceLocationRevision);
        Assert.Null(changed.Mapping);
        var next = input with
        {
            OperationId = Guid.NewGuid(), NativeLocator = "SIMULATED/SPACE/legacy/8",
            ItemDigest = changed.ItemDigest, NativeEtag = changed.NativeEtag, NativeVersion = "58",
            Revision = "8", PreviousRevision = "7", PreviousDigest = first.ItemDigest, Decision = null
        };
        var gap = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.RecordAsync(next with { Revision = "9", PreviousRevision = "8" }));
        Assert.Equal(409, gap.Status);
        Assert.Equal("8", (await service.RecordAsync(next)).SourceLocationRevision);
        var old = await service.RevisionAsync(site, source, "7");
        Assert.Equal("STALE", old.MappingState);
        Assert.Equal(first.LocationCode, old.LocationCode);
        Assert.Equal(first.Mapping, old.Mapping);
        var current = await service.RevisionAsync(site, source, "8");
        Assert.Equal(new string('Y', 31), current.LocationCode);
        Assert.Equal("MAPPING_UNPROVEN", current.MappingState);
        await h.Db.Space_Locations.Where(x => x.Id == source).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, 2));
        var ninth = Assert.Single((await service.ListAsync(site)).Items);
        var restored = await service.RecordAsync(next with
        {
            OperationId = Guid.NewGuid(), NativeLocator = "SIMULATED/SPACE/legacy/9",
            ItemDigest = ninth.ItemDigest, NativeEtag = ninth.NativeEtag, NativeVersion = "59",
            Revision = "9", PreviousRevision = "8", PreviousDigest = current.ItemDigest
        });
        Assert.Equal("9", restored.SourceLocationRevision);
        Assert.Equal(current.ItemDigest, restored.PreviousDigest);
        Assert.Equal(first.Mapping, (await service.RevisionAsync(site, source, "7")).Mapping);
        Assert.False(await h.Db.WmsBins.AnyAsync());
        Assert.False(await h.Db.Locations.IgnoreQueryFilters().AnyAsync(l => l.TenantId == h.Tenant));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_invalid_native_lineage_never_becomes_a_revision_and_max_does_not_wrap()
    {
        await using var h = await Seed();
        var (site, _, source, input) = await SourceOriginal(h, "9223372036854775807");
        var service = Identities(h);
        foreach (var raw in new string?[] { null, "", "0", "-1", " 7", "+7", "07", "1e1", "7.0", "9223372036854775808" })
        {
            var invalid = await service.RecordAsync(input with
            {
                OperationId = Guid.NewGuid(), NativeVersion = raw, Revision = null,
                PreviousRevision = null, PreviousDigest = null
            });
            Assert.Equal(raw, invalid.InvalidNative);
            Assert.Null(invalid.SourceLocationRevision);
            Assert.Equal("3", invalid.PublishVersion);
            Assert.Null(invalid.Mapping);
        }
        var max = await service.RecordAsync(input);
        Assert.Equal("9223372036854775807", (await service.RevisionAsync(site, source, input.Revision!)).SourceLocationRevision);
        await h.Db.Space_Locations.Where(l => l.Id == source).ExecuteUpdateAsync(s => s.SetProperty(l => l.Status, 2));
        var row = Assert.Single((await service.ListAsync(site)).Items);
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.RecordAsync(input with
        {
            OperationId = Guid.NewGuid(), NativeEtag = row.NativeEtag, ItemDigest = row.ItemDigest,
            PreviousRevision = input.Revision, PreviousDigest = max.ItemDigest, Revision = "1"
        }));
        Assert.Equal("SPACE_SOURCE_REVISION_EXHAUSTED", rejected.Message);
        Assert.Equal(max.ItemDigest, (await service.RevisionAsync(site, source, input.Revision!)).ItemDigest);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_rejects_foreign_decision_and_stale_approval_and_preserves_original_identity()
    {
        await using var h = await Seed();
        var (site, warehouse, source, input) = await SourceOriginal(h);
        var service = Identities(h);
        var foreign = Guid.NewGuid();
        h.Db.Space_Locations.Add(new() { Id = foreign, FloorId = input.FloorId, LocationCode = "OTHER" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var decision = Assert.Single((await SourceApproval(h, warehouse, foreign)).Members).MappingDecision;
        var mismatch = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.RecordAsync(input with { Decision = decision }));
        Assert.Equal(404, mismatch.Status);
        var approved = await SourceApproval(h, warehouse, source);
        var member = Assert.Single(approved.Members);
        var command = input with { Decision = member.MappingDecision };
        await service.RecordAsync(command);
        await SpaceTargets(h).PublishAsync(warehouse, approved.TargetId,
            new(Guid.NewGuid(), approved.Definition, [source], [Planned(source, "SECOND")]));
        Assert.Equal("STALE", (await service.RevisionAsync(site, source, "7")).MappingState);
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.RecordAsync(command with { OperationId = Guid.NewGuid() }));
        Assert.Equal(409, stale.Status);
        Assert.Equal(member.MappingDecision, (await service.RecordAsync(command)).Mapping!.Decision);
        var otherTenant = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.RecordAsync(command with { TenantId = Guid.NewGuid() }));
        Assert.Equal(404, otherTenant.Status);
    }
}
