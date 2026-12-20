using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class InventoryValuationMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP1135_Forward_keeps_originals_and_only_direct_business_grantees()
    {
        const string target = "20261220011100_InventoryValuationV1";
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        var previous = installed.Database.GetMigrations().TakeWhile(m => m != target).Last();
        var isolated = await server.CreateIsolatedDatabaseAsync(previous);
        await using var db = server.ContextForDatabase(isolated, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(isolated);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var writer = "inv_writer_" + suffix;
        var member = "inv_member_" + suffix;
        var master = "inv_master_" + suffix;
        await Execute($"""
            CREATE ROLE {writer} NOLOGIN; CREATE ROLE {master} NOLOGIN; CREATE ROLE {member} LOGIN;
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1,cp6_pur_gr_v1,cp6_stock_posting_v1,cp6_inbound_receipt_v1,cp6_fin_mfg_v1 TO {writer},{master};
            GRANT SELECT ON cp6_fin_mfg_v1.ledgers TO {writer},{master};
            GRANT SELECT ON cp6_pur_gr_v1.receipts,cp6_stock_posting_v1.results,cp6_inbound_receipt_v1.requests TO {writer};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {writer};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            INSERT INTO cp6_main_owner_v1.operations(tenant_id,owner,operation_id,actor_id,contract,state,result_bytes,object_ids,audit_json)
              SELECT gen_random_uuid(),'ISOLATED',gen_random_uuid(),gen_random_uuid(),'ORIGINAL','CLOSED',
                convert_to(n::text,'UTF8'),ARRAY[]::uuid[],jsonb_build_object() FROM generate_series(1,2) n;
            """);
        var before = await Originals();
        Assert.True(before.Length >= 2);
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(before, await Originals());
        // 在旧主键下落一份待证观察和指向它的头，再前滚验证原件及其关联不变。
        await Execute("""
            WITH src AS (
              INSERT INTO cp6_fin_inv_v1.sources VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),
                gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),repeat('a',64),repeat('b',64),
                'source','portion','lineage','60') RETURNING tenant_id,ledger_id,part_id
            ), obs AS (
              INSERT INTO cp6_fin_inv_v1.observations
                SELECT *,1,pg_current_snapshot(),clock_timestamp(),repeat('c',64),'pending','proof','OWNERSHIP_UNPROVEN',gen_random_uuid()
                FROM src RETURNING tenant_id,ledger_id,part_id,revision,head_digest
            ) INSERT INTO cp6_fin_inv_v1.current_heads SELECT *,1 FROM obs;
            """);
        var observation = await Observation();
        await db.GetService<IMigrator>().MigrateAsync("20261220084000_InventoryObservationCutsV1");
        Assert.Equal(observation, await Observation());
        await db.GetService<IMigrator>().MigrateAsync("20261220104600_InventoryMeasurementV1");
        Assert.Equal(observation, await Observation());
        Assert.Equal(before, await Originals());
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            WITH acl AS (
              SELECT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_fin_inv_v1'::regnamespace
              UNION ALL SELECT a.grantee FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace='cp6_fin_inv_v1'::regnamespace
              UNION ALL SELECT a.grantee FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.nspname='cp6_fin_inv_v1'
            ) SELECT count(*)::int AS "Value" FROM acl WHERE grantee=0 OR grantee IN
              (SELECT oid FROM pg_roles WHERE rolname={member} OR rolname={master})
            """).SingleAsync());
        await Execute($"SET ROLE {member}");
        try
        {
            await Execute("""
                SELECT FROM cp6_fin_inv_v1.effects;
                SELECT FROM cp6_fin_inv_v1.measure_results;
                INSERT INTO cp6_fin_inv_v1.pool_heads(tenant_id,ledger_id,pool_key,revision)
                  VALUES(gen_random_uuid(),gen_random_uuid(),repeat('f',64),0);
                INSERT INTO cp6_fin_inv_v1.preparations VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),
                  gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),clock_timestamp(),pg_current_snapshot(),repeat('a',64));
                """);
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
                Execute("INSERT INTO cp6_fin_inv_v1.inputs DEFAULT VALUES"))).SqlState);
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
                Execute("INSERT INTO cp6_fin_inv_v1.measure_inputs DEFAULT VALUES"))).SqlState);
        }
        finally { await Execute("RESET ROLE"); }
        await Execute($"REVOKE {writer} FROM {member}; SET ROLE {member}");
        try
        {
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
                Execute("SELECT FROM cp6_fin_inv_v1.effects"))).SqlState);
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
                Execute("SELECT FROM cp6_fin_inv_v1.measure_results"))).SqlState);
        }
        finally { await Execute("RESET ROLE"); }

        Task<string> Observation() => db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_fin_inv_v1.observations o JOIN cp6_fin_inv_v1.current_heads h
              USING(tenant_id,ledger_id,part_id,revision,head_digest)
            """).SingleAsync();
        Task<string[]> Originals() => db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_main_owner_v1.operations o ORDER BY o.operation_id
            """).ToArrayAsync();
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
