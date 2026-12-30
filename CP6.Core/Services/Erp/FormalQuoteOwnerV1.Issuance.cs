using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    private async Task<QuoteIssuedV1> DiscloseIssue(OfferSession session, QuoteIssuedV1 issued, CancellationToken ct)
    {
        var access = session.Access;
        var original = await Visible(access, await session.Store.Version(issued.QuoteId, issued.VersionNo, ct), ct);
        await RequireDisclosure(access, original.State, ct);
        await DocumentPermission(access, original.State, ct);
        var use = await PartnerOriginal(db, protection, access.ActorId, issued.CommandKey, ct) ?? throw Missing();
        await DisclosePartner(session, use, ct);
        var manifest = await session.Offers.Manifest(issued.QuoteId, issued.DocumentId, issued.VersionNo, ct)
            ?? throw QuoteIssueStoreV1.NotRegistered();
        if (manifest.Issue != issued || manifest.Actor != access.ActorId || manifest.SealDigest != original.State.Version?.Digest ||
            !MatchesIssue(manifest, use)) throw OriginalUnavailable();
        return issued;
    }

    private static bool MatchesIssue(QuoteIssueManifestV1 m, QuotePartnerResultV1 use) =>
        m.Issue.Request.MappingRenewalId == use.Command.MappingRenewalId &&
        m.Actor == use.Actor && m.Tenant == use.Tenant && m.Environment == use.Environment &&
        m.EvidenceDigest == use.EvidenceDigest && m.ReceiptHash == use.Receipt.ReceiptHash && m.UseKey == use.Receipt.UseKey &&
        use.Command.CommandKey == m.Issue.CommandKey && use.Command.UseKey == m.UseKey && use.Command.Action == "ISSUE" &&
        use.Effect == new QuotePartnerContinuationV1(m.Issue.QuoteId, m.Issue.VersionNo, m.SealDigest, "ISSUE", m.Document.DocumentId) &&
        use.Receipt.Purpose == "SALES_NEW_SOURCE" && use.Receipt.BusinessEffectKey == m.Document.DocumentId.ToString("D") &&
        use.Receipt.Consumer == new BpUseSourceRef("Main.QTN", m.Issue.QuoteId.ToString("D"),
            m.Issue.VersionNo.ToString(System.Globalization.CultureInfo.InvariantCulture), m.SealDigest, "SALES_NEW_SOURCE");

    internal Task<object> RecoverCommand(Guid key, CancellationToken ct) =>
        OfferRun<object>(async (session, token) =>
        {
            var actor = session.Access.ActorId;
            if (await session.Offers.Original(actor, key, token) is { } offer)
                return await DiscloseOffer(session, offer.Result, token);
            if (await session.Offers.OriginalIssue(actor, key, token) is { } issue)
                return await DiscloseIssue(session, issue, token);
            if (await Acceptances(session).OriginalAction(actor, key, token) is { } action)
                return await DiscloseAction(session, action, token);
            if (await Acceptances(session).OriginalCorrection(actor, key, token) is { } correction)
                return await DiscloseCorrection(session, correction, token);
            if (await Acceptances(session).Original(actor, key, token) is { } result)
                return await DiscloseAcceptance(session, result, token);
            var intent = await session.Offers.OriginalIntent(actor, key, token) ?? throw Missing();
            return await DiscloseIntent(session, intent.Result, token);
        }, ct);

    internal async Task<QuoteIssueCheckV1> CheckIssue(Guid root, long number, QuoteIssueInputV1 input,
        QuoteOfferHeadersV1 headers, IQuoteTemplateSourceV1? templates, CancellationToken ct)
    {
        var (key, tag) = DocumentHeaders(headers);
        var attempt = new QuoteIssueAttemptV1(root, number, tag, key, input);
        try { return new("REGISTERED", await Issue(root, number, input, headers, templates, true, ct)); }
        catch (OfferCheckRollback) { return new("NOT_OBSERVED", null, Attempt: attempt); }
        catch (OfferRolledBack rollback) when (rollback.Refusal.Status is 400 or 409 or 412 or 422)
        { return new("REJECTED", null, rollback.Refusal.Message, attempt); }
        catch (OfferRolledBack rollback) { throw rollback.Refusal; }
        catch (OrderPriceCorrectionException error) when (error.Message == "COMMAND_KEY_REUSED")
        { return new("CONFLICT", null, error.Message, attempt); }
    }

    internal Task<QuoteIssuedV1> Issue(Guid root, long number, QuoteIssueInputV1 request,
        QuoteOfferHeadersV1 headers, IQuoteTemplateSourceV1? templates, bool inspect, CancellationToken ct)
    {
        var (key, tag) = DocumentHeaders(headers);
        var input = OperationsOwnerV1.Freeze(request);
        if (input?.Template == null || input.MappingRenewalId == Guid.Empty || input.PlanId == Guid.Empty || !Hash(input.Sha256) || input.ByteLength <= 0)
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        return OfferRun(async (session, token) =>
        {
            var actor = session.Access.ActorId;
            var store = session.Store;
            var offers = session.Offers;
            var candidate = await Visible(session.Access, await store.Version(root, number, token), token);
            await RequireDisclosure(session.Access, candidate.State, token);
            await DocumentPermission(session.Access, candidate.State, token);
            // 只预取新命令需要的投票人。命中原编号时不要求当前仍有新签发资格。
            string? voters = null;
            Exception? refusal = null;
            if (await offers.OriginalIssue(actor, key, token) == null)
            {
                try { voters = await approval.CheckQuoteVoters(candidate.State, token); }
                catch (OrderPriceCorrectionException error) { refusal = error; }
            }
            await store.Hold("offer-command", QuoteIssueStoreV1.Address(actor, key), token);
            await EngineeringQuoteStoreV1.RequireCommitted(db, token);
            if (await offers.OriginalIssue(actor, key, token) is { } prior)
            {
                await DiscloseIssue(session, prior, token);
                if (prior.QuoteId != root || prior.VersionNo != number || prior.ControlTag != tag || prior.Request != input)
                    throw Invalid("COMMAND_KEY_REUSED", 409);
                return prior;
            }
            var hidden = await HiddenCommandCollision(session, key, CommandEntry.Issue, token);
            session.LockedNewCommand = key;
            if (!inspect && refusal != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(refusal);
            await RequireDocumentAccess(session.Access, token);
            var target = await DocumentVersion(session, root, number, token);
            var state = target.Receipt.State;
            var validation = session.Validation;
            var observedAt = await validation.DatabaseTime(token);
            if (inspect)
            {
                // 原号锁内已排除登记。只有不可回退的修订或已过宽限期的固定计划能排除迟到首发。
                var superseded = target.Control is not { Revision: 1, Status: "DRAFT" } ||
                    (await Visible(session.Access, await store.Head(root, token), token)).State.Revision > state.Revision;
                if (superseded || await Documents(session).PastIssueGrace(actor, target.Control, input, observedAt, token))
                {
                    await authority.ValidateFinalAuthorityAsync(session.Access, actor, token);
                    throw Invalid(superseded ? "QUOTE_ISSUE_SUPERSEDED" : "QUOTE_ISSUE_PLAN_EXPIRED", 409);
                }
            }
            if (refusal != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(refusal);
            CurrentDocument(target, tag, observedAt);
            var command = new QuotePartnerCommandV1(key, root, number, target.Seal.Digest, target.Receipt.ETag,
                "ISSUE", Guid.NewGuid(), Guid.NewGuid()) { MappingRenewalId = input.MappingRenewalId };
            var publisher = new QuoteResultPublisherV1(db, offers);
            CommercialIntakeService.PreparedQuote? publication = null;
            async Task Publication(OperationsAccessV1 write, QuoteOfferBindingV1 binding,
                CommercialIntakeService.QuoteSource? source, CancellationToken last)
            {
                if (binding.Origin.IsManual)
                {
                    if (source != null || binding.Route != null || input.MappingRenewalId != null) throw QuoteIssueStoreV1.Required();
                    return;
                }
                if (source == null || binding.Route == null || intake is not CommercialIntakeService service)
                    throw QuoteIssueStoreV1.Required();
                var before = await publisher.Head(root, last) ?? throw Invalid("INCOMPLETE", 409);
                publication = await service.HoldQuotePublication(db, Native, write, source, binding.Route, state, before, last, issue: true);
                session.Access.AtCommit(publication.Verify);
                validation.SourceTerms += at => { if (publication.ValidUntil <= at) throw Missing(); };
            }

            QuoteTemplateOriginalV1? selected = null;
            async Task Template(CancellationToken last) =>
                selected = await SelectTemplate(templates, target, input.Template, true, last);
            var registry = Documents(session);
            QuotePreviewV1? plan = null;
            byte[]? bytes = null;
            async Task VerifyTemplate(CancellationToken last)
            {
                var actual = await SelectTemplate(templates, target, input.Template, false, last);
                if (selected == null || actual.ExpiresAt != selected.ExpiresAt || Digest(actual.Spec) != selected.Digest)
                    throw Invalid("QUOTE_TEMPLATE_CHANGED", 409);
            }
            async Task Document(CancellationToken last)
            {
                var current = await DocumentVersion(session, root, number, last);
                if (current.Control != target.Control || current.Scope != target.Scope || current.Receipt.ETag != target.Receipt.ETag ||
                    (await store.Head(root, last))?.Receipt.ETag != target.Receipt.ETag) throw Invalid("QUOTE_STALE", 412);
                (plan, bytes) = await registry.ForIssue(actor, current.Control, input, last);
                await VerifyTemplate(last);
                session.Access.AtCommit(VerifyTemplate);
                validation.SourceTerms += at =>
                {
                    CurrentDocument(target, tag, at);
                    if (at >= plan.ExpiresAt || at >= selected!.ExpiresAt) throw Invalid("QUOTE_PREVIEW_EXPIRED", 409);
                };
            }

            // 参加者沿用当前连接和验证集合。核对也走到登记和读回，最后由外层回滚。
            var gates = new IssueGates(voters ?? throw BpUseScopeGate.LockUnproven(), Publication, Template, Document,
                HiddenCollision: hidden, Checking: inspect);
            var result = await PartnerSession(authority, db, session.Access, key, command, ExpectedEffect(command),
                false, validation, token, gates);
            if (result.State == "CONFLICT")
            {
                session.LockedNewCommand = null;
                throw Invalid("COMMAND_KEY_REUSED", 409);
            }
            if (result.Original is not { } use || plan == null || selected == null || bytes == null ||
                use.Command != command || use.Origin.IsIntake != (publication != null)) throw BpUseScopeGate.Unproven();
            // 核对仍按空号试办并回滚。实际签发在登记前连同本次伙伴用途一起回滚。
            if (hidden && !inspect) throw Missing();
            var control = await offers.AppendIssued(target.Control, token);
            var issued = new QuoteIssuedV1(root, number, tag, key, input, control.Status, command.EffectId, control.ETag, use.RecordedAt);
            var document = new QuotePublicDocumentV1(root, number, issued.DocumentId, issued.IssuedAt, plan.Sha256,
                plan.ByteLength, state.Body.OfferKey, control.Currency, control.Net);
            var manifest = new QuoteIssueManifestV1(db.CurrentTenantId, scope.EnvironmentId, actor, target.Seal.Digest, issued,
                document, selected.Spec, plan, command.UseKey, use.Receipt.ReceiptHash, use.EvidenceDigest);
            if (!MatchesIssue(manifest, use)) throw BpUseScopeGate.Unproven();
            await offers.Register(manifest, headers, bytes, token);
            await registry.Reference(plan, token);
            if (publication != null) await publisher.Publish(publication, control, token);
            async Task Verify(CancellationToken last)
            {
                await offers.VerifyIssue(manifest, last);
                if (await offers.Control(root, number, false, last) != control ||
                    (await store.Head(root, last))?.Receipt.ETag != target.Receipt.ETag ||
                    publication != null && (await publisher.Head(root, last))?.BodyHash != publication.Wire.BodyHash)
                    throw OriginalUnavailable();
            }
            session.Access.AtCommit(Verify);
            if (inspect)
            {
                await authority.ValidateFinalAuthorityAsync(session.Access, actor, token);
                await session.Access.ValidateLocationKindWindowAsync(token);
                await validation.Validate(actor, token);
                throw new OfferCheckRollback();
            }
            return issued;
        }, ct);
    }

    private static async Task DocumentPermission(OperationsAccessV1 access, QuoteStateV1 state, CancellationToken ct)
    {
        var read = await access.ActionAsync(Resource, "document.read", ct);
        if (!await read.CanAccessEstimateDraft(state.Creator, state.Department, ct)) throw Missing();
    }

    private sealed record DownloadGrant(Guid Tenant, Guid Environment, Guid Actor, Guid Root, Guid Id, string Sha, DateTimeOffset Until);
    private IDataProtector Downloads => protection.CreateProtector("Main.Erp.QuoteDownload/1");

    private async Task<QuotePublicDocumentV1> PublicDocument(OperationsAccessV1 access, FormalQuoteStoreV1 store,
        QuoteIssueManifestV1 manifest, CancellationToken ct)
    {
        var doc = manifest.Document;
        var original = await Visible(access, await store.Version(doc.QuoteId, doc.VersionNo, ct), ct);
        var state = original.State;
        await DocumentPermission(access, state, ct);
        var seal = state.Version ?? throw Missing();
        if (manifest.SealDigest != seal.Digest || doc.OfferKey != state.Body.OfferKey ||
            doc.Net != seal.Content.Totals.Net || doc.Currency != state.Body.Currency)
            throw Invalid("UNAVAILABLE", 503);
        return doc;
    }

    private async Task<QuotePublicDocumentV1?> FindVersionDocument(OperationsAccessV1 access, FormalQuoteStoreV1 store,
        Guid root, long number, CancellationToken ct)
    {
        var receipt = await Visible(access, await store.Version(root, number, ct), ct);
        await DocumentPermission(access, receipt.State, ct);
        var vault = new QuoteIssueStoreV1(db, scope.EnvironmentId, Mode, protection);
        var manifest = await vault.Manifest(root, null, number, ct);
        if (manifest != null) return await PublicDocument(access, store, manifest, ct);
        if ((await vault.Control(root, number, false, ct))?.Status == "ISSUED") throw QuoteIssueStoreV1.NotRegistered();
        return null;
    }

    internal Task<QuotePublicDocumentV1[]> IssueHistory(Guid root, long number, CancellationToken ct) =>
        Run<QuotePublicDocumentV1[]>("audit.read", false, async (access, store, token) =>
            await FindVersionDocument(access, store, root, number, token) is { } doc ? [doc] : [], ct, summaryOnly: true);

    internal Task<QuotePublicDocumentV1> VersionDocument(Guid root, long number, CancellationToken ct) =>
        Run("document.read", false, async (access, store, token) =>
            await FindVersionDocument(access, store, root, number, token) ?? throw Missing(), ct, summaryOnly: true);

    internal Task<QuoteDownloadAccessV1> Document(Guid root, Guid id, CancellationToken ct) =>
        Run("document.read", false, async (access, store, token) =>
        {
            var vault = new QuoteIssueStoreV1(db, scope.EnvironmentId, Mode, protection);
            var manifest = await vault.Manifest(root, id, null, token) ?? throw Missing();
            var doc = await PublicDocument(access, store, manifest, token);
            var until = (await new PartnerValidation(db).DatabaseTime(token)).AddMinutes(2);
            var grant = new DownloadGrant(db.CurrentTenantId, scope.EnvironmentId, access.ActorId, root, id, doc.Sha256, until);
            return new QuoteDownloadAccessV1(doc, Downloads.Protect(JsonSerializer.Serialize(grant)), until);
        }, ct, summaryOnly: true);

    internal Task<byte[]> Download(Guid root, Guid id, QuoteDownloadRequestV1 request, CancellationToken ct) =>
        Run("document.read", false, async (access, store, token) =>
        {
            if (request.Ticket is not { Length: > 0 and <= 4096 }) throw Missing();
            DownloadGrant grant;
            try { grant = JsonSerializer.Deserialize<DownloadGrant>(Downloads.Unprotect(request.Ticket)) ?? throw Missing(); }
            catch (Exception error) when (error is CryptographicException or JsonException or FormatException) { throw Missing(); }
            if (grant.Tenant != db.CurrentTenantId || grant.Environment != scope.EnvironmentId ||
                grant.Actor != access.ActorId || grant.Root != root || grant.Id != id) throw Missing();
            var vault = new QuoteIssueStoreV1(db, scope.EnvironmentId, Mode, protection);
            var manifest = await vault.Manifest(root, id, null, token) ?? throw Missing();
            var doc = await PublicDocument(access, store, manifest, token);
            if (doc.Sha256 != grant.Sha) throw Missing();
            var bytes = await vault.Download(doc, token);
            access.AtCommit(async last =>
            {
                if (grant.Until <= await new PartnerValidation(db).DatabaseTime(last)) throw Missing();
            });
            return bytes;
        }, ct, summaryOnly: true);
}
