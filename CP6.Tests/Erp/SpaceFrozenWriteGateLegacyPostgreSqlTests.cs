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
    public async Task SpaceFrozen_one_root_for_legacy_and_design_then_relock_after_savepoint(bool legacyFirst)
    {
        await using var h = await Seed();
        var (site, _, source, _) = await SourceOriginal(h);
        await GrantSpaceDesignActions(h, "model:read", "model:publish");
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (draft, floor, _) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var input = await ReadyInput(h, space, site, draft.Id);
        Task<int> Legacy() => space.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_Location" SET "Placed"=NOT "Placed" WHERE "TenantId"={h.Tenant} AND "Id"={source}
            """);
        Task<int> Design() => space.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_FloorRevision" SET "Revision"="Revision"+1 WHERE "TenantId"={h.Tenant} AND "Id"={floor.Id}
            """);
        await using (var tx = await space.Database.BeginTransactionAsync())
        {
            // 序列递增不随保存点回滚，统计真正取得版本根的 UPDATE，排除后续内容修订。
            await space.Database.ExecuteSqlRawAsync("""
                CREATE TEMP SEQUENCE acquired;
                CREATE FUNCTION pg_temp.observe_root() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN PERFORM nextval('pg_temp.acquired'); RETURN NEW; END $fn$;
                CREATE TRIGGER observe_root AFTER UPDATE OF lock_xact ON cp6_space_gate_v1.heads
                  FOR EACH ROW EXECUTE FUNCTION pg_temp.observe_root()
                """);
            await tx.CreateSavepointAsync("both");
            for (var pass = 1; pass <= 2; pass++)
            {
                Assert.Equal(1, await (legacyFirst ? Legacy() : Design()));
                Assert.Equal(1, await (legacyFirst ? Design() : Legacy()));
                Assert.Equal(pass, await space.Database.SqlQueryRaw<int>("""
                    SELECT last_value::int AS "Value" FROM pg_temp.acquired
                    """).SingleAsync());
                await tx.RollbackToSavepointAsync("both");
            }
            await tx.RollbackAsync();
        }
        await Freezer(h).FreezeAsync(input);
        async Task Rejected(Func<Task<int>> change)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(change);
            Assert.Equal("SOURCE_VERSION_FROZEN", error.MessageText);
        }
        await Rejected(Design);
        await Rejected(Legacy);
        await Rejected(() => space.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_Location" SET "FloorId"=NULL,"RackId"=NULL
              WHERE "TenantId"={h.Tenant} AND "Id"={source}
            """));
        await Rejected(() => space.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_space_gate_v1.bindings SET content_revision=content_revision+1 WHERE version_id={draft.Id}
            """));
        Assert.Equal(floor.Revision, (await space.FloorRevisions.AsNoTracking().SingleAsync()).Revision);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceFrozen_late_revocation_and_self_written_ready_leave_no_binding()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var (site, _, _, _) = await SourceOriginal(h);
        var menu = await GrantSpaceDesignActions(h, "model:read", "model:publish");
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (draft, _, _) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var input = await ReadyInput(h, space, site, draft.Id);
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_space_gate_v1.bindings")) return;
            await using var revoke = new NpgsqlCommand("""
                DELETE FROM public."Sys_RoleAction" WHERE "TenantId"=@t AND "MenuId"=@m
                  AND "RoleId"=72 AND "ActionCode"='model:publish'
                """, (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
            revoke.Parameters.AddWithValue("t", h.Tenant);
            revoke.Parameters.AddWithValue("m", menu);
            Assert.Equal(1, await revoke.ExecuteNonQueryAsync());
        };
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freezer(h).FreezeAsync(input));
        Assert.Equal(404, denied.Status);
        hook.Before = null;
        var sameTransaction = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            LocationDraftAuthority(h).ExecuteAsync(CP6.Core.Services.Integration.OperationsOwnerV1.PhysicalSite,
                "query", true, async (access, ct) =>
                {
                    await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE public."Space_ModelVersion" SET "ValidatedHash"="ContentHash"
                        WHERE "TenantId"={h.Tenant} AND "Id"={draft.Id}
                        """, ct);
                    return await Freezer(h).FreezeOwnedAsync(access, input, ct);
                }));
        Assert.Equal("CONTENT_MUTATION_UNRESOLVED", sameTransaction.Message);
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND operation_id={input.OperationId}
            """).SingleAsync());
        Assert.Equal(draft.Id, (await space.Models.AsNoTracking().SingleAsync()).ActiveDraftVersionId);
        Assert.Equal(draft.Id, (await Freezer(h).FreezeAsync(input)).VersionId);
    }
}
