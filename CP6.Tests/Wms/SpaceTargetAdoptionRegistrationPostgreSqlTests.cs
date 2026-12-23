using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static Task<SpaceAdoptionRegistrationV1> ResolveAdoption(SpaceTargetAdoptionService service,
        Guid warehouse, SpaceAdoptionCommandV1 c) =>
        service.ResolveAsync(warehouse, c, new(c.CanonicalId, c.OperationId, c.Etag));

    private static async Task AssertUnregisteredOverlap(SpaceTargetAdoptionService service, Guid w, SpaceAdoptionCommandV1 c)
    {
        var before = await service.PrecheckAsync(w, c.CanonicalId);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(w, c));
        Assert.Equal((409, "SPACE_ADOPTION_OVERLAP"), (error.Status, error.Message));
        // 只返回本次命令和原因，不能带出占用者的编号、计划或回执。
        Assert.Equal(new SpaceAdoptionRegistrationV1(w, c, "REJECTED_BEFORE_REGISTRATION", Reason: error.Message),
            await ResolveAdoption(service, w, c));
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.OperationAsync(w, c.OperationId))).Status);
        Assert.Equal(Encode(before), Encode(await service.PrecheckAsync(w, c.CanonicalId)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_R2_overlap_allows_first_to_resume_then_checks_predecessor()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var w = p.Cut.WarehouseId;
        var source = new SimulatedSpacePublisher { Lost = true };
        var service = Adoptions(h, source);
        var pub = Publication(p);
        var first = await service.ReceiveAsync(w, Delivery(source, pub, p.Cut.OperationId));
        var second = await service.ReceiveAsync(w, Delivery(source,
            pub with { PublicationRef = "SECOND", PublicationVersion = "V4" }, p.Cut.OperationId));
        Assert.Equal("PREPARING", (await service.CommandAsync(w, AdoptionCommand(first))).State);
        var refused = AdoptionCommand(second);
        await AssertUnregisteredOverlap(service, w, refused);
        Assert.Single(source.Calls);
        source.Lost = false;
        var resume = AdoptionCommand(await service.PrecheckAsync(w, first.Plan.CanonicalId));
        Assert.Equal("APPLIED", (await service.CommandAsync(w, resume)).State);
        Assert.Equal(new SpaceAdoptionRegistrationV1(w, refused, "REJECTED_BEFORE_REGISTRATION", Reason: "STALE_PREDECESSOR"),
            await ResolveAdoption(service, w, refused));
        Assert.Equal(2, await h.Db.WmsBins.CountAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_R2_withdrawal_or_revoked_action_still_allows_authorized_abandon()
    {
        foreach (var revokedAction in new[] { false, true })
        {
            await using var h = await Seed();
            var p = await DirectoryPair(h);
            await AdoptionPermissions(h);
            var w = p.Cut.WarehouseId;
            var source = new SimulatedSpacePublisher();
            var service = Adoptions(h, source);
            var c = AdoptionCommand(await service.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId)));
            if (revokedAction) await RevokeTransferAction(h, "wms-warehouse", "space-adopt");
            else source.Revoked = true;
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(w, c));
            Assert.Equal(revokedAction ? 404 : 503, error.Status);
            Assert.Equal(new SpaceAdoptionRegistrationV1(w, c, "NOT_REGISTERED",
                Reason: revokedAction ? "SPACE_ADOPTION_ACTION_DENIED" : null), await ResolveAdoption(service, w, c));
            var close = AdoptionCommand(await service.PrecheckAsync(w, c.CanonicalId), abandon: true);
            Assert.Equal("SEALED_NO_EFFECT", (await service.CommandAsync(w, close)).State);
            Assert.Empty(source.Calls);
            await NoDirectoryEffects(h);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_R2_late_original_and_new_number_converge_across_connections_in_either_order()
    {
        foreach (var lateFirst in new[] { true, false })
        {
            await using var h = await Seed();
            var p = await DirectoryPair(h);
            await AdoptionPermissions(h);
            await using var tab = h with { Db = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
                new TenantContext { CurrentTenantId = h.Tenant }, null) };
            var w = p.Cut.WarehouseId;
            var source = new SimulatedSpacePublisher();
            var original = Adoptions(h, source);
            var current = Adoptions(tab, source);
            var view = await original.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId));
            var old = AdoptionCommand(view);
            Assert.Equal("NOT_REGISTERED", (await ResolveAdoption(current, w, old)).Registration);
            var fresh = AdoptionCommand(await current.PrecheckAsync(w, old.CanonicalId));
            Assert.NotEqual(old.OperationId, fresh.OperationId);
            // 第一条命令已登记但保护未回，第二条命令从另一连接到达。
            source.BeforeReply = async () =>
            {
                source.BeforeReply = null;
                var other = lateFirst ? await current.CommandAsync(w, fresh) : await original.CommandAsync(w, old);
                Assert.Equal("PREPARING", other.State);
                Assert.Null(other.Receipt);
            };
            var winner = lateFirst ? await original.CommandAsync(w, old) : await current.CommandAsync(w, fresh);
            Assert.Equal("APPLIED", winner.State);
            Assert.Single(source.Calls);
            Assert.Equal(2, winner.Receipt!.WriteSet.Length);
            foreach (var id in new[] { old.OperationId, fresh.OperationId })
                Assert.Equal(Encode(winner.Receipt), Encode((await current.OperationAsync(w, id)).Receipt));
            var reread = await current.PrecheckAsync(w, old.CanonicalId);
            Assert.Equal("APPLIED", reread.State);
            Assert.Equal(Encode(winner.Receipt), Encode(reread.Receipt));
            Assert.Equal(2, await tab.Db.WmsBins.CountAsync());
            Assert.Equal(1, await tab.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_adoption_v1.decisions WHERE tenant_id={h.Tenant}
                """).SingleAsync());
        }
    }
}
