using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

public sealed partial class ReportAnalyticsOwnerV1
{
    private const string InboundToday = "INBOUND_PLANS_TODAY";
    private const string ShippingToday = "SHIPPING_PLANS_TODAY";
    private const string Open = "STOCKTAKES_OPEN";
    private const string Awaiting = "STOCKTAKES_AWAITING_APPROVAL";
    private static readonly string[] Metrics = [InboundToday, ShippingToday, Open, Awaiting];
    private sealed record Header(Guid Id, int Status, int Type, DateTime? Date);
    private sealed record Members(string Resource, string Warehouse, Header[] Items);
    private sealed record FrozenCards(string Definition, DateTimeOffset? ObservedAt, AnalyticsCardV1[] Cards, Members[] Sources);

    private static IQueryable<Header> Headers(OperationsAccessV1 reader, string resource, string warehouse,
        Guid[]? frozenIds = null) =>
        resource switch
        {
            OperationsOwnerV1.Inbound => reader.Inbounds(includeDeleted:frozenIds != null)
                .Where(x => x.WarehouseCd == warehouse && (frozenIds == null || frozenIds.Contains(x.Id)))
                .Select(x => new Header(x.Id,x.Status,0,x.ExpectedArrivalDate)),
            OperationsOwnerV1.Outbound => reader.Outbounds(includeDeleted:frozenIds != null)
                .Where(x => x.WarehouseCd == warehouse && (frozenIds == null || frozenIds.Contains(x.Id)))
                .Select(x => new Header(x.Id,x.Status,x.OutboundType,x.PlannedDate)),
            OperationsOwnerV1.StockTake => reader.StockTakes(includeDeleted:frozenIds != null)
                .Where(x => x.TargetWarehouseCd == warehouse && (frozenIds == null || frozenIds.Contains(x.Id)))
                .Select(x => new Header(x.Id,x.Status,0,null)),
            _ => throw Bad()
        };

    private async Task<int> AllHeaders(string resource, string warehouse, CancellationToken ct) => resource switch
    {
        OperationsOwnerV1.Inbound => await db.InboundOrders.CountAsync(x => !x.IsDeleted && x.WarehouseCd == warehouse,ct),
        OperationsOwnerV1.Outbound => await db.OutboundOrders.CountAsync(x => !x.IsDeleted && x.WarehouseCd == warehouse,ct),
        OperationsOwnerV1.StockTake => await db.StockTakes.CountAsync(x => !x.IsDeleted && x.TargetWarehouseCd == warehouse,ct),
        _ => throw Bad()
    };

    private static bool WholeWarehouse(OperationsAccessV1 a, string resource) =>
        a.Authorities.First(x => x.Resource == resource && x.Action == "query").Scope == 5;

    private async Task<bool> WarehouseGrant(Scope scope, string warehouse, CancellationToken ct)
    {
        var actor = scope.Report.Authorities.First(a => a.Resource == Resource && a.Action == "query").Actor;
        return WholeWarehouse(scope.Report, Resource) && (actor.RoleIds.Contains(1) ||
            await db.WmsRoleScopes.AnyAsync(g => actor.RoleIds.Contains(g.RoleId) &&
                (g.WarehouseCd == "*" || g.WarehouseCd == warehouse) &&
                (g.AreaCd == null || g.AreaCd == "" || g.AreaCd == "*"), ct));
    }

    private async Task<bool> ReadableCalendar(Scope scope, CancellationToken ct)
    {
        if (calendars?.Value.Sites is not { Length: > 0 }) return false;
        try
        {
            var source = await scope.Report.SourceAsync(OperationsOwnerV1.PhysicalSite,ct);
            source.RequirePhysicalSiteSourceAccess(db);
            // 在三类表头和仓位之后只锁一次，避免配置匹配期间站点归属变化。
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."Space_Site" IN SHARE MODE""",ct);
            return true;
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { return false; }
        catch (CurrentPermissionUnavailableException) { return false; }
    }

    private async Task<(Guid? Site,DateTime? Day,string? Revision)> SiteDay(string warehouse, DateTimeOffset at, CancellationToken ct)
    {
        var policies = calendars?.Value.Sites ?? [];
        if (policies.Length == 0) return default;
        var sites = await db.Space_Sites.Where(s => !s.IsDeleted && s.Enable &&
            (s.WarehouseCd == null || s.WarehouseCd == "" ? s.SiteCode : s.WarehouseCd) == warehouse)
            .Select(s => s.Id).Take(2).ToArrayAsync(ct);
        if (sites.Length != 1) return default;
        var matches = policies.Where(p => p.TenantId == db.CurrentTenantId && p.SiteId == sites[0]).ToArray();
        if (matches.Length != 1 || string.IsNullOrWhiteSpace(matches[0].Revision) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(matches[0].TimeZone, out var zone)) return default;
        return (sites[0], TimeZoneInfo.ConvertTime(at,zone).Date,matches[0].Revision);
    }

    internal static (bool Known,bool Included) CardPredicate(string metric, int status, int type, DateTime? date, DateTime? day)
        => metric switch
        {
            InboundToday => (status is 0 or 1 or 2 or 3 or 9, status is 1 or 2 && date?.Date == day),
            ShippingToday => (status is 0 or 1 or 2 or 3 or 4 or 5 or 9, type == 2 && status is 1 or 2 or 3 && date?.Date == day),
            Open => (status is 0 or 1 or 2 or 3 or 4 or 9, status is >= 0 and <= 3),
            Awaiting => (status is 0 or 1 or 2 or 3 or 4 or 9, status == 3),
            _ => throw Bad()
        };

    private async Task<FrozenCards> CaptureCards(Scope scope, AnalyticsRequestV1 request, AnalyticsRowV1[] rows, CancellationToken ct)
    {
        var warehouses = rows.Select(r => r.Warehouse).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (request.Mode != "CURRENT")
            return new("OPS-CARDS-1", null, warehouses.SelectMany(w => Metrics.Select(m =>
                new AnalyticsCardV1(m,w,null,null,null,null,null,"HISTORY_UNAVAILABLE",null))).ToArray(), []);
        // 外层 OperationsOwner 已按固定顺序锁定三类表头、明细和仓位，直到整份快照提交。
        var calendarAccess = await ReadableCalendar(scope,ct);
        var at = await db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT statement_timestamp() AS "Value" """).SingleAsync(ct);
        var cards = new List<AnalyticsCardV1>();
        var sources = new List<Members>();
        foreach (var warehouse in warehouses)
        {
            var allowed = await WarehouseGrant(scope,warehouse,ct);
            var day = allowed && calendarAccess ? await SiteDay(warehouse,at,ct) : default;
            foreach (var resource in new[] { OperationsOwnerV1.Inbound, OperationsOwnerV1.Outbound, OperationsOwnerV1.StockTake })
            {
                Header[]? headers = null;
                var dated = resource != OperationsOwnerV1.StockTake;
                var reason = !allowed ? "SCOPE_UNAVAILABLE" : dated && day.Day == null ? "SITE_DATE_UNAVAILABLE" : null;
                if (reason == null)
                {
                    try
                    {
                        var reader = await scope.Report.SourceAsync(resource,ct);
                        if (WholeWarehouse(reader,resource))
                        {
                            var all = await Headers(reader,resource,warehouse).Take(100001).ToArrayAsync(ct);
                            if (all.Length > 100000) reason = "REPORT_LIMIT";
                            else if (all.Length == await AllHeaders(resource,warehouse,ct))
                            {
                                headers = all.OrderBy(h => h.Id).ToArray();
                                sources.Add(new(resource,warehouse,headers));
                            }
                        }
                    }
                    catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { reason = "SCOPE_UNAVAILABLE"; }
                    catch (CurrentPermissionUnavailableException) { reason = "SCOPE_UNAVAILABLE"; }
                    if (headers == null) reason ??= "SCOPE_UNAVAILABLE";
                }
                foreach (var metric in resource == OperationsOwnerV1.Inbound ? new[] { InboundToday } :
                             resource == OperationsOwnerV1.Outbound ? [ShippingToday] : [Open,Awaiting])
                {
                    var values = headers?.Select(h => CardPredicate(metric,h.Status,h.Type,h.Date,day.Day)).ToArray();
                    var unknown = values?.Count(v => !v.Known);
                    cards.Add(new(metric, warehouse, dated ? day.Site : null,
                        dated ? day.Day?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture) : null,
                        dated ? day.Revision : null, values?.Count(v => v.Included), unknown,
                        unknown > 0 ? "UNKNOWN_HEADER_STATUS" : reason, headers == null ? null : Hash(headers)));
                }
            }
        }
        return new("OPS-CARDS-1",at,cards.ToArray(),sources.ToArray());
    }

    private async Task CheckCards(Scope scope, FrozenCards frozen, CancellationToken ct)
    {
        if (frozen.Cards.Any(c => c.SiteId != null))
            (await scope.Report.SourceAsync(OperationsOwnerV1.PhysicalSite,ct)).RequirePhysicalSiteSourceAccess(db);
        foreach (var group in frozen.Sources)
        {
            var reader = await scope.Report.SourceAsync(group.Resource,ct);
            if (!WholeWarehouse(reader,group.Resource) || !await WarehouseGrant(scope,group.Warehouse,ct)) throw Hidden();
            // 只对冻结的成员核对当前读权。删除草稿不改变原件，也不能免除原仓和明细范围检查。
            var ids = group.Items.Select(item => item.Id).ToArray();
            if (ids.Length != 0 && await Headers(reader,group.Resource,group.Warehouse,ids).CountAsync(ct) != ids.Length)
                throw Hidden();
        }
    }
}
