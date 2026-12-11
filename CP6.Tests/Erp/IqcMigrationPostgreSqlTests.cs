using CP6.Tests.Platform;
using CP6.Entity.DomainModels.Wms;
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
        public async Task Wp0903_R6_B1_migration_counts_original_tables_once_per_privilege()
        {
            await using var h = await fixtures.SeedForDatabase(
                await server.CreateIsolatedDatabaseAsync("20261210090000_PurchaseRequestReceiptAdmissionV1"));
            var db = h.Db;
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var grantor1 = "wp0903_grantor1_" + suffix;
            var grantor2 = "wp0903_grantor2_" + suffix;
            var missingJournal = "wp0903_missing_journal_" + suffix;
            var readOnly = "wp0903_read_only_" + suffix;
            var complete = "wp0903_complete_" + suffix;
            var member = "wp0903_pure_member_" + suffix;
            await db.Database.OpenConnectionAsync();
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using (var setup = new NpgsqlCommand($"""
                CREATE ROLE {grantor1} NOLOGIN;
                CREATE ROLE {grantor2} NOLOGIN;
                CREATE ROLE {missingJournal} NOLOGIN;
                CREATE ROLE {readOnly} NOLOGIN;
                CREATE ROLE {complete} NOLOGIN;
                CREATE ROLE {member} NOLOGIN;
                GRANT {complete} TO {member};
                GRANT USAGE ON SCHEMA public, cp6_main_owner_v1 TO {missingJournal}, {readOnly}, {complete};
                GRANT SELECT, INSERT ON public."T_QcInspection" TO {grantor1}, {grantor2} WITH GRANT OPTION;
                SET ROLE {grantor1};
                GRANT SELECT ON public."T_QcInspection" TO {missingJournal}, {complete};
                GRANT INSERT ON public."T_QcInspection" TO {readOnly}, {complete};
                RESET ROLE;
                SET ROLE {grantor2};
                GRANT SELECT ON public."T_QcInspection" TO {missingJournal};
                GRANT INSERT ON public."T_QcInspection" TO {readOnly};
                RESET ROLE;
                GRANT SELECT ON public."T_QcInspectionItem" TO {missingJournal};
                GRANT SELECT ON public."T_QcInspection", public."T_QcInspectionItem", cp6_main_owner_v1.operations TO {readOnly}, {complete};
                GRANT INSERT ON public."T_QcInspectionItem" TO {readOnly}, {complete};
                GRANT INSERT ON cp6_main_owner_v1.operations TO {complete};
                """, connection))
                await setup.ExecuteNonQueryAsync();

            Assert.False(await Has(missingJournal, "cp6_main_owner_v1.operations", "SELECT"));
            Assert.False(await Has(readOnly, "cp6_main_owner_v1.operations", "INSERT"));
            await db.GetService<IMigrator>().MigrateAsync();

            foreach (var table in new[] { "cp6_wms_iqc_v1.tasks", "cp6_wms_iqc_v1.observation_events" })
            {
                var missingSelect = await Has(missingJournal, table, "SELECT");
                var readOnlyInsert = await Has(readOnly, table, "INSERT");
                var completeSelect = await Has(complete, table, "SELECT");
                var completeInsert = await Has(complete, table, "INSERT");
                output.WriteLine($"{table}：缺结果日志 SELECT={missingSelect}，仅完整读取 INSERT={readOnlyInsert}，完整角色 SELECT={completeSelect}、INSERT={completeInsert}。");
            }
            foreach (var table in new[] { "cp6_wms_iqc_v1.tasks", "cp6_wms_iqc_v1.observation_events" })
            {
                Assert.False(await Has(missingJournal, table, "SELECT"));
                Assert.True(await Has(readOnly, table, "SELECT"));
                Assert.False(await Has(readOnly, table, "INSERT"));
                Assert.True(await Has(complete, table, "SELECT"));
                Assert.True(await Has(complete, table, "INSERT"));
                Assert.True(await Has(member, table, "SELECT"));
                Assert.True(await db.Database.SqlQuery<bool>($"""
                    SELECT NOT EXISTS(
                      SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                      WHERE c.oid={table}::regclass AND a.grantee IN (0, {member}::regrole)) AS "Value"
                    """).SingleAsync());
            }
            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT NOT EXISTS(
                  SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                  WHERE n.nspname='cp6_wms_iqc_v1' AND a.grantee IN (0, {member}::regrole)) AS "Value"
                """).SingleAsync());

            Task<bool> Has(string role, string table, string privilege) => db.Database.SqlQuery<bool>($"""
                SELECT has_table_privilege({role}, {table}, {privilege}) AS "Value"
                """).SingleAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0903_Iqc_forward_acl_follows_direct_business_original_grants()
        {
            await using var h = await fixtures.SeedForDatabase(
                await server.CreateIsolatedDatabaseAsync("20261210090000_PurchaseRequestReceiptAdmissionV1"));
            var db = h.Db;
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var direct = "wp0903_iqc_" + suffix;
            var member = "wp0903_member_" + suffix;
            var versions = "wp0903_versions_" + suffix;
            const string schema = "cp6_wms_iqc_v1";
            await db.Database.OpenConnectionAsync();
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            db.QcInspections.Add(new QcInspection { InspectionNo = "SIM-WP0903-LEGACY", Remarks = "隔离迁移原件" });
            await db.SaveChangesAsync();
            var oldAuthority = await OriginalPermissions();
            await Sql($"""
                CREATE ROLE {direct} NOLOGIN;
                CREATE ROLE {member} NOLOGIN;
                CREATE ROLE {versions} NOLOGIN;
                GRANT {direct} TO {member};
                GRANT USAGE ON SCHEMA public,cp6_main_owner_v1 TO {direct};
                GRANT USAGE ON SCHEMA public TO {versions};
                GRANT SELECT,INSERT ON public."T_QcInspection",public."T_QcInspectionItem",cp6_main_owner_v1.operations TO {direct};
                GRANT SELECT ON public."T_QcInspection" TO {versions};
                ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
                """);
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Equal(oldAuthority, await OriginalPermissions());

            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT NOT EXISTS(
                  SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                  CROSS JOIN LATERAL aclexplode(c.relacl) a
                  LEFT JOIN pg_roles r ON r.oid=a.grantee WHERE n.nspname={schema}
                    AND (a.grantee=0 OR r.rolname={member} OR r.rolname={versions}))
                  AND NOT EXISTS(
                    SELECT FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
                    CROSS JOIN LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
                    LEFT JOIN pg_roles r ON r.oid=a.grantee WHERE n.nspname={schema}
                      AND (a.grantee=0 OR r.rolname={member} OR r.rolname={versions}))
                  AND has_table_privilege({member},'cp6_wms_iqc_v1.tasks','SELECT')
                  AND has_table_privilege({member},'cp6_wms_iqc_v1.tasks','INSERT')
                  AND NOT has_table_privilege({member},'cp6_wms_iqc_v1.tasks','UPDATE')
                  AND NOT has_table_privilege({versions},'cp6_wms_iqc_v1.observation_events','SELECT') AS "Value"
                """).SingleAsync());
            await Sql($"SET ROLE {member}");
            try
            {
                var id = Guid.NewGuid();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_wms_iqc_v1.tasks(tenant_id,environment_id,id,receipt_id,part_id,cycle,actor_id,body,digest)
                    VALUES ({h.Tenant},{ScopeEnvironment},{id},{Guid.NewGuid()},{Guid.NewGuid()},1,{h.User},convert_to('隔离迁移探针','UTF8'),repeat('a',64))
                    """);
                Assert.Equal(id, await db.Database.SqlQuery<Guid>($"""
                    SELECT id AS "Value" FROM cp6_wms_iqc_v1.tasks WHERE tenant_id={h.Tenant} AND id={id}
                    """).SingleAsync());
            }
            finally { await Sql("RESET ROLE"); }
            await Sql($"REVOKE {direct} FROM {member}");
            await Sql($"SET ROLE {member}");
            try
            {
                var revoked = await Assert.ThrowsAsync<PostgresException>(() => Sql("SELECT FROM cp6_wms_iqc_v1.tasks"));
                Assert.Equal("42501", revoked.SqlState);
            }
            finally { await Sql("RESET ROLE"); }
            var immutable = await Assert.ThrowsAsync<PostgresException>(() => Sql("UPDATE cp6_wms_iqc_v1.tasks SET cycle=2"));
            Assert.Equal("IQC_ORIGINAL_IMMUTABLE", immutable.MessageText);

            Task<string> OriginalPermissions() => db.Database.SqlQuery<string>($"""
                SELECT md5(row_to_json(s)::text) AS "Value"
                FROM public."T_QcInspection" s WHERE s."InspectionNo"='SIM-WP0903-LEGACY'
                """).SingleAsync();

            async Task Sql(string statement)
            {
                await using var command = new NpgsqlCommand(statement, connection);
                await command.ExecuteNonQueryAsync();
            }
        }
    }
}
