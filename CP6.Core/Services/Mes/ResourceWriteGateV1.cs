using System.Buffers.Binary;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.Extensions.Configuration;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

public sealed record ResourceGateSnapshotV1(ResourceSourceRefV1 Resource, string WriteToken,
    ResourceSourceAxesV1 Axes, ResourceEffectPlanV1? EffectPlan,
    string Lifecycle, Guid? CurrentWorkCenterId, Guid? SiteId, string? MasterName,
    ResourceCapabilityItemV1[]? Capabilities, ResourceGateActionsV1 AllowedActions);

public sealed record ResourceGateActionsV1(bool EditMaster);

public sealed partial class ResourceWriteGateV1
{
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 owner;
    private readonly ResourceWriteSigningV1 signing;
    private readonly TimeProvider clock;
    private readonly ResourceAdmissionEvidenceReaderV1? admissionEvidence;

    public ResourceWriteGateV1(CP6Context db, OperationsOwnerV1 owner, IConfiguration configuration, TimeProvider clock)
        : this(db, owner, new ResourceWriteSigningV1(configuration), clock) { }

    internal ResourceWriteGateV1(CP6Context db, OperationsOwnerV1 owner, ResourceWriteSigningV1 signing, TimeProvider clock,
        ResourceAdmissionEvidenceReaderV1? admissionEvidence = null)
    {
        this.db = db;
        this.owner = owner;
        this.signing = signing;
        this.clock = clock;
        this.admissionEvidence = admissionEvidence;
    }

    private OperationsOwnerV1 Authority => owner.Owns(db) ? owner : throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503);

    public async Task<ResourceGateSnapshotV1> ReadAsync(string kind, Guid id, CancellationToken ct = default)
    {
        if (id == Guid.Empty) throw ResourceGateStoreV1.NotFound();
        try
        {
            return await Authority.ExecuteAsync(Resource(kind), "query", false, async (access, token) =>
            {
                var store = new ResourceGateStoreV1(db);
                await store.Fence(token);
                var (subject, condition, _) = await ReadCondition(access, store, kind, id, token);
                var capabilities = subject.Capability is { } catalogue
                    ? await ReadCapabilityDetails(access, catalogue.Reference, token) : null;
                var canEdit = await CanEditMaster(access, kind, id, token);
                return new ResourceGateSnapshotV1(subject.Resource.Reference, signing.Issue(condition),
                    new(condition.MasterRevision, condition.CapabilityRevision, condition.AssignmentPlanRevision, condition.EffectPlanRevision),
                    subject.Effect, condition.ResourceEffect.Lifecycle ?? "UNKNOWN",
                    condition.AssignmentAtNow.WorkCenterId, condition.AssignmentAtNow.SiteId ?? subject.Effect?.Site.Id,
                    subject.Resource.Source.GetProperty("master").GetProperty("name").GetString(), capabilities, new(canEdit));
            }, ct, readOnlyAuthorityFence: true);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw ResourceGateStoreV1.NotFound();
        }
    }

    private async Task<ResourceCapabilityItemV1[]?> ReadCapabilityDetails(OperationsAccessV1 access,
        ResourceCapabilityRefV1 reference, CancellationToken ct)
    {
        try
        {
            return (await new ResourceCapabilityOwnerV1(db, owner).Source(access, reference, false, ct)).Body.Capabilities;
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            return null;
        }
    }

    private async Task<bool> CanEditMaster(OperationsAccessV1 access, string kind, Guid id, CancellationToken ct)
    {
        try
        {
            var editor = await access.ActionAsync(Resource(kind), "edit", ct);
            await editor.RequireResourceSource(db, kind, id, ct);
            return true;
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            return false;
        }
    }

    internal async Task RequireWriteAsync(OperationsAccessV1 access, string kind, Guid id, string? supplied,
        CancellationToken ct)
    {
        var store = new ResourceGateStoreV1(db);
        await store.Fence(ct);
        var (_, condition, _) = await ReadCondition(access, store, kind, id, ct);
        signing.Require(supplied, condition);
    }

    private async Task<(ResourceGateSubjectV1 Subject, ResourceWriteConditionV1 Condition, DateTimeOffset At)> ReadCondition(OperationsAccessV1 access,
        ResourceGateStoreV1 store, string kind, Guid id, CancellationToken ct, IEnumerable<Guid>? additionalCenters = null)
    {
        var assignmentPlan = kind == "MACHINE" ? await store.Assignment(id, ct) : null;
        var centerIds = assignmentPlan?.Plan.Intervals.Select(interval => interval.WorkCenter.Id).Distinct().Order().ToArray() ?? [];
        await ResourceGateLocksV1.Roots(db, centerIds.Concat(additionalCenters ?? [])
            .Select(center => (Kind: "WORK_CENTER", Id: center)).Append((kind, id)), ct);
        var subject = await store.Read(access, kind, id, ct);
        if (subject.Effect is { } sitePlan)
            await RequireSite(access, sitePlan.Site, ct);
        var now = DecisionTime();
        var effectAt = Witness(subject.Effect, now);
        var assignment = AssignmentWitness(kind, subject.Assignment, now);
        var center = new ResourceWorkCenterWitnessV1("NOT_APPLICABLE");
        if (assignment.WorkCenterId is { } centerId)
        {
            var workCenter = await store.Read(access, "WORK_CENTER", centerId, ct);
            var centerEffect = Witness(workCenter.Effect, now);
            if (workCenter.Effect is { } currentCenter)
            {
                await RequireSite(access, currentCenter.Site, ct);
                assignment = assignment with { State = "KNOWN", SiteId = currentCenter.Site.Id };
            }

            center = new(centerEffect.Lifecycle is null ? "UNKNOWN" : "KNOWN", centerId,
                centerEffect.PlanRevision, centerEffect.SegmentOrdinal, centerEffect.Lifecycle);
        }

        var authorization = await access.SourceAsync(Resource(kind), ct);
        return (subject, new ResourceWriteConditionV1(db.CurrentTenantId, access.ActorId, id,
            SourceRevision(subject.Resource.Reference), subject.Resource.Axes.Master, subject.Capability?.Reference.Version ?? "0",
            subject.Assignment?.Reference.Version ?? "0", effectAt.PlanRevision, authorization.ReadScopeVersion,
            effectAt, assignment, center), now);
    }

    private DateTimeOffset DecisionTime()
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private async Task RequireSite(OperationsAccessV1 access, CP6.Core.Services.Plm.EngineeringSourceRefV1 reference,
        CancellationToken ct, bool requireCurrent = true)
    {
        var siteAccess = await access.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
        var site = await CP6.Core.Services.Space.PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, siteAccess, reference.Id, ct);
        if (requireCurrent && (site.Reference != reference || !site.Enabled))
            throw Error("RESOURCE_SITE_CHANGED", 412);
    }

    private static ResourceAssignmentWitnessV1 AssignmentWitness(string kind, ResourceAssignmentVersionV1? plan, DateTimeOffset time)
    {
        if (kind == "WORK_CENTER") return new("NOT_APPLICABLE");
        if (plan is null) return new("GAP", "0");
        for (var ordinal = 0; ordinal < plan.Plan.Intervals.Length; ordinal++)
        {
            var interval = plan.Plan.Intervals[ordinal];
            var start = ResourceCapabilityValuesV1.Time(interval.ValidFrom);
            if (start <= time && (interval.ValidTo is null || time < ResourceCapabilityValuesV1.Time(interval.ValidTo)))
                return new("UNKNOWN", plan.Reference.Version, ordinal, interval.WorkCenter.Id);
        }
        return new("GAP", plan.Reference.Version);
    }

    private static ResourceEffectWitnessV1 Witness(ResourceEffectPlanV1? plan, DateTimeOffset time)
    {
        if (plan is null) return new("0", null, null, "UNKNOWN");
        for (var ordinal = 0; ordinal < plan.Segments.Length; ordinal++)
        {
            var segment = plan.Segments[ordinal];
            if (segment.ValidFrom <= time && (segment.ValidTo is null || time < segment.ValidTo))
                return new(plan.Version, ordinal, segment.Lifecycle);
        }
        return new(plan.Version, null, null, "UNKNOWN");
    }

    private static string SourceRevision(ResourceSourceRefV1 reference)
    {
        // 原资源稳定版本在 PostgreSQL 由资源来源 Owner 递增，并在同一原件门下读取。
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(bytes, Revision(reference.Version));
        return Convert.ToBase64String(bytes);
    }
}
