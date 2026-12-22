using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

// Map 保留已耗段的来源以支持原件查证和合法冲回。只有已释放段从后继 Map 中移出。
internal sealed record RsvPosition(string Revision,RsvMap[] Open,RsvMap[] Consumed,RsvMap[] Picked);

internal static class ReservationRangesV1
{
    private static Exception InvalidMap()=>ReservationStockV1.Inconsistent();
    internal static decimal Length(RsvRange range)=>Qty(range.To)-Qty(range.From);
    internal static bool Intersects(RsvRange a,RsvRange b)=>Qty(a.From)<Qty(b.To) && Qty(b.From)<Qty(a.To);
    internal static bool Hits(IEnumerable<RsvRange> a,RsvRange[] b)=>a.Any(x=>b.Any(y=>Intersects(x,y)));

    internal static RsvSelection Selection(JsonElement body)
    {
        if(body.ValueKind!=JsonValueKind.Object)throw Invalid("selection");
        var kind=String(body,"kind");
        if(kind is not ("UNBACKED" or "BACKED"))throw Invalid("kind");
        Fields(body,"kind","quantity",kind=="BACKED"?"spans":"demandRanges");
        var s=Parse<RsvSelection>(body);
        if(!Named(s.Quantity))throw Invalid("quantity");
        var amount=Qty(s.Quantity,true);
        if(kind=="BACKED")
        {
            ValidateSpans(s.Spans,amount);
            return new(kind,Text(amount),s.Spans!.OrderBy(x=>x.RootId).ThenBy(x=>Qty(x.From))
                .Select(x=>new ReturnStockSpanV1(x.RootId,Text(Qty(x.From)),Text(Qty(x.To)))).ToArray(),null);
        }
        if(s.DemandRanges is not {Length:>0 and <=500} ranges ||
            ranges.Any(x=>x==null || !Named(x.From) || !Named(x.To) || Qty(x.From)<0 || Length(x)<=0) ||
            ranges.Sum(Length)!=amount)throw Invalid("demandRanges");
        var ordered=ranges.OrderBy(x=>Qty(x.From)).Select(x=>new RsvRange(Text(Qty(x.From)),Text(Qty(x.To)))).ToArray();
        if(ordered.Zip(ordered.Skip(1),Intersects).Any(x=>x))throw Invalid("demandRanges");
        return new(kind,Text(amount),null,ordered);
    }

    internal static void ValidateSpans(ReturnStockSpanV1[]? spans,decimal amount)
    {
        if(spans is not {Length:>0 and <=500} || spans.Any(s=>s==null || s.RootId==Guid.Empty ||
            !Named(s.From) || !Named(s.To) || Qty(s.From)<0 || Size(s)<=0) || spans.Sum(Size)!=amount ||
            spans.Where((s,i)=>spans.Take(i).Any(x=>Overlap(s,x))).Any())throw Invalid("spans");
    }

    private static RsvMap Piece(RsvMap m,decimal from,decimal to)
    {
        var d=Qty(m.Demand.From);
        if(from<d || to>Qty(m.Demand.To) || from>=to)throw InvalidMap();
        var span=m.Span;
        if(span!=null)span=span with {From=Text(Qty(span.From)+from-d),To=Text(Qty(span.From)+to-d)};
        return m with {Demand=new(Text(from),Text(to)),Span=span};
    }

    internal static RsvMap[] Select(RsvPosition position,RsvSelection s)
    {
        var result=new List<RsvMap>();
        foreach(var range in s.DemandRanges??[])
        {
            foreach(var m in position.Open.Where(m=>m.Span==null && Intersects(range,m.Demand)))
                result.Add(Piece(m,Math.Max(Qty(range.From),Qty(m.Demand.From)),Math.Min(Qty(range.To),Qty(m.Demand.To))));
        }
        foreach(var span in s.Spans??[])
        {
            if(position.Consumed.Any(m=>Overlap(span,m.Span!)))throw Error("CONSUMED_NOT_RELEASABLE",409);
            foreach(var m in position.Open.Where(m=>m.Span!=null && Overlap(span,m.Span)))
            {
                var offset=Qty(m.Demand.From)-Qty(m.Span!.From);
                result.Add(Piece(m,Math.Max(Qty(span.From),Qty(m.Span.From))+offset,
                    Math.Min(Qty(span.To),Qty(m.Span.To))+offset));
            }
        }
        if(result.Sum(m=>Length(m.Demand))!=Qty(s.Quantity,true))throw Error("RELEASE_RANGE_CONFLICT",409);
        return result.OrderBy(x=>Qty(x.Demand.From)).ToArray();
    }

    internal static RsvMap[] Remove(RsvEffect prior,RsvReleasePlan plan,StockControlReceiptV1 receipt)
    {
        var next=new List<RsvMap>();
        foreach(var m in prior.Map)
        {
            var start=Qty(m.Demand.From);
            foreach(var x in plan.Selected.Where(x=>Intersects(m.Demand,x.Demand)))
            {
                var left=Qty(x.Demand.From);
                var right=Qty(x.Demand.To);
                if(start>left || Piece(m,left,right)!=x)throw InvalidMap();
                if(start<left)next.Add(Piece(m,start,left));
                start=right;
            }
            if(start<Qty(m.Demand.To))next.Add(Piece(m,start,Qty(m.Demand.To)));
        }
        if(receipt.Kind!="CLAIM_RELEASE" || receipt.Subject!=prior.Stock.Subject ||
            receipt.Changes.Any(x=>x.Change!=-1 || x.Control.Subject!=receipt.Subject || x.Control.State=="HOLD") ||
            receipt.Changes.Sum(x=>Size(x.Span))!=plan.Selected.Where(m=>m.Span!=null).Sum(m=>Size(m.Span!)) ||
            next.Where(m=>m.Span==null).Sum(m=>Length(m.Demand))!=Qty(receipt.Unbacked) ||
            prior.Map.Sum(m=>Length(m.Demand))-next.Sum(m=>Length(m.Demand))!=Qty(plan.Selection.Quantity))throw InvalidMap();
        foreach(var m in plan.Selected.Where(x=>x.Span!=null))
        {
            var s=m.Span!;
            var covered=receipt.Changes.Where(x=>x.Control.Binding==m.Binding && Overlap(x.Span,s))
                .Sum(x=>Math.Min(Qty(s.To),Qty(x.Span.To))-Math.Max(Qty(s.From),Qty(x.Span.From)));
            if(covered!=Size(s))throw InvalidMap();
        }
        return next.ToArray();
    }

    private sealed record Spend(Guid Binding,Guid Root,decimal Start,decimal End,int Sign);

    internal static async Task<RsvPosition> Position(CP6Context db,RsvEffect effect,CancellationToken ct)
    {
        var cut=await StockCommittedCutV1.Capture(db,ct);
        var claim=effect.Stock.Subject;
        var balance=await StockClaimBalanceV1.Read(db,claim,cut,ct)??throw InvalidMap();
        var revision=await StockQuantityControlV1.CurrentRevision(db,claim,ct,cut);
        var spends=await db.Database.SqlQuery<Spend>($"""
            SELECT s.binding_id AS "Binding",s.root_id AS "Root",s.range_from AS "Start",s.range_to AS "End",
                CASE WHEN s.reverses_issue IS NULL THEN 1 ELSE -1 END AS "Sign"
            FROM cp6_stock_posting_v1.claim_spends s JOIN cp6_stock_posting_v1.executions e
              USING(tenant_id,terminal_owner,terminal_id)
            WHERE s.tenant_id={db.CurrentTenantId} AND s.claim_id={claim}
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{cut.For(db)}::pg_snapshot)
            """).ToArrayAsync(ct);
        var open=new List<RsvMap>();
        var consumed=new List<RsvMap>();
        var picked=new List<RsvMap>();
        decimal end=0;
        foreach(var m in effect.Map)
        {
            if(Qty(m.Demand.From)<end || Length(m.Demand)<=0)throw InvalidMap();
            end=Qty(m.Demand.To);
            if(m.Span==null){open.Add(m);continue;}
            if(Size(m.Span)!=Length(m.Demand))throw InvalidMap();
            var delta=Qty(m.Demand.From)-Qty(m.Span.From);
            foreach(var slice in await StockControlRangesV1.Read(db,m.Span,ct,cut))
            {
                var part=Piece(m,slice.Start+delta,slice.End+delta);
                var amount=spends.Where(s=>s.Binding==m.Binding && s.Root==m.Span.RootId &&
                    s.Start<=slice.Start && s.End>=slice.End).Sum(s=>s.Sign);
                var own=slice.Current.Where(x=>x.Subject==claim).ToArray();
                if(amount==1 && own.Length==0){consumed.Add(part);continue;}
                if(amount!=0 || own.Length!=1 || own[0].Binding!=m.Binding ||
                    (m.Allocation==null?own[0].State!="RESERVED":own[0].State is not ("ALLOCATED" or "PICKED")))throw InvalidMap();
                if(own[0].State=="PICKED")picked.Add(part);
                open.Add(part);
            }
        }
        if(revision<effect.Stock.Revision || effect.Map.Sum(m=>Length(m.Demand))+balance.ReleasedNet!=balance.Granted ||
            open.Where(m=>m.Span==null).Sum(m=>Length(m.Demand))!=balance.Unbacked ||
            open.Where(m=>m.Span!=null).Sum(m=>Size(m.Span!))!=balance.OpenBacked ||
            picked.Sum(m=>Size(m.Span!))!=balance.PickedNotIssued || consumed.Sum(m=>Size(m.Span!))!=balance.ConsumedNet)
            throw InvalidMap();
        return new(revision.ToString(CultureInfo.InvariantCulture),open.ToArray(),consumed.ToArray(),picked.ToArray());
    }
}
