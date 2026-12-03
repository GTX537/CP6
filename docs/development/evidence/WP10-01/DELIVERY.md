# WP10-01 库位初始化与类型化容量

## 范围与不变量

Main DEV-1 从 `0a8d7e29841c89a3955a18bb25c8a7502b48e800` 领取本卡。仓库、Site、层级与库位复用原 Owner 身份。手工和 SPACE 正式创建共用初始化，复用旧库位保持原控制。原正向验收要求 typed 数据齐证后进入独立启用流程。反向验收要求能力缺失时零正式创建、跨租户及当前无权的新效果被拒、已提交原件保留且按当前披露权读取，UNKNOWN 只能恢复原键。

| 不变量 | 验收观察 |
| --- | --- |
| 新库位只有一份原生身份，稳定父节点和仓库由当前权限、Site、层级策略与前驱确定。 | 手工创建和源创建均得到 DRAFT、QUARANTINED、blocked、不可拣选。容量 UNKNOWN 和预占未知在接口保留各自语义。 |
| 初始化参加者借用外层事务。缺少已登记且有效的旧消费者 Fence 时，所在组没有正式写集。 | 同批第二项失败、外层主动回滚、序列化失败和提交确认丢失分别核对库位、层级及原回执。 |
| REUSE_EXISTING 按准确对象和版本处理，不调用创建逻辑。 | 成功、过期与拒绝后逐项核对旧库位的容量、预占、控制、规则与身份。 |
| 类型化容量引用原字典、单位、精度与真实控制。有限零保留数值语义。 | 缺证时保留隔离。具备全部依据时交给独立启用动作，保留库位的封锁、生命周期和旧数量。 |
| 相同意图只提交一次，已提交的回执涉及的每个对象由其普通读入口决定披露。 | 当前范围收窄与无匹配得到相同 404，权限恢复后按原键读取同一回执，已知回滚可用同键同体重试。 |
| 旧仓库、旧库位及未登记调用方沿用原合同。 | 按实际入口核对读、写、分配和重试；未登记对象对照主线响应。 |

原验收来自 operations 目录的 235 项原 AC/TC 和一项连续场景，并核对 R04 工作簿。整组 SPACE 采纳、全 Owner 停复用及真实环境采用按各自下游任务验证。

## 原卡定义

原 scope 为“建立稳定Location/Site/层级与类型化容量规则”“手工和SPACE CREATE共用初始化器：DRAFT/QUARANTINED/blocked，容量UNKNOWN”“旧读写者初始化Fence纳管，正式READY_TYPED与启用分开；REUSE_EXISTING保持旧量/控制”。

正向验收为“新位置不因容量技术0被当无限，typed数据齐证才进入独立启用流程”。

反向验收为“缺InitializationFenceCapability零正式创建；不能REUSE时清预占或容量”“跨租户/当前无权的新效果被拒；已提交原件不删除，原结果输出重核当前披露权；UNKNOWN不得换键重执。”。

## 开工与采用边界

直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP10-47 与递归依赖及拆分余卡共 14 张，全部为 DONE。逐项核对交付提交属于所属仓的远端 main，包含 WP02-13b。Main 基线为 `0a8d7e29841c89a3955a18bb25c8a7502b48e800`，Platform 远端主线为 `a07edc24160d10cb1e3936cc6f495ad4195dd8f0`，锁定还原采用 Platform 0.11.0。开工时远端同名分支与同卡 PR 均为空。Main DEV-1 的仓库与库位资源和 DEV-2 的 QA-POL-01 资源交集为零。启动进程为 Codex CLI，参数为 gpt-6.2-astra、max、priority。逐卡 SHA、祖先判定和派工文件摘要见 `entry-lineage.txt`。

W206 至 W218 已经交付受保护草稿仓库、Site、层级、库位、规则候选、字典、审批、时钟和本域控制。本卡接 W310 的共享创建、旧写者隔离、REUSE 保真以及 WP10-47 的正式 typed 容量读取。开工入口与原验收文字见[任务卡](../../task-plans/WP10.md#wp10-01)。2026-10-11 R1 在本模块没有新增必需修订，路线目标的 `revision_outputs` 与 `runtime_case_ids` 为空。44 个后继 MD/COR 原件按各自身份保留。原清单的 17 个设计依赖另存原文，用于解释 236 项必需场景。[模块 R1](../../../design-handbook/modules/WMS-MASTER-01.md)

## 提供者合同与当前消费者

| 入口 | 当前权威、必传数据与输出 |
| --- | --- |
| 手工创建 `POST /api/wms/warehouses/{warehouse}/location-drafts-v1` | 稳定仓库 GUID、原操作键、权限版本、策略版本、树版本、明确的根或父、层级与编码。当前 query、add、字段、部门与仓域均由普通 Owner 检查。服务分配一个 GUID 并在 40001 重试中复用。HTTP → Owner → 同事务初始化 → 原生 T_Location、层级推进与不可变回执是本卡实际通路。历史同键同体只需当前披露权限，同键异体返回 409。 |
| SPACE `EnlistSpaceAsync` | 必须传持有写锁的同连接外层 OperationsAccess、固定的逐项 OperationId、决定的 Owner/Id/Version/Digest、受信决定读取器。读取器在外层 UoW 内锁定当前批准依据，或登记最终重核。决定绑定 Tenant、Canonical、Warehouse、Site、来源 S、正式 L 及 CREATE 正文，或 REUSE 的准确原生 ETag 和正业务版本。跨域计划不能由客户端自行填入手工 DTO。CREATE 返回 `CREATED_QUARANTINED_DRAFT`，REUSE 返回 `REUSED_EXISTING`。Canonical、来源及正式空间关系在不可变回执中。 |
| 类型化 `EnlistTypedReadinessAsync` | 当前库位读、编辑权、Site 与仓域，原键、准确决定、业务与控制版本、Selector/版本、规则准确版、占用 Owner 全覆盖与去重原件、带单位的数量、全消费者能力原件。WP10-47 的真实仓库字典和 UOM 原件提供指标、维度、单位与精度。有限模式按精确单位换算后比较上限，显式不限须来自批准规则。缺证、量纲不合或超量时保持隔离。成功只转 READY_TYPED，保留 DRAFT、blocked、不可拣选、原库存与预占。独立启用的外层可在同一事务继续进行。 |
| 原键 `ReadSpaceOperationOwnedAsync` 与 `ReadTypedOperationOwnedAsync` | 使用同连接的普通读 UoW，传原决定及原键。先核实可读范围，逐份按来源复核 Canonical、S/L、Site、仓库、父、准确规则版、字段、字典、原单位、占用及消费者证明。同键同体返首次完整结果。任一不可披露按 404 处理。外层负责整笔 40001 重试，COMMIT 确认丢失只按原 locator 查询。 |
| 手工读取和关闭 | 原有 scope、creation-context、列表、详情、operations/{id} 和 operations/{id}/close 保留。详情与原键读取以普通 Warehouse、Location、Site 判定为入口。查键前执行当前仓域/部门/Site 门，命中但不可读和未命中都返回 `{"code":404,"message":"LOCATION_ORIGINAL_NOT_FOUND"}`。内部 UNKNOWN 映射到该 HTTP 回复。未提交键经 abandon 权限可终结为 CLOSED。 |
| 界面与当前规则 | 库位草稿页实际提交与原键恢复通过同一 store。当前规则页由原 Owner 返回真实初始化状态。两页都区分“容量依据已核定”和“正式启用”。普通旧查询继续过滤隔离行，业务预占未有完整来源时显示 UNKNOWN/null。 |

恢复时按值比较 UUID。共享存储保存定位器、身份戳和尝试代次及状态，原正文仅存当前页签。确认 `503 TECHNICAL_RETRY` 后允许同键同体重试。改稿、手动重载、翻页、切仓会在仓库锁中复核共享尝试，仅作废本代已确认回滚的原键。新登录清理旧身份材料。失败的范围预检清空页面后，手动重载在重新取得可读范围时执行相同比对。其他页签已接手时，本页可以提交新草稿，另一页签仍能查询其原键。未知、暂失披露权、旧版无共享尝试依据的记录均可按原键查询；确定的写前拒绝按 i18n 错误码引导改稿，CLOSED 显示终态。

新效果的能力缺失返回 `422 INITIALIZATION_FENCE_UNSUPPORTED`；前驱变化返回 412；REUSE 缺版本为 428；异键使用原决定为 409；typed 缺证、字典不可核、占用单位不符或超量为 422。只有支持初始化隔离且已有可信 Site/层级的仓库能创建新 L。旧仓的 REUSE 依据是批准映射、准确原生身份与版本。

## 旧入口与写者台账

| 准确入口或写集 | 登记边界与已核后果 |
| --- | --- |
| WarehouseController 的仓库/库位新增、更改、删除和历史树，LocationListView 的仓库主数据 Owner 视图 | PostgreSQL 旧宽 DTO 保留原拒绝逻辑。旧名称 Owner 的未登记对象保留原 CAS、封闭字段和状态。主线程序与候选重放同一原始 PATCH，两侧均返回同一 400 正文。封闭的草稿 POST 也拒绝额外 sourceKind，框架生成的每请求 traceId 单独保留。 |
| T_Location 普通 EF 查询与 WmsStockQuery、库存/作业、旧预占分配读者 | 模型谓词从普通查询排除隔离行。初始化专用读、授权改名和本域封锁通过各自 Owner 精确访问。数据库原生 Guard 保住 blocked、旧容量与身份，局部解除保留初始化约束。 |
| 手工创建及获准 SPACE CREATE | 正式插入前检查当前 EF 模型、已安装触发器、原登记的业务写表、唯一索引、未限定仓码的旧消费面、WmsBin 身份触发器及待分配 GUID。使用一份 T_Location 和同事务证据。REUSE 不经过此初始化器。 |
| Warehouse 草稿的原生消费者表、库位代码/ID 清单、无仓码表 | 复用 PostgreSQL `ready()` 与 `reserve_code()`。清单以实际 schema 对照冻结列，逐表核启用的触发器、函数、参数和锁。无仓码写者为 T_InkLot、T_BarcodeAlias、T_InboundOrderDetail、T_InboundReceiptDetail 和 T_RmaDetail。有真实其他旧库位的可用编码延用原代码域。 |
| T_WmsBin 的同步停用、发布 UPSERT/DEACTIVATE、重试租约与原生写入 | WmsBinDeactivator 与 WmsBinConsumer 对已登记且隔离的准确 ID 或同仓编码返回 LOCATION_NOT_INITIALIZED。触发器以稳定 ID 防止换仓码给同一 L 落活跃行或墓碑。未登记行继续原有版本幂等、库存检查、墓碑和重试完成标记协议。Space 停用服务保留旧库存拒绝码并显示新的隔离原因。 |
| 旧 SPACE 场景删除和墓碑回收、直接原生采纳/发布/停用 | SceneService 与 SpaceMasterService 的回收只处置既有非活跃 B。新 L 在初始化时排除已被 B 使用的 ID，越界插入或更新受数据库触发器覆盖。源 S/B、布局与发布的权威另由现有 SPACE Owner 持有。 |
| WP10-47 库位规则字典与其他调用者 | 复用真实准确版本读取。工程 BOM、输出关系及原字典 HTTP 使用原供应者合同。READY_TYPED 对旧作业仍维持原生隔离镜像。本卡没有修改 IStockMovementService 或库存过账。 |

## 下一张卡怎样接入

| task-definitions.json 中的直接下游 | 接口与剩余验收 |
| --- | --- |
| WP10-02 | 库存 Dimension/Root 绑定真实 Location、Warehouse、Site，把该域的创建态与库存准入分开检查。 |
| WP10-26 | 套件组成计划固定各位置的准确身份、typed 依据及前驱，接续组件/来源与实际数量闭包。 |
| WP10-28 | 库位优化固定 cut 读取正式身份、指标和原单位，接续 SLOT/ABC 分析。 |
| WP10-49 | 提供实际 Canonical 决定原件及完整成员、S/B/L 映射、逐项固定键和版本，实现 ILocationAdoptionDecisionsV1。 |
| WP13-14 | 以实际库存、任务、设备等 Owner 的完整 cut 形成占用/单位事实和当前能力原件。 |
| WP14-04 | 采购入库整链采用真实隔离状态、库位和当前资格。 |
| WP14-05 | 制造领料及质量入库整链采用同一库位身份与各 Owner 实际凭据。 |
| WP14-06 | 退货、纠正和财务关闭核对原库位效果与原义务。 |
| WP14-07 | 工程许可、OA、SPACE 原发布和 WMS 整目标原子采用进入跨域闭环。 |
| WP14-08 | 跨域激活、撤权、迟到与 UNKNOWN 按同一原键核对全部关联对象。 |
| WP14-09 | 在独占副本演练旧写者切换、迁移后兼容回退与完整原件复核。 |

在依赖图上经 WP10-49 接到 WP13-01/WP10-50，WP10-50 负责整个 Publication、全组应用、映射、outbox 和原始 receipt；经 WP10-02 等接到 WP10-06 的全 Owner 生命周期，WP10-51 再采用真实源停止/恢复。SPACE 决定、已批准的当前 Selector、收齐占用及消费者能力在本地正例使用明确标记的 SIMULATED 读取器。手工 HTTP、PostgreSQL 原生身份、当前授权、WP10-47 字典、真实 UOM、旧停用和发布消费者均执行实际代码。本地的 READY_TYPED 原件未替真实库存准入、生产部署或远端采用签收。

## 接口和旧调用方源码索引

| 接入点 | 文件与行 |
| --- | --- |
| 手工 HTTP、原键查询与关闭 | [LocationDraftController.cs:18](../../../../CP6.WebApi/Controllers/Wms/LocationDraftController.cs#L18)、[LocationDraftController.cs:24](../../../../CP6.WebApi/Controllers/Wms/LocationDraftController.cs#L24) |
| 同一事务中的稳定身份与共享初始化 | [OperationsAccessV1.LocationCreation.cs:33](../../../../CP6.Core/Services/Integration/OperationsAccessV1.LocationCreation.cs#L33)、[LocationDraftOwnerV1.cs:149](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.cs#L149) |
| SPACE 源契约、CREATE/REUSE、逐项回执 | [LocationDraftOwnerV1.Space.cs:12](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.Space.cs#L12)、[LocationDraftOwnerV1.Space.cs:32](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.Space.cs#L32)、[LocationDraftOwnerV1.Space.cs:115](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.Space.cs#L115) |
| typed 完整依据、核定与历史恢复 | [LocationDraftOwnerV1.Typed.cs:11](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.Typed.cs#L11)、[LocationDraftOwnerV1.Typed.cs:40](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.Typed.cs#L40)、[LocationDraftOwnerV1.Typed.cs:83](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.Typed.cs#L83) |
| 准确规则版、准予字段与仓库字典的普通读取 | [LocationRuleOwnerV1.cs:52](../../../../CP6.Core/Services/Wms/LocationRuleOwnerV1.cs#L52)、[OperationalCatalogueEvidenceAdapter.cs:89](../../../../CP6.Core/Services/Wms/OperationalCatalogueEvidenceAdapter.cs#L89) |
| 旧仓库/库位增删改、树与旧台账视图 | [WarehouseController.cs:55](../../../../CP6.WebApi/Controllers/Wms/WarehouseController.cs#L55)、[WarehouseController.cs:135](../../../../CP6.WebApi/Controllers/Wms/WarehouseController.cs#L135)、[LocationListView.vue:1](../../../../cp6.web/src/views/wms/LocationListView.vue#L1) |
| 普通作业读取和旧标识/仓码写表清单 | [CP6Context.cs:2647](../../../../CP6.Core/EFDbContext/CP6Context.cs#L2647)、[20261030010000_LocationDraftV1.cs:186](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261030010000_LocationDraftV1.cs#L186)、[20261030010000_LocationDraftV1.cs:216](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261030010000_LocationDraftV1.cs#L216)、[20261030008000_WarehouseDraftV1.cs:100](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261030008000_WarehouseDraftV1.cs#L100) |
| 发布、重试、停用、原生入库保护 | [WmsBinConsumer.cs:114](../../../../CP6.Core/Services/Wms/WmsBinConsumer.cs#L114)、[WmsBinDeactivator.cs:27](../../../../CP6.Core/Services/Wms/WmsBinDeactivator.cs#L27)、[20261203010000_LocationInitializationV1.cs:51](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261203010000_LocationInitializationV1.cs#L51) |
| 旧 SPACE 删除及墓碑回收 | [SpaceMasterService.cs:552](../../../../CP6.Core/Services/Space/SpaceMasterService.cs#L552)、[SceneService.cs:347](../../../../CP6.Core/Services/Space/SceneService.cs#L347) |
| 前端共享恢复、换身份失效与原键匹配 | [locationDraftRecovery.ts:32](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L32)、[identity.ts:63](../../../../cp6.web/src/auth/identity.ts#L63)、[LocationDraftView.vue:29](../../../../cp6.web/src/views/wms/LocationDraftView.vue#L29) |

旧 SQL 权威函数 ready() 对照 27 张含库位列的原生表。逐表、逐列证据见本轮 old-writers.json。其中五张缺仓码的表由专用触发器保护，T_WmsBin 另持有原生 ID 保护。

直接依赖行的源文件位置见 dependency-edges.json。未运行的 234 项完整场景中，有 54 项没有专门接收实现的未完成卡，按旧卡纪律逐项给出建议。正式规则批准、WMS 投影和主数据导出分别建议由 Main 相应 Owner 补卡。其余未运行项均已核对当前未完成卡和从本卡出发的依赖路径。

## 原生库位写表清单

列名来自入口校验使用的冻结清单。每次确认隔离能力时，Owner 对照当前租户业务表中的库位 ID 或编码列。表或列集合发生差异即拒绝创建。

| PostgreSQL 表 | 参与清单的列 | 附加保护 |
| --- | --- | --- |
| Space_Location | LocationCode | SPACE 源身份由原 Owner 管理，采用必须经过准确映射决定 |
| T_BarcodeAlias | LocationCd | 无仓码专用触发器检查 LocationCd, TargetKey |
| T_CrossDockOrder | TempLocationCd | 沿用仓库或来源的既有写入守卫 |
| T_InboundOrderDetail | ExpectedLocationCd | 无仓码专用触发器检查 ExpectedLocationCd |
| T_InboundReceiptDetail | LocationCd | 无仓码专用触发器检查 LocationCd |
| T_InkLot | LocationCd | 无仓码专用触发器检查 LocationCd |
| T_IotSensor | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_KitOrder | KitLocationCd | 沿用仓库或来源的既有写入守卫 |
| T_Location | LocationCd, ParentLocationCd | 登记、父子及不可变原件约束，普通 EF 读排除隔离行 |
| T_LogisticsUnit | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_MobileTask | FromLocationCd, ToLocationCd | 沿用仓库或来源的既有写入守卫 |
| T_MobileTaskReservation | FromLocationCd, ToLocationCd | 沿用仓库或来源的既有写入守卫 |
| T_OutboundOrderDetail | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_Pallet | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_PaperRoll | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_PlateMoldStock | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_RemnantMaterial | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_ReplenishOrder | FromLocationCd, ToLocationCd | 沿用仓库或来源的既有写入守卫 |
| T_RmaDetail | DestLocationCd | 无仓码专用触发器检查 DestLocationCd |
| T_SampleStock | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_Stock | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_StockSerial | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_StockSerialTransaction | FromLocationCd, ToLocationCd | 沿用仓库或来源的既有写入守卫 |
| T_StockTakeDetail | LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_StockTransaction | CounterLocationCd, LocationCd | 沿用仓库或来源的既有写入守卫 |
| T_WcsTask | FromLocationCd, ToLocationCd | 沿用仓库或来源的既有写入守卫 |
| T_WmsBin | LocationCode | 原生主键 Id 和租户单独保护，同仓编码继续受原守卫保护 |

## 正反验收与证据

以下方法位于 CP6.Tests/Erp。同一行的断言覆盖所列业务观察。测试输入为本轮隔离库中的合成业务数据。模拟决定由测试注入，库位、原生写者、层级、字典、权限、事务和 HTTP 均执行正式实现。

| 原卡验收 | PostgreSQL 用例 | 实际核验 |
| --- | --- | --- |
| 建立稳定 Location/Site/层级，手工与 SPACE 新建共用初始化 | `LocationInitialization_space_and_manual_create_share_quarantine_and_outer_batch_rollback` | 固定父子 ID、Site、仓库和树版本。两种创建都落入隔离。第二条编码冲突、外层主动回滚、来源在提交前撤权时检查零孤儿、零层级变化和零回执。 |
| 技术零、有限零与独立启用 | `LocationInitialization_typed_finite_zero_requires_current_dictionary_selector_occupancy_and_consumer_proof` | 创建态业务预占为 null。有限零拒绝占用一单位、错误单位及缺失字典。齐证后原规则页读到 READY_TYPED，原生行仍 blocked、不可拣选，admissionGrant 为 false。规则字段撤权以及来源不可披露时，原键读取被拒。 |
| 缺初始化能力零创建，复用保持旧容量、预占、封锁和选择器 | `LocationInitialization_missing_fence_rejects_both_creators_and_does_not_reset_reused_legacy_location` | 停用真实旧写表触发器，手工和 SPACE 新建均拒绝。REUSE 核对旧原生行逐列快照、原控制版本和准确规则。错误 ETag、异键与外租户决定均被拒。 |
| 当前无权的新效果被拒，已提交结果按当前权利披露 | `LocationDraft_current_authority_fields_sources_and_final_revoke_roll_back_every_effect`、`LocationInitialization_HTTP_original_scope_shrink_restore_returns_byte_identical_not_found_and_full_receipt` | 正式 HTTP 创建后收窄库位范围、撤销 Site/query 和更换租户，对照同仓缺键的 404 正文。恢复范围后按原键取回首次完整结果。 |
| 提交结果未知时保留原键 | `LocationInitialization_serialization_retries_whole_intent_and_lost_commit_ack_recovers_one_original` | 在登记原件前收到 PostgreSQL 40001，整笔重试，第二次 COMMIT 后注入确认丢失。按原键恢复并确认只有一份原生身份和回执。 |
| 旧消费者和旧请求合同 | `LocationInitialization_real_bin_deactivator_and_publish_reader_fence_identity_and_anchor`、`LocationInitialization_unregistered_closed_draft_request_keeps_the_original_HTTP_contract` | 真实同步停用、发布、墓碑写入按 ID 和仓位保护，换仓码的原生 ID 仍被拦截。未登记旧 PATCH 与基线字节相同。 |
| 前滚、原件与最小授权 | `LocationInitialization_forward_migration_preserves_each_original_direct_acl_and_group_membership` | 从前一版迁移开始，逐行比较七类原件、26 条旧 ACL。实测组成员写、读及撤组；检查新函数与旧函数的直接授予集合和所有者。 |

浏览器侧在恢复类和实际组件按钮上补测改稿、重载、分页、跨页签、退出登录、旧键 UUID 变体及迟到的成功或失败。用例和位置详见下方 E1 至 E5。

## 验证环境与结果

原件目录为 `D:/CP6-test-artifacts/WP10-01/exec-20261203T022137Z/`。采用 .NET SDK 10.0.404 Release、PostgreSQL 18.6 回环夹具及 SIMULATED 数据。锁定还原与 test 使用同一 artifacts-path，测试集合串行，DOTNET_PROCESSOR_COUNT 为 2。前端使用 Node 20.19.0。临时源码含 Directory.Build.props，并逐个核对实际 Git blob。426 个已安装 npm 包的版本和完整性与锁文件一致。

| TRX 原件 | 源码树 | 总计/通过/失败/跳过 | 运行秒数 | SHA-256 |
| --- | --- | --- | ---: | --- |
| complete.trx | 9cb08586e2423246cb18f2dd8b23a8f28ff6972a | 359/348/10/1 | 2171.5 | 0568fd3ce5f712fbaa23512cec5b2f86adca7a13b763523052f1e002da964be9 |
| reference-contract-reflection.trx | c1ba4ea104a5061137e8be72faf0cc92e8ba5c7a | 17/10/7/0 | 33.7 | 4f84cd25b97fb8460664c2f59d4c439531673f0de75c846423c0aa50216e8a16 |
| reference-extra.trx | c1ba4ea104a5061137e8be72faf0cc92e8ba5c7a | 3/3/0/0 | 55.1 | bd51d80fde50e7259eecb4e06457e184fa0ef12270f1d18496499f169b953938 |
| affected.trx | 12b1b65b168813c426e66c4ac0cea8655a970e7e | 108/108/0/0 | 562.2 | cdfa5039efd81f19fa9b9fbcd5390c473158dd53e1ed481b7ac5f10e6453c26f |

全量过滤器见 scope-filter.txt。范围含库位、仓库与层级 Owner，规则、审批撤回、仓库时钟、WP10-47 与工程 BOM/输出关系直接调用方、旧采纳/发布/停用、WmsBin 重试、库存/分配控制和三组权限反射。候选全量执行一次。文本包装器仅保留了开头两行，完整 359 个测试结果、异常与耗时在 complete.trx。基线 HTTP 的额外编译源只有同一份测试探针，生产源码属于基线。探针末尾有一个空行差异，见 reference-source.json。

全量出现的 10 个失败均已逐项登记。新增的 3 个混合夹具失败在单独主线对照中通过。它们为同一个合成菜单分配了已占用的 9144，错误为 PostgreSQL 23505 PK_Sys_Menus。修正只在这三处用既有 EnsureInventoryProductMenu 按键准备选定菜单，业务代码与断言保持原义。复验同时检查代跑迁移时新函数所有权承继的情形。全量中有 1 项 Chrome 用例需显式开启，在修正树以真实浏览器执行并通过。按原 359 个测试身份汇总，352 通过、7 个主线既有失败、0 个仍跳过。

| 全量失败用例 | 主线对照与处理 |
| --- | --- |
| `EngineeringBom_business_material_versions_and_units_are_actual_sources` | 主线单独通过。修正合成菜单准备后，该用例通过。 |
| `EngineeringBom_legacy_import_preserves_rows_and_never_resolves_material_aliases` | 主线单独通过。修正合成菜单准备后，该用例通过。 |
| `Operational_catalogue_approved_native_ratio_can_be_pinned_by_draft_bom_before_stock_posting` | 主线单独通过。修正合成菜单准备后，该用例通过。 |
| `EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` | PRE_EXISTING。ERP 的 19 个端点原样一致，完整错误正文与主线相同。 |
| `AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged` | PRE_EXISTING。MES 期望 mes-machine/query，原结果为 add，完整错误正文与主线相同。 |
| `EveryNonGetAction_IsGuarded_WithConventionalKey` | PRE_EXISTING。MES MachineController.CreateOperation 的原权限断言，完整错误正文与主线相同。 |
| `MesControllers_AreDiscovered` | PRE_EXISTING。MES 枚举期望 11 个控制器，实际 18 个，完整错误正文与主线相同。 |
| `EveryMutatingAction_HasRequirePermission_WithConventionalKey` | PRE_EXISTING。WMS 的 139 个端点原样一致，完整错误正文与主线相同。 |
| `ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent` | PRE_EXISTING。WMS 只读库存 action 的原权限断言，完整错误正文与主线相同。 |
| `WmsControllers_AreDiscovered` | PRE_EXISTING。WMS 枚举期望 43 个控制器，实际 70 个，完整错误正文与主线相同。 |

代跑迁移的登录 wp1001_ddl 仅从 wp1001_migration 继承所需 DDL 权限。bin_use() 的最终所有者为 wp1001_migration。七类旧业务原件共 12 行，26 条旧 ACL 逐条相等，未给 PUBLIC 或纯成员新增直接授权。affected-migration-originals.json 保存迁移前后的每份摘要。

旧未登记 PATCH 返回的相同错误正文 SHA-256 为 50a85d5c783e16c6f7b3e58e909e922f29840c559898c819f89797b002c68833。额外字段的封闭 POST，两边 400 ProblemDetails 的字段与错误均相同，原始每请求 traceId 各自保留。已认证的操作原键不可见或缺失时，404 正文 SHA-256 为 2a88f55c8962c2b70fbf2dead96a89ced703d6020b526bf32edb453289bc5157。见 http-comparison.json 和 complete-original-disclosure.json。

浏览器专项从正式规则页面实际撤权、重新授权并恢复原操作，原件为 native-browser-result.json、native-browser-recovered.png。测试环境中的真实 Chrome 为 158.0.8127.37。

## 前端验证

| 验证 | 结果 | 秒数 | 原件 SHA-256 |
| --- | --- | ---: | --- |
| components.json | 4 个组件，71 通过 | 23.6 | 239d3b695f4315596c3dab8944be590c6bfdbcf3187f27c331a6345e6accc094 |
| vitest-all.json | 415 个文件，412 个文件通过。3912 个收集到的断言中 3909 通过、3 失败，另有一个套件在收集前失败 | 447.3 | d2aa329d5fb63eb114d8c966cd818c2fc1f0c679126c48fb22510393ee81ba93 |
| reference-vitest.json | 仅运行上述失败所在的 3 个文件。11 个断言中 8 通过、3 失败，另有同一套件收集前失败 | 4.9 | 33a9dd7136ea5bd50515be6dd2dff294400a9a50500906840cd343d99f4f1cff |
| vue-tsc --build --force | 通过 | 54 | vue-tsc.exit 为 0 |
| Vite 生产构建 | 通过，已检查实际 index.html 与 592 个文件 | 5.8 | index.html 为 f9523dce30b6d347ef152240348cae7031f7e4a45c1a0525abed44b3d67fa198 |

主线对照采用 c1ba4ea104a5061137e8be72faf0cc92e8ba5c7a。同一候选的源码树为 12b1b65b168813c426e66c4ac0cea8655a970e7e。完整逐用例输出和去本机绝对路径后的错误对照见 web-comparison.json。

| 失败文件及主线对照 | 归属 |
| --- | --- |
| src/main.spec.ts · permission preload at application startup does not issue protected requests from login with a stale authenticated marker | PRE_EXISTING。既有启动权限预载断言未观察到调用，主线同样失败。 |
| src/main.spec.ts · permission preload at application startup retains preload on an authenticated workspace | PRE_EXISTING。既有启动权限预载断言未观察到调用，主线同样失败。 |
| src/views/wms/StockQcOwner.spec.ts · (测试文件初始化) | PRE_EXISTING。既有权限模块 mock 缺少导出，套件初始化失败，主线同样失败。 |
| src/views/space/__tests__/SpaceHomeView.spec.ts · Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存 | PRE_EXISTING。既有语言缓存期望旧日文值，实际为未替换词键，主线同样失败。 |

## 原键查询的执行路径与耗时

在候选生产代码 12b1b65b168813c426e66c4ac0cea8655a970e7e 上追加独立测试源 LocationInitializationReadProbe.cs，编译到单独的 C 盘输出。read-probe-source.json 登记该测试文件的摘要。该探针只检查原键历史读取。

同一已认证用户的可读库位范围收窄至零后，存在但不可读的操作和随机缺键均执行相同的 41 条 EF SQL 命令，未发起读取回执正文的查询。两侧命令文本序列的 SHA-256 为 bea720b66bff6a525d71cc4b504d4ff2661178e73586381404a4ff34e9e770e1。真实 HTTP 交错运行 16 对请求，每次得到相同 404 正文。存在键和缺键的中位耗时分别为 436.97 ms 和 459.44 ms，各自观测范围为 403.80–653.40 ms、413.94–573.34 ms。耗时来自本机回环环境。read-probe.json 保留全部 32 次观测。read-probe.trx 为 1/1 通过，SHA-256 为 2a6e35e798446472113b5ba74f276a6c0a44cacfe1f9200abfa699afee70e54c。

## 交付自查

| 项 | 实现及用例原件 | 自查结果 |
| --- | --- | --- |
| A1 | [LocationDraftController.cs:33](../../../../CP6.WebApi/Controllers/Wms/LocationDraftController.cs#L33) · [LocationInitializationPostgreSqlTests.cs:309](../../../../CP6.Tests/Erp/LocationInitializationPostgreSqlTests.cs#L309) | 真实 HTTP 比较缺键、零库位范围、跨租户、Site 或库位 query 撤权，以及恢复后的完整回执。字段撤权另见 typed 用例。 |
| A2 | [LocationDraftOwnerV1.cs:240](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.cs#L240) · [LocationInitializationPostgreSqlTests.cs:309](../../../../CP6.Tests/Erp/LocationInitializationPostgreSqlTests.cs#L309) | 先核仓库、Site 与可见范围，再用同一受限查询查键。范围为空时先行返回。read-probe.json 验证两侧 SQL 完全相同并记录 16 对 HTTP 耗时。 |
| A3 | [LocationDraftOwnerV1.Typed.cs:139](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.Typed.cs#L139) · [LocationInitializationPostgreSqlTests.cs:220](../../../../CP6.Tests/Erp/LocationInitializationPostgreSqlTests.cs#L220) | 复用普通库位、Site、规则原版/字段和真实字典/单位授权。 |
| A4 | [ErpPermissionAttributeTests.cs:111](../../../../CP6.Tests/ErpPermissionAttributeTests.cs#L111) · `reference-contract-reflection.trx` / `complete.trx` | 原 ERP/MES/WMS 反射测试和豁免登记未变。主线和候选逐条对照，ERP 原 19 条见 backend-results.json。 |
| B1 | [WmsBinDeactivator.cs:27](../../../../CP6.Core/Services/Wms/WmsBinDeactivator.cs#L27) · [LocationInitializationPostgreSqlTests.cs:180](../../../../CP6.Tests/Erp/LocationInitializationPostgreSqlTests.cs#L180) | 已登记隔离身份受保护，旧未登记库位仍能按主线落停用墓碑。 |
| B2 | [LocationInitializationLegacyHttpPostgreSqlTests.cs:33](../../../../CP6.Tests/Erp/LocationInitializationLegacyHttpPostgreSqlTests.cs#L33) · [LocationInitializationLegacyHttpPostgreSqlTests.cs:13](../../../../CP6.Tests/Erp/LocationInitializationLegacyHttpPostgreSqlTests.cs#L13) | 主线、候选实际 HTTP：旧未登记库位 PATCH 字节相同，封闭 POST 拒绝相同额外字段。 |
| B3 | [WmsBinConsumer.cs:169](../../../../CP6.Core/Services/Wms/WmsBinConsumer.cs#L169) · [LocationInitializationPostgreSqlTests.cs:180](../../../../CP6.Tests/Erp/LocationInitializationPostgreSqlTests.cs#L180) | 本卡旧读写者 Fence 范围内新增已登记 ID 与同仓编码拒绝；SQL 守卫和旧停用 RPC 已回归。 |
| C1 | [locationDraftRecovery.ts:7](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L7) · [LocationDraftView.spec.ts:348](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L348) | 前端共用 UUID 值化；后端模型、范围、父子与 SQL 原生列使用 Guid/uuid。 |
| C2 | [LocationDraftContractV1.cs:4](../../../../CP6.Core/Services/Wms/LocationDraftContractV1.cs#L4) · [LocationInitializationLegacyHttpPostgreSqlTests.cs:13](../../../../CP6.Tests/Erp/LocationInitializationLegacyHttpPostgreSqlTests.cs#L13) | 保留主线封闭 DTO、GUID 路由和标准发送格式。 |
| C3 | [locationDraftRecovery.ts:7](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L7) · [LocationDraftView.spec.ts:348](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L348) | 带花括号的大写旧记录及不同格式回执按值复原；HTTP 原键也使用大写 D 形。 |
| D1 | [20261203010000_LocationInitializationV1.cs:38](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261203010000_LocationInitializationV1.cs#L38) · [LocationInitializationMigrationPostgreSqlTests.cs:15](../../../../CP6.Tests/Erp/LocationInitializationMigrationPostgreSqlTests.cs#L15) | 新触发函数承继旧所有者、直接 EXECUTE 持有人和 grant option，代跑成员未获得直接授权。 |
| D2 | [LocationInitializationMigrationPostgreSqlTests.cs:147](../../../../CP6.Tests/Erp/LocationInitializationMigrationPostgreSqlTests.cs#L147) · [LocationInitializationMigrationPostgreSqlTests.cs:15](../../../../CP6.Tests/Erp/LocationInitializationMigrationPostgreSqlTests.cs#L15) | 仅主数据读角色可读库位表，无法读取 operations 或执行新消费函数。 |
| D3 | [LocationInitializationMigrationPostgreSqlTests.cs:158](../../../../CP6.Tests/Erp/LocationInitializationMigrationPostgreSqlTests.cs#L158) · [LocationInitializationMigrationPostgreSqlTests.cs:15](../../../../CP6.Tests/Erp/LocationInitializationMigrationPostgreSqlTests.cs#L15) | 组成员可真实写、读原件。撤组后失权，PUBLIC 与纯成员的直接授予为零。 |
| D4 | [20261203010000_LocationInitializationV1.cs:110](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261203010000_LocationInitializationV1.cs#L110) · [LocationInitializationMigrationPostgreSqlTests.cs:15](../../../../CP6.Tests/Erp/LocationInitializationMigrationPostgreSqlTests.cs#L15) | 前一版建七类业务原件，按行比较 SHA-256 及旧 ACL，隔离库只前滚。 |
| E1 | [identity.ts:63](../../../../cp6.web/src/auth/identity.ts#L63) · [locationDraftRecovery.ts:150](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L150) · [AuthenticationBoundary.spec.ts:102](../../../../cp6.web/src/auth/AuthenticationBoundary.spec.ts#L102) · [AuthenticationBoundary.spec.ts:129](../../../../cp6.web/src/auth/AuthenticationBoundary.spec.ts#L129) | 旧登录清理定位器及正文，延迟唤醒保留当前登录的 UNKNOWN 和原正文。 |
| E2 | [locationDraftRecovery.ts:51](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L51) · [LocationDraftView.spec.ts:107](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L107) · [LocationDraftView.spec.ts:141](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L141) · [LocationDraftView.spec.ts:192](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L192) | 确认回滚后可按同键同体重试。A 改稿或重载使用新键，B 的 UNKNOWN 或较新回滚代次均可恢复。 |
| E3 | [locationDraftRecovery.ts:64](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L64) · [LocationDraftView.spec.ts:336](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L336) · [QualityPolicyPanel.spec.ts:133](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L133) | 响应应用前匹配身份、范围、规范化 UUID 和当前尝试。库位迟到响应及质检同键迟到成功、回滚、业务拒绝均保留较新原件。 |
| E4 | [locationDraftRecovery.ts:82](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L82) · [LocationDraftView.vue:113](../../../../cp6.web/src/views/wms/LocationDraftView.vue#L113) · [LocationDraftView.spec.ts:277](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L277) · [LocationDraftView.spec.ts:141](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L141) | 实际按钮覆盖改稿、手动重载、前后翻页、切仓和身份切换。范围已清空时，恢复后同样比较共享尝试。 |
| E5 | [LocationDraftView.vue:62](../../../../cp6.web/src/views/wms/LocationDraftView.vue#L62) · [LocationDraftView.spec.ts:298](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L298) | 写前拒绝按错误码显示修改编码等下一步，暂不可披露时仍可按原键查询，已关闭显示终态。 |
| F1 | [LocationDraftOwnerV1.Space.cs:32](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.Space.cs#L32) · [LocationInitializationPostgreSqlTests.cs:52](../../../../CP6.Tests/Erp/LocationInitializationPostgreSqlTests.cs#L52) | 参加者验证同连接外层写事务，父子一起回滚；读事务调用被拒。 |
| F2 | [LocationDraftOwnerV1.cs:131](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.cs#L131) · [LocationInitializationPostgreSqlTests.cs:276](../../../../CP6.Tests/Erp/LocationInitializationPostgreSqlTests.cs#L276) | 真实 SQLSTATE 40001 整笔重试，COMMIT 后注入回包丢失，按原键仅找回一份结果。 |
| F3 | [LocationDraftOwnerV1.cs:149](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.cs#L149) · [LocationInitializationPostgreSqlTests.cs:52](../../../../CP6.Tests/Erp/LocationInitializationPostgreSqlTests.cs#L52) | 第二项编码冲突及外层拒绝都没有父节点孤儿、层级变化或原件。 |
| G1 | [WP10.md:8](../../../../docs/development/task-plans/WP10.md#L8) · `dependency-edges.json` | 本报告逐行映射 11 个直接下游，另列间接接续、235 个原生条目与 1 个必需连续场景。 |
| G2 | [LocationDraftOwnerV1.cs:138](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.cs#L138) · [LocationInitializationPostgreSqlTests.cs:309](../../../../CP6.Tests/Erp/LocationInitializationPostgreSqlTests.cs#L309) | 真实手工 HTTP 采用同一初始化器、PG 原件与恢复；正式 SPACE 全目标由其依赖边接入。 |

## 原验收逐项出口

依据 operations 目录中 235 个原生身份及第 2128 行的连续场景逐行列出。ADAPTER 与完整流程的接续归属见下表。完整原文、行界、文件摘要和工作簿单元格坐标分别保存在本轮 `acceptance-originals.json` 与 `workbook-cells.json`。PD01 的原 ID 均以 `PD01-D-WMS-WMS-MASTER-01-` 开头。

| 原 ID | 原场景（摘取主条件） | 本轮结果与未完成出口 |
| --- | --- | --- |
| `MD-TC-001` | 同ETag仅把locationName SET成规范化后完全相同值；再同键重复 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `MD-TC-002` | 旧ETag但新值巧合等当前值 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `MD-TC-003` | PATCH遗漏字段、SET(false)、CLEAR nullable、SET(null)、CLEAR携value分别提交 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `MD-TC-004` | quantity值超过13位整数/8位小数、指数形式或JS已失精度输入 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `MD-TC-005` | WarehouseCode两个值规范唯一键相同但请求键不同；旧存量碰撞待对齐 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `MD-TC-006` | PRODUCTION环境误注册SIMULATION批准/Guard/RuntimeAdapter | 整条未运行。WP14-08，跨域撤权与历史披露的完整角色组合。 |
| `MD-TC-007` | 修改请求夹带tenantId、lifecycle、reservedCapacityQty或runtime.actual | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `MD-TC-008` | Manifest2001项或超过2MiB；客户端移除失败项重用原摘要 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-009` | 成功命令、Receipt、Outbox同事务在提交前/后分别崩溃 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-010` | 本稿所有请求/响应JSON按DTO校验，错误code按页面恢复表跳转；独立Actor失去下载列权 | 整条未运行。WP14-08，跨域撤权与历史披露的完整角色组合。 |
| `MD-TC-011` | MASTER_CONDITIONS不传effect；反例夹带effect:null或quantity=0 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `MD-TC-012` | 同已核基数100/限110，准确新意图分别新增5与15；再缺单位/重叠证明 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `MD-TC-013` | 从context、WarehouseView、PublicationTargetView、PrecheckView取下一locator；从OperationView取Attempt | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `MD-TC-014` | Selector0/null首次08E；同值RuleDraftPatch；错误candidateRef类型或版本化Ref缺version | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `MD-TC-015` | CSV原值=1+1、空白＋全角＋SUM、TAB开头、a双引号b、普通A-01 | 整条未运行。建议新补充卡（Main 仓库主数据导出 Owner），导出生成、列授权和下载原件的专门出口。 |
| `MD-TC-016` | 源同包计划父ZONE-A/子AISLE-A01，两用户分别前检、不同Key采纳 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-017` | 两个前检技术ID不同、同计划业务定义；另一次改变已批准代码/父或创建决定 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-018` | PLANNED_NODE不存在、父子循环、跨仓或未批准跨级之一 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-019` | 手工及源新L初始旧容量/预占列技术0；隔离适配未核变体 | 本地 SIMULATED 已执行。本卡，手工及 SPACE 参加者、缺 Fence 零创建，检查持久值和可见响应。 |
| `MD-TC-020` | REUSE_EXISTING命中旧L，有旧0来源、生产预占与本域Block/Selector | 本地 SIMULATED 已执行。本卡，获准的 REUSE 保留原生逐列摘要、预占、本域封锁与已有 Selector。 |
| `MD-TC-021` | 已分配技术Guid、提交前计划code被手工新建占用；第二项冲突 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-022` | A已经准备、响应丢失；B仍UNKNOWN；进程重启且A.prepareId为空 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `MD-TC-023` | 采纳或规则本域APPLIED，同事务已排Confirm；发送后结果丢失 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-024` | 两个请求别名共享Canonical，旧worker要提交同时有权放弃 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-025` | 放弃已封闭但原Prepare尚未到Owner；Release先到 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-026` | 原停止确APPLIED，当前恢复Basis/Owner控制合法，恢复事务成功 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `MD-TC-027` | 恢复准备后放弃，或恢复已提交但Owner出现更新停止控制 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `MD-TC-028` | 确认/解除回执绑定错误ActionKey、Scope、源WMS Receipt或Owner | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `MD-TC-029` | GET投影p12/A7/B9；修复计算期间B10使本地p13 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `MD-TC-030` | 源B10已入权威SourceHead，依赖投影传播仍滞后p12/B9 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `MD-TC-031` | 同Actual流/Epoch/序6换MessageId及ReceiptId，同语义；另变内容 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `MD-TC-032` | 新ActualStream或Epoch也报序6但无可信转换；旧流100 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `MD-TC-033` | DELTA prev5但本地头3；另收到有据FULL_SNAPSHOT至6 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `MD-TC-034` | DesiredP2，P1真实Actual序6晚于P2序5；另有已知P1序4仅晚送 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `MD-TC-035` | 同Fact版不变、控制解释变10；Consumer应用回执列ProducerChange/旧评估 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `MD-TC-036` | 机器仍有runtime.actual.ingest，原用户失读权；再冒用选择端点或另一租户 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `MD-TC-037` | 完整执行9.6 GET→Precheck→Adopt→Operation→Resume，模拟响应/DTO存储逐项比对 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `MD-TC-038` | 后台已把Confirm AttemptRevision2改3，用户继续用2发Resume | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `COR-AC01` | MASTER_CONDITIONS返回CONDITIONS_SATISFIED，再映射到LocationView.eligibility及命令currentEffect | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `COR-AC02` | 相同范围/动作分别请求CURRENT、PLANNED 12:00、PLANNED 13:00；另以等价offset表达12:00 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `COR-AC03` | 修复已存PLANNED 12:00目标时观察已到14:00；另修CURRENT目标 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `COR-AC04` | 生产者首次发INVALIDATION_APPLICATION，接收方尚无Result.Id；两个worker同时接收 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `COR-AC05` | 同业务事件换messageId/receiptId重传；另在同流同序改outcome或scope | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `COR-AC06` | 把同合法消息送入两个隔离夹具库，内部Result.Id不同；再作一次本地投影修复 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `AC-001` | 仓库身份、唯一性及可信范围 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `AC-002` | 查询资料保存与并发 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `AC-003` | 仓库生命周期保护 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `AC-004` | 对象字段导出授权 | 整条未运行。建议新补充卡（Main 仓库主数据导出 Owner），导出生成、列授权和下载原件的专门出口。 |
| `AC-005` | 树结构合法性 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `AC-006` | 三向身份与代码域 | 整条未运行。WP13-01，真实源身份目录与正式 WMS 映射。 |
| `AC-007` | 结构不冒实物作业 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `AC-008` | 恢复历史与墓碑 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `AC-009` | 容量单位与占用Owner | 整条未运行。WP13-14，各 Owner 完整 cut、原单位和占用解释的接续。 |
| `AC-010` | 主数据与下游控制 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `AC-011` | 规则生效与历史 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `AC-012` | 属性枚举来源适配 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `AC-013` | 准确发布身份 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `AC-014` | 原子采纳及原结果 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `AC-015` | 异内容乱序未知恢复 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `AC-016` | 投影PLM与SC23 | 整条未运行。WP14-07，工程许可、WMS、SPACE 与 Runtime 的跨域整链。 |
| `AC-017` | 操作拆分与首次启用/恢复/退役 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `AC-018` | 准确范围及同发布防重 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `AC-019` | 身份及比较域 | 整条未运行。WP13-01，真实源身份目录与正式 WMS 映射。 |
| `AC-020` | 动作必要影响/完整零/竞争 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `AC-021` | 属性四模式与规则生效 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `AC-022` | 当前读权与分步恢复 | 整条未运行。WP14-08，跨域撤权与历史披露的完整角色组合。 |
| `AC-023` | DP最晚门与CI05/SC23 | 整条未运行。WP14-07，工程许可、WMS、SPACE 与 Runtime 的跨域整链。 |
| `AC-024` | 准确范围与采纳谱系 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `AC-025` | Runtime当前目标与独立事实 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `AC-026` | 规则选择与到期资格 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `AC-027` | 截止与旧义务组合 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `AC-028` | 解释回执与独立关闭 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `TC-001` | M有Tenant-A/Site-A权限，WH-A01未存在，组织关系可核 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-002` | 同范围WH-A01已存在；新建意图携带相同代码 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-003` | 可信Tenant-A，会话无Tenant-B权限；正文伪填Tenant-B | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-004` | R范围内多仓库，含受限Site-B；过滤及游标已绑定 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-005` | M读仓库token v1，另一变更形成v2 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-006` | 名称空白/WarehouseCd超10/未绑定类型枚举之一 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-007` | 仓库下存在PhysicalQty非零库存明细 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-008` | 库存净量0，但有预留/未结任务或+5/-5非零明细 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-009` | 前检无引用，提交前新增获准占用使证明失效 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-010` | R无权读取某仓库或其人员/影响详情 | 整条未运行。WP14-08，跨域撤权与历史披露的完整角色组合。 |
| `TC-011` | M仅能改名称，夹带AllowNegative/ReservedCapacityQty或未授权属性 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-012` | E获准生成快照，下载前撤销范围 | 整条未运行。建议新补充卡（Main 仓库主数据导出 Owner），导出生成、列授权和下载原件的专门出口。 |
| `TC-013` | 有效仓库和合法同仓父级，批准层级规则明确 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-014` | 祖先拟挂自己后代，或LocationLevel=0/6 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-015` | 父位于另一仓库/租户，或跨级政策尚未绑定 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-016` | 旧SPACE-04：S.Id=B.Id；既有手工作业L.Id与S.Id不同且已准确确认映射，原锚可核 | 整条未运行。WP13-01，真实源身份目录与正式 WMS 映射。 |
| `TC-017` | SourceLocationCode为31字符，WmsBin可保存而旧LocationCd≤30 | 整条未运行。WP13-01，真实源身份目录与正式 WMS 映射。 |
| `TC-018` | 两仓有同位置显示代码，稳定身份不同 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-019` | Loc-A被库存和历史流水引用，仅修正名称 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-020` | 有实物Loc-A拟改挂另一作业区/仓库 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-021` | 两位置被预留/任务/追溯引用，拟合并或拆分 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-022` | 旧位停用，恢复时同锚已被另一有效身份占用 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-023` | 历史已有真实APPLIED，当前源失联或新增限制 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-024` | 停用版本6/墓碑已记录，迟到UPSERT版本5 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-025` | 旧Location.CapacityQty=0且原合同为不限；F032保留；M仅有F022写权且版本有效 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-026` | 拟有限容量100，但单位/指标/换算来源缺项 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-027` | F032由生产Owner保留10，M无释放权 | 整条未运行。WP10-02，真实库存根、维度及准确来源身份。 |
| `TC-028` | 父范围被限制，子位IsPickable=true | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-029` | 位置可拣，库存质量/用途不满足 | 整条未运行。WP10-02，真实库存根、维度及准确来源身份。 |
| `TC-030` | 本域封锁可解除，质量隔离仍有效 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-031` | 有限容量下调，准确已有物理/生产占用超新上限 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-032` | R1当前有效，R2未来草案，旧业务引用R1 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-033` | 夹具时刻2026-10-01T00:00:00Z；实际区间/时钟政策实例未绑定 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-034` | Attrs未知键或伪装IsPickable/AllowNegative | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-035` | 旧AllowedProductType逗号列表含未知枚举/空值 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-036` | 原字段存在但源/映射版或单位Owner不可核 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-037` | 仅旧LPUB批号及逐位Version，无准确Layout合同 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-038` | 源Site与映射版不一致，或未批准混合Site变更集 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-039` | hash相符但当前批准/目标授权缺失 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-040` | 所选H35合同/提交保护已绑定，两项合法且批准有效 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-041` | 同H35组第一项合法、第二项被引用保护 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-042` | 原子提交成功但响应丢失 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-043` | 原键K已绑A，再带B提交 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-044` | 已有获准新恢复/采纳，旧停用/旧范围回执迟到 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-045` | 超时后Owner一次NOT_FOUND，覆盖不全 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-046` | 采纳已成，只丢投影/通知 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-047` | WMS采纳布局，PLM另一Target/Scope尚未知或缺许可 | 整条未运行。WP14-07，工程许可、WMS、SPACE 与 Runtime 的跨域整链。 |
| `TC-048` | 共享位置变化命中纸卷/VMI/Space旧入口/锚，兼容缺证 | 整条未运行。WP14-07，工程许可、WMS、SPACE 与 Runtime 的跨域整链。 |
| `TC-049` | 可信Site/create权、合法未占仓库码、K1新意图，无旧ObjectId/token | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-050` | 仓库V1与edit权；请求缺ExpectedToken或夹AllowNegative | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-051` | 合法同仓父、create权，手工库位无Space对象 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-052` | 新位确无库存/预留/任务，Owner能完整证范围，尚无F073 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-053` | K1已持久，用户当前可读，不知ReceiptId，源可离线 | 整条未运行。WP14-08，跨域撤权与历史披露的完整角色组合。 |
| `TC-054` | 仓库DRAFT、合法资料、启用权及必要完整空证据 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-055` | 手工位DRAFT、父仓ACTIVE、必要规则明确 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-056` | 位置DISABLED，所需源/父规则/映射有效，restore权成立 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-057` | RETIRED身份/锚有合法历史，只有普通restore权 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-058` | ACTIVE位置有实物及截止前旧任务，Owner已确认禁止新用和受控旧义务路径 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-059` | DISABLED位仍有非零实物或未结预留/任务 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-060` | DISABLED位当前C/R/T完整空，仅历史流水；旧Writer受控且保留方案明确 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-061` | 本域封锁外仍有Quality隔离/源停用，解除本域依据获准 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-062` | 11A/14A前检父仓有效，提交前父停用 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-063` | 两操作者同仓同锚建不同新节点，都曾查空 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-064` | 退役/危险采纳预检空，随后新有效预留进入范围 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-065` | 名称写权/token有效，库存Owner离线；另请求退役 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-066` | 已有手工L及旧S/B，B=S，映射Owner明确复用L | 整条未运行。WP13-01，真实源身份目录与正式 WMS 映射。 |
| `TC-067` | 旧B合法code31字符，L目标域30 | 整条未运行。WP13-01，真实源身份目录与正式 WMS 映射。 |
| `TC-068` | 本域生命周期7，源位版本3且源停用 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-069` | 源同一比较域版本5内容A，再来5内容B | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-070` | 已有较高源版合法采用及本域恢复，旧DEACTIVATE低版迟到 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-071` | MappingV1映射L且Stock引用，V2拟改仓/锚或虚构通路 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-072` | FULL_SNAPSHOT声明全范围，一变体缺末页，一完整但漏旧L | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-073` | DELTA仅L1，L2未列；准确BaseV1或不匹配变体 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-074` | 同完整PublicationVersion/Target/内容，两人K1/K2并发 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-075` | Pub1/Target已绑A，K2仍Pub1但改映射/明细B | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-076` | Pub1/Target终态REJECTED，问题已修但仍Pub1 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-077` | 原拒绝意图已证封闭，源正式Pub2关联Pub1，映射/全部门获准 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-078` | 旧目录A落库/B拒绝，新H35想接同范围 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-079` | Writer范围重叠，旧consumer仍可写且epoch护栏未证 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-080` | WMS APPLIED已成，原Runtime失败，可恢复且权限/合同齐备 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-081` | AdapterVersion/逐位Version冒充Publication/Layout，或混租户范围 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-082` | 原子组两项一冲突，UI删失败项却保ManifestDigest | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-083` | CurrentRuleR1有效，R2单位待补明确UNKNOWN | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-084` | R2送审资料齐，用户有submit权；另一变体失权 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-085` | SUBMITTEDR2与可信批准摘要同，另有旧R1批准回调 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-086` | 同量纲LIMITED110、Owner去重100、批准/字段/适配/当前门齐且到时 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-087` | APPROVED_PENDING，08W/08E争同一版本 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-088` | 显式LIMITED0、同单位占用0、类型保真Adapter；另变体只有旧裸CapacityQty | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-089` | 显式UNLIMITED无有限值，高风险批准/能力齐；另保留缺产品批准的历史反例 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-090` | UNKNOWN模式或LIMITED负值 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-091` | 本域IsBlocked=true，源Attrs缺键或给false但无本域写权 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-092` | 可清空F022与不可清空有限容量UOM分别CLEAR | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-093` | 源解释UNKNOWN，另一字段有准确N/A范围依据 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-094` | 同“件”物理60、预占40/任务40同一未收义务，Owner去重100，上限110 | 整条未运行。WP13-14，各 Owner 完整 cut、原单位和占用解释的接续。 |
| `TC-095` | 同数字但Owner不能证明重叠份额或单位不同 | 整条未运行。WP13-14，各 Owner 完整 cut、原单位和占用解释的接续。 |
| `TC-096` | 规则差分两字段，第二在提交前失权 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-097` | 已批准时钟政策夹具[2026-10-01T00:00:00Z,2026-11-01T00:00:00Z) | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-098` | R2已WITHDRAWN，旧批准回调晚到 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-099` | K1历史成功，对象现DISABLED/源离线，读权保留新写权下降 | 整条未运行。WP14-08，跨域撤权与历史披露的完整角色组合。 |
| `TC-100` | K1成功但查询者已失去操作/对象读权 | 整条未运行。WP14-08，跨域撤权与历史披露的完整角色组合。 |
| `TC-101` | 原键终态业务拒绝，当前规则/批准已变 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-102` | 同新发布，可确证无效果且拒绝权有效 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-103` | 14A已APPLIED，15R随后 | 整条未运行。WP10-51，已核全目标的源停止后继与本域控制裁决。 |
| `TC-104` | 原请求APPLYING确认丢失，查询一次NOT_FOUND | 整条未运行。WP14-08，跨域撤权与历史披露的完整角色组合。 |
| `TC-105` | Owner流到7、投影5，期望5；一变体效果前投影到8 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `TC-106` | 用户只有deliver且目标获准，无repair权 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `TC-107` | 实际导出策略/列权齐，数据含逗号/引号/公式样串，无F081 | 整条未运行。建议新补充卡（Main 仓库主数据导出 Owner），导出生成、列授权和下载原件的专门出口。 |
| `TC-108` | 合法空仓/手工草稿，无未来检验/PLM采用凭证 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-109` | VMI客户实物或+5/-5非零，部分详情遮罩 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-110` | 旧纸卷及分切子卷/VMI明细按固定仓位锚引用，仅改名称 | 整条未运行。WP14-09，旧入口在迁移、切换和兼容回退后的完整对照。 |
| `TC-111` | WMS成功Runtime未完，仅有WMSresume无Runtime委托 | 整条未运行。WP14-07，工程许可、WMS、SPACE 与 Runtime 的跨域整链。 |
| `TC-112` | 仓库DISABLED，子位一ACTIVE一DISABLED，恢复条件/保护齐 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-113` | 位置ACTIVE、源离线，但获准本域只增限制策略/block权/token齐 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-114` | 仓库DISABLED但仍有效子项/未结义务，只能查父行 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-115` | 原WMS意图非终态，Owner证未提交且可安全续办；原内容/键/当前权齐 | 整条未运行。WP14-08，跨域撤权与历史披露的完整角色组合。 |
| `TC-116` | 同出版/目标已有Canonical成功；Scope-A/Alias-A由Owner证明同一完整目标/内容，两键不同 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-117` | 第二请求声称原目标别名但成员清单或映射效果改变 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-118` | 原子目标L1/L2与另目标仅L2重叠，无发布前分区授权 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-119` | 源预先批准同出版两个独立目标，成员及全部读写依赖独立、Adapter支持 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-120` | L1/L2不重叠但共享父/映射/Runtime整场景，独立未证 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-121` | P1/P2同B0改同L，源谱系待核，P1先B1 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-122` | 获准不重叠目标各有局部前驱和Owner独立证明，真实Adapter支持 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-123` | P1成功后仅Schema/传输Adapter升级；另请求还改映射效果 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-124` | P1对L结果UNKNOWN，P2拟后继同范围；另有无关历史 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-125` | 旧A成功/B拒绝；旧code31在B合法而L30映射缺证，拟新Writer | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-126` | 预检Guard/Epoch有效，效果前Writer换代或条件到期 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |
| `TC-127` | P1 WMS成功Runtime未完，P2已选g2，P1尝试绑g1 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `TC-128` | P1已g1前检，效果前P2 g2，效果侧有当前代次保护 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `TC-129` | 当前目标仍P1，但恢复效果涉及已停用/源限制范围 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `TC-130` | P2为Desired，权威Runtime证明旧P1随后实际激活且Actual序列较新 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `TC-131` | P1实际合法激活早于P2选择/激活，但回执最后到达 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `TC-132` | 当前P1@g1，内容/映射/效果门齐，原Runtime未完可续 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `TC-133` | P1恢复整场景，P2更新其中部分且为有权新目标，无独立分区能力 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `TC-134` | 机器Runtime结果合法且原意图/范围匹配，服务ingest有效，原用户读权撤销 | 整条未运行。WP13-10，Runtime 目标代次和真实观察的独立采用。 |
| `TC-135` | WMS/Runtime Target-A完成，PLM Target-B/Scope未知或缺采用定义 | 整条未运行。WP14-07，工程许可、WMS、SPACE 与 Runtime 的跨域整链。 |
| `TC-136` | R2/R3均真批准且期望同SelectorQ1/R1 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-137` | R3在Q1失败，要替Q2；原批准是否允许此范围可核 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-138` | 两候选属获准不同指标/目标域，共享约束证可独立 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-139` | R2已From生效，到To无有权后继/备用/延续，R1旧不限 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-140` | 规则到期，条件设计假设准确范围存在真实获批备用规则或有限ContinuationDecision | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-141` | R2到期有间隙，R3后来按准确Selector前驱合法应用 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-142` | 申请时有效、效果时到To，或可信时钟未知 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-143` | Fact版/数量不变但父范围/映射解释/停用覆盖变，E1依旧解释 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `TC-144` | 08E按Owner基数100/上限110成功，后续新增15会超 | 整条未运行。WP13-14，各 Owner 完整 cut、原单位和占用解释的接续。 |
| `TC-145` | E1/E2数值均100但义务/份额/水位不同 | 整条未运行。WP13-14，各 Owner 完整 cut、原单位和占用解释的接续。 |
| `TC-146` | R2到期旧任务未结；条件设计中部分有明确保留/延续政策，部分无依据 | 整条未运行。建议新补充卡（Main 库位规则 Owner），完整 08E 应用、时钟、准确 Selector、竞争及独立批准尚缺专门出口。 |
| `TC-147` | 新源发布含旧规则属性，本域已有合法新Selector和封锁 | 整条未运行。WP10-49，Canonical 完整成员、准确 S/B/L 身份及映射决定。 |
| `TC-148` | 09Q空，尚无Guard，随后预留真实成功 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-149` | 停止涉及A/B，A有效Guard，B未知且潜在效果不可限 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-150` | 停止与新任务竞争，有真实Owner准入边界 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-151` | 任务原10、结4、留6，UOM/谱系明 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-152` | 截止时申请UNKNOWN，迟到成功边界关系未明或在边界后 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-153` | Customer/VMI实物和+5/-5非零、部分详情遮罩 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-154` | 父停止与子首次启用并发，子token未变 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-155` | 源UPSERT时本域仍封锁，后续仅本域restore | 整条未运行。WP10-51，已核全目标的源停止后继与本域控制裁决。 |
| `TC-156` | A有Guard但组合要放弃，WMS提交未知或已有新限制 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-157` | 旧剩余6拟拆两个子项，Owner有准确委托谱系 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-158` | A义务结、B仍未知，WMS停止成功，对账部分解决 | 整条未运行。WP10-06，所有占用和任务 Owner 的停用、恢复或退役证明。 |
| `TC-159` | 投影依A7/B9，旧A6失效晚来，E2关系部分已证/部分未知 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `TC-160` | 一对账问题有权Closed，Runtime未对齐、Writer待证、旧义务未结 | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `TC-161` | 失效/业务回执重投，两Consumer一RECEIVED一APPLIED_INVALIDATED | 整条未运行。建议新补充卡（Main WMS 投影 Owner），投影代次、失效应用、修复或对账的专门出口。 |
| `TC-162` | 历史成功的导出生成后列权收窄，用户另申请授权快照 | 整条未运行。建议新补充卡（Main 仓库主数据导出 Owner），导出生成、列授权和下载原件的专门出口。 |
| `TC-163` | P1 WMS成Runtime未完→R2生效后到期→位置受控停新用保留准确旧任务→P2新Runtime目标；旧P1恢复与失效回执交错 | 整条未运行。WP14-07，工程许可、WMS、SPACE 与 Runtime 的跨域整链。 |
| `SOURCE · 2128` | §9.6 GET → 预检 → 采纳 → 回查 → 下一请求 | 整条未运行。WP10-50，完整 Publication 的原子采用、原件与整组恢复。 |

## 本地分支、席位与原件

本轮从 2026-12-03 02:21:37 UTC 开始，撰写封存记录时连续执行 7562 秒。L 卡预算 28,800 秒。本地提交前的最后验证树为 12b1b65b168813c426e66c4ac0cea8655a970e7e。完整全量树为 9cb08586e2423246cb18f2dd8b23a8f28ff6972a。两者的差异限于迁移函数所有者和三个测试文件，其中两个文件为三个混合回归用例准备正式菜单键。完整候选与复验树之间仅交付报告发生变化。

原件保存在 D:/CP6-test-artifacts/WP10-01/exec-20261203T022137Z/。cleanup.json 确认本轮 11 个隔离实例均无 PID，端口无监听，相关进程为零，专属 C 盘临时目录已回收。fixture-manifest.json 登记留存的服务器版本、停机标志和业务探针摘要。

CP6-EXEC 保留 DEV-1 的 codex/wp10-01 分支与活动席位，供总控独立复核。候选提交 SHA、最终树、实际工时秒数、远端主线与空的 status --porcelain 由外部 delivery-identity.json 登记，以避免报告自引用。git-diff-stat.txt 保存 git diff --stat origin/main...HEAD，workflow-check.json 保存两侧工作流事件与实际路径核对。初版回执时，远端任务分支与同卡 PR 交由总控处理，业务台账为 PLANNED。后续登记见[同 PR 台账登记](#同-pr-台账登记)。

## WP10-01 R1 返工

本轮以原候选 `bd304b1584c39c59a94b5012c99e70350895ab91` 恢复 DEV-1。从已核远端主线 `925669c5b49456efe96e53360211f95a846ad008` 合入 WP09-01 #1367，合并提交为 `bd3a2dd235abef4564123970891787b54271b5fa`。两卡的 identity.ts 三方合并无冲突。

| 复核项 | 修正与验证 |
| --- | --- |
| 旧页签唤醒时丢失当前 UNKNOWN 原键 | pageshow 同步权限时按登录身份戳清理。当前库位原键及正文保留，旧身份原件清除。WP09-01 质检策略数组逐条核对身份戳。组件用例覆盖 UNKNOWN 同键查询、旧记录清除、质检策略混存清理。 [identity.ts:62](https://github.com/GTX537/CP6/blob/31cb449b415cda8d3d1b8176a647db9ec27a4b03/cp6.web/src/auth/identity.ts#L62) · [identity.ts:79](https://github.com/GTX537/CP6/blob/31cb449b415cda8d3d1b8176a647db9ec27a4b03/cp6.web/src/auth/identity.ts#L79) · [AuthenticationBoundary.spec.ts:102](https://github.com/GTX537/CP6/blob/31cb449b415cda8d3d1b8176a647db9ec27a4b03/cp6.web/src/auth/AuthenticationBoundary.spec.ts#L102) · [AuthenticationBoundary.spec.ts:129](https://github.com/GTX537/CP6/blob/31cb449b415cda8d3d1b8176a647db9ec27a4b03/cp6.web/src/auth/AuthenticationBoundary.spec.ts#L129) · [AuthenticationBoundary.spec.ts:159](https://github.com/GTX537/CP6/blob/31cb449b415cda8d3d1b8176a647db9ec27a4b03/cp6.web/src/auth/AuthenticationBoundary.spec.ts#L159) |
| 403/404 后手动重载复用已回滚原键 | 手动重载先作废已知范围中的回滚键。范围已清空时，取得可读范围后、回填或查询前作废。UNKNOWN 继续按原键查询。实际组件检验 403 与 404 后下一次请求使用新键，并查询 UNKNOWN 直到取回首次回执。 [LocationDraftView.vue:104](https://github.com/GTX537/CP6/blob/31cb449b415cda8d3d1b8176a647db9ec27a4b03/cp6.web/src/views/wms/LocationDraftView.vue#L104) · [LocationDraftView.vue:122](https://github.com/GTX537/CP6/blob/31cb449b415cda8d3d1b8176a647db9ec27a4b03/cp6.web/src/views/wms/LocationDraftView.vue#L122) · [LocationDraftView.spec.ts:101](https://github.com/GTX537/CP6/blob/31cb449b415cda8d3d1b8176a647db9ec27a4b03/cp6.web/src/views/wms/LocationDraftView.spec.ts#L101) · [LocationDraftView.spec.ts:123](https://github.com/GTX537/CP6/blob/31cb449b415cda8d3d1b8176a647db9ec27a4b03/cp6.web/src/views/wms/LocationDraftView.spec.ts#L123) |

验证树 `d7b8f51548f3a9a9e94395b64781a64a3862073b`。前端定向 9 个文件，共 118/118 通过。总控原始 CoordLocationUnknown.spec.ts 作为独立测试文件放在临时快照，原件摘要另记。复跑只提交一次，旧页签唤醒前后原键一致，当前页签保存的原正文仍在。主线改动涉及库位初始化直接调用的 Site 读取器，因此在 PostgreSQL 18.6 隔离实例上复跑 LocationInitializationPostgreSqlTests.cs 的六个用例，全部通过。迁移和独立旧入口组沿用原交付证据。

| 原件 | SHA-256 |
| --- | --- |
| frontend.json | 536801a443cc3ec7b9e2d874c5e2711870319ab3ffe278a580690dfd5c098088 |
| coord-unknown-r1.json | 170308ca18786028a8ac802dbcc3a552d998acd6a29ccf2c9bc742774f8d9170 |
| backend.trx | 3bd9b8c9484d92c19e53bf50913ae9fead42028af962bac0b0e346b0955dd472 |

原件目录为 `D:/CP6-test-artifacts/WP10-01/exec-20261203T054357Z-r1/`。执行方自查表 E1–E5 已随修正更新，C1/C3 的 UUID 组件回归及 G1/G2 的既有接续证据仍适用。最终提交、工作区及经核的远端状态随本轮回执登记。

## WP10-01 R2 返工

### 原键作废路径对照表

以下按 R1 候选 `31cb449b4` 的直接存储写点及其调用入口清点。库位各行中的锁均为租户、主体、仓库共用的 Web Lock。

| 原件及入口（R1 行号） | 原判定依据 | R2 判定 |
| --- | --- | --- |
| 库位 `replaceLocationDraft` 58。组件 `edited` 49、手动重载 104/122、前后翻页 146、切仓和身份重置 151、提交前替换 92 | 共享 UUID 与页签正文中的 UUID 相同，本页 `retryable` 为真便可清掉定位器和正文。503 后复制的页签会保存相同旧正文。 | 锁内重读共享 UUID、身份、尝试代次和回滚状态。仅同一次已确认回滚可作废。另一页签已接手时，只清本页旧稿并给本页独立的新草稿位置。 [locationDraftRecovery.ts:82](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L82) · [LocationDraftView.vue:113](../../../../cp6.web/src/views/wms/LocationDraftView.vue#L113) |
| 库位 `createLocationDraft` 92–111 首次提交及同键重试 | 锁内比对共享 UUID，同键重试资格来自页签正文。发送前覆写共享 UUID 和身份，页签记录待确认。 | 新提交使用空位置。重试须共享记录和页签正文同代、已回滚且同体。每次发出前登记新代次及待确认状态。共享存储不含业务正文。 [locationDraftRecovery.ts:127](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L127) · [locationDraftRecovery.ts:151](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L151) |
| 库位 `createLocationDraft` 113–121 写入失败 | 503 只更新页签回滚标记。确定的写前业务拒绝按当前 UUID 清键。网络、暂失权限和原键正文冲突保留。 | 同一锁内复核 UUID、身份及代次。503 同时把本代共享状态改为已回滚。匹配的确定拒绝清理本代，未知保持待查。 [locationDraftRecovery.ts:160](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L160) |
| 库位 `accept` 76–85。创建成功、查询或关闭返回终态，含迟到回执 | 锁内复核页面、共享 UUID、仓库及回执字段。COMMITTED/CLOSED 清理，UNKNOWN 保留。 | 再比对请求开始时的共享尝试。终态只清匹配记录，迟到结果不能覆盖后续代次。旧 UUID 无代次时仍能按原键查回终态。 关闭命令发出前记录新代次，丢失确认后保留原键。 [locationDraftRecovery.ts:113](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L113) · [locationDraftRecovery.ts:175](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L175) |
| 库位 `pendingLocationDraft` 27–35。`identity.ts` 62–77、87、122、129。鉴权同步、登出、登录轮换、挂载及重置 | 按共享身份戳清理异主定位器，本页正文单独按自身身份戳清理。身份切换清除无法归属的历史定位器。 | 读取时隐藏异主记录。清理时在仓库锁中重读当前登录和共享归属。同身份各页签及其待查尝试均保留。页签正文及草稿选择按自身身份清理。 [identity.ts:63](../../../../cp6.web/src/auth/identity.ts#L63) · [identity.ts:71](../../../../cp6.web/src/auth/identity.ts#L71) · [locationDraftRecovery.ts:32](../../../../cp6.web/src/auth/locationDraftRecovery.ts#L32) |
| 组件 `clear` 81、`run` 86、`keyChanged` 153、挂载/卸载 158–159。自动重载和权限拒绝 | 清页面、更新序号、自动同步。卸载保留恢复材料。权限拒绝本身不删除定位器。 | 保留此行为。手动重载恢复范围后走首行作废。自动重开继续恢复当前尝试。 [LocationDraftView.vue:83](../../../../cp6.web/src/views/wms/LocationDraftView.vue#L83) · [LocationDraftView.vue:160](../../../../cp6.web/src/views/wms/LocationDraftView.vue#L160) |
| 质检 `replaceDraft/configure/clearContext/operation` 48–59。`refresh` 20–29。身份层 79–85 | 编辑、折叠和卸载只改本实例。刷新与身份切换按本页 sessionStorage 当前数组筛选合法原件及归属。质检无跨顶层页签共享的 localStorage 原键。 | 维持作用域与筛选行为。打开或切换编辑器不会删除待查原件。 [qualityPolicyRecovery.ts:19](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L19) · [qualityPolicyRecovery.ts:52](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L52) · [identity.ts:88](../../../../cp6.web/src/auth/identity.ts#L88) |
| 质检 `execute/persist` 32–38、60–101、`recover` 109 起。新尝试、同键重试、查回终态、迟到成功/失败、503 和写前拒绝 | 同页组件共享内存快照，按身份、范围、规范化 UUID 及 attempt 判归属。数组写回以缓存为依据。 | 写回前从当前 sessionStorage 取值，对本原件比对尝试代次，保留同数组其他原件。改稿仅换编辑键。只有匹配的确定结果可移除恢复原件。 [qualityPolicyRecovery.ts:32](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L32) · [qualityPolicyRecovery.ts:65](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L65) · [qualityPolicyRecovery.ts:116](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L116) |

共享身份层内的订单外汇、工作流等清理仅写各自的页签记录。登录资料和 epoch 使用独立键，影响库位和质检原件的入口为表内的身份清理函数。浏览器缺少 Web Locks 时，提交入口停用，退出登录仍同步清理异主记录。独立草稿与原草稿共用仓库锁，正文始终只在所属页签。仅有旧版 UUID 和正文而无共享代次的历史记录按原键查询。

### 本轮定向验收

在同一共享 localStorage 和两份独立 sessionStorage 中挂载两个库位组件。A 的范围预检分别返回 403 和 404，B 同键同体重试后丢失确认。A 重载并按新键发送，A 和 B 的确认均丢失时仍各自按键查回。正例验证同代回滚可删，另一反例验证较新的回滚也须保留。另有用例覆盖旧版记录、关闭确认丢失，以及质检迟到的三类结果。[库位双页签](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L141) · [回滚代次](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L192) · [关闭确认](../../../../cp6.web/src/views/wms/LocationDraftView.spec.ts#L232) · [质检写回](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L133)

一次 Vitest 运行，库位草稿 38/38、身份边界 3/3、质检策略面板 12/12，合计 53/53，失败与跳过均为 0。质检折叠重开用例出现四条 Vue 组件属性枚举提示，与 R1 总控同一用例的日志一致。R2 差异限于前端及 DELIVERY，后端、迁移和全量套件按卡 N/A。

验证输入树为 `180a34f0223c6338d1696156975c55427d59c8d8`，按 Git 原始对象校验 1,719 个快照文件。原件位于 `D:/CP6-test-artifacts/WP10-01/exec-20261203T061052Z-r2/`，`frontend.json` SHA-256 为 `366b224645f0b37f0003f8db128b22b0d043a419a8ba7e91ccad8f7ada148fe5`。提交身份和工作区状态另见同目录 `delivery-identity.json` 及 `status-porcelain.txt`。本轮 E1–E5 逐条证据见[交付自查](#交付自查)。

## 总控独立复核

| 轮次及候选 | 结论 | 复核记录 | 原件 |
| --- | --- | --- | --- |
| 首轮 bd304b158 | FAIL | 旧页签唤醒删除当前身份的 UNKNOWN 原键。范围预检被拒后，手动重载仍复用已回滚的旧键。 | `D:/CP6-test-artifacts/WP10-01/coord-verify-20261203T052135Z/RECEIPT.md` |
| R1 31cb449b4 | FAIL | 首轮两个问题的定向复验通过。复制页签交错时，手动重载按本地旧回滚标记删除其他页签当前待确认的共享原键。 | `D:/CP6-test-artifacts/WP10-01/coord-verify-r1-20261203T055930Z/RECEIPT.md` |
| R2 d36fb4a94 | PASS | Vitest 5 个套件 59/59，失败及跳过均为 0。双页签锁排队探针 1/1。作废路径对照表逐行核对，未发现表外路径。WP09-01 质检策略与录入回归通过。 | `D:/CP6-test-artifacts/WP10-01/coord-verify-r2-20261203T062440Z/RECEIPT.md` |

R1/R2 收紧 WP09-01 已合并的 `cp6.web/src/auth/qualityPolicyRecovery.ts` 原键恢复规则。写回时重核当前原件，保留同页其他待查原件。执行侧质检策略组件 12/12，总控独立复核中的质检策略 12/12、质检录入 5/5。

## 有效时间与预算

初版取 exec-20261203T022137Z/delivery-identity.json 的 elapsedSeconds 7,619 秒。R1 取 exec-20261203T054357Z-r1/delivery-r1-identity.json 的 elapsedSeconds 735 秒，由 R1 派工 JSONL 窗口校对。R2 从 rework-r2-dispatch-20261203/codex-run.jsonl 中 DEV-1 的 resume 时间 2026-12-03T06:09:46.459686+00:00 起，至 exec-20261203T061052Z-r2/delivery-identity.json 的 observedUtc 2026-12-03T06:20:19.7879662Z，计 633.328 秒。合计 8,987.328 秒，含执行和本地验证。轮间等待、总控独立复核、台账登记及已复用的历史验证均排除在本卡工时外。L 卡预算 28,800 秒，剩余 19,812.672 秒，缓冲使用 0 秒。

计划累计有效时间 841,514.327 秒，`closed_cards` 增至 104 张。

## 同 PR 台账登记

产品候选为 `d36fb4a940ee1b6e4ced1f9875be5247f748b3bc`，树为 `7c7b6cbd9423ab3d82b36d7e0a681eef60c349b9`，已包含经核对的主线 `925669c5b49456efe96e53360211f95a846ad008`。总控已登记草稿 PR，合入并回读远端前为卡级 DONE 候选。PR #1368 合入受保护的 main 并核对远端同时包含产品候选及本次台账提交后，本登记生效。实际远端合并 SHA 以总控回执为准。 [PR #1368](https://github.com/GTX537/CP6/pull/1368)

WMS-MASTER-01 保持 PLANNED。235 条原 AC/TC 中，仅 MD-TC-019、MD-TC-020 依据隔离 PostgreSQL 模拟正反例实测登记 PASS。余 233 条及第 2128 行必需连续场景保持 NOT_RUN，必需修订运行场景为 0。剩余出口按 DELIVERY 逐项对照，含 WP10-49 的完整 Canonical 映射、WP10-50 的整组 Publication 及连续场景、WP10-06/WP10-51 的全 Owner 生命周期与真实源停止恢复、WP14-09 的旧入口迁移回退及相关 WP13/WP14 联验。库位规则、WMS 投影、主数据导出三类建议补充出口继续保留在原验收逐项表。目标覆盖卡 WP10-06、WP10-49、WP10-50、WP10-51 仍开放。逐项证据和后继归属见[原验收逐项出口](#原验收逐项出口)与[下一张卡怎样接入](#下一张卡怎样接入)。
