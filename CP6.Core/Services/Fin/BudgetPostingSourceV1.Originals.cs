using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

internal sealed partial record BudgetPostingSourceV1
{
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
