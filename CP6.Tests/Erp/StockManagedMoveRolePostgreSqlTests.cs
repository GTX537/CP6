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

        [TenantManagementPostgresTheory]
        [InlineData(false)]
        [InlineData(true)]
        public Task WP1060C_OrdinaryMemberPostsAndReadsBothLegs(bool inherited) => RoleMoveAsync(inherited, null);

        [TenantManagementPostgresTheory]
        [InlineData("receipt")]
        [InlineData("domain")]
        [InlineData("movement")]
        [InlineData("site")]
        public Task WP1060C_MissingHoldOrDomainWriteRollsBack(string missing) => RoleMoveAsync(true, missing);

        private static async Task<(ManagedCase Case, StockPostingLineAuthorityV1 Birth, MappingHarness Mapping)>
            PrepareRoleMoveAsync(MoveFixture f)
        {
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
            return (await PrepareMoveAsync(f, plan, claims, metered: true), birth, mapping);
        }

        private sealed record MoveCall(long Id, string Signature, long Calls, string Language, bool IsTrigger);

        private static async Task<MoveCall[]> MoveCallsAsync(CP6Context db, bool inTransaction)
        {
            if (!inTransaction)
                await db.Database.ExecuteSqlRawAsync("SELECT pg_stat_force_next_flush()");
            var view = inTransaction ? "pg_stat_xact_user_functions" : "pg_stat_user_functions";
            var sql = $"""
                SELECT s.funcid::bigint AS "Id",
                       format('%I.%I(%s)',s.schemaname,s.funcname,replace(oidvectortypes(p.proargtypes),', ',',')) AS "Signature",
                       s.calls AS "Calls", l.lanname::text AS "Language", p.prorettype='trigger'::regtype AS "IsTrigger"
                FROM {view} s JOIN pg_proc p ON p.oid=s.funcid JOIN pg_language l ON l.oid=p.prolang
                WHERE s.calls>0 ORDER BY 2
                """;
            return await db.Database.SqlQueryRaw<MoveCall>(sql).ToArrayAsync();
        }

        private void RecordCalls(string phase, MoveCall[] calls)
        {
            output.WriteLine($"函数统计 {phase} 共 {calls.Length} 项。");
            foreach (var call in calls)
                output.WriteLine($"函数统计 {phase} {call.Id} {call.Signature} {call.Calls} {call.Language} 触发={call.IsTrigger}");
        }

        private static async Task<NpgsqlConnection> TrackMoveAsync(CP6Context db)
        {
            await db.Database.OpenConnectionAsync();
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            Assert.Equal("127.0.0.1", connection.Host);
            Assert.InRange(connection.Port, 55952, 55999);
            await db.Database.ExecuteSqlRawAsync("SET track_functions='all'");
            return connection;
        }

        // 独立新库做同一笔移动，包含提交时的延迟约束、回读和原键恢复，不改变普通登录将要使用的原件。
        private async Task<MoveCall[]> CommittedMoveCallsAsync(string originalDatabase)
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var (c, birth, mapping) = await PrepareRoleMoveAsync(f);
            var db = f.H.Db;
            var connection = await TrackMoveAsync(db);
            Assert.NotEqual(originalDatabase, connection.Database);
            var before = await MoveCallsAsync(db, false);
            await CheckRoleMoveAsync(c, db, birth, mapping);
            var after = await MoveCallsAsync(db, false);
            RecordCalls("提交前", before);
            RecordCalls("恢复后", after);
            var baseline = before.ToDictionary(x => x.Id, x => x.Calls);
            var delta = after.Select(x => x with { Calls = x.Calls - baseline.GetValueOrDefault(x.Id) })
                .Where(x => x.Calls > 0).ToArray();
            RecordCalls("增量", delta);
            Assert.Contains(delta, x => x.Signature == "cp6_capacity_v1.balance_validate()");
            Assert.Contains(delta, x => x.Signature == "cp6_stock_posting_v1.check_pool_write()");
            return delta;
        }

        // 仅供隔离库量测。按回滚预演的关系锁和固定的函数签名分别补授。
        private async Task RoleMoveAsync(bool inherited, string? missing)
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var (c, birth, mapping) = await PrepareRoleMoveAsync(f);
            var h = f.H;
            var db = h.Db;
            var control = await TrackMoveAsync(db);
            MoveRelation[] relations = [];
            MoveCall[] rehearsal = [];
            c.Source.Release.Before = async (context, phase) =>
            {
                if (phase != StockMovePhaseV1.Final) return;
                Assert.Same(control, context.Database.GetDbConnection());
                rehearsal = await MoveCallsAsync(context, true);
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
            RecordCalls("预演", rehearsal);
            Assert.Contains(rehearsal, x => x.Signature == "cp6_operations_owner_v1.mapping_revision()");
            MoveCall[] committed = !inherited && missing == null ? await CommittedMoveCallsAsync(control.Database) : [];
            // 固定完整签名。统计只用于核对，不能把运行中新出现的函数自动授给测试角色。
            const string site = "cp6_physical_site_identity_v1.payload(jsonb)";
            const string receipt = "cp6_pur_gr_v1.hold_receipt(uuid,uuid)";
            string[] routines =
            [
                "cp6_authentication_v1.acquire()", "cp6_platform_admin_guard_v1.acquire()",
                "cp6_scope_authorization_v1.writers_ready()", "cp6_authentication_v1.bump_admission_revision(uuid,text)",
                site, "cp6_location_hierarchy_v1.ready()", "cp6_location_control_v1.ready()",
                "cp6_location_control_v1.open_blocks(uuid,uuid)", "cp6_location_draft_v1.ready()",
                "cp6_location_kind_v1.lock_read()", "cp6_pur_gr_v1.hold_arrival(uuid,uuid)", receipt,
                "cp6_pur_gr_v1.committed_tuple(xid)", "cp6_pur_gr_v1.committed_facts(uuid,uuid,pg_snapshot)",
                "cp6_inbound_receipt_v1.hold_request(uuid,uuid)", "cp6_inbound_receipt_v1.hold_source(uuid,text)",
                "cp6_engineering_baseline_v1.hold_source(text)", "cp6_quality_specification_v1.ready()",
                "cp6_controlled_document_v1.ready()", "cp6_controlled_document_v1.availability_ready()",
                "cp6_file_content_v1.ready()", "cp6_file_content_v1.workflow_ready()",
                "cp6_document_review_application_v1.ready()", "cp6_document_review_fact_v1.ready()",
                "cp6_document_review_v1.ready()", "cp6_approval_decision_v2.ready()",
                "cp6_approval_decision_v2.ready_before_recovery()", "cp6_approval_tasks_v2.ready()",
                "cp6_approval_start_v2.ready()", "cp6_approval_start_v2.ready_before_subflows()",
                "cp6_approval_intake_v2.ready()", "cp6_approval_binding_v2.ready()",
                "cp6_workflow_authoring_v2.activation_ready()", "cp6_workflow_authoring_v2.publication_ready()",
                "cp6_workflow_authoring_v2.ready()"
            ];
            // 触发器由数据库调用，只检查覆盖，不向登录或组补授触发器入口。
            string[] triggers =
            [
                "cp6_authentication_v1.before_change()", "cp6_operations_owner_v1.mapping_revision()",
                "cp6_operations_owner_v1.mapping_validate()", "cp6_capacity_v1.balance_validate()",
                "cp6_capacity_v1.domain_update()", "cp6_capacity_v1.use_validate()",
                "cp6_privacy_disposition_v1.gate()", "cp6_privacy_security_fields_v1.native_row()",
                "cp6_stock_move_v1.reject_legacy_writer()", "cp6_stock_ordinary_authority_v1.before_write()",
                "cp6_stock_posting_v1.check_pool_write()", "cp6_storage_core.set_rowversion_v1()",
                "cp6_warehouse_draft_v1.use_guard()"
            ];
            var unknown = rehearsal.Concat(committed).Where(x => !(x.IsTrigger ? triggers : routines).Contains(x.Signature))
                .Select(x => x.Signature).Distinct().Order().ToArray();
            Assert.True(unknown.Length == 0, $"固定名单缺少函数 {string.Join("、", unknown)}");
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
            var baseline = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE r.rolname={principal}
                """).SingleAsync();
            output.WriteLine($"安装后、夹具补授前，登录角色直接关系权限数 {baseline}，纯继承 {inherited}。");
            // ready 和 ReadBindings 按名称解析触发器，不产生对应架构的业务表锁。
            // 审批启动还按名称检查子流程关系及其触发器。
            string[] catalogs = ["cp6_space_bin_v1", "cp6_stock_ordinary_authority_v1", "cp6_rma_formal_v1",
                "cp6_storage_core", "cp6_approval_runtime_v2"];
            foreach (var schema in relations.Select(r => r.SchemaName).Concat(routines.Select(r => r.Split('.')[0]))
                         .Concat(catalogs).Distinct())
                await Apply($"GRANT USAGE ON SCHEMA {schema} TO {recipient}");
            // ready 还从 information_schema.columns 核对仅含位置列的消费者。
            await Apply($"""GRANT SELECT ("TenantId","LocationCode") ON public."Space_Location" TO {recipient}""");
            foreach (var routine in routines)
            {
                if ((missing == "receipt" && routine == receipt) || (missing == "site" && routine == site)) continue;
                await Apply($"GRANT EXECUTE ON FUNCTION {routine} TO {recipient}");
                output.WriteLine($"夹具补授函数 {routine}");
            }
            // 行版本触发器取序列，部门继承触发器按租户插入或更新组织版本。
            await Apply($"GRANT USAGE ON SEQUENCE cp6_storage_core.rowversion_v1 TO {recipient}");
            await Apply($"GRANT INSERT (tenant_id,object_key,revision) ON cp6_authentication_v1.identity_admission_revisions TO {recipient}");
            if (!inherited)
            {
                // 直接持有场景安装的租户读策略只允许查询。仅为本隔离登录配置本租户三类写入。
                await Apply($"""
                    CREATE POLICY move_insert ON public."T_Stock" FOR INSERT TO {recipient}
                      WITH CHECK ("TenantId" = (SELECT cp6_tenancy_v1.current_tenant_id()));
                    CREATE POLICY move_update ON public."T_Stock" FOR UPDATE TO {recipient}
                      USING ("TenantId" = (SELECT cp6_tenancy_v1.current_tenant_id()))
                      WITH CHECK ("TenantId" = (SELECT cp6_tenancy_v1.current_tenant_id()));
                    CREATE POLICY move_insert ON public."T_StockTransaction" FOR INSERT TO {recipient}
                      WITH CHECK ("TenantId" = (SELECT cp6_tenancy_v1.current_tenant_id()));
                    CREATE POLICY move_insert ON cp6_operations_owner_v1.department_mappings FOR INSERT TO {recipient}
                      WITH CHECK (tenant_id = (SELECT cp6_tenancy_v1.current_tenant_id()) AND object_kind='stock-transaction');
                    """);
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
            if (!inherited)
            {
                // 与 StockMovementWriteContextV1 一致，直接持有写围栏的登录由外层整笔回滚。
                // 审计触发器更新权限根时需保留顶层事务号，供下一腿的 before_write 核对。
                context.Database.AutoSavepointsEnabled = false;
                Assert.True(await context.Database.SqlQueryRaw<bool>("""
                    SELECT EXISTS (SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                      WHERE p.oid='cp6_stock_write_fence_v1.acquire(uuid)'::regprocedure
                        AND a.grantee=session_user::regrole AND a.privilege_type='EXECUTE') AS "Value"
                    """).SingleAsync());
            }
            Assert.True(await context.Database.SqlQuery<bool>($"""
                SELECT session_user={principal} AND current_user=session_user AND NOT rolsuper AND NOT rolbypassrls
                    AND NOT rolcreaterole AS "Value" FROM pg_roles WHERE rolname=session_user
                """).SingleAsync());
            Assert.True(await context.Database.SqlQuery<bool>($"""
                SELECT has_schema_privilege('cp6_physical_site_identity_v1','USAGE')
                   AND has_function_privilege({site},'EXECUTE') = {missing != "site"}
                   AND has_function_privilege({receipt},'EXECUTE') = {missing != "receipt"}
                   AND EXISTS (SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                     WHERE p.oid='cp6_authentication_v1.bump_admission_revision(uuid,text)'::regprocedure
                       AND a.grantee=current_user::regrole AND a.privilege_type='EXECUTE') = {(!inherited)}
                   AS "Value"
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
                var expected = missing switch
                {
                    "receipt" => "hold_receipt", "domain" => "domains", "movement" => "T_StockTransaction",
                    "site" => "payload", _ => throw new ArgumentOutOfRangeException(nameof(missing))
                };
                Assert.Contains(expected, denied.MessageText);
                Assert.Null(context.Database.CurrentTransaction);
                Assert.False(await context.StockTransactions.AsNoTracking()
                    .AnyAsync(t => t.LotNo == birth.LotCode && t.TxnType == "MOVE"));
                Assert.Equal(before, await FootprintAsync(h));
                output.WriteLine($"普通会话 {denied.SqlState} 命中 {expected}，无移动流水，业务摘要未变。");
                return;
            }
            await CheckRoleMoveAsync(current, context, birth, mapping);
            output.WriteLine("普通会话双腿 -20/+20，余额 80/20，源腿继承部门，原命令回读一致且无新增。");
        }

        private static async Task CheckRoleMoveAsync(ManagedCase current, CP6Context context,
            StockPostingLineAuthorityV1 birth, MappingHarness mapping)
        {
            var h = current.H;
            var posted = await current.Post();
            var movements = posted.Result!.RelatedMovementIds;
            Assert.Equal(2, movements.Length);
            var committed = await FootprintAsync(h);
            var recovered = await current.Recover(current.Plan.Intent.Id);
            Assert.Equal(posted.OperationId, recovered.OperationId);
            Assert.Equal(movements, recovered.Result!.RelatedMovementIds);
            Assert.Equal(committed, await FootprintAsync(h));
            var legs = await context.StockTransactions.AsNoTracking()
                .Where(t => movements.Contains(t.Id) && t.TxnType == "MOVE" && t.LotNo == birth.LotCode)
                .ToDictionaryAsync(t => t.LocationCd);
            Assert.Equal((-20m, 20m), (legs["RMA-Q"].Qty, legs["MV-ROLE"].Qty));
            var balances = await context.Stocks.AsNoTracking().Where(s => s.LotNo == birth.LotCode && !s.IsDeleted)
                .ToDictionaryAsync(s => s.LocationCd, s => s.PhysicalQty);
            Assert.Equal((80m, 20m), (balances["RMA-Q"], balances["MV-ROLE"]));
            var inheritedLeg = await context.Database.SqlQuery<Guid>($"""
                SELECT object_id AS "Value" FROM cp6_operations_owner_v1.department_mappings
                WHERE tenant_id={h.Tenant} AND object_kind='stock-transaction' AND object_id=ANY({movements})
                AND department_id={mapping.Child} AND enabled
                """).SingleAsync();
            Assert.Equal(legs["RMA-Q"].Id, inheritedLeg);
        }
    }
}
