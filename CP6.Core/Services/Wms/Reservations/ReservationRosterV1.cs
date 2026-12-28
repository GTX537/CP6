using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

// 只有内部服务能选择渠道。主体来自原会话，Producer、动作、控制与成员均从原件和固定映射取得。
internal sealed class ReservationRosterV1(CP6Context db,OperationsOwnerV1 owner,ReservationAuthorityV1 authority)
{
    private readonly ReservationRosterStoreV1 store=new(db);
    private static OrderPriceCorrectionException Unknown()=>Error("SOURCE_CURRENT_UNKNOWN",409);
    private static OrderPriceCorrectionException Incomplete()=>Error("ROSTER_INCOMPLETE",409);

    internal async Task<RsvRosterRecord> Write(Guid command,RsvRosterChange change,CancellationToken ct=default)=>
        (await Run(command,change.RequestId,OperationsOwnerV1.Freeze(change),true,ct)).Original!;
    internal async Task<RsvRosterRecord> Read(Guid request,Guid command,CancellationToken ct=default)=>
        (await Run(command,request,null,false,ct)).Original!;
    internal Task<RsvRosterCheck> Check(Guid command,RsvRosterChange change,CancellationToken ct=default)=>
        Run(command,change.RequestId,OperationsOwnerV1.Freeze(change),false,ct);

    private async Task<RsvRosterCheck> Run(Guid command,Guid request,RsvRosterChange? change,bool write,CancellationToken ct)
    {
        if(!owner.Owns(db) || db.CurrentTenantId==Guid.Empty)throw Hidden();
        if(command==Guid.Empty || request==Guid.Empty)throw Invalid();
        try
        {
            return await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",write,async (actor,t)=>{
                if(write)
                {
                    StockProfileExecutorV1.TrackReservation(db);
                    await db.Database.ExecuteSqlRawAsync("""
                        LOCK TABLE cp6_reservation_v1.entries,cp6_reservation_v1.commands,
                            cp6_reservation_v1.demand_map,cp6_reservation_v1.outbox IN SHARE ROW EXCLUSIVE MODE
                        """,t);
                }
                await actor.ActionAsync(OperationsOwnerV1.Stock,"rsv-read",t);
                await actor.ActionAsync(OperationsOwnerV1.Stock,"rsv-operation-read",t);
                var r=await new ReservationStoreV1(db,actor).Request(request,t);
                async Task<Guid> Disclose(CancellationToken token)
                {
                    var e=await authority.ResolveAsync(db,actor,r.Reference,"read",null,false,token);
                    ReservationAuthorityV1.RequireIdentity(db,actor,r,e);
                    var pool=await StockReservationPoolV1.Capture(db,actor,r.Source.Dimensions,token);
                    if(e!.Directory==null || pool.Members.Length==0 || !await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment
                            WHERE singleton AND environment_id={r.Environment}) AS "Value"
                        """).SingleAsync(token))throw Hidden();
                    return ReservationRosterStoreV1.ScopeId(db.CurrentTenantId,r,e.Directory.Sandbox);
                }
                var scope=await Disclose(t);
                actor.AtCommit(async token=>{if(await Disclose(token)!=scope)throw Hidden();});
                var existing=await store.Original(scope,command,actor.ActorId,t);
                if(existing!=null)
                {
                    if(existing.Change.RequestId!=request || !await actor.CoversRosterRows(existing.Proof.Rows,t))throw Hidden();
                    if(change!=null && Digest(existing.Change)!=Digest(change))throw Error("ROSTER_CONTENT_CONFLICT",409);
                    return new RsvRosterCheck("REGISTERED",existing,null);
                }
                if(change==null)throw Hidden();
                try
                {
                    var candidate=await Prepare(actor,r,scope,command,change,null,t);
                    if(!write)return new RsvRosterCheck("NOT_REGISTERED",null,null);
                    await store.Append(candidate,t);
                    actor.AtCommit(async token=>{
                        var final=await Prepare(actor,r,scope,command,change,candidate,token);
                        if(final.Reference!=candidate.Reference)throw Error("USE_FENCE_CHANGED",409);
                    });
                    return new RsvRosterCheck("REGISTERED",candidate,null);
                }
                catch(OrderPriceCorrectionException e) when(!write && e.Status is 400 or 409 or 422)
                {return new RsvRosterCheck("REJECTED_BEFORE_REGISTRATION",null,e.Message);}
            },ct);
        }
        catch(OrderPriceCorrectionException ex) when(ex.Status is 403 or 404){throw Hidden();}
    }

    private async Task<RsvRosterRecord> Prepare(OperationsAccessV1 actor,RsvRequest r,Guid scope,Guid command,
        RsvRosterChange change,RsvRosterRecord? pending,CancellationToken ct)
    {
        if(!Named(change.Channel,64) || change.Registrations==null || change.Until.Offset!=TimeSpan.Zero ||
            change.Previous!=null && !Ref(change.Previous))throw Invalid();
        var issue=change.Channel=="ROSTER";
        if(issue || change.Channel is "IN" or "OUT" or "TRANSFER" or "MAT")
            await actor.ActionAsync(OperationsOwnerV1.Stock,ReservationWriterCoverageV1.Action(issue?Owner:change.Channel),ct);
        var heads=await store.Heads(scope,ct,pending);
        var previous=heads.GetValueOrDefault(change.Channel);
        if(previous?.Reference!=change.Previous || change.Revoke && (previous==null || previous.Change.Revoke))
            throw Error("ROSTER_VERSION_CONFLICT",409);
        if((!issue || change.Revoke) && change.Registrations.Length!=0)throw Invalid();
        RsvWriterProof proof;
        string producer;
        if(change.Revoke)
        {
            // 失证和到期不应阻止主动撤回。原范围、当前登记权和读权仍须齐全。
            proof=previous!.Proof;
            producer=previous.Producer;
        }
        else
        {
            var source=await authority.ResolveAsync(db,actor,r.Reference,"roster",null,true,ct);
            ReservationAuthorityV1.RequireIdentity(db,actor,r,source);
            if(source!.Grant==null || source.Grant!=r.Grant)throw Unknown();
            RequireSource(source,await store.Now(ct));
            proof=await ReservationWriterCoverageV1.Capture(db,actor,r,source,issue,ct);
            producer=issue?Owner:proof.Writers.FirstOrDefault(x=>x.Channel==change.Channel)?.Producer??throw Incomplete();
        }
        if(proof.ScopeId!=scope)throw Hidden();
        var action=ReservationWriterCoverageV1.Action(producer);
        var signer=await actor.ActionAsync(OperationsOwnerV1.Stock,action,ct);
        if(!await signer.CoversRosterRows(proof.Rows,ct))throw Hidden();
        var now=await store.Now(ct);
        if(!change.Revoke && change.Until<=now)throw Error("ROSTER_EXPIRED",409);
        RsvParticipant[] members=[];
        if(issue && !change.Revoke)
        {
            members=await Members(actor,heads,proof,now,ct)??throw Incomplete();
            if(!members.Select(x=>x.Registration).SequenceEqual(change.Registrations))throw Incomplete();
        }
        return new(command,change,producer,checked((previous?.Revision??0)+1),signer.RosterStamp(action),proof,members,
            await store.Xid(ct));
    }

    private static async Task<RsvParticipant[]?> Members(OperationsAccessV1 actor,
        Dictionary<string,RsvRosterRecord> heads,RsvWriterProof proof,DateTimeOffset now,CancellationToken ct)
    {
        var writers=proof.Writers.DistinctBy(x=>x.Channel).ToArray();
        if(heads.Values.Any(x=>!x.Change.Revoke && x.Change.Channel!="ROSTER" &&
            !writers.Any(w=>w.Channel==x.Change.Channel)))return null;
        var members=new List<RsvParticipant>();
        foreach(var writer in writers)
        {
            if(!heads.TryGetValue(writer.Channel,out var record) || record.Change.Revoke || record.Change.Until<=now ||
                record.Producer!=writer.Producer || Digest(record.Proof)!=Digest(proof) ||
                !await actor.RosterCurrent(record,ct))return null;
            members.Add(new(writer.Channel,writer.Producer,record.Reference,true));
        }
        return members.ToArray();
    }

    internal static async Task<bool> Active(OperationsAccessV1 actor,Dictionary<string,RsvRosterRecord> heads,
        RsvRosterRecord signed,DateTimeOffset now,CancellationToken ct)
    {
        if(signed.Producer!=Owner || signed.Change.Channel!="ROSTER" || signed.Change.Revoke || signed.Change.Until<=now ||
            !await actor.RosterCurrent(signed,ct))return false;
        var members=await Members(actor,heads,signed.Proof,now,ct);
        return members!=null && Digest(members)==Digest(signed.Members) &&
            members.Select(x=>x.Registration).SequenceEqual(signed.Change.Registrations) &&
            ReservationUseGateV1.Complete(new(signed.Reference,members,true,true));
    }

    internal static async Task<RsvParticipants> Current(CP6Context db,OperationsAccessV1 actor,RsvRequest r,
        RsvEvidence source,CancellationToken ct,StockCommittedCutV1? committed=null)
    {
        var journal=new ReservationRosterStoreV1(db);
        var heads=await journal.Heads(ReservationRosterStoreV1.ScopeId(db.CurrentTenantId,r,source.Directory?.Sandbox),ct);
        if(!heads.TryGetValue("ROSTER",out var signed) || signed.Change.Revoke || source.Grant==null ||
            source.Grant!=r.Grant || !source.Complete || !source.KernelExclusive || source.Directory==null ||
            !Ref(source.Current) || !Ref(source.WriterFence))throw Unknown();
        if(committed!=null)
        {
            var writers=heads.Values.Select(x=>x.WriterXid).Distinct().ToArray();
            if(!await db.Database.SqlQuery<bool>($"""
                SELECT NOT EXISTS(SELECT FROM unnest({writers}) x
                    WHERE NOT pg_visible_in_snapshot(x::xid8,{committed.For(db)}::pg_snapshot)
                    OR x::xid8=pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(ct))throw Unknown();
        }
        var proof=await ReservationWriterCoverageV1.Capture(db,actor,r,source,true,ct,committed);
        if(Digest(proof)!=Digest(signed.Proof) ||
            !await Active(actor,heads,signed,committed?.ObservedAt ?? await journal.Now(ct),ct))throw Unknown();
        return new(signed.Reference,signed.Members,true,true);
    }
}
