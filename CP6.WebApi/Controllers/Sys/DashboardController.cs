using System.Data;
using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.Core.Utilities;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace CP6.WebApi.Controllers.Sys;

/// <summary>
/// 仪表盘 — 业务经营总览（ERP / MES / WMS 横断 KPI）
///
/// 设计要点：
/// 1. 用 Dapper 做跨表聚合（报表/统计场景），EF Core 负责 CRUD。
/// 2. 登录落地页：一眼看清今日经营状态（受注・製造・出荷・在庫・承認）。
/// 3. 统计结果缓存 1 分钟，避免每次刷新都打 DB。
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public class DashboardController : ControllerBase
{
    private readonly IDbConnection _db;
    private readonly CacheService _cache;
    private readonly ITenantContext _tenant;
    private readonly ICurrentPermissionContext _permissions;

    public DashboardController(IDbConnection db, CacheService cache, ITenantContext tenant, ICurrentPermissionContext permissions)
    {
        _db = db;
        _cache = cache;
        _tenant = tenant;
        _permissions = permissions;
    }

    /// <summary>
    /// 获取业务经营总览数据（缓存 1 分钟）
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetSummary()
    {
        // A nonempty TenantContext alone is not trusted: missing claims fall back to DefaultTenant.
        // Validate the authenticated GUID/tenant and enabled persisted user even on a warm cache hit.
        var tenantId = _tenant.CurrentTenantId;
        try { await _permissions.GetAsync(); }
        catch (CurrentPermissionUnavailableException) { return Forbid(); }
        if (tenantId == Guid.Empty || tenantId != _tenant.CurrentTenantId) return Forbid();

        if (_db is not NpgsqlConnection)
            throw new InvalidOperationException("经营看板要求使用 PostgreSQL 连接。");
        var result = await _cache.GetOrSetAsync(CacheService.DashboardKey(tenantId), async () =>
        {
            var today = DateTime.Today;
            var monthStart = new DateTime(today.Year, today.Month, 1);

            // ───── 核心 KPI（一次往返聚合）─────
            const string kpiSql = """
                SELECT
                    (SELECT COUNT(*)::integer FROM public."T_Order" WHERE "TenantId"=@TenantId AND "CreateDate">=@Today) AS "TodayOrders",
                    (SELECT COUNT(*)::integer FROM public."T_Order" WHERE "TenantId"=@TenantId AND "CreateDate">=@MonthStart) AS "MonthOrders",
                    (SELECT COUNT(*)::integer FROM public."T_WorkOrder" WHERE "TenantId"=@TenantId AND "Status" BETWEEN 1 AND 5) AS "ActiveWorkOrders",
                    (SELECT COUNT(*)::integer FROM public."T_WorkOrder" WHERE "TenantId"=@TenantId AND "Status" IN (4,6) AND "ActualEndDate">=@MonthStart) AS "MonthCompleted",
                    (SELECT COUNT(*)::integer FROM public."T_OutboundOrder" WHERE "TenantId"=@TenantId AND "Status" BETWEEN 1 AND 3) AS "PendingOutbound",
                    (SELECT COUNT(*)::integer FROM public."T_Stock" WHERE "TenantId"=@TenantId AND "AvailableQty"<=0) AS "StockWarnings",
                    (SELECT COUNT(*)::integer FROM public."T_ProductMaster" WHERE "TenantId"=@TenantId AND "Status"=0)
                        +(SELECT COUNT(*)::integer FROM public."T_StockTake" WHERE "TenantId"=@TenantId AND "Status"=3) AS "PendingApprovals",
                    (SELECT COUNT(*)::integer FROM public."T_ProductMaster" WHERE "TenantId"=@TenantId) AS "TotalProducts"
                """;
            var summary = await _db.QueryFirstAsync<SummaryDto>(kpiSql, new
            {
                TenantId = tenantId,
                Today = DateTime.SpecifyKind(today, DateTimeKind.Unspecified),
                MonthStart = DateTime.SpecifyKind(monthStart, DateTimeKind.Unspecified)
            });

            // 最近八笔订单
            const string recentOrdersSql = """
                SELECT "WebOrderNo", "CustomerCd", "Quantity", "OrderDate", "ShipStatus"
                FROM public."T_Order"
                WHERE "TenantId" = @TenantId
                ORDER BY "CreateDate" DESC
                LIMIT 8
                """;
            var recentOrders = (await _db.QueryAsync<RecentOrderDto>(recentOrdersSql, new { TenantId = tenantId })).ToList();

            // 工单状态分布
            const string woStatusSql = """
                SELECT "Status", COUNT(*)::integer AS "Count"
                FROM public."T_WorkOrder"
                WHERE "TenantId" = @TenantId
                GROUP BY "Status"
                ORDER BY "Status"
                """;
            var workOrderStatus = (await _db.QueryAsync<StatusCountDto>(woStatusSql, new { TenantId = tenantId })).ToList();

            return new DashboardData(summary, recentOrders, workOrderStatus);
        }, TimeSpan.FromMinutes(1));

        return Ok(new
        {
            result!.Summary,
            result.RecentOrders,
            result.WorkOrderStatus
        });
    }

    // ───── DTO 定义 ─────
    public record SummaryDto(
        int TodayOrders,
        int MonthOrders,
        int ActiveWorkOrders,
        int MonthCompleted,
        int PendingOutbound,
        int StockWarnings,
        int PendingApprovals,
        int TotalProducts);

    public record RecentOrderDto(string WebOrderNo, string? CustomerCd, decimal? Quantity, DateTime? OrderDate, int ShipStatus);
    public record StatusCountDto(int Status, int Count);
    public record DashboardData(SummaryDto Summary, List<RecentOrderDto> RecentOrders, List<StatusCountDto> WorkOrderStatus);
}
