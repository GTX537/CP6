using CP6.Core.Services.Fin;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;

namespace CP6.Core.Services.Oa;

internal sealed record ApprovalBusinessIntakeProofV2(Guid FrozenSubmissionId,string Evidence);
internal sealed record ApprovalBusinessDecisionProofV2(object FrozenPolicy,int RequiredHumanApprovals,
    string RequirementPrefix,string ReadAuthority);

/// <summary>Explicit local participants selected by the frozen business Owner. No fallback
/// to another domain's policy and no caller-supplied evidence provider.</summary>
public sealed class ApprovalBusinessEvidenceV2(ToolDispositionApprovalOwnerV1 tools,ControlledDocumentReviewOwnerV1? documents=null,RequirementSetReviewOwnerV1? sets=null,IterationReviewOwnerV1? iterations=null,LocationRuleReviewOwnerV1? rules=null,GlApprovalEvidenceV1? gl=null,BudgetApprovalEvidenceV1? budget=null,AssetApprovalEvidenceV1? asset=null,FeatureApproval? feature=null,Erp.QuoteApprovalParticipantV1? quotes=null,
    Mes.IpqcApprovalV1? ipqc=null)
{
    internal Task<string> Withdrawal(ApprovalSubmitCommandV2 original,ApprovalWithdrawCommandV2 command,bool current,CancellationToken ct)
        =>original.Subject.BusinessOwner == ApprovalBusinessProfileV2.QuoteOwner && quotes != null
            ?quotes.Withdrawal(original, command, current, ct)
            :original.Subject.BusinessOwner==ToolDispositionStoreV1.DispositionOwner
            ?tools.WithdrawalEvidence(original,command,current,ct)
            :original.Subject.BusinessOwner==IterationReviewStoreV1.Owner && iterations!=null
            ?iterations.WithdrawalEvidence(original,command,current,ct)
            :original.Subject.BusinessOwner==ControlledDocumentReviewStoreV1.Owner && documents!=null
            ?documents.WithdrawalEvidence(original,command,current,ct)
            :original.Subject.BusinessOwner==RequirementSetReviewStoreV1.Owner && sets!=null
            ?sets.WithdrawalEvidence(original,command,current,ct)
            :original.Subject.BusinessOwner==LocationRuleReviewStoreV1.Owner && rules!=null
            ?rules.WithdrawalEvidence(original,command,current,ct)
            :original.Subject.BusinessOwner == ApprovalBusinessProfileV2.GlOwner && gl != null
            ?gl.Withdrawal(original, command, current, ct)
            :original.Subject.BusinessOwner == ApprovalBusinessProfileV2.AssetOwner && asset != null
            ?asset.Withdrawal(original, command, current, ct)
            :original.Subject.BusinessOwner == ApprovalBusinessProfileV2.BudgetOwner && budget != null
            ?budget.Withdrawal(original, command, current, ct)
            :throw new ScopeAuthorizationExceptionV1("WITHDRAW_OWNER_NOT_ADOPTED",422);
    internal async Task<ApprovalBusinessIntakeProofV2> Intake(ApprovalSubmissionWireV2.Parsed incoming,CancellationToken ct)
    {
        if (incoming.Value.Subject.BusinessOwner == Mes.IpqcApprovalV1.Owner && ipqc != null)
            return await ipqc.Intake(incoming, ct);
        if (incoming.Value.Subject.BusinessOwner == FeatureApproval.BusinessOwner && feature != null)
            return await feature.Intake(incoming,ct);
        if (incoming.Value.Subject.BusinessOwner == ApprovalBusinessProfileV2.QuoteOwner && quotes != null)
            return await quotes.Intake(incoming, ct);
        if(incoming.Value.Subject.BusinessOwner=="Main.Wms.ToolDisposition.v1")
        {var p=await tools.VerifyIntakeEvidence(incoming,ct);return new(p.FrozenSubmissionId,p.Evidence);}
        if(incoming.Value.Subject.BusinessOwner==ControlledDocumentReviewStoreV1.Owner && documents!=null)
            return await documents.VerifyIntakeEvidence(incoming,ct);
        if(incoming.Value.Subject.BusinessOwner==LocationRuleReviewStoreV1.Owner && rules!=null)
            return await rules.VerifyIntakeEvidence(incoming,ct);
        if(incoming.Value.Subject.BusinessOwner==RequirementSetReviewStoreV1.Owner && sets!=null)
            return await sets.VerifyIntakeEvidence(incoming,ct);
        if(incoming.Value.Subject.BusinessOwner==IterationReviewStoreV1.Owner && iterations!=null)
            return await iterations.VerifyIntakeEvidence(incoming,ct);
        if (incoming.Value.Subject.BusinessOwner == ApprovalBusinessProfileV2.GlOwner && gl != null)
            return await gl.VerifyIntake(incoming, ct);
        if (incoming.Value.Subject.BusinessOwner == ApprovalBusinessProfileV2.AssetOwner && asset != null)
            return await asset.VerifyIntake(incoming, ct);
        if (incoming.Value.Subject.BusinessOwner == ApprovalBusinessProfileV2.BudgetOwner && budget != null)
            return await budget.VerifyIntake(incoming, ct);
        throw new ScopeAuthorizationExceptionV1("BUSINESS_EVIDENCE_OWNER_UNAVAILABLE",422);
    }
    internal async Task<ApprovalBusinessDecisionProofV2> Decision(ApprovalSubmitCommandV2 original,
        Guid? principal,bool deciding,CancellationToken ct,bool approving=true)
    {
        if (original.Subject.BusinessOwner == Mes.IpqcApprovalV1.Owner && ipqc != null)
            return await ipqc.Decision(original, principal, deciding, ct);
        if (original.Subject.BusinessOwner == FeatureApproval.BusinessOwner && feature != null)
            return await feature.Decision(original,principal,deciding,ct);
        if (original.Subject.BusinessOwner == ApprovalBusinessProfileV2.QuoteOwner && quotes != null)
            return await quotes.Decision(original, principal, deciding, ct);
        if(original.Subject.BusinessOwner=="Main.Wms.ToolDisposition.v1")
        {var p=await tools.ReadDecisionPolicy(original,ct,principal);return new(p.FrozenPolicy,p.FrozenPolicy.Body.RequiredHumanApprovals,"tool",p.ReadAuthority);}
        if(original.Subject.BusinessOwner==ControlledDocumentReviewStoreV1.Owner && documents!=null)
            return await documents.ReadDecisionPolicy(original,principal,deciding,ct);
        if(original.Subject.BusinessOwner==LocationRuleReviewStoreV1.Owner && rules!=null)
            return await rules.ReadDecisionPolicy(original,principal,deciding,ct,approving);
        if(original.Subject.BusinessOwner==RequirementSetReviewStoreV1.Owner && sets!=null)
            return await sets.ReadDecisionPolicy(original,principal,deciding,ct,approving);
        if(original.Subject.BusinessOwner==IterationReviewStoreV1.Owner && iterations!=null)
            return await iterations.ReadDecisionPolicy(original,principal,deciding,ct,approving);
        if (original.Subject.BusinessOwner == ApprovalBusinessProfileV2.GlOwner && gl != null)
            return await gl.ReadDecisionPolicy(original, principal, deciding, ct);
        if (original.Subject.BusinessOwner == ApprovalBusinessProfileV2.AssetOwner && asset != null)
            return await asset.ReadDecisionPolicy(original, principal, deciding, ct);
        if (original.Subject.BusinessOwner == ApprovalBusinessProfileV2.BudgetOwner && budget != null)
            return await budget.ReadDecisionPolicy(original, principal, deciding, ct);
        throw new ScopeAuthorizationExceptionV1("BUSINESS_EVIDENCE_OWNER_UNAVAILABLE",422);
    }
    internal Task<ApprovalBusinessDecisionProofV2> ConnectorResumePolicy(ApprovalSubmitCommandV2 original, CancellationToken ct)
        => original.Subject.BusinessOwner == ApprovalBusinessProfileV2.GlOwner && gl is not null
            ? gl.ReadConnectorResumePolicy(original, ct)
            : original.Subject.BusinessOwner == ApprovalBusinessProfileV2.AssetOwner && asset is not null
            ? asset.ReadConnectorResumePolicy(original, ct)
            : original.Subject.BusinessOwner == ApprovalBusinessProfileV2.BudgetOwner && budget is not null
            ? budget.ReadConnectorResumePolicy(original, ct)
            : Decision(original, null, false, ct);

    internal Task<string[]> Requirements(ApprovalSubmitCommandV2 original,ApprovalBusinessDecisionProofV2 policy,
        ApprovalVoteV2[] votes,bool approved,CancellationToken ct)
    {
        if (original.Subject.BusinessOwner == Mes.IpqcApprovalV1.Owner && ipqc != null)
            return Task.FromResult(Mes.IpqcApprovalV1.Requirements(original, votes, approved));
        if (original.Subject.BusinessOwner == FeatureApproval.BusinessOwner && feature != null)
            return Task.FromResult(FeatureApproval.Requirements(original,votes,approved));
        if (original.Subject.BusinessOwner == ApprovalBusinessProfileV2.QuoteOwner && quotes != null)
            return Task.FromResult(Erp.QuoteApprovalParticipantV1.Requirements(original, policy, votes, approved));
        if(original.Subject.BusinessOwner=="Main.Wms.ToolDisposition.v1")return Task.FromResult(Array.Empty<string>());
        if(original.Subject.BusinessOwner==ControlledDocumentReviewStoreV1.Owner && documents!=null)
            return documents.ValidateDecisionRequirements(original,policy,votes,approved,ct);
        if(original.Subject.BusinessOwner==LocationRuleReviewStoreV1.Owner && rules!=null)
            return rules.ValidateDecisionRequirements(original,policy,votes,approved,ct);
        if(original.Subject.BusinessOwner==RequirementSetReviewStoreV1.Owner && sets!=null)
            return sets.ValidateDecisionRequirements(original,policy,votes,approved,ct);
        if(original.Subject.BusinessOwner==IterationReviewStoreV1.Owner && iterations!=null)
            return iterations.ValidateDecisionRequirements(original,policy,votes,approved,ct);
        if (original.Subject.BusinessOwner == ApprovalBusinessProfileV2.GlOwner && gl != null)
            return Task.FromResult(GlApprovalEvidenceV1.ValidateRequirements(original, policy, votes, approved));
        if (original.Subject.BusinessOwner == ApprovalBusinessProfileV2.AssetOwner && asset != null)
            return Task.FromResult(AssetApprovalEvidenceV1.ValidateRequirements(original, policy, votes, approved));
        if (original.Subject.BusinessOwner == ApprovalBusinessProfileV2.BudgetOwner && budget != null)
            return Task.FromResult(BudgetApprovalEvidenceV1.ValidateRequirements(original, policy, votes, approved));
        throw new ScopeAuthorizationExceptionV1("BUSINESS_EVIDENCE_OWNER_UNAVAILABLE",422);
    }
}
