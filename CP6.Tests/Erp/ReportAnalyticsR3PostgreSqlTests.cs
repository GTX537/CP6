using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1044_R3_published_report_survives_deleting_drafts_but_not_warehouse_revocation()
    {
        await using var h = await Seed();
        var owner = await AnalyticsAuthority(h);
        await EngineeringAction(h,"wms-inbound-order","del");
        await EngineeringAction(h,"wms-outbound-order","del");
        var warehouse = await SeedReportCenter(h);
        var pool = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).FirstAsync();
        var site = await PhysicalSite(h,warehouse);
        var day = DateTime.SpecifyKind(DateTime.UtcNow.Date,DateTimeKind.Unspecified);
        h.Db.InboundOrders.Add(new() { InboundNo = "R3-IN", WarehouseCd = warehouse, Status = 0, ExpectedArrivalDate = day });
        h.Db.OutboundOrders.Add(new() { OutboundNo = "R3-OUT", WarehouseCd = warehouse, Status = 0, OutboundType = 2, PlannedDate = day });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var calendars = Options.Create(new AnalyticsCalendarsV1 { Sites = [new(h.Tenant,site,"UTC","SIMULATED-SITE-DAY/1")] });
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner),calendars);
        var input = ReportInput(pool);
        var frozen = await reports.CreateAsync(Guid.NewGuid(),input);
        var id = frozen.OperationId;
        Assert.All(frozen.Cards,c => Assert.NotNull(c.MembershipDigest));
        var file = await reports.ExportAsync(Guid.NewGuid(),id,"CSV");
        var bytes = await reports.DownloadAsync(file.OperationId);
        async Task CheckFrozen()
        {
            var read = await reports.ReadAsync(id);
            Assert.Equal(frozen.Digest,read.Digest);
            Assert.Equal(frozen.Cards,read.Cards);
            Assert.Equal("REGISTERED",(await reports.ResolveAsync(id,input)).State);
            Assert.Equal(bytes,await reports.DownloadAsync(file.OperationId));
        }
        await CheckFrozen();
        var seq = new WmsSequenceService(h.Db);
        var inbound = new InboundService(h.Db,seq,new StockMovementService(h.Db,seq,owner:owner),owner:owner);
        await inbound.DeleteOrderAsync("R3-IN",null);
        Assert.True(await h.Db.InboundOrders.AnyAsync(x => x.InboundNo == "R3-IN" && x.IsDeleted));
        await CheckFrozen();
        await OperationsWms(h,owner).DeleteOrderAsync("R3-OUT",null);
        Assert.True(await h.Db.OutboundOrders.AnyAsync(x => x.OutboundNo == "R3-OUT" && x.IsDeleted));
        await CheckFrozen();
        var next = await reports.CreateAsync(Guid.NewGuid(),input);
        Assert.NotEqual(frozen.Cards[0].MembershipDigest,next.Cards[0].MembershipDigest);
        Assert.NotEqual(frozen.Cards[1].MembershipDigest,next.Cards[1].MembershipDigest);
        Assert.Equal(id,(await reports.ReadExportAsync((await reports.ExportAsync(Guid.NewGuid(),id,"JSON")).OperationId)).ReportId);

        // 只撤原仓，保留另一仓的读权，不能靠零范围短路通过此探针。
        const string retained = "R3-KEEP";
        h.Db.Warehouses.Add(new() { WarehouseCd = retained, WarehouseName = retained });
        h.Db.Locations.Add(new() { WarehouseCd = retained, LocationCd = "R3", LocationName = "R3" });
        h.Db.Stocks.Add(new() { WarehouseCd = retained, LocationCd = "R3", ProductCd = "R3", LotNo = "R3" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.WmsRoleScopes.Where(g => g.RoleId == 72).ExecuteUpdateAsync(s => s.SetProperty(g => g.WarehouseCd,retained));
        var kept = await h.Db.Stocks.Where(s => s.WarehouseCd == retained).Select(s => s.Id).SingleAsync();
        await reports.CreateAsync(Guid.NewGuid(),ReportInput(kept));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(Guid.NewGuid()));
        foreach (var action in new Func<Task>[] { () => reports.ReadAsync(id), () => reports.ResolveAsync(id,input),
            () => reports.DownloadAsync(file.OperationId), () => reports.ExportAsync(Guid.NewGuid(),id,"CSV") })
        {
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
            Assert.Equal(404,denied.Status);
            Assert.Equal(await StockOwnerErrorBody(missing),await StockOwnerErrorBody(denied));
        }
    }

    private static async Task<string[]> ReportEntries(Harness h, Guid id) =>
        await h.Db.Database.SqlQuery<string>($"""
            SELECT regexp_replace(owner,'^.*/','') AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND actor_id={h.User} AND operation_id={id}
            ORDER BY 1
            """).ToArrayAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP1044_R3_colleague_retirement_preserves_my_number_and_result()
    {
        await using var h = await Seed();
        await SeedReportCenter(h);
        var owner = await AnalyticsAuthority(h);
        var mine = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var colleague = new Sys_User { UserName = "report-peer", RoleId = 72, Enable = true };
        h.Db.Sys_Users.Add(colleague);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var peer = h with { Db = db, User = colleague.Id,
            Http = new DefaultHttpContext { User = CurrentPermissionContextTests.Principal(colleague.Id,h.Tenant) } };
        var access = await AnalyticsAuthority(peer);
        var theirs = new ReportAnalyticsOwnerV1(db,access,new StockOperationsService(db,access));
        var input = ReportInput(await h.Db.Stocks.Select(s => s.Id).FirstAsync());
        var published = (await mine.CreateAsync(Guid.NewGuid(),input)).OperationId;
        foreach (var id in new[] { published,Guid.NewGuid() })
        {
            Assert.Equal("NOT_REGISTERED",(await theirs.ResolveAsync(id,input)).State);
            Assert.Equal("RETIRED",(await theirs.RetireAsync(id,input)).State);
            Assert.Equal(new[] { "retired" },await ReportEntries(peer,id));
            if (id != published) Assert.Equal(id,(await mine.CreateAsync(id,input)).OperationId);
            Assert.Equal(id,(await mine.ReadAsync(id)).OperationId);
            Assert.Equal(new[] { "request","snapshot" },await ReportEntries(h,id));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_R3_retiring_the_other_resource_conflicts_without_writing()
    {
        await using var h = await Seed();
        await SeedReportCenter(h);
        var owner = await AnalyticsAuthority(h);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var input = ReportInput(await h.Db.Stocks.Select(s => s.Id).FirstAsync());
        var report = (await reports.CreateAsync(Guid.NewGuid(),input)).OperationId;
        var export = (await reports.ExportAsync(Guid.NewGuid(),report,"CSV")).OperationId;
        var unused = Guid.NewGuid();
        Assert.Equal("RETIRED",(await reports.RetireAsync(unused,input)).State);
        foreach (var action in new Func<Task>[] { () => reports.RetireAsync(export,input),
            () => reports.RetireExportAsync(report,new(report,"CSV")), () => reports.RetireExportAsync(unused,new(report,"CSV")) })
        {
            var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
            Assert.Equal((409,"REPORT_INPUT_CONFLICT"),(conflict.Status,conflict.Message));
        }
        Assert.Equal(new[] { "request","snapshot" },await ReportEntries(h,report));
        Assert.Equal(new[] { "artifact","export-request" },await ReportEntries(h,export));
        Assert.Equal(new[] { "retired" },await ReportEntries(h,unused));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_R3_retirement_without_export_permission_leaves_no_receipt()
    {
        await using var h = await Seed();
        await SeedReportCenter(h);
        var owner = await AnalyticsAuthority(h);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner));
        var input = ReportInput(await h.Db.Stocks.Select(s => s.Id).FirstAsync());
        var report = (await reports.CreateAsync(Guid.NewGuid(),input)).OperationId;
        var export = (await reports.ExportAsync(Guid.NewGuid(),report,"CSV")).OperationId;
        var spare = Guid.NewGuid();
        await RevokePhysicalGrant(h,"wms-report-center","export");
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(Guid.NewGuid()));
        foreach (var id in new[] { export,spare })
        {
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.RetireExportAsync(id,new(report,"CSV")));
            Assert.Equal(404,denied.Status);
            Assert.Equal(await StockOwnerErrorBody(missing),await StockOwnerErrorBody(denied));
        }
        Assert.Empty(await ReportEntries(h,spare));
        Assert.Equal(new[] { "artifact","export-request" },await ReportEntries(h,export));
    }
}
