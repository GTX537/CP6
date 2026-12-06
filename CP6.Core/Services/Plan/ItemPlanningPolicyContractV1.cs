using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plan;

namespace CP6.Core.Services.Plan;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ItemPlanningPolicyScopeV1(EngineeringSourceRefV1 Product, EngineeringSourceRefV1 Site,
    EngineeringMappingRefV1 Mapping, EngineeringRevisionRefV1 Revision, EngineeringRevisionRefV1 Configuration,
    UomProfileRefV1 Unit, string UnitBindingVersion, string UnitBindingDigest, string Purpose, string Activity, string Source);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ItemPlanningPolicyDraftV1(ItemPlanningPolicyScopeV1 Scope, DateTimeOffset From, DateTimeOffset? Until,
    int? MakeOrBuy,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal? LeadDays,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal? SafetyStock,
    int? LotRule,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal? MoqQty,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] decimal? MultipleQty);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ItemPlanningPolicySaveV1(Guid OperationId, [property: JsonRequired] Guid? ExpectedControl,
    ItemPlanningPolicyDraftV1 Draft);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ItemPlanningPolicyFreezeV1(Guid OperationId, Guid DraftId, Guid ExpectedControl, Guid? Replaces);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ItemPlanningPolicyPointV1(ItemPlanningPolicyScopeV1 Scope, DateTimeOffset At);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ItemPlanningPolicyRunV1(Guid OperationId, ItemPlanningPolicyPointV1 Point, Guid ExpectedVersion, Guid ExpectedControl);

public sealed record ItemPlanningPolicyVersionV1(Guid Id, string State, string ItemCd, ItemPlanningPolicyDraftV1 Content,
    Guid? PreviousControl, Guid? DraftId, Guid? Replaces, DateTimeOffset RecordedAt);

public sealed record ItemPlanningPolicyResolutionV1(string Status, string? Reason = null,
    ItemPlanningPolicyVersionV1? Version = null, Guid? Control = null,
    DateTimeOffset? EffectiveFrom = null, DateTimeOffset? EffectiveUntil = null)
{
    public bool IsExecutionPermit => false;
}

public sealed record ItemPlanningPolicyReceiptV1(Guid OperationId, string Kind, Guid VersionId,
    Guid? Control, DateTimeOffset? At = null, Guid? DraftId = null);

public sealed record ItemPlanningPolicyBasisV1(string ItemCd, string SiteCode, string UnitCode, ItemPlanningPolicyScopeV1 Scope);

internal static class ItemPlanningPolicyRulesV1
{
    internal const string NotVisible = "PLAN_POLICY_NOT_FOUND";
    internal const string Invalid = "PLAN_POLICY_INVALID";

    internal static OrderPriceCorrectionException Error(string code, int status) => new(code, status);

    internal static void Validate(ItemPlanningPolicyScopeV1? scope)
    {
        if (scope is not { Product: { } product, Site: { } site, Mapping: { } mapping, Revision: { } revision,
                Configuration: { } configuration, Unit: { } unit }
            || !Ref(product.Owner, product.Id, product.Version, product.Digest)
            || !Ref(site.Owner, site.Id, site.Version, site.Digest)
            || !Ref(mapping.Owner, mapping.Id, mapping.Version, mapping.Digest)
            || !Ref(revision.Owner, revision.Id, revision.Version, revision.Digest)
            || !Ref(configuration.Owner, configuration.Id, configuration.Version, configuration.Digest)
            || !Ref(unit.Owner, unit.Id, unit.Version, unit.Digest)
            || !Text(scope.UnitBindingVersion, 64) || !EngineeringProductValuesV1.ValidDigest(scope.UnitBindingDigest)
            || !Text(scope.Purpose, 80) || !Text(scope.Activity, 80) || !Text(scope.Source, 128))
            throw Error(Invalid, 400);
    }

    private static bool Ref(string? owner, Guid id, string? version, string? digest) =>
        id != Guid.Empty && Text(owner, 128) && Text(version, 64) && EngineeringProductValuesV1.ValidDigest(digest);

    private static bool Text(string? value, int max) => value is { Length: > 0 } && value.Length <= max
        && value == value.Trim() && !value.Any(char.IsControl);

    internal static string ScopeKey(ItemPlanningPolicyScopeV1 scope) => MainOwnerOperationJournalV1.Digest(
        MainOwnerOperationJournalV1.Encode(new { Product = scope.Product.Id, Site = scope.Site.Id,
            scope.Revision, scope.Configuration, Unit = scope.Unit.Id, scope.Purpose, scope.Activity, scope.Source }));

    internal static DateTimeOffset Normalize(DateTimeOffset date)
    {
        if (date == default || date == DateTimeOffset.MaxValue || date.Ticks % 10 != 0)
            throw Error(Invalid, 400);
        return date.ToUniversalTime();
    }

    internal static ItemPlanningPolicyDraftV1 Normalize(ItemPlanningPolicyDraftV1? draft)
    {
        if (draft == null) throw Error(Invalid, 400);
        Validate(draft.Scope);
        var from = Normalize(draft.From);
        var until = draft.Until is { } end ? Normalize(end) : (DateTimeOffset?)null;
        if (until <= from || !Quantity(draft.SafetyStock) || !Quantity(draft.LeadDays)
            || !Quantity(draft.MoqQty) || !Quantity(draft.MultipleQty))
            throw Error(Invalid, 400);
        return draft with { From = from, Until = until };
    }

    private static bool Quantity(decimal? value) => value is null || value is >= 0 and < 10_000_000_000_000m
        && decimal.Round(value.Value, 8) == value;

    internal static bool FitsUnit(ItemPlanningPolicyDraftV1 draft, int scale) =>
        new[] { draft.SafetyStock, draft.MoqQty, draft.MultipleQty }.All(value =>
            value is null || decimal.Round(value.Value, Math.Min(scale, 8)) == value);

    internal static string? Missing(ItemPlanningPolicyDraftV1 draft)
    {
        if (draft.MakeOrBuy is not ((int)PlanMakeOrBuy.Make or (int)PlanMakeOrBuy.Buy)) return "PLAN_POLICY_MODE_REQUIRED";
        if (draft.LeadDays == null) return "PLAN_POLICY_LEAD_REQUIRED";
        if (draft.SafetyStock == null) return "PLAN_POLICY_SAFETY_STOCK_REQUIRED";
        return draft.LotRule switch
        {
            (int)PlanLotRule.LotForLot => null,
            (int)PlanLotRule.Moq when draft.MoqQty > 0 => null,
            (int)PlanLotRule.Multiple or (int)PlanLotRule.RoundRoll when draft.MultipleQty > 0 => null,
            _ => "PLAN_POLICY_LOT_REQUIRED"
        };
    }

    internal sealed record Segment(Guid VersionId, DateTimeOffset From, DateTimeOffset? Until)
    {
        internal bool Contains(DateTimeOffset at) => From <= at && (Until == null || at < Until);
        internal bool Overlaps(Segment other) => (Until == null || other.From < Until)
            && (other.Until == null || From < other.Until);
    }

    internal static Segment[] Apply(Segment[] previous, Segment next, Guid? replaces)
    {
        if (HasOverlap(previous)) throw Error("PLAN_POLICY_CONFLICT", 409);
        var overlaps = previous.Where(segment => segment.Overlaps(next)).ToArray();
        if (overlaps.Length == 0 && replaces == null)
            return [.. previous, next];
        if (overlaps.Length != 1 || overlaps[0].VersionId != replaces)
            throw Error("PLAN_POLICY_CONFLICT", 409);

        var old = overlaps[0];
        var result = previous.Where(segment => segment != old).ToList();
        if (old.From < next.From) result.Add(old with { Until = next.From });
        if (next.Until is { } until && (old.Until == null || until < old.Until))
            result.Add(old with { From = until });
        result.Add(next);
        return result.OrderBy(segment => segment.From).ToArray();
    }

    private static bool HasOverlap(Segment[] segments)
    {
        var ordered = segments.OrderBy(segment => segment.From).ToArray();
        return ordered.Zip(ordered.Skip(1)).Any(pair => pair.First.Overlaps(pair.Second));
    }
}
