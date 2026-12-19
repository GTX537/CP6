using System.Text.Json;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Integration;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1113R2_B02_stock_move_uses_original_precision_not_rounded_unit_price()
    {
        await using var harness = await Seed();
        var (book, _) = await PrepareCostSource(harness);
        var db = harness.Db;
        var stock = new StockTransaction
        {
            Id = Guid.NewGuid(), TxnNo = "SIM-STOCK-002", TxnType = "IN", RelatedType = "INBOUND", WarehouseCd = "W01",
            LocationCd = "L1", ProductCd = "P1", LotNo = "LOT", Qty = 1000, UnitPrice = 0.120049m,
            TxnDateTime = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue), Creator = "SIMULATED",
        };
        db.StockTransactions.Add(stock);
        db.IntegrationEvents.Add(new IntegrationEvent
        {
            SourceModule = "WMS", TargetModule = "FIN", HookName = "OnStockMovedAsync", SourceNo = stock.TxnNo,
            CorrelationId = Guid.NewGuid(), Creator = "SIMULATED", NextRetryAt = DateTime.UtcNow,
            PayloadJson = JsonSerializer.Serialize(new { version = 1, stockTransactionId = stock.Id, stock.TxnNo,
                stock.TxnType, stock.RelatedType, stock.Qty, stock.UnitPrice }),
        });
        db.PostingRules.Add(SimulatedRule(book, "Inventory.Received", VoucherSource.Inventory));
        await db.SaveChangesAsync();
        Assert.Equal(0.12m, await db.StockTransactions.Select(row => row.UnitPrice).SingleAsync());
        var input = new FinBizEvent { EventType = "Inventory.Received", Source = VoucherSource.Inventory,
            SourceDocNo = stock.TxnNo, BizDate = stock.TxnDateTime };
        input.HeaderAmounts["Amount"] = 120.05m;
        var result = await new AutoVoucherEngine(db, Writer(db)).GenerateAsync(input);
        Assert.True(result.Ok, result.Code);
        Assert.Equal(1, await PostingCount(db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R2_B02_inventory_requires_stock_direction_and_valuation_before_NA()
    {
        await using var harness = await Seed();
        var (book, _) = await PrepareCostSource(harness);
        var db = harness.Db;
        var transaction = new StockTransaction
        {
            TxnNo = "SIM-STOCK-001", TxnType = "ADJ", RelatedType = "STOCKTAKE", WarehouseCd = "W01",
            LocationCd = "L1", ProductCd = "P1", LotNo = "LOT", Qty = -2, UnitPrice = 60,
            TxnDateTime = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue), Creator = "SIMULATED",
        };
        db.StockTransactions.Add(transaction);
        db.PostingRules.AddRange(SimulatedRule(book, "Inventory.AdjustGain", VoucherSource.Inventory),
            SimulatedRule(book, "Inventory.AdjustLoss", VoucherSource.Inventory));
        await db.SaveChangesAsync();
        Assert.Equal("BUDGET_SOURCE_UNPROVEN", (await Submit("Inventory.AdjustGain", 120)).Code);
        Assert.Equal("BUDGET_SOURCE_UNPROVEN", (await Submit("Inventory.AdjustLoss", 121)).Code);
        Assert.False(await db.JournalEntries.AnyAsync());
        Assert.Equal(0, await PostingCount(db));
        var result = await Submit("Inventory.AdjustLoss", 120);
        Assert.True(result.Ok, result.Code);
        Assert.Equal(1, await PostingCount(db));
        var id = await db.Database.SqlQuery<Guid>($"""
            SELECT (convert_from(payload,'UTF8')::jsonb->'Origin'->>'Id')::uuid AS "Value"
            FROM cp6_budget_approval_v1.postings WHERE tenant_id={harness.Tenant}
            """).SingleAsync();
        Assert.Equal(transaction.Id, id);

        Task<FinResult> Submit(string kind, decimal amount)
        {
            var input = new FinBizEvent { EventType = kind, Source = VoucherSource.Inventory,
                SourceDocNo = transaction.TxnNo, BizDate = transaction.TxnDateTime };
            input.HeaderAmounts["Amount"] = amount;
            return new AutoVoucherEngine(db, Writer(db)).GenerateAsync(input);
        }
    }
}
