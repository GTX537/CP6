using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pub;
using CP6.Entity.DTOs;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SheetPriceContextRequestV1(string LegalEntityKey, string BaseCd, DateOnly BaseDate,
    SheetPriceImportDiv ImportDiv, string FormatVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SheetPriceProfileRefV1(string ProfileId, string Revision, string Digest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SheetPriceRowSupplementV1(string RowKey, EngineeringSourceRefV1? ProductReference, string? ZeroReason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SheetPriceMetadataSelectionV1(string ContextId, string ContextDigest, SheetPriceProfileRefV1 ProfileRef,
    SheetPriceRowSupplementV1[] RowSupplements);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SheetPriceManualRowV1(Guid RowId, string SalesStaffCd, string CustomerCd, string SheetFlute,
    string PaperCdF, string PrintCdF, string EmbossCdF, string PaperCdC, string PrintCdC, string EmbossCdC,
    string PaperCdB, string PrintCdB, string EmbossCdB, string UnitPrice)
{
    internal string[] Cells() => [SalesStaffCd, CustomerCd, SheetFlute, PaperCdF, PrintCdF, EmbossCdF,
        PaperCdC, PrintCdC, EmbossCdC, PaperCdB, PrintCdB, EmbossCdB, UnitPrice];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SheetPriceManualRequestV1(string LegalEntityKey, string BaseCd, DateOnly BaseDate,
    SheetPriceImportDiv ImportDiv, string FormatVersion, string ManualReason, SheetPriceMetadataSelectionV1 MetadataSelection,
    SheetPriceManualRowV1[] Rows)
{
    internal SheetPriceContextRequestV1 Context() => new(LegalEntityKey, BaseCd, BaseDate, ImportDiv, FormatVersion);
}

public sealed record SheetPriceScopeV1(Guid TenantId, string LegalEntityKey, string BaseCd, SheetPriceImportDiv ImportDiv);
public sealed record SheetPriceSourceRefV1(string Owner, string Id, string Version, string Digest);
public sealed record SheetPriceSourceV1(string Owner, string Id, string Version, string Digest, string OriginalJson);
public sealed record SheetPriceIssueV1(string Path, string Code, string? RowKey = null, int? SourceLine = null);
public sealed record SheetPriceCurrencyV1(string Code, CurrencyPolicyRefV1 CurrencySourceRef, CurrencyPolicyRefV1 PolicySourceRef,
    string CurrencyOriginalJson, string PolicyOriginalJson);
public sealed record SheetPriceMeasureV1(string UnitKey, UomProfileRefV1 UnitSourceRef, string Dimension, int QuantityScale,
    string OriginalJson);
public sealed record SheetPriceOutputPolicyV1(string Mode, UomProfileRefV1? UnitSourceRef, string? Reason,
    SheetPriceSourceRefV1? PolicySourceRef = null, string? UnitKey = null);
public sealed record SheetPriceProductChoiceV1(EngineeringSourceRefV1 Reference, string ProductCode,
    CommercialMaterialKeyV1 MaterialKey, string UnitBindingVersion);
public sealed record SheetPriceProductPolicyV1(string Mode, SheetPriceProductChoiceV1[] AllowedProducts, string? Reason,
    SheetPriceSourceRefV1 PolicySourceRef);
public sealed record SheetPriceQuantityIntervalV1(string MinInclusive, string? MaxExclusive);
public sealed record SheetPriceQuantityPolicyV1(string Mode, UomProfileRefV1 OutputQuantityUnitRef,
    SheetPriceQuantityIntervalV1[] Intervals, string Reason, SheetPriceSourceRefV1? PolicySourceRef = null, string? OutputQuantityUnitKey = null);
public sealed record SheetPriceWindowPolicyV1(string FromRule, string ToRule, DateOnly? FixedEnd, SheetPriceSourceRefV1? PolicySourceRef = null);
public sealed record SheetPriceZeroPolicyV1([property: JsonRequired] bool AllowZero, SheetPriceSourceRefV1? PolicySourceRef = null);

public sealed record SheetPriceProfileSnapshotV1(SheetPriceProfileRefV1 ProfileRef, string RawOwnerBody,
    string RawOwnerDigest, string ProfileControlRevision, SheetPriceScopeV1 Scope, string[] AllowedFormatVersions,
    DateOnly ApplicableFrom, DateOnly? ApplicableTo, SheetPriceCurrencyV1 Currency, SheetPriceMeasureV1 MeasureUnit,
    SheetPriceOutputPolicyV1 OutputUnitPolicy, SheetPriceProductPolicyV1 ProductPolicy, SheetPriceQuantityPolicyV1 QuantityPolicy,
    SheetPriceWindowPolicyV1 WindowPolicy, SheetPriceZeroPolicyV1 ZeroPolicy, SheetPriceSourceV1[] DependencyHeadVector);

public sealed record SheetPriceMetadataReadV1(string ContextId, string ContextDigest, SheetPriceScopeV1 Scope, DateOnly BaseDate,
    string FormatVersion, string ActorPolicyRef, DateTimeOffset ExpiresAt, SheetPriceProfileSnapshotV1[] Profiles, string Knowledge,
    SheetPriceIssueV1[] Issues, DateTimeOffset AsOf);

public sealed record SheetPriceKeyV1(SheetPriceScopeV1 Scope, DateOnly RevisionDate, string CustomerCd, string SheetFlute,
    string PaperCdF, string PrintCdF, string EmbossCdF, string PaperCdC, string PrintCdC, string EmbossCdC,
    string PaperCdB, string PrintCdB, string EmbossCdB);
public sealed record SheetPriceLegacyHeadV1(Guid Id, string NativeRowVersion, string UnitPrice);
public sealed record SheetPricePreviewRowV1(string RowKey, int? SourceLine, string?[] RawValues, SheetPriceKeyV1? FullKey,
    string? UnitPrice, EngineeringSourceRefV1? ProductReference, string? ZeroReason, BusinessPartnerIdentityRefV1? CustomerReference,
    string Classification, SheetPriceLegacyHeadV1? ExpectedPriceHead, string MetadataComparison, SheetPriceIssueV1[] Issues,
    SheetPriceExpectedHeadV1? ExpectedPublishedHead = null, string? ExpectedControlRevision = null);
public sealed record SheetPriceFileSourceV1(FileContentRefV1 Reference, string FileName, string StateVersion, string SheetName, string ParserVersion);

public sealed record SheetPricePreviewMetadataV1(string ContextId, string ContextDigest, SheetPriceScopeV1 Scope, DateOnly BaseDate,
    string FormatVersion, string ActorPolicyRef, DateTimeOffset ExpiresAt, SheetPriceProfileRefV1[] ProfileRefs);
public sealed record SheetPriceResolvedRowV1(string RowKey, string Currency, CurrencyPolicyRefV1 CurrencySourceRef,
    CurrencyPolicyRefV1 CurrencyPolicyRef, UomProfileRefV1 MeasureUnitSourceRef, SheetPriceSourceRefV1 OutputUnitPolicyRef,
    SheetPriceSourceRefV1 ProductPolicyRef, EngineeringSourceRefV1? ProductReference, SheetPriceSourceRefV1 QuantityPolicyRef,
    DateOnly ValidFrom, DateOnly? ValidTo, SheetPriceSourceRefV1 WindowPolicyRef, SheetPriceSourceRefV1 ZeroPolicyRef, string? ZeroReason);
public sealed record SheetPriceSupplementSnapshotV1(SheetPricePreviewMetadataV1 MetadataContext, SheetPriceProfileSnapshotV1? ProfileSnapshot,
    string? ProfileControlRevision, SheetPriceSourceV1[] DependencyHeadVector, SheetPriceResolvedRowV1[] ResolvedRows);

public sealed record SheetPricePreviewReadV1(Guid PreviewId, string PreviewDigest, SheetPriceScopeV1 Scope, DateOnly BaseDate,
    string FormatVersion, string Status, SheetPriceSupplementSnapshotV1 SupplementSnapshot,
    SheetPriceFileSourceV1? File, string? ManualReason, SheetPricePreviewRowV1[] Rows, SheetPriceIssueV1[] Issues,
    DateTimeOffset ExpiresAt, DateTimeOffset AsOf);
