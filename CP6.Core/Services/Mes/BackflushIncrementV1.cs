using System.Globalization;
using System.Numerics;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.BackflushReasonV1;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

// 冻结时保存精确原值和原件引用。库存换算比与单位用量不是同一口径。
internal sealed record BackflushRuleV1(MatEvidence UnitBasis, MatEvidence Usage, MatEvidence Loss,
    string UsageNumerator, string UsageDenominator, string LossNumerator, string LossDenominator, string FixedLoss, int Scale);

// 由调用方在当前租户按义务和冻结策略范围取回。运输流、代次和事件号均不重置账户。
internal sealed record BackflushAccountV1(MatBinding Binding, Guid ApplicationId, Guid BasisDomainId,
    string Selector, string Mode, BackflushRuleV1 Rule, ProductionMaterialBasisV1? Head,
    decimal SettledTarget, decimal Variance, bool FixedTriggered, bool Pending);

internal enum BackflushReasonV1
{
    Ready, Replay, OlderRevision, RevisionConflict, BindingMismatch, RuleUnproven, MissingPredecessor,
    Unresolved, ParentCaseRequired, InvalidQuantity, InvalidSettlement, QuantityOverflow
}

// 仅在效果确定后才能采用候选结算。未决时保留原头、原理论量及已触发的固定损耗。
internal sealed record BackflushResultV1(BackflushReasonV1 Reason, decimal Increment, BackflushAccountV1? OnSettlement);

internal static class BackflushIncrementV1
{
    private const decimal Limit = 10000000000000m;
    private const decimal Ticks = 100000000m;

    internal static BackflushResultV1 Calculate(BackflushAccountV1 account, WorkOrderMaterialPlanV1 plan,
        BackflushRuleV1? confirmed, Guid operationOccurrenceId, ProductionMaterialBasisV1 basis, string status)
    {
        static BackflushResultV1 Stop(BackflushReasonV1 reason) => new(reason, 0m, null);

        if (!MatchesPosition(account, plan, operationOccurrenceId)) return Stop(BindingMismatch);
        var binding = BindingProof(account.Binding);
        if (!MatchesBasis(account, binding, basis)) return Stop(BindingMismatch);
        if (account.Pending) return Stop(Unresolved);
        if (status is "CORRECTED" or "RETRACTED") return Stop(ParentCaseRequired);
        if (status != "VALID") return Stop(Unresolved);
        if (!TryRule(account, plan, confirmed, out var rate)) return Stop(RuleUnproven);

        var head = account.Head;
        decimal prior = 0m;
        if (head != null)
        {
            if (!MatchesBasis(account, binding, head) || !ValidLink(head) || !TryQuantity(head.Quantity, out prior) ||
                prior > 0 && !account.FixedTriggered || rate.Target(prior, account.FixedTriggered) != account.SettledTarget)
                return Stop(InvalidSettlement);
        }
        else if (account.SettledTarget != 0 || account.Variance != 0)
            return Stop(InvalidSettlement);

        if (account.Variance is <= -Limit or >= Limit || decimal.Round(account.Variance, 8) != account.Variance ||
            account.SettledTarget + account.Variance is < 0 or >= Limit)
            return Stop(InvalidSettlement);

        // 相同业务版只有完整原件一致才能认作重投。旧版不据当前头臆断历史内容。
        if (head != null && Revision(basis.Basis) <= Revision(head.Basis))
        {
            if (basis.Basis.Version != head.Basis.Version) return Stop(OlderRevision);
            return Stop(basis.Basis == head.Basis && basis.Previous == head.Previous && basis.Quantity == head.Quantity
                ? Replay : RevisionConflict);
        }
        if (!ValidLink(basis) || basis.Previous != head?.Basis) return Stop(MissingPredecessor);
        if (!TryQuantity(basis.Quantity, out var cumulative)) return Stop(InvalidQuantity);
        if (cumulative < prior) return Stop(ParentCaseRequired);

        var triggered = account.FixedTriggered || cumulative > 0;
        var target = rate.Target(cumulative, triggered);
        if (target == null || target.Value + account.Variance >= Limit) return Stop(QuantityOverflow);
        var settled = account with { Head = basis, SettledTarget = target.Value, FixedTriggered = triggered };
        return new(Ready, target.Value - account.SettledTarget, settled);
    }

    private static bool MatchesPosition(BackflushAccountV1 account, WorkOrderMaterialPlanV1 plan, Guid operation)
    {
        var b = account.Binding;
        return b != null && plan != null && account.Mode == "BACKFLUSH" && account.Selector is "GOOD" or "PROCESSED" &&
            account.ApplicationId != Guid.Empty && account.BasisDomainId != Guid.Empty && b.MaterialObligationId != Guid.Empty &&
            operation != Guid.Empty && operation == b.OperationId && operation == plan.OperationId &&
            Proof(b.TransitionRef, "MES_WO") && Version(b.TransitionRef.Ref.Version) &&
            Exact(plan.Bom, EngineeringBomValuesV1.Owner) && Valid(b.MbomOccurrenceRef, plan.Bom.Owner) &&
            plan.OccurrenceId != Guid.Empty && Guid.TryParse(b.MbomOccurrenceRef.Id, out var id) && id == plan.OccurrenceId &&
            b.MbomOccurrenceRef.Version == plan.Bom.Version && Valid(b.UnitRef) && b.UnitRef == plan.Planned?.UnitRef &&
            b.ExecutionScope != null && Equal(b.ExecutionScope, plan.Scope);
    }

    private static bool MatchesBasis(BackflushAccountV1 account, MatEvidence binding, ProductionMaterialBasisV1 item) =>
        item != null && item.ObligationId == account.Binding.MaterialObligationId &&
        item.ApplicationId == account.ApplicationId && item.Selector == account.Selector &&
        item.BasisDomainId == account.BasisDomainId && Exact(item.Basis, "MES_EXEC") &&
        item.Basis.Id == item.BasisDomainId && Version(item.Basis.Version) &&
        Proof(item.Binding, "MAT") && Guid.TryParse(item.Binding.Ref.Id, out var id) && id == item.ObligationId &&
        item.Binding.Ref.Version == binding.Ref.Version && item.Binding.Digest == binding.Digest;

    private static long Revision(EngineeringSourceRefV1 source) =>
        long.Parse(source.Version, CultureInfo.InvariantCulture);

    private static bool ValidLink(ProductionMaterialBasisV1 item) =>
        item.Previous is { } previous
            ? Exact(previous, "MES_EXEC") && previous.Id == item.BasisDomainId && Version(previous.Version) &&
              Revision(previous) == Revision(item.Basis) - 1
            : item.Basis.Version == "1";

    private static bool TryQuantity(string? text, out decimal quantity)
    {
        try
        {
            quantity = Number(text);
            return true;
        }
        catch (OrderPriceCorrectionException error) when (error.Message == "INVALID_QUANTITY")
        {
            quantity = 0;
            return false;
        }
    }

    private static bool TryRule(BackflushAccountV1 account, WorkOrderMaterialPlanV1 plan, BackflushRuleV1? confirmed,
        out Rate rate)
    {
        rate = default;
        var r = account.Rule;
        if (r == null || r != confirmed || !Proof(r.UnitBasis, "PLM") || !Proof(r.Usage, "PLM") || !Proof(r.Loss, "PLM") ||
            r.UnitBasis != plan.UnitBasis || r.Usage != plan.Usage || r.Loss != plan.Loss ||
            r.Usage.Ref != account.Binding.UsageBasisRef || r.Loss.Ref != account.Binding.LossRuleRef ||
            !RatioTerm(r.UsageNumerator) || !RatioTerm(r.UsageDenominator) || !RatioTerm(r.LossDenominator) ||
            r.LossNumerator != "0" && !RatioTerm(r.LossNumerator) || r.Scale is < 0 or > 8 ||
            !TryQuantity(r.FixedLoss, out var fixedLoss)) return false;

        static BigInteger Term(string value) => BigInteger.Parse(value, CultureInfo.InvariantCulture);
        var lossDenominator = Term(r.LossDenominator);
        rate = new(Term(r.UsageNumerator) * (lossDenominator + Term(r.LossNumerator)),
            Term(r.UsageDenominator) * lossDenominator, new BigInteger(fixedLoss * Ticks), BigInteger.Pow(10, 8 - r.Scale));
        return true;
    }

    private readonly record struct Rate(BigInteger Numerator, BigInteger Denominator, BigInteger FixedTicks, BigInteger Step)
    {
        internal decimal? Target(decimal cumulative, bool triggered)
        {
            // 基数和固定损耗先无损转为八位小数的整数刻度。合并分数后只在最终尺度上进位一次。
            var ticks = new BigInteger(cumulative * Ticks) * Numerator;
            if (triggered) ticks += FixedTicks * Denominator;
            var units = BigInteger.DivRem(ticks, Denominator * Step, out var remainder);
            if (!remainder.IsZero) units++;
            var rounded = units * Step;
            return rounded >= BigInteger.Pow(10, 21) ? null : (decimal)rounded / Ticks;
        }
    }
}
