# WP10-14 交付自查

隔离 PostgreSQL 探针位于 [PurchaseActualReceiptPostgreSqlTests.cs](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs)，页面恢复探针位于 [InboundPurchaseReceiptPanel.spec.ts](../../../../cp6.web/src/views/wms/InboundPurchaseReceiptPanel.spec.ts)。既有合同断言沿用 WP07-06、WP10-13。测试原件、计数和哈希见 [交付报告](DELIVERY.md)。

| 项 | 核对与证据 |
| --- | --- |
| A1 | 实收后收窄专业依据披露。撤权、随机根和不存在的许可查询比较 MVC 序列化形状。解除限制后读回原收货号。另核 GR 的跨租户专业原件。见 [实收探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L285) 和 [GR 跨租户探针](../../../../CP6.Tests/Erp/GoodsReceiptProviderInboundPostgreSqlTests.cs#L77)。 |
| A2 | `ReadPurchaseOriginal` 从采购根定位，再经收货当前读取及原 Stock 结果门。许可不符、无原根以及不可披露的结果使用统一隐藏回包。 |
| A3 | 现行读门复用 `ReadOriginal`、`RequireRead`、`CanReadRequestAsync`、Stock 原结果及专业原件的普通披露。实收入口不采用页面声明的身份和权限。 |
| A4 | 权限反射逐个登记新增动词及准确路由模板。既有豁免保持原登记，适用权限反射与种子验证见 DELIVERY。 |
| B1 | 旧 IN、生产、临时收货、原采购适配入口和 DTO 沿用原路径。实际新 GR 收货仅凭已提交原许可进入本卡协议。 |
| B2 | 旧请求合同的改稿重放为 N/A。新增采购入口与原路由分别登记，旧路由仍使用原 DTO 和绑定配置。旧采购实际收货的数量、单号和行引用通过 [适配回归](../../../../CP6.Tests/Pur/WmsReceiveServiceAdapterTests.cs#L32) 核对。 |
| B3 | 对已登记 PUR_GR 待检根的普通库存新使用增加明确拒绝。其他既有来源和独立旧入口范围见 DELIVERY 的写者表。 |
| C1 | 采购根、许可和叶按 UUID 值比较。原业务标识取 WP07-06 的 GR 叶构造与 WP10-13 的 IN 请求引用。页面 UUID 规范化后核原结果。 |
| C2 | 新命令仍用原 IN 的小写 D 形 `Idempotency-Key`。读取路径沿用已有 guid 路由。 |
| C3 | 页面用例将选择和原结果的 UUID 转成大写，仍匹配同一业务对象。旧 Stock 原件中的大小写别名由 WP07-06 回归覆盖。 |
| D1 | N/A。无迁移、无表授权或新函数。 |
| D2 | N/A。本卡沿用现有 Main Owner 原件账及普通读写门。 |
| D3 | N/A。无新增对象授权和角色直接授权。 |
| D4 | N/A。未迁移或改写旧原件。 |
| E1 | `purchaseReceiptRecovery.ts` 保存 GR、原许可、强标签和当前身份戳。主动身份事件使迟到结果失效，旧身份存档清理。 |
| E2 | 仅 `TECHNICAL_RETRY` 允许提交阶段按原许可续办。准备重放仍使用同一原许可。提交回包不明时保留提交记录，查询到可匹配的确定结果再清。 |
| E3 | 已登记对象、原许可、当前身份及请求代次均匹配才应用结果。切换对象或身份的真实组件操作见页面探针。 |
| E4 | 编辑或清空 GR 输入使在途读取失效，重新读取不会覆盖待查原许可。明确拒绝或终态清原记录统一走存储比较与更新函数。卸载取消当前代次，保留待查记录供同身份重开。 |
| E5 | 业务回滚、原件已变化、已确认技术重试及未知结果分别显示本地化提示。未知路径保留按原许可查询的入口。 |
| E6 | 本表下方列出两个回执比较入口。组件探针覆盖两侧同缺、单侧缺、空串和原型继承字段。 |
| F1 | 闭环测试比较 GR、IN、Stock 的 PostgreSQL 顶层事务 ID。附加外层未提交后回滚探针查明 IN 回执及物理流水未留下新原件。 |
| F2 | 最终 IN 写入前注入 40001／40P01，实现保持一次原许可和原准备。实际提交后丢回包，再按同一许可读出原结果。 |
| F3 | 第一批提交 40，第二批 25＋35 遇容量 99 时第二行失败，第二批零写。来源证据失效和撤 post 权限之后按原键仍可继续。 |
| G1 | DELIVERY 列 15 条直接依赖，AC.md 列 32 个 PO 原条目及四项修订。 |
| G2 | WMS 采购入口实际调用原 PO／GR 与 Stock 参加者。专业到货和授权原件仅在隔离夹具模拟，正式调用缺证失败。 |

## 前端回执必需字段

| 比较入口 | 必需字段 | 缺字段处理 |
| --- | --- | --- |
| 当前输入与原 GR 授权 | 输入 GR UUID、回包 GR UUID、原 grant UUID 和强标签 | 输入 UUID 规范化。回包字段必须为自有、存在、非空，强标签匹配当前 GR。缺项不载入许可。 |
| 原准备、提交和查询回执 | 原 GR UUID、许可 UUID 和允许的阶段。POSTED 还须原收货号 | 意图与回执两侧独立验证。使用 `Object.hasOwn`，空、null、undefined、继承字段或错对象均拒收，保留原待查记录。 |

## H 对抗探针

| 项 | 探针及证据 |
| --- | --- |
| H1 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 外层事务写完 Stock／IN 后立即回读仍为 UNKNOWN。`GoodsReceipt_G1_cut_excludes_own_grant_and_late_commit` 的双连接探针只采用快照内事实。两项通过。见 [实收探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L135) 和 [GR 晚提交探针](../../../../CP6.Tests/Pur/GoodsReceiptProviderPostgreSqlTests.cs#L98)。 |
| H2 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 比较不存在原根、不存在原许可和撤权的 404 正文，相同。恢复后原键返回实际原结果。见 [读门同体](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L285)。 |
| H3 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 经 SQL 拦截器录得 PO、GR、IN 各一次。`GoodsReceipt_H3_same_root_once_and_savepoint_restores_lock` 保存点回滚后成功重取。两项通过。见 [实收锁计数](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L158) 和 [保存点复验](../../../../CP6.Tests/Pur/GoodsReceiptProviderPostgreSqlTests.cs#L135)。 |
| H4 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 将 A 的强标签提交给同版本 B，成功拦截为 412。B 原标签仍可准备。见 [错目标探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L100)。 |
| H5 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 先收专业决定 v2、补 v1、重放 v2，保留两条原登记。实收后准确回映同一 GR 叶和 Stock Root。`GoodsReceipt_Purchase_source_40_60_grant_IN_adoption_unknown_quality_and_original_recovery` 对供应回复 v3 提前到达、补 v2 再续办一并复验。两项通过。见 [质量决定探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L110)、[实际 IQC 探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L212) 和 [采购提供者用例](../../../../CP6.Tests/Erp/GoodsReceiptProviderInboundPostgreSqlTests.cs#L27)。 |
| H6 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 核四个待检 Root 总量 100。第二行容量不足保留第一批。补测旧出库分配、原预留／出库／移库和人工 PASS，未登记旧库存继续可分配。见 [第二批回滚](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L170) 和 [旧入口探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L237)。 |
| H7 | N/A。WP10-14 为 CODE 卡。 |

基线 `red/tests.trx` 保留缺来源注册和可调用采购流程的红态，`green/tests.trx` 证明两项转绿。加入 `AtCommit` 探针的 `atomic/tests.trx` 保留最终授权回调重复追加的红态，移除重复注册后 `atomic-fixed/tests.trx` 两项通过。旧分配另见 `legacy-red/tests.trx` 和通过的 `legacy-move/tests.trx`。H1–H6 交付候选证据见 `ready-actual/tests.trx` 和 `ready-provider/tests.trx`。哈希见 [交付报告](DELIVERY.md#验证)。

## R1 自查

`purchase.trx` 对应原采购闭环，`gr-provider.trx` 对应原 GR 提供者，`r1-purchase-move.trx` 对应 [租户移库新用例](../../../../CP6.Tests/Erp/PurchaseActualReceiptTenantMovePostgreSqlTests.cs)。旧 V2 用例见 [第二腿与原结果](../../../../CP6.Tests/Erp/StockCreationMoveTenancyPostgreSqlTests.cs#L79)。计数、红绿证据及归档路径见 [R1 交付](DELIVERY.md#r1-待检判断兼容旧租户写者)。

| 项 | 核对与证据 |
| --- | --- |
| A1 | 原实收探针按字节比较撤权、错子键和缺根 404，GR 提供者含跨租户案例。R1 新用例用实际租户登录验证异租户参数被拒。见[原读门][r1-hidden]和[租户探针][r1-tenant]。 |
| A2 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 按原许可恢复并重核披露，存在但撤权和无许可同体。见[原读门][r1-hidden]。 |
| A3 | V1／V2 经原写者入口和租户 RLS 限定候选库存。函数另用会话的可信租户校验请求参数。见[租户探针][r1-tenant]。 |
| A4 | 原 HTTP 动词、模板和豁免的核对结果见 `permissions.trx`。 |
| B1 | 租户移库新用例的旧待检标志库存无采购根，V1 移库成功并核对源和目标数量。旧 V2 用例核第二腿、原结果及库存属性。见 [V1 探针][r1-legacy]和 [V2 既有断言](../../../../CP6.Tests/Erp/StockCreationMoveTenancyPostgreSqlTests.cs#L79)。 |
| B2 | N/A。R1 没有请求或响应 DTO 改动，旧路由和绑定规则沿用原合同。 |
| B3 | 新用例覆盖已提交采购待检根的 V1 命令和原移库入口，均按本卡规则拒绝为 `422 STOCK_QUALITY_NOT_RELEASED`。见[待检探针][r1-pending]。 |
| C1 | 函数内所有租户、库存行及根的比较均按 PostgreSQL UUID 值执行。原 GR 与 IN 标识见原轮 C1。见[函数签名与比较](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261208143500_StockPurchasePoolQualityV1.cs#L11)及[租户探针][r1-tenant]。 |
| C2 | N/A。新增函数调用为内部强类型接口，旧外部 UUID 格式规则沿用原路由。 |
| C3 | 原前端大写 UUID 匹配复用总控验证的同版[组件用例](../../../../cp6.web/src/views/wms/InboundPurchaseReceiptPanel.spec.ts)。 |
| D1 | `StockPurchasePoolQualityMigration_preserves_old_inventory_and_derives_only_direct_writer_grants` 断言只有直接持有原表 ACL 和原 schema USAGE 的已安装写者获 EXECUTE。见[前滚 ACL 断言][r1-upgrade]。 |
| D2 | 租户移库新用例确认写者仍没有 `cp6_stock_posting_v1` 的 USAGE。函数只返回本租户库存行的布尔结果，无分录、回执或意图列。见[原 schema 断言][r1-tenant]。 |
| D3 | 前滚用例逐项核 ACL，PUBLIC 与纯成员无直授，撤组后无 EXECUTE。实际可登录的写者由原目录绑定，合法直授角色移库成功。见[撤组探针](../../../../CP6.Tests/Erp/StockPurchasePoolQualityMigrationPostgreSqlTests.cs#L56)与 [V1 探针][r1-legacy]。 |
| D4 | 前滚用例对前后旧库存原件作 SHA-256 比较。Core 目录生成和守卫记录见交付报告。见[前滚摘要断言][r1-upgrade]。 |
| E1 | N/A。R1 无前端恢复改动，原身份戳覆盖证据见原轮 E1。 |
| E2 | N/A。R1 不改变前端恢复状态与重试，原同键重试见原轮 E2。 |
| E3 | N/A。R1 没有新增响应应用路径，复用原轮请求代次证据。 |
| E4 | N/A。R1 无草稿入口变化，按钮和组件路径见原轮 E4。 |
| E5 | N/A。R1 无新错误码或 i18n 分支，已有待检错误从原库存入口返回。 |
| E6 | N/A。R1 未新增回执比较，复用总控前端 12 项复核，必需字段与缺项处理见上表和原轮组件探针。 |
| F1 | 原实收用例比较三侧顶层 xid，并探测外层回滚。R1 已提交待检读与旧移库使用原写者事务。见[三侧 xid 断言](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L225)。 |
| F2 | 原实收用例复验 40001、40P01、真实 COMMIT 回包丢失和原许可回读。见[重试和原结果](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L185)。 |
| F3 | 原实收用例复验第二批失败及三侧零半写。R1 新用例比较待检移库前后的库存行与流水。见[第二批探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L169)及[待检探针][r1-pending]。 |
| G1 | 核对 DELIVERY 的 15 条依赖边及 AC 的 32 项原条目和四项修订。R1 的剩余出口承接原表，真实库前滚仍须 WP14 授权。见[依赖边](DELIVERY.md#15-条直接依赖边与剩余出口)及 [AC](AC.md)。 |
| G2 | 原实收用例继续使用实际 GR、IN 和 Stock，专业到货及质量证据由隔离夹具明确标记为模拟。见[实收采用断言](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L207)。 |
| H1 | `PurchaseActualReceipt_tenant_writer_moves_legacy_stock_and_rejects_committed_pending_stock` 从另一连接用收货前切点读不到待检池，新切点可读。原闭环探针复验本事务自写排除。见[切点探针][r1-tenant]及[本事务探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L135)。 |
| H2 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 核 404 状态与逐字节同体，并在恢复披露权后读回原收货号。见 [404 同体探针][r1-hidden]。 |
| H3 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 和 `GoodsReceipt_H3_same_root_once_and_savepoint_restores_lock` 复验 PO／GR／IN 只锁一次及保存点回滚后重取。见[实收锁计数](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L158)和[保存点](../../../../CP6.Tests/Pur/GoodsReceiptProviderPostgreSqlTests.cs#L135)。 |
| H4 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 复验同版本错目标强标签被 412 拒绝。见[强标签探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L100)。 |
| H5 | `PurchaseActualReceipt_posts_two_pending_batches_and_recovers_by_original_permit` 和 `GoodsReceipt_Purchase_source_40_60_grant_IN_adoption_unknown_quality_and_original_recovery` 复验质量通知缺口与补链，核同一 GR 叶和实际 Stock Root。见[质量通知探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L110)及[采购提供者用例](../../../../CP6.Tests/Erp/GoodsReceiptProviderInboundPostgreSqlTests.cs#L27)。 |
| H6 | `PurchaseActualReceipt_tenant_writer_moves_legacy_stock_and_rejects_committed_pending_stock` 将同一受限写者的旧库存移库 503 转为成功，保已提交待检库存原数量、目标零行、流水零新增。见[待检探针][r1-pending]及 [V2 红绿证据](DELIVERY.md#r1-待检判断兼容旧租户写者)。 |
| H7 | N/A。WP10-14-R1 为代码返工。 |

[r1-hidden]: ../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L285
[r1-legacy]: ../../../../CP6.Tests/Erp/PurchaseActualReceiptTenantMovePostgreSqlTests.cs#L69
[r1-pending]: ../../../../CP6.Tests/Erp/PurchaseActualReceiptTenantMovePostgreSqlTests.cs#L74
[r1-tenant]: ../../../../CP6.Tests/Erp/PurchaseActualReceiptTenantMovePostgreSqlTests.cs#L91
[r1-upgrade]: ../../../../CP6.Tests/Erp/StockPurchasePoolQualityMigrationPostgreSqlTests.cs#L42
