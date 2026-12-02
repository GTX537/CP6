using System.Net;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Tests.Erp;

// 复用真实工程冻结、用途委托、权限和登录夹具。业务样本均为模拟数据。
public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static ExecutionIntentService ExecutionOwner(Harness h)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var key in new[] { "mes-work-order", "plm-engineering-baseline", "space-site" })
        {
            catalog.RegisterScope(key, key, [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(key, []);
        }
        catalog.Seal();
        return new(h.Db, new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http },
            _ => Task.FromResult(h.User), catalog.Capture), ScopeFence(h), new("DEMO"));
    }

    private async Task<ExecutionIntentRequest> ExecutionSource(Harness h)
    {
        var frozen = await BaselineSetup(h, beforeCheck: async () =>
        {
            await EngineeringAction(h, "plm-engineering-baseline", "release-request");
            foreach (var action in new[] { "query", "add" }) await EngineeringAction(h, "mes-work-order", action);
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "mes-work-order", ScopeType = 5 });
            await h.Db.SaveChangesAsync();
        });
        var baseline = Baselines(h, frozen.Review.Source.Files);
        var receipt = await baseline.FreezeAsync(frozen.Command);
        var site = (await Iterations(h, frozen.Review.Source.Files).SitesAsync()).First(s => s.Enabled).Reference;
        var c = new EngineeringReleaseCommandV1(Guid.NewGuid(), receipt.Baseline, receipt.TechnicalManifestDigest, "TRIAL", [site]);
        var source = await baseline.RequestReleaseAsync(c);
        return new("SIMULATED-" + c.OperationId, new(h.Tenant, h.User, ScopeEnvironment, "DEMO"), c.OperationId,
            source.DispatchDigest, c.Baseline, c.TechnicalManifestDigest,
            site, c.Purpose, "0", "9007199254740.12345678", "EA");
    }

    private static byte[] ExecutionBytes(ExecutionIntentRequest c) => JsonSerializer.SerializeToUtf8Bytes(c, JsonSerializerOptions.Web);

    [CurrentPermissionPostgresFact]
    public async Task Wp0817_original_replay_conflict_unknown_close_and_participant_serialize_with_whole_transaction_retry()
    {
        var name = await server.CreateIsolatedDatabaseAsync();
        var hook = new ToolAssociationSqlHook();
        var lostAck = new CommitFault();
        await using var h = await SeedForDatabase(name, [hook, lostAck]);
        var c = await ExecutionSource(h);
        var bytes = ExecutionBytes(c);
        var owner = ExecutionOwner(h);
        var key = c.ExecutionRequestKey;
        Assert.Equal(MainOwnerOperationJournalV1.Digest(bytes), (await owner.CheckAsync(bytes, default)).RequestDigest);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CheckAsync(ExecutionBytes(c with { TechnicalManifestDigest = new string('f', 64) }), default))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.RegisterAsync(ExecutionBytes(c with { ScopeTo = "1.000000001" }), default))).Status);
        var attempts = 0;
        void Fail(int count)
        {
            attempts = 0;
            hook.Before = async command =>
            {
                if (command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations") && ++attempts <= count)
                    await RaiseToolSerialization(command);
            };
        }
        Fail(2);
        var exhausted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RegisterAsync(bytes, default));
        Assert.Equal(("TECHNICAL_RETRY", 503, 2), (exhausted.Message, exhausted.Status, attempts));
        Assert.Equal("NOT_OBSERVED", (await owner.ReadAsync(key, default)).State);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CloseAsync(new(key, Guid.NewGuid(), MainOwnerOperationJournalV1.Digest(bytes)), default))).Status);

        Fail(1);
        await using var peerDb = server.ContextForDatabase(name, new TenantContext { CurrentTenantId = h.Tenant });
        var peer = ExecutionOwner(h with { Db = peerDb });
        lostAck.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.RegisterAsync(bytes, default))).Message);
        Assert.Equal(2, attempts);
        hook.Before = null;
        var pending = await peer.ReadAsync(key, default);
        Assert.Equal("PENDING", pending.State);
        Assert.Null(pending.CreationReceipt);
        var original = pending.Original!;
        var identity = original.Identity;
        Assert.Equal(bytes, original.RequestBytes);
        Assert.Equal(c, original.Request);
        Assert.Equal(h.User, original.ActorId);
        Assert.Equal(new[] { "mes-work-order:query", "plm-engineering-baseline:query", "space-site:query" }, pending.ReadActions);
        Assert.Equal(0, await h.Db.WorkOrders.CountAsync() + await h.Db.Stocks.CountAsync() + await h.Db.WorkOrderMaterials.CountAsync());
        var wrongScope = c with { ExpectedScope = c.ExpectedScope with { TenantId = Guid.NewGuid() } };
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.RegisterAsync(ExecutionBytes(wrongScope), default))).Status);
        var replay = await Task.WhenAll(owner.RegisterAsync(bytes, default), peer.RegisterAsync(bytes, default));
        Assert.All(replay, r => Assert.Equal(identity, r.Original!.Identity));
        Assert.Equal(original.RegisteredAt, (await peer.ReadAsync(key, default)).Original!.RegisteredAt);
        Assert.Equal("ROOT_REQUEST_CONTENT_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            peer.RegisterAsync([.. bytes, (byte)' '], default))).Message);
        Assert.Equal("EXECUTION_SOURCE_SCOPE_HELD", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            peer.RegisterAsync(ExecutionBytes(c with { ExecutionRequestKey = key + "-other" }), default))).Message);

        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var lease = await ScopeFence(h).AcquireAsync();
            var rel = await owner.ReadOriginalAsync(h.Db, lease, identity, default);
            var dev = await owner.ReadOriginalAsync(h.Db, lease, identity, default);
            Assert.Equal(rel.Original!.RequestBytes, dev.Original!.RequestBytes);
            Assert.Equal(identity, (await owner.HoldPendingAsync(h.Db, lease, identity, default)).Identity);
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.HoldPendingAsync(h.Db, lease, identity with { RequestDigest = new string('f', 64) }, default))).Status);
            Assert.Equal(503, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.HoldPendingAsync(peerDb, lease, identity, default))).Status);
            var closing = peer.CloseAsync(identity, default);
            // 等待另一个真实后端进入锁等待，再释放最终事务。
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try
            {
                while (!await h.Db.Database.SqlQueryRaw<bool>("""
                    SELECT EXISTS(SELECT FROM pg_catalog.pg_locks waiter WHERE NOT waiter.granted
                      AND pg_backend_pid()=ANY(pg_blocking_pids(waiter.pid))) AS "Value"
                    """).SingleAsync(deadline.Token)) await Task.Delay(25, deadline.Token);
            }
            finally { await tx.RollbackAsync(); }
            Assert.Equal("CLOSED", (await closing).State);
        }
        Assert.Equal("CLOSED", (await owner.RegisterAsync(bytes, default)).State);
        Assert.Equal("CLOSED", (await owner.CloseAsync(identity, default)).State);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var lease = await ScopeFence(h).AcquireAsync();
            Assert.Equal("EXECUTION_INTENT_NOT_PENDING", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.HoldPendingAsync(h.Db, lease, identity, default))).Message);
            await tx.RollbackAsync();
        }
        var second = c with { ExecutionRequestKey = key + "-2", ScopeFrom = c.ScopeTo, ScopeTo = "9007199254740.12345679" };
        var secondBytes = ExecutionBytes(second);
        var competing = await Task.WhenAll(owner.RegisterAsync(secondBytes, default), peer.RegisterAsync(secondBytes, default));
        var next = competing[0].Original!.Identity;
        Assert.Equal(next, competing[1].Original!.Identity);
        Fail(2);
        Assert.Equal("TECHNICAL_RETRY", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CloseAsync(next, default))).Message);
        hook.Before = null;
        Assert.Equal("PENDING", (await owner.ReadAsync(next.ExecutionRequestKey, default)).State);
        // 单独模拟既有工单已出现、准确创建回执缺失。阶段性证据不能支持关成无效果。
        h.Db.WorkOrders.Add(new WorkOrder { Id = next.ReservedRoot, WorkOrderNo = "SIM-UNRESOLVED", ProductCd = "SIM", Creator = "price-owner" });
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        Assert.Equal("CREATION_OUTCOME_UNKNOWN", (await peer.ReadAsync(next.ExecutionRequestKey, default)).State);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => peer.CloseAsync(next, default))).Status);
        Assert.Equal("EXECUTION_SOURCE_SCOPE_HELD", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            peer.RegisterAsync(ExecutionBytes(second with { ExecutionRequestKey = key + "-3" }), default))).Message);
        Assert.Equal(1, await h.Db.WorkOrders.CountAsync());

        // 模拟 WP08-03 同事务回绑的消费合同，仅用于核对回执查询。真实创建门仍由后续卡实施。
        var simulation = c with { ExecutionRequestKey = key + "-receipt", ScopeFrom = second.ScopeTo, ScopeTo = "9007199254741" };
        var input = ExecutionBytes(simulation);
        var binding = (await owner.RegisterAsync(input, default)).Original!.Identity;
        var receipt = new WorkOrderCreationResultV1(Guid.NewGuid(), binding.ReservedRoot, "SIM-CREATED", null);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var lease = await ScopeFence(h).AcquireAsync();
            await owner.HoldPendingAsync(h.Db, lease, binding, default);
            h.Db.WorkOrders.Add(new WorkOrder { Id = binding.ReservedRoot, WorkOrderNo = receipt.WorkOrderNo, ProductCd = "SIM", Creator = "price-owner" });
            await h.Db.SaveChangesAsync();
            await new MainOwnerOperationJournalV1(h.Db).Store(ExecutionIntentService.CreationJournal, ExecutionIntentService.CreationJournal,
                binding.ReservedRoot, h.User, input, receipt, [binding.ReservedRoot], new { simulated = true }, default);
            await tx.CommitAsync();
        }
        var adopted = await peer.ReadAsync(binding.ExecutionRequestKey, default);
        Assert.Equal(("CREATED", receipt), (adopted.State, adopted.CreationReceipt));
        Assert.Equal(receipt, (await peer.RegisterAsync(input, default)).CreationReceipt);
        Assert.Equal(1, await h.Db.WorkOrders.CountAsync(w => w.Id == binding.ReservedRoot));
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => peer.CloseAsync(binding, default))).Status);
    }

    private static async Task<CP6Context> ExecutionBusinessLogin(Harness h)
    {
        var role = "mes_wp0817_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {role} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
            GRANT USAGE ON SCHEMA public, cp6_scope_authorization_v1, cp6_platform_admin_guard_v1, cp6_authentication_v1,
              cp6_engineering_baseline_v1, cp6_main_owner_v1 TO {role};
            DO $$ DECLARE t record; BEGIN
              FOR t IN SELECT c.oid::regclass AS tbl FROM pg_class c WHERE c.relnamespace='public'::regnamespace
                AND c.relkind='r' AND c.relname LIKE 'Sys_%'
              LOOP EXECUTE format('GRANT SELECT ON %s TO {role}',t.tbl); END LOOP;
            END $$;
            GRANT SELECT ON cp6_scope_authorization_v1.environment, cp6_scope_authorization_v1.fences, cp6_platform_admin_guard_v1.root TO {role};
            GRANT SELECT ON ALL TABLES IN SCHEMA cp6_authentication_v1 TO {role};
            GRANT SELECT ON public."T_WorkOrder" TO {role};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {role};
            GRANT SELECT(environment_id,tenant_id,operation_id,baseline_id,payload,digest) ON cp6_engineering_baseline_v1.release_intents TO {role};
            GRANT SELECT(environment_id,tenant_id,baseline_id,actor_id,revision_id,candidate_id,candidate_version,
              configuration_id,configuration_version,operation_id,intent_id,digest) ON cp6_engineering_baseline_v1.baselines TO {role};
            GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {role};
            GRANT UPDATE(epoch) ON cp6_scope_authorization_v1.fences TO {role};
            GRANT EXECUTE ON FUNCTION cp6_scope_authorization_v1.writers_ready(),cp6_authentication_v1.acquire(),
              cp6_platform_admin_guard_v1.acquire() TO {role};
            -- 实际 HTTP 过滤器以同一业务登录写入访问日志。
            GRANT INSERT ON public."Sys_OperLogs" TO {role};
            DO $log$ DECLARE seq regclass=pg_get_serial_sequence('public."Sys_OperLogs"','Id'); BEGIN
              IF seq IS NOT NULL THEN EXECUTE format('GRANT USAGE ON SEQUENCE %s TO {role}',seq); END IF;
            END $log$;
            """);
        return ReviewLoginContext(h, role, password);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0817_main_upgrade_minimal_source_login_and_HTTP_preserve_original_bytes_and_check_current_access()
    {
        var name = await server.CreateIsolatedDatabaseAsync("20261130103000_SupplierBeneficiaryBank");
        await using var h = await SeedForDatabase(name);
        var settings = await DocumentHostSettings(new ContentStore());
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings, requestTimeout: TimeSpan.FromSeconds(90));
        var cookies = await Login(host, h);
        var c = await ExecutionSource(h);
        await using var db = await ExecutionBusinessLogin(h);
        async Task<byte[]> SourceBytes() => await db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_engineering_baseline_v1.release_intents WHERE operation_id={c.DispatchId} AND tenant_id={h.Tenant}
            """).SingleAsync();
        var before = await SourceBytes();
        Assert.Equal(c.DispatchDigest, MainOwnerOperationJournalV1.Digest(before));
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await SourceBytes());
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT current_user=session_user AND NOT has_table_privilege('cp6_engineering_baseline_v1.baselines','INSERT,UPDATE,DELETE,MAINTAIN')
              AND NOT has_column_privilege('cp6_engineering_baseline_v1.baselines','body','SELECT')
              AND NOT has_table_privilege('cp6_mes_execution_v1.intents','UPDATE,DELETE,TRUNCATE')
              AND has_function_privilege('cp6_mes_execution_v1.hold(uuid,uuid,text)','EXECUTE')
              AND NOT has_function_privilege('public','cp6_mes_execution_v1.hold(uuid,uuid,text)','EXECUTE') AS "Value"
            """).SingleAsync());
        var app = ExecutionOwner(h with { Db = db });
        const string route = "/api/mes/work-orders/execution-intents";
        var bytes = Encoding.UTF8.GetBytes(" \n" + Encoding.UTF8.GetString(ExecutionBytes(c)) + "\n");
        using var request = OperationsRequest(cookies, HttpMethod.Post, route);
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new("application/json");
        using var response = await host.Send(request);
        var pending = await DocumentHttpData<ExecutionIntentView>(response);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(bytes, pending.Original!.RequestBytes);
        Assert.Equal("PENDING", (await app.RegisterAsync(bytes, default)).State);
        var second = c with { ExecutionRequestKey = "MIN-LOGIN", ScopeFrom = c.ScopeTo, ScopeTo = "9007199254740.12345679" };
        var fresh = await app.RegisterAsync(ExecutionBytes(second), default);
        Assert.Equal("CLOSED", (await app.CloseAsync(fresh.Original!.Identity, default)).State);
        using var conflict = await host.Send(OperationsRequest(cookies, HttpMethod.Post, route, c));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var denied = await host.Send(OperationsRequest(cookies, HttpMethod.Post, route + "/close", pending.Original.Identity, csrf: false));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var readPath = route + "?executionRequestKey=" + Uri.EscapeDataString(c.ExecutionRequestKey);
        using var read = await host.Send(OperationsRequest(cookies, HttpMethod.Get, readPath));
        Assert.Equal(bytes, (await DocumentHttpData<ExecutionIntentView>(read)).Original!.RequestBytes);
        await h.Db.Database.ExecuteSqlRawAsync("""
            DELETE FROM public."Sys_RoleAction" WHERE "RoleId"=72 AND "ActionCode"='query'
              AND "MenuId" IN (SELECT "MenuId" FROM public."Sys_Menus" WHERE "MenuKey"='space-site')
            """);
        using var revoked = await host.Send(OperationsRequest(cookies, HttpMethod.Get, readPath));
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        Assert.DoesNotContain(c.DispatchDigest, await revoked.Content.ReadAsStringAsync());
        Assert.Equal(0, await h.Db.WorkOrders.CountAsync() + await h.Db.WorkOrderMaterials.CountAsync() + await h.Db.Stocks.CountAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0817_R1_read_only_work_order_login_registers_replays_holds_and_closes_after_upgrade()
    {
        const string previous = "20261130103000_SupplierBeneficiaryBank";
        var name = await server.CreateIsolatedDatabaseAsync(previous);
        await using var h = await SeedForDatabase(name);
        var settings = await DocumentHostSettings(new ContentStore());
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        settings["JWT__Secret"] = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        await using var issuer = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings, requestTimeout: TimeSpan.FromSeconds(90));
        var cookies = await Login(issuer, h);
        var command = await ExecutionSource(h);
        await using var db = await ExecutionBusinessLogin(h);
        Task<bool> SourcesAreReadOnly() => db.Database.SqlQueryRaw<bool>("""
            SELECT current_user=session_user AND NOT r.rolsuper AND NOT r.rolbypassrls
              AND has_table_privilege('public."T_WorkOrder"','SELECT')
              AND NOT has_table_privilege('public."T_WorkOrder"','INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
              AND NOT has_any_column_privilege('public."T_WorkOrder"','INSERT,UPDATE,REFERENCES')
              AND NOT has_table_privilege('cp6_engineering_baseline_v1.release_intents','SELECT,INSERT,UPDATE,DELETE')
              AND NOT has_table_privilege('cp6_engineering_baseline_v1.baselines','SELECT,INSERT,UPDATE,DELETE')
              AND has_column_privilege('cp6_engineering_baseline_v1.release_intents','payload','SELECT')
              AND NOT has_column_privilege('cp6_engineering_baseline_v1.baselines','body','SELECT') AS "Value"
            FROM pg_catalog.pg_roles r WHERE r.rolname=current_user
            """).SingleAsync();
        Assert.True(await SourcesAreReadOnly());
        Assert.Equal(previous, (await h.Db.Database.GetAppliedMigrationsAsync()).Last());
        var reader = "mes_reader_" + Guid.NewGuid().ToString("N");
        var journalWriter = "journal_writer_" + Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {reader} NOLOGIN;
            CREATE ROLE {journalWriter} NOLOGIN;
            GRANT SELECT ON public."T_WorkOrder",cp6_main_owner_v1.operations TO {reader},{journalWriter};
            GRANT SELECT ON cp6_engineering_baseline_v1.release_intents,cp6_engineering_baseline_v1.baselines TO {reader};
            GRANT INSERT ON cp6_main_owner_v1.operations TO {journalWriter};
            """);
        const string intentMigration = "20261201070000_MesExecutionIntent";
        await h.Db.GetService<IMigrator>().MigrateAsync(intentMigration);
        Assert.Equal(intentMigration, (await h.Db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.True(await SourcesAreReadOnly());
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT NOT EXISTS (SELECT FROM pg_catalog.pg_roles r WHERE r.rolname IN ({reader},{journalWriter})
              AND (NOT has_table_privilege(r.oid,'cp6_mes_execution_v1.intents','SELECT')
                OR has_table_privilege(r.oid,'cp6_mes_execution_v1.intents','INSERT')
                OR has_table_privilege(r.oid,'cp6_mes_execution_v1.closures','INSERT')
                OR has_function_privilege(r.oid,'cp6_mes_execution_v1.hold(uuid,uuid,text)','EXECUTE')))
              AND NOT has_schema_privilege('public','cp6_mes_execution_v1','USAGE')
              AND NOT has_function_privilege('public','cp6_mes_execution_v1.hold(uuid,uuid,text)','EXECUTE') AS "Value"
            """).SingleAsync());

        // 签发会话后，登记、回放和关闭的 HTTP 请求全部由只读工单的数据库登录承接。
        await using var host = await AuthenticationApiProcess.Start(db.Database.GetConnectionString()!, settings, requestTimeout: TimeSpan.FromSeconds(90));
        async Task<ExecutionIntentView> Post(string suffix, object body)
        {
            using var request = OperationsRequest(cookies, HttpMethod.Post, "/api/mes/work-orders/execution-intents" + suffix, body);
            using var response = await host.Send(request);
            return await DocumentHttpData<ExecutionIntentView>(response);
        }
        var registered = await Post("", command);
        Assert.Equal("PENDING", registered.State);
        var original = registered.Original!;
        Assert.Equal(ExecutionBytes(command), original.RequestBytes);
        var replay = await Post("", command);
        Assert.Equal(original.Identity, replay.Original!.Identity);
        Assert.Equal(original.RequestBytes, replay.Original.RequestBytes);
        var business = h with { Db = db };
        var owner = ExecutionOwner(business);
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var lease = await ScopeFence(business).AcquireAsync();
            var read = await owner.ReadOriginalAsync(db, lease, original.Identity, default);
            Assert.Equal(original.RequestBytes, read.Original!.RequestBytes);
            var held = await owner.HoldPendingAsync(db, lease, original.Identity, default);
            Assert.Equal(original.Identity, held.Identity);
            await tx.CommitAsync();
        }
        var closed = await Post("/close", original.Identity);
        Assert.Equal("CLOSED", closed.State);
        Assert.Equal(original.Identity, closed.Original!.Identity);
        Assert.Equal("CLOSED", (await owner.ReadAsync(command.ExecutionRequestKey, default)).State);
        Assert.Equal(0, await db.WorkOrders.CountAsync());
    }
}
