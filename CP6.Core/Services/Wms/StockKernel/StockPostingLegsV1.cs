using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockPostingLegV1(string Kind,Guid? Warehouse,Guid? Location,FulfilmentRefV1? Basis,decimal Delta);
internal sealed record StockPostingLineEffectV1(string LineKey,ReturnStockOccurrenceV1 Leaf,ReturnStockCodeV1 Unit,
    ReturnStockSpanV1[] Spans,StockPostingLegV1 From,StockPostingLegV1 To);

// 只有库位腿落原生库存表；外部、在途、消耗及盘盈亏对方仍作为原账组的一条腿保留。
internal static class StockPostingLegsV1
{
    private static StockPostingLegV1 Place(JsonElement place,decimal delta)
    {
        var kind=place.GetProperty("kind").GetString()!;
        if (kind=="LOCATION") return new(kind,place.GetProperty("warehouseId").GetGuid(),place.GetProperty("locationId").GetGuid(),null,delta);
        var field=kind switch { "TRANSIT"=>"transitAccountRef","EXTERNAL"=>"custodyReceiptRef",
            "CONSUMED"=>"consumptionRef",_=>throw RmaFormalStoreV1.Error("SOURCE_BINDING_MISMATCH",400) };
        return new(kind,null,null,place.GetProperty(field).Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json),delta);
    }

    internal static StockPostingLineEffectV1[] Plan(ReturnStockManifestV1 manifest,ReturnStockPlanRequestV1 request,
        IReadOnlyDictionary<FulfilmentRefV1,StockPostingConversionV1>? conversions=null)
    {
        var parts=StockPostingManifestV1.Bind(manifest,request,conversions:conversions);
        var effects=new List<StockPostingLineEffectV1>();
        foreach (var line in request.Data.GetProperty("lines").EnumerateArray())
        {
            var key=line.GetProperty("clientLineKey").GetString()!;
            var part=parts[key]; var quantity=StockRmaPostingV1.Number(part.BaseQuantity);
            StockPostingLegV1 from,to;
            if (manifest.PostingKind=="RECEIPT")
            {
                from=new("SOURCE",null,null,part.AllowanceRef,-quantity);
                to=Place(line.GetProperty("destination"),quantity);
            }
            else if (manifest.PostingKind=="ADJUSTMENT")
            {
                var gain=line.GetProperty("direction").GetString()=="GAIN";
                var difference=new StockPostingLegV1("DIFFERENCE",null,null,
                    line.GetProperty("countOrDisposalDecision").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json),gain ? -quantity : quantity);
                var location=Place(line.GetProperty("place"),-difference.Delta);
                (from,to)=gain ? (difference,location) : (location,difference);
            }
            else
            {
                from=Place(line.GetProperty("sourcePlace"),-quantity);
                to=Place(line.GetProperty("destination"),quantity);
            }
            var spans=line.TryGetProperty("spans",out var selected)
                ? selected.Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json)! : [];
            effects.Add(new(key,part.Occurrence,part.BaseUomRef,spans,from,to));
        }
        return effects.ToArray();
    }

    internal static string Account(StockPostingLegV1 leg) =>
        StockPlanContractV1.Digest("STK-POSITION/1",new { leg.Kind,leg.Warehouse,leg.Location,leg.Basis });

    private sealed record Existing(decimal Start,decimal End,int Ordinal);

    internal static async Task Identity(CP6Context db,StockPostingOriginalV1 original,StockPostingLineEffectV1 effect,
        ReturnStockSpanV1[] spans,ReturnStockDimensionsV1 dimensions,FulfilmentRefV1 basis,bool acceptsOriginal,CancellationToken ct)
    {
        foreach(var root in spans.Select(s=>s.RootId).Distinct())
        {
            if (acceptsOriginal)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_stock_posting_v1.root_identities(tenant_id,root_id,origin_site,dimensions,terminal_owner,terminal_id,line_key,source_basis)
                    VALUES({db.CurrentTenantId},{root},{dimensions.SiteId},{RmaFormalStoreV1.Encode(dimensions)},{original.Owner},
                        {original.Id},{effect.LineKey},{RmaFormalStoreV1.Encode(basis)}) ON CONFLICT(tenant_id,root_id) DO NOTHING
                    """,ct);
            var bytes=await db.Database.SqlQuery<byte[]>($"""
                SELECT dimensions AS "Value" FROM cp6_stock_posting_v1.root_identities WHERE tenant_id={db.CurrentTenantId} AND root_id={root}
                """).SingleOrDefaultAsync(ct);
            if (bytes==null || JsonSerializer.Deserialize<ReturnStockDimensionsV1>(bytes,RmaFormalStoreV1.Json)!=dimensions)
                throw RmaFormalStoreV1.Error("STOCK_ROOT_DIMENSION_CONFLICT",409);
        }
    }

    internal static async Task RequireHeld(CP6Context db,StockPostingLineEffectV1 effect,CancellationToken ct)
    {
        var account=Account(effect.From);
        foreach (var span in effect.Spans)
        {
            var left=StockRmaPostingV1.Number(span.From);
            var right=StockRmaPostingV1.Number(span.To);
            var rows=await db.Database.SqlQuery<Existing>($"""
                SELECT greatest(range_from,{left}) AS "Start",least(range_to,{right}) AS "End",ordinal AS "Ordinal"
                FROM cp6_stock_posting_v1.root_legs WHERE tenant_id={db.CurrentTenantId} AND root_id={span.RootId}
                AND account_digest={account} AND range_from<{right} AND range_to>{left}
                """).ToArrayAsync(ct);
            var changes=new SortedDictionary<decimal,int>{{left,0},{right,0}};
            foreach (var row in rows)
            {
                var delta=row.Ordinal==0 ? -1 : 1;
                changes[row.Start]=changes.GetValueOrDefault(row.Start)+delta;
                changes[row.End]=changes.GetValueOrDefault(row.End)-delta;
            }
            var balance=0;
            foreach(var (point,delta) in changes)
            {
                balance+=delta;
                if (balance!=(point==right ? 0 : 1)) throw RmaFormalStoreV1.Error("STOCK_ROOT_POSITION_MISMATCH",409);
            }
        }
    }

    private sealed record OriginalLeg(ReturnStockOccurrenceV1 Leaf, ReturnStockCodeV1 Unit, StockPostingLegV1 Leg,
        ReturnStockSpanV1[] Spans);

    internal static async Task<StockPostingLineEffectV1> Reverse(CP6Context db, Guid[] movementIds,
        ReturnStockOccurrenceV1 correction, ReturnStockSpanV1[] spans, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<byte[]>($"""
            SELECT l.body AS "Value" FROM cp6_stock_posting_v1.legs l
            WHERE l.tenant_id={db.CurrentTenantId} AND EXISTS(
                SELECT FROM cp6_stock_posting_v1.legs m WHERE (m.tenant_id,m.terminal_owner,m.terminal_id,m.line_key)=
                    (l.tenant_id,l.terminal_owner,l.terminal_id,l.line_key) AND m.movement_id=ANY({movementIds}))
            ORDER BY l.ordinal
            """).ToArrayAsync(ct);
        if (rows.Length != 2 || spans.Length == 0) throw RmaFormalStoreV1.Error("STOCK_ORIGINAL_MISMATCH",409);
        var before = JsonSerializer.Deserialize<OriginalLeg>(rows[0],RmaFormalStoreV1.Json)!;
        var after = JsonSerializer.Deserialize<OriginalLeg>(rows[1],RmaFormalStoreV1.Json)!;
        foreach (var span in spans)
        {
            var selected = new RmaRangeSetV1.Segment(StockRmaPostingV1.Number(span.From),StockRmaPostingV1.Number(span.To));
            var original = after.Spans.Where(s=>s.RootId==span.RootId)
                .Select(s=>new RmaRangeSetV1.Segment(StockRmaPostingV1.Number(s.From),StockRmaPostingV1.Number(s.To)));
            if (!RmaRangeSetV1.Subset([selected],original)) throw RmaFormalStoreV1.Error("STOCK_ROOT_POSITION_MISMATCH",409);
        }
        var amount=spans.Sum(s=>StockRmaPostingV1.Number(s.To)-StockRmaPostingV1.Number(s.From));
        var inverse=new StockPostingLineEffectV1(correction.OccurrenceKey,correction,after.Unit,spans,
            after.Leg with { Delta=-amount },before.Leg with { Delta=amount });
        await RequireHeld(db,inverse,ct);
        return inverse;
    }

    internal static async Task Record(CP6Context db,StockPostingOriginalV1 original,StockPostingLineEffectV1 effect,
        Guid[] movements,ReturnStockSpanV1[] rooted,CancellationToken ct)
    {
        if (db.Database.CurrentTransaction==null || effect.From.Delta>=0 || effect.To.Delta!=-effect.From.Delta ||
            rooted.Length==0 || effect.To.Delta!=rooted.Sum(s=>StockRmaPostingV1.Number(s.To)-StockRmaPostingV1.Number(s.From)) ||
            effect.Spans.Length!=0 && !effect.Spans.SequenceEqual(rooted))
            throw RmaFormalStoreV1.Error("STOCK_GROUP_UNBALANCED",422);
        var actual=await db.StockTransactions.AsNoTracking().Where(t=>movements.Contains(t.Id)).ToListAsync(ct);
        var legs=new[]{effect.From,effect.To};
        if (actual.Count!=movements.Length || movements.Length!=legs.Count(leg=>leg.Kind=="LOCATION"))
            throw RmaFormalStoreV1.Error("STOCK_NATIVE_LEG_MISMATCH",422);
        for (var ordinal=0;ordinal<legs.Length;ordinal++)
        {
            var leg=legs[ordinal];
            Guid? movement=null;
            if (leg.Kind=="LOCATION")
            {
                var warehouse=await db.Warehouses.AsNoTracking().Where(w=>w.Id==leg.Warehouse).Select(w=>w.WarehouseCd).SingleAsync(ct);
                var location=await db.Locations.AsNoTracking().Where(l=>l.Id==leg.Location && l.WarehouseCd==warehouse)
                    .Select(l=>l.LocationCd).SingleAsync(ct);
                var candidates=actual.Where(t=>t.WarehouseCd==warehouse && t.LocationCd==location && t.UnitCd==effect.Unit.Id &&
                    (t.TxnType==WmsTxnType.OUT ? -t.Qty : t.Qty)==leg.Delta).ToArray();
                if (candidates.Length!=1) throw RmaFormalStoreV1.Error("STOCK_NATIVE_LEG_MISMATCH",422);
                movement=candidates[0].Id;
                actual.Remove(candidates[0]);
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_stock_posting_v1.legs(tenant_id,terminal_owner,terminal_id,line_key,ordinal,kind,delta,
                  unit_digest,movement_id,body)
                VALUES({db.CurrentTenantId},{original.Owner},{original.Id},{effect.LineKey},{ordinal},{leg.Kind},{leg.Delta},
                  {RmaFormalStoreV1.Digest(effect.Unit)},{movement},{RmaFormalStoreV1.Encode(new { effect.Leaf,effect.Unit,Leg=leg,Spans=rooted })})
                """,ct);
            foreach(var span in rooted)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_stock_posting_v1.root_legs(tenant_id,terminal_owner,terminal_id,line_key,ordinal,
                      root_id,range_from,range_to,account_digest)
                    VALUES({db.CurrentTenantId},{original.Owner},{original.Id},{effect.LineKey},{ordinal},{span.RootId},
                      {StockRmaPostingV1.Number(span.From)},{StockRmaPostingV1.Number(span.To)},{Account(leg)})
                    """,ct);
        }
    }
}
