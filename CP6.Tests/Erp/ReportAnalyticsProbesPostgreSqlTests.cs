using System.Net;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1044_savepoints_top_level_rollback_and_later_commit_are_not_prior_evidence()
    {
        await using var h = await Seed();
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        const string owner = "Main.Wms.Analytics.v1/probe";
        var journal = new MainOwnerOperationJournalV1(h.Db);
        async Task Stage(Guid id)
        {
            var writer = await h.Db.Database.SqlQueryRaw<string>("""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync();
            await journal.Store(owner,"analytics.v1",id,h.User,[1],new { id },[id],new { writer },default);
        }
        Task<bool> Visible(Guid id) => ReportAnalyticsOwnerV1.Committed(h.Db,h.User,owner,id,default);
        Task<bool> Other(Guid id) => ReportAnalyticsOwnerV1.Committed(observer,h.User,owner,id,default);
        var one = Guid.NewGuid();
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("report_before");
            await Stage(one);
            Assert.False(await Visible(one));
            await tx.RollbackToSavepointAsync("report_before");
            Assert.Null(await journal.Read(owner,one,default));
            await Stage(one);
            await tx.ReleaseSavepointAsync("report_before");
            Assert.False(await Visible(one));
            Assert.False(await Other(one));
            await tx.RollbackAsync();
        }
        Assert.False(await Other(one));
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await Stage(one);
            await using var before = await observer.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
            Assert.False(await Other(one));
            await tx.CommitAsync();
            Assert.False(await Other(one));
            await before.CommitAsync();
        }
        Assert.True(await Other(one));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_ops_cards_header_identity_local_day_and_independent_failure()
    {
        await using var h = await Seed();
        var owner = await AnalyticsAuthority(h);
        var warehouse = await SeedReportCenter(h);
        var id = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).FirstAsync();
        var site = await PhysicalSite(h,warehouse);
        var day = DateTime.SpecifyKind(DateTime.UtcNow.Date,DateTimeKind.Unspecified);
        foreach (var status in new[] {0,1,2,3,9})
            h.Db.InboundOrders.Add(new() { InboundNo = "REP-IN-" + status, WarehouseCd = warehouse,
                Status = status, ExpectedArrivalDate = day });
        foreach (var status in new[] {0,1,2,3,4,9})
            h.Db.OutboundOrders.Add(new() { OutboundNo = "REP-OUT-" + status, WarehouseCd = warehouse,
                OutboundType = 2, Status = status, PlannedDate = day });
        h.Db.OutboundOrders.Add(new() { OutboundNo = "REP-OUT-OTHER", WarehouseCd = warehouse,
            OutboundType = 1, Status = 1, PlannedDate = day });
        foreach (var status in new[] {1,3,4})
            h.Db.StockTakes.Add(new() { StockTakeNo = "REP-ST-" + status, TargetWarehouseCd = warehouse,
                Status = status, PlannedDate = day.AddDays(-2) });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var calendars = Options.Create(new AnalyticsCalendarsV1 { Sites = [new(h.Tenant,site,"UTC","SIMULATED-SITE-DAY/1")] });
        var service = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner),calendars);
        var original = await service.CreateAsync(Guid.NewGuid(),ReportInput(id));
        Assert.Equal(new int?[] {2,3,2,1},original.Cards.Select(c => c.Count));
        Assert.All(original.Cards,c => Assert.NotNull(c.MembershipDigest));
        await h.Db.InboundOrders.Where(x => x.WarehouseCd == warehouse).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status,9));
        Assert.Equal(2,(await service.ReadAsync(original.OperationId)).Cards[0].Count);
        await RevokePhysicalGrant(h,"wms-inbound-order","query");
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.ReadAsync(original.OperationId))).Status);
        var next = await service.CreateAsync(Guid.NewGuid(),ReportInput(id));
        Assert.Equal(new int?[] {null,3,2,1},next.Cards.Select(c => c.Count));
        Assert.Equal("SCOPE_UNAVAILABLE",next.Cards[0].Reason);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_http_no_store_strict_request_original_and_revoked_body()
    {
        await using var h = await Seed();
        await AnalyticsAuthority(h);
        var warehouse = await SeedReportCenter(h);
        var pool = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).FirstAsync();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var session = await Login(host,h);
        const string path = "api/wms/report-center/analytics-v1/reports/";
        var id = Guid.NewGuid();
        async Task<byte[]> Scope(HttpStatusCode expected, Guid? report = null)
        {
            var route = "api/wms/report-center/analytics-v1/scope" + (report == null ? "" : $"?reportId={report:D}");
            using var message = OperationsRequest(session,HttpMethod.Get,route,null);
            using var response = await host.Send(message);
            Assert.Equal(expected,response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        async Task<byte[]> Check(HttpMethod method, Guid operation, HttpStatusCode expected, object? request = null,
            bool resolve = false, bool export = false, bool retire = false)
        {
            var route = (export ? path.Replace("/reports/","/exports/") : path) + operation.ToString("D").ToUpperInvariant();
            using var message = OperationsRequest(session,method,route + (retire ? "/retire" : resolve ? "/resolve" : ""),request);
            if (method == HttpMethod.Post) message.Headers.Add("Idempotency-Key",operation.ToString("D"));
            using var response = await host.Send(message);
            Assert.Equal(expected,response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var body = ReportInput(pool);
        await Check(HttpMethod.Post,id,HttpStatusCode.BadRequest,new { request = body, unexpected = true });
        var first = await Check(HttpMethod.Post,id,HttpStatusCode.OK,body);
        Assert.Equal(first,await Check(HttpMethod.Get,id,HttpStatusCode.OK));
        using var initialScope = JsonDocument.Parse(await Scope(HttpStatusCode.OK));
        using var snapshotScope = JsonDocument.Parse(await Scope(HttpStatusCode.OK,id));
        using var page = JsonDocument.Parse(first);
        var initial = initialScope.RootElement.GetProperty("data");
        var current = snapshotScope.RootElement.GetProperty("data");
        Assert.Equal(h.Tenant,initial.GetProperty("tenantId").GetGuid());
        Assert.Equal(h.User,initial.GetProperty("actorId").GetGuid());
        Assert.Equal(JsonValueKind.Null,initial.GetProperty("reportId").ValueKind);
        Assert.Equal(JsonValueKind.Null,initial.GetProperty("digest").ValueKind);
        Assert.Matches("^[a-f0-9]{64}$",initial.GetProperty("revision").GetString()!);
        Assert.Equal(initial.GetProperty("revision").GetString(),current.GetProperty("revision").GetString());
        Assert.Equal(id,current.GetProperty("reportId").GetGuid());
        Assert.Equal(page.RootElement.GetProperty("data").GetProperty("digest").GetString(),current.GetProperty("digest").GetString());
        var another = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse && s.Id != pool).Select(s => s.Id).SingleAsync();
        await Check(HttpMethod.Post,id,HttpStatusCode.Conflict,body with { PoolIds = [another] });
        await Check(HttpMethod.Post,id,HttpStatusCode.NotFound,body with { PoolIds = [Guid.NewGuid()] });
        await Check(HttpMethod.Post,Guid.NewGuid(),HttpStatusCode.UnprocessableEntity,body with
            { PoolIds = Enumerable.Range(0,201).Select(_ => Guid.NewGuid()).ToArray() });
        var missing = await Check(HttpMethod.Get,Guid.NewGuid(),HttpStatusCode.NotFound);
        Assert.Equal(missing,await Scope(HttpStatusCode.NotFound,Guid.NewGuid()));
        async Task Resolve(Guid operation, object request, string state, bool export = false)
        {
            var bytes = await Check(HttpMethod.Post,operation,HttpStatusCode.OK,request,true,export);
            using var doc = JsonDocument.Parse(bytes);
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(operation,data.GetProperty("operationId").GetGuid());
            Assert.Equal(state,data.GetProperty("state").GetString());
            Assert.Equal(export ? "exports" : "reports",data.GetProperty("resource").GetString());
            Assert.Equal(JsonSerializer.Serialize(request,new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                data.GetProperty("body").GetRawText());
            output.WriteLine("WP1044_RESOLUTION " + System.Text.Encoding.UTF8.GetString(bytes));
        }
        var wrong = ReportInput(Guid.NewGuid());
        var unregistered = Guid.NewGuid();
        Assert.Equal(missing,await Check(HttpMethod.Post,unregistered,HttpStatusCode.NotFound,wrong));
        await Resolve(unregistered,wrong,"REJECTED_BEFORE_REGISTRATION");
        await Resolve(Guid.NewGuid(),body,"NOT_REGISTERED");
        Assert.Equal(missing,await Check(HttpMethod.Get,unregistered,HttpStatusCode.NotFound));
        await Resolve(id,body,"REGISTERED");
        await Check(HttpMethod.Post,id,HttpStatusCode.Conflict,ReportInput(another),true);
        await Check(HttpMethod.Post,id,HttpStatusCode.BadRequest,new { body, unexpected = true },true);
        var exportId = Guid.NewGuid();
        var exportBody = new AnalyticsExportRequestV1(id,"CSV");
        await Resolve(exportId,exportBody,"NOT_REGISTERED",true);
        await Check(HttpMethod.Post,exportId,HttpStatusCode.OK,exportBody,export:true);
        await Resolve(exportId,exportBody,"REGISTERED",true);
        await Check(HttpMethod.Post,exportId,HttpStatusCode.Conflict,exportBody with { Format = "JSON" },true,true);
        foreach (var file in new[] { false,true })
        {
            var spare = Guid.NewGuid();
            object input = file ? exportBody : body;
            var result = await Check(HttpMethod.Post,spare,HttpStatusCode.OK,input,export:file,retire:true);
            Assert.Equal(result,await Check(HttpMethod.Post,spare,HttpStatusCode.OK,input,true,file));
            await Resolve(spare,input,"RETIRED",file);
            await Check(HttpMethod.Post,spare,HttpStatusCode.Conflict,input,export:file);
            var registered = file ? exportId : id;
            Assert.Equal(await Check(HttpMethod.Post,registered,HttpStatusCode.OK,input,true,file),
                await Check(HttpMethod.Post,registered,HttpStatusCode.OK,input,export:file,retire:true));
        }
        await RevokePhysicalGrant(h,"wms-report-center","analytics.aggregate");
        Assert.Equal(missing,await Scope(HttpStatusCode.NotFound));
        Assert.Equal(missing,await Scope(HttpStatusCode.NotFound,id));
        Assert.Equal(missing,await Check(HttpMethod.Get,id,HttpStatusCode.NotFound));
        Assert.Equal(missing,await Check(HttpMethod.Post,id,HttpStatusCode.NotFound,body));
        foreach (var op in new[] { id,Guid.NewGuid() })
            Assert.Equal(missing,await Check(HttpMethod.Post,op,HttpStatusCode.NotFound,body,true));
        foreach (var op in new[] { exportId,Guid.NewGuid() })
            Assert.Equal(missing,await Check(HttpMethod.Post,op,HttpStatusCode.NotFound,exportBody,true,true));
        foreach (var op in new[] { id,Guid.NewGuid() })
            Assert.Equal(missing,await Check(HttpMethod.Post,op,HttpStatusCode.NotFound,body,retire:true));
        foreach (var op in new[] { exportId,Guid.NewGuid() })
            Assert.Equal(missing,await Check(HttpMethod.Post,op,HttpStatusCode.NotFound,exportBody,export:true,retire:true));
    }

    [Fact]
    public void WP1044_formula_prefix_text_and_partitioned_exact_totals()
    {
        foreach (var value in new[] { "=1+1", " +1", "\t-1", " @SUM", "\r\n＝1", "\uFEFF＋2", "－3", "＠4" })
            Assert.StartsWith("\"'",ReportAnalyticsOwnerV1.CsvText(value));
        Assert.Equal("\"a,\"\"b\"\"\"",ReportAnalyticsOwnerV1.CsvText("a,\"b\""));
        var row = new AnalyticsRowV1(Guid.NewGuid(),"W","L","P","","SELF",null,"EA","1","LOCATION",null,
            "9999999999999.99999999",null,null,"UNKNOWN",null,"UNKNOWN",null,null,"UNKNOWN");
        var totals = ReportAnalyticsProjectionV1.Totals([row,row,row with {Unit="KG"},row with {UnitVersion="2"},
            row with {Owner="VMI",OwnerCode="S1"},row with {Owner="UNKNOWN"}]);
        Assert.Equal(4,totals.Length);
        Assert.Equal("19999999999999.99999998",totals[0].Quantity);
        Assert.Null(ReportAnalyticsProjectionV1.Totals([row,row with { Quantity = null,QuantityReason="UNKNOWN" }])[0].Quantity);
        Assert.Equal("END_CUMULATIVE_LE_V1",ReportAbcPolicyV1.Version);
        Assert.Equal("A",ReportAbcPolicyV1.Grade(800,1000));
        Assert.Equal("B",ReportAbcPolicyV1.Grade(950,1000));
        Assert.Equal("C",ReportAbcPolicyV1.Grade(1000,1000));
        Assert.Null(ReportAbcPolicyV1.Grade(0,0));
        Assert.Null(ReportAbcPolicyV1.Grade(-5,100));
    }
}
