using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;

namespace CP6.Core.Services.Wms;

public sealed record InboundProductionRequestV1(Guid RequestKey, string SourceKind, Guid SiteId, FulfilmentRefV1 OutputRef,
    string OutputLineKey, FulfilmentRangeV1 SourceRange, string InputQty, ReturnStockCodeV1 InputUom,
    FulfilmentRefV1? ConversionRef, ReturnStockPlaceV1 Destination, DateTimeOffset OccurredAt, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record InboundProductionPrepareV1(string ExpectedVersion, string ExpectedInputDigest);

public sealed record InboundRequestDraftV1(FulfilmentRefV1 Ref, string InputDigest, string State, Guid? WorkId)
{
    [JsonIgnore]
    public string EntityTag => InboundReceiptContractV1.EndpointTag(Ref);
}

public sealed record InboundOriginalResultV1(string Status, Guid RequestKey, FulfilmentRefV1? RequestRef, Guid? WorkId,
    FulfilmentRefV1? IntentRef, ReturnStockPlanRefV1? StockPlanRef, string? ReceiptNo, ReturnStockResponseV1? StockResult);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record InboundReceiptLookupV1(Guid RequestKey);

internal sealed record InboundSourceRangeV1(string LineKey, FulfilmentRefV1 Source, string SourceLineKey,
    FulfilmentRangeV1 Range, string Ceiling, FulfilmentRefV1 Grant, ReturnStockOccurrenceV1 Leaf);

internal sealed record InboundGrantV1(FulfilmentRefV1 RequestRef, FulfilmentRefV1 OriginalGrant, string? GrIntentHash,
    InboundSourceRangeV1[] Ranges, StockPostingAuthorityV1 Stock, string? WorkOrderNo = null);

internal sealed record InboundFrozenPlanV1(FulfilmentRefV1 IntentRef, FulfilmentRefV1 GrantRef, string? GrIntentHash,
    string StockEffectDigest, ReturnStockPlanRefV1 StockPlanRef, ReturnStockManifestV1 Manifest,
    ReturnStockPlanRequestV1 StockRequest, InboundSourceRangeV1[] Ranges, string? WorkOrderNo);

// 仅由对应专业 Owner 的同库参加者实现。缺实际提供者的种类保持封闭。
internal interface IInboundReceiptSourceV1 : IStockQuantitySourceV1
{
    string SourceKind { get; }
    Task<bool> CanReadRequestAsync(CP6Context db, OperationsAccessV1 reader, InboundRequestRowV1 request, CancellationToken ct);
    Task<InboundGrantV1?> ReadCommittedGrantAsync(CP6Context db, OperationsAccessV1 reader, InboundRequestRowV1 request, CancellationToken ct);
    Task<FulfilmentRefV1?> HoldBeforeGrantClosureAsync(CP6Context db, OperationsAccessV1 access, InboundRequestRowV1 request,
        Guid closeKey, CancellationToken ct);
}

public sealed class InboundReceiptSourceRegistryV1
{
    private readonly Dictionary<string, IInboundReceiptSourceV1> sources;

    internal InboundReceiptSourceRegistryV1(IEnumerable<IInboundReceiptSourceV1> registered) =>
        sources = registered.ToDictionary(source => source.SourceKind, StringComparer.Ordinal);

    internal IInboundReceiptSourceV1? Find(string kind) => sources.GetValueOrDefault(kind);
}

internal static class InboundReceiptContractV1
{
    internal const int MaxProductionBytes = 16384;
    internal const int MaxPurchaseBytes = 524288;
    internal const string Owner = "WMS_IN";
    internal static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    internal static OrderPriceCorrectionException Error(string code, int status) => new(code, status);
    internal static OrderPriceCorrectionException Hidden() => Error("IN_ORIGINAL_NOT_FOUND", 404);
    internal static bool Digest(string? digest) => digest is { Length: 64 } &&
        digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max &&
        value == value.Trim() && !value.Any(char.IsControl);

    internal static bool Version(string? value) => Text(value, 32) && value![0] is >= '1' and <= '9' && value.All(char.IsAsciiDigit);

    internal static bool Reference(FulfilmentRefV1? value) => value != null && Text(value.Owner, 128) &&
        Text(value.Id, 512) && Version(value.Version) && Digest(value.Digest);

    internal static bool SameReference(FulfilmentRefV1 left, FulfilmentRefV1 right) =>
        left.Owner == right.Owner && left.Version == right.Version && left.Digest == right.Digest &&
        CanonicalId(left.Id) == CanonicalId(right.Id);

    private static string CanonicalId(string raw) => Guid.TryParse(raw, out var uuid) ? uuid.ToString("D") : raw;

    internal static Guid WireGuid(string? value)
    {
        if (!Guid.TryParseExact(value, "D", out var id) || id == Guid.Empty || id.ToString("D") != value)
            throw Error("IN_REQUEST_INVALID", 400);
        return id;
    }

    internal static decimal Quantity(string? value)
    {
        if (value == null || !System.Text.RegularExpressions.Regex.IsMatch(value, @"\A(0|[1-9][0-9]{0,12})(\.[0-9]{1,8})?\z") ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity))
            throw Error("IN_QUANTITY_INVALID", 400);
        return quantity;
    }

    internal static string Fixed(decimal value) => value.ToString("0.00000000", CultureInfo.InvariantCulture);

    internal static string Hash(object value)
    {
        var canonical = StockPlanContractV1.Canonical(JsonSerializer.SerializeToElement(value, WireOptions));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    internal static (InboundProductionRequestV1 Input, string Digest) Production(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxProductionBytes) throw Error("IN_REQUEST_INVALID", 400);
        try
        {
            var input = JsonSerializer.Deserialize<InboundProductionRequestV1>(bytes, WireOptions) ?? throw Error("IN_REQUEST_INVALID", 400);
            using var document = JsonDocument.Parse(bytes);
            var body = document.RootElement;
            WireGuid(body.GetProperty("requestKey").GetString());
            WireGuid(body.GetProperty("siteId").GetString());
            WireGuid(body.GetProperty("destination").GetProperty("warehouseId").GetString());
            WireGuid(body.GetProperty("destination").GetProperty("locationId").GetString());
            if (input.SourceKind is not ("PRODUCTION" or "TRIAL") || !Reference(input.OutputRef) ||
                input.OutputRef.Owner != "MES" || !Text(input.OutputLineKey, 128) ||
                input.Destination.Kind != "LOCATION" || input.InputUom is not { } unit ||
                !Text(unit.Id, 128) || !Version(unit.Version) || !Text(input.Reason, 1024) ||
                input.ConversionRef != null && !Reference(input.ConversionRef) ||
                input.OccurredAt.Ticks % TimeSpan.TicksPerMillisecond != 0)
                throw Error("IN_REQUEST_INVALID", 400);
            WireGuid(input.OutputRef.Id);
            var from = Quantity(input.SourceRange.From);
            var to = Quantity(input.SourceRange.To);
            var quantity = Quantity(input.InputQty);
            if (to <= from || quantity <= 0 || input.ConversionRef == null && quantity != to - from)
                throw Error("IN_QUANTITY_INVALID", 400);
            var digest = Hash(new { schema = "IN-PRODUCTION-REQUEST-1", input = new
            {
                input.SourceKind, input.SiteId, input.OutputRef, input.OutputLineKey,
                sourceRange = new { from = Fixed(from), to = Fixed(to) }, inputQty = Fixed(quantity),
                input.InputUom, input.ConversionRef, input.Destination,
                occurredAt = input.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                input.Reason
            }});
            return (input, digest);
        }
        catch (JsonException)
        {
            throw Error("IN_REQUEST_INVALID", 400);
        }
    }

    internal static FulfilmentRefV1 RequestRef(InboundRequestRowV1 row, string version = "1") =>
        new(Owner, row.Id.ToString("D"), version, row.Digest);

    internal static string EndpointTag(FulfilmentRefV1 reference) =>
        $"\"IN1:{reference.Id}:{reference.Version}:{reference.Digest}\"";

    internal static string SourceKey(Guid environment, string sourceKind, InboundSourceRangeV1 range)
    {
        var id = CanonicalId(range.Source.Id);
        // 物理源的同一原行在后继修订及多个传输键之间仍共用一份区间。
        return Hash(new { schema = "IN-SOURCE-ROOT-1", environment, sourceKind,
            range.Source.Owner, id, range.SourceLineKey });
    }
}
