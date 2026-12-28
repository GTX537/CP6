using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class QuoteIssueMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP0441_Migration_preserves_originals_and_direct_grantees()
    {
        const string target = "20261225110000_QuoteIssueAndSourceV1";
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        Assert.Contains(target, installed.Database.GetMigrations());
        var database = await server.CreateIsolatedDatabaseAsync(installed.Database.GetMigrations().TakeWhile(id => id != target).Last());
        await using var db = server.ContextForDatabase(database, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        async Task<object?> Query(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
        await Query("""
            INSERT INTO cp6_main_owner_v1.operations
            (tenant_id,owner,operation_id,actor_id,contract,state,input_bytes,input_sha256,result_bytes,object_ids,audit_json)
            SELECT gen_random_uuid(),'Main.Erp.FormalQuote.v1',gen_random_uuid(),gen_random_uuid(),'QTN-STATE/1',
            'COMMITTED',convert_to(n::text,'UTF8'),encode(sha256(convert_to(n::text,'UTF8')),'hex'),
            convert_to(n::text,'UTF8'),ARRAY[gen_random_uuid()],jsonb_build_object()
            FROM generate_series(1,3) n;
            """);
        const string originals = """
            SELECT array_agg(encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') ORDER BY operation_id)
            FROM cp6_main_owner_v1.operations o
            """;
        var before = (string[])(await Query(originals))!;
        Assert.True(before.Length >= 3);
        var group = "q41_writer_" + Guid.NewGuid().ToString("N");
        var member = "q41_member_" + Guid.NewGuid().ToString("N");
        var reader = "q41_master_" + Guid.NewGuid().ToString("N");
        await Query($"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            CREATE ROLE {reader} NOLOGIN;
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {group},{reader};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {group};
            GRANT SELECT ON public."M_Staff" TO {reader};
            """);
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(before, (string[])(await Query(originals))!);
        Assert.Equal(0L, await Query($"""
            SELECT count(*) FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.relnamespace='cp6_quote_v1'::regnamespace
            AND a.grantee IN (0,'{member}'::regrole,'{reader}'::regrole)
            """));
        Assert.True((bool)(await Query($"""
            SELECT bool_and(has_table_privilege('{member}',oid,'SELECT') AND has_table_privilege('{member}',oid,'INSERT')
                AND NOT has_table_privilege('{reader}',oid,'SELECT') AND NOT has_table_privilege('{member}',oid,'DELETE'))
            FROM pg_class WHERE relnamespace='cp6_quote_v1'::regnamespace AND relkind='r'
            """))!);
        await Query($"REVOKE {group} FROM {member}");
        Assert.False((bool)(await Query($"SELECT has_table_privilege('{member}','cp6_quote_v1.claims','SELECT')"))!);
    }
    [CurrentPermissionPostgresFact]
    public async Task WP0441B_Staging_migration_preserves_every_original_and_direct_acl()
        => await DocumentMigration(false);

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Issue_migration_preserves_precursors_and_never_grants_members_directly()
        => await DocumentMigration(true);

    private async Task DocumentMigration(bool issue)
    {
        const string staging = "20261230110000_QuoteDocumentStagingV1";
        var target = issue ? "20261231110000_QuoteDocumentIssueV1" : staging;
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        Assert.Contains(target, installed.Database.GetMigrations());
        var database = await server.CreateIsolatedDatabaseAsync(issue ? staging : "20261229100000_IpqcObservationV1");
        await using var db = server.ContextForDatabase(database, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        async Task<object?> Query(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
        var group = "stage_writer_" + Guid.NewGuid().ToString("N");
        var member = "stage_member_" + Guid.NewGuid().ToString("N");
        var reader = "stage_reader_" + Guid.NewGuid().ToString("N");
        var master = "stage_master_" + Guid.NewGuid().ToString("N");
        await Query($"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {reader} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            CREATE ROLE {master} NOLOGIN;
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1,cp6_quote_v1 TO {group},{reader},{master};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {group};
            GRANT SELECT ON cp6_main_owner_v1.operations TO {reader};
            GRANT SELECT ON cp6_quote_v1.seals TO {master};
            INSERT INTO cp6_quote_v1.bindings SELECT gen_random_uuid(),gen_random_uuid(),'L',gen_random_uuid(),
                n::text,'INTAKE',gen_random_uuid(),convert_to(n::text,'UTF8') FROM generate_series(1,3) n;
            INSERT INTO cp6_quote_v1.claims SELECT tenant_id,quote_id,legal,'MAIN_INTAKE',gen_random_uuid(),offer,kind
                FROM cp6_quote_v1.bindings;
            INSERT INTO cp6_quote_v1.seals SELECT tenant_id,quote_id,1,repeat('a',64),gen_random_uuid(),creation,original
                FROM cp6_quote_v1.bindings;
            INSERT INTO cp6_quote_v1.controls SELECT tenant_id,quote_id,1,1,'DRAFT',original FROM cp6_quote_v1.seals;
            INSERT INTO cp6_quote_v1.selections SELECT tenant_id,quote_id,1,gen_random_uuid(),original FROM cp6_quote_v1.bindings;
            INSERT INTO cp6_quote_v1.outbox SELECT tenant_id,quote_id,1,'event',1,1,'a','b',original FROM cp6_quote_v1.bindings;
            INSERT INTO cp6_quote_v1.deliveries(tenant_id,event_id) SELECT tenant_id,event_id FROM cp6_quote_v1.outbox;
            """);
        var tables = new List<string> { "bindings", "claims", "selections", "seals", "controls", "outbox", "deliveries" };
        if (issue)
        {
            tables.Add("document_plans");
            await Query("""
                INSERT INTO cp6_quote_v1.document_plans
                SELECT tenant_id,gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),quote_id,
                    1,1,NULL,original,octet_length(original),encode(sha256(original),'hex'),now(),original,'STAGED'
                FROM cp6_quote_v1.seals
                """);
        }
        async Task<string[]> Originals()
        {
            var hashes = new List<string>();
            foreach (var table in tables)
                hashes.AddRange((string[])(await Query($"""
                    SELECT ARRAY(SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex')
                        FROM cp6_quote_v1.{table} o ORDER BY 1)
                    """))!);
            return hashes.ToArray();
        }
        var before = await Originals();
        Assert.Equal(issue ? 24 : 21, before.Length);
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(before, await Originals());
        if (issue)
        {
            Assert.Equal(0L, await Query($"""
                SELECT count(*) FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid='cp6_quote_v1.issued_documents'::regclass AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole)
                """));
            Assert.True((bool)(await Query($"""
                SELECT has_table_privilege('{member}',oid,'SELECT') AND has_table_privilege('{member}',oid,'INSERT')
                    AND NOT has_table_privilege('{member}',oid,'UPDATE,DELETE') AND has_table_privilege('{reader}',oid,'SELECT')
                    AND NOT has_table_privilege('{reader}',oid,'INSERT') AND NOT has_table_privilege('{master}',oid,'SELECT')
                FROM pg_class WHERE oid='cp6_quote_v1.issued_documents'::regclass
                """))!);
            await Query($"REVOKE {group} FROM {member}");
            Assert.False((bool)(await Query($"SELECT has_table_privilege('{member}','cp6_quote_v1.issued_documents','SELECT')"))!);
            return;
        }
        Assert.Equal(0L, await Query($"""
            SELECT count(*) FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid='cp6_quote_v1.document_plans'::regclass AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole)
            """));
        Assert.True((bool)(await Query($"""
            SELECT has_table_privilege('{member}',oid,'SELECT,INSERT') AND has_column_privilege('{member}',oid,'payload','UPDATE')
                AND NOT has_table_privilege('{reader}',oid,'INSERT') AND has_table_privilege('{reader}',oid,'SELECT')
                AND NOT has_table_privilege('{master}',oid,'SELECT') AND NOT has_table_privilege('{member}',oid,'DELETE')
            FROM pg_class WHERE oid='cp6_quote_v1.document_plans'::regclass
            """))!);
        await Query($"REVOKE {group} FROM {member}");
        Assert.False((bool)(await Query($"SELECT has_table_privilege('{member}','cp6_quote_v1.document_plans','SELECT')"))!);
    }
}
