using System.Runtime.ExceptionServices;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    private sealed record AcceptanceTarget(QuoteReceiptV1 Seal, QuoteControlV1 Control, QuoteIssueManifestV1 Manifest,
        QuoteEvidenceBasisV1 Basis);
    private sealed record EvidenceTicket(QuoteEvidenceLookupV1 Lookup, string Observation, string Control, DateTimeOffset Until);
    private sealed record AcceptanceCut(QuotePartnerResultV1? Use, string Vector, DateTimeOffset Until,
        CommercialIntakeService.PreparedQuote? Publication);
    private QuoteAcceptanceStoreV1 Acceptances(OfferSession session) => new(db, scope.EnvironmentId, session.Offers);
    private static OrderPriceCorrectionException NeedEvidence() => Invalid("ACCEPTANCE_EVIDENCE_REQUIRED");
    private static OrderPriceCorrectionException NoEvidenceOwner() => Invalid("CUSTOMER_EVIDENCE_UNAVAILABLE", 503);
    private static OrderPriceCorrectionException EvidenceChanged() => Invalid("CUSTOMER_EVIDENCE_CHANGED", 412);

    private async Task<AcceptanceTarget> AcceptanceVersion(OfferSession session, Guid root, long number, CancellationToken ct)
    {
        var access = session.Access;
        var receipt = await Visible(access, await session.Store.Version(root, number, ct), ct);
        var state = receipt.State;
        await RequireDisclosure(access, state, ct);
        await DocumentPermission(access, state, ct);
        var reader = await access.ActionAsync(Resource, "customer.evidence.read", ct);
        if (!await reader.CanAccessEstimateDraft(state.Creator, state.Department, ct)) throw Missing();
        var control = await session.Offers.Control(root, number, false, ct) ?? throw Missing();
        if (state.Version is not { } version || state.Phase != "SEALED" || state.QuoteId != root ||
            state.VersionNo != number || version.Digest != control.Digest || version.Content.Totals.Net != control.Net ||
            state.Body.Currency != control.Currency || Digest(state.Body) != Digest(version.Content.Body) ||
            Digest(state.Sources) != Digest(version.Content.Sources) || control.Status == "DRAFT")
            throw Invalid("QUOTE_NOT_ISSUED", 409);
        var manifest = await session.Offers.Manifest(root, null, number, ct) ?? throw Invalid("QUOTE_REISSUE_REQUIRED", 409);
        var document = await PublicDocument(access, session.Store, manifest, ct);
        var issued = manifest.Issue;
        var use = await PartnerOriginal(db, protection, manifest.Actor, issued.CommandKey, ct);
        if (use == null || !MatchesIssue(manifest, use) || use.RecordedAt != issued.IssuedAt ||
            issued.IssuedAt < version.Content.SealedAt || issued.IssuedAt >= state.Body.ValidUntilUtc ||
            await session.Offers.OriginalIssue(manifest.Actor, issued.CommandKey, ct) != issued)
            throw Invalid("QUOTE_REISSUE_REQUIRED", 409);
        await new BpUseParticipant(db, protection, time).RequireQuoteReceipt(use, ct);
        await session.Offers.VerifyIssue(manifest, ct);
        return new(receipt, control, manifest, QuoteAcceptanceStoreV1.Basis(version, document));
    }

    private static void Issued(AcceptanceTarget t, string tag, DateTimeOffset at)
    {
        if (t.Control.Status == "ACCEPTED") throw Invalid("QUOTE_ALREADY_ACCEPTED", 409);
        if (t.Control is not { Status: "ISSUED", Revision: 2 } || t.Control.ETag != tag || t.Manifest.Issue.IssuedTag != tag)
            throw Invalid("QUOTE_STALE", 412);
        RequireAcceptanceWindow(t.Manifest.Issue.IssuedAt, t.Seal.State.Body.ValidUntilUtc!.Value, at);
    }

    internal static void RequireAcceptanceWindow(DateTimeOffset issued, DateTimeOffset until, DateTimeOffset at)
    {
        if (at < issued || at >= until) throw Invalid("QUOTE_EXPIRED", 409);
    }

    private QuoteEvidenceLookupV1 EvidenceLookup(OfferSession session, AcceptanceTarget t, Guid id) =>
        new(db.CurrentTenantId, scope.EnvironmentId, session.Access.ActorId, t.Control.QuoteId, t.Control.VersionNo, id);

    private static void CheckEvidence(QuoteEvidenceObservationV1 observed, QuoteEvidenceLookupV1 lookup,
        AcceptanceTarget target, DateTimeOffset at)
    {
        var e = observed.Evidence ?? throw NeedEvidence();
        if (e.Reference is not { Owner: "CustomerEvidenceOwner", Purpose: "ACCEPT" } reference ||
            reference.Id == Guid.Empty || reference.Id != lookup.EvidenceId || !Code(reference.Version) || !Hash(reference.Digest) ||
            e.CustomerActor == Guid.Empty || e.Action != "ACCEPT" || !observed.Authorized || !Code(observed.AuthorityVersion))
            throw NeedEvidence();
        if (e.Coverage != "WHOLE_VERSION" || e.Amended) throw Invalid("PARTIAL_ACCEPTANCE_REQUIRES_NEW_VERSION");
        if (e.Basis != target.Basis) throw Invalid("EVIDENCE_DOCUMENT_MISMATCH");
        if (e.OccurredAt < target.Manifest.Issue.IssuedAt || e.OccurredAt > e.ReceivedAt || e.ReceivedAt > at ||
            e.OccurredAt.Offset != TimeSpan.Zero || e.ReceivedAt.Offset != TimeSpan.Zero || at >= observed.ExpiresAt)
            throw EvidenceChanged();
    }

    private async Task<QuoteEvidenceObservationV1> HoldEvidence(OfferSession session, AcceptanceTarget target,
        QuoteEvidenceLookupV1 lookup, CancellationToken ct)
    {
        if (lookup.EvidenceId == Guid.Empty) throw NeedEvidence();
        var owner = customerEvidence ?? throw NoEvidenceOwner();
        var value = await owner.ReadAsync(db, Native, lookup, true, ct) ?? throw NeedEvidence();
        if (!value.HeldUntilCommit) throw BpUseScopeGate.LockUnproven();
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        CheckEvidence(value, lookup, target, await session.Validation.DatabaseTime(ct));
        session.Access.AtCommit(async last =>
        {
            var current = await owner.ReadAsync(db, Native, lookup, false, last);
            if (current != value) throw EvidenceChanged();
        });
        session.Validation.SourceTerms += at => CheckEvidence(value, lookup, target, at);
        return value;
    }

    internal Task<QuoteEvidenceReadV1> CustomerEvidence(Guid root, QuoteEvidenceQueryV1 query, CancellationToken ct) =>
        OfferRun(async (session, token) =>
        {
            var target = await AcceptanceVersion(session, root, query.VersionNo, token);
            var lookup = EvidenceLookup(session, target, query.EvidenceId);
            var observed = await HoldEvidence(session, target, lookup, token);
            await session.Store.Hold("root", root, token);
            var tag = target.Control.ETag;
            var now = await session.Validation.DatabaseTime(token);
            Issued(target, tag, now);
            if ((await session.Store.LatestSeal(root, token))?.Receipt.ETag != target.Seal.ETag ||
                await session.Offers.Control(root, query.VersionNo, false, token) != target.Control)
                throw Invalid("QUOTE_STALE", 412);
            var until = new[] { now.AddMinutes(10), observed.ExpiresAt, target.Seal.State.Body.ValidUntilUtc!.Value }.Min();
            session.Validation.SourceTerms += at =>
            {
                Issued(target, tag, at);
                if (at >= until) throw EvidenceChanged();
            };
            var proof = session.Offers.Seal("evidence", new EvidenceTicket(lookup, Digest(observed), tag, until));
            return new QuoteEvidenceReadV1(observed.Evidence, tag, until, Convert.ToBase64String(proof));
        }, ct);

    private EvidenceTicket OpenEvidence(OfferSession session, QuoteEvidenceReadV1? read)
    {
        if (read?.Evidence?.Reference == null || string.IsNullOrWhiteSpace(read.Proof) || read.Proof.Length > 8192)
            throw NeedEvidence();
        try
        {
            var ticket = session.Offers.Open<EvidenceTicket>("evidence", Convert.FromBase64String(read.Proof));
            if (ticket.Control != read.ControlTag || ticket.Until != read.ExpiresAt) throw EvidenceChanged();
            return ticket;
        }
        catch (FormatException) { throw NeedEvidence(); }
        catch (OrderPriceCorrectionException e) when (e.Message == "REPLAY_EVIDENCE_UNAVAILABLE") { throw EvidenceChanged(); }
    }

    internal Task<QuoteAcceptancePlanV1> PreviewAcceptance(Guid root, long number, QuoteAcceptancePreviewInputV1 request,
        string tag, CancellationToken ct) => OfferRun(async (session, token) =>
    {
        var input = OperationsOwnerV1.Freeze(request);
        var target = await AcceptanceVersion(session, root, number, token);
        var ticket = OpenEvidence(session, input.Read);
        if (ticket.Lookup != EvidenceLookup(session, target, input.Read.Evidence.Reference.Id) || ticket.Control != tag)
            throw EvidenceChanged();
        var voters = await approval.CheckQuoteVoters(target.Seal.State, token);
        var id = Guid.NewGuid();
        var body = new QuoteAcceptanceInputV1(id, input.Read.Evidence, input.MappingRenewalId);
        await session.Store.Hold("offer-command", QuoteIssueStoreV1.Address(session.Access.ActorId, id), token);
        var cut = await ProtectAcceptance(session, target, new(root, number, id, tag, body), voters,
            ticket, null, null, false, false, token);
        var plan = new QuoteAcceptancePlanV1(root, number, tag, body, cut.Until);
        await Acceptances(session).SavePlan(new(db.CurrentTenantId, scope.EnvironmentId, session.Access.ActorId,
            plan, cut.Vector, target.Seal.State.Version!.Content.Sources.Fx), token);
        return plan;
    }, ct);

    // Q19、Q20 和 Q28 在同一锁序中核源。每次重试重新构造参加者，持根后只读已保护的原件。
    private async Task<AcceptanceCut> ProtectAcceptance(OfferSession session, AcceptanceTarget target,
        QuoteAcceptanceAttemptV1 attempt, string voters, EvidenceTicket? ticket, QuoteAcceptanceStoreV1.Plan? plan,
        QuotePartnerResultV1? current, bool hidden, bool checking, CancellationToken ct)
    {
        var body = attempt.Request;
        var state = target.Seal.State;
        var id = attempt.QuoteId;
        var number = attempt.VersionNo;
        var validation = session.Validation;
        var now = await validation.DatabaseTime(ct);
        if (current == null) Issued(target, attempt.IfMatch, now);
        // F08 固定封版所选汇率。PartnerSession 在同一账套门内重读准确版本和业务日时间线。
        if (plan != null && plan.Fx != state.Version!.Content.Sources.Fx) throw Invalid("QUOTE_RATE_CHANGED", 412);
        var lookup = EvidenceLookup(session, target, body.Evidence.Reference.Id);
        var until = current == null ? ticket?.Until ?? plan!.Response.ExpiresAt : state.Body.ValidUntilUtc!.Value;
        var command = new QuotePartnerCommandV1(attempt.CommandKey, id, number, target.Control.Digest, target.Seal.ETag,
            "ACCEPT", Guid.NewGuid(), Guid.NewGuid()) { MappingRenewalId = body.MappingRenewalId };
        QuoteEvidenceObservationV1? observed = null;
        string? vector = null;
        var publisher = new QuoteResultPublisherV1(db, session.Offers);
        CommercialIntakeService.PreparedQuote? publication = null;
        QuoteResultPublisherV1.Entry? predecessor = null;
        async Task Publication(OperationsAccessV1 write, QuoteOfferBindingV1 binding,
            CommercialIntakeService.QuoteSource? source, CancellationToken last)
        {
            if (binding.Origin.IsManual)
            {
                if (source != null || binding.Route != null || body.MappingRenewalId != null) throw QuoteIssueStoreV1.Required();
                return;
            }
            if (source == null || binding.Route == null || intake is not CommercialIntakeService service)
                throw QuoteIssueStoreV1.Required();
            predecessor = await publisher.Head(id, last) ?? throw Invalid("INCOMPLETE", 409);
            if (predecessor.Route != binding.Route) throw Invalid("INCOMPLETE", 409);
            if (current != null)
            {
                using var original = System.Text.Json.JsonDocument.Parse(predecessor.Body);
                if (!original.RootElement.GetProperty("quoteStatus").ValueEquals("ACCEPTED") ||
                    !original.RootElement.GetProperty("quoteVersion").ValueEquals(number.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                    throw Invalid("INCOMPLETE", 409);
                return;
            }
            publication = await service.HoldQuotePublication(db, Native, write, source, binding.Route,
                state, predecessor, last, accept: true);
            session.Access.AtCommit(publication.Verify);
            validation.SourceTerms += at => { if (publication.ValidUntil <= at) throw Missing(); };
        }
        async Task Evidence(CancellationToken last)
        {
            observed = await HoldEvidence(session, target, lookup, last);
            if (observed.Evidence != body.Evidence || ticket != null && ticket.Observation != Digest(observed))
                throw EvidenceChanged();
            validation.SourceTerms += at =>
            {
                if (current == null) Issued(target, attempt.IfMatch, at);
                else if (at >= state.Body.ValidUntilUtc || at < current.RecordedAt) throw Invalid("QUOTE_EXPIRED", 409);
                if (at >= until) throw Invalid("ACCEPTANCE_PLAN_EXPIRED", 409);
            };
        }
        async Task Root(CancellationToken last)
        {
            // PartnerSession 已在同一根锁内核对最新封存原件，此处再核该版控制和签发清单。
            if (await session.Offers.Control(id, number, false, last) != target.Control) throw Invalid("QUOTE_STALE", 412);
            await session.Offers.VerifyIssue(target.Manifest, last);
            if (predecessor != null && (await publisher.Head(id, last))?.BodyHash != predecessor.BodyHash)
                throw Invalid("INCOMPLETE", 409);
            if (current == null) await Acceptances(session).RequireVacant(id, last);
            else if ((await Acceptances(session).Decision(id, number, last))?.DecisionId != current.Command.EffectId)
                throw OriginalUnavailable();
        }
        void Capture(string evidence, BpUseReceipt receipt)
        {
            vector = Digest(new { target.Seal.ETag, target.Control, target.Manifest, observed, evidence, voters,
                session.Access.ReadScopeVersion, receipt.Bp, receipt.AccountId, receipt.Mapping, receipt.Currency,
                receipt.Roles, receipt.DependencyRefs, body.MappingRenewalId, Previous = predecessor?.BusinessDigest });
            if (current == null && plan != null && plan.Vector != vector) throw Invalid("ACCEPTANCE_PLAN_CHANGED", 412);
        }
        var gates = new IssueGates(voters, Publication, Evidence, Root, Capture, current, hidden, checking);
        var inspect = ticket != null || current != null;
        var partner = await PartnerSession(authority, db, session.Access, attempt.CommandKey, command, ExpectedEffect(command),
            inspect, validation, ct, gates);
        if (partner.State == "CONFLICT") throw Invalid("COMMAND_KEY_REUSED", 409);
        if (vector == null || !inspect && partner.Original?.Command != command) throw BpUseScopeGate.Unproven();
        return new(partner.Original, vector, until, publication);
    }

    private static bool MatchesAcceptance(QuoteAcceptanceReceiptV1 r, QuotePartnerResultV1 use, AcceptanceTarget target) =>
        r.RecordedBy == use.Actor && r.RecordedAt == use.RecordedAt && r.CommandKey == use.Command.CommandKey &&
        r.UseKey == use.Command.UseKey && r.DecisionId == use.Command.EffectId && r.ReceiptHash == use.Receipt.ReceiptHash &&
        r.Request.MappingRenewalId == use.Command.MappingRenewalId && r.Request.Evidence.Basis == target.Basis &&
        r.IfMatch == target.Manifest.Issue.IssuedTag && r.ControlTag == target.Control.ETag &&
        target.Control is { Status: "ACCEPTED", Revision: 3 } && use.Receipt.Purpose == "SALES_CONFIRM" &&
        use.Effect == new QuotePartnerContinuationV1(r.QuoteId, r.VersionNo, target.Control.Digest, "ACCEPT", r.DecisionId);

    private async Task<QuoteAcceptanceReceiptV1> DiscloseAcceptance(OfferSession session, QuoteAcceptanceReceiptV1 result,
        CancellationToken ct, bool audit = false)
    {
        var target = await AcceptanceVersion(session, result.QuoteId, result.VersionNo, ct);
        if (!audit && result.RecordedBy != session.Access.ActorId) throw Missing();
        var lookup = EvidenceLookup(session, target, result.Request.Evidence.Reference.Id);
        var source = customerEvidence ?? throw Missing();
        // 历史只核原件可见性，不要求客户代表今天仍有权作出一个新决定。
        if ((await source.ReadAsync(db, Native, lookup, false, ct))?.Evidence != result.Request.Evidence) throw Missing();
        session.Access.AtCommit(async last =>
        {
            if ((await source.ReadAsync(db, Native, lookup, false, last))?.Evidence != result.Request.Evidence) throw Missing();
        });
        var use = await PartnerOriginal(db, protection, result.RecordedBy, result.CommandKey, ct) ?? throw OriginalUnavailable();
        await DisclosePartner(session, use, ct, audit);
        var store = Acceptances(session);
        if (!MatchesAcceptance(result, use, target) ||
            await store.Original(result.RecordedBy, result.CommandKey, ct) != result ||
            await store.Decision(result.QuoteId, result.VersionNo, ct) != result ||
            (await store.ReadPlan(result.RecordedBy, result.QuoteId, result.VersionNo, result.Request.PlanId, ct)).Response.Request != result.Request)
            throw OriginalUnavailable();
        return result;
    }

    internal Task<QuoteAcceptanceReceiptV1[]> AcceptanceHistory(Guid root, long number, CancellationToken ct) =>
        OfferRun<QuoteAcceptanceReceiptV1[]>(async (session, token) =>
        {
            var state = (await Visible(session.Access, await session.Store.Version(root, number, token), token)).State;
            foreach (var action in new[] { "audit.read", "customer.evidence.read", "document.read" })
                if (!await (await session.Access.ActionAsync(Resource, action, token))
                    .CanAccessEstimateDraft(state.Creator, state.Department, token)) throw Missing();
            await RequireDisclosure(session.Access, state, token);
            var original = await Acceptances(session).Decision(root, number, token);
            return original == null ? [] : [await DiscloseAcceptance(session, original, token, audit: true)];
        }, ct);

    internal Task<QuoteAcceptanceReceiptV1> AcceptQuote(Guid root, long number, QuoteAcceptanceInputV1 request,
        QuoteOfferHeadersV1 headers, bool inspect, CancellationToken ct)
    {
        var (key, tag) = DocumentHeaders(headers);
        var body = OperationsOwnerV1.Freeze(request);
        var attempt = new QuoteAcceptanceAttemptV1(root, number, key, tag, body);
        return OfferRun(async (session, token) =>
        {
            var actor = session.Access.ActorId;
            var store = Acceptances(session);
            // 审批人须先于命令锁保护。新写资格失效不能抢在原命令的披露及同义核对之前。
            string? voters = null;
            ExceptionDispatchInfo? refusal = null;
            if (await store.Original(actor, key, token) == null)
            {
                try
                {
                    var candidate = await Visible(session.Access, await session.Store.Version(root, number, token), token);
                    voters = await approval.CheckQuoteVoters(candidate.State, token);
                }
                catch (Exception e) when (e is OrderPriceCorrectionException or ScopeAuthorizationExceptionV1 or CommercialProtocolException)
                {
                    refusal = ExceptionDispatchInfo.Capture(e);
                }
            }
            await session.Store.Hold("offer-command", QuoteIssueStoreV1.Address(actor, key), token);
            await EngineeringQuoteStoreV1.RequireCommitted(db, token);
            if (await store.Original(actor, key, token) is { } saved)
            {
                await DiscloseAcceptance(session, saved, token);
                if (saved.QuoteId != root || saved.VersionNo != number || saved.IfMatch != tag || saved.Request != body)
                    throw Invalid("COMMAND_KEY_REUSED", 409);
                return saved;
            }
            var hidden = await HiddenCommandCollision(session, key, CommandEntry.Acceptance, token);
            session.LockedNewCommand = key;
            var target = await AcceptanceVersion(session, root, number, token);
            if (body?.Evidence?.Reference == null || body.PlanId == Guid.Empty) throw NeedEvidence();
            var plan = await store.ReadPlan(actor, root, number, body.PlanId, token);
            if (plan.Response.Request != body || tag != plan.Response.ControlTag) throw Invalid("ACCEPTANCE_PLAN_CHANGED", 412);
            if (inspect)
            {
                // 预读仅用于分流。终局分支持根复核后直接退出，仍可试办时沿用完整准入的锁序。
                bool Superseded(QuoteReceiptV1 seal, QuoteControlV1 current) =>
                    seal.State.VersionNo > number || current is { Revision: > 2, Status: "ACCEPTED" };
                var latest = await Visible(session.Access, await session.Store.LatestSeal(root, token), token);
                if (Superseded(latest, target.Control) ||
                    await session.Validation.DatabaseTime(token) >= plan.Response.ExpiresAt)
                {
                    await session.Store.Hold("root", root, token);
                    latest = await Visible(session.Access, await session.Store.LatestSeal(root, token), token);
                    var currentControl = await session.Offers.Control(root, number, false, token) ?? throw Missing();
                    var superseded = Superseded(latest, currentControl);
                    if (!superseded && await session.Validation.DatabaseTime(token) < plan.Response.ExpiresAt)
                        throw Invalid("QUOTE_STALE", 412);
                    await authority.ValidateFinalAuthorityAsync(session.Access, actor, token);
                    throw Invalid(superseded ? "ACCEPTANCE_PLAN_SUPERSEDED" : "ACCEPTANCE_PLAN_EXPIRED", 409);
                }
            }
            refusal?.Throw();
            var cut = await ProtectAcceptance(session, target, attempt, voters ?? throw BpUseScopeGate.LockUnproven(),
                null, plan, null, hidden, inspect, token);
            if (hidden && !inspect) throw Missing();
            var use = cut.Use ?? throw BpUseScopeGate.Unproven();
            var control = await session.Offers.AppendAccepted(target.Control, token);
            var result = await store.Record(attempt, headers, use, control, token);
            if (!MatchesAcceptance(result, use, target with { Control = control })) throw OriginalUnavailable();
            if (use.Origin.IsIntake != (cut.Publication != null)) throw QuoteIssueStoreV1.Required();
            var publisher = new QuoteResultPublisherV1(db, session.Offers);
            if (cut.Publication != null) await publisher.Publish(cut.Publication, control, token);
            session.Access.AtCommit(async last =>
            {
                if (await store.Original(actor, key, last, ownWrite: true) != result ||
                    await store.Decision(root, number, last) != result ||
                    await session.Offers.Control(root, number, false, last) != control ||
                    (await session.Store.LatestSeal(root, last))?.Receipt.ETag != target.Seal.ETag ||
                    await store.ReadPlan(actor, root, number, body.PlanId, last) != plan ||
                    cut.Publication != null && (await publisher.Head(root, last))?.BodyHash != cut.Publication.Wire.BodyHash)
                    throw OriginalUnavailable();
                await session.Offers.VerifyIssue(target.Manifest, last);
            });
            if (inspect)
            {
                await authority.ValidateFinalAuthorityAsync(session.Access, actor, token);
                await session.Access.ValidateLocationKindWindowAsync(token);
                await session.Validation.Validate(actor, token);
                throw new OfferCheckRollback();
            }
            return result;
        }, ct);
    }

    internal async Task<QuoteAcceptanceCheckV1> CheckAcceptance(Guid root, long number, QuoteAcceptanceInputV1 input,
        QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        var (key, tag) = DocumentHeaders(headers);
        var attempt = new QuoteAcceptanceAttemptV1(root, number, key, tag, input);
        try { return new("REGISTERED", await AcceptQuote(root, number, input, headers, true, ct)); }
        catch (OfferCheckRollback) { return new("NOT_OBSERVED", null, Attempt: attempt); }
        catch (OfferRolledBack e) when (e.Refusal.Status is 400 or 409 or 412 or 422)
        { return new("REJECTED", null, e.Refusal.Message, attempt); }
        catch (OfferRolledBack e) { throw e.Refusal; }
        catch (OrderPriceCorrectionException e) when (e.Message == "COMMAND_KEY_REUSED")
        { return new("CONFLICT", null, e.Message, attempt); }
    }

    internal async Task<QuoteCurrentReadV1> CurrentAcceptance(Guid root, long number, CancellationToken ct)
    {
        var unknown = new QuoteCurrentReadV1(root, number, "UNKNOWN");
        try
        {
            var cut = await OfferRun<(PartnerValidation Validation, QuoteAcceptanceReceiptV1 Decision, string Vector)?>(
                async (session, token) =>
                {
                    var target = await AcceptanceVersion(session, root, number, token);
                    if (customerEvidence == null || target.Control.Status != "ACCEPTED") return null;
                    var store = Acceptances(session);
                    var result = await store.Decision(root, number, token);
                    if (result == null || await store.Original(result.RecordedBy, result.CommandKey, token) != result) return null;
                    var use = await PartnerOriginal(db, protection, result.RecordedBy, result.CommandKey, token);
                    if (use == null || !MatchesAcceptance(result, use, target)) return null;
                    var plan = await store.ReadPlan(result.RecordedBy, root, number, result.Request.PlanId, token);
                    if (plan.Response.Request != result.Request || plan.Response.ControlTag != result.IfMatch) return null;
                    var voters = await approval.CheckQuoteVoters(target.Seal.State, token);
                    var key = Guid.NewGuid();
                    await session.Store.Hold("offer-command", QuoteIssueStoreV1.Address(session.Access.ActorId, key), token);
                    var proof = await ProtectAcceptance(session, target, new(root, number, key, result.IfMatch, result.Request),
                        voters, null, plan, use, false, false, token);
                    return (session.Validation, result, proof.Vector);
                }, ct);
            if (cut == null || cut.Value.Validation.ValidatedAt is not { } at) return unknown;
            var decision = cut.Value.Decision;
            var proof = Digest(new { db.CurrentTenantId, scope.EnvironmentId, root, number, decision, cut.Value.Vector, at });
            return new(root, number, "KNOWN", decision.Status, decision.ControlTag, decision.Fact, at, proof);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 409 or 412 or 422 or 503) { return unknown; }
    }
}
