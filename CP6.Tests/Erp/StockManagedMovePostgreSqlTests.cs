using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Reservations.RsvRules;
using Formal = CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [TenantManagementPostgresTheory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WP1060C_SameAndOtherWarehouse20(bool other)
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var c = await SingleAsync(f, other: other, claim: true, metered: true);
            var result = await c.Post();
            Assert.Equal(2, result.Result!.RelatedMovementIds.Length);
            Assert.Equal(2, result.Result.CapacityTransitions!.Length);
            var original = await EvidenceAsync(c, result);
            Assert.Equal(64, original.GetProperty("reservationGroupDigest").GetString()!.Length);
            Assert.Equal(1, original.GetProperty("moveAdmission").GetProperty("grants").GetArrayLength());
            var cut = c.Source.Release.Cuts.First();
            Assert.Same(cut, c.Source.Isolation.Cuts.First());
            Assert.Same(cut, c.Source.Warehouses.Cuts.First());
            Assert.Same(cut, c.Source.Routes.Cuts.First());
            Assert.NotSame(cut, c.Source.Release.Cuts.Last());
            var h = f.H;
            var line = c.Plan.Lines.Single();
            var claim = Assert.Single(line.Claims);
            await using var db = server.ContextForDatabase(h.Db.Database.GetDbConnection().Database,
                new TenantContext { CurrentTenantId = h.Tenant });
            var rows = await db.Stocks.AsNoTracking().Where(s => s.LotNo == line.LotCode && !s.IsDeleted).ToArrayAsync();
            var from = rows.Single(s => s.LocationCd == "RMA-Q");
            var to = rows.Single(s => s.LocationCd == "MV-B");
            Assert.Equal((80m, 10m, 70m), (from.PhysicalQty, from.AllocatedQty, from.AvailableQty));
            Assert.Equal((20m, 20m, 0m), (to.PhysicalQty, to.AllocatedQty, to.AvailableQty));
            Assert.Equal(other, from.WarehouseCd != to.WarehouseCd);
            var span = Assert.Single(claim.Spans);
            var located = Assert.Single(await StockControlRangesV1.Located(db, span, default));
            Assert.Equal((to.Id, 20m), (located.Key, located.Value));
            var slices = await StockControlRangesV1.Read(db, span, default);
            Assert.NotEmpty(slices);
            Assert.All(slices, slice => Assert.Equal(new StockControlBindingV1(claim.ClaimId, claim.BindingId, "ALLOCATED"),
                Assert.Single(slice.Current)));
            var before = await FootprintAsync(h);
            Assert.Equal(result.OperationId, (await c.Post()).OperationId);
            Assert.Equal(result.OperationId, (await c.Recover(c.Plan.Intent.Id)).OperationId);
            Assert.Equal(before, await FootprintAsync(h));
        }

        [TenantManagementPostgresTheory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WP1060C_TwoSourcesOneReceipt(bool reverse)
        {
            await using var f = await MovePurchases("EXEMPT", true, "100");
            var root = Assert.Single(f.Roots);
            var birth = await BirthAsync(f, root);
            var a = birth.Places.Single();
            var b = await TargetAsync(f, "MV-B");
            var target = await TargetAsync(f, "MV-C");
            var split = await PrepareMoveAsync(f, await MovePlanAsync(f, [new(birth, a, b, [new(root, "40", "100")])]));
            await EvidenceAsync(split, await split.Post());
            MoveRow[] rows = [new(birth, a, target, [new(root, "0", "4")]), new(birth, b, target, [new(root, "40", "46")])];
            if (reverse) Array.Reverse(rows);
            var invalid = rows.Select(r => r.From == b ? r with { Spans = [new(root, "39", "45")] } : r).ToArray();
            var missing = await PrepareMoveAsync(f, await MovePlanAsync(f, invalid));
            Assert.Equal("STOCK_ROOT_POSITION_MISMATCH", (await NoChangeAsync(missing)).Message);
            var c = await PrepareMoveAsync(f, await MovePlanAsync(f, rows));
            var result = await c.Post();
            Assert.Equal(4, result.Result!.RelatedMovementIds.Length);
            Assert.All(result.Result.Roots, r => Assert.Equal(root, r.RootId));
            var original = await EvidenceAsync(c, result);
            Assert.Equal(1, original.GetProperty("moveAdmission").GetProperty("quality").GetArrayLength());
            var balances = await c.H.Db.Stocks.AsNoTracking().Where(s => s.LotNo == birth.LotCode && !s.IsDeleted)
                .ToDictionaryAsync(s => s.LocationCd, s => s.PhysicalQty);
            Assert.Equal((36m, 54m, 10m), (balances["RMA-Q"], balances["MV-B"], balances["MV-C"]));
            var before = await FootprintAsync(c.H);
            Assert.Equal(result.OperationId, (await c.Post()).OperationId);
            Assert.Equal(before, await FootprintAsync(c.H));
        }

        [TenantManagementPostgresTheory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WP1060C_TwoPurchaseRootsOneMove(bool reverse)
        {
            await using var f = await MovePurchases("EXEMPT", true);
            var target = await TargetAsync(f, "BOTH");
            var rows = new List<MoveRow>();
            foreach (var root in f.Roots)
            {
                var birth = await BirthAsync(f, root);
                rows.Add(new(birth, birth.Places.Single(), target, [new(root, "0", "3")]));
            }
            rows.Add(rows[0] with { Spans = [new(f.Roots[0], "3", "5")] });
            if (reverse) rows.Reverse();
            var c = await PrepareMoveAsync(f, await MovePlanAsync(f, [.. rows]));
            f.Trace.Active = true;
            var result = await c.Post();
            f.Trace.Active = false;
            Assert.Equal(6, result.Result!.RelatedMovementIds.Length);
            Assert.Equal(f.Roots.Order(), result.Result.Roots.Select(r => r.RootId).Distinct().Order());
            Assert.Equal(2, f.Trace.Addresses("GR").Distinct().Count());
            Assert.Equal(2, f.Trace.Addresses("Task").Length);
            var locks = f.Trace.Addresses("Stock");
            Assert.NotEmpty(locks);
            Assert.Equal(locks.Distinct(), locks);
            var evidence = await EvidenceAsync(c, result);
            Assert.Equal(2, evidence.GetProperty("moveAdmission").GetProperty("quality").GetArrayLength());
            Assert.Equal(8m, await c.H.Db.Stocks.Where(s => s.LocationCd == "BOTH").SumAsync(s => s.PhysicalQty));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_WholeSerialOnly()
        {
            await using var f = await MovePurchases("NONE", true, "1");
            var root = Assert.Single(f.Roots);
            var birth = await BirthAsync(f, root);
            Assert.NotNull(birth.Dimensions.SerialRef);
            var target = await TargetAsync(f, "SERIAL");
            MoveRow Row(string left, string right) => new(birth, birth.Places.Single(), target, [new(root, left, right)]);
            var invalid = await PrepareMoveAsync(f, await MovePlanAsync(f, [Row("0", "0.5"), Row("0.5", "1")]));
            Assert.Equal("SOURCE_BINDING_MISMATCH", (await NoChangeAsync(invalid)).Message);
            var whole = await PrepareMoveAsync(f, await MovePlanAsync(f, [Row("0", "1")]));
            var result = await whole.Post();
            Assert.Equal(root, Assert.Single(result.Result!.Roots).RootId);
            Assert.Equal(1m, await f.H.Db.Stocks.Where(s => s.LocationCd == "SERIAL").SumAsync(s => s.PhysicalQty));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_MultiLineHalfOpen()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var root = f.Roots[0];
            var birth = await BirthAsync(f, root);
            var target = await TargetAsync(f, "HALF");
            MoveRow Row(string left, string right) => new(birth, birth.Places.Single(), target, [new(root, left, right)]);
            var overlap = await MovePlanAsync(f, [Row("0", "10"), Row("9", "20")]);
            var prepared = await MovePlanAsync(f, [Row("0", "10"), Row("10", "20")]);
            var raw = prepared.Request.Data.GetRawText().Replace(root.ToString("D"), root.ToString("D").ToUpperInvariant(),
                StringComparison.Ordinal);
            var request = prepared.Request with { Data = JsonSerializer.Deserialize<JsonElement>(raw) };
            var c = await PrepareMoveAsync(f, prepared with
                { Request = request, Intent = prepared.Intent with { Digest = Formal.Digest(request) } });
            c.Source.Quantity.Plans.Add(overlap.Intent.Id, overlap);
            Assert.Equal("STOCK_RANGE_OVERLAP", (await NoChangeAsync(c, () =>
                c.Stock.PostManagedMoveAsync(c.Source, overlap.Intent, overlap.Intent.Id, default))).Message);
            c.Source.Release.Change = (phase, d) => phase == StockMovePhaseV1.Recheck ?
                d with { Members = [.. d.Members, d.Members[0]] } : d;
            Assert.Equal("LOCK_PLAN_UNPROVEN", (await NoChangeAsync(c)).Message);
            c.Source.Release.Change = null;
            Assert.Equal(4, (await c.Post()).Result!.RelatedMovementIds.Length);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_SecondLegAndLostAck()
        {
            var second = new SecondPoolFailure();
            var lost = new CommitFault();
            await using var f = await MovePurchases("NONE", true, "100", [second, lost]);
            var c = await SingleAsync(f, metered: true);
            second.Remaining = 2;
            var baseline = await FootprintAsync(c.H);
            Assert.Equal("模拟目标库存写入失败", (await Assert.ThrowsAsync<InvalidOperationException>(() => c.Post())).Message);
            Assert.Equal(baseline, await FootprintAsync(c.H));
            Assert.Equal(0, second.Remaining);
            c.Source.Release.Change = (phase, d) => phase == StockMovePhaseV1.Final ? d with { State = "REVOKED" } : d;
            await NoChangeAsync(c);
            c.Source.Release.Change = null;
            var attempts = new HashSet<Guid>();
            c.Source.Release.Before = async (db, phase) =>
            {
                if (phase != StockMovePhaseV1.Recheck) return;
                attempts.Add(db.Database.CurrentTransaction!.TransactionId);
                await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE deadlock_detected; END $$");
            };
            var retry = await NoChangeAsync(c);
            Assert.Equal((503, "TECHNICAL_RETRY"), (retry.Status, retry.Message));
            Assert.Equal(2, attempts.Count);
            c.Source.Release.Before = null;
            var before = c.Source.Quantity.Decisions;
            c.Source.Quantity.AbortOnce = "40001";
            lost.Armed = true;
            var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => c.Post());
            Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", unknown.Message);
            Assert.Equal(before + 2, c.Source.Quantity.Decisions);
            var committed = await FootprintAsync(c.H);
            var recovered = await c.Recover(c.Plan.Intent.Id);
            Assert.Equal(2, recovered.Result!.RelatedMovementIds.Length);
            Assert.Equal(recovered.OperationId, (await c.Post()).OperationId);
            Assert.Equal(committed, await FootprintAsync(c.H));
            Assert.Equal(20m, await c.H.Db.Stocks.Where(s => s.LocationCd == "MV-B").SumAsync(s => s.PhysicalQty));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_RosterAndCapacityCannotBypassEachOther()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var c = await SingleAsync(f, claim: true, metered: true);
            var capacity = (SimulatedCapacity)c.Source.CapacityGroups!;
            await capacity.Publish(c.H.Db, c.Proof with { Legs = [c.Proof.Legs[0]] });
            await NoChangeAsync(c);
            await capacity.Publish(c.H.Db, c.Proof);
            c.Roster!.Professional.LoseGrant = true;
            await NoChangeAsync(c);
            c.Roster.Professional.LoseGrant = false;
            var signed = c.Source.Signed!;
            var next = await c.Roster.Registry.Write(Guid.NewGuid(), c.Roster.Issue(signed.Change.Registrations, signed.Reference));
            Assert.NotEqual(signed.Reference, next.Reference);
            await NoChangeAsync(c);
        }
    }
}
