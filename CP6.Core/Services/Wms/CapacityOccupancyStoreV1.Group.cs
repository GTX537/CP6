using System.Numerics;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

internal sealed partial class CapacityOccupancyStoreV1
{
    internal sealed record GroupItem(string LineKey,string Side,Guid Location,Code Unit,
        StockCapacityBasisV1 Basis,Share? Added);
    internal sealed record GroupInput(Guid Posting,StockSourceCanonicalV1 Canonical,Domain Domain,
        Condition Condition,Evidence Approval,string ProofDigest,GroupItem[] Items);
    private sealed record StoredGroup(byte[] Input,byte[] Result,string InputDigest);
    private sealed record SessionMarker(string Id);

    // 标记只随实际事务有效。回滚到组前保存点时，PostgreSQL 同时撤销标记和本组取得的锁。
    private async Task RegisterSession(bool grouped,CancellationToken ct)
    {
        if(Sessions.TryGetValue(transaction,out var prior) && prior is SessionMarker old)
        {
            await using var check=Command("SELECT current_setting('cp6.capacity_group_session',true)");
            if(await check.ExecuteScalarAsync(ct) as string!=old.Id)
                lock(Sessions)
                    if(Sessions.TryGetValue(transaction,out var found) && ReferenceEquals(found,old))
                        Sessions.Remove(transaction);
        }
        var marker=grouped?new SessionMarker(Guid.NewGuid().ToString("N")):null;
        lock(Sessions)
        {
            if(Sessions.TryGetValue(transaction,out _)) throw Error("CAPACITY_LOCK_PLAN_ALREADY_OPEN");
            Sessions.Add(transaction,marker??new object());
        }
        if(marker!=null)
            await Execute("SELECT set_config('cp6.capacity_group_session',@id,true)",ct,("id",marker.Id));
    }

    internal static string GroupDigest(object value)=>Hash(Canonical(value));
    private static Operation GroupOperation(StockSourceCanonicalV1 canonical,Domain d)=>
        new("WMS-STOCK-01",GroupDigest(new {contract="STOCK_GROUP/1",canonical,domain=DomainKey(d)}));

    internal static void RequireMeasure(Range bound,string metric,long numerator,long denominator)
    {
        var (from,to)=Bounds(bound);
        if(numerator<0 || denominator<=0 || (to-from)*numerator!=Quantity(metric)*denominator)
            throw Error("CAPACITY_CONVERSION_NOT_EXACT");
    }

    internal static void RequireEvidence(Evidence proof)=>Ref(proof);

    // 旧份额不存分子分母，按登记总量和登记区间还原比例。异单位义务只比较实际核销的计量。
    private static void CheckRegisteredRate(Share prior,GroupItem item)
    {
        var f=item.Basis.Fragment;
        CheckDigest(prior.Conversion,f.Conversion);
        if(prior.Uom!=item.Unit)
        {
            if(prior.Kind=="PHYSICAL") throw Error("CAPACITY_SHARE_MISMATCH");
            return;
        }
        var (start,end)=Bounds(prior.Range);
        if(Quantity(prior.CapacityQuantity)*f.Denominator!=(end-start)*f.Numerator)
            throw Error("CAPACITY_SHARE_MISMATCH");
    }

    private static InvalidOperationException Mismatch()=>Error("CAPACITY_SHARE_MISMATCH");

    private sealed record TransitSpan(int Position,Guid Posting,string LineKey,int Ordinal,Guid Root,
        decimal Start,decimal End);
    private sealed record TransitQuery(string LineKey,ReturnStockCodeV1 Unit,Guid RootId,string Account,
        decimal Start,decimal End,StockTransitPairV1? Origin=null,bool ZeroAnchor=false);
    private sealed record PostedRow(Guid Posting,string Producer,string ExecutionKey,string ScopeDigest,
        string ResultDigest,byte[] Body,byte[] Intent);
    private sealed record PostedIntent(Guid Environment,string Mode,Guid? Sandbox,ReturnStockManifestV1 Manifest,ReturnStockPlanRequestV1 Request,
        StockPostingLineAuthorityV1[] Lines,StockCapacityProofV1? CapacityGroup);
    private sealed record Posting(PostedIntent Intent,ReturnStockResponseV1 Response,StockSourceCanonicalV1 Canonical);
    private sealed record DispatchRelease(Domain Domain,Operation Op,string Digest,string InputDigest,
        StockCapacityFragmentV1 Fragment,Share? Original,Code Unit);
    private sealed record ReleaseRow(int Position,byte[] Result,string InputDigest,byte[] Body,decimal Used);
    internal sealed record TransitRate(string Line,Guid Root,decimal Start,decimal End,Domain Domain,
        Share Original,Evidence Conversion);

    // 只按锁住的 Root、在途账户和实际交集找正负腿，不用执行时间推断提交次序。
    // 每份不可变回执只读一次。仓库不是空间的一部分，原执行的范围摘要按它自己的仓域复算。
    internal static async Task<TransitRate[]?> ReadTransit(CP6Context db,Space space,StockPostingLineEffectV1[] effects,
        StockCommittedCutV1 committed,CancellationToken ct,IEnumerable<(string Line,StockCapacityBasisV1 Basis)>? bindings=null)
    {
        var requested=effects.SelectMany(e=>e.Spans.Select(s=>new TransitQuery(e.LineKey,e.Unit,s.RootId,
            StockPostingLegsV1.Account(e.From),StockRmaPostingV1.Number(s.From),StockRmaPostingV1.Number(s.To)))).ToList();
        // 起点可能属于另一笔已收完的发出，且发出仓可能没有容量指标。独立查该点的原正腿，
        // 和本次持有量共用切点、账户与原件核验，不把历史发出重复加进余额。
        var lines=requested.DistinctBy(q=>(q.LineKey,q.RootId)).ToDictionary(q=>(q.LineKey,q.RootId));
        var anchors=new HashSet<TransitQuery>();
        foreach(var (line,basis) in bindings??[])
        {
            if(basis?.Fragment?.Kind!="REALIZE_UNRECEIVED") continue;
            if(basis.Fragment.Root is not {} root ||
                !lines.TryGetValue((line,root),out var query)) throw Mismatch();
            if(basis.TransitPair is not {} pair)
            {
                anchors.Add(query with {Start=0,End=Number(BigInteger.One),ZeroAnchor=true});
                continue;
            }
            if(pair.Dispatch==Guid.Empty || string.IsNullOrWhiteSpace(pair.LineKey)) throw Mismatch();
            var start=Bounds(pair.RootRange).From;
            anchors.Add(query with {Start=Number(start),End=Number(start+1),Origin=pair});
        }
        requested.AddRange(anchors);
        var rows=await db.Database.SqlQuery<TransitSpan>($"""
            SELECT (q.n-1)::int AS "Position",r.terminal_id AS "Posting",r.line_key AS "LineKey",r.ordinal AS "Ordinal",
                   r.root_id AS "Root",r.range_from AS "Start",r.range_to AS "End"
            FROM unnest({requested.Select(x=>x.RootId).ToArray()},{requested.Select(x=>x.Account).ToArray()},
                        {requested.Select(x=>x.Start).ToArray()},{requested.Select(x=>x.End).ToArray()},
                        {requested.Select(x=>x.Origin?.Dispatch??Guid.Empty).ToArray()},{requested.Select(x=>x.ZeroAnchor).ToArray()})
                 WITH ORDINALITY AS q(root,account,lo,hi,origin,zero_anchor,n)
            JOIN cp6_stock_posting_v1.root_legs r ON r.root_id=q.root AND r.account_digest=q.account
              AND r.range_from<q.hi AND r.range_to>q.lo
              AND (NOT q.zero_anchor OR r.ordinal=1)
              AND (q.origin={Guid.Empty} OR (r.terminal_id=q.origin AND r.ordinal=1))
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE r.tenant_id={db.CurrentTenantId} AND r.terminal_owner='WMS-STOCK-01' AND e.write_kind='POSTING'
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{committed.For(db)}::pg_snapshot)
            """).ToArrayAsync(ct);
        if(rows.Length==0) return null;
        var postings=await Originals(db,space,rows.Select(r=>r.Posting).Distinct().ToArray(),committed,ct);
        var scoped=rows.Where(r=>postings.ContainsKey(r.Posting)).ToLookup(r=>r.Position);
        var releases=new List<DispatchRelease>();
        var matches=new List<(int Position,int Release)>();
        var sources=new Dictionary<Guid,Dictionary<(string,Guid,decimal,decimal),List<int>>>();
        for(var i=0;i<requested.Count;i++)
        {
            var q=requested[i];
            var foundZero=false;
            var changes=new SortedDictionary<decimal,int>{{q.Start,0},{q.End,0}};
            foreach(var row in scoped[i])
            {
                if(!q.ZeroAnchor)
                {
                    var start=Math.Max(q.Start,row.Start);
                    var end=Math.Min(q.End,row.End);
                    var delta=row.Ordinal==1?1:-1;
                    changes[start]=changes.GetValueOrDefault(start)+delta;
                    changes[end]=changes.GetValueOrDefault(end)-delta;
                    if(row.Ordinal==0) continue;
                }
                var posting=postings[row.Posting];
                if(q.ZeroAnchor && !posting.Intent.Lines.Any(l=>l.LineKey==row.LineKey && l.Unit==q.Unit)) continue;
                if(q.Origin is {} origin && (origin.LineKey!=row.LineKey ||
                    !posting.Intent.Lines.Any(l=>l.LineKey==row.LineKey && l.Unit==q.Unit))) throw Mismatch();
                if(!sources.TryGetValue(row.Posting,out var segments))
                    sources.Add(row.Posting,segments=Dispatch(posting,space,releases));
                if(!segments.TryGetValue((row.LineKey,row.Root,row.Start,row.End),out var indices)) throw Mismatch();
                if(q.ZeroAnchor) foundZero=true;
                foreach(var index in indices)
                {
                    if(releases[index].Unit!=new Code(q.Unit.Id,q.Unit.Version)) throw Mismatch();
                    matches.Add((i,index));
                }
            }
            // 只证明原账户发过根零点，允许多次发出或已经收完。无指标时也要核原行、单位和根段。
            if(q.ZeroAnchor)
            {
                if(!foundZero) return null;
                continue;
            }
            int held=0;
            foreach(var (point,delta) in changes)
            {
                held+=delta;
                if(held!=(point==q.End?0:1)) return null;
            }
        }

        var selected=matches.Select(m=>m.Release).Distinct().ToArray();
        var shares=await ReleasedShares(db,space,selected.Select(i=>releases[i]).ToArray(),ct);
        var byIndex=selected.Zip(shares).ToDictionary(p=>p.First,p=>p.Second);
        return matches.Where(m=>requested[m.Position] is {Origin:null,ZeroAnchor:false}).Select(m=>
        {
            var q=requested[m.Position];
            var release=releases[m.Release];
            var f=release.Fragment;
            return new TransitRate(q.LineKey,q.RootId,Number(Quantity(f.PriorRange!.From)),Number(Quantity(f.PriorRange.To)),
                release.Domain,byIndex[m.Release],f.Conversion);
        }).ToArray();
    }

    private static async Task<Dictionary<Guid,Posting>> Originals(CP6Context db,Space space,Guid[] ids,
        StockCommittedCutV1 committed,CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<PostedRow>($"""
            SELECT e.terminal_id AS "Posting",e.producer AS "Producer",e.execution_key AS "ExecutionKey",
                   e.scope_digest AS "ScopeDigest",e.result_digest AS "ResultDigest",p.body AS "Body",p.original_intent AS "Intent"
            FROM cp6_stock_posting_v1.executions e JOIN cp6_stock_posting_v1.results p
              ON (p.tenant_id,p.owner,p.terminal_id)=(e.tenant_id,e.terminal_owner,e.terminal_id)
            WHERE e.tenant_id={db.CurrentTenantId} AND e.terminal_owner='WMS-STOCK-01' AND e.terminal_id=ANY({ids})
              AND e.write_kind='POSTING' AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{committed.For(db)}::pg_snapshot)
            """).ToArrayAsync(ct);
        if(rows.Length!=ids.Length) throw Mismatch();
        var result=new Dictionary<Guid,Posting>();
        foreach(var row in rows)
        {
            var intent=JsonSerializer.Deserialize<PostedIntent>(row.Intent,Json)??throw Mismatch();
            if(intent.Manifest?.Scope==null || intent.Request==null || intent.Lines==null || intent.Environment==Guid.Empty ||
                intent.Mode is not ("REAL" or "DEMO") ||
                (intent.Mode=="REAL"?intent.Sandbox!=null:intent.Sandbox.GetValueOrDefault()==Guid.Empty) ||
                StockPostingProviderV1.ScopeDigest(intent.Environment,intent.Mode,intent.Sandbox,intent.Manifest.Scope)!=row.ScopeDigest)
                throw Mismatch();
            if(intent.Environment!=space.EnvironmentId || intent.Sandbox!=space.SandboxScopeId ||
                intent.Mode!=(space.Mode=="PRODUCTION"?"REAL":"DEMO")) continue;
            var response=JsonSerializer.Deserialize<ReturnStockResponseV1>(row.Body,Json)??throw Mismatch();
            if(response.OperationId!=row.Posting || response.Status!="SUCCEEDED" || response.Result==null ||
                response.Simulation!=(intent.Mode=="DEMO") || response.Locator?.Producer!=row.Producer ||
                response.Locator.ExecutionKey!=row.ExecutionKey || RmaFormalStoreV1.Digest(response)!=row.ResultDigest)
                throw Mismatch();
            result.Add(row.Posting,new(intent,response,new(row.Producer,row.ExecutionKey)));
        }
        return result;
    }

    // 先从原发出回执取实际操作引用，原行和专业证明独立限定应有片段。没有指标也必须有该根段的原行。
    private static Dictionary<(string,Guid,decimal,decimal),List<int>> Dispatch(Posting posting,Space space,List<DispatchRelease> releases)
    {
        var (intent,response,canonical)=posting;
        if(intent.Manifest.PostingKind is not ("TRANSIT_DISPATCH" or "SHIP")) throw Mismatch();
        var refs=(response.Result!.CapacityTransitions??[]).ToLookup(r=>r.OperationKey);
        var expected=new Dictionary<string,List<(Guid Location,Guid Root)>>();
        var segments=new Dictionary<(string,Guid,decimal,decimal),List<int>>();
        var groups=intent.CapacityGroup==null?null:StockCapacityGroupV1.Groups(response.OperationId,canonical,intent.CapacityGroup)
            .ToDictionary(g=>g.Domain);
        var inputs=groups?.ToDictionary(p=>p.Key,p=>GroupDigest(new {action="STOCK_GROUP",input=p.Value}));
        var originals=groups?.Values.SelectMany(g=>g.Items).ToDictionary(i=>(i.LineKey,i.Side,i.Basis.Domain,i.Basis.Fragment),i=>i.Basis.Original);
        if(!intent.Request.Data.TryGetProperty("lines",out var data) || data.ValueKind!=JsonValueKind.Array) throw Mismatch();
        var lines=data.EnumerateArray().ToDictionary(l=>l.GetProperty("clientLineKey").GetString()!);
        foreach(var line in intent.Lines)
        {
            var cuts=line.Capacity??[];
            if(line.Places is not {Length:1}) throw Mismatch();
            var location=line.Places[0].Location;
            var roots=response.Result.Roots.Where(r=>r.LineKey==line.LineKey).Select(r=>r.RootId).ToHashSet();
            var original=intent.Manifest.Parts.SingleOrDefault(p=>p.ClientLineKey==line.LineKey);
            if(original==null || original.BaseUomRef!=line.Unit || roots.Count==0) throw Mismatch();
            if(!lines.TryGetValue(line.LineKey,out var wire) || !wire.TryGetProperty("spans",out var selection) ||
                selection.Deserialize<ReturnStockSpanV1[]>(Json) is not {Length:>0} spans) throw Mismatch();
            foreach(var span in spans)
            {
                if(!roots.Contains(span.RootId)) throw Mismatch();
                segments.Add((line.LineKey,span.RootId,StockRmaPostingV1.Number(span.From),StockRmaPostingV1.Number(span.To)),[]);
            }
            if(groups!=null)
            {
                var leg=intent.CapacityGroup!.Legs.SingleOrDefault(l=>l.LineKey==line.LineKey && l.Side=="FROM");
                if(leg==null || leg.Location!=location || leg.Unit!=line.Unit || leg.Basis.Length!=cuts.Sum(c=>c.Fragments.Length) ||
                    leg.Basis.Length!=spans.Length*cuts.Length)
                    throw Mismatch();
            }
            foreach(var cut in cuts)
            foreach(var f in cut.Fragments)
            {
                if(cut.Side!="FROM" || f.Kind!="RELEASE_PHYSICAL" || f.Root is not {} root || !roots.Contains(root) ||
                    f.Prior==null || f.PriorRange==null || f.Conversion==null) throw Mismatch();
                var start=StockRmaPostingV1.Number(f.From);
                var end=StockRmaPostingV1.Number(f.To);
                var bound=f.PriorRange;
                if(Number(Quantity(bound.From))!=start || Number(Quantity(bound.To))!=end) throw Mismatch();
                Operation op;
                string digest;
                Share? prior=null;
                if(groups==null)
                {
                    if(cut.Domain.LocationId!=location || cut.Domain.WarehouseId!=line.Places[0].Warehouse) throw Mismatch();
                    op=StockPostingCapacityV1.PartOperation(response.OperationId,line.LineKey,cut,root,bound);
                    digest=GroupDigest(new {action="RELEASE",input=new {source=f.Prior,range=bound,authority=f.Relation}});
                }
                else
                {
                    if(!originals!.TryGetValue((line.LineKey,"FROM",cut.Domain,f),out prior) || prior==null) throw Mismatch();
                    op=GroupOperation(canonical,cut.Domain);
                    digest=inputs![cut.Domain];
                }
                var reference=refs[op.Key].FirstOrDefault()??throw Mismatch();
                if(!expected.TryGetValue(op.Key,out var members)) expected.Add(op.Key,members=[]);
                members.Add((location,root));
                var key=(line.LineKey,root,start,end);
                if(!segments.TryGetValue(key,out var indices)) throw Mismatch();
                indices.Add(releases.Count);
                releases.Add(new(cut.Domain,op,reference.Digest,digest,f,prior,new(line.Unit.Id,line.Unit.Version)));
            }
            foreach(var span in spans)
                if(segments[(line.LineKey,span.RootId,StockRmaPostingV1.Number(span.From),StockRmaPostingV1.Number(span.To))].Count!=cuts.Length)
                    throw Mismatch();
        }
        if(refs.Count!=expected.Count) throw Mismatch();
        foreach(var (op,members) in expected)
        {
            var batch=refs[op].ToArray();
            if(batch.Any(r=>r.Environment!=space.EnvironmentId || r.Sandbox!=space.SandboxScopeId || r.Digest!=batch[0].Digest) ||
                !members.Order().SequenceEqual(batch.Select(r=>(r.Location,r.Root)).Order())) throw Mismatch();
        }
        return segments;
    }

    // 以回执引用、操作原文摘要和旧份额键同时约束查询。主键最后一列也要核，不能用一次操作的另一段充数。
    private static async Task<Share[]> ReleasedShares(CP6Context db,Space space,DispatchRelease[] releases,CancellationToken ct)
    {
        if(releases.Length==0) return [];
        var sandbox=space.SandboxScopeId??Guid.Empty;
        var rows=await db.Database.SqlQuery<ReleaseRow>($"""
            /* stock-transit-release */
            SELECT (q.n-1)::int AS "Position",o.result_bytes AS "Result",o.input_digest AS "InputDigest",
                   s.body_bytes AS "Body",u.capacity_quantity AS "Used"
            FROM unnest({releases.Select(r=>DomainKey(r.Domain)).ToArray()},{releases.Select(r=>Key(r.Fragment.Prior!)).ToArray()},
                        {releases.Select(r=>GroupDigest(r.Op)).ToArray()},{releases.Select(r=>Number(Quantity(r.Fragment.PriorRange!.From))).ToArray()},
                        {releases.Select(r=>Number(Quantity(r.Fragment.PriorRange!.To))).ToArray()})
                 WITH ORDINALITY AS q(domain,share,op,lo,hi,n)
            JOIN cp6_capacity_v1.used_ranges u ON u.domain_key=q.domain AND u.share_key=q.share AND u.operation_key=q.op
              AND u.range_from=q.lo AND u.range_to=q.hi
            JOIN cp6_capacity_v1.shares s USING(environment_id,sandbox_id,tenant_id,domain_key,share_key)
            JOIN cp6_capacity_v1.operations o ON (o.environment_id,o.sandbox_id,o.tenant_id,o.domain_key,o.operation_key)
                =(u.environment_id,u.sandbox_id,u.tenant_id,u.domain_key,u.operation_key)
            WHERE u.environment_id={space.EnvironmentId} AND u.sandbox_id={sandbox} AND u.tenant_id={db.CurrentTenantId}
              AND u.kind='RELEASED' AND s.kind='PHYSICAL'
            """).ToArrayAsync(ct);
        if(rows.Length!=releases.Length) throw Mismatch();
        var result=new Share[rows.Length];
        foreach(var row in rows)
        {
            var expected=releases[row.Position];
            var f=expected.Fragment;
            var receipt=JsonSerializer.Deserialize<Receipt>(row.Result,Json)??throw Mismatch();
            var prior=JsonSerializer.Deserialize<Share>(row.Body,Json)??throw Mismatch();
            if(result[row.Position]!=null || row.InputDigest!=expected.InputDigest || Hash(row.Result)!=expected.Digest || receipt.Space!=space ||
                receipt.TenantId!=db.CurrentTenantId || receipt.Operation!=expected.Op || receipt.Result.Domain!=expected.Domain ||
                receipt.Action!=(expected.Original==null?"RELEASE":"STOCK_GROUP") || receipt.InputDigest!=expected.InputDigest ||
                prior.Kind!="PHYSICAL" || prior.Key!=f.Prior || prior.Original.Id!=f.Root || prior.Uom!=expected.Unit ||
                expected.Original!=null && expected.Original!=prior || Measure(prior,f.PriorRange!)!=StockDirectMoveValuesV1.Number(f.MetricQuantity) ||
                row.Used!=StockRmaPostingV1.Number(f.MetricQuantity)) throw Mismatch();
            CheckDigest(prior.Conversion,f.Conversion);
            result[row.Position]=prior;
        }
        return result;
    }

    private static void CheckDigest(Evidence saved,Evidence current)
    {
        if(saved.Owner==current.Owner && saved.Id==current.Id && saved.Version==current.Version && saved.Digest!=current.Digest)
            throw Mismatch();
    }

    // 同单位也要核坐标，不能只核长度。异单位用原义务的整份计量作分母依据，所有乘积用八位定点整数。
    private static void CheckProjection(Share due,Code unit,StockCapacityFragmentV1 f,StockTransitPairV1? pair)
    {
        var (start,end)=Bounds(new(f.From,f.To));
        var (left,right)=Bounds(f.PriorRange!);
        var (first,last)=Bounds(due.Range);
        var rootOrigin=BigInteger.Zero;
        var dueOrigin=first;
        var capacity=Quantity(due.CapacityQuantity);
        bool Maps(BigInteger root,BigInteger obligation)=>due.Uom==unit
            ? root-rootOrigin==obligation-dueOrigin
            : capacity>0 && f.Numerator>0 &&
              (root-rootOrigin)*f.Numerator*(last-first)==(obligation-dueOrigin)*capacity*f.Denominator;
        if(pair!=null)
        {
            var roots=Bounds(pair.RootRange);
            var obligations=Bounds(pair.ObligationRange);
            rootOrigin=roots.From;
            dueOrigin=obligations.From;
            if(dueOrigin<first || obligations.To>last || start<rootOrigin || end>roots.To ||
                left<dueOrigin || right>obligations.To || !Maps(roots.To,obligations.To)) throw Mismatch();
        }
        // 无显式配对只保留根零点对应原义务起点的旧映射。
        if(left<first || right>last || !Maps(start,left) || !Maps(end,right)) throw Mismatch();
    }

    private static void CheckFrozenPair(GroupItem current,StockCapacityFragmentV1 previous,StockTransitPairV1? pair,
        bool legacyPiece=false)
    {
        var f=current.Basis.Fragment;
        if((!legacyPiece && current.Basis.TransitPair!=pair) ||
            (BigInteger)previous.Numerator*f.Denominator!=(BigInteger)f.Numerator*previous.Denominator) throw Mismatch();
        // 单片从未存过配对，只能用本次核实的完整映射复算。登记组省略字段也已冻结零点关系。
        if(legacyPiece || pair==null) CheckProjection(current.Basis.Original!,current.Unit,previous,current.Basis.TransitPair);
    }

    internal static async Task<bool> CheckTransitReceipts(CP6Context db,Space space,GroupInput[] groups,
        StockPostingLineEffectV1[] effects,StockCommittedCutV1 committed,CancellationToken ct,TransitRate[]? rates=null)
    {
        rates??=await ReadTransit(db,space,effects,committed,ct,
            groups.SelectMany(g=>g.Items.Select(i=>(i.LineKey,i.Basis))));
        if(rates==null) return false;
        var byRoot=rates.ToLookup(r=>(r.Line,r.Root));
        var pairs=new Dictionary<(Domain,Guid,ShareKey),GroupItem>();
        foreach(var group in groups)
        foreach(var item in group.Items)
        {
            var f=item.Basis.Fragment;
            var start=Number(Quantity(f.From));
            var end=Number(Quantity(f.To));
            foreach(var sent in byRoot[(item.LineKey,f.Root!.Value)])
            {
                if(start>=sent.End || end<=sent.Start) continue;
                CheckDigest(sent.Conversion,f.Conversion);
                if(DomainKey(sent.Domain)!=DomainKey(group.Domain)) continue;
                if(sent.Domain!=group.Domain) throw Mismatch();
                CheckRegisteredRate(sent.Original,item);
            }
            if(item.Basis.Original is {Kind:"UNRECEIVED"} due)
            {
                CheckProjection(due,item.Unit,f,item.Basis.TransitPair);
                var key=(group.Domain,f.Root.Value,due.Key);
                if(!pairs.TryAdd(key,item)) CheckFrozenPair(pairs[key],f,item.Basis.TransitPair);
            }
        }
        await CheckPhysicalHistory(db,space,groups,pairs,effects,committed,ct);
        return true;
    }

    private sealed record LegacyUse(Guid Posting,string Line,string Account,StockCapacityFragmentV1 Fragment);
    private sealed record PhysicalKey(Domain Domain,Guid Root,ShareKey Share,Operation Op,LegacyUse? Use);
    private sealed record PhysicalRow(int Position,byte[] Body);

    // 旧单片的实物量和义务实耗分别写入。用原操作定位真实核销，再核同一在途账户的出腿。
    private static async Task CheckLegacyUses(CP6Context db,Space space,PhysicalKey[] keys,CancellationToken ct)
    {
        if(keys.Length==0) return;
        var uses=keys.Select(k=>k.Use!).ToArray();
        var sandbox=space.SandboxScopeId??Guid.Empty;
        var matched=await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value"
            FROM unnest({keys.Select(k=>DomainKey(k.Domain)).ToArray()},{keys.Select(k=>GroupDigest(k.Op)).ToArray()},
                        {uses.Select(u=>Key(u.Fragment.Prior!)).ToArray()},{uses.Select(u=>Number(Quantity(u.Fragment.PriorRange!.From))).ToArray()},
                        {uses.Select(u=>Number(Quantity(u.Fragment.PriorRange!.To))).ToArray()},{uses.Select(u=>Number(Quantity(u.Fragment.MetricQuantity))).ToArray()},
                        {uses.Select(u=>u.Posting).ToArray()},{uses.Select(u=>u.Line).ToArray()},{uses.Select(u=>u.Account).ToArray()},
                        {keys.Select(k=>k.Root).ToArray()},{uses.Select(u=>Number(Quantity(u.Fragment.From))).ToArray()},
                        {uses.Select(u=>Number(Quantity(u.Fragment.To))).ToArray()})
                 AS q(domain,op,share,lo,hi,amount,posting,line,account,root,start_at,end_at)
            JOIN cp6_capacity_v1.used_ranges u ON u.domain_key=q.domain AND u.operation_key=q.op AND u.share_key=q.share
              AND u.range_from=q.lo AND u.range_to=q.hi AND u.capacity_quantity=q.amount AND u.kind='REALIZED'
            JOIN cp6_stock_posting_v1.root_legs r ON r.tenant_id=u.tenant_id AND r.terminal_owner='WMS-STOCK-01'
              AND r.terminal_id=q.posting AND r.line_key=q.line AND r.ordinal=0 AND r.account_digest=q.account
              AND r.root_id=q.root AND r.range_from=q.start_at AND r.range_to=q.end_at
            WHERE u.environment_id={space.EnvironmentId} AND u.sandbox_id={sandbox} AND u.tenant_id={db.CurrentTenantId}
            """).SingleAsync(ct);
        if(matched!=keys.Length) throw Mismatch();
    }

    // 前几次实收可与本段完全不相交。用 root_legs 的租户、根前缀取已提交入位操作，
    // 再由真实库存回执定位新旧两种实物份额。只比较同一原单位和换算身份，不在域内枚举所有份额。
    private static async Task CheckPhysicalHistory(CP6Context db,Space space,GroupInput[] groups,
        Dictionary<(Domain,Guid,ShareKey),GroupItem> pairs,StockPostingLineEffectV1[] effects,
        StockCommittedCutV1 committed,CancellationToken ct)
    {
        if(groups.Length==0) return;
        var accounts=effects.ToDictionary(e=>e.LineKey,e=>StockPostingLegsV1.Account(e.From),StringComparer.Ordinal);
        var implicitOwners=new Dictionary<(Domain,Guid),ShareKey>();
        foreach(var ((domain,root,prior),item) in pairs)
            if(item.Basis.TransitPair==null && !implicitOwners.TryAdd((domain,root),prior)) throw Mismatch();

        // 有多份义务本身不构成冲突。只在本次沿用零点时，排除原件已将零点给另一份义务的情形。
        void CheckZeroOwner(Domain domain,Guid root,ShareKey prior,StockTransitPairV1? pair)
        {
            if(implicitOwners.TryGetValue((domain,root),out var owner) && owner!=prior &&
                (pair==null || Bounds(pair.RootRange).From.IsZero)) throw Mismatch();
        }
        foreach(var ((domain,root,prior),item) in pairs)
            CheckZeroOwner(domain,root,prior,item.Basis.TransitPair);
        var arrivals=groups.SelectMany(g=>g.Items).ToLookup(i=>(i.Basis.Domain,i.Basis.Fragment.Root!.Value));
        var roots=arrivals.Select(g=>g.Key.Item2).Distinct().ToArray();
        var ids=await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT r.terminal_id AS "Value"
            FROM cp6_stock_posting_v1.root_legs r
            JOIN cp6_stock_posting_v1.legs l USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE r.tenant_id={db.CurrentTenantId} AND r.root_id=ANY({roots}) AND r.terminal_owner='WMS-STOCK-01'
              AND r.ordinal=1 AND l.kind='LOCATION' AND e.write_kind='POSTING'
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{committed.For(db)}::pg_snapshot)
            """).ToArrayAsync(ct);
        if(ids.Length==0) return;
        var history=await Originals(db,space,ids,committed,ct);
        var keys=new List<PhysicalKey>();
        foreach(var (posting,(intent,response,canonical)) in history)
        {
            var references=response.Result!.CapacityTransitions??[];
            LegacyUse? CheckPrevious(Domain domain,Guid root,StockCapacityFragmentV1 fragment,StockTransitPairV1? pair,
                StockPostingLineAuthorityV1? legacy=null)
            {
                if(intent.Manifest.PostingKind!="TRANSIT_RECEIVE" || fragment.Kind!="REALIZE_UNRECEIVED" ||
                    fragment.Prior is not {} prior) return null;
                if(legacy==null || Quantity(fragment.From).IsZero) CheckZeroOwner(domain,root,prior,pair);
                if(!pairs.TryGetValue((domain,root,prior),out var current)) return null;
                CheckFrozenPair(current,fragment,pair,legacy!=null);
                if(legacy==null) return null;
                if(current.Unit!=new Code(legacy.Unit.Id,legacy.Unit.Version) ||
                    !MatchesMeasure(current.Basis.Original!,fragment.PriorRange!,fragment.MetricQuantity)) throw Mismatch();
                return new(posting,legacy.LineKey,accounts[current.LineKey],fragment);
            }
            void Add(Domain domain,Guid location,Guid root,ShareKey share,Operation op,LegacyUse? use=null)
            {
                if(!arrivals.Contains((domain,root))) return;
                if(!references.Any(r=>r.Root==root && r.OperationKey==op.Key && r.Location==location &&
                    r.Environment==space.EnvironmentId && r.Sandbox==space.SandboxScopeId)) throw Mismatch();
                keys.Add(new(domain,root,share,op,use));
            }
            if(intent.CapacityGroup is {} proof)
            {
                foreach(var group in StockCapacityGroupV1.Groups(posting,canonical,proof))
                foreach(var item in group.Items)
                    if(item.Added is {} added)
                    {
                        CheckPrevious(group.Domain,added.Original.Id,item.Basis.Fragment,item.Basis.TransitPair);
                        Add(group.Domain,item.Location,added.Original.Id,added.Key,GroupOperation(canonical,group.Domain));
                    }
            }
            else
            {
                foreach(var line in intent.Lines)
                foreach(var cut in (line.Capacity??[]).Where(c=>c.Side=="TO"))
                foreach(var f in cut.Fragments)
                {
                    var root=f.Root??response.Result.Roots.Single(r=>r.LineKey==line.LineKey).RootId;
                    var bound=new Range(StockDirectMoveValuesV1.Text(StockDirectMoveValuesV1.Number(f.From)),
                        StockDirectMoveValuesV1.Text(StockDirectMoveValuesV1.Number(f.To)));
                    var op=StockPostingCapacityV1.PartOperation(posting,line.LineKey,cut,root,bound);
                    var normalized=f with {From=bound.From,To=bound.To,
                        MetricQuantity=StockDirectMoveValuesV1.Text(StockDirectMoveValuesV1.Number(f.MetricQuantity))};
                    var use=CheckPrevious(cut.Domain,root,normalized,null,line);
                    Add(cut.Domain,cut.Domain.LocationId,root,new(op.Owner,root.ToString("D"),op.Key),op,use);
                }
            }
        }
        if(keys.Count==0) return;
        await CheckLegacyUses(db,space,keys.Where(k=>k.Use!=null).ToArray(),ct);
        var sandbox=space.SandboxScopeId??Guid.Empty;
        var rows=await db.Database.SqlQuery<PhysicalRow>($"""
            SELECT (q.n-1)::int AS "Position",s.body_bytes AS "Body"
            FROM unnest({keys.Select(k=>DomainKey(k.Domain)).ToArray()},{keys.Select(k=>Key(k.Share)).ToArray()},
                        {keys.Select(k=>GroupDigest(k.Op)).ToArray()}) WITH ORDINALITY AS q(domain,share,op,n)
            JOIN cp6_capacity_v1.shares s ON s.domain_key=q.domain AND s.share_key=q.share AND s.operation_key=q.op
            WHERE s.environment_id={space.EnvironmentId} AND s.sandbox_id={sandbox} AND s.tenant_id={db.CurrentTenantId}
              AND s.kind='PHYSICAL'
            """).ToArrayAsync(ct);
        if(rows.Length!=keys.Count) throw Mismatch();
        foreach(var row in rows)
        {
            var key=keys[row.Position];
            var prior=JsonSerializer.Deserialize<Share>(row.Body,Json)??throw Mismatch();
            if(prior.Key!=key.Share || prior.Kind!="PHYSICAL" || prior.Original.Id!=key.Root) throw Mismatch();
            if(key.Use?.Fragment is {} old && (prior.Range!=new Range(old.From,old.To) ||
                prior.CapacityQuantity!=old.MetricQuantity)) throw Mismatch();
            foreach(var item in arrivals[(key.Domain,key.Root)])
            {
                var current=item.Basis.Fragment.Conversion;
                if(prior.Uom==item.Unit && prior.Conversion.Owner==current.Owner &&
                    prior.Conversion.Id==current.Id && prior.Conversion.Version==current.Version)
                    CheckRegisteredRate(prior,item);
            }
        }
    }

    internal static async Task<ReturnStockCapacityRefV1[]> ApplyGroups(CP6Context db,Space space,
        GroupInput[] groups,CancellationToken ct,Func<CancellationToken,Task>? beforeWrite=null)
    {
        if(groups.Length==0)
        {
            if(beforeWrite!=null) await beforeWrite(ct);
            return [];
        }
        var ordered=groups.OrderBy(g=>DomainKey(g.Domain),StringComparer.Ordinal).ToArray();
        var store=await OpenCore(db,space,ordered.Select(g=>g.Domain),true,ct);
        Dictionary<Domain,Snapshot>? openings=null;
        if(beforeWrite!=null)
        {
            // 同序锁齐全部域行后才复读资格。每域只有一个合并后的净变化，不能复用期初分笔写。
            openings=new();
            foreach(var input in ordered)
                openings.Add(input.Domain,await store.SnapshotCore(input.Domain,ct));
            if(!Sessions.TryGetValue(store.transaction,out var item) || item is not SessionMarker marker)
                throw Error("CAPACITY_LOCK_PLAN_ALREADY_OPEN");
            await beforeWrite(ct);
            store.Require();
            await using var check=store.Command("SELECT current_setting('cp6.capacity_group_session',true)");
            if(await check.ExecuteScalarAsync(ct) as string!=marker.Id) throw Error("CAPACITY_LOCK_PLAN_ALREADY_OPEN");
            foreach(var input in ordered) await store.CheckOpening(input,openings[input.Domain],ct);
        }
        var results=new List<ReturnStockCapacityRefV1>();
        foreach(var input in ordered)
        {
            var operation=GroupOperation(input.Canonical,input.Domain);
            // Mutate 只读一次期初，逐段精确登记，最终才核总限和推进域头。
            var result=await store.Mutate(operation,input.Domain,"STOCK_GROUP",input,input.Condition,
                (op,t)=>store.WriteGroup(input,op,t),ct,openings?[input.Domain]);
            var digest=Hash(System.Text.Encoding.UTF8.GetBytes(result));
            foreach(var item in input.Items)
                results.Add(new(space.EnvironmentId,space.SandboxScopeId,item.Location,
                    item.Basis.Fragment.Root!.Value,operation.Key,digest));
        }
        return results.ToArray();
    }

    private async Task CheckOpening(GroupInput group,Snapshot before,CancellationToken ct)
    {
        var operation=Hash(Canonical(GroupOperation(group.Canonical,group.Domain)));
        await using var prior=Command("""
            SELECT input_bytes FROM cp6_capacity_v1.operations
            WHERE tenant_id=@t AND environment_id=@e AND sandbox_id=@s AND domain_key=@d AND operation_key=@op
            """,("d",DomainKey(group.Domain)),("op",operation));
        if(await prior.ExecuteScalarAsync(ct) is byte[] saved)
        {
            if(!saved.SequenceEqual(Canonical(new {action="STOCK_GROUP",input=group}))) throw Error("CAPACITY_OPERATION_INPUT_CONFLICT");
            return;
        }
        var expected=Revision(group.Condition.ExpectedRevision);
        if(Revision(before.Revision)!=expected) throw Error("CAPACITY_REVISION_CONFLICT");
        if(expected==long.MaxValue) throw Error("CAPACITY_REVISION_EXHAUSTED");
        var delta=await WriteGroup(group,operation,ct,checkOnly:true);
        var physical=Quantity(before.Physical)+delta.Physical;
        var unreceived=Quantity(before.Unreceived)+delta.Unreceived;
        QuantityText(physical);
        QuantityText(unreceived);
        QuantityText(physical+unreceived);
        if(group.Condition.Limit!=null && physical+unreceived>Quantity(group.Condition.Limit))
            throw Error("CAPACITY_LIMIT_EXCEEDED");
    }

    private async Task<(BigInteger Physical,BigInteger Unreceived)> WriteGroup(GroupInput group,string operation,CancellationToken ct,
        bool checkOnly=false)
    {
        BigInteger physical=0,unreceived=0;
        foreach(var item in group.Items)
        {
            var f=item.Basis.Fragment;
            if(f.Prior!=null)
            {
                var prior=await FindShare(group.Domain,f.Prior,ct)??throw Error("CAPACITY_SHARE_NOT_FOUND");
                if(prior!=item.Basis.Original) throw Error("CAPACITY_SHARE_MISMATCH");
                var release=f.Kind=="RELEASE_PHYSICAL";
                if(release ? prior.Kind!="PHYSICAL" || prior.Original.Id!=f.Root : prior.Kind!="UNRECEIVED")
                    throw Error("CAPACITY_SHARE_MISMATCH");
                CheckRegisteredRate(prior,item);
                if(!MatchesMeasure(prior,f.PriorRange!,f.MetricQuantity)) throw Error("CAPACITY_SHARE_MISMATCH");
                var used=await Use(group.Domain,prior,f.PriorRange!,release?"RELEASED":"REALIZED",operation,ct,checkOnly);
                if(release) physical-=used;
                else unreceived-=used;
            }
            if(item.Added is {} added)
            {
                if(checkOnly)
                {
                    Validate(added);
                    if(await FindShare(group.Domain,added.Key,ct)!=null) throw Error("CAPACITY_SHARE_ALREADY_REGISTERED");
                }
                else await InsertShare(group.Domain,added,operation,ct);
                physical+=Quantity(added.CapacityQuantity);
            }
        }
        return (physical,unreceived);
    }

    // 组操作键定位原文，新增份额按真实端点、Root 和区间定位，不能把操作键当成份额键。
    internal static async Task<GroupInput?> ReadGroup(CP6Context db,Space space,string operation,string digest,CancellationToken ct)
    {
        var sandbox=space.SandboxScopeId??Guid.Empty;
        var op=new Operation("WMS-STOCK-01",operation);
        var row=await db.Database.SqlQuery<StoredGroup>($"""
            SELECT input_bytes AS "Input",result_bytes AS "Result",input_digest AS "InputDigest"
            FROM cp6_capacity_v1.operations WHERE tenant_id={db.CurrentTenantId} AND environment_id={space.EnvironmentId}
              AND sandbox_id={sandbox} AND operation_key={Hash(Canonical(op))} AND result_digest={digest}
            """).SingleOrDefaultAsync(ct);
        if(row==null) return null;
        var receipt=JsonSerializer.Deserialize<Receipt>(row.Result,Json)!;
        if(receipt.Action!="STOCK_GROUP" || receipt.Space!=space || receipt.TenantId!=db.CurrentTenantId ||
            receipt.Operation!=op || receipt.InputDigest!=row.InputDigest) return null;
        using var body=JsonDocument.Parse(row.Input);
        if(body.RootElement.GetProperty("action").GetString()!="STOCK_GROUP") return null;
        var group=body.RootElement.GetProperty("input").Deserialize<GroupInput>(Json)!;
        return group.Domain==receipt.Result.Domain && GroupOperation(group.Canonical,group.Domain)==op ? group : null;
    }
}
