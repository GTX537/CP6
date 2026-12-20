# WP10-30 补货规则、目标义务与多源建议

本卡交付 WMS-REP-01 建议、批量登记与来源需求提供侧。基线为 Main 的 `9ba10337757293a756b01412148d1b9ad606278b`。本卡不关闭目标。登记时库存、Claim 和派发均不变。

**BLOCKED。** 旧补货执行的公共库存锁计划在任何本卡业务写入之前就无法匹配当前迁移目录。建议、登记和恢复定向验证通过，旧执行交集不能签为通过。需总控先处理公共库存锁登记，暂停相应下游采用。

## 实际采用

- [任务定义](../../task-definitions.json)与 [WP10](../../task-plans/WP10.md#wp10-30) 的直接前置为 S01-02、S01-05、S02-00、WP02-10、WP02-13（含 WP02-13b）和 WP10-05。按主控核实的已合入版本使用 Main 租户、原生 PostgreSQL、当前权限、审计和库存切点。未使用其他分支草稿。
- 规则 Owner 在可信服务内通过 `ReplenishPlanningOwnerV1.AdoptBasisAsync` 交付已批准读本。版本从 1 递进，后版须匹配完整前版，规则同版不得更改内容。规则选择页不提供配置入口。读本包含准确地点、目标初始化、来源 Root 政策、容量换算、有效期及未到原件。客户端不能给出正式阈值、现量或可移量。模拟发布不能覆盖正式头。
- 使用 `StockOperationsService.Replenish.cs` 的同连接捕获和 WP10-05 的 `WMS-STOCK-QUERY-1`、`STK-SOURCE-CUT/1`。按映射地点发现原池，完整范围超出 200 池时拒绝。经普通库存读门获取 MOVE 用途的全部页，逐页校验摘要，逐根匹配 Site、产品、技术、货主与单位。当前限制与 HOLD 取区间并集排除，Claim 保留原身份。正式拣选位同时要求有效规则、可拣、未封锁、未隔离及初始化原件。无专业来源、旧原生水位、缺页或不明限制不能登记。
- `OperationsOwnerV1` 先取认证门、业务和主数据表锁，再按原 `ReplenishPlanningStoreV1.Fence` 锁当前观察和文档；该锁覆盖整批目标、现行义务、规则头和冻结计划。锁内重读原键、当前授权及范围，核完整输入、同一库存切点和所有来源。提交前经 `AtCommit` 再核授权、库位、库存向量及专业限制。主事务确认 40001 或 40P01 后才按原命令整笔重试。提交未知不改键。
- 沿用 `cp6_replenish_v1` 的观察、不可变文档、订单版本、唯一批次与分拆表、事件和原命令。新规则依据及来源需求分别使用 `rule-basis`、`source-demand` 文档。建议和登记同事务保存 `MainOwnerOperationJournalV1` 原正文、回执、对象和审计，登记同时写 REGISTERED 事件。本卡无外发指令，无新表、迁移或权限变更。历史原命令沿用既存摘要，未倒签新回执。
- `GET /api/wms/replenish/v1/orders/{id:guid}/source-demand` 返回已登记订单的原计划、义务、根区间和数量。查当前需求时复核版本、状态和来源资格。页面按登记拆分读取，`canDispatch=false`。原成功与当前能否派发分别表达。`GET /api/wms/replenish/v1/planning-operations/{key}` 仅恢复当前可披露的建议和批次。
- 隔离验收以模拟的批准规则、初始化、容量、外部未到目录及专业限制服务为输入。原生用例使用实际 Stock 过账、切点、限制计算、PG 事务、原命令和授权。生产不注册模拟提供者。正式 MASTER 发布方及各专业系统现场签发、真实业务数据和跨仓端到端采用均未实测。

## 写入口交集

| 路径 | 本卡处理 |
| --- | --- |
| ReplenishController、ReplenishService.Owner.cs:13–73 | 保留旧 Search、Page、Get、Capabilities、DTO 与响应。PG 的 Create、Update、GenerateBatch、Execute 和 Cancel 仍在 Owner 门拒写。未改非 PG 兼容实现。 |
| ReplenishView.vue:18–19、195–219 | 从原列表打开建议面板。既有服务端分页保留状态 0、当前权限和请求序号。 |
| ReplenishPlanningController、ReplenishPlanningOwnerV1.cs | 建议与登记使用版本化读本。重复计划回原订单，整批复核后一次保存。历史回读按原地点和原库存证据核当前披露。 |
| 人工草稿、prepare、Transfer 与模拟期初 | 正式范围不能通过手工输入、模拟期初或旧直接执行路径取得新效果。原有模拟链保留，旧业务原件不改。 |
| 移动任务、Stock | 无新增库存或任务写者。旧任务族、完整 Stage 和取消由 WP10-31 接合。 |

## 回执及页面

| 比较对象 | 当前判据 | 缺字段处理 |
| --- | --- | --- |
| 命令及原键查询 | 身份、环境、租户、操作人、命令键、动作、完整输入、创建版空值和理由 | 原键或正文不符就保留待核，禁止补写 |
| 建议 | 原规则、目标、切点、产品、技术、货主、单位、来源与计划，结果引用的 Owner、id、版本、摘要域、编码版和摘要 | 必填值按自有属性和类型检查，两侧同缺也拒绝。未知数量保留 null |
| 批次 | 精确建议、选择摘要、逐行计划、拆分键、订单、数量守恒、COMMITTED 与 NOT_REQUESTED | 缺行、错版、重复订单或数量不符均不确认 |
| 来源需求 | 原订单、计划与拆分、数量、义务、当前 REGISTERED_COUNTED 及不可派发状态 | 失败不显示来源 |

规则变更、切换仓库、重新读规则、确认成功、回滚后改稿、身份变化均经面板统一清选择。发送前同步保存同身份的 UNKNOWN、原键与正文，查询失败、404 和一次查无结果不允许换键。明确写前失败可改稿，TECHNICAL_RETRY 可同键同体重试或改稿。已确认批次收起旧登记入口，晚到请求不得清除新的待核记录。

## 原验收与修订

核对 [operations.json](../../assessments/20261011/catalogs/operations.json) 的 /targets/40 和原件 `9d108fba82cd4683__WMS-REP-01_库内补货_完整设计_RECOVERY_v1.1_R2.md`，SHA256 为 `9d108fba82cd4683ccc0075f0239f7f3e6ac60cc090672adf8080438bfca83d9`。下表用方法唯一前缀标明本卡覆盖，运行情况见验证段。三个补充场景不计入 18 项分母。

| 原条目 | 本卡证据或剩余出口 |
| --- | --- |
| REP-01 | RepBasis_native_root、RepPlanning_lot_rounds，空目标与未知分开 |
| REP-02 | RepBasis_exact_target、RepPlanning_same_cut，同一在途范围计一次 |
| REP-03 | RepBasis_total_quantity、RepBasis_three_rows、RepPlanning_exact_eight |
| REP-04 | RepPlanning_lot_rounds 与 RepBasis_native_root，封锁和不可拣 |
| REP-05 | RepPlanning_concurrent_distinct、RepPlanning_same_cut、RepBasis_exact_target |
| REP-06 | RepBasis_three_rows、RepPlanning_second_order_failure |
| REP-07 | RepPlanning_overlapping_batch、RepPlanning_same_cut。到货后同切点转移留 WP10-31 |
| REP-08 | 未测，WP10-31 派发与实物分轴 |
| REP-09 | 未测，WP10-31 MOVE 守恒 |
| REP-10 | 未测，WP10-31 丢派发响应按原键恢复 |
| REP-11 | 未测，WP10-31 Claim 随 MOVE |
| REP-12 | 旧补货拒写回归。旧任务四写点与 Transfer 竞争留 WP10-31 |
| REP-13 | 未测，WP10-31 停止与派发竞争 |
| REP-14 | 未测，WP10-31 分拆停止和旧任务族 |
| REP-15 | 未测，WP10-31 未知时保留保护 |
| REP-16 | RepBasis_native_root、RepPlanning_original_commit、RepBasis_history_page |
| REP-17 | 保留旧记录。旧 Executed 证据分类留 WP10-31 |
| REP-18 | RepBasis_history_page、ReplenishOwner.spec.ts |
| X3-R01，240–281 | 未测，WP10-31 完整 TransferExecutionLink 与原回执 |
| X3-R07，282–375 | REP-05、07 登记部分。到货 3、未到 4 留 WP10-31 |
| X3-R09，376–409 | RepBasis_total_quantity 正反例，精确总量与命令上限 |
| OPS-IF-018-POS | 已登记 SourceDemand 提供侧见 RepBasis_native_root。一次真实 Transfer 留 WP10-31 |
| OPS-IF-018-NEG | 无当前证明、错版本或缺席来源均不得以 NEW 或预检替代。下游拒派验证留 WP10-31 |

## 下游依赖

| 直接依赖本卡的任务 | 剩余出口 |
| --- | --- |
| WP10-31 | 唯一 Transfer 路线、取消和完整 Stage 恢复，覆盖上表未测子项 |
| WP14-04 | 采购来料与检验入库后的可移份额 |
| WP14-05 | 制造领用、质量及供给更新 |
| WP14-06 | 原义务、退货纠正和关账交集 |
| WP14-07 | 工程许可、审批、SPACE 真实采用 |
| WP14-08 | 跨域撤权、提交未知和迟到结果 |
| WP14-09 | PG 旧写者兼容和迁移回退演练 |

## 验证

运行证据保存在本机仓外 `D:/CP6-test-artifacts/WP10-30/exec-20261220T210628Z/`。

| 证据 | 实测结果 |
| --- | --- |
| build、build-fixture、build-probes | 分别对应首次构建、修正隔离夹具、限定生成命令过滤并新增探针。Release /m:2 每个输入一次。末次 0 错误、312 条警告。 |
| basis、native | 路由 2/2。初次新增探针 6/7，库存夹具已有仓库授权，GrantReplenish 再写同一范围触发 23505。改为只补动作与数据范围，单项复验 1/1。 |
| planning | 建议与批次 11/11，包括实际 HTTP 封闭输入、并发、回滚与确认丢失。 |
| legacy | 旧入口与手工交集 7/8。未通过项为 RepExecution_real_transfer_stock_claim_and_same_cut_arrival_use_simulated_business_inputs。 |
| probes | 2/4。保存点重验和 HTTP 隐藏响应逐字节对照通过。旧执行仍失败，独立目录探针同时复现。 |
| web、types、replay | 两份相关 spec 共 29/29，vue-tsc 退出 0。隔离 Playwright 一次，模拟登记回包丢失，刷新后仅原键查询一次，恢复 3 和 2 两拆分。截图 recovered.png。 |

后端按方法去重取末次结果共 30 项，28 通过、2 失败、0 跳过。三次输入中生成分支的暂存排除逻辑相同，最后一次明确保留旧执行写后自查。该交集只复跑原失败用例和保存点探针。未做全量、迁移门、真实库、远端或 Actions 操作。

### 独立阻塞证据与恢复

`CP6.Tests/Erp/ReplenishBasisPostgreSqlTests.cs:332` 的 RepBasis_legacy_profile_catalogue_matches_before_any_replenishment 只建隔离夹具，未触发补货发布、登记或移动。实际 PG 触发器相对 `StockProfileRegistryV1.FenceTriggers` 的差异见 `probes/logs/p001.test.log:6`。

| 表 | 已在基线迁移中生效、未在原库存锁登记中匹配的触发器 | 原迁移行 |
| --- | --- | --- |
| T_Order | credit_order_epoch | 20261220001000_CreditBookingsV1.cs:96 |
| T_OrderDetail | credit_line_epoch | 20261220001000_CreditBookingsV1.cs:98 |
| T_WorkOrder | mes_work_order_intake_legacy_write、mes_work_order_current_admission | 20261208165000_MesWorkOrderIntakeV1.cs:75、20261212024500_MesWorkOrderReleaseV1.cs:124 |

`StockProfileSourceV1.cs:132–133,149–156` 对封闭关系登记执行比较，在进入效果体前拒绝，旧回归在 `ReplenishExecutionPostgreSqlTests.cs:78` 收到 LOCK_PLAN_UNPROVEN。库存目录、上述迁移、GraphTableNames 均与基线一致。本卡未修改公共库存登记、信用和制造写者或放宽校验。由负责公共库存锁合同的独立任务核实新增触发器、涉及关系、锁序及采用版本后，重新运行上述两个失败方法，再核本卡相关交集。未将已有模拟直接移动视为 WP10-31 的验收。
