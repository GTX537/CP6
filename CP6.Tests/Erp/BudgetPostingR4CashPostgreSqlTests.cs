using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task AssertNoCashPosting(CP6Context db)
    {
        Assert.False(await db.Payments.AnyAsync());
        Assert.False(await db.Receipts.AnyAsync());
        Assert.False(await db.JournalEntries.AnyAsync());
        Assert.False(await db.JournalLines.AnyAsync());
        Assert.Equal(0, await PostingCount(db));
    }

    [TenantManagementPostgresTheory]
    [InlineData("AP.Payment")]
    [InlineData("AP.Prepayment")]
    [InlineData("AR.Receipt")]
    [InlineData("AR.Advance")]
    public async Task WP1113R4_tracked_cash_change_rejects_before_GL_and_rolls_back_savepoint(string kind)
    {
        await using var harness = await Seed();
        var payment = kind.StartsWith("AP.", StringComparison.Ordinal);
        var (_, bank) = await CashSetup(harness, payment);
        var db = harness.Db;
        var probe = new CashProbe(db, _ =>
        {
            if (payment) db.Payments.Local.Single().Amount = 80m;
            else db.Receipts.Local.Single().Amount = 80m;
        });
        await using var outer = await db.Database.BeginTransactionAsync();
        var result = await WriteCash(db, probe, bank, kind, Guid.NewGuid());
        await outer.CommitAsync();
        Assert.True(probe.SawOriginal);
        await using var fresh = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await AssertNoCashPosting(fresh);
        Assert.Equal("BUDGET_SOURCE_UNPROVEN", result.Code);
    }

    private sealed class CashAfterLink(bool payment) : SaveChangesInterceptor
    {
        internal int Changed { get; private set; }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not CP6Context db || Changed != 0) return result;
            if (payment && db.Payments.Local.SingleOrDefault()?.JournalEntryId is Guid journal)
                Changed = await db.JournalEntries.Where(row => row.Id == journal)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.VoucherDate, CashPostingDate.AddTicks(10)), cancellationToken);
            if (!payment && db.Receipts.Local.SingleOrDefault()?.JournalEntryId is Guid linked)
                Changed = await db.Receipts.Where(row => row.JournalEntryId == linked)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.FxRate, 1.6m), cancellationToken);
            return result;
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WP1113R4_final_persisted_cash_and_GL_are_rechecked_after_link(bool payment)
    {
        var fault = new CashAfterLink(payment);
        await using var harness = await Seed(fault);
        var (_, bank) = await CashSetup(harness, payment);
        var db = harness.Db;
        await using var outer = await db.Database.BeginTransactionAsync();
        var result = await WriteCash(db, new AutoVoucherEngine(db, Writer(db)), bank,
            payment ? "AP.Payment" : "AR.Receipt", Guid.NewGuid());
        await outer.CommitAsync();
        Assert.Equal(1, fault.Changed);
        await using var fresh = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await AssertNoCashPosting(fresh);
        Assert.Equal("BUDGET_SOURCE_UNPROVEN", result.Code);
    }

    [TenantManagementPostgresTheory]
    [InlineData("AP.Payment", 7, null)]
    [InlineData("AR.Receipt", 7, "JPY")]
    [InlineData("AP.Prepayment", 17, "USD")]
    [InlineData("AR.Advance", 10, "USD")]
    public async Task WP1113R4_cash_committed_original_and_effect_use_stored_microseconds(
        string kind, int ticks, string? currency)
    {
        await using var harness = await Seed();
        var payment = kind.StartsWith("AP.", StringComparison.Ordinal);
        var (_, bank) = await CashSetup(harness, payment);
        var db = harness.Db;
        var id = Guid.NewGuid();
        var amount = currency == "USD" ? 40m : 60m;
        var rate = currency == "USD" ? 1.5m : 1m;
        var expected = CashPostingDate.AddTicks(ticks < 10 ? 0 : 10);
        DateTime? eventDate = null;
        var probe = new CashProbe(db, evt => eventDate = evt.BizDate);
        var result = await WriteCash(db, probe, bank, kind, id, amount, CashPostingDate.AddTicks(ticks), currency);
        Assert.True(result.Ok, result.Code);
        Assert.Equal(expected, eventDate);
        await using var fresh = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        var journal = await fresh.JournalEntries.AsNoTracking().Include(row => row.Lines).SingleAsync();
        var original = payment
            ? await fresh.Payments.AsNoTracking().Select(row => new { row.Id, row.Amount, row.CurrencyCd, row.FxRate,
                Date = row.PayDate, row.JournalEntryId }).SingleAsync()
            : await fresh.Receipts.AsNoTracking().Select(row => new { row.Id, row.Amount, row.CurrencyCd, row.FxRate,
                Date = row.ReceiptDate, row.JournalEntryId }).SingleAsync();
        Assert.Equal((id, amount, currency, rate, expected, journal.Id),
            (original.Id, original.Amount, original.CurrencyCd, original.FxRate, original.Date, original.JournalEntryId!.Value));
        Assert.Equal(expected, journal.VoucherDate);
        Assert.Equal(60m, journal.Lines.Sum(row => row.Debit));
        Assert.Equal(60m, journal.Lines.Sum(row => row.Credit));
        Assert.All(journal.Lines, row =>
        {
            Assert.Equal(currency == "USD" ? currency : null, row.CurrencyCd);
            Assert.Equal(currency == "USD" ? amount : (decimal?)null, row.OrigAmount);
            Assert.Equal(currency == "USD" ? rate : (decimal?)null, row.FxRate);
        });
        await VerifyCharge(fresh, id, kind, journal);
    }

    [TenantManagementPostgresTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task WP1113R4_cash_wrong_microsecond_or_day_leaves_no_writes(bool payment, bool wrongDay)
    {
        await using var harness = await Seed();
        var (_, bank) = await CashSetup(harness, payment);
        var probe = new CashProbe(harness.Db, evt =>
            evt.BizDate = wrongDay ? evt.BizDate.AddDays(1) : evt.BizDate.AddTicks(10));
        var result = await WriteCash(harness.Db, probe, bank, payment ? "AP.Payment" : "AR.Receipt",
            Guid.NewGuid(), date: CashPostingDate.AddTicks(10));
        Assert.Equal("BUDGET_SOURCE_UNPROVEN", result.Code);
        await using var fresh = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await AssertNoCashPosting(fresh);
    }
}
