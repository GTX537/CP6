using System.Text.Json;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record WrittenLine(OutputLine Source,Guid Id,Guid[] Children);
    private sealed record WrittenHead(Guid Pr,long Revision,JsonElement Result,WrittenLine[] Lines);

    private static JsonElement RestructureResult(JsonElement command,JsonElement[]? heads)=>
        Element(new { schema="pur.pr.restructure-result/1.0",command,headResults=heads });

    private async Task<JsonElement?> PriorMovement(Access a,Frame f,Guid id,string kind,byte[] canonical,bool inspect,CancellationToken ct)
    {
        if (!inspect) await LockChange(id,ct);
        var prior=await FindChange(id,ct);
        if (prior==null) return null;
        var result=await ChangeResult(a,f,id,prior,ct);
        Need(kind==prior.Kind && canonical.AsSpan().SequenceEqual(Canonical(JsonSerializer.Deserialize<JsonElement>(prior.Body))),
            "INTENT_PAYLOAD_CONFLICT",409);
        return result;
    }

    internal async Task<JsonElement> Confirm(Guid pr,string header,JsonElement raw,CancellationToken ct,bool inspect=false)
    {
        RequireVersions(raw);
        var request=Parse<MoveConfirm>(raw);
        var id=Id(request.CommandId);
        Need(header.Length!=0 && request.SourceHeads.Length>0,"PRECONDITION_REQUIRED",428);
        Need(header==request.CommandId,"IDEMPOTENCY_KEY_INVALID",400);
        Need(request.Schema==Manual);
        var preview=Id(request.PreviewToken);
        var canonical=Canonical(raw);
        var result=await ObserveCommit(id,null,canonical,()=>Run(null,!inspect,async (a,t)=>
        {
            MovementGate(a);
            var primary=await FrameFor(a,pr,t);
            if (await PriorMovement(a,primary,id,"RESTRUCTURE",canonical,inspect,t) is { } saved) return saved;
            MovementGate(a,"restructure");
            var snapshot=await db.Database.SqlQuery<Snapshot>($"""
                SELECT p.subject AS "Subject",p.pr_id AS "Pr",p.authorization_revision AS "Authorization",
                    p.input_bytes AS "Input",p.output_bytes AS "Output",p.intent_digest::text AS "Digest",
                    p.expires_at AS "Expires",c.consumed_by AS "Consumed"
                FROM cp6_main_owner_v1.pr_previews p JOIN cp6_main_owner_v1.pr_preview_control c USING(tenant_id,preview_id)
                WHERE p.tenant_id={Tenant} AND p.environment_id={a.Environment} AND p.preview_id={preview}
                  AND p.subject={a.Actor.UserId} AND p.pr_id={pr}
                """).SingleOrDefaultAsync(t) ?? throw Error("NOT_FOUND",404);
            var intent=Parse<MoveRequest>(JsonSerializer.Deserialize<JsonElement>(snapshot.Input));
            await MovementFrames(a,intent.SourceHeads.Select(x=>Id(x.PrId)).ToArray(),"restructure",t);
            Need(snapshot.Consumed==null,"PREVIEW_ALREADY_CONSUMED",409);
            Need(snapshot.Expires>clock.GetUtcNow(),"PREVIEW_EXPIRED",410);
            Need(Equal(snapshot.Digest,request.IntentDigest) && Digest(snapshot.Input)==request.IntentDigest &&
                request.SourceHeads.SequenceEqual(intent.SourceHeads),"PREVIEW_MISMATCH",409);
            var plan=await Project(a,pr,intent,!inspect,t);
            Need(plan.Authority==snapshot.Authorization && snapshot.Output.AsSpan().SequenceEqual(
                Canonical(PreviewBody(plan,preview,request.IntentDigest,snapshot.Expires))),"PREVIEW_MISMATCH",409);
            var authorityCheck=a.FinalCheck;
            a.FinalCheck=now=>{ authorityCheck?.Invoke(now); Need(now<snapshot.Expires,"PREVIEW_EXPIRED",410); };
            if (inspect) return RestructureResult(Missing(id,false,pr),null);
            var affected=await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_preview_control SET consumed_by={id}
                WHERE tenant_id={Tenant} AND preview_id={preview} AND consumed_by IS NULL
                """,t);
            Need(affected==1,"PREVIEW_ALREADY_CONSUMED",409);
            return await CommitMovement(a,primary,plan,id,canonical,t);
        },ct),pr);
        return result.TryGetProperty("outcome",out _) ? RestructureResult(result,null) : result;
    }

    private async Task ChangeEntry(Access a,Guid id,Guid pr,long revision,string kind,byte[] input,DateTimeOffset at,CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_changes VALUES({Tenant},{id},{a.Actor.UserId},{pr},{revision},{kind},{input},{at})
            """,ct);
    }

    private async Task HeadEntry(Guid id,Guid pr,long revision,Frame? before,string? key,JsonElement? result,
        string state,string approval,CancellationToken ct)
    {
        var eventId=Guid.NewGuid();
        var body=Canonical(Element(new { commandId=id,prId=pr,businessRevision=Sequence(revision),targetHeadKey=key,
            beforeRevision=before?.Head.Revision,previousApproval=before?.Head.Approval,previousSubmission=before?.Control.Last,
            documentState=state,approval,result }));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_outbox VALUES({Tenant},{eventId},{pr},{body});
            INSERT INTO cp6_main_owner_v1.pr_movement_heads VALUES({Tenant},{id},{pr},{revision},{(before == null ? (long?)null : before.Head.Revision)},
                {(before == null ? null : before.Head.Approval)},{key},CAST({(result.HasValue ? Text(result.Value) : null)} AS jsonb),{eventId})
            """,ct);
    }

    private async Task Advance(Frame f,long revision,string state,string approval,CancellationToken ct)
    {
        var n=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET business_revision={revision},control_version=control_version+1,
                document_state={state},approval={approval}
            WHERE tenant_id={Tenant} AND pr_id={f.Pr} AND business_revision={f.Head.Revision} AND control_version={f.Control.Version}
              AND document_state={f.Head.State} AND approval={f.Head.Approval}
            """,ct);
        Need(n==1,"VERSION_CHANGED",412);
    }

    private byte[] OutputSnapshot(Access a,Guid command,OutputHead head,Guid pr,long revision,WrittenLine[] lines)
    {
        var bytes=Canonical(Element(new { scope=new { environmentId=a.Environment,tenantId=Tenant },prId=pr,
            businessRevision=Sequence(revision),head.Header.LegalEntityKey,head.Header.SiteKey,head.Header.RequesterRef,
            head.Header.DepartmentRef,head.Header.RequestDate,head.Header.Remarks,
            lines=lines.Select((l,i)=>OutputBody(l.Source,l.Id,i+1,command,l.Children)) }));
        Need(bytes.Length<=262144,"SNAPSHOT_SCHEMA_INVALID");
        return bytes;
    }

    private async Task<WrittenHead> WriteOutput(Access a,Guid command,OutputHead head,CancellationToken ct)
    {
        var old=head.Retained;
        var pr=old?.Pr??Guid.NewGuid();
        var number=old?.Head.Number??await AllocateNumber(head.Header.RequestDate,ct);
        var revision=(old?.Head.Revision??0)+1;
        var version=(old?.Control.Version??0)+1;
        var approval=old==null?"NOT_SUBMITTED":"STALE";
        if (old==null)
        {
            var department=head.Header.DepartmentRef==null ? null : Text(head.Header.DepartmentRef);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_heads(tenant_id,pr_id,pr_no,creator,legal,site,department,business_revision)
                VALUES({Tenant},{pr},{number},{a.Actor.UserId},{head.Header.LegalEntityKey},{head.Header.SiteKey},CAST({department} AS jsonb),1)
                """,ct);
        }
        else await Advance(old,revision,"DRAFT",approval,ct);
        var lines=head.Lines.Select(l=>new WrittenLine(l,Guid.NewGuid(),l.Parts.Select(_=>Guid.NewGuid()).ToArray())).ToArray();
        var bytes=OutputSnapshot(a,command,head,pr,revision,lines);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_revisions VALUES({Tenant},{pr},{revision},{bytes},CAST({Text(Digest(bytes))} AS jsonb))
            """,ct);
        var index=0;
        foreach (var line in lines)
        {
            var draft=OutputDraft(line.Source);
            index++;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_lines VALUES({Tenant},{pr},{revision},{line.Id},{index},{draft.ItemKey},
                    {draft.UomCode},{Quantity(draft.Quantity)},CAST({Text(draft)} AS jsonb))
                """,ct);
            for (var i=0;i<line.Children.Length;i++)
            {
                var piece=line.Source.Parts[i];
                var parent=piece.Leaf.Row;
                var provenance=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(parent.Provenance)!;
                provenance["quantity"]=Element(piece.Original);
                var child=line.Children[i];
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_main_owner_v1.pr_shares(tenant_id,grant_id,root_id,quantity,uom,provenance)
                    VALUES({Tenant},{child},{parent.Root},{piece.Quantity},{parent.Uom},CAST({Text(provenance)} AS jsonb));
                    INSERT INTO cp6_main_owner_v1.pr_assignments VALUES({Tenant},{pr},{revision},{line.Id},{child})
                    """,ct);
            }
        }
        var result=Element(new { targetHeadKey=head.Key,prId=pr,prNo=number,businessRevision=Sequence(revision),
            rowVersion=RowVersion(pr,version),documentState="DRAFT",approval });
        await HeadEntry(command,pr,revision,old,head.Key,result,"DRAFT",approval,ct);
        return new(pr,revision,result,lines);
    }

    private async Task<JsonElement> CommitMovement(Access a,Frame primary,Projection plan,Guid id,byte[] input,CancellationToken ct)
    {
        var at=clock.GetUtcNow();
        await ChangeEntry(a,id,primary.Pr,primary.Head.Revision,"RESTRUCTURE",input,at,ct);
        var parents=plan.Outputs.SelectMany(h=>h.Lines).SelectMany(l=>l.Parts).Select(p=>p.Leaf.Row.Grant).Distinct().ToArray();
        var count=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_shares SET state='SUPERSEDED',version=version+1
            WHERE tenant_id={Tenant} AND grant_id=ANY({parents}) AND state='FREE'
            """,ct);
        Need(count==parents.Length,"SHARE_NOT_MOVABLE",409);
        foreach (var f in plan.Frames.Where(f=>plan.Outputs.All(o=>o.Retained!=f)))
        {
            await Advance(f,f.Head.Revision,"SUPERSEDED_BY_MERGE","STALE",ct);
            await HeadEntry(id,f.Pr,f.Head.Revision,f,null,null,"SUPERSEDED_BY_MERGE","STALE",ct);
        }
        var heads=new List<WrittenHead>();
        foreach (var output in plan.Outputs) heads.Add(await WriteOutput(a,id,output,ct));
        foreach (var h in heads)
        foreach (var line in h.Lines)
        for (var i=0;i<line.Children.Length;i++)
        {
            var parent=line.Source.Parts[i].Leaf.Row;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_lineage_edges VALUES({Tenant},{id},{parent.Root},{parent.Grant},{line.Children[i]},
                    {parent.Pr},{parent.Revision},{parent.Line},{h.Pr},{h.Revision},{line.Id})
                """,ct);
        }
        var all=plan.Frames.Select(f=>f.Pr).Concat(heads.Select(h=>h.Pr)).Distinct().Order().ToArray();
        var result=RestructureResult(Element(new { commandId=id,outcome="SUCCEEDED",replayed=false,effect="PR_RESTRUCTURED",
            resource=new { kind="RESTRUCTURE",id,businessRevision=(string?)null,rowVersion=(string?)null },
            errorCode=(string?)null,recordedAt=Now(at),queryRef=ChangeQuery(id,primary.Pr) }),heads.Select(h=>h.Result).ToArray());
        await new MainOwnerOperationJournalV1(db).Store(Journal(a.Environment,a.Actor.UserId,"RESTRUCTURE"),Manual,id,
            a.Actor.UserId,input,result,all,new { tenant=Tenant,actor=a.Actor.UserId,command=id,parents,all,at,
                prior=plan.Frames.Select(f=>new { f.Pr,f.Head.Revision,f.Head.Approval,f.Control.Last }),inputDigest=Digest(input) },ct);
        return result;
    }
}
