# 原库存写者逐项接续

第一列给出 WP10-02 在派工基线的定位。数量表的提交检查使用租户、库存 ID 或实际仓库/库位/产品/批次，核对行版本、前后数量、流水和 Owner 原结果。数据库拒绝会回滚外层事务。

| WP10-02 入口 | 对应的登记范围与处理 | 后续业务采用 |
| --- | --- | --- |
| CP6.Core/Services/Mes/BackflushService.cs:121（原清单 7） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP08-06、WP14-05 |
| CP6.Core/Services/Mes/BackflushService.Owner.cs:69（原清单 8） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP08-06、WP14-05 |
| CP6.Core/Services/Pur/Contracts/WmsIssueServiceAdapter.cs:39（原清单 9） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP14-04 |
| CP6.Core/Services/Pur/Contracts/WmsReceiveServiceAdapter.cs:12（原清单 10） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP14-04 |
| CP6.Core/Services/Wms/CrossDockService.cs:73（原清单 11） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/ExpiryService.cs:66（原清单 12） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/IInboundService.cs:27（原清单 13） | 接口或委托没有独立数量写点。实际库存写经过同表对应实现与原生数量门。 | WP10-13、WP14-04 |
| CP6.Core/Services/Wms/IMobileService.cs:12（原清单 14） | 接口或委托没有独立数量写点。实际库存写经过同表对应实现与原生数量门。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/InboundService.cs:510（原清单 15） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-13、WP14-04 |
| CP6.Core/Services/Wms/InboundService.Owner.cs:106（原清单 16） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-13、WP14-04 |
| CP6.Core/Services/Wms/IStockMovementService.cs:21（原清单 17） | 接口或委托没有独立数量写点。实际库存写经过同表对应实现与原生数量门。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/KittingService.cs:207（原清单 18） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/LpnService.cs:293（原清单 19） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/MobileService.cs:157（原清单 20） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/MobileTaskV1Service.cs:241（原清单 21） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/MobileTaskV2Service.cs:250（原清单 22） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/OutboundService.cs:273（原清单 23） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-19、WP14-08 |
| CP6.Core/Services/Wms/OutboundService.Owner.cs:68（原清单 24） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-19、WP14-08 |
| CP6.Core/Services/Wms/ReturnCorrectionOwnerV1.cs:13（原清单 25） | 由原收货计划判定登记。处置或冲正取得同一来源门，记录对应流水与根份额。 | WP10-04、WP14-06 |
| CP6.Core/Services/Wms/ReturnCorrectionStockV1.cs:53（原清单 26） | 由原收货计划判定登记。处置或冲正取得同一来源门，记录对应流水与根份额。 | WP10-04、WP14-06 |
| CP6.Core/Services/Wms/ReturnDispositionOwnersV2.cs:7（原清单 27） | 由原收货计划判定登记。处置或冲正取得同一来源门，记录对应流水与根份额。 | WP10-04、WP14-06 |
| CP6.Core/Services/Wms/ReturnDispositionOwnerV2.cs:13（原清单 28） | 由原收货计划判定登记。处置或冲正取得同一来源门，记录对应流水与根份额。 | WP10-04、WP14-06 |
| CP6.Core/Services/Wms/ReturnDispositionStockV2.cs:140（原清单 29） | 由原收货计划判定登记。处置或冲正取得同一来源门，记录对应流水与根份额。 | WP10-04、WP14-06 |
| CP6.Core/Services/Wms/RmaInboundAdapterV1.cs:12（原清单 30） | 新来源实收与明确登记的原根退回使用来源叶、真实收货流水及库存账组。既有原件按其原适配器读取。 | WP10-13、WP14-06 |
| CP6.Core/Services/Wms/RmaService.cs:138（原清单 31） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/SerialInventoryService.Authority.cs:53（原清单 32） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/SerialInventoryService.cs:16（原清单 33） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/StockMovementService.Creation.cs:24（原清单 34） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/StockMovementService.cs:199（原清单 35） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/StockMovementService.Inheritance.cs:9（原清单 36） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/StockMovementService.MoveMetadata.cs:7（原清单 37） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/StockMovementService.OriginalOperations.cs:17（原清单 38） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/StockMovementService.Owner.cs:13（原清单 39） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/StockMovementService.ReturnCorrection.cs:9（原清单 40） | 由原收货计划判定登记。处置或冲正取得同一来源门，记录对应流水与根份额。 | WP10-04、WP14-06 |
| CP6.Core/Services/Wms/StockMovementService.ReturnDisposition.cs:11（原清单 41） | 由原收货计划判定登记。处置或冲正取得同一来源门，记录对应流水与根份额。 | WP10-04、WP14-06 |
| CP6.Core/Services/Wms/StockMovementService.Transfer.cs:11（原清单 42） | 已登记的调拨及补货直接移库使用原 canonical、来源根与两端库位。其他调拨事实由调拨 Owner 提供。 | WP10-10 |
| CP6.Core/Services/Wms/StockRmaPostingV1.cs:78（原清单 43） | 新来源实收与明确登记的原根退回使用来源叶、真实收货流水及库存账组。既有原件按其原适配器读取。 | WP10-13、WP14-06 |
| CP6.Core/Services/Wms/StockTakeService.cs:277（原清单 44） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/StockTakeService.Owner.cs:124（原清单 45） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.cs:20（原清单 46） | 已登记的调拨及补货直接移库使用原 canonical、来源根与两端库位。其他调拨事实由调拨 Owner 提供。 | WP10-10 |
| CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.Stages.cs:124（原清单 47） | 已登记的调拨及补货直接移库使用原 canonical、来源根与两端库位。其他调拨事实由调拨 Owner 提供。 | WP10-10 |
| CP6.WebApi/Controllers/Wms/StockController.cs:44（原清单 48） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.WebApi/Program.cs:548（原清单 49） | 接口或委托没有独立数量写点。实际库存写经过同表对应实现与原生数量门。 | WP10-04、WP14-09 |
| GET /api/wms/stock/profile/v1/orders/{orderId:guid}/operations/{operation:guid} · CP6.WebApi/Controllers/Wms/StockController.cs:34（原清单 55） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| GET /api/wms/stock/creation-context/{operation} · CP6.WebApi/Controllers/Wms/StockController.cs:44（原清单 56） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| POST /api/wms/stock/commands/v2/apply · CP6.WebApi/Controllers/Wms/StockController.cs:48（原清单 57） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| POST /api/wms/stock/commands/v2/move · CP6.WebApi/Controllers/Wms/StockController.cs:55（原清单 58） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| POST /api/wms/stock/commands/v1/apply · CP6.WebApi/Controllers/Wms/StockController.cs:64（原清单 59） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| POST /api/wms/stock/commands/v1/move · CP6.WebApi/Controllers/Wms/StockController.cs:71（原清单 60） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| GET /api/wms/stock/operations/v1/scope · CP6.WebApi/Controllers/Wms/StockController.cs:78（原清单 61） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| GET /api/wms/stock/operations/v1/{operation:guid} · CP6.WebApi/Controllers/Wms/StockController.cs:82（原清单 62） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| POST /api/wms/stock/operations/v1/{operation:guid}/close · CP6.WebApi/Controllers/Wms/StockController.cs:86（原清单 63） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| GET /api/wms/stock · CP6.WebApi/Controllers/Wms/StockController.cs:92（原清单 64） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| GET /api/wms/stock/{stockId:guid}/history · CP6.WebApi/Controllers/Wms/StockController.cs:132（原清单 65） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| POST /api/wms/stock/apply · CP6.WebApi/Controllers/Wms/StockController.cs:154（原清单 66） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| POST /api/wms/stock/move · CP6.WebApi/Controllers/Wms/StockController.cs:177（原清单 67） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| GET /api/wms/stock/transactions · CP6.WebApi/Controllers/Wms/StockController.cs:200（原清单 68） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| cp6.web/src/views/wms/StockQueryView.vue:205 · search（原清单 69） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| cp6.web/src/views/wms/StockQueryView.vue:218 · history（原清单 70） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| cp6.web/src/views/wms/StockQueryView.vue:244 · setQcStatus（原清单 71） | 普通读取、流水和原操作沿用当前对象范围。页面的质量操作交给质检 Owner。 | WP10-04 → WP10-05 |
| CP6.Core/Services/Wms/StockMovementService.Creation.cs:75 · EF（75）（原清单 72） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| CP6.Core/Services/Wms/StockMovementService.cs:116 · EF（116, 165）（原清单 73） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| WmsBridgeHook.cs:31,62,93（原清单 81） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP08-06、WP14-05 |
| MesBridgeHook.cs:27，BackflushService.Owner.cs:69,78（原清单 82） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP08-06、WP14-05 |
| ErpBridgeHook.cs:26,138，ErpBridgeHook.ShipmentOwner.cs:20，FinBridgeHook.ShipmentOwner.cs（原清单 83） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP11-35、WP14-06 |
| StockQcService.Owner.cs:26,71，StockQcService.cs:31,71（原清单 84） | 质量状态由原授权 Owner 写入；数量 DML 命中登记池须通过来源门。质检到实收使用本卡 F01/F02 参加者。 | WP09-06、WP10-04 |
| StockMovementService.cs:116,165,351，StockMovementService.Creation.cs:75（原清单 85） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| StockDirectMoveV1.cs:92,175,284；既有迁移 20261101023900_StockDirectMoveV1（原清单 86） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| ReplenishPlanningOwnerV1.Execution.cs:94，TransferRootMoveV1.cs:101，StockRmaPostingV1.cs:69（原清单 87） | 新来源实收与明确登记的原根退回使用来源叶、真实收货流水及库存账组。既有原件按其原适配器读取。 | WP10-13、WP14-06 |
| 普通 Apply/Move、v1/v2、Owner 继承、QC、桥接和直接 SQL（原清单 94） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| REP → Transfer → Stock（原清单 95） | 已登记的调拨及补货直接移库使用原 canonical、来源根与两端库位。其他调拨事实由调拨 Owner 提供。 | WP10-10 |
| PostgreSQL 目录（原清单 96） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| WMS-IN 新生来源（原清单 97） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| 未登记写者（原清单 98） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| StockController.cs:34（原清单 107） | 未登记库存按原事务处理。缺少来源和逐笔流水的库存变更，在已登记池上被提交检查拒绝。业务单据、消息与专业授权仍由发起 Owner 验收。 | WP10-04、WP14-09 |
| RmaFormalController.cs:35 与 RmaFormalOwnerV1.PhysicalRegister.cs（原清单 108） | 新来源实收与明确登记的原根退回使用来源叶、真实收货流水及库存账组。既有原件按其原适配器读取。 | WP10-13、WP14-06 |
| ReplenishPlanningController.cs:37、38（原清单 109） | 已登记的调拨及补货直接移库使用原 canonical、来源根与两端库位。其他调拨事实由调拨 Owner 提供。 | WP10-10 |
| TransferRootMoveV1.cs:23、80、142、159（原清单 110） | 已登记的调拨及补货直接移库使用原 canonical、来源根与两端库位。其他调拨事实由调拨 Owner 提供。 | WP10-10 |
| StockRmaPostingV1.cs:73、98 与 RmaInboundAdapterV1.cs:187（原清单 111） | 新来源实收与明确登记的原根退回使用来源叶、真实收货流水及库存账组。既有原件按其原适配器读取。 | WP10-13、WP14-06 |

MANUAL、IMPORT、JOB、LEGACY、MIGRATION、CUTOVER、REPAIR 和未识别写者的名称均不授予登记池写权。数量来源实现 IStockQuantitySourceV1，提供实际意图的普通读、清单、来源授权和最终复核。统一由 StockMovementService.PostSourceWithinOwnerAsync 处理。

FUL、DEL、OUT 各自保留来源头、epoch、许可与原局部次序，由 WP10-19、WP14-08 采用。采购和制造桥的原收货、原工单额度分别由 WP14-04、WP08-06 / WP14-05 采用。生产角色、历史脚本及实际环境的切换由 WP14-09 验证。

## 前置卡暂挂的来源和渠道

| 来源或渠道 | 本卡覆盖的范围 | 剩余出口 |
| --- | --- | --- |
| FUL | 提供库存来源、逐叶额度和真实回执。原专业 Owner 未登记的写者在命中数量池时被拒绝。 | WP14-08，原履约目录 F−1 与源 head。 |
| DEL | 提供库存来源、逐叶额度和真实回执。原专业 Owner 未登记的写者在命中数量池时被拒绝。 | WP14-08，原 F0 movement epoch 及 K1→S2→S3→E4→D5→L6→O7。 |
| OUT | 提供库存来源、逐叶额度和真实回执。原专业 Owner 未登记的写者在命中数量池时被拒绝。 | WP14-08，原出库 permit、更正及迟到写。 |
| RSV | 八类 Claim / Hold 动作的合法来源、根坐标、占用与释放，以及原生 RSV / UNRSV 流水。 | WP10-03 → WP10-04 → WP10-07，原 reservation/claim 与容量去重。 |
| RMA | 原实收计划显式登记，采用完整 WMS-IN、原发运、原 QA 使用及数量回执。 | WP14-06，真实授权、E/A/P、H30 和所有历史写者。 |
| IN 的其余 source adapter | 原实收计划显式登记，采用完整 WMS-IN、原发运、原 QA 使用及数量回执。 | WP14-04、WP14-06，正式收货、返还与原 manifest。 |
| QA | 实收的质量事实与真实库存流水逐份核对，在同一事务记录 F01/F02。 | WP10-03 → WP10-04、WP14-04，当前质量准入、控制和原放行。 |
| MASTER | 原生仓、库位、容量和受控来源的站点映射参与数量准入。 | WP10-03、WP14-07，真实 Site/仓/库位与所有目录写者。 |
| PLM | 提供库存来源、逐叶额度和真实回执。原专业 Owner 未登记的写者在命中数量池时被拒绝。 | WP14-07，收到时技术版本与工程变更。 |
| MAT | 提供库存来源、逐叶额度和真实回执。原专业 Owner 未登记的写者在命中数量池时被拒绝。 | WP14-05，材料原消耗与退料。 |
| EXEC | 提供库存来源、逐叶额度和真实回执。原专业 Owner 未登记的写者在命中数量池时被拒绝。 | WP14-05，正式制造执行的原自然键。 |
| OUTPUT | 提供库存来源、逐叶额度和真实回执。原专业 Owner 未登记的写者在命中数量池时被拒绝。 | WP14-05，报工来源及 E→source→Stock fine 顺序。 |
| IMPORT | 命中已登记的原生数量坐标即核对原 Owner 和实际流水。仅凭渠道名无法绕过数量门。 | WP14-09，导入/回填的角色和原件核对。 |
| MANUAL | 命中已登记的原生数量坐标即核对原 Owner 和实际流水。仅凭渠道名无法绕过数量门。 | WP10-03、WP14-09，正式人工数量变更与生产角色。 |
| WORKER | 命中已登记的原生数量坐标即核对原 Owner 和实际流水。仅凭渠道名无法绕过数量门。 | WP14-08、WP14-09，迟到 worker 及实际运行身份。 |
| MIGRATION | 命中已登记的原生数量坐标即核对原 Owner 和实际流水。仅凭渠道名无法绕过数量门。 | WP14-09，真实迁移窗口的 ACL、历史摘要和版本。 |
| CUTOVER | 命中已登记的原生数量坐标即核对原 Owner 和实际流水。仅凭渠道名无法绕过数量门。 | WP14-09，实际切换、旧程序集与回退验证。 |
| REPAIR | 命中已登记的原生数量坐标即核对原 Owner 和实际流水。仅凭渠道名无法绕过数量门。 | WP14-09，维修工具和实际写身份。 |
| 未知名称、未登记原生写者或未来跨库来源 | 命中已登记的原生数量坐标即核对原 Owner 和实际流水。仅凭渠道名无法绕过数量门。 | 待立补充卡（相关 Owner 全写者登记），由总控分派后再启用。 |
| 通用平台版执行器 | 命中已登记的原生数量坐标即核对原 Owner 和实际流水。仅凭渠道名无法绕过数量门。 | 待立补充卡（WP02 组合资源计划平台执行器），平台采用按原合同对照本卡原件。 |
