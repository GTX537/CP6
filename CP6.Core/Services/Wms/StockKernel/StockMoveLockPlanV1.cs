using System.Data;
using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Wms.StockKernel.StockProfileRegistryV1;

namespace CP6.Core.Services.Wms.StockKernel;

// 由来源参加者定位并验证。原地址仅预占资源，不能作为本次扣费或移动许可。
internal sealed record StockMoveAddressesV1(StockPostingSourceCutV1 Execution, StockPostingSourceCutV1[] Originals);

internal sealed class StockMoveLockPlanV1
{
    private sealed record Member(Guid Root, Guid Subject);
    private sealed record Layout(long[] Keys, string Evidence, Guid[] Roots, Guid[] Claims);

    private readonly CP6Context db;
    private readonly Guid tenant;
    private readonly IDbContextTransaction outer;
    private readonly Func<CancellationToken, Task<StockMoveAddressesV1>> locate;
    private readonly Layout layout;

    private StockMoveLockPlanV1(CP6Context db, IDbContextTransaction outer,
        Func<CancellationToken, Task<StockMoveAddressesV1>> locate, Layout layout)
        => (this.db, tenant, this.outer, this.locate, this.layout) = (db, db.CurrentTenantId, outer, locate, layout);

    internal static Exception TooLarge() => RmaFormalStoreV1.Error("STOCK_ATOMIC_GROUP_TOO_LARGE", 413);
    private static Exception Mismatch() => RmaFormalStoreV1.Error("SOURCE_BINDING_MISMATCH", 400);

    // 保留旧入口的原始地址数、校验顺序和登记前 10000 项限制。
    internal static Task Precollect(CP6Context db, IReadOnlyCollection<StockPostingSourceCutV1> batch, CancellationToken ct)
    {
        if (batch.Count is 0 or > 500) throw Mismatch();
        return StockProfileExecutorV1.HoldPostingSources(db, Keys(db, batch).ToArray(), ct);
    }

    private static IEnumerable<long> Keys(CP6Context db, IEnumerable<StockPostingSourceCutV1> addresses) =>
        addresses.SelectMany(c => StockPostingSourceLedgerV1.RequiredLocks(db, c));

    // 五类键共用原物理登记。偏移有符号长整型的符号位后，十六进制字典序即原 SQL 取锁序。
    internal static long[] Order(long[] keys)
    {
        var uses = keys.Select((key, index) =>
        {
            var address = key.ToString(CultureInfo.InvariantCulture);
            var order = unchecked((ulong)(key - long.MinValue)).ToString("X16", CultureInfo.InvariantCulture);
            return new StockResourceUse("source/" + index.ToString(CultureInfo.InvariantCulture),
                new("pg_advisory_xact_lock", address), new(StockResourceStage.Canonical, 0, StockPlanContractV1.Owner, order),
                StockResourceMode.Exclusive);
        }).ToArray();
        return StockResourceRegistrationV1.Collect(uses.Select(u => u.Alias).ToArray(), uses, [])
            .Select(resource => long.Parse(resource.Physical.RowKey, CultureInfo.InvariantCulture)).ToArray();
    }

    internal static async Task<StockMoveLockPlanV1> Hold(CP6Context db,
        Func<CancellationToken, Task<StockMoveAddressesV1>> locate, CancellationToken ct)
    {
        var outer = db.Database.CurrentTransaction ?? throw NativeRequired();
        var tenant = db.CurrentTenantId;
        if (outer.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted) throw NativeRequired();
        var layout = await Discover(db, await locate(ct), ct);
        if (tenant != db.CurrentTenantId || !ReferenceEquals(outer, db.Database.CurrentTransaction)) throw NativeRequired();
        var plan = new StockMoveLockPlanV1(db, outer, locate, layout);
        await plan.Recheck(ct);
        return plan;
    }

    private static async Task<Layout> Discover(CP6Context db, StockMoveAddressesV1 sources, CancellationToken ct)
    {
        if (sources.Originals.Length > 500) throw TooLarge();
        var execution = sources.Execution;
        if (execution.WriteKind != "POSTING" || execution.RootIds is not { Length: > 0 }) throw Mismatch();
        var roots = execution.RootIds.Distinct().Order().ToArray();
        if (roots.Length > 2000) throw TooLarge();
        var claims = (execution.ControlIds ?? []).Distinct().Order().ToArray();
        var addresses = sources.Originals.Prepend(execution).ToArray();
        var keys = Keys(db, addresses).Distinct().Take(10001).ToHashSet();
        if (keys.Count > 10000) throw TooLarge();

        // 锁键相同也可能换了别名归属、额度版本或原件。按逻辑地址另核，输入排列不参与比较。
        var aliases = new Dictionary<StockSourceCanonicalV1, StockSourceCanonicalV1>();
        var proofs = new Dictionary<StockSourceCanonicalV1, string>();
        foreach (var address in addresses)
        {
            foreach (var name in new[] { address.Canonical, address.Transport })
                if (!aliases.TryAdd(name, address.Canonical) && aliases[name] != address.Canonical) throw Mismatch();
            var proof = StockPlanContractV1.Digest("STK-MOVE-ADDRESS/1", address with
            {
                RootIds = (address.RootIds ?? []).Distinct().Order().ToArray(),
                ControlIds = (address.ControlIds ?? []).Distinct().Order().ToArray(),
                Debits = address.Debits.OrderBy(d => d.Leaf.Producer, StringComparer.Ordinal)
                    .ThenBy(d => d.Leaf.OccurrenceKey, StringComparer.Ordinal)
                    .ThenBy(d => d.Leaf.EffectKey, StringComparer.Ordinal).ToArray()
            });
            if (!proofs.TryAdd(address.Transport, proof) && proofs[address.Transport] != proof) throw Mismatch();
        }

        // 按根反查，不能只锁调用方保留的 Claim。历史绑定也参与定位，是否仍有效留给切点裁决。
        var members = await db.Database.SqlQuery<Member>($"""
            SELECT root_id AS "Root", subject_id AS "Subject" FROM cp6_stock_posting_v1.control_ranges
            WHERE tenant_id={db.CurrentTenantId} AND root_id=ANY({roots})
            UNION
            SELECT root_id, claim_id FROM cp6_stock_posting_v1.claim_spends
            WHERE tenant_id={db.CurrentTenantId} AND root_id=ANY({roots})
            ORDER BY 1,2
            """).ToArrayAsync(ct);
        if (members.Length != 0)
        {
            var controls = members.Select(m => m.Subject).Distinct().ToArray();
            if (controls.Length > 10000) throw TooLarge();
            keys.UnionWith(StockPostingSourceLedgerV1.RequiredLocks(db, execution with { ControlIds = controls }));
            if (keys.Count > 10000) throw TooLarge();
        }
        var evidence = StockPlanContractV1.Digest("STK-MOVE-UNION/1", new
        {
            execution.Canonical, execution.Transport, Addresses = proofs.Values.Order(StringComparer.Ordinal), members
        });
        return new(keys.Order().ToArray(), evidence, roots, claims);
    }

    private void RequireOuter()
    {
        if (!ReferenceEquals(db.Database.CurrentTransaction, outer) || tenant != db.CurrentTenantId) throw NativeRequired();
    }

    private async Task<int> Recheck(CancellationToken ct, bool requireHeld = false)
    {
        RequireOuter();
        var generation = await StockProfileExecutorV1.HoldPostingSources(db, layout.Keys, ct, move: true, requireHeld: requireHeld);
        var current = await Discover(db, await locate(ct), ct);
        RequireOuter();
        if (current.Evidence != layout.Evidence || !current.Keys.SequenceEqual(layout.Keys)) throw Unproven();
        return generation;
    }

    internal async Task<StockMoveRestrictionsV1> Capture(IQueryable<Stock> readable, Guid[] pools, CancellationToken ct,
        bool requireHeld = false)
    {
        var generation = await Recheck(ct, requireHeld);
        async Task RequireLocks(CancellationToken token)
        {
            RequireOuter();
            if (await StockProfileExecutorV1.HoldPostingSources(db, layout.Keys, token, move: true, requireHeld: requireHeld) != generation)
                throw Unproven();
        }
        return await StockMoveRestrictionsV1.Capture(db, readable, pools, layout.Roots, layout.Claims, RequireLocks, ct);
    }
}
