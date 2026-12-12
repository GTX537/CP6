using System.Text.Json.Serialization;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderReleaseOccurrenceV1(Guid OccurrenceId, string QualityContextDigest,
    Guid? ResourceClaimId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderReleaseRootV1(Guid RootId, Guid SnapshotId, string SnapshotDigest,
    WorkOrderReleaseOccurrenceV1[] Occurrences);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderReleaseCommandV1(Guid OperationId, WorkOrderReleaseRootV1[] Roots);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderReleaseQualityCandidateV1(Guid RootId, Guid SnapshotId, string SnapshotDigest,
    Guid OccurrenceId, EngineeringSourceRefV1 Control);

public sealed record WorkOrderReleaseHandoffV1(string Owner, string State);

public sealed record WorkOrderReleaseDecisionV1(Guid RootId, Guid SnapshotId, string SnapshotDigest,
    string WorkOrderNo, string Lifecycle, string ExecutionAdmission, WorkOrderReleaseHandoffV1[] Handoffs);

public sealed record WorkOrderReleaseReceiptV1(Guid OperationId, WorkOrderReleaseDecisionV1[] Roots);

public sealed record WorkOrderReleaseOriginalV1(Guid OperationId, Guid RootId, string State,
    WorkOrderReleaseReceiptV1? Receipt = null);

public sealed record WorkOrderReleaseOccurrenceContextV1(Guid OccurrenceId, string ProcessCode, string Name, bool RequiresResources);

public sealed record WorkOrderReleaseContextV1(Guid RootId, Guid SnapshotId, string SnapshotDigest, string WorkOrderNo,
    string Purpose, string Lifecycle, string ExecutionAdmission, Guid? ReleaseOperationId,
    WorkOrderReleaseOccurrenceContextV1[] Occurrences, WorkOrderReleaseHandoffV1[] Handoffs);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderReleaseSuspendV1(Guid OperationId, Guid RootId, Guid ReleaseOperationId);

public sealed record WorkOrderReleaseControlReceiptV1(Guid OperationId, Guid RootId, Guid ReleaseOperationId,
    Guid SnapshotId, string ExecutionAdmission, WorkOrderReleaseHandoffV1[] Handoffs);

// 现场应用始终以 WP08-03 原快照及操作发生项构造同一引用。
internal static class WorkOrderReleaseIdentityV1
{
    internal static EngineeringSourceRefV1 Snapshot(WorkOrderReleaseRootV1 root) =>
        new("Main.Mes.WorkOrderSnapshot.v1", root.SnapshotId, "1", root.SnapshotDigest);

    internal static string Occurrence(Guid root, Guid snapshot, Guid occurrence) => $"{root:D}/{snapshot:D}/{occurrence:D}";
}
