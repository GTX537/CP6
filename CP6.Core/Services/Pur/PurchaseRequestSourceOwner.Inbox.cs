using System.Data;
using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

// 这些观察必须来自同库、可在最终决定点复核的登记。宿主未登记时不向浏览器借用身份。
internal interface IPrWorkflowSource : IPrApprovalSource
{
    PrWorkflowGrant? Authorize(HttpContext? request,string action);
    byte[]? Decision(Guid eventId);
    byte[]? Predecessor(Guid submission,string sequence);
    ApprovalWithdrawContextV2? Context(Guid submission,Guid actor);
}

internal sealed record PrWorkflowGrant(ApprovalScopeV2 Scope,Guid Pr,Guid Principal,string Producer,string Audience,
    DateTimeOffset Until,bool CanApply);
internal sealed record PrDelivery(string Path,byte[] Body,string? IfMatch);

public sealed partial class PurchaseRequestSourceOwner
{
    internal const string DecisionRoute="/internal/main-procurement/approval-results/v2";
    internal const string ApplicationRoute="/internal/main-procurement/approval-application-streams/";
    private IPrWorkflowSource Workflow => ApprovalSource as IPrWorkflowSource ?? throw Error("NOT_CONFIGURED",503);
    private sealed record DecisionRow(Guid Event,Guid Stream,Guid Inbox,long Seq,byte[] Body,DateTimeOffset At);
    private sealed record DecisionStream(Guid Id,Guid Submission,Guid Instance,Guid Decision,long Revision,string Unit);
    private sealed record DecisionHistory(DecisionStream Stream,DecisionRow[] Rows,long Continuous)
    {
        internal bool Gap => Rows.Length==0 || Continuous<Rows[^1].Seq;
        internal ApprovalDecisionEnvelopeV2 First => ApprovalDecisionWireV2.Parse(Rows[0].Body).Value;
    }
    private static JsonElement Wire(object value) => JsonSerializer.Deserialize<JsonElement>(ApprovalCanonicalV2.Bytes(value));

    private PrWorkflowGrant MachineGrant(HttpContext? context,string action,DateTimeOffset at)
    {
        var grant=Workflow.Authorize(context,action);
        Need(grant!=null && grant.Scope.TenantId==Tenant && grant.Pr!=Guid.Empty && grant.Principal!=Guid.Empty
            && grant.Producer=="Main Workflow" && grant.Audience=="MainProcurement" && grant.Until>at,"NOT_AUTHORIZED",403);
        return grant!;
    }

    private Task<T> MachineRun<T>(HttpContext? request,string action,Func<PrWorkflowGrant,Task<T>> work,CancellationToken ct)
    {
        if (!authority.Owns(db) || !db.Database.IsNpgsql() || db.Database.CurrentTransaction!=null ||
            db.ChangeTracker.HasChanges() || System.Transactions.Transaction.Current!=null) throw Error("OWNER_PARTICIPANT_UNPROVEN",503);
        return EngineeringIterationService.RetrySerialization(Attempt,ct,retryDeadlock:true);
        async Task<T> Attempt()
        {
            var grant=MachineGrant(request,action,clock.GetUtcNow());
            await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            if (action=="RECEIVE") await AuthenticationCompletionGateV1.AcquireAsync(db,ct);
            else await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db,ct);
            Need(await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_installations
                    WHERE tenant_id={Tenant} AND environment_id={grant.Scope.EnvironmentId}) AS "Value"
                """).SingleAsync(ct),"NOT_AUTHORIZED",403);
            var result=await work(grant);
            var now=await db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);
            Need(MachineGrant(request,action,now)==grant,"NOT_AUTHORIZED",403);
            ct.ThrowIfCancellationRequested();
            try { await tx.CommitAsync(ct); }
            catch (Exception ex) when (action=="RECEIVE" && ex is not Npgsql.PostgresException)
            { throw new OrderPriceCorrectionException("OPERATIONS_OUTCOME_UNKNOWN",503,ex); }
            return result;
        }
    }

    private Task<DecisionRow?> EventRow(Guid pr,Guid id,CancellationToken ct) => db.Database.SqlQuery<DecisionRow>($"""
        SELECT event_id AS "Event",stream_id AS "Stream",inbox_id AS "Inbox",seq AS "Seq",
          original AS "Body",received_at AS "At" FROM cp6_main_owner_v1.pr_decision_inbox
        WHERE tenant_id={Tenant} AND pr_id={pr} AND event_id={id}
        """).SingleOrDefaultAsync(ct);

    private async Task<DecisionHistory?> History(Guid pr,Guid? submission,Guid? stream,CancellationToken ct)
    {
        var s=await db.Database.SqlQuery<DecisionStream>($"""
            SELECT stream_id AS "Id",submission_id AS "Submission",instance_id AS "Instance",decision_id AS "Decision",
              revision AS "Revision",application_unit AS "Unit" FROM cp6_main_owner_v1.pr_decision_streams
            WHERE tenant_id={Tenant} AND pr_id={pr} AND (submission_id={submission} OR stream_id={stream})
            """).SingleOrDefaultAsync(ct);
        if (s==null) return null;
        var rows=await db.Database.SqlQuery<DecisionRow>($"""
            SELECT event_id AS "Event",stream_id AS "Stream",inbox_id AS "Inbox",seq AS "Seq",
              original AS "Body",received_at AS "At" FROM cp6_main_owner_v1.pr_decision_inbox
            WHERE tenant_id={Tenant} AND pr_id={pr} AND stream_id={s.Id} ORDER BY seq,received_at,event_id
            """).ToArrayAsync(ct);
        long high=0;
        foreach(var row in rows)
        {
            if (row.Seq<=high) continue;
            if (row.Seq!=high+1) break;
            high=row.Seq;
        }
        Need(rows.Length>0,"ORIGINAL_UNAVAILABLE",503);
        return new(s,rows,high);
    }

    private static bool SameDecision(ApprovalDecisionEnvelopeV2 original,ApprovalDecisionEnvelopeV2 later) =>
        ApprovalCanonicalV2.Bytes(original with { EventId=later.EventId,Sequence=later.Sequence,PayloadDigest=later.PayloadDigest })
            .AsSpan().SequenceEqual(ApprovalCanonicalV2.Bytes(later));

    private async Task<ApprovalFactReceiveResultV2> Ack(DecisionHistory history,DecisionRow row,bool duplicate,CancellationToken ct)
    {
        var e=ApprovalDecisionWireV2.Parse(row.Body).Value;
        var gap=row.Seq>history.Continuous;
        var latest=gap ? null : (await Chain(history,ct)).LastOrDefault();
        Guid? stream=gap ? null : row.Stream;
        return new(gap ? 202 : 200,new ApprovalFactAckV2("PROCESSED",e.EventId,e.DecisionId,e.SubmissionId,e.PayloadDigest,
            row.Inbox,gap ? "GAP" : duplicate ? "DUPLICATE" : "RECORDED",row.At,latest?.Application??"NOT_APPLIED",
            latest?.ReceiptId,stream,gap ? null : ApplicationRoute+stream+"/result",gap ? "SEQUENCE_GAP" : null));
    }

    internal Task<ApprovalFactReceiveResultV2> ReceiveDecision(HttpContext request,byte[] raw,CancellationToken ct) =>
        MachineRun<ApprovalFactReceiveResultV2>(request,"RECEIVE",async g=>
        {
            var parsed=ApprovalDecisionWireV2.Parse(raw);
            var e=parsed.Value;
            Need(e.Scope==g.Scope && e.ConsumerOwner==g.Audience && e.ProducerOwner==g.Producer &&
                e.Subject.SubjectId==g.Pr.ToString("D"),"NOT_AUTHORIZED",403);
            Need(long.TryParse(e.Sequence,NumberStyles.None,CultureInfo.InvariantCulture,out var seq),"DECISION_SHAPE_INVALID");
            var source=Workflow.Decision(e.EventId) ?? throw Error("DECISION_EVIDENCE_UNAVAILABLE",409);
            Need(parsed.Canonical.AsSpan().SequenceEqual(ApprovalDecisionWireV2.Parse(source).Canonical),"DECISION_PAYLOAD_CONFLICT",409);
            if (e.Decision!="WITHDRAWN")
            {
                Need(e.DecisionEvidenceSetRef==new ApprovalRefV2("Main Workflow",e.DecisionId.ToString("D"),"evidence/1")
                    && e.DecisionEvidenceDigest?.CanonicalizationVersion==ApprovalCanonicalV2.Codec,"DECISION_EVIDENCE_MISMATCH",409);
                if (e.TerminalActor.GetProperty("kind").GetString()=="HUMAN_TASK")
                {
                    var permission=Parse<ApprovalRefV2>(e.TerminalActor.GetProperty("permissionEvidenceRef"));
                    var separation=Parse<ApprovalRefV2>(e.TerminalActor.GetProperty("sodEvidenceRef"));
                    Need(permission is { Owner:"Main Workflow",Version:"permission/1" } && Guid.TryParse(permission.Id,out var vote)
                        && vote!=Guid.Empty && separation==permission with { Version="sod/1" },"DECISION_EVIDENCE_MISMATCH",409);
                }
            }
            var sent=await FrozenSubmission(g.Scope.EnvironmentId,g.Pr,e.SubmissionId,ct);
            Need(e.Subject==sent.Subject && e.Policy==sent.Policy && e.RoundId==sent.RoundId && e.Engineering==null
                && e.ResultRef==new ApprovalRefV2("Main Workflow",e.DecisionId.ToString("D"),"1"),"SUBMISSION_MISMATCH",409);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT pg_advisory_xact_lock(hashtextextended({Tenant+"/pr/decision/"+e.EventId},0));
                SELECT pg_advisory_xact_lock(hashtextextended({Tenant+"/pr/round/"+e.SubmissionId},0))
                """,ct);
            var prior=await EventRow(g.Pr,e.EventId,ct);
            var history=await History(g.Pr,e.SubmissionId,null,ct);
            var inbox=Guid.NewGuid();
            var at=clock.GetUtcNow();
            if (prior!=null && !prior.Body.AsSpan().SequenceEqual(parsed.Canonical)
                || history!=null && !SameDecision(history.First,e)
                || history==null && await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_decision_streams WHERE tenant_id={Tenant}
                      AND (decision_id={e.DecisionId} OR instance_id={e.InstanceId})) AS "Value"
                    """).SingleAsync(ct))
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_main_owner_v1.pr_approval_quarantine(tenant_id,pr_id,event_id,reason,original)
                    VALUES({Tenant},{g.Pr},{e.EventId},'DECISION_PAYLOAD_CONFLICT',{parsed.Canonical}) ON CONFLICT DO NOTHING
                    """,ct);
                return new(409,new ApprovalFactAckV2("PROCESSED",e.EventId,e.DecisionId,e.SubmissionId,e.PayloadDigest,
                    prior?.Inbox??inbox,"CONFLICT",at,"NOT_APPLIED",null,null,null,"DECISION_PAYLOAD_CONFLICT"));
            }
            if (prior!=null) return await Ack(history!,prior,true,ct);
            var stream=history?.Stream.Id??Guid.NewGuid();
            if (history==null)
            {
                var revision=long.Parse(sent.Subject.BusinessRevision,CultureInfo.InvariantCulture);
                var unit=Binding(g.Pr,revision,Convert.FromBase64String(sent.Snapshot.CanonicalBytesBase64)).Unit;
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_main_owner_v1.pr_decision_streams VALUES
                      ({Tenant},{g.Pr},{e.SubmissionId},{e.InstanceId},{e.DecisionId},{stream},{revision},{unit})
                    """,ct);
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_decision_inbox VALUES
                  ({Tenant},{e.EventId},{g.Pr},{e.SubmissionId},{e.InstanceId},{e.DecisionId},{seq},{inbox},{stream},{parsed.Canonical},{at})
                """,ct);
            var saved=await History(g.Pr,null,stream,ct) ?? throw Error("ORIGINAL_UNAVAILABLE",503);
            return await Ack(saved,saved.Rows.Single(x=>x.Event==e.EventId),history?.Rows.Any(x=>x.Seq==seq)==true,ct);
        },ct);

    // 每次只补第一个缺口。来源读取结束后重新按 Tx I 准入，迟到的同文投递由原事件防重。
    internal async Task<Guid?> RecoverPredecessor(HttpContext request,Guid eventId,CancellationToken ct)
    {
        var missing=await MachineRun<byte[]?>(request,"READ",async grant=>
        {
            var row=await EventRow(grant.Pr,eventId,ct) ?? throw Error("NOT_FOUND",404);
            var history=await History(grant.Pr,null,row.Stream,ct) ?? throw Error("ORIGINAL_UNAVAILABLE",503);
            if (!history.Gap) return null;
            var next=Sequence(history.Continuous+1);
            var bytes=Workflow.Predecessor(history.Stream.Submission,next);
            if (bytes==null) return null;
            var value=ApprovalDecisionWireV2.Parse(bytes).Value;
            Need(value.Sequence==next && SameDecision(history.First,value),"DECISION_PAYLOAD_CONFLICT",409);
            return bytes;
        },ct);
        if (missing==null) return null;
        var result=await ReceiveDecision(request,missing,ct);
        Need(result.Status==200,"DECISION_PAYLOAD_CONFLICT",409);
        return ((ApprovalFactAckV2)result.Body).EventId;
    }

    internal Task<ApprovalFactReceiveResultV2> DecisionOriginal(HttpContext request,Guid id,CancellationToken ct) =>
        MachineRun<ApprovalFactReceiveResultV2>(request,"READ",async g=>
        {
            var row=await EventRow(g.Pr,id,ct);
            if (row==null) return new(200,new ApprovalFactNotObservedV2("NOT_OBSERVED",id,clock.GetUtcNow(),DecisionRoute+"/"+id));
            return await Ack((await History(g.Pr,null,row.Stream,ct))!,row,false,ct);
        },ct);
}
