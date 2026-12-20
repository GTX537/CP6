using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.WebApi.Controllers.Wms;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1007_read_gate_http_body_cross_tenant_hidden_scope_and_missing_children()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var id=(await f.Register()).GetProperty("requestId").GetGuid();
        var a=await f.Draft(id);
        var plan=await f.Plan(a);
        var auth=FormalRmaAuthority(h);
        await using var services=new ServiceCollection().AddSingleton(h.Db).AddSingleton(auth)
            .AddSingleton(new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:auth))
            .AddSingleton<IReservationAuthorityV1>(f.Authority).BuildServiceProvider();
        var controller=new OutboundRoutingController(new OutboundRoutingService(h.Db))
            { ControllerContext=new(){HttpContext=new DefaultHttpContext { RequestServices=services }} };
        static async Task<byte[]> Bytes(Task<IActionResult> read)
        {
            var result=Assert.IsType<NotFoundObjectResult>(await read);
            Assert.Equal(404,result.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(result.Value);
        }
        var missing=await Bytes(controller.ReadRequest(Guid.NewGuid(),default));
        Assert.Equal(missing,await Bytes(controller.ReadAction(Guid.NewGuid(),default)));
        Assert.Equal(missing,await Bytes(controller.ReadPlan(Guid.NewGuid(),default)));
        f.Authority.Readable=false;
        Assert.Equal(missing,await Bytes(controller.ReadRequest(id,default)));
        Assert.Equal(missing,await Bytes(controller.ReadAction(a,default)));
        Assert.Equal(missing,await Bytes(controller.ReadPlan(plan.GetProperty("planRef").GetProperty("id").GetGuid(),default)));
        await using var other=await Seed();
        foreach(var action in new[]{"query","rsv-read","rsv-register"})await EngineeringAction(other,"wms-stock",action);
        var peer=FormalRmaAuthority(other);
        var cross=f with {H=other,Owner=new(other.Db,peer,
            new StockMovementService(other.Db,new WmsSequenceService(other.Db),owner:peer),f.Authority)};
        f.Authority.Readable=true;
        await RsvError("RESERVATION_NOT_FOUND",()=>cross.Call("request",id:id));
        await RsvError("RESERVATION_NOT_FOUND",()=>cross.Register());
        await f.AssertStock(0);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_staged_original_never_recovers_across_savepoint_release_or_rollback()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var auth=FormalRmaAuthority(h);
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        await using var observer=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        foreach(var rollback in new[]{false,true})
        {
            var key=Guid.NewGuid();
            Task<bool> Exists()=>observer.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_reservation_v1.commands WHERE tenant_id={h.Tenant} AND command_id={key}) AS "Value"
                """).SingleAsync();
            async Task Attempt()=>await auth.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,async (access,t)=>{
                var store=new ReservationStoreV1(h.Db,access);
                var row=await store.Request(request,t);
                var tx=h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("pending",t);
                var body=RsvRules.Element(new {request});
                await store.Record(new(key,"register",Guid.Empty,body),row,row.Id,null,body,t);
                Assert.Null(await store.Find(key,t));
                Assert.False(await Exists());
                if(rollback)await tx.RollbackToSavepointAsync("pending",t);
                else await tx.ReleaseSavepointAsync("pending",t);
                Assert.Null(await store.Find(key,t));
                Assert.False(await Exists());
                if(!rollback)throw new OrderPriceCorrectionException("EXTERNAL_ROLLBACK",409);
                return true;
            },default);
            await RsvError(rollback?"SOURCE_MAPPING_INCONSISTENT":"EXTERNAL_ROLLBACK",Attempt);
            Assert.False(await Exists());
        }
    }

    private sealed class RsvAdvisoryCount : DbCommandInterceptor
    {
        internal int Total;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData,InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            if(command.CommandText.Contains("SELECT pg_advisory_xact_lock(",StringComparison.Ordinal))Total++;
            return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_same_root_locks_reused_in_both_orders_and_acquired_after_savepoint()
    {
        var counter=new RsvAdvisoryCount();
        await using var h=await Seed(counter);
        var root=Guid.NewGuid();var claim=Guid.NewGuid();
        StockPostingSourceCutV1 Make(string kind)
        {
            var reference=SimulatedReservationAuthority.Proof(kind);
            var locator=new StockSourceCanonicalV1("WMS-RSV",kind);
            return new(locator,locator,kind,reference,reference.Digest,reference.Digest,[],[root],[claim]);
        }
        var first=Make("CLAIM_BACKING");var second=Make("CLAIM_ALLOCATE");
        foreach(var pair in new[]{new[]{first,second},new[]{second,first}})
        {
            await using var tx=await h.Db.Database.BeginTransactionAsync();
            var initial=counter.Total;
            await tx.CreateSavepointAsync("roots");
            await StockPostingSourceLedgerV1.Precollect(h.Db,pair,default);
            foreach(var cut in pair)await StockPostingSourceLedgerV1.Precollect(h.Db,[cut],default);
            Assert.Equal(initial+4,counter.Total);
            await tx.RollbackToSavepointAsync("roots");
            await StockPostingSourceLedgerV1.Precollect(h.Db,[pair[0]],default);
            Assert.Equal(initial+7,counter.Total);
            await tx.RollbackAsync();
        }
    }
}
