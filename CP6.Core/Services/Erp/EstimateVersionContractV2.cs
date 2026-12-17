using System.Text.Json.Serialization;
using System.Text.Json;
using System.Globalization;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateSealPreviewV2(long ExpectedDraftRevision, EstimateCalculationRunRefV2 Run, string PurposeNote);
public sealed record EstimatePlanRefV2(Guid PlanId, string Digest,
    [property: JsonConverter(typeof(EstimatePlanUtcV2))] DateTimeOffset ExpiresAt);

public sealed class EstimatePlanUtcV2 : JsonConverter<DateTimeOffset>
{
    private const string Pattern = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && DateTimeOffset.TryParseExact(reader.GetString(),Pattern,CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,out var value) ? value : throw new JsonException();
    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.UtcDateTime.ToString(Pattern,CultureInfo.InvariantCulture));
}
public sealed record EstimateUnknownV2(string Path, string Reason, string? OwnerToClarify);
public sealed record EstimateDisclosureV2(Guid[] DeclaredMaterialIdentityIds, Guid[] ExcludedMaterialIds,
    Guid[] ManualUsageLineIds, EstimateUnknownV2[] UnresolvedFields, string Digest);
public sealed record EstimatePreviewV2(EstimatePlanRefV2 Plan, Guid EstimateId, long DraftRevision,
    EstimateCalculationRunRefV2 Run, bool CanApply, string[] Issues, EstimatePriceBindingRefV2[] RequiredAssumptionAcknowledgements,
    EstimateCalculationModelV2 Model, EstimateDisclosureV2 Disclosure);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateSealV2(long ExpectedDraftRevision, EstimatePlanRefV2 Plan,
    EstimatePriceBindingRefV2[] AcknowledgedAssumptions, string AcknowledgedDisclosureDigest, string Reason);

public sealed record EstimateVersionRefV2(Guid EstimateId, long VersionNo, string Digest);
public sealed record EstimateControlV2(EstimateVersionRefV2 Version, long ControlRevision, string State,
    string? Reason, string ETag, DateTimeOffset ChangedAt);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateWithdrawV2(EstimateVersionRefV2 Version, long ExpectedControlRevision, string Action, string Reason);

public sealed record EstimateVersionContentV2(EstimateVersionRefV2 Reference, EstimateCalculationRunRefV2 Run,
    EstimateDraftBodyV2 Body, EstimateDraftBindingV2[] Bindings, EstimateCalculationResultV2 Result,
    string PurposeNote, EstimatePriceBindingRefV2[] AcknowledgedAssumptions, EstimateVersionRefV2? ParentVersion,
    DateTimeOffset CreatedAt, Guid CreatedBy, EstimateCalculationModelV2 Model, EstimateDisclosureV2 Disclosure,
    string AcknowledgedDisclosureDigest)
{
    public string SchemaVersion => "EST-VERSION/2";
}
public sealed record EstimateVersionReadV2(EstimateVersionContentV2 Version, EstimateControlV2 Control,
    string CurrentKnowledge, DateTimeOffset AsOf, bool DraftChanged);
public sealed record EstimateVersionSummaryV2(EstimateVersionRefV2 Reference, string PurposeNote, string State,
    long ControlRevision, string ETag, DateTimeOffset CreatedAt);
public sealed record EstimateVersionListV2(EstimateVersionSummaryV2[] Items, long? NextBeforeVersionNo);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateVersionQueryV2(long? BeforeVersionNo, int Limit);

public sealed record EstimateVersionReceiptV2(Guid CommandKey, string Operation, string Outcome, Guid EstimateId,
    long DraftRevision, EstimateCalculationRunRefV2 Run, EstimateVersionRefV2 Version, EstimateControlV2 Control,
    string? PlanDigest, string DisclosureDigest, DateTimeOffset CompletedAt, string ReceiptHash);
public sealed record EstimateVersionDecisionV2(EstimateVersionReceiptV2 Receipt, bool Replayed);
internal sealed record EstimateSealPlanV2(Guid Tenant, Guid Actor, string LegalEntityKey, string BaseCd, Guid PlanId,
    Guid EstimateId, long Revision, EstimateCalculationRunRefV2 Run, string PurposeNote, DateTimeOffset ExpiresAt,
    EstimateCalculationModelV2 Model, EstimateDisclosureV2 Disclosure, EstimatePriceBindingRefV2[] Assumptions,
    string SourceSetDigest);
internal sealed record EstimateVersionOriginalV2(EstimateVersionContentV2 Version, long DraftRevision,
    string SourceSetDigest, EstimateCalculationGuardV2[] Guards, string Cut);
internal sealed record EstimateVersionNoticeV2(string SchemaVersion, Guid TenantId, Guid EventId, string LegalEntityKey,
    Guid EstimateId, long VersionNo, string VersionDigest, string AggregateKind, long AggregateVersion, string EventKind,
    long ControlRevision, string ControlState, DateTimeOffset OccurredAt);
