using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using Cap = CP6.Core.Services.Wms.CapacityOccupancyStoreV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockCapacityFragmentV1(Guid? Root,string From,string To,string Kind,Cap.ShareKey? Prior,
    Cap.Range? PriorRange,string MetricQuantity,Cap.Evidence Conversion,Cap.Evidence Relation,Cap.Evidence Delegation,
    long Numerator,long Denominator);
internal sealed record StockCapacityCutV1(Cap.Domain Domain,string Side,Cap.Condition Condition,StockCapacityFragmentV1[] Fragments);

// 库位中的注册容量域须按完整来源实现、增加或释放准确份额。容量服务和数量服务共用外层连接及提交。
internal sealed class StockPostingCapacityV1(Cap store,Cap.Space space,Dictionary<Cap.Domain,string> revisions)
{
    private static Exception Unproven()=>RmaFormalStoreV1.Error("STOCK_CAPACITY_SOURCE_REQUIRED",422);
    private static bool Proof(Cap.Evidence e)=>e!=null && e.Id!=Guid.Empty && !string.IsNullOrWhiteSpace(e.Owner) &&
        !string.IsNullOrWhiteSpace(e.Version) && e.Digest is {Length:64} && e.Digest.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string Fixed(string value)=>StockDirectMoveValuesV1.Text(StockDirectMoveValuesV1.Number(value));
    private static (Guid?,string,string) Coordinate(Guid? root,string from,string to)=>(root,Fixed(from),Fixed(to));
    internal static IEnumerable<StockCapacityCutV1> Ordered(StockPostingLineAuthorityV1 line)=>
        (line.Capacity??[]).OrderBy(c=>c.Domain.WarehouseId).ThenBy(c=>c.Domain.LocationId)
            .ThenBy(c=>c.Domain.Metric.Id,StringComparer.Ordinal).ThenBy(c=>c.Side,StringComparer.Ordinal);
    internal static object Semantic(StockCapacityCutV1 cut)=>new {cut.Domain,cut.Side,cut.Condition.Authority,cut.Condition.Limit,
        Fragments=cut.Fragments.OrderBy(f=>f.Root).ThenBy(f=>StockDirectMoveValuesV1.Number(f.From)).Select(f=>
            f with {From=Fixed(f.From),To=Fixed(f.To),MetricQuantity=Fixed(f.MetricQuantity)})};

    internal static Cap.Operation PartOperation(Guid operation,string lineKey,StockCapacityCutV1 cut,Guid root,Cap.Range bound)=>
        new("WMS-STOCK-01",StockPlanContractV1.Digest("STOCK-CAPACITY-PART/1",new {operation,LineKey=lineKey,cut.Domain,cut.Side,root,bound}));

    internal static async Task<StockPostingCapacityV1?> Open(CP6Context db,StockPostingAuthorityV1 plan,
        StockPostingLineEffectV1[] effects,CancellationToken ct)
    {
        var locations=effects.SelectMany(e=>new[]{e.From.Location,e.To.Location}).OfType<Guid>().Distinct().ToArray();
        var space=new Cap.Space(plan.Scope.Environment,plan.Scope.Mode=="REAL" ? "PRODUCTION" : "SIMULATION",plan.Scope.Sandbox);
        var sandbox=space.SandboxScopeId??Guid.Empty;
        // 先固定域目录，包括空范围。并发建立容量域不能漏过在途的已登记数量事务。
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE cp6_capacity_v1.domains IN SHARE ROW EXCLUSIVE MODE",ct);
        var registered=await db.Database.SqlQuery<byte[]>($"""
            SELECT identity_bytes AS "Value" FROM cp6_capacity_v1.domains WHERE tenant_id={db.CurrentTenantId}
              AND environment_id={space.EnvironmentId} AND sandbox_id={sandbox}
              AND (convert_from(identity_bytes,'UTF8')::jsonb->>'locationId')::uuid=ANY({locations})
            """).ToArrayAsync(ct);
        var domains=registered.Select(bytes=>JsonSerializer.Deserialize<Cap.Domain>(bytes,RmaFormalStoreV1.Json)!).ToHashSet();
        var declared=plan.Lines.SelectMany(Ordered).Select(c=>c.Domain).ToHashSet();
        if (!domains.SetEquals(declared)) throw Unproven();
        if (domains.Count==0) return null;
        foreach(var effect in effects)
        {
            var line=plan.Lines.Single(l=>l.LineKey==effect.LineKey);
            var cuts=Ordered(line).ToArray();
            var expected=new[]{("FROM",effect.From),("TO",effect.To)}.SelectMany(pair=>domains
                .Where(d=>d.LocationId==pair.Item2.Location && d.WarehouseId==pair.Item2.Warehouse).Select(d=>(pair.Item1,d))).ToHashSet();
            if (cuts.Length!=expected.Count || !expected.SetEquals(cuts.Select(c=>(c.Side,c.Domain)))) throw Unproven();
            foreach(var cut in cuts)
            {
                if (cut.Fragments is not {Length:>0}) throw Unproven();
                var amount=plan.Manifest.Parts.Single(p=>p.ClientLineKey==effect.LineKey).BaseQuantity;
                var ranges=effect.Spans.Length==0 ? new[]{Coordinate(null,"0",amount)} :
                    effect.Spans.Select(s=>Coordinate(s.RootId,s.From,s.To)).ToArray();
                if (ranges.Length!=cut.Fragments.Length || !ranges.ToHashSet().SetEquals(cut.Fragments.Select(f=>Coordinate(f.Root,f.From,f.To))))
                    throw Unproven();
                foreach (var f in cut.Fragments)
                {
                    var units=StockDirectMoveValuesV1.Number(f.To)-StockDirectMoveValuesV1.Number(f.From);
                    if (!Proof(f.Relation) || !Proof(f.Conversion) || !Proof(f.Delegation) || units<=0 || f.Numerator<0 || f.Denominator<=0 ||
                        units*f.Numerator!=StockDirectMoveValuesV1.Number(f.MetricQuantity)*f.Denominator ||
                        cut.Side=="FROM" && f.Kind!="RELEASE_PHYSICAL" ||
                        cut.Side=="TO" && f.Kind is not ("REALIZE_UNRECEIVED" or "KNOWN_NONE") ||
                        (f.Kind=="KNOWN_NONE" ? f.Prior!=null || f.PriorRange!=null : f.Prior==null || f.PriorRange==null))
                        throw Unproven();
                }
            }
        }
        var store=await Cap.Open(db,space,declared,ct);
        var revisions=new Dictionary<Cap.Domain,string>();
        foreach (var group in plan.Lines.SelectMany(Ordered).GroupBy(c=>c.Domain))
        {
            var conditions=group.Select(c=>c.Condition).Distinct().ToArray();
            if (conditions.Length!=1 || conditions[0]==null || !Proof(conditions[0].Authority)) throw Unproven();
            var revision=(await store.Read(group.Key,ct)).Revision;
            if (revision!=conditions[0].ExpectedRevision) throw RmaFormalStoreV1.Error("CAPACITY_REVISION_CONFLICT",409);
            revisions.Add(group.Key,revision);
        }
        return new(store,space,revisions);
    }

    internal async Task Apply(StockPostingLineEffectV1 effect,StockPostingLineAuthorityV1 line,ReturnStockSpanV1[] rooted,
        Guid operation,List<ReturnStockCapacityRefV1> results,CancellationToken ct)
    {
        foreach(var cut in Ordered(line))
        {
            var revision=revisions[cut.Domain];
            foreach(var f in cut.Fragments.OrderBy(f=>f.Root).ThenBy(f=>StockDirectMoveValuesV1.Number(f.From)))
            {
                var root=f.Root??rooted.Single().RootId;
                var bound=new Cap.Range(Fixed(f.From),Fixed(f.To));
                var op=PartOperation(operation,effect.LineKey,cut,root,bound);
                var key=op.Key;
                var condition=cut.Condition with { ExpectedRevision=revision };
                var proof=new Cap.Evidence("WMS-STOCK-01",root,"1",StockPlanContractV1.Digest("STOCK-ROOT-CAPACITY/1",new {root,effect.Leaf}));
                var share=new Cap.Share(new("WMS-STOCK-01",root.ToString("D"),key),"PHYSICAL",proof,
                    new(effect.Unit.Id,effect.Unit.Version),bound,Fixed(f.MetricQuantity),f.Conversion,f.Delegation);
                string result;
                try
                {
                    if (f.Kind=="KNOWN_NONE") result=await store.Register(op,cut.Domain,share,condition,ct);
                    else if (f.Kind=="REALIZE_UNRECEIVED")
                        result=await store.Realize(op,cut.Domain,f.Prior!,f.PriorRange!,share,f.Relation,condition,ct);
                    else
                    {
                        var before=await store.PostingShare(cut.Domain,f.Prior!,ct);
                        if (before?.Kind!="PHYSICAL" || before.Original.Id!=root || f.PriorRange!=bound ||
                            !Cap.MatchesMeasure(before,bound,share.CapacityQuantity)) throw Unproven();
                        result=await store.Release(op,cut.Domain,f.Prior!,bound,f.Relation,condition,ct);
                    }
                }
                catch (InvalidOperationException error) when (error.Message is "CAPACITY_LIMIT_EXCEEDED" or
                    "CAPACITY_SHARE_RANGE_ALREADY_USED" or "CAPACITY_REVISION_CONFLICT" or "CAPACITY_SHARE_NOT_FOUND" or
                    "CAPACITY_RANGE_OUTSIDE_SHARE" or "CAPACITY_CONVERSION_NOT_EXACT" or "CAPACITY_UNRECEIVED_SHARE_REQUIRED")
                {
                    throw RmaFormalStoreV1.Error(error.Message,409);
                }
                var receipt=JsonSerializer.Deserialize<Cap.Receipt>(result,RmaFormalStoreV1.Json)!;
                revisions[cut.Domain]=revision=receipt.Result.Revision;
                results.Add(new(space.EnvironmentId,space.SandboxScopeId,cut.Domain.LocationId,root,key,
                    Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(result)))));
            }
        }
    }
}
