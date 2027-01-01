using System.Text.Json.Serialization;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftEvidenceV1(string Owner, string ContractId, string ContractVersion,
    string EvidenceId, string EvidenceVersion, string ContentDigest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftCreateV1(string SourceKind, string SourceIntentKey, SalesDraftEvidenceV1[] SourceEvidence,
    SalesDraftEvidenceV1? ReferenceOrder, string SalesOrganization, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftQuantityV1(string Value, SalesDraftEvidenceV1 Uom);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftDiscountV1(SalesDraftEvidenceV1 Policy, string Kind, string? Value, int Sequence, string? Currency);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftPriceV1(SalesDraftEvidenceV1 PriceUom, string PriceBasisQty, string UnitPrice,
    SalesDraftEvidenceV1 Currency, SalesDraftDiscountV1[] Discounts, SalesDraftEvidenceV1? TaxTreatment,
    SalesDraftEvidenceV1? RoundingPolicy, string? ZeroPriceReason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftDateV1(string Kind, DateOnly? Date, string? InstantUtc,
    string Node, string TimeZone, SalesDraftEvidenceV1 Calendar);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftTechnicalV1(SalesDraftEvidenceV1 Item, SalesDraftEvidenceV1? Revision,
    SalesDraftEvidenceV1? Baseline, SalesDraftEvidenceV1? Configuration, SalesDraftConditionV1[] Applicability);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftSupplyV1(SalesDraftQuantityV1 TransactionQuantity, SalesDraftQuantityV1 StandardQuantity,
    SalesDraftEvidenceV1? Conversion, string Site, SalesDraftDateV1 RequiredDate,
    SalesDraftTechnicalV1 Technical, string SupplyMode, SalesDraftEvidenceV1[] PurposeEvidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftLineV1(Guid? OrderLineId, int DisplaySequence, string LineKind, SalesDraftEvidenceV1? Item,
    SalesDraftQuantityV1? Quantity, SalesDraftPriceV1? PriceTerms, SalesDraftEvidenceV1? SourceLine);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftScheduleV1(Guid? ScheduleId, Guid OrderLineId, SalesDraftQuantityV1 Quantity,
    SalesDraftDateV1? RequiredDate, SalesDraftDateV1? PromisedDate, SalesDraftSupplyV1? SupplyTarget);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftSaveV1
{
    public string EditingVersion { get; init; } = "";
    public SalesDraftEvidenceV1? SoldTo { get; init; }
    public SalesDraftEvidenceV1? BillTo { get; init; }
    public SalesDraftEvidenceV1? Payer { get; init; }
    public SalesDraftEvidenceV1? Currency { get; init; }
    public SalesDraftEvidenceV1? PaymentTerms { get; init; }
    public SalesDraftEvidenceV1? DeliveryTerms { get; init; }
    public SalesDraftEvidenceV1? ShipTo { get; init; }
    public string? ResponsibleActor { get; init; }
    public string? CustomerOrderReference { get; init; }
    public SalesDraftEvidenceV1[]? SupplementalSourceEvidence { get; init; }
    public SalesDraftLineV1[] Lines { get; init; } = [];
    public SalesDraftScheduleV1[] Schedules { get; init; } = [];
    public string? Notes { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftConditionV1(string ConditionId, string OwnerContract, SalesDraftEvidenceV1? Policy,
    string Requiredness, string EvidenceState, SalesDraftEvidenceV1? Evidence, string RequiredBefore, string[] BlockedActions);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftLocatorV1(string Operation, string CommandKey);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftReceiptQueryV1(string Kind, SalesDraftLocatorV1 Locator);

public sealed record SalesDraftReceiptV1(SalesDraftLocatorV1 Locator, Guid ReceiptId, string Outcome, string Scope,
    Guid TargetId, string TargetVersion, DateTime CompletedAt, bool CanOpen, bool Replayed,
    bool NoEffectProven, SalesDraftEvidenceV1? FinalityEvidence);

public sealed record SalesDraftViewV1(Guid OrderId, string OrderNumber, string Lifecycle, string Etag,
    string? EditingVersion, string? EffectiveVersion, SalesDraftSaveV1? Draft, SalesDraftSaveV1? Effective,
    string SalesOrganization, string SourceKind, SalesDraftConditionV1[] MissingConditions, DateTimeOffset AsOf,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteSalesLineV1[]? QuoteLines = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftReasonV1(string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftDetailQueryV1(string OrderVersion, Guid? OrderLineId, Guid? ScheduleId, string[] Fields);

public sealed record SalesDraftDetailScopeV1(Guid OrderId, string OrderVersion, Guid? OrderLineId, Guid? ScheduleId);
public sealed record SalesDraftDetailV1(SalesDraftDetailScopeV1 Order, IReadOnlyDictionary<string, object> Fields,
    string[] RedactedFields, object[] Watermarks, DateTime AsOf);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesDraftImportConfirmV1(Guid PreviewId, string OriginalDigest);

public sealed record SalesDraftImportErrorV1(int Row, string? RowKey, string Field, string Code);
public sealed record SalesDraftImportTotalV1(SalesDraftEvidenceV1 Reference, string ExactValue);
public sealed record SalesDraftImportPreviewV1(Guid PreviewId, Guid OrderId, string EditingVersion, string OriginalDigest,
    int RowCount, SalesDraftImportErrorV1[] Errors, SalesDraftImportTotalV1[] QuantityTotals,
    DateTimeOffset ExpiresAt);
