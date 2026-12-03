using System.Globalization;
using System.Numerics;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

internal sealed record RfqRef(string Owner, string Id, string Version)
{
    internal RfqRef Checked()
    {
        Key(Owner); Key(Id); Key(Version);
        return this;
    }
}

internal sealed record RfqTier(string? TierId, string Lower, string? Upper, string? UnitPrice);
internal sealed record RfqCharge(string? ChargeId, string EconomicTermKey, string Kind, string Knownness,
    string? Amount, string? CurrencyCode, string Scope, string? OccurrenceKey, string? IncludedInComponentKey, RfqRef? SourceRef);
internal sealed record RfqTax(string Mode, string? TaxCode, RfqRef? PolicyRef);
internal sealed record RfqValidity(string Kind, DateTimeOffset? From, DateTimeOffset? To, RfqRef? SourceDeclarationRef,
    RfqRef? ApplicablePolicyRef);
internal sealed record RfqDelivery(int? LeadDays, string? LeadDayKind, DateOnly? PromisedDate, string? JointInterpretation,
    string StartBasis, DateOnly? SpecifiedStart, RfqRef? CalendarRef, string FreightResponsibility);
internal sealed record RfqTerms(string BillingMode, string QuantityBasis, string? CurrencyCode, string? QuoteUom,
    string? ThresholdUom, string? PriceBasisQty, RfqTier[] Tiers, string? MinimumOrderQty, string? OrderMultiple,
    RfqTax Tax, RfqCharge[] Charges, RfqDelivery Delivery, RfqValidity Validity, RfqRef? ZeroPriceEvidenceRef,
    RfqRef? TermsEvidenceRef);

// 比率来自可信单位映射，舍入来自商业金额政策。调用方不能猜测缺失的比率、舍入阶段或付款条件。
internal sealed record RfqRatio(long Numerator, long Denominator, RfqRef Evidence);
internal sealed record RfqRounding(int Digits, string Mode, RfqRef Evidence);
internal sealed record RfqGroupKey(string SupplierKey, string SiteKey, string SettlementCurrency, string DestinationKey,
    RfqRef PaymentTermsRef, RfqRef PricingScopeRef, RfqRef AdapterContractRef);
internal sealed record RfqShare(RfqRef GrantRef, Guid PrId, Guid LineId, long ExpectedVersion, string Quantity,
    string UomCode, string Responsibility, Guid NativeGrant = default, long PrRevision = 0, string? ScopeAtomKey = null, string? Epoch = null);
internal sealed record RfqBasisLine(Guid RfqRevisionId, Guid RfqLineId, Guid AllocationId, Guid QuoteVersionId,
    Guid QuoteLineId, string ItemKey, string Quantity, string UomCode, RfqGroupKey Group, RfqTerms Terms,
    RfqShare[] SourceShares, DateOnly? RequiredDate, RfqRatio ToQuoteUom, RfqRatio ToThresholdUom, RfqRounding Rounding,
    RfqTechnical? TechnicalBasis = null, string? RequirementKind = null, string? DeliveryResolution = null,
    string? OfferedQty = null, string? RequestedQty = null);
internal sealed record RfqAppliedTier(string Lower, string? Upper, string UnitPrice, string AppliedQty);
internal sealed record RfqPricedLine(RfqBasisLine Source, string GoodsAmount, RfqAppliedTier[] AppliedTiers)
{
    public Guid ManifestRowId => Source.AllocationId;
    public string CommercialPayloadHash => Hash(Canonical(new
    {
        Source.QuoteVersionId,
        Source.QuoteLineId,
        Source.Group,
        Source.Quantity,
        Source.UomCode,
        Source.Terms,
        Source.ToQuoteUom,
        Source.ToThresholdUom,
        Source.Rounding,
        GoodsAmount,
        AppliedTiers
    }));
    public string DeliverySnapshotHash => Hash(Canonical(new
    {
        Source.RfqRevisionId,
        Source.RfqLineId,
        Source.RequiredDate,
        Source.RequirementKind,
        Source.Terms.Delivery,
        Source.DeliveryResolution,
        Source.TechnicalBasis
    }));
}
internal sealed record RfqBasisGroup(RfqGroupKey Compatibility, RfqPricedLine[] Rows, RfqCharge[] Charges)
{
    // 保留各币种的确定费用。无法在当前结算币确定总额时，调用方必须显式处理。
    public string GoodsTotal => RfqCommercialBasis.Total(Rows.Select(r => r.GoodsAmount));
    public string? CommercialTotal => Rows.Any(r => r.Source.Terms.Tax.Mode == "EXCLUDED") ||
        Charges.Any(c => c.Knownness == "KNOWN" && c.CurrencyCode != Compatibility.SettlementCurrency)
        ? null : RfqCommercialBasis.Total(Rows.Select(r => r.GoodsAmount).Concat(Charges.Where(c => c.Knownness == "KNOWN").Select(c => c.Amount!)));
}

internal static class RfqCommercialBasis
{
    internal static string Total(IEnumerable<string> amounts) =>
        Format(amounts.Aggregate(BigInteger.Zero, (value, next) => value + Units(next, 4)), 4);
    private static BigInteger Units(string value, int scale) =>
        BigInteger.Parse(DecimalText(value, 19, scale).Replace(".", ""), CultureInfo.InvariantCulture);

    internal static void CheckKnownTerms(RfqTerms terms)
    {
        Require(terms.BillingMode is "ALL_UNITS" or "PROGRESSIVE" or "UNRESOLVED" &&
            terms.QuantityBasis is "PER_ALLOCATION" or "INDEPENDENT_GROUP" or "CONTRACT_CUMULATIVE" or "CROSS_GROUP");
        if (terms.PriceBasisQty != null) Require(Units(terms.PriceBasisQty, 6) > 0, "RFQ_TIER_INVALID");
        BigInteger? previous = 0;
        foreach (var tier in terms.Tiers)
        {
            var lower = Units(tier.Lower, 6);
            var upper = tier.Upper == null ? (BigInteger?)null : Units(tier.Upper, 6);
            Require(previous.HasValue && lower >= previous.Value && (!upper.HasValue || upper.Value > lower), "RFQ_TIER_INVALID");
            previous = upper;
        }
        foreach (var term in terms.Charges.GroupBy(c => c.EconomicTermKey, StringComparer.Ordinal))
            Require(!term.Any(c => c.Knownness == "INCLUDED") || !term.Any(c => c.Knownness == "KNOWN"), "RFQ_FEE_OCCURRENCE_CONFLICT");
    }
    private static string Format(BigInteger value, int scale)
    {
        Require(value >= 0 && value < BigInteger.Pow(10, 19), "RFQ_AMOUNT_OVERFLOW");
        var digits = value.ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
        return digits.Insert(digits.Length - scale, ".");
    }

    private static BigInteger ConvertQty(BigInteger qty, RfqRatio ratio)
    {
        ratio.Evidence.Checked();
        Require(ratio.Numerator > 0 && ratio.Denominator > 0, "RFQ_UOM_UNPROVEN");
        var converted = BigInteger.DivRem(qty * ratio.Numerator, ratio.Denominator, out var remainder);
        Require(remainder.IsZero, "RFQ_UOM_UNPROVEN");
        return converted;
    }

    private static BigInteger Round(BigInteger value, BigInteger divisor, RfqRounding policy)
    {
        policy.Evidence.Checked();
        Require(policy.Digits is >= 0 and <= 4 && policy.Mode is "HALF_UP" or "HALF_EVEN" or "DOWN",
            "RFQ_AMOUNT_POLICY_REQUIRED");
        var scaled = BigInteger.DivRem(value * BigInteger.Pow(10, policy.Digits), divisor, out var remainder);
        if (policy.Mode != "DOWN" && (remainder * 2 > divisor ||
            remainder * 2 == divisor && (policy.Mode == "HALF_UP" || !scaled.IsEven))) scaled++;
        return scaled * BigInteger.Pow(10, 4 - policy.Digits);
    }

    internal static string ConvertAmount(string amount, string rate, RfqRounding target)
    {
        var units = BigInteger.Parse(DecimalText(rate, 28, 12).Replace(".", ""), CultureInfo.InvariantCulture);
        Require(units > 0, "RFQ_FX_CONVERSION_REQUIRED");
        return Format(Round(Units(amount, 4) * units, BigInteger.Pow(10, 16), target), 4);
    }

    private static RfqPricedLine Price(RfqBasisLine row, BigInteger tierQuantity, BigInteger orderQuantity, DateTimeOffset now)
    {
        var terms = row.Terms;
        CheckKnownTerms(terms);
        Require(terms.TermsEvidenceRef != null && terms.CurrencyCode == row.Group.SettlementCurrency &&
            terms.QuoteUom is { Length: > 0 } && terms.ThresholdUom is { Length: > 0 } && terms.PriceBasisQty != null);
        var valid = terms.Validity;
        Require(valid.From <= now && (valid.Kind == "END_AT" && valid.To > now || valid.Kind == "NO_END"
            && valid.To == null && valid.SourceDeclarationRef != null && valid.ApplicablePolicyRef != null),
            "RFQ_QUOTE_NOT_CURRENT");
        Require(terms.Tax.Mode is "EXEMPT_WITH_BASIS" or "INCLUDED" or "EXCLUDED" && terms.Tax.PolicyRef != null);
        var qty = Units(row.Quantity, 6);
        var qQuote = ConvertQty(qty, row.ToQuoteUom);
        var qThreshold = ConvertQty(qty, row.ToThresholdUom);
        var basis = Units(terms.PriceBasisQty!, 6);
        Require(qty > 0 && basis > 0 && terms.Tiers is { Length: > 0 } && qQuote > 0 && qThreshold > 0);
        if (terms.MinimumOrderQty != null) { var min = Units(terms.MinimumOrderQty, 6); Require(min > 0 && orderQuantity >= min); }
        if (terms.OrderMultiple != null) { var step = Units(terms.OrderMultiple, 6); Require(step > 0 && orderQuantity % step == 0); }

        var applied = new List<RfqAppliedTier>();
        BigInteger numerator = 0, covered = 0;
        foreach (var tier in terms.Tiers)
        {
            var lower = Units(tier.Lower, 6);
            BigInteger? upper = tier.Upper == null ? null : Units(tier.Upper, 6);
            Require(tier.UnitPrice != null, "RFQ_TIER_INVALID");
            var price = Units(tier.UnitPrice!, 8);
            if (price.IsZero) Require(terms.ZeroPriceEvidenceRef != null, "RFQ_ZERO_PRICE_UNPROVEN");
            BigInteger appliedQty;
            if (terms.BillingMode == "ALL_UNITS")
                appliedQty = tierQuantity >= lower && (!upper.HasValue || tierQuantity < upper) ? qQuote : 0;
            else
            {
                Require(terms.BillingMode == "PROGRESSIVE", "RFQ_TERMS_INCOMPLETE");
                // 合组累进价若没有来源分摊政策，不能把总价均摊回多条分配。
                Require(tierQuantity == qThreshold, "RFQ_ALLOCATION_POLICY_REQUIRED");
                var segment = BigInteger.Max(0, BigInteger.Min(qThreshold, upper ?? qThreshold) - lower);
                appliedQty = BigInteger.DivRem(segment * qQuote, qThreshold, out var remainder);
                Require(remainder.IsZero, "RFQ_UOM_UNPROVEN");
            }
            if (appliedQty == 0) continue;
            covered += appliedQty;
            numerator += appliedQty * price;
            applied.Add(new(Format(lower, 6), upper.HasValue ? Format(upper.Value, 6) : null,
                Format(price, 8), Format(appliedQty, 6)));
        }
        Require(covered == qQuote, "RFQ_TIER_INVALID");
        var amount = Round(numerator, basis * 100000000, row.Rounding);
        return new(row, Format(amount, 4), applied.ToArray());
    }

    internal static RfqPricedLine Evaluate(RfqBasisLine row, DateTimeOffset at) =>
        Price(row, ConvertQty(Units(row.Quantity, 6), row.ToThresholdUom), ConvertQty(Units(row.Quantity, 6), row.ToQuoteUom), at);

    internal static RfqBasisGroup[] Freeze(RfqBasisLine[] rows, DateTimeOffset now)
    {
        Require(rows.Length > 0 && rows.DistinctBy(r => r.AllocationId).Count() == rows.Length, "RFQ_SOURCE_INVALID");
        var grants = new HashSet<RfqRef>();
        var nativeGrants = new HashSet<(Guid Pr, Guid Grant)>();
        var suppliers = new Dictionary<string, string>(StringComparer.Ordinal);
        var rfqSuppliers = new Dictionary<Guid, string>();
        var occurrences = new Dictionary<string, (RfqGroupKey Group, RfqCharge Charge, Guid Line)>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            row.Group.PaymentTermsRef.Checked(); row.Group.PricingScopeRef.Checked(); row.Group.AdapterContractRef.Checked();
            Key(row.Group.SupplierKey); Key(row.Group.SiteKey); Key(row.Group.DestinationKey); Key(row.Group.SettlementCurrency);
            Require(row.Terms.QuantityBasis is "PER_ALLOCATION" or "INDEPENDENT_GROUP", "RFQ_EXTENSION_NOT_ENABLED");
            Require(row.SourceShares.Length > 0 &&
                (!rfqSuppliers.TryGetValue(row.RfqLineId, out var lineSupplier) || lineSupplier == row.Group.SupplierKey),
                "RFQ_SHARE_CONFLICT");
            rfqSuppliers[row.RfqLineId] = row.Group.SupplierKey;
            BigInteger sum = 0;
            foreach (var share in row.SourceShares)
            {
                Key(share.Responsibility);
                var quantity = Units(share.Quantity, 6);
                Require(grants.Add(share.GrantRef.Checked()) && (share.NativeGrant == Guid.Empty || nativeGrants.Add((share.PrId, share.NativeGrant))) &&
                    share.PrId != Guid.Empty && share.LineId != Guid.Empty &&
                    share.ExpectedVersion > 0 && quantity > 0 && share.UomCode == row.UomCode &&
                    (!suppliers.TryGetValue(share.Responsibility, out var prior) || prior == row.Group.SupplierKey),
                    "RFQ_SHARE_CONFLICT");
                suppliers[share.Responsibility] = row.Group.SupplierKey;
                sum += quantity;
            }
            Require(sum == Units(row.Quantity, 6), "RFQ_SHARE_CONFLICT");
            foreach (var charge in row.Terms.Charges)
            {
                Require(charge.SourceRef != null && charge.Scope is "LINE" or "GROUP" && charge.OccurrenceKey != null &&
                    charge.Knownness is "KNOWN" or "INCLUDED" or "NOT_APPLICABLE_WITH_BASIS");
                charge.SourceRef!.Checked();
                Key(charge.EconomicTermKey); Key(charge.OccurrenceKey!);
                Require(charge.Knownness switch
                {
                    "KNOWN" => charge.Amount != null && charge.CurrencyCode != null && charge.IncludedInComponentKey == null,
                    "INCLUDED" => charge.IncludedInComponentKey != null && charge.Amount == null,
                    _ => charge.Amount == null && charge.IncludedInComponentKey == null
                });
                var normalized = charge with { ChargeId = null, Amount = charge.Amount == null ? null : DecimalText(charge.Amount, 19, 4) };
                if (occurrences.TryGetValue(charge.OccurrenceKey!, out var old))
                    Require(old.Group == row.Group && old.Charge == normalized && charge.Scope == "GROUP"
                        && old.Line != row.AllocationId, "RFQ_FEE_OCCURRENCE_CONFLICT");
                else occurrences.Add(charge.OccurrenceKey!, (row.Group, normalized, row.AllocationId));
            }
        }
        foreach (var line in rows.GroupBy(x => (x.RfqRevisionId, x.RfqLineId)))
            if (line.First().RequestedQty is string limit)
                Require(line.Aggregate(BigInteger.Zero, (sum, r) => sum + Units(r.Quantity, 6)) <= Units(limit, 6), "RFQ_SHARE_CONFLICT");
        foreach (var line in rows.GroupBy(x => (x.QuoteVersionId, x.QuoteLineId)))
            if (line.First().OfferedQty is string limit)
                Require(line.Aggregate(BigInteger.Zero, (sum, r) => sum + Units(r.Quantity, 6)) <= Units(limit, 6),
                    "RFQ_SHARE_CONFLICT");
        return rows.OrderBy(x => x.AllocationId).GroupBy(x => x.Group).Select(group =>
        {
            var priced = new List<RfqPricedLine>();
            foreach (var part in group.GroupBy(x => (x.QuoteVersionId, x.QuoteLineId)))
            {
                var total = part.Aggregate(BigInteger.Zero, (sum, x) => sum + ConvertQty(Units(x.Quantity, 6), x.ToThresholdUom));
                var orderTotal = part.Aggregate(BigInteger.Zero, (sum, x) => sum + ConvertQty(Units(x.Quantity, 6), x.ToQuoteUom));
                priced.AddRange(part.Select(x => Price(x, x.Terms.QuantityBasis == "INDEPENDENT_GROUP" ? total :
                    ConvertQty(Units(x.Quantity, 6), x.ToThresholdUom), x.Terms.QuantityBasis == "INDEPENDENT_GROUP" ? orderTotal :
                    ConvertQty(Units(x.Quantity, 6), x.ToQuoteUom), now)));
            }
            return new RfqBasisGroup(group.Key, priced.OrderBy(x => x.Source.AllocationId).ToArray(),
                occurrences.Where(x => x.Value.Group == group.Key).OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => x.Value.Charge).ToArray());
        }).ToArray();
    }
}
