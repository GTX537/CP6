using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public Task WP1113R2_B03_january_then_february_only_one_AP_posts() => CheckYtdOrder(0, false);

    [CurrentPermissionPostgresFact]
    public Task WP1113R2_B03_february_then_january_only_one_AP_posts() => CheckYtdOrder(1, false);

    [CurrentPermissionPostgresFact]
    public Task WP1113R2_B03_january_holds_root_february_waits() => CheckYtdOrder(0, true);

    [CurrentPermissionPostgresFact]
    public Task WP1113R2_B03_february_holds_root_january_waits() => CheckYtdOrder(1, true);

    private async Task CheckYtdOrder(int month, bool competing)
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness, ytd: true);
        var db = harness.Db;
        var first = await Invoice(db, book, 60, month);
        var second = await Invoice(db, book, 60, 1 - month);
        var denied = await OrderedPosts(harness, competing, connection => Payable(connection).PostAsync(first.Id, "SIMULATED"),
            connection => Payable(connection).PostAsync(second.Id, "SIMULATED"));
        Assert.Equal("E-A5-BUDGET-EXCEEDED", denied.Code);
        Assert.Equal(ApInvoiceStatus.Posted, (await db.ApInvoices.AsNoTracking().SingleAsync(row => row.Id == first.Id)).Status);
        var draft = await db.ApInvoices.AsNoTracking().SingleAsync(row => row.Id == second.Id);
        Assert.Equal(ApInvoiceStatus.Draft, draft.Status);
        Assert.Null(draft.JournalEntryId);
        Assert.Equal(first.No, (await db.JournalEntries.AsNoTracking().SingleAsync()).SourceDocNo);
        Assert.Equal(1, await PostingCount(db));
    }

    private async Task<FinResult> OrderedPosts(Harness harness, bool competing,
        Func<CP6Context, Task<FinResult>> first, Func<CP6Context, Task<FinResult>> second)
    {
        await using var holder = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await using var waiter = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await using var transaction = await holder.Database.BeginTransactionAsync();
        var posted = await first(holder);
        Assert.True(posted.Ok, posted.Code);
        if (!competing)
        {
            await transaction.CommitAsync();
            return await second(waiter);
        }
        var blocker = await holder.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
        await waiter.Database.OpenConnectionAsync();
        var waiting = await waiter.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
        var result = second(waiter);
        var blocked = false;
        for (var attempt = 0; attempt < 200 && !result.IsCompleted; attempt++)
        {
            blocked = await holder.Database.SqlQuery<bool>($"""
                SELECT {blocker}=ANY(pg_blocking_pids({waiting})) AS "Value"
                """).SingleAsync();
            if (blocked) break;
            await Task.Delay(25);
        }
        await transaction.CommitAsync();
        var decision = await result.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(blocked);
        return decision;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R2_B03_later_release_cannot_mask_intermediate_YTD_excess()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness, ytd: true);
        var db = harness.Db;
        var february = await Invoice(db, book, 60, 1);
        Assert.True((await Payable(db).PostAsync(february.Id, "SIMULATED")).Ok);
        var service = Writer(db);
        Assert.True((await service.ReverseAsync(february.JournalEntryId!.Value, "SIMULATED", "三月镜像", false, harness.User)).Ok);
        var mirror = await db.JournalEntries.SingleAsync(row => row.ReverseOfId == february.JournalEntryId);
        mirror.VoucherDate = BudgetApprovalDate.AddMonths(2).ToDateTime(TimeOnly.MinValue);
        mirror.PeriodId = await db.FiscalPeriods.Where(row => row.FiscalYear == 2027 && row.PeriodNo == 3)
            .Select(row => row.Id).SingleAsync();
        await db.SaveChangesAsync();
        Assert.True((await service.PostAsync(mirror.Id, "模拟复核", book.Fixture.Reviewer)).Ok);
        var january = await Invoice(db, book, 60);
        Assert.Equal("E-A5-BUDGET-EXCEEDED", (await Payable(db).PostAsync(january.Id, "SIMULATED")).Code);
        var march = await Invoice(db, book, 100, 2);
        Assert.True((await Payable(db).PostAsync(march.Id, "SIMULATED")).Ok);
        Assert.Equal(3, await PostingCount(db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R2_B04_posted_mirror_cannot_be_reversed_again_and_full_amount_is_available()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness);
        var db = harness.Db;
        var original = await PostInvoice(db, book, 60);
        var service = Writer(db);
        Assert.True((await service.ReverseAsync(original.Id, "SIMULATED", "首次", true)).Ok);
        var mirror = await db.JournalEntries.AsNoTracking().SingleAsync(row => row.ReverseOfId == original.Id);
        foreach (var automatic in new[] { false, true })
        {
            var denied = await service.ReverseAsync(mirror.Id, "SIMULATED", "再次", automatic, harness.User);
            Assert.Equal("BUDGET_MIRROR_UNPROVEN", denied.Code);
            var retained = await db.JournalEntries.AsNoTracking().SingleAsync(row => row.Id == mirror.Id);
            Assert.Equal(JournalStatus.Posted, retained.Status);
            Assert.Null(retained.ReversedById);
            Assert.Equal(original.Id, retained.ReverseOfId);
            Assert.Equal(2, await db.JournalEntries.CountAsync());
            Assert.Equal(2, await PostingCount(db));
        }
        await PostInvoice(db, book, 100);
        Assert.Equal(3, await PostingCount(db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R2_B04_unregistered_reversal_retains_legacy_review_behavior()
    {
        await using var harness = await Seed();
        var db = harness.Db;
        var period = await SimulatedFiscalCalendar.PrepareAsync(db, BudgetApprovalDate.ToDateTime(TimeOnly.MinValue));
        var expense = new GlAccount { Code = "SIM-01", Name = "模拟费用", Type = AccountType.Expense };
        var cash = new GlAccount { Code = "SIM-02", Name = "模拟现金", Type = AccountType.Asset };
        db.GlAccounts.AddRange(expense, cash);
        await db.SaveChangesAsync();
        var service = Writer(db);
        var entry = new JournalEntry
        {
            Source = VoucherSource.AP, VoucherDate = period.PeriodStart, SourceDocNo = "SIMULATED-LEGACY",
            Lines = [new() { AccountId = expense.Id, Debit = 60 }, new() { AccountId = cash.Id, Credit = 60 }],
        };
        Assert.True((await service.AutoPostAsync(entry)).Ok);
        Assert.True((await service.ReverseAsync(entry.Id, "SIMULATED", "旧入口", true)).Ok);
        var mirror = await db.JournalEntries.AsNoTracking().SingleAsync(row => row.ReverseOfId == entry.Id);
        Assert.True((await service.ReverseAsync(mirror.Id, "SIMULATED", "旧入口复核", false, harness.User)).Ok);
        Assert.Equal(JournalStatus.PendingReview, (await db.JournalEntries.AsNoTracking()
            .SingleAsync(row => row.ReverseOfId == mirror.Id)).Status);
        Assert.Equal(0, await PostingCount(db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R2_B04_two_manual_reversals_wait_and_only_one_draft_wins()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness);
        var db = harness.Db;
        var original = await PostInvoice(db, book, 60);
        var denied = await OrderedPosts(harness, true, Reverse, Reverse);
        Assert.False(denied.Ok);
        var mirror = await db.JournalEntries.AsNoTracking().SingleAsync(row => row.ReverseOfId == original.Id);
        Assert.Equal(JournalStatus.PendingReview, mirror.Status);
        Assert.Equal(mirror.Id, (await db.JournalEntries.AsNoTracking().SingleAsync(row => row.Id == original.Id)).ReversedById);
        Assert.Equal(1, await PostingCount(db));

        Task<FinResult> Reverse(CP6Context connection) => Writer(connection).ReverseAsync(original.Id, "SIMULATED", "竞争", false, harness.User);
    }
}
