using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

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
}
