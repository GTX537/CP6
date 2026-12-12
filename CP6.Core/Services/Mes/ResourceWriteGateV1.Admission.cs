using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceAdoptionCandidateV1(string OwnerIntentKey, string RelationPurpose, EngineeringSourceRefV1 BusinessIntent,
    EngineeringSourceRefV1 Route, Guid OccurrenceId, ResourceSourceRefV1[] Resources, Guid ScopeId, string ScopeVersion,
    DateTimeOffset UseFrom, DateTimeOffset? UseTo, DateTimeOffset CommitBefore);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceClaimCommandV1(Guid CommandId, Guid PreflightId, ResourceAdoptionCandidateV1 Candidate);

public sealed record ResourceClaimReceiptV1(Guid CommandId, string Owner, string State, string OwnerIntentKey, string RelationPurpose,
    string CandidateDigest, DateTimeOffset CommitBefore, ResourceScopeSubjectV1[] Subjects, ResourceAdoptionCandidateV1 Original,
    ResourceClaimDecisionResultV1? CurrentDecision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AdmissionDigest = null);

// 只接受受信专业 Owner 在当前连接和事务中的原件读取，控制器与请求正文均不能构造该读取者。
internal delegate Task<ResourceAdmissionEvidenceV1?> ResourceAdmissionEvidenceReaderV1(OperationsAccessV1 caller,
    ResourceAdoptionCandidateV1 candidate, CancellationToken ct);

internal sealed record ResourceAdmissionEvidenceV1(string Owner, string OwnerIntentKey, string RelationPurpose,
    EngineeringSourceRefV1 BusinessIntent, EngineeringSourceRefV1 Route, Guid OccurrenceId, Guid ScopeId, string ScopeVersion,
    DateTimeOffset UseFrom, DateTimeOffset? UseTo, ResourceSourceRefV1[] Resources, EngineeringSourceRefV1 Qualification,
    EngineeringSourceRefV1 SiteReadiness, EngineeringSourceRefV1 ExecutionPermission, ResourceRouteRequirementsV1 Requirements);

public sealed partial class ResourceWriteGateV1
{
    private const string ClaimContract = "Main.Mes.ResourceControl.admission.v1";

    internal async Task<ResourcePreflightV1> PrepareAdmissionWithinOwnerAsync(OperationsAccessV1 access,
        ResourceAdoptionCandidateV1 input, CancellationToken ct, ResourceAdmissionEvidenceReaderV1? workOrderEvidence = null)
    {
        var caller = access.RequireResourceAdmissionCaller(db);
        var candidate = NormalizeAdoption(input);
        var store = new ResourceGateStoreV1(db);
        var (_, digest, now) = await InspectAdoption(access, candidate, store, ct, workOrderEvidence);
        return await store.SavePreflight(access.ActorId, "NEW_ADOPTION", ResourceGateStoreV1.Digest(new { caller, candidate }), digest, now, ct);
    }

    internal async Task<ResourceClaimReceiptV1> ClaimWithinOwnerAsync(OperationsAccessV1 access, ResourceClaimCommandV1 input,
        CancellationToken ct, ResourceAdmissionEvidenceReaderV1? workOrderEvidence = null)
    {
        var caller = access.RequireResourceAdmissionCaller(db);
        if (input is null || input.CommandId == Guid.Empty || input.PreflightId == Guid.Empty)
            throw Error("RESOURCE_CLAIM_COMMAND_REQUIRED", 400);
        var candidate = NormalizeAdoption(input.Candidate);
        if (workOrderEvidence is not null && (caller != "EXEC" || candidate.RelationPurpose != WorkOrderReleasePurpose))
            throw Error("RESOURCE_ADMISSION_OWNER_REQUIRED", 403);
        var originalBytes = MainOwnerOperationJournalV1.Encode(new { caller, input.PreflightId, candidate });
        var candidateDigest = ResourceGateStoreV1.Digest(new { caller, candidate });
        var journal = new MainOwnerOperationJournalV1(db);
        var store = new ResourceGateStoreV1(db);
        await ResourceGateLocksV1.Command(db, input.CommandId, ct);
        await ResourceGateStoreV1.RequireNoLocalWrites(db, ["cp6_resource_control_v1.claims"], ct);
        var original = await journal.Read(WriteJournal, input.CommandId, ct);
        if (original is not null)
        {
            var saved = original.Contract == ClaimContract && original.Actor == access.ActorId && original.State == "COMMITTED"
                ? JsonSerializer.Deserialize<ResourceClaimReceiptV1>(original.Result) : null;
            if (saved is null || saved.Owner != caller || saved.CommandId != input.CommandId)
                throw ResourceGateStoreV1.NotFound();
            await DiscloseClaim(access, store, saved, ct);
            if (!MainOwnerOperationJournalV1.Matches(original, originalBytes))
                throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
            return saved;
        }

        await ResourceGateLocksV1.Intent(db, caller, candidate.OwnerIntentKey, candidate.RelationPurpose, ct);
        var sameIntent = await store.Claim(caller, candidate.OwnerIntentKey, candidate.RelationPurpose, ct);
        if (sameIntent is not null)
        {
            await DiscloseClaim(access, store, sameIntent, ct);
            if (sameIntent.CandidateDigest != candidateDigest)
                throw Error("RESOURCE_CLAIM_INTENT_CONFLICT", 409);
            return sameIntent;
        }

        var (subjects, digest, now) = await InspectAdoption(access, candidate, store, ct, workOrderEvidence);
        await store.ComparePreflight(input.PreflightId, access.ActorId, "NEW_ADOPTION", candidateDigest, digest, now, ct);

        var receipt = new ResourceClaimReceiptV1(input.CommandId, caller, "ADMITTED_PENDING_OWNER", candidate.OwnerIntentKey,
            candidate.RelationPurpose, candidateDigest, candidate.CommitBefore, subjects, candidate,
            AdmissionDigest: workOrderEvidence is null ? null : digest);
        await store.SaveClaim(receipt, candidate.UseFrom, candidate.UseTo, ct);
        await journal.Store(WriteJournal, ClaimContract, input.CommandId, access.ActorId, originalBytes, receipt,
            subjects.Select(subject => subject.Resource.Id).Distinct().ToArray(),
            new { action = "admit-resource-claim", caller, candidate.OwnerIntentKey, candidate.RelationPurpose, candidateDigest }, ct);
        return receipt;
    }

    internal async Task<ResourceClaimReceiptV1> ReadClaimWithinOwnerAsync(OperationsAccessV1 access, string ownerIntentKey,
        string relationPurpose, CancellationToken ct)
    {
        var caller = access.RequireResourceAdmissionReader(db);
        ResourceCapabilityValuesV1.Text(ownerIntentKey, 128);
        ResourceCapabilityValuesV1.Text(relationPurpose, 64);
        var store = new ResourceGateStoreV1(db);
        var original = await store.Claim(caller, ownerIntentKey, relationPurpose, ct) ?? throw ResourceGateStoreV1.NotFound();
        await DiscloseClaim(access, store, original, ct);
        return original with { CurrentDecision = await store.ReadClaimDecision(original.CommandId, null, ct) };
    }

    private async Task DiscloseClaim(OperationsAccessV1 access, ResourceGateStoreV1 store, ResourceClaimReceiptV1 claim,
        CancellationToken ct)
    {
        try
        {
            await store.Fence(ct);
            var route = await access.SourceAsync(OperationsOwnerV1.EngineeringRouting, ct);
            await route.RequireEngineeringRouting(claim.Original.Route.Id, ct);
            route.AtCommit(token => route.RequireEngineeringRouting(claim.Original.Route.Id, token));
            foreach (var subject in claim.Subjects)
            {
                await store.Read(access, subject.Resource.Kind, subject.Resource.Id, ct);
                await RequireSite(access, subject.Site, ct, requireCurrent: false);
            }
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw ResourceGateStoreV1.NotFound();
        }
    }

    private static ResourceAdoptionCandidateV1 NormalizeAdoption(ResourceAdoptionCandidateV1 input)
    {
        if (input?.Route is null || input.BusinessIntent is null || input.Route.Id == Guid.Empty || input.BusinessIntent.Id == Guid.Empty ||
            input.ScopeId == Guid.Empty || input.OccurrenceId == Guid.Empty || input.Resources is null ||
            input.Resources.Length is < 1 or > 100 || input.UseTo <= input.UseFrom ||
            !HasPostgresPrecision(input.UseFrom) || !HasPostgresPrecision(input.UseTo) || !HasPostgresPrecision(input.CommitBefore) ||
            input.Resources.Any(resource => resource is null || resource.Id == Guid.Empty || resource.Kind is not ("MACHINE" or "WORK_CENTER"))
            || input.Resources.Select(resource => (resource.Kind, resource.Id)).Distinct().Count() != input.Resources.Length)
            throw Error("RESOURCE_ADOPTION_CANDIDATE_INVALID", 400);
        ResourceCapabilityValuesV1.Text(input.OwnerIntentKey, 128);
        ResourceCapabilityValuesV1.Text(input.RelationPurpose, 64);
        Revision(input.ScopeVersion);
        return input with { Resources = input.Resources.OrderBy(resource => resource.Id).ThenBy(resource => resource.Kind, StringComparer.Ordinal).ToArray(),
            UseFrom = input.UseFrom.ToUniversalTime(), UseTo = input.UseTo?.ToUniversalTime(), CommitBefore = input.CommitBefore.ToUniversalTime() };
    }

    private async Task<(ResourceScopeSubjectV1[] Subjects, string Digest, DateTimeOffset DecisionTime)> InspectAdoption(
        OperationsAccessV1 access, ResourceAdoptionCandidateV1 candidate, ResourceGateStoreV1 store, CancellationToken ct,
        ResourceAdmissionEvidenceReaderV1? workOrderEvidence = null)
    {
        if (workOrderEvidence is not null && (access.RequireResourceAdmissionCaller(db) != "EXEC" ||
            candidate.RelationPurpose != WorkOrderReleasePurpose)) throw Error("RESOURCE_ADMISSION_OWNER_REQUIRED", 403);
        // 工程采用独立提供者的原件和准入锁。资源头锁保持后才核对全部派生工作中心。
        var routeAccess = await access.SourceAsync(OperationsOwnerV1.EngineeringRouting, ct);
        await ResourceGateStoreV1.RequireNoLocalWrites(db,
            ["cp6_engineering_routing_v1.heads", "cp6_engineering_routing_v1.versions",
                "cp6_engineering_revision_v1.heads", "cp6_engineering_revision_v1.versions", "public.\"T_ProductProcess\""], ct);
        var route = await EngineeringBaselineTechnicalSourcesV1.Routing(db, routeAccess, candidate.Route, ct);
        if (route.Reference != candidate.Route || !route.IsCurrent)
            throw Error("RESOURCE_ROUTE_CHANGED", 412);
        var occurrence = route.Body.Operations.SingleOrDefault(step => step.OccurrenceId == candidate.OccurrenceId);
        if (occurrence is null) throw ResourceGateStoreV1.NotFound();
        if (occurrence.Applicability != "APPLIES" || route.Body.SiteRef is not { } site ||
            !candidate.Resources.ToHashSet().SetEquals(occurrence.Resources))
            throw Error("RESOURCE_ROUTE_NOT_MATCHED", 422);
        await RequireSite(access, site, ct);
        routeAccess.AtCommit(token => routeAccess.RequireEngineeringRouting(candidate.Route.Id, token));

        await store.Fence(ct);
        await ResourceGateLocksV1.Roots(db, await DiscoverAdoptionResources(candidate, store, ct), ct);
        var scope = await store.RequireScope(candidate.ScopeId, site.Id, candidate.ScopeVersion, ct);
        if (!scope.Covers(candidate.UseFrom, candidate.UseTo)) throw Error("OWNER_PROTOCOL_NOT_READY", 412);

        var readEvidence = workOrderEvidence ?? admissionEvidence;
        var authorization = readEvidence is null ? null : await readEvidence(access, candidate, ct);
        if (authorization is null || authorization.Owner != access.RequireResourceAdmissionCaller(db) ||
            authorization.OwnerIntentKey != candidate.OwnerIntentKey || authorization.RelationPurpose != candidate.RelationPurpose ||
            authorization.BusinessIntent != candidate.BusinessIntent || authorization.Route != candidate.Route ||
            authorization.OccurrenceId != candidate.OccurrenceId || authorization.ScopeId != candidate.ScopeId ||
            authorization.ScopeVersion != candidate.ScopeVersion || authorization.UseFrom != candidate.UseFrom ||
            authorization.UseTo != candidate.UseTo || authorization.Resources is null ||
            !candidate.Resources.ToHashSet().SetEquals(authorization.Resources) ||
            authorization.Qualification is null || authorization.SiteReadiness is null || authorization.ExecutionPermission is null ||
            authorization.Requirements is null)
            throw Error("RESOURCE_ADOPTION_EVIDENCE_UNKNOWN", 412);
        var requirements = authorization.Requirements;
        ValidateRouteRequirements(requirements);

        var found = new Dictionary<(string Kind, Guid Id), ResourceScopeSubjectV1>();
        foreach (var reference in candidate.Resources)
        {
            var resource = await store.Read(access, reference.Kind, reference.Id, ct);
            if (resource.Resource.Reference != reference || !resource.Resource.SourceEnabled || resource.Effect is not { } effect
                || effect.Site != site || !ActiveThroughout(effect, candidate.UseFrom, candidate.UseTo))
                throw Error("RESOURCE_ADOPTION_CONDITION_CHANGED", 412);
            if (reference.Kind == "MACHINE")
            {
                await RequireRouteCapability(access, occurrence, resource, requirements, candidate.UseFrom, candidate.UseTo, ct);
                foreach (var center in await RequireAssignmentCoverage(access, store, resource, candidate.UseFrom, candidate.UseTo, ct))
                    found[(center.Resource.Kind, center.Resource.Id)] = center;
            }
            found[(reference.Kind, reference.Id)] = ToScopeSubject(resource);
        }
        var subjects = found.Values.OrderBy(subject => subject.Resource.Id).ThenBy(subject => subject.Resource.Kind, StringComparer.Ordinal).ToArray();
        foreach (var subject in subjects)
            if (await store.HasObligations(subject.Resource.Kind, subject.Resource.Id, candidate.UseFrom, candidate.UseTo, ct, conflictsOnly: true))
                throw Error("RESOURCE_CLAIM_OUTCOME_CONFLICT", 409);

        var now = DecisionTime();
        if (candidate.CommitBefore <= now) throw Error("RESOURCE_ADOPTION_DEADLINE", 412);
        return (subjects, ResourceGateStoreV1.Digest(new { scope, subjects, authorization }), now);
    }

    private static async Task<HashSet<(string Kind, Guid Id)>> DiscoverAdoptionResources(ResourceAdoptionCandidateV1 candidate,
        ResourceGateStoreV1 store, CancellationToken ct)
    {
        var roots = candidate.Resources.Select(resource => (resource.Kind, resource.Id)).ToHashSet();
        foreach (var machine in candidate.Resources.Where(resource => resource.Kind == "MACHINE"))
        {
            var assignment = await store.Assignment(machine.Id, ct);
            if (assignment is null) continue;
            foreach (var interval in assignment.Plan.Intervals) roots.Add(("WORK_CENTER", interval.WorkCenter.Id));
        }
        if (roots.Count > 100) throw Error("RESOURCE_ADOPTION_SUBJECT_LIMIT", 422);
        return roots;
    }

    private static bool HasPostgresPrecision(DateTimeOffset? time) =>
        time is null || time.Value.Ticks % TimeSpan.TicksPerMicrosecond == 0;

    private async Task RequireRouteCapability(OperationsAccessV1 access, RoutingOperationV1 occurrence, ResourceGateSubjectV1 subject,
        ResourceRouteRequirementsV1 requirements, DateTimeOffset from, DateTimeOffset? to, CancellationToken ct)
    {
        var id = subject.Resource.Reference.Id;
        var pinned = occurrence.ResourceCapabilities?.SingleOrDefault(capability => capability.Kind == "MACHINE" && capability.Id == id);
        if (pinned is null || subject.Capability is null || pinned != subject.Capability.Reference)
            throw Error("RESOURCE_CAPABILITY_UNKNOWN", 412);
        var approved = await new ResourceCapabilityOwnerV1(db, owner).Source(access, pinned, true, ct);
        if (approved.Approval is null || approved.Body.Source != subject.Resource.Reference
            || approved.Missing.Any(missing => missing != "RESOURCE_QUALIFICATION_REQUIRED"))
            throw Error("RESOURCE_CAPABILITY_UNKNOWN", 412);
        await RequireCapabilityMatch(access, approved, requirements, from, to, ct);
    }
}

internal sealed partial class ResourceGateStoreV1
{
    internal async Task<ResourceClaimReceiptV1?> Claim(string owner, string intent, string purpose, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body_bytes AS "Value" FROM cp6_resource_control_v1.claims
            WHERE tenant_id={db.CurrentTenantId} AND owner_kind={owner} AND owner_intent_key={intent} AND relation_purpose={purpose}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        return bytes is null ? null : JsonSerializer.Deserialize<ResourceClaimReceiptV1>(bytes, EngineeringProductStoreV1.Json)
            ?? throw Error("RESOURCE_CLAIM_ORIGINAL_UNAVAILABLE", 503);
    }

    internal async Task SaveClaim(ResourceClaimReceiptV1 receipt, DateTimeOffset from, DateTimeOffset? to, CancellationToken ct)
    {
        var bytes = EngineeringProductStoreV1.Encode(receipt);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_control_v1.claims(tenant_id,id,owner_kind,owner_intent_key,relation_purpose,candidate_digest,body_bytes)
            VALUES({db.CurrentTenantId},{receipt.CommandId},{receipt.Owner},{receipt.OwnerIntentKey},{receipt.RelationPurpose},{receipt.CandidateDigest},{bytes})
            """, ct);
        foreach (var subject in receipt.Subjects)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_resource_control_v1.claim_subjects(tenant_id,claim_id,kind,resource_id,uses)
                VALUES({db.CurrentTenantId},{receipt.CommandId},{subject.Resource.Kind},{subject.Resource.Id},pg_catalog.tstzrange({from},{to},'[)'))
                """, ct);
        }
    }
}
