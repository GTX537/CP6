using System.Text.Json.Serialization;

namespace CP6.Entity.DomainModels.Plm;

/// <summary>限制谱系的技术位置与本版适用范围。申请号不参与谱系识别。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationScope(Guid SourceId, string SourceVersion, string SourceDigest, string Position, string BaselineVersion, string Site,
    string Configuration, string ObjectScope, string Purpose);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationMeter(string Profile, string Event, string Unit, int Precision,
    string DeduplicationScope, string Mode, Guid ObservationOwnerId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationProposal(string Application, string Kind, DeviationScope Scope, string Difference,
    string? Nonconformance, DateTimeOffset? OccurredAt, DateTimeOffset? DiscoveredAt,
    DateTimeOffset? From, DateTimeOffset? Until, DeviationMeter? Meter, string? Total,
    string Conditions, bool RequiresCustomer,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DeviationReservationBasis? ClaimBasis = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationOpinion(string Verdict, string Evidence, string EvidenceVersion);
public sealed record DeviationAssessment(string Discipline, Guid ActorId, DeviationOpinion Opinion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationOpening(string Used, string Held, string Evidence, string EvidenceVersion);
public sealed record DeviationExposure(DeviationMeter Meter, DeviationOpening Opening, Guid ActorId);

public sealed record DeviationPolicyRevision(int Number, Guid Applicant, DateTimeOffset SubmittedAt,
    DeviationProposal Proposal, DeviationAssessment[] Assessments);
public sealed record DeviationDecision(DeviationPolicyRevision Policy, Guid Decider, DateTimeOffset DecidedAt,
    string Reason, DateTimeOffset? EffectiveFrom);
public sealed record DeviationPolicyState(Guid ScopeId, Guid CreatorId, int Version, int PolicyNumber,
    string LastEvent, DateTimeOffset RecordedAt, Guid LastActor, string LastReason, DeviationPolicyRevision? Pending, DeviationDecision? Accepted,
    DeviationDecision? Rejected, DeviationExposure? Exposure, bool Stopped, string? Balance);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationCommand(Guid OperationId, Guid ScopeId, int ExpectedVersion, string Action,
    string Reason, DeviationProposal? Proposal = null, DeviationOpinion? Opinion = null, DeviationOpening? Opening = null);
public sealed record DeviationReceipt(Guid OperationId, Guid ScopeId, int Version, string Event);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviationClose(Guid ScopeId, Guid SourceId, string Action);
public sealed record DeviationOperation(string State, DeviationReceipt? Result = null);
public sealed record DeviationSession(Guid EnvironmentId, Guid TenantId, Guid ActorId, string AuthorityVersion, bool FieldsWritable);
public sealed record DeviationApplicability(bool DevScopeMatches, string RelStatus, bool ExecutionAuthorized, int? EffectivePolicyNumber, string? EffectiveBalance);
