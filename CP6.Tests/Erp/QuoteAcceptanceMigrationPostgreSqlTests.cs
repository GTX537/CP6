using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class QuoteAcceptanceMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public Task WP0411A2_Migration_preserves_history_and_intersects_direct_grants() => VerifyMigration(false);

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Migration_preserves_each_original_and_grants_only_direct_writers() => VerifyMigration(true);

    [CurrentPermissionPostgresFact]
    public Task WP0411C2_Correction_migration_preserves_history_cuts_and_ACL() => VerifyMigration(true, true);

    [CurrentPermissionPostgresFact]
    public Task WP0412B1_Migration_preserves_originals_and_intersects_direct_grants() => VerifyMigration(true, true, true);

    private async Task VerifyMigration(bool stop, bool correction = false, bool allocation = false)
    {
        const string target = "20270106110000_QuoteAcceptanceFactV1";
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
        var writer = "qa_write_" + Guid.NewGuid().ToString("N");
        var member = "qa_member_" + Guid.NewGuid().ToString("N");
        var reader = "qa_read_" + Guid.NewGuid().ToString("N");
        var partial = "qa_partial_" + Guid.NewGuid().ToString("N");
        await Query($"""
            CREATE ROLE {writer} NOLOGIN;
            CREATE ROLE {reader} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            CREATE ROLE {partial} NOLOGIN;
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1,cp6_quote_v1,main_bp TO {writer},{reader},{partial};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations,cp6_quote_v1.controls,main_bp.use_receipts TO {writer};
            GRANT SELECT ON cp6_quote_v1.issued_documents TO {writer};
            GRANT SELECT ON cp6_main_owner_v1.operations,cp6_quote_v1.controls,cp6_quote_v1.issued_documents,main_bp.use_receipts TO {reader};
            GRANT SELECT,INSERT ON cp6_quote_v1.controls,cp6_main_owner_v1.operations TO {partial};
            ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_quote_v1 GRANT SELECT,UPDATE ON TABLES TO {partial};

            INSERT INTO cp6_quote_v1.bindings SELECT gen_random_uuid(),gen_random_uuid(),'L',gen_random_uuid(),
                n::text,'INTAKE',gen_random_uuid(),convert_to(n::text,'UTF8') FROM generate_series(1,3) n;
            INSERT INTO cp6_quote_v1.claims SELECT tenant_id,quote_id,legal,'MAIN_INTAKE',gen_random_uuid(),offer,kind
                FROM cp6_quote_v1.bindings;
            INSERT INTO cp6_quote_v1.seals SELECT tenant_id,quote_id,1,repeat('a',64),gen_random_uuid(),creation,original
                FROM cp6_quote_v1.bindings;
            INSERT INTO cp6_quote_v1.controls SELECT tenant_id,quote_id,1,1,'DRAFT',original FROM cp6_quote_v1.seals;
            INSERT INTO cp6_quote_v1.controls SELECT tenant_id,quote_id,1,2,'ISSUED',original FROM cp6_quote_v1.seals;
            INSERT INTO cp6_quote_v1.selections SELECT tenant_id,quote_id,1,gen_random_uuid(),original FROM cp6_quote_v1.bindings;
            INSERT INTO cp6_quote_v1.outbox SELECT tenant_id,quote_id,1,'event',1,1,'a','b',original FROM cp6_quote_v1.bindings;
            INSERT INTO cp6_quote_v1.deliveries(tenant_id,event_id) SELECT tenant_id,event_id FROM cp6_quote_v1.outbox;
            INSERT INTO cp6_quote_v1.document_plans
                SELECT tenant_id,gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),quote_id,
                    1,1,NULL,original,octet_length(original),encode(sha256(original),'hex'),now(),original,'REFERENCED'
                FROM cp6_quote_v1.seals;
            INSERT INTO cp6_quote_v1.issued_documents
                SELECT tenant_id,environment_id,actor_id,gen_random_uuid(),quote_id,1,2,gen_random_uuid(),plan_id,
                    gen_random_uuid(),original,payload FROM cp6_quote_v1.document_plans;
            INSERT INTO cp6_main_owner_v1.operations
                (tenant_id,owner,operation_id,actor_id,contract,state,input_bytes,input_sha256,result_bytes,object_ids,audit_json)
                SELECT tenant_id,'Main.Erp.QuoteIssue.v1',command_key,actor_id,'QTN-ISSUE/1','COMMITTED',
                    original,encode(sha256(original),'hex'),original,ARRAY[quote_id],jsonb_build_object()
                FROM cp6_quote_v1.issued_documents;
            """);
        var includeAcceptance = false;
        var includeCorrection = false;
        async Task<string[]> Originals()
        {
            var hashes = new List<string>();
            foreach (var name in new[] { "bindings", "claims", "selections", "seals", "controls", "outbox",
                "deliveries", "document_plans", "issued_documents", "operations" }.Concat(includeAcceptance
                    ? new[] { "acceptance_plans", "customer_decisions", "acceptance_facts", "active_acceptances" } : [])
                    .Concat(includeCorrection ? new[] { "correction_plans" } : []))
            {
                var schema = name == "operations" ? "cp6_main_owner_v1" : "cp6_quote_v1";
                var values = (string[])(await Query($"""
                    SELECT ARRAY(SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex')
                        FROM {schema}.{name} o ORDER BY 1)
                    """))!;
                Assert.True(values.Length >= 3);
                hashes.AddRange(values);
            }
            return hashes.ToArray();
        }
        var before = await Originals();
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(before, await Originals());
        if (stop)
        {
            const string next = "20270107100000_QuoteDecisionStopV1";
            Assert.Contains(next, installed.Database.GetMigrations());
            await Query("""
                INSERT INTO cp6_quote_v1.controls SELECT tenant_id,quote_id,1,3,'ACCEPTED',original FROM cp6_quote_v1.seals;
                INSERT INTO cp6_quote_v1.acceptance_plans
                  SELECT tenant_id,environment_id,actor_id,gen_random_uuid(),quote_id,1,document_id,gen_random_uuid(),now(),original
                  FROM cp6_quote_v1.issued_documents;
                INSERT INTO cp6_quote_v1.customer_decisions
                  SELECT tenant_id,actor_id,gen_random_uuid(),gen_random_uuid(),quote_id,1,3,plan_id,evidence_id,
                    gen_random_uuid(),'ACCEPT',original FROM cp6_quote_v1.acceptance_plans;
                INSERT INTO cp6_quote_v1.acceptance_facts
                  SELECT tenant_id,quote_id,1,decision_id,1,'PROVEN',original FROM cp6_quote_v1.customer_decisions;
                INSERT INTO cp6_quote_v1.active_acceptances
                  SELECT tenant_id,quote_id,1,decision_id,1 FROM cp6_quote_v1.customer_decisions;
                """);
            includeAcceptance = true;
            before = await Originals();
            await db.GetService<IMigrator>().MigrateAsync(next);
            Assert.Equal(before, await Originals());
            Assert.True((bool)(await Query($"""
                SELECT has_table_privilege('{member}','cp6_quote_v1.active_acceptances','DELETE')
                   AND NOT has_table_privilege('{reader}','cp6_quote_v1.active_acceptances','DELETE')
                   AND NOT has_table_privilege('{partial}','cp6_quote_v1.active_acceptances','DELETE')
                """))!);
        }
        var tables = new List<string> { "acceptance_plans", "customer_decisions", "acceptance_facts", "active_acceptances" };
        if (correction)
        {
            const string current = "20270108100000_QuoteAcceptanceCorrectionV1";
            Assert.Contains(current, installed.Database.GetMigrations());
            before = await Originals();
            await db.GetService<IMigrator>().MigrateAsync(current);
            Assert.Equal(before, await Originals());
            tables.Add("correction_plans");
            await Query("""
                INSERT INTO cp6_quote_v1.correction_plans
                  (tenant_id,quote_id,version_no,decision_id,actor_id,plan_id,kind,knowledge,held,original)
                SELECT tenant_id,quote_id,version_no,decision_id,actor_id,gen_random_uuid(),'CORRECTION_READ','UNPROVEN',false,original
                FROM cp6_quote_v1.customer_decisions
                """);
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Query("""
                INSERT INTO cp6_quote_v1.correction_plans
                  (tenant_id,quote_id,version_no,decision_id,actor_id,plan_id,kind,knowledge,held,original)
                SELECT tenant_id,quote_id,version_no,decision_id,actor_id,gen_random_uuid(),'CORRECTION_READ','PROVEN',false,original
                FROM cp6_quote_v1.customer_decisions
                """));
            Assert.Equal("23514", error.SqlState);
        }
        if (allocation)
        {
            includeCorrection = true;
            const string ledger = "20270117100000_QuoteAllocationLedgerV1";
            var migrations = installed.Database.GetMigrations().ToArray();
            Assert.Contains(ledger, migrations);
            await db.GetService<IMigrator>().MigrateAsync(migrations.TakeWhile(id => id != ledger).Last());
            await Query($"""
                GRANT SELECT,INSERT ON cp6_quote_v1.seals,cp6_quote_v1.acceptance_plans TO {writer};
                GRANT SELECT ON cp6_quote_v1.seals TO {reader},{partial};
                ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_quote_v1 GRANT ALL ON TABLES TO PUBLIC,{partial};
                """);
            before = await Originals();
            await db.GetService<IMigrator>().MigrateAsync(ledger);
            Assert.Equal(before, await Originals());
            var ledgerTables = new[] { "order_intents", "order_intent_revisions", "order_previews",
                "allocation_sets", "allocations", "allocation_ranges", "allocation_releases" };
            foreach (var name in ledgerTables)
            {
                var table = "cp6_quote_v1." + name;
                Assert.Equal(0L, await Query($"SELECT count(*) FROM {table}"));
                Assert.Equal(0L, await Query($"""
                    SELECT count(*) FROM pg_attribute c CROSS JOIN LATERAL aclexplode(c.attacl) a
                    WHERE c.attrelid='{table}'::regclass
                    """));
                if (name != "allocation_releases") tables.Add(name);
                else
                {
                    Assert.True((bool)(await Query($"""
                        SELECT has_table_privilege('{reader}','{table}','SELECT')
                           AND NOT has_table_privilege('{member}','{table}','INSERT,UPDATE,DELETE,TRUNCATE')
                           AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                              WHERE c.oid='{table}'::regclass AND a.grantee IN (0,'{member}'::regrole,'{partial}'::regrole))
                        """))!);
                }
            }
            var broken = await Assert.ThrowsAsync<PostgresException>(() => Query("""
                INSERT INTO cp6_quote_v1.order_intents
                  (tenant_id,quote_id,environment_id,version_no,decision_id,intent_id,client_ref,document_id)
                SELECT gen_random_uuid(),quote_id,environment_id,version_no,decision_id,gen_random_uuid(),repeat('a',64),document_id
                FROM cp6_quote_v1.customer_decisions JOIN cp6_quote_v1.issued_documents USING(tenant_id,quote_id,version_no)
                """));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, broken.SqlState);
        }
        foreach (var name in tables)
        {
            var table = "cp6_quote_v1." + name;
            Assert.False((bool)(await Query($"SELECT has_table_privilege('{partial}','{table}','SELECT,UPDATE')"))!);
            Assert.Equal(0L, await Query($"""
                SELECT count(*) FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid='{table}'::regclass AND a.grantee IN (0,'{member}'::regrole,'{partial}'::regrole)
                """));
            Assert.True((bool)(await Query($"""
                SELECT has_table_privilege('{member}','{table}','SELECT') AND has_table_privilege('{member}','{table}','INSERT')
                    AND NOT has_table_privilege('{member}','{table}','{(stop && name == "active_acceptances" ? "UPDATE,TRUNCATE" : "UPDATE,DELETE,TRUNCATE")}')
                    AND has_table_privilege('{reader}','{table}','SELECT')
                    AND NOT has_table_privilege('{reader}','{table}','INSERT,UPDATE,DELETE')
                    AND NOT has_table_privilege('{partial}','{table}','SELECT,INSERT')
                """))!);
        }
        await Query($"REVOKE {writer} FROM {member}");
        if (allocation)
            foreach (var table in tables)
                Assert.False((bool)(await Query($"SELECT has_table_privilege('{member}','cp6_quote_v1.{table}','SELECT,INSERT')"))!);
        Assert.False((bool)(await Query($"SELECT has_table_privilege('{member}','cp6_quote_v1.active_acceptances','DELETE')"))!);
        Assert.False((bool)(await Query($"SELECT has_table_privilege('{member}','cp6_quote_v1.customer_decisions','SELECT,INSERT')"))!);
    }
}
