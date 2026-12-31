using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

internal sealed record PrEffectPlan(Guid Tenant,string Environment,Guid Actor,Guid Pr,Guid Command,long Revision,string Digest);
internal sealed record PrCancelProof(PrEffectPlan Plan,Guid Evidence,DateTimeOffset Until,bool PoExecute,bool PoWorker,
    bool SourceClaim,bool DemandEnded,bool ReturnAccepted);
internal sealed class PrCancelHolds(JsonElement holders) : Exception("CANCEL_EVIDENCE_UNAVAILABLE")
{
    internal JsonElement Holders { get; }=holders;
}
internal interface IPrCancelEvidence
{
    // Observe 在写事务之外取得责任方证明。Verify 只能核对本地已有原件，不能联网。
    PrCancelProof? Observe(PrEffectPlan plan);
    bool Verify(PrCancelProof proof);
}

public sealed partial class PurchaseRequestSourceOwner
{
    internal IPrCancelEvidence? CancelEvidence { get; init; }
    private sealed record CancelRequest(string Schema,string CommandId,string ExpectedRowVersion,string Reason);
    private sealed record CancelLine(string Kind,string PrLineId,string Reason);
    private sealed record Work(string State,string Approval,long Version,byte[] Plan,Guid Actor);
    private sealed record Effects(PrEffectPlan Plan,LedgerRow[] Rows,Guid[] Lines,bool Entire,bool Complete);
    private sealed record Holder(Guid Claim,Guid Actor);

    private async Task CheckCancelProvider(Effects effects,CancellationToken ct)
    {
        if (CancelEvidence!=null) return;
        var held=effects.Rows.Where(r=>r.State is "PROTECTED" or "UNKNOWN" or "BLOCKED" || r.Claim!=null).ToArray();
        if (held.Length==0) return;
        var ids=held.Where(r=>r.Claim!=null).Select(r=>r.Claim!.Value).ToArray();
        var actors=await db.Database.SqlQuery<Holder>($"""
            SELECT claim_id AS "Claim",subject AS "Actor" FROM cp6_main_owner_v1.pr_claims
            WHERE tenant_id={Tenant} AND claim_id=ANY({ids})
            """).ToDictionaryAsync(x=>x.Claim,ct);
        var holds=Element(held.Select(r=>new { grantId=r.Grant,r.State,claimId=r.Claim,
            heldBy=r.Claim is { } claim ? actors.GetValueOrDefault(claim)?.Actor : null }));
        throw new OrderPriceCorrectionException("CANCEL_EVIDENCE_UNAVAILABLE",409,new PrCancelHolds(holds));
    }

    private static bool IsCancellation(JsonElement item)=>item.ValueKind==JsonValueKind.Object &&
        item.TryGetProperty("kind",out var kind) && kind.ValueKind==JsonValueKind.String && kind.GetString()=="CANCEL_LINE";

    private async Task<Effects> CurrentEffects(Access a,Frame f,Guid command,PrReviseCommand? revision,CancellationToken ct,Work? work=null)
    {
        var current=f.Content.GetProperty("lines").EnumerateArray().Select(x=>x.GetProperty("prLineId").GetGuid()).ToArray();
        var lines=current;
        if (revision!=null)
        {
            var header=HeaderOf(f);
            var content=revision.Content;
            Need(revision.ExpectedBusinessRevision==Sequence(f.Head.Revision),"VERSION_CHANGED",412);
            Need(content.RequestDate==header.RequestDate && content.RequesterRef==header.RequesterRef &&
                content.DepartmentRef==header.DepartmentRef && content.Remarks==header.Remarks);
            lines=content.Lines.Select(x=>
            {
                var mutation=Parse<CancelLine>(x);
                Need(mutation.Kind=="CANCEL_LINE" && !string.IsNullOrWhiteSpace(mutation.Reason) && mutation.Reason.Length<=500);
                return Id(mutation.PrLineId);
            }).ToArray();
            Need(lines.Length>0 && lines.Distinct().Count()==lines.Length && lines.All(current.Contains));
        }
        var ledger=await Ledger(a,[f],false,ct);
        var all=ledger.Roots.SelectMany(r=>r.Leaves).Select(l=>l.Row)
            .Where(r=>r.Pr==f.Pr && r.Revision==f.Head.Revision).OrderBy(x=>x.Grant).ToArray();
        Need(!all.Any(r=>r.State=="EXECUTED" || r.Effect!=null || r.Disposition!=null),
            "CANCELLATION_REQUIRES_PO_DISPOSITION",409);
        var rows=all.Where(r=>r.Line.HasValue && lines.Contains(r.Line.Value)).ToArray();
        Need(lines.All(id=>rows.Any(r=>r.Line==id)) && rows.All(r=>r.State!="RETURNED"),"SOURCE_UNPROVEN",409);
        Need(all.Where(r=>!rows.Contains(r)).All(r=>r.State=="FREE"),"SHARE_NOT_MOVABLE",409);
        var digest=Digest(Canonical(Element(new { rows,lines,body=Digest(f.Head.Body) }))).Value;
        return new(new(Tenant,a.Environment,work?.Actor??a.Actor.UserId,f.Pr,command,f.Head.Revision,digest),rows,lines,
            lines.Length==current.Length,ledger.Complete);
    }

    private Task<Work?> CancelWork(Guid pr,Guid id,CancellationToken ct)=>db.Database.SqlQuery<Work>($"""
        SELECT prior_state AS "State",prior_approval AS "Approval",control_version AS "Version",plan_bytes AS "Plan",c.subject AS "Actor"
        FROM cp6_main_owner_v1.pr_cancel_work w JOIN cp6_main_owner_v1.pr_changes c USING(tenant_id,pr_id,command_id)
        WHERE w.tenant_id={Tenant} AND w.command_id={id} AND w.pr_id={pr}
        """).SingleOrDefaultAsync(ct);

    internal async Task<JsonElement> Cancel(Guid pr,string header,JsonElement raw,CancellationToken ct,
        bool inspect=false,PrReviseCommand? revision=null,string? workVersion=null,bool withdraw=false)
    {
        if (revision==null && raw.ValueKind==JsonValueKind.Object && raw.TryGetProperty("action",out var action))
        {
            if (action.ValueKind==JsonValueKind.String && action.GetString()=="END")
            {
                Need(!inspect,"FIELD_INVALID",400);
                return await EndCancel(pr,header,raw,ct);
            }
            return await HandleCancel(pr,header,raw,inspect,ct);
        }
        Need(raw.ValueKind==JsonValueKind.Object && raw.TryGetProperty("expectedRowVersion",out _),"PRECONDITION_REQUIRED",428);
        var request=revision==null ? Parse<CancelRequest>(raw) :
            new CancelRequest(revision.Schema,revision.CommandId,revision.ExpectedRowVersion,revision.Reason);
        var id=Id(request.CommandId);
        Need(header.Length!=0 && request.ExpectedRowVersion.Length!=0,"PRECONDITION_REQUIRED",428);
        Need(header==request.CommandId,"IDEMPOTENCY_KEY_INVALID",400);
        Need(request.Schema==Manual && !string.IsNullOrWhiteSpace(request.Reason) && request.Reason.Length<=500);
        var canonical=Canonical(raw);
        var kind=revision==null ? "CANCEL" : "CANCEL_LINE";
        PrCancelProof? observation=null;
        if (CancelEvidence!=null && !inspect && !withdraw)
        {
            var plan=await Run<PrEffectPlan?>(null,false,async (a,t)=>
            {
                var f=await FrameFor(a,pr,t);
                var old=await PriorMovement(a,f,id,kind,canonical,true,t);
                if (old.HasValue && old.Value.GetProperty("outcome").GetString()!="PENDING") return null;
                await MovementFrames(a,[pr],"cancel",t);
                if (workVersion!=null) Need(old.HasValue && workVersion==RowVersion(pr,f.Control.Version),"VERSION_CHANGED",412);
                var priorWork=old.HasValue ? await CancelWork(pr,id,t) : null;
                return (await CurrentEffects(a,f,id,revision,t,priorWork)).Plan;
            },ct);
            if (plan!=null) observation=CancelEvidence.Observe(plan);
        }
        return await ObserveCommit(id,null,canonical,()=>Run(null,!inspect,async (a,t)=>
        {
            MovementGate(a);
            var f=await FrameFor(a,pr,t);
            var prior=await PriorMovement(a,f,id,kind,canonical,inspect,t);
            if (prior.HasValue && (inspect || prior.Value.GetProperty("outcome").GetString()!="PENDING")) return prior.Value;
            await MovementFrames(a,[pr],"cancel",t);
            var work=prior.HasValue ? await CancelWork(pr,id,t) : null;
            if (workVersion!=null) Need(work!=null && workVersion==RowVersion(pr,f.Control.Version),"VERSION_CHANGED",412);
            if (work==null)
            {
                Need(!prior.HasValue,"ORIGINAL_UNAVAILABLE",503);
                Need(request.ExpectedRowVersion==RowVersion(pr,f.Control.Version),"VERSION_CHANGED",412);
                Need(Movable(f) || f.Head.State=="PARTIALLY_EXECUTED","DOCUMENT_NOT_MOVABLE",409);
            }
            else Need(f.Head.State=="CANCEL_PENDING" && f.Control.Version==work.Version,"VERSION_CHANGED",412);

            if (withdraw)
            {
                Need(work!=null && workVersion!=null,"NOT_FOUND",404);
                await LockMovement([f],t);
                return await WithdrawCancel(a,f,id,work!,canonical,t);
            }
            var effects=await CurrentEffects(a,f,id,revision,t,work);
            if (work!=null) Need(work.Plan.AsSpan().SequenceEqual(Canonical(Element(effects.Plan))),"SOURCE_VERSION_CHANGED",409);
            if (work==null) await CheckCancelProvider(effects,t);
            if (inspect) return Missing(id,false,pr);
            await LockMovement([f],t);
            var checkedEffects=await CurrentEffects(a,f,id,revision,t,work);
            Need(effects.Plan==checkedEffects.Plan,"SOURCE_VERSION_CHANGED",409);
            var hasHold=effects.Rows.Any(r=>r.State is "PROTECTED" or "UNKNOWN" or "BLOCKED" || r.Claim!=null);
            var external=effects.Rows.Any(r=>r.RootOwner!=Owner);
            var proof=observation;
            var complete=proof!=null && proof.Plan==effects.Plan && proof.Evidence!=Guid.Empty &&
                proof.PoExecute && proof.PoWorker && proof.SourceClaim && proof.Until>clock.GetUtcNow() &&
                CancelEvidence!.Verify(proof);
            if (!effects.Complete && !hasHold) throw Error("SOURCE_UNPROVEN",409);
            if (external && !hasHold && (!complete || !proof!.DemandEnded || !proof.ReturnAccepted))
                throw Error("SOURCE_RETURN_UNCONFIRMED",409);
            var pending=hasHold && (!complete || !effects.Complete || proof!.DemandEnded && !proof.ReturnAccepted);
            if (pending && prior.HasValue) return prior.Value;
            var release=hasHold && !pending && !proof!.DemandEnded;
            if (!pending && (hasHold || external))
            {
                a.RequireUntil(proof!.Until);
                a.FinalCheck=now=>Need(proof.Until>now && CancelEvidence!.Verify(proof),"SOURCE_VERSION_CHANGED",409);
            }
            else a.FinalCheck=_=>{};
            var now=clock.GetUtcNow();
            var next=f.Head.Revision;
            var state="CANCEL_PENDING";
            var approval=f.Head.Approval;
            var evidence=hasHold || external ? Canonical(Element(proof)) :
                Canonical(Element(new { effects.Plan,owner=Owner,accepted=true,reason=request.Reason }));
            if (work==null) await ChangeEntry(a,id,pr,next,kind,canonical,now,t);
            if (pending)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_main_owner_v1.pr_cancel_work VALUES({Tenant},{id},{pr},{next},{f.Head.State},
                        {f.Head.Approval},{f.Control.Version+1},{Canonical(Element(effects.Plan))})
                    """,t);
            }
            else
            {
                foreach (var row in effects.Rows)
                {
                    var restore=row.State=="BLOCKED" ? BlockedFrom(row) : "FREE";
                    Need(restore!=null,"SOURCE_UNPROVEN",409);
                    var from=row.State;
                    var version=row.Version;
                    if (from=="BLOCKED")
                    {
                        var restored=await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE cp6_main_owner_v1.pr_shares SET state={restore},version=version+1
                            WHERE tenant_id={Tenant} AND grant_id={row.Grant} AND state='BLOCKED' AND version={version}
                            """,t);
                        Need(restored==1,"SOURCE_VERSION_CHANGED",409);
                        from=restore!;
                        version++;
                    }
                    // 解除阻断只恢复原桶。另有三路无效果证明才可解除保护或返还。
                    if (release && from=="FREE") continue;
                    var target=release ? "FREE" : "RETURNED";
                    var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE cp6_main_owner_v1.pr_shares SET state={target},version=version+1
                        WHERE tenant_id={Tenant} AND grant_id={row.Grant} AND state={from} AND version={version}
                        """,t);
                    Need(changed==1,"SOURCE_VERSION_CHANGED",409);
                    if (!release)
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            INSERT INTO cp6_main_owner_v1.pr_returns VALUES({Tenant},{row.Grant},{id},{pr},{next},{row.Line},{evidence})
                            """,t);
                }
                if (release)
                {
                    state=work?.State??f.Head.State;
                    approval=work?.Approval??f.Head.Approval;
                }
                else
                {
                    state=effects.Entire?"CANCELLED":"DRAFT";
                    approval="STALE";
                    next++;
                    await CancellationRevision(f,next,effects,t);
                }
            }
            await Advance(f,next,state,approval,t);
            var result=Element(new { commandId=id,outcome=pending?"PENDING":release?"CANCELLED_NO_EFFECT":"SUCCEEDED",replayed=false,
                handledBy=a.Actor.UserId,
                effect=pending?"CANCEL_PENDING":release?"SHARES_RELEASED":effects.Entire?"CANCELLED":"LINES_CANCELLED",
                resource=new { kind="REQUEST",id=pr,businessRevision=Sequence(next),rowVersion=RowVersion(pr,f.Control.Version+1) },
                errorCode=pending?"AWAITING_SOURCE_AND_PO_FENCE":null,recordedAt=Now(now),queryRef=ChangeQuery(id,pr) });
            if (work==null) await HeadEntry(id,pr,next,f,null,null,state,approval,t);
            else
            {
                var eventId=Guid.NewGuid();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_main_owner_v1.pr_outbox VALUES({Tenant},{eventId},{pr},{Canonical(result)});
                    INSERT INTO cp6_main_owner_v1.pr_cancel_results VALUES({Tenant},{id},{pr},{next},{evidence},{eventId})
                    """,t);
            }
            await new MainOwnerOperationJournalV1(db).Store(Journal(a.Environment,work?.Actor??a.Actor.UserId,work==null?kind:"CANCEL_RESOLVED"),
                Manual,id,a.Actor.UserId,canonical,result,[pr],new { tenant=Tenant,actor=a.Actor.UserId,command=id,now,
                    effects.Plan,priorApproval=f.Head.Approval,priorRevision=f.Head.Revision,next,state,approval,proof=Digest(evidence) },t);
            return result;
        },ct),pr);
    }

    private async Task CancellationRevision(Frame f,long next,Effects effects,CancellationToken ct)
    {
        var body=f.Content.Deserialize<Dictionary<string,JsonElement>>()!;
        var lines=new List<JsonElement>();
        var ids=new List<Guid>();
        foreach (var line in body["lines"].EnumerateArray())
        {
            var id=line.GetProperty("prLineId").GetGuid();
            if (!effects.Entire && effects.Lines.Contains(id)) continue;
            var data=line.Deserialize<Dictionary<string,JsonElement>>()!;
            data["lineNo"]=Element(lines.Count+1);
            if (effects.Entire) data["lineState"]=Element("CANCELLED");
            lines.Add(Element(data));
            ids.Add(id);
        }
        body["lines"]=Element(lines);
        body["businessRevision"]=Element(Sequence(next));
        var bytes=Canonical(Element(body));
        var keep=ids.ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_revisions VALUES({Tenant},{f.Pr},{next},{bytes},CAST({Text(Digest(bytes))} AS jsonb));
            INSERT INTO cp6_main_owner_v1.pr_lines SELECT tenant_id,pr_id,{next},line_id,array_position({keep},line_id),item,uom,quantity,body
            FROM cp6_main_owner_v1.pr_lines WHERE tenant_id={Tenant} AND pr_id={f.Pr} AND revision={f.Head.Revision} AND line_id=ANY({keep});
            INSERT INTO cp6_main_owner_v1.pr_assignments SELECT tenant_id,pr_id,{next},line_id,grant_id
            FROM cp6_main_owner_v1.pr_assignments WHERE tenant_id={Tenant} AND pr_id={f.Pr} AND revision={f.Head.Revision} AND line_id=ANY({keep})
            """,ct);
    }
}
