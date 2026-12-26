using System.Security.Cryptography;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence.Tenancy;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private sealed record MoveRelation(string SchemaName, string Relation, string Modes);
        private sealed record MoveRoutine(string SchemaName, string Routine);

        [TenantManagementPostgresTheory]
        [InlineData(false)]
        [InlineData(true)]
        public Task WP1060C_OrdinaryMemberPostsAndReadsBothLegs(bool inherited) => RoleMoveAsync(inherited, null);

        [TenantManagementPostgresTheory]
        [InlineData("receipt")]
        [InlineData("domain")]
        [InlineData("movement")]
        public Task WP1060C_MissingHoldOrDomainWriteRollsBack(string missing) => RoleMoveAsync(true, missing);

        // 仅供隔离库量测。先在回滚的完整业务路径记录实际关系，再对新建角色按表和函数单独补授。
        // 这里的补授只能说明该组测试权限的效果，不是对迁移原授或生产角色的结论。
        private async Task RoleMoveAsync(bool inherited, string? missing)
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var h = f.H;
            var db = h.Db;
            var birth = await BirthAsync(f, f.Roots[0]);
            var mapping = await RegisteredReturnDepartments(h);
            var sourceRow = await db.Stocks.AsNoTracking().SingleAsync(s => s.LotNo == birth.LotCode && !s.IsDeleted);
            await BindStandalone(h, mapping, "stock", sourceRow.Id, mapping.Child);
            var target = await TargetAsync(f, "MV-ROLE");
            var claims = await ClaimsAsync(f, two: true);
            var plan = await MovePlanAsync(f, [new(birth, birth.Places[0], target,
                [new(f.Roots[0], "0", "20")], Retained(claims))], claims);
            var c = await PrepareMoveAsync(f, plan, claims, metered: true);
            MoveRelation[] relations = [];
            c.Source.Release.Before = async (context, phase) =>
            {
                if (phase != StockMovePhaseV1.Final) return;
                relations = await context.Database.SqlQueryRaw<MoveRelation>("""
                    SELECT n.nspname::text AS "SchemaName",format('%I.%I',n.nspname,c.relname) AS "Relation",
                           string_agg(DISTINCT l.mode,',' ORDER BY l.mode) AS "Modes"
                    FROM pg_locks l JOIN pg_class c ON c.oid=l.relation JOIN pg_namespace n ON n.oid=c.relnamespace
                    WHERE l.pid=pg_backend_pid() AND l.granted AND c.relkind IN ('r','p','v')
                      AND (n.nspname='public' OR starts_with(n.nspname,'cp6_'))
                    GROUP BY n.nspname,c.relname ORDER BY n.nspname,c.relname
                    """).ToArrayAsync();
                throw StockProfileRegistryV1.Unproven();
            };
            Assert.Equal("LOCK_PLAN_UNPROVEN", (await NoChangeAsync(c)).Message);
            Assert.NotEmpty(relations);
            c.Source.Release.Before = null;
            await db.Database.OpenConnectionAsync();
            var control = (NpgsqlConnection)db.Database.GetDbConnection();
            Assert.Equal("127.0.0.1", control.Host);
            Assert.InRange(control.Port, 55952, 55999);
            var suffix = Guid.NewGuid().ToString("N");
            var principal = "move_user_" + suffix;
            var recipient = inherited ? "move_group_" + suffix : principal;
            // 隔离实例启用 SCRAM。随机值只在夹具内存和参数中存在，不读取主机设置或输出连接信息。
            var ephemeral = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await using (var tx = await control.BeginTransactionAsync())
            {
                await using var create = new NpgsqlCommand("""
                    SELECT set_config('wp1060.role_name',@principal,true),set_config('wp1060.local_auth',@value,true);
                    DO $body$ BEGIN
                      EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEROLE NOCREATEDB PASSWORD %L',
                          current_setting('wp1060.role_name'),current_setting('wp1060.local_auth'));
                    END $body$;
                    """, control, tx);
                create.Parameters.AddWithValue("principal", principal);
                create.Parameters.AddWithValue("value", ephemeral);
                await create.ExecuteNonQueryAsync();
                // 直接持有写围栏的场景使用原生隔离库安装程序，不把成员获授等同于直接 ACL。
                if (!inherited)
                {
                    TenantLoginV1[] bindings = [new(h.Tenant, principal)];
                    var read = await StockReadStorageV1.InstallAsync(control, tx, bindings);
                    await StockWriteAuthorityFenceV1.InstallAsync(control, tx, read, bindings);
                }
                await tx.CommitAsync();
            }
            async Task Apply(string sql)
            {
                await using var command = new NpgsqlCommand(sql, control);
                await command.ExecuteNonQueryAsync();
            }
            if (inherited) await Apply($"CREATE ROLE {recipient} NOLOGIN; GRANT {recipient} TO {principal}");
            var routines = await db.Database.SqlQueryRaw<MoveRoutine>("""
                SELECT n.nspname::text AS "SchemaName",format('%I.%I(%s)',n.nspname,p.proname,
                    pg_catalog.oidvectortypes(p.proargtypes)) AS "Routine"
                FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
                WHERE n.nspname IN ('cp6_authentication_v1','cp6_platform_admin_guard_v1','cp6_scope_authorization_v1',
                    'cp6_location_hierarchy_v1','cp6_location_control_v1','cp6_location_draft_v1','cp6_location_kind_v1',
                    'cp6_main_owner_v1','cp6_inbound_receipt_v1','cp6_pur_gr_v1','cp6_engineering_baseline_v1',
                    'cp6_fin_fx_v1','cp6_wms_iqc_v1','cp6_quality_policy_v1','cp6_wms_ctrl_v3')
                AND p.proname IN ('acquire','writers_ready','ready','lock_read','open_blocks','hold_arrival','hold_receipt',
                    'hold_request','hold_source','committed_tuple','committed_facts','gate','pr_hold_receipt_head',
                    'pr_hold_receipt_grant','pr_receipt_site_for')
                ORDER BY 1,2
                """).ToArrayAsync();
            var baseline = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE r.rolname={principal}
                """).SingleAsync();
            output.WriteLine($"安装后、夹具补授前，登录角色直接关系权限数 {baseline}，纯继承 {inherited}。");
            foreach (var schema in relations.Select(r => r.SchemaName).Concat(routines.Select(r => r.SchemaName)).Distinct())
                await Apply($"GRANT USAGE ON SCHEMA {schema} TO {recipient}");
            foreach (var routine in routines)
            {
                if (missing == "receipt" && routine.Routine.StartsWith("cp6_pur_gr_v1.hold_receipt(")) continue;
                await Apply($"GRANT EXECUTE ON FUNCTION {routine.Routine} TO {recipient}");
                output.WriteLine($"夹具补授函数 {routine.Routine}");
            }
            foreach (var table in relations)
            {
                var rights = new List<string> { "SELECT" };
                if (table.Modes.Contains("ShareLock") || table.Modes.Contains("ShareRowExclusiveLock") ||
                    table.Modes.Contains("RowShareLock") || table.Relation is "public.\"T_WmsSequence\"" or
                    "cp6_platform_admin_guard_v1.root" or "cp6_scope_authorization_v1.fences")
                    rights.Add("UPDATE");
                if (StockProfileRegistryV1.PostingTables.Contains(table.Relation) || table.Relation is
                    "cp6_capacity_v1.operations" or "cp6_capacity_v1.shares" or "cp6_capacity_v1.used_ranges" or
                    "public.\"T_Stock\"" or "public.\"T_StockTransaction\"" or "public.\"T_WmsSequence\"" or
                    "public.\"Sys_SecurityLogs\"" or "public.\"Sys_SecurityLog\"" or "cp6_operations_owner_v1.department_mappings" or
                    "cp6_stock_return_v1.movement_sequences") rights.Add("INSERT");
                if (missing == "domain" && table.Relation == "cp6_capacity_v1.domains") rights.Remove("UPDATE");
                if (missing == "movement" && table.Relation == "public.\"T_StockTransaction\"") rights.Remove("INSERT");
                var actions = string.Join(",", rights);
                output.WriteLine($"夹具补授 {table.Relation} {actions}，原路径锁 {table.Modes}");
                await Apply($"GRANT {actions} ON TABLE {table.Relation} TO {recipient}");
            }

            var options = new NpgsqlConnectionStringBuilder
            {
                Host = control.Host, Port = control.Port, Database = control.Database, Username = principal,
                Password = ephemeral, Pooling = false, IncludeErrorDetail = false
            };
            await using var ordinary = new NpgsqlConnection(options.ConnectionString);
            await ordinary.OpenAsync();
            await using var context = server.ContextForDatabase(control.Database, new TenantContext { CurrentTenantId = h.Tenant });
            context.Database.SetDbConnection(ordinary);
            Assert.True(await context.Database.SqlQuery<bool>($"""
                SELECT session_user={principal} AND current_user=session_user AND NOT rolsuper AND NOT rolbypassrls
                    AND NOT rolcreaterole AS "Value" FROM pg_roles WHERE rolname=session_user
                """).SingleAsync());
            var host = h with { Db = context };
            var (stock, iqc, actor) = Participants(f, host);
            var source = new ManagedSource(c.Source.Quantity, iqc, c.Source.Registration!, c.Roster!.At(context).Authority);
            var current = c with { Stock = stock, Source = source, Owner = actor };
            if (missing != null)
            {
                var before = await FootprintAsync(h);
                var failure = await Record.ExceptionAsync(() => current.Post());
                Assert.NotNull(failure);
                var denied = Assert.IsType<PostgresException>(failure.GetBaseException());
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
                Assert.Contains(missing switch { "receipt" => "hold_receipt", "domain" => "domains",
                    _ => "T_StockTransaction" }, denied.MessageText);
                Assert.Equal(before, await FootprintAsync(h));
                return;
            }
            var posted = await current.Post();
            Assert.Equal(2, posted.Result!.RelatedMovementIds.Length);
            Assert.Equal(posted.OperationId, (await current.Recover(plan.Intent.Id)).OperationId);
            var balances = await context.Stocks.AsNoTracking().Where(s => s.LotNo == birth.LotCode && !s.IsDeleted)
                .ToDictionaryAsync(s => s.LocationCd, s => s.PhysicalQty);
            Assert.Equal((80m, 20m), (balances["RMA-Q"], balances["MV-ROLE"]));
            var movements = posted.Result.RelatedMovementIds;
            Assert.Equal(1, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_operations_owner_v1.department_mappings
                WHERE tenant_id={h.Tenant} AND object_kind='stock-transaction' AND object_id=ANY({movements})
                AND department_id={mapping.Child} AND enabled
                """).SingleAsync());
        }
    }
}
