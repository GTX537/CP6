using System.Globalization;
using CP6.Core.Services.Oa;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Core.Services.Fin;

public sealed partial class BudgetDraftOwnerV1
{
    internal Task<BudgetCommandResultV1> Withdraw(Frame frame, Guid environment, Guid versionId, BudgetWithdrawV1 command,
        CancellationToken ct) => RunCommand(frame, "withdraw", command.CommandId, new { versionId, command }, async () =>
    {
        var approval = new BudgetApprovalStoreV1(db, environment);
        var frozen = await LoadSubmission(frame, approval, versionId, command.SubmissionId, ct);
        await RequireAction(frame, "review-withdraw", ct);
        CheckReason(command.Reason);
        var original = frozen.Original().Value;
        if (frame.Subject != original.StarterId) throw Error("BUDGET_WITHDRAW_DENIED", 403);
        await BudgetApprovalGateV1.Lock(db, frozen.Ledger, frozen.Root, ct);
        var row = await frame.Store.FindVersion(versionId, null, ct) ?? throw Hidden();
        if (row.Revision != frozen.Revision || Rv(versionId, row.Revision) != command.ExpectedRv)
            throw Error("BUDGET_VERSION_STALE", 412);
        var fact = await approval.CommittedDecision(frozen.Id, ct);
        if (fact is not null && (await approval.Latest(fact.Stream, ct))?.Application is "APPLIED" or "STALE" ||
            await approval.Withdrawal(frozen.Id, ct) is not null) throw Error("BUDGET_WITHDRAW_CONFLICT", 409);
        var instant = await approval.Now(ct);
        var reference = new ApprovalRefV2(BudgetWithdrawalOwner, Guid.NewGuid().ToString("D"), "1");
        var actor = new ApprovalWithdrawalActorV2("SUBMITTER_WITHDRAWAL", command.CommandId,
            frame.Subject, frame.Subject, null, null, null, reference, new("IAM", command.CommandId.ToString("D"), "1"), instant);
        var withdrawal = new ApprovalWithdrawalFactV2("oa.app.withdrawal-fact/1.0", original.Scope, BudgetOwner, reference, command.CommandId,
            ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(new ApprovalUserWithdrawV2(command.CommandId, command.Reason))),
            frozen.Id, original.Subject, original.Policy.Ref, original.BusinessSubmittedRowVersion, ApprovalVersion(-row.Revision),
            instant, actor, command.Reason);
        await approval.AddWithdrawal(new("oa.app.withdraw/2.0", original.Scope, BudgetOwner, Guid.NewGuid(), Guid.NewGuid(),
            frozen.Id, withdrawal, ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(withdrawal))), frame.Subject, ct);
        await BudgetApprovalGateV1.AdvanceFence(db, frozen.Ledger, frozen.Root, ct);
        return new(command.CommandId, "withdraw", row.RootId, versionId, row.Revision, null, Outcome: "WITHDRAW_PENDING",
            Rv: command.ExpectedRv, SubmissionId: frozen.Id);
    }, ct);

    private async Task<BudgetApprovalStoreV1.Frozen> LoadSubmission(Frame frame, BudgetApprovalStoreV1 approval,
        Guid version, Guid submission, CancellationToken ct)
    {
        var frozen = await approval.Submission(submission, ct) ?? throw Hidden();
        if (frozen.Ledger != frame.Ledger.Id || frozen.VersionId != version) throw Hidden();
        var row = await frame.Store.FindVersion(version, frozen.Revision, ct) ?? throw Hidden();
        if (row.RootId != frozen.Root) throw Hidden();
        await RequireVersionDisclosure(frame, row, ct);
        return frozen;
    }

    internal Task<BudgetCommandResultV1> Apply(Frame frame, Guid environment, Guid versionId, BudgetActivationV1 command,
        CancellationToken ct) => RunCommand(frame, "activate", command.CommandId, new { versionId, command }, async () =>
    {
        var approval = new BudgetApprovalStoreV1(db, environment);
        var frozen = await LoadSubmission(frame, approval, versionId, command.SubmissionId, ct);
        var fact = await approval.CommittedDecision(frozen.Id, ct) ?? throw Hidden();
        if (fact.Decision != command.DecisionId) throw Hidden();
        var original = frozen.Original().Value;
        var decision = fact.Original().Value;
        if (decision.Subject != original.Subject || decision.RoundId != original.RoundId || decision.Policy != original.Policy ||
            decision.Scope != original.Scope || decision.ConsumerOwner != BudgetOwner || !For(BudgetOwner).Accepts(decision.Subject))
            throw Error("SUBJECT_MISMATCH");
        await RequireAction(frame, "activate", ct);
        CheckReason(command.Reason);
        var snapshot = ReadSnapshot(frozen);
        if (command.Replaces != snapshot.Replaces || command.ExpectedRv != Rv(versionId, frozen.Revision))
            throw Error("BUDGET_VERSION_STALE", 412);
        var policy = await approval.CurrentPolicy(frozen.Ledger, BudgetKind, ct);
        var selected = await frame.Store.FindVersion(versionId, frozen.Revision, ct) ?? throw Hidden();
        if (decision.Decision == "APPROVED" && fact.Disposition != "STALE" && policy?.Reference == original.Policy)
        {
            await ValidateApprovalBody(frame, selected, Body(selected), ct);
            if (!ApprovalCanonicalV2.Bytes(Body(selected)).AsSpan().SequenceEqual(ApprovalCanonicalV2.Bytes(snapshot.Body)))
                throw Error("SUBJECT_MISMATCH");
        }
        await BudgetApprovalGateV1.Lock(db, frozen.Ledger, frozen.Root, ct);
        var row = await frame.Store.FindVersion(versionId, null, ct) ?? throw Hidden();
        var previous = await approval.Latest(fact.Stream, ct);
        if (previous?.Application is "APPLIED" or "STALE") throw Error("BUDGET_DECISION_ALREADY_APPLIED", 409);
        var stale = row.Revision != frozen.Revision || fact.Disposition == "STALE" ||
            decision.Decision != "WITHDRAWN" && await approval.Withdrawal(frozen.Id, ct) is not null;
        var state = stale ? "STALE" : decision.Decision != "WITHDRAWN" && policy?.Reference != original.Policy
            ? "BLOCKED" : "APPLIED";
        var outcome = state == "STALE" ? "STALE" : state == "BLOCKED" ? "BUDGET_APPROVAL_POLICY_STALE" : decision.Decision switch
        {
            "APPROVED" => "BUDGET_ACTIVATED",
            "REJECTED" => "BUDGET_REJECTED",
            "WITHDRAWN" => "BUDGET_WITHDRAWN",
            _ => throw Error("SUBJECT_MISMATCH"),
        };
        if (outcome == "BUDGET_ACTIVATED" && await approval.Active(frozen.Ledger, frozen.Root, ct) != snapshot.Replaces)
            throw Error("BUDGET_ACTIVE_STALE", 412);
        if (previous?.OutcomeCode == outcome) throw Error("BUDGET_APPLICATION_UNCHANGED", 409);
        var at = await approval.Now(ct);
        var resultRef = state == "APPLIED" ? new ApprovalRefV2(BudgetOwner, command.CommandId.ToString("D"), "1") : null;
        var revision = previous is null ? 1 : checked(long.Parse(previous.ReceiptRevision, CultureInfo.InvariantCulture) + 1);
        var receipt = ApprovalApplicationReceiptWireV2.Seal(new("oa.app/2.0", decision.Scope, Guid.NewGuid(), fact.Stream,
            revision.ToString(CultureInfo.InvariantCulture), Guid.NewGuid(), BudgetOwner, frozen.Id, fact.Instance, fact.Decision,
            decision.PayloadDigest, decision.Subject, For(BudgetOwner).ReceiptAction(decision.Subject), state, outcome,
            state == "APPLIED" ? at : null, frame.Subject, null, resultRef, resultRef?.Version,
            row.Revision.ToString(CultureInfo.InvariantCulture), new(BudgetOwner, command.CommandId.ToString("D"), "1"),
            previous?.ReceiptId, at, decision.PayloadDigest));
        await approval.Append(receipt, ct);
        await BudgetApprovalGateV1.AdvanceFence(db, frozen.Ledger, frozen.Root, ct);
        if (outcome == "BUDGET_ACTIVATED")
        {
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_budget_approval_v1.activations
                    (tenant_id,ledger_id,root_id,environment_id,submission_id,replaces,decision_id,receipt_id,activated_at)
                VALUES ({db.CurrentTenantId},{frozen.Ledger},{frozen.Root},{environment},{frozen.Id},{snapshot.Replaces},
                    {fact.Decision},{receipt.ReceiptId},{at})
                ON CONFLICT DO NOTHING
                """, ct);
            if (inserted != 1) throw Error("BUDGET_ACTIVE_STALE", 412);
        }
        return new(command.CommandId, "activate", frozen.Root, versionId, frozen.Revision, null, Outcome: outcome,
            Rv: command.ExpectedRv, SubmissionId: frozen.Id, DecisionId: fact.Decision,
            ReceiptId: receipt.ReceiptId, AppliedAt: receipt.AppliedAt);
    }, ct);
}
