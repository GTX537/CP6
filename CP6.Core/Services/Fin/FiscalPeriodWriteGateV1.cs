using System.Runtime.CompilerServices;
using System.Text.Json;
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
        LegacyBankStatementCreation,
        LegacyJournalDraftSubmission,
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

        return (await LockRowsAsync(db, day, [])).SingleOrDefault();
    }

    internal static async Task<FiscalPeriod?> ForIdAsync(CP6Context db, Guid id)
    {
        if (!db.Database.IsNpgsql())
            return await db.FiscalPeriods.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id);

        return (await LockRowsAsync(db, null, [id])).SingleOrDefault();
    }

    internal static async Task<FinResult> CheckDateAsync(CP6Context db, DateTime date, Purpose purpose = Purpose.Ordinary) =>
        Check(await ForDateAsync(db, date), date, purpose);

    internal static async Task<List<FiscalPeriod>> ForDateAndIdAsync(CP6Context db, DateTime date, Guid id)
    {
        var day = date.Date;
        if (!db.Database.IsNpgsql())
            return await db.FiscalPeriods.AsNoTracking().Where(row => row.Id == id
                || row.PeriodStart <= day && day <= row.PeriodEnd).ToListAsync();

        return await LockRowsAsync(db, day, [id]);
    }

    internal static async Task<List<FiscalPeriod>> ForControlAsync(CP6Context db, Guid[] ids)
    {
        if (!db.Database.IsNpgsql())
            return await db.FiscalPeriods.Where(row => ids.Contains(row.Id)).OrderBy(row => row.PeriodStart)
                .ThenBy(row => row.Id).ToListAsync();

        var locked = await LockRowsAsync(db, null, ids, exclusive: true);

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

    private static async Task<List<FiscalPeriod>> LockRowsAsync(CP6Context db, DateTime? date, Guid[] ids,
        bool exclusive = false)
    {
        RequireTransaction(db);

        // 只在实际取锁成功后由本门登记。SET LOCAL 与行锁同属 PostgreSQL 事务，
        // 回滚到保存点会同时撤销之后取得的锁和登记，提交或回滚后均不跨事务保留。
        var registered = await db.Database.SqlQueryRaw<string>("""
            SELECT coalesce(pg_catalog.current_setting('cp6.fiscal_period_locks_v1', true), '') AS "Value"
            """).SingleAsync();
        var modes = registered.Length == 0
            ? new Dictionary<Guid, bool>()
            : JsonSerializer.Deserialize<Dictionary<Guid, bool>>(registered)!;
        var held = modes.Where(pair => !exclusive || pair.Value).Select(pair => pair.Key).ToArray();

        List<FiscalPeriod> retained = [];
        if (held.Length > 0)
        {
            // 已持锁只免去取锁 SQL，仍读取当前期间状态和日期范围。
            var current = await QueryRowsAsync(db, date, ids, [], "");
            retained = current.Where(row => held.Contains(row.Id)).ToList();
            if (retained.Count == current.Count) return retained;
        }

        var acquired = await QueryRowsAsync(db, date, ids, held, exclusive ? " FOR UPDATE" : " FOR SHARE");
        if (acquired.Count > 0)
        {
            foreach (var row in acquired)
                modes[row.Id] = exclusive;
            var updated = JsonSerializer.Serialize(modes);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT pg_catalog.set_config('cp6.fiscal_period_locks_v1', {updated}, true)
                """);
        }

        return retained.Concat(acquired).OrderBy(row => row.PeriodStart).ThenBy(row => row.Id).ToList();
    }

    private static Task<List<FiscalPeriod>> QueryRowsAsync(CP6Context db, DateTime? date, Guid[] ids,
        Guid[] excluded, string lockClause)
    {
        // 期间列是不带时区的业务日。用 date 参数避免 PostgreSQL 按连接时区换日。
        var businessDate = DateOnly.FromDateTime(date.GetValueOrDefault());
        FormattableString query = $"""
            SELECT * FROM public."Fin_FiscalPeriod"
            WHERE "TenantId" = {db.CurrentTenantId}
              AND ("Id" = ANY ({ids}) OR ({date.HasValue} AND "PeriodStart" <= {businessDate} AND "PeriodEnd" >= {businessDate}))
              AND NOT ("Id" = ANY ({excluded}))
            ORDER BY "PeriodStart", "Id"
            """;
        // 后缀仅来自本门固定的共享、排他、无行锁三种分支。
        return db.FiscalPeriods.FromSqlInterpolated(FormattableStringFactory.Create(
            query.Format + lockClause, query.GetArguments())).AsNoTracking().ToListAsync();
    }

    internal static FinResult Check(FiscalPeriod? period, DateTime? date = null, Purpose purpose = Purpose.Ordinary)
    {
        if (purpose == Purpose.LegacyCostSettlementWithoutVoucher)
            return period is null && date is null ? FinResult.Pass() : FinResult.Fail("PERIOD_EFFECT_UNPROVEN");

        if (period is null || date is DateTime value && (value.Date < period.PeriodStart || value.Date > period.PeriodEnd))
            return FinResult.Fail(purpose == Purpose.CloseFxMirror ? NextMissing : Missing);

        return (purpose, period.Status) switch
        {
            (Purpose.LegacyBankStatementCreation or Purpose.LegacyJournalDraftSubmission, _) => FinResult.Pass(),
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
