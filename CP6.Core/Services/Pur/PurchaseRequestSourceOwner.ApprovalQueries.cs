using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    internal Task<JsonElement> ApprovalView(Guid pr,CancellationToken ct) => Run(null,false,async (a,t)=>
    {
        var f=await FrameFor(a,pr,t,"approval.read");
        var binding=Binding(pr,f.Head.Revision,f.Head.Body);
        var sent=f.Control.Last is { } submission ? await FrozenSubmission(a.Environment,pr,submission,t) : null;
        if (sent?.Subject!=binding.Subject) sent=null;
        var history=sent==null ? null : await History(pr,sent.SubmissionId,null,t);
        var latest=history==null ? null : (await Chain(history,t)).LastOrDefault();
        var context=sent==null ? null : (ApprovalSource as IPrWorkflowSource)?.Context(sent.SubmissionId,a.Actor.UserId);
        if (context!=null && (context.SubmissionId!=sent!.SubmissionId || context.Subject!=sent.Subject
            || context.PolicyRef!=sent.Policy.Ref)) context=null;
        var legacy=sent==null && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_approval_quarantine
              WHERE tenant_id={Tenant} AND pr_id={pr} AND reason='UNVERIFIED_LEGACY') AS "Value"
            """).SingleAsync(t);
        var pending=f.Head.Approval=="WITHDRAW_PENDING";
        var decision=history?.Gap==true ? "GAP" : history?.First.Decision ?? (legacy ? "UNVERIFIED_LEGACY" :
            sent==null ? "NONE" : "PENDING");
        var axis=history?.Gap==true ? "GAP" : latest?.Application ??
            (decision=="APPROVED" ? "APPROVED_NOT_APPLIED" : sent==null ? "NOT_SUBMITTED" : "SUBMITTED");
        if (axis=="APPLIED" && decision is "WITHDRAWN" or "REJECTED") axis=decision;
        if (axis=="STALE" && f.Head.Approval=="WITHDRAWN" && latest?.OutcomeCode=="WITHDRAWAL_WON") axis="WITHDRAWN";
        var canWithdraw=sent!=null && history==null && !pending && sent.StarterId==a.Actor.UserId && f.Head.State=="SUBMITTED"
            && CanReturn(a,f) && MatchesContext(context,sent);
        var canVoid=sent!=null && history!=null && axis=="BLOCKED" && CanReturn(a,f) && BlockedApproval(f,sent,history,latest);
        var reference=latest==null ? null : new ApprovalRefV2(binding.Subject.BusinessOwner,latest.ReceiptId.ToString("D"),latest.ReceiptRevision);
        return Element(new { prId=pr,binding.Subject.BusinessRevision,binding.Subject.ContentDigest,rowVersion=RowVersion(pr,f.Control.Version),
            submissionId=sent?.SubmissionId,round=sent?.RoundId,instanceId=history?.Stream.Instance??context?.InstanceId,
            decision,decisionRef=history is { Continuous:>0 } ? history.First.ResultRef : null,received=history!=null,
            application=axis,applicationReceiptRef=reference,outcomeCode=latest?.OutcomeCode,withdrawing=pending,
            actions=canWithdraw ? new[]{"WITHDRAW"} : canVoid ? ["VOID_ROUND"] : [],asOf=Now(clock.GetUtcNow()) });
    },ct);

    private sealed record ReceiptSnapshot(ApprovalScopeV2 Scope,Guid Principal,Guid Stream,long After,long High,DateTimeOffset Until);
    private sealed record ReceiptCursor(string Snapshot,long Position);
    internal Task<JsonElement> ReadReceipts(HttpContext request,Guid stream,bool result,string afterRevision,int limit,
        string? cursor,CancellationToken ct) => MachineRun(request,"READ",async grant=>
    {
        Need(long.TryParse(afterRevision,NumberStyles.None,CultureInfo.InvariantCulture,out var after) && after>=0 &&
            Sequence(after)==afterRevision && limit is >=1 and <=100,"RECEIPT_CHAIN_INPUT_INVALID");
        var history=await History(grant.Pr,null,stream,ct);
        var now=clock.GetUtcNow();
        if (history==null) return Wire(new ApprovalReceiptChainNotObservedV2("NOT_OBSERVED",stream,now));
        var items=await Chain(history,ct);
        if (result)
        {
            if (history.Gap) return Wire(new ApprovalApplicationNotAppliedV2("GAP",stream,now));
            return items.Length==0 ? Wire(new ApprovalApplicationNotAppliedV2("NOT_APPLIED",stream,now))
                : Wire(new ApprovalApplicationFoundV2(items[^1]));
        }
        var protector=protection.CreateProtector("CP6.Pr.ReceiptChain.v2");
        long last=after,high=items.Length;
        string snapshot;
        if (cursor==null)
        {
            Need(after<=high,"RECEIPT_CHAIN_INPUT_INVALID");
            snapshot=protector.Protect(Text(new ReceiptSnapshot(grant.Scope,grant.Principal,stream,after,high,now.AddMinutes(15))));
        }
        else
        {
            Need(cursor.Length is >0 and <=8192,"CURSOR_EXPIRED",409);
            try
            {
                var page=JsonSerializer.Deserialize<ReceiptCursor>(protector.Unprotect(cursor),WireJson)!;
                var saved=JsonSerializer.Deserialize<ReceiptSnapshot>(protector.Unprotect(page.Snapshot),WireJson)!;
                Need(saved.Scope==grant.Scope && saved.Principal==grant.Principal && saved.Stream==stream
                    && saved.After==after && saved.Until>now && page.Position>=after && page.Position<saved.High
                    && saved.High<=high,"CURSOR_EXPIRED",409);
                snapshot=page.Snapshot;
                last=page.Position;
                high=saved.High;
            }
            catch(Exception ex) when (ex is CryptographicException or JsonException or FormatException)
            { throw Error("CURSOR_EXPIRED",409); }
        }
        var batch=items.Skip((int)last).Take((int)Math.Min(limit,high-last)).ToArray();
        var next=last+batch.Length<high ? protector.Protect(Text(new ReceiptCursor(snapshot,last+batch.Length))) : null;
        return Wire(new ApprovalReceiptChainPageV2("CHAIN",stream,history.Stream.Instance,Sequence(history.Stream.Revision),
            history.Stream.Unit,Sequence(high),batch,next,snapshot));
    },ct);

    private sealed record DeliveryRow(byte[] Body,Guid? Stream,Guid? Submission,string? Version);
    internal Task<PrDelivery> ApprovalDelivery(Guid eventId,CancellationToken ct) => MachineRun<PrDelivery>(null,"RELAY",async g=>
    {
        var row=await db.Database.SqlQuery<DeliveryRow>($"""
            SELECT o.body AS "Body",r.stream_id AS "Stream",w.submission_id AS "Submission",w.oa_version AS "Version"
            FROM cp6_main_owner_v1.pr_outbox o
            LEFT JOIN cp6_main_owner_v1.pr_application_receipts r USING(tenant_id,pr_id,event_id)
            LEFT JOIN cp6_main_owner_v1.pr_withdrawals w USING(tenant_id,pr_id,event_id)
            WHERE o.tenant_id={Tenant} AND o.pr_id={g.Pr} AND o.event_id={eventId}
            """).SingleOrDefaultAsync(ct) ?? throw Error("NOT_FOUND",404);
        if (row.Stream is { } stream)
        {
            var history=await History(g.Pr,null,stream,ct) ?? throw Error("ORIGINAL_UNAVAILABLE",503);
            Need((await Chain(history,ct)).Any(x=>x.ReceiptEventId==eventId),"ORIGINAL_UNAVAILABLE",503);
            return new(ApprovalReceiptIngestionV2.Route,row.Body,null);
        }
        if (row.Submission is not { } id) throw Error("NOT_FOUND",404);
        var stored=await Withdrawal(id,ct);
        Need(stored!=null && stored.OwnerOutboxId==eventId && stored.Scope==g.Scope,"ORIGINAL_UNAVAILABLE",503);
        return new("/internal/oa/app/v2/submissions/"+id+"/withdraw",row.Body,"\""+row.Version+"\"");
    },ct);

    // 先提交只读观察，再由登记传输器向固定地址发送。断线保留同一 Outbox，绝不重建决定。
    internal async Task<int> RelayApproval(HttpClient transport,Guid eventId,CancellationToken ct)
    {
        var delivery=await ApprovalDelivery(eventId,ct);
        async Task<int> Send(string? tag)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,delivery.Path) { Content=new ByteArrayContent(delivery.Body) };
            request.Content.Headers.ContentType=new("application/json");
            if (tag!=null) request.Headers.IfMatch.ParseAdd(tag);
            using var response=await transport.SendAsync(request,ct);
            return (int)response.StatusCode;
        }
        var status=await Send(delivery.IfMatch);
        if (status!=412 || delivery.IfMatch==null) return status;
        var command=ApprovalWithdrawalWireV2.Parse(delivery.Body).Value;
        using var response=await transport.GetAsync("/internal/oa/app/v2/submissions/"+command.SubmissionId+"/withdraw-context",ct);
        if (!response.IsSuccessStatusCode) return status;
        var observed=await response.Content.ReadFromJsonAsync<ApprovalWithdrawContextV2>(WireJson,ct);
        if (observed==null) return status;
        var tag=await MachineRun<string?>(null,"RELAY",async g=>
        {
            var sent=await FrozenSubmission(g.Scope.EnvironmentId,g.Pr,command.SubmissionId,ct);
            var context=Workflow.Context(command.SubmissionId,command.Fact.Actor.ActualHandlerId);
            var head=await Control(g.Pr,ct);
            if (head.Last!=sent.SubmissionId || RowVersion(g.Pr,head.Version)!=command.Fact.BusinessAfterRowVersion
                || !MatchesContext(observed,sent) || context==null || !ApprovalCanonicalV2.Bytes(observed).AsSpan()
                    .SequenceEqual(ApprovalCanonicalV2.Bytes(context))) return null;
            var recorded=await db.Database.SqlQuery<Guid>($"""
                SELECT (convert_from(result_bytes,'UTF8')::jsonb->>'instanceId')::uuid AS "Value"
                FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant} AND operation_id={command.Fact.OwnerCommandId}
                  AND owner={Journal(g.Scope.EnvironmentId,command.Fact.Actor.ActualHandlerId,"WITHDRAW")}
                """).SingleOrDefaultAsync(ct);
            return observed.InstanceId==recorded ? "\""+observed.SubmissionRowVersion+"\"" : null;
        },ct);
        return tag==null || tag==delivery.IfMatch ? status : await Send(tag);
    }
}
