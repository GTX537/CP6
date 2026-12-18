using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

/// <summary>
/// 收款服务实现（章04 §3，镜像 <see cref="PaymentService"/>）。
/// 错误码：310 银行账户不存在 / 311 收款不存在 / 312 仅已过账可撤销。
/// </summary>
public class ReceiptService : IReceiptService
{
    private readonly CP6Context _db;
    private readonly IAutoVoucherEngine _engine;
    private readonly IJournalEntryService _journal;
    private readonly IFinSequenceService _seq;
    private const string SeqKey = "RCP";

    public ReceiptService(CP6Context db, IAutoVoucherEngine engine, IJournalEntryService journal, IFinSequenceService seq)
    {
        _db = db;
        _engine = engine;
        _journal = journal;
        _seq = seq;
    }

    public Task<Receipt?> GetAsync(Guid id) => _db.Receipts.FirstOrDefaultAsync(x => x.Id == id);

    public async Task<List<Receipt>> ListAsync(string? customerId = null, ReceiptStatus? status = null)
    {
        var q = _db.Receipts.AsQueryable();
        if (!string.IsNullOrEmpty(customerId)) q = q.Where(x => x.CustomerId == customerId);
        if (status is ReceiptStatus s) q = q.Where(x => x.Status == s);
        return await q.OrderByDescending(x => x.ReceiptDate).ThenByDescending(x => x.No).ToListAsync();
    }

    public Task<FinResult> ReceiveAsync(Receipt receipt, string user) =>
        BudgetPostingSourceV1.WriteCash(_db, registered => ReceiveCoreAsync(receipt, user, registered));

    private async Task<FinResult> ReceiveCoreAsync(Receipt receipt, string user, bool registered)
    {
        var bank = await _db.BankAccounts.FirstOrDefaultAsync(b => b.Id == receipt.BankAccountId);
        if (bank == null) return FinResult.Fail("E-FIN-310");
        if (_db.Database.IsNpgsql()) receipt.TenantId = _db.CurrentTenantId;
        receipt.Id = receipt.Id == Guid.Empty ? Guid.NewGuid() : receipt.Id;
        if (registered)
        {
            if (BudgetPostingSourceV1.PendingCash(_db, VoucherSource.AR, receipt.Id, bank.Id))
                return FinResult.Fail("BUDGET_SOURCE_UNPROVEN");
            receipt.ReceiptDate = BudgetPostingSourceV1.CashDate(receipt.ReceiptDate);
        }
        receipt.No = await _seq.NextAsync(SeqKey, receipt.ReceiptDate);
        if (receipt.FxRate <= 0m) receipt.FxRate = 1m;
        receipt.Status = ReceiptStatus.Posted;
        receipt.Creator = user;
        receipt.CreateDate = DateTime.Now;

        var evt = new FinBizEvent
        {
            EventType = receipt.IsAdvance ? "AR.Advance" : "AR.Receipt",
            Source = VoucherSource.AR,
            SourceDocNo = receipt.No,
            BizDate = receipt.ReceiptDate,
            PartnerId = receipt.CustomerId,
            Description = $"收款 {receipt.No}",
            CurrencyCd = receipt.CurrencyCd,
            FxRate = string.IsNullOrEmpty(receipt.CurrencyCd) ? null : receipt.FxRate,
        };
        evt.HeaderAmounts["Amount"] = receipt.Amount;
        var bankGl = bank.GlAccountId;
        evt.HeaderGuids["BankGlAccountId"] = bankGl;
        var original = registered ? BudgetPostingSourceV1.CashOriginal.From(receipt) : null;
        if (registered)
        {
            evt.HeaderGuids["ReceiptId"] = receipt.Id;
            receipt.JournalEntryId = null;
            _db.Receipts.Add(receipt);
            await _db.SaveChangesAsync();
        }

        var r = await _engine.GenerateAsync(evt);
        if (!r.Ok) return r;

        var entry = await _db.JournalEntries.FirstOrDefaultAsync(j =>
            j.Source == VoucherSource.AR && j.SourceDocNo == receipt.No && j.Status == JournalStatus.Posted);
        var admission = await FiscalPeriodWriteGateV1.CheckDateAsync(_db, receipt.ReceiptDate);
        if (!admission.Ok) return admission;
        if (original != null && (entry is null ||
            BudgetPostingSourceV1.PendingCash(_db, original.Source, original.Id, original.Bank, entry.Id)))
            return FinResult.Fail("BUDGET_SOURCE_UNPROVEN");
        receipt.JournalEntryId = entry?.Id;
        if (!registered) _db.Receipts.Add(receipt);
        await _db.SaveChangesAsync();
        if (original != null && !await original.MatchesSaved(_db, entry!.Id, bankGl))
            return FinResult.Fail("BUDGET_SOURCE_UNPROVEN");
        return FinResult.Pass();
    }

    public Task<FinResult> ReverseReceiptAsync(Guid receiptId, string user, string reason) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => ReverseReceiptCoreAsync(receiptId, user, reason));

    private async Task<FinResult> ReverseReceiptCoreAsync(Guid receiptId, string user, string reason)
    {
        var rcp = await _db.Receipts.FirstOrDefaultAsync(x => x.Id == receiptId);
        if (rcp == null) return FinResult.Fail("E-FIN-311");
        if (rcp.Status != ReceiptStatus.Posted) return FinResult.Fail("E-FIN-312");
        // ① 解核销：还原发票欠款 + 反冲差额凭证（§6.1 顺序：先解核销再红冲）
        var settlements = await _db.ArSettlements.Where(s => s.ReceiptId == rcp.Id).ToListAsync();
        foreach (var s in settlements)
        {
            var inv = await _db.ArInvoices.FirstOrDefaultAsync(i => i.Id == s.ArInvoiceId);
            if (inv != null)
            {
                inv.SettledAmount = Math.Max(0m, inv.SettledAmount - s.SettledAmount);
                inv.Status = RecomputeStatus(inv);
                inv.ModifyDate = DateTime.Now;
            }
            if (s.DiffJournalEntryId is Guid djid)
            {
                var diff = await _journal.ReverseAsync(djid, user, $"撤销收款 {rcp.No} 差额冲销", autoPost: true);
                if (!diff.Ok && _db.Database.IsNpgsql()) return diff;
            }
            _db.ArSettlements.Remove(s);
        }
        rcp.SettledAmount = 0m;

        // ② 红冲收款凭证（系统触发→直过）
        if (rcp.JournalEntryId is Guid jid)
        {
            var rev = await _journal.ReverseAsync(jid, user, reason, autoPost: true);
            if (!rev.Ok) return rev;
        }

        // ③ 状态
        var admission = await FiscalPeriodWriteGateV1.CheckDateAsync(_db, rcp.ReceiptDate);
        if (!admission.Ok) return admission;
        rcp.Status = ReceiptStatus.Reversed;
        rcp.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    /// <summary>据已核销额重算发票状态（撤销/部分核销共用）。</summary>
    private static ArInvoiceStatus RecomputeStatus(ArInvoice inv)
        => inv.SettledAmount <= 0m ? ArInvoiceStatus.Posted
           : inv.SettledAmount >= inv.GrossAmount ? ArInvoiceStatus.Settled
           : ArInvoiceStatus.PartiallySettled;
}
