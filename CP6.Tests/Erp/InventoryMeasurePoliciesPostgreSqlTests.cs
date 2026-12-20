using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin.InventoryValuation;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static InventoryAdvanceV1 Advance(string uom, string max = "60") =>
            new(Approved("ADVANCE"), new("SIM-COST", "1", "APPROVED", "5", uom, "CNY"), max, "300.00",
                DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2), "Main Finance");

        [CurrentPermissionPostgresFact]
        public async Task WP1136_Standard_and_three_charges_keep_separate_variance()
        {
            await using var s = await InventoryReceipts(true);
            var i = await MeasuredReceipts(s, "STANDARD");
            var standard = new MeasureStandardV1(new("SIM-STD", "3", "APPROVED", "4.25", i.Uom, "CNY"),
                Approved("STD"), Approved("VARIANCE"), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1));
            var fx = new MeasureFxV1("SIM-USD-CNY", "1", "USD", "CNY", "7", "1", DateTimeOffset.UnixEpoch,
                DateTimeOffset.UtcNow.AddDays(1), "QUALIFIED");
            i = i with { Standard = standard, Charges = [
                new("FREIGHT", new("10.00", "USD", 2), "QUANTITY", [], fx, Ref("TREASURY-FX", fx.Id, fx.Version, fx)),
                new("TAX", new("3.38", "CNY", 2), "VALUE", [], null, null),
                new("OTHER", new("0.79", "CNY", 2), "QUANTITY", [], null, null)] };
            var prepared = await MeasurePrepare(s, i);
            var result = await s.Owner.MeasureAsync(prepared.GetProperty("request"), default);
            var plan = result.GetProperty("result").GetProperty("plan");
            Assert.Equal("335.75", plan.GetProperty("total").GetString());
            Assert.Equal("2.25", plan.GetProperty("variance").GetString());
            Assert.Equal("74.17", plan.GetProperty("extra").GetString());
            Assert.Equal("412.17", plan.GetProperty("grandTotal").GetString());
            foreach (var row in plan.GetProperty("uses").EnumerateArray())
            {
                var first = row.GetProperty("partId").GetGuid() == s.Part(0);
                var lines = plan.GetProperty("lines").EnumerateArray()
                    .Where(x => x.GetProperty("layerId").GetGuid() == row.GetProperty("layerId").GetGuid())
                    .ToDictionary(x => x.GetProperty("kind").GetString()!, x => x.GetProperty("amount").GetProperty("final").GetString());
                Assert.Equal(first ? "80.75" : "255.00", lines["INVENTORY"]);
                Assert.Equal(first ? "-42.75" : "45.00", lines["VARIANCE"]);
                Assert.Equal(first ? "16.84" : "53.16", lines["FREIGHT"]);
                Assert.Equal(first ? "0.38" : "3.00", lines["TAX"]);
                Assert.Equal(first ? "0.19" : "0.60", lines["OTHER"]);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1136_Specific_range_and_committed_successor_reject_overlap()
        {
            await using var s = await InventoryReceipts(true);
            var i = await MeasuredReceipts(s);
            var preview = await MeasurePrepare(s, i);
            var allocations = preview.GetProperty("plan").GetProperty("uses").EnumerateArray().Select(use =>
            {
                var quantity = use.GetProperty("partId").GetGuid() == s.Part(0) ? "2" : "3";
                var layer = use.GetProperty("layerRef").Deserialize<FulfilmentRefV1>(WireOptions)!;
                return new LayerAllocationV1(layer with { Id = layer.Id.ToUpperInvariant() },
                    use.GetProperty("sourcePortionRef").Deserialize<FulfilmentRefV1>(WireOptions)!, 1, quantity, i.Uom,
                    i.Currency, [new("0", quantity)]);
            }).ToArray();
            MeasureInputV1 Specific(LayerAllocationV1[] parts) => i with { WorkId = Guid.NewGuid(), Quantity = "5",
                Method = "SPECIFIC_IDENTIFICATION", Specific = new(parts, Hash(parts)) };
            var shortWork = i with { WorkId = Guid.NewGuid(), Quantity = "80", NegativeRule = "PENDING_MISSING_LAYERS" };
            var pending = await MeasurePrepare(s, shortWork);
            Assert.Equal("PENDING", pending.GetProperty("plan").GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, pending.GetProperty("request").ValueKind);
            var registration = pending.GetProperty("registration");
            var wait = await s.Owner.MeasureAsync(registration, default);
            Assert.Equal("PENDING", wait.GetProperty("kind").GetString());
            Assert.Empty(wait.GetProperty("prepared").GetProperty("plan").GetProperty("uses").EnumerateArray());
            await SupplyMeasure(s, shortWork with { Revision = 2, Quantity = "79" });
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                s.Owner.PrepareMeasurementAsync(i.Ledger, shortWork.WorkId, default));
            var original = await s.Owner.OriginalMeasurementAsync(Query(registration), default);
            Assert.Equal("CORRECTION_PENDING", original.GetProperty("current").GetProperty("status").GetString());
            Assert.True(JsonElement.DeepEquals(wait.GetProperty("checkpoint"), original.GetProperty("checkpoint")));
            var stale = await MeasurePrepare(s, Specific(allocations));
            await SupplyMeasure(s, i with { Revision = 2, WorkId = stale.GetProperty("workId").GetGuid(), Qualification = "REVOKED" });
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Owner.MeasureAsync(stale.GetProperty("request"), default));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => MeasurePrepare(s, Specific([allocations[0]])));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => MeasurePrepare(s, Specific([allocations[0], allocations[0]])));
            var foreign = Array.FindIndex(allocations, a => a.Quantity == "2");
            var fx = new MeasureFxV1("SIM-CURRENT-USD", "1", "USD", "CNY", "2", "1",
                DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow.AddDays(1), "QUALIFIED");
            var head = Ref("TREASURY-FX", fx.Id, fx.Version, fx);
            var conversion = new SpecificFxV1(i.Scope, allocations[foreign].LayerRef, new("1", "USD", 2), fx, head, head);
            allocations[foreign] = allocations[foreign] with { Fx = conversion with { Current = head with { Version = "2" } } };
            Assert.Equal("INV_GATE_FX_INVALID", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                MeasurePrepare(s, Specific(allocations)))).Message);
            allocations[foreign] = allocations[foreign] with { Fx = conversion };
            var good = await MeasurePrepare(s, Specific(allocations));
            var result = await s.Owner.MeasureAsync(good.GetProperty("request"), default);
            var plan = result.GetProperty("result").GetProperty("plan");
            Assert.Equal("19.00", plan.GetProperty("total").GetString());
            foreach (var row in plan.GetProperty("uses").EnumerateArray())
            {
                var first = row.GetProperty("partId").GetGuid() == s.Part(0);
                Assert.Equal(first ? "2" : "3", row.GetProperty("takeQty").GetString());
                Assert.Equal(first ? "17" : "57", row.GetProperty("afterQty").GetString());
                Assert.Equal(first ? "4.00" : "15.00", row.GetProperty("cost").GetProperty("final").GetString());
            }
            var next = allocations.Select(x => x with { ExpectedLayerVersion = 2 }).ToArray();
            Assert.Equal("INV_GATE_ALLOCATION_OVERLAP", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                MeasurePrepare(s, Specific(next)))).Message);
            Assert.Equal(1, await s.H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_fin_inv_v1.measure_results WHERE tenant_id={i.Tenant}
                """).SingleAsync());
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1136_Missing_price_zero_provisional_and_negative_layers_are_exclusive()
        {
            await using var s = await InventoryReceipts(true);
            await EngineeringAction(s.H, "fin-cost", "inventory-measure");
            var part = s.Purchase.Receipt.Parts[0];
            var advance = Advance(part.Unit.Id);
            var zero = new InventoryZeroV1("FREE_OF_CHARGE", part.PoLineId, Approved("ZERO"), null);
            await Supply(s, 0, 1, null, missing: new("BLOCK", null, null));
            Assert.Equal("MISSING_VALUE_BLOCKED", (await s.Prepare(0)).Reason);
            await Supply(s, 0, 2, null, missing: new("LEGAL_ZERO_WITH_EVIDENCE", advance, zero));
            Assert.Equal("POLICY_UNPROVEN", (await s.Prepare(0)).Reason);
            await Supply(s, 0, 3, "0", missing: new("LEGAL_ZERO_WITH_EVIDENCE", null, zero));
            await Send(s, await s.Prepare(0));
            var priced = await s.Prepare(0);
            var receipt = await Send(s, priced);
            Assert.Equal("0.00", receipt.GetProperty("result").GetProperty("lines")[0].GetProperty("roundedAmount").GetProperty("amount").GetString());
            await Supply(s, 1, 1, null, missing: new("APPROVED_PROVISIONAL_VALUE", advance with { MaxQuantity = "59" }, null));
            Assert.Equal("POLICY_UNPROVEN", (await s.Prepare(1)).Reason);
            await Supply(s, 1, 2, null, missing: new("APPROVED_PROVISIONAL_VALUE", advance, null));
            await Send(s, await s.Prepare(1));
            await Send(s, await s.Prepare(1));
            Assert.Equal("PROVISIONAL", (await s.Prepare(1)).State);
            var scope = Request(priced).GetProperty("binding").GetProperty("scope").Deserialize<InventoryScopeV1>(WireOptions)!;
            var key = receipt.GetProperty("result").GetProperty("poolRevisionRef").GetProperty("id").GetString()!;
            var at = DateTimeOffset.UnixEpoch;
            var i = new MeasureInputV1(s.H.Tenant, ScopeEnvironment, s.Ledger, Guid.NewGuid(), 1, scope, key, priced.Item, priced.Uom,
                "CNY", "80", at.AddHours(1), at.AddHours(2), at, DateTimeOffset.UtcNow.AddDays(1), "QUALIFIED",
                Approved("NEGATIVE"), "FIFO", "BLOCK", "HALF_EVEN", 2, null, null, null, []);
            var blocked = await MeasurePrepare(s, i);
            Assert.Equal("BLOCKED", blocked.GetProperty("plan").GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, blocked.GetProperty("request").ValueKind);
            var next = await MeasurePrepare(s, i with { Revision = 2, NegativeRule = "APPROVED_PROVISIONAL_LAYER",
                Advance = advance with { Approval = Approved("EXTRA") } });
            var done = await s.Owner.MeasureAsync(next.GetProperty("request"), default);
            var plan = done.GetProperty("result").GetProperty("plan");
            Assert.Equal("PROVISIONAL", plan.GetProperty("state").GetString());
            Assert.Equal("305.00", plan.GetProperty("total").GetString());
            Assert.Equal(3, plan.GetProperty("uses").GetArrayLength());
            Assert.Equal("1", plan.GetProperty("uses")[2].GetProperty("takeQty").GetString());
        }
    }
}
