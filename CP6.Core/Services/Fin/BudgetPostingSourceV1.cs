using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur.Contracts;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

internal sealed partial record BudgetPostingSourceV1(string Owner, Guid Id, string Version, string Digest,
    VoucherSource Source, string Kind, string? Document, DateOnly Date, Guid? RuleId)
{
    private const string Contract = "budget.gl-origin/1";

    private static BudgetPostingSourceV1 Bind(JournalEntry entry, Guid id, VoucherSource source, string kind, Guid? ruleId = null)
    {
        var date = DateOnly.FromDateTime(entry.VoucherDate);
        var digest = MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new
        {
            sourceId = id, ruleId, source, kind, journalId = entry.Id, entry.SourceDocNo, date, entry.PeriodId, entry.ReverseOfId,
            effect = entry.Lines.OrderBy(line => line.LineNo).Select(line => new
            {
                line.LineNo, line.AccountId, line.CostCenterId, line.CostObjectType, line.CostObjectId, line.PartnerId,
                line.CurrencyCd, debit = Exact(line.Debit), credit = Exact(line.Credit),
                rate = Exact(line.FxRate), original = Exact(line.OrigAmount),
            }),
        }));
        return new("Main Finance", id, Contract, digest, source, kind, entry.SourceDocNo, date, ruleId);

        static string? Exact(decimal? value) => value?.ToString("G29", CultureInfo.InvariantCulture);
    }

    internal bool Matches(JournalEntry entry) => Id != Guid.Empty && Source == entry.Source &&
        RuleId != Guid.Empty && !string.IsNullOrWhiteSpace(Kind) && this == Bind(entry, Id, Source, Kind, RuleId);

    internal static BudgetPostingSourceV1 Manual(JournalEntry entry) =>
        Bind(entry, entry.Id, VoucherSource.Manual, "MANUAL");

    internal static BudgetPostingSourceV1 Mirror(JournalEntry entry) =>
        Bind(entry, entry.ReverseOfId!.Value, VoucherSource.Reversal, "REVERSAL");

    internal static async Task<BudgetPostingSourceV1?> Automatic(CP6Context db, JournalEntry entry, FiscalPeriod period,
        FinBizEvent? generated, PostingRule? rule, PeriodCloseService.AdmittedJournalEffect? admitted, JournalEntryService? writer)
    {
        if (string.IsNullOrWhiteSpace(entry.SourceDocNo)) return null;
        if (admitted != null)
        {
            if (admitted.Period.Id != period.Id) return null;
            return Bind(entry, period.Id, entry.Source, admitted.Purpose.ToString());
        }
        if (generated is not null)
        {
            if (rule is not { IsActive: true } || rule.TenantId != db.CurrentTenantId ||
                rule.EventType != generated.EventType || rule.VoucherSource != generated.Source ||
                generated.SourceDocNo != entry.SourceDocNo || generated.BizDate != entry.VoucherDate ||
                generated.Source != entry.Source) return null;
            if (writer is null || generated.CostCenterId != null) return null;
            var cash = (generated.Source, generated.EventType) is (VoucherSource.AP, "AP.Payment" or "AP.Prepayment")
                or (VoucherSource.AR, "AR.Receipt" or "AR.Advance");
            if (!cash && generated.HeaderGuids.Count != 0) return null;
            var current = await LoadRule(db, rule.Id, generated.EventType, generated.Source);
            if (current is null) return null;
            var origin = (generated.Source, generated.EventType) switch
            {
                _ when cash => await Cash(db, entry, generated, current.Id),
                (VoucherSource.Cost, "Subcontract.CostPosted") when generated is FinCostServiceAdapter.CostEvent cost &&
                    cost.LineId is Guid lineId && SingleAmount(cost, cost.GetAmount("Amount")) && await cost.Verify(db) &&
                    entry.Lines.Count == 2 && entry.Lines.Sum(line => line.Debit) ==
                        decimal.Round(cost.GetAmount("Amount"), 2, MidpointRounding.AwayFromZero)
                    => Bind(entry, lineId, entry.Source, cost.EventType, current.Id),
                (VoucherSource.AP, "AP.InvoicePosted" or "AP.CreditMemo") => await Invoice(db, entry, generated, current.Id),
                (VoucherSource.AR, "AR.Revenue" or "AR.CreditMemo") or
                (VoucherSource.Cost, "AR.Cogs" or "AR.CogsReversal") => await Receivable(db, entry, generated, current.Id),
                (VoucherSource.Inventory, "Inventory.Received" or "Inventory.Scrapped" or "Inventory.AdjustGain" or
                    "Inventory.AdjustLoss") => await Inventory(db, entry, generated, current.Id),
                _ => null,
            };
            return origin is not null && await new AutoVoucherEngine(db, writer).MatchesEffectAsync(entry, generated, current)
                ? origin : null;
        }

        var document = entry.SourceDocNo;
        if (entry.Source == VoucherSource.FxReval && writer != null)
            return await FxOriginal(db, entry, period, writer);
        if (entry.Source == VoucherSource.AP && !document.EndsWith("#DIFF", StringComparison.Ordinal))
            return await Invoice(db, entry, null);
        if (entry.Source is VoucherSource.AP or VoucherSource.AR && document.EndsWith("#DIFF", StringComparison.Ordinal))
        {
            var pieces = document.Split('#');
            if (pieces.Length != 3) return null;
            if (entry.Source == VoucherSource.AP)
            {
                var payment = db.Payments.Local.SingleOrDefault(row => row.TenantId == db.CurrentTenantId &&
                    row.No == pieces[0] && row.Status == PaymentStatus.Posted && row.PayDate == entry.VoucherDate);
                var invoice = db.ApInvoices.Local.SingleOrDefault(row => row.TenantId == db.CurrentTenantId && row.No == pieces[1]);
                if (payment is null || invoice is null || payment.SupplierId != invoice.SupplierId ||
                    invoice.Status is not (ApInvoiceStatus.Posted or ApInvoiceStatus.PartiallySettled)) return null;
                return Bind(entry, payment.Id, VoucherSource.AP, "AP.Settlement");
            }
            var receipt = db.Receipts.Local.SingleOrDefault(row => row.TenantId == db.CurrentTenantId &&
                row.No == pieces[0] && row.Status == ReceiptStatus.Posted && row.ReceiptDate == entry.VoucherDate);
            var bill = db.ArInvoices.Local.SingleOrDefault(row => row.TenantId == db.CurrentTenantId && row.No == pieces[1]);
            if (receipt is null || bill is null || receipt.CustomerId != bill.CustomerId ||
                bill.Status is not (ArInvoiceStatus.Posted or ArInvoiceStatus.PartiallySettled)) return null;
            return Bind(entry, receipt.Id, VoucherSource.AR, "AR.Settlement");
        }
        if (entry.Source == VoucherSource.Cost)
        {
            var parts = document.Split('#');
            if (parts.Length != 2 || parts[1] is not ("WIP" or "FG" or "VAR")) return null;
            var sheet = db.CostSheets.Local.SingleOrDefault(row => row.TenantId == db.CurrentTenantId &&
                row.No == parts[0] && row.Status == CostSheetStatus.Collected);
            return sheet is null ? null : Bind(entry, sheet.Id, VoucherSource.Cost, "Cost." + parts[1]);
        }
        if (entry.Source == VoucherSource.AssetDisposal)
        {
            var disposal = db.AssetDisposals.Local.SingleOrDefault(row => row.TenantId == db.CurrentTenantId &&
                row.No == document && row.Status == AssetDisposalStatus.Draft && row.DisposalDate == entry.VoucherDate &&
                row.FiscalPeriodId == entry.PeriodId && row.JournalEntryId == null);
            return disposal is null ? null : Bind(entry, disposal.Id, VoucherSource.AssetDisposal, "Asset.Disposal");
        }
        if (entry.Source == VoucherSource.BankRecon)
        {
            var line = db.BankStatementLines.Local.SingleOrDefault(row => row.TenantId == db.CurrentTenantId &&
                "BKR-LINE-" + row.Id.ToString("N") == document && row.TxnDate == entry.VoucherDate &&
                row.GeneratedJournalEntryId is null && row.Amount == entry.Lines.Sum(item => item.Debit));
            return line is null ? null : Bind(entry, line.Id, VoucherSource.BankRecon, "Bank.Reconciliation");
        }
        return null;
    }

    private static async Task<BudgetPostingSourceV1?> FxOriginal(CP6Context db, JournalEntry entry,
        FiscalPeriod period, JournalEntryService writer)
    {
        if (entry.SourceDocNo!.EndsWith("-REV", StringComparison.Ordinal))
        {
            var number = entry.SourceDocNo[..^4];
            var original = await db.JournalEntries.AsNoTracking().Include(row => row.Lines).SingleOrDefaultAsync(row =>
                row.Source == VoucherSource.FxReval && row.SourceDocNo == number && row.Status == JournalStatus.Posted);
            if (original is null || original.VoucherDate.Date.AddDays(1) != entry.VoucherDate.Date ||
                entry.VoucherDate.Date != period.PeriodStart.Date || !SameLines(original, true)) return null;
            return Bind(entry, original.Id, VoucherSource.FxReval, "Fx.NextPeriod");
        }
        var matched = false;
        var result = await new FxRevaluationService(db, writer, new FxRateService(db))
            .RevalueForCloseAsync(period, (expected, _) =>
            {
                matched = expected.VoucherDate == entry.VoucherDate && expected.SourceDocNo == entry.SourceDocNo &&
                    SameLines(expected, false);
                return Task.FromResult(FinResult.Pass());
            });
        return matched && result.Ok ? Bind(entry, period.Id, VoucherSource.FxReval, "Fx.PeriodEnd") : null;

        bool SameLines(JournalEntry expected, bool inverse) =>
            expected.Lines.Select(line => (line.AccountId, line.PartnerId, inverse ? line.Credit : line.Debit,
                inverse ? line.Debit : line.Credit)).Order().SequenceEqual(
                entry.Lines.Select(line => (line.AccountId, line.PartnerId, line.Debit, line.Credit)).Order());
    }

    private static async Task<BudgetPostingSourceV1?> Invoice(CP6Context db, JournalEntry entry, FinBizEvent? generated,
        Guid? ruleId = null)
    {
        var invoices = await db.ApInvoices.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_ApInvoice" WHERE "TenantId"={db.CurrentTenantId} AND "No"={entry.SourceDocNo} FOR UPDATE
            """).AsNoTracking().ToArrayAsync();
        if (invoices is not [var invoice] || invoice.Status != ApInvoiceStatus.Draft || invoice.JournalEntryId != null ||
            invoice.InvoiceDate != entry.VoucherDate) return null;
        invoice.Lines = await db.ApInvoiceLines.FromSqlInterpolated($"""
            SELECT * FROM public."Fin_ApInvoiceLine" WHERE "TenantId"={db.CurrentTenantId} AND "InvoiceId"={invoice.Id} FOR SHARE
            """).AsNoTracking().ToListAsync();
        if (invoice.Lines.Count == 0) return null;
        var kind = invoice.IsCreditMemo ? "AP.CreditMemo" : "AP.InvoicePosted";
        if (generated is not null)
        {
            if (generated.EventType != kind || generated.PartnerId != invoice.SupplierId ||
                generated.CurrencyCd != invoice.CurrencyCd || generated.FxRate != (string.IsNullOrEmpty(invoice.CurrencyCd) ? (decimal?)null : invoice.FxRate) ||
                generated.HeaderAmounts.Count != 2 || !generated.HeaderAmounts.ContainsKey("GrossAmount") ||
                !generated.HeaderAmounts.ContainsKey("TaxAmount") || generated.DocLines.Any(line => line.Guids.Count != 1 ||
                    line.Amounts.Count != 1 || !line.Amounts.ContainsKey("Amount")) ||
                generated.GetAmount("GrossAmount") != invoice.GrossAmount || generated.GetAmount("TaxAmount") != invoice.TaxAmount ||
                !generated.DocLines.Select(line => (line.GetGuid("ExpenseAccountId"), line.CostCenterId, line.GetAmount("Amount")))
                    .Order().SequenceEqual(invoice.Lines.Select(line => ((Guid?)line.ExpenseAccountId, line.CostCenterId, line.Amount)).Order()))
                return null;
        }
        else
        {
            if (invoice.TaxAmount != 0 || !string.IsNullOrEmpty(invoice.CurrencyCd) ||
                entry.Lines.Any(line => line.CurrencyCd != null || line.CostObjectId != null || line.CostObjectType != null)) return null;
            var control = await db.PostingRules.AsNoTracking().Where(row => row.IsActive && row.EventType == kind &&
                    row.VoucherSource == VoucherSource.AP).SelectMany(row => row.Lines)
                .Where(line => line.Source == RuleLineSource.FixedRole && line.AmountField == "GrossAmount")
                .Select(line => new { line.RuleId, line.FallbackAccountId }).ToArrayAsync();
            var counterpart = entry.Lines.Where(line => invoice.IsCreditMemo ? line.Debit > 0 : line.Credit > 0).ToArray();
            if (control is not [{ RuleId: var identity, FallbackAccountId: Guid account }] ||
                counterpart is not [var total] || total.AccountId != account ||
                total.Credit + total.Debit != invoice.GrossAmount) return null;
            ruleId = identity;
            var lines = entry.Lines.Where(line => line != total)
                .Select(line => (line.AccountId, line.CostCenterId, line.Debit + line.Credit)).Order();
            if (!lines.SequenceEqual(invoice.Lines.Select(line => (line.ExpenseAccountId, line.CostCenterId, line.Amount)).Order()))
                return null;
        }
        return Bind(entry, invoice.Id, VoucherSource.AP, kind, ruleId);
    }
}
