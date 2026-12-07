using System.Text.Json;
using CP6.Entity.Contracts.FinCredit;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

public sealed record CreditExposureRuleV1(string Kind, string Treatment, string Sign, bool Required, int MaxAgeSeconds);
public sealed record CreditActionRuleV1(string Action, bool ReservationRequired, bool FinalRecheckRequired);
public sealed record CreditExceptionRulesV1(CreditRefV1 Ref, int MaxValiditySeconds, int MaxUses, string[] AllowedActions);
public sealed record CreditPolicyRefV1(string Owner, string Type, string Id, string Version, string Purpose, string Digest);

public sealed record CreditPolicyVersionV1(CreditScopeV1 Scope, string PolicyId, string Version,
    CreditPolicyRefV1? PredecessorRef, string Status, string EffectiveFrom, string? EffectiveTo, string PolicyCurrency,
    string MissingLimitMode, string ZeroLimitMode, string UnknownMode, CreditExposureRuleV1[] ExposureRules,
    CreditActionRuleV1[] ProtectedActions, int ReservationTtlSeconds, CreditExceptionRulesV1 ExceptionRules,
    CreditRefV1? ApprovedByOwnerRef, CreditRefV1? UnlimitedReasonRef, string Digest);

public sealed record CreditLimitResultV1(string Disposition, string? Limit, CreditRefV1? UnlimitedReasonRef)
{
    public bool IsExecutionPermit => false;
}

public sealed record CreditPolicyViewV1(CreditPolicyRefV1 PolicyRef, CreditScopeV1 Scope, string Status,
    string EffectiveFrom, string? EffectiveTo, string PolicyCurrency, string ProtectedAction, bool ModesVisible,
    string? MissingLimitMode, string? ZeroLimitMode, string[] ComponentKinds, int? ReservationTtlSeconds,
    string Etag, string AsOf, string[] RedactedFields);

internal static class CreditPolicyWireV1
{
    private static readonly Dictionary<string, string> Signs = new(StringComparer.Ordinal)
    {
        ["POSTED_OPEN_AR"] = "ADD",
        ["PARTIALLY_SETTLED_OPEN_AR"] = "ADD",
        ["UNBILLED_CONFIRMED_ORDER"] = "ADD",
        ["ACTIVE_CREDIT_RESERVATION"] = "ADD",
        ["EFFECTIVE_CREDIT_MEMO"] = "SUBTRACT",
        ["APPLIED_RECEIPT"] = "SUBTRACT"
    };

    internal static bool Action(string? action) => action is "ORDER_CREATE" or "ORDER_CONFIRM" or "ORDER_RELEASE" or "SHIP_AUTHORIZE";
    internal static bool Currency(string? value) => value is { Length: 3 } && value.All(c => c is >= 'A' and <= 'Z');
    internal static bool NeedsUnlimitedProof(CreditPolicyVersionV1 policy) =>
        policy.MissingLimitMode == "EXPLICIT_UNLIMITED" || policy.ZeroLimitMode == "EXPLICIT_UNLIMITED";

    internal static string DigestOf(CreditPolicyVersionV1 policy)
    {
        var properties = JsonSerializer.SerializeToElement(policy, CreditIdentityWireV1.Json).EnumerateObject()
            .Where(property => property.Name != "digest")
            .ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
        return Hash(Bytes(properties, normalize: true));
    }

    internal static CreditPolicyRefV1 Reference(CreditPolicyVersionV1 policy) =>
        new("FIN-CREDIT", "CreditPolicyVersion", policy.PolicyId, policy.Version, "CREDIT_POLICY", policy.Digest);

    internal static void Validate(CreditPolicyVersionV1 policy)
    {
        const string invalid = "POLICY_UNAVAILABLE";
        Require(Scope(policy.Scope) && Id(policy.PolicyId) && Digits(policy.Version) && Id(policy.Version)
            && policy.Status is "DRAFT" or "ACTIVE" or "RETIRED" && Currency(policy.PolicyCurrency)
            && Utc(policy.EffectiveFrom, out _)
            && policy.MissingLimitMode is "BLOCK" or "MANUAL_REVIEW" or "EXPLICIT_UNLIMITED"
            && policy.ZeroLimitMode is "ZERO_LIMIT" or "BLOCK" or "MANUAL_REVIEW" or "EXPLICIT_UNLIMITED"
            && policy.UnknownMode is "BLOCK" or "MANUAL_REVIEW"
            && policy.ExposureRules is { Length: 6 } && policy.ProtectedActions is { Length: >= 1 and <= 4 }
            && policy.ReservationTtlSeconds > 0 && policy.ExceptionRules is not null, invalid);

        Utc(policy.EffectiveFrom, out var from);
        Require(policy.EffectiveTo is null || Utc(policy.EffectiveTo, out var to) && to > from, invalid);
        Require(policy.ExposureRules.All(rule => rule is not null && Id(rule.Kind) && Signs.TryGetValue(rule.Kind, out var sign)
                && rule.Sign == sign && rule.Treatment is "INCLUDE" or "EXCLUDE" && rule.MaxAgeSeconds is >= 1 and <= 31536000)
            && policy.ExposureRules.Select(rule => rule.Kind).Distinct(StringComparer.Ordinal).Count() == Signs.Count, invalid);
        Require(policy.ProtectedActions.All(rule => rule is not null && Action(rule.Action) && rule.FinalRecheckRequired)
            && policy.ProtectedActions.Select(rule => rule.Action).Distinct(StringComparer.Ordinal).Count() == policy.ProtectedActions.Length, invalid);
        var exception = policy.ExceptionRules;
        Require(Ref(exception.Ref) && exception.MaxValiditySeconds > 0 && exception.MaxUses > 0
            && exception.AllowedActions is { Length: >= 1 and <= 4 } && exception.AllowedActions.All(Action)
            && exception.AllowedActions.Distinct(StringComparer.Ordinal).Count() == exception.AllowedActions.Length, invalid);
        Require((policy.ApprovedByOwnerRef is null ? policy.Status != "ACTIVE" : Ref(policy.ApprovedByOwnerRef))
            && (policy.UnlimitedReasonRef is null ? !NeedsUnlimitedProof(policy) : Ref(policy.UnlimitedReasonRef))
            && policy.Digest == DigestOf(policy), invalid);
    }

    // 仅解析政策额度分支，由完整敞口和销售最终门决定业务结果。
    internal static CreditLimitResultV1 ApplyLimit(CreditPolicyVersionV1 policy, string? observedLimit)
    {
        CreditAmount? limit;
        try { limit = observedLimit is null ? null : CreditAmount.Parse(observedLimit, CreditAmountProfile.NonNegative); }
        catch (FormatException) { throw Error("INVALID_MONEY", 400); }
        var disposition = limit is null ? policy.MissingLimitMode
            : limit.Value.Coefficient.IsZero ? policy.ZeroLimitMode : "FINITE";
        return disposition switch
        {
            "EXPLICIT_UNLIMITED" => new(disposition, null, policy.UnlimitedReasonRef),
            "FINITE" => new(disposition, observedLimit, null),
            "ZERO_LIMIT" => new("ZERO", "0", null),
            _ => new(disposition, null, null)
        };
    }
}
