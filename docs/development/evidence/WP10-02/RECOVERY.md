# 原键恢复与普通读门

登记范围由原 Order/Transfer、环境、原库存 operation 与 WMS-IN 新生根确定。相同 UUID 出现在不同 Owner 的原始日志中时，各自按原合同恢复。原键未观察到不能证明原意图没有效果。

| 入口与分支 | 回执中的准确对象 | 普通读及恢复共用的判定 | 冲突与实测 |
| --- | --- | --- | --- |
| GET /api/wms/replenish/v1/orders/{id}/stock-operations/{key}，GET /api/wms/replenish/v1/operations/{key} 命中登记终态 | 原 actor、order、版本、部门、原 source 与 target、Remarks | ReplenishPlanningOwnerV1.Orders.cs:72 普通订单及历史，ReplenishPlanningOwnerV1.cs:43 的 Visible。恢复从保存的 resultId 读原版本并核对原 Ref、revision、当前备注字段门。ReplenishPlanningOwnerV1.StockProfile.cs:63。 | 不能完整披露时统一 STOCK_ORIGINAL_NOT_FOUND。带 order 的入口先查当前 order 范围。通用 GET 在已激活 Stock 的租户/环境也将缺键映射到相同 404。StockProfile_HTTP_hidden_original_replay_and_conflict_match_missing_then_restore_all_bytes。 |
| REP complete/stop 同键同体、异体，已封闭命令 | 上述对象及 Transfer request、stage、准确范围、根、Claim、双端和移动后的当前库位 | 原 order 的 Visible → TransferRootMoveV1.cs:80 的 RequireOriginalRead，复用 Transfer 的 Visible 和 Stock 普通读取的部门/库位范围。按原 request/range 与同一个 Stock decision 校验两腿和 Claim，不从请求体选新对象。OperationsAccessV1.Inventory.cs:12 的 SourceAsync 将普通 query 权与最终复核传回外层。 | 全部读门通过后才比较 action/digest，异体 409。同键同体给原 order 原文。封闭键不改变原 Stock 决定。StockProfile_empty_writer_binding_insert_recollects_the_same_seal_and_preserves_the_closed_receipt、RepExecution_lost_commit_ack_recovers_original_after_execute_revocation。 |
| REP 登记订单以 dispatch 等命令已占用的键提交 complete/stop | 原命令所属订单与历史版本、创建人、部门、原两端库位、备注读权 | ReplenishPlanningOwnerV1.StockProfile.cs:63 先复用普通订单/历史可见性及字段投影，再核对已存正文；普通命令可按原类型判定占键。只有匹配的库存终态可重放为库存回执。 | 可完整读取的占用键返回主线的 409 REP_COMMAND_CONFLICT 原正文。零范围时，重放与缺键的 404 逐字节一致。[仓内复核用例](../../../../CP6.Tests/Erp/StockProfileReviewPostgreSqlTests.cs#L49) |
| GET /api/wms/stock/profile/v1/orders/{orderId}/operations/{operation} | 已登记 Stock 原 operation、回执、canonical、sourceDemand、stage、根/半开份额、原两腿和 Claim | StockController.cs:34；ReplenishPlanningOwnerV1.StockProfile.cs:98 通过同一 Visible 复核 REP、Transfer 和独立 wms-stock/query。TransferRootMoveV1.cs:80 对根的当前库位、来源、回执和 Claim 校验；StockDirectMoveV1.Original 在同一原生读事务内取原决定。 | 只有匹配该 order 原 operation 才返回整份 StockMoveReceiptV1。StockProfile_HTTP_hidden_original_replay_and_conflict_match_missing_then_restore_all_bytes 同时检查独立撤销库存 query 和恢复后的字节。 |
| Stock 登记决定经 REP 原命令请求异体 | 同上，并包含保存的 REP order、Stock 原决定、Transfer sourceDemand/stage 及 Claim | 经 REP complete/stop 复用 TransferRootMoveV1.RequireOriginalRead 及 wms-stock/query，再比较原键的动作和输入摘要。Stock profile 的 GET 只读，异体占键由原父命令处理。 | 可读时父命令 409 REP_COMMAND_CONFLICT。库存原件不可读时，Stock GET 和父命令均与各自的缺键正文同为 404。StockProfile_HTTP_hidden_original_replay_and_conflict_match_missing_then_restore_all_bytes。 |
| 正式 RMA POST physical/commands/query、同键物理命令重放、异体 | 原 actor、application、work、授权、发货单、部门与字段、action、IN Receipt 与逐行实收 | RmaFormalOwnerV1.cs:71 的 Current/Access，RmaFormalOwnerV1.PhysicalStore.cs:130 的普通工作读取、:138 的 ReadPhysicalResults，RmaInboundAdapterV1.cs:184 的原收货单和 RequireReceipt。恢复走 RmaFormalOwnerV1.PhysicalRegister.cs 的 DisclosePhysical，再判定冲突。 | 登记接收的命中不可读与缺键均为 404；恢复后得到原命令完整结果。有效读取时异体仍为 409。StockProfile_registered_IN_birth_queries_replays_and_conflicts_share_receipt_and_stock_read_gates。 |
| RMA 未登记申请查询命中另一张申请原键 | 原 actor、申请及原工作绑定 | RmaFormalOwnerV1.PhysicalRegister.cs:125 对现有未登记申请使用原 DisclosePhysical 校验绑定，再决定是否存在可披露原件。 | 两张申请均可读且原命令确实存在时，错配保持原 HTTP 403 OBJECT_FORBIDDEN。真正缺键仍为 200 NOT_OBSERVED。[主线字节回归](../../../../CP6.Tests/Erp/StockProfileReviewPostgreSqlTests.cs#L103) |
| 同一 RMA 路径的库存部分 | 逐行 MovementId、出生根与半开份额、池、当前原库位、原来源清单及物理行 | StockBirthDisclosureV1.cs:11 从真实 work、plan、root_receipts 识别出生登记。Require 按保存的 movement 集合逐一核对原根、逐行半开份额总量及 StockMovementSequenceV1 的原流水序列。按 PoolVersions 与 LedgerEntries 的准确池 ID 查询 InventoryStocks，并用收货与 Stock 各自的普通 query 复核原流水及当前库位。普通工作读取与原件恢复共用这些检查，库存出生身份保持内部 wire。 | 状态丢失沿原 physical command 查回。RmaPhysical_new_root_keeps_original_leaf_received_dimension_pool_and_exact_native_slice、RmaPhysical_actual_HTTP_runs_native_receipt_and_recovers_with_current_read_rights。R1 的 StockProfile_registered_IN_birth_queries 还逐一隐藏准确库存池、撤销独立库存和收货读权，核对与缺键同体，恢复后取得完整原结果。 |
| 原 Stock v1/v2 Apply/Move、operations/v1/{operation} GET/close；无 profile 登记 | Main.Wms.StockMovement 的原 StockId、TransactionId、原 actor、两腿与原创建合同 | StockMovementService.OriginalOperations.cs:86、125、169，普通 StockOperationsService.cs:38、58 及 OperationsAccessV1.Inventory.cs:33、40。模拟开账会拒绝已存在的普通库存；REP 的专用 decisions 与 WMS-IN 继承数量参加者均不写这个独立命令日志。 | 原合同继续返回 UNKNOWN/CLOSED、原 403/409；已有关闭墓碑仍阻止晚到的旧命令。Stock_original_recovery_requires_each_current_effect_id_actor_and_tenant、Stock_original_concurrent_same_key_applies_once_unknown_close_prevents_late_application。 |
| 无 Stock opening 的原 REP；原 RETURN 工作且无新根 | 未登记的 REP 或原根退回对象 | ReplenishPlanningOwnerV1.cs 的 OperationAsync 和 RmaFormalOwnerV1.PhysicalRegister.cs 的 QueryPhysicalCommandAsync 经原 Owner 准入。 | 原 UNKNOWN、NOT_OBSERVED 和既有对象门保留。RepDraft_prepare_lost_ack_recovers_after_revoke_and_current_source_scope_protects_history、RmaPhysical_original_root_partial_receipt_updates_actual_stock_inbound_claims_and_preserves_original_recovery。 |

库存、补货和 RMA 的登记错误均有稳定正文。同一入口的未命中、当前权限不足或零范围按原始 HTTP 响应字节比较。RMA 的请求关联号在该 404 上随响应头返回，以免请求追踪值改变错误正文。恢复保留原表中的命令、回执和已提交效果。

本卡没有改动浏览器的原键保存、删除、覆盖及跨页签协调。前端作废对照不适用。

## 源码定位

| 对象与分支 | 共用门或调用点 |
| --- | --- |
| REP 普通订单、历史 | [ReplenishPlanningOwnerV1.Orders.cs:72](../../../../CP6.Core/Services/Wms/Replenish/ReplenishPlanningOwnerV1.Orders.cs#L72) |
| REP 普通范围门 | [ReplenishPlanningOwnerV1.cs:43](../../../../CP6.Core/Services/Wms/Replenish/ReplenishPlanningOwnerV1.cs#L43) |
| REP 精确原件及字段 | [ReplenishPlanningOwnerV1.StockProfile.cs:63](../../../../CP6.Core/Services/Wms/Replenish/ReplenishPlanningOwnerV1.StockProfile.cs#L63) |
| REP 原 command GET | [ReplenishPlanningOwnerV1.StockProfile.cs:82](../../../../CP6.Core/Services/Wms/Replenish/ReplenishPlanningOwnerV1.StockProfile.cs#L82) |
| 登记 Stock GET | [ReplenishPlanningOwnerV1.StockProfile.cs:98](../../../../CP6.Core/Services/Wms/Replenish/ReplenishPlanningOwnerV1.StockProfile.cs#L98) |
| REP 重放与异体 | [ReplenishPlanningOwnerV1.StockProfile.cs:138](../../../../CP6.Core/Services/Wms/Replenish/ReplenishPlanningOwnerV1.StockProfile.cs#L138) |
| Transfer 与 Stock逐对象验证 | [TransferRootMoveV1.cs:80](../../../../CP6.Core/Services/Wms/Transfer/TransferRootMoveV1.cs#L80) |
| RMA 普通 work | [RmaFormalOwnerV1.PhysicalStore.cs:130](../../../../CP6.Core/Services/Wms/RmaFormalOwnerV1.PhysicalStore.cs#L130) |
| RMA 精确原件与冲突 | [RmaFormalOwnerV1.PhysicalRegister.cs:113](../../../../CP6.Core/Services/Wms/RmaFormalOwnerV1.PhysicalRegister.cs#L113) |
| 接收出生根、池、原流水、库位 | [StockBirthDisclosureV1.cs:24](../../../../CP6.Core/Services/Wms/StockKernel/StockBirthDisclosureV1.cs#L24) |
| RMA 登记新生根的 HTTP 404 | [RmaFormalController.cs:35](../../../../CP6.WebApi/Controllers/Wms/RmaFormalController.cs#L35) |
| 普通库存对象 | [OperationsAccessV1.Inventory.cs:33](../../../../CP6.Core/Services/Integration/OperationsAccessV1.Inventory.cs#L33) |
| 普通库存流水 | [OperationsAccessV1.Inventory.cs:40](../../../../CP6.Core/Services/Integration/OperationsAccessV1.Inventory.cs#L40) |
