using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderResourceCandidateV1(Guid RootId, Guid SnapshotId, string SnapshotDigest, Guid OccurrenceId,
    Guid ScopeId, string ScopeVersion, DateTimeOffset UseFrom, DateTimeOffset UseTo, DateTimeOffset CommitBefore);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderResourceClaimV1(Guid CommandId, Guid PreflightId, WorkOrderResourceCandidateV1 Scope);

public sealed record WorkOrderResourceEvidenceCutV1(IDbContextTransaction Transaction, Guid Tenant, Guid Environment,
    string Mode, Guid RootId, ResourceAdoptionCandidateV1 Candidate, EngineeringSourceRefV1 Qualification,
    EngineeringSourceRefV1 SiteReadiness, EngineeringSourceRefV1 ExecutionPermission, ResourceRouteRequirementsV1 Requirements);

// 专业来源用自己的读门保持真实资格及要求，WO 仍通过资源 Owner 作出准入判断。
public interface IWorkOrderResourceEvidenceSourceV1
{
    Task<WorkOrderResourceEvidenceCutV1?> HoldCurrentAsync(CP6Context transaction, Guid actor, Guid root,
        ResourceAdoptionCandidateV1 candidate, CancellationToken ct);
}

public sealed partial class WorkOrderReleaseOwnerV1
{
    public Task<ResourcePreflightV1> PrepareResourceAsync(WorkOrderResourceCandidateV1 input, CancellationToken ct) =>
        WithResourceCandidate(input, (access, candidate, evidence, token) =>
            resources.PrepareAdmissionWithinOwnerAsync(access, candidate, token, evidence), ct);

    public Task<ResourceClaimReceiptV1> ClaimResourceAsync(WorkOrderResourceClaimV1 input, CancellationToken ct)
    {
        if (input is null || input.CommandId == Guid.Empty || input.PreflightId == Guid.Empty)
            throw Fail("RESOURCE_CLAIM_COMMAND_REQUIRED", 400);
        return WithResourceCandidate(input.Scope, (access, candidate, evidence, token) => resources.ClaimWithinOwnerAsync(access,
            new(input.CommandId, input.PreflightId, candidate), token, evidence), ct);
    }

    public Task<ResourceClaimReceiptV1> OriginalResourceClaimAsync(Guid root, Guid snapshot, Guid occurrence, CancellationToken ct) =>
        Visible(() => owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (access, token) =>
        {
            await WorkOrders.ReadIntakeWithinOwner(access, root, snapshot, token, committedOnly: true);
            return await resources.ReadClaimWithinOwnerAsync(access, WorkOrderReleaseIdentityV1.Occurrence(root, snapshot, occurrence),
                ResourceWriteGateV1.WorkOrderReleasePurpose, token);
        }, ct));

    private Task<T> WithResourceCandidate<T>(WorkOrderResourceCandidateV1 input,
        Func<OperationsAccessV1, ResourceAdoptionCandidateV1, ResourceAdmissionEvidenceReaderV1, CancellationToken, Task<T>> admit,
        CancellationToken ct)
    {
        if (input is null || input.RootId == Guid.Empty || input.SnapshotId == Guid.Empty || input.ScopeId == Guid.Empty ||
            input.OccurrenceId == Guid.Empty || !EngineeringProductValuesV1.ValidDigest(input.SnapshotDigest))
            throw Fail("WORK_ORDER_RELEASE_INVALID", 400);
        return Visible(() => EngineeringIterationService.RetrySerialization(() =>
            owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (access, token) =>
            {
                var root = await ReadRoot(access, new(input.RootId, input.SnapshotId, input.SnapshotDigest, []), token);
                var write = await access.ActionAsync(OperationsOwnerV1.Mes, "release", token);
                await write.RequireWorkOrderIdentity(input.RootId, token);
                write.AtCommit(last => write.RequireWorkOrderIdentity(input.RootId, last));
                var lease = await fence.AcquireAsync(token);
                var scope = await WorkOrders.HoldReleasedIntakeWithinOwner(write, lease, root.Receipt, root.Snapshot, token);
                var occurrence = root.Snapshot.Operations.SingleOrDefault(o => o.Operation.OccurrenceId == input.OccurrenceId)
                    ?? throw Missing();
                if (occurrence.Operation.Resources.Length == 0) throw Fail("WORK_ORDER_RESOURCE_CLAIM_NOT_APPLICABLE", 409);
                await Hold("root", input.RootId, token);
                await RequireUnreleased(input.RootId, Journal, token);
                var candidate = new ResourceAdoptionCandidateV1(
                    WorkOrderReleaseIdentityV1.Occurrence(input.RootId, input.SnapshotId, input.OccurrenceId),
                    ResourceWriteGateV1.WorkOrderReleasePurpose, WorkOrderReleaseIdentityV1.Snapshot(root.Request), occurrence.Routing,
                    input.OccurrenceId, occurrence.Operation.Resources, input.ScopeId, input.ScopeVersion, input.UseFrom, input.UseTo, input.CommitBefore);
                return await admit(write, candidate, EvidenceReader([root with { UseScope = scope }]), token);
            }, ct), ct, retryDeadlock: true));
    }

    private ResourceAdmissionEvidenceReaderV1 EvidenceReader(IReadOnlyList<Root> roots) => async (access, candidate, ct) =>
    {
        var root = roots.SingleOrDefault(root => WorkOrderReleaseIdentityV1.Snapshot(root.Request) == candidate.BusinessIntent);
        if (root?.UseScope is not { } permit || candidate.UseFrom < permit.From || candidate.UseTo is not { } end ||
            end > permit.Until || candidate.CommitBefore > permit.Until) return null;
        var expectedMode = root.Snapshot.Source.ExpectedScope.EvidenceMode;
        WorkOrderResourceEvidenceCutV1? evidence = null;
        foreach (var source in resourceSources ?? [])
        {
            var observed = await source.HoldCurrentAsync(db, access.ActorId, root.Receipt.WorkOrderId, candidate, ct);
            if (observed is null) continue;
            if (evidence is not null) return null;
            evidence = observed;
        }

        if (evidence is null || !ReferenceEquals(evidence.Transaction, db.Database.CurrentTransaction) ||
            evidence.Tenant != db.CurrentTenantId || evidence.Environment != fence.EnvironmentId || evidence.Mode != expectedMode ||
            evidence.RootId != root.Receipt.WorkOrderId || ResourceGateStoreV1.Digest(evidence.Candidate) != ResourceGateStoreV1.Digest(candidate))
            return null;
        return new ResourceAdmissionEvidenceV1("EXEC", candidate.OwnerIntentKey, candidate.RelationPurpose, candidate.BusinessIntent,
            candidate.Route, candidate.OccurrenceId, candidate.ScopeId, candidate.ScopeVersion, candidate.UseFrom, candidate.UseTo,
            candidate.Resources, evidence.Qualification, evidence.SiteReadiness, evidence.ExecutionPermission, evidence.Requirements);
    };
}
