using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed record PostingBook(BudgetApprovalFixture Fixture, Guid Expense, Guid Cash, Guid ApPolicy, Guid ManualPolicy);

    private static JournalEntryService Writer(CP6Context db) => new(db, new FiscalPeriodService(db, 1), new FinSequenceService(db));

    private async Task<PostingBook> MixedPolicies(Harness harness, bool exemptAp = false, bool exemptMirror = false, bool ytd = false)
    {
        var fixture = await SetupBudgetApproval(harness, ytd: ytd);
        await BindBudgetAccounts(harness, fixture);
        var db = harness.Db;
        var accounts = await db.GlAccounts.Where(row => row.Code == "SIM-A" || row.Code == "SIM-CASH")
            .ToDictionaryAsync(row => row.Code, row => row.Id);
        var ap = await PublishBudgetPolicy(harness, fixture, exemptAp ? "NOT_APPLICABLE" : "REQUIRED", "LEGACY_GL_AP");
        var manual = await PublishBudgetPolicy(harness, fixture, exemptAp ? "REQUIRED" : "NOT_APPLICABLE", "LEGACY_GL_MANUAL");
        await PublishBudgetPolicy(harness, fixture, exemptMirror ? "NOT_APPLICABLE" : "REQUIRED", "LEGACY_GL_REVERSAL");
        var decision = await BudgetVote(harness, fixture, "approve");
        await DeliverBudgetDecision(harness, fixture);
        await ApplyBudget(harness, fixture, new(Guid.NewGuid(), fixture.Original.SubmissionId, decision.Value.DecisionId,
            fixture.Pending.Rv!, null, "隔离模拟：混合政策"));
        var cash = accounts["SIM-CASH"];
        db.PostingRules.Add(new PostingRule
        {
            EventType = "AP.InvoicePosted", VoucherSource = VoucherSource.AP, Name = "隔离模拟应付发票",
            Lines = [
                new() { LineNo = 1, Source = RuleLineSource.DocumentLines, Side = PostingSide.Debit,
                    LineAccountField = "ExpenseAccountId", LineAmountField = "Amount" },
                new() { LineNo = 2, Source = RuleLineSource.FixedRole, Side = PostingSide.Credit,
                    AccountRole = "SIM-CASH", AmountField = "GrossAmount", FallbackAccountId = cash },
            ],
        });
        await db.SaveChangesAsync();
        return new(fixture, accounts["SIM-A"], cash, ap, manual);
    }

    private static ApInvoiceService Payable(CP6Context db) =>
        new(db, new AutoVoucherEngine(db, Writer(db)), new FinSequenceService(db));

    private static async Task<ApInvoice> Invoice(CP6Context db, PostingBook book, decimal amount, int offsetMonths = 0)
    {
        var invoice = new ApInvoice
        {
            SupplierId = "SIM-AP", InvoiceDate = BudgetApprovalDate.AddMonths(offsetMonths).ToDateTime(TimeOnly.MinValue),
            DueDate = BudgetApprovalDate.AddMonths(offsetMonths).AddDays(1).ToDateTime(TimeOnly.MinValue),
            Lines = [new() { ExpenseAccountId = book.Expense, Amount = amount, Qty = 1, UnitPrice = amount }],
        };
        var created = await Payable(db).CreateAsync(invoice, "SIMULATED");
        Assert.True(created.Ok, created.Code);
        return invoice;
    }

    private static JournalEntry Voucher(PostingBook book, decimal amount, VoucherSource source) => new()
    {
        Id = Guid.NewGuid(), No = Guid.NewGuid().ToString("N")[..24], Source = source,
        VoucherDate = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue),
        Lines = [
            new() { LineNo = 1, AccountId = book.Expense, Debit = Math.Max(amount, 0), Credit = Math.Max(-amount, 0) },
            new() { LineNo = 2, AccountId = book.Cash, Credit = Math.Max(amount, 0), Debit = Math.Max(-amount, 0) },
        ],
    };

    private static async Task<FinResult> Manual(Harness harness, PostingBook book, JournalEntry entry)
    {
        var service = Writer(harness.Db);
        var id = await service.CreateDraftAsync(entry, "模拟制单", harness.User);
        var submitted = await service.SubmitForReviewAsync(id);
        Assert.True(submitted.Ok, submitted.Code);
        return await service.PostAsync(id, "模拟复核", book.Fixture.Reviewer);
    }

    private static Task<int> PostingCount(CP6Context db) => db.Database.SqlQuery<int>($"""
        SELECT count(*)::int AS "Value" FROM cp6_budget_approval_v1.postings WHERE tenant_id={db.CurrentTenantId}
        """).SingleAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B01_mixed_60_negative_60_60_refuses_last_AP_without_residue()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness);
        var db = harness.Db;
        var invoice = await Invoice(db, book, 60);
        Assert.True((await Payable(db).PostAsync(invoice.Id, "SIMULATED")).Ok);
        Assert.True((await Manual(harness, book, Voucher(book, -60, VoucherSource.Manual))).Ok);
        var next = await Invoice(db, book, 60);
        var denied = await Payable(db).PostAsync(next.Id, "SIMULATED");
        Assert.Equal("E-A5-BUDGET-EXCEEDED", denied.Code);
        Assert.False(await db.JournalEntries.AnyAsync(row => row.SourceDocNo == next.No));
        Assert.Equal(2, await PostingCount(db));
        Assert.Equal(ApInvoiceStatus.Draft, (await db.ApInvoices.AsNoTracking().SingleAsync(row => row.Id == next.Id)).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B02_manual_120_claiming_AP_is_not_exempt_but_real_AP_is()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness, exemptAp: true);
        var db = harness.Db;
        var invoice = await Invoice(db, book, 120);
        var attempt = Voucher(book, 120, VoucherSource.AP);
        attempt.SourceDocNo = invoice.No;
        attempt.AutoPosted = true;
        var denied = await Manual(harness, book, attempt);
        Assert.False(denied.Ok);
        Assert.Equal(0, await PostingCount(db));
        Assert.Equal(JournalStatus.PendingReview, (await db.JournalEntries.AsNoTracking().SingleAsync(row => row.Id == attempt.Id)).Status);
        var posted = await Payable(db).PostAsync(invoice.Id, "SIMULATED");
        Assert.True(posted.Ok, posted.Code);
        Assert.Equal(book.ApPolicy, await db.Database.SqlQuery<Guid>($"""
            SELECT policy_id AS "Value" FROM cp6_budget_approval_v1.postings
            WHERE tenant_id={harness.Tenant} AND applicability='NOT_APPLICABLE'
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B02_existing_pending_AP_and_raw_auto_are_not_origin_evidence()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness, exemptAp: true);
        var db = harness.Db;
        var pending = Voucher(book, 120, VoucherSource.AP);
        pending.Status = JournalStatus.PendingReview;
        pending.MakerId = "隔离制单";
        pending.AutoPosted = true;
        pending.PeriodId = await db.FiscalPeriods.Where(row => row.FiscalYear == 2027 && row.PeriodNo == 1)
            .Select(row => row.Id).SingleAsync();
        db.JournalEntries.Add(pending);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var result = await Writer(db).PostAsync(pending.Id, "模拟复核", book.Fixture.Reviewer);
        Assert.False(result.Ok);
        var raw = Voucher(book, 120, VoucherSource.AP);
        raw.SourceDocNo = "SIMULATED-AP";
        Assert.False((await Writer(db).AutoPostAsync(raw)).Ok);
        Assert.Equal(0, await PostingCount(db));
    }
}
