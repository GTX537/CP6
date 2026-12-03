# 原键恢复读门对照表

本次接收身份只写入 Stock 内部原件。下表分别追到现有对外入口、命中后的判定和首次返回冲突的位置。判定以派工基线和本分支源码为准。路径相对仓库根。

| 原键路径 | 回执中的对象 | 普通读与恢复源码 | 未命中、撤权、冲突 |
| --- | --- | --- | --- |
| Stock GET operations/v1/{id}，v1/v2 共用 | 单笔或两腿的准确 StockId，含部门与租户 | 普通 `StockOperationsService.cs:38,55`；恢复 `StockMovementService.OriginalOperations.cs:125,137,169` 进入同一 `OperationsAccessV1.Inventory.cs:33` | 已提交时核每个库存行，缺一则 403。未命中返回 UNKNOWN。两侧正文有差异。 |
| 同一 GET | 全部准确 StockTransactionId | 普通库存历史与流水 `StockOperationsService.cs:58,68`；恢复按 `OperationsAccessV1.Inventory.cs:40` 计数并登记最终复核 | 已提交原件仍然保留。已封闭键返回 CLOSED，只校 actor 和合同。 |
| Stock v1/v2 同键同体 Apply/Move | 全部库存行 | `StockController.cs:43,50,59,66`；`StockMovementService.Creation.cs:28,46`；`StockMovementService.OriginalOperations.cs:86,94,125` | 使用原 actor 和当前 query，已提交时复用库存读权限。 |
| 同一重放 | 全部库存流水和两腿 | `StockMovementService.OriginalOperations.cs:132,137`；普通 `StockOperationsService.cs:58,68` | 两腿均可读才给保存的结果。主线失权与未命中形状不同。 |
| Stock 同键异体、异合同或封闭键；主动 close | StockId / TransactionId、原 actor、原合同 | `StockMovementService.OriginalOperations.cs:92,125,151,169` | 409 分支早于库存和流水复核。空键 close 可写 CLOSED 墓碑。现有客户端依赖该旧协议。 |
| 正式 RMA 物理回执原 command 查询 | 原 application、work、authorization 和 share 引用 | 普通 `RmaFormalOwnerV1.PhysicalStore.cs:130`；查询与重放 `RmaFormalOwnerV1.PhysicalRegister.cs:99,107` | 命中时复核当前 application。未观察到的键通过当前 application 门后返回 NOT_OBSERVED。 |
| 同一查询及同键同体重放 | IN receipt、原准确 movement、对应 Stock root/slice、pool 版本 | 普通 `RmaFormalOwnerV1.PhysicalStore.cs:138`，恢复同一 `RmaInboundAdapterV1.cs:184`，按原 IN receipt 查 `RequireReceipt`。库存和流水普通门见上。 | 复用了 IN 收据读门，未证明所有 Stock/来源对象各自的当前读门。新增内部出生身份没有加入 HTTP DTO。 |
| RMA 同键异体或已终结 work 再请求 | application、IN receipt 与下挂 Stock 引用 | `RmaFormalOwnerV1.PhysicalRegister.cs:99` 的 actor/参数比较在 Current、ReadPhysicalResults 之前 | 存在先 409 后核读门的旧路径。CONFIRM 响应丢失按原 command 恢复。 |
| REP 原 command GET | 原 order/snapshot、source/target location、Stock receipt ref | 普通 `ReplenishPlanningOwnerV1.cs:43,67`、`ReplenishPlanningOwnerV1.Execution.cs:167`；恢复 `ReplenishPlanningOwnerV1.cs:251` | 读取命中的 resultId 后按原 doc 重核 Visible。未命中返回 UNKNOWN。库存根、额度、Claim、来源叶的逐件准入未获证实。 |
| REP 同键同体、同键异体或已停执行 | 同一组 order/location/Stock 引用 | `ReplenishPlanningOwnerV1.cs:95,103`；`TransferRootMoveV1.cs:101,120` 先核 Transfer 可见性；Stock 内部 `StockDirectMoveV1.Original` 只在已进入外层后取保存结果 | 终结键沿用原决定。父层 digest 冲突早于 Visible。内部参加者的 Original 不提供独立 HTTP 披露权。 |

新组合 profile 的 GET、同键同体、异体、封闭键都需要普通对象读门先于披露或 409，并在无权、空范围、跨租户时与未命中逐字节同体 404。尚未建立各来源逐份权威映射，也没有这一 profile 的“缩窄 404 → 恢复完整回执”真机证据。这项仍在 WP10-02；WP10-03 接手后续通用数量入口，WP14-08 做跨域验收。

前端原键作废对照表不适用。本次没有修改恢复 store、草稿或共享存储。StockQueryView.vue:205、218、244 是原有库存查询、历史和 QC 操作。
