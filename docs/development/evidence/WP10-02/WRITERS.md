# 库存写者与入口台账

按派工基线的库存服务、依赖注入、直接调用、原生写和 HTTP/UI 核对。本次实际采用范围是已登记的直接移库和 WMS-IN 新生根。

| 源码 | 调用或职责 | 写入范围与状态 |
| --- | --- | --- |
| CP6.Core/Services/Mes/BackflushService.cs:121 | ApplyAsync（121） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Mes/BackflushService.Owner.cs:69 | InheritTransactions、ApplyWithinOwnerAsync（69, 78） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Pur/Contracts/WmsIssueServiceAdapter.cs:39 | ApplyAsync（39） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Pur/Contracts/WmsReceiveServiceAdapter.cs:12 | 接口、绑定或委托到原 Owner（12） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/CrossDockService.cs:73 | ApplyAsync（73, 85） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/ExpiryService.cs:66 | ApplyAsync（66） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/IInboundService.cs:27 | 接口、绑定或委托到原 Owner（27） | 接口声明或注释；效果见其调用方。 |
| CP6.Core/Services/Wms/IMobileService.cs:12 | 接口、绑定或委托到原 Owner（12） | 接口声明或注释；效果见其调用方。 |
| CP6.Core/Services/Wms/InboundService.cs:510 | ApplyWithinOwnerAsync、ApplyAsync（510, 511） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/InboundService.Owner.cs:106 | InheritTransactions（106, 141, 172） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/IStockMovementService.cs:21 | ApplyAsync、MoveAsync（21, 27） | 接口声明或注释；效果见其调用方。 |
| CP6.Core/Services/Wms/KittingService.cs:207 | ApplyAsync（207, 226, 248, 267） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/LpnService.cs:293 | MoveAsync、MoveCoreAsync、MoveWithinOwnerAsync（293, 302, 308, 316, 384, 391） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/MobileService.cs:157 | MoveAsync（157） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/MobileTaskV1Service.cs:241 | MoveAsync（241） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/MobileTaskV2Service.cs:250 | ApplyAsync、MoveAsync（250, 382, 810, 1120, 1127, 1190） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/OutboundService.cs:273 | InheritTransactions、ApplyWithinOwnerAsync、ApplyAsync（273, 860, 861） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/OutboundService.Owner.cs:68 | InheritTransactions（68, 99, 122） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/ReturnCorrectionOwnerV1.cs:13 | 接口、绑定或委托到原 Owner（13） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/ReturnCorrectionStockV1.cs:53 | InheritTransactions、ApplyReturnCorrectionWithinOwnerAsync（53, 54） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/ReturnDispositionOwnersV2.cs:7 | 接口、绑定或委托到原 Owner（7） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/ReturnDispositionOwnerV2.cs:13 | 接口、绑定或委托到原 Owner（13） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/ReturnDispositionStockV2.cs:140 | InheritTransactions、ApplyReturnDispositionWithinOwnerAsync（140, 141） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/RmaInboundAdapterV1.cs:12 | 接口、绑定或委托到原 Owner（12） | RMA → WMS-IN → Stock，按原清单分 RECEIPT/RETURN，共用外层原生事务。 |
| CP6.Core/Services/Wms/RmaService.cs:138 | ApplyAsync（138, 202, 211, 226） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/SerialInventoryService.Authority.cs:53 | ApplyAsync、InheritTransactions、ApplyWithinOwnerAsync、MoveAsync、MoveWithinOwnerAsync（53, 59, 60, 67, 73） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/SerialInventoryService.cs:16 | 接口、绑定或委托到原 Owner（16） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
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
| CP6.Core/Services/Wms/StockTakeService.cs:277 | ApplyAsync（277） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/StockTakeService.Owner.cs:124 | InheritTransactions（124） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.cs:20 | 接口、绑定或委托到原 Owner（20） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.Stages.cs:124 | InheritTransactions、ApplyTransferWithinOwnerAsync（124, 125） | 旧业务 Owner，按原租户/库存键、原事务及准入约束进入。全域组合登记待证。 |
| CP6.WebApi/Controllers/Wms/StockController.cs:44 | ApplyCreationCommand、ApplyCommandAsync、MoveCreationCommand、MoveCommandAsync、ApplyAsync、MoveAsync（44, 46, 51, 53, 62, 69, 158, 181） | 原库存、流水、创建上下文、v1/v2 及旧数量命令，逐路由见下。 |
| CP6.WebApi/Program.cs:548 | 接口、绑定或委托到原 Owner（548） | DI 映射和已登记服务。 |

## HTTP、页面和间接写者

| 键或路径 | 用途与边界 |
| --- | --- |
| GET /api/wms/stock/creation-context/{operation} · CP6.WebApi/Controllers/Wms/StockController.cs:39 | 当前普通读或读取原操作，沿用所属合同。 |
| POST /api/wms/stock/commands/v2/apply · CP6.WebApi/Controllers/Wms/StockController.cs:43 | 原数量写入口，沿用所属合同。 |
| POST /api/wms/stock/commands/v2/move · CP6.WebApi/Controllers/Wms/StockController.cs:50 | 原数量写入口，沿用所属合同。 |
| POST /api/wms/stock/commands/v1/apply · CP6.WebApi/Controllers/Wms/StockController.cs:59 | 原数量写入口，沿用所属合同。 |
| POST /api/wms/stock/commands/v1/move · CP6.WebApi/Controllers/Wms/StockController.cs:66 | 原数量写入口，沿用所属合同。 |
| GET /api/wms/stock/operations/v1/scope · CP6.WebApi/Controllers/Wms/StockController.cs:73 | 当前普通读或读取原操作，沿用所属合同。 |
| GET /api/wms/stock/operations/v1/{operation:guid} · CP6.WebApi/Controllers/Wms/StockController.cs:77 | 当前普通读或读取原操作，沿用所属合同。 |
| POST /api/wms/stock/operations/v1/{operation:guid}/close · CP6.WebApi/Controllers/Wms/StockController.cs:81 | 封闭原键，沿用所属合同。 |
| GET /api/wms/stock · CP6.WebApi/Controllers/Wms/StockController.cs:87 | 当前普通读或读取原操作，沿用所属合同。 |
| GET /api/wms/stock/{stockId:guid}/history · CP6.WebApi/Controllers/Wms/StockController.cs:127 | 当前普通读或读取原操作，沿用所属合同。 |
| POST /api/wms/stock/apply · CP6.WebApi/Controllers/Wms/StockController.cs:149 | 原数量写入口，沿用所属合同。 |
| POST /api/wms/stock/move · CP6.WebApi/Controllers/Wms/StockController.cs:172 | 原数量写入口，沿用所属合同。 |
| GET /api/wms/stock/transactions · CP6.WebApi/Controllers/Wms/StockController.cs:195 | 当前普通读或读取原操作，沿用所属合同。 |
| cp6.web/src/views/wms/StockQueryView.vue:205 · search | 分页库存读取。 |
| cp6.web/src/views/wms/StockQueryView.vue:218 · history | 准确行历史。 |
| cp6.web/src/views/wms/StockQueryView.vue:244 · setQcStatus | 将当前对象交给 QC Owner。 |
| CP6.Core/Services/Wms/StockMovementService.Creation.cs:75 · EF（75） | 直接新增或修改既有库存/流水，按原 Owner 事务处理。 |
| CP6.Core/Services/Wms/StockMovementService.cs:116 · EF（116, 165） | 直接新增或修改既有库存/流水，按原 Owner 事务处理。 |

Stock 的 POSTING、CLAIM_CREATE/BACKING/ALLOCATE/PICK/RELEASE/REBIND、HOLD_PLACE/RELEASE、CORRECTION_APPLY、RECONCILIATION_APPLY、SOURCE_APPLICATION，以及 RMA、IN、RSV、OUT、DEL、MES、QA、MASTER、导入、worker、维修、迁移和切换的清单见事务与恢复规范 §1.2。全域的 databaseBinding、实际主体、原谓词、局部边与 writer-generation 缺失，须由 WP02 补充交付。

## 入库、扣料、发货与质量的间接调用

| 入口或原生写点 | 范围与采用 |
| --- | --- |
| WmsBridgeHook.cs:31,62,93 | 工单投料、订单创建、完成品入库按消息类型进入原有 WMS / MES Owner。原业务单据、去重和桥接事件仍由原 Owner 验收。 |
| MesBridgeHook.cs:27，BackflushService.Owner.cs:69,78 | MES 委托、材料消耗、库存 OUT 随原工单事务执行。多产品发料不构成此次库存移库登记。 |
| ErpBridgeHook.cs:26,138，ErpBridgeHook.ShipmentOwner.cs:20，FinBridgeHook.ShipmentOwner.cs | 出荷/退货回写与财务后继按原出货、原消息及原单据关联。 |
| StockQcService.Owner.cs:26,71，StockQcService.cs:31,71 | 库存行 QC 属性写、按工单批量写与 NG → FAILED。沿用原 QC Owner，DEV-1 的质检文件未纳入本分支差异。 |
| StockMovementService.cs:116,165,351，StockMovementService.Creation.cs:75 | 单行正式库存和流水的创建、扣增、MOVE 两腿均经过原入口。权限、部门映射及 tenant writer 另见 StockMovementService.Inheritance.cs、StockMovementWriteContextV1.cs。 |
| StockDirectMoveV1.cs:92,175,284；既有迁移 20261101023900_StockDirectMoveV1 | 仿真开账一次登记原库位、产品和容量；移库服务对原环境、原绑定及不可变开账逐项核对。数据库原 trigger 封锁已登记键的普通 T_Stock 写。还需 WP02 证明父域和其它写者的完整登记。 |
| ReplenishPlanningOwnerV1.Execution.cs:94，TransferRootMoveV1.cs:101，StockRmaPostingV1.cs:69 | 实际 REP 终端和 WMS-IN 接收采用本卡的两个组件。REP 的已确认序列化/死锁失败重启整个命令，原不确定提交沿原键恢复。 |
