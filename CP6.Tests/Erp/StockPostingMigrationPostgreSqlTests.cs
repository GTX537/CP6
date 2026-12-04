using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class StockPostingMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task StockPosting_forward_keeps_old_originals_and_derives_receipt_usage_only_from_direct_original_acl()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20261203210000_PurchaseOrderCommercialOwner");
        var tenant=Guid.NewGuid();
        await using var db=server.ContextForDatabase(database,new TenantContext {CurrentTenantId=tenant});
        await using var connection=await server.LocalCluster.OpenOwnerAsync(database);
        async Task Execute(string sql) { await using var command=new NpgsqlCommand(sql,connection); await command.ExecuteNonQueryAsync(); }
        async Task<string> Scalar(string sql) { await using var command=new NpgsqlCommand(sql,connection); return Convert.ToString(await command.ExecuteScalarAsync())!; }
        var tag=Guid.NewGuid().ToString("N")[..12];
        var group="stk_group_"+tag;
        var member="stk_member_"+tag;
        var plans="stk_plan_"+tag;
        var noUsage="stk_without_schema_"+tag;
        var id=Guid.NewGuid();
        await Execute($"""
            INSERT INTO cp6_stock_return_v1.plans VALUES('{tenant}','{id}','{Guid.NewGuid()}','计划','意图','历史内容');
            INSERT INTO cp6_stock_return_v1.operations VALUES('{tenant}','{id}','历史回执');
            INSERT INTO cp6_stock_return_v1.root_receipts VALUES('{tenant}','{Guid.NewGuid()}','{id}','历史行',0,0,1.23456789,'{Guid.NewGuid()}','历史份额');
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {plans}; CREATE ROLE {noUsage};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_stock_return_v1 TO {group},{plans};
            GRANT SELECT,INSERT ON cp6_stock_return_v1.operations,cp6_stock_return_v1.root_receipts TO {group},{noUsage};
            GRANT SELECT ON cp6_stock_return_v1.plans TO {plans};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            """);
        async Task<string[]> Originals()
        {
            var originals=new List<string>();
            foreach(var table in new[]{"plans","operations","root_receipts"})
                originals.Add(await Scalar($"SELECT encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM cp6_stock_return_v1.{table} t WHERE t.tenant_id='{tenant}'"));
            return originals.ToArray();
        }
        var before=await Originals();
        Assert.All(before,d=>Assert.Equal(64,d.Length));
        await db.Database.MigrateAsync();
        Assert.Equal(before,await Originals());
        Assert.Equal("True",await Scalar($"""
            SELECT NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
              WHERE n.oid='cp6_stock_posting_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_default_acl d CROSS JOIN LATERAL aclexplode(d.defaclacl) a
              WHERE d.defaclnamespace='cp6_stock_posting_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.relnamespace='cp6_stock_posting_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
            AND NOT has_table_privilege('{plans}','cp6_stock_posting_v1.executions','SELECT')
            AND NOT has_table_privilege('{noUsage}','cp6_stock_posting_v1.source_uses','INSERT')
            """));
        await Execute($"SET ROLE {member}");
        await Execute($"""
            INSERT INTO cp6_stock_posting_v1.executions VALUES('{tenant}','SIMULATED','AC','POSTING',repeat('a',64),repeat('b',64),
               '验收','{Guid.NewGuid()}',repeat('c',64));
            """);
        Assert.Equal("1",await Scalar($"SELECT count(*) FROM cp6_stock_posting_v1.executions WHERE tenant_id='{tenant}'"));
        await Execute($"RESET ROLE; REVOKE {group} FROM {member}");
        Assert.Equal("False",await Scalar($"SELECT has_table_privilege('{member}','cp6_stock_posting_v1.executions','SELECT')"));
    }
}
