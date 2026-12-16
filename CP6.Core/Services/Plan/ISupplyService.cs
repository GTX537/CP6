namespace CP6.Core.Services.Plan;

/// <summary>供给分解（各源明细，供净需求 Plan_NetRequirement 钻取）。</summary>
public readonly record struct SupplyBreakdown(decimal OnHand, decimal InTransit, decimal InWip, decimal FirmPlanned)
{
    /// <summary>合计供给。</summary>
    public decimal Total => OnHand + InTransit + InWip + FirmPlanned;
}

/// <summary>
/// 准确切点提供者。仅旧 P1 兼容入口允许按物料取公司级汇总。
/// </summary>
public interface ISupplyService
{
    Task<SupplyPageV1> ReadMrpAsync(Guid cutId, int ordinal, CancellationToken ct = default);
    Task<SupplyPageV1> ReadAtpAsync(Guid cutId, int ordinal, CancellationToken ct = default);
    Task<SupplyReceiptV1> OriginalAsync(Guid operation, CancellationToken ct = default);

    /// <summary>取某品目截至日桶的供给分解。</summary>
    Task<SupplyBreakdown> GetSupplyBreakdownAsync(string itemCd, DateTime bucket);

    /// <summary>取某品目截至日桶的供给合计。</summary>
    Task<decimal> GetSupplyAsync(string itemCd, DateTime bucket);
}
