using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Core.Services.Fin;

/// <summary>只读取 GL 已冻结的原件。OA 用户决定和 GL 业务应用分别授权。</summary>
public sealed class GlApprovalEvidenceV1(CP6Context db, ScopeAuthorizationFenceV1 scope, GlSourceApplication journals,
    IPermissionAggregator permissions, ICurrentPermissionContext current)
{
    private GlApprovalStoreV1 Store => new(db, scope.EnvironmentId);
    internal const string RequirementPrefix = "gl.journal";

    private sealed record Voter(Guid SubmissionId, Guid Principal, Guid Handler, ApprovalPolicyV2 Policy);

    private async Task<(GlApprovalStoreV1.Frozen Frozen, GlApprovalStoreV1.PolicyRow Policy)> Original(
        ApprovalSubmitCommandV2 original, CancellationToken ct)
    {
        var store = Store;
        var frozen = await store.Submission(original.SubmissionId, ct) ?? throw GlApprovalStoreV1.Unavailable();
        var stored = frozen.Original();
        if (!stored.Canonical.AsSpan().SequenceEqual(ApprovalCanonicalV2.Bytes(original))
            || original.Scope != new ApprovalScopeV2(scope.EnvironmentId.ToString("D"), db.CurrentTenantId))
            throw new ScopeAuthorizationExceptionV1("GL_SUBMISSION_EVIDENCE_CONFLICT", 422);
        var policy = await store.Policy(frozen.Ledger, original.Subject.SubjectKind, original.Policy, ct);
        if (policy?.Reference != original.Policy) throw GlApprovalStoreV1.Unavailable();
        return (frozen, policy);
    }

    private async Task Validate(GlApprovalStoreV1.Frozen frozen, UserPermissionContext actor, string? action, CancellationToken ct)
    {
        try { await journals.ValidateApprovalParticipant(frozen, actor, action, ct); }
        catch (OrderPriceCorrectionException error) when (error.Status == 404)
        { throw new ScopeAuthorizationExceptionV1("RESOURCE_NOT_FOUND", 404); }
        catch (OrderPriceCorrectionException error) { throw new ScopeAuthorizationExceptionV1(error.Message, error.Status, error); }
    }

    internal async Task<ApprovalBusinessIntakeProofV2> VerifyIntake(ApprovalSubmissionWireV2.Parsed incoming, CancellationToken ct)
    {
        var (frozen, policy) = await Original(incoming.Value, ct);
        if (await Store.BindingMode(incoming.Value.Subject.SubjectKind, ct) != frozen.Mode)
            throw new ScopeAuthorizationExceptionV1("GL_APPROVAL_BINDING_CHANGED", 409);
        await Validate(frozen, await permissions.BuildAsync(incoming.Value.StarterId, ct), "submit", ct);
        if ((await Store.CurrentPolicy(frozen.Ledger, incoming.Value.Subject.SubjectKind, ct))?.Reference != policy.Reference)
            throw new ScopeAuthorizationExceptionV1("GL_APPROVAL_POLICY_STALE", 409);
        return new(frozen.Id, Encoding.UTF8.GetString(ApprovalCanonicalV2.Bytes(new
        {
            owner = GlOwner, frozen.Id, frozen.Journal, frozen.Revision, frozen.Ledger, frozen.Digest, policy = policy.Reference,
        })));
    }

    internal async Task<ApprovalBusinessDecisionProofV2> ReadDecisionPolicy(ApprovalSubmitCommandV2 original,
        Guid? principal, bool deciding, CancellationToken ct)
    {
        var (frozen, policy) = await Original(original, ct);
        var actual = await current.GetAsync();
        var assigned = principal ?? actual.UserId;
        var action = deciding ? "review-decide" : null;
        await Validate(frozen, actual, action, ct);
        if (assigned != actual.UserId) await Validate(frozen, await permissions.BuildAsync(assigned, ct), action, ct);
        if (deciding)
        {
            if (original.SeparationSubjectIds.Contains(actual.UserId) || original.SeparationSubjectIds.Contains(assigned)
                || original.StarterId == assigned || original.StarterId == actual.UserId)
                throw new ScopeAuthorizationExceptionV1("GL_APPROVAL_SEPARATION_REQUIRED", 403);
            await RequireCurrentReview(frozen, original, ct);
        }
        var value = policy.Value();
        return new(value, value.HumanApprovals, RequirementPrefix, Encoding.UTF8.GetString(ApprovalCanonicalV2.Bytes(
            new Voter(original.SubmissionId, assigned, actual.UserId, policy.Reference))));
    }

    internal async Task<ApprovalBusinessDecisionProofV2> ReadConnectorResumePolicy(ApprovalSubmitCommandV2 original,
        CancellationToken ct)
    {
        // 工作流连接器已验证服务授权；终态继续使用既有的人票和职责凭证。
        var (frozen, row) = await Original(original, ct);
        await RequireCurrentReview(frozen, original, ct);
        var policy = row.Value();
        return new(policy, policy.HumanApprovals, RequirementPrefix, string.Empty);
    }

    private async Task RequireCurrentReview(GlApprovalStoreV1.Frozen frozen, ApprovalSubmitCommandV2 original, CancellationToken ct)
    {
        if ((await Store.CurrentPolicy(frozen.Ledger, original.Subject.SubjectKind, ct))?.Reference != original.Policy)
            throw new ScopeAuthorizationExceptionV1("GL_APPROVAL_POLICY_STALE", 409);
        if (await Store.Withdrawal(frozen.Id, ct) is not null)
            throw new ScopeAuthorizationExceptionV1("GL_APPROVAL_WITHDRAWN", 409);
    }

    internal async Task<string> Withdrawal(ApprovalSubmitCommandV2 original, ApprovalWithdrawCommandV2 withdrawal,
        bool recheck, CancellationToken ct)
    {
        var (frozen, _) = await Original(original, ct);
        var stored = await Store.Withdrawal(frozen.Id, ct);
        var actor = withdrawal.Fact.Actor;
        if (stored is null || !stored.Canonical.AsSpan().SequenceEqual(ApprovalCanonicalV2.Bytes(withdrawal))
            || withdrawal.Fact.Subject != original.Subject || withdrawal.Fact.PolicyRef != original.Policy.Ref
            || actor.RequesterId != original.StarterId || actor.ActualHandlerId != actor.RequesterId
            || withdrawal.Fact.OwnerWithdrawalRef.Owner != GlWithdrawalOwner)
            throw new ScopeAuthorizationExceptionV1("WITHDRAW_FACT_MISMATCH", 422);
        if (recheck) await Validate(frozen, await permissions.BuildAsync(actor.RequesterId, ct), "review-withdraw", ct);
        return Encoding.UTF8.GetString(ApprovalCanonicalV2.Bytes(new { owner = GlOwner, frozen.Id, stored.Hash, actor }));
    }

    internal static string[] ValidateRequirements(ApprovalSubmitCommandV2 original, ApprovalBusinessDecisionProofV2 proof,
        ApprovalVoteV2[] votes, bool approved)
    {
        if (proof.FrozenPolicy is not GlApprovalPolicyV1 policy || !HasHumanVotes(original, policy, votes, approved))
            throw new ScopeAuthorizationExceptionV1("GL_HUMAN_APPROVAL_REQUIRED", 422);
        return [];
    }

    private static bool HasHumanVotes(ApprovalSubmitCommandV2 original, GlApprovalPolicyV1 policy, ApprovalVoteV2[] votes, bool approved)
    {
        var matched = votes.Where(v => v.Approved == approved && v.TaskId != Guid.Empty && v.Authority.PrincipalId != Guid.Empty
            && v.Authority.ActualHandlerId != Guid.Empty && !original.SeparationSubjectIds.Contains(v.Authority.PrincipalId)
            && !original.SeparationSubjectIds.Contains(v.Authority.ActualHandlerId) && original.StarterId != v.Authority.PrincipalId
            && original.StarterId != v.Authority.ActualHandlerId && VoteMatches(v)).ToArray();
        var required = approved ? policy.HumanApprovals : 1;
        return matched.Select(x => x.Authority.PrincipalId).Distinct().Count() >= required
            && matched.Select(x => x.Authority.ActualHandlerId).Distinct().Count() >= required;

        bool VoteMatches(ApprovalVoteV2 vote)
        {
            try
            {
                var record = JsonSerializer.Deserialize<Voter>(vote.BusinessReadEvidence, ApprovalBindingOwnerV2.Json);
                return record == new Voter(original.SubmissionId, vote.Authority.PrincipalId, vote.Authority.ActualHandlerId, original.Policy);
            }
            catch (JsonException) { return false; }
        }
    }

    internal static bool ValidActor(ApprovalSubmitCommandV2 original, GlApprovalPolicyV1 policy,
        ApprovalDecisionEnvelopeV2 decision, string evidence)
    {
        var terminal = decision.TerminalActor;
        var kind = terminal.GetProperty("kind").GetString();
        if (kind == "SUBMITTER_WITHDRAWAL") return decision.Decision == "WITHDRAWN" && decision.DecisionMode == "WITHDRAWAL"
            && terminal.GetProperty("requesterId").GetGuid() == original.StarterId;
        using var doc = JsonDocument.Parse(evidence);
        var body = doc.RootElement;
        if (!body.TryGetProperty("profile", out var profile) || profile.GetString() != "oa.app.decision-evidence/2.0"
            || !body.TryGetProperty("decisionId", out var id) || !id.TryGetGuid(out var decisionId) || decisionId != decision.DecisionId
            || !body.TryGetProperty("decisionPolicyVersion", out var version)
            || version.Deserialize<ApprovalPolicyV2>(ApprovalBindingOwnerV2.Json) != original.Policy) return false;
        if (kind == "SYSTEM_EXECUTION"
            && terminal.GetProperty("policyRef").Deserialize<ApprovalRefV2>(ApprovalBindingOwnerV2.Json) != original.Policy.Ref)
            return false;
        if (decision.DecisionMode == "SYSTEM_POLICY")
        {
            if (kind != "SYSTEM_EXECUTION" || policy.SystemRequirementIds is not { Length: > 0 } required
                || !body.TryGetProperty("satisfiedRequirementIds", out var recorded)) return false;
            var ids = recorded.Deserialize<string[]>(ApprovalBindingOwnerV2.Json);
            return ids is not null && ids.SequenceEqual(decision.SatisfiedRequirementIds)
                && required.Length == ids.Length && required.ToHashSet(StringComparer.Ordinal).SetEquals(ids);
        }
        if (decision.DecisionMode != "HUMAN" || !body.TryGetProperty("votes", out var entries)) return false;
        var votes = entries.Deserialize<ApprovalVoteV2[]>(ApprovalBindingOwnerV2.Json) ?? [];
        var approved = decision.Decision == "APPROVED";
        if (!HasHumanVotes(original, policy, votes, approved)) return false;
        if (kind == "SYSTEM_EXECUTION") return true;
        return kind == "HUMAN_TASK" && votes.Any(v => v.Approved == approved && v.TaskId == terminal.GetProperty("taskId").GetGuid()
            && v.Authority.PrincipalId == terminal.GetProperty("decisionPrincipalId").GetGuid()
            && v.Authority.ActualHandlerId == terminal.GetProperty("actualHandlerId").GetGuid());
    }
}
