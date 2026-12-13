using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Wf;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wf;

public partial class FlowEngine
{
    private bool _approvalDecisionV2;

    internal async Task<Wf_FlowInstance> StageApprovalConnectorResumeV2(ApprovalSubmitCommandV2 original,
        Guid root, Wf_FlowInstance instance, Wf_FlowToken token, FlowSchema schema,
        Dictionary<string, object?> output, CancellationToken ct)
    {
        if (!_db.Database.IsNpgsql() || _db.Database.CurrentTransaction == null || _db.ChangeTracker.HasChanges() ||
            ApprovalInstanceId(original) != root || instance.Creator != ApprovalRuntimeV2)
            throw new ScopeAuthorizationExceptionV1("APP_DECISION_TRANSACTION_REQUIRED");
        _approvalStartV2 = true;
        _approvalDecisionV2 = true;
        _approvalOriginal = original;
        await StageServiceSuccess(instance, token, schema, output);
        await DrainApprovalSubflows(ct);
        return await _db.Wf_FlowInstances.SingleAsync(x => x.Id == root, ct);
    }

    internal async Task<ConnectorFailureRoute> StageApprovalConnectorFailureV2(ApprovalSubmitCommandV2 original,
        Wf_FlowInstance instance, Wf_FlowToken token, FlowSchema schema, string reason, CancellationToken ct)
    {
        if (!_db.Database.IsNpgsql() || _db.Database.CurrentTransaction == null || _db.ChangeTracker.HasChanges() ||
            ApprovalInstanceId(original) != instance.Id || instance.Creator != ApprovalRuntimeV2)
            throw new ScopeAuthorizationExceptionV1("FAILURE_RECORDER_UNAVAILABLE", 409);
        _approvalStartV2 = true;
        _approvalDecisionV2 = true;
        _approvalOriginal = original;
        var route = await StageConnectorFailureAsync(instance, token, schema, reason);
        if (route.State != "INTEGRITY_HOLD") await DrainApprovalSubflows(ct);
        // 已采用的 APP 终结校验要求成功原件与原人工票。失败路由到达该边界时回滚整笔本地应用。
        if (instance.Status is FlowInstanceStatus.Approved or FlowInstanceStatus.Rejected)
            throw new ScopeAuthorizationExceptionV1("FAILURE_RECORDER_UNAVAILABLE", 409);
        return route;
    }

    // The Owner has already locked the native Scope, command, instance and task, checked
    // both versions and acquired current human authority. This adapter only stages the
    // existing algorithm; its caller records the vote/decision and owns the single commit.
    internal async Task<Wf_FlowInstance> StageApprovalDecisionV2(FlowPublicationV2 publication,
        ApprovalSubmitCommandV2 original, ApprovalTaskAuthorityEvidenceV2 authority,
        bool approve, string comment, CancellationToken ct)
    {
        if (!_db.Database.IsNpgsql() || _db.Database.CurrentTransaction == null || _db.ChangeTracker.HasChanges())
            throw new ScopeAuthorizationExceptionV1("APP_DECISION_TRANSACTION_REQUIRED");
        _approvalStartV2 = true;
        _approvalDecisionV2 = true;
        _approvalOriginal = original;
        _approvalPublications.Add(publication.VersionId, publication);
        if (publication.VersionId != authority.Assignment.FlowVersionId
            || original.SubmissionId != authority.Assignment.SubmissionId)
            throw new ScopeAuthorizationExceptionV1("APP_TASK_EVIDENCE_UNAVAILABLE");
        await ActOnceAsync(authority.Assignment.TaskId, authority.ActualHandlerId, approve, comment, authority.OnBehalfOfId);
        await DrainApprovalSubflows(ct);
        ct.ThrowIfCancellationRequested();
        return await _db.Wf_FlowInstances.SingleAsync(x => x.Id == authority.Assignment.InstanceId, ct);
    }
}
