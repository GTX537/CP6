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

    internal Task<JsonElement> ApplyDecision(Guid eventId,CancellationToken ct) => Run(null,true,async (a,t)=>
    {
        var grant=MachineGrant(null,"APPLY",clock.GetUtcNow());
        Need(grant.Principal==a.Actor.UserId && grant.Scope.EnvironmentId==a.Environment,"NOT_AUTHORIZED",403);
        var f=await FrameFor(a,grant.Pr,t,"approval.read");
        var row=await EventRow(f.Pr,eventId,t) ?? throw Error("NOT_FOUND",404);
        var options=await Options(f.Grant,t);
        var plan=f.Head.Kind=="PLAN" ? await CheckPlanRegistry(a,f.Grant,f.Pr,t) : null;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({Tenant+"/pr/apply/"+row.Stream},0))
            """,t);
        await LockRevision(f,t);
        var history=await History(f.Pr,null,row.Stream,t) ?? throw Error("ORIGINAL_UNAVAILABLE",503);
        a.RequireUntil(grant.Until);
        a.FinalCheck=now=>Need(MachineGrant(null,"APPLY",now)==grant,"NOT_AUTHORIZED",403);
        if (row.Seq>history.Continuous)
            return Element(new { application="GAP",expectedNextSequence=Sequence(history.Continuous+1) });
        var e=history.First;
        var sent=await FrozenSubmission(a.Environment,f.Pr,e.SubmissionId,t);
        var previous=(await Chain(history,t)).LastOrDefault();
        if (previous!=null && previous.Application!="BLOCKED") return Wire(previous);
        Need(e.Subject==sent.Subject && e.Scope==sent.Scope && e.RoundId==sent.RoundId && e.Policy==sent.Policy
            && history.Stream.Instance==e.InstanceId && history.Stream.Decision==e.DecisionId,"ORIGINAL_UNAVAILABLE",503);
        var outcome="APPLIED";
        string? reason=null;
        var withdrawing=e.Decision=="WITHDRAWN";
        var current=Binding(f.Pr,f.Head.Revision,f.Head.Body);
        if (f.Control.Last!=e.SubmissionId || Sequence(f.Control.Round)!=e.RoundId || current.Subject!=e.Subject
            || current.Unit!=history.Stream.Unit || f.Head.State!="SUBMITTED"
            || (!withdrawing && (f.Head.Approval!="SUBMITTED" || RowVersion(f.Pr,f.Control.Version)!=sent.BusinessSubmittedRowVersion)))
        {
            outcome="STALE";
            reason="SUBMISSION_SUPERSEDED";
        }
        else if (!grant.CanApply || !Can(a,"approval.apply") || !a.FieldDecision.Fields["Request"].CanWrite
            || !a.FieldDecision.Fields["Source"].CanWrite) reason="NOT_AUTHORIZED";
        else if (withdrawing)
        {
            var stored=await Withdrawal(e.SubmissionId,t);
            if (f.Head.Approval!="WITHDRAW_PENDING" || stored==null || stored.Fact.Reason!=e.Reason
                || stored.Fact.Subject!=e.Subject || stored.Fact.PolicyRef!=e.Policy.Ref
                || stored.Fact.BusinessAfterRowVersion!=RowVersion(f.Pr,f.Control.Version)
                || !JsonElement.DeepEquals(Wire(stored.Fact.Actor),e.TerminalActor))
            {
                outcome="CONFLICT";
                reason="WITHDRAW_FACT_MISMATCH";
            }
        }
        else
        {
            var check=await Assess(a,f,options,plan,t,starter:sent.StarterId);
            var reviewed=await db.Database.SqlQuery<string>($"""
                SELECT (convert_from(eligibility,'UTF8')::jsonb->'request'->'reviewedPolicy')::text AS "Value"
                FROM cp6_main_owner_v1.pr_submissions WHERE tenant_id={Tenant} AND submission_id={sent.SubmissionId}
                """).SingleAsync(t);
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
                else if (check.Policy!=sent.Policy || !Equal(reviewed,check.Request.ReviewedPolicy)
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
        if (outcome=="APPLIED")
        {
            var state=withdrawing ? "DRAFT" : e.Decision;
            var approval=e.Decision=="APPROVED" ? "APPLIED" : e.Decision;
            var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_heads SET control_version=control_version+1,
                    document_state={state},approval={approval}
                WHERE tenant_id={Tenant} AND pr_id={f.Pr} AND business_revision={f.Head.Revision}
                    AND control_version={f.Control.Version} AND last_submission={e.SubmissionId}
                    AND approval_round={f.Control.Round} AND document_state='SUBMITTED' AND approval={f.Head.Approval}
                """,t);
            Need(changed==1,"VERSION_CHANGED",412);
        }
        return await RecordApplication(a,f,history,previous,outcome,reason??e.Decision,t);
    },ct);

    private async Task<JsonElement> RecordApplication(Access a,Frame f,DecisionHistory history,
        ApprovalApplicationReceiptV2? previous,string outcome,string reason,CancellationToken ct)
    {
        var e=history.First;
        var id=Guid.NewGuid();
        var number=previous==null ? 1L : long.Parse(previous.ReceiptRevision,System.Globalization.CultureInfo.InvariantCulture)+1;
        var version=Sequence(number);
        var now=clock.GetUtcNow();
        var applied=outcome=="APPLIED";
        var reference=new ApprovalRefV2(e.ConsumerOwner,id.ToString("D"),version);
        var receipt=ApprovalApplicationReceiptWireV2.Seal(new("oa.app/2.0",e.Scope,id,history.Stream.Id,version,
            Guid.NewGuid(),e.ConsumerOwner,e.SubmissionId,e.InstanceId,e.DecisionId,e.PayloadDigest,e.Subject,
            "AUTHORIZE_PR_REVISION",outcome,reason,applied ? now : null,a.Actor.UserId,null,applied ? reference : null,
            applied ? version : null,Sequence(f.Head.Revision),reference,previous?.ReceiptId,now,ApprovalCanonicalV2.Digest([])));
        var bytes=ApprovalCanonicalV2.Bytes(receipt);
        var result=Wire(ApprovalApplicationReceiptWireV2.Parse(bytes));
        var hash=previous==null ? null : SHA256.HashData(ApprovalCanonicalV2.Bytes(previous));
        await new MainOwnerOperationJournalV1(db).Store("MainProcurement/PR/APPLY","oa.app/2.0",id,a.Actor.UserId,
            history.Rows[0].Body,result,[f.Pr],new { action=receipt.Action,actor=a.Actor.UserId,tenant=Tenant,pr=f.Pr,
                e.EventId,e.DecisionId,e.TerminalActor,e.SubmissionId,e.Decision,outcome,reason,receipt.PayloadDigest,
                before=RowVersion(f.Pr,f.Control.Version),after=RowVersion(f.Pr,f.Control.Version+(applied ? 1 : 0)) },ct);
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
