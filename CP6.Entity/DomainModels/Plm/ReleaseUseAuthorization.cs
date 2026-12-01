using System.Text.Json.Serialization;

namespace CP6.Entity.DomainModels.Plm;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseUseRef(string Owner, Guid Id, string Version, string Digest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseUseMeter(string Profile, string Unit, string Boundary, string ObjectScope, string Maximum, Guid OccurrenceId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseUseScope(Guid DispatchId, string DispatchDigest, ReleaseUseRef Baseline, string ManifestDigest,
    ReleaseUseRef Site, string Purpose, string Activity, string Objective, string Destination, string StopCondition,
    ReleaseUseMeter Meter, DateTimeOffset From, DateTimeOffset Until, ReleaseUseMeter[]? AdditionalMeters = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseConditionReview(string Condition, bool? Required, string Basis);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseMeterObservation(ReleaseUseMeter Limit, string Method, string Record);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleasePurposePolicy(string[] Required, ReleaseMeterObservation[] Observations, ReleaseConditionReview[] Applicability);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseUseCommand(Guid OperationId, Guid DispatchId, int ExpectedVersion, string Action, string Reason,
    ReleaseUseScope? Application = null, ReleasePurposePolicy? Policy = null);

public sealed record ReleaseConditionBasis(string Condition, string Owner, Guid Id, string Version, string Evidence);
public sealed record ReleaseUseTechnical(ReleaseUseRef Product, string Category, ReleaseUseRef? OutputRelations, string? OutputBindingDigest);
public sealed record ReleaseUseSnapshot(Guid DispatchId, int Version, string State, Guid Applicant, Guid EngineeringRequester,
    ReleaseUseScope Scope, ReleaseUseRef Configuration, string ReviewDigest, ReleasePurposePolicy? Policy,
    Guid? PolicyOperation, Guid? PolicyActor, Guid? AuthorizationId, Guid? Signer, ReleaseConditionBasis[] Basis,
    Guid OperationId, Guid Actor, DateTimeOffset RecordedAt, string Reason, ReleaseUseTechnical? Technical = null);
public sealed record ReleaseUseReceipt(Guid OperationId, Guid DispatchId, int Version, string State, Guid? AuthorizationId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseUseClose(Guid DispatchId, string Action);
public sealed record ReleaseUseOperation(string State, ReleaseUseReceipt? Result, string[] ReadActions);
public sealed record ReleaseUseView(ReleaseUseSnapshot? Snapshot, string[] ReadActions, ReleaseUseRef? Authorization = null);
public sealed record ReleaseUseSession(Guid EnvironmentId, Guid TenantId, Guid ActorId, string EvidenceMode, bool FieldsWritable,
    IReadOnlyDictionary<string,string[]> RequiredConditions);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseUseCheck(Guid AuthorizationId, int Version, ReleaseUseScope Scope);
public sealed record ReleaseUseGate(bool Allowed, string Reason, int Version, string[] ReadActions);
