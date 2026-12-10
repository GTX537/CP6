# WP09-03 IQC 实收检品与测量证据交付

基线为 CP6 Main 的 11cde9abbac8dd3372ce3a6ce842d935d7937ee8。本卡采用 WP07-16 的采购准入及 WP11-67 的 FX 原件读取。交付范围、验收字段及十三项设计来源见 [WP09-03 原卡](../../task-plans/WP09.md#wp09-03)。

## 验收

| 原范围和验收 | 实现与对应证据 |
| --- | --- |
| 已真实收货的 source／part 创建唯一义务，Expected 不代 Received | 工作台列出当前可读的已过账且未 VOID 的原叶。写入由 Scope 租约开始，按原收货键重新取得 WP07-16 准入，复核 GR、IN 与 Stock 已提交事实及 QAP 上下文。实际 40 叶的同源登记和不同请求键返回同一义务，原范围为 40。对应 AC-IQC-001–010、024–025、106。 |
| 实际采样、永久测量槽、复核、更正、复测、裁决及完整快照 | 实际 40 叶链验证限分派人员开始、采样后测量、相同测量身份追加后继、独立复核、两个复测永久槽及裁决。快照保存 42 个 BASE／episode 槽及历史，原 FAIL 和空槽仍在。对应 AC-IQC-011–034、096–099。 |
| 测量引用闭包、当前屏障和旧批准失效 | Owner 以完整槽及必要原件生成快照摘要。提交使用原快照引用，更正后旧复核与旧摘要失效。同一批次第二项不合法时回滚整笔。旧 FAIL 保留，换方法或设备资质后复核须重新取得认可。对应 OPS-IF-045–047 与 AC-IQC-026–034、102–105。 |
| 跨租户、撤权、原结果与 UNKNOWN | 权限拒绝与不存在的对象、子键或操作走同体。历史结果经独立 Serializable 事务重核 GR 与专业证据，可按现行读权查回 VOID 前的原件。隔离 PostgreSQL 探针注入 40001、40P01 与实际提交后应答丢失，按原键恢复。对应 AC-IQC-007–008、081–084、088–093、106。 |

## 发现事务与财务披露

发现页、站点查找及来源点查使用独立的 ReadCommitted 事务，完成时回滚。候选 SQL 先校验可读范围，按租户、站点授权订单及环境取已过账叶。采购侧以原件读门复核 PO、RFQ、PR、到货和实收证据，沿用已提交谓词及 GR 的原切点。零可读范围在查询 GR 候选前结束。

已过采购读门的候选先统一执行本页全部 FX 原件检查，再执行财税检查。PO 外币绑定、RFQ 原率、TERMS 原选择及 FX_REFERENCE 走 WP11-67 的现行 RC 入口，执行其返回前复核。同次发现中，FX 复用已持租户门和账套／成员／上下文。NOWAIT 争用、40001 或 40P01 整页返回既有的 503 TECHNICAL_RETRY。

发现通过财税 Owner 的 `JoinConsumerAsync` 参加后，经账套门及 `pin_use_scope` 重核 PO 或 RFQ 的已用回执与原采购命令。撤销财税读权时隐藏对应叶。R5 允许现行读口更新 `cp6_platform_admin_guard_v1.root` 并分配事务 ID。R4-d 在回滚前用 `pg_stat_xact_user_tables` 按表核对写入，再从独立连接逐值比较护栏修订及所有业务表，同时核对发现使用同一物理连接且回滚后无残留锁。

每个通过实际披露的叶才参与筛选、排序、条数和游标计算。响应保留现有的 items 与 nextCursor 合同。发现之后的任何新效果继续通过 WP07-16 按原键重新锁定、重读并复核，包括发现后撤销 FX 历史权的情况。

## 共用入口

| 文件 | 变更理由与验证 |
| --- | --- |
| GoodsReceiptProviderContractsV1.cs | 声明发现候选及分页合同，沿用准确 GR 叶身份。 |
| GoodsReceiptProviderV1.Inbound.cs | 两种查询共用过账许可原件校验。旧 IN 准入由采购和入站定向组覆盖。 |
| GoodsReceiptProviderV1.Quality.cs | 共用原采购 UUID 归一化及值比较。40 叶、原大写引用和点查由实际用例覆盖。 |
| GoodsReceiptProviderV1.cs | IQC 历史参加原 GR 读取。公开读取沿用原 Serializable 门。 |
| GoodsReceiptStoreV1.cs | 追加按 GR 切点及可见订单范围取候选的查询。原 GR 写者、预算和占用读回由采购组覆盖。 |
| PurchaseOrderCommercialOwner.Receipt.cs、PurchaseOrderCommercialOwner.cs | 同一个 PO 披露判定为新发现收集跨 Owner 原件检查。旧入口与 WP07-16 写准入继续使用各自的事务和财务读口。 |
| PurchaseOrderCommercialOwner.Authorized.cs、PurchaseRequestSourceOwner.cs、PurchaseRequestSourceOwner.Queries.cs | 已授权订单及 RFQ 原引用复用 PR 的精确版本、范围和六位数量判定。发现读取已提交 head、grant 及站点权。写准入沿用已有 PR 物理锁和登记。 |
| PurchaseOrderCommercialOwner.Tax.cs、RfqRevisionOwner.Basis.cs | 发现按已提交回执进入财税原件读口，相关检查排在本页 FX 原件之后。旧 RFQ 沿用既有的事务内未提交过滤，旧 PO、RFQ 及写准入沿用财税参加及原命令验证。 |
| RfqRevisionOwner.Handoff.cs、RfqRevisionOwner.Store.cs | 复用 RFQ 递归引用及最终权限校验，发现收集显式 FX、TERMS、FX_REFERENCE 及财税检查。旧路径仍由原入口检查事务条件。 |
| QualityCurrentStoreV1.cs、QualityPolicyStoreV1.cs | QAP 目录与 catalog 已持登记随保存点回滚。原物理 SQL、锁模式和顺序沿用既有合同，有保存点探针和无保存点主线计数对照。 |
| QualityFinalContractV1.cs、QualityPolicyOwnerV1.Mapping.cs | 追加用同一 GR 准入对象参加的回调并复用 QAP 原签发逻辑。旧 Serializable 路径与拒绝口径由回归组覆盖。 |
| QcInspectionController.cs、Program.cs、OwnerPermissionRoutes.cs | 声明独立 IQC 路由和注册，其权限登记逐项绑定 HTTP 动词与路由模板。沿用旧检品入口，反射及权限种子有独立证据。 |
| QcInspectionView.vue | 增加按需加载的来料工作台。前端证据覆盖旧列表、迟到响应、身份切换和原键重试。 |
| GoodsReceiptProviderInboundPostgreSqlTests.cs、PurchaseReceiptAdmissionPostgreSqlTests.cs | 隔离夹具追加真实财税回执和财务撤权测试。旧测试的调用模式与断言沿用既有用例。 |
| QualityPolicyPostgreSqlTests.cs、QualitySpecificationPostgreSqlTests.cs | 隔离专业夹具增加 REAL 可选环境，旧用例默认 DEMO。 |
| IdentityDirectoryCoreCatalogV1.json | R3 已在本地 PostgreSQL 18 前滚生成。迁移仅新增两张 IQC 自有表及其不可变约束，授权由旧业务对象的直接 ACL 与 schema USAGE 派生。 |

## 剩余出口

隔离专业原件覆盖到货、检验程序、抽样成员、方法／设备资质及独立批准。生产服务工厂尚待注册实际权威来源，专业 Owner 门在未注册时拒绝正式效果。FX 与已用财税回执探针使用真实 Owner 和 PostgreSQL 原件。

| 下游依赖 | 接续范围 |
| --- | --- |
| [WP05-22](../../task-plans/WP05.md#wp05-22) | 用准确 GR 叶、样本和原测量身份接工程验证对象。 |
| [WP09-04](../../task-plans/WP09.md#wp09-04) | 独立决定采用完整快照。联验已使用快照的 REOPEN／Impact、Family 转移、部分更正、复用及 GR／Stock 双交接。 |
| [WP14-04](../../task-plans/WP14.md#wp14-04) | 联验实际 C40／D60、40 与 60 各自义务、QAP 成员证明及采购供给，登记正式免检的采购消费证据。 |
| [WP14-05](../../task-plans/WP14.md#wp14-05) | 联验制造补料对正式检品来源和可用量的采用。 |
| [WP14-08](../../task-plans/WP14.md#wp14-08) | 联验跨域撤权、迟到结果、UNKNOWN、反重放与 OPS-IF-014，以及范围内逐行披露的耗时差异。筛选和原键 SQL 形态由本卡探针覆盖。 |
| [WP14-09](../../task-plans/WP14.md#wp14-09) | 真实专业工厂注册、旧写者切换、原业务 wire／注册合同、真实库前滚和审计按后续授权与联验接续。 |

原卡完整 AC、R1–R5 自查、实际 PostgreSQL 和前端计数、三项已知主线同指纹失败、复用文件 SHA-256 以及本地提交见本次执行回执与随附证据。真实库、部署及生产工厂验收分别按原任务记录。
