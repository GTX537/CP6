using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1044_R2_future_cutoff_before_enrollment_and_legacy_recovery()
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h, originalRoot:false, quantity:110m);
        await ReceiveAt(f,"0","100",DateTimeOffset.UtcNow.AddDays(-1));
        var pool = await h.Db.Stocks.Where(s => s.LocationCd == "RMA-Q").Select(s => s.Id).SingleAsync();
        var owner = await AnalyticsAuthority(h);
        var root = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT root_id AS "Value" FROM cp6_stock_posting_v1.root_legs WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        var controls = new SimulatedAnalyticsControls(h,pool,root);
        var reads = new StockOperationsService(h.Db,owner,null,controls);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,reads);
        var now = await h.Db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT statement_timestamp() AS "Value" """).SingleAsync();
        var body = ReportInput(pool,await AnalyticsContext(reads,reports,pool,"MOVE")) with
            { Mode = "RESTATED", AsOf = now.AddDays(2) };
        var id = Guid.NewGuid();
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.CreateAsync(id,body));
        Assert.Equal("REPORT_TIME_OUTSIDE_CUT",error.Message);
        var refused = await reports.ResolveAsync(id,body);
        Assert.Equal("REJECTED_BEFORE_REGISTRATION",refused.State);
        Assert.Equal(error.Message,refused.Reason);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(id))).Status);

        // 用旧版登记的原始结构和真实库存切点，重现升级前已经固定的将来时间。
        var legacy = Guid.NewGuid();
        var cutId = Guid.NewGuid();
        var environment = await h.Db.Database.SqlQueryRaw<Guid>(
            """SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton""").SingleAsync();
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var writer = await h.Db.Database.SqlQueryRaw<string>("""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync();
            var intent = new { Id = legacy, Request = body, CutId = cutId, Anchor = pool,
                Original = (StockSourceManifestV1?)null, Epoch = new string('a',64) };
            await new MainOwnerOperationJournalV1(h.Db).Store($"Main.Wms.Analytics.v1/{environment:D}/{h.User:D}/request",
                "analytics.v1",legacy,h.User,MainOwnerOperationJournalV1.Encode(body),intent,[pool],new { writer },default);
            await tx.CommitAsync();
        }
        Assert.Equal(202,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(legacy))).Status);
        var source = await reads.CaptureSourceCutAsync(new(cutId,[pool],body.Context!.RequestedUse,200,null,
            "EFFECTIVE_RESTATED",body.AsOf));
        Assert.True(source.Manifest.ObservedAt < body.AsOf);
        await AssertFixedRejection(new ReportCenterService(h.Db,owner),reports,legacy,body,"REPORT_TIME_OUTSIDE_CUT");
        var corrected = body with { AsOf = now };
        Assert.Equal("REPORT_INPUT_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => reports.CreateAsync(legacy,corrected))).Message);
        Assert.NotEqual(legacy,(await reports.CreateAsync(Guid.NewGuid(),corrected)).OperationId);
        controls.Revoked = true;
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(Guid.NewGuid()));
        foreach (var action in new Func<Task>[] { () => reports.ReadAsync(legacy), () => reports.ResumeAsync(legacy),
            () => reports.ResolveAsync(legacy,body), () => reports.CreateAsync(legacy,body) })
            Assert.Equal(await ReportMissingBody(absent),await ReportMissingBody(await Assert.ThrowsAsync<OrderPriceCorrectionException>(action)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_R2_frozen_source_limit_survives_lookup_and_resume()
    {
        await using var h = await Seed();
        var warehouse = await SeedReportCenter(h,2,0);
        var owner = await AnalyticsAuthority(h);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var pools = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).OrderBy(s => s.ProductCd).Select(s => s.Id).ToArrayAsync();
        for (var i = 0; i <= StockSourceFactsV1.Limit; i++)
            h.Db.StockTransactions.Add(new() { TxnNo = warehouse + i.ToString("D5"), TxnType = "IN",
                WarehouseCd = warehouse, LocationCd = "A", ProductCd = "P00000", LotNo = "", Qty = 1, TxnDateTime = new(2026,1,1) });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(20001,await h.Db.StockTransactions.CountAsync(t => t.WarehouseCd == warehouse));
        var id = Guid.NewGuid();
        var body = ReportInput(pools[0]);
        var first = await Assert.ThrowsAsync<AnalyticsReportRejectedExceptionV1>(() => reports.CreateAsync(id,body));
        Assert.Equal("REPORT_LIMIT",first.Decision.Reason);
        var cutId = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT cut_id AS "Value" FROM cp6_stock_posting_v1.source_cuts
            WHERE tenant_id={h.Tenant} AND actor_id={h.User}
            """).SingleAsync();
        var cut = await new StockSourceCutStoreV1(h.Db,h.User).Read(cutId,default);
        Assert.Equal("STOCK_SOURCE_LIMIT",cut!.Manifest.Reason);
        await AssertFixedRejection(new ReportCenterService(h.Db,owner),reports,id,body,"REPORT_LIMIT");
        Assert.Equal(pools[1],(await reports.CreateAsync(Guid.NewGuid(),ReportInput(pools[1]))).Request.PoolIds.Single());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_R2_late_original_and_retirement_are_serialized_for_both_resources()
    {
        await using var h = await Seed();
        var warehouse = await SeedReportCenter(h);
        var owner = await AnalyticsAuthority(h);
        var original = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        const string backend = """SELECT pg_backend_pid() AS "Value" """;
        Assert.NotEqual(await h.Db.Database.SqlQueryRaw<int>(backend).SingleAsync(),
            await other.Database.SqlQueryRaw<int>(backend).SingleAsync());
        var otherOwner = await AnalyticsAuthority(h with { Db = other });
        var edit = new ReportAnalyticsOwnerV1(other,otherOwner,new StockOperationsService(other,otherOwner));
        var pools = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).ToArrayAsync();
        var input = ReportInput(pools[0]);
        var page = await original.CreateAsync(Guid.NewGuid(),input);
        var export = new AnalyticsExportRequestV1(page.OperationId,"CSV");
        foreach (var file in new[] { false,true })
        foreach (var late in new[] { false,true })
        {
            var id = Guid.NewGuid();
            var replacement = Guid.NewGuid();
            Task SubmitOld() => file ? original.ExportAsync(id,page.OperationId,"CSV") : original.CreateAsync(id,input);
            async Task<string> Resolve() => file ? (await edit.ResolveExportAsync(id,export)).State :
                (await edit.ResolveAsync(id,input)).State;
            async Task<string> Retire() => file ? (await edit.RetireExportAsync(id,export)).State :
                (await edit.RetireAsync(id,input)).State;
            Assert.Equal("NOT_REGISTERED",await Resolve());
            if (!late) await SubmitOld();
            var state = await Retire();
            Assert.Equal(late ? "RETIRED" : "REGISTERED",state);
            Assert.Equal(state,await Resolve());
            Assert.Equal(state,await Retire());
            if (state == "RETIRED")
            {
                if (file) await edit.ExportAsync(replacement,page.OperationId,"JSON");
                else await edit.CreateAsync(replacement,ReportInput(pools[1]));
                Assert.Equal("REPORT_NUMBER_RETIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(SubmitOld)).Message);
            }
            else await SubmitOld();
            var kind = file ? "artifact" : "snapshot";
            var ids = new[] { id,replacement };
            var only = await h.Db.Database.SqlQuery<Guid>($"""
                SELECT operation_id AS "Value" FROM cp6_main_owner_v1.operations
                WHERE tenant_id={h.Tenant} AND actor_id={h.User} AND operation_id=ANY({ids})
                    AND owner LIKE {"%/" + kind}
                """).SingleAsync();
            Assert.Equal(late ? replacement : id,only);
        }
    }

    private async Task AssertFixedRejection(ReportCenterService service, ReportAnalyticsOwnerV1 reports,
        Guid id, AnalyticsRequestV1 body, string reason)
    {
        var result = await reports.ResolveAsync(id,body);
        Assert.Equal("REJECTED",result.State);
        Assert.Equal(id,result.OperationId);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var wire = JsonSerializer.Serialize(AnalyticsResponseV1.Create(result),options);
        output.WriteLine("WP1044_REJECTED " + wire);
        using var doc = JsonDocument.Parse(wire);
        Assert.Equal(reason,doc.RootElement.GetProperty("data").GetProperty("reason").GetString());
        var controller = new ReportCenterController(service) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        controller.Request.Headers["Idempotency-Key"] = id.ToString("D");
        var input = JsonSerializer.SerializeToElement(body,options);
        foreach (var read in new Func<Task<IActionResult>>[] { () => controller.ReadAnalytics(id,null,reports,default),
            () => controller.ResumeAnalytics(id,reports,default), () => controller.CreateAnalytics(id,input,reports,default),
            () => controller.ResolveAnalytics(id,input,reports,default), () => controller.ReadAnalytics(id,null,reports,default) })
        {
            var response = Assert.IsType<JsonResult>(await read());
            Assert.Equal(wire,JsonSerializer.Serialize(response.Value,options));
        }
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.PageAsync(id,Guid.NewGuid()))).Status);
        Assert.Equal("REJECTED",(await reports.RetireAsync(id,body)).State);
    }
}
