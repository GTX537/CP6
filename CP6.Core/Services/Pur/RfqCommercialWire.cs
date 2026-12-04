using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Pur;

/// <summary>RFQ 的传输指纹、业务规范正文和金额类型各自保留其合同语义。</summary>
internal static class RfqCommercialWire
{
    internal const string Canon = "RFQ-CANON-1";
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Converters = { new InstantConverter(), new StoredGuidConverter() },
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    // 原件中的 UUID 按值读取，包括历史大小写、括号和无横线表示。外部命令的 Id 字段仍由 Id 校验。
    private sealed class StoredGuidConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && Guid.TryParse(reader.GetString(), out var id) ? id : throw new JsonException();
        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }

    private sealed class InstantConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var value = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            if (value is null || value.Length < 20 || !(value.EndsWith('Z') || value.Length >= 25 && value[^6] is '+' or '-') ||
                !DateTimeOffset.TryParseExact(value, ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFK"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var result)) throw new JsonException();
            return result;
        }
        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
    }

    internal static OrderPriceCorrectionException Error(string code, int status = 422) => new(code, status);
    internal static void Require(bool condition, string code = "RFQ_TERMS_INCOMPLETE", int status = 422)
    {
        if (!condition) throw Error(code, status);
    }

    internal static T Parse<T>(ReadOnlySpan<byte> bytes)
    {
        try { return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw Error("RFQ_INVALID_INPUT", 400); }
        catch (JsonException) { throw Error("RFQ_INVALID_INPUT", 400); }
    }

    internal static void ValidateCommand(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 64 });
            Require(document.RootElement.ValueKind == JsonValueKind.Object, "RFQ_INVALID_INPUT", 400);
            Inspect(document.RootElement);
        }
        catch (JsonException) { throw Error("RFQ_INVALID_INPUT", 400); }
        static void Inspect(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
                foreach (var member in node.EnumerateObject())
                {
                    var scale = member.Name switch
                    {
                        "quantity" or "qty" or "evaluationQty" or "lower" or "upper" or "requestedQty" or "offeredQty"
                            or "priceBasisQty" or "minimumOrderQty" or "orderMultiple" => 6,
                        "unitPrice" => 8,
                        "amount" => 4,
                        _ => -1
                    };
                    if (scale >= 0 && member.Value.ValueKind != JsonValueKind.Null)
                    {
                        Require(member.Value.ValueKind == JsonValueKind.String, "RFQ_INVALID_INPUT", 400);
                        try { DecimalText(member.Value.GetString()!, 19, scale); }
                        catch (OrderPriceCorrectionException e) when (e.Message == "RFQ_INVALID_DECIMAL") { throw Error("RFQ_INVALID_DECIMAL", 400); }
                    }
                    Inspect(member.Value);
                }
            if (node.ValueKind == JsonValueKind.Array)
                foreach (var member in node.EnumerateArray())
                {
                    Require(member.ValueKind != JsonValueKind.Null, "RFQ_INVALID_INPUT", 400);
                    Inspect(member);
                }
        }
    }

    internal static Guid Id(string value)
    {
        Require(Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty && id.ToString("D") == value,
            "RFQ_INVALID_INPUT", 400);
        return id;
    }

    internal static string Key(string value)
    {
        Require(value is { Length: > 0 and <= 128 } && value.Trim() == value && value.IsNormalized()
            && !value.Any(char.IsControl), "RFQ_INVALID_INPUT", 400);
        return value;
    }

    internal static string DecimalText(string value, int precision, int scale)
    {
        Require(value is { Length: > 0 } && value.Length <= precision + 1, "RFQ_INVALID_DECIMAL", 422);
        var dot = value.IndexOf('.');
        var digits = dot < 0 ? value.Length : dot;
        Require(digits > 0 && digits <= precision - scale && (digits == 1 || value[0] != '0') &&
            (dot < 0 || value.Length - dot - 1 >= 1 && value.Length - dot - 1 <= scale) &&
            value.AsSpan(0, digits).IndexOfAnyExceptInRange('0', '9') < 0 &&
            (dot < 0 || value.AsSpan(dot + 1).IndexOfAnyExceptInRange('0', '9') < 0), "RFQ_INVALID_DECIMAL", 422);
        return dot < 0 ? value + "." + new string('0', scale) : value.PadRight(dot + scale + 1, '0');
    }

    internal static byte[] CommandInput(string method, string canonicalPath, byte[] original)
        => [.. Encoding.UTF8.GetBytes(method.ToUpperInvariant() + "\n" + canonicalPath + "\n"), .. original];

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static byte[] CanonicalContent<T>(T data, IEnumerable<RfqSourceOriginal> sources) =>
        Canonical(new RfqContent<T>(data, sources.Distinct().ToArray()));

    // 输入是有类型的业务正文。集合在此以业务身份排序，tier 和金额计算步骤保持原顺序。
    internal static byte[] Canonical<T>(T value) => Canonical(value, false);

    internal static byte[] Canonical<T>(T value, bool purchaseOrder)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Write(writer, JsonSerializer.SerializeToElement(value, Json), null, purchaseOrder);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value, string? field, bool purchaseOrder)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var member in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(member.Name);
                    Write(writer, member.Value, member.Name, purchaseOrder);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in CanonicalItems(value, field, purchaseOrder)) Write(writer, item, null, purchaseOrder);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                var text = value.GetString()!;
                writer.WriteStringValue(field switch
                {
                    "quantity" or "qty" or "evaluationQty" or "lower" or "upper" or "requestedQty" or "offeredQty" or "appliedQty"
                        or "priceBasisQty" or "minimumOrderQty" or "orderMultiple" => DecimalText(text, 19, 6),
                    "unitPrice" => DecimalText(text, 19, 8),
                    "amount" or "goodsAmount" or "comparableAmount" or "completeTotal" => DecimalText(text, 19, 4),
                    "rate" => DecimalText(text, 28, 12),
                    "owner" or "id" or "version" => text.Normalize(),
                    _ when field?.EndsWith("Key", StringComparison.Ordinal) == true => text.Normalize(),
                    _ => text
                });
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static IEnumerable<JsonElement> CanonicalItems(JsonElement array, string? field, bool purchaseOrder)
    {
        // 只给业务集合指定身份。录入行、阶梯及金额组件的原顺序参与摘要。
        Func<JsonElement, string>? identity = field switch
        {
            "sources" => item => Fields(item, "kind", "key", "version"),
            "commercialRefs" or "evidence" when purchaseOrder => ReferenceIdentity,
            "grants" when purchaseOrder => item => item.ValueKind==JsonValueKind.String?item.GetString()!:Fields(item,"grantId"),
            "taxes" or "taxSnapshots" when purchaseOrder => item => Fields(item,"manifestRowId"),
            "portions" when purchaseOrder => item => Fields(item,"claimId"),
            "rates" when purchaseOrder => item => Fields(item,"selectionId"),
            "sourceShareQuantities" when purchaseOrder => ReferenceIdentity,
            "responses" or "statements" or "expectedResponseHeads" or "responseHeadBindings" or "assessments"
                when purchaseOrder => item => Fields(item,"scheduleId"),
            "scheduleIds" or "completeForScheduleIds" or "allowedScheduleIds" or "open" or "closed" or "workingWeekdays"
                when purchaseOrder => item => item.GetRawText(),
            "attachmentRefs" or "evidenceRefs" or "newEvidenceRefs" or "requirementEvidenceRefs" or "roundingEvidenceRefs"
                or "sourceShares" or "sourceShareRefs" or "sourceShareGrantRefs" or "grantRefs" => ReferenceIdentity,
            "suppliers" => item => Fields(item, "supplierKey", "recipientKey", "channel"),
            "sourceLinks" => item => Fields(item, "linkId"),
            "candidates" => item => Fields(item, "rfqLineId", "quoteVersionId", "quoteLineId"),
            "allocations" => AllocationIdentity,
            "expectedBindings" => item => Fields(item, "scopeAtomKey", "epoch", "revision"),
            "oldToNew" => item => Fields(item, "oldLineId", "newLineId"),
            "charges" => item => Fields(item, "occurrenceKey", "economicTermKey", "chargeId"),
            "groups" => item => Fields(item, "groupId"),
            "rows" => item => Fields(item, "manifestRowId"),
            "claims" => item => Fields(item, "nativeGrant"),
            "scopeAtomKeys" or "quoteVersionIds" or "allocationIds" or "sourceShareGrantIds" or "quoteLineIds"
                or "supersedePriceVersionIds" or "superseded" or "siteKeys" or "fxUses" or "reasons" =>
                item => item.GetString()!.Normalize(),
            _ => null
        };
        var entries = array.EnumerateArray();
        return identity == null ? entries : entries.OrderBy(identity, StringComparer.Ordinal)
            .ThenBy(item => Encoding.UTF8.GetString(Canonical(item,purchaseOrder)), StringComparer.Ordinal);
    }

    private static string AllocationIdentity(JsonElement value) =>
        value.GetProperty("allocationId").ValueKind == JsonValueKind.Null
            ? Fields(value, "rfqLineId", "quoteVersionId", "quoteLineId", "supplierKey")
            : Fields(value, "allocationId");

    private static string ReferenceIdentity(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) return value.GetString()!.Normalize();
        var reference = value.TryGetProperty("grantRef", out var grant) ? grant : value;
        return Fields(reference, "owner", "id", "version");
    }

    private static string Fields(JsonElement value, params string[] fields) =>
        string.Join('\0', fields.Select(field => value.GetProperty(field).GetString()?.Normalize()));
}
