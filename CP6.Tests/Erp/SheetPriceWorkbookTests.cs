using System.IO.Compression;
using System.Xml.Linq;
using CP6.Core.Services.Erp;

namespace CP6.Tests.Erp;

public sealed class SheetPriceWorkbookTests
{
    [Fact]
    public void Workbook_uses_first_relationship_and_keeps_actual_row_positions()
    {
        var workbook = SheetPriceWorkbookV1.Read(CreateWorkbook(), Limits);

        Assert.Equal("价格原件", workbook.SheetName);
        Assert.Equal(new[] { 3, 17 }, workbook.Rows.Select(row => row.SourceLine));
        Assert.Equal("客户", workbook.Rows[0].Values[1]);
        Assert.Equal("8.5000", workbook.Rows[1].Values[12]);
    }

    [Fact]
    public void Workbook_records_formulas_per_cell_without_using_cached_values()
    {
        var workbook = SheetPriceWorkbookV1.Read(CreateWorkbook(formula: true), Limits);

        Assert.Null(workbook.Rows[1].Values[12]);
        Assert.Equal(new[] { 12 }, workbook.Rows[1].FormulaColumns);
    }

    [Fact]
    public void Workbook_rejects_macro_parts_external_relationships_and_excess_rows()
    {
        Assert.Throws<InvalidDataException>(() => SheetPriceWorkbookV1.Read(CreateWorkbook(macro: true), Limits));
        Assert.Throws<InvalidDataException>(() => SheetPriceWorkbookV1.Read(CreateWorkbook(external: true), Limits));
        Assert.Throws<InvalidDataException>(() => SheetPriceWorkbookV1.Read(CreateWorkbook(), Limits with { MaxRows = 1 }));
        Assert.Throws<InvalidDataException>(() => SheetPriceWorkbookV1.Read(CreateWorkbook(includeWorksheetType: false), Limits));
        Assert.Throws<InvalidDataException>(() => SheetPriceWorkbookV1.Read([0xD0, 0xCF, 0x11, 0xE0], Limits));
    }

    private static readonly SheetPriceWorkbookLimitsV1 Limits = new(16, 64_000, 2, 20, 100, 50);

    internal static byte[] CreateWorkbook(bool formula = false, bool macro = false, bool external = false,
        string[][]? rows = null, bool includeWorksheetType = true)
    {
        XNamespace sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace package = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
        var data = rows ?? [
            ["担当", "客户", "A", "F", "印", "压", "C", "印", "压", "B1", "印", "压", "8.0000"],
            ["担当", "客户", "A", "F", "印", "压", "C", "印", "压", "B2", "印", "压", "8.5000"]
        ];
        XElement Row(string[] values, int line) => new(sheet + "row", new XAttribute("r", line),
            values.Select((value, column) =>
            {
                var cell = new XElement(sheet + "c", new XAttribute("r", $"{(char)('A' + column)}{line}"));
                if (column == 12 && value != SheetUnitPriceService.RequiredColumns[12])
                {
                    if (formula && line == 17) cell.Add(new XElement(sheet + "f", "1+1"));
                    cell.Add(new XElement(sheet + "v", value));
                }
                else cell.Add(new XAttribute("t", "inlineStr"), new XElement(sheet + "is", new XElement(sheet + "t", value)));
                return cell;
            }));
        XElement Relationship(string id, string kind, string target) => new(package + "Relationship",
            new XAttribute("Id", id), new XAttribute("Type", $"{relations}/{kind}"), new XAttribute("Target", target));
        XElement Worksheet(params XElement[] sourceRows) => new(sheet + "worksheet", new XElement(sheet + "sheetData", sourceRows));
        using var destination = new MemoryStream();
        using (var zip = new ZipArchive(destination, ZipArchiveMode.Create, true))
        {
            void Part(string name, XElement body)
            {
                using var stream = zip.CreateEntry(name).Open();
                body.Save(stream);
            }
            XElement ContentType(string path, string type) => new(types + "Override", new XAttribute("PartName", path), new XAttribute("ContentType", type));
            const string worksheet = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
            Part("[Content_Types].xml", new(types + "Types",
                new XElement(types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                ContentType("/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),
                ContentType("/xl/worksheets/sheet1.xml", worksheet),
                includeWorksheetType ? ContentType("/xl/worksheets/sheet2.xml", worksheet) : null));
            Part("_rels/.rels", new(package + "Relationships", Relationship("workbook", "officeDocument", "xl/workbook.xml")));
            Part("xl/workbook.xml", new(sheet + "workbook", new XElement(sheet + "sheets",
                new XElement(sheet + "sheet", new XAttribute("name", "价格原件"), new XAttribute("sheetId", "2"), new XAttribute(relations + "id", "first")),
                new XElement(sheet + "sheet", new XAttribute("name", "第二张"), new XAttribute("sheetId", "1"), new XAttribute(relations + "id", "second")))));
            var workbookRelations = new XElement(package + "Relationships",
                Relationship("second", "worksheet", "worksheets/sheet1.xml"),
                Relationship("first", "worksheet", "worksheets/sheet2.xml"));
            if (external)
            {
                var link = Relationship("external", "externalLink", "https://example.invalid/");
                link.SetAttributeValue("TargetMode", "External");
                workbookRelations.Add(link);
            }
            Part("xl/_rels/workbook.xml.rels", workbookRelations);
            Part("xl/worksheets/sheet1.xml", Worksheet());
            Part("xl/worksheets/sheet2.xml", Worksheet(data.Select((values, i) => Row(values, i == 0 ? 3 : 16 + i)).ToArray()));
            if (macro) zip.CreateEntry("xl/vbaProject.bin");
        }
        return destination.ToArray();
    }
}
