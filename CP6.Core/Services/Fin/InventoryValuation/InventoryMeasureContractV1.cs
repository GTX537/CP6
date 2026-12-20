using CP6.Core.Services.Wms;
using System.Text.Json;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryMathV1;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

// 专业来源的身份是账套内不变的计量业务号。改政策、改传输版本不能另造经济份额。
internal sealed record MeasureInputV1(Guid Tenant, Guid Environment, Guid Ledger, Guid WorkId, long Revision,
    InventoryScopeV1 Scope, string PoolKey, string Item, string Uom, string Currency, string Quantity,
    DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, DateTimeOffset EffectiveFrom, DateTimeOffset ExpiresAt,
    string Qualification, FinanceApprovalV1 Policy, string Method, string NegativeRule, string Rounding, int Scale,
    MeasureStandardV1? Standard, LayerAllocationSetV1? Specific, InventoryAdvanceV1? Advance, MeasureChargeV1[] Charges);

internal sealed record MeasureStandardV1(ReceiptPriceV1 Cost, FinanceApprovalV1 Approval,
    FinanceApprovalV1 VariancePolicy, DateTimeOffset EffectiveFrom, DateTimeOffset EffectiveTo);
internal sealed record MeasureFxV1(string Id, string Version, string FromCurrency, string ToCurrency, string Numerator,
    string Denominator, DateTimeOffset ValidFrom, DateTimeOffset ExpiresAt, string Qualification);
internal sealed record MeasureChargeV1(string Kind, InventoryMoneyV1 Amount, string Basis, MeasureWeightV1[] Weights,
    MeasureFxV1? Fx, FulfilmentRefV1? FxRef);
internal sealed record MeasureWeightV1(Guid LayerId, string Weight);
internal sealed record LayerAllocationSetV1(LayerAllocationV1[] Allocations, string Digest);
internal sealed record LayerAllocationV1(FulfilmentRefV1 LayerRef, FulfilmentRefV1 SourcePortionRef, long ExpectedLayerVersion,
    string Quantity, string Uom, string Currency, MeasureRangeV1[] Ranges, SpecificFxV1? Fx = null);
internal sealed record SpecificFxV1(InventoryScopeV1 Scope, FulfilmentRefV1 LayerRef, InventoryMoneyV1 OriginalUnit,
    MeasureFxV1 Rate, FulfilmentRefV1 RateRef, FulfilmentRefV1 Current);
internal sealed record MeasureRangeV1(string From, string To);

internal sealed record MeasureLayerV1(Guid LayerId, FulfilmentRefV1 LayerRef, FulfilmentRefV1 SourcePortionRef,
    Guid ReceiptId, Guid PartId, DateTimeOffset AvailableAt, DateTimeOffset OccurredAt, string SourceOwner,
    string SourceType, string SourceId, string SourceLineId, string SourceVersion, long Version, string OriginalQty,
    string OriginalRaw, string Currency, string Uom, MeasureRangeV1[] Used, bool Provisional);

internal sealed record MeasureUseV1(Guid LayerId, FulfilmentRefV1 LayerRef, FulfilmentRefV1 SourcePortionRef,
    Guid ReceiptId, Guid PartId, long LayerVersion, string BeforeQty, string TakeQty, string AfterQty,
    MeasureRangeV1[] Ranges, Rounded Cost, bool Provisional);
internal sealed record MeasureLineV1(string Kind, Guid LayerId, Rounded Amount);
internal sealed record MeasurePlanV1(string State, string? Reason, string Method, string Item, string Currency, string Uom,
    string Quantity, string PoolKey, long PoolVersion, Revision? PoolAfter, MeasureUseV1[] Uses,
    MeasureLineV1[] Lines, string? Total, string? Variance, string? Extra, string? GrandTotal);
internal sealed record CalculationV1(MeasurePlanV1 Plan, Balance After);

internal static class MeasureAuthorityV1
{
    internal static void Require(MeasureInputV1 input, DateTimeOffset at)
    {
        if (input.Qualification != "QUALIFIED" || input.RecordedAt > at || input.OccurredAt > at ||
            input.EffectiveFrom > input.OccurredAt || input.ExpiresAt <= at || !input.Policy.Approved(input.OccurredAt) ||
            !IsId(input.Item) || !IsId(input.Uom) || input.Scale is < 0 or > 8 ||
            input.Rounding is not ("HALF_EVEN" or "HALF_UP") || Qty(input.Quantity).N.Sign <= 0 ||
            input.Method is not ("FIFO" or "STANDARD" or "MOVING_AVERAGE" or "SPECIFIC_IDENTIFICATION") ||
            input.NegativeRule is not ("BLOCK" or "PENDING_MISSING_LAYERS" or "APPROVED_PROVISIONAL_LAYER") ||
            (input.Method == "STANDARD") != (input.Standard != null) ||
            (input.Method == "SPECIFIC_IDENTIFICATION") != (input.Specific != null) ||
            (input.NegativeRule == "APPROVED_PROVISIONAL_LAYER") != (input.Advance != null))
            throw Stale("INV_GATE_POLICY_UNPROVEN");
        if (input.Standard is { } standard && (standard.EffectiveFrom > input.OccurredAt ||
            standard.EffectiveTo <= input.OccurredAt || !standard.Approval.Approved(input.OccurredAt) ||
            !standard.VariancePolicy.Approved(input.OccurredAt) || standard.Cost.Approval != "APPROVED" ||
            standard.Cost.Currency != input.Currency || standard.Cost.Unit != input.Uom ||
            !IsId(standard.Cost.Id) || !IsId(standard.Cost.Version) || Money(standard.Cost.UnitValue).N.Sign <= 0))
            throw Stale("INV_GATE_STANDARD_UNPROVEN");
        if (input.Specific is { } set && (set.Allocations.Length is < 1 or > 500 ||
            set.Digest != Hash(set.Allocations) || set.Allocations.Any(a => a == null || a.LayerRef == null ||
                a.SourcePortionRef == null || a.Ranges.Length is < 1 or > 256)))
            throw Stale("INV_GATE_ALLOCATION_INVALID");
        if (input.Specific != null)
            foreach (var row in input.Specific.Allocations)
                if (row.Fx is { } fx) _ = SpecificUnit(input, row, fx, at);
        if (input.Charges.Length > 3 || input.Charges.Any(x => x == null || x.Kind is not ("FREIGHT" or "TAX" or "OTHER")) ||
            input.Charges.Select(x => x.Kind).Distinct().Count() != input.Charges.Length)
            throw Stale("INV_GATE_CHARGE_INVALID");
        foreach (var charge in input.Charges) _ = Charge(input, charge, at);
    }

    internal static Fraction SpecificUnit(MeasureInputV1 input, LayerAllocationV1 row, SpecificFxV1 fx, DateTimeOffset at)
    {
        if (fx.Scope != input.Scope || !SameReference(fx.LayerRef, row.LayerRef) ||
            !SameReference(fx.RateRef, fx.Current) || fx.OriginalUnit.Currency == input.Currency)
            throw Stale("INV_GATE_FX_INVALID");
        return ConvertAmount(input, fx.OriginalUnit, fx.Rate, fx.RateRef, at);
    }

    internal static Fraction Charge(MeasureInputV1 input, MeasureChargeV1 charge, DateTimeOffset at)
    {
        if (charge.Basis is not ("QUANTITY" or "VALUE" or "EXPLICIT") ||
            charge.Basis != "EXPLICIT" && charge.Weights.Length != 0) throw Stale("INV_GATE_CHARGE_INVALID");
        return ConvertAmount(input, charge.Amount, charge.Fx, charge.FxRef, at);
    }

    private static Fraction ConvertAmount(MeasureInputV1 input, InventoryMoneyV1 source, MeasureFxV1? fx,
        FulfilmentRefV1? rateRef, DateTimeOffset at)
    {
        var amount = Money(source.Amount);
        if (source.Scale is < 0 or > 8 || amount.N.Sign < 0) throw Stale("INV_GATE_CHARGE_INVALID");
        if (source.Currency == input.Currency)
        {
            if (fx != null || rateRef != null || source.Scale != input.Scale)
                throw Stale("INV_GATE_FX_INVALID");
            return amount;
        }
        if (fx == null || !IsId(fx.Id) || !IsId(fx.Version) || fx.FromCurrency != source.Currency ||
            fx.FromCurrency.Length != 3 || fx.FromCurrency.Any(c => c is < 'A' or > 'Z') ||
            fx.ToCurrency != input.Currency || fx.Qualification != "QUALIFIED" || fx.ValidFrom > input.OccurredAt ||
            fx.ExpiresAt <= at || !SameReference(rateRef, Ref("TREASURY-FX", fx.Id, fx.Version, fx)) ||
            !PositiveInteger(fx.Numerator) || !PositiveInteger(fx.Denominator)) throw Stale("INV_GATE_FX_INVALID");
        return amount * Money(fx.Numerator) / Money(fx.Denominator);
    }

    internal static Fraction BaseQuantity(string quantity, string numerator, string denominator)
    {
        if (!PositiveInteger(numerator) || !PositiveInteger(denominator)) throw Stale("INV_GATE_CONVERSION_INVALID");
        var result = Qty(quantity) * Money(numerator) / Money(denominator);
        if (new Fraction(result.Units(12), System.Numerics.BigInteger.Pow(10, 12)) != result)
            throw Stale("UOM_NON_INTEGRAL_AT_SUPPORTED_SCALE");
        return result;
    }

    private static bool PositiveInteger(string value) => value.Length != 0 && value[0] != '0' && value.All(char.IsAsciiDigit);
    internal static bool SameReference(FulfilmentRefV1? left, FulfilmentRefV1 right)
    {
        if (left == null || !IsId(left.Id) || !IsId(left.Version) || left.Owner != right.Owner ||
            left.Version != right.Version || left.Digest is not { Length: 64 } || left.Digest != right.Digest) return false;
        return Guid.TryParse(right.Id, out var id) ? id != Guid.Empty && Guid.TryParse(left.Id, out var other) && other == id :
            left.Id == right.Id;
    }
}
