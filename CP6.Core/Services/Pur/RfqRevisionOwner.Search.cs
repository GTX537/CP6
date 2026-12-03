using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

internal sealed record RfqSearch(int Page, int PageSize, string? Keyword, string Lifecycle, string? SiteKey, string? BuyerKey,
    string? SupplierKey, string? ItemKey, string? SourceId, DateTimeOffset? DeadlineFrom, DateTimeOffset? DeadlineTo, string Sort);
internal sealed record RfqRootSummary(Guid Id, string RfqNo, string? Title, string Purpose, string SiteKey, string BuyerKey,
    string Lifecycle, Guid? CurrentRevisionId, int QuoteCount, int PendingGroupCount, DateTimeOffset UpdatedAt);

public sealed partial class RfqRevisionOwner
{
    private static void PageSize(int page, int size) => Require(page is >= 1 and <= 1000 && size is 20 or 50 or 100, "RFQ_INVALID_INPUT", 400);

    private async Task<List<RfqDoc>> ReadableList(Access a, IQueryable<RfqDoc> query, CancellationToken ct)
    {
        var result = new List<RfqDoc>();
        var ids = await query.OrderBy(d => d.Number).ThenBy(d => d.Kind).ThenByDescending(d => d.Revision).ThenBy(d => d.Id)
            .Select(d => new { d.Id, d.Kind }).ToArrayAsync(ct);
        foreach (var id in ids)
        {
            try { result.Add(await Readable(a, id.Id, id.Kind, ct)); }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { }
        }
        return result;
    }

    private async Task<RfqRootSummary> Summarize(IGrouping<Guid, RfqDoc> family, CancellationToken ct)
    {
        var revisions = family.Where(d => d.Kind == "RFQ_REVISION").OrderByDescending(d => d.Revision).ToArray();
        var document = revisions.First();
        var input = Data<RfqDraft>(document);
        var ids = revisions.Select(v => v.Id).ToArray();
        var activeIds = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT b.document AS "Value" FROM cp6_rfq_v1.issue_bindings b
            WHERE b.tenant_id={Tenant} AND b.document=ANY({ids}) AND NOT EXISTS(
                SELECT FROM cp6_rfq_v1.issue_bindings n WHERE (n.tenant_id,n.legal,n.site,n.scope_atom,n.epoch)=
                    (b.tenant_id,b.legal,b.site,b.scope_atom,b.epoch) AND n.revision>b.revision)
            """).ToArrayAsync(ct);
        Guid? active = activeIds is [var only] ? only : null;
        return new(family.Key, document.Number, input.Title, document.Purpose, document.Site, input.BuyerKey, "OPEN", active,
            family.Where(d => d.Kind == "QUOTE_VERSION").Select(d => d.Family).Distinct().Count(), family.Count(d => d.Kind == "GROUP_CLAIM"),
            family.Max(d => d.UpdatedAt));
    }

    internal Task<object> Search(RfqSearch search, CancellationToken ct) => Run<object>(false, async (a, t) =>
    {
        PageSize(search.Page, search.PageSize);
        Require(search.Lifecycle is "OPEN" or "TERMINATED" or "ALL" && search.Sort is "updatedDesc" or "numberAsc" or "deadlineAsc",
            "RFQ_INVALID_INPUT", 400);
        Require(search.DeadlineFrom == null || search.DeadlineTo == null || search.DeadlineFrom <= search.DeadlineTo, "RFQ_INVALID_INPUT", 400);
        var sites = a.Sites.Select(s => s.Site).ToArray();
        var query = Docs().Where(d => sites.Contains(d.Site) && d.Kind != "FX_REFERENCE");
        if (search.SiteKey != null) query = query.Where(d => d.Site == search.SiteKey);
        var visible = await ReadableList(a, query, t);
        var list = new List<(RfqRootSummary Summary, DateTimeOffset? Deadline)>();
        foreach (var root in visible.GroupBy(d => d.Root))
        {
            var latest = root.Where(d => d.Kind == "RFQ_REVISION").MaxBy(d => d.Revision);
            if (latest == null) continue;
            var draft = Data<RfqDraft>(latest);
            if (search.Keyword != null && !latest.Number.Contains(search.Keyword, StringComparison.Ordinal) &&
                draft.Title?.Contains(search.Keyword, StringComparison.Ordinal) != true ||
                search.BuyerKey != null && draft.BuyerKey != search.BuyerKey ||
                search.SupplierKey != null && draft.Suppliers.All(s => s.SupplierKey != search.SupplierKey) ||
                search.ItemKey != null && draft.Lines.All(s => s.ItemKey != search.ItemKey) ||
                search.SourceId != null && draft.Lines.SelectMany(s => s.SourceLinks).All(s => s.Responsibility.SourceId != search.SourceId) ||
                search.DeadlineFrom != null && !(draft.ReplyDeadline >= search.DeadlineFrom) ||
                search.DeadlineTo != null && !(draft.ReplyDeadline <= search.DeadlineTo)) continue;
            var summary = await Summarize(root, t);
            if (search.Lifecycle == "ALL" || search.Lifecycle == summary.Lifecycle) list.Add((summary, draft.ReplyDeadline));
        }
        var ordered = search.Sort switch
        {
            "numberAsc" => list.OrderBy(x => x.Summary.RfqNo, StringComparer.Ordinal),
            "deadlineAsc" => list.OrderBy(x => x.Deadline ?? DateTimeOffset.MaxValue),
            _ => list.OrderByDescending(x => x.Summary.UpdatedAt)
        };
        return new
        {
            items = ordered.ThenBy(x => x.Summary.Id).Skip((search.Page - 1) * search.PageSize).Take(search.PageSize).Select(x => x.Summary),
            search.Page,
            search.PageSize,
            total = list.Count,
            asOf = clock.GetUtcNow()
        };
    }, ct);

    internal Task<object> RootDetail(Guid root, CancellationToken ct) => Run<object>(false, async (a, t) =>
    {
        var docs = await ReadableList(a, Docs().Where(d => d.Root == root && d.Kind != "FX_REFERENCE"), t);
        var group = docs.GroupBy(d => d.Root).SingleOrDefault() ?? throw Missing();
        var revisions = docs.Where(d => d.Kind == "RFQ_REVISION").OrderByDescending(d => d.Revision).ToArray();
        if (revisions.Length == 0) throw Missing();
        var rows = new List<object>();
        foreach (var r in revisions)
            rows.Add(new { id = r.Id, businessVersion = r.Revision.ToString(CultureInfo.InvariantCulture), status = (await States(r.Id, t)).LastOrDefault()?.State ?? "DRAFT" });
        return new
        {
            rfq = await Summarize(group, t),
            version = Convert.ToBase64String(revisions[0].Token),
            revisions = rows,
            actionability = a.Actor.ActionKeys.Where(k => k.StartsWith(Menu + ":", StringComparison.Ordinal)).Order(StringComparer.Ordinal),
            redactedFields = a.Fields.Fields["Commercial"].CanRead ? Array.Empty<string>() : ["Commercial"]
        };
    }, ct);
}
