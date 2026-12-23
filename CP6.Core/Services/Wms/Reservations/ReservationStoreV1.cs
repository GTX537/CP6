using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

// 读侧排除整个顶层事务，包括已经释放的保存点。写侧复用 Stock 外层事务持有的业务图围栏。
internal sealed class ReservationStoreV1(CP6Context db,OperationsAccessV1 access)
{
    internal sealed record Entry(Guid Id,Guid RequestId,Guid? ActionId,string Step,string? Kind,
        Guid? ReservationId,long? Revision,byte[] Body,string? Producer,string? SourceId,Guid? SuccessorOf,Guid? ClaimId)
    {
        internal T Value<T>()=>JsonSerializer.Deserialize<T>(Body,RmaFormalStoreV1.Json)??throw Error("SOURCE_MAPPING_INCONSISTENT",409);
    }
    internal sealed record Command(Guid CommandId,Guid EntryId,Guid ActorId,string Digest,Guid Target,string Step);
    private sealed record Coverage(Guid Id,string Demand,string Grant,decimal Left,decimal Right,decimal? AcceptedTo,byte[] Body);
    private const string JournalOwner="Main.Wms.Reservation.v1";
    private Guid Tenant=>db.CurrentTenantId;
    internal IQueryable<Entry> Entries=>db.Database.SqlQuery<Entry>($"""
        SELECT id AS "Id",request_id AS "RequestId",action_id AS "ActionId",step AS "Step",kind AS "Kind",
          reservation_id AS "ReservationId",revision AS "Revision",body AS "Body",producer AS "Producer",source_id AS "SourceId",
          successor_of AS "SuccessorOf",claim_id AS "ClaimId"
        FROM cp6_reservation_v1.entries WHERE tenant_id={Tenant} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
        """);
    internal Task<Entry?> Action(Guid action,string step,CancellationToken ct)=>
        Entries.SingleOrDefaultAsync(x=>x.ActionId==action && x.Step==step,ct);
    internal async Task<Entry> Get(Guid id,string step,CancellationToken ct)=>
        await Entries.SingleOrDefaultAsync(e=>e.Id==id && (e.Step==step || step=="draft" && e.Step=="successor"),ct)??throw Hidden();
    internal Task<Entry?> CurrentCreation(Guid request,CancellationToken ct)=>
        Entries.SingleOrDefaultAsync(e=>e.RequestId==request && e.Kind==Create &&
            (e.Step=="draft" || e.Step=="successor") && !Entries.Any(next=>next.SuccessorOf==e.Id),ct);
    internal async Task<RsvRequest> Request(Guid request,CancellationToken ct)=>(await Get(request,"register",ct)).Value<RsvRequest>();
    internal async Task<RsvEffect?> Latest(Guid request,CancellationToken ct)=>
        (await Entries.Where(e=>e.RequestId==request && e.Step=="commit").OrderByDescending(e=>e.Revision).FirstOrDefaultAsync(ct))?.Value<RsvEffect>();
    internal Task<Entry?> Created(Guid request,CancellationToken ct)=>
        Entries.SingleOrDefaultAsync(e=>e.RequestId==request && e.Step=="commit" && e.Kind==Create,ct);
    internal static string Demand(RsvSource s)=>Hash("RSV-DEMAND-1",s.DemandShare.Identity);
    internal static string Grant(RsvSource s)=>Hash("RSV-GRANT-1",new {s.SourceGrantRef.Owner,s.SourceGrantRef.Id});

    internal async Task<decimal> Budget(RsvRequest r,CancellationToken ct)
    {
        var s=r.Source;
        var demand=Demand(s);
        var grant=Grant(s);
        var left=Qty(s.DemandShare.Range.From);
        var right=Qty(s.DemandShare.Range.To);
        var prior=await db.Database.SqlQuery<Coverage>($"""
            SELECT a.id AS "Id", a.demand AS "Demand",a.grant_id AS "Grant",a.demand_from AS "Left",
              a.demand_to AS "Right", b.demand_to AS "AcceptedTo",a.body AS "Body"
            FROM cp6_reservation_v1.entries a
            LEFT JOIN cp6_reservation_v1.entries b ON b.tenant_id=a.tenant_id AND b.request_id=a.id
              AND b.step='commit' AND b.kind='CREATE_CLAIM'
            WHERE a.tenant_id={Tenant} AND a.step='register' AND a.id<>{r.Id}
              AND (a.demand={demand} OR a.grant_id={grant})
            """).ToArrayAsync(ct);
        decimal used=0;
        var residual=s.ResidualOf;
        var matched=false;
        foreach(var p in prior)
        {
            var original=JsonSerializer.Deserialize<RsvRequest>(p.Body,RmaFormalStoreV1.Json)!;
            if(p.Grant==grant)
            {
                if(p.Demand!=demand || original.Source.Dimensions!=s.Dimensions ||
                    original.Grant.Reference!=r.Grant.Reference || original.Grant.Granted!=r.Grant.Granted)
                    throw Error("SOURCE_ALLOWANCE_MISMATCH",409);
                used+=(p.AcceptedTo??p.Right)-p.Left;
            }
            if(p.Demand!=demand)continue;
            if(original.Grant.Unit!=r.Grant.Unit)throw Error("SOURCE_BINDING_MISMATCH",409);
            if(left<(p.AcceptedTo??p.Right) && p.Left<right)throw Error("DEMAND_SHARE_OVERLAP",409);
            if(p.AcceptedTo is {} end && left<p.Right && end<right)
            {
                if(residual==null || p.Grant!=grant)throw Error("RESIDUAL_SOURCE_REQUIRED",409);
                if(residual.OriginalRequestId!=p.Id)continue;
                var result=(await Created(p.Id,ct))?.Value<RsvEffect>()??throw Error("SOURCE_CURRENT_UNKNOWN",409);
                if(residual.OriginalOutcome!=result.Receipt || residual.Range!=s.DemandShare.Range || left<end || right>p.Right)
                    throw Error("RESIDUAL_SOURCE_REQUIRED",409);
                matched=true;
            }
        }
        if(residual!=null && !matched)throw Error("RESIDUAL_SOURCE_REQUIRED",409);
        if(used+Qty(s.RequestedBaseQuantity)>Qty(r.Grant.Granted))throw Error("GRANT_EXCEEDED",409);
        return used;
    }

    internal async Task Add(RsvRequest request,Guid id,string step,object data,CancellationToken ct,
        RsvAction? action=null,RsvEffect? effect=null,FulfilmentRefV1? identity=null)
    {
        var s=request.Source;
        var registration=step=="register";
        var predecessor=step=="draft"?action?.SuccessorOf:null;
        if(predecessor!=null)step="successor";
        var outcome=effect!=null && action!.Kind==Create;
        decimal? left=registration||outcome?Qty(s.DemandShare.Range.From):null;
        decimal? right=registration?Qty(s.DemandShare.Range.To):outcome?effect!.Map.Max(x=>Qty(x.Demand.To)):null;
        var bytes=Encode(data);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_reservation_v1.entries
             (tenant_id,id,request_id,action_id,environment_id,actor_id,mode,step,kind,producer,source_id,demand,grant_id,
              demand_from,demand_to,reservation_id,claim_id,stock_id,revision,body,successor_of)
            VALUES({Tenant},{id},{request.Id},{action?.Id},{request.Environment},{access.ActorId},{request.Mode},{step},
              {action?.Kind},{(registration?s.Producer:identity?.Owner)},{(registration?s.ReservationRequestId:identity?.Id)},{Demand(s)},{Grant(s)},
              {left},{right},{effect?.ReservationId??action?.ReservationId},{action?.ClaimId},
              {effect?.Stock.Operation},{effect?.Stock.Revision},{bytes},{predecessor})
            """,ct);
        if(effect==null)return;
        for(var i=0;i<effect.Map.Length;i++)
        {
            var m=effect.Map[i];
            decimal? from=m.Span==null?null:Qty(m.Span.From);
            decimal? to=m.Span==null?null:Qty(m.Span.To);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_reservation_v1.demand_map
                  (tenant_id,entry_id,ordinal,demand_from,demand_to,root_id,root_from,root_to,stock_event,binding_id,allocation_id)
                VALUES({Tenant},{id},{i},{Qty(m.Demand.From)},{Qty(m.Demand.To)},{m.Span?.RootId},{from},{to},
                    {m.Event},{m.Binding},{m.Allocation})
                """,ct);
        }
        var eventKind=outcome?"RESERVATION_OUTCOME":action!.Kind==Release?"RELEASE_OUTCOME":"RESERVATION_CHANGED";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_reservation_v1.outbox(tenant_id,entry_id,event_kind,payload)
            VALUES({Tenant},{id},{eventKind},
                {Encode(new {request.Reference,effect.Receipt,effect.Result,request.Environment,request.Mode})})
            """,ct);
    }

    internal async Task Append(RsvRequest r,Guid id,Guid reservation,Guid claim,Guid action,string step,
        long revision,object value,string eventKind,CancellationToken ct,FulfilmentRefV1? identity=null)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_reservation_v1.entries
              (tenant_id,id,request_id,action_id,environment_id,actor_id,mode,step,reservation_id,claim_id,
                producer,source_id,revision,body)
            VALUES({Tenant},{id},{r.Id},{action},{r.Environment},{access.ActorId},{r.Mode},{step},{reservation},{claim},
              {identity?.Owner},{identity?.Id},{revision},{Encode(value)})
            """,ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_reservation_v1.outbox(tenant_id,entry_id,event_kind,payload)
            VALUES({Tenant},{id},{eventKind},{Encode(new {r.Reference,r.Environment,r.Mode,claim,reservation,action,revision,value})})
            """,ct);
    }

    internal async Task<long> NextFence(Guid request,CancellationToken ct)=>
        checked(1+(await Entries.Where(e=>e.RequestId==request &&
            (e.Step=="drain" || e.Step=="expire" || e.Step=="cancel")).MaxAsync(e=>e.Revision,ct)??0));

    internal async Task<RsvUse[]> Uses(Guid request,CancellationToken ct)=>
        (await Entries.Where(e=>e.RequestId==request && e.Step=="use").OrderBy(e=>e.Id).ToArrayAsync(ct))
            .Select(e=>e.Value<RsvUse>()).ToArray();

    internal Task<Entry?> Slot(string producer,string key,CancellationToken ct)=>
        Entries.SingleOrDefaultAsync(e=>e.Step=="useSlot" && e.Producer==producer && e.SourceId==key,ct);

    internal Task<Entry?> Group(string producer,string execution,CancellationToken ct)=>
        Entries.SingleOrDefaultAsync(e=>e.Step=="useGroup" && e.Producer==producer && e.SourceId==execution,ct);

    internal Task<Entry[]> Decisions(string producer,string execution,CancellationToken ct)=>
        Entries.Where(e=>(e.Step=="use" || e.Step=="absent") && e.Producer==producer && e.SourceId==execution)
            .OrderBy(e=>e.ClaimId).ToArrayAsync(ct);

    internal Task<Entry?> Protection(Guid use,CancellationToken ct)=>Action(use,"unknown",ct);

    internal async Task<RsvStop[]> Stops(Guid request,CancellationToken ct)=>
        (await Entries.Where(e=>e.RequestId==request && (e.Step=="expire" || e.Step=="cancel"))
            .OrderBy(e=>e.Revision).ToArrayAsync(ct)).Select(e=>e.Value<RsvStop>()).ToArray();

    internal async Task<RsvFence[]> Fences(Guid request,CancellationToken ct)=>
        (await Entries.Where(e=>e.RequestId==request && e.Step=="drain").OrderBy(e=>e.Revision).ToArrayAsync(ct))
            .Select(e=>e.Value<RsvFence>()).ToArray();

    internal async Task<Command?> Find(Guid key,CancellationToken ct,Guid? client=null,string? step=null)
    {
        var hits=await db.Database.SqlQuery<Command>($"""
            SELECT command_id AS "CommandId",entry_id AS "EntryId",actor_id AS "ActorId",digest AS "Digest",
                target AS "Target",step AS "Step" FROM cp6_reservation_v1.commands
            WHERE tenant_id={Tenant} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND (command_id={key} OR (client_key={client} AND step={step} AND actor_id={access.ActorId}))
            ORDER BY (command_id={key}) DESC LIMIT 1
            """).ToArrayAsync(ct);
        return hits.SingleOrDefault();
    }
    private static byte[] Intent(RsvCommand input)=>Encoding.UTF8.GetBytes(Canon(Element(new {input.Step,input.Target,input.Body})));
    internal async Task<JsonElement> Original(Command saved,RsvCommand? input,CancellationToken ct)
    {
        if(saved.ActorId!=access.ActorId)throw Hidden();
        var row=await new MainOwnerOperationJournalV1(db).ReadCommitted(JournalOwner,saved.CommandId,ct)??throw Hidden();
        if(row.Actor!=access.ActorId || row.State!="COMMITTED" || row.Digest!=saved.Digest ||
            !row.Objects.Contains(saved.EntryId))throw Hidden();
        if(input!=null && !MainOwnerOperationJournalV1.Matches(row,Intent(input)))
            throw Error("SAME_KEY_DIFFERENT_PAYLOAD",409);
        return JsonSerializer.Deserialize<JsonElement>(row.Result);
    }
    internal async Task<JsonElement> Record(RsvCommand cmd,RsvRequest request,Guid entry,Guid? client,
        JsonElement result,CancellationToken ct)
    {
        var input=Intent(cmd);
        var digest=MainOwnerOperationJournalV1.Digest(input);
        var actor=access.ActorId;
        await new MainOwnerOperationJournalV1(db).Store(JournalOwner,"WMS-RSV-1",cmd.Key,actor,input,result,
            new[]{request.Id,entry}.Distinct().ToArray(),new {actor,effectiveActor=actor,cmd.Step,request.Id,entry,
                request.Environment,request.Mode,digest,permission=access.ReadScopeVersion},ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_reservation_v1.commands(tenant_id,command_id,entry_id,actor_id,client_key,step,target,digest)
            VALUES({Tenant},{cmd.Key},{entry},{actor},{client},{cmd.Step},{cmd.Target},{digest})
            """,ct);
        access.AtCommit(async t=>{
            if(!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_reservation_v1.commands c JOIN cp6_reservation_v1.entries e
                ON e.tenant_id=c.tenant_id AND e.id=c.entry_id
                WHERE c.tenant_id={Tenant} AND c.command_id={cmd.Key} AND c.digest={digest} AND e.request_id={request.Id}
                AND c.writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(t))throw Error("SOURCE_MAPPING_INCONSISTENT",409);
        });
        return result;
    }
}
