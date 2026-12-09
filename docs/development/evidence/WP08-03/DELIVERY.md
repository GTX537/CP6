# WP08-03 真实工单创建、工程快照与 CP22 接收

| 卡级边界 | 候选实现 |
| --- | --- |
| 采用 WP08-17 原执行意图 | 以原预留根创建工单头，将 WP08-17 原请求字节与实际工单号记录到 `ExecutionIntentService.CreationJournal`。MES 工单原键与制造快照按同一事务提交。 |
| 在已采用用途下真实建单 | 具名创建调用 REL 预约、用途许可及偏离参加者。客户端只能选择已存在的原意图、准入原件和有权归属。用途条件、状态、数量及工程组成由服务端确定。 |
| 冻结工程资料 | 采用准确基线及 WP05-39 工程切点，记录冻结工序、材料位置、现场、用途、授权范围和原预约份额。配置替代引用真实解析记录并经原解析器复核。 |
| CP22 接收 | 计划来源预算参加者在建单事务持有原份额和最终核对，并与同一根、快照、原键、预算结果一次提交。准确来源份额进入原请求匹配。真实 PLAN-PO 注册及原槽联验由 WP06-11 接入。 |
| 技术后继和恢复 | 新工程版本由工程 Owner 追加。已存工单快照由原键与自己的摘要定位。原结果输出重查当前读权，确认未知继续使用同一原键。 |

开工主线 `4596860f5ec1de47fdbec65da02965c4b1864552`，使用 DEV-2 的 `codex/wp08-03`。首次核对 12 张直接前置及递归纳入的 68 张前置与拆分余卡全部 DONE。WP10-14 合入后以 `d12b5d74b72f210e1f64e4c57a5f7678013d5a61` 为候选基线，Core 审查目录依据两张卡的迁移重生成。本卡按接续裁定采用已提交工程切点和其他参加者的准入锁，任务台账由总控维护。 [执行原件](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z>)

## 准入与锁序

| 顺序 | 资源 | 获锁者与作用 |
| --- | --- | --- |
| 1 | Main 认证根及 MES 原生业务图 | `OperationsOwnerV1.ExecuteAsync` 从无调用方事务的连接开始，以现有业务图顺序取得授权及后续写入所需保护。 |
| 2 | 租户与环境的 Scope 租约 | `ScopeAuthorizationFenceV1.AcquireAsync` 保持同连接 ReadCommitted。读写权限和当前字段、对象资格仍按现有 Owner 门判断。 |
| 3 | REL 预约根 | 预约 Owner 沿用旧 Bind／Reserve／Close 的 advisory 锁键。 |
| 4 | MES 原执行键及预留根 | `ExecutionIntentService.HoldPendingAsync` 取得原意图行锁，明确核对原主体、原键、预留根和摘要。 |
| 5 | REL 用途许可根及工程来源 | REL 预约参加者沿用用途许可的 Dispatch 锁，读取当前已提交许可与预约，保留工程、现场与权限的原复核。 |
| 6 | DEV 源修订及有序 Scope | 必要路径采用 DEV 原 Claim，按原政策服务的顺序持有修订及逐 Scope 锁，逐项核对原 seal。无偏离路径采用签署许可中的明确适用性依据。 |
| 7 | CP22 原预算及工程切点 | 计划来源走同事务参加者，工程版本走 WP05-39 切点和原解析器。完成准入复核后才写入工单及日志。 |

根锁登记沿用主线事务本地 `set_config` 模式。保存点撤销会同时撤销取得的锁和登记。原 REL `ConfirmAsync` 对旧调用方的当前语义仍按历史用例复核。主要探针包括 `Wp0803_admission_locks_each_root_once_and_reacquires_after_savepoint`、`Wp0803_owner_close_waits_for_admission_and_late_commit_is_observed` 与 `Wp0803_work_order_adopts_original_intent_and_recovers_lost_commit`。

## 原键读门与旧写者

| 入口 | 原件与读门 |
| --- | --- |
| 创建同体重放 | 先核 MES 原意图与原主体，再复用普通工单对象查询权限，最后比较已保存的原请求。 |
| 原意图结果查询 | 原执行键、预留根与摘要同时匹配，原结果仍须工单当前可见。未确定的结果保留 UNKNOWN。 |
| 指定工单快照查询 | 普通工单读门后核对快照 ID 与同一根的冻结结果，并复核冻结基线、许可预约及适用偏离披露权限。 |
| 旧工单读写 | 新库触发器为已提交准入根保护建单头、原键和删除边界，并允许既有授权的生命周期写入。普通工单沿用原表、权限和输入合同。 |

接口、页面和权限反射登记只增具名入口。旧的通用 WorkOrder 创建、查询与恢复入口继续由原服务处理。新页面保留同身份、同执行键的完整建单请求。需要偏离时，同时保存原许可和预约对应的全部 Claim seal。原请求重试遇到当前失读时仍保留入口，以准确匹配的原结果或明确关闭结束未知恢复。

| 共用文件 | 必要性、追加范围与旧调用证据 |
| --- | --- |
| `WorkOrderService.cs` | 让具名入口复用原序列和建单逻辑，并传入预留根。旧建单省略该参数时继续使用原分配和验证路径。验证组为 WorkOrder、ProductionResult 和 WP08-17。 |
| `WorkOrderService.Owner.cs` | R1 让旧草稿编辑在替换工程子项前经过建单头冻结门。沿用旧授权、输入校验和保存事务，保留未采用根的编辑语义。反例仅改变已准入根的工序投影，仍需拒绝。 |
| `OperationsAccessV1.WorkOrderCreation.cs` | 在原部门绑定流程接受服务端已预留根。旧请求的缺省参数、权限版本以及部门决定继续由原路径核对。验证组为 WorkOrderCreation 和 WP08-17。 |
| `WorkOrderController.cs` | 追加具名创建、原键和快照三个 POST 入口，原通用编辑与状态入口继续绑定原服务和动作。验证组为 WorkOrder 与权限反射。 |
| `OwnerPermissionRoutes.cs` | 以 HTTP 动词与路由模板追加三个事务内判权入口。既有反射清单及种子断言沿用原文件。 |
| `ExecutionIntentPanel.vue` | 原面板按准确执行意图加载具名建单，复用准备好的 REL／DEV 原件。原意图检查、登记和原操作关闭由原入口处理。验证组为工单相关 Vitest。 |
| `OwnerAdmissionLocksV1.cs` | 新增同连接的事务本地持锁登记。记录原锁身份，随保存点回滚，继续由各 Owner 的原锁函数实际取锁。H3 用双连接与 SQL 计数验证重用及重取。 |
| `ExecutionIntentService.cs` | 让 REL、DEV 和建单共享同一意图锁。原数据库函数与租户、键、摘要判定保留，仅追加本事务持锁去重。验证组为 WP08-17 与 H3。 |
| `ReleaseReservationContract.cs` | 追加内部原意图和签署策略属性，使建单消费持锁原件。既有公开确认继续返回原预约。验证组为 REL 与真实建单。 |
| `ReleaseReservationService.cs` | 在准入和最终确认沿用 Bind／Reserve／Close 的预约根锁，追加同事务去重和租约复核。确认仍重读同一事务内旧调用方写入的关闭，保持原错误合同。证据为 REL 旧组及 H1 预约关闭竞争。 |
| `ReleaseUseAuthorizationService.cs` | 用途许可根沿用已有 Dispatch advisory 锁键，追加事务内重复锁登记。旧许可写入和错误合同由 REL 用途组复核。 |
| `ReleaseUseAuthorizationService.Reservations.cs` | 在预约最终当前许可判定持有原 Dispatch 锁，保障并发暂停不会改写准入结论，保留原摘要比较和 412。证据为 REL 旧组及 H1 许可暂停竞争。 |
| `DeviationClaimRules.cs` | 追加内部 Claim 原回执及有效窗口，让建单冻结已证明的偏离见证。旧调用方仍由原公开确认读取决定。验证组为 DEV Claim。 |
| `DeviationClaimService.cs` | 在准入确认复用原修订和有序 Scope 锁防止政策竞态。普通策略检查的缺省行为保留。证据为 WP05-33 旧写者、跨租户用例及 H1 政策停止竞争。 |
| `EngineeringDeviationPolicyService.cs` | 保留策略写者的原 advisory 资源和全序，追加本事务持锁识别。验证组为 DEV 及 H1 政策停止竞争。 |
| `EngineeringBaselineSourceFenceV1.cs` | 使用原工程源锁身份，登记随保存点回滚，确保后续引用重取真实锁。原工程更新保护仍沿用原路径。验证组为 BOM／ROU／REV、WP05-39 与 H3。 |
| `ConfigurationSubstitutionService.cs` | 新增已登记解析的具名采用并允许传入同一个工程切点。旧解析缺省建立自己的切点，原门和结果仍按 WP05-39 的用例验证。 |
| `EngineeringIterationService.cs` | 给具名建单追加显式 40P01 重试选项。旧调用默认仍只重试已确认 40001。真实建单注入两种 SQLSTATE 及确认丢失，工程上游组覆盖旧调用。 |
| `ReleaseUseAuthorizationTests.cs` | 测试夹具追加可选工单权限，用于真实准入的隔离场景。旧许可组继续走缺省夹具，既有断言沿用。 |

## 验收探针

| 原验收 | 核验入口 |
| --- | --- |
| 同原意图只创建唯一工单，技术后继保旧快照 | `Wp0803_work_order_adopts_original_intent_and_recovers_lost_commit` 覆盖 TRIAL 和 ENGINEERING，按原键比对唯一根、实际工单号、冻结摘要与技术后继。 |
| 客户端不能任意赋状态或凭当前 BOM 重建旧义务 | 具名 DTO 拒绝未声明字段，工单初态由服务端给定。工序与材料从准确冻结原件读取，快照读回校验已保存的摘要。 |
| 缺许可、预约或应有 DEV 时拒绝创建 | 原 REL/DEV 提供者为准入边界，原许可的正式后验路径保持 RequiredFenced。新场景覆盖缺预约零写，并复用许可暂停、预约关闭和 DEV 规则停止的对抗探针。 |
| 跨租户、失权及原结果披露 | 原意图、预约、工程原件、工单及快照都走同事务当前租户和各 Owner 读门。`Wp0803_cross_tenant_and_revoked_add_cannot_create_an_effect` 核对不同租户和失去新增权限的请求。缺失子键与失权场景经 MVC 过滤器核对 404 响应。 |
| 已提交原件保留，UNKNOWN 使用原键 | 本地前滚探针覆盖原件保护。建单 SQL 分别注入 40001 和 40P01，提交成功后另注入确认丢失。前端用例验证保留输入并按原键重试。 |
| CP22 原键与来源预算 | `Wp0803_cp22_simulated_budget_and_work_order_roll_back_and_commit_together` 在隔离数据库登记明确标记的模拟份额。第二腿拒绝后检查整笔回滚，同一原意图再建单并核对预算和工单一并提交，换来源重放返回原输入冲突。 |

本地已通过真实 TRIAL、ENGINEERING、原键恢复、H1 四方竞争及晚到提交、CP22 预算与原预约错配、跨租户和当前撤权、受限旧写者原地前滚。前端受影响的 27 项和类型检查均通过。MES 旧入口组 54 项中的五项财务失败在准确主线逐项复现。 [执行计数与 TRX 摘要](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z/RESULTS.md>)、[A–H 自查](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z/SELFCHECK.md>)、[主线对照](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z/BASELINE.md>)

## 迁移

在本地隔离 PostgreSQL 前滚 `20261208165000_MesWorkOrderIntakeV1`。冻结资料与结果沿用已有不可变操作日志。工单触发器以原行上的租户和根辨识已经采用的原件。触发器函数固定 `search_path`，PUBLIC 和其他角色无直接执行权。R1 直接更新该迁移。依据为 [WP08-03 范围及正反例](../../task-plans/WP08.md#L196) 与 [MES-WO-01 生命周期与工程边界](../../../design-handbook/modules/MES-WO-01.md#L22)。

### 冻结列与原件

| `T_WorkOrder` 列 | 保护的内容 |
| --- | --- |
| `TenantId`、`Id`、`WorkOrderNo` | 准入租户、预留根和真实工单号。 |
| `OrderNo1`、`OrderNo2`、`OrderNo3`、`WebOrderNo`、`CustomerCd` | 旧头表的建单来源及客户投影。 |
| `ProductCd`、`ProductName`、`ProductionQty`、`BaseCd`、`LotNo` | 建单的工程、实际工单范围及生产数量投影。 |
| `DeliveryDate`、`PlanStartDate`、`PlanEndDate`、`Priority` | 建单头上的原计划投影。 |
| `Creator`、`CreateDate`、`IsDeleted` | 创建审计及原件存续。物理删除也经过同一保护。 |
| `Remarks` | 原头备注。现有取消动作写入的取消原因见运行态表。 |

准入原键和制造快照引用实际落在 `cp6_main_owner_v1.operations` 的工单、快照及原意图回绑记录。源技术版本、基线、配置、原发生、工程／经营物料及单位、用途、REL 预约、DEV seal 与 CP22 份额均随原合同保存。沿用该日志的不可变保护。头表保护保留这些原记录关联的租户、Id 与工单号。旧编辑即使只替换工序或物料，也在原授权事务中记录本次编辑的工单根并触发头表冻结检查。记录仅增加检查，随事务结束清除。

### 运行态列

| `T_WorkOrder` 列 | 已有写者与语义 |
| --- | --- |
| `Status` | 旧下达、开始、暂停、恢复、完工、质量检验状态和取消状态。状态及当前授权由各自原入口判定。 |
| `CompletedQty`、`DefectQty` | 旧报工、完工累计的实际良品和不良量。 |
| `ActualStartDate`、`ActualEndDate` | 开始和末道工序完工的实际时间。 |
| `Modifier`、`ModifyDate`、`RowVersion` | 既有写入审计和 PostgreSQL 乐观并发版本。 |
| `Remarks` | 仅在转入旧取消状态时放行原取消原因备注。 |

关闭在设计里是独立决定。现有 `WorkOrderStatus` 与旧工单路由提供完工、检验及取消，`operations/{operation}/close` 关闭的是未决定的建单操作。完整工单关闭归 [WP08-15](../../task-plans/WP08.md#wp08-15)，制造完成及全执行关闭归 [WP08-09](../../task-plans/WP08.md#wp08-09)。生命周期回归到旧质量检验更新落库，正式工单关闭待对应 Owner 实现。 [MES-WO-01 完成与关闭](../../../design-handbook/modules/MES-WO-01.md#L65)

## 原 AC 和后续依赖

164 个改挂原编号、台账行、前置证据及原场景后续去向见 [AC 映射](AC.md)。R1 逐行补齐复核指出的 95 处。MES-WO-01 的其他连续场景按 WP08-17 的逐条验收入口承接。正式 Purpose、已采用后的实际 DEV 多限制联合链及后验专业消费者由 WP08-18 接入。

设计依据为原任务的源引用，共十一项。 [数据库基线](../../08-postgresql-baseline.md)、[实施评估](../../assessments/20261011/implementation-assessment.json)、[MES-WO-01](../../../design-handbook/modules/MES-WO-01.md)、[规划夹具生成工具](../../../../tools/build_planning_fixture_patches.py)、[计划与材料映射](../../../design-handbook/remediation/05-planning-material-mapping.md)、[夹具 README](../../../design-handbook/remediation/assets/planning-fixtures/README.md)、[生成配方](../../../design-handbook/remediation/assets/planning-fixtures/generation-recipe.json)、[补丁](../../../design-handbook/remediation/assets/planning-fixtures/patches.json)、[闭环清单](../../../design-handbook/remediation/assets/planning-fixtures/planning-closure-manifest.json)、[验证清单](../../../design-handbook/remediation/assets/planning-fixtures/validation.json)、[操作目录](../../assessments/20261011/catalogs/operations.json)

| 直接下游 | 采用的本卡原件 |
| --- | --- |
| WP05-07 | 从工单快照关联原工序、工具和文件引用。 |
| WP05-22、WP05-23 | 采用试制实际工单、原范围、原执行意图回绑作为受测对象。 |
| WP05-25 | 以不改写的原工单快照追踪工程变化的影响。 |
| WP06-11 | 采用 CP22 接收、同事务预算参加及原执行键回读。 |
| WP08-04 | 采用固定根、用途、范围和发生工序，建立真实下达与当前准入。 |
| WP08-05 | 采用准确的冻结材料位置与用量依据。 |
| WP08-10 | 采用固定根和完整的工序集合。 |
| WP08-18 | 采用实际工单、用途预约、偏离引用及原键回执联调正式生产。 |
| WP14-05、WP14-08、WP14-09 | 按各卡的制造闭环、撤权与未知恢复、旧写者兼容演练采用真实根及源回执。 |

生产部署、实际库迁移和写者切换依照 WP14 逐次授权。席位与分支处置由总控逐卡复核。

## 复核经过与关闭口径

候选产品提交为 `5badf56fecfa869b019afcbf6e8f3d7c9e12b0a7`，其交付与本台账同属 [Draft PR #1403](https://github.com/GTX537/CP6/pull/1403)。

1. 首轮总控复核 **FAIL**：已准入旧工单的下达被 `23514` 拒绝，另有 95 行原 AC 缺具名去向。其他通过或未覆盖范围按[原复核回执](<D:/CP6-test-artifacts/WP08-03/coord-verify-20261209T002413Z/RECEIPT.md>)保留。
2. R1 修复旧工单生命周期写入并补齐 95 行去向，最终后端 340 项中 334 通过、6 项与最新主线逐项同指纹；生命周期回归 2/2、权限 137/137、前端 27/27。R1 原回执末行为 **BLOCKED**，原因是独立关闭口径待裁定；失败及阻塞记录不改写。[R1 回执](<D:/CP6-test-artifacts/WP08-03/r1-20261209T150755Z/RECEIPT.md>) · [逐项结果](<D:/CP6-test-artifacts/WP08-03/r1-20261209T150755Z/RESULTS.md>)
3. 总控裁定旧工单无独立关闭状态，旧生命周期验收为下达、报工、完工、检验至 `Inspected`，另验旧取消；独立关闭由 WP08-15 接续。随后总控窄复核 **PASS**：候选 213 项中 208 通过、5 项与主线逐项同指纹，权限 137/137、独立探针 2/2、迁移及目录 13/13。草稿图编辑的事务本地设置与保存处于同一显式事务。[窄复核回执](<D:/CP6-test-artifacts/WP08-03/coord-verify-r1-20261209T174824Z/RECEIPT.md>) · [总控裁定记录](<D:/CP6-test-artifacts/COORD/AUTORUN-20261126.md>)

以上计数存在包含关系，不相加；同指纹失败仍按失败记录。正式生产采用、全部原目标 AC、必需修订及真实 PLAN 来源仍须下游独立验收。

## 原 gap 改挂

保留各条 `source_cases` 的原值和顺序；下表均为改挂，并非关闭。各原编号的前置证据与具体去向见 [AC 映射](AC.md)。

| 目标与原 gap | 原案例数 | 新责任卡 | 本卡已交付及剩余出口 |
| --- | ---: | --- | --- |
| ENG-REV-01 gaps[4] | 25 | WP08-18 | 已有真实根、回绑及冻结快照；正式用途和生产、DEV 多限制由 WP08-18 联验，真实计划来源由 WP06-11 接续，其他工程、计量和资格逐项按 AC 映射。 |
| ENG-BOM-01 gaps[0] | 47 | WP08-18 | 已有准确冻结原件与配置解析采用；正式工单、生产快照、同名异物料及双厂映射逐项复测，WP05-40 与 WP05-27 按原分工接续。 |
| ENG-ROU-01 gaps[0] | 43 | WP08-18 | 已有准确冻结原件与配置解析采用；按路由原编号复测正式工单与实际生产，WP05-40 与 WP05-27 按原分工接续。 |
| ENG-BOM-01 gaps[3] | 4 | WP08-04 | 已有建单根、原键和许可／预约准入；在真实下达门复核缺失或失效许可，并按 AC 映射接续其余原场景。 |
| ENG-ROU-01 gaps[3] | 5 | WP08-04 | 已有建单根、原键和许可／预约准入；在真实下达门复核缺失或失效许可，并按 AC 映射接续其余原场景。 |
| PLM-REL-01 gaps[17] | 40 | WP06-11 | 已有真实建单、回绑和模拟 CP22 同事务验证；真实 PLAN、PR／WO／调拨、四阶段链路及跨租户原恢复待联验。 |
| MES-WO-01 gaps[0] | 原条目无该字段 | WP08-05 | 已有根、冻结材料和回绑；WP08-05 联验材料义务并协调 WO-AC-079／17.1 下载鉴权，WP08-18 联验 WO-AC-008 的 WAITING 与恢复。 |

## 有效时间与生效条件

按总控派工卡和原始时间记录，首轮约 1,039 秒，续做从 2026-12-08 16:41:15Z 至总控约 23:06Z 停进程约 23,085 秒，R1 为 9,424 秒，合计约 **33,548 秒**。续做约 3,360 秒模型挂起如实计入；其 launcher 次日 00:20:44Z 退出时在等待后台汇总，不计入有效时间。首轮及续做时间按原记录的秒级精度取近似值。独立复核和本次台账工作不计入。

L 卡预算 28,800 秒，超出约 4,748 秒计缓冲；强制拆卡线 43,200 秒，本卡不新增拆分。起止依据分别为 [首轮记录](<D:/CP6-test-artifacts/WP08-03/dispatch-20261208/run.done>)、[续做记录](<D:/CP6-test-artifacts/WP08-03/resume-dispatch-20261208/run.done>)、[R1 记录](<D:/CP6-test-artifacts/WP08-03/r1-dispatch-20261209/run.done>)及[派工卡](<D:/CP6-test-artifacts/WP08-03/WP08-03-LEDGER-CARD-20261209.md>)。

本报告及台账中的 DONE 为卡级登记，须 PR #1403 合入受保护 `main`，且总控核实远端同时包含产品候选和台账提交后生效；实际合并 SHA 以总控回执为准。MES-WO-01 整体维持原 `GAPS_ASSIGNED`，其原 AC 和修订验收不得据此记为通过。
