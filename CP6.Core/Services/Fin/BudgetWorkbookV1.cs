using System.Globalization;
using ClosedXML.Excel;
using CP6.Core.Services.Erp;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;

namespace CP6.Core.Services.Fin;

internal static class BudgetWorkbookV1
{
    internal const long FileLimit = 4_194_304;
    internal const string Template = "FIN-BUD-12/1";
    private static readonly string[] Headers = ["AccountCode", "CostCenterCode", "CostObjectType", "CostObjectId",
        ..Enumerable.Range(1, 12).Select(number => "P" + number.ToString("D2", CultureInfo.InvariantCulture))];
    private static readonly SheetPriceWorkbookLimitsV1 Limits = new(128, 16_777_216, 16, 502, 10_000, 10_000);

    internal sealed record Row(int Number, string Account, string Center, string ObjectType, string ObjectCode,
        string[] Amounts, string? Issue);

    internal static Row[] Read(byte[] bytes, int year, string currency)
    {
        if (bytes.LongLength > FileLimit) throw Error("BUDGET_FILE_UNSUPPORTED");
        SheetPriceWorkbookV1 worksheet;
        try { worksheet = SheetPriceWorkbookV1.ReadFixedColumns(bytes, Limits, Headers.Length); }
        catch (InvalidDataException error)
        {
            var code = error.Message is "ACTIVE_CONTENT_FORBIDDEN" or "FILE_BUDGET_EXCEEDED"
                ? error.Message : "BUDGET_TEMPLATE_INVALID";
            throw Error(code);
        }
        var rows = worksheet.Rows;
        if (rows.Length < 2 || rows[0].SourceLine != 1 || rows[1].SourceLine != 2 ||
            rows.Take(2).Any(row => row.ExtraColumns || row.FormulaColumns.Length != 0) ||
            !rows[0].Values.Take(4).SequenceEqual(Meta(year, currency)) ||
            rows[0].Values.Skip(4).Any(value => !string.IsNullOrEmpty(value)) ||
            !rows[1].Values.SequenceEqual(Headers))
            throw Error("BUDGET_TEMPLATE_INVALID");
        return rows.Skip(2).Where(row => row.ExtraColumns || row.FormulaColumns.Length > 0 ||
            row.Values.Any(value => !string.IsNullOrWhiteSpace(value))).Select(ReadRow).ToArray();
    }

    private static Row ReadRow(SheetPriceWorkbookRowV1 row)
    {
        var values = row.Values.Select(value => value?.Trim() ?? "").ToArray();
        var issue = row.FormulaColumns.Length > 0 ? "BUDGET_FILE_FORMULA_FORBIDDEN"
            : row.ExtraColumns || values.Take(4).Any(value => value.Length is < 1 or > 100)
                ? "BUDGET_TEMPLATE_ROW_INVALID" : null;
        return new(row.SourceLine, values[0], values[1], values[2], values[3], values[4..], issue);
    }

    internal static byte[] Blank(int year, string currency)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("预算");
        var title = Meta(year, currency);
        for (var index = 0; index < title.Length; index++) sheet.Cell(1, index + 1).Value = title[index];
        for (var index = 0; index < Headers.Length; index++) sheet.Cell(2, index + 1).Value = Headers[index];
        sheet.Columns(1, Headers.Length).Style.NumberFormat.Format = "@";
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    private static string[] Meta(int year, string currency) => ["FiscalYear", year.ToString(CultureInfo.InvariantCulture), "Currency", currency];
}
