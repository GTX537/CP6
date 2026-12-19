# WP08-05 写入与采用范围

范围由可信租户、建单原根、快照及摘要、MBOM 发生、实际消耗工序、材料行、义务、来源份额和用途共同确定。存量空材料快照既不迁移也不补算，材料页不以空数组表示零责任。

|入口|取得或写入的原件|约束|
|---|---|---|
|WorkOrderController 的 execution-intents/intake 与 CP22 的 ReceiveCp22Async|WorkOrderService.IntakeSnapshot.cs 从 WP05-12 冻结基线取 WP05-10 输出关系、实际 MBOM、规格及逐工序输入，按 WP05-39 原解析固定替代。WorkOrderService.Materials.cs 核对计划参加者、逐位置分配及来源份额。|请求不能附带材料计划覆盖服务器原件。没有适用材料时仍走原建单。存在适用材料但没有同事务计划提供者或发生映射不全时阻止新建单。|
|WorkOrderService.Intake.cs 的 WriteIntake|原根、头、快照、来源预算、原意图回绑、建单回执与新义务一起提交。快照本身保存 WO 分配的行号与义务号及完整原资料。|旧快照缺少新增成员时保持原字节，既有读取、原键和缺失隐藏策略不放宽。|
|MaterialLedgerV1.Create、Apply|wo_lines、transitions、portions、applications 和 Main Owner 日志。transitions 是不可变的 WO 本地发件箱，applications 是 MAT 收件及应用回执。|本地交接在原事务内完成，按版本和准确原文去重。冲突留 conflicts，原承接不覆盖。无第二套库存账。下达通知 PENDING 不视作承接。|
|工单材料责任、原生 RemainingBasis、Planning 读端口|MaterialObligationOwnerV1 先核普通工单读权，再核材料、服务、用途、指定范围、来源及 Stock。StockOperationsService.Materials.cs 仅由库存侧按同一 pg_snapshot 取已提交的原用途、Claim 及库存腿。|按需新增只读 Stock 切点、MAT 捕获和审计。原键只读冻结结果并重核当前披露。无消费、领退、采购、成本或数量通知副作用。|
|交接、重发和历史|WorkOrderReleaseOwnerV1.Materials.cs 读取原下达与暂停标识并计入向量。原切点与新事实分别留存。|来源不完整、未决相交、滞后目录及矛盾投影不能提供正式量。后继、新用途和关闭需各 Owner 另验。|

## 旧入口

- WorkOrderService.cs:231–248、288–325、454–512 的旧 WorkOrderMaterial 和 WoStep3MaterialConfirm.vue 的材料编码与两位数草稿没有准确原件。未改旧写入或请求 DTO。它们不登记新责任。
- WorkOrderService.Owner.cs:71–94 的 Issue 与 WmsBridgeHook.cs:31–59 负责旧下达和出库衔接，不能作消耗证明。既有 WP08-04b 下达控制继续生效。
- BackflushService.Owner.cs:16–42、45–91，ProductionResultService.Owner.cs:78 以及 ProductionResultService.FinanceRecovery.cs:20–31 是 PostgreSQL 旧反冲与恢复写者。按当前主数据和完工量生成的 OUT、ActualQty 不进入新义务原件。BackflushService.cs:45–169 为非 PostgreSQL 旧路径。新数量写者启用前，WP08-06 须完成旧入口、反冲和新范围共同单写切换。
- PrGenerationService.cs:67–103 的旧差额建议保持原逻辑，禁止据此登记新责任或残量。追加料、采购及重领由 WP08-13 接续。
- WP10-05 的原 CaptureStockSourceWithinOwnerAsync、StockSourcePageV1、StockClaimBalanceV1 和专业用途限制扩展点保持原合同。只有通过实际用途授权，且绑定 Demand、技术、有效范围、工厂、物料和可证单位的当前切点才能成为本卡正式输入。未将专业模拟实现注册到生产。
