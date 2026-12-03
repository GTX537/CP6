using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class RfqRevisionOwner
{
    private static void Reason(string value) =>
        Require(!string.IsNullOrWhiteSpace(value) && value.Length <= 1000, "RFQ_INVALID_INPUT", 400);

    private async Task<SourceRow> Pin(Access a, RfqSite site, string kind, string key, string? version,
        ICollection<RfqSourceOriginal> sources, CancellationToken ct)
    {
        var row = await Source(a, site, Key(kind), Key(key), version, ct);
        sources.Add(new(kind, key, row.Version));
        return row;
    }

    private Task<SourceRow> Pin(Access a, RfqSite site, RfqRef reference, ICollection<RfqSourceOriginal> sources, CancellationToken ct)
    {
        reference.Checked();
        return Pin(a, site, reference.Owner, reference.Id, reference.Version, sources, ct);
    }

    private static IEnumerable<RfqRef> Evidence<T>(T value)
    {
        return Visit(JsonSerializer.SerializeToElement(value, RfqCommercialWire.Json));
        static IEnumerable<RfqRef> Visit(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("owner", out var owner) && node.TryGetProperty("id", out var id)
                    && node.TryGetProperty("version", out var version))
                    yield return new(owner.GetString()!, id.GetString()!, version.GetString()!);
                else foreach (var field in node.EnumerateObject())
                    foreach (var item in Visit(field.Value)) yield return item;
            }
            else if (node.ValueKind == JsonValueKind.Array)
                foreach (var child in node.EnumerateArray())
                    foreach (var item in Visit(child)) yield return item;
        }
    }

    private async Task<(RfqDraft Draft, List<RfqSourceOriginal> Sources)> InspectDraft(Access a, RfqSite site,
        RfqDraft draft, RfqDraft? prior, CancellationToken ct)
    {
        Require(draft.Purpose is "MARKET" or "PROCUREMENT" && draft.SiteKey == site.Site && draft.Lines.Length <= 200 &&
            draft.Suppliers.Length <= 50 && draft.AttachmentRefs.Length <= 20 && draft.Title?.Length is not > 200
            && draft.Notes?.Length is not > 2000, "RFQ_INVALID_INPUT", 400);
        var sources = new List<RfqSourceOriginal>();
        if (draft.BuyerKey != a.Actor.UserId.ToString("D")) await Pin(a, site, "BUYER", draft.BuyerKey, null, sources, ct);
        foreach (var supplier in draft.Suppliers)
        {
            await Pin(a, site, "SUPPLIER", supplier.SupplierKey, null, sources, ct);
            Require(supplier.Channel is "MANUAL" or "ADAPTER", "RFQ_INVALID_INPUT", 400);
            await Pin(a, site, "RECIPIENT", supplier.RecipientKey, null, sources, ct);
        }
        Require(draft.Suppliers.DistinctBy(s => s.SupplierKey, StringComparer.Ordinal).Count() == draft.Suppliers.Length, "RFQ_INVALID_INPUT", 400);
        var lines = new List<RfqLineInput>();
        foreach (var l in draft.Lines)
        {
            var old = prior?.Lines.SingleOrDefault(row => row.LineId == l.LineId);
            Require(l.SourceLinks.Length <= 50 && (l.LineId == null || old != null), "RFQ_SOURCE_INVALID");
            if (l.RequestedQty != null) Require(decimal.Parse(DecimalText(l.RequestedQty, 19, 6), CultureInfo.InvariantCulture) > 0);
            if (l.ItemKey != null) await Pin(a, site, "ITEM", l.ItemKey, null, sources, ct);
            if (l.DestinationKey != null) await Pin(a, site, "DESTINATION", l.DestinationKey, null, sources, ct);
            if (l.RequestUom != null) Key(l.RequestUom);
            if (l.TechnicalBasis is { } technical) Require(technical.ItemKey == l.ItemKey && technical.SiteKey == site.Site, "RFQ_TECHNICAL_BLOCKED");
            var links = new List<RfqSourceLink>();
            foreach (var link in l.SourceLinks)
            {
                var mapped = await Pin(a, site, link.ObservationRef, sources, ct);
                Require(mapped.Provider == "PR_OBSERVATION" && link.Responsibility.SourceType == "PR", "RFQ_SOURCE_INVALID");
                Require(link.LinkId == null || old?.SourceLinks.Any(s => s.LinkId == link.LinkId) == true, "RFQ_SOURCE_INVALID");
                var source = RfqSourceObservation.Read(mapped.Body);
                var actual = await pr.RfqLeaf(db.Database.CurrentTransaction!.GetDbTransaction(), source.PrId, source.GrantId, source.PrRevision, false, null, ct);
                a.Pin(actual.Expires);
                Require(source.Responsibility == link.Responsibility && link.SourceBusinessVersion == source.PrRevision.ToString(CultureInfo.InvariantCulture)
                    && actual.Legal == site.Legal && actual.Site == site.Site && actual.Item == l.ItemKey && actual.Share.UomCode == link.UomCode
                    && actual.Share.Quantity == DecimalText(link.Quantity, 19, 6), "RFQ_SOURCE_INVALID");
                links.Add(link with { LinkId = link.LinkId ?? Guid.NewGuid().ToString("D") });
            }
            lines.Add(l with { LineId = l.LineId ?? Guid.NewGuid().ToString("D"), SourceLinks = links.ToArray() });
        }
        Require(lines.DistinctBy(l => l.LineId).Count() == lines.Count, "RFQ_INVALID_INPUT", 400);
        var allLinks = lines.SelectMany(l => l.SourceLinks).ToArray();
        Require(allLinks.DistinctBy(l => l.LinkId).Count() == allLinks.Length, "RFQ_SOURCE_INVALID");
        foreach (var reference in Evidence(draft).Distinct()) await Pin(a, site, reference, sources, ct);
        return (draft with { Lines = lines.ToArray() }, sources);
    }

    private async Task<Result> NewDraft(Access a, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqDraft>(raw);
        var site = a.Site(input.SiteKey);
        var (draft, sources) = await InspectDraft(a, site, input, null, ct);
        var root = Guid.NewGuid();
        string number;
        try { number = await new CP6.Core.Services.Pub.SeqService(db).NextAsync("RFQ", clock.GetLocalNow().DateTime); }
        catch (InvalidOperationException e) when (e.Message is "E-PUB-051" or "NUMBER_ALLOCATION_OWNER_REQUIRED" or "RULE_INVALID")
        { throw Error("RFQ_NUMBER_POLICY_REQUIRED", 422); }
        Require(!await db.Rfqs.AsNoTracking().AnyAsync(r => r.RfqNo == number, ct), "RFQ_NUMBER_CONFLICT", 409);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.rfqs(tenant_id,id,number,creator,legal,site,department,purpose)
            VALUES({Tenant},{root},{number},{a.Actor.UserId},{site.Legal},{site.Site},{a.Actor.DeptId},{draft.Purpose})
            """, ct);
        var doc = await Save(a, root, "RFQ_REVISION", root, null, draft, sources, raw, [], ct);
        return new(doc, "RFQ_DRAFT_CREATED", 201, site);
    }

    private async Task<Result> Revise(Access a, Guid root, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqNewRevision>(raw); Reason(input.Reason);
        var prior = await Readable(a, Id(input.PredecessorRevisionId), "RFQ_REVISION", ct);
        Require(prior.Root == root, "RFQ_VERSION_CONFLICT", 409);
        Cas(prior, input.ExpectedRfqVersion);
        var source = Parse<RfqContent<RfqDraft>>(prior.Content);
        var doc = await Save(a, root, prior.Kind, prior.Family, prior, source.Data, source.Sources, raw, [], ct);
        return new(doc, "RFQ_REVISION_CREATED", 201, a.Site(doc.Site));
    }

    private async Task<RfqQuoteInput> InspectQuote(Access a, RfqSite site, RfqDoc revision, RfqQuoteInput input,
        IReadOnlySet<string> inherited, List<RfqSourceOriginal> sources, CancellationToken ct)
    {
        var draft = Data<RfqDraft>(revision);
        await RequireState(revision, "ISSUED", ct);
        Require(Id(input.RfqRevisionId) == revision.Id && draft.Suppliers.Any(s => s.SupplierKey == input.SupplierKey),
            "RFQ_SUPPLIER_INELIGIBLE");
        Require(input.Channel is "EMAIL" or "PAPER" or "PORTAL" or "OTHER" && input.EvidenceRefs.Length <= 20 &&
            input.Lines.Length <= 200 && input.SupplierQuoteNo?.Length is not > 80 && input.Notes?.Length is not > 2000,
            "RFQ_INVALID_INPUT", 400);
        if (input.SupplierQuoteNo != null) Key(input.SupplierQuoteNo);
        await Pin(a, site, "SUPPLIER", input.SupplierKey, null, sources, ct);
        var lines = new List<RfqQuoteLine>();
        foreach (var line in input.Lines)
        {
            Require(draft.Lines.Any(l => l.LineId == line.RfqLineId) && (line.QuoteLineId == null || inherited.Contains(line.QuoteLineId))
                && line.Bid is "QUOTED" or "NO_BID" or "NOT_PROVIDED", "RFQ_INVALID_INPUT", 400);
            if (line.OfferedQty != null) DecimalText(line.OfferedQty, 19, 6);
            if (line.Terms is { } terms)
            {
                Require(line.Bid == "QUOTED" && terms.Tiers.Length <= 20 && terms.Charges.Length <= 20 &&
                    terms.Delivery.LeadDays is not (< 0 or > 3650), "RFQ_INVALID_INPUT", 400);
                RfqCommercialBasis.CheckKnownTerms(terms);
                if (terms.CurrencyCode != null) await Pin(a, site, "CURRENCY", terms.CurrencyCode, null, sources, ct);
                foreach (var currency in terms.Charges.Select(c => c.CurrencyCode).OfType<string>().Distinct())
                    await Pin(a, site, "CURRENCY", currency, null, sources, ct);
                Canonical(terms);
            }
            lines.Add(line with { QuoteLineId = line.QuoteLineId ?? Guid.NewGuid().ToString("D") });
        }
        Require(lines.DistinctBy(l => l.RfqLineId).Count() == lines.Count && lines.DistinctBy(l => l.QuoteLineId).Count() == lines.Count,
            "RFQ_INVALID_INPUT", 400);
        foreach (var reference in Evidence(input).Distinct()) await Pin(a, site, reference, sources, ct);
        return input with { Lines = lines.ToArray() };
    }

    private async Task<Result> Quote(Access a, Guid root, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqQuoteInput>(raw);
        var revision = await Readable(a, Id(input.RfqRevisionId), "RFQ_REVISION", ct);
        if (revision.Root != root) throw Missing();
        var site = a.Site(revision.Site);
        var sources = new List<RfqSourceOriginal>();
        var quote = await InspectQuote(a, site, revision, input, new HashSet<string>(), sources, ct);
        var doc = await Save(a, root, "QUOTE_VERSION", Guid.NewGuid(), null, quote, sources, raw, [revision.Id], ct);
        return new(doc, "QUOTE_DRAFT_CREATED", 201, site);
    }

    private sealed record IdentityRow(Guid Family);
    private async Task<Result> Record(Access a, RfqDoc doc, byte[] raw, CancellationToken ct)
    {
        Cas(doc, Parse<RfqMutation>(raw).ExpectedVersion);
        var quote = Data<RfqQuoteInput>(doc);
        var site = a.Site(doc.Site);
        Require(quote.SupplierQuoteNo != null || quote.ReplacementVoucherRef != null, "RFQ_QUOTE_IDENTITY_REQUIRED");
        Require(quote.EvidenceRefs.Length > 0, "RFQ_TERMS_INCOMPLETE");
        var supplier = Parse<RfqMapping>((await Source(a, site, "SUPPLIER", quote.SupplierKey,
            Parse<RfqContent<RfqQuoteInput>>(doc.Content).Sources.Single(s => s.Kind == "SUPPLIER" && s.Key == quote.SupplierKey).Version, ct)).Body);
        var type = quote.SupplierQuoteNo != null ? "SUPPLIER_QUOTE_NO" : "REPLACEMENT_VOUCHER";
        var owner = quote.SupplierQuoteNo != null ? "" : quote.ReplacementVoucherRef!.Owner;
        var key = quote.SupplierQuoteNo ?? quote.ReplacementVoucherRef!.Id;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.quote_families VALUES({Tenant},{doc.Root},{supplier.Id},{type},{owner},{key},{doc.Family})
            ON CONFLICT DO NOTHING
            """, ct);
        var original = await db.Database.SqlQuery<IdentityRow>($"""
            SELECT family AS "Family" FROM cp6_rfq_v1.quote_families WHERE tenant_id={Tenant} AND rfq_id={doc.Root}
                AND supplier_id={supplier.Id} AND external_kind={type} AND external_owner={owner} AND external_id={key}
            """).SingleOrDefaultAsync(ct);
        Require(original?.Family == doc.Family, original == null ? "RFQ_QUOTE_IDENTITY_IMMUTABLE" : "RFQ_QUOTE_IDENTITY_CONFLICT", 409);
        doc = await SaveState(doc, "RECORDED", [], new { supplierQuoteNo = quote.SupplierQuoteNo, replacementVoucherRef = quote.ReplacementVoucherRef }, ct);
        return new(doc, "QUOTE_RECORDED", 200, site);
    }

    private async Task<Result> SucceedQuote(Access a, RfqDoc prior, byte[] raw, CancellationToken ct)
    {
        var change = Parse<RfqQuoteSuccessor>(raw);
        Reason(change.Reason); Cas(prior, change.ExpectedVersion);
        await RequireState(prior, "RECORDED", ct);
        var data = Data<RfqQuoteInput>(prior);
        var revision = await Readable(a, Id(change.RespondsToRevisionId ?? data.RfqRevisionId), "RFQ_REVISION", ct);
        if (prior.Root != revision.Root) throw Missing();
        var lines = data.Lines;
        if (change.RespondsToRevisionId != null && revision.Id != Id(data.RfqRevisionId))
            lines = Data<RfqDraft>(revision).Lines.Select(l => new RfqQuoteLine(null, l.LineId!, "NOT_PROVIDED", null, null, null, null)).ToArray();
        var copy = data with { Lines = lines, RfqRevisionId = revision.Id.ToString("D"), EvidenceRefs = change.NewEvidenceRefs };
        var site = a.Site(prior.Site);
        var sources = new List<RfqSourceOriginal>();
        copy = await InspectQuote(a, site, revision, copy, lines.Select(l => l.QuoteLineId).OfType<string>().ToHashSet(), sources, ct);
        var doc = await Save(a, prior.Root, prior.Kind, prior.Family, prior, copy, sources, raw, [revision.Id], ct);
        return new(doc, "QUOTE_SUCCESSOR_CREATED", 201, site);
    }

    private async Task<Result> Edit(Access a, RfqDoc doc, byte[] raw, CancellationToken ct)
    {
        Require((await States(doc.Id, ct)).Length == 0, "RFQ_STATE_CONFLICT", 409);
        var patch = JsonNode.Parse(raw) as JsonObject ?? throw Error("RFQ_INVALID_INPUT", 400);
        if (patch["expectedVersion"] is not JsonValue tokenValue || !tokenValue.TryGetValue<string>(out var expected))
            throw Error("RFQ_INVALID_INPUT", 400);
        Cas(doc, expected); patch.Remove("expectedVersion");
        var payload = Parse<RfqContent<JsonElement>>(doc.Content);
        var data = JsonNode.Parse(payload.Data.GetRawText())!.AsObject();
        foreach (var field in patch)
        {
            Require(data.ContainsKey(field.Key) && field.Key is not ("siteKey" or "purpose" or "supplierKey" or "rfqRevisionId"),
                "RFQ_INVALID_INPUT", 400);
            data[field.Key] = field.Value?.DeepClone();
        }
        var next = JsonSerializer.SerializeToUtf8Bytes(data);
        var site = a.Site(doc.Site);
        List<RfqSourceOriginal> sources = [];
        byte[] content;
        if (doc.Kind == "RFQ_REVISION")
        {
            var updated = await InspectDraft(a, site, Parse<RfqDraft>(next), Data<RfqDraft>(doc), ct);
            content = Canonical(new RfqContent<RfqDraft>(updated.Draft, updated.Sources.Distinct().ToArray()));
        }
        else
        {
            var original = Data<RfqQuoteInput>(doc);
            var revision = await Readable(a, Id(original.RfqRevisionId), "RFQ_REVISION", ct);
            var updated = await InspectQuote(a, site, revision, Parse<RfqQuoteInput>(next), original.Lines.Select(l => l.QuoteLineId!).ToHashSet(), sources, ct);
            if (doc.Predecessor.HasValue) Require(updated.SupplierQuoteNo == original.SupplierQuoteNo &&
                (updated.SupplierQuoteNo != null || (updated.ReplacementVoucherRef?.Owner, updated.ReplacementVoucherRef?.Id) ==
                (original.ReplacementVoucherRef?.Owner, original.ReplacementVoucherRef?.Id)), "RFQ_QUOTE_IDENTITY_IMMUTABLE", 409);
            content = Canonical(new RfqContent<RfqQuoteInput>(updated, sources.Distinct().ToArray()));
        }
        var token = Token();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.edits(tenant_id,record_id,position,token,raw_body,content)
            SELECT {Tenant},{doc.Id},coalesce(max(position),0)+1,{token},{raw},{content}
            FROM cp6_rfq_v1.edits WHERE tenant_id={Tenant} AND record_id={doc.Id}
            """, ct);
        return new(doc with { Content = content, Hash = Hash(content), Token = token }, doc.Kind == "RFQ_REVISION" ? "RFQ_DRAFT_SAVED" : "QUOTE_DRAFT_SAVED", 200, site);
    }
}
