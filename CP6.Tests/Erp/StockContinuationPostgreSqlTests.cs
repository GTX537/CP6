using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed record SimulatedContinuationDefinition(StockResolutionV1? Resolution,StockInboxApplicationV1? Inbox);

    private sealed class SimulatedContinuation : IStockContinuationSourceV1
    {
        internal bool Visible=true;
        public async Task<StockContinuationAuthorityV1?> ReadAsync(CP6Context db,OperationsAccessV1 actor,FulfilmentRefV1 original,
            bool forUpdate,CancellationToken ct)
        {
            if (!Visible) return null;
            var bytes=await db.Database.SqlQuery<byte[]>($"""
                SELECT original AS "Value" FROM public.stock_test_continuation_v1
                WHERE tenant={db.CurrentTenantId} AND reference={RmaFormalStoreV1.Digest(original)}
                """).SingleOrDefaultAsync(ct);
            if (bytes==null) return null;
            var value=JsonSerializer.Deserialize<SimulatedContinuationDefinition>(bytes,RmaJson)!;
            return new(new(db.CurrentTenantId,actor.ActorId,ScopeEnvironment,"DEMO",db.Database.CurrentTransaction!),
                new("SIMULATED-SCOPE",null,new string('a',64)),value.Resolution,value.Inbox);
        }
        public async Task<bool> CanReadResultAsync(CP6Context db,OperationsAccessV1 actor,StockPostingOriginalV1 original,CancellationToken ct)=>
            Visible && await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM public.stock_test_continuation_v1 WHERE tenant={db.CurrentTenantId}
                    AND terminal={original.Id} AND digest={original.Digest}) AS "Value"
                """).SingleAsync(ct);
        public async Task<StockPostingOriginalV1> ApplyAsync(CP6Context db,OperationsAccessV1 actor,StockContinuationAuthorityV1 admitted,CancellationToken ct)
        {
            var original=admitted.Resolution?.Plan??admitted.Inbox!.OriginalInbox;
            var result=new StockPostingOriginalV1("SIMULATED-CONTINUATION",Guid.NewGuid(),RmaFormalStoreV1.Digest(original));
            Assert.Equal(1,await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.stock_test_continuation_v1 SET terminal={result.Id},digest={result.Digest}
                WHERE tenant={db.CurrentTenantId} AND reference={RmaFormalStoreV1.Digest(original)} AND terminal IS NULL
                """,ct));
            return result;
        }
        public Task RequireFinalAsync(CP6Context db,OperationsAccessV1 actor,StockContinuationAuthorityV1 admitted,StockPostingOriginalV1 result,CancellationToken ct)
        { Assert.Same(admitted.Scope.Transaction,db.Database.CurrentTransaction);return Task.CompletedTask; }
    }

    [CurrentPermissionPostgresFact]
    public async Task StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping()
    {
        await using var h=await Seed();
        await RegisterScope(h);
        await EngineeringAction(h,"wms-stock","query");
        await EngineeringAction(h,"wms-stock","reconciliation.apply");
        var owner=FormalRmaAuthority(h);
        var provider=new SimulatedContinuation();
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS public.stock_test_continuation_v1(
              tenant uuid NOT NULL,reference text NOT NULL,original bytea NOT NULL,terminal uuid,digest text,
              PRIMARY KEY(tenant,reference))
            """);
        FulfilmentRefV1 Ref(string key)=>new("SIMULATED-ORIGINAL",key,"1",RmaFormalStoreV1.Digest(key));
        async Task Store(FulfilmentRefV1 reference,StockResolutionV1? resolution,StockInboxApplicationV1? inbox)=>
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.stock_test_continuation_v1(tenant,reference,original)
                VALUES({h.Tenant},{RmaFormalStoreV1.Digest(reference)},
                       {JsonSerializer.SerializeToUtf8Bytes(new SimulatedContinuationDefinition(resolution,inbox),RmaJson)})
                """);
        Task<StockPostingOriginalV1> Apply(FulfilmentRefV1 reference)=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
            (a,t)=>StockQuantityContinuationV1.Apply(h.Db,a,provider,reference,t),default);
        var fact=Guid.NewGuid(); var root=Guid.NewGuid(); var origin=Ref(Guid.NewGuid().ToString("D"));
        var unit=new ReturnStockCodeV1("EA","1");
        StockResolutionLegV1 Leg(string key)=>new(fact,key,"PAIR",unit,"10",new("2","5"),unit,"3",
            Ref("UNIT"),Ref("FACT"),"ROOT_RANGES",Ref(key),[new(root,"10","13")]);
        var plan=new StockResolutionV1(origin,Guid.NewGuid(),"LINK_CONFIRMED_FACT",Ref("APPROVAL"),Ref("CLOSURE"),
            [Leg("OUT"),Leg("IN")],[new("PAIR","PAIRED_MOVE",["OUT","IN"])]);
        await Store(origin,plan,null);
        Task<StockPostingOriginalV1> Read(FulfilmentRefV1 reference)=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (a,t)=>StockQuantityContinuationV1.ReadOriginal(h.Db,a,provider,reference,t),default);
        Assert.Equal("STOCK_ORIGINAL_NOT_FOUND",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Read(origin))).Message);
        var actual=await Apply(origin);
        Assert.Equal(actual,await Read(origin));
        Assert.Equal(actual,await Apply(origin));
        var other=Ref(Guid.NewGuid().ToString("D"));
        await Store(other,plan with {Plan=other},null);
        Assert.Equal("STOCK_RESOLUTION_RANGE_OCCUPIED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(other))).Message);
        var partial=Ref(Guid.NewGuid().ToString("D"));
        await Store(partial,plan with {Plan=partial,Legs=[Leg("IN")]},null);
        Assert.Equal("STOCK_CONTINUATION_SOURCE_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(partial))).Message);
        var packet=Ref("packet");
        var inbox=new StockInboxApplicationV1(new("SIMULATED-QUALITY","QUALITY","TARGET","STREAM",1,3),"SIMULATED-QUALITY/1",
            JsonSerializer.SerializeToElement(new { decision="HOLD",spans=new[]{new ReturnStockSpanV1(root,"10","13")} },RmaJson),packet,Ref("MAPPING"),null);
        await Store(packet,null,inbox);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(packet))).Status);
        await EngineeringAction(h,"wms-stock","source.resume");
        var gap=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(packet));
        Assert.Equal("STOCK_SOURCE_PREDECESSOR_UNKNOWN",gap.Message);
        Assert.Equal("STOCK_ORIGINAL_NOT_FOUND",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Read(packet))).Message);
        var scope=RmaFormalStoreV1.Digest(new { Environment=ScopeEnvironment, Mode="DEMO",
            Target=new ReturnStockScopeV1("SIMULATED-SCOPE",null,new string('a',64)) });
        // 模拟源补齐前两条已应用终态，后版按最初的同一原键恢复。
        for (var sequence=1L; sequence<inbox.Position.Sequence; sequence++)
        {
            var position=inbox.Position with { Sequence=sequence };
            var execution=StockQuantityContinuationV1.InboxLocator(position);
            var terminal=Guid.NewGuid();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_stock_posting_v1.executions
                    (tenant_id,producer,execution_key,write_kind,business_digest,scope_digest,terminal_owner,terminal_id,result_digest)
                VALUES({h.Tenant},{execution.Producer},{execution.ExecutionKey},'SOURCE_APPLICATION',repeat('b',64),{scope},
                    'SIMULATED-CONTINUATION',{terminal},repeat('c',64));
                INSERT INTO cp6_stock_posting_v1.outbox
                    (tenant_id,event_id,owner,terminal_id,event_type,payload)
                VALUES({h.Tenant},{Guid.NewGuid()},'SIMULATED-CONTINUATION',{terminal},'STOCK_CONTINUATION_APPLIED',
                    convert_to(jsonb_build_object()::text,'UTF8'));
                """);
        }
        var applied=await Apply(packet);
        Assert.Equal(applied,await Read(packet));
        var retry=Ref("retry-packet");
        await Store(retry,null,inbox with { OriginalInbox=retry,ProvenAlias=new("SIMULATED-JOB","retry") });
        Assert.Equal(applied,await Apply(retry));
        var different=Ref("changed-body");
        await Store(different,null,inbox with { OriginalInbox=different,BusinessBody=JsonSerializer.SerializeToElement(new {decision="RELEASE"}) });
        Assert.Equal("SAME_KEY_DIFFERENT_PAYLOAD",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(different))).Message);
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM public.stock_test_continuation_v1 WHERE tenant={h.Tenant} AND terminal IS NOT NULL
            """).SingleAsync());
    }
}
