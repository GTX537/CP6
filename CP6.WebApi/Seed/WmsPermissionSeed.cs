using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.WebApi.Seed;

/// <summary>
/// WMS 権限点（Sys_MenuAction + Sys_RoleAction）逐租户启动幂等种子（M-WMS 横切接线 Task 3b）。
///
/// 背景：Task 3a 为 29 个 WMS 控制器 125 写端点贴了 <c>[RequirePermission("键","action")]</c>，但
/// <c>PermissionService.HasActionAsync</c> 无 admin 旁路——不种 Sys_RoleAction 则 admin 也 403。
/// 运行时 <c>PermissionAggregator.FillActionKeysAsync</c> 以
/// <c>Sys_RoleActions join Sys_Menus on MenuId where MenuKey!=null → "{MenuKey}:{ActionCode}"</c>
/// 聚合当前用户的 ActionKeys，故须为管理员角色 <c>RoleId=1</c> 在**每个租户**各授一份，
/// 并登记对应 <c>Sys_MenuAction</c>（操作点目录，供 UI 授权配置枚举）。
///
/// 数据来源（执行真相，与强校验 1:1）：
///  - 下方 <see cref="Actions"/> 清单直接从 <c>CP6.WebApi/Controllers/Wms/*.cs</c> 的
///    <c>[RequirePermission(键,action)]</c> 属性 grep 去重派生（112 条去重 (键,action)，覆盖全 30 键）。
///  - MenuId 经锚定表 <c>docs/seeds/wms-key-menu-anchor.md</c> 由权限键映射而得（30 键 → 锚定 MenuId）。
///  - 文档留档：<c>docs/seeds/wms-roleaction-seed.sql</c>（本 C# 为正本，SQL 与此一致）。
///
/// 逐租户机制（关键，照 P0-T3 逐租户种子 / space-roleaction-seed.sql 先例）：
///  - 枚举 <c>Sys_Tenants</c>（共享表，非行级过滤）全部租户 Id，对每租户各插一份。
///  - 显式设 <c>TenantId=tid</c> → <c>CP6Context.StampTenant</c> 仅盖 <c>TenantId==Guid.Empty</c>，不覆盖显式值。
///  - 幂等判存用 <c>IgnoreQueryFilters()</c>，使跨租户既存行对当前上下文（默认租户作用域）可见，避免误判缺失重复插。
///
/// 接入：Program.cs 于 <see cref="WmsMenuSeed.EnsureSeeded"/> **之后**调用（锚定菜单行须先在，RoleAction 挂 MenuId）。
/// 幂等：重启不重复插（(TenantId,MenuId,ActionCode) 判存守卫）。
/// </summary>
public static class WmsPermissionSeed
{
    /// <summary>
    /// (MenuId, ActionCode, ActionName) —— 与各 WMS 控制器 [RequirePermission(键, action)] 去重后 1:1。
    /// MenuId 依 <c>docs/seeds/wms-key-menu-anchor.md</c> 锚定；ActionName 为中文显示名（照 Fin 种子风格）。
    /// 计 112 条，覆盖 30 个 menu-key。
    /// </summary>
    private static readonly (int MenuId, string Code, string Name)[] Actions =
    {
        // 401 wms-warehouse — 倉庫マスタ
        (401, "add", "新建"), (401, "edit", "编辑"), (401, "del", "删除"),
        // 402 wms-location — ロケーション管理（寄居 WarehouseController）
        (402, "add", "新建"), (402, "edit", "编辑"), (402, "del", "删除"),
        // 403 wms-stock — 在庫照会
        (403, "adjust", "库存调整"), (403, "move", "移库"),
        // 429 wms-stock-qc — 在庫QC(保留/放行)
        (429, "set", "保留放行"),
        // 405 wms-inbound-order — 入庫予定 登録
        (405, "add", "新建"), (405, "edit", "编辑"), (405, "del", "删除"),
        (405, "confirm", "确认"), (405, "cancel", "取消"),
        // 406 wms-inbound-receipt — 入庫実績 入力
        (406, "post", "入库过账"),
        // 408 wms-outbound-order — 出庫指示 登録
        (408, "add", "新建"), (408, "edit", "编辑"), (408, "del", "删除"),
        (408, "confirm", "确认"), (408, "cancel", "取消"),
        (408, "allocate", "引当分配"), (408, "pick", "拣货"), (408, "ship", "出库"),
        // 415 wms-stocktake — 棚卸 作業
        (415, "add", "新建"), (415, "count", "盘点计数"), (415, "submit", "提交"),
        (415, "approve", "承认"), (415, "cancel", "取消"),
        // 417 wms-material-shortage — 材料欠品管理
        (417, "resolve", "解决"), (417, "dismiss", "消除"),
        // 419 wms-outbound-routing — 出庫ルーティング
        (419, "add", "新建"), (419, "edit", "编辑"), (419, "del", "删除"),
        // 421 wms-qc-inspection — 入荷検品(QC)
        (421, "add", "新建"), (421, "edit", "编辑"), (421, "judge", "判定处置"), (421, "cancel", "取消"),
        // 422 wms-slotting — スロッティング最適化
        (422, "analyze", "分析"), (422, "approve", "承认"), (422, "cancel", "取消"),
        // 423 wms-replenish — 補充指示
        (423, "add", "新建"), (423, "generate", "生成"), (423, "execute", "执行"), (423, "cancel", "取消"),
        // 424 wms-cross-dock — クロスドッキング
        (424, "add", "新建"), (424, "execute", "执行"), (424, "cancel", "取消"),
        // 425 wms-kitting — キッティング・組立
        (425, "add", "新建"), (425, "edit", "编辑"), (425, "del", "删除"),
        (425, "execute", "执行"), (425, "cancel", "取消"),
        // 426 wms-rma — 返品管理(RMA)
        (426, "add", "新建"), (426, "receive", "入库"), (426, "inspect", "检查"),
        (426, "judge", "判定"), (426, "close", "关闭"), (426, "cancel", "取消"),
        // 427 wms-lot-trace — ロット追溯・回収
        (427, "recall", "回收"),
        // 428 wms-expiry — 賞味期限管理(FEFO)
        (428, "dispose", "报废"),
        // 441 wms-paper-roll — 原紙ロール管理
        (441, "add", "新建"), (441, "consume", "消费"), (441, "slit", "分切"), (441, "dispose", "报废"),
        // 442 wms-remnant — 残材・端材管理
        (442, "add", "新建"), (442, "edit", "编辑"), (442, "reserve", "预留"),
        (442, "use", "使用"), (442, "dispose", "报废"), (442, "del", "删除"),
        // 443 wms-plate-mold — 印版・木型倉庫
        (443, "add", "新建"), (443, "edit", "编辑"), (443, "use", "使用"),
        (443, "maintenance", "维护"), (443, "dispose", "报废"), (443, "del", "删除"),
        // 444 wms-ink — インキ・接着剤管理
        (444, "add", "新建"), (444, "open", "开封"), (444, "mix", "调墨"),
        // 445 wms-pallet — パレット管理
        (445, "add", "新建"), (445, "edit", "编辑"), (445, "complete", "完了"),
        (445, "move", "移动"), (445, "ship", "出库"), (445, "del", "删除"),
        // 446 wms-vmi — 客先預り在庫(VMI)
        (446, "calculate", "计算"), (446, "confirm", "确认"),
        // 447 wms-sample-stock — 試作・サンプル在庫
        (447, "add", "新建"), (447, "edit", "编辑"), (447, "lend", "出借"),
        (447, "return", "返却"), (447, "expire", "失效"), (447, "del", "删除"),
        // 461 wms-mobile — モバイル作業指示
        (461, "view", "查看"), (461, "add", "新建"), (461, "assign", "分配"),
        (461, "claim", "领取"), (461, "start", "开始"), (461, "scan", "扫描"),
        (461, "complete", "完了"), (461, "cancel", "取消"),
        (461, "pause", "暂停"), (461, "release", "释放"),
        (461, "takeover", "接管"), (461, "exception", "异常处理"),
        (461, "barcode-manage", "条码维护"), (461, "device-manage", "设备管理"),
        (461, "analytics", "效率分析"),
        (461, "serial-manage", "序列号管理"), (461, "lpn-manage", "LPN管理"),
        (461, "label-manage", "标签模板管理"), (461, "label-print", "标签打印"),
        // 462 wms-wcs-task — WCS/自動倉庫連携
        (462, "add", "新建"), (462, "dispatch", "派发"), (462, "start", "开始"),
        (462, "complete", "完了"), (462, "fail", "失败"), (462, "del", "删除"),
        // 463 wms-carrier — 配送業者連携
        (463, "add", "新建"), (463, "event", "状态更新"),
        // 464 wms-iot — IoT温湿度モニタ
        (464, "add", "新建"), (464, "edit", "编辑"), (464, "del", "删除"),
        (464, "ingest", "数据取込"), (464, "simulate", "模拟"),
        // 483 wms-stock-dwell — 在庫滞留レポート（唯一只读 POST，强校验 view）
        (483, "view", "查看"),
    };

    /// <summary>
    /// 逐租户幂等播种 WMS 全部权限点 + 授管理员（RoleId=1）。
    /// 须在 <see cref="WmsMenuSeed.EnsureSeeded"/> 之后调用（锚定菜单行须先在）。
    /// </summary>
    // W37–W39 Owner catalog additions never grant roles automatically.
    private static readonly (int MenuId,string Code,string Name)[] OwnerActions=[(442,"view","\u8bfb\u53d6\u65e7\u4f59\u6599\u5143\u6570\u636e"),(441,"view","\u8bfb\u53d6\u65e7\u5377\u6750\u5143\u6570\u636e"),(463,"view","\u8bfb\u53d6\u65e7\u627f\u8fd0\u5143\u6570\u636e"),(464,"view","\u8bfb\u53d6IoT\u65e7\u89c2\u5bdf"),(462,"view","读取手工WCS任务"),(401,"rule-policy","维护库位规则字典"),(401,"clock-policy","维护仓库时钟政策"),(401,"hierarchy-policy","发布库位层级策略"),(443,"dispose-policy","发布或撤销报废审批政策"),(443,"dispose-submit","冻结并提交报废审批"),(443,"actual-record","登记实际使用原件与观察"),(443,"actual-policy","发布或撤销实际使用认定政策"),(443,"actual-recognize","独立认定真实使用事实"),(443,"actual-apply","应用已认定实际使用计数"),(443,"maintenance-policy","发布或撤销实物维护政策"),(443,"maintenance-record","登记原始维修报告"),(443,"maintenance-restore","应用维护恢复"),(443,"engineering-link","确认实物工程关联"),(443,"query","读取实物版模原来源"),(443,"initialize","确认旧实物站点及周期起点"),(447,"query","读取样品原记录"),(413,"query","读取原出货包装记录"),(419,"query","读取出库路由原记录"),(419,"preview","预览出库路由策略"),(401,"query","读取仓库原记录"),(401,"abandon","封闭未提交仓库名称操作"),(402,"query","读取库位原记录"),(402,"abandon","封闭未提交库位名称操作"),(481,"query","读取当前库存及原流水观察"),(481,"export","导出仓储报告"),(425,"query","读取套件主数据及历史订单"),(403,"query","读取库存"),(415,"query","读取盘点"),(416,"query","读取WMS看板"),(408,"query","读取出库单"),(405,"query","读取入库计划"),(406,"query","读取收货"),(426,"query","读取退货"),(423,"query","读取补充指示"),(428,"view","读取效期观察"),(417,"query","读取材料缺料跟进"),(427,"query","读取批次追溯"),(424,"query","读取越库记录"),(422,"query","读取库位优化记录"),(446,"query","读取VMI观察"),(446,"amount-read","读取VMI历史金额"),(446,"rate-read","读取VMI历史费率"),
        (402, "kind-register", "登记获批库位类型"), (402, "kind-revoke", "撤销正式库位类型"),
        (401, "space-receive", "接收已批准的整组发布"), (401, "space-adopt", "采用整组库位"),
        (401, "space-resume", "续办整组采用"), (401, "space-abandon", "永久封闭未采用的发布"),
        (401, "space-finalize", "确认或释放原采用保护"),
        (401, "space-certify-missing", "核实仓库未收并封闭迟到原包"),
        (425, "prepare", "冻结套件计划"), (425, "approve", "批准套件计划"),
        (464, "read", "读取登记遥测"), (464, "history", "读取原始读数和政策"),
        (464, "recover", "查回告警操作"), (464, "ack", "确认告警"), (464, "close", "关闭已解除告警"),
        // 库存查询已在上方登记。写入和预留能力只供 IAM 选择，不加入默认授权清单。
        (403, "edit", "执行库存写入"),
        (403, "rsv-read", "读取库存预留"),
        (403, "rsv-operation-read", "查询预留操作原结果"),
        (403, "rsv-register", "登记库存预留请求"),
        (403, "rsv-plan", "制定库存预留方案"),
        (403, "rsv-prepare", "冻结库存预留方案"),
        (403, "rsv-commit", "提交库存预留与背书"),
        (403, "rsv-allocate", "分配已背书库存"),
        (403, "rsv-release-plan", "制定预留释放方案"),
        (403, "rsv-release-commit", "围栏与释放预留"),
        (403, "rsv-use-register", "登记下游预留使用"),
        (403, "rsv-use-close", "核查并关闭预留使用"),
        (403, "rsv-channel-in", "维护入库渠道登记"),
        (403, "rsv-channel-out", "维护出库渠道登记"),
        (403, "rsv-channel-transfer", "维护调拨渠道登记"),
        (403, "rsv-channel-mat", "维护领料渠道登记"),
        (403, "rsv-roster-issue", "签发或撤销预留使用名册"),
        (403, "rsv-demand-control", "停止预留使用与登记到期事项")
    ];
    public static void EnsureSeeded(CP6Context db)
    {
        // Sys_Tenant 为共享表（BaseEntity，非行级过滤）：Id 即 TenantId。
        var tenantIds = db.Sys_Tenants.Select(t => t.Id).ToList();
        if (tenantIds.Count == 0) return;

        var changed = false;
        foreach (var tid in tenantIds)
        {
            // Catalog only: independent rule actions never grant any role.
            var ruleMenu = db.Sys_Menus.Where(m => m.MenuKey == "wms-location-rule").Select(m => (int?)m.MenuId).SingleOrDefault();
            if (ruleMenu.HasValue)
                foreach (var code in new[] { "query", "draft", "edit", "withdraw", "abandon", "resolve", "review-policy", "review-submit", "review-decide", "review-bind", "review-withdraw", "review-delegate" })
                    if (!db.Sys_MenuActions.IgnoreQueryFilters().Any(x => x.TenantId == tid && x.MenuId == ruleMenu.Value && x.ActionCode == code))
                    { db.Sys_MenuActions.Add(new() { TenantId = tid, MenuId = ruleMenu.Value, ActionCode = code, ActionName = code }); changed = true; }
            foreach(var (menuId,code,name) in OwnerActions)
            {
                if (db.Sys_MenuActions.IgnoreQueryFilters().Any(x => x.TenantId == tid && x.MenuId == menuId && x.ActionCode == code))
                    continue;
                // 仅有历史角色记录、缺少定义时，补定义会使库存写门生效。保留原状，交由 IAM 显式核对。
                if ((menuId == 401 && code.StartsWith("space-", StringComparison.Ordinal) ||
                     menuId == 402 && code is "kind-register" or "kind-revoke" ||
                     menuId == 403 && (code == "edit" || code.StartsWith("rsv-", StringComparison.Ordinal)) ||
                     menuId == 464 && code is "read" or "history" or "recover" or "ack" or "close") &&
                    db.Sys_RoleActions.IgnoreQueryFilters().Any(x => x.TenantId == tid && x.MenuId == menuId && x.ActionCode == code))
                    continue;
                db.Sys_MenuActions.Add(new() { TenantId = tid, MenuId = menuId, ActionCode = code, ActionName = name });
                changed = true;
            }
            var siteMenu = db.Sys_Menus.Where(m => m.MenuKey == "space-site").Select(m => (int?)m.MenuId).SingleOrDefault();
            if (siteMenu.HasValue && !db.Sys_MenuActions.IgnoreQueryFilters().Any(x => x.TenantId == tid && x.MenuId == siteMenu.Value && x.ActionCode == "tool-maintenance-assess"))
            { db.Sys_MenuActions.Add(new() { TenantId = tid, MenuId = siteMenu.Value, ActionCode = "tool-maintenance-assess", ActionName = "评估实物维护恢复资格" }); changed = true; }
            // Professional tool actions are defined for new tenants too, without role grants.
            var technicalMenu = db.Sys_Menus.Where(m => m.MenuKey == "plm-tool-specification").Select(m => (int?)m.MenuId).SingleOrDefault();
            if (technicalMenu.HasValue)
                foreach (var code in new[] { "query", "add", "edit", "instance-associate" })
                    if (!db.Sys_MenuActions.IgnoreQueryFilters().Any(x => x.TenantId == tid && x.MenuId == technicalMenu.Value && x.ActionCode == code))
                    { db.Sys_MenuActions.Add(new() { TenantId = tid, MenuId = technicalMenu.Value, ActionCode = code, ActionName = code }); changed = true; }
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
