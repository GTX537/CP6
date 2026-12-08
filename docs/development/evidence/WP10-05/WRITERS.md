# WP10-05 读写入口与历史写者

| 入口 | 原件、动作与适用范围 |
| --- | --- |
| `POST /api/wms/stock/v1/history-snapshots` | 库存普通查询动作与当前可读 Pool 门。仅将原请求、切点、准确向量和分页原件写入 `source_cuts`，幂等键等于该切点的标准 UUID。由原 Owner 事务一次提交。 |
| `GET /api/wms/stock/v1/history-snapshots/{cutId}/pools/{poolId}` | 当前普通库存查询并重核原范围、原移动、字段和专业披露。游标只在原 cut 内有效。 |
| `GET /api/wms/stock/v1/history-snapshots/{cutId}/pools/{poolId}/export` | 导出该次快照的逐池账本，复用同一披露再核。写者权限、库存数量与原件不会因导出改变。 |
| `IStockSourceCutReaderV1` | Main 的库存提供者接口。当前和已捕获历史以同一原生向量读取。独立专业消费方依自己的权限与业务合同进一步采用。 |
| `StockOperationsService.AvailabilityAsync` | WP10-04 单池生产可用量。还是同一读取门、原 DTO 与原精确计算。 |
| `StockOperationsService.SearchAsync`、`HistoryAsync`、`TransactionsAsync` | 旧兼容查询、页码和原响应。有无原生捕获均走各自旧入口。 |
| `StockMovementService` 与现行写者 | 旧过账、盘点和移库由原适用路由与原数量 Owner 执行。准确登记范围、专用事务、专业来源与旧保留语义见 [WP10-04 写者台账](../WP10-04/WRITERS.md)。读取切点既不采用旧投影为真实全量，也不推进 PrimaryWriter。 |
| 租户分流库存读库 | 当前只具备旧兼容投影，正式切点仍需 WP14-09 接续真实原生账和身份。 |
