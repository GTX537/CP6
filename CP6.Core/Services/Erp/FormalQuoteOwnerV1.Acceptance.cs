using System.Runtime.ExceptionServices;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    private const string CorrectAction = "acceptance-fact.correct";
    private static OrderPriceCorrectionException StaleCorrection() => Invalid("CORRECTION_PLAN_STALE", 412);
    private static string FactTag(QuoteAcceptanceFactV1 f) => $"\"QTN-ACCEPTANCE-FACT:{f.DecisionId:D}:{f.Revision}\"";

    internal static (Guid Key, string Control, string Fact) CorrectionHeaders(QuoteOfferHeadersV1 received)
    {
        if (received.IfMatch.Length == 0 || received.Fact.Length == 0) throw Invalid("PRECONDITION_REQUIRED", 428);
        var (key, control) = DocumentHeaders(received with { Fact = [] });
        if (received.Fact.Length != 1) throw Invalid("QUOTE_COMMAND_INVALID", 400);
        var fact = received.Fact[0].Trim(' ', '\t');
        if (fact.Length is < 2 or > 128 || fact[1..^1].Split(':') is not ["QTN-ACCEPTANCE-FACT", var raw, var revision] ||
            !Guid.TryParseExact(raw, "D", out var decision) || decision == Guid.Empty || !long.TryParse(revision, out var n) ||
            n <= 0 || fact != $"\"QTN-ACCEPTANCE-FACT:{decision:D}:{n}\"") throw Invalid("QUOTE_COMMAND_INVALID", 400);
        return (key, control, fact);
    }

    private sealed record CorrectionState(QuoteAcceptanceReceiptV1 First, QuoteControlV1 Control,
        QuoteFactImpactV1.Inventory Inventory, QuoteAcceptanceStoreV1.Cut Cut, string Effect,
        CommercialIntakeService.PreparedQuote? Publication);

    private async Task<QuoteAcceptanceReceiptV1> CorrectionOriginal(OfferSession s, Guid root,
        QuoteAssessmentQueryV1 query, CancellationToken ct)
    {
        var seal = await Visible(s.Access, await s.Store.Version(root, query.VersionNo, ct), ct);
        await RequireDisclosure(s.Access, seal.State, ct);
        foreach (var action in new[] { "audit.read", "customer.evidence.read", "document.read" })
            await ScopedAction(s, seal.State, action, ct);
        var first = await Acceptances(s).Decision(root, query.VersionNo, ct, history: true);
        if (first == null || first.DecisionId != query.DecisionId) throw Missing();
        return first;
    }

    private static QuoteAssessmentQueryV1 QueryOf(QuoteAssessmentV1 a) => new(a.VersionNo, a.DecisionId, a.Reference.Id);

    private async Task<QuoteAssessmentObservationV1> AssessmentSource(OfferSession s, Guid root,
        QuoteAssessmentQueryV1 query, bool hold, CancellationToken ct)
    {
        var provider = assessments ?? throw Invalid("ASSESSMENT_UNAVAILABLE", 503);
        var lookup = new QuoteAssessmentLookupV1(db.CurrentTenantId, scope.EnvironmentId, s.Access.ActorId, root, query);
        var observed = await provider.ReadAsync(db, Native, lookup, hold, ct) ?? throw Missing();
        var a = observed.Assessment;
        if (a?.Reference == null || a.QuoteId != root || QueryOf(a) != query) throw Missing();
        if (hold)
        {
            if (!observed.HeldUntilCommit || !Code(observed.AuthorityVersion) || a.Reference.Owner != "AcceptanceFactOwner" ||
                a.Reference.Purpose != "CORRECTION" || a.Reference.Id == Guid.Empty || !Code(a.Reference.Version) ||
                !Hash(a.Reference.Digest) || !Code(a.Reason, 500) || a.CustomerRevocationAsserted ||
                a.Finding is not ("ACCEPTANCE_UNPROVEN" or "EVIDENCE_REPLACED") ||
                (a.Finding == "EVIDENCE_REPLACED") != (a.Evidence != null)) throw Invalid("ASSESSMENT_UNPROVEN", 409);
            s.Validation.LimitSales(observed.ExpiresAt);
            s.Validation.SourceTerms += at => { if (at >= observed.ExpiresAt) throw StaleCorrection(); };
        }
        s.Access.AtCommit(async last =>
        {
            var current = await provider.ReadAsync(db, Native, lookup, false, last) ?? throw Missing();
            if (current.Assessment != a || hold && current != observed) throw StaleCorrection();
        });
        return observed;
    }

    private async Task<QuoteFactCorrectionReceiptV1> DiscloseCorrection(OfferSession s, QuoteFactCorrectionReceiptV1 r,
        CancellationToken ct)
    {
        if (r.RecordedBy != s.Access.ActorId) throw Missing();
        var a = r.Request.Read.Assessment;
        var first = await CorrectionOriginal(s, r.QuoteId, QueryOf(a), ct);
        await DiscloseAcceptance(s, first, ct, audit: true);
        if ((await AssessmentSource(s, r.QuoteId, QueryOf(a), false, ct)).Assessment != a) throw Missing();
        if (a.Evidence is { } evidence)
        {
            var lookup = new QuoteEvidenceLookupV1(db.CurrentTenantId, scope.EnvironmentId, s.Access.ActorId,
                r.QuoteId, r.VersionNo, evidence.Reference.Id);
            async Task Read(CancellationToken last)
            {
                if (customerEvidence == null || (await customerEvidence.ReadAsync(db, Native, lookup, false, last))?.Evidence != evidence)
                    throw Missing();
            }
            await Read(ct);
            s.Access.AtCommit(Read);
        }
        if (!(await Impacts(s).Chain(first, ct)).Any(x => x.EventId == r.EventId && x.Fact == r.Fact))
            throw OriginalUnavailable();
        return r;
    }

    private static string CorrectionEffect(bool current, bool stopped, bool disputed, bool own, bool withdrawn,
        string status, string finding)
    {
        if (!current || stopped || disputed) return "HISTORICAL_ONLY";
        if (own && status == "ACCEPTED")
            return finding == "EVIDENCE_REPLACED" ? "CURRENT_EVIDENCE_ONLY" : "CURRENT_EFFECT_WITHDRAWN";
        return withdrawn && finding == "EVIDENCE_REPLACED" ? "RESTORED_CURRENT" : "HISTORICAL_ONLY";
    }

    // 锁序为共同原号、业务、受理和消息流、历史披露、I18 与 I08、报价根、事实与采用集。
    // 预定位只决定是否准备发布。根内重算完整后果，变化时整笔回滚，不反向补取受理锁。
    private async Task<CorrectionState> ProtectCorrection(OfferSession s, Guid root, QuoteAssessmentQueryV1 query,
        QuoteAcceptanceStoreV1.Cut? prior, bool writing, CancellationToken ct)
    {
        var store = Acceptances(s);
        var first = await CorrectionOriginal(s, root, query, ct);
        var number = first.VersionNo;
        var (seal, before, binding) = await ActionTarget(s, root, number, ct);
        var grant = await ScopedAction(s, seal.State, CorrectAction, ct);
        // 已失效的计划不再准备受理消息，避免重复转换或证据变化掩盖未决原号的终局。
        if (prior != null)
        {
            if (before.ETag != prior.Read.ControlTag) throw StaleCorrection();
            if (await s.Validation.DatabaseTime(ct) >= prior.Read.ExpiresAt)
                throw Invalid("CORRECTION_PLAN_EXPIRED", 409);
        }
        var expected = prior?.Plan?.CommercialEffect;
        CommercialIntakeService.PreparedQuote? publication = null;
        if (writing && expected is "RESTORED_CURRENT" or "CURRENT_EFFECT_WITHDRAWN")
            publication = await PrepareStop(s, grant, seal, before, binding, true,
                expected == "RESTORED_CURRENT" ? "RESTORE" : "CORRECT", ct);
        await DiscloseAcceptance(s, first, ct, audit: true);
        var observed = await AssessmentSource(s, root, query, true, ct);
        var a = observed.Assessment;
        if (a.DecisionDigest != first.DecisionDigest || prior != null && a != prior.Read.Assessment) throw StaleCorrection();
        if (a.Evidence is { } replacement)
        {
            if (replacement.Reference == null || replacement.Action != "ACCEPT" ||
                replacement.Basis != first.Request.Evidence.Basis) throw Invalid("ACCEPTANCE_EVIDENCE_MISMATCH", 409);
            var target = await AcceptanceVersion(s, root, number, ct);
            // 补件可以晚到，但必须证明登记前、签发后且仍在报价有效期内的那次接受。
            if (replacement.OccurredAt < target.Manifest.Issue.IssuedAt ||
                replacement.OccurredAt >= target.Seal.State.Body.ValidUntilUtc!.Value ||
                replacement.OccurredAt > first.RecordedAt || replacement.ReceivedAt < replacement.OccurredAt)
                throw Invalid("CORRECTION_EVIDENCE_TIME_INVALID", 409);
            var proof = await HoldEvidence(s, target, EvidenceLookup(s, target, replacement.Reference.Id), ct);
            if (proof.Evidence != replacement) throw EvidenceChanged();
        }
        await s.Store.Hold("root", root, ct);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var head = (await s.Store.Head(root, ct))?.Receipt ?? throw Missing();
        var latest = (await s.Store.LatestSeal(root, ct))?.Receipt ?? throw Missing();
        if (await s.Offers.Control(root, number, false, ct) != before ||
            await store.Decision(root, number, ct, history: true) != first) throw StaleCorrection();
        var impacts = Impacts(s);
        var chain = await impacts.Chain(first, ct);
        var fact = chain.LastOrDefault()?.Fact ?? first.Fact;
        if (a.FactRevision != fact.Revision || a.FactDigest != fact.Digest) throw StaleCorrection();
        var inventory = await impacts.Read(first, ct);
        var active = await store.Active(root, ct);
        var own = active?.Decision == first.DecisionId;
        var stop = await store.Stop(root, number, ct);
        var current = latest.State.VersionNo == number;
        var disputed = await store.Disputed(root, latest.State.VersionNo, ct) ||
            current && (active != null && !own || own && (active!.Revision != fact.Revision || fact.Status != "PROVEN") ||
                (before.Status == "ACCEPTED") != own);
        var withdrawn = before.Status == "WITHDRAWN" && active == null && fact.Status == "UNPROVEN" &&
            chain.Length != 0 && await store.OnlyUnproven(first, before, ct);
        var effect = CorrectionEffect(current, stop != null, disputed, own, withdrawn, before.Status, a.Finding);
        var at = await s.Validation.DatabaseTime(ct);
        var until = prior?.Read.ExpiresAt ?? new[] { at.AddMinutes(10), observed.ExpiresAt }.Min();
        if (at >= until) throw Invalid("CORRECTION_PLAN_EXPIRED", 409);
        s.Validation.SourceTerms += last => { if (last >= until) throw Invalid("CORRECTION_PLAN_EXPIRED", 409); };
        var revision = await store.RootRevision(head.State, ct);
        var read = new QuoteCorrectionReadV1(prior?.Read.ReadId ?? Guid.NewGuid(), a, fact, before.ETag, FactTag(fact),
            before.Status, revision, latest.State.VersionNo, stop != null, disputed, until);
        var vector = Digest(new { head.ETag, latest = latest.ETag, first.DecisionDigest, before, observed, active, stop,
            fact, inventory, effect, grant.ReadScopeVersion, read });
        if (prior != null && (prior.Read != read || vector != prior.Vector || prior.Authority != observed.AuthorityVersion ||
            writing && (expected != effect || !prior.Plan!.Orders.SequenceEqual(QuoteFactImpactV1.Orders(inventory)))))
            throw StaleCorrection();
        return new(first, before, inventory, new(db.CurrentTenantId, scope.EnvironmentId, s.Access.ActorId, Guid.NewGuid(),
            at, vector, observed.AuthorityVersion, read, null), effect, publication);
    }

    internal Task<QuoteCorrectionReadV1> Assessment(Guid root, QuoteAssessmentQueryV1 query, CancellationToken ct) =>
        OfferRun(async (s, token) =>
        {
            if (query == null || query.AssessmentId == Guid.Empty || query.DecisionId == Guid.Empty || query.VersionNo < 1)
                throw Missing();
            await s.Store.Hold("offer-business", root, token);
            var state = await ProtectCorrection(s, root, query, null, false, token);
            await Acceptances(s).SaveCut(state.Cut, token);
            return state.Cut.Read;
        }, ct);

    internal Task<QuoteFactCorrectionInputV1> PreviewCorrection(Guid root, QuoteCorrectionPreviewV1 input, CancellationToken ct) =>
        OfferRun(async (s, token) =>
        {
            if (input == null || input.CorrectionKey == Guid.Empty || input.ReadId == Guid.Empty) throw Missing();
            var store = Acceptances(s);
            var prior = await store.ReadCut(s.Access.ActorId, root, input.ReadId, false, token);
            await s.Store.Hold("offer-business", root, token);
            var state = await ProtectCorrection(s, root, QueryOf(prior.Read.Assessment), prior, false, token);
            var plan = new QuoteFactCorrectionInputV1(input.CorrectionKey, Guid.NewGuid(), prior.Read, state.Effect, true,
                state.Effect == "RESTORED_CURRENT", QuoteFactImpactV1.Orders(state.Inventory), prior.Read.ExpiresAt);
            await store.SaveCut(state.Cut with { Plan = plan }, token);
            return plan;
        }, ct);

    internal Task<QuoteFactCorrectionReceiptV1> Correct(Guid root, QuoteFactCorrectionInputV1 input,
        QuoteOfferHeadersV1 headers, bool inspect, CancellationToken ct)
    {
        var (key, control, factTag) = CorrectionHeaders(headers);
        var body = OperationsOwnerV1.Freeze(input);
        return OfferRun(async (s, token) =>
        {
            var actor = s.Access.ActorId;
            var store = Acceptances(s);
            await s.Store.Hold("offer-command", QuoteIssueStoreV1.Address(actor, key), token);
            await EngineeringQuoteStoreV1.RequireCommitted(db, token);
            if (await store.OriginalCorrection(actor, key, token) is { } prior)
            {
                await DiscloseCorrection(s, prior, token);
                if (prior.QuoteId != root || prior.IfMatch != control || prior.FactIfMatch != factTag ||
                    Digest(prior.Request) != Digest(body)) throw Invalid("COMMAND_KEY_REUSED", 409);
                return prior;
            }
            var hidden = await HiddenCommandCollision(s, key, CommandEntry.Correction, token);
            s.LockedNewCommand = key;
            if (body?.Read?.Assessment?.Reference == null || body.Read.Fact == null || body.Orders == null ||
                body.PlanId == Guid.Empty || !body.CanApply) throw Invalid("QUOTE_COMMAND_INVALID", 400);
            var read = body.Read;
            var a = read.Assessment;
            if (body.CorrectionKey != key || a.QuoteId != root || read.ControlTag != control || read.FactTag != factTag ||
                read.Fact.DecisionId != a.DecisionId || read.Fact.Revision != a.FactRevision || FactTag(read.Fact) != factTag ||
                !control.StartsWith($"\"QTN-CONTROL:{root:D}:{a.VersionNo}:", StringComparison.Ordinal))
                throw Invalid("PRECONDITION_BODY_MISMATCH", 412);
            var cut = await store.ReadCut(actor, root, body.PlanId, true, token);
            if (Digest(cut.Plan) != Digest(body)) throw StaleCorrection();
            await s.Store.Hold("offer-business", root, token);
            var state = await ProtectCorrection(s, root, QueryOf(a), cut, true, token);
            var after = state.Control;
            if (state.Effect == "CURRENT_EFFECT_WITHDRAWN")
                after = await s.Offers.AppendStop(after, "CORRECT", token);
            else if (state.Effect == "RESTORED_CURRENT")
                after = await s.Offers.AppendStop(after, "RESTORE", token);
            var revision = checked(read.Fact.Revision + 1);
            var status = a.Evidence == null ? "UNPROVEN" : "PROVEN";
            var reference = a.Evidence?.Reference ?? read.Fact.Evidence;
            var fact = new QuoteAcceptanceFactV1(a.DecisionId, revision, status, reference,
                Digest(new { a.DecisionId, a.DecisionDigest, a.FactDigest, revision, status, evidence = reference, assessment = a.Reference, key }));
            var r = new QuoteFactCorrectionReceiptV1(root, a.VersionNo, key, control, factTag, body, fact,
                checked(read.RootRevision + 1), state.Effect, after.ETag, after.Status, false, Guid.NewGuid(), state.Cut.At, actor, "");
            r = r with { Digest = Digest(r) };
            await store.AppendCorrection(r, headers, token);
            var impacts = Impacts(s);
            await impacts.PublishCorrection(r, token);
            var publisher = new QuoteResultPublisherV1(db, s.Offers);
            if (state.Publication != null) await publisher.Publish(state.Publication, after, token);
            async Task Verify(CancellationToken last)
            {
                var head = (await s.Store.Head(root, last))?.Receipt.State ?? throw Missing();
                if (await store.RootRevision(head, last) != r.RootRevision ||
                    await s.Offers.Control(root, a.VersionNo, false, last) != after ||
                    await store.HeadFact(state.First, last) != fact ||
                    Digest(await store.OriginalCorrection(actor, key, last, own: true)) != Digest(r) ||
                    Digest(await store.ReadCut(actor, root, body.PlanId, true, last)) != Digest(cut) ||
                    Digest(await impacts.Read(state.First, last)) != Digest(state.Inventory) ||
                    state.Publication != null && (await publisher.Head(root, last))?.BodyHash != state.Publication.Wire.BodyHash)
                    throw OriginalUnavailable();
                var active = await store.Active(root, last);
                if (state.Effect == "CURRENT_EFFECT_WITHDRAWN" && active != null ||
                    state.Effect is "CURRENT_EVIDENCE_ONLY" or "RESTORED_CURRENT" &&
                    active != new QuoteAcceptanceStoreV1.Pointer(a.DecisionId, fact.Revision)) throw OriginalUnavailable();
                await impacts.PublishCorrection(r, last, verify: true);
            }
            s.Access.AtCommit(Verify);
            if (inspect)
            {
                await authority.ValidateFinalAuthorityAsync(s.Access, actor, token);
                await s.Access.ValidateLocationKindWindowAsync(token);
                await s.Validation.Validate(actor, token);
                throw new OfferCheckRollback();
            }
        if (hidden) throw Missing();
            return r;
        }, ct);
    }

    internal async Task<QuoteFactCorrectionCheckV1> CheckCorrection(Guid root, QuoteFactCorrectionInputV1 input,
        QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        var (key, control, fact) = CorrectionHeaders(headers);
        QuoteFactCorrectionCheckV1 Reply(string state, QuoteFactCorrectionReceiptV1? r = null, string? reason = null) =>
            new(state, r, root, key, control, fact, input, reason);
        try { return Reply("REGISTERED", await Correct(root, input, headers, true, ct)); }
        catch (OfferCheckRollback) { return Reply("NOT_OBSERVED"); }
        catch (OfferRolledBack rollback) when (rollback.Refusal.Status is 400 or 409 or 412 or 422)
        { return Reply("REJECTED", reason: rollback.Refusal.Message); }
        catch (OfferRolledBack rollback) { throw rollback.Refusal; }
        catch (OrderPriceCorrectionException e) when (e.Message == "COMMAND_KEY_REUSED")
        { return Reply("CONFLICT", reason: e.Message); }
    }

    private sealed record AcceptanceTarget(QuoteReceiptV1 Seal, QuoteControlV1 Control, QuoteIssueManifestV1 Manifest,
        QuoteEvidenceBasisV1 Basis);
    private sealed record EvidenceTicket(QuoteEvidenceLookupV1 Lookup, string Observation, string Control, DateTimeOffset Until);
    private sealed record AcceptanceCut(QuotePartnerResultV1? Use, string Vector, DateTimeOffset Until,
        CommercialIntakeService.PreparedQuote? Publication);
    private QuoteAcceptanceStoreV1 Acceptances(OfferSession session) => new(db, scope.EnvironmentId, session.Offers);
    private static OrderPriceCorrectionException NeedEvidence() => Invalid("ACCEPTANCE_EVIDENCE_REQUIRED");
    private static OrderPriceCorrectionException NoEvidenceOwner() => Invalid("CUSTOMER_EVIDENCE_UNAVAILABLE", 503);
    private static OrderPriceCorrectionException EvidenceChanged() => Invalid("CUSTOMER_EVIDENCE_CHANGED", 412);

    private async Task<AcceptanceTarget> AcceptanceVersion(OfferSession session, Guid root, long number, CancellationToken ct,
        bool requireEvidenceRead = true)
    {
        var access = session.Access;
        var receipt = await Visible(access, await session.Store.Version(root, number, ct), ct);
        var state = receipt.State;
        await RequireDisclosure(access, state, ct);
        await DocumentPermission(access, state, ct);
        if (requireEvidenceRead) await ScopedAction(session, state, "customer.evidence.read", ct);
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
        if (e.Reference is not { Owner: "CustomerEvidenceOwner" } reference || reference.Purpose != e.Action ||
            reference.Id == Guid.Empty || reference.Id != lookup.EvidenceId || !Code(reference.Version) || !Hash(reference.Digest) ||
            e.CustomerActor == Guid.Empty || e.Action is not ("ACCEPT" or "REJECT" or "REVOKE_ACCEPTANCE") ||
            !observed.Authorized || !Code(observed.AuthorityVersion))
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
        session.Validation.CustomerObservation = value;
        session.Validation.LimitSales(value.ExpiresAt);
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
            var accepting = observed.Evidence.Action == "ACCEPT";
            if (accepting) Issued(target, tag, now);
            else await StopBasis(session, target, observed.Evidence, token);
            if (accepting && (await session.Store.LatestSeal(root, token))?.Receipt.ETag != target.Seal.ETag ||
                await session.Offers.Control(root, query.VersionNo, false, token) != target.Control)
                throw Invalid("QUOTE_STALE", 412);
            var until = new[] { now.AddMinutes(10), observed.ExpiresAt,
                accepting ? target.Seal.State.Body.ValidUntilUtc!.Value : DateTimeOffset.MaxValue }.Min();
            session.Validation.SourceTerms += at =>
            {
                if (accepting) Issued(target, tag, at);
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
        var id = Guid.NewGuid();
        var body = new QuoteAcceptanceInputV1(id, input.Read.Evidence, input.MappingRenewalId);
        if (body.Evidence.Action is "REJECT" or "REVOKE_ACCEPTANCE")
            return await PreviewStop(session, target, ticket, body, token);
        if (body.Evidence.Action != "ACCEPT") throw NeedEvidence();
        var voters = await approval.CheckQuoteVoters(target.Seal.State, token);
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
        QuotePartnerResultV1? current, bool hidden, bool checking, CancellationToken ct,
        QuoteFactCorrectionReceiptV1? amendment = null)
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
            if (amendment != null)
            {
                var a = amendment.Request.Read.Assessment;
                if ((await AssessmentSource(session, id, QueryOf(a), true, last)).Assessment != a) throw StaleCorrection();
            }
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
            if (current == null)
            {
                await Acceptances(session).RequireVacant(id, last);
                if (number > 1) await RequireTerminated(session, id, number - 1, last);
            }
            else
            {
                var decisions = Acceptances(session);
                var first = await decisions.Decision(id, number, last) ?? throw OriginalUnavailable();
                var fact = amendment?.Fact ?? first.Fact;
                if (first.DecisionId != current.Command.EffectId || await decisions.HeadFact(first, last) != fact ||
                    await decisions.Active(id, last) != new QuoteAcceptanceStoreV1.Pointer(first.DecisionId, fact.Revision) ||
                    await decisions.Disputed(id, number, last)) throw OriginalUnavailable();
            }
        }
        void Capture(string evidence, BpUseReceipt receipt)
        {
            // Q23 只比较已验证的证据和授权版本。租期仍由 HoldEvidence 在本次读和最终时点分别核实。
            object? observation = validation.Preview == null ? observed : new { observed!.Evidence, observed.AuthorityVersion };
            vector = Digest(new { target.Seal.ETag, target.Control, target.Manifest, observed = observation, evidence, voters,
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
        var accepted = await session.Offers.Control(result.QuoteId, result.VersionNo, false, ct, 3) ?? throw OriginalUnavailable();
        if (!MatchesAcceptance(result, use, target with { Control = accepted }) ||
            await store.Original(result.RecordedBy, result.CommandKey, ct) != result ||
            await store.Decision(result.QuoteId, result.VersionNo, ct, history: true) != result ||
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
            var original = await Acceptances(session).Decision(root, number, token, history: true);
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
            if (body?.Evidence?.Reference == null || body.PlanId == Guid.Empty || body.Evidence.Action != "ACCEPT") throw NeedEvidence();
            var plan = await store.ReadPlan(actor, root, number, body.PlanId, token);
            if (plan.Response.Request != body || tag != plan.Response.ControlTag) throw Invalid("ACCEPTANCE_PLAN_CHANGED", 412);
            if (inspect)
            {
                // 预读仅用于分流。终局分支持根复核后直接退出，仍可试办时沿用完整准入的锁序。
                bool Superseded(QuoteReceiptV1 seal, QuoteControlV1 current) =>
                    seal.State.VersionNo > number || current.Revision > 2;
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
            await Impacts(session).Begin(result, token);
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
                await Impacts(session).VerifyInitial(result, last);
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

    private QuoteFactImpactV1 Impacts(OfferSession s) => new(db, scope.EnvironmentId, s.Offers);

    private static async Task<OperationsAccessV1> ScopedAction(OfferSession session, QuoteStateV1 state,
        string action, CancellationToken ct)
    {
        var grant = await session.Access.ActionAsync(Resource, action, ct);
        if (!CanReadPrices(grant) || !await grant.CanAccessEstimateDraft(state.Creator, state.Department, ct)) throw Missing();
        return grant;
    }

    private async Task<QuoteAcceptanceReceiptV1?> StopBasis(OfferSession s, AcceptanceTarget target,
        QuoteCustomerEvidenceV1 vote, CancellationToken ct)
    {
        var control = target.Control;
        var root = control.QuoteId;
        var number = control.VersionNo;
        var decisions = Acceptances(s);
        if (vote.Action == "REJECT")
        {
            if (control is not { Status: "ISSUED", Revision: 2 } || control.ETag != target.Manifest.Issue.IssuedTag ||
                await decisions.Decision(root, number, ct, history: true) != null) throw Invalid("QUOTE_NOT_REJECTABLE", 409);
            return null;
        }
        if (vote.Action != "REVOKE_ACCEPTANCE" || control.Status is not ("ACCEPTED" or "WITHDRAWN"))
            throw Invalid("QUOTE_NOT_ACCEPTED", 409);
        var withdrawn = control.Status == "WITHDRAWN";
        var historical = (await s.Store.LatestSeal(root, ct))?.Receipt.State.VersionNo > number;
        var first = await decisions.Decision(root, number, ct, history: withdrawn || historical) ??
            throw Invalid("QUOTE_NOT_ACCEPTED", 409);
        if (withdrawn && !await decisions.OnlyUnproven(first, control, ct)) throw Invalid("QUOTE_NOT_ACCEPTED", 409);
        var accepted = await s.Offers.Control(root, number, false, ct, 3) ?? throw OriginalUnavailable();
        var use = await PartnerOriginal(db, protection, first.RecordedBy, first.CommandKey, ct) ?? throw OriginalUnavailable();
        if (!MatchesAcceptance(first, use, target with { Control = accepted }) ||
            await decisions.Original(first.RecordedBy, first.CommandKey, ct) != first ||
            await decisions.Stop(root, number, ct) != null) throw OriginalUnavailable();
        await new BpUseParticipant(db, protection, time).RequireQuoteReceipt(use, ct);
        // 未证撤下不产生新答复。沿已提交的事实链找最近一次确证的原件。
        var evidence = first.Request.Evidence;
        var proven = (await Impacts(s).Chain(first, ct)).LastOrDefault(item => item.Fact.Status == "PROVEN");
        if (proven != null)
        {
            var correction = await decisions.OriginalCorrection(proven.RecordedBy, proven.CommandKey, ct);
            if (correction?.Request.Read.Assessment.Evidence is not { } replacement ||
                replacement.Reference != proven.Fact.Evidence || replacement.Basis != target.Basis) throw OriginalUnavailable();
            evidence = replacement;
        }
        if (vote.Reference.Id == evidence.Reference.Id || vote.OccurredAt <= evidence.OccurredAt) throw NeedEvidence();
        return first;
    }

    private static string StopVector(AcceptanceTarget target, QuoteEvidenceObservationV1 observed,
        QuoteAcceptanceReceiptV1? first, OperationsAccessV1 access) =>
        Digest(new { target.Seal.ETag, target.Control, target.Manifest, observed, first?.DecisionDigest, access.ReadScopeVersion });

    private async Task<QuoteAcceptancePlanV1> PreviewStop(OfferSession s, AcceptanceTarget target,
        EvidenceTicket ticket, QuoteAcceptanceInputV1 body, CancellationToken ct)
    {
        var root = ticket.Lookup.QuoteId;
        var number = ticket.Lookup.VersionNo;
        if (body.MappingRenewalId != null || ticket.Control != target.Control.ETag) throw EvidenceChanged();
        var grant = await ScopedAction(s, target.Seal.State, "customer.decide", ct);
        await s.Store.Hold("offer-command", QuoteIssueStoreV1.Address(grant.ActorId, body.PlanId), ct);
        var observed = await HoldEvidence(s, target, ticket.Lookup, ct);
        if (observed.Evidence != body.Evidence || Digest(observed) != ticket.Observation) throw EvidenceChanged();
        await s.Store.Hold("root", root, ct);
        if (await s.Offers.Control(root, number, false, ct) != target.Control) throw Invalid("QUOTE_STALE", 412);
        var first = await StopBasis(s, target, body.Evidence, ct);
        s.Validation.SourceTerms += at => { if (at >= ticket.Until) throw EvidenceChanged(); };
        var plan = new QuoteAcceptancePlanV1(root, number, ticket.Control, body, ticket.Until);
        await Acceptances(s).SavePlan(new(db.CurrentTenantId, scope.EnvironmentId, grant.ActorId, plan,
            StopVector(target, observed, first, grant), null), ct);
        return plan;
    }

    internal static (Guid Key, string Tag) ActionHeaders(string action, QuoteOfferHeadersV1 headers)
    {
        if (action != "NEGOTIATE") return DocumentHeaders(headers);
        if (headers.Keys.Length != 1 || !Guid.TryParseExact(headers.Keys[0], "D", out var key) || key == Guid.Empty ||
            headers.Intent.Length != 0 || headers.Fact.Length != 0 || headers.IfMatch.Length != 1)
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        var tag = headers.IfMatch[0].Trim(' ', '\t');
        if (!tag.StartsWith("\"QTN1:", StringComparison.Ordinal) || !tag.EndsWith('"') || tag.Length > 512 || tag.Contains(','))
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        return (key, tag);
    }

    private async Task<(QuoteReceiptV1 Seal, QuoteControlV1 Control, QuoteOfferBindingV1 Binding)> ActionTarget(
        OfferSession s, Guid root, long number, CancellationToken ct, bool command = true)
    {
        var seal = await Visible(s.Access, await s.Store.Version(root, number, ct), ct);
        var state = seal.State;
        await RequireDisclosure(s.Access, state, ct, command);
        var control = await s.Offers.Control(root, number, false, ct) ?? throw Missing();
        var binding = await s.Offers.Binding(root, ct) ?? throw Missing();
        await s.Offers.VerifyClaim(binding, ct);
        if (state.Version is not { } v || state.Phase != "SEALED" || state.QuoteId != root || state.VersionNo != number ||
            v.Content.QuoteId != root || v.Content.VersionNo != number || v.Digest != Digest(v.Content) ||
            v.Digest != control.Digest || v.Content.Totals.Net != control.Net || state.Body.Currency != control.Currency ||
            Digest(state.Body) != Digest(v.Content.Body) || binding.Origin.Customer != state.Body.Customer?.Id ||
            binding.Origin.Offer != state.Body.OfferKey || binding.Origin.Legal != state.Body.LegalEntityKey)
            throw OriginalUnavailable();
        return (seal, control, binding);
    }

    private async Task ReadOrigin(OfferSession s, QuoteOfferBindingV1 binding, CancellationToken ct)
    {
        if (!binding.Origin.IsIntake) return;
        if (intake is not CommercialIntakeService service || partners == null) throw Missing();
        await service.HoldQuoteAsync(db, Native, s.Access, binding.Origin, null, s.Validation, ct);
        await partners.ReadQuoteMapping(s.Access, binding.Origin.Legal, ct);
    }

    private async Task<QuoteActionReceiptV1> DiscloseAction(OfferSession s, QuoteActionReceiptV1 r,
        CancellationToken ct, bool audit = false)
    {
        if (!audit && r.RecordedBy != s.Access.ActorId) throw Missing();
        var (seal, _, binding) = await ActionTarget(s, r.QuoteId, r.VersionNo, ct);
        if (audit) await ScopedAction(s, seal.State, "audit.read", ct);
        await ReadOrigin(s, binding, ct);
        if (r.Request is { } request)
        {
            var target = await AcceptanceVersion(s, r.QuoteId, r.VersionNo, ct);
            var lookup = EvidenceLookup(s, target, request.Evidence.Reference.Id);
            var provider = customerEvidence ?? throw Missing();
            async Task Read(CancellationToken last)
            {
                if ((await provider.ReadAsync(db, Native, lookup, false, last))?.Evidence != request.Evidence) throw Missing();
            }
            await Read(ct);
            s.Access.AtCommit(Read);
            var plan = await Acceptances(s).ReadPlan(r.RecordedBy, r.QuoteId, r.VersionNo, request.PlanId, ct);
            if (plan.Response.Request != request || plan.Response.ControlTag != r.IfMatch || request.Evidence.Action != r.Action ||
                request.Evidence.Basis != target.Basis) throw OriginalUnavailable();
        }
        if (r.Action == "NEGOTIATE")
        {
            var draft = await Visible(s.Access, await s.Store.Operation(QuoteIssueStoreV1.Address(r.RecordedBy, r.CommandKey), ct), ct);
            if (draft.ETag != r.DraftTag || draft.State.ParentDigest != Digest(seal.State) || draft.Action != "REVISE" ||
                draft.State.QuoteId != r.QuoteId || seal.ETag != r.IfMatch || draft.State.VersionNo != r.VersionNo)
                throw OriginalUnavailable();
        }
        else
        {
            if (!long.TryParse(r.ControlTag.Trim('"').Split(':')[^1], out var revision) || revision < 2 ||
                await s.Offers.Control(r.QuoteId, r.VersionNo, false, ct, revision) is not { } after ||
                after.ETag != r.ControlTag || after.Status != r.Status || after.Digest != seal.State.Version!.Digest ||
                (await s.Offers.Control(r.QuoteId, r.VersionNo, false, ct, revision - 1))?.ETag != r.IfMatch)
                throw OriginalUnavailable();
        }
        return r;
    }

    private async Task<CommercialIntakeService.PreparedQuote?> PrepareStop(OfferSession s, OperationsAccessV1 grant,
        QuoteReceiptV1 seal, QuoteControlV1 before, QuoteOfferBindingV1 binding, bool current, string action, CancellationToken ct)
    {
        if (binding.Origin.IsManual)
        {
            if (binding.Route != null) throw QuoteIssueStoreV1.Required();
            return null;
        }
        if (!current)
        {
            await ReadOrigin(s, binding, ct);
            return null;
        }
        if (intake is not CommercialIntakeService service || binding.Route == null) throw QuoteIssueStoreV1.Required();
        var creation = await s.Store.Creation(before.QuoteId, ct) ?? throw Missing();
        var held = await service.HoldQuoteAsync(db, Native, grant, binding.Origin, creation, s.Validation, ct) ?? throw Unavailable();
        if (held.Request != binding.Request || held.Result != binding.Result ||
            await service.QuoteRoute(db, Native, grant, held, ct) != binding.Route) throw QuoteIssueStoreV1.Required();
        var predecessor = await new QuoteResultPublisherV1(db, s.Offers).Head(before.QuoteId, ct) ?? throw Invalid("INCOMPLETE", 409);
        var next = await service.HoldQuotePublication(db, Native, grant, held, binding.Route, seal.State, predecessor, ct,
            stopFrom: before.Status, stopTo: action switch { "REJECT" => "REJECTED", "RESTORE" => "ACCEPTED", _ => "WITHDRAWN" });
        s.Access.AtCommit(next.Verify);
        s.Validation.SourceTerms += at => { if (at >= next.ValidUntil) throw Missing(); };
        return next;
    }

    internal Task<QuoteActionReceiptV1> ApplyAction(Guid root, long number, string action, QuoteAcceptanceInputV1? input,
        string? reason, QuoteOfferHeadersV1 headers, bool inspect, CancellationToken ct)
    {
        var (key, tag) = ActionHeaders(action, headers);
        var attempt = new QuoteActionAttemptV1(root, number, key, tag, action,
            input == null ? null : OperationsOwnerV1.Freeze(input), reason);
        return OfferRun(async (s, token) =>
        {
            var actor = s.Access.ActorId;
            var address = QuoteIssueStoreV1.Address(actor, key);
            var store = Acceptances(s);
            await s.Store.Hold("offer-command", address, token);
            await EngineeringQuoteStoreV1.RequireCommitted(db, token);
            if (await store.OriginalAction(actor, key, token) is { } saved)
            {
                await DiscloseAction(s, saved, token);
                if (QuoteAcceptanceStoreV1.Attempt(saved) != attempt) throw Invalid("COMMAND_KEY_REUSED", 409);
                return saved;
            }
            var hidden = await HiddenCommandCollision(s, key, CommandEntry.Action, token);
            s.LockedNewCommand = key;
            var (seal, before, binding) = await ActionTarget(s, root, number, token);
            var grant = await ScopedAction(s, seal.State, action switch
            {
                "WITHDRAW" => "control", "NEGOTIATE" => "negotiate", _ => "customer.decide"
            }, token);
            if (action == "REVOKE_ACCEPTANCE" && attempt.Request?.Evidence?.Reference?.Owner == "AcceptanceFactOwner")
                throw Invalid("EVIDENCE_ACTION_MISMATCH", 409);
            var negotiating = action == "NEGOTIATE";
            if (negotiating || action == "WITHDRAW")
            {
                if (input != null || !Code(reason, 500)) throw Invalid("QUOTE_COMMAND_INVALID", 400);
            }
            else if (attempt.Request?.Evidence?.Reference == null || attempt.Request.Evidence.Action != action ||
                action is not ("REJECT" or "REVOKE_ACCEPTANCE") || attempt.Request.MappingRenewalId != null ||
                attempt.Request.PlanId == Guid.Empty || reason != null) throw NeedEvidence();
            if (negotiating)
            {
                grant = await OfferAction(s, "REVISE", seal.State, token);
                await s.Store.Hold("operation", address, token);
                if (await s.Store.Operation(address, token) != null) throw Missing();
            }
            await s.Store.Hold("offer-business", root, token);
            var control = await s.Offers.Control(root, number, false, token) ?? throw Missing();
            var latest = (await s.Store.LatestSeal(root, token))?.Receipt ?? throw Missing();
            var current = latest.ETag == seal.ETag;
            if (negotiating)
            {
                await ReadOrigin(s, binding, token);
                Match(seal, tag);
            }
            else if (before != control || control.ETag != tag)
                throw Invalid(inspect && EarlierControl(tag, control)
                    ? "ACCEPTANCE_PLAN_SUPERSEDED" : "QUOTE_STALE", 412);
            if (action == "WITHDRAW")
            {
                if (control.Status == "ACCEPTED") throw Invalid("CUSTOMER_REVOCATION_REQUIRED", 409);
                if (control is not ({ Status: "DRAFT", Revision: 1 } or { Status: "ISSUED", Revision: 2 }))
                    throw Invalid("QUOTE_NOT_WITHDRAWABLE", 409);
                if (control.Status == "ISSUED")
                    _ = await AcceptanceVersion(s, root, number, token, requireEvidenceRead: false);
                else if (await s.Offers.Manifest(root, null, number, token) != null) throw OriginalUnavailable();
            }
            var publication = negotiating ? null :
                await PrepareStop(s, grant, seal, control, binding, current, action, token);
            AcceptanceTarget? target = null;
            QuoteEvidenceObservationV1? observed = null;
            QuoteAcceptanceStoreV1.Plan? plan = null;
            if (attempt.Request is { } body)
            {
                target = await AcceptanceVersion(s, root, number, token);
                plan = await store.ReadPlan(actor, root, number, body.PlanId, token);
                if (plan.Response.Request != body || plan.Response.ControlTag != tag || plan.Fx != null)
                    throw Invalid("ACCEPTANCE_PLAN_CHANGED", 412);
                if (await s.Validation.DatabaseTime(token) >= plan.Response.ExpiresAt) throw Invalid("ACCEPTANCE_PLAN_EXPIRED", 409);
                observed = await HoldEvidence(s, target, EvidenceLookup(s, target, body.Evidence.Reference.Id), token);
                if (observed.Evidence != body.Evidence) throw EvidenceChanged();
                s.Validation.SourceTerms += at => { if (at >= plan.Response.ExpiresAt) throw Invalid("ACCEPTANCE_PLAN_EXPIRED", 409); };
            }

            await s.Store.Hold("root", root, token);
            await EngineeringQuoteStoreV1.RequireCommitted(db, token);
            if ((await s.Store.LatestSeal(root, token))?.Receipt.ETag != latest.ETag ||
                (await s.Store.Version(root, number, token))?.Receipt.ETag != seal.ETag ||
                await s.Offers.Control(root, number, false, token) != control) throw Invalid("QUOTE_STALE", 412);
            await s.Offers.VerifyClaim(binding, token);
            var after = control;
            string? draftTag = null;
            QuoteFactImpactV1.Inventory? inventory = null;
            QuoteAcceptanceReceiptV1? first = null;
            if (negotiating)
            {
                if (!current) throw Invalid("ACCEPTANCE_PLAN_SUPERSEDED", 409);
                var head = await Visible(s.Access, await s.Store.Head(root, token), token);
                if (head.ETag != seal.ETag) throw Invalid("DRAFT_ALREADY_IN_PROGRESS", 409);
                var command = new QuoteCommandV1(address, root, "REVISE", tag, reason!);
                var revised = await Transition(grant, s.Store, seal.State, command, token);
                var draft = revised with { Revision = checked(seal.State.Revision + 1), ParentDigest = Digest(seal.State) };
                draftTag = (await s.Store.Append(grant, command, draft, Now, token)).ETag;
            }
            else
            {
                if (target != null)
                {
                    if (target.Control != control) throw Invalid("QUOTE_STALE", 412);
                    first = await StopBasis(s, target, observed!.Evidence, token);
                    if (plan!.Vector != StopVector(target, observed, first, grant)) throw Invalid("ACCEPTANCE_PLAN_CHANGED", 412);
                    await s.Offers.VerifyIssue(target.Manifest, token);
                    if (first != null) inventory = await Impacts(s).Read(first, token);
                }
                if (await store.Stop(root, number, token) != null) throw Invalid("QUOTE_STOPPED", 409);
                after = await s.Offers.AppendStop(control, action, token);
                if (first != null && control.Status == "ACCEPTED" && (current || await store.IsActive(first, token)))
                    await store.ClearActive(first, token);
            }
            var result = await store.RecordAction(attempt, headers, actor, await s.Validation.DatabaseTime(token), after, draftTag, token);
            if (inventory != null) await Impacts(s).Record(inventory, result, token);
            var publisher = new QuoteResultPublisherV1(db, s.Offers);
            if (publication != null) await publisher.Publish(publication, after, token);
            async Task Verify(CancellationToken last)
            {
                if (await store.OriginalAction(actor, key, last, ownWrite: true) != result ||
                    await s.Offers.Control(root, number, false, last) != after ||
                    (await s.Store.LatestSeal(root, last))?.Receipt.ETag != latest.ETag ||
                    draftTag != null && (await s.Store.Head(root, last))?.Receipt.ETag != draftTag ||
                    plan != null && await store.ReadPlan(actor, root, number, plan.Response.Request.PlanId, last) != plan ||
                    publication != null && (await publisher.Head(root, last))?.BodyHash != publication.Wire.BodyHash)
                    throw OriginalUnavailable();
                if (first != null)
                {
                    if (await store.IsActive(first, last) || await store.Decision(root, number, last, history: true) != first ||
                        Digest(await Impacts(s).Read(first, last)) != Digest(inventory)) throw OriginalUnavailable();
                    await Impacts(s).Record(inventory!, result, last, verify: true);
                }
            }
            s.Access.AtCommit(Verify);
            if (inspect)
            {
                await authority.ValidateFinalAuthorityAsync(s.Access, actor, token);
                await s.Access.ValidateLocationKindWindowAsync(token);
                await s.Validation.Validate(actor, token);
                throw new OfferCheckRollback();
            }
            if (hidden) throw Missing();
            return result;
        }, ct);
    }

    private static string PreviousTag(QuoteControlV1 c) => $"\"QTN-CONTROL:{c.QuoteId:D}:{c.VersionNo}:{c.Revision - 1}\"";

    private static bool EarlierControl(string tag, QuoteControlV1 c) =>
        tag.StartsWith($"\"QTN-CONTROL:{c.QuoteId:D}:{c.VersionNo}:", StringComparison.Ordinal) &&
        long.TryParse(tag.Trim('"').Split(':')[^1], out var previous) && previous > 0 && previous < c.Revision;

    internal async Task<QuoteActionCheckV1> CheckAction(Guid root, long number, string action, QuoteAcceptanceInputV1? input,
        string? reason, QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        var (key, tag) = ActionHeaders(action, headers);
        var attempt = new QuoteActionAttemptV1(root, number, key, tag, action, input, reason);
        try { return new("REGISTERED", await ApplyAction(root, number, action, input, reason, headers, true, ct)); }
        catch (OfferCheckRollback) { return new("NOT_OBSERVED", null, Attempt: attempt); }
        catch (OfferRolledBack e) when (e.Refusal.Status is 400 or 409 or 412 or 422)
        { return new("REJECTED", null, e.Refusal.Message, attempt); }
        catch (OfferRolledBack e) { throw e.Refusal; }
        catch (OrderPriceCorrectionException e) when (e.Message == "COMMAND_KEY_REUSED")
        { return new("CONFLICT", null, e.Message, attempt); }
    }

    // 只在已持报价根时读已提交的前驱原件，不在这里重新取得客户、财务或受理门。
    private async Task RequireTerminated(OfferSession s, Guid root, long through, CancellationToken ct)
    {
        var decisions = Acceptances(s);
        QuoteOrderBookV1? history = null;
        for (long n = 1; n <= through; n++)
        {
            var seal = (await s.Store.Version(root, n, ct))?.Receipt.State.Version;
            var control = await s.Offers.Control(root, n, false, ct);
            if (seal == null || control == null || seal.Digest != control.Digest ||
                seal.Content.ParentVersion != (n == 1 ? (long?)null : n - 1))
                throw Invalid("QUOTE_PREDECESSOR_UNPROVEN", 409);
            var accepted = await decisions.Decision(root, n, ct, history: true);
            if (control.Status == "ISSUED") throw Invalid("QUOTE_WITHDRAWAL_REQUIRED", 409);
            if (control.Status == "ACCEPTED") throw Invalid("ACCEPTANCE_TERMINATION_UNPROVEN", 409);
            if (control is { Status: "DRAFT", Revision: 1 } && accepted == null) continue;
            var stop = await decisions.Stop(root, n, ct);
            if (stop == null || stop.Status != control.Status || stop.ControlTag != control.ETag ||
                stop.IfMatch != PreviousTag(control) || (stop.Action == "REVOKE_ACCEPTANCE") != (accepted != null))
                throw Invalid("ACCEPTANCE_TERMINATION_UNPROVEN", 409);
            if (accepted != null)
            {
                if (await decisions.IsActive(accepted, ct) ||
                    await decisions.Original(accepted.RecordedBy, accepted.CommandKey, ct) != accepted)
                    throw Invalid("ACCEPTANCE_TERMINATION_UNPROVEN", 409);
                var inventory = await Impacts(s).Read(accepted, ct);
                // 采用清单是永久的通知依据。只有每一笔都能复验对应的整单释放时，才可封存或接受后继。
                history ??= await IntentStore().ReadHistory(root, ct);
                var released = history.Releases.Select(x => x.AllocationId).ToHashSet();
                if (inventory.Orders.Any(x => !released.Contains(x.AllocationId)))
                    throw Invalid("QUOTE_SOURCE_IN_USE", 409);
                CheckAdoptions(inventory, history);
            }
        }
    }

    internal Task<QuoteControlV1> ControlHistory(Guid root, long number, CancellationToken ct) =>
        OfferRun(async (s, token) =>
        {
            var (seal, control, binding) = await ActionTarget(s, root, number, token);
            await ScopedAction(s, seal.State, "audit.read", token);
            await ReadOrigin(s, binding, token);
            return control;
        }, ct);

    internal Task<object[]> CustomerHistory(Guid root, long number, CancellationToken ct) =>
        OfferRun<object[]>(async (s, token) =>
        {
            var (seal, _, binding) = await ActionTarget(s, root, number, token);
            foreach (var action in new[] { "audit.read", "customer.evidence.read", "document.read" })
                await ScopedAction(s, seal.State, action, token);
            var store = Acceptances(s);
            var history = new List<object>();
            if (await store.Decision(root, number, token, history: true) is { } accepted)
                history.Add(await DiscloseAcceptance(s, accepted, token, audit: true));
            if (await store.Stop(root, number, token) is { } stop)
                history.Add(await DiscloseAction(s, stop, token, audit: true));
            if (history.Count == 0) await ReadOrigin(s, binding, token);
            return history.ToArray();
        }, ct);

    private sealed record CurrentBasis(QuoteAcceptanceReceiptV1 First, QuoteAcceptanceInputV1 Request,
        QuoteAcceptanceStoreV1.Plan Plan, QuotePartnerResultV1 Use, QuoteFactCorrectionReceiptV1? Amendment);

    // Q28 与 Q23 共用原决定、用途、原计划和更正链。当前证据须在 ProtectAcceptance 内另行持有并复验。
    private async Task<CurrentBasis> CurrentAcceptanceBasis(OfferSession session, AcceptanceTarget target, CancellationToken ct)
    {
        var root = target.Control.QuoteId;
        var number = target.Control.VersionNo;
        if (target.Control.Status != "ACCEPTED") throw Invalid("QUOTE_NOT_ACCEPTED", 409);
        if (customerEvidence == null) throw NoEvidenceOwner();
        var store = Acceptances(session);
        var result = await store.Decision(root, number, ct) ?? throw OriginalUnavailable();
        if (await store.Original(result.RecordedBy, result.CommandKey, ct) != result) throw OriginalUnavailable();
        var use = await PartnerOriginal(db, protection, result.RecordedBy, result.CommandKey, ct);
        var accepted = await session.Offers.Control(root, number, false, ct, 3) ?? throw OriginalUnavailable();
        if (use == null || !MatchesAcceptance(result, use, target with { Control = accepted })) throw OriginalUnavailable();
        var chain = await Impacts(session).Chain(result, ct);
        var current = result.Request;
        QuoteFactCorrectionReceiptV1? amendment = null;
        if (chain.LastOrDefault() is { } last)
        {
            amendment = await store.OriginalCorrection(last.RecordedBy, last.CommandKey, ct) ?? throw OriginalUnavailable();
            if (assessments == null) throw Invalid("ASSESSMENT_UNAVAILABLE", 503);
            if (amendment.ControlTag != target.Control.ETag || amendment.Fact.Status != "PROVEN" ||
                amendment.Request.Read.Assessment.Evidence is not { } evidence ||
                evidence.Reference != amendment.Fact.Evidence) throw EvidenceChanged();
            current = current with { Evidence = evidence };
        }
        else if (result.ControlTag != target.Control.ETag) throw EvidenceChanged();
        var plan = await store.ReadPlan(result.RecordedBy, root, number, result.Request.PlanId, ct);
        if (plan.Response.Request != result.Request || plan.Response.ControlTag != result.IfMatch) throw OriginalUnavailable();
        return new(result, current, plan, use, amendment);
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
                    var (result, current, plan, use, amendment) = await CurrentAcceptanceBasis(session, target, token);
                    var voters = await approval.CheckQuoteVoters(target.Seal.State, token);
                    var key = Guid.NewGuid();
                    await session.Store.Hold("offer-command", QuoteIssueStoreV1.Address(session.Access.ActorId, key), token);
                    var proof = await ProtectAcceptance(session, target, new(root, number, key, result.IfMatch, current),
                        voters, null, plan, use, false, false, token, amendment);
                    return (session.Validation, result with { Fact = amendment?.Fact ?? result.Fact, ControlTag = target.Control.ETag },
                        proof.Vector);
                }, ct);
            if (cut == null || cut.Value.Validation.ValidatedAt is not { } at) return unknown;
            var decision = cut.Value.Decision;
            var proof = Digest(new { db.CurrentTenantId, scope.EnvironmentId, root, number, decision, cut.Value.Vector, at });
            return new(root, number, "KNOWN", decision.Status, decision.ControlTag, decision.Fact, at, proof);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 409 or 412 or 422 or 503) { return unknown; }
    }
}
