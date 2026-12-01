using System.Text.Json.Serialization;

namespace CP6.Entity.DomainModels.Plm;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseReservationRef(Guid Id, int Version, string InputDigest);

public sealed record ReleaseReservationShare(ReleaseUseMeter Limit, string Granted, string Pending,
    string Covered, string Released);

public sealed record ReleaseReservationReceipt(ReleaseReservationRef Reference, string ExecutionRequestKey,
    Guid ReservedRoot, string ExecutionDigest, ReleaseUseRef Authorization, Guid MeterOwner, Guid PolicyOperation,
    Guid DispatchId, ReleaseUseRef Baseline, string ManifestDigest, ReleaseUseRef Configuration,
    ReleaseUseRef Site, string Purpose, ReleaseUseTechnical Technical, string ScopeFrom, string ScopeTo,
    ReleaseReservationShare[] Shares);
