using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceAdmissionPathV1(string Path, string Version, string Watermark, bool Complete);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceAdmissionScopeV1(Guid Id, string Version, Guid SiteId, DateTimeOffset From, DateTimeOffset? To,
    ResourceAdmissionPathV1[] Paths, string EvidenceReference)
{
    internal bool Covers(DateTimeOffset from, DateTimeOffset? to) => From <= from &&
        (To is null || to is not null && to <= To);
}

public sealed record ResourceScopeSubjectV1(ResourceSourceRefV1 Resource, string AssignmentVersion, string CapabilityVersion,
    string EffectVersion, EngineeringSourceRefV1 Site);

internal sealed partial class ResourceGateStoreV1
{
    private static readonly string[] RequiredPaths = ["Main.Mes.Execution.ResourceClaim.v1", "Main.Mes.Scheduling.ResourceClaim.v1"];

    internal async Task<ResourceAdmissionScopeV1> RequireScope(Guid id, Guid site, string? expectedVersion, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE cp6_resource_control_v1.scope_declarations IN SHARE MODE", ct);
        await RequireNoLocalWrites(db, ["cp6_resource_control_v1.scope_declarations"], ct);
        var body = await db.Database.SqlQuery<byte[]>($"""
            SELECT body_bytes AS "Value" FROM cp6_resource_control_v1.scope_declarations
            WHERE tenant_id={db.CurrentTenantId} AND scope_id={id} AND site_id={site}
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (body is null) throw Error("OWNER_PROTOCOL_NOT_READY", 412);
        var result = JsonSerializer.Deserialize<ResourceAdmissionScopeV1>(body, EngineeringProductStoreV1.Json);
        if (result is null || result.Id != id || result.SiteId != site
            || expectedVersion is not null && result.Version != expectedVersion
            || string.IsNullOrWhiteSpace(result.EvidenceReference) || result.Paths is null
            || !result.Paths.Select(path => path.Path).Order(StringComparer.Ordinal).SequenceEqual(RequiredPaths)
            || result.Paths.Any(path => !path.Complete || string.IsNullOrWhiteSpace(path.Version) || string.IsNullOrWhiteSpace(path.Watermark)))
            throw Error("OWNER_PROTOCOL_NOT_READY", 412);
        return result;
    }
}

public sealed partial class ResourceWriteGateV1
{
    private async Task<ResourceScopeSubjectV1[]> RequireAssignmentCoverage(OperationsAccessV1 access, ResourceGateStoreV1 store,
        ResourceGateSubjectV1 machine, DateTimeOffset from, DateTimeOffset? to, CancellationToken ct,
        ResourceAssignmentPlanV1? proposed = null)
    {
        var plan = proposed ?? machine.Assignment?.Plan ?? throw Error("RESOURCE_ASSIGNMENT_UNKNOWN", 412);
        var site = machine.Effect?.Site ?? throw Error("RESOURCE_SITE_REQUIRED", 412);
        var cursor = from;
        var centers = new Dictionary<Guid, ResourceScopeSubjectV1>();
        foreach (var interval in plan.Intervals)
        {
            var starts = ResourceCapabilityValuesV1.Time(interval.ValidFrom);
            DateTimeOffset? ends = interval.ValidTo is null ? null : ResourceCapabilityValuesV1.Time(interval.ValidTo);
            if (ends <= cursor) continue;
            if (starts > cursor) break;

            var center = await store.Read(access, "WORK_CENTER", interval.WorkCenter.Id, ct);
            var end = ends is null ? to : to is null || ends < to ? ends : to;
            if (!center.Resource.SourceEnabled || center.Effect is not { } effect || effect.Site != site || !ActiveThroughout(effect, cursor, end))
                throw Error("RESOURCE_WORK_CENTER_NOT_ACTIVE", 412);
            centers[interval.WorkCenter.Id] = ToScopeSubject(center);
            if (end == to) return centers.Values.OrderBy(subject => subject.Resource.Id).ToArray();
            cursor = end!.Value;
        }
        throw Error("RESOURCE_ASSIGNMENT_UNKNOWN", 412);
    }

    private static bool ActiveThroughout(ResourceEffectPlanV1 effect, DateTimeOffset from, DateTimeOffset? to)
        => effect.Segments.Any(segment => segment.Lifecycle == "ACTIVE" && segment.ValidFrom <= from
            && (segment.ValidTo is null || from < segment.ValidTo && to is not null && to <= segment.ValidTo));

    private static ResourceScopeSubjectV1 ToScopeSubject(ResourceGateSubjectV1 subject)
        => new(subject.Resource.Reference, subject.Assignment?.Reference.Version ?? "0", subject.Capability?.Reference.Version ?? "0",
            subject.Effect!.Version, subject.Effect.Site);
}
