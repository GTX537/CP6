using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_replay_requires_observation_for_exact_operation()
    {
        await using var h = await Seed();
        var (site, _, source, input) = await SourceOriginal(h);
        var service = Identities(h);
        var record = await service.RecordAsync(input with { OperationId = Guid.NewGuid() });
        // 模拟同租户、同站点、同源和同修订存在另一份日志，但本键没有对应的观察。
        await LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
        {
            await new MainOwnerOperationJournalV1(h.Db).Store("Main.Space.SourceIdentity.v1", "SPACE-SOURCE-IDENTITY/1",
                input.OperationId, access.ActorId, MainOwnerOperationJournalV1.Encode(input), record, [site, source], new { site, source }, ct);
            return 0;
        });
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.OriginalAsync(site, source, input.OperationId))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.RecordAsync(input))).Status);
        Assert.Equal(record, await service.RevisionAsync(site, source, "7"));
    }

    [CurrentPermissionPostgresFact]
    public Task SpaceSourceIdentity_replay_inside_savepoint() => CheckSourceReplay(release: false);

    [CurrentPermissionPostgresFact]
    public Task SpaceSourceIdentity_replay_after_savepoint_release() => CheckSourceReplay(release: true);

    private async Task CheckSourceReplay(bool release)
    {
        await using var h = await Seed();
        var (site, _, source, input) = await SourceOriginal(h);
        var changed = input with { NativeLocator = "SIMULATED/changed" };
        var service = Identities(h);
        var rollback = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            LocationDraftAuthority(h).ExecuteAsync<int>(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("journal_child", ct);
                await service.RecordOwnedAsync(access, input, ct);
                if (release) await tx.ReleaseSavepointAsync("journal_child", ct);
                Assert.Null(await service.ReadCommittedAsync(access, site, source, 7, ct));
                await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
                Assert.False(await observer.Database.SqlQuery<bool>($"""
                    SELECT EXISTS (SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                        AND owner='Main.Space.SourceIdentity.v1' AND operation_id={input.OperationId})
                        OR EXISTS (SELECT FROM cp6_space_source_v1.observations WHERE tenant_id={h.Tenant}
                        AND operation_id={input.OperationId}) AS "Value"
                    """).SingleAsync(ct));
                foreach (var replay in new[] { input, changed })
                {
                    var pending = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                        service.RecordOwnedAsync(access, replay, ct));
                    Assert.Equal((409, "SPACE_SOURCE_UNCOMMITTED"), (pending.Status, pending.Message));
                }
                if (!release)
                {
                    await tx.RollbackToSavepointAsync("journal_child", ct);
                    Assert.Null(await new MainOwnerOperationJournalV1(h.Db).Read("Main.Space.SourceIdentity.v1", input.OperationId, ct));
                    Assert.Equal(changed.NativeLocator, (await service.RecordOwnedAsync(access, changed, ct)).NativeLocator);
                }
                throw new OrderPriceCorrectionException("SIMULATED_OUTER_ROLLBACK", 409);
            }));
        Assert.Null(rollback.InnerException);
        Assert.Equal("SIMULATED_OUTER_ROLLBACK", rollback.Message);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.OriginalAsync(site, source, input.OperationId))).Status);
        Assert.Null(Assert.Single((await service.ListAsync(site)).Items).SourceLocationRevision);

        var committed = await service.RecordAsync(input);
        Assert.Equal(committed, await service.OriginalAsync(site, source, input.OperationId));
        Assert.Equal(committed, await service.RecordAsync(input));
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.RecordAsync(changed));
        Assert.Equal((409, "ORIGINAL_OPERATION_INPUT_CONFLICT"), (conflict.Status, conflict.Message));
    }

    [CurrentPermissionPostgresFact]
    public Task SpaceSourceIdentity_source_then_approved_mapping() => CheckSourceLockOrder(sourceFirst: true);

    [CurrentPermissionPostgresFact]
    public Task SpaceSourceIdentity_approved_mapping_then_source() => CheckSourceLockOrder(sourceFirst: false);

    private async Task CheckSourceLockOrder(bool sourceFirst)
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var (site, warehouse, source, input) = await SourceOriginal(h);
        var approval = Assert.Single((await SourceApproval(h, warehouse, source)).Members);
        var approved = input with { Decision = approval.MappingDecision };
        var service = Identities(h);
        string[] roots = ["public.\"Space_Site\"", "public.\"Space_Floor\"", "public.\"Space_Location\"",
            "public.\"T_WmsBin\"", "cp6_location_draft_v1.locations", "cp6_location_control_v1.controls"];
        var counts = new int[roots.Length];
        var initializerFences = 0;
        hook.Before = command =>
        {
            var sql = command.CommandText;
            // WP10-49 的 CREATE 初始化在证据组之后独立复核草稿围栏，单独计数。
            if (sql.Contains("LOCK TABLE cp6_warehouse_draft_v1.warehouses,cp6_location_draft_v1.locations IN SHARE MODE"))
                initializerFences++;
            else if (sql.Contains("LOCK TABLE"))
                for (var i = 0; i < roots.Length; i++)
                    if (sql.Contains(roots[i])) counts[i]++;
            return Task.CompletedTask;
        };
        var rollback = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            LocationDraftAuthority(h).ExecuteAsync<int>(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("both", ct);
                for (var attempt = 1; attempt <= 2; attempt++)
                {
                    if (sourceFirst) await service.HoldSourceAsync(access, site, ct);
                    if (sourceFirst && attempt == 2)
                        await h.Db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_WmsBin" IN SHARE MODE""", ct);
                    var record = await service.RecordOwnedAsync(access, approved, ct);
                    Assert.Equal(approval.MappingDecision, record.Mapping!.Decision);
                    if (!sourceFirst) await service.HoldSourceAsync(access, site, ct);
                    output.WriteLine($"第 {attempt} 次，初始化围栏 {initializerFences}，源与证据锁请求计数 {string.Join(',', counts)}");
                    Assert.Equal((attempt, attempt), (counts[0], counts[1]));
                    Assert.Equal(Enumerable.Repeat(attempt, roots.Length), counts);
                    Assert.Equal(attempt, initializerFences);
                    Assert.Equal(5, await h.Db.Database.SqlQueryRaw<int>("""
                        SELECT count(DISTINCT relation)::int AS "Value" FROM pg_catalog.pg_locks
                        WHERE pid=pg_backend_pid() AND locktype='relation' AND granted AND mode='ShareLock'
                          AND relation IN ('public."Space_Floor"'::regclass,'public."Space_Location"'::regclass,
                            'public."T_WmsBin"'::regclass,'cp6_location_draft_v1.locations'::regclass,
                            'cp6_location_control_v1.controls'::regclass)
                        """).SingleAsync(ct));
                    if (attempt == 1) await tx.RollbackToSavepointAsync("both", ct);
                }
                throw new OrderPriceCorrectionException("SIMULATED_OUTER_ROLLBACK", 409);
            }));
        Assert.Null(rollback.InnerException);
        Assert.Equal("SIMULATED_OUTER_ROLLBACK", rollback.Message);
    }
}
