# WP10-26 套件配方版本、订单与完整组成计划

以下首轮预检原文记录带料送审的真实拒绝。接续 C1 以独立的工程输入边界继续开发，交付情况在本文后半部分。首轮阻断、未运行标记和恢复建议仅描述当时的预检。

## 首轮套件计划前置核验

**BLOCKED，未交付产品功能。** 在 Main `9ba10337757293a756b01412148d1b9ad606278b` 上，单个带组件的工程候选已超过整份 OA 快照的大小上限。原键确认送审被拒，未形成可以冻结的审批原件。本次只保存阻断证据，未改工程、审批、套件、库存、迁移、页面或台账。

## 范围与复现

[任务定义](../../task-definitions.json#L19647)与[实施计划](../../task-plans/WP10.md#wp10-26)要求准确工程基线、逐输入输出发生与获准替代。组拆订单须固定原配方、Basis、Root 份额、基本单位、行业适用性和稳定指令。预览、批准和取消零数量效果。缺源、几何未支持、跨租户、撤权和提交未知均不能产生新效果。

隔离 PostgreSQL 18 上用一个工序、一个输入、一个输出和一个候选复现，每 1 EA 成套品 K 需要 2 EA 组件 A。以主线单工序夹具的工作中心、正式文档和主品规格为起点，新建含料 EBOM、MBOM、制造关系与输入规格，逐项确认专业资格。只有隔离数据、文件内容存储和扫描使用模拟。产品、规格审批、专业确认、工程检查、迭代送审和原键读取走原服务。未伪造 OA 成功或工程冻结。

| 观测 | 结果 |
|---|---|
| 关系资格、工程检查 | QUALIFIED、PASS。逐发生比对为 1 入、1 出、1 工序 |
| 原检查与技术引用 | 180,743 字节和 208,819 字节。技术引用编码后 278,428 个 Base64 字符 |
| 单成员与整份快照上限 | 单成员 279,360 字节，已经超出 262,144 字节上限 17,216 字节。未把单成员大小当作整份大小 |
| 原键结果 | REJECTED，`ITERATION_REVIEW_OA_SNAPSHOT_TOO_LARGE`。无成功结果 |
| 原生表回读 | 送审、投递、应用回执合计 0。基线、成员、冻结意图和库存流水各 0 |

[工程检查](../../../../CP6.Core/Services/Plm/EngineeringSourceCheckService.OutputRelations.cs#L15)绑定同一修订、配置、两张 BOM、路线及准确输出关系原文。[迭代映射](../../../../CP6.Core/Services/Plm/IterationReviewMappingV1.cs#L18)把技术原文编码后嵌入成员。[送审](../../../../CP6.Core/Services/Plm/IterationReviewOwnerV1.cs#L167)在写入轮次前拒绝超限快照，服务第 201 行对应 422。原键第 279 行返回已记录的拒绝。[OA 接收](../../../../CP6.Core/Services/Oa/ApprovalSubmissionWireV2.cs#L87)独立执行相同上限。[冻结](../../../../CP6.Core/Services/Plm/EngineeringBaselineOwnerV1.cs#L136)要求原应用回执、候选、检查原文和关系版本一致。

[单工序原夹具](../../../../CP6.Tests/Erp/EngineeringOutputRelationsPostgreSqlTests.cs#L68)清空两张 BOM 的发生行。[WP05-12 限内样例](../WP05-12/DELIVERY.md#L430)不能用来证明带料基线。原报告[已记录大原件缺口](../WP05-12/DELIVERY.md#L542)。本次只证明上述具体最小业务结构的受验原件被拒，未推断所有可能原件的理论最小长度。主线未发现另一条可保留该原件的已采用送审路径。

## 消费边界与恢复条件

- S01-02、S01-05、S02-00、WP02-10、WP02-13 含 13b 与 WP10-01 沿用派工确认。WP05-10 关系已实测，WP05-12 带料基线受阻。WP05-39 的 `ConfigurationSubstitutionService.cs:140–164` 要求准确配置、发生、范围和原解析。WP05-32、WP05-30 的用途许可和偏离保留至真实使用环节，计划不领额度。
- `InventoryIdentityOwnerV1.Sources.cs:49–86` 核产品、单位、映射和技术基线。`StockKernel/StockAvailabilityV1.cs:56–86` 按切点核原 Root 和份额。两者仅作静态接合核对。没有用旧订单、当前 BOM 或模拟审批生成正式指令。
- 旧写入口保留 `KittingService.Owner.cs:15–30` 的 PostgreSQL 拒绝。未开放 `KittingService.cs:171–226` 按当前组件逐腿记账的旧路径。`KittingController.cs:23–44,61–82,100–126` 及 `KitView.vue:1–3,28–46` 保持既有权限、请求和历史展示。无新写者。
- 恢复须先由 ITER/OA 与工程 Owner 交付可保留准确大原件的送审、决定及冻结路径。以同一业务结构验证非空发生、已应用决定和准确基线后，再由总控续派本卡。已确定拒绝的原键保留其结果。未修改上游上限或历史原件。

## 验收与剩余出口

[WMS-KIT-01](../../../design-handbook/modules/WMS-KIT-01.md) 与 operations.json 的 `/targets/38` 对应归档 SHA-256 为 `7a882fade5d085d5d26e61c074304c7e3befb16e58d00768e978960437c367ed`，实测一致。R1 未新增本模块修订。探针是前置核验，以下 15 项原 AC 与 2 项补充场景全部 NOT_RUN。

| 原号 | 本轮情况与后续责任 |
|---|---|
| KIT-01 | WP10-26 仍须验空、非正量、重复、循环与嵌套拒绝 |
| KIT-02 | WP10-26 验旧版快照与拆用选择，WP10-27 验原组套结果 |
| KIT-03 | 探针仅固定 2 A 对 1 K。WP10-26 仍须验 1 BOX 换算 10 EA 与 12+8 两段 |
| KIT-04 | WP10-26 验缺历史组成拒绝准备 |
| KIT-05 | WP10-26 验输出产品、技术、单位和基本量，WP10-27 验唯一全组结果 |
| KIT-06 | WP10-27 验末腿容量失败整组回滚 |
| KIT-07 | WP10-26 验计划指令防重和原键，WP10-27 验全腿回执与重放 |
| KIT-08 | WP10-27 验争用同一 Root 的数量提交 |
| KIT-09 | WP10-26 验未执行取消边界，WP10-27 验已发未决与封闭 |
| KIT-10 | WP10-26 验旧组成及前驱，WP10-27 验真实反向作业 |
| KIT-11 | WP10-26 验精确份额，WP10-27 验实绩谱系及汇总 |
| KIT-12 | WP10-26 验来源变化，WP10-27 验更正晚到和当前知识 |
| KIT-13 | WP10-26 验源目标读权、原件披露，WP10-27 验执行撤权 |
| KIT-14 | 仅静态核旧入口。WP10-26 验计划交集，WP10-27 验执行切换后拒绝 |
| KIT-15 | WP10-27 验旧部分成功对账 |
| X3-R06 | WP10-26 验准确换算、输出和原版选择，WP10-27 验原结果反拆 |
| X3-R09 | WP10-26 验单行 13 位上限，WP10-27 验 14 位只读汇总与未知、空集、跨维度 |

任务定义中直接后继另有 WP14-04 采购、WP14-05 制造、WP14-06 财务、WP14-07 工程审批、WP14-08 撤权恢复、WP14-09 迁移演练。后继均未在本轮执行。

## 验证原件

本机证据目录 `D:/CP6-test-artifacts/WP10-26/exec-20261220T224021Z/`。仓外 `KitSourceProbe.cs:18–125` 仅链接到隔离测试程序集。十项目 Release 构建一次，0 错误、314 警告，探针无警告。唯一方法 `Wp1026_one_component_one_output_requires_reviewable_baseline` 实跑 1、通过 0、失败 1、跳过 0，失败在第 124 行送审应成功的断言。见 `build1.log`、`pg1/summary.json`、`pg1/results/p001.trx`、`pg1/logs/p001.test.log:6`、`pg1/work/permission-consumption-p001/wp1026-source.json`。端口 55972–55977 均已释放，见 `ports-after.json`。未执行产品回归、迁移和前端验证。

## 接续 C1 的实现与采用边界

本轮只交付定义、组拆订单与零数量效果的组成计划。首轮的 279360 字节拒绝保持原样，未重复送审、改动上限或写入成功审批。正式来源取不到已批准非空基线时不能发布可用配方。非空生产送审、实际库存使用资格、完整物理组成及现场采用均未证实。

### 专业输入和计算

- [工程适配](../../../../CP6.Core/Services/Wms/KitEngineeringV1.cs)只用同连接的 EngineeringBaselineOwnerV1.Source、冻结检查的原关系、制造原文、准确 MBOM 与路线。核 APPLIED、PASS、FROZEN、当前来源、技术清单及逐发生绑定。每条适用组件须有准确工序、规格、当前产品映射和库存身份。替代须由 ConfigurationSubstitutionService.AdoptResolution 重核同配置、发生、地点、选项、用途与数量。禁止自选替代、漏行、嵌套、重复、损耗和无法唯一解释的组合。
- [数量与计划](../../../../CP6.Core/Services/Wms/KitCompositionV1.cs)使用有明确计件能力的 PART、DISCRETE 和 KIT 成品，组件只接受原子物料。其他几何和 OTHER 均拒绝。定义只取单一主产出、固定比例及完整输入发生的组拆关系，不把有损、联产或任意工艺当成一套。保留分母、单位及依据，成套基准先换到本产品基本单位，再按每基准需求量精确缩放。复用 UomProfile 的换算和包装规则，按十进制整数运算，拒绝非整件、不整除、超 13+8 和隐式舍入。
- [库存参加者](../../../../CP6.Core/Services/Wms/StockOperationsService.Kit.cs)按 CONSUME、准确用途、订单需求与基线取 Stock 已提交切点，校验完整页链、原生水位及内容摘要。按 [筛选](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Stock.cs)核站点、库位、产品、技术、货主、用途、批次、基本单位和精度，排除已有 Claim、HOLD 和专业限制。不能把受保护份额当自由库存。缺少完整专业提供者、覆盖未知、区间重叠或任一行不足均拒绝。预览只可新增库存观察切点，无库存写腿、预留、许可或偏离占用。
- [订单](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Commands.cs)固定定义引用、组成快照、输入区间、输出数量及稳定批号。新订单选当前 ACTIVE，换版不重算原件。冻结与批准前重新核用途切点、指令摘要和技术来源。批准不发实物，取消仅允许 NEVER_SENT 且未登记物理结果。按 PRODUCTION / MANUFACTURE 保存技术工序及 ReleaseUsePolicy 要求，执行时再由相应 Owner 核许可、偏离、容量和保护。
- [前驱读取](../../../../CP6.Core/Services/Wms/KitCompositionHistoryV1.cs)约定由 WP10-27 在原指令键下交付全组原结果。读者核批准原版、整组摘要、同事务实际库存腿和原 Root。无实绩时不提供拆套候选。逆向计划从原批准单取得定义原版，再按当前用途核成套在库份额。没有创建执行结果、成功回执或旧单映射。

### 写者台账与原键

| 入口 | 本轮采用 |
|---|---|
| KittingService、KittingController 的 masters、orders、execute、cancel | PostgreSQL 旧写继续拒绝，owner-v1 仍仅历史查阅。没有解开旧逐腿执行，也未切换执行 writer。 |
| /api/wms/kit/v1/plans、options、ranges、preview | 当前权限内读取原件、选择专业来源及库存区间。查询、预览均不产生物理效果。 |
| /api/wms/kit/v1/commands | 唯一新增计划写者。DEFINE / REVISE / ACTIVATE / RETIRE 和 CREATE / EDIT / PREPARE / APPROVE / CANCEL 按动作分别核权。新增 prepare、approve 只登记，不自动授予角色。 |
| /api/wms/kit/v1/operations/{id} | 先过当前身份、租户、范围、字段和源目标读门。命中后按原主体、完整命令、版本与动作核对原回执，旧结果不要求仍有新写权。 |
| 后台、导入、移动端和物理数量写者 | 未增加调用。WP10-27 完成整组提交、实际 Claim、执行 writer 切换和未知步骤的永久封闭。 |

[Owner](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.cs)沿用 Main 的认证根、业务表和主数据锁、ScopeAuthorizationFence 与当前权限终检。业务图已持有库存及旧套件表锁，不逐段申请 Root 写锁。版本和 Main 原操作、审计同一事务落库，原件排除本事务 writer_xid，最终回调回读本笔实际落存。业务提交只写计划和内部审计，无待投递的物理指令。确认中止的 40001/40P01 走既有整笔重试，提交未知只能查原键。新表按业务表及原结果直接授权交集追加，未修改旧原件或登记新的权限反射豁免。

### 页面与回执核对

[计划页面](../../../../cp6.web/src/views/wms/KitPlanning.vue)保留版本查看、按可用范围选择多段、预览和按状态操作。草稿由组件集中管理。新建、换对象、换版、关闭、重新查询、筛选、翻页、身份或权限变化、成功收件及核对冲突后退出均清理草稿。编辑编码、名称、产品、组件、替代、部门、原因、数量、单位、仓位、库存池或区间会作废旧键和预览。数量、单位、仓位和池变化还会作废在途份额。放弃已回滚的重试后须用新键，订单须重新预览。已发未决记录独立保存，刷新只查原键。旧页面保留原历史说明。

| 比对对象 | 必须一致 | 缺字段处理 |
|---|---|---|
| 原命令与响应回显 | 身份戳、原键、对象、动作、预期原版、原因、配方或订单完整正文 | 双侧检查自有字段和非空值，仅允许合同明确可空的字段为空。不合格保留未决。 |
| 版本引用 | Owner 固定，UUID 按值比对，版本、摘要按原文 | 同缺、单缺、空、null 或错 Owner 一律拒绝。 |
| 写结果 | 原键、对象、动作、合法下一版本、状态、输入摘要格式和 NO_QUANTITY_EFFECT | 不完整或迟到均不清原键，不按成功处理。 |
| 原键查询 | 同写结果。遇明确 409 KIT_COMMAND_CONFLICT 后，另核同键异体的原命令与其自身完整结果 | 错键、残缺、冲突后同体、仅断线后查到异体均不解锁。只有明确冲突且异体自洽才可核对两份原文并退出。 |
| 目标列表 | 逐行核目标引用、类型、编码、名称、状态、方向、数量和动作。定义的方向和数量须显式为 null | 缺字段、动作与状态不符、同页同一 UUID 重复，整批不采用。 |
| 库存份额 | 当前选择、操作者、切点、消耗用途、完整覆盖、库存摘要、需求订单与定义版本、技术基线、池集合。每段核方向、发生、池、Root、站点和位置、起止与重叠 | 全部通过后一起替换。错误批次不展示、不允许预览，只有完整的空数组表示暂无可用份额。 |
| 组成预览 | 按冻结命令核指令、操作者、切点来源、需求与基线、用途、覆盖、库存摘要和单位。按配方与方向核基本量、逐段投入、逐发生产出、产品和目标仓位 | 错单、缺项、越界、重叠、漏段、多段冒充同一段或重复产出均清预览并禁止确认。确认前再核同键同体。 |


### C1 验收覆盖与剩余出口

隔离 PostgreSQL 使用模拟的非空专业输入和模拟的质量、召回、盘点、技术与位置限制来源。模拟数据标注 DEMO / SIMULATED，仅在测试中注入。实物通过既有隔离退货夹具及真实库存程序生成。权限、切点签发、精确换算、份额匹配、版本持久化、批准取消、事务和原键均运行实际代码。无模拟适配器生产注册。下列“通过”仅指 WP10-26 的适用计划边界，不能替代 WMS-KIT-01 的全链验收。

| 验收 | WP10-26 的证据与结果 | 未验及责任 |
|---|---|---|
| KIT-01 | 通过。basis 用例拒绝空、非正、重复、自包含、嵌套和未支持 profile。定义发布还在同一写锁下双向排除其他套件。 | 跨定义嵌套的独立现场案例未运行。 |
| KIT-02 | 通过。two_native_roots 将原配方 2 改为 3，原订单及历史定义仍为 2。historical_reverse 只用给定原版逆算。 | WP10-27 提供真实组套原件后验证反拆。 |
| KIT-03 | 通过。1 BOX 换成 10 EA，两条实物 Root 分别取 12 和 8，无新增数量。 | WP10-27 验库存实扣。 |
| KIT-04 | 通过。无原组成的拆套选择失败，旧历史不作为来源。 | 旧单找不到完整实绩时继续只读。 |
| KIT-05 | 通过计划部分。输出直接来自冻结身份，正常计划产出 10。错产品、技术、单位、站点、批次与货主均拒。 | WP10-27 验全组唯一库存结果。 |
| KIT-06 | 未执行数量提交。第二段份额不足不产生订单及原操作。 | WP10-27 验最后一腿容量回滚。 |
| KIT-07 | 通过计划部分。预览和冻结指令一致，同键批准取原结果，换键旧修订被拒。 | WP10-27 验同一物理发生换 HTTP 键的回执集合。 |
| KIT-08 | 不占用 Root。重叠及同一份额重复输入被拒。 | WP10-27 验争用。 |
| KIT-09 | 通过未发送部分。仅取消未发计划，原批准结果仍在。刷新未知只查原键。 | WP10-27 验已发未决、保护和封闭。 |
| KIT-10 | 通过原版和逆算边界。错 Root、错批号、无前驱拒绝。 | WP10-27 验完成后新物理订单。 |
| KIT-11 | 通过计划部分。保留各原 Root 和半开区间，13 位整数及 8 位小数上限。 | WP10-27 验多组谱系和汇总。 |
| KIT-12 | 通过来源变化部分。工程过期、库存水位改变或专业覆盖未知均阻止冻结，历史保留。 | WP10-27 验更正晚到及当前知识。 |
| KIT-13 | 通过计划部分。跨租户、读权、字段、无可读区、库存原件披露和不存在版本同体。 | WP10-27 验现场执行时撤源仓权限。 |
| KIT-14 | 未切 NEW。只维护历史和新增计划，不授予旧执行权限。 | WP10-27 验正式执行切换后的 423。 |
| KIT-15 | 未修复历史库存或替旧草稿补写。 | WP10-27 对账。 |
| X3-R06 | 通过换算、组成及历史版计划选择。 | WP10-27 验实绩反拆。 |
| X3-R09 | 通过命令量上限检查，14 位不能作为一行。 | WP10-27 验只读总量、未知、空集及跨维度。 |

由任务定义中指向 WP10-26 的直接依赖逐条核对。WP10-27 消费上述计划及实物出口。WP14-04 采购、WP14-05 制造、WP14-06 财务、WP14-07 工程审批、WP14-08 撤权恢复、WP14-09 迁移演练各自验证跨模块采用。上游非空大原件仍需 ITER/OA 和工程 Owner 独立解决，未发现本轮已授权的上游修订卡。本卡不代记以上出口完成。

### C1 验证与复用

原件根目录 `D:/CP6-test-artifacts/WP10-26/c1-20261220T230407Z/`，每次重步骤均经本机 heavy-guard。Release /m:2，PostgreSQL 18 隔离测试按方法过滤，--no-build、--jobs 1、单组 900 秒，端口 55972–55977。各组的 summary.json、partitions.json、results 和 logs 保留原始计数、方法和明细。测试在同一任务分支的工作区执行，运行器的 head 字段为提交前 HEAD。按实际输入变化复验，以下各项不累加重复用例。

| 证据 | 结果及边界 |
|---|---|
| c1-red.log、c1-web1.log、c1-types1.log | 最小入口用例先红，补入口后 KitPlanning.spec.ts 和 KitOwner.spec.ts 共 16/16，0 跳过。vue-tsc --build 退出 0。 |
| interaction.mjs、interaction.json、in-flight.png、recovered.png | 本机隔离浏览器回放一次，模拟 HTTP 和身份。首次 422 后改稿换键，第二次发出后刷新只查一次原键，得到完整结果后清除未决，合计 2 次写。 |
| c1-catalog | 3/3，Core 目录、依赖目录及 [迁移前滚与 ACL](../../../../CP6.Tests/Erp/KitPlanningMigrationPostgreSqlTests.cs) 均通过。上一版原操作逐份摘要不变。 |
| c1-legacy | 27/27。16 个旧 PostgreSQL 用例含实际程序 HTTP、7 个既有内存兼容用例及 4 个权限反射和种子用例。内存例只作旧行为回归。 |
| c1-core1 | 最初 2/4。复用 [保存点与双连接切点](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L333) 的已通过实证。原件写者过滤、Journal 与回滚合同未变。另有驱动包装 40001 和模拟租户未登记 Scope 两个失败。 |
| c1-core2 | 修正后 5/5。复用主线的确定中止判断，注入 40001 和提交确认丢失，覆盖回滚、原键和读门。 |
| c1-final | 2/3。复用 [授权与恢复](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L244) 和 [生产构造缺源拒绝](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L446)。另一个用例改接实际 UOM 时与入库夹具的 EA 重复，保留 UOM_IDENTITY_CONFLICT 记录，改为查询已绑定的原单位。 |
| c1-calc | 4/4。[基准与精度](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L17)、[两个库存 Root](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L128)、[原版逆算](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L382)、[替代约束](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L422)。复用实际入库 EA，真实创建 BOX，错误单位摘要和撤权均拒，保留目标区域时撤源区域仍不可读。输入量、输出量、许可占用和偏离占用均按原表核对。 |

C1 合计 37 个不同后端测试实例、16 个页面用例通过，0 跳过。早期失败保留，不计入通过次数。c1-build1 的 Plan 命名空间冲突通过明确限定 KitCompositionV1.Plan 解决。c1-build2 至 c1-build5 对应投入不同的后端代码和用例，最终 c1-build5.log 十项目、0 错误、314 条警告，未见本卡文件警告。commands.txt、timing.txt 给出实际调用和计时。ports-after.json 核 6 个测试端口及浏览器回放端口均释放。未运行全量回归、远端检查、Actions 或部署，未合并、未推送、未释放席位。

## 2026-12-22 主线接合

在 DEV-4 的原分支上普通合并本机已核 `origin/main`（691c693027e9c9acc8708124d03709862dc56530），开工头为 4751e4013b1a3e361171c771bffcb66a94d08a90。接合不改变 WP10-26 的业务、授权或原 AC 出口。证据目录为 `D:/CP6-test-artifacts/WP10-26/sync-20261222T130714Z/`。

仅两处冲突。按共同基线与两个父提交逐项核对，结果见 `union.json`。

- [Core 目录](../../../../CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.json)保留 2541 个触发器、787 个函数及 370 条迁移。主线新增 5 条迁移，套件迁移按时间戳排在 20261220210500_TelemetryV1 之后。完整迁移名不重不漏，原有两个 20261104041000 开头的不同迁移保持原序。
- [WMS 登记](../../../../CP6.WebApi/Seed/WmsPermissionSeed.cs#L128)的 Actions 与 OwnerActions 合计 193 个不同的菜单与动作组合。主线新增的 5 个预留动作和 5 个遥测动作全部保留。相对主线只增加 425 的 prepare、approve，去掉这行即与主线逐字节相同。未改变角色授权逻辑。

### 准入与库存切点

| 变更 | 对套件计划的影响 |
|---|---|
| WP10-08 库存预留 | 预留、分配和释放改变已提交的 Claim 与可用份额。[库存事实](../../../../CP6.Core/Services/Wms/StockKernel/StockSourceFactsV1.cs#L97)按切点计算覆盖和余额。[套件筛选](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Stock.cs#L35)只取 CONSUME 下的完整事实，排除受控区间，扣除限制段，不操作 Claim。原计划不会据此获得实际用量。 |
| WP10-30 补货 | [补货](../../../../CP6.Core/Services/Wms/StockOperationsService.Replenish.cs#L12)以 MOVE 取库存事实，套件使用独立的用途、需求和基线。共享切点读取和库位范围。已提交移动可能使旧选择失效，[套件切点](../../../../CP6.Core/Services/Wms/StockOperationsService.Kit.cs#L27)在终检重读原生水位和内容摘要。OperationsOwnerV1.cs:297 的新增重试条件限补货 generate，不改变套件的重试与恢复。 |
| #1500 锁计划 | [库存锁目录](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileRegistryV1.cs#L86)补齐订单、订单行与工单触发器。虽与业务表锁覆盖的表有交集，套件沿用 OperationsOwnerV1.cs:452–477 的业务图和主数据表锁，不执行补货移动或数量过账，不增加 Root 写锁。 |
| WP10-25 仓库控制（#1495） | [范围替换](../../../../CP6.Core/Services/Wms/WmsRoleScopeService.Control.cs#L120)更新 WmsRoleScopes。[当前库位](../../../../CP6.Core/Services/Integration/OperationsAccessV1.Replenish.cs#L19)及源、目标与库存原件披露继续按当前授权核对，撤销区域后不能查回失权订单。FeatureGate.cs:13–30 管控移动和序列等实际写者，计划不调用这些写者。 |

交叉点是已提交的库存事实和当前范围。未发现会改变计划准入、原件含义或零数量效果的冲突。未更改主线服务，也未执行其他卡的业务验收。

### 本轮验证和复用

重步骤依次通过 heavy-guard，指令与计时见 `commands.txt`、`timing.txt`，结果见 `verified.json`。以接合后的工作区作为构建和测试输入，运行器记录的 HEAD 为合并提交前的开工头。

| 步骤 | 证据与结果 |
|---|---|
| Release 构建 | 采用与 C1 相同的 KitPlan.proj，/m:2 一次构建十项目，0 错误、313 条警告，未见套件相关文件警告。见 `build-summary.json`。 |
| 目录重放 | [仓内生成器](../../../../CP6.Tests/Persistence/Tenancy/IdentityDirectoryCoreCatalogPostgresTests.cs#L29)在生成模式下 1/1。Core 目录和身份依赖目录分别为 1072024、7973 字节，均与暂存区及工作区逐字节一致。见 `replay-check.json`。 |
| 常规门禁 | `gates/summary.json` 共 10/10，0 失败、0 跳过。WMS 反射与种子 4 项、常规 Core 目录与身份依赖 2 项、套件从遥测迁移前滚和直接授权 1 项。其余 3 项见下行。 |
| 主路径与交叉用例 | [双 Root 主路径](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L128)验证精确 12+8、库存水位变化、换版、零数量和源区域撤权。[查询门](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L244)验证零范围、原键查回、终检、40001 与提交失联。[库存切点](../../../../CP6.Tests/Erp/StockSourceCutPostgreSqlTests.cs#L85)验证同事务释放不计入当前观察，提交后新切点背书量为 20，旧切点仍为 30，外层回滚无残留。 |
| 隔离与清理 | PostgreSQL 18 使用 55972–55977，--no-build、--jobs 1、单组上限 900 秒。重放和常规校验走不同分支，未重复计数。5 份 TRX 摘要与分组结果匹配，端口均已释放。 |

按 `inputs.json` 比对 C1 的 blobs.txt 和 latest-results.json。套件逻辑、用例、旧入口、相关前端输入及工程文件未变，Program.cs 的套件注册增量相同。复用 C1 的 28 个后端实例（c1-calc 3、c1-final 1、c1-core1 1、c1-legacy 23），复用两份页面 spec 的 16 个用例、vue-tsc 和交互回放。本轮未重做整站类型检查，未将其他模块的界面变动计为本卡验证。

保留首轮真实非空送审拒绝及 C1 的模拟边界。专业输入和限制来源使用隔离夹具，未验真实大原件送审、新命令 HTTP 全链、实物组拆及跨模块现场采用。未运行全量、远端、Actions、部署或真实库操作。原验收与剩余责任见上方 C1 表。

## 2026-12-22 R1 页面返工与再次接合

从 7c22c8884dea5559176429ba17747a98b6bdafba 开始，页面修复提交为 6adc67b7f64b8f423f75d93ee6c04ae238d1bcdd。普通合并本机已核的主线 a06d621e3d321ed7a666012aac77821f4a81f38e。范围限套件计划页面、返回类型、用例、目录接合与报告。未改套件后端、旧入口、角色授权或生产配置。任务定义、11 个直接前置及上述原验收出口均未改变。

### 核对依据与拒绝恢复

[返回类型](../../../../cp6.web/src/api/wms/kitPlanning.ts)补齐 cut、cutActor 和核对用字段。[页面核对](../../../../cp6.web/src/views/wms/kitPlanResponses.ts)对应 [原配方和方向](../../../../CP6.Core/Services/Wms/KitCompositionV1.cs#L144)与[份额来源](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Stock.cs#L27)。需求指向本单，版本取定义版本。核对 CONSUME 和配方的用途码、版本。份额的需求摘要与预览逐字比对，内容摘要还须与命令一致。每次切点编号独立验值。页面不重算服务端切点事实或原操作字节的摘要。

- 以八位小数的整数和单位比例核数量。按发生、池、原 Root、起止一一消耗匹配项，按根拒绝相交和超界，允许相邻、跨根、重排。组套产出原套件，拆套产出原组件。每个产出按发生取原产品、规格、基本单位和目标位置，不能用重复行顶替。
- 只有核过的预览能确认。确认前再核冻结命令。数量、来源、预览键和当前身份等发生变化时丢弃过期响应。拒绝原因采用 [WMS 本地词条](../../../../cp6.web/src/views/wms/kitPlanMessages.ts)，覆盖简体中文、繁体中文、日文、英文和韩文。KIT_RECIPE_NOT_EXACT 引导调整数量再预览。
- [恢复记录](../../../../cp6.web/src/views/wms/kitPlanRecovery.ts)保留原键、原体、身份和明确的 409 KIT_COMMAND_CONFLICT 标志。只有同键异体且与该原文自洽的查回结果，才展示本次拒绝及两份原文，核对后退出重开。查回内容不另存，刷新重新按权限查询。断线、错单、残件、未命中和冲突后矛盾回显不能解除保护。503 TECHNICAL_RETRY 仍可同键同体重试。

### 实测与复用

本轮原件位于 `D:/CP6-test-artifacts/WP10-26/r1-20261222T154843Z/`，各重步骤分别经 heavy-guard。前端传输、身份和专业输入为隔离模拟。数据库主路径采用原卡明确标记的模拟工程、限制来源和真实 Owner、原生库存、接口实现与事务。运行器记录普通合并提交前的 HEAD，实际构建输入包含主线和目录并集。

| 证据 | 结果 |
|---|---|
| [正式组件用例](../../../../cp6.web/src/views/wms/KitPlanningResponses.spec.ts)、red.log、red-late.log、web.log、web-evidence.json | 初次 81 项中 63 失败、18 通过。追加的在途改数量探针单独复现失败，其余 87 项被过滤。最终新增 90 项与原两份 16 项合计 106/106，0 跳过。15 个复核反例逐条对应红绿日志。组套、拆套、编辑、大写、两个 Root、相邻段及切点重取正例均通过。主线未改变本页验证输入。 |
| types.log、timing.txt | 接合后 vue-tsc --build 退出 0。 |
| union.json、build-summary.json | 仅 Core 目录冲突。完整条目并集为 2545 个触发器、787 个函数、372 条迁移。按时间戳保留采购处置、遥测、技术发布及套件计划。Release /m:2 一次构建十项目，313 条警告、0 错误，未见套件计划相关文件警告。 |
| generate/summary.json、replay-check.json | 仓内生成分支 1/1。Core 目录 1073477 字节、身份依赖 7973 字节，与暂存区及工作区均逐字节相同。身份依赖只统一工作区检出行尾，Git 内容未变。 |
| gates/summary.json 和 results/p001–p003.trx | 隔离 PostgreSQL 18，55972–55977，Release --no-build、--jobs 1、单组 900 秒。常规目录与身份依赖、从技术发布迁移前滚及授权、[双根主路径](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L128)共 4/4，0 跳过。双根验证 1 BOX 为 10 EA、投入 12+8、换版、库存水位、撤权和零数量效果。生成模式不另计为不同实例。 |
| reuse.json | 对照主线增量、接合后的业务路径、原件 TRX 摘要和方法结果，复用 C1 的计算 3、生产缺源 1、保存点 1、旧入口 23，以及上一轮接合的权限与种子 4、查询恢复 1、库存切点 1，共 34 个通过实例。未把早期失败的整组计为成功。 |
| interaction.mjs、interaction.json、not-exact.png、checked.png、before-lookup.png、conflict.png、recovered.png | 一次本机隔离浏览器回放。三次预览分别收到 422、错根和正确计划。仅第三次可确认，写前核同键同体，409 后刷新只查原键，展示两份原文，退出重开时已清记录。共 1 次模拟写、1 次模拟查回，未出现页面异常。 |
| verified.json、ports-after.json、commands.txt、timing.txt | 生成和常规共 4 份 TRX 的摘要和计数匹配，最长一组 69.3 秒，6 个数据库端口和 55998 浏览器端口均可独占绑定。 |

复核用例按原场景固化，夹具补足实际合同的用途、站点、单位、产品、仓位、切点及执行状态字段。未把缺少这些字段的简化模拟当作合法返回。保留 C1 所述上游送审和生产专业来源限制。未运行真实非空工程审批、新命令 HTTP 全链、实物执行或全量回归。未访问远端、触发 Actions、部署或操作真实库。

提交前本机 origin/main 已前进至 a5345809ea2dfa67e8ae88c193f6e17f32d1823c。相对指定目标仅多 7 个登记与文档路径，未改变构建、测试或工作流输入。本轮只接入指定的 a06d621e，未改台账。实际任务增量按指定目标及与新主线的共同基线核对。

## 2026-12-22 R2 完整来源与技术信息

本轮从 62aaf5b5a6da1c9b07c7015d42b97bd13eec61c2 开始，只改套件计划页面、返回类型、用例与交付说明。复核发现旧页面接受第二根产品不符的整批份额，也会展示同根但来源摘要被替换的投入，以及技术修订偏离冻结基线的组套产出。修前定向复现三项，见本轮原件 `red.log`。只选这三项，其余 26 项未执行。

### 页面核对与缺字段处理

[返回类型](../../../../cp6.web/src/api/wms/kitPlanning.ts)对应 [套件合同](../../../../CP6.Core/Services/Wms/KitPlanningContractV1.cs)、[原始库存维度](../../../../CP6.Core/Services/Wms/RmaInboundContractV1.cs#L23)和[切点合同](../../../../CP6.Core/Services/Wms/StockKernel/StockSourceCutContractV1.cs)。[页面](../../../../cp6.web/src/views/wms/KitPlanning.vue)仍在身份、请求序号、当前对象和冻结命令匹配后才采用返回。[比较函数](../../../../cp6.web/src/views/wms/kitPlanRecovery.ts)按合同区分 UUID 与业务文本，旧库存文本支持紧凑 UUID。先核必填，再遍历双方全部自有字段。仅允许合同中的空分支在省略和 null 之间对应。

| 返回 | 比较依据 | 缺字段处理 |
|---|---|---|
| 目标清单 | 计划引用、类型、状态、方向、数量及可用动作，按同页对象判重。 | 定义无方向和数量，订单两项必需。错误整页不采用。 |
| 份额 | [原料对应关系](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Commands.cs#L24)、[原段](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Stock.cs#L47)及[库存维度](../../../../CP6.Core/Services/Wms/KitCompositionV1.cs#L220)。按发生核产品完整引用、站点、技术、货主、用途、基本单位、精度、批次和池位置。同根多段须为同一完整原件。 | 缺原始凭证、来源引用、行键、维度或任何段错误均清整批。序列和载具须空，未跟踪批号时池批号为空串。 |
| 预览 | [投入和产出](../../../../cp6.web/src/views/wms/kitPlanResponses.ts)按发生、池、根、区间一一匹配，核每个完整 Root 和原物料，包括映射、技术、货主及单位。成品修订须为冻结基线，拆套组件逐个按原修订或不适用依据核对。重采切点的 cutId 与 observedAt 分别验编号和观察时间，其余稳定内容含原生水位均核对。 | 两侧同缺和单侧缺必填均拒绝，禁止显示和确认。可空包装倍数与基准引用允许省略，指定倍数或换算基准不得缺少。 |
| 写入和原键查询 | 双侧命令全文，结果的操作、对象、动作、引用、下一版本、状态、输入摘要格式和零效果。保留 R1 的草稿失效入口、拒绝提示和同键恢复规则。 | 只有不适用的命令分支可空。残缺或失联保留原键和原文，明确回滚才可同键重试，明确冲突还须查到完整异体才允许核对后退出。 |

首次返回的服务端摘要按格式核验，存在第二份依据时核对值。页面不重算库存事实、持久快照、Journal 摘要或生成批号。新增测试使用复核时的模拟业务输入和真实服务端类型序列化返回，未接入真实用户或库存。原 AC 与后继出口不变。

### R2 实测与复用

页面提交为 `5a5b2d2a15a7d82908e015f046ed27baced1b01f`，按指定提交 `a5345809ea2dfa67e8ae88c193f6e17f32d1823c` 普通合并。主线带入七个文档路径，无冲突，未改后端或身份目录。等锁期间本地 origin/main 前进到 `0c4bd69fb73e496dd24d5d7c23408ded76c8062d`，后续 48 个路径含后端，未接入本轮。复用结论限本次实际候选。

证据位于 `D:/CP6-test-artifacts/WP10-26/r2-20261222T191233Z/`。下列测试、类型检查与浏览器回放均逐次取得本机重任务锁。

| 证据 | 结果 |
|---|---|
| fixtures.log、[三组样本](../../../../cp6.web/src/views/wms/kitPlanningWire/sample.ts) | 将复核的单根、双根、相邻段各七份 JSON 按场景合并，解析值与 21 份输入逐一相同。类型检查要求接口新增键时同步补样本。 |
| red.log、web.log、web-cases.json | [复核场景](../../../../cp6.web/src/views/wms/KitPlanningWire.spec.ts) 29/29，修前失败的三项均转绿。原 106 项全部通过。旧样本补完整来源和切点，包装倍数缺失反例使用确实指定倍数的 BOX，空值省略另测。 |
| [逐字段探针](../../../../cp6.web/src/views/wms/KitPlanningFields.spec.ts) | 442/442。其中逐次改动双根样本 429 个叶子，含库存 123、预览 214、列表 12、写入 40、查回 40。其余 13 项验合法原样、重采、单侧与双侧缺失、错归属、同根矛盾、未知字段及混合技术分支拆套。合计五份 spec 577/577，零跳过。 |
| types.log、timing.txt、commands.txt | vue-tsc --build 退出 0。 |
| interaction.mjs、interaction.json、六张截图、browser-port.txt | 一次隔离浏览器回放，模拟传输与权限。读份额两次，错误产品整批拒收。预览三次，同根错来源、成品错基线均禁止确认，双根合法计划可确认。一次模拟写入后断线，刷新按原键查回，未重发，未决已清，页面异常为零。Vite 提示 envFile 参数已弃用，回环端口已释放。 |
| reuse-*.json、observed-main.json | 复用 R1 十项目 Release 构建、目录生成与逐字节比对、隔离 PG18 常规四例和此前 34 个不同通过实例。逐项核对旧 TRX 摘要与结果，目录生成不重复计数。本轮未重建、未另启 PG，未运行全量回归、真实专业审批、HTTP 全链或实物执行。 |

## 2026-12-22 接合 WP10-46 与单卡登记

草稿 #1502 的产品祖先为 `c09061d8a0057d5eceb6d04452f51075e4cf7a00`。本次普通合并本机 `origin/main` 的 `0c4bd69fb73e496dd24d5d7c23408ded76c8062d`，无冲突。相对原共同基线 `a5345809` 接入 48 个路径。套件原 32 个路径在合并后、补充本文前均与产品祖先相同。未改产品逻辑或测试断言。

### 库存数量与切点

| 核对项 | 依据和结论 |
|---|---|
| 形状与摘要 | [切点合同](../../../../CP6.Core/Services/Wms/StockKernel/StockSourceCutContractV1.cs#L53) 和 [组套返回](../../../../CP6.Core/Services/Wms/KitPlanningContractV1.cs#L42) 未变。仍用 WMS-STOCK-QUERY-1 和 STK-SOURCE-CUT/1。内容摘要覆盖池集、用途、评估方式与生效时刻、原生水位、覆盖状态、原因和完整事实。重采的 cutId 和 observedAt 不参与内容求等。页摘要另含清单、页序、游标、事实和状态。质量来源与阻断区间进入[限制事实](../../../../CP6.Core/Services/Wms/StockKernel/StockSourceFactsV1.cs#L130)，因此事实变动可改变摘要值。 |
| 采购质量与可用量 | [库存普通查询](../../../../CP6.Core/Services/Wms/StockOperationsService.cs#L25)和[对外切点](../../../../CP6.Core/Services/Wms/StockOperationsService.SourceCut.cs#L213)在本库且配置 IQC 提供者时用可串行化快照。[注册](../../../../CP6.WebApi/Configuration/StockReadTenancyConfiguration.cs#L58)依赖其他限制提供者。按[质量限制](../../../../CP6.Core/Services/Wms/StockKernel/StockIqcRestrictionsV1.cs#L43)，还须同一上下文、四类其他限制齐全、根与采购证据匹配。决定可用时排除未接受段，尚未应用的相应实物段受阻。当前依据不能证明时缺少覆盖，[投影](../../../../CP6.Core/Services/Wms/StockKernel/StockAvailabilityV1.cs#L154)给 UNKNOWN 和空可用量，与已证实无可用量的 0 分开。 |
| 套件内调用的限制 | [套件事务](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.cs#L40)用 Kitting 的 [ReadCommitted](../../../../CP6.Core/Services/Integration/OperationsOwnerV1.cs#L233)。[KitCut](../../../../CP6.Core/Services/Wms/StockOperationsService.Kit.cs#L12)直接在外层事务内采集，不调用对外 ReadSourceAsync。即使注入 StockIqcRestrictionsV1，该提供者在此隔离级别也会返回空覆盖，不能据普通库存查询的正数推断套件有可选份额。多个池中一处有缺口，整次采集为 UNKNOWN，IsComplete 拒绝，套件报 KIT_STOCK_COVERAGE_UNKNOWN，不取其他池凑数。路由读库或没有切点提供者则更早报 KIT_STOCK_USE_UNPROVEN。生产采购根经此组合成功制单未证。 |
| 选段、预览、确认 | [Eligible](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Stock.cs#L27) 固定 CONSUME、成品用途、本单和技术基线。账面及可用量均须 COMPLETE，剔除受控段并按根扣除限制区间。[取数与订单](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Commands.cs#L95)共用此判定。预览和新建、编辑、准备、批准各自重取，[计划](../../../../CP6.Core/Services/Wms/KitCompositionV1.cs#L164)重核库存摘要及选段，准备和批准再核指令。提交前复读事实、水位和内容，变化报 KIT_STOCK_CHANGED。页面只允许确认与预览相同的[冻结正文](../../../../cp6.web/src/views/wms/KitPlanning.vue#L431)。已提交的同键同体按原件恢复，取消仍只处理未发指令。 |
| 读权与写入 | [库存读权](../../../../CP6.Core/Services/Integration/OperationsAccessV1.Inventory.cs#L13)的质量观察限原环境和事务。[披露](../../../../CP6.Core/Services/Wms/StockOperationsService.SourceCut.cs#L177)在读取及终检重核池、用途、流水、价格和来源，IQC 原件还查[任务与决定](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Stock.cs#L49)。历史切点不因新决定改写。[PendingPurchaseRoots](../../../../CP6.Core/Services/Wms/StockKernel/StockQuantityControlV1.cs#L153)仅扩大内部可见性。[来源写入](../../../../CP6.Core/Services/Wms/StockMovementService.SourceControl.cs#L40)在传入采购质量参加者时核准对应根、记录使用，其他新增占用仍过原门。套件计划未调用此写入或实物过账。 |

### 验证、复核与生效条件

证据目录为 `D:/CP6-test-artifacts/WP10-26/ledger-20261222T204435Z/`。构建和测试逐步使用 heavy-guard，HEAVY_WAIT 为 14400。运行器记录合并提交前的 HEAD，实际源码树见 inputs.json。

| 证据 | 结果与边界 |
|---|---|
| commands.txt、timing.txt、build.log | 一次十项目 Release 构建，/m:2，退出 0。313 条警告，未见套件计划文件警告。 |
| gates/summary.json、gates/results、verification.json | PG18 隔离端口 55972–55977，Release --no-build --jobs 1，单组上限 900 秒。三组 5/5，0 失败、0 跳过。p001 采购读数 1 项，p002 目录与身份依赖 2 项，p003 套件 2 项。最长一组 144.4 秒。核过三份 TRX 摘要和方法名，六个端口均已释放。 |
| [采购读数](../../../../CP6.Tests/Erp/StockIqcApplicationPostgreSqlTests.cs#L233) | 外部库存读数与新切点对专业依据失证给 UNKNOWN 和空可用量，撤权隐藏。正常值 60，更新后受阻为 0，再应用为 35，旧切点摘要不变且仍为 60。该例模拟另外四类限制。 |
| [双根](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L128)与[查询门](../../../../CP6.Tests/Erp/KitPlanningPostgreSqlTests.cs#L244) | 实际库存原件、模拟专业资料与限制来源。两根投入 12 和 8，产出 10 EA，预览和批准指令一致，零数量效果。拒绝覆盖未知、摘要过期、第二段不足和重复。验证当前披露、终检回滚、40001 整笔重试及提交回包丢失后原键恢复。采购读数与套件拒绝为分开验证，未串接生产 IQC 与套件制单。 |
| inputs.json、上节 R2 原件 | 43 个相关文件的 Git 内容一致，前端变动仅五个采购质检文件。核对三组七类样本、五份 spec 的 577 条用例记录、类型检查退出码和模拟交互记录后复用 R2。未重新生成样本，未重跑页面或全量回归。 |

首轮独立复核为 **FAIL**，23 项页面反例中 15 项失败。涉及预览与命令不符、份额错配、UUID 重复、确定异体仍报未知和换算拒绝提示。R1 增量独立复核为 **FAIL**，原 23 项已通过，29 项中仍有 3 项失败，分别为第二根产品、同根来源摘要和产出技术修订不符。原件在 `D:/CP6-test-artifacts/COORD/REPORTS/WP10-26/` 下的 `WP10-26-VERIFY/RECEIPT.md` 和 `WP10-26-VERIFY-R1/RECEIPT.md`。R2 已改，执行方结果见上节，尚待独立复核。

本次只登记 WP10-26。交付字段 source_sha、remote_main_sha 均指已推送产品祖先。R2 增量、本次接合与登记须在同一次独立复核中通过，随后随 #1502 受保护合入 main 并回读确认，单卡 DONE 方生效。复核失败则不合入登记。WMS-KIT-01、原 15 条 AC 与两项修订仍按上表保留出口。WP10-27 负责实物、反拆、争用、撤销和恢复，WP14-04 至 WP14-09 分别承接跨域采用和演练。未覆盖真实大原件审批、生产专业来源正路径、新命令 HTTP 全链或网络等时。

## 2026-12-22 接合 WP08-19 与台账并集

从 `30c8fb3d828180f89a78819fb10039c97ccf996a` 普通合并本机已核主线 `984f003f8e3ae31d885813f1252133837ddf3b23`（#1506）。合并提交同时包含本说明和台账结果。WP08-19 改动工单采纳，套件引用的 QualitySpecificationRuntimeV1 合同未改。两侧业务和测试文件各自保留原版。复用上节采购读数、双根、查询恢复及 R2 页面证据，核对见 `D:/CP6-test-artifacts/WP10-26/sync2-20261222T210552Z/inputs.json`。

- 身份目录逐项取并集，2549 个触发器、787 个函数、373 条迁移，无遗漏或重复。20261220231000 先于 20261222150000。隔离 PostgreSQL 18 仓内生成器重放 1/1，Core 目录和身份依赖与暂存及工作区逐字节一致，见同目录 union.json、replay-check.json。
- 十项目 Release 构建一次，/m:2。55972–55977 端口，--no-build、--jobs 1、每组上限 900 秒。常规目录、身份依赖和套件前滚授权 3/3，0 失败、0 跳过。生成和常规比对为同一方法的两个模式，见 verification.json。
- 保留两卡原登记及变更记录，去掉另一侧增量可分别还原父版。官方工具 --write 和 --report 通过，候选 212/408。原登记工时保留至各自快照，本次接合计入开发，台账另计，增量见 RECEIPT-LEDGER-S2.md。

本轮复核安排取代上节的同次复核安排。WP10-26-VERIFY-R2 正在单独复核页面 R2 增量。WP10-46 和 WP08-19 的两次接合及台账另行复核。两项均通过、随 #1502 受保护合入 main 并回读确认后，WP10-26 登记才生效。原验收出口与 WMS-KIT-01 状态不变。

## 2026-12-23 WP10-26 第三轮页面返工

本轮以 UTC 记时。R2 独立复核为 **FAIL**。原 29 项通过，补充 10 项中 7 项通过、3 项失败。复核原件在 `D:/CP6-test-artifacts/COORD/REPORTS/WP10-26/WP10-26-VERIFY-R2/` 的 RECEIPT.md、KitPlanningExtraR2.spec.ts 和 extra.log。R3 为获批的最后一轮返工。开工提交 `725e728ee683c8945580154aa1cce1919a5e00b3` 已含本机主线 `984f003f8e3ae31d885813f1252133837ddf3b23`，未再次接合。

### 原单与返回内容核对

| 核对位置 | 已有原件与服务端依据 | 页面处理 | 缺字段处理 |
|---|---|---|---|
| 查看、进入拆套、构造选料请求 | [订单状态转换](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.cs#L129)、[指令版本](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Commands.cs#L127)和[订单递增](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Commands.cs#L194)。[组成签发](../../../../CP6.Core/Services/Wms/KitCompositionHistoryV1.cs#L67)使用物理指令编号。 | [共用原单核对](../../../../cp6.web/src/views/wms/kitPlanResponses.ts#L102)仅接受已批准组套。订单、指令、组成各按 KitPlan、KitInstruction、KitComposition 的完整 Owner 校验，编号按 UUID 值相同。草稿最后一次保存后冻结、批准各推进一版订单，指令不变，组成固定为第 1 版。摘要各自验格式，仅在相同类别的两次读取间比较。新拆套单另有编号。[修改拆套草稿](../../../../cp6.web/src/views/wms/KitPlanning.vue#L271)按已存前驱通过普通详情读取原单，核组成、定义和产出发生。 | 必需引用及 owner、id、version、digest 缺失、空值、错归属或错版本均拒绝。无组成的合法历史单仍可查看，不提供拆套入口。重读缺失或发生变化时停止，不发送错误前驱。 |
| 选料和预览投入 | [已提交组成](../../../../CP6.Core/Services/Wms/KitCompositionHistoryV1.cs#L29)须有唯一产出和追踪批号。[库存筛选](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Stock.cs#L54)按池、原产出根、原批号和发生选段，[计划](../../../../CP6.Core/Services/Wms/KitCompositionV1.cs#L186)再次核根、批次和区间。 | 用原单唯一产出的 occurrenceId 和 lot 约束[每段可用份额](../../../../cp6.web/src/views/wms/kitPlanResponses.ts#L136)。拆套每段须为 TRACKED，lotCode 同时等于原批号和所在池批号。[预览](../../../../cp6.web/src/views/wms/kitPlanResponses.ts#L234)先重核原段，再按发生、池、根、区间逐条核销并比较整根。详情未提供实物根证明，不将通用库存 source 当作组成。 | 产出缺失、多条、发生错位、缺批号或任一段矛盾即整批不采用。重新选料先清旧段和预览，重新预览先撤销上次确认资格。选料不符提示“份额与原单不符，请重新读取”。 |
| 原单产出与新计划批号 | [产出构造](../../../../CP6.Core/Services/Wms/KitCompositionV1.cs#L200)使用 [小写十六进制摘要](../../../../CP6.Core/Services/Integration/MainOwnerOperationJournalV1.cs#L58)的前 24 位。 | [批号格式](../../../../cp6.web/src/views/wms/kitPlanResponses.ts#L11)只接受 K 加 24 位小写十六进制。页面不重算摘要。新建拆套的表单、确认按钮、未决记录和成功提示按方向显示，新增[五种语言词条](../../../../cp6.web/src/views/wms/kitPlanMessages.ts)。 | 非字符串、空串、位数错误、错误前缀、大写或非十六进制内容均不能作为有效预览显示或确认。 |

[草稿清理](../../../../cp6.web/src/views/wms/KitPlanning.vue#L172)同步清原单依据。新建、切换单据或版本、关闭、重查、筛选翻页、身份与权限变化、成功以及冲突核对退出均沿用集中重置。改稿与重取份额作废原预览和请求键。提交前保留 UNKNOWN，直返和查回仍共用原键、原正文和完整回执比较。拒绝或迟到响应沿用原有身份、请求序号和草稿判定。切点重采仅 cutId 和 observedAt 可变化，分别校验有效性。

### 三项矛盾返回的实际影响

| 情形 | 当前服务端正常路径 | 影响与本轮处理 |
|---|---|---|
| 另一单的组成 | [读取详情](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.cs#L106)按本单取已提交证明。证明核对原单、指令与计划，组成编号来自该指令。正常签发不会跨单。 | 模拟替换组成会使页面按另一前驱请求。[解析前驱](../../../../CP6.Core/Services/Wms/KitPlanningOwnerV1.Commands.cs#L66)以收到的前驱找单，不能代替页面判断用户打开的是哪张单。已在读取、重读和选料前拦截。 |
| 原批不符而池、根和投入相互一致 | 上表的组成证明、库存筛选和计划复核均限定同一原产出批次。真实库存变化可能导致无可选段或拒绝，不能据此产生任意替代批次。 | 模拟替换三处会让用户确认错误批次。已按原产出重核整批，保留真实空批、改稿及晚到响应场景。 |
| 非法首发计划批号 | 当前生成逻辑固定前缀和摘要截取长度，正常签发无法产生占位文本。 | 模拟占位文本可误导确认。现按格式丢弃，批号不随订单命令回写。 |

三项均在本轮派工范围内修复，未据模拟写入推断服务端采纳或库存变动。未新增待登记的矛盾返回。

### 增量验证与生效条件

证据根为 `D:/CP6-test-artifacts/WP10-26/r3-20261223T025223Z/`。本轮测试的重任务队列记录见 commands.txt、timing.txt。五组样本使用服务端 DTO 与计划生成逻辑。新增 exempt、reverse 分别从复核的七份模拟业务原件合并，14 份逐项解析相同，见 wire.json。专业输入、历史组成证明、观察记录、权限和传输均为模拟。

- red.log 第 14–18 行保留修前 3 项失败，另 36 项被筛选。web.log 第 7–26、124–128、581–631、661–664 行与 web-cases.json 记录五份 653/653，0 失败、0 跳过。按文件和用例名核实原 577 项均在。新增 [10 项复核场景和 10 项拆套交互](../../../../cp6.web/src/views/wms/KitPlanningWire.spec.ts#L72)、[5 项语言检查](../../../../cp6.web/src/views/wms/KitPlanningResponses.spec.ts#L265)及 [51 项字段检查](../../../../cp6.web/src/views/wms/KitPlanningFields.spec.ts#L71)。保留原 429 个逐叶变异，新增非空前驱 12 项和不适用依据 20 项，逐项改动 owner、id、version、digest。其余 19 项覆盖引用缺值、版本关系、唯一产出、追踪方式和批号格式。
- types.log、timing.txt 记录 vue-tsc --build 退出 0。一次本机回环浏览器回放验证错单无法进入拆套、错批号不展示份额、非法计划批号和错批投入均不保留旧预览。合法拆套模拟读取份额 2 次、预览 4 次、提交 1 次，断线刷新只查原键，核实后清未决，无页面异常。见 interaction.mjs、interaction.json、七张截图和 browser-port.txt。Vite 提示 envFile 选项弃用。模拟传输没有实测 400、404、409、422 的 HTTP 响应头，控制器的 [NoStore 声明](../../../../CP6.WebApi/Controllers/Wms/KittingController.cs#L15)仅作静态依据。
- verification.json、inputs.json 核对开工头与上次接合的测试树，差异仅为交付说明。此次产品增量限页面、用例、样本和本文，未触及后端、身份目录或依赖。复用上两节构建和隔离 PostgreSQL 验证，未重建、重跑数据库或全量回归。真实专业审批、生产来源、实物执行和端到端 HTTP 仍未覆盖。

本节更新前次待复核状态。**R2 页面复核 FAIL，R3 页面待独立复核**，两次主线接合及台账另待复核。开发有效上限由 14,400 秒增加至 16,200 秒，超原预算部分按 #1503 实际计入缓冲，复核和登记另列。台账交付字段使用本地 R3 产品提交，未据此认定远端采用。仅在各项复核均 PASS、随 #1502 受保护合入 main 并回读确认后，单卡 DONE 才生效。WMS-KIT-01 保持开放，15 条原验收和两项修订的剩余出口仍见上表，WP10-27 与 WP14-04 至 WP14-09 分工不变。
