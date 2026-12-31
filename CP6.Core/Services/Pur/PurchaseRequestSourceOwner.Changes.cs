using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

internal sealed record PrReviseCommand(string Schema,string CommandId,string ExpectedRowVersion,string ExpectedBusinessRevision,
    string Reason,PrRevisionContent Content);
internal sealed record PrRevisionContent(PrNativeRef? RequesterRef,PrNativeRef? DepartmentRef,string RequestDate,
    string? Remarks,JsonElement[] Lines);
internal sealed record PrSubmitCommand(string Schema,string CommandId,string ExpectedRowVersion,string ExpectedBusinessRevision,
    string PolicyLocator,string Reason);
internal sealed class PrVersionConflict(string version,string[] differences) : Exception("VERSION_CHANGED")
{
    internal string Current { get; }=version;
    internal string[] Differences { get; }=differences;
}

public sealed partial class PurchaseRequestSourceOwner
{
    private static string ChangeQuery(Guid id,Guid? target) => Query(id,false) +
        (target is { } pr ? "?prId=" + pr.ToString("D") : "");

    private sealed record ChangeRow(Guid Actor,Guid Pr,string Kind,byte[] Body);
    private Task LockChange(Guid command,CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({Tenant.ToString("D")+"/pur.pr/change/"+command.ToString("D")},0))
            """,ct);

    private Task<ChangeRow?> FindChange(Guid command,CancellationToken ct) => db.Database.SqlQuery<ChangeRow>($"""
        SELECT subject AS "Actor",pr_id AS "Pr",kind AS "Kind",request_bytes AS "Body"
        FROM cp6_main_owner_v1.pr_changes WHERE tenant_id={Tenant} AND command_id={command}
        """).SingleOrDefaultAsync(ct);

    private async Task<JsonElement> ChangeResult(Access a,Frame f,Guid command,ChangeRow change,CancellationToken ct)
    {
        Need(await CanReadChange(a,f,command,change,ct),"NOT_FOUND",404);
        if(change.Kind is BatchKind or GroupKind) await BatchAccess(a,f.Pr,ct);
        if (change.Kind is "RESTRUCTURE" or "CANCEL" or "CANCEL_LINE")
            return await MovementOriginal(a,f,command,change,ct);
        var original=await new MainOwnerOperationJournalV1(db).ReadCommitted(Journal(a.Environment,change.Actor,change.Kind),command,ct);
        Need(original?.Actor==change.Actor && original.Objects.SequenceEqual([f.Pr]) &&
            MainOwnerOperationJournalV1.Matches(original,Canonical(JsonSerializer.Deserialize<JsonElement>(change.Body))),
            "ORIGINAL_UNAVAILABLE",503);
        var result=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(original!.Result)!;
        result["replayed"]=Element(true);
        return Element(result);
    }
    internal Task<JsonElement> ChangeOriginal(Guid pr,Guid command,CancellationToken ct) => Run(null,false,async (a,t) =>
    {
        var f=await FrameFor(a,pr,t);
        var row=await FindChange(command,t);
        return row==null || !await CanReadChange(a,f,command,row,t) ? Missing(command,false,pr) : await ChangeResult(a,f,command,row,t);
    },ct);

    private async Task LockRevision(Frame f,CancellationToken ct,bool participant=false)
    {
        // 一次按根排序，再按份额排序。多条计划分配指向同一根时也只锁该根一次。
        if(participant)
        {
            var grants=await db.Database.SqlQuery<Guid>($"""
                SELECT grant_id AS "Value" FROM cp6_main_owner_v1.pr_assignments
                WHERE tenant_id={Tenant} AND pr_id={f.Pr} AND revision={f.Head.Revision}
                """).ToArrayAsync(ct);
            await HoldClaimRoots(grants,ct);
        }
        else await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT r.root_id FROM cp6_main_owner_v1.pr_roots r WHERE r.tenant_id={Tenant} AND r.root_id IN
              (SELECT s.root_id FROM cp6_main_owner_v1.pr_assignments x JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
               WHERE x.tenant_id={Tenant} AND x.pr_id={f.Pr} AND x.revision={f.Head.Revision})
              ORDER BY r.root_id FOR UPDATE
            """,ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT s.grant_id FROM cp6_main_owner_v1.pr_shares s JOIN cp6_main_owner_v1.pr_assignments x USING(tenant_id,grant_id)
              WHERE x.tenant_id={Tenant} AND x.pr_id={f.Pr} AND x.revision={f.Head.Revision} ORDER BY s.grant_id FOR UPDATE OF s;
            SELECT pr_id FROM cp6_main_owner_v1.pr_heads WHERE tenant_id={Tenant} AND pr_id={f.Pr} FOR UPDATE
            """,ct);
    }

    internal Task<JsonElement> Change(Guid pr,string header,JsonElement raw,bool submit,CancellationToken ct,bool inspect=false)
    {
        var revise=submit ? null : Parse<PrReviseCommand>(raw);
        if (revise!=null && revise.Content.Lines.Any(IsCancellation))
        {
            Need(revise.Content.Lines.All(IsCancellation));
            return Cancel(pr,header,raw,ct,inspect,revise);
        }
        var send=submit ? Parse<PrSubmitCommand>(raw) : null;
        var command=Id(send?.CommandId ?? revise!.CommandId);
        Need(header==command.ToString("D"),"IDEMPOTENCY_KEY_INVALID",400);
        var kind=submit ? "SUBMIT" : "REVISE";
        var canonical=Canonical(raw);
        return ObserveCommit(command,null,canonical,()=>Run(null,!inspect,async (a,t)=>
        {
            var f=await FrameFor(a,pr,t);
            var h=f.Head;
            if (!inspect) await LockChange(command,t);
            if (await FindChange(command,t) is { } prior)
            {
                var original=await ChangeResult(a,f,command,prior,t);
                Need(prior.Kind==kind && canonical.AsSpan().SequenceEqual(Canonical(JsonSerializer.Deserialize<JsonElement>(prior.Body))),
                    "INTENT_PAYLOAD_CONFLICT",409);
                return original;
            }
            Need(Can(a,submit ? "approval.submit" : "revise") && (!submit || Can(a,"approval.read")) && f.Grant.Draft,
                "NOT_AUTHORIZED",403);
            Fields(a,true,"Request","Source");
            var reason=send?.Reason ?? revise!.Reason;
            Need((send?.Schema ?? revise!.Schema)==Manual && !string.IsNullOrWhiteSpace(reason) && reason.Length<=500);
            var expected=send?.ExpectedBusinessRevision ?? revise!.ExpectedBusinessRevision;
            var version=send?.ExpectedRowVersion ?? revise!.ExpectedRowVersion;
            if (expected!=Sequence(h.Revision) || version!=RowVersion(f.Pr,f.Control.Version))
            {
                var before=await db.Database.SqlQuery<byte[]>($"""
                    SELECT body AS "Value" FROM cp6_main_owner_v1.pr_revisions
                    WHERE tenant_id={Tenant} AND pr_id={pr} AND revision::text={expected}
                    """).SingleOrDefaultAsync(t);
                var diff=before==null ? ["businessRevision"] : Differences(JsonSerializer.Deserialize<JsonElement>(before),f.Content);
                throw new OrderPriceCorrectionException("VERSION_CHANGED",412,new PrVersionConflict(RowVersion(f.Pr,f.Control.Version),diff));
            }
            Need(h.State is "DRAFT" or "REJECTED" && h.Approval is "NOT_SUBMITTED" or "REJECTED" or "WITHDRAWN" or "STALE",
                "DOCUMENT_NOT_DRAFT",409);
            var options=await Options(f.Grant,t);
            var plan=h.Kind=="MANUAL" ? null : await CheckPlanRegistry(a,f.Grant,pr,t);
            if (!inspect) await LockRevision(f,t);
            var check=await Assess(a,f,options,plan,t,revising:!submit);
            Need(!check.Blockers.Any(b=>b.StartsWith("SHARE_",StringComparison.Ordinal)),"SHARE_NOT_MOVABLE",409);
            var sourceError=check.Blockers.FirstOrDefault(b=>b.StartsWith("SOURCE_",StringComparison.Ordinal)
                || b is "ESTIMATE_STALE" or "SUPPLIER_STALE");
            if (sourceError!=null) throw Error(sourceError,422);
            var next=h.Revision+(submit ? 0 : 1);
            var control=f.Control.Version+1;
            var now=clock.GetUtcNow();
            var recordedAt=Now(now);
            var digest=Digest(h.Body);
            a.FinalCheck=_=>{};
            if (send!=null)
            {
                var proof=check.Proof ?? throw Error("NOT_CONFIGURED",503);
                Need(Id(send.PolicyLocator)==proof.Policy,"POLICY_CHANGED",409);
                if (check.Blockers.FirstOrDefault() is { } blocker) throw Error(blocker);
                var evidence=Canonical(Element(proof));
                a.FinalCheck=at=>
                {
                    var latest=ApprovalSource?.Resolve(check.Request);
                    Need(latest!=null && latest.Until>at && evidence.AsSpan().SequenceEqual(Canonical(Element(latest))),
                        "APPROVAL_AUTHORITY_CHANGED",409);
                };
            }
            else digest=await AppendRevision(a,f,revise!,check,options,inspect,t);

            // 查回只报告当前前提，未观察到永远不能证明迟到请求已失效。
            if (inspect) return Element(new { commandId=command,prId=pr,outcome="NOT_OBSERVED",provesNoEffect=false,
                eligibility="UNDETERMINED",request=raw });
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_changes(tenant_id,command_id,subject,pr_id,revision,kind,request_bytes,recorded_at)
                VALUES({Tenant},{command},{a.Actor.UserId},{pr},{next},{kind},{Raw(raw)},{now})
                """,t);
            Guid? submission=null;
            if (send!=null) submission=await Freeze(f,send,check,control,now,t);
            var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_heads SET business_revision={next},control_version={control},
                    document_state={(submit ? "SUBMITTED" : "DRAFT")},approval={(submit ? "SUBMITTED" : "NOT_SUBMITTED")},
                    approval_round={f.Control.Round+(submit ? 1 : 0)},last_submission={submission ?? f.Control.Last}
                WHERE tenant_id={Tenant} AND pr_id={pr} AND business_revision={h.Revision} AND control_version={f.Control.Version}
                    AND document_state={h.State} AND approval={h.Approval}
                """,t);
            Need(changed==1,"VERSION_CHANGED",412);
            var result=Element(new { commandId=command,prId=pr,outcome=submit ? "PENDING" : "SUCCEEDED",replayed=false,
                effect=submit ? "PR_SUBMITTED" : "PR_REVISED",submissionId=submission,round=submit ? Sequence(f.Control.Round+1) : null,
                resource=new { kind=submit ? "REQUEST" : "REVISION",id=pr,businessRevision=Sequence(next),rowVersion=RowVersion(pr,control) },
                request=raw,errorCode=(string?)null,recordedAt,queryRef=ChangeQuery(command,pr) });
            await new MainOwnerOperationJournalV1(db).Store(Journal(a.Environment,a.Actor.UserId,kind),Manual,command,
                a.Actor.UserId,canonical,result,[pr],new { action=kind,tenant=Tenant,actor=a.Actor.UserId,pr,command,recordedAt,
                    before=Digest(h.Body),after=digest,inputDigest=Digest(canonical),submission },t);
            return result;
        },ct),pr);
    }

    private async Task<Guid> Freeze(Frame f,PrSubmitCommand send,Appraisal check,long control,DateTimeOffset now,CancellationToken ct)
    {
        var binding=Binding(f.Pr,f.Head.Revision,f.Head.Body);
        var subject=binding.Subject;
        var proof=check.Proof!;
        var request=check.Request;
        var revision=new ApprovalRefV2(subject.BusinessOwner,subject.SubjectId,subject.BusinessRevision);
        var reviewed=request.ReviewedPolicy;
        // 原份额只记录建根时的版本。发生换版时，审批原文还须显式引用本次复核的来源政策。
        ApprovalRefV2[] references=check.Sources.Originals.Keys.Any(version=>version!=reviewed.Version)
            ? [revision,new(reviewed.Owner,reviewed.Id,reviewed.Version)] : [revision];
        var round=f.Control.Round+1;
        var oa=new ApprovalSubmitCommandV2("oa.app/2.0",new(request.Environment,Tenant),Id(send.CommandId),Guid.NewGuid(),
            subject,check.Policy!,Sequence(round),f.Control.Last,RowVersion(f.Pr,control),request.Actor,
            new("IAM",request.Actor.ToString("D"),f.Grant.Revision),request.SeparationSubjects,
            new("pur.pr.snapshot/1.0",Convert.ToBase64String(f.Head.Body),subject.ContentDigest,references),
            null,send.Reason,Guid.NewGuid(),now);
        Need(f.Head.Body.Length<=262144,"SNAPSHOT_SCHEMA_INVALID");
        var original=ApprovalSubmissionWireV2.Parse(ApprovalCanonicalV2.Bytes(oa)).Canonical;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_outbox VALUES({Tenant},{oa.OwnerOutboxId},{f.Pr},{original});
            INSERT INTO cp6_main_owner_v1.pr_submissions VALUES({Tenant},{f.Pr},{f.Head.Revision},{round},{oa.SubmissionId},
              {f.Control.Last},{oa.CommandId},{oa.OwnerOutboxId},{original},{Canonical(Element(proof))},{binding.Unit},{binding.Action})
            """,ct);
        return oa.SubmissionId;
    }

    private sealed record SubmissionRow(byte[] Original,byte[] Eligibility);

    internal Task<byte[]> Submission(Guid pr,Guid submission,CancellationToken ct) => Run(null,false,async (a,t)=>
    {
        await FrameFor(a,pr,t,"approval.read");
        return ApprovalCanonicalV2.Bytes(await FrozenSubmission(a.Environment,pr,submission,t));
    },ct);

    private async Task<ApprovalSubmitCommandV2> FrozenSubmission(string environment,Guid pr,Guid submission,CancellationToken t) =>
        (await FrozenRound(environment,pr,submission,t)).Command;

    private async Task<(ApprovalSubmitCommandV2 Command,byte[] Eligibility)> FrozenRound(
        string environment,Guid pr,Guid submission,CancellationToken t)
    {
        var stored=await db.Database.SqlQuery<SubmissionRow>($"""
            SELECT s.original AS "Original",s.eligibility AS "Eligibility" FROM cp6_main_owner_v1.pr_submissions s JOIN cp6_main_owner_v1.pr_outbox o
                USING(tenant_id,pr_id,event_id) JOIN cp6_main_owner_v1.pr_revisions r USING(tenant_id,pr_id,revision)
            WHERE s.tenant_id={Tenant} AND s.pr_id={pr} AND s.submission_id={submission} AND o.body=s.original
              AND s.revision::text=convert_from(s.original,'UTF8')::jsonb->'subject'->>'businessRevision'
              AND s.round_no::text=convert_from(s.original,'UTF8')::jsonb->>'roundId'
              AND s.application_unit='pr-approval:'||s.pr_id::text||':'||s.revision::text AND s.action='AUTHORIZE_PR_REVISION'
              AND s.event_id::text=convert_from(s.original,'UTF8')::jsonb->>'ownerOutboxId'
              AND s.command_id::text=convert_from(s.original,'UTF8')::jsonb->>'commandId'
              AND s.replaces::text IS NOT DISTINCT FROM (convert_from(s.original,'UTF8')::jsonb->>'replacesSubmissionId')
              AND r.body=decode(convert_from(s.original,'UTF8')::jsonb->'snapshot'->>'canonicalBytesBase64','base64')
            """).SingleOrDefaultAsync(t) ?? throw Error("NOT_FOUND",404);
        var original=ApprovalSubmissionWireV2.Parse(stored.Original).Value;
        var subject=original.Subject;
        var references=original.Snapshot.ImmutableEvidenceRefs;
        Need(original.SubmissionId==submission && original.Scope==new ApprovalScopeV2(environment,Tenant)
            && long.TryParse(subject.BusinessRevision,out var n) && subject==Binding(pr,n,Convert.FromBase64String(original.Snapshot.CanonicalBytesBase64)).Subject
            && original.Snapshot.Digest==subject.ContentDigest && references.Length is 1 or 2
            && references[0]==new ApprovalRefV2(subject.BusinessOwner,subject.SubjectId,subject.BusinessRevision),"ORIGINAL_UNAVAILABLE",503);
        if (references.Length==2)
        {
            using var eligibility=JsonDocument.Parse(stored.Eligibility);
            Need(references[1].Owner=="Main Procurement Policy" && Guid.TryParse(references[1].Id,out var policy)
                && policy!=Guid.Empty && eligibility.RootElement.GetProperty("request").TryGetProperty("reviewedPolicy",out var reviewed)
                && JsonElement.DeepEquals(reviewed,Element(references[1])),"ORIGINAL_UNAVAILABLE",503);
        }
        return (original,stored.Eligibility);
    }
}
