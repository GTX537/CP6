using System.Data;
using System.Data.Common;
using System.Reflection;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0903_Qap_directory_reacquires_physical_locks_after_savepoint_rollback()
    {
        var locks = new QapLockCommands();
        await using var h = await SeedPolicy(locks);
        await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var current = new QualityCurrentStoreV1(h.Db, ScopeEnvironment, "REAL");
        var policy = new QualityPolicyStoreV1(h.Db, ScopeEnvironment, "REAL");
        var domain = new EngineeringSourceRefV1("SIMULATED_WP0903_LOCK_PROBE", Guid.NewGuid(), "1", new string('a',64));
        var family = new QualityFamilyKeyV1(domain, "IQC");
        var retained = new QualityFamilyKeyV1(domain with { Id = Guid.NewGuid() }, "IQC");
        var before = await AdvisoryLocks();
        await current.HoldDirectory(retained, false, default);
        Assert.Equal(before + 1, await AdvisoryLocks());
        await tx.CreateSavepointAsync("qap_before_roots");
        current.RequireSourcePrefix();
        await current.HoldDirectory(family, true, default);
        await policy.Lock(false, default);
        Assert.Equal(before + 3, await AdvisoryLocks());
        Assert.Equal("QAP_LOCK_PLAN_REQUIRED", Assert.Throws<OrderPriceCorrectionException>(current.RequireSourcePrefix).Message);

        await tx.RollbackToSavepointAsync("qap_before_roots");
        Assert.Equal(before + 1, await AdvisoryLocks());
        var prefix = Record.Exception(() => current.RequireSourcePrefix());
        await current.HoldDirectory(retained, false, default);
        await current.HoldDirectory(family, true, default);
        var after = await AdvisoryLocks();
        await policy.Lock(false, default);
        output.WriteLine($"基数 {before}，保存点前 {before + 1}，保存点后 {before + 3}，回滚后重取目录 {after}，前缀检查 {prefix?.Message ?? "通过"}。");
        Assert.True(prefix == null && after == before + 2,
            $"保存点回滚后应允许重入并重新取得物理目录锁。前缀检查 {prefix?.Message}，目录锁总量 {after}。");
        Assert.Equal(before + 3, await AdvisoryLocks());
        Assert.Equal([1, 2, 2], locks.Roots.Values);

        Task<int> AdvisoryLocks() => h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_catalog.pg_locks
            WHERE pid=pg_catalog.pg_backend_pid() AND locktype='advisory' AND granted
            """).SingleAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0903_Qap_lock_counts_match_main_without_savepoint()
    {
        var locks = new QapLockCommands();
        await using var h = await SeedPolicy(locks);
        await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var current = new QualityCurrentStoreV1(h.Db, ScopeEnvironment, "REAL");
        var policy = new QualityPolicyStoreV1(h.Db, ScopeEnvironment, "REAL");
        var domain = new EngineeringSourceRefV1("SIMULATED_WP0903_LOCK_PROBE", Guid.NewGuid(), "1", new string('a',64));
        var family = new QualityFamilyKeyV1(domain, "IQC");
        current.RequireSourcePrefix();
        await current.HoldDirectory(family, true, default);
        await current.HoldDirectory(family, false, default);
        await policy.Lock(false, default);
        await current.HoldDirectory(family, true, default);
        Assert.Equal("QAP_LOCK_PLAN_REQUIRED", Assert.Throws<OrderPriceCorrectionException>(current.RequireSourcePrefix).Message);
        output.WriteLine($"无保存点取锁 SQL 次数，目录 {locks.Roots.Values.First()}，catalog {locks.Roots.Values.Last()}。");
        Assert.Equal([1, 1], locks.Roots.Values);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0903_R6_B3_catalog_reentry_matches_main_lock_sql()
    {
        var locks = new QapLockCommands();
        await using var h = await SeedPolicy(locks);
        var policy = new QualityPolicyStoreV1(h.Db, ScopeEnvironment, "REAL");
        var observed = new List<(string Sql, string Address)>();
        var expected = new List<(string Sql, string Address)>();
        var errors = new List<Exception?>();
        foreach (var modes in new[] { new[] { false, false }, new[] { false, true } })
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            locks.Commands.Clear();
            foreach (var write in modes)
                errors.Add(await Record.ExceptionAsync(() => policy.Lock(write, default)));
            Assert.NotEmpty(locks.Commands);
            var address = locks.Commands[0].Address;
            output.WriteLine($"catalog 地址 {address}，模式 [{string.Join(", ", modes)}]：SQL {locks.Commands.Count} 次，返回 [{string.Join(", ", errors.TakeLast(modes.Length).Select(e => e?.Message ?? "成功"))}]。");
            observed.AddRange(locks.Commands);
            await tx.RollbackAsync();

            locks.Commands.Clear();
            // 按主线的物理 SQL 逐次执行，捕获同连接上的 SQL 与绑定参数。
            await using var reference = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            foreach (var write in modes)
                await (write
                    ? h.Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({address},0))")
                    : h.Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.pg_advisory_xact_lock_shared(pg_catalog.hashtextextended({address},0))"));
            expected.AddRange(locks.Commands);
            await reference.RollbackAsync();
        }
        Assert.Equal(expected, observed);
        Assert.All(errors, error => Assert.Null(error));
    }

    private sealed class QapLockCommands : DbCommandInterceptor
    {
        internal Dictionary<string, int> Roots { get; } = [];
        internal List<(string Sql, string Address)> Commands { get; } = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT pg_catalog.pg_advisory_xact_lock", StringComparison.Ordinal)
                && command.Parameters.Count == 1 && command.Parameters[0].Value is string root)
            {
                Roots[root] = Roots.GetValueOrDefault(root) + 1;
                Commands.Add((command.CommandText, root));
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0903_Qap_legacy_isolation_control_on_posted_purchase_40()
    {
        // 复用 WP07-16 的未修改夹具。采购、入库、库存、Scope 和 QAP 均为产品服务。
        var fixture = new PurchaseReceiptAdmissionPostgreSqlTests(server, output);
        var create = typeof(PurchaseReceiptAdmissionPostgreSqlTests)
            .GetMethod("CreatePurchase", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var work = (Task)create.Invoke(fixture, [false, Array.Empty<IInterceptor>()])!;
        await work;
        await using var purchase = (IAsyncDisposable)work.GetType().GetProperty("Result")!.GetValue(work)!;
        T FixturePart<T>(string name) => (T)purchase.GetType().GetProperty(name)!.GetValue(purchase)!;
        var h = FixturePart<Harness>("H");
        var gr = FixturePart<GoodsReceiptProviderV1>("Gr");
        var inbound = FixturePart<InboundReceiptProtocolV1>("Inbound");
        var receipt = FixturePart<GoodsReceiptViewV1>("Receipt");
        var permit = FixturePart<Guid>("Permit");
        var part = Assert.Single(receipt.Parts);
        Assert.Equal("READY", (await inbound.PreparePurchaseAsync(receipt.Id, permit, receipt.ScopeTag, default)).Status);
        var posted = await inbound.PostPurchaseAsync(receipt.Id, permit, default);
        Assert.Equal("POSTED", posted.Status);
        Assert.Equal(40m, InboundReceiptContractV1.Quantity(Assert.Single(posted.StockResult!.Result!.Roots).Quantity));

        await EngineeringAction(h, OperationsOwnerV1.Quality, "query");
        var owner = PolicyAuthority(h);
        var files = new ContentStore();
        var fence = ScopeFence(h);
        var baseline = Baselines(h, files);
        var qap = new QualityPolicyOwnerV1(h.Db, owner, fence, new("REAL"), Specifications(h, files),
            baseline, new(h.Db,owner,fence,baseline,new("REAL")), Documents(h,files), populationSources: [gr]);
        GoodsReceiptPolicyLeafV1 original;
        await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthenticationCompletionGateV1.AcquireAsync(h.Db, default);
            var reader = await Reader();
            original = (await gr.HoldActualQualityBasisWithinOwnerAsync(reader, ScopeEnvironment, receipt.Id, part.Id, default))!;
            Assert.NotNull(original);
            Assert.Equal(40m, InboundReceiptContractV1.Quantity(original.Commercial.Original.ReceiptQuantity));
            var mapped = await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => Map(reader, original));
            var overall = await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => Enlist(reader, original));
            Assert.Equal("SCOPE_TRANSACTION_REQUIRED", mapped.Message);
            Assert.Equal("SCOPE_TRANSACTION_REQUIRED", overall.Message);
            output.WriteLine($"实际 GR 已实收叶数量 40。Serializable 下 GR 可读，旧 QAP 映射与总体分别返回 {mapped.Message} 和 {overall.Message}。");
            await tx.RollbackAsync();
        }

        await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var reader = await Reader();
            var mapped = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Map(reader, original));
            var overall = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Enlist(reader, original));
            Assert.Equal("QAP_SOURCE_UNAVAILABLE", mapped.Message);
            Assert.Equal("QAP_SOURCE_UNAVAILABLE", overall.Message);
            output.WriteLine($"ReadCommitted 下旧 QAP 映射与总体分别返回 {mapped.Message} 和 {overall.Message}。");
            await tx.RollbackAsync();
        }
        var request = original.Commercial.Original;
        var rawQuantity = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => qap.ResolvePurchaseAsync(request, default));
        Assert.Equal((400, "QAP_QUANTITY_INVALID"), (rawQuantity.Status, rawQuantity.Message));
        var fixturePopulation = Assert.Throws<OrderPriceCorrectionException>(() =>
            QualityEffectCoordinatesV1.Population(original.Population.Population, original.Mapping, amount => amount));
        Assert.Equal((400, "QAP_QUANTITY_INVALID"), (fixturePopulation.Status, fixturePopulation.Message));
        output.WriteLine($"模拟专业适配器传入采购格式数量 {request.ReceiptQuantity}。旧 QAP 公开校验和原总体坐标计算均按现有合同拒绝。");
        var publiclyResolved = await qap.ResolvePurchaseAsync(request with { ReceiptQuantity = "40" }, default);
        Assert.Equal("UNKNOWN", publiclyResolved.Mode);
        Assert.Equal("QAP_SOURCE_UNAVAILABLE", Assert.Single(publiclyResolved.Missing));
        output.WriteLine($"公开采购入口接受规范数量 40，按旧 GR 回调返回 {publiclyResolved.Mode}／{Assert.Single(publiclyResolved.Missing)}。");

        async Task<OperationsAccessV1> Reader() =>
            new(h.Db, owner, await owner.AuthorityAsync(OperationsOwnerV1.Quality, "query", default));
        Task<QualityPolicyOwnerV1.Mapped> Map(OperationsAccessV1 reader, GoodsReceiptPolicyLeafV1 basis) =>
            qap.ResolveMappedSourceAsync(h.Db, reader, basis.Population.Source, basis.Population.Control, part.Id.ToString("D"),
                [new("0","40")], null, true, default);
        Task<QualityPolicyResolutionV1> Enlist(OperationsAccessV1 reader, GoodsReceiptPolicyLeafV1 basis) =>
            qap.EnlistSourceAsync(h.Db, reader, basis.Population.Source, basis.Population.Control, default);
    }
}
