using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static readonly DateTime CashPostingDate = BudgetApprovalDate.ToDateTime(new TimeOnly(10, 15));

    private sealed class CashProbe(CP6Context db, Action<FinBizEvent> change) : IAutoVoucherEngine
    {
        internal bool SawOriginal { get; private set; }

        public async Task<FinResult> GenerateAsync(FinBizEvent evt)
        {
            SawOriginal = db.Database.CurrentTransaction is not null && (evt.Source == VoucherSource.AP
                ? await db.Payments.AsNoTracking().AnyAsync(row => row.No == evt.SourceDocNo && row.JournalEntryId == null)
                : await db.Receipts.AsNoTracking().AnyAsync(row => row.No == evt.SourceDocNo && row.JournalEntryId == null));
            change(evt);
            return await new AutoVoucherEngine(db, Writer(db)).GenerateAsync(evt);
        }
    }

    private async Task<(PostingBook Book, BankAccount Bank)> CashSetup(Harness harness, bool payment)
    {
        var book = await MixedPolicies(harness);
        var db = harness.Db;
        if (!payment) await PublishBudgetPolicy(harness, book.Fixture, "REQUIRED", "LEGACY_GL_AR");
        var bank = new BankAccount { Code = "SIM-BANK", Name = "模拟收付", GlAccountId = payment ? book.Cash : book.Expense };
        db.BankAccounts.Add(bank);
        foreach (var rule in PostingRuleSeed.BuildRules().Where(row =>
            row.EventType is "AP.Payment" or "AP.Prepayment" or "AR.Receipt" or "AR.Advance"))
        {
            rule.Lines.Single(line => line.Source == RuleLineSource.FixedRole).FallbackAccountId =
                rule.VoucherSource == VoucherSource.AP ? book.Expense : book.Cash;
            db.PostingRules.Add(rule);
        }
        await db.SaveChangesAsync();
        return (book, bank);
    }

    private static Task<FinResult> WriteCash(CP6Context db, IAutoVoucherEngine engine, BankAccount bank,
        string kind, Guid id, decimal amount = 40m, DateTime? date = null, string? currency = "USD")
    {
        var sequence = new FinSequenceService(db);
        if (kind.StartsWith("AP.", StringComparison.Ordinal))
            return new PaymentService(db, engine, Writer(db), sequence).PayAsync(new Payment
            {
                Id = id, SupplierId = "SIM-PARTNER", BankAccountId = bank.Id, PayDate = date ?? CashPostingDate,
                CurrencyCd = currency, FxRate = currency == "USD" ? 1.5m : 1m, Amount = amount, IsPrepayment = kind == "AP.Prepayment",
            }, "SIMULATED");
        return new ReceiptService(db, engine, Writer(db), sequence).ReceiveAsync(new Receipt
        {
            Id = id, CustomerId = "SIM-PARTNER", BankAccountId = bank.Id, ReceiptDate = date ?? CashPostingDate,
            CurrencyCd = currency, FxRate = currency == "USD" ? 1.5m : 1m, Amount = amount, IsAdvance = kind == "AR.Advance",
        }, "SIMULATED");
    }

    private static async Task VerifyCharge(CP6Context db, Guid sourceId, string kind, JournalEntry journal)
    {
        var payload = await db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_budget_approval_v1.postings
            WHERE tenant_id={db.CurrentTenantId} AND journal_id={journal.Id} AND applicability='REQUIRED'
            """).SingleAsync();
        using var json = JsonDocument.Parse(payload);
        var origin = json.RootElement.GetProperty("Origin");
        Assert.Equal(sourceId, origin.GetProperty("Id").GetGuid());
        Assert.Equal(kind, origin.GetProperty("Kind").GetString());
        Assert.Equal(await db.PostingRules.Where(row => row.EventType == kind).Select(row => row.Id).SingleAsync(),
            origin.GetProperty("RuleId").GetGuid());
        var charge = Assert.Single(json.RootElement.GetProperty("matches").EnumerateArray());
        Assert.Equal("60.00", charge.GetProperty("Incoming").GetString());
        Assert.Equal("100.00", charge.GetProperty("Limit").GetString());
        Assert.False(charge.GetProperty("Exceeded").GetBoolean());
        Assert.Equal(1, await PostingCount(db));
    }

    [TenantManagementPostgresTheory]
    [InlineData("AP.Payment")]
    [InlineData("AP.Prepayment")]
    [InlineData("AR.Receipt")]
    [InlineData("AR.Advance")]
    public async Task WP1113R3_cash_original_and_GL_share_one_charge_and_limit(string kind)
    {
        await using var harness = await Seed();
        var payment = kind.StartsWith("AP.", StringComparison.Ordinal);
        var (book, bank) = await CashSetup(harness, payment);
        var db = harness.Db;
        var id = Guid.NewGuid();
        var probe = new CashProbe(db, _ => { });
        var posted = await WriteCash(db, probe, bank, kind, id);
        Assert.True(posted.Ok, posted.Code);
        Assert.True(probe.SawOriginal);
        var engine = new AutoVoucherEngine(db, Writer(db));
        var rejected = await WriteCash(db, engine, bank, kind, Guid.NewGuid());
        Assert.Equal("E-A5-BUDGET-EXCEEDED", rejected.Code);
        var journal = await db.JournalEntries.AsNoTracking().Include(row => row.Lines).SingleAsync();
        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal(CashPostingDate, journal.VoucherDate);
        Assert.Equal(2, journal.Lines.Count);
        Assert.Equal(60m, journal.Lines.Single(line => line.AccountId == book.Expense).Debit);
        Assert.Equal(60m, journal.Lines.Single(line => line.AccountId == book.Cash).Credit);
        Assert.Equal("SIM-PARTNER", journal.Lines.Single(line => line.AccountId != bank.GlAccountId).PartnerId);
        if (payment)
        {
            var original = await db.Payments.AsNoTracking().SingleAsync();
            Assert.Equal((id, journal.Id, journal.SourceDocNo), (original.Id, original.JournalEntryId!.Value, original.No));
        }
        else
        {
            var original = await db.Receipts.AsNoTracking().SingleAsync();
            Assert.Equal((id, journal.Id, journal.SourceDocNo), (original.Id, original.JournalEntryId!.Value, original.No));
        }
        Assert.True((await engine.GenerateAsync(new FinBizEvent
            { Source = journal.Source, SourceDocNo = journal.SourceDocNo!, EventType = kind })).Ok);
        await VerifyCharge(db, id, kind, journal);
    }

    [TenantManagementPostgresTheory]
    [InlineData("AP.Payment", "direction")]
    [InlineData("AP.Prepayment", "amount")]
    [InlineData("AR.Receipt", "direction")]
    [InlineData("AR.Advance", "bank")]
    [InlineData("AP.Payment", "partner")]
    [InlineData("AR.Receipt", "date")]
    [InlineData("AP.Prepayment", "identity")]
    [InlineData("AR.Advance", "rate")]
    public async Task WP1113R3_cash_mismatch_leaves_no_original_or_GL(string kind, string fault)
    {
        await using var harness = await Seed();
        var payment = kind.StartsWith("AP.", StringComparison.Ordinal);
        var (book, bank) = await CashSetup(harness, payment);
        var db = harness.Db;
        var probe = new CashProbe(db, evt =>
        {
            switch (fault)
            {
                case "direction": evt.EventType = payment ? "AP.Prepayment" : "AR.Advance"; break;
                case "amount": evt.HeaderAmounts["Amount"]++; break;
                case "bank": evt.HeaderGuids["BankGlAccountId"] = book.Cash; break;
                case "partner": evt.PartnerId = "OTHER"; break;
                case "date": evt.BizDate = evt.BizDate.AddDays(1); break;
                case "identity": evt.HeaderGuids["PaymentId"] = Guid.NewGuid(); break;
                case "rate": evt.FxRate = 1.6m; break;
                default: throw new ArgumentOutOfRangeException(nameof(fault));
            }
        });
        await using var outer = await db.Database.BeginTransactionAsync();
        var result = await WriteCash(db, probe, bank, kind, Guid.NewGuid());
        Assert.True(probe.SawOriginal);
        Assert.Equal("BUDGET_SOURCE_UNPROVEN", result.Code);
        await outer.CommitAsync();
        Assert.False(await db.Payments.AnyAsync());
        Assert.False(await db.Receipts.AnyAsync());
        Assert.False(await db.JournalEntries.AnyAsync());
        Assert.Equal(0, await PostingCount(db));
    }
}
