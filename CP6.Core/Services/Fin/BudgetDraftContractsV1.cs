using System.Text.Json.Serialization;
using CP6.Core.Services.Pub;

namespace CP6.Core.Services.Fin;

public sealed record BudgetLedgerV1(Guid Id, string LegalEntityKey, string LedgerKey, string Currency, DateOnly BusinessDate);
public sealed record BudgetCalendarPeriodV1(Guid Id, int Number, DateOnly Start, DateOnly End);
public sealed record BudgetCalendarV1(Guid CalendarId, int FiscalYear, string Currency, string Digest, BudgetCalendarPeriodV1[] Periods);
public sealed record BudgetRootV1(Guid Id, Guid CalendarId, int FiscalYear, string Name, string Currency);
public sealed record BudgetDraftVersionV1(Guid Id, Guid RootId, int VersionNo, long Revision, string Rv, string Name, string State);
public sealed record BudgetVersionDetailV1(BudgetDraftVersionV1 Version, BudgetCalendarV1 Calendar, BudgetDraftLineV1[] Lines);
public sealed record BudgetMasterChoiceV1(string Code, string Name, FinancialSourceRefV1 Reference);
public sealed record BudgetMasterChoicesV1(BudgetMasterChoiceV1[] Accounts, BudgetMasterChoiceV1[] Centers, string Heads);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetRootCommandV1(Guid CommandId, string Name, Guid CalendarId, int FiscalYear, string ExpectedCalendarDigest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetCreateVersionV1(Guid CommandId, string Name, BudgetVersionStampV1? ApprovedSource = null, Guid? MappingId = null,
    string? DefaultControlMode = null, string? DefaultControlBasis = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetLineCommandV1(Guid CommandId, string ExpectedRv, BudgetLineInputV1 Line);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetLineInputV1(FinancialSourceRefV1 Account, BudgetDimensionV1 Center, BudgetDimensionV1 CostObject,
    BudgetSpreadInputV1 SpreadInput, string? Memo = null, string? ControlMode = null, string? ControlBasis = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetDimensionV1(string Kind, FinancialSourceRefV1? Reference = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetVersionCommandV1(Guid CommandId, string ExpectedRv, string? Name = null,
    string? DefaultControlMode = null, string? DefaultControlBasis = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetImportPreviewRequestV1(FileContentRefV1 File, string Mode, string ExpectedRv);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetImportConfirmV1(Guid CommandId, Guid PreviewId, string ExpectedRv);

public sealed record BudgetCommandResultV1(Guid CommandId, string Route, Guid RootId, Guid? VersionId, long? Revision,
    Guid? PreviewId, int Inserted = 0, int Updated = 0, int Unchanged = 0, string Outcome = "COMMITTED",
    string? Rv = null, string? PreviousRv = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? SubmissionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DecisionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ReceiptId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? AppliedAt = null);
public sealed record BudgetImportRowV1(int RowNumber, string Action, string? Issue, BudgetDraftLineV1? Before, BudgetDraftLineV1? After);
public sealed record BudgetImportPreviewV1(Guid PreviewId, Guid VersionId, string ExpectedRv,
    DateTimeOffset ExpiresAt, bool Ready, BudgetImportRowV1[] Rows, string TotalBefore, string TotalAfter);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetActualRequestV1(Guid CalendarId, int FiscalYear, FinancialSourceRefV1 Policy,
    FinancialSourceRefV1? ExactCut = null);
public sealed record BudgetActualSelectionV1(FinanceScopeV1 Scope, Guid ActorId, BudgetCalendarV1 Calendar,
    FinancialSourceRefV1 Policy, FinancialSourceRefV1? ExactCut);
public sealed record BudgetActualBucketV1(Guid Id, BudgetBucketV1 Source, string CenterKind, string CostObjectKind,
    BudgetPeriodValueV1[] Amounts, FinancialSourceRefV1[] Lineage);
public sealed record BudgetActualEvidenceV1(FinanceScopeV1 Scope, string CalendarDigest, string Currency,
    FinancialSourceRefV1 Policy, FinancialSourceRefV1 Cut, FinancialSourceRefV1 FactManifest,
    FinancialSourceRefV1 MasterClassification, bool Complete, BudgetActualBucketV1[] Buckets);
public sealed record BudgetActualSnapshotV1(Guid Id, BudgetCalendarV1 Calendar, BudgetActualEvidenceV1 Evidence, string Total);

/// <summary>GL Owner 的完整、已提交同 Cut 原件。为历史或当前签发 Cut 时均须验证能够完整读到该集合。</summary>
public interface IBudgetActualSourceOwnerV1
{
    Task<BudgetActualEvidenceV1?> ReadCommittedAsync(BudgetActualSelectionV1 selection, CancellationToken ct);
    Task<bool> CanReadOriginalAsync(BudgetActualSelectionV1 selection, BudgetActualEvidenceV1 original, CancellationToken ct);
}

/// <summary>辨认准确业务对象原件及账套范围。不存在受信来源时，精确对象不能退化为 ALL。</summary>
public interface IBudgetCostObjectOwnerV1
{
    string Owner { get; }
    Task<FinancialSourceRefV1?> ResolveAsync(FinanceScopeV1 scope, Guid actor, string type, string code, DateOnly date, CancellationToken ct);
    Task<bool> CanUseAsync(FinanceScopeV1 scope, Guid actor, FinancialSourceRefV1 reference, DateOnly date, CancellationToken ct);
    Task<bool> CanReadAsync(FinanceScopeV1 scope, Guid actor, FinancialSourceRefV1 reference, CancellationToken ct);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetPeriodMappingV1(Guid SourcePeriodId, Guid TargetPeriodId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetActualDimensionMappingV1(Guid SourceBucketId, FinancialSourceRefV1 Account,
    BudgetDimensionV1 Center, BudgetDimensionV1 CostObject);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetMappingRequestV1(Guid SnapshotId, BudgetPeriodMappingV1[] Periods, BudgetActualDimensionMappingV1[] Dimensions);
public sealed record BudgetMappingPreviewV1(Guid Id, Guid RootId, Guid SnapshotId, DateTimeOffset ExpiresAt,
    string TotalBefore, string TotalAfter, BudgetDraftLineV1[] Lines);
