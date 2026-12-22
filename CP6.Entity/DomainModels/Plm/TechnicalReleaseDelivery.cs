using System.Text.Json.Serialization;

namespace CP6.Entity.DomainModels.Plm;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TechnicalReleaseTargetV1(Guid RootId, Guid SnapshotId, string SnapshotDigest,
    Guid DispatchId, ReleaseUseRef Authorization, ReleaseUseRef Site, DateTimeOffset From, DateTimeOffset Until, string Requirements);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TechnicalReleaseCommandV1(Guid OperationId, Guid ReleaseId, int ExpectedRevision,
    ReleaseUseRef Baseline, string ManifestDigest, string Purpose, string Reason, TechnicalReleaseTargetV1[] Targets);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TechnicalAttemptCommandV1(Guid OperationId, Guid ReleaseId, int Revision, Guid TargetId,
    int ScopeVersion, Guid DeliveryId, string PayloadDigest);

public sealed record TechnicalDeliveryAttemptV1(TechnicalAttemptCommandV1 Command, int Attempt, Guid ActorId,
    DateTimeOffset RecordedAt);
