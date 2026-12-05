using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.ErpIntegration;

namespace CP6.Core.Services.Erp;

public sealed record EstimatePriceSourceRefV2(string Owner, string Id, string Version, string Digest, string Purpose);
public sealed record EstimatePriceEvidenceRefV2(string Owner, string Id, string Digest);
public sealed record EstimatePriceBindingRefV2(Guid BindingId, string Digest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimatePaperCompositionV2(string SheetFlute, string PaperCdF, string PrintCdF, string EmbossCdF,
    string PaperCdC, string PrintCdC, string EmbossCdC, string PaperCdB, string PrintCdB, string EmbossCdB);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateMaterialCoverageV2(string Profile, string? PrimaryModel, string? PaperRole, string Coverage);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimatePriceMaterialIdentityV2(string Kind, EstimatePriceBindingRefV2? MaterialBinding,
    string DisplayName, string? Specification, string? DeclaredReason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimatePricePositionV2(string Kind, Guid? ProcessId, EstimatePriceBindingRefV2? UsageBinding,
    string? OccurrenceId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimatePriceMaterialSelectorV2(Guid MaterialId, EstimatePriceMaterialIdentityV2 Identity,
    EstimatePriceBindingRefV2? UsageBinding, EstimatePricePositionV2? Position);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimatePriceLookupCriteriaV2(string? Text, string? SourceOwner, string? SourceKey, string ProductType,
    DateOnly BasisDate, string? OutputUnit, string? Currency, string? MeasureUnit, Guid? CustomerBpId,
    string? ProductKey, EstimatePriceSourceRefV2? ProductReference, string[] Quantities, string SchemaVersion,
    string? Profile, EstimatePriceMaterialSelectorV2? Material, EstimateMaterialCoverageV2? MaterialCoverage,
    EstimatePaperCompositionV2? PaperComposition);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimatePriceDependencyRolesV2(EstimatePriceBindingRefV2? Currency, EstimatePriceBindingRefV2? MeasureUnit,
    EstimatePriceBindingRefV2? OutputUnit, EstimatePriceBindingRefV2? Material, EstimatePriceBindingRefV2? Usage,
    EstimatePriceBindingRefV2? Engineering);

// Main 适配器保留 EST 原 selector 和角色引用，并用准确的 Owner 原件校验各角色。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimatePriceDependencyV2(EstimatePriceBindingRefV2 Binding, EstimatePriceSourceRefV2 Source);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimatePriceLookupV2(string LegalEntityKey, string BaseCd, Guid EstimateId,
    EstimatePriceLookupCriteriaV2 Criteria, EstimatePriceDependencyRolesV2 DependencyRoles, EstimatePriceDependencyV2[] Dependencies);

public sealed record EstimatePriceRateV2(string Amount, string Currency, string MeasureUnit, string SelectorDigest,
    DateOnly ValidFrom, DateOnly? ValidTo, string? ZeroReason);

public sealed record EstimatePaperCoverageEvidenceV2(string SchemaVersion, EstimatePriceSourceRefV2 PriceSource,
    EstimatePriceSourceRefV2 CoveragePolicy, EstimatePriceLookupCriteriaV2 Criteria, EstimatePriceDependencyRolesV2 DependencyRoles,
    string CoverageBasis, EstimatePriceEvidenceRefV2 Proof, DateTimeOffset ObservedAt);

public sealed record EstimatePriceMemberV2(string Role, EstimatePriceSourceRefV2 Source, string OwnerControlVersion,
    EstimatePriceEvidenceRefV2 Evidence);

public sealed record EstimatePaperPriceReadV2(EstimatePriceSourceRefV2 Source, EstimatePriceRateV2 Rate,
    SheetPriceVersionV1 Original, EstimatePaperCoverageEvidenceV2 PaperCoverageEvidence,
    EstimatePriceMemberV2[] SourceMembers, string LookupTicket);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateSheetPriceLineV2(Guid BindingId, EstimatePriceLookupV2 Lookup, EstimateMaterialCoverageV2 ExpectedMaterialCoverage,
    string LookupTicket, string UsageMode, string Usage, string UsageReason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateSheetPriceCalculateV2(Guid EstimateId, Guid[] ExpectedMaterialIds, EstimateSheetPriceLineV2[] Materials);

// 估算 Owner 保存的计价输入原件。查价和计算请求不能登记或变更原件。
internal sealed record EstimatePriceDraftCoverageV2(Guid EstimateId, string LegalEntityKey, string BaseCd,
    BusinessPartnerIdentityRefV1? Customer, EstimatePriceDraftMaterialV2[] Materials, string[] Quantities)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EstimateFullDraftV2? Full { get; init; }
}

internal sealed record EstimatePriceDraftMaterialV2(Guid MaterialId, EstimatePriceSourceRefV2 Source,
    EstimatePaperCompositionV2 Composition);

public sealed record EstimatePriceGuardReceiptV2(EstimatePriceBindingRefV2 Binding, EstimatePriceSourceRefV2 Source,
    string Operation, string BusinessIntentDigest, string OwnerControlVersion, string CurrentState,
    EstimatePriceEvidenceRefV2 Proof, bool HeldUntilTransactionEnd);

public sealed record EstimateSheetPriceAdoptionV2(Guid BindingId, Guid MaterialId, EstimatePaperPriceReadV2 Price,
    EstimatePriceGuardReceiptV2[] Guards);
public sealed record EstimateSheetPriceTierV2(string Quantity, string TotalCost, EstimateSheetPriceTierLineV2[] Materials);
public sealed record EstimateSheetPriceTierLineV2(Guid MaterialId, string UsageQuantity, string LineCost);
public sealed record EstimateSheetPriceRunV2(Guid CommandKey, Guid EstimateId, string BusinessIntentDigest,
    EstimateSheetPriceAdoptionV2[] Materials, EstimateSheetPriceTierV2[] Tiers, DateTimeOffset DecidedAt);

// 此原件由价格 Owner 登记。数据库不依据旧价表自动生成覆盖资格。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimatePaperCoveragePolicyV2(Guid Id, string Revision, string State, SheetPriceScopeV1 Scope,
    SheetPriceVersionRefV1 Price, EstimatePriceSourceRefV2 Material, EstimatePaperCompositionV2 Composition,
    EstimatePriceSourceRefV2 Currency, EstimatePriceSourceRefV2 MeasureUnit, EstimatePriceSourceRefV2 OutputUnit,
    DateOnly ValidFrom, DateOnly? ValidTo, string CoverageBasis, string Reason);

public static class EstimateSheetPriceRequestV2
{
    private static readonly JsonSerializerOptions Wire = new(CommercialCanonicalV1.Json)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        Converters = { new EstimateIdConverter() }
    };

    private sealed class EstimateIdConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out var id) &&
                reader.ValueTextEquals(id.ToString("D"))) return id;
            throw new JsonException();
        }

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    public static T Read<T>(JsonElement body) where T : class
    {
        try { return body.Deserialize<T>(Wire) ?? throw new JsonException(); }
        catch (JsonException) { throw new OrderPriceCorrectionException("EST_PRICE_REQUEST_INVALID", 400); }
    }
}
