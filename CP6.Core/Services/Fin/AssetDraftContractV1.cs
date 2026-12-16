using System.Text.Json.Serialization;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssetCategoryDraftV1
{
    public FinanceScopeV1? Scope { get; init; }
    public Guid? Id { get; init; }
    public Guid? ParentId { get; init; }
    public string? ExpectedHead { get; init; }
    public int? Method { get; init; }
    public int? LifeMonths { get; init; }
    public string? SalvageRate { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssetRecognitionDraftV1(string? Kind, string? Locator);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssetOpeningDraftV1(DateOnly? AsOf, string? Accumulated, int? FulfilledPeriods, string? LastPeriod,
    string? BookLocator, string? ReviewLocator, string? FulfillmentLocator, string? AccumulatedWorkload = null,
    string? WorkloadLocator = null, string? LegacyVoucherNo = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssetCardDraftV1
{
    public FinanceScopeV1? Scope { get; init; }
    public Guid? Id { get; init; }
    public Guid CategoryId { get; init; }
    public string? AssetNo { get; init; }
    public string? ExpectedHead { get; init; }
    public string ChangeKind { get; init; } = "FINANCIAL";
    public string? Location { get; init; }
    public string? Custodian { get; init; }
    public string? Remarks { get; init; }
    public string? Registration { get; init; }
    public DateOnly? AcquisitionDate { get; init; }
    public string? OriginalValue { get; init; }
    public string? Currency { get; init; }
    public string? MethodMode { get; init; }
    public int? Method { get; init; }
    public string? LifeMode { get; init; }
    public int? LifeMonths { get; init; }
    public string? SalvageMode { get; init; }
    public string? SalvageRate { get; init; }
    public string? SalvageAmount { get; init; }
    public string? TotalWorkload { get; init; }
    public string? WorkloadUnit { get; init; }
    public Guid? ExpenseAccountId { get; init; }
    public string? ExpenseMode { get; init; }
    public Guid? MachineId { get; init; }
    public Guid? CostCenterId { get; init; }
    public DateOnly? EffectiveDate { get; init; }
    public Guid? CalendarId { get; init; }
    public Guid? StartPolicyId { get; init; }
    public AssetRecognitionDraftV1? Recognition { get; init; }
    public AssetOpeningDraftV1? Opening { get; init; }
}

// 只返回候选值和缺件。没有复核决定、使用回执、起折期或可执行状态。
public sealed record AssetDraftResultV1(int Code, string[] Issues, string? CurrentHead = null,
    int? Method = null, int? LifeMonths = null, string? SalvageRate = null, string? SalvageAmount = null,
    string? History = null, Guid? ObservedCenterId = null)
{
    public bool IsExecutionPermit => false;
    public bool CanPublish => false;
    public bool CanActivate => false;
}
