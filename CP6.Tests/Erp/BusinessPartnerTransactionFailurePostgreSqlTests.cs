using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using PartnerHttpResult = CP6.Core.Services.Erp.BusinessPartnerWorkspaceV1.HttpResult;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class PartnerRollbackProbe(bool loseReply) : DbTransactionInterceptor
    {
        public int Count { get; private set; }

        public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Count++;
            if (loseReply) throw new IOException("模拟数据库回滚确认丢失");
            return Task.CompletedTask;
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData("40001", false, false, false)]
    [InlineData("40001", true, false, false)]
    [InlineData("40P01", false, false, false)]
    [InlineData("40P01", true, false, false)]
    [InlineData("55P03", true, false, false)]
    [InlineData("57014", true, false, false)]
    [InlineData("40001", true, true, false)]
    [InlineData("40P01", false, true, false)]
    [InlineData("40001", true, false, true)]
    [InlineData("40001", true, true, true)]
    [InlineData("40P01", false, false, true)]
    public async Task Partner_transaction_formal_command_uses_confirmed_outcome_before_dynamic_action(
        string sqlState, bool wrapped, bool loseReply, bool profile)
    {
        var hook = new CommandHook();
        var rollback = new PartnerRollbackProbe(loseReply);
        await using var h = await Seed(hook, rollback);
        await ProvisionWorkspace(h);
        var controller = new BusinessPartnerWorkspaceController(
            UseWorkspace(h, h.Db, new EphemeralDataProtectionProvider()))
        {
            ControllerContext = new ControllerContext { HttpContext = h.Http }
        };
        h.Http.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("D");
        var input = UseElement(new { preview = new { previewId = Guid.NewGuid() } });
        var before = rollback.Count;
        var roots = 0;
        var previewReads = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("FROM main_bp.previews")) previewReads++;
            // 在预览读取和动态动作选择之前中止原事务，原始异常仍会经过真实执行策略。
            if (!command.CommandText.Contains("cp6_authentication_v1.acquire()")) return Task.CompletedTask;
            roots++;
            Exception error = new PostgresException("模拟根语句中止", "ERROR", "ERROR", sqlState);
            if (wrapped) error = new InvalidOperationException("模拟执行策略包装", error);
            if (wrapped && profile) error = new DbUpdateException("模拟多层异常", error);
            throw error;
        };
        IActionResult? response = null;
        var escaped = await Record.ExceptionAsync(async () =>
        {
            response = profile ? await controller.Profile(input, default) : await controller.Create(input, default);
        });
        hook.Before = null;
        var counts = await FormalCounts(h);
        output.WriteLine($"root={roots} rollback={rollback.Count - before} originals={string.Join(',', counts)} preview={previewReads}");
        Assert.Equal(1, roots);
        Assert.Equal(before + 1, rollback.Count);
        Assert.Equal(new int[6], counts);
        Assert.Null(escaped);
        // 仅资料命令的已知序列化中止才可读取原预览判断是否需要整笔重试。
        Assert.Equal(profile && !loseReply && sqlState == "40001" ? 1 : 0, previewReads);
        var result = Assert.IsType<JsonResult>(response);
        var problem = JsonSerializer.SerializeToElement(result.Value);
        Assert.Equal(503, result.StatusCode);
        Assert.Equal(loseReply ? "OPERATIONS_OUTCOME_UNKNOWN" : "TECHNICAL_RETRY", problem.GetProperty("code").GetString());
        Assert.Equal(loseReply ? "QUERY_ORIGINAL" : "RETRY_SAME_KEY", problem.GetProperty("retry").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task Partner_transaction_business_denial_keeps_its_code_even_with_a_database_cause()
    {
        await using var h = await Seed();
        await GrantBusinessPartnerIdentity(h);
        await GrantPartnerActions(h, "add");
        var rejected = new OrderPriceCorrectionException("COMMAND_IDEMPOTENCY_CONFLICT", 409,
            new PostgresException("模拟已判定的业务冲突", "ERROR", "ERROR", "40001"));
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            PartnerAuthority(h).ExecuteAsync<bool>(PartnerResource, "add", true, (_, _) => throw rejected));
        Assert.Same(rejected, error);
        Assert.Empty(await h.Db.BusinessPartners.AsNoTracking().ToArrayAsync());
    }

    private sealed class PartnerCommitReplyProbe : DbTransactionInterceptor
    {
        public Func<Task>? AfterCommit { get; set; }
        public int Hits { get; private set; }
        public bool RejectBeforeCommit { get; set; }
        public List<(string Phase, DbTransaction Transaction, Guid Id)> Events { get; } = [];

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Events.Add(("before", transaction, eventData.TransactionId));
            if (RejectBeforeCommit) throw new PostgresException("模拟提交前回调失败", "ERROR", "ERROR", "40001");
            return new(result);
        }

        public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Action == "Commit") Events.Add(("error", transaction, eventData.TransactionId));
            return Task.CompletedTask;
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Events.Add(("after", transaction, eventData.TransactionId));
            if (AfterCommit is not { } fail) return Task.CompletedTask;
            AfterCommit = null;
            Hits++;
            return fail();
        }
    }

    // 用当前主体、真实资料版本与隔离库银行根构造可触发绑定重试的预览。完整绑定另由供方银行专项验证。
    private async Task<JsonElement> PartnerBindingPreview(Harness h, IDataProtectionProvider protection)
    {
        await ProvisionWorkspace(h);
        var partner = await CreateUsePartner(h, protection);
        var actors = await SeedGlBoard(h, "r2", "supplier-bank", UseLegal);
        var id = Guid.NewGuid();
        var bank = Guid.NewGuid();
        var digest = new string('a', 64);
        var original = UseElement(new
        {
            bpId = partner.Id, expectedRevision = "1", changes = Array.Empty<object>(), relationChanges = Array.Empty<object>(),
            financeLinkChanges = new[] { new { kind = "PAYMENT_BANK", reference = new
            {
                owner = "FIN-MASTER", id = bank, version = Guid.NewGuid(), digest, purpose = "BP_PAYMENT_BANK_REFERENCE"
            } } },
            reason = "模拟本人银行绑定"
        });
        var cipher = protection.CreateProtector(BusinessPartnerWorkspaceV1.ProfileOwner, h.Tenant.ToString("D"),
            "preview", id.ToString("D")).Protect(JsonSerializer.SerializeToUtf8Bytes(original));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.roots(tenant_id,ledger_id,id,code,master_kind)
              VALUES({h.Tenant},{actors.Ledger},{bank},'SIM-R2','SUPPLIER_BANK');
            INSERT INTO main_bp.previews(tenant_id,preview_id,actor_id,legal_entity_key,scope_revision,operation,
                permission_version,intent_hash,source_hash,candidate_hash,protected_body,bp_id,expires_at,can_apply)
              VALUES({h.Tenant},{id},{h.User},{UseLegal},1,'PROFILE_APPLY','sim',{digest},{digest},{digest},
                     {cipher},{partner.Id},clock_timestamp()+interval '10 minutes',true)
            """);
        h.Db.ChangeTracker.Clear();
        return UseElement(new { preview = new { previewId = id } });
    }

    [TenantManagementPostgresTheory]
    [InlineData("io-40001")]
    [InlineData("io")]
    [InlineData("io-40P01")]
    [InlineData("aggregate")]
    [InlineData("callback-wrapper")]
    [InlineData("callback-direct")]
    [InlineData("callback-command")]
    [InlineData("rollback-lost")]
    public async Task Partner_commit_boundary_unknown_never_repeats_bank_dispatch(string mode)
    {
        var commit = new PartnerCommitReplyProbe();
        var rollback = new PartnerRollbackProbe(mode == "rollback-lost");
        var hook = new CommandHook();
        await using var h = await Seed(commit, rollback, hook);
        var protection = new EphemeralDataProtectionProvider();
        var body = await PartnerBindingPreview(h, protection);
        var workspace = UseWorkspace(h, h.Db, protection);
        var owner = OwnedUseAuthority(h, h.Db);
        var controller = new BusinessPartnerWorkspaceController(workspace)
        {
            ControllerContext = new ControllerContext { HttpContext = h.Http }
        };
        h.Http.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("D");
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await observer.Database.OpenConnectionAsync();
        var xids = new List<string>();
        var previews = 0;
        string? callbackState = null;
        var priorRollbacks = rollback.Count;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("FROM main_bp.previews")) previews++;
            return Task.CompletedTask;
        };
        static PostgresException Sql(string state) => new("模拟数据库诊断", "ERROR", "ERROR", state);
        commit.AfterCommit = async () =>
        {
            if (mode == "callback-command")
            {
                // 另一连接的真实服务端错误不能证明本次提交失败。
                await using var other = observer.Database.GetDbConnection().CreateCommand();
                other.CommandText = "DO $$ BEGIN RAISE EXCEPTION '模拟回调语句失败' USING ERRCODE='40001'; END $$";
                try { await other.ExecuteNonQueryAsync(); }
                catch (PostgresException error) { callbackState = error.SqlState; throw; }
                throw new InvalidOperationException("预期回调语句失败");
            }
            throw mode switch
            {
                "io" => new IOException("提交回包丢失"),
                "io-40001" => new IOException("提交回包丢失", Sql("40001")),
                "io-40P01" => new IOException("提交回包丢失", Sql("40P01")),
                "aggregate" => new AggregateException(Sql("40001"), new IOException("提交回包丢失")),
                "callback-wrapper" => new InvalidOperationException("提交回调失败", Sql("40001")),
                "callback-direct" => Sql("40001"),
                _ => new InvalidOperationException("不应到达提交后回调")
            };
        };
        // 只替换业务体以观察每个真实事务，保留 Owner、银行重试判断和控制器响应映射。
        Task<PartnerHttpResult> Execute() => owner.ExecuteAsync(PartnerResource, "profile-query", true, async (_, ct) =>
        {
            xids.Add(await h.Db.Database.SqlQueryRaw<string>("""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync(ct));
            if (mode == "rollback-lost") throw Sql("40001");
            return new PartnerHttpResult(new { observed = true });
        });
        var response = await RunPartnerBinding(controller, workspace, body, Execute);
        var states = new List<string>();
        foreach (var xid in xids)
            states.Add(await observer.Database.SqlQuery<string>($"""SELECT pg_xact_status({xid}::xid8) AS "Value" """).SingleAsync());
        var result = Assert.IsType<JsonResult>(response);
        var problem = UseElement(result.Value);
        var code = problem.TryGetProperty("code", out var errorCode) ? errorCode.GetString() : "SUCCESS";
        output.WriteLine($"mode={mode} calls={xids.Count} tx={string.Join(',', states)} previews={previews} code={code}");
        if (mode == "callback-command") Assert.Equal("40001", callbackState);
        Assert.Equal(mode == "rollback-lost" ? 0 : 1, commit.Hits);
        if (mode == "rollback-lost") Assert.Equal(priorRollbacks + 1, rollback.Count);
        Assert.Equal(mode == "rollback-lost" ? "aborted" : "committed", Assert.Single(states));
        Assert.Equal(0, previews);
        Assert.Equal(503, result.StatusCode);
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", code);
        Assert.Equal("QUERY_ORIGINAL", problem.GetProperty("retry").GetString());
    }

    private static Task<IActionResult> RunPartnerBinding(BusinessPartnerWorkspaceController controller,
        BusinessPartnerWorkspaceV1 workspace, JsonElement body, Func<Task<PartnerHttpResult>> execute)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var apply = typeof(BusinessPartnerWorkspaceV1).GetMethod("ApplyWithBankRetry", flags)!
            .CreateDelegate<Func<JsonElement, Func<Task<PartnerHttpResult>>, CancellationToken, Task<PartnerHttpResult>>>(workspace);
        var run = typeof(BusinessPartnerWorkspaceController).GetMethod("Run", flags)!
            .CreateDelegate<Func<Func<Task<PartnerHttpResult>>, Task<IActionResult>>>(controller);
        return run(() => apply(body, execute, default));
    }

    [TenantManagementPostgresTheory]
    [InlineData("forward-npgsql")]
    [InlineData("forward-ef")]
    [InlineData("before-40001")]
    [InlineData("own-commit")]
    [InlineData("own-limit")]
    public async Task Partner_commit_boundary_retries_only_the_current_driver_commit(string mode)
    {
        const string rejectAtCommit = """
            CREATE TEMP TABLE partner_commit_probe(i int) ON COMMIT DROP;
            CREATE FUNCTION pg_temp.reject_partner_commit() RETURNS trigger LANGUAGE plpgsql AS $$
              BEGIN RAISE EXCEPTION '模拟提交被拒绝' USING ERRCODE='40001'; END $$;
            CREATE CONSTRAINT TRIGGER reject_partner_commit AFTER INSERT ON partner_commit_probe
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION pg_temp.reject_partner_commit();
            INSERT INTO partner_commit_probe VALUES(1);
            """;
        const string xidSql = """SELECT pg_current_xact_id()::text AS "Value" """;
        var probe = new PartnerCommitReplyProbe();
        var hook = new CommandHook();
        await using var h = await Seed(probe, hook);
        var protection = new EphemeralDataProtectionProvider();
        var body = await PartnerBindingPreview(h, protection);
        var workspace = UseWorkspace(h, h.Db, protection);
        var owner = OwnedUseAuthority(h, h.Db);
        var controller = new BusinessPartnerWorkspaceController(workspace)
        {
            ControllerContext = new ControllerContext { HttpContext = h.Http }
        };
        h.Http.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("D");
        var tenant = new TenantContext { CurrentTenantId = h.Tenant };
        await using var observer = server.Context(tenant);
        await observer.Database.OpenConnectionAsync();
        await using var other = server.Context(tenant);
        var forward = mode is "forward-npgsql" or "forward-ef";
        await using var foreign = forward ? await other.Database.BeginTransactionAsync() : null;
        string? foreignId = null;
        Task? forwarded = null;
        if (foreign != null)
        {
            foreignId = await other.Database.SqlQueryRaw<string>(xidSql).SingleAsync();
            await other.Database.ExecuteSqlRawAsync(rejectAtCommit);
            // 原样返回另一笔提交的任务，不通过 await 或包装异常改变传播路径。
            probe.AfterCommit = () => forwarded = mode == "forward-npgsql"
                ? foreign.GetDbTransaction().CommitAsync() : foreign.CommitAsync();
        }
        probe.Events.Clear();
        probe.RejectBeforeCommit = mode == "before-40001";
        var previews = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("FROM main_bp.previews")) previews++;
            return Task.CompletedTask;
        };
        var ids = new List<string>();
        var attempts = new List<(DbTransaction Native, Guid Id)>();
        Task<PartnerHttpResult> Execute() => owner.ExecuteAsync(PartnerResource, "profile-query", true, async (_, ct) =>
        {
            var current = h.Db.Database.CurrentTransaction!;
            attempts.Add((current.GetDbTransaction(), current.TransactionId));
            ids.Add(await h.Db.Database.SqlQueryRaw<string>(xidSql).SingleAsync(ct));
            if (mode == "own-limit" || mode == "own-commit" && ids.Count == 1)
                await h.Db.Database.ExecuteSqlRawAsync(rejectAtCommit, ct);
            return new PartnerHttpResult(new { observed = true });
        });
        var response = Assert.IsType<JsonResult>(await RunPartnerBinding(controller, workspace, body, Execute));
        var result = UseElement(response.Value);
        Task<string> State(string xid) => observer.Database.SqlQuery<string>(
            $"""SELECT pg_xact_status({xid}::xid8) AS "Value" """).SingleAsync();
        var states = new List<string>();
        foreach (var id in ids) states.Add(await State(id));
        if (foreignId != null)
        {
            Assert.DoesNotContain(foreignId, ids);
            Assert.Equal("aborted", await State(foreignId));
            Assert.Equal("40001", Assert.IsType<PostgresException>(forwarded?.Exception?.InnerException).SqlState);
        }
        var code = result.TryGetProperty("code", out var value) ? value.GetString() : "SUCCESS";
        var retry = result.TryGetProperty("retry", out var hint) ? hint.GetString() : "NONE";
        output.WriteLine($"mode={mode} calls={attempts.Count} tx={string.Join(',', states)} previews={previews} status={response.StatusCode ?? 200} code={code} retry={retry}");
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(forward ? 1 : 0, probe.Hits);
        Assert.Null(h.Db.Database.CurrentTransaction);
        Assert.Equal(System.Data.ConnectionState.Closed, h.Db.Database.GetDbConnection().State);
        Assert.Equal(attempts.Select(x => x.Id), probe.Events.Where(e => e.Phase == "before").Select(e => e.Id));
        Assert.All(probe.Events, e => Assert.Same(Assert.Single(attempts, x => x.Id == e.Id).Native, e.Transaction));
        if (mode == "own-commit")
        {
            Assert.Equal(new[] { "aborted", "committed" }, states);
            Assert.Equal(new[] { "before", "error", "before", "after" }, probe.Events.Select(e => e.Phase));
            Assert.Equal(1, previews);
            Assert.Equal(200, response.StatusCode ?? 200);
            Assert.True(result.GetProperty("observed").GetBoolean());
            return;
        }
        var exhausted = mode == "own-limit";
        Assert.Equal(exhausted ? 3 : 1, attempts.Count);
        Assert.All(states, state => Assert.Equal(forward ? "committed" : "aborted", state));
        Assert.Equal(exhausted ? 1 : 0, previews);
        Assert.Equal(503, response.StatusCode);
        Assert.Equal(exhausted ? "TECHNICAL_RETRY" : "OPERATIONS_OUTCOME_UNKNOWN", code);
        Assert.Equal(exhausted ? "RETRY_SAME_KEY" : "QUERY_ORIGINAL", retry);
        Assert.Equal(forward ? new[] { "before", "after", "error" } :
            Enumerable.Repeat(new[] { "before", "error" }, attempts.Count).SelectMany(x => x), probe.Events.Select(e => e.Phase));
    }
}
