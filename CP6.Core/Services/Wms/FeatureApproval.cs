using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Core.Services.Wms;

// 固定业务身份。只消费已提交的原始受理、启动、决定链，不接收调用方提供的审批结果。
public sealed class FeatureApproval(CP6Context db, ScopeAuthorizationFenceV1 scope, ICurrentPermissionContext current)
{
    internal const string BusinessOwner = "Main.Wms.FeatureChange.v3", Kind = "WAREHOUSE_FEATURE_CHANGE";
    internal const string Schema = "wms.feature-request/3.0", Route = "/internal/wms/feature-decisions/v3";
    private const string Biz = WmsFeatureFlagChangeService.ApprovalBizType;
    private static ScopeAuthorizationExceptionV1 Missing() => new("FEATURE_APPROVAL_UNAVAILABLE", 422);
    private sealed record Frozen(FeatureSnapshot Request, FeaturePrerequisites Prerequisite);
    private sealed record Native(byte[] Payload, Guid BoundInstance, Guid Flow, Guid Binding, Guid Timeline, string Mode);
    private static ApprovalPolicyV2 Policy => new(new(Owner,FeatureSources.Policy.Id,FeatureSources.Policy.Version),
        FeatureSources.Policy.Version,new("sha256",ApprovalCanonicalV2.Codec,FeatureSources.Policy.Digest));

    internal static async Task<string> Registration(CP6Context db, Guid environment, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT r.evidence_mode AS "Value" FROM cp6_approval_binding_v2.registrations r
            JOIN cp6_approval_binding_v2.heads h USING(tenant_id,environment_id,biz_type,subject_kind,owner)
            WHERE r.tenant_id={db.CurrentTenantId} AND r.environment_id={environment} AND r.biz_type={Biz}
              AND r.subject_kind={Kind} AND r.owner={BusinessOwner} AND r.snapshot_schema={Schema}
              AND r.enabled AND r.audience='CP6.Services' AND r.fixed_route={Route}
              AND cp6_wms_ctrl_v3.committed(r.xmin) AND cp6_wms_ctrl_v3.committed(h.xmin)
            """).SingleOrDefaultAsync(ct) ?? throw Missing();

    internal static ApprovalSubmitCommandV2 Submission(Guid environment, Guid tenant, Guid operation,
        FeatureSnapshot request, FeaturePrerequisites prerequisite, DateTimeOffset at)
    {
        var bytes = ApprovalCanonicalV2.Bytes(new Frozen(request, prerequisite));
        var digest = ApprovalCanonicalV2.Digest(bytes);
        var subject = new ApprovalSubjectV2(BusinessOwner, Biz, Kind, request.ChangeId.ToString("D"), "1", digest);
        return new("oa.app/2.0", new(environment.ToString("D"), tenant), operation, Guid.NewGuid(),
            subject, Policy, Guid.NewGuid().ToString("D"), null, ApprovalBindingTimelineBuilderV2.Version(1),
            request.RequesterId, new("IAM", request.RequesterId.ToString("D"), request.ScopeDigest), [request.RequesterId],
            new(Schema,Convert.ToBase64String(bytes),digest,[Policy.Ref]),null,request.Body.Reason,Guid.NewGuid(),at);
    }

    private async Task<Frozen> Verify(ApprovalSubmitCommandV2 s, CancellationToken ct)
    {
        scope.RequireTransaction();
        if (s.Scope != new ApprovalScopeV2(scope.EnvironmentId.ToString("D"),db.CurrentTenantId)
            || s.Subject.BusinessOwner!=BusinessOwner || s.Subject.BizType!=Biz || s.Subject.SubjectKind!=Kind
            || s.Snapshot.Schema!=Schema || s.Subject.ContentDigest!=s.Snapshot.Digest || s.Policy!=Policy) throw Missing();
        var payload = await Outgoing(db,scope.EnvironmentId,s.SubmissionId,ct);
        if (payload == null || !ApprovalCanonicalV2.Bytes(s).AsSpan().SequenceEqual(payload)) throw Missing();
        var frozen = JsonSerializer.Deserialize<Frozen>(Convert.FromBase64String(s.Snapshot.CanonicalBytesBase64),ApprovalBindingOwnerV2.Json)
            ?? throw Missing();
        if (s.Subject.SubjectId!=frozen.Request.ChangeId.ToString("D") || s.StarterId!=frozen.Request.RequesterId
            || frozen.Prerequisite.Coverage!="COMPLETE") throw Missing();
        return frozen;
    }

    private static Task<byte[]?> Outgoing(CP6Context db, Guid env, Guid submission, CancellationToken ct) =>
        db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_wms_ctrl_v3.outbox
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={env} AND submission_id={submission} AND kind='SUBMIT'
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())
            """).SingleOrDefaultAsync(ct);

    private async Task CheckActor(Guid actor, Frozen f, bool reviewer, CancellationToken ct)
    {
        try { await FeatureSources.RequireActor(db,actor,f.Request.Body.WarehouseCd,reviewer,ct); }
        catch (OrderPriceCorrectionException) { throw new ScopeAuthorizationExceptionV1("RESOURCE_NOT_FOUND",404); }
    }

    internal async Task<ApprovalBusinessIntakeProofV2> Intake(ApprovalSubmissionWireV2.Parsed incoming,CancellationToken ct)
    {
        var s = incoming.Value;
        var f = await Verify(s,ct);
        await CheckActor(s.StarterId,f,false,ct);
        await Registration(db,scope.EnvironmentId,ct);
        if ((await new FeatureSources(db,scope.EnvironmentId).Read(f.Request,ct)).SnapshotRef!=f.Prerequisite.SnapshotRef)
            throw Missing();
        return new(s.SubmissionId,Encoding.UTF8.GetString(ApprovalCanonicalV2.Bytes(new { s.Subject, s.Policy, incoming.Full })));
    }

    internal async Task<ApprovalBusinessDecisionProofV2> Decision(ApprovalSubmitCommandV2 s,Guid? principal,bool deciding,CancellationToken ct)
    {
        var f = await Verify(s,ct);
        var actor = (await current.GetAsync()).UserId;
        if (deciding && (actor == s.StarterId || principal == s.StarterId))
            throw new ScopeAuthorizationExceptionV1("FEATURE-SELF-APPROVAL",403);
        await CheckActor(actor,f,deciding,ct);
        if (principal.HasValue && principal.Value != actor) await CheckActor(principal.Value,f,deciding,ct);
        return new(Policy,1,"wms.feature",Encoding.UTF8.GetString(ApprovalCanonicalV2.Bytes(new { s.SubmissionId,actor,principal,s.Policy })));
    }

    internal static string[] Requirements(ApprovalSubmitCommandV2 s, ApprovalVoteV2[] votes, bool approved)
    {
        if (!votes.Any(v => v.Approved==approved && v.TaskId!=Guid.Empty && v.Authority.PrincipalId!=Guid.Empty
            && v.Authority.ActualHandlerId!=Guid.Empty && v.Authority.PrincipalId!=s.StarterId && v.Authority.ActualHandlerId!=s.StarterId))
            throw Missing();
        return [];
    }

    internal static async Task<FeatureDecision?> Exact(CP6Context db, ScopeAuthorizationFenceV1 scope,
        FeatureChange change, CancellationToken ct, ScopeAuthorizationLeaseV1? authority = null)
    {
        if (change.SubmissionId is not Guid submission) return null;
        var env = scope.EnvironmentId;
        var payload = await Outgoing(db,env,submission,ct) ?? throw Fenced();
        var original = ApprovalSubmissionWireV2.Parse(payload).Value;
        if (original.SubmissionId!=submission || original.Subject.SubjectId!=change.Id.ToString("D")
            || change.RequestedInstance!=FlowEngine.ApprovalInstanceId(original) || original.Policy!=Policy
            || original.StarterId!=change.Request.RequesterId || change.Prerequisite==null
            || !ApprovalCanonicalV2.Bytes(new Frozen(change.Request, change.Prerequisite)).AsSpan()
                .SequenceEqual(Convert.FromBase64String(original.Snapshot.CanonicalBytesBase64))) throw Fenced();
        var row = await db.Database.SqlQuery<Native>($"""
            SELECT d.payload AS "Payload",x.instance_id AS "BoundInstance",s.flow_version AS "Flow",
                s.binding_revision AS "Binding",s.timeline_id AS "Timeline",
                s.selection_json::jsonb->'registration'->>'evidenceMode' AS "Mode"
            FROM cp6_approval_intake_v2.submissions s JOIN cp6_approval_start_v2.starts x
              ON (x.environment_id,x.tenant_id,x.owner,x.submission_id)=(s.environment_id,s.tenant_id,s.owner,s.id)
            JOIN cp6_approval_decision_v2.decisions d
              ON (d.environment_id,d.tenant_id,d.instance_id,d.submission_id)=(x.environment_id,x.tenant_id,x.instance_id,s.id)
            WHERE s.environment_id={env} AND s.tenant_id={db.CurrentTenantId} AND s.id={submission}
              AND s.owner={BusinessOwner} AND s.payload={payload} AND x.flow_version=s.flow_version
              AND cp6_wms_ctrl_v3.committed(s.xmin) AND cp6_wms_ctrl_v3.committed(x.xmin) AND cp6_wms_ctrl_v3.committed(d.xmin)
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var parsed = ApprovalDecisionWireV2.Parse(row.Payload);
        var proof = await new ApprovalDecisionSourceV2(db,scope).Read(parsed,ct);
        var d = parsed.Value;
        if (proof.Original.Full!=parsed.Full || d.Subject!=original.Subject || d.Policy!=original.Policy
            || d.ConsumerOwner!=BusinessOwner || d.ProducerOwner!="Main Workflow" || d.Scope!=original.Scope
            || d.SubmissionId!=submission || d.InstanceId!=change.RequestedInstance || d.InstanceId!=row.BoundInstance
            || d.FlowDefVersionId!=row.Flow || d.BindingRevisionId!=row.Binding || d.BindingTimelineRevisionId!=row.Timeline
            || d.RoundId!=original.RoundId || d.DecisionMode!="HUMAN" || d.TerminalActor.GetProperty("kind").GetString()!="HUMAN_TASK"
            || proof.Mode!=row.Mode || row.Mode!=await Registration(db,env,ct)) throw Fenced();
        var actor = d.TerminalActor.GetProperty("actualHandlerId").GetGuid();
        var principal = d.TerminalActor.GetProperty("decisionPrincipalId").GetGuid();
        var status = d.Decision == "APPROVED" ? FlowInstanceStatus.Approved : FlowInstanceStatus.Rejected;
        var task = d.TerminalActor.GetProperty("taskId").GetGuid();
        var taskStatus = d.Decision == "APPROVED" ? FlowTaskStatus.Approved : FlowTaskStatus.Rejected;
        if (!await db.Wf_FlowInstances.AsNoTracking().AnyAsync(x => x.Id == d.InstanceId && x.Status == status
                && x.StarterId == original.StarterId && x.FlowDefVersionId == d.FlowDefVersionId, ct)
            || !await db.Wf_FlowTasks.AsNoTracking().AnyAsync(x => x.Id == task && x.InstanceId == d.InstanceId
                && x.Status == taskStatus && x.AssigneeId == principal, ct)) throw Fenced();
        if (actor==original.StarterId || principal==original.StarterId) throw Conflict("FEATURE-SELF-APPROVAL");
        if (actor!=principal) throw Fenced();
        if (authority!=null)
        {
            // 决定源已验证原件摘要。只取终态任务对应的原投票，不能将重新启用的映射当作旧代次。
            using var evidence = JsonDocument.Parse(proof.Evidence);
            var voteId = d.TerminalActor.GetProperty("permissionEvidenceRef").GetProperty("id").GetGuid();
            var votes = evidence.RootElement.GetProperty("votes").Deserialize<ApprovalVoteV2[]>(ApprovalBindingOwnerV2.Json);
            var vote = votes?.SingleOrDefault(v=>v.Id==voteId && v.TaskId==task && v.InstanceId==d.InstanceId);
            if (vote==null || vote.Approved!=(d.Decision=="APPROVED") || vote.Authority.PrincipalId!=principal ||
                vote.Authority.ActualHandlerId!=actor || vote.Authority.Assignment.SubmissionId!=submission ||
                vote.Authority.Scope!=authority.Snapshot)
                throw new ScopeAuthorizationExceptionV1("SCOPE_AUTHORITY_CHANGED",409);
            var instance = await db.Wf_FlowInstances.AsNoTracking().SingleAsync(x=>x.Id==d.InstanceId,ct);
            var current = await new ApproverResolver(db,exactConditions:true).ResolveAsync(vote.Authority.Assignment.Rule,
                new() { StarterUserId=instance.StarterId, VarsJson=instance.VarsJson });
            if (!current.ApproverIds.Contains(principal)) throw Fenced();
        }
        await FeatureSources.RequireActor(db,actor,change.Warehouse,true,ct);
        await FeatureSources.RequireActor(db,original.StarterId,change.Warehouse,false,ct);
        return new(new("Main Workflow",d.DecisionId.ToString("D"),d.Sequence,parsed.Full),submission,d.InstanceId,
            actor,d.Decision,d.DecidedAt,Convert.ToBase64String(row.Payload),proof.EvidenceHash);
    }
}
