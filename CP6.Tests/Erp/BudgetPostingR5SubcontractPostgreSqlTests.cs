using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class CostSaveFault : SaveChangesInterceptor
    {
        internal Action? FirstSave;
        internal Func<CP6Context, Task>? AfterVoucher;
        internal int Changes;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (FirstSave is { } change)
            {
                FirstSave = null;
                change();
                Changes++;
            }
            return new(result);
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result,
            CancellationToken cancellationToken = default)
        {
            if (AfterVoucher is { } change && data.Context is CP6Context db &&
                db.JournalEntries.Local.Any(row => row.Source == VoucherSource.Cost && row.Status == JournalStatus.Posted))
            {
                AfterVoucher = null;
                await change(db);
                Changes++;
            }
            return result;
        }
    }

    private static async Task SaveCostMarker(CP6Context db)
    {
        db.FinSequences.Add(new FinSequence { SeqKey = "SIMVR3", SeqDate = "2027-01", CurrentValue = 73 });
        await db.SaveChangesAsync();
    }

    private static async Task AssertCostRestored(CP6Context db, Guid product, Guid material, bool marker)
    {
        Assert.Equal(10m, (await db.PurchaseOrderLines.AsNoTracking().SingleAsync(row => row.Id == product)).UnitPrice);
        var original = await db.PoConsignMaterials.AsNoTracking().SingleAsync(row => row.Id == material);
        Assert.Equal((2m, 10m), (original.ConsignQty, original.ConsignUnitCost));
        Assert.False(await db.JournalEntries.AnyAsync());
        Assert.False(await db.JournalLines.AnyAsync());
        Assert.False(await db.FinSequences.AnyAsync(row => row.SeqKey == "GL"));
        Assert.Equal(0, await PostingCount(db));
        Assert.Equal(marker, await db.FinSequences.AsNoTracking().AnyAsync(row =>
            row.SeqKey == "SIMVR3" && row.CurrentValue == 73));
    }

    [TenantManagementPostgresTheory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WP1113R5_first_financial_save_restores_only_this_cost(bool price, bool commit)
    {
        var fault = new CostSaveFault();
        await using var harness = await Seed(fault);
        var (line, _, service) = await CostSetup(harness, "none");
        var db = harness.Db;
        await using var outer = await db.Database.BeginTransactionAsync();
        await SaveCostMarker(db);
        var material = db.PoConsignMaterials.Local.Single();
        fault.FirstSave = () =>
        {
            if (price) line.UnitPrice = 20.01m;
            else material.ConsignUnitCost = 30.01m;
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CalcFinishedCostAsync(line.PoNo, 1, 4m, "SIMULATED"));
        Assert.Equal("E-PUR-078", error.Message);
        Assert.Equal(1, fault.Changes);
        Assert.Same(outer, db.Database.CurrentTransaction);
        await AssertCostRestored(db, line.Id, material.Id, true);
        Assert.Equal(10m, (await db.PurchaseOrderLines.SingleAsync(row => row.Id == line.Id)).UnitPrice);
        Assert.Equal(10m, (await db.PoConsignMaterials.SingleAsync(row => row.Id == material.Id)).ConsignUnitCost);
        Assert.Empty(db.JournalEntries.Local);
        Assert.Empty(db.JournalLines.Local);
        Assert.DoesNotContain(db.FinSequences.Local, row => row.SeqKey == "GL");
        await db.SaveChangesAsync();
        if (commit) await outer.CommitAsync();
        else await outer.RollbackAsync();
        await using var fresh = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await AssertCostRestored(fresh, line.Id, material.Id, commit);
    }

    [TenantManagementPostgresTheory]
    [InlineData("pending")]
    [InlineData("journal")]
    [InlineData("proof")]
    public async Task WP1113R5_saved_cost_rejects_pending_or_persisted_mismatch(string change)
    {
        var fault = new CostSaveFault();
        await using var harness = await Seed(fault);
        var (line, _, service) = await CostSetup(harness, "none");
        var db = harness.Db;
        var material = db.PoConsignMaterials.Local.Single();
        fault.AfterVoucher = async context =>
        {
            var journal = context.JournalEntries.Local.Single().Id;
            switch (change)
            {
                case "pending":
                    material.ConsignQty++;
                    break;
                case "journal":
                    Assert.Equal(1, await context.JournalEntries.Where(row => row.Id == journal)
                        .ExecuteUpdateAsync(update => update.SetProperty(row => row.VoucherDate, CashPostingDate.AddTicks(10))));
                    break;
                case "proof":
                    Assert.Equal(1, await context.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE cp6_budget_approval_v1.postings SET payload=convert_to('invalid','UTF8'),
                            digest=encode(sha256(convert_to('invalid','UTF8')),'hex')
                        WHERE tenant_id={harness.Tenant} AND journal_id={journal}
                        """));
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(change));
            }
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CalcFinishedCostAsync(line.PoNo, 1, 4m, "SIMULATED"));
        Assert.Equal("E-PUR-078", error.Message);
        Assert.Equal(1, fault.Changes);
        Assert.Null(db.Database.CurrentTransaction);
        await db.SaveChangesAsync();
        await using var fresh = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await AssertCostRestored(fresh, line.Id, material.Id, false);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R5_failed_cost_can_retry_once_in_same_outer_transaction()
    {
        var fault = new CostSaveFault();
        var counter = new BudgetRootCounter();
        await using var harness = await Seed(fault, counter);
        var (line, _, service) = await CostSetup(harness, "none");
        var db = harness.Db;
        await using var outer = await db.Database.BeginTransactionAsync();
        await SaveCostMarker(db);
        var before = counter.Count;
        fault.FirstSave = () => line.UnitPrice = 20.01m;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CalcFinishedCostAsync(line.PoNo, 1, 4m, "SIMULATED"));
        Assert.Equal("E-PUR-078", error.Message);
        Assert.Equal(before + 1, counter.Count);
        var posted = await service.CalcFinishedCostAsync(line.PoNo, 1, 4m, "SIMULATED");
        var replay = await service.CalcFinishedCostAsync(line.PoNo, 1, 4m, "SIMULATED");
        Assert.Equal(posted.CostVoucherNo, replay.CostVoucherNo);
        Assert.Equal(before + 2, counter.Count);
        await using (var other = server.Context(new TenantContext { CurrentTenantId = harness.Tenant }))
        {
            Assert.False(await other.JournalEntries.AnyAsync());
            Assert.Equal(0, await PostingCount(other));
        }
        await outer.CommitAsync();
        await using var fresh = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        var saved = await fresh.JournalEntries.AsNoTracking().Include(row => row.Lines).SingleAsync();
        Assert.Equal(posted.CostVoucherNo, saved.No);
        Assert.Equal(60m, saved.Lines.Sum(row => row.Debit));
        Assert.Equal(60m, saved.Lines.Sum(row => row.Credit));
        Assert.Equal(1, (await fresh.FinSequences.SingleAsync(row => row.SeqKey == "GL")).CurrentValue);
        await VerifyCharge(fresh, line.Id, "Subcontract.CostPosted", saved);
    }
}
