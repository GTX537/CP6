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

## PR 与独立复核

候选交付为 [Draft PR #1410](https://github.com/GTX537/CP6/pull/1410)，产品候选 `18746c27dabb506d39f165ed9f7480db5b5ae411`。本记录为卡级候选验收；须经总控复核，PR 合入受保护 `main` 并核对远端同时包含产品候选与本次台账提交后，登记方生效。目标 QA-IQC-01 的原 AC、必需修订和实际采用仍按上表出口接续，不因本卡登记而关闭。

总控首轮复核 **FAIL**，识别迁移 ACL 多 grantor 误授权、发现隐藏行叠加财税争用、QAP catalog 重入偏离主线三个 BLOCKER。首轮回执 `D:/CP6-test-artifacts/WP09-03/coord-verify-20261210T182714Z/RECEIPT.md`，SHA-256 `5eec36709095c4e79840499d2b46f97177b66e8ea0099babd4629bf1b4e687fc`。R6 返工回执 `D:/CP6-test-artifacts/WP09-03/exec-20261210T201823Z/RECEIPT.md`，SHA-256 `87285278aeb3a845a1a607e529b235b106e79f483be1e4849de81bd8b9fd5912`；三个探针红态 0／3、修复后 3／3，定向终验经两项夹具补证后为 309 通过、1 项历史主线同指纹失败、0 跳过。

返工后总控复核为 **PASS_WITH_NITS**，回执 `D:/CP6-test-artifacts/WP09-03/coord-reverify-20261210T221424Z/RECEIPT.md`，SHA-256 `8f6c100195b86a43e5be9b89de61727accf2289fe4167796d6b89a507417eb27`。B1–B3 均通过，候选定向 297 项中 295 通过、2 失败、0 跳过，未将失败计为通过。NIT 为旧 RFQ 报价撤回用例按数组下标定位，排序使用随机业务 UUID；属于既有夹具，本卡不改代码。两项旧 RFQ 失败的本轮精确主线单次对照均通过，其中 RFQ 投影用例与 WP07-16 历史主线同指纹，旧报价撤回按主线 UUID 排序定位为间歇性，不能称本轮主线复现失败。

R3 终验 341 项中 338 通过、3 失败、0 跳过，当时 R3 卡级结论为 BLOCKED；R5 终验 126 通过、3 失败、0 跳过。各轮分别保留原始结果，不跨轮相加。首轮总控复核的 `StockMovementGlPostingTests` 两项库存财务失败在精确主线同指纹，复核方以 2,067 个直接输入 SHA-256 一致复用首轮结论；其属 WP11-08 期间门回归，按总控派工另立卡 WP11-68 处理，本卡不承担。当前主线任务定义与台账尚无 WP11-68，待总控后续登记。

下表 TRX SHA-256 摘自返工后总控复核回执，文件均位于 `D:/CP6-test-artifacts/WP09-03/coord-reverify-20261210T221424Z/`；相同用例的补证不重复计入 297 项。

| 组 | 原件相对路径 | 通过／失败／跳过 | TRX SHA-256 |
| --- | --- | ---: | --- |
| R6 三条探针 | `trx/candidate-r6.trx` | 3／0／0 | `962F42AF257875EACFE8AFFF36132F3B45D1904310B5C2ECFAFE5740DB1A5517` |
| 两条补证 | `trx/candidate-fixture-recovery.trx` | 2／0／0 | `C4ED961A12E81A17BCC6262E8FD6BD884642BDF261E898A492D935F6EFF243B7` |
| R4 发现与回滚 | `trx/candidate-r4.trx` | 4／0／0 | `CB4F28958CC42E622620DE7441C2F1252DEE8423B7BD4913CA2A8D0FAE89E256` |
| IQC、迁移及 R2 | `trx/candidate-iqc.trx` | 19／0／0 | `D5694FBFBECCD40424964F99BD9222538CBE2D40327D6D10209A4530390999D6` |
| QAP 与质量规范 | `trx/candidate-qap.trx` | 43／0／0 | `584B91D79E2010BD98BCD03F43FB096FBFA1CCF4607FBD6BA029FC349C468299` |
| GR 原 40／60 准入 | `trx/candidate-gr-original.trx` | 1／0／0 | `63D4A7800814C6241A7D662345CE9D5A6A289BB95D2D7E9F161D607BD5A70658` |
| GR／PO／RFQ、RC 准入及相关回归 | `trx/candidate-gr-legacy.trx` | 57／2／0 | `0D6F515A8CF9885F3CB2A5AC476AB5E539FEDA129FA02270F03DAD0239AD2D77` |
| RMA 入站 | `trx/candidate-rma-inbound.trx` | 15／0／0 | `0587394D6F01761FD7D2406830219DFC16C6CDFD94292C26ABCA9A71DFC30C1A` |
| Core 目录 | `trx/candidate-core-directory.trx` | 4／0／0 | `732BDDEDA25C1B717F61844F00587F14A27C3CF2614B42D5E6F583B0981DB71E` |
| Core 目录生成 | `trx/candidate-core-generated.trx` | 1／0／0 | `65DA95DCF64BEB8360E475F26DB67CFF5AABF17C5520B9C0AC514D0717B29877` |
| 权限反射与种子 | `trx/candidate-permissions.trx` | 145／0／0 | `C7CE94920C74B5314EC241B48944821EBA09F4EFF50C4B011685846314AC960B` |
| B2 预检锁及撤权竞态 | `trx/candidate-b2-race-corrected.trx` | 1／0／0 | `8D4E1B220E587F1D8815AC3C28F275BA5461D457308B446890613D4BC9B1E043` |
| 精确主线对照 | `trx/main-comparison.trx` | 3／0／0 | `DCCD204438F1360530CB4E7D13B06D1A06D7391CC2ACC6A2D20ADBF8E57B88EB` |

### 有效时间与预算

按各执行派发的 `launch.ps1` 末次写入时间至 `run.done` 末次写入时间计算，独立复核和本台账工作不计。首轮无 `run.done`，按派工卡指定取 `codex-run.jsonl` 的末次写入时间。以下目录均位于 `D:/CP6-test-artifacts/WP09-03/`，显示到毫秒，累计按文件原始时间戳计算。

| 派发目录 | 开始 UTC | 结束 UTC | 秒 | 结束原件 |
| --- | --- | --- | ---: | --- |
| `dispatch-20261209` | 2026-12-09 00:46:30.568Z | 2026-12-09 00:59:06.071Z | 755.503 | `codex-run.jsonl` |
| `resume-dispatch-20261209` | 2026-12-09 13:01:21.310Z | 2026-12-09 13:20:05.303Z | 1123.994 | `run.done` |
| `ruling-resume-dispatch-20261209` | 2026-12-09 13:21:53.418Z | 2026-12-09 13:39:04.698Z | 1031.281 | `run.done` |
| `ruling2-resume-dispatch-20261209` | 2026-12-09 13:41:38.747Z | 2026-12-09 13:48:20.490Z | 401.743 | `run.done` |
| `dispatch-20261210` | 2026-12-10 12:06:11.884Z | 2026-12-10 12:16:11.354Z | 599.470 | `run.done` |
| `resume-r1-dispatch-20261210` | 2026-12-10 12:17:32.725Z | 2026-12-10 12:42:02.058Z | 1469.333 | `run.done` |
| `resume-r2-dispatch-20261210` | 2026-12-10 12:43:02.399Z | 2026-12-10 13:18:33.095Z | 2130.697 | `run.done` |
| `resume-r3-dispatch-20261210` | 2026-12-10 13:19:40.593Z | 2026-12-10 16:35:26.888Z | 11746.296 | `run.done` |
| `resume-r4-dispatch-20261210` | 2026-12-10 16:37:46.977Z | 2026-12-10 17:50:24.282Z | 4357.305 | `run.done` |
| `resume-r5-dispatch-20261210` | 2026-12-10 17:51:29.950Z | 2026-12-10 18:25:32.247Z | 2042.297 | `run.done` |
| `rework-r6-dispatch-20261210` | 2026-12-10 20:17:13.174Z | 2026-12-10 22:12:44.131Z | 6930.956 | `run.done` |

原件累计 **32588.874 秒**，卡中按整秒起止列示约 32592 秒；差异来自显示精度。L 原卡预算 28800 秒，超出 **3788.874 秒**计缓冲，低于 43200 秒强制拆卡点。超出原因：跨 Owner 准入多轮总控裁定（R1–R5）与复核返工 R6。
