using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Fin;

/// <summary>隔离测试专用的模拟批准日历。业务入口只读取已准备的期间原件。</summary>
internal static class SimulatedFiscalCalendar
{
    internal static async Task<FiscalPeriod> PrepareAsync(CP6Context db, DateTime date, int fiscalYearStart = 1,
        string creator = "模拟批准日历", PeriodStatus status = PeriodStatus.Open)
    {
        var start = new DateTime(date.Year, date.Month, 1);
        var existing = await db.FiscalPeriods.SingleOrDefaultAsync(row => row.Year == start.Year && row.Month == start.Month);
        if (existing is not null) return existing;

        var (year, number) = new FiscalPeriodService(db, fiscalYearStart).ComputeFiscal(start.Year, start.Month);
        var period = new FiscalPeriod
        {
            Id = Guid.NewGuid(), FiscalYear = year, Year = start.Year, Month = start.Month, PeriodNo = number,
            PeriodStart = start, PeriodEnd = start.AddMonths(1).AddDays(-1), Status = status,
            Creator = creator, CreateDate = DateTime.Now,
        };
        db.FiscalPeriods.Add(period);
        await db.SaveChangesAsync();
        return period;
    }
}
