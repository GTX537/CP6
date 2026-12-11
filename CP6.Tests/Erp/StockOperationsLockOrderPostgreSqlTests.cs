using System.Data;
using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Erp;
using CP6.Entity.DomainModels.Wms;
using CP6.Entity.DTOs.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit.Abstractions;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [Collection("TenantManagementPostgres")]
        public sealed class StockOperationsLockOrderPostgreSqlTests(TenantManagementPostgresFixture server, ITestOutputHelper output)
        {
            private readonly PurchaseReceiptAdmissionPostgreSqlTests fixtures = new(server, output);

            [TenantManagementPostgresTheory]
            [InlineData(false, false, false)]
            [InlineData(false, true, false)]
            [InlineData(true, false, false)]
            [InlineData(true, true, false)]
            [InlineData(false, true, true)]
            public async Task Public_purchase_write_and_scoped_stock_precollection_queue_before_business_locks(
                bool post, bool stockFirst, bool distinct)
            {
                var writeTrace = new LockTrace();
                await using var purchase = await fixtures.CreatePurchase(false, writeTrace);
                await using var other = distinct ? await fixtures.CreatePurchase(false) : null;
                var stock = other ?? purchase;
                var receipt = purchase.Receipt;
                if (distinct)
                {
                    Assert.NotEqual(purchase.H.Tenant, stock.H.Tenant);
                    Assert.NotEqual(receipt.PoId, stock.Receipt.PoId);
                }
                if (post)
                    Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit,
                        receipt.ScopeTag, default)).Status);

                await using var peer = server.Context(new TenantContext { CurrentTenantId = stock.H.Tenant });
                await using var observer = new NpgsqlConnection(purchase.H.Db.Database.GetConnectionString()!);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var ct = deadline.Token;
                await observer.OpenAsync(ct);
                var writerPid = await OpenBackend(purchase.H.Db, ct);
                var stockPid = await OpenBackend(peer, ct);
                Assert.NotEqual(writerPid, stockPid);
                var fence = ScopeFence(stock.H with { Db = peer });
                writeTrace.Active = true;
                writeTrace.PauseAtAuthority = stockFirst ? (post ? 1 : 2) : null;
                writeTrace.PauseAtRequest = true;
                var write = post
                    ? purchase.Inbound.PostPurchaseAsync(receipt.Id, purchase.Permit, ct)
                    : purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit, receipt.ScopeTag, ct);

                try
                {
                    if (stockFirst)
                        await AwaitStage(writeTrace.AtAuthority.Task, write, ct);
                    else
                        await AwaitStage(writeTrace.AtRequest.Task, write, ct);
                    await AssertCommittedCall(observer, purchase.H.Tenant, receipt.Id, ct);

                    await using var tx = await peer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                    var acquire = fence.AcquireAsync(ct);
                    if (!stockFirst)
                    {
                        await AssertIamWait(observer, stockPid, writerPid, acquire, ct);
                        await AssertWriteStage(observer, writeTrace, writerPid, post, purchase.H.Tenant, ct);
                        writeTrace.ResumeRequest.TrySetResult();
                    }

                    var lease = await acquire;
                    await StockPostingSourceLedgerV1.Precollect(peer, [stock.StockCut], ct);
                    var stockLocks = await AdvisoryLocks(observer, stockPid, ct);
                    Assert.NotEmpty(stockLocks);
                    var stockGate = await StockGate(observer, stockPid, ct);
                    if (stockFirst)
                    {
                        writeTrace.ResumeAuthority.TrySetResult();
                        await AssertIamWait(observer, writerPid, stockPid, write, ct);
                    }
                    await fence.ValidateAsync(lease, ct);
                    await tx.CommitAsync(ct);

                    if (stockFirst)
                    {
                        await AwaitStage(writeTrace.AtRequest.Task, write, ct);
                        await AssertWriteStage(observer, writeTrace, writerPid, post, purchase.H.Tenant, ct);
                        writeTrace.ResumeRequest.TrySetResult();
                    }

                    var original = await write;
                    Assert.Equal(post ? "POSTED" : "READY", original.Status);
                    if (post)
                    {
                        Assert.Equal("SUCCEEDED", original.StockResult?.Status);
                        Assert.False(string.IsNullOrWhiteSpace(original.ReceiptNo));
                    }
                    var recovered = await purchase.Inbound.QueryPurchaseAsync(receipt.Id, purchase.Permit, ct);
                    // 准备返回 READY，原键查询对只有计划的请求仍返回 UNKNOWN。
                    Assert.Equal(post ? "POSTED" : "UNKNOWN", recovered.Status);
                    Assert.Equal(original.RequestRef, recovered.RequestRef);
                    Assert.Equal(original.StockPlanRef, recovered.StockPlanRef);
                    Assert.NotNull(recovered.StockPlanRef);
                    Assert.Equal(original.StockResult?.OperationId, recovered.StockResult?.OperationId);
                    var writerStockLocks = writeTrace.StockAddresses.Order().ToArray();
                    if (distinct)
                        Assert.Empty(stockLocks.Intersect(writerStockLocks));
                    else
                        Assert.Equal(stockLocks, writerStockLocks);
                    Assert.Equal(stockGate, writeTrace.StockRelation);
                    Assert.Empty(await AdvisoryLocks(observer, writerPid, ct));
                    Assert.Empty(await AdvisoryLocks(observer, stockPid, ct));
                    output.WriteLine($"事务完成 {writerPid}={original.Status}，{stockPid}=COMMITTED，40001={writeTrace.SerializationFailures}。");
                    output.WriteLine($"同一 Stock 关系 OID={stockGate}；{(distinct ? "异采购及租户根" : "同采购根")}；" +
                        $"Stock 地址=[{string.Join(',', stockLocks)}]，采购地址=[{string.Join(',', writerStockLocks)}]。");
                }
                finally
                {
                    writeTrace.ResumeAuthority.TrySetResult();
                    writeTrace.ResumeRequest.TrySetResult();
                    await deadline.CancelAsync();
                    if (!write.IsCompleted) await Task.WhenAny(write, Task.Delay(TimeSpan.FromSeconds(5)));
                }
            }

            [CurrentPermissionPostgresFact]
            public async Task Stock_and_inbound_roots_reuse_physical_locks_and_reacquire_after_savepoint()
            {
                var trace = new LockTrace();
                await using var purchase = await fixtures.CreatePurchase(false, trace);
                var receipt = purchase.Receipt;
                Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit,
                    receipt.ScopeTag, default)).Status);
                Assert.Equal("POSTED", (await purchase.Inbound.PostPurchaseAsync(receipt.Id, purchase.Permit, default)).Status);

                var db = purchase.H.Db;
                var (authority, _, gr) = Owners(purchase.H, db, purchase.Catalog, purchase.Professional);
                var fence = ScopeFence(purchase.H);
                var store = new InboundReceiptStoreV1(db);
                await using var observer = new NpgsqlConnection(db.Database.GetConnectionString()!);
                await observer.OpenAsync();
                var pid = await OpenBackend(db, default);
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var lease = await fence.AcquireAsync();
                var reader = await Reader(authority, db);
                var admission = await gr.HoldReceiptForAdmissionAsync(reader, fence, lease, receipt.Id, default);
                var request = Assert.IsType<InboundRequestRowV1>(await store.ByPurchase(receipt.Id, default));
                var physicalPrefix = await AdvisoryLocks(observer, pid, default);

                trace.Active = true;
                await tx.CreateSavepointAsync("before_stock_and_in");
                Assert.Equal("POSTED", (await purchase.Inbound.HoldPostedPurchaseForAdmissionAsync(reader, gr, admission, default)).Status);
                var addresses = trace.StockAddresses.ToArray();
                Assert.NotEmpty(addresses);
                Assert.Equal(addresses.Length, addresses.Distinct().Count());
                var source = Assert.Single(trace.SourceKeys);
                Assert.Equal(request.Id, Assert.Single(trace.RequestIds));
                Assert.Equal(1, trace.StockRelationRequests);
                var stockGate = await StockGate(observer, pid, default);
                await AssertInboundRowsLocked(observer, purchase.H.Tenant, source, request.Id, default);

                // 第二个参加者重复触达已规划的物理根。
                await StockPostingSourceLedgerV1.Precollect(db, [purchase.StockCut], default);
                var secondStore = new InboundReceiptStoreV1(db);
                await secondStore.HoldSources([source], default);
                await secondStore.HoldRequest(request.Id, default);
                Assert.Equal(addresses, trace.StockAddresses);
                Assert.Single(trace.SourceKeys);
                Assert.Single(trace.RequestIds);
                Assert.Equal(1, trace.StockRelationRequests);
                await tx.RollbackToSavepointAsync("before_stock_and_in");
                Assert.Equal(physicalPrefix, await AdvisoryLocks(observer, pid, default));
                await AssertInboundRowsLocked(observer, purchase.H.Tenant, source, request.Id, default, locked: false);

                Assert.Equal("POSTED", (await purchase.Inbound.HoldPostedPurchaseForAdmissionAsync(reader, gr, admission, default)).Status);
                Assert.Equal(addresses.Concat(addresses), trace.StockAddresses);
                Assert.Equal(new[] { source, source }, trace.SourceKeys);
                Assert.Equal(new[] { request.Id, request.Id }, trace.RequestIds);
                Assert.Equal(2, trace.StockRelationRequests);
                Assert.DoesNotContain("运营关系门", trace.Stages);
                Assert.Equal(stockGate, await StockGate(observer, pid, default));
                await AssertInboundRowsLocked(observer, purchase.H.Tenant, source, request.Id, default);
                await reader.ValidateFinalAsync(default);
                await fence.ValidateAsync(lease);
                await tx.CommitAsync();
                output.WriteLine($"H3 PG {pid} 同一 Stock OID={stockGate}，advisory=[{string.Join(',', addresses)}]；" +
                    "业务锁 SQL 首次各一条，二次触达无新增，回滚保存点后各重取一次。");
            }

            [CurrentPermissionPostgresFact]
            public async Task Inbound_committed_cut_excludes_staged_facts_and_later_commits()
            {
                await using var purchase = await fixtures.CreatePurchase(false);
                var stock = new InboundReceiptStoreV1(purchase.H.Db);
                await using var peer = server.Context(new TenantContext { CurrentTenantId = purchase.H.Tenant });
                var observed = new InboundReceiptStoreV1(peer);
                var id = Guid.NewGuid();
                var request = new InboundRequestRowV1(id, ScopeEnvironment, purchase.H.User, Guid.NewGuid(), "PRODUCTION",
                    null, "{}"u8.ToArray(), new string('a', 64));
                var fence = ScopeFence(purchase.H);
                await using (var create = await purchase.H.Db.Database.BeginTransactionAsync())
                {
                    var lease = await fence.AcquireAsync();
                    Assert.True(await stock.Insert(request, default));
                    await fence.ValidateAsync(lease);
                    await create.CommitAsync();
                }

                var writer = await OpenBackend(purchase.H.Db, default);
                var reader = await OpenBackend(peer, default);
                Assert.NotEqual(writer, reader);
                await using var write = await purchase.H.Db.Database.BeginTransactionAsync();
                await using var read = await peer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var writerLease = await fence.AcquireAsync();
                var fact = Guid.NewGuid();
                // 只登记标记过的模拟原件，提交性由实际 IN 存储的 xid 和快照判定。
                await stock.HoldRequest(id, default);
                await stock.Append(id, "GRANT", fact, new { simulated = "WP10-53" }, default);
                Assert.True(await stock.HasStaged(id, "GRANT", default));
                Assert.Empty(await stock.Committed(id, await stock.Capture(default), default));
                var cut = await observed.Capture(default);
                Assert.Empty(await observed.Committed(id, cut, default));
                await fence.ValidateAsync(writerLease);
                await write.CommitAsync();
                Assert.Empty(await observed.Committed(id, cut, default));
                Assert.Equal(fact, Assert.Single(await observed.Committed(id, await observed.Capture(default), default)).FactId);
                await read.CommitAsync();
                output.WriteLine($"H1 writer={writer}，reader={reader}；旧 cut={cut} 排除本事务暂存及之后才提交的 GRANT；新 cut 只见原 FactId={fact}。");
            }

            [CurrentPermissionPostgresFact]
            public async Task Completion_receipt_and_backflush_use_shared_relations_at_the_actual_legacy_stock_write()
            {
                var trace = new LegacyStockTrace();
                await using var h = await fixtures.fixtures.Seed(trace);
                var owner = await GrantProductionInbound(h);
                var workOrder = await SeedProduction(h);
                var product = "F" + h.Tenant.ToString("N")[..12];
                await h.Db.WorkOrders.ExecuteUpdateAsync(rows => rows.SetProperty(row => row.ProductCd, product));
                h.Db.Set<ProductMaster>().Add(new() { ProductCd = product });
                h.Db.Set<ProductMaterial>().Add(new()
                {
                    ProductCd = product, ProcessCd = "P", MaterialCd = "RAW",
                    UsageType = 2, UnitUsage = 2m, MaterialTypeDiv = "3"
                });
                await h.Db.SaveChangesAsync();
                h.Db.ChangeTracker.Clear();
                await using var observer = new NpgsqlConnection(h.Db.Database.GetConnectionString()!);
                await observer.OpenAsync();
                var pid = await OpenBackend(h.Db, default);
                trace.Observe = async (movement, ct) =>
                {
                    if (movement.RelatedType == "INBOUND-FG")
                        Assert.Contains(h.Db.ChangeTracker.Entries<InboundReceipt>(), row => row.Entity.WorkOrderNo == workOrder);
                    else
                        Assert.Equal(workOrder, movement.RelatedNo);
                    await AssertOperationsGates(observer, pid, ct);
                    Assert.Empty(await AdvisoryLocks(observer, pid, ct));
                    Assert.Empty(await Blockers(observer, pid, ct));
                    await WriteLocks(observer, pid, "旧运营库存写入 " + movement.TxnType, ct);
                };

                var wms = Inbound(h, owner);
                var seq = new WmsSequenceService(h.Db);
                var backflush = new BackflushService(h.Db, new StockMovementService(h.Db, seq), new MaterialUsageCalculator(), owner: owner);
                var bridge = new WmsBridgeHook(h.Db, null!, wms, NullLogger<WmsBridgeHook>.Instance);
                var mes = Production(h, owner, bridge, backflush);
                var input = new ProductionResultRequest { WorkOrderNo = workOrder, ProcessCd = "P", OperatorCd = "worker" };
                await mes.StartAsync(input, null);
                input.GoodQty = 3m;
                await mes.CompleteAsync(input, null);

                Assert.Equal(1, await h.Db.InboundReceipts.CountAsync(r => r.WorkOrderNo == workOrder));
                Assert.Equal(6m, await h.Db.WorkOrderMaterials.Where(m => m.WorkOrderNo == workOrder)
                    .Select(m => m.ActualQty).SingleAsync());
                Assert.Equal(2, trace.Movements.Count);
                Assert.Contains(trace.Movements, m => m.ProductCd == product && m.TxnType == WmsTxnType.IN);
                Assert.Contains(trace.Movements, m => m.ProductCd == "RAW" && m.TxnType == WmsTxnType.OUT);
                Assert.Empty(await AdvisoryLocks(observer, pid, default));
                output.WriteLine($"同一工单 {workOrder} 的完工入库 3 和倒冲 6 已提交，各自命中 Stock 及 WorkOrder 运营关系门。");
            }

            private static async Task<int> OpenBackend(CP6Context db, CancellationToken ct)
            {
                await db.Database.OpenConnectionAsync(ct);
                return ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
            }

            private async Task AssertWriteStage(NpgsqlConnection observer, LockTrace trace, int pid, bool post, Guid tenant,
                CancellationToken ct)
            {
                Assert.NotEmpty(trace.StockAddresses);
                Assert.Equal(trace.StockAddresses.Count, trace.StockAddresses.Distinct().Count());
                Assert.True(trace.StockAddresses.All((await AdvisoryLocks(observer, pid, ct)).Contains));
                Assert.Equal(new[] { "运营关系门", "Stock advisory", "IN source", "IN request" }, trace.Stages.Distinct());
                await AssertOperationsGates(observer, pid, ct);
                trace.StockRelation = await StockGate(observer, pid, ct);
                var source = Assert.Single(trace.SourceKeys);
                var request = Assert.Single(trace.RequestIds);
                // 准备时 source 行可能为当前事务新建，旁观连接只校验已提交的 request 行。
                await AssertInboundRowsLocked(observer, tenant, post ? source : null, request, ct);
                output.WriteLine($"写阶段 pid={pid}；已提交 OWNER_CALL；运营门 → Stock → IN source={source} → IN request={request}。");
                await WriteLocks(observer, pid, "IN request 已取锁", ct);
            }

            private async Task AssertIamWait(NpgsqlConnection observer, int waiter, int blocker, Task pending, CancellationToken ct)
            {
                var wait = await WaitForFence(observer, blocker, "%cp6_authentication_v1.acquire()%", null, pending);
                Assert.Equal(waiter, wait.Backend);
                Assert.Equal(new[] { blocker }, await Blockers(observer, waiter, ct));
                Assert.Empty(await Blockers(observer, blocker, ct));
                Assert.Empty(await AdvisoryLocks(observer, waiter, ct));
                await using var query = new NpgsqlCommand("""
                    SELECT NOT EXISTS (SELECT FROM pg_locks WHERE pid=@waiter AND granted AND relation IN
                        ('public."T_Stock"'::regclass, 'public."T_InboundReceipt"'::regclass,
                         'cp6_inbound_receipt_v1.source_roots'::regclass, 'cp6_inbound_receipt_v1.requests'::regclass))
                      AND EXISTS (SELECT FROM pg_locks w JOIN pg_locks b ON w.transactionid=b.transactionid
                        WHERE w.pid=@waiter AND b.pid=@blocker AND w.locktype='transactionid' AND b.locktype='transactionid'
                          AND NOT w.granted AND w.mode='ShareLock' AND b.granted AND b.mode='ExclusiveLock')
                    """, observer);
                query.Parameters.AddWithValue("waiter", waiter);
                query.Parameters.AddWithValue("blocker", blocker);
                Assert.Equal(true, await query.ExecuteScalarAsync(ct));
                output.WriteLine($"IAM 等待 {waiter} → {blocker}；transactionid ShareLock 对 ExclusiveLock；等待方尚无运营／IN 关系门及 Stock advisory 锁。");
                await WriteLocks(observer, waiter, "IAM 等待方", ct);
                await WriteLocks(observer, blocker, "IAM 持锁方", ct);
            }

            private static async Task<int[]> Blockers(NpgsqlConnection db, int pid, CancellationToken ct)
            {
                await using var query = new NpgsqlCommand("SELECT pg_blocking_pids(@pid)", db);
                query.Parameters.AddWithValue("pid", pid);
                return Assert.IsType<int[]>(await query.ExecuteScalarAsync(ct));
            }

            private static async Task<long> StockGate(NpgsqlConnection db, int pid, CancellationToken ct)
            {
                await using var query = new NpgsqlCommand("""
                    SELECT relation::bigint FROM pg_locks
                    WHERE pid=@pid AND granted AND mode='ShareRowExclusiveLock' AND relation='public."T_Stock"'::regclass
                    """, db);
                query.Parameters.AddWithValue("pid", pid);
                return Assert.IsType<long>(await query.ExecuteScalarAsync(ct));
            }

            private static async Task AssertOperationsGates(NpgsqlConnection db, int pid, CancellationToken ct)
            {
                await using var query = new NpgsqlCommand("""
                    SELECT count(*) FROM pg_locks WHERE pid=@pid AND granted AND mode='ShareRowExclusiveLock'
                      AND relation IN ('public."T_Stock"'::regclass, 'public."T_WorkOrder"'::regclass,
                                       'public."T_InboundReceipt"'::regclass)
                    """, db);
                query.Parameters.AddWithValue("pid", pid);
                Assert.Equal(3L, await query.ExecuteScalarAsync(ct));
            }

            private async Task WriteLocks(NpgsqlConnection db, int pid, string stage, CancellationToken ct)
            {
                await using var query = new NpgsqlCommand("""
                    SELECT concat_ws(' ', locktype, database::text, relation::regclass::text, relation::text, page::text, tuple::text,
                        transactionid::text, classid::text, objid::text, objsubid::text, mode, granted::text)
                    FROM pg_locks WHERE pid=@pid AND (locktype IN ('advisory','transactionid','tuple')
                      OR relation IN ('public."T_Stock"'::regclass, 'public."T_InboundReceipt"'::regclass,
                       'public."T_WorkOrder"'::regclass, 'cp6_inbound_receipt_v1.source_roots'::regclass,
                       'cp6_inbound_receipt_v1.requests'::regclass))
                    ORDER BY locktype, relation, classid, objid, mode
                    """, db);
                query.Parameters.AddWithValue("pid", pid);
                await using var rows = await query.ExecuteReaderAsync(ct);
                while (await rows.ReadAsync(ct)) output.WriteLine($"{stage} pid={pid} {rows.GetString(0)}");
            }

            private async Task AssertInboundRowsLocked(NpgsqlConnection db, Guid tenant, string? source, Guid request,
                CancellationToken ct, bool locked = true)
            {
                if (source != null)
                    await Check("SELECT tableoid::bigint::text || ':' || ctid::text FROM cp6_inbound_receipt_v1.source_roots WHERE tenant_id=@tenant AND source_key=@id", source, "IN source");
                await Check("SELECT tableoid::bigint::text || ':' || ctid::text FROM cp6_inbound_receipt_v1.requests WHERE tenant_id=@tenant AND id=@id", request, "IN request");

                async Task Check(string sql, object id, string phase)
                {
                    await using var tx = await db.BeginTransactionAsync(ct);
                    await using var command = new NpgsqlCommand(sql, db, tx);
                    command.Parameters.AddWithValue("tenant", tenant);
                    command.Parameters.AddWithValue("id", id);
                    var address = Assert.IsType<string>(await command.ExecuteScalarAsync(ct));
                    command.CommandText += " FOR UPDATE NOWAIT";
                    if (locked)
                        Assert.Equal("55P03", (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync(ct))).SqlState);
                    else
                        Assert.Equal(address, await command.ExecuteScalarAsync(ct));
                    await tx.RollbackAsync(ct);
                    output.WriteLine($"{phase} OID:ctid={address} FOR UPDATE NOWAIT={(locked ? "55P03" : "GRANTED")}。");
                }
            }

            private sealed class LockTrace : DbCommandInterceptor
            {
                internal bool Active { get; set; }
                internal int? PauseAtAuthority { get; set; }
                internal bool PauseAtRequest { get; set; }
                internal long StockRelation { get; set; }
                internal int StockRelationRequests { get; private set; }
                internal int SerializationFailures { get; private set; }
                internal List<string> Stages { get; } = [];
                internal List<long> StockAddresses { get; } = [];
                internal List<string> SourceKeys { get; } = [];
                internal List<Guid> RequestIds { get; } = [];
                internal TaskCompletionSource<bool> AtAuthority { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
                internal TaskCompletionSource<bool> AtRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
                internal TaskCompletionSource ResumeAuthority { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
                internal TaskCompletionSource ResumeRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
                private int authorityCalls;

                public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                    CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
                {
                    if (Active && command.CommandText.Contains("cp6_authentication_v1.acquire()", StringComparison.Ordinal))
                    {
                        Stages.Clear();
                        if (++authorityCalls == PauseAtAuthority)
                        {
                            AtAuthority.TrySetResult(true);
                            await ResumeAuthority.Task.WaitAsync(ct);
                        }
                    }
                    return result;
                }

                public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData data,
                    int result, CancellationToken ct = default)
                {
                    if (!Active) return result;
                    var parameters = command.Parameters.Cast<DbParameter>();
                    if (command.CommandText.StartsWith("LOCK TABLE ", StringComparison.Ordinal) &&
                        command.CommandText.Contains("public.\"T_Stock\"", StringComparison.Ordinal))
                        StockRelationRequests++;
                    if (command.CommandText.StartsWith("LOCK TABLE ", StringComparison.Ordinal) &&
                        command.CommandText.Contains("T_InboundReceipt", StringComparison.Ordinal))
                        Stages.Add("运营关系门");
                    if (command.CommandText.StartsWith("SELECT pg_advisory_xact_lock(", StringComparison.Ordinal) &&
                        command.Parameters.Count == 1 && command.Parameters[0].Value is long address)
                    {
                        StockAddresses.Add(address);
                        Stages.Add("Stock advisory");
                    }
                    if (command.CommandText.Contains("cp6_inbound_receipt_v1.hold_source(", StringComparison.Ordinal))
                    {
                        SourceKeys.Add(parameters.Select(p => p.Value).OfType<string>().Single());
                        Stages.Add("IN source");
                    }
                    if (command.CommandText.Contains("cp6_inbound_receipt_v1.hold_request(", StringComparison.Ordinal))
                    {
                        RequestIds.Add((Guid)command.Parameters[1].Value!);
                        Stages.Add("IN request");
                        if (PauseAtRequest && SourceKeys.Count != 0 && AtRequest.TrySetResult(true))
                            await ResumeRequest.Task.WaitAsync(ct);
                    }
                    return result;
                }

                public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData data, CancellationToken ct = default)
                {
                    if (Active && data.Exception is PostgresException { SqlState: "40001" }) SerializationFailures++;
                    return Task.CompletedTask;
                }
            }

            private sealed class LegacyStockTrace : SaveChangesInterceptor
            {
                internal List<StockTransaction> Movements { get; } = [];
                internal Func<StockTransaction, CancellationToken, Task>? Observe { get; set; }

                public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
                    InterceptionResult<int> result, CancellationToken ct = default)
                {
                    if (Observe == null) return result;
                    foreach (var row in data.Context!.ChangeTracker.Entries<StockTransaction>().Where(row => row.State == EntityState.Added))
                    {
                        await Observe(row.Entity, ct);
                        Movements.Add(row.Entity);
                    }
                    return result;
                }
            }
        }
    }
}
