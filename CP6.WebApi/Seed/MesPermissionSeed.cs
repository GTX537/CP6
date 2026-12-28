using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.WebApi.Seed;

/// <summary>
/// MES 製造執行 権限点（Sys_MenuAction + Sys_RoleAction）逐租户启动幂等种子（M-MES 横切接线 Task 3b）。
///
/// 背景：Task 3a 为 9 个 MES 控制器的 28 个写端点贴了 <c>[RequirePermission("键","action")]</c>，但
/// <c>PermissionService.HasActionAsync</c> 无 admin 旁路——不种 Sys_RoleAction 则 admin 也 403。
/// 运行时 <c>PermissionAggregator.FillActionKeysAsync</c> 以
/// <c>Sys_RoleActions join Sys_Menus on MenuId where MenuKey!=null → "{MenuKey}:{ActionCode}"</c>
/// 聚合当前用户 ActionKeys，故须为管理员角色 <c>RoleId=1</c> 在**每个租户**各授一份，
/// 并登记对应 <c>Sys_MenuAction</c>（操作点目录，供 UI 授权配置枚举）。
///
/// 三数闭环（本 C# 为正本，与真相源 1:1）：
///  - 控制器写端点：<b>28</b>（grep <c>CP6.WebApi/Controllers/Mes/*.cs</c> 的 [RequirePermission]，逐字核对）。
///  - 去重 (menu-key, action) 元组：<b>25</b>（3 处归并消解重复：
///    mes-work-order:add 覆 Create+ExpandFromOrder / mes-production-result:suspend 覆 Suspend+Resume /
///    mes-machine:downtime 覆 RegisterDowntime+CloseDowntime。真相源 §五 归并 1/2/3）。
///  - 种子元组：<b>25</b>（下方 <see cref="Actions"/>；漏种 0 / 多种 0）。
///  - 覆盖 <b>9</b> 个 menu-key（有写端点者）。另 1 键 mes-plan-achievement 仅有 2 只读 POST 端点
///    （豁免→view，未贴点），无键可种，故不在本种子——与 10 键总数不矛盾。
///
/// 数据来源（执行真相）：
///  - MenuId 经锚定表 <c>docs/seeds/mes-key-menu-anchor.md</c> 由权限键映射而得（10 键 → 锚定 MenuId）。
///  - ActionCode 与 <c>CP6.WebApi/Controllers/Mes/*.cs</c> 的 [RequirePermission] 第二实参逐字一致（差一字全链 403）。
///  - 文档留档：<c>docs/seeds/mes-permission-seed.sql</c>（本 C# 为正本，SQL 与此一致）。
///
/// 逐租户机制（关键，照 ErpPermissionSeed / WmsPermissionSeed 先例）：
///  - 枚举 <c>Sys_Tenants</c>（共享表，非行级过滤）全部租户 Id，对每租户各插一份。
///  - 显式设 <c>TenantId=tid</c> → <c>CP6Context.StampTenant</c> 仅盖 <c>TenantId==Guid.Empty</c>，不覆盖显式值。
///  - 幂等判存用 <c>IgnoreQueryFilters()</c>，使跨租户既存行对当前上下文（默认租户作用域）可见，避免误判缺失重复插。
///
/// 接入：Program.cs 于 <see cref="MesMenuSeed.EnsureSeeded"/> **之后**调用（锚定菜单行须先在，RoleAction 挂 MenuId）。
/// 幂等：重启不重复插（(TenantId,MenuId,ActionCode) / (TenantId,RoleId,MenuId,ActionCode) 判存守卫）。
/// </summary>
public static class MesPermissionSeed
{
    /// <summary>
    /// (MenuId, ActionCode, ActionName) —— 与各 MES 控制器 [RequirePermission(键, action)] 去重后 1:1。
    /// MenuId 依 <c>docs/seeds/mes-key-menu-anchor.md</c> 锚定；ActionName 为中文显示名（照 ERP/WMS 种子风格，
    /// 仅供 UI 显示，非权限判定依据——判定只看 ActionCode）。
    /// 计 25 条，覆盖 9 个有写端点的 menu-key。
    /// </summary>
    private static readonly (int MenuId, string Code, string Name)[] Actions =
    {
        // 301 mes-planning-board — 生産計画ボード（reschedule/arrange 两状态键）
        (301, "reschedule", "改期"), (301, "arrange", "自动排产"),
        // 302 mes-work-order — 製造指図 入力（add 复用 Create+ExpandFromOrder；issue 状态键）
        (302, "add", "新建"), (302, "edit", "编辑"), (302, "del", "删除"), (302, "issue", "发行"),
        // 304 mes-production-result — 製造実績 入力（suspend 归并 Suspend+Resume；complete 高危反冲）
        (304, "start", "开始"), (304, "suspend", "中断"), (304, "complete", "完了"), (304, "report", "报工"),
        // 306 mes-quality-inspection — 品質検査 入力
        (306, "add", "新建"), (306, "edit", "编辑"),
        // 308 mes-defect — 不良品管理
        (308, "add", "新建"), (308, "edit", "编辑"), (308, "del", "删除"),
        // 310 mes-machine — 設備管理（downtime 归并 Register+Close；status 状态键）
        (310, "add", "新建"), (310, "edit", "编辑"), (310, "del", "删除"),
        (310, "status", "状态变更"), (310, "downtime", "停机记录"),
        // 311 mes-oee — OEE 分析（recalculate 状态键）
        (311, "recalculate", "重算"),
        // 314 mes-work-center — 工作中心 master（upsert=edit）
        (314, "edit", "编辑"), (314, "del", "删除"),
        // 315 mes-process-cost-rate — 工序费率 master（upsert=edit，高危）
        (315, "edit", "编辑"), (315, "del", "删除"),
    };

    /// <summary>
    /// 逐租户幂等播种 MES 全部权限点 + 授管理员（RoleId=1）。
    /// 须在 <see cref="MesMenuSeed.EnsureSeeded"/> 之后调用（锚定菜单行须先在）。
    /// </summary>
    // W37–W39 Owner catalog additions never grant roles automatically.
    private static readonly (int MenuId,string Code,string Name)[] OwnerActions=[
        (302,"release","受控下达"),(302,"release.suspend","暂停受控准入"),(302,"technical-copy.apply","应用现场技术副本"),
        (302,"technical.receive","收存工单技术交付"),(302,"technical.respond","答复工单技术义务"),(302,"technical.check","核查工单技术准备"),
        (302,"material.read","读取材料责任"),(302,"MAT_MRP_BASIS_READ","读取计划材料依据"),
        (304,"output.read","读取最终产出"),(304,"output.declare","确认最终产出"),
        (304,"output.split","划分产出批次"),(304,"output.receipt","管理产出收货授权"),
        (306,"query","读取质检单与策略"),(306,"policy-draft","编制检验计划与策略"),
        (306,"ipqc.resolve","解析制造检验策略"),(306,"ipqc.bind","建立制造检验任务"),
        (306,"ipqc.inspect","登记与更正制造检验观察"),(306,"ipqc.review","独立复核制造检验观察"),
        (306,"ipqc.propose","提议制造检验复测"),(306,"ipqc.approve","批准制造检验复测与记录裁决"),
        (306,"ipqc.freeze","冻结制造检验结果集"),
        (306,"plan-approve","批准检验计划"),(306,"ground-approve","批准质量豁免依据"),
        (306,"policy-approve","批准检验策略"),(306,"policy-control","控制检验策略版本"),
        (314,"query","读取工作中心"),(315,"query","读取工序费率"),(301,"query","读取计划看板"),(313,"query","读取计划达成率"),(313,"export","导出计划达成率"),(311,"query","读取OEE参考计算"),(310,"query","读取设备与停机记录"),(309,"query","读取MES看板"),(308,"query","读取不良记录来源"),(302,"query","读取制造工单"),(302,"cancel","取消制造工单"),(304,"query","读取报工"),(304,"recalculate","重算报工工时"),(304,"backflush","补偿材料倒冲"),
        (310,"effect-manage","登记资源效力"),(310,"effect-activate","启用资源效力"),(310,"effect-deactivate","停用资源效力"),
        (314,"effect-manage","登记资源效力"),(314,"effect-activate","启用资源效力"),(314,"effect-deactivate","停用资源效力"),
        (310,"fact.read","读取资源事实"),(310,"fact.register","登记运行与停机事实"),
        (310,"fact.end","结束开放事实"),(310,"fact.correct-content","更正事实内容"),
        (310,"fact.correct-time","更正事实时间"),(310,"fact.retract","撤回事实效果"),
        (310,"conflict.resolve","处置完整冲突组"),(310,"command.read","读取事实原命令"),
        (310,"source.receive","接收已登记的资源来源")];
    public static void EnsureSeeded(CP6Context db)
    {
        // Sys_Tenant 为共享表（BaseEntity，非行级过滤）：Id 即 TenantId。
        var tenantIds = db.Sys_Tenants.Select(t => t.Id).ToList();
        if (tenantIds.Count == 0) return;

        var changed = false;
        foreach (var tid in tenantIds)
        {
            foreach(var (menuId,code,name) in OwnerActions.Concat(SchedulingActions))
            {
                if(!db.Sys_MenuActions.IgnoreQueryFilters().Any(x=>x.TenantId==tid && x.MenuId==menuId && x.ActionCode==code))
                {db.Sys_MenuActions.Add(new(){TenantId=tid,MenuId=menuId,ActionCode=code,ActionName=name});changed=true;}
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
    // Register capabilities for new tenants; granting these independent actions remains explicit.
    private static readonly (int MenuId,string Code,string Name)[] SchedulingActions =
    [ (301,"plan.prepare","准备完整工单改期"),(301,"change.apply","应用完整工单改期"),
      (301,"command.read","读取改期原结果"),(301,"history.read","读取改期历史"),
      (301,"simulate-source","构造模拟排程资料"),(302,"change.schedule","工单根计划变更"),
      (301,"arrange.preview","准备自动排列"),(301,"preview.read","读取排列预览"),(301,"arrange.apply","应用排列批次"),(301,"work.read","读取排列批次结果"),
      (301,"queue.read","读取资源执行队列"),(301,"queue.prepare","准备队列顺序"),(301,"queue.apply","应用队列顺序"),(301,"work.reconcile","核对换机原阶段与迁移") ];
}
