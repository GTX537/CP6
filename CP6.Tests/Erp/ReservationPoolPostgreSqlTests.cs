using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class SecondMapFault : DbCommandInterceptor
    {
        private int rows;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData,InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            if(command.CommandText.Contains("INSERT INTO cp6_reservation_v1.demand_map",StringComparison.Ordinal) && ++rows==2)
                throw new OrderPriceCorrectionException("WP1007_SECOND_ROW",503);
            return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken);
        }
    }
    [CurrentPermissionPostgresFact]
    public async Task WP1007_every_position_version_and_dimension_are_bound_and_second_row_denial_rolls_back()
    {
        await using var h=await Seed(new SecondMapFault());
        var f=await ReservationSetup(h);
        var id=(await f.Register()).GetProperty("requestId").GetGuid();
        var action=await f.Draft(id);
        var prepared=await f.Prepare(action,await f.Plan(action));
        // 库存提供者收到的冻结向量不能漏成员、改位置、把旧版本当现版本或把其他维度混入。
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        async Task Check(Func<StockReservationPoolV1,StockReservationPoolV1> alter)
        {
            await RsvError("STOCK_POOL_VERSION_CONFLICT",()=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,async (actor,t)=>{
                var store=new ReservationStoreV1(h.Db,actor);
                var r=await store.Request(id,t);
                var draft=(await store.Get(action,"draft",t)).Value<RsvAction>();
                var frozen=(await store.Action(action,"prepare",t))!.Value<RsvPreparation>();
                var changed=frozen with {Plan=frozen.Plan with {Pool=alter(frozen.Plan.Pool)}};
                Assert.NotEqual(RmaFormalStoreV1.Digest(frozen.Plan.Pool),RmaFormalStoreV1.Digest(changed.Plan.Pool));
                var participant=new ReservationStockV1(h.Db,actor,r,draft,changed,(_,_)=>Task.CompletedTask);
                return await stock.ApplySourceActionWithinOwnerAsync(actor,participant,changed.Identity.Locator,
                    changed.StockRequest,changed.Command,t);
            },default));
            await f.AssertStock(0);
        }
        foreach(var i in new[]{0,1})
        {
            await Check(p=>p with {Members=p.Members.Select((m,j)=>i==j?m with {Revision="0"}:m).ToArray()});
            await Check(p=>p with {Members=p.Members.Select((m,j)=>i==j?m with {LocationId=Guid.NewGuid()}:m).ToArray()});
        }
        await Check(p=>p with {Members=[p.Members[0]]});
        await Check(p=>p with {Domain=p.Domain with {SiteId=Guid.NewGuid()}});
        await Check(p=>p with {Domain=p.Domain with {ProductRef=p.Domain.ProductRef with {Version=p.Domain.ProductRef.Version+"-other"}}});
        await Check(p=>p with {Domain=p.Domain with {Owner=p.Domain.Owner with {Kind="CUSTOMER"}}});
        await Check(p=>p with {Domain=p.Domain with {BaseUomRef=new("OTHER","1")}});
        await Check(p=>p with {Domain=p.Domain with {OriginPurposeRef=new("TRIAL","2")}});
        await Check(p=>p with {Domain=p.Domain with {TechnicalIdentity=new("KNOWN",p.Domain.ProductRef,null)}});
        // 在第二个库位已进入变动后注入事务故障，核库存、消息和关联全部回滚。
        var failure=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Commit(action,prepared));
        Assert.Contains("WP1007_SECOND_ROW",failure.GetBaseException().Message);
        await f.AssertStock(0);
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"""
            SELECT (SELECT count(*) FROM cp6_stock_posting_v1.action_results WHERE tenant_id={h.Tenant})::int+
              (SELECT count(*) FROM cp6_reservation_v1.outbox WHERE tenant_id={h.Tenant})::int+
              (SELECT count(*) FROM cp6_stock_posting_v1.outbox WHERE tenant_id={h.Tenant} AND event_type='STOCK_ACTION_APPLIED')::int AS "Value"
            """).SingleAsync());
    }
}
