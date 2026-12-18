using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Erp;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

internal sealed partial record BudgetPostingSourceV1
{
    internal static Task<FinResult> WriteCash(CP6Context db, Func<bool, Task<FinResult>> write)
    {
        var outer = db.Database.CurrentTransaction;
        return FiscalPeriodWriteGateV1.InTransactionAsync(db, async () =>
        {
            var registered = await BudgetApprovalGateV1.Registered(db, default);
            if (!registered || outer is null) return await write(registered);

            const string savepoint = "budget_cash_post";
            await outer.CreateSavepointAsync(savepoint);
            var result = await write(true);
            if (!result.Ok)
            {
                await outer.RollbackToSavepointAsync(savepoint);
                db.ChangeTracker.Clear();
            }
            await outer.ReleaseSavepointAsync(savepoint);
            return result;
        });
    }

    internal static DateTime CashDate(DateTime value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));

    internal static bool PendingCash(CP6Context db, VoucherSource source, Guid id, Guid bank, Guid? journal = null)
    {
        if (!db.ChangeTracker.AutoDetectChangesEnabled) db.ChangeTracker.DetectChanges();
        return db.ChangeTracker.Entries().Any(tracked =>
            tracked.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
            (tracked.Entity switch
            {
                Payment row => source == VoucherSource.AP && row.Id == id,
                Receipt row => source == VoucherSource.AR && row.Id == id,
                BankAccount row => row.Id == bank,
                JournalEntry row => row.Id == journal,
                JournalLine row => row.EntryId == journal ||
                    tracked.OriginalValues.GetValue<Guid>(nameof(JournalLine.EntryId)) == journal,
                _ => false,
            }));
    }

    internal sealed record CashOriginal(Guid Id, VoucherSource Source, string Kind, string Number, DateTime Date,
        Guid Bank, string Partner, decimal Amount, string? Currency, decimal Rate, decimal Settled, PaymentMethod Method)
    {
        internal static CashOriginal From(Payment row) => new(row.Id, VoucherSource.AP,
            row.IsPrepayment ? "AP.Prepayment" : "AP.Payment", row.No, row.PayDate, row.BankAccountId,
            row.SupplierId, row.Amount, row.CurrencyCd, row.FxRate, row.SettledAmount, row.Method);

        internal static CashOriginal From(Receipt row) => new(row.Id, VoucherSource.AR,
            row.IsAdvance ? "AR.Advance" : "AR.Receipt", row.No, row.ReceiptDate, row.BankAccountId,
            row.CustomerId, row.Amount, row.CurrencyCd, row.FxRate, row.SettledAmount, row.Method);

        internal bool MatchesJournal(JournalEntry entry, Guid account)
        {
            var payment = Source == VoucherSource.AP;
            var foreign = !FxConstants.IsBase(Currency);
            var total = decimal.Round(Amount * (foreign ? Rate : 1m), 2, MidpointRounding.AwayFromZero);
            return entry.Source == Source && entry.SourceDocNo == Number && entry.VoucherDate == Date &&
                entry.Lines.Count == 2 && entry.Lines.All(line =>
                    line.CurrencyCd == (foreign ? Currency : null) && line.FxRate == (foreign ? Rate : (decimal?)null) &&
                    line.OrigAmount == (foreign ? Amount : (decimal?)null)) &&
                entry.Lines.Any(line => line.AccountId == account &&
                    (line.Debit, line.Credit) == (payment ? (0m, total) : (total, 0m))) &&
                entry.Lines.Any(line => line.AccountId != account && line.PartnerId == Partner &&
                    (line.Debit, line.Credit) == (payment ? (total, 0m) : (0m, total)));
        }

        internal async Task<bool> MatchesSaved(CP6Context db, Guid journalId, Guid account)
        {
            if (PendingCash(db, Source, Id, Bank, journalId) ||
                await ReadCash(db, Source, Id, journalId) != this) return false;
            var journal = await db.JournalEntries.AsNoTracking().Include(row => row.Lines)
                .SingleOrDefaultAsync(row => row.TenantId == db.CurrentTenantId && row.Id == journalId);
            return journal is { Status: JournalStatus.Posted, AutoPosted: true } && MatchesJournal(journal, account) &&
                await db.BankAccounts.AsNoTracking().AnyAsync(row => row.TenantId == db.CurrentTenantId &&
                    row.Id == Bank && row.GlAccountId == account);
        }
    }

    private static async Task<CashOriginal?> ReadCash(CP6Context db, VoucherSource source, Guid id, Guid? journalId)
    {
        if (source == VoucherSource.AP)
        {
            var payment = await db.Payments.FromSqlInterpolated($"""
                SELECT * FROM public."Fin_Payment" WHERE "TenantId"={db.CurrentTenantId} AND "Id"={id}
                  AND NOT cp6_budget_approval_v1.is_committed(xmin) FOR UPDATE
                """).AsNoTracking().SingleOrDefaultAsync();
            return payment is { Status: PaymentStatus.Posted } && payment.JournalEntryId == journalId
                ? CashOriginal.From(payment) : null;
        }
        var receipt = await db.Receipts.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_Receipt" WHERE "TenantId"={db.CurrentTenantId} AND "Id"={id}
              AND NOT cp6_budget_approval_v1.is_committed(xmin) FOR UPDATE
            """).AsNoTracking().SingleOrDefaultAsync();
        return receipt is { Status: ReceiptStatus.Posted } && receipt.JournalEntryId == journalId
            ? CashOriginal.From(receipt) : null;
    }

    private static async Task<BudgetPostingSourceV1?> Cash(CP6Context db, JournalEntry entry, FinBizEvent generated, Guid ruleId)
    {
        var payment = entry.Source == VoucherSource.AP;
        if (generated.HeaderGuids.Count != 2 || generated.GetGuid(payment ? "PaymentId" : "ReceiptId") is not Guid id ||
            id == Guid.Empty || generated.GetGuid("BankGlAccountId") is not Guid account || account == Guid.Empty ||
            generated.HeaderAmounts.Count != 1 || !generated.HeaderAmounts.TryGetValue("Amount", out var amount) ||
            amount <= 0 || generated.DocLines.Count != 0 || string.IsNullOrWhiteSpace(generated.PartnerId)) return null;

        var original = await ReadCash(db, entry.Source, id, null);
        if (original is null || PendingCash(db, entry.Source, id, original.Bank, entry.Id) ||
            original.Kind != generated.EventType || original.Partner != generated.PartnerId ||
            original.Amount != amount || original.Currency != generated.CurrencyCd ||
            generated.FxRate != (string.IsNullOrEmpty(original.Currency) ? (decimal?)null : original.Rate) ||
            !original.MatchesJournal(entry, account)) return null;

        var bankAccount = await db.BankAccounts.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_BankAccount" WHERE "TenantId"={db.CurrentTenantId} AND "Id"={original.Bank} FOR SHARE
            """).AsNoTracking().SingleOrDefaultAsync();
        return bankAccount?.GlAccountId == account ? Bind(entry, id, entry.Source, generated.EventType, ruleId) : null;
    }

    private static async Task<PostingRule?> LoadRule(CP6Context db, Guid id, string kind, VoucherSource source)
    {
        var rule = await db.PostingRules.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_PostingRule" WHERE "TenantId"={db.CurrentTenantId} AND "Id"={id} FOR SHARE
            """).AsNoTracking().SingleOrDefaultAsync();
        if (rule is not { IsActive: true } || rule.EventType != kind || rule.VoucherSource != source) return null;
        rule.Lines = await db.PostingRuleLines.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_PostingRuleLine" WHERE "TenantId"={db.CurrentTenantId} AND "RuleId"={id} FOR SHARE
            """).AsNoTracking().ToListAsync();
        return rule.Lines.Count > 0 ? rule : null;
    }

    private static bool SingleAmount(FinBizEvent generated, decimal amount) => amount > 0 &&
        generated.PartnerId is null && generated.CurrencyCd is null && generated.FxRate is null &&
        generated.DocLines.Count == 0 && generated.HeaderAmounts.Count == 1 && generated.GetAmount("Amount") == amount;

    private static async Task<BudgetPostingSourceV1?> Receivable(CP6Context db, JournalEntry entry,
        FinBizEvent generated, Guid ruleId)
    {
        var bills = await db.ArInvoices.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_ArInvoice" WHERE "TenantId"={db.CurrentTenantId} AND "No"={entry.SourceDocNo} FOR UPDATE
            """).AsNoTracking().ToArrayAsync();
        if (bills is not [var bill] || bill.Status != ArInvoiceStatus.Draft || bill.InvoiceDate != entry.VoucherDate ||
            generated.DocLines.Count != 0 || !await db.ArInvoiceLines.AnyAsync(row => row.InvoiceId == bill.Id)) return null;
        if (entry.Source == VoucherSource.Cost)
        {
            if (bill.CostJournalEntryId != null || generated.EventType != (bill.IsCreditMemo ? "AR.CogsReversal" : "AR.Cogs") ||
                !SingleAmount(generated, bill.CostAmount)) return null;
        }
        else if (bill.JournalEntryId != null || generated.EventType != (bill.IsCreditMemo ? "AR.CreditMemo" : "AR.Revenue") ||
            generated.PartnerId != bill.CustomerId || generated.CurrencyCd != bill.CurrencyCd ||
            generated.FxRate != (string.IsNullOrEmpty(bill.CurrencyCd) ? (decimal?)null : bill.FxRate) ||
            generated.HeaderAmounts.Count != 3 || !generated.HeaderAmounts.TryGetValue("GrossAmount", out var gross) ||
            gross != bill.GrossAmount || !generated.HeaderAmounts.TryGetValue("NetAmount", out var net) || net != bill.NetAmount ||
            !generated.HeaderAmounts.TryGetValue("TaxAmount", out var tax) || tax != bill.TaxAmount) return null;
        return Bind(entry, bill.Id, entry.Source, generated.EventType, ruleId);
    }

    private sealed record StockMove(int? Version, Guid? StockTransactionId, string? TxnNo, string? TxnType,
        string? RelatedType, decimal? Qty, decimal? UnitPrice);
    private static readonly JsonSerializerOptions StockJson = new() { PropertyNameCaseInsensitive = true };

    private static async Task<BudgetPostingSourceV1?> Inventory(CP6Context db, JournalEntry entry,
        FinBizEvent generated, Guid ruleId)
    {
        var stocks = await db.StockTransactions.FromSqlInterpolated($"""
            SELECT * FROM public."T_StockTransaction" WHERE "TenantId"={db.CurrentTenantId}
              AND "TxnNo"={entry.SourceDocNo} AND NOT "IsDeleted" FOR SHARE
            """).AsNoTracking().ToArrayAsync();
        if (stocks is not [var stock] || stock.TxnDateTime != entry.VoucherDate || stock.UnitPrice is not decimal price) return null;
        var quantity = stock.Qty;
        var evidence = await db.IntegrationEvents.AsNoTracking().Where(row => row.TenantId == db.CurrentTenantId &&
            !row.IsDeleted && row.SourceModule == "WMS" && row.TargetModule == "FIN" && row.HookName == "OnStockMovedAsync" &&
            row.SourceNo == stock.TxnNo && (row.Status == IntegrationEventStatus.Pending || row.Status == IntegrationEventStatus.Failed))
            .Select(row => row.PayloadJson).ToArrayAsync();
        if (evidence.Length > 0)
        {
            if (evidence is not [var payload]) return null;
            StockMove? original;
            try { original = JsonSerializer.Deserialize<StockMove>(payload, StockJson); }
            catch (JsonException) { return null; }
            if (original?.Qty is not decimal rawQuantity || original.UnitPrice is not decimal rawPrice ||
                (original.Version, original.StockTransactionId) is not ((null, null) or (1, not null)) ||
                original.StockTransactionId is Guid identity && identity != stock.Id ||
                original.TxnNo != stock.TxnNo || original.TxnType != stock.TxnType ||
                (original.RelatedType ?? "").TrimEnd(' ') != (stock.RelatedType ?? "").TrimEnd(' ') ||
                Math.Round(rawQuantity, 8, MidpointRounding.AwayFromZero) != quantity ||
                Math.Round(rawPrice, 4, MidpointRounding.AwayFromZero) != price) return null;
            quantity = rawQuantity;
            price = rawPrice;
        }
        var kind = (stock.TxnType.Trim().ToUpperInvariant(), stock.RelatedType?.Trim().ToUpperInvariant()) switch
        {
            (_, "SCRAP") => "Inventory.Scrapped",
            ("IN", "INBOUND") => "Inventory.Received",
            ("ADJ", "STOCKTAKE") when quantity > 0 => "Inventory.AdjustGain",
            ("ADJ", "STOCKTAKE") when quantity < 0 => "Inventory.AdjustLoss",
            _ => null,
        };
        if (kind is null || kind != generated.EventType || !SingleAmount(generated,
                Math.Abs(Math.Round(quantity * price, 2, MidpointRounding.AwayFromZero)))) return null;
        return Bind(entry, stock.Id, VoucherSource.Inventory, kind, ruleId);
    }
}
