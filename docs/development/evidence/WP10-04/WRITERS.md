# 库存相关写者

[WP10-03 库存写者台账](../WP10-03/WRITERS.md)的原文件、用法和精确登记按同一主线复核。登记池仍以租户、实际位置及维度核前后值、版本和原生流水。来源、额度、Claim 和过账流水由同一库存原生事务管理。

| 写者或调用方 | WP10-04 处理及余项 |
| --- | --- |
| StockMovementService 的 ApplySourceActionWithinOwnerAsync | 只在有来源原件的 Claim/局部 Hold 动作中使用新增提交切点及 Claim 互斥根。复核当前可披露池，原占用释放再核完整执行依据。 |
| StockMovementService 的 PostSourceWithinOwnerAsync | 已登记原生出库、消费取 Claim 与根的共用锁，提交前核完整 Claim 各桶。既有来源预算、用途、质量、流水和恢复门继续执行。 |
| StockMovementService 的 ApplyClaimCorrectionWithinOwnerAsync | 用原移动、原根、原 Claim 和专业决议的准确份额恢复实物和预留。追加有原发料标识的抵销事实，来源额度沿用原已消费事实。 |
| StockController 的旧调整、调拨和查询，StockMovementService 旧事务入口 | 旧 DTO、响应和库存选取继续沿原路径。查看生产可用量使用独立查询入口。已登记库位的旧写入继续受 WP10-03 延迟提交检查约束。 |
| ReturnCorrectionOwnerV1、ReturnCorrectionStockV1、ReturnDispositionOwnersV2、ReturnDispositionOwnerV2、ReturnDispositionStockV2 | 已登记原件使用原腿和根区间的共同过账门，按原回执恢复。真实原因、专业留置和财务结期接续 WP09-09、WP09-12、WP14-06。 |
| CrossDockService、ExpiryService、KittingService、LpnService、MobileService、MobileTaskV1Service、RmaService、SerialInventoryService.Authority | 未登记地址按旧路径。已登记地址上的无来源或无原生流水写入继续在提交点拒绝。WP10-24、WP10-27、WP14-06 和 WP14-09 分别按处置、组拆、退货与迁移范围采用。 |
| IStockMovementService、IMobileService | 接口和委托调用没有独立物理写点，实际写法由相应实现与原生提交点控制。 |
| StockQc、盘点、召回、工程、库位控制专业来源 | 专业 Owner 仍分别保有其原决定。按精确根坐标发放完整切点覆盖，未形成覆盖的生产可用量由 API 返回 UNKNOWN。采用边见 [合同与下游](ADOPTION.md)。 |
