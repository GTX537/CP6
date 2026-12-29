using System.Runtime.CompilerServices;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Wms.StockKernel;

// 只在库存外层持有。不能把采购来源核对结果当作移动许可或质量 Use。
internal sealed class StockMoveAdmissionV1
{
    internal sealed record Birth(Guid Root, Guid Receipt, string Line, Guid Operation, byte[] Basis);
    private static readonly ConditionalWeakTable<IDbContextTransaction, CommitCheck> CommitChecks = new();
    private sealed class CommitCheck(OperationsAccessV1 parent, ReturnStockPlanRefV1 intent, string plan,
        StockMoveAdmissionV1 first)
    {
        private StockMoveAdmissionV1 current = first;

        internal Task VerifyAsync(CancellationToken ct) => current.RecheckAsync(ct);

        internal async Task RegisterAsync(CP6Context db, OperationsAccessV1 access, ReturnStockPlanRefV1 requested,
            string planned, StockMoveAdmissionV1 next, CancellationToken ct)
        {
            if (!ReferenceEquals(parent, access) || intent != requested || plan != planned || current.birthsDigest != next.birthsDigest)
                throw StockProfileRegistryV1.Unproven();
            // 内层保存点可能只撤销后一次取批。原登记仍在时，不能把终检改绑到更晚的标记。
            if (await current.HasMarkerAsync(db, ct)) await current.RecheckAsync(ct);
            else current = next;
        }
    }

    private readonly string marker;
    private readonly string birthsDigest;
    private readonly Func<Guid[], CancellationToken, Task<StockMoveRestrictionsV1>> verify;
    internal sealed record QualityBasis(Guid Root, Guid Part, Guid? TaskId, FulfilmentRefV1 Original,
        string MappingDigest, string DecisionDigest, string FamilyDigest);
    internal IReadOnlyList<QualityBasis> Quality { get; }

    private StockMoveAdmissionV1(string marker, string birthsDigest, QualityBasis[] quality,
        Func<Guid[], CancellationToken, Task<StockMoveRestrictionsV1>> verify)
        => (this.marker, this.birthsDigest, Quality, this.verify) = (marker, birthsDigest, Array.AsReadOnly(quality), verify);

    // 只读原有 OwnerAdmissionLocksV1 登记。探测回退不能补回已失效的标记。
    private Task<bool> HasMarkerAsync(CP6Context db, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT coalesce(nullif(pg_catalog.current_setting('cp6.owner_admission_locks_v1', true), '')::jsonb
                ? {marker}, false) AS "Value"
            """).SingleAsync(ct);

    // 只接收 CompleteAsync 已完整复核的批次。取批失败时保留旧终检，让外层拒绝提交。
    internal Task RegisterAtCommitAsync(CP6Context db, OperationsAccessV1 parent, ReturnStockPlanRefV1 intent,
        string planned, CancellationToken ct)
    {
        OperationsOwnerV1.RequireStockRoot(db, parent);
        var outer = db.Database.CurrentTransaction ?? throw StockProfileRegistryV1.NativeRequired();
        if (CommitChecks.TryGetValue(outer, out var check))
            return check.RegisterAsync(db, parent, intent, planned, this, ct);
        check = new(parent, intent, planned, this);
        CommitChecks.Add(outer, check);
        parent.AtCommit(t =>
        {
            OperationsOwnerV1.RequireStockRoot(db, parent);
            return check.VerifyAsync(t);
        });
        return Task.CompletedTask;
    }

    internal static async Task<Birth[]> Locate(CP6Context db, Guid[] roots, string snapshot, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<Birth>($"""
            SELECT b.root_id AS "Root",r.intent_id AS "Receipt",b.line_key AS "Line",
                   b.terminal_id AS "Operation",b.source_basis AS "Basis"
            FROM cp6_stock_posting_v1.root_identities b
            JOIN cp6_stock_posting_v1.results r ON (b.tenant_id,b.terminal_owner,b.terminal_id)=(r.tenant_id,r.owner,r.terminal_id)
            JOIN cp6_stock_posting_v1.executions e
              ON (b.tenant_id,b.terminal_owner,b.terminal_id)=(e.tenant_id,e.terminal_owner,e.terminal_id)
            WHERE b.tenant_id={db.CurrentTenantId} AND b.root_id=ANY({roots})
              AND b.terminal_owner={StockPlanContractV1.Owner} AND e.producer={GoodsReceiptWireV1.Producer}
              AND e.write_kind='POSTING' AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
              AND convert_from(r.original_intent,'UTF8')::jsonb->'manifest'->>'postingKind'='RECEIPT'
            ORDER BY b.root_id
            """).ToArrayAsync(ct);
        if (rows.Length == 0 || !rows.Select(r => r.Root).SequenceEqual(roots) ||
            rows.Any(b => b.Receipt == Guid.Empty || !Guid.TryParse(b.Line, out var id) || id == Guid.Empty) ||
            rows.Select(b => Guid.Parse(b.Line)).Distinct().Count() != rows.Length) throw Hidden();
        if (rows.Select(r => r.Receipt).Distinct().Count() > 500) throw StockMoveLockPlanV1.TooLarge();
        return rows;
    }

    internal static async Task<StockMoveAdmissionV1> CompleteAsync(CP6Context db, OperationsAccessV1 reader,
        Birth[] births, InboundReceiptProtocolV1.MoveOriginals originals, QualityBasis[] evidence,
        Func<StockCommittedCutV1, CancellationToken, Task> quality,
        CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction ?? throw StockProfileRegistryV1.NativeRequired();
        var marker = $"stock-move/{db.CurrentTenantId:D}/{Guid.NewGuid():D}";
        await OwnerAdmissionLocksV1.Hold(db, marker, () => Task.CompletedTask, ct);
        var roots = births.Select(b => b.Root).ToArray();
        var digest = RmaFormalStoreV1.Digest(births);
        var held = new StockMoveAdmissionV1(marker, digest, evidence, async (pools, t) =>
        {
            if (!ReferenceEquals(transaction, db.Database.CurrentTransaction)) throw StockProfileRegistryV1.NativeRequired();
            // 最后一层的登记已回退时，旧批不得在任务头后尝试补锁。须从采购前缀重新进入。
            await OwnerAdmissionLocksV1.Hold(db, marker, () => throw StockProfileRegistryV1.Unproven(), t);
            var restrictions = await originals.Locks.Capture(reader.InventoryStocks(), pools, t, requireHeld: true);
            var cut = restrictions.Committed.For(db);
            await StockIqcStoreV1.RequireReadableHistory(db, reader, roots, restrictions.Committed, t);
            if (RmaFormalStoreV1.Digest(await Locate(db, roots, cut, t)) != digest) throw Hidden();
            await originals.Verify(cut, t);
            await reader.ValidateFinalAsync(t);
            await quality(restrictions.Committed, t);
            return restrictions;
        });
        await held.RecheckAsync(ct);
        return held;
    }

    internal Task RecheckAsync(CancellationToken ct) => CaptureAsync([], ct);

    internal async Task<StockMoveRestrictionsV1> CaptureAsync(Guid[] pools, CancellationToken ct)
    {
        try { return await verify(pools, ct); }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
    }

    internal static OrderPriceCorrectionException Hidden() => new("NOT_FOUND_OR_NOT_VISIBLE", 404);
}
