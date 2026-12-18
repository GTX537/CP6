using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Pur.Contracts;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Pur;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class CostClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(CashPostingDate, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class CostProbe(CP6Context db, string fault) : IFinCostService
    {
        internal FinCostResult? Decision { get; private set; }
        internal bool InTransaction { get; private set; }

        public async Task<FinCostResult> PostSubcontractCostAsync(SubcontractCostDto dto, string? operatorId)
        {
            InTransaction = db.Database.CurrentTransaction != null;
            switch (fault)
            {
                case "quantity":
                    dto.FinishedQty += 1;
                    dto.ProcessingFee += 10;
                    dto.FinishedCost += 10;
                    break;
                case "price":
                    await db.PurchaseOrderLines.Where(row => row.PoNo == dto.PoNo)
                        .ExecuteUpdateAsync(update => update.SetProperty(row => row.UnitPrice, 11m));
                    break;
                case "materials":
                    await db.PoConsignMaterials.Where(row => row.PoNo == dto.PoNo)
                        .ExecuteUpdateAsync(update => update.SetProperty(row => row.ConsignQty, 1m)
                            .SetProperty(row => row.ConsignUnitCost, 20m));
                    break;
                case "amount": dto.FinishedCost++; break;
                case "effect":
                    var rule = await db.PostingRules.Include(row => row.Lines)
                        .SingleAsync(row => row.EventType == "Subcontract.CostPosted");
                    var debit = rule.Lines.Single(line => line.Side == PostingSide.Debit);
                    var credit = rule.Lines.Single(line => line.Side == PostingSide.Credit);
                    (debit.FallbackAccountId, credit.FallbackAccountId) = (credit.FallbackAccountId, debit.FallbackAccountId);
                    break;
                case "none": break;
                default: throw new ArgumentOutOfRangeException(nameof(fault));
            }
            var adapter = new FinCostServiceAdapter(new AutoVoucherEngine(db, Writer(db)), db);
            Decision = await adapter.PostSubcontractCostAsync(dto, operatorId);
            return Decision;
        }
    }

    private async Task<(PurchaseOrderLine Line, CostProbe Probe, SubcontractService Service)> CostSetup(
        Harness harness, string fault)
    {
        var book = await MixedPolicies(harness);
        var db = harness.Db;
        await PublishBudgetPolicy(harness, book.Fixture, "REQUIRED", "LEGACY_GL_COST");
        var rule = PostingRuleSeed.BuildRules().Single(row => row.EventType == "Subcontract.CostPosted");
        foreach (var line in rule.Lines)
            line.FallbackAccountId = line.Side == PostingSide.Debit ? book.Expense : book.Cash;
        db.PostingRules.Add(rule);
        var number = "SC" + Guid.NewGuid().ToString("N")[..14];
        var product = new PurchaseOrderLine { PoNo = number, LineNo = 1, ItemId = "SIM-FG", Qty = 8, UnitPrice = 10 };
        db.PurchaseOrders.Add(new PurchaseOrder
        {
            PoNo = number, SupplierId = "SIM-PO", Type = 2, OrderDate = CashPostingDate, Lines = [product],
        });
        db.PoConsignMaterials.Add(new PoConsignMaterial
        {
            PoNo = number, LineNo = 1, ConsignItemId = "SIM-MAT", ConsignQty = 2, ConsignUnitCost = 10,
        });
        await db.SaveChangesAsync();
        var probe = new CostProbe(db, fault);
        using var services = new ServiceCollection().AddSingleton<TimeProvider>(new CostClock()).BuildServiceProvider();
        var service = ActivatorUtilities.CreateInstance<SubcontractService>(services, db, new StubWmsIssueService(), probe);
        return (product, probe, service);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R3_subcontract_charges_current_quantity_and_materials_only_once()
    {
        await using var harness = await Seed();
        var (line, probe, service) = await CostSetup(harness, "none");
        var db = harness.Db;
        var posted = await service.CalcFinishedCostAsync(line.PoNo, 1, 4, "SIMULATED");
        Assert.True(probe.InTransaction);
        Assert.Equal((40m, 20m, 60m), (posted.ProcessingFee, posted.ConsignCost, posted.FinishedCost));
        var replay = await service.CalcFinishedCostAsync(line.PoNo, 1, 4, "SIMULATED");
        Assert.Equal(posted.CostVoucherNo, replay.CostVoucherNo);
        var journal = await db.JournalEntries.AsNoTracking().Include(row => row.Lines).SingleAsync();
        Assert.Equal(posted.CostVoucherNo, journal.No);
        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal(CashPostingDate, journal.VoucherDate);
        Assert.Equal(60m, journal.Lines.Sum(row => row.Debit));
        Assert.Equal(60m, journal.Lines.Sum(row => row.Credit));
        await VerifyCharge(db, line.Id, "Subcontract.CostPosted", journal);
    }

    [TenantManagementPostgresTheory]
    [InlineData("quantity")]
    [InlineData("price")]
    [InlineData("materials")]
    [InlineData("amount")]
    [InlineData("effect")]
    public async Task WP1113R3_subcontract_mismatch_rejects_entire_operation(string fault)
    {
        await using var harness = await Seed();
        var (line, probe, service) = await CostSetup(harness, fault);
        var db = harness.Db;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CalcFinishedCostAsync(line.PoNo, 1, 4, "SIMULATED"));
        Assert.Equal("E-PUR-078", error.Message);
        Assert.True(probe.InTransaction);
        Assert.Equal("BUDGET_SOURCE_UNPROVEN", probe.Decision?.Code);
        Assert.False(await db.JournalEntries.AnyAsync());
        Assert.Equal(0, await PostingCount(db));
        Assert.Equal(10m, (await db.PurchaseOrderLines.AsNoTracking().SingleAsync(row => row.Id == line.Id)).UnitPrice);
        Assert.Equal(2m, (await db.PoConsignMaterials.AsNoTracking().SingleAsync()).ConsignQty);
    }
}
