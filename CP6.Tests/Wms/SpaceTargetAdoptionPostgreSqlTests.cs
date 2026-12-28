using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1050_forward_preserves_each_original_and_only_direct_owner_groups_can_append()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261222190000_SpaceBinAdoptionFenceV1");
        await using var h = await SeedForDatabase(database);
        var pair = await DirectoryPair(h);
        await BindDirectory(h, pair);
        await WriteDirectory(h, pair);
        async Task<string[]> Originals() => await h.Db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(r::text,'UTF8')),'hex') AS "Value" FROM (
              SELECT to_jsonb(o) r FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant}
              UNION ALL SELECT to_jsonb(d) FROM cp6_wms_space_target_v1.definitions d WHERE tenant_id={h.Tenant}
              UNION ALL SELECT to_jsonb(c) FROM cp6_wms_space_target_v1.prechecks c WHERE tenant_id={h.Tenant}
              UNION ALL SELECT to_jsonb(s) FROM cp6_space_bin_v1.sources s WHERE tenant_id={h.Tenant}
              UNION ALL SELECT to_jsonb(p) FROM cp6_space_bin_v1.protections p WHERE tenant_id={h.Tenant}
              UNION ALL SELECT to_jsonb(m) FROM cp6_space_bin_v1.members m WHERE tenant_id={h.Tenant}
              UNION ALL SELECT to_jsonb(b) FROM public."T_WmsBin" b WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT to_jsonb(l) FROM public."T_Location" l WHERE "TenantId"={h.Tenant}) originals
            """).Order().ToArrayAsync();
        var before = await Originals();
        Assert.NotEmpty(before);
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1050_owner;
            CREATE ROLE wp1050_member;
            CREATE ROLE wp1050_catalogue;
            GRANT wp1050_owner TO wp1050_member;
            GRANT USAGE ON SCHEMA cp6_wms_space_target_v1 TO wp1050_owner,wp1050_catalogue;
            GRANT SELECT ON cp6_wms_space_target_v1.definitions TO wp1050_catalogue;
            GRANT USAGE ON SCHEMA cp6_main_owner_v1,cp6_space_bin_v1 TO wp1050_owner;
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations,cp6_wms_space_target_v1.prechecks,
              cp6_space_bin_v1.sources TO wp1050_owner;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp1050_member;
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO wp1050_member;
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO wp1050_member;
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Originals());
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_wms_adoption_v1.decisions') IS NOT NULL AS "Value"
            """).SingleAsync(), "缺少整组决定和原回执");
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            WITH grants AS (
              SELECT a.grantee FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
              WHERE n.oid='cp6_wms_adoption_v1'::regnamespace
              UNION ALL SELECT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.relnamespace='cp6_wms_adoption_v1'::regnamespace
              UNION ALL SELECT a.grantee FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
              WHERE p.pronamespace='cp6_wms_adoption_v1'::regnamespace)
            SELECT count(*)::int AS "Value" FROM grants WHERE grantee IN
              (0,'wp1050_member'::regrole::oid,'wp1050_catalogue'::regrole::oid)
            """).SingleAsync());
        await h.Db.Database.OpenConnectionAsync();
        try
        {
            await h.Db.Database.ExecuteSqlRawAsync("""
                SET ROLE wp1050_member;
                INSERT INTO cp6_wms_adoption_v1.intakes(tenant_id,warehouse_id,canonical_id,slot,body,digest)
                SELECT gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),repeat('1',64),b,encode(sha256(b),'hex')
                FROM (SELECT convert_to('SIMULATED','UTF8') b) item;
                """);
            const string count = """SELECT count(*)::int AS "Value" FROM cp6_wms_adoption_v1.intakes""";
            Assert.Equal(1, await h.Db.Database.SqlQueryRaw<int>(count).SingleAsync());
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE; REVOKE wp1050_owner FROM wp1050_member; SET ROLE wp1050_member");
            var denied = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.SqlQueryRaw<int>(count).SingleAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE");
            await h.Db.Database.CloseConnectionAsync();
        }
    }
}
