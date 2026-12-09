using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Entity.DomainModels.Plm;
using static CP6.Core.Services.Plm.EngineeringDeviationRules;

namespace CP6.Core.Services.Plm;

public sealed record DeviationClaimCommand(ExecutionIntentIdentity Intent, ReleaseReservationRef Reservation, DeviationLimitRef[] Limits);
public sealed record DeviationClaimPreview(DeviationClaimCommand Command, DeviationClaimLimit[] Limits, string[] ReadActions);
public sealed record DeviationClaimOriginal(DeviationClaimReceipt Receipt, string InputDigest, string[] ReadActions);

public sealed class DeviationClaimAdmission
{
    private readonly Func<CancellationToken, Task<DeviationClaimReceipt>> confirm;
    internal DeviationClaimReceipt Original { get; }
    internal Action CheckWindow { get; }
    internal DeviationClaimAdmission(DeviationClaimReceipt original, Action checkWindow,
        Func<CancellationToken, Task<DeviationClaimReceipt>> confirm) =>
        (Original, CheckWindow, this.confirm) = (original, checkWindow, confirm);
    public Task<DeviationClaimReceipt> ConfirmAsync(CancellationToken ct) => confirm(ct);
}

internal static class DeviationClaimRules
{
    internal const int MaxBytes = 32768;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    internal static DeviationClaimCommand Decode(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) throw Fail("DEV_CLAIM_INPUT_INVALID", 400);
        try
        {
            var c = JsonSerializer.Deserialize<DeviationClaimCommand>(bytes, Json);
            if (c?.Intent == null || c.Reservation is not { Version: > 0 } r || r.Id == Guid.Empty
                || !EngineeringProductValuesV1.ValidDigest(r.InputDigest) || c.Limits is not { Length: > 0 }
                || c.Limits.Any(l => l == null || l.ScopeId == Guid.Empty || l.PolicyNumber < 1
                    || !EngineeringProductValuesV1.ValidDigest(l.DecisionDigest))
                || c.Limits.DistinctBy(l => l.ScopeId).Count() != c.Limits.Length) throw Fail("DEV_CLAIM_INPUT_INVALID", 400);
            return c;
        }
        catch (JsonException) { throw Fail("DEV_CLAIM_INPUT_INVALID", 400); }
    }

    internal static string RelProfile(string profile) => profile switch
    {
        "AFFECTED_UNIT" => "REL-UNIT-START-v1",
        "DEVIATING_MATERIAL_INPUT" => "REL-QUANTITY-ENTRY-v1",
        "DEVIATION_OPERATION_COUNT" => "REL-OPERATION-OCCURRENCE-v1",
        _ => throw Fail("DEV_CLAIM_BASIS_INVALID")
    };

    internal static string Pin(ReleaseUseRef r) => $"{r.Id:D}@{r.Version}#{r.Digest}";
    internal static bool Pinned(string value) => TryParsePin(value, out _);

    private static bool TryParsePin(string value, out (Guid Id, string Version, string Digest) pin)
    {
        pin = default;
        var at = value.IndexOf('@');
        var hash = value.IndexOf('#');
        if (at <= 0 || hash <= at + 1 || hash != value.LastIndexOf('#')
            || !Guid.TryParse(value.AsSpan(0, at), out var id))
            return false;
        var digest = value[(hash + 1)..];
        if (!EngineeringProductValuesV1.ValidDigest(digest)) return false;
        pin = (id, value[(at + 1)..hash], digest);
        return true;
    }

    private static bool MatchesPin(string value, ReleaseUseRef reference) =>
        TryParsePin(value, out var pin) && pin.Id == reference.Id
        && pin.Version == reference.Version && pin.Digest == reference.Digest;

    internal static decimal Number(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
    internal static string Amount(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    internal static bool OutsideRequest(DeviationPolicyState state, EngineeringRevisionRefV1 revision, ReleaseReservationReceipt reservation)
    {
        var p = state.Accepted?.Policy.Proposal ?? state.Pending?.Proposal ?? state.Rejected?.Policy.Proposal;
        if (p == null) return false;
        var s = p.Scope;
        return p.Kind == "CONCESSION" || s.SourceVersion != revision.Version || s.SourceDigest != revision.Digest
            || p.ClaimBasis != null && (!MatchesPin(s.BaselineVersion, reservation.Baseline)
                || !MatchesPin(s.Configuration, reservation.Configuration) || !MatchesPin(s.Site, reservation.Site) || s.Purpose != reservation.Purpose
                || !reservation.Shares.Any(x => x.Limit.ObjectScope == s.ObjectScope));
    }

    internal static DeviationClaimLimit Limit(DeviationPolicyState state, ReleaseReservationReceipt reservation, decimal held, DateTimeOffset now)
    {
        var decision = state.Accepted;
        var p = decision?.Policy.Proposal ?? state.Pending?.Proposal ?? state.Rejected?.Policy.Proposal;
        if (p == null) throw Fail("DEV_CLAIM_SCOPE_UNKNOWN", 409);
        var s = p.Scope;
        // 旧决定只有人读文本，无法据其排除适用性。须由原谱系发布带准确计量上界的后继。
        if (p.ClaimBasis is not { } basis) throw Fail("DEV_CLAIM_SCOPE_UNKNOWN", 409);
        if (state.Stopped || decision?.EffectiveFrom is not { } from || from > now || p.Until is not { } until || until <= now)
            throw Fail("DEV_CLAIM_POLICY_INACTIVE", 409);
        if (p.Meter is not { } m || state.Exposure is not { } exposure || exposure.Meter != m || p.Total == null)
            throw Fail("DEV_CLAIM_SCOPE_UNKNOWN", 409);
        var share = reservation.Shares.SingleOrDefault(x => x.Limit.Profile == basis.Profile
            && x.Limit.OccurrenceId == basis.OccurrenceId && x.Limit.Boundary == basis.Boundary
            && x.Limit.Unit == m.Unit && x.Limit.ObjectScope == s.ObjectScope);
        if (share == null || basis.Profile != RelProfile(m.Profile) || Number(share.Pending) != Number(share.Granted)
            || Number(share.Granted) <= 0 || decimal.Round(Number(share.Granted), m.Precision) != Number(share.Granted))
            throw Fail("DEV_CLAIM_SHARE_UNKNOWN", 409);
        return new(new(state.ScopeId, decision.Policy.Number, MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(decision))),
            s.Position, m, share.Limit, share.Granted, p.Total, exposure.Opening.Used, Amount(Number(exposure.Opening.Held) + held));
    }
}
