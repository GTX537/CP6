using System.Diagnostics;
using System.Net;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0533_prepare_without_original_intent_never_reserves_and_HTTP_requires_current_read()
    {
        // 本用例对整库断言零预留，独立库保留这条断言并隔开其它场景的真实预留。
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        await RegisterScope(h);
        await EngineeringAction(h, ReleaseUsePolicy.Resource, "query");
        var settings = await DocumentHostSettings(new ContentStore());
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings,
            requestTimeout: TimeSpan.FromSeconds(90));
        var cookies = await Login(host, h);
        const string url = "/api/release-reservations/owner-v1/reserve";
        var prepare = new { stage = "PREPARE", preparationId = Guid.NewGuid() };
        using var request = OperationsRequest(cookies, HttpMethod.Post, url, prepare);
        using var response = await host.Send(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var noCsrf = OperationsRequest(cookies, HttpMethod.Post, url, prepare, false);
        using var denied = await host.Send(noCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == ReleaseUsePolicy.Resource);
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "query").ExecuteDeleteAsync();
        using var unreadable = OperationsRequest(cookies, HttpMethod.Get, "/api/release-reservations/owner-v1/original?executionRequestKey=PREPARE"
            + "&reservedRoot=" + Guid.NewGuid() + "&requestDigest=" + new string('a', 64));
        using var forbidden = await host.Send(unreadable);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>(
            """SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.release_reservation_shares""").SingleAsync());
    }

    private sealed record ReservationFixture(ContentStore Files, ReleaseTestClock Clock, ReleaseUseScope Scope,
        ReleaseUseView Signed, ExecutionIntentRequest Request);

    private static ReleaseUseAuthorizationService PermitOwner(Harness h, ContentStore files, TimeProvider clock) =>
        new(h.Db, ReleaseAuthority(h), ScopeFence(h), Baselines(h, files), new("DEMO"), clock);

    private static ReleaseReservationService Reservations(Harness h, ReservationFixture f) =>
        new(h.Db, ReleaseAuthority(h), ScopeFence(h), ExecutionOwner(h), PermitOwner(h, f.Files, f.Clock));

    private async Task<ReservationFixture> SignedReservationSource(Harness h, Func<Task>? beforeFreeze = null, TimeSpan? validity = null,
        TimeSpan? engineeringPolicyValidity = null)
    {
        // 同一测试会话准备签署来源。各 Owner 仍自行开始并结束事务，竞争方保留独立连接。
        await h.Db.Database.OpenConnectionAsync();
        try
        {
            var meterOwner = Guid.NewGuid();
            h.Db.Sys_Users.Add(new() { Id = meterOwner, UserName = "预约计量签认人", Password = "SIMULATED", RoleId = 72 });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
            var (source, _) = await InternalFreezeSource(h, true, singleOutput: true, policyValidity: engineeringPolicyValidity);
            var f = await BaselineSetup(h, source: source, additionalProjectMember: meterOwner, policyValidity: engineeringPolicyValidity, beforeCheck: async () =>
            {
                await EngineeringAction(h, "plm-engineering-baseline", "release-request");
                foreach (var action in new[] { "query", "apply", "policy", "meter", "decide", "control", "reserve" })
                    await EngineeringAction(h, ReleaseUsePolicy.Resource, action);
                foreach (var action in new[] { "query", "add" }) await EngineeringAction(h, "mes-work-order", action);
                foreach (var resource in new[] { ReleaseUsePolicy.Resource, "mes-work-order" })
                    h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = resource, ScopeType = 5 });
                await h.Db.SaveChangesAsync();
                h.Db.ChangeTracker.Clear();
                if (beforeFreeze != null) await beforeFreeze();
            });
            var files = f.Review.Source.Files;
            var baseline = Baselines(h, files);
            var frozen = await baseline.FreezeAsync(f.Command);
            var operation = Assert.Single(source.Command.Operations!);
            var route = await Routings(h).ReadAsync(operation.Routing.Id);
            var site = route.Body.SiteRef!;
            var trial = new EngineeringReleaseCommandV1(Guid.NewGuid(), frozen.Baseline, frozen.TechnicalManifestDigest, "TRIAL", [site]);
            var dispatch = await baseline.RequestReleaseAsync(trial);
            var clock = new ReleaseTestClock(DateTimeOffset.UtcNow);
            var primary = UseScope(trial, dispatch.DispatchDigest, clock.Current, operation.OccurrenceId);
            if (validity.HasValue) primary = primary with { Until = clock.Current + validity.Value };
            var scope = primary with { AdditionalMeters = [
                primary.Meter with { Profile = "REL-QUANTITY-ENTRY-v1", Unit = "kg", Maximum = "5.25", Boundary = "指定物料净进入" },
                primary.Meter with { Profile = "REL-OPERATION-OCCURRENCE-v1", Unit = "次", Maximum = "3", Boundary = "指定操作首次开始" }
            ] };
            var applicant = PermitOwner(h, files, clock);
            await applicant.Command(new(Guid.NewGuid(), scope.DispatchId, 0, "APPLY", "受控试制", scope), default);
            await PermitOwner(DecisionActor(h, meterOwner), files, clock).Command(new(Guid.NewGuid(), scope.DispatchId, 1,
                "POLICY", "逐项确认现场计量", Policy: UsePolicy(ReleaseUsePolicy.Required("TRIAL"), scope)), default);
            await PermitOwner(DecisionActor(h, f.Review.Source.Iteration.Reviewer), files, clock).Command(
                new(Guid.NewGuid(), scope.DispatchId, 2, "SIGN", "独立签署"), default);
            var signed = await applicant.Read(scope.DispatchId, 3, default);
            var request = new ExecutionIntentRequest("EXEC-001", new(h.Tenant, h.User, ScopeEnvironment, "DEMO"), scope.DispatchId,
                dispatch.DispatchDigest, trial.Baseline, trial.TechnicalManifestDigest, site, trial.Purpose, "0", "2", primary.Meter.Unit);
            return new(files, clock, scope, signed, request);
        }
        finally
        {
            await h.Db.Database.CloseConnectionAsync();
        }
    }

    private static ReleaseReservationCommand ReservationCommand(ReservationFixture f, ExecutionIntentIdentity identity) =>
        new(identity, f.Signed.Authorization!, f.Signed.Snapshot!.PolicyActor!.Value,
            [f.Scope.Meter with { Maximum = "2" }, f.Scope.AdditionalMeters![0] with { Maximum = "2.125" },
                f.Scope.AdditionalMeters[1] with { Maximum = "2" }]);

    private static byte[] ReservationBytes(ReleaseReservationCommand input) =>
        JsonSerializer.SerializeToUtf8Bytes(input, JsonSerializerOptions.Web);

    private static async Task<string> Denied(Func<Task> operation, int status)
    {
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(operation);
        Assert.Equal(status, error.Status);
        return error.Message;
    }

    private static async Task GrantReservationLogin(Harness h, string role, string password)
    {
        await GrantReleaseLogin(h, role, password);
        await h.Db.Database.ExecuteSqlRawAsync($"""
            GRANT USAGE ON SCHEMA cp6_mes_execution_v1 TO {role};
            GRANT SELECT(environment_id,tenant_id,dispatch_id,version,snapshot) ON cp6_main_owner_v1.release_use_versions TO {role};
            GRANT SELECT(environment_id,tenant_id,initiating_owner,execution_key,actor_id,reserved_root,evidence_mode,input,digest,registered_at)
                ON cp6_mes_execution_v1.intents TO {role};
            GRANT SELECT(reserved_root,closed_at) ON cp6_mes_execution_v1.closures TO {role};
            GRANT SELECT("Id","TenantId","WorkOrderNo") ON public."T_WorkOrder" TO {role};
            GRANT EXECUTE ON FUNCTION cp6_mes_execution_v1.hold(uuid,uuid,text) TO {role};
            """);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0533_forward_minimal_login_originals_competing_limits_control_unknown_and_whole_retry()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261201070000_MesExecutionIntent");
        await using var h = await SeedForDatabase(database);
        var f = await SignedReservationSource(h);
        var mes = ExecutionOwner(h);
        async Task<ExecutionIntentIdentity> Register(ExecutionIntentRequest r) =>
            (await mes.RegisterAsync(ExecutionBytes(r), default)).Original!.Identity;
        var first = await Register(f.Request);
        var second = await Register(f.Request with { ExecutionRequestKey = "EXEC-002", ScopeFrom = "2", ScopeTo = "4" });
        var third = await Register(f.Request with { ExecutionRequestKey = "EXEC-003", ScopeFrom = "4", ScopeTo = "6" });
        var fourth = await Register(f.Request with { ExecutionRequestKey = "EXEC-004", ScopeFrom = "6", ScopeTo = "8" });
        var role = "rel_reserve_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await GrantReservationLogin(h, role, password);
        var before = (await mes.ReadAsync(first.ExecutionRequestKey, default)).Original!;
        var reader = "rel_share_read_" + Guid.NewGuid().ToString("N");
        var partial = "rel_share_partial_" + Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {reader} NOLOGIN;
            CREATE ROLE {partial} NOLOGIN;
            GRANT SELECT ON cp6_main_owner_v1.operations,cp6_main_owner_v1.release_use_versions,cp6_mes_execution_v1.closures TO {reader},{partial};
            GRANT SELECT ON cp6_mes_execution_v1.intents TO {reader};
            GRANT SELECT(input) ON cp6_mes_execution_v1.intents TO {partial};
            GRANT INSERT ON cp6_main_owner_v1.operations TO {partial};
            GRANT EXECUTE ON FUNCTION cp6_mes_execution_v1.hold(uuid,uuid,text) TO {partial};
            """);
        await h.Db.Database.MigrateAsync();
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT has_table_privilege({reader},'cp6_main_owner_v1.release_reservation_shares','SELECT')
              AND NOT has_table_privilege({reader},'cp6_main_owner_v1.release_reservation_shares','INSERT')
              AND NOT has_table_privilege({partial},'cp6_main_owner_v1.release_reservation_shares','SELECT,INSERT') AS "Value"
            """).SingleAsync());
        var hook = new ToolAssociationSqlHook();
        var lost = new CommitFault();
        await using var login = ReviewLoginContext(h, role, password, hook, lost);
        await using var peerLogin = ReviewLoginContext(h, role, password);
        await login.Database.OpenConnectionAsync();
        await peerLogin.Database.OpenConnectionAsync();
        var business = h with { Db = login };
        var peer = h with { Db = peerLogin };
        Assert.True(await login.Database.SqlQueryRaw<bool>("""
            SELECT NOT r.rolsuper AND NOT r.rolbypassrls AND current_user=session_user
              AND has_table_privilege('cp6_main_owner_v1.release_reservation_shares','INSERT')
              AND NOT has_table_privilege('cp6_main_owner_v1.release_reservation_shares','UPDATE,DELETE,TRUNCATE')
              AND NOT has_table_privilege('public','cp6_main_owner_v1.release_reservation_shares','SELECT,INSERT')
              AND NOT has_table_privilege('cp6_main_owner_v1.release_use_versions','INSERT,UPDATE')
              AND NOT has_table_privilege('cp6_mes_execution_v1.intents','INSERT,UPDATE')
              AND NOT has_table_privilege('public."T_WorkOrder"','INSERT,UPDATE,DELETE')
              AS "Value" FROM pg_catalog.pg_roles r WHERE r.rolname=current_user
            """).SingleAsync());
        Assert.Equal(before.RequestBytes, (await ExecutionOwner(business).ReadAsync(first.ExecutionRequestKey, default)).Original!.RequestBytes);
        Assert.Equal(f.Signed.Authorization, (await PermitOwner(business, f.Files, f.Clock).Read(f.Scope.DispatchId, 3, default)).Authorization);
        var one = Reservations(business, f);
        var two = Reservations(peer, f);
        var c = ReservationCommand(f, first);
        var bytes = ReservationBytes(c);
        var withoutMes = c with { Intent = first with { ExecutionRequestKey = "CP22-PREPARE", ReservedRoot = Guid.NewGuid() } };
        Assert.Equal("EXECUTION_INTENT_NOT_OBSERVED", await Denied(() => one.BindAsync(ReservationBytes(withoutMes), default), 409));
        Assert.Null((await one.ReserveAsync(bytes, default, preview: true)).Receipt);
        Assert.Equal("REL_RESERVATION_BINDING_REQUIRED", await Denied(() => one.ReserveAsync(bytes, default), 409));
        var bindings = await Task.WhenAll(one.BindAsync(bytes, default), two.BindAsync(bytes, default));
        Assert.Equal(bindings[0].InputDigest, bindings[1].InputDigest);
        Assert.Null((await two.ReadAsync(first, default)).Receipt);
        var attempts = 0;
        const string journalInsert = "INSERT INTO cp6_main_owner_v1.operations";
        void Fault(int count, string statement = "INSERT INTO cp6_main_owner_v1.release_reservation_shares",
            TaskCompletionSource? afterRetry = null)
        {
            attempts = 0;
            hook.Before = async sql =>
            {
                if (!sql.CommandText.Contains(statement)) return;
                if (Interlocked.Increment(ref attempts) <= count) await RaiseToolSerialization(sql);
                else afterRetry?.TrySetResult();
            };
        }
        Fault(2);
        Assert.Equal("TECHNICAL_RETRY", await Denied(() => one.ReserveAsync(bytes, default), 503));
        Assert.Equal(2, attempts);
        Assert.Null((await two.ReadAsync(first, default)).Receipt);
        var retryInserting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Fault(1, afterRetry: retryInserting);
        lost.Armed = true;
        var unknown = Denied(() => one.ReserveAsync(bytes, default), 503);
        // 等首份写入实际重试，再由另一登录提交同一原件，覆盖首次写入的竞争。
        await Task.WhenAny(retryInserting.Task, unknown);
        var concurrent = two.ReserveAsync(bytes, default);
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await unknown);
        hook.Before = null;
        var concurrentReceipt = (await concurrent).Receipt!;
        var held = (await two.ReadAsync(first, default)).Receipt!;
        Assert.Equal(held.Reference, concurrentReceipt.Reference);
        Assert.Equal(held.Reference, (await one.ReserveAsync(bytes, default)).Receipt!.Reference);
        Assert.Equal(new[] { "2", "2.125", "2" }, held.Shares.Select(s => s.Pending));
        Assert.All(held.Shares, s => Assert.Equal((s.Granted, "0", "0"), (s.Pending, s.Covered, s.Released)));
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() => two.ReserveAsync([.. bytes, 32], default), 409));
        var different = c with { Measures = [c.Measures[0] with { Maximum = "3" }, .. c.Measures.Skip(1)] };
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() => two.ReserveAsync(ReservationBytes(different), default), 409));

        var next = c with { Intent = second };
        Assert.Equal("REL_RESERVATION_BASIS_REQUIRED", await Denied(() => one.BindAsync(ReservationBytes(next with { MeterOwner = Guid.Empty }), default), 422));
        var mismatched = next with { Authorization = c.Authorization with { Digest = new string('0', 64) } };
        Assert.Equal("REL_RESERVATION_SCOPE_CHANGED", await Denied(() => one.BindAsync(ReservationBytes(mismatched), default), 412));
        Fault(1, journalInsert);
        await one.BindAsync(ReservationBytes(next), default);
        Assert.Equal(2, attempts);
        hook.Before = null;
        Assert.Equal("REL_RESERVATION_LIMIT_EXCEEDED", await Denied(() => one.ReserveAsync(ReservationBytes(next), default), 409));
        Assert.Null((await two.ReadAsync(second, default)).Receipt);
        var reduced = next with { Measures = [c.Measures[0], c.Measures[1], c.Measures[2] with { Maximum = "1" }] };
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() => one.BindAsync(ReservationBytes(reduced), default), 409));
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() => one.ReserveAsync(ReservationBytes(reduced), default), 409));
        async Task<bool> Compete(ReleaseReservationService service, ExecutionIntentIdentity id)
        {
            var competing = reduced with { Intent = id };
            await service.BindAsync(ReservationBytes(competing), default);
            try { await service.ReserveAsync(ReservationBytes(competing), default); return true; }
            catch (OrderPriceCorrectionException e) when (e.Status == 409 && e.Message == "REL_RESERVATION_LIMIT_EXCEEDED") { return false; }
        }
        var winners = await Task.WhenAll(Compete(one, third), Compete(two, fourth));
        Assert.Single(winners.Where(v => v));
        var losing = winners[0] ? fourth : third;
        var winner = winners[0] ? third : fourth;
        Assert.Null((await one.ReadAsync(losing, default)).Receipt);
        Assert.Equal("REL_RESERVATION_CHANGED", await Denied(() => one.CloseAsync(new(losing, null), default), 412));
        var losingBytes = ReservationBytes(reduced with { Intent = losing });
        Assert.True((await one.CloseAsync(new(losing, null, MainOwnerOperationJournalV1.Digest(losingBytes)), default)).Closed);
        Assert.Equal("REL_RESERVATION_CLOSED", await Denied(() => two.ReserveAsync(losingBytes, default), 409));
        Assert.Equal("REL_RESERVATION_CHANGED", await Denied(() => one.CloseAsync(new(first, null), default), 412));
        var winningReceipt = (await one.ReadAsync(winner, default)).Receipt!;
        var winningExpected = new ReleaseReservationExpected(winner, winningReceipt.Reference);
        Fault(2, journalInsert);
        Assert.Equal("TECHNICAL_RETRY", await Denied(() => one.CloseAsync(winningExpected, default), 503));
        Assert.False((await two.ReadAsync(winner, default)).Closed);
        hook.Before = null;
        await one.CloseAsync(winningExpected, default);
        await using (var tx = await login.Database.BeginTransactionAsync())
        {
            var lease = await ScopeFence(business).AcquireAsync();
            Assert.Equal("REL_RESERVATION_CLOSED", await Denied(() => one.HoldForAdmissionAsync(login, lease, winningExpected, default), 409));
        }
        var expected = new ReleaseReservationExpected(first, held.Reference);
        var rootAttempts = new HashSet<Guid>();
        var failHead = true;
        hook.Before = async sql =>
        {
            if (failHead && sql.CommandText.Contains("SELECT snapshot AS"))
            {
                failHead = false;
                await RaiseToolSerialization(sql);
            }
        };
        await EngineeringIterationService.RetrySerialization(async () =>
        {
            await using var tx = await login.Database.BeginTransactionAsync();
            Assert.True(rootAttempts.Add(tx.TransactionId));
            var lease = await ScopeFence(business).AcquireAsync();
            var joined = await one.HoldForAdmissionAsync(login, lease, expected, default);
            hook.Before = null;
            Assert.Equal(held.Reference, (await joined.ConfirmAsync(default)).Reference);
            Assert.Equal(503, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                two.HoldForAdmissionAsync(login, lease, expected, default))).Status);
            await tx.CreateSavepointAsync("before_closure");
            const string closure = "Main.Plm.ReleaseReservation.Close.v1";
            await new MainOwnerOperationJournalV1(login).Store(closure, closure, first.ReservedRoot, h.User,
                MainOwnerOperationJournalV1.Encode(expected), expected, [first.ReservedRoot], new { simulated = true }, default);
            Assert.Equal("REL_RESERVATION_CLOSED", await Denied(() => joined.ConfirmAsync(default), 409));
            await tx.RollbackToSavepointAsync("before_closure");
            f.Clock.Current = f.Scope.Until;
            Assert.Equal("REL_OUTSIDE_WINDOW", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => joined.ConfirmAsync(default))).Message);
            f.Clock.Current = f.Scope.From.AddMinutes(1);
            // 真正的控制写者在另一连接排队，得到租约后再追加控制版本。
            var paused = PermitOwner(h, f.Files, f.Clock).Command(new(Guid.NewGuid(), f.Scope.DispatchId, 3, "SUSPEND", "暂停新增准入"), default);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                while (!await login.Database.SqlQueryRaw<bool>("""
                    SELECT EXISTS(SELECT FROM pg_catalog.pg_locks w WHERE NOT w.granted
                      AND pg_backend_pid()=ANY(pg_blocking_pids(w.pid))) AS "Value"
                    """).SingleAsync(timeout.Token)) await Task.Delay(25, timeout.Token);
            }
            finally { await tx.RollbackAsync(); }
            Assert.Equal("SUSPENDED", (await paused).State);
            return true;
        }, default);
        Assert.Equal(2, rootAttempts.Count);
        await using (var tx = await login.Database.BeginTransactionAsync())
        {
            var lease = await ScopeFence(business).AcquireAsync();
            Assert.Equal("REL_SUSPENDED", await Denied(() => one.HoldForAdmissionAsync(login, lease, expected, default), 409));
        }
        var sealedView = await two.CloseAsync(expected, default);
        Assert.True(sealedView.Closed);
        Assert.Equal(held.Reference, sealedView.Receipt!.Reference);
        Assert.True((await one.CloseAsync(expected, default)).Closed);
        Assert.Equal(held.Reference, (await one.ReserveAsync(bytes, default)).Receipt!.Reference);
        Assert.True((await mes.CloseAsync(first, default)).State == "CLOSED");
        var recovered = await one.ReadAsync(first, default);
        Assert.Equal(("CLOSED", "SUSPENDED", true), (recovered.IntentState, recovered.AuthorizationState, recovered.Closed));
        Assert.All(recovered.Receipt!.Shares, s => Assert.Equal((s.Granted, "0"), (s.Pending, s.Released)));
        Assert.Equal(6, await login.Database.SqlQueryRaw<int>(
            """SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.release_reservation_shares""").SingleAsync());
        Assert.Equal(0, await h.Db.WorkOrders.CountAsync() + await h.Db.Stocks.CountAsync() + await h.Db.WorkOrderMaterials.CountAsync());
        var artifact = Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!, "rel-reservation-chain.json");
        await File.WriteAllBytesAsync(artifact, JsonSerializer.SerializeToUtf8Bytes(new
        {
            data = "SIMULATED", f.Signed.Authorization, original = before.Identity, recovered,
            winner = (await two.ReadAsync(winner, default)).Receipt, losing, unobservedClaim = true
        }));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = ReleaseUsePolicy.Resource, FieldName = "Meter", Access = 3 });
        await h.Db.SaveChangesAsync();
        Assert.Equal("FIELD_READ_FORBIDDEN", await Denied(() => one.ReadAsync(first, default), 403));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0533_tenants_with_identical_execution_keys_cannot_use_each_others_original()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261201070000_MesExecutionIntent");
        await using var first = await SeedForDatabase(database);
        await using var second = await SeedForDatabase(database);
        var role = "rel_reserve_web_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await GrantReservationLogin(first, role, password);
        await first.Db.Database.ExecuteSqlRawAsync($"""
            GRANT SELECT ON cp6_authentication_v1.access_sessions,cp6_authentication_v1.session_evidence,
              cp6_authentication_v1.interactions,public."Sys_RefreshTokens",public."Sys_BrowserSessions",public."Sys_TenantSsoConfigs" TO {role};
            GRANT INSERT,SELECT("Id") ON public."Sys_OperLogs" TO {role};
            DO $log$ DECLARE seq regclass=pg_get_serial_sequence('public."Sys_OperLogs"','Id'); BEGIN
              IF seq IS NOT NULL THEN EXECUTE format('GRANT USAGE ON SEQUENCE %s TO {role}',seq); END IF;
            END $log$;
            """);
        await first.Db.Database.MigrateAsync();
        await using var httpLogin = ReviewLoginContext(first, role, password);
        var settings = await DocumentHostSettings(new ContentStore());
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        settings["RequirementEvaluation__EvidenceMode"] = "DEMO";
        settings["Security__Token__AccessTokenMinutes"] = "120";
        settings["Logging__LogLevel__Microsoft.AspNetCore.Hosting.Diagnostics"] = "Information";
        settings["JWT__Secret"] = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        // 登录会更新 IAM 原身份版本。先签发会话，再建立按该版本冻结的技术资格。
        Dictionary<string, string> cookies;
        await using (var issuer = await AuthenticationApiProcess.Start(first.Db.Database.GetConnectionString()!, settings,
            requestTimeout: TimeSpan.FromSeconds(120)))
            cookies = await Login(issuer, first);
        async Task<(ReleaseReservationService Owner, ExecutionIntentIdentity Identity, ReleaseReservationReceipt Receipt,
            ReservationFixture Fixture)> Setup(Harness h, ExecutionIntentIdentity? foreign = null)
        {
            var f = await SignedReservationSource(h);
            var identity = (await ExecutionOwner(h).RegisterAsync(ExecutionBytes(f.Request), default)).Original!.Identity;
            var service = Reservations(h, f);
            var command = ReservationCommand(f, identity);
            if (foreign != null)
            {
                settings["Storage__LocalRoot"] = (await DocumentHostSettings(f.Files))["Storage__LocalRoot"];
                await using var host = await AuthenticationApiProcess.Start(httpLogin.Database.GetConnectionString()!, settings,
                    requestTimeout: TimeSpan.FromMinutes(8));
                async Task<HttpResponseMessage> Send(string action, HttpRequestMessage request)
                {
                    var elapsed = Stopwatch.StartNew();
                    var reply = await host.Send(request);
                    var log = Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!, "rel-reservation-http.jsonl");
                    await File.AppendAllTextAsync(log, JsonSerializer.Serialize(new { action, status = (int)reply.StatusCode,
                        seconds = elapsed.Elapsed.TotalSeconds }) + Environment.NewLine);
                    return reply;
                }
                async Task<ReleaseReservationDecision> Post(string action)
                {
                    using var request = OperationsRequest(cookies, HttpMethod.Post, "/api/release-reservations/owner-v1/" + action, command);
                    using var response = await Send(action, request);
                    Assert.True(response.Headers.CacheControl?.NoStore);
                    return await DocumentHttpData<ReleaseReservationDecision>(response);
                }
                var preview = await Post("check");
                Assert.Equal(preview.InputDigest, (await Post("bind")).InputDigest);
                var result = await Post("reserve");
                Assert.Equal(preview.InputDigest, result.Receipt!.Reference.InputDigest);
                const string root = "/api/release-reservations/owner-v1";
                HttpRequestMessage OriginalRequest(ExecutionIntentIdentity observed) =>
                    OperationsRequest(cookies, HttpMethod.Get, root + "/original?executionRequestKey=" + observed.ExecutionRequestKey
                        + "&reservedRoot=" + observed.ReservedRoot + "&requestDigest=" + observed.RequestDigest);
                using var get = OriginalRequest(identity);
                using var read = await Send("original", get);
                var current = await DocumentHttpData<ReleaseReservationView>(read);
                Assert.Equal(result.Receipt.Reference, current.Receipt!.Reference);
                var absent = foreign with { ExecutionRequestKey = "EXEC-ABSENT", ReservedRoot = Guid.NewGuid() };
                var stale = identity with { RequestDigest = new string(identity.RequestDigest[0] == 'a' ? 'b' : 'a', 64) };
                async Task<(HttpStatusCode Status, JsonElement Body)> ErrorResponse(string action, HttpRequestMessage request)
                {
                    using (request)
                    using (var response = await Send(action, request))
                    {
                        Assert.True(response.Headers.CacheControl?.NoStore);
                        return (response.StatusCode, JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync()));
                    }
                }
                var foreignRead = await ErrorResponse("original-other-tenant", OriginalRequest(foreign));
                var absentRead = await ErrorResponse("original-absent", OriginalRequest(absent));
                var staleRead = await ErrorResponse("original-stale", OriginalRequest(stale));
                var missingWrites = new Dictionary<string, JsonElement>();
                foreach (var action in new[] { "check", "bind", "reserve", "close" })
                {
                    object payload = action == "close" ? new ReleaseReservationExpected(foreign, null) : command with { Intent = foreign };
                    var missing = await ErrorResponse(action + "-missing", OperationsRequest(cookies, HttpMethod.Post, root + "/" + action, payload));
                    Assert.Equal(HttpStatusCode.Conflict, missing.Status);
                    Assert.Equal("EXECUTION_INTENT_NOT_OBSERVED", missing.Body.GetProperty("message").GetString());
                    missingWrites.Add(action, missing.Body);
                }
                var r1Evidence = Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!, "r1-read-status.json");
                await File.WriteAllBytesAsync(r1Evidence, JsonSerializer.SerializeToUtf8Bytes(new
                {
                    ownStatus = (int)read.StatusCode,
                    foreignStatus = (int)foreignRead.Status, foreignBody = foreignRead.Body,
                    absentStatus = (int)absentRead.Status, absentBody = absentRead.Body,
                    staleStatus = (int)staleRead.Status, staleBody = staleRead.Body,
                    missingWrites
                }));
                Assert.Equal(HttpStatusCode.NotFound, foreignRead.Status);
                Assert.Equal(HttpStatusCode.NotFound, absentRead.Status);
                Assert.True(JsonElement.DeepEquals(foreignRead.Body, absentRead.Body));
                Assert.Equal(404, foreignRead.Body.GetProperty("code").GetInt32());
                Assert.Equal("EXECUTION_INTENT_NOT_OBSERVED", foreignRead.Body.GetProperty("message").GetString());
                Assert.Equal(HttpStatusCode.PreconditionFailed, staleRead.Status);
                Assert.Equal("EXECUTION_INTENT_CHANGED", staleRead.Body.GetProperty("message").GetString());
                using var close = OperationsRequest(cookies, HttpMethod.Post, root + "/close",
                    new ReleaseReservationExpected(identity, current.Receipt.Reference, current.Binding!.InputDigest));
                using var closed = await Send("close", close);
                var history = await DocumentHttpData<ReleaseReservationView>(closed);
                Assert.True(history.Closed);
                Assert.All(history.Receipt!.Shares, share => Assert.Equal(share.Granted, share.Pending));
                return (service, identity, result.Receipt, f);
            }
            var bytes = ReservationBytes(command);
            await service.BindAsync(bytes, default);
            var receipt = (await service.ReserveAsync(bytes, default)).Receipt!;
            return (service, identity, receipt, f);
        }
        var b = await Setup(second);
        var foreign = (await ExecutionOwner(second).RegisterAsync(ExecutionBytes(b.Fixture.Request with
        {
            ExecutionRequestKey = "EXEC-OTHER-TENANT", ScopeFrom = "2", ScopeTo = "4"
        }), default)).Original!.Identity;
        var a = await Setup(first, foreign);
        Assert.Equal(a.Identity.ExecutionRequestKey, b.Identity.ExecutionRequestKey);
        Assert.NotEqual(a.Receipt.Reference, b.Receipt.Reference);
        Assert.Equal("EXECUTION_INTENT_CHANGED", await Denied(() => a.Owner.ReadAsync(b.Identity, default), 412));
        Assert.Equal("EXECUTION_INTENT_CHANGED", await Denied(() => b.Owner.ReadAsync(a.Identity, default), 412));
        Assert.Equal(a.Receipt.Reference, (await a.Owner.ReadAsync(a.Identity, default)).Receipt!.Reference);
        Assert.All((await b.Owner.ReadAsync(b.Identity, default)).Receipt!.Shares, x => Assert.Equal(x.Granted, x.Pending));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0533_two_output_occurrences_share_one_manufacturing_range_and_independent_meter_bases()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var graph = await OutputSetup(h, singleOperation: true);
        var relation = (await OutputQualified(h, graph)).Version;
        var outputs = relation.Original.Wire.Outputs;
        Assert.Equal(2, outputs.Select(o => o.OutputOccurrenceId).Distinct().Count());
        Assert.Single(outputs.Select(o => o.GeneratingOperationOccurrenceId).Distinct());
        // 在 WP05-32／WP08-17 的消费边界提供模拟签署与意图，关系原件由真实工程 Owner 生成。
        var manifest = MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(graph.Manufacturing.Body));
        var baseline = new EngineeringSourceRefV1(EngineeringBaselineValuesV1.Owner, Guid.NewGuid(), "1", new string('a', 64));
        var trial = new EngineeringReleaseCommandV1(Guid.NewGuid(), baseline, manifest, "TRIAL", [graph.Manufacturing.Body.SiteRef!]);
        var primary = UseScope(trial, MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(trial)), DateTimeOffset.UtcNow,
            Guid.Parse(outputs[0].GeneratingOperationOccurrenceId));
        var amount = primary.Meter with { Profile = "REL-QUANTITY-ENTRY-v1", Unit = "kg", Maximum = "100" };
        var operation = primary.Meter with { Profile = "REL-OPERATION-OCCURRENCE-v1", Unit = "次", Maximum = "8" };
        var scope = primary with { AdditionalMeters = [amount, operation] };
        var permit = new ReleaseUseRef("Main.Plm.UseAuthorization.v1", Guid.NewGuid(), "3", new string('c', 64));
        var owner = Guid.NewGuid();
        var policy = UsePolicy(ReleaseUsePolicy.Required("TRIAL"), scope);
        var product = graph.Manufacturing.Body.ProductRef;
        var configuration = graph.Manufacturing.Body.ConfigurationRef!;
        var binding = MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new { baseline, manifest, configuration, relation.Reference }));
        var snapshot = new ReleaseUseSnapshot(scope.DispatchId, 3, "SIGNED", h.User, h.User, scope,
            new(configuration.Owner, configuration.Id, configuration.Version, configuration.Digest), new string('d', 64),
            policy, Guid.NewGuid(), owner, permit.Id, Guid.NewGuid(), [], Guid.NewGuid(), h.User, DateTimeOffset.UtcNow,
            "模拟独立签署", new(new(product.Owner, product.Id, product.Version, product.Digest), "INTERNAL", UseRef(relation.Reference), binding));
        var original = new ExecutionIntentRequest("TWO-OUTPUTS", new(h.Tenant, h.User, ScopeEnvironment, "DEMO"), scope.DispatchId,
            scope.DispatchDigest, trial.Baseline, trial.TechnicalManifestDigest, trial.TargetRefs[0], trial.Purpose, "0", "6", scope.Meter.Unit);
        var raw = ExecutionBytes(original);
        var intent = new ExecutionIntentOriginal(new(original.ExecutionRequestKey, Guid.NewGuid(), MainOwnerOperationJournalV1.Digest(raw)),
            h.User, DateTime.UtcNow, original, raw);
        var use = new ReleaseUseView(snapshot, [], permit);
        var command = new ReleaseReservationCommand(intent.Identity, permit, owner, [scope.Meter, amount with { Maximum = "80.125" }, operation with { Maximum = "1" }]);
        var shares = ReleaseReservationContract.Shares(intent, use, command);
        Assert.Equal(new[] { "6", "80.125", "1" }, shares.Select(x => x.Granted));
        Assert.Equal(shares, ReleaseReservationContract.Shares(intent, use,
            command with { Measures = command.Measures.Reverse().ToArray() }));
        foreach (var changed in new[] { original with { Site = original.Site with { Id = Guid.NewGuid() } },
            original with { Baseline = original.Baseline with { Digest = new string('0', 64) } },
            original with { Purpose = "PRODUCTION" }, original with { TechnicalManifestDigest = new string('f', 64) } })
            Assert.Equal("REL_RESERVATION_SCOPE_CHANGED", Assert.Throws<OrderPriceCorrectionException>(() =>
                ReleaseReservationContract.Shares(intent with { Request = changed }, use, command)).Message);
        Assert.Equal("REL_RESERVATION_EXECUTION_RANGE_MISMATCH", Assert.Throws<OrderPriceCorrectionException>(() =>
            ReleaseReservationContract.Shares(intent with { Request = original with { ScopeFrom = "0.5", ScopeTo = "6.5" } },
                use, command)).Message);
        foreach (var missing in new[] { amount with { Unit = "" }, amount with { Boundary = "" }, amount with { OccurrenceId = Guid.Empty },
            amount with { ObjectScope = "" }, amount with { Profile = "REL-UNIT-START-v1" } })
            Assert.Equal("REL_RESERVATION_BASIS_REQUIRED", Assert.Throws<OrderPriceCorrectionException>(() =>
                ReleaseReservationContract.Shares(intent, use, command with { Measures = [scope.Meter, missing, operation] })).Message);
        Assert.Throws<OrderPriceCorrectionException>(() => ReleaseReservationContract.Shares(intent, use,
            command with { Measures = [scope.Meter, amount, operation with { Maximum = "1.5" }] }));
        Assert.Throws<OrderPriceCorrectionException>(() => ReleaseReservationContract.Shares(intent, use, command with { MeterOwner = Guid.Empty }));
        Assert.Throws<OrderPriceCorrectionException>(() => ReleaseReservationContract.Shares(intent, use with
            { Snapshot = snapshot with { Policy = policy with { Observations = policy.Observations[..1] } } }, command));

        var ledger = new ReleaseReservationStore(h.Db, ScopeFence(h));
        const string qualification = "SIMULATED：按双输出关系在签认合同边界提供输入";
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await ScopeFence(h).AcquireAsync();
            await ledger.Bind(intent, command, ReservationBytes(command), qualification, default);
            await tx.CommitAsync();
        }
        ReleaseReservationReceipt written;
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var lease = await ScopeFence(h).AcquireAsync();
            written = await ledger.Create(lease, intent, use, command, ReservationBytes(command), qualification, default);
            await tx.CommitAsync();
        }
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var row = await new MainOwnerOperationJournalV1(h.Db).Read(ReleaseReservationStore.ReserveJournal, intent.Identity.ReservedRoot, default);
            var restored = await ledger.Receipt(row!, intent, default);
            Assert.Equal(shares, restored.Shares);
            Assert.Equal(written.Reference, restored.Reference);
            Assert.Equal(3, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.release_reservation_shares WHERE reserved_root={intent.Identity.ReservedRoot}
                """).SingleAsync());
        }
    }
}
