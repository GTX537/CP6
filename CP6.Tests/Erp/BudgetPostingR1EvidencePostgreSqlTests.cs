using System.Text.Json.Nodes;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B01_mirror_keeps_its_own_period_and_original_policy_after_republication()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness);
        var db = harness.Db;
        var original = await PostInvoice(db, book, 60);
        var service = Writer(db);
        Assert.True((await service.ReverseAsync(original.Id, "SIMULATED", "次期复核", false, harness.User)).Ok);
        var pending = await db.JournalEntries.SingleAsync(row => row.ReverseOfId == original.Id);
        pending.VoucherDate = BudgetApprovalDate.AddMonths(1).ToDateTime(TimeOnly.MinValue);
        pending.PeriodId = await db.FiscalPeriods.Where(row => row.FiscalYear == 2027 && row.PeriodNo == 2)
            .Select(row => row.Id).SingleAsync();
        await db.SaveChangesAsync();
        var applied = await service.PostAsync(pending.Id, "模拟复核", book.Fixture.Reviewer);
        Assert.True(applied.Ok, applied.Code);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_policy_v1.controls SET state='REVOKED',revision=revision+1
            WHERE tenant_id={harness.Tenant} AND ledger_id={book.Fixture.Ledger}
              AND id IN (SELECT policy_id FROM cp6_budget_approval_v1.postings
                WHERE tenant_id={harness.Tenant} AND journal_id={pending.Id})
            """);
        await PublishBudgetPolicy(harness, book.Fixture, "NOT_APPLICABLE", "LEGACY_GL_REVERSAL");
        var january = await Invoice(db, book, 60);
        Assert.Equal("E-A5-BUDGET-EXCEEDED", (await Payable(db).PostAsync(january.Id, "SIMULATED")).Code);
        var february = await Invoice(db, book, 160, 1);
        var posted = await Payable(db).PostAsync(february.Id, "SIMULATED");
        Assert.True(posted.Ok, posted.Code);
        var excess = await Invoice(db, book, 1, 1);
        Assert.Equal("E-A5-BUDGET-EXCEEDED", (await Payable(db).PostAsync(excess.Id, "SIMULATED")).Code);
        Assert.Equal(3, await PostingCount(db));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113R1_B02_invalid_policy_owner_id_version_or_digest_never_establishes_NA()
    {
        await using var harness = await Seed();
        var book = await MixedPolicies(harness);
        var db = harness.Db;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_policy_v1.controls SET state='REVOKED',revision=revision+1
            WHERE tenant_id={harness.Tenant} AND ledger_id={book.Fixture.Ledger} AND id={book.ManualPolicy}
            """);
        foreach (var field in new[] { "owner", "id", "version", "digest" })
        {
            Action<JsonObject>[] variants =
            [
                reference => reference.Remove(field),
                reference => reference[field] = null,
                reference => reference[field] = "",
                reference => reference[field] = field switch
                {
                    "owner" => "Main Finance",
                    "version" => "2",
                    "id" => Guid.NewGuid().ToString("D"),
                    _ => new string('b', 64),
                },
            ];
            foreach (var change in variants)
            {
                var invalid = await PublishBudgetPolicyOriginal(harness, book.Fixture, "NOT_APPLICABLE",
                    ["LEGACY_GL_MANUAL"], change);
                var result = await Manual(harness, book, Voucher(book, 120, VoucherSource.Manual));
                Assert.Equal("BUDGET_ACCOUNTING_POLICY_UNPROVEN", result.Code);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE cp6_fin_policy_v1.controls SET state='REVOKED',revision=revision+1
                    WHERE tenant_id={harness.Tenant} AND ledger_id={book.Fixture.Ledger} AND id={invalid}
                    """);
            }
        }
        Assert.Equal(0, await PostingCount(db));
    }
}
