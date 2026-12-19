using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static PostingRule SimulatedRule(PostingBook book, string kind, VoucherSource source, string field = "Amount") => new()
    {
        EventType = kind, VoucherSource = source, Name = "隔离模拟 " + kind,
        Lines = [
            new() { LineNo = 1, Source = RuleLineSource.FixedRole, Side = PostingSide.Debit,
                AccountRole = "SIM-A", AmountField = field, FallbackAccountId = book.Expense },
            new() { LineNo = 2, Source = RuleLineSource.FixedRole, Side = PostingSide.Credit,
                AccountRole = "SIM-CASH", AmountField = field, FallbackAccountId = book.Cash },
        ],
    };

    private static ArInvoiceService Receivable(CP6Context db) =>
        new(db, new AutoVoucherEngine(db, Writer(db)), Writer(db), new FinSequenceService(db));

    private async Task<(PostingBook Book, ArInvoice Bill)> PrepareCostSource(Harness harness)
    {
        var book = await MixedPolicies(harness, exemptAp: true);
        var db = harness.Db;
        await PublishBudgetPolicy(harness, book.Fixture, "NOT_APPLICABLE", "LEGACY_GL_COST", "LEGACY_GL_AR", "LEGACY_GL_INVENTORY");
        db.PostingRules.AddRange(SimulatedRule(book, "AR.Cogs", VoucherSource.Cost),
            SimulatedRule(book, "AR.CogsReversal", VoucherSource.Cost), SimulatedRule(book, "AR.Revenue", VoucherSource.AR, "GrossAmount"));
        await db.SaveChangesAsync();
        var bill = new ArInvoice
        {
            CustomerId = "SIM-AR", InvoiceDate = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue), CostAmount = 120,
            DueDate = BudgetApprovalDate.AddDays(2).ToDateTime(TimeOnly.MinValue),
            Lines = [new() { Qty = 1, Amount = 180, UnitPrice = 180 }],
        };
        var created = await Receivable(db).CreateAsync(bill, "SIMULATED");
        Assert.True(created.Ok, created.Code);
        return (book, bill);
    }

    [CurrentPermissionPostgresFact]
    public Task WP1113R2_B02_missing_AR_invoice_cannot_claim_cost_NA() => RejectCost("missing");

    [CurrentPermissionPostgresFact]
    public Task WP1113R2_B02_wrong_cost_cannot_claim_cost_NA() => RejectCost("amount");

    [CurrentPermissionPostgresFact]
    public Task WP1113R2_B02_wrong_direction_cannot_claim_cost_NA() => RejectCost("direction");

    [CurrentPermissionPostgresFact]
    public Task WP1113R2_B02_wrong_date_cannot_claim_cost_NA() => RejectCost("date");

    [CurrentPermissionPostgresFact]
    public Task WP1113R2_B02_wrong_effect_cannot_claim_cost_NA() => RejectCost("effect");

    private async Task RejectCost(string mismatch)
    {
        await using var harness = await Seed();
        var (book, bill) = await PrepareCostSource(harness);
        var db = harness.Db;
        var input = new FinBizEvent
        {
            EventType = mismatch == "direction" ? "AR.CogsReversal" : "AR.Cogs", Source = VoucherSource.Cost,
            SourceDocNo = mismatch == "missing" ? "SIM-MISSING" : bill.No,
            BizDate = mismatch == "date" ? bill.InvoiceDate.AddDays(1) : bill.InvoiceDate,
        };
        input.HeaderAmounts["Amount"] = mismatch == "amount" ? 121 : bill.CostAmount;
        FinResult result;
        if (mismatch == "effect")
        {
            var different = Voucher(book, 121, VoucherSource.Cost);
            different.SourceDocNo = bill.No;
            var rule = await db.PostingRules.Include(row => row.Lines).SingleAsync(row => row.EventType == input.EventType);
            result = await Writer(db).AutoPostGeneratedAsync(different, input, rule, false);
        }
        else result = await new AutoVoucherEngine(db, Writer(db)).GenerateAsync(input);
        Assert.Equal("BUDGET_SOURCE_UNPROVEN", result.Code);
        Assert.False(await db.JournalEntries.AnyAsync());
        Assert.Equal(0, await PostingCount(db));
        Assert.Equal(ArInvoiceStatus.Draft, (await db.ArInvoices.AsNoTracking().SingleAsync()).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R2_B02_real_AR_cost_and_AP_under_NA_bind_distinct_rule_and_document_ids()
    {
        await using var harness = await Seed();
        var (book, bill) = await PrepareCostSource(harness);
        var db = harness.Db;
        var result = await Receivable(db).PostAsync(bill.Id, "SIMULATED");
        Assert.True(result.Ok, result.Code);
        var ap = await PostInvoice(db, book, 120);
        Assert.Equal(3, await PostingCount(db));
        await Verify(bill.CostJournalEntryId!.Value, bill.Id, "AR.Cogs");
        await Verify(bill.JournalEntryId!.Value, bill.Id, "AR.Revenue");
        await Verify(ap.Id, (await db.ApInvoices.AsNoTracking().SingleAsync()).Id, "AP.InvoicePosted");

        async Task Verify(Guid journal, Guid document, string kind)
        {
            var payload = await db.Database.SqlQuery<byte[]>($"""
                SELECT payload AS "Value" FROM cp6_budget_approval_v1.postings
                WHERE tenant_id={harness.Tenant} AND journal_id={journal} AND applicability='NOT_APPLICABLE'
                """).SingleAsync();
            using var json = JsonDocument.Parse(payload);
            var origin = json.RootElement.GetProperty("Origin");
            Assert.Equal(document, origin.GetProperty("Id").GetGuid());
            Assert.Equal(kind, origin.GetProperty("Kind").GetString());
            Assert.Equal(await db.PostingRules.Where(row => row.EventType == kind).Select(row => row.Id).SingleAsync(),
                origin.GetProperty("RuleId").GetGuid());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R2_B02_template_alone_is_not_an_original_for_any_other_event()
    {
        await using var harness = await Seed();
        var (book, _) = await PrepareCostSource(harness);
        var db = harness.Db;
        (string Kind, VoucherSource Source)[] cases = [
            ("AR.CreditMemo", VoucherSource.AR), ("AR.Receipt", VoucherSource.AR), ("AR.Advance", VoucherSource.AR),
            ("AP.Payment", VoucherSource.AP), ("AP.Prepayment", VoucherSource.AP), ("Subcontract.CostPosted", VoucherSource.Cost),
            ("Inventory.Received", VoucherSource.Inventory), ("Inventory.Scrapped", VoucherSource.Inventory),
            ("Inventory.AdjustGain", VoucherSource.Inventory), ("Inventory.AdjustLoss", VoucherSource.Inventory),
        ];
        db.PostingRules.AddRange(cases.Select(item => SimulatedRule(book, item.Kind, item.Source)));
        await db.SaveChangesAsync();
        var accepted = new List<string>();
        foreach (var (kind, source) in cases.Append(("AR.Revenue", VoucherSource.AR)))
        {
            var input = new FinBizEvent { EventType = kind, Source = source, SourceDocNo = Guid.NewGuid().ToString("N")[..22],
                BizDate = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue) };
            input.HeaderAmounts[kind == "AR.Revenue" ? "GrossAmount" : "Amount"] = 120;
            var decision = await new AutoVoucherEngine(db, Writer(db)).GenerateAsync(input);
            if (decision.Code != "BUDGET_SOURCE_UNPROVEN") accepted.Add(kind);
        }
        Assert.Empty(accepted);
        Assert.False(await db.JournalEntries.AnyAsync());
        Assert.Equal(0, await PostingCount(db));
    }
}
