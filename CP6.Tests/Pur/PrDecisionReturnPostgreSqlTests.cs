using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Pur;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<JsonElement> ReplaceEstimate(Harness h)
    {
        var next=Element(new { kind="KNOWN",amount="1.3500",currencyCode="CNY",priceUom="EA",
            basisRef=new PrNativeRef("SIMULATED","采购估价","2"),asOf="2026-12-01T10:00:00.000Z" });
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='STALE' WHERE tenant_id={h.Tenant};
            INSERT INTO cp6_main_owner_v1.pr_manual_options
            SELECT tenant_id,policy_id,policy_revision,{Guid.NewGuid()},item,uom,purpose,technical,CAST({Text(next)} AS jsonb),NULL,NULL
            FROM cp6_main_owner_v1.pr_manual_options WHERE tenant_id={h.Tenant}
            """);
        return next;
    }

    private static async Task<ApprovalSubmitCommandV2> ResubmitAfterReturn(DecisionCase x,JsonElement? estimate=null)
    {
        var draft=RevisionValue(await x.Api.Revision(x.Pr,"1",default));
        object[] changes=estimate is { } current
            ? draft.GetProperty("lines").EnumerateArray().Select(line=>Metadata(line,current)).ToArray()
            : [];
        await ReviseFrom(x.Owner,x.Pr,draft,"核实后修订",changes);
        var id=Guid.NewGuid();
        var api=RevisionController(x.Owner,id);
        var context=RevisionValue(await api.ApprovalContext(x.Pr,default));
        var next=RevisionValue(await api.Submit(x.Pr,SubmitBody(id,context),default),202);
        var sent=ApprovalSubmissionWireV2.Parse(await x.Owner.Submission(x.Pr,next.GetProperty("submissionId").GetGuid(),default)).Value;
        Assert.Equal("2",sent.RoundId);
        Assert.Equal("2",sent.Subject.BusinessRevision);
        Assert.Equal(x.Sent.SubmissionId,sent.ReplacesSubmissionId);
        Assert.NotEqual(x.Sent.SubmissionId,sent.SubmissionId);
        Assert.Equal(ApprovalCanonicalV2.Bytes(x.Sent),await x.Owner.Submission(x.Pr,x.Sent.SubmissionId,default));
        return sent;
    }

    private static Task<int> RegisterV2Option(DecisionCase x,string unit) =>
        x.Data.H.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_manual_options
            SELECT tenant_id,policy_id,'v2',{Guid.NewGuid()},item,{unit},purpose,technical,estimate,supplier,finance_context
            FROM cp6_main_owner_v1.pr_manual_options
            WHERE tenant_id={x.Data.H.Tenant} AND policy_id={x.Data.Policy} AND policy_revision='v1'
            """);

    [CurrentPermissionPostgresFact]
    public Task WP07_02x_unit_change_blocks_approval_until_void_and_resubmission() => UpgradeDuringApproval("BOX");
    [CurrentPermissionPostgresFact]
    public Task WP07_02x_version_only_change_also_requires_new_round() => UpgradeDuringApproval("EA");

    private async Task UpgradeDuringApproval(string unit)
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        var applier=await OtherBuyer(h,x,false);
        var eventId=ApprovalDecisionWireV2.Parse(raw).Value.EventId;
        Assert.Equal(1,await RegisterV2Option(x,unit));
        Assert.Equal(1,await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET revision='v2'
            WHERE tenant_id={h.Tenant} AND subject={x.Sent.StarterId} AND policy_id={x.Data.Policy}
            """));
        var blocked=await applier.ApplyDecision(eventId,default);
        Assert.Equal("BLOCKED",blocked.GetProperty("application").GetString());
        Assert.Equal("POLICY_CHANGED",blocked.GetProperty("outcomeCode").GetString());
        Assert.True(JsonElement.DeepEquals(blocked,await applier.ApplyDecision(eventId,default)));
        Assert.Equal(1,await PrCount(h,"application_receipts"));
        var current=RevisionValue(await x.Api.Validation(x.Pr,default));
        Assert.Equal("SUBMITTED",current.GetProperty("documentState").GetString());
        Assert.Equal(x.Sent.BusinessSubmittedRowVersion,current.GetProperty("rowVersion").GetString());
        Assert.Equal(x.Sent.Subject.BusinessRevision,current.GetProperty("businessRevision").GetString());
        Assert.Equal(0,await PrCount(h,"claims"));
        var result=RevisionValue(await VoidRound(x.Api,x.Pr,VoidBody(Guid.NewGuid(),blocked),x.Tag),201);
        Assert.Equal("PR_ROUND_VOIDED",result.GetProperty("effect").GetString());
        if (unit=="BOX")
        {
            // 原单位不符合新版。作废不会豁免修订校验，补登记可用单位后才能再送。
            Assert.Contains("SOURCE_POLICY_MISMATCH",RevisionValue(await x.Api.Validation(x.Pr,default)).GetRawText());
            Assert.Equal(1,await RegisterV2Option(x,"EA"));
        }
        var next=await ResubmitAfterReturn(x);
        Assert.Contains(new ApprovalRefV2("Main Procurement Policy",x.Data.Policy.ToString("D"),"v2"),next.Snapshot.ImmutableEvidenceRefs);
        Assert.Equal("ROUND_VOIDED",(await applier.ApplyDecision(eventId,default)).GetProperty("outcomeCode").GetString());
        Assert.Equal("SUBMITTED",(await x.View()).GetProperty("application").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02x_missing_policy_cannot_fall_back_to_another_site_or_applier()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        var applier=await OtherBuyer(h,x,false);
        // 送审人在另一基地、应用人在本基地仍有原政策，均不能证明本轮的现行版本。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_access
            SELECT tenant_id,subject,legal,'OTHER',policy_id,revision,requester,department,business_date,valid_until,can_read,can_draft,can_claim
            FROM cp6_main_owner_v1.pr_access WHERE tenant_id={h.Tenant} AND subject={h.User};
            UPDATE cp6_main_owner_v1.pr_access SET policy_id={Guid.NewGuid()}
            WHERE tenant_id={h.Tenant} AND subject={h.User} AND site='BPA';
            UPDATE cp6_main_owner_v1.pr_access SET policy_id={x.Data.Policy},revision='v1'
            WHERE tenant_id={h.Tenant} AND subject={x.Registry.ApplicationUser}
            """);
        var blocked=await applier.ApplyDecision(ApprovalDecisionWireV2.Parse(raw).Value.EventId,default);
        Assert.Equal("BLOCKED",blocked.GetProperty("application").GetString());
        Assert.Equal("SOURCE_VERIFICATION_RESTRICTED",blocked.GetProperty("outcomeCode").GetString());
        Assert.Equal("VOID_ROUND",Assert.Single((await x.View()).GetProperty("actions").EnumerateArray()).GetString());
        RevisionValue(await VoidRound(x.Api,x.Pr,VoidBody(Guid.NewGuid(),blocked),x.Tag),201);
        Assert.Equal("DRAFT",RevisionValue(await x.Api.Validation(x.Pr,default)).GetProperty("documentState").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02x_empty_current_version_blocks_approval()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET revision=' ' WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        var blocked=await x.Apply(raw);
        Assert.Equal("BLOCKED",blocked.GetProperty("application").GetString());
        Assert.Equal("SOURCE_VERIFICATION_RESTRICTED",blocked.GetProperty("outcomeCode").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02x_unselected_new_options_do_not_change_current_policy()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        Assert.Equal(1,await RegisterV2Option(x,"BOX"));
        var applier=await OtherBuyer(h,x,false);
        var receipt=await applier.ApplyDecision(ApprovalDecisionWireV2.Parse(raw).Value.EventId,default);
        Assert.Equal("APPLIED",receipt.GetProperty("application").GetString());
        Assert.Equal("APPROVED",receipt.GetProperty("outcomeCode").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02x_rejection_still_returns_after_procurement_policy_upgrade()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue("REJECTED");
        RevisionValue(await x.Receive(raw));
        Assert.Equal(1,await RegisterV2Option(x,"BOX"));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET revision='v2' WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        var receipt=await x.Apply(raw);
        Assert.Equal("APPLIED",receipt.GetProperty("application").GetString());
        Assert.Equal("REJECTED",RevisionValue(await x.Api.Validation(x.Pr,default)).GetProperty("documentState").GetString());
    }

    [CurrentPermissionPostgresFact]
    public Task WP07_02w_rejection_after_estimate_change() => ReturnRejection("estimate");
    [CurrentPermissionPostgresFact]
    public Task WP07_02w_rejection_after_policy_upgrade() => ReturnRejection("policy");
    [CurrentPermissionPostgresFact]
    public Task WP07_02w_rejection_unresolved_notice_and_nonindependent_handler() => ReturnRejection("notice");

    private async Task ReturnRejection(string cause)
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var handler=cause=="notice" ? h.User : x.Eligibility.Reviewer;
        var raw=x.Registry.Issue(x.Sent,handler,"REJECTED");
        RevisionValue(await x.Receive(raw));
        JsonElement? estimate=cause=="estimate" ? await ReplaceEstimate(h) : null;
        if (cause=="policy") x.Registry.PolicyVersion="rev-2";
        if (cause=="notice") x.Registry.Impact=new(new("PLM","待实施","1"),null,null);
        var checks=x.Registry.Assessments;
        var receipt=await x.Apply(raw);
        Assert.Equal("APPLIED",receipt.GetProperty("application").GetString());
        Assert.Equal(checks,x.Registry.Assessments);
        Assert.Equal(handler,receipt.GetProperty("actionActorId").GetGuid());
        Assert.Equal(cause=="notice" ? "REJECTED_NOT_INDEPENDENT" : "REJECTED",receipt.GetProperty("outcomeCode").GetString());
        var audit=await h.Db.Database.SqlQuery<string>($"""
            SELECT audit_json::text AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND operation_id={receipt.GetProperty("receiptId").GetGuid()}
            """).SingleAsync();
        var record=JsonSerializer.Deserialize<JsonElement>(audit);
        Assert.Equal(handler,record.GetProperty("TerminalActor").GetProperty("actualHandlerId").GetGuid());
        Assert.Equal(cause=="notice",record.GetProperty("nonIndependent").GetBoolean());
        Assert.Equal("REJECTED",(await x.View()).GetProperty("application").GetString());
        x.Registry.Impact=null;
        await ResubmitAfterReturn(x,estimate);
        Assert.True(JsonElement.DeepEquals(receipt,await x.Apply(raw)));
    }

    private static byte[] ExceptionalApproval(DecisionCase x,string kind)
    {
        var original=x.Issue();
        var e=ApprovalDecisionWireV2.Parse(original).Value;
        if (kind=="timeout")
            return x.Registry.Sign(e with { DecisionMode="SYSTEM_POLICY",SatisfiedRequirementIds=[],
                TerminalActor=Element(new { kind="SYSTEM_EXECUTION",serviceId="OA",executionId=Guid.NewGuid(),
                    trigger="TIMEOUT",executionAuthorizationRef=e.ResultRef,policyRef=e.Policy.Ref,occurredAt=Now(e.DecidedAt) }) });
        if (kind!="proxy") return original;
        var actor=JsonNode.Parse(e.TerminalActor.GetRawText())!.AsObject();
        actor["actualHandlerId"]=Guid.NewGuid();
        actor["onBehalfOfId"]=x.Eligibility.Reviewer;
        actor["grantId"]=Guid.NewGuid();
        actor["grantRevision"]="1";
        return x.Registry.Sign(e with { TerminalActor=Element(actor) });
    }

    private static JsonElement VoidBody(Guid commandId,JsonElement receipt,string reason="重新核实申请") =>
        Element(new { commandId,reason,blockedReceiptId=receipt.GetProperty("receiptId") });
    private static Task<IActionResult> VoidRound(PrSourceController api,Guid pr,JsonElement input,string tag)
    {
        api.Request.Headers.IfMatch=tag;
        api.Request.Headers["Idempotency-Key"]=input.GetProperty("commandId").GetString();
        return api.VoidRound(pr,input,default);
    }

    [CurrentPermissionPostgresFact]
    public Task WP07_02w_void_upgraded_policy() => VoidBlocked("policy","POLICY_CHANGED");
    [CurrentPermissionPostgresFact]
    public Task WP07_02w_void_renewed_estimate() => VoidBlocked("estimate","ESTIMATE_STALE");
    [CurrentPermissionPostgresFact]
    public Task WP07_02w_void_proxy_approval() => VoidBlocked("proxy","APPROVER_AUTHORITY_CHANGED");
    [CurrentPermissionPostgresFact]
    public Task WP07_02w_void_timeout_approval() => VoidBlocked("timeout","INDEPENDENT_APPROVER_REQUIRED");

    private async Task VoidBlocked(string cause,string expected)
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=ExceptionalApproval(x,cause);
        var stream=RevisionValue(await x.Receive(raw)).GetProperty("receiptStreamId").GetGuid();
        var premature=Element(new { commandId=Guid.NewGuid(),reason="未发生阻断",blockedReceiptId=Guid.NewGuid() });
        RevisionFailure(await VoidRound(x.Api,x.Pr,premature,x.Tag),409,"NOT_BLOCKED");
        JsonElement? estimate=cause=="estimate" ? await ReplaceEstimate(h) : null;
        if (cause=="policy") x.Registry.PolicyVersion="rev-2";
        var blocked=await x.Apply(raw);
        Assert.Equal("BLOCKED",blocked.GetProperty("application").GetString());
        Assert.Equal(expected,blocked.GetProperty("outcomeCode").GetString());
        var view=await x.View();
        Assert.Equal("VOID_ROUND",Assert.Single(view.GetProperty("actions").EnumerateArray()).GetString());
        var id=Guid.NewGuid();
        var input=VoidBody(id,blocked);
        RevisionFailure(await VoidRound(x.Api,x.Pr,VoidBody(id,blocked," "),x.Tag),422,"FIELD_INVALID");
        RevisionFailure(await VoidRound(x.Api,x.Pr,input,"W/"+x.Tag),412,"VERSION_CHANGED");
        if (cause=="proxy")
        {
            var other=(await x.Owner.CreateManual(Element(x.Data.Manual with {
                CommandId=Guid.NewGuid().ToString("D"),ManualSubmissionKey=Guid.NewGuid().ToString("D") }),default))
                .GetProperty("resource").GetProperty("id").GetGuid();
            var second=await ReviseFrom(x.Owner,other,RevisionValue(await x.Api.Revision(other,"1",default)),"同号控制版本");
            var otherTag="\""+second.GetProperty("rowVersion").GetString()+"\"";
            RevisionFailure(await VoidRound(x.Api,x.Pr,input,otherTag),412,"VERSION_CHANGED");
        }
        var ctx=RevisionValue(await x.Api.ApprovalContext(x.Pr,default));
        var result=RevisionValue(await VoidRound(x.Api,x.Pr,input,x.Tag),201);
        if (cause=="policy") output.WriteLine("PR_W_FIXTURE "+Text(new { ctx,view,result }));
        Assert.Equal("PR_ROUND_VOIDED",result.GetProperty("effect").GetString());
        var saved=RevisionValue(await x.Api.Original(id,default,x.Pr)).GetProperty("result");
        Assert.True(JsonElement.DeepEquals(saved,RevisionValue(await VoidRound(x.Api,x.Pr,input,x.Tag))));
        RevisionFailure(await VoidRound(x.Api,x.Pr,VoidBody(id,blocked,"异文"),x.Tag),409,"INTENT_PAYLOAD_CONFLICT");
        var stale=await x.Apply(raw);
        Assert.Equal("STALE",stale.GetProperty("application").GetString());
        Assert.Equal("ROUND_VOIDED",stale.GetProperty("outcomeCode").GetString());
        Assert.Equal(blocked.GetProperty("receiptId").GetGuid(),stale.GetProperty("previousReceiptId").GetGuid());
        var chain=RevisionValue(await x.Api.Receipts(stream,default)).GetProperty("items");
        Assert.Equal(2,chain.GetArrayLength());
        Assert.True(JsonElement.DeepEquals(blocked,chain[0]));
        Assert.Equal("DRAFT",RevisionValue(await x.Api.Validation(x.Pr,default)).GetProperty("documentState").GetString());
        Assert.Equal("STALE",(await x.View()).GetProperty("application").GetString());
        await ResubmitAfterReturn(x,estimate);
        Assert.True(JsonElement.DeepEquals(stale,await x.Apply(raw)));
        Assert.Equal("SUBMITTED",(await x.View()).GetProperty("application").GetString());
        Assert.Equal(0,await PrCount(h,"claims"));
    }

    private static async Task<PurchaseRequestSourceOwner> OtherBuyer(Harness h,DecisionCase x,bool draft)
    {
        var buyer=Guid.NewGuid();
        h.Db.Sys_Users.Add(new() { Id=buyer,UserName="decision-buyer",RoleId=72 });
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId=72,ResourceKey="pur-pr",ScopeType=5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_access SELECT tenant_id,{buyer},legal,site,{Guid.NewGuid()},'other',requester,
                department,business_date,valid_until,can_read,{draft},false
            FROM cp6_main_owner_v1.pr_access WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        var http=new DefaultHttpContext { User=CurrentPermissionContextTests.Principal(buyer,h.Tenant) };
        if (!draft) x.Registry.ApplicationUser=buyer;
        return PrOwner(h with { User=buyer,Http=http },h.Db,x.Data.Participant,approval:x.Registry);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02w_void_colleague_lost_ack_replay_and_hidden_targets()
    {
        var fault=new PrLostAcknowledgment();
        var retry=new PrCommitConflict();
        await using var h=await Seed(retry,fault);
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        x.Eligibility.Technical=false;
        var blocked=await x.Apply(raw);
        var id=Guid.NewGuid();
        var body=VoidBody(id,blocked);
        var api=RevisionController(await OtherBuyer(h,x,true),id);
        api.Request.Headers.IfMatch=x.Tag;
        Assert.Equal("NOT_OBSERVED",RevisionValue(await api.Check(x.Pr,id,body,default)).GetProperty("outcome").GetString());
        var missing=RevisionFailure(await VoidRound(api,Guid.NewGuid(),body,x.Tag),404,"NOT_FOUND");
        var action=await h.Db.Sys_RoleActions.SingleAsync(a=>a.RoleId==72 && a.ActionCode=="withdraw" &&
            h.Db.Sys_Menus.Any(m=>m.MenuId==a.MenuId && m.MenuKey=="pur-pr"));
        h.Db.Sys_RoleActions.Remove(action);
        await h.Db.SaveChangesAsync();
        Assert.Equal(Raw(missing),Raw(RevisionFailure(await VoidRound(api,x.Pr,body,x.Tag),404,"NOT_FOUND")));
        Assert.Equal(Raw(missing),Raw(RevisionFailure(await api.Check(x.Pr,id,body,default),404,"NOT_FOUND")));
        Assert.Empty(RevisionValue(await api.ApprovalView(x.Pr,default)).GetProperty("actions").EnumerateArray());
        h.Db.Sys_RoleActions.Add(action);
        await h.Db.SaveChangesAsync();
        retry.Remaining=1;
        fault.Armed=true;
        Assert.Equal("UNKNOWN",RevisionValue(await VoidRound(api,x.Pr,body,x.Tag),202).GetProperty("outcome").GetString());
        var saved=RevisionValue(await api.Original(id,default,x.Pr)).GetProperty("result");
        Assert.Equal("PR_ROUND_VOIDED",saved.GetProperty("effect").GetString());
        Assert.True(JsonElement.DeepEquals(saved,RevisionValue(await api.Check(x.Pr,id,body,default))));
        Assert.True(JsonElement.DeepEquals(saved,RevisionValue(await VoidRound(api,x.Pr,body,x.Tag))));
        Assert.Equal(1,retry.Hits);
        Assert.Equal(2,await PrCount(h,"changes"));
        Assert.Equal(2,await PrCount(h,"application_receipts"));
        Assert.Equal("NOT_OBSERVED",RevisionValue(await x.Api.Original(id,default,x.Pr)).GetProperty("result").GetProperty("outcome").GetString());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_access SET can_read=false WHERE tenant_id={h.Tenant}");
        foreach (var child in new[]{id,Guid.NewGuid()})
            Assert.Equal(Raw(missing),Raw(RevisionFailure(await api.Original(child,default,x.Pr),404,"NOT_FOUND")));
        Assert.Equal("no-store",api.Response.Headers.CacheControl.ToString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02w_void_races_recovered_application_and_late_retry()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        x.Eligibility.Technical=false;
        var first=await x.Apply(raw);
        var old=VoidBody(Guid.NewGuid(),first);
        x.Registry.Apply=false;
        var blocked=await x.Apply(raw);
        x.Registry.Apply=true;
        x.Eligibility.Technical=true;
        RevisionFailure(await VoidRound(x.Api,x.Pr,old,x.Tag),409,"BLOCKED_RECEIPT_CHANGED");
        var input=VoidBody(Guid.NewGuid(),blocked);
        await using var second=server.Context(new TenantContext { CurrentTenantId=h.Tenant });
        var other=RevisionController(PrOwner(h,second,x.Data.Participant,approval:x.Registry));
        var remove=VoidRound(other,x.Pr,input,x.Tag);
        var apply=x.Apply(raw);
        await Task.WhenAll(remove,apply);
        var outcome=(await apply).GetProperty("application").GetString();
        if (outcome=="APPLIED")
        {
            RevisionFailure(await remove,412,"VERSION_CHANGED");
            RevisionFailure(await VoidRound(x.Api,x.Pr,input,x.Tag),412,"VERSION_CHANGED");
        }
        else
        {
            Assert.Equal("STALE",outcome);
            RevisionValue(await remove,201);
            Assert.True(RevisionValue(await VoidRound(x.Api,x.Pr,input,x.Tag)).GetProperty("replayed").GetBoolean());
        }
        Assert.Equal(3,await PrCount(h,"application_receipts"));
        Assert.Equal(outcome,(await x.View()).GetProperty("application").GetString());
    }

    [CurrentPermissionPostgresFact]
    public Task WP07_02w_withdraw_before_approved() => FinishWithdrawal("APPROVED");
    [CurrentPermissionPostgresFact]
    public Task WP07_02w_withdraw_before_rejected() => FinishWithdrawal("REJECTED");

    private sealed class TerminalConflict(ApprovalDecisionEnvelopeV2 decision) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var command=ApprovalWithdrawalWireV2.Parse(await request.Content!.ReadAsByteArrayAsync(ct)).Value;
            Assert.Equal(decision.SubmissionId,command.SubmissionId);
            var ack=new ApprovalWithdrawAckV2(command.CommandId,command.Fact.OwnerCommandId,command.SubmissionId,
                command.Fact.OwnerWithdrawalRef,command.FactDigest,"TERMINAL_CONFLICT",decision.DecisionId,decision.ResultRef,
                "WORKFLOW_ALREADY_DECIDED","/internal/oa/app/v2/withdrawals/"+command.CommandId);
            return new(System.Net.HttpStatusCode.Conflict) { Content=new ByteArrayContent(ApprovalCanonicalV2.Bytes(ack)) };
        }
    }

    private async Task FinishWithdrawal(string kind)
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue(kind);
        var e=ApprovalDecisionWireV2.Parse(raw).Value;
        var withdrawal=RevisionValue(await x.Withdraw(Guid.NewGuid(),x.Tag),202);
        using var client=new HttpClient(new TerminalConflict(e)){BaseAddress=new Uri("https://example.invalid")};
        Assert.Equal(409,await x.Owner.RelayApproval(client,withdrawal.GetProperty("outboxId").GetGuid(),default));
        x.Registry.Contexts[e.SubmissionId]=x.Registry.Contexts[e.SubmissionId] with { WorkflowState=kind,CanRelayWithdraw=false };
        Assert.True((await x.View()).GetProperty("withdrawing").GetBoolean());
        var later=x.Registry.Sign(e with { EventId=Guid.NewGuid(),Sequence="2" });
        RevisionValue(await x.Receive(later),202);
        Assert.Equal("GAP",(await x.Apply(later)).GetProperty("application").GetString());
        RevisionValue(await x.Receive(raw));
        var stale=await x.Apply(later);
        Assert.Equal("STALE",stale.GetProperty("application").GetString());
        Assert.Equal("WITHDRAWAL_WON",stale.GetProperty("outcomeCode").GetString());
        Assert.Equal("DUPLICATE",RevisionValue(await x.Receive(raw)).GetProperty("receiveState").GetString());
        Assert.True(JsonElement.DeepEquals(stale,await x.Apply(raw)));
        var view=await x.View();
        Assert.False(view.GetProperty("withdrawing").GetBoolean());
        Assert.Equal(kind,view.GetProperty("decision").GetString());
        Assert.Equal("WITHDRAWN",view.GetProperty("application").GetString());
        Assert.Equal("DRAFT",RevisionValue(await x.Api.Validation(x.Pr,default)).GetProperty("documentState").GetString());
        await ResubmitAfterReturn(x);
        Assert.True(JsonElement.DeepEquals(stale,await x.Apply(later)));
        Assert.Equal(1,await PrCount(h,"application_receipts"));
    }

    [CurrentPermissionPostgresFact]
    public Task WP07_02w_apply_only_approved() => DedicatedApplier("APPROVED");
    [CurrentPermissionPostgresFact]
    public Task WP07_02w_apply_only_rejected() => DedicatedApplier("REJECTED");

    private async Task DedicatedApplier(string kind)
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue(kind);
        RevisionValue(await x.Receive(raw));
        var owner=await OtherBuyer(h,x,false);
        var menu=await h.Db.Sys_Menus.SingleAsync(m=>m.MenuKey=="pur-pr");
        await h.Db.Sys_RoleActions.Where(a=>a.MenuId==menu.MenuId && a.RoleId==72
            && a.ActionCode!="query" && a.ActionCode!="approval.apply").ExecuteDeleteAsync();
        RevisionFailure(await RevisionController(owner).ApprovalView(x.Pr,default),404,"NOT_FOUND");
        var result=await owner.ApplyDecision(ApprovalDecisionWireV2.Parse(raw).Value.EventId,default);
        Assert.Equal("APPLIED",result.GetProperty("application").GetString());
        Assert.Equal(kind,result.GetProperty("outcomeCode").GetString());
        Assert.Equal(kind,RevisionValue(await x.Api.Validation(x.Pr,default)).GetProperty("documentState").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02w_quarantine_cannot_mask_current_round()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var legacy=new PurchaseRequestService(h.Db,null!,null!,null!);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>legacy.RejectFromApprovalAsync(
            x.Pr.ToString("D").ToUpperInvariant(),Guid.NewGuid(),"旧回调"));
        Assert.Equal(1,await PrCount(h,"approval_quarantine"));
        Assert.Equal("PENDING",(await x.View()).GetProperty("decision").GetString());
    }
}
