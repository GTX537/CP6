using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static readonly IqcSegmentV1[] Stock75 =
            [P80[0], new("40","50","ACCEPTED"), new("55","90","ACCEPTED"), P80[2]];

        private async Task<DecisionFixture> StockBeforeCorrection(params IInterceptor[] probes)
        {
            var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90, probes, currentMove: true));
            await EnableCycleStock(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","90","ACCEPTED"), new("90","100","REJECTED")])));
            return f;
        }

        private static async Task<StockIqcReceiptV1> ApplyIssued(DecisionFixture f)
        {
            var message = (await IssuedForStock(f)).StockKey;
            var owner = Consumer(f);
            await owner.IngestAsync(f.Task.Id, message, default);
            return await owner.RecoverAsync(f.Task.Id, message, default);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_history_cut_requires_every_location_of_the_same_root()
        {
            var move = Assert.Single(await QualityMoves(false));
            await using var fixture = move.Fixture;
            var h = fixture.H;
            var db = h.Db;
            var origin = await StockPool(move.Leaf);
            var b = await TargetAsync(fixture, "IQC-B");
            var c = await TargetAsync(fixture, "IQC-C");
            var source = move.Line.Places.Single().Location;
            await db.Locations.Where(l => l.Id == source || l.Id == b.Location || l.Id == c.Location)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.AreaCd, l => l.Id == c.Location ? "C" : "A"));
            var first = await (await move.Prepare(move.Row(b, "0", "4"))).Post();
            var second = await (await move.Prepare(move.Row(c, "5", "8"))).Post();
            Assert.Equal("SUCCEEDED", first.Status);
            Assert.Equal("SUCCEEDED", second.Status);
            Assert.NotEqual(first.OperationId, second.OperationId);
            var pool = await db.Stocks.Where(s => s.LocationCd == "IQC-B").Select(s => s.Id).SingleAsync();
            var controls = new SimulatedOtherRestrictions(h, pool, move.Root);
            controls.Change("1", "2");
            var reads = new StockOperationsService(db, move.Leaf.Authority, null,
                new StockIqcRestrictionsV1(move.Leaf.Author, controls));
            var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], controls.Use);
            var saved = await reads.CaptureSourceCutAsync(request);
            var csv = await reads.ExportSourceCutAsync(request.CutId, pool);
            Assert.Equal("3.00000000", saved.Facts.Single(f => f.Pool != null).Pool!.Availability.FreeForNewClaim);
            Assert.Contains(saved.Facts, f => f.Restriction is { Kind: "Recall", Spans.Length: 1 });

            var grants = db.WmsRoleScopes.Where(g => g.RoleId == 72);
            Assert.True(await grants.ExecuteUpdateAsync(set => set.SetProperty(g => g.AreaCd, "A")) > 0);
            var visible = (await reads.SearchAsync(new())).Items.Select(s => s.Id).ToHashSet();
            Assert.True(visible.SetEquals([origin, pool]));
            async Task<byte[]> Hidden(Func<Task> read) =>
                await StockOwnerErrorBody(await Assert.ThrowsAsync<OrderPriceCorrectionException>(read));
            var absent = await Hidden(() => reads.ReadSourceCutAsync(Guid.NewGuid(), pool));
            Assert.Equal(absent, await Hidden(() => reads.AvailabilityAsync(pool)));
            Assert.Equal(absent, await Hidden(() => reads.ReadSourceCutAsync(request.CutId, pool)));
            Assert.Equal(absent, await Hidden(() => reads.CaptureSourceCutAsync(request)));
            Assert.Equal(absent, await Hidden(() => reads.ExportSourceCutAsync(request.CutId, pool)));
            Assert.Equal(absent, await Hidden(() => reads.CaptureSourceCutAsync(request with { PageSize = 1 })));

            await grants.ExecuteUpdateAsync(set => set.SetProperty(g => g.AreaCd, "*"));
            foreach (var restored in new[] { await reads.ReadSourceCutAsync(request.CutId, pool),
                         await reads.CaptureSourceCutAsync(request) })
            {
                Assert.Equal(saved.Digest, restored.Digest);
                Assert.Equal(saved.Manifest.ContentDigest, restored.Manifest.ContentDigest);
                Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(saved.Facts), JsonSerializer.SerializeToUtf8Bytes(restored.Facts));
            }
            Assert.Equal(csv, await reads.ExportSourceCutAsync(request.CutId, pool));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_reassessment_denial_blocks_the_leaf_but_preserves_the_original_cut()
        {
            await using var first = await CycleSource();
            await EnableCycleStock(first);
            var next = await SignStockCycle(first, P80);
            Assert.Equal("APPLIED", (await ApplyIssued(next)).State);
            var h = first.Purchase.H;
            var pool = await StockPool(first);
            var controls = new SimulatedOtherRestrictions(h, pool, first.Task.StockRoot);
            var reads = new StockOperationsService(h.Db, first.Authority, null,
                new StockIqcRestrictionsV1(first.Author, controls));
            static StockAvailabilityV1 Quantity(StockSourcePageV1 page) =>
                page.Facts.Single(f => f.Pool != null).Pool!.Availability;
            Task<StockSourcePageV1> Capture() => reads.CaptureSourceCutAsync(new(Guid.NewGuid(), [pool], controls.Use));
            var saved = await Capture();
            Assert.Equal("70.00000000", Quantity(saved).FreeForNewClaim);
            first.Evidence.RevokedAction = "REASSESS_VERIFY";
            var live = await reads.AvailabilityAsync(pool);
            var denied = await Capture();
            Assert.Equal(("COMPLETE", "100.00000000", "0.00000000"), (live.Status, live.BlockedUnion, live.FreeForNewClaim));
            Assert.Equal(live, Quantity(denied));
            var original = await reads.ReadSourceCutAsync(saved.Manifest.CutId, pool);
            Assert.Equal(saved.Digest, original.Digest);
            Assert.Equal(Quantity(saved), Quantity(original));

            first.Evidence.RequireFirstNew = true;
            Assert.Equal("UNKNOWN", (await reads.AvailabilityAsync(pool)).Status);
            Assert.Null(Quantity(await Capture()).FreeForNewClaim);
            first.Evidence.RequireFirstNew = false;
            first.Evidence.HideDisposition = true;
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.AvailabilityAsync(pool))).Status);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Capture())).Status);
            first.Evidence.HideDisposition = false;
            first.Evidence.RevokedAction = null;
            Assert.Equal("70.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            Assert.Equal(denied.Digest, (await reads.ReadSourceCutAsync(denied.Manifest.CutId, pool)).Digest);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_unsigned_middle_is_not_a_position_and_reopen_never_releases()
        {
            await using var first = await CycleSource();
            await EngineeringAction(first.Purchase.H, "wms-stock", "receipt.ingest");
            var old = await IssuedForStock(first);
            var owner = Consumer(first);
            Assert.Equal("RECEIVED", (await owner.IngestAsync(first.Task.Id, old.StockKey, default)).State);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.ResumeAsync(first.Task.Id, old.StockKey, default))).Status);
            await EngineeringAction(first.Purchase.H, "wms-stock", "source.resume");
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ResumeAsync(first.Task.Id, old.StockKey, default));
            var second = await StartCycle(first, (await Activate(first, await ApprovedCycleList(first), Guid.NewGuid())).TaskId!.Value);
            await SubmitCycle(second);
            Assert.Equal("RECEIVED", (await owner.ReadAsync(first.Task.Id, old.StockKey, default)).State);
            await ApplyLeafVoid(first, 2, [new("0","20"),new("40","50"),new("55","100")],
                [new("20","40"),new("50","55")]);
            var third = await SignStockCycle(second, Stock75);
            var issued = await IssuedForStock(third);
            Assert.Equal(2, issued.Sequence);
            Assert.Equal(old.Reference, issued.Previous);
            var result = await ApplyIssued(third);
            Assert.Equal(("APPLIED", "75.00000000", "0.00000000"), (result.State, result.CurrentQuantity, result.PhysicalDelta));
            Assert.Equal("SUPERSEDED", (await owner.ReadAsync(first.Task.Id, old.StockKey, default)).State);
            Assert.Equal(0, (await first.Author.DispositionAsync(second.Task.Id, default)).Uses);
            var h = first.Purchase.H;
            var pool = await StockPool(first);
            var controls = new SimulatedOtherRestrictions(h, pool, first.Task.StockRoot);
            var reads = new StockOperationsService(h.Db, first.Authority, null, new StockIqcRestrictionsV1(first.Author, controls));
            Assert.Equal("65.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            controls.Complete = false;
            Assert.Null((await reads.AvailabilityAsync(pool)).FreeForNewClaim);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_only_D_changes_C_keeps_its_original_scope_and_application()
        {
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [], "40", currentMove: true);
            await using var c = leaves.Single(f => f.Task.BaseSlots.Length == 40);
            var d = leaves.Single(f => f.Task.BaseSlots.Length == 60);
            await EnableCycleStock(c);
            await Decide(c, await Approve(c, await Freeze(c)));
            await Decide(d, await Approve(d, await Freeze(d, split:
                [new("0","59","ACCEPTED"),new("59","60","REJECTED")])));
            var key = (await IssuedForStock(c)).StockKey;
            var before = await c.Author.DeliveryAsync(c.Task.Id, key, default);
            await ApplyLeafVoid(d, 1, [new("0","20"),new("30","60")], [new("20","30")]);
            var cResult = await ApplyIssued(c);
            Assert.Equal("40.00000000", cResult.CurrentQuantity);
            Assert.Equal(before.Body, (await c.Author.DeliveryAsync(c.Task.Id, key, default)).Body);
            var next = await SignStockCycle(d, [new("0","20","ACCEPTED"),new("30","59","ACCEPTED"),new("59","60","REJECTED")]);
            Assert.Equal("50.00000000", (await ApplyIssued(next)).CurrentQuantity);
            Assert.Equal(cResult, await ApplyIssued(c));
            var pool = await StockPool(c);
            var h = c.Purchase.H;
            var controls = new SimulatedOtherRestrictions(h, pool, c.Task.StockRoot);
            var read = new StockOperationsService(h.Db, c.Authority, null, new StockIqcRestrictionsV1(c.Author, controls));
            Assert.Equal(pool == await StockPool(d) ? "88.00000000" : "39.00000000",
                (await read.AvailabilityAsync(pool)).FreeForNewClaim);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_sequential_90_70_35_claim_and_cuts_never_rewrite_old_results()
        {
            var fault = new MissingUse();
            var expiry = new AbortSecondLeg();
            await using var first = await StockBeforeCorrection(fault, expiry);
            var h = first.Purchase.H;
            var pool = await StockPool(first);
            var controls = new SimulatedOtherRestrictions(h, pool, first.Task.StockRoot);
            var reads = new StockOperationsService(h.Db, first.Authority, null, new StockIqcRestrictionsV1(first.Author, controls));
            var owner = Consumer(first);
            var initial = await ApplyIssued(first);
            var cuts = new List<(Guid Id, string Digest, string Free)>();
            async Task Capture(string free)
            {
                var id = Guid.NewGuid();
                var page = await reads.CaptureSourceCutAsync(new(id, [pool], controls.Use));
                Assert.Equal(free, page.Facts.Single(x => x.Pool != null).Pool!.Availability.FreeForNewClaim);
                cuts.Add((id, page.Digest, free));
            }
            await Capture("90.00000000");
            await ReserveBeforeCorrection(first, controls, pool, "55", "85");
            await Capture("60.00000000");
            await ApplyLeafVoid(first, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            Assert.Equal(initial, await owner.ResumeAsync(first.Task.Id, initial.MessageId, default));
            Assert.Equal("0.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            var second = await SignStockCycle(first, P80);
            var message = (await IssuedForStock(second)).StockKey;
            Assert.Equal("0.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            Assert.Equal("RECEIVED", (await owner.IngestAsync(second.Task.Id, message, default)).State);
            Assert.Equal("0.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            expiry.ExpireAt = 1;
            Assert.Equal("IQC_CYCLE_EXPIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => owner.ResumeAsync(second.Task.Id, message, default))).Message);
            Assert.Null((await owner.ReadAsync(second.Task.Id, message, default)).ApplicationId);
            fault.Scenario = "SECOND_FAILED";
            await Assert.ThrowsAsync<IOException>(() => owner.ResumeAsync(second.Task.Id, message, default));
            fault.Scenario = null;
            Assert.Null((await owner.ReadAsync(second.Task.Id, message, default)).ApplicationId);
            Assert.Equal(0, (await first.Author.DispositionAsync(second.Task.Id, default)).Uses);
            first.Commit.Aborts.Enqueue("40001");
            first.Commit.Armed = true;
            Assert.Equal("STOCK_QUALITY_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => owner.ResumeAsync(second.Task.Id, message, default))).Message);
            var saved = await owner.ReadAsync(second.Task.Id, message, default);
            Assert.Equal(message, saved.ApplicationId);
            Assert.Equal(saved, await owner.RecoverAsync(second.Task.Id, message, default));
            Assert.Equal(1, (await first.Author.DispositionAsync(second.Task.Id, default)).Uses);
            await Capture("40.00000000");
            await ApplyLeafVoid(first, 2, [new("0","20"),new("40","50"),new("55","100")],
                [new("20","40"),new("50","55")]);
            var third = await SignStockCycle(second, Stock75);
            var final = await ApplyIssued(third);
            Assert.Equal(("75.00000000", "0.00000000", "0.00000000"),
                (final.CurrentQuantity, final.NoncurrentQuantity, final.PhysicalDelta));
            await Capture("35.00000000");
            Assert.Equal(saved, await owner.ReadAsync(second.Task.Id, message, default));
            Assert.Equal(initial, await owner.ReadAsync(first.Task.Id, initial.MessageId, default));
            foreach (var cut in cuts)
            {
                var page = await reads.ReadSourceCutAsync(cut.Id, pool);
                Assert.Equal(cut.Digest, page.Digest);
                Assert.Equal(cut.Free, page.Facts.Single(x => x.Pool != null).Pool!.Availability.FreeForNewClaim);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_issued_twenty_is_noncurrent_only_in_effective_domain()
        {
            await using var first = await StockBeforeCorrection();
            var old = await ApplyIssued(first);
            var pool = await StockPool(first);
            var h = first.Purchase.H;
            var controls = new SimulatedOtherRestrictions(h, pool, first.Task.StockRoot);
            var (grant, guard, identity) = await ReserveBeforeCorrection(first, controls, pool, "55", "85");
            Assert.Equal("SUCCEEDED", (await ConsumeApprovedSegment(first, guard, identity, grant,
                await IssuedForStock(first))).Status);
            await ApplyLeafVoid(first, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            var next = await SignStockCycle(first, P80);
            var result = await ApplyIssued(next);
            Assert.Equal("APPLIED_WITH_NONCURRENT_SUBJECTS", result.State);
            Assert.Equal(("60.00000000", "20.00000000", "0.00000000"),
                (result.CurrentQuantity, result.NoncurrentQuantity, result.PhysicalDelta));
            Assert.Equal(old, await Consumer(first).ReadAsync(old.TaskId, old.MessageId, default));
            var reads = new StockOperationsService(h.Db, first.Authority, null, new StockIqcRestrictionsV1(first.Author, controls));
            Assert.Equal("20.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            Assert.Equal(80m, await h.Db.Stocks.AsNoTracking().Where(s => s.Id == pool).Select(s => s.PhysicalQty).SingleAsync());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_rejects_broken_cross_root_cross_receipt_and_invalid_intervals()
        {
            await using var first = await CycleSource();
            var next = await SignStockCycle(first, P80);
            var db = first.Purchase.H.Db;
            var one = await IssuedForStock(first);
            var two = await IssuedForStock(next);
            var store = new StockIqcStoreV1(db, ScopeEnvironment);
            await using var tx = await db.Database.BeginTransactionAsync();
            var prior = (await store.Notice(first.Task.Id, one.StockKey, default))!;
            var actual = (await store.Notice(next.Task.Id, two.StockKey, default))!;
            StockIqcChainV1.RequireLink(prior, actual);
            StockIqcChainV1.RequireLeaf(first.Task, next.Task with { Source = next.Task.Source with
            {
                DocumentId = next.Task.Receipt.ToString("D").ToUpperInvariant(),
                LineId = next.Task.Part.ToString("D").ToUpperInvariant()
            } });
            void Reject(StockIqcNoticeV1 candidate) =>
                Assert.Throws<OrderPriceCorrectionException>(() => StockIqcChainV1.RequireLink(prior, candidate));
            Reject(prior);
            Reject(actual with { Task = next.Task with { Receipt = Guid.NewGuid() } });
            Reject(actual with { Task = next.Task with { Part = Guid.NewGuid() } });
            Reject(actual with { Task = next.Task with { StockRoot = Guid.NewGuid() } });
            Reject(actual with { Task = next.Task with { Context = next.Task.Context with { FamilyId = "OTHER" } } });
            Reject(actual with { Decision = two with { Previous = null } });
            Reject(actual with { Decision = two with { Sequence = 3 } });
            Reject(actual with { Decision = two with { Previous = one.Reference with { Id = Guid.NewGuid() } } });
            Reject(actual with { Decision = two with { Previous = one.Reference with { Version = "" } } });
            Reject(actual with { Decision = two with { Previous = one.Reference with { Digest = null! } } });
            Reject(actual with { Decision = two with { Previous = one.Reference with { Owner = "OTHER" } } });
            var root = first.Task.StockRoot;
            var pool = Guid.NewGuid();
            var held = new StockAvailabilityProjectionV1.Located(pool, root, 0, 100, 1, false);
            foreach (var partition in new IqcSegmentV1[][]
            {
                [new("0","90","ACCEPTED"),P80[2]], [P80[0], P80[0], P80[1], P80[2]],
                [new("0","19","ACCEPTED"),P80[1], P80[2]], [P80[0], P80[1], new("90","101","REJECTED")]
            }) Assert.Throws<OrderPriceCorrectionException>(() =>
                StockIqcStoreV1.Split(actual with { Decision = two with { Partition = partition } }, [held]));
            Assert.Throws<OrderPriceCorrectionException>(() => StockIqcStoreV1.Split(actual, [held, held]));
            Assert.Throws<OrderPriceCorrectionException>(() => StockIqcStoreV1.Split(actual, [held with { End = 101 }]));
            await tx.RollbackAsync();
        }
    }
}
