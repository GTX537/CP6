using System.Buffers.Binary;
using System.Data.Common;
using System.Diagnostics;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit.Abstractions;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class StockMoveLockPlanPostgreSqlTests(TenantManagementPostgresFixture server, ITestOutputHelper output)
{
    private sealed class Requests : DbCommandInterceptor
    {
        internal readonly List<long> Keys = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT pg_advisory_xact_lock(", StringComparison.Ordinal))
                Keys.Add((long)command.Parameters[0].Value!);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    // 模拟库存来源签发。原地址由正式来源账验证、登记和提交，不模拟数据库锁。
    private static StockPostingSourceCutV1 Address(int n, Guid root)
    {
        var locator = new StockSourceCanonicalV1("SIMULATED-MOVE", $"execution/{n}");
        var grant = new FulfilmentRefV1(locator.Producer, $"grant/{n}", "1", new string('a', 64));
        return new(locator, new(locator.Producer, $"alias/{n}"), "POSTING", grant, new string('b', 64),
            new string('c', 64), [new(new(locator.Producer, $"leaf/{n}", "MOVE"), grant, new("EA", "1"), "1", "1")],
            [root, root]);
    }

    private static Task<long[]> Held(CP6Context db) => db.Database.SqlQueryRaw<long>("""
        SELECT (classid::bigint << 32) | objid::bigint AS "Value" FROM pg_catalog.pg_locks
        WHERE locktype='advisory' AND pid=pg_backend_pid() AND granted AND objsubid=1 AND mode='ExclusiveLock'
          AND database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=current_database()) ORDER BY 1
        """).ToArrayAsync();

    // 独立按原来源账五类键重建预期值，避免以待测计划本身作为断言依据。
    private static long[] Expected(Guid tenant, params StockPostingSourceCutV1[] cuts)
    {
        var keys = new SortedSet<long>();
        void Add(string kind, object identity) => keys.Add(BinaryPrimitives.ReadInt64BigEndian(
            Convert.FromHexString(StockPlanContractV1.Digest("STK-SOURCE-RESOURCE/1", new { tenant, kind, identity }))));
        foreach (var cut in cuts)
        {
            Add("LOCATOR", cut.Canonical);
            Add("LOCATOR", cut.Transport);
            foreach (var root in cut.RootIds ?? []) Add("ROOT", root);
            foreach (var subject in cut.ControlIds ?? []) Add("CONTROL", subject);
            foreach (var d in cut.Debits)
            {
                Add("LEAF", d.Leaf);
                Add("ALLOWANCE", StockPlanContractV1.Digest("STK-ALLOWANCE-IDENTITY/1", new { d.Allowance.Owner, d.Allowance.Id }));
            }
        }
        return keys.ToArray();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060_500_committed_addresses_plus_execution_take_one_sorted_union_without_respending()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        var requests = new Requests();
        await using var db = server.Context(tenant, null, requests);
        var root = Guid.NewGuid();
        var originals = Enumerable.Range(1, 500).Select(i => Address(i, root)).ToArray();
        var execution = Address(0, root);
        await using (var seed = await db.Database.BeginTransactionAsync())
        {
            var participants = await StockPostingSourceLedgerV1.Hold(db, originals, (_, _) => Task.FromResult(true), default);
            foreach (var item in participants)
                await item.Record(new("SIMULATED-STOCK", Guid.NewGuid(), new string('d', 64)), default);
            await seed.CommitAsync();
        }
        var expected = Expected(tenant.CurrentTenantId, [execution, .. originals]);
        Assert.Equal(2005, expected.Length);
        requests.Keys.Clear();
        await using var tx = await db.Database.BeginTransactionAsync();
        var clock = Stopwatch.StartNew();
        var plan = await Collect(db, execution, originals.Reverse().ToArray());
        clock.Stop();
        Assert.Equal(expected, requests.Keys);
        Assert.Equal(expected, await Held(db));
        output.WriteLine($"500+1 个地址，咨询锁 {expected.Length}，预收集 {clock.Elapsed.TotalMilliseconds:F1} 毫秒");
        await plan.Capture(db.Stocks, [], default);
        var fresh = Assert.Single(await StockPostingSourceLedgerV1.Hold(db, [execution], (_, _) => Task.FromResult(true), default));
        Assert.Null(fresh.Original);
        Assert.Equal(expected, requests.Keys);
        Assert.Equal(500, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.source_uses WHERE tenant_id={db.CurrentTenantId}
            """).SingleAsync());
        await tx.RollbackAsync();
        var expired = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => plan.Capture(db.Stocks, [], default));
        Assert.Equal("NATIVE_UOW_UNPROVEN", expired.Message);
    }

    private static Task<StockMoveLockPlanV1> Collect(CP6Context db, StockPostingSourceCutV1 execution,
        params StockPostingSourceCutV1[] originals) =>
        StockMoveLockPlanV1.Hold(db, _ => Task.FromResult(new StockMoveAddressesV1(execution, originals)), default);

    [CurrentPermissionPostgresFact]
    public async Task WP1060_legacy_and_move_use_the_same_physical_order_in_both_directions_and_recover_the_full_set()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        var requests = new Requests();
        await using var db = server.Context(tenant, null, requests);
        var root = Guid.NewGuid();
        var other = Guid.NewGuid();
        var claim = Guid.NewGuid();
        var first = Address(1, root) with { ControlIds = [claim, claim] };
        var second = Address(2, root) with { RootIds = [other, root], ControlIds = [claim] };
        var execution = Address(3, root) with { RootIds = [root, other], ControlIds = [claim] };
        var expected = Expected(tenant.CurrentTenantId, first, second, execution);
        Assert.Equal(15, expected.Length);
        foreach (var reverse in new[] { false, true })
        {
            StockPostingSourceCutV1[] inputs = reverse ? [first, second] : [second, first];
            await using (var legacy = await db.Database.BeginTransactionAsync())
            {
                requests.Keys.Clear();
                await StockPostingSourceLedgerV1.Precollect(db, [execution, .. inputs], default);
                Assert.Equal(expected, requests.Keys);
                Assert.Equal(expected, await Held(db));
                await legacy.RollbackAsync();
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            requests.Keys.Clear();
            await tx.CreateSavepointAsync("before_union");
            await Collect(db, execution, inputs);
            foreach (var item in inputs)
            {
                await StockPostingSourceLedgerV1.Precollect(db, [item], default);
                var participant = Assert.Single(await StockPostingSourceLedgerV1.Hold(db, [item],
                    (_, _) => Task.FromResult(true), default));
                Assert.Null(participant.Original);
                Assert.Equal(expected, requests.Keys);
            }
            Assert.Equal(expected, requests.Keys);
            Assert.Equal(expected, await Held(db));
            await tx.RollbackToSavepointAsync("before_union");
            Assert.Empty(await Held(db));
            await StockPostingSourceLedgerV1.Precollect(db, [inputs[0]], default);
            await StockPostingSourceLedgerV1.Precollect(db, [inputs[1]], default);
            Assert.Equal(expected.Concat(expected), requests.Keys);
            Assert.Equal(expected, await Held(db));
            output.WriteLine($"反序={reverse}，旧入口与新入口各 {expected.Length} 把，子集新增 0，回退后重取 {expected.Length} 把");
            await tx.RollbackAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060_preheld_prefix_survives_savepoint_but_a_later_key_cannot_precede_a_missing_one()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        var requests = new Requests();
        await using var db = server.Context(tenant, null, requests);
        var execution = Address(0, Guid.NewGuid());
        var prior = Address(1, Guid.NewGuid());
        var expected = Expected(tenant.CurrentTenantId, execution, prior);
        foreach (var prefix in new[] { true, false })
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            // 独立固定基线的 1 + 15 张关系，避免用待验登记反向构造预期值。
            await db.Database.ExecuteSqlRawAsync("""
                LOCK TABLE public."T_Stock" IN SHARE ROW EXCLUSIVE MODE;
                LOCK TABLE cp6_stock_posting_v1.action_results, cp6_stock_posting_v1.aliases,
                    cp6_stock_posting_v1.claim_spends, cp6_stock_posting_v1.command_keys,
                    cp6_stock_posting_v1.control_ranges, cp6_stock_posting_v1.executions,
                    cp6_stock_posting_v1.legs, cp6_stock_posting_v1.line_effects, cp6_stock_posting_v1.outbox,
                    cp6_stock_posting_v1.pool_writes, cp6_stock_posting_v1.resolved_ranges,
                    cp6_stock_posting_v1.results, cp6_stock_posting_v1.root_identities,
                    cp6_stock_posting_v1.root_legs, cp6_stock_posting_v1.source_uses IN ROW EXCLUSIVE MODE
                """);
            var tables = StockProfileRegistryV1.PostingTables;
            Assert.Equal(16, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_catalog.pg_locks
                WHERE pid=pg_backend_pid() AND granted AND locktype='relation' AND
                    ((mode='ShareRowExclusiveLock' AND relation='public."T_Stock"'::regclass) OR
                     (mode='RowExclusiveLock' AND relation IN (SELECT t::regclass FROM unnest({tables}) AS t)))
                """).SingleAsync());
            var held = prefix ? expected[0] : expected[^1];
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({held})");
            requests.Keys.Clear();
            await tx.CreateSavepointAsync("prefix");
            if (prefix)
            {
                await Collect(db, execution, prior);
                Assert.Equal(expected.Skip(1), requests.Keys);
                await tx.RollbackToSavepointAsync("prefix");
                Assert.Equal(held, Assert.Single(await Held(db)));
                await StockPostingSourceLedgerV1.Precollect(db, [execution], default);
                Assert.Equal(expected.Skip(1).Concat(expected.Skip(1)), requests.Keys);
                Assert.Equal(expected, await Held(db));
            }
            else
            {
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Collect(db, execution, prior));
                Assert.Equal("LOCK_PLAN_UNPROVEN", error.Message);
                Assert.Empty(requests.Keys);
                Assert.Equal(held, Assert.Single(await Held(db)));
            }
            await tx.RollbackAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060_overflow_invalid_address_alias_and_post_lock_drift_never_extend_the_plan()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var db = server.Context(tenant);
        var root = Guid.NewGuid();
        var execution = Address(0, root);
        var prior = Address(1, root);
        var extra = Address(2, root);
        var over = Enumerable.Range(1, 501).Select(i => Address(i, root)).ToArray();
        async Task Fails(Func<Task> action, string code, int status)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
            Assert.Equal((code, status), (error.Message, error.Status));
        }
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await Fails(() => StockPostingSourceLedgerV1.Precollect(db, over, default), "SOURCE_BINDING_MISMATCH", 400);
            await Fails(() => StockPostingSourceLedgerV1.Hold(db, over, (_, _) => Task.FromResult(true), default),
                "SOURCE_BINDING_MISMATCH", 400);
            await Fails(() => Collect(db, execution, over), "STOCK_ATOMIC_GROUP_TOO_LARGE", 413);
            await Fails(() => Collect(db, execution, prior with { Transport = execution.Canonical }),
                "SOURCE_BINDING_MISMATCH", 400);
            foreach (var bad in new[] { prior with { RootIds = [Guid.Empty] }, prior with { ControlIds = [Guid.Empty] },
                         prior with { BusinessDigest = "bad" }, prior with { Debits = [] },
                         prior with { Debits = [prior.Debits[0] with { Quantity = "2" }] } })
            {
                await Fails(() => StockPostingSourceLedgerV1.Precollect(db, [execution, bad], default), "SOURCE_BINDING_MISMATCH", 400);
                await Fails(() => Collect(db, execution, bad), "SOURCE_BINDING_MISMATCH", 400);
            }
            await Fails(() => Collect(db, execution with { ControlIds = Enumerable.Range(0, 10000).Select(_ => Guid.NewGuid()).ToArray() }),
                "STOCK_ATOMIC_GROUP_TOO_LARGE", 413);
            Assert.Empty(await Held(db));
            await tx.RollbackAsync();
        }
        foreach (var changed in new StockPostingSourceCutV1[][] {
                     [prior, extra], [prior with { Transport = extra.Transport }],
                     [prior with { ScopeDigest = new string('e', 64) }],
                     [prior with { Canonical = prior.Transport, Transport = prior.Canonical }] })
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var calls = 0;
            await Fails(() => StockMoveLockPlanV1.Hold(db, _ => Task.FromResult(
                new StockMoveAddressesV1(execution, ++calls == 1 ? [prior] : changed)), default), "LOCK_PLAN_UNPROVEN", 422);
            Assert.Equal(2, calls);
            Assert.Equal(Expected(tenant.CurrentTenantId, execution, prior), await Held(db));
            await tx.RollbackAsync();
            Assert.Empty(await Held(db));
        }
    }
}
