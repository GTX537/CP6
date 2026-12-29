using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence.Tenancy;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

internal static class ReservationUseGateV1
{
    // 旧聚合入口不能证明具体 Root 和 Claim。仅拦本租户由真实预留动作接管的准确位置行。
    internal static async Task CheckLegacyRow(CP6Context db,Guid row,CancellationToken ct)
    {
        // 普通移库写者无过账原件读权，只在当前写事务内取得本租户的接管判断。
        var query = db is StockMovementWriteContextV1
            ? db.Database.SqlQuery<bool>($"""SELECT cp6_stock_move_v1.has_reservation_pool({db.CurrentTenantId},{row}) AS "Value" """)
            : db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.pool_writes w
                  JOIN cp6_stock_posting_v1.action_results a ON (a.tenant_id,a.terminal_owner,a.terminal_id)=
                    (w.tenant_id,w.owner,w.original_id)
                  WHERE w.tenant_id={db.CurrentTenantId} AND w.pool_id={row}
                    AND convert_from(a.original_intent,'UTF8')::jsonb->'reservationPool' IS NOT NULL) AS "Value"
                """);
        if (await query.SingleAsync(ct)) throw Error("RESERVATION_WRITER_FENCED",409);
    }

    internal static bool Complete(RsvParticipants? set)
    {
        if(set is not {Complete:true,LegacyExcluded:true,Members.Length:>0} || !Ref(set.Reference) ||
            set.Reference.Owner!=Owner)return false;
        var channels=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in set.Members)
        {
            if(p==null || !Named(p.Channel) || !Named(p.Producer,64) || !Ref(p.Registration) ||
                p.Registration.Owner!=p.Producer || !p.Fenced || !channels.Add(p.Channel))return false;
        }
        return channels.IsSupersetOf(["IN","OUT","TRANSFER","MAT"]);
    }

    internal static async Task<RsvInspection> Inspect(CP6Context db,OperationsAccessV1 actor,IReservationAuthorityV1 provider,
        RsvRequest r,Guid reservation,Guid claim,string operation,FulfilmentRefV1? decision,RsvUseInput[] uses,
        bool write,CancellationToken ct,StockCommittedCutV1? committed=null,bool moveFinal=false)
    {
        if(provider is not IReservationDispositionAuthorityV1 source)
            throw write?Error("SOURCE_CURRENT_UNKNOWN",409):Hidden();
        // 接管后禁止数量来源或旧实现拿自带清单覆盖已撤销、未齐或已换版的登记。
        if(source is not ReservationAuthorityV1 && await new ReservationRosterStoreV1(db)
            .Managed(ReservationRosterStoreV1.Root(db.CurrentTenantId,r),ct))throw Error("SOURCE_CURRENT_UNKNOWN",409);
        var f=committed==null && !moveFinal
            ? await source.InspectAsync(db,actor,r,reservation,claim,operation,decision,uses,write,ct)
            : source is ReservationAuthorityV1 current
                ? await current.InspectAtAsync(db,actor,r,reservation,claim,operation,decision,uses,moveFinal && write,ct,committed,moveFinal)
                : throw Error("SOURCE_CURRENT_UNKNOWN",409);
        if(f?.Source is not {} e || !actor.OwnsContext(db) || !ReferenceEquals(db,e.Db) || !e.Readable ||
            !f.Authorized || e.Transaction==null || !ReferenceEquals(db.Database.CurrentTransaction,e.Transaction) ||
            e.Actor!=actor.ActorId || e.Tenant!=db.CurrentTenantId || e.Mode!=r.Mode || e.Environment!=r.Environment ||
            e.Scope!=r.Scope || e.Reference!=r.Reference || Digest(e.Request)!=Digest(r.Source) ||
            f.ClaimId!=claim || f.ReservationId!=reservation)throw Hidden();
        if(!Ref(f.Control) || !Ref(e.Current) || !Ref(e.WriterFence) || !e.Complete || !e.KernelExclusive ||
            e.SimulationEligibilityChange || e.SimulationStockReceipt || r.Source.Simulation ||
            f.Facts==null || f.Participants==null || !Ref(f.Participants.Reference))throw Error("SOURCE_CURRENT_UNKNOWN",409);
        return f;
    }

    internal static string Snapshot(RsvInspection f)
    {
        var original=new {f.Source.Current,f.Source.WriterFence,f.Control,f.Participants,f.Permit,f.Facts,f.Authorized};
        var digest=f.Dispositions is {Length:>0}?Digest(new {original,f.Dispositions}):Digest(original);
        return f.Stage==null?digest:Digest(new {digest,stage=Freeze(f.Stage).Digest});
    }
    internal static RsvUseFact? Fact(RsvInspection f,RsvUseInput request)
    {
        var facts=f.Facts.Where(x=>x?.Request!=null && x.Request.Producer==request.Producer &&
            x.Request.ExecutionIdentity==request.ExecutionIdentity && x.Request.ClaimId==request.ClaimId).ToArray();
        if(facts.Length!=1 || !facts[0].ServiceAuthorized || Digest(facts[0].Request)!=Digest(request) ||
            f.Participants.Members?.Any(m=>m!=null && m.Producer==request.Producer && m.Fenced)!=true)return null;
        return facts[0];
    }

    internal static async Task RequireOpen(ReservationStoreV1 store,Guid request,RsvRange[] demand,CancellationToken ct)
    {
        if((await store.Stops(request,ct)).Any(s=>ReservationRangesV1.Hits(demand,s.Demand)) ||
           (await store.Fences(request,ct)).Any(s=>ReservationRangesV1.Hits(demand,s.Demand)))
            throw Error("USE_FENCED",409);
    }

    internal static async Task<(RsvUseGroup? Group,FulfilmentRefV1? Roster)> Admit(CP6Context db,OperationsAccessV1 actor,
        IReservationAuthorityV1 provider,RsvRequest r,RsvUseInput input,RsvRange[] demand,CancellationToken ct,
        string operation="use",RsvUse? registered=null,bool posting=false,StockCommittedCutV1? committed=null,
        bool managedMove=false)
    {
        var store=new ReservationStoreV1(db,actor);
        async Task<(string Snapshot,RsvUseGroup? Group,FulfilmentRefV1? Roster,Guid? Sandbox)> Verify(CancellationToken t,
            bool final=false)
        {
            if(operation!="useAbsent")await RequireOpen(store,r.Id,demand,t);
            var f=await Inspect(db,actor,provider,r,input.ReservationId,input.ClaimId,operation,null,[input],
                operation!="usePrepare",t,committed,final && managedMove);
            var now=committed?.ObservedAt ?? await db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(t);
            if(operation!="useAbsent")RequireSource(f.Source,now);
            var fact=Fact(f,input);
            var expected=operation=="usePosting"?"EXECUTION_UNKNOWN":"REGISTERED_NOT_EXECUTED";
            if(!Complete(f.Participants) || f.Facts.Length!=1 || fact==null ||
                (operation=="useAbsent" ? fact.State is not ("NOT_OBSERVED" or "REGISTERED_NOT_EXECUTED" or "CLOSED_NO_EXECUTION") :
                 fact.State!=expected || fact.AllAliasesClosed || fact.SourceReceipt!=null || fact.StockReceipt!=null))
                throw Error("USE_ADMISSION_UNKNOWN",409);
            var roster=provider is ReservationAuthorityV1?f.Participants.Reference:null;
            if(registered!=null && registered.Roster!=roster)throw Error("USE_FENCE_CHANGED",409);
            if(roster!=null && !ReservationWriterCoverageV1.Writers(f.Source.Directory)
                .Any(x=>x.Producer==input.Producer && x.Entry==input.Action))
                throw Error("USE_ADMISSION_UNKNOWN",409);
            var group=f.Stage==null?null:Freeze(f.Stage) with {Roster=roster};
            if(group!=null && !group.Stage.Claims.Any(x=>Digest(x)==Digest(input)))throw Error("USE_IDENTITY_CONFLICT",409);
            return (Snapshot(f),group,roster,f.Source.Directory?.Sandbox);
        }
        var observed=await Verify(ct);
        // 最后域锁后的只读复验不追加回调。初验登记的终检仍核本事务执行和范围。
        if(committed!=null)return (observed.Group,observed.Roster);
        actor.AtCommit(async t=>{
            if((await Verify(t,final:true)).Snapshot!=observed.Snapshot)throw Error("USE_FENCE_CHANGED",409);
            if(posting && observed.Roster!=null)
            {
                var digest=input.Action=="PICK"?Digest(new {r.Environment,r.Mode,Target=r.Scope}):
                    StockPlanContractV1.Digest("STK-SOURCE-SCOPE/1",new {r.Environment,r.Mode,observed.Sandbox,r.Scope});
                if(!await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.executions
                      WHERE tenant_id={db.CurrentTenantId} AND producer={input.Producer}
                      AND execution_key={input.ExecutionIdentity.Id} AND scope_digest={digest}
                      AND writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
                    """).SingleAsync(t))throw Error("USE_FENCE_CHANGED",409);
            }
        });
        return (observed.Group,observed.Roster);
    }

    internal static void Validate(RsvUseInput input)
    {
        if(input==null || !Named(input.UseRequestKey) || !Named(input.Producer,64) || !Ref(input.ExecutionIdentity) ||
            !Ref(input.SourceDecisionRef) || input.ExecutionIdentity.Owner!=input.Producer ||
            input.SourceDecisionRef.Owner!=input.Producer || !Version(input.ExpectedClaimRevision) ||
            input.Action is not ("SHIP" or "CONSUME" or "PICK" or "MOVE") ||
            input.Legs is not {Length:>0 and <=500} || input.Legs.Any(x=>x==null))throw Invalid();
    }

    private static StockPostingLineEffectV1[] Ordered(StockPostingLineEffectV1[] lines)=>
        lines.OrderBy(x=>x.LineKey,StringComparer.Ordinal).Select(x=>x with {
            Spans=x.Spans.OrderBy(s=>s.RootId).ThenBy(s=>Qty(s.From)).ToArray()}).ToArray();

    // 来源只签发一次完整选择。规范化分发顺序，不以当前已经登记的子集反推清单。
    internal static RsvUseGroup Freeze(RsvUseStage stage)
    {
        if(stage.PostingKind is not ("MOVE" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE") ||
           stage.Claims is not {Length:>0 and <=500} || stage.Selection is not {Length:>0 and <=500})
            throw Error("USE_GROUP_INCOMPLETE",409);
        foreach(var input in stage.Claims)Validate(input);
        var first=stage.Claims[0];
        static bool Place(StockPostingLegV1? leg,bool transit)=>transit
            ?leg is {Kind:"TRANSIT",Warehouse:null,Location:null} && Ref(leg.Basis)
            :leg is {Kind:"LOCATION",Basis:null,Warehouse:{} warehouse,Location:{} location} &&
                warehouse!=Guid.Empty && location!=Guid.Empty;
        if(stage.Claims.Any(x=>x.Action!="MOVE" || x.ExecutionIdentity!=first.ExecutionIdentity ||
            x.SourceDecisionRef!=first.SourceDecisionRef || x.ClaimId==Guid.Empty || x.ReservationId==Guid.Empty) ||
            stage.Claims.DistinctBy(x=>x.ClaimId).Count()!=stage.Claims.Length ||
            stage.Claims.DistinctBy(x=>x.UseRequestKey).Count()!=stage.Claims.Length ||
            stage.Selection.Any(l=>l==null || !Named(l.LineKey,64) || l.Leaf?.Producer!=first.Producer ||
                !Named(l.Leaf.OccurrenceKey) || !Named(l.Leaf.EffectKey) || !Code(l.Unit) ||
                !Place(l.From,stage.PostingKind=="TRANSIT_RECEIVE") || !Place(l.To,stage.PostingKind=="TRANSIT_DISPATCH") ||
                l.From.Location==l.To.Location || l.From.Delta>=0 || l.To.Delta!=-l.From.Delta ||
                l.Spans is not {Length:>0} || l.Reverses!=null) ||
            stage.Selection.DistinctBy(x=>x.Leaf).Count()!=stage.Selection.Length ||
            stage.Selection.DistinctBy(x=>x.LineKey).Count()!=stage.Selection.Length)
            throw Error("USE_IDENTITY_CONFLICT",409);
        foreach(var line in stage.Selection)ReservationRangesV1.ValidateSpans(line.Spans,line.To.Delta);
        var legs=stage.Claims.SelectMany(x=>x.Legs).ToArray();
        foreach(var leg in legs)
        {
            if(!Named(leg.Quantity) || !Ref(leg.DemandSourceLineage))throw Invalid("legs");
            ReservationRangesV1.ValidateSpans(leg.Spans,Qty(leg.Quantity,true));
        }
        var spans=legs.SelectMany(x=>x.Spans).ToArray();
        var selected=stage.Selection.SelectMany(x=>x.Spans).ToArray();
        static bool Overlaps(ReturnStockSpanV1[] all)=>all.GroupBy(x=>x.RootId).Any(g=>{
            var sorted=g.OrderBy(x=>Qty(x.From)).ToArray();
            return sorted.Zip(sorted.Skip(1),Overlap).Any(x=>x);
        });
        if(selected.Length>2000 || spans.Length>2000 || Overlaps(selected) || Overlaps(spans) ||
            spans.Any(s=>!selected.Any(x=>x.RootId==s.RootId && Qty(x.From)<=Qty(s.From) && Qty(s.To)<=Qty(x.To))))
            throw Error("USE_IDENTITY_CONFLICT",409);
        var ordered=stage with {Claims=stage.Claims.OrderBy(x=>x.ClaimId).ToArray(),Selection=Ordered(stage.Selection)};
        return new(Hash("TF-RSV-MOVE-1",ordered),ordered);
    }

    private sealed record Occupied(Guid Claim,Guid Binding,Guid Root,decimal From,decimal To);

    // 同一预留、绑定和库存根的相邻区间合并后比较，签发时的分段方式不影响结果。
    private static Occupied[] Merge(IEnumerable<Occupied> all)
    {
        var result=new List<Occupied>();
        foreach(var x in all.OrderBy(x=>x.Claim).ThenBy(x=>x.Binding).ThenBy(x=>x.Root).ThenBy(x=>x.From))
        {
            if(result.Count>0 && result[^1]==x with {From=result[^1].From,To=x.From})result[^1]=result[^1] with {To=x.To};
            else result.Add(x);
        }
        return result.ToArray();
    }

    // 来源的请求、事实和清单可以一致漏报。以完整选择反查已提交的实际占用，与签发的各段双向相等。
    // 未被预留的空余区间合法。限制（HOLD）不是预留占用，仍由库存最终门裁决。
    internal static async Task RequireOccupancy(CP6Context db,RsvUseStage stage,CancellationToken ct)
    {
        var cut=await StockCommittedCutV1.Capture(db,ct);
        var actual=new List<Occupied>();
        foreach(var span in stage.Selection.SelectMany(x=>x.Spans))
        foreach(var slice in await StockControlRangesV1.Read(db,span,ct,cut))
            actual.AddRange(slice.Current.Where(x=>x.State!="HOLD")
                .Select(x=>new Occupied(x.Subject,x.Binding,span.RootId,slice.Start,slice.End)));
        var signed=stage.Claims.SelectMany(c=>c.Legs.SelectMany(l=>l.Spans.Select(s=>
            new Occupied(c.ClaimId,l.BindingId,s.RootId,Qty(s.From),Qty(s.To)))));
        if(!Merge(actual).SequenceEqual(Merge(signed)))throw Error("USE_GROUP_INCOMPLETE",409);
    }

    // 数量写者已先锁库存图。只对实际由 RSV 创建的 Claim 要求同源登记，旧 Claim 不增加业务门。
    internal static Task<bool> Registered(CP6Context db,Guid claim,CancellationToken ct)=>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.action_results a
              WHERE a.tenant_id={db.CurrentTenantId} AND a.subject_id={claim} AND a.revision=1
                AND convert_from(a.original_intent,'UTF8')::jsonb->'reservationPool' IS NOT NULL) AS "Value"
            """).SingleAsync(ct);

    internal static async Task<(RsvRequest Request,RsvUse Use)[]> Members(ReservationStoreV1 store,
        ReservationStoreV1.Entry header,CancellationToken ct)
    {
        var group=header.Value<RsvUseGroup>();
        var inputs=group.Stage.Claims;
        var rows=await store.Decisions(header.Producer!,header.SourceId!,ct);
        if(Freeze(group.Stage).Digest!=group.Digest || rows.Length!=inputs.Length || rows.Any(x=>x.Step!="use"))
            throw Error("USE_GROUP_INCOMPLETE",409);
        var result=new List<(RsvRequest,RsvUse)>();
        foreach(var input in inputs)
        {
            var row=rows.SingleOrDefault(x=>x.ClaimId==input.ClaimId)??throw Error("USE_GROUP_INCOMPLETE",409);
            var use=row.Value<RsvUse>();
            var slot=await store.Slot(input.Producer,input.UseRequestKey,ct);
            if(row.Id!=use.UseId || use.Roster!=group.Roster || row.Revision!=1 || slot==null || slot.ActionId!=header.ActionId || slot.RequestId!=row.RequestId ||
               Digest(use.Input)!=Digest(input) || Digest(slot.Value<RsvUseSlot>())!=Digest(new RsvUseSlot(input,use.Demand)) ||
               await store.Action(use.UseId,"outcome",ct)!=null)throw Error("USE_GROUP_INCOMPLETE",409);
            result.Add((await store.Request(row.RequestId,ct),use));
        }
        return result.ToArray();
    }

    private static string Legs(IEnumerable<(Guid BindingId,ReturnStockSpanV1 Span)> all)=>Digest(all
        .Select(x=>new {x.BindingId,x.Span.RootId,From=Qty(x.Span.From),To=Qty(x.Span.To)})
        .OrderBy(x=>x.BindingId).ThenBy(x=>x.RootId).ThenBy(x=>x.From).ToArray());

    internal static bool Matches(RsvUseInput input,IEnumerable<StockPostingClaimV1> claims)
    {
        var actual=claims.SelectMany(c=>c.Spans.Select(s=>(c.BindingId,Span:s)));
        var expected=input.Legs.SelectMany(l=>l.Spans.Select(s=>(l.BindingId,Span:s)));
        return claims.All(x=>x.Revision==input.ExpectedClaimRevision) && Legs(actual)==Legs(expected);
    }

    // 成功和永久无效果都绑定同一份完整选择。运输别名不能占用另一个预留组的规范身份。
    internal static async Task<ReservationStoreV1.Entry?> PostingGroup(ReservationStoreV1 store,
        StockSourceCanonicalV1 locator,StockSourceCanonicalV1? transport,string kind,FulfilmentRefV1 decision,
        StockPostingClaimV1[] claims,StockPostingLineEffectV1[]? effects,CancellationToken ct)
    {
        if(transport!=null && transport!=locator && await store.Group(transport.Producer,transport.ExecutionKey,ct)!=null)
            throw Error("USE_IDENTITY_CONFLICT",409);
        var header=await store.Group(locator.Producer,locator.ExecutionKey,ct);
        if(header==null)return null;
        var frozen=header.Value<RsvUseGroup>();
        var inputs=frozen.Stage.Claims;
        if(effects==null || kind!=frozen.Stage.PostingKind || Digest(Ordered(effects))!=Digest(frozen.Stage.Selection) ||
            !inputs.Select(x=>x.ClaimId).ToHashSet().SetEquals(claims.Select(x=>x.ClaimId)) ||
            inputs.Any(input=>input.Producer!=locator.Producer || input.ExecutionIdentity.Id!=locator.ExecutionKey ||
                input.SourceDecisionRef!=decision || !Matches(input,claims.Where(x=>x.ClaimId==input.ClaimId))))
            throw Error("USE_IDENTITY_CONFLICT",409);
        return header;
    }

    internal static async Task<string?> Posting(CP6Context db,OperationsAccessV1 actor,object provider,StockSourceCanonicalV1 locator,
        string kind,FulfilmentRefV1 decision,ReturnStockScopeV1 scope,StockPostingClaimV1[] claims,CancellationToken ct,
        FulfilmentRefV1? pickIdentity=null,StockPostingLineEffectV1[]? effects=null,StockSourceCanonicalV1? transport=null,
        bool managed=false,StockCommittedCutV1? committed=null)
    {
        var store=new ReservationStoreV1(db,actor);
        if((provider is IReservationUseParticipantV1 || kind is "MOVE" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE") &&
           await PostingGroup(store,locator,transport,kind,decision,claims,effects,ct) is {} header)
        {
            var frozen=header.Value<RsvUseGroup>();
            var members=await Members(store,header,ct);
            if(provider is not IReservationUseParticipantV1 participant)throw Error("USE_REGISTRATION_REQUIRED",409);
            if(managed && (participant.ReservationAuthority is not ReservationAuthorityV1 || frozen.Roster==null))
                throw Error("USE_REGISTRATION_REQUIRED",409);
            if(committed!=null)
            {
                var requests=members.Select(m=>m.Request.Id).Distinct().ToArray();
                // 不能把切点后才可见的保护、复选或需求登记补进已定位的批次。自写变更同样使批次失效。
                if(await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_reservation_v1.entries
                        WHERE tenant_id={db.CurrentTenantId} AND request_id=ANY({requests})
                        AND (writer_xid=pg_current_xact_id_if_assigned()
                            OR NOT pg_visible_in_snapshot(writer_xid,{committed.For(db)}::pg_snapshot))) AS "Value"
                    """).SingleAsync(ct))throw Error("USE_FENCE_CHANGED",409);
            }
            foreach(var (r,use) in managed ? members.OrderBy(m=>m.Request.Id).ThenBy(m=>m.Use.Input.ClaimId).ToArray() : members)
            {
                var input=use.Input;
                var state=await store.Protection(use.UseId,ct);
                if(state?.Revision!=2 || state.Value<RsvUseProtection>()!=
                    new RsvUseProtection(use.Reference,"1",frozen.Digest,"EXECUTION_UNKNOWN"))
                    throw Error("USE_PROTECTION_REQUIRED",409);
                if(scope!=r.Scope)throw Hidden();
                var signed=await Admit(db,actor,participant.ReservationAuthority,r,input,use.Demand,ct,"usePosting",use,true,committed,
                    managedMove:managed);
                if(signed.Group?.Digest!=frozen.Digest || signed.Roster!=frozen.Roster)throw Error("USE_IDENTITY_CONFLICT",409);
            }
            return frozen.Digest;
        }
        if(managed && claims.Length!=0)throw Error("USE_REGISTRATION_REQUIRED",409);
        foreach(var group in claims.GroupBy(x=>x.ClaimId))
        {
            var claim=group.Key;
            if(!await Registered(db,claim,ct))continue;
            var creation=await store.Entries.SingleOrDefaultAsync(x=>x.Step=="commit" && x.Kind==Create &&
                x.ClaimId==claim,ct);
            if(creation==null)throw Error("USE_REGISTRATION_REQUIRED",409);
            var r=await store.Request(creation.RequestId,ct);
            var record=await store.Entries.SingleOrDefaultAsync(x=>x.Step=="use" && x.RequestId==r.Id &&
                x.Producer==locator.Producer && x.SourceId==locator.ExecutionKey,ct);
            if(record==null || provider is not IReservationUseParticipantV1 participant ||
                await store.Action(record.Id,"outcome",ct)!=null)throw Error("USE_REGISTRATION_REQUIRED",409);
            var use=record.Value<RsvUse>();
            var input=use.Input;
            var action=kind=="PICK"?kind:StockPostingManifestV1.Action(kind);
            if(input.ClaimId!=claim || input.ReservationId!=creation.ReservationId || input.Action!=action ||
                input.SourceDecisionRef!=decision || scope!=r.Scope || kind=="PICK" && pickIdentity!=input.ExecutionIdentity ||
                !Matches(input,group))
                throw Error("USE_IDENTITY_CONFLICT",409);
            if(action=="MOVE")throw Error("USE_PROTECTION_REQUIRED",409);
            await Admit(db,actor,participant.ReservationAuthority,r,input,use.Demand,ct,registered:use,posting:true);
        }
        return null;
    }

}
