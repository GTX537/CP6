# 库存写者与入口台账

按派工基线的库存服务、依赖注入、直接调用、原生写和 HTTP/UI 核对。本次实际采用范围是已登记的直接移库和 WMS-IN 新生根。

| 源码 | 调用或职责 | 写入范围与状态 |
| --- | --- | --- |
| CP6.Core/Services/Mes/BackflushService.cs:121 | ApplyAsync（121） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Mes/BackflushService.Owner.cs:69 | InheritTransactions、ApplyWithinOwnerAsync（69, 78） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Pur/Contracts/WmsIssueServiceAdapter.cs:39 | ApplyAsync（39） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Pur/Contracts/WmsReceiveServiceAdapter.cs:12 | 接口、绑定或委托到原 Owner（12） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/CrossDockService.cs:73 | ApplyAsync（73, 85） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/ExpiryService.cs:66 | ApplyAsync（66） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/IInboundService.cs:27 | 接口、绑定或委托到原 Owner（27） | 接口声明或注释；效果见其调用方。 |
| CP6.Core/Services/Wms/IMobileService.cs:12 | 接口、绑定或委托到原 Owner（12） | 接口声明或注释；效果见其调用方。 |
| CP6.Core/Services/Wms/InboundService.cs:510 | ApplyWithinOwnerAsync、ApplyAsync（510, 511） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/InboundService.Owner.cs:106 | InheritTransactions（106, 141, 172） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/IStockMovementService.cs:21 | ApplyAsync、MoveAsync（21, 27） | 接口声明或注释；效果见其调用方。 |
| CP6.Core/Services/Wms/KittingService.cs:207 | ApplyAsync（207, 226, 248, 267） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/LpnService.cs:293 | MoveAsync、MoveCoreAsync、MoveWithinOwnerAsync（293, 302, 308, 316, 384, 391） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/MobileService.cs:157 | MoveAsync（157） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/MobileTaskV1Service.cs:241 | MoveAsync（241） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/MobileTaskV2Service.cs:250 | ApplyAsync、MoveAsync（250, 382, 810, 1120, 1127, 1190） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/OutboundService.cs:273 | InheritTransactions、ApplyWithinOwnerAsync、ApplyAsync（273, 860, 861） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/OutboundService.Owner.cs:68 | InheritTransactions（68, 99, 122） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/ReturnCorrectionOwnerV1.cs:13 | 接口、绑定或委托到原 Owner（13） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/ReturnCorrectionStockV1.cs:53 | InheritTransactions、ApplyReturnCorrectionWithinOwnerAsync（53, 54） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/ReturnDispositionOwnersV2.cs:7 | 接口、绑定或委托到原 Owner（7） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/ReturnDispositionOwnerV2.cs:13 | 接口、绑定或委托到原 Owner（13） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/ReturnDispositionStockV2.cs:140 | InheritTransactions、ApplyReturnDispositionWithinOwnerAsync（140, 141） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/RmaInboundAdapterV1.cs:12 | 接口、绑定或委托到原 Owner（12） | RMA → WMS-IN → Stock，按原清单分 RECEIPT/RETURN，共用外层原生事务。 |
| CP6.Core/Services/Wms/RmaService.cs:138 | ApplyAsync（138, 202, 211, 226） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/SerialInventoryService.Authority.cs:53 | ApplyAsync、InheritTransactions、ApplyWithinOwnerAsync、MoveAsync、MoveWithinOwnerAsync（53, 59, 60, 67, 73） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/SerialInventoryService.cs:16 | 接口、绑定或委托到原 Owner（16） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/StockMovementService.Creation.cs:24 | ApplyCommandAsync、InheritTransactions、ApplyWithinOwnerAsync、MoveCommandAsync、MoveCoreAsync（24, 36, 37, 42, 59, 60） | 原数量 Owner 的库存、流水、元数据、部门映射及原结果。已登记移库绑定的旧库存键由原数据库触发器封锁外写。 |
| CP6.Core/Services/Wms/StockMovementService.cs:199 | MoveCoreAsync（199） | 原数量 Owner 的库存、流水、元数据、部门映射及原结果。已登记移库绑定的旧库存键由原数据库触发器封锁外写。 |
| CP6.Core/Services/Wms/StockMovementService.Inheritance.cs:9 | InheritTransactions（9, 10） | 原数量 Owner 的库存、流水、元数据、部门映射及原结果。已登记移库绑定的旧库存键由原数据库触发器封锁外写。 |
| CP6.Core/Services/Wms/StockMovementService.MoveMetadata.cs:7 | 接口、绑定或委托到原 Owner（7） | 原数量 Owner 的库存、流水、元数据、部门映射及原结果。已登记移库绑定的旧库存键由原数据库触发器封锁外写。 |
| CP6.Core/Services/Wms/StockMovementService.OriginalOperations.cs:17 | ApplyCommandAsync、InheritTransactions、ApplyWithinOwnerAsync、MoveCommandAsync、MoveCoreAsync（17, 35, 36, 40, 56, 57） | 原数量 Owner 的库存、流水、元数据、部门映射及原结果。已登记移库绑定的旧库存键由原数据库触发器封锁外写。 |
| CP6.Core/Services/Wms/StockMovementService.Owner.cs:13 | ApplyAsync、InheritTransactions、ApplyWithinOwnerAsync、MoveAsync、MoveCoreAsync、MoveWithinOwnerAsync（13, 29, 30, 43, 49, 61, 62, 82, 89, 92, 93） | 原数量 Owner 的库存、流水、元数据、部门映射及原结果。已登记移库绑定的旧库存键由原数据库触发器封锁外写。 |
| CP6.Core/Services/Wms/StockMovementService.ReturnCorrection.cs:9 | ApplyReturnCorrectionWithinOwnerAsync（9） | 原数量 Owner 的库存、流水、元数据、部门映射及原结果。已登记移库绑定的旧库存键由原数据库触发器封锁外写。 |
| CP6.Core/Services/Wms/StockMovementService.ReturnDisposition.cs:11 | ApplyReturnDispositionWithinOwnerAsync（11） | 原数量 Owner 的库存、流水、元数据、部门映射及原结果。已登记移库绑定的旧库存键由原数据库触发器封锁外写。 |
| CP6.Core/Services/Wms/StockMovementService.Transfer.cs:11 | ApplyTransferWithinOwnerAsync（11） | 原数量 Owner 的库存、流水、元数据、部门映射及原结果。已登记移库绑定的旧库存键由原数据库触发器封锁外写。 |
| CP6.Core/Services/Wms/StockRmaPostingV1.cs:78 | InheritTransactions、ApplyWithinOwnerAsync（78, 83） | 入库参加者。新来源根保留收到时维度与来源。退回沿用原根及半开份额。 |
| CP6.Core/Services/Wms/StockTakeService.cs:277 | ApplyAsync（277） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/StockTakeService.Owner.cs:124 | InheritTransactions（124） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.cs:20 | 接口、绑定或委托到原 Owner（20） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.Stages.cs:124 | InheritTransactions、ApplyTransferWithinOwnerAsync（124, 125） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。命中已登记坐标时由 stock_root_writer 拒绝其库存 DML；该业务 Owner 的其他效果由对应下游接入。 |
| CP6.WebApi/Controllers/Wms/StockController.cs:44 | ApplyCreationCommand、ApplyCommandAsync、MoveCreationCommand、MoveCommandAsync、ApplyAsync、MoveAsync（44, 46, 51, 53, 62, 69, 158, 181） | 原库存、流水、创建上下文、v1/v2 及旧数量命令，逐路由见下。 |
| CP6.WebApi/Program.cs:548 | 接口、绑定或委托到原 Owner（548） | DI 映射和已登记服务。 |

## HTTP、页面和间接写者

| 键或路径 | 用途与边界 |
| --- | --- |
| GET /api/wms/stock/profile/v1/orders/{orderId:guid}/operations/{operation:guid} · CP6.WebApi/Controllers/Wms/StockController.cs:34 | 按原 order 及 Stock operation 读准确回执，复核库存、调拨和补货的当前普通读权。 |
| GET /api/wms/stock/creation-context/{operation} · CP6.WebApi/Controllers/Wms/StockController.cs:44 | 当前普通读或读取原操作，沿用所属合同。 |
| POST /api/wms/stock/commands/v2/apply · CP6.WebApi/Controllers/Wms/StockController.cs:48 | 原数量写入口，沿用所属合同。 |
| POST /api/wms/stock/commands/v2/move · CP6.WebApi/Controllers/Wms/StockController.cs:55 | 原数量写入口，沿用所属合同。 |
| POST /api/wms/stock/commands/v1/apply · CP6.WebApi/Controllers/Wms/StockController.cs:64 | 原数量写入口，沿用所属合同。 |
| POST /api/wms/stock/commands/v1/move · CP6.WebApi/Controllers/Wms/StockController.cs:71 | 原数量写入口，沿用所属合同。 |
| GET /api/wms/stock/operations/v1/scope · CP6.WebApi/Controllers/Wms/StockController.cs:78 | 当前普通读或读取原操作，沿用所属合同。 |
| GET /api/wms/stock/operations/v1/{operation:guid} · CP6.WebApi/Controllers/Wms/StockController.cs:82 | 当前普通读或读取原操作，沿用所属合同。 |
| POST /api/wms/stock/operations/v1/{operation:guid}/close · CP6.WebApi/Controllers/Wms/StockController.cs:86 | 封闭原键，沿用所属合同。 |
| GET /api/wms/stock · CP6.WebApi/Controllers/Wms/StockController.cs:92 | 当前普通读或读取原操作，沿用所属合同。 |
| GET /api/wms/stock/{stockId:guid}/history · CP6.WebApi/Controllers/Wms/StockController.cs:132 | 当前普通读或读取原操作，沿用所属合同。 |
| POST /api/wms/stock/apply · CP6.WebApi/Controllers/Wms/StockController.cs:154 | 原数量写入口，沿用所属合同。 |
| POST /api/wms/stock/move · CP6.WebApi/Controllers/Wms/StockController.cs:177 | 原数量写入口，沿用所属合同。 |
| GET /api/wms/stock/transactions · CP6.WebApi/Controllers/Wms/StockController.cs:200 | 当前普通读或读取原操作，沿用所属合同。 |
| cp6.web/src/views/wms/StockQueryView.vue:205 · search | 分页库存读取。 |
| cp6.web/src/views/wms/StockQueryView.vue:218 · history | 准确行历史。 |
| cp6.web/src/views/wms/StockQueryView.vue:244 · setQcStatus | 将当前对象交给 QC Owner。 |
| CP6.Core/Services/Wms/StockMovementService.Creation.cs:75 · EF（75） | 直接新增或修改既有库存/流水，按原 Owner 事务处理。 |
| CP6.Core/Services/Wms/StockMovementService.cs:116 · EF（116, 165） | 直接新增或修改既有库存/流水，按原 Owner 事务处理。 |

Stock 的 POSTING、CLAIM_CREATE/BACKING/ALLOCATE/PICK/RELEASE/REBIND、HOLD_PLACE/RELEASE、CORRECTION_APPLY、RECONCILIATION_APPLY、SOURCE_APPLICATION，以及 RMA、IN、RSV、OUT、DEL、MES、QA、MASTER、导入、worker、维修、迁移和切换的清单见事务与恢复规范 §1.2。本卡的登记值取自真实 databaseBinding、主体、触发器、索引、外键及准确成员。正式的其他来源与写种须由所属 Owner 采用；逐项归属见 [剩余出口](DELIVERY.md#剩余出口)。

## 入库、扣料、发货与质量的间接调用

| 入口或原生写点 | 范围与采用 |
| --- | --- |
| WmsBridgeHook.cs:31,62,93 | 工单投料、订单创建、完成品入库按消息类型进入原有 WMS / MES Owner。原业务单据、去重和桥接事件仍由原 Owner 验收。 |
| MesBridgeHook.cs:27，BackflushService.Owner.cs:69,78 | MES 委托、材料消耗、库存 OUT 随原工单事务执行。多产品发料不构成此次库存移库登记。 |
| ErpBridgeHook.cs:26,138，ErpBridgeHook.ShipmentOwner.cs:20，FinBridgeHook.ShipmentOwner.cs | 出荷/退货回写与财务后继按原出货、原消息及原单据关联。 |
| StockQcService.Owner.cs:26,71，StockQcService.cs:31,71 | 库存行 QC 属性写、按工单批量写与 NG → FAILED。沿用原 QC Owner，DEV-1 的质检文件未纳入本分支差异。 |
| StockMovementService.cs:116,165,351，StockMovementService.Creation.cs:75 | 单行正式库存和流水的创建、扣增、MOVE 两腿均经过原入口。权限、部门映射及 tenant writer 另见 StockMovementService.Inheritance.cs、StockMovementWriteContextV1.cs。 |
| StockDirectMoveV1.cs:92,175,284；既有迁移 20261101023900_StockDirectMoveV1 | 仿真开账一次登记原库位、产品和容量；移库服务对原环境、原绑定及不可变开账逐项核对。数据库原 trigger 封锁已登记键的普通 T_Stock 写。StockProfileRegistryV1 对其他 Owner 的原生写者实行拒绝。 |
| ReplenishPlanningOwnerV1.Execution.cs:94，TransferRootMoveV1.cs:101，StockRmaPostingV1.cs:69 | 实际 REP 终端和 WMS-IN 接收采用本卡的两个组件。REP 的已确认序列化/死锁失败重启整个命令，原不确定提交沿原键恢复。 |


## 已登记的原生写者

| 写入点 | 精确范围及保护 |
| --- | --- |
| 普通 Apply/Move、v1/v2、Owner 继承、QC、桥接和直接 SQL | PostgreSQL `public."T_Stock"` 的 OLD/NEW tenant、warehouse、location、product。原 trigger 覆盖 INSERT、UPDATE、DELETE。模拟开账逐键排除已有库存，登记 writer_bindings 后普通写被拒。其他坐标、租户 schema 和原数量流水仍属各自的既有合同。 |
| REP → Transfer → Stock | 仅已登记 SIMULATED-SOURCE 根及 WMS_TRANSFER 的原 demand/stage；登记同库、同主体、同环境、原 Order/Registration/Dispatch、原设备和 occurrence、根份额、Claim、两地全部指标与本地终端。原子写入点见 StockProfileRegistryV1.cs、StockProfileSourceV1.cs。 |
| PostgreSQL 目录 | T_Stock 的 stock_root_writer、stock_ordinary_authority_v1、cp6_rowversion_v1、warehouse_draft_use 四项必需，均须匹配原函数、实现摘要、有效启用状态和触发范围。安装库存 V2 建账写者后，还须匹配原 AFTER INSERT 的 cp6_stock_creation_note_insert_v2、函数执行身份及 search_path。此后置钩子仅为当前租户原 Stock ID 记账，登记业务坐标已受原 BEFORE 写门约束。24 个租户/环境关系的原约束、唯一索引及规则指纹纳入版本。私有关系上的表级 DML 权限及列级写权限一同核验。未登记的授权、额外触发器或未知实现均拒绝新效果。 |
| WMS-IN 新生来源 | 已有 WMS-IN execution manifest → 原库存 movement / root / pool / slice，仍由同一父 Owner 写入。其他 IN、RMA 等来源的组合计划请求按未登记处理。 |
| 未登记写者 | FUL、DEL、OUT、RSV、RMA、IN、QA、MASTER、PLM、MAT、EXEC、OUTPUT、IMPORT、MANUAL、WORKER、MIGRATION、CUTOVER、REPAIR，以及任意未知名称；请求依赖其写者或本地存储定义不匹配时拒绝 LOCK_PLAN_UNPROVEN。各 Owner 的正式采用见 [剩余出口](DELIVERY.md#剩余出口)。 |


## 返工的旧入口逐项盘点

以远端主线 66f423229d81b0dbbb120e1bf93e76b8f51c9bf7 对照控制器、Owner 和已有 writer 的实际差异。

| 入口 | 旧对象的处理与依据 |
| --- | --- |
| StockController.cs:34 | 另设登记 profile 原键 GET。旧数量、查流水、v1/v2 命令及 close 路由仍从原服务处理。原普通库存不参加模拟开账。 |
| RmaFormalController.cs:35 与 RmaFormalOwnerV1.PhysicalRegister.cs | 已存在的未登记申请命中命令键时走原 actor/application 绑定；错配使用原 Problem 信封和 403 OBJECT_FORBIDDEN。真实缺键保持原 NOT_OBSERVED。仅库存披露使用稳定 404 分支。 |
| ReplenishPlanningController.cs:37、38 | 通用原键入口仍在原路由，未开账的环境保留原 UNKNOWN 和普通对象读门。登记 profile 有按 order 的原键入口，通用 GET 在激活的 Stock 租户/环境按续执行 R1 规则处理缺键。complete 与 stop 仍先以原 Transfer 登记决定使用哪个 Owner 路径。已占键的原件先经普通读门，可读冲突使用主线 HTTP 409 信封。 |
| TransferRootMoveV1.cs:23、80、142、159 | 原调拨登记、批准与派发由原方法处理。本卡的直接库存参加者只用于已登记 Transfer 原请求。所有该参加者的入口均可回溯到 REP 的 Transfer 登记。原根、保留及关停已有测试复验。 |
| StockRmaPostingV1.cs:73、98 与 RmaInboundAdapterV1.cs:187 | 收货按原 movement 分 plan。RETURN 分支沿用旧源字段、原两腿和原回执，原生旧读取仍使用现有收货对象门。只有 RECEIPT 新生根保存收到时来源及空间身份并进入登记读取。 |
