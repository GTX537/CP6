using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.WebApi.Seed;

/// <summary>
/// ERP 販売管理 権限点（Sys_MenuAction + Sys_RoleAction）逐租户启动幂等种子（M-ERP 横切接线 Task 3b）。
///
/// 背景：Task 3a 为 10 个 ERP 控制器的 35 个写端点贴了 <c>[RequirePermission("键","action")]</c>，但
/// <c>PermissionService.HasActionAsync</c> 无 admin 旁路——不种 Sys_RoleAction 则 admin 也 403。
/// 运行时 <c>PermissionAggregator.FillActionKeysAsync</c> 以
/// <c>Sys_RoleActions join Sys_Menus on MenuId where MenuKey!=null → "{MenuKey}:{ActionCode}"</c>
/// 聚合当前用户 ActionKeys，故须为管理员角色 <c>RoleId=1</c> 在**每个租户**各授一份，
/// 并登记对应 <c>Sys_MenuAction</c>（操作点目录，供 UI 授权配置枚举）。
///
/// 三数闭环（本 C# 为正本，与真相源 1:1）：
///  - 控制器写端点：<b>35</b>（grep <c>CP6.WebApi/Controllers/Erp/*.cs</c> 的 [RequirePermission]，逐字核对）。
///  - 去重 (menu-key, action) 元组：<b>30</b>（Copy 复用 add、CancelConfirm 归并 confirm、Revise 归并 edit 等
///    5 处重复消解：estimate-calc:add / quotation:add / quotation:confirm / product:add / plate-mold:edit 各出现两次）。
///  - 种子元组：<b>30</b>（下方 <see cref="Actions"/>；漏种 0 / 多种 0）。
///  - 覆盖 <b>11</b> 个 menu-key（有写端点者）。另 3 键 erp-order-trace / erp-credit-note / erp-otd-report
///    仅有 view 端点（GET-only 或只读 POST 豁免），未贴点即无键可种，故不在本种子——与 14 键总数不矛盾。
///
/// 数据来源（执行真相）：
///  - MenuId 经锚定表 <c>docs/seeds/erp-key-menu-anchor.md</c> 由权限键映射而得（14 键 → 锚定 MenuId）。
///  - ActionCode 与 <c>CP6.WebApi/Controllers/Erp/*.cs</c> 的 [RequirePermission] 第二实参逐字一致（差一字全链 403）。
///  - 文档留档：<c>docs/seeds/erp-permission-seed.sql</c>（本 C# 为正本，SQL 与此一致）。
///
/// 逐租户机制（关键，照 WmsPermissionSeed / space-roleaction-seed.sql 先例）：
///  - 枚举 <c>Sys_Tenants</c>（共享表，非行级过滤）全部租户 Id，对每租户各插一份。
///  - 显式设 <c>TenantId=tid</c> → <c>CP6Context.StampTenant</c> 仅盖 <c>TenantId==Guid.Empty</c>，不覆盖显式值。
///  - 幂等判存用 <c>IgnoreQueryFilters()</c>，使跨租户既存行对当前上下文（默认租户作用域）可见，避免误判缺失重复插。
///
/// 接入：Program.cs 于 <see cref="ErpMenuSeed.EnsureSeeded"/> **之后**调用（锚定菜单行须先在，RoleAction 挂 MenuId）。
/// 幂等：重启不重复插（(TenantId,MenuId,ActionCode) / (TenantId,RoleId,MenuId,ActionCode) 判存守卫）。
/// </summary>
public static class ErpPermissionSeed
{
    /// <summary>
    /// (MenuId, ActionCode, ActionName) —— 与各 ERP 控制器 [RequirePermission(键, action)] 去重后 1:1。
    /// MenuId 依 <c>docs/seeds/erp-key-menu-anchor.md</c> 锚定；ActionName 为中文显示名（照 WMS/Fin 种子风格）。
    /// 计 30 条，覆盖 11 个有写端点的 menu-key。
    /// </summary>
    private static readonly (int MenuId, string Code, string Name)[] Actions =
    {
        // 202 erp-estimate-calc — 見積計算書 登録（Create/Update/Delete/Copy；Copy 复用 add，Calculate 只读豁免）
        (202, "add", "新建"), (202, "edit", "编辑"), (202, "del", "删除"),
        // 204 erp-quotation — 御見積書 登録（confirm 含 CancelConfirm 归并）
        (204, "add", "新建"), (204, "edit", "编辑"), (204, "del", "删除"),
        (204, "confirm", "确定"), (204, "issue", "发行"),
        // 206 erp-product — 製品マスタ 登録（Copy 复用 add）
        (206, "add", "新建"), (206, "edit", "编辑"), (206, "del", "删除"),
        // 208 erp-order — 受注入力（4 只读计算 POST 与未出荷子视图豁免；cancel 高危独立键）
        (208, "add", "新建"), (208, "edit", "编辑"), (208, "del", "删除"), (208, "cancel", "受注取消"),
        // 209 erp-order-price-correction — 単価訂正（跨菜单：OrderController.BatchUpdatePrice=correct 高危）
        (209, "correct", "单价订正"),
        // 210 erp-fsc-checklist — FSC チェックシート（Issue 写发行履历）
        (210, "issue", "发行"),
        // 212 erp-business-partner — 取引先マスタ 登録（del 另挂 Roles 闸，双闸并存）
        (212, "add", "新建"), (212, "edit", "编辑"), (212, "del", "删除"),
        // 213 erp-sheet-unit-price — シート単価マスタ（Import 状态键 / BatchUpdate=edit）
        (213, "import", "取込"), (213, "edit", "编辑"),
        // 215 erp-plate-mold — 版型/木型 登録（Revise 归并 edit；Label 只读豁免）
        (215, "add", "新建"), (215, "edit", "编辑"), (215, "del", "删除"),
        // 218 erp-backorder — 欠品・残数管理（close/split 两状态键，孤儿收编菜单）
        (218, "close", "关闭残数"), (218, "split", "拆分新单"),
        // 220 erp-fx-rate — 為替レートマスタ（add/edit/del，孤儿收编菜单）
        (220, "add", "新建"), (220, "edit", "编辑"), (220, "del", "删除"),
    };

    // Catalog only; unlike the historical write Actions, these confer no automatic role grant.
    private static readonly (int MenuId, string Code, string Name)[] ReadActions = [
        (204, "create", "新建正式报价"), (204, "copy", "复制正式报价"), (204, "version.seal", "封存正式报价"),
        (204, "query", "查询报价"), (204, "customer.decide", "登记客户决定"), (204, "command.read", "查询报价操作"),
        (204, "order-source.prepare", "准备或取消报价转单意图"), (204, "order-source.read", "查看报价转单意图"),
        (204, "order-source.preview", "预览报价转单可分配数量和金额"),
        (204, "price.read", "查看报价金额"), (204, "source.read", "查看报价来源"), (204, "costbasis.read", "查看估算依据"),
        (204, "document.read", "查看对客报价文件"),
        (204, "customer.evidence.read", "查阅客户报价答复证据"),
        (204, "control", "撤回公司报价"), (204, "negotiate", "重新协商报价"),
        (204, "acceptance-fact.correct", "更正客户接受证据"),
        (204, "audit.read", "查看报价签发历史"),
        (202, "query", "读取板纸成本估算原件"),
        (207, "query", "查询订单列表"), (207, "export", "导出订单列表"),
        (207, "download", "下载订单报表"), (208, "query", "读取完整订单"), (209, "query", "读取单价订正原操作"), (215, "query", "读取版型工具原来源"),
        (212, "query", "读取客户原身份来源"), (212, "profile-query", "查询业务伙伴档案"), (212, "export", "导出业务伙伴列表"),
        (212, "finance-reference-read", "读取伙伴财务原引用"),
        (213, "query", "读取板纸价格版本和原回执"), (213, "control", "停用或恢复板纸价格"),
        (220,"read","读取汇率资料"), (220,"source-read","读取汇率专业依据"), (220,"history","查询汇率原件"),
        (220,"draft","制作汇率版本"), (220,"submit","送审汇率版本"), (220,"review","复核汇率内容"),
        (220,"release","发布汇率版本"), (220,"suspend","暂停汇率"), (220,"retire","退休汇率"),
        (220,"restore-request","申请恢复汇率"), (220,"restore-review","独立复核汇率恢复"),
        (220,"restore-execute","执行汇率恢复"), (220,"resolve","查询适用汇率") ];

    /// <summary>
    /// 逐租户登记 ERP 权限点；仅历史写Actions授管理员（RoleId=1），ReadActions只登记目录。
    /// 须在 <see cref="ErpMenuSeed.EnsureSeeded"/> 之后调用（锚定菜单行须先在）。
    /// </summary>
    public static void EnsureSeeded(CP6Context db)
    {
        // Sys_Tenant 为共享表（BaseEntity，非行级过滤）：Id 即 TenantId。
        var tenantIds = db.Sys_Tenants.Select(t => t.Id).ToList();
        if (tenantIds.Count == 0) return;

        var changed = false;
        foreach (var tid in tenantIds)
        {
            // W34 read-use catalog only: current tenant administrators explicitly assign grants.
            // No new role authority is inferred from menu visibility or existing write grants.
            foreach (var (menuId, code, name) in ReadActions)
            {
                if (!db.Sys_MenuActions.IgnoreQueryFilters().Any(x => x.TenantId == tid && x.MenuId == menuId && x.ActionCode == code))
                {
                    db.Sys_MenuActions.Add(new() { TenantId = tid, MenuId = menuId, ActionCode = code, ActionName = name });
                    changed = true;
                }
            }
            foreach (var (menuId, code, name) in Actions)
            {
                // IgnoreQueryFilters：跨租户可见，避免默认租户作用域误判其他租户既存行缺失而重复插。
                if (!db.Sys_MenuActions.IgnoreQueryFilters()
                        .Any(x => x.TenantId == tid && x.MenuId == menuId && x.ActionCode == code))
                {
                    db.Sys_MenuActions.Add(new Sys_MenuAction
                    {
                        TenantId = tid,           // 显式设 → StampTenant 不覆盖（仅盖 Guid.Empty）
                        MenuId = menuId,
                        ActionCode = code,
                        ActionName = name,
                        Sort = 0,
                    });
                    changed = true;
                }

                if (!db.Sys_RoleActions.IgnoreQueryFilters()
                        .Any(x => x.TenantId == tid && x.RoleId == 1 && x.MenuId == menuId && x.ActionCode == code))
                {
                    db.Sys_RoleActions.Add(new Sys_RoleAction
                    {
                        TenantId = tid,           // 显式设 → StampTenant 不覆盖
                        RoleId = 1,
                        MenuId = menuId,
                        ActionCode = code,
                    });
                    changed = true;
                }
            }
        }

        if (changed)
            db.SaveChanges();
    }
}
