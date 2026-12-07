using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using ClosedXML.Excel;
using System.IO.Compression;
using Xunit;

namespace CP6.Tests.Fin;

public sealed class BudgetDraftRulesTests
{
    private readonly Guid[] periods = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray();
    private readonly BudgetPlanningPolicyV1 policy = new(new("SIMULATED", Guid.NewGuid(), "SIMULATED", "SIMULATED", "REAL"),
        "CNY", 2, "HALF_UP", false, "SIMULATED");

    [Fact]
    public void WP1112_even_distributes_exactly_and_uses_the_real_tail_period()
    {
        var amounts = BudgetDraftRulesV1.Spread(new BudgetSpreadInputV1("EVEN", "100.00"), periods, policy);
        Assert.Equal(periods, amounts.Select(p => p.PeriodId));
        Assert.All(amounts[..11], p => Assert.Equal("8.33", p.Value));
        Assert.Equal("8.37", amounts[11].Value);
    }

    [Fact]
    public void WP1112_manual_and_seasonal_require_the_complete_period_identity_set()
    {
        var values = periods.Select(p => new BudgetPeriodValueV1(p, "1.00")).ToArray();
        Assert.Equal(values, BudgetDraftRulesV1.Spread(new("MANUAL", PeriodAmounts: values.Reverse().ToArray()), periods, policy));

        var duplicates = values[..^1].Append(values[0]).ToArray();
        Assert.Throws<OrderPriceCorrectionException>(() =>
            BudgetDraftRulesV1.Spread(new("SEASONAL", "100.00", PeriodWeights: duplicates), periods, policy));
        Assert.Throws<OrderPriceCorrectionException>(() =>
            BudgetDraftRulesV1.Spread(new("SEASONAL", "100.00", PeriodWeights: values.Select(p => p with { Value = "0" }).ToArray()), periods, policy));
        Assert.Throws<OrderPriceCorrectionException>(() =>
            BudgetDraftRulesV1.Spread(new("MANUAL", "12.00", PeriodAmounts: values), periods, policy));
    }

    [Fact]
    public void WP1112_rejects_negative_tail_instead_of_altering_the_annual_amount()
    {
        Assert.Equal("ROUNDING_ALLOCATION_INVALID", Assert.Throws<OrderPriceCorrectionException>(() =>
            BudgetDraftRulesV1.Spread(new("EVEN", "0.06"), periods, policy)).Message);
    }

    [Fact]
    public void WP1112_approved_scale_rounding_and_contra_are_applied_without_coercing_input()
    {
        var two = periods[..2];
        Assert.Throws<OrderPriceCorrectionException>(() => BudgetDraftRulesV1.Spread(new("EVEN", "-5.00"), two, policy));
        var contra = BudgetDraftRulesV1.Spread(new("EVEN", "-5"), two,
            policy with { Scale = 0, Rounding = "HALF_EVEN", AllowsContra = true });
        Assert.Equal(new[] { "-2", "-3" }, contra.Select(value => value.Value));
        Assert.Throws<OrderPriceCorrectionException>(() => BudgetDraftRulesV1.Spread(new("EVEN", "5.01"), two, policy with { Scale = 0 }));
    }

    [Fact]
    public void WP1112_high_precision_weighted_allocation_rounds_exactly_at_the_decimal_boundary()
    {
        var two = periods[..2];
        var eight = policy with { Scale = 8 };
        BudgetPeriodValueV1[] weights = [new(two[0], "999999999999.99999999"), new(two[1], "999999999999.99999999")];
        var input = new BudgetSpreadInputV1("SEASONAL", "99999999999999999999.99999999", PeriodWeights: weights);
        var halfUp = BudgetDraftRulesV1.Spread(input, two, eight);
        Assert.Equal(new[] { "50000000000000000000.00000000", "49999999999999999999.99999999" }, halfUp.Select(value => value.Value));
        var account = new FinancialSourceRefV1("SIMULATED", Guid.NewGuid(), "1", new('a', 64), "FIN_MASTER_VERSION");
        Assert.Equal(input.AnnualAmount, BudgetDraftRulesV1.Line(Guid.NewGuid(), new(account, null, null), input, two, null, eight).AnnualAmount);

        var manual = new BudgetSpreadInputV1("MANUAL", PeriodAmounts: [new(two[0], input.AnnualAmount!), new(two[1], "0.00000001")]);
        Assert.Equal("BUDGET_AMOUNT_INVALID", Assert.Throws<OrderPriceCorrectionException>(() =>
            BudgetDraftRulesV1.Spread(manual, two, eight)).Message);
    }

    [Fact]
    public void WP1112_workbook_rejects_formulas_macros_and_external_links()
    {
        Assert.Equal("BUDGET_FILE_FORMULA_FORBIDDEN", Assert.Single(BudgetWorkbookV1.Read(Workbook(formula: true), 2027, "CNY")).Issue);
        foreach (var forbiddenPart in new[] { "xl/vbaProject.bin", "xl/externalLinks/externalLink1.xml" })
        {
            using var stream = new MemoryStream();
            stream.Write(Workbook(formula: false));
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
                archive.CreateEntry(forbiddenPart);
            Assert.Equal("ACTIVE_CONTENT_FORBIDDEN", Assert.Throws<OrderPriceCorrectionException>(() =>
                BudgetWorkbookV1.Read(stream.ToArray(), 2027, "CNY")).Message);
        }
    }

    private static byte[] Workbook(bool formula)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("预算");
        sheet.Cell(1, 1).Value = "FiscalYear";
        sheet.Cell(1, 2).Value = "2027";
        sheet.Cell(1, 3).Value = "Currency";
        sheet.Cell(1, 4).Value = "CNY";
        string[] dimensions = ["AccountCode", "CostCenterCode", "CostObjectType", "CostObjectId"];
        for (var i = 0; i < dimensions.Length; i++) sheet.Cell(2, i + 1).Value = dimensions[i];
        for (var i = 1; i <= 12; i++)
        {
            sheet.Cell(2, i + 4).Value = $"P{i:D2}";
            sheet.Cell(3, i + 4).Value = "1.25";
        }
        sheet.Cell(3, 1).Value = "6000";
        sheet.Cell(3, 2).Value = "ALL";
        sheet.Cell(3, 3).Value = "ALL";
        sheet.Cell(3, 4).Value = "ALL";
        if (formula) sheet.Cell(3, 5).FormulaA1 = "1+1";
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }
}
