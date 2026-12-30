using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record WithdrawInput(string CommandId,string Reason);
    private async Task<ApprovalWithdrawCommandV2?> Withdrawal(Guid submission,CancellationToken ct)
    {
        var bytes=await db.Database.SqlQuery<byte[]>($"""
            SELECT w.original AS "Value" FROM cp6_main_owner_v1.pr_withdrawals w
            JOIN cp6_main_owner_v1.pr_outbox o USING(tenant_id,pr_id,event_id)
            WHERE w.tenant_id={Tenant} AND w.submission_id={submission} AND w.original=o.body
            """).SingleOrDefaultAsync(ct);
        return bytes==null ? null : ApprovalWithdrawalWireV2.Parse(bytes).Value;
    }

    private static bool MatchesContext(ApprovalWithdrawContextV2? observation,ApprovalSubmitCommandV2 submission) =>
        observation!=null && observation.SubmissionId==submission.SubmissionId && observation.Subject==submission.Subject
        && observation.PolicyRef==submission.Policy.Ref && observation.InstanceId is { } instance && instance!=Guid.Empty
        && observation.WorkflowState is "RUNNING" or "SUSPENDED" or "RETURNED" && observation.CanRelayWithdraw
        && observation.DisabledReasons.Length==0 && !string.IsNullOrEmpty(observation.SubmissionRowVersion)
        && Convert.TryFromBase64String(observation.SubmissionRowVersion,new byte[8],out var size) && size==8;

    internal Task<JsonElement> Withdraw(Guid pr,string header,string tag,JsonElement body,CancellationToken ct,bool inspect=false)
    {
        var input=Parse<WithdrawInput>(body);
        var id=Id(input.CommandId);
        Need(header==id.ToString("D"),"IDEMPOTENCY_KEY_INVALID",400);
        var canonical=Canonical(body);
        return ObserveCommit(id,null,canonical,()=>Run(null,!inspect,async (a,t)=>
        {
            var f=await FrameFor(a,pr,t,"approval.read");
            if (!inspect)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    SELECT pg_advisory_xact_lock(hashtextextended({Tenant.ToString("D")+"/pur.pr/change/"+id.ToString("D")},0))
                    """,t);
            if (await FindChange(id,t) is { } prior)
            {
                var saved=await ChangeResult(a,f,id,prior,t);
                Need(prior.Kind=="WITHDRAW" && saved.GetProperty("ifMatch").GetString()==tag &&
                    canonical.AsSpan().SequenceEqual(Canonical(JsonSerializer.Deserialize<JsonElement>(prior.Body))),
                    "INTENT_PAYLOAD_CONFLICT",409);
                return saved;
            }
            Need(Can(a,"withdraw") && f.Grant.Draft,"NOT_AUTHORIZED",403);
            Fields(a,true,"Request","Source");
            Need(!string.IsNullOrWhiteSpace(input.Reason) && input.Reason.Length<=500);
            var submission=f.Control.Last ?? throw Error("NOT_SUBMITTED",409);
            var sent=await FrozenSubmission(a.Environment,pr,submission,t);
            Need(sent.StarterId==a.Actor.UserId,"NOT_AUTHORIZED",403);
            var context=Workflow.Context(submission,a.Actor.UserId);
            if (!inspect) await LockRevision(f,t);
            Need(f.Head.State=="SUBMITTED" && f.Head.Approval=="SUBMITTED" &&
                await History(pr,submission,null,t)==null && context?.WorkflowState is not ("APPROVED" or "REJECTED" or "WITHDRAWN"),
                "ALREADY_DECIDED",409);
            var before=RowVersion(pr,f.Control.Version);
            Need(tag=="\""+before+"\"" && sent.BusinessSubmittedRowVersion==before && sent.RoundId==Sequence(f.Control.Round)
                && sent.Subject==Binding(pr,f.Head.Revision,f.Head.Body).Subject,"VERSION_CHANGED",412);
            Need(MatchesContext(context,sent),"WITHDRAW_CONTEXT_UNAVAILABLE",409);
            var observed=ApprovalCanonicalV2.Bytes(context!);
            a.FinalCheck=_=>
            {
                var latest=Workflow.Context(submission,a.Actor.UserId);
                Need(latest!=null && observed.AsSpan().SequenceEqual(ApprovalCanonicalV2.Bytes(latest)),"VERSION_CHANGED",412);
            };
            if (inspect) return Element(new { commandId=id,prId=pr,outcome="NOT_OBSERVED",provesNoEffect=false,
                eligibility="UNDETERMINED",request=body,ifMatch=tag });
            var now=clock.GetUtcNow();
            var after=RowVersion(pr,f.Control.Version+1);
            var owner=sent.Subject.BusinessOwner;
            var reference=new ApprovalRefV2(owner,id.ToString("D"),"1");
            var actor=new ApprovalWithdrawalActorV2("SUBMITTER_WITHDRAWAL",id,a.Actor.UserId,a.Actor.UserId,null,null,null,
                reference,new("IAM",a.Actor.UserId.ToString("D"),f.Grant.Revision),now);
            var fact=new ApprovalWithdrawalFactV2("oa.app.withdrawal-fact/1.0",sent.Scope,owner,reference,id,
                ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(new ApprovalUserWithdrawV2(id,input.Reason))),
                submission,sent.Subject,sent.Policy.Ref,before,after,now,actor,input.Reason);
            var outboxId=Guid.NewGuid();
            var command=new ApprovalWithdrawCommandV2("oa.app.withdraw/2.0",sent.Scope,owner,Guid.NewGuid(),outboxId,
                submission,fact,ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(fact)));
            var original=ApprovalWithdrawalWireV2.Parse(ApprovalCanonicalV2.Bytes(command)).Canonical;
            var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_heads SET control_version=control_version+1,approval='WITHDRAW_PENDING'
                WHERE tenant_id={Tenant} AND pr_id={pr} AND business_revision={f.Head.Revision}
                  AND control_version={f.Control.Version} AND last_submission={submission} AND approval_round={f.Control.Round}
                  AND document_state='SUBMITTED' AND approval='SUBMITTED'
                """,t);
            Need(changed==1,"VERSION_CHANGED",412);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_changes VALUES({Tenant},{id},{a.Actor.UserId},{pr},{f.Head.Revision},'WITHDRAW',{Raw(body)},{now});
                INSERT INTO cp6_main_owner_v1.pr_outbox VALUES({Tenant},{outboxId},{pr},{original});
                INSERT INTO cp6_main_owner_v1.pr_withdrawals VALUES({Tenant},{pr},{submission},{id},{outboxId},
                  {context!.SubmissionRowVersion},{original})
                """,t);
            var recordedAt=Now(now);
            var result=Element(new { commandId=id,prId=pr,outcome="PENDING",replayed=false,effect="PR_WITHDRAW_REQUESTED",
                submissionId=submission,context.InstanceId,round=sent.RoundId,outboxId,ifMatch=tag,
                resource=new { kind="REQUEST",id=pr,businessRevision=sent.Subject.BusinessRevision,rowVersion=after },
                request=body,errorCode=(string?)null,recordedAt,queryRef=ChangeQuery(id,pr) });
            await new MainOwnerOperationJournalV1(db).Store(Journal(a.Environment,a.Actor.UserId,"WITHDRAW"),Manual,id,
                a.Actor.UserId,canonical,result,[pr],new { action="WITHDRAW",tenant=Tenant,actor=a.Actor.UserId,pr,id,recordedAt,
                    before,after,submission,command.FactDigest,outboxId,context.InstanceId,context.SubmissionRowVersion },t);
            return result;
        },ct),pr);
    }
}
