using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private async Task<DecisionFixture> InspectedBoxes(bool dozen = false)
        {
            var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), dozen ? "1" : "10", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), dozen ? 1 : 9, [],
                currentMove: true, policyMinimum: "1", unitsPerBox: dozen ? 12 : 10));
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split: dozen ? [new("0","1","ACCEPTED")] :
                [new("0","9","ACCEPTED"),new("9","10","REJECTED")])));
            Assert.Equal("APPLIED", (await ApplyIssued(f)).State);
            return f;
        }

        // 原号从另一连接读回库存实际腿，再对照两份用途原件。不能用已写入的区间替代重算。
        private async Task<IqcEffectUseV1> CheckBoxUse(DecisionFixture f, Guid operation, string action,
            params QualityRangeV1[] expected)
        {
            await using var peer = PeerContext(f);
            var h = f.Purchase.H with { Db = peer };
            await using var tx = await peer.Database.BeginTransactionAsync();
            await AuthenticationCompletionGateV1.AcquireAsync(peer, default);
            var uses = await new IqcDispositionStoreV1(peer, ScopeEnvironment).Uses(f.Task.Id, default);
            var use = Assert.Single(uses, u => u.Originals.Any(o => o.Id == operation));
            Assert.Equal(action, use.Effect.StockAction);
            Assert.Equal(expected, use.Local);
            var reader = new StockIqcResultSourceV1(peer, IqcAuthority(h), ScopeFence(h));
            var result = await reader.ReadAuthorizedResultAsync(peer, h.User, ScopeEnvironment, "REAL", use.Effect, default);
            Assert.NotNull(result);
            Assert.Equal(expected, result.Proof.LocalRanges);
            Assert.Equal(use.Originals, result.Proof.OriginalResults);
            var row = (await new QualityCurrentStoreV1(peer, ScopeEnvironment, "REAL").Use(use.Effect, default))!;
            var fact = QualityPolicyStoreV1.Decode<QualityUseFactV1>(row.Body, row.Digest);
            Assert.Equal(use.UseKey, fact.Guard.UseKey);
            Assert.Equal(IqcEvidenceV1.Digest(fact.Result), IqcEvidenceV1.Digest(result.Proof));
            await tx.RollbackAsync();
            return use;
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_V_partial_reservations_and_consumption_follow_every_touched_box()
        {
            await using var f = await InspectedBoxes();
            var h = f.Purchase.H;
            var pool = await StockPool(f);
            var controls = new SimulatedOtherRestrictions(h, pool, f.Task.StockRoot);
            var gr = WithControls(f, controls);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ReserveBeforeCorrection(f, controls, pool, "85", "95"));
            Assert.Equal("90.00000000", (await gr.ReadAsync(f.Task.Receipt, default)).Available);
            var a = await ReserveBeforeCorrection(f, controls, pool, "0", "15");
            var b = await ReserveBeforeCorrection(f, controls, pool, "15", "18");
            Assert.Equal("72.00000000", (await gr.ReadAsync(f.Task.Receipt, default)).Available);
            var first = await CheckBoxUse(f, a.Grant.Operation, "RESERVE", new QualityRangeV1("0","2"));
            var second = await CheckBoxUse(f, b.Grant.Operation, "RESERVE", new QualityRangeV1("1","2"));
            Assert.NotEqual(first.UseKey, second.UseKey);
            var issued = await ConsumeApprovedSegment(f, b.Guard, b.Identity, b.Grant, await IssuedForStock(f), "23", "36");
            Assert.Equal("SUCCEEDED", issued.Status);
            await CheckBoxUse(f, issued.OperationId, "CONSUME", new QualityRangeV1("2","4"));
            var stock = await h.Db.Stocks.AsNoTracking().SingleAsync(s => s.Id == pool);
            Assert.Equal(87m, stock.PhysicalQty);
            Assert.Equal(18m, stock.AllocatedQty);
            await Decide(f, await Approve(f, await Freeze(f, "WITHDRAW", [new("0","10","PENDING")])));
            var row = await h.Db.Database.SqlQuery<IqcInspectionStoreV1.Original>($"""
                SELECT body AS "Body",digest AS "Digest" FROM cp6_wms_iqc_v1.impacts
                WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND task_id={f.Task.Id}
                """).SingleAsync();
            var impact = IqcInspectionStoreV1.Decode<IqcImpactV1>(row);
            Assert.Contains(impact.Uses, u => u.UseKey == first.UseKey);
            Assert.Contains(impact.Uses, u => u.UseKey == second.UseKey);
            Assert.Equal(4, impact.Uses.Length);
            foreach (var left in new[] { "0", "15" })
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    ReserveBeforeCorrection(f, controls, pool, left, left == "0" ? "15" : "18"));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ReserveBeforeCorrection(f, controls, pool, "18", "20"));
            Assert.Equal(4, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_V_ten_of_twelve_do_not_need_an_exact_fraction()
        {
            await using var f = await InspectedBoxes(dozen: true);
            var pool = await StockPool(f);
            var controls = new SimulatedOtherRestrictions(f.Purchase.H, pool, f.Task.StockRoot);
            var a = await ReserveBeforeCorrection(f, controls, pool, "0", "10");
            await CheckBoxUse(f, a.Grant.Operation, "RESERVE", new QualityRangeV1("0","1"));
            Assert.Equal("2.00000000", (await WithControls(f, controls).ReadAsync(f.Task.Receipt, default)).Available);

            // 同单位不扩张。模拟仅按测量点采样的冻结方案，仍须八位精确反算。
            QualityRangeV1[] half = [new("0","0.5")];
            Assert.Equal(half, new StockIqcScaleV1(1, 1, false).InspectionForUse(f.Task, half));
            var points = Assert.Single(f.Task.Policy.Sampling!) with { Kind = "MEASUREMENT_POINTS" };
            var continuous = f.Task with { Policy = f.Task.Policy with { Sampling = [points] } };
            var scale = new StockIqcScaleV1(1, 12, true);
            Assert.Equal(half, scale.InspectionForUse(continuous, [new("0","6")]));
            Assert.Equal("UNIT_NOT_EXACT", Assert.Throws<OrderPriceCorrectionException>(() =>
                scale.InspectionForUse(continuous, [new("0","10")])).Message);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_V_move_disjoint_pieces_of_one_box_and_read_back_original()
        {
            await using var f = await InspectedBoxes();
            var receipt = await f.Purchase.Gr.ReadReceiptAsync(f.Task.Receipt, default);
            var fixture = new MoveFixture(f.Purchase, f.Professional, f.Family, null!, [receipt], new(), new());
            var decision = await IssuedForStock(f);
            var line = await BirthAsync(fixture, f.Task.StockRoot);
            var move = new QualityMove(fixture, f, decision, line with
            {
                Unit = line.Dimensions.BaseUomRef, QualityState = "RELEASED",
                QualityDecision = IqcQualityNoticeV1.Wire(decision.Reference)
            });
            var target = await TargetAsync(fixture, "IQC-BOX");
            var row = move.Row(target, "1", "4");
            var plan = await move.Prepare(row with { Spans = [.. row.Spans, new(move.Root, "6", "10")] });
            var result = await plan.Post();
            Assert.Equal("SUCCEEDED", result.Status);
            Assert.Equal(result.OperationId, (await plan.Recover(plan.Plan.Intent.Id)).OperationId);
            await CheckBoxUse(f, result.OperationId, "MOVE_OUT", new QualityRangeV1("0","1"));
            Assert.Equal(7m, await fixture.H.Db.Stocks.Where(s => s.LocationCd == "IQC-BOX").Select(s => s.PhysicalQty).SingleAsync());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_V_only_inexact_batch_identified_before_stock_ingress()
        {
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "9", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 4, [], "3",
                currentMove: true, policyMinimum: "1", unitsPerBox: 1, purchaseDenominator: 3);
            await using var first = leaves.Single(l => l.Task.BaseSlots.Length == 3);
            var other = leaves.Single(l => l != first);
            await GrantAcceptance(first);
            var gr = Acceptance(first);
            foreach (var f in leaves)
            {
                await Decide(f, await Approve(f, await Freeze(f, split: f == first ? [new("0","3","ACCEPTED")] :
                    [new("0","4","ACCEPTED"),new("4","6","REJECTED")])));
                await gr.IngestAsync(await GrNotice(f), default);
            }
            var view = await gr.ReadAsync(first.Task.Receipt, default);
            Assert.Equal(("UNIT_NOT_EXACT", "PENDING"), (view.Commercial, view.Stock));
            Assert.Null(view.TargetApplicationId);
            var lines = JsonSerializer.SerializeToElement(view.Lines, JsonSerializerOptions.Web).EnumerateArray();
            var invalid = Assert.Single(lines, l => l.TryGetProperty("conversionError", out _));
            Assert.Equal(other.Task.Part, invalid.GetProperty("partId").GetGuid());
            Assert.Equal("UNIT_NOT_EXACT", invalid.GetProperty("conversionError").GetString());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_V_expired_worker_retry_reclaims_in_the_same_scan()
        {
            await using var f = await InspectedPurchase();
            var gr = Acceptance(f);
            await gr.IngestAsync(await GrNotice(f), default);
            var gap = new AcceptanceGap { BeforeWrite = () => throw new IOException("模拟写入前失败") };
            var probe = new ReceiptVisibility();
            await using var host = WorkerHost(f, [await Target(f)], gap, probe);
            await Worker(host).ScanAsync(null, default);
            Assert.Equal((1,0,0,0), await Effects(f));
            Assert.IsType<ResumeTime>(host.GetRequiredService<TimeProvider>()).Advance(301);
            // 只让本次复用旧租约时的数据库时点越过到期时间。
            probe.ExpireLease = true;
            probe.LeaseChecks = 1;
            await Worker(host).ScanAsync(null, default);
            Assert.Equal((2,1,1,1), await Effects(f));
            Assert.Equal("APPLIED", (await gr.ReadAsync(f.Task.Receipt, default)).Commercial);
        }
    }
}
