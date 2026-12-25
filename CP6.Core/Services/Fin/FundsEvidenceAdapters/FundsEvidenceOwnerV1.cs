using System.Globalization;
using System.Text.Json;
using static CP6.Core.Services.Fin.FundsEvidenceAdapters.FundsEvidenceContractV1;

namespace CP6.Core.Services.Fin.FundsEvidenceAdapters;

/// <summary>只核一份已发生的外部事实。AVAILABLE 仅指证据可读且当前完整，不表示已认领或允许执行。</summary>
internal static class FundsEvidenceOwnerV1
{
    internal static FundsVerificationV1 Verify(FundsSubjectV1 local, FundsObservationV1 item, DateTimeOffset now)
    {
        try { return Evaluate(local, item, now); }
        catch (JsonException) { return Reject("ORIGINAL_INVALID"); }
    }

    private static FundsVerificationV1 Reject(string reason) => new(Simulated, null, "UNPROVEN", reason);
    private static FundsVerificationV1 Complete(string method) => new(Simulated, method, "AVAILABLE", "EVIDENCE_COMPLETE");

    private static FundsVerificationV1 Evaluate(FundsSubjectV1 local, FundsObservationV1 item, DateTimeOffset now)
    {
        if (item is not { Registration: { } reg, Expected: { } expected, Control: { Reference: { } reference } control }
            || string.IsNullOrWhiteSpace(item.Original)) return Reject("PROOF_MISSING");
        if (reg.Source != Simulated || reg.Contract != Contract || !reg.Enabled || reg.Use != "OWN_FUNDS"
            || reg.Institution == Guid.Empty || reg.Issuer == Guid.Empty || reg.OwnParty == Guid.Empty
            || reg.AccountVersion == Guid.Empty || reg.AccountId != local.Locator.AccountId
            || reg.Scope != local.Locator.Scope || reg.Currency != local.Currency || reg.Scale is not (>= 0 and <= 8))
            return Reject("REGISTRATION_UNPROVEN");
        if (control.Revoked == true) return Reject("REVOKED");
        if (!control.Verified || control.Revoked != false || reference.Id == Guid.Empty || reference.Version == Guid.Empty ||
            reference.Owner != reg.Owner || reference.Digest != GlAccountWorkflowStoreV1.Digest(item.Original))
            return Reject("ISSUANCE_UNPROVEN");
        var proof = JsonSerializer.Deserialize<FundsProofV1>(item.Original, Wire);
        if (proof?.Claim is not { } claim || proof.Detail.ValueKind != JsonValueKind.Object) return Reject("PROOF_MISSING");
        if (reg.From == default || reg.From > now || reg.Until <= now || control.Until <= now ||
            proof.From < reg.From || proof.From > now || proof.Until <= now)
            return Reject("EVIDENCE_EXPIRED");
        if (claim != expected || claim.Id != reference.Id || claim.Version != reference.Version ||
            claim.Contract != Contract || claim.Source != Simulated || claim.Issuer != reg.Issuer ||
            claim.Institution != reg.Institution || claim.Owner != reg.Owner || claim.AccountVersion != reg.AccountVersion ||
            claim.AccountKind != reg.AccountKind || claim.Purpose != reg.Purpose) return Reject("ORIGINAL_MISMATCH");
        if (claim.Subject != local || !ValidSubject(local)) return Reject("SUBJECT_MISMATCH");
        var cash = claim.Method == "CASH";
        if (reg.Owner != (cash ? "CASH" : "BANK") || reg.AccountKind != (cash ? "OWN_CASH" : "OWN_BANK") ||
            claim.TransactionRoot == Guid.Empty || claim.Transaction == Guid.Empty || claim.Leg == Guid.Empty ||
            claim.Payer == Guid.Empty || claim.Payee == Guid.Empty || claim.Payer == claim.Payee ||
            (local.Direction == "OUT" ? claim.Payer : claim.Payee) != reg.OwnParty) return Reject("IDENTITY_UNPROVEN");
        var refund = claim.Method == "REFUND";
        var purpose = (refund, local.Direction) switch
        {
            (true, "IN") => "SUPPLIER_REFUND",
            (true, "OUT") => "CUSTOMER_REFUND",
            (false, "OUT") => "SUPPLIER_PAYMENT",
            _ => "CUSTOMER_RECEIPT"
        };
        if (claim.Purpose != purpose || !refund && item.Prior != null) return Reject("PURPOSE_MISMATCH");
        int scale = reg.Scale.Value;
        if (!Money(claim.Amount, scale, out var amount) || amount <= 0 || claim.Amount != local.Amount ||
            !Money(claim.Gross, scale, out var gross) || !Money(claim.Fee, scale, out var fee) || gross - fee != amount)
            return Reject("AMOUNT_UNPROVEN");

        return claim.Method switch
        {
            "TRANSFER" => claim.State == "SETTLED" && proof.Detail.Deserialize<TransferV1>(Wire) is { } transfer
                && transfer.SettlementRef != Guid.Empty ? Complete("TRANSFER") : Reject("SETTLEMENT_UNPROVEN"),
            "CHECK" => Check(claim.State, proof.Detail.Deserialize<CheckV1>(Wire)!, now),
            "CASH" => Cash(claim, proof.Detail.Deserialize<CashV1>(Wire)!, scale, amount, now),
            "REFUND" => Refund(claim, proof.Detail.Deserialize<RefundV1>(Wire)!, item.Prior, now),
            _ => Reject("METHOD_UNPROVEN")
        };
    }

    private static bool ValidSubject(FundsSubjectV1 subject) =>
        subject is { Locator.Scope: { } scope, Gl: { Owner: "FIN-MASTER" } gl, Direction: "IN" or "OUT" } &&
        scope.TenantId != Guid.Empty && !string.IsNullOrWhiteSpace(scope.EnvironmentId) &&
        !string.IsNullOrWhiteSpace(scope.LegalEntityKey) && !string.IsNullOrWhiteSpace(scope.LedgerKey) &&
        scope.Mode == "REAL" && subject.Locator.AccountId != Guid.Empty && subject.Locator.StatementId != Guid.Empty &&
        subject.Locator.LineId != Guid.Empty && gl.Id != Guid.Empty && gl.Version != Guid.Empty &&
        !string.IsNullOrWhiteSpace(subject.Currency) && Digest(gl.Digest) && Digest(subject.LocalRevision);

    private static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    // 规范十进制串最多 20 位整数和固定 8 位小数。先检查位数，再无损解析，币种精度之外只能为零。
    private static bool Money(string? value, int scale, out decimal result)
    {
        result = 0;
        return value is { Length: >= 10 and <= 29 } && value[^9] == '.' &&
            decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result) &&
            result.ToString("F8", CultureInfo.InvariantCulture) == value && decimal.Round(result, scale) == result;
    }

    private static FundsVerificationV1 Check(string state, CheckV1 chain, DateTimeOffset now)
    {
        bool presented = chain.Presentation.HasValue && chain.Presentation != Guid.Empty &&
            chain.PresentedAt >= chain.IssuedAt && chain.PresentedAt <= now;
        bool cleared = chain.Clearance.HasValue && chain.Clearance != Guid.Empty &&
            chain.ClearedAt >= chain.PresentedAt && chain.ClearedAt <= now;
        if (chain.Issue == Guid.Empty || chain.IssuedAt == default || chain.IssuedAt > now ||
            !presented && (chain.Presentation != null || chain.PresentedAt != null) ||
            !cleared && (chain.Clearance != null || chain.ClearedAt != null))
            return Reject("CHECK_CHAIN_UNPROVEN");
        if (state == "VOID")
            return !cleared && chain.Void.HasValue && chain.Void != Guid.Empty && chain.Closed == true
                ? new(Simulated, "CHECK", "OBSERVED", "VOID_CLOSED") : Reject("VOID_UNPROVEN");
        if (chain.Void != null || chain.Closed != null) return Reject("CHECK_CHAIN_UNPROVEN");
        if (state == "CLEARED" && presented && cleared) return Complete("CHECK");
        if (!cleared && (state == "ISSUED" && !presented || state == "PRESENTED" && presented || state == "UNKNOWN"))
            return new(Simulated, "CHECK", "OBSERVED", state);
        return Reject("CHECK_CHAIN_UNPROVEN");
    }

    private static FundsVerificationV1 Cash(FundsClaimV1 claim, CashV1 cash, int scale, decimal amount, DateTimeOffset now)
    {
        if (cash.Policy == Guid.Empty || cash.PolicyCurrency != claim.Subject.Currency ||
            !Money(cash.Limit, scale, out var limit) || amount > limit) return Reject("CASH_POLICY_UNPROVEN");
        if (claim.State != "DELIVERED" || cash.Kind != "HANDOVER" || cash.Delivery == Guid.Empty ||
            cash.DeliveredAt == default || cash.DeliveredAt > now || cash.Receipt == Guid.Empty || cash.Journal == Guid.Empty ||
            cash.Receiver == Guid.Empty || (cash.Receiver == claim.Payee ? cash.AgentAuthority != null
                : cash.AgentAuthority is null || cash.AgentAuthority == Guid.Empty)) return Reject("HANDOVER_UNPROVEN");
        if (cash.Cashier == Guid.Empty || !cash.QualifiedThen || cash.RequiresCurrent is null ||
            cash.RequiresCurrent.Value && cash.QualifiedNow != true || cash.Reviewer == Guid.Empty ||
            cash.Reviewer == cash.Cashier || !cash.ReviewerQualified) return Reject("CASHIER_UNPROVEN");
        return Complete("CASH");
    }

    private static FundsVerificationV1 Refund(FundsClaimV1 claim, RefundV1 link, FundsObservationV1? prior, DateTimeOffset now)
    {
        // 原款保留其独立的原件与控制，不递归接受“退款的退款”。
        if (claim.State != "SETTLED" || link.SettlementRef == Guid.Empty ||
            prior is not { Prior: null, Expected: { Subject: { } original } paid, Control: { Reference: { } reference } }
            || paid.Method is not ("TRANSFER" or "CHECK" or "CASH") || !ValidSubject(original) ||
            reference != link.Original || link.OriginalRoot != paid.TransactionRoot || link.OriginalLeg != paid.Leg ||
            paid.Id == claim.Id || paid.TransactionRoot == claim.TransactionRoot || paid.Transaction == claim.Transaction ||
            original.Locator.Scope != claim.Subject.Locator.Scope || original.Locator.AccountId != claim.Subject.Locator.AccountId ||
            original.Locator.LineId == claim.Subject.Locator.LineId || paid.AccountVersion != claim.AccountVersion ||
            original.Currency != claim.Subject.Currency || original.Direction == claim.Subject.Direction ||
            paid.Payer != claim.Payee || paid.Payee != claim.Payer ||
            Evaluate(original, prior, now).Status != "AVAILABLE" ||
            decimal.Parse(claim.Amount, CultureInfo.InvariantCulture) > decimal.Parse(paid.Amount, CultureInfo.InvariantCulture))
            return Reject("CASH_STILL_EXECUTED");
        return Complete("REFUND");
    }
}
