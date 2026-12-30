using System.Data.Common;
using System.Threading.Channels;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [Fact]
        public void Wp0707_Z2_host_registers_one_resume_worker()
        {
            var services = new ServiceCollection();
            GoodsReceiptProviderV1.Register(services);
            Assert.Single(services, s => s.ServiceType == typeof(IHostedService) &&
                s.ImplementationType == typeof(GoodsReceiptResumeWorkerV1));
        }

        // 只让接收方的读取连接暂时看不到已提交事件，签发、批准和原始信封完全走实际流程。
        private sealed class ReceiptVisibility : DbCommandInterceptor
        {
            internal string? HiddenFact;
            internal bool ExpireLease;
            internal int LeaseChecks;
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (HiddenFact is "VOID" or "RECEIVED" &&
                    command.CommandText.Contains("FROM cp6_pur_gr_v1.committed_facts(", StringComparison.Ordinal))
                    command.CommandText = command.CommandText.Replace("ORDER BY revision",
                        HiddenFact == "VOID" ? "WHERE kind <> 'VOID' ORDER BY revision" :
                        "WHERE kind <> 'RECEIVED' ORDER BY revision", StringComparison.Ordinal);
                if (command.CommandText.Contains("cp6_pur_gr_v1.acceptance_claims", StringComparison.Ordinal) &&
                    command.CommandText.Contains("AND expires_at>clock_timestamp()", StringComparison.Ordinal))
                {
                    LeaseChecks++;
                    if (ExpireLease && LeaseChecks == 2)
                        command.CommandText = command.CommandText.Replace("expires_at>clock_timestamp()",
                            "expires_at>clock_timestamp()+interval '6 minutes'", StringComparison.Ordinal);
                }
                return ValueTask.FromResult(result);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z2_scope_wait_expiry_and_lost_resume_reply_use_the_original_number()
        {
            var probe = new ReceiptVisibility();
            var command = new AcceptanceGap.RecordProbe();
            await using var f = await CycleSource(null, probe, command);
            await EnableCommercial(f);
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            var next = await SignStockCycle(f, P80);
            var notice = await GrNotice(next);
            await gr.IngestAsync(await GrNotice(f), default);
            probe.HiddenFact = "VOID";
            var pending = await gr.IngestEnvelopeAsync(notice.Envelope, default);
            Assert.Equal("PENDING_SCOPE", pending.State);
            Assert.Null((await gr.ResumeAsync(id, default)).ApplicationId);
            probe.HiddenFact = null;
            var view = await gr.ReadAsync(id, default);
            Assert.Equal("READY", view.Commercial);
            var claim = await gr.ClaimAsync(id, default);
            probe.ExpireLease = true;
            Assert.Equal("GR_LEASE_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gr.ResumeClaimAsync(claim, view, default))).Message);
            Assert.Equal(2, probe.LeaseChecks);
            Assert.Equal(0, await AcceptanceCommands(f));
            Assert.Null((await gr.ReadAsync(id, default)).ApplicationId);
            probe.ExpireLease = false;
            command.Next = () => f.Commit.Armed = true;
            var applied = await gr.ResumeAsync(id, default);
            Assert.False(f.Commit.Armed);
            Assert.Equal("70.000000", applied.PoAccepted);
            var original = GoodsReceiptWireV1.StableId(new { ReceiptId = id, view.ScopeTag, view.Heads });
            Assert.Equal(applied.ApplicationId, (await gr.QueryAsync(id, original, default)).ApplicationId);
            Assert.Equal(1, await AcceptanceCommands(f));
            Assert.Equal(pending, await gr.IngestAsync(notice, default));
            Assert.Equal("APPLIED", (await gr.IngressAsync(notice.MessageId, default)).State);
        }

        private sealed class ResumeLog : ILogger<GoodsReceiptResumeWorkerV1>
        {
            internal Action? AfterStartup;
            internal readonly Channel<string> Events = Channel.CreateUnbounded<string>();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var message = formatter(state, exception);
                if (message.Contains("启动", StringComparison.Ordinal) && message.Contains("批次结束", StringComparison.Ordinal))
                    AfterStartup?.Invoke();
                Events.Writer.TryWrite(message);
            }

            internal async Task<string[]> Batch(string trigger)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(200));
                var items = new List<string>();
                while (true)
                {
                    var message = await Events.Reader.ReadAsync(timeout.Token);
                    items.Add(message);
                    if (message.Contains("批次结束", StringComparison.Ordinal))
                    {
                        Assert.Contains(trigger, message);
                        return items.ToArray();
                    }
                }
            }
        }

        private sealed class ResumeTime : TimeProvider
        {
            private readonly TaskCompletionSource<(TimerCallback Callback, object? State)> tick =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            private long offset;
            internal void Advance(long seconds) => Interlocked.Add(ref offset, seconds);
            public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Interlocked.Read(ref offset));
            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
            {
                Assert.Equal(TimeSpan.FromSeconds(30), due);
                Assert.Equal(due, period);
                tick.TrySetResult((callback, state));
                return TimeProvider.System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            internal async Task Tick()
            {
                var timer = await tick.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Interlocked.Add(ref offset, 30);
                timer.Callback(timer.State);
            }
        }

        private static async Task<GrResumeTargetV1> Target(DecisionFixture f)
        {
            var h = f.Purchase.H;
            var legal = await h.Db.Database.SqlQuery<string>($"""
                SELECT o.legal AS "Value" FROM cp6_po_v1.orders o JOIN cp6_pur_gr_v1.receipts r
                  ON r.tenant_id=o.tenant_id AND r.po_id=o.id WHERE r.tenant_id={h.Tenant} AND r.id={f.Task.Receipt}
                """).SingleAsync();
            return new(h.Tenant, ScopeEnvironment, legal, h.User);
        }

        private ServiceProvider WorkerHost(DecisionFixture f, GrResumeTargetV1[] targets, params IInterceptor[] probes)
        {
            var services = new ServiceCollection();
            services.AddSingleton<TimeProvider, ResumeTime>();
            services.AddSingleton<ILogger<GoodsReceiptResumeWorkerV1>, ResumeLog>();
            services.AddScoped<ITenantContext, TenantContext>();
            services.AddScoped(sp => server.ContextForDatabase(f.Purchase.H.Db.Database.GetDbConnection().Database,
                sp.GetRequiredService<ITenantContext>(), interceptors: probes));
            services.Configure<GrResumeOptionsV1>(o => { o.Enabled = true; o.Targets = targets; });
            GoodsReceiptProviderV1.Register(services);
            services.AddScoped(sp => AcceptancePeer(f, sp.GetRequiredService<CP6Context>(),
                worker: sp.GetRequiredService<GrResumeIdentityV1>()).Owner);
            return services.BuildServiceProvider();
        }

        private static GoodsReceiptResumeWorkerV1 Worker(ServiceProvider host) =>
            Assert.IsType<GoodsReceiptResumeWorkerV1>(host.GetRequiredService<IHostedService>());

        private static ResumeLog LogFor(ServiceProvider host) =>
            Assert.IsType<ResumeLog>(host.GetRequiredService<ILogger<GoodsReceiptResumeWorkerV1>>());

        private static async Task<(int Claims, int Applications, int Projections, int Commands)> Effects(DecisionFixture f)
        {
            var db = f.Purchase.H.Db;
            var id = f.Task.Receipt;
            var rows = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_pur_gr_v1.acceptance_claims WHERE receipt_id={id}
                UNION ALL SELECT count(*)::int FROM cp6_pur_gr_v1.acceptance_applications WHERE receipt_id={id}
                UNION ALL SELECT count(*)::int FROM cp6_po_v1.acceptance_snapshots WHERE receipt_id={id}
                """).ToArrayAsync();
            return (rows[0], rows[1], rows[2], await AcceptanceCommands(f));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z2_missing_source_startup_periodic_gap_repair_and_denied_targets()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Receipt;
            var gr = Acceptance(f);
            var old = await GrNotice(f);
            await Decide(f, await Approve(f, await Freeze(f, "DELTA",
                [new("0", "25", "HOLD")], [new("0", "25")])));
            var head = await GrNotice(f);
            var probe = new ReceiptVisibility { HiddenFact = "RECEIVED" };
            await using var db = PeerContext(f, probe);
            var delayed = AcceptancePeer(f, db).Owner;
            Assert.Equal("PENDING_SCOPE", (await delayed.IngestAsync(head, default)).State);
            var target = await Target(f);

            async Task Denied(params GrResumeTargetV1[] configured)
            {
                await using var instance = WorkerHost(f, configured);
                await Worker(instance).ScanAsync(null, default);
                Assert.Equal((0, 0, 0, 0), await Effects(f));
                Assert.Equal(1, await InboxCount(f));
                Assert.True(LogFor(instance).Events.Reader.TryRead(out _));
            }

            await Denied();
            await Denied(target with { SubjectId = Guid.Empty }, target with { TenantId = Guid.NewGuid() },
                target with { EnvironmentId = Guid.NewGuid() }, target with { Legal = "OTHER" });
            await Denied(target with { SubjectId = Guid.NewGuid() });
            var menu = f.Purchase.H.Db.Sys_Menus.Where(m => m.MenuKey == "pur-gr");
            Assert.Equal(1, await menu.ExecuteUpdateAsync(set => set.SetProperty(m => m.Enable, false)));
            await Denied(target);
            Assert.Equal(1, await menu.ExecuteUpdateAsync(set => set.SetProperty(m => m.Enable, true)));
            await TaskScope(f, 4);
            await Denied(target);
            await TaskScope(f, 5);
            await using var host = WorkerHost(f, [target], probe);
            var worker = Worker(host);
            await worker.StartAsync(default);
            try
            {
                await LogFor(host).Batch("启动");
                Assert.Equal((0, 0, 0, 0), await Effects(f));
                probe.HiddenFact = null;
                Assert.Equal("GAP", (await gr.ReadAsync(id, default)).Commercial);
                await Assert.IsType<ResumeTime>(host.GetRequiredService<TimeProvider>()).Tick();
                await LogFor(host).Batch("周期");
                Assert.Equal("65.000000", (await gr.ReadAsync(id, default)).PoAccepted);
                Assert.Equal("SUPERSEDED", (await gr.IngressAsync(old.MessageId, default)).State);
                Assert.Equal("APPLIED", (await gr.IngressAsync(head.MessageId, default)).State);
                Assert.Equal(2, await InboxCount(f));
                Assert.Equal((1, 1, 1, 1), await Effects(f));
                var rebound = head with { MessageId = Guid.NewGuid(), Envelope = old.Envelope };
                Assert.Equal("CONFLICT", (await gr.IngestAsync(rebound, default)).State);
                Assert.Equal("CONFLICT", (await gr.ReadAsync(id, default)).Commercial);
            }
            finally { await worker.StopAsync(default); }
        }

        private static Task<int> InboxCount(DecisionFixture f) =>
            f.Purchase.H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_pur_gr_v1.quality_inbox WHERE receipt_id={f.Task.Receipt}
                """).SingleAsync();

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z2_committed_scope_wakes_the_original_slot_after_the_notice_arrives_first()
        {
            await using var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90, [], currentMove: true));
            await EnableCommercial(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","90","ACCEPTED"),new("90","100","REJECTED")])));
            var id = f.Task.Receipt;
            var target = await Target(f);
            var delay = new ReceiptVisibility { HiddenFact = "VOID" };
            await using var host = WorkerHost(f, [target], delay);
            var signals = host.GetRequiredService<GrResumeSignalsV1>();
            f.Purchase.Gr.ResumeSignals = signals;
            var old = await GrNotice(f);
            await ApplyLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            var next = await SignStockCycle(f, P80);
            var notice = await GrNotice(next);
            var gr = Acceptance(f);
            await using var db = PeerContext(f, delay);
            var delayed = AcceptancePeer(f, db).Owner;
            Assert.Equal("PENDING_SCOPE", (await delayed.IngestEnvelopeAsync(notice.Envelope, default)).State);
            Assert.Equal(1, await InboxCount(f));
            var worker = Worker(host);
            var log = LogFor(host);
            log.AfterStartup = () => delay.HiddenFact = null;
            await worker.StartAsync(default);
            try
            {
                await log.Batch("启动");
                await log.Batch("唤醒");
                var applied = await gr.ReadAsync(id, default);
                Assert.Equal(("2", "70.000000"), (applied.ProjectedScope, applied.PoAccepted));
                Assert.Equal("APPLIED", (await gr.IngressAsync(notice.MessageId, default)).State);
                Assert.Equal("PENDING_SCOPE", (await gr.IngestAsync(notice, default)).State);
                await gr.IngestAsync(old, default);
                Assert.Equal("SUPERSEDED", (await gr.IngressAsync(old.MessageId, default)).State);
                Assert.Equal(2, await InboxCount(f));
                Assert.Equal("CONFLICT", (await gr.IngestAsync(notice with
                    { MessageId = Guid.NewGuid(), Envelope = old.Envelope }, default)).State);
                Assert.Equal((1, 1, 1, 1), await Effects(f));
            }
            finally { await worker.StopAsync(default); }
        }

        private sealed class BadCandidate : DbCommandInterceptor
        {
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (command.CommandText.Contains("/* GR_RESUME_BATCH */", StringComparison.Ordinal))
                    command.CommandText = "SELECT '00000000-0000-0000-0000-000000000001'::uuid AS \"Id\", 1::bigint AS \"Events\" UNION ALL (" +
                        command.CommandText + ")";
                return ValueTask.FromResult(result);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z2_bad_item_backoff_two_instances_manual_first_and_old_epoch()
        {
            await using var f = await CycleSource();
            await EnableCommercial(f);
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            var next = await SignStockCycle(f, P80);
            await gr.IngestAsync(await GrNotice(f), default);
            await gr.IngestAsync(await GrNotice(next), default);
            var ready = await gr.ReadAsync(id, default);
            var stale = await gr.ClaimAsync(id, default);
            var target = await Target(f);
            var first = new AcceptanceGap();
            var second = new AcceptanceGap();
            await using var one = WorkerHost(f, [target], first, new BadCandidate());
            await using var two = WorkerHost(f, [target], second);
            var request = Guid.NewGuid();
            var intent = new GrApplyV1(ready.Heads);
            var manual = new AcceptanceGap();
            await using var peer = PeerContext(f, manual);
            first.BeforeWrite = () => Worker(two).ScanAsync(null, default);
            second.BeforeWrite = () => AcceptancePeer(f, peer).Owner.ResumeAsync(id, default);
            manual.BeforeWrite = async () =>
            {
                f.Commit.Armed = true;
                Assert.Equal("GR_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    gr.ApplyAsync(id, request, ready.Tag, intent, default))).Message);
            };
            await Worker(one).ScanAsync(null, default);
            Assert.Null(first.BeforeWrite);
            Assert.Null(second.BeforeWrite);
            Assert.Null(manual.BeforeWrite);
            var saved = await gr.QueryAsync(id, request, default);
            Assert.Equal(saved.ApplicationId, (await gr.ReadAsync(id, default)).ApplicationId);
            Assert.Equal((4, 1, 1, 2), await Effects(f));
            var report = await LogFor(one).Batch("启动");
            Assert.Contains(report, line => line.Contains("单条失败", StringComparison.Ordinal));
            await Worker(one).ScanAsync(null, default);
            Assert.Contains(await LogFor(one).Batch("启动"), line => line.Contains("退避", StringComparison.Ordinal));
            Assert.Equal(saved.ApplicationId, (await gr.ResumeClaimAsync(stale, ready, default)).ApplicationId);
            Assert.Equal((4, 1, 1, 2), await Effects(f));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z2_correction_wins_after_claim_and_before_apply()
        {
            await using var f = await CycleSource();
            await EnableCommercial(f);
            var id = f.Task.Receipt;
            var gr = Acceptance(f);
            var next = await SignStockCycle(f, P80);
            await gr.IngestAsync(await GrNotice(f), default);
            await gr.IngestAsync(await GrNotice(next), default);
            var earlier = await gr.ReadAsync(id, default);
            var stale = await gr.ClaimAsync(id, default);
            var gap = new AcceptanceGap();
            gap.BeforeWrite = async () =>
            {
                Assert.Equal("GR_LEASE_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    gr.ResumeClaimAsync(stale, earlier, default))).Message);
                await ApplyLeafVoid(f, 2, [new("0","20"),new("40","50"),new("55","100")],
                    [new("20","40"),new("50","55")]);
            };
            await using var host = WorkerHost(f, [await Target(f)], gap);
            await Worker(host).ScanAsync(null, default);
            Assert.Null(gap.BeforeWrite);
            Assert.Equal((2, 0, 0, 0), await Effects(f));
            Assert.Equal("3", (await gr.ReadAsync(id, default)).RequiredScope);
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gr.ApplyAsync(id, Guid.NewGuid(), earlier.Tag, new(earlier.Heads), default))).Status);
            Assert.Equal((2, 0, 0, 0), await Effects(f));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z2_startup_wins_before_manual_apply_and_another_correction()
        {
            var gap = new AcceptanceGap();
            await using var f = await CycleSource(null, gap);
            await EnableCommercial(f);
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            await gr.IngestAsync(await GrNotice(f), default);
            await gr.IngestAsync(await GrNotice(await SignStockCycle(f, P80)), default);
            var ready = await gr.ReadAsync(id, default);
            var lost = new IqcLostCommitReply();
            var command = new AcceptanceGap.RecordProbe { Next = () => lost.Armed = true };
            await using var host = WorkerHost(f, [await Target(f)], command, lost);
            var worker = Worker(host);
            gap.BeforeWrite = async () =>
            {
                await worker.StartAsync(default);
                await LogFor(host).Batch("启动");
                Assert.Null(command.Next);
                Assert.False(lost.Armed);
                Assert.Equal((1, 1, 1, 1), await Effects(f));
            };
            try
            {
                var manual = await gr.ApplyAsync(id, Guid.NewGuid(), ready.Tag, new(ready.Heads), default);
                Assert.Null(gap.BeforeWrite);
                var original = GoodsReceiptWireV1.StableId(new { ReceiptId = id, ready.ScopeTag, ready.Heads });
                var saved = await gr.QueryAsync(id, original, default);
                Assert.Equal(saved.ApplicationId, manual.ApplicationId);
                Assert.Equal((1, 1, 1, 2), await Effects(f));
                f.Purchase.Gr.ResumeSignals = host.GetRequiredService<GrResumeSignalsV1>();
                await ApplyLeafVoid(f, 2, [new("0","20"),new("40","50"),new("55","100")],
                    [new("20","40"),new("50","55")]);
                await LogFor(host).Batch("唤醒");
                Assert.Null((await gr.ReadAsync(id, default)).ApplicationId);
                Assert.Equal(saved, await gr.QueryAsync(id, original, default));
                Assert.Equal((1, 1, 1, 2), await Effects(f));
            }
            finally { await worker.StopAsync(default); }
        }

        private sealed class BeforeReceiptSnapshot : DbTransactionInterceptor
        {
            internal Func<Task>? Next;
            public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
                TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
            {
                if (eventData.IsolationLevel == System.Data.IsolationLevel.Serializable && Next is { } action)
                {
                    Next = null;
                    await action();
                }
                return result;
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z2_predecessor_wakes_worker_inside_manual_resume_apply_and_correction()
        {
            var correction = new BeforeReceiptSnapshot();
            await using var f = await CycleSource(null, correction);
            await EnableCommercial(f);
            var id = f.Task.Receipt;
            var gr = Acceptance(f);
            var next = await SignStockCycle(f, P80);
            var head = await GrNotice(next);
            var wake = new BeforeReceiptSnapshot();
            await using var host = WorkerHost(f, [await Target(f)], wake);
            var worker = Worker(host);
            await worker.StartAsync(default);
            var allowWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await LogFor(host).Batch("启动");
                Assert.Equal("GAP", (await gr.IngestAsync(head, default)).State);
                var receipt = await f.Purchase.Gr.ReadReceiptAsync(id, default);
                var reference = IssueLeafVoid(f, 2, [new("0","20"),new("40","50"),new("55","100")],
                    [new("20","40"),new("50","55")]);
                var manual = new AcceptanceGap();
                var apply = new AcceptanceGap();
                await using var resumeDb = PeerContext(f, manual);
                await using var applyDb = PeerContext(f, apply);
                var resume = AcceptancePeer(f, resumeDb, signals: host.GetRequiredService<GrResumeSignalsV1>()).Owner;
                var operatorGr = AcceptancePeer(f, applyDb).Owner;
                var request = Guid.NewGuid();
                // 更正已发起。人工续办补入前驱后，等人工申请也完成预读，再放行被前驱唤起的后台。
                // 四条连接的暂停点都在取下一笔事务的锁之前。
                wake.Next = () => allowWorker.Task.WaitAsync(TimeSpan.FromSeconds(120));
                apply.BeforeWrite = async () =>
                {
                    allowWorker.SetResult();
                    await LogFor(host).Batch("唤醒");
                    Assert.Null(wake.Next);
                };
                manual.BeforeWrite = async () =>
                {
                    var ready = await operatorGr.ReadAsync(id, default);
                    Assert.Equal("READY", ready.Commercial);
                    await operatorGr.ApplyAsync(id, request, ready.Tag, new(ready.Heads), default);
                };
                correction.Next = async () =>
                {
                    var result = await resume.ResumeAsync(id, default);
                    Assert.Equal("70.000000", result.PoAccepted);
                    Assert.Equal(result.ApplicationId, (await operatorGr.QueryAsync(id, request, default)).ApplicationId);
                };
                await f.Purchase.Gr.ApplyVoidAsync(Guid.NewGuid(), id, receipt.ScopeTag, new(reference), default);
                Assert.Null(correction.Next);
                Assert.Null(manual.BeforeWrite);
                Assert.Null(apply.BeforeWrite);
                Assert.Equal((2, 1, 1, 2), await Effects(f));
                Assert.Equal(2, await InboxCount(f));
                var current = await gr.ReadAsync(id, default);
                Assert.Equal("3", current.RequiredScope);
                Assert.Null(current.ApplicationId);
                Assert.Equal((await gr.FactAsync(id, 1, default)).Id, (await gr.QueryAsync(id, request, default)).ApplicationId);
            }
            finally
            {
                allowWorker.TrySetResult();
                await worker.StopAsync(default);
            }
        }
    }
}
