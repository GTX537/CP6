using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    private QuoteAllocationStoreV1 IntentStore() => new(db, scope.EnvironmentId, Mode, protection);

    private static string IntentTag(Guid id, long revision) => $"\"QTN-INTENT:{id:D}:{revision}\"";

    internal static (Guid Key, string? Control, string? Intent) IntentCommandHeaders(QuoteOfferHeadersV1 headers, bool cancel)
    {
        if (headers.Keys.Length != 1 || !Guid.TryParseExact(headers.Keys[0], "D", out var key) || key == Guid.Empty ||
            headers.Fact.Length != 0 || headers.Intent.Length > 1 || !cancel && headers.Intent.Length != 0)
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        var control = headers.IfMatch.Length == 0 ? null : DocumentHeaders(headers with { Intent = [] }).Tag;
        if (!cancel) return (key, control, null);
        if (headers.Intent.Length == 0) throw Invalid("PRECONDITION_REQUIRED", 428);
        var tag = headers.Intent[0].Trim(' ', '\t');
        if (tag.Length is < 2 or > 128 || tag[1..^1].Split(':') is not ["QTN-INTENT", var raw, var revision] ||
            !Guid.TryParseExact(raw, "D", out var id) || id == Guid.Empty || !long.TryParse(revision, out var n) ||
            n <= 0 || tag != IntentTag(id, n)) throw Invalid("QUOTE_COMMAND_INVALID", 400);
        return (key, control, tag);
    }

    private async Task RequireIntentRead(OperationsAccessV1 access, CancellationToken ct)
    {
        await RequireDisclosure(access, null, ct, command: false);
        var grant = await access.ActionAsync(Resource, "order-source.read", ct);
        if (!CanReadPrices(grant) || !await grant.HasEstimateDraftScope(ct)) throw Missing();
    }

    private async Task<QuoteStateV1> IntentVersion(OfferSession session, Guid root, long? version,
        Guid? intent, CancellationToken ct)
    {
        // 先过普通对象读门再定位子键。来源范围先于报价根，不能持根后再取伙伴锁。
        if (intent is Guid id)
        {
            await Visible(session.Access, await session.Store.Head(root, ct), ct);
            version = await db.Database.SqlQuery<long?>($"""
                SELECT version_no AS "Value" FROM cp6_quote_v1.order_intents
                WHERE tenant_id={db.CurrentTenantId} AND environment_id={scope.EnvironmentId}
                  AND quote_id={root} AND intent_id={id}
                """).SingleOrDefaultAsync(ct) ?? throw Missing();
        }
        var (seal, _, binding) = await ActionTarget(session, root, version ?? throw Missing(), ct, command: false);
        await ScopedAction(session, seal.State, "order-source.read", ct);
        await ScopedAction(session, seal.State, "source.read", ct);
        await ReadOrigin(session, binding, ct);
        return seal.State;
    }

    private static QuoteOrderIntentReadV1 IntentView(QuoteStateV1 seal, QuoteIntentRevisionV1 revision)
    {
        var intent = revision.Intent;
        if (intent.QuoteId != seal.QuoteId || intent.VersionNo != seal.VersionNo ||
            intent.SealDigest != seal.Version?.Digest) throw OriginalUnavailable();
        var lines = seal.Body.Lines.ToDictionary(l => l.LineId);
        return new(intent.QuoteId, intent.VersionNo, intent.IntentId, revision.Revision, revision.State,
            IntentTag(intent.IntentId, revision.Revision), intent.ClientIntentRef,
            intent.Lines.OrderBy(l => l.LineId).Select(l => new QuoteIntentLineV1(l.LineId,
                lines[l.LineId].Unit ?? throw OriginalUnavailable(), l.RequestedQuantity)).ToArray());
    }

    private async Task<QuoteOrderIntentReadV1> ReadIntent(OfferSession session, Guid root, Guid id, CancellationToken ct,
        bool current = false)
    {
        await RequireIntentRead(session.Access, ct);
        var seal = await IntentVersion(session, root, null, id, ct);
        var book = await IntentStore().Read(root, ct);
        var revision = book?.Intents.SingleOrDefault(i => i.Intent.IntentId == id) ?? throw OriginalUnavailable();
        var view = IntentView(seal, revision);
        // 只在 Q34 展示现状。历史命令仍按当时的修订和回执逐字复验。
        if (!current || revision.State != "COMMITTED") return view;
        var plans = book!.Previews.Where(p => p.IntentId == id).Select(p => p.PlanId).ToHashSet();
        var claim = book.Claims.SingleOrDefault(c => plans.Contains(c.PlanId)) ?? throw OriginalUnavailable();
        return view with { Released = book.Releases.Any(r => r.AllocationId == claim.AllocationId) };
    }

    // 受理来源的有效期在最后一次权限等待之后统一检查，读取不取得新写资格。
    internal Task<QuoteOrderIntentReadV1> ReadOrderIntent(Guid root, Guid id, CancellationToken ct) =>
        OfferRun((session, token) => ReadIntent(session, root, id, token, current: true), ct, intent: IntentAccess.Read);

    private async Task<QuoteIntentCommandV1> DiscloseIntent(OfferSession session, QuoteIntentCommandV1 reply,
        CancellationToken ct)
    {
        await session.Access.ActionAsync(Resource, "command.read", ct);
        if (reply.Order != null) return await DiscloseOrder(session, reply, ct);
        var original = reply.Intent;
        QuoteOrderIntentReadV1 latest;
        if (reply.Preview is { } preview)
        {
            await RequireIntentRead(session.Access, ct);
            var seal = await IntentVersion(session, original.QuoteId, null, original.OrderIntentId, ct);
            await SalesDepartment(session.Access, preview.SalesOrganization, false, ct);
            var book = await IntentStore().Read(original.QuoteId, ct) ?? throw OriginalUnavailable();
            var stored = book.Previews.SingleOrDefault(p => p.PlanId == preview.PlanId) ?? throw OriginalUnavailable();
            if (stored.IntentId != original.OrderIntentId || stored.Sales?.Subject.Actor != session.Access.ActorId ||
                Digest(QuoteOrderSourcePreviewV1.From(stored.PlanId, stored.Sales.Subject.SalesOrganization,
                    seal.Version!.Content, stored.Plan, preview.ControlTag == null ? null : stored)) != Digest(preview))
                throw OriginalUnavailable();
            latest = IntentView(seal, book.Intents.Single(r => r.Intent.IntentId == original.OrderIntentId));
        }
        else latest = await ReadIntent(session, original.QuoteId, original.OrderIntentId, ct);
        // 逐条重放已经证实首修订必为 PREPARED。历史命令不能被后来取消或采用的结果覆盖。
        var atCommand = original.Revision == 1
            ? latest with { Revision = 1, State = "PREPARED", ETag = IntentTag(latest.OrderIntentId, 1) }
            : latest;
        if (Digest(atCommand) != Digest(original)) throw OriginalUnavailable();
        return reply;
    }

    internal Task<QuoteIntentCommandV1> PrepareOrderIntent(Guid root, long version, QuoteOrderIntentInputV1 input,
        QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        var (key, control, _) = IntentCommandHeaders(headers, false);
        var body = OperationsOwnerV1.Freeze(input);
        if (body?.Lines is not { Length: > 0 and <= 200 } || body.Lines.Any(l => l == null) || !Code(body.ClientIntentRef))
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        body = body with { Lines = body.Lines.OrderBy(l => l.LineId).ToArray() };
        return WriteIntent(new(root, version, null, key, control, null, body, null), headers, null, ct);
    }

    internal Task<QuoteIntentCommandV1> CancelOrderIntent(Guid root, Guid intent, QuoteIntentCancelInputV1 input,
        QuoteOfferHeadersV1 headers, CancellationToken ct, IQuoteOrderAbsenceV1? absence = null)
    {
        var (key, control, tag) = IntentCommandHeaders(headers, true);
        if (!Code(input?.Reason, 1000)) throw Invalid("QUOTE_COMMAND_INVALID", 400);
        return WriteIntent(new(root, null, intent, key, control, tag, null, input), headers,
            absence ?? salesCreation as IQuoteOrderAbsenceV1, ct);
    }

    private Task<QuoteIntentCommandV1> WriteIntent(QuoteIntentAttemptV1 attempt, QuoteOfferHeadersV1 headers,
        IQuoteOrderAbsenceV1? absence, CancellationToken ct) => OfferRun(async (s, token) =>
    {
        var actor = s.Access.ActorId;
        var root = attempt.QuoteId;
        var key = attempt.CommandKey;
        var observed = await s.Offers.OriginalIntent(actor, key, token);
        await s.Store.Hold("offer-command", QuoteIssueStoreV1.Address(actor, key), token);
        if (await s.Offers.OriginalIntent(actor, key, token) is { } original)
        {
            if (original.Attempt.Order != null || original.Attempt.Preview != null || original.Attempt.QuoteId != root || original.Attempt.IntentId != attempt.IntentId ||
                original.Attempt.VersionNo != attempt.VersionNo)
                await IntentVersion(s, root, attempt.VersionNo, attempt.IntentId, token);
            await DiscloseIntent(s, original.Result, token);
            if (Digest(original.Attempt) != Digest(attempt)) throw Invalid("COMMAND_KEY_REUSED", 409);
            return original.Result;
        }
        if (observed != null) throw OriginalUnavailable();
        var seal = await IntentVersion(s, root, attempt.VersionNo, attempt.IntentId, token);
        if (await HiddenCommandCollision(s, key, CommandEntry.Intent, token)) throw Missing();
        s.LockedNewCommand = key;
        await ScopedAction(s, seal, "order-source.prepare", token);
        await s.Store.Hold("root", root, token);
        var control = await s.Offers.Control(root, seal.VersionNo, false, token) ?? throw Missing();
        if (attempt.IfMatch != null && attempt.IfMatch != control.ETag) throw Invalid("QUOTE_STALE", 412);
        var store = IntentStore();
        var book = await store.Read(root, token);
        QuoteIntentRevisionV1 revision;
        if (attempt.IntentId is Guid id)
        {
            var prior = book?.Intents.SingleOrDefault(r => r.Intent.IntentId == id) ?? throw Missing();
            if (attempt.IntentIfMatch != IntentTag(id, prior.Revision)) throw Invalid("QUOTE_STALE", 412);
            if (prior.State != "PREPARED") throw Invalid("QUOTE_INTENT_NOT_PREPARED", 409);
            revision = await store.Cancel(actor, prior, absence, s.Access, token);
        }
        else
        {
            var body = attempt.Prepare!;
            var previous = book?.Intents.SingleOrDefault(r => r.Intent.ClientIntentRef == body.ClientIntentRef);
            if (previous != null)
            {
                if (previous.Intent.VersionNo != seal.VersionNo ||
                    !IntentView(seal, previous).Lines.SequenceEqual(body.Lines)) throw Invalid("QUOTE_INTENT_CONFLICT", 409);
                revision = previous;
            }
            else
            {
                if (control.Status != "ACCEPTED") throw Invalid("QUOTE_NOT_ACCEPTED", 409);
                var accepted = await Acceptances(s).Decision(root, seal.VersionNo, token, history: true) ?? throw OriginalUnavailable();
                var impacts = Impacts(s);
                var last = (await impacts.Chain(accepted, token)).LastOrDefault();
                var evidence = last == null ? accepted.Request.Evidence :
                    (await Acceptances(s).OriginalCorrection(last.RecordedBy, last.CommandKey, token))?.Request.Read.Assessment.Evidence;
                if (await impacts.HoldCurrent(s.Store, accepted, token, last?.Fact, evidence) == null)
                    throw Invalid("QUOTE_STALE", 412);
                var units = seal.Body.Lines.ToDictionary(l => l.LineId, l => l.Unit);
                if (body.Lines.Any(l => !units.TryGetValue(l.LineId, out var unit) || l.Unit != unit))
                    throw Invalid("QUOTE_LINE_SOURCE_INVALID");
                var intent = new QuoteOrderIntentV1(root, seal.VersionNo, seal.Version!.Digest, accepted.DecisionId,
                    accepted.DecisionDigest, Guid.NewGuid(), body.ClientIntentRef,
                    body.Lines.Select(l => new QuoteAllocationRequestV1(l.LineId, l.RequestedQuantity)).ToArray());
                var prepared = await store.Prepare(actor, intent, token);
                revision = prepared.Intents.Single(r => r.Intent.IntentId == intent.IntentId);
            }
        }
        var reply = new QuoteIntentCommandV1(key, attempt.Action, IntentView(seal, revision));
        await s.Offers.RecordIntent(actor, attempt, headers, reply, token);
        s.Access.AtCommit(async last =>
        {
            var stored = await s.Offers.OriginalIntent(actor, key, last, own: true) ?? throw OriginalUnavailable();
            if (Digest(stored.Attempt) != Digest(attempt) || Digest(stored.Result) != Digest(reply) ||
                await s.Offers.Control(root, seal.VersionNo, false, last) != control) throw OriginalUnavailable();
        });
        return reply;
    }, ct, intent: IntentAccess.Write);
}
