using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockControlBindingV1(Guid Subject,Guid Binding,string State);
internal sealed record StockControlSliceV1(decimal Start,decimal End,StockControlBindingV1[] Current);
internal sealed record StockControlChangeV1(StockControlBindingV1 Control,ReturnStockSpanV1 Span,int Change);

internal static class StockControlRangesV1
{
    private sealed record ControlRow(Guid Subject,Guid Binding,string State,decimal Start,decimal End,int Change);
    private sealed record PhysicalRow(Guid Pool,int Ordinal,decimal Start,decimal End);

    internal static async Task<StockControlSliceV1[]> Read(CP6Context db,ReturnStockSpanV1 span,CancellationToken ct,
        StockCommittedCutV1? cut=null)
    {
        var left=StockRmaPostingV1.Number(span.From); var right=StockRmaPostingV1.Number(span.To);
        var snapshot=cut?.For(db);
        var rows=await db.Database.SqlQuery<ControlRow>($"""
            SELECT c.subject_id AS "Subject",c.binding_id AS "Binding",c.state AS "State",
                greatest({left},c.range_from) AS "Start",least({right},c.range_to) AS "End",c.change AS "Change"
            FROM cp6_stock_posting_v1.control_ranges c
            LEFT JOIN cp6_stock_posting_v1.action_results a USING(tenant_id,subject_id,revision)
            LEFT JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE c.tenant_id={db.CurrentTenantId} AND c.root_id={span.RootId} AND c.range_from<{right} AND c.range_to>{left}
              AND ({snapshot}::text IS NULL OR (e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)))
            UNION ALL
            SELECT s.claim_id,s.binding_id,s.state,greatest({left},s.range_from),least({right},s.range_to),
                   CASE WHEN s.reverses_issue IS NULL THEN -1 ELSE 1 END
            FROM cp6_stock_posting_v1.claim_spends s
            LEFT JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE s.tenant_id={db.CurrentTenantId} AND s.root_id={span.RootId} AND s.range_from<{right} AND s.range_to>{left}
              AND ({snapshot}::text IS NULL OR (e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)))
            """).ToArrayAsync(ct);
        var points=rows.SelectMany(r=>new[]{r.Start,r.End}).Append(left).Append(right).Distinct().Order().ToArray();
        var result=new List<StockControlSliceV1>();
        for(var i=1;i<points.Length;i++)
        {
            var states=new List<StockControlBindingV1>();
            foreach(var group in rows.Where(r=>r.Start<=points[i-1] && r.End>=points[i])
                        .GroupBy(r=>new StockControlBindingV1(r.Subject,r.Binding,r.State)))
            {
                var balance=group.Sum(r=>r.Change);
                if (balance is <0 or >1) throw RmaFormalStoreV1.Error("STOCK_CLAIM_LEDGER_MISMATCH",409);
                if (balance==1) states.Add(group.Key);
            }
            result.Add(new(points[i-1],points[i],states.ToArray()));
        }
        return result.ToArray();
    }

    internal static async Task<Dictionary<Guid,decimal>> Located(CP6Context db,ReturnStockSpanV1 span,CancellationToken ct)
    {
        var left=StockRmaPostingV1.Number(span.From); var right=StockRmaPostingV1.Number(span.To);
        var rows=await db.Database.SqlQuery<PhysicalRow>($"""
            SELECT w.pool_id AS "Pool",r.ordinal AS "Ordinal",greatest({left},r.range_from) AS "Start",
                least({right},r.range_to) AS "End" FROM cp6_stock_posting_v1.root_legs r
            JOIN cp6_stock_posting_v1.legs l USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
            JOIN cp6_stock_posting_v1.pool_writes w ON (w.tenant_id,w.movement_id)=(l.tenant_id,l.movement_id)
            WHERE r.tenant_id={db.CurrentTenantId} AND r.root_id={span.RootId} AND r.range_from<{right} AND r.range_to>{left}
            """).ToArrayAsync(ct);
        var points=rows.SelectMany(r=>new[]{r.Start,r.End}).Append(left).Append(right).Distinct().Order().ToArray();
        var amounts=new Dictionary<Guid,decimal>();
        for(var i=1;i<points.Length;i++)
        {
            var present=rows.Where(r=>r.Start<=points[i-1] && r.End>=points[i]).GroupBy(r=>r.Pool)
                .Select(g=>(Pool:g.Key,Balance:g.Sum(r=>r.Ordinal==0 ? -1 : 1))).Where(g=>g.Balance!=0).ToArray();
            if (present.Length!=1 || present[0].Balance!=1) throw RmaFormalStoreV1.Error("STOCK_ROOT_POSITION_MISMATCH",409);
            amounts[present[0].Pool]=amounts.GetValueOrDefault(present[0].Pool)+points[i]-points[i-1];
        }
        return amounts;
    }

    internal static async Task CheckPosting(CP6Context db,StockPostingLineEffectV1 effect,StockPostingClaimV1[] claims,
        CancellationToken ct,StockCommittedCutV1? cut=null)
    {
        var committed=cut??await StockCommittedCutV1.Capture(db,ct);
        foreach(var claim in claims)
        {
            var revision=await StockQuantityControlV1.CurrentRevision(db,claim.ClaimId,ct,committed);
            if (claim.Revision!=revision.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                cut!=null && (revision==0 || await StockQuantityControlV1.HasStagedAction(db,claim.ClaimId,ct) ||
                    revision!=await StockQuantityControlV1.CurrentRevision(db,claim.ClaimId,ct)))
                throw RmaFormalStoreV1.Error("STOCK_CLAIM_VERSION_CONFLICT",409);
        }
        foreach(var span in effect.Spans)
        {
            // 已提交区间决定是否可用。拟写区间也须一致，防止本事务内先解除再绕过控制。
            var effective=await Read(db,span,ct,committed);
            var pending=await Read(db,span,ct);
            foreach(var slice in effective.Concat(pending))
            {
                if (slice.Current.Any(b=>b.State=="HOLD")) throw RmaFormalStoreV1.Error("STOCK_RANGE_RESTRICTED",422);
                var points=claims.SelectMany(c=>c.Spans).Where(s=>s.RootId==span.RootId)
                    .SelectMany(s=>new[]{StockRmaPostingV1.Number(s.From),StockRmaPostingV1.Number(s.To)})
                    .Where(p=>p>slice.Start && p<slice.End).Append(slice.Start).Distinct();
                foreach(var point in points)
                {
                    var claimed=claims.Where(c=>c.Spans.Any(s=>s.RootId==span.RootId &&
                        StockRmaPostingV1.Number(s.From)<=point && StockRmaPostingV1.Number(s.To)>point))
                        .Select(c=>new StockControlBindingV1(c.ClaimId,c.BindingId,c.State)).ToHashSet();
                    if (claimed.Count>1 || !claimed.SetEquals(slice.Current))
                        throw RmaFormalStoreV1.Error("STOCK_CLAIM_BINDING_MISMATCH",409);
                }
            }
        }
    }

    internal static async Task Spend(CP6Context db,StockPostingOriginalV1 original,string line,
        StockPostingClaimV1[] claims,CancellationToken ct,Guid? reversesIssue=null)
    {
        foreach(var claim in claims)
            foreach(var span in claim.Spans)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_stock_posting_v1.claim_spends(tenant_id,terminal_owner,terminal_id,line_key,claim_id,
                        binding_id,state,root_id,range_from,range_to,reverses_issue)
                    VALUES({db.CurrentTenantId},{original.Owner},{original.Id},{line},{claim.ClaimId},{claim.BindingId},
                        {claim.State},{span.RootId},{StockRmaPostingV1.Number(span.From)},{StockRmaPostingV1.Number(span.To)},
                        {reversesIssue})
                    """,ct);
    }
}
