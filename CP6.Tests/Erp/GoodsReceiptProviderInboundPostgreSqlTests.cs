using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task GoodsReceipt_Purchase_source_40_60_grant_IN_adoption_unknown_quality_and_original_recovery()
    {
        var commit = new CommitFault();
        var fault = new GrAbortProbe();
        await using var h = await Seed(commit, fault);
        var fixture = await PhysicalReturnSetup(h, false);
        foreach (var (menu, action) in new[] { ("pur-gr", "query"), ("pur-gr", "add"), ("pur-gr", "scope.void"),
            ("pur-po", "query"), ("pur-po", "source.read"), ("pur-po", "commercial.read"), ("pur-rfq", "query"),
            ("pur-rfq", "conversion.read"), ("wms-stock", "query"), ("wms-stock", "edit"),
            ("wms-inbound-receipt", "query"), ("wms-inbound-receipt", "post") })
            await EngineeringAction(h, menu, action);
        if (!await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT FROM cp6_scope_authorization_v1.environment WHERE singleton) AS "Value"
                """).SingleAsync()) await RegisterScope(h);
        var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(w => w.WarehouseCd == "W01");
        var location = await h.Db.Locations.AsNoTracking().SingleAsync(l => l.WarehouseCd == "W01" && l.LocationCd == "RMA-Q");
        var item = await h.Db.OutboundOrderDetails.AsNoTracking()
            .Where(l => l.Id == Guid.Parse(fixture.Case.ShipmentLineId)).Select(l => l.ProductCd).SingleAsync();
        var dimensions = fixture.Case.Dimensions;
        var order = await SeedGrPurchaseOriginal(h, item, dimensions.BaseUomRef.Id);
        var (poId, poRevision, poLine, schedule, portion) = (order.Order, order.Revision, order.Line, order.Schedule, order.Portion);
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
        var accessOwner = new OperationsOwnerV1(h.Db, http, _ => Task.FromResult(h.User), catalog.Capture);
        var rfq = new RfqRevisionOwner(h.Db, accessOwner, http, null!, null!, new EphemeralDataProtectionProvider(),
            TimeProvider.System, null!, null!, null!) { Catalog = catalog.Capture };
        var purchase = new PurchaseOrderCommercialOwner(h.Db, accessOwner, http, rfq, null!, TimeProvider.System) { Catalog = catalog.Capture };
        var arrivalRef = GrTestRef("SIMULATED_ARRIVAL_OWNER", Guid.NewGuid().ToString("D"));
        var stockProof = GrTestRef("SIMULATED_STOCK_AND_QA_OWNER", Guid.NewGuid().ToString("D"));
        var simulated = new GrProfessionalFixture(new(Guid.Empty, arrivalRef, arrivalRef.Owner, "隔离库来货事件", poId,
            "SIM-GR-SUPPLIER", "SIM-GR-SITE", DateTimeOffset.UnixEpoch, [
                new("1", item, "100", dimensions.BaseUomRef),
                new("2", item, "100", dimensions.BaseUomRef)
            ]), stockProof, dimensions, new("LOCATION", warehouse.Id, location.Id));
        var owner = new GoodsReceiptProviderV1(h.Db, accessOwner, purchase, simulated);
        var sequence = new WmsSequenceService(h.Db);
        var inlet = new InboundService(h.Db, sequence, new StockMovementService(h.Db, sequence, owner: accessOwner),
            owner: accessOwner).ReceiptProtocol;
        var participant = (IInboundReceiptSourceV1)owner;

        simulated.EvidenceTenant = Guid.NewGuid();
        var crossTenant = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.RegisterArrivalAsync(Guid.NewGuid(), new(poId, arrivalRef), default));
        Assert.Equal((404, "GR_ORIGINAL_NOT_FOUND"), (crossTenant.Status, crossTenant.Message));
        simulated.EvidenceTenant = null;
        var originalArrival = await owner.RegisterArrivalAsync(Guid.NewGuid(), new(poId, arrivalRef), default);
        var arrivalId = originalArrival.ResourceId;
        GoodsReceiptSliceInputV1 Line(string arrivalLine, string from, string to) =>
            new(arrivalLine, poLine, schedule, portion, new(from, to));
        GoodsReceiptRegistrationV1 Intent(params GoodsReceiptSliceInputV1[] lines) => new(arrivalId, poRevision, lines);
        var fortyKey = Guid.NewGuid();
        var fortyInput = Intent(Line("1", "0", "40"));
        commit.Armed = true;
        var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RegisterReceiptAsync(fortyKey, fortyInput, default));
        Assert.Equal("GR_OUTCOME_UNKNOWN", unknown.Message);
        var forty = await owner.QueryAsync(fortyKey, default);
        Assert.Equal("UNKNOWN", forty.Original.GetProperty("quality").GetString());
        Assert.Equal(forty.Original.GetRawText(), (await owner.RegisterReceiptAsync(fortyKey, fortyInput, default)).Original.GetRawText());
        var rekeyed = await owner.RegisterReceiptAsync(Guid.NewGuid(), fortyInput, default);
        Assert.Equal(forty.ResourceId, rekeyed.ResourceId);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_pur_gr_v1.receipts
            WHERE tenant_id={h.Tenant} AND arrival_id={arrivalId} AND po_id={poId}
            """).SingleAsync());

        var invalid = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RegisterReceiptAsync(Guid.NewGuid(),
            Intent(Line("1", "40", "80"), Line("2", "0", "21")), default));
        Assert.Equal("GR_PO_OVER_RECEIPT", invalid.Message);
        var sixtyKey = Guid.NewGuid();
        var sixtyInput = Intent(Line("1", "40", "100"));

        var second = order.Statement with { Sequence = 2, PredecessorResponseRef = order.Statement.ResponseRef,
            ResponseRef = new("SIMULATED_SUPPLIER", Guid.NewGuid().ToString("D"), "2") };
        var third = second with { Sequence = 3, PredecessorResponseRef = second.ResponseRef,
            ResponseRef = new("SIMULATED_SUPPLIER", Guid.NewGuid().ToString("D"), "3") };
        await Within(async _ =>
        {
            var store = new GoodsReceiptStoreV1(h.Db);
            await purchase.HoldReceiptOrder(poId, store, default);
            await WriteGrSupplierEvent(h, order, third, 4);
            // 同一事务内先到的后继尚未提交，当前已确认预算保持原来 100。
            var budget = await purchase.ReceiptBudget(poId, h.User, poRevision, await store.Capture(default), default);
            Assert.Equal(100, Assert.Single(budget.Schedules).Ceiling);
            return true;
        });
        var gap = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RegisterReceiptAsync(sixtyKey, sixtyInput, default));
        Assert.Equal("GR_PO_LEAF_UNPROVEN", gap.Message);
        await Within(async _ =>
        {
            await WriteGrSupplierEvent(h, order, second, 5);
            await WriteGrSupplierEvent(h, order, third, 6, confirmed: true);
            return true;
        });
        fault.States.Enqueue("40001");
        fault.States.Enqueue("40P01");
        var sixty = await owner.RegisterReceiptAsync(sixtyKey, sixtyInput, default);
        Assert.Equal(2, fault.Aborts);
        Assert.Equal(sixtyKey, sixty.RequestKey);
        var registerView = await owner.ReadReceiptAsync(forty.ResourceId, default);
        var purchaseLeaf = Assert.Single(registerView.Parts);
        var qualityPort = (IQualityPurchaseSourceV1)owner;
        await Within(async _ =>
        {
            var domain = new EngineeringSourceRefV1(purchaseLeaf.Domain.Owner, purchaseLeaf.Id, purchaseLeaf.Domain.Version,
                purchaseLeaf.Domain.Digest);
            var basis = await qualityPort.HoldPurchaseAsync(h.Db, h.User, ScopeEnvironment, "REAL", purchaseLeaf.Source,
                purchaseLeaf.Id.ToString("D"), default);
            var aliasedSource = purchaseLeaf.Source with { DocumentId = purchaseLeaf.Source.DocumentId.ToUpperInvariant(),
                LineId = purchaseLeaf.Source.LineId.ToUpperInvariant() };
            var aliased = await qualityPort.HoldPurchaseAsync(h.Db, h.User, ScopeEnvironment, "REAL", aliasedSource,
                purchaseLeaf.Id.ToString("D").ToUpperInvariant(), default);
            var population = await qualityPort.ReadAuthorizedCurrentAsync(h.Db, h.User, ScopeEnvironment, "REAL", domain, default);
            var mapped = await qualityPort.HoldMappingAsync(h.Db, h.User, ScopeEnvironment, "REAL", domain,
                purchaseLeaf.Id.ToString("D").ToUpperInvariant(), default);
            Assert.NotNull(basis);
            Assert.NotNull(aliased);
            Assert.Equal(basis.Original, aliased.Original);
            Assert.NotNull(population);
            Assert.NotNull(mapped);
            Assert.Equal("40.00000000", basis.Original.ReceiptQuantity);
            Assert.Equal(basis.Source, mapped.Mapping.Domain);
            Assert.Equal(population.Source, mapped.SourceCut.Source);
            Assert.Equal(purchaseLeaf.Source, mapped.Mapping.Source);
            return true;
        });
        Assert.Equal("GR_STOCK_OR_QUALITY_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.IssueGrantAsync(Guid.NewGuid(), forty.ResourceId, new(stockProof), default))).Message);
        simulated.HasQuality = true;
        var menuId = await h.Db.Sys_Menus.Where(m => m.MenuKey == "pur-gr").Select(m => m.MenuId).SingleAsync();
        var grantKey = Guid.NewGuid();
        Assert.Equal(1, await h.Db.Sys_RoleActions.Where(a => a.RoleId == 72 && a.MenuId == menuId && a.ActionCode == "add")
            .ExecuteDeleteAsync());
        var deniedWrite = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.IssueGrantAsync(grantKey, forty.ResourceId, new(stockProof), default));
        Assert.Equal((404, "GR_ORIGINAL_NOT_FOUND"), (deniedWrite.Status, deniedWrite.Message));
        Assert.Equal(forty.Original.GetRawText(), (await owner.QueryAsync(fortyKey, default)).Original.GetRawText());
        await EngineeringAction(h, "pur-gr", "add");
        var permitForty = await owner.IssueGrantAsync(grantKey, forty.ResourceId, new(stockProof), default);
        var permitSixty = await owner.IssueGrantAsync(Guid.NewGuid(), sixty.ResourceId, new(stockProof), default);
        Assert.Equal("NOT_RECEIVED", permitSixty.Original.GetProperty("physical").GetString());
        Assert.Equal("EXPLICIT_SKIP", permitSixty.Original.GetProperty("quality").GetString());
        var inboundForty = await Within(a => owner.RegisterInboundWithinOwnerAsync(a, inlet, forty.ResourceId, default));
        var inboundSixty = await Within(a => owner.RegisterInboundWithinOwnerAsync(a, inlet, sixty.ResourceId, default));
        var preparedForty = await Within(a => inlet.PrepareWithinOwnerAsync(a, Guid.Parse(inboundForty.Id), participant, default));
        var preparedSixty = await Within(a => inlet.PrepareWithinOwnerAsync(a, Guid.Parse(inboundSixty.Id), participant, default));
        Assert.Equal("READY", preparedForty.Status);
        Assert.Equal("READY", preparedSixty.Status);
        var plan = new InboundReceiptStoreV1(h.Db);
        var spans = await Within(async _ =>
        {
            var cut = await plan.Capture(default);
            var rows = await plan.Committed(Guid.Parse(inboundForty.Id), cut, default);
            var fortyPlan = rows.Single(x => x.Stage == "STOCK_PLAN").Read<InboundFrozenPlanV1>();
            var sixtyRows = await plan.Committed(Guid.Parse(inboundSixty.Id), cut, default);
            var sixtyPlan = sixtyRows.Single(x => x.Stage == "STOCK_PLAN").Read<InboundFrozenPlanV1>();
            Assert.Equal(permitForty.Original.GetProperty("grant").GetProperty("id").GetString(), fortyPlan.GrantRef.Id);
            Assert.Equal(fortyPlan.Manifest.Parts[0].Occurrence, fortyPlan.Ranges[0].Leaf);
            Assert.Equal(sixtyPlan.Manifest.Parts[0].Occurrence, sixtyPlan.Ranges[0].Leaf);
            Assert.Equal(fortyPlan.Ranges[0].Leaf.OccurrenceKey, sixtyPlan.Ranges[0].Leaf.OccurrenceKey);
            return new[] { fortyPlan.Ranges[0].Range, sixtyPlan.Ranges[0].Range };
        });
        Assert.Equal(new FulfilmentRangeV1("0.00000000", "40.00000000"), spans[0]);
        Assert.Equal(new FulfilmentRangeV1("40.00000000", "100.00000000"), spans[1]);
        var received = await Within(a => inlet.CommitWithinOwnerAsync(a, Guid.Parse(inboundForty.Id), participant, default));
        Assert.Equal("POSTED", received.Status);
        var beforeVoid = await owner.ReadReceiptAsync(forty.ResourceId, default);
        var otherReceipt = await owner.ReadReceiptAsync(sixty.ResourceId, default);
        Assert.Equal(beforeVoid.ScopeVersion, otherReceipt.ScopeVersion);
        Assert.Equal("RECEIVED", beforeVoid.Physical);
        Assert.Equal("EXPLICIT_SKIP", beforeVoid.Quality);
        var tag = GoodsReceiptProviderV1.CurrentScopeTag(beforeVoid);
        var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
        simulated.Correction = new(h.Tenant, ScopeEnvironment, "REAL", null!, forty.ResourceId, 1, beforeVoid.StockOperation!.Value,
            correction, [new(beforeVoid.Parts[0].Id, [new("0", "10"), new("20", "40")], [new("10", "20")])]);
        var wrongTargetTag = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ApplyVoidAsync(Guid.NewGuid(), sixty.ResourceId, tag, new(correction), default));
        Assert.Equal((412, "GR_SCOPE_STALE"), (wrongTargetTag.Status, wrongTargetTag.Message));
        var voidKey = Guid.NewGuid();
        var successor = await owner.ApplyVoidAsync(voidKey, forty.ResourceId, tag, new(correction), default);
        var afterVoid = await owner.ReadReceiptAsync(forty.ResourceId, default);
        Assert.Equal("RECEIVED", afterVoid.Physical);
        Assert.Equal("SCOPE_CONFLICT", afterVoid.Quality);
        Assert.Equal(new FulfilmentRangeV1("20.00000000", "40.00000000"), afterVoid.Scope[0].Effective[1]);
        Assert.Equal("30.00000000", Assert.Single(afterVoid.Amounts).EffectiveQuantity);
        Assert.Equal(40m, InboundReceiptContractV1.Quantity(Assert.Single(afterVoid.Amounts).OriginalPhysicalQuantity));
        Assert.Equal(successor.Original.GetRawText(), (await owner.QueryAsync(voidKey, default)).Original.GetRawText());
        Assert.Equal("REGISTERED", (await owner.QueryAsync(fortyKey, default)).Original.GetProperty("commercial").GetString());

        simulated.Disclose = false;
        var missingKey = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.QueryAsync(Guid.NewGuid(), default));
        var hiddenKey = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.QueryAsync(fortyKey, default));
        var hiddenConflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.RegisterReceiptAsync(fortyKey, Intent(Line("1", "5", "35")), default));
        Assert.Equal((missingKey.Status, missingKey.Message), (hiddenKey.Status, hiddenKey.Message));
        Assert.Equal((missingKey.Status, missingKey.Message), (hiddenConflict.Status, hiddenConflict.Message));
        var api = new GoodsReceiptController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        await Same404(() => api.ReadReceipt(Guid.NewGuid(), owner, default), () => api.ReadReceipt(forty.ResourceId, owner, default));
        await Same404(() => api.ReadArrival(Guid.NewGuid(), owner, default), () => api.ReadArrival(arrivalId, owner, default));
        await Same404(() => api.QueryProviderCommand(Guid.NewGuid(), owner, default), () => api.QueryProviderCommand(fortyKey, owner, default));
        simulated.Disclose = true;
        Assert.Equal(forty.Original.GetRawText(), (await owner.QueryAsync(fortyKey, default)).Original.GetRawText());

        async Task<T> Within<T>(Func<OperationsAccessV1, Task<T>> execute)
        {
            await using var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            await AuthenticationCompletionGateV1.AcquireAsync(h.Db, default);
            var stamp = await accessOwner.AuthorityAsync(OperationsOwnerV1.Receipt, "query", default);
            var access = new OperationsAccessV1(h.Db, accessOwner, stamp) { HoldsWriteFence = true };
            var result = await execute(access);
            await accessOwner.ValidateFinalAuthorityAsync(access, h.User, default);
            await transaction.CommitAsync();
            return result;
        }

        static async Task Same404(Func<Task<IActionResult>> absent, Func<Task<IActionResult>> hidden)
        {
            var left = Assert.IsType<ObjectResult>(await absent());
            var right = Assert.IsType<ObjectResult>(await hidden());
            Assert.Equal(404, left.StatusCode);
            Assert.Equal(left.StatusCode, right.StatusCode);
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(left.Value), JsonSerializer.SerializeToUtf8Bytes(right.Value));
        }
    }

    private sealed record GrPoFixture(Guid Order, Guid Revision, Guid Line, Guid Schedule, Guid Portion,
        string Site, string Legal, string Supplier, string Digest, DateTimeOffset Until, PurchaseOrderCommercialOwner.Statement Statement);

    private static async Task<GrPoFixture> SeedGrPurchaseOriginal(
        Harness h, string item, string unit, RfqFinanceSetup? finance = null, string site = "SIM-GR-SITE")
    {
        var legal = finance == null ? "SIM-GR-LEGAL" : UseLegal;
        const string supplier = "SIM-GR-SUPPLIER";
        var until = DateTimeOffset.UtcNow.AddHours(2);
        var rfq = Guid.NewGuid();
        var group = Guid.NewGuid();
        var order = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var line = Guid.NewGuid();
        var schedule = Guid.NewGuid();
        var portion = Guid.NewGuid();
        var commonHash = new string('a', 64);
        var tokens = new byte[8];
        var poNo = "SIM-GR-" + order.ToString("N")[..12];
        var fxOriginal = finance?.Rate is { } fx ? new RfqSourceOriginal("FX", "隔离采购外币原件", fx.Version.Version) : null;
        var termsSource = new RfqSourceOriginal("CONTRACT", "隔离采购外币选择", "1");
        var groupBody = RfqCommercialWire.Canonical(new RfqContent<RfqProtectedBody>(new(rfq, group, commonHash, []),
            fxOriginal == null ? [] : [fxOriginal, termsSource]));
        var part = new PoSourcePart(portion, Guid.NewGuid(), new(new("SIMULATED_PR_OWNER", Guid.NewGuid().ToString("D"), "1"),
            Guid.NewGuid(), line, 1, "100.000000", unit, "隔离测试采购份额"));
        var currency = finance?.Currency ?? "CNY";
        var terms = new RfqTerms("KNOWN", "EXACT", currency, unit, unit, "1", [], null, null, new("NONE", null, null),
            [], new(null, null, null, null, "ACK", null, null, "SUPPLIER"), new("NO_END", null, null, null, null), null, null);
        var payload = JsonSerializer.SerializeToElement(new { fixture = "WP07-06 隔离模拟采购原件" });
        var content = new PoCommercialContent(supplier, site, currency, payload,
            [new(line, 1, Guid.NewGuid(), item, "100.000000", unit, "100.0000", [], terms, null, null, commonHash, commonHash,
                payload, [new(schedule, "100.000000", unit, [part])])], [], []);
        var bytes = PurchaseOrderCommercialOwner.Canonical(content);
        var digest = RfqCommercialWire.Hash(bytes);
        var response = new RfqRef("SIMULATED_SUPPLIER", Guid.NewGuid().ToString("D"), "1");
        var supplierAuthority = new RfqRef("SIMULATED_SUPPLIER_AUTHORITY", Guid.NewGuid().ToString("D"), "1");
        var statement = new PurchaseOrderCommercialOwner.Statement(schedule, response, null, "SIM-GR", 1, "ACCEPTED",
            "100.000000", unit, commonHash, DateTimeOffset.UnixEpoch, supplierAuthority, null);
        statement = statement with { SemanticHash = PurchaseOrderCommercialOwner.ResponseHash(supplier, revision, digest, statement) };
        var declaration = new RfqRef("PO_SUPPLIER_CURRENT", schedule.ToString("D"), "1");
        var evidence = PurchaseOrderCommercialOwner.Canonical(new PurchaseOrderCommercialOwner.CurrentDeclaration(order, supplier,
            revision, digest, [statement], declaration, statement.EffectiveAt, until, [schedule]));
        var issue = PurchaseOrderCommercialOwner.Canonical(new { hash = digest, approvalId = Guid.NewGuid(),
            recipient = "SIM-GR-SUPPLIER", dispatchKey = Guid.NewGuid(), evidence = Array.Empty<RfqRef>() });
        var ack = Guid.NewGuid();
        var ackBody = PurchaseOrderCommercialOwner.Canonical(new
        {
            input = new PurchaseOrderCommercialOwner.AckInput(revision.ToString("D"), digest, response,
                [new(schedule.ToString("D"), statement.Quantity, unit, "ACCEPTED", null, null)], null),
            statements = new[] { statement },
            evidence = Array.Empty<RfqRef>()
        });
        var confirmation = PurchaseOrderCommercialOwner.Canonical(new { acknowledgementId = ack, scheduleIds = new[] { schedule },
            responseHeadBindings = new[] { new PurchaseOrderCommercialOwner.HeadExpected(schedule.ToString("D"), schedule.ToString("D"), "1", response) },
            assessments = Array.Empty<object>(), evidence = new[] { declaration } });
        await using var tx = await h.Db.Database.BeginTransactionAsync(finance == null ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.site_access VALUES ({h.Tenant},{h.User},{legal},{site},'REAL',{until},{finance?.Context});
            INSERT INTO cp6_po_v1.site_access VALUES ({h.Tenant},{h.User},{legal},{site},'REAL',{until},{finance?.Context});
            INSERT INTO cp6_rfq_v1.rfqs VALUES ({h.Tenant},{rfq},{poNo},{h.User},{legal},{site},NULL,'PROCUREMENT');
            INSERT INTO cp6_rfq_v1.records (tenant_id,id,rfq_id,kind,family,revision,token,creator,raw_body,content)
            VALUES ({h.Tenant},{group},{rfq},'GROUP_CLAIM',{group},1,{tokens},{h.User},{groupBody},{groupBody});
            INSERT INTO cp6_po_v1.orders (tenant_id,id,po_no,creator,legal,site,mode,source_kind,creation_key,
                manifest_hash,initial_revision,supplier,currency)
            VALUES ({h.Tenant},{order},{poNo},{h.User},{legal},{site},'REAL','RFQ',{group},{commonHash},{revision},{supplier},{currency});
            INSERT INTO cp6_po_v1.revisions (tenant_id,po_id,id,business_revision,content) VALUES ({h.Tenant},{order},{revision},1,{bytes});
            INSERT INTO cp6_po_v1.evidence VALUES ({h.Tenant},{legal},{site},'REAL',{declaration.Owner},{declaration.Id},'1',1,{evidence});
            INSERT INTO cp6_po_v1.evidence_readers VALUES ({h.Tenant},{site},{declaration.Owner},{declaration.Id},{h.User},{until});
            INSERT INTO cp6_po_v1.events (tenant_id,po_id,revision_id,id,ordinal,kind,body) VALUES
               ({h.Tenant},{order},{revision},{Guid.NewGuid()},1,'PO_RELEASED',{issue}),
               ({h.Tenant},{order},{revision},{ack},2,'SUPPLIER_RESPONSE_RECORDED',{ackBody}),
               ({h.Tenant},{order},{revision},{Guid.NewGuid()},3,'CONFIRMATION_APPLIED',{confirmation})
            """);
        if (fxOriginal != null)
        {
            var body = RfqCommercialWire.Canonical(finance!.Rate);
            var policy = new RfqRef("EVIDENCE", "隔离采购商业条款", "1");
            var exact = new RfqRef(fxOriginal.Kind, fxOriginal.Key, fxOriginal.Version);
            var ratio = new RfqRatio(1, 1, policy);
            var selection = finance.FxSelection!.Value;
            var context = finance.Context!.Value;
            var adapter = RfqCommercialWire.Canonical(new RfqAdapterTerms(policy, policy, policy, ratio, ratio, unit, unit, unit,
                null, null, null, selection, exact));
            var policyBody = RfqCommercialWire.Canonical(new { scope = "模拟采购条款" });
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.source_versions VALUES
                  ({h.Tenant},{legal},{site},{fxOriginal.Kind},{fxOriginal.Key},{fxOriginal.Version},1,{body},'FX','REAL'),
                  ({h.Tenant},{legal},{site},{termsSource.Kind},{termsSource.Key},{termsSource.Version},1,{adapter},'TERMS','REAL'),
                  ({h.Tenant},{legal},{site},{policy.Owner},{policy.Id},{policy.Version},1,{policyBody},'EVIDENCE','REAL');
                INSERT INTO cp6_rfq_v1.source_readers VALUES
                  ({h.Tenant},{legal},{site},{fxOriginal.Kind},{fxOriginal.Key},{h.User},{until}),
                  ({h.Tenant},{legal},{site},{termsSource.Kind},{termsSource.Key},{h.User},{until}),
                  ({h.Tenant},{legal},{site},{policy.Owner},{policy.Id},{h.User},{until});
                """);
            var engine = new FxPublicationOwnerV1(h.Db, null!, new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D")));
            var rfqRoute = new FxConsumerRouteV1("Main.Pur.Rfq", "pur/rfq/v1/decisions/apply", "TRANSACTION_FREEZE");
            var poRoute = new FxConsumerRouteV1(PurchaseOrderCommercialOwner.JournalOwner, "pur/po/v1/create-order", "TRANSACTION_FREEZE");
            var rfqUse = await BindFx(rfqRoute);
            var fxBody = new RfqFxBody(rfqUse.Command, selection, group, rfqUse.UseRef, exact, rfqUse.Rate, rfqUse.AmountUsage);
            var fxBytes = RfqCommercialWire.Canonical(new RfqContent<RfqFxBody>(fxBody, [fxOriginal]));
            var poUse = await BindFx(poRoute);
            var rate = decimal.Parse(poUse.Rate, System.Globalization.CultureInfo.InvariantCulture);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.records (tenant_id,id,rfq_id,kind,family,revision,token,creator,raw_body,content)
                VALUES ({h.Tenant},{rfqUse.ResultId},{rfq},'FX_REFERENCE',{rfqUse.ResultId},1,{tokens},{h.User},{fxBytes},{fxBytes});
                INSERT INTO cp6_rfq_v1.links VALUES ({h.Tenant},{rfq},{group},{rfqUse.ResultId});
                INSERT INTO cp6_po_v1.rates VALUES
                  ({h.Tenant},{order},{revision},{selection},{PurchaseOrderCommercialOwner.Canonical(exact)},
                    {rate},{poUse.Command},{poUse.ResultId},{PurchaseOrderCommercialOwner.Canonical(poUse.UseRef)});
                """);

            async Task<FxPublicationOwnerV1.PendingUse> BindFx(FxConsumerRouteV1 route)
            {
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_fin_fx_v1.consumer_registrations
                    SELECT tenant_id,ledger_id,{Guid.NewGuid()},{route.Route},{site},policy_id,purpose,revision,true
                    FROM cp6_fin_fx_v1.consumer_registrations WHERE tenant_id={h.Tenant} AND route_key={rfqRoute.Route} AND subject_key='BPA'
                    """);
                var command = Guid.NewGuid();
                var start = await engine.BeginUse(new(context, selection, command, Guid.NewGuid()), route, h.User, site,
                    currency, finance.Rate!.BusinessDate, RfqCommercialWire.Canonical(new { order, group, selection }), default);
                var pending = start.Pending!;
                Assert.NotNull(pending);
                await engine.BindUse(pending, new(pending.ResultId, poNo, "1"), default);
                return pending;
            }
        }
        if (finance?.Tax is { } tax)
            await BindGrRfqTax(h, finance, tax, rfq, group, legal, site);
        await tx.CommitAsync();
        return new(order, revision, line, schedule, portion, site, legal, supplier, digest, until, statement);
    }

    // 采购链使用隔离原件，税码发布和税额采用回执均由真实财税 Owner 签发。
    private static async Task BindGrRfqTax(Harness h, RfqFinanceSetup finance, RfqTaxMapping tax, Guid rfq, Guid group,
        string legal, string site)
    {
        const string purpose = "PURCHASE_QUOTE";
        var selection = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var version = new byte[8];
        var content = RfqCommercialWire.Canonical(new RfqContent<object>(new { fixture = "隔离采购选择" }, []));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.records(tenant_id,id,rfq_id,kind,family,revision,token,creator,raw_body,content)
            VALUES ({h.Tenant},{selection},{rfq},'SELECTION',{selection},1,{version},{h.User},{content},{content});
            INSERT INTO cp6_rfq_v1.links VALUES ({h.Tenant},{rfq},{group},{selection});
            """);
        var http = new OperationsHttp { HttpContext = h.Http };
        var authority = new OperationsOwnerV1(h.Db, http, _ => Task.FromResult(h.User));
        var scope = new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D"));
        var financial = new GlAccountWorkflowOwnerV1(h.Db, null!, scope, authority);
        var consumer = new RfqRevisionOwner(h.Db, authority, http, null!, null!, new EphemeralDataProtectionProvider(),
            TimeProvider.System, null!, financial, new FxPublicationOwnerV1(h.Db, null!, scope));
        var participant = await financial.JoinConsumerAsync(consumer, purpose, finance.Context!.Value, authority.CurrentSubjectAsync,
            (_, _) => throw new InvalidOperationException("隔离夹具只在该事务签发新的财税回执。"), default);
        var subject = new FinMasterUseSubjectV1(participant.Scope, operation.ToString("D"), selection.ToString("D"),
            participant.BusinessDate, finance.Currency, purpose,
            [new("模拟采购税行", tax.Reference.Id, tax.Reference, purpose, "INPUT", tax.Jurisdiction, tax.Category)]);
        var intent = await participant.StageIntentAsync(subject, default);
        var receipt = await participant.EnlistAsync(intent, subject, default);
        var owner = RfqRevisionOwner.JournalPrefix + participant.LedgerId.ToString("N");
        await new MainOwnerOperationJournalV1(h.Db).Store(owner, RfqRevisionOwner.Contract, operation, h.User, content,
            new { MasterUseReceipts = new[] { receipt.ReceiptRef } }, [selection], new { selection }, default);
        var sources = RfqCommercialWire.Canonical(Array.Empty<RfqSourceOriginal>());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.commands(tenant_id,command_id,actor,legal,site,journal_owner,record_id,status,response,sources)
            VALUES ({h.Tenant},{operation},{h.User},{legal},{site},{owner},{selection},200,{content},{sources})
            """);
        await participant.FinalizeAsync(intent, subject, receipt.ReceiptRef, operation, selection, default);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.tax_receipts VALUES ({h.Tenant},{selection},{receipt.ReceiptRef.Id},
                {RfqCommercialWire.Canonical(subject)},{RfqCommercialWire.Canonical(receipt.ReceiptRef)})
            """);
    }

    // 模拟供应商原始确认传输顺序，走实际 PO 读门重建接受链。
    private static async Task WriteGrSupplierEvent(Harness h, GrPoFixture order, PurchaseOrderCommercialOwner.Statement statement,
        long ordinal, bool confirmed = false)
    {
        statement = statement with { SemanticHash = PurchaseOrderCommercialOwner.ResponseHash(order.Supplier, order.Revision, order.Digest, statement) };
        string kind;
        byte[] bytes;
        if (confirmed)
        {
            kind = "CONFIRMATION_APPLIED";
            var decl = new RfqRef("PO_SUPPLIER_CURRENT", order.Schedule.ToString("D"), "3");
            var current = PurchaseOrderCommercialOwner.Canonical(new PurchaseOrderCommercialOwner.CurrentDeclaration(order.Order,
                order.Supplier, order.Revision, order.Digest, [statement], decl, statement.EffectiveAt, order.Until, [order.Schedule]));
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.evidence VALUES ({h.Tenant},{order.Legal},{order.Site},'REAL',{decl.Owner},{decl.Id},'3',3,{current})
                """);
            bytes = PurchaseOrderCommercialOwner.Canonical(new { acknowledgementId = Guid.NewGuid(), scheduleIds = new[] { order.Schedule },
                responseHeadBindings = new[] { new PurchaseOrderCommercialOwner.HeadExpected(order.Schedule.ToString("D"),
                    order.Schedule.ToString("D"), "3", statement.ResponseRef) }, assessments = Array.Empty<object>(), evidence = new[] { decl } });
        }
        else
        {
            kind = "SUPPLIER_RESPONSE_RECORDED";
            bytes = PurchaseOrderCommercialOwner.Canonical(new
            {
                input = new PurchaseOrderCommercialOwner.AckInput(order.Revision.ToString("D"), order.Digest, statement.ResponseRef,
                    [new(order.Schedule.ToString("D"), statement.Quantity, statement.UomCode, statement.Response, null, null)], null),
                statements = new[] { statement }, evidence = Array.Empty<RfqRef>()
            });
        }
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.events (tenant_id,po_id,revision_id,id,ordinal,kind,body)
            VALUES ({h.Tenant},{order.Order},{order.Revision},{Guid.NewGuid()},{ordinal},{kind},{bytes})
            """);
    }

    private static FulfilmentRefV1 GrTestRef(string owner, string id) => new(owner, id, "1", RmaFormalStoreV1.Digest(new { owner, id }));

    private sealed class GrProfessionalFixture(GoodsReceiptArrivalV1 arrival, FulfilmentRefV1 proof,
        ReturnStockDimensionsV1 dimension, ReturnStockPlaceV1 destination) : IGoodsReceiptProfessionalSourceV1
    {
        internal Func<GoodsReceiptPolicyLeafV1, GoodsReceiptPolicyLeafV1>? IqcEvidence { get; set; }
        internal bool RequiresInspection { get; set; }
        internal Dictionary<Guid, FulfilmentRefV1> MoveDecisions { get; } = [];
        internal FulfilmentRefV1? MoveSerial { get; set; }
        internal Guid? MissingQualityPart { get; set; }
        internal bool SameInventoryLot { get; init; }
        internal int? UnitsPerBox { get; init; }
        internal int PurchaseDenominator { get; init; } = 1;
        internal bool HasQuality { get; set; }
        internal bool Disclose { get; set; } = true;
        internal Guid? EvidenceTenant { get; set; }
        internal GoodsReceiptArrivalV1? AdditionalArrival { get; set; }
        internal GoodsReceiptVoidOriginalV1? Correction { get; set; }
        // 仅隔离测试登记多次签发的外部更正，按准确原件引用查回。
        internal Dictionary<FulfilmentRefV1, GoodsReceiptVoidOriginalV1> VerifiedCorrections { get; } = new();
        public Task<GoodsReceiptArrivalOriginalV1?> HoldArrivalAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference,
            CancellationToken ct) => Task.FromResult<GoodsReceiptArrivalOriginalV1?>(reference == arrival.Evidence || reference == AdditionalArrival?.Evidence
                ? new(EvidenceTenant ?? db.CurrentTenantId, ScopeEnvironment, "REAL", db.Database.CurrentTransaction!,
                    reference == arrival.Evidence ? arrival : AdditionalArrival!) : null);
        public Task<bool> CanReadArrivalAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct) =>
            Task.FromResult(Disclose && (reference == arrival.Evidence || reference == AdditionalArrival?.Evidence));
        public Task<bool> CanReadReceiptEvidenceAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct) =>
            Task.FromResult(Disclose && (reference == proof || reference == Correction?.Correction || VerifiedCorrections.ContainsKey(reference)));

        public Task<GoodsReceiptStockOriginalV1?> HoldStockAsync(CP6Context db, OperationsAccessV1 reader,
            GoodsReceiptFrozenV1 receipt, FulfilmentRefV1 reference, CancellationToken ct)
        {
            if (reference != proof) return Task.FromResult<GoodsReceiptStockOriginalV1?>(null);
            var use = new ReturnStockUseV1("RECEIVE", dimension.OriginPurposeRef, null, null);
            var place = new StockPostingPlaceAuthorityV1(destination.WarehouseId, destination.LocationId, dimension.SiteId, proof);
            var lines = receipt.Parts.Select(part =>
            {
                var lot = "SIM-GR-" + (SameInventoryLot ? receipt.Id : part.Id).ToString("N")[..16];
                var dimensions = dimension with { Lot = new("TRACKED", lot, lot, null), SerialRef = MoveSerial ?? dimension.SerialRef };
                var line = part.Id.ToString("D");
                var quality = !HasQuality ? "UNKNOWN" : RequiresInspection ? "REQUIRES_INSPECTION" : "EXPLICIT_SKIP";
                var available = !HasQuality ? "UNKNOWN" : RequiresInspection ? "PENDING" : "RELEASED";
                var decision = MoveDecisions.GetValueOrDefault(part.Id, proof);
                var conversion = UnitsPerBox is { } size
                    ? new StockPostingConversionV1(part.Unit, dimensions.BaseUomRef, size, PurchaseDenominator) : null;
                var conversionRef = conversion == null ? null : GrTestRef("SIMULATED_GR_UOM", line);
                var physical = conversion == null ? part.Quantity :
                    InboundReceiptContractV1.Fixed(InboundReceiptContractV1.Quantity(part.Quantity) * UnitsPerBox!.Value / PurchaseDenominator);
                var input = new ReturnStockReceiptLineV1(line, dimensions, destination, part.Quantity,
                    new(part.Source, proof, part.Unit, conversionRef), new(quality, decision));
                var authority = new StockPostingLineAuthorityV1(line, dimensions, part.Item, lot, null, proof,
                    dimensions.BaseUomRef, physical, use, proof, decision, available, null, null, [], [place]);
                return new GoodsReceiptStockLeafV1(part.Id, input, authority, physical, conversion);
            }).ToArray();
            return Task.FromResult<GoodsReceiptStockOriginalV1?>(new(proof, db.CurrentTenantId, ScopeEnvironment, "REAL",
                db.Database.CurrentTransaction!, receipt.Site, dimension.SiteId, use, new("SIMULATED-GR-SITE", proof, proof.Digest), [], lines));
        }

        public Task<GoodsReceiptPolicyLeafV1?> HoldQualitySourceAsync(CP6Context db, Guid actor, GoodsReceiptFrozenV1 receipt,
            GoodsReceiptLeafV1 leaf, CancellationToken ct)
        {
            if (MissingQualityPart == leaf.Id) return Task.FromResult<GoodsReceiptPolicyLeafV1?>(null);
            var transaction = db.Database.CurrentTransaction!;
            var domain = new EngineeringSourceRefV1(leaf.Domain.Owner, leaf.Id, leaf.Domain.Version, leaf.Domain.Digest);
            var control = new EngineeringSourceRefV1("SIMULATED_COMMERCIAL_POLICY", receipt.Id, "1", receipt.IntentHash);
            var unit = new UomProfileRefV1("SIMULATED_UOM_OWNER", leaf.Id, leaf.Unit.Version, receipt.IntentHash);
            var scope = new QualityPolicyScopeV1(new("SIMULATED_PRODUCT_OWNER", leaf.Id, "1", receipt.IntentHash), control,
                "IQC", "PURCHASE_RECEIPT", "PURCHASE", unit, "0", null, arrival.OccurredAt.AddDays(-1),
                arrival.OccurredAt.AddDays(1), control, null, null, receipt.Id, null);
            var binding = new QualityTechnicalBindingV1(scope, control, control, null, control, null, null);
            var interval = new QualityRangeV1("0.00000000", leaf.Quantity);
            var population = new QualityPopulationV1(binding, receipt.OccurredAt, leaf.Quantity, domain, [interval],
                "CONTINUOUS", control, [], null, false);
            var cut = new QualityPolicySourceCutV1(db.CurrentTenantId, ScopeEnvironment, "REAL", domain, control, population);
            var mapping = new QualityEffectMappingV1(leaf.Source, leaf.Id.ToString("D"), "IQC", domain, unit, unit,
                leaf.Quantity, [new(interval, interval)], control, control, control, 1, [control], null, control, null);
            var original = new PurchaseInspectionPolicyRequestV1(receipt.Id.ToString("D"), leaf.Id.ToString("D"),
                receipt.PoId.ToString("D"), receipt.PoRevisionId.ToString("D"), leaf.Item, null, receipt.Site,
                receipt.Supplier, leaf.Quantity, leaf.Unit, leaf.Source, leaf.Id.ToString("D"), receipt.OccurredAt, null);
            var basis = new GoodsReceiptPolicyLeafV1(leaf.Id, cut, mapping,
                new(db.CurrentTenantId, ScopeEnvironment, "REAL", original, domain, control, control, unit, false,
                    scope.From, scope.Until, transaction));
            return Task.FromResult<GoodsReceiptPolicyLeafV1?>(IqcEvidence?.Invoke(basis) ?? basis);
        }
        public Task<GoodsReceiptVoidOriginalV1?> HoldVoidAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference,
            CancellationToken ct) => Task.FromResult((reference == Correction?.Correction ? Correction :
                VerifiedCorrections.GetValueOrDefault(reference)) is { } original
                ? original with { Transaction = db.Database.CurrentTransaction! } : null);
    }

    private sealed class GrAbortProbe : DbCommandInterceptor
    {
        internal Queue<string> States { get; } = new();
        internal int Aborts { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_pur_gr_v1.receipts", StringComparison.Ordinal) && States.TryDequeue(out var state))
            {
                Aborts++;
                throw new PostgresException("隔离事务故障注入", "ERROR", "ERROR", state);
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
