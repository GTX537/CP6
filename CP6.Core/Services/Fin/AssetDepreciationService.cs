using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

/// <summary>资产折旧服务（三路：手动 Run/Post、Worker 备草稿、结账钩子 Accrue，spec §3.2）。仿 FxRevaluationService 直建凭证。</summary>
public sealed class AssetDepreciationService : IAssetDepreciationService
{
    internal IJournalEntryService Journal => _journal;
    internal bool Owns(CP6Context db) => ReferenceEquals(_db, db);
    private readonly CP6Context _db;
    private readonly IDepreciationCalculator _calc;
    private readonly IJournalEntryService _journal;
    private readonly IFiscalPeriodService _periods;
    private readonly IFinSequenceService _seq;

    public AssetDepreciationService(CP6Context db, IDepreciationCalculator calc, IJournalEntryService journal,
        IFiscalPeriodService periods, IFinSequenceService seq)
    {
        _db = db; _calc = calc; _journal = journal; _periods = periods; _seq = seq;
    }

    // ── 资格集（spec §3.2 计提资格，期 P）──
    private async Task<List<AssetCard>> EligibleAsync(string periodYm)
    {
        var doneCardIds = await (from de in _db.DepreciationEntries
                                 join run in _db.DepreciationRuns on de.RunId equals run.Id
                                 where run.Status != DepreciationRunStatus.Reversed
                                       && run.PeriodYearMonth == periodYm
                                 select de.AssetCardId).Distinct().ToListAsync();

        var cards = await _db.AssetCards
            .Where(c => c.Status == AssetStatus.InUse
                        && c.DepreciationStartPeriod != null
                        && string.Compare(c.DepreciationStartPeriod, periodYm) <= 0
                        && c.AccumulatedDepreciation < c.OriginalValue - c.SalvageValue
                        && !doneCardIds.Contains(c.Id))
            .ToListAsync();
        return cards;
    }

    private async Task<Guid?> DeriveCostCenterAsync(AssetCard card)
    {
        if (!card.CostCenterId.HasValue && !card.MachineId.HasValue) return null;
        if (_db.Database.IsNpgsql() && await FinanceLegacyMasterGateV1.Registered(_db,FinanceMasterRulesV1.Center))
            throw new Erp.OrderPriceCorrectionException("COST_CENTER_VERSION_REQUIRED",422);
        if (card.CostCenterId is Guid explicitCenter)
        {
            if (!await _db.CostCenters.AnyAsync(c => c.Id == explicitCenter && c.IsActive))
                throw new Erp.OrderPriceCorrectionException("CENTER_NOT_AVAILABLE",422);
            return explicitCenter;
        }
        if (card.MachineId is Guid machine)
        {
            var matches = await _db.CostCenters.Where(c => c.LinkMachineId == machine.ToString() && c.IsActive)
                .Select(c => c.Id).Take(2).ToArrayAsync();
            if (matches.Length > 1) throw new Erp.OrderPriceCorrectionException("MACHINE_INTERVAL_CONFLICT",422);
            return matches.Length == 1 ? matches[0] : null;
        }
        return null;
    }

    private async Task<DepreciationEntry> BuildEntryAsync(AssetCard card, AssetCategory cat, Guid periodId, string periodYm)
    {
        int Y = (int)Math.Ceiling(card.UsefulLifeMonths / 12.0);
        int y = card.DepreciatedPeriods / 12 + 1;
        decimal nbvYearStart = Y <= 0 ? card.NetBookValue
            : card.OriginalValue * (decimal)Math.Pow((double)(1m - 2m / Math.Max(Y, 1)), Math.Max(y - 1, 0));

        var input = new DepreciationCalcInput
        {
            Method = card.Method, OriginalValue = card.OriginalValue, SalvageValue = card.SalvageValue,
            UsefulLifeMonths = card.UsefulLifeMonths, DepreciatedPeriods = card.DepreciatedPeriods,
            AccumulatedBefore = card.AccumulatedDepreciation, NetBookValueAtYearStart = nbvYearStart,
            TotalWorkload = card.TotalWorkload, WorkloadThisPeriod = null,
        };
        decimal amount = card.Method == DepreciationMethod.UnitsOfProduction ? 0m : _calc.PeriodAmount(input);

        var expAcc = card.DeprecExpenseAccountId ?? cat.DeprecExpenseAccountId;
        return new DepreciationEntry
        {
            Id = Guid.NewGuid(), AssetCardId = card.Id, FiscalPeriodId = periodId, Method = card.Method,
            DepreciationAmount = amount,
            OpeningAccumulated = card.AccumulatedDepreciation, ClosingAccumulated = card.AccumulatedDepreciation + amount,
            OpeningNetValue = card.NetBookValue, ClosingNetValue = card.NetBookValue - amount,
            DeprecExpenseAccountId = expAcc, AccumDeprecAccountId = cat.AccumDeprecAccountId,
            CostCenterId = await DeriveCostCenterAsync(card),
            WorkloadThisPeriod = null,
        };
    }

    public Task<FinResult> RunAsync(Guid periodId, string userId, DepreciationRunMode mode) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, async () =>
            await RunCoreAsync(await FiscalPeriodWriteGateV1.ForIdAsync(_db, periodId), userId, mode));

    private async Task<FinResult> RunCoreAsync(FiscalPeriod? period, string userId, DepreciationRunMode mode, bool duringClose = false)
    {
        if (await AssetControlGateV1.Registered(_db)) return FinResult.Fail(AssetControlGateV1.Required);
        var purpose = duringClose ? FiscalPeriodWriteGateV1.Purpose.CloseDepreciation : FiscalPeriodWriteGateV1.Purpose.Ordinary;
        if (period == null || !FiscalPeriodWriteGateV1.Check(period, purpose: purpose).Ok) return FinResult.Fail("FA007");
        var periodId = period.Id;
        var ym = $"{period.Year:D4}-{period.Month:D2}";

        bool batchExists = await _db.DepreciationRuns.AnyAsync(r => r.FiscalPeriodId == periodId
            && r.RunMode != DepreciationRunMode.DisposalFinal && r.Status != DepreciationRunStatus.Reversed);
        if (batchExists) return FinResult.Fail("FA003");

        var cards = await EligibleAsync(ym);
        var catIds = cards.Select(c => c.CategoryId).Distinct().ToList();
        var cats = await _db.AssetCategories.Where(c => catIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);

        var run = new DepreciationRun
        {
            Id = Guid.NewGuid(), No = await _seq.NextAsync("DEP", new DateTime(period.Year, period.Month, 1)),
            FiscalPeriodId = periodId, PeriodYearMonth = ym, Status = DepreciationRunStatus.Draft, RunMode = mode,
            RunAt = DateTime.Now, RunBy = userId,
        };
        var entries = new List<DepreciationEntry>();
        decimal total = 0m;
        foreach (var card in cards)
        {
            if (!cats.TryGetValue(card.CategoryId, out var cat)) return FinResult.Fail("FA001");
            DepreciationEntry entry;
            try { entry = await BuildEntryAsync(card,cat,periodId,ym); }
            catch (Erp.OrderPriceCorrectionException error) { return FinResult.Fail(error.Message); }
            entry.RunId = run.Id;
            entries.Add(entry);
            total += entry.DepreciationAmount;
        }
        _db.DepreciationEntries.AddRange(entries);
        run.TotalAmount = total;
        run.AssetCount = cards.Count;
        _db.DepreciationRuns.Add(run);
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public async Task<List<DepreciationEntryDto>> PreviewAsync(Guid periodId)
    {
        var period = await _db.FiscalPeriods.FindAsync(periodId);
        if (period == null) return new();
        var ym = $"{period.Year:D4}-{period.Month:D2}";
        var cards = await EligibleAsync(ym);
        var catIds = cards.Select(c => c.CategoryId).Distinct().ToList();
        var cats = await _db.AssetCategories.Where(c => catIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        var list = new List<DepreciationEntryDto>();
        foreach (var card in cards)
        {
            if (!cats.TryGetValue(card.CategoryId, out var cat)) continue;
            var e = await BuildEntryAsync(card, cat, periodId, ym);
            list.Add(new DepreciationEntryDto
            {
                AssetCardId = card.Id, AssetNo = card.AssetNo, AssetName = card.Name, Method = card.Method,
                DepreciationAmount = e.DepreciationAmount, OpeningAccumulated = e.OpeningAccumulated,
                ClosingAccumulated = e.ClosingAccumulated, DeprecExpenseAccountId = e.DeprecExpenseAccountId,
                AccumDeprecAccountId = e.AccumDeprecAccountId, CostCenterId = e.CostCenterId,
                WorkloadThisPeriod = null,
            });
        }
        return list;
    }

    public Task<FinResult> PostAsync(Guid runId, string userId) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, async () =>
            await PostCoreAsync(await _db.DepreciationRuns.FindAsync(runId), userId));

    private async Task<FinResult> PostCoreAsync(DepreciationRun? run, string userId, FiscalPeriod? held = null,
        Func<JournalEntry, Task<FinResult>>? postForClose = null)
    {
        if (await AssetControlGateV1.Registered(_db)) return FinResult.Fail(AssetControlGateV1.Required);
        if (run == null) return FinResult.Fail("FA006");
        if (run.Status != DepreciationRunStatus.Draft) return FinResult.Fail("FA009");
        if (run.JournalEntryId != null) return FinResult.Pass();

        var entries = await _db.DepreciationEntries.Where(e => e.RunId == run.Id).ToListAsync();
        if (entries.Any(e => e.Method == DepreciationMethod.UnitsOfProduction && e.WorkloadThisPeriod == null))
            return FinResult.Fail("FA008");

        var period = held ?? await FiscalPeriodWriteGateV1.ForIdAsync(_db, run.FiscalPeriodId);
        if (period is null || period.Id != run.FiscalPeriodId) return FinResult.Fail("FA007");
        var purpose = postForClose is null ? FiscalPeriodWriteGateV1.Purpose.Ordinary : FiscalPeriodWriteGateV1.Purpose.CloseDepreciation;
        var admission = FiscalPeriodWriteGateV1.Check(period, purpose: purpose);
        if (!admission.Ok) return admission;
        var voucherDate = period.PeriodEnd;

        // 汇总凭证：借方按 (费用科目, 成本中心) 分组分行；贷方按累计折旧科目分组
        var lines = new List<JournalLine>();
        int lineNo = 1;
        foreach (var g in entries.Where(e => e.DepreciationAmount > 0m)
                     .GroupBy(e => new { e.DeprecExpenseAccountId, e.CostCenterId }))
            lines.Add(new JournalLine
            {
                LineNo = lineNo++, AccountId = g.Key.DeprecExpenseAccountId,
                Debit = g.Sum(e => e.DepreciationAmount), Credit = 0m, CostCenterId = g.Key.CostCenterId,
            });
        foreach (var g in entries.Where(e => e.DepreciationAmount > 0m).GroupBy(e => e.AccumDeprecAccountId))
            lines.Add(new JournalLine
            {
                LineNo = lineNo++, AccountId = g.Key, Debit = 0m, Credit = g.Sum(e => e.DepreciationAmount),
            });

        if (lines.Count > 0)
        {
            var je = new JournalEntry
            {
                Id = Guid.NewGuid(), VoucherDate = voucherDate, Source = VoucherSource.Depreciation,
                SourceDocNo = run.No, Description = $"月末折旧 {run.PeriodYearMonth}", Lines = lines,
            };
            var post = await (postForClose ?? _journal.AutoPostAsync)(je);
            if (!post.Ok) return post;
            run.JournalEntryId = je.Id;
        }

        var cardIds = entries.Select(e => e.AssetCardId).ToList();
        var cards = await _db.AssetCards.Where(c => cardIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        foreach (var e in entries)
        {
            if (!cards.TryGetValue(e.AssetCardId, out var card)) continue;
            card.AccumulatedDepreciation += e.DepreciationAmount;
            card.DepreciatedPeriods += 1;
            if (card.AccumulatedDepreciation >= card.OriginalValue - card.SalvageValue)
                card.Status = AssetStatus.FullyDepreciated;
        }
        run.Status = DepreciationRunStatus.Posted;
        run.PostedAt = DateTime.Now;
        run.PostedBy = userId;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public Task<FinResult> ReverseAsync(Guid runId, string userId, string reason) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => ReverseCoreAsync(runId, userId, reason));

    private async Task<FinResult> ReverseCoreAsync(Guid runId, string userId, string reason)
    {
        if (await AssetControlGateV1.Registered(_db)) return FinResult.Fail(AssetControlGateV1.Required);
        var run = await _db.DepreciationRuns.FindAsync(runId);
        if (run == null) return FinResult.Fail("FA006");
        if (run.Status != DepreciationRunStatus.Posted) return FinResult.Fail("FA009");
        if (run.RunMode == DepreciationRunMode.DisposalFinal) return FinResult.Fail("FA011");
        var admission = FiscalPeriodWriteGateV1.Check(await FiscalPeriodWriteGateV1.ForIdAsync(_db, run.FiscalPeriodId));
        if (!admission.Ok) return admission;

        var entries = await _db.DepreciationEntries.Where(e => e.RunId == runId).ToListAsync();
        var cardIds = entries.Select(e => e.AssetCardId).ToList();
        bool anyDisposed = await _db.AssetDisposals.AnyAsync(d => cardIds.Contains(d.AssetCardId)
            && d.Status != AssetDisposalStatus.Reversed);
        if (anyDisposed) return FinResult.Fail("FA011");

        if (run.JournalEntryId != null)
        {
            var rev = await _journal.ReverseAsync(run.JournalEntryId.Value, userId, reason, autoPost: true);
            if (!rev.Ok) return rev;
        }
        var cards = await _db.AssetCards.Where(c => cardIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        foreach (var e in entries)
        {
            if (!cards.TryGetValue(e.AssetCardId, out var card)) continue;
            card.AccumulatedDepreciation -= e.DepreciationAmount;
            card.DepreciatedPeriods -= 1;
            if (card.Status == AssetStatus.FullyDepreciated
                && card.AccumulatedDepreciation < card.OriginalValue - card.SalvageValue)
                card.Status = AssetStatus.InUse;
        }
        run.Status = DepreciationRunStatus.Reversed;
        run.ReversedAt = DateTime.Now;
        run.ReversedBy = userId;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public Task<FinResult> SetWorkloadAsync(Guid entryId, decimal workload) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => SetWorkloadCoreAsync(entryId, workload));

    private async Task<FinResult> SetWorkloadCoreAsync(Guid entryId, decimal workload)
    {
        if (await AssetControlGateV1.Registered(_db)) return FinResult.Fail(AssetControlGateV1.Required);
        var entry = await _db.DepreciationEntries.FindAsync(entryId);
        if (entry == null) return FinResult.Fail("FA006");
        if (entry.Method != DepreciationMethod.UnitsOfProduction) return FinResult.Fail("FA008");
        var run = await _db.DepreciationRuns.FindAsync(entry.RunId);
        if (run == null || run.Status != DepreciationRunStatus.Draft) return FinResult.Fail("FA009");
        var card = await _db.AssetCards.FindAsync(entry.AssetCardId);
        if (card == null) return FinResult.Fail("FA006");
        if (card.TotalWorkload is null or <= 0m) return FinResult.Fail("FA008");
        var admission = FiscalPeriodWriteGateV1.Check(await FiscalPeriodWriteGateV1.ForIdAsync(_db, run.FiscalPeriodId));
        if (!admission.Ok) return admission;

        var amount = _calc.PeriodAmount(new DepreciationCalcInput
        {
            Method = DepreciationMethod.UnitsOfProduction, OriginalValue = card.OriginalValue,
            SalvageValue = card.SalvageValue, UsefulLifeMonths = card.UsefulLifeMonths,
            DepreciatedPeriods = card.DepreciatedPeriods, AccumulatedBefore = card.AccumulatedDepreciation,
            TotalWorkload = card.TotalWorkload, WorkloadThisPeriod = workload,
        });
        entry.WorkloadThisPeriod = workload;
        entry.DepreciationAmount = amount;
        entry.ClosingAccumulated = entry.OpeningAccumulated + amount;
        entry.ClosingNetValue = entry.OpeningNetValue - amount;
        run.TotalAmount = await _db.DepreciationEntries.Where(e => e.RunId == run.Id && e.Id != entry.Id)
            .SumAsync(e => e.DepreciationAmount) + amount;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public Task<FinResult> AccrueAsync(Guid periodId, string userId) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, async () =>
            await AccrueCoreAsync(await FiscalPeriodWriteGateV1.ForIdAsync(_db, periodId), userId, null));

    internal Task<FinResult> AccrueForCloseAsync(FiscalPeriod period, string userId, Func<JournalEntry, Task<FinResult>> post) =>
        AccrueCoreAsync(period, userId, post);

    private async Task<FinResult> AccrueCoreAsync(FiscalPeriod? period, string userId, Func<JournalEntry, Task<FinResult>>? postForClose)
    {
        if (await AssetControlGateV1.Registered(_db)) return FinResult.Fail(AssetControlGateV1.Required);
        if (period is null) return FinResult.Fail("FA007");
        var periodId = period.Id;
        var batch = await _db.DepreciationRuns
            .Where(r => r.FiscalPeriodId == periodId && r.RunMode != DepreciationRunMode.DisposalFinal
                        && r.Status != DepreciationRunStatus.Reversed)
            .OrderByDescending(r => r.RunAt).FirstOrDefaultAsync();

        if (batch is { Status: DepreciationRunStatus.Posted }) return FinResult.Pass();
        if (batch is { Status: DepreciationRunStatus.Draft })
            return await PostCoreAsync(batch, userId, period, postForClose);

        var run = await RunCoreAsync(period, userId, DepreciationRunMode.CloseHook, postForClose is not null);
        if (!run.Ok) return run;
        var created = await _db.DepreciationRuns.FirstAsync(r => r.FiscalPeriodId == periodId
            && r.RunMode == DepreciationRunMode.CloseHook && r.Status == DepreciationRunStatus.Draft);
        return await PostCoreAsync(created, userId, period, postForClose);
    }

    public async Task<FinResult> PreCloseWorkloadCheckAsync(Guid periodId)
    {
        if (await AssetControlGateV1.Registered(_db)) return FinResult.Fail(AssetControlGateV1.Required);
        var period = await _db.FiscalPeriods.FindAsync(periodId);
        if (period == null) return FinResult.Fail("FA007");
        var ym = $"{period.Year:D4}-{period.Month:D2}";
        var eligible = await EligibleAsync(ym);
        bool anyMissing = eligible.Any(c => c.Method == DepreciationMethod.UnitsOfProduction);
        return anyMissing ? FinResult.Fail("FA008") : FinResult.Pass();
    }

    public Task<DisposalFinalResult> AccrueDisposalFinalAsync(Guid assetCardId, Guid periodId, string userId) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => AccrueDisposalFinalCoreAsync(assetCardId, periodId, userId),
            result => result.Ok);

    private async Task<DisposalFinalResult> AccrueDisposalFinalCoreAsync(Guid assetCardId, Guid periodId, string userId)
    {
        if (await AssetControlGateV1.Registered(_db)) return new() { Ok = false, Code = AssetControlGateV1.Required };
        var period = await FiscalPeriodWriteGateV1.ForIdAsync(_db, periodId);
        if (period == null || !FiscalPeriodWriteGateV1.Check(period).Ok) return new() { Ok = false, Code = "FA007" };
        var ym = $"{period.Year:D4}-{period.Month:D2}";

        bool already = await (from de in _db.DepreciationEntries
                              join r in _db.DepreciationRuns on de.RunId equals r.Id
                              where de.AssetCardId == assetCardId && r.PeriodYearMonth == ym
                                    && r.Status != DepreciationRunStatus.Reversed
                              select de.Id).AnyAsync();
        if (already) return new() { Ok = true, Skipped = true };

        var card = await _db.AssetCards.FindAsync(assetCardId);
        if (card == null) return new() { Ok = false, Code = "FA006" };
        var cat = await _db.AssetCategories.FindAsync(card.CategoryId);
        if (cat == null) return new() { Ok = false, Code = "FA001" };
        DepreciationEntry entry;
        try { entry = await BuildEntryAsync(card,cat,periodId,ym); }
        catch (Erp.OrderPriceCorrectionException error) { return new() { Ok=false, Code=error.Message }; }
        if (card.Method == DepreciationMethod.UnitsOfProduction)
            entry.DepreciationAmount = 0m;

        var run = new DepreciationRun
        {
            Id = Guid.NewGuid(), No = await _seq.NextAsync("DEP", new DateTime(period.Year, period.Month, 1)),
            FiscalPeriodId = periodId, PeriodYearMonth = ym, Status = DepreciationRunStatus.Draft,
            RunMode = DepreciationRunMode.DisposalFinal, AssetCount = 1, TotalAmount = entry.DepreciationAmount,
            RunAt = DateTime.Now, RunBy = userId,
        };
        entry.RunId = run.Id;
        _db.DepreciationRuns.Add(run);
        _db.DepreciationEntries.Add(entry);
        await _db.SaveChangesAsync();

        var post = await PostCoreAsync(run, userId, period);
        if (!post.Ok) return new() { Ok = false, Code = post.Code };
        return new() { Ok = true, RunId = run.Id, DeprecEntryId = entry.Id, Amount = entry.DepreciationAmount };
    }

    public async Task<List<DepreciationScheduleRow>> GetScheduleAsync(Guid assetCardId)
    {
        var card = await _db.AssetCards.FindAsync(assetCardId);
        var rows = new List<DepreciationScheduleRow>();
        if (card == null || string.IsNullOrEmpty(card.DepreciationStartPeriod)) return rows;

        decimal accum = card.AccumulatedDepreciation;
        int done = card.DepreciatedPeriods;
        var ym = DateTime.ParseExact(card.DepreciationStartPeriod + "-01", "yyyy-MM-dd", null).AddMonths(done);
        decimal cap = card.OriginalValue - card.SalvageValue;
        int Y = (int)Math.Ceiling(card.UsefulLifeMonths / 12.0);
        for (int i = 1; i <= 600 && accum < cap; i++)
        {
            int y = done / 12 + 1;
            decimal nbvYearStart = Y <= 0 ? card.OriginalValue - accum
                : card.OriginalValue * (decimal)Math.Pow((double)(1m - 2m / Math.Max(Y, 1)), Math.Max(y - 1, 0));
            decimal amount = card.Method == DepreciationMethod.UnitsOfProduction ? 0m : _calc.PeriodAmount(new DepreciationCalcInput
            {
                Method = card.Method, OriginalValue = card.OriginalValue, SalvageValue = card.SalvageValue,
                UsefulLifeMonths = card.UsefulLifeMonths, DepreciatedPeriods = done, AccumulatedBefore = accum,
                NetBookValueAtYearStart = nbvYearStart, TotalWorkload = card.TotalWorkload, WorkloadThisPeriod = null,
            });
            if (amount <= 0m) break;
            accum += amount; done += 1;
            rows.Add(new DepreciationScheduleRow
            {
                PeriodIndex = i, YearMonth = ym.ToString("yyyy-MM"),
                Amount = amount, Accumulated = accum, NetValue = card.OriginalValue - accum,
            });
            ym = ym.AddMonths(1);
        }
        return rows;
    }
}
