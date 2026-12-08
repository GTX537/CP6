using System.Data;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

internal sealed record PurchaseReceiptPortionV1(Guid EffectId, decimal Ceiling, string Uom);
internal sealed record PurchaseReceiptScheduleV1(Guid Id, Guid Line, string Item, string Uom, decimal Ceiling,
    PurchaseReceiptPortionV1[] Portions);
internal sealed record PurchaseReceiptBudgetV1(Guid Order, Guid Revision, string Supplier, string Site, string Mode,
    Guid Release, PurchaseReceiptScheduleV1[] Schedules);

public sealed partial class PurchaseOrderCommercialOwner
{
    // 持有 PO 写者使用的同一订单锁，禁止以新锁空间绕过供应确认与撤回。
    internal Task HoldReceiptOrder(Guid id, GoodsReceiptStoreV1 store, CancellationToken ct) =>
        store.Hold("purchase-order/" + id.ToString("D"), () => Lock("order", id, ct), ct);

    internal async Task RequireReceiptDisclosure(Guid id, Guid actor, CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db);
        var access = await AccessNow(ct);
        if (access.Actor.UserId != actor) throw Missing();
        await ReadOrder(access, id, ct);
        foreach (var check in access.FinalChecks) await check(ct);
        if (access.Until <= clock.GetUtcNow()) throw Missing();
    }

    internal async Task<PurchaseReceiptBudgetV1> ReceiptBudget(Guid id, Guid actor, Guid revision, string cut, CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db);
        // WP07-04 的 RFQ／PR 原件复核要求同连接 SERIALIZABLE，预算和 GR 事实沿用这个切点。
        Require(Transaction.IsolationLevel == IsolationLevel.Serializable, "PO_OWNER_ATOMICITY_UNAVAILABLE", 503);
        var access = await AccessNow(ct);
        if (access.Actor.UserId != actor) throw Missing();
        var header = await ReadOrder(access, id, ct);
        var original = await db.Database.SqlQuery<ReceiptRevisionCut>($"""
            SELECT r.content AS "Content", r.id AS "Revision"
            FROM cp6_po_v1.revisions r
            JOIN cp6_po_v1.orders o ON o.tenant_id=r.tenant_id AND o.id=r.po_id
            WHERE r.tenant_id={Tenant} AND r.po_id={id} AND r.id={revision}
              AND r.id=o.initial_revision AND cp6_pur_gr_v1.committed_tuple(r.xmin)
              AND cp6_pur_gr_v1.committed_tuple(o.xmin)
              AND {cut}=pg_catalog.pg_current_snapshot()::text
            """).SingleOrDefaultAsync(ct) ?? throw Error("GR_PO_BUDGET_UNPROVEN", 409);
        var events = await db.Database.SqlQuery<Event>($"""
            SELECT id AS "Id",revision_id AS "Revision",ordinal AS "Ordinal",kind AS "Kind",body AS "Body",recorded_at AS "At"
            FROM cp6_po_v1.events WHERE tenant_id={Tenant} AND po_id={id}
              AND cp6_pur_gr_v1.committed_tuple(xmin)
              AND {cut}=pg_catalog.pg_current_snapshot()::text
            ORDER BY ordinal
            """).ToArrayAsync(ct);
        var content = Parse<PoCommercialContent>(original.Content);
        var hash = Hash(Canonical(content));
        var releases = events.Where(e => e.Kind == "PO_RELEASED").ToArray();
        if (releases is not [var issue] || issue.Revision != revision || Parse<Release>(issue.Body).Hash != hash || header.Mode != "REAL")
            throw Error("GR_PO_BUDGET_UNPROVEN", 409);
        var heads = ResponseHeads(events);
        var confirmations = events.Where(e => e.Kind == "CONFIRMATION_APPLIED" && e.Revision == revision)
            .SelectMany(e => Parse<Confirmed>(e.Body).ResponseHeadBindings).ToLookup(c => Id(c.ScheduleId));
        var directory = new List<PurchaseReceiptScheduleV1>();
        var site = access.At(header.SiteKey);
        foreach (var line in content.Lines)
        foreach (var schedule in line.Schedules)
        {
            if (!heads.TryGetValue(schedule.Id, out var head) || head.State != "CURRENT" ||
                head.Response is not { Response: "ACCEPTED" } accepted ||
                !confirmations[schedule.Id].Any(c => c.ResponseRef == accepted.ResponseRef))
                continue;
            var source = await ReceiptSupplierHead(access, site, schedule.Id, cut, ct);
            await CheckCurrentResponse(access, site, header, hash, accepted, ct, source);
            var ceiling = Number(schedule.Quantity, 19, 6);
            var portions = schedule.Portions.Select(p =>
                new PurchaseReceiptPortionV1(p.EffectId, Number(p.Share.Quantity, 19, 6), p.Share.UomCode)).ToArray();
            if (accepted.UomCode != schedule.UomCode || Number(accepted.Quantity, 19, 6) != ceiling ||
                portions.Sum(p => p.Ceiling) != ceiling || portions.Any(p => p.Uom != schedule.UomCode))
                throw Error("GR_PO_BUDGET_UNPROVEN", 409);
            directory.Add(new(schedule.Id, line.Id, line.ItemKey, schedule.UomCode, ceiling, portions));
        }
        foreach (var check in access.FinalChecks) await check(ct);
        if (access.Until <= clock.GetUtcNow()) throw Missing();
        return new(id, revision, header.Supplier, header.SiteKey, header.Mode, issue.Id, directory.ToArray());
    }

    private async Task<Evidence> ReceiptSupplierHead(Access access, Site site, Guid schedule, string cut, CancellationToken ct)
    {
        var evidence = await db.Database.SqlQuery<Evidence>($"""
            SELECT e.version AS "Version",e.body AS "Body",r.valid_until AS "Until"
            FROM cp6_po_v1.evidence e JOIN cp6_po_v1.evidence_readers r USING(tenant_id,site,kind,source_key)
            WHERE e.tenant_id={Tenant} AND e.legal={site.Legal} AND e.site={site.SiteKey} AND e.mode={site.Mode}
              AND e.kind='PO_SUPPLIER_CURRENT' AND e.source_key={schedule.ToString("D")}
              AND r.subject={access.Actor.UserId} AND r.valid_until>clock_timestamp()
              AND cp6_pur_gr_v1.committed_tuple(e.xmin) AND cp6_pur_gr_v1.committed_tuple(r.xmin)
              AND {cut}=pg_catalog.pg_current_snapshot()::text
            ORDER BY e.generation DESC LIMIT 1
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        access.Pin(evidence.Until);
        return evidence;
    }

    private sealed record ReceiptRevisionCut(byte[] Content, Guid Revision);
}
