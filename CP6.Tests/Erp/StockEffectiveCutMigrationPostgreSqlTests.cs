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
        var fingerprint = OriginalDigests(tenant);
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

    private static string OriginalDigests(Guid tenant)
    {
        return $"""
            SELECT array_agg(encode(sha256(convert_to(x::text,'UTF8')),'hex') ORDER BY x::text)
            FROM (SELECT to_jsonb(l) x FROM cp6_stock_posting_v1.legs l WHERE tenant_id='{tenant}'
              UNION ALL SELECT to_jsonb(p) FROM cp6_stock_return_v1.plans p WHERE tenant_id='{tenant}'
              UNION ALL SELECT to_jsonb(e) FROM cp6_stock_posting_v1.executions e WHERE tenant_id='{tenant}'
              UNION ALL SELECT to_jsonb(v) FROM cp6_stock_posting_v1.results v WHERE tenant_id='{tenant}'
              UNION ALL SELECT to_jsonb(s) FROM cp6_stock_posting_v1.claim_spends s WHERE tenant_id='{tenant}'
              UNION ALL SELECT to_jsonb(r) FROM cp6_stock_posting_v1.root_legs r WHERE tenant_id='{tenant}') originals
            """;
    }

    [CurrentPermissionPostgresFact]
    public async Task StockEffectiveCut_RW1_inbound_uuid_requires_unique_values_preserving_the_original_leg_key()
    {
        const string first = "abcdef01-2345-4678-9123-abcdef012345";
        const string second = "abcdef02-2345-4678-9123-abcdef012345";
        const string ambiguousLeg = "abcdef03-2345-4678-9123-abcdef012345";
        const string ambiguousInput = "abcdef04-2345-4678-9123-abcdef012345";
        const string invalid = "not-a-uuid";
        var keys = new[] { first.ToUpperInvariant(), Guid.Parse(second).ToString("N"),
            ambiguousLeg, ambiguousLeg.ToUpperInvariant(), ambiguousInput, invalid };
        var inputs = new[] { first, second, ambiguousLeg, ambiguousInput, ambiguousInput.ToUpperInvariant(), invalid };
        await AssertInboundUpgrade(inputs, keys, [keys[0], keys[1]]);
    }

    [CurrentPermissionPostgresFact]
    public async Task VR2_Guid_P_accepted_by_inbound_binding_must_survive_EF_upgrade()
    {
        const string input = "7eaab72b-2eda-4e49-9e33-a79294cc735f";
        var leg = Guid.Parse(input).ToString("P").ToUpperInvariant();
        Assert.True(Guid.TryParse(leg, out var parsed) && parsed == Guid.Parse(input));
        await AssertInboundUpgrade([input], [leg], [leg]);
    }

    [CurrentPermissionPostgresFact]
    public async Task VR2_D_and_P_do_not_prove_a_unique_legacy_line()
    {
        var duplicateLeg = Guid.NewGuid();
        var duplicateInput = Guid.NewGuid();
        await AssertInboundUpgrade(
            [duplicateLeg.ToString(), duplicateInput.ToString(), duplicateInput.ToString("P")],
            [duplicateLeg.ToString(), duplicateLeg.ToString("P"), duplicateInput.ToString()], []);
    }

    [CurrentPermissionPostgresFact]
    public async Task VR2_invalid_DotNet_key_is_not_proof()
    {
        const string invalid = "abcd-ef01-2345-4678-9123-abcd-ef01-2345";
        Assert.False(Guid.TryParse(invalid, out _));
        await AssertInboundUpgrade(
            ["abcdef01-2345-4678-9123-abcdef012345", "abcd-ef02-2345-4678-9123-abcd-ef01-2345"],
            [invalid, "abcdef02-2345-4678-9123-abcdef012345"], []);
    }

    [CurrentPermissionPostgresFact]
    public async Task VR2_inbound_binding_respects_spelling_whitespace_and_manifest_limits()
    {
        var padded = "\u00a0 " + Guid.NewGuid().ToString("B") + "\u3000";
        var paddedInput = "\u2007" + Guid.NewGuid().ToString("P") + "\u202f";
        var canonicalLeg = Guid.Parse(paddedInput).ToString("N");
        const string prefixed = "(+bcdef02-0x45-4678-9123-abcdef012345)";
        const string compact = "{0x1,0x2,0x3,{0x4,0x5,0x6,0x7,0x8,0x9,0xa,0xb}}";
        var mismatched = Guid.NewGuid();
        var wrappedN = Guid.NewGuid();
        var control = Guid.NewGuid();
        var tooLong = Guid.NewGuid();
        var empty = Guid.Empty.ToString();
        await AssertInboundUpgrade(
            [Guid.Parse(padded).ToString(), paddedInput, Guid.Parse(prefixed).ToString(), Guid.Parse(compact).ToString(),
                mismatched.ToString(), wrappedN.ToString(), control.ToString(), tooLong.ToString(), empty],
            [padded, canonicalLeg, prefixed, compact, $"({mismatched}}}", $"{{{wrappedN:N}}}", $"\t{control}",
                new string(' ', 29) + tooLong, empty],
            [padded, canonicalLeg, prefixed, compact]);
    }

    private async Task AssertInboundUpgrade(string[] inputs, string[] keys, string[] expected)
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261213140000_OaConnectorFailureRecoveryV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var plan = Guid.NewGuid();
        var at = DateTimeOffset.UnixEpoch.AddTicks(1);
        var body = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = plan, sourceContract = "STK-QUANTITY-SOURCE/1",
            lines = inputs.Select(lineId => new { line = new { input = new { lineId, occurredAt = at } } })
        });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.executions(tenant_id,producer,execution_key,write_kind,business_digest,
              scope_digest,terminal_owner,terminal_id,result_digest)
            VALUES({tenant},'WMS-IN-01','历史多行收货','POSTING',repeat('a',64),repeat('b',64),'WMS-IN-01',{plan},repeat('c',64));
            INSERT INTO cp6_stock_return_v1.plans(tenant_id,plan_id,work_id,reference,intent_ref,body)
            VALUES({tenant},{plan},gen_random_uuid(),'计划','意图',{body});
            INSERT INTO cp6_stock_posting_v1.legs(tenant_id,terminal_owner,terminal_id,line_key,ordinal,kind,delta,unit_digest,movement_id,body)
            SELECT {tenant},'WMS-IN-01',{plan},k,o,CASE WHEN o=0 THEN 'SOURCE' ELSE 'LOCATION' END,
              2*o-1,repeat('d',64),CASE WHEN o=1 THEN gen_random_uuid() END,convert_to(k,'UTF8')
            FROM unnest({keys}) k CROSS JOIN generate_series(0,1) o
            """);
        var original = await Fingerprint(connection, tenant);
        await db.Database.MigrateAsync();
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT line_key AS "Value" FROM cp6_stock_posting_v1.line_effects
            WHERE tenant_id={tenant} AND terminal_id={plan} AND effective_utc_ticks={at.UtcTicks}
            """).ToArrayAsync();
        Assert.Equal(original, await Fingerprint(connection, tenant));
        Assert.Equal(expected.Order(StringComparer.Ordinal), rows.Order(StringComparer.Ordinal));
        Assert.Equal(expected.Length, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_stock_posting_v1.line_effects WHERE tenant_id={tenant}
            """).SingleAsync());
    }

    internal static async Task<string[]> Fingerprint(NpgsqlConnection connection, Guid tenant)
    {
        await using var command = new NpgsqlCommand(OriginalDigests(tenant), connection);
        return Assert.IsType<string[]>(await command.ExecuteScalarAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task StockEffectiveCut_RW1_reversal_needs_disjoint_conserved_matching_ranges_on_both_legs()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261213140000_OaConnectorFailureRecoveryV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        // 每个案例独立成组。间隙和重叠也保持名义数量，避免只按总量判断。
        string[] cases = ["adjacent", "gap", "overlap", "wrong-root", "wrong-account",
            "inverse-overlap", "unbalanced", "shifted", "different-key"];
        foreach (var scenario in cases)
        {
            var issue = Guid.NewGuid();
            var issued = Guid.NewGuid();
            var corrected = Guid.NewGuid();
            var root = Guid.NewGuid();
            const string line = "abcdef01-2345-4678-9123-abcdef012345";
            var intentKey = scenario == "different-key" ? line.ToUpperInvariant() : line;
            var qty = scenario switch { "overlap" => 1.2m, "unbalanced" or "shifted" => 2m, _ => 1m };
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_stock_posting_v1.executions(tenant_id,producer,execution_key,write_kind,business_digest,
                  scope_digest,terminal_owner,terminal_id,result_digest)
                SELECT {tenant},'模拟领用',op::text,k,repeat('a',64),repeat('b',64),'WMS-STOCK-01',op,repeat('c',64)
                FROM (VALUES ({issue},'POSTING'),({corrected},'CORRECTION_APPLY')) entry(op,k);
                INSERT INTO cp6_stock_posting_v1.results(tenant_id,owner,terminal_id,intent_id,command_id,actor_id,body,original_intent)
                SELECT {tenant},'WMS-STOCK-01',op,gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),'历史终件',convert_to(doc::text,'UTF8')
                FROM (VALUES ({issue},jsonb_build_object('manifest',jsonb_build_object('schema','STK-SOURCE-EXECUTION-1',
                  'occurredAt','2025-01-31T23:59:59Z','parts',jsonb_build_array(jsonb_build_object('clientLineKey',{intentKey}))),
                  'request',jsonb_build_object('occurredAt','2025-01-31T23:59:59Z','data',jsonb_build_object('lines',jsonb_build_array(
                    jsonb_build_object('clientLineKey',{intentKey})))))),
                  ({corrected},jsonb_build_object('claimCorrection',jsonb_build_object(
                    'originalOperation',{issue},'originalMovement',{issued})))) entry(op,doc);
                INSERT INTO cp6_stock_posting_v1.legs(tenant_id,terminal_owner,terminal_id,line_key,ordinal,kind,delta,unit_digest,movement_id,body)
                SELECT {tenant},'WMS-STOCK-01',op,k,o,CASE WHEN o=loc THEN 'LOCATION' ELSE 'CONSUMED' END,
                  (2*o-1)*amount,repeat('d',64),CASE WHEN o=loc THEN m END,convert_to(k,'UTF8')
                FROM (VALUES ({issue},{line},0,{issued},{qty}),({corrected},{scenario},1,gen_random_uuid(),1))
                  entry(op,k,loc,m,amount) CROSS JOIN generate_series(0,1) o
                """);
            for (var ordinal = 0; ordinal < 2; ordinal++)
            {
                (decimal Start, decimal End)[] originals = scenario switch
                {
                    "adjacent" => [(0, 0.5m), (0.5m, 1)],
                    "gap" => [(0, 0.4m), (0.6m, 1.2m)],
                    "overlap" => [(0, 1), (0.8m, 1)],
                    _ => [(0, qty)]
                };
                (decimal Start, decimal End)[] inverses = scenario switch
                {
                    "inverse-overlap" => [(0, 0.6m), (0.4m, 0.8m)],
                    "unbalanced" => [(0, ordinal == 0 ? 0.75m : 1.25m)],
                    "shifted" when ordinal == 1 => [(1, 2)],
                    _ => [(0, 1)]
                };
                var account = new string(ordinal == 0 ? 'a' : 'b', 64);
                foreach (var (start, end) in originals)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO cp6_stock_posting_v1.root_legs VALUES
                          ({tenant},'WMS-STOCK-01',{issue},{line},{ordinal},{root},{start},{end},{account})
                        """);
                var reversedRoot = scenario == "wrong-root" && ordinal == 1 ? Guid.NewGuid() : root;
                var reversedAccount = scenario == "wrong-account" && ordinal == 1 ? new string('c', 64) : account;
                foreach (var (start, end) in inverses)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO cp6_stock_posting_v1.root_legs VALUES
                          ({tenant},'WMS-STOCK-01',{corrected},{scenario},{1-ordinal},{reversedRoot},{start},{end},{reversedAccount})
                        """);
            }
        }
        var original = await Fingerprint(connection, tenant);
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        Assert.Equal(original, await Fingerprint(connection, tenant));
        var proven = await db.Database.SqlQuery<string>($"""
            SELECT line_key AS "Value" FROM cp6_stock_posting_v1.line_effects
            WHERE tenant_id={tenant} AND reverses_id IS NOT NULL AND effective_utc_ticks IS NOT NULL
            """).ToArrayAsync();
        Assert.Equal(new[] { "adjacent" }, proven);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.line_effects
            WHERE tenant_id={tenant} AND reverses_id IS NOT NULL AND line_key NOT IN ('adjacent','different-key')
            """).SingleAsync());
    }
}
