# WP10-45 仓储分析交付

## 边界和读法

DEV-3 在 codex/wp10-45 的本地实现，基线 db4df64a8768a9d5cc97b3a13918a5a98f9b5bb3。规格为 task-definitions.json 的 WP10-45、WMS-ANALYTICS-01 及 R1 的 ROOT-X3-X4-ABC-01。上游验收分工见 [WP10-44](../WP10-44/DELIVERY.md)。本次仅核对本机候选。未推送、未建 PR、未运行 Actions、未改台账和席位。

在报表中心的固定库存报表选择“仓储分析”，输入有权读取的库存池。保留原来三种时间模式、完整用途、原编号和导出流程。要看某个历史月末，选择当时已知并给出原快照和业务截止时点，或选择更正后重算并载入准确用途。页面时间输入为 UTC，月界和日差使用各仓站点日历。原始编号可按原时间精度查回。按当前权限显示原结果，不重查今天的余额或重算历史排名。

|入口和写者|改动及保持的合同|
|---|---|
|ReportCenterController.Analytics 的 analytics-v1/reports、scope、contexts、resolve、retire、resume、exports、download|沿用严格 JSON、原号、no-store 与当前授权。新增 definition 值 WAREHOUSE_ANALYTICS/2，不新增请求字段、路由和豁免。原 STOCK_POSITION/1 不带 analysis 或 occurrence 字段，原快照不升级。|
|ReportAnalyticsOwnerV1 与 ReportAnalyticsOwnerV1.Analysis|复用已提交的意图、Stock 原生向量、全部来源页及原快照。披露通过后才在发布事务补读已锚定的发生叶子。计算结果、来源、运营卡、游标和摘要随同一原件写入。读取、续办、导出和下载均经 Authorized。|
|ReportAnalyticsOwnerV1.Export|JSON 保留完整 analysis，CSV 沿用安全查看列和原值 JSON，分条保存分析定义、日历、月报、等级、原根和桥健康。制品回执的行数沿用库存位置行数，区间数见 totalRanges。下载校验原件、当前授权、制品摘要及到期时间。|
|ReportCenterService、ReportCenterService.Owner、ReportCenterController 和 ReportCenterView 原入口|库存、流水、原月报、ABC、呆滞和旧 CSV 未改。PostgreSQL 原聚合和无快照导出继续按既有响应拒绝。原展示不作为本次分母。|
|StockDwellService、AbcClassifier、SlottingAbcV1|旧观察及共享分类保持原语义，SLOT_PREFIX_LT_V1 仍由 SLOT 独立采用。报表不下发货位调整、补货、调账或补偿。|

没有迁移、权限种子、新表、触发器、注册或额外后台任务。报表写入仅沿用 cp6_main_owner_v1.operations 和 Stock 读取切点的 source_cuts。生产未接入的桥事件与 Finance 估值保持未知。运营卡只在 CURRENT 冻结，历史四卡保持 HISTORY_UNAVAILABLE。

## 固定口径和来源

|指标|时点、版本、分母及缺证|
|---|---|
|共同范围|WAREHOUSE_ANALYTICS/2 下 REQUESTED_POOLS 为完整请求池集合，最多 200 池。库存原明细上限为 20000（StockSourceFactsV1.Limit），Stock 超限返回 STOCK_SOURCE_LIMIT，报表登记按 REPORT_LIMIT 处理。100000 只用于桥事件和运营卡单头。Stock 用 WMS-STOCK-QUERY-1、STK-SOURCE-CUT/1、原 cutId、内容摘要、各池向量及当前用途。ORIGINAL_KNOWN 用原向量筛有效腿，RESTATED 取较晚知识的有效重述。只在来源页齐全后计算。页面每页最多 100 个位置、100 条依据和 100 段，合计和排序先于分页。|
|月报|SITE_MONTH_TO_DATE 按各仓实际时区与日历修订，从当地月首零点到业务截止，次月零点归下月。按池保产品、货主、基本单位和版本。期初加本期入库，减本期出库，再加有符号调整，核对期末。调拨净额和退货是解释列，不能再加一次。历史缺控制不填今日分配、Free 或估值。差异保原因与原腿。|
|其中退货|只计当月正向、非更正的库位腿。已证实的 RETURN 计退货。客户退货无原流水时，WMS-IN-01 按 RECEIPT 收货，须核原计划的 RMA_RECEIPT 来源、执行键、发生叶和过账类型。普通收货不计退货，冲正单列调整，退货不进入出库发生。正向腿缺少可核实的过账原件时，该池退货为未知，原因 RETURN_SOURCE_UNKNOWN，保留可核实的入库合计和期末。|
|实际发生|仅匹配本租户、主体、环境、同一 pg_snapshot 可见的已提交库位流水，核原 Owner、原号、行号和结果摘要。STK-SOURCE-EXECUTION-1 的 REAL SHIP、CONSUME 按 Producer 和原发生键去重，保留发生及效果摘要，拆腿不重复计次。排除 DEMO、MOVE、预留、冲销份额和仅在途调拨。真实退货另列。原账关系缺失不取绝对值，不能对可见子集排名。|
|ABC|数量按货主类别、货主编码、基本单位、版本分区，频次跨单位。完整时按得分降序，再按产品所属方及稳定编号以 ordinal 排序，不用数量破同频。分母不完整时按产品编号、所属方排列，隐藏得分和名次。业务截止前无任何账腿且数量已证为零的池保留全零月报行，不参与产品和分组完整性判断。数量未知的池仍使分母不完整。END_CUMULATIVE_LE_V1 用放大八位的整数交叉比较，末项累计不超过 80% 属 A、不超过 95% 属 B，其余 C。零分 NO_ACTIVITY，零分母 NO_DATA，负净或缺证无名次。|
|库龄、停留和呆滞|从有效库位腿和逐段冲正还原 Root 半开区间。按原根和池核唯一位置与数量守恒，缺原入管、未来异常单列。ORIGINAL_RECEIPT 从首次入管算 0–30、31–60、61–90、超过 90 天。LOCATION_DWELL 单独按进入当前位置算。PHYSICAL_HANDLING、DEMAND_CONSUMPTION 各以原入管与该段最后适用活动较晚者为基准，站点日差达到 90 天入选。其他根、其他范围的活动不刷新本段。|
|桥健康|仅 CURRENT，UTC 创建窗口为 [库存观察前 30 天，库存观察)，INT-OPS/1 的独立状态切点。运输和应用分别按窗口内完整去重事件集，业务按业务键集合和无矛盾的完整回执。仅 SUCCESS 计业务成功，SKIPPED、COMPENSATED 不算。FAILED 单独计队列，待处理、在途、死信、应用未知分开。最近 10 条样本不当分母。未提供或不完整时相应轴为 UNKNOWN。只读接口没有重放、补偿或跳转。|
|其他卡与金额|OPS-CARDS-1 继承仓库完整单头和各站点当地日期，待审批是未结盘点子集。卡片读权或日历缺失逐项标原因。未采用 Finance 估值时金额与币种均为空，数量证据独立。跨来源只声明 NATIVE_FRONTIERS_ONLY。|

## 权限与事务

ReportAnalyticsOwnerV1.cs 的 Run、RequireMembers、Disclose、CheckRequest、Authorized 共同执行。根事务由 OperationsOwnerV1 执行，IAM 在业务表和主数据锁之前取得，提交前重新核对主体、租户有效期、权限版本、组织版本、来源字段和范围。只读也使用此授权门。下面的表是隔离库用到的权限对照，非生产授权脚本。

|入口|动作、锁、查询和写入|
|---|---|
|全部入口，包括 scope、contexts、核对、续办和查回|wms-report-center 的 query、analytics.aggregate、analytics.evidence，OwnerCd 可读，wms-stock 的 query。无可读池先返回同形 404。按主体、环境、租户分隔原件。公共授权与表锁见后表。|
|登记、resolve、retire、resume|按操作号查已提交原件及 retired，先披露后比较。历史另核 analytics.history。指定用途校验原 Context、动作、用途、需求、技术引用、评估和池。原报表回读再过原来源门。登记、封号或保存请求需要 operations INSERT。核对与登记共用 Prepare 和 PrepareExport。|
|取数与发布|Stock 读取前先校验池、范围、用途，读取精确全页。新切点写 source_cuts，回读只取原件。发布再核原意图，库存全部关联流水、专业原件和字段。新指标绑定原切点与已授权发生。当前运营卡按来源 query、Scope 5 和整仓权限逐项核。日历须 space-site query、Scope 5、有效唯一映射和配置版；站点表 SHARE。桥由独立只读提供者核本人、租户、仓库、窗口和原件，提交前再验。快照 INSERT 与状态、摘要一次提交。|
|查询原快照、游标、原号恢复|只用已提交原件。已冻结单头、可见仓、站点、专业来源、桥和正式排名范围随每次输出重核。动作或对象无权同 404。权限版本改变时旧游标失效。|
|导出、续办、回执、下载|额外核 export，原报表授权与每个原来源同样复验。两笔事务分别写导出意图和完整制品。下载核原编号、摘要、格式、期限、字节散列。没有静态链接。|

|权限组成|最小核对范围及条件|
|---|---|
|模式与函数|USAGE 及逐表授权由 ReportAnalyticsMemberPostgreSqlTests.cs 中的隔离组给纯成员继承。cp6_authentication_v1.acquire() 调用 cp6_platform_admin_guard_v1.acquire()，根表 SELECT、UPDATE(revision)。本隔离库走 Main 原生上下文，不使用独立租户登录目录。内置 pg_current_xact_id、pg_current_xact_id_if_assigned、pg_current_snapshot、pg_visible_in_snapshot、pg_xact_status、statement_timestamp、convert_from、unnest 和 JSON 操作使用 PostgreSQL 内置权限。|
|身份与组织|cp6_authentication_v1.identity_admission_revisions、cp6_scope_authorization_v1.environment、cp6_operations_owner_v1.department_mappings SELECT。Sys 用户、租户、角色、用户角色、菜单、角色菜单、菜单动作、角色动作、数据范围、字段权限、部门表见下方实际名单。部门范围在非本人且非全域时按健康部门递归和对象映射筛选。|
|业务与主数据|OperationsOwnerV1.GraphTableNames 返回的业务表在写事务按 SHARE ROW EXCLUSIVE、读事务按 SHARE，主数据 SHARE，按固定顺序。隔离成员组有 SELECT 和 UPDATE 以满足表锁。public."Space_Site" 同样按 SHARE。实际 SQL 不用这些权限调账。|
|Stock|cp6_stock_return_v1.movement_sequences、cp6_stock_posting_v1 的 executions、pool_writes、root_legs、root_identities、legs、line_effects、action_results、results、control_ranges、claim_spends 读取。cp6_stock_posting_v1.source_cuts 与 cp6_main_owner_v1.operations SELECT、INSERT。前者不变触发器只针对修改、删除、截断，本卡不调用。未新增 SQL 函数。专业来源替身没有生产数据库权限。|
|退货过账依据|仅对已披露的 WMS-IN-01 流水，按租户与原计划号读取 cp6_stock_return_v1.plans 的 tenant_id、plan_id、body 三列。用 has_column_privilege 核 SELECT，按原库存快照核已提交的 POSTING 执行，并排除本事务。缺读权时新计算不补发生依据。已含该依据的快照在发布、回读、导出及下载时重核读权和提交终检，撤权同 404。隔离用例只给测试组授权，未改变生产授权。|

实测模型映射的 public 表名如下，取自成员用例的 WP1045_ACL 输出。测试在取锁前切换普通成员会话，授权均给继承组，分别核回读和撤组。

- 业务表包括 M_Machine、T_DefectRecord、T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_MachineDowntime、T_MaterialShortage、T_MesSequence、T_OeeDaily、T_Order、T_OrderDetail、T_OrderMaterial、T_OrderProcess、T_OrderProcessNote、T_OutboundOrder、T_OutboundOrderDetail、T_ProductionResult、T_QcInspection、T_QcInspectionItem、T_QualityInspection、T_QualityInspectionItem、T_ShippingPackage、T_Stock、T_StockTake、T_StockTakeDetail、T_StockTransaction、T_WmsSequence、T_WorkOrder、T_WorkOrderMaterial、T_WorkOrderProcess。
- 主数据表包括 M_DefectCategory、M_GenericCode、M_InspectionTemplate、T_Location、T_OutboundRoutingRule、T_ProductMaster、T_ProductMaterial、T_ProductProcess、T_Warehouse、T_WmsRoleScope。
- 身份、菜单、字段、部门与范围包括 Sys_Users、Sys_Roles、Sys_Menus、Sys_Tenants、Sys_MenuAction、Sys_RoleMenus、Sys_UserRole、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope、Sys_Dept。

## 页面回执与原号

|比较对象|判定和缺字段处理|
|---|---|
|本人、租户与请求|身份戳、本地原件和报表定义随请求保存。UUID 按值比较。validInput 在两侧先核必需键、非空值、显式 null、用途四字段与时间精度，再比较完整正文。|
|返回快照|unpack 对整个服务端 data 核响应摘要，validPage 验操作号、原请求、切点、状态、行数和当前页。新定义要求 analysis，包括来源摘要、时点、阈值、分母语义、日期、区间及桥各轴。缺字段、空摘要、错误来源、矛盾状态或不合法数值不采纳。权威数量算法不在页面重写。|
|退货依据与月报|WMS-IN-01 的 occurrence 必须来自正向非更正库位腿。逐项核 schema、kind、mode、producer、sourceKind 及两个摘要，缺失、空值、错来源或类型不符均拒收。缺证时可不带 occurrence。若月报原因是 RETURN_SOURCE_UNKNOWN，则退货须为 null，分析原因须包含该码，其他数量须为有效值。|
|跨页|只允许 offset、nextCursor、本页 rows、evidence、analysis.ranges 随页变化。其余结构按原件比较。切换报表内容、时间模式、时间、库存池、原号、用途或身份同步作废在途显示。|
|导出与下载|validExport 逐项比对快照、格式、摘要、行数、字节数、到期时间。缺字段不认成功。下载校验字节数和散列。|
|草稿入口|手填池号、选入本页、切换定义或口径、修改截止或原报告、核对用途、恢复草稿、待查、身份重置统一由 useReportAnalytics 的 watch、invalidate、fillDraft、replaceable 和 clearRecord 管理。保留未决编号，另一个资源的草稿不被替换。|

下表同样适用于导出。证据为 ReportAnalyticsPanel.spec.ts 的“页面原操作恢复”“二轮核对与换号”“二轮原件及跨操作恢复”和 ReportAnalyticsR3.spec.ts 的并发、换人及待查场景，服务端见 WP1044_R1、R2、R3 对应回归。

|服务端答复|首次发送|已发未明或重试|
|---|---|---|
|登记前拒绝|保号，只读核对拒绝原因后改稿或原号重试|先核登记，原件未登记且本人确认结束后才换号|
|已登记、异体冲突|保原号核对，不自动改号|回读原件，不用异体覆盖|
|确认回滚|允许原号同体重试|已登记继续原请求，结果不明先查|
|暂时拒绝或 503|保号，核对后再办|同号查回，不能固化为终态|
|断线、关窗或回包损坏|发出前已保存，重挂先查|按身份隔离保留，不自动重发|
|404 或权限变化|不以 404 推断未登记，可移入待查|保号待权限恢复后再查，清受限显示|
|来源变化|拒绝旧权限或暂时失败时保号|读回确定拒绝才允许改稿，二次核对前不清号|
|过期|旧游标重查，制品失效后用有权快照另建|未明仍查原编号，不把过期当作未登记|

## 原验收逐条核对

下表中“月结”指 WP1045_month_abc_age_transfer_and_original_export，“成员”指 WP1045_member_publishes_recovers_exports_revocation_hides_original。算法用例在 CP6.Tests/ReportAnalyticsMetricsTests.cs，带 WP1045_ 前缀。WP1044 回归取自原 PostgreSQL 用例，运行范围见验证记录。

|原验收|本卡证据和边界|
|---|---|
|AC01|月结，发布前后核库存流水条数，原向量同源。接口只读桥窗口，无补偿、预留、检验和库存写入。|
|AC02|月结实账 100−30=70，成员用原号回读历史，Free 和金额保持未知。|
|AC03|月结及 WP1044_physical_100，调出、调入、在途、消耗和负调整分开。调拨后合计 50，故障副本区间重复不计为真实存量。|
|AC04|成员按上海时区 23:59:59.999 纳 100，次月 00:00 新入 10 排除。两种历史口径的入库和其中退货均为 100，原向量期末 100，较晚重述调整 −5、期末 95。月结联验两个站点日历，普通收货退货列为 0。|
|AC05|rank_complete_population_ties_occurrences_and_partitions 校验 800/150/50 与 80/95/100 分界。月结单品 100% 得 C，页面提示末项规则。R1 保留另一个 Owner 的独立算法。|
|AC06|月结以一次原发生拆三笔实际过账。rank_complete 校验 8/1/1、同频量反序、EA/KG 和货主与版本隔离。zero_negative_or_masked_never_rank、exact_correction_excludes_cancelled_shares_once 检查异常和冲销。|
|AC04、AC06 历史月末|WP1045_original_known_excludes_february_pool_from_january_abc 和 WP1045_restated_excludes_february_pool_from_january_abc 分别按原向量和重述核对。2 月 1 日才收货的丙池在 1 月月末为零，甲、乙出库 80 和 20，分母 100，依次为 A 和 C。incomplete_abc_orders_by_product 检查缺证排序，missing_positive_source 检查来源未知、数量不明和明确退回。|
|AC07|four_age_buckets 和 root_activity_ranges 分别核另一根昨天活动、同根拆段移动，搬动与消费两种阈值互不覆盖。只有有效实物腿进入活动。|
|AC08|four_age_buckets_100_and_foreign_root_movement 逐段核 10/45/75/120 天各 10/20/30/40。库龄段按池带回其单位，不做混合合计。|
|AC09|成员排除边界后新根。original_age_boundaries 和 root_activity_ranges 核未知、未来、四桶并存且余量守恒。|
|AC10|root_activity_ranges 的原龄 91 天、当前位置停留 1 天；月结用真实跨池移动核余额。|
|AC11|bridge_separate_receipts_manual_compensation_and_sample 和成员的模拟桥，运输 3/5、失败队列 1、业务缺证未知，应用独立。|
|AC12|同一桥用例核重复和矛盾回执、人工补偿不算成功、60 个事件与 10 条样本。没有补偿按钮或调用。|
|AC13|rank_complete 对 5010 个产品核全量分母。WP1044_committed_intent_only 对 102 池复核全页、完整导出和 5001 池明确超限。月结逐字比较 JSON 指标和页面原件。|
|AC14|WP1044_committed_intent_only、R1_restart、R1_rollback_failure、R2_late_original 核回包丢失、只读原号、同号恢复和互斥。成员复用原号不产生第二份快照。没有引入后台调度。|
|AC15|ReportAnalyticsPanel.spec.ts 的 WP1045、在途卸载、迟返、换身份和原件核对，ReportAnalyticsR3.spec.ts 的换页签及待查。未引入实时推送或轮询。|
|AC16|成员核数量已知、估值和币种缺证，ReportAnalyticsPanel 展开原切点和原生依据，导出保留 schema 和摘要域。|
|AC17|成员的当前专业披露、桥读权和数据库撤组，WP1044 的 HTTP 同体和原键跨租户、历史撤权、第二页撤权。跨域集中复验归 WP14-08。|
|AC18|WP1044_physical_100 的未采用 schema、formula_prefix 的 CSV 公式和控制字符。月结核指标 JSON、CSV 白名单和原值。|
|原文 145、172|WP1044_ops_cards、real_claim 和 as_known 的状态、独立失败、历史、MOVE/SHIP、上下文、回读及导出。实物和金额分轴。当前宿主无专业用途提供者时不能冒用空上下文重述。|

## 剩余出口

任务定义的六个直接下游均保留其自身联验。下表只列关联事项，不登记这些卡为完成。

|任务|后续联验|
|---|---|
|WP14-04|采购、检验、入库和供给闭环中的有效切点。|
|WP14-05|制造、领料、消耗和检验实际来源。|
|WP14-06|财务原义务、退货纠正和关账的真实来源，不以本报表代替 Finance 估值。|
|WP14-07|工程许可、OA 和 SPACE 采用后的真实站点来源。|
|WP14-08|跨域撤权、结果未知、迟到与恢复。|
|WP14-09|旧写者兼容、迁移与回退演练。|

SLOT 建议如需采用按 WP10-28 的独立决策执行。销售出库（SHIP）、生产消耗（CONSUME）、桥的完整业务回执和财务历史估值均未接入生产来源。隔离用例由专业来源替身提供出库、消耗依据，实际执行库存过账。尚未证明已有专卡承接全部接线。

### 复核后续项

1. 经在途的两步调拨已计入出入库量，但调拨净额未识别 TRANSIT_DISPATCH、TRANSIT_RECEIVE。业务入口接入前须补算两腿净额并验证守恒。
2. 采购收货后移库，只选货架池时，报表缺少原收货池的入管证据，库龄显示“来源未知”。可同时选入原收货池。后续提示应明确区分池未选入与原件缺日期。
3. 盘盈新建库存根时，现有实现以盘点日作为原入管日。生产盘盈来源接入前须确认该日期口径。

## DEV-4 第一轮返工验证

证据根为 D:/CP6-test-artifacts/WP10-45/r1-20261229T190218Z/。在指定接合头 c6b9b575 上改动。每步单独经 heavy-guard.ps1 串行执行，十项目 Release /m:2，后端测试使用 --no-build、--jobs 1、900 秒组限和 55952–55961 端口。

|证据|实际结果|
|---|---|
|build-red、unit-red、pg-red、ui-red|先加用例，构建成功。算法 3 项复现缺来源时误记为 0 或 10、缺证按得分排序。隔离库 3 项复现两种历史模式的 80、20 得分均为空和退货 100 误记为 0。页面按名称筛选 2 项，复现退货 0 和缺少原因译文。|
|build-candidate、unit、pg|候选构建 316 条警告、0 错误，改动文件无编译警告。ReportAnalyticsMetricsTests 20/20、WP1045 开头的 PostgreSQL 用例 5/5，均无跳过。成员用例撤去计划列读权后，含退货依据的历史快照与不存在同体，重新重述仍有入库 100、期末 95，仅退货未知。|
|sample.json、ui、ui-r3、ui-types|reportWarehouseSample.json 取自 pg-run/results/p001.trx 的 WP1045_SAMPLE，逐字核对序列化正文。ReportAnalyticsPanel 619/619、ReportAnalyticsR3 31/31，vue-tsc --build 退出 0。用真实返回检查入库和退货各 100，模拟缺证返回检查列值和原因。|

隔离库实际执行库存过账、RMA 收货与冲正、两种历史发布、权限切换和导出。出库审批、用途、日历、专业限制、桥和页面网络仍用测试资料。本轮未接生产来源，未做真实库操作、浏览器端到端、全量回归或接合后验证。原卡其余证据见下节。

## 原卡本机验证记录

证据根为 D:/CP6-test-artifacts/WP10-45/exec-20261229T163404Z/。每一步独立经 heavy-guard.ps1，HEAVY_WAIT 为 14400 秒。构建前和起库前核两盘余量。十项目清单在 WP1045.slnx。首次使用本地包缓存和空离线源，后两次使用 --no-restore。测试由 eng/development/run-cp6-tests.py 执行，PG18 隔离库，Release、--jobs 1、--no-build、--timeout-seconds 900。范围为 DEV-3 的 55850–55859 或 55860–55869。各次运行的筛选和实测见对应名称加 -run 的 partitions.json、summary.json、logs 及 results 下的 TRX。构建及前端命令退出见同名 json 和 log。

|证据|结果与输入|
|---|---|
|build-red、pg-red、ui-red|十项目 Release /m:2 成功。仅运行新增后端月结用例，p001.test.log 第 6 行为 REPORT_DEFINITION_CHANGED。单项前端红态 ui-red.log 第 12 行缺报表定义选择器，其余用例按名称过滤。|
|build-candidate|十项目 Release /m:2 通过，316 条警告、0 错误，修改文件无编译警告。|
|pg-analysis|2 条中月结通过。成员用例在建组时失败，日志第 6 行为 3F000。原因是测试误列了本隔离库不安装且原生报表不使用的 cp6_tenancy_v1。保留失败记录。|
|build-fixture1、pg-member1|仅去掉测试夹具中该模式与函数的授权。第 1 次测试修订重编通过，239 条警告、0 错误。只补测失败的成员用例，1/1 通过。原卡页面样本取自该次 TRX 内 WP1045_SAMPLE，返工后已更新。|
|unit|29/29，新指标算法、WmsReportCenterServiceTests、StockDwellServiceTests 和 WP1044_formula_prefix。使用 build-candidate。后续修改未改变这些算法或旧服务的输入，复用本次结果。|
|pg-regression、pg-recovery、pg-legacy|分别 7/7、10/10、4/4。现有固定报表、切点、恢复与撤权回归，原报表真实 HTTP、旧读和导出、库龄精度与范围。均使用 build-fixture1。|
|ui、ui-types|Vitest --maxWorkers=1 的 ReportAnalyticsPanel、ReportAnalyticsR3、ReportCenterOwner 共 658/658。vue-tsc --build cp6.web/tsconfig.json 退出 0。|
|build-audit-red、pg-audit-red|交付前自查补充 WP1045_versioned_audit_and_independent_utc_bridge。仅跑该新增例。p001.test.log 第 8–9、16 行复现导出登记、制品和报表封号误记旧版，缺站点日历还连带丢失了 UTC 运输率。|
|build-final、pg-final|审计沿用原定义，桥窗口独立核整仓读权。十项目 Release /m:2，316 条警告、0 错误。3/3 通过，含新增探针、新旧审计合同、月结和成员全程。修正未改变页面字段或既有组件样本。|
|pg-final-compat|5/5，在 build-final 上复验当时已知和重述、提交后丢回包与分页、导出后历史撤权、迟到请求与封号互斥、仓权撤销。其余既有回归复用以上相同输入的结果。|
|合计|unit、pg-regression、pg-recovery、pg-legacy、pg-final、pg-final-compat 的 TRX 有效通过记录 58 条，按测试名去重 53 项，组件 658 项，零跳过。pg-release-final.json 核本席所用端口无监听、测试目录无实例标记。未运行全量或其他工作包测试。|

真实调用包括 Main 事务与授权、库存数量过账、RMA、纠正、原账读取、固定切点、分析发布、重读、制品生成和下载。月结用例以隔离专业替身构造 REAL 合同的库存事实，原发生拆三笔各 10，实际执行库存过账。传入的审批、限制、仓库日历、桥事件与业务回执均为测试资料。用例的撤权、保存点、双连接和提交故障只在隔离环境执行。页面使用服务端序列化样本和模拟网络。没有接入真实业务库，没有做生产桥、Finance、真实专业来源、浏览器端到端或时序侧信道实测。旧入口未增加 DTO 字段，未另起独立主线进程对比新字段请求。
