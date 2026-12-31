using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    private SalesAdmission? activeSales;

    // 只有本次 OfferRun 完成共同门校验后，才把本次事务、计划和实际证据交给销售。
    // 事务结束、重试或复制参数均不能延续准入。
    internal sealed record SalesAdmission(FormalQuoteOwnerV1 Issuer, NpgsqlTransaction Transaction,
        OperationsAccessV1 Access, PartnerValidation Validation, QuoteAllocationStoreV1 Store, QuoteIssueStoreV1 Vault,
        QuoteSalesSubjectV1 Subject, QuoteStateV1 Seal, QuoteControlV1 Control, QuoteIntentRevisionV1 Intent,
        QuoteOrderVectorV1 Expected, QuoteAllocationPlanV1 Plan, QuoteOrderPreviewV1? Prior,
        QuoteAcceptanceReceiptV1 Acceptance, QuoteCustomerEvidenceV1 Evidence, QuotePartnerResultV1 AcceptedUse,
        QuoteOfferBindingV1 Binding, bool Adopting)
    {
        internal QuoteSalesProofV1? Proof { get; set; }
        private readonly Guid transactionId = Issuer.TransactionId;

        internal bool Matches(CP6Context context, NpgsqlTransaction tx) =>
            ReferenceEquals(this, Issuer.activeSales) && Access.HoldsWriteFence && Access.OwnsContext(context) &&
            Subject.Actor == Access.ActorId && Subject.Tenant == context.CurrentTenantId &&
            ReferenceEquals(Transaction, tx) && context.Database.CurrentTransaction is { } current &&
            current.TransactionId == transactionId && ReferenceEquals(current.GetDbTransaction(), tx) &&
            ReferenceEquals(context.Database.GetDbConnection(), tx.Connection);

        internal async Task RecheckCustomer(CancellationToken ct)
        {
            var owner = Issuer.EvidenceOwner ?? throw NoEvidenceOwner();
            var lookup = new QuoteEvidenceLookupV1(Subject.Tenant, Subject.Environment, Subject.Actor,
                Subject.QuoteId, Subject.VersionNo, Evidence.Reference.Id);
            if (Validation.CustomerObservation is not { Authorized: true, HeldUntilCommit: true } held ||
                held.Evidence != Evidence || await owner.ReadAsync(Issuer.Context, Transaction, lookup, false, ct) != held)
                throw EvidenceChanged();
        }
    }

    private CP6Context Context => db;
    private Guid TransactionId => db.Database.CurrentTransaction!.TransactionId;
    private IQuoteCustomerEvidenceV1? EvidenceOwner => customerEvidence;

    // 仅供下一个内部编排步骤使用。不提供独立提交、对外建单或分配入口。
    internal Task<T> WithSalesAdmission<T>(Guid root, long version, QuoteOrderSourcePreviewInputV1 input, Guid command,
        Func<SalesAdmission, CancellationToken, Task<T>> participate, CancellationToken ct)
    {
        if (salesCreation is not SalesOrderDraftOwnerV1 || command == Guid.Empty ||
            input.ExpectedPlanId is not Guid id || id == Guid.Empty || input.OrderIntentId == Guid.Empty ||
            input.MappingRenewalId == Guid.Empty || !Code(input.SalesOrganization, 10))
            throw Invalid("QUOTE_ORDER_ADMISSION_REQUIRED", 409);
        return OfferRun(async (session, token) =>
        {
            var attempt = new QuoteIntentAttemptV1(root, version, null, command, null, null, null, null, input);
            var check = await CheckOrder(session, attempt, true, token);
            var gate = check.Gate ?? throw Invalid("QUOTE_ORDER_ADMISSION_REQUIRED", 409);
            if (gate.Prior?.PlanId != id || gate.Proof == null || gate.Proof != gate.Prior.Sales)
                throw Invalid("QUOTE_SALES_CREATION_CHANGED", 412);
            return await participate(gate, token);
        }, ct, intent: IntentAccess.Write);
    }
}
