using System.Globalization;
using System.Text.RegularExpressions;

namespace CP6.Core.Services.Erp;

public sealed partial class SalesOrderDraftOwnerV1
{
    private const int MaxMembers = 200;
    private static readonly Regex ExactNumber = new(@"\A(?:0|[1-9][0-9]{0,17})(?:\.[0-9]{1,6})?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool ValidDigest(string? digest) => digest is { Length: 64 }
        && digest.All(value => value is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static void ValidateReference(SalesDraftEvidenceV1 reference)
    {
        if (!ValidKey(reference.Owner) || !ValidKey(reference.ContractId) || !ValidKey(reference.ContractVersion)
            || !ValidKey(reference.EvidenceId) || !ValidKey(reference.EvidenceVersion) || !ValidDigest(reference.ContentDigest))
            throw Invalid("ORDER_DRAFT_EVIDENCE_REFERENCE_INVALID");
    }

    private static bool SameReference(SalesDraftEvidenceV1? left, SalesDraftEvidenceV1? right) =>
        left == right || left is not null && right is not null &&
        Guid.TryParse(left.EvidenceId, out var leftId) && Guid.TryParse(right.EvidenceId, out var rightId)
        && leftId == rightId && left with { EvidenceId = right.EvidenceId } == right;

    private static decimal Amount(string? value, bool positive = true)
    {
        if (value is null || !ExactNumber.IsMatch(value) ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) ||
            positive && parsed == 0)
            throw Invalid("ORDER_DRAFT_DECIMAL_INVALID");
        return parsed;
    }

    private static decimal Quantity(SalesDraftQuantityV1 quantity)
    {
        if (quantity?.Uom?.Owner != UomProfileValuesV1.Owner) throw Invalid("ORDER_DRAFT_UOM_REQUIRED");
        return Amount(quantity.Value);
    }

    private static void Date(SalesDraftDateV1? date)
    {
        if (date is null) return;
        var valid = date.Kind switch
        {
            "DATE" => date.Date.HasValue && date.InstantUtc is null,
            "INSTANT" => date.Date is null && date.InstantUtc is { } instant && instant.EndsWith('Z') &&
                DateTimeOffset.TryParseExact(instant, ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _),
            _ => false
        };
        if (!valid || !ValidKey(date.Node) || !ValidKey(date.TimeZone) || date.Calendar is null)
            throw Invalid("ORDER_DRAFT_DATE_INVALID");
    }

    private static void ValidateLine(SalesDraftLineV1 line, SalesDraftEvidenceV1? currency)
    {
        if (line.DisplaySequence is < 1 or > MaxMembers || line.LineKind is not ("GOODS" or "SERVICE"))
            throw Invalid("ORDER_DRAFT_LINE_INVALID");
        if (line.Item is { } item && item.Owner != CP6.Core.Services.Plm.EngineeringProductValuesV1.BusinessOwner)
            throw Invalid("ORDER_DRAFT_PRODUCT_OWNER_INVALID");
        if (line.Quantity is { } quantity) Quantity(quantity);
        if (line.PriceTerms is not { } price) return;
        if (price.PriceUom?.Owner != UomProfileValuesV1.Owner || price.Currency?.Owner != CurrencyPolicyValuesV1.Owner
            || currency is not null && !SameReference(price.Currency, currency)
            || price.Discounts is null || price.Discounts.Length > 20
            || price.Discounts.Any(discount => discount is null || discount.Policy is null || discount.Sequence is < 1 or > 20)
            || price.Discounts.Select(discount => discount.Sequence).Distinct().Count() != price.Discounts.Length)
            throw Invalid("ORDER_DRAFT_PRICE_TERMS_INVALID");
        Amount(price.PriceBasisQty);
        Amount(price.UnitPrice, positive: false);
        if (price.ZeroPriceReason is not null) RequireKey(price.ZeroPriceReason, 1000);
        foreach (var discount in price.Discounts)
        {
            if (discount.Kind == "NONE" && discount.Value is null && discount.Currency is null) continue;
            if (discount.Kind == "RATE" && discount.Currency is null && Amount(discount.Value) <= 1) continue;
            if (discount.Kind == "AMOUNT" && ValidKey(discount.Currency) && Amount(discount.Value) > 0) continue;
            throw Invalid("ORDER_DRAFT_DISCOUNT_INVALID");
        }
    }

    private static void ValidateSchedule(SalesDraftScheduleV1 schedule, SalesDraftLineV1 parent, bool quote = false)
    {
        Quantity(schedule.Quantity);
        if (!quote && parent.Quantity is { } quantity && !SameReference(quantity.Uom, schedule.Quantity.Uom))
            throw Invalid("ORDER_DRAFT_SCHEDULE_UOM_MISMATCH");
        Date(schedule.RequiredDate);
        Date(schedule.PromisedDate);
        if (schedule.SupplyTarget is not { } supply) return;
        if (!Guid.TryParseExact(supply.Site, "D", out var site) || site == Guid.Empty ||
            supply.Technical is null || supply.Technical.Item is null ||
            supply.Technical.Applicability is not { Length: 0 } ||
            supply.PurposeEvidence is null || supply.PurposeEvidence.Length > MaxMembers ||
            supply.PurposeEvidence.Any(reference => reference is null) ||
            supply.SupplyMode is not ("STOCK" or "NEW_MANUFACTURE" or "PURCHASE" or "REWORK") ||
            parent.Item is not null && !SameReference(parent.Item, supply.Technical.Item))
            throw Invalid("ORDER_DRAFT_SUPPLY_SCOPE_INVALID");
        if (Quantity(supply.TransactionQuantity) != Quantity(schedule.Quantity) ||
            !SameReference(supply.TransactionQuantity.Uom, schedule.Quantity.Uom))
            throw Invalid("ORDER_DRAFT_SCHEDULE_QUANTITY_MISMATCH");
        Quantity(supply.StandardQuantity);
        if (supply.Conversion is null && (!SameReference(supply.StandardQuantity.Uom, schedule.Quantity.Uom)
                || Quantity(supply.StandardQuantity) != Quantity(schedule.Quantity)))
            throw Invalid("ORDER_DRAFT_CONVERSION_REQUIRED");
        Date(supply.RequiredDate ?? throw Invalid("ORDER_DRAFT_DATE_INVALID"));
    }

    private static SalesDraftSaveV1 ValidateAndAssign(SalesDraftSaveV1 incoming, SalesDraftSaveV1 previous)
    {
        if (incoming.Lines is null || incoming.Schedules is null || incoming.Lines.Length > MaxMembers
            || incoming.Schedules.Length > MaxMembers || incoming.Lines.Any(line => line is null)
            || incoming.Schedules.Any(schedule => schedule is null))
            throw Invalid();
        if (incoming.Notes is { Length: > 2000 } || incoming.CustomerOrderReference is { Length: > 256 }
            || incoming.ResponsibleActor is { } actor && (!Guid.TryParseExact(actor, "D", out var id) || id == Guid.Empty))
            throw Invalid();
        var supplemental = incoming.SupplementalSourceEvidence ?? previous.SupplementalSourceEvidence;
        if (supplemental is { Length: > MaxMembers } || supplemental?.Any(reference => reference is null) == true)
            throw Invalid("ORDER_DRAFT_SOURCE_INVALID");

        var oldLines = previous.Lines.ToDictionary(line => line.OrderLineId!.Value);
        var lines = new Dictionary<Guid, SalesDraftLineV1>();
        var sequences = new HashSet<int>();
        var currency = incoming.Currency;
        foreach (var line in incoming.Lines)
        {
            ValidateLine(line, currency);
            currency ??= line.PriceTerms?.Currency;
            if (line.OrderLineId is Guid existing)
            {
                if (!oldLines.TryGetValue(existing, out var prior)) throw Invalid("ORDER_DRAFT_LINE_ID_INVALID");
                if (prior.SourceLine is not null && !SameReference(prior.SourceLine, line.SourceLine))
                    throw Invalid("ORDER_DRAFT_SOURCE_LINE_IMMUTABLE");
            }
            var lineId = line.OrderLineId ?? Guid.NewGuid();
            if (!sequences.Add(line.DisplaySequence) || !lines.TryAdd(lineId, line with { OrderLineId = lineId }))
                throw Invalid("ORDER_DRAFT_DUPLICATE_LINE");
        }

        return incoming with
        {
            SupplementalSourceEvidence = supplemental,
            Lines = lines.Values.OrderBy(line => line.DisplaySequence).ToArray(),
            Schedules = AssignSchedules(incoming, previous, lines, false)
        };
    }

    private static SalesDraftScheduleV1[] AssignSchedules(SalesDraftSaveV1 incoming, SalesDraftSaveV1 previous,
        Dictionary<Guid, SalesDraftLineV1> lines, bool quote)
    {
        var oldSchedules = previous.Schedules.ToDictionary(schedule => schedule.ScheduleId!.Value);
        var schedules = new Dictionary<Guid, SalesDraftScheduleV1>();
        foreach (var schedule in incoming.Schedules)
        {
            if (!lines.TryGetValue(schedule.OrderLineId, out var parent))
                throw Invalid("ORDER_DRAFT_SCHEDULE_PARENT_INVALID");
            ValidateSchedule(schedule, parent, quote);
            if (schedule.ScheduleId is Guid existing && (!oldSchedules.TryGetValue(existing, out var prior)
                    || prior.OrderLineId != schedule.OrderLineId))
                throw Invalid("ORDER_DRAFT_SCHEDULE_ID_INVALID");
            var scheduleId = schedule.ScheduleId ?? Guid.NewGuid();
            if (!schedules.TryAdd(scheduleId, schedule with { ScheduleId = scheduleId }))
                throw Invalid("ORDER_DRAFT_DUPLICATE_SCHEDULE");
        }
        foreach (var group in schedules.Values.GroupBy(schedule => schedule.OrderLineId))
            if (lines[group.Key].Quantity is { } total &&
                group.Sum(schedule => Quantity(schedule.Quantity)) > (quote ? Amount(total.Value) : Quantity(total)))
                throw Invalid("ORDER_DRAFT_SCHEDULE_QUANTITY_MISMATCH");
        return schedules.Values.ToArray();
    }

    internal static SalesDraftConditionV1[] MissingConditions(SalesDraftCreateV1 source, SalesDraftSaveV1 content)
    {
        var codes = new List<string>();
        if (source.SourceEvidence.Length == 0 && content.SupplementalSourceEvidence is not { Length: > 0 })
            codes.Add("SOURCE_EVIDENCE_REQUIRED");
        if (source.SourceKind == "EXTERNAL_AUTHORIZED") codes.Add("EXTERNAL_SOURCE_AUTHORITY_UNPROVEN");
        if (content.SoldTo is null) codes.Add("SOLD_TO_REQUIRED");
        if (content.BillTo is null) codes.Add("BILL_TO_REQUIRED");
        if (content.Payer is null) codes.Add("PAYER_REQUIRED");
        if (content.Currency is null) codes.Add("CURRENCY_REQUIRED");
        if (content.PaymentTerms is null) codes.Add("PAYMENT_TERMS_REQUIRED");
        if (content.DeliveryTerms is null) codes.Add("DELIVERY_TERMS_REQUIRED");
        if (content.ResponsibleActor is null) codes.Add("RESPONSIBLE_ACTOR_REQUIRED");
        if (content.ShipTo is null) codes.Add("SHIP_TO_REQUIRED");
        if (content.Lines.Length == 0) codes.Add("LINE_REQUIRED");
        var schedules = content.Schedules.ToLookup(row => row.OrderLineId);
        foreach (var line in content.Lines)
        {
            var prefix = "lines/" + line.DisplaySequence.ToString(CultureInfo.InvariantCulture) + "/";
            if (line.LineKind == "GOODS" && line.Item is null) codes.Add(prefix + "ITEM_REQUIRED");
            if (line.Quantity is null) codes.Add(prefix + "QUANTITY_REQUIRED");
            if (line.PriceTerms is null) codes.Add(prefix + "PRICE_REQUIRED");
            else
            {
                if (line.PriceTerms.TaxTreatment is null) codes.Add(prefix + "TAX_TREATMENT_REQUIRED");
                if (line.PriceTerms.RoundingPolicy is null) codes.Add(prefix + "ROUNDING_POLICY_REQUIRED");
                if (Amount(line.PriceTerms.UnitPrice, positive: false) == 0 && line.PriceTerms.ZeroPriceReason is null)
                    codes.Add(prefix + "ZERO_PRICE_REASON_REQUIRED");
            }
            var shares = schedules[line.OrderLineId ?? Guid.Empty];
            if (line.Quantity is { } quantity && shares.Sum(schedule => Quantity(schedule.Quantity)) !=
                (source.SourceKind == QuoteKind ? Amount(quantity.Value) : Quantity(quantity)))
                codes.Add(prefix + "SCHEDULE_ALLOCATION_INCOMPLETE");
            if (line.LineKind == "GOODS" && shares.Any(schedule => schedule.RequiredDate is null))
                codes.Add(prefix + "CUSTOMER_REQUIRED_DATE_REQUIRED");
            if (line.LineKind == "GOODS" && shares.Any(schedule => schedule.SupplyTarget?.Technical.Revision is null))
                codes.Add(prefix + "TECHNICAL_SCOPE_REQUIRED");
        }
        return codes.Take(MaxMembers)
            .Select(code => new SalesDraftConditionV1(code, Contract, null, "REQUIRED", "NOT_SATISFIED", null, "CONFIRM", ["CONFIRM"]))
            .ToArray();
    }

    internal static void RequireCompleteForConfirm(SalesDraftCreateV1 source, SalesDraftSaveV1 content)
    {
        if (MissingConditions(source, content).Length != 0) throw Invalid("ORDER_DRAFT_CONFIRM_INCOMPLETE");
    }
}
