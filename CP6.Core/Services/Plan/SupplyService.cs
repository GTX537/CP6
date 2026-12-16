using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Mes;
using CP6.Entity.DomainModels.Plan;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Plan;

/// <inheritdoc/>
public partial class SupplyService : ISupplyService
{
    private readonly CP6Context _db;
    private readonly ItemPlanningPolicyOwnerV1? _policies;

    public SupplyService(CP6Context db, ItemPlanningPolicyOwnerV1? policies = null)
    {
        _db = db;
        _policies = policies;
    }

    public async Task<decimal> GetSupplyAsync(string itemCd, DateTime bucket)
        => (await GetSupplyBreakdownAsync(itemCd, bucket)).Total;

    public async Task<SupplyBreakdown> GetSupplyBreakdownAsync(string itemCd, DateTime bucket)
    {
        // P1 没有 Site、配置或切点。已登记物料不能回退到公司汇总，旧转换也不能凭单号推定后继。
        if (await _db.PlannedOrders.AsNoTracking().AnyAsync(p => p.ItemCd == itemCd && !p.IsDeleted
                && p.Status == (int)PlannedOrderStatus.Converted && p.RequiredDate <= bucket)
            || _db.Database.IsNpgsql() && await _db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM cp6_plan_supply_v1.pages
                WHERE tenant_id={_db.CurrentTenantId} AND item_cd COLLATE "cp6_ci_as_provider_v1"={itemCd}
                UNION ALL SELECT 1 FROM cp6_plan_supply_v1.cuts
                WHERE tenant_id={_db.CurrentTenantId} AND item_cd COLLATE "cp6_ci_as_provider_v1"={itemCd}
                """).AnyAsync())
            throw new InvalidOperationException("SUPPLY_UNKNOWN：缺少准确供给切点或转换后继，已保留上次运算结果。");

        // ① 现库存：公司级汇总可用量（剔除召回；P1 不细分仓库位 D7）
        var onHand = await _db.Stocks.AsNoTracking()
            .Where(s => s.ProductCd == itemCd && !s.IsDeleted && !s.RecallFlag)
            .SumAsync(s => s.AvailableQty);

        // ② 在途：未关闭入库预定（确定済/入庫中）的未到货量 = 予定 − 已入
        var inTransit = await (
            from d in _db.InboundOrderDetails.AsNoTracking()
            join h in _db.InboundOrders.AsNoTracking() on d.InboundNo equals h.InboundNo
            where d.ProductCd == itemCd && !d.IsDeleted && !h.IsDeleted
                  && (h.Status == 1 || h.Status == 2)        // 1=確定済 2=入庫中（部分入庫）
                  && d.ExpectedQty > d.ReceivedQty
            select (decimal?)(d.ExpectedQty - d.ReceivedQty)).SumAsync() ?? 0m;

        // ③ 在制：已下达且未完工/未取消工单的剩余产出 = 生产数 − 完成数
        var inWip = await _db.WorkOrders.AsNoTracking()
            .Where(w => w.ProductCd == itemCd && !w.IsDeleted
                        && (w.Status == WorkOrderStatus.Confirmed
                            || w.Status == WorkOrderStatus.Issued
                            || w.Status == WorkOrderStatus.InProgress
                            || w.Status == WorkOrderStatus.Interrupted
                            || w.Status == WorkOrderStatus.Inspected)
                        && w.ProductionQty > w.CompletedQty)
            .SumAsync(w => w.ProductionQty - w.CompletedQty);

        // ④ 旧计划只认已确认且到期的原量。
        var firmPlanned = await _db.PlannedOrders.AsNoTracking()
            .Where(p => p.ItemCd == itemCd && !p.IsDeleted
                        && p.Status == (int)PlannedOrderStatus.Confirmed
                        && p.RequiredDate <= bucket)
            .SumAsync(p => p.Qty);

        return new SupplyBreakdown(onHand, inTransit, inWip, firmPlanned);
    }
}
