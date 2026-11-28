using CP6.Core.Services.Integration;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;
namespace CP6.Core.Services.Plm;
public sealed partial class RequirementSetService
{
    private static bool SameExclusion(RequirementSetMemberV1 a,RequirementSetMemberV1 b)
        =>a.Requirement==b.Requirement && a.Disposition==b.Disposition && a.Exclusion==b.Exclusion;
    private static RequirementExclusionObservationV1[] ObserveExclusions(RequirementSetSnapshotV1 value,RequirementSetSnapshotV1? previous,
        RequirementSetMemberObservationV1[] members,RequirementConflictObservationV1[] conflicts)
        =>value.Body.Members.Where(m=>m.Disposition=="EXCLUDED").Select(m=>{
            var observed=members.Single(o=>o.Requirement.Reference==m.Requirement);var clauses=RequirementApplicabilityV1.Clauses(observed);
            var state=m.Exclusion==null?"DECISION_REQUIRED":m.Exclusion.Source!=observed.Source.Reference || !observed.Source.IsCurrent?"SOURCE_CHANGED":
                clauses.Any(c=>c.Terms?.Necessity=="MANDATORY")?"MANDATORY":clauses.Any(c=>c.Terms?.Waivability=="PROHIBITED")?"PROHIBITED":
                clauses.Any(c=>c.Terms is not{Necessity:"OPTIONAL",Waivability:"SOURCE_DECISION_REQUIRED"})?"UNKNOWN":
                HasUnsettledConflict(value,previous,m,observed,conflicts)?"CONFLICT_RETAINED":"ACCEPTED";
            return new RequirementExclusionObservationV1(m.Requirement.Id,state,observed.Source.Reference,
                m.Exclusion==null?null:value.Reference,m.Exclusion==null?null:value.ActorId,m.Exclusion==null?null:value.RecordedAt);
        }).ToArray();
    private static bool HasUnsettledConflict(RequirementSetSnapshotV1 value,RequirementSetSnapshotV1? previous,
        RequirementSetMemberV1 member,RequirementSetMemberObservationV1 observed,RequirementConflictObservationV1[] observations)
    {
        var attached=value.Body.Conflicts.Where(c=>c.Left==member.Requirement || c.Right==member.Requirement).ToArray();
        var links=observed.Requirement.Body.Requirement!.Relations.Where(r=>r.Kind=="CONFLICT");
        if(links.Any(link=>!attached.Any(c=>c.Left==link.Target || c.Right==link.Target)))return true;
        // 先独立裁决准确范围，再由有权人排除可选项。两方条目和前版决定均留存。
        return attached.Any(c=>c.Decision?.Kind!="SCOPE_SEPARATION" || previous==null ||
            previous.Body.Scope!=value.Body.Scope || !previous.Body.Conflicts.Contains(c) ||
            !observations.Any(o=>o.Id==c.Id && o.State=="RESOLVED" && o.Intersection=="DISJOINT"));
    }
    private static async Task QualifyExclusionDecisions(OperationsAccessV1 access,RequirementSetSnapshotV1? previous,RequirementSetSnapshotV1 saved,CancellationToken ct)
    {
        var changed=saved.Body.Members.Where(m=>m.Exclusion!=null && (previous is null || previous.Body.Scope!=saved.Body.Scope || !previous.Body.Members.Any(p=>SameExclusion(p,m)))).ToArray();
        if(changed.Length==0)return;
        if(string.IsNullOrWhiteSpace(saved.Body.Scope))throw Error("REQUIREMENT_EXCLUSION_SCOPE_REQUIRED",422);
        var decider=await access.ActionAsync(OperationsOwnerV1.RequirementSet,"exclusion-decide",ct);
        decider.RequireRequirementSetFields(true);await decider.RequireRequirementSet(saved.Reference.Id,ct);
        decider.AtCommit(t=>decider.RequireRequirementSet(saved.Reference.Id,t));
        var sources=await access.ActionAsync(OperationsOwnerV1.EngineeringRequirement,"source-confirm",ct);sources.RequireRequirementFields(true);
        foreach(var member in changed)
        {
            var observation=saved.ExclusionStatus!.Single(x=>x.RequirementId==member.Requirement.Id);
            await sources.RequireEngineeringRequirement(observation.Source.Id,ct);sources.AtCommit(t=>sources.RequireEngineeringRequirement(observation.Source.Id,t));
            if(observation.State=="SOURCE_CHANGED")throw Error("REQUIREMENT_EXCLUSION_SOURCE_CHANGED",412);
            if(observation.State!="ACCEPTED")throw Error("REQUIREMENT_EXCLUSION_NOT_ALLOWED",422);
        }
    }
}
