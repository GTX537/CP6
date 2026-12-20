using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

/// <summary>资产处置服务（出售/报废/转让/盘亏，经清理科目结转，spec §4）。仿 FxRevaluationService 直建凭证。</summary>
public sealed class AssetDisposalService : IAssetDisposalService
{
    private readonly CP6Context _db;
    private readonly IJournalEntryService _journal;
    private readonly IFiscalPeriodService _periods;
    private readonly IFinSequenceService _seq;
    private readonly IAssetDepreciationService _deprec;

    public AssetDisposalService(CP6Context db, IJournalEntryService journal, IFiscalPeriodService periods,
        IFinSequenceService seq, IAssetDepreciationService deprec)
    {
        _db = db; _journal = journal; _periods = periods; _seq = seq; _deprec = deprec;
    }

    private async Task<Guid?> RoleIdAsync(string role)
        => (await _db.GlAccounts.FirstOrDefaultAsync(a => a.Role == role && a.IsActive))?.Id;

    private async Task<(Guid? clearing, Guid? gainLoss)> ResolveAccountsAsync(AssetDisposalType type, decimal netGainLoss)
    {
        Guid? clearing = type == AssetDisposalType.InventoryLoss
            ? await RoleIdAsync("PENDING_PROPERTY_LOSS")
            : await RoleIdAsync("ASSET_CLEARING");
        Guid? gainLoss = type switch
        {
            AssetDisposalType.Sale or AssetDisposalType.Transfer => await RoleIdAsync("ASSET_DISPOSAL_PL"),
            AssetDisposalType.InventoryLoss => await RoleIdAsync("NON_OP_EXPENSE"),
            AssetDisposalType.Scrap => netGainLoss >= 0
                ? await RoleIdAsync("NON_OP_INCOME")
                : await RoleIdAsync("NON_OP_EXPENSE"),
            _ => null,
        };
        return (clearing, gainLoss);
    }

    public Task<FinResult> CreateAsync(AssetDisposal d, string userId) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => CreateCoreAsync(d));

    private async Task<FinResult> CreateCoreAsync(AssetDisposal d)
    {
        if (await AssetControlGateV1.Registered(_db)) return FinResult.Fail(AssetControlGateV1.Required);
        var card = await _db.AssetCards.FindAsync(d.AssetCardId);
        if (card == null) return FinResult.Fail("FA006");
        if (card.Status is not (AssetStatus.InUse or AssetStatus.FullyDepreciated)) return FinResult.Fail("FA002");
        if (await _db.AssetDisposals.AnyAsync(x => x.AssetCardId == d.AssetCardId && x.Status != AssetDisposalStatus.Reversed))
            return FinResult.Fail("FA002");
        var period = await FiscalPeriodWriteGateV1.ForIdAsync(_db, d.FiscalPeriodId);
        if (!FiscalPeriodWriteGateV1.Check(period, d.DisposalDate).Ok) return FinResult.Fail("FA007");
        if ((d.Proceeds > 0m || d.DisposalExpense > 0m) && d.ReceiptBankAccountId == null) return FinResult.Fail("FA010");
        if (_db.Database.IsNpgsql() && d.ReceiptBankAccountId is Guid bankAccountId
            && !await _db.GlAccounts.AnyAsync(a => a.Id == bankAccountId)) return FinResult.Fail("FA010");

        d.OriginalValue = card.OriginalValue;
        d.AccumulatedDepreciation = card.AccumulatedDepreciation;
        d.NetBookValue = card.OriginalValue - card.AccumulatedDepreciation;
        d.NetGainLoss = d.Proceeds - d.DisposalExpense - d.NetBookValue;

        var (clearing, gainLoss) = await ResolveAccountsAsync(d.DisposalType, d.NetGainLoss);
        if (clearing == null || gainLoss == null) return FinResult.Fail("FA001");
        d.ClearingAccountId = clearing.Value;
        d.GainLossAccountId = gainLoss.Value;

        if (_db.Database.IsNpgsql())
        {
            d.TenantId = _db.CurrentTenantId;
            d.PriorStatus = null;
            d.JournalEntryId = null;
            d.FinalDeprecEntryId = null;
            d.ConfirmedAt = null;
            d.ConfirmedBy = null;
            d.ReversedAt = null;
            d.ReversedBy = null;
        }
        d.Id = d.Id == Guid.Empty ? Guid.NewGuid() : d.Id;
        d.No = await _seq.NextAsync("FAD", d.DisposalDate);
        d.Status = AssetDisposalStatus.Draft;
        _db.AssetDisposals.Add(d);
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    // 处置结转凭证行（spec §5.2）
    private async Task<List<JournalLine>> BuildDisposalLinesAsync(AssetDisposal d, Guid assetAcc, Guid accumAcc)
    {
        var lines = new List<JournalLine>();
        int n = 1;
        void Add(Guid acc, decimal dr, decimal cr)
        {
            if (dr > 0m || cr > 0m) lines.Add(new JournalLine { LineNo = n++, AccountId = acc, Debit = dr, Credit = cr });
        }

        if (d.DisposalType == AssetDisposalType.InventoryLoss)
        {
            Add(accumAcc, d.AccumulatedDepreciation, 0m);
            Add(d.ClearingAccountId, d.NetBookValue, 0m);
            Add(assetAcc, 0m, d.OriginalValue);
            Add(d.GainLossAccountId, d.NetBookValue, 0m);
            Add(d.ClearingAccountId, 0m, d.NetBookValue);
            return lines;
        }

        Add(accumAcc, d.AccumulatedDepreciation, 0m);
        Add(d.ClearingAccountId, d.NetBookValue, 0m);
        Add(assetAcc, 0m, d.OriginalValue);
        if (d.Proceeds > 0m)
        {
            Add(d.ReceiptBankAccountId!.Value, d.Proceeds + d.TaxAmount, 0m);
            Add(d.ClearingAccountId, 0m, d.Proceeds);
            if (d.TaxAmount > 0m)
            {
                var vat = await RoleIdAsync("TAX_OUTPUT");
                if (vat == null) throw new InvalidOperationException("FA001");
                Add(vat.Value, 0m, d.TaxAmount);
            }
        }
        if (d.DisposalExpense > 0m)
        {
            Add(d.ClearingAccountId, d.DisposalExpense, 0m);
            Add(d.ReceiptBankAccountId!.Value, 0m, d.DisposalExpense);
        }
        if (d.NetGainLoss > 0m) { Add(d.ClearingAccountId, d.NetGainLoss, 0m); Add(d.GainLossAccountId, 0m, d.NetGainLoss); }
        else if (d.NetGainLoss < 0m) { Add(d.GainLossAccountId, -d.NetGainLoss, 0m); Add(d.ClearingAccountId, 0m, -d.NetGainLoss); }
        return lines;
    }

    public Task<FinResult> ConfirmAsync(Guid id, string userId) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => ConfirmCoreAsync(id, userId));

    private async Task<FinResult> ConfirmCoreAsync(Guid id, string userId)
    {
        if (await AssetControlGateV1.Registered(_db)) return FinResult.Fail(AssetControlGateV1.Required);
        var d = await _db.AssetDisposals.FindAsync(id);
        if (d == null) return FinResult.Fail("FA006");
        if (d.Status != AssetDisposalStatus.Draft) return FinResult.Fail("FA009");
        var card = await _db.AssetCards.FindAsync(d.AssetCardId);
        if (card == null) return FinResult.Fail("FA006");
        var cat = await _db.AssetCategories.FindAsync(card.CategoryId);
        if (cat == null) return FinResult.Fail("FA001");
        var period = await FiscalPeriodWriteGateV1.ForIdAsync(_db, d.FiscalPeriodId);
        if (!FiscalPeriodWriteGateV1.Check(period, d.DisposalDate).Ok) return FinResult.Fail("FA007");
        var priorStatus = card.Status;

        var fin = await _deprec.AccrueDisposalFinalAsync(card.Id, d.FiscalPeriodId, userId);
        if (!fin.Ok) return FinResult.Fail(fin.Code ?? "FA006");
        if (_db.Database.IsNpgsql() || !fin.Skipped) d.FinalDeprecEntryId = fin.DeprecEntryId;

        card = await _db.AssetCards.FindAsync(d.AssetCardId);
        d.AccumulatedDepreciation = card!.AccumulatedDepreciation;
        d.NetBookValue = card.OriginalValue - card.AccumulatedDepreciation;
        d.NetGainLoss = d.Proceeds - d.DisposalExpense - d.NetBookValue;
        var (clearing, gainLoss) = await ResolveAccountsAsync(d.DisposalType, d.NetGainLoss);
        if (clearing == null || gainLoss == null) return FinResult.Fail("FA001");
        d.ClearingAccountId = clearing.Value;
        d.GainLossAccountId = gainLoss.Value;

        var lines = await BuildDisposalLinesAsync(d, cat.AssetAccountId, cat.AccumDeprecAccountId);
        var je = new JournalEntry
        {
            Id = Guid.NewGuid(), VoucherDate = d.DisposalDate, Source = VoucherSource.AssetDisposal,
            SourceDocNo = d.No, Description = $"资产处置 {d.No}（{d.DisposalType}）", Lines = lines,
        };
        var post = await _journal.AutoPostAsync(je);
        if (!post.Ok) return post;

        d.JournalEntryId = je.Id;
        d.Status = AssetDisposalStatus.Confirmed;
        d.PriorStatus = priorStatus;
        d.ConfirmedAt = DateTime.Now;
        d.ConfirmedBy = userId;
        card.Status = AssetStatus.Disposed;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public Task<FinResult> ReverseAsync(Guid id, string userId, string reason) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => ReverseCoreAsync(id, userId, reason));

    private async Task<FinResult> ReverseCoreAsync(Guid id, string userId, string reason)
    {
        if (await AssetControlGateV1.Registered(_db)) return FinResult.Fail(AssetControlGateV1.Required);
        var d = await _db.AssetDisposals.FindAsync(id);
        if (d == null) return FinResult.Fail("FA006");
        if (d.Status != AssetDisposalStatus.Confirmed) return FinResult.Fail("FA009");

        DepreciationRun? finalRun = null;
        if (d.FinalDeprecEntryId != null)
        {
            var fe = await _db.DepreciationEntries.FindAsync(d.FinalDeprecEntryId.Value);
            if (fe != null)
            {
                finalRun = await _db.DepreciationRuns.FindAsync(fe.RunId);
                if (finalRun is { Status: DepreciationRunStatus.Reversed }) return FinResult.Fail("FA011");
            }
        }

        if (d.JournalEntryId != null)
        {
            var rev = await _journal.ReverseAsync(d.JournalEntryId.Value, userId, reason, autoPost: true);
            if (!rev.Ok) return rev;
        }

        var card = await _db.AssetCards.FindAsync(d.AssetCardId);

        if (finalRun != null && finalRun.Status == DepreciationRunStatus.Posted)
        {
            if (finalRun.JournalEntryId != null)
            {
                var rev2 = await _journal.ReverseAsync(finalRun.JournalEntryId.Value, userId, reason, autoPost: true);
                if (!rev2.Ok) return rev2;
            }
            var fe = await _db.DepreciationEntries.FindAsync(d.FinalDeprecEntryId!.Value);
            if (card != null && fe != null)
            {
                card.AccumulatedDepreciation -= fe.DepreciationAmount;
                card.DepreciatedPeriods -= 1;
            }
            finalRun.Status = DepreciationRunStatus.Reversed;
            finalRun.ReversedAt = DateTime.Now;
            finalRun.ReversedBy = userId;
        }

        if (card != null && d.PriorStatus.HasValue) card.Status = d.PriorStatus.Value;
        d.Status = AssetDisposalStatus.Reversed;
        d.ReversedAt = DateTime.Now;
        d.ReversedBy = userId;
        d.Reason = reason;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public Task<AssetDisposal?> GetAsync(Guid id) => _db.AssetDisposals.FirstOrDefaultAsync(x => x.Id == id);

    public Task<List<AssetDisposal>> ListAsync(AssetDisposalStatus? status, Guid? assetCardId)
        => _db.AssetDisposals
            .Where(x => (status == null || x.Status == status) && (assetCardId == null || x.AssetCardId == assetCardId))
            .OrderByDescending(x => x.DisposalDate).ToListAsync();
}
