using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

/// <summary>
/// 记账凭证服务实现（章01 §5/§6）。
/// 错误码：101 至少两行 / 102 金额为负 / 103 非借贷二选一 / 104 非末级 / 105 已停用 /
/// 106 缺往来单位 / 107 借贷不平 / 108 科目不存在 / 110 仅待复核可过账 / 111 制单≠过账 /
/// 112 期间已结 / 113 手工不可直过 / 114 仅草稿可提交 / 115 仅待复核可驳回 / 130 凭证不存在。
/// </summary>
public class JournalEntryService : IJournalEntryService
{
    private readonly CP6Context _db;
    private readonly IFiscalPeriodService _period;
    private readonly IFinSequenceService _seq;
    private const string SeqKey = "GL";
    private const string SystemUser = "SYSTEM";

    public JournalEntryService(CP6Context db, IFiscalPeriodService period, IFinSequenceService seq)
    {
        _db = db;
        _period = period;
        _seq = seq;
    }

    internal bool Owns(CP6Context context) => ReferenceEquals(_db, context)
        && _period is FiscalPeriodService period && period.Owns(context)
        && _seq is FinSequenceService sequence && sequence.Owns(context);

    public Task<JournalEntry?> GetAsync(Guid id) =>
        _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id);

    public async Task<List<JournalEntry>> ListAsync(Guid? periodId = null, JournalStatus? status = null)
    {
        var q = _db.JournalEntries.Include(x => x.Lines).AsQueryable();
        if (periodId is Guid pid) q = q.Where(x => x.PeriodId == pid);
        if (status is JournalStatus s) q = q.Where(x => x.Status == s);
        return await q.OrderByDescending(x => x.VoucherDate).ThenByDescending(x => x.No).ToListAsync();
    }

    public async Task<Guid> CreateDraftAsync(JournalEntry entry, string makerId, Guid? makerUserId = null)
    {
        var result = await FiscalPeriodWriteGateV1.InTransactionAsync(_db, async () =>
        {
            var period = await FiscalPeriodWriteGateV1.ForDateAsync(_db, entry.VoucherDate);
            var admission = FiscalPeriodWriteGateV1.Check(period, entry.VoucherDate,
                FiscalPeriodWriteGateV1.Purpose.LegacyJournalDraftSubmission);
            if (!admission.Ok) return admission;
            if (await BudgetApprovalGateV1.Registered(_db, default))
            {
                entry.Source = VoucherSource.Manual;
                entry.SourceDocNo = null;
                entry.AutoPosted = false;
                entry.ReverseOfId = null;
                entry.ReversedById = null;
            }
            await SaveDraftAsync(entry, makerId, makerUserId, period!.Id);
            return FinResult.Pass();
        });
        if (!result.Ok) throw new FiscalPeriodWriteRejectedException(result);
        return entry.Id;
    }

    private async Task SaveDraftAsync(JournalEntry entry, string makerId, Guid? makerUserId, Guid periodId)
    {
        entry.Id = entry.Id == Guid.Empty ? Guid.NewGuid() : entry.Id;
        entry.Status = JournalStatus.Draft;
        entry.MakerId = makerId;
        entry.MakerAt = DateTime.Now;

        entry.PeriodId = periodId;
        entry.No = await _seq.NextAsync(SeqKey, entry.VoucherDate);

        NormalizeLines(entry);
        entry.Creator = makerId;
        entry.CreateDate = DateTime.Now;
        _db.JournalEntries.Add(entry);
        if (_db.Database.IsNpgsql())
            _db.Entry(entry).Property<Guid?>(CorePostgreSqlModelConfiguration.JournalMakerUserId).CurrentValue = makerUserId;
        await _db.SaveChangesAsync();
    }

    public Task<FinResult> SubmitForReviewAsync(Guid entryId) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => SubmitCoreAsync(entryId));

    private async Task<FinResult> SubmitCoreAsync(Guid entryId)
    {
        var e = await GetAsync(entryId);
        if (e == null) return FinResult.Fail("E-FIN-130");
        if (e.Status != JournalStatus.Draft) return FinResult.Fail("E-FIN-114");
        if (await BudgetApprovalGateV1.Registered(_db, default) &&
            (e.Source != VoucherSource.Manual || e.AutoPosted || e.ReverseOfId != null || e.ReversedById != null))
            return FinResult.Fail("BUDGET_SOURCE_UNPROVEN");
        var admission = await CheckExistingPeriodAsync(e, FiscalPeriodWriteGateV1.Purpose.LegacyJournalDraftSubmission);
        if (!admission.Ok) return admission;

        var v = await ValidateAsync(e);
        if (!v.Ok) return v;

        e.Status = JournalStatus.PendingReview;
        e.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public Task<FinResult> PostAsync(Guid entryId, string checkerId, Guid? checkerUserId = null) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => PostCoreAsync(entryId, checkerId, checkerUserId));

    private async Task<FinResult> PostCoreAsync(Guid entryId, string checkerId, Guid? checkerUserId)
    {
        var e = await GetAsync(entryId);
        if (e == null) return FinResult.Fail("E-FIN-130");
        if (e.Status != JournalStatus.PendingReview) return FinResult.Fail("E-FIN-110");
        if (!await CanCheckAsync(e, checkerId, checkerUserId)) return FinResult.Fail("E-FIN-111");
        var admission = await CheckExistingPeriodAsync(e);
        if (!admission.Ok) return admission;

        var v = await ValidateAsync(e);                                          // 过账前再校一次借贷恒等
        if (!v.Ok) return v;

        var guard = await BankReconGuard.CheckPostingAsync(_db, e);
        if (!guard.Ok) return guard;

        var budgetGuard = await BudgetPostingGuardV1.Check(_db, e, manual: true);
        if (!budgetGuard.Ok) return budgetGuard;

        e.Status = JournalStatus.Posted;
        e.CheckerId = checkerId;
        e.CheckerAt = DateTime.Now;
        e.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    private async Task<bool> CanCheckAsync(JournalEntry entry, string checkerId, Guid? checkerUserId)
    {
        if (!_db.Database.IsNpgsql()) return entry.MakerId != checkerId;
        if (checkerUserId == Guid.Empty) return false;
        var maker = _db.Entry(entry).Property<Guid?>(CorePostgreSqlModelConfiguration.JournalMakerUserId).CurrentValue;
        if (maker is Guid makerUserId) return checkerUserId.HasValue && makerUserId != checkerUserId.Value;

        // Legacy makers are stored as display names or account IDs. Keep their text and
        // compare it with the actual checker's account in this tenant.
        if (entry.MakerId == checkerId) return false;
        if (checkerUserId is not Guid checker) return true;
        if (entry.MakerId == checker.ToString("D")) return false;
        return await _db.Sys_Users.AsNoTracking().Where(user => user.Id == checker)
            .Select(user => (bool?)(user.UserName != entry.MakerId)).SingleOrDefaultAsync() == true;
    }

    public Task<FinResult> AutoPostAsync(JournalEntry entry) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => AutoPostCoreAsync(entry, null));

    internal Task<FinResult> AutoPostGeneratedAsync(JournalEntry entry, FinBizEvent original, PostingRule rule, bool subcontract) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => AutoPostCoreAsync(entry, null, subcontract
            ? FiscalPeriodWriteGateV1.Purpose.LegacySubcontractCostDate
            : FiscalPeriodWriteGateV1.Purpose.Ordinary, original, rule));

    internal Task<FinResult> AutoPostAdmittedAsync(JournalEntry entry, PeriodCloseService.AdmittedJournalEffect effect) =>
        AutoPostCoreAsync(entry, effect);

    private async Task<FinResult> AutoPostCoreAsync(JournalEntry entry, PeriodCloseService.AdmittedJournalEffect? effect,
        FiscalPeriodWriteGateV1.Purpose purpose = FiscalPeriodWriteGateV1.Purpose.Ordinary,
        FinBizEvent? original = null, PostingRule? rule = null)
    {
        if (entry.Source == VoucherSource.Manual) return FinResult.Fail("E-FIN-113");  // 手工不可直过
        if (!Enum.IsDefined(entry.Source)) return FinResult.Fail("GL_SOURCE_CONTRACT_UNPROVEN");

        entry.Id = entry.Id == Guid.Empty ? Guid.NewGuid() : entry.Id;
        FiscalPeriod? period;
        if (effect is null)
            period = await FiscalPeriodWriteGateV1.ForDateAsync(_db, entry.VoucherDate);
        else if (!effect.TryTake(_db, entry))
            return FinResult.Fail("E-FIN-112");
        else
            period = effect.Period;
        if (period is null) return FiscalPeriodWriteGateV1.Check(null);
        entry.PeriodId = period.Id;
        NormalizeLines(entry);

        var v = await ValidateAsync(entry);
        if (!v.Ok) return v;
        var admission = FiscalPeriodWriteGateV1.Check(period, entry.VoucherDate, effect?.Purpose ?? purpose);
        if (!admission.Ok) return admission;

        var guard = await BankReconGuard.CheckPostingAsync(_db, entry);
        if (!guard.Ok) return guard;

        var budgetGuard = await BudgetPostingGuardV1.Check(_db, entry, manual: false,
            generated: original, rule: rule, admitted: effect, writer: this);
        if (!budgetGuard.Ok) return budgetGuard;

        if (string.IsNullOrEmpty(entry.No)) entry.No = await _seq.NextAsync(SeqKey, entry.VoucherDate);

        entry.Status = JournalStatus.Posted;
        entry.AutoPosted = true;
        entry.MakerId = SystemUser;
        entry.CheckerId = SystemUser;
        var now = DateTime.Now;
        entry.MakerAt = now;
        entry.CheckerAt = now;
        entry.Creator = SystemUser;
        entry.CreateDate = DateTime.Now;
        _db.JournalEntries.Add(entry);
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public Task<FinResult> RejectAsync(Guid entryId, string reason) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => RejectCoreAsync(entryId, reason));

    private async Task<FinResult> RejectCoreAsync(Guid entryId, string reason)
    {
        var e = await GetAsync(entryId);
        if (e == null) return FinResult.Fail("E-FIN-130");
        if (e.Status != JournalStatus.PendingReview) return FinResult.Fail("E-FIN-115");
        var admission = await CheckExistingPeriodAsync(e);
        if (!admission.Ok) return admission;

        e.Status = JournalStatus.Rejected;
        e.RejectReason = reason;
        e.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public Task<FinResult> ReverseAsync(Guid entryId, string makerId, string reason, bool autoPost = false, Guid? makerUserId = null) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => ReverseCoreAsync(entryId, makerId, reason, autoPost, makerUserId));

    private async Task<FinResult> ReverseCoreAsync(Guid entryId, string makerId, string reason, bool autoPost, Guid? makerUserId)
    {
        var registered = await BudgetApprovalGateV1.Registered(_db, default);
        if (registered)
        {
            var locked = await _db.Database.SqlQuery<Guid>($"""
                SELECT "Id" AS "Value" FROM public."Fin_JournalEntry"
                WHERE "TenantId"={_db.CurrentTenantId} AND "Id"={entryId} FOR UPDATE
                """).ToArrayAsync();
            if (locked.Length != 1) return FinResult.Fail("E-FIN-130");
        }
        var origin = await GetAsync(entryId);
        if (origin == null) return FinResult.Fail("E-FIN-130");
        if (origin.Status != JournalStatus.Posted) return FinResult.Fail("E-FIN-120");   // 只有已过账可红冲
        var revGuard = await BankReconGuard.CheckReversalAsync(_db, origin);
        if (!revGuard.Ok) return revGuard;
        var admission = await CheckExistingPeriodAsync(origin);
        if (!admission.Ok) return admission;

        var now = DateTime.Now;
        var reversal = new JournalEntry
        {
            Id = Guid.NewGuid(),
            VoucherDate = origin.VoucherDate,
            PeriodId = origin.PeriodId,
            No = registered ? string.Empty : await _seq.NextAsync(SeqKey, origin.VoucherDate),
            Source = VoucherSource.Reversal,
            SourceDocNo = origin.No,
            ReverseOfId = origin.Id,
            Description = $"红冲 {origin.No}：{reason}",
            // ★ 红冲跟随触发源：系统触发自动过账，手工触发走复核（与正向凭证同一原则）
            Status = autoPost ? JournalStatus.Posted : JournalStatus.PendingReview,
            AutoPosted = autoPost,
            MakerId = autoPost ? SystemUser : makerId,
            MakerAt = now,
            CheckerId = autoPost ? SystemUser : null,
            CheckerAt = autoPost ? now : null,
            Creator = makerId,
            CreateDate = now,
            Lines = origin.Lines.Select(l => new JournalLine
            {
                AccountId = l.AccountId,
                Debit = l.Credit,      // ← 借贷对调
                Credit = l.Debit,
                PartnerId = l.PartnerId,
                CostObjectType = l.CostObjectType,
                CostObjectId = l.CostObjectId,
                CostCenterId = l.CostCenterId,
                CurrencyCd = l.CurrencyCd,
                FxRate = l.FxRate,
                OrigAmount = l.OrigAmount,
                Memo = l.Memo,
            }).ToList(),
        };
        NormalizeLines(reversal);
        if (registered && !await BudgetPostingGuardV1.CanStartReversal(_db, reversal))
            return FinResult.Fail("BUDGET_MIRROR_UNPROVEN");
        if (autoPost)
        {
            var budgetGuard = await BudgetPostingGuardV1.Check(_db, reversal, manual: false, creatingMirror: true);
            if (!budgetGuard.Ok) return budgetGuard;
        }

        if (registered) reversal.No = await _seq.NextAsync(SeqKey, origin.VoucherDate);
        origin.ReversedById = reversal.Id;
        origin.Status = JournalStatus.Reversed;
        origin.ModifyDate = now;
        _db.JournalEntries.Add(reversal);
        if (!autoPost && _db.Database.IsNpgsql())
            _db.Entry(reversal).Property<Guid?>(CorePostgreSqlModelConfiguration.JournalMakerUserId).CurrentValue = makerUserId;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    private async Task<FinResult> CheckExistingPeriodAsync(JournalEntry entry,
        FiscalPeriodWriteGateV1.Purpose purpose = FiscalPeriodWriteGateV1.Purpose.Ordinary)
    {
        var period = await FiscalPeriodWriteGateV1.ForIdAsync(_db, entry.PeriodId);
        return period is null ? FinResult.Fail("E-FIN-112") : FiscalPeriodWriteGateV1.Check(period, entry.VoucherDate, purpose);
    }

    /// <summary>给分录补行号并挂上头 Id。</summary>
    private static void NormalizeLines(JournalEntry entry)
    {
        var n = 1;
        foreach (var l in entry.Lines)
        {
            if (l.LineNo == 0) l.LineNo = n;
            l.EntryId = entry.Id;
            n++;
        }
    }

    /// <summary>加载分录所引科目后做完整校验。</summary>
    private async Task<FinResult> ValidateAsync(JournalEntry e)
    {
        var ids = e.Lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await _db.GlAccounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id);
        return ValidateBalance(e, accounts);
    }

    /// <summary>
    /// ★铁律1：借贷恒等 + 科目合法性校验（纯函数，不碰 DB，便于单测）。decimal 比较防浮点误差。
    /// </summary>
    public static FinResult ValidateBalance(JournalEntry e, IReadOnlyDictionary<Guid, GlAccount> accounts)
    {
        if (e.Lines.Count < 2) return FinResult.Fail("E-FIN-101");

        foreach (var ln in e.Lines)
        {
            if (ln.Debit < 0 || ln.Credit < 0) return FinResult.Fail("E-FIN-102", ln.LineNo);
            if ((ln.Debit > 0) == (ln.Credit > 0)) return FinResult.Fail("E-FIN-103", ln.LineNo);  // 同>0 或 同=0 都不行

            if (!accounts.TryGetValue(ln.AccountId, out var acc)) return FinResult.Fail("E-FIN-108", ln.LineNo);
            if (!acc.IsLeaf) return FinResult.Fail("E-FIN-104", acc.Code);
            if (!acc.IsActive) return FinResult.Fail("E-FIN-105", acc.Code);
            if (acc.RequirePartner && string.IsNullOrEmpty(ln.PartnerId)) return FinResult.Fail("E-FIN-106", acc.Code);
        }

        var totalDebit = e.Lines.Sum(l => l.Debit);
        var totalCredit = e.Lines.Sum(l => l.Credit);
        if (totalDebit != totalCredit) return FinResult.Fail("E-FIN-107", totalDebit, totalCredit);   // ★借贷恒等

        return FinResult.Pass();
    }
}
