using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class TelemetryMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP1043_Forward_preserves_legacy_observations_and_direct_acl()
    {
        const string target = "20261220210500_TelemetryV1";
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        var previous = installed.Database.GetMigrations().TakeWhile(m => m != target).Last();
        var isolated = await server.CreateIsolatedDatabaseAsync(previous);
        await using var db = server.ContextForDatabase(isolated, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(isolated);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var writer = "iot_writer_" + suffix;
        var member = "iot_member_" + suffix;
        var master = "iot_master_" + suffix;
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        Task<string[]> Originals() => db.Database.SqlQueryRaw<string>("""
            SELECT md5(to_jsonb(s)::text) AS "Value" FROM public."T_IotSensor" s
            UNION ALL SELECT md5(to_jsonb(r)::text) FROM public."T_IotSensorReading" r ORDER BY 1
            """).ToArrayAsync();
        db.IotSensors.Add(new() { SensorId = "OLD", SensorType = "TEMP", WarehouseCd = "W1", Unit = "C" });
        foreach (var creator in new[] { "sim", "unproven" })
            db.IotSensorReadings.Add(new() { SensorId = "OLD", Value = 8.1m, ReadAt = DateTime.Now, Creator = creator });
        await db.SaveChangesAsync();
        var before = await Originals();
        Assert.Equal(3, before.Length);
        await Execute($"""
            CREATE ROLE {writer} NOLOGIN; CREATE ROLE {master} NOLOGIN; CREATE ROLE {member} LOGIN;
            GRANT {writer} TO {member};
            GRANT SELECT ON public."T_IotSensor" TO {writer},{master};
            GRANT SELECT,INSERT ON public."T_IotSensorReading",cp6_main_owner_v1.operations TO {writer};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO {member};
            """);
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(before, await Originals());
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            WITH grants AS (
              SELECT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_telemetry_v1'::regnamespace
              UNION ALL SELECT a.grantee FROM pg_namespace s CROSS JOIN LATERAL aclexplode(s.nspacl) a
                WHERE s.nspname='cp6_telemetry_v1'
            ) SELECT count(*)::int AS "Value" FROM grants WHERE grantee=0 OR grantee IN
              (SELECT oid FROM pg_roles WHERE rolname IN ({member},{master}))
            """).SingleAsync());
        await Execute($"SET ROLE {member}");
        try
        {
            await Execute("SELECT FROM cp6_telemetry_v1.readings; SELECT FROM cp6_telemetry_v1.alarms");
            Assert.Equal("23502", (await Assert.ThrowsAsync<PostgresException>(() =>
                Execute("INSERT INTO cp6_telemetry_v1.readings DEFAULT VALUES"))).SqlState);
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
                Execute("INSERT INTO cp6_telemetry_v1.profiles DEFAULT VALUES"))).SqlState);
        }
        finally { await Execute("RESET ROLE"); }
        await Execute($"REVOKE {writer} FROM {member}; SET ROLE {member}");
        try
        {
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
                Execute("SELECT FROM cp6_telemetry_v1.readings"))).SqlState);
        }
        finally { await Execute("RESET ROLE"); }
    }
}
