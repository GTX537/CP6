using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class RosterPause
    {
        private readonly TaskCompletionSource held=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Pause()=>held.TrySetResult()?release.Task.WaitAsync(TimeSpan.FromSeconds(35)):Task.CompletedTask;
        internal async Task Reached(Task holder)
        {
            await Task.WhenAny(holder,held.Task).WaitAsync(TimeSpan.FromSeconds(35));
            if(holder.IsCompleted)await holder;
            Assert.True(held.Task.IsCompleted);
        }
        internal void Resume()=>release.TrySetResult();
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)] [InlineData(false)]
    public async Task WP1062_mat_only_revocation_serializes_zero_use_registration(bool revokeFirst)
    {
        await using var h=await Seed();
        var c=await RosterSetup(await ReleaseSetup(h));
        var rest=await c.Register("IN","OUT","TRANSFER");
        var cmd=Guid.NewGuid();
        var change=c.Change("MAT");
        await using var peer=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
        var other=h with {Db=peer};
        FulfilmentRefV1? mat=null;
        if(revokeFirst)
        {
            await using var tx=await peer.Database.BeginTransactionAsync();
            await RevokePhysicalGrant(other,"wms-stock","rsv-channel-mat");
            var pending=c.Registry.Write(cmd,change);
            try {await WaitForUseBlock(peer,h.Tenant,pending);}
            finally {await tx.CommitAsync();}
            await RsvError("RESERVATION_NOT_FOUND",()=>pending);
            await RsvError("RESERVATION_NOT_FOUND",()=>c.Registry.Read(c.A.Request,cmd));
        }
        else
        {
            var pause=new RosterPause();
            c.Professional.OnRead=(db,op)=>db==h.Db && op=="roster"?pause.Pause():Task.CompletedTask;
            var first=c.Registry.Write(cmd,change);
            await pause.Reached(first);
            var second=RevokePhysicalGrant(other,"wms-stock","rsv-channel-mat");
            try {await WaitForUseBlock(h.Db,h.Tenant,second);}
            finally {pause.Resume();}
            mat=(await first).Reference;
            await second;
            Assert.Equal(mat,(await c.Registry.Read(c.A.Request,cmd)).Reference);
        }
        var updated=change with {Previous=mat};
        await RsvError("RESERVATION_NOT_FOUND",()=>c.Registry.Write(Guid.NewGuid(),updated));
        var refs=mat==null?rest:[rest[0],mat,rest[1],rest[2]];
        await RsvError("ROSTER_INCOMPLETE",()=>c.Registry.Write(Guid.NewGuid(),c.Issue(refs)));
        Assert.Equal(4,await h.Db.Sys_RoleActions.CountAsync(x=>x.RoleId==72 && RosterCodes.Contains(x.ActionCode)));
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)] [InlineData(false)]
    public async Task WP1062_use_and_withdrawal_preserve_first_committed_result(bool withdrawFirst)
    {
        await using var h=await Seed();
        var c=await RosterSetup(await ReleaseSetup(h,allocate:true));
        var signed=await c.Sign();
        var use=await c.A.Intent();
        var revoke=c.Change("MAT",signed.Members.Single(m=>m.Channel=="MAT").Registration,true);
        var pause=new RosterPause();
        c.Professional.OnRead=(db,_)=>db==h.Db?pause.Pause():Task.CompletedTask;
        await using var peer=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
        var next=c.At(peer);
        var command=Guid.NewGuid();
        Task first=withdrawFirst?c.Registry.Write(Guid.NewGuid(),revoke):c.Live.F.Call("use",use,command:command);
        await pause.Reached(first);
        Task second=withdrawFirst?next.Fixture.Call("use",use,command:command):next.Registry.Write(Guid.NewGuid(),revoke);
        try {await WaitForUseBlock(h.Db,h.Tenant,second);}
        finally {pause.Resume();}
        await first;
        if(withdrawFirst)await RsvError("SOURCE_CURRENT_UNKNOWN",()=>second);
        else await second;
        var found=await next.Fixture.Call("useLookup",UseLookup(use));
        Assert.Equal(withdrawFirst?"UNKNOWN":"FOUND",found.GetProperty("state").GetString());
        if(!withdrawFirst)
        {
            Assert.Equal(found.GetProperty("use").GetRawText(),
                (await next.Fixture.Call("restore",new {commandKey=command})).GetRawText());
            var read=await next.Fixture.Call("useRead",id:found.GetProperty("use").GetProperty("useId").GetGuid());
            Assert.Equal("EXECUTION_UNKNOWN",read.GetProperty("state").GetString());
        }
        var another=c.A.Source.Sign(use with {UseRequestKey=Guid.NewGuid().ToString("D"),
            ExecutionIdentity=SimulatedDisposition.Reference("OUT",Guid.NewGuid().ToString("D"))});
        await RsvError("SOURCE_CURRENT_UNKNOWN",()=>next.Fixture.Call("use",another));
        await c.Live.F.AssertStock(30);
    }

    private static OutboundService RosterOutbound(Harness h)
    {
        var catalog=new AuthorizationCatalogStoreV1();
        foreach(var key in new[]{"wms-outbound-order","wms-stock"})
        {
            catalog.RegisterFields(key,[new("UnitPrice","单价")]);
            catalog.RegisterScope(key,key,[1,2,3,4,5],1);
        }
        catalog.Seal();
        return OperationsWms(h,new(h.Db,new OperationsHttp{HttpContext=h.Http},_=>Task.FromResult(h.User),catalog.Capture));
    }
    private static async Task InsertPick(CP6Context db,Guid row,string number)
    {
        var s=await db.Stocks.AsNoTracking().SingleAsync(x=>x.Id==row);
        db.OutboundOrders.Add(new(){OutboundNo=number,WarehouseCd=s.WarehouseCd,Status=OutboundOrderStatus.Allocated,
            Creator="price-owner"});
        db.OutboundOrderDetails.Add(new(){OutboundNo=number,LineNo=1,ProductCd=s.ProductCd,LotNo=s.LotNo,
            RequiredQty=1,AllocatedQty=1,LocationCd=s.LocationCd,Creator="price-owner"});
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal(1m,await db.OutboundOrderDetails.AsNoTracking().Where(x=>x.OutboundNo==number)
            .Select(x=>x.AllocatedQty).SingleAsync());
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)] [InlineData(false)]
    public async Task WP1062_legacy_picking_and_issue_cannot_both_commit(bool issueFirst)
    {
        var hook=new CommandHook();
        await using var h=await Seed(hook);
        var c=await RosterSetup(await ReleaseSetup(h,allocate:true));
        var refs=await c.Register();
        var issue=c.Issue(refs);
        var number="P62"+Guid.NewGuid().ToString("N")[..12];
        var row=c.A.F.Rows[0];
        await using var peer=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
        var other=h with {Db=peer};
        var pause=new RosterPause();
        if(!issueFirst)
        {
            await InsertPick(h.Db,row,number);
            await RsvError("ROSTER_LEGACY_PICKING_OPEN",()=>c.Registry.Write(Guid.NewGuid(),issue));
            hook.Before=command=>command.CommandText.Contains("cp6_main_owner_v1.operations")?pause.Pause():Task.CompletedTask;
        }
        else c.Professional.OnRead=(db,op)=>db==h.Db && op=="roster"?pause.Pause():Task.CompletedTask;
        async Task NewPick()
        {
            await InsertPick(peer,row,number);
            await RosterOutbound(other).StartPickingAsync(number,null);
        }
        Task first=issueFirst?c.Registry.Write(Guid.NewGuid(),issue):RosterOutbound(h).StartPickingAsync(number,null);
        await pause.Reached(first);
        Task second=issueFirst?NewPick():c.At(peer).Registry.Write(Guid.NewGuid(),issue);
        try {await WaitForUseBlock(h.Db,h.Tenant,second);}
        finally {pause.Resume();}
        await first;
        await RsvError(issueFirst?"该库存已由预留名册接管，请从新流程开始拣货。":"ROSTER_LEGACY_PICKING_OPEN",()=>second);
        Assert.Equal(issueFirst?OutboundOrderStatus.Allocated:OutboundOrderStatus.Picking,
            (await h.Db.OutboundOrders.AsNoTracking().SingleAsync(x=>x.OutboundNo==number)).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1062_slot_and_operation_exclude_uncommitted_savepoints_and_retry_whole_command()
    {
        await using var h=await Seed();
        var c=await RosterSetup(await ReleaseSetup(h));
        var retried=false;
        c.Professional.OnRead=async (db,op)=>{
            if(op!="roster" || retried)return;
            retried=true;
            await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE serialization_failure; END $$");
        };
        var signed=await c.Sign();
        Assert.True(retried);
        var scope=signed.Proof.ScopeId;
        var journal=new ReservationRosterStoreV1(h.Db);
        var cmd=Guid.NewGuid();
        await using(var tx=await h.Db.Database.BeginTransactionAsync())
        {
            var next=signed with {Command=cmd,WriterXid=await journal.Xid(default),Revision=2,
                Change=c.Change("ROSTER",signed.Reference,true),Members=[]};
            await tx.CreateSavepointAsync("outer_slot");
            await tx.CreateSavepointAsync("stage_slot");
            await journal.Append(next,default);
            async Task Pending()
            {
                await RsvError("RESERVATION_NOT_FOUND",()=>journal.Original(scope,cmd,h.User,default));
                await RsvError("ROSTER_PENDING",()=>journal.Heads(scope,default));
            }
            await Pending();
            await tx.ReleaseSavepointAsync("stage_slot");
            await Pending();
            await using var peer=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
            await using var other=await peer.Database.BeginTransactionAsync();
            Assert.Equal(signed.Reference,(await new ReservationRosterStoreV1(peer).Heads(scope,default))["ROSTER"].Reference);
            await other.RollbackAsync();
            await tx.RollbackToSavepointAsync("outer_slot");
            Assert.Equal(signed.Reference,(await journal.Heads(scope,default))["ROSTER"].Reference);
            await RsvError("ROSTER_HISTORY_INVALID",()=>journal.Heads(scope,default,next));
            await journal.Append(next,default);
            await tx.RollbackAsync();
        }
        await RsvError("RESERVATION_NOT_FOUND",()=>c.Registry.Read(c.A.Request,cmd));
        Assert.Equal("NOT_REGISTERED",(await c.Registry.Check(cmd,c.Change("ROSTER",signed.Reference,true))).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1062_preflight_rejects_wrong_scope_expiry_role_and_reopened_writer()
    {
        var database=await server.CreateIsolatedDatabaseAsync();
        await using var h=await SeedForDatabase(database);
        var c=await RosterSetup(await ReleaseSetup(h,allocate:true));
        var key=Guid.NewGuid();
        var change=c.Change("IN");
        Assert.Equal("ROSTER_EXPIRED",(await c.Registry.Check(key,change with {Until=DateTimeOffset.UnixEpoch})).Reason);
        var directory=c.Professional.Directory;
        c.Professional.Directory=directory with {Sandbox=Guid.NewGuid()};
        await RsvError("ROSTER_WRITERS_UNPROVEN",()=>c.Registry.Write(key,change));
        c.Professional.Directory=directory with {Extra=[new("MATERIAL-SECOND","MAT","CONSUME")]};
        var refs=await c.Register();
        var qty=await c.A.Intent();
        await RsvError("ROSTER_INCOMPLETE",()=>c.Registry.Write(key,c.Issue(refs)));
        var extra=Assert.Single(await c.Register("MATERIAL-SECOND"));
        var issue=c.Issue([refs[0],refs[1],extra,refs[2],refs[3]]);
        var signed=await c.Registry.Write(key,issue);
        Assert.Equal(5,signed.Members.Length);
        c.Professional.Directory=directory;
        await RsvError("SOURCE_CURRENT_UNKNOWN",()=>c.Live.F.Call("use",qty));
        c.Professional.Directory=directory with {Extra=[new("MATERIAL-SECOND","MAT","CONSUME")]};
        await h.Db.Database.ExecuteSqlRawAsync("""ALTER TABLE public."T_Stock" DISABLE TRIGGER stock_posting_quantity""");
        try
        {
            await RsvError("ROSTER_WRITERS_UNPROVEN",()=>c.Live.F.Call("use",qty));
            Assert.Equal("ROSTER_WRITERS_UNPROVEN",(await c.Registry.Check(Guid.NewGuid(),issue with {Previous=signed.Reference})).Reason);
        }
        finally {await h.Db.Database.ExecuteSqlRawAsync("""ALTER TABLE public."T_Stock" ENABLE TRIGGER stock_posting_quantity""");}
        await c.Live.F.AssertStock(30);
        await RevokePhysicalGrant(h,"wms-stock","rsv-use-register");
        await RsvError("RESERVATION_NOT_FOUND",()=>c.Live.F.Call("use",qty));
        Assert.Equal(signed.Reference,(await c.Registry.Read(c.A.Request,key)).Reference);
        c.A.F.Authority.Readable=false;
        await RsvError("RESERVATION_NOT_FOUND",()=>c.Registry.Read(c.A.Request,key));
        await RsvError("RESERVATION_NOT_FOUND",()=>c.Registry.Read(c.A.Request,Guid.NewGuid()));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1062_duplicate_command_and_late_predecessor_cannot_fork()
    {
        await using var h=await Seed();
        var c=await RosterSetup(await ReleaseSetup(h));
        var pause=new RosterPause();
        c.Professional.OnRead=(db,op)=>db==h.Db && op=="roster"?pause.Pause():Task.CompletedTask;
        var cmd=Guid.NewGuid();
        var change=c.Change("OUT");
        var first=c.Registry.Write(cmd,change);
        await pause.Reached(first);
        await using var peer=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
        var other=c.At(peer).Registry;
        var replay=other.Write(cmd,change);
        try {await WaitForUseBlock(h.Db,h.Tenant,replay);}
        finally {pause.Resume();}
        var registered=await first;
        Assert.Equal(registered.Reference,(await replay).Reference);
        var next=await other.Write(Guid.NewGuid(),change with {Previous=registered.Reference});
        Assert.Equal("2",next.Reference.Version);
        Assert.Equal("ROSTER_VERSION_CONFLICT",(await c.Registry.Check(Guid.NewGuid(),change)).Reason);
        await RsvError("ROSTER_VERSION_CONFLICT",()=>c.Registry.Write(Guid.NewGuid(),change with {Previous=registered.Reference}));
        Assert.Equal(registered.Reference,(await c.Registry.Read(c.A.Request,cmd)).Reference);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1062_writer_locks_reused_both_orders_and_reacquired_after_savepoint_rollback()
    {
        var counter=new RosterLockCount();
        await using var h=await Seed(counter);
        var c=await RosterSetup(await ReleaseSetup(h));
        await c.Sign();
        var db=h.Db;
        foreach(var reverse in new[]{false,true})
        {
            counter.Count=0;
            await FormalRmaAuthority(h).ExecuteAsync(OperationsOwnerV1.Stock,"query",true,async (actor,t)=>{
                var r=await new ReservationStoreV1(db,actor).Request(c.A.Request,t);
                var e=await c.Professional.ResolveAsync(db,actor,r.Reference,"read",null,false,t);
                var tx=db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("before_coverage",t);
                async Task Visit(bool inspect)
                {
                    if(inspect)await ReservationRosterV1.Current(db,actor,r,e!,t);
                    else await ReservationWriterCoverageV1.Capture(db,actor,r,e!,false,t);
                }
                await Visit(reverse);
                await Visit(!reverse);
                Assert.Equal(1,counter.Count);
                await tx.RollbackToSavepointAsync("before_coverage",t);
                await Visit(reverse);
                Assert.Equal(2,counter.Count);
                return true;
            });
        }
    }
    private sealed class RosterLockCount:DbCommandInterceptor
    {
        internal int Count;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData,InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            if(command.CommandText.Contains("LOCK TABLE cp6_stock_move_v1.writer_bindings",StringComparison.Ordinal))Count++;
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1062_changed_roster_cannot_authorize_partially_registered_move()
    {
        await using var h=await Seed();
        var move=await GroupSetup(h,registeredTransfer:true);
        var c=await RosterSetup(move.A,move);
        var signed=await c.Sign();
        var f=c.Live.F;
        var first=await f.Call("use",move.Inputs[0]);
        var replacement=await c.Registry.Write(Guid.NewGuid(),c.Issue(signed.Change.Registrations,signed.Reference));
        Assert.NotEqual(signed.Reference,replacement.Reference);
        await RsvError("USE_FENCE_CHANGED",()=>f.Call("use",move.Inputs[1]));
        Assert.Equal(first.GetRawText(),(await f.Call("use",move.Inputs[0])).GetRawText());
        Assert.Equal("UNKNOWN",(await f.Call("useLookup",UseLookup(move.Inputs[1]))).GetProperty("state").GetString());
        await f.AssertStock(15);
    }
}
