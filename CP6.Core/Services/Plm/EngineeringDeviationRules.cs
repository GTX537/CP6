using System.Globalization;
using System.Text.RegularExpressions;
using CP6.Core.Services.Erp;
using CP6.Entity.DomainModels.Plm;

namespace CP6.Core.Services.Plm;

internal static partial class EngineeringDeviationRules
{
    internal const string Resource = "plm-engineering-deviation";
    internal const string BizType = "PLM_DEV_DECISION";
    internal static readonly string[] Fields = ["Decision", "Exposure", "Scope"];
    internal static OrderPriceCorrectionException Fail(string code, int status = 422) => new(code, status);

    internal static string Permission(string action) => action switch
    {
        "PROPOSE" => "propose", "ENGINEERING" => "engineering", "QUALITY" => "quality", "CUSTOMER" => "customer",
        "OPENING" => "meter", "ACCEPT" or "REJECT" => "decide", "STOP" => "stop",
        _ => throw Fail("DEV_ACTION_INVALID", 400)
    };

    private static bool Text(string? value, int max = 256) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max && value == value.Trim() && !value.Any(char.IsControl);

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,17})(\.[0-9]{1,9})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex QuantityPattern();

    private static decimal Quantity(string? text, int precision)
    {
        if (text is null || !QuantityPattern().IsMatch(text) || text.Contains('.') && text.Length - text.IndexOf('.') - 1 > precision)
            throw Fail("DEV_MEASUREMENT_INVALID");
        return decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    internal static void Validate(DeviationCommand c)
    {
        _ = Permission(c.Action);
        if (c.OperationId == Guid.Empty || c.ScopeId == Guid.Empty || c.ExpectedVersion < 0 || !Text(c.Reason, 1024)
            || (c.Action == "PROPOSE") != (c.Proposal is not null)
            || (c.Action is "ENGINEERING" or "QUALITY" or "CUSTOMER") != (c.Opinion is not null)
            || (c.Action == "OPENING") != (c.Opening is not null))
            throw Fail("DEV_COMMAND_INVALID", 400);
        if (c.Opinion is { } a && (a.Verdict is not ("SUPPORTED" or "OPPOSED" or "UNKNOWN" or "NON_WAIVABLE")
            || !Text(a.Evidence) || !Text(a.EvidenceVersion))) throw Fail("DEV_OPINION_INVALID", 400);
        if (c.Opening is { } o && (!Text(o.Evidence) || !Text(o.EvidenceVersion))) throw Fail("DEV_EXPOSURE_EVIDENCE_REQUIRED");
        if (c.Proposal is not { } p) return;
        if (p.Scope is not { } s || s.SourceId == Guid.Empty || !long.TryParse(s.SourceVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var sourceVersion)
            || sourceVersion < 1 || sourceVersion.ToString(CultureInfo.InvariantCulture) != s.SourceVersion || !Text(s.SourceDigest,64) || s.SourceDigest.Length != 64 || !Text(s.Position) || !Text(s.BaselineVersion)
            || !Text(s.Configuration) || !Text(s.Site) || !Text(s.ObjectScope) || !Text(s.Purpose)
            || !Text(p.Application) || !Text(p.Difference, 1024) || !Text(p.Conditions, 1024)
            || p.Kind is not ("DEVIATION" or "CONCESSION")
            || p.From >= p.Until) throw Fail("DEV_SCOPE_INVALID");
        if (p.Kind == "CONCESSION"
            ? !Text(p.Nonconformance) || p.OccurredAt is null || p.DiscoveredAt is null || p.OccurredAt > p.DiscoveredAt
            : p.OccurredAt is not null || p.DiscoveredAt is not null || p.Nonconformance is not null)
            throw Fail("DEV_REAL_OCCURRENCE_REQUIRED");
        if (p.Meter is { } m && (m.Profile is not ("AFFECTED_UNIT" or "DEVIATING_MATERIAL_INPUT" or "DEVIATION_OPERATION_COUNT")
            || !Text(m.Event) || !Text(m.Unit) || !Text(m.DeduplicationScope) || m.ObservationOwnerId == Guid.Empty
            || m.Precision is < 0 or > 9 || m.Mode is not ("INCREMENTAL" or "CUMULATIVE")))
            throw Fail("DEV_METER_BASIS_REQUIRED");
        if (p.Total is not null) _ = Quantity(p.Total, p.Meter?.Precision ?? 9);
        if (p.ClaimBasis is { } basis && (p.Kind != "DEVIATION" || p.Meter is null
            || basis.Profile != DeviationClaimRules.RelProfile(p.Meter.Profile) || basis.OccurrenceId == Guid.Empty
            || !Text(basis.Boundary) || !DeviationClaimRules.Pinned(s.BaselineVersion)
            || !DeviationClaimRules.Pinned(s.Configuration) || !DeviationClaimRules.Pinned(s.Site)))
            throw Fail("DEV_CLAIM_BASIS_INVALID");
    }

    internal static DeviationPolicyState Apply(DeviationPolicyState? prior, DeviationCommand c, Guid actor, DateTimeOffset now)
    {
        if ((prior?.Version ?? 0) != c.ExpectedVersion) throw Fail("DEV_VERSION_CHANGED", 412);
        if (prior is null && c.Action != "PROPOSE") throw Fail("OBJECT_FORBIDDEN", 403);
        var state = prior ?? new(c.ScopeId, actor, 0, 0, "", now, actor, c.Reason, null, null, null, null, false, null);
        var pending = state.Pending;
        switch (c.Action)
        {
            case "PROPOSE":
                var proposal = c.Proposal!;
                if (pending is not null) throw Fail("DEV_PENDING_DECISION", 409);
                if (proposal.DiscoveredAt > now) throw Fail("DEV_REAL_OCCURRENCE_REQUIRED");
                if (state.Exposure is { } existing && existing.Meter != proposal.Meter)
                    throw Fail("DEV_METER_MAPPING_REQUIRED");
                var next = checked(state.PolicyNumber + 1);
                state = state with { PolicyNumber = next, Pending = new(next, actor, now, proposal, []) };
                break;
            case "ENGINEERING" or "QUALITY" or "CUSTOMER":
                if (pending is null) throw Fail("DEV_PENDING_REQUIRED", 409);
                if (pending.Applicant == actor || pending.Assessments.Any(a => a.ActorId == actor))
                    throw Fail("DEV_INDEPENDENT_REVIEW_REQUIRED", 403);
                if (pending.Assessments.Any(a => a.Discipline == c.Action)) throw Fail("DEV_ASSESSMENT_EXISTS", 409);
                state = state with { Pending = pending with { Assessments = [.. pending.Assessments, new(c.Action, actor, c.Opinion!)] } };
                break;
            case "OPENING":
                if (pending?.Proposal.Meter is not { } meter || meter.ObservationOwnerId != actor)
                    throw Fail("DEV_OBSERVATION_OWNER_REQUIRED", 403);
                if (state.Exposure is not null) throw Fail("DEV_OPENING_EXISTS", 409);
                _ = Quantity(c.Opening!.Used, meter.Precision);
                _ = Quantity(c.Opening.Held, meter.Precision);
                state = state with { Exposure = new(meter, c.Opening, actor) };
                break;
            case "ACCEPT" or "REJECT":
                if (pending is null) throw Fail("DEV_PENDING_REQUIRED", 409);
                if (pending.Applicant == actor) throw Fail("DEV_INDEPENDENT_DECIDER_REQUIRED", 403);
                var decision = new DeviationDecision(pending, actor, now, c.Reason, c.Action == "ACCEPT"
                    ? pending.Proposal.From > now ? pending.Proposal.From : now : null);
                if (c.Action == "REJECT") { state = state with { Rejected = decision, Pending = null }; break; }
                var p = pending.Proposal;
                if (p.Meter is null || state.Exposure?.Meter != p.Meter || p.Total is null || p.From is null
                    || p.Until is null || p.Until <= now) throw Fail("DEV_POLICY_BASIS_REQUIRED");
                string[] disciplines = p.RequiresCustomer ? ["ENGINEERING", "QUALITY", "CUSTOMER"] : ["ENGINEERING", "QUALITY"];
                if (disciplines.Except(pending.Assessments.Select(a => a.Discipline)).Any()
                    || pending.Assessments.Any(a => a.Opinion.Verdict != "SUPPORTED")) throw Fail("DEV_PROFESSIONAL_CONFLICT");
                var balance = Quantity(p.Total, p.Meter.Precision) - Quantity(state.Exposure.Opening.Used, p.Meter.Precision)
                    - Quantity(state.Exposure.Opening.Held, p.Meter.Precision);
                state = state with { Accepted = decision, Pending = null, Balance = balance.ToString(CultureInfo.InvariantCulture), Stopped = false };
                break;
            case "STOP":
                if (state.Accepted is null || state.Stopped) throw Fail("DEV_ACTIVE_DECISION_REQUIRED", 409);
                state = state with { Stopped = true };
                break;
        }
        return state with { Version = checked(state.Version + 1), LastEvent = c.Action, RecordedAt = now, LastActor = actor, LastReason = c.Reason };
    }

    internal static DeviationApplicability Assess(DeviationPolicyState state, DeviationScope scope, DateTimeOffset now)
    {
        var decision = state.Accepted;
        var p = decision?.Policy.Proposal;
        var effective = !state.Stopped && decision?.EffectiveFrom <= now && now < p?.Until;
        var matches = effective && p is { Kind: "DEVIATION" } && p.Scope == scope && state.Balance is { } balance
            && decimal.Parse(balance, CultureInfo.InvariantCulture) > 0;
        return new(matches, "INDEPENDENT_AUTHORIZATION_REQUIRED", false,
            effective ? decision!.Policy.Number : null, effective ? state.Balance : null);
    }
}
