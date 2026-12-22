using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Pur;

[Collection("TenantManagementPostgres")]
public sealed class PurchaseOrderDispositionMigrationTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_05_forward_preserves_sources_and_only_direct_business_roles_can_read_dispositions()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20261220104600_InventoryMeasurementV1");
        var tenant=Guid.NewGuid();
        await using var db=server.ContextForDatabase(database,new TenantContext { CurrentTenantId=tenant });
        await using var connection=await server.LocalCluster.OpenOwnerAsync(database);
        async Task Execute(string sql)
        {
            await using var query=new NpgsqlCommand(sql,connection);
            await query.ExecuteNonQueryAsync();
        }
        async Task<T> Scalar<T>(string sql)
        {
            await using var query=new NpgsqlCommand(sql,connection);
            return Assert.IsType<T>(await query.ExecuteScalarAsync());
        }
        var suffix=Guid.NewGuid().ToString("N")[..12];
        var group="po_pr_"+suffix;
        var member="po_member_"+suffix;
        var partial="po_read_"+suffix;
        await Execute($"""
            INSERT INTO cp6_main_owner_v1.pr_installations VALUES ('{tenant}','REAL');
            INSERT INTO cp6_main_owner_v1.pr_roots VALUES ('{tenant}','{Guid.NewGuid()}','模拟来源','原份额','1',
              jsonb_build_object('fixture','模拟'),100.00000001,'EA','abc'::bytea,'def'::bytea);
            INSERT INTO cp6_main_owner_v1.pr_shares(tenant_id,grant_id,root_id,quantity,uom,provenance)
              SELECT tenant_id,'{Guid.NewGuid()}',root_id,quantity,uom,source_ref FROM cp6_main_owner_v1.pr_roots WHERE tenant_id='{tenant}';
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {partial};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_po_v1,cp6_main_owner_v1 TO {group},{partial};
            GRANT SELECT ON cp6_po_v1.portions,cp6_main_owner_v1.pr_shares,cp6_main_owner_v1.pr_claims TO {group},{partial};
            GRANT SELECT,INSERT ON cp6_po_v1.commands,cp6_main_owner_v1.pr_outbox TO {group};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            """);
        async Task<string[]> Originals() => [
            await Scalar<string>("SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex') FROM cp6_main_owner_v1.pr_roots r"),
            await Scalar<string>("SELECT encode(sha256(convert_to(to_jsonb(s)::text,'UTF8')),'hex') FROM cp6_main_owner_v1.pr_shares s")];
        var before=await Originals();
        await db.Database.MigrateAsync();
        Assert.Equal(before,await Originals());
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.oid='cp6_main_owner_v1.pr_po_dispositions'::regclass AND a.grantee IN (0,'{member}'::regrole,'{partial}'::regrole))
            """));
        await Execute($"SET ROLE {member}");
        Assert.True(await Scalar<bool>("""
            SELECT has_table_privilege(current_user,'cp6_main_owner_v1.pr_po_dispositions','SELECT')
                AND has_table_privilege(current_user,'cp6_main_owner_v1.pr_po_dispositions','INSERT')
                AND NOT has_table_privilege(current_user,'cp6_main_owner_v1.pr_po_dispositions','UPDATE')
            """));
        await Execute($"RESET ROLE; REVOKE {group} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_main_owner_v1.pr_po_dispositions','SELECT')"));
    }
}
