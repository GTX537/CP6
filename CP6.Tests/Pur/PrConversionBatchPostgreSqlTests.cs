using System.Text.Json;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Integration;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<PrSourceController> ConversionController(ConversionCase c,bool grant=true)
    {
        var h=c.H;
        if(grant)
        {
            foreach(var action in new[]{"convert.execute","convert.recover"})
                await GrantLegacyAuthorityAction(h,"pur-pr",action);
            foreach(var action in new[]{"create.prepare","create.execute","command.read"})
                await GrantLegacyAuthorityAction(h,"pur-po",action);
        }
        var http=new HttpContextAccessor { HttpContext=h.Http };
        var authority=new OperationsOwnerV1(h.Db,http,_=>Task.FromResult(h.User),c.Approval.Owner.FieldCatalog);
        var po=new PurchaseOrderCommercialOwner(h.Db,authority,http,null!,c.Approval.Owner,TimeProvider.System)
            { Catalog=c.Approval.Owner.FieldCatalog };
        var services=new ServiceCollection().AddSingleton(c.Approval.Owner).AddSingleton(po).BuildServiceProvider();
        return new PrSourceController { ControllerContext=new(){ HttpContext=new DefaultHttpContext { RequestServices=services } } };
    }

    private static JsonElement ConversionCommand(ConversionCase c,JsonElement view,Guid key)=>Element(new {
        schema=PrIntakeWire.Manual,commandId=key,previewToken=view.GetProperty("previewToken"),
        intentDigest=view.GetProperty("intentDigest"),expectedRowVersion=c.Version.GetProperty("rowVersion") });

    private static Task<IActionResult> ConversionCall(PrSourceController api,string method,params object[] args)=>
        (Task<IActionResult>)(typeof(PrSourceController).GetMethod(method)??throw new InvalidOperationException("缺少转单入口 "+method))
            .Invoke(api,[..args,CancellationToken.None])!;

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_A1_denied_or_unresolved_start_has_no_effect()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(await c.Issue(missing:"FINANCE_POLICY")),default));
        var key=Guid.NewGuid();
        var start=ConversionCommand(c,view,key);
        c.Api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        RevisionFailure(await ConversionCall(c.Api,"StartConversion",c.Pr,start),404,"NOT_FOUND");
        var api=await ConversionController(c);
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        RevisionFailure(await ConversionCall(api,"StartConversion",c.Pr,start),422,"COMMERCIAL_BASIS_UNRESOLVED");
        Assert.Equal("ACTIVE",await h.Db.Database.SqlQuery<string>($"""
            SELECT state AS "Value" FROM cp6_main_owner_v1.pr_conversion_control WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_A2_committed_batch_and_real_preparation_replay_without_fake_authorization()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var intent=c.Intent(await c.Issue(),await c.Issue(1,"90天"));
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,intent,default));
        var key=Guid.NewGuid();
        var start=ConversionCommand(c,view,key);
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        var result=RevisionValue(await ConversionCall(api,"StartConversion",c.Pr,start),201);
        Assert.Equal("BLOCKED",result.GetProperty("state").GetString());
        var batch=result.GetProperty("batchId").GetGuid();
        var groups=result.GetProperty("groups").EnumerateArray().ToArray();
        Assert.Equal(2,groups.Length);
        Assert.Equal(6,groups.SelectMany(g=>g.GetProperty("transportSteps").EnumerateArray())
            .Select(s=>s.GetProperty("transportCommandKey").GetGuid()).Distinct().Count());
        foreach(var group in groups)
        {
            Assert.Equal("UNBOUND",group.GetProperty("identityBindingState").GetString());
            Assert.Equal("PROVISIONAL",group.GetProperty("frozen").GetProperty("value").GetProperty("stage").GetString());
            Assert.Equal(JsonValueKind.Null,group.GetProperty("creationKey").ValueKind);
            Assert.Equal("SUCCEEDED",group.GetProperty("transportSteps")[0].GetProperty("state").GetString());
            Assert.NotEqual(Guid.Empty,group.GetProperty("preparationId").GetGuid());
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN",group.GetProperty("errorCode").GetString());
            Assert.Equal(Text(group),Text(RevisionValue(await ConversionCall(api,"ConversionGroup",group.GetProperty("groupId").GetGuid()))));
        }
        Assert.Equal(Text(result),Text(RevisionValue(await ConversionCall(api,"ConversionBatch",batch))));
        Assert.Equal(Text(result),Text(RevisionValue(await ConversionCall(api,"StartConversion",c.Pr,start),201)));
        var read=RevisionValue(await api.Original(key,default,c.Pr));
        Assert.Equal(batch,read.GetProperty("result").GetProperty("resource").GetProperty("id").GetGuid());
        Assert.Equal(Text(read),Text(RevisionValue(await api.Original(key,default))));
        if(Environment.GetEnvironmentVariable("CP6_PR_BATCH_SAMPLE") is {} path)
        {
            await using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            await file.WriteAsync(Canonical(Element(new {start,intent,view,read,result})));
        }
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.preparations WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal("no-store",api.Response.Headers.CacheControl.ToString());
        await c.Clean();
    }
    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_A3_wrong_digest_version_or_missing_participant_keeps_preview()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
        var key=Guid.NewGuid();
        var start=ConversionCommand(c,view,key);
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        var wrong=System.Text.Json.Nodes.JsonNode.Parse(Text(start))!.AsObject();
        wrong["intentDigest"]!["value"]=new string('0',64);
        RevisionFailure(await ConversionCall(api,"StartConversion",c.Pr,Element(wrong)),409,"PREVIEW_MISMATCH");
        wrong=System.Text.Json.Nodes.JsonNode.Parse(Text(start))!.AsObject();
        wrong["expectedRowVersion"]="AAAAAAAAAAE=";
        RevisionFailure(await ConversionCall(api,"StartConversion",c.Pr,Element(wrong)),412,"VERSION_CHANGED");
        c.Api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        RevisionFailure(await ConversionCall(c.Api,"StartConversion",c.Pr,start),503,"OWNER_PARTICIPANT_UNPROVEN");
        Assert.Equal(0,await PrCount(h,"conversion_batches"));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_C1_recover_is_not_read_and_unknown_child_is_indistinguishable()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
        var key=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        var result=RevisionValue(await ConversionCall(api,"StartConversion",c.Pr,ConversionCommand(c,view,key)),201);
        var batch=result.GetProperty("batchId").GetGuid();
        var group=result.GetProperty("groups")[0].GetProperty("groupId").GetGuid();
        async Task<string> Denied(string route,Guid id)=>Text(RevisionFailure(await ConversionCall(api,route,id),404,"NOT_FOUND"));
        var hidden=await Denied("ConversionGroup",Guid.NewGuid());
        await h.Db.Sys_MenuActions.Where(x=>x.ActionCode=="convert.execute").ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ActionCode,"disabled"));
        RevisionValue(await ConversionCall(api,"ConversionBatch",batch));
        await h.Db.Sys_MenuActions.Where(x=>x.ActionCode=="commercial.read").ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ActionCode,"hidden"));
        Assert.Equal(hidden,await Denied("ConversionGroup",group));
        Assert.Equal(hidden,await Denied("ConversionBatch",batch));
        Assert.Equal(hidden,await Denied("ConversionBatch",Guid.NewGuid()));
        Assert.Equal("no-store",api.Response.Headers.CacheControl.ToString());
        await c.Clean();
    }
    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_B1_two_connections_two_drafts_one_active_leaf()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var choice=await c.Issue();
        var first=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(choice),default));
        var second=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(choice),default));
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var other=await ConversionController(c with {H=h with {Db=peer},Approval=c.Approval with {
            Owner=PrOwner(h,peer,c.Approval.Data.Participant)}},false);
        Task<IActionResult> Start(PrSourceController controller,JsonElement preview)
        {
            var key=Guid.NewGuid();
            controller.Request.Headers["Idempotency-Key"]=key.ToString("D");
            return ConversionCall(controller,"StartConversion",c.Pr,ConversionCommand(c,preview,key));
        }
        var results=await Task.WhenAll(Start(api,first),Start(other,second));
        RevisionValue(Assert.Single(results.OfType<JsonResult>()),201);
        RevisionFailure(Assert.Single(results.OfType<ObjectResult>()),409,"SOURCE_BUDGET_EXCEEDED");
        Assert.Equal(1,await PrCount(h,"conversion_batches"));
        Assert.Equal(1,await PrCount(h,"conversion_allocations"));
        Assert.Equal(3,await PrCount(h,"conversion_transport"));
        await c.Clean();
    }

    private sealed class LosePrepared(PrLostAcknowledgment loss):DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command,
            CommandEventData eventData,InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            if(command.CommandText.Contains("INSERT INTO cp6_po_v1.preparations")) loss.Armed=true;
            return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_B2_preparation_commit_lost_resume_queries_original_and_preserves_sibling()
    {
        var loss=new PrLostAcknowledgment();
        await using var h=await Seed(loss,new LosePrepared(loss));
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(await c.Issue(),await c.Issue(1,"60天")),default));
        var key=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        var batch=RevisionValue(await ConversionCall(api,"StartConversion",c.Pr,ConversionCommand(c,view,key)),202);
        var groups=batch.GetProperty("groups");
        var first=groups[0];
        Assert.Equal("UNKNOWN",first.GetProperty("state").GetString());
        var id=first.GetProperty("groupId").GetGuid();
        var resume=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=resume.ToString("D");
        JsonElement Request(JsonElement group)=>Element(new {schema=PrIntakeWire.Manual,commandId=resume,
            expectedGroupState=group.GetProperty("state"),expectedGroupRowVersion=group.GetProperty("rowVersion"),reason="核实原准备"});
        RevisionFailure(await ConversionCall(api,"ResumeConversion",id,Request(groups[1])),412,"VERSION_CHANGED");
        var actual=RevisionValue(await ConversionCall(api,"ResumeConversion",id,Request(first)));
        Assert.Equal("BLOCKED",actual.GetProperty("state").GetString());
        Assert.Equal("SUCCEEDED",actual.GetProperty("transportSteps")[0].GetProperty("state").GetString());
        Assert.Equal(1,actual.GetProperty("transportSteps")[0].GetProperty("attempt").GetInt32());
        Assert.Equal(Text(groups[1]),Text(RevisionValue(await ConversionCall(api,"ConversionGroup",groups[1].GetProperty("groupId").GetGuid()))));
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.preparations WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal(Text(actual),Text(RevisionValue(await ConversionCall(api,"ResumeConversion",id,Request(first)))));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_B3_duplicate_approval_then_rfq_takes_only_free_grant_before_binding()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
        var key=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        var start=ConversionCommand(c,view,key);
        var batch=RevisionValue(await api.StartConversion(c.Pr,start,default),201);
        var group=Assert.Single(batch.GetProperty("groups").EnumerateArray());
        var delivered=c.Approval.Registry.Predecessor(c.Approval.Sent.SubmissionId,"1")!;
        RevisionValue(await c.Approval.Receive(delivered));
        await c.Approval.Apply(delivered);
        Assert.Equal(Text(batch),Text(RevisionValue(await api.StartConversion(c.Pr,start,default),201)));
        var grant=c.Search().GetProperty("grantRef").GetProperty("id").GetGuid();
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var rfq=PrOwner(h,peer,c.Approval.Data.Participant);
        await using(var tx=await peer.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            await rfq.RfqLeaf(tx.GetDbTransaction(),c.Pr,grant,1,true,Guid.NewGuid(),default);
            await tx.CommitAsync();
        }
        var resume=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=resume.ToString("D");
        var after=RevisionValue(await api.ResumeConversion(group.GetProperty("groupId").GetGuid(),Element(new {
            schema=PrIntakeWire.Manual,commandId=resume,expectedGroupState=group.GetProperty("state"),
            expectedGroupRowVersion=group.GetProperty("rowVersion"),reason="核对既有来源保护"}),default));
        Assert.Equal("REJECTED_NO_EFFECT",after.GetProperty("state").GetString());
        Assert.Equal("SOURCE_VERSION_CONFLICT",after.GetProperty("errorCode").GetString());
        Assert.Equal(1,await PrCount(h,"claims"));
        Assert.Equal(1,await PrCount(h,"conversion_batches"));
        Assert.Equal(1,await PrCount(h,"application_receipts"));
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.orders WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_C2_foreign_tenant_random_and_unreadable_children_have_the_same_body()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
        var key=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        var result=RevisionValue(await api.StartConversion(c.Pr,ConversionCommand(c,view,key),default),201);
        await using var other=await Seed();
        var foreign=await ConversionController(await ConversionReady(other));
        var id=result.GetProperty("groups")[0].GetProperty("groupId").GetGuid();
        var hidden=Text(RevisionFailure(await foreign.ConversionGroup(Guid.NewGuid(),default),404,"NOT_FOUND"));
        Assert.Equal(hidden,Text(RevisionFailure(await foreign.ConversionGroup(id,default),404,"NOT_FOUND")));
        Assert.Equal(hidden,Text(RevisionFailure(await foreign.ConversionBatch(result.GetProperty("batchId").GetGuid(),default),404,"NOT_FOUND")));
        Assert.Equal(hidden,Text(RevisionFailure(await foreign.Original(key,default,c.Pr),404,"NOT_FOUND")));
        Assert.Equal("no-store",foreign.Response.Headers.CacheControl.ToString());
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_C3_missing_start_not_safe_to_end_until_another_command_consumes_preview()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
        var key=Guid.NewGuid();
        var input=ConversionCommand(c,view,key);
        var first=RevisionValue(await api.Check(c.Pr,key,input,default));
        Assert.False(first.GetProperty("provesNoEffect").GetBoolean());
        Assert.Equal("NOT_OBSERVED",first.GetProperty("outcome").GetString());
        var other=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=other.ToString("D");
        RevisionValue(await api.StartConversion(c.Pr,ConversionCommand(c,view,other),default),201);
        var closed=RevisionValue(await api.Check(c.Pr,key,input,default));
        Assert.True(closed.GetProperty("provesNoEffect").GetBoolean());
        Assert.Equal("PREVIEW_ALREADY_CONSUMED",closed.GetProperty("errorCode").GetString());
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        RevisionFailure(await api.StartConversion(c.Pr,input,default),409,"PREVIEW_ALREADY_CONSUMED");
        Assert.Equal(1,await PrCount(h,"conversion_batches"));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_N01_reapproved_sixty_forty_keep_source_identity_through_real_preparations()
    {
        await using var h=await Seed();
        var fixture=await ConfigurePr(h);
        await EnableMovement(h);
        await EnableConversion(h);
        var draft=await MovementDraft(fixture);
        var before=await ApproveForConversion(h,fixture,PrOf(draft),"1");
        var split=await Move(before.Approval.Owner,before.Version);
        var left=await ApproveForConversion(h,fixture,before.Pr,"2");
        var right=await ApproveForConversion(h,fixture,PrOf(split.GetProperty("headResults")[1]),"1");
        var ids=new HashSet<Guid>();
        foreach(var c in new[]{left,right})
        {
            var api=await ConversionController(c,c.Pr==left.Pr);
            var view=RevisionValue(await api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
            var key=Guid.NewGuid();
            api.Request.Headers["Idempotency-Key"]=key.ToString("D");
            var result=RevisionValue(await api.StartConversion(c.Pr,ConversionCommand(c,view,key),default),201);
            var group=Assert.Single(result.GetProperty("groups").EnumerateArray());
            Assert.True(ids.Add(group.GetProperty("preparationId").GetGuid()));
            var allocation=Assert.Single(group.GetProperty("frozen").GetProperty("value").GetProperty("allocations").EnumerateArray());
            Assert.Equal(c.Pr==left.Pr?"60.00000000":"40.00000000",allocation.GetProperty("quantity").GetString());
            Assert.Equal(c.Pr==left.Pr?"2":"1",result.GetProperty("businessRevision").GetString());
            Assert.True(JsonElement.DeepEquals(c.Search().GetProperty("grantRef"),allocation.GetProperty("grantRef")));
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN",group.GetProperty("errorCode").GetString());
        }
        Assert.Equal(2,ids.Count);
        await before.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_D2_register_retry_and_savepoints_never_disclose_staged_results()
    {
        var retry=new BatchRetry();
        await using var h=await Seed(retry);
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(await c.Issue(),await c.Issue(1,"60天")),default));
        var key=Guid.NewGuid();
        var command=ConversionCommand(c,view,key);
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        await using(var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            await tx.CreateSavepointAsync("first");
            RevisionFailure(await ConversionCall(api,"StartConversion",c.Pr,command),503,"OWNER_PARTICIPANT_UNPROVEN");
            await tx.RollbackToSavepointAsync("first");
            RevisionFailure(await api.Original(key,default,c.Pr),503,"OWNER_PARTICIPANT_UNPROVEN");
            await tx.ReleaseSavepointAsync("first");
            RevisionFailure(await api.Original(key,default,c.Pr),503,"OWNER_PARTICIPANT_UNPROVEN");
            await tx.RollbackAsync();
        }
        retry.Armed=true;
        RevisionValue(await ConversionCall(api,"StartConversion",c.Pr,command),201);
        Assert.Equal(4,retry.Inserts);
        Assert.Equal(1,await PrCount(h,"conversion_batches"));
        Assert.Equal(2,await PrCount(h,"conversion_groups"));
        Assert.Equal(6,await PrCount(h,"conversion_transport"));
        await c.Clean();
    }

    private sealed class BatchRetry:DbCommandInterceptor
    {
        internal int Inserts;
        internal bool Armed;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command,
            CommandEventData eventData,InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            if(Armed && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.pr_conversion_groups") && ++Inserts==2)
                command.CommandText+="; DO $$ BEGIN RAISE EXCEPTION '第二组回滚' USING ERRCODE='40001'; END $$";
            return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_D1_commit_lost_only_original_can_return_the_batch()
    {
        var fault=new PrLostAcknowledgment();
        await using var h=await Seed(fault);
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
        var key=Guid.NewGuid();
        var start=ConversionCommand(c,view,key);
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        fault.Armed=true;
        RevisionFailure(await ConversionCall(api,"StartConversion",c.Pr,start),503,"OPERATIONS_OUTCOME_UNKNOWN");
        var original=RevisionValue(await api.Original(key,default,c.Pr));
        var id=original.GetProperty("result").GetProperty("resource").GetProperty("id").GetGuid();
        var batch=RevisionValue(await ConversionCall(api,"ConversionBatch",id));
        var group=Assert.Single(batch.GetProperty("groups").EnumerateArray());
        Assert.Equal("DRAFT",group.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null,group.GetProperty("preparationId").ValueKind);
        Assert.All(group.GetProperty("transportSteps").EnumerateArray(),s=>Assert.Equal("NOT_SENT",s.GetProperty("state").GetString()));
        Assert.Equal(Text(batch),Text(RevisionValue(await ConversionCall(api,"StartConversion",c.Pr,start),201)));
        Assert.Equal(1,await PrCount(h,"conversion_batches"));
        var next=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=next.ToString("D");
        RevisionFailure(await ConversionCall(api,"StartConversion",c.Pr,ConversionCommand(c,view,next)),409,"PREVIEW_ALREADY_CONSUMED");
        await c.Clean();
    }
}
