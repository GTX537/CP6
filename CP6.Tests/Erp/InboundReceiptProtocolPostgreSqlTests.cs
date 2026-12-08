using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task InboundProtocol_split_exact_source_replays_original_and_keeps_unknown_key()
    {
        var fault = new CommitFault();
        var receiptFailure = new InboundSecondStockLineFault();
        await using var h = await Seed(fault, receiptFailure);
        var setup = await PhysicalReturnSetup(h, false);
        await EngineeringAction(h, "wms-stock", "query");
        await EngineeringAction(h, "wms-stock", "edit");
        await EngineeringAction(h, "wms-inbound-receipt", "query");
        await EngineeringAction(h, "wms-inbound-receipt", "post");
        if (!await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT FROM cp6_scope_authorization_v1.environment WHERE singleton) AS "Value"
                """).SingleAsync()) await RegisterScope(h);
        var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(x => x.WarehouseCd == "W01");
        var location = await h.Db.Locations.AsNoTracking().SingleAsync(x => x.WarehouseCd == warehouse.WarehouseCd && x.LocationCd == "RMA-Q");
        var productCode = await h.Db.OutboundOrderDetails.AsNoTracking()
            .Where(x => x.Id == Guid.Parse(setup.Case.ShipmentLineId)).Select(x => x.ProductCd).SingleAsync();
        var dimensions = setup.Case.Dimensions with { Lot = new("TRACKED", "SIM-IN-40-60", "SIM-IN-40-60", null) };
        var authority = FormalRmaAuthority(h);
        var sequence = new WmsSequenceService(h.Db);
        var mover = new StockMovementService(h.Db, sequence, owner: authority);
        var protocol = new InboundService(h.Db, sequence, mover, owner: authority).ReceiptProtocol;
        var source = new SimulatedInboundSource();
        var enabledProtocol = new InboundService(h.Db, sequence, mover, owner: authority,
            receiptSources: new([source])).ReceiptProtocol;
        var sandbox = Guid.NewGuid();
        var output = Ref("MES", Guid.NewGuid().ToString("D"));
        var allowance = Ref("MES", "SIMULATED-OUTPUT-ALLOWANCE");
        var purpose = Ref("MES", "SIMULATED-PURPOSE");
        var quality = Ref("QA", "SIMULATED-EXPLICIT-SKIP");
        var destination = new ReturnStockPlaceV1("LOCATION", warehouse.Id, location.Id);
        var baseline = await h.Db.InboundReceipts.CountAsync();

        FulfilmentRefV1 Ref(string model, string id) => new(model, id, "1", RmaFormalStoreV1.Digest(new { model, id }));
        Task<T> InOwner<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> run) =>
            authority.ExecuteAsync(OperationsOwnerV1.Receipt, "query", true, run);

        async Task<(InboundRequestDraftV1 Draft, InboundProductionRequestV1 Input)> Register(string from, string to, string qty)
        {
            var input = new InboundProductionRequestV1(Guid.NewGuid(), "PRODUCTION", dimensions.SiteId, output,
                "FG-FINAL", new(from, to), qty, dimensions.BaseUomRef, null, destination, DateTimeOffset.UnixEpoch,
                "隔离夹具明确模拟最终产出授权");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(input, InboundReceiptContractV1.WireOptions);
            var draft = await protocol.RegisterProductionAsync(bytes, input.RequestKey, default);
            Assert.Equal(draft, await protocol.RegisterProductionAsync(bytes, input.RequestKey, default));
            var prepare = new InboundProductionPrepareV1("1", draft.InputDigest);
            var command = Guid.NewGuid();
            var pending = await protocol.PrepareProductionAsync(Guid.Parse(draft.Ref.Id), draft.EntityTag, command, prepare, default);
            Assert.Equal("FENCED", pending.Status);
            Assert.Null(pending.IntentRef);
            Assert.Null(pending.StockPlanRef);
            Assert.Equal(pending, await protocol.PrepareProductionAsync(Guid.Parse(draft.Ref.Id), draft.EntityTag, command, prepare, default));
            return (draft, input);
        }

        async Task<InboundGrantV1> Original((InboundRequestDraftV1 Draft, InboundProductionRequestV1 Input) item)
        {
            var (draft, input) = item;
            var key = input.RequestKey.ToString("D");
            var grant = Ref("MES", "SIMULATED-GRANT/" + key);
            var occurrence = new ReturnStockOccurrenceV1(source.Producer, "SIMULATED-OUTPUT-LEAF/" + key, "RECEIPT");
            var wire = new ReturnStockWireSourceV1(source.Producer, "PRODUCTION_RECEIPT", output.Id,
                input.OutputLineKey, $"OUTPUT/{output.Id}/RECEIPT/{key}", output.Version);
            var use = new ReturnStockUseV1("RECEIVE", dimensions.OriginPurposeRef, null, null);
            var line = new ReturnStockReceiptLineV1("P1", dimensions, destination, input.InputQty,
                new(wire, allowance, input.InputUom, null), new("EXPLICIT_SKIP", quality));
            var part = new ReturnStockPartV1("P1", wire, occurrence, input.InputQty, input.InputUom,
                input.InputQty, dimensions.BaseUomRef, allowance, StockPostingBusinessV1.Line(line));
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", wire, "RECEIPT", "RECEIVE",
                input.OccurredAt, [part], grant, new("SIMULATED-IN-SITE", purpose, purpose.Digest));
            var expected = new List<ReturnStockPoolVersionV1>();
            foreach (var pool in await h.Db.Stocks.AsNoTracking().Where(s => s.ProductCd == productCode &&
                         s.WarehouseCd == warehouse.WarehouseCd && s.LocationCd == location.LocationCd &&
                         s.LotNo == "SIM-IN-40-60").Select(s => s.Id).ToArrayAsync())
            {
                var revision = await h.Db.Database.SqlQuery<long>($"""
                    SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences
                    WHERE tenant_id={h.Tenant} AND pool_id={pool}
                    """).SingleAsync();
                expected.Add(new(pool, revision.ToString(CultureInfo.InvariantCulture)));
            }
            var request = new ReturnStockPlanRequestV1(wire,
                Ref("MES", "SIMULATED-MANIFEST/" + key) with { Digest = RmaFormalStoreV1.Digest(manifest) },
                input.OccurredAt, use, expected.ToArray(), JsonSerializer.SerializeToElement(new { kind = "RECEIPT", lines = new[] { line } },
                    InboundReceiptContractV1.WireOptions), input.Reason);
            var intent = new ReturnStockPlanRefV1(Guid.NewGuid(), "1", RmaFormalStoreV1.Digest(request));
            var stock = new StockPostingAuthorityV1(new(h.Tenant, h.User, ScopeEnvironment, "DEMO", null!, sandbox),
                intent, new(source.Producer, wire.ExecutionKey), manifest, request, grant,
                [new("P1", dimensions, productCode, "SIM-IN-40-60", null, allowance, dimensions.BaseUomRef, "100", use,
                    purpose, quality, "RELEASED", null, null, [], [new(warehouse.Id, location.Id, dimensions.SiteId, purpose)])],
                new Dictionary<FulfilmentRefV1, StockPostingConversionV1>());
            var original = new InboundGrantV1(draft.Ref, grant, null,
                [new("P1", output with { Id = output.Id.ToUpperInvariant() }, input.OutputLineKey, input.SourceRange, "100", grant, occurrence)], stock);
            source.Grants.Add(Guid.Parse(draft.Ref.Id), original);
            return original;
        }

        var forty = await Register("0", "40", "40");
        var sixty = await Register("40", "100", "60");
        var mirror = await Register("0", "40", "40");
        var firstId = Guid.Parse(forty.Draft.Ref.Id);
        var secondId = Guid.Parse(sixty.Draft.Ref.Id);
        Assert.Equal(forty.Draft.InputDigest, mirror.Draft.InputDigest);
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => protocol.PrepareProductionAsync(
            Guid.Parse(mirror.Draft.Ref.Id), forty.Draft.EntityTag, Guid.NewGuid(), new("1", mirror.Draft.InputDigest), default));
        Assert.Equal(412, stale.Status);
        var heldWithoutAdapter = await InOwner((a, ct) => protocol.PrepareWithinOwnerAsync(a, firstId, source, ct));
        Assert.Equal("FENCED", heldWithoutAdapter.Status);
        Assert.Null(heldWithoutAdapter.StockPlanRef);
        var firstGrant = await Original(forty);
        source.Grants[firstId] = firstGrant with { Stock = firstGrant.Stock with { Lines = [] } };
        Assert.Equal("FENCED", (await InOwner((a, ct) => protocol.PrepareWithinOwnerAsync(a, firstId, source, ct))).Status);
        source.Grants[firstId] = firstGrant;
        Assert.Equal("READY", (await InOwner((a, ct) => protocol.PrepareWithinOwnerAsync(a, firstId, source, ct))).Status);
        source.AbortOnce = "40001";
        var first = await protocol.ExecuteAsync(firstId, source, default);
        Assert.Equal(2, source.Decisions);
        Assert.Equal("POSTED", first.Status);
        Assert.StartsWith("RC", first.ReceiptNo);
        Assert.Equal("40", first.StockResult!.Result!.Roots.Single().Quantity);
        Assert.NotEqual(first.IntentRef!.Digest, first.StockResult.Result.SemanticDigest);
        Assert.NotEqual(firstGrant.Stock.Manifest.Parts.Single().LineBusinessDigest, first.StockResult.Result.SemanticDigest);

        var overlap = await Register("20", "60", "40");
        await Original(overlap);
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            InOwner((a, ct) => protocol.PrepareWithinOwnerAsync(a, Guid.Parse(overlap.Draft.Ref.Id), source, ct)));
        Assert.Equal("IN_SOURCE_RANGE_OCCUPIED", rejected.Message);

        await Original(sixty);
        Assert.Equal("READY", (await InOwner((a, ct) => protocol.PrepareWithinOwnerAsync(a, secondId, source, ct))).Status);
        source.AbortOnce = "40P01";
        source.AfterDecision = () => fault.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            protocol.ExecuteAsync(secondId, source, default))).Message);
        source.AfterDecision = null;
        var second = await enabledProtocol.QueryAsync(sixty.Input.RequestKey, default);
        Assert.Equal("POSTED", second.Status);
        Assert.StartsWith("RC", second.ReceiptNo);
        Assert.Equal("60", second.StockResult!.Result!.Roots.Single().Quantity);
        Assert.NotEqual(first.StockResult.OperationId, second.StockResult.OperationId);
        Assert.Equal(second.StockResult.OperationId, (await protocol.ExecuteAsync(secondId, source, default)).StockResult!.OperationId);
        Assert.Equal(first.StockResult.OperationId, (await protocol.ExecuteAsync(firstId, source, default)).StockResult!.OperationId);
        Assert.Equal(baseline + 2, await h.Db.InboundReceipts.CountAsync());
        Assert.Equal(100m, await h.Db.Stocks.Where(s => s.LotNo == "SIM-IN-40-60").SumAsync(s => s.PhysicalQty));
        var newKey = await Register("40", "100", "60");
        await Original(newKey);
        var newKeyDenied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            InOwner((a, ct) => protocol.PrepareWithinOwnerAsync(a, Guid.Parse(newKey.Draft.Ref.Id), source, ct)));
        Assert.Equal("IN_SOURCE_RANGE_OCCUPIED", newKeyDenied.Message);
        source.Visible = false;
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            InOwner((a, ct) => protocol.QueryWithinOwnerAsync(a, secondId, source, ct)));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            InOwner((a, ct) => protocol.QueryWithinOwnerAsync(a, Guid.NewGuid(), source, ct)));
        Assert.Equal((missing.Status, missing.Message), (hidden.Status, hidden.Message));
        var hiddenWork = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => enabledProtocol.ReadWorkAsync(second.WorkId!.Value, default));
        var missingWork = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => enabledProtocol.ReadWorkAsync(Guid.NewGuid(), default));
        Assert.Equal((missingWork.Status, missingWork.Message), (hiddenWork.Status, hiddenWork.Message));
        Assert.Equal(await OriginalErrorBody(missing), await OriginalErrorBody(hidden));
        Assert.Equal(await OriginalErrorBody(missingWork), await OriginalErrorBody(hiddenWork));
        Assert.Equal(baseline + 2, await h.Db.InboundReceipts.CountAsync());
        source.Visible = true;
        Assert.Equal(second.StockResult.OperationId,
            (await InOwner((a, ct) => protocol.QueryWithinOwnerAsync(a, secondId, source, ct))).StockResult!.OperationId);

        var toSeal = await Register("0", "40", "40");
        var toSealId = Guid.Parse(toSeal.Draft.Ref.Id);
        var closeKey = Guid.NewGuid();
        var close = await InOwner((a, ct) => protocol.StartCloseWithinOwnerAsync(a, toSealId, closeKey, "{}"u8.ToArray(), source, ct));
        Assert.Equal("UNKNOWN", close.Status);
        Assert.Equal("UNKNOWN", (await InOwner((a, ct) => protocol.SealWithinOwnerAsync(a, toSealId, closeKey, null, source, ct))).Status);
        source.ClosureProven = true;
        Assert.Equal("SEALED_NO_EFFECT", (await InOwner((a, ct) => protocol.SealWithinOwnerAsync(a, toSealId, closeKey, null, source, ct))).Status);
        source.ClosureProven = false;
        await Original(toSeal);
        Assert.Equal("SEALED_NO_EFFECT", (await InOwner((a, ct) => protocol.PrepareWithinOwnerAsync(a, toSealId, source, ct))).Status);
        Assert.Equal(baseline + 2, await h.Db.InboundReceipts.CountAsync());

        var purchase = new SimulatedInboundSource("PURCHASE", "PUR_GR");
        var grOperation = Guid.NewGuid();
        var grHash = RmaFormalStoreV1.Digest("明确模拟的原 GR 意图");
        var originalGrant = Ref("PUR_GR", "SIMULATED-GR-PERMIT");
        var parent = new ReturnStockWireSourceV1(purchase.Producer, "PURCHASE_RECEIPT", grOperation.ToString("D"), "BATCH",
            $"GR/{grOperation:D}/RECEIVE", "1");
        var use = new ReturnStockUseV1("RECEIVE", dimensions.OriginPurposeRef, null, null);
        var purchaseLines = Enumerable.Range(1, 2).Select(number =>
        {
            var lineId = Guid.NewGuid().ToString("D");
            var wire = parent with { LineId = lineId, ExecutionKey = $"GR/{grOperation:D}/LINE/{lineId}" };
            var lot = "SIM-IN-GR-" + number;
            var exactLot = dimensions with { Lot = new("TRACKED", lot, lot, null) };
            var lineAllowance = Ref("PUR_GR", "SIMULATED-ALLOWANCE/" + lineId);
            var leaf = new ReturnStockOccurrenceV1("PUR_GR", "SIMULATED-ARRIVAL/" + lineId, "SIMULATED-SLICE/" + lineId);
            var input = new ReturnStockReceiptLineV1(lineId, exactLot, destination, "10",
                new(wire, lineAllowance, dimensions.BaseUomRef, null), new("EXPLICIT_SKIP", quality));
            var part = new ReturnStockPartV1(lineId, wire, leaf, "10", dimensions.BaseUomRef, "10",
                dimensions.BaseUomRef, lineAllowance, StockPostingBusinessV1.Line(input));
            var facts = new StockPostingLineAuthorityV1(lineId, exactLot, productCode, lot, null, lineAllowance,
                dimensions.BaseUomRef, "10", use, purpose, quality, "RELEASED", null, null, [],
                [new(warehouse.Id, location.Id, dimensions.SiteId, purpose)]);
            var range = new InboundSourceRangeV1(lineId, Ref("PUR_GR", leaf.OccurrenceKey), lineId, new("0", "10"), "10", originalGrant, leaf);
            return (input, part, facts, range);
        }).ToArray();
        var purchaseManifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", parent, "RECEIPT", "RECEIVE",
            DateTimeOffset.UnixEpoch, purchaseLines.Select(l => l.part).ToArray(), originalGrant,
            new("SIMULATED-PURCHASE-SITE", purpose, purpose.Digest));
        var purchaseRequest = new ReturnStockPlanRequestV1(parent,
            Ref("PUR_GR", "SIMULATED-MANIFEST") with { Digest = RmaFormalStoreV1.Digest(purchaseManifest) },
            purchaseManifest.OccurredAt, use, [], JsonSerializer.SerializeToElement(new { kind = "RECEIPT",
                lines = purchaseLines.Select(l => l.input).ToArray() }, InboundReceiptContractV1.WireOptions),
            "隔离库的两行采购收货");
        var poId = Guid.NewGuid();
        var poRevisionId = Guid.NewGuid();
        var permitId = Guid.NewGuid();
        byte[] PurchaseInput(string mode, string hash) => JsonSerializer.SerializeToUtf8Bytes(new { mode,
            intent = new { operationId = grOperation, intentHash = hash, poId, poRevisionId, permitId,
                source = parent, manifest = purchaseManifest, posting = purchaseRequest, manifestRef = purchaseRequest.ExecutionManifestRef } },
            InboundReceiptContractV1.WireOptions);
        var originalKey = Guid.NewGuid();
        var demo = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            InOwner((a, ct) => protocol.RegisterPurchaseWithinOwnerAsync(a, grOperation, originalKey, PurchaseInput("DEMO", grHash), purchase, ct)));
        Assert.Equal("IN_PURCHASE_ADAPTER_FENCED", demo.Message);
        var purchaseRef = await InOwner((a, ct) => protocol.RegisterPurchaseWithinOwnerAsync(a, grOperation, originalKey,
            PurchaseInput("REAL", grHash), purchase, ct));
        Assert.Equal(purchaseRef, await InOwner((a, ct) => protocol.RegisterPurchaseWithinOwnerAsync(a, grOperation,
            Guid.NewGuid(), PurchaseInput("REAL", grHash), purchase, ct)));
        var purchaseId = Guid.Parse(purchaseRef.Id);
        var purchasePlanRef = new ReturnStockPlanRefV1(Guid.NewGuid(), "1", RmaFormalStoreV1.Digest(purchaseRequest));
        purchase.Grants.Add(purchaseId, new(purchaseRef, originalGrant, grHash, purchaseLines.Select(l => l.range).ToArray(),
            new(new(h.Tenant, h.User, ScopeEnvironment, "REAL", null!), purchasePlanRef, new(purchase.Producer, parent.ExecutionKey),
                purchaseManifest, purchaseRequest, originalGrant, purchaseLines.Select(l => l.facts).ToArray(),
                new Dictionary<FulfilmentRefV1, StockPostingConversionV1>())));
        Assert.Equal("READY", (await InOwner((a, ct) => protocol.PrepareWithinOwnerAsync(a, purchaseId, purchase, ct))).Status);
        receiptFailure.Armed = true;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => protocol.ExecuteAsync(purchaseId, purchase, default));
        Assert.Equal(2, receiptFailure.StockLines);
        Assert.False(await h.Db.Stocks.AnyAsync(s => s.LotNo.StartsWith("SIM-IN-GR-")));
        Assert.Equal(baseline + 2, await h.Db.InboundReceipts.CountAsync());
        var purchaseResult = await protocol.ExecuteAsync(purchaseId, purchase, default);
        Assert.Equal("POSTED", purchaseResult.Status);
        Assert.Equal(20m, await h.Db.Stocks.Where(s => s.LotNo.StartsWith("SIM-IN-GR-")).SumAsync(s => s.PhysicalQty));
        Assert.NotEqual(grHash, purchaseResult.IntentRef!.Digest);
        Assert.NotEqual(grHash, purchaseResult.StockResult!.Result!.SemanticDigest);
        Assert.Equal(purchaseResult.StockResult.OperationId,
            (await InOwner((a, ct) => protocol.QueryWithinOwnerAsync(a, purchaseId, purchase, ct))).StockResult!.OperationId);

        var wrongPlace = forty.Input with { RequestKey = Guid.NewGuid(), Destination = destination with { LocationId = Guid.NewGuid() } };
        var wrongBytes = JsonSerializer.SerializeToUtf8Bytes(wrongPlace, InboundReceiptContractV1.WireOptions);
        var noFallback = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            protocol.RegisterProductionAsync(wrongBytes, wrongPlace.RequestKey, default));
        Assert.Equal(404, noFallback.Status);
        var upperWire = JsonSerializer.Serialize(forty.Input, InboundReceiptContractV1.WireOptions)
            .Replace(output.Id, output.Id.ToUpperInvariant(), StringComparison.Ordinal);
        var invalidWire = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => protocol.RegisterProductionAsync(
            System.Text.Encoding.UTF8.GetBytes(upperWire), forty.Input.RequestKey, default));
        Assert.Equal(400, invalidWire.Status);
        var menuId = await h.Db.Sys_Menus.Where(m => m.MenuKey == "wms-inbound-receipt").Select(m => m.MenuId).SingleAsync();
        Assert.Equal(1, await h.Db.Sys_RoleActions.Where(a => a.RoleId == 72 && a.MenuId == menuId && a.ActionCode == "post").ExecuteDeleteAsync());
        var deniedInput = forty.Input with { RequestKey = Guid.NewGuid() };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => protocol.RegisterProductionAsync(
            JsonSerializer.SerializeToUtf8Bytes(deniedInput, InboundReceiptContractV1.WireOptions), deniedInput.RequestKey, default));
        Assert.Equal("POSTED", (await enabledProtocol.QueryAsync(forty.Input.RequestKey, default)).Status);
        Assert.Equal(baseline + 3, await h.Db.InboundReceipts.CountAsync());

        await using var foreign = await Seed();
        await EngineeringAction(foreign, "wms-inbound-receipt", "query");
        var otherAuthority = FormalRmaAuthority(foreign);
        var otherSequence = new WmsSequenceService(foreign.Db);
        var foreignProtocol = new InboundService(foreign.Db, otherSequence,
            new StockMovementService(foreign.Db, otherSequence, owner: otherAuthority), owner: otherAuthority).ReceiptProtocol;
        var acrossTenant = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            foreignProtocol.QueryAsync(forty.Input.RequestKey, default));
        Assert.Equal((missing.Status, missing.Message), (acrossTenant.Status, acrossTenant.Message));
    }

    private static async Task<byte[]> OriginalErrorBody(OrderPriceCorrectionException error)
    {
        var context = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var controller = new object();
        var executed = new ActionExecutedContext(context, [], controller) { Exception = error };
        await new OrderOwnerResultAttribute().OnActionExecutionAsync(
            new ActionExecutingContext(context, [], new Dictionary<string, object?>(), controller),
            () => Task.FromResult(executed));
        Assert.True(executed.ExceptionHandled);
        var response = Assert.IsType<ObjectResult>(executed.Result);
        Assert.Equal(error.Status, response.StatusCode);
        return JsonSerializer.SerializeToUtf8Bytes(response.Value);
    }

    [CurrentPermissionPostgresFact]
    public async Task InboundProtocol_committed_cut_and_native_lock_registration_follow_savepoints()
    {
        var trace = new InboundLockTrace();
        await using var h = await Seed(trace);
        await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var store = new InboundReceiptStoreV1(h.Db);
        var observed = new InboundReceiptStoreV1(peer);
        var request = new InboundRequestRowV1(Guid.NewGuid(), ScopeEnvironment, h.User, Guid.NewGuid(),
            "PRODUCTION", null, "{}"u8.ToArray(), new string('a', 64));
        await using (var create = await h.Db.Database.BeginTransactionAsync())
        {
            Assert.True(await store.Insert(request, default));
            await create.CommitAsync();
        }
        await using var writer = await h.Db.Database.BeginTransactionAsync();
        await using var reader = await peer.Database.BeginTransactionAsync();
        await writer.CreateSavepointAsync("before_in_lock");
        await store.HoldSources(["SIMULATED-SOURCE"], default);
        await store.HoldSources(["SIMULATED-SOURCE"], default);
        await store.HoldRequest(request.Id, default);
        await store.HoldRequest(request.Id, default);
        Assert.Equal((1, 1), (trace.Source, trace.Request));
        await writer.RollbackToSavepointAsync("before_in_lock");
        await store.HoldSources(["SIMULATED-SOURCE"], default);
        await store.HoldRequest(request.Id, default);
        Assert.Equal((2, 2), (trace.Source, trace.Request));
        await store.Append(request.Id, "GRANT", Guid.NewGuid(), new { simulated = true }, default);
        Assert.True(await store.HasStaged(request.Id, "GRANT", default));
        Assert.Empty(await store.Committed(request.Id, await store.Capture(default), default));
        var before = await observed.Capture(default);
        Assert.Empty(await observed.Committed(request.Id, before, default));
        await writer.CommitAsync();
        Assert.Empty(await observed.Committed(request.Id, before, default));
        Assert.Single(await observed.Committed(request.Id, await observed.Capture(default), default));
    }

    private sealed class InboundLockTrace : DbCommandInterceptor
    {
        internal int Source { get; private set; }
        internal int Request { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("cp6_inbound_receipt_v1.hold_source", StringComparison.Ordinal)) Source++;
            if (command.CommandText.Contains("cp6_inbound_receipt_v1.hold_request", StringComparison.Ordinal)) Request++;
            return ValueTask.FromResult(result);
        }
    }

    private sealed class InboundSecondStockLineFault : SaveChangesInterceptor
    {
        internal bool Armed { get; set; }
        internal int StockLines { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Armed || eventData.Context?.ChangeTracker.Entries<StockTransaction>().Any(e =>
                    e.State == EntityState.Added && e.Entity.LotNo.StartsWith("SIM-IN-GR-", StringComparison.Ordinal)) != true)
                return ValueTask.FromResult(result);
            if (++StockLines == 2)
            {
                Armed = false;
                throw new OrderPriceCorrectionException("SIMULATED_SECOND_INBOUND_LINE_FAILURE", 409);
            }
            return ValueTask.FromResult(result);
        }
    }

    // 隔离模拟来源只在测试夹具中登记，库存、收货、权限和回滚均使用真实 Owner。
    private sealed class SimulatedInboundSource(string kind = "PRODUCTION", string producer = "MES_OUTPUT") : IInboundReceiptSourceV1
    {
        internal Dictionary<Guid, InboundGrantV1> Grants { get; } = new();
        internal bool Visible { get; set; } = true;
        internal string? AbortOnce { get; set; }
        internal Action? AfterDecision { get; set; }
        internal bool ClosureProven { get; set; }
        internal int Decisions { get; private set; }
        public string SourceKind => kind;
        public string Producer => producer;

        public Task<bool> CanReadRequestAsync(CP6Context db, OperationsAccessV1 reader, InboundRequestRowV1 request, CancellationToken ct) =>
            Task.FromResult(Visible && reader.ActorId == request.ActorId && reader.OwnsContext(db));

        public Task<InboundGrantV1?> ReadCommittedGrantAsync(CP6Context db, OperationsAccessV1 reader, InboundRequestRowV1 request,
            CancellationToken ct) => Task.FromResult(Visible && Grants.TryGetValue(request.Id, out var grant)
            ? grant with { Stock = Bind(db, reader, grant.Stock) } : null);

        public Task<StockPostingAuthorityV1?> ReadPlanAsync(CP6Context db, OperationsAccessV1 reader,
            ReturnStockPlanRefV1 intent, CancellationToken ct)
        {
            var plan = Grants.Values.SingleOrDefault(g => g.Stock.Intent == intent)?.Stock;
            return Task.FromResult(Visible && plan != null ? Bind(db, reader, plan) : null);
        }

        public Task<StockPostingAuthorityV1?> HoldCurrentAsync(CP6Context db, OperationsAccessV1 current,
            ReturnStockPlanRefV1 intent, CancellationToken ct) => ReadPlanAsync(db, current, intent, ct);

        public Task<bool> CanReadOriginalAsync(CP6Context db, OperationsAccessV1 reader, StockPostingOriginalV1 original, CancellationToken ct) =>
            Task.FromResult(Visible && reader.OwnsContext(db));

        public Task<FulfilmentRefV1?> HoldBeforeGrantClosureAsync(CP6Context db, OperationsAccessV1 access,
            InboundRequestRowV1 request, Guid closeKey, CancellationToken ct) => Task.FromResult<FulfilmentRefV1?>(ClosureProven
                ? new("MES", closeKey.ToString("D"), "1", RmaFormalStoreV1.Digest(new { request.Id, closeKey, simulated = true })) : null);

        public async Task RequireFinalAsync(CP6Context db, OperationsAccessV1 current, StockPostingAuthorityV1 admitted,
            ReturnStockResponseV1 result, CancellationToken ct)
        {
            Decisions++;
            Assert.Same(admitted.Scope.Transaction, db.Database.CurrentTransaction);
            var abort = AbortOnce;
            AbortOnce = null;
            if (abort == "40001") await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE serialization_failure; END $$", ct);
            if (abort == "40P01") await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE deadlock_detected; END $$", ct);
            AfterDecision?.Invoke();
        }

        private static StockPostingAuthorityV1 Bind(CP6Context db, OperationsAccessV1 access, StockPostingAuthorityV1 plan) =>
            plan with { Scope = plan.Scope with { Actor = access.ActorId, Transaction = db.Database.CurrentTransaction! } };
    }

    [CurrentPermissionPostgresFact]
    public async Task InboundProtocol_original_storage_has_no_public_or_inherited_direct_grants()
    {
        await using var h = await Seed();
        var tables = await h.Db.Database.SqlQueryRaw<string>("""
            SELECT c.relname::text AS "Value" FROM pg_class c
            JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname='cp6_inbound_receipt_v1' AND c.relkind='r'
            ORDER BY c.relname
            """).ToArrayAsync();
        Assert.Equal(["facts", "requests", "source_ranges", "source_roots"], tables);
        Assert.False(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (
              SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE n.nspname='cp6_inbound_receipt_v1' AND a.grantee=0
              UNION ALL
              SELECT FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
              CROSS JOIN LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
              WHERE n.nspname='cp6_inbound_receipt_v1' AND a.grantee=0
            ) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task InboundProtocol_forward_migration_preserves_history_and_derives_direct_receipt_acl()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261207120000_StockCommittedExecutionsV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var original = new InboundReceipt { ReceiptNo = "SIM-ORIGINAL", Status = InboundReceiptStatus.Confirmed,
            WarehouseCd = "SIM", ReceiveDateTime = DateTime.UnixEpoch };
        db.InboundReceipts.Add(original);
        db.InboundReceiptDetails.Add(new InboundReceiptDetail { ReceiptNo = original.ReceiptNo, LineNo = 1, LocationCd = "SIM-L",
            ProductCd = "SIM", ReceivedQty = 1.23456789m });
        await db.SaveChangesAsync();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var group = "inbound_group_" + suffix;
        var member = "inbound_member_" + suffix;
        var master = "inbound_master_" + suffix;
        var noUsage = "inbound_without_schema_" + suffix;
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        async Task<string> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)!;
        }
        async Task<string[]> Originals() =>
        [
            await Scalar($"""SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex') FROM public."T_InboundReceipt" r WHERE r."TenantId"='{tenant}'"""),
            await Scalar($"""SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex') FROM public."T_InboundReceiptDetail" r WHERE r."TenantId"='{tenant}'""")
        ];
        var before = await Originals();
        Assert.All(before, hash => Assert.Equal(64, hash.Length));
        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {master}; CREATE ROLE {noUsage};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public TO {group},{master},{noUsage};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {group};
            GRANT SELECT,INSERT ON public."T_InboundReceipt",public."T_InboundReceiptDetail",cp6_main_owner_v1.operations TO {group},{noUsage};
            GRANT SELECT ON public."T_Warehouse" TO {master};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Originals());
        Assert.Equal("True", await Scalar($"""
            SELECT NOT EXISTS (
                SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.nspname='cp6_inbound_receipt_v1' AND a.grantee IN (0,'{member}'::regrole)
                UNION ALL
                SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_inbound_receipt_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole)
                UNION ALL
                SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace='cp6_inbound_receipt_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
            AND NOT has_table_privilege('{master}','cp6_inbound_receipt_v1.requests','SELECT')
            AND NOT has_table_privilege('{noUsage}','cp6_inbound_receipt_v1.facts','INSERT')
            """));
        var id = Guid.NewGuid();
        await Execute($"""
            SET ROLE {member};
            INSERT INTO cp6_inbound_receipt_v1.requests
              (tenant_id,id,environment_id,actor_id,request_key,source_kind,input,digest)
            VALUES('{tenant}','{id}','{ScopeEnvironment}','{Guid.NewGuid()}','{Guid.NewGuid()}','PRODUCTION',decode('7b7d','hex'),repeat('a',64));
            SELECT cp6_inbound_receipt_v1.hold_request('{tenant}','{id}');
            """);
        Assert.Equal("1", await Scalar($"SELECT count(*) FROM cp6_inbound_receipt_v1.requests WHERE tenant_id='{tenant}'"));
        await Execute($"RESET ROLE; REVOKE {group} FROM {member}");
        Assert.Equal("False", await Scalar($"SELECT has_table_privilege('{member}','cp6_inbound_receipt_v1.requests','SELECT')"));
    }
}
