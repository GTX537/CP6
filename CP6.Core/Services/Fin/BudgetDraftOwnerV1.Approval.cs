using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;
using Version = CP6.Core.Services.Fin.BudgetDraftStoreV1.Version;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetSubmitV1(Guid CommandId, string ExpectedRv, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetWithdrawV1(Guid CommandId, Guid SubmissionId, string ExpectedRv, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetActivationV1(Guid CommandId, Guid SubmissionId, Guid DecisionId, string ExpectedRv,
    Guid? Replaces, string Reason);

public sealed record BudgetReviewV1(Guid VersionId, string Rv, Guid? SubmissionId, Guid? DecisionId,
    string Approval, string Application, Guid? Active, Guid? Replaces, Guid? ReceiptId, DateTimeOffset? AppliedAt);

public sealed partial class BudgetDraftOwnerV1
{
    private sealed record Snapshot(Guid Ledger, Guid Root, Guid VersionId, string Revision, Guid? Replaces,
        Guid[] Makers, BudgetVersionBodyV1 Body, ApprovalPolicyV2 Policy);

    private static string ApprovalVersion(long revision)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, revision);
        return Convert.ToBase64String(bytes);
    }

    private static void CheckReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500 || reason.Any(char.IsControl))
            throw Error("BUDGET_APPROVAL_REASON_REQUIRED", 400);
    }

    private static Snapshot ReadSnapshot(BudgetApprovalStoreV1.Frozen submission)
    {
        var original = submission.Original().Value;
        var snapshot = JsonSerializer.Deserialize<Snapshot>(Convert.FromBase64String(original.Snapshot.CanonicalBytesBase64),
            ApprovalBindingOwnerV2.Json) ?? throw Error("BUDGET_SNAPSHOT_UNAVAILABLE", 503);
        if (snapshot.VersionId != submission.VersionId || snapshot.Ledger != submission.Ledger ||
            snapshot.Root != submission.Root || snapshot.Revision != original.Subject.BusinessRevision ||
            !snapshot.Makers.SequenceEqual(original.SeparationSubjectIds) || snapshot.Policy != original.Policy)
            throw Error("BUDGET_SNAPSHOT_UNAVAILABLE", 503);
        return snapshot;
    }

    internal async Task ValidateApprovalParticipant(BudgetApprovalStoreV1.Frozen frozen, UserPermissionContext actor,
        string? action, CancellationToken ct)
    {
        var snapshot = ReadSnapshot(frozen);
        var frame = await Open(actor, frozen.Ledger, snapshot.Body.Policy.Scope.EnvironmentId, ct);
        if (frame.Ledger.Scope(db.CurrentTenantId) != snapshot.Body.Policy.Scope) throw Hidden();
        var version = await frame.Store.FindVersion(frozen.VersionId, frozen.Revision, ct) ?? throw Hidden();
        var body = await RequireVersionDisclosure(frame, version, ct);
        if (version.RootId != frozen.Root || !ApprovalCanonicalV2.Bytes(body).AsSpan().SequenceEqual(ApprovalCanonicalV2.Bytes(snapshot.Body)))
            throw Hidden();
        if (action is null) return;
        await RequireAction(frame, action, ct);
        if (action == "review" && (await frame.Store.FindVersion(frozen.VersionId, null, ct))?.Revision != frozen.Revision)
            throw Error("BUDGET_VERSION_STALE", 412);
    }

    internal async Task<BudgetReviewV1> Review(Frame frame, Guid environment, Guid versionId, CancellationToken ct)
    {
        var detail = await Detail(frame, versionId, null, ct);
        var version = detail.Version;
        var approval = new BudgetApprovalStoreV1(db, environment);
        var active = await approval.Active(frame.Ledger.Id, version.RootId, ct);
        var frozen = await approval.Version(frame.Ledger.Id, version.Id, version.Revision, ct);
        if (frozen is null) return new(versionId, version.Rv, null, null, version.State, "NOT_APPLIED", active, null, null, null);
        var fact = await approval.CommittedDecision(frozen.Id, ct);
        var receipt = fact is null ? null : await approval.Latest(fact.Stream, ct);
        var state = fact?.Disposition == "STALE" ? "STALE" : fact?.Original().Value.Decision ?? "PENDING_REVIEW";
        if (await approval.Withdrawal(frozen.Id, ct) is not null && state is not ("WITHDRAWN" or "STALE")) state = "WITHDRAW_PENDING";
        return new(versionId, version.Rv, frozen.Id, fact?.Decision, state, receipt?.Application ?? "NOT_APPLIED",
            active, ReadSnapshot(frozen).Replaces, receipt?.ReceiptId, receipt?.AppliedAt);
    }

    private async Task ValidateApprovalBody(Frame frame, Version row, BudgetVersionBodyV1 body, CancellationToken ct)
    {
        var calendar = await CurrentCalendar(frame, await FindRoot(frame, row.RootId, ct), body, ct);
        BudgetApprovalGateV1.ValidateBuckets(body.Lines);
        var choices = await Choices(frame, ct);
        foreach (var line in body.Lines)
        {
            await sources.RequireCurrent(frame.Ledger, frame.Actor, choices, line.Bucket, ct);
            if (line.SpreadAlgorithm != body.Policy.Algorithm ||
                !Spread(line.SpreadInput, Ids(calendar), body.Policy).SequenceEqual(line.PeriodAmounts) ||
                Total(line.PeriodAmounts.Select(period => period.Value), body.Policy) != Amount(line.AnnualAmount, body.Policy))
                throw Error("BUDGET_LINE_INVALID");
        }
    }

    internal Task<BudgetCommandResultV1> Submit(Frame frame, Guid environment, Guid versionId, BudgetSubmitV1 command,
        CancellationToken ct) => RunCommand(frame, "submit", command.CommandId, new { versionId, command }, async () =>
    {
        var (row, _, body) = await Editable(frame, versionId, command.ExpectedRv, "submit", ct);
        CheckReason(command.Reason);
        await ValidateApprovalBody(frame, row, body, ct);
        var approval = new BudgetApprovalStoreV1(db, environment);
        var policy = await approval.CurrentPolicy(frame.Ledger.Id, BudgetKind, ct) ?? throw Error("BUDGET_APPROVAL_POLICY_UNAVAILABLE", 503);
        var requirements = policy.Value();
        if (requirements.PlanningPolicyDigest != body.Policy.Digest || requirements.CurrencyScale != body.Policy.Scale ||
            requirements.Rounding != body.Policy.Rounding) throw Error("BUDGET_POLICY_STALE", 412);
        var mode = await approval.BindingMode(BudgetKind, ct) ?? throw Error("BUDGET_BINDING_UNAVAILABLE", 503);
        await BudgetApprovalGateV1.Lock(db, frame.Ledger.Id, row.RootId, ct);
        var active = await approval.Active(frame.Ledger.Id, row.RootId, ct);
        var predecessor = await approval.Version(frame.Ledger.Id, versionId, null, ct);
        var makers = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT maker_id AS "Value" FROM cp6_fin_budget_v1.revisions
            WHERE tenant_id={db.CurrentTenantId} AND ledger_id={frame.Ledger.Id}
              AND version_id={versionId} AND revision<={row.Revision} ORDER BY maker_id
            """).ToArrayAsync(ct);
        if (makers.Length is 0 or > 1000 || makers.Contains(Guid.Empty)) throw Error("BUDGET_MAKERS_UNPROVEN");
        var stamp = await frame.Store.Revise(row, frame.Subject, body, "DRAFT", ct);
        var revision = stamp.Revision.ToString(CultureInfo.InvariantCulture);
        var snapshot = new Snapshot(frame.Ledger.Id, row.RootId, versionId, revision, active, makers, body, policy.Reference);
        var bytes = ApprovalCanonicalV2.Bytes(snapshot);
        if (bytes.Length > 262144) throw Error("BUDGET_SNAPSHOT_LIMIT");
        var digest = ApprovalCanonicalV2.Digest(bytes);
        var subject = new ApprovalSubjectV2(BudgetOwner, BudgetBizType, BudgetKind, versionId.ToString("D"), revision, digest);
        var original = new ApprovalSubmitCommandV2("oa.app/2.0", new(environment.ToString("D"), db.CurrentTenantId),
            command.CommandId, Guid.NewGuid(), subject, policy.Reference, Guid.NewGuid().ToString("D"), predecessor?.Id,
            ApprovalVersion(stamp.Revision), frame.Subject, new("IAM", frame.Subject.ToString("D"), "1"), makers,
            new(BudgetSnapshotSchema, Convert.ToBase64String(bytes), digest, [policy.Reference.Ref]), null, command.Reason,
            Guid.NewGuid(), await approval.Now(ct));
        await approval.Add(frame.Ledger.Id, row.RootId, versionId, stamp.Revision, mode, original, ct);
        return new(command.CommandId, "submit", row.RootId, versionId, stamp.Revision, null, Outcome: "PENDING_REVIEW",
            Rv: Rv(versionId, stamp.Revision), PreviousRv: command.ExpectedRv, SubmissionId: original.SubmissionId);
    }, ct);
}
