using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

public sealed partial class ManufacturingRateOwnerV1
{
    internal const string EstimateRateOwner = "Main.Fin.ManufacturingRate.v1";
    internal const string ZeroRatePolicyPurpose = "ZERO_RATE_POLICY";
    internal const string ZeroRateBasisPurpose = "ZERO_RATE_BASIS";

    internal sealed record EstimateZeroRateApproval(EstimatePriceSourceRefV2 Policy, EstimatePriceSourceRefV2 Basis);

    internal sealed record EstimateRate(EstimatePriceSourceRefV2 Reference, string Amount, string Currency, string Unit,
        Guid OperationId, string? OwnerWatermark, EstimateZeroRateApproval? ZeroRateApproval);

    private sealed record ZeroRateApprovalRow(Guid PolicyApprovalId, Guid BasisApprovalId, string PolicyDigest, string BasisDigest);

    internal async Task<EstimateRate> ReadForEstimate(OperationsAccessV1 access, string legal, Guid id, long? exact,
        DateOnly basis, string unit, Guid? financeContext, bool current, CancellationToken ct)
    {
        if (!access.OwnsContext(db) || db.Database.CurrentTransaction is null) throw MissingRate();
        await access.ActionAsync(OperationsOwnerV1.FinCost, "view", ct);
        await scope.GateAsync(false, ct);
        var candidates = financeContext is Guid context
            ? new[] { await scope.RequireContextAsync(context, access.ActorId, ct) }
            : await scope.ListAsync(access.ActorId, ct);
        var ledgers = candidates.Where(x => x.LegalEntityKey == legal);
        foreach (var ledger in ledgers)
        {
            var rate = await store.Versions(ledger.Id).SingleOrDefaultAsync(x => x.Id == id, ct);
            if (rate is null) continue;
            // 普通版本读取的全部 Owner 门先于停用、有效期或版本不符的判断。
            await RequireReadableAsync(access, rate, ct);
            var head = await store.ManagedHeadAsync(ledger.Id, rate, ct);
            if (head is null) throw MissingRate();
            if (head != id) await RequireReadableAsync(access, await store.RateAsync(ledger.Id, head.Value, ct), ct);
            var segments = await store.SegmentsAsync(ledger.Id, rate, ct);
            await RequireTimelineVisibilityAsync(ledger, access, segments, ct);
            if (exact is not null && rate.Revision != exact) throw MissingRate();
            string? watermark = null;
            if (current)
            {
                var control = await store.ControlAsync(ledger.Id, rate, ct);
                if (control?.State != "ACTIVE" || !segments.Any(x => x.RateId == id && x.From <= basis && (x.ToExclusive is null || basis < x.ToExclusive)))
                    throw new OrderPriceCorrectionException("EST_SOURCE_STALE", 412);
                await PinSourcesAsync(access, rate, capture: false, ct);
                watermark = CommercialCanonicalV1.Digest("EST-MFG-RATE-GUARD-2", new
                {
                    control.Revision, control.State, rate.WorkCenterSource, rate.OperationSourceVersion,
                    segments = segments.Select(x => new { x.RateId, x.From, x.ToExclusive }).OrderBy(x => x.From).ThenBy(x => x.RateId).ToArray()
                });
            }
            var amount = unit switch
            {
                "PERSON_HOUR" => rate.LaborRate,
                "MACHINE_HOUR" => rate.OverheadRate,
                _ => throw new OrderPriceCorrectionException("EST_RATE_UNIT_UNSUPPORTED", 422)
            };
            // 保留费率数值，按 EST 的定点合同去掉无意义尾零。
            var amountText = amount.ToString("0.############################", CultureInfo.InvariantCulture);
            EstimateSheetPriceValuesV2.EstUnits(amountText, isRate: true);
            EstimateZeroRateApproval? zeroRateApproval = null;
            if (current && amount == 0)
            {
                zeroRateApproval = await ReadEstimateZeroRateApproval(ledger, rate, ct);
                if (zeroRateApproval is not null)
                    watermark = CommercialCanonicalV1.Digest("EST-MFG-ZERO-RATE-GUARD-1", new { watermark, zeroRateApproval });
            }
            var digest = CommercialCanonicalV1.Digest("EST-MFG-RATE-1",
                new { LedgerId = ledger.Id, ledger.Currency, RateId = rate.Id, rate.Revision, rate.OperationId, rate.WorkCenterId,
                    rate.PolicyVersionId, rate.BasisId, rate.WorkCenterSource, rate.OperationSourceVersion, Amount = amountText, unit });
            access.AtCommit(async token =>
            {
                if (!await scope.CanUseLedgerAsync(ledger.Id, access.ActorId, token)) throw MissingRate();
            });
            return new(new(EstimateRateOwner, id.ToString("D"), rate.Revision.ToString(CultureInfo.InvariantCulture),
                digest, unit), amountText, ledger.Currency, unit, rate.OperationId, watermark, zeroRateApproval);
        }
        throw MissingRate();
    }

    private async Task<EstimateZeroRateApproval?> ReadEstimateZeroRateApproval(ManufacturingFinanceScopeV1.LedgerRow ledger,
        ManufacturingRateStoreV1.RateRow rate, CancellationToken ct)
    {
        // 在 Fin 的共享围栏内核对发布时使用的同一组原件，仅向 EST 披露批准引用与摘要。
        var approval = await db.Database.SqlQuery<ZeroRateApprovalRow>($"""
            SELECT p.approval_id AS "PolicyApprovalId", b.approval_id AS "BasisApprovalId",
                encode(pg_catalog.sha256(convert_to(to_jsonb(p)::text,'UTF8')),'hex') AS "PolicyDigest",
                encode(pg_catalog.sha256(convert_to(to_jsonb(b)::text,'UTF8')),'hex') AS "BasisDigest"
            FROM cp6_fin_mfg_v1.policies p
            JOIN cp6_fin_mfg_v1.rate_bases b
              ON (b.tenant_id,b.ledger_id,b.policy_version_id)=(p.tenant_id,p.ledger_id,p.version_id)
            WHERE p.tenant_id={db.CurrentTenantId} AND p.ledger_id={ledger.Id} AND p.version_id={rate.PolicyVersionId}
              AND p.currency={ledger.Currency} AND p.enabled AND p.allow_zero_rate
              AND b.id={rate.BasisId} AND b.enabled AND b.zero_evidenced
              AND b.work_center_id={rate.WorkCenterId} AND b.operation_id={rate.OperationId}
              AND daterange(p.valid_from,p.to_exclusive,'[)') @> daterange({rate.From},{rate.ToExclusive},'[)')
              AND daterange(b.valid_from,b.to_exclusive,'[)') @> daterange({rate.From},{rate.ToExclusive},'[)')
            """).SingleOrDefaultAsync(ct);
        if (approval is null || approval.PolicyApprovalId == Guid.Empty || approval.BasisApprovalId == Guid.Empty)
            return null;
        return new(
            new(EstimateRateOwner, approval.PolicyApprovalId.ToString("D"), rate.PolicyVersionId.ToString("D"), approval.PolicyDigest, ZeroRatePolicyPurpose),
            new(EstimateRateOwner, approval.BasisApprovalId.ToString("D"), rate.BasisId.ToString("D"), approval.BasisDigest, ZeroRateBasisPurpose));
    }
}
