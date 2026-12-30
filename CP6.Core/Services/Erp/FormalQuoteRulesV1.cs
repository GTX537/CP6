using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Erp;

internal static partial class FormalQuoteRulesV1
{
    private static readonly BigInteger Scale = 1_000_000;
    private static readonly BigInteger InputLimit = BigInteger.Pow(10, 24);
    private static readonly BigInteger MoneyLimit = BigInteger.Pow(10, 15);

    internal static string Digest<T>(T value) =>
        MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(value));

    internal static OrderPriceCorrectionException Invalid(string code = "QUOTE_INVALID", int status = 422) => new(code, status);
    internal static OrderPriceCorrectionException Missing() => Invalid("OBJECT_FORBIDDEN", 404);
    internal static bool Code(string? value, int length = 128) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= length && value.Trim() == value && !value.Any(char.IsControl);
    internal static bool Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    internal static bool Reference(QuoteRefV1? reference, string owner) => reference is { Purpose: "QUOTE_READ" }
        && reference.Owner == owner && reference.Id != Guid.Empty && Code(reference.Version) && Hash(reference.Digest);

    [GeneratedRegex(@"\A(?:0|[1-9][0-9]{0,17})(?:\.[0-9]{0,5}[1-9])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Canonical();

    private static BigInteger Units(string? value, int digits = 6, bool positive = false)
    {
        if (value == null || value.Length > 25 || !Canonical().IsMatch(value)) throw Invalid("QUOTE_DECIMAL_INVALID");
        var parts = value.Split('.');
        if (parts.Length == 2 && parts[1].Length > digits) throw Invalid("QUOTE_SCALE_INVALID");
        var result = BigInteger.Parse(parts[0] + (parts.Length == 2 ? parts[1] : "").PadRight(6, '0'), CultureInfo.InvariantCulture);
        if (positive && result.IsZero) throw Invalid("QUOTE_QUANTITY_INVALID");
        return result;
    }

    private static BigInteger Round(BigInteger numerator, BigInteger denominator)
    {
        var whole = BigInteger.DivRem(numerator, denominator, out var remainder);
        return 2 * remainder > denominator || 2 * remainder == denominator && !whole.IsEven ? whole + 1 : whole;
    }

    private static BigInteger TaxRate(QuoteSourcesV1 sources)
    {
        var rate = Units(sources.TaxRate);
        if (sources.TaxKind != (rate.IsZero ? "EXEMPT" : "ONE_RATE_EXCLUSIVE") || rate > 100 * Scale)
            throw Invalid("QUOTE_TAX_INVALID");
        return rate;
    }

    // 封版取整行右端点。拆分用两个端点之差，税的基数始终是已经舍入的净额。
    private static (BigInteger Net, BigInteger Tax) Endpoint(
        BigInteger quantity, BigInteger price, BigInteger rate, BigInteger minor)
    {
        var product = quantity * price;
        if (product >= InputLimit * Scale) throw Invalid("QUOTE_AMOUNT_OVERFLOW");
        var net = Round(product * minor, Scale * Scale);
        return (net, Round(net * rate, 100 * Scale));
    }

    private static string Amount(BigInteger value, int digits)
    {
        if (value >= MoneyLimit * BigInteger.Pow(10, digits)) throw Invalid("QUOTE_AMOUNT_OVERFLOW");
        return FormatUnits(value, digits);
    }

    private static string FormatUnits(BigInteger value, int digits)
    {
        var text = value.ToString(CultureInfo.InvariantCulture).PadLeft(digits + 1, '0');
        return digits == 0 ? text : text.Insert(text.Length - digits, ".").TrimEnd('0').TrimEnd('.');
    }

    private static string? Text(string? value, int maximum, bool required = false)
    {
        if (value == null && !required) return null;
        if (value == null || required && string.IsNullOrWhiteSpace(value) || value.Contains('\0')) throw Invalid();
        var normalized = value.Normalize();
        return normalized.Length <= maximum ? normalized : throw Invalid("QUOTE_TEXT_TOO_LONG");
    }

    internal static QuoteBodyV1 Draft(QuoteBodyV1 body)
    {
        if (body?.Terms is not { QtnNotes.Length: 15, CalcNotes.Length: 8, Memo.Length: 3 } terms ||
            !Code(body.LegalEntityKey, 64) || !Code(body.BaseCd, 10) || !Code(body.StaffCd, 20) || !Code(body.OfferKey) ||
            body.Mode is not ("STANDARD_FORMAL" or "CONDITIONAL_FORMAL") || body.Lines is not { Length: <= 200 } ||
            body.Customer != null && !Reference(body.Customer, "Main.BP") ||
            body.Currency != null && !Code(body.Currency, 8) || body.ValidUntilUtc is { Offset.Ticks: not 0 })
            throw Invalid();
        var ids = new HashSet<Guid>();
        var sequences = new HashSet<int>();
        var lines = body.Lines.Select(line =>
        {
            if (line == null || line.LineId == Guid.Empty || !ids.Add(line.LineId) ||
                line.DisplaySequence is < 1 or > 200 || !sequences.Add(line.DisplaySequence) ||
                line.PriceSource is not (null or "OWNER_PRICE" or "ESTIMATE_PROPOSED" or "MANUAL_PROPOSED") ||
                line.PriceRef != null && !Reference(line.PriceRef, "Main.Price") ||
                line.Product is { } product && (product.Owner != EngineeringProductValuesV1.BusinessOwner || product.Id == Guid.Empty ||
                    !Code(product.Version) || !Hash(product.Digest)) ||
                line.Estimate is { } estimate && (estimate.Version == null || estimate.Version.EstimateId == Guid.Empty ||
                    estimate.Version.VersionNo <= 0 || !Hash(estimate.Version.Digest) || estimate.ControlRevision <= 0 ||
                    estimate.AcceptedAssumptions == null || estimate.AcceptedAssumptions.Any(item => item == null) ||
                    !Hash(estimate.DisclosureDigest) || !Hash(estimate.SourceSetDigest)))
                throw Invalid("QUOTE_LINE_INVALID");
            if (line.Quantity != null) Units(line.Quantity, positive: true);
            if (line.UnitPrice != null && Units(line.UnitPrice).IsZero && string.IsNullOrWhiteSpace(line.ZeroPriceReason))
                throw Invalid("QUOTE_ZERO_REASON_REQUIRED");
            return line with
            {
                ItemName1 = Text(line.ItemName1, 200, true)!, ItemName2 = Text(line.ItemName2, 200),
                PriceReason = Text(line.PriceReason, 1000), ZeroPriceReason = Text(line.ZeroPriceReason, 1000),
                LineTerms = Text(line.LineTerms, 1000)
            };
        }).ToArray();
        if (body.EngineeringLineId is { } technical && !ids.Contains(technical)) throw Invalid();
        return body with
        {
            Title = Text(body.Title, 200, true)!, ManualOriginReason = Text(body.ManualOriginReason, 1000, true)!,
            Lines = lines, Terms = terms with
            {
                ProjectNoParent = Text(terms.ProjectNoParent, 500), ProjectNoChild = Text(terms.ProjectNoChild, 500),
                ProjectNoMaterial = Text(terms.ProjectNoMaterial, 500), ContactPerson = Text(terms.ContactPerson, 200),
                DeliveryLocation = Text(terms.DeliveryLocation, 500), DeliveryDeadline = Text(terms.DeliveryDeadline, 500),
                Freight = Text(terms.Freight, 500), PaymentCondition = Text(terms.PaymentCondition, 500),
                OrderType = Text(terms.OrderType, 128), DimensionPrint = Text(terms.DimensionPrint, 500),
                QtnNotes = terms.QtnNotes.Select(note => Text(note, 1000)).ToArray(),
                CalcNotes = terms.CalcNotes.Select(note => Text(note, 1000)).ToArray(),
                Memo = terms.Memo.Select(note => Text(note, 2000)).ToArray()
            }
        };
    }

    internal static QuoteTotalsV1 Calculate(QuoteBodyV1 body, QuoteSourcesV1 sources, DateTimeOffset now)
    {
        body = Draft(body);
        if (body.Lines.Length == 0 || body.ValidUntilUtc == null || body.ValidUntilUtc <= now ||
            body.RequiredDate == null || body.RequiredDate == DateOnly.MinValue || body.EngineeringLineId == null ||
            sources?.Policy is not { MinimumApprovers: > 0 } policy || !Reference(policy.Reference, "Main.ReviewPolicy") ||
            sources.ValidUntil <= now || !Reference(sources.Customer, "Main.BP") || sources.Customer != body.Customer ||
            !Code(sources.CustomerKey) || !Code(sources.CustomerDisplay, 500) ||
            !Reference(sources.Base, "Main.Base") || !Reference(sources.Staff, "Main.Staff") ||
            !Reference(sources.Currency, "Main.Currency") || !Code(body.Currency, 8) || sources.CurrencyCode != body.Currency ||
            sources.PriceDigits is < 0 or > 6 || sources.MinorDigits is < 0 or > 4 || !Reference(sources.Tax, "Main.Tax") ||
            sources.Lines == null || sources.Lines.Length != body.Lines.Length ||
            sources.Lines.Any(source => source == null) || sources.Lines.Select(source => source.LineId).Distinct().Count() != body.Lines.Length)
            throw Invalid("QUOTE_SOURCES_REQUIRED");
        if (sources.Fx is { } fx && (fx.Root == Guid.Empty || fx.RateVersion is not { Owner: "FIN-FX-01", Purpose: "RATE_VERSION" } version ||
            version.Id == Guid.Empty || !Hash(version.Digest) || !Code(version.Version) || fx.BusinessDate == default ||
            !Code(fx.BaseCurrency, 8) || fx.QuoteCurrency != body.Currency || fx.QuoteCurrency == fx.BaseCurrency ||
            !decimal.TryParse(fx.Rate, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var factor) || factor <= 0))
            throw Invalid("QUOTE_FX_INVALID");
        var rate = TaxRate(sources);
        var byId = sources.Lines.ToDictionary(source => source.LineId);
        var digits = sources.MinorDigits;
        var minor = BigInteger.Pow(10, digits);
        var totals = new List<QuoteLineTotalV1>();
        BigInteger net = 0, tax = 0;
        foreach (var line in body.Lines)
        {
            if (!byId.TryGetValue(line.LineId, out var source) || source.Unit is not { QuantityScale: >= 0 and <= 6 } unit ||
                !Reference(unit.Reference, "Main.UOM") || !Code(unit.Dimension) || !Code(unit.UnitKey) ||
                line.Unit != unit.UnitKey || line.Product == null || line.Product != source.Product ||
                !Code(line.ProductType) || line.ProductType != source.ProductType ||
                line.Estimate == null && !policy.AllowNoEstimate) throw Invalid("QUOTE_LINE_SOURCE_INVALID");
            var quantity = Units(line.Quantity, unit.QuantityScale, true);
            var price = Units(line.UnitPrice, sources.PriceDigits);
            if (price.IsZero && !policy.AllowZeroPrice) throw Invalid("QUOTE_ZERO_FORBIDDEN");
            if (line.PriceSource == "OWNER_PRICE")
            {
                var original = source.Price;
                if (original == null || !Reference(original.Reference, "Main.Price") || original.Reference != line.PriceRef ||
                    !Reference(original.Proof, "Main.Price") || original.BpId != sources.Customer.Id ||
                    original.Product != line.Product || original.Unit != line.Unit || original.Currency != body.Currency ||
                    original.UnitPrice != line.UnitPrice || original.ValidFrom > now || original.ValidUntil <= now ||
                    original.ValidFrom == default || quantity < Units(original.MinimumQuantity, unit.QuantityScale) ||
                    original.MaximumQuantity != null && quantity > Units(original.MaximumQuantity, unit.QuantityScale))
                    throw Invalid("QUOTE_OWNER_PRICE_MISMATCH");
            }
            else if (source.Price != null || line.PriceRef != null || line.PriceSource switch
            {
                "MANUAL_PROPOSED" => !policy.AllowManualPrice || string.IsNullOrWhiteSpace(line.PriceReason),
                "ESTIMATE_PROPOSED" => line.Estimate == null,
                _ => true
            }) throw Invalid("QUOTE_PRICE_SOURCE_INVALID");
            var (lineNet, lineTax) = Endpoint(quantity, price, rate, minor);
            totals.Add(new(line.LineId, Amount(lineNet, digits), Amount(lineTax, digits), Amount(lineNet + lineTax, digits)));
            net += lineNet;
            tax += lineTax;
        }
        return new(Amount(net, digits), Amount(tax, digits), Amount(net + tax, digits), totals.ToArray());
    }

    internal static EngineeringQuoteSubjectV1 Subject(QuoteSourceRequestV1 request, QuoteSourcesV1 sources)
    {
        var body = request.Body;
        var line = body.Lines.Single(item => item.LineId == body.EngineeringLineId);
        if (body.Lines.Any(item => item.Product != line.Product || item.ProductType != line.ProductType))
            throw Invalid("QUOTE_ENGINEERING_COVERAGE_UNPROVEN");
        return new(request.TenantId, request.EnvironmentId, body.LegalEntityKey, request.QuoteId, body.OfferKey,
            sources.CustomerKey, line.LineId, decimal.Parse(line.Quantity!, CultureInfo.InvariantCulture), line.Unit!,
            body.RequiredDate!.Value, request.BodyDigest, line.Product!, line.ProductType!, body.Mode,
            body.Lines.Any(item => item.Estimate != null));
    }
}
