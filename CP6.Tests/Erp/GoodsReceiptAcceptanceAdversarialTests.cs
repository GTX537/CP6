using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task Wp0707_split_40_60_missing_second_leaf_never_partially_advances()
        {
            var batch = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [], "40");
            await using var first = batch.Single(f => f.Task.BaseSlots.Length == 40);
            var second = batch.Single(f => f.Task.BaseSlots.Length == 60);
            await GrantAcceptance(first);
            var found = await first.Author.DiscoverAsync(new("SIM-GR-SITE", null, null), default);
            Assert.Equal(2, RequireCandidates(first.Purchase.Receipt, found, true).Length);
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => RequireCandidates(first.Purchase.Receipt, found, false));
            var extra = found.Items[0] with { Part = found.Items[0].Part with { Id = Guid.NewGuid() } };
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => RequireCandidates(first.Purchase.Receipt,
                found with { Items = [.. found.Items, extra] }, true));
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => RequireCandidates(
                first.Purchase.Receipt with { Parts = [first.Purchase.Receipt.Parts[0]] }, found, false));
            var id = first.Task.Receipt;
            var gr = Acceptance(first);
            await Decide(first, await Approve(first, await Freeze(first)));
            var firstInput = await GrNotice(first);
            await gr.IngestAsync(firstInput, default);
            var pending = await gr.ReadAsync(id, default);
            Assert.Equal("PENDING", pending.Commercial);
            Assert.Null(pending.PoAccepted);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gr.ApplyAsync(id, Guid.NewGuid(),
                pending.Tag, new(pending.Heads), default));
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            await Decide(second, await Approve(second, await Freeze(second, split:
                [new("0","59","ACCEPTED"),new("59","60","REJECTED")])));
            var next = await GrNotice(second);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gr.IngestAsync(next with { TaskId = first.Task.Id }, default))).Status);
            await gr.IngestAsync(next, default);
            var ready = await gr.ReadAsync(id, default);
            Assert.Equal("READY", ready.Commercial);
            var original = first.Purchase.Professional.IqcEvidence!;
            first.Purchase.Professional.IqcEvidence = basis => basis.Part != second.Task.Part ? original(basis) :
                original(basis) with { Part = Guid.NewGuid(), Mapping = original(basis).Mapping with { PartKey = first.Task.Part.ToString("D") } };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gr.ApplyAsync(id, Guid.NewGuid(),
                ready.Tag, new(ready.Heads), default));
            first.Purchase.Professional.IqcEvidence = original;
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            var applied = await RaceAcceptance(first, ready);
            Assert.Equal("98.000000", applied.PoAccepted);
            Assert.Equal("39.00000000", applied.Lines.Single(l => l.PartId == first.Task.Part).Accepted);
            Assert.Equal("59.00000000", applied.Lines.Single(l => l.PartId == second.Task.Part).Accepted);
            var fact = (await gr.SupplyAsync(id, default)).Fact!;
            Assert.Equal(2, fact.Lines.Select(l => l.RootId).Distinct().Count());
            Assert.Equal(2, fact.Lines.Select(l => l.Source!.Proof.DecisionRef).Distinct().Count());
            Assert.All(fact.Lines, line => Assert.Equal(line.PartId, line.Source!.PartId));
            Assert.Equal(1, fact.Revision);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_gap_repair_withdrawal_wrong_body_and_revocation()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Receipt;
            var owner = Acceptance(f);
            var old = await GrNotice(f);
            await Decide(f, await Approve(f, await Freeze(f, "DELTA",
                [new("0", "25", "HOLD")], [new("0", "25")])));
            var next = await GrNotice(f);
            Assert.Equal("GAP", (await owner.IngestAsync(next, default)).State);
            Assert.Null((await owner.SupplyAsync(id, default)).Fact);
            var result = await owner.ResumeAsync(id, default);
            Assert.Equal("65.00000000", result.Accepted);
            Assert.Equal("25.00000000", Assert.Single(result.Lines).Hold);
            Assert.Equal("SUPERSEDED", (await owner.IngressAsync(old.MessageId, default)).State);
            Assert.Equal("APPLIED", (await owner.IngressAsync(next.MessageId, default)).State);
            var foreign = next with { Envelope = old.Envelope, MessageId = Guid.NewGuid() };
            Assert.Equal("CONFLICT", (await owner.IngestAsync(foreign, default)).State);
            Assert.Equal("UNKNOWN", (await owner.SupplyAsync(id, default)).State);
            Assert.Equal("CONFLICT", (await owner.ReadAsync(id, default)).Commercial);
            await Decide(f, await Approve(f, await Freeze(f, "WITHDRAW", [new("0", "100", "PENDING")])));
            var withdrawn = await GrNotice(f);
            await owner.IngestAsync(withdrawn, default);
            var stopped = await owner.ReadAsync(id, default);
            Assert.Equal("WITHDRAWN", stopped.Professional);
            Assert.Null(stopped.Accepted);
            Assert.Null((await owner.SupplyAsync(id, default)).Fact);
            Assert.Equal(result.ApplicationId, (await owner.FactAsync(id, 1, default)).Id);
            f.Evidence.HideDisposition = true;
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.IngressAsync(next.MessageId, default))).Status);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.IngestAsync(old, default))).Status);
            f.Evidence.HideDisposition = false;
            var receipt = await f.Purchase.Gr.ReadReceiptAsync(id, default);
            var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
            f.Purchase.Professional.Correction = new(f.Purchase.H.Tenant, ScopeEnvironment, "REAL", null!, id, 1,
                f.Task.StockOperation, correction, [new(f.Task.Part, [], [new("0","100")])]);
            await f.Purchase.Gr.ApplyVoidAsync(Guid.NewGuid(), id, receipt.ScopeTag, new(correction), default);
            Assert.Equal("EMPTY_SCOPE", (await owner.ReadAsync(id, default)).Commercial);
            var empty = await owner.ResumeAsync(id, default);
            Assert.Equal(("APPLIED", "EMPTY_SCOPE", "0.000000"), (empty.Commercial, empty.Professional, empty.PoAccepted));
            var cleared = Assert.Single((await owner.FactAsync(id, 2, default)).Lines);
            Assert.Empty(cleared.Segments);
            Assert.Null(cleared.Source);
            Assert.Empty((await owner.ManifestAsync(id, "ACCEPTANCE", 2, default)).Slices);
            Assert.Empty((await owner.ManifestAsync(id, "RECEIPT", 2, default)).Slices);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_other_tenant_and_empty_task_scope_are_indistinguishable_from_missing()
        {
            var database = await server.CreateIsolatedDatabaseAsync();
            await using var f = await SubmitMeasuredLeaf(database, "40", true,
                (host, authority) => new StockIqcResultSourceV1(host.Db, authority, ScopeFence(host)), null);
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f)));
            var gr = Acceptance(f);
            var notice = await GrNotice(f);
            await gr.IngestEnvelopeAsync(notice.Envelope, default);
            var id = f.Task.Receipt;
            var before = await gr.ReadAsync(id, default);
            Assert.Equal("READY", before.Commercial);
            var request = Guid.NewGuid();
            var missing = await Denied(gr, Guid.NewGuid(), (controller, owner, target) =>
                controller.ReadAcceptance(target, owner, default));
            // 原生标识由环境、到货事件和区间推导，租户是单独的分区键。同时覆盖同号与异号。
            foreach (var extent in new[] { "40", "60" })
            {
                await using var other = await CreateReceiptLeaf(database, extent, null, null, null);
                Assert.NotEqual(f.Purchase.H.Tenant, other.H.Tenant);
                await EngineeringAction(other.H, "wms-qc-inspection", "query");
                foreach (var action in new[] { "inspection.read", "acceptance.apply", "ingest.quality" })
                    await EngineeringAction(other.H, "pur-gr", action);
                var authority = IqcAuthority(other.H);
                var fence = ScopeFence(other.H);
                var foreignIqc = new IqcInspectionOwnerV1(other.H.Db, authority, fence, other.Gr,
                    other.Inbound, null!, null);
                var foreign = new GoodsReceiptAcceptanceV1(other.H.Db, authority, fence, other.Gr, foreignIqc);
                var own = await foreign.ReadAsync(other.Receipt.Id, default);
                Assert.Equal(other.Receipt.Id, own.ReceiptId);
                Assert.Equal(extent == "40", id == own.ReceiptId);
                Assert.Equal(other.Receipt.ScopeTag, own.ScopeTag);
                Assert.NotEqual(before.ScopeTag, own.ScopeTag);
                Assert.Equal("PENDING", own.Commercial);
                Assert.Null(Assert.Single(own.Lines).TaskId);
                Assert.Null((await foreign.SupplyAsync(own.ReceiptId, default)).Fact);
                if (extent == "60") await Check(foreign);
                else Assert.Equal(missing, await Denied(foreign, id, (c, o, target) =>
                    c.ApplyAcceptance(target, o, new(before.Heads), default)));
                Assert.Equal(missing, await Denied(foreign, id, (c, o, _) => c.ReceiveQuality(o, notice.Envelope, default)));
            }
            var db = f.Purchase.H.Db;
            var scopes = db.Sys_RoleDataScopes.Where(x => x.RoleId == 72 && x.ResourceKey == "wms-qc-inspection");
            Assert.Equal(1, await scopes.ExecuteUpdateAsync(set => set.SetProperty(x => x.ScopeType, 4)));
            await Check(gr);
            Assert.Equal(1, await scopes.ExecuteUpdateAsync(set => set.SetProperty(x => x.ScopeType, 5)));
            Assert.Equal("READY", (await gr.ReadAsync(id, default)).Commercial);
            Assert.Equal(0, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_pur_gr_v1.acceptance_applications WHERE receipt_id={id}
                """).SingleAsync());

            async Task Check(GoodsReceiptAcceptanceV1 owner)
            {
                Assert.Equal(missing, await Denied(owner, id, (c, o, target) => c.ReadAcceptance(target, o, default)));
                Assert.Equal(missing, await Denied(owner, id, (c, o, target) => c.AcceptanceCommand(target, request, o, default)));
                Assert.Equal(missing, await Denied(owner, id, (c, o, target) => c.ApplyAcceptance(target, o, new(before.Heads), default)));
                Assert.Equal(missing, await Denied(owner, id, (c, o, target) => c.ReceiptManifest(target, "RECEIPT", 1, o, default)));
                Assert.Equal(missing, await Denied(owner, id, (c, o, target) => c.SupplyAcceptance(target, o, default)));
            }

            async Task<byte[]> Denied(GoodsReceiptAcceptanceV1 owner, Guid target,
                Func<CP6.WebApi.Controllers.Pur.GoodsReceiptController, GoodsReceiptAcceptanceV1, Guid,
                    Task<Microsoft.AspNetCore.Mvc.IActionResult>> call)
            {
                var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
                context.Request.Headers.IfMatch = before.Tag;
                context.Request.Headers["Idempotency-Key"] = request.ToString("D");
                var controller = new CP6.WebApi.Controllers.Pur.GoodsReceiptController(null!)
                    { ControllerContext = new() { HttpContext = context } };
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.ObjectResult>(await call(controller, owner, target));
                Assert.Equal(404, result.StatusCode);
                Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
                return JsonSerializer.SerializeToUtf8Bytes(result.Value);
            }
        }

        [Fact]
        public void Wp0707_eight_place_ranges_preserve_holes_and_refuse_lossy_six_place_projection()
        {
            var part = Guid.NewGuid();
            var scope = new GoodsReceiptLineScopeV1(part, [new("0","20"), new("40","100")], [new("20","40")]);
            IqcSegmentV1[] correct = [new("0","20","ACCEPTED"),new("40","90","ACCEPTED"),new("90","100","REJECTED")];
            GoodsReceiptReductionV1.ValidatePartition(scope, correct, "100", true);
            foreach (var invalid in new IqcSegmentV1[][] {
                [new("0","90","ACCEPTED"),correct[2]], [new("0","10","ACCEPTED")],
                [correct[0],correct[1],new("80","100","REJECTED")], [correct[0],correct[1]],
                [new("0","20","VOID"),correct[1],correct[2]] })
                Assert.Throws<OrderPriceCorrectionException>(() =>
                    GoodsReceiptReductionV1.ValidatePartition(scope, invalid, "100", true));
            IqcSegmentV1[] fraction = [new("0","0.00000001","ACCEPTED"),new("0.00000001","20","PENDING"),
                correct[1], correct[2]];
            GoodsReceiptReductionV1.ValidatePartition(scope, fraction, "100", false);
            Assert.Throws<OrderPriceCorrectionException>(() =>
                GoodsReceiptReductionV1.ValidatePartition(scope, fraction, "100", true));
            var line = new GrAcceptancePartV1(part, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new("0","100"),
                new("KG","1"), new("KG","1"), "100", "100", Guid.NewGuid(), scope, null, fraction,
                "50.00000001","10","0","19.99999999");
            var input = new GrAcceptanceFactV1(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),
                1,null,"2","隔离原件","隔离分区",[line]);
            var projection = PurchaseOrderAcceptanceV1.Project(input);
            Assert.Equal("PRECISION_BLOCKED", projection.State);
            Assert.Empty(projection.Lines);
            Assert.Equal("50.00000001", input.Lines[0].Accepted);
            var exact = PurchaseOrderAcceptanceV1.Project(input with { Lines = [line with
                { Segments = correct, Accepted = "70", Pending = "0" }] });
            Assert.Equal("70.000000", Assert.Single(exact.Lines).AcceptedQty);
        }

        [Fact]
        public void Wp0707_R1Z_inspected_units_reach_stock_and_order_units_exactly_or_stop()
        {
            // 四箱合十公斤。每箱二点五公斤可以精确表示，回到订单仍是整箱。
            IqcSegmentV1[] boxes = [new("0","1","ACCEPTED"),new("2","3","ACCEPTED"),new("3","4","REJECTED")];
            var stock = GoodsReceiptReductionV1.InStockUnit(boxes, "4", "10");
            Assert.Equal([new IqcSegmentV1("0.00000000","2.50000000","ACCEPTED"),
                new("5.00000000","7.50000000","ACCEPTED"),new("7.50000000","10.00000000","REJECTED")], stock);
            var scope = new GoodsReceiptLineScopeV1(Guid.NewGuid(), [new("0","2.5"),new("5","10")], [new("2.5","5")]);
            GoodsReceiptReductionV1.ValidatePartition(scope, stock, "10", false);
            var line = new GrAcceptancePartV1(scope.PartId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new("0","4"),
                new("KG","1"), new("BOX","1"), "10", "4", Guid.NewGuid(), scope, null, stock, "5","2.5","0","0");
            var order = Assert.Single(PurchaseOrderAcceptanceV1.Project(new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),
                Guid.NewGuid(),Guid.NewGuid(),1,null,"2","隔离原件","隔离分区",[line])).Lines);
            Assert.Equal(("BOX", "2.000000"), (order.Unit, order.AcceptedQty));
            Assert.Equal([new FulfilmentRangeV1("0.000000","1.000000"),new("2.000000","3.000000")], order.AcceptedRanges);

            // 三箱合一公斤，整叶可以换算，单箱的边界除不尽。拦住整份，不取近似值。
            Assert.Equal("UNIT_NOT_EXACT", Assert.Throws<OrderPriceCorrectionException>(() =>
                GoodsReceiptReductionV1.InStockUnit([new("0","1","ACCEPTED"),new("1","3","REJECTED")], "3", "1")).Message);
            Assert.Equal("1.00000000", Assert.Single(GoodsReceiptReductionV1.InStockUnit([new("0","3","ACCEPTED")], "3", "1")).To);
            Assert.Equal("GR_QUALITY_SCOPE_MISMATCH", Assert.Throws<OrderPriceCorrectionException>(() =>
                GoodsReceiptReductionV1.InStockUnit([new("0","5","ACCEPTED")], "4", "10")).Message);
        }

        [Fact]
        public void Wp0707_references_are_required_and_only_the_transport_alias_can_change()
        {
            var original = Guid.NewGuid();
            var id = Guid.NewGuid();
            var reference = new FulfilmentRefV1("QA-IQC", id.ToString("D"), "2", new string('a',64));
            var body = JsonSerializer.SerializeToUtf8Bytes(new { decision = new { messageId = original, decisionRef = reference } },
                InboundReceiptContractV1.WireOptions);
            var alias = Guid.NewGuid();
            GrQualityInputV1 Input(object? value) => new(Guid.NewGuid(), original, alias, JsonSerializer.SerializeToElement(
                new { decision = new { messageId = alias, decisionRef = value } }, InboundReceiptContractV1.WireOptions));
            Assert.True(GoodsReceiptAcceptanceV1.MatchesEnvelope(Input(reference), body));
            foreach (var wrong in new object?[] { null, new { reference.Id, reference.Version, reference.Digest },
                reference with { Owner = "PUR_GR" }, reference with { Id = "" },
                reference with { Version = "1" }, new { reference.Owner, reference.Id, reference.Version, Digest = (string?)null } })
                Assert.False(GoodsReceiptAcceptanceV1.MatchesEnvelope(Input(wrong), body));
        }
    }
}
