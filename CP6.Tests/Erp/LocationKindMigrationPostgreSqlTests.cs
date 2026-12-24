using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Kind58_forward_originals_direct_acl_group_use_and_revocation()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261223140000_ReportAnalyticsActionsV1");
        await using var h = await SeedForDatabase(database);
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
              AND NOT has_table_privilege('wp1058_readers','cp6_location_kind_v1.heads','UPDATE,INSERT,DELETE,TRUNCATE')
              AND NOT has_table_privilege('wp1058_readers','cp6_location_kind_v1.versions','UPDATE,INSERT,DELETE,TRUNCATE')
              AND has_function_privilege('wp1058_readers','cp6_location_kind_v1.lock_read()','EXECUTE')
              AND NOT has_function_privilege('wp1058_readers','cp6_location_kind_v1.lock_write()','EXECUTE')
              AND has_function_privilege('wp1058_writers','cp6_location_kind_v1.lock_read()','EXECUTE')
              AND has_function_privilege('wp1058_writers','cp6_location_kind_v1.lock_write()','EXECUTE')
              AND (SELECT count(*)=2 FROM pg_proc p WHERE pronamespace='cp6_location_kind_v1'::regnamespace
                AND proname IN ('lock_read','lock_write') AND pronargs=0 AND prosecdef
                AND proconfig=ARRAY['search_path=pg_catalog, pg_temp'])
              AND NOT has_table_privilege('wp1058_writers','cp6_location_kind_v1.versions','UPDATE') AS "Value"
            """).SingleAsync());
        var cmd = await ApprovedKinds(h, KindChange(f.A));
        await f.Master.ApplyAsync(cmd);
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

    [CurrentPermissionPostgresFact]
    public async Task Kind58_migrated_read_group_can_take_the_actual_kind_reader_lock()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261223140000_ReportAnalyticsActionsV1");
        var writes = new StartWriteHook();
        var reads = new CommandHook();
        await using var h = await SeedForDatabase(database, [writes, reads]);
        var f = await KindSeed(h);
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1058v_reader;
            CREATE ROLE wp1058v_writer;
            CREATE ROLE wp1058v_operator;
            CREATE ROLE wp1058v_editor;
            GRANT wp1058v_reader TO wp1058v_operator;
            GRANT wp1058v_writer TO wp1058v_editor;
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO wp1058v_reader,wp1058v_writer;
            GRANT SELECT ON public."T_Location", cp6_main_owner_v1.operations TO wp1058v_reader,wp1058v_writer;
            GRANT INSERT ON cp6_main_owner_v1.operations TO wp1058v_writer;
            -- 原操作的认证触发器需要既有写门。不向读组授予写权。
            GRANT USAGE ON SCHEMA cp6_authentication_v1,cp6_platform_admin_guard_v1 TO wp1058v_writer;
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO wp1058v_writer;
            GRANT SELECT,UPDATE ON cp6_platform_admin_guard_v1.root TO wp1058v_writer;
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        var (service, input, move) = await KindSlot(h, f);
        var cmd = await ApprovedKinds(h, KindChange(f.A), KindChange(f.B, "SIM-B"));

        // 旧授权、业务图和专业来源由夹具持有。类型表的查锁、实际取锁、读写和原操作均由纯成员执行。
        async Task<T> AsMember<T>(bool writer, Func<Task<T>> run)
        {
            var locks = 0;
            var inserts = 0;
            var journals = 0;
            var loads = 0;
            var member = false;
            reads.Before = writes.Before = async command =>
            {
                var sql = command.CommandText;
                var scoped = sql.Contains("cp6_location_kind_v1.", StringComparison.Ordinal)
                    || sql.Contains("cp6_main_owner_v1.operations", StringComparison.Ordinal);
                if (member != scoped)
                {
                    var statement = !scoped ? "RESET ROLE" : writer
                        ? "SET LOCAL ROLE wp1058v_editor" : "SET LOCAL ROLE wp1058v_operator";
                    await using var role = new NpgsqlCommand(statement, (NpgsqlConnection)command.Connection!,
                        (NpgsqlTransaction)command.Transaction!);
                    await role.ExecuteNonQueryAsync();
                    member = scoped;
                }
                if (sql.StartsWith("SELECT cp6_location_kind_v1.lock_", StringComparison.Ordinal))
                {
                    Assert.Equal(writer ? "SELECT cp6_location_kind_v1.lock_write()" : "SELECT cp6_location_kind_v1.lock_read()", sql);
                    await using var verify = new NpgsqlCommand("""
                        SELECT current_user::text, (SELECT count(*) FROM cp6_location_kind_v1.heads),
                            (SELECT count(*) FROM cp6_location_kind_v1.versions)
                        """, (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
                    Assert.Equal(writer ? "wp1058v_editor" : "wp1058v_operator", await verify.ExecuteScalarAsync());
                    locks++;
                }
                if (sql.Contains("FROM cp6_location_kind_v1.heads h JOIN", StringComparison.Ordinal)) loads++;
                if (sql.StartsWith("INSERT INTO cp6_location_kind_v1.versions", StringComparison.Ordinal)) inserts++;
                if (sql.StartsWith("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal)) journals++;
            };
            try
            {
                var result = await run();
                Assert.Equal(1, locks);
                Assert.True(loads > 0);
                Assert.Equal(writer ? 2 : 0, inserts);
                Assert.Equal(writer ? 1 : 0, journals);
                return result;
            }
            finally { reads.Before = writes.Before = null; }
        }

        await ProbeKindPrecedingLocks(h);
        Assert.Equal("UNKNOWN", (await AsMember(false, () => f.Master.CurrentAsync(f.A))).State);
        var registered = await AsMember(true, () => f.Master.ApplyAsync(cmd));
        var current = await AsMember(false, () => f.Master.CurrentAsync(f.A));
        Assert.Equal(registered.Versions[0], current.Current);
        Assert.Equal(current.Current, await AsMember(false, () => f.Master.HistoryAsync(f.A, 1)));
        Assert.NotNull((await AsMember(false, () => service.PreviewLocationKindsAsync(f.Master, input,
            SlotSelection(move), [f.A, f.B]))).Draft);
        var revoke = await ApprovedKinds(h, KindChange(f.A, "SIM-A", registered.Versions[0], true),
            KindChange(f.B, "SIM-B", registered.Versions[1], true));
        var revoked = await AsMember(true, () => f.Master.ApplyAsync(revoke));
        Assert.All(revoked.Versions, v => Assert.Equal(2, v.Revision));
        Assert.Equal("NO_ELIGIBLE_TARGET", (await AsMember(false, () => f.Master.CurrentAsync(f.A))).State);
        Assert.Equal(8, await KindRows(h));

        await using var tx = await h.Db.Database.BeginTransactionAsync();
        async Task Denied(string sql)
        {
            await tx.CreateSavepointAsync("denied");
            var error = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
            await tx.RollbackToSavepointAsync("denied");
            await tx.ReleaseSavepointAsync("denied");
        }
        await h.Db.Database.ExecuteSqlRawAsync("SET LOCAL ROLE wp1058v_operator");
        await Denied("SELECT cp6_location_kind_v1.lock_write()");
        await Denied("INSERT INTO cp6_location_kind_v1.versions SELECT * FROM cp6_location_kind_v1.versions WHERE false");
        await Denied("UPDATE cp6_location_kind_v1.heads SET revision=revision WHERE false");
        await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE; SET LOCAL ROLE wp1058v_editor");
        await h.Db.Database.ExecuteSqlRawAsync("SELECT cp6_location_kind_v1.lock_read()");
        await h.Db.Database.ExecuteSqlRawAsync("SELECT cp6_location_kind_v1.lock_write()");
        Assert.Equal(2, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_locks WHERE pid=pg_backend_pid() AND granted
              AND relation IN ('cp6_location_kind_v1.heads'::regclass,'cp6_location_kind_v1.versions'::regclass)
              AND mode='ShareRowExclusiveLock'
            """).SingleAsync());
        await h.Db.Database.ExecuteSqlRawAsync("""
            RESET ROLE;
            REVOKE wp1058v_reader FROM wp1058v_operator;
            REVOKE wp1058v_writer FROM wp1058v_editor;
            SET LOCAL ROLE wp1058v_editor;
            """);
        await Denied("SELECT cp6_location_kind_v1.lock_read()");
        await Denied("SELECT cp6_location_kind_v1.lock_write()");
        await Denied("SELECT * FROM cp6_location_kind_v1.versions");
        await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE; SET LOCAL ROLE wp1058v_operator");
        await Denied("SELECT cp6_location_kind_v1.lock_read()");
        await Denied("SELECT * FROM cp6_location_kind_v1.heads");
        await tx.RollbackAsync();
    }

    private async Task ProbeKindPrecedingLocks(Harness h)
    {
        var (business, masters) = OperationsOwnerV1.GraphTableNames(h.Db, OperationsOwnerV1.Slotting);
        string[] sitesAndLocations = [
            "public.\"Space_Site\"", "cp6_physical_site_identity_v1.heads", "cp6_physical_site_identity_v1.versions",
            "cp6_warehouse_draft_v1.warehouses", "cp6_location_draft_v1.locations",
            "cp6_location_hierarchy_v1.heads", "cp6_location_hierarchy_v1.versions",
            "cp6_location_control_v1.controls", "cp6_location_control_v1.events"
        ];
        // 逐表记录原读取者的锁结果，不把其他模块的权限缺口固定为本卡的预期行为。
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        var connection = (NpgsqlConnection)h.Db.Database.GetDbConnection();
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, (NpgsqlTransaction)tx.GetDbTransaction());
            await command.ExecuteNonQueryAsync();
        }
        await Execute("""
            GRANT USAGE ON SCHEMA cp6_physical_site_identity_v1,cp6_warehouse_draft_v1,cp6_location_draft_v1,
                cp6_location_hierarchy_v1,cp6_location_control_v1 TO wp1058v_reader,wp1058v_writer
            """);
        var all = business.Concat(masters).Concat(sitesAndLocations).ToArray();
        await Execute($"GRANT SELECT ON {string.Join(",", all)} TO wp1058v_reader,wp1058v_writer");
        var (writing, masterWrites) = OperationsOwnerV1.GraphTableNames(h.Db, OperationsOwnerV1.Location, true);
        foreach (var writer in new[] { false, true })
        {
            await Execute(writer ? "SET LOCAL ROLE wp1058v_editor" : "SET LOCAL ROLE wp1058v_operator");
            foreach (var table in all)
            {
                var writeLock = writer && (writing.Contains(table) || masterWrites.Contains(table));
                var mode = writeLock ? "SHARE ROW EXCLUSIVE" : "SHARE";
                await tx.CreateSavepointAsync("probe");
                var state = "OK";
                try { await Execute($"LOCK TABLE {table} IN {mode} MODE"); }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InsufficientPrivilege) { state = e.SqlState; }
                await tx.RollbackToSavepointAsync("probe");
                await tx.ReleaseSavepointAsync("probe");
                output.WriteLine($"{(writer ? "写组" : "读组")} {table} {mode} {state}");
            }
            await Execute("RESET ROLE");
        }
        await tx.RollbackAsync();
    }
}
