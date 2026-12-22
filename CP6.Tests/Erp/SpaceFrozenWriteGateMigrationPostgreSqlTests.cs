using CP6.Space.Domain;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceFrozen_forward_only_preserves_rows_and_follows_direct_grantees()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261220104600_InventoryMeasurementV1");
        await using var h = await SeedForDatabase(database);
        await using var db = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await db.GetService<IMigrator>().MigrateAsync("20261216030100_SpaceWarehouseFencesV1");
        var (draft, _, _) = await SeedSpaceDesignDraft(db, new(h.Tenant, h.User), Guid.NewGuid());
        Task<string[]> Digests() => db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(m)::text,'UTF8')),'hex') AS "Value" FROM public."Space_Model" m
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(v)::text,'UTF8')),'hex') FROM public."Space_ModelVersion" v
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(f)::text,'UTF8')),'hex') FROM public."Space_FloorRevision" f
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(j)::text,'UTF8')),'hex') FROM public."Space_Job" j
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') FROM cp6_main_owner_v1.operations o
            """).Order().ToArrayAsync();
        var before = await Digests();
        Assert.True(before.Length >= 4);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1302_group;
            CREATE ROLE wp1302_member;
            CREATE ROLE wp1302_read;
            GRANT wp1302_group TO wp1302_member;
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO wp1302_group;
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO wp1302_group;
            GRANT SELECT,UPDATE ON public."Space_ModelVersion" TO wp1302_group;
            GRANT SELECT ON public."Space_Job" TO wp1302_group;
            GRANT SELECT ON public."Space_ModelVersion" TO wp1302_read;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp1302_member;
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO wp1302_member;
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO wp1302_member;
            """);
        await db.Database.MigrateAsync();
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Digests());
        Assert.False(await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS(
              SELECT FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_space_gate_v1'::regnamespace AND a.grantee IN (0,'wp1302_member'::regrole)
              UNION ALL SELECT FROM pg_proc p,LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace='cp6_space_gate_v1'::regnamespace AND a.grantee IN (0,'wp1302_member'::regrole)
              UNION ALL SELECT FROM pg_namespace n,LATERAL aclexplode(n.nspacl) a
                WHERE n.nspname='cp6_space_gate_v1' AND a.grantee IN (0,'wp1302_member'::regrole)
            ) AS "Value"
            """).SingleAsync());
        await db.Database.OpenConnectionAsync();
        try
        {
            const string read = """SELECT count(*)::int AS "Value" FROM cp6_space_gate_v1.bindings""";
            await db.Database.ExecuteSqlRawAsync("SET ROLE wp1302_member");
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>(read).SingleAsync());
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_space_gate_v1.heads SET lock_xact=pg_current_xact_id()
                WHERE tenant_id={h.Tenant} AND version_id={draft.Id}
                """));
            await db.Database.ExecuteSqlRawAsync("RESET ROLE; REVOKE wp1302_group FROM wp1302_member; SET ROLE wp1302_member");
            await Denied();
            await db.Database.ExecuteSqlRawAsync("RESET ROLE; SET ROLE wp1302_read");
            Assert.Equal(2, await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM cp6_space_gate_v1.heads""").SingleAsync());
            await Denied();
            var noJobs = await Assert.ThrowsAsync<PostgresException>(() =>
                db.Database.ExecuteSqlRawAsync("SELECT FROM cp6_space_gate_v1.job_inputs"));
            Assert.Equal("42501", noJobs.SqlState);
            async Task Denied()
            {
                var denied = await Assert.ThrowsAsync<PostgresException>(() => db.Database.SqlQueryRaw<int>(read).SingleAsync());
                Assert.Equal("42501", denied.SqlState);
            }
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("RESET ROLE");
            await db.Database.CloseConnectionAsync();
        }
    }
}
