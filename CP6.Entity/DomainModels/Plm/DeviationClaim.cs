using System.Text.Json.Serialization;

namespace CP6.Entity.DomainModels.Plm;

// 专业决定明确以此 REL 份额的全量作为本次最大暴露。实际采用事件仍归 DEV 计量 Owner。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationReservationBasis(string Profile, Guid OccurrenceId, string Boundary);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationLimitRef(Guid ScopeId, int PolicyNumber, string DecisionDigest);

public sealed record DeviationClaimLimit(DeviationLimitRef Policy, string Position, DeviationMeter Meter,
    ReleaseUseMeter ReservationLimit, string MaximumExposure, string Total, string Used, string Held);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationClaimSeal(Guid ClaimId, DeviationLimitRef Policy, string InputDigest);

public sealed record DeviationClaimAllocation(ReleaseUseMeter ReservationLimit, string Claimed, string Available);

public sealed record DeviationClaimReceipt(string State, string? Reason, string ExecutionRequestKey, string ExecutionDigest,
    Guid ReservedRoot, ReleaseReservationRef Reservation, ReleaseUseRef Authorization, string ScopeFrom, string ScopeTo,
    DeviationClaimLimit[] Limits, DeviationClaimSeal[] Seals)
{
    // 同一预约份额可以同时受多份专业限制。该实物份额只分配一次，各限制分别记 H。
    public DeviationClaimAllocation[] Allocations => State == "HELD"
        ? Limits.DistinctBy(l => l.ReservationLimit).Select(l => new DeviationClaimAllocation(l.ReservationLimit,l.MaximumExposure,"0")).ToArray()
        : [];
}
