using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

/// <summary>会计期间最终门。写入方共享锁，期间控制方排他锁，由外层事务统一释放。</summary>
internal static class FiscalPeriodWriteGateV1
{
    internal const string Missing = "CALENDAR_GAP";
    internal const string NextMissing = "NEXT_PERIOD_UNPROVEN";

    internal enum Purpose
    {
        Ordinary,
        CloseDepreciation,
        CloseFxOriginal,
        CloseFxMirror,
        LegacyYearClose,
        LegacyYearReopen,
        LegacySubcontractCostDate,
        LegacyCostSettlementDate,
        LegacyCostSettlementWithoutVoucher,
        LegacyShipmentConfirmationDate,
        LegacyCreditMemoRevenue,
        LockedPeriodAdjustment,
    }

    internal static Task<FinResult> InTransactionAsync(CP6Context db, Func<Task<FinResult>> write) =>
        InTransactionAsync(db, write, result => result.Ok);

    internal static async Task<T> InTransactionAsync<T>(CP6Context db, Func<Task<T>> write, Func<T, bool> succeeded)
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction is not null)
            return await write();

        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await write();
        if (succeeded(result)) await transaction.CommitAsync();
        else
        {
            await transaction.RollbackAsync();
            db.ChangeTracker.Clear();
        }
        return result;
    }

    internal static async Task<FiscalPeriod?> ForDateAsync(CP6Context db, DateTime date)
    {
        var day = date.Date;
        if (!db.Database.IsNpgsql())
            return await db.FiscalPeriods.AsNoTracking().SingleOrDefaultAsync(row =>
                row.PeriodStart <= day && day <= row.PeriodEnd);

        RequireTransaction(db);
        // 期间列是不带时区的业务日。用 date 参数避免 PostgreSQL 按连接时区换日。
        var businessDate = DateOnly.FromDateTime(day);
        var rows = await db.FiscalPeriods.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_FiscalPeriod"
            WHERE "TenantId" = {db.CurrentTenantId} AND "PeriodStart" <= {businessDate} AND "PeriodEnd" >= {businessDate}
            FOR SHARE
            """).AsNoTracking().ToListAsync();
        return rows.SingleOrDefault();
    }

    internal static async Task<FiscalPeriod?> ForIdAsync(CP6Context db, Guid id)
    {
        if (!db.Database.IsNpgsql())
            return await db.FiscalPeriods.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id);

        RequireTransaction(db);
        var rows = await db.FiscalPeriods.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_FiscalPeriod"
            WHERE "TenantId" = {db.CurrentTenantId} AND "Id" = {id}
            FOR SHARE
            """).AsNoTracking().ToListAsync();
        return rows.SingleOrDefault();
    }

    internal static async Task<FinResult> CheckDateAsync(CP6Context db, DateTime date, Purpose purpose = Purpose.Ordinary) =>
        Check(await ForDateAsync(db, date), date, purpose);

    internal static async Task<List<FiscalPeriod>> ForDateAndIdAsync(CP6Context db, DateTime date, Guid id)
    {
        var day = date.Date;
        if (!db.Database.IsNpgsql())
            return await db.FiscalPeriods.AsNoTracking().Where(row => row.Id == id
                || row.PeriodStart <= day && day <= row.PeriodEnd).ToListAsync();

        RequireTransaction(db);
        var businessDate = DateOnly.FromDateTime(day);
        return await db.FiscalPeriods.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_FiscalPeriod"
            WHERE "TenantId" = {db.CurrentTenantId}
              AND ("Id" = {id} OR ("PeriodStart" <= {businessDate} AND "PeriodEnd" >= {businessDate}))
            ORDER BY "PeriodStart", "Id" FOR SHARE
            """).AsNoTracking().ToListAsync();
    }

    internal static async Task<List<FiscalPeriod>> ForControlAsync(CP6Context db, Guid[] ids)
    {
        if (!db.Database.IsNpgsql())
            return await db.FiscalPeriods.Where(row => ids.Contains(row.Id)).OrderBy(row => row.PeriodStart)
                .ThenBy(row => row.Id).ToListAsync();

        RequireTransaction(db);
        var locked = await db.FiscalPeriods.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_FiscalPeriod"
            WHERE "TenantId" = {db.CurrentTenantId} AND "Id" = ANY ({ids})
            ORDER BY "PeriodStart", "Id" FOR UPDATE
            """).AsNoTracking().ToListAsync();

        // 读取已锁定的当前值。之前在同一 DbContext 跟踪的期间可能来自锁前快照。
        foreach (var row in locked)
        {
            var tracked = db.FiscalPeriods.Local.SingleOrDefault(existing => existing.Id == row.Id);
            if (tracked is null) db.Attach(row);
            else
            {
                db.Entry(tracked).CurrentValues.SetValues(row);
                db.Entry(tracked).OriginalValues.SetValues(row);
            }
        }
        return locked.Select(row => db.FiscalPeriods.Local.Single(existing => existing.Id == row.Id)).ToList();
    }

    internal static FinResult Check(FiscalPeriod? period, DateTime? date = null, Purpose purpose = Purpose.Ordinary)
    {
        if (purpose == Purpose.LegacyCostSettlementWithoutVoucher)
            return period is null && date is null ? FinResult.Pass() : FinResult.Fail("PERIOD_EFFECT_UNPROVEN");

        if (period is null || date is DateTime value && (value.Date < period.PeriodStart || value.Date > period.PeriodEnd))
            return FinResult.Fail(purpose == Purpose.CloseFxMirror ? NextMissing : Missing);

        return (purpose, period.Status) switch
        {
            (Purpose.Ordinary or Purpose.CloseFxMirror or Purpose.LegacySubcontractCostDate or Purpose.LegacyCostSettlementDate
                or Purpose.LegacyShipmentConfirmationDate or Purpose.LegacyCreditMemoRevenue,
                PeriodStatus.Open) => FinResult.Pass(),
            (Purpose.CloseDepreciation or Purpose.CloseFxOriginal, PeriodStatus.Closing) => FinResult.Pass(),
            (Purpose.LegacyYearClose, PeriodStatus.Closed) => FinResult.Pass(),
            (Purpose.LegacyYearReopen, PeriodStatus.YearClosed) => FinResult.Pass(),
            (Purpose.LockedPeriodAdjustment, _) => FinResult.Fail("LOCKED_PERIOD_EXTENSION_UNPROVEN"),
            (_, PeriodStatus.YearClosed) => FinResult.Fail("E-FIN-404"),
            _ => FinResult.Fail("E-FIN-112"),
        };
    }

    private static void RequireTransaction(CP6Context db)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("会计期间最终门需要调用方事务。");
    }
}
