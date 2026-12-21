using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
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
        if(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.pool_writes w
              JOIN cp6_stock_posting_v1.action_results a ON (a.tenant_id,a.terminal_owner,a.terminal_id)=
                (w.tenant_id,w.owner,w.original_id)
              WHERE w.tenant_id={db.CurrentTenantId} AND w.pool_id={row}
                AND convert_from(a.original_intent,'UTF8')::jsonb->'reservationPool' IS NOT NULL) AS "Value"
            """).SingleAsync(ct))throw Error("RESERVATION_WRITER_FENCED",409);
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
        bool write,CancellationToken ct)
    {
        if(provider is not IReservationDispositionAuthorityV1 source)
            throw write?Error("SOURCE_CURRENT_UNKNOWN",409):Hidden();
        var f=await source.InspectAsync(db,actor,r,reservation,claim,operation,decision,uses,write,ct);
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
        return f.Dispositions is {Length:>0}?Digest(new {original,f.Dispositions}):Digest(original);
    }
    internal static RsvUseFact? Fact(RsvInspection f,RsvUseInput request)
    {
        var facts=f.Facts.Where(x=>x?.Request!=null && x.Request.Producer==request.Producer &&
            x.Request.ExecutionIdentity==request.ExecutionIdentity).ToArray();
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

    internal static async Task Admit(CP6Context db,OperationsAccessV1 actor,IReservationAuthorityV1 provider,
        RsvRequest r,RsvUseInput input,RsvRange[] demand,CancellationToken ct)
    {
        var store=new ReservationStoreV1(db,actor);
        async Task<string> Verify(CancellationToken t)
        {
            await RequireOpen(store,r.Id,demand,t);
            var f=await Inspect(db,actor,provider,r,input.ReservationId,input.ClaimId,"use",null,[input],true,t);
            var now=await db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(t);
            RequireSource(f.Source,now);
            if(!Complete(f.Participants) || f.Facts.Length!=1 ||
                Fact(f,input) is not {State:"REGISTERED_NOT_EXECUTED",AllAliasesClosed:false,SourceReceipt:null,StockReceipt:null})
                throw Error("USE_ADMISSION_UNKNOWN",409);
            return Snapshot(f);
        }
        var observed=await Verify(ct);
        actor.AtCommit(async t=>{
            if(await Verify(t)!=observed)throw Error("USE_FENCE_CHANGED",409);
        });
    }

    // 数量写者已先锁库存图。只对实际由 RSV 创建的 Claim 要求同源登记，旧 Claim 不增加业务门。
    internal static Task<bool> Registered(CP6Context db,Guid claim,CancellationToken ct)=>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.action_results a
              WHERE a.tenant_id={db.CurrentTenantId} AND a.subject_id={claim} AND a.revision=1
                AND convert_from(a.original_intent,'UTF8')::jsonb->'reservationPool' IS NOT NULL) AS "Value"
            """).SingleAsync(ct);

    internal static async Task Posting(CP6Context db,OperationsAccessV1 actor,object provider,StockSourceCanonicalV1 locator,
        string kind,FulfilmentRefV1 decision,ReturnStockScopeV1 scope,StockPostingClaimV1[] claims,CancellationToken ct,
        FulfilmentRefV1? pickIdentity=null)
    {
        var store=new ReservationStoreV1(db,actor);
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
            var actual=group.SelectMany(c=>c.Spans.Select(s=>(c.BindingId,Span:s)));
            var expected=input.Legs.SelectMany(l=>l.Spans.Select(s=>(l.BindingId,Span:s)));
            static string Legs(IEnumerable<(Guid BindingId,ReturnStockSpanV1 Span)> all)=>Digest(all
                .Select(x=>new {x.BindingId,x.Span.RootId,From=Qty(x.Span.From),To=Qty(x.Span.To)})
                .OrderBy(x=>x.BindingId).ThenBy(x=>x.RootId).ThenBy(x=>x.From).ToArray());
            var action=kind=="PICK"?kind:StockPostingManifestV1.Action(kind);
            if(input.ClaimId!=claim || input.ReservationId!=creation.ReservationId || input.Action!=action ||
                group.Any(x=>x.Revision!=input.ExpectedClaimRevision) || input.SourceDecisionRef!=decision ||
                scope!=r.Scope || kind=="PICK" && pickIdentity!=input.ExecutionIdentity || Legs(actual)!=Legs(expected))
                throw Error("USE_IDENTITY_CONFLICT",409);
            await Admit(db,actor,participant.ReservationAuthority,r,input,use.Demand,ct);
        }
    }

}
