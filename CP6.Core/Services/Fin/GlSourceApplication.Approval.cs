using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlSourceWireV1;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GlApprovalSubmitV1(Guid CommandId, long ExpectedRevision, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GlApprovalApplyV1(Guid CommandId, Guid SubmissionId, Guid DecisionId, long ExpectedRevision,
    string ExpectedRowVersion, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GlApprovalWithdrawV1(Guid CommandId, Guid SubmissionId, long ExpectedRevision, string Reason);

public sealed record GlApprovalCommandIdentityV1(Guid SubmissionId, Guid? DecisionId);

public sealed record GlApprovalViewV1(Guid JournalId, long Revision, Guid? SubmissionId, Guid? DecisionId,
    string ApprovalState, string BusinessState, string? Application, string? OutcomeCode, bool CanSubmit, bool CanApply,
    bool CanWithdraw, string RowVersion);

public sealed partial class GlSourceApplication
{
    private sealed record ApprovalRevision(Guid Event, long Revision, GlSourceStoreV1.EventRow EventRow, GlStoredDraftV1? Draft);

    private async Task<ApprovalRevision> ApprovalRead(GlLedgerV1 ledger, UserPermissionContext actor, Guid journal,
        long? expected, CancellationToken ct)
    {
        await RequireOrdinaryRead(actor, ct);
        var id = await store.JournalEvent(ledger.Id, journal, ct) ?? throw Hidden();
        var evt = await store.Event(ledger.Id, id, ct) ?? throw Hidden();
        var revision = expected ?? await store.JournalHead(ledger.Id, journal, ct);
        if (revision <= 0) throw Hidden();
        if (evt.EventType != Manual)
        {
            await RequireReadableSource(ledger.Id, evt, actor.UserId, ct);
            _ = await store.RevisionBytes(ledger.Id, journal, revision, ct);
            return new(id, revision, evt, null);
        }
        var draft = await store.Draft(ledger.Id, journal, revision, ct) ?? throw Hidden();
        await selections.RequireOriginalDisclosure(ledger, actor, draft, ct);
        return new(id, revision, evt, draft);
    }

    private async Task<bool> ApprovalPreventsRevision(Guid ledger, Guid journal, long revision, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<Guid?>($"""
            SELECT environment_id AS "Value" FROM cp6_gl_approval_v1.submissions
            WHERE (tenant_id,ledger_id,journal_id,revision)=({db.CurrentTenantId},{ledger},{journal},{revision})
            """).SingleOrDefaultAsync(ct);
        if (row is not Guid environment) return false;
        var approval = new GlApprovalStoreV1(db, environment);
        var frozen = await approval.Journal(ledger, journal, revision, ct) ?? throw GlApprovalStoreV1.Unavailable();
        if (await approval.Withdrawal(frozen.Id, ct) is not null) return false;
        var fact = await approval.CommittedDecision(frozen.Id, ct);
        var receipt = fact is null ? null : await approval.Latest(fact.Stream, ct);
        return receipt is not { Application: "APPLIED", OutcomeCode: "JOURNAL_REJECTED" or "JOURNAL_WITHDRAWN" };
    }

    internal async Task<GlCommandResultV1> SubmitApprovalInUowAsync(GlLedgerV1 ledger, UserPermissionContext actor,
        Guid environment, Guid journal, GlApprovalSubmitV1 command, CancellationToken ct)
    {
        RequireTransaction();
        Ensure(command.CommandId != Guid.Empty && command.ExpectedRevision > 0
            && !string.IsNullOrWhiteSpace(command.Reason) && command.Reason.Length <= 500, "GL_APPROVAL_REQUEST_INVALID");
        var route = $"POST/journals/{journal:D}/submit";
        var request = Bytes(command);
        var initial = await ApprovalRead(ledger, actor, journal, null, ct);
        var prior = await Replay(ledger, actor, command.CommandId, route, request, ct);
        if (prior is not null) return prior;

        var approval = new GlApprovalStoreV1(db, environment);
        GlSourceEnvelopeV1? envelope = null;
        GlPolicyAdoptionV1? sourcePin = null;
        if (initial.Draft is null)
        {
            var readable = await RequireReadableSource(ledger.Id, initial.EventRow, actor.UserId, ct);
            envelope = readable.Envelope;
            var resolved = await owners[initial.EventRow.Producer].ResolveInUowAsync(db, envelope, ct);
            if (resolved is null || !GlPostingPlanV1.Verifies(envelope, readable.Core, resolved)
                || !GlPostingPlanV1.CompleteSourceEvidence(envelope, resolved)) throw Error("GL_SOURCE_EVIDENCE_UNPROVEN", 503);
            sourcePin = await Published(ledger, envelope, resolved, ct) ?? throw Error("GL_SOURCE_EVIDENCE_UNPROVEN", 503);
        }
        var period = await FiscalPeriodWriteGateV1.ForIdAsync(db, initial.EventRow.PeriodId);
        if (initial.Draft is not null && accountOwner is not null) await accountOwner.PinJournalAccountSelections(ledger.Id, ct);
        await store.Lock(ledger.Id, "command", new { actor.UserId, command.CommandId }, ct);
        prior = await Replay(ledger, actor, command.CommandId, route, request, ct);
        if (prior is not null) return prior;
        await RequireAction(actor, "submit", ct);
        if (envelope is not null) await LockSource(ledger.Id, envelope, ct);
        await store.Lock(ledger.Id, "event", initial.Event, ct);
        var current = await ApprovalRead(ledger, actor, journal, null, ct);
        if (current.Revision != command.ExpectedRevision) throw Error("GL_DRAFT_STALE", 412);
        if (await store.HasPosted(ledger.Id, initial.Event, ct)) throw Error("GL_DRAFT_FROZEN", 409);
        var existing = await approval.Journal(ledger.Id, journal, current.Revision, ct);
        if (existing is not null) throw Error("GL_APPROVAL_ALREADY_SUBMITTED", 409);
        RequireDraftPeriod(period, current.EventRow.BusinessDate);

        var revisionBytes = await store.RevisionBytes(ledger.Id, journal, current.Revision, ct);
        var persisted = JsonNode.Parse(revisionBytes)?.AsObject() ?? throw GlApprovalStoreV1.Unavailable();
        var entryKind = current.Draft is not null ? Manual : persisted["entryKind"]?.GetValue<string>();
        var subjectKind = entryKind switch
        {
            Manual or "AUTO" => GlJournalKind,
            "REVERSAL" => GlReversalKind,
            _ => throw Error("GL_APPROVAL_ENTRY_KIND_INVALID", 422),
        };
        if (subjectKind == GlReversalKind) await RequireAction(actor, "reverse", ct);
        var row = await approval.CurrentPolicy(ledger.Id, subjectKind, ct) ?? throw Error("GL_APPROVAL_POLICY_UNAVAILABLE", 503);
        var policy = row.Value();
        var mode = await approval.BindingMode(subjectKind, ct) ?? throw Error("GL_APPROVAL_BINDING_UNAVAILABLE", 503);
        var plan = await store.Plan(ledger.Id, current.Event, ct) ?? throw Hidden();
        var leg = plan.Legs.Single(x => x.JournalId == journal);
        if (current.Draft is { } draft)
        {
            await ValidateManualSubmission(ledger, actor, draft, policy, ct);
        }
        else
        {
            if (plan.Readiness != "READY" || plan.Revision != current.Revision || leg.Applicability != "APPLICABLE"
                || plan.PolicyRef?.Digest is not string accountingDigest || accountingDigest != policy.AccountingPolicyDigest
                || plan.PolicySnapshot?.ApprovalPolicy != row.Reference)
                throw Error("GL_PLAN_NOT_READY", 409);
            if (envelope is null || sourcePin is null || (await store.LatestSource(ledger.Id, envelope, ct))?.Id != current.Event
                || !await sourcePin.StillCurrent(ct))
                throw Error("GL_SOURCE_EVIDENCE_UNPROVEN", 503);
        }

        var makers = current.Draft?.Revision.Makers ?? [await store.PreparedBy(ledger.Id, current.Event, plan.Revision, ct)];
        var revision = current.Revision.ToString(CultureInfo.InvariantCulture);
        var snapshot = current.Draft is null ? persisted : new JsonObject
        {
            ["schema"] = "gl.journal/1.0", ["entryKind"] = "MANUAL", ["scope"] = JsonSerializer.SerializeToNode(plan.Scope, GlSourceWireV1.Json),
            ["journalId"] = journal.ToString("D"), ["eventId"] = current.Event.ToString("D"), ["legKey"] = leg.LegKey,
            ["voucherDate"] = JsonSerializer.SerializeToNode(current.Draft.Revision.Draft.VoucherDate, GlSourceWireV1.Json),
            ["currency"] = current.Draft.Revision.Draft.Currency, ["description"] = current.Draft.Revision.Draft.Description,
            ["lines"] = JsonSerializer.SerializeToNode(current.Draft.Revision.Draft.Lines, GlSourceWireV1.Json),
            ["accounts"] = JsonSerializer.SerializeToNode(current.Draft.Accounts, GlSourceWireV1.Json),
            ["sourceRef"] = JsonSerializer.SerializeToNode(plan.SourceRef, GlSourceWireV1.Json),
        };
        snapshot["revision"] = revision;
        snapshot["planRevision"] = plan.Revision.ToString(CultureInfo.InvariantCulture);
        snapshot["approvalPolicy"] = JsonSerializer.SerializeToNode(row.Reference, GlSourceWireV1.Json);
        snapshot["makers"] = JsonSerializer.SerializeToNode(makers, GlSourceWireV1.Json);
        snapshot["revisionDigest"] = Hash(revisionBytes);
        var snapshotBytes = ApprovalCanonicalV2.Bytes(snapshot);
        var digest = new ApprovalDigestV2("sha256", "CANONICAL-JSON-1", ApprovalCanonicalV2.Hash(snapshotBytes));
        var subject = new ApprovalSubjectV2(GlOwner, GlBizType, subjectKind, journal.ToString("D"), revision, digest);
        var predecessor = await approval.Journal(ledger.Id, journal, null, ct);
        var original = new ApprovalSubmitCommandV2("oa.app/2.0", new(environment.ToString("D"), db.CurrentTenantId),
            command.CommandId, Guid.NewGuid(), subject, row.Reference, null, predecessor?.Id, ApprovalVersion(current.Revision),
            actor.UserId, new("IAM", actor.UserId.ToString("D"), "1"), makers,
            new(GlSnapshotSchema, Convert.ToBase64String(snapshotBytes), digest,
                [new(plan.SourceRef.Owner, plan.SourceRef.Id, plan.SourceRef.Version), row.Reference.Ref]),
            null, command.Reason, Guid.NewGuid(), await approval.Now(ct));
        await approval.Add(ledger.Id, current.Event, journal, current.Revision, mode, original, ct);
        var result = new GlCommandResultV1("COMPLETED", command.CommandId, current.Event, journal, current.Revision, "PENDING_REVIEW")
            { Approval = new(original.SubmissionId, null) };
        await store.AddCommand(ledger.Id, actor.UserId, route, request, result, ct);
        if (sourcePin is not null && !await sourcePin.StillCurrent(ct)) throw Error("GL_SOURCE_EVIDENCE_UNPROVEN", 503);
        return result;
    }

    private async Task ValidateManualSubmission(GlLedgerV1 ledger, UserPermissionContext actor, GlStoredDraftV1 draft,
        GlApprovalPolicyV1 policy, CancellationToken ct)
    {
        if (accountOwner is null || draft.Accounts.Length != draft.Revision.Draft.Lines.Length
            || draft.Revision.Draft.Lines.Length < 2) throw Error("GL_DRAFT_INCOMPLETE", 422);
        foreach (var account in draft.Accounts)
            await accountOwner.RequireJournalAccountSelection(ledger, actor, draft.Revision.Draft.VoucherDate, account.Reference, ct);
        BigInteger originalNet = 0, baseNet = 0, debit = 0;
        foreach (var line in draft.Revision.Draft.Lines)
        {
            var amount = Number(line.OriginalAmount, 8);
            var rate = line.Rate is null ? 0 : Number(line.Rate, 12);
            if (amount <= 0 || rate <= 0) throw Error("GL_DRAFT_INCOMPLETE", 422);
            var converted = GlPostingPlanV1.ConvertAmount(amount, rate, policy.CurrencyScale, policy.Rounding);
            if (converted >= BigInteger.Pow(10, 28)) throw Error("GL_DRAFT_AMOUNT_OUT_OF_RANGE", 422);
            var sign = line.Side == "DEBIT" ? 1 : -1;
            originalNet += sign * amount;
            baseNet += sign * converted;
            if (sign == 1) debit += converted;
        }
        if (debit <= 0 || originalNet != 0 || baseNet != 0) throw Error("GL_DRAFT_UNBALANCED", 422);
    }

    internal async Task<GlApprovalViewV1> ApprovalStatus(GlLedgerV1 ledger, UserPermissionContext actor, Guid environment,
        Guid journal, long? revision, CancellationToken ct)
    {
        var current = await ApprovalRead(ledger, actor, journal, revision, ct);
        var approval = new GlApprovalStoreV1(db, environment);
        var frozen = await approval.Journal(ledger.Id, journal, current.Revision, ct);
        var fact = frozen is null ? null : await approval.CommittedDecision(frozen.Id, ct);
        var receipt = fact is null ? null : await approval.Latest(fact.Stream, ct);
        var withdrawn = frozen is not null && await approval.Withdrawal(frozen.Id, ct) is not null;
        var approvalState = fact is not null ? fact.Disposition == "STALE" ? "STALE" : fact.Original().Value.Decision
            : withdrawn ? "WITHDRAW_PENDING" : frozen is null ? "NOT_SUBMITTED" : await DispatchState(environment, frozen.Id, ct);
        var business = receipt is { Application: "APPLIED" } ? receipt.OutcomeCode switch
        {
            "JOURNAL_REJECTED" => "REJECTED", "JOURNAL_WITHDRAWN" => "WITHDRAWN", _ => "PENDING_REVIEW",
        } : withdrawn ? "WITHDRAWN" : frozen is null ? "DRAFT" : "PENDING_REVIEW";
        var applyAction = frozen?.Original().Value.Subject.SubjectKind == GlReversalKind ? "reverse" : "post";
        return new(journal, current.Revision, frozen?.Id, fact?.Decision, approvalState, business, receipt?.Application, receipt?.OutcomeCode,
            frozen is null && actor.ActionKeys.Contains($"{Resource}:submit"), fact is not null && receipt?.Application is not ("APPLIED" or "STALE")
                && actor.ActionKeys.Contains($"{Resource}:{applyAction}"),
            frozen?.Original().Value.StarterId == actor.UserId && !withdrawn && receipt?.Application is not ("APPLIED" or "STALE")
                && actor.ActionKeys.Contains($"{Resource}:review-withdraw"), ApprovalVersion(current.Revision));
    }

    private async Task<string> DispatchState(Guid environment, Guid submission, CancellationToken ct)
    {
        var state = await db.Database.SqlQuery<string>($"""
            SELECT d.state AS "Value" FROM cp6_gl_approval_v1.outbox o JOIN cp6_gl_approval_v1.delivery d
            ON (d.environment_id,d.tenant_id,d.outbox_id)=(o.environment_id,o.tenant_id,o.id)
            WHERE (o.environment_id,o.tenant_id,o.submission_id)=({environment},{db.CurrentTenantId},{submission})
            """).SingleOrDefaultAsync(ct);
        return state switch { "RECEIVED" or "DUPLICATE_OF" => "AWAITING_DECISION", "BLOCKED" or "CONFLICT" => state, _ => "DISPATCH_PENDING" };
    }

    internal async Task<GlCommandResultV1> ApplyApprovalInUowAsync(GlLedgerV1 ledger, UserPermissionContext actor, Guid environment,
        Guid journal, GlApprovalApplyV1 command, CancellationToken ct)
    {
        RequireTransaction();
        Ensure(command.CommandId != Guid.Empty && command.SubmissionId != Guid.Empty && command.DecisionId != Guid.Empty
            && command.ExpectedRevision > 0 && !string.IsNullOrWhiteSpace(command.ExpectedRowVersion)
            && !string.IsNullOrWhiteSpace(command.Reason) && command.Reason.Length <= 500, "GL_APPROVAL_REQUEST_INVALID");
        var route = $"POST/journals/{journal:D}/apply-decision";
        var request = Bytes(command);
        var current = await ApprovalRead(ledger, actor, journal, null, ct);
        var approval = new GlApprovalStoreV1(db, environment);
        var frozen = await approval.Submission(command.SubmissionId, ct);
        if (frozen is null || frozen.Journal != journal || frozen.Ledger != ledger.Id) throw Hidden();
        var prior = await Replay(ledger, actor, command.CommandId, route, request, ct);
        if (prior is not null) return prior;
        var period = await FiscalPeriodWriteGateV1.ForIdAsync(db, current.EventRow.PeriodId);
        await store.Lock(ledger.Id, "command", new { actor.UserId, command.CommandId }, ct);
        prior = await Replay(ledger, actor, command.CommandId, route, request, ct);
        if (prior is not null) return prior;
        var original = frozen.Original().Value;
        await RequireAction(actor, original.Subject.SubjectKind == GlReversalKind ? "reverse" : "post", ct);
        await store.Lock(ledger.Id, "event", current.Event, ct);
        current = await ApprovalRead(ledger, actor, journal, null, ct);
        var fact = await approval.CommittedDecision(frozen.Id, ct);
        if (fact is null || fact.Decision != command.DecisionId) throw Hidden();
        var decision = fact.Original().Value;
        if (decision.Subject != original.Subject || decision.Policy != original.Policy) throw GlApprovalStoreV1.Unavailable();
        var last = await approval.Latest(fact.Stream, ct);
        if (current.Revision != command.ExpectedRevision || command.ExpectedRowVersion != ApprovalVersion(current.Revision))
            throw Error("GL_DRAFT_STALE", 412);
        var stale = fact.Disposition == "STALE" || current.Revision != frozen.Revision
            || decision.Decision != "WITHDRAWN" && await approval.Withdrawal(frozen.Id, ct) is not null;
        var terminal = last is { Application: "APPLIED" } ? decision.Decision
            : stale || last is { Application: "STALE" } ? "STALE" : decision.Decision;
        var policyChanged = terminal is ("APPROVED" or "REJECTED") && last is not { Application: "APPLIED" }
            && (await approval.CurrentPolicy(ledger.Id, decision.Subject.SubjectKind, ct))?.Reference != decision.Policy;
        var state = terminal switch
        {
            "STALE" => "STALE",
            "REJECTED" when !policyChanged => "APPLIED",
            "WITHDRAWN" => "APPLIED",
            _ => "BLOCKED",
        };
        var admission = FiscalPeriodWriteGateV1.Check(period, current.EventRow.BusinessDate.ToDateTime(TimeOnly.MinValue));
        var outcome = terminal switch
        {
            "APPROVED" or "REJECTED" when policyChanged => "GL_APPROVAL_POLICY_STALE",
            "APPROVED" => admission.Ok ? "GL_POST_PARTICIPANT_PENDING" : "PERIOD_CLOSED",
            "REJECTED" => "JOURNAL_REJECTED",
            "WITHDRAWN" => "JOURNAL_WITHDRAWN",
            _ => "STALE",
        };
        if (last is not { Application: "APPLIED" or "STALE" } && (last is null || last.OutcomeCode != outcome))
        {
            var next = last is null ? 1 : checked(long.Parse(last.ReceiptRevision, CultureInfo.InvariantCulture) + 1);
            var at = await approval.Now(ct);
            var receiptId = Guid.NewGuid();
            var resultRef = state == "APPLIED" ? new ApprovalRefV2(GlOwner, command.CommandId.ToString("D"), "1") : null;
            var receipt = ApprovalApplicationReceiptWireV2.Seal(new("oa.app/2.0", decision.Scope, receiptId, fact.Stream,
                next.ToString(CultureInfo.InvariantCulture), Guid.NewGuid(), GlOwner, frozen.Id, fact.Instance, fact.Decision,
                decision.PayloadDigest, decision.Subject, decision.Subject.SubjectKind, state, outcome, state == "APPLIED" ? at : null,
                actor.UserId, null, resultRef, resultRef?.Version, current.Revision.ToString(CultureInfo.InvariantCulture),
                new(GlOwner, command.CommandId.ToString("D"), "1"), last?.ReceiptId, at, decision.PayloadDigest));
            await approval.Append(receipt, ct);
        }
        var result = new GlCommandResultV1("COMPLETED", command.CommandId, current.Event, journal, current.Revision,
            state == "APPLIED" ? terminal : state) { Approval = new(frozen.Id, fact.Decision) };
        await store.AddCommand(ledger.Id, actor.UserId, route, request, result, ct);
        return result;
    }

    internal async Task<GlCommandResultV1> WithdrawApprovalInUowAsync(GlLedgerV1 ledger, UserPermissionContext actor, Guid environment,
        Guid journal, GlApprovalWithdrawV1 command, CancellationToken ct)
    {
        RequireTransaction();
        Ensure(command.CommandId != Guid.Empty && command.SubmissionId != Guid.Empty && command.ExpectedRevision > 0
            && !string.IsNullOrWhiteSpace(command.Reason) && command.Reason.Length <= 500, "GL_APPROVAL_REQUEST_INVALID");
        var route = $"POST/journals/{journal:D}/withdraw";
        var bytes = Bytes(command);
        var current = await ApprovalRead(ledger, actor, journal, null, ct);
        var approval = new GlApprovalStoreV1(db, environment);
        var frozen = await approval.Submission(command.SubmissionId, ct);
        if (frozen is null || frozen.Journal != journal || frozen.Ledger != ledger.Id) throw Hidden();
        var original = frozen.Original().Value;
        var previous = await Replay(ledger, actor, command.CommandId, route, bytes, ct);
        if (previous is not null) return previous;
        await FiscalPeriodWriteGateV1.ForIdAsync(db, current.EventRow.PeriodId);
        await store.Lock(ledger.Id, "command", new { actor.UserId, command.CommandId }, ct);
        previous = await Replay(ledger, actor, command.CommandId, route, bytes, ct);
        if (previous is not null) return previous;
        await RequireAction(actor, "review-withdraw", ct);
        if (original.StarterId != actor.UserId) throw Error("GL_APPROVAL_WITHDRAW_DENIED", 403);
        await store.Lock(ledger.Id, "event", current.Event, ct);
        current = await ApprovalRead(ledger, actor, journal, null, ct);
        if (current.Revision != command.ExpectedRevision || frozen.Revision != current.Revision)
            throw Error("GL_DRAFT_STALE", 412);
        var fact = await approval.CommittedDecision(frozen.Id, ct);
        var receipt = fact is null ? null : await approval.Latest(fact.Stream, ct);
        if (receipt?.Application == "APPLIED" || await approval.Withdrawal(frozen.Id, ct) is not null
            || await store.HasPosted(ledger.Id, current.Event, ct)) throw Error("GL_APPROVAL_WITHDRAW_CONFLICT", 409);

        var instant = await approval.Now(ct);
        var reference = new ApprovalRefV2(GlWithdrawalOwner, Guid.NewGuid().ToString("D"), "1");
        var withdrawalActor = new ApprovalWithdrawalActorV2("SUBMITTER_WITHDRAWAL", command.CommandId,
            actor.UserId, actor.UserId, null, null, null, reference, new("IAM", command.CommandId.ToString("D"), "1"), instant);
        var withdrawal = new ApprovalWithdrawalFactV2("oa.app.withdrawal-fact/1.0", original.Scope, GlOwner, reference, command.CommandId,
            ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(new ApprovalUserWithdrawV2(command.CommandId, command.Reason))),
            frozen.Id, original.Subject, original.Policy.Ref, original.BusinessSubmittedRowVersion, ApprovalVersion(checked(-frozen.Revision)),
            instant, withdrawalActor, command.Reason);
        var envelope = new ApprovalWithdrawCommandV2("oa.app.withdraw/2.0", original.Scope, GlOwner, Guid.NewGuid(), Guid.NewGuid(),
            frozen.Id, withdrawal, ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(withdrawal)));
        await approval.AddWithdrawal(envelope, actor.UserId, ct);
        var result = new GlCommandResultV1("COMPLETED", command.CommandId, current.Event, journal, current.Revision, "WITHDRAW_PENDING")
            { Approval = new(frozen.Id, null) };
        await store.AddCommand(ledger.Id, actor.UserId, route, bytes, result, ct);
        return result;
    }

    private static string ApprovalVersion(long version)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, version);
        return Convert.ToBase64String(bytes);
    }

    internal async Task ValidateApprovalParticipant(GlApprovalStoreV1.Frozen frozen, UserPermissionContext actor,
        string? action, CancellationToken ct)
    {
        var environment = await db.Database.SqlQuery<string>($"""
            SELECT environment_id AS "Value" FROM cp6_fin_mfg_v1.ledgers
            WHERE (tenant_id,id)=({db.CurrentTenantId},{frozen.Ledger})
            """).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var ledger = await OpenLedger(actor, frozen.Ledger, environment, ct);
        await ApprovalRead(ledger, actor, frozen.Journal, frozen.Revision, ct);
        if (action is not null) await RequireAction(actor, action, ct);
    }
}
