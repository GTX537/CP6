using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using static CP6.Core.Services.Erp.SheetPriceProfileCatalogV1;

namespace CP6.Core.Services.Erp;

internal static class EstimateSheetPriceValuesV2
{
    internal const string CoverageBasis = "WHOLE_SHEET_COMPOSITION";
    internal static readonly EstimateMaterialCoverageV2 WholeSheet = new("PAPER_SHEET", "WHOLE_SHEET", "WHOLE_SHEET", CoverageBasis);

    internal static OrderPriceCorrectionException Failure(string code, int status = 409) => new(code, status);

    internal static string SelectorDigest(EstimatePriceLookupCriteriaV2 criteria) => CommercialCanonicalV1.Digest("EST-SELECTOR-2", criteria);

    internal static bool Reference(EstimatePriceSourceRefV2? value) => value is not null && Key(value.Owner) && Key(value.Id) &&
        Key(value.Version) && Digest(value.Digest) && Key(value.Purpose);

    private static bool Key(string? value) => Code(value, 128) && value!.IsNormalized();

    private static bool Binding(EstimatePriceBindingRefV2? value) =>
        value is { BindingId: var id } && id != Guid.Empty && Digest(value.Digest);

    internal static EstimatePriceLookupV2 ValidateLookup(EstimatePriceLookupV2? lookup)
    {
        var criteria = lookup?.Criteria;
        var material = criteria?.Material;
        var roles = lookup?.DependencyRoles;
        if (lookup is null || criteria is null || material is null || roles is null ||
            lookup.EstimateId == Guid.Empty || !Code(lookup.LegalEntityKey, 64) || !Code(lookup.BaseCd, 10) ||
            criteria.SchemaVersion != "EST-SELECTOR/2" || criteria.BasisDate == default ||
            criteria.CustomerBpId is null || criteria.CustomerBpId == Guid.Empty ||
            criteria.ProductType is not ("STANDARD" or "CUSTOM_MAKE" or "PURCHASE_ONLY" or "SERVICE" or "UNKNOWN") ||
            criteria.Text is not null || (criteria.SourceOwner is null) != (criteria.SourceKey is null) ||
            criteria.SourceOwner is not null && (!Key(criteria.SourceOwner) || !Key(criteria.SourceKey)) ||
            (criteria.ProductKey is null) != (criteria.ProductReference is null) ||
            criteria.ProductKey is not null && (!Key(criteria.ProductKey) || !Reference(criteria.ProductReference)) ||
            !Key(criteria.MeasureUnit) || !Key(criteria.OutputUnit) || !Key(criteria.Currency) ||
            criteria.Quantities is not { Length: > 0 and <= 8 } || material.MaterialId == Guid.Empty ||
            material.Identity is not { } identity || !Code(identity.DisplayName, 1000) ||
            !Composition(criteria.PaperComposition))
            throw Failure("EST_PRICE_SELECTOR_INVALID", 400);
        if (criteria.Profile != WholeSheet.Profile || criteria.MaterialCoverage != WholeSheet)
            throw Failure("PAPER_PRICE_COVERAGE_UNSUPPORTED", 422);

        // 价格不能替工程或用量 Owner 签署支持。这样的角色须由相应参与者另办。
        if (identity.Kind != "OWNER_REFERENCE" || identity.DeclaredReason is not null ||
            material.UsageBinding is not null || material.Position is not null || roles.Usage is not null || roles.Engineering is not null)
            throw Failure("PAPER_PRICE_COVERAGE_UNPROVEN", 422);

        var required = new[] { roles.Currency, roles.MeasureUnit, roles.OutputUnit, roles.Material };
        if (!required.All(Binding) || identity.MaterialBinding != roles.Material ||
            lookup.Dependencies is not { Length: > 0 and <= 4 } ||
            lookup.Dependencies.Any(x => x is null || !Binding(x.Binding) || !Reference(x.Source)) ||
            lookup.Dependencies.Select(x => x.Binding.BindingId).Distinct().Count() != lookup.Dependencies.Length ||
            !required.ToHashSet().SetEquals(lookup.Dependencies.Select(x => x.Binding)))
            throw Failure("EST_PRICE_DEPENDENCIES_INVALID", 400);

        var quantities = criteria.Quantities.Select(text => EstUnits(text, positive: true)).ToArray();
        if (quantities.Distinct().Count() != quantities.Length) throw Failure("EST_PRICE_QUANTITIES_INVALID", 400);
        return lookup with { Dependencies = lookup.Dependencies.OrderBy(x => x.Binding.BindingId).ToArray() };
    }

    internal static bool Composition(EstimatePaperCompositionV2? c) => c is not null && Code(c.SheetFlute, 4) &&
        new[] { c.PaperCdF, c.PrintCdF, c.EmbossCdF, c.PaperCdC, c.PrintCdC, c.EmbossCdC, c.PaperCdB,
            c.PrintCdB, c.EmbossCdB }.All(x => Code(x, 20));

    internal static EstimatePaperCompositionV2 CompositionOf(SheetPriceKeyV1 k) => new(k.SheetFlute, k.PaperCdF, k.PrintCdF,
        k.EmbossCdF, k.PaperCdC, k.PrintCdC, k.EmbossCdC, k.PaperCdB, k.PrintCdB, k.EmbossCdB);

    internal static bool ScaleFits(int priceScale) => priceScale is >= 0 and <= 12;

    internal static BigInteger PriceUnits(string? text, int scale)
    {
        if (scale is < 0 or > 18 || !TryUnits(text, scale, out var result))
            throw Failure("PRICE_PRECISION_UNSUPPORTED", 422);
        return result;
    }

    internal static BigInteger EstUnits(string? text, bool positive = false, bool isRate = false)
    {
        if (TryUnits(text, 12, out var units) && (!positive || units > 0) &&
            units <= BigInteger.Pow(10, isRate ? 23 : 21))
            return units;
        if (TryUnits(text, 18, out _) && FractionDigits(text!) > 12)
            throw Failure("EST_PRICE_PRECISION_UNSUPPORTED", 422);
        throw Failure("EST_PRICE_DECIMAL_INVALID", 422);
    }

    private static int FractionDigits(string text) =>
        text.IndexOf('.') is var point && point >= 0 ? text.Length - point - 1 : 0;

    private static bool TryUnits(string? text, int scale, out BigInteger units)
    {
        units = BigInteger.Zero;
        if (text is not { Length: > 0 and <= 37 }) return false;
        var point = text.IndexOf('.');
        var whole = point < 0 ? text.Length : point;
        var fraction = FractionDigits(text);
        if (whole is < 1 or > 18 || (whole != 1 && text[0] == '0') || fraction > scale ||
            (point >= 0 && (fraction == 0 || text[^1] == '0'))) return false;
        var digits = text.Replace(".", "", StringComparison.Ordinal);
        if (digits.Length != whole + fraction || !digits.All(char.IsAsciiDigit)) return false;
        units = BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture) * BigInteger.Pow(10, scale - fraction);
        return true;
    }

    private static BigInteger Round(BigInteger numerator, int removed)
    {
        var divisor = BigInteger.Pow(10, removed);
        var rounded = BigInteger.DivRem(numerator, divisor, out var remainder);
        var tie = (2 * remainder).CompareTo(divisor);
        return tie > 0 || tie == 0 && !rounded.IsEven ? rounded + 1 : rounded;
    }

    private static string Format(BigInteger units, int scale)
    {
        var digits = units.ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
        return digits.Insert(digits.Length - scale, ".").TrimEnd('0').TrimEnd('.');
    }

    internal static EstimateSheetPriceTierV2[] Calculate(string[] quantities, EstimateSheetPriceLineV2[] lines,
        EstimatePaperPriceReadV2[] prices)
    {
        return quantities.Select(text =>
        {
            var quantity = EstUnits(text, positive: true);
            var total = BigInteger.Zero;
            var costs = lines.Select((line, index) =>
            {
                var usage = EstUnits(line.Usage, positive: true);
                var exactUsage = line.UsageMode == "PER_OUTPUT" ? usage * quantity : usage * BigInteger.Pow(10, 12);
                var rate = EstUnits(prices[index].Rate.Amount, isRate: true);
                var lineCost = Round(exactUsage * rate, 30);
                total += lineCost;
                return new EstimateSheetPriceTierLineV2(line.Lookup.Criteria.Material!.MaterialId,
                    Format(Round(exactUsage, 12), 12), Format(lineCost, 6));
            }).ToArray();
            if (total > BigInteger.Pow(10, 24) - 1) throw Failure("AMOUNT_OVERFLOW", 422);
            return new EstimateSheetPriceTierV2(text, Format(total, 6), costs);
        }).ToArray();
    }

    internal static byte[] Intent(Guid actor, EstimateSheetPriceCalculateV2 command) =>
        CommercialCanonicalV1.Data(new { actor, command.EstimateId, command.ExpectedMaterialIds, materials = command.Materials.Select(x => new
        {
            x.BindingId, x.Lookup, x.ExpectedMaterialCoverage, x.UsageMode, x.Usage, x.UsageReason,
            ticketDigest = RawDigest(x.LookupTicket)
        }).ToArray() });

    internal static T Freeze<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(
        value, CommercialCanonicalV1.Json), CommercialCanonicalV1.Json)!;
}
