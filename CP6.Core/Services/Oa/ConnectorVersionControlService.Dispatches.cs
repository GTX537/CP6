using System.Text.Json;
using CP6.Core.Services.Wf;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Oa;

public sealed partial class ConnectorVersionControlService
{
    private sealed record DispatchView(Guid JobId, string State, string TransportState, string? OriginalQueryState,
        string Adoption, string? ResultState, string? WorkflowResume, Guid? ResumeReceiptId,
        string BusinessOwnerApplication, string? BusinessOwnerEvidence, Guid? AssessmentId, string? EffectKnowledge,
        string? Retryability, Guid? TerminalFailureId, string? TerminalFailureReason, string FailureApplication,
        Guid? FailureReceiptId);

    public Task<JsonElement> DispatchesAsync(Guid rootId, Guid versionId, int page, CancellationToken ct) => Read(async (actor, token) =>
    {
        if (page is < 1 or > 1000000) throw Error("PAGE_INVALID", 400);
        await Require(actor, Permission("CONNECTOR", "control"), token);
        var root = await Root("CONNECTOR", rootId, token);
        var version = await Exact(root, versionId, token);
        if (!await CanReadSource(version, actor, token)) throw Error("RESOURCE_NOT_FOUND", 404);
        var readHistory = await HasRecoveryPermission(db, actor, "conn.history", token);
        var rows = await db.Database.SqlQuery<DispatchView>($"""
            SELECT m.id AS "JobId",
              CASE WHEN m.state IN ('DISPATCH_ADMITTED','SENT','OUTCOME_UNKNOWN') AND (
                   c.job_id IS NOT NULL OR v.state<>'ENABLED' OR NOT coalesce(p.enabled,false) OR
                   NOT coalesce(f.enabled,false) OR a.job_id IS NOT NULL AND NOT EXISTS (
                       SELECT FROM public."Sys_Users" u WHERE u."TenantId"=m.tenant_id AND u."Id"=a.starter_id
                         AND u."Enable" AND (u."LockedUntil" IS NULL OR u."LockedUntil"<=clock_timestamp())))
                THEN 'CANCELLATION_REQUESTED' ELSE m.state END AS "State",
              coalesce(send.state,m.state) AS "TransportState", probe.state AS "OriginalQueryState",
              CASE WHEN a.simulated THEN 'SIMULATED' WHEN a.job_id IS NOT NULL THEN 'ADOPTED' ELSE 'UNPROVEN' END AS "Adoption",
              CASE WHEN quarantine.conflict AND {readHistory} THEN 'RESULT_CONFLICT_QUARANTINED'
                   WHEN quarantine.conflict THEN 'QUARANTINED'
                   WHEN r.id IS NOT NULL THEN 'SUCCEEDED' WHEN quarantine.present THEN 'QUARANTINED' END AS "ResultState",
              coalesce(ap.state, CASE WHEN r.id IS NOT NULL AND NOT quarantine.conflict THEN CASE WHEN
                  i."Id" IS NULL OR i."Status" IN ({FlowInstanceStatus.Approved},{FlowInstanceStatus.Rejected},{FlowInstanceStatus.Withdrawn}) OR
                  t."Id" IS NULL OR t."Status"<>{FlowTokenStatus.Active} OR t."InstanceId"<>a.instance_id OR t."NodeId"<>a.node_id
                THEN 'STALE_TOKEN' ELSE 'HELD' END END) AS "WorkflowResume",
              ap.receipt_id AS "ResumeReceiptId",
              coalesce(owner_receipt.state,'UNPROVEN') AS "BusinessOwnerApplication",
              owner_receipt.evidence AS "BusinessOwnerEvidence",
              assessment.id AS "AssessmentId",assessment.effect_knowledge AS "EffectKnowledge",
              assessment.retryability AS "Retryability",fct.id AS "TerminalFailureId",fct.reason AS "TerminalFailureReason",
              coalesce(fa.state,CASE WHEN fct.id IS NOT NULL THEN 'PENDING' ELSE 'NOT_REQUIRED' END) AS "FailureApplication",
              fa.receipt_id AS "FailureReceiptId"
            FROM cp6_oa_conn_v1.runtime_members m
            JOIN cp6_oa_conn_v1.version_control v ON (v.tenant_id,v.environment_id,v.root_id,v.version_id)=
                (m.tenant_id,m.environment_id,m.root_id,m.version_id)
            LEFT JOIN cp6_oa_conn_v1.profile_control p ON (p.tenant_id,p.environment_id,p.profile_id)=
                (m.tenant_id,m.environment_id,{version.ProfileId})
            LEFT JOIN cp6_scope_authorization_v1.fences f ON (f.tenant_id,f.environment_id,f.logical_domain)=
                (m.tenant_id,m.environment_id,'WF_AUTH')
            LEFT JOIN cp6_oa_conn_v1.dispatch_admissions a ON (a.tenant_id,a.environment_id,a.job_id)=(m.tenant_id,m.environment_id,m.id)
                AND (a.root_id,a.version_id)=(m.root_id,m.version_id)
            LEFT JOIN cp6_oa_conn_v1.dispatch_cancellations c ON (c.tenant_id,c.environment_id,c.job_id)=(a.tenant_id,a.environment_id,a.job_id)
            LEFT JOIN cp6_oa_conn_v1.result_inbox r ON (r.tenant_id,r.environment_id,r.job_id)=(a.tenant_id,a.environment_id,a.job_id)
            LEFT JOIN cp6_oa_conn_v1.result_applications ap ON (ap.tenant_id,ap.environment_id,ap.job_id)=(r.tenant_id,r.environment_id,r.job_id)
            LEFT JOIN LATERAL (
                SELECT count(*)>0 AS present,coalesce(bool_or(q.reason='RESULT_CONFLICT_QUARANTINED' AND q.payload_sha256=r.payload_sha256),false) AS conflict
                FROM cp6_oa_conn_v1.result_quarantine q
                WHERE (q.tenant_id,q.environment_id,q.job_id)=(a.tenant_id,a.environment_id,a.job_id)
            ) quarantine ON true
            LEFT JOIN cp6_oa_conn_v1.terminal_failures fct ON {readHistory} AND
                (fct.tenant_id,fct.environment_id,fct.job_id)=(a.tenant_id,a.environment_id,a.job_id)
            LEFT JOIN cp6_oa_conn_v1.failure_applications fa ON (fa.tenant_id,fa.environment_id,fa.job_id)=(fct.tenant_id,fct.environment_id,fct.job_id)
            LEFT JOIN LATERAL (
                SELECT x.id,x.effect_knowledge,x.retryability FROM cp6_oa_conn_v1.result_assessments x
                WHERE {readHistory} AND (x.tenant_id,x.environment_id,x.job_id)=(a.tenant_id,a.environment_id,a.job_id)
                  AND (fct.id IS NULL OR x.id=fct.assessment_id)
                ORDER BY (x.effect_knowledge='EFFECT_OCCURRED') DESC,x.attempt DESC LIMIT 1
            ) assessment ON true
            LEFT JOIN public."Wf_FlowInstance" i ON i."TenantId"=r.tenant_id AND i."Id"=a.instance_id
            LEFT JOIN public."Wf_FlowToken" t ON t."TenantId"=r.tenant_id AND t."Id"=a.token_id
            LEFT JOIN cp6_approval_runtime_v2.instances app_member
              ON ap.state='APPLIED' AND (app_member.tenant_id,app_member.environment_id,app_member.instance_id)=(a.tenant_id,a.environment_id,a.instance_id)
            LEFT JOIN cp6_approval_decision_v2.decisions app_decision
              ON (app_decision.tenant_id,app_decision.environment_id,app_decision.instance_id,app_decision.submission_id)=
                 (app_member.tenant_id,app_member.environment_id,app_member.root_instance_id,app_member.submission_id)
            LEFT JOIN LATERAL (
                SELECT CASE WHEN NOT g.completed THEN 'PENDING_GAP' ELSE convert_from(x.payload,'UTF8')::jsonb->>'application' END AS state,
                  CASE x.audit_json::jsonb->>'evidenceMode' WHEN 'DEMO' THEN 'SIMULATED' WHEN 'REAL' THEN 'ADOPTED' END AS evidence
                FROM cp6_approval_receipt_v2.streams s
                LEFT JOIN cp6_approval_receipt_v2.gaps g ON (g.tenant_id,g.environment_id,g.stream_id)=(s.tenant_id,s.environment_id,s.id)
                LEFT JOIN cp6_approval_receipt_v2.inbox x ON (x.tenant_id,x.environment_id,x.stream_id,x.receipt_id,x.revision)=
                    (s.tenant_id,s.environment_id,s.id,s.latest_receipt_id,s.highest_revision)
                WHERE (s.tenant_id,s.environment_id,s.decision_id)=(ap.tenant_id,ap.environment_id,coalesce(ap.decision_id,app_decision.id))
                  AND cp6_approval_receipt_v2.ready()
            ) owner_receipt ON true
            LEFT JOIN LATERAL (
                SELECT o.state FROM cp6_oa_conn_v1.dispatch_observations o
                WHERE (o.tenant_id,o.environment_id,o.job_id)=(a.tenant_id,a.environment_id,a.job_id) AND o.source='SEND'
                ORDER BY o.attempt DESC LIMIT 1
            ) send ON true
            LEFT JOIN LATERAL (
                SELECT o.state FROM cp6_oa_conn_v1.dispatch_observations o
                WHERE (o.tenant_id,o.environment_id,o.job_id)=(a.tenant_id,a.environment_id,a.job_id) AND o.source='ORIGINAL_QUERY'
                ORDER BY (o.state='ORIGINAL_OPERATION_OBSERVED') DESC, o.attempt DESC LIMIT 1
            ) probe ON true
            WHERE m.tenant_id={Tenant} AND m.environment_id={Environment} AND m.root_id={root.Id} AND m.version_id={version.Id}
                AND m.kind='DISPATCH'
            ORDER BY m.id OFFSET {(page - 1) * 100} LIMIT 101
            """).ToArrayAsync(token);
        // 缺历史权和缺原件都使用原派发列表形状。隔离仅公开原有通用状态。
        var entries = rows.Take(100).Select(row => readHistory && (row.AssessmentId != null || row.TerminalFailureId != null)
            ? (object)row
            : new { row.JobId, row.State, row.TransportState, row.OriginalQueryState, row.Adoption, row.ResultState,
                row.WorkflowResume, row.ResumeReceiptId, row.BusinessOwnerApplication, row.BusinessOwnerEvidence });
        return Value(new { page, hasNext = rows.Length > 100, entries });
    }, ct);
}
