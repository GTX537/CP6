using System.Text.Json.Serialization;
using CP6.Core.Services.Oa;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssetClassInputV1(Guid? ParentId, int Method, int LifeMonths, string SalvageRate,
    Guid AssetAccount, Guid AccumulatedAccount, Guid ExpenseAccount, Guid PolicyId, DateOnly EffectiveDate);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssetInputV1(string Code, string Name, AssetClassInputV1? Category, AssetCardDraftV1? Card);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssetCommandV1(Guid CommandId, FinanceScopeV1 Scope, Guid Id, string ExpectedHead,
    string Reason, AssetInputV1? Draft = null, string? Preview = null, Guid? SubmissionId = null,
    Guid? DecisionId = null, AssetMetadataV1? Metadata = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssetMetadataV1(string? Location, string? Custodian, string? Remarks);

public sealed record AssetResultV1(Guid CommandId, string OriginalRouteKey, Guid Id, string Revision, string Rv,
    string State, string? TreeRevision, AssetCommandV1 Intent, Guid? SubmissionId, Guid? DecisionId,
    Guid? ReceiptId, Guid? ActivationId, AssetBasisV1? Basis, FinancialSourceRefV1[] MasterUseReceipts);

public sealed record AssetItemV1(Guid Id, string Revision, string Rv, string State, AssetInputV1 Draft,
    Guid? SubmissionId, Guid? DecisionId, string? Decision, string? Application, Guid? ReceiptId,
    AssetBasisV1? Basis, Guid MakerId);

public sealed record AssetMasterV1(FinancialSourceRefV1 Version, long ControlRevision, long TimelineRevision,
    Guid ReleaseId, string ChainDigest);

public sealed record AssetBasisV1(FinanceScopeV1 Scope, Guid RootId, string Code, string Name,
    AssetClassInputV1 Category, AssetCardDraftV1? Card, string? CategoryRevision, string? TreeRevision,
    AssetMasterV1[] Accounts, AssetMasterV1? Center, FinancialSourceRefV1? Machine,
    FinancialSourceRefV1[] Sources, ApprovalPolicyV2 Policy, Guid Writer, string? CalendarHead,
    Guid? StartPeriod, int Method, int LifeMonths, string? Original, string? Residual, string? Accumulated,
    string? Net, Guid? LastPeriod, string? ResidualRate, DateTimeOffset ExpiresAt, string BindingHead);

// 只接收可信原 Owner 的已提交原件。资产命令只能提交定位符，不能提交本记录或授权结论。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AssetSourceOriginalV1(FinanceScopeV1 Scope, Guid CardId, string AssetNo,
    string Kind, string Locator, string Version, Guid PolicyId, Guid CategoryId, string Currency,
    string Original, string Residual, DateOnly AcquisitionDate, Guid CalendarId, Guid StartPeriod,
    AssetOpeningDraftV1? Opening, FinancialSourceRefV1? OriginalUse, Guid? ReviewerId, int Method, int LifeMonths,
    string? TotalWorkload, string? WorkloadUnit, Guid? MachineId, Guid? CostCenterId);
