using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class CostVoucherSave : SaveChangesInterceptor
    {
        internal bool Armed;
        internal int Calls;
        internal int VoucherAt;
        internal bool Saved;
        internal Action? OnVoucher;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (!Armed || data.Context is not CP6Context db) return new(result);
            Calls++;
            if (db.ChangeTracker.Entries<JournalEntry>().Any(entry => entry.State == EntityState.Added &&
                entry.Entity is { Source: VoucherSource.Cost, Status: JournalStatus.Posted }))
            {
                VoucherAt = Calls;
                var change = OnVoucher;
                OnVoucher = null;
                change?.Invoke();
            }
            return new(result);
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result,
            CancellationToken ct = default)
        {
            if (Armed && VoucherAt > 0) Saved = true;
            return new(result);
        }
    }

    private sealed class CostProofRead(CostVoucherSave save) : DbCommandInterceptor
    {
        internal Action? OnProof;
        internal int Reads;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (save.Armed && save.Saved && command.Transaction != null &&
                command.CommandText.Contains("FROM cp6_budget_approval_v1.postings", StringComparison.Ordinal) &&
                command.CommandText.Contains("NOT cp6_budget_approval_v1.is_committed", StringComparison.Ordinal))
            {
                Reads++;
                var change = OnProof;
                OnProof = null;
                change?.Invoke();
            }
            return new(result);
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData("voucher-save", "material", true)]
    [InlineData("proof-read", "material", true)]
    [InlineData("proof-read", "material", false)]
    [InlineData("proof-read", "header", false)]
    [InlineData("proof-read", "product", true)]
    [InlineData("proof-read", "journal", true)]
    [InlineData("proof-read", "leg", false)]
    public async Task WP1113R6_cost_late_change_cannot_join_outer_save(string at, string target, bool detect)
    {
        var save = new CostVoucherSave();
        var read = new CostProofRead(save);
        await using var harness = await Seed(save, read);
        var (line, _, service) = await CostSetup(harness, "none");
        var db = harness.Db;
        var order = db.PurchaseOrders.Local.Single();
        var material = db.PoConsignMaterials.Local.Single();
        await using var outer = await db.Database.BeginTransactionAsync();
        db.FinSequences.Add(new FinSequence { SeqKey = "SIMVR4A", SeqDate = "2027-01", CurrentValue = 73 });
        await db.SaveChangesAsync();
        var changes = 0;
        void Change()
        {
            db.ChangeTracker.AutoDetectChangesEnabled = detect;
            switch (target)
            {
                case "material": material.ConsignUnitCost = 30.01m; break;
                case "header": order.SupplierId = "OTHER"; break;
                case "product": line.UnitPrice = 20.01m; break;
                case "journal": db.JournalEntries.Local.Single().VoucherDate = CashPostingDate.AddTicks(10); break;
                case "leg": db.JournalLines.Local.Single(row => row.Debit > 0).Debit++; break;
                default: throw new ArgumentOutOfRangeException(nameof(target));
            }
            changes++;
        }

        if (at == "voucher-save") save.OnVoucher = Change;
        else read.OnProof = Change;
        save.Armed = true;
        var error = await Record.ExceptionAsync(() => service.CalcFinishedCostAsync(line.PoNo, 1, 4m, "SIMULATED"));
        save.Armed = false;
        Assert.Equal(1, changes);
        Assert.True(save.VoucherAt > 1 && save.Saved);
        if (at == "proof-read") Assert.Equal(1, read.Reads);
        Assert.Equal(detect, db.ChangeTracker.AutoDetectChangesEnabled);
        db.ChangeTracker.AutoDetectChangesEnabled = true;
        Assert.Equal("E-PUR-078", Assert.IsType<InvalidOperationException>(error).Message);
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(("SIM-PO", 10m, 10m), (order.SupplierId, line.UnitPrice, material.ConsignUnitCost));
        Assert.Empty(db.JournalEntries.Local);
        Assert.Empty(db.JournalLines.Local);
        Assert.False(db.ChangeTracker.HasChanges());
        await Check(db, false);

        db.FinSequences.Add(new FinSequence { SeqKey = "SIMVR4B", SeqDate = "2027-01", CurrentValue = 91 });
        await db.SaveChangesAsync();
        await Check(db, true);
        await outer.CommitAsync();
        await using var fresh = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await Check(fresh, true);

        async Task Check(CP6Context context, bool later)
        {
            var header = await context.PurchaseOrders.AsNoTracking().SingleAsync(row => row.Id == order.Id);
            var product = await context.PurchaseOrderLines.AsNoTracking().SingleAsync(row => row.Id == line.Id);
            var source = await context.PoConsignMaterials.AsNoTracking().SingleAsync(row => row.Id == material.Id);
            Assert.Equal((harness.Tenant, 2, "SIM-PO"), (header.TenantId, header.Type, header.SupplierId));
            Assert.Equal((harness.Tenant, header.PoNo, 1, "SIM-FG", 10m),
                (product.TenantId, product.PoNo, product.LineNo, product.ItemId, product.UnitPrice));
            Assert.Equal((harness.Tenant, header.PoNo, 1, "SIM-MAT", 2m, 10m),
                (source.TenantId, source.PoNo, source.LineNo, source.ConsignItemId, source.ConsignQty, source.ConsignUnitCost));
            Assert.False(await context.JournalEntries.AnyAsync());
            Assert.False(await context.JournalLines.AnyAsync());
            Assert.Equal(0, await PostingCount(context));
            var sequences = await context.FinSequences.AsNoTracking().ToArrayAsync();
            Assert.DoesNotContain(sequences, row => row.SeqKey == "GL");
            Assert.Contains(sequences, row => row.SeqKey == "SIMVR4A" && row.CurrentValue == 73);
            Assert.Equal(later, sequences.Any(row => row.SeqKey == "SIMVR4B" && row.CurrentValue == 91));
        }
    }
}
