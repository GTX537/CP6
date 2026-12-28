using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

// OA 接受、启动、办理各自提交。制造检验只签发送审包，激活时从同库读取已提交终票。
public sealed class IpqcApprovalV1(CP6Context db, ScopeAuthorizationFenceV1 fence, OperationsOwnerV1 authority)
{
    internal const string Owner = "Main.Mes.Ipqc.v1", Biz = "MES_IPQC_RETEST", Kind = "IPQC_RETEST_PACKET";
    internal const string Schema = "mes.ipqc.retest/1.0", Route = "/internal/mes/ipqc/retest-decisions/v1";
    private const string Workflow = "Main Workflow";
    private static ScopeAuthorizationExceptionV1 Invalid() => new("IPQC_APPROVAL_INVALID", 422);

    internal static IpqcPacketV1 Freeze(IpqcPacketDataV1 data)
    {
        var snapshot = ApprovalCanonicalV2.Bytes(data);
        var digest = ApprovalCanonicalV2.Digest(snapshot);
        var policy = new ApprovalPolicyV2(new(data.Policy.Owner, data.Policy.Id.ToString("D"), data.Policy.Version),
            data.Policy.Version, ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(data.Policy)));
        var subject = new ApprovalSubjectV2(Owner, Biz, Kind, data.Id.ToString("D"), "1", digest);
        var submission = new ApprovalSubmitCommandV2("oa.app/2.0", new(data.EnvironmentId.ToString("D"), data.TenantId),
            data.Id, Guid.NewGuid(), subject, policy, data.Id.ToString("D"), null,
            ApprovalBindingTimelineBuilderV2.Version(data.TaskRevision + 1), data.Proposer,
            new("IAM", data.Proposer.ToString("D"), Digest(data.Permission)),
            data.Inspectors.Append(data.Proposer).Distinct().Order().ToArray(),
            new(Schema, Convert.ToBase64String(snapshot), digest, [policy.Ref]), null, data.Reason, Guid.NewGuid(), data.CreatedAt);
        var wire = ApprovalSubmissionWireV2.Parse(ApprovalCanonicalV2.Bytes(submission));
        return new(new(IpqcParticipantV1.TaskOwner, data.Id, "1", digest.Value), data, submission.SubmissionId, wire.Canonical);
    }

    internal static async Task<IpqcPacketV1?> Original(CP6Context db, Guid environment, Guid submission, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT p.body AS "Value" FROM cp6_ipqc_v1.retest_packets p
            JOIN cp6_ipqc_v1.task_revisions r ON (r.tenant_id,r.environment_id,r.mode,r.root_id,r.task_id,r.revision,r.writer_xid)=
                (p.tenant_id,p.environment_id,p.mode,p.root_id,p.task_id,p.task_revision,p.writer_xid)
            JOIN cp6_main_owner_v1.operations j ON (j.tenant_id,j.owner,j.operation_id)=(r.tenant_id,r.owner,r.operation_id)
            WHERE p.tenant_id={db.CurrentTenantId} AND p.environment_id={environment} AND p.submission_id={submission}
                AND r.operation_id=p.packet_id AND r.actor_id=p.proposer AND r.action='I12'
                AND j.state='COMMITTED' AND j.result_bytes=r.body AND j.actor_id=r.actor_id
                AND p.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        return bytes == null ? null : Decode<IpqcPacketV1>(bytes);
    }

    private async Task<IpqcPacketV1> Verify(ApprovalSubmitCommandV2 s, bool current, CancellationToken ct)
    {
        fence.RequireTransaction();
        if (!authority.Owns(db) || !fence.Owns(db) || s.Scope != new ApprovalScopeV2(fence.EnvironmentId.ToString("D"), db.CurrentTenantId) ||
            s.Subject.BusinessOwner != Owner || s.Subject.BizType != Biz || s.Subject.SubjectKind != Kind ||
            s.Snapshot.Schema != Schema || s.Subject.ContentDigest != s.Snapshot.Digest) throw Invalid();
        var packet = await Original(db, fence.EnvironmentId, s.SubmissionId, ct) ?? throw Invalid();
        var p = packet.Data;
        if (p.Proposer != s.StarterId || p.TenantId != db.CurrentTenantId || p.EnvironmentId != fence.EnvironmentId ||
            p.Id != s.CommandId || s.Subject.SubjectId != p.Id.ToString("D") || s.Subject.BusinessRevision != "1" ||
            !packet.Submission.AsSpan().SequenceEqual(ApprovalCanonicalV2.Bytes(s)) ||
            !ApprovalCanonicalV2.Bytes(p).AsSpan().SequenceEqual(Convert.FromBase64String(s.Snapshot.CanonicalBytesBase64)) ||
            packet.Reference != new EngineeringSourceRefV1(IpqcParticipantV1.TaskOwner, p.Id, "1", s.Subject.ContentDigest.Value))
            throw Invalid();
        if (current && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_approval_binding_v2.registrations
                WHERE tenant_id={p.TenantId} AND environment_id={p.EnvironmentId} AND owner={Owner}
                  AND biz_type={Biz} AND subject_kind={Kind} AND snapshot_schema={Schema}
                  AND evidence_mode={p.Mode} AND enabled AND fixed_route={Route} AND audience='CP6.Services')
            AND NOT EXISTS(SELECT FROM cp6_ipqc_v1.task_revisions
                WHERE tenant_id={p.TenantId} AND environment_id={p.EnvironmentId} AND mode={p.Mode}
                  AND root_id={p.RootId} AND task_id={p.TaskId} AND revision>{p.TaskRevision + 1}) AS "Value"
            """).SingleAsync(ct)) throw Invalid();
        return packet;
    }

    internal async Task<ApprovalBusinessIntakeProofV2> Intake(ApprovalSubmissionWireV2.Parsed incoming, CancellationToken ct)
    {
        var packet = await Verify(incoming.Value, true, ct);
        try
        {
            var grant = await authority.IpqcSubmissionAuthorityAsync(packet.Data.Proposer, ct);
            var access = new OperationsAccessV1(db, authority, grant);
            await access.RequireWorkOrderIdentity(packet.Data.RootId, ct);
            if (access.ReadScopeVersion != packet.Data.Permission) throw Invalid();
        }
        catch (OrderPriceCorrectionException ex) { throw new ScopeAuthorizationExceptionV1(ex.Message, ex.Status, ex); }
        return new(packet.SubmissionId, Encoding.UTF8.GetString(ApprovalCanonicalV2.Bytes(new { packet.Reference, incoming.Full })));
    }

    private async Task<string> Permission(IpqcPacketV1 packet, Guid actor, CancellationToken ct)
    {
        try
        {
            var grant = await authority.AuthorityAsync(OperationsOwnerV1.Quality, "ipqc.approve", ct);
            var access = new OperationsAccessV1(db, authority, grant);
            if (actor != access.ActorId) throw Invalid();
            await access.RequireWorkOrderIdentity(packet.Data.RootId, ct);
            var query = await access.ActionAsync(OperationsOwnerV1.Quality, "query", ct);
            await query.RequireWorkOrderIdentity(packet.Data.RootId, ct);
            return Encoding.UTF8.GetString(ApprovalCanonicalV2.Bytes(new { actor, packet.SubmissionId,
                packet.Reference, access.ReadScopeVersion, queryVersion = query.ReadScopeVersion }));
        }
        catch (OrderPriceCorrectionException ex) { throw new ScopeAuthorizationExceptionV1(ex.Message, ex.Status, ex); }
    }

    internal async Task<ApprovalBusinessDecisionProofV2> Decision(ApprovalSubmitCommandV2 s, Guid? principal,
        bool deciding, CancellationToken ct)
    {
        var packet = await Verify(s, deciding, ct);
        var actor = await authority.CurrentSubjectAsync(ct);
        if (deciding && (actor != principal || s.SeparationSubjectIds.Contains(actor)))
            throw new ScopeAuthorizationExceptionV1("IPQC_APPROVAL_NOT_INDEPENDENT", 403);
        return new(s.Policy, 1, "mes.ipqc.retest", await Permission(packet, actor, ct));
    }

    internal static string[] Requirements(ApprovalSubmitCommandV2 s, ApprovalVoteV2[] votes, bool approved)
    {
        if (!votes.Any(v => v.Approved == approved && v.Authority.Assignment.SubmissionId == s.SubmissionId &&
            v.Authority.PrincipalId == v.Authority.ActualHandlerId && !s.SeparationSubjectIds.Contains(v.Authority.PrincipalId)))
            throw Invalid();
        return [];
    }

    private sealed record DecisionRow(byte[] Payload, Guid Instance, Guid Flow, Guid Binding, Guid Timeline);

    internal async Task<IpqcApprovalEvidenceV1> ExactApproval(IpqcPacketV1 packet, Guid decision, Guid actor, CancellationToken ct)
    {
        var submission = ApprovalSubmissionWireV2.Parse(packet.Submission).Value;
        if (!Equal(packet, await Verify(submission, false, ct))) throw Invalid();
        // 关系写锁覆盖子事务和已释放的保存点。当前事务内暂存的 OA 原件不能作准。
        await ResourceGateStoreV1.RequireNoLocalWrites(db, ["cp6_approval_intake_v2.submissions",
            "cp6_approval_start_v2.starts", "cp6_approval_decision_v2.decisions", "cp6_approval_decision_v2.votes",
            "cp6_approval_binding_v2.registrations"], ct);
        var row = await db.Database.SqlQuery<DecisionRow>($"""
            SELECT d.payload AS "Payload",x.instance_id AS "Instance",s.flow_version AS "Flow",
                s.binding_revision AS "Binding",s.timeline_id AS "Timeline"
            FROM cp6_approval_intake_v2.submissions s
            JOIN cp6_approval_start_v2.starts x ON (x.tenant_id,x.environment_id,x.owner,x.submission_id)=
                (s.tenant_id,s.environment_id,s.owner,s.id)
            JOIN cp6_approval_decision_v2.decisions d ON (d.tenant_id,d.environment_id,d.instance_id,d.submission_id)=
                (s.tenant_id,s.environment_id,x.instance_id,s.id)
            JOIN cp6_approval_binding_v2.registrations r ON (r.tenant_id,r.environment_id,r.owner)=(s.tenant_id,s.environment_id,s.owner)
            WHERE s.tenant_id={db.CurrentTenantId} AND s.environment_id={fence.EnvironmentId} AND s.owner={Owner}
                AND s.id={packet.SubmissionId} AND s.payload={packet.Submission} AND x.flow_version=s.flow_version
                AND d.id={decision} AND d.decision='APPROVED' AND r.biz_type={Biz} AND r.subject_kind={Kind}
                AND r.enabled AND r.evidence_mode={packet.Data.Mode} AND r.snapshot_schema={Schema} AND r.fixed_route={Route}
                AND r.audience='CP6.Services' AND r.revision::text=s.selection_json::jsonb->'registration'->>'revision'
            """).SingleOrDefaultAsync(ct) ?? throw Invalid();
        var parsed = ApprovalDecisionWireV2.Parse(row.Payload);
        var proof = await new ApprovalDecisionSourceV2(db, fence).Read(parsed, ct);
        var d = parsed.Value;
        if (proof.Original.Full != parsed.Full || proof.Mode != packet.Data.Mode || d.DecisionId != decision ||
            d.SubmissionId != packet.SubmissionId || d.StreamId != packet.SubmissionId || d.InstanceId != row.Instance ||
            d.InstanceId != FlowEngine.ApprovalInstanceId(submission) || d.Subject != submission.Subject ||
            d.Policy != submission.Policy || d.RoundId != submission.RoundId || d.Scope != submission.Scope ||
            d.ConsumerOwner != Owner || d.ProducerOwner != Workflow || d.FlowDefVersionId != row.Flow ||
            d.BindingRevisionId != row.Binding || d.BindingTimelineRevisionId != row.Timeline ||
            d.Decision != "APPROVED" || d.DecisionMode != "HUMAN" || d.TerminalActor.GetProperty("kind").GetString() != "HUMAN_TASK" ||
            d.TerminalActor.GetProperty("actualHandlerId").GetGuid() != actor ||
            d.TerminalActor.GetProperty("decisionPrincipalId").GetGuid() != actor || submission.SeparationSubjectIds.Contains(actor))
            throw Invalid();

        using var evidence = JsonDocument.Parse(proof.Evidence);
        var task = d.TerminalActor.GetProperty("taskId").GetGuid();
        var permission = d.TerminalActor.GetProperty("permissionEvidenceRef").Deserialize<ApprovalRefV2>(ApprovalBindingOwnerV2.Json);
        var votes = evidence.RootElement.GetProperty("votes").Deserialize<ApprovalVoteV2[]>(ApprovalBindingOwnerV2.Json);
        var vote = votes?.SingleOrDefault(v => v.TaskId == task && v.InstanceId == d.InstanceId &&
            permission == new ApprovalRefV2(Workflow, v.Id.ToString("D"), "permission/1"));
        if (vote == null || !vote.Approved || vote.Authority.PrincipalId != actor || vote.Authority.ActualHandlerId != actor ||
            vote.Authority.Assignment.SubmissionId != packet.SubmissionId || vote.Authority.Assignment.TaskId != task ||
            vote.Authority.Scope != await fence.ReadLocked(ct) || vote.BusinessReadEvidence != await Permission(packet, actor, ct))
            throw Invalid();
        var actual = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
        if (ApprovalTaskAuthorityV2.PermissionEvidence(actual, actual) != vote.Authority.PermissionJson ||
            !actual.ActionKeys.Contains("oa-inbox:approve") || !await (from a in db.Sys_MenuActions join m in db.Sys_Menus
                on a.MenuId equals m.MenuId where m.Enable && m.MenuKey == "oa-inbox" && a.ActionCode == "approve" select a).AnyAsync(ct))
            throw Invalid();
        var instance = await db.Wf_FlowInstances.AsNoTracking().SingleOrDefaultAsync(x => x.Id == d.InstanceId &&
            x.Status == FlowInstanceStatus.Approved && x.StarterId == submission.StarterId && x.FlowDefVersionId == row.Flow, ct);
        if (instance == null || !await db.Wf_FlowTasks.AsNoTracking().AnyAsync(x => x.InstanceId == d.InstanceId &&
            x.Id == task && x.Status == FlowTaskStatus.Approved && x.AssigneeId == actor, ct)) throw Invalid();
        var duty = await new ApproverResolver(db, exactConditions: true).ResolveAsync(vote.Authority.Assignment.Rule,
            new() { StarterUserId = instance.StarterId, VarsJson = instance.VarsJson });
        if (!duty.ApproverIds.Contains(actor)) throw Invalid();
        return new(new(Workflow, decision, d.Sequence, parsed.Full), d.StreamId, d.InstanceId, actor, packet.Reference,
            new(Workflow, vote.Id, "permission/1", ApprovalCanonicalV2.Hash(ApprovalCanonicalV2.Bytes(vote))),
            proof.EvidenceHash, d.DecidedAt);
    }
}
