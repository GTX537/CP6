using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1044_committed_intent_only_lost_reply_pages_and_tenant_boundary()
    {
        var fault = new CommitFault();
        await using var h = await Seed(fault);
        var warehouse = await SeedReportCenter(h, 102, 0);
        var owner = await AnalyticsAuthority(h);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var pools = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).ToArrayAsync();
        var request = ReportInput(pools[0]) with { PoolIds = pools };
        var id = Guid.NewGuid();
        fault.Armed = true;
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.CreateAsync(id,request));
        Assert.Equal(503,error.Status);
        Assert.False(fault.Armed);
        Assert.Equal(202,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(id))).Status);
        var page = await reports.ResumeAsync(id);
        Assert.Equal(102,page.TotalRows);
        Assert.All(page.Rows, row => Assert.Null(row.Quantity));
        var second = await reports.PageAsync(id,page.NextCursor!.Value);
        var rows = page.Rows.Concat(second.Rows).ToArray();
        Assert.Equal(102, rows.Length);
        Assert.Equal(pools.Order(),rows.Select(row => row.PoolId).Order());
        Assert.Equal(page.Digest,second.Digest);
        Assert.Null(second.NextCursor);
        Assert.Contains(rows,r => r.Owner == "UNKNOWN");
        var duplicate = await reports.CreateAsync(id, request with { PoolIds = pools.Reverse().ToArray() });
        Assert.Equal(page.Digest,duplicate.Digest);
        var other = await reports.CreateAsync(Guid.NewGuid(),ReportInput(pools[0]));
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reports.PageAsync(other.OperationId,page.NextCursor))).Status);
        var artifact = await reports.ExportAsync(Guid.NewGuid(),id,"JSON");
        using var export = JsonDocument.Parse(await reports.DownloadAsync(artifact.OperationId));
        Assert.Equal(rows.Length,export.RootElement.GetProperty("rows").GetArrayLength());
        Assert.Equal(422,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.CreateAsync(Guid.NewGuid(),
            request with { PoolIds = Enumerable.Range(0,5001).Select(_ => Guid.NewGuid()).ToArray() }))).Status);
        await using var foreign = await Seed();
        await SeedReportCenter(foreign);
        var external = await AnalyticsAuthority(foreign);
        var outside = new ReportAnalyticsOwnerV1(foreign.Db,external,new StockOperationsService(foreign.Db,external));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => outside.ReadAsync(Guid.NewGuid()));
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => outside.ReadAsync(id));
        Assert.Equal(404,denied.Status);
        Assert.Equal(await StockOwnerErrorBody(missing),await StockOwnerErrorBody(denied));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "wms-report-center", FieldName = "OwnerCd", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var masked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(id));
        Assert.Equal(await StockOwnerErrorBody(missing),await StockOwnerErrorBody(masked));
        await h.Db.WmsRoleScopes.Where(g => g.RoleId == 72).ExecuteUpdateAsync(s => s.SetProperty(g => g.WarehouseCd,"NONE"));
        foreach (var key in new[] { id,Guid.NewGuid() })
        {
            var empty = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(key));
            Assert.Equal(await StockOwnerErrorBody(missing),await StockOwnerErrorBody(empty));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_catalog_forward_keeps_roles_and_business_originals()
    {
        await using var h = await Seed();
        await AnalyticsAuthority(h,analytics:false);
        var warehouse = await SeedReportCenter(h);
        var menuId = await h.Db.Sys_Menus.Where(m => m.MenuKey == "wms-report-center").Select(m => m.MenuId).SingleAsync();
        var roles = await h.Db.Sys_RoleActions.Where(a => a.MenuId == menuId).Select(a => a.Id).OrderBy(i => i).ToArrayAsync();
        Task<string[]> Originals() => h.Db.Database.SqlQuery<string>($"""
            SELECT md5(to_jsonb(s)::text) AS "Value" FROM public."T_Stock" s
            WHERE s."TenantId"={h.Tenant} AND s."WarehouseCd"={warehouse} ORDER BY s."Id"
            """).ToArrayAsync();
        var before = await Originals();
        var migration = new CP6.Persistence.PostgreSql.Migrations.Core.ReportAnalyticsActionsV1();
        foreach (var step in migration.UpOperations.Cast<SqlOperation>())
        {
            await h.Db.Database.ExecuteSqlRawAsync(step.Sql);
            await h.Db.Database.ExecuteSqlRawAsync(step.Sql);
        }
        Assert.Equal(3,await h.Db.Sys_MenuActions.CountAsync(a => a.MenuId == menuId && a.ActionCode.StartsWith("analytics.")));
        Assert.Equal(roles,await h.Db.Sys_RoleActions.Where(a => a.MenuId == menuId).Select(a => a.Id).OrderBy(i => i).ToArrayAsync());
        Assert.Equal(before,await Originals());
    }

    [CurrentPermissionPostgresFact]
    public Task WP1044_physical_100_ship_30_transit_and_consumed_preserve_signed_legs() => PhysicalReport(false);

    [CurrentPermissionPostgresFact]
    public Task WP1045_month_abc_age_transfer_and_original_export() => PhysicalReport(true);

    [CurrentPermissionPostgresFact]
    public Task WP1045_original_known_excludes_february_pool_from_january_abc() => PhysicalReport(true,"ORIGINAL_KNOWN");

    [CurrentPermissionPostgresFact]
    public Task WP1045_restated_excludes_february_pool_from_january_abc() => PhysicalReport(true,"RESTATED");

    // 仅批准隔离用例的三池重述用途，不虚构历史限制原件。
    private sealed class MonthEndUse(Harness h, Guid[] pools, StockRequestedUseV1 use) : IStockRestrictionCutSourceV1
    {
        public Task<bool> CanUseAsync(CP6Context db,OperationsAccessV1 reader,StockRequestedUseV1 requested,Guid[] ids,
            CancellationToken ct) => Task.FromResult(db.CurrentTenantId == h.Tenant && reader.ActorId == h.User &&
                reader.OwnsContext(db) && ids.SequenceEqual(pools) && requested == use);
        public Task<bool> CanDiscloseAsync(CP6Context db,OperationsAccessV1 reader,StockNativeSourceHeadV1 head,
            CancellationToken ct) => Task.FromResult(false);
        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db,OperationsAccessV1 reader,
            StockAvailabilityQuestionV1 question,StockCommittedCutV1 cut,CancellationToken ct) => Task.FromResult<StockRestrictionCoverageV1[]>([]);
    }

    private async Task PhysicalReport(bool analytics,string? history = null)
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h, originalRoot:false, quantity:100m);
        await EngineeringAction(h,"wms-stock","edit");
        var owner = await AnalyticsAuthority(h);
        var warehouse = await h.Db.Warehouses.SingleAsync(w => w.WarehouseCd == "W01");
        var location = await h.Db.Locations.SingleAsync(l => l.WarehouseCd == "W01" && l.LocationCd == "RMA-Q");
        var product = await h.Db.OutboundOrderDetails.Where(d => d.Id == Guid.Parse(f.Case.ShipmentLineId))
            .Select(d => d.ProductCd).SingleAsync();
        var movement = new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        var source = new SimulatedQuantitySource();
        var dimensions = f.Case.Dimensions;
        var unit = dimensions.BaseUomRef;
        var here = new ReturnStockPlaceV1("LOCATION",warehouse.Id,location.Id);
        var otherSite = await PhysicalSite(h,analytics ? "REP-W2" : "REPORT-SITE");
        var otherWarehouse = new CP6.Entity.DomainModels.Wms.Warehouse { WarehouseCd="REP-W2", WarehouseName="报表跨仓" };
        var localBin = new CP6.Entity.DomainModels.Wms.Location
            { WarehouseCd="W01", LocationCd="REP-L", AreaCd="A", LocationName="报表同仓" };
        var remoteBin = new CP6.Entity.DomainModels.Wms.Location
            { WarehouseCd="REP-W2", LocationCd="REP-R", AreaCd="A", LocationName="报表异仓" };
        h.Db.Warehouses.Add(otherWarehouse);
        h.Db.Locations.AddRange(localBin,remoteBin);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var sandbox = Guid.NewGuid();
        var at = new DateTimeOffset(2025,4,30,23,59,59,TimeSpan.Zero);
        FulfilmentRefV1 Ref(string name) => new(source.Producer,name,"1",RmaFormalStoreV1.Digest(name));
        ReturnStockPoolVersionV1[] expected = [];
        async Task<ReturnStockResultV1> Post(string kind,string quantity,object to,params ReturnStockSpanV1[] spans)
        {
            var id = Guid.NewGuid();
            var lineId = id.ToString("D");
            var wire = new ReturnStockWireSourceV1(source.Producer,"APPROVED",lineId,"1",lineId,"1");
            var basis = Ref(lineId);
            var allowance = Ref(lineId + "/allowance");
            var use = new ReturnStockUseV1(StockPostingManifestV1.Action(kind),dimensions.OriginPurposeRef,null,null);
            var sourceUse = new ReturnStockSourceUseV1(wire,allowance,unit,null);
            object line = kind switch
            {
                "RECEIPT" => new { clientLineKey = lineId, dimensions, destination = to, inputQuantity = quantity, sourceUse,
                    qualityBasis = new ReturnStockQualityV1("EXPLICIT_SKIP",Ref("qa")) },
                "ADJUSTMENT" => new { clientLineKey = lineId, direction = "LOSS", dimensions = (ReturnStockDimensionsV1?)null,
                    place = here, spans, inputQuantity = quantity, sourceUse, countOrDisposalDecision = Ref("COUNT") },
                "TRANSIT_DISPATCH" or "MOVE" => new { clientLineKey = lineId, spans, sourcePlace = here, destination = to,
                    inputQuantity = quantity, sourceUse, retainedClaimIds = Array.Empty<Guid>() },
                _ => new { clientLineKey = lineId, spans, sourcePlace = here, destination = to, inputQuantity = quantity, sourceUse,
                    reservationMode = "AUTHORIZED_FREE", claimSpends = Array.Empty<object>(), freeIssueAuthority = Ref("free") }
            };
            var leaf = analytics && kind == "SHIP" ? new ReturnStockOccurrenceV1(source.Producer,"same-shipment",lineId)
                : new ReturnStockOccurrenceV1(source.Producer,lineId,kind);
            var part = new ReturnStockPartV1(lineId,wire,leaf,quantity,unit,quantity,unit,
                allowance,StockPostingBusinessV1.Line(line));
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1",wire,kind,use.Action,at,
                [part],basis,new("SIMULATED-SITE",Ref("site"),Ref("site").Digest));
            var input = new ReturnStockPlanRequestV1(wire,Ref("manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
                at,use,expected,JsonSerializer.SerializeToElement(new {kind,lines=new[]{line}},RmaJson),"隔离报表专业来源");
            var plan = new ReturnStockPlanRefV1(id,"1",RmaFormalStoreV1.Digest(input));
            var places = new[] { here, to }.OfType<ReturnStockPlaceV1>().Distinct()
                .Select(p => new StockPostingPlaceAuthorityV1(p.WarehouseId,p.LocationId,
                    p.WarehouseId == warehouse.Id ? dimensions.SiteId : otherSite,Ref(p.LocationId.ToString("D")))).ToArray();
            source.Plans.Add(id,new(new(h.Tenant,h.User,ScopeEnvironment,analytics ? "REAL" : "DEMO",null!,analytics ? null : sandbox),plan,
                new(source.Producer,lineId),manifest,input,basis,
                [new(lineId,dimensions,product,dimensions.Lot.LotCode ?? "",null,allowance,unit,quantity,use,
                    Ref("purpose"),Ref("qa"),"RELEASED",Ref("free"),kind == "ADJUSTMENT" ? Ref("COUNT") : null,[],
                    places)],new Dictionary<FulfilmentRefV1,StockPostingConversionV1>()));
            var posted = await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
                (reader,t) => movement.PostSourceWithinOwnerAsync(reader,source,plan,id,t));
            expected = posted.Result!.PoolVersions;
            return posted.Result;
        }

        var external = new {kind="EXTERNAL",custodyReceiptRef=Ref("external")};
        if (history != null)
        {
            var february = new DateTimeOffset(2025,2,1,0,0,0,TimeSpan.Zero);
            var cutoff = february.AddTicks(-1);
            var pools = new List<Guid>();
            foreach (var (code,shipped) in new[] { ("A","80"),("B","20"),("C",null) })
            {
                product = code;
                dimensions = dimensions with { ProductRef = Ref(code) };
                expected = [];
                at = shipped == null ? february : february.AddDays(-2);
                var received = await Post("RECEIPT","100",here);
                pools.Add(Assert.Single(received.PoolVersions).PoolId);
                if (shipped != null)
                {
                    at = february.AddDays(-1);
                    await Post("SHIP",shipped,external,new ReturnStockSpanV1(Assert.Single(received.Roots).RootId,"0",shipped));
                }
            }
            var ids = pools.Order().ToArray();
            var use = new StockRequestedUseV1("MOVE",dimensions.OriginPurposeRef,null,null);
            var reader = new StockOperationsService(h.Db,owner,null,new MonthEndUse(h,ids,use));
            var calendar = Microsoft.Extensions.Options.Options.Create(new AnalyticsCalendarsV1 {
                Sites = [new(h.Tenant,await PhysicalSite(h,"W01"),"UTC","UTC/1")] });
            var service = new ReportAnalyticsOwnerV1(h.Db,owner,reader,calendar);
            var request = ReportInput(ids[0]) with { PoolIds = ids, Definition = "WAREHOUSE_ANALYTICS/2" };
            if (history == "ORIGINAL_KNOWN")
            {
                var original = await service.CreateAsync(Guid.NewGuid(),request);
                Assert.Equal("100.00000000",original.Analysis!.Months.Single(m => m.Product == "C").Closing);
                request = request with { OriginalOperationId = original.OperationId };
            }
            else
            {
                var cut = await reader.CaptureSourceCutAsync(new(Guid.NewGuid(),ids,use,Evaluation:"EFFECTIVE_RESTATED",EffectiveAt:cutoff));
                request = request with { Context = await service.UseAsync(cut.Manifest.CutId,ids[0]) };
            }
            var january = await service.CreateAsync(Guid.NewGuid(),request with { Mode = history, AsOf = cutoff });
            var analysis = january.Analysis!;
            var empty = Assert.Single(analysis.Months,m => m.Product == "C");
            Assert.All(new[] {empty.Opening,empty.Inbound,empty.Outbound,empty.Closing,empty.Returns,empty.TransferNet,empty.Adjustment},
                n => Assert.Equal("0.00000000",n));
            Assert.Null(empty.Reason);
            Assert.DoesNotContain(analysis.Abc,a => a.Product == "C");
            var ranked = analysis.Abc.Where(a => a.Metric == "QUANTITY").ToArray();
            Assert.Equal(["A","B"],ranked.Select(a => a.Product));
            Assert.Equal(["80.00000000","20.00000000"],ranked.Select(a => a.Score));
            Assert.All(ranked,a => Assert.Equal("100.00000000",a.Denominator));
            Assert.Equal([1,2],ranked.Select(a => a.Rank));
            Assert.Equal(["A","C"],ranked.Select(a => a.Grade));
            Assert.DoesNotContain("INCOMPLETE_DENOMINATOR",analysis.Reasons);
            return;
        }
        var root = Assert.Single((await Post("RECEIPT","100",here)).Roots).RootId;
        if (analytics)
        {
            foreach (var (start,end) in new[] { ("0","10"),("10","20"),("20","30") })
                await Post("SHIP","10",external,new ReturnStockSpanV1(root,start,end));
        }
        else await Post("SHIP","30",external,new ReturnStockSpanV1(root,"0","30"));
        var site = analytics ? await PhysicalSite(h,"W01") : Guid.Empty;
        var calendars = Microsoft.Extensions.Options.Options.Create(new AnalyticsCalendarsV1 {
            Sites = [new(h.Tenant,site,"UTC","UTC/1"),new(h.Tenant,otherSite,"America/New_York","NY/1")] });
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner),analytics ? calendars : null);
        var input = ReportInput(Assert.Single(expected).PoolId);
        var first = await reports.CreateAsync(Guid.NewGuid(),input);
        Assert.Equal("70.00000000",first.Rows.Single(r => r.Position == "LOCATION").Quantity);
        Assert.Equal("30.00000000",first.Rows.Single(r => r.Position == "EXTERNAL").Quantity);
        async Task<JsonElement> AtMonthEnd(AnalyticsPageV1 original)
        {
            var before = await h.Db.StockTransactions.CountAsync();
            var request = original.Request with { Definition = "WAREHOUSE_ANALYTICS/2", Mode = "ORIGINAL_KNOWN",
                AsOf = at.AddSeconds(1).AddTicks(-1), OriginalOperationId = original.OperationId };
            var report = await reports.CreateAsync(Guid.NewGuid(),request);
            Assert.Equal(original.Source.ContentDigest,report.Source.ContentDigest);
            Assert.Equal(report.Digest,(await reports.ReadAsync(report.OperationId)).Digest);
            Assert.Equal(before,await h.Db.StockTransactions.CountAsync());
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var response = JsonSerializer.SerializeToElement(AnalyticsResponseV1.Create(report),options);
            var metrics = response.GetProperty("data").GetProperty("analysis");
            var file = await reports.ExportAsync(Guid.NewGuid(),report.OperationId,"JSON");
            var bytes = await reports.DownloadAsync(file.OperationId);
            using var doc = JsonDocument.Parse(bytes);
            Assert.Equal(metrics.GetRawText(),doc.RootElement.GetProperty("analysis").GetRawText());
            var csv = await reports.ExportAsync(Guid.NewGuid(),report.OperationId,"CSV");
            Assert.Contains("END_CUMULATIVE_LE_V1", Encoding.UTF8.GetString(await reports.DownloadAsync(csv.OperationId)));
            return metrics;
        }
        if (analytics)
        {
            var metrics = await AtMonthEnd(first);
            var month = Assert.Single(metrics.GetProperty("months").EnumerateArray());
            Assert.Equal("0.00000000",month.GetProperty("returns").GetString());
            Assert.Equal(new[] { "0.00000000","100.00000000","30.00000000","70.00000000" },
                new[] { "opening","inbound","outbound","closing" }.Select(k => month.GetProperty(k).GetString()));
            Assert.Equal(2,metrics.GetProperty("abc").GetArrayLength());
            Assert.All(metrics.GetProperty("abc").EnumerateArray(), a => {
                Assert.Equal("C",a.GetProperty("grade").GetString());
                Assert.Equal(a.GetProperty("metric").GetString()=="FREQUENCY" ? "1" : "30.00000000",
                    a.GetProperty("score").GetString());
            });
            var age = Assert.Single(metrics.GetProperty("ranges").EnumerateArray());
            Assert.Equal("70.00000000",age.GetProperty("quantity").GetString());
            Assert.Equal("D0_30",age.GetProperty("bucket").GetString());
        }
        await Post("TRANSIT_DISPATCH","10",new {kind="TRANSIT",transitAccountRef=Ref("transfer")},new ReturnStockSpanV1(root,"30","40"));
        await Post("CONSUME","5",new {kind="CONSUMED",consumptionRef=Ref("consumed")},new ReturnStockSpanV1(root,"40","45"));
        var after = await reports.CreateAsync(Guid.NewGuid(),input);
        Assert.Equal("55.00000000",after.Rows.Single(r => r.Position == "LOCATION").Quantity);
        Assert.Equal("10.00000000",after.Rows.Single(r => r.Position == "TRANSIT").Quantity);
        Assert.Equal("5.00000000",after.Rows.Single(r => r.Position == "CONSUMED").Quantity);
        Assert.Equal(analytics ? 12 : 8,after.Evidence.Count(e => e.Kind == "MOVEMENT"));
        Assert.Equal(first.Digest,(await reports.ReadAsync(first.OperationId)).Digest);
        await Post("ADJUSTMENT","5",here,new ReturnStockSpanV1(root,"45","50"));
        await Post("MOVE","5",new ReturnStockPlaceV1("LOCATION",warehouse.Id,localBin.Id),new ReturnStockSpanV1(root,"50","55"));
        var local = input with { PoolIds = expected.Select(p => p.PoolId).Order().ToArray() };
        var same = await reports.CreateAsync(Guid.NewGuid(),local);
        Assert.Equal("50.00000000",same.Totals.Single(r => r.Position == "LOCATION").Quantity);
        Assert.Contains(same.Evidence,e => e.Position == "DIFFERENCE" && e.SignedQuantity == "5.00000000" &&
            same.Evidence.Any(a => a.LegId == e.OppositeLegId && a.SignedQuantity == "-5.00000000"));
        expected = expected.Where(p => p.PoolId == input.PoolIds[0]).ToArray();
        await Post("MOVE","10",new ReturnStockPlaceV1("LOCATION",otherWarehouse.Id,remoteBin.Id),new ReturnStockSpanV1(root,"55","65"));
        var remote = ReportInput(expected.Single(p => p.PoolId != input.PoolIds[0]).PoolId);
        var from = await reports.CreateAsync(Guid.NewGuid(),local);
        var to = await reports.CreateAsync(Guid.NewGuid(),remote);
        Assert.Equal("40.00000000",from.Totals.Single(r => r.Position == "LOCATION").Quantity);
        Assert.Equal("10.00000000",to.Totals.Single(r => r.Position == "LOCATION").Quantity);
        var all = input with { PoolIds = local.PoolIds.Concat(remote.PoolIds).Order().ToArray() };
        var united = await reports.CreateAsync(Guid.NewGuid(),all);
        Assert.Equal("50.00000000",united.Totals.Single(r => r.Position == "LOCATION").Quantity);
        if (analytics)
        {
            var metrics = await AtMonthEnd(united);
            var months = metrics.GetProperty("months").EnumerateArray().ToArray();
            Assert.Equal(50m,months.Sum(m => decimal.Parse(m.GetProperty("closing").GetString()!,System.Globalization.CultureInfo.InvariantCulture)));
            Assert.Contains(months,m => m.GetProperty("adjustment").GetString() == "-5.00000000");
            Assert.Equal(50m,metrics.GetProperty("ranges").EnumerateArray()
                .Sum(r => decimal.Parse(r.GetProperty("quantity").GetString()!,System.Globalization.CultureInfo.InvariantCulture)));
        }

        // 使用真实切点副本构造损坏输入，不改库存原件。转移后源池若仍保留旧区间，两边都不能计数。
        var frozen = await new StockSourceCutStoreV1(h.Db,h.User).Read(united.Source.CutId,default);
        var slice = frozen!.Facts.First(fact => fact.PoolId == remote.PoolIds[0] && fact.Slice != null);
        StockSourceFactV1[] duplicate = [..frozen.Facts,slice with { PoolId = input.PoolIds[0] }];
        var manifest = united.Source with { FactCount = duplicate.Length, ContentDigest = StockSourcePageV1.Content(united.Source,duplicate) };
        var broken = ReportAnalyticsProjectionV1.Build(all,manifest,duplicate);
        Assert.Null(broken.Totals.Single(r => r.Position == "LOCATION").Quantity);
        Assert.Contains("STOCK_ROOT_POSITION_MISMATCH",broken.Reasons);
        Assert.Equal("SCHEMA_UNSUPPORTED",Assert.Throws<OrderPriceCorrectionException>(() =>
            ReportAnalyticsProjectionV1.Build(all,manifest with { Schema = "UNADOPTED" },duplicate)).Message);
    }
}
