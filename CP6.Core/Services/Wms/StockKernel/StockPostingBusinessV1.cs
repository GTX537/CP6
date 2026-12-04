using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CP6.Core.Services.Wms.StockKernel;

internal static class StockPostingBusinessV1
{
    internal static string Line(object line) => Digest(JsonSerializer.SerializeToElement(line,RmaFormalStoreV1.Json));
    internal static string Digest(JsonElement value)
    {
        var normalized=Normalize(value,"") ?? throw RmaFormalStoreV1.Error("SOURCE_BINDING_MISMATCH",400);
        var bytes=Encoding.UTF8.GetBytes(StockPlanContractV1.Canonical(JsonSerializer.SerializeToElement(normalized)));
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static JsonNode? Normalize(JsonElement value,string field)
    {
        if (value.ValueKind==JsonValueKind.Object)
        {
            var item=new JsonObject();
            foreach(var member in value.EnumerateObject())
            {
                if (field=="claimSpends" && member.Name=="expectedClaimRevision") continue;
                if (item.ContainsKey(member.Name)) throw RmaFormalStoreV1.Error("SOURCE_BINDING_MISMATCH",400);
                item.Add(member.Name,Normalize(member.Value,member.Name));
            }
            return item;
        }
        if (value.ValueKind==JsonValueKind.Array)
        {
            var items=value.EnumerateArray().Select(x=>Normalize(x,field)).ToArray();
            IEnumerable<JsonNode?> ordered=field switch
            {
                "spans" or "oldSpans" or "newSpans" or "backing" =>
                    items.OrderBy(x=>x!["rootId"]!.GetValue<string>(),StringComparer.Ordinal)
                        .ThenBy(x=>StockDirectMoveValuesV1.Number(x!["from"]!.GetValue<string>()))
                        .ThenBy(x=>StockDirectMoveValuesV1.Number(x!["to"]!.GetValue<string>())),
                "lines" or "parts" => items.OrderBy(x=>x!["clientLineKey"]!.GetValue<string>(),StringComparer.Ordinal),
                "retainedClaimIds" => items.OrderBy(x=>x!.GetValue<string>(),StringComparer.Ordinal),
                "claimSpends" => items.OrderBy(x=>x!["claimId"]!.GetValue<string>(),StringComparer.Ordinal)
                    .ThenBy(x=>x!["bindingId"]!.GetValue<string>(),StringComparer.Ordinal),
                _=>items
            };
            return new JsonArray(ordered.ToArray());
        }
        if (value.ValueKind==JsonValueKind.String)
        {
            var text=value.GetString()!;
            if (field is "inputQuantity" or "baseQuantity" or "quantity" or "grantedQuantity" or "from" or "to")
                return JsonValue.Create(StockDirectMoveValuesV1.Text(StockDirectMoveValuesV1.Number(text)));
            if (field is "rootId" or "claimId" or "bindingId" or "locationId" or "warehouseId" or "siteId" or
                "poolId" or "allocationId" or "retainedClaimIds")
                return Guid.TryParse(text,out var id) && id!=Guid.Empty ? JsonValue.Create(id.ToString("D")) :
                    throw RmaFormalStoreV1.Error("SOURCE_BINDING_MISMATCH",400);
            return JsonValue.Create(text);
        }
        return value.ValueKind==JsonValueKind.Null ? null : JsonNode.Parse(value.GetRawText());
    }
}
