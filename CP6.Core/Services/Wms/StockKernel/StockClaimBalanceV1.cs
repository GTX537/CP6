using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockClaimStateV1(Guid ClaimId, string Revision, string Status, StockClaimBalanceV1? Balance);

internal sealed record StockClaimBalanceV1(Guid ClaimId, decimal Granted, decimal Unbacked,
    decimal ReservedUnallocated, decimal AllocatedUnpicked, decimal PickedNotIssued, decimal ConsumedNet, decimal ReleasedNet)
{
    internal decimal OpenBacked => ReservedUnallocated + AllocatedUnpicked + PickedNotIssued;

    private sealed record Amounts(string? Granted, string? Unbacked, decimal Reserved, decimal Allocated, decimal Picked,
        decimal Consumed, decimal Released);

    internal static async Task<StockClaimBalanceV1?> Read(CP6Context db, Guid claim, StockCommittedCutV1 cut, CancellationToken ct)
        => await Evaluate(db, claim, cut.For(db), ct);

    internal static Task<Guid[]> AffectedPools(CP6Context db, Guid claim, StockCommittedCutV1 cut, CancellationToken ct)
    {
        var snapshot = cut.For(db);
        return db.Database.SqlQuery<Guid>($"""
            SELECT (p.value->>'poolId')::uuid AS "Value" FROM cp6_stock_posting_v1.action_results a
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            CROSS JOIN LATERAL jsonb_array_elements(convert_from(a.body,'UTF8')::jsonb->'pools') p(value)
            WHERE a.tenant_id={db.CurrentTenantId} AND a.subject_id={claim}
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            UNION
            SELECT w.pool_id FROM cp6_stock_posting_v1.claim_spends s
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            JOIN cp6_stock_posting_v1.legs l USING(tenant_id,terminal_owner,terminal_id,line_key)
            JOIN cp6_stock_posting_v1.pool_writes w USING(tenant_id,movement_id)
            WHERE s.tenant_id={db.CurrentTenantId} AND s.claim_id={claim}
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            """).ToArrayAsync(ct);
    }

    // 用本次拟写的事实校验提交不变量。此处结果只用于校验，不作为已提交状态披露。
    internal static async Task RequireConserved(CP6Context db, Guid claim, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw RmaFormalStoreV1.Error("NATIVE_QUANTITY_UOW_REQUIRED", 503);
        if (await Evaluate(db, claim, null, ct) is null)
            throw RmaFormalStoreV1.Error("STOCK_CLAIM_LEDGER_MISMATCH", 409);
    }

    private static async Task<StockClaimBalanceV1?> Evaluate(CP6Context db, Guid claim, string? snapshot, CancellationToken ct)
    {
        var amounts = await db.Database.SqlQuery<Amounts>($"""
            WITH actions AS (
              SELECT a.revision,e.write_kind,convert_from(a.body,'UTF8')::jsonb AS receipt,
                     convert_from(a.original_intent,'UTF8')::jsonb->'request'->'input' AS intent
              FROM cp6_stock_posting_v1.action_results a
              JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
              WHERE a.tenant_id={db.CurrentTenantId} AND a.subject_id={claim} AND starts_with(e.write_kind,'CLAIM_')
                AND ({snapshot}::text IS NULL OR (e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)))
            ), spends AS (
              SELECT s.state,(s.range_to-s.range_from)*
                     (CASE WHEN s.reverses_issue IS NULL THEN 1 ELSE -1 END) AS amount
              FROM cp6_stock_posting_v1.claim_spends s
              JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
              WHERE s.tenant_id={db.CurrentTenantId} AND s.claim_id={claim}
                AND ({snapshot}::text IS NULL OR (e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)))
            ), backing AS (
              SELECT c.state,(c.range_to-c.range_from)*c.change AS amount
              FROM cp6_stock_posting_v1.control_ranges c JOIN actions a USING(revision)
              WHERE c.tenant_id={db.CurrentTenantId} AND c.subject_id={claim}
              UNION ALL SELECT state,-amount FROM spends
            )
            SELECT
              (SELECT intent->>'grantedQuantity' FROM actions WHERE write_kind='CLAIM_CREATE') AS "Granted",
              (SELECT receipt->>'unbacked' FROM actions ORDER BY revision DESC LIMIT 1) AS "Unbacked",
              coalesce(sum(amount) FILTER (WHERE state='RESERVED'),0) AS "Reserved",
              coalesce(sum(amount) FILTER (WHERE state='ALLOCATED'),0) AS "Allocated",
              coalesce(sum(amount) FILTER (WHERE state='PICKED'),0) AS "Picked",
              (SELECT coalesce(sum(amount),0) FROM spends) AS "Consumed",
              (SELECT coalesce(sum((intent->>'quantity')::numeric),0) FROM actions WHERE write_kind='CLAIM_RELEASE') AS "Released"
            FROM backing
            """).SingleAsync(ct);
        if (amounts.Granted is null || amounts.Unbacked is null) return null;
        var result = new StockClaimBalanceV1(claim, StockRmaPostingV1.Number(amounts.Granted), StockRmaPostingV1.Number(amounts.Unbacked),
            amounts.Reserved, amounts.Allocated, amounts.Picked, amounts.Consumed, amounts.Released);
        if (result.Unbacked < 0 || result.ReservedUnallocated < 0 || result.AllocatedUnpicked < 0 ||
            result.PickedNotIssued < 0 || result.ConsumedNet < 0 || result.ReleasedNet < 0 ||
            result.Granted != result.Unbacked + result.OpenBacked + result.ConsumedNet + result.ReleasedNet)
            return null;
        return result;
    }
}
