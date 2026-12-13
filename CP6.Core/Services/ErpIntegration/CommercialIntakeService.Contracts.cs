using System.Text.Json;
using CP6.Core.Services.Plm;
using Npgsql;

namespace CP6.Core.Services.ErpIntegration;

public sealed record IcCandidateQueryV1(string[] LegalEntityKeys, string[] States, DateTimeOffset? ReceivedFrom,
    DateTimeOffset? ReceivedTo, int PageSize, string? Cursor);
public sealed record IcCandidateItemV1(IcRequestLocatorV1 Locator, string State, DateTimeOffset ReceivedAt,
    string RequestBodyHash, string SlotVersion, bool CanReadDetail, string? SafeCode);
public sealed record IcCandidatePageV1(IcCandidateItemV1[] Items, string? NextCursor, string QueryGeneration,
    string ScopeStamp, DateTimeOffset AsOf, string Coverage);
public sealed record IcDetailQueryV1(Guid HandoffId, string RequestVersion, string ExpectedRequestBodyHash);
public sealed record IcDetailRefV1(Guid DetailReadId, string DetailDigest, string RequestBodyHash, string RequestGeneration,
    string ScopeStamp, string FieldPolicyVersion, DateTimeOffset ExpiresAt);
public sealed record IcVisibleV1(string Visibility, JsonElement? Value);
public sealed record IcRequestDetailV1(IcRequestLocatorV1 Locator, IcDetailRefV1 Reference, DateTimeOffset ReceivedAt,
    DateTimeOffset SubmittedAt, string RequestState, CommercialSourceHandoffV1 Source, string ProcessingType,
    IcVisibleV1 Requirement, IcVisibleV1 Forecast, IcVisibleV1 Stakeholders, IcVisibleV1 EvidenceRefs,
    IcVisibleV1 RequestReason, IcVisibleV1 RequestedBy, string[] MandatoryDecisionSections, bool DecisionContentComplete,
    string[] AvailableActions, string[] BlockingCodes, DateTimeOffset AsOf);
public sealed record IcContextQueryV1(Guid HandoffId, string RequestVersion, IcDetailRefV1 Detail);
public sealed record IcObservationV1(IcRequestLocatorV1 Locator, string Knowledge, CommercialSourceHandoffV1 Source,
    string SourceWatermark, string Purpose, bool Revoked, bool Complete, DateTimeOffset ObservedAt,
    IcEvidenceRefV1 Proof, string[] Codes);
public sealed record IcContextV1(IcDetailRefV1 Detail, IcRequestLocatorV1 Locator, Guid ContextId, string ContextHash,
    DateTimeOffset ExpiresAt, string EditEtag, string SlotVersion, IcObservationV1 SourceObservation,
    JsonElement? CurrentResult, string[] AllowedDecisions, string[] BlockingCodes);
public sealed record IcDecisionV1(Guid ContextId, string ContextHash, string ExpectedSlotVersion, string Outcome,
    string[] MissingFieldCodes, string? ErrorCode, string Reason, IcEvidenceRefV1[] DecisionEvidence);
public sealed record IcReceiptV1(Guid OperationId, string State, string Scope, IcRequestLocatorV1 Locator,
    string MainReceiptId, string? IntakeId, string ResultEventId, DateTimeOffset CompletedAt, string? SafeCode, bool Replayed);
public sealed record IcCommandReadV1(Guid OperationId, string Knowledge, IcReceiptV1? Result, bool NoEffectProven);
public sealed record IcOriginalKeyV1(string Kind, Guid HandoffId, string RequestVersion, string IntentDigest);
public sealed record IcOriginalQueryV1(string SchemaVersion, Guid TenantId, string Authority, string LegalEntityKey,
    IcOriginalKeyV1 Request, string? PageToken, int MaxResults);
public sealed record IcTrustV1(string Authority, Guid TenantId, string Producer, string ContractVersion, string Epoch,
    string CredentialSubject, string VerificationRef, DateTimeOffset VerifiedAt);
public sealed record IcResultItemV1(string Contract, string BusinessKey, string Ordinal, string OriginalBodyBase64,
    string BodyHash, IcTrustV1 ReceivedTrust);
public sealed record IcPageV1(IcOriginalQueryV1 Query, string Observation, IcResultItemV1[] Results,
    object[] Missing, string? NextToken, IcEvidenceRefV1 QueryEvidence, DateTimeOffset AsOf, bool NoEffectProven);

public sealed record IcOperatorV1(Guid TenantId, Guid Actor);
public sealed record IcTransportV1(CommercialRouteV1 Route, string BodyHash, IcTrustV1 Trust);
public sealed record IcRegistrationV1(string[] LegalEntities, string Generation, string FieldVersion,
    string[] VisibleSections, DateTimeOffset ValidUntil, IcEvidenceRefV1 ConsumerRegistration, bool DirectoryComplete, string WriterPolicy,
    string[]? HandoffPermissionIssuers = null);
public sealed record IcQualificationV1(IcObservationV1 Observation, string[] MissingCodes, string[] RejectionCodes,
    DateTimeOffset ValidUntil);
public sealed record IcIssuanceV1(CommercialRouteV1 Route, string EventId, string ReceiptId, string? IntakeId,
    IcEvidenceRefV1 Evidence);

// 部署登记提供可持守的法人范围、真实传输与证据校验。未登记时不启用新业务。
// Observe 和 Prepare 在本地事务之外执行。其他方法仅使用本地登记和签发能力。
public interface ICommercialIntakeAuthorityV1 : ICommercialOwnerOriginalsV1, ICommercialAuthorityGateV1
{
    Task<IcRegistrationV1> HoldAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, Guid? actor,
        EngineeringIntakeCallerV1? service, string action, CancellationToken ct);
    Task<IcTransportV1> VerifyAsync(NpgsqlConnection db, NpgsqlTransaction tx, EngineeringIntakeCallerV1 caller,
        ReadOnlyMemory<byte> original, CancellationToken ct);
    Task<IcQualificationV1> ObserveAsync(CommercialOriginalV1 request, CancellationToken ct);
    Task<IcProtectionReadV1> PrepareAsync(IcProtectionPrepareV1 prepare, CancellationToken ct);
    Task<IcIssuanceV1> HoldDecisionAsync(NpgsqlConnection db, NpgsqlTransaction tx, IcOperatorV1 actor,
        CommercialOriginalV1 request, IcDecisionV1 decision, DateTimeOffset now, CancellationToken ct);
    IcEvidenceRefV1 Sign(string domain, ReadOnlyMemory<byte> content, IcEvidenceRefV1 evidence);
}

public sealed record IcMinimumV1(IcStreamIdentityV1 Stream, string BusinessKey, string Ordinal, string BusinessDigest);
public sealed record IcCutQueryV1(Guid PlanId, string QuerySetDigest, IcOriginalQueryV1 Query, IcMinimumV1[] ExpectedMinimumResults);
public sealed record IcCutV1(string CutId, IcOriginalQueryV1 Query, string DirectoryGeneration, string UpperDirectorySequence,
    string ManifestDigest, int ResultCount, bool Complete, string RegisteredWriterPolicy, DateTimeOffset IssuedAt, IcEvidenceRefV1 Proof);
public sealed record IcCutReadV1(string Knowledge, IcCutV1? Cut, string[] Codes);
public sealed record IcCutPageQueryV1(string CutId, IcOriginalQueryV1 Query, string? PageToken, int MaxResults);
public sealed record IcCutPageV1(string CutId, IcPageV1 Page, string PageSequence, string PageDigest, string? NextToken);
public sealed record IcCutRecheckQueryV1(IcCutV1 Cut);
public sealed record IcCutRecheckV1(string CutId, string Knowledge, string? ObservedDirectoryGeneration,
    string? ObservedUpperSequence, DateTimeOffset CheckedAt, IcEvidenceRefV1? Proof);

public sealed record IcWaitingV1(string OwnerId, string MissingFrom, string MissingTo, int Attempts,
    DateTimeOffset? NextAttemptAt, DateTimeOffset? LeaseUntil, string? SafeCode, string NextAction);
public sealed record IcAliasV1(Guid EventId, string BodyHash, string State, DateTimeOffset ReceivedAt,
    IcTrustV1 Trust, IcWaitingV1? Waiting, string RouteVersion);
public sealed record IcQuarantineV1(Guid EventId, string RouteVersion, string BodyHash, IcTrustV1 Trust,
    DateTimeOffset RecordedAt, string SafeCode);
public sealed record IcWorkerV1(Guid OperationId, string State, DateTimeOffset StartedAt, Guid ExecutionId);
public sealed record IcDispatchV1(string EventId, string State, DateTimeOffset CreatedAt);
public sealed record IcDirectoryV1(IcPageV1 Results, Guid? ResponsibilityGroup, IcAliasV1[] Aliases,
    IcWorkerV1[] Workers, IcDispatchV1[] Dispatches, IcQuarantineV1[] Quarantines);

public interface ICommercialIntakeV1
{
    Task<IcDirectoryV1> InspectAsync(EngineeringIntakeCallerV1 caller, IcOriginalQueryV1 query, CancellationToken ct = default);
    Task RegisterWithinAsync(NpgsqlConnection db, NpgsqlTransaction tx, CommercialOriginalV1 result,
        IcSourcePublicationV1 publication, CancellationToken ct = default);
    Task<string> ResumeWaitingAsync(EngineeringIntakeCallerV1 caller, Guid eventId, CancellationToken ct = default);
    Task<string> ReceiveAsync(EngineeringIntakeCallerV1 caller, byte[] body, CancellationToken ct = default);
    Task<IcCandidatePageV1> QueryAsync(IcOperatorV1 actor, IcCandidateQueryV1 query, CancellationToken ct = default);
    Task<IcRequestDetailV1> DetailAsync(IcOperatorV1 actor, IcDetailQueryV1 query, CancellationToken ct = default);
    Task<IcContextV1> ContextAsync(IcOperatorV1 actor, IcContextQueryV1 query, CancellationToken ct = default);
    Task<IcReceiptV1> ResumeDecisionAsync(IcOperatorV1 actor, Guid operation, CancellationToken ct = default);
    Task<IcReceiptV1> DecideAsync(IcOperatorV1 actor, Guid operation, string ifMatch, byte[] body, CancellationToken ct = default);
    Task<IcCommandReadV1> ReadAsync(IcOperatorV1 actor, Guid operation, CancellationToken ct = default);
    Task<IcCutReadV1> CutAsync(EngineeringIntakeCallerV1 caller, IcCutQueryV1 query, CancellationToken ct);
    Task<IcCutPageV1> PageAsync(EngineeringIntakeCallerV1 caller, IcCutPageQueryV1 query, CancellationToken ct);
    Task<IcCutRecheckV1> RecheckAsync(EngineeringIntakeCallerV1 caller, IcCutRecheckQueryV1 query, CancellationToken ct);
    Task<IcPageV1> OriginalsAsync(EngineeringIntakeCallerV1 caller, IcOriginalQueryV1 query, CancellationToken ct = default);
}

internal static class CommercialIntakeWireV1
{
    internal static readonly JsonSerializerOptions WireJson = new(CommercialCanonicalV1.Json)
    {
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict
    };

    internal static T Read<T>(byte[] bytes) where T : class
    {
        if (bytes.Length is < 2 or > CommercialOriginalV1.MaximumBodyBytes) throw new JsonException();
        using var document = CP6.Platform.Messaging.NativeContracts.Cp6NativeJson.Parse(bytes);
        var input = document.RootElement.Deserialize<T>(WireJson) ?? throw new JsonException();
        if (!CommercialCanonicalV1.Encode(document.RootElement).AsSpan().SequenceEqual(CommercialCanonicalV1.Data(input)))
            throw new JsonException();
        return input;
    }
}
