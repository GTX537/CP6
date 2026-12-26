using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static readonly string[] RosterCodes=["rsv-channel-in","rsv-channel-out","rsv-channel-transfer","rsv-channel-mat","rsv-roster-issue"];
    private static readonly string[] Channels=["IN","MAT","OUT","TRANSFER"];

    private static async Task<Guid> BirthSandbox(Wp1007Fixture f) =>
        await f.H.Db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT (convert_from(p.original_intent,'UTF8')::jsonb->>'sandbox')::uuid AS "Value"
            FROM cp6_stock_posting_v1.root_identities i JOIN cp6_stock_posting_v1.results p
              ON (i.tenant_id,i.terminal_owner,i.terminal_id)=(p.tenant_id,p.owner,p.terminal_id)
            WHERE i.tenant_id={f.H.Tenant} AND i.root_id={f.Spans[0].RootId}
            """).SingleAsync();

    // 隔离专业来源不接触名册、角色、旧入口和使用登记。
    private sealed class RosterSource(ReleaseCase a,MoveCase? move,Guid? sandbox):IReservationProfessionalV1
    {
        internal RsvWriterDirectory Directory=new(sandbox,[]);
        internal bool LoseGrant;
        internal Func<CP6Context,string,Task>? OnRead;
        private RsvEvidence WithScope(RsvEvidence e)=>e with {Directory=Directory,Grant=LoseGrant?null!:e.Grant};
        public async Task<RsvEvidence?> ResolveAsync(CP6Context db,OperationsAccessV1 actor,FulfilmentRefV1 source,
            string operation,FulfilmentRefV1? approval,bool write,CancellationToken ct)
        {
            if(OnRead!=null)await OnRead(db,operation);
            var e=await a.Source.ResolveAsync(db,actor,source,operation,approval,write,ct);
            return e==null?null:WithScope(e);
        }
        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db,OperationsAccessV1 actor,
            StockAvailabilityQuestionV1 question,StockCommittedCutV1 cut,CancellationToken ct)=>
            a.Source.ReadAsync(db,actor,question,cut,ct);
        public async Task<RsvObservation?> ObserveAsync(CP6Context db,OperationsAccessV1 actor,RsvRequest r,
            Guid target,Guid claim,string op,FulfilmentRefV1? decision,RsvUseInput[] uses,bool write,CancellationToken ct)
        {
            var source=move?.Source.For(claim)??a.Source;
            var value=await source.Professional(db,actor,r,target,claim,op,decision,uses,write,ct);
            return value==null?null:value with {Source=WithScope(value.Source),Stage=move?.Source.Stage};
        }
    }

    private sealed record RosterCase(ReleaseCase A,RosterSource Professional)
    {
        internal RsvRosterChange Change(string channel,FulfilmentRefV1? prior=null,bool revoke=false,
            params FulfilmentRefV1[] registrations)=>new(A.Request,channel,prior,revoke,DateTimeOffset.UtcNow.AddDays(1),registrations);
        internal (ReservationRosterV1 Registry,Wp1007Fixture Fixture,ReservationAuthorityV1 Authority) At(CP6Context db)
        {
            var h=A.F.H with {Db=db};
            var owner=FormalRmaAuthority(h);
            var stock=new StockMovementService(db,new WmsSequenceService(db),owner:owner);
            using var services=new ServiceCollection().AddSingleton<IReservationProfessionalV1>(Professional)
                .AddSingleton(db).AddSingleton(owner).AddReservationRosterV1().BuildServiceProvider();
            var f=A.F with {H=h,Owner=ReservationOwnerV1.ForRequest(db,owner,stock,services)};
            return (services.GetRequiredService<ReservationRosterV1>(),f,services.GetRequiredService<ReservationAuthorityV1>());
        }
        internal ReservationRosterV1 Registry=>At(A.F.H.Db).Registry;
        internal ReleaseCase Live=>A with {F=At(A.F.H.Db).Fixture};
        internal async Task<FulfilmentRefV1[]> Register(params string[] channels)
        {
            var originals=new List<FulfilmentRefV1>();
            foreach(var channel in channels.Length==0?Channels:channels)
                originals.Add((await Registry.Write(Guid.NewGuid(),Change(channel))).Reference);
            return originals.ToArray();
        }
        internal RsvRosterChange Issue(FulfilmentRefV1[] refs,FulfilmentRefV1? prior=null)=>Change("ROSTER",prior,false,refs);
        internal async Task<RsvRosterRecord> Sign()=>await Registry.Write(Guid.NewGuid(),Issue(await Register()));
    }
    private static async Task<RosterCase> RosterSetup(ReleaseCase c,MoveCase? move=null)
    {
        foreach(var code in RosterCodes)await EngineeringAction(c.F.H,"wms-stock",code);
        return new(c,new(c,move,await BirthSandbox(c.F)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1062_definitions_only_even_for_admin()
    {
        var name=await server.CreateIsolatedDatabaseAsync();
        await using var h=await SeedForDatabase(name);
        CP6.WebApi.Seed.WmsMenuSeed.EnsureSeeded(h.Db);
        CP6.WebApi.Seed.WmsPermissionSeed.EnsureSeeded(h.Db);
        CP6.WebApi.Seed.WmsPermissionSeed.EnsureSeeded(h.Db);
        CP6.WebApi.Seed.WmsStandardRoleSeed.EnsureSeeded(h.Db);
        Assert.Equal(RosterCodes.Order(),(await h.Db.Sys_MenuActions.Where(x=>x.MenuId==403 && RosterCodes.Contains(x.ActionCode))
            .Select(x=>x.ActionCode).ToArrayAsync()).Order());
        Assert.False(await h.Db.Sys_RoleActions.AnyAsync(x=>RosterCodes.Contains(x.ActionCode)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1062_zero_use_needs_four_current_originals_and_fenced_legacy_writers()
    {
        await using var h=await Seed();
        var c=await RosterSetup(await ReleaseSetup(h));
        var keys=await c.Register("IN","OUT","TRANSFER");
        async Task Reject(FulfilmentRefV1[] refs)=>await RsvError("ROSTER_INCOMPLETE",()=>c.Registry.Write(Guid.NewGuid(),c.Issue(refs)));
        await Reject(keys);
        var mat=(await c.Register("MAT")).Single();
        var all=new[]{keys[0],mat,keys[1],keys[2]};
        await Reject([keys[0],keys[0],keys[1],keys[2]]);
        foreach(var bad in new[]{mat with {Owner="OUT"},mat with {Id=""},mat with {Version=null!},mat with {Digest=new string('0',64)}})
            await Reject([keys[0],bad,keys[1],keys[2]]);
        c.Professional.Directory=c.Professional.Directory with {Extra=[new("OUT-EXTRA","OUT","ship-v2")]};
        await Reject(all);
        c.Professional.Directory=c.Professional.Directory with {Extra=[]};
        var issue=c.Issue(all);
        var id=Guid.NewGuid();
        var signed=await c.Registry.Write(id,issue);
        Assert.Equal(Owner,signed.Reference.Owner);
        Assert.Equal(Channels,signed.Members.Select(x=>x.Channel));
        Assert.Equal(signed.Reference,(await c.Registry.Read(c.A.Request,id)).Reference);
        await RsvError("ROSTER_VERSION_CONFLICT",()=>c.Registry.Write(Guid.NewGuid(),issue));
        var live=c.Live;
        var action=await live.Draft(live.Ten());
        var frozen=await live.Freeze(action,"1");
        var proof=await live.F.Call("proof",id:action);
        Assert.Equal(signed.Reference,proof.GetProperty("participantSetRef").Deserialize<FulfilmentRefV1>(RmaJson));
        c.Professional.LoseGrant=true;
        await RsvError("SOURCE_CURRENT_UNKNOWN",()=>live.F.Commit(action,frozen));
        c.Professional.LoseGrant=false;
        await live.F.Commit(action,frozen);
        await live.F.AssertStock(20);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1062_lost_ack_lookup_replay_read_revocation_and_stale_proof()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var c=await RosterSetup(await ReleaseSetup(h));
        var key=Guid.NewGuid();
        var change=c.Change("MAT");
        fault.Armed=true;
        await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>c.Registry.Write(key,change));
        await using var db=server.Context(new CP6.Core.Services.Common.TenantContext{CurrentTenantId=h.Tenant});
        var fresh=c.At(db).Registry;
        var original=await fresh.Read(c.A.Request,key);
        Assert.Equal(original.Reference,(await fresh.Write(key,change)).Reference);
        await RsvError("ROSTER_CONTENT_CONFLICT",()=>fresh.Write(key,change with {Channel="IN"}));
        var rest=await c.Register("IN","OUT","TRANSFER");
        var sign=c.Issue([rest[0],original.Reference,rest[1],rest[2]]);
        var cmd=Guid.NewGuid();
        fault.Armed=true;
        await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>c.Registry.Write(cmd,sign));
        var signed=await fresh.Read(c.A.Request,cmd);
        Assert.Equal(signed.Reference,(await fresh.Check(cmd,sign)).Original!.Reference);
        var a=await c.Live.Draft(c.Live.Ten());
        await c.Live.Drain(a);
        var revoked=await fresh.Write(Guid.NewGuid(),c.Change("ROSTER",signed.Reference,true));
        Assert.True(revoked.Change.Revoke);
        await RsvError("SOURCE_CURRENT_UNKNOWN",()=>c.Live.F.Call("proof",id:a));
        var next=await fresh.Write(Guid.NewGuid(),sign with {Previous=revoked.Reference});
        Assert.Equal("3",next.Reference.Version);
        await RsvError("USE_FENCE_CHANGED",()=>c.Live.F.Call("proof",id:a));
        await RevokePhysicalGrant(h,"wms-stock","rsv-channel-mat");
        Assert.Equal(original.Reference,(await fresh.Write(key,change)).Reference);
        await RsvError("SOURCE_CURRENT_UNKNOWN",()=>c.Live.F.Call("proof",id:a));
        static async Task<byte[]> HiddenBytes(Func<Task> request)
        {
            var ex=await Assert.ThrowsAsync<OrderPriceCorrectionException>(request);
            Assert.Equal(404,ex.Status);
            return JsonSerializer.SerializeToUtf8Bytes(new {ex.Status,ex.Message});
        }
        var missing=await HiddenBytes(()=>fresh.Read(c.A.Request,Guid.NewGuid()));
        Assert.Equal(missing,await HiddenBytes(()=>fresh.Read(Guid.NewGuid(),cmd)));
        await RevokePhysicalGrant(h,"wms-stock","rsv-operation-read");
        Assert.Equal(missing,await HiddenBytes(()=>fresh.Read(c.A.Request,cmd)));
        Assert.Equal(missing,await HiddenBytes(()=>fresh.Check(cmd,sign)));
        Assert.Equal(missing,await HiddenBytes(()=>fresh.Read(c.A.Request,Guid.NewGuid())));
    }

    private sealed class RosterPosting(MoveCase c,ReservationAuthorityV1 authority):IStockQuantitySourceV1,IReservationUseParticipantV1
    {
        public string Producer=>"TRANSFER";
        public IReservationDispositionAuthorityV1 ReservationAuthority=>authority;
        public Task<StockPostingAuthorityV1?> ReadPlanAsync(CP6Context db,OperationsAccessV1 a,ReturnStockPlanRefV1 intent,CancellationToken ct)=>
            c.Quantity.ReadPlanAsync(db,a,intent,ct);
        public Task<StockPostingAuthorityV1?> HoldCurrentAsync(CP6Context db,OperationsAccessV1 a,ReturnStockPlanRefV1 intent,CancellationToken ct)=>
            c.Quantity.HoldCurrentAsync(db,a,intent,ct);
        public Task<bool> CanReadOriginalAsync(CP6Context db,OperationsAccessV1 a,StockPostingOriginalV1 original,CancellationToken ct)=>
            c.Quantity.CanReadOriginalAsync(db,a,original,ct);
        public Task<StockSourceClosureV1?> HoldClosureAsync(CP6Context db,OperationsAccessV1 a,ReturnStockPlanRefV1 intent,
            FulfilmentRefV1 closure,CancellationToken ct)=>c.Quantity.HoldClosureAsync(db,a,intent,closure,ct);
        public Task RequireFinalAsync(CP6Context db,OperationsAccessV1 a,StockPostingAuthorityV1 plan,ReturnStockResponseV1 result,CancellationToken ct)=>
            c.Quantity.RequireFinalAsync(db,a,plan,result,ct);
    }
    private static Task<ReturnStockResponseV1> PostRosterMove(RosterCase c,MoveCase move)
    {
        var h=c.A.F.H;
        var auth=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:auth);
        var source=new RosterPosting(move,c.At(h.Db).Authority);
        return auth.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,(a,t)=>
            stock.PostSourceWithinOwnerAsync(a,source,move.Plan,move.Plan.Id,t));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1062_transfer_two_claims_actual_gate_protection_posting_and_disposition()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var m=await GroupSetup(h,registeredTransfer:true);
        var c=await RosterSetup(m.A,m);
        var f=c.Live.F;
        await RsvError("SOURCE_CURRENT_UNKNOWN",()=>f.Call("use",m.Inputs[0]));
        await c.Sign();
        await f.AssertStock(15);
        var first=await f.Call("use",m.Inputs[0]);
        var second=await f.Call("use",m.Inputs[1]);
        Assert.Equal(2,first.GetProperty("legs").GetArrayLength());
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant} AND step='use'
            """).SingleAsync());
        await f.AssertStock(15);
        var body=m.Batch(second,first);
        var ready=await f.Call("usePrepare",body);
        var input=m.Inputs[1];
        var fact=m.B.Source.Facts[input.UseRequestKey];
        m.B.Source.Facts[input.UseRequestKey]=fact with {ServiceAuthorized=false};
        await RsvError("USE_ADMISSION_UNKNOWN",()=>f.Call("useProtect",body));
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant} AND step='unknown') AS "Value"
            """).SingleAsync());
        m.B.Source.Facts[input.UseRequestKey]=fact;
        var cmd=Guid.NewGuid();
        fault.Armed=true;
        await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>f.Call("useProtect",body,command:cmd));
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext{CurrentTenantId=h.Tenant});
        var recovered=await c.At(peer).Fixture.Call("restore",new {commandKey=cmd});
        Assert.Equal(ready.GetProperty("groupDigest").GetString(),recovered.GetProperty("groupDigest").GetString());
        SourceUnknown(m);
        var plan=m.Quantity.Plans[m.Plan.Id];
        m.Quantity.Plans[m.Plan.Id]=plan with {Scope=plan.Scope with {Sandbox=Guid.NewGuid()}};
        await RsvError("USE_FENCE_CHANGED",()=>PostRosterMove(c,m));
        m.Quantity.Plans[m.Plan.Id]=plan;
        await f.AssertStock(15);
        var result=await PostRosterMove(c,m);
        Assert.Equal("SUCCEEDED",result.Status);
        await f.AssertStock(15);
        await ReportMove(f,first,m.A.Source.Close(m.Inputs[0],result.OperationId));
        var selected=new RsvSelection("BACKED",Text(4),m.Inputs[0].Legs.Single(x=>Qty(x.Quantity)==4).Spans,null);
        var action=await c.Live.Draft(selected);
        await c.Live.Drain(action);
        async Task<bool> CompleteProof()=>(await f.Call("proof",id:action)).GetProperty("complete").GetBoolean();
        Assert.False(await CompleteProof());
        await ReportMove(f,second,m.B.Source.Close(input,result.OperationId,false));
        Assert.False(await CompleteProof());
        m.B.Source.Close(input,result.OperationId);
        Assert.True(await CompleteProof());
    }
}
