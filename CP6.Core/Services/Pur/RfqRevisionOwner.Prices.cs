using System.Globalization;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class RfqRevisionOwner
{
    private sealed record Publication(DateTimeOffset EffectiveAt, RfqDecisionProof Proof, Guid[] Superseded);
    private sealed record PriceStop(DateTimeOffset EffectiveAt, string Reason, Guid? Successor);
    private sealed record PriceSummary(Guid Id, Guid FamilyId, string BusinessVersion, string SupplierKey, string ItemKey,
        string SiteKey, string Status, string CurrencyCode, string SourceKind, DateTimeOffset UpdatedAt);

    private static string PriceStatus(StateRow[] states, DateTimeOffset at)
    {
        foreach (var state in states.Reverse())
        {
            if (state.State == "STOPPED" && Parse<RfqContent<PriceStop>>(state.Body).Data.EffectiveAt <= at) return "STOPPED";
            if (state.State == "PUBLISHED" && Parse<RfqContent<Publication>>(state.Body).Data.EffectiveAt <= at) return "PUBLISHED";
        }
        return "DRAFT";
    }

    private async Task<Result> SucceedPrice(Access access, RfqDoc prior, byte[] raw, CancellationToken ct)
    {
        var change = Parse<RfqReasonMutation>(raw);
        Reason(change.Reason); Cas(prior, change.ExpectedVersion);
        await RequireState(prior, "PUBLISHED", ct);
        var body = Data<RfqPriceBody>(prior) with { Reason = change.Reason };
        var next = await Save(access, prior.Root, prior.Kind, prior.Family, prior, body, [], raw, [body.DecisionId, body.Source.QuoteVersionId], ct);
        return new(next, "PRICE_SUCCESSOR_CREATED", 201, access.Site(prior.Site));
    }

    private async Task<Result> PublishPrice(Access access, RfqDoc doc, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqPublishPrice>(raw);
        Cas(doc, input.ExpectedVersion);
        Require((await States(doc.Id, ct)).Length == 0, "RFQ_STATE_CONFLICT", 409);
        var price = Data<RfqPriceBody>(doc);
        var site = access.Site(doc.Site);
        var selection = await Readable(access, price.DecisionId, "SELECTION", ct);
        await SelectionCurrent(access, site, selection, [price.Source], ct, requireFree: false);
        RfqCommercialBasis.Evaluate(price.Source, clock.GetUtcNow());
        var (proof, originals) = await ApprovalProof(access, doc, "PRICE_PUBLISH", ct);
        if (input.ApprovalIntentId != null) Require(Id(input.ApprovalIntentId) == Id(proof.EvidenceRef.Id), "RFQ_APPROVAL_SUBJECT_MISMATCH", 409);
        if (proof.Decision == "REJECTED")
            return new(await SaveState(doc, "REJECTED", originals, new { proof }, ct), "PRICE_REJECTED", 422, site, RejectionCode: "RFQ_APPROVAL_REJECTED");
        var row = price.Source;
        await Lock("price/" + Hash(Canonical(new { site.Legal, site.Site, row.Group.SupplierKey, row.ItemKey, row.Group.SettlementCurrency })), ct);
        var now = clock.GetUtcNow();
        var previous = new List<RfqDoc>();
        foreach (var candidate in await Docs().Where(x => x.Kind == "PRICE_DRAFT" && x.Site == doc.Site && x.Legal == doc.Legal && x.Id != doc.Id).ToArrayAsync(ct))
        {
            var old = Data<RfqPriceBody>(candidate).Source;
            if (old.Group.SupplierKey != row.Group.SupplierKey || old.ItemKey != row.ItemKey ||
                old.Group.SettlementCurrency != row.Group.SettlementCurrency || old.TechnicalBasis != row.TechnicalBasis ||
                old.Terms.Validity.To <= row.Terms.Validity.From || row.Terms.Validity.To <= old.Terms.Validity.From) continue;
            if (PriceStatus(await States(candidate.Id, ct), now) == "PUBLISHED")
                previous.Add(await Readable(access, candidate.Id, candidate.Kind, ct));
        }
        var requested = input.SupersedePriceVersionIds.Select(Id).ToArray();
        Require(requested.Length == previous.Count && requested.ToHashSet().SetEquals(previous.Select(x => x.Id)),
            "RFQ_PRICE_OVERLAP", 409);
        var sources = originals.ToList();
        if (previous.Count > 0)
        {
            var manifest = input.ScopeManifestRef ?? throw Error("RFQ_PRICE_OVERLAP", 409);
            var fact = await Pin(access, site, manifest, sources, ct);
            Require(fact.Provider == "PRICE_SCOPE", "RFQ_PRICE_OVERLAP", 409);
            var scope = Parse<RfqPriceScope>(fact.Body);
            Require(scope.PriceVersionIds.Length == previous.Count && requested.ToHashSet().SetEquals(scope.PriceVersionIds) &&
                scope.SupplierKey == row.Group.SupplierKey && scope.ItemKey == row.ItemKey && scope.SiteKey == site.Site &&
                scope.CurrencyCode == row.Group.SettlementCurrency, "RFQ_PRICE_OVERLAP", 409);
            foreach (var prior in previous.OrderBy(d => d.Id))
                await SaveState(prior, "STOPPED", [new(manifest.Owner, manifest.Id, manifest.Version)], new PriceStop(now, "由明确列出的价格版本接续", doc.Id), ct);
        }
        else Require(input.ScopeManifestRef == null, "RFQ_PRICE_OVERLAP", 409);
        doc = await SaveState(doc, "PUBLISHED", sources.ToArray(), new Publication(now, proof, requested), ct);
        return new(doc, "PRICE_PUBLISHED", 200, site);
    }

    private async Task<Result> StopPrice(Access access, RfqDoc doc, byte[] raw, CancellationToken ct)
    {
        var stop = Parse<RfqStopPrice>(raw);
        Reason(stop.Reason); Cas(doc, stop.ExpectedVersion);
        Require(stop.SiteKeys is [var site] && site == doc.Site, "RFQ_SCOPE_CONFLICT", 409);
        await RequireState(doc, "PUBLISHED", ct);
        doc = await SaveState(doc, "STOPPED", [], new PriceStop(stop.EffectiveAt, stop.Reason, null), ct);
        return new(doc, "PRICE_FUTURE_USE_STOPPED", 200, access.Site(doc.Site));
    }

    internal Task<object> SearchPrices(RfqPriceSearch input, CancellationToken ct) => Run<object>(false, async (a, t) =>
    {
        PageSize(input.Page, input.PageSize);
        if (!a.Fields.Fields["Commercial"].CanRead) throw Missing();
        Require(input.Status is "ALL" or "DRAFT" or "PUBLISHED" or "STOPPED" && input.Sort is "updatedDesc" or "supplierAsc", "RFQ_INVALID_INPUT", 400);
        var sites = a.Sites.Select(s => s.Site).ToArray();
        var docs = await ReadableList(a, Docs().Where(d => d.Kind == "PRICE_DRAFT" && sites.Contains(d.Site)), t);
        var now = input.AsOf ?? clock.GetUtcNow();
        var rows = new List<PriceSummary>();
        foreach (var doc in docs)
        {
            var price = Data<RfqPriceBody>(doc);
            var source = price.Source;
            if (input.SupplierKey != null && input.SupplierKey != source.Group.SupplierKey || input.ItemKey != null && input.ItemKey != source.ItemKey ||
                input.SiteKey != null && input.SiteKey != doc.Site) continue;
            var status = PriceStatus(await States(doc.Id, t), now);
            if (input.Status == "ALL" || input.Status == status)
                rows.Add(new(doc.Id, doc.Family, doc.Revision.ToString(CultureInfo.InvariantCulture), source.Group.SupplierKey, source.ItemKey,
                    doc.Site, status, source.Group.SettlementCurrency, price.SourceKind, doc.UpdatedAt));
        }
        var ordered = input.Sort == "supplierAsc" ? rows.OrderBy(x => x.SupplierKey, StringComparer.Ordinal) : rows.OrderByDescending(x => x.UpdatedAt);
        return new { items = ordered.ThenBy(x => x.Id).Skip((input.Page - 1) * input.PageSize).Take(input.PageSize), total = rows.Count, input.Page, input.PageSize, asOf = now };
    }, ct);
}
