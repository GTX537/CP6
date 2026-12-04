using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.Extensions.Configuration;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SheetPriceProductBindingV1(EngineeringSourceRefV1 Reference, string UnitBindingVersion,
    CurrencyPolicyRefV1 CurrencyPolicyRef);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SheetPriceProfileDefinitionV1(string ProfileId, string Revision, string ControlRevision,
    SheetPriceScopeV1 Scope, DateOnly ApplicableFrom, DateOnly? ApplicableTo, string[] AllowedFormatVersions,
    CurrencyPolicyRefV1 CurrencyRef, CurrencyPolicyRefV1 CurrencyPolicyRef, UomProfileRefV1 MeasureUnitRef,
    SheetPriceOutputPolicyV1 OutputUnitPolicy, string ProductMode, SheetPriceProductBindingV1[] ProductBindings,
    string? CompositionReason, SheetPriceQuantityPolicyV1 QuantityPolicy, SheetPriceWindowPolicyV1 WindowPolicy,
    SheetPriceZeroPolicyV1 ZeroPolicy, Dictionary<string, EngineeringSourceRefV1> Papers,
    string[] SalesStaff, string[] Flutes, string[] PrintCodes, string[] EmbossCodes);

internal sealed class SheetPriceProfileCatalogV1(CP6Context db, IConfiguration configuration)
{
    internal const string FormatVersion = "PRICE-13-XLSX-1";
    internal static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal sealed record Profile(SheetPriceProfileDefinitionV1 Definition, SheetPriceProfileSnapshotV1 Snapshot,
        IReadOnlySet<string> VerifiedPapers);
    internal sealed record Result(Profile[] Profiles, SheetPriceIssueV1[] Issues, SheetPriceSourceV1? FilePolicy,
        SheetPriceWorkbookLimitsV1? Limits);
    private sealed record FileBudget(string Revision, int MaxParts, long MaxExpandedBytes, int MaxSheets,
        int MaxRows, int MaxCells, int MaxSharedStrings);

    internal bool ConfigurationUnchanged(SheetPriceProfileSnapshotV1 snapshot)
    {
        var profiles = configuration.GetSection("SheetPricePreflight:Profiles").GetChildren().Take(101)
            .Select(item => (Raw: item.Value, Value: Decode<SheetPriceProfileDefinitionV1>(item.Value))).ToArray();
        var current = profiles.Where(item => item.Value?.Scope == snapshot.Scope && item.Value.ProfileId == snapshot.ProfileRef.ProfileId)
            .Select(item => item.Raw).ToArray();
        return profiles.Length <= 100 && current.Length == 1 && current[0] == snapshot.RawOwnerBody
            && snapshot.DependencyHeadVector.Any(source => source.Owner == "Main.File.PriceWorkbookPolicy.v1"
                && source.OriginalJson == configuration["FileContent:PriceWorkbookV1"]);
    }

    internal async Task<Result> Read(OperationsAccessV1 access, SheetPriceScopeV1 scope, DateOnly basisDate,
        string formatVersion, string baseVersion, CancellationToken ct)
    {
        // 来源配置由部署侧交付的原 JSON 固定，缺配置时维持未证状态。请求只能引用完整版本。
        var fileBody = configuration["FileContent:PriceWorkbookV1"];
        var budget = Decode<FileBudget>(fileBody);
        var limits = budget is null ? null : new SheetPriceWorkbookLimitsV1(budget.MaxParts, budget.MaxExpandedBytes,
            budget.MaxSheets, budget.MaxRows, budget.MaxCells, budget.MaxSharedStrings);
        if (limits?.IsValid != true || !Revision(budget?.Revision))
            return new([], [new("file", "FILE_POLICY_UNPROVEN")], null, null);
        var file = new SheetPriceSourceV1("Main.File.PriceWorkbookPolicy.v1", "PRICE-13", budget!.Revision, RawDigest(fileBody!), fileBody!);

        var definitions = configuration.GetSection("SheetPricePreflight:Profiles").GetChildren().Take(101)
            .Select(x => (Raw: x.Value, Definition: Decode<SheetPriceProfileDefinitionV1>(x.Value))).ToArray();
        if (definitions.Length > 100) return new([], [new("profiles", "PROFILE_CATALOG_UNPROVEN")], file, limits);
        var candidates = definitions.Where(x => x.Definition is { } definition && definition.Scope == scope
            && definition.ApplicableFrom <= basisDate && (definition.ApplicableTo is null || basisDate <= definition.ApplicableTo)
            && definition.AllowedFormatVersions?.Contains(formatVersion, StringComparer.Ordinal) == true).ToArray();
        var profiles = new List<Profile>();
        var issues = new List<SheetPriceIssueV1>();
        var currencyStore = new CurrencyPolicyStoreV1(db);
        var unitStore = new UomProfileStoreV1(db);
        if (candidates.Length > 0)
        {
            await currencyStore.Fence(false, ct);
            await unitStore.Fence(false, ct);
        }
        foreach (var group in candidates.GroupBy(x => x.Definition!.ProfileId, StringComparer.Ordinal))
        {
            if (group.Count() != 1)
            {
                issues.Add(new("profiles", "PROFILE_VERSION_AMBIGUOUS"));
                continue;
            }
            var (raw, definition) = group.Single();
            try { profiles.Add(await ReadProfile(access, currencyStore, unitStore, definition!, raw!, file, baseVersion, basisDate, ct)); }
            catch (OrderPriceCorrectionException error) when (error.Status is 400 or 403 or 404 or 409 or 412 or 422)
            {
                issues.Add(new("profiles", "PROFILE_SOURCE_UNPROVEN"));
            }
        }
        if (profiles.Count == 0 && issues.Count == 0) issues.Add(new("profiles", "PROFILE_UNPROVEN"));
        return new(profiles.OrderBy(x => x.Snapshot.ProfileRef.ProfileId, StringComparer.Ordinal).ToArray(),
            issues.Distinct().OrderBy(x => x.Code, StringComparer.Ordinal).ToArray(), file, limits);
    }

    private async Task<Profile> ReadProfile(OperationsAccessV1 access, CurrencyPolicyStoreV1 currencyStore, UomProfileStoreV1 unitStore,
        SheetPriceProfileDefinitionV1 definition, string raw, SheetPriceSourceV1 file, string baseVersion, DateOnly date, CancellationToken ct)
    {
        Validate(definition, date);
        var sources = new List<SheetPriceSourceV1> { file };
        var currencyAccess = await access.SourceAsync(OperationsOwnerV1.CurrencyPolicy, ct);
        var currency = await CurrencyPolicyOwnerV1.CurrentExact(currencyAccess, currencyStore, definition.CurrencyRef, ct);
        var policy = definition.CurrencyPolicyRef == definition.CurrencyRef ? currency :
            await CurrencyPolicyOwnerV1.CurrentExact(currencyAccess, currencyStore, definition.CurrencyPolicyRef, ct);
        if (currency.Policy.Code != policy.Policy.Code || policy.Policy.PriceDigits is not (>= 0 and <= 18)) throw Unproven();
        foreach (var item in new[] { currency, policy }.DistinctBy(x => x.Reference))
            sources.Add(new(item.Reference.Owner, item.Reference.Id.ToString("D"), item.Reference.Version, item.Reference.Digest, item.OriginalJson));

        var units = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        var unitReads = new Dictionary<UomProfileRefV1, UomProfileVersionV1>();
        async Task<UomProfileVersionV1> ReadUnit(UomProfileRefV1 reference)
        {
            if (unitReads.TryGetValue(reference, out var value)) return value;
            value = await UomProfileOwnerV1.CurrentExact(units, unitStore, reference, ct);
            unitReads.Add(reference, value);
            sources.Add(new(reference.Owner, reference.Id.ToString("D"), reference.Version, reference.Digest, value.OriginalJson));
            return value;
        }
        var measure = await ReadUnit(definition.MeasureUnitRef);
        foreach (var unitRef in new[] { definition.OutputUnitPolicy.UnitSourceRef, definition.QuantityPolicy.OutputQuantityUnitRef })
            if (unitRef is not null) await ReadUnit(unitRef);
        foreach (var unit in unitReads.Values.ToArray())
            if (unit.Profile.BaseRef is { } baseRef) await ReadUnit(baseRef);
        foreach (var unit in unitReads.Values)
            if (unit.Profile.BaseRef is { } baseRef && (!unitReads.TryGetValue(baseRef, out var baseline) ||
                baseline.Profile.Mode != "BASE" || baseline.Profile.DimensionKey != unit.Profile.DimensionKey)) throw Unproven();
        if (measure.Profile.QuantityScale is not (>= 0 and <= 18)) throw Unproven();
        ValidateIntervals(definition.QuantityPolicy, unitReads[definition.QuantityPolicy.OutputQuantityUnitRef].Profile.QuantityScale!.Value);

        var products = await access.SourceAsync(OperationsOwnerV1.Product, ct);
        var productReads = new Dictionary<EngineeringSourceRefV1, CommercialProductIdentityV1>();
        async Task<CommercialProductIdentityV1> Product(EngineeringSourceRefV1 reference)
        {
            if (productReads.TryGetValue(reference, out var cached)) return cached;
            if (reference is null || reference.Id == Guid.Empty || reference.Owner != EngineeringProductValuesV1.BusinessOwner ||
                !Revision(reference.Version) || !Digest(reference.Digest)) throw Unproven();
            var original = await CommercialProductIdentityReader.ReadOwnedAsync(db, products, reference.Id, null, ct);
            if (original.Reference != reference || original.EffectiveState is not ("APPROVED" or "TRANSFERRED")) throw Unproven();
            productReads.Add(reference, original);
            sources.Add(new(reference.Owner, reference.Id.ToString("D"), reference.Version, reference.Digest, original.OriginalJson));
            return original;
        }
        var verifiedPapers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var paper in definition.Papers)
        {
            try
            {
                if ((await Product(paper.Value)).MaterialKey.ItemCode == paper.Key) verifiedPapers.Add(paper.Key);
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404 or 412 or 422)
            {
                // 仅引用这项原料的行缺证，保留可验证的其余政策与来源。
            }
        }
        var choices = new List<SheetPriceProductChoiceV1>();
        foreach (var binding in definition.ProductBindings)
        {
            var product = await Product(binding.Reference);
            if (binding.CurrencyPolicyRef != policy.Reference || !Revision(binding.UnitBindingVersion)) throw Unproven();
            var unitBinding = await CommercialProductUnitOwnerV1.ReadUnderUnitFenceAsync(db, products, unitStore, product,
                UomProfileValuesV1.Revision(binding.UnitBindingVersion), ct);
            if (!unitBinding.IsLatestBinding || !unitBinding.CurrentApplicable || unitBinding.ProductVersion != product.Version ||
                unitBinding.ProductDigest != product.Digest)
                throw Unproven();
            sources.Add(new("Main.Erp.ProductUnit.v1", product.ProductId.ToString("D"), unitBinding.Version, unitBinding.Digest, unitBinding.OriginalJson));
            choices.Add(new(product.Reference, product.ProductCode, product.MaterialKey, unitBinding.Version));
        }

        var digest = RawDigest(raw);
        var reference = new SheetPriceProfileRefV1(definition.ProfileId, definition.Revision, digest);
        SheetPriceSourceRefV1 PolicyRef(string role)
            => new("Main.Erp.SheetPriceProfile.v1", definition.ProfileId + "/" + role, definition.Revision, digest);
        var output = definition.OutputUnitPolicy with { PolicySourceRef = PolicyRef("OUTPUT_UNIT"),
            UnitKey = definition.OutputUnitPolicy.UnitSourceRef is { } outputRef ? unitReads[outputRef].Profile.Code : null };
        var quantity = definition.QuantityPolicy with { PolicySourceRef = PolicyRef("QUANTITY"),
            OutputQuantityUnitKey = unitReads[definition.QuantityPolicy.OutputQuantityUnitRef].Profile.Code };
        var window = definition.WindowPolicy with { PolicySourceRef = PolicyRef("WINDOW") };
        var zero = definition.ZeroPolicy with { PolicySourceRef = PolicyRef("ZERO") };
        var orderedChoices = choices.OrderBy(x => x.Reference.Owner, StringComparer.Ordinal).ThenBy(x => x.Reference.Id.ToString("D"), StringComparer.Ordinal)
            .ThenBy(x => x.Reference.Version, StringComparer.Ordinal).ThenBy(x => x.Reference.Digest, StringComparer.Ordinal).ToArray();
        var baseBody = JsonSerializer.Serialize(new { definition.Scope.LegalEntityKey, definition.Scope.BaseCd, baseVersion }, Wire);
        sources.Add(new("Main.Erp.BusinessPartnerBase.v1", definition.Scope.BaseCd, baseVersion, RawDigest(baseBody), baseBody));
        var snapshot = new SheetPriceProfileSnapshotV1(reference, raw, digest, definition.ControlRevision, definition.Scope,
            definition.AllowedFormatVersions.Order(StringComparer.Ordinal).ToArray(), definition.ApplicableFrom, definition.ApplicableTo,
            new(currency.Policy.Code, currency.Reference, policy.Reference, currency.OriginalJson, policy.OriginalJson),
            new(measure.Profile.Code, measure.Reference, measure.Profile.DimensionKey, measure.Profile.QuantityScale!.Value, measure.OriginalJson),
            output, new(definition.ProductMode, orderedChoices, definition.CompositionReason, PolicyRef("PRODUCT")), quantity,
            window, zero, sources.Distinct().OrderBy(x => x.Owner, StringComparer.Ordinal)
                .ThenBy(x => x.Id, StringComparer.Ordinal).ThenBy(x => x.Version, StringComparer.Ordinal).ToArray());
        return new(definition, snapshot, verifiedPapers);
    }

    private static void Validate(SheetPriceProfileDefinitionV1 profile, DateOnly date)
    {
        if (profile.ProfileId is not { Length: > 0 and <= 128 } || !Revision(profile.Revision) || !Revision(profile.ControlRevision) ||
            profile.ApplicableFrom == default || profile.ApplicableTo < profile.ApplicableFrom || !Codes(profile.AllowedFormatVersions, 64) ||
            profile.CurrencyRef is null || profile.CurrencyPolicyRef is null ||
            profile.MeasureUnitRef is null || profile.ZeroPolicy is null || profile.ZeroPolicy.PolicySourceRef is not null || profile.ProductBindings is null ||
            profile.ProductBindings.Length > 128 || profile.ProductBindings.Any(x => x is null || x.Reference is null) ||
            profile.ProductBindings.Select(x => x.Reference.Id).Distinct().Count() != profile.ProductBindings.Length ||
            profile.OutputUnitPolicy is not ({ Mode: "EXACT", UnitSourceRef: not null, Reason: null } or { Mode: "NOT_APPLICABLE", UnitSourceRef: null }) ||
            profile.OutputUnitPolicy.PolicySourceRef is not null || profile.OutputUnitPolicy.UnitKey is not null ||
            profile.OutputUnitPolicy.Mode == "NOT_APPLICABLE" && !Reason(profile.OutputUnitPolicy.Reason) ||
            profile.ProductMode == "SPECIFIC_PRODUCT" && (profile.ProductBindings.Length == 0 || profile.CompositionReason is not null) ||
            profile.ProductMode == "COMPOSITION_ONLY" && (profile.ProductBindings.Length != 0 || !Reason(profile.CompositionReason)) ||
            profile.ProductMode is not ("SPECIFIC_PRODUCT" or "COMPOSITION_ONLY") ||
            profile.WindowPolicy is not ({ FromRule: "BASE_DATE", ToRule: "OPEN_END", FixedEnd: null } or
                { FromRule: "BASE_DATE", ToRule: "FIXED_END", FixedEnd: not null }) || profile.WindowPolicy.FixedEnd < date || profile.WindowPolicy.PolicySourceRef is not null ||
            profile.Papers is not { Count: > 0 and <= 300 } || profile.Papers.Any(x => !Code(x.Key, 20) || x.Value is null) ||
            !Codes(profile.SalesStaff, 20) || !Codes(profile.Flutes, 4) || !Codes(profile.PrintCodes, 20) || !Codes(profile.EmbossCodes, 20))
            throw Unproven();

        var quantity = profile.QuantityPolicy;
        if (quantity?.OutputQuantityUnitRef is null || !Reason(quantity.Reason) || quantity.Intervals is null ||
            quantity.PolicySourceRef is not null || quantity.OutputQuantityUnitKey is not null ||
            quantity.Intervals.Length > 128 || quantity.Mode == "ALL_POSITIVE" && quantity.Intervals.Length != 0 ||
            quantity.Mode == "BOUNDED" && quantity.Intervals.Length == 0 || quantity.Mode is not ("ALL_POSITIVE" or "BOUNDED"))
            throw Unproven();
    }

    private static void ValidateIntervals(SheetPriceQuantityPolicyV1 quantity, int scale)
    {
        BigInteger? previousEnd = BigInteger.Zero;
        foreach (var interval in quantity.Intervals)
        {
            if (interval is null || previousEnd is null) throw Unproven();
            var min = UomProfileValuesV1.NonNegativeQuantityUnits(interval.MinInclusive, scale);
            if (min < previousEnd) throw Unproven();
            if (interval.MaxExclusive is null) previousEnd = null;
            else
            {
                var max = UomProfileValuesV1.NonNegativeQuantityUnits(interval.MaxExclusive, scale);
                if (min >= max) throw Unproven();
                previousEnd = max;
            }
        }
    }

    private static bool Codes(string[]? values, int length) => values is { Length: > 0 and <= 1000 }
        && values.All(x => Code(x, length)) && values.Distinct(StringComparer.Ordinal).Count() == values.Length;
    internal static bool Code(string? value, int maximum) => value is { Length: > 0 } && value.Length <= maximum
        && value.Trim() == value && !value.Any(char.IsControl);
    internal static bool Reason(string? value) => value is { Length: > 0 and <= 500 } && !string.IsNullOrWhiteSpace(value);
    internal static bool Revision(string? value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        && number > 0 && number.ToString(CultureInfo.InvariantCulture) == value;
    internal static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    internal static string RawDigest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static bool Amount(string? text, int decimals, int integers, out decimal amount)
    {
        amount = 0;
        if (string.IsNullOrEmpty(text) || text.Length > integers + decimals + 1) return false;
        var point = text.IndexOf('.');
        var whole = point < 0 ? text.Length : point;
        return whole > 0 && whole <= integers && (point < 0 || text.Length - point - 1 is var fraction && fraction > 0 && fraction <= decimals)
            && text.Where((_, index) => index != point).All(char.IsAsciiDigit)
            && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    private static T? Decode<T>(string? raw) where T : class
    {
        if (raw is not { Length: > 0 and <= 262_144 }) return null;
        try { return JsonSerializer.Deserialize<T>(raw, Wire); }
        catch (JsonException) { return null; }
    }

    private static OrderPriceCorrectionException Unproven() => new("PROFILE_SOURCE_UNPROVEN", 422);
}
