using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    private sealed record DocumentTarget(QuoteTemplateScopeV1 Scope, QuoteReceiptV1 Receipt, QuoteControlV1 Control)
    {
        internal QuoteSealedV1 Seal => Receipt.State.Version!;
    }
    private sealed record Preparation(DocumentTarget Target, QuoteTemplateOriginalV1? Template, QuotePreviewCheckV1? Replay);

    private static async Task RequireDocumentAccess(OperationsAccessV1 access, CancellationToken ct)
    {
        foreach (var name in new[] { "issue", "document.read", "price.read" })
            if (!await (await access.ActionAsync(Resource, name, ct)).HasEstimateDraftScope(ct)) throw Missing();
        if (!CanReadPrices(access) || !await access.HasEstimateDraftScope(ct)) throw Missing();
    }

    private async Task<DocumentTarget> DocumentVersion(OfferSession session, Guid root, long number, CancellationToken ct)
    {
        var receipt = await Visible(session.Access, await session.Store.Version(root, number, ct), ct);
        var state = receipt.State;
        foreach (var name in new[] { "issue", "document.read", "price.read" })
        {
            var action = await session.Access.ActionAsync(Resource, name, ct);
            if (!await action.CanAccessEstimateDraft(state.Creator, state.Department, ct)) throw Missing();
        }
        var control = await session.Offers.Control(root, number, false, ct) ?? throw Missing();
        if (state.Version is not { } version || state.Phase != "SEALED" || state.QuoteId != root || state.VersionNo != number ||
            version.Content.QuoteId != root || version.Content.VersionNo != number || version.Content.Body.Customer == null ||
            version.Digest != Digest(version.Content) || control.Digest != version.Digest ||
            control.Net != version.Content.Totals.Net || control.Currency != version.Content.Body.Currency ||
            Digest(state.Body) != Digest(version.Content.Body)) throw Invalid("QUOTE_DOCUMENT_INCOMPLETE");
        return new(new(db.CurrentTenantId, scope.EnvironmentId, session.Access.ActorId, root, number,
            state.Body.LegalEntityKey, version.Content.Body.Customer.Id), receipt, control);
    }

    private static void CurrentDocument(DocumentTarget target, string tag, DateTimeOffset at)
    {
        if (target.Control.ETag != tag || target.Control.Status != "DRAFT") throw Invalid("QUOTE_STALE", 412);
        if (target.Seal.Content.Body.ValidUntilUtc is not { } end || end <= at) throw Invalid("QUOTE_EXPIRED", 409);
    }

    private async Task<QuoteTemplateOriginalV1[]> Catalog(IQuoteTemplateSourceV1? source, DocumentTarget target,
        bool hold, CancellationToken ct)
    {
        if (source == null) throw Invalid("QUOTE_TEMPLATE_UNAVAILABLE", 503);
        var templates = await source.ReadAsync(target.Scope, Native, hold, ct) ?? throw Invalid("QUOTE_TEMPLATE_UNAVAILABLE", 503);
        var choices = new HashSet<(string, string, string)>();
        foreach (var original in templates)
        {
            var choice = QuotePdfV1.Verify(original);
            if (!choices.Add((choice.TemplateId, choice.Version, choice.Locale))) throw Invalid("QUOTE_TEMPLATE_INVALID");
        }
        return templates;
    }

    private async Task<QuoteTemplateOriginalV1> SelectTemplate(IQuoteTemplateSourceV1? source, DocumentTarget target,
        QuoteTemplateChoiceV1 choice, bool hold, CancellationToken ct)
    {
        var originals = await Catalog(source, target, hold, ct);
        return originals.SingleOrDefault(x => QuotePdfV1.Verify(x) == choice) ?? throw Invalid("QUOTE_TEMPLATE_CHANGED", 409);
    }

    private QuoteDocumentRegistryV1 Documents(OfferSession session) => new(db, scope.EnvironmentId, session.Offers);

    private async Task<bool> CanDisclosePreview(OfferSession session, QuoteDocumentRegistryV1.Location preview,
        CancellationToken ct)
    {
        if (preview.EnvironmentId != scope.EnvironmentId) return false;
        try
        {
            await RequireDocumentAccess(session.Access, ct);
            await DocumentVersion(session, preview.QuoteId, preview.VersionNo, ct);
            return true;
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 401 or 403 or 404 ||
            e.Message == "OWNER_SCOPE_MAPPING_UNAVAILABLE") { return false; }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 401 or 403 or 404) { return false; }
    }

    internal Task<QuoteTemplateReadV1> DocumentTemplates(Guid root, long number, string tag, IQuoteTemplateSourceV1? source,
        CancellationToken ct) => OfferRun<QuoteTemplateReadV1>(async (session, token) =>
    {
        var target = await DocumentVersion(session, root, number, token);
        Match(target.Receipt, tag);
        var originals = await Catalog(source, target, false, token);
        await HoldHead(session.Store, root, tag, token);
        var documents = Documents(session);
        var previous = await documents.Latest(session.Access.ActorId, root, number, token);
        var saved = previous is Guid plan ? await documents.Read(plan, session.Access.ActorId, root, number, target.Seal.Digest, null, token) : null;
        var at = await session.Validation.DatabaseTime(token);
        CurrentDocument(target, target.Control.ETag, at);
        var choices = originals.Where(t => t.ExpiresAt > at).Select(QuotePdfV1.Verify).ToArray();
        var latest = saved is { Knowledge: "REGISTERED", Plan: { } p } && p.ControlTag == target.Control.ETag &&
            choices.Contains(p.Request.Template) && p.ExpiresAt > at ? p : null;
        return new(root, number, tag, target.Control.ETag, choices, previous, latest);
    }, ct, document: true);

    internal static (Guid Key, string Tag) DocumentHeaders(QuoteOfferHeadersV1 headers)
    {
        if (headers.Keys.Length != 1 || !Guid.TryParseExact(headers.Keys[0], "D", out var key) || key == Guid.Empty ||
            headers.Intent.Length != 0 || headers.Fact.Length != 0 || headers.IfMatch.Length != 1)
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        var value = headers.IfMatch[0].Trim(' ', '\t');
        if (!value.StartsWith("\"QTN-CONTROL:", StringComparison.Ordinal) || !value.EndsWith('"') ||
            value.Length > 128 || value[1..^1].Split(':') is not [_, var id, var number, var revision] ||
            !Guid.TryParseExact(id, "D", out var root) || !long.TryParse(number, out var version) || version <= 0 ||
            !long.TryParse(revision, out var rev) || rev <= 0 || value != $"\"QTN-CONTROL:{id}:{version}:{rev}\"")
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        return (key, $"\"QTN-CONTROL:{root:D}:{version}:{rev}\"");
    }

    internal async Task<QuotePreviewCheckV1> PreviewDocument(Guid root, long number, QuotePreviewInputV1 request,
        QuoteOfferHeadersV1 headers, IQuoteTemplateSourceV1? source, bool inspect, CancellationToken ct)
    {
        var (key, tag) = DocumentHeaders(headers);
        var input = OperationsOwnerV1.Freeze(request);
        if (input?.Template == null || input.PreviousPlanId == Guid.Empty) throw Invalid("QUOTE_COMMAND_INVALID", 400);
        var attempt = new QuotePreviewAttemptV1(root, number, tag, key, input);
        QuotePreviewCommandV1 Command(Guid actor) => new(db.CurrentTenantId, actor, key, "POST",
            $"/api/main/v1/quotations/{root:D}/versions/{number}/issue-preview", root, number, tag, null, null, input);

        async Task<QuotePreviewCheckV1?> Replay(OfferSession session, DocumentTarget target, CancellationToken token)
        {
            var actor = session.Access.ActorId;
            if (await QuoteDocumentRegistryV1.Find(db, actor, key, token) is { } location)
            {
                var saved = await Documents(session).Read(location.PlanId, actor, root, number, target.Seal.Digest, Command(actor), token);
                if (saved.Knowledge == "REGISTERED")
                    session.Validation.CheckTerms = at =>
                    {
                        if (saved.Plan!.ExpiresAt <= at) throw Invalid("QUOTE_PREVIEW_EXPIRED", 409);
                    };
                return saved;
            }
            if (await session.Offers.Original(actor, key, token) is { } offer)
            {
                await DiscloseOffer(session, offer.Result, token);
                throw Invalid("COMMAND_KEY_REUSED", 409);
            }
            if (await session.Offers.OriginalIssue(actor, key, token) is { } issued)
            {
                await DiscloseIssue(session, issued, token);
                throw Invalid("COMMAND_KEY_REUSED", 409);
            }
            return null;
        }

        async Task<Preparation> PrepareDocument(OfferSession session, CancellationToken token)
        {
            var target = await DocumentVersion(session, root, number, token);
            await session.Store.Hold("offer-command", QuoteIssueStoreV1.Address(session.Access.ActorId, key), token);
            await EngineeringQuoteStoreV1.RequireCommitted(db, token);
            if (await Replay(session, target, token) is { } saved) return new(target, null, saved);
            CurrentDocument(target, tag, await session.Validation.DatabaseTime(token));
            if (input.SubmitEstimate) throw Invalid("SUBMIT_ESTIMATE_UNAVAILABLE");
            var original = await SelectTemplate(source, target, input.Template, false, token);
            return new(target, original with { Font = original.Font.ToArray(),
                Spec = original.Spec with { Fields = original.Spec.Fields.ToArray() } }, null);
        }

        try
        {
            var before = await OfferRun(PrepareDocument, ct, document: true);
            if (before.Replay != null) return before.Replay;
            // 两次独立事务之间绘制，目录和报价锁均已释放。
            var pdf = QuotePdfV1.Render(before.Target.Seal, before.Template!);
            return await OfferRun<QuotePreviewCheckV1>(async (session, token) =>
            {
                var actor = session.Access.ActorId;
                var target = await DocumentVersion(session, root, number, token);
                await session.Store.Hold("offer-command", QuoteIssueStoreV1.Address(actor, key), token);
                await EngineeringQuoteStoreV1.RequireCommitted(db, token);
                if (await Replay(session, target, token) is { } saved) return saved;
                if (before.Target.Scope != target.Scope || before.Target.Control != target.Control ||
                    before.Target.Receipt.ETag != target.Receipt.ETag) throw Invalid("QUOTE_STALE", 412);
                var selected = await SelectTemplate(source, target, input.Template, true, token);
                await HoldHead(session.Store, root, target.Receipt.ETag, token);
                var documents = Documents(session);
                if (input.PreviousPlanId != await documents.Latest(actor, root, number, token))
                    throw Invalid("QUOTE_PREVIEW_CHANGED", 409);
                async Task Recheck(CancellationToken last)
                {
                    var current = await DocumentVersion(session, root, number, last);
                    if (current.Control != target.Control || current.Receipt.ETag != target.Receipt.ETag ||
                        (await session.Store.Head(root, last))?.Receipt.ETag != target.Receipt.ETag)
                        throw Invalid("QUOTE_STALE", 412);
                    var actual = await SelectTemplate(source, current, input.Template, false, last);
                    if (actual.ExpiresAt != selected.ExpiresAt) throw Invalid("QUOTE_TEMPLATE_CHANGED", 409);
                }
                await Recheck(token);
                session.Access.AtCommit(Recheck);
                var now = await session.Validation.DatabaseTime(token);
                var expires = new[] { now.AddMinutes(15), selected.ExpiresAt.ToUniversalTime(),
                    target.Seal.Content.Body.ValidUntilUtc!.Value }.Min();
                void Validate(DateTimeOffset at)
                {
                    CurrentDocument(target, tag, at);
                    if (expires <= at) throw Invalid("QUOTE_PREVIEW_EXPIRED", 409);
                }
                Validate(now);
                session.Validation.CheckTerms = Validate;
                if (inspect) return new("NOT_OBSERVED", null, Attempt: attempt);
                return await documents.Stage(Command(actor), headers, target.Control, selected.Spec, pdf, expires, token);
            }, ct, document: true);
        }
        catch (OrderPriceCorrectionException e) when (inspect && e.Status is 409 or 412 or 422)
        { return new(e.Message == "COMMAND_KEY_REUSED" ? "CONFLICT" : "REJECTED", null, e.Message, attempt); }
    }

    // 仅供租户内显式后台维护，不作为文档读取或下载入口。
    public Task<int> CleanExpiredPreviewsAsync(int limit, CancellationToken ct = default)
    {
        if (limit is < 1 or > 500 || db.CurrentTenantId == Guid.Empty || Mode != "REAL" || !scope.Owns(db))
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        var registry = new QuoteDocumentRegistryV1(db, scope.EnvironmentId, new(db, scope.EnvironmentId, Mode, protection));
        return registry.Clean(limit, ct);
    }
}
