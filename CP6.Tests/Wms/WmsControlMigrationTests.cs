using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Wms;

[Collection("TenantManagementPostgres")]
public sealed class WmsControlMigrationTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP1025_forward_preserves_originals_and_member_loses_access()
    {
        const string target = "20261220174500_WmsControlV3";
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        var previous = installed.Database.GetMigrations().TakeWhile(id => id != target).Last();
        var database = await server.CreateIsolatedDatabaseAsync(previous);
        await using var db = server.ContextForDatabase(database, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var suffix = Guid.NewGuid().ToString("N");
        var group = "ctrl_writer_" + suffix;
        var reader = "ctrl_reader_" + suffix;
        var member = "ctrl_member_" + suffix;
        db.WmsRoleScopes.Add(new() { RoleId = 72, WarehouseCd = "W1" });
        db.WmsFeatureFlags.Add(new() { WarehouseCd = "W1", ProductionMoveEnabled = true });
        await db.SaveChangesAsync();
        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {reader}; CREATE ROLE {member} LOGIN;
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_authentication_v1 TO {group},{reader};
            GRANT SELECT ON public."T_WmsFeatureFlag",public."T_Warehouse" TO {reader};
            GRANT SELECT,INSERT ON public."T_WmsRoleScope",public."T_WmsFeatureFlagChange",cp6_main_owner_v1.operations TO {group};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        var before = await Digest();
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(before, await Digest());
        await using var check = new NpgsqlCommand($"""
            SELECT has_table_privilege('{member}','cp6_wms_ctrl_v3.events','INSERT')
             AND has_table_privilege('{member}','cp6_authentication_v1.wms_delegations','SELECT')
             AND NOT has_table_privilege('{member}','cp6_authentication_v1.wms_delegations','UPDATE')
             AND NOT has_table_privilege('{member}','cp6_wms_ctrl_v3.inputs','INSERT')
             AND NOT has_table_privilege('{reader}','cp6_wms_ctrl_v3.events','SELECT')
             AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
               WHERE (c.relnamespace='cp6_wms_ctrl_v3'::regnamespace OR c.relname='wms_delegations')
               AND a.grantee IN (0,'{member}'::regrole::oid))
             AND NOT EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
               WHERE p.pronamespace='cp6_wms_ctrl_v3'::regnamespace AND a.grantee IN (0,'{member}'::regrole::oid))
            """,connection);
        Assert.Equal(true, await check.ExecuteScalarAsync());
        await Execute($"REVOKE {group} FROM {member}");
        await using var loss = new NpgsqlCommand($"""
            SELECT has_table_privilege('{member}','cp6_wms_ctrl_v3.events','SELECT')
                OR has_table_privilege('{member}','cp6_authentication_v1.wms_delegations','SELECT')
            """,connection);
        Assert.Equal(false, await loss.ExecuteScalarAsync());

        async Task Execute(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, connection);
            await cmd.ExecuteNonQueryAsync();
        }
        Task<string[]> Digest() => db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex') AS "Value" FROM public."T_WmsRoleScope" r
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(f)::text,'UTF8')),'hex') FROM public."T_WmsFeatureFlag" f
            ORDER BY 1
            """).ToArrayAsync();
    }
}
