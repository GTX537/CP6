using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.FxPublicationRules;

namespace CP6.Core.Services.Fin;

public sealed partial class FxPublicationOwnerV1
{
    private sealed record Candidate(int Priority, FxVersion Version, FxSegment Segment, FxControl Control, FxTimeline Timeline);

    private sealed record UseSelection(FxResolutionQuery Query, FxExactRef Policy, FxExactRef? Rate,
        FxExactRef? Timeline, FxExactRef? Control, Guid? ReleaseId, string RateValue, string? SourceObservationRef);

    public Task<object> Resolve(Guid context, FxResolutionQuery q, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) => (await Choose(f, q, t)).Response, ct);

    public Task<object> SelectForUse(Guid context, FxResolutionQuery q, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            Require(q.Purpose is "QUOTE_ESTIMATE" or "TRANSACTION_FREEZE", "USE_PURPOSE_DENIED");
            var choice = await Choose(f, q, t);
            await f.Store.ObserveUseSelection(choice.Id, f.Context, f.Actor.UserId, choice.Proof, t);
            return choice.Response;
        }, ct);

    private static async Task<(Guid Id, object Response, UseSelection Proof)> Choose(Frame f, FxResolutionQuery q, CancellationToken t)
    {
        Allow(f.Actor, "resolve");
        Require(!string.IsNullOrWhiteSpace(q.BaseCurrency) && !string.IsNullOrWhiteSpace(q.QuoteCurrency), "INVALID_CURRENCY");
        Require(q.BusinessDate != default, "BUSINESS_DATE_REQUIRED");
        var p = await Policy(f, q.PolicyId, q.BusinessDate, t);
        Require(p.Currencies.Contains(q.BaseCurrency) && p.Currencies.Contains(q.QuoteCurrency), "INVALID_CURRENCY");
        Require(p.RateType == q.RateType && p.Purposes.Contains(q.Purpose), "PURPOSE_UNSUPPORTED");
        Require(q.Path == "DIRECT", "UNSUPPORTED_RATE_PATH");
        var observedAt = DateTimeOffset.UtcNow;
        var resolutionId = Guid.NewGuid();
        var policyRef = Reference(p.Id, p.Revision, "FX_POLICY", p);
        if (q.BaseCurrency == q.QuoteCurrency) return (resolutionId, new
        {
            kind = "IDENTITY",
            rateValue = "1.000000000000",
            resolutionId,
            policyId = p.Id,
            q.BaseCurrency,
            q.QuoteCurrency,
            q.Purpose,
            q.BusinessDate,
            observedAt,
            isExecutionPermit = false
        }, new(q, policyRef, null, null, null, null, "1.000000000000", null));
        Require(q.BaseCurrency == p.BaseCurrency, "UNSUPPORTED_RATE_PATH");
        var roots = await f.Store.Series().Where(r => r.BaseCurrency == q.BaseCurrency && r.QuoteCurrency == q.QuoteCurrency
            && r.RateType == q.RateType).ToArrayAsync(t);
        var candidates = new List<Candidate>();
        bool suspended = false, stale = false;
        foreach (var r in roots)
        {
            var provider = Array.IndexOf(p.Providers, r.SourceProviderKey);
            if (provider < 0) continue;
            var w = await WorkflowFor(f, r.Id, t);
            var segment = w.Timeline?.Segments.SingleOrDefault(s => s.From <= q.BusinessDate
                && (s.ToExclusive == null || q.BusinessDate < s.ToExclusive));
            if (segment == null) continue;
            var v = await f.Store.Latest<FxVersion>(r.Id, "RATE", segment.VersionId, t) ?? throw Error("SOURCE_UNPROVEN", 503);
            var content = v.Content;
            if (v.PolicyId != p.Id || !content.AllowedUses.Contains(q.Purpose) || content.RateDate > q.BusinessDate
                || (p.DateRule == "EXACT_DATE" && content.RateDate != q.BusinessDate)) continue;
            if (w.Control.State != "ENABLED") { suspended = true; continue; }
            if (q.BusinessDate.DayNumber - content.RateDate.DayNumber > p.MaxAgeDays) { stale = true; continue; }
            await Source(f, p.Id, r.SourceProviderKey, r.QuoteCurrency, content, t);
            _ = await Evidence(f, p.Id, segment.ProfessionalBasisIds, t);
            candidates.Add(new(p.Priorities[provider], v, segment, w.Control, w.Timeline!));
        }
        if (candidates.Count == 0) throw Error(stale ? "STALE_RATE" : suspended ? "RATE_SUSPENDED" : "MISSING_RATE");
        var priority = candidates.Min(c => c.Priority);
        var best = candidates.Where(c => c.Priority == priority).ToArray();
        var date = best.Max(c => c.Version.Content.RateDate);
        var matches = best.Where(c => c.Version.Content.RateDate == date).ToArray();
        Require(matches.Length == 1, "AMBIGUOUS_RATE", 409);
        var match = matches.Single();
        return (resolutionId, new
        {
            kind = "EXACT_RATE",
            resolutionId,
            rateValue = match.Version.Content.Rate,
            policyId = p.Id,
            q.Purpose,
            q.BusinessDate,
            q.BaseCurrency,
            q.QuoteCurrency,
            age = q.BusinessDate.DayNumber - date.DayNumber,
            selectedVersionId = match.Version.Id,
            match.Segment.ReleaseId,
            controlId = match.Control.Id,
            direction = "BASE_PER_ONE_QUOTE",
            observedAt,
            isExecutionPermit = false
        }, new(q, policyRef, Reference(match.Version.Id, match.Version.Sequence, "RATE_VERSION", match.Version),
            Reference(match.Timeline.Id, match.Timeline.Revision, "RATE_TIMELINE", match.Timeline),
            Reference(match.Control.Id, match.Control.Revision, "RATE_CONTROL", match.Control),
            match.Segment.ReleaseId, match.Version.Content.Rate, match.Version.Content.SourceObservationRef));
    }
}
