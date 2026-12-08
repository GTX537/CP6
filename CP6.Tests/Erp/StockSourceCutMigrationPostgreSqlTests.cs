using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class StockSourceCutMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task StockSourceCut_forward_keeps_originals_and_only_inherits_direct_acl()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261208061000_GoodsReceiptProviderV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var group = "stock_cut_group_" + suffix;
        var member = "stock_cut_member_" + suffix;
        var partial = "stock_cut_partial_" + suffix;
        var id = Guid.NewGuid();
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        async Task<T> Scalar<T>(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return Assert.IsType<T>(await command.ExecuteScalarAsync());
        }

        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {partial};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_stock_posting_v1,cp6_stock_return_v1,public TO {group};
            GRANT SELECT ON cp6_stock_posting_v1.executions,cp6_stock_posting_v1.root_identities,
              cp6_stock_posting_v1.control_ranges,cp6_stock_posting_v1.pool_writes,cp6_stock_posting_v1.action_results,
              cp6_stock_posting_v1.legs,cp6_stock_posting_v1.root_legs,cp6_stock_posting_v1.claim_spends,
              cp6_stock_return_v1.movement_sequences,public."T_StockTransaction",public."T_Stock" TO {group};
            GRANT INSERT ON cp6_stock_posting_v1.executions TO {group};
            GRANT USAGE ON SCHEMA cp6_stock_posting_v1 TO {partial};
            GRANT SELECT ON cp6_stock_posting_v1.root_identities TO {partial};
            ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_stock_posting_v1 GRANT SELECT ON TABLES TO {member},{partial},PUBLIC;
            INSERT INTO cp6_stock_posting_v1.executions(tenant_id,producer,execution_key,write_kind,business_digest,
              scope_digest,terminal_owner,terminal_id,result_digest)
            VALUES('{tenant}','SIMULATED-CUT-ACL','历史原件','POSTING',repeat('a',64),repeat('b',64),'模拟','{id}',repeat('c',64));
            """);
        var fingerprint = $"SELECT encode(sha256(convert_to(to_jsonb(e)::text,'UTF8')),'hex') FROM cp6_stock_posting_v1.executions e WHERE e.terminal_id='{id}'";
        var original = await Scalar<string>(fingerprint);
        await db.Database.MigrateAsync();
        Assert.Equal(original, await Scalar<string>(fingerprint));
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid='cp6_stock_posting_v1.source_cuts'::regclass AND a.grantee IN (0,'{member}'::regrole,'{partial}'::regrole))
              AND has_table_privilege('{member}','cp6_stock_posting_v1.source_cuts','SELECT,INSERT')
              AND NOT has_table_privilege('{partial}','cp6_stock_posting_v1.source_cuts','SELECT')
            """));
        await Execute($"""
            SET ROLE {member};
            INSERT INTO cp6_stock_posting_v1.source_cuts(tenant_id,actor_id,cut_id,anchor_pool_id,stock_snapshot,body)
            VALUES('{tenant}','{Guid.NewGuid()}','{id}','{Guid.NewGuid()}',pg_current_snapshot(),'模拟截面');
            """);
        Assert.Equal(1L, await Scalar<long>($"SELECT count(*) FROM cp6_stock_posting_v1.source_cuts WHERE cut_id='{id}'"));
        await Execute($"RESET ROLE; REVOKE {group} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_stock_posting_v1.source_cuts','SELECT')"));
    }
}
