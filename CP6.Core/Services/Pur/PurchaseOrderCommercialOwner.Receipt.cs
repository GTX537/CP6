using System.Data;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

internal sealed record PurchaseReceiptPortionV1(Guid EffectId, decimal Ceiling, string Uom);
internal sealed record PurchaseReceiptScheduleV1(Guid Id, Guid Line, string Item, string Uom, decimal Ceiling,
    PurchaseReceiptPortionV1[] Portions);
internal sealed record PurchaseReceiptBudgetV1(Guid Order, Guid Revision, string Supplier, string Site, string Mode,
    Guid Release, PurchaseReceiptScheduleV1[] Schedules, IReadOnlySet<Guid>? Stopped = null);

internal sealed record PurchaseReceiptOrderLocksV1(Guid Order, IReadOnlySet<Guid> RfqDocuments,
    IReadOnlySet<PurchaseReceiptPrGrantV1> PrGrants);

// 采购原件读齐后，集中处理 FX，再处理适用财税，避免递归引用倒置两个财务门。
internal sealed class PurchaseReceiptDisclosureV1(PurchaseReceiptOrderLocksV1 locks, Action<Func<CancellationToken, Task>> atCommit)
{
    internal PurchaseReceiptOrderLocksV1 Locks { get; } = locks;
    internal Action<Func<CancellationToken, Task>> AtCommit { get; } = atCommit;
    internal List<Func<CancellationToken, Task>> Fx { get; } = [];
    internal List<Func<CancellationToken, Task>> Tax { get; } = [];

    internal async Task CompleteAsync(CancellationToken ct)
    {
        foreach (var check in Fx) await check(ct);
        foreach (var check in Tax) await check(ct);
    }
}

internal sealed class PurchaseReceiptDiscoveryDisclosureV1
{
    internal List<Func<CancellationToken, Task>> Fx { get; } = [];
    internal List<Func<CancellationToken, Task>> Tax { get; } = [];
    internal List<Func<CancellationToken, Task>> BeforeReturn { get; } = [];
}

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

    internal async Task<IQueryable<Guid>> ReceiptDiscoveryScopeAsync(Guid actor, string siteKey, CancellationToken ct)
    {
        RequireReceiptDiscoveryTransaction();
        var access = await AccessNow(ct, committedOnly: true);
        if (access.Actor.UserId != actor) throw Missing();
        var site = access.At(siteKey);
        if (site.Mode != "REAL") throw Missing();
        var eligible = Headers(committedOnly: true).Where(h => h.SiteKey == siteKey && h.Legal == site.Legal && h.Mode == "REAL");
        var permission = access.Actor;
        var custom = permission.CustomDeptIds.GetValueOrDefault(Menu, []);
        var healthy = PostgreSqlOrganizationV1.Healthy(db);
        // 在访问 GR 原件前使用普通订单读门的对象范围。
        eligible = permission.DataScopes.GetValueOrDefault(Menu, 1) switch
        {
            1 => eligible.Where(h => h.Creator == actor),
            2 => eligible.Where(h => h.Department.HasValue && h.Department == permission.DeptId),
            3 when permission.DeptId.HasValue => eligible.Where(h => healthy.Any(d =>
                d.Id == h.Department && d.Path.StartsWith(permission.DeptPath))),
            4 => eligible.Where(h => h.Department.HasValue && custom.Contains(h.Department.Value)),
            5 => eligible,
            _ => eligible.Where(_ => false)
        };
        return eligible.Select(h => h.Id);
    }

    internal async Task<string[]> ReceiptDiscoverySitesAsync(Guid actor, CancellationToken ct)
    {
        RequireReceiptDiscoveryTransaction();
        var access = await AccessNow(ct, committedOnly: true);
        if (access.Actor.UserId != actor || access.Until <= clock.GetUtcNow()) throw Missing();
        return access.Sites.Where(s => s.Mode == "REAL").Select(s => s.SiteKey).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToArray();
    }

    internal async Task<PurchaseReceiptDiscoveryDisclosureV1> PrepareReceiptDiscoveryDisclosureAsync(Guid id, Guid actor,
        CancellationToken ct)
    {
        RequireReceiptDiscoveryTransaction();
        var access = await AccessNow(ct, committedOnly: true);
        var disclosure = new PurchaseReceiptDiscoveryDisclosureV1();
        access.ReceiptDiscovery = disclosure;
        if (access.Actor.UserId != actor) throw Missing();
        await ReadOrder(access, id, ct);
        disclosure.BeforeReturn.Add(async t =>
        {
            foreach (var check in access.FinalChecks) await check(t);
            if (access.Until <= clock.GetUtcNow() || await authority.CurrentSubjectAsync(t) != actor) throw Missing();
        });
        return disclosure;
    }

    private void RequireReceiptDiscoveryTransaction()
    {
        OrderSourceFacts.RequireTransaction(db);
        if (Transaction.IsolationLevel != IsolationLevel.ReadCommitted)
            throw Error("PO_OWNER_ATOMICITY_UNAVAILABLE", 503);
    }

    internal async Task<PurchaseReceiptOrderLocksV1> HoldReceiptOrderForAdmissionAsync(Guid id, Guid actor, GoodsReceiptStoreV1 store,
        CancellationToken ct)
    {
        await HoldReceiptOrder(id, store, ct);
        var order = await Headers(committedOnly: true).SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw Missing();
        if (order.Origin == "RFQ")
            return await rfq.HoldPoGroupForAdmissionAsync(id, order.CreationKey, actor, order.Mode, store, ct);

        var grants = await DirectReceiptGrants(order, ct);
        await pr.HoldRfqLeavesForAdmissionAsync(grants, actor, store, ct);
        return new(id, new HashSet<Guid>(), grants);
    }

    private async Task<HashSet<PurchaseReceiptPrGrantV1>> DirectReceiptGrants(Header order, CancellationToken ct)
    {
        var content = await ReceiptContentForAdmission(order, ct);
        var reference = content.Original.GetProperty("authorizedBundleRef").Deserialize<RfqRef>(RfqCommercialWire.Json)!;
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_po_v1.evidence
            WHERE tenant_id={Tenant} AND legal={order.Legal} AND site={order.SiteKey} AND mode={order.Mode}
              AND kind={reference.Owner} AND source_key={reference.Id} AND version={reference.Version}
              AND cp6_pur_gr_v1.committed_tuple(xmin)
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        return Parse<PoAuthorizedBundle>(bytes).Lines.SelectMany(l => l.Grants)
            .Select(g => new PurchaseReceiptPrGrantV1(g.PrId, g.GrantId, g.PrRevision)).ToHashSet();
    }

    internal async Task RequireReceiptDisclosureForAdmissionAsync(PurchaseReceiptOrderLocksV1 locks, Guid actor,
        Action<Func<CancellationToken, Task>> atCommit, CancellationToken ct)
    {
        var (reads, finish) = await PrepareReceiptDisclosure(locks, actor, atCommit, ct);
        await reads.CompleteAsync(ct);
        await finish(ct);
    }

    private async Task<(PurchaseReceiptDisclosureV1 Reads, Func<CancellationToken, Task> Finish)> PrepareReceiptDisclosure(
        PurchaseReceiptOrderLocksV1 locks, Guid actor, Action<Func<CancellationToken, Task>> atCommit, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, Transaction);
        if (Transaction.IsolationLevel != IsolationLevel.ReadCommitted) throw BpUseScopeGate.Unproven();
        await new GoodsReceiptStoreV1(db).Hold("purchase-order/" + locks.Order.ToString("D"),
            () => throw BpUseScopeGate.LockUnproven(), ct);
        var access = await AccessNow(ct, committedOnly: true);
        if (access.Actor.UserId != actor) throw Missing();
        var reads = new PurchaseReceiptDisclosureV1(locks, atCommit);
        await ReadOrder(access, locks.Order, ct, reads);
        return (reads, async t =>
        {
            foreach (var check in access.FinalChecks) await check(t);
            if (access.Until <= clock.GetUtcNow() || await authority.CurrentSubjectAsync(t) != actor) throw Missing();
        });
    }

    private async Task<PoCommercialContent> ReceiptContentForAdmission(Header order, CancellationToken ct) =>
        Parse<PoCommercialContent>(await db.Database.SqlQuery<byte[]>($"""
            SELECT content AS "Value" FROM cp6_po_v1.revisions
            WHERE tenant_id={Tenant} AND po_id={order.Id} AND id={order.Revision} AND cp6_pur_gr_v1.committed_tuple(xmin)
            """).SingleOrDefaultAsync(ct) ?? throw Missing());

    private async Task ReadPoTaxesForAdmission(Access access, Site site, Header order, CancellationToken ct)
    {
        // 旧税务读端口能参加 RC。准入先排除暂存税回执，沿用原引用和原命令校验。
        var staged = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_po_v1.tax_uses
            WHERE tenant_id={Tenant} AND po_id={order.Id} AND revision_id={order.Revision}
              AND NOT cp6_pur_gr_v1.committed_tuple(xmin)) AS "Value"
            """).SingleAsync(ct);
        if (staged) throw Missing();
        await ReadPoTaxes(access, site, order, ct);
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
        return ApplyWorkBudget(new(id, revision, header.Supplier, header.SiteKey, header.Mode, issue.Id, directory.ToArray()), events);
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
