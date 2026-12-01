using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

public sealed partial class GlAccountWorkflowOwnerV1
{
    private sealed record QueryRow(Guid Id,Guid RootId,string Request,long Generation,long ScopeRevision);
    private sealed record QueryEvent(long Epoch,Guid Claim,string Kind,string Outcome,DateTimeOffset ObservedAt,DateOnly BusinessDate);

    private IQueryable<QueryRow> Queries(Frame frame) => db.Database.SqlQuery<QueryRow>($"""
        SELECT id AS "Id",root_id AS "RootId",request AS "Request",generation AS "Generation",scope_revision AS "ScopeRevision"
        FROM cp6_fin_gl_v1.bank_queries WHERE tenant_id={db.CurrentTenantId} AND ledger_id={frame.Id} AND actor_id={frame.Actor.UserId}
        """);

    private IQueryable<QueryEvent> QueryEvents(Frame frame,Guid id) => db.Database.SqlQuery<QueryEvent>($"""
        SELECT epoch AS "Epoch",claim AS "Claim",kind AS "Kind",outcome AS "Outcome",observed_at AS "ObservedAt",business_date AS "BusinessDate"
        FROM cp6_fin_gl_v1.bank_query_events WHERE tenant_id={db.CurrentTenantId} AND ledger_id={frame.Id} AND id={id}
        """);

    private async Task<QueryRow> QueryById(Frame frame,Guid id,CancellationToken ct)
    {
        var query=await Queries(frame).SingleOrDefaultAsync(q=>q.Id==id,ct) ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        await QueryAccess(frame,Decode<BankUseQueryV1>(query.Request),ct);
        return query;
    }

    private async Task QueryAccess(Frame frame,BankUseQueryV1 use,CancellationToken ct)
    {
        RequireAction(frame.Actor,"view");
        RequireDisclosure(frame.Actor);
        await store.Root(frame.Id,use.RootId,ct);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_fin_gl_v1.versions WHERE tenant_id={db.CurrentTenantId}
              AND ledger_id={frame.Id} AND root_id={use.RootId} AND id={use.VersionId}) AS "Value"
            """).SingleAsync(ct)) throw Error("NOT_FOUND_OR_NOT_VISIBLE",404);
        var bank=(SupplierBankVersionV1)(await store.Version(frame.Id,use.RootId,use.VersionId,ct)).Content;
        await RequireBankObjects(frame,bank,ct);
        if (use.SupplierBpId!=bank.SupplierBpId ||
            use.BeneficiaryBpId!=bank.BeneficiaryBpId || use.Purpose!=bank.Purpose || use.Currency!=bank.Currency)
            throw Error("BANK_USE_DENIED",422);
    }

    public Task<object> BeginBankQuery(Guid context, Guid operation, BankUseQueryV1 use,
        Func<CancellationToken,Task<Guid>> current,CancellationToken ct) => With(context,current,async (frame,token)=>
    {
        if (operation==Guid.Empty) throw Error("OPERATION_KEY_REQUIRED",400);
        await QueryAccess(frame,use,token);
        var original=await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM cp6_fin_gl_v1.bank_queries WHERE tenant_id={db.CurrentTenantId}
              AND ledger_id={frame.Id} AND actor_id={frame.Actor.UserId} AND operation_id={operation}
            """).SingleOrDefaultAsync(token);
        var request=Encode(use);
        if (original.HasValue)
        {
            var saved=await QueryById(frame,original.Value,token);
            if (saved.Request!=request) throw Error("OPERATION_INPUT_CONFLICT",409);
            return new {queryId=saved.Id,generation=saved.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture)};
        }
        var generation=checked(1+(await Queries(frame).Where(q=>q.RootId==use.RootId).MaxAsync(q=>(long?)q.Generation,token)??0));
        var id=Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.bank_queries(tenant_id,ledger_id,actor_id,id,root_id,version_id,operation_id,generation,scope_revision,request)
            VALUES({db.CurrentTenantId},{frame.Id},{frame.Actor.UserId},{id},{use.RootId},{use.VersionId},{operation},{generation},{frame.Book.ScopeRevision},{request})
            """,token);
        return new {queryId=id,generation=generation.ToString(System.Globalization.CultureInfo.InvariantCulture)};
    },ct,exclusive:true);

    private Task<int> AppendQueryEvent(Frame frame,Guid id,long epoch,Guid claim,string kind,string outcome,CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.bank_query_events(tenant_id,ledger_id,id,epoch,kind,claim,outcome,business_date)
            VALUES({db.CurrentTenantId},{frame.Id},{id},{epoch},{kind},{claim},{outcome},{frame.Ledger.BusinessDate})
            """,ct);

    // 一次接管分三个独立事务。来源观察保存后重启，旧代或旧持有者最多留下历史结果。
    public async Task<object> ResumeBankQuery(Guid context,Guid id,Func<CancellationToken,Task<Guid>> current,CancellationToken ct)
    {
        var claim=Guid.NewGuid();
        var epoch=(long)await With(context,current,async (frame,token)=>
        {
            await QueryById(frame,id,token);
            var prior=await QueryEvents(frame,id).Where(e=>e.Kind=="CLAIM").MaxAsync(e=>(long?)e.Epoch,token)??0;
            if (prior>0 && await QueryEvents(frame,id).AnyAsync(e=>e.Epoch==prior && e.Kind=="INSTALL",token))
                return 0L;
            var next=checked(prior+1);
            await AppendQueryEvent(frame,id,next,claim,"CLAIM","UNKNOWN",token);
            return next;
        },ct,exclusive:true);
        if (epoch==0) return await ReadBankQuery(context,id,null,current,ct);
        var observation=(string)await With(context,current,async (frame,token)=>
        {
            var query=await QueryById(frame,id,token);
            var result="UNKNOWN";
            try
            {
                await CurrentBank(frame,Decode<BankUseQueryV1>(query.Request),token);
                result="OBSERVED_AS_OF";
            }
            catch (OrderPriceCorrectionException e) when (e.Status==422) { }
            await AppendQueryEvent(frame,id,epoch,claim,"CAPTURE",result,token);
            return result;
        },ct);
        await With(context,current,async (frame,token)=>
        {
            var query=await QueryById(frame,id,token);
            var head=await Queries(frame).Where(q=>q.RootId==query.RootId).MaxAsync(q=>q.Generation,token);
            var latest=await QueryEvents(frame,id).Where(e=>e.Kind=="CLAIM").OrderByDescending(e=>e.Epoch).FirstAsync(token);
            var outcome=head==query.Generation && latest.Epoch==epoch && latest.Claim==claim && frame.Book.ScopeRevision==query.ScopeRevision
                ? observation : "HISTORY_ONLY";
            await AppendQueryEvent(frame,id,epoch,claim,"INSTALL",outcome,token);
            return outcome;
        },ct,exclusive:true);
        return await ReadBankQuery(context,id,null,current,ct);
    }

    public Task<object> ReadBankQuery(Guid context,Guid? id,Guid? root,Func<CancellationToken,Task<Guid>> current,CancellationToken ct)
        => With(context,current,async (frame,token)=>
        {
            RequireAction(frame.Actor,"view");
            RequireDisclosure(frame.Actor);
            if (root is Guid rootId)
            {
                var subject=await ReadSubject(frame,rootId,token);
                await RequireBankObjects(frame,(SupplierBankVersionV1)subject.Version.Content,token);
            }
            var selected=id ?? await Queries(frame).Where(q=>q.RootId==root).OrderByDescending(q=>q.Generation)
                .Select(q=>(Guid?)q.Id).FirstOrDefaultAsync(token);
            if (!selected.HasValue) return new {kind="UNKNOWN",currentEligibility="UNPROVEN",isPaymentAuthorization=false,isExecutionPermit=false};
            var query=await QueryById(frame,selected.Value,token);
            var events=QueryEvents(frame,query.Id);
            var epoch=await events.Where(e=>e.Kind=="CLAIM").MaxAsync(e=>(long?)e.Epoch,token);
            var install=await events.SingleOrDefaultAsync(e=>e.Epoch==epoch && e.Kind=="INSTALL",token);
            var cut=await events.SingleOrDefaultAsync(e=>e.Epoch==epoch && e.Kind=="CAPTURE",token);
            var use=Decode<BankUseQueryV1>(query.Request);
            return new {kind=root.HasValue && install?.Outcome=="HISTORY_ONLY" ? "UNKNOWN" : install?.Outcome??"UNKNOWN",
                canResume=install==null,queryId=query.Id,use.RootId,use.VersionId,
                observedAt=cut?.ObservedAt,businessDate=cut?.BusinessDate,currentEligibility="UNPROVEN",
                isPaymentAuthorization=false,isExecutionPermit=false};
        },ct);
}
