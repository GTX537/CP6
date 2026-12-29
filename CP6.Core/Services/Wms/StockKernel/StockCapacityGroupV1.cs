using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using Cap = CP6.Core.Services.Wms.CapacityOccupancyStoreV1;

namespace CP6.Core.Services.Wms.StockKernel;

// 专业来源以原意图定位已提交的完整集合。Hold 与所有编辑和新增路径互斥，Final 只复读，不追加资源。
internal enum StockCapacityPhaseV1 { Collect, Hold, Final }
internal interface IStockCapacityGroupSourceV1
{
    Task<StockCapacityAuthorityV1?> ReadAsync(CP6Context db,OperationsAccessV1 access,ReturnStockPlanRefV1 intent,
        StockCapacityPhaseV1 phase,CancellationToken ct);
}

internal interface IStockMoveCapacitySourceV1 : IStockCapacityGroupSourceV1
{
    Task<StockCapacityAuthorityV1?> ReadAtAsync(CP6Context db, OperationsAccessV1 access,
        ReturnStockPlanRefV1 intent, StockCommittedCutV1 committed, CancellationToken ct);
}

internal sealed record StockCapacityAuthorityV1(StockPostingScopeV1 Scope,ReturnStockPlanRefV1 Intent,
    StockSourceCanonicalV1 Canonical,StockCapacityProofV1 Proof);
internal sealed record StockCapacityProofV1(Cap.Evidence Approval,StockCapacitySetV1[] Sets,StockCapacityLegV1[] Legs);
internal sealed record StockCapacitySetV1(Guid Warehouse,Guid Location,Guid? Parent,Cap.Evidence MetricSet,
    string Coverage,StockCapacityMetricV1[] Metrics);
internal sealed record StockCapacityMetricV1(Cap.Domain Domain,Cap.Evidence Mapping,string Kind,
    Cap.Condition Condition,Cap.Evidence? LegacyZero=null);
internal sealed record StockCapacityLegV1(string LineKey,string Side,Guid Warehouse,Guid Location,ReturnStockCodeV1 Unit,
    ReturnStockSpanV1[] Spans,StockCapacityBasisV1[] Basis);
// 专业签发指定包含配对起点的原发出行。根段可以跨笔，义务段也可以只占原份额的一部分。
internal sealed record StockTransitPairV1(Guid Dispatch,string LineKey,Cap.Range RootRange,Cap.Range ObligationRange);
internal sealed record StockCapacityBasisV1(Cap.Domain Domain,StockCapacityFragmentV1 Fragment,Cap.Share? Original)
{
    // 不改变旧签发和旧组操作的规范原文及摘要。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public StockTransitPairV1? TransitPair { get; init; }
}

internal sealed class StockCapacityGroupV1
{
    private readonly CP6Context db;
    private readonly OperationsAccessV1 access;
    private readonly StockPostingAuthorityV1 plan;
    private readonly IStockCapacityGroupSourceV1 source;
    private readonly Cap.Space space;
    private readonly string proofDigest;
    private string[] warehouseCodes=[];
    private string? locationStamp;
    internal StockCapacityProofV1 Proof { get; }
    private const string Master="WMS-MASTER-01";
    private const string Stock="WMS-STOCK-01";

    private StockCapacityGroupV1(CP6Context db,OperationsAccessV1 access,StockPostingAuthorityV1 plan,
        IStockCapacityGroupSourceV1 source,StockCapacityProofV1 proof)
    {
        this.db=db;
        this.access=access;
        this.plan=plan;
        this.source=source;
        space=new(plan.Scope.Environment,plan.Scope.Mode=="REAL"?"PRODUCTION":"SIMULATION",plan.Scope.Sandbox);
        Proof=JsonSerializer.Deserialize<StockCapacityProofV1>(RmaFormalStoreV1.Encode(proof),RmaFormalStoreV1.Json)!;
        proofDigest=Cap.GroupDigest(Proof);
    }

    private static Exception Missing()=>RmaFormalStoreV1.Error("STOCK_CAPACITY_SOURCE_REQUIRED",422);
    private static Exception Changed()=>RmaFormalStoreV1.Error("CAPACITY_RULE_CHANGED",409);
    private static void Evidence(Cap.Evidence? value,string? owner=null)
    {
        if(value==null || owner!=null && value.Owner!=owner) throw Missing();
        try { Cap.RequireEvidence(value); }
        catch(InvalidOperationException) { throw Missing(); }
    }

    internal static void ValidateShape(StockPostingAuthorityV1 plan)
    {
        Evidence(plan.CapacityGroup,plan.Canonical.Producer);
        // EFFECT 摘要使用严格的非空合同，先在来源边界拒绝残缺原件。
        foreach(var cut in plan.Lines.SelectMany(l=>l.Capacity??[]))
        {
            if(cut?.Domain==null || cut.Side is not ("FROM" or "TO") ||
                cut.Condition==null || cut.Fragments is not {Length:>0}) throw Missing();
            foreach(var code in new[]{cut.Domain.Metric,cut.Domain.Uom,cut.Domain.Precision})
                if(code==null || string.IsNullOrWhiteSpace(code.Id) || string.IsNullOrWhiteSpace(code.Version)) throw Missing();
            Evidence(cut.Condition.Authority,Master);
            foreach(var f in cut.Fragments)
            {
                if(f==null || f.Root==null || f.From==null || f.To==null || f.MetricQuantity==null || f.Kind==null ||
                    f.Prior is {} prior && (prior.Owner==null || prior.Lineage==null || prior.Share==null) ||
                    f.PriorRange is {} range && (range.From==null || range.To==null)) throw Missing();
                Evidence(f.Relation);
                Evidence(f.Conversion);
                Evidence(f.Delegation);
            }
        }
    }

    internal static async Task<StockCapacityGroupV1?> Collect(CP6Context db,OperationsAccessV1 access,
        IStockQuantitySourceV1 provider,StockPostingAuthorityV1 plan,CancellationToken ct)
    {
        if(plan.Manifest.PostingKind is not ("MOVE" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE"))
            return plan.CapacityGroup==null?null:throw Missing();
        var source=provider.CapacityGroups;
        if(source==null && plan.CapacityGroup==null) return null;
        if(source==null || plan.CapacityGroup==null) throw Missing();
        var snapshot=await source.ReadAsync(db,access,plan.Intent,StockCapacityPhaseV1.Collect,ct);
        return new(db,access,plan,source,RequireBound(snapshot,plan));
    }

    private static StockCapacityProofV1 RequireBound(StockCapacityAuthorityV1? snapshot,StockPostingAuthorityV1 plan)
    {
        if(snapshot==null || snapshot.Scope!=plan.Scope || snapshot.Intent!=plan.Intent || snapshot.Canonical!=plan.Canonical ||
            snapshot.Proof==null || snapshot.Proof.Approval!=plan.CapacityGroup || snapshot.Proof.Sets is not {Length:>0} ||
            snapshot.Proof.Legs is not {Length:>0}) throw Missing();
        return snapshot.Proof;
    }

    private async Task CheckSource(StockCapacityPhaseV1 phase,CancellationToken ct)
    {
        var current=RequireBound(await source.ReadAsync(db,access,plan.Intent,phase,ct),plan);
        if(Cap.GroupDigest(current)!=proofDigest) throw Changed();
    }

    internal async Task Final(CancellationToken ct)
    {
        await CheckSource(StockCapacityPhaseV1.Final,ct);
        await CheckDirectory(ct);
        if(locationStamp!=Stamp(await Locations(ct))) throw Changed();
    }

    // 只冻结原准备的两端、目录和转换。域头和实际额度仍在执行时由 Apply 按整组净变化裁决。
    internal async Task PrepareLocalMove(StockPostingLineEffectV1[] effects, CancellationToken ct)
    {
        if (plan.Manifest.PostingKind != "MOVE") throw Missing();
        await CheckSource(StockCapacityPhaseV1.Hold, ct);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE cp6_capacity_v1.domains IN SHARE MODE", ct);
        CheckBindings(await CheckLocations(effects, ct), effects);
        CheckConversions();
        await CheckDirectory(ct);
        access.AtCommit(Final);
    }

    internal async Task CheckMoveAsync(StockPostingLineEffectV1[] effects, StockCommittedCutV1 committed,
        Guid posting, CancellationToken ct)
    {
        if (source is not IStockMoveCapacitySourceV1 current ||
            Cap.GroupDigest(RequireBound(await current.ReadAtAsync(db, access, plan.Intent, committed, ct), plan)) != proofDigest ||
            locationStamp != Stamp(await Locations(ct))) throw Changed();
        await CheckDirectory(ct);
        CheckBindings(await CheckLocations(effects, ct), effects);
        CheckConversions();
        if (plan.Manifest.PostingKind == "TRANSIT_RECEIVE" &&
            !await Cap.CheckTransitReceipts(db, space, Groups(posting, plan.Canonical, Proof), effects, committed, ct))
            throw Missing();
    }

    private Task<Location[]> Locations(CancellationToken ct)=>db.Locations.AsNoTracking()
        .Where(l=>warehouseCodes.Contains(l.WarehouseCd) && !l.IsDeleted).ToArrayAsync(ct);

    // 主数据关系门阻止其他事务编辑。最终点还要排除本事务内改父链、预占、冻结或量限。
    private static string Stamp(Location[] locations)=>RmaFormalStoreV1.Digest(locations.OrderBy(l=>l.Id)
        .Select(l=>new {l.Id,l.WarehouseCd,l.LocationCd,l.ParentLocationCd,l.IsBlocked,l.IsInitializationQuarantined,
            l.CapacityQty,l.ReservedCapacityQty}));

    internal async Task<ReturnStockCapacityRefV1[]> Apply(StockPostingLineEffectV1[] effects,Guid posting,
        StockCommittedCutV1 committed,CancellationToken ct,Func<CancellationToken,Task>? beforeWrite=null)
    {
        await CheckSource(StockCapacityPhaseV1.Hold,ct);
        try
        {
            // 来源门已按 Root 互斥。先读切点内不可变的发出原件，再进目录门，不延长目录锁。
            var transit=plan.Manifest.PostingKind=="TRANSIT_RECEIVE";
            var rates=transit ? await Cap.ReadTransit(db,space,effects,committed,ct,
                Proof.Legs.SelectMany(l=>(l?.Basis??[]).Select(b=>(l!.LineKey,b))))??throw Missing() : null;
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE cp6_capacity_v1.domains IN SHARE ROW EXCLUSIVE MODE",ct);
            var paths=await CheckLocations(effects,ct);
            CheckBindings(paths,effects);
            CheckConversions();
            await CheckDirectory(ct);
            var groups=Groups(posting,plan.Canonical,Proof);
            if(transit && !await Cap.CheckTransitReceipts(db,space,groups,effects,committed,ct,rates)) throw Missing();
            return await Cap.ApplyGroups(db,space,groups,ct,beforeWrite);
        }
        catch(InvalidOperationException error) when(error.Message is "CAPACITY_REVISION_CONFLICT" or
            "CAPACITY_LIMIT_EXCEEDED" or "CAPACITY_SHARE_RANGE_ALREADY_USED" or "CAPACITY_SHARE_NOT_FOUND" or
            "CAPACITY_OPERATION_INPUT_CONFLICT" or "CAPACITY_SHARE_ALREADY_REGISTERED")
        {
            throw RmaFormalStoreV1.Error(error.Message,409);
        }
        catch(InvalidOperationException error) when(error.Message is "CAPACITY_DOMAIN_IDENTITY_CONFLICT" or
            "CAPACITY_SHARE_MISMATCH" or "CAPACITY_DOMAIN_MISSING" or "CAPACITY_RANGE_OUTSIDE_SHARE" or
            "CAPACITY_CONVERSION_NOT_EXACT" or "CAPACITY_QUANTITY_OVERFLOW" or "CAPACITY_QUANTITY_INVALID" or
            "CAPACITY_UNIT_INVALID" or "CAPACITY_REVISION_INVALID" or "CAPACITY_IDENTITY_INVALID" or "CAPACITY_RANGE_INVALID")
        {
            throw Missing();
        }
    }

    private async Task CheckDirectory(CancellationToken ct)
    {
        var domains=Proof.Sets.SelectMany(s=>s.Metrics).Select(m=>m.Domain).ToHashSet();
        var locations=Proof.Sets.Select(s=>s.Location).ToArray();
        var anchors=domains.Select(d=>d.LocationId).ToArray();
        var sandbox=space.SandboxScopeId??Guid.Empty;
        // 新增路径也受目录门保护。外部共享锚只取本批映射的指标，端点及祖先上的本地登记必须全部覆盖。
        var bytes=await db.Database.SqlQuery<byte[]>($"""
            SELECT identity_bytes AS "Value" FROM cp6_capacity_v1.domains WHERE tenant_id={db.CurrentTenantId}
              AND environment_id={space.EnvironmentId} AND sandbox_id={sandbox}
              AND (convert_from(identity_bytes,'UTF8')::jsonb->>'locationId')::uuid=ANY({locations.Concat(anchors).Distinct().ToArray()})
            """).ToArrayAsync(ct);
        var registered=bytes.Select(b=>JsonSerializer.Deserialize<Cap.Domain>(b,RmaFormalStoreV1.Json)!).ToHashSet();
        if(!domains.IsSubsetOf(registered) || registered.Any(d=>locations.Contains(d.LocationId) && !domains.Contains(d)))
            throw Missing();
    }

    // 原生位置关系决定祖先闭包。量门按整棵子树的实物、预占和本次净变化各算一次。
    private async Task<Dictionary<Guid,StockCapacitySetV1[]>> CheckLocations(StockPostingLineEffectV1[] effects,CancellationToken ct)
    {
        var legs=effects.SelectMany(e=>new[]{e.From,e.To}).Where(l=>l.Kind=="LOCATION").ToArray();
        var warehouseIds=legs.Select(l=>l.Warehouse!.Value).Distinct().ToArray();
        var warehouses=await db.Warehouses.AsNoTracking().Where(w=>warehouseIds.Contains(w.Id) && !w.IsDeleted)
            .ToDictionaryAsync(w=>w.Id,w=>w.WarehouseCd,ct);
        if(warehouses.Count!=warehouseIds.Length) throw Missing();
        warehouseCodes=warehouses.Values.ToArray();
        var locations=await Locations(ct);
        locationStamp=Stamp(locations);
        var byId=locations.ToDictionary(l=>l.Id);
        var byCode=locations.ToDictionary(l=>(l.WarehouseCd,l.LocationCd));
        if(Proof.Sets.Any(s=>s==null || s.Metrics==null) || Proof.Sets.DistinctBy(s=>s.Location).Count()!=Proof.Sets.Length)
            throw Missing();
        var sets=Proof.Sets.ToDictionary(s=>s.Location);
        var paths=new Dictionary<Guid,StockCapacitySetV1[]>();
        var deltas=new Dictionary<Guid,decimal>();
        foreach(var leg in legs)
        {
            var warehouse=leg.Warehouse!.Value;
            if(!byId.TryGetValue(leg.Location!.Value,out var current) || current.WarehouseCd!=warehouses[warehouse]) throw Missing();
            if(!paths.TryGetValue(current.Id,out var path))
            {
                var chain=new List<StockCapacitySetV1>();
                while(true)
                {
                    if(!sets.TryGetValue(current.Id,out var set) || set.Warehouse!=warehouse ||
                        chain.Contains(set) || current.IsBlocked || current.IsInitializationQuarantined ||
                        current.CapacityQty<0 || current.ReservedCapacityQty<0) throw Missing();
                    chain.Add(set);
                    if(string.IsNullOrEmpty(current.ParentLocationCd))
                    {
                        if(set.Parent!=null) throw Missing();
                        break;
                    }
                    if(!byCode.TryGetValue((current.WarehouseCd,current.ParentLocationCd),out current) || set.Parent!=current.Id)
                        throw Missing();
                }
                paths.Add(leg.Location.Value,path=chain.ToArray());
            }
            foreach(var member in path) deltas[member.Location]=deltas.GetValueOrDefault(member.Location)+leg.Delta;
        }
        if(deltas.Count!=sets.Count) throw Missing();
        var identities=new Dictionary<(Guid,Guid,string),StockCapacityMetricV1>();
        foreach(var set in sets.Values)
        {
            Evidence(set.MetricSet,Master);
            if(set.Coverage!=(set.Metrics.Length==0?"NO_REGISTERED_METRICS":"REGISTERED")) throw Missing();
            var metrics=new HashSet<string>(StringComparer.Ordinal);
            foreach(var metric in set.Metrics)
            {
                if(metric?.Domain?.Metric==null || metric.Condition==null || !metrics.Add(metric.Domain.Metric.Id)) throw Missing();
                var domain=metric.Domain;
                if(domain.WarehouseId!=set.Warehouse || !byId.TryGetValue(domain.LocationId,out var anchor) ||
                    anchor.WarehouseCd!=warehouses[set.Warehouse] || anchor.IsBlocked || anchor.IsInitializationQuarantined) throw Missing();
                Evidence(metric.Mapping,Master);
                Evidence(metric.Condition.Authority,Master);
                if(metric.Kind=="LEGACY_UNLIMITED")
                {
                    Evidence(metric.LegacyZero,Master);
                    if(metric.LegacyZero!.Id!=set.Location || byId[set.Location].CapacityQty!=0) throw Missing();
                }
                else if(metric.LegacyZero!=null || metric.Kind is not ("LIMITED" or "UNLIMITED")) throw Missing();
                if((metric.Kind=="LIMITED")!=(metric.Condition.Limit!=null)) throw Missing();
                var key=(domain.WarehouseId,domain.LocationId,domain.Metric.Id);
                if(identities.TryGetValue(key,out var old) && (old.Domain!=domain || old.Condition!=metric.Condition ||
                    old.Kind!=metric.Kind)) throw Missing();
                identities[key]=metric;
            }
        }
        var readable=sets.Keys.Concat(identities.Values.Select(m=>m.Domain.LocationId)).Distinct().ToArray();
        if(await access.TransferLocations().CountAsync(l=>readable.Contains(l.Id),ct)!=readable.Length)
            throw StockBirthDisclosureV1.Hidden();
        var children=locations.ToLookup(l=>(l.WarehouseCd,l.ParentLocationCd));
        var occupied=await db.Stocks.AsNoTracking().Where(s=>warehouseCodes.Contains(s.WarehouseCd) && !s.IsDeleted)
            .GroupBy(s=>new {s.WarehouseCd,s.LocationCd})
            .Select(g=>new {g.Key.WarehouseCd,g.Key.LocationCd,Amount=g.Sum(s=>s.PhysicalQty)})
            .ToDictionaryAsync(s=>(s.WarehouseCd,s.LocationCd),s=>s.Amount,ct);
        foreach(var (location,delta) in deltas)
        {
            var root=byId[location];
            var pending=new Stack<Location>();
            pending.Push(root);
            decimal physical=0,reserved=0;
            while(pending.TryPop(out var node))
            {
                if(node.ReservedCapacityQty<0) throw Missing();
                physical+=occupied.GetValueOrDefault((node.WarehouseCd,node.LocationCd));
                reserved+=node.ReservedCapacityQty;
                foreach(var child in children[(node.WarehouseCd,node.LocationCd)]) pending.Push(child);
            }
            if(physical+delta<0 || root.CapacityQty>0 && physical+delta+reserved>root.CapacityQty)
                throw RmaFormalStoreV1.Error("STOCK_LOCATION_CAPACITY_EXCEEDED",409);
        }
        return paths;
    }

    private static string Fixed(string value)=>StockDirectMoveValuesV1.Text(StockDirectMoveValuesV1.Number(value));
    private static (Guid,string,string) Span(ReturnStockSpanV1 span)=>(span.RootId,Fixed(span.From),Fixed(span.To));

    private void CheckBindings(Dictionary<Guid,StockCapacitySetV1[]> paths,StockPostingLineEffectV1[] effects)
    {
        var legs=Proof.Legs;
        if(legs.Any(l=>l==null || l.Spans==null || l.Basis==null) ||
            legs.DistinctBy(l=>(l.LineKey,l.Side)).Count()!=legs.Length) throw Missing();
        var authorized=legs.ToDictionary(l=>(l.LineKey,l.Side));
        var facts=plan.Lines.ToDictionary(l=>l.LineKey,StringComparer.Ordinal);
        foreach(var e in effects)
        {
            var cuts=facts[e.LineKey].Capacity??[];
            if(cuts.DistinctBy(c=>(c.Side,c.Domain)).Count()!=cuts.Length) throw Missing();
            var declared=cuts.ToDictionary(c=>(c.Side,c.Domain));
            foreach(var (side,place) in new[]{("FROM",e.From),("TO",e.To)})
            {
                if(place.Kind!="LOCATION") continue;
                if(!authorized.Remove((e.LineKey,side),out var leg) || leg.Warehouse!=place.Warehouse ||
                    leg.Location!=place.Location || leg.Unit!=e.Unit || leg.Spans.Length!=e.Spans.Length ||
                    leg.Spans.Any(s=>s==null) || !e.Spans.Select(Span).ToHashSet().SetEquals(leg.Spans.Select(Span))) throw Missing();
                var rules=paths[leg.Location].SelectMany(s=>s.Metrics).DistinctBy(m=>m.Domain).ToArray();
                if(leg.Basis.Any(b=>b?.Fragment==null || b.Domain==null) ||
                    leg.Basis.Length!=rules.Length*e.Spans.Length) throw Missing();
                foreach(var metric in rules)
                {
                    if(!declared.Remove((side,metric.Domain),out var cut) || cut.Condition!=metric.Condition ||
                        cut.Fragments.Length!=e.Spans.Length) throw Missing();
                    var sources=leg.Basis.Where(b=>b.Domain==metric.Domain).ToArray();
                    var fragments=cut.Fragments.ToHashSet();
                    if(sources.Length!=e.Spans.Length || fragments.Count!=e.Spans.Length) throw Missing();
                    var ranges=e.Spans.Select(Span).ToHashSet();
                    foreach(var basis in sources)
                    {
                        var f=basis.Fragment;
                        if(!fragments.Remove(f) || f.Root==null || !ranges.Remove((f.Root.Value,f.From,f.To))) throw Missing();
                        CheckFragment(side,basis);
                    }
                }
            }
            if(declared.Count!=0) throw Missing();
        }
        if(authorized.Count!=0) throw Missing();
    }

    // 逐段算式正确仍可能两侧矛盾。域含指标、计量单位和精度，根的原单位也参与比例比较。
    private void CheckConversions()
    {
        var digests=new Dictionary<(string Owner,Guid Id,string Version),string>();
        var rates=new Dictionary<(Cap.Domain,Guid,ReturnStockCodeV1,Cap.Evidence),StockCapacityFragmentV1>();
        var measures=new Dictionary<(Cap.Domain,Guid,string From,string To),string>();
        void CheckDigest(Cap.Evidence conversion)
        {
            var identity=(conversion.Owner,conversion.Id,conversion.Version);
            if(!digests.TryAdd(identity,conversion.Digest) && digests[identity]!=conversion.Digest) throw Missing();
        }
        foreach(var leg in Proof.Legs)
        foreach(var basis in leg.Basis)
        {
            var f=basis.Fragment;
            var root=f.Root!.Value;
            CheckDigest(f.Conversion);
            if(basis.Original is {} prior)
            {
                Evidence(prior.Conversion);
                CheckDigest(prior.Conversion);
            }
            var rate=(basis.Domain,root,leg.Unit,f.Conversion);
            if(!rates.TryAdd(rate,f))
            {
                var first=rates[rate];
                if((BigInteger)first.Numerator*f.Denominator!=(BigInteger)f.Numerator*first.Denominator)
                    throw Missing();
            }
            // 同域原样移动即使换了原件也须逐区间守恒。RequireMeasure 已限制为规范八位定点文本。
            var span=(basis.Domain,root,f.From,f.To);
            if(!measures.TryAdd(span,f.MetricQuantity) && measures[span]!=f.MetricQuantity) throw Missing();
        }
    }

    private void CheckFragment(string side,StockCapacityBasisV1 basis)
    {
        var f=basis.Fragment;
        var bound=new Cap.Range(f.From,f.To);
        try { Cap.RequireMeasure(bound,f.MetricQuantity,f.Numerator,f.Denominator); }
        catch(InvalidOperationException) { throw Missing(); }
        if(side=="FROM" ? f.Kind!="RELEASE_PHYSICAL" : f.Kind is not ("KNOWN_NONE" or "REALIZE_UNRECEIVED"))
            throw Missing();
        if(basis.TransitPair!=null && (plan.Manifest.PostingKind!="TRANSIT_RECEIVE" || f.Kind!="REALIZE_UNRECEIVED"))
            throw Missing();
        if(f.Kind=="KNOWN_NONE")
        {
            if(basis.Original!=null || f.Prior!=null || f.PriorRange!=null) throw Missing();
            return;
        }
        if(basis.Original is not {} prior || f.Prior==null || prior.Key!=f.Prior || f.PriorRange==null) throw Missing();
        if(side=="FROM" && (prior.Kind!="PHYSICAL" || prior.Original==null || prior.Original.Id!=f.Root || prior.Original.Owner!=Stock ||
            prior.Key.Owner!=Stock || !Guid.TryParse(prior.Key.Lineage,out var root) || root!=f.Root ||
            f.PriorRange!=bound) || side=="TO" && prior.Kind!="UNRECEIVED") throw Missing();
    }

    internal static Cap.GroupInput[] Groups(Guid posting,StockSourceCanonicalV1 canonical,StockCapacityProofV1 proof)
    {
        var digest=Cap.GroupDigest(proof);
        var conditions=proof.Sets.SelectMany(s=>s.Metrics).GroupBy(m=>m.Domain).ToDictionary(g=>g.Key,g=>g.First().Condition);
        var items=new List<Cap.GroupItem>();
        foreach(var leg in proof.Legs.OrderBy(l=>l.LineKey,StringComparer.Ordinal).ThenBy(l=>l.Side,StringComparer.Ordinal))
        foreach(var basis in leg.Basis.OrderBy(b=>b.Fragment.Root).ThenBy(b=>b.Fragment.From,StringComparer.Ordinal))
        {
            var f=basis.Fragment;
            var root=f.Root!.Value;
            var unit=new Cap.Code(leg.Unit.Id,leg.Unit.Version);
            Cap.Share? added=null;
            if(leg.Side=="TO")
            {
                var bound=new Cap.Range(f.From,f.To);
                var share=Cap.GroupDigest(new {contract="STOCK_GROUP_SHARE/1",canonical,basis.Domain,leg.LineKey,
                    leg.Side,leg.Location,root,bound});
                var original=new Cap.Evidence(Stock,root,"1",Cap.GroupDigest(new {root,canonical,leg.LineKey}));
                added=new(new(Stock,root.ToString("D"),share),"PHYSICAL",original,unit,bound,
                    f.MetricQuantity,f.Conversion,f.Delegation);
            }
            items.Add(new(leg.LineKey,leg.Side,leg.Location,unit,basis,added));
        }
        return items.GroupBy(i=>i.Basis.Domain).Select(g=>new Cap.GroupInput(posting,canonical,g.Key,
            conditions[g.Key],proof.Approval,digest,g.ToArray())).ToArray();
    }
}
