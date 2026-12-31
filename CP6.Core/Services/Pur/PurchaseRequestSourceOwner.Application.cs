using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record ReceiptRow(byte[] Body,byte[]? Previous,Guid Id,long Number,Guid Event,string Application,
        string Decision,byte[]? Outbox,byte[]? Result);
    private async Task<ApprovalApplicationReceiptV2[]> Chain(DecisionHistory history,CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<ReceiptRow>($"""
            SELECT r.original AS "Body",r.previous_hash AS "Previous",r.receipt_id AS "Id",r.receipt_revision AS "Number",
              r.event_id AS "Event",r.application AS "Application",r.decision AS "Decision",o.body AS "Outbox",
              j.result_bytes AS "Result"
            FROM cp6_main_owner_v1.pr_application_receipts r
            LEFT JOIN cp6_main_owner_v1.pr_outbox o USING(tenant_id,event_id,pr_id)
            LEFT JOIN cp6_main_owner_v1.operations j ON j.tenant_id=r.tenant_id AND j.operation_id=r.receipt_id
              AND j.owner='MainProcurement/PR/APPLY' AND j.object_ids=ARRAY[r.pr_id] AND j.state='COMMITTED'
            WHERE r.tenant_id={Tenant} AND r.stream_id={history.Stream.Id} ORDER BY r.receipt_revision
            """).ToArrayAsync(ct);
        if (rows.Length==0) return [];
        var e=history.First;
        var items=new List<ApprovalApplicationReceiptV2>();
        byte[]? previous=null;
        foreach(var row in rows)
        {
            var item=ApprovalApplicationReceiptWireV2.Parse(row.Body);
            Need(row.Number==items.Count+1 && item.ReceiptRevision==Sequence(row.Number)
                && row.Id==item.ReceiptId && row.Event==item.ReceiptEventId && row.Application==item.Application
                && row.Decision==e.Decision && item.Scope==e.Scope && item.SubmissionId==e.SubmissionId
                && item.ReceiptStreamId==history.Stream.Id && item.InstanceId==e.InstanceId && item.DecisionId==e.DecisionId
                && item.DecisionPayloadDigest==e.PayloadDigest && item.Subject==e.Subject && item.Action=="AUTHORIZE_PR_REVISION"
                && item.PreviousReceiptId==items.LastOrDefault()?.ReceiptId
                && (previous==null ? row.Previous==null : row.Previous!=null && row.Previous.AsSpan().SequenceEqual(previous)
                    && items[^1].Application=="BLOCKED")
                && row.Outbox!=null && row.Outbox.AsSpan().SequenceEqual(row.Body) && row.Result!=null
                && JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(row.Result),Wire(item)),
                "RECEIPT_CHAIN_CONFLICT",503);
            previous=SHA256.HashData(row.Body);
            items.Add(item);
        }
        return items.ToArray();
    }

    private Task LockApplication(Guid stream,CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({Tenant+"/pr/apply/"+stream},0))
            """,ct);

    private bool CurrentRound(Frame f,ApprovalSubmitCommandV2 sent)
    {
        var current=Binding(f.Pr,f.Head.Revision,f.Head.Body);
        return f.Control.Last==sent.SubmissionId && Sequence(f.Control.Round)==sent.RoundId
            && current.Subject==sent.Subject && f.Head.State=="SUBMITTED";
    }

    private async Task AdvanceRound(Frame f,Guid submission,string state,string approval,CancellationToken ct)
    {
        var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET control_version=control_version+1,
                document_state={state},approval={approval}
            WHERE tenant_id={Tenant} AND pr_id={f.Pr} AND business_revision={f.Head.Revision}
                AND control_version={f.Control.Version} AND last_submission={submission}
                AND approval_round={f.Control.Round} AND document_state='SUBMITTED' AND approval={f.Head.Approval}
            """,ct);
        Need(changed==1,"VERSION_CHANGED",412);
    }

    private async Task<(Frame Frame,string? Issue)> SubmittedPolicy(Frame f,Guid starter,byte[] eligibility,CancellationToken ct)
    {
        using var document=JsonDocument.Parse(eligibility);
        var reviewed=document.RootElement.GetProperty("request").GetProperty("reviewedPolicy");
        var policy=Parse<PrNativeRef>(reviewed);
        if (policy.Owner!="Main Procurement Policy" || string.IsNullOrWhiteSpace(policy.Version)
            || !Guid.TryParseExact(policy.Id,"D",out var id) || id==Guid.Empty) throw Error("ORIGINAL_UNAVAILABLE",503);
        // 送审原件确定政策编号。按原送审人和申请范围锁定现行版本，不借用送审人的操作权限。
        var revision=await db.Database.SqlQuery<string>($"""
            SELECT revision AS "Value" FROM cp6_main_owner_v1.pr_access_for({Tenant},{starter})
            WHERE legal={f.Head.Legal} AND site={f.Head.Site} AND policy_id={id} AND valid_until>clock_timestamp()
            """).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(revision)) return (f,"SOURCE_VERIFICATION_RESTRICTED");
        if (revision!=policy.Version) return (f,"POLICY_CHANGED");
        return (f with { Grant=f.Grant with { Policy=id,Revision=revision } },null);
    }

    internal Task<JsonElement> ApplyDecision(Guid eventId,CancellationToken ct) => Run(null,true,async (a,t)=>
    {
        var grant=MachineGrant(null,"APPLY",clock.GetUtcNow());
        Need(grant.Principal==a.Actor.UserId && grant.Scope.EnvironmentId==a.Environment,"NOT_AUTHORIZED",403);
        var f=await FrameFor(a,grant.Pr,t);
        var row=await EventRow(f.Pr,eventId,t) ?? throw Error("NOT_FOUND",404);
        var incoming=ApprovalDecisionWireV2.Parse(row.Body).Value;
        var (sent,eligibility)=await FrozenRound(a.Environment,f.Pr,incoming.SubmissionId,t);
        var permitted=grant.CanApply && Can(a,"approval.apply") && a.FieldDecision.Fields["Request"].CanWrite
            && a.FieldDecision.Fields["Source"].CanWrite;
        var current=CurrentRound(f,sent);
        var submitted=current && f.Head.Approval=="SUBMITTED" && RowVersion(f.Pr,f.Control.Version)==sent.BusinessSubmittedRowVersion;
        Option[] options=[];
        PlanReview? plan=null;
        string? policyIssue=null;
        if (submitted && permitted && incoming.Decision=="APPROVED")
        {
            (f,policyIssue)=await SubmittedPolicy(f,sent.StarterId,eligibility,t);
            if (policyIssue==null)
            {
                options=await Options(f.Grant,t);
                if (f.Head.Kind!="MANUAL") plan=await CheckPlanRegistry(a,f.Grant,f.Pr,t);
            }
        }
        await LockApplication(row.Stream,t);
        await LockRevision(f,t);
        var history=await History(f.Pr,null,row.Stream,t) ?? throw Error("ORIGINAL_UNAVAILABLE",503);
        a.RequireUntil(grant.Until);
        a.FinalCheck=now=>Need(MachineGrant(null,"APPLY",now)==grant,"NOT_AUTHORIZED",403);
        if (row.Seq>history.Continuous)
            return Element(new { application="GAP",expectedNextSequence=Sequence(history.Continuous+1) });
        var e=history.First;
        var previous=(await Chain(history,t)).LastOrDefault();
        if (previous!=null && previous.Application!="BLOCKED") return Wire(previous);
        Need(SameDecision(e,incoming) && e.SubmissionId==sent.SubmissionId && e.Subject==sent.Subject
            && e.Scope==sent.Scope && e.RoundId==sent.RoundId && e.Policy==sent.Policy
            && history.Stream.Instance==e.InstanceId && history.Stream.Decision==e.DecisionId,"ORIGINAL_UNAVAILABLE",503);
        var outcome="APPLIED";
        string? reason=null;
        var appliedCode=e.Decision;
        var withdrawing=e.Decision=="WITHDRAWN";
        var pending=f.Head.Approval=="WITHDRAW_PENDING";
        if (!current || Binding(f.Pr,f.Head.Revision,f.Head.Body).Unit!=history.Stream.Unit
            || (!withdrawing && !pending && !submitted))
        {
            outcome="STALE";
            reason="SUBMISSION_SUPERSEDED";
        }
        else if (!permitted) reason="NOT_AUTHORIZED";
        else if (withdrawing || pending)
        {
            var stored=await Withdrawal(e.SubmissionId,t);
            if (!pending || stored==null || stored.SubmissionId!=sent.SubmissionId || stored.Scope!=sent.Scope
                || stored.Fact.Subject!=e.Subject || stored.Fact.PolicyRef!=e.Policy.Ref
                || stored.Fact.BusinessBeforeRowVersion!=sent.BusinessSubmittedRowVersion
                || stored.Fact.BusinessAfterRowVersion!=RowVersion(f.Pr,f.Control.Version)
                || withdrawing && (stored.Fact.Reason!=e.Reason || !JsonElement.DeepEquals(Wire(stored.Fact.Actor),e.TerminalActor)))
            {
                outcome="CONFLICT";
                reason="WITHDRAW_FACT_MISMATCH";
            }
            else if (!withdrawing)
            {
                // 本地撤回已先提交。OA 的另一种终态只结束等待，不能覆盖本地选择。
                outcome="STALE";
                reason="WITHDRAWAL_WON";
            }
        }
        else if (e.Decision=="REJECTED")
        {
            // 驳回不授予业务权利，仅按原轮的隔离名单记录办理事实。
            var actor=e.TerminalActor;
            var independent=actor.GetProperty("kind").GetString()=="HUMAN_TASK"
                && !sent.SeparationSubjectIds.Contains(actor.GetProperty("actualHandlerId").GetGuid())
                && !sent.SeparationSubjectIds.Contains(actor.GetProperty("decisionPrincipalId").GetGuid());
            if (!independent) appliedCode="REJECTED_NOT_INDEPENDENT";
        }
        else if (policyIssue!=null) reason=policyIssue;
        else
        {
            var check=await Assess(a,f,options,plan,t,starter:sent.StarterId);
            var actor=e.TerminalActor;
            if (actor.GetProperty("kind").GetString()!="HUMAN_TASK") reason="INDEPENDENT_APPROVER_REQUIRED";
            else
            {
                var actual=actor.GetProperty("actualHandlerId").GetGuid();
                var principal=actor.GetProperty("decisionPrincipalId").GetGuid();
                if (new[]{actual,principal}.Any(user=>check.Request.SeparationSubjects.Contains(user) ||
                    sent.SeparationSubjectIds.Contains(user))) reason="INDEPENDENT_APPROVER_REQUIRED";
                else if (check.Proof==null) reason="APPROVAL_SOURCE_MISSING";
                else if (actual!=check.Proof.Reviewer || principal!=actual) reason="APPROVER_AUTHORITY_CHANGED";
                else if (check.Policy!=sent.Policy
                    || !check.Request.SeparationSubjects.SequenceEqual(sent.SeparationSubjectIds))
                    reason="POLICY_CHANGED";
                else reason=check.Blockers.FirstOrDefault(x=>x is not ("DOCUMENT_NOT_DRAFT" or "APPROVAL_NOT_READY"));
            }
            if (reason==null)
            {
                var bytes=Canonical(Element(check.Proof!));
                a.RequireUntil(check.Proof!.Until);
                a.FinalCheck=now=>
                {
                    Need(MachineGrant(null,"APPLY",now)==grant,"NOT_AUTHORIZED",403);
                    var latest=Workflow.Resolve(check.Request);
                    Need(latest!=null && latest.Until>now && bytes.AsSpan().SequenceEqual(Canonical(Element(latest))),
                        "APPROVAL_AUTHORITY_CHANGED",409);
                };
            }
        }
        if (outcome=="APPLIED" && reason!=null) outcome="BLOCKED";
        if (previous!=null && outcome=="BLOCKED" && previous.OutcomeCode==reason) return Wire(previous);
        var closeWithdrawal=reason=="WITHDRAWAL_WON";
        if (outcome=="APPLIED" || closeWithdrawal)
        {
            var state=withdrawing || closeWithdrawal ? "DRAFT" : e.Decision;
            var approval=closeWithdrawal ? "WITHDRAWN" : e.Decision=="APPROVED" ? "APPLIED" : e.Decision;
            await AdvanceRound(f,e.SubmissionId,state,approval,t);
        }
        return await RecordApplication(a,f,history,previous,outcome,reason??appliedCode,outcome=="APPLIED" || closeWithdrawal,t);
    },ct);

    private async Task<JsonElement> RecordApplication(Access a,Frame f,DecisionHistory history,
        ApprovalApplicationReceiptV2? previous,string outcome,string reason,bool advanced,CancellationToken ct)
    {
        var e=history.First;
        var id=Guid.NewGuid();
        var number=previous==null ? 1L : long.Parse(previous.ReceiptRevision,System.Globalization.CultureInfo.InvariantCulture)+1;
        var version=Sequence(number);
        var now=clock.GetUtcNow();
        var applied=outcome=="APPLIED";
        Guid? handler=a.Actor.UserId;
        ApprovalRefV2? execution=null;
        if (applied && e.Decision=="REJECTED")
        {
            handler=e.TerminalActor.TryGetProperty("actualHandlerId",out var actual) ? actual.GetGuid() : null;
            if (handler==null) execution=Parse<ApprovalRefV2>(e.TerminalActor.GetProperty("executionAuthorizationRef"));
        }
        var reference=new ApprovalRefV2(e.ConsumerOwner,id.ToString("D"),version);
        var receipt=ApprovalApplicationReceiptWireV2.Seal(new("oa.app/2.0",e.Scope,id,history.Stream.Id,version,
            Guid.NewGuid(),e.ConsumerOwner,e.SubmissionId,e.InstanceId,e.DecisionId,e.PayloadDigest,e.Subject,
            "AUTHORIZE_PR_REVISION",outcome,reason,applied ? now : null,handler,execution,applied ? reference : null,
            applied ? version : null,Sequence(f.Head.Revision),reference,previous?.ReceiptId,now,ApprovalCanonicalV2.Digest([])));
        var bytes=ApprovalCanonicalV2.Bytes(receipt);
        var result=Wire(ApprovalApplicationReceiptWireV2.Parse(bytes));
        var hash=previous==null ? null : SHA256.HashData(ApprovalCanonicalV2.Bytes(previous));
        await new MainOwnerOperationJournalV1(db).Store("MainProcurement/PR/APPLY","oa.app/2.0",id,a.Actor.UserId,
            history.Rows[0].Body,result,[f.Pr],new { action=receipt.Action,actor=a.Actor.UserId,tenant=Tenant,pr=f.Pr,
                e.EventId,e.DecisionId,e.TerminalActor,e.SubmissionId,e.Decision,outcome,reason,receipt.PayloadDigest,
                nonIndependent=reason=="REJECTED_NOT_INDEPENDENT",
                before=RowVersion(f.Pr,f.Control.Version),after=RowVersion(f.Pr,f.Control.Version+(advanced ? 1 : 0)) },ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_outbox VALUES({Tenant},{receipt.ReceiptEventId},{f.Pr},{bytes});
            INSERT INTO cp6_main_owner_v1.pr_application_receipts
              (tenant_id,stream_id,receipt_revision,receipt_id,event_id,pr_id,revision,decision,application,original,previous_id,previous_hash)
              VALUES({Tenant},{history.Stream.Id},{number},{id},{receipt.ReceiptEventId},{f.Pr},{history.Stream.Revision},
                {e.Decision},{outcome},{bytes},{previous?.ReceiptId},{hash})
            """,ct);
        return result;
    }
}
