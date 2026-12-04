using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockPlanProof(string Owner, string Id, string Version, string Digest, string Contract);
internal sealed record StockPlanScope(string Tenant, string Environment, string Mode, string? LegalEntity,
    string? Site, string? Warehouse, StockPlanProof Binding);
internal sealed record StockPlanNative(StockPlanProof DatabaseBinding, string ConnectionHandle, string TransactionHandle,
    string TransactionId, string Principal, string Isolation, string Ownership, StockPlanProof Provenance);
internal sealed record StockPlanNode(string ResourceId, string PhysicalIdentity, string Owner, string Kind, string Mode,
    int ScopeDepth, string OrderKey, string? ExpectedRevision, StockPlanProof MembershipProof, StockPlanProof WriterCoverage,
    string Storage, string[] Aliases);
internal sealed record StockPlanEdge(string Before, string After, string Reason);
internal sealed record StockPlanBody(string Contract, string OperationKey, StockPlanScope Scope, StockPlanProof Registry,
    StockPlanNative NativeUow, StockPlanNode[] Resources, StockPlanEdge[] Dependencies, string[] AcquisitionOrder,
    string WriterSetDigest, string SourceSetDigest, string CapturedAt);
internal sealed record StockResourcePlan(StockPlanBody Body, string Digest);
internal sealed record StockPlanAcquisition(string ResourceId, string PhysicalIdentity, string Mode, string TransactionId, bool HeldThroughCommit);
internal sealed record StockLockReceipt(string Contract, string PlanDigest, StockPlanNative NativeUow,
    StockPlanAcquisition[] Acquisitions, string Terminal, StockPlanProof Receipt);

internal static class StockPlanContractV1
{
    internal const string Contract = "CP6-COMPOSED-RESOURCE-PLAN/1";
    internal const string ReceiptContract = "CP6-COMPOSED-LOCK-RECEIPT/1";
    internal const string Owner = "WMS-STOCK-01";
    internal static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    internal static StockPlanProof Proof(string id, string contract, object body) =>
        new(Owner, id, "1", Digest(contract, body), contract);

    // 合同的摘要为域名、零字节和 JCS。此合同只有整数、布尔、字符串、空值与有序集合。
    internal static string Digest(string domain, object value)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes(domain));
        hash.AppendData([0]);
        hash.AppendData(Encoding.UTF8.GetBytes(Canonical(JsonSerializer.SerializeToElement(value, Wire))));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static string Canonical(JsonElement value)
    {
        var text = new StringBuilder();
        Write(text,value);
        return text.ToString();
    }

    private static void Write(StringBuilder output, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                output.Append('{');
                var first = true;
                foreach (var member in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!first) output.Append(',');
                    first = false;
                    String(output, member.Name);
                    output.Append(':');
                    Write(output, member.Value);
                }
                output.Append('}');
                break;
            case JsonValueKind.Array:
                output.Append('[');
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (index++ > 0) output.Append(',');
                    Write(output, item);
                }
                output.Append(']');
                break;
            case JsonValueKind.String:
                String(output, value.GetString()!);
                break;
            default:
                output.Append(value.GetRawText());
                break;
        }
    }

    private static void String(StringBuilder output, string text)
    {
        output.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': output.Append("\\\""); break;
                case '\\': output.Append("\\\\"); break;
                case '\b': output.Append("\\b"); break;
                case '\f': output.Append("\\f"); break;
                case '\n': output.Append("\\n"); break;
                case '\r': output.Append("\\r"); break;
                case '\t': output.Append("\\t"); break;
                case < ' ': output.Append("\\u").Append(((int)c).ToString("x4")); break;
                default: output.Append(c); break;
            }
        }
        output.Append('"');
    }
}
