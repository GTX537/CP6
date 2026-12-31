using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed record QuoteWorkflowOriginalV1(byte[] Payload, string Evidence, string EvidenceDigest, string Mode);

public interface IQuoteDecisionSourceV1
{
    Task<QuoteWorkflowOriginalV1?> HoldAsync(CP6Context context, NpgsqlTransaction transaction,
        Guid environment, Guid submission, Guid decision, CancellationToken ct);
}

public sealed class QuoteDecisionSourceV1(ApprovalDecisionSourceV2 workflow) : IQuoteDecisionSourceV1
{
    public async Task<QuoteWorkflowOriginalV1?> HoldAsync(CP6Context context, NpgsqlTransaction transaction,
        Guid environment, Guid submission, Guid decision, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction?.GetDbTransaction() != transaction) throw Missing();
        var payload = await context.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_approval_decision_v2.decisions
            WHERE tenant_id={context.CurrentTenantId} AND environment_id={environment}
              AND submission_id={submission} AND id={decision}
            """).SingleOrDefaultAsync(ct);
        if (payload == null) return null;
        var proof = await workflow.Read(ApprovalDecisionWireV2.Parse(payload), ct);
        return new(proof.Original.Canonical, proof.Evidence, proof.EvidenceHash, proof.Mode);
    }
}

public sealed class QuoteApprovalParticipantV1(CP6Context db, ScopeAuthorizationFenceV1 scope,
    OperationsOwnerV1 authority, IDataProtectionProvider protection, QualitySpecificationRuntimeV1 runtime,
    IQuoteDecisionSourceV1 decisions, IQuoteCommercialSourceV1? commercial = null)
{
    private const string Owner = ApprovalBusinessProfileV2.QuoteOwner;
    private const string Prefix = "erp.quote";
    private static readonly ApprovalBusinessProfileV2 Profile = ApprovalBusinessProfileV2.For(Owner);
    private NpgsqlTransaction Native => db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction ?? throw Missing();
    private static string Number(long revision) => revision.ToString(CultureInfo.InvariantCulture);
    private static string RowVersion(long revision)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, revision);
        return Convert.ToBase64String(bytes);
    }

    private static ApprovalDigestV2 HashOf(object value) => ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(value));
    private static ApprovalScopeV2 Domain(QuoteStateV1 state) => new(state.EnvironmentId.ToString("D"), state.TenantId);

    internal async Task<bool> MatchesApplication(CP6Context context, ApprovalApplicationReceiptV2 receipt,
        byte[] canonical, string mode, CancellationToken ct)
    {
        if (!ReferenceEquals(db, context) || !scope.Owns(context) || runtime.EvidenceMode != mode ||
            receipt.Scope != new ApprovalScopeV2(scope.EnvironmentId.ToString("D"), db.CurrentTenantId) ||
            !Profile.Accepts(receipt.Subject) || receipt.ReceiptStreamId != receipt.SubmissionId) return false;
        scope.RequireTransaction();
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var store = new FormalQuoteStoreV1(db, scope.EnvironmentId, mode, protection);
        var original = await store.Operation(receipt.ReceiptId, ct);
        return original?.Command.Action == "APPLY" &&
            original.Receipt.State.Review?.Application is { } application &&
            ApprovalCanonicalV2.Bytes(application).AsSpan().SequenceEqual(canonical);
    }

    internal async Task<QuoteReviewV1> Start(OperationsAccessV1 access, QuoteStateV1 state, EngineeringQuoteDecisionV1 technical,
        QuoteCommandV1 command, DateTimeOffset now, CancellationToken ct)
    {
        var sources = state.Sources ?? throw Missing();
        var store = new FormalQuoteStoreV1(db, scope.EnvironmentId, runtime.EvidenceMode, protection);
        var editors = await store.Editors(state, access.ActorId, ct);
        var snapshot = ApprovalCanonicalV2.Bytes(new
        {
            state.QuoteId, state.TenantId, state.EnvironmentId, state.Revision, state.Body, sources, state.Watermark,
            state.Editor, editors, state.SelectionExpiresAt, state.EvidenceMode, technical
        });
        var digest = ApprovalCanonicalV2.Digest(snapshot);
        var subject = new ApprovalSubjectV2(Owner, Profile.BizType, Profile.SubjectKind, state.QuoteId.ToString("D"),
            Number(state.Revision), digest);
        var reference = sources.Policy.Reference;
        var policy = new ApprovalPolicyV2(new(reference.Owner, reference.Id.ToString("D"), reference.Version),
            reference.Version, HashOf(sources.Policy));
        var submission = new ApprovalSubmitCommandV2("oa.app/2.0", Domain(state), command.OperationId, Guid.NewGuid(),
            subject, policy, null, null, RowVersion(state.Revision + 1), access.ActorId,
            new(Owner, command.OperationId.ToString("D"), "1"), editors,
            new("erp.qtn.review/1.0", Convert.ToBase64String(snapshot), digest,
                [new(technical.Proof.Owner, technical.Proof.Id.ToString("D"), technical.Proof.Version)]),
            null, command.Reason, Guid.NewGuid(), now);
        var frozen = ApprovalSubmissionWireV2.Parse(ApprovalCanonicalV2.Bytes(submission)).Value;
        return new(frozen.SubmissionId, subject, policy, state.Editor, access.ActorId, frozen.OwnerFrozenAt, technical,
            Submission: frozen);
    }

    internal QuoteReviewV1 Withdraw(OperationsAccessV1 access, QuoteStateV1 state, QuoteReviewV1 review,
        QuoteCommandV1 command, DateTimeOffset now)
    {
        if (access.ActorId != review.SubmittedBy) throw Missing();
        var fact = WithdrawalFact(state, review, command, access.ActorId, access.ReadScopeVersion, now);
        var withdrawal = new ApprovalWithdrawCommandV2("oa.app.withdraw/2.0", Domain(state), Owner, Guid.NewGuid(),
            Guid.NewGuid(), review.SubmissionId, fact, HashOf(fact));
        return review with { Withdrawal = ApprovalWithdrawalWireV2.Parse(ApprovalCanonicalV2.Bytes(withdrawal)).Value };
    }

    private static ApprovalWithdrawalFactV2 WithdrawalFact(QuoteStateV1 state, QuoteReviewV1 review,
        QuoteCommandV1 command, Guid requester, string permission, DateTimeOffset now)
    {
        var reference = new ApprovalRefV2(Owner, command.OperationId.ToString("D"), "1");
        var actor = new ApprovalWithdrawalActorV2("SUBMITTER_WITHDRAWAL", command.OperationId, requester,
            requester, null, null, null, reference, new(Owner, Digest(permission), "1"), now);
        return new ApprovalWithdrawalFactV2("oa.app.withdrawal-fact/1.0", Domain(state), Owner, reference,
            command.OperationId, HashOf(new ApprovalUserWithdrawV2(command.OperationId, command.Reason)), review.SubmissionId,
            review.Subject, review.Policy.Ref, RowVersion(state.Revision), RowVersion(state.Revision + 1), now, actor, command.Reason);
    }

    private async Task<QuoteStateV1> Frozen(ApprovalSubmitCommandV2 submission, CancellationToken ct)
    {
        if (!Profile.Accepts(submission.Subject) || !Guid.TryParseExact(submission.Subject.SubjectId, "D", out var root) ||
            !authority.Owns(db) || !scope.Owns(db)) throw Missing();
        scope.RequireTransaction();
        var store = new FormalQuoteStoreV1(db, scope.EnvironmentId, runtime.EvidenceMode, protection);
        await store.Hold("root", root, ct);
        var state = (await store.Head(root, ct))?.Receipt.State;
        if (state?.Review?.Submission == null || state.Phase is not ("REVIEW" or "WITHDRAW_PENDING") ||
            Domain(state) != submission.Scope || HashOf(state.Review.Submission) != HashOf(submission)) throw Missing();
        await VerifySeparation(store, state, submission, ct);
        return state;
    }

    private static async Task VerifySeparation(FormalQuoteStoreV1 store, QuoteStateV1 state,
        ApprovalSubmitCommandV2 submission, CancellationToken ct)
    {
        var expected = await store.Editors(state, submission.StarterId, ct);
        if (!expected.SequenceEqual(submission.SeparationSubjectIds.Order()))
            throw Invalid("QUOTE_REVIEW_SEPARATION");
    }

    private async Task<string> Eligible(QuoteStateV1 state, Guid actor, string action, CancellationToken ct,
        bool orderPreview = false)
    {
        if (commercial == null || !authority.Owns(db) || !scope.Owns(db) || state.EvidenceMode != runtime.EvidenceMode ||
            state.EnvironmentId != scope.EnvironmentId || state.TenantId != db.CurrentTenantId) throw Missing();
        OperationsAccessV1 read, grant;
        try
        {
            read = await authority.QuoteEvidenceAccess(actor, "query", ct);
            grant = await authority.QuoteEvidenceAccess(actor, action, ct);
        }
        catch (OrderPriceCorrectionException e) when (orderPreview && e.Status == 503 &&
            e.Message == "OWNER_SCOPE_MAPPING_UNAVAILABLE")
        {
            var voter = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
            if (voter.DeptId != null || voter.DataScopes.GetValueOrDefault(FormalQuoteOwnerV1.Resource) is not (2 or 3))
                throw;
            throw Invalid("QUOTE_APPROVER_INELIGIBLE", 409);
        }
        if (!await read.CanAccessEstimateDraft(state.Creator, state.Department, ct) ||
            !await grant.CanAccessEstimateDraft(state.Creator, state.Department, ct) ||
            !await commercial.HoldScopeAsync(db, Native, state.EnvironmentId, actor, state.Body.LegalEntityKey,
                state.Body.BaseCd, state.Body.StaffCd, state.EvidenceMode, ct)) throw Missing();
        return Digest(new { actor, action, read.ReadScopeVersion, grant = grant.ReadScopeVersion, state.QuoteId });
    }

    internal async Task<ApprovalBusinessIntakeProofV2> Intake(ApprovalSubmissionWireV2.Parsed incoming, CancellationToken ct)
    {
        var original = incoming.Value;
        var state = await Frozen(original, ct);
        var proof = await Eligible(state, original.StarterId, "edit", ct);
        return new(original.SubmissionId, JsonSerializer.Serialize(new { incoming.Full, proof, state.Watermark }));
    }

    internal async Task<string> Withdrawal(ApprovalSubmitCommandV2 original, ApprovalWithdrawCommandV2 command,
        bool current, CancellationToken ct)
    {
        var state = await Frozen(original, ct);
        if (state.Review?.Withdrawal == null || HashOf(command) != HashOf(state.Review.Withdrawal) ||
            command.Fact.Actor.RequesterId != original.StarterId) throw Missing();
        return current ? await Eligible(state, original.StarterId, "edit", ct) : Digest(command);
    }

    internal async Task<ApprovalBusinessDecisionProofV2> Decision(ApprovalSubmitCommandV2 original, Guid? principal,
        bool deciding, CancellationToken ct)
    {
        var state = await Frozen(original, ct);
        var actual = await authority.CurrentSubjectAsync(ct);
        var assigned = principal ?? actual;
        if (deciding && (state.Phase != "REVIEW" || original.SeparationSubjectIds.Contains(assigned) ||
            original.SeparationSubjectIds.Contains(actual))) throw Missing();
        var proofs = new List<string>();
        foreach (var actor in new[] { assigned, actual }.Distinct()) proofs.Add(await Eligible(state, actor, "confirm", ct));
        var policy = state.Sources!.Policy;
        return new(policy, policy.MinimumApprovers, Prefix, JsonSerializer.Serialize(new { original.SubmissionId, proofs }));
    }

    internal static string[] Requirements(ApprovalSubmitCommandV2 original, ApprovalBusinessDecisionProofV2 proof,
        ApprovalVoteV2[] votes, bool approved)
    {
        if (proof.FrozenPolicy is not QuotePolicyV1 policy || HashOf(policy) != original.Policy.Digest)
            throw Invalid("QUOTE_POLICY_CHANGED", 412);
        CheckVoters(original, policy, votes.Where(vote => vote.Approved == approved)
            .Select(vote => (vote.Authority.PrincipalId, vote.Authority.ActualHandlerId)).ToArray(), approved);
        return [];
    }

    private static Guid[] CheckVoters(ApprovalSubmitCommandV2 original, QuotePolicyV1 policy,
        (Guid Principal, Guid Handler)[] votes, bool approved)
    {
        if (votes.Length < (approved ? policy.MinimumApprovers : 1) ||
            votes.Select(vote => vote.Principal).Distinct().Count() != votes.Length ||
            votes.Select(vote => vote.Handler).Distinct().Count() != votes.Length)
            throw Invalid("QUOTE_REVIEW_QUORUM");
        var actors = votes.SelectMany(vote => new[] { vote.Principal, vote.Handler }).Distinct().Order().ToArray();
        if (actors.Length != votes.Sum(vote => vote.Principal == vote.Handler ? 1 : 2) ||
            actors.Any(id => id == Guid.Empty || original.SeparationSubjectIds.Contains(id)))
            throw Invalid("QUOTE_REVIEW_SEPARATION");
        return actors;
    }

    private static Guid[] Voters(QuoteReviewV1 review, QuotePolicyV1 policy, ApprovalDecisionEnvelopeV2 envelope,
        QuoteWorkflowOriginalV1 raw)
    {
        if (envelope.Decision == "WITHDRAWN")
        {
            if (review.Withdrawal == null || HashOf(envelope.TerminalActor) != HashOf(review.Withdrawal.Fact.Actor))
                throw Invalid("QUOTE_WITHDRAWAL_MISMATCH");
            return [];
        }
        var approved = envelope.Decision == "APPROVED";
        var required = approved ? Prefix + ".human-approvals/" + policy.MinimumApprovers : Prefix + ".explicit-rejection/1";
        if (envelope.DecisionMode != "HUMAN" || envelope.DecisionEvidenceDigest !=
            ApprovalCanonicalV2.Digest(Encoding.UTF8.GetBytes(raw.Evidence)) || !envelope.SatisfiedRequirementIds.Contains(required))
            throw Invalid("QUOTE_REVIEW_EVIDENCE_INVALID");
        using var document = JsonDocument.Parse(raw.Evidence);
        var evidence = document.RootElement;
        if (evidence.GetProperty("profile").GetString() != "oa.app.decision-evidence/2.0" ||
            evidence.GetProperty("decisionId").GetGuid() != envelope.DecisionId ||
            HashOf(evidence.GetProperty("decisionPolicyVersion")) != HashOf(review.Policy) ||
            HashOf(evidence.GetProperty("frozenPolicy")) != HashOf(policy) ||
            HashOf(evidence.GetProperty("satisfiedRequirementIds")) != HashOf(envelope.SatisfiedRequirementIds))
            throw Invalid("QUOTE_REVIEW_POLICY_INVALID");
        var votes = evidence.GetProperty("votes").EnumerateArray()
            .Where(vote => vote.GetProperty("approved").GetBoolean() == approved)
            .Select(vote => vote.GetProperty("authority")).Select(grant =>
                (grant.GetProperty("principalId").GetGuid(), grant.GetProperty("actualHandlerId").GetGuid())).ToArray();
        if (envelope.TerminalActor.GetProperty("kind").GetString() == "HUMAN_TASK" &&
            !votes.Contains((envelope.TerminalActor.GetProperty("decisionPrincipalId").GetGuid(),
                envelope.TerminalActor.GetProperty("actualHandlerId").GetGuid())))
            throw Invalid("QUOTE_REVIEW_ACTOR_MISMATCH");
        return CheckVoters(review.Submission!, policy, votes, approved);
    }

    internal async Task<QuoteReviewV1> Receive(OperationsAccessV1 access, QuoteStateV1 state, Guid decisionId,
        CancellationToken ct)
    {
        if (!access.OwnsContext(db) || !access.HoldsWriteFence || state.Review?.Submission == null) throw Missing();
        var review = state.Review;
        await VerifySeparation(new(db, scope.EnvironmentId, runtime.EvidenceMode, protection), state, review.Submission, ct);
        var raw = await decisions.HoldAsync(db, Native, state.EnvironmentId, review.SubmissionId, decisionId, ct) ?? throw Missing();
        var envelope = ApprovalDecisionWireV2.Parse(raw.Payload).Value;
        if (raw.Mode != state.EvidenceMode || raw.EvidenceDigest != ApprovalCanonicalV2.Hash(Encoding.UTF8.GetBytes(raw.Evidence)) ||
            !Profile.Accepts(envelope.Subject) || envelope.Subject != review.Subject || envelope.Scope != Domain(state) ||
            envelope.Policy != review.Policy || envelope.SubmissionId != review.SubmissionId || envelope.DecisionId != decisionId ||
            envelope.Sequence != "1" || envelope.RoundId != review.Submission.RoundId || envelope.Engineering != null ||
            envelope.DecidedAt < review.SubmittedAt) throw Invalid("QUOTE_DECISION_MISMATCH", 409);
        Guid[] voters;
        try { voters = Voters(review, state.Sources!.Policy, envelope, raw); }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException or
            InvalidOperationException and not OrderPriceCorrectionException)
        {
            throw new OrderPriceCorrectionException("QUOTE_REVIEW_EVIDENCE_INVALID", 422, error);
        }
        foreach (var actor in voters) await Eligible(state, actor, "confirm", ct);
        return review with { DecisionId = decisionId, Decision = envelope.Decision, Envelope = envelope,
            Approvers = voters, EvidenceDigest = raw.EvidenceDigest };
    }

    internal async Task Recheck(OperationsAccessV1 access, QuoteStateV1 state, CancellationToken ct)
    {
        if (state.Review is not { DecisionId: { } id, Envelope: not null } expected) throw Missing();
        var actual = await Receive(access, state, id, ct);
        if (Digest(expected) != Digest(actual)) throw Invalid("QUOTE_DECISION_CHANGED", 412);
        if (state.Phase == "APPROVED" && expected.Application is not { Application: "APPLIED" })
            throw Invalid("QUOTE_APPLICATION_REQUIRED");
    }

    internal async Task<string> CheckQuoteVoters(QuoteStateV1 state, CancellationToken ct, bool orderPreview = false)
    {
        if (state.Review?.Approvers is not { Length: > 0 } voters)
            throw orderPreview ? Invalid("QUOTE_REVIEW_EVIDENCE_INVALID", 409) : Missing();
        var grants = new List<string>();
        foreach (var actor in voters.Distinct().Order())
        {
            if (!await db.Sys_Users.AsNoTracking().AnyAsync(u => u.TenantId == db.CurrentTenantId &&
                u.Id == actor && u.Enable, ct))
                throw orderPreview ? Invalid("QUOTE_APPROVER_DISABLED", 409) : Missing();
            // 只转换原审批人本人的资格检查。经办人的可见性和动作检查仍按原协议隐藏。
            try { grants.Add(await Eligible(state, actor, "confirm", ct, orderPreview)); }
            catch (OrderPriceCorrectionException error) when (orderPreview && error.Status is 401 or 403 or 404)
            {
                throw Invalid("QUOTE_APPROVER_INELIGIBLE", 409);
            }
        }
        return Digest(grants);
    }

    internal async Task RecheckSealed(OperationsAccessV1 access, FormalQuoteStoreV1 store,
        FormalQuoteStoreV1.Lineage chain, QuoteStateV1 sealedState, CancellationToken ct)
    {
        var state = chain.Draft.Receipt.State;
        var submitted = chain.Submission.Receipt.State;
        var received = chain.Received.Receipt.State;
        var approved = chain.Applied.Receipt.State;
        if (decisions is not QuoteDecisionSourceV1 || submitted.Review is not { Submission: { } submission } initial ||
            approved.Review is not { Application: { Application: "APPLIED" } application, Decision: "APPROVED",
                Envelope: { } decision } review || received.Review == null || state.Sources is not { } sources ||
            sealedState.Version is not { } version) throw Missing();
        // 撤回登记可能晚于 OA 的最终决定。先复算同一轮的冻结事实，再与接收前的完整评审比较。
        if (initial.Withdrawal != null) throw Invalid("QUOTE_WITHDRAWAL_MISMATCH");
        var open = initial;
        if (chain.Withdrawal is { } pending)
        {
            var frozen = pending.Receipt.State;
            if (pending.Actor != submission.StarterId || pending.Command.Action != "WITHDRAW" ||
                pending.Command.IfMatch != chain.Submission.Receipt.ETag || chain.Received.Command.IfMatch != pending.Receipt.ETag ||
                frozen.Review?.Withdrawal is not { Fact: { } fact } request || request.SubmissionId != submission.SubmissionId ||
                request.Scope != submission.Scope || request.ProducerOwner != Owner ||
                request.FactDigest != HashOf(fact) || fact != WithdrawalFact(submitted, initial, pending.Command,
                    pending.Actor, pending.Authority, fact.WithdrawnAt)) throw Invalid("QUOTE_WITHDRAWAL_MISMATCH");
            open = initial with { Withdrawal = request };
            if (Digest(frozen) != Digest(submitted with { Revision = submitted.Revision + 1, ParentDigest = Digest(submitted),
                    Review = open, Phase = "WITHDRAW_PENDING" })) throw Invalid("QUOTE_WITHDRAWAL_MISMATCH");
        }
        var editors = await store.Editors(state, chain.Submission.Actor, ct);
        var technical = initial.Engineering;
        var snapshot = ApprovalCanonicalV2.Bytes(new
        {
            state.QuoteId, state.TenantId, state.EnvironmentId, state.Revision, state.Body, sources, state.Watermark,
            state.Editor, editors, state.SelectionExpiresAt, state.EvidenceMode, technical
        });
        var digest = ApprovalCanonicalV2.Digest(snapshot);
        var reference = sources.Policy.Reference;
        var policy = new ApprovalPolicyV2(new(reference.Owner, reference.Id.ToString("D"), reference.Version),
            reference.Version, HashOf(sources.Policy));
        var subject = new ApprovalSubjectV2(Owner, Profile.BizType, Profile.SubjectKind, state.QuoteId.ToString("D"),
            Number(state.Revision), digest);
        if (initial.SubmittedBy != chain.Submission.Actor || initial.Editor != state.Editor ||
            submission.StarterId != initial.SubmittedBy || !editors.SequenceEqual(submission.SeparationSubjectIds.Order()) ||
            submission.CommandId != chain.Submission.Command.OperationId || submission.Subject != subject ||
            initial.Subject != subject || submission.Policy != policy || initial.Policy != policy ||
            submission.Scope != Domain(state) || initial.SubmissionId != submission.SubmissionId ||
            submission.Snapshot.CanonicalBytesBase64 != Convert.ToBase64String(snapshot) || submission.Snapshot.Digest != digest ||
            submission.BusinessSubmittedRowVersion != RowVersion(submitted.Revision) ||
            Digest(open) != Digest(received.Review with { Approvers = null, DecisionId = null, Decision = null,
                Envelope = null, EvidenceDigest = null }) ||
            Digest(received.Review) != Digest(review with { Application = null, ApplicationId = null }) ||
            Digest(review) != Digest(sealedState.Review) || Digest(review) != Digest(version.Content.Review) ||
            chain.Received.Command.SubmissionId != submission.SubmissionId || chain.Received.Command.DecisionId != decision.DecisionId ||
            chain.Applied.Command.SubmissionId != submission.SubmissionId || chain.Applied.Command.DecisionId != decision.DecisionId ||
            review.ApplicationId != chain.Applied.Command.OperationId || application.ReceiptId != review.ApplicationId ||
            application.DecisionId != decision.DecisionId || application.DecisionPayloadDigest != decision.PayloadDigest ||
            application.ActionActorId != chain.Applied.Actor || application.Subject != subject || application.ProducerOwner != Owner ||
            application.SubmissionId != submission.SubmissionId || application.OutcomeCode != "APPROVED" ||
            application.BusinessResultVersion != Number(approved.Revision) ||
            !await MatchesApplication(db, application, ApprovalCanonicalV2.Bytes(application), state.EvidenceMode, ct))
            throw Invalid("QUOTE_APPLICATION_REQUIRED", 409);
        foreach (var current in new[] { submitted, received, approved, sealedState })
            if (Digest(current.Body) != Digest(state.Body) || Digest(current.Sources) != Digest(sources) ||
                current.Watermark != state.Watermark || current.Editor != state.Editor) throw Missing();
        await Recheck(access, approved, ct);
    }

    internal async Task<QuoteReviewV1> Apply(OperationsAccessV1 access, QuoteStateV1 state, Guid operation,
        DateTimeOffset now, CancellationToken ct)
    {
        await Recheck(access, state, ct);
        var review = state.Review!;
        var decision = review.Envelope!;
        var version = Number(state.Revision + 1);
        var receipt = ApprovalApplicationReceiptWireV2.Seal(new("oa.app/2.0", decision.Scope, operation,
            review.SubmissionId, "1", Guid.NewGuid(), Owner, review.SubmissionId, decision.InstanceId, decision.DecisionId,
            decision.PayloadDigest, decision.Subject, Profile.ReceiptAction(decision.Subject), "APPLIED", decision.Decision,
            now, access.ActorId, null, new(Owner, decision.Subject.SubjectId, version), version, version,
            new(Owner, operation.ToString("D"), "1"), null, now, null!));
        return review with { ApplicationId = operation, Application =
            ApprovalApplicationReceiptWireV2.Parse(ApprovalCanonicalV2.Bytes(receipt)) };
    }
}
