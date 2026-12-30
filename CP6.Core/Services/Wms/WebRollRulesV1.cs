using Inbound = CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

internal static partial class WebRollRulesV1
{
    internal static IReadOnlyList<Decision> Evaluate(Demand request, params Intake[] inputs)
    {
        var duplicates = DuplicateCoverage(inputs);
        return inputs.Select(input => input switch
            {
                Observation observation => new Decision(input.RollId, "QUARANTINED", "OBSERVATION_ONLY",
                    observation.ObservedLength),
                Exact roll when duplicates.Contains(roll.RollId) =>
                    new Decision(roll.RollId, "UNKNOWN", "DUPLICATE_COVERAGE"),
                Exact roll => Assess(request, roll),
                _ => new Decision(Guid.Empty, "QUARANTINED", "MISSING_SOURCE")
            })
            .OrderBy(r => r.Selection == null)
            .ThenBy(r => r.RequiredSlit)
            .ThenBy(r => r.Balance?.RemainingM)
            .ThenBy(r => r.WidthMm) // 同一需求下，合格宽度均不小于需求宽度。
            .ThenBy(r => r.RollId)
            .ToArray();
    }

    // 再判整批，不能拿相邻候选替换原选择。跨次读取的不可变区间按值逐项比较。
    internal static bool IsCurrent(Selection previous, Demand request, params Intake[] inputs)
    {
        if (previous?.Request != request || previous?.Identity == null || previous.Mapped.IsDefault ||
            previous.Physical.IsDefault || previous.Free.IsDefault) return false;
        var next = Evaluate(request, inputs).FirstOrDefault(r => r.RollId == previous.Identity.RollId)?.Selection;
        return next != null && next.Identity == previous.Identity &&
            next.Numerator == previous.Numerator && next.Denominator == previous.Denominator &&
            next.Mapped.SequenceEqual(previous.Mapped) && next.Physical.SequenceEqual(previous.Physical) &&
            next.Free.SequenceEqual(previous.Free);
    }

    // 先排除所有冲突方，不能因输入顺序、某一方失联或耗尽就认另一方为唯一来源。
    private static HashSet<Guid> DuplicateCoverage(Intake[] inputs)
    {
        var duplicates = inputs.OfType<Intake>().GroupBy(i => i.RollId)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var rolls = inputs.OfType<Exact>().Where(x => x.Identity?.Source != null).ToArray();
        void Check<TKey>(Func<Source, TKey> key)
        {
            foreach (var group in rolls.GroupBy(x => (x.Identity.Source.Scope, Key: key(x.Identity.Source))))
                if (group.Count() > 1) duplicates.UnionWith(group.Select(x => x.RollId));
        }

        Check(s => (s.Producer, s.PhysicalKey));
        Check(s => (s.Receipt?.Id, s.LineKey));
        Check(s => s.MovementId);
        Check(s => s.RootId);
        return duplicates;
    }

    private static bool ValidScope(Scope? scope) =>
        scope != null && scope.TenantId != Guid.Empty && scope.EnvironmentId != Guid.Empty;

    private static bool ValidRef(Reference? value) => value != null && value.Id != Guid.Empty &&
        Inbound.Text(value.Owner, 128) && Inbound.Version(value.Version) && Inbound.Digest(value.Digest);

    private static bool ValidDimensions(Dimensions? value) => value?.BaseUom != null &&
        Millimetres(value.BaseUom.Id) != 0 && Inbound.Version(value.BaseUom.Version) &&
        ValidRef(value.Product) && ValidRef(value.Technical) && ValidRef(value.Owner);

    private static bool ValidMaterial(Material? value)
    {
        if (value == null || !Inbound.Text(value.Specification, 512) || !Inbound.Text(value.Direction, 128)) return false;
        return value.Kind switch
        {
            "PAPER" => value.Paper == null || Inbound.Text(value.Paper.Grade, 128) &&
                value.Paper.BasisWeight > 0 && Fits(value.Paper.BasisWeight),
            "FILM" or "FOIL" or "TEXTILE" => value.Paper == null,
            _ => false
        };
    }

    private static bool ValidSource(Source? source) => source != null && ValidScope(source.Scope) &&
        Inbound.Text(source.Producer, 128) && Inbound.Text(source.PhysicalKey, 512) &&
        ValidRef(source.Receipt) && source.Receipt.Owner == Inbound.Owner && Inbound.Text(source.LineKey, 512) &&
        source.MovementId != Guid.Empty && source.RootId != Guid.Empty && ValidDimensions(source.Dimensions) &&
        source.Quantity > 0 && IsQuantity(source.Quantity);

    private static bool ValidProfile(Identity identity)
    {
        var p = identity.Profile;
        return p is { Kind: "WEB_ROLL_LENGTH", UniformWidth: true } && ValidRef(p.Approval) &&
            ValidRef(identity.Mapping) && identity.Mapping.Owner == p.MappingOwner &&
            ValidRef(identity.Purpose) && p.BaseUom == identity.Source.Dimensions.BaseUom &&
            identity.MeasurementCut != Guid.Empty && identity.MeasuredAt != default &&
            ValidMaterial(identity.Material) && identity.Material == p.Required &&
            identity.Width is { Value: > 0 } && identity.Width.Unit == p.WidthUom &&
            Fits(identity.Width.Value, p.WidthScale) && ConvertMeasure(identity.Width, "MM") is > 0 &&
            identity.OriginalLength is { Value: > 0 } && identity.OriginalLength.Unit == p.LengthUom &&
            Fits(identity.OriginalLength.Value, p.LengthScale);
    }

    private static bool ValidDemand(Demand? demand) => demand != null && ValidScope(demand.Scope) &&
        demand.CutId != Guid.Empty && demand.LocationId != Guid.Empty && ValidRef(demand.DemandRef) &&
        ValidRef(demand.Purpose) && ValidRef(demand.Rule) && ValidRef(demand.Profile) &&
        ValidDimensions(demand.Dimensions) && ValidMaterial(demand.Material) &&
        ConvertMeasure(demand.Width, "MM") is > 0 && ConvertMeasure(demand.Length, "M") is > 0;

    private static Decision Assess(Demand request, Exact roll)
    {
        Decision Quarantine(string reason) => new(roll.RollId, "QUARANTINED", reason);
        Decision Unknown(string reason) => new(roll.RollId, "UNKNOWN", reason);
        Decision Exclude(string reason) => new(roll.RollId, "EXCLUDED", reason);

        var id = roll.Identity;
        if (roll.RollId == Guid.Empty || id == null || id.RollId != roll.RollId || !ValidSource(id.Source) ||
            roll.Inbound != id.Source) return Quarantine("SOURCE");
        if (!ValidProfile(id)) return Quarantine("PROFILE");
        if (!ValidMapping(id, roll.Map)) return Quarantine("MAPPING");
        if (!ValidDemand(request)) return Unknown("DEMAND");
        if (id.Source.Scope != request.Scope) return Exclude("SCOPE");

        var facts = roll.Facts;
        if (facts == null || facts.Subject != id || facts.Request != request) return Unknown("CURRENT_CUT");
        if (facts.Authorized == false) return Exclude("UNAUTHORIZED");
        if (facts.SourceVerified == false) return Quarantine("SOURCE");
        if (facts.ApprovalCurrent == false) return Exclude("REVOKED");
        if (facts.Authorized == null || facts.SourceVerified == null || facts.ApprovalCurrent == null)
            return Unknown("AUTHORITY");
        if (id.Purpose != request.Purpose) return Exclude("PURPOSE");
        if (id.Source.Dimensions.Owner != request.Dimensions.Owner || facts.OwnerAllowed == false)
            return Exclude("OWNER");
        if (id.Profile.Approval != request.Profile || id.Source.Dimensions != request.Dimensions ||
            facts.TechnicalAllowed == false) return Exclude("TECHNICAL");
        if (ConvertMeasure(request.Width, id.Profile.WidthUom) is not decimal demandWidth ||
            !Fits(demandWidth, id.Profile.WidthScale) ||
            ConvertMeasure(request.Length, id.Profile.LengthUom) is not decimal demandLength ||
            !Fits(demandLength, id.Profile.LengthScale)) return Unknown("DEMAND_PRECISION");
        if (id.Material.Direction != request.Material.Direction) return Exclude("DIRECTION");
        if (id.Material != request.Material) return Exclude("MATERIAL");
        if (facts.QualityAllowed == false) return Exclude("QUALITY");
        if (facts.LocationId == Guid.Empty) return Unknown("LOCATION");
        if (facts.LocationId != request.LocationId || facts.LocationAllowed == false) return Exclude("LOCATION");
        if (facts.QualityAllowed == null || facts.LocationAllowed == null || facts.OwnerAllowed == null ||
            facts.TechnicalAllowed == null) return Unknown("RESTRICTIONS");

        var map = roll.Map!;
        var balance = CurrentBalance(id, map, facts.Physical, facts.Free);
        if (balance == null) return Unknown("CURRENT_QUANTITY");
        var width = ConvertMeasure(id.Width, "MM")!.Value;
        var requiredWidth = ConvertMeasure(request.Width, "MM")!.Value;
        var result = new Decision(roll.RollId, "EXCLUDED", "EXHAUSTED", Identity: id, WidthMm: width, Balance: balance);
        if (balance.RemainingM == 0) return result;
        if (width < requiredWidth) return result with { Reason = "TOO_NARROW" };
        var slit = width > requiredWidth;
        if (slit && !request.AllowSlit) return result with { Reason = "SLIT_FORBIDDEN" };
        if (balance.AvailableM < ConvertMeasure(request.Length, "M")) return result with { Reason = "INSUFFICIENT_AVAILABLE" };

        return result with
        {
            Status = "MATCH", Reason = slit ? "REQUIRED_SLIT" : "DIRECT", RequiredSlit = slit,
            Selection = new(request, id, map.Numerator, map.Denominator, map.Spans, facts.Physical!.Spans, facts.Free!.Spans)
        };
    }
}
