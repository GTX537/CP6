using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxSeriesIdentity(string BaseCurrency, string QuoteCurrency, string RateType,
    string SourceProviderKey, string QuoteConvention, string Code);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxRateDraft(DateOnly RateDate, DateOnly ValidFrom, DateOnly? ToExclusive, string Rate,
    string SourceObservationRef, DateTimeOffset ObservedAt, string[] AllowedUses, bool ActivateIntent, string? Remarks);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxHead(string Kind, string ObjectKey, string Presence,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Revision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RowVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? AbsenceObservationId = null,
    [property: JsonRequired] string Owner = "FIN-FX-01");

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxCreationQuery(FxSeriesIdentity SeriesIdentity, Guid PolicyId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxCommand(Guid CommandId, Guid ObservationId, FxHead[] ExpectedHeads, string Reason,
    FxRateDraft? Draft = null, FxSeriesIdentity? SeriesIdentity = null, Guid? DecisionId = null,
    string? Decision = null, Guid[]? BasisIds = null, string? Action = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Owner = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement TenantId = default)
{
    // 识别越权声明以返回专用拒绝码。实际主体和租户始终取自当前会话。
    internal void RequireServerIdentity() => FxPublicationRules.Require(
        Owner.ValueKind == JsonValueKind.Undefined && TenantId.ValueKind == JsonValueKind.Undefined, "FX_FORBIDDEN", 403);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxResolutionQuery(string BaseCurrency, string QuoteCurrency, DateOnly BusinessDate,
    string Purpose, string RateType, Guid PolicyId, string Path = "DIRECT");

internal sealed record FxVersion(Guid Id, string Sequence, Guid Maker, Guid PolicyId, Guid? PreviousVersionId, FxRateDraft Content);
internal sealed record FxProposal(Guid Id, Guid VersionId, string Revision, string RowVersion, string State,
    Guid? DecisionId = null, Guid? Reviewer = null, Guid[]? BasisIds = null, FxHead[]? ReviewedHeads = null,
    DateOnly? ReviewBusinessDate = null);
internal sealed record FxSegment(DateOnly From, DateOnly? ToExclusive, Guid VersionId, Guid ReleaseId,
    Guid PolicyId, Guid DecisionId, Guid[] ProfessionalBasisIds);
internal sealed record FxTimeline(Guid Id, string Revision, FxSegment[] Segments);
internal sealed record FxControl(Guid Id, string Revision, string State, string Reason, Guid Actor, Guid? DecisionId);
internal sealed record FxRestoreSubject(Guid SeriesId, DateOnly BusinessDate, FxHead[] Heads, FxSegment[] RestoredSegments,
    FxExactRef[] MemberVersionRefs, Guid[] Makers, Guid[] BasisIds, FxExactRef CurrentControlRef,
    FxExactRef CurrentTimelineRef, FxExactRef MemberManifestRef, FxExactRef[] PolicyRefs, FxExactRef[] ProfessionalBasisRefs);
internal sealed record FxExactRef(string Owner, Guid Id, string Version, string Digest, string Purpose);
internal sealed record FxRestoreDecision(Guid Id, string Kind, string Decision, FxExactRef RequestRef, FxExactRef SubjectRef,
    FinanceScopeV1 Scope, Guid ReviewerPrincipal, Guid ActualHandler, string PermissionEvidence, Guid[] BasisIds, string DecidedAt)
{
    public string Schema => "fx.restore-decision/1.0";
}
internal sealed record FxRestoreRequest(Guid Id, string Revision, string RowVersion, FxRestoreSubject Subject,
    string State, Guid Requester, FinanceScopeV1 Scope, string CreatedAt, FxExactRef RequestRef,
    Guid? DecisionId = null, Guid? Reviewer = null, Guid[]? DecisionBasis = null)
{
    public string Kind => "FX_RESTORE";
    public string Schema => "fx.restore-request/1.0";
}
internal sealed record FxReceipt(Guid CommandId, string Kind, Guid SeriesId, Guid? VersionId = null,
    Guid? ProposalId = null, Guid? RequestId = null, Guid? DecisionId = null, Guid? TimelineId = null,
    Guid? ControlId = null, string? ErrorCode = null, int? ErrorStatus = null);
internal sealed record FxObservation(string Purpose, Guid PolicyId, Guid? SeriesId, FxSeriesIdentity? Identity,
    DateOnly BusinessDate, FxHead[] Heads, FxRestoreSubject? Subject = null, FxSegment[]? Before = null,
    FxSegment[]? After = null, Guid? DecisionId = null, Guid? RequestId = null, string? ReleaseReason = null);

internal static class FxPublicationRules
{
    internal static readonly JsonSerializerOptions WireFormat = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    internal static OrderPriceCorrectionException Error(string code, int status = 422) => new(code, status);
    internal static string Next(string? revision) =>
        checked((revision is null ? 0 : long.Parse(revision, CultureInfo.InvariantCulture)) + 1).ToString(CultureInfo.InvariantCulture);
    internal static bool Same<T>(T left, T right) => JsonSerializer.Serialize(left, WireFormat) == JsonSerializer.Serialize(right, WireFormat);
    internal static void Require(bool condition, string code, int status = 422)
    {
        if (!condition) throw Error(code, status);
    }

    internal static void Validate(FxRateDraft draft, FxPolicyRow policy)
    {
        Require(draft.Rate is { Length: <= 29 } && Regex.IsMatch(draft.Rate, @"\A(?:0|[1-9][0-9]{0,15})(?:\.[0-9]{1,12})?\z")
            && decimal.TryParse(draft.Rate, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate) && rate > 0,
            "INVALID_RATE");
        Require(draft.RateDate != default && draft.ValidFrom != default && (draft.ToExclusive is null || draft.ValidFrom < draft.ToExclusive)
            && draft.ObservedAt != default && draft.ObservedAt <= DateTimeOffset.UtcNow
            && !string.IsNullOrWhiteSpace(draft.SourceObservationRef) && draft.SourceObservationRef.Length <= 256
            && draft.Remarks is not { Length: > 500 }, "INVALID_SOURCE_OR_INTERVAL");
        Require(draft.AllowedUses is { Length: > 0 } uses && uses.Distinct().Count() == uses.Length && uses.All(policy.Purposes.Contains),
            "PURPOSE_UNSUPPORTED");
    }

    internal static FxSegment[] Replace(FxSegment[] before, FxVersion version, FxProposal approval, Guid release)
    {
        var from = version.Content.ValidFrom;
        var end = version.Content.ToExclusive;
        var result = new List<FxSegment>();
        foreach (var segment in before)
        {
            if (segment.ToExclusive <= from || segment.From >= end) { result.Add(segment); continue; }
            if (segment.From < from) result.Add(segment with { ToExclusive = from });
            if (end.HasValue && (segment.ToExclusive is null || segment.ToExclusive > end))
                result.Add(segment with { From = end.Value });
        }
        result.Add(new(from, end, version.Id, release, version.PolicyId, approval.DecisionId!.Value, approval.BasisIds!));
        return result.OrderBy(segment => segment.From).ToArray();
    }

    internal static void SameHeads(FxHead[]? actual, FxHead[] expected, string code)
    {
        Require(actual is not null && actual.Length == expected.Length && actual.All(h => h is not null)
            && actual.OrderBy(h => h.Kind, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(h => h.Kind, StringComparer.Ordinal)),
            code, 412);
    }
}

internal sealed record FxPolicyRow(Guid Id, string BaseCurrency, string[] Currencies, string RateType, string[] Purposes,
    string[] Providers, int[] Priorities, string DateRule, int MaxAgeDays, bool Available, string Revision);
internal sealed record FxBasisRow(Guid Id, Guid Preparer, string Label);
internal sealed record FxSeriesRow(Guid Id, string BaseCurrency, string QuoteCurrency, string RateType, string SourceProviderKey, string Code);
