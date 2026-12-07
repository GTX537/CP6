using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;

namespace CP6.Core.Services.Erp;

internal static class SalesOrderDraftImportFileV1
{
    internal const int MaxBytes = 512 * 1024;
    private const int MaxExpandedBytes = 2 * 1024 * 1024;
    private static readonly string[] Columns =
        ["rowKey", "lineKind", "item", "quantity", "priceTerms", "scheduleQuantity", "requiredDate", "supplyTarget", "sourceLine"];
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace OfficeRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationship = "http://schemas.openxmlformats.org/package/2006/relationships";

    internal sealed record Row(int Number, string[] Cells, string? Error = null)
    {
        internal string? Key => Cells.FirstOrDefault();
    }

    internal static Row[] Parse(string name, byte[] bytes)
    {
        if (bytes.Length is < 1 or > MaxBytes || string.IsNullOrWhiteSpace(name) || name.Length > 240
            || name.Contains('/') || name.Contains('\\') || name.Any(char.IsControl))
            throw Error();
        Row[] rows;
        try
        {
            rows = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".csv" => Csv(bytes),
                ".xlsx" => Workbook(bytes),
                _ => throw SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_IMPORT_FORMAT_UNSUPPORTED")
            };
        }
        catch (Exception exception) when (exception is InvalidDataException or XmlException or DecoderFallbackException)
        {
            throw Error();
        }
        if (rows.Length is < 2 or > 201 || !rows[0].Cells.SequenceEqual(Columns))
            throw SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_IMPORT_COLUMNS_INVALID");
        return rows[1..];
    }

    private static Row[] Csv(byte[] bytes)
    {
        var text = new UTF8Encoding(false, true).GetString(bytes);
        using var csv = new TextFieldParser(new StringReader(text.TrimStart('\uFEFF')))
        {
            TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false
        };
        csv.SetDelimiters(",");
        var rows = new List<Row>();
        while (!csv.EndOfData)
        {
            if (rows.Count == 201) throw Error();
            var number = checked((int)csv.LineNumber);
            try
            {
                var cells = csv.ReadFields() ?? [];
                var formula = cells.Any(value => value.TrimStart() is [var prefix, ..] && prefix is '=' or '+' or '-' or '@');
                rows.Add(new(number, cells, formula ? "ORDER_DRAFT_IMPORT_ACTIVE_CONTENT" : null));
            }
            catch (MalformedLineException)
            {
                rows.Add(new(number, [], "ORDER_DRAFT_IMPORT_ROW_SYNTAX"));
            }
        }
        return rows.ToArray();
    }

    private static Row[] Workbook(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        if (archive.Entries.Count > 48 || archive.Entries.Sum(entry => entry.Length) > MaxExpandedBytes
            || archive.Entries.Select(entry => entry.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != archive.Entries.Count
            || archive.Entries.Any(entry => entry.FullName.Contains("..", StringComparison.Ordinal)
                || entry.FullName.Contains('\\') || entry.FullName.Contains("vba", StringComparison.OrdinalIgnoreCase)
                || entry.FullName.Contains("externalLink", StringComparison.OrdinalIgnoreCase)
                || entry.FullName.Contains("embeddings/", StringComparison.OrdinalIgnoreCase)
                || entry.FullName.Contains("activeX", StringComparison.OrdinalIgnoreCase)))
            throw ActiveContent();
        var types = Xml(archive.GetEntry("[Content_Types].xml"));
        if (types.Descendants().Attributes("ContentType").Any(value =>
                value.Value.Contains("macro", StringComparison.OrdinalIgnoreCase) ||
                value.Value.Contains("oleObject", StringComparison.OrdinalIgnoreCase)))
            throw ActiveContent();
        foreach (var relation in archive.Entries.Where(entry => entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
            if (Xml(relation).Root?.Elements(PackageRelationship + "Relationship").Any(link =>
                    !string.IsNullOrEmpty((string?)link.Attribute("TargetMode"))) == true)
                throw ActiveContent();

        var workbook = Xml(archive.GetEntry("xl/workbook.xml"));
        var sheets = workbook.Root?.Element(Spreadsheet + "sheets")?.Elements(Spreadsheet + "sheet").ToArray();
        if (sheets is not [var sheet] || workbook.Descendants(Spreadsheet + "definedName").Any())
            throw Error();
        var sheetId = (string?)sheet.Attribute(OfficeRelationship + "id");
        if (string.IsNullOrEmpty(sheetId)) throw Error();
        var links = Xml(archive.GetEntry("xl/_rels/workbook.xml.rels")).Root!
            .Elements(PackageRelationship + "Relationship").Where(link => (string?)link.Attribute("Id") == sheetId).ToArray();
        if (links is not [var entryLink] || !((string?)entryLink.Attribute("Type") ?? "").EndsWith("/worksheet", StringComparison.Ordinal))
            throw Error();
        var target = (string?)entryLink.Attribute("Target");
        if (target is null || !(target.StartsWith("worksheets/", StringComparison.Ordinal) ||
            target.StartsWith("/xl/worksheets/", StringComparison.Ordinal)) ||
            target.Contains("..", StringComparison.Ordinal) || target.Contains('\\'))
            throw Error();
        var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
        var worksheet = Xml(archive.GetEntry(path));
        var sharedStrings = archive.GetEntry("xl/sharedStrings.xml") is { } shared
            ? Xml(shared).Root!.Elements(Spreadsheet + "si").Select(OnlyText).ToArray() : [];
        var rows = worksheet.Root?.Element(Spreadsheet + "sheetData")?.Elements(Spreadsheet + "row").Take(202).ToArray();
        if (rows is null || rows.Length > 201 || worksheet.Descendants(Spreadsheet + "hyperlink").Any())
            throw Error();
        var result = new List<Row>();
        var previous = 0;
        foreach (var row in rows)
        {
            if (!int.TryParse((string?)row.Attribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                || number <= previous || number > 1048576)
                throw Error();
            previous = number;
            var values = new string[Columns.Length];
            Array.Fill(values, "");
            var used = new HashSet<int>();
            string? issue = null;
            foreach (var cell in row.Elements(Spreadsheet + "c"))
            {
                var address = (string?)cell.Attribute("r") ?? "";
                if (address.Length < 2 || address[0] < 'A' || address[0] >= 'A' + Columns.Length
                    || address[1..] != number.ToString(CultureInfo.InvariantCulture) || !used.Add(address[0] - 'A'))
                {
                    issue = "ORDER_DRAFT_IMPORT_ROW_SYNTAX";
                    continue;
                }
                if (cell.Element(Spreadsheet + "f") is not null)
                {
                    issue = "ORDER_DRAFT_IMPORT_ACTIVE_CONTENT";
                    continue;
                }
                var raw = cell.Element(Spreadsheet + "v")?.Value ?? "";
                var value = (string?)cell.Attribute("t") switch
                {
                    "s" when int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
                        index < sharedStrings.Length => sharedStrings[index],
                    "inlineStr" => OnlyText(cell),
                    "str" or "n" or null => raw,
                    _ => null
                };
                if (value is null) issue ??= "ORDER_DRAFT_IMPORT_ROW_SYNTAX";
                else values[address[0] - 'A'] = value;
            }
            result.Add(new(number, values, issue));
        }
        return result.ToArray();
    }

    private static string OnlyText(XElement element) => string.Concat(element.Descendants(Spreadsheet + "t").Select(text => text.Value));

    private static XDocument Xml(ZipArchiveEntry? entry)
    {
        if (entry is null) throw Error();
        using var input = entry.Open();
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxExpandedBytes
        });
        return XDocument.Load(reader);
    }

    private static OrderPriceCorrectionException Error() => SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_IMPORT_FILE_INVALID");
    private static OrderPriceCorrectionException ActiveContent() => SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_IMPORT_ACTIVE_CONTENT");
}
