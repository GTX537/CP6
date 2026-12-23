using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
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
        private static GoodsReceiptAcceptanceV1 Acceptance(DecisionFixture f) =>
            new(f.Purchase.H.Db, f.Authority, ScopeFence(f.Purchase.H), f.Purchase.Gr, f.Author);

        private async Task<DecisionFixture> InspectedPurchase()
        {
            var f = await SubmitMeasuredLeaf(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (host, authority) => new StockIqcResultSourceV1(host.Db, authority, ScopeFence(host)), 90);
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0", "90", "ACCEPTED"), new("90", "100", "REJECTED")])));
            return f;
        }

        private static async Task GrantAcceptance(DecisionFixture f)
        {
            foreach (var action in new[] { "receipt.ingest", "source.resume" })
                await EngineeringAction(f.Purchase.H, "wms-stock", action);
            foreach (var action in new[] { "inspection.read", "acceptance.apply", "ingest.quality", "ingest.physical" })
                await EngineeringAction(f.Purchase.H, "pur-gr", action);
        }

        private static async Task<GrQualityInputV1> GrNotice(DecisionFixture f)
        {
            var decision = (await f.Author.DispositionAsync(f.Task.Id, default)).LastDecision!;
            var delivery = await f.Author.DeliveryAsync(f.Task.Id, decision.GrKey, default);
            return new(f.Task.Id, delivery.Key, delivery.Key, JsonSerializer.Deserialize<JsonElement>(delivery.Body));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_commercial_first_replay_correction_and_nonprefix_void()
        {
            await using var f = await InspectedPurchase();
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            var input = await GrNotice(f);
            var ack = await gr.IngestAsync(input, default);
            Assert.Equal("RECEIVED", ack.State);
            Assert.Equal(ack, await gr.IngestAsync(input, default));
            var alias = input with { MessageId = Guid.NewGuid() };
            Assert.Equal("ALIAS", (await gr.IngestAsync(alias, default)).State);
            var initial = await gr.ReadAsync(id, default);
            Assert.Equal("READY", initial.Commercial);
            Assert.Null(initial.Accepted);
            var key = Guid.NewGuid();
            var intent = new GrApplyV1(initial.Heads);
            var badTag = initial.Tag.Replace(id.ToString("D"), Guid.NewGuid().ToString("D"));
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gr.ApplyAsync(id, key, badTag, intent, default))).Status);
            f.Evidence.ChangedDecisionAuthority = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gr.ApplyAsync(id, key, initial.Tag, intent, default));
            f.Evidence.ChangedDecisionAuthority = false;
            f.Commit.Aborts.Enqueue("40001");
            f.Commit.Aborts.Enqueue("40P01");
            f.Commit.Armed = true;
            var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gr.ApplyAsync(id, key, initial.Tag, intent, default));
            Assert.Equal("GR_OUTCOME_UNKNOWN", lost.Message);
            Assert.Equal(2, f.Commit.Aborted);
            var committed = await gr.QueryAsync(id, key, default);
            Assert.Equal(committed, await gr.ApplyAsync(id, key, initial.Tag, intent, default));
            Assert.Equal(committed.ApplicationId,
                (await gr.ApplyAsync(id, Guid.NewGuid(), initial.Tag, intent, default)).ApplicationId);
            var first = await gr.ReadAsync(id, default);
            Assert.Equal(("DECIDED", "APPLIED", "PENDING", "90.00000000", "90.000000", (string?)null),
                (first.Professional, first.Commercial, first.Stock, first.Accepted, first.PoAccepted, first.Available));
            Assert.Equal(0, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
            var stock = Consumer(f);
            var stockKey = (await f.Author.DispositionAsync(f.Task.Id, default)).Stock.Key!.Value;
            await stock.IngestAsync(f.Task.Id, stockKey, default);
            var stockResult = await stock.ResumeAsync(f.Task.Id, stockKey, default);
            Assert.Equal("APPLIED", stockResult.State);
            Assert.Equal("APPLIED", (await gr.ReadAsync(id, default)).Stock);
            await gr.ObserveStockAsync(new(f.Task.Id, stockKey), default);
            var page = await gr.SupplyAsync(id, default);
            Assert.Equal(first.ApplicationId, page.Fact!.Id);
            Assert.Equal("90.00000000", Assert.Single(page.Fact.Lines).Accepted);
            var firstManifest = await gr.ManifestAsync(id, "ACCEPTANCE", 1, default);
            Assert.Equal(first.ApplicationId, Guid.Parse(firstManifest.Fact.Id));
            Assert.Equal(90m, Measure(firstManifest));
            Assert.Equal(100m, Measure(await gr.ManifestAsync(id, "RECEIPT", 1, default)));
            Assert.Equal(f.Task.StockRoot, Assert.Single(firstManifest.Slices).RootId);
            Assert.Null(page.Available);
            await CorrectMeasurements(f);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            var replacement = await GrNotice(f);
            await gr.IngestAsync(replacement, default);
            var second = await gr.ResumeAsync(id, default);
            Assert.NotEqual(first.ApplicationId, second.ApplicationId);
            Assert.Equal("85.00000000", second.Accepted);
            Assert.Equal("85.000000", second.PoAccepted);
            Assert.Equal(second.ApplicationId, (await gr.ResumeAsync(id, default)).ApplicationId);
            var current = (await gr.SupplyAsync(id, default)).Fact!;
            Assert.Equal(first.ApplicationId, current.PreviousId);
            Assert.Equal("15.00000000", Assert.Single(current.Lines).Rejected);
            Assert.Equal(85m, Measure(await gr.ManifestAsync(id, "ACCEPTANCE", 2, default)));
            Assert.Equal("90.00000000", Assert.Single((await gr.FactAsync(id, 1, default)).Lines).Accepted);
            Assert.Equal(ack, await gr.IngestAsync(input, default));
            var before = await f.Purchase.Gr.ReadReceiptAsync(id, default);
            var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
            f.Purchase.Professional.Correction = new(f.Purchase.H.Tenant, ScopeEnvironment, "REAL", null!, id, 1,
                f.Task.StockOperation, correction, [new(f.Task.Part, [new("0","20"),new("40","100")], [new("20","40")])]);
            await f.Purchase.Gr.ApplyVoidAsync(Guid.NewGuid(), id, before.ScopeTag, new(correction), default);
            var waiting = await gr.ReadAsync(id, default);
            Assert.Equal(("REASSESS", "2", "1"), (waiting.Commercial, waiting.RequiredScope, waiting.ProjectedScope));
            Assert.Null(waiting.Accepted);
            Assert.Null(waiting.PoAccepted);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            Assert.Equal(committed, await gr.QueryAsync(id, key, default));
            Assert.Equal(80m, InboundReceiptContractV1.Quantity(Assert.Single(waiting.Lines).Effective));
            var changed = await gr.ManifestAsync(id, "RECEIPT", 2, default);
            Assert.Equal(80m, Measure(changed));
            Assert.Equal(2, changed.Slices.Length);
            Assert.Equal("40.00000000", changed.Slices[1].Range.From);
            Assert.Equal("100.00000000", changed.Slices[1].Range.To);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gr.ManifestAsync(id, "ACCEPTANCE", 3, default))).Status);
            Assert.Equal(2, await f.Purchase.H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_po_v1.acceptance_snapshots WHERE receipt_id={id}
                """).SingleAsync());

            static decimal Measure(GrAllocationManifestV1 manifest) => manifest.Slices.Sum(s =>
                InboundReceiptContractV1.Quantity(s.Range.To) - InboundReceiptContractV1.Quantity(s.Range.From));
        }

        private static async Task CorrectMeasurements(DecisionFixture f)
        {
            var id = f.Task.Id;
            var view = await f.Author.ReadAsync(id, default);
            var changes = view.Snapshot.SlotEntries.Where(s =>
                InboundReceiptContractV1.Quantity(s.Slot.MemberRange!.From) is >= 85 and < 90)
                .Select(s => s.Head!.Original with { ExpectedSlotRevision = 1, Previous = s.Head.Reference,
                    MeasurementId = s.Head.Reference.Id, Value = "MISMATCH", Reason = "隔离复测发现标签翻面" })
                .OrderBy(m => m.SlotId).ToArray();
            Assert.Equal(5, changes.Length);
            await f.Author.MeasureBatchAsync(Guid.NewGuid(), id, view.Etag, new(changes), default);
            foreach (var change in changes)
            {
                view = await f.Reviewer.ReadAsync(id, default);
                var head = view.Snapshot.SlotEntries.Single(s => s.Slot.Id == change.SlotId).Head!;
                await f.Reviewer.ReviewAsync(Guid.NewGuid(), id, view.Etag,
                    new(change.SlotId, head.Reference, "VERIFIED", "独立复核隔离更正"), default);
            }
            view = await f.Author.ReadAsync(id, default);
            await f.Author.SubmitAsync(Guid.NewGuid(), id, view.Etag, new(view.Snapshot.Digest), default);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","85","ACCEPTED"),new("85","100","REJECTED")])));
        }
    }
}
