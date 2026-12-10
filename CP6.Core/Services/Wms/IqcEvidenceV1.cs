using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Wms;

internal static class IqcEvidenceV1
{
    internal static readonly JsonSerializerOptions Json = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(EngineeringProductStoreV1.Json)
        {
            NumberHandling = JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString
        };
        options.Converters.Add(new UtcInstant());
        return options;
    }

    internal static string Digest<T>(T value) => MainOwnerOperationJournalV1.Digest(Encode(value));
    internal static byte[] Encode<T>(T value) => CanonicalBody(JsonSerializer.SerializeToElement(value, Json));

    internal static byte[] CanonicalBody(JsonElement value)
    {
        try
        {
            Validate(value);
            // 复用现有 Unicode 标量排序和精确 JSON 转义，不引入工程证据的摘要前缀。
            return IterationReviewCanonicalV1.Bytes(value);
        }
        catch (Exception error) when (error is not OrderPriceCorrectionException &&
            error is (InvalidOperationException or ArgumentException))
        {
            throw new OrderPriceCorrectionException("IQC_EVIDENCE_UNICODE_INVALID", 400, error);
        }
    }

    private static void Validate(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var field in value.EnumerateObject())
                {
                    if (!names.Add(field.Name)) throw new OrderPriceCorrectionException("DUPLICATE_KEY", 400);
                    Text(field.Name);
                    Validate(field.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray()) Validate(item);
                break;
            case JsonValueKind.String:
                Text(value.GetString()!);
                break;
            case JsonValueKind.Number:
                throw new OrderPriceCorrectionException("JSON_NUMBER_FORBIDDEN", 400);
        }
    }

    private static void Text(string value)
    {
        if (!value.IsNormalized(NormalizationForm.FormC)) throw new OrderPriceCorrectionException("STRING_NOT_NFC", 400);
    }

    private sealed class UtcInstant : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.GetDateTimeOffset();

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture));
    }
}
