# WP07-04 执行自查

开发与最终原件位于 `D:/CP6-test-artifacts/WP07-04/exec-20261203T203639Z`。最终源码树、回归范围和保留项见 [交付报告](DELIVERY.md)。

| 项 | 证据定位 | 实测或待证范围 | 用例或探针原件 |
|---|---|---|---|
| A1 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:59`、`CP6.WebApi/Controllers/Pur/PurchaseOrderController.Commercial.cs:103` | 固定 404 正文；开发探针 `dev-finance-4.trx` 中的 `WP07_04_isolated_real_group_creation`通过真实 HTTP 比较未命中与供应商原函撤权时三个入口的 404 正文；FM15／F09 另对来源撤权和恢复做实测。 | dev-finance-4.trx · WP07_04_isolated_real_group_creation，以普通 HTTP 比对缺失、撤权及恢复。 |
| A2 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:233`、`CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Commands.cs:229` | 同体重放和原键 GET 在读门后返回存档；开发探针 `dev-finance-4.trx` 中的 `WP07_04_isolated_real_group_creation`覆盖收窄、恢复和可读占用键 409。 | dev-finance-4.trx · WP07_04_isolated_real_group_creation，同体、异体和已占用的封闭键。 |
| A3 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:156`、`CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Preparation.cs:28` | 恢复调用普通对象读入口。分对象矩阵见 RECOVERY-MAPPING.md。 | dev-finance-4.trx · WP07_04_f09_frozen_selection、WP07_04_fm15_purchase_quote_tax_snapshot 及组创建；对照普通读入口见恢复对照表。 |
| A4 | `CP6.Tests/PurPermissionAttributeTests.cs:129` | 按 HTTP 动词及路由登记。最终候选反射结果见交付报告。 | dev-fences.trx 的 PurPermissionAttributeTests；permission-three-way.json 同时保留 DEV-1 与本卡登记。 |
| B1 | `CP6.Persistence.PostgreSql/Migrations/Core/20261203210000_PurchaseOrderCommercialOwner.cs:135`、`CP6.Core/Services/Pur/PurchaseOrderService.cs:143` | 只翻译登记命中后的 P0001；旧入口回归结果见交付报告。 | legacy-http-comparison.json；WP07_04_legacy_unregistered_HTTP_status_code_and_original_bytes。 |
| B2 | `CP6.WebApi/Controllers/Pur/PurchaseOrderController.cs:41` | 旧 DTO 与控制器方法沿用主线。WP07_04_legacy_unregistered_HTTP_status_code_and_original_bytes 对旧列表、缺单、空行及缺供应商逐字节断言；基线对照见 DELIVERY。 | 同一探针于 baseline-http-erp.trx 与 dev-finance-4.trx 逐字节对照 200／400、三个旧错误及扩展字段。 |
| B3 | `CP6.Persistence.PostgreSql/Migrations/Core/20261203210000_PurchaseOrderCommercialOwner.cs:146` | 已登记来源须由真实来源与 PO 最终门建单；调用方范围见旧写者表。 | 恢复对照中的旧写者台账；迁移原件、完整候选及调用方回归见 DELIVERY。 |
| C1 | `cp6.web/src/auth/purchaseId.ts:1`、`CP6.Core/Services/Pur/RfqCommercialWire.cs:27` | 历史 UUID 按值读取，页面共用规范函数。 | dev-ui-full-paths.json 的合法回执按 UUID 值匹配；真实 PG 探针由大写及括号表示读回原来源。 |
| C2 | `CP6.Core/Services/Pur/RfqCommercialWire.cs:99` | 外部路由和命令键仍按非零小写 D 形校验。 | 原键路径的真实 HTTP 探针及源码逐项对照；不同旧 UUID 拼写没有改写留存请求字节。 |
| C3 | `cp6.web/src/views/pur/PurchaseOrderCommercialPanel.spec.ts:24` | 大写 UUID 场景在 dev-po-vitest-2.json。 | dev-ui-full-paths.json · 合法回执按 UUID 值匹配，另一组、另一效果和无效代次被拒绝。 |
| D1 | `CP6.Persistence.PostgreSql/Migrations/Core/20261203210000_PurchaseOrderCommercialOwner.cs:178` | 迁移通过直接 grantee 派生。真实探针 dev-finance-4.trx。 | dev-finance-4.trx · Forward_preserves_each_old_order_and_exact_eight_place_quantity_and_derives_only_direct_grants。 |
| D2 | `CP6.Tests/Pur/PurchaseOrderCommercialMigrationPostgreSqlTests.cs:39` | 完整原表集及原 schema USAGE 均参与派生，缺失角色读不到回执；dev-finance-4.trx。 | 同一迁移探针逐表检查原表 ACL 及原 schema USAGE。 |
| D3 | `CP6.Tests/Pur/PurchaseOrderCommercialMigrationPostgreSqlTests.cs:82` | 业务组成员撤组后失权，PUBLIC、纯成员无新直接授权；dev-finance-4.trx。 | 同一迁移探针检查 nspacl、pg_default_acl、表和函数 ACL 及撤组后失权。 |
| D4 | `CP6.Tests/Pur/PurchaseOrderCommercialMigrationPostgreSqlTests.cs:62` | 表头、行各自比较迁移前后 SHA-256，1.12345678 原值保持；dev-finance-4.trx。 | 同一迁移探针对原有头、行分别取 SHA-256，旧数量 1.12345678 保持原精度。 |
| E1 | `cp6.web/src/auth/poRecovery.ts:45` | 原键、原正文、动作、身份和摘要在共享记录绑定。组件和存储测试见交付报告。 | dev-ui-full-paths.json · 确认回滚后重放精确原字节、另一组件切换来源和身份。 |
| E2 | `cp6.web/src/auth/poRecovery.ts:179` | 按原字节和原键重试已确认回滚；失配及未知保留键。 | dev-ui-full-paths.json · 确认回滚后重放精确原字节，编辑后另起意图。 |
| E3 | `cp6.web/src/auth/poRecovery.ts:132`、`cp6.web/src/views/pur/PurchaseOrderCommercialPanel.vue:124` | 存储、身份、草稿代次、请求代次与页签共同约束接受回包。 | dev-ui-full-paths.json · 折叠重开后丢弃迟到回包、共享存储代次已经更新。 |
| E4 | `cp6.web/src/auth/poRecovery.ts:67`、`cp6.web/src/views/pur/PurchaseOrderCommercialPanel.vue:104` | 入口包括录入、换对象／来源、改操作、改稿、清空准备单、加载后回填、折叠、重开、换身份和卸载。组件覆盖范围见实际测试。 | dev-ui-full-paths.json · 折叠重开、两组件切换来源／身份、新建准备单按钮及服务回填。组件入口全表见恢复对照。 |
| E5 | `cp6.web/src/views/pur/PurchaseOrderCommercialPanel.vue:86`、`cp6.web/src/auth/poRecovery.ts:118` | 已记录的拒绝显示原决定，回滚提示复核依据或原键重试。 | dev-ui-full-paths.json · 已登记的交期拒绝按原键结束，缺少原因的拒绝保留。 |
| E6 | `cp6.web/src/auth/poRecovery.ts:20`、`cp6.web/src/views/pur/PurchaseOrderCommercialPanel.spec.ts:30` | 双方必需字段检查见 RECOVERY-MAPPING.md。开发轮 17 个 Vitest 均通过，包含双方同缺、单边缺、错误封闭键、双组件、原键换身份与准备单按钮回填。 | dev-ui-full-paths.json · 四组两侧／单侧缺、四项资源空字段、发行双侧缺、未知封闭键；最终候选 final-vitest.json 的面板回归 18/18，含组级凭证对两侧缺字段及迟到键的核对。 |
| F1 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:98`、`CP6.Core/Services/Pur/PurchaseRequestSourceOwner.Po.cs:10` | 开发探针 `dev-finance-4.trx` 中的 `WP07_04_isolated_real_group_creation`验证 RFQ、PR 份额和 PO 同事务，第二份额失败没有首份孤儿。 | dev-finance-4.trx · 真实 RFQ、PR、PO 与 FM15／F09 消费；dev-fences.trx · 初次 PO 提交丢失应答。 |
| F2 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:120` | 开发探针 `dev-finance-4.trx` 中的 `WP07_04_isolated_real_group_creation`验证真实双连接、SQLSTATE 40001／40P01 和提交应答丢失后的原键恢复。 | dev-fences.trx · WP07_04_first_PO_commit_loses_ack_and_original_recovers_all_rows；dev-finance-4.trx · 两连接并发及 40001／40P01。 |
| F3 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Create.cs:137` | 开发探针 `dev-finance-4.trx` 中的 `WP07_04_isolated_real_group_creation`第二份额失败后订单数为零，两个来源仍受保护。 | dev-finance-4.trx · 第二个份额的 PostgreSQL 注入出错；断言订单 0、两份来源仍受保护。 |
| G1 | `docs/development/evidence/WP07-04/AC-MAPPING.md:3`、`docs/development/evidence/WP07-04/AC-MAPPING.md:250`、`docs/development/evidence/WP07-04/AC-MAPPING.md:264`、`docs/development/evidence/WP07-04/DELIVERY.md:44` | 124 个具名原例、118 个补充场景、9 个必需修订、RFQ 58 条接续及 71 条治理暂挂分别核对。 | case-coverage-summary.json 比对原件行、修订和十条直接依赖边。 |
| G2 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Create.cs:42` | 真实 RFQ→PR→PO 同事务消费者已跑通；生产环境与后续卡接入状态另列。 | dev-finance-4.trx · 实际 HTTP RFQ 组读取两行 PO；FM15 和 F09 消费结果可由原键复核。 |
