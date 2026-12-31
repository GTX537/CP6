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
    // 隔离 OA 只认本例登记的身份、申请、轮次和原字节。测试程序集之外没有放行实现。
    private sealed class DecisionRegistry(IsolatedPrApproval eligibility,Guid tenant,Guid pr,Guid actor) : IPrWorkflowSource
    {
        internal readonly Dictionary<Guid,byte[]> Originals = [];
        internal readonly Dictionary<Guid,ApprovalWithdrawContextV2> Contexts = [];
        internal readonly Guid Instance = Guid.NewGuid();
        internal HttpContext? Trusted;
        internal bool Enabled = true;
        internal bool Apply = true;
        internal string PolicyVersion = "rev-1";
        internal int Assessments;
        internal Guid? ApplicationUser;
        internal DateTimeOffset Expires = DateTimeOffset.UtcNow.AddHours(1);
        internal PrChangeImpact? Impact;
        public PrApprovalProof? Resolve(PrApprovalRequest input)
        {
            Assessments++;
            var proof=eligibility.Resolve(input);
            if (proof!=null) proof=proof with { Version=PolicyVersion };
            return proof==null || Impact==null ? proof : proof with
            { Lines=proof.Lines.Select(x=>x with { Impact=Impact }).ToArray() };
        }
        public PrWorkflowGrant? Authorize(HttpContext? request,string action) =>
            Enabled && (request == null ? action is "APPLY" or "RELAY" : request == Trusted)
            ? new(new(eligibility.Mode,tenant),pr,action=="APPLY" ? ApplicationUser??actor : actor,"Main Workflow","MainProcurement",Expires,Apply) : null;
        public byte[]? Decision(Guid eventId) => Originals.GetValueOrDefault(eventId);
        public byte[]? Predecessor(Guid submission,string sequence) => Originals.Values.SingleOrDefault(bytes=>
        {
            var e=ApprovalDecisionWireV2.Parse(bytes).Value;
            return e.SubmissionId==submission && e.Sequence==sequence;
        });
        public ApprovalWithdrawContextV2? Context(Guid id,Guid user) =>
            Enabled && user==actor && Expires>DateTimeOffset.UtcNow ? Contexts.GetValueOrDefault(id) : null;
        internal byte[] Sign(ApprovalDecisionEnvelopeV2 value)
        {
            var raw=JsonNode.Parse(ApprovalCanonicalV2.Bytes(value))!.AsObject();
            raw.Remove("payloadDigest");
            var bytes=ApprovalCanonicalV2.Bytes(value with { PayloadDigest=ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(raw)) });
            Originals[value.EventId]=bytes;
            return bytes;
        }
        internal byte[] Issue(ApprovalSubmitCommandV2 sent,Guid reviewer,string kind="APPROVED",string seq="1",
            Guid? eventId=null,ApprovalWithdrawalFactV2? withdrawal=null)
        {
            var id=Guid.NewGuid();
            var now=DateTimeOffset.UtcNow;
            var evidence=new ApprovalRefV2("Main Workflow",id.ToString("D"),"1");
            var human=Element(new { kind="HUMAN_TASK",decisionPrincipalId=reviewer,actualHandlerId=reviewer,
                onBehalfOfId=(Guid?)null,taskId=Guid.NewGuid(),roleKey="PR_REVIEW",grantId=(Guid?)null,grantRevision=(string?)null,
                permissionEvidenceRef=evidence with { Version="permission/1" },sodEvidenceRef=evidence with { Version="sod/1" },
                occurredAt=Now(now) });
            return Sign(new("oa.app/2.0",sent.Scope,eventId??Guid.NewGuid(),id,sent.SubmissionId,seq,"Main Workflow",
                sent.Subject.BusinessOwner,sent.SubmissionId,Instance,sent.Subject,sent.Policy,Guid.NewGuid(),Guid.NewGuid(),
                Guid.NewGuid(),sent.RoundId,null,kind,withdrawal==null ? "HUMAN" : "WITHDRAWAL",now,
                withdrawal==null ? human : JsonSerializer.Deserialize<JsonElement>(ApprovalCanonicalV2.Bytes(withdrawal.Actor)),
                withdrawal==null ? evidence with { Version="evidence/1" } : null,withdrawal==null ? ApprovalCanonicalV2.Digest([1]) : null,
                withdrawal==null ? ["BUYER"] : [],withdrawal?.Reason??"核对完成",evidence,ApprovalCanonicalV2.Digest([])));
        }
    }

    private sealed record DecisionCase(PrFixture Data,Guid Pr,PurchaseRequestSourceOwner Owner,
        IsolatedPrApproval Eligibility,DecisionRegistry Registry,ApprovalSubmitCommandV2 Sent,PrSourceController Api)
    {
        internal byte[] Issue(string kind="APPROVED",string seq="1") => Registry.Issue(Sent,Eligibility.Reviewer,kind,seq);
        internal async Task<IActionResult> Receive(byte[] body)
        {
            Api.Request.Body=new MemoryStream(body);
            return await Api.Decision(default);
        }
        internal async Task<JsonElement> View() => RevisionValue(await Api.ApprovalView(Pr,default));
        internal async Task<JsonElement> Apply(byte[] body) =>
            await Owner.ApplyDecision(ApprovalDecisionWireV2.Parse(body).Value.EventId,default);
        internal async Task<IActionResult> Withdraw(Guid id,string tag,string reason="重新核对")
        {
            Api.Request.Headers.IfMatch=tag;
            Api.Request.Headers["Idempotency-Key"]=id.ToString("D");
            return await Api.Withdraw(Pr,Element(new { commandId=id,reason }),default);
        }
        internal string Tag => "\"" + Sent.BusinessSubmittedRowVersion + "\"";
    }

    private static async Task<DecisionCase> PrepareDecision(Harness h)
    {
        var data=await ConfigurePr(h);
        await EnableRevision(h);
        var pr=(await data.Owner.CreateManual(Element(data.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var eligibility=new IsolatedPrApproval(h.Tenant,pr,h.User,data.Manual.Lines[0]);
        var registry=new DecisionRegistry(eligibility,h.Tenant,pr,h.User);
        var owner=PrOwner(h,h.Db,data.Participant,approval:registry);
        var id=Guid.NewGuid();
        var api=RevisionController(owner,id);
        registry.Trusted=api.HttpContext;
        var ctx=RevisionValue(await api.ApprovalContext(pr,default));
        var accepted=RevisionValue(await api.Submit(pr,SubmitBody(id,ctx),default),202);
        var sent=ApprovalSubmissionWireV2.Parse(await owner.Submission(pr,accepted.GetProperty("submissionId").GetGuid(),default)).Value;
        registry.Contexts.Add(sent.SubmissionId,new(sent.SubmissionId,sent.Subject,sent.Policy.Ref,registry.Instance,
            "RUNNING","AAAAAAAAAAI=",true,[]));
        return new(data,pr,owner,eligibility,registry,sent,api);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_trusted_event_duplicate_conflict_and_application_are_distinct()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        var e=ApprovalDecisionWireV2.Parse(raw).Value;
        var untrusted=RevisionController(x.Owner);
        untrusted.Request.Body=new MemoryStream(raw);
        RevisionFailure(await untrusted.Decision(default),403,"NOT_AUTHORIZED");
        RevisionFailure(await x.Receive(x.Registry.Sign(e with { Scope=e.Scope with { TenantId=Guid.NewGuid() } })),403,"NOT_AUTHORIZED");
        Assert.Equal(0,await PrCount(h,"decision_inbox"));
        x.Registry.Originals[e.EventId]=raw;
        var ack=RevisionValue(await x.Receive(raw));
        Assert.Equal("RECORDED",ack.GetProperty("receiveState").GetString());
        Assert.Equal("NOT_APPLIED",ack.GetProperty("application").GetString());
        Assert.Equal("APPROVED_NOT_APPLIED",(await x.View()).GetProperty("application").GetString());
        Assert.Equal(0,await PrCount(h,"application_receipts"));
        var stream=ack.GetProperty("receiptStreamId").GetGuid();
        Assert.Equal("DUPLICATE",RevisionValue(await x.Receive(raw)).GetProperty("receiveState").GetString());
        var applied=await x.Apply(raw);
        Assert.Equal("APPLIED",applied.GetProperty("application").GetString());
        Assert.True(JsonElement.DeepEquals(applied,await x.Apply(raw)));
        Assert.Equal("APPLIED",RevisionValue(await x.Receive(raw)).GetProperty("application").GetString());
        Assert.Equal("CONFLICT",RevisionValue(await x.Receive(x.Registry.Sign(e with { Reason="异文" })),409).GetProperty("receiveState").GetString());
        Assert.Equal("CONFLICT",RevisionValue(await x.Receive(x.Issue()),409).GetProperty("receiveState").GetString());
        Assert.Equal("FOUND",RevisionValue(await x.Api.ApplicationResult(stream,default)).GetProperty("kind").GetString());
        Assert.Equal("APPLIED",RevisionValue(await x.Api.DecisionOriginal(e.EventId,default)).GetProperty("application").GetString());
        Assert.Equal("NOT_OBSERVED",RevisionValue(await x.Api.DecisionOriginal(Guid.NewGuid(),default)).GetProperty("kind").GetString());
        Assert.Equal(1,await PrCount(h,"application_receipts"));
        Assert.Equal(2,await PrCount(h,"approval_quarantine"));
        Assert.Equal(0,await h.Db.PurchaseOrders.CountAsync());
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.orders WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.pr_shares WHERE tenant_id={h.Tenant} AND state='FREE'
            """).SingleAsync());
        Assert.Equal(0,await PrCount(h,"claims"));
        Assert.Equal(2,await PrCount(h,"outbox"));
        RevisionFailure(await x.Withdraw(Guid.NewGuid(),x.Tag),409,"ALREADY_DECIDED");
        var history=RevisionValue(await RevisionController(x.Data.Owner).ApprovalView(x.Pr,default));
        Assert.Equal("APPLIED",history.GetProperty("application").GetString());
        Assert.Empty(history.GetProperty("actions").EnumerateArray());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_blocked_then_recovered_chain_and_relay_never_skip()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        var stream=RevisionValue(await x.Receive(raw)).GetProperty("receiptStreamId").GetGuid();
        x.Eligibility.Technical=false;
        var first=await x.Apply(raw);
        Assert.Equal("BLOCKED",first.GetProperty("application").GetString());
        Assert.Equal("TECHNICAL_BASIS_UNRESOLVED",first.GetProperty("outcomeCode").GetString());
        Assert.True(JsonElement.DeepEquals(first,await x.Apply(raw)));
        x.Eligibility.Technical=true;
        x.Registry.Apply=false;
        var second=await x.Apply(raw);
        Assert.Equal("NOT_AUTHORIZED",second.GetProperty("outcomeCode").GetString());
        x.Registry.Apply=true;
        var third=await x.Apply(raw);
        Assert.Equal("APPLIED",third.GetProperty("application").GetString());
        var page=RevisionValue(await x.Api.Receipts(stream,default));
        Assert.Equal("3",page.GetProperty("highestRevisionAtSnapshot").GetString());
        Assert.Equal($"pr-approval:{x.Pr:D}:1",page.GetProperty("applicationUnitId").GetString());
        var items=page.GetProperty("items").EnumerateArray().Select(r=>ApprovalApplicationReceiptWireV2.Parse(Raw(r))).ToArray();
        Assert.Equal(3,items.Length);
        Assert.Equal(items[0].ReceiptId,items[1].PreviousReceiptId);
        Assert.Equal(items[1].ReceiptId,items[2].PreviousReceiptId);
        var gap=new IsolatedReceiptReader();
        foreach(var n in new[]{0,2,1})
        {
            var delivery=await x.Owner.ApprovalDelivery(items[n].ReceiptEventId,default);
            Assert.Equal("/internal/oa/app/v2/application-receipts",delivery.Path);
            Assert.Equal(ApprovalCanonicalV2.Bytes(items[n]),delivery.Body);
            using var client=new HttpClient(new ReceiptRelay(delivery.Body,gap)){BaseAddress=new Uri("https://example.invalid")};
            Assert.Equal(202,await x.Owner.RelayApproval(client,items[n].ReceiptEventId,default));
            Assert.Equal(n==1 ? 3 : 1,gap.Head);
        }
        Assert.Equal(3,gap.Head);
        Assert.Equal(0,await PrCount(h,"claims"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_older_revision_keeps_stale_receipt_and_does_not_rebind_new_round()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        // 隔离建样模拟已知上一轮驳回，第一轮旧决定晚于后续修订和提交到达。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET document_state='REJECTED',approval='REJECTED',control_version=control_version+1
            WHERE tenant_id={h.Tenant} AND pr_id={x.Pr}
            """);
        var before=RevisionValue(await x.Api.Revision(x.Pr,"1",default));
        await ReviseFrom(x.Owner,x.Pr,before,"改后重新送审");
        var id=Guid.NewGuid();
        var api=RevisionController(x.Owner,id);
        var next=RevisionValue(await api.Submit(x.Pr,SubmitBody(id,RevisionValue(await api.ApprovalContext(x.Pr,default))),default),202);
        var current=await x.View();
        RevisionValue(await x.Receive(raw));
        var stale=await x.Apply(raw);
        Assert.Equal("STALE",stale.GetProperty("application").GetString());
        Assert.Equal("2",stale.GetProperty("currentSubjectRevision").GetString());
        Assert.True(JsonElement.DeepEquals(stale,await x.Apply(raw)));
        var after=await x.View();
        Assert.Equal(next.GetProperty("submissionId").GetGuid(),after.GetProperty("submissionId").GetGuid());
        Assert.Equal("SUBMITTED",after.GetProperty("application").GetString());
        Assert.Equal(current.GetProperty("rowVersion").GetString(),after.GetProperty("rowVersion").GetString());
        Assert.Equal(1,await PrCount(h,"application_receipts"));
    }

    private sealed class WithdrawalTransport(byte[] original,ApprovalWithdrawContextV2 refreshed) : HttpMessageHandler
    {
        internal readonly List<string> Tags=[];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var path="/internal/oa/app/v2/submissions/"+refreshed.SubmissionId;
            if(request.Method==HttpMethod.Get)
            {
                Assert.Equal(path+"/withdraw-context",request.RequestUri!.AbsolutePath);
                return new(System.Net.HttpStatusCode.OK) { Content=new ByteArrayContent(ApprovalWithdrawalResponseV2.Bytes(refreshed)) };
            }
            Assert.Equal(path+"/withdraw",request.RequestUri!.AbsolutePath);
            Assert.Equal(original,await request.Content!.ReadAsByteArrayAsync(ct));
            Tags.Add(request.Headers.IfMatch.ToString());
            return new(Tags.Count==1 ? System.Net.HttpStatusCode.PreconditionFailed : System.Net.HttpStatusCode.Accepted);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_withdraw_oa_412_rereads_exact_context_without_rewriting_original()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var id=Guid.NewGuid();
        var result=RevisionValue(await x.Withdraw(id,x.Tag),202);
        var eventId=result.GetProperty("outboxId").GetGuid();
        var delivery=await x.Owner.ApprovalDelivery(eventId,default);
        var refreshed=x.Registry.Contexts[x.Sent.SubmissionId] with { SubmissionRowVersion="AAAAAAAAAAM=" };
        x.Registry.Contexts[x.Sent.SubmissionId]=refreshed;
        using var simulated=new WithdrawalTransport(delivery.Body,refreshed);
        using var client=new HttpClient(simulated){BaseAddress=new Uri("https://example.invalid")};
        Assert.Equal(202,await x.Owner.RelayApproval(client,eventId,default));
        Assert.Equal(new[]{"\"AAAAAAAAAAI=\"","\"AAAAAAAAAAM=\""},simulated.Tags);
        Assert.Equal(delivery.Body,(await x.Owner.ApprovalDelivery(eventId,default)).Body);
        Assert.True((await x.View()).GetProperty("withdrawing").GetBoolean());
        using var mismatch=new WithdrawalTransport(delivery.Body,refreshed with { InstanceId=Guid.NewGuid() });
        using var wrong=new HttpClient(mismatch){BaseAddress=new Uri("https://example.invalid")};
        Assert.Equal(412,await x.Owner.RelayApproval(wrong,eventId,default));
        Assert.Single(mismatch.Tags);
        Assert.Equal(1,await PrCount(h,"withdrawals"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_notice_without_exact_implementation_preserves_technical_block()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        var notice=new PrNativeRef("PLM","技术变更","3");
        x.Registry.Impact=new(notice,null,null);
        var blocked=await x.Apply(raw);
        Assert.Equal("TECHNICAL_BASIS_UNRESOLVED",blocked.GetProperty("outcomeCode").GetString());
        var receipt=new PrNativeRef("PLM","实施回执","1");
        x.Registry.Impact=new(notice,notice with { Version="2" },receipt);
        Assert.True(JsonElement.DeepEquals(blocked,await x.Apply(raw)));
        x.Registry.Impact=new(notice,notice,receipt with { Owner="其他来源" });
        Assert.True(JsonElement.DeepEquals(blocked,await x.Apply(raw)));
        x.Registry.Impact=new(notice,notice,receipt);
        Assert.Equal("APPLIED",(await x.Apply(raw)).GetProperty("application").GetString());
        Assert.Equal(2,await PrCount(h,"application_receipts"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_source_fence_and_control_rechecked_after_inbox()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        x.Eligibility.RevokeAtFinalCheck=true;
        Assert.Equal("APPROVAL_AUTHORITY_CHANGED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>x.Apply(raw))).Message);
        Assert.Equal(0,await PrCount(h,"application_receipts"));
        Assert.Equal(1,await PrCount(h,"outbox"));
        x.Eligibility.RevokeAtFinalCheck=false;
        x.Eligibility.Enabled=true;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_shares SET state='PROTECTED' WHERE tenant_id={h.Tenant}");
        Assert.Equal("BLOCKED",(await x.Apply(raw)).GetProperty("application").GetString());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_heads SET control_version=control_version+1 WHERE tenant_id={h.Tenant}");
        Assert.Equal("STALE",(await x.Apply(raw)).GetProperty("application").GetString());
        Assert.Equal(2,await PrCount(h,"application_receipts"));
        Assert.Equal(0,await PrCount(h,"claims"));
    }

    private sealed class ReceiptRelay(byte[] expected,IsolatedReceiptReader reader) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post,request.Method);
            Assert.Equal(ApprovalReceiptIngestionV2.Route,request.RequestUri!.AbsolutePath);
            var body=await request.Content!.ReadAsByteArrayAsync(ct);
            Assert.Equal(expected,body);
            reader.Accept(body);
            return new(System.Net.HttpStatusCode.Accepted);
        }
    }

    private sealed class IsolatedReceiptReader
    {
        private readonly Dictionary<int,ApprovalApplicationReceiptV2> pending=[];
        internal int Head { get; private set; }
        internal void Accept(byte[] bytes)
        {
            var item=ApprovalApplicationReceiptWireV2.Parse(bytes);
            pending.Add(int.Parse(item.ReceiptRevision),item);
            while(pending.TryGetValue(Head+1,out var next))
            {
                Assert.Equal(Head==0 ? (Guid?)null : pending[Head].ReceiptId,next.PreviousReceiptId);
                Head++;
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_withdraw_CAS_lost_ack_relay_and_original_decision_cannot_rebind()
    {
        var fault=new PrLostAcknowledgment();
        await using var h=await Seed(fault);
        var x=await PrepareDecision(h);
        var other=(await x.Owner.CreateManual(Element(x.Data.Manual with { CommandId=Guid.NewGuid().ToString("D"),
            ManualSubmissionKey="另一份申请" }),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var before=RevisionValue(await x.Api.Revision(other,"1",default));
        await ReviseFrom(x.Owner,other,before,"另一个申请的控制版本也为二");
        var otherTag="\""+RevisionValue(await x.Api.Revision(other,"2",default)).GetProperty("rowVersion").GetString()+"\"";
        var id=Guid.NewGuid();
        foreach(var tag in new[]{otherTag,"W/"+x.Tag,x.Tag+","+x.Tag,"*",""})
            RevisionFailure(await x.Withdraw(id,tag),412,"VERSION_CHANGED");
        RevisionFailure(await x.Api.Withdraw(x.Pr,Element(new { commandId=id,reason="越界",decision="APPROVED" }),default),
            400,"FIELD_INVALID");
        var input=Element(new { commandId=id,reason="重新核对" });
        x.Api.Request.Headers.IfMatch=x.Tag;
        Assert.Equal("NOT_OBSERVED",RevisionValue(await x.Api.Check(x.Pr,id,input,default)).GetProperty("outcome").GetString());
        var ctx=RevisionValue(await x.Api.ApprovalContext(x.Pr,default));
        var view=await x.View();
        fault.Armed=true;
        Assert.Equal("UNKNOWN",RevisionValue(await x.Withdraw(id,x.Tag),202).GetProperty("outcome").GetString());
        var result=RevisionValue(await x.Api.Original(id,default,x.Pr)).GetProperty("result");
        output.WriteLine("PR_B2_FIXTURE "+Text(new { ctx,view,result }));
        Assert.True(JsonElement.DeepEquals(result,RevisionValue(await x.Withdraw(id,x.Tag),202)));
        RevisionFailure(await x.Withdraw(id,x.Tag,"不同理由"),409,"INTENT_PAYLOAD_CONFLICT");
        Assert.True((await x.View()).GetProperty("withdrawing").GetBoolean());
        var delivery=await x.Owner.ApprovalDelivery(result.GetProperty("outboxId").GetGuid(),default);
        Assert.Equal($"/internal/oa/app/v2/submissions/{x.Sent.SubmissionId:D}/withdraw",delivery.Path);
        Assert.Equal("\"AAAAAAAAAAI=\"",delivery.IfMatch);
        var wire=ApprovalWithdrawalWireV2.Parse(delivery.Body).Value;
        Assert.Equal(id,wire.Fact.OwnerCommandId);
        Assert.Equal(x.Sent.Subject,wire.Fact.Subject);
        Assert.Equal(x.Sent.Policy.Ref,wire.Fact.PolicyRef);
        Assert.Equal(x.Sent.BusinessSubmittedRowVersion,wire.Fact.BusinessBeforeRowVersion);
        var terminal=x.Registry.Issue(x.Sent,h.User,"WITHDRAWN",withdrawal:wire.Fact);
        RevisionValue(await x.Receive(terminal));
        Assert.Equal("APPLIED",(await x.Apply(terminal)).GetProperty("application").GetString());
        Assert.Equal("WITHDRAWN",(await x.View()).GetProperty("decision").GetString());
        var next=Guid.NewGuid();
        var api=RevisionController(x.Owner,next);
        var send=RevisionValue(await api.Submit(x.Pr,SubmitBody(next,RevisionValue(await api.ApprovalContext(x.Pr,default))),default),202);
        var second=ApprovalSubmissionWireV2.Parse(await x.Owner.Submission(x.Pr,send.GetProperty("submissionId").GetGuid(),default)).Value;
        Assert.Equal(x.Sent.SubmissionId,second.ReplacesSubmissionId);
        Assert.Equal("2",second.RoundId);
        Assert.Equal("CONFLICT",RevisionValue(await x.Receive(x.Issue()),409).GetProperty("receiveState").GetString());
        Assert.Equal("SUBMITTED",(await x.View()).GetProperty("application").GetString());
        Assert.Equal(0,await PrCount(h,"claims"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_delayed_approval_cannot_undo_local_withdrawal()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Withdraw(Guid.NewGuid(),x.Tag),202);
        RevisionValue(await x.Receive(raw));
        Assert.Equal("STALE",(await x.Apply(raw)).GetProperty("application").GetString());
        Assert.False((await x.View()).GetProperty("withdrawing").GetBoolean());
        Assert.Equal("WITHDRAWN",(await x.View()).GetProperty("application").GetString());
        Assert.DoesNotContain("APPROVED",RevisionValue(await x.Api.Validation(x.Pr,default)).GetRawText());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_gap_before_first_prevents_application_and_fills_only_exact_predecessor()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var first=x.Issue("REJECTED");
        var one=ApprovalDecisionWireV2.Parse(first).Value;
        var later=x.Registry.Sign(one with { EventId=Guid.NewGuid(),Sequence="3" });
        var three=ApprovalDecisionWireV2.Parse(later).Value;
        Assert.Equal("GAP",RevisionValue(await x.Receive(later),202).GetProperty("receiveState").GetString());
        Assert.Equal("GAP",(await x.View()).GetProperty("decision").GetString());
        Assert.Equal("GAP",(await x.Apply(later)).GetProperty("application").GetString());
        Assert.Equal(0,await PrCount(h,"application_receipts"));
        RevisionValue(await x.Receive(first));
        Assert.Equal("GAP",RevisionValue(await x.Api.DecisionOriginal(three.EventId,default),202).GetProperty("receiveState").GetString());
        var middle=x.Registry.Sign(one with { EventId=Guid.NewGuid(),Sequence="2" });
        var filled=await x.Owner.RecoverPredecessor(x.Api.HttpContext,three.EventId,default);
        Assert.Equal(ApprovalDecisionWireV2.Parse(middle).Value.EventId,filled);
        Assert.Equal("RECORDED",RevisionValue(await x.Api.DecisionOriginal(three.EventId,default)).GetProperty("receiveState").GetString());
        Assert.Equal("APPLIED",(await x.Apply(later)).GetProperty("application").GetString());
        Assert.True(JsonElement.DeepEquals(await x.Apply(first),await x.Apply(later)));
        Assert.Equal("REJECTED",RevisionValue(await x.Api.Validation(x.Pr,default)).GetProperty("documentState").GetString());
        Assert.Equal(1,await PrCount(h,"application_receipts"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_ineligible_actual_handler_and_revoked_source_never_approve()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Registry.Issue(x.Sent,h.User);
        RevisionValue(await x.Receive(raw));
        RevisionFailure(await x.Withdraw(Guid.NewGuid(),x.Tag),409,"ALREADY_DECIDED");
        var blocked=await x.Apply(raw);
        Assert.Equal("INDEPENDENT_APPROVER_REQUIRED",blocked.GetProperty("outcomeCode").GetString());
        Assert.Equal("BLOCKED",blocked.GetProperty("application").GetString());
        x.Registry.Enabled=false;
        RevisionFailure(await x.Api.DecisionOriginal(ApprovalDecisionWireV2.Parse(raw).Value.EventId,default),403,"NOT_AUTHORIZED");
        Assert.Equal("BLOCKED",(await x.View()).GetProperty("application").GetString());
        Assert.Equal(1,await PrCount(h,"application_receipts"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_no_staged_facts_and_two_connections_apply_once()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        var e=ApprovalDecisionWireV2.Parse(raw).Value;
        await using var second=server.Context(new TenantContext { CurrentTenantId=h.Tenant });
        var other=PrOwner(h,second,x.Data.Participant,approval:x.Registry);
        await using(var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            async Task Deny()
            {
                var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>x.Apply(raw));
                Assert.Equal("OWNER_PARTICIPANT_UNPROVEN",error.Message);
            }
            await tx.CreateSavepointAsync("pr");
            var stream=Guid.NewGuid();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_decision_streams
                  VALUES({h.Tenant},{x.Pr},{e.SubmissionId},{e.InstanceId},{e.DecisionId},{stream},1,{$"pr-approval:{x.Pr:D}:1"});
                INSERT INTO cp6_main_owner_v1.pr_decision_inbox
                  VALUES({h.Tenant},{e.EventId},{x.Pr},{e.SubmissionId},{e.InstanceId},{e.DecisionId},1,
                    {Guid.NewGuid()},{stream},{raw},clock_timestamp())
                """);
            await Deny();
            Assert.Equal("NOT_FOUND",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>other.ApplyDecision(e.EventId,default))).Message);
            await tx.ReleaseSavepointAsync("pr");
            await Deny();
            await tx.CreateSavepointAsync("again");
            await tx.RollbackToSavepointAsync("again");
            await Deny();
            await tx.RollbackAsync();
        }
        Assert.Equal(0,await PrCount(h,"decision_inbox"));
        RevisionValue(await x.Receive(raw));
        var race=await Task.WhenAll(x.Apply(raw),other.ApplyDecision(e.EventId,default));
        Assert.True(JsonElement.DeepEquals(race[0],race[1]));
        Assert.Equal(1,await PrCount(h,"application_receipts"));
        Assert.Equal(0,await PrCount(h,"claims"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_actual_access_and_hidden_read_or_missing_child_are_identical()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var missing=RevisionFailure(await x.Api.ApprovalView(Guid.NewGuid(),default),404,"NOT_FOUND");
        var id=Guid.NewGuid();
        var input=Element(new { commandId=id,reason="登记撤回" });
        x.Api.Request.Headers.IfMatch=x.Tag;
        x.Api.Request.Headers["Idempotency-Key"]=id.ToString("D");
        var noPr=RevisionFailure(await x.Api.Withdraw(Guid.NewGuid(),input,default),404,"NOT_FOUND");
        Assert.Equal(missing.GetRawText(),noPr.GetRawText());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET can_read=false WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        foreach(var response in new[] { await x.Api.ApprovalView(x.Pr,default),await x.Api.Original(id,default,x.Pr),
            await x.Api.Original(x.Sent.CommandId,default,x.Pr),await x.Api.Withdraw(x.Pr,input,default),
            await x.Api.Check(x.Pr,id,input,default),await x.Api.Revision(x.Pr,"999",default) })
            Assert.Equal(Raw(missing),Raw(RevisionFailure(response,404,"NOT_FOUND")));
        Assert.Equal(0,await PrCount(h,"withdrawals"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_rejects_modified_source_and_legacy_callback_is_quarantined()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        var e=ApprovalDecisionWireV2.Parse(raw).Value;
        var changed=x.Registry.Sign(e with { Reason="未由原登记签发" });
        x.Registry.Originals[e.EventId]=raw;
        RevisionFailure(await x.Receive(changed),409,"DECISION_PAYLOAD_CONFLICT");
        Assert.Equal(0,await PrCount(h,"decision_inbox"));
        var legacy=new PurchaseRequestService(h.Db,null!,null!,null!);
        Assert.Equal("UNVERIFIED_LEGACY",(await Assert.ThrowsAsync<InvalidOperationException>(
            ()=>legacy.ApproveFromApprovalAsync(x.Pr.ToString("D").ToUpperInvariant(),Guid.NewGuid(),"历史审批"))).Message);
        Assert.Equal(1,await PrCount(h,"approval_quarantine"));
        Assert.Equal("PENDING",(await x.View()).GetProperty("decision").GetString());
        RevisionFailure(await x.Receive(x.Registry.Sign(e with { RoundId="99" })),409,"SUBMISSION_MISMATCH");
        foreach(var wrong in new[]{e.DecisionEvidenceSetRef! with { Owner="MainProcurement" },
            e.DecisionEvidenceSetRef! with { Id=Guid.NewGuid().ToString("D") },e.DecisionEvidenceSetRef! with { Version="evidence/2" }})
            RevisionFailure(await x.Receive(x.Registry.Sign(e with { DecisionEvidenceSetRef=wrong })),409,"DECISION_EVIDENCE_MISMATCH");
        Assert.Equal(0,await PrCount(h,"decision_inbox"));
        Assert.Equal(0,await PrCount(h,"application_receipts"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_field_revocation_hides_both_posts_and_all_children()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        var before=RevisionValue(await x.Api.Revision(x.Pr,"1",default));
        var command=x.Sent.CommandId;
        var submit=SubmitBody(command,RevisionValue(await x.Api.ApprovalContext(x.Pr,default)));
        var revise=RevisionBody(command,before);
        h.Db.Sys_RoleFieldPerms.Add(new() {RoleId=72,ResourceKey="pur-pr",FieldName="Source",Access=3});
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var missing=RevisionFailure(await x.Api.ApprovalView(Guid.NewGuid(),default),404,"NOT_FOUND");
        foreach(var target in new[]{x.Pr,Guid.NewGuid()})
        {
            foreach(var r in new[]{await x.Api.Revise(target,revise,default),await x.Api.Submit(target,submit,default),
                await x.Api.ApprovalView(target,default),await x.Api.Original(command,default,target)})
                Assert.Equal(Raw(missing),Raw(RevisionFailure(r,404,"NOT_FOUND")));
        }
        Assert.Equal("no-store",x.Api.Response.Headers.CacheControl.ToString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_serialization_and_application_commit_loss_recover_original_stream()
    {
        var rollback=new PrCommitConflict();
        var fault=new PrLostAcknowledgment();
        await using var h=await Seed(rollback,fault);
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        var ack=RevisionValue(await x.Receive(raw));
        rollback.Remaining=1;
        fault.Armed=true;
        var unknown=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>x.Apply(raw));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN",unknown.Message);
        var original=await x.Apply(raw);
        Assert.Equal(1,rollback.Hits);
        Assert.Equal("APPLIED",original.GetProperty("application").GetString());
        var stream=ack.GetProperty("receiptStreamId").GetGuid();
        var current=RevisionValue(await x.Api.ApplicationResult(stream,default));
        Assert.True(JsonElement.DeepEquals(original,current.GetProperty("receipt")));
        Assert.Equal(1,await PrCount(h,"application_receipts"));
        Assert.Equal(0,await PrCount(h,"claims"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_inbox_commit_loss_recovers_only_by_event_before_application()
    {
        var fault=new PrLostAcknowledgment();
        await using var h=await Seed(fault);
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        fault.Armed=true;
        RevisionFailure(await x.Receive(raw),503,"OPERATIONS_OUTCOME_UNKNOWN");
        var ack=RevisionValue(await x.Api.DecisionOriginal(ApprovalDecisionWireV2.Parse(raw).Value.EventId,default));
        Assert.Equal("RECORDED",ack.GetProperty("receiveState").GetString());
        Assert.Equal("NOT_APPLIED",ack.GetProperty("application").GetString());
        Assert.Equal(1,await PrCount(h,"decision_inbox"));
        Assert.Equal(0,await PrCount(h,"application_receipts"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_readiness_rejects_large_snapshot_before_submission()
    {
        await using var h=await Seed();
        var data=await ConfigurePr(h);
        await EnableRevision(h);
        foreach(var count in new[]{160,200})
        {
            var manual=data.Manual with { CommandId=Guid.NewGuid().ToString("D"), ManualSubmissionKey="大小核对-"+count,
                Lines=Enumerable.Range(1,count).Select(n=>data.Manual.Lines[0] with { ClientLineKey="L"+n }).ToArray() };
            var pr=(await data.Owner.CreateManual(Element(manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
            var size=await h.Db.Database.SqlQuery<int>($"""
                SELECT octet_length(body) AS "Value" FROM cp6_main_owner_v1.pr_revisions WHERE tenant_id={h.Tenant} AND pr_id={pr}
                """).SingleAsync();
            output.WriteLine($"隔离申请行数 {count}，规范原文字节 {size}");
            Assert.Equal(count==200,size>262144);
            var approval=new IsolatedPrApproval(h.Tenant,pr,h.User,manual.Lines[0]);
            var owner=PrOwner(h,h.Db,data.Participant,approval:approval);
            var validation=await owner.Validation(pr,false,default);
            Assert.Equal(size>262144,validation.GetRawText().Contains("SNAPSHOT_SCHEMA_INVALID",StringComparison.Ordinal));
            Assert.Equal(size<=262144,validation.GetProperty("canSubmit").GetBoolean());
        }
        Assert.Equal(0,await PrCount(h,"submissions"));
    }
}
