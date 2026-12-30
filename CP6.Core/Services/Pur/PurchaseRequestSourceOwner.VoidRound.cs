using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record VoidRoundInput(string CommandId,string Reason,string BlockedReceiptId);

    private static bool CanReturn(Access a,Frame f) => Can(a,"withdraw") && f.Grant.Draft
        && a.FieldDecision.Fields["Request"].CanWrite && a.FieldDecision.Fields["Source"].CanWrite;

    private bool BlockedApproval(Frame f,ApprovalSubmitCommandV2 sent,DecisionHistory history,
        ApprovalApplicationReceiptV2? latest) =>
        CurrentRound(f,sent) && f.Head.Approval=="SUBMITTED" && RowVersion(f.Pr,f.Control.Version)==sent.BusinessSubmittedRowVersion
        && history.Continuous>0 && history.First.Decision=="APPROVED" && latest is { Application:"BLOCKED" }
        && latest.SubmissionId==sent.SubmissionId && latest.Subject==sent.Subject && latest.Scope==sent.Scope
        && history.First.Policy==sent.Policy && history.First.RoundId==sent.RoundId;

    internal Task<JsonElement> VoidRound(Guid pr,string header,string tag,JsonElement body,CancellationToken ct,bool inspect=false)
    {
        var input=Parse<VoidRoundInput>(body);
        var id=Id(input.CommandId);
        var blocked=Id(input.BlockedReceiptId);
        Need(header==id.ToString("D"),"IDEMPOTENCY_KEY_INVALID",400);
        var canonical=Canonical(body);
        return ObserveCommit(id,null,canonical,()=>Run(null,!inspect,async (a,t)=>
        {
            var f=await FrameFor(a,pr,t);
            Need(CanReturn(a,f),"NOT_FOUND",404);
            if (!inspect) await LockChange(id,t);
            if (await FindChange(id,t) is { } prior)
            {
                var saved=await ChangeResult(a,f,id,prior,t);
                Need(prior.Kind=="VOID_ROUND" && saved.GetProperty("ifMatch").GetString()==tag
                    && canonical.AsSpan().SequenceEqual(Canonical(JsonSerializer.Deserialize<JsonElement>(prior.Body))),
                    "INTENT_PAYLOAD_CONFLICT",409);
                return saved;
            }
            Need(!string.IsNullOrWhiteSpace(input.Reason) && input.Reason.Length<=500);
            var before=RowVersion(pr,f.Control.Version);
            Need(tag=="\""+before+"\"","VERSION_CHANGED",412);
            var submission=f.Control.Last ?? throw Error("NOT_BLOCKED",409);
            var sent=await FrozenSubmission(a.Environment,pr,submission,t);
            var history=await History(pr,submission,null,t) ?? throw Error("NOT_BLOCKED",409);
            if (!inspect)
            {
                await LockApplication(history.Stream.Id,t);
                await LockRevision(f,t);
            }
            var latest=(await Chain(history,t)).LastOrDefault();
            Need(BlockedApproval(f,sent,history,latest),"NOT_BLOCKED",409);
            // 阻断原因变更也会追加回执，即使申请头版本没有变化。
            Need(latest!.ReceiptId==blocked,"BLOCKED_RECEIPT_CHANGED",409);
            if (inspect) return Element(new { commandId=id,prId=pr,outcome="NOT_OBSERVED",provesNoEffect=false,
                eligibility="UNDETERMINED",request=body,ifMatch=tag });

            a.FinalCheck=_=>{};
            await AdvanceRound(f,submission,"DRAFT","STALE",t);
            var receipt=await RecordApplication(a,f,history,latest,"STALE","ROUND_VOIDED",true,t);
            var outboxId=receipt.GetProperty("receiptEventId").GetGuid();
            var after=RowVersion(pr,f.Control.Version+1);
            var now=clock.GetUtcNow();
            var recordedAt=Now(now);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_changes VALUES
                    ({Tenant},{id},{a.Actor.UserId},{pr},{f.Head.Revision},'VOID_ROUND',{Raw(body)},{now})
                """,t);
            var result=Element(new { commandId=id,prId=pr,outcome="SUCCEEDED",replayed=false,effect="PR_ROUND_VOIDED",
                submissionId=submission,latest.InstanceId,round=sent.RoundId,outboxId,ifMatch=tag,
                resource=new { kind="REQUEST",id=pr,businessRevision=sent.Subject.BusinessRevision,rowVersion=after },
                request=body,errorCode=(string?)null,recordedAt,queryRef=ChangeQuery(id,pr) });
            await new MainOwnerOperationJournalV1(db).Store(Journal(a.Environment,a.Actor.UserId,"VOID_ROUND"),Manual,id,
                a.Actor.UserId,canonical,result,[pr],new { action="VOID_ROUND",tenant=Tenant,actor=a.Actor.UserId,pr,id,
                    recordedAt,before,after,submission,latest.DecisionId,blocked,latest.OutcomeCode,input.Reason,outboxId },t);
            return result;
        },ct),pr);
    }
}
