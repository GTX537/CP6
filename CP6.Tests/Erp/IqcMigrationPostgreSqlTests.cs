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
