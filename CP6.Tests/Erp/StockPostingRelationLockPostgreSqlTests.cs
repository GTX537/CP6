using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class StockPostingLockCounter : DbCommandInterceptor
    {
        public int StockLockRequests { get; private set; }
        public Dictionary<string, int> PostingLockRequests { get; } = new(StringComparer.Ordinal);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.Transaction != null && Regex.IsMatch(command.CommandText.Replace("\"", ""),
                @"\bLOCK\s+TABLE\s+[^;]*\bpublic\.T_Stock\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                StockLockRequests++;
            }
            if (command.Transaction != null)
            {
                foreach (Match match in Regex.Matches(command.CommandText,
                    @"\bLOCK\s+TABLE\s+(?<tables>[^;]+?)\s+IN\s+[A-Z ]+\s+MODE\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    foreach (var table in match.Groups["tables"].Value.Split(',', StringSplitOptions.TrimEntries))
                    {
                        if (table.StartsWith("cp6_stock_posting_v1.", StringComparison.Ordinal))
                            PostingLockRequests[table] = PostingLockRequests.GetValueOrDefault(table) + 1;
                    }
                }
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task StockPosting_overlapping_moves_wait_reuse_one_relation_lock_and_recover_one_result()
    {
        // 来源批准使用模拟夹具。数量腿、数据库等待、事务提交和回执均走实际库存 Owner。
        var lockCounter = new StockPostingLockCounter();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [lockCounter]);
        var receipt = await PhysicalReturnSetup(h, false);
        await EngineeringAction(h, "wms-stock", "query");
        await EngineeringAction(h, "wms-stock", "edit");
        if (await h.Db.Database.SqlQueryRaw<Guid?>("""
            SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton
            """).SingleOrDefaultAsync() == null)
        {
            await RegisterScope(h);
        }

        var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(row => row.WarehouseCd == "W01");
        var from = await h.Db.Locations.AsNoTracking().SingleAsync(row => row.LocationCd == "RMA-Q");
        var destination = new CP6.Entity.DomainModels.Wms.Location
        {
            WarehouseCd = warehouse.WarehouseCd,
            LocationCd = "POST-LOCK-MOVE",
            AreaCd = from.AreaCd,
            LocationName = "双连接移库验收",
        };
        h.Db.Locations.Add(destination);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();

        const string lot = "POST-LOCK-LOT";
        var product = (await h.Db.OutboundOrderDetails.AsNoTracking()
            .SingleAsync(row => row.Id == Guid.Parse(receipt.Case.ShipmentLineId))).ProductCd;
        var dimensions = receipt.Case.Dimensions with { Lot = new("TRACKED", lot, lot, null) };
        var unit = dimensions.BaseUomRef;
        var here = new ReturnStockPlaceV1("LOCATION", warehouse.Id, from.Id);
        var there = new ReturnStockPlaceV1("LOCATION", warehouse.Id, destination.Id);
        var source = new SimulatedQuantitySource();
        var sandbox = Guid.NewGuid();
        FulfilmentRefV1 Ref(string key) => new(source.Producer, key, "1", RmaFormalStoreV1.Digest(key));

        async Task<ReturnStockPlanRefV1> Plan(string kind, string quantity, ReturnStockSpanV1[] spans)
        {
            var id = Guid.NewGuid();
            var key = id.ToString("D");
            var wire = new ReturnStockWireSourceV1(source.Producer, "APPROVED", key, "1", key, "1");
            var authority = Ref(key);
            var allowance = Ref(key + "/allowance");
            var use = new ReturnStockUseV1(StockPostingManifestV1.Action(kind), dimensions.OriginPurposeRef, null, null);
            var sourceUse = new ReturnStockSourceUseV1(wire, allowance, unit, null);
            var locations = kind == "MOVE" ? new[] { here, there } : new[] { here };
            var expected = new List<ReturnStockPoolVersionV1>();
            foreach (var pool in await h.Db.Stocks.AsNoTracking().Where(row => row.LotNo == lot).ToListAsync())
            {
                var revision = await h.Db.Database.SqlQuery<long>($"""
                    SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences
                    WHERE tenant_id={h.Tenant} AND pool_id={pool.Id}
                    """).SingleAsync();
                expected.Add(new(pool.Id, revision.ToString(CultureInfo.InvariantCulture)));
            }

            object line = kind == "MOVE"
                ? new { clientLineKey = key, spans, sourcePlace = here, destination = there, inputQuantity = quantity,
                    sourceUse, retainedClaimIds = Array.Empty<Guid>() }
                : new { clientLineKey = key, dimensions, destination = here, inputQuantity = quantity,
                    sourceUse, qualityBasis = new ReturnStockQualityV1("EXPLICIT_SKIP", Ref("QA")) };
            var part = new ReturnStockPartV1(key, wire, new(source.Producer, key, kind), quantity, unit,
                quantity, unit, allowance, StockPostingBusinessV1.Line(line));
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", wire, kind, use.Action,
                DateTimeOffset.UnixEpoch, [part], authority, new("SIMULATED-SITE", Ref("SITE"), Ref("SITE").Digest));
            var data = JsonSerializer.SerializeToElement(new { kind, lines = new[] { line } }, RmaJson);
            var request = new ReturnStockPlanRequestV1(wire,
                Ref(key + "/manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
                manifest.OccurredAt, use, expected.ToArray(), data, "双连接验收模拟数量计划");
            var intent = new ReturnStockPlanRefV1(id, "1", RmaFormalStoreV1.Digest(request));
            var places = locations.Select(place => new StockPostingPlaceAuthorityV1(warehouse.Id, place.LocationId,
                dimensions.SiteId, Ref(place.LocationId.ToString("D")))).ToArray();
            source.Plans.Add(id, new(new(h.Tenant, h.User, ScopeEnvironment, "DEMO", null!, sandbox), intent,
                new(source.Producer, key), manifest, request, authority,
                [new(key, dimensions, product, lot, null, allowance, unit, quantity, use, Ref("PURPOSE"),
                    Ref("QA"), "RELEASED", Ref("FREE"), Ref("COUNT"), [], places)],
                new Dictionary<FulfilmentRefV1, StockPostingConversionV1>()));
            return intent;
        }

        var firstOwner = FormalRmaAuthority(h);
        var firstStock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: firstOwner);
        var arrival = await Plan("RECEIPT", "10", []);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        var initial = await firstOwner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
            (access, token) => firstStock.PostSourceWithinOwnerAsync(access, source, arrival, arrival.Id, token), ct);
        var root = Assert.Single(initial.Result!.Roots).RootId;
        var first = await Plan("MOVE", "6", [new(root, "0", "6")]);
        var second = await Plan("MOVE", "6", [new(root, "0", "6")]);

        var tenant = new TenantContext { CurrentTenantId = h.Tenant };
        var database = h.Db.Database.GetDbConnection().Database;
        await using var secondDb = server.ContextForDatabase(database, tenant);
        await using var observer = server.ContextForDatabase(database, tenant);
        await h.Db.Database.OpenConnectionAsync(ct);
        await secondDb.Database.OpenConnectionAsync(ct);
        const string pidSql = """SELECT pg_backend_pid() AS "Value" """;
        var firstPid = await h.Db.Database.SqlQueryRaw<int>(pidSql).SingleAsync(ct);
        var secondPid = await secondDb.Database.SqlQueryRaw<int>(pidSql).SingleAsync(ct);
        Assert.NotEqual(firstPid, secondPid);

        var secondOwner = FormalRmaAuthority(h with { Db = secondDb });
        var secondStock = new StockMovementService(secondDb, new WmsSequenceService(secondDb), owner: secondOwner);
        var prepared = new TaskCompletionSource<(int GateCount, string Isolation)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lockRequestsBeforeMove = lockCounter.StockLockRequests;
        var firstTask = firstOwner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (access, token) =>
        {
            var result = await firstStock.PostSourceWithinOwnerAsync(access, source, first, first.Id, token);
            var gateCount = await h.Db.Database.SqlQueryRaw<int>("""
                SELECT count(*)::int AS "Value" FROM pg_locks
                WHERE pid=pg_backend_pid() AND relation='public."T_Stock"'::regclass
                  AND mode='ShareRowExclusiveLock' AND granted
                """).SingleAsync(token);
            var isolation = await h.Db.Database.SqlQueryRaw<string>("""
                SELECT current_setting('transaction_isolation') AS "Value"
                """).SingleAsync(token);
            prepared.TrySetResult((gateCount, isolation));
            await release.Task.WaitAsync(token);
            return result;
        }, ct);
        Task<ReturnStockResponseV1>? secondTask = null;
        OrderPriceCorrectionException? loser = null;
        try
        {
            var readiness = await Task.WhenAny(prepared.Task, firstTask).WaitAsync(ct);
            if (readiness == firstTask)
            {
                await firstTask;
            }
            var held = await prepared.Task.WaitAsync(ct);
            Assert.Equal(1, held.GateCount);
            secondTask = secondOwner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
                (access, token) => secondStock.PostSourceWithinOwnerAsync(access, source, second, second.Id, token), ct);
            while (!await observer.Database.SqlQuery<bool>($"""
                SELECT {firstPid}=ANY(pg_blocking_pids({secondPid})) AS "Value"
                """).SingleAsync(ct))
            {
                Assert.False(secondTask.IsCompleted, "竞争事务未等待第一笔事务");
                await Task.Delay(30, ct);
            }
            output.WriteLine("PostgreSQL 后端 {0} 实际等待 {1}，持有方库存关系门数量 1，事务隔离级别 {2}", secondPid, firstPid, held.Isolation);
        }
        finally
        {
            release.TrySetResult();
            // 即使用例断言失败，也先等事务结束再释放数据库连接。
            try { await firstTask; }
            finally
            {
                if (secondTask != null)
                    loser = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => secondTask);
            }
        }

        var winner = await firstTask;
        var lockRequestsForMove = lockCounter.StockLockRequests - lockRequestsBeforeMove;
        Assert.Equal(2, winner.Result!.RelatedMovementIds.Length);
        Assert.Contains(loser!.Message, new[] { "STOCK_POOL_VERSION_CONFLICT", "STOCK_ROOT_POSITION_MISMATCH" });
        var balances = await h.Db.Stocks.AsNoTracking().Where(row => row.LotNo == lot)
            .ToDictionaryAsync(row => row.LocationCd, row => row.PhysicalQty, ct);
        Assert.Equal(4m, balances[from.LocationCd]);
        Assert.Equal(6m, balances[destination.LocationCd]);
        var accepted = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT command_id AS "Value" FROM cp6_stock_posting_v1.results
            WHERE tenant_id={h.Tenant} AND command_id IN ({first.Id},{second.Id})
            """).SingleAsync(ct);
        Assert.Equal(first.Id, accepted);
        var legs = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT legs.movement_id AS "Value"
            FROM cp6_stock_posting_v1.legs legs
            JOIN cp6_stock_posting_v1.results result
              ON (legs.tenant_id,legs.terminal_owner,legs.terminal_id)=(result.tenant_id,result.owner,result.terminal_id)
            WHERE result.tenant_id={h.Tenant} AND result.command_id={first.Id}
            """).ToArrayAsync(ct);
        Assert.Equal(winner.Result.RelatedMovementIds.Order(), legs.Order());
        var recovered = await firstOwner.ExecuteAsync(OperationsOwnerV1.Stock, "query", false,
            (access, token) => firstStock.ReadSourceCommandWithinOwnerAsync(access, source, first.Id, token), ct);
        Assert.Equal(FormalJson(winner), FormalJson(recovered));
        output.WriteLine("移出余量 4，移入 6，竞争命令一份原件，两条移动腿，原键结果一致");
        output.WriteLine("同一移库事务向 T_Stock 显式请求关系锁 {0} 次", lockRequestsForMove);
        Assert.Equal(1, lockRequestsForMove);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockPosting_standalone_sources_request_one_relation_lock_per_transaction()
    {
        var lockCounter = new StockPostingLockCounter();
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var db = server.ContextForDatabase(database, tenant, null, lockCounter);

        // 第二个事务复用同一连接和上下文，仍须自行取锁。
        await db.Database.OpenConnectionAsync();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = lockCounter.StockLockRequests;
            await using var transaction = await db.Database.BeginTransactionAsync();
            await StockProfileExecutorV1.HoldPostingSources(db, [10, 20], default);
            await StockProfileExecutorV1.HoldPostingSources(db, [20], default);
            Assert.Equal(1, lockCounter.StockLockRequests - before);
            await transaction.RollbackAsync();
        }

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_Stock" IN EXCLUSIVE MODE""");
            var before = lockCounter.StockLockRequests;
            await StockProfileExecutorV1.HoldPostingSources(db, [10], default);
            Assert.Equal(before, lockCounter.StockLockRequests);
            await transaction.RollbackAsync();
        }

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_Stock" IN SHARE MODE""");
            var before = lockCounter.StockLockRequests;
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => StockProfileExecutorV1.HoldPostingSources(db, [10], default));
            Assert.Equal("LOCK_PLAN_UNPROVEN", error.Message);
            Assert.Equal(before, lockCounter.StockLockRequests);
            await transaction.RollbackAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task StockPosting_savepoint_rollback_reacquires_each_missing_relation_lock_once()
    {
        var counter = new StockPostingLockCounter();
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var db = server.ContextForDatabase(database, tenant, null, counter);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var postingTables = StockProfileRegistryV1.PostingTables;
        const string outerPostingTable = "cp6_stock_posting_v1.results";
        const string savepoint = "before_posting";

        async Task AssertHeldRelations(int stock, int posting)
        {
            var modes = await db.Database.SqlQuery<string>($"""
                SELECT l.mode AS "Value" FROM pg_catalog.pg_locks l
                WHERE l.locktype='relation' AND l.pid=pg_backend_pid() AND l.granted
                  AND l.database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=current_database())
                  AND ((l.relation='public."T_Stock"'::regclass AND l.mode='ShareRowExclusiveLock')
                    OR (l.relation=ANY(SELECT name::regclass FROM unnest({postingTables}) AS t(name))
                      AND l.mode='RowExclusiveLock'))
                """).ToArrayAsync();
            Assert.Equal(stock, modes.Count(mode => mode == "ShareRowExclusiveLock"));
            Assert.Equal(posting, modes.Count(mode => mode == "RowExclusiveLock"));
        }

        await transaction.CreateSavepointAsync(savepoint);
        await StockProfileExecutorV1.HoldPostingSources(db, [10, 20], default);
        await AssertHeldRelations(1, postingTables.Length);
        Assert.Equal(1, counter.StockLockRequests);
        Assert.All(postingTables, table => Assert.Equal(1, counter.PostingLockRequests[table]));

        await transaction.RollbackToSavepointAsync(savepoint);
        await AssertHeldRelations(0, 0);
        await StockProfileExecutorV1.HoldPostingSources(db, [10, 20], default);
        await AssertHeldRelations(1, postingTables.Length);
        Assert.Equal(2, counter.StockLockRequests);
        Assert.All(postingTables, table => Assert.Equal(2, counter.PostingLockRequests[table]));

        await transaction.RollbackToSavepointAsync(savepoint);
        // 外层先锁库存与一个过账关系，重入只请求其余过账关系。
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE public."T_Stock" IN SHARE ROW EXCLUSIVE MODE;
            LOCK TABLE cp6_stock_posting_v1.results IN ROW EXCLUSIVE MODE
            """);
        await AssertHeldRelations(1, 1);
        await StockProfileExecutorV1.HoldPostingSources(db, [10, 20], default);
        await AssertHeldRelations(1, postingTables.Length);
        Assert.Equal(3, counter.StockLockRequests);
        Assert.All(postingTables, table => Assert.Equal(3, counter.PostingLockRequests[table]));

        await StockProfileExecutorV1.HoldPostingSources(db, [20], default);
        Assert.Equal(3, counter.StockLockRequests);
        Assert.Equal(3, counter.PostingLockRequests[outerPostingTable]);
        Assert.All(postingTables, table => Assert.Equal(3, counter.PostingLockRequests[table]));
        await transaction.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task StockPosting_savepoint_rollback_discards_collected_keys_even_with_all_relations_held()
    {
        var counter = new StockPostingLockCounter();
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var db = server.ContextForDatabase(database, tenant, null, counter);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_Stock" IN SHARE ROW EXCLUSIVE MODE""");
        var postingTables = string.Join(", ", StockProfileRegistryV1.PostingTables);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE " + postingTables + " IN ROW EXCLUSIVE MODE");
        const string savepoint = "before_keys";

        async Task<long[]> HeldKeys() => await db.Database.SqlQueryRaw<long>("""
            SELECT (classid::bigint << 32) | objid::bigint AS "Value"
            FROM pg_catalog.pg_locks
            WHERE locktype='advisory' AND pid=pg_backend_pid() AND granted AND objsubid=1
              AND database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=current_database())
            ORDER BY 1
            """).ToArrayAsync();

        await transaction.CreateSavepointAsync(savepoint);
        await StockProfileExecutorV1.HoldPostingSources(db, [long.MinValue, 20], default);
        Assert.Equal(new long[] { long.MinValue, 20 }, await HeldKeys());
        await transaction.RollbackToSavepointAsync(savepoint);
        Assert.Empty(await HeldKeys());

        await StockProfileExecutorV1.HoldPostingSources(db, [long.MinValue, 30], default);
        Assert.Equal(new long[] { long.MinValue, 30 }, await HeldKeys());
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => StockProfileExecutorV1.HoldPostingSources(db, [20], default));
        Assert.Equal("LOCK_PLAN_UNPROVEN", error.Message);
        Assert.Equal(1, counter.StockLockRequests);
        Assert.All(StockProfileRegistryV1.PostingTables, table => Assert.Equal(1, counter.PostingLockRequests[table]));
        await transaction.RollbackAsync();
    }
}
