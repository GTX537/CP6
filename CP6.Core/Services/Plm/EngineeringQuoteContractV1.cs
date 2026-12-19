using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using Npgsql;

namespace CP6.Core.Services.Plm;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuoteRefV1(string Owner, Guid Id, string Version, string Digest, string Purpose);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuoteSubjectV1(Guid TenantId, Guid EnvironmentId, string LegalEntityKey, Guid QuoteId,
    string OfferKey, string CustomerKey, Guid LineId, decimal Quantity, string Unit, DateOnly RequiredDate, string BodyDigest,
    EngineeringSourceRefV1 Product, string ProductType, string Mode, [property: JsonRequired] bool HasEstimate);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuoteQueryV1(EngineeringQuoteSubjectV1 Subject, Guid ActorId, string Operation,
    string ActorPolicyRef, EngineeringQuoteRefV1 Policy, EngineeringQuoteRefV1 Decision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuoteConditionV1(string ConditionId, string Kind, string Text, string Owner, string RequiredBefore);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuoteLoadCriterionV1(string Method, string Conditions, decimal MinimumNewtons);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuotePolicyV1(string LegalEntityKey, string ProductType, EngineeringSourceRefV1 Product,
    EngineeringProductRefV1 Specification, EngineeringMappingRefV1 Mapping, DateTimeOffset ValidFrom, DateTimeOffset ValidUntil,
    [property: JsonRequired] bool AllowsNoEstimate, EngineeringQuoteLoadCriterionV1? RequiredLoad, EngineeringQuoteConditionV1? Future);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuoteTechnicalV1(EngineeringSourceRefV1 Baseline, EngineeringSourceRefV1 RequirementSet,
    EngineeringSourceRefV1 Candidate, EngineeringRevisionRefV1 Revision, EngineeringRevisionRefV1 Configuration,
    string TechnicalManifestDigest, string ReviewPackageDigest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuoteLoadTestV1(Guid TestId, string Method, string Conditions,
    [property: JsonRequired] decimal SustainedNewtons, DateTimeOffset MeasuredAt, DateTimeOffset ValidUntil, string Report);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuoteFindingV1(EngineeringQuoteSubjectV1 Subject, EngineeringQuoteRefV1 Policy,
    DateTimeOffset ValidUntil, string ManufacturingApplicability, EngineeringQuoteTechnicalV1? Technical, EngineeringQuoteLoadTestV1? Load);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringQuoteSubmissionV1(Guid OperationId, EngineeringQuoteRefV1? Previous, string Reason,
    EngineeringQuotePolicyV1? Policy = null, EngineeringQuoteFindingV1? Finding = null, bool Withdraw = false);

public sealed record EngineeringQuoteOriginalV1(EngineeringQuoteRefV1 Reference, Guid OperationId, Guid ActorId,
    Guid TenantId, Guid EnvironmentId, string EvidenceMode, DateTimeOffset RecordedAt, EngineeringQuoteRefV1? Previous,
    string Reason, bool Withdrawn, EngineeringQuotePolicyV1? Policy, EngineeringQuoteFindingV1? Finding,
    string Result, string OriginalJson);

public sealed record EngineeringQuoteCheckV1(string Kind, string RequiredBefore, EngineeringQuoteLoadCriterionV1 Criterion,
    EngineeringQuoteLoadTestV1 Evidence, string Result, EngineeringQuoteRefV1 Proof);

public sealed record EngineeringQuoteBasisV1(EngineeringQuoteRefV1 Reference, EngineeringSourceRefV1 Product,
    EngineeringProductRefV1 Specification, EngineeringMappingRefV1 Mapping, string ProductType, string Mode,
    EngineeringQuoteTechnicalV1? Technical, string VerificationState, EngineeringQuoteCheckV1[] RequiredNow,
    EngineeringQuoteConditionV1[] Conditions, DateTimeOffset ValidUntil)
{
    public bool IsManufacturingPermit => false;
}

public sealed record EngineeringQuoteDecisionV1(string SubjectDigest, string Mode, EngineeringQuoteBasisV1? Basis,
    bool AllowedForQuote, string[] UnmetConditions, EngineeringQuoteRefV1 Policy, EngineeringQuoteRefV1 Proof,
    string OwnerWatermark, DateTimeOffset ObservedAt)
{
    public string Knowledge => "KNOWN";
    public bool IsManufacturingPermit => false;
}

public interface IEngineeringQuoteOwnerV1
{
    Task<EngineeringQuoteDecisionV1?> QueryAsync(EngineeringQuoteQueryV1 query, CancellationToken ct = default);
    Task<EngineeringQuoteDecisionV1?> QueryForAdmissionAsync(CP6Context context, NpgsqlTransaction transaction,
        EngineeringQuoteQueryV1 query, CancellationToken ct = default);
    Task<EngineeringQuoteDecisionV1> RecheckForAdmissionAsync(CP6Context context, NpgsqlTransaction transaction,
        EngineeringQuoteQueryV1 query, EngineeringQuoteDecisionV1 observed, CancellationToken ct = default);
    Task<EngineeringQuoteOriginalV1?> ReadAsync(EngineeringQuoteRefV1 reference, CancellationToken ct = default);
}
