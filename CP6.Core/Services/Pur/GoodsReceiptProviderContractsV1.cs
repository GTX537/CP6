using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GoodsReceiptArrivalInputV1([property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid PoId,
    FulfilmentRefV1 Evidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GoodsReceiptSliceInputV1(string ArrivalLine,
    [property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid PoLineId,
    [property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid ScheduleId,
    [property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid PortionId,
    FulfilmentRangeV1 Range);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GoodsReceiptRegistrationV1([property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid ArrivalId,
    [property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid PoRevisionId, GoodsReceiptSliceInputV1[] Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GoodsReceiptGrantInputV1(FulfilmentRefV1 StockAndQualityEvidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GoodsReceiptVoidInputV1(FulfilmentRefV1 Correction);

public sealed record GoodsReceiptArrivalLineV1(string Id, string Item, string Quantity, ReturnStockCodeV1 Unit);
public sealed record GoodsReceiptArrivalV1(Guid Id, FulfilmentRefV1 Evidence, string Producer, string EventId, Guid PoId,
    string Supplier, string Site, DateTimeOffset OccurredAt, GoodsReceiptArrivalLineV1[] Lines);

public sealed record GoodsReceiptLeafV1(Guid Id, string ArrivalLine, FulfilmentRangeV1 ArrivalRange, Guid PoLineId,
    Guid ScheduleId, Guid PortionId, string Item, ReturnStockCodeV1 Unit, string Quantity,
    FulfilmentRefV1 Domain, ReturnStockWireSourceV1 Source, ReturnStockOccurrenceV1 Occurrence);

public sealed record GoodsReceiptLineScopeV1(Guid PartId, FulfilmentRangeV1[] Effective, FulfilmentRangeV1[] Excluded);
public sealed record GoodsReceiptLineAmountsV1(Guid PartId, FulfilmentRefV1 Domain, ReturnStockCodeV1 CoordinateUnit,
    string EffectiveQuantity, string? OriginalPhysicalQuantity, Guid? PhysicalRoot, string Quality);
public sealed record GoodsReceiptViewV1(Guid Id, Guid ArrivalId, Guid PoId, Guid PoRevisionId, string IntentHash,
    string BusinessVersion, string ScopeVersion, string Commercial, string Physical, string Quality,
    GoodsReceiptLeafV1[] Parts, GoodsReceiptLineScopeV1[] Scope, GoodsReceiptLineAmountsV1[] Amounts,
    FulfilmentRefV1? Grant, Guid? StockOperation)
{
    public string ScopeTag => GoodsReceiptWireV1.Tag(this);
}

public sealed record GoodsReceiptCommandV1(Guid RequestKey, string Kind, Guid ResourceId, string State, JsonElement Original);

public sealed record GoodsReceiptDiscoveryQueryV1(string Site, string? Supplier, string? Item, int Limit = 20, string? Cursor = null);

public sealed record GoodsReceiptDiscoveryLeafV1(Guid ReceiptId, Guid OrderId, string Site, string Supplier,
    DateTimeOffset OccurredAt, GoodsReceiptLeafV1 Part, GoodsReceiptLineScopeV1 Scope, GoodsReceiptLineAmountsV1 Amount,
    string ScopeTag, Guid StockOperation);

public sealed record GoodsReceiptDiscoveryPageV1(GoodsReceiptDiscoveryLeafV1[] Items, string? NextCursor);

internal sealed record GoodsReceiptFrozenV1(Guid Id, Guid ArrivalId, Guid PoId, Guid PoRevisionId, Guid Environment,
    string Supplier, string Site, DateTimeOffset OccurredAt, string IntentHash, GoodsReceiptLeafV1[] Parts);
internal sealed record GoodsReceiptPolicyLeafV1(Guid Part, QualityPolicySourceCutV1 Population,
    QualityEffectMappingV1 Mapping, PurchaseQualityBasisV1 Commercial);
internal sealed record GoodsReceiptStockOriginalV1(FulfilmentRefV1 Evidence, Guid Tenant, Guid Environment, string Mode,
    IDbContextTransaction Transaction, string PurchasingSite, Guid PhysicalSite, ReturnStockUseV1 Use,
    ReturnStockScopeV1 Scope, ReturnStockPoolVersionV1[] Pools,
    GoodsReceiptStockLeafV1[] Lines);
internal sealed record GoodsReceiptStockLeafV1(Guid Part, ReturnStockReceiptLineV1 Line, StockPostingLineAuthorityV1 Authority,
    string BaseQuantity, StockPostingConversionV1? Conversion);

internal sealed record GoodsReceiptArrivalOriginalV1(Guid Tenant, Guid Environment, string Mode,
    IDbContextTransaction Transaction, GoodsReceiptArrivalV1 Arrival);
internal sealed record GoodsReceiptVoidOriginalV1(Guid Tenant, Guid Environment, string Mode, IDbContextTransaction Transaction,
    Guid Receipt, long BaseScope, Guid StockOperation, FulfilmentRefV1 Correction, GoodsReceiptLineScopeV1[] Scope);

// 到货签发、质量与库存完整清单、更正依据由专业 Owner 在调用方原生事务内证明。
// HTTP 只提交原件定位，禁止用请求正文代替专业签发。
internal interface IGoodsReceiptProfessionalSourceV1
{
    Task<GoodsReceiptArrivalOriginalV1?> HoldArrivalAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct);

    Task<bool> CanReadArrivalAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct);

    Task<bool> CanReadReceiptEvidenceAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct);

    Task<GoodsReceiptStockOriginalV1?> HoldStockAsync(CP6Context db, OperationsAccessV1 reader,
        GoodsReceiptFrozenV1 receipt, FulfilmentRefV1 reference, CancellationToken ct);

    Task<GoodsReceiptPolicyLeafV1?> HoldQualitySourceAsync(CP6Context db, Guid actor,
        GoodsReceiptFrozenV1 receipt, GoodsReceiptLeafV1 leaf, CancellationToken ct);

    Task<GoodsReceiptVoidOriginalV1?> HoldVoidAsync(CP6Context db, Guid actor, FulfilmentRefV1 reference, CancellationToken ct);
}

internal static class GoodsReceiptWireV1
{
    internal const string Producer = "PUR_GR";
    internal const string SourceKind = "PURCHASE_RECEIPT";

    internal static ReturnStockWireSourceV1 Source(Guid receipt, Guid? part) => part is { } id
        ? new(Producer, SourceKind, receipt.ToString("D"), id.ToString("D"), $"GR/{receipt:D}/LINE/{id:D}", "1")
        : new(Producer, SourceKind, receipt.ToString("D"), "BATCH", $"GR/{receipt:D}/RECEIVE", "1");

    internal static Guid StableId<T>(T identity) => new(Convert.FromHexString(Hash(identity)).AsSpan(0, 16));

    internal static FulfilmentRefV1 Original(Guid id, string version, object original) =>
        new(Producer, id.ToString("D"), version, Hash(original));

    internal static FulfilmentRefV1 CanonicalReference(FulfilmentRefV1 reference) =>
        Guid.TryParse(reference.Id, out var id) ? reference with { Id = id.ToString("D") } : reference;

    internal static FulfilmentRangeV1 Range(decimal from, decimal to) => new(Fixed(from), Fixed(to));

    internal static string Tag(GoodsReceiptViewV1 value) => $"\"GR1:{value.Id:D}:{value.ScopeVersion}:{Hash(new
    {
        value.IntentHash, value.Scope, value.Amounts, value.Grant, value.StockOperation
    })}\"";
}

internal sealed class GoodsReceiptRequestIdV1 : JsonConverter<Guid>
{
    public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        if (!Guid.TryParseExact(value, "D", out var id) || id == Guid.Empty || value != id.ToString("D"))
            throw new JsonException("采购收货命令须使用小写 D 形 UUID。");
        return id;
    }

    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
