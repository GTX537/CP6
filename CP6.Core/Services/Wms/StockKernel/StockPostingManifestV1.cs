using System.Numerics;
using System.Text.Json;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.StockKernel.StockDirectMoveValuesV1;

namespace CP6.Core.Services.Wms.StockKernel;

// 调用方须从已授权的来源 Owner 读取清单。库存侧独立核对原清单与计划，不能从计划反推授权。
internal static partial class StockPostingManifestV1
{
    internal static string Action(string postingKind) => postingKind switch
    {
        "RECEIPT" => "RECEIVE",
        "MOVE" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE" => "MOVE",
        "SHIP" => "SHIP",
        "CONSUME" => "CONSUME",
        "ADJUSTMENT" => "ADJUST",
        "RETURN" => "RETURN",
        _ => throw RmaFormalStoreV1.Error("ACTION_KIND_MISMATCH", 400)
    };

    private static Exception Mismatch() => RmaFormalStoreV1.Error("SOURCE_BINDING_MISMATCH", 400);

    internal static IReadOnlyDictionary<string, ReturnStockPartV1> Bind(
        ReturnStockManifestV1 manifest, ReturnStockPlanRequestV1 request, bool historical = false, IReadOnlyDictionary<FulfilmentRefV1,StockPostingConversionV1>? conversions = null)
    {
        try { return BindManifest(manifest, request, historical, conversions); }
        catch (JsonException) { throw Mismatch(); }
        catch (FormatException) { throw Mismatch(); }
    }

    private static IReadOnlyDictionary<string, ReturnStockPartV1> BindManifest(
        ReturnStockManifestV1 manifest, ReturnStockPlanRequestV1 request, bool historical = false, IReadOnlyDictionary<FulfilmentRefV1,StockPostingConversionV1>? conversions = null)
    {
        if (!historical && manifest!=null && request?.Data.ValueKind==JsonValueKind.Object)
        {
            const int maxBytes=2*1024*1024;
            if (manifest.Parts?.Length>500 ||
                request.Data.TryGetProperty("lines",out var inputs) && inputs.ValueKind==JsonValueKind.Array &&
                (inputs.GetArrayLength()>500 || inputs.EnumerateArray().Sum(x=>x.ValueKind==JsonValueKind.Object &&
                    x.TryGetProperty("spans",out var selectedSpans) && selectedSpans.ValueKind==JsonValueKind.Array ? (long)selectedSpans.GetArrayLength() : 0L)>2000) ||
                System.Text.Encoding.UTF8.GetByteCount(request.Data.GetRawText())>maxBytes ||
                JsonSerializer.SerializeToUtf8Bytes(request,RmaFormalStoreV1.Json).Length>maxBytes ||
                JsonSerializer.SerializeToUtf8Bytes(manifest,RmaFormalStoreV1.Json).Length>maxBytes)
                throw RmaFormalStoreV1.Error("STOCK_ATOMIC_GROUP_TOO_LARGE",413);
        }
        if (manifest==null || request==null || request.ExecutionManifestRef==null || manifest.Schema != "STK-SOURCE-EXECUTION-1" || manifest.Parent != request.Source ||
            manifest.OccurredAt != request.OccurredAt || request.ExecutionManifestRef.Digest != Digest(manifest) ||
            manifest.Parts is not { Length: > 0 and <= 500 } || request.Data.ValueKind != JsonValueKind.Object ||
            !request.Data.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String ||
            !request.Data.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array ||
            lines.GetArrayLength() != manifest.Parts.Length)
            throw Mismatch();
        if (!Source(manifest.Parent) || !Evidence(manifest.AuthorityRef) || manifest.Scope == null ||
            request.Use==null || !ValidKey(manifest.Scope.TargetKey,160) || !IsDigest(manifest.Scope.MemberDigest) ||
            manifest.Scope.DefinitionRef!=null && !Evidence(manifest.Scope.DefinitionRef) || !Code(request.Use.PurposeRef))
            throw Mismatch();
        if (!historical)
        {
            if (!Evidence(request.ExecutionManifestRef) || string.IsNullOrWhiteSpace(request.Reason) ||
                request.ExpectedPools==null || request.ExpectedPools.Any(p=>p==null || p.PoolId==Guid.Empty ||
                    !long.TryParse(p.Revision,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out _)) ||
                request.ExpectedPools.DistinctBy(p=>p.PoolId).Count()!=request.ExpectedPools.Length) throw Mismatch();
            if (manifest.PostingKind=="RETURN")
            {
                Exact(request.Data,"kind","lines","originalMovementRef");
                var original=Field(request.Data,"originalMovementRef");
                // 历史 WMS-IN 适配器保存带摘要的外部流水引用；下游库存原回执使用其三段身份。
                if (original.ValueKind!=JsonValueKind.Object || !ValidKey(RequiredString(original,"owner"),128) ||
                    !ValidKey(RequiredString(original,"id"),160) || !ValidKey(RequiredString(original,"version"),64)) throw Mismatch();
            }
            else Exact(request.Data,"kind","lines");
        }
        var action = Action(manifest.PostingKind);
        if (kind.GetString() != manifest.PostingKind || manifest.RequestedAction != action || request.Use.Action != action)
            throw RmaFormalStoreV1.Error("ACTION_KIND_MISMATCH", 400);

        var parts = new Dictionary<string, ReturnStockPartV1>(StringComparer.Ordinal);
        var occurrences = new HashSet<ReturnStockOccurrenceV1>();
        foreach (var part in manifest.Parts)
        {
            if (part==null || !Source(part.Source) || !Code(part.InputUomRef) || !Code(part.BaseUomRef) || !Evidence(part.AllowanceRef) ||
                part.Occurrence==null || !ValidKey(part.ClientLineKey,64) ||
                !parts.TryAdd(part.ClientLineKey, part) || part.Occurrence.Producer != part.Source.Producer ||
                !ValidKey(part.Occurrence.OccurrenceKey,160) || !ValidKey(part.Occurrence.EffectKey,160) ||
                !occurrences.Add(part.Occurrence))
                throw Mismatch();
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var spans = new List<ReturnStockSpanV1>();
        foreach (var line in lines.EnumerateArray())
        {
            var key = RequiredString(line, "clientLineKey");
            if (!seen.Add(key) || !parts.TryGetValue(key, out var part) || !line.TryGetProperty("sourceUse", out var useJson))
                throw Mismatch();
            var use = useJson.Deserialize<ReturnStockSourceUseV1>(RmaFormalStoreV1.Json);
            if (use == null || use.Source != part.Source || use.AllowanceRef != part.AllowanceRef ||
                use.InputUomRef != part.InputUomRef)
                throw Mismatch();
            var input = Number(RequiredString(line, "inputQuantity"), positive: true);
            var quantity = Number(part.BaseQuantity, positive: true);
            if (input != Number(part.InputQuantity, positive: true) ||
                use.ConversionRef == null && (part.InputUomRef != part.BaseUomRef || input != quantity))
                throw Mismatch();
            if (use.ConversionRef is { } proof &&
                (conversions==null || !conversions.TryGetValue(proof,out var conversion) ||
                 conversion.From!=part.InputUomRef || conversion.To!=part.BaseUomRef ||
                 conversion.Numerator<=0 || conversion.Denominator<=0 || input*conversion.Numerator!=quantity*conversion.Denominator))
                throw Mismatch();
            RequireLegs(manifest.PostingKind, line);
            if (!historical) RequireBusinessLine(manifest.PostingKind,line,part);
            if (part.LineBusinessDigest!=(historical ? Digest(line) : StockPostingBusinessV1.Digest(line))) throw Mismatch();
            if (line.TryGetProperty("spans", out var selected))
            {
                if (selected.ValueKind != JsonValueKind.Array) throw Mismatch();
                var ranges = selected.Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json) ?? throw Mismatch();
                if (spans.Count + ranges.Length > 2000) throw Mismatch();
                BigInteger amount = 0;
                foreach (var range in ranges)
                {
                    if (range==null) throw Mismatch();
                    var from = Number(range.From);
                    var to = Number(range.To);
                    if (range.RootId == Guid.Empty || to <= from) throw Mismatch();
                    amount += to - from;
                }
                if (ranges.Length != 0 && amount != quantity) throw Mismatch();
                spans.AddRange(ranges);
            }
        }
        foreach (var root in spans.GroupBy(s => s.RootId))
        {
            BigInteger previousEnd = -1;
            foreach (var span in root.OrderBy(s => Number(s.From)))
            {
                if (Number(span.From) < previousEnd) throw RmaFormalStoreV1.Error("STOCK_RANGE_OVERLAP", 409);
                previousEnd = Number(span.To);
            }
        }
        return parts;
    }

    private static void RequireLegs(string kind, JsonElement line)
    {
        static string Place(JsonElement line, string field)
        {
            if (!line.TryGetProperty(field, out var place)) throw Mismatch();
            var placeKind = RequiredString(place, "kind");
            if (placeKind == "LOCATION" &&
                (!place.TryGetProperty("locationId", out var location) || location.ValueKind != JsonValueKind.String ||
                 !location.TryGetGuid(out var locationId) || locationId == Guid.Empty ||
                 !place.TryGetProperty("warehouseId", out var warehouse) || warehouse.ValueKind != JsonValueKind.String ||
                 !warehouse.TryGetGuid(out var warehouseId) || warehouseId == Guid.Empty)) throw Mismatch();
            return placeKind;
        }
        static bool HasSpans(JsonElement line) =>
            line.TryGetProperty("spans", out var spans) && spans.ValueKind == JsonValueKind.Array && spans.GetArrayLength() > 0;

        var valid = kind switch
        {
            "RECEIPT" => Place(line, "destination") == "LOCATION" && !HasSpans(line) &&
                line.TryGetProperty("qualityBasis", out var basis) && RequiredString(basis, "kind") is "REQUIRES_INSPECTION" or "EXPLICIT_SKIP",
            "MOVE" => HasSpans(line) && Place(line, "sourcePlace") == "LOCATION" && Place(line, "destination") == "LOCATION" &&
                line.GetProperty("sourcePlace").GetProperty("locationId").GetGuid() != line.GetProperty("destination").GetProperty("locationId").GetGuid(),
            "TRANSIT_DISPATCH" => HasSpans(line) && Place(line, "sourcePlace") == "LOCATION" && Place(line, "destination") == "TRANSIT",
            "TRANSIT_RECEIVE" => HasSpans(line) && Place(line, "sourcePlace") == "TRANSIT" && Place(line, "destination") == "LOCATION",
            "SHIP" => HasSpans(line) && Place(line, "sourcePlace") == "LOCATION" && Place(line, "destination") is "TRANSIT" or "EXTERNAL",
            "CONSUME" => HasSpans(line) && Place(line, "sourcePlace") == "LOCATION" && Place(line, "destination") == "CONSUMED",
            "RETURN" => HasSpans(line) && Place(line, "destination") == "LOCATION" &&
                line.TryGetProperty("returnQuality", out var returned) && RequiredString(returned, "kind") is "PENDING_INSPECTION" or "REACCEPTED",
            "ADJUSTMENT" => Place(line, "place") == "LOCATION" &&
                line.TryGetProperty("countOrDisposalDecision", out var decision) && decision.ValueKind == JsonValueKind.Object &&
                (RequiredString(line, "direction"), HasSpans(line)) is ("GAIN", false) or ("LOSS", true),
            _ => false
        };
        if (!valid) throw Mismatch();
    }

    private static string RequiredString(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
        field.ValueKind == JsonValueKind.String && field.GetString() is { Length: > 0 } result ? result : throw Mismatch();
}
