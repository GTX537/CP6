using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task Wp0707_forward_preserves_originals_and_only_direct_business_roles_inherit()
        {
            await using var h = await fixtures.SeedForDatabase(
                await server.CreateIsolatedDatabaseAsync("20261222190000_SpaceBinAdoptionFenceV1"));
            var db = h.Db;
            await db.Database.OpenConnectionAsync();
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var direct = "gr_writer_" + suffix;
            var member = "gr_member_" + suffix;
            var master = "gr_master_" + suffix;
            var tenant = h.Tenant;
            var receipt = Guid.NewGuid();
            await Sql($"""
                CREATE ROLE {direct} NOLOGIN;
                CREATE ROLE {member} NOLOGIN;
                CREATE ROLE {master} NOLOGIN;
                GRANT {direct} TO {member};
                GRANT USAGE ON SCHEMA cp6_pur_gr_v1,cp6_po_v1 TO {direct},{master};
                GRANT SELECT, INSERT ON cp6_pur_gr_v1.facts,cp6_pur_gr_v1.commands,cp6_po_v1.events,cp6_po_v1.commands TO {direct};
                GRANT SELECT ON cp6_po_v1.orders,cp6_po_v1.revisions,cp6_pur_gr_v1.receipts TO {master};
                ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member}, PUBLIC;
                INSERT INTO cp6_pur_gr_v1.facts(tenant_id,root_id,kind,revision,original)
                VALUES ('{tenant}','{receipt}','GRANT',1,convert_to('隔离授权原件','UTF8')),
                       ('{tenant}','{receipt}','RECEIVED',1,convert_to('隔离实收原件','UTF8'));
                """);
            var before = await Originals();
            Assert.Equal(2, before.Length);
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Equal(before, await Originals());
            Assert.True(await db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS(SELECT FROM pg_index WHERE indexrelid='cp6_pur_gr_v1.gr_resume_receipt_events'::regclass
                    AND indrelid='cp6_pur_gr_v1.acceptance_outbox'::regclass AND indisvalid AND indisready) AS "Value"
                """).SingleAsync());
            var tables = new[] { "cp6_pur_gr_v1.quality_inbox", "cp6_pur_gr_v1.acceptance_claims",
                "cp6_pur_gr_v1.acceptance_applications", "cp6_pur_gr_v1.acceptance_commands",
                "cp6_pur_gr_v1.acceptance_outbox", "cp6_po_v1.acceptance_snapshots" };
            foreach (var table in tables)
                Assert.True(await db.Database.SqlQuery<bool>($"""
                    SELECT NOT EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                        WHERE c.oid={table}::regclass AND a.grantee IN (0,{member}::regrole,{master}::regrole))
                    AND has_table_privilege({member},{table},'INSERT') AND has_table_privilege({member},{table},'SELECT')
                    AND NOT has_table_privilege({member},{table},'UPDATE') AS "Value"
                    """).SingleAsync());
            await Sql($"SET ROLE {member}");
            try
            {
                await Sql($"""
                    INSERT INTO cp6_pur_gr_v1.acceptance_claims(tenant_id,receipt_id,epoch,actor_id,expires_at)
                    VALUES ('{tenant}','{receipt}',1,'{h.User}',clock_timestamp())
                    """);
                Assert.Equal(1, await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM cp6_pur_gr_v1.acceptance_claims WHERE tenant_id={tenant}
                    """).SingleAsync());
            }
            finally { await Sql("RESET ROLE"); }
            await Sql($"REVOKE {direct} FROM {member}");
            foreach (var table in tables)
                Assert.False(await db.Database.SqlQuery<bool>($"""
                    SELECT has_table_privilege({member},{table},'INSERT,SELECT') AS "Value"
                    """).SingleAsync());

            Task<string[]> Originals() => db.Database.SqlQuery<string>($"""
                SELECT kind||encode(sha256(original),'hex') AS "Value" FROM cp6_pur_gr_v1.facts
                WHERE tenant_id={tenant} AND root_id={receipt} ORDER BY kind
                """).ToArrayAsync();
            async Task Sql(string statement)
            {
                await using var command = new NpgsqlCommand(statement, connection);
                await command.ExecuteNonQueryAsync();
            }
        }
    }
}
