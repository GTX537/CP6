using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Po = CP6.Core.Services.Pur.PurchaseOrderCommercialOwner;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static Task<IActionResult> EndUnclaimed(PrSourceController api,JsonElement group,Guid key)
    {
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        return ConversionCall(api,"EndConversion",group.GetProperty("groupId").GetGuid(),Element(new {
            schema=PrIntakeWire.Manual,commandId=key,operation="END_UNCLAIMED",expectedGroupState=group.GetProperty("state"),
            expectedGroupRowVersion=group.GetProperty("rowVersion"),reason="不再使用本组原采购方案"}));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_01_visible_groups_survive_refresh_and_sibling_disclosure_loss()
    {
        await using var h=await Seed();
        var d=await StartDirect(h);
        var first=d.Group(60);
        await AuthorizeDirect(d,first);
        var done=await ContinueDirect(d.Api,first);
        ExpectDirect(done,"SUCCEEDED");
        async Task<JsonElement> Visible()
        {
            var page=RevisionValue(await ConversionCall(d.Api,"ConversionBatches",d.Case.Pr));
            Assert.Equal(d.Case.Pr,page.GetProperty("prId").GetGuid());
            var b=Assert.Single(page.GetProperty("batches").EnumerateArray());
            Assert.Equal(d.Id,b.GetProperty("batchId").GetGuid());
            return b.GetProperty("groups");
        }
        var all=await Visible();
        Assert.Equal(2,all.GetArrayLength());
        Assert.Contains(all.EnumerateArray(),g=>Text(g)==Text(done));
        var second=d.Group(40);
        var selection=second.GetProperty("frozen").GetProperty("value").GetProperty("allocations")[0]
            .GetProperty("commercialBasis").GetProperty("selectionRef").GetProperty("id").GetString();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_po_v1.evidence_readers SET valid_until=clock_timestamp()-interval '1 second'
            WHERE tenant_id={h.Tenant} AND subject={h.User} AND kind='PR_COMMERCIAL_SELECTION' AND source_key={selection}
            """);
        Assert.Equal(Text(done),Text(Assert.Single((await Visible()).EnumerateArray())));
        var missing=Text(RevisionFailure(await ConversionCall(d.Api,"ConversionBatches",Guid.NewGuid()),404,"NOT_FOUND"));
        await h.Db.Sys_MenuActions.Where(x=>x.ActionCode=="commercial.read").ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ActionCode,"hidden"));
        Assert.Equal(missing,Text(RevisionFailure(await ConversionCall(d.Api,"ConversionBatches",d.Case.Pr),404,"NOT_FOUND")));
        Assert.Equal("no-store",d.Api.Response.Headers.CacheControl.ToString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_02_declined_or_missing_authority_end_once_and_fence_late_validation()
    {
        await using var h=await Seed();
        var d=await StartDirect(h);
        await GrantLegacyAuthorityAction(h,"pur-po","command.fence");
        var first=d.Group(60);
        var prep=first.GetProperty("preparationId").GetGuid();
        var raw=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_po_v1.preparations WHERE tenant_id={h.Tenant} AND id={prep} AND generation=1
            """).SingleAsync();
        await IssueExternal(h,new("PO_PREPARATION_RESOLUTION",prep.ToString("D"),"1"),
            new Po.PreparationResolution(prep,RfqCommercialWire.Hash(raw),new("PO_AUTHORIZED_BUNDLE",Guid.NewGuid().ToString("D"),"1"),false));
        var blocked=await ContinueDirect(d.Api,first);
        Assert.Equal("PO_SOURCE_AUTHORIZATION_REQUIRED",blocked.GetProperty("errorCode").GetString());
        var key=Guid.NewGuid();
        var ended=RevisionValue(await EndUnclaimed(d.Api,blocked,key));
        ExpectDirect(ended,"REJECTED_NO_EFFECT");
        Assert.Equal(Text(ended),Text(RevisionValue(await EndUnclaimed(d.Api,blocked,key))));
        var step=first.GetProperty("transportSteps")[1];
        var original=await d.Orders.Original(step.GetProperty("transportCommandKey").GetGuid(),default);
        Assert.Equal("CANCELLED_NO_EFFECT",RfqCommercialWire.Parse<JsonElement>(original.Body).GetProperty("outcome").GetString());
        var second=d.Group(40);
        ExpectDirect(RevisionValue(await EndUnclaimed(d.Api,second,Guid.NewGuid())),"REJECTED_NO_EFFECT");
        Assert.Equal(0,await ActiveConversions(h));
        await d.Case.Clean();
    }

    private static Task<int> ActiveConversions(Harness h)=>h.Db.Database.SqlQuery<int>($"""
        SELECT count(*)::integer AS "Value" FROM cp6_main_owner_v1.pr_conversion_allocations WHERE tenant_id={h.Tenant} AND active
        """).SingleAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_03_validation_and_order_disconnect_retry_exact_original_only()
    {
        var validation=new LoseOrderBeforeCommit("INSERT INTO cp6_po_v1.preparations");
        var order=new LoseOrderBeforeCommit();
        await using var h=await Seed(validation,order);
        var d=await StartDirect(h);
        var first=d.Group(60);
        await AuthorizeDirect(d,first);
        validation.Armed=true;
        var lost=await ContinueDirect(d.Api,first);
        ExpectDirect(lost,"UNKNOWN");
        order.Armed=true;
        var claimed=await ContinueDirect(d.Api,lost);
        ExpectDirect(claimed,"UNKNOWN");
        Assert.Equal("VALUE",claimed.GetProperty("claimBundleRef").GetProperty("kind").GetString());
        Assert.Equal(1,await PrCount(h,"claims"));
        var done=await ContinueDirect(d.Api,claimed);
        ExpectDirect(done,"SUCCEEDED");
        for(var i=0;i<3;i++) Assert.Equal(first.GetProperty("transportSteps")[i].GetProperty("transportCommandKey").GetGuid(),
            done.GetProperty("transportSteps")[i].GetProperty("transportCommandKey").GetGuid());
        Assert.Equal(1,await PrCount(h,"claims"));
        Assert.Equal(1,await PrCount(h,"conversion_inbox"));
        Assert.Equal(Text(d.Group(40)),Text((await d.Read()).GetProperty("groups").EnumerateArray()
            .Single(g=>g.GetProperty("state").GetString()=="BLOCKED")));
    }

    private static async Task<(ConversionCase Case,PrSourceController Api,Po Orders)> TransferDirect(DirectCase d)
    {
        var h=d.H;
        var actor=Guid.NewGuid();
        h.Db.Sys_Users.Add(new(){ Id=actor,UserName="pr-replacement",RoleId=72 });
        foreach(var name in new[]{"pur-pr","pur-po"})
            if(!await h.Db.Sys_RoleDataScopes.AnyAsync(s=>s.RoleId==72 && s.ResourceKey==name))
                h.Db.Sys_RoleDataScopes.Add(new(){RoleId=72,ResourceKey=name,ScopeType=5});
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_access
              SELECT tenant_id,{actor},legal,site,policy_id,revision,requester,department,business_date,valid_until,true,true,true
              FROM cp6_main_owner_v1.pr_access WHERE tenant_id={h.Tenant} AND subject={h.User};
            INSERT INTO cp6_po_v1.site_access VALUES({h.Tenant},{actor},{UseLegal},'BPA','REAL',clock_timestamp()+interval '1 hour',NULL);
            INSERT INTO cp6_po_v1.evidence_readers SELECT tenant_id,site,kind,source_key,{actor},valid_until
              FROM cp6_po_v1.evidence_readers WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        var other=h with { User=actor,Http=new DefaultHttpContext {User=CurrentPermissionContextTests.Principal(actor,h.Tenant)} };
        var owner=PrOwner(other,h.Db,d.Case.Approval.Data.Participant,d.Masters.Protection,approval:d.Case.Approval.Registry);
        var c=d.Case with { H=other,Approval=d.Case.Approval with { Owner=owner } };
        var (api,po)=DirectController(c,d.Masters);
        return (c,api,po);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_04_successor_finishes_original_buyer_and_records_actual_actor()
    {
        await using var h=await Seed();
        var d=await StartDirect(h);
        var group=d.Group(60);
        var bundle=await AuthorizeDirect(d,group);
        var other=await TransferDirect(d);
        var current=RevisionValue(await other.Api.ConversionGroup(group.GetProperty("groupId").GetGuid(),default));
        Assert.Equal(Text(group),Text(current));
        var done=await ContinueDirect(other.Api,current);
        ExpectDirect(done,"SUCCEEDED");
        Assert.Equal(h.User,bundle.Buyer);
        var command=done.GetProperty("transportSteps")[2].GetProperty("transportCommandKey").GetGuid();
        Assert.Equal(other.Case.H.User,await h.Db.Database.SqlQuery<Guid>($"""
            SELECT actor AS "Value" FROM cp6_po_v1.commands WHERE tenant_id={h.Tenant} AND key={command}
            """).SingleAsync());
        Assert.Equal(1,await PrCount(h,"claims"));
        Assert.Equal(1,await PrCount(h,"conversion_inbox"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_05_bound_rolled_back_claim_can_end_without_reauthorizing()
    {
        var fault=new AbortClaim();
        await using var h=await Seed(fault);
        var d=await StartDirect(h,true);
        var g=d.Group(100);
        await AuthorizeDirect(d,g);
        var bound=await ContinueDirect(d.Api,g);
        Assert.Equal("BOUND",bound.GetProperty("identityBindingState").GetString());
        await d.Case.Clean();
        RevisionFailure(await EndUnclaimed(d.Api,bound,Guid.NewGuid()),404,"NOT_FOUND");
        await GrantLegacyAuthorityAction(h,"pur-po","command.fence");
        var ended=RevisionValue(await EndUnclaimed(d.Api,bound,Guid.NewGuid()));
        ExpectDirect(ended,"REJECTED_NO_EFFECT");
        Assert.Equal(Text(bound.GetProperty("frozen")),Text(ended.GetProperty("frozen")));
        Assert.Equal(0,await ActiveConversions(h));
        ExpectDirect(await ContinueDirect(d.Api,ended),"REJECTED_NO_EFFECT");
        await d.Case.Clean();
    }

    private sealed class BreakDirectSend:DbCommandInterceptor
    {
        internal string? Sql;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData data,InterceptionResult<int> result,CancellationToken ct=default)
        {
            if(Sql!=null && command.CommandText.Contains(Sql))
            {
                Sql=null;
                throw new OperationCanceledException("模拟运输中断，提交前取消。");
            }
            return base.NonQueryExecutingAsync(command,data,result,ct);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_06_cancelled_preparation_sent_can_resume_same_command()
    {
        var loss=new BreakDirectSend();
        await using var h=await Seed(loss);
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
        var key=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        loss.Sql="INSERT INTO cp6_po_v1.preparations";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>api.StartConversion(c.Pr,ConversionCommand(c,view,key),default));
        var saved=RevisionValue(await api.Original(key,default,c.Pr)).GetProperty("result");
        var batch=RevisionValue(await api.ConversionBatch(saved.GetProperty("resource").GetProperty("id").GetGuid(),default));
        var sent=batch.GetProperty("groups")[0];
        var old=sent.GetProperty("transportSteps")[0];
        Assert.Equal("SENT",old.GetProperty("state").GetString());
        var recovered=await ContinueDirect(api,sent);
        ExpectDirect(recovered,"BLOCKED");
        var step=recovered.GetProperty("transportSteps")[0];
        Assert.Equal("SUCCEEDED",step.GetProperty("state").GetString());
        Assert.Equal(old.GetProperty("transportCommandKey").GetGuid(),step.GetProperty("transportCommandKey").GetGuid());
        Assert.Equal(old.GetProperty("requestHash").GetString(),step.GetProperty("requestHash").GetString());
        await c.Clean();
    }

    private static async Task IssueDirectStops(Harness h,JsonElement pending,Guid grant)
    {
        var group=pending.GetProperty("groupId").GetGuid();
        var preparation=pending.GetProperty("preparationId").GetGuid();
        var step=pending.GetProperty("transportSteps")[2];
        var proof=new { groupId=group,preparationId=preparation,creationKey=pending.GetProperty("creationKey"),
            manifestHash=pending.GetProperty("frozen").GetProperty("value").GetProperty("manifestHash"),generation="1",
            transportCommandKey=step.GetProperty("transportCommandKey"),requestHash=step.GetProperty("requestHash"),
            grantIds=new[]{grant},coveredPaths=new[]{$"/api/pur/po/v1/preparations/{preparation:D}/create-order"},
            terminal="CANCELLED_NO_EFFECT",validThrough=DateTimeOffset.UtcNow.AddHours(1) };
        foreach(var owner in new[]{"PR_DIRECT_REVOKE","PO_DIRECT_REVOKE"})
            await IssueExternal(h,new(owner,group.ToString("D"),"1"),proof);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_07_expired_source_successor_stops_only_with_both_proofs()
    {
        var loss=new LoseOrderBeforeCommit();
        await using var h=await Seed(loss);
        var d=await StartDirect(h);
        var group=d.Group(60);
        var bundle=await AuthorizeDirect(d,group);
        loss.Armed=true;
        var pending=await ContinueDirect(d.Api,group);
        ExpectDirect(pending,"UNKNOWN");
        var grant=bundle.Lines.Single().Grants.Single().GrantId;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='BLOCKED' WHERE tenant_id={h.Tenant}
            """);
        await GrantLegacyAuthorityAction(h,"pur-po","creation.revoke");
        await IssueDirectStops(h,pending,grant);
        var other=await TransferDirect(d);
        var ended=await ContinueDirect(other.Api,pending);
        ExpectDirect(ended,"REJECTED_NO_EFFECT");
        Assert.Equal("FREE",await h.Db.Database.SqlQuery<string>($"""
            SELECT state AS "Value" FROM cp6_main_owner_v1.pr_shares WHERE tenant_id={h.Tenant} AND grant_id={grant}
            """).SingleAsync());
        Assert.Equal(h.User,await h.Db.Database.SqlQuery<Guid>($"""
            SELECT subject AS "Value" FROM cp6_main_owner_v1.pr_claims WHERE tenant_id={h.Tenant} AND grant_id={grant}
            """).SingleAsync());
        Assert.Equal(1,await ActiveConversions(h));
        Assert.Equal(0,await PrCount(h,"conversion_inbox"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_08_successor_recovers_committed_order_without_resending()
    {
        var loss=new PrLostAcknowledgment();
        var fault=new DirectFault(loss);
        await using var h=await Seed(loss,fault);
        var d=await StartDirect(h);
        var group=d.Group(60);
        await AuthorizeDirect(d,group);
        fault.On="INSERT INTO cp6_po_v1.orders";
        var lost=await ContinueDirect(d.Api,group);
        ExpectDirect(lost,"UNKNOWN");
        var other=await TransferDirect(d);
        var success=await ContinueDirect(other.Api,lost);
        ExpectDirect(success,"SUCCEEDED");
        Assert.Equal(1,success.GetProperty("transportSteps")[2].GetProperty("attempt").GetInt32());
        Assert.Equal(1,await PrCount(h,"conversion_inbox"));
        Assert.Equal(1,await PrCount(h,"claims"));
        await GrantLegacyAuthorityAction(h,"pur-po","command.fence");
        RevisionFailure(await EndUnclaimed(other.Api,success,Guid.NewGuid()),409,"GROUP_EFFECT_NOT_EXCLUDED");
    }

    // 只在 PR 的 SENT 版本真实提交后切断调用。PO 尚未收到本次运输请求。
    private sealed class CutDispatch:DbTransactionInterceptor
    {
        internal string? Step;
        internal bool Armed;
        public override Task TransactionCommittedAsync(DbTransaction transaction,TransactionEndEventData data,CancellationToken ct=default)
        {
            if(!Armed) return Task.CompletedTask;
            Armed=false;
            Step=null;
            throw new OperationCanceledException("原运输意图已提交，尚未交给采购单服务。");
        }
    }

    private sealed class CaptureDispatch(CutDispatch cut):DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData data,
            InterceptionResult<int> result,CancellationToken ct=default)
        {
            if(cut.Step!=null && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.pr_conversion_versions"))
                cut.Armed=command.Parameters.Cast<DbParameter>().Select(p=>p.Value).OfType<byte[]>().Any(raw=>
                    JsonSerializer.Deserialize<JsonElement>(raw).TryGetProperty("steps",out var steps) &&
                        steps.EnumerateArray().Any(s=>s.GetProperty("step").GetString()==cut.Step && s.GetProperty("state").GetString()=="SENT"));
            return base.NonQueryExecutingAsync(command,data,result,ct);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_09_no_arrival_at_each_step_reuses_all_transport_keys()
    {
        var cut=new CutDispatch{Step="PREPARATION"};
        await using var h=await Seed(cut,new CaptureDispatch(cut));
        var d=await StartDirect(h,true,pending:true);
        var first=d.Group(100);
        ExpectDirect(first,"REGISTERING");
        var draft=await ContinueDirect(d.Api,first);
        ExpectDirect(draft,"BLOCKED");
        var basis=await AuthorizeDirect(d,draft);
        cut.Step="VALIDATE";
        var validation=await ContinueDirect(d.Api,draft);
        ExpectDirect(validation,"VALIDATING");
        cut.Step="CREATE_ORDER";
        var order=await ContinueDirect(d.Api,validation);
        ExpectDirect(order,"EXECUTING");
        Assert.Equal(2,await PrCount(h,"claims"));
        Assert.Equal(0,await PrCount(h,"conversion_inbox"));
        var completed=await ContinueDirect(d.Api,order);
        ExpectDirect(completed,"SUCCEEDED");
        Assert.Equal(basis.CreationKey,completed.GetProperty("creationKey").GetGuid());
        foreach(var (index,prior) in new[]{(0,first),(1,validation),(2,order)})
        {
            var sent=prior.GetProperty("transportSteps")[index];
            var final=completed.GetProperty("transportSteps")[index];
            Assert.Equal("SENT",sent.GetProperty("state").GetString());
            Assert.Equal(sent.GetProperty("transportCommandKey").GetGuid(),final.GetProperty("transportCommandKey").GetGuid());
            Assert.Equal(sent.GetProperty("requestHash").GetString(),final.GetProperty("requestHash").GetString());
            Assert.Equal(sent.GetProperty("attempt").GetInt32()+1,final.GetProperty("attempt").GetInt32());
        }
        Assert.Equal(2,await PrCount(h,"claims"));
        Assert.Equal(1,await PrCount(h,"conversion_inbox"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_10_cancelled_validation_and_create_preserve_claim_until_authorized_takeover()
    {
        var fault=new BreakDirectSend();
        await using var h=await Seed(fault);
        var d=await StartDirect(h,true);
        var draft=d.Group(100);
        await AuthorizeDirect(d,draft);
        fault.Sql="INSERT INTO cp6_po_v1.preparations";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>ContinueDirect(d.Api,draft));
        var validation=(await d.Read()).GetProperty("groups")[0];
        ExpectDirect(validation,"VALIDATING");
        fault.Sql="INSERT INTO cp6_po_v1.orders";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>ContinueDirect(d.Api,validation));
        var order=(await d.Read()).GetProperty("groups")[0];
        ExpectDirect(order,"EXECUTING");
        var other=await TransferDirect(d);
        await GrantLegacyAuthorityAction(h,"pur-po","command.fence");
        RevisionFailure(await EndUnclaimed(other.Api,order,Guid.NewGuid()),409,"GROUP_EFFECT_NOT_EXCLUDED");
        Assert.Equal(2,await ActiveConversions(h));
        ExpectDirect(await ContinueDirect(other.Api,order),"SUCCEEDED");
        Assert.Equal(2,await PrCount(h,"claims"));
        Assert.Equal(1,await PrCount(h,"conversion_inbox"));
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.pr_claims WHERE tenant_id={h.Tenant} AND subject={h.User}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_11_expired_bound_bundle_only_allows_unclaimed_closure()
    {
        var fault=new AbortClaim();
        await using var h=await Seed(fault);
        var d=await StartDirect(h,true);
        var draft=d.Group(100);
        var expiry=DateTimeOffset.UtcNow.AddMinutes(4);
        await AuthorizeDirect(d,draft,b=>b with {ValidUntil=expiry});
        var bound=await ContinueDirect(d.Api,draft);
        Assert.Equal("BOUND",bound.GetProperty("identityBindingState").GetString());
        var (api,_)=DirectController(d.Case,d.Masters,new MovementClock(expiry.AddSeconds(1)));
        var rejected=await ContinueDirect(api,bound);
        Assert.Equal("PO_AUTHORIZATION_NOT_CURRENT",rejected.GetProperty("errorCode").GetString());
        await GrantLegacyAuthorityAction(h,"pur-po","command.fence");
        ExpectDirect(RevisionValue(await EndUnclaimed(api,rejected,Guid.NewGuid())),"REJECTED_NO_EFFECT");
        Assert.Equal(0,await ActiveConversions(h));
        await d.Case.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_12_same_key_two_connections_replay_and_late_validation_fenced()
    {
        await using var h=await Seed();
        var d=await StartDirect(h);
        var g=d.Group(60);
        await GrantLegacyAuthorityAction(h,"pur-po","command.fence");
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var c=d.Case;
        var owner=PrOwner(h,peer,c.Approval.Data.Participant,d.Masters.Protection);
        var other=DirectController(c with {H=h with {Db=peer},Approval=c.Approval with {Owner=owner}},d.Masters);
        var key=Guid.NewGuid();
        var both=await Task.WhenAll(EndUnclaimed(d.Api,g,key),EndUnclaimed(other.Api,g,key));
        var closed=RevisionValue(both[0]);
        ExpectDirect(closed,"REJECTED_NO_EFFECT");
        Assert.Equal(Text(closed),Text(RevisionValue(both[1])));
        await AuthorizeDirect(d,g);
        var preparation=g.GetProperty("preparationId").GetGuid();
        var step=g.GetProperty("transportSteps")[1];
        var source=Element(await d.Orders.Preparation(preparation,default));
        var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>other.Orders.Write("preparation.validate",preparation,
            $"/api/pur/po/v1/preparations/{preparation:D}/validate",step.GetProperty("transportCommandKey").GetGuid(),
            Po.Canonical(new {expectedVersion=source.GetProperty("version")}),default));
        Assert.Equal("PO_COMMAND_FENCED",error.Message);
        Assert.Equal(1,await ActiveConversions(h));
        await d.Case.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_13_handover_requires_current_po_scope_and_order_disclosure_per_group()
    {
        await using var h=await Seed();
        var d=await StartDirect(h);
        var first=d.Group(60);
        await AuthorizeDirect(d,first);
        var success=await ContinueDirect(d.Api,first);
        ExpectDirect(success,"SUCCEEDED");
        var other=await TransferDirect(d);
        var group=first.GetProperty("groupId").GetGuid();
        async Task<JsonElement> Entries()=>RevisionValue(await ConversionCall(other.Api,"ConversionBatches",d.Case.Pr)).GetProperty("batches");
        var missing=Text(RevisionFailure(await other.Api.ConversionGroup(Guid.NewGuid(),default),404,"NOT_FOUND"));
        Assert.Equal(2,(await Entries())[0].GetProperty("groups").GetArrayLength());
        var scope=h.Db.Sys_RoleDataScopes.Where(s=>s.RoleId==72 && s.ResourceKey=="pur-po");
        Assert.Equal(1,await scope.ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ScopeType,1)));
        Assert.Empty((await Entries()).EnumerateArray());
        Assert.Equal(missing,Text(RevisionFailure(await other.Api.ConversionGroup(group,default),404,"NOT_FOUND")));
        Assert.Equal(1,await scope.ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ScopeType,5)));
        await h.Db.Sys_MenuActions.Where(x=>x.ActionCode=="convert.recover").ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ActionCode,"paused.recover"));
        var second=d.Group(40);
        var id=Guid.NewGuid();
        other.Api.Request.Headers["Idempotency-Key"]=id.ToString("D");
        RevisionFailure(await other.Api.ResumeConversion(second.GetProperty("groupId").GetGuid(),Element(new {
            schema=PrIntakeWire.Manual,commandId=id,expectedGroupState=second.GetProperty("state"),
            expectedGroupRowVersion=second.GetProperty("rowVersion"),reason="撤销续办权限后不再推进"}),default),404,"NOT_FOUND");
        Assert.Equal(2,(await Entries())[0].GetProperty("groups").GetArrayLength());
        // 撤销技术证明引用的签发方原件读权，直接采购单也必须因此不可读。
        Assert.Equal(1,await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_po_v1.evidence_readers SET valid_until=clock_timestamp()-interval '1 second'
              WHERE tenant_id={h.Tenant} AND subject={other.Case.H.User} AND kind='SIMULATED_PLM'
            """));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>other.Orders.Order(success.GetProperty("poId").GetGuid(),default));
        Assert.Equal(missing,Text(RevisionFailure(await other.Api.ConversionGroup(group,default),404,"NOT_FOUND")));
        Assert.Equal(Text(second),Text(Assert.Single((await Entries())[0].GetProperty("groups").EnumerateArray())));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_14_po_colleague_fence_recoverable_only_through_original_group()
    {
        await using var h=await Seed();
        var d=await StartDirect(h);
        var g=d.Group(60);
        var command=g.GetProperty("transportSteps")[1];
        var key=command.GetProperty("transportCommandKey").GetGuid();
        var preparation=g.GetProperty("preparationId").GetGuid();
        await GrantLegacyAuthorityAction(h,"pur-po","command.fence");
        var other=await TransferDirect(d);
        var reply=await other.Orders.Fence(key,Guid.NewGuid(),Po.Canonical(new {originalMethod="POST",
            originalPath=$"/api/pur/po/v1/preparations/{preparation:D}/validate",originalRequestHash=command.GetProperty("requestHash")}),default);
        Assert.Equal("CANCELLED_NO_EFFECT",RfqCommercialWire.Parse<JsonElement>(reply.Body).GetProperty("outcome").GetString());
        var hidden=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>d.Orders.Original(key,default));
        Assert.Equal("PO_NOT_FOUND",hidden.Message);
        var closed=await ContinueDirect(d.Api,g);
        ExpectDirect(closed,"REJECTED_NO_EFFECT");
        Assert.Equal(1,await ActiveConversions(h));
        await d.Case.Clean();
    }

    private sealed class OnBatchRegistration(BindingCommit commit):DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData data,
            InterceptionResult<int> result,CancellationToken ct=default)
        {
            if(command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.pr_conversion_batches")) commit.Binding=true;
            return base.NonQueryExecutingAsync(command,data,result,ct);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_R2_15_late_start_never_resends_a_group_already_taken_over()
    {
        var commit=new BindingCommit();
        await using var h=await Seed(commit,new OnBatchRegistration(commit));
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        var view=RevisionValue(await api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var other=await ConversionController(c with {H=h with {Db=peer},Approval=c.Approval with {
            Owner=PrOwner(h,peer,c.Approval.Data.Participant)}},false);
        JsonElement taken=default;
        commit.After=async()=>
        {
            var page=RevisionValue(await ConversionCall(other,"ConversionBatches",c.Pr));
            taken=await ContinueDirect(other,page.GetProperty("batches")[0].GetProperty("groups")[0]);
        };
        var id=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=id.ToString("D");
        var actual=RevisionValue(await api.StartConversion(c.Pr,ConversionCommand(c,view,id),default),201).GetProperty("groups")[0];
        Assert.Null(commit.After);
        ExpectDirect(taken,"BLOCKED");
        Assert.Equal(1,taken.GetProperty("transportSteps")[1].GetProperty("attempt").GetInt32());
        Assert.Equal(1,actual.GetProperty("transportSteps")[1].GetProperty("attempt").GetInt32());
        Assert.Equal(Text(taken),Text(actual));
        await c.Clean();
    }
}
