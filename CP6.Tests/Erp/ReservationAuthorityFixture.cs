using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 仅隔离 PG 使用。模拟来源/策略/限制签发者，库存位置、身份权限和数量执行均经实际 Owner。
    private sealed class SimulatedReservationAuthority(Harness h,ReturnStockDimensionsV1 dimensions,Guid warehouse,
        ReturnStockSpanV1[] spans,Guid[] rows) : IReservationAuthorityV1
    {
        internal Guid[] Rows=>rows;
        internal Guid Tenant=>h.Tenant;
        internal Guid SecondActor {get;init;}
        internal ReturnStockSpanV1[] Spans=>spans;
        internal Guid Warehouse=>warehouse;
        internal bool Logical {get;set;}
        internal string Mode {get;init;}="DEMO";
        internal string Product {get;init;}="SIM-P";
        internal bool Active {get;set;}=true;
        internal bool Complete {get;set;}=true;
        internal bool Readable {get;set;}=true;
        internal bool Technical {get;set;}=true;
        internal bool Partial {get;set;}
        internal string Minimum {get;set;}="20";
        internal bool Simulation {get;set;}
        internal bool SimulationChange {get;set;}
        internal bool SimulationReceipt {get;set;}
        internal bool MissingProof {get;set;}
        internal bool MissingRoute {get;set;}
        internal string RequestNo {get;set;}="R1";
        internal string Quantity {get;set;}="30";
        internal string Ceiling {get;set;}="100";
        internal decimal Start {get;set;}
        internal RsvResidual? Residual {get;set;}
        internal RsvApproved? Approval {get;set;}
        internal string Selector {get;set;}="1";
        internal DateTimeOffset? End {get;set;}=DateTimeOffset.UtcNow.AddDays(5);
        internal ReturnStockSpanV1[] Blocked {get;set;}=[];
        internal ReturnStockSpanV1[] Recalled {get;set;}=[];
        internal Func<CP6Context,string,Task>? Observe {get;set;}
        internal static FulfilmentRefV1 Proof(string id)=>new("SIMULATED-SALES",id,"1",Hash("DEMO",new {id}));
        internal RsvValidity Validity=>new("FINITE",DateTimeOffset.UnixEpoch,End,Proof("time"));
        internal ReturnStockScopeV1 Scope=>new("SITE",Proof("scope"),Hash("SCOPE",new {h.Tenant,warehouse,spans}));
        private readonly Dictionary<FulfilmentRefV1,RsvSource> originals=[];
        internal RsvSource Source=>new("WMS-RSV-SOURCE-1","SIMULATED-SALES",RequestNo,"1",Proof("demand"),Proof("release"),
            new(new("SIMULATED-SALES","order","1","share"),new(Text(Start),Text(Start+Qty(Quantity))),dimensions.BaseUomRef),
            Proof(Mode=="REAL" ? "grant/"+RequestNo : "grant"),StockReservationDomainV1.From(dimensions),Quantity,dimensions.BaseUomRef,null,Quantity,
            Logical?"LOGICAL_WITH_DEFERRED_BACKING":"BACKED_ONLY",Partial?"ALLOW_FINAL_PARTIAL":"REQUIRE_FULL",
            Partial?Minimum:null,[warehouse],new("ANY",null),"SHIP",new("NOT_APPLICABLE",null,Proof("no-customer")),
            DateTimeOffset.UnixEpoch,Validity,Proof("domain"),Residual,Proof("control"),Proof("auth"),Simulation);
        internal FulfilmentRefV1 Reference
        {
            get
            {
                var s=Source;
                var key=Proof(RequestNo) with { Digest=Hash("RSV-REQUEST-1",s) };
                originals[key]=s;
                return key;
            }
        }

        public async Task<RsvEvidence?> ResolveAsync(CP6Context db,OperationsAccessV1 actor,FulfilmentRefV1 source,
            string operation,FulfilmentRefV1? approval,bool forUpdate,CancellationToken ct)
        {
            if(!originals.TryGetValue(source,out var s) || db.CurrentTenantId!=h.Tenant || actor.ActorId!=h.User && actor.ActorId!=SecondActor ||
               !actor.OwnsContext(db) || db.Database.CurrentTransaction==null)return null;
            if(Observe!=null)await Observe(db,operation);
            var positions=await (from stock in db.Stocks.AsNoTracking()
                join l in db.Locations.AsNoTracking() on new {stock.WarehouseCd,stock.LocationCd} equals new {l.WarehouseCd,l.LocationCd}
                where rows.Contains(stock.Id) select new {stock.Id,Location=l.Id}).ToArrayAsync(ct);
            var eligibility=rows.Select((row,i)=>new RsvEligibility(spans[i].RootId,row,warehouse,
                positions.Single(p=>p.Id==row).Location,dimensions.SiteId,dimensions.Lot.LotId,
                DateTimeOffset.UnixEpoch.AddMinutes(i),"NOT_APPLICABLE",null,false,"ACCEPTED",Proof("quality"),
                Proof("location/"+i),Proof("use"),dimensions.OriginPurposeRef,Technical,true)).ToArray();
            var grant=new RsvGrant(s.SourceGrantRef,s.DemandShare.Identity,s.Dimensions.BaseUomRef,Ceiling,"1",
                new("0","200"),true,true);
            var route=new RsvRoute(Proof("route"),s.PolicyDomainRef,Selector,Validity,"FEFO","MULTI_WAREHOUSE",
                "SINGLE_LOT","WITH_APPROVAL",[new(1,[warehouse],null,null,null,null,null)],"NEVER",[],0,Proof("shelf"),true);
            return new(db,db.Database.CurrentTransaction,h.Tenant,actor.ActorId,ScopeEnvironment,Mode,source,s,grant,
                s.SourceControlRef,Scope,Proof("kernel"),Readable,Active,Complete,true,false,true,true,null,MissingRoute?null:route,
                Product,null,eligibility,approval==Approval?.Snapshot.ApprovalRef?Approval:null,SimulationChange,SimulationReceipt);
        }

        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db,OperationsAccessV1 reader,
            StockAvailabilityQuestionV1 question,StockCommittedCutV1 cut,CancellationToken ct)
        {
            var index=Array.IndexOf(rows,question.PoolId);
            if(index<0 || db.CurrentTenantId!=h.Tenant || reader.ActorId!=h.User && reader.ActorId!=SecondActor || !reader.OwnsContext(db) ||
               db.Database.CurrentTransaction==null || MissingProof || question.RequestedUse?.DemandRef!=Proof("demand") ||
               question.Purpose!=dimensions.OriginPurposeRef.Id)return Task.FromResult(Array.Empty<StockRestrictionCoverageV1>());
            _=cut.For(db);
            return Task.FromResult(Enum.GetValues<StockRestrictionKindV1>().Select(k=>new StockRestrictionCoverageV1(
                k,question,cut,Proof(k.ToString()),(k==StockRestrictionKindV1.Quality?Blocked:
                    k==StockRestrictionKindV1.Recall?Recalled:[]).Where(x=>x.RootId==spans[index].RootId).ToArray())).ToArray());
        }
    }
}
