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
    public async Task Kind58_forward_originals_direct_acl_group_use_and_revocation()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261223140000_ReportAnalyticsActionsV1");
        var hook = new StartWriteHook();
        await using var h = await SeedForDatabase(database, [hook]);
        CP6.WebApi.Seed.WmsPermissionSeed.EnsureSeeded(h.Db);
        h.Db.ChangeTracker.Clear();
        Assert.Equal(2, await h.Db.Sys_MenuActions.CountAsync(a => a.MenuId == 402
            && (a.ActionCode == "kind-register" || a.ActionCode == "kind-revoke")));
        Assert.False(await h.Db.Sys_RoleActions.AnyAsync(a => a.MenuId == 402
            && (a.ActionCode == "kind-register" || a.ActionCode == "kind-revoke")));
        var f = await KindSeed(h);
        await GrantLocationRule(h);
        await Rules(h).CreateAsync(f.A.LocationId, new LocationRuleCreateV1(Guid.NewGuid(), RuleDraft("17.00000001")));
        var control = await Controls(h).ReadAsync(f.B.LocationId);
        await Controls(h).BlockAsync(f.B.LocationId, control.Etag, Block());
        async Task<string[]> Originals() => await h.Db.Database.SqlQuery<string>($"""
            SELECT src || '/' || encode(sha256(convert_to(r::text,'UTF8')),'hex') AS "Value" FROM (
              SELECT 'operation' src,to_jsonb(o) r FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'warehouse',to_jsonb(w) FROM public."T_Warehouse" w WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT 'location',to_jsonb(l) FROM public."T_Location" l WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT 'site',to_jsonb(s) FROM public."Space_Site" s WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT 'control',to_jsonb(c) FROM cp6_location_control_v1.controls c WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'event',to_jsonb(e) FROM cp6_location_control_v1.events e WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'hierarchy',to_jsonb(v) FROM cp6_location_hierarchy_v1.versions v WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'head',to_jsonb(p) FROM cp6_location_hierarchy_v1.heads p WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'rule',to_jsonb(r) FROM cp6_location_rule_v1.proposals r WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'selector',to_jsonb(s) FROM cp6_location_rule_v1.selectors s WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'rule-version',to_jsonb(v) FROM cp6_location_rule_v1.versions v WHERE tenant_id={h.Tenant}
            ) originals
            """).Order().ToArrayAsync();
        var before = await Originals();
        foreach (var source in new[] { "event/", "control/", "rule/", "selector/", "rule-version/", "location/", "operation/" })
            Assert.Contains(before, r => r.StartsWith(source, StringComparison.Ordinal));
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1058_writers;
            CREATE ROLE wp1058_readers;
            CREATE ROLE wp1058_member LOGIN;
            CREATE ROLE wp1058_master;
            GRANT wp1058_writers TO wp1058_member;
            GRANT SELECT ON public."T_Location" TO wp1058_master,wp1058_readers,wp1058_writers;
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO wp1058_writers,wp1058_readers;
            GRANT SELECT ON cp6_main_owner_v1.operations TO wp1058_readers;
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO wp1058_writers;
            ALTER DEFAULT PRIVILEGES GRANT ALL ON TABLES TO wp1058_member;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp1058_member;
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO wp1058_member;
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Originals());
        Assert.Equal(0, await KindRows(h));
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT NOT EXISTS (
              SELECT FROM (
                SELECT x.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) x
                    WHERE relnamespace='cp6_location_kind_v1'::regnamespace
                UNION ALL SELECT x.grantee FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) x
                    WHERE nspname='cp6_location_kind_v1'
                UNION ALL SELECT x.grantee FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) x
                    WHERE pronamespace='cp6_location_kind_v1'::regnamespace
              ) acl WHERE grantee IN (0,'wp1058_member'::regrole,'wp1058_master'::regrole))
              AND has_table_privilege('wp1058_readers','cp6_location_kind_v1.versions','SELECT')
              AND NOT has_table_privilege('wp1058_readers','cp6_location_kind_v1.heads','UPDATE')
              AND NOT has_table_privilege('wp1058_writers','cp6_location_kind_v1.versions','UPDATE') AS "Value"
            """).SingleAsync());
        var cmd = await ApprovedKinds(h, KindChange(f.A));
        var usedMember = false;
        hook.Before = async command =>
        {
            if (command.CommandText.Contains("INSERT INTO cp6_location_kind_v1.versions", StringComparison.Ordinal))
            {
                await using var grant = new NpgsqlCommand("SET LOCAL ROLE wp1058_member",
                    (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
                await grant.ExecuteNonQueryAsync();
                usedMember = true;
            }
            else if (usedMember && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal))
            {
                await using var restore = new NpgsqlCommand("RESET ROLE",
                    (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
                await restore.ExecuteNonQueryAsync();
            }
        };
        await f.Master.ApplyAsync(cmd);
        hook.Before = null;
        Assert.True(usedMember);
        var afterKind = (await Originals()).Where(row => !row.StartsWith("operation/", StringComparison.Ordinal));
        Assert.Equal(before.Where(row => !row.StartsWith("operation/", StringComparison.Ordinal)), afterKind);
        await h.Db.Database.OpenConnectionAsync();
        try
        {
            await h.Db.Database.ExecuteSqlRawAsync("SET ROLE wp1058_member");
            Assert.Equal(1, await h.Db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM cp6_location_kind_v1.versions").SingleAsync());
            await h.Db.Database.ExecuteSqlRawAsync("""
                INSERT INTO cp6_location_kind_v1.versions SELECT * FROM cp6_location_kind_v1.versions WHERE false;
                UPDATE cp6_location_kind_v1.heads SET revision=revision WHERE false;
                """);
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE; REVOKE wp1058_writers FROM wp1058_member; SET ROLE wp1058_member");
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync(
                "SELECT * FROM cp6_location_kind_v1.versions"))).SqlState);
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE");
            await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync(
                "UPDATE cp6_location_kind_v1.versions SET revision=revision"));
            await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync(
                "UPDATE cp6_location_kind_v1.heads SET revision=revision-1"));
        }
        finally { await h.Db.Database.CloseConnectionAsync(); }
        Assert.Equal(1, (await f.Master.HistoryAsync(f.A, 1)).Revision);
    }
}
