using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Mes;

// QAP 自有原件按字段序和规范十进制文本编码。外部原件始终沿用签发方的字节及摘要。
internal static class QualityPolicyEvidenceV1
{
    internal static readonly JsonSerializerOptions Read = new(EngineeringProductStoreV1.Json)
    { NumberHandling=JsonNumberHandling.AllowReadingFromString };

    internal static byte[] Encode<T>(T value)
    {
        var element=JsonSerializer.SerializeToElement(value,EngineeringProductStoreV1.Json);
        using var bytes=new MemoryStream();
        using (var writer=new Utf8JsonWriter(bytes,new JsonWriterOptions { Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            Write(writer,element);
        return bytes.ToArray();
    }

    private static void Write(Utf8JsonWriter writer,JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                // 合同字段均为 ASCII 标识，其序与 Unicode 码点序一致。
                foreach (var field in value.EnumerateObject().OrderBy(p=>p.Name,StringComparer.Ordinal))
                { writer.WritePropertyName(field.Name);Write(writer,field.Value); }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var entry in value.EnumerateArray()) Write(writer,entry);
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                writer.WriteStringValue(value.GetRawText());
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }
}
