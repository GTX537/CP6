using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

internal sealed record WorkOrderResourceRequirementV1(Guid ClaimId, string Intent, EngineeringSourceRefV1 Snapshot,
    EngineeringSourceRefV1 Routing, Guid OccurrenceId, ResourceSourceRefV1[] Resources);

public sealed partial class ResourceWriteGateV1
{
    internal const string WorkOrderReleasePurpose = "WO_RELEASE";

    internal async Task HoldWorkOrderReleaseClaimsAsync(OperationsAccessV1 access,
        IReadOnlyList<WorkOrderResourceRequirementV1> requirements, ResourceAdmissionEvidenceReaderV1 evidence, CancellationToken ct)
    {
        if (requirements.Count == 0) return;
        var caller = access.RequireResourceAdmissionCaller(db);
        var store = new ResourceGateStoreV1(db);
        var claims = new List<ResourceClaimReceiptV1>(requirements.Count);
        await ResourceGateStoreV1.RequireNoLocalWrites(db,
            ["cp6_resource_control_v1.claims", "cp6_resource_control_v1.claim_decisions"], ct);
        foreach (var requirement in requirements.OrderBy(r => r.Intent, StringComparer.Ordinal))
        {
            await ResourceGateLocksV1.Intent(db, caller, requirement.Intent, WorkOrderReleasePurpose, ct);
            var claim = await store.Claim(caller, requirement.Intent, WorkOrderReleasePurpose, ct);
            if (claim is null || claim.CommandId != requirement.ClaimId ||
                claim.Original.BusinessIntent != requirement.Snapshot || claim.Original.Route != requirement.Routing ||
                claim.Original.OccurrenceId != requirement.OccurrenceId ||
                !claim.Original.Resources.ToHashSet().SetEquals(requirement.Resources))
                throw Error("WORK_ORDER_RESOURCE_CLAIM_REQUIRED", 409);
            claims.Add(claim);
        }

        await store.Fence(ct);
        var roots = claims.SelectMany(claim => claim.Subjects).Select(subject => (subject.Resource.Kind, subject.Resource.Id)).ToHashSet();
        foreach (var claim in claims) roots.UnionWith(await DiscoverAdoptionResources(claim.Original, store, ct));
        await ResourceGateLocksV1.Roots(db, roots, ct);
        foreach (var claim in claims)
        {
            if (await store.ReadClaimDecision(claim.CommandId, null, ct) != null)
                throw Error("RESOURCE_CLAIM_REVISION_CHANGED", 412);
            await DiscloseClaim(access, store, claim, ct);
            var (current, digest, _) = await InspectAdoption(access, claim.Original, store, ct, evidence);
            if (digest != claim.AdmissionDigest || !current.SequenceEqual(claim.Subjects))
                throw Error("RESOURCE_ADOPTION_CONDITION_CHANGED", 412);
        }

        access.AtCommit(_ => claims.All(claim => DecisionTime() < claim.CommitBefore)
            ? Task.CompletedTask : throw Error("RESOURCE_ADOPTION_DEADLINE", 412));
    }
}
