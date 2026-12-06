using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace CP6.Core.Services.Fin;

/// <summary>
/// 会计期间服务实现（章02 §1）。FiscalYearStartMonth 公司级配置（appsettings "Fin:FiscalYearStartMonth"，默认 1）。
/// </summary>
public class FiscalPeriodService : IFiscalPeriodService
{
    private readonly CP6Context _db;
    private readonly int _fyStart;

    /// <summary>DI 构造：从配置读财年起始月。</summary>
    public FiscalPeriodService(CP6Context db, IConfiguration config)
        : this(db, config.GetValue("Fin:FiscalYearStartMonth", 1)) { }

    /// <summary>测试/显式构造：指定财年起始月（1..12）。</summary>
    public FiscalPeriodService(CP6Context db, int fiscalYearStartMonth)
    {
        _db = db;
        _fyStart = fiscalYearStartMonth is >= 1 and <= 12 ? fiscalYearStartMonth : 1;
    }

    internal bool Owns(CP6Context context) => ReferenceEquals(_db, context);

    public (int FiscalYear, int PeriodNo) ComputeFiscal(int year, int month)
    {
        var periodNo = ((month - _fyStart + 12) % 12) + 1;
        var fiscalYear = month >= _fyStart ? year : year - 1;
        return (fiscalYear, periodNo);
    }

    public Task<FiscalPeriod?> ResolveAsync(DateTime date) =>
        _db.FiscalPeriods.SingleOrDefaultAsync(p => p.PeriodStart <= date.Date && date.Date <= p.PeriodEnd);

    public async Task<FiscalPeriod> EnsureOpenAsync(DateTime date, string? user = null)
    {
        var period = await ResolveAsync(date);
        var admission = FiscalPeriodWriteGateV1.Check(period, date);
        if (!admission.Ok) throw new FiscalPeriodWriteRejectedException(admission);
        return period!;
    }

    public async Task<FiscalPeriod> EnsureOpenAsync(int year, int month, string? user = null)
    {
        // 保持历史调用的跨年滚动参数语义。
        while (month > 12) { month -= 12; year += 1; }
        while (month < 1) { month += 12; year -= 1; }

        var period = await _db.FiscalPeriods.SingleOrDefaultAsync(p => p.Year == year && p.Month == month);
        var admission = FiscalPeriodWriteGateV1.Check(period);
        if (!admission.Ok) throw new FiscalPeriodWriteRejectedException(admission);
        return period!;
    }

    public async Task<bool> IsOpenAsync(Guid periodId)
    {
        var p = await _db.FiscalPeriods.FindAsync(periodId);
        return p is { Status: PeriodStatus.Open };
    }

    public async Task<FiscalPeriod?> PreviousAsync(Guid periodId)
    {
        var p = await _db.FiscalPeriods.FindAsync(periodId);
        if (p == null) return null;
        var lastDay = p.PeriodStart.Date.AddDays(-1);
        return await _db.FiscalPeriods.SingleOrDefaultAsync(x => x.PeriodEnd == lastDay);
    }

    public async Task<List<FiscalPeriod>> ListAsync(int? year = null)
    {
        var q = _db.FiscalPeriods.AsQueryable();
        if (year is int y) q = q.Where(x => x.Year == y);
        return await q.OrderByDescending(x => x.Year).ThenByDescending(x => x.Month).ToListAsync();
    }
}
