using CP6.Core.Services.Wms;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryMathV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

internal sealed record FinanceApprovalV1(string Id, string Version, string Decision, DateTimeOffset ApprovedAt)
{
    internal bool Approved(DateTimeOffset at) => IsId(Id) && IsId(Version) && Decision == "APPROVED" && ApprovedAt <= at;
    internal FulfilmentRefV1 Reference => Ref("MAIN-FINANCE", Id, Version, new { Id, Version, Decision, ApprovedAt });
}

internal sealed record InventoryAdvanceV1(FinanceApprovalV1 Approval, ReceiptPriceV1 Cost, string MaxQuantity,
    string MaxAmount, DateTimeOffset ExpiresAt, DateTimeOffset TrueUpDueAt, string CorrectionOwner)
{
    internal bool Valid(string uom, string currency, Fraction quantity, DateTimeOffset at) =>
        Approval.Approved(at) && IsId(Cost.Id) && IsId(Cost.Version) && Cost.Approval == "APPROVED" &&
        Cost.Unit == uom && Cost.Currency == currency && Money(Cost.UnitValue).N.Sign > 0 &&
        Qty(MaxQuantity).CompareTo(quantity) >= 0 && Money(MaxAmount).CompareTo(quantity * Money(Cost.UnitValue)) >= 0 &&
        ExpiresAt > at && TrueUpDueAt >= ExpiresAt && IsId(CorrectionOwner);

    internal object Wire(int scale) => new
    {
        kind = "APPROVED_PROVISIONAL", approvalRef = Approval.Reference,
        costRef = Ref("MAIN-FINANCE", Cost.Id, Cost.Version, Cost),
        maxQuantity = new { value = MaxQuantity, uom = Cost.Unit },
        maxAmount = new InventoryMoneyV1(MaxAmount, Cost.Currency, scale), ExpiresAt, TrueUpDueAt, CorrectionOwner
    };
}

internal sealed record InventoryZeroV1(string ZeroReason, Guid PurchaseLine, FinanceApprovalV1 Authority,
    DateTimeOffset? ExpiresAt)
{
    internal bool Valid(Guid line, DateTimeOffset at) => PurchaseLine == line && line != Guid.Empty &&
        Authority.Approved(at) && (ExpiresAt == null || ExpiresAt > at) &&
        ZeroReason is "FREE_OF_CHARGE" or "NO_VALUE_TRANSFER" or "APPROVED_ZERO_STANDARD" or "OTHER_APPROVED_ZERO";
    internal object Wire(ReceiptEvidenceTargetV1 target) => new
    {
        ZeroReason, evidenceRef = Ref("PUR-PO-01", Id(PurchaseLine), Id(target.PoRevision), new { target, ZeroReason }),
        authorityRef = Authority.Reference, ExpiresAt
    };
}

// 该分支只来自随同收货原始依据交付的专业政策，客户端不能补签批准。
internal sealed record MissingCostV1(string Kind, InventoryAdvanceV1? Provisional, InventoryZeroV1? Zero)
{
    internal ReceiptPriceV1? Resolve(InventoryEvidenceV1 input, string uom, DateTimeOffset at)
    {
        var currency = input.Policy.Currency;
        if (input.Price != null && (input.Price.Approval != "APPROVED" || input.Price.Unit != uom ||
            input.Price.Currency != currency || Money(input.Price.UnitValue) != Fraction.Zero)) return null;
        if (Kind == "APPROVED_PROVISIONAL_VALUE" && Zero == null && Provisional != null &&
            Provisional.Valid(uom, currency, Qty(input.Target.BaseQuantity), at)) return Provisional.Cost;
        if (Kind == "LEGAL_ZERO_WITH_EVIDENCE" && Provisional == null && Zero != null && Zero.Valid(input.Target.PoLine, at))
            return new(Zero.Authority.Id, Zero.Authority.Version, "APPROVED", "0", uom, currency);
        return null;
    }

    internal object Wire(InventoryEvidenceV1 input) => Kind switch
    {
        "APPROVED_PROVISIONAL_VALUE" => new { Kind, provisional = Provisional!.Wire(input.Policy.Scale) },
        "LEGAL_ZERO_WITH_EVIDENCE" => new { Kind, zeroEvidence = Zero!.Wire(input.Target) },
        _ => new { Kind }
    };
}
