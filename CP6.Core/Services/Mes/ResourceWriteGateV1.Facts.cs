using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Mes;

internal sealed record ResourceFactResourceV1(ResourceSourceRefV1 Resource, Guid? WorkCenterId,
    EngineeringSourceRefV1 Site, string AssignmentRevision, string EffectRevision, int? EffectSegment);

public sealed partial class ResourceWriteGateV1
{
    internal async Task<ResourceFactResourceV1> ReadForFactAsync(OperationsAccessV1 access, Guid id,
        bool decision, CancellationToken ct)
    {
        var store = new ResourceGateStoreV1(db);
        await store.Fence(ct, factSnapshot: true);
        var (subject, condition, _) = await ReadCondition(access, store, "MACHINE", id, ct);
        if (subject.Effect is null)
            throw ResourceGateStoreV1.NotFound();
        if (decision && (condition.ResourceEffect.Lifecycle != "ACTIVE"
            || condition.AssignmentAtNow.State != "KNOWN" || condition.WorkCenterEffect.Lifecycle != "ACTIVE"))
            throw new OrderPriceCorrectionException("RESOURCE_FACT_RESOURCE_NOT_ACTIVE", 412);
        if (condition.AssignmentAtNow.SiteId is { } siteId && siteId != subject.Effect.Site.Id)
            throw new OrderPriceCorrectionException("RESOURCE_FACT_SITE_CHANGED", 412);
        return new(subject.Resource.Reference, condition.AssignmentAtNow.WorkCenterId, subject.Effect.Site,
            condition.AssignmentPlanRevision, condition.ResourceEffect.PlanRevision, condition.ResourceEffect.SegmentOrdinal);
    }

    internal Task RequireFactSiteAsync(OperationsAccessV1 access, EngineeringSourceRefV1 site, CancellationToken ct)
        => RequireSite(access, site, ct, requireCurrent: false);
}
