using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private async Task<DecisionFixture> Hundred(params IInterceptor[] probes)
        {
            var fixture = await SubmitReceiptLeaf(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (host, authority) => new StockIqcResultSourceV1(host.Db, authority, ScopeFence(host)),
                probes);
            foreach (var action in new[] { "receipt.ingest", "source.resume" })
                await EngineeringAction(fixture.Purchase.H, "wms-stock", action);
            Assert.Equal(100, fixture.Task.BaseSlots.Length);
            await Decide(fixture, await Approve(fixture, await Freeze(fixture, split:
                [new("0", "60", "ACCEPTED"), new("60", "100", "HOLD")])));
            return fixture;
        }

        private static StockIqcApplicationV1 Consumer(DecisionFixture fixture) =>
            new(fixture.Purchase.H.Db, fixture.Authority, ScopeFence(fixture.Purchase.H), fixture.Author);

        private sealed class StockLockCount : DbCommandInterceptor
        {
            internal readonly List<long> Keys = [];

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
                InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (command.CommandText.StartsWith("SELECT pg_advisory_xact_lock(", StringComparison.Ordinal) &&
                    command.Parameters.Count == 1 && command.Parameters[0].Value is long address) Keys.Add(address);
                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1046_savepoint_reacquires_union_once_and_inbox_requires_committed_top_level()
        {
            var counter = new StockLockCount();
            await using var fixture = await Hundred(counter);
            var host = fixture.Purchase.H;
            var db = host.Db;
            var task = fixture.Task;
            var message = (await fixture.Author.DispositionAsync(task.Id, default)).Stock.Key!.Value;
            var store = new StockIqcStoreV1(db, ScopeEnvironment);
            await using var observer = server.ContextForDatabase(db.Database.GetDbConnection().Database,
                new TenantContext { CurrentTenantId = host.Tenant });
            var second = new StockIqcStoreV1(observer, ScopeEnvironment);
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                var reader = new OperationsAccessV1(db, fixture.Authority,
                    await fixture.Authority.AuthorityAsync(OperationsOwnerV1.Stock, "query", default));
                var notice = (await store.Notice(task.Id, message, default))!;
                var address = notice.Address(db, reader);
                var posted = fixture.Purchase.StockCut;
                var counts = new List<long[]>();
                foreach (var reversed in new[] { false, true })
                {
                    await tx.CreateSavepointAsync("before_source");
                    counter.Keys.Clear();
                    await StockPostingSourceLedgerV1.Precollect(db, reversed ? [address, posted] : [posted, address], default);
                    await StockPostingSourceLedgerV1.Precollect(db, [reversed ? posted : address], default);
                    await StockPostingSourceLedgerV1.Precollect(db, [reversed ? address : posted], default);
                    Assert.NotEmpty(counter.Keys);
                    Assert.Equal(counter.Keys.Distinct().Count(), counter.Keys.Count);
                    counts.Add(counter.Keys.ToArray());
                    await tx.RollbackToSavepointAsync("before_source");
                    await tx.ReleaseSavepointAsync("before_source");
                }
                Assert.Equal(counts[0], counts[1]);
                await tx.CreateSavepointAsync("before_receive");
                await store.Accept(reader, notice, default);
                Assert.Null(await store.Received(message, default));
                await tx.RollbackToSavepointAsync("before_receive");
                await tx.ReleaseSavepointAsync("before_receive");
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reader.ValidateFinalAsync(default));
                await tx.CreateSavepointAsync("earlier_receive");
                await store.Accept(reader, notice, default);
                await tx.ReleaseSavepointAsync("earlier_receive");
                Assert.Null(await store.Received(message, default));
                await using (var read = await observer.Database.BeginTransactionAsync())
                {
                    Assert.Null(await second.Received(message, default));
                    await read.RollbackAsync();
                }
                await tx.RollbackAsync();
            }
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consumer(fixture).ReadAsync(task.Id, message, default));
            var earlier = await StockCommittedCutV1.Capture(observer, default);
            await Consumer(fixture).IngestAsync(task.Id, message, default);
            await using var verify = await observer.Database.BeginTransactionAsync();
            Assert.Null(await second.ReceivedTask(task.StockRoot, earlier, default));
            Assert.Equal(task.Id, await second.ReceivedTask(task.StockRoot, await StockCommittedCutV1.Capture(observer, default), default));
            await verify.RollbackAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1046_gap_recovers_original_positions_without_reactivating_a_superseded_decision()
        {
            await using var fixture = await Hundred();
            var task = fixture.Task;
            var owner = Consumer(fixture);
            var first = (await fixture.Author.DispositionAsync(task.Id, default)).LastDecision!;
            await owner.IngestAsync(task.Id, first.StockKey, default);
            var initial = await owner.ResumeAsync(task.Id, first.StockKey, default);
            var second = await Decide(fixture, await Approve(fixture, await Freeze(fixture, "DELTA",
                [new("0", "25", "HOLD")], [new("0", "25")])));
            var previous = second.Disposition!.StockKey!.Value;
            var third = await Decide(fixture, await Approve(fixture, await Freeze(fixture, "WITHDRAW",
                [new("0", "100", "PENDING")])));
            var latest = third.Disposition!.StockKey!.Value;
            Assert.Equal("GAP", (await owner.IngestAsync(task.Id, latest, default)).State);
            Assert.Null((await owner.ResumeAsync(task.Id, latest, default)).ApplicationId);
            var db = fixture.Purchase.H.Db;
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                var store = new StockIqcStoreV1(db, ScopeEnvironment);
                var notice = (await store.Notice(task.Id, previous, default))!;
                var segments = StockIqcStoreV1.Split(notice, [new(Guid.NewGuid(), task.StockRoot, 20, 100, 1, false)]);
                var affected = segments.Where(segment => segment.Quality == "HOLD" && StockRmaPostingV1.Number(segment.From) < 25).ToArray();
                Assert.Equal(20m, Total(affected.Where(segment => segment.PoolId == null)));
                Assert.Equal(5m, Total(affected.Where(segment => segment.PoolId != null)));
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Task.FromResult(StockIqcStoreV1.Split(notice,
                    [new(Guid.NewGuid(), task.StockRoot, 10, 40, 1, false), new(Guid.NewGuid(), task.StockRoot, 30, 50, 1, false)])));
                await tx.RollbackAsync();
            }
            await owner.IngestAsync(task.Id, previous, default);
            var resumed = await Consumer(fixture).RecoverAsync(task.Id, latest, default);
            Assert.Equal("APPLIED", resumed.State);
            Assert.Equal("3", resumed.Sequence);
            Assert.Equal(latest, resumed.MessageId);
            Assert.Equal("SUPERSEDED", (await owner.ReadAsync(task.Id, previous, default)).State);
            Assert.Equal(initial, await owner.ReadAsync(task.Id, first.StockKey, default));
            Assert.Equal(resumed, await owner.ResumeAsync(task.Id, latest, default));
            Assert.Equal(2, (await fixture.Author.DispositionAsync(task.Id, default)).Uses);

            static decimal Total(IEnumerable<StockIqcSliceV1> values) => values.Sum(segment =>
                StockRmaPostingV1.Number(segment.To) - StockRmaPostingV1.Number(segment.From));
        }

        private static Task<Guid> StockPool(DecisionFixture fixture)
        {
            var db = fixture.Purchase.H.Db;
            return db.Database.SqlQuery<Guid>($"""
                SELECT DISTINCT w.pool_id AS "Value" FROM cp6_stock_posting_v1.pool_writes w
                JOIN cp6_stock_posting_v1.legs l USING(tenant_id,movement_id)
                JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
                WHERE w.tenant_id={db.CurrentTenantId} AND r.root_id={fixture.Task.StockRoot}
                """).SingleAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1046_real_leaf_full_snapshot_preserves_stock_and_freezes_restricted_availability()
        {
            await using var fixture = await Hundred();
            var host = fixture.Purchase.H;
            var task = fixture.Task;
            var pool = await StockPool(fixture);
            var restrictions = new SimulatedOtherRestrictions(host, pool, task.StockRoot);
            var reads = new StockOperationsService(host.Db, fixture.Authority, null,
                new StockIqcRestrictionsV1(fixture.Author, restrictions));
            var owner = Consumer(fixture);
            var decision = (await fixture.Author.DispositionAsync(task.Id, default)).LastDecision!;
            var key = decision.StockKey;
            var before = await Counts();
            Assert.Equal("0.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            var receipt = await owner.IngestAsync(task.Id, key, default);
            Assert.Null(receipt.ApplicationId);
            Assert.Equal("RECEIVED", receipt.State);
            fixture.Commit.Aborts.Enqueue("40001");
            fixture.Commit.Aborts.Enqueue("40P01");
            fixture.Commit.Armed = true;
            var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ResumeAsync(task.Id, key, default));
            Assert.Equal("STOCK_QUALITY_OUTCOME_UNKNOWN", lost.Message);
            var applied = await Consumer(fixture).ReadAsync(task.Id, key, default);
            Assert.Equal("APPLIED", applied.State);
            Assert.NotNull(applied.ApplicationId);
            Assert.Equal(task.StockRoot, applied.RootId);
            Assert.Equal("100.00000000", applied.CurrentQuantity);
            Assert.Equal("0.00000000", applied.NoncurrentQuantity);
            Assert.Equal("40.00000000", applied.CurrentHold);
            Assert.Equal("0.00000000", applied.PhysicalDelta);
            Assert.Equal(applied, await owner.ResumeAsync(task.Id, key, default));
            Assert.Equal(applied, await owner.IngestAsync(task.Id, key, default));
            Assert.Equal(before, await Counts());
            Assert.Equal(1, (await fixture.Author.DispositionAsync(task.Id, default)).Uses);
            Assert.Equal("60.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            fixture.Evidence.ChangedDecisionAuthority = true;
            Assert.Equal("0.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            fixture.Evidence.ChangedDecisionAuthority = false;
            var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], restrictions.Use);
            var first = await reads.CaptureSourceCutAsync(request);
            Assert.Equal("60.00000000", Free(first));
            restrictions.Change("50", "70");
            Assert.Equal("50.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            Assert.Equal("50.00000000", Free(await reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid() })));
            Assert.Equal(first.Digest, (await reads.ReadSourceCutAsync(request.CutId, pool)).Digest);
            restrictions.Complete = false;
            Assert.Null((await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            restrictions.Complete = true;
            restrictions.Disclose = false;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ReadSourceCutAsync(request.CutId, pool));
            restrictions.Disclose = true;
            await Decide(fixture, await Approve(fixture, await Freeze(fixture, "WITHDRAW", [new("0", "100", "PENDING")])));
            Assert.Equal("0.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            Assert.Equal(applied, await owner.ReadAsync(task.Id, key, default));
            Assert.Equal("60.00000000", Free(await reads.ReadSourceCutAsync(request.CutId, pool)));
            Assert.Equal(before, await Counts());

            async Task<(int Pools, int Movements, decimal Quantity)> Counts() =>
                (await host.Db.Stocks.CountAsync(), await host.Db.StockTransactions.CountAsync(),
                    await host.Db.Stocks.Where(stock => stock.Id == pool).Select(stock => stock.PhysicalQty).SingleAsync());
            static string? Free(StockSourcePageV1 page) => page.Facts.Single(fact => fact.Pool != null).Pool!.Availability.FreeForNewClaim;
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1046_current_purchase_basis_controls_live_and_new_cuts_without_rewriting_history()
        {
            await using var fixture = await Hundred();
            var task = fixture.Task;
            var pool = await StockPool(fixture);
            var restrictions = new SimulatedOtherRestrictions(fixture.Purchase.H, pool, task.StockRoot);
            restrictions.Change("65", "75");
            var reads = new StockOperationsService(fixture.Purchase.H.Db, fixture.Authority, null,
                new StockIqcRestrictionsV1(fixture.Author, restrictions));
            var app = Consumer(fixture);
            var first = (await fixture.Author.DispositionAsync(task.Id, default)).LastDecision!;
            await app.IngestAsync(task.Id, first.StockKey, default);
            var applied = await app.ResumeAsync(task.Id, first.StockKey, default);
            var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], restrictions.Use);
            var frozen = await reads.CaptureSourceCutAsync(request);
            Assert.Equal("60.00000000", Availability(frozen).FreeForNewClaim);

            var professional = fixture.Purchase.Professional;
            var basis = professional.IqcEvidence!;
            var wrong = Guid.NewGuid().ToString("D");
            var checks = 0;
            professional.IqcEvidence = input =>
            {
                checks++;
                var leaf = basis(input);
                return leaf with { Mapping = leaf.Mapping with { PartKey = wrong } };
            };
            await Unproven();
            Assert.True(checks >= 2);
            Assert.Equal(frozen.Digest, (await reads.ReadSourceCutAsync(request.CutId, pool)).Digest);
            fixture.Evidence.HideDisposition = true;
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ReadSourceCutAsync(request.CutId, pool));
            Assert.Equal(404, denied.Status);
            fixture.Evidence.HideDisposition = false;
            professional.IqcEvidence = input =>
            {
                var leaf = basis(input);
                return leaf with { Mapping = leaf.Mapping with { Revision = leaf.Mapping.Revision + 1 } };
            };
            await Unproven();
            professional.IqcEvidence = input =>
            {
                var leaf = basis(input);
                var control = leaf.Population.Control with { Version = "SIM-CHANGED" };
                return leaf with { Population = leaf.Population with { Control = control },
                    Commercial = leaf.Commercial with { Control = control } };
            };
            await Unproven();
            professional.IqcEvidence = basis;
            fixture.Evidence.ChangeFinalOnce = true;
            var changed = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.AvailabilityAsync(pool));
            Assert.Equal("IQC_PROGRAM_CHANGED", changed.Message);
            Assert.Equal("60.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            Assert.Equal("60.00000000", Availability(await Capture()).FreeForNewClaim);
            Assert.Equal(applied, await app.ReadAsync(task.Id, first.StockKey, default));

            await Decide(fixture, await Approve(fixture, await Freeze(fixture, "DELTA",
                [new("0", "25", "HOLD")], [new("0", "25")])));
            var next = (await fixture.Author.DispositionAsync(task.Id, default)).LastDecision!;
            Assert.Equal("0.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            await app.IngestAsync(task.Id, next.StockKey, default);
            Assert.Equal("0.00000000", Availability(await Capture()).FreeForNewClaim);
            Assert.Equal("65.00000000", (await app.ResumeAsync(task.Id, next.StockKey, default)).CurrentHold);
            Assert.Equal("35.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            Assert.Equal("35.00000000", Availability(await Capture()).FreeForNewClaim);
            Assert.Equal(frozen.Digest, (await reads.CaptureSourceCutAsync(request)).Digest);
            Assert.Equal("60.00000000", Availability(await reads.ReadSourceCutAsync(request.CutId, pool)).FreeForNewClaim);

            Task<StockSourcePageV1> Capture() => reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid() });
            static StockAvailabilityV1 Availability(StockSourcePageV1 page) => page.Facts.Single(f => f.Pool != null).Pool!.Availability;
            async Task Unproven()
            {
                var live = await reads.AvailabilityAsync(pool);
                var captured = Availability(await Capture());
                Assert.Equal("UNKNOWN", live.Status);
                Assert.Null(live.FreeForNewClaim);
                Assert.Equal("UNKNOWN", captured.Status);
                Assert.Null(captured.FreeForNewClaim);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1046_release_use_and_current_professional_proofs_gate_live_and_new_cuts()
        {
            await using var f = await Hundred();
            var task = f.Task;
            var host = f.Purchase.H;
            var db = host.Db;
            var pool = await StockPool(f);
            var other = new SimulatedOtherRestrictions(host, pool, task.StockRoot);
            other.Change("65", "75");
            var reads = new StockOperationsService(db, f.Authority, null, new StockIqcRestrictionsV1(f.Author, other));
            var app = Consumer(f);
            var decision = (await f.Author.DispositionAsync(task.Id, default)).LastDecision!;
            await app.IngestAsync(task.Id, decision.StockKey, default);
            var applied = await app.ResumeAsync(task.Id, decision.StockKey, default);
            var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], other.Use);
            var before = await Counts();
            var frozen = await reads.CaptureSourceCutAsync(request);
            Assert.Equal("60.00000000", Availability(frozen).FreeForNewClaim);
            var professional = f.Purchase.Professional;
            var basis = professional.IqcEvidence!;
            var hits = 0;
            Func<QualityPopulationV1, QualityPopulationV1>? change = null;
            professional.IqcEvidence = input =>
            {
                Assert.Equal(System.Data.IsolationLevel.Serializable, db.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel);
                hits++;
                var leaf = basis(input);
                var p = leaf.Population.Population;
                Assert.False(p.RequiresReleaseUse);
                Assert.Null(p.Binding.DispatchId);
                return change == null ? leaf : leaf with { Population = leaf.Population with { Population = change(p) } };
            };
            Assert.Equal("60.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);

            // 独立复核反例。只改总体上的用途要求，冻结的绑定、任务、方案和决定全部保持原值。
            change = p => p with { RequiresReleaseUse = true };
            await Check("要求放行却无派发");
            change = p => p with { RequiresReleaseUse = null,
                Binding = p.Binding with { Baseline = p.Binding.Specification, TechnicalNa = null, TechnicalNaControl = null } };
            await Check("有基线且用途未知却无派发");
            change = p => p with { Membership = null };
            await Check("离散总体缺全集证明");
            f.Technical.Change = p => p with { CurrentControl = NaControl(p.Reference, 2, true) };
            await Check("技术不适用证明控制变化");
            f.Technical.Change = p => p with { Available = false };
            await Check("技术不适用证明停用");
            f.Technical.Change = p => p with { Original = p.Original with { Until = DateTimeOffset.UnixEpoch } };
            await Check("技术不适用证明过期");
            f.Technical.Change = p => p with { Original = p.Original with { Until = p.Original.Until.AddMinutes(-1) } };
            await Check("证明未覆盖策略全时窗");
            f.Technical.Change = p => p with { AuthorityOwner = "ENG" };
            await Check("签发方错配");
            f.Technical.Change = p => p with { CurrentControl = null! };
            await Check("缺少当前控制");
            f.Technical.Change = p => p with { CurrentControl = p.CurrentControl with { Version = "" } };
            await Check("控制版本为空");
            f.Technical.Change = p => p with { CurrentControl = p.CurrentControl with { Digest = null! } };
            await Check("控制摘要为空");
            var standard = f.Policy.Plan.ProfessionalTerms!;
            async Task Standard(int control, bool active) => Assert.Equal(standard,
                await PublishedQualitySource(host, "QUALITY", "QAP-STANDARD-1", f.Policy.Terms, standard.Id, control, active, "REAL"));
            await Standard(2, false);
            await Check("方案专业标准停用", () => Standard(3, true));
            professional.IqcEvidence = basis;
            Assert.Equal(applied, await app.ReadAsync(task.Id, decision.StockKey, default));
            Assert.Equal(before, await Counts());

            static StockAvailabilityV1 Availability(StockSourcePageV1 page) => page.Facts.Single(x => x.Pool != null).Pool!.Availability;
            async Task<StockAvailabilityV1> Fresh() => Availability(await reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid() }));
            async Task Check(string reason, Func<Task>? restore = null)
            {
                var start = hits;
                var live = await reads.AvailabilityAsync(pool);
                var middle = hits;
                var fresh = await Fresh();
                Assert.True(middle > start && hits > middle, reason);
                Assert.True(live is { Status: "UNKNOWN", FreeForNewClaim: null } &&
                    fresh is { Status: "UNKNOWN", FreeForNewClaim: null }, reason);
                var old = await reads.ReadSourceCutAsync(request.CutId, pool);
                Assert.Equal(frozen.Digest, old.Digest);
                Assert.Equal("60.00000000", Availability(old).FreeForNewClaim);
                change = null;
                f.Technical.Change = null;
                if (restore != null) await restore();
                Assert.Equal("60.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
                Assert.Equal("60.00000000", (await Fresh()).FreeForNewClaim);
                Assert.Equal(before, await Counts());
            }

            async Task<int[]> Counts() =>
            [
                await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.family_cuts").SingleAsync(),
                await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.family_outbox").SingleAsync(),
                await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.task_contexts").SingleAsync(),
                await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.effect_uses").SingleAsync(),
                await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_wms_iqc_v1.effect_uses").SingleAsync(),
                await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_stock_posting_v1.executions").SingleAsync(),
                await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_stock_posting_v1.outbox").SingleAsync(),
                await db.StockTransactions.CountAsync(), await db.Stocks.CountAsync()
            ];
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1046_stale_approval_wrong_leaf_revocation_and_missing_use_leave_no_effect()
        {
            var probe = new MissingUse();
            await using var fixture = await Hundred(probe);
            var task = fixture.Task;
            var owner = Consumer(fixture);
            var message = (await fixture.Author.DispositionAsync(task.Id, default)).Stock.Key!.Value;
            await Hidden(() => owner.IngestAsync(Guid.NewGuid(), message, default));
            await Hidden(() => owner.IngestAsync(task.Id, Guid.NewGuid(), default));
            var host = fixture.Purchase.H;
            await using (var other = await CreateReceiptLeaf(host.Db.Database.GetDbConnection().Database, "40", null, null, null))
            {
                Assert.NotEqual(host.Tenant, other.H.Tenant);
                await EngineeringAction(other.H, "wms-qc-inspection", "query");
                var authority = IqcAuthority(other.H);
                var foreign = new IqcInspectionOwnerV1(other.H.Db, authority, ScopeFence(other.H), other.Gr,
                    other.Inbound, null!, null);
                var consumer = new StockIqcApplicationV1(other.H.Db, authority, ScopeFence(other.H), foreign);
                await Hidden(() => consumer.IngestAsync(task.Id, message, default));
            }
            await using (var tx = await host.Db.Database.BeginTransactionAsync())
            {
                var store = new StockIqcStoreV1(host.Db, ScopeEnvironment);
                var notice = (await store.Notice(task.Id, message, default))!;
                var history = await new IqcDispositionStoreV1(host.Db, ScopeEnvironment).Read(task.Id, default);
                var wrong = task with { Context = task.Context with
                    { Mapping = task.Context.Mapping with { PartKey = Guid.NewGuid().ToString("D") } } };
                Assert.Throws<OrderPriceCorrectionException>(() =>
                    IqcQualityNoticeV1.RequireStockOriginal(host.Tenant, wrong, history.Current!, notice.Delivery));
                await tx.RollbackAsync();
            }
            await owner.IngestAsync(task.Id, message, default);
            fixture.Evidence.ChangedDecisionAuthority = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ResumeAsync(task.Id, message, default));
            fixture.Evidence.ChangedDecisionAuthority = false;
            fixture.Evidence.ChangeFinalOnce = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ResumeAsync(task.Id, message, default));
            foreach (var scenario in new[] { "NO_QAP", "NO_IQC", "SECOND_FAILED" })
            {
                probe.Scenario = scenario;
                var failure = await Record.ExceptionAsync(() => owner.ResumeAsync(task.Id, message, default));
                if (scenario == "SECOND_FAILED") Assert.IsType<IOException>(failure);
                else Assert.Equal("CONSUMER_RESULT_REQUIRED", Assert.IsType<OrderPriceCorrectionException>(failure).Message);
                probe.Scenario = null;
                Assert.Null((await owner.ReadAsync(task.Id, message, default)).ApplicationId);
                Assert.Equal(0, (await fixture.Author.DispositionAsync(task.Id, default)).Uses);
            }
            fixture.Purchase.Professional.Disclose = false;
            await Hidden(() => owner.ResumeAsync(task.Id, message, default));
            fixture.Purchase.Professional.Disclose = true;
            var oldCut = await StockCommittedCutV1.Capture(host.Db, default);
            var original = await Consumer(fixture).ResumeAsync(task.Id, message, default);
            await using (var tx = await host.Db.Database.BeginTransactionAsync())
            {
                var store = new StockIqcStoreV1(host.Db, ScopeEnvironment);
                var notice = (await store.Received(message, default))!;
                Assert.Null(await store.Result(notice, oldCut, default));
                Assert.NotNull(await store.Result(notice, await StockCommittedCutV1.Capture(host.Db, default), default));
                await tx.RollbackAsync();
            }
            fixture.Evidence.HideDisposition = true;
            await Hidden(() => owner.ReadAsync(task.Id, message, default));
            await Hidden(() => owner.ResumeAsync(task.Id, message, default));
            await Hidden(() => owner.ReadAsync(task.Id, Guid.NewGuid(), default));
            var controller = new QcInspectionController(null!);
            var denied = Assert.IsType<NotFoundObjectResult>(await controller.StockApplication(owner, task.Id, message, default));
            fixture.Evidence.HideDisposition = false;
            var absent = Assert.IsType<NotFoundObjectResult>(await controller.StockApplication(owner, task.Id, Guid.NewGuid(), default));
            Assert.Equal(404, denied.StatusCode);
            Assert.Equal(denied.StatusCode, absent.StatusCode);
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(denied.Value), JsonSerializer.SerializeToUtf8Bytes(absent.Value));
            Assert.Equal(original, await owner.ReadAsync(task.Id, message, default));

            static async Task Hidden(Func<Task> action)
            {
                var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
                Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (rejected.Status, rejected.Message));
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1046_ordinary_reservation_rechecks_exact_segments_and_withdrawal_before_notice()
        {
            await using var fixture = await Hundred();
            var host = fixture.Purchase.H;
            var db = host.Db;
            var task = fixture.Task;
            var pool = await StockPool(fixture);
            var restrictions = new SimulatedOtherRestrictions(host, pool, task.StockRoot);
            var consumer = Consumer(fixture);
            var message = (await fixture.Author.DispositionAsync(task.Id, default)).Stock.Key!.Value;
            await consumer.IngestAsync(task.Id, message, default);
            await consumer.ResumeAsync(task.Id, message, default);
            async Task<StockControlReceiptV1> Reserve(string left, string right) =>
                (await ReserveBeforeCorrection(fixture, restrictions, pool, left, right)).Grant;

            var original = fixture.Purchase.Professional.IqcEvidence!;
            fixture.Purchase.Professional.IqcEvidence = input =>
            {
                var leaf = original(input);
                return leaf with { Population = leaf.Population with
                    { Population = leaf.Population.Population with { RequiresReleaseUse = true } } };
            };
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Reserve("30", "40"));
            Assert.Equal(409, denied.Status);
            Assert.Equal("IQC_TASK_BASIS_CHANGED", denied.Message);
            fixture.Purchase.Professional.IqcEvidence = original;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Reserve("59", "61"));
            restrictions.Change("10", "12");
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Reserve("0", "20"));
            restrictions.ChangeBeforeCommit = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Reserve("30", "40"));
            restrictions.Change("45", "50");
            var (grant, guard, identity) = await ReserveBeforeCorrection(fixture, restrictions, pool, "30", "40");
            var reserved = Assert.Single(grant.Pools);
            Assert.Equal(pool, reserved.PoolId);
            var revision = long.Parse(reserved.Revision, System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(2, (await fixture.Author.DispositionAsync(task.Id, default)).Uses);
            var decision = (await fixture.Author.DispositionAsync(task.Id, default)).LastDecision!;
            var issued = await ConsumeApprovedSegment(fixture, guard, identity, grant, decision);
            Assert.Equal("SUCCEEDED", issued.Status);
            var consumed = Assert.Single(issued.Result!.PoolVersions);
            Assert.Equal(pool, consumed.PoolId);
            Assert.True(long.Parse(consumed.Revision, System.Globalization.CultureInfo.InvariantCulture) > revision);
            Assert.Equal(3, (await fixture.Author.DispositionAsync(task.Id, default)).Uses);
            await Decide(fixture, await Approve(fixture, await Freeze(fixture, split:
                [new("0", "25", "HOLD"), new("25", "60", "ACCEPTED"), new("60", "100", "PENDING")])));
            var changed = (await fixture.Author.DispositionAsync(task.Id, default)).LastDecision!;
            await consumer.IngestAsync(task.Id, changed.StockKey, default);
            var afterIssue = await consumer.ResumeAsync(task.Id, changed.StockKey, default);
            Assert.Equal("APPLIED_WITH_NONCURRENT_SUBJECTS", afterIssue.State);
            Assert.Equal(("80.00000000", "20.00000000"), (afterIssue.CurrentQuantity, afterIssue.NoncurrentQuantity));
            Assert.Equal(("5.00000000", "20.00000000"), (afterIssue.CurrentHold, afterIssue.NoncurrentHold));
            Assert.Equal(80m, await db.Stocks.AsNoTracking().Where(item => item.Id == pool).Select(item => item.PhysicalQty).SingleAsync());
            await Decide(fixture, await Approve(fixture, await Freeze(fixture, "WITHDRAW", [new("0", "100", "PENDING")])));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Reserve("25", "30"));
            Assert.Equal(10m, await db.Stocks.AsNoTracking().Where(item => item.Id == pool).Select(item => item.AllocatedQty).SingleAsync());
        }

        private static async Task<(StockControlReceiptV1 Grant, StockIqcUseV1 Guard, ReturnStockDimensionsV1 Identity)>
            ReserveBeforeCorrection(DecisionFixture fixture, SimulatedOtherRestrictions restrictions, Guid pool,
                string from, string to)
        {
            var host = fixture.Purchase.H;
            var db = host.Db;
            var task = fixture.Task;
            var owner = fixture.Authority;
            var stock = new StockMovementService(db, new WmsSequenceService(db), owner: owner);
            var guard = new StockIqcUseV1(db, ScopeFence(host), fixture.Author, restrictions);
            var dimensions = await db.Database.SqlQuery<byte[]>($"""
                SELECT original_intent AS "Value" FROM cp6_stock_posting_v1.results
                WHERE tenant_id={host.Tenant} AND terminal_id={task.StockOperation}
                """).SingleAsync();
            using var document = JsonDocument.Parse(dimensions);
            var identity = document.RootElement.GetProperty("lines")[0].GetProperty("dimensions")
                .Deserialize<ReturnStockDimensionsV1>(RmaJson)!;
            var revision = await db.Database.SqlQuery<long>($"""
                SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences WHERE tenant_id={host.Tenant} AND pool_id={pool}
                """).SingleAsync();
            return (await Reserve(from, to), guard, identity);
            async Task<StockControlReceiptV1> Reserve(string left, string right)
            {
                var command = Guid.NewGuid();
                var locator = new StockSourceCanonicalV1("SIM-RESERVATION", command.ToString("D"));
                var reference = new FulfilmentRefV1(locator.Producer, locator.ExecutionKey, "1", RmaFormalStoreV1.Digest(locator));
                var source = new ReturnStockWireSourceV1(locator.Producer, "DEMAND", locator.ExecutionKey,
                    locator.ExecutionKey, locator.ExecutionKey, "1");
                var use = new ReturnStockUseV1("RESERVE", restrictions.Use.PurposeRef, reference, null);
                var quantity = RmaRangeSetV1.Text(StockRmaPostingV1.Number(right) - StockRmaPostingV1.Number(left));
                var input = JsonSerializer.SerializeToElement(new
                {
                    reservationKey = locator.ExecutionKey, source, sourceGrantRef = reference, requestedUse = use,
                    poolId = pool, expectedPoolRevision = revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    grantedQuantity = quantity, baseUomRef = identity.BaseUomRef,
                    backing = new[] { new ReturnStockSpanV1(task.StockRoot, left, right) }, reason = "隔离采购预留"
                }, RmaJson);
                var request = new StockActionInputV1("CLAIM_CREATE", null, input);
                var business = StockQuantityActionV1.Project(request, true);
                var definition = new StockActionDefinitionV1("STK-SOURCE-ACTION-1", locator, request.WriteKind, reference,
                    new("RESERVATION_KEY", locator.ExecutionKey), business, StockPostingBusinessV1.Digest(business),
                    new("SITE", reference, reference.Digest), "AUTHORIZED");
                var provider = new SimulatedControl(definition, command, Guid.NewGuid(), reference, quantity, identity, pool, command,
                    mode: "REAL");
                return await owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, (access, token) =>
                    stock.ApplySourceActionWithinOwnerAsync(access, provider, locator, request, command, token, guard), default);
            }
        }

        private static async Task<ReturnStockResponseV1> ConsumeApprovedSegment(DecisionFixture fixture, StockIqcUseV1 guard,
            ReturnStockDimensionsV1 dimensions, StockControlReceiptV1 grant, IqcDecisionV1 decision,
            string from = "0", string to = "20")
        {
            var host = fixture.Purchase.H;
            var db = host.Db;
            var pool = await db.Stocks.AsNoTracking().SingleAsync(item => item.Id == grant.Pools[0].PoolId);
            var warehouse = await db.Warehouses.AsNoTracking().SingleAsync(item => item.WarehouseCd == pool.WarehouseCd);
            var location = await db.Locations.AsNoTracking().SingleAsync(item =>
                item.WarehouseCd == pool.WarehouseCd && item.LocationCd == pool.LocationCd);
            var provider = new SimulatedQuantitySource();
            var stock = new StockMovementService(db, new WmsSequenceService(db), owner: fixture.Authority);
            var command = Guid.NewGuid();
            var lineId = command.ToString("D");
            FulfilmentRefV1 Proof(string name) => new(provider.Producer, $"{lineId}/{name}", "1", RmaFormalStoreV1.Digest(name));
            var source = new ReturnStockWireSourceV1(provider.Producer, "APPROVED", lineId, "1", lineId, "1");
            var unit = dimensions.BaseUomRef;
            var use = new ReturnStockUseV1("CONSUME", new("PRODUCTION", "1"), null, null);
            var quantity = RmaRangeSetV1.Text(StockRmaPostingV1.Number(to) - StockRmaPostingV1.Number(from));
            var line = new
            {
                clientLineKey = lineId, inputQuantity = quantity,
                sourceUse = new ReturnStockSourceUseV1(source, Proof("allowance"), unit, null),
                sourcePlace = new ReturnStockPlaceV1("LOCATION", warehouse.Id, location.Id),
                destination = new { kind = "CONSUMED", consumptionRef = Proof("consumption") },
                spans = new[] { new ReturnStockSpanV1(fixture.Task.StockRoot, from, to) },
                reservationMode = "AUTHORIZED_FREE", claimSpends = Array.Empty<object>(), freeIssueAuthority = Proof("free")
            };
            var part = new ReturnStockPartV1(lineId, source, new(provider.Producer, lineId, use.Action), quantity, unit,
                quantity, unit, Proof("allowance"), StockPostingBusinessV1.Line(line));
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", source, use.Action, use.Action, DateTimeOffset.UnixEpoch,
                [part], Proof("approval"), new("SIMULATED-SITE", Proof("site"), Proof("site").Digest));
            var wire = JsonSerializer.SerializeToElement(new { kind = use.Action, lines = new[] { line } }, RmaJson);
            var request = new ReturnStockPlanRequestV1(source, Proof("manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
                manifest.OccurredAt, use, grant.Pools, wire, "隔离采购质量实物消费");
            var plan = new ReturnStockPlanRefV1(command, "1", RmaFormalStoreV1.Digest(request));
            provider.Plans.Add(command, new(new(host.Tenant, host.User, ScopeEnvironment, "REAL", null!), plan,
                new(provider.Producer, lineId), manifest, request, manifest.AuthorityRef,
                [new(lineId, dimensions, pool.ProductCd, pool.LotNo, pool.OwnerCd, Proof("allowance"), unit, quantity, use,
                    Proof("purpose"), IqcQualityNoticeV1.Wire(decision.Reference), "RELEASED", Proof("free"), null, [],
                    [new(warehouse.Id, location.Id, dimensions.SiteId, Proof("site"))])],
                new Dictionary<FulfilmentRefV1, StockPostingConversionV1>()));
            return await fixture.Authority.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
                (access, token) => stock.PostSourceWithinOwnerAsync(access, provider, plan, command, token, guard), default);
        }

        private sealed class SimulatedOtherRestrictions(Harness host, Guid pool, Guid root) : IStockNonQualityRestrictionsV1
        {
            internal readonly StockRequestedUseV1 Use = new("RESERVE", new("PRODUCTION", "1"), null, null);
            internal bool Complete = true;
            internal bool Disclose = true;
            internal bool ChangeBeforeCommit;
            private int revision = 1;
            private ReturnStockSpanV1[] recall = [];

            internal void Change(string from, string to)
            {
                recall = [new(root, from, to)];
                revision++;
            }

            private bool Owns(CP6Context db, OperationsAccessV1 reader) =>
                ReferenceEquals(db, host.Db) && reader.OwnsContext(db) && db.CurrentTenantId == host.Tenant &&
                reader.ActorId == host.User && db.Database.CurrentTransaction != null;

            public Task<bool> CanUseAsync(CP6Context db, OperationsAccessV1 reader, StockRequestedUseV1 use, Guid[] pools,
                CancellationToken ct) => Task.FromResult(Owns(db, reader) && use.Action is "RESERVE" or "CONSUME" &&
                    use with { Action = "RESERVE", DemandRef = null } == Use &&
                    (use.DemandRef == null || use.DemandRef.Owner == "SIM-RESERVATION") && pools.SequenceEqual([pool]));

            public Task<bool> CanDiscloseAsync(CP6Context db, OperationsAccessV1 reader, StockNativeSourceHeadV1 source,
                CancellationToken ct) => Task.FromResult(Owns(db, reader) && Disclose && source.NativeRef.Owner == "SIM-STOCK-CONTROLS");

            public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 reader,
                StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
            {
                if (!Owns(db, reader) || question.PoolId != pool || question.Action is not ("RESERVE" or "CONSUME") ||
                    question.Purpose != Use.PurposeRef.Id) return Task.FromResult<StockRestrictionCoverageV1[]>([]);
                var version = revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var facts = Enum.GetValues<StockRestrictionKindV1>()
                    .Where(kind => kind != StockRestrictionKindV1.Quality && (Complete || kind != StockRestrictionKindV1.Recall))
                    .Select(kind =>
                    {
                        ReturnStockSpanV1[] ranges = kind == StockRestrictionKindV1.Recall ? recall : [];
                        var identity = $"{pool:D}/{kind}";
                        var digest = IqcEvidenceV1.Digest(new { host.Tenant, identity, version, question, ranges, complete = true });
                        var proof = new FulfilmentRefV1("SIM-STOCK-CONTROLS", identity, version, digest);
                        return new StockRestrictionCoverageV1(kind, question, cut, proof, ranges,
                            new(proof, "SIM-CONTROLS/1", "SIM-RESTRICTION/1", identity, version));
                    }).ToArray();
                if (ChangeBeforeCommit)
                {
                    ChangeBeforeCommit = false;
                    Change("30", "40");
                }
                return Task.FromResult(facts);
            }
        }
    }
}
