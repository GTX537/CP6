using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

internal static class QuotePdfV1
{
    private static readonly string[] Fields = ["QUOTE", "CUSTOMER", "LINES", "TAX", "TERMS", "VALIDITY", "ENGINEERING", "ROUNDING"];
    private static OrderPriceCorrectionException BadTemplate() => Invalid("QUOTE_TEMPLATE_INVALID");
    private static OrderPriceCorrectionException Incomplete() => Invalid("QUOTE_DOCUMENT_INCOMPLETE");
    internal static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // PDFsharp 按字体名缓存解析结果。名称仅由已校验的原件摘要决定，绝不查询操作系统字体。
    internal const int MaxFonts = 8;
    internal const int MaxFontBytes = 128 * 1024 * 1024;
    internal sealed class Fonts(int maxBytes = MaxFontBytes) : IFontResolver
    {
        private readonly Dictionary<string, byte[]> originals = new(StringComparer.OrdinalIgnoreCase);
        private int totalBytes;

        internal void Admit(string family, byte[] bytes)
        {
            lock (originals)
            {
                if (originals.ContainsKey(family)) return;
                if (originals.Count >= MaxFonts || bytes.Length > maxBytes - totalBytes)
                    throw Invalid("QUOTE_FONT_CAPACITY_EXCEEDED");
                originals.Add(family, bytes.ToArray());
                totalBytes += bytes.Length;
            }
        }

        public byte[] GetFont(string faceName)
        {
            lock (originals) return originals.TryGetValue(faceName, out var bytes) ? bytes : throw BadTemplate();
        }
        public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            lock (originals) return !isBold && !isItalic && originals.ContainsKey(familyName) ? new(familyName) : throw BadTemplate();
        }
    }

    private static readonly Lazy<Fonts> Resolver = new(() =>
    {
        var resolver = new Fonts();
        GlobalFontSettings.FontResolver = resolver;
        return resolver;
    });

    internal static QuoteTemplateChoiceV1 Verify(QuoteTemplateOriginalV1 template)
    {
        if (template?.Spec is not { } spec || !Code(spec.TemplateId) || !Code(spec.Version) || spec.Locale != "zh-CN" ||
            spec.Fields == null || spec.Fields.Length != Fields.Length || Fields.Except(spec.Fields).Any() ||
            spec.Layout is not { Width: >= 300 and <= 1200, Height: >= 400 and <= 1600, Margin: >= 24 and <= 90,
                FontSize: >= 9 and <= 18, LineHeight: <= 48 } layout || layout.LineHeight < layout.FontSize * 1.5 ||
            spec.LayoutDigest != Digest(layout) || template.Digest != Digest(spec) ||
            template.Font is not { Length: >= 12 and <= 33554432 } bytes || spec.FontDigest != Sha(bytes) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes) != 0x10000) throw BadTemplate();
        var count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4));
        if (12 + count * 16 > bytes.Length) throw BadTemplate();
        var tables = new HashSet<string>();
        for (var i = 0; i < count; ++i)
        {
            var table = bytes.AsSpan(12 + i * 16, 16);
            var offset = BinaryPrimitives.ReadUInt32BigEndian(table[8..]);
            var size = BinaryPrimitives.ReadUInt32BigEndian(table[12..]);
            if ((long)offset + size > bytes.Length || !tables.Add(Encoding.ASCII.GetString(table[..4]))) throw BadTemplate();
        }
        if (!tables.IsSupersetOf(["cmap", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "name"])) throw BadTemplate();
        return new(spec.TemplateId, spec.Version, spec.Locale, template.Digest);
    }

    private sealed record Item(string Id, string Text);

    private static List<Item> Project(QuoteSealedV1 version, string locale)
    {
        var v = version.Content;
        var b = v.Body;
        var s = v.Sources;
        if (v.QuoteId == Guid.Empty || v.VersionNo <= 0 || version.Digest != Digest(v) || v.EvidenceMode != "REAL" ||
            b?.Customer == null || b.ValidUntilUtc == null || b.Lines is not { Length: > 0 } ||
            v.Engineering is not { AllowedForQuote: true, UnmetConditions.Length: 0,
                Basis: { Conditions: { } conditions } basis } engineering ||
            engineering.Mode != b.Mode || basis.Mode != b.Mode ||
            (b.Mode == "CONDITIONAL_FORMAL") != (basis.VerificationState == "CONDITIONAL") ||
            (b.Mode == "CONDITIONAL_FORMAL") != (conditions.Length > 0) ||
            conditions.Any(c => c == null || string.IsNullOrWhiteSpace(c.Text) ||
                c.RequiredBefore is not ("ORDER_CONFIRM" or "MANUFACTURING")) || s == null ||
            Digest(Calculate(b, s, v.SealedAt)) != Digest(v.Totals)) throw Incomplete();

        var mode = (locale, b.Mode) switch
        {
            ("zh-CN", "STANDARD_FORMAL") => "标准正式报价",
            ("zh-CN", "CONDITIONAL_FORMAL") => "附条件正式报价",
            _ => throw Incomplete()
        };
        var tax = s.TaxKind switch
        {
            "EXEMPT" => "免税",
            "ONE_RATE_EXCLUSIVE" => "不含税单价，统一税率",
            _ => throw Incomplete()
        };
        var items = new List<Item>
        {
            new("QUOTE", $"报价单 {b.Title}  {b.OfferKey}  第{v.VersionNo}版"),
            new("IDENTITY", $"报价标识 {v.QuoteId:D}  法人 {b.LegalEntityKey}"),
            new("CUSTOMER", $"客户 {s.CustomerDisplay}  {s.CustomerKey}"),
            new("VALIDITY", FormattableString.Invariant($"有效期至 {b.ValidUntilUtc.Value.UtcDateTime:yyyy年MM月dd日 HH:mm}（UTC）")),
            new("TAX", $"币种 {b.Currency}  税率 {s.TaxRate}%  {tax}"),
        };
        var totals = v.Totals.Lines.ToDictionary(t => t.LineId);
        foreach (var line in b.Lines.OrderBy(l => l.DisplaySequence))
        {
            var total = totals[line.LineId];
            var key = line.LineId.ToString("D");
            items.Add(new($"item/{key}", $"第{line.DisplaySequence}行 {line.ItemName1} {line.ItemName2}"));
            items.Add(new($"price/{key}", $"数量 {line.Quantity} {line.Unit}  单价 {line.UnitPrice}"));
            if (line.PrintTotal)
                items.Add(new($"subtotal/{key}", $"净额 {total.Net}  税额 {total.Tax}  含税 {total.Gross}"));
            if (!string.IsNullOrEmpty(line.LineTerms)) items.Add(new($"terms/{key}", $"行条款 {line.LineTerms}"));
        }
        if (b.Terms.PrintTotal)
            items.Add(new("TOTAL", $"合计 净额 {v.Totals.Net}  税额 {v.Totals.Tax}  含税 {v.Totals.Gross} {b.Currency}"));
        var t = b.Terms;
        items.Add(new("TERMS", $"商务条款  需求日期 {b.RequiredDate:yyyy-MM-dd}"));
        void Term(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value)) items.Add(new(label, $"{label} {value}"));
        }
        Term("主项目", t.ProjectNoParent);
        Term("子项目", t.ProjectNoChild);
        Term("材料项目", t.ProjectNoMaterial);
        Term("联系人", t.ContactPerson);
        Term("交付地点", t.DeliveryLocation);
        Term("交付期限", t.DeliveryDeadline);
        Term("运费", t.Freight);
        Term("付款条件", t.PaymentCondition);
        Term("订单类型", t.OrderType);
        Term("尺寸", t.DimensionPrint);
        for (var i = 0; i < t.QtnNotes.Length; ++i) Term($"报价条款{i + 1}", t.QtnNotes[i]);
        items.Add(new("ENGINEERING", $"工程条件与报价模式  {mode}"));
        for (var i = 0; i < conditions.Length; ++i)
        {
            items.Add(new($"condition/{i}", $"条件要求 {conditions[i].Text}"));
            var deadline = conditions[i].RequiredBefore switch
            {
                "MANUFACTURING" => "投产前",
                "ORDER_CONFIRM" => "确认订单前",
                _ => throw Incomplete()
            };
            items.Add(new($"before/{i}", $"履行节点 {deadline}"));
        }
        items.Add(new("ROUNDING", $"每次计算保留 {s.MinorDigits} 位小数，取最接近的金额。正好在两数中间时，末位取偶数。"));
        items.Add(new("RANGES", "分批交付按原报价行累计数量计算。累计数量乘单价后舍入得到累计净额，再乘税率并舍入得到累计税额，免税时税额为零。"));
        items.Add(new("DELTA", "本批净额和税额分别为本批结束与开始时累计金额之差。本批净额减去本批数量乘单价的舍入值即为尾差，保留正负号，单价不变。整批费用不可拆分。"));
        // 仅投影允许的排版空白，预检和绘制共用同一份文字。其他控制字符仍须拒绝。
        return items.ConvertAll(item => item with
        {
            Text = item.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ')
        });
    }

    // 仅在本次请求的内存字体集合中检查。失败时不向 PDFsharp 的进程级解析器登记原件。
    private static void RequireGlyphs(byte[] bytes, List<Item> items)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var font = new SixLabors.Fonts.FontCollection().Add(stream).CreateFont(12);
            var seen = new HashSet<Rune>();
            foreach (var item in items)
            foreach (var rune in item.Text.EnumerateRunes())
            {
                if (rune.Value == '\n' || !seen.Add(rune)) continue;
                if (Rune.IsControl(rune) || rune == Rune.ReplacementChar) throw Incomplete();
                if (!font.TryGetGlyphs(new SixLabors.Fonts.Unicode.CodePoint(rune.Value), out var glyphs) ||
                    glyphs.Count == 0 || glyphs.Any(g => g.GlyphMetrics.GlyphId == 0))
                    throw Invalid("QUOTE_FONT_GLYPH_MISSING");
            }
        }
        catch (SixLabors.Fonts.FontException) { throw BadTemplate(); }
        catch (EndOfStreamException) { throw BadTemplate(); }
    }

    internal static byte[] Render(QuoteSealedV1 version, QuoteTemplateOriginalV1 template)
    {
        Verify(template);
        var items = Project(version, template.Spec.Locale);
        var spec = template.Spec;
        var layout = spec.Layout;
        var family = "CP6-" + spec.FontDigest;
        RequireGlyphs(template.Font, items);
        Resolver.Value.Admit(family, template.Font);
        using var doc = new PdfDocument();
        doc.RenderEvents.RenderTextEvent += (_, args) =>
        {
            if (args.CodePointGlyphIndexPairs.Any(pair => pair.GlyphIndex == 0))
                throw Invalid("QUOTE_FONT_GLYPH_MISSING");
        };
        var font = new XFont(family, layout.FontSize, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
        var width = layout.Width - 2 * layout.Margin;
        var outstanding = items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        if (!outstanding.IsSupersetOf(["QUOTE", "IDENTITY", "CUSTOMER", "VALIDITY", "TAX", "TERMS",
                "ENGINEERING", "ROUNDING", "RANGES", "DELTA"]) ||
            outstanding.Contains("TOTAL") != version.Content.Body.Terms.PrintTotal ||
            Enumerable.Range(0, version.Content.Engineering.Basis!.Conditions.Length).Any(i =>
                !outstanding.Contains($"condition/{i}") || !outstanding.Contains($"before/{i}")) ||
            version.Content.Body.Lines.Any(l => !outstanding.Contains($"item/{l.LineId:D}") ||
                !outstanding.Contains($"price/{l.LineId:D}") ||
                outstanding.Contains($"subtotal/{l.LineId:D}") != l.PrintTotal ||
                !string.IsNullOrEmpty(l.LineTerms) && !outstanding.Contains($"terms/{l.LineId:D}"))) throw Incomplete();
        XGraphics? graphics = null;
        var y = 0;
        void Draw(string text)
        {
            if (graphics == null || y + layout.LineHeight > layout.Height - layout.Margin)
            {
                graphics?.Dispose();
                graphics = NewPage();
            }
            if (graphics.MeasureString(text, font).Width > width) throw Incomplete();
            graphics.DrawString(text, font, XBrushes.Black, layout.Margin, y + layout.FontSize);
            y += layout.LineHeight;
        }
        try
        {
            foreach (var item in items)
            {
                foreach (var paragraph in item.Text.Split('\n'))
                {
                    var row = new StringBuilder();
                    var used = 0d;
                    foreach (var rune in paragraph.EnumerateRunes())
                    {
                        if (Rune.IsControl(rune) || rune == Rune.ReplacementChar) throw Incomplete();
                        var character = rune.ToString();
                        var size = (graphics ??= NewPage()).MeasureString(character, font).Width;
                        if (used + size > width - 1 && row.Length > 0)
                        {
                            Draw(row.ToString());
                            row.Clear();
                            used = 0;
                        }
                        row.Append(character);
                        used += size;
                    }
                    if (row.Length != 0) Draw(row.ToString());
                }
                if (!outstanding.Remove(item.Id)) throw Incomplete();
            }
        }
        finally { graphics?.Dispose(); }
        if (outstanding.Count != 0) throw Incomplete();
        using var output = new MemoryStream();
        doc.Save(output, false);
        return output.ToArray();

        XGraphics NewPage()
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(layout.Width);
            page.Height = XUnit.FromPoint(layout.Height);
            y = layout.Margin;
            return XGraphics.FromPdfPage(page);
        }
    }
}
