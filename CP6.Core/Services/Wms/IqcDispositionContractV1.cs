using System.Text.Json.Serialization;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;

namespace CP6.Core.Services.Wms;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcSegmentV1(string From, string To, string Quality)
{
    [JsonIgnore] internal QualityRangeV1 Range => new(From, To);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcFreezeInputV1(long ExpectedRevision, string ObservationSnapshotRef, string Kind,
    IqcSegmentV1[] Partition, QualityRangeV1[] DeclaredRanges, string Reason, string? Successor);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcPacketReviewInputV1(long ExpectedRevision, Guid PacketId, string PacketDigest, string Outcome, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcDecideInputV1(long ExpectedRevision, Guid PacketId, string PacketDigest, string Kind);

public sealed record IqcDispositionReceiptV1(long Revision, Guid PacketId, string PacketDigest, Guid? DecisionId,
    long? Sequence, Guid? GrKey, Guid? StockKey);

public sealed record IqcTransferScopeV1(string FamilyId, QualityRangeV1[] OpenRanges, QualityRangeV1[] RetainedRanges);

public sealed record IqcPacketV1(Guid Id, Guid TaskId, Guid Author, long TaskRevision, string Kind, string Reason,
    string SnapshotRef, string ScopeTag, string BasisDigest, long DirectoryRevision, string DirectoryDigest,
    string FamilyHeadDigest, string UseDigest, EngineeringSourceRefV1? Previous, IqcSegmentV1[] Partition,
    QualityRangeV1[] DeclaredRanges, string? Successor, EngineeringSourceRefV1 Authority, string Digest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcTransferScopeV1? Transfer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ResultSetHead = null);

public sealed record IqcLegV1(string State, Guid? Key, Guid? ApplicationId);
public sealed record IqcDispositionViewV1(Guid TaskId, long TaskRevision, long Revision, string Etag, string State,
    IqcPacketV1? Packet, EngineeringSourceRefV1? CurrentDisposition, IqcDecisionV1? LastDecision, IqcLegV1 Gr,
    IqcLegV1 Stock, string? Available, int Uses, int Impacts, QualityRangeV1[] Ranges,
    GoodsReceiptLineScopeV1? CorrectedScope, string? ReviewReason, long ResultSetHead);

public sealed record IqcDecisionV1(EngineeringSourceRefV1 Reference, long Sequence, string Stream, string Epoch,
    EngineeringSourceRefV1? Previous, IqcSegmentV1[] Partition, Guid GrKey, Guid StockKey,
    IqcScopeProofV1 ScopeProof, EngineeringSourceRefV1 SnapshotProofRef, string SemanticDigest, DateTimeOffset OccurredAt);

public sealed record IqcGrRefV1(string Owner, string Id, string Version);
public sealed record IqcScopeProofV1(FulfilmentRefV1 Ref, FulfilmentRefV1 DecisionRef, IqcGrRefV1 InspectionSourceRef,
    FulfilmentRefV1 DecisionFamilyRef, FulfilmentRefV1 EffectiveScopeRef, FulfilmentRefV1 DomainRef,
    string Coverage, FulfilmentRefV1? ReplacementOfDecisionRef);
public sealed record IqcDeliveryV1(Guid TaskId, Guid DecisionId, Guid Key, string Leg, byte[] Body, string Digest);
internal sealed record IqcReviewV1(Guid Actor, string Outcome, string Reason, EngineeringSourceRefV1 Authority,
    string InputDigest);
internal sealed record IqcDispositionEventV1(Guid Id, Guid Actor, Guid TaskId, long Revision, string State,
    IqcPacketV1? Packet, IqcReviewV1? Review, IqcDecisionV1? Decision, string? Cause, long? DirectoryRevision,
    GoodsReceiptLineScopeV1? CorrectedScope = null, FulfilmentRefV1? Correction = null);
internal sealed record IqcEffectUseV1(string UseKey, EngineeringSourceRefV1 Decision, QualityEffectIdentityV1 Effect,
    QualityRangeV1[] Local, EngineeringSourceRefV1[] Originals, string GuardDigest);
internal sealed record IqcImpactV1(Guid WakeId, Guid TaskId, long Revision, EngineeringSourceRefV1 Previous,
    string Cause, string SnapshotRef, long DirectoryRevision, IqcEffectUseV1[] Uses);

internal sealed class IqcDispositionHistoryV1(IqcDispositionEventV1[] entries)
{
    internal IqcDispositionEventV1? Latest => entries.LastOrDefault();
    internal bool Contains(EngineeringSourceRefV1 reference) => entries.Any(e => e.Decision?.Reference == reference);
    internal bool HasPacket(Guid packet) => entries.Any(e => e.Packet?.Id == packet);
    internal IqcDispositionEventV1? Application =>
        entries.LastOrDefault(e => e.State is "DECIDED" or "WITHDRAWN" or "REOPEN" or "TRANSFERRED") is { Decision: not null } item
            ? item : null;
    internal IqcDispositionEventV1? Find(Guid decision) => entries.SingleOrDefault(e => e.Decision?.Reference.Id == decision);
    internal long Revision => Latest?.Revision ?? 0;
    // 同一任务的初始结果集为 1。每次失效重开推进一次，冻结、审核和签发只推进处置事件序号。
    internal long ResultSetHead => 1L + entries.LongCount(e => e.State == "REOPEN");
    internal long? DirectoryRevision => entries.LastOrDefault(e => e.DirectoryRevision != null)?.DirectoryRevision;
    internal string State => Latest?.State ?? "NONE";
    internal IqcPacketV1? Packet => Latest?.Packet;
    internal IqcDecisionV1? LastDecision => entries.LastOrDefault(e => e.Decision != null)?.Decision;
    internal IqcDispositionEventV1? Current => Application is { State: "DECIDED" } item ? item : null;
    internal IEnumerable<EngineeringSourceRefV1> Authorities => entries
        .SelectMany(e => new[] { e.Packet?.Authority, e.Review?.Authority }).OfType<EngineeringSourceRefV1>().Distinct();
}
