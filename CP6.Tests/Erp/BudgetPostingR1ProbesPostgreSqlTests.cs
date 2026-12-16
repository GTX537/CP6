using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<JournalEntry> PostInvoice(CP6Context db, PostingBook book, decimal amount)
    {
        var bill = await Invoice(db, book, amount);
        var result = await Payable(db).PostAsync(bill.Id, "SIMULATED");
        Assert.True(result.Ok, result.Code);
        return await db.JournalEntries.AsNoTracking().Include(row => row.Lines).SingleAsync(row =>
            row.Source == VoucherSource.AP && row.SourceDocNo == bill.No && row.Status == JournalStatus.Posted);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B01_old_unproven_negative_and_split_NA_rows_never_restore_capacity()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness);
        var db = harness.Db;
        var source = await PostInvoice(db, book, 60);
        var legacy = Voucher(book, -60, VoucherSource.Manual);
        legacy.Status = JournalStatus.Posted;
        legacy.MakerId = "旧制单人";
        legacy.PeriodId = source.PeriodId;
        db.JournalEntries.Add(legacy);
        await db.SaveChangesAsync();
        var split = Voucher(book, -60, VoucherSource.Manual);
        split.Lines[0].Credit = 100;
        split.Lines.Add(new JournalLine { AccountId = book.Expense, Debit = 40, LineNo = 3 });
        Assert.True((await Manual(harness, book, split)).Ok);
        var next = await Invoice(db, book, 60);
        var refused = await Payable(db).PostAsync(next.Id, "SIMULATED");
        Assert.Equal("E-A5-BUDGET-EXCEEDED", refused.Code);
        Assert.Equal(2, await PostingCount(db));
        Assert.False(await db.JournalEntries.AnyAsync(row => row.SourceDocNo == next.No));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B01_exempt_reversal_does_not_release_a_required_charge()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness, exemptMirror: true);
        var db = harness.Db;
        var source = await PostInvoice(db, book, 60);
        Assert.True((await Writer(db).ReverseAsync(source.Id, "SIMULATED", "隔离模拟免检红冲", true)).Ok);
        var next = await Invoice(db, book, 60);
        var denied = await Payable(db).PostAsync(next.Id, "SIMULATED");
        Assert.Equal("E-A5-BUDGET-EXCEEDED", denied.Code);
        Assert.Equal(2, await PostingCount(db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B01_B02_reviewed_mirror_releases_once_replay_and_competing_AP_conserve_quota()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness);
        var db = harness.Db;
        var source = await PostInvoice(db, book, 60);
        var service = Writer(db);
        var reversed = await service.ReverseAsync(source.Id, "隔离模拟", "待复核红冲", false, harness.User);
        Assert.True(reversed.Ok, reversed.Code);
        var mirror = await db.JournalEntries.AsNoTracking().SingleAsync(row => row.ReverseOfId == source.Id);
        var next = await Invoice(db, book, 60);
        Assert.Equal("E-A5-BUDGET-EXCEEDED", (await Payable(db).PostAsync(next.Id, "SIMULATED")).Code);
        var posted = await service.PostAsync(mirror.Id, "模拟复核", book.Fixture.Reviewer);
        Assert.True(posted.Ok, posted.Code);
        Assert.False((await service.PostAsync(mirror.Id, "模拟复核", book.Fixture.Reviewer)).Ok);
        Assert.False((await service.ReverseAsync(source.Id, "隔离模拟", "禁止重复冲销", true)).Ok);
        Assert.Equal(2, await PostingCount(db));
        var another = await Invoice(db, book, 60);
        var contenders = await Task.WhenAll(Post(next.Id), Post(another.Id));
        var winner = Assert.Single(contenders, item => item.Result.Ok);
        Assert.Equal("E-A5-BUDGET-EXCEEDED", Assert.Single(contenders, item => !item.Result.Ok).Result.Code);
        Assert.False((await Post(winner.Id)).Result.Ok);
        Assert.Equal(3, await PostingCount(db));
        Assert.Equal(1, await db.JournalEntries.CountAsync(row => row.ReverseOfId == source.Id));

        async Task<(Guid Id, FinResult Result)> Post(Guid id)
        {
            await using var connection = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
            return (id, await Payable(connection).PostAsync(id, "SIMULATED"));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B02_false_pending_reversal_without_origin_backlink_cannot_use_NA()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness, exemptMirror: true);
        var db = harness.Db;
        var source = await PostInvoice(db, book, 60);
        var forged = Voucher(book, -60, VoucherSource.Reversal);
        forged.ReverseOfId = source.Id;
        forged.SourceDocNo = source.No;
        forged.PeriodId = source.PeriodId;
        forged.MakerId = "隔离模拟";
        forged.Status = JournalStatus.PendingReview;
        db.JournalEntries.Add(forged);
        await db.SaveChangesAsync();
        var denied = await Writer(db).PostAsync(forged.Id, "模拟复核", book.Fixture.Reviewer);
        Assert.False(denied.Ok);
        Assert.Equal(1, await PostingCount(db));
        Assert.Null((await db.JournalEntries.AsNoTracking().SingleAsync(row => row.Id == source.Id)).ReversedById);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B02_automatic_document_number_and_AP_label_alone_cannot_choose_NA()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness, exemptAp: true);
        var db = harness.Db;
        var invoice = await Invoice(db, book, 1);
        var fabricated = Voucher(book, 120, VoucherSource.AP);
        fabricated.SourceDocNo = invoice.No;
        var result = await Writer(db).AutoPostAsync(fabricated);
        Assert.False(result.Ok);
        Assert.Equal(0, await PostingCount(db));
        Assert.False(await db.JournalEntries.AnyAsync(row => row.Id == fabricated.Id));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B02_unregistered_manual_path_keeps_prior_source_and_behavior()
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
            Lines = [new() { AccountId = expense.Id, Debit = 120 }, new() { AccountId = cash.Id, Credit = 120 }],
        };
        var id = await service.CreateDraftAsync(entry, "模拟制单", harness.User);
        Assert.True((await service.SubmitForReviewAsync(id)).Ok);
        Assert.True((await service.PostAsync(id, "模拟复核", Guid.NewGuid())).Ok);
        var retained = await db.JournalEntries.AsNoTracking().SingleAsync(row => row.Id == id);
        Assert.Equal((VoucherSource.AP, "SIMULATED-LEGACY", JournalStatus.Posted),
            (retained.Source, retained.SourceDocNo, retained.Status));
        Assert.Equal(0, await PostingCount(db));
    }
}
