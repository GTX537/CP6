using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Entity.Contracts.FinCredit;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

public sealed partial class CreditExposureOwnerV1
{
    private static CreditExceptionV1 StampException(CreditExceptionV1 value)
    {
        var draft = value with { ETag = "" };
        return draft with { ETag = Tag("CE1", draft.Id, draft.Revision, draft) };
    }

    public Task<CreditWriteResultV1> RequestAsync(Guid context, CreditRequestV1 command, CancellationToken ct)
        => Write(context, ExceptionRoute, command.CommandId, command, null, RequestAction,
            (ledger, actor, token) => EvaluationIntent(ledger, actor, command.EvaluationRef, token), (s, token) =>
            {
                var evaluation = s.Intent.Evaluation!.Evaluation.Evaluation;
                var subject = CurrentSubject(s, evaluation.Subject, evaluation.PolicyRef);
                if (!Key(command.Reason, 500) || string.IsNullOrWhiteSpace(command.Reason)) throw Error("CREDIT_REASON_INVALID", 400);
                if (evaluation.Outcome != "HOLD" || !s.Policy.ExceptionRules.AllowedActions.Contains(subject.Action)
                    || EvaluateLimit(subject, ResolveLimit(s.Policy, s.Partner.Source), s.Cut.View).Outcome != "HOLD"
                    || !Utc(evaluation.ExpiresAt, out var until) || until <= clock.GetUtcNow())
                    throw Error("EXCEPTION_INVALID");
                var request = StampException(new(s.Operation, "1", "REQUESTED", command.EvaluationRef, subject,
                    evaluation.PolicyRef, null, null, 0, command.Reason, ""));
                return Save(s, request.State, token, exception: request, requester: s.Actor);
            }, ct);

    internal static object DecisionClaim(CreditExceptionV1 request, Guid reviewer, CreditDecisionV1 command) =>
        new { request.Id, request.Revision, request.Subject, request.PolicyRef, request.EvaluationRef,
            reviewer, command.Decision, command.Maximum, command.ValidTo, command.Reason };

    public Task<CreditWriteResultV1> DecideAsync(Guid context, Guid id, CreditDecisionV1 command, string? etag, CancellationToken ct)
        => Write(context, $"{ExceptionRoute}/{id:D}/decisions", command.CommandId, command, etag, DecideAction,
            (ledger, _, token) => OriginalIntent(ledger, id, "exception", token), async (s, token) =>
            {
                var prior = s.Intent.Prior!;
                var request = prior.Result.Exception!;
                if (request.State != "REQUESTED") throw Error("EXCEPTION_CONFLICT", 409);
                Match(etag, request.ETag);
                var subject = CurrentSubject(s, request.Subject, request.PolicyRef);
                if (prior.Requester is null || prior.Requester == s.Actor) throw Error("EXCEPTION_DECIDE_DENIED", 403);
                ValidateAmount(command.Maximum.Amount, "/maximum/amount", CreditAmountProfile.Positive);
                var now = clock.GetUtcNow();
                if (command.Decision is not ("APPROVED" or "REJECTED") || !Key(command.Reason, 500)
                    || string.IsNullOrWhiteSpace(command.Reason) || command.Maximum.Currency != s.Policy.PolicyCurrency
                    || !Utc(command.ValidTo, out var end) || end <= now || (end - now).TotalSeconds > s.Policy.ExceptionRules.MaxValiditySeconds
                    || !s.Policy.ExceptionRules.AllowedActions.Contains(subject.Action)
                    || command.Decision == "APPROVED" && ParseAmount(command.Maximum.Amount).CompareTo(ParseAmount(subject.TargetCommittedPolicyAmount!)) < 0
                    || EvaluateLimit(subject, ResolveLimit(s.Policy, s.Partner.Source), s.Cut.View).Outcome != "HOLD")
                    throw Error("EXCEPTION_INVALID");
                if (!Ref(command.EvidenceRef) || command.EvidenceRef is not { Owner: "FIN-CREDIT", Purpose: "EXCEPTION_DECISION" }
                    || !await store.HasEvidence(s.Ledger, "EXCEPTION_DECISION", command.EvidenceRef,
                        DecisionClaim(request, s.Actor, command), token, committedOnly: true)) throw Error("EXCEPTION_EVIDENCE_UNPROVEN");
                var decision = StampException(request with { State = command.Decision, Revision = "2", Maximum = command.Maximum,
                    ValidTo = command.ValidTo, Reason = command.Reason });
                return await Save(s, decision.State, token, exception: decision, requester: prior.Requester,
                    reviewer: s.Actor, evidence: command.EvidenceRef);
            }, ct);

    public Task<CreditWriteResultV1> RevokeAsync(Guid context, Guid id, CreditCommandV1 command, string? etag, CancellationToken ct)
        => Write(context, $"{ExceptionRoute}/{id:D}/revoke", command.CommandId, command, etag, DecideAction,
            (ledger, _, token) => OriginalIntent(ledger, id, "exception", token), (s, token) =>
            {
                var prior = s.Intent.Prior!;
                var current = prior.Result.Exception!;
                if (current.State != "APPROVED") throw Error("EXCEPTION_CONFLICT", 409);
                Match(etag, current.ETag);
                if (prior.Requester == s.Actor) throw Error("EXCEPTION_DECIDE_DENIED", 403);
                var revoked = StampException(current with { State = "REVOKED", Revision = Next(current.Revision) });
                return Save(s, revoked.State, token, exception: revoked, requester: prior.Requester, reviewer: prior.Reviewer,
                    evidence: prior.Evidence);
            }, ct);

    private static string Next(string revision) => CreditBookingStoreV1.RevisionText(checked(long.Parse(revision,
        System.Globalization.CultureInfo.InvariantCulture) + 1));

    private async Task<CreditEventV1?> CheckException(Session s, Guid? id, CreditRefV1 evaluation, string outcome, CancellationToken ct)
    {
        if (outcome == "UNKNOWN") throw Error("EXPOSURE_UNKNOWN");
        if (outcome == "REJECT") throw Error("CREDIT_LIMIT_EXCEEDED");
        if (outcome == "PASS" && id is null) return null;
        if (id is null) throw Error("EXCEPTION_REQUIRED");
        var prior = await bookings.Find(s.Ledger, id.Value, "exception", ct);
        var decision = prior?.Result.Exception;
        if (outcome != "HOLD" || prior?.Reviewer is not { } reviewer || prior.Requester != s.Actor || reviewer == s.Actor
            || decision is not { State: "APPROVED", Maximum: not null } || decision.EvaluationRef != evaluation
            || decision.PolicyRef != CreditPolicyWireV1.Reference(s.Policy) || prior.Partner != s.Partner.Id || prior.Order != s.Intent.Order
            || decision.Subject.Action != s.Intent.Action || decision.Maximum.Currency != s.Policy.PolicyCurrency
            || !s.Policy.ExceptionRules.AllowedActions.Contains(s.Intent.Action) || decision.Used >= s.Policy.ExceptionRules.MaxUses
            || ParseAmount(decision.Maximum.Amount).CompareTo(ParseAmount(decision.Subject.TargetCommittedPolicyAmount!)) < 0
            || !Utc(decision.ValidTo, out var end) || end <= clock.GetUtcNow() || prior.Evidence is null)
            throw Error("EXCEPTION_INVALID");
        CurrentSubject(s, decision.Subject, decision.PolicyRef);
        await operations.RequireCurrentFinanceReviewerAsync(DecideAction, reviewer, ct);
        await store.ReadableLedger(s.Ledger, reviewer, ct);
        var initial = await bookings.Find(s.Ledger, decision.Id, "command", ct) ?? throw Error("EXCEPTION_INVALID");
        var command = new CreditDecisionV1("", "APPROVED", decision.Maximum, decision.ValidTo!, prior.Evidence, decision.Reason);
        if (!await store.HasEvidence(s.Ledger, "EXCEPTION_DECISION", prior.Evidence,
            DecisionClaim(initial.Result.Exception!, reviewer, command), ct, committedOnly: true)) throw Error("EXCEPTION_INVALID");
        return prior;
    }
}
