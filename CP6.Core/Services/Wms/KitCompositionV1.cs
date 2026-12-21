using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Wms;

internal static class KitCompositionV1
{
    internal const string Owner = "Main.Wms.KitPlan.v1";
    internal const string Instruction = "Main.Wms.KitInstruction.v1";
    internal const string Composition = "Main.Wms.KitComposition.v1";
    internal const string Baseline = "Main.Plm.EngineeringBaseline.v1";
    private static readonly Regex Wire = new(@"\A(0|[1-9][0-9]{0,12})(\.[0-9]{1,8})?\z", RegexOptions.NonBacktracking);
    private static readonly BigInteger Scale = 100000000;
    internal static OrderPriceCorrectionException Fail(string code, int status = 422) => new(code, status);
    internal static OrderPriceCorrectionException Hidden() => Fail("RESOURCE_NOT_FOUND", 404);
    internal static string Hash<T>(T value) => MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(value));
    internal static bool Text(string? s, int limit) => !string.IsNullOrWhiteSpace(s) && s.Length <= limit && s.Trim() == s && !s.Any(char.IsControl);
    internal static bool Digest(string? s) => s is { Length: 64 } && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static void Reference(KitRefV1? r, string owner = Owner)
    {
        if (r == null || r.Owner != owner || r.Id == Guid.Empty || !Text(r.Version, 64) || !Digest(r.Digest))
            throw Fail("KIT_REFERENCE_INVALID", 400);
    }
    internal static void Exact(EngineeringSourceRefV1? r, string owner)
    {
        if (r == null || r.Owner != owner || r.Id == Guid.Empty || !Digest(r.Digest)) throw Fail("KIT_SOURCE_INVALID");
        _ = UomProfileValuesV1.Revision(r.Version);
    }
    internal static BigInteger Number(string? value, bool zero = false)
    {
        if (value == null || !Wire.IsMatch(value)) throw Fail("KIT_QUANTITY_INVALID", 400);
        var parts = value.Split('.');
        var n = BigInteger.Parse(parts[0] + (parts.Length == 1 ? "" : parts[1]).PadRight(8, '0'), CultureInfo.InvariantCulture);
        if (!zero && n.IsZero) throw Fail("KIT_POSITIVE_QUANTITY_REQUIRED");
        return n;
    }
    internal static string Amount(BigInteger n)
    {
        var digits = n.ToString(CultureInfo.InvariantCulture).PadLeft(9, '0');
        if (n.Sign < 0 || digits.Length > 21) throw Fail("KIT_PRECISION_EXCEEDED");
        return digits.Insert(digits.Length - 8, ".").TrimEnd('0').TrimEnd('.');
    }
    private static BigInteger Convert(string quantity, KitUnitV1 unit, KitUnitV1 target)
    {
        foreach (var u in new[] { unit, target })
        {
            UomProfileValuesV1.Reference(u.Reference);
            UomProfileValuesV1.Validate(u.Profile);
            if (u.Profile.Enabled != true) throw Fail("KIT_UNIT_DISABLED");
        }
        if (target.Profile.Mode != "BASE" || (unit.Profile.Mode == "BASE" ? unit != target : unit.Profile.BaseRef != target.Reference))
            throw Fail("KIT_UNIT_MISMATCH");
        var normalized = Amount(Number(quantity));
        var value = UomProfileValuesV1.ConvertExact(normalized, unit.Profile, target.Profile);
        return Number(value.Contains('.') ? value.TrimEnd('0').TrimEnd('.') : value);
    }
    private static void Item(KitItemV1 item)
    {
        Exact(item.Engineering, EngineeringProductValuesV1.Owner);
        Exact(item.Specification, "Main.Quality.Specification.v1");
        InventoryIdentityValuesV1.Reference(item.Catalogue);
        Exact(new(item.Mapping.Owner, item.Mapping.Id, item.Mapping.Version, item.Mapping.Digest), EngineeringProductValuesV1.MappingOwner);
        if (item.Profile is not ("PART" or "KIT" or "DISCRETE") || item.Base.Profile.DimensionKey != "COUNT")
            throw Fail("PROFILE_NOT_SUPPORTED");
        if (!Text(item.Name, 512) || !Text(item.Product.Owner, 100) || !Text(item.Product.Id, 160) ||
            !Text(item.Product.Version, 100) || !Digest(item.Product.Digest) || !Text(item.Purpose.Id, 100) ||
            !Text(item.Purpose.Version, 64) || !Text(item.StockUnit.Id, 100) || !Text(item.StockUnit.Version, 64) ||
            item.Technical is not ({ Kind: "KNOWN", RevisionRef: not null, ApplicabilityRef: null }
                or { Kind: "NOT_APPLICABLE", RevisionRef: null, ApplicabilityRef: not null }))
            throw Fail("KIT_TECHNICAL_UNPROVEN");
    }
    internal static void Validate(KitRecipeV1 recipe)
    {
        Exact(recipe.Baseline, Baseline);
        Exact(recipe.Revision, EngineeringRevisionValuesV1.RevisionOwner);
        Exact(recipe.Configuration, EngineeringRevisionValuesV1.ConfigurationOwner);
        Exact(recipe.Site, EngineeringProductValuesV1.SiteOwner);
        Exact(recipe.Relation, EngineeringOutputRelationsValuesV1.Owner);
        Exact(recipe.Manufacturing, EngineeringManufacturingValuesV1.Owner);
        Exact(recipe.Mbom, EngineeringBomValuesV1.Owner);
        Exact(recipe.Routing, EngineeringRoutingValuesV1.Owner);
        var output = recipe.Output;
        var operations = recipe.TechnicalOperations.Select(x => x.OccurrenceId).ToHashSet();
        if (operations.Count != recipe.TechnicalOperations.Length || !operations.Contains(output.OperationId) ||
            recipe.TechnicalOperations.Any(x => x.Routing != recipe.Routing || x.OccurrenceId == Guid.Empty) ||
            !recipe.ReleaseRequirements.SequenceEqual(ReleaseUsePolicy.Required(recipe.Purpose)))
            throw Fail("KIT_TECHNICAL_UNPROVEN");
        foreach (var step in recipe.TechnicalOperations) Exact(step.Document, ControlledDocumentValuesV1.Owner);
        if (!Digest(recipe.ManifestDigest) || !Digest(recipe.BindingDigest) || recipe.Activity != "MANUFACTURE" ||
            recipe.Purpose != "PRODUCTION" || output.OperationId == Guid.Empty || output.OccurrenceId == Guid.Empty ||
            recipe.Inputs is not { Length: >= 1 and <= 200 } || !Text(output.QuantityBasis, 4000) ||
            !output.InputOccurrences.Order().SequenceEqual(recipe.Inputs.Select(x => x.OccurrenceId).Order()) ||
            output.InputOccurrences.Distinct().Count() != recipe.Inputs.Length)
            throw Fail("KIT_RELATION_INCOMPLETE");
        Item(output.Item);
        if (!SameRef(output.Item.Technical.RevisionRef, StockRef(recipe.Baseline))) throw Fail("KIT_OUTPUT_TECHNICAL_MISMATCH");
        _ = Convert(output.Quantity, output.Unit, output.Item.Base);
        _ = Number(output.Denominator);
        UomProfileValuesV1.Reference(output.DenominatorUnit.Reference);
        UomProfileValuesV1.Validate(output.DenominatorUnit.Profile);
        if (output.DenominatorUnit.Profile is not { Enabled: true, DimensionKey: "COUNT" })
            throw Fail("KIT_UNIT_MISMATCH");
        // 单输入的固定比以该输入为分母，不能只保存分母文本而忽略与原需求的矛盾。
        // 多个不同物料各按本行基准展开，不跨产品求和。替代按原解析的消耗关系换算。
        if (recipe.Inputs is [var single] && single.Resolution == null &&
            Convert(output.Denominator, output.DenominatorUnit, single.Item.Base) != Convert(single.Quantity, single.Unit, single.Item.Base))
            throw Fail("KIT_RATIO_MISMATCH");
        var products = new HashSet<Guid> { output.Item.Engineering.Id };
        foreach (var line in recipe.Inputs)
        {
            Item(line.Item);
            if (line.OccurrenceId == Guid.Empty || line.OccurrenceId == output.OccurrenceId ||
                !products.Add(line.Item.Engineering.Id) || SameRef(line.Item.Product, output.Item.Product) ||
                line.Item.Profile == "KIT" || line.Operations.Length == 0 || line.Operations.Any(id => !operations.Contains(id)))
                throw Fail("NESTED_KIT_UNSUPPORTED");
            if (!SameOwner(line.Item.Owner, output.Item.Owner) || !SameCode(line.Item.Purpose, output.Item.Purpose)) throw Fail("KIT_SCOPE_MISMATCH");
            if (line.Resolution is { } match)
            {
                Exact(match.Catalogue, ConfigurationSubstitutionStoreV1.Owner);
                var chosen = match.Candidates.SingleOrDefault(x => x.RuleId == match.SelectedRuleId);
                if (match.Status != "MATCH" || chosen?.Reason != "APPLICABLE" || chosen.Consumption is not [var supply] ||
                    supply.LossPerUnitNumerator != "0" || chosen.RuleId == Guid.Empty ||
                    supply.Material.Item != line.Item.Engineering || supply.Material.Unit != line.Unit.Reference ||
                    supply.Quantity != line.Quantity || chosen.BasisApproval == Guid.Empty)
                    throw Fail("KIT_SUBSTITUTION_UNPROVEN");
                Exact(chosen.BasisBom, EngineeringBomValuesV1.Owner);
            }
            else if (line.Required != line.Item.Engineering) throw Fail("KIT_SUBSTITUTION_REQUIRED");
            _ = Convert(line.Quantity, line.Unit, line.Item.Base);
        }
        for (var i = 0; i < recipe.Inputs.Length; i++)
        {
            var item = recipe.Inputs[i].Item;
            if (recipe.Inputs.Take(i).Any(x => SameRef(item.Product, x.Item.Product) && SameTechnical(item.Technical, x.Item.Technical)
                && SameCode(item.StockUnit, x.Item.StockUnit))) throw Fail("KIT_DUPLICATE_COMPONENT");
        }
    }
    internal static FulfilmentRefV1 StockRef(EngineeringSourceRefV1 r) => new(r.Owner, r.Id.ToString("D"), r.Version, r.Digest);
    internal sealed record Amounts(string Kit, string Basis, Dictionary<Guid, string> Components);
    internal static Amounts Quantities(KitRecipeV1 recipe, KitUnitV1 unit, string quantity)
    {
        Validate(recipe);
        var output = recipe.Output;
        var kit = Convert(quantity, unit, output.Item.Base);
        var basis = Convert(output.Quantity, output.Unit, output.Item.Base);
        if (kit % Scale != 0) throw Fail("KIT_WHOLE_UNITS_REQUIRED");
        var parts = new Dictionary<Guid, string>();
        foreach (var input in recipe.Inputs)
        {
            var required = Convert(input.Quantity, input.Unit, input.Item.Base);
            var exact = BigInteger.DivRem(kit * required, basis, out var remainder);
            if (remainder != 0 || exact <= 0) throw Fail("KIT_RECIPE_NOT_EXACT");
            var amount = Amount(exact);
            _ = Convert(amount, input.Item.Base, input.Item.Base);
            parts.Add(input.OccurrenceId, amount);
        }
        return new(Amount(kit), Amount(basis), parts);
    }

    internal static KitCompositionPlanV1 Plan(Guid id, KitOrderV1 order, KitRecipeV1 recipe, KitUnitV1 conversion,
        KitPlaceV1 destination, KitStockV1 stock, KitBirthV1? birth, string instructionVersion = "1")
    {
        var amounts = Quantities(recipe, conversion, order.Quantity);
        if (conversion.Reference != order.Unit || order.DestinationId != destination.Id || recipe.Site.Id != destination.SiteId ||
            stock.Manifest.ContentDigest != order.StockDigest || stock.Manifest.Coverage != "COMPLETE")
            throw Fail("KIT_STOCK_CHANGED", 412);
        var assemble = order.Direction == "ASSEMBLE";
        if (assemble ? order.Predecessor != null || birth != null :
            order.Direction != "DISASSEMBLE" || birth == null || birth.Composition != order.Predecessor)
            throw Fail("KIT_COMPOSITION_REQUIRED");
        var output = recipe.Output;
        var remaining = assemble ? amounts.Components.ToDictionary(k => k.Key, v => Number(v.Value))
            : new Dictionary<Guid, BigInteger> { [output.OccurrenceId] = Number(amounts.Kit) };
        var inputs = new List<KitInputV1>();
        var ends = new Dictionary<Guid, BigInteger>();
        foreach (var pick in order.Picks.OrderBy(p => p.RootId).ThenBy(p => Number(p.From, true)))
        {
            var from = Number(pick.From, true);
            var to = Number(pick.To);
            if (to <= from || from < ends.GetValueOrDefault(pick.RootId)) throw Fail("KIT_RANGE_OVERLAP");
            ends[pick.RootId] = to;
            var eligible = stock.Ranges.Where(x => x.PoolId == pick.PoolId && x.Root.RootId == pick.RootId &&
                x.OccurrenceId == pick.OccurrenceId && Number(x.From, true) <= from && Number(x.To) >= to).ToArray();
            if (eligible is not [var range] || !remaining.ContainsKey(pick.OccurrenceId) ||
                birth != null && (pick.RootId != birth.RootId || range.Root.Dimensions.Lot != birth.Lot ||
                    from < Number(birth.From, true) || to > Number(birth.To)))
                throw Fail("KIT_RANGE_UNPROVEN");
            var item = assemble ? recipe.Inputs.Single(x => x.OccurrenceId == pick.OccurrenceId).Item : output.Item;
            if (!Matches(item, range.Root.Dimensions, recipe.Site.Id)) throw Fail("KIT_DIMENSIONS_MISMATCH");
            var value = Amount(to - from);
            _ = Convert(value, item.Base, item.Base);
            remaining[pick.OccurrenceId] -= to - from;
            inputs.Add(new(pick, range.Place, range.Root, value));
        }
        if (remaining.Values.Any(n => n != 0)) throw Fail("KIT_LINE_QUANTITY_MISMATCH");
        KitReceiptPlanV1 Receipt(Guid occurrence, KitItemV1 item, string amount) =>
            new(occurrence, destination, item, amount, "K" + Hash(new { id, occurrence })[..24]);
        KitReceiptPlanV1[] outputs = assemble ? [Receipt(output.OccurrenceId, output.Item, amounts.Kit)]
            : recipe.Inputs.Select(x => Receipt(x.OccurrenceId, x.Item, amounts.Components[x.OccurrenceId])).ToArray();
        var physical = new KitRefV1(Instruction, id, instructionVersion, Hash(new { recipe.TenantId, recipe.EnvironmentId,
            id, instructionVersion, order, conversion, amounts, inputs, outputs }));
        return new(physical, amounts.Kit, amounts.Basis, conversion, stock.ActorId, stock.Manifest, inputs.ToArray(), outputs);
    }
    // 库存旧原件的标识是文本。只在比较处按 UUID 值对齐，保留原始字节及不透明业务码。
    private static bool SameId(string a, string b) => Text(a, 256) && Text(b, 256) &&
        (Guid.TryParse(a, out var id) ? id != Guid.Empty && Guid.TryParse(b, out var other) && id == other : a == b);
    private static bool SameRef(FulfilmentRefV1? a, FulfilmentRefV1? b) => a != null && b != null && SameId(a.Id, b.Id) &&
        Text(a.Owner, 100) && a.Owner == b.Owner && Text(a.Version, 100) && a.Version == b.Version && Digest(a.Digest) && a.Digest == b.Digest;
    private static bool SameCode(ReturnStockCodeV1 a, ReturnStockCodeV1 b) =>
        SameId(a.Id, b.Id) && Text(a.Version, 100) && a.Version == b.Version;
    private static bool SameOwner(ReturnStockOwnerV1 a, ReturnStockOwnerV1 b) =>
        Text(a.Kind, 100) && a.Kind == b.Kind && SameRef(a.Reference, b.Reference);
    private static bool SameTechnical(ReturnStockTechnicalV1 a, ReturnStockTechnicalV1 b) =>
        a.Kind == b.Kind && (a.Kind == "KNOWN" && a.ApplicabilityRef == null && b.ApplicabilityRef == null && SameRef(a.RevisionRef, b.RevisionRef)
            || a.Kind == "NOT_APPLICABLE" && a.RevisionRef == null && b.RevisionRef == null && SameRef(a.ApplicabilityRef, b.ApplicabilityRef));
    internal static bool Matches(KitItemV1 item, ReturnStockDimensionsV1 d, Guid site) =>
        d.SiteId == site && SameRef(d.ProductRef, item.Product) && SameTechnical(d.TechnicalIdentity, item.Technical) && SameOwner(d.Owner, item.Owner) &&
        SameCode(d.OriginPurposeRef, item.Purpose) && SameCode(d.BaseUomRef, item.StockUnit) && SameCode(d.PrecisionPolicyRef, item.Precision) &&
        d.SerialRef == null && d.HandlingUnitRef == null && d.Lot.Kind is "NOT_TRACKED" or "TRACKED";
}
