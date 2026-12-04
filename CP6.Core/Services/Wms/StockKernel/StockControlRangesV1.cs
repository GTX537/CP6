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

    internal static async Task<StockControlSliceV1[]> Read(CP6Context db,ReturnStockSpanV1 span,CancellationToken ct)
    {
        var left=StockRmaPostingV1.Number(span.From); var right=StockRmaPostingV1.Number(span.To);
        var rows=await db.Database.SqlQuery<ControlRow>($"""
            SELECT subject_id AS "Subject",binding_id AS "Binding",state AS "State",
                greatest({left},range_from) AS "Start",least({right},range_to) AS "End",change AS "Change"
            FROM cp6_stock_posting_v1.control_ranges WHERE tenant_id={db.CurrentTenantId} AND root_id={span.RootId}
                AND range_from<{right} AND range_to>{left}
            UNION ALL SELECT claim_id,binding_id,state,greatest({left},range_from),least({right},range_to),-1
            FROM cp6_stock_posting_v1.claim_spends WHERE tenant_id={db.CurrentTenantId} AND root_id={span.RootId}
                AND range_from<{right} AND range_to>{left}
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

    internal static async Task CheckPosting(CP6Context db,StockPostingLineEffectV1 effect,StockPostingClaimV1[] claims,CancellationToken ct)
    {
        foreach(var claim in claims)
            if (claim.Revision!=(await StockQuantityControlV1.CurrentRevision(db,claim.ClaimId,ct)).ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw RmaFormalStoreV1.Error("STOCK_CLAIM_VERSION_CONFLICT",409);
        foreach(var span in effect.Spans)
        {
            foreach(var slice in await Read(db,span,ct))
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
                    if (!claimed.SetEquals(slice.Current)) throw RmaFormalStoreV1.Error("STOCK_CLAIM_BINDING_MISMATCH",409);
                }
            }
        }
    }

    internal static async Task Spend(CP6Context db,StockPostingOriginalV1 original,string line,
        StockPostingClaimV1[] claims,CancellationToken ct)
    {
        foreach(var claim in claims)
            foreach(var span in claim.Spans)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_stock_posting_v1.claim_spends(tenant_id,terminal_owner,terminal_id,line_key,claim_id,
                        binding_id,state,root_id,range_from,range_to)
                    VALUES({db.CurrentTenantId},{original.Owner},{original.Id},{line},{claim.ClaimId},{claim.BindingId},
                        {claim.State},{span.RootId},{StockRmaPostingV1.Number(span.From)},{StockRmaPostingV1.Number(span.To)})
                    """,ct);
    }
}
