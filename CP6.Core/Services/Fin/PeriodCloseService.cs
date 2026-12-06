using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using static CP6.Core.Services.Fin.FiscalPeriodWriteGateV1;

namespace CP6.Core.Services.Fin;

/// <summary>
/// 月结/锁期工作流实现（章02 §3）。组合 FiscalPeriodService(上期/下期) + TrialBalanceService(试算)。
/// 错误码：140 期间不存在 / 142 期间已结 / 143 有未过账凭证 / 144 试算不平 / 145 上期未结 / 146 期间未结(无需反结)。
/// 年结（波D）：404 年度已锁定拒记账 / 405 财年12期未全结 / 406 财年已年结(幂等) / 407 财年未年结(无需反年结) /
/// 408 本年利润科目(3103)缺失 / 409 年结依赖未注入。
/// </summary>
public class PeriodCloseService : IPeriodCloseService
{
    /// <summary>本年利润科目编码（无 Role 锚点，按 COA 编码定位；CN-GAAP=3103）。</summary>
    private const string CurrentYearProfitCode = "3103";
    /// <summary>未分配利润角色锚点。</summary>
    private const string RetainedEarningsRole = "RETAINED_EARNINGS";

    private readonly CP6Context _db;
    private readonly IFiscalPeriodService _periods;
    private readonly ITrialBalanceService _trial;
    private readonly IFxRevaluationService? _reval;
    private readonly IAssetDepreciationService? _deprec;
    private readonly IJournalEntryService? _journal;
    private readonly ILogger<PeriodCloseService>? _logger;
    private AdmittedJournalEffect? _admittedEffect;

    public PeriodCloseService(CP6Context db, IFiscalPeriodService periods, ITrialBalanceService trial,
        IFxRevaluationService? reval = null, IAssetDepreciationService? deprec = null,
        ILogger<PeriodCloseService>? logger = null, IJournalEntryService? journal = null)
    {
        _db = db;
        _periods = periods;
        _trial = trial;
        _reval = reval;
        _deprec = deprec;
        _journal = journal ?? (reval as FxRevaluationService)?.Journal ?? (deprec as AssetDepreciationService)?.Journal;
        _logger = logger;
    }

    public Task<FinResult> PreCloseCheckAsync(Guid periodId) => PreCloseCheckCoreAsync(periodId, inspectMirror: true);

    private async Task<FinResult> PreCloseCheckCoreAsync(Guid periodId, bool inspectMirror)
    {
        var p = await _db.FiscalPeriods.FindAsync(periodId);
        if (p == null) return FinResult.Fail("E-FIN-140");
        if (p.Status == PeriodStatus.Closed) return FinResult.Fail("E-FIN-142");
        if (p.Status is PeriodStatus.Closing or PeriodStatus.YearClosed) return Check(p);

        // ① 不能有未过账凭证（草稿/待复核）赖在本期
        var pending = await _db.JournalEntries.CountAsync(e =>
            e.PeriodId == periodId &&
            (e.Status == JournalStatus.Draft || e.Status == JournalStatus.PendingReview));
        if (pending > 0) return FinResult.Fail("E-FIN-143", pending);

        // ② 试算必须平
        var tb = await _trial.BuildAsync(periodId);
        if (!tb.IsBalanced) return FinResult.Fail("E-FIN-144");

        // ③ 上一期间必须已结（不跳月）
        var prev = await _periods.PreviousAsync(periodId);
        if (prev is null && !await FiscalCalendarOpeningV1.IsApprovedAsync(_db, p)) return FinResult.Fail(Missing);
        if (prev is { Status: PeriodStatus.Open or PeriodStatus.Closing }) return FinResult.Fail("E-FIN-145");

        // ④ A3 §6.1 硬预检：工作量法在用资产本期未录工作量 → 硬阻断（结账钩子 Accrue 会触 FA008，前移明示）
        if (_deprec != null)
        {
            var wl = await _deprec.PreCloseWorkloadCheckAsync(periodId);
            if (!wl.Ok) return wl;
        }

        return inspectMirror && _reval is FxRevaluationService reval
            ? await reval.PreCloseMirrorCheckAsync(p) : FinResult.Pass();
    }

    public Task<FinResult> CloseAsync(Guid periodId, string userId) =>
        InTransactionAsync(_db, () => CloseCoreAsync(periodId, userId));

    private async Task<FinResult> CloseCoreAsync(Guid periodId, string userId)
    {
        var previous = await _periods.PreviousAsync(periodId);
        var rows = await ForControlAsync(_db, previous is null ? [periodId] : [previous.Id, periodId]);
        var p = rows.SingleOrDefault(row => row.Id == periodId);
        if (p is null) return FinResult.Fail("E-FIN-140");
        var check = await PreCloseCheckCoreAsync(periodId, inspectMirror: false);
        if (!check.Ok) return check;

        p.Status = PeriodStatus.Closing;
        await _db.SaveChangesAsync();

        var effects = await ApplyCloseEffectsAsync(p, userId);
        if (!effects.Ok)
        {
            if (!_db.Database.IsNpgsql())
            {
                p.Status = PeriodStatus.Open;
                await _db.SaveChangesAsync();
            }
            return effects;
        }

        p.Status = PeriodStatus.Closed;
        p.ClosedAt = DateTime.Now;
        p.ClosedBy = userId;
        p.Modifier = userId;
        p.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    private async Task<FinResult> ApplyCloseEffectsAsync(FiscalPeriod p, string userId)
    {
        // 历史月结顺序：先完成折旧，再核算本期汇兑与次期镜像。
        if (_deprec is AssetDepreciationService deprec && deprec.Owns(_db))
        {
            var dr = await deprec.AccrueForCloseAsync(p, userId, entry =>
                PostAdmittedAsync(p, entry, Purpose.CloseDepreciation));
            if (!dr.Ok) return dr;
        }
        else if (_deprec is not null) return FinResult.Fail("E-FIN-409");

        // ★ 章07 §4：结账前对未结外币 AP/AR 余额做期末未实现汇兑重估（重估凭证落本期 + 冲回凭证落下期初）。
        if (_reval is FxRevaluationService reval && reval.Owns(_db))
        {
            var rr = await reval.RevalueForCloseAsync(p, (entry, mirror) => PostFxPairAsync(p, entry, mirror));
            if (!rr.Ok) return rr;
        }
        else if (_reval is not null) return FinResult.Fail("E-FIN-409");

        return FinResult.Pass();
    }

    private async Task<FinResult> PostFxPairAsync(FiscalPeriod period, JournalEntry original, JournalEntry mirror)
    {
        var next = await ForDateAsync(_db, mirror.VoucherDate);
        var admission = Check(next, mirror.VoucherDate, Purpose.CloseFxMirror);
        if (!admission.Ok) return admission;
        var posted = await PostAdmittedAsync(period, original, Purpose.CloseFxOriginal);
        return posted.Ok ? await PostAdmittedAsync(next!, mirror, Purpose.CloseFxMirror) : posted;
    }

    private async Task<FinResult> PostAdmittedAsync(FiscalPeriod period, JournalEntry entry, Purpose purpose)
    {
        if (_journal is not JournalEntryService journal || !journal.Owns(_db)) return FinResult.Fail("E-FIN-409");
        var correctEffect = purpose switch
        {
            Purpose.CloseDepreciation => entry.Source == VoucherSource.Depreciation && entry.VoucherDate.Date == period.PeriodEnd.Date,
            Purpose.CloseFxOriginal => entry.Source == VoucherSource.FxReval && entry.VoucherDate.Date == period.PeriodEnd.Date,
            Purpose.CloseFxMirror => entry.Source == VoucherSource.FxReval && entry.VoucherDate.Date == period.PeriodStart.Date,
            Purpose.LegacyYearClose or Purpose.LegacyYearReopen => entry.Source == VoucherSource.Carryover
                && entry.VoucherDate.Date == period.PeriodEnd.Date,
            _ => false,
        };
        if (!correctEffect || string.IsNullOrEmpty(entry.SourceDocNo)) return FinResult.Fail("E-FIN-112");
        var admission = Check(period, entry.VoucherDate, purpose);
        if (!admission.Ok) return admission;
        if (_admittedEffect is not null) throw new InvalidOperationException("结账会计效果必须逐笔登记。");

        entry.Id = entry.Id == Guid.Empty ? Guid.NewGuid() : entry.Id;
        var effect = new AdmittedJournalEffect(this, period, entry, purpose, _db.Database.CurrentTransaction);
        _admittedEffect = effect;
        try { return await journal.AutoPostAdmittedAsync(entry, effect); }
        finally { _admittedEffect = null; }
    }

    internal sealed class AdmittedJournalEffect(PeriodCloseService owner, FiscalPeriod period, JournalEntry entry,
        Purpose purpose, IDbContextTransaction? transaction)
    {
        private readonly Guid _id = entry.Id;
        private readonly DateTime _date = entry.VoucherDate;
        private readonly VoucherSource _source = entry.Source;
        private readonly string? _document = entry.SourceDocNo;
        private bool _consumed;
        internal FiscalPeriod Period { get; } = period;
        internal Purpose Purpose { get; } = purpose;

        internal bool TryTake(CP6Context db, JournalEntry candidate)
        {
            if (_consumed || !ReferenceEquals(owner._admittedEffect, this) || !ReferenceEquals(owner._db, db)
                || !ReferenceEquals(db.Database.CurrentTransaction, transaction) || db.Database.IsNpgsql() && transaction is null
                || Period.TenantId != db.CurrentTenantId || !ReferenceEquals(candidate, entry)
                || candidate.Id != _id || candidate.VoucherDate != _date || candidate.Source != _source || candidate.SourceDocNo != _document)
                return false;

            _consumed = true;
            return true;
        }
    }

    public Task<FinResult> ReopenAsync(Guid periodId, string userId) =>
        InTransactionAsync(_db, () => ReopenCoreAsync(periodId, userId));

    private async Task<FinResult> ReopenCoreAsync(Guid periodId, string userId)
    {
        var p = (await ForControlAsync(_db, [periodId])).SingleOrDefault();
        if (p == null) return FinResult.Fail("E-FIN-140");
        if (p.Status != PeriodStatus.Closed) return FinResult.Fail("E-FIN-146");

        p.Status = PeriodStatus.Open;
        p.ClosedAt = null;
        p.ClosedBy = null;
        p.Modifier = userId;
        p.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();

        // 危险动作留痕（控制器层另有 [RequirePermission] 高权限 + OperLog 自动记录）
        _logger?.LogWarning(
            "会计期间反结账 PeriodId={PeriodId} {Year}-{Month} by {User} —— 危险动作（已报税月份重开=改历史）",
            periodId, p.Year, p.Month, userId);
        return FinResult.Pass();
    }

    public Task<FinResult> YearCloseAsync(int fiscalYear, string userId) =>
        InTransactionAsync(_db, () => YearCloseCoreAsync(fiscalYear, userId));

    private async Task<FinResult> YearCloseCoreAsync(int fiscalYear, string userId)
    {
        if (_journal == null) return FinResult.Fail("E-FIN-409");

        var periods = await HoldFiscalYearAsync(fiscalYear);

        // ① 幂等：已年结（12 期中任一 YearClosed）→ 拒，不重记
        if (periods.Any(p => p.Status == PeriodStatus.YearClosed))
            return FinResult.Fail("E-FIN-406", fiscalYear);

        // ② 兼容路由仍使用十二期财年，须核对期次全集、日期连续且全部月结。
        if (periods.Count != 12 || !periods.Select(row => row.PeriodNo).SequenceEqual(Enumerable.Range(1, 12))
            || periods.Zip(periods.Skip(1)).Any(pair => pair.First.PeriodEnd.Date.AddDays(1) != pair.Second.PeriodStart.Date)
            || periods.Any(p => p.Status != PeriodStatus.Closed))
            return FinResult.Fail("E-FIN-405", fiscalYear);

        var lastPeriod = periods[^1];                     // PeriodNo 最大＝财年末期
        var carryDate = lastPeriod.PeriodEnd;
        var yearTag = $"YC-{fiscalYear}";
        var periodIds = periods.Select(p => p.Id).ToList();

        // 损益（收入/费用）科目在本财年 12 期内的已过账净额（借-贷）
        var plAccounts = await _db.GlAccounts
            .Where(a => (a.Type == AccountType.Revenue || a.Type == AccountType.Expense) && a.IsActive)
            .Select(a => a.Id).ToListAsync();
        var plIds = plAccounts.ToHashSet();

        var plLines = await (from l in _db.JournalLines
                             join e in _db.JournalEntries on l.EntryId equals e.Id
                             where e.Status == JournalStatus.Posted && periodIds.Contains(e.PeriodId)
                             select new { l.AccountId, l.Debit, l.Credit }).ToListAsync();

        var balances = plLines.Where(x => plIds.Contains(x.AccountId))
            .GroupBy(x => x.AccountId)
            .Select(g => new { AccountId = g.Key, Net = g.Sum(x => x.Debit) - g.Sum(x => x.Credit) })
            .Where(x => x.Net != 0m)
            .ToList();

        // 3103 本年利润（无 Role，按编码）/ 3104 未分配利润（Role）
        var profit = await _db.GlAccounts.FirstOrDefaultAsync(a => a.Code == CurrentYearProfitCode && a.IsActive);

        // ③ 空财年（无损益余额）：通常仅锁年（不产生凭证）。
        //    但若上次年结 v1（损益清零入 3103）已投、v2（3103→3104）未投而年未锁（如 v2 首跑失败后重试），
        //    则损益已清零→balances 为空，若此时径直锁年会把全年利润残死在 3103、3104 恒 0（终审 Important#2）。
        //    对策：锁年前检查 3103 残额≠0 → 补投 v2 再锁年。
        if (balances.Count == 0)
        {
            var profit3103Net = profit == null ? 0m : await PostedAccountNetAsync(profit.Id, periodIds);
            if (profit == null || profit3103Net == 0m)
            {
                await LockYearAsync(periods, userId);
                _logger?.LogInformation("年结 {FY} 无损益余额，仅锁年（不产生凭证） by {User}", fiscalYear, userId);
                return FinResult.Pass();
            }

            // 3103 残额≠0：补投 v2（3103→3104）。残额 net=借-贷：<0=贷余(净利未结转)→3103借/3104贷；>0=借余(净亏)→3103贷/3104借。
            var retained0 = await _db.GlAccounts.FirstOrDefaultAsync(a => a.Role == RetainedEarningsRole && a.IsActive);
            if (retained0 == null) return FinResult.Fail("E-FIN-141", RetainedEarningsRole);


            var v2r = new JournalEntry
            {
                VoucherDate = carryDate,
                Source = VoucherSource.Carryover,
                SourceDocNo = await AvailableCarryoverSourceAsync($"{yearTag}-RE"),
                Description = $"{fiscalYear} 年度净利结转未分配利润（重试补投 3103 残额）",
            };
            if (profit3103Net < 0m)   // 3103 贷余（净利）→ 3103 借 / 3104 贷
            {
                v2r.Lines.Add(new JournalLine { AccountId = profit.Id, Debit = -profit3103Net });
                v2r.Lines.Add(new JournalLine { AccountId = retained0.Id, Credit = -profit3103Net });
            }
            else                      // 3103 借余（净亏）→ 3103 贷 / 3104 借
            {
                v2r.Lines.Add(new JournalLine { AccountId = profit.Id, Credit = profit3103Net });
                v2r.Lines.Add(new JournalLine { AccountId = retained0.Id, Debit = profit3103Net });
            }
            var rr = await PostAdmittedAsync(lastPeriod, v2r, Purpose.LegacyYearClose);
            if (!rr.Ok) return rr;

            await LockYearAsync(periods, userId);

            _logger?.LogWarning(
                "年结 {FY} 重试：v1 已投而 v2 缺投，补投 3103→3104 残额结转（{Net}）+ 锁年 by {User}",
                fiscalYear, -profit3103Net, userId);
            return FinResult.Pass();
        }

        if (profit == null) return FinResult.Fail("E-FIN-408", CurrentYearProfitCode);
        var retained = await _db.GlAccounts.FirstOrDefaultAsync(a => a.Role == RetainedEarningsRole && a.IsActive);
        if (retained == null) return FinResult.Fail("E-FIN-141", RetainedEarningsRole);

        // 旧年度结转持有末期排他门，按原凭证精确落期。
        // 凭证一：损益逐科目反向清零，净额对 3103
        var v1 = new JournalEntry
        {
            VoucherDate = carryDate,
            Source = VoucherSource.Carryover,
            SourceDocNo = await AvailableCarryoverSourceAsync(yearTag),
            Description = $"{fiscalYear} 年度损益结转（结转本年利润）",
        };
        decimal clrDebit = 0m, clrCredit = 0m;
        foreach (var b in balances)
        {
            if (b.Net > 0m)      // 借方余额（费用）→ 贷记冲平
            {
                v1.Lines.Add(new JournalLine { AccountId = b.AccountId, Credit = b.Net });
                clrCredit += b.Net;
            }
            else                 // 贷方余额（收入）→ 借记冲平
            {
                v1.Lines.Add(new JournalLine { AccountId = b.AccountId, Debit = -b.Net });
                clrDebit += -b.Net;
            }
        }
        var profitNet = clrDebit - clrCredit;   // >0 净利（3103 贷）；<0 净亏（3103 借）
        if (profitNet > 0m) v1.Lines.Add(new JournalLine { AccountId = profit.Id, Credit = profitNet });
        else if (profitNet < 0m) v1.Lines.Add(new JournalLine { AccountId = profit.Id, Debit = -profitNet });
        // profitNet==0（损益相抵）→ 无 3103 行，v1 借贷自平

        var r1 = await PostAdmittedAsync(lastPeriod, v1, Purpose.LegacyYearClose);
        if (!r1.Ok) return r1;

        // 凭证二：3103 → 3104（仅当存在净损益）
        if (profitNet != 0m)
        {
            var v2 = new JournalEntry
            {
                VoucherDate = carryDate,
                Source = VoucherSource.Carryover,
                SourceDocNo = await AvailableCarryoverSourceAsync($"{yearTag}-RE"),
                Description = $"{fiscalYear} 年度净利结转未分配利润",
            };
            if (profitNet > 0m)   // 净利：3103 借 / 3104 贷
            {
                v2.Lines.Add(new JournalLine { AccountId = profit.Id, Debit = profitNet });
                v2.Lines.Add(new JournalLine { AccountId = retained.Id, Credit = profitNet });
            }
            else                  // 净亏：3103 贷 / 3104 借
            {
                v2.Lines.Add(new JournalLine { AccountId = profit.Id, Credit = -profitNet });
                v2.Lines.Add(new JournalLine { AccountId = retained.Id, Debit = -profitNet });
            }
            var r2 = await PostAdmittedAsync(lastPeriod, v2, Purpose.LegacyYearClose);
            if (!r2.Ok) return r2;
        }

        // 全年 12 期锁 YearClosed
        await LockYearAsync(periods, userId);

        _logger?.LogInformation(
            "年结 {FY} 完成：损益结转 + 3103→3104 + 锁年（净额 {Net}） by {User}", fiscalYear, profitNet, userId);
        return FinResult.Pass();
    }

    /// <summary>指定科目在给定期间集内、已过账凭证下的净额（借-贷）。</summary>
    private async Task<decimal> PostedAccountNetAsync(Guid accountId, List<Guid> periodIds)
    {
        var vals = await (from l in _db.JournalLines
                          join e in _db.JournalEntries on l.EntryId equals e.Id
                          where e.Status == JournalStatus.Posted
                                && periodIds.Contains(e.PeriodId)
                                && l.AccountId == accountId
                          select l.Debit - l.Credit).ToListAsync();
        return vals.Sum();
    }

    public Task<FinResult> ReopenYearAsync(int fiscalYear, string userId) =>
        InTransactionAsync(_db, () => ReopenYearCoreAsync(fiscalYear, userId));

    private async Task<FinResult> ReopenYearCoreAsync(int fiscalYear, string userId)
    {
        var periods = await HoldFiscalYearAsync(fiscalYear);
        if (periods.Count == 0 || periods.All(p => p.Status != PeriodStatus.YearClosed))
            return FinResult.Fail("E-FIN-407", fiscalYear);
        if (_journal == null) return FinResult.Fail("E-FIN-409");

        // ★ 不用 ReverseAsync：原凭证被标 Reversed 会掉出 Status==Posted 余额口径，而红冲凭证 Posted 单边计入
        //   → 净效果=多冲一次（损益翻倍、3104 残值）。改为：**原两张年结凭证保持 Posted**，另投一张反向
        //   Carryover 凭证（YC-{fy}-REOPEN）经 AutoPostAsync 过账；原+反向同计 → 损益余额恢复原值、
        //   3103/3104 归零，再年结读到正确损益不翻倍。
        //   按本财年全部结转凭证（含历次反年结）的每科目净额取负。
        //   close→reopen 反复循环时历史轮次已互抵，只冲最后一轮净效果；净额全 0（空财年）→ 不产生凭证仅解锁。
        var yearTag = $"YC-{fiscalYear}";
        var relatedSource = $"{yearTag}-";
        var repeatedSource = $"{yearTag}#";
        var carryNet = await (from l in _db.JournalLines
                              join e in _db.JournalEntries on l.EntryId equals e.Id
                              where e.Status == JournalStatus.Posted
                                    && e.Source == VoucherSource.Carryover
                                    && e.SourceDocNo != null && (e.SourceDocNo == yearTag
                                        || e.SourceDocNo.StartsWith(relatedSource)
                                        || e.SourceDocNo.StartsWith(repeatedSource))
                              group new { l.Debit, l.Credit } by l.AccountId into g
                              select new { AccountId = g.Key, Net = g.Sum(x => x.Debit) - g.Sum(x => x.Credit) })
                             .ToListAsync();
        var toNegate = carryNet.Where(x => x.Net != 0m).ToList();

        if (toNegate.Count > 0)
        {
            var lastPeriod = periods[^1];
            var rv = new JournalEntry
            {
                VoucherDate = lastPeriod.PeriodEnd,
                Source = VoucherSource.Carryover,
                SourceDocNo = await AvailableCarryoverSourceAsync($"{yearTag}-REOPEN"),
                Description = $"{fiscalYear} 反年结（反向冲销年结结转，原年结凭证保持已过账）",
            };
            foreach (var b in toNegate)
            {
                if (b.Net > 0m) rv.Lines.Add(new JournalLine { AccountId = b.AccountId, Credit = b.Net });
                else rv.Lines.Add(new JournalLine { AccountId = b.AccountId, Debit = -b.Net });
            }
            var rr = await PostAdmittedAsync(lastPeriod, rv, Purpose.LegacyYearReopen);
            if (!rr.Ok) return rr;
        }

        // 12 期回 Closed（解除年度锁定，恢复到月结态）
        var now = DateTime.Now;
        foreach (var p in periods)
        {
            p.Status = PeriodStatus.Closed;
            p.Modifier = userId;
            p.ModifyDate = now;
        }
        await _db.SaveChangesAsync();

        _logger?.LogWarning(
            "会计年度反年结 FY={FY} by {User} —— 危险动作（改历史，反向冲销 {Cnt} 科目净额 + 12 期回 Closed）",
            fiscalYear, userId, toNegate.Count);
        return FinResult.Pass();
    }

    private async Task<string> AvailableCarryoverSourceAsync(string source)
    {
        if (!_db.Database.IsNpgsql()) return source;

        // Historic vouchers stay Posted. Resolve each repeat against the database's unique source comparison.
        var posted = _db.JournalEntries.Where(e => e.Source == VoucherSource.Carryover && e.Status == JournalStatus.Posted);
        var candidate = source;
        for (var ordinal = 2; await posted.AnyAsync(e => e.SourceDocNo == candidate); ordinal++)
            candidate = $"{source}#{ordinal}";
        return candidate;
    }

    private async Task<List<FiscalPeriod>> HoldFiscalYearAsync(int fiscalYear)
    {
        var ids = await _db.FiscalPeriods.Where(row => row.FiscalYear == fiscalYear).Select(row => row.Id).ToArrayAsync();
        var periods = await ForControlAsync(_db, ids);
        return periods.OrderBy(row => row.PeriodNo).ToList();
    }

    /// <summary>将财年全部期间置 YearClosed（年度锁定）。</summary>
    private async Task LockYearAsync(List<FiscalPeriod> periods, string userId)
    {
        var now = DateTime.Now;
        foreach (var p in periods)
        {
            p.Status = PeriodStatus.YearClosed;
            p.Modifier = userId;
            p.ModifyDate = now;
        }
        await _db.SaveChangesAsync();
    }
}
