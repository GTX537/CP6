using System.Data;
using System.Net;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0904_H3_two_participants_share_task_lock_and_reacquire_after_savepoint()
    {
        var sql = new QapLockCommands();
        await using var h = await SeedPolicy(sql);
        await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var part = Guid.NewGuid();
        var address = $"cp6-iqc/{h.Tenant:D}/{ScopeEnvironment:D}/{part:D}";
        var first = new IqcInspectionStoreV1(h.Db, ScopeEnvironment);
        var second = new IqcInspectionStoreV1(h.Db, ScopeEnvironment);
        await tx.CreateSavepointAsync("before_iqc");
        await first.HoldTask(part, default);
        await second.HoldTask(part, default);
        Assert.Equal(1, sql.Roots[address]);
        await tx.RollbackToSavepointAsync("before_iqc");
        await second.HoldTask(part, default);
        await first.HoldTask(part, default);
        Assert.Equal(2, sql.Roots[address]);
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0904_H2_Main_http_hides_unknown_task_and_closed_command_fields()
    {
        await using var h = await Seed();
        await EngineeringAction(h, "wms-qc-inspection", "query");
        var settings = new Dictionary<string, string>(IamUserAssignmentsPostgreSqlTests.IdentityEnvironment(h.Tenant))
        {
            ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(),
            ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D")
        };
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings);
        var cookies = await Login(host, h);
        var path = $"/api/wms/qc-inspection/purchase/v1/tasks/{Guid.NewGuid():D}/disposition";
        using var queried = await host.Send(OperationsRequest(cookies, HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.NotFound, queried.StatusCode);
        Assert.Equal("{\"code\":\"NOT_FOUND_OR_NOT_VISIBLE\"}", await queried.Content.ReadAsStringAsync());
        using var request = OperationsRequest(cookies, HttpMethod.Post, path + "/packets", new { tenant = h.Tenant });
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var invalid = await host.Send(request);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("{\"code\":\"IQC_REQUEST_INVALID\"}", await invalid.Content.ReadAsStringAsync());
    }

    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task Wp0904_migration_grants_direct_business_groups_only_and_preserves_originals()
        {
            await using var h = await fixtures.SeedForDatabase(
                await server.CreateIsolatedDatabaseAsync("20261213140000_OaConnectorFailureRecoveryV1"));
            var db = h.Db;
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var writer = "iqc_writer_" + suffix;
            var member = "iqc_member_" + suffix;
            var reader = "iqc_plan_" + suffix;
            await db.Database.OpenConnectionAsync();
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using (var setup = new NpgsqlCommand($"""
                CREATE ROLE {writer} NOLOGIN;
                CREATE ROLE {reader} NOLOGIN;
                CREATE ROLE {member} LOGIN;
                GRANT {writer} TO {member};
                GRANT USAGE ON SCHEMA cp6_wms_iqc_v1 TO {writer},{reader};
                GRANT SELECT,INSERT ON cp6_wms_iqc_v1.tasks,cp6_wms_iqc_v1.observation_events TO {writer};
                GRANT SELECT ON cp6_wms_iqc_v1.tasks TO {reader};
                ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO PUBLIC,{member};
                """, connection))
                await setup.ExecuteNonQueryAsync();
            var id = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_wms_iqc_v1.tasks(tenant_id,environment_id,id,receipt_id,part_id,cycle,actor_id,body,digest)
                VALUES ({h.Tenant},{ScopeEnvironment},{id},{Guid.NewGuid()},{Guid.NewGuid()},1,{h.User},
                  {new byte[] { 42 }},{new string('a', 64)})
                """);
            var before = await Originals();
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Equal(before, await Originals());
            foreach (var table in new[] { "dispositions", "deliveries", "effect_uses", "impacts" })
            {
                var relation = "cp6_wms_iqc_v1." + table;
                Assert.True(await db.Database.SqlQuery<bool>($"SELECT to_regclass({relation}) IS NOT NULL AS \"Value\"").SingleAsync(), relation);
                Assert.Equal(0, await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    WHERE c.oid=to_regclass({relation}) AND (a.grantee=0 OR a.grantee=to_regrole({member}))
                    """).SingleAsync());
                Assert.False(await Can(reader, relation, "SELECT"));
                Assert.True(await Can(member, relation, "INSERT"));
                Assert.True(await Can(member, relation, "SELECT"));
                Assert.False(await Can(member, relation, "UPDATE"));
                Assert.False(await Can(member, relation, "DELETE"));
            }
            await using (var enter = new NpgsqlCommand($"SET ROLE {member}", connection))
                await enter.ExecuteNonQueryAsync();
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_wms_iqc_v1.dispositions
                      (tenant_id,environment_id,task_id,revision,id,actor_id,state,body,digest)
                    VALUES ({h.Tenant},{ScopeEnvironment},{id},1,{Guid.NewGuid()},{h.User},'FROZEN',
                      {new byte[] { 17 }},{new string('b', 64)})
                    """);
                Assert.Equal(1, await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.dispositions WHERE task_id={id}
                    """).SingleAsync());
            }
            finally { await db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
            await using var revoke = new NpgsqlCommand($"REVOKE {writer} FROM {member}", connection);
            await revoke.ExecuteNonQueryAsync();
            Assert.False(await Can(member, "cp6_wms_iqc_v1.dispositions", "SELECT"));
            await using (var enter = new NpgsqlCommand($"SET ROLE {member}", connection))
                await enter.ExecuteNonQueryAsync();
            try
            {
                await using var read = new NpgsqlCommand("SELECT FROM cp6_wms_iqc_v1.dispositions", connection);
                var denied = await Assert.ThrowsAsync<PostgresException>(() => read.ExecuteNonQueryAsync());
                Assert.Equal("42501", denied.SqlState);
            }
            finally { await db.Database.ExecuteSqlRawAsync("RESET ROLE"); }

            Task<bool> Can(string role, string table, string verb) => db.Database.SqlQuery<bool>(
                $"SELECT has_table_privilege({role},{table},{verb}) AS \"Value\"").SingleAsync();
            Task<string[]> Originals() => db.Database.SqlQuery<string>($"""
                SELECT md5(to_jsonb(t)::text) AS "Value" FROM cp6_wms_iqc_v1.tasks t WHERE tenant_id={h.Tenant}
                ORDER BY id
                """).ToArrayAsync();
        }
    }
}
