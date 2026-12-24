using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task AbortReportCommand(DbCommand command, string state)
    {
        await using var fail = command.Connection!.CreateCommand();
        fail.Transaction = command.Transaction;
        fail.CommandText = state switch
        {
            "40001" => "DO $$ BEGIN RAISE SQLSTATE '40001'; END $$;",
            "40P01" => "DO $$ BEGIN RAISE SQLSTATE '40P01'; END $$;",
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };
        await fail.ExecuteNonQueryAsync();
    }

    [CurrentPermissionPostgresFact]
    public Task WP1044_R1_restart_40001() => VerifyReportRestart("40001");

    [CurrentPermissionPostgresFact]
    public Task WP1044_R1_restart_40P01() => VerifyReportRestart("40P01");

    private async Task VerifyReportRestart(string state)
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        var warehouse = await SeedReportCenter(h);
        var owner = await AnalyticsAuthority(h);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var pool = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).FirstAsync();
        var id = Guid.NewGuid();
        var input = ReportInput(pool);
        var seen = new List<Guid>();
        var authorized = new HashSet<Guid>();
        hook.Before = async cmd =>
        {
            if (cmd.CommandText.Contains("WITH field_subject"))
                authorized.Add(h.Db.Database.CurrentTransaction!.TransactionId);
            if (!cmd.CommandText.Contains("pg_current_xact_id()::text AS \"Value\"")) return;
            seen.Add(h.Db.Database.CurrentTransaction!.TransactionId);
            if (seen.Count == 1) await AbortReportCommand(cmd,state);
        };
        var report = await reports.CreateAsync(id,input);
        hook.Before = null;
        Assert.Equal(3,seen.Distinct().Count());
        Assert.All(seen, tx => Assert.Contains(tx,authorized));
        Assert.Equal(id,report.OperationId);
        Assert.Equal(input.PoolIds,report.Request.PoolIds);
        Assert.Equal(report.Digest,(await reports.ReadAsync(id)).Digest);
        var exportId = Guid.NewGuid();
        var receipt = await reports.ExportAsync(exportId,id,"JSON");
        var bytes = await reports.DownloadAsync(exportId);
        Assert.Equal(receipt.ByteCount,bytes.LongLength);
        Assert.Equal(receipt.Sha256,Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        using var doc = JsonDocument.Parse(bytes);
        Assert.Equal(report.TotalRows,doc.RootElement.GetProperty("rows").GetArrayLength());
        Assert.Equal(report.Digest,doc.RootElement.GetProperty("metadata").GetProperty("digest").GetString());
        Assert.Equal(receipt,await reports.ResumeExportAsync(exportId));
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ExportAsync(exportId,id,"CSV"))).Status);
        await RevokePhysicalGrant(h,"wms-report-center","analytics.evidence");
        foreach (var read in new Func<Task>[] { () => reports.ResumeAsync(id), () => reports.ResumeExportAsync(exportId),
            () => reports.DownloadAsync(exportId), () => reports.ReadExportAsync(exportId), () => reports.ReadAsync(Guid.NewGuid()) })
            Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(read)).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_R1_abort_twice_before_and_after_registration()
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        var warehouse = await SeedReportCenter(h);
        var owner = await AnalyticsAuthority(h);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var pool = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).FirstAsync();
        foreach (var enrolled in new[] { false, true })
        {
            var id = Guid.NewGuid();
            var attempts = 0;
            hook.Before = async cmd =>
            {
                if (!cmd.CommandText.Contains("pg_current_xact_id()::text AS \"Value\"")) return;
                if (++attempts > (enrolled ? 1 : 0)) await AbortReportCommand(cmd,"40001");
            };
            var aborted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.CreateAsync(id,ReportInput(pool)));
            hook.Before = null;
            Assert.Equal(503,aborted.Status);
            Assert.Equal(enrolled ? "REPORT_REGISTERED_RETRY" : "TECHNICAL_RETRY",aborted.Message);
            Assert.Equal(enrolled ? 3 : 2,attempts);
            Assert.Equal(enrolled ? 202 : 404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(id))).Status);
            Assert.Equal(enrolled ? "REGISTERED" : "NOT_REGISTERED",
                (await reports.ResolveAsync(id,ReportInput(pool))).State);
            Assert.Equal(id,(await reports.CreateAsync(id,ReportInput(pool))).OperationId);
            var exportId = Guid.NewGuid();
            attempts = 0;
            hook.Before = async cmd =>
            {
                if (!cmd.CommandText.Contains("pg_current_xact_id()::text AS \"Value\"")) return;
                if (++attempts > (enrolled ? 1 : 0)) await AbortReportCommand(cmd,"40P01");
            };
            var exportFailure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ExportAsync(exportId,id,"CSV"));
            hook.Before = null;
            Assert.Equal(enrolled ? "REPORT_REGISTERED_RETRY" : "TECHNICAL_RETRY",exportFailure.Message);
            Assert.Equal(enrolled ? 3 : 2,attempts);
            Assert.Equal(enrolled ? "REGISTERED" : "NOT_REGISTERED",
                (await reports.ResolveExportAsync(exportId,new(id,"CSV"))).State);
            var file = enrolled ? await reports.ResumeExportAsync(exportId) : await reports.ExportAsync(exportId,id,"CSV");
            Assert.Equal(exportId,file.OperationId);
        }
    }

    private sealed class ReportCommitObserver : DbTransactionInterceptor
    {
        public Func<Task>? AfterCommit;
        public Func<Task>? AfterRollback;
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => AfterCommit?.Invoke() ?? Task.CompletedTask;
        public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => AfterRollback?.Invoke() ?? Task.CompletedTask;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_R1_rollback_failure_and_lost_commit_never_restart()
    {
        var commands = new CommandHook();
        var observer = new ReportCommitObserver();
        await using var h = await Seed(commands,observer);
        var warehouse = await SeedReportCenter(h);
        var owner = await AnalyticsAuthority(h);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var pool = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).FirstAsync();
        foreach (var committed in new[] { false,true })
        {
            var id = Guid.NewGuid();
            var writes = 0;
            commands.Before = async cmd =>
            {
                if (!cmd.CommandText.Contains("pg_current_xact_id()::text AS \"Value\"")) return;
                writes++;
                if (!committed) await AbortReportCommand(cmd,"40001");
            };
            if (committed)
                observer.AfterCommit = () => throw new InvalidOperationException("模拟提交后回包丢失",
                    new Npgsql.PostgresException("模拟其他操作中止","ERROR","ERROR","40001"));
            else
                observer.AfterRollback = () => throw new IOException("模拟回滚确认丢失");
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.CreateAsync(id,ReportInput(pool)));
            commands.Before = null;
            observer.AfterCommit = observer.AfterRollback = null;
            Assert.Equal("REPORT_OUTCOME_UNKNOWN",failure.Message);
            Assert.Equal(1,writes);
            Assert.Equal(committed ? 202 : 404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(id))).Status);
            if (committed) Assert.Equal(id,(await reports.ResumeAsync(id)).OperationId);
        }
    }

    private static async Task<byte[]> ReportMissingBody(OrderPriceCorrectionException error)
    {
        var controller = new object();
        var context = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var executing = new ActionExecutingContext(context, [], new Dictionary<string, object?>(), controller);
        var executed = new ActionExecutedContext(context, [], controller) { Exception = error };
        await new OrderOwnerResultAttribute().OnActionExecutionAsync(executing, () => Task.FromResult(executed));
        var result = Assert.IsType<ObjectResult>(executed.Result);
        Assert.Equal(404,result.StatusCode);
        Assert.Equal("no-store",context.HttpContext.Response.Headers.CacheControl.ToString());
        return JsonSerializer.SerializeToUtf8Bytes(result.Value);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_R1_source_second_page_revocation_matches_missing()
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        var f = await PhysicalReturnSetup(h,originalRoot:false,quantity:110m);
        await ReceiveAt(f,"0","100",DateTimeOffset.UtcNow.AddMinutes(-1));
        var warehouse = await SeedReportCenter(h,199,0);
        var owner = await AnalyticsAuthority(h);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var ids = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse || s.LocationCd == "RMA-Q").Select(s => s.Id).ToArrayAsync();
        Assert.Equal(200,ids.Length);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(Guid.NewGuid()));
        var transactions = new HashSet<Guid>();
        var revoked = false;
        hook.Before = async cmd =>
        {
            // 已提交登记和首页。续页事务取授权锁前，由独立连接撤销库存查询动作。
            if (!cmd.CommandText.Contains("cp6_authentication_v1.acquire()") ||
                !transactions.Add(h.Db.Database.CurrentTransaction!.TransactionId) || transactions.Count != 3) return;
            await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            var cutId = await writer.Database.SqlQuery<Guid>($"""
                SELECT cut_id AS "Value" FROM cp6_stock_posting_v1.source_cuts
                WHERE tenant_id={h.Tenant} AND actor_id={h.User}
                """).SingleAsync();
            var cut = await new StockSourceCutStoreV1(writer,h.User).Read(cutId,default);
            Assert.NotNull(cut!.Page(null).NextCursor);
            var menu = await writer.Sys_Menus.Where(m => m.MenuKey == "wms-stock").Select(m => m.MenuId).SingleAsync();
            Assert.Equal(1,await writer.Sys_RoleActions.Where(a => a.RoleId == 72 && a.MenuId == menu &&
                a.ActionCode == "query").ExecuteDeleteAsync());
            revoked = true;
        };
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reports.CreateAsync(Guid.NewGuid(),ReportInput(ids[0]) with { PoolIds = ids }));
        Assert.True(revoked);
        Assert.Equal(3,transactions.Count);
        Assert.Equal(await ReportMissingBody(missing),await ReportMissingBody(denied));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_R1_history_withdrawn_after_export()
    {
        await using var h = await Seed();
        var warehouse = await SeedReportCenter(h);
        var owner = await AnalyticsAuthority(h);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var pool = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).FirstAsync();
        var original = await reports.CreateAsync(Guid.NewGuid(),ReportInput(pool));
        var past = await reports.CreateAsync(Guid.NewGuid(),ReportInput(pool) with { Mode = "ORIGINAL_KNOWN",
            OriginalOperationId = original.OperationId, AsOf = original.AsOf.AddDays(-1) });
        var file = await reports.ExportAsync(Guid.NewGuid(),past.OperationId,"CSV");
        var bytes = await reports.DownloadAsync(file.OperationId);
        Assert.Equal(file.ByteCount,bytes.LongLength);
        Assert.Equal(file.Sha256,Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        Assert.Equal(file.RowCount,System.Text.Encoding.UTF8.GetString(bytes).Split("\r\n").Count(s => s.StartsWith("\"数量\",")));
        await RevokePhysicalGrant(h,"wms-report-center","analytics.history");
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(Guid.NewGuid()));
        foreach (var read in new Func<Task>[] { () => reports.ReadAsync(past.OperationId), () => reports.ResumeAsync(past.OperationId),
            () => reports.DownloadAsync(file.OperationId), () => reports.ResumeExportAsync(file.OperationId),
            () => reports.PageAsync(past.OperationId,Guid.NewGuid()) })
            Assert.Equal(await ReportMissingBody(missing),await ReportMissingBody(await Assert.ThrowsAsync<OrderPriceCorrectionException>(read)));
        Assert.Equal(original.Digest,(await reports.ReadAsync(original.OperationId)).Digest);
    }
}
