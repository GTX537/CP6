using CP6.Core.Services.Erp;
using CP6.Space.Domain;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SpaceFrozen_edit_and_freeze_serialize_without_mixing_versions(bool editFirst)
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var (site, _, _, _) = await SourceOriginal(h);
        await GrantSpaceDesignActions(h, "model:read", "model:publish", "model:edit");
        var connection = h.Db.Database.GetConnectionString()!;
        await using var space = SpaceDesignContext(connection, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (version, _, _) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var input = await ReadyInput(h, space, site, version.Id);
        var editor = await space.Versions.SingleAsync(x => x.Id == version.Id);
        editor.TouchContent();
        var service = Freezer(h);
        await using var observer = new NpgsqlConnection(connection);
        await observer.OpenAsync();
        if (editFirst)
        {
            await using var tx = await space.Database.BeginTransactionAsync();
            await space.SaveChangesAsync();
            var freezing = service.FreezeAsync(input);
            await WaitForFence(observer, ((NpgsqlConnection)space.Database.GetDbConnection()).ProcessID,
                "%UPDATE cp6_space_gate_v1.heads%", null, freezing);
            await tx.CommitAsync();
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => freezing);
            Assert.Equal("SPACE_GATE_STALE", error.Message);
        }
        else
        {
            Task<int>? editing = null;
            hook.Before = async command =>
            {
                if (!command.CommandText.Contains("INSERT INTO cp6_space_gate_v1.bindings")) return;
                editing = space.SaveChangesAsync();
                await WaitForFence(observer, ((NpgsqlConnection)command.Connection!).ProcessID,
                    "%UPDATE%Space_ModelVersion%", null, editing);
            };
            var frozen = await service.FreezeAsync(input);
            Assert.Equal(input.ContentRevision, frozen.ContentRevision);
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => editing!);
            Assert.Equal("SOURCE_VERSION_FROZEN", Assert.IsType<PostgresException>(error.GetBaseException()).MessageText);
        }
        var current = await space.Versions.AsNoTracking().SingleAsync(x => x.Id == version.Id);
        Assert.Equal(editFirst ? SpaceVersionStatus.Draft : SpaceVersionStatus.Ready, current.Status);
        Assert.Equal(input.ContentRevision + (editFirst ? 1 : 0), current.ContentRevision);
        Assert.Equal(editFirst ? null : input.ContentHash, current.ValidatedHash);
        Assert.Equal(editFirst ? 0 : 1, await space.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_gate_v1.bindings
            WHERE tenant_id={h.Tenant} AND version_id={version.Id}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceFrozen_retry_40001_lost_commit_and_current_disclosure_are_bound_to_one_operation()
    {
        var fault = new CommitFault();
        var hook = new StartWriteHook();
        await using var h = await Seed(fault, hook);
        var (site, _, _, _) = await SourceOriginal(h);
        var menu = await GrantSpaceDesignActions(h, "model:read", "model:publish");
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (draft, _, _) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var input = await ReadyInput(h, space, site, draft.Id);
        var service = Freezer(h);
        var attempts = 0;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_space_gate_v1.bindings")) return;
            if (++attempts == 1)
            {
                await using var failed = new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                    (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
                await failed.ExecuteNonQueryAsync();
            }
            fault.Armed = true;
        };
        var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.FreezeAsync(input));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", lost.Message);
        hook.Before = null;
        Assert.Equal(2, attempts);
        var original = await service.FreezeAsync(input);
        Assert.Equal(input.PublicationId, original.PublicationId);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations o
              JOIN cp6_space_gate_v1.bindings b USING(tenant_id,operation_id)
            WHERE o.tenant_id={h.Tenant} AND o.operation_id={input.OperationId}
              AND o.actor_id={h.User} AND o.state='COMMITTED' AND o.audit_json IS NOT NULL
              AND b.binding_id={original.BindingId}
            """).SingleAsync());
        async Task Hidden(CP6.Core.Services.Space.SpaceFreezeInputV1 changed)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.FreezeAsync(changed));
            Assert.Equal((404, "SPACE_VERSION_NOT_FOUND"), (error.Status, error.Message));
        }
        await Hidden(input with { TenantId = Guid.NewGuid() });
        await Hidden(input with { VersionId = Guid.NewGuid() });
        await Hidden(input with { ModelId = Guid.NewGuid() });
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public."Sys_RoleAction" WHERE "TenantId"={h.Tenant} AND "RoleId"=72
              AND "MenuId"={menu} AND "ActionCode"='model:read'
            """);
        await Hidden(input);
        await Hidden(input with { OperationId = Guid.NewGuid() });
    }
}
