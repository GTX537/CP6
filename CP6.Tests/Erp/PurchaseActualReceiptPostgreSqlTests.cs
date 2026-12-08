using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [Fact]
    public void PurchaseActualReceipt_registers_GR_as_an_IN_source()
    {
        var services = new ServiceCollection();
        GoodsReceiptProviderV1.Register(services);

        Assert.Contains(services, entry => entry.ServiceType == typeof(IInboundReceiptSourceV1));
        Assert.Contains(services, entry => entry.ServiceType == typeof(InboundReceiptSourceRegistryV1));
    }

    [CurrentPermissionPostgresFact]
    public async Task PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit()
    {
        var commit = new CommitFault();
        var probe = new PurchasePostProbe();
        await using var h = await Seed(commit, probe);
        var fixture = await PhysicalReturnSetup(h, false);
        foreach (var (menu, action) in new[] { ("pur-gr", "query"), ("pur-gr", "add"),
            ("pur-po", "query"), ("pur-po", "source.read"), ("pur-po", "commercial.read"),
            ("pur-rfq", "query"), ("pur-rfq", "conversion.read"), ("wms-stock", "query"),
            ("wms-stock", "edit"), ("wms-inbound-receipt", "query"), ("wms-inbound-receipt", "post"),
            ("wms-outbound-order", "query"), ("wms-outbound-order", "allocate"), ("wms-stock-qc", "set") })
            await EngineeringAction(h, menu, action);
        if (!await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT FROM cp6_scope_authorization_v1.environment WHERE singleton) AS "Value"
                """).SingleAsync())
            await RegisterScope(h);

        var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(w => w.WarehouseCd == "W01");
        var location = await h.Db.Locations.AsNoTracking()
            .SingleAsync(l => l.WarehouseCd == "W01" && l.LocationCd == "RMA-Q");
        var item = await h.Db.OutboundOrderDetails.AsNoTracking()
            .Where(l => l.Id == Guid.Parse(fixture.Case.ShipmentLineId)).Select(l => l.ProductCd).SingleAsync();
        var dimensions = fixture.Case.Dimensions;
        var po = await SeedGrPurchaseOriginal(h, item, dimensions.BaseUomRef.Id);
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("pur-po", "采购订单", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields("pur-po", PurchaseOrderCommercialOwner.PermissionFields);
        catalog.RegisterScope("pur-rfq", "采购来源", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields("pur-rfq", RfqRevisionOwner.PermissionFields);
        foreach (var menu in new[] { "wms-stock", "wms-inbound-receipt", "wms-outbound-order" })
        {
            catalog.RegisterScope(menu, menu, [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(menu, [new("UnitPrice", "单价")]);
        }
        catalog.RegisterScope("wms-stock-qc", "库存质检", [1, 2, 3, 4, 5], 5);
        catalog.RegisterFields("wms-stock-qc", []);
        catalog.Seal();
        var http = new OperationsHttp { HttpContext = h.Http };
        var operations = new OperationsOwnerV1(h.Db, http, _ => Task.FromResult(h.User), catalog.Capture);
        var rfq = new RfqRevisionOwner(h.Db, operations, http, null!, null!, new EphemeralDataProtectionProvider(),
            TimeProvider.System, null!, null!, null!) { Catalog = catalog.Capture };
        var purchase = new PurchaseOrderCommercialOwner(h.Db, operations, http, rfq, null!, TimeProvider.System)
            { Catalog = catalog.Capture };
        var arrivalRef = GrTestRef("SIMULATED_ARRIVAL_OWNER", Guid.NewGuid().ToString("D"));
        var qualityRef = GrTestRef("SIMULATED_STOCK_AND_QA_OWNER", Guid.NewGuid().ToString("D"));
        var professional = new GrProfessionalFixture(new(Guid.Empty, arrivalRef, arrivalRef.Owner, "隔离库采购实收",
            po.Order, po.Supplier, po.Site, DateTimeOffset.UnixEpoch,
            [new("1", item, "100", dimensions.BaseUomRef)]), qualityRef, dimensions,
            new("LOCATION", warehouse.Id, location.Id));
        var gr = new GoodsReceiptProviderV1(h.Db, operations, purchase, new PendingGrOriginals(professional));
        var sequence = new WmsSequenceService(h.Db);
        var movement = new StockMovementService(h.Db, sequence, owner: operations);
        var inbound = new InboundService(h.Db, sequence, movement,
            owner: operations, receiptSources: new([gr])).ReceiptProtocol;

        var arrival = await gr.RegisterArrivalAsync(Guid.NewGuid(), new(po.Order, arrivalRef), default);
        var first = await Register("0", "19", "40");
        var second = await Register("40", "65", "100");
        var missingQuality = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            gr.IssueGrantAsync(Guid.NewGuid(), first, new(qualityRef), default));
        Assert.Equal("GR_STOCK_OR_QUALITY_UNPROVEN", missingQuality.Message);
        professional.HasQuality = true;
        var permitFirst = await Permit(first);
        var permitSecond = await Permit(second);

        var firstTag = (await gr.ReadReceiptAsync(first, default)).ScopeTag;
        var secondTag = (await gr.ReadReceiptAsync(second, default)).ScopeTag;
        var foreignTag = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            inbound.PreparePurchaseAsync(second, permitSecond, firstTag, default));
        Assert.Equal((412, "GR_SCOPE_STALE"), (foreignTag.Status, foreignTag.Message));
        var firstPreparation = await inbound.PreparePurchaseAsync(first, permitFirst, firstTag, default);
        Assert.Equal("READY", firstPreparation.Status);
        var firstRequest = Guid.Parse(firstPreparation.RequestRef!.Id);
        Assert.Equal("READY", (await inbound.PreparePurchaseAsync(second, permitSecond, secondTag, default)).Status);

        var secondView = await gr.ReadReceiptAsync(second, default);
        var receivedPart = secondView.Parts[0];
        var decision = GrTestRef("SIMULATED_IQC_DECISION", Guid.NewGuid().ToString("D"));
        var laterDecision = decision with { Version = "2", Digest = new string('b', 64) };
        var noticeSource = new PurchaseNoticeFixture(second, receivedPart, laterDecision);
        var earlyNotice = await Within(async reader =>
        {
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                inbound.HoldPurchaseInspectionSourceWithinOwnerAsync(reader, second, receivedPart.Id, default));
            return await inbound.ReceivePurchaseQualityNoticeWithinOwnerAsync(reader, second, receivedPart.Id,
                laterDecision, noticeSource, default);
        });
        var previousNotice = await Within(reader => inbound.ReceivePurchaseQualityNoticeWithinOwnerAsync(
            reader, second, receivedPart.Id, decision, new PurchaseNoticeFixture(second, receivedPart, decision), default));
        var duplicateNotice = await Within(reader => inbound.ReceivePurchaseQualityNoticeWithinOwnerAsync(
            reader, second, receivedPart.Id, laterDecision, noticeSource, default));
        Assert.Equal(earlyNotice, duplicateNotice);
        Assert.Equal("RECEIVED", previousNotice.Status);
        Assert.Equal("RECEIVED", duplicateNotice.Status);
        Assert.Equal(2, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
            WHERE owner='WMS_IN/PURCHASE-QUALITY-NOTICE/1'
            """).SingleAsync());
        Assert.Equal("NOT_RECEIVED", (await gr.ReadReceiptAsync(second, default)).Physical);

        // 在同一个外层事务先产生 Stock／GR／IN，再按已提交事实回读并回滚。
        await Within(async reader =>
        {
            var replay = await inbound.QueryWithinOwnerAsync(reader, firstRequest, gr, default);
            Assert.Equal("UNKNOWN", replay.Status);
            var accepted = await inbound.CommitWithinOwnerAsync(reader, firstRequest, gr, default);
            Assert.Equal("POSTED", accepted.Status);
            await operations.ValidateFinalAuthorityAsync(reader, h.User, default);
            var afterWrite = await inbound.QueryWithinOwnerAsync(reader, firstRequest, gr, default);
            Assert.Equal("UNKNOWN", afterWrite.Status);
            Assert.Null(afterWrite.StockResult);
            var cut = await StockCommittedCutV1.Capture(h.Db, default);
            Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.executions
                WHERE terminal_id={accepted.StockResult!.OperationId}
                  AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(writer_xid,cast({cut.For(h.Db)} AS pg_snapshot))
                """).SingleAsync());
            return accepted;
        }, rollback: true);
        Assert.Equal("NOT_RECEIVED", (await gr.ReadReceiptAsync(first, default)).Physical);
        Assert.Equal(0, await h.Db.InboundReceiptDetails.CountAsync(line => line.LotNo.StartsWith("SIM-GR-")));

        probe.Po = probe.Gr = probe.Inbound = 0;
        var firstResult = await inbound.PostPurchaseAsync(first, permitFirst, default);
        Assert.Equal("POSTED", firstResult.Status);
        Assert.Equal((1, 1, 1), (probe.Po, probe.Gr, probe.Inbound));

        professional.HasQuality = false;
        var withdrawn = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            inbound.PostPurchaseAsync(second, permitSecond, default));
        Assert.Equal("IN_SOURCE_NOT_CURRENT", withdrawn.Message);
        professional.HasQuality = true;

        await h.Db.Locations.Where(place => place.Id == location.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(place => place.CapacityQty, 99m));
        var capacity = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            inbound.PostPurchaseAsync(second, permitSecond, default));
        Assert.Equal("STOCK_LOCATION_CAPACITY_EXCEEDED", capacity.Message);
        Assert.Equal(2, await h.Db.InboundReceiptDetails.CountAsync(line => line.LotNo.StartsWith("SIM-GR-")));
        Assert.Equal("NOT_RECEIVED", (await gr.ReadReceiptAsync(second, default)).Physical);
        await h.Db.Locations.Where(place => place.Id == location.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(place => place.CapacityQty, 100m));

        await RevokePhysicalGrant(h, "wms-inbound-receipt", "post");
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            inbound.PostPurchaseAsync(second, permitSecond, default));
        Assert.Equal((404, "IN_ORIGINAL_NOT_FOUND"), (denied.Status, denied.Message));
        await EngineeringAction(h, "wms-inbound-receipt", "post");

        probe.Aborts.Enqueue("40001");
        probe.Aborts.Enqueue("40P01");
        var retry = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            inbound.PostPurchaseAsync(second, permitSecond, default));
        Assert.Equal("TECHNICAL_RETRY", retry.Message);
        Assert.Empty(probe.Aborts);
        Assert.Equal("UNKNOWN", (await inbound.QueryPurchaseAsync(second, permitSecond, default)).Status);

        commit.Armed = true;
        var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            inbound.PostPurchaseAsync(second, permitSecond, default));
        Assert.Equal(503, lost.Status);
        var recovered = await inbound.QueryPurchaseAsync(second, permitSecond, default);
        Assert.Equal("POSTED", recovered.Status);
        var replay = await inbound.PostPurchaseAsync(second, permitSecond, default);
        Assert.Equal(recovered.ReceiptNo, replay.ReceiptNo);
        Assert.Equal(recovered.StockResult!.OperationId, replay.StockResult!.OperationId);
        Assert.Equal(new[] { 40m, 60m }, new[] { firstResult, recovered }.Select(result =>
            result.StockResult!.Result!.Roots.Sum(root => InboundReceiptContractV1.Quantity(root.Quantity))));
        var lotKeys = (await gr.ReadReceiptAsync(first, default)).Parts
            .Concat((await gr.ReadReceiptAsync(second, default)).Parts)
            .Select(part => "SIM-GR-" + part.Id.ToString("N")[..16]).ToArray();
        var stocks = await h.Db.Stocks.AsNoTracking().Where(stock => lotKeys.Contains(stock.LotNo)).ToArrayAsync();
        Assert.Equal(4, stocks.Length);
        Assert.All(stocks, stock => Assert.Equal(StockQcStatus.Pending, stock.QcStatus));
        Assert.Equal(100m, stocks.Sum(stock => stock.PhysicalQty));
        Assert.Equal(4, await h.Db.InboundReceiptDetails.CountAsync(line => lotKeys.Contains(line.LotNo)));
        var adopted = await Within(reader =>
            inbound.HoldPurchaseInspectionSourceWithinOwnerAsync(reader, second, receivedPart.Id, default));
        Assert.Equal(receivedPart.Source, adopted.Basis.Mapping.Source);
        Assert.Equal(recovered.StockResult.OperationId, adopted.StockOperation);
        Assert.Contains(recovered.StockResult.Result!.Roots, root => root.RootId == adopted.StockRoot);
        await Within(async _ =>
        {
            var cut = await StockCommittedCutV1.Capture(h.Db, default);
            var pendingUse = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                StockQuantityControlV1.RequirePurchaseQualityForNewUse(h.Db, [adopted.StockRoot], cut, default));
            Assert.Equal("STOCK_QUALITY_NOT_RELEASED", pendingUse.Message);
            return true;
        });
        var transactionMatches = await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM cp6_pur_gr_v1.facts gr
            JOIN cp6_inbound_receipt_v1.requests r ON r.tenant_id=gr.tenant_id AND r.gr_operation_id=gr.root_id
            JOIN cp6_inbound_receipt_v1.facts i ON i.tenant_id=r.tenant_id AND i.request_id=r.id AND i.stage='TERMINAL'
            JOIN cp6_stock_posting_v1.executions s ON s.tenant_id=r.tenant_id
                 AND s.terminal_id=(convert_from(gr.original,'UTF8')::jsonb->>'operationId')::uuid
            WHERE gr.kind='RECEIVED' AND (gr.root_id={first} OR gr.root_id={second})
              AND gr.writer_xid=i.writer_xid AND i.writer_xid=s.writer_xid
            """).SingleAsync();
        Assert.Equal(2, transactionMatches);

        var outbound = new OutboundService(h.Db, sequence, movement, owner: operations);
        var outboundNo = "SIM-OUT-" + h.Tenant.ToString("N")[..12];
        h.Db.OutboundOrders.Add(new() { OutboundNo = outboundNo, WarehouseCd = warehouse.WarehouseCd,
            OutboundType = OutboundType.Shipping, Status = OutboundOrderStatus.Confirmed, Creator = "price-owner" });
        h.Db.OutboundOrderDetails.Add(new() { OutboundNo = outboundNo, LineNo = 1, ProductCd = item,
            RequiredQty = 30m, Creator = "price-owner" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InsufficientStockException>(() => outbound.AllocateAsync(outboundNo, null));
        Assert.Equal(0m, await h.Db.OutboundOrderDetails.Where(line => line.OutboundNo == outboundNo)
            .Select(line => line.AllocatedQty).SingleAsync());
        var pending = stocks.Single(stock => stock.PhysicalQty == 35m);
        var qc = new StockQcService(h.Db, NullLogger<StockQcService>.Instance, operations);
        var deniedPass = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            qc.SetStockQcStatusAsync(pending.Id, StockQcStatus.Passed, null, null));
        Assert.Equal((422, "STOCK_QUALITY_NOT_RELEASED"), (deniedPass.Status, deniedPass.Message));
        Assert.Equal(StockQcStatus.Pending, await h.Db.Stocks.Where(stock => stock.Id == pending.Id)
            .Select(stock => stock.QcStatus).SingleAsync());
        var targetLocation = await h.Db.Locations.Where(row => row.WarehouseCd == pending.WarehouseCd && row.Id != location.Id)
            .OrderBy(row => row.LocationCd).Select(row => row.LocationCd).FirstAsync();
        await Within(async reader =>
        {
            using (movement.InheritTransactions(reader))
            {
                foreach (var type in new[] { WmsTxnType.RSV, WmsTxnType.OUT })
                {
                    var deniedUse = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => movement.ApplyWithinOwnerAsync(
                        new StockMovementRequest { TxnType = type, WarehouseCd = pending.WarehouseCd, LocationCd = pending.LocationCd,
                            ProductCd = pending.ProductCd, LotNo = pending.LotNo, Qty = 1m }, default));
                    Assert.Equal((422, "STOCK_QUALITY_NOT_RELEASED"), (deniedUse.Status, deniedUse.Message));
                }
            }
            var deniedMove = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => movement.MoveWithinOwnerAsync(
                new StockMoveRequest { WarehouseCd = pending.WarehouseCd, FromLocationCd = pending.LocationCd,
                    ToLocationCd = targetLocation, ProductCd = pending.ProductCd, LotNo = pending.LotNo, Qty = 1m }, reader, default));
            Assert.Equal((422, "STOCK_QUALITY_NOT_RELEASED"), (deniedMove.Status, deniedMove.Message));
            return true;
        });
        var legacyLot = "SIM-LEGACY-" + h.Tenant.ToString("N")[..12];
        h.Db.Stocks.Add(new() { WarehouseCd = warehouse.WarehouseCd, LocationCd = location.LocationCd, ProductCd = item,
            LotNo = legacyLot, OwnerType = StockOwnerType.Self, PhysicalQty = 30m, AvailableQty = 30m,
            QcStatus = StockQcStatus.Pending, Creator = "price-owner" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await outbound.AllocateAsync(outboundNo, null);
        Assert.Equal(30m, await h.Db.Stocks.Where(stock => stock.LotNo == legacyLot)
            .Select(stock => stock.AllocatedQty).SingleAsync());

        professional.Disclose = false;
        var unreadable = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            inbound.QueryPurchaseAsync(second, permitSecond, default));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            inbound.QueryPurchaseAsync(second, Guid.NewGuid(), default));
        var missingRoot = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            inbound.QueryPurchaseAsync(Guid.NewGuid(), permitSecond, default));
        Assert.Equal(ErrorBytes(missing), ErrorBytes(unreadable));
        Assert.Equal(ErrorBytes(missingRoot), ErrorBytes(unreadable));
        professional.Disclose = true;
        Assert.Equal(recovered.ReceiptNo, (await inbound.QueryPurchaseAsync(second, permitSecond, default)).ReceiptNo);

        async Task<Guid> Register(string from, string split, string to)
        {
            GoodsReceiptSliceInputV1 Line(string start, string end) =>
                new("1", po.Line, po.Schedule, po.Portion, new(start, end));
            var result = await gr.RegisterReceiptAsync(Guid.NewGuid(),
                new(arrival.ResourceId, po.Revision, [Line(from, split), Line(split, to)]), default);
            return result.ResourceId;
        }

        async Task<Guid> Permit(Guid receipt)
        {
            await gr.IssueGrantAsync(Guid.NewGuid(), receipt, new(qualityRef), default);
            return Guid.Parse((await gr.ReadReceiptAsync(receipt, default)).Grant!.Id);
        }

        async Task<T> Within<T>(Func<OperationsAccessV1, Task<T>> execute, bool rollback = false)
        {
            await using var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            await AuthenticationCompletionGateV1.AcquireAsync(h.Db);
            var access = new OperationsAccessV1(h.Db, operations,
                await operations.AuthorityAsync(OperationsOwnerV1.Receipt, "query", default)) { HoldsWriteFence = true };
            try
            {
                var result = await execute(access);
                if (rollback) await transaction.RollbackAsync();
                else
                {
                    await operations.ValidateFinalAuthorityAsync(access, h.User, default);
                    await transaction.CommitAsync();
                }
                return result;
            }
            finally
            {
                h.Db.ChangeTracker.Clear();
            }
        }

        static byte[] ErrorBytes(OrderPriceCorrectionException error) =>
            JsonSerializer.SerializeToUtf8Bytes(new { code = error.Status, message = error.Message });
    }

    private sealed class PurchaseNoticeFixture(Guid receipt, GoodsReceiptLeafV1 part, FulfilmentRefV1 decision)
        : IPurchaseQualityNoticeSourceV1
    {
        public Task<PurchaseQualityNoticeOriginalV1?> HoldReadableOriginalAsync(CP6Context context, OperationsAccessV1 reader,
            FulfilmentRefV1 original, CancellationToken ct) => Task.FromResult<PurchaseQualityNoticeOriginalV1?>(
            decision == original ? new(context.CurrentTenantId, ScopeEnvironment, context.Database.CurrentTransaction!,
                receipt, part.Id, part.Source with { DocumentId = part.Source.DocumentId.ToUpperInvariant(),
                    LineId = part.Source.LineId.ToUpperInvariant() },
                decision, JsonSerializer.SerializeToUtf8Bytes(new { decision })) : null);
    }

    private sealed class PurchasePostProbe : DbCommandInterceptor
    {
        internal Queue<string> Aborts { get; } = new();
        internal int Po { get; set; }
        internal int Gr { get; set; }
        internal int Inbound { get; set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock(hashtextextended", StringComparison.Ordinal) &&
                command.Parameters.Cast<DbParameter>().Any(p => p.Value is string value && value.StartsWith("cp6-po/"))) Po++;
            if (command.CommandText.Contains("cp6_pur_gr_v1.hold_receipt(", StringComparison.Ordinal)) Gr++;
            if (command.CommandText.Contains("cp6_inbound_receipt_v1.hold_request(", StringComparison.Ordinal)) Inbound++;
            if (command.CommandText.Contains("INSERT INTO cp6_inbound_receipt_v1.facts ", StringComparison.Ordinal) &&
                command.Parameters.Cast<DbParameter>().Any(p => Equals(p.Value, "TERMINAL")) &&
                Aborts.TryDequeue(out var state))
                throw new PostgresException("隔离事务整笔回滚探针", "ERROR", "ERROR", state);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    // 到货与质检政策仅在隔离数据库用例提供。采购、库存、IN 和提交边界使用正式代码。
    private sealed class PendingGrOriginals(GrProfessionalFixture original) : IGoodsReceiptProfessionalSourceV1
    {
        public Task<GoodsReceiptArrivalOriginalV1?> HoldArrivalAsync(CP6Context db, Guid actor,
            FulfilmentRefV1 reference, CancellationToken ct) => original.HoldArrivalAsync(db, actor, reference, ct);

        public Task<bool> CanReadArrivalAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference,
            CancellationToken ct) => original.CanReadArrivalAsync(db, actor, reference, ct);

        public Task<bool> CanReadReceiptEvidenceAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference,
            CancellationToken ct) => original.CanReadReceiptEvidenceAsync(db, actor, reference, ct);

        public async Task<GoodsReceiptStockOriginalV1?> HoldStockAsync(CP6Context db, OperationsAccessV1 reader,
            GoodsReceiptFrozenV1 receipt, FulfilmentRefV1 reference, CancellationToken ct)
        {
            var proof = await original.HoldStockAsync(db, reader, receipt, reference, ct);
            if (proof == null || !original.HasQuality) return proof;
            return proof with
            {
                Lines = proof.Lines.Select(leaf => leaf with
                {
                    Line = leaf.Line with { QualityBasis = leaf.Line.QualityBasis! with { Kind = "REQUIRES_INSPECTION" } },
                    Authority = leaf.Authority with { QualityState = "PENDING" }
                }).ToArray()
            };
        }

        public Task<GoodsReceiptPolicyLeafV1?> HoldQualitySourceAsync(CP6Context db, Guid actor,
            GoodsReceiptFrozenV1 receipt, GoodsReceiptLeafV1 leaf, CancellationToken ct) =>
            original.HoldQualitySourceAsync(db, actor, receipt, leaf, ct);

        public Task<GoodsReceiptVoidOriginalV1?> HoldVoidAsync(CP6Context db, Guid actor,
            FulfilmentRefV1 reference, CancellationToken ct) => original.HoldVoidAsync(db, actor, reference, ct);
    }
}
