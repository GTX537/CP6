using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static OperationsOwnerV1 ResourceTestAuthority(Harness h)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var resource in new[] { OperationsOwnerV1.Machine, OperationsOwnerV1.WorkCenter, OperationsOwnerV1.PhysicalSite,
            OperationsOwnerV1.Mes, OperationsOwnerV1.Planning, OperationsOwnerV1.EngineeringRouting, OperationsOwnerV1.UomProfile })
        {
            catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(resource, []);
        }
        catalog.Seal();
        return new(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
    }

    private static async Task<EngineeringSourceRefV1> ResourceTestSite(Harness h, OperationsOwnerV1 authority)
    {
        await EngineeringAction(h, "space-site", "query");
        var siteId = await PhysicalSite(h, "RES-MOCK");
        return await authority.ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", false,
            async (access, ct) => (await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(h.Db, access, siteId, ct)).Reference);
    }

    private static async Task<ResourceAdmissionScopeV1> ResourceTestScope(Harness h, OperationsOwnerV1 authority,
        ResourceWriteGateV1 gate, EngineeringSourceRefV1 site, DateTimeOffset from)
    {
        await EngineeringAction(h, "mes-planning-board", "arrange");
        await EngineeringAction(h, "mes-work-order", "start");
        var scope = new ResourceAdmissionScopeV1(Guid.NewGuid(), "1", site.Id, from, null,
        [
            new("Main.Mes.Execution.ResourceClaim.v1", "1", "SIMULATED-EMPTY-EXEC-1", true),
            new("Main.Mes.Scheduling.ResourceClaim.v1", "1", "SIMULATED-EMPTY-SCHED-1", true)
        ], "SIMULATED-明确完整参与路径的本机证据");
        await authority.ExecuteAsync(OperationsOwnerV1.Planning, "arrange", true, async (schedule, token) =>
        {
            var execution = await schedule.ActionAsync(OperationsOwnerV1.Mes, "start", token);
            await gate.RegisterScopeWithinOwnersAsync(schedule, execution, site, scope, token);
            return true;
        });
        return scope;
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_effect_versions_keep_old_plan_and_check_complete_preflight()
    {
        await using var h = await Seed();
        await GrantCost(h);
        await SeedCost(h);
        foreach (var action in new[] { "effect-manage", "effect-activate", "effect-deactivate" })
            await EngineeringAction(h, "mes-work-center", action);
        var authority = ResourceTestAuthority(h);
        var site = await ResourceTestSite(h, authority);
        var clock = new ResourceGateClock(new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        var gate = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), clock);
        var scope = await ResourceTestScope(h, authority, gate, site, clock.Current.AddDays(-1));
        var id = await h.Db.WorkCenters.Select(row => row.Id).SingleAsync();
        const string kind = "WORK_CENTER";
        var original = await gate.ReadAsync(kind, id);
        var draft = await gate.RegisterDraftAsync(kind, id, Guid.NewGuid(), new(site, "模拟资源建档"), original.WriteToken);
        Assert.Equal("DRAFT", Assert.Single(draft.Plan.Segments).Lifecycle);
        var legacy = new ResourceSourceOwnerV1(h.Db, authority);
        var registered = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            legacy.SaveAsync(kind, new(Guid.NewGuid(), original.Resource, [new("name", "模拟旧入口绕行")])));
        Assert.Equal(428, registered.Status);

        var d = await gate.ReadAsync(kind, id);
        var activate = new ResourceLifecycleCandidateV1("ACTIVATE", null, scope.Id, "模拟初次启用");
        var preflight = await gate.PrepareLifecycleAsync(kind, id, activate, d.WriteToken);
        var changed = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            gate.ChangeLifecycleAsync(kind, id, Guid.NewGuid(), new(activate with { Reason = "模拟改过理由" }, preflight.Id), d.WriteToken));
        Assert.Equal("PREFLIGHT_CANDIDATE_CHANGED", changed.Message);
        Assert.Equal("1", (await gate.ReadAsync(kind, id)).EffectPlan!.Version);

        var active = await gate.ChangeLifecycleAsync(kind, id, Guid.NewGuid(), new(activate, preflight.Id), d.WriteToken);
        Assert.Equal("ACTIVE", Assert.Single(active.Plan.Segments).Lifecycle);
        var activeCondition = await gate.ReadAsync(kind, id);
        var end = clock.Current.AddHours(1);
        var deactivate = new ResourceLifecycleCandidateV1("DEACTIVATE", end.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",
            System.Globalization.CultureInfo.InvariantCulture), scope.Id, "模拟计划停用");
        var exitPreflight = await gate.PrepareLifecycleAsync(kind, id, deactivate, activeCondition.WriteToken);
        var future = await gate.ChangeLifecycleAsync(kind, id, Guid.NewGuid(), new(deactivate, exitPreflight.Id), activeCondition.WriteToken);
        Assert.Equal(new[] { "ACTIVE", "INACTIVE" }, future.Plan.Segments.Select(segment => segment.Lifecycle));
        var beforeBoundary = await gate.ReadAsync(kind, id);
        clock.Current = end;
        var afterBoundary = await gate.ReadAsync(kind, id);
        Assert.NotEqual(beforeBoundary.WriteToken, afterBoundary.WriteToken);
        Assert.Equal(beforeBoundary.EffectPlan!.Version, afterBoundary.EffectPlan!.Version);
        Assert.Equal("INACTIVE", afterBoundary.Lifecycle);
        Assert.Equal(draft.Plan.Segments, (await gate.ReadEffectAsync(kind, id, "1")).Segments);
        Assert.Equal(active.Plan.Segments, (await gate.ReadEffectAsync(kind, id, "2")).Segments);
        var recoveredActive = await gate.EffectOperationAsync(kind, id, active.CommandId, false);
        Assert.Equal(active.Plan.Segments, recoveredActive.Result!.Plan.Segments);
        var confirmActive = await gate.EffectOperationAsync(kind, id, active.CommandId, true);
        Assert.Equal("COMMITTED", confirmActive.State);
        var closedCommand = Guid.NewGuid();
        Assert.Equal("CLOSED", (await gate.EffectOperationAsync(kind, id, closedCommand, true)).State);
        var sealedEffect = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            gate.ChangeLifecycleAsync(kind, id, closedCommand, new(activate, preflight.Id), original.WriteToken));
        Assert.Equal("ORIGINAL_OPERATION_CLOSED", sealedEffect.Message);
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gate.ReadEffectAsync(kind, id, "99"));
        var scopeGap = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => AdvanceScope("3"));
        Assert.Equal("RESOURCE_SCOPE_VERSION_CHANGED", scopeGap.Message);
        await AdvanceScope("2");
        await AdvanceScope("3");
        Assert.Equal(draft.Plan.Segments, (await gate.ReadEffectAsync(kind, id, "1")).Segments);

        var workCenterMenu = await h.Db.Sys_Menus.Where(menu => menu.MenuKey == "mes-work-center").Select(menu => menu.MenuId).SingleAsync();
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == workCenterMenu && row.ActionCode == "query").ExecuteDeleteAsync();
        var undisclosed = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gate.ReadEffectAsync(kind, id, "1"));
        Assert.Equal((absent.Status, absent.Message), (undisclosed.Status, undisclosed.Message));

        Task<bool> AdvanceScope(string revision) => authority.ExecuteAsync(OperationsOwnerV1.Planning, "arrange", true, async (schedule, ct) =>
        {
            var execution = await schedule.ActionAsync(OperationsOwnerV1.Mes, "start", ct);
            await gate.RegisterScopeWithinOwnersAsync(schedule, execution, site, scope with { Version = revision }, ct);
            return true;
        });
    }
}
