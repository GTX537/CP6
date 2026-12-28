using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Entity.DomainModels.Fin;

namespace CP6.Core.Services.Fin.FundsEvidenceAdapters;

/// <summary>只返回当前观察结论，不交付原件、银行账号或可用于支付的许可。</summary>
public sealed record FundsVerificationV1(string Source, string? Method, string Status, string Reason)
{
    public bool IsExecutionPermit => false;
}

internal sealed record FundsLocatorV1(FinanceScopeV1 Scope, Guid AccountId, Guid StatementId, Guid LineId);
internal sealed record FundsReferenceV1(string Owner, Guid Id, Guid Version, string Digest);
internal sealed record FundsSubjectV1(FundsLocatorV1 Locator, string LocalRevision, FundsReferenceV1 Gl,
    string Currency, string Direction, string Amount);

// 登记、期望交易、原始证明和当前签发控制是四份独立输入。请求只能定位本方对象。
internal sealed record FundsRegistrationV1(string Source, string Contract, FinanceScopeV1 Scope,
    Guid Institution, Guid Issuer, string Owner, string Purpose, string Use, Guid OwnParty,
    Guid AccountId, Guid AccountVersion, string AccountKind, string Currency, int? Scale,
    DateTimeOffset From, DateTimeOffset Until, bool Enabled);

internal sealed record FundsClaimV1(string Source, string Contract, Guid Id, Guid Version, FundsSubjectV1 Subject,
    Guid Institution, Guid Issuer, string Owner, Guid AccountVersion, string AccountKind, string Method, string Purpose,
    Guid TransactionRoot, Guid Transaction, Guid Leg, Guid Payer, Guid Payee,
    string Gross, string Fee, string Amount, string State);

internal sealed record FundsProofV1(FundsClaimV1 Claim, DateTimeOffset From, DateTimeOffset Until, JsonElement Detail);
internal sealed record FundsControlV1(FundsReferenceV1 Reference, bool Verified, bool? Revoked, DateTimeOffset Until);
internal sealed record FundsObservationV1(FundsRegistrationV1 Registration, FundsClaimV1 Expected, string Original,
    FundsControlV1 Control, FundsObservationV1? Prior);

internal sealed record TransferV1(Guid SettlementRef);
internal sealed record CheckV1(Guid Issue, DateTimeOffset IssuedAt, Guid? Presentation, DateTimeOffset? PresentedAt,
    Guid? Clearance, DateTimeOffset? ClearedAt, Guid? Void, bool? Closed);
internal sealed record CashV1(Guid Policy, string PolicyCurrency, string Limit, Guid Delivery, DateTimeOffset DeliveredAt,
    Guid Receiver, Guid? AgentAuthority, Guid Receipt, Guid Cashier, bool QualifiedThen, bool? RequiresCurrent,
    bool? QualifiedNow, Guid Reviewer, bool ReviewerQualified, Guid Journal, string Kind);
internal sealed record RefundV1(Guid SettlementRef, FundsReferenceV1 Original, Guid OriginalRoot, Guid OriginalLeg);

internal interface IFundsSourceV1
{
    Task<FundsObservationV1?> ReadAsync(FundsLocatorV1 locator, CancellationToken ct);
}

internal static class FundsEvidenceContractV1
{
    internal const string Contract = "FUNDS-EVIDENCE-V1";
    internal const string Simulated = "SIMULATED";

    // 版本涵盖没有 RowVersion 的账户。流水的本地金额只用于比对，不能生成外部执行事实。
    internal static string LocalRevision(BankAccount account, BankStatement statement, BankStatementLine line)
        => GlAccountWorkflowStoreV1.Digest(GlAccountWorkflowStoreV1.Encode(new
        {
            account, statement.Id, statement.BankAccountId, statement.FiscalPeriodId, statement.CurrencyCd,
            statement.RowVersion, line
        }));

    internal static readonly JsonSerializerOptions Wire = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };
}
