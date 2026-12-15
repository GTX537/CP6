using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class StockEffectiveCutMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task StockEffectiveCut_forward_preserves_bytes_backfills_only_bound_lines_and_follows_direct_leg_grants()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261213140000_OaConnectorFailureRecoveryV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var group = "stock_legs_group_" + suffix;
        var member = "stock_legs_member_" + suffix;
        var partial = "stock_legs_partial_" + suffix;
        var id = Guid.NewGuid();
        var line = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var issue = Guid.NewGuid();
        var issued = Guid.NewGuid();
        var corrected = Guid.NewGuid();
        var at = new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.FromHours(8)).AddTicks(-1);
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
            GRANT USAGE ON SCHEMA cp6_stock_posting_v1 TO {group},{partial};
            GRANT SELECT,INSERT ON cp6_stock_posting_v1.legs TO {group};
            GRANT SELECT ON cp6_stock_posting_v1.root_identities TO {partial};
            ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_stock_posting_v1 GRANT SELECT,INSERT ON TABLES TO {member},{partial},PUBLIC;
            INSERT INTO cp6_stock_posting_v1.executions(tenant_id,producer,execution_key,write_kind,business_digest,
              scope_digest,terminal_owner,terminal_id,result_digest)
            VALUES('{tenant}','WMS-IN-01','历史收货','POSTING',repeat('a',64),repeat('b',64),'WMS-IN-01','{id}',repeat('c',64));
            INSERT INTO cp6_stock_return_v1.plans(tenant_id,plan_id,work_id,reference,intent_ref,body)
            VALUES('{tenant}','{id}',gen_random_uuid(),'计划','意图',convert_to(jsonb_build_object(
              'id','{id}','sourceContract','STK-QUANTITY-SOURCE/1','lines',jsonb_build_array(
                jsonb_build_object('line',jsonb_build_object('input',jsonb_build_object(
                  'lineId','{line.ToString("D").ToUpperInvariant()}','occurredAt','{at:O}'))),
                jsonb_build_object('line',jsonb_build_object('input',jsonb_build_object('lineId','{missing}')))))::text,'UTF8'));
            INSERT INTO cp6_stock_posting_v1.legs(tenant_id,terminal_owner,terminal_id,line_key,ordinal,kind,delta,unit_digest,movement_id,body)
            SELECT '{tenant}','WMS-IN-01','{id}',k,o,CASE WHEN o=0 THEN 'SOURCE' ELSE 'LOCATION' END,
              CASE WHEN o=0 THEN -1 ELSE 1 END,repeat('d',64),CASE WHEN o=1 THEN gen_random_uuid() END,convert_to(k,'UTF8')
            FROM unnest(ARRAY['{line}','{missing}']) k CROSS JOIN generate_series(0,1) o;
            INSERT INTO cp6_stock_posting_v1.root_legs
            SELECT tenant_id,terminal_owner,terminal_id,line_key,ordinal,line_key::uuid,0,1,repeat(ordinal::text,64)
              FROM cp6_stock_posting_v1.legs WHERE tenant_id='{tenant}';
            INSERT INTO cp6_stock_posting_v1.executions(tenant_id,producer,execution_key,write_kind,business_digest,
              scope_digest,terminal_owner,terminal_id,result_digest)
            SELECT '{tenant}','历史领用',op::text,k,repeat('a',64),repeat('b',64),'WMS-STOCK-01',op,repeat('c',64)
            FROM (VALUES ('{issue}'::uuid,'POSTING'),('{corrected}'::uuid,'CORRECTION_APPLY')) entry(op,k);
            INSERT INTO cp6_stock_posting_v1.results(tenant_id,owner,terminal_id,intent_id,command_id,actor_id,body,original_intent)
            SELECT '{tenant}','WMS-STOCK-01',op,gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),'历史终件',convert_to(doc::text,'UTF8')
            FROM (VALUES ('{issue}'::uuid,jsonb_build_object('manifest',jsonb_build_object('schema','STK-SOURCE-EXECUTION-1',
              'occurredAt','{at:O}','parts',jsonb_build_array(jsonb_build_object('clientLineKey','issued'))),
              'request',jsonb_build_object('occurredAt','{at:O}','data',jsonb_build_object('lines',jsonb_build_array(
                jsonb_build_object('clientLineKey','issued')))))),
              ('{corrected}'::uuid,jsonb_build_object('claimCorrection',jsonb_build_object(
                'originalOperation','{issue}','originalMovement','{issued}')))) entry(op,doc);
            INSERT INTO cp6_stock_posting_v1.legs(tenant_id,terminal_owner,terminal_id,line_key,ordinal,kind,delta,unit_digest,movement_id,body)
            SELECT '{tenant}','WMS-STOCK-01',op,k,o,CASE WHEN o=loc THEN 'LOCATION' ELSE 'CONSUMED' END,
              CASE WHEN o=0 THEN -1 ELSE 1 END,repeat('d',64),CASE WHEN o=loc THEN m END,convert_to(k,'UTF8')
            FROM (VALUES ('{issue}'::uuid,'issued',0,'{issued}'::uuid),('{corrected}'::uuid,'inverse',1,gen_random_uuid()))
              entry(op,k,loc,m) CROSS JOIN generate_series(0,1) o;
            INSERT INTO cp6_stock_posting_v1.root_legs
            SELECT tenant_id,terminal_owner,terminal_id,line_key,ordinal,'{line}',0,1,
              CASE WHEN kind='LOCATION' THEN repeat('1',64) ELSE repeat('2',64) END
              FROM cp6_stock_posting_v1.legs WHERE tenant_id='{tenant}' AND terminal_owner='WMS-STOCK-01';
            """);
        var fingerprint = $"""
            SELECT array_agg(encode(sha256(convert_to(x::text,'UTF8')),'hex') ORDER BY x::text)
            FROM (SELECT to_jsonb(l) x FROM cp6_stock_posting_v1.legs l WHERE tenant_id='{tenant}'
              UNION ALL SELECT to_jsonb(p) FROM cp6_stock_return_v1.plans p WHERE tenant_id='{tenant}'
              UNION ALL SELECT to_jsonb(e) FROM cp6_stock_posting_v1.executions e WHERE tenant_id='{tenant}'
              UNION ALL SELECT to_jsonb(v) FROM cp6_stock_posting_v1.results v WHERE tenant_id='{tenant}'
              UNION ALL SELECT to_jsonb(r) FROM cp6_stock_posting_v1.root_legs r WHERE tenant_id='{tenant}') originals
            """;
        var before = await Scalar<string[]>(fingerprint);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar<string[]>(fingerprint));
        Assert.True(await Scalar<bool>("SELECT to_regclass('cp6_stock_posting_v1.line_effects') IS NOT NULL"));
        Assert.Equal(at.UtcTicks, await Scalar<long>($"""
            SELECT effective_utc_ticks FROM cp6_stock_posting_v1.line_effects
            WHERE tenant_id='{tenant}' AND terminal_id='{id}' AND line_key='{line}'
            """));
        Assert.Equal(at.UtcTicks, await Scalar<long>($"""
            SELECT effective_utc_ticks FROM cp6_stock_posting_v1.line_effects
            WHERE tenant_id='{tenant}' AND terminal_id='{corrected}' AND reverses_owner='WMS-STOCK-01'
              AND reverses_id='{issue}' AND reverses_line_key='issued'
            """));
        Assert.Equal(0L, await Scalar<long>($"""
            SELECT count(*) FROM cp6_stock_posting_v1.line_effects WHERE tenant_id='{tenant}'
              AND line_key='{missing}' AND effective_utc_ticks IS NOT NULL
            """));
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid='cp6_stock_posting_v1.line_effects'::regclass AND a.grantee IN (0,'{member}'::regrole,'{partial}'::regrole))
            """));
        await Execute($"SET ROLE {member}");
        Assert.Equal(3L, await Scalar<long>($"SELECT count(*) FROM cp6_stock_posting_v1.line_effects WHERE tenant_id='{tenant}' AND effective_utc_ticks IS NOT NULL"));
        await Execute($"""
            INSERT INTO cp6_stock_posting_v1.line_effects(tenant_id,terminal_owner,terminal_id,line_key)
            VALUES('{tenant}','WMS-IN-01','{id}','{missing}')
            """);
        await Execute($"RESET ROLE; REVOKE {group} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_stock_posting_v1.line_effects','SELECT,INSERT')"));
        await Assert.ThrowsAsync<PostgresException>(() => Execute("DELETE FROM cp6_stock_posting_v1.line_effects"));
        Assert.Equal(before, await Scalar<string[]>(fingerprint));
    }
}
