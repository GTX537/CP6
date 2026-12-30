using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 第十箱实测不合格，先保留，后续可凭同一份实测改判拒收。
        private async Task<DecisionFixture> ConsumeTenOfDozens()
        {
            var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "10", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 9, [],
                currentMove: true, policyMinimum: "1", unitsPerBox: 12));
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","9","ACCEPTED"), new("9","10","HOLD")])));
            var first = await ApplyIssued(f);
            Assert.Equal(("APPLIED", "10.00000000", "0.00000000", "1.00000000", "0.00000000"),
                (first.State, first.CurrentQuantity, first.NoncurrentQuantity, first.CurrentHold, first.NoncurrentHold));
            var pool = await StockPool(f);
            var controls = new SimulatedOtherRestrictions(f.Purchase.H, pool, f.Task.StockRoot);
            var claim = await ReserveBeforeCorrection(f, controls, pool, "60", "61");
            var used = await ConsumeApprovedSegment(f, claim.Guard, claim.Identity, claim.Grant,
                await IssuedForStock(f), "0", "10");
            Assert.Equal("SUCCEEDED", used.Status);
            await CheckBoxUse(f, used.OperationId, "CONSUME", new QualityRangeV1("0", "1"));
            return f;
        }

        private async Task<StockIqcResultV1> ReadBoxResult(DecisionFixture f, StockIqcReceiptV1 receipt)
        {
            Assert.Equal(receipt.MessageId, receipt.ApplicationId);
            Assert.Equal(receipt, await Consumer(f).ReadAsync(receipt.TaskId, receipt.MessageId, default));
            await using var peer = PeerContext(f);
            await using var tx = await peer.Database.BeginTransactionAsync();
            var store = new StockIqcStoreV1(peer, ScopeEnvironment);
            var notice = (await store.Received(receipt.MessageId, default))!;
            var saved = (await store.Result(notice, await StockCommittedCutV1.Capture(peer, default), default))!;
            Assert.Equal(receipt, saved.Receipt);
            await tx.RollbackAsync();
            return saved;
        }

        private static void AssertUnconvertibleTotal(StockIqcReceiptV1 receipt)
        {
            Assert.Equal("APPLIED_WITH_NONCURRENT_SUBJECTS", receipt.State);
            Assert.Equal("0.00000000", receipt.PhysicalDelta);
            Assert.Null(receipt.CurrentQuantity);
            Assert.Null(receipt.NoncurrentQuantity);
            var wire = JsonSerializer.SerializeToElement(receipt, JsonSerializerOptions.Web);
            Assert.Equal(JsonValueKind.Null, wire.GetProperty("currentQuantity").ValueKind);
            Assert.Equal(JsonValueKind.Null, wire.GetProperty("noncurrentQuantity").ValueKind);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_U_consumed_and_moved_pieces_keep_both_locations_usable_after_rejection()
        {
            await using var f = await ConsumeTenOfDozens();
            var h = f.Purchase.H;
            var pool = await StockPool(f);
            var controls = new SimulatedOtherRestrictions(h, pool, f.Task.StockRoot);
            var original = await IssuedForStock(f);
            var receipt = await f.Purchase.Gr.ReadReceiptAsync(f.Task.Receipt, default);
            var fixture = new MoveFixture(f.Purchase, f.Professional, f.Family, null!, [receipt], new(), new());
            var birth = await BirthAsync(fixture, f.Task.StockRoot);
            var move = new QualityMove(fixture, f, original, birth with
            {
                Unit = birth.Dimensions.BaseUomRef, QualityState = "RELEASED",
                QualityDecision = IqcQualityNoticeV1.Wire(original.Reference)
            });
            var target = await TargetAsync(fixture, "IQC-R2");
            var plan = await move.Prepare(move.Row(target, "12", "22"));
            var moved = await plan.Post();
            Assert.Equal("SUCCEEDED", moved.Status);
            await CheckBoxUse(f, moved.OperationId, "MOVE_OUT", new QualityRangeV1("1", "2"));
            var other = await h.Db.Stocks.AsNoTracking().SingleAsync(s => s.LocationCd == "IQC-R2");
            Assert.Equal(10m, other.PhysicalQty);
            var second = new SimulatedOtherRestrictions(h, other.Id, f.Task.StockRoot);
            await Decide(f, await Approve(f, await Freeze(f, "DELTA", [new("9","10","REJECTED")], [new("9","10")])));
            var applied = await ApplyIssued(f);
            AssertUnconvertibleTotal(applied);
            Assert.Equal(("0.00000000", "0.00000000"), (applied.CurrentHold, applied.NoncurrentHold));
            var saved = await ReadBoxResult(f, applied);
            Assert.Equal(new StockIqcSliceV1[] {
                new("0","10","ACCEPTED",null), new("10","12","ACCEPTED",pool),
                new("12","22","ACCEPTED",other.Id), new("22","108","ACCEPTED",pool),
                new("108","120","REJECTED",pool)
            }, saved.Slices);
            var gr = WithControls(f, controls);
            var view = await gr.ReadAsync(f.Task.Receipt, default);
            Assert.Equal(applied.State, view.Stock);
            Assert.Null(view.Available); // 跨池不猜分摊，分别用库存门核可用量。
            async Task<string?> Free(Guid id, SimulatedOtherRestrictions restrictions) =>
                (await new StockOperationsService(h.Db, f.Authority, null,
                    new StockIqcRestrictionsV1(f.Author, restrictions)).AvailabilityAsync(id)).FreeForNewClaim;
            Assert.Equal("87.00000000", await Free(pool, controls));
            Assert.Equal("10.00000000", await Free(other.Id, second));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ReserveBeforeCorrection(f, controls, pool, "108", "120"));
            await ReserveBeforeCorrection(f, second, other.Id, "12", "22");
            var claim = await ReserveBeforeCorrection(f, controls, pool, "24", "26");
            var used = await ConsumeApprovedSegment(f, claim.Guard, claim.Identity, claim.Grant,
                await IssuedForStock(f), "26", "33");
            Assert.Equal("SUCCEEDED", used.Status);
            await CheckBoxUse(f, used.OperationId, "CONSUME", new QualityRangeV1("2", "3"));
            Assert.Equal("78.00000000", await Free(pool, controls));
            Assert.Equal("0.00000000", await Free(other.Id, second));
            Assert.Equal(93m, await h.Db.Stocks.AsNoTracking().Where(s => s.Id == pool).Select(s => s.PhysicalQty).SingleAsync());
            Assert.Equal(applied, await ApplyIssued(f));
            Assert.Equal(saved.Slices, (await ReadBoxResult(f, applied)).Slices);
            Assert.Equal(moved.OperationId, (await plan.Recover(plan.Plan.Intent.Id)).OperationId);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_U_withdraw_and_reissue_after_consumption_preserve_exact_and_nullable_holds()
        {
            await using var f = await ConsumeTenOfDozens();
            var pool = await StockPool(f);
            var controls = new SimulatedOtherRestrictions(f.Purchase.H, pool, f.Task.StockRoot);
            var first = await ApplyIssued(f);
            var original = await ReadBoxResult(f, first);
            var before = MainOwnerOperationJournalV1.Encode(original);
            await Decide(f, await Approve(f, await Freeze(f, "WITHDRAW", [new("0","10","PENDING")])));
            var withdrawn = await ApplyIssued(f);
            AssertUnconvertibleTotal(withdrawn);
            Assert.Equal(("0.00000000","0.00000000"), (withdrawn.CurrentHold, withdrawn.NoncurrentHold));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ReserveBeforeCorrection(f, controls, pool, "12", "13"));
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","1","HOLD"),new("1","9","ACCEPTED"),new("9","10","REJECTED")])));
            var signed = await ApplyIssued(f);
            AssertUnconvertibleTotal(signed);
            Assert.Null(signed.CurrentHold);
            Assert.Null(signed.NoncurrentHold);
            Assert.Equal("3", signed.Sequence);
            Assert.Equal(signed, (await ReadBoxResult(f, signed)).Receipt);
            // 用同一真实决定验证跨库位合计可精确表示、保留量单独除不尽两种边界。
            await using (var tx = await f.Purchase.H.Db.Database.BeginTransactionAsync())
            {
                var store = new StockIqcStoreV1(f.Purchase.H.Db, ScopeEnvironment);
                var notice = (await store.Received(signed.MessageId, default))!;
                var root = f.Task.StockRoot;
                var moved = notice.Applied(StockIqcStoreV1.Split(notice,
                    [new(pool, root, 0, 10, 1, false), new(Guid.NewGuid(), root, 10, 120, 1, false)]));
                Assert.Equal(("APPLIED", "10.00000000", "0.00000000", "1.00000000", "0.00000000"),
                    (moved.State, moved.CurrentQuantity, moved.NoncurrentQuantity, moved.CurrentHold, moved.NoncurrentHold));
                var partial = notice.Applied(StockIqcStoreV1.Split(notice,
                    [new(pool, root, 10, 12, 1, false), new(pool, root, 14, 120, 1, false)]));
                Assert.Equal(("9.00000000", "1.00000000"), (partial.CurrentQuantity, partial.NoncurrentQuantity));
                Assert.Null(partial.CurrentHold);
                Assert.Null(partial.NoncurrentHold);
                await tx.RollbackAsync();
            }
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ReserveBeforeCorrection(f, controls, pool, "10", "12"));
            await ReserveBeforeCorrection(f, controls, pool, "12", "13");
            Assert.Equal(withdrawn, await Consumer(f).ReadAsync(f.Task.Id, withdrawn.MessageId, default));
            var after = await ReadBoxResult(f, first);
            Assert.Equal(before, MainOwnerOperationJournalV1.Encode(after));
            Assert.Equal(MainOwnerOperationJournalV1.Digest(before), StockIqcChainV1.Terminal(after).Digest);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_U_void_and_reinspect_after_consumption_exclude_void_stock()
        {
            await using var f = await ConsumeTenOfDozens();
            var pool = await StockPool(f);
            var h = f.Purchase.H;
            var controls = new SimulatedOtherRestrictions(h, pool, f.Task.StockRoot);
            var gr = WithControls(f, controls);
            await gr.IngestAsync(await GrNotice(f), default);
            await gr.ResumeAsync(f.Task.Receipt, default);
            await ApplyLeafVoid(f, 1, [new("0","24"),new("48","120")], [new("24","48")]);
            var next = await SignStockCycle(f,
                [new("0","2","ACCEPTED"),new("4","9","ACCEPTED"),new("9","10","REJECTED")]);
            await gr.IngestAsync(await GrNotice(next), default);
            Assert.Equal("84.00000000", (await gr.ResumeAsync(f.Task.Receipt, default)).Accepted);
            var applied = await ApplyIssued(next);
            AssertUnconvertibleTotal(applied);
            var saved = await ReadBoxResult(next, applied);
            Assert.Equal(new StockIqcSliceV1[] {
                new("0","10","ACCEPTED",null), new("10","24","ACCEPTED",pool),
                new("48","108","ACCEPTED",pool), new("108","120","REJECTED",pool)
            }, saved.Slices);
            var reads = new StockOperationsService(h.Db, f.Authority, null, new StockIqcRestrictionsV1(f.Author, controls));
            var cut = await reads.CaptureSourceCutAsync(new(Guid.NewGuid(), [pool], controls.Use));
            Assert.Contains(cut.Facts, fact => fact.Restriction is { Kind: "Quality" } restriction &&
                restriction.Spans.Any(s => s.From == "24" && s.To == "48"));
            Assert.Equal("73.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            Assert.Equal("73.00000000", (await gr.SupplyAsync(f.Task.Receipt, default)).Available);
            Assert.Equal(110m, await h.Db.Stocks.AsNoTracking().Where(s => s.Id == pool).Select(s => s.PhysicalQty).SingleAsync());
        }
    }
}
