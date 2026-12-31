using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations
{
    // 来源只能给出专业事实。名册始终由预留模块在原事务中读取。
    internal sealed record RsvObservation(RsvEvidence Source,Guid ReservationId,Guid ClaimId,
        FulfilmentRefV1 Control,RsvPermit? Permit,RsvUseFact[] Facts,bool Authorized,
        RsvUseDisposition[]? Dispositions=null,RsvUseStage? Stage=null)
    {
        internal RsvInspection Combine(RsvParticipants set)=>
            new(Source,ReservationId,ClaimId,set,Control,Permit,Facts,Authorized,Dispositions,Stage);
    }
    internal interface IReservationProfessionalV1:IReservationAuthorityV1
    {
        Task<RsvObservation?> ObserveAsync(CP6Context db,OperationsAccessV1 actor,RsvRequest request,
            Guid reservation,Guid claim,string operation,FulfilmentRefV1? decision,RsvUseInput[] uses,bool write,CancellationToken ct);
    }

    internal static class ReservationRegistrationV1
    {
        internal static IServiceCollection AddReservationRosterV1(this IServiceCollection services)=>
            services.AddScoped<ReservationAuthorityV1>().AddScoped<ReservationRosterV1>();
    }

    internal sealed class ReservationAuthorityV1(IEnumerable<IReservationProfessionalV1> sources,
        IServiceProvider? services = null):IReservationDispositionAuthorityV1
    {
        private readonly IReservationProfessionalV1? source=sources.ToArray() is [var selected]?selected:null;
        // 仅在命中采购拣货时解析。旧宿主和调用方自带的名册不能给采购货签发使用。
        internal StockIqcUseV1? PickQuality(CP6Context context) =>
            source != null && services != null && ReferenceEquals(services.GetService<ReservationAuthorityV1>(), this) &&
            ReferenceEquals(services.GetService<CP6Context>(), context) ? services.GetService<StockIqcUseV1>() : null;
        internal static IReservationAuthorityV1? ForRequest(IServiceProvider services)
        {
            var authority=services.GetService<ReservationAuthorityV1>();
            if(authority!=null)return authority.source==null?null:authority;
            // 未装配专业事实的旧主机仅可解析原来源，不接受其提供的参加者清单。
            return services.GetService<IReservationAuthorityV1>() is {} existing?new SourceOnly(existing):null;
        }
        private sealed class SourceOnly(IReservationAuthorityV1 original):IReservationAuthorityV1
        {
            public Task<RsvEvidence?> ResolveAsync(CP6Context db,OperationsAccessV1 actor,FulfilmentRefV1 reference,
                string operation,FulfilmentRefV1? approval,bool write,CancellationToken ct)=>
                original.ResolveAsync(db,actor,reference,operation,approval,write,ct);
            public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db,OperationsAccessV1 actor,
                StockAvailabilityQuestionV1 question,StockCommittedCutV1 cut,CancellationToken ct)=>
                original.ReadAsync(db,actor,question,cut,ct);
        }

        public Task<RsvEvidence?> ResolveAsync(CP6Context db,OperationsAccessV1 actor,FulfilmentRefV1 reference,
            string operation,FulfilmentRefV1? approval,bool write,CancellationToken ct)=>
            source?.ResolveAsync(db,actor,reference,operation,approval,write,ct)??Task.FromResult<RsvEvidence?>(null);
        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db,OperationsAccessV1 actor,
            StockAvailabilityQuestionV1 question,StockCommittedCutV1 cut,CancellationToken ct)=>
            source?.ReadAsync(db,actor,question,cut,ct)??Task.FromResult<StockRestrictionCoverageV1[]>([]);

        internal static void RequireIdentity(CP6Context db,OperationsAccessV1 actor,RsvRequest r,RsvEvidence? e)
        {
            if(e==null || !actor.OwnsContext(db) || !ReferenceEquals(e.Db,db) || e.Transaction==null ||
                !ReferenceEquals(db.Database.CurrentTransaction,e.Transaction) || !e.Readable || e.Actor!=actor.ActorId ||
                e.Tenant!=db.CurrentTenantId || e.Mode!=r.Mode || e.Environment!=r.Environment || e.Scope!=r.Scope ||
                e.Reference!=r.Reference || Digest(e.Request)!=Digest(r.Source))throw Hidden();
        }

    public Task<RsvInspection?> InspectAsync(CP6Context db,OperationsAccessV1 actor,RsvRequest r,
            Guid reservation,Guid claim,string operation,FulfilmentRefV1? decision,RsvUseInput[] uses,bool write,CancellationToken ct)
        => InspectAtAsync(db, actor, r, reservation, claim, operation, decision, uses, write, ct, null);

    internal async Task<RsvInspection?> InspectAtAsync(CP6Context db,OperationsAccessV1 actor,RsvRequest r,
        Guid reservation,Guid claim,string operation,FulfilmentRefV1? decision,RsvUseInput[] uses,bool write,CancellationToken ct,
        StockCommittedCutV1? committed, bool moveFinal=false)
        {
            if(source==null)return null;
            var f=await source.ObserveAsync(db,actor,r,reservation,claim,operation,decision,uses,write,ct);
            if(f==null || !f.Authorized || f.ReservationId!=reservation || f.ClaimId!=claim)return null;
            RequireIdentity(db,actor,r,f.Source);
            var original=await source.ResolveAsync(db,actor,r.Reference,operation,null,write,ct);
            RequireIdentity(db,actor,r,original);
            if(original!.Grant==null || original.Grant!=r.Grant || f.Source.Grant!=r.Grant ||
                original.Current!=f.Source.Current || original.WriterFence!=f.Source.WriterFence ||
                Digest(original.Directory)!=Digest(f.Source.Directory))throw Error("SOURCE_CURRENT_UNKNOWN",409);
            var rosterReader=moveFinal ? await actor.MoveRosterFinalAsync(ct) : actor;
            var set=await ReservationRosterV1.Current(db,rosterReader,r,original,ct,committed);
            return f.Combine(set);
        }
    }
}

namespace CP6.Core.Services.Integration
{
    public sealed partial class OperationsOwnerV1
    {
        // 只接受已读取的不可变登记。返回当前范围判定，不为原主体代发命令。
        internal async Task<bool> ReservationSignerCurrent(RsvRosterRecord record,CancellationToken ct,
            OperationsAccessV1 rosterReader)
        {
            try
            {
                var stamp=record.Authorization;
                var action=ReservationWriterCoverageV1.Action(record.Producer);
                var current=await AuthorityCoreAsync(Stock,action,stamp.Actor,true,ct);
                var reader=new OperationsAccessV1(db,this,current);
                var expected=reader.RosterStamp(action);
                if(rosterReader.InheritedRosterVersion is {} transition)
                {
                    if(!rosterReader.OwnsContext(db) || db.Database.CurrentTransaction?.TransactionId!=transition.Transaction ||
                        current.OrganizationVersion!=transition.After)return false;
                    expected=expected with {PermissionVersion=current.Source.SourcePermissionVersion+"/"+transition.Before};
                }
                return expected==stamp && !(current.Source.TenantExpiresAt<=DateTime.Now) &&
                    await reader.CoversRosterRows(record.Proof.Rows,ct);
            }
            catch(OrderPriceCorrectionException e) when(e.Status is 401 or 403 or 404){return false;}
        }
    }

    internal sealed partial class OperationsAccessV1
    {
        internal RsvSigner RosterStamp(string action)=>new(ActorId,action,ReadScopeVersion,authority.Source.RegistryVersion.ToString()!,authority.Scope);
        internal (Guid Transaction,string Before,string After)? InheritedRosterVersion {get;private set;}
        internal Task<bool> RosterCurrent(RsvRosterRecord record,CancellationToken ct)=>
            owner.ReservationSignerCurrent(record,ct,this);

        // 每份占用仍核本事务和当前组织版本。StockInheritance 创建时已向同一根登记
        // ValidateFinalAsync，提交前由它逐笔核原库存和新增流水，不能在每份名册中重扫整组。
        internal async Task<OperationsAccessV1> MoveRosterFinalAsync(CancellationToken ct)
        {
            if(stockInheritance==null || stockInheritance.Checkpoint().FinalCount==0)return this;
            stockInheritance.RequireStockInheritanceContext(db);
            var after=stockInheritance.Checkpoint().Version;
            if(after!=await StandaloneDepartmentScopeV1.Version(db,ct))
                throw new OrderPriceCorrectionException("AUTHORITY_CHANGED",403);
            if(!HoldsWriteFence || Authorities.Any(a=>a.OrganizationVersion!=after))
                throw Error("SOURCE_CURRENT_UNKNOWN",409);
            var reader=ForStockRead(db);
            reader.InheritedRosterVersion=(db.Database.CurrentTransaction!.TransactionId,authority.OrganizationVersion,after);
            return reader;
        }
        internal async Task<bool> CoversRosterRows(Guid[] rows,CancellationToken ct)
        {
            if(rows.Length==0)return false;
            try {await StockQuantityControlV1.RequireReadablePools(this,rows,ct);return true;}
            catch(OrderPriceCorrectionException e) when(e.Status==404){return false;}
        }
    }
}
