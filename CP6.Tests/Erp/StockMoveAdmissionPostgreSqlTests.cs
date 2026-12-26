using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class StockMoveAdmissionPostgreSqlTests(TenantManagementPostgresFixture server, ITestOutputHelper output)
{
    private static StockPostingLineEffectV1 Line(Guid root, string name = "A", string from = "0", string to = "10") =>
        new(name, new("SIMULATED-MOVE", name, "MOVE"), new("EA", "1"), [new(root, from, to)],
            new("LOCATION", Guid.NewGuid(), Guid.NewGuid(), null, -10),
            new("LOCATION", Guid.NewGuid(), Guid.NewGuid(), null, 10), null);

    // 只模拟库存控制原件。事务号、区间变化、约束与可见性由隔离库生成和核验。
    internal static Task Change(CP6Context db, Guid root, StockControlBindingV1 control, int change,
        long revision = 1, decimal left = 3m, decimal right = 7m)
    {
        var operation = Guid.NewGuid();
        var kind = control.State == "HOLD" ? change == 1 ? "HOLD_PLACE" : "HOLD_RELEASE" : "CLAIM_BACKING";
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.executions
                (tenant_id,producer,execution_key,write_kind,business_digest,scope_digest,terminal_owner,terminal_id,result_digest)
            VALUES ({db.CurrentTenantId},'SIMULATED-MOVE',{operation.ToString("D")},{kind},
                repeat('a',64),repeat('b',64),'WMS-STOCK-01',{operation},repeat('c',64));
            INSERT INTO cp6_stock_posting_v1.action_results
                (tenant_id,subject_id,revision,terminal_owner,terminal_id,actor_id,command_id,body,original_intent)
            VALUES ({db.CurrentTenantId},{control.Subject},{revision},'WMS-STOCK-01',{operation},{Guid.NewGuid()},{Guid.NewGuid()},
                convert_to(jsonb_build_object()::text,'UTF8'),convert_to(jsonb_build_object()::text,'UTF8'));
            INSERT INTO cp6_stock_posting_v1.control_ranges
                (tenant_id,subject_id,revision,ordinal,binding_id,state,root_id,range_from,range_to,change)
            VALUES ({db.CurrentTenantId},{control.Subject},{revision},0,{control.Binding},{control.State},{root},{left},{right},{change})
            """);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060_late_release_cannot_clear_a_hold_at_the_group_cut()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var reader = server.Context(tenant);
        await using var writer = server.Context(tenant);
        var root = Guid.NewGuid();
        var hold = new StockControlBindingV1(Guid.NewGuid(), Guid.NewGuid(), "HOLD");
        await Change(writer, root, hold, 1);
        await using var tx = await reader.Database.BeginTransactionAsync();
        await using var late = await writer.Database.BeginTransactionAsync();
        await Change(writer, root, hold, -1, 2);
        var plan = await Plan(reader, [root]);
        var cut = await plan.Capture(reader.Stocks, [], default);
        await late.CommitAsync();
        Assert.Contains((await StockControlRangesV1.Read(reader, Line(root).Spans[0], default, cut.Committed))
            .SelectMany(s => s.Current), c => c == hold);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            cut.Check([(Line(root), [])], default));
        Assert.Equal("STOCK_RANGE_RESTRICTED", error.Message);
        await StockControlRangesV1.CheckPosting(reader, Line(root), [], default);
        await tx.RollbackAsync();
    }

    private static StockPostingSourceCutV1 Execution(Guid[] roots, params Guid[] claims)
    {
        var source = new StockSourceCanonicalV1("SIMULATED-MOVE", "move");
        var grant = new FulfilmentRefV1(source.Producer, "grant", "1", new string('a', 64));
        return new(source, source, "POSTING", grant, new string('b', 64), new string('c', 64),
            [new(new(source.Producer, "line", "MOVE"), grant, new("EA", "1"), "10", "10")], roots, claims);
    }

    private static Task<StockMoveLockPlanV1> Plan(CP6Context db, Guid[] roots, params Guid[] claims) =>
        StockMoveLockPlanV1.Hold(db, _ => Task.FromResult(new StockMoveAddressesV1(Execution(roots, claims), [])), default);

    [CurrentPermissionPostgresFact]
    public async Task WP1060_savepoint_release_outer_rollback_and_new_hold_are_not_grants()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var db = server.Context(tenant);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var hold = new StockControlBindingV1(Guid.NewGuid(), Guid.NewGuid(), "HOLD");
        await Change(db, second, hold, 1);
        var a = Line(first);
        var b = Line(second, "B");
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var plan = await Plan(db, [first, second]);
            async Task Restricted()
            {
                var cut = await plan.Capture(db.Stocks, [], default);
                var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => cut.Check([(a, []), (b, [])], default));
                Assert.Equal("STOCK_RANGE_RESTRICTED", failure.Message);
            }
            await tx.CreateSavepointAsync("release_hold");
            await Change(db, second, hold, -1, 2);
            await Restricted();
            await tx.ReleaseSavepointAsync("release_hold");
            await Restricted();
            await tx.RollbackAsync();
        }
        Assert.Equal(1, await StockQuantityControlV1.CurrentRevision(db, hold.Subject, default));
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("place_hold");
            await Change(db, first, new(Guid.NewGuid(), Guid.NewGuid(), "HOLD"), 1);
            var plan = await Plan(db, [first]);
            var staged = await plan.Capture(db.Stocks, [], default);
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => staged.Check([(a, [])], default));
            Assert.Equal("STOCK_RANGE_RESTRICTED", failure.Message);
            await tx.RollbackToSavepointAsync("place_hold");
            var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => staged.Check([(a, [])], default));
            Assert.Equal("LOCK_PLAN_UNPROVEN", stale.Message);
            await tx.RollbackAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060_discovery_locks_undeclared_controls_and_refuses_a_new_subject_after_lock()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var db = server.Context(tenant);
        await using var writer = server.Context(tenant);
        var root = Guid.NewGuid();
        var hold = new StockControlBindingV1(Guid.NewGuid(), Guid.NewGuid(), "HOLD");
        await Change(writer, root, hold, 1);
        await using var tx = await db.Database.BeginTransactionAsync();
        var count = 0;
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            StockMoveLockPlanV1.Hold(db, async _ =>
            {
                if (++count == 2)
                {
                    // 执行、叶、额度、根及未申报的 Hold，必须在第二次定位之前都已持有。
                    Assert.Equal(5, await db.Database.SqlQueryRaw<int>("""
                        SELECT count(*)::int AS "Value" FROM pg_catalog.pg_locks
                        WHERE pid=pg_backend_pid() AND granted AND locktype='advisory' AND objsubid=1
                        """).SingleAsync());
                    await Change(writer, root, new(Guid.NewGuid(), Guid.NewGuid(), "RESERVED"), 1);
                }
                return new(Execution([root]), []);
            }, default));
        Assert.Equal("LOCK_PLAN_UNPROVEN", error.Message);
        Assert.Equal(2, count);
        await tx.RollbackAsync();
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.source_uses WHERE tenant_id={db.CurrentTenantId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060_claim_must_match_every_half_open_slice_revision_and_binding()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var db = server.Context(tenant);
        var root = Guid.NewGuid();
        var claim = new StockControlBindingV1(Guid.NewGuid(), Guid.NewGuid(), "ALLOCATED");
        var hold = new StockControlBindingV1(Guid.NewGuid(), Guid.NewGuid(), "HOLD");
        await Change(db, root, claim, 1);
        await Change(db, root, hold, 1, left: 7, right: 8);
        var selected = new StockPostingClaimV1(claim.Subject, claim.Binding, "1", [new(root, "3", "7")], claim.State);
        var line = Line(root, to: "7");
        await using var tx = await db.Database.BeginTransactionAsync();
        var plan = await Plan(db, [root], claim.Subject);
        var cut = await plan.Capture(db.Stocks, [], default);
        await cut.Check([(line, [selected])], default);
        var sameId = Guid.Parse(root.ToString("N").ToUpperInvariant());
        await cut.Check([(Line(sameId, "A", "0", "3"), []), (Line(root, "B", "3", "7"), [selected])], default);
        foreach (var wrong in new[] { selected with { BindingId = Guid.NewGuid() }, selected with { State = "RESERVED" },
                     selected with { Spans = [new(root, "3", "7"), new(root, "4", "6")] },
                     selected with { Spans = [new(root, "3", "6.99999999")] },
                     selected with { Spans = [new(root, "2.99999999", "7")] } })
        {
            var mismatch = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => cut.Check([(line, [wrong])], default));
            Assert.Equal("STOCK_CLAIM_BINDING_MISMATCH", mismatch.Message);
        }
        var version = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            cut.Check([(line, [selected with { Revision = "2" }])], default));
        Assert.Equal("STOCK_CLAIM_VERSION_CONFLICT", version.Message);
        var omitted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => cut.Check([(line, [])], default));
        Assert.Equal("LOCK_PLAN_UNPROVEN", omitted.Message);
        var overlap = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            cut.Check([(line, [selected]), (Line(root, "B", "6", "8"), [])], default));
        Assert.Equal("STOCK_ROOT_POSITION_MISMATCH", overlap.Message);
        var frozen = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            cut.Check([(Line(root), [selected])], default));
        Assert.Equal("STOCK_RANGE_RESTRICTED", frozen.Message);
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060_201_pools_share_one_database_cut_and_late_or_staged_claims_cannot_authorize()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var reader = server.Context(tenant);
        await using var writer = server.Context(tenant);
        var rows = Enumerable.Range(0, 201).Select(i => new CP6.Entity.DomainModels.Wms.Stock
        {
            WarehouseCd = "W01", LocationCd = "L1", ProductCd = $"M{i}", LotNo = "MOVE",
            PhysicalQty = 10, AvailableQty = 10, UnitCd = "EA"
        }).ToArray();
        reader.Stocks.AddRange(rows);
        await reader.SaveChangesAsync();
        reader.ChangeTracker.Clear();
        var ids = rows.Select(r => r.Id).ToArray();
        var roots = ids.Select(_ => Guid.NewGuid()).ToArray();
        var subject = new StockControlBindingV1(Guid.NewGuid(), Guid.NewGuid(), "RESERVED");
        var grant = new StockPostingClaimV1(subject.Subject, subject.Binding, "1", [new(roots[^1], "3", "7")], subject.State);
        var lines = roots.Select((root, i) => (Effect: Line(root, $"L{i}"),
            Claims: i == roots.Length - 1 ? new[] { grant } : Array.Empty<StockPostingClaimV1>())).ToArray();

        await using (var tx = await reader.Database.BeginTransactionAsync())
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var plan = await Plan(reader, roots, subject.Subject);
            var cut = await plan.Capture(reader.Stocks.AsNoTracking(), ids.Reverse().ToArray(), default);
            clock.Stop();
            Assert.Equal(201, cut.Pools.Length);
            Assert.All(cut.Pools, p => Assert.Equal(10m, p.Physical));
            Assert.Single(cut.Pools.Select(p => (p.Snapshot, p.ObservedAt)).Distinct());
            var locks = await reader.Database.SqlQueryRaw<int>("""
                SELECT count(*)::int AS "Value" FROM pg_catalog.pg_locks
                WHERE pid=pg_backend_pid() AND granted AND locktype='advisory' AND mode='ExclusiveLock' AND objsubid=1
                """).SingleAsync();
            Assert.Equal(205, locks);
            output.WriteLine($"201 池，单快照，咨询锁 {locks}，预锁及切点 {clock.Elapsed.TotalMilliseconds:F1} 毫秒");
            var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                plan.Capture(reader.Stocks.Where(s => s.Id != ids[0]), ids, default));
            Assert.Equal(404, hidden.Status);
            var tooMany = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                plan.Capture(reader.Stocks, Enumerable.Range(0, 1001).Select(_ => Guid.NewGuid()).ToArray(), default));
            Assert.Equal(("STOCK_ATOMIC_GROUP_TOO_LARGE", 413), (tooMany.Message, tooMany.Status));

            // 模拟旁路写者在切点后才提交。旧切点不能把新版本当成当前批准。
            await Change(writer, roots[^1], subject, 1);
            var late = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => cut.Check(lines, default));
            Assert.Equal("STOCK_CLAIM_VERSION_CONFLICT", late.Message);
            await tx.RollbackAsync();
        }
        await using (var tx = await reader.Database.BeginTransactionAsync())
        {
            var plan = await Plan(reader, roots, subject.Subject);
            var cut = await plan.Capture(reader.Stocks, ids, default);
            await cut.Check(lines.Reverse().ToArray(), default);
            await tx.RollbackAsync();
        }
        await using (var tx = await reader.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("own_grant");
            var own = subject with { Subject = Guid.NewGuid() };
            await Change(reader, roots[0], own, 1);
            await tx.ReleaseSavepointAsync("own_grant");
            var plan = await Plan(reader, [roots[0]], own.Subject);
            var cut = await plan.Capture(reader.Stocks, [ids[0]], default);
            var staged = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                cut.Check([(lines[0].Effect, [grant with { ClaimId = own.Subject, Spans = [new(roots[0], "3", "7")] }])], default));
            Assert.Equal("STOCK_CLAIM_VERSION_CONFLICT", staged.Message);
            await tx.RollbackAsync();
        }
    }
}
