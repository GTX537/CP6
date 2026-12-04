using System.Text.Json.Serialization;
using CP6.Core.Services.Plm;
using CP6.Entity.DTOs;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SheetPriceBatchRequestV1(Guid PreviewId, string PreviewDigest, string[] SelectedRowIds,
    string SelectionDigest, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SheetPriceQueryRequestV1(string LegalEntityKey, string BaseCd, SheetPriceImportDiv ImportDiv,
    DateOnly BasisDate, Guid? CustomerBpId, string? CustomerCd, string? SalesStaffCd, int Page = 1, int PageSize = 50,
    string Sort = "COMPOSITION", string Direction = "ASC");

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SheetPriceControlRequestV1(string ExpectedControlRevision, string Action, string Reason,
    SheetPriceProfileRefV1 PolicyRef);

public sealed record SheetPriceVersionRefV1(Guid PriceId, string VersionNo, string ContentDigest);
public sealed record SheetPriceExpectedHeadV1(SheetPriceVersionRefV1 Source, string ControlRevision, string UnitPrice);
public sealed record SheetPriceBatchRowResultV1(string RowKey, string Outcome, SheetPriceVersionRefV1? Version);
public sealed record SheetPriceReceiptV1(Guid CommandKey, Guid? PreviewId, string? PreviewDigest, string? SelectionDigest,
    string State, string? ErrorCode, SheetPriceScopeV1 Scope, SheetPriceBatchRowResultV1[] Rows,
    SheetPriceControlV1? Control, DateTimeOffset DecidedAt, string ReceiptDigest);

public sealed record SheetPriceVersionV1(SheetPriceVersionRefV1 Reference, DateOnly BusinessRevisionDate,
    SheetPriceKeyV1 FullKey, BusinessPartnerIdentityRefV1 Customer, string SalesStaffCd, string UnitPrice,
    SheetPriceResolvedRowV1 Applicability, SheetPriceProfileSnapshotV1 Profile, SheetPriceSourceV1[] SourceMasterRefs,
    SheetPriceFileSourceV1? File, string? ManualReason, SheetPriceLegacyHeadV1? LegacyHead,
    string? SupersedesVersion, Guid CreatedBy, DateTimeOffset CreatedAt);

public sealed record SheetPriceControlV1(Guid PriceId, string ControlRevision, string State,
    DateOnly? BusinessRevisionDate, string? SelectedVersion, SheetPriceProfileRefV1 PolicyRef,
    string Reason, Guid Actor, DateTimeOffset RecordedAt);

public sealed record SheetPriceVersionReadV1(SheetPriceVersionV1 Version, SheetPriceControlV1? CurrentControl,
    string CorrelationId, DateTimeOffset AsOf);
public sealed record SheetPriceQueryItemV1(Guid PriceId, string State, SheetPriceVersionReadV1? Price);
public sealed record SheetPriceLegacyReadV1(SheetPriceKeyV1 FullKey, DateTime RawRevisionDate, string? SalesStaffCd,
    string UnitPrice, string State = "LEGACY_UNPROVEN");
public sealed record SheetPriceQueryResultV1(SheetPriceQueryItemV1[] Items, int Total, SheetPriceLegacyReadV1[] LegacyItems,
    int LegacyTotal, string CorrelationId, DateTimeOffset AsOf);

internal sealed record SheetPriceIdentityKeyV1(SheetPriceKeyV1 Composition, Guid CustomerBpId,
    EngineeringSourceRefV1? ProductReference, string ProductMode)
{
    internal static SheetPriceIdentityKeyV1 Of(SheetPricePreviewRowV1 row, SheetPriceProfileSnapshotV1 profile) =>
        new(row.FullKey! with { RevisionDate = default }, row.CustomerReference!.Id, row.ProductReference, profile.ProductPolicy.Mode);
}
