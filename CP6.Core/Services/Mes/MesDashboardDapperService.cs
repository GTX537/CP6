using System.Data;
using CP6.Entity.DTOs.Mes;
using Npgsql;

namespace CP6.Core.Services.Mes;

/// <summary>保留原报表入口，由拥有查询权限的服务按 PostgreSQL 数据库日历汇总。</summary>
public class MesDashboardDapperService
{
    private readonly IDbConnection _conn;
    private readonly MesDashboardService? _owned;

    public MesDashboardDapperService(IDbConnection conn, MesDashboardService? owned = null)
    {
        _conn = conn;
        _owned = owned;
    }

    private MesDashboardService Owned => _conn is NpgsqlConnection
        ? _owned ?? throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503)
        : throw new InvalidOperationException("MES 报表要求使用 PostgreSQL 连接。");

    public async Task<MesDashboardSummaryDto> GetSummaryAsync()
        => await Owned.GetSummaryPostgreSqlAsync();

    public async Task<List<DailyTrendDto>> GetDailyTrendAsync(int days = 30)
        => await Owned.GetDailyTrendPostgreSqlAsync(days);

    public async Task<List<ProcessProgressDto>> GetProcessProgressAsync()
        => await Owned.GetProcessProgressAsync();
}
