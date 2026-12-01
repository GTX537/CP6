using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Entity.DomainModels.Plm;

namespace CP6.Core.Services.Plm;

internal static class ReleaseUsePolicy
{
    internal const string Resource = "plm-release-use";
    internal static readonly string[] Fields = ["Decision", "Meter", "Scope"];
    internal static OrderPriceCorrectionException Fail(string code, int status = 422) => new(code, status);
    internal static bool Text(string? s) => s is { Length: > 0 and <= 500 } && s.Trim() == s && !s.Any(char.IsControl);
    internal static string Permission(string action) => action switch
    {
        "APPLY" => "apply", "POLICY" => "policy", "SIGN" or "REJECT" => "decide",
        "SUSPEND" or "REVOKE" or "EXPIRE" => "control", _ => throw Fail("REL_COMMAND_INVALID", 400)
    };

    internal static string[] Required(string purpose) => purpose switch
    {
        "ENGINEERING" => [.. Common, "ENGINEERING_OBJECTIVE"],
        "TRIAL" => [.. Common, "DESIGN_EVIDENCE_OBJECTIVE"],
        "PILOT" => [.. Common, "PROCESS_OBJECTIVE", "DESIGN_CONFIRMATION"],
        "PRODUCTION" => [.. Common, "SUPPLY_OBJECTIVE", "DESIGN_CONFIRMATION", "PRODUCTION_READINESS"],
        _ => throw Fail("REL_PURPOSE_INVALID", 400)
    };
    private static readonly string[] Common = ["FROZEN_BASELINE", "TECHNICAL_CHECK", "APPLIED_REVIEW",
        "FROZEN_CONFIGURATION", "PHYSICAL_SITE", "METER_OBSERVATION"];

    internal static readonly string[] Professional = ["DESIGN_CONFIRMATION","PRODUCTION_READINESS","QA","CUSTOMER","DEV","VER_PLAN","TOOL_QUALIFICATION"];
    internal static bool Posterior(string condition) => Professional.Contains(condition);

    internal static void Policy(ReleaseUseScope scope, ReleasePurposePolicy? policy)
    {
        var required = Required(scope.Purpose);
        if (policy?.Required is not { Length: > 0 and <= 32 } conditions
            || conditions.Distinct(StringComparer.Ordinal).Count() != conditions.Length
            || required.Except(conditions).Any() || conditions.Any(c => !required.Contains(c) && !Posterior(c)))
            throw Fail("REL_POLICY_INCOMPLETE");
        var limits = Limits(scope);
        if (policy.Observations is not { } observations || observations.Length != limits.Length
            || observations.Any(o => o == null || !Text(o.Method) || !Text(o.Record))
            || limits.Except(observations.Select(o => o.Limit)).Any())
            throw Fail("REL_METER_OBSERVATION_INCOMPLETE");
        if (policy.Applicability is not { } reviews || reviews.Length != Professional.Length
            || reviews.Any(r => r == null || !Professional.Contains(r.Condition) || r.Required == null || !Text(r.Basis)
                || r.Required != conditions.Contains(r.Condition))
            || reviews.Select(r => r.Condition).Distinct(StringComparer.Ordinal).Count() != Professional.Length)
            throw Fail("REL_POLICY_APPLICABILITY_INCOMPLETE");
    }

    internal static decimal Quantity(ReleaseUseMeter meter)
    {
        if (meter == null || meter.Profile is not ("REL-UNIT-START-v1" or "REL-QUANTITY-ENTRY-v1" or "REL-OPERATION-OCCURRENCE-v1")
            || meter.OccurrenceId == Guid.Empty || !Text(meter.Boundary) || !Text(meter.ObjectScope) || !Text(meter.Unit) || meter.Maximum is not { Length: > 0 and <= 28 }
            || !decimal.TryParse(meter.Maximum, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var qty)
            || qty <= 0 || qty.ToString("0.###########################", CultureInfo.InvariantCulture) != meter.Maximum
            || meter.Profile != "REL-QUANTITY-ENTRY-v1" && qty != decimal.Truncate(qty))
            throw Fail("REL_METER_INVALID", 400);
        return qty;
    }

    private static bool ValidReference(ReleaseUseRef r) => r.Id != Guid.Empty && Text(r.Owner) && Text(r.Version) && EngineeringProductValuesV1.ValidDigest(r.Digest);

    internal static void Scope(ReleaseUseScope s)
    {
        if (s == null || s.DispatchId == Guid.Empty || s.Site == null || s.Baseline == null
            || !ValidReference(s.Site) || !ValidReference(s.Baseline) || !EngineeringProductValuesV1.ValidDigest(s.DispatchDigest)
            || !EngineeringProductValuesV1.ValidDigest(s.ManifestDigest) || s.Activity != "MANUFACTURE"
            || !Text(s.Objective) || !Text(s.Destination) || !Text(s.StopCondition) || s.Until <= s.From)
            throw Fail("REL_APPLICATION_INVALID", 400);
        _ = Required(s.Purpose);
        var limits = Limits(s);
        foreach (var limit in limits) _ = Quantity(limit);
        if (limits.DistinctBy(m => (m.Profile,m.OccurrenceId,m.ObjectScope,m.Boundary,m.Unit)).Count() != limits.Length)
            throw Fail("REL_DUPLICATE_METER",400);
    }

    internal static ReleaseUseMeter[] Limits(ReleaseUseScope s) => [s.Meter, ..(s.AdditionalMeters ?? [])];

    internal static void Validate(ReleaseUseCommand c)
    {
        if (c == null || c.DispatchId == Guid.Empty || c.OperationId == Guid.Empty || c.ExpectedVersion < 0
            || !Text(c.Reason) || (c.Action == "APPLY") != (c.Application != null)
            || (c.Action == "POLICY") != (c.Policy != null)) throw Fail("REL_COMMAND_INVALID", 400);
        _ = Permission(c.Action);
        if (c.Application is { } scope)
        {
            Scope(scope);
            if (scope.DispatchId != c.DispatchId || c.ExpectedVersion != 0) throw Fail("REL_DISPATCH_MISMATCH", 409);
        }
    }

    internal static string Transition(ReleaseUseSnapshot s, ReleaseUseCommand c, Guid actor, DateTimeOffset now)
    {
        if (c.ExpectedVersion != s.Version) throw Fail("REL_VERSION_CHANGED", 412);
        if (c.Action is "POLICY" or "SIGN" or "REJECT" && (actor == s.Applicant || actor == s.EngineeringRequester))
            throw Fail("REL_INDEPENDENT_DECISION_REQUIRED", 403);
        switch (c.Action)
        {
            case "POLICY" when s.State == "APPLIED":
                Policy(s.Scope, c.Policy);
                return c.Policy!.Required.Any(Posterior) ? "RequiredFenced" : "ASSESSED";
            case "SIGN" when s.State == "RequiredFenced": throw Fail("REL_REQUIRED_FENCED");
            case "SIGN" when s.State == "ASSESSED":
                if (s.PolicyActor == actor) throw Fail("REL_INDEPENDENT_DECISION_REQUIRED", 403);
                if (now >= s.Scope.Until) throw Fail("REL_EXPIRED");
                return "SIGNED";
            case "REJECT" when s.State is "APPLIED" or "ASSESSED" or "RequiredFenced": return "REJECTED";
            case "SUSPEND" when s.State == "SIGNED": return "SUSPENDED";
            case "REVOKE" when s.State is "SIGNED" or "SUSPENDED": return "REVOKED";
            case "EXPIRE" when s.State is "SIGNED" or "SUSPENDED" && now >= s.Scope.Until: return "EXPIRED";
            default: throw Fail("REL_STATE_CONFLICT", 409);
        }
    }

    internal static string Gate(ReleaseUseSnapshot s, ReleaseUseCheck c, DateTimeOffset now)
    {
        Scope(c.Scope);
        if (s.AuthorizationId == null || s.AuthorizationId != c.AuthorizationId || s.Version != c.Version) return "REL_AUTHORIZATION_MISMATCH";
        if (s.State != "SIGNED") return "REL_" + s.State.ToUpperInvariant();
        if (now < s.Scope.From || now >= s.Scope.Until) return "REL_OUTSIDE_WINDOW";
        var requested = c.Scope;
        var actual = Limits(requested);
        var approved = Limits(s.Scope);
        if (requested with { Meter = s.Scope.Meter, AdditionalMeters = s.Scope.AdditionalMeters, From = s.Scope.From, Until = s.Scope.Until } != s.Scope
            || actual.Length != approved.Length || !approved.All(limit => actual.Any(use =>
                use with { Maximum = limit.Maximum } == limit && Quantity(use) <= Quantity(limit)))
            || requested.From < s.Scope.From || requested.Until > s.Scope.Until || now < requested.From || now >= requested.Until)
            return "REL_SCOPE_MISMATCH";
        return "ALLOWED";
    }
}
