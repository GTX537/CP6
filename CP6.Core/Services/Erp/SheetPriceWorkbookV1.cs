using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace CP6.Core.Services.Erp;

internal sealed record SheetPriceWorkbookLimitsV1(int MaxParts, long MaxExpandedBytes, int MaxSheets,
    int MaxRows, int MaxCells, int MaxSharedStrings)
{
    internal bool IsValid => MaxParts is > 0 and <= 1024 && MaxExpandedBytes is > 0 and <= 64_000_000
        && MaxSheets is > 0 and <= 64 && MaxRows is > 0 and <= 20_000
        && MaxCells is > 0 and <= 260_000 && MaxSharedStrings is > 0 and <= 260_000;
}

internal sealed record SheetPriceWorkbookRowV1(int SourceLine, string?[] Values, int[] FormulaColumns, bool ExtraColumns);
internal sealed record SheetPriceWorkbookV1(string SheetName, SheetPriceWorkbookRowV1[] Rows)
{
    internal const string ParserVersion = "PRICE-XLSX-1";
    private const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string WorksheetType = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
    private const string SharedStringsType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml";
    private const string RelationshipPackage = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string Transitional = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Strict = "http://purl.oclc.org/ooxml/officeDocument/relationships";

    internal static SheetPriceWorkbookV1 Read(byte[] bytes, SheetPriceWorkbookLimitsV1 limits)
        => ReadFixedColumns(bytes, limits, SheetUnitPriceService.RequiredColumns.Length);

    internal static SheetPriceWorkbookV1 ReadFixedColumns(byte[] bytes, SheetPriceWorkbookLimitsV1 limits, int columns)
    {
        if (!limits.IsValid || !bytes.AsSpan().StartsWith("PK\u0003\u0004"u8)) throw Invalid();
        try
        {
            using var source = new MemoryStream(bytes, writable: false);
            using var zip = new ZipArchive(source, ZipArchiveMode.Read);
            if (zip.Entries.Count > limits.MaxParts) throw Invalid("FILE_BUDGET_EXCEEDED");
            var parts = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            long expanded = 0;
            foreach (var part in zip.Entries)
            {
                var name = part.FullName;
                var path = name.EndsWith('/') ? name[..^1] : name;
                if (path != NormalizedPart("", path) || !parts.TryAdd(name, part)) throw Invalid();
                if (name.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("/externalLinks/", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("/activeX/", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("/macrosheets/", StringComparison.OrdinalIgnoreCase))
                    throw Invalid("ACTIVE_CONTENT_FORBIDDEN");
                if (part.Length > limits.MaxExpandedBytes - expanded) throw Invalid("FILE_BUDGET_EXCEEDED");
                expanded += part.Length;
            }

            var remaining = limits.MaxExpandedBytes;
            XElement Load(string name)
            {
                if (!parts.TryGetValue(name, out var part) || part.FullName != name) throw Invalid();
                using var input = part.Open();
                using var buffer = new MemoryStream();
                var chunk = new byte[16_384];
                int count;
                while ((count = input.Read(chunk)) != 0)
                {
                    remaining -= count;
                    if (remaining < 0 || buffer.Length + count > part.Length) throw Invalid("FILE_BUDGET_EXCEEDED");
                    buffer.Write(chunk, 0, count);
                }
                if (buffer.Length != part.Length) throw Invalid();
                buffer.Position = 0;
                using var reader = XmlReader.Create(buffer, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = part.Length
                });
                return XElement.Load(reader);
            }

            var links = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var name in parts.Keys.Where(name => name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
            {
                var root = Load(name);
                XNamespace ns = RelationshipPackage;
                if (root.Name != ns + "Relationships" || root.Elements().Any(e => e.Name != ns + "Relationship")) throw Invalid();
                if (root.Elements().Any(e => e.Attribute("TargetMode")?.Value is { } mode && mode != "Internal"))
                    throw Invalid("ACTIVE_CONTENT_FORBIDDEN");
                if (root.Elements().GroupBy(e => (string?)e.Attribute("Id"), StringComparer.Ordinal).Any(g => g.Key is null || g.Count() != 1))
                    throw Invalid();
                links.Add(name, root);
            }
            string Resolve(string owner, XElement link) => NormalizedPart(owner, (string?)link.Attribute("Target") ?? throw Invalid());
            var workbookLink = Only(links.GetValueOrDefault("_rels/.rels")?.Elements().Where(e => Relation(e, "officeDocument")) ?? []);
            var workbookPath = Resolve("", workbookLink);
            var types = Load("[Content_Types].xml");
            XNamespace typesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
            if (types.Name != typesNs + "Types" || types.Elements().Any(e =>
                e.Attribute("ContentType")?.Value is { } value && (value.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase)
                    || value.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))))
                throw Invalid("ACTIVE_CONTENT_FORBIDDEN");
            void RequirePartType(string path, string contentType)
            {
                var matches = types.Elements(typesNs + "Override").Where(e => (string?)e.Attribute("PartName") == "/" + path).Take(2).ToArray();
                var declaration = matches.Length == 0
                    ? Only(types.Elements(typesNs + "Default").Where(e => string.Equals((string?)e.Attribute("Extension"),
                        Path.GetExtension(path).TrimStart('.'), StringComparison.OrdinalIgnoreCase)))
                    : Only(matches);
                if (declaration.Attribute("ContentType")?.Value != contentType) throw Invalid();
            }
            RequirePartType(workbookPath, ContentType);

            var workbook = Load(workbookPath);
            XNamespace sheetNs = workbook.Name.Namespace;
            if (workbook.Name.LocalName != "workbook" || sheetNs.NamespaceName is not
                ("http://schemas.openxmlformats.org/spreadsheetml/2006/main" or "http://purl.oclc.org/ooxml/spreadsheetml/main"))
                throw Invalid();
            var workbookLinks = links.GetValueOrDefault(RelationshipPart(workbookPath)) ?? throw Invalid();
            var sheets = Only(workbook.Elements(sheetNs + "sheets")).Elements(sheetNs + "sheet").ToArray();
            if (sheets.Length == 0) throw Invalid();
            if (sheets.Length > limits.MaxSheets) throw Invalid("FILE_BUDGET_EXCEEDED");
            var first = sheets[0];
            var id = (string?)first.Attribute(XName.Get("id", Transitional)) ?? (string?)first.Attribute(XName.Get("id", Strict));
            var nameOfFirst = (string?)first.Attribute("name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(nameOfFirst) || nameOfFirst.Length > 31) throw Invalid();
            var firstLink = Only(workbookLinks.Elements().Where(e => (string?)e.Attribute("Id") == id && Relation(e, "worksheet")));
            var sharedLink = workbookLinks.Elements().Where(e => Relation(e, "sharedStrings")).Take(2).ToArray();
            if (sharedLink.Length > 1) throw Invalid();
            string[] shared = [];
            if (sharedLink.Length == 1)
            {
                var path = Resolve(workbookPath, sharedLink[0]);
                RequirePartType(path, SharedStringsType);
                var strings = Load(path);
                if (strings.Name != sheetNs + "sst") throw Invalid();
                shared = strings.Elements(sheetNs + "si").Take(limits.MaxSharedStrings + 1).Select(e => Inline(e, sheetNs)).ToArray();
            }
            if (shared.Length > limits.MaxSharedStrings) throw Invalid("FILE_BUDGET_EXCEEDED");
            var worksheetPath = Resolve(workbookPath, firstLink);
            RequirePartType(worksheetPath, WorksheetType);
            var worksheet = Load(worksheetPath);
            if (worksheet.Name != sheetNs + "worksheet") throw Invalid();
            return new(nameOfFirst, ReadRows(Only(worksheet.Elements(sheetNs + "sheetData")), sheetNs, shared, limits, columns));
        }
        catch (XmlException)
        {
            throw Invalid();
        }
    }

    private static SheetPriceWorkbookRowV1[] ReadRows(XElement data, XNamespace ns, string[] shared,
        SheetPriceWorkbookLimitsV1 limits, int columns)
    {
        var rows = new List<SheetPriceWorkbookRowV1>();
        var lastLine = 0;
        var totalCells = 0;
        foreach (var row in data.Elements(ns + "row"))
        {
            if (rows.Count == limits.MaxRows) throw Invalid("FILE_BUDGET_EXCEEDED");
            if (!int.TryParse((string?)row.Attribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var line)
                || line <= lastLine || line > 1_048_576) throw Invalid();
            lastLine = line;
            var values = new string?[columns];
            var formulas = new List<int>();
            var extra = false;
            var previousColumn = -1;
            foreach (var cell in row.Elements(ns + "c"))
            {
                if (++totalCells > limits.MaxCells) throw Invalid("FILE_BUDGET_EXCEEDED");
                var column = CellColumn((string?)cell.Attribute("r") ?? "", line);
                if (column <= previousColumn) throw Invalid();
                previousColumn = column;
                if (column >= values.Length) { extra = true; continue; }
                if (cell.Element(ns + "f") is not null) { formulas.Add(column); continue; }
                var value = cell.Element(ns + "v")?.Value;
                values[column] = ((string?)cell.Attribute("t")) switch
                {
                    "inlineStr" => Inline(cell.Element(ns + "is"), ns),
                    "s" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                        && index >= 0 && index < shared.Length ? shared[index] : throw Invalid(),
                    null or "n" or "str" => value,
                    _ => string.Empty
                };
            }
            rows.Add(new(line, values, formulas.ToArray(), extra));
        }
        return rows.ToArray();
    }

    private static int CellColumn(string address, int line)
    {
        var pos = 0;
        var column = 0;
        while (pos < address.Length && address[pos] is >= 'A' and <= 'Z' && pos < 3)
            column = column * 26 + address[pos++] - 'A' + 1;
        if (column is < 1 or > 16_384 || !int.TryParse(address.AsSpan(pos), NumberStyles.None, CultureInfo.InvariantCulture, out var cellLine)
            || cellLine != line) throw Invalid();
        return column - 1;
    }

    private static XElement Only(IEnumerable<XElement> nodes)
    {
        var values = nodes.Take(2).ToArray();
        return values.Length == 1 ? values[0] : throw Invalid();
    }

    private static string Inline(XElement? node, XNamespace ns) => node is null ? "" :
        string.Concat(node.Elements(ns + "t").Concat(node.Elements(ns + "r").Elements(ns + "t")).Select(e => e.Value));

    private static bool Relation(XElement link, string type)
        => link.Attribute("Type")?.Value is { } value && (value == Transitional + "/" + type || value == Strict + "/" + type);

    private static string RelationshipPart(string source)
    {
        var slash = source.LastIndexOf('/') + 1;
        return source[..slash] + "_rels/" + source[slash..] + ".rels";
    }

    private static string NormalizedPart(string owner, string target)
    {
        if (target.Length == 0 || target.IndexOfAny(['\\', '%', ':', '?', '#']) >= 0 || target.Any(char.IsControl)) throw Invalid();
        var segments = new List<string>();
        if (!target.StartsWith('/') && owner.LastIndexOf('/') is var slash && slash >= 0)
            segments.AddRange(owner[..slash].Split('/'));
        foreach (var name in (target.StartsWith('/') ? target[1..] : target).Split('/'))
        {
            if (name == "..") { if (segments.Count == 0) throw Invalid(); segments.RemoveAt(segments.Count - 1); }
            else if (name is not ("" or ".")) segments.Add(name);
            else throw Invalid();
        }
        return segments.Count == 0 ? throw Invalid() : string.Join('/', segments);
    }

    private static InvalidDataException Invalid(string code = "FILE_FORMAT_INVALID") => new(code);
}
