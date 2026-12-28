using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Mes;

// 只读提供方按固定位置与采集时点返回六类原件。持门调用须按全局固定顺序锁住当前头直到外层事务结束。
// 查验同一批时不得再取新锁。预读无采集引用，不签发写入许可。
public interface IIpqcEligibilitySourceV1
{
    Task<IpqcEligibilityLeaseV1?> ReadAsync(CP6Context transaction, IpqcEligibilityScopeV1 scope,
        EngineeringSourceRefV1? capture, bool hold, CancellationToken ct);
}

public sealed record IpqcEligibilityScopeV1(Guid TenantId, Guid EnvironmentId, string Mode, Guid ActorId,
    Guid RootId, Guid TaskId, long TaskRevision, string TaskDigest, IpqcSlotV1 Slot,
    EngineeringSourceRefV1 Method, EngineeringSourceRefV1 Specification, DateTimeOffset ObservedAt);
public sealed record IpqcEligibilityFactV1(string Kind, EngineeringSourceRefV1 Fact, EngineeringSourceRefV1 Head,
    EngineeringSourceRefV1 Authority, EngineeringSourceRefV1 Coverage, IpqcEligibilityScopeV1 Scope,
    bool Granted, DateTimeOffset ValidFrom, DateTimeOffset? ValidTo, DateTimeOffset? RevokedAt);
public sealed record IpqcEligibilityLeaseV1(IDbContextTransaction Transaction, IpqcEligibilityFactV1[] Facts, IpqcReadingV1? Capture);
public sealed record IpqcEligibilityV1(IpqcEligibilityFactV1[] Facts, string Digest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcReadingV1(string SlotId, string? Value, string? Code, IpqcUomV1 Unit,
    DateTimeOffset ObservedAt, EngineeringSourceRefV1 Raw, string EligibilityDigest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcBatchV1(Guid OperationId, long ExpectedRevision, string TaskDigest, IpqcReadingV1[] Readings);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcCorrectionV1(Guid OperationId, long ExpectedRevision, string TaskDigest,
    EngineeringSourceRefV1 Previous, IpqcReadingV1 Reading, string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcReviewItemV1(EngineeringSourceRefV1 Observation, string Action, string[] ReasonCodes);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcReviewV1(Guid OperationId, long ExpectedRevision, string TaskDigest, IpqcReviewItemV1[] Items);

public sealed record IpqcObservationV1(EngineeringSourceRefV1 Reference, EngineeringSourceRefV1? Previous,
    Guid ActorId, IpqcReadingV1 Reading, IpqcEligibilityV1 Eligibility, string Outcome, string? Reason,
    QualityRequirementV1 Basis, int? QuantityScale);
public sealed record IpqcReviewRecordV1(Guid ActorId, string Authority, long TaskRevision, IpqcReviewItemV1 Item);
public sealed record IpqcObservationResultV1(Guid OperationId, string Action, Guid ActorId, Guid TaskId, string TaskDigest,
    string PlanId, EngineeringSourceRefV1 Source, EngineeringSourceRefV1 Mapping, long Revision, string State,
    DateTimeOffset RecordedAt, IpqcObservationV1[] Observations, IpqcReviewRecordV1[] Reviews,
    IpqcReviewRecordV1[] CurrentReviews,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IpqcPacketV1? Packet = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IpqcEpisodeV1? Episode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IpqcRulingV1? Ruling = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IpqcResultSetV1? ResultSet = null);
public sealed record IpqcRegistrationV1(string State, string? Reason, IpqcObservationResultV1? Result);
