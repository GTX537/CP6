using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class ResourceGateClock(DateTimeOffset current) : TimeProvider
    {
        internal DateTimeOffset Current { get; set; } = current;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_signs_committed_resource_and_is_stable_across_minutes()
    {
        await using var h = await Seed();
        var authority = await GrantMachine(h);
        await SeedMachine(h);
        var original = Assert.Single(await new ResourceSourceOwnerV1(h.Db, authority).ListAsync("MACHINE"));
        var clock = new ResourceGateClock(new(2026, 12, 8, 7, 30, 0, TimeSpan.Zero));
        var gate = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), clock);

        var first = await gate.ReadAsync("MACHINE", original.Reference.Id);
        clock.Current = clock.Current.AddMinutes(1);
        var second = await gate.ReadAsync("MACHINE", original.Reference.Id);

        Assert.StartsWith("rwt1.", first.WriteToken);
        Assert.Equal(first.WriteToken, second.WriteToken);
        Assert.Equal(original.Reference, second.Resource);
        Assert.Equal(original.OriginalJson, (await new ResourceSourceOwnerV1(h.Db, authority)
            .ReadAsync("MACHINE", original.Reference.Id, original.Reference.Version)).OriginalJson);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_resource_read_absence_matches_revoked_object_scope()
    {
        await using var h = await Seed();
        var authority = await GrantMachine(h);
        await SeedMachine(h, creator: "SIMULATED-OTHER-ACTOR");
        var machine = await h.Db.Machines.Select(row => row.Id).SingleAsync();
        var scope = await h.Db.Sys_RoleDataScopes.SingleAsync(row => row.ResourceKey == "mes-machine");
        scope.ScopeType = 1;
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var gate = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), TimeProvider.System);

        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gate.ReadAsync("MACHINE", Guid.NewGuid()));
        var restricted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gate.ReadAsync("MACHINE", machine));
        Assert.Equal(404, absent.Status);
        Assert.Equal((absent.Status, absent.Message), (restricted.Status, restricted.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_future_assignment_changes_condition_without_another_database_write()
    {
        await using var h = await Seed();
        await GrantMachine(h);
        await GrantCost(h);
        await EngineeringAction(h, "mes-machine", "assignment-edit");
        await SeedMachine(h);
        await SeedCost(h, "WC1");
        await SeedCost(h, "WC2");
        var authority = RoutingAuthority(h);
        var sources = new ResourceSourceOwnerV1(h.Db, authority);
        var machine = Assert.Single(await sources.ListAsync("MACHINE")).Reference;
        var centers = (await sources.ListAsync("WORK_CENTER")).OrderBy(center => center.Reference.Id).ToArray();
        var assignments = new ResourceAssignmentOwnerV1(h.Db, authority);
        const string boundary = "2027-05-01T12:00:00Z";
        var original = await assignments.SaveAsync(new(Guid.NewGuid(), "absent", new(machine,
        [
            new(centers[0].Reference, "2026-01-01T00:00:00Z", boundary),
            new(centers[1].Reference, boundary, null)
        ]), "模拟未来归属切段"));
        var before = await assignments.ReadAsync(machine.Id, original.Version);
        var clock = new ResourceGateClock(new(2027, 5, 1, 11, 59, 0, TimeSpan.Zero));
        var gate = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), clock);
        var first = await gate.ReadAsync("MACHINE", machine.Id);

        clock.Current = clock.Current.AddMinutes(1);
        var second = await gate.ReadAsync("MACHINE", machine.Id);
        Assert.NotEqual(first.WriteToken, second.WriteToken);
        Assert.Equal(first.Resource, second.Resource);
        var oldCondition = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gate.PatchMasterAsync("MACHINE", machine.Id,
            Guid.NewGuid(), new(Name: JsonSerializer.SerializeToElement("模拟过期条件写入")), first.WriteToken));
        Assert.Equal(412, oldCondition.Status);
        Assert.Equal(before!.OriginalJson, (await assignments.ReadAsync(machine.Id, original.Version))!.OriginalJson);
    }

    private static ResourceWriteSigningV1 TestResourceSigning() => new("testonly",
        new Dictionary<string, byte[]> { ["testonly"] = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("wp08-01-local-simulated-fixture")) });

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_final_writer_checks_bound_condition_and_recovers_same_command()
    {
        await using var h = await Seed();
        var authority = await GrantMachine(h);
        await SeedMachine(h, "MC1");
        await SeedMachine(h, "MC2");
        var ids = await h.Db.Machines.OrderBy(row => row.MachineCd).Select(row => row.Id).ToArrayAsync();
        var gate = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), TimeProvider.System);
        var first = await gate.ReadAsync("MACHINE", ids[0]);
        var second = await gate.ReadAsync("MACHINE", ids[1]);
        var input = new ResourceMasterPatchV1(Name: JsonSerializer.SerializeToElement("模拟后继"));
        var operation = Guid.NewGuid();

        foreach (var (condition, status) in new[] { ((string?)null, 428), ("rwt1.invalid", 400), (first.WriteToken, 412) })
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gate.PatchMasterAsync("MACHINE", ids[1], operation, input, condition));
            Assert.Equal(status, error.Status);
            Assert.Equal(second.Resource, (await gate.ReadAsync("MACHINE", ids[1])).Resource);
        }

        var result = await gate.PatchMasterAsync("MACHINE", ids[1], operation, input, second.WriteToken);
        Assert.True(result.Changed);
        Assert.Equal(result, (await gate.ReadMasterOperationAsync("MACHINE", ids[1], operation)).Result);
        Assert.Equal(result, await gate.PatchMasterAsync("MACHINE", ids[1], operation, input, null));
        Assert.Equal("模拟后继", await h.Db.Machines.Where(row => row.Id == ids[1]).Select(row => row.MachineName).SingleAsync());
        await using var foreign = await Seed();
        var foreignAuthority = await GrantMachine(foreign);
        await SeedMachine(foreign);
        var foreignGate = new ResourceWriteGateV1(foreign.Db, foreignAuthority, TestResourceSigning(), TimeProvider.System);
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => foreignGate.ReadAsync("MACHINE", ids[1]));
        Assert.Equal(404, hidden.Status);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => foreignGate.PatchMasterAsync(
            "MACHINE", ids[1], Guid.NewGuid(), input, second.WriteToken));
        Assert.Contains(denied.Status, new[] { 403, 404 });
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            gate.PatchMasterAsync("MACHINE", ids[1], Guid.NewGuid(), input, second.WriteToken))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_provider_gate_excludes_own_uncommitted_source_with_savepoint_rollback()
    {
        await using var h = await Seed();
        await GrantMachine(h);
        await SeedMachine(h);
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await tx.CreateSavepointAsync("before_resource_write");
        await h.Db.Machines.ExecuteUpdateAsync(set => set.SetProperty(row => row.MachineName, "未提交的模拟资料"));
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            new ResourceGateStoreV1(h.Db).Fence(default));
        Assert.Equal("RESOURCE_COMMITTED_SOURCE_REQUIRED", rejected.Message);
        await tx.RollbackToSavepointAsync("before_resource_write");
        await new ResourceGateStoreV1(h.Db).Fence(default);
        await tx.RollbackAsync();
        Assert.Equal("Machine MC1", await h.Db.Machines.Select(row => row.MachineName).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_root_lock_is_reused_and_reacquired_after_savepoint()
    {
        await using var h = await Seed();
        var counts = new ResourceLockCount();
        await using var context = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, counts);
        await using var tx = await context.Database.BeginTransactionAsync();
        var root = Guid.NewGuid();
        await tx.CreateSavepointAsync("before_root");
        await ResourceGateLocksV1.Root(context, "MACHINE", root, default);
        await ResourceGateLocksV1.Root(context, "MACHINE", root, default);
        Assert.Equal(1, counts.Acquisitions);
        await tx.RollbackToSavepointAsync("before_root");
        await ResourceGateLocksV1.Root(context, "MACHINE", root, default);
        Assert.Equal(2, counts.Acquisitions);
        await tx.RollbackAsync();
    }

    private sealed class ResourceLockCount : DbCommandInterceptor
    {
        internal int Acquisitions { get; private set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("pg_try_advisory_xact_lock", StringComparison.Ordinal)) Acquisitions++;
            return base.ReaderExecutingAsync(command, eventData, result, ct);
        }
    }
}
