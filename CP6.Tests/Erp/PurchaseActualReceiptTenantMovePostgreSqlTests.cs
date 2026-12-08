using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Persistence.Tenancy;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task PurchaseActualReceipt_tenant_writer_moves_legacy_stock_and_rejects_committed_pending_stock()
    {
        await using var h = await Seed();
        var beforeReceipt = await h.Db.Database.SqlQueryRaw<string>("""
            SELECT pg_current_snapshot()::text AS "Value"
            """).SingleAsync();
        var pending = await CommitPurchasePendingStock(h);
        var target = await h.Db.Locations.AsNoTracking()
            .Where(row => row.WarehouseCd == pending.WarehouseCd && row.LocationCd != pending.LocationCd && !row.IsBlocked)
            .OrderBy(row => row.LocationCd).Select(row => row.LocationCd).FirstAsync();
        var legacy = new Stock
        {
            WarehouseCd = pending.WarehouseCd, LocationCd = pending.LocationCd, ProductCd = pending.ProductCd,
            LotNo = "SIM-LEGACY-MOVE", OwnerType = StockOwnerType.Self, QcStatus = StockQcStatus.Pending,
            PhysicalQty = 4m, AvailableQty = 4m, Creator = "price-owner"
        };
        h.Db.Stocks.AddRange(legacy, new Stock
        {
            WarehouseCd = legacy.WarehouseCd, LocationCd = target, ProductCd = legacy.ProductCd,
            LotNo = legacy.LotNo, OwnerType = legacy.OwnerType, QcStatus = legacy.QcStatus,
            PhysicalQty = 2m, AvailableQty = 2m, Creator = legacy.Creator
        });
        await h.Db.SaveChangesAsync();

        const string writer = "purchase_receipt_stock_writer";
        var credential = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var connection = h.Db.Database.GetConnectionString()!;
        await using var control = new NpgsqlConnection(connection);
        await control.OpenAsync();
        await CurrentPermissionPostgresFixture.Sql(control, $"CREATE ROLE {writer} LOGIN PASSWORD '{credential}'");
        TenantLoginV1[] writers = [new(h.Tenant, writer)];
        await using (var install = await control.BeginTransactionAsync())
        {
            var read = await StockReadStorageV1.InstallAsync(control, install, writers);
            await StockWriteAuthorityFenceV1.InstallAsync(control, install, read, writers);
            await StockOriginalJournalStorageV1.InstallAsync(control, install, read, writers);
            await StockOutboxWriterStorageV1.InstallAsync(control, install, read, writers);
            await StockMovementWriterStorageV1.InstallAsync(control, install, read, writers);
            await StockAdjustOwnerStorageV1.InstallAsync(control, install, read, writers);
            await install.CommitAsync();
        }

        var settings = StockReadSettings();
        settings["StockReadTenancy__EnableV1Adjust"] = "true";
        settings["StockReadTenancy__EnableV1Move"] = "true";
        ConfigureStockReader(settings, 0, h, writer, credential);
        await using var host = await AuthenticationApiProcess.Start(connection, settings);
        var session = await Login(host, h);
        using (var moved = await Move(legacy, "commands/v1/move"))
            Assert.True(moved.StatusCode == HttpStatusCode.OK, await OperationsFailure(moved));
        Assert.Equal(3m, await PhysicalQuantity(legacy.Id));
        Assert.Equal(3m, await AtTarget(legacy.LotNo).Select(row => row.PhysicalQty).SingleAsync());

        var pendingMovements = await h.Db.StockTransactions.CountAsync(row => row.LotNo == pending.LotNo);
        foreach (var route in new[] { "commands/v1/move", "move" })
        {
            using var denied = await Move(pending, route);
            var body = await denied.Content.ReadAsStringAsync();
            Assert.True(denied.StatusCode == HttpStatusCode.UnprocessableEntity, body);
            using var payload = JsonDocument.Parse(body);
            Assert.Equal("STOCK_QUALITY_NOT_RELEASED", payload.RootElement.GetProperty("message").GetString());
        }
        Assert.Equal(pending.PhysicalQty, await PhysicalQuantity(pending.Id));
        Assert.False(await AtTarget(pending.LotNo).AnyAsync());
        Assert.Equal(pendingMovements, await h.Db.StockTransactions.CountAsync(row => row.LotNo == pending.LotNo));

        var ordinaryConnection = new NpgsqlConnectionStringBuilder(connection)
            { Username = writer, Password = credential, Pooling = false };
        await using var ordinary = new NpgsqlConnection(ordinaryConnection.ConnectionString);
        await ordinary.OpenAsync();
        Assert.Equal(false, await CurrentPermissionPostgresFixture.Scalar(ordinary,
            "SELECT has_schema_privilege('cp6_stock_posting_v1','USAGE')"));
        Assert.Equal(false, await HasPending(h.Tenant, beforeReceipt));
        Assert.Equal(true, await HasPending(h.Tenant, null));
        var wrongTenant = await Assert.ThrowsAsync<PostgresException>(() => HasPending(Guid.NewGuid(), null));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, wrongTenant.SqlState);

        async Task<object?> HasPending(Guid tenant, string? cut)
        {
            await using var query = new NpgsqlCommand("""
                SELECT cp6_stock_move_v1.has_pending_purchase_pool(@tenant, @pools, coalesce(@cut::pg_snapshot, pg_current_snapshot()))
                """, ordinary);
            query.Parameters.AddWithValue("tenant", tenant);
            query.Parameters.AddWithValue("pools", new[] { pending.Id });
            query.Parameters.AddWithValue("cut", NpgsqlTypes.NpgsqlDbType.Text, (object?)cut ?? DBNull.Value);
            return await query.ExecuteScalarAsync();
        }

        Task<HttpResponseMessage> Move(Stock stock, string route) => route == "move"
            ? host.Send(OperationsRequest(session, HttpMethod.Post, "api/wms/stock/move", new StockMoveRequest
            {
                WarehouseCd = stock.WarehouseCd, FromLocationCd = stock.LocationCd, ToLocationCd = target,
                ProductCd = stock.ProductCd, LotNo = stock.LotNo, Qty = 1m
            }))
            : host.Send(OperationsRequest(session, HttpMethod.Post, "api/wms/stock/" + route, new StockMoveCommandV1
            {
                OperationId = Guid.NewGuid(), WarehouseCd = stock.WarehouseCd, FromLocationCd = stock.LocationCd,
                ToLocationCd = target, ProductCd = stock.ProductCd, LotNo = stock.LotNo, Qty = 1m
            }));
        Task<decimal> PhysicalQuantity(Guid id) => h.Db.Stocks.Where(row => row.Id == id).Select(row => row.PhysicalQty).SingleAsync();
        IQueryable<Stock> AtTarget(string lot) => h.Db.Stocks.Where(row => row.WarehouseCd == pending.WarehouseCd
            && row.LocationCd == target && row.ProductCd == pending.ProductCd && row.LotNo == lot);
    }

    private async Task<Stock> CommitPurchasePendingStock(Harness h)
    {
        var fixture = await PhysicalReturnSetup(h, false);
        foreach (var (menu, action) in new[] { ("pur-gr", "query"), ("pur-gr", "add"),
            ("pur-po", "query"), ("pur-po", "source.read"), ("pur-po", "commercial.read"),
            ("pur-rfq", "query"), ("pur-rfq", "conversion.read"), ("wms-stock", "query"), ("wms-stock", "edit"),
            ("wms-stock", "move"), ("wms-inbound-receipt", "query"), ("wms-inbound-receipt", "post") })
            await EngineeringAction(h, menu, action);
        if (!await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT FROM cp6_scope_authorization_v1.environment WHERE singleton) AS "Value"
                """).SingleAsync())
            await RegisterScope(h);

        var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(row => row.WarehouseCd == "W01");
        var location = await h.Db.Locations.AsNoTracking().SingleAsync(row => row.WarehouseCd == "W01" && row.LocationCd == "RMA-Q");
        var item = await h.Db.OutboundOrderDetails.AsNoTracking()
            .Where(row => row.Id == Guid.Parse(fixture.Case.ShipmentLineId)).Select(row => row.ProductCd).SingleAsync();
        var dimensions = fixture.Case.Dimensions;
        var po = await SeedGrPurchaseOriginal(h, item, dimensions.BaseUomRef.Id);
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("pur-po", "采购订单", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields("pur-po", PurchaseOrderCommercialOwner.PermissionFields);
        catalog.RegisterScope("pur-rfq", "采购来源", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields("pur-rfq", RfqRevisionOwner.PermissionFields);
        foreach (var menu in new[] { "wms-stock", "wms-inbound-receipt" })
        {
            catalog.RegisterScope(menu, menu, [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(menu, [new("UnitPrice", "单价")]);
        }
        catalog.Seal();
        var http = new OperationsHttp { HttpContext = h.Http };
        var operations = new OperationsOwnerV1(h.Db, http, _ => Task.FromResult(h.User), catalog.Capture);
        var rfq = new RfqRevisionOwner(h.Db, operations, http, null!, null!, new EphemeralDataProtectionProvider(),
            TimeProvider.System, null!, null!, null!) { Catalog = catalog.Capture };
        var purchase = new PurchaseOrderCommercialOwner(h.Db, operations, http, rfq, null!, TimeProvider.System)
            { Catalog = catalog.Capture };
        var arrivalRef = GrTestRef("SIMULATED_ARRIVAL_OWNER", Guid.NewGuid().ToString("D"));
        var qualityRef = GrTestRef("SIMULATED_STOCK_AND_QA_OWNER", Guid.NewGuid().ToString("D"));
        var professional = new GrProfessionalFixture(new(Guid.Empty, arrivalRef, arrivalRef.Owner, "隔离库待检移库",
            po.Order, po.Supplier, po.Site, DateTimeOffset.UnixEpoch, [new("1", item, "100", dimensions.BaseUomRef)]),
            qualityRef, dimensions, new("LOCATION", warehouse.Id, location.Id)) { HasQuality = true };
        var gr = new GoodsReceiptProviderV1(h.Db, operations, purchase, new PendingGrOriginals(professional));
        var sequence = new WmsSequenceService(h.Db);
        var movement = new StockMovementService(h.Db, sequence, owner: operations);
        var inbound = new InboundService(h.Db, sequence, movement, owner: operations, receiptSources: new([gr])).ReceiptProtocol;

        var arrival = await gr.RegisterArrivalAsync(Guid.NewGuid(), new(po.Order, arrivalRef), default);
        var receipt = (await gr.RegisterReceiptAsync(Guid.NewGuid(), new(arrival.ResourceId, po.Revision,
            [new("1", po.Line, po.Schedule, po.Portion, new("0", "40"))]), default)).ResourceId;
        await gr.IssueGrantAsync(Guid.NewGuid(), receipt, new(qualityRef), default);
        var ready = await gr.ReadReceiptAsync(receipt, default);
        var permit = Guid.Parse(ready.Grant!.Id);
        Assert.Equal("READY", (await inbound.PreparePurchaseAsync(receipt, permit, ready.ScopeTag, default)).Status);
        Assert.Equal("POSTED", (await inbound.PostPurchaseAsync(receipt, permit, default)).Status);
        var pending = await h.Db.Stocks.AsNoTracking().SingleAsync(row => row.LotNo.StartsWith("SIM-GR-"));
        Assert.Equal(StockQcStatus.Pending, pending.QcStatus);
        return pending;
    }
}
