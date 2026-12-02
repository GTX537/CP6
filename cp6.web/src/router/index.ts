import { schedulingRoutes } from './schedulingRoutes'
import registeredMenuPaths from './menu-routes.json'
import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import { prefetchNamespacesForPath } from '@/i18n'
import { usePlatformStore } from '@/stores/platform'
import { usePermissionStore } from '@/stores/permission'
import { identityStamp, requireIdentity } from '@/auth/identity'
import { requireReadableAuthentication } from '@/auth/browserAuthentication'

// 路由路径 → 组件的映射表（所有可能的页面）
const viewModules: Record<string, () => Promise<any>> = {
  '/wms/location-controls': () => import('@/views/wms/LocationControlView.vue'),
  '/wms/location-rule-review': () => import('@/views/wms/LocationRuleReviewView.vue'),
  '/wms/location-rules': () => import('@/views/wms/LocationRuleView.vue'),
  '/wms/location-rule-references': () => import('@/views/wms/LocationRuleReferencesView.vue'),
  '/wms/warehouse-clock': () => import('@/views/wms/WarehouseClockView.vue'),
  '/wms/location-drafts': () => import('@/views/wms/LocationDraftView.vue'),
  '/wms/location-hierarchy': () => import('@/views/wms/LocationHierarchyView.vue'),
  '/wms/warehouse-drafts': () => import('@/views/wms/WarehouseDraftView.vue'),
  '/wms/inventory-identity': () => import('@/views/wms/InventoryIdentitiesView.vue'),
  '/wms/transfer-environment': () => import('@/views/wms/TransferEnvironmentView.vue'),
  '/wms/transfer-requests': () => import('@/views/wms/TransferRequestsView.vue'),
  '/mes/machine-capabilities': () => import('@/views/mes/ResourceCapabilitiesView.vue'),
  '/mes/work-center-capabilities': () => import('@/views/mes/ResourceCapabilitiesView.vue'),
  '/mes/machine-sources': () => import('@/views/mes/ResourceSourcesView.vue'),
  '/mes/work-center-sources': () => import('@/views/mes/ResourceSourcesView.vue'),
  '/erp/uom-profiles': () => import('@/views/erp/UomProfilesView.vue'),
  '/erp/plate-mold-sources': () => import('@/views/erp/PlateMoldSourcesView.vue'),
  '/erp/time-unit-bases': () => import('@/views/erp/UomTimeBasesView.vue'),
  '/erp/currency-policies': () => import('@/views/erp/CurrencyPoliciesView.vue'),
  '/erp/integration-ops': () => import('@/views/erp/IntegrationOpsView.vue'),
  '/plm/configuration-rules': () => import('@/views/plm/ConfigurationRulesView.vue'),
  '/plm/tool-specifications': () => import('@/views/plm/ToolSpecificationsView.vue'),
  '/plm/engineering-deviation': () => import('@/views/plm/EngineeringDeviationPolicyView.vue'),
  '/plm/engineering-iteration': () => import('@/views/plm/EngineeringIterationsView.vue'),
  '/plm/requirement-set': () => import('@/views/plm/RequirementSetsView.vue'),
  '/plm/engineering-requirement': () => import('@/views/plm/EngineeringRequirementsView.vue'),
  '/plm/engineering-revisions': () => import('@/views/plm/EngineeringRevisionsView.vue'),
  '/mes/quality-specifications': () => import('@/views/mes/QualitySpecificationsView.vue'),
  '/plm/controlled-document': () => import('@/views/plm/ControlledDocumentView.vue'),
  '/pub/file-content': () => import('@/views/pub/FileContentView.vue'),
  '/plm/engineering-manufacturing': () => import('@/views/plm/EngineeringManufacturingView.vue'),
  '/plm/engineering-output-relations': () => import('@/views/plm/EngineeringOutputRelationsView.vue'),
  '/plm/engineering-baselines': () => import('@/views/plm/EngineeringBaselinesView.vue'),
  '/plm/engineering-bom': () => import('@/views/plm/EngineeringBomView.vue'),
  '/plm/engineering-routing': () => import('@/views/plm/EngineeringRoutingView.vue'),
  '/plm/engineering-products': () => import('@/views/plm/EngineeringProductMappingView.vue'),
  '/dashboard': () => import('@/views/dashboard/DashboardView.vue'),
  // ───── PMS システム管理 (100~199) ─────
  '/role': () => import('@/views/pms/RoleView.vue'),
  '/menu': () => import('@/views/pms/MenuView.vue'),
  '/permission': () => import('@/views/pms/PermissionView.vue'),
  '/user': () => import('@/views/pms/UserView.vue'),
  '/lang': () => import('@/views/pms/LangView.vue'),
  '/dict': () => import('@/views/pms/DictView.vue'),
  '/operlog': () => import('@/views/pms/OperLogView.vue'),
  '/sys/security-log': () => import('@/views/pms/SecurityLogView.vue'),   // S类 T9 安全日志
  '/sys/sso-config': () => import('@/views/pms/SsoConfigView.vue'),   // S类 #3 SSO T9 租户配置（菜单116）
  '/sys/2fa-settings': () => import('@/views/pms/TwoFactorSettingsView.vue'),   // S类 #2 2FA T9 自助启停+租户策略
  '/sys/field-audit': () => import('@/views/pms/FieldAuditView.vue'),   // S类 #4 字段审计 T7 列表+时间线
  // ───── S类 #5 多租户合规 平台区（带外，不在 Sys_Menu；由 isPlatformAdmin + [RequirePlatformAdmin] 控制）─────
  '/platform/tenant': () => import('@/views/platform/TenantListView.vue'),        // 块① 租户管理
  '/platform/admin': () => import('@/views/platform/PlatformAdminView.vue'),      // 块② 平台超管授撤
  '/platform/impersonation': () => import('@/views/platform/ImpersonationView.vue'), // 块② impersonation
  '/platform/audit': () => import('@/views/platform/CrossTenantAuditView.vue'),   // 块④ 跨租户审计
  '/platform/gdpr': () => import('@/views/platform/GdprView.vue'),                // 块③ GDPR 导出/擦除
  '/pub/dept': () => import('@/views/pms/DeptTreeView.vue'),   // PUB 章00 组织模型
  '/pub/role-perm': () => import('@/views/pms/RolePermView.vue'),   // PUB 章02 角色功能权限
  '/pub/data-scope': () => import('@/views/pms/DataScopeView.vue'),   // PUB 章03 数据权限
  '/pub/field-perm': () => import('@/views/pms/FieldPermView.vue'),   // PUB 章04 字段权限
  '/pub/seq': () => import('@/views/pms/SeqView.vue'),   // PUB 章05 采番规则
  '/pub/codegen': () => import('@/views/pms/CodeGenView.vue'),   // PUB 章08 代码生成器
  // ───── OA 电子表单信箱 (Phase B) ─────
  '/oa/inbox':           () => import('@/views/oa/inbox/InboxView.vue'),          // OA Phase B 电子表单信箱（菜单733）
  '/oa/flow-admin':      () => import('@/views/oa/admin/FlowAdmin.vue'),          // OA Phase B 流程管理（菜单734）
  // ───── OA Phase C：表单目录 + 查询 + 设定（菜单 735/736/737）─────
  '/oa/form-catalog':    () => import('@/views/oa/catalog/FormCatalog.vue'),      // OA Phase C T16 填單目录（菜单735）
  '/oa/form-dispositions': () => import('@/views/oa/dispositions/FormFieldDispositions.vue'),
  '/oa/form-search':     () => import('@/views/oa/query/FormQuery.vue'),          // OA Phase C T16 表單查詢（菜单736）
  '/oa/settings':        () => import('@/views/oa/settings/InboxSettings.vue'),  // OA Phase C T16 設定（菜单737）
  // ───── OA Phase C′：流程设计器（菜单 738）─────
  '/oa/designer':        () => import('@/views/oa/designer/DesignerView.vue'),   // OA Phase C′ T10 流程设计器（菜单738）
  // ───── WFS 审批人解析：审批人映射维护（菜单 739）─────
  '/oa/approver-map':    () => import('@/views/oa/admin/ApproverMapView.vue'),   // WFS T15 审批人映射维护（菜单739）
  '/oa/work-calendar':   () => import('@/views/oa/admin/WorkCalendar.vue'),      // WFS 波⑤ A-T4 工作日历（年历）管理（菜单/权限种子归 F-T1）
  // ───── OA Phase C：起草发起（子页，非菜单，始终挂载）─────
  '/oa/form-initiate':   () => import('@/views/oa/catalog/FormInitiate.vue'),     // OA Phase C T13 起草发起
  // ───── OA 审批工作流 (Wf) — 旧设计器保留，旧待办/申请已迁移至 /oa/inbox ─────
  '/wf/form-designer': () => import('@/views/wf/designer/FormDesigner.vue'), // OA 章09 表单设计器
  '/wf/flow-designer': () => import('@/views/wf/designer/FlowDesigner.vue'), // OA 章09 流程设计器
  // ───── 财务 (Fin) 总账内核 ─────
  '/fin/account': () => import('@/views/fin/GlAccountView.vue'),          // 章01 会计科目
  '/fin/master/supplier-banks': () => import('@/views/fin/ProfessionalMasterView.vue'),
  '/fin/master/tax-codes': () => import('@/views/fin/ProfessionalMasterView.vue'),
  '/fin/master/cost-centers': () => import('@/views/fin/ProfessionalMasterView.vue'),
  '/fin/master/accounts': () => import('@/views/fin/GlAccountView.vue'),   // 账套科目版本维护
  '/fin/journal': () => import('@/views/fin/JournalEntryView.vue'),       // 章01 记账凭证
  '/fin/trial-balance': () => import('@/views/fin/TrialBalanceView.vue'), // 章02 试算平衡表
  '/fin/period': () => import('@/views/fin/PeriodCloseView.vue'),         // 章02 期间/月结
  '/fin/ap-invoice': () => import('@/views/fin/ApInvoiceView.vue'),       // 章03 应付发票
  '/fin/ap-payment': () => import('@/views/fin/PaymentView.vue'),         // 章03 付款/核销
  '/fin/ap-aging': () => import('@/views/fin/ApAgingView.vue'),           // 章03 应付账龄/对账
  '/fin/ar-invoice': () => import('@/views/fin/ArInvoiceView.vue'),       // 章04 应收发票/红字
  '/fin/ar-receipt': () => import('@/views/fin/ReceiptView.vue'),         // 章04 收款/核销
  '/fin/ar-aging': () => import('@/views/fin/ArAgingView.vue'),           // 章04 应收账龄/对账
  '/fin/balance-sheet': () => import('@/views/fin/BalanceSheetView.vue'), // 章08 资产负债表
  '/fin/income-statement': () => import('@/views/fin/IncomeStatementView.vue'), // 章08 损益表
  '/fin/cost': () => import('@/views/fin/CostSheetView.vue'),             // 章06 成本核算
  '/fin/asset-category': () => import('@/views/fin/AssetCategoryView.vue'),   // A3 资产分类
  '/fin/asset-card': () => import('@/views/fin/AssetCardView.vue'),           // A3 资产卡片
  '/fin/asset-deprec': () => import('@/views/fin/AssetDepreciationView.vue'), // A3 折旧计提
  '/fin/asset-disposal': () => import('@/views/fin/AssetDisposalView.vue'),   // A3 资产处置
  '/fin/bank-reconciliation': () => import('@/views/fin/BankReconciliationView.vue'), // A4 对账撮合台（菜单614）
  '/fin/bank-statement': () => import('@/views/fin/BankStatementView.vue'),           // A4 对账会话
  '/fin/bank-import-profile': () => import('@/views/fin/BankImportProfileView.vue'),  // A4 导入模板
  '/fin/budget': () => import('@/views/fin/BudgetEditView.vue'),                      // A5 预算编制（菜单622）
  '/fin/budget/vs-actual': () => import('@/views/fin/BudgetVsActualView.vue'),        // A5 执行分析（菜单623）
  // ───── 采购 (Pur) MVP 章01~04 ─────
  '/pur/supplier-price': () => import('@/views/pur/SupplierPriceView.vue'), // 章01 供应商价表
  '/pur/po': () => import('@/views/pur/PurchaseOrderView.vue'),             // 章02 采购订单
  '/pur/gr': () => import('@/views/pur/GoodsReceiptView.vue'),              // 章03 收货
  '/pur/match': () => import('@/views/pur/ThreeWayMatchView.vue'),          // 章04 三单匹配
  '/pur/rfq': () => import('@/views/pur/RfqView.vue'),                      // 章06 询价比价
  '/pur/pr': () => import('@/views/pur/PrView.vue'),                        // 章05 采购申请
  '/pur/subcontract': () => import('@/views/pur/SubcontractView.vue'),      // 章07 外注加工
  '/pur/reconcile': () => import('@/views/pur/PurReconcileView.vue'),       // 章08/09 采购对账
  // ───── 计划中台 (Plan) P1 MRP ─────
  '/plan/mrp': () => import('@/views/plan/MrpBoardView.vue'),               // MRP 运算看板
  '/plan/item-policy': () => import('@/views/plan/ItemPolicyView.vue'),     // 计划主数据
  // ───── ERP 販売・製品 (200~299) ─────
  '/estimate-calc': () => import('@/views/erp/EstimateCalcView.vue'),
  '/estimate-calc-list': () => import('@/views/erp/EstimateCalcListView.vue'),
  '/quotation': () => import('@/views/erp/QuotationView.vue'),
  '/quotation-list': () => import('@/views/erp/QuotationListView.vue'),
  '/product': () => import('@/views/erp/ProductMasterView.vue'),
  '/product-list': () => import('@/views/erp/ProductMasterListView.vue'),
  '/order': () => import('@/views/erp/OrderEntryView.vue'),
  '/order-list': () => import('@/views/erp/OrderListView.vue'),
  '/order-price-correction': () => import('@/views/erp/OrderPriceCorrectionView.vue'),
  '/erp/order-trace': () => import('@/views/erp/OrderTraceView.vue'),
  '/erp/credit-note': () => import('@/views/erp/CreditNoteListView.vue'),
  '/erp/backorder': () => import('@/views/erp/BackorderListView.vue'),
  '/erp/otd-report': () => import('@/views/erp/OtdReportView.vue'),
  '/erp/fx-rate': () => import('@/views/erp/FxRateView.vue'),
  '/fin/fx/rates': () => import('@/views/erp/FxRateView.vue'),
  '/fin/fx/restore': () => import('@/views/erp/FxRateView.vue'),
  '/business-partner': () => import('@/views/erp/BusinessPartnerView.vue'),
  '/business-partner-list': () => import('@/views/erp/BusinessPartnerListView.vue'),
  '/business-partner/workspace': () => import('@/views/erp/BusinessPartnerWorkspaceView.vue'),
  '/fsc-checklist': () => import('@/views/erp/FscChecklistView.vue'),
  '/sheet-unit-price': () => import('@/views/erp/SheetUnitPriceView.vue'),
  '/plate-mold': () => import('@/views/erp/PlateMoldView.vue'),
  '/plate-mold-list': () => import('@/views/erp/PlateMoldListView.vue'),
  // ───── MES 工艺主数据 (A2) ─────
  '/mes/work-center': () => import('@/views/mes/WorkCenterView.vue'),         // A2 工作中心
  '/mes/process-cost-rate': () => import('@/views/mes/ProcessCostRateView.vue'), // A2 工序费率
  // ───── MES 製造執行 (MSBBME020/030/040/050) ─────
  '/mes/work-order': () => import('@/views/mes/WorkOrderEntryView.vue'),
  '/mes/work-order-list': () => import('@/views/mes/WorkOrderListView.vue'),
  '/mes/production-result': () => import('@/views/mes/ProductionResultEntryView.vue'),
  '/mes/production-result-list': () => import('@/views/mes/ProductionResultListView.vue'),
  // ───── MES 品質・不良 (MSBBME060/070/080) ─────
  '/mes/quality-inspection': () => import('@/views/mes/QualityInspectionEntryView.vue'),
  '/mes/quality-inspection-list': () => import('@/views/mes/QualityInspectionListView.vue'),
  '/mes/defect': () => import('@/views/mes/DefectManagementView.vue'),
  // ───── MES 計画・ダッシュボード (MSBBME010/090) ─────
  '/mes/planning-board': () => import('@/views/mes/PlanningBoardView.vue'),
  '/mes/dashboard': () => import('@/views/mes/MesDashboardView.vue'),
  // ───── MES Phase 4：設備・OEE・大屏 ─────
  '/mes/machine-list': () => import('@/views/mes/MachineListView.vue'),
  '/mes/oee': () => import('@/views/mes/OeeAnalysisView.vue'),
  '/mes/plan-achievement': () => import('@/views/mes/PlanAchievementView.vue'),
  // Control Tower 大屏は standalone モード、下の staticRoutes も参照
  '/mes/control-tower': () => import('@/views/mes/ControlTowerView.vue'),
  // ───── WMS 倉庫管理 Phase 1 (MSBBWM010/020) ─────
  '/wms/warehouse': () => import('@/views/wms/WarehouseListView.vue'),
  '/wms/stock': () => import('@/views/wms/StockQueryView.vue'),
  // ───── WMS Phase 2 入庫 (MSBBWM030/040) ─────
  '/wms/inbound-order-list': () => import('@/views/wms/InboundOrderListView.vue'),
  '/wms/inbound-order': () => import('@/views/wms/InboundOrderView.vue'),
  '/wms/inbound-receipt': () => import('@/views/wms/InboundReceiptView.vue'),
  // ───── WMS Phase 3 出庫 (MSBBWM050/070/080) ─────
  '/wms/outbound-order-list': () => import('@/views/wms/OutboundOrderListView.vue'),
  '/wms/outbound-order': () => import('@/views/wms/OutboundOrderView.vue'),
  // ───── WMS Phase 4 棚卸・ダッシュボード (MSBBWM090/-DASH) ─────
  '/wms/stock-take-list': () => import('@/views/wms/StockTakeListView.vue'),
  '/wms/stock-take': () => import('@/views/wms/StockTakeView.vue'),
  '/wms/dashboard': () => import('@/views/wms/WmsDashboardView.vue'),
  '/wms/bridge-health': () => import('@/views/wms/BridgeHealthView.vue'),
  '/wms/material-shortage': () => import('@/views/wms/MaterialShortageView.vue'),
  '/wms/stock-dwell': () => import('@/views/wms/StockDwellView.vue'),
  '/wms/outbound-routing': () => import('@/views/wms/OutboundRoutingView.vue'),
  // ───── WMS Core 補完 ─────
  '/wms/location': () => import('@/views/wms/LocationListView.vue'),
  // ───── Phase WM-3 後続実装予定（占位） ─────
  '/wms/product-inbound':      () => import('@/views/wms/ProductionInboundView.vue'),
  '/wms/shipping-order-list':  () => import('@/views/wms/OutboundOrderListView.vue'),
  '/wms/shipping-order':       () => import('@/views/wms/OutboundOrderView.vue'),
  '/wms/picking':              () => import('@/views/wms/PickingWorkView.vue'),
  '/wms/packaging':            () => import('@/views/wms/PackingShipView.vue'),
  // ───── Phase WM-5 拡張機能 ─────
  '/wms/inspection':           () => import('@/views/wms/QcInspectionView.vue'),
  '/wms/rma':                  () => import('@/views/wms/RmaView.vue'),
  '/wms/rma-applications':     () => import('@/views/wms/RmaFormalApplicationsView.vue'),
  '/wms/rma-applications/native-v1': () => import('@/views/wms/RmaApplicationsView.vue'),
  '/wms/expiry':               () => import('@/views/wms/ExpiryView.vue'),
  '/wms/lot-trace':            () => import('@/views/wms/LotTraceView.vue'),
  '/wms/kit':                  () => import('@/views/wms/KitView.vue'),
  '/wms/slotting':             () => import('@/views/wms/SlottingView.vue'),
  '/wms/replenish':            () => import('@/views/wms/ReplenishView.vue'),
  '/wms/cross-dock':           () => import('@/views/wms/CrossDockView.vue'),
  // ───── Phase WM-6 業界特化（占位） ─────
  '/wms/paper-roll':           () => import('@/views/wms/PaperRollView.vue'),
  '/wms/remnant':              () => import('@/views/wms/RemnantView.vue'),
  '/wms/plate-mold': () => import('@/views/wms/PlateMoldView.vue'),
  '/wms/plate-mold-stock':     () => import('@/views/wms/PlateMoldView.vue'),
  '/wms/ink-lot':              () => import('@/views/wms/InkLotView.vue'),
  '/wms/pallet':               () => import('@/views/wms/PalletView.vue'),
  '/wms/vmi':                  () => import('@/views/wms/VmiView.vue'),
  '/wms/sample-stock':         () => import('@/views/wms/SampleStockView.vue'),
  // ───── Phase WM-7 連携（占位） ─────
  '/wms/mobile-task':          () => import('@/views/wms/MobileTaskView.vue'),
  '/wms/wcs-task':             () => import('@/views/wms/WcsTaskView.vue'),
  '/wms/carrier':              () => import('@/views/wms/CarrierView.vue'),
  '/wms/iot-monitor':          () => import('@/views/wms/IotMonitorView.vue'),
  // ───── Phase WM-8 帳票（占位） ─────
  '/wms/report-center':        () => import('@/views/wms/ReportCenterView.vue'),
  // ── Space 空間管理（波2 P0）─────────────────────────────
  '/space/home': () => import('@/views/space/SpaceHomeView.vue'),
  '/space/control-tower': () => import('@/views/space/control-tower/ControlTowerLandingView.vue'),
  '/space/site': () => import('@/views/space/master/SpaceSiteView.vue'),
  '/space/floor': () => import('@/views/space/master/SpaceFloorView.vue'),
  // ── Space 波3 生命周期 ─────────────────────────────
  '/space/code-rule': () => import('@/views/space/lifecycle/SpaceCodeRuleView.vue'),
  '/space/publish': () => import('@/views/space/lifecycle/SpacePublishManagementView.vue'),
  '/space/location-publish': () => import('@/views/space/lifecycle/SpacePublishView.vue'),
  '/space/events': () => import('@/views/space/lifecycle/SpaceEventsView.vue'),
  '/space/ai-admin': () => import('@/views/space/admin/SpaceAiAdminView.vue'),
  '/space/planning': () => import('@/views/space/planning/SpacePlanningScenarioView.vue'),
}

const menuPaths = new Set<string>(registeredMenuPaths)
const workspaceDetailsRoute: RouteRecordRaw = {
  path: 'workspace/metrics/:metricKey',
  name: 'workspace-metric-details',
  component: () => import('@/views/dashboard/WorkspaceMetricDetailView.vue'),
}

// 静态路由：登录页 / Layout壳子 / 独立窗口
const staticRoutes: RouteRecordRaw[] = [
  // ── OA Phase B 旧路由重定向（菜单条目可能仍为 /wf/*；redirect 确保无论何时均自动跳转至信箱）──
  { path: '/wf/todo',            redirect: '/oa/inbox' },
  { path: '/wf/my-applications', redirect: '/oa/inbox' },
  {
    path: '/login',
    name: 'login',
    component: () => import('@/views/LoginView.vue')
  },
  // S类 T9 强制改密页：顶层静态路由，不走 layout/menus，token 失效/强制改密时始终可达，
  // 且不被 addDynamicRoutes/resetRoutes 重建擦除。standalone 守卫=有 cp6_authed 即放行。
  {
    path: '/sys/change-password',
    name: 'change-password',
    component: () => import('@/views/pms/ChangePasswordView.vue'),
    meta: { standalone: true, title: '修改密码' }
  },
  // S类 #3 SSO T9 落地屏：standalone，回调 302 落地后由 JS 同站 XHR 拉 profile 写登录态。
  // 进入时尚无 cp6_authed（profile 才置），故守卫需对 /sso/landing 放行（见 beforeEach）。
  {
    path: '/sso/landing',
    name: 'sso-landing',
    component: () => import('@/views/pms/SsoLandingView.vue'),
    meta: { standalone: true, title: 'SSO' }
  },
  // S类 #2 2FA T9 登录第二因素屏：standalone，登录态尚未建立（cp6_authed 未置），
  // 由后端 pending cookie(cp6_2fa) 承载，验证成功后本屏自行置 cp6_authed + 进首页。
  // 守卫见 beforeEach：对这两条路径无条件放行（与 /sso/landing 同）。
  {
    path: '/sys/2fa-challenge',
    name: '2fa-challenge',
    component: () => import('@/views/pms/TwoFactorChallengeView.vue'),
    meta: { standalone: true, title: '双因素验证' }
  },
  {
    path: '/sys/2fa-enroll',
    name: '2fa-enroll',
    component: () => import('@/views/pms/TwoFactorEnrollView.vue'),
    meta: { standalone: true, title: '设置双因素认证' }
  },
  // 独立窗口（popup）模式：不走 LayoutView，没有侧边栏/头部
  {
    path: '/estimate-calc/window',
    name: 'estimate-calc-window',
    component: () => import('@/views/erp/EstimateCalcView.vue'),
    meta: { standalone: true, title: '見積計算書' }
  },
  {
    path: '/quotation/window',
    name: 'quotation-window',
    component: () => import('@/views/erp/QuotationView.vue'),
    meta: { standalone: true, title: '御見積書' }
  },
  {
    path: '/product/window',
    name: 'product-window',
    component: () => import('@/views/erp/ProductMasterView.vue'),
    meta: { standalone: true, title: '製品マスタ' }
  },
  {
    path: '/order/window',
    name: 'order-window',
    component: () => import('@/views/erp/OrderEntryView.vue'),
    meta: { standalone: true, title: '受注入力' }
  },
  {
    path: '/business-partner/window',
    name: 'business-partner-window',
    component: () => import('@/views/erp/BusinessPartnerView.vue'),
    meta: { standalone: true, title: '取引先マスタ' }
  },
  {
    path: '/oa/designer/window',
    component: () => import('@/views/DetachedWorkspaceView.vue'),
    meta: { standalone: true, title: '流程设计器' },
    children: [
      {
        path: '',
        name: 'oa-designer-window',
        component: () => import('@/views/oa/designer/DesignerView.vue'),
      },
    ],
  },
  {
    path: '/wf/form-designer/window',
    component: () => import('@/views/DetachedWorkspaceView.vue'),
    meta: { standalone: true, title: '表单设计器', detachedInset: true },
    children: [
      {
        path: '',
        name: 'wf-form-designer-window',
        component: () => import('@/views/wf/designer/FormDesigner.vue'),
      },
    ],
  },
  {
    path: '/wf/flow-designer/window',
    component: () => import('@/views/DetachedWorkspaceView.vue'),
    meta: { standalone: true, title: '流程设计器（旧）', detachedInset: true },
    children: [
      {
        path: '',
        name: 'wf-flow-designer-window',
        component: () => import('@/views/wf/designer/FlowDesigner.vue'),
      },
    ],
  },
  // MES Control Tower 全屏大屏（独立路由、Layout 無し）
  {
    path: '/mes/control-tower/standalone',
    name: 'mes-control-tower-standalone',
    component: () => import('@/views/mes/ControlTowerView.vue'),
    meta: { standalone: true, title: 'MES Control Tower' }
  },
  // Space 编辑器全屏（独立路由、无侧边栏；floorId 来自路由参数）
  {
    path: '/space/editor/:floorId',
    name: 'space-editor',
    component: () => import('@/views/space/editor/FloorEditor.vue'),
    meta: { standalone: true, title: 'Space 编辑器' }
  },
  // Space Design V1 项目入口（显式创建 Blank Draft 与 Floor shell 后进入统一工作台）
  {
    path: '/space/design/sites/:siteId/start',
    name: 'space-design-start',
    component: () => import('@/views/space/editor/SpaceDesignStartView.vue'),
    meta: { standalone: true, title: 'Space Studio' }
  },
  // Space Design V1 底图（独立路由；只消费 Design Revision，不读取 Legacy UnderlayImage URL）
  {
    path: '/space/design/:versionId/floors/:floorLogicalId/underlay',
    alias: '/space/design/:versionId/floors/:floorLogicalId/editor',
    name: 'space-design-underlay',
    component: () => import('@/views/space/editor/DesignUnderlayView.vue'),
    meta: { standalone: true, title: 'Space Design V1 底图' }
  },
  // Space 3D 浏览器全屏（独立路由、无侧边栏；siteId 来自路由参数，floorId 可选 query）
  {
    path: '/space/viewer/:siteId',
    name: 'space-viewer',
    component: () => import('@/views/space/viewer/FloorViewer.vue'),
    meta: { standalone: true, title: 'Space 3D 浏览器' }
  },
  // Space 3D 全层叠视图（独立路由、无侧边栏；siteId 来自路由参数）
  {
    path: '/space/stacked/:siteId',
    name: 'space-stacked',
    component: () => import('@/views/space/stacked/StackedViewer.vue'),
    meta: { standalone: true, title: 'Space 3D 全层叠视图' },
  },
  {
    path: '/space/control-tower/:siteId',
    name: 'space-control-tower',
    component: () => import('@/views/space/control-tower/SpaceControlTowerView.vue'),
    meta: { standalone: true, title: 'Space Control Tower', permission: 'space-control-tower:view' },
  },
  {
    path: '/menu-designs',
    name: 'menu-designs',
    component: () => import('@/views/pms/MenuDesignVariantsView.vue'),
    meta: { standalone: true, title: '菜单管理 UI 方案' }
  },
  {
    path: '/flow-designs',
    name: 'flow-designs',
    component: () => import('@/views/oa/designer/FlowDesignVariantsView.vue'),
    meta: { standalone: true, title: '流程设计器 UI 方案' }
  },
  {
    path: '/',
    name: 'layout',
    component: () => import('@/views/LayoutView.vue'),
    children: [workspaceDetailsRoute]
  }
]

const router = createRouter({
  history: createWebHistory(import.meta.env.BASE_URL),
  routes: staticRoutes
})

// 标记是否已加载过动态路由
let dynamicRoutesAdded = false

// S类 #5 平台区路由（带外，不依赖 Sys_Menu）：始终作为 layout 子路由挂载，
// 由 beforeEach 守卫（isPlatformAdmin）+ 后端 [RequirePlatformAdmin] 双重把关访问。
const platformRoutePaths = [
  '/platform/tenant',
  '/platform/admin',
  '/platform/impersonation',
  '/platform/audit',
  '/platform/gdpr'
]
function platformChildren(): RouteRecordRaw[] {
  return platformRoutePaths.map(p => ({
    path: p.replace(/^\//, ''),
    name: p.replace(/^\//, ''),
    component: viewModules[p]
  })) as RouteRecordRaw[]
}

// Internal child pages are not menu entries; their parent pages navigate to them.
const internalSubRoutePaths = [
  '/oa/form-initiate',
  '/space/location-publish',
  '/fin/master/accounts',
  '/fin/fx/rates',
  '/fin/fx/restore',
  '/fin/master/supplier-banks',
  '/fin/master/tax-codes',
  '/fin/master/cost-centers',
  '/business-partner/workspace'
]
function internalSubChildren(): RouteRecordRaw[] {
  return internalSubRoutePaths.map(p => ({
    path: p.replace(/^\//, ''),
    name: p.replace(/^\//, ''),
    component: viewModules[p],
    props: p === '/fin/fx/restore' ? { restorePage:true } : p === '/fin/master/cost-centers' ? { initialKind:'center' } : p === '/fin/master/supplier-banks' ? { initialKind:'bank' } : undefined,
    meta: p === '/business-partner/workspace' ? { permission: 'erp-business-partner:profile-query' } : undefined
  })) as RouteRecordRaw[]
}

/**
 * 根据菜单列表动态添加路由
 * menus 格式: [{ id, menuName, routePath, icon, parentId, orderNo }]
 */
export function addDynamicRoutes(menus: any[]) {
  // 先找到有 routePath 的菜单
  const seenRoutePaths = new Set<string>()
  const routeMenus = menus.filter(m => {
    const routePath = m.routePath as string | undefined
    if (!routePath || !menuPaths.has(routePath) || !Object.hasOwn(viewModules, routePath) || seenRoutePaths.has(routePath)) return false
    seenRoutePaths.add(routePath)
    return true
  })

  // 第一个有效路由作为默认跳转
  const firstRoute = routeMenus[0]?.routePath || '/login'

  // 更新 layout 的 redirect 为第一个有效页面
  // 通过添加一个带 redirect 的新 layout 路由来覆盖
  router.removeRoute('layout')
  router.addRoute({
    path: '/',
    name: 'layout',
    component: () => import('@/views/LayoutView.vue'),
    redirect: firstRoute,
    children: [
      ...routeMenus.map(menu => ({
        path: menu.routePath.replace(/^\//, ''),
        name: menu.routePath.replace(/^\//, ''),
        component: viewModules[menu.routePath],
        meta: menu.routePath === '/erp/integration-ops' ? { permission: 'integration-ops:query' } : undefined,
        props: menu.routePath === '/dashboard' ? { scoped: true }
          : menu.routePath === '/menu' ? { versionedOnly: true } : undefined
      })) as RouteRecordRaw[],
      workspaceDetailsRoute,
      // S类 #5 带外平台区：始终挂载（菜单不含，靠守卫 + 后端把关）
      ...platformChildren(),
      // Internal child pages stay mounted even though they are absent from Sys_Menu.
      ...internalSubChildren(),
      ...schedulingRoutes,
      { path: 'plm/engineering-iteration/:iterationId/candidates', name: 'plm/iteration-candidates', component: () => import('@/views/plm/IterationCandidatesView.vue'), props: true, meta: { permission: 'plm-engineering-iteration:query' } },
      { path: 'plm/controlled-document/:documentId', name: 'plm/document-review-detail', component: viewModules['/plm/controlled-document']!, props: route => ({ documentId: route.params.documentId, reviewSubmission: typeof route.query.submission === 'string' ? route.query.submission : undefined }), meta: { permission: 'plm-controlled-document:query' } },
      { path: 'plm/requirement-set/:requirementSetId', name: 'plm/requirement-set-review-detail', component: viewModules['/plm/requirement-set']!, props: route => ({ requirementSetId: route.params.requirementSetId, reviewSubmission: typeof route.query.submission === 'string' ? route.query.submission : undefined }), meta: { permission: 'plm-requirement-set:query' } },
      { path: 'wms/location-rule/:id/review', name: 'wms/location-rule-review', component: viewModules['/wms/location-rule-review']!, meta: { permission: 'wms-location-rule:query' } },
      { path: 'wms/location/:id/rules', name: 'wms/location-rules', component: viewModules['/wms/location-rules']!, meta: { permission: 'wms-location-rule:query' } },
      { path: 'wms/location/:id/controls', name: 'wms/location-controls', component: viewModules['/wms/location-controls']!, meta: { permission: 'wms-location:query' } },
      { path: 'wms/warehouse/:id/location-drafts', name: 'wms/location-drafts', component: viewModules['/wms/location-drafts']!, meta: { permission: 'wms-location:query' } },
      { path: 'wms/warehouse/:id/hierarchy', name: 'wms/location-hierarchy', component: viewModules['/wms/location-hierarchy']!, meta: { permission: 'wms-warehouse:query' } },
      { path: 'wms/warehouse/:id/rule-references', name: 'wms/location-rule-references', component: viewModules['/wms/location-rule-references']!, meta: { permission: 'wms-warehouse:query' } },
      { path: 'wms/warehouse/:id/clock-policy', name: 'wms/warehouse-clock', component: viewModules['/wms/warehouse-clock']!, meta: { permission: 'wms-warehouse:query' } },
      { path: 'wms/warehouse-drafts', name: 'wms/warehouse-drafts', component: viewModules['/wms/warehouse-drafts']!, meta: { permission: 'wms-warehouse:query' } },
      { path: 'wms/rma-applications', name: 'wms/rma-applications', component: viewModules['/wms/rma-applications']!, meta: { permission: 'wms-rma:query' } },
      { path: 'wms/rma-applications/native-v1', name: 'wms/rma-applications/native-v1', component: viewModules['/wms/rma-applications/native-v1']!, meta: { permission: 'wms-rma:query' } },
      { path: 'wms/plate-mold', name: 'wms/plate-mold', component: viewModules['/wms/plate-mold']!, meta: { permission: 'wms-plate-mold:query' } },
      { path: 'plm/tool-specifications', name: 'plm/tool-specifications', component: viewModules['/plm/tool-specifications']!, meta: { permission: 'plm-tool-specification:query' } },
      { path: 'erp/plate-mold-sources', name: 'erp/plate-mold-sources', component: viewModules['/erp/plate-mold-sources']!, meta: { permission: 'erp-plate-mold:query' } },
      { path: 'erp/time-unit-bases', name: 'erp/time-unit-bases', component: viewModules['/erp/time-unit-bases']!, meta: { permission: 'erp-uom-profile:query' } },
      ...(['MACHINE', 'WORK_CENTER'] as const).map(kind => {
        const path = kind === 'MACHINE' ? 'mes/machine-capabilities' : 'mes/work-center-capabilities'
        return { path, name: path, component: viewModules['/' + path]!, props: { kind },
          meta: { permission: (kind === 'MACHINE' ? 'mes-machine' : 'mes-work-center') + ':query' } }
      }),
      ...(['MACHINE', 'WORK_CENTER'] as const).map(kind => {
        const path = kind === 'MACHINE' ? 'mes/machine-sources' : 'mes/work-center-sources'
        return { path, name: path, component: viewModules['/' + path]!, props: { kind },
          meta: { permission: (kind === 'MACHINE' ? 'mes-machine' : 'mes-work-center') + ':query' } }
      })
    ]
  })

  dynamicRoutesAdded = true
}

/**
 * 重置路由（退出登录时调用）
 */
export function resetRoutes() {
  dynamicRoutesAdded = false
  // 移除 layout 下的所有子路由
  router.removeRoute('layout')
  router.addRoute({
    path: '/',
    name: 'layout',
    component: () => import('@/views/LayoutView.vue'),
    children: [workspaceDetailsRoute]
  })
}

// 路由守卫
let navigationGeneration = 0
router.beforeEach(async (to) => {
  const navigation = ++navigationGeneration
  // T9：登录态信号由 httpOnly token 改为非敏感标志 cp6_authed（JS 读不到 httpOnly token）
  const authed = localStorage.getItem('cp6_authed')

  // 1. 去登录页，放行
  if (to.path === '/login') {
    return true
  }

  // 1b. SSO 落地屏：回调后此刻尚无 cp6_authed（落地页调 profile 才置），须无条件放行，
  //     由落地页自行拉 profile 写登录态/或显错误回登录。
  if (to.path === '/sso/landing') {
    return true
  }

  // 1c. #2 2FA 登录第二因素屏：密码已通过但 auth cookie 未签发（仅 pending cookie cp6_2fa），
  //     故此刻无 cp6_authed，须无条件放行；验证成功后由屏内自行置 cp6_authed 进首页。
  if (to.path === '/sys/2fa-challenge' || to.path === '/sys/2fa-enroll') {
    return true
  }

  // 2. 没有登录态，跳登录
  if (!authed) {
    return '/login'
  }

  // 2b. S类 #5 带外平台区守卫（UX 层）：非平台超管访问 /platform/* → 回首页。
  //     真闸门在后端 [RequirePlatformAdmin]（claim 快判 + DB 回查 + imp 期拒）。
  if (to.path.startsWith('/platform/') && !usePlatformStore().isPlatformAdmin) {
    return '/'
  }

  // 3. 强制改密：登录态下若 mustChangePwd，除改密页自身外一律拦到改密页（避免死循环）
  if (
    localStorage.getItem('cp6_mustChangePwd') === '1' &&
    to.path !== '/sys/change-password'
  ) {
    return '/sys/change-password'
  }

  const requiredPermission = to.meta?.permission as string | undefined
  const permissions = usePermissionStore()
  // Ordinary Owner pages also need their current actions before setup/onMounted.
  // The password-change screen is usable with its restricted session alone.
  if (to.path !== '/sys/change-password') {
    const stamp = identityStamp()
    try {
      await requireReadableAuthentication()
      requireIdentity(stamp)
      if (!permissions.loaded) await permissions.loadMyActions()
      requireIdentity(stamp)
    }
    // An obsolete guard must not redirect over a newer identity's navigation.
    // A still-current initial navigation resolves to login so bootstrap can mount.
    catch { return navigation === navigationGeneration ? '/login' : false }
  }
  if (requiredPermission && !permissions.has(requiredPermission)) return '/'

  // 4. 独立窗口（popup）/ 改密页（standalone）：有登录态即可，不依赖动态菜单
  if (to.meta?.standalone) {
    // i18n 命名空间在后台预取；翻译接口波动不能阻塞页面导航。
    prefetchNamespacesForPath(to.path)
    return true
  }

  // 5. 有登录态但还没加载动态路由（页面刷新的情况）
  if (!dynamicRoutesAdded) {
    const menusStr = localStorage.getItem('menus')
    if (menusStr) {
      const menus = JSON.parse(menusStr)
      addDynamicRoutes(menus)
      // 重新导航到目标页面（因为路由刚添加，需要重新匹配）
      return { ...to, replace: true }
    } else {
      return '/login'
    }
  }

  // 6. 路由已加载：立即放行，并在后台预取对应的 i18n 命名空间。
  prefetchNamespacesForPath(to.path)
  return true
})

export default router
