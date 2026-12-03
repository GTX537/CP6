using System.Globalization;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class RfqRevisionOwner
{
    private sealed record IssueBinding(long Revision, Guid Document, Guid Line, string[] Grants);
    private sealed record ScopeLine(string Atom, string Epoch, Guid Line, string[] Grants);
    private sealed record Change(ScopeLine Next, long Revision, Guid Document, Guid OldLine, string[] OldGrants);

    private async Task<ScopeLine[]> IssueLines(Access access, RfqDoc revision, CancellationToken ct)
    {
        var site = access.Site(revision.Site);
        var rows = new List<ScopeLine>();
        foreach (var line in Data<RfqDraft>(revision).Lines)
        {
            var id = Id(line.LineId!);
            if (line.SourceLinks.Length == 0 && revision.Purpose == "MARKET")
                rows.Add(new("MARKET/" + revision.Root.ToString("D") + "/" + id.ToString("D"), "1", id, []));
            foreach (var entry in line.SourceLinks)
            {
                var reference = entry.ObservationRef;
                var row = await Source(access, site, reference.Owner, reference.Id, reference.Version, ct);
                Require(row.Provider == "PR_OBSERVATION", "RFQ_SOURCE_INVALID");
                var observation = RfqSourceObservation.Read(row.Body);
                rows.Add(new(Key(observation.ScopeAtomKey), Key(observation.Epoch), id, [observation.GrantId.ToString("D")]));
            }
        }
        var result = new List<ScopeLine>();
        foreach (var atom in rows.GroupBy(r => (r.Atom, r.Epoch)))
        {
            Require(atom.Select(x => x.Line).Distinct().Count() == 1, "RFQ_SCOPE_CONFLICT", 409);
            var grants = atom.SelectMany(x => x.Grants).Order(StringComparer.Ordinal).ToArray();
            Require(grants.Distinct().Count() == grants.Length, "RFQ_SHARE_CONFLICT");
            result.Add(new(atom.Key.Atom, atom.Key.Epoch, atom.First().Line, grants));
        }
        return result.OrderBy(x => x.Atom, StringComparer.Ordinal).ThenBy(x => x.Epoch, StringComparer.Ordinal).ToArray();
    }

    private Task<IssueBinding?> ActiveIssue(RfqSite site, string atom, string epoch, CancellationToken ct) =>
        db.Database.SqlQuery<IssueBinding>($"""
            SELECT revision AS "Revision",document AS "Document",line_id AS "Line",grants AS "Grants"
            FROM cp6_rfq_v1.issue_bindings WHERE tenant_id={Tenant} AND legal={site.Legal} AND site={site.Site}
              AND scope_atom={atom} AND epoch={epoch} ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    private async Task VerifyReplacement(Access a, RfqDoc doc, RfqReplacement? replacement, List<Change> overlaps,
        DateTimeOffset at, List<RfqSourceOriginal> sources, CancellationToken ct)
    {
        if (overlaps.Count == 0)
        {
            Require(replacement == null, "RFQ_SCOPE_CONFLICT", 409);
            return;
        }
        var r = replacement ?? throw Error("RFQ_SCOPE_CONFLICT", 409);
        Reason(r.Reason);
        var prior = await Readable(a, Id(r.PredecessorRef.Id), doc.Kind, ct);
        Require(r.PredecessorRef.Owner == "RFQ" && r.PredecessorRef.Version == prior.Revision.ToString(CultureInfo.InvariantCulture) &&
            doc.Predecessor == prior.Id && overlaps.All(x => x.Document == prior.Id) && r.EffectiveAt <= at &&
            r.ScopeAtomKeys.Length == overlaps.Select(x => x.Next.Atom).Distinct().Count() &&
            r.ScopeAtomKeys.ToHashSet().SetEquals(overlaps.Select(x => x.Next.Atom)) && r.ExpectedBindings.Length == overlaps.Count &&
            overlaps.All(x => r.ExpectedBindings.Count(e => e.ScopeAtomKey == x.Next.Atom && e.Epoch == x.Next.Epoch &&
                e.Revision == x.Revision.ToString(CultureInfo.InvariantCulture)) == 1), "RFQ_SCOPE_CONFLICT", 409);
        var routes = overlaps.GroupBy(x => (x.OldLine, x.Next.Line)).ToArray();
        Require(r.OldToNew.Length == routes.Length, "RFQ_SCOPE_CONFLICT", 409);
        foreach (var route in routes)
        {
            var matched = r.OldToNew.Where(x => Id(x.OldLineId) == route.Key.OldLine && Id(x.NewLineId) == route.Key.Line).ToArray();
            var grants = route.SelectMany(x => x.Next.Grants).ToHashSet();
            Require(matched is [var move] && move.SourceShareGrantIds.Length == grants.Count &&
                grants.SetEquals(move.SourceShareGrantIds) &&
                route.All(x => x.OldGrants.ToHashSet().SetEquals(x.Next.Grants)), "RFQ_SCOPE_CONFLICT", 409);
        }
        await Pin(a, a.Site(doc.Site), r.PolicyRef, sources, ct);
    }

    private async Task BindIssue(Access a, RfqDoc doc, RfqIssue input, List<RfqSourceOriginal> sources, CancellationToken ct)
    {
        var site = a.Site(doc.Site);
        var lines = await IssueLines(a, doc, ct);
        var overlaps = new List<Change>();
        foreach (var line in lines)
            if (await ActiveIssue(site, line.Atom, line.Epoch, ct) is { } prev)
                overlaps.Add(new(line, prev.Revision, prev.Document, prev.Line, prev.Grants));
        await VerifyReplacement(a, doc, input.Replacement, overlaps, input.EffectiveAt, sources, ct);
        if (input.Replacement is { } r) Require(r.EffectiveAt == input.EffectiveAt, "RFQ_SCOPE_CONFLICT", 409);
        foreach (var line in lines)
        {
            var position = (overlaps.Find(x => x.Next == line)?.Revision ?? 0) + 1;
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.issue_bindings VALUES({Tenant},{site.Legal},{site.Site},{line.Atom},{line.Epoch},
                    {position},{doc.Id},{line.Line},{line.Grants}) ON CONFLICT DO NOTHING
                """, ct);
            Require(inserted == 1, "RFQ_SCOPE_CONFLICT", 409);
        }
    }

    private async Task IssueCurrent(RfqSite site, Guid revision, Guid line, string atom, string epoch, CancellationToken ct)
    {
        var binding = await ActiveIssue(site, atom, epoch, ct);
        Require(binding?.Document == revision && binding.Line == line, "RFQ_SCOPE_CONFLICT", 409);
    }

    private async Task QuoteCurrent(Access a, RfqDoc quote, Guid line, DateTimeOffset at, CancellationToken ct)
    {
        await RequireState(quote, "RECORDED", ct);
        foreach (var state in (await States(quote.Id, ct)).Where(s => s.State.StartsWith("WITHDRAWN/", StringComparison.Ordinal)))
        {
            var cut = Parse<RfqContent<RfqQuoteWithdrawal>>(state.Body).Data;
            if (cut.QuoteLineIds.Select(Id).Contains(line))
            {
                Require(cut.EffectiveAt > at, "RFQ_QUOTE_WITHDRAWN");
                a.Pin(cut.EffectiveAt);
            }
        }
    }

    private async Task<Result> WithdrawQuote(Access a, RfqDoc doc, byte[] raw, CancellationToken ct)
    {
        var cut = Parse<RfqQuoteWithdrawal>(raw);
        Cas(doc, cut.ExpectedVersion);
        Reason(cut.Reason);
        await RequireState(doc, "RECORDED", ct);
        var quote = Data<RfqQuoteInput>(doc);
        var ids = cut.QuoteLineIds.Select(Id).ToHashSet();
        Require(ids.Count > 0 && ids.Count == cut.QuoteLineIds.Length && ids.IsSubsetOf(quote.Lines.Select(l => Id(l.QuoteLineId!))),
            "RFQ_SCOPE_CONFLICT", 409);
        var sources = new List<RfqSourceOriginal>();
        var original = await Pin(a, a.Site(doc.Site), cut.SupplierEvidenceRef, sources, ct);
        Require(original.Provider == "WITHDRAWAL", "RFQ_SUPPLIER_EVIDENCE_REQUIRED");
        var proof = Parse<RfqWithdrawalProof>(original.Body);
        Require(proof.SupplierKey == quote.SupplierKey && proof.QuoteVersionId == doc.Id && proof.EffectiveAt == cut.EffectiveAt &&
            ids.SetEquals(proof.QuoteLineIds), "RFQ_SUPPLIER_EVIDENCE_REQUIRED");
        var state = "WITHDRAWN/" + Hash(Canonical(cut.SupplierEvidenceRef));
        doc = await SaveState(doc, state, sources.ToArray(), cut, ct);
        return new(doc, "QUOTE_WITHDRAWAL_RECORDED", 200, a.Site(doc.Site));
    }
}
