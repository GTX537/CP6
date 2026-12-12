using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactReferenceV1(string Owner, Guid Id, string Version);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactReasonV1(string Code, string Version);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactTimeV1(string Value, string OriginalText, string ZoneId)
{
    internal DateTimeOffset Instant() => ResourceCapabilityValuesV1.Time(Value);

    internal ResourceFactTimeV1 Normalize()
    {
        var time = Instant();
        if (string.IsNullOrWhiteSpace(OriginalText) || OriginalText.Length > 128
            || string.IsNullOrWhiteSpace(ZoneId) || ZoneId.Length > 128)
            throw ResourceFactRulesV1.Invalid();
        return this with { Value = time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture) };
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactObservationV1(string Kind, ResourceFactTimeV1 Start, ResourceFactTimeV1? End,
    string? ObservedState, ResourceFactReasonV1? ReasonRef, string? Description,
    ResourceFactReferenceV1? WorkOrderRef, ResourceFactReferenceV1? OperatorRef, ResourceFactReferenceV1[]? EvidenceRefs)
{
    internal ResourceFactObservationV1 Normalize()
    {
        if (Kind is not ("ACTUAL_RUN" or "ACTUAL_DOWN" or "STATE_OBSERVATION") || Start is null
            || End is not null && End.Instant() <= Start.Instant()
            || Kind == "STATE_OBSERVATION" && (End is not null
                || ObservedState is not ("UNKNOWN" or "STOPPED" or "RUNNING" or "FAULT" or "MAINTENANCE" or "SETUP"))
            || Kind != "STATE_OBSERVATION" && ObservedState is not null
            || ReasonRef is { } reason && (!ResourceFactRulesV1.Text(reason.Code) || !ResourceFactRulesV1.Text(reason.Version))
            || ReasonRef?.Code.Length > 10 || Description?.Length > 500)
            throw ResourceFactRulesV1.Invalid();
        ResourceFactRulesV1.References(WorkOrderRef, OperatorRef);
        ResourceFactRulesV1.References(EvidenceRefs ?? []);
        return this with { Start = Start.Normalize(), End = End?.Normalize() };
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactPredecessorV1(
    [property: JsonRequired] Guid ExpectedRecordEventId,
    [property: JsonRequired] string ExpectedRecordRevision,
    [property: JsonRequired] Guid? ExpectedEffectiveEventId,
    [property: JsonRequired] string ExpectedDecisionRevision,
    [property: JsonRequired] string ExpectedTimelineVersion)
{
    internal void Validate()
    {
        if (ExpectedRecordEventId == Guid.Empty || ExpectedEffectiveEventId == Guid.Empty)
            throw ResourceFactRulesV1.Invalid();
        ResourceFactRulesV1.Revision(ExpectedRecordRevision);
        ResourceFactRulesV1.Revision(ExpectedDecisionRevision);
        ResourceFactRulesV1.Revision(ExpectedTimelineVersion);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactEndV1(
    [property: JsonRequired] Guid ExpectedRecordEventId,
    [property: JsonRequired] string ExpectedRecordRevision,
    [property: JsonRequired] Guid? ExpectedEffectiveEventId,
    [property: JsonRequired] string ExpectedDecisionRevision,
    [property: JsonRequired] string ExpectedTimelineVersion,
    [property: JsonRequired] ResourceFactTimeV1 End, ResourceFactReferenceV1? RecoveryOperatorRef,
    [property: JsonRequired] ResourceFactReferenceV1[] EvidenceRefs)
{
    internal ResourceFactPredecessorV1 Predecessor => new(ExpectedRecordEventId, ExpectedRecordRevision,
        ExpectedEffectiveEventId, ExpectedDecisionRevision, ExpectedTimelineVersion);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactMemberV1(
    [property: JsonRequired] Guid FactId,
    [property: JsonRequired] Guid ExpectedRecordEventId,
    [property: JsonRequired] string ExpectedRecordRevision,
    [property: JsonRequired] Guid? ExpectedEffectiveEventId,
    [property: JsonRequired] string ExpectedDecisionRevision,
    [property: JsonRequired] string ExpectedTimelineVersion,
    [property: JsonRequired] Guid? ExpectedCandidateId,
    [property: JsonRequired] string Action,
    ResourceFactTimeChangeV1? Changes = null)
{
    internal ResourceFactPredecessorV1 Predecessor => new(ExpectedRecordEventId, ExpectedRecordRevision,
        ExpectedEffectiveEventId, ExpectedDecisionRevision, ExpectedTimelineVersion);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactTimeChangeV1([property: JsonRequired] ResourceFactTimeV1 Start,
    [property: JsonRequired] ResourceFactTimeV1? End);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ResourceFactRevisionV1
{
    public required Guid ExpectedRecordEventId { get; init; }
    public required string ExpectedRecordRevision { get; init; }
    public required Guid? ExpectedEffectiveEventId { get; init; }
    public required string ExpectedDecisionRevision { get; init; }
    public required string ExpectedTimelineVersion { get; init; }
    public required string Reason { get; init; }
    public required ResourceFactReferenceV1[] EvidenceRefs { get; init; }

    internal ResourceFactPredecessorV1 Predecessor => new(ExpectedRecordEventId, ExpectedRecordRevision,
        ExpectedEffectiveEventId, ExpectedDecisionRevision, ExpectedTimelineVersion);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactCorrectTimeV1 : ResourceFactRevisionV1
{
    public required ResourceFactTimeV1 Start { get; init; }
    public required ResourceFactTimeV1? End { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactCorrectContentV1 : ResourceFactRevisionV1
{
    public required ResourceFactContentChangesV1 Changes { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactContentChangesV1
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement ReasonRef { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Description { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement WorkOrderRef { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement OperatorRef { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement RecoveryOperatorRef { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactResolutionV1(
    [property: JsonRequired] string ExpectedConflictVersion,
    [property: JsonRequired] string ExpectedTimelineVersion,
    [property: JsonRequired] string MemberDigest,
    [property: JsonRequired] ResourceFactMemberV1[] Members,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] ResourceFactReferenceV1[] EvidenceRefs);

public sealed record ResourceFactEventV1(Guid EventId, string Revision, Guid EvidenceId,
    ResourceFactObservationV1 Observation, ResourceFactReferenceV1? RecoveryOperatorRef = null);

public sealed record ResourceFactV1(Guid FactId, Guid MachineId, string DecisionRevision,
    string TimelineVersion, ResourceFactEventV1 Record, ResourceFactEventV1? Effective,
    Guid? CandidateId, bool Withdrawn, string State, EngineeringSourceRefV1 Site);

public sealed record ResourceFactConflictV1(Guid ConflictId, Guid MachineId, string Version,
    string TimelineVersion, string MemberDigest, Guid[] Members, bool Resolved,
    string Reason = "OBSERVATION_CONFLICT", Guid[]? SourceProposalEvidenceIds = null);

public sealed record ResourceFactTimelineV1(Guid MachineId, string TimelineVersion, ResourceFactV1[] Facts,
    ResourceFactConflictV1[] Conflicts)
{
    public string Currentness => Conflicts.Any(conflict => !conflict.Resolved) ? "CONFLICTED"
        : Facts.Any(fact => fact.Effective?.Observation.Kind is "ACTUAL_RUN" or "ACTUAL_DOWN") ? "AVAILABLE" : "UNKNOWN";
}

public sealed record ResourceFactReceiptV1(Guid CommandId, Guid IntentId, Guid EvidenceId, Guid MachineId,
    string Status, string DecisionOutcome, Guid? FactId = null, Guid? ConflictId = null,
    string? TimelineVersion = null, string? ErrorCode = null);

public sealed record ResourceFactLookupV1(Guid CommandId, Guid IntentId, Guid EvidenceId, Guid MachineId,
    string LookupState, string IntentState, string RetryMode, DateTimeOffset ReceivedAt, ResourceFactReceiptV1? CommandResult = null);

internal sealed record ResourceFactCommandV1(string Operation, Guid Target,
    ResourceFactObservationV1? Observation = null, ResourceFactEndV1? End = null, ResourceFactResolutionV1? Resolution = null,
    ResourceFactRevisionV1? Revision = null, ResourceFactTimeChangeV1? Time = null, ResourceFactContentChangesV1? Content = null,
    ResourceFactSourceRefV1? Source = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactSourceRefV1([property: JsonRequired] Guid SourceId, [property: JsonRequired] string SourceFactKey,
    [property: JsonRequired] string SourceRevision, [property: JsonRequired] string? PredecessorSourceRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceFactSourceObservationV1([property: JsonRequired] Guid MachineId,
    [property: JsonRequired] ResourceFactSourceRefV1 Source, [property: JsonRequired] ResourceFactObservationV1 Observation);

internal static class ResourceFactRulesV1
{
    internal static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    internal static OrderPriceCorrectionException Invalid() => new("RESOURCE_FACT_REQUEST_INVALID", 400);
    internal static OrderPriceCorrectionException Changed() => new("RESOURCE_FACT_PREDECESSOR_CHANGED", 409);
    internal static bool Text(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
    internal static bool Reason(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 500;
    internal static string Version(long value) => value.ToString(CultureInfo.InvariantCulture);
    internal static long Revision(string text) => ResourceSourceStoreV1.Revision(text);

    internal static void References(params ResourceFactReferenceV1?[] values)
    {
        if (values.Length > 100 || values.Any(value => value is not null
            && (!Text(value.Owner) || !Text(value.Version) || value.Id == Guid.Empty)))
            throw Invalid();
    }

    internal static bool Overlaps(ResourceFactObservationV1 a, ResourceFactObservationV1 b)
    {
        if (a.Kind == "STATE_OBSERVATION" && b.Kind == "STATE_OBSERVATION")
            return a.Start.Instant() == b.Start.Instant() && a.ObservedState != b.ObservedState
                && a.ObservedState != "UNKNOWN" && b.ObservedState != "UNKNOWN";
        if (a.Kind == "STATE_OBSERVATION") return Contradicts(a, b);
        if (b.Kind == "STATE_OBSERVATION") return Contradicts(b, a);
        return (b.End is null || a.Start.Instant() < b.End.Instant())
            && (a.End is null || b.Start.Instant() < a.End.Instant());
    }

    private static bool Contradicts(ResourceFactObservationV1 point, ResourceFactObservationV1 interval)
        => point.ObservedState != "UNKNOWN" && (point.ObservedState == "RUNNING") != (interval.Kind == "ACTUAL_RUN")
            && interval.Start.Instant() <= point.Start.Instant() && (interval.End is null || point.Start.Instant() < interval.End.Instant());
}
