# WP11-36 执行方自查

路径按仓根定位。Owner 文件位于 `CP6.Core/Services/Fin/InventoryValuation/`。界面在 `cp6.web/src/views/fin/`。用例代号及隔离证据见 [DELIVERY.md](DELIVERY.md) 的证据索引。原始失败均保留在本轮证据目录。

|项|证据或不适用依据|
|---|---|
|A1|InventoryValuationOwnerV1.cs:49–94 的统一事务和普通读门，Measure.cs:134–180 的账套与 GR 披露。F 比较不存在、跨范围、错账套、撤权与原件拒绝的状态及序列化正文。没有作网络耗时测量。|
|A2|Measure.cs:134–166 先取得可读账套，再按租户、环境、本人、账套及已提交命令读取。F 对缺失的原键、已撤权的原键和错误范围返回同体 404。|
|A3|Measure.cs:160–176 逐根调用采购历史和 IN 的真实原件读门。F 切断来源披露、撤销 inventory-read，R 重读已撤销的原实收。|
|A4|不适用。InventoryValuationControllerV1.cs:10–39 保留 Authorize 和 OrderOwnerResult，未加反射豁免或更改权限基线。|
|B1|StockFinBridge.cs:38–76 未改。B 回归正式 STOCK-POSTING 防旧桥暂估和未登记采购旧路径。|
|B2|不适用。未改旧 HTTP DTO 或请求绑定。新增的成本证据只由受信任输入表提供，无旧 DTO 新字段。未重放主线旧请求。|
|B3|不适用。旧桥未改。C02 扩展来自 WP11-36 的移动平均、批准暂估和合法零范围，详见交付报告。|
|C1|InventoryMeasureContractV1.cs:119 起，SameReference 固定 Owner、版本、摘要，UUID 按值比较。InventoryCalculationV1.cs:85–96 按 Guid 建指定层集合。V 复用 inventoryReceiptRecovery.ts 的 uuid 和 sameRef。|
|C2|InventoryWireV1.cs:61 起的 Uuid 沿用原小写 D 形。路由和账套按 Guid 解析。F、I 以实际准备命令提交，未改既有输入语法。|
|C3|InventoryMeasurePoliciesPostgreSqlTests.cs:54 的大写层引用，InventoryMeasurementPanel.spec.ts:41、153 的大写业务号均能匹配。|
|D1|20261220104600_InventoryMeasurementV1.cs:90 起。先清除默认直接授权，再以 effects、layers 和 commands 的直接 grantee 交集授予业务读取和写入。D 覆盖登录成员和组。|
|D2|同迁移 108 行起。仅有 ledgers 读权的模拟角色没有直接原件权限。业务写角色不能签发 measure_inputs，D 实际断言 PostgreSQL 42501。|
|D3|InventoryValuationMigrationPostgreSqlTests.cs:61–99 检查 PUBLIC、纯成员、主数据角色的直接权限为零，组成员能读结果并写池头，撤组后失权。|
|D4|同文件 41–63 行逐份比对旧操作摘要、观察和当前头关联，迁移仅前滚。没有在真实库迁移。|
|E1|inventoryMeasurementRecovery.ts:82–98 同步保存完整准备和身份。V 在途卸载、换身份后重挂。|
|E2|InventoryMeasurementPanel.vue:167–213，只有 TECHNICAL_RETRY 确认回滚开放同键同体重试，未知时只查原命令。组件第 75、106 行。|
|E3|同组件 107–117、128–165、196–240 行检查序号、身份、代次、账套、原键和业务号。组件测试第 92、125 行覆盖迟到成功和失败。|
|E4|同组件 112–127 的 reset/invalidate 统一作废准备，入口详见交付报告。组件测试第 106 行分别点选改号、改账套、放弃和重试。|
|E5|同组件 75–99、167–195 按服务错误码显示本地化原因。预提交门拒绝可重核，冲突查原件。组件测试第 141 行。|
|E6|inventoryMeasurementRecovery.ts:7–81 与 inventoryReceiptRecovery.ts:7–29。引用逐字段、金额原文、有效整数和空池显式空值，拒绝单侧与双侧缺失。组件测试第 59 行。|
|F1|InventoryValuationOwnerV1.cs:49–94 外层唯一提交，Measure.cs:82–121、Pool.cs:57 起和 MainOwnerOperationJournalV1.Store 只写入同一连接。F 在出站前注入回滚，效果、消耗和出站均为零且池版本不动。|
|F2|InventoryMeasureOwnerPostgreSqlTests.cs:56–125。F 注入 40001，整笔重试，真实 COMMIT 后丢回包，另一连接按原键读取并核回执。|
|F3|F 在两个消耗行之后注入异常。I 缺份额、重复及第二次重叠均拒绝。X 缺层不产生部分结果。|
|G1|[剩余出口](DELIVERY.md#模拟范围与剩余出口)列全 task-definitions.json 反向直接依赖 WP11-37、38、40、43 和 WP14-06、08、09。|
|G2|InventoryValuationOwnerV1.MeasureSources.cs:36–95 复用已交付 GR、IN、Stock 与 C02。F、S、I、Z 经正式入口计量并由 Vue 消费，不假定后续 C04 或 GL 已完成。|
|H1|A 的 WP1136_Average_committed_cut_concurrent_pool_and_last_share，InventoryMeasureOwnerPostgreSqlTests.cs:172 起。同事务、保存点、另一连接及旧快照均不采纳后提交的专业输入。R 的 WP1135_Cut_rejects_late_approval_and_rechecks_current_before_effect 覆盖原收货输入。|
|H2|F 的 WP1136_Fifo_two_layer_rollback_final_gate_unknown_and_original，第 85 行起。缺命令、错站点、错账套和已撤权匹配。读门先于冲突和原件返回。|
|H3|InventoryValuationRecoveryPostgreSqlTests.cs:355 的 WP1135_Receipt_and_finance_share_purchase_locks_in_both_orders_and_restore_savepoint，原锁登记双序计数与保存点重取实测。计量外层每次只对一个池调用一次 HoldPool，没有新嵌套提交入口。|
|H4|无 HTTP 强标签。等价版本向量由原准备绑定。F 改引用 Owner、跨范围和错账套均拒绝。I 错层版本和 X 跨层汇率引用均拒绝。|
|H5|不适用跨 Owner 版本链。本卡维护本域专业快照和已有 C01/C02 事实，不发布跨 Owner 链页。I 后版撤回使旧准备失效，F 历史查询保留原件。|
|H6|X 的 WP1136_Prefix_future_shortage_and_duplicate_catalogue 对重复层和不完整余额返回 INV_GATE_BALANCE_UNKNOWN，拒绝推测或补零。A、I 核转移前后数量和值。U 的三次 1/3 原为 0.99，red-carry 失败后 owner-final 合计 1.00。|
|H7|不适用。此卡为 CODE，未改变设计卡或台账。|

## 附加自查

|项|证据|
|---|---|
|1 保存点与暂存原件|MeasureSources.cs:13–20、Measure.cs:134–157 过滤本事务写入。A 第 172 行起覆盖保存点未释放、已释放未提交、保存点回滚、外层回滚。历史入口拒绝嵌套事务，先核有 writer_xid 的结果，再用 ReadCommitted 交叉核查。F 验证外层回滚查无决定和提交后新连接可查。没有以内存开关判定已提交。|
|2 跨 Owner 引用|InventoryMethodCasesTests.cs:69、100、126，V 第 59 行。分别覆盖引用缺失、空标识、null、错 Owner、错版本和摘要。交付报告列出缺字段处理。|
|3 同根重复加锁|H3 所列用例先财务后采购得到 (1,2,1,1)，回滚到保存点后反序累计为 (2,4,2,2)。|
|4 刷新时请求在途|V 第 75、153 行。在途卸载后同身份重挂，未再写入，按原命令核回执和两个表。浏览器单次回放记录一次 POST 写、一次原键查询 200，后续选择器失败单列，不计整例通过。|
|5 临时拒绝与终态|V 第 106、141 行，明确回滚可同体重试。409 门失效可以重核，异体保留原命令。F、I 分别验证异体和版本变化不留下第二个价值效果。|
