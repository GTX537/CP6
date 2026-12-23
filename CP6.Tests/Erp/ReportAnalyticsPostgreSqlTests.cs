using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<OperationsOwnerV1> AnalyticsAuthority(Harness h, bool analytics = true)
    {
        // 菜单是共享目录。先按稳定业务键查找，不能由不同租户以两个编号重复创建。
        if (!await h.Db.Sys_Menus.AnyAsync(m => m.MenuKey == "wms-report-center"))
        {
            h.Db.Sys_Menus.Add(new() { MenuId = 481, MenuKey = "wms-report-center", MenuName = "库存报表" });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
        }
        if (!await h.Db.WmsRoleScopes.AnyAsync(x => x.RoleId == 72 && x.WarehouseCd == "*" && x.AreaCd == "*"))
        {
            h.Db.WmsRoleScopes.Add(new() { RoleId = 72, WarehouseCd = "*", AreaCd = "*" });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
        }
        if (!await h.Db.Database.SqlQueryRaw<bool>(
            """SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment) AS "Value" """).SingleAsync())
            await RegisterScope(h);
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var (resource, fields) in new (string, string[])[]
        {
            ("wms-report-center", ["OperatorCd", "OwnerCd", "Remark"]), ("wms-stock", ["UnitPrice"]),
            ("wms-stocktake", ["Amount", "UnitPrice"]), ("wms-inbound-order", ["UnitPrice"]),
            ("wms-outbound-order", ["UnitPrice"]), ("space-site", [])
        })
        {
            await EngineeringAction(h, resource, "query");
            if (!await h.Db.Sys_RoleDataScopes.AnyAsync(x => x.RoleId == 72 && x.ResourceKey == resource))
            {
                h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = resource, ScopeType = 5 });
                await h.Db.SaveChangesAsync();
                h.Db.ChangeTracker.Clear();
            }
            catalog.RegisterScope(resource, resource, [1,2,3,4,5], 1);
            catalog.RegisterFields(resource, fields.Select(f => new FieldRegistry.Field(f, f)));
        }
        if (analytics)
            foreach (var action in new[] { "analytics.history", "analytics.aggregate", "analytics.evidence", "export" })
                await EngineeringAction(h, "wms-report-center", action);
        catalog.Seal();
        return new(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
    }

    private static AnalyticsRequestV1 ReportInput(Guid pool, AnalyticsUseV1? use = null) =>
        new("STOCK_POSITION/1", "CURRENT", [pool], null, null, use);

    // 只模拟专业限制。用途、主体、租户、池、根、版本、来源摘要和披露均需匹配。
    private sealed class SimulatedAnalyticsControls(Harness h, Guid pool, Guid root) : IStockRestrictionCutSourceV1
    {
        public bool Revoked, Missing;
        public Task<bool> CanUseAsync(CP6Context db, OperationsAccessV1 reader, StockRequestedUseV1 use, Guid[] ids,
            CancellationToken ct) => Task.FromResult(!Revoked && db.CurrentTenantId == h.Tenant && reader.ActorId == h.User &&
                reader.OwnsContext(db) && ids.SequenceEqual([pool]) && use is { Action: "MOVE" or "SHIP",
                    PurposeRef: { Id: "RETURN", Version: "1" }, DemandRef: null, TechnicalRequirementRef: null });

        private StockNativeSourceHeadV1 Head(StockRestrictionKindV1 kind, string action) =>
            new(new("SIMULATED-ANALYTICS-CONTROL", $"{root:D}/{kind}/{action}", "1",
                RmaFormalStoreV1.Digest(new { h.Tenant, h.User, pool, root, kind, action })),
                "SIMULATED/1", "SIMULATED-COVERAGE/1", pool.ToString("D"), "1");
        public Task<bool> CanDiscloseAsync(CP6Context db, OperationsAccessV1 reader, StockNativeSourceHeadV1 source,
            CancellationToken ct) => Task.FromResult(!Revoked && db.CurrentTenantId == h.Tenant && reader.ActorId == h.User &&
                Enum.GetValues<StockRestrictionKindV1>().Any(k => Head(k, "MOVE") == source || Head(k, "SHIP") == source));

        public async Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 reader,
            StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
        {
            if (question.PoolId != pool || question.RequestedUse is not { } use ||
                !await CanUseAsync(db, reader, use, [pool], ct)) return [];
            return Enum.GetValues<StockRestrictionKindV1>().Where(k => !Missing || k != StockRestrictionKindV1.Recall)
                .Select(k => new StockRestrictionCoverageV1(k, question, cut, Head(k, use.Action).NativeRef,
                    k == StockRestrictionKindV1.Recall && use.Action == "SHIP" ? [new(root, "0", "5")] : [],
                    Head(k, use.Action))).ToArray();
        }
    }

    private static async Task<AnalyticsUseV1> AnalyticsContext(StockOperationsService reads,
        ReportAnalyticsOwnerV1 reports, Guid pool, string action)
    {
        var first = await reads.CaptureSourceCutAsync(new(Guid.NewGuid(), [pool], new(action, new("RETURN","1"), null, null)));
        return await reports.UseAsync(first.Manifest.CutId, pool);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_as_known_late_correction_exclusive_boundary_and_current_disclosure()
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h, originalRoot: false, quantity: 110m);
        var boundary = new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.FromHours(8));
        var at = boundary.AddMilliseconds(-1);
        var receipt = await ReceiveAt(f, "0", "100", at);
        var pool = await h.Db.Stocks.Where(s => s.LocationCd == "RMA-Q").Select(s => s.Id).SingleAsync();
        var owner = await AnalyticsAuthority(h);
        var root = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT root_id AS "Value" FROM cp6_stock_posting_v1.root_legs WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        var controls = new SimulatedAnalyticsControls(h, pool, root);
        var reads = new StockOperationsService(h.Db, owner, null, controls);
        var reports = new ReportAnalyticsOwnerV1(h.Db, owner, reads);
        var input = ReportInput(pool, await AnalyticsContext(reads, reports, pool, "MOVE"));
        var current = await reports.CreateAsync(Guid.NewGuid(), input);
        output.WriteLine("WP1044_SAMPLE " + JsonSerializer.Serialize(AnalyticsResponseV1.Create(current),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal("100.00000000", current.Rows.Single(r => r.Position == "LOCATION").Quantity);
        var original = input with { Mode = "ORIGINAL_KNOWN", AsOf = at, OriginalOperationId = current.OperationId };
        await CorrectReceipt(h, f, receipt);
        await ReceiveAt(f, "100", "110", boundary);
        var before = await h.Db.StockTransactions.CountAsync();
        var history = await reports.CreateAsync(Guid.NewGuid(), original);
        var restated = await reports.CreateAsync(Guid.NewGuid(), original with { Mode = "RESTATED", OriginalOperationId = null });
        Assert.Equal(current.Source.ContentDigest, history.Source.ContentDigest);
        Assert.NotEqual(history.Source.CutId, restated.Source.CutId);
        Assert.Equal("100.00000000", history.Rows.Single(r => r.Position == "LOCATION").Quantity);
        var after = restated.Rows.Single(r => r.Position == "LOCATION");
        Assert.Equal("95.00000000", after.Quantity);
        Assert.Contains(restated.Evidence, e => e.Position == "LOCATION" && e.ReversesLegId != null && e.SignedQuantity == "-5.00000000");
        Assert.Null(after.Allocated);
        Assert.Null(after.Free);
        Assert.Null(after.Value);
        Assert.Equal("UNKNOWN", after.FreeState);
        Assert.All(restated.Cards, c => Assert.Null(c.Count));
        Assert.Equal(before, await h.Db.StockTransactions.CountAsync());
        Assert.Equal(history.Digest, (await reports.ReadAsync(history.OperationId)).Digest);
        Assert.Equal(current.Digest, (await reports.CreateAsync(current.OperationId, input)).Digest);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reports.CreateAsync(current.OperationId, original))).Status);
        var artifact = await reports.ExportAsync(Guid.NewGuid(), history.OperationId, "CSV");
        var bytes = await reports.DownloadAsync(artifact.OperationId);
        var csv = Encoding.UTF8.GetString(bytes);
        Assert.Contains("100.00000000", csv);
        Assert.Contains(history.Source.ContentDigest, csv);
        Assert.Contains("technicalRequirementRef", csv);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(Guid.NewGuid()));
        controls.Revoked = true;
        foreach (var action in new Func<Task>[] { () => reports.ReadAsync(history.OperationId),
            () => reports.DownloadAsync(artifact.OperationId), () => reports.PageAsync(history.OperationId, Guid.NewGuid()),
            () => reports.CreateAsync(current.OperationId, original), () => reports.UseAsync(input.Context!.CutId, pool) })
        {
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
            Assert.Equal(404, denied.Status);
            Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(denied));
        }
        controls.Revoked = false;
        Assert.Equal(bytes, await reports.DownloadAsync(artifact.OperationId));
        await RevokePhysicalGrant(h, "wms-report-center", "export");
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reports.DownloadAsync(artifact.OperationId))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1044_real_claim_distinct_questions_incomplete_source_and_unconfigured_host()
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        await ReceiveAt(f, "0", "100", DateTimeOffset.UtcNow.AddDays(-3));
        var claim = await ReservePostedRange(h, f.Case.Dimensions, "20", "50");
        var pool = Assert.Single(claim.Pools).PoolId;
        var root = Assert.Single(claim.Changes).Span.RootId;
        var owner = await AnalyticsAuthority(h);
        var controls = new SimulatedAnalyticsControls(h, pool, root);
        var reads = new StockOperationsService(h.Db, owner, null, controls);
        var reports = new ReportAnalyticsOwnerV1(h.Db, owner, reads);
        var absent = new ReportAnalyticsOwnerV1(h.Db, owner, new StockOperationsService(h.Db, owner));
        var ordinary = await absent.CreateAsync(Guid.NewGuid(), ReportInput(pool));
        Assert.Equal("NOT_EVALUATED", ordinary.Rows.Single(r => r.Position == "LOCATION").FreeState);
        var move = ReportInput(pool, await AnalyticsContext(reads, reports, pool, "MOVE"));
        var ship = ReportInput(pool, await AnalyticsContext(reads, reports, pool, "SHIP"));
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            absent.CreateAsync(Guid.NewGuid(), move with { Mode = "RESTATED", AsOf = DateTimeOffset.UtcNow.AddDays(-1) }));
        Assert.Equal(404, denied.Status);
        controls.Missing = true;
        var partial = await reports.CreateAsync(Guid.NewGuid(), move);
        Assert.Null(partial.Rows.Single(r => r.Position == "LOCATION").Free);
        controls.Missing = false;
        var moving = await reports.CreateAsync(Guid.NewGuid(), move);
        var shipping = await reports.CreateAsync(Guid.NewGuid(), ship);
        Assert.Equal(moving.Source.NativeFrontier, shipping.Source.NativeFrontier);
        Assert.Equal("70.00000000", moving.Rows.Single(r => r.Position == "LOCATION").Free);
        Assert.Equal("65.00000000", shipping.Rows.Single(r => r.Position == "LOCATION").Free);
        Assert.NotEqual(moving.Digest, shipping.Digest);
        Assert.Equal(partial.Digest, (await reports.ReadAsync(partial.OperationId)).Digest);
        Assert.Null((await reports.ReadAsync(partial.OperationId)).Rows.Single(r => r.Position == "LOCATION").Free);
        await RevokePhysicalGrant(h, "wms-report-center", "query");
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(moving.OperationId))).Status);
    }
}
