using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_concurrent_same_operation_retries_40001_and_recovers_lost_commit_once()
    {
        var fault = new CommitFault();
        var hook = new StartWriteHook();
        await using var h = await Seed(fault, hook);
        var (site, _, source, input) = await SourceOriginal(h);
        var service = Identities(h);
        var attempts = 0;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_space_source_v1.observations")) return;
            if (++attempts == 1)
            {
                await using var fail = new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                    (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
                await fail.ExecuteNonQueryAsync();
            }
            fault.Armed = true;
        };
        var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.RecordAsync(input));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", unknown.Message);
        Assert.Equal(2, attempts);
        hook.Before = null;
        var recovered = await service.OriginalAsync(site, source, input.OperationId);
        Assert.Equal(recovered, await service.RecordAsync(input));
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.RecordAsync(input with { NativeLocator = "SIMULATED/changed" }));
        Assert.Equal(409, conflict.Status);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var same = input with { OperationId = Guid.NewGuid() };
        var results = await Task.WhenAll(service.RecordAsync(same), Identities(h, other).RecordAsync(same));
        Assert.Equal(results[0], results[1]);
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_space_source_v1.observations
            WHERE tenant_id={h.Tenant} AND source_id={source}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_no_self_written_source()
    {
        await using var h = await Seed();
        var (_, _, _, input) = await SourceOriginal(h);
        var service = Identities(h);
        var authority = LocationDraftAuthority(h);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            authority.ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
            {
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE public."Space_Floor" SET "Level"="Level" WHERE "TenantId"={h.Tenant} AND "Id"={input.FloorId}
                    """, ct);
                return await service.RecordOwnedAsync(access, input, ct);
            }));
        Assert.Equal("SPACE_SOURCE_UNCOMMITTED", denied.Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_one_native_lock_with_approved_WMS()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var (site, warehouse, source, input) = await SourceOriginal(h);
        var service = Identities(h);
        var approval = Assert.Single((await SourceApproval(h, warehouse, source)).Members);
        var siteLocks = 0;
        var floorLocks = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("LOCK TABLE public.\"Space_Site\"")) siteLocks++;
            if (command.CommandText.Contains("LOCK TABLE public.\"Space_Floor\"")) floorLocks++;
            return Task.CompletedTask;
        };
        await service.RecordAsync(input with { Decision = approval.MappingDecision });
        Assert.Equal((1, 1), (siteLocks, floorLocks));
        await service.RevisionAsync(site, source, "7");
        Assert.Equal((2, 2), (siteLocks, floorLocks));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_committed_only_and_one_site_lock_after_savepoint_rollback()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var (site, _, source, input) = await SourceOriginal(h);
        var service = Identities(h);
        var siteLocks = 0;
        var floorLocks = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("LOCK TABLE public.\"Space_Site\"")) siteLocks++;
            if (command.CommandText.Contains("LOCK TABLE public.\"Space_Floor\"")) floorLocks++;
            return Task.CompletedTask;
        };
        var rollback = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            LocationDraftAuthority(h).ExecuteAsync<int>(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("before_source", ct);
                await service.HoldSourceAsync(access, site, ct);
                await service.HoldSourceAsync(access, site, ct);
                Assert.Equal((1, 1), (siteLocks, floorLocks));
                await tx.RollbackToSavepointAsync("before_source", ct);
                await service.RecordOwnedAsync(access, input, ct);
                Assert.Equal((2, 2), (siteLocks, floorLocks));
                Assert.Null(await service.ReadCommittedAsync(access, site, source, 7, ct));
                await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
                Assert.Equal(0, await observer.Database.SqlQuery<int>($"""
                    SELECT count(*)::integer AS "Value" FROM cp6_space_source_v1.observations
                    WHERE tenant_id={h.Tenant} AND source_id={source}
                    """).SingleAsync(ct));
                throw new OrderPriceCorrectionException("SIMULATED_OUTER_ROLLBACK", 409);
            }));
        hook.Before = null;
        Assert.Equal("SIMULATED_OUTER_ROLLBACK", rollback.Message);
        Assert.Null(Assert.Single((await service.ListAsync(site)).Items).SourceLocationRevision);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.OriginalAsync(site, source, input.OperationId))).Status);
        await service.RecordAsync(input);
        Assert.Equal("7", (await service.RevisionAsync(site, source, "7")).SourceLocationRevision);
    }
}
