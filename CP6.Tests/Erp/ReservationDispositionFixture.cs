using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 隔离模拟的外部专业原件。每次读取仍经原租户、环境、主体、版本及同一事务检查。
    private sealed class SimulatedDisposition(SimulatedReservationAuthority origin,Guid reservation,Guid claim)
        : IReservationDispositionAuthorityV1
    {
        internal bool OmitTransfer,LegacyOpen;
        internal string Control="1";
        internal bool Authorized=true;
        internal Func<CP6Context,string,Task>? Observe;
        internal readonly Dictionary<string,RsvUseFact> Facts=[];
        internal readonly Dictionary<string,RsvUseDisposition> Dispositions=[];
        private readonly Dictionary<FulfilmentRefV1,(string Operation,RsvSelection Selection,RsvRange[] Demand)> decisions=[];
        internal static FulfilmentRefV1 Reference(string owner,string id)=>new(owner,id,"1",Hash("SIMULATED",new {owner,id}));
        internal FulfilmentRefV1 Permit(RsvSelection selection,string part,string purpose,params RsvRange[] demand)
        {
            if(demand.Length==0)
            {
                demand=selection.DemandRanges??selection.Spans!.Select(span=>{
                    var start=Array.FindIndex(origin.Spans,x=>x.RootId==span.RootId)==0?0:Size(origin.Spans[0]);
                    return new RsvRange(Text(start+Qty(span.From)),Text(start+Qty(span.To)));
                }).ToArray();
            }
            var decision=new FulfilmentRefV1("SIMULATED-SALES",part,"1",
                Hash("SIMULATED-RSV-PERMIT",new {reservation,claim,selection,part,purpose,demand}));
            decisions[decision]=(purpose,selection,demand);
            return decision;
        }
        internal RsvUseInput Sign(RsvUseInput input)
        {
            Facts[input.UseRequestKey]=new(input,"REGISTERED_NOT_EXECUTED",null,null,false,null,true);
            return input;
        }
        internal RsvUseFact Close(RsvUseInput input,Guid? operation=null,bool disposition=true)
        {
            var reference=operation!=null && disposition
                ? Reference(input.Producer,"disposition/"+input.UseRequestKey) : null;
            var fact=new RsvUseFact(input,operation==null?"CLOSED_NO_EXECUTION":"EXECUTED",
                Reference(input.Producer,"receipt/"+input.UseRequestKey),
                operation==null?null:new("WMS-STOCK-01",operation.Value.ToString("D"),"1"),true,reference,true);
            if(reference!=null && input.Action is ("PICK" or "MOVE"))
                Dispositions[input.UseRequestKey]=new(reference,input,fact.SourceReceipt!,fact.StockReceipt!,origin.Scope,
                    new("FINITE",DateTimeOffset.UnixEpoch,DateTimeOffset.UnixEpoch.AddYears(150),reference),true);
            return Facts[input.UseRequestKey]=fact;
        }

        public Task<RsvEvidence?> ResolveAsync(CP6Context db,OperationsAccessV1 actor,FulfilmentRefV1 source,
            string operation,FulfilmentRefV1? approval,bool forUpdate,CancellationToken ct)=>
            origin.ResolveAsync(db,actor,source,operation,approval,forUpdate,ct);
        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db,OperationsAccessV1 reader,
            StockAvailabilityQuestionV1 question,StockCommittedCutV1 cut,CancellationToken ct)=>
            origin.ReadAsync(db,reader,question,cut,ct);
        public async Task<RsvInspection?> InspectAsync(CP6Context db,OperationsAccessV1 actor,RsvRequest r,
            Guid target,Guid subject,string op,FulfilmentRefV1? decision,RsvUseInput[] uses,bool write,CancellationToken ct)
        {
            var facts=await Professional(db,actor,r,target,subject,op,decision,uses,write,ct);
            if(facts==null)return null;
            var channels=new[]{"IN","OUT","TRANSFER","MAT","SIMULATED-STOCK-SOURCE"};
            var members=channels.Where(x=>!OmitTransfer || x!="TRANSFER")
                .Select(x=>new RsvParticipant(x,x,Reference(x,"registration"),true)).ToArray();
            var participants=new RsvParticipants(Reference(Owner,"participants"),members,true,!LegacyOpen);
            return facts.Combine(participants);
        }
        internal async Task<RsvObservation?> Professional(CP6Context db,OperationsAccessV1 actor,RsvRequest r,
            Guid target,Guid subject,string op,FulfilmentRefV1? decision,RsvUseInput[] uses,bool write,CancellationToken ct)
        {
            if(Observe!=null)await Observe(db,op);
            var e=await origin.ResolveAsync(db,actor,r.Reference,op,null,write,ct);
            if(e==null || e.Mode!=origin.Mode || target!=reservation || subject!=claim)return null;
            RsvPermit? permit=null;
            if(decision!=null && decisions.TryGetValue(decision,out var part))
                permit=new(decision,part.Operation,r.Id,reservation,claim,r.Source.DemandRef,r.Scope,
                    r.Source.Dimensions.OriginPurposeRef,part.Selection,part.Demand,
                    new("FINITE",DateTimeOffset.UnixEpoch,DateTimeOffset.UnixEpoch.AddYears(150),decision),true);
            return new(e,reservation,claim,Reference("SIMULATED-SALES","gate/"+Control),permit,
                uses.Where(x=>Facts.ContainsKey(x.UseRequestKey)).Select(x=>Facts[x.UseRequestKey]).ToArray(),Authorized,
                uses.Where(x=>Dispositions.ContainsKey(x.UseRequestKey)).Select(x=>Dispositions[x.UseRequestKey]).ToArray());
        }
    }
}
