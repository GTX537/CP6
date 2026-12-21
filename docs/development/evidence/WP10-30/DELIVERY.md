# WP10-30 补货规则、目标义务与多源建议

本卡交付 WMS-REP-01 建议、批量登记与来源需求提供侧。登记时库存、Claim 和派发均不变。原开发基线为 Main 的 `9ba10337757293a756b01412148d1b9ad606278b`，C1 接合的主线为 `6c416f0e75066bc46744d3b32a11874ee918bea6`。

**C1 复验通过，待独立验收。** 原先阻塞旧补货执行的库存锁目录差异已由主线 #1500 修复。原失败的两个方法在接合后均通过。正式调拨、取消和完整 Stage 恢复仍由 WP10-31 接合，WMS-REP-01 保持开放。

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
| 来源需求 | 原订单、计划与拆分、数量、义务、当前 REGISTERED_COUNTED 及不可派发状态。地点、规则、基本单位归 MASTER，根归 WMS-STOCK-01，域为 STOCK/ROOT，版本和编码版为 1 | 归属、标识、版本、摘要等字段缺失、为空或不符均不显示来源 |

规则变更、切换仓库、重新读规则、确认成功、回滚后改稿、身份变化均经面板统一清选择。发送前同步保存同身份的 UNKNOWN、原键与正文，查询失败、404 和一次查无结果不允许换键。明确写前失败可改稿，TECHNICAL_RETRY 可同键同体重试或改稿。已确认批次收起旧登记入口，晚到请求不得清除新的待核记录。

## 原验收与修订

核对 [operations.json](../../assessments/20261011/catalogs/operations.json) 的 /targets/40 和原件 `9d108fba82cd4683__WMS-REP-01_库内补货_完整设计_RECOVERY_v1.1_R2.md`，SHA256 为 `9d108fba82cd4683ccc0075f0239f7f3e6ac60cc090672adf8080438bfca83d9`。下表用方法唯一前缀标明本卡覆盖，运行情况见验证段。三个补充场景不计入 18 项分母。

| 原条目 | 本卡证据或剩余出口 |
| --- | --- |
| REP-01 | RepBasis_native_root 实测空目标、未到 2、上限 10 时建议 8。RepPlanning_lot_rounds 验证库存未知时数量为 null。未单测未到为 0 且可足额建议 10 的组合 |
| REP-02 | RepBasis_exact_target、RepPlanning_same_cut，现量 3、未到 2、目标 10、源 20 时仅建议 5，同一在途范围计一次 |
| REP-03 | RepBasis_total_quantity、RepBasis_three_rows、RepPlanning_exact_eight |
| REP-04 | RepPlanning_lot_rounds 与 RepBasis_native_root，封锁和不可拣 |
| REP-05 | RepPlanning_concurrent_distinct 验证双连接只登记一个义务。RepPlanning_overlapping_batch 验证来源 3 和 4 拆成两单，重叠选择复用原订单，每个维度未到只计 7 |
| REP-06 | RepBasis_three_rows、RepPlanning_second_order_failure |
| REP-07 | RepPlanning_overlapping_batch、RepPlanning_same_cut 覆盖登记重放。C1 复验旧模拟执行到货 2、未到归零。正式到货同切点转移留 WP10-31 |
| REP-08 | C1 旧模拟链验证 TASK_ISSUED 时移动量为 0、无库存决定。正式派发与实物分轴留 WP10-31 |
| REP-09 | C1 旧模拟链完成 2 并原键重放。未测原例 100 转 20 后两端 80 和 20，留 WP10-31 |
| REP-10 | 未测，WP10-31 丢派发响应按原键恢复 |
| REP-11 | C1 旧模拟链核对 Claim 绑定摘要。正式销售 Claim 随 MOVE 且不重扣留 WP10-31 |
| REP-12 | 旧补货拒写回归。旧任务四写点与 Transfer 竞争留 WP10-31 |
| REP-13 | 未测，WP10-31 停止与派发竞争 |
| REP-14 | 未测，WP10-31 分拆停止和旧任务族 |
| REP-15 | 未测，WP10-31 未知时保留保护 |
| REP-16 | Replenish_owner_requires_both_actual_locations 验证仅目标权限时查不到来源且拒绝执行。RepBasis_http_missing_subkey、RepBasis_native_root、RepPlanning_original_commit 验证原件披露和撤权 |
| REP-17 | 保留旧记录。旧 Executed 证据分类留 WP10-31 |
| REP-18 | RepBasis_history_page、ReplenishOwner.spec.ts |
| X3-R01，240–281 | 未测，WP10-31 完整 TransferExecutionLink 与原回执 |
| X3-R07，282–375 | REP-05、07 登记部分。到货 3、未到 4 留 WP10-31 |
| X3-R09，376–409 | RepBasis_total_quantity 正反例，精确总量与命令上限 |
| OPS-IF-018-POS | RepBasis_native_root 验证已登记的 SourceDemand 与原订单、计划和数量一致。正式需求创建唯一 Transfer 及回执链留 WP10-31 |
| OPS-IF-018-NEG | RepBasis_native_root 验证限制版本变化、缺证和披露撤销，面板拒绝错版或错状态的需求。下游不得用 NEW 或预检替代当前证明，拒派验证留 WP10-31 |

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

### 首次执行（历史结果）

原运行证据保存在本机仓外 `D:/CP6-test-artifacts/WP10-30/exec-20261220T210628Z/`。

| 证据 | 实测结果 |
| --- | --- |
| build、build-fixture、build-probes | 分别对应首次构建、修正隔离夹具、限定生成命令过滤并新增探针。Release /m:2 每个输入一次。末次 0 错误、312 条警告。 |
| basis、native | 路由 2/2。初次新增探针 6/7，库存夹具已有仓库授权，GrantReplenish 再写同一范围触发 23505。改为只补动作与数据范围，单项复验 1/1。 |
| planning | 建议与批次 11/11，包括实际 HTTP 封闭输入、并发、回滚与确认丢失。 |
| legacy | 旧入口与手工交集 7/8。未通过项为 RepExecution_real_transfer_stock_claim_and_same_cut_arrival_use_simulated_business_inputs。 |
| probes | 2/4。保存点重验和 HTTP 隐藏响应逐字节对照通过。旧执行仍失败，独立目录探针同时复现。 |
| web、types、replay | 两份相关 spec 共 29/29，vue-tsc 退出 0。隔离 Playwright 一次，模拟登记回包丢失，刷新后仅原键查询一次，恢复 3 和 2 两拆分。截图 recovered.png。 |

首次执行后端按方法去重取当时末次结果共 30 项，28 通过、2 失败、0 跳过。三次输入中生成分支的暂存排除逻辑相同，最后一次明确保留旧执行写后自查。该交集只复跑原失败用例和保存点探针。未做全量、迁移门、真实库、远端或 Actions 操作。

### 原阻塞证据

`CP6.Tests/Erp/ReplenishBasisPostgreSqlTests.cs:332` 的 RepBasis_legacy_profile_catalogue_matches_before_any_replenishment 只建隔离夹具，未触发补货发布、登记或移动。实际 PG 触发器相对 `StockProfileRegistryV1.FenceTriggers` 的差异见 `probes/logs/p001.test.log:6`。

| 表 | 已在基线迁移中生效、未在原库存锁登记中匹配的触发器 | 原迁移行 |
| --- | --- | --- |
| T_Order | credit_order_epoch | 20261220001000_CreditBookingsV1.cs:96 |
| T_OrderDetail | credit_line_epoch | 20261220001000_CreditBookingsV1.cs:98 |
| T_WorkOrder | mes_work_order_intake_legacy_write、mes_work_order_current_admission | 20261208165000_MesWorkOrderIntakeV1.cs:75、20261212024500_MesWorkOrderReleaseV1.cs:124 |

`StockProfileSourceV1.cs:132–133,149–156` 对封闭关系登记执行比较，在进入效果体前拒绝，旧回归在 `ReplenishExecutionPostgreSqlTests.cs:78` 收到 LOCK_PLAN_UNPROVEN。当时库存目录、上述迁移和 GraphTableNames 均与原基线一致。原提交 `f96b8bc8e1f10bc6d6a81589960c660a8afd42b4` 保留了独立目录探针和阻塞记录。

### C1 主线接合与复验

独立缺陷 #1498 经 #1500 合入主线 `4c9eb50d6a2616e4a860961e8438a553866bc1fc`。接合提交 `c35e5603d7ecab7d93242201723ef02c86add8bc` 的 `StockProfileRegistryV1.cs` 和 `StockProfilePostgreSqlTests.cs` 与该合入版本逐字节相同。登记补全了上表四个触发器的定义及函数摘要，保留行版本、排程写门以及 `StockProfileSourceV1.cs:126–133` 的完整签名、数量和关系唯一性检查。C1 未修改产品代码、夹具或断言。

本轮证据位于 `D:/CP6-test-artifacts/WP10-30/exec-20261221T043201Z/`。构建与两组验证逐次取得重任务锁，使用 Release、构建 /m:2、测试 --no-build、--jobs 1、每组上限 900 秒。隔离 PostgreSQL 18 端口为 55471–55474。每组的准确方法见同名 .filter，计数和原件见组内 summary.json 与 results/p001.trx。

| 本轮实测 | 结果及边界 |
| --- | --- |
| build | 测试项目及依赖构建一次，0 错误，314 条警告。 |
| blocked，目录 | RepBasis_legacy_profile_catalogue_matches_before_any_replenishment 通过。空业务夹具中按真实 PG 目录逐表核签名，未调用补货命令。 |
| blocked，旧执行 | RepExecution_real_transfer_stock_claim_and_same_cut_arrival_use_simulated_business_inputs 通过。模拟业务输入和期初，使用实际审批、Transfer、Stock、Claim 及 PG 事务。派发时移动量为 0 且无库存决定，完成后移动 2，原键重放结果一致，同切点现量 2、未到 0、有效量 2，义务结清，Claim 绑定相符。 |
| routes，权限 | 主线新增 WMS 控制器方法，改变了权限反射的输入集合。仅复验原卡 WmsPermissionAttributeTests 的 EveryMutatingAction_HasRequirePermission_WithConventionalKey 与 ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent，2/2 通过。 |

**后端按方法去重为 30/30，失败 0，跳过 0。** 本轮实测 4 项，复用首次执行的 26 项。已对照各组摘要核实 8 份 TRX，历次结果和每个方法的末次来源见本轮 `methods.json`。方法数与原验收条目数分开统计，原失败日志保留。

| 复用证据 | 与接合版本的核对 |
| --- | --- |
| basis、native、planning、legacy、probes 中其余方法 | 本卡原有 20 个路径在接合时均未变化。规则、建议、登记、历史读权和同事务原命令未改变。生成命令仍在锁内读原键，按当前资格披露，保存点与外层回滚、提交确认丢失证据沿用。新登记的触发器仅影响本次复验的旧执行锁计划。 |
| native 中的原生库存捕获 | `StockRmaPostingV1.cs:171–176` 用 IN 写夹具库存，未进入本次主线新增的预留扣减门。捕获、原件回读、最终复核仍经 `StockOperationsService.Replenish.cs:12–59` 使用同一连接、事务和 MOVE 用途，切点、限制与读取合同未变。该方法已计入上行。 |
| web、types、replay | 补货组件、接口、请求匹配及相关依赖未变。复用原两份组件测试 29/29、类型检查和一次失联刷新回放。未重跑全前端或其他业务验证。 |

旧执行的模拟期初与正式 Rule/Basis 隔离。`ReplenishPlanningOwnerV1.Execution.cs:32,83,105` 仍拒绝在正式观察上使用模拟期初或旧直接执行。此次旧链复验不替代 REP-07 正式到货、REP-08 至 15、REP-17、X3-R01、X3-R07 到货和 OPS-IF-018 下游验收。

### R1 复核问题与验收边界

R1 在 `232e78f8896bdbaeafb3f48876b11638b3df6edc` 上修订，核对本地 `origin/main` 为 `6c60a4e105cbe469047f373de808ddd370986bea`。前述首次执行与 C1 结果保留各自版本。独立复核的跨版漏计和异维混算来自代码推演。R1 的运行原件在 `D:/CP6-test-artifacts/WP10-30/exec-20261221T051239Z/`。

| 相关原验收 | 本轮修订与核对办法 |
| --- | --- |
| REP-01、02、05、07 | 物理地点按 Owner 和 UUID 值匹配，非 UUID 业务键保留原文。授权映射、规则版本、切点与原引用摘要另核。RepBasis_native_root 用空目标、上限 10、在途 2、来源库存 20 且限制区间 [0,3)，以双连接竞争两份计划，再将目标换成大写 N 形并升版。核未到合计、原义务引用、原计划和数量。 |
| REP-02、05、16 | RepBasis_historical_slot 在隔离库装入旧格式订单与义务，按原订单及当时可披露的 Stock 切点核对每个未到根的身份、摘要和维度。只在计算中归并，核旧义务原文字节及新登记重算。无法证明同维度时不出正式计划。 |
| REP-03、05 | 可信目标依据增加库存维度，沿用 `StockPostingPoolWriterV1.DimensionKey`，包括站点、产品、技术、货主、原用途、基本单位、精度政策及批号。正式在途与冻结计划绑定该维度。旧读本缺维度时仍可披露原件，产生新效果须先补齐批准读本。未改库存登记、旧 HTTP 请求或迁移。 |
| REP-03、X3-R07 登记 | RepBasis_stock_dimensions 从真实 PG 过账切点取得原根，按 Stock 合同模拟两池 3 和 4，调用实际库位查询、投影与计算，分别核目标和同源拆分。另走正式读本采用和建议路径核在途同维合计及异维拒绝。两池对照没有向库存写入第二笔过账。 |
| OPS-IF-018 提供侧 | 面板的正式订单用例先复现错误归属仍展示的问题，再逐项核地点、规则、单位与根归属，保留原订单、计划、拆分、数量和状态比对。页面使用模拟响应，未派发或执行调拨。 |

**R1 定向结果**　所有构建和测试逐步经本机重任务守卫。Release /m:2 构建一次，314 条警告、0 错误。PG18 隔离端口 55471–55474，使用 `--no-build --jobs 1`。精确过滤见 `pg.filter`，`pg/summary.json:28–35` 与 `pg/results/p001.trx` 对应 10 项全部通过，失败 0、未执行 0。其中 9 项使用隔离 PG，1 项为标识与精确数量断言。

- 两笔并发请求只有一笔登记 8。换版后未到和有效量仍为 10，无新计划。旧格式义务阻止再次登记，原文字节不变。现量 3 加未到 2 时只建议 5。
- 目标和同源两池在异批、异精度时均拒绝，同维时合计 7 并保留两个根的份额。正式在途 3 和 4 异维拒绝，同维合计 7、仅补 3。三行之一旧版、第二拆分失败、手工与批次竞争、多源复用等回归通过。
- `web-red.log:9–18` 记录修复前误显，`web.log:5–6` 记录修复后正式订单用例通过。该用例含 24 个反例及正确展示。按派工过滤其余 18 项，未计为本轮通过。`types.time:2` 记录 vue-tsc 退出 0。

未变的路由、原键恢复、保存点、HTTP 同体、旧入口及页面刷新行为沿用首次执行、C1 和独立复核对应的成功证据。本轮未跑全量、生产专业签发或正式调拨链。原验收剩余出口和下游归属不变。
