# WP04-08 估算 CALC2 精确计算与完整来源保护

总控于 2026-12-12 01:48:49 UTC 通过 Codex CLI 派发，6 小时停模型线为 07:48:49 UTC。固定基线为 `origin/main@80db5a88e9640f0aaaeb47e695c328d8161a3012`。DEV-2 由 CRM 线借给 Main 线，用指定 v3 登记副本领取 `CP6:WP04-08`，分支 `codex/wp04-08`。直接前置 WP02-10、WP02-13、WP04-07 均为 DONE，递归核对 46 项，另核 WP02-13b 已 DONE。开工时远端无同卡分支和 PR。原件目录见 `D:/CP6-test-artifacts/WP04-08/exec-20261212T014849Z`。

互斥资源为 `Main:erp-est-owner`、`EstimateCalcService.cs`、`EstimateCalcView.vue`、`EstimateCalcController.cs`。DEV-1 和 INTEGRATION-1 的 WP08-02 不占这些资源。两卡同触及 Core 审查目录，后合并者基于届时 Main 重生成。首轮席位状态回读被截断，后续将原件写入附件并仅检查所需席位。

## 原卡范围与验收

| 原卡条目 | 候选落点与证据 |
| --- | --- |
| 批准 ModelIdentity、FormulaDigest、准确量纲、材料覆盖和全部活动档 | `EstimateCalculationInputV2` 固定 `EST-GENERAL/2`、`EST-CALC-2` 及原 R2 公式摘要。摘要覆盖保存正文、实际引用闭包，以及 WP04-07 独立存储的 Main 原件。按全部已保存数量档独立计算，RATE/FACTOR 采用精确角色和材料覆盖。纸材档和用量闭包探针走真实 WP04-07 草稿、A06/A07/A09 及 A10。 |
| 全部当前 Guard 在同 UoW 成立才生成不可变 Run、输入快照和结果 | `EstimateCalculationOwnerV2` 采用 WP02-10 外层事务和 WP04-07 原草稿／Main Claim。价格及覆盖、客户、产品、币种、单位、专业费率和当前工程读取复用 Owner 参加口。无生产接入的 Main 与工程用量使用明确标记的 PostgreSQL 模拟原件验收；运行需要同原生事务 Guard。最终校验草稿头，保存已提交切点、所用绑定、原模型、Guard 回执和结果。 |
| 精确金额舍入，披露缺项、假设、独立准备度，Vue 可解释各档 | 用整数比例保存中间精度，逐行 HALF_EVEN 六位后求总，显示用量十二位。提议价用币种价格位，金额用币种最小单位位。COST_ONLY 的提议价、金额、毛利为 null。Vue 显示各档的成本项目、用量和费率，保留排除理由、假设、报价 Owner 准备度。 |
| 同保存 inputDigest/版本只产生一次 Run，可追各成本项 | 根锁和 PostgreSQL 唯一约束覆盖租户、估算、修订、输入及公式摘要。不同原命令可以引用同一 Run；相同原命令先过普通披露门，再回原结果。服务档、原键回放和提交回包丢失探针核对。 |
| 合法零价有明确政策证据，金额精确守恒 | 实际绑定保存零价的明确理由，Owner 费率与人工费率按各自合同接受。各档保留费率与数量，舍偶和明确零价经 HTTP 探针验证。纸材样例逐档核成本、提议价、金额与毛利。 |
| 缺来源或任一 Guard 变化时零新增 Run | 探针覆盖空草稿、未接同 UoW Guard、真实价格覆盖撤销、模拟 BOM 后继、缺 Main Claim、旧修订、错强标签和溢出。已有 Run 保留并重核披露权。 |
| 拒绝首价／旧源补值，跨单位禁止加数量 | 价格重新通过准确生效日和完整选择器查当前合法候选，沿用歧义拒绝。calc 只采用本根已存精确来源、量纲和归一用量，逐行保存单位；数量档按独立情景核算。 |

原 AC 的去向和运行边界见 [逐项对照](AC-CROSSWALK.md)。A–H 自查、回执字段盘点及 H 探针见 [执行自查](SELF-CHECK.md)。

## Owner 和页面出口

| 方法与路径 | 采用合同 |
| --- | --- |
| GET `/api/main/v2/estimates/{id}/edit` | 原 `data` 是完整保存草稿，附 `calculation` 给出该修订强标签、精确输入摘要、模型、缺项和分别列出的准备度。 |
| POST `/api/main/v2/estimates/{id}/calculations` | 带原 `Idempotency-Key` 和单一强 `If-Match`。封闭正文含预计修订、输入摘要、公式版本／摘要及计算理由。成功返回完整 `EST-RUN/2`、原回执和独立回放标志。 |
| GET `/api/main/v2/estimates/{id}/calculations/{runId}` | 按根和子键返回准确的不可变 Run。读取权、对象范围、字段权及各历史来源披露经普通草稿门复核。 |
| GET `/api/main/v2/estimates/commands/{key}` | 先按原路径分流草稿回执，再按原命令查计算回执。缺失或不可读同体；未确认提交时按原键恢复。 |

`EstimateCalcView.vue` 的既有估算来源分支继续作为 Vue 入口。来源详情向计算面板传入服务端已保存的修订。面板发送原键和原正文，保留当前身份的未知命令，逐项匹配回执后打开各档，金额与数量直接展示服务端十进制字符串。

`EstimateCalculationSourcesV2` 在真实来源 Guard 和草稿锁均持有时签发 `pg_current_snapshot()`。IAM 共享门会写本身的协调根；除此以外，业务自写或缺事务统计时关闭候选。此处使用 PostgreSQL 当前事务的变动计数，计数随事务内操作更新。锁登记沿实际 `pg_locks` 判定，保存点回滚后重新拿锁。[PostgreSQL 18 事务内统计](https://www.postgresql.org/docs/18/monitoring-stats.html#MONITORING-STATS-VIEWS)

### 共用合同改动及兼容证据

| 文件或入口 | 必要性及兼容证据 |
| --- | --- |
| `EstimateDraftContractV2.cs`、`EstimateDraftCopyV2.cs`、`EstimateDraftOwnerV2.cs`、`EstimateDraftRulesV2.cs`、`EstimateDraftSourcesV2.cs` | 扩展已保存 WP04-07 Binding 证据和准确逐档手工价。扩展空值保持原序列化形状，既有绑定摘要域在无扩展时保持原口径。纸层变化复核明文 tuple，复制仍记录 UNKNOWN 等待重新绑定。完整草稿既有验证组覆盖。 |
| `EstimateSheetPriceOwnerV2.cs`、`SheetPricePublicationV1.Calculation.cs` | 与既有 PRICE 运行、命令和完整草稿共享原命令互斥域。CALC2 复用原 PRICE 批量候选和身份锁，对保存覆盖与实测 Owner 水位作准确比较；旧 WP04-06 读写合同沿原分支。 |
| `ManufacturingRateOwnerV1.Estimate.cs` | 将已受保护的费率有效段、控制代次和工艺来源身份汇成估算水位。既有专业发布、控制和只读金额合同沿原服务；定向 WP11-39 组纳入验证。 |
| `EstimateCalcController.cs`、`EstimateDraftPermissionRoutesTests.cs` | 增加 A10/A11，A19 按原回执来源分流。反射采用 HTTP 动词及路由模板。原 `api/estimate-calcs` 的 DTO、路由和试算服务继续沿既有合同。 |
| `EstimateDraftSourceDetails.vue` | 在已读草稿详情加载计算面板，资料没有新元数据时仍显示来源详情。Vitest 回归原挂载、身份、权限和路由切换。 |
| PostgreSQL Core 目录 | 新迁移只添加估算 Owner 的运行表，复用原不可变触发函数。原表 ACL 及各自 schema USAGE 派生授权。目录生成器差异为一个触发器和本卡迁移 ID，身份依赖清单一致。 |

### 剩余出口与直接依赖边

| 直接后继 | 接续事项 |
| --- | --- |
| `WP04-08 → WP04-09` | 以准确 Run 及完整输入、来源、模型和披露确认接续正式封存 Version、Control、Usage、I03/I05 及版本控制消息。 |
| `WP04-08 → WP14-02` | 使用真实 Main `ESTIMATE_AND_QUOTE` 原件、当前 Claim 与绑定的 Main 受理原件参加口。 |
| `WP04-08 → WP14-03` | 组合估算、正式报价、工作簿和工程／用量真实原件，包括实际消费者 decoder、范围确认与正式价格。 |
| `WP04-08 → WP14-06` | 核真实专业费率、财务义务和组合目标事务。外域 FX 保留自己的政策，CALC2 采用单币种模型。 |
| `WP04-08 → WP14-08` | 联验真实外部撤权、来源通知、乱序、断连和原键恢复。 |
| `WP04-08 → WP14-09` | 真实存量采用、旧 writer 汇合、环境切换和主写者启用。DDL 本次仅在隔离 PostgreSQL 前滚。 |

### 固定设计来源

- `docs/development/08-postgresql-baseline.md`
- `docs/development/assessments/20261011/implementation-assessment.json`
- `docs/design-handbook/modules/ERP-EST-01.md`
- `docs/design-handbook/remediation/03-transactions-and-recovery.md`
- `docs/design-handbook/remediation/05-planning-material-mapping.md`
- `docs/design-handbook/remediation/07-shared-consumer-mappings.md`
- `docs/design-handbook/remediation/assets/commercial-fixtures/acceptance.json`
- `docs/design-handbook/remediation/assets/commercial-fixtures/bounded-patches.json`
- `docs/design-handbook/remediation/assets/commercial-fixtures/current-v1-adoption.md`
- `docs/design-handbook/remediation/assets/commercial-fixtures/derivation-manifest.json`
- `docs/design-handbook/remediation/assets/commercial-fixtures/validation.json`
- `docs/design-handbook/remediation/assets/finance-recovery/contracts.schema.json`
- `docs/design-handbook/remediation/assets/finance-recovery/owner-adoption.json`
- `docs/design-handbook/remediation/assets/shared-consumers/acceptance.json`
- `docs/design-handbook/remediation/assets/shared-consumers/sidecar-1.0.0.schema.json`
- `docs/design-handbook/remediation/assets/shared-consumers/validation.json`
- `docs/development/assessments/20261011/catalogs/commercial-finance.json`

## 验证和基线对照

使用 .NET SDK 10.0.404、PostgreSQL 18.6、Node 20.19.0，编译服务器关闭。后端复用相同候选源码编译结果。首先通过 `--list-tests` 发现 215 项。首轮预检脚本未在发现后退出，合并执行时两种 PostgreSQL 夹具复用了一个目录，41 项在用例初始化前拒绝启动。保留同源码的 174 个成功结果，仅用独立目录复测这 41 项，结果逐测试 ID 一致。最终受影响集 **215 通过，0 失败**，其中 CALC2 PostgreSQL 8 项、Core 审查目录 5 项、权限反射、路由和种子组 140 项全部通过。受影响前端 Vitest 7 项通过，`vue-tsc --build --force` 和 Vite build 退出码 0。

PG 使用席位内 55472，HTTP 使用 55475–55479 配置。首次检查 55471 时发现已有本机套接字占用，未进入测试。后续脚本先用回环绑定检查空闲端口。普通 Actions、全量测试、真实环境和真实库迁移未运行。

| 原件 | 实际结果 | SHA-256 |
| --- | --- | --- |
| `red-api-retry.trx` | 固定主线缺 A10，HTTP 探针预期成功时收到 404 | `6c4d278fb1a11f6dbf9cfe4bea6473cd8315509d13e5f90201527b0d9c7379f2` |
| `dev-material4.trx` | 8 个 CALC2 PostgreSQL 定向探针全过 | `bcdd8556e9dbd75b945f75619114151db1b85fc2418feaf59e46f33256ac87e1` |
| `affected-discovery.trx` | 174 成功保留，41 个夹具初始化失败由下行替代 | `9ef3f5b8d5ef16b1f19456d0b469837fd06cb4759deed890f5a8b6378cf3d379` |
| `final-tenant.trx` | 41 个受影响项用独立隔离目录实际复测，全过 | `6c8d659ec98b53a8fb7515b60351970370635bed58e065aa3aa8972788ec7828` |
| `generate-catalog.trx` | Core 原生审查目录生成器 1 项通过 | `58149a093bf7f8ec4d6346c8f16fdc9f0d4a1330e40157237363da3e6f096993` |
| `final-web.vitest.json` | 7 项通过 | `14c25b19006665cf319fe970f762bf42447b10a1aecbd4bbf9d48976817f99f8` |

| 对照项 | 结论 |
| --- | --- |
| 基线源码 | `80db5a88` 本地编译通过。相同新入口探针红态为缺路由，候选转绿。 |
| 主线已知失败 | 候选受影响集完成后无业务断言失败，未借用主线失败豁免。 |
| 本地夹具 | 组合测试初始化问题按测试 ID 拆组复测，既有成功同输入复用。 |
| 交付前远端 Main | 执行期间 #1417 将 WP08-02 合入 `2baae48a20a7cbddabd60070b81a41238d5f24a2`。与本卡文件交集只有 Core 审查目录。候选验证采用派工固定基线；合入最新 Main 后由后合并者重生成目录。 |

`final-validation.json` 汇总计数与指纹，`candidate-files.txt` 给出本地提交的准确文件清单，`workflow-review.json` 保留两侧工作流检查，`work-cleanup.json` 保存端口和隔离目录清理状态。验收、复核和真实采用仍分别登记。本地候选分支及 DEV-2 租约留待总控复核。

## R1 · Fin 批准零费率与 Core 目录重生成

### B1 修复和验收

- Fin `ReadForEstimate` 在既有 PostgreSQL 共享围栏内核对当前零费率的政策和依据。输出包含 Fin Owner、原批准 ID、原件版本及 SHA-256 摘要，依据按租户、账套、币种、工作中心、工序和有效区间核对。历史读取及非零费率沿用原读取路径。Fin 表结构和既有接口合同保持原样。
- A06/A07 把 `zeroRateApproval` 写入 RATE 绑定，并把证据加入 Owner 水位。A10 使用绑定中的 Fin 证据解释零成本，在同一事务的来源 Guard 比对当前绑定值与水位。依据撤回时返回 `412 EST_SOURCE_STALE`，不写 Run 或提交回执，历史草稿仍可读。手工假设与纸板来源继续使用各自的既有零价字段。
- 沿用隔离 WP1139 夹具在 2026-07-01 生效的正式发布流程。正例经 A06/A07、A08 保存、A05 核对修订和摘要、A10 计算，在数量档 1 与 4 得到零费率和零行成本，回溯到两个批准原件。反例撤回已绑定的依据。并发例通过两条 PostgreSQL 连接确认 A10 在 Fin 围栏等待，撤回事务先提交，最终为零 Run。
- 对应 ERP-EST-01 的合法零费率正例和来源变化零 Run 反例，以及原自查 H1、H6。A–H 其余适用结论及下游出口沿用 [原自查](SELF-CHECK.md) 与 [AC 映射](AC-CROSSWALK.md)。

### 提交和合并

| 提交 | SHA |
| --- | --- |
| B1 修复及三条 PostgreSQL 探针 | `f45f5e3958a14b440628eef095889880fa74f127` |
| 合入 `origin/main@2baae48a20a7cbddabd60070b81a41238d5f24a2` | `37220e6694ed32c617313cd18ba7a832d974dd41` |
| 合入 main 后重生成 Core 目录 | `b426eb257a546aba1380bcc38fb7b69a154aaaec` |

唯一冲突为 Core 目录。合并提交以 main 的目录原件作为生成前基线。按 MAIN-HEALTH-05 指南在隔离 PostgreSQL 重放完整组合迁移，原样采用生成输出。核实身份独立依赖一致，`20261212002000_ResourceFactV1` 在 `20261212015000_EstimateCalculationV2` 之前。目录为 345 条迁移、762 个函数、2468 个触发器。与 main 相比新增 CALC2 迁移和 `estimate_calc_run_immutable`，已有函数和触发器记录一致。测试所用组合树为 `73ed6b971e45dd071a075128f32be9a141c4a678`。

返工涉及 `ManufacturingRateOwnerV1.Estimate.cs`、`EstimateDraftSourcesV2.cs`、`EstimateCalculationMathV2.cs`、`EstimateCalc2FinZeroPostgreSqlTests.cs`、`ManufacturingRateControlPostgreSqlTests.cs`、`IdentityDirectoryCoreCatalogV1.json` 和本回执。WP1139 既有断言全部保留，提取共同路径供三条探针复用。

### 红转绿和最终分组验证

验证原件位于 `D:/CP6-test-artifacts/WP04-08/exec-20261212T033721Z`。初次探针运行发现 A05 测试标签的 JSON 字段名有误。修正测试夹具后，产品代码仍为 `e9a6022e19a2c2ccfd434eac96999aeb6f0cc883`，两个业务断言均复现。批准零费率在 A10 返回 `422 EST_ZERO_REASON_INVALID`，依据撤回后 A06 仍返回 `200`。证据 `red-evidence/baseline-b1.trx` 为 0 通过、2 失败、0 跳过，SHA-256 `a60d498daee0725317493481f76e65732f1a5152a31fcf56f3dfb591a24f2ffa`。

生成器 1/1 通过，`r1-core-generate.trx` SHA-256 `39965b4ff7ab84143e3b36b6c70bc783a376682424a303b83cfd7deed2dc7a49`。最终验证的每组均先执行 `--list-tests`，使用独立 PostgreSQL 工作根和席位端口。

最终组合头共执行 15 组、215 项。213 项通过、2 项历史失败、0 跳过。三条 R1 探针全部通过。

| 自查 | 探针 | 最终结果 |
| --- | --- | --- |
| H6 | `EstimateCalc2_R1_approved_fin_zero_retains_exact_policy_and_basis` | 两档行成本为零，精确回溯 Fin 政策和依据的批准 ID 与版本，写入一个 Run。 |
| H6 | `EstimateCalc2_R1_withdrawn_fin_basis_rejects_new_binding_and_saved_zero_run` | 撤回后 A06 与 A10 均返回 412，零 Run、零计算命令回执。A05 仍披露历史绑定。 |
| H1 | `EstimateCalc2_R1_committed_policy_withdrawal_wins_before_calculation_decision` | 观察到另一 PostgreSQL 连接阻挡 A10 的 Fin 围栏。撤回先提交，A10 返回 412，零 Run、零计算命令回执。 |

| 分组 | 通过 | 失败 | 跳过 | TRX | SHA-256 |
| --- | ---: | ---: | ---: | --- | --- |
| R1 Fin 零费率 | 3 | 0 | 0 | `final-r1-fin-zero.trx` | `e1f31af23cb69cdcf9272c75cd9f5669c6276353206297d8b002258cd689dd13` |
| Core 目录 | 5 | 0 | 0 | `final-core-catalog.trx` | `5808230e3f5a315c8080dc8bf8c03a385abf3f9952c8c3e598b9b9e8f8691af3` |
| WP08-02 资源事实 | 17 | 0 | 0 | `final-wp08-02-resource-fact.trx` | `6df3296471afcfa60981589344e0610ffa5c709cceb20f3ee1f7952b4d96213f` |
| 权限反射与种子 | 145 | 0 | 0 | `final-permission-reflection-seed.trx` | `8eb979b2804a0dfa83a8fc52abd277481b45d0f131128b84c7d70d9cb545a930` |
| CALC2 接口 | 1 | 0 | 0 | `final-calc2-api.trx` | `f0a6dad91a79f17fc6f88e00ca97d4b88cef4f94971b814ee099b37e5801784b` |
| CALC2 材料 | 2 | 0 | 0 | `final-calc2-material.trx` | `b738af87ce5cc158295cfbd267151addbdcf1537374dcf7163df3710bb654b61` |
| CALC2 事务探针 | 4 | 0 | 0 | `final-calc2-probes.trx` | `5c3ddf9e8a57f09a531ae7771bd3eb518ba097ac6b7882294f67804d232f3771` |
| CALC2 迁移 | 1 | 0 | 0 | `final-calc2-migration.trx` | `e70fbe3bbbed2cd2c549b1c56f25917613b9e1bb05e298169d82743f489540bc` |
| Fin 制造费率 | 6 | 0 | 0 | `final-rates-control.trx` | `effade30c1385989ae13d71c2bc11d3337168b290c0bd82277b176d3760ee883` |
| 纸板价 Owner | 24 | 0 | 0 | `final-price-owner.trx` | `e2449d893b7da7ec718015fae4d2a7ddf3706b00e8f7185f6ecf8ff6f02ecb3c` |
| 估算与价格迁移 | 3 | 0 | 0 | `final-migration-estimate-price.trx` | `83b8cf08d3d19ee962af6cedba80ba384b89b9bf48c59fb657611632f1e9256b` |
| Fin 制造费率迁移 | 1 | 0 | 0 | `final-migration-fin.trx` | `bf928113606c284b68e8f50d514ee1048c81e0ce9d0f59890a3a64c11c0402dc` |
| 主线 WP05-12 迁移 | 0 | 1 | 0 | `final-migration-main-wp0512.trx` | `b710ccf8833b9757fbfee475f4938193ecaca057fce6bbf0ee9d0e5036672e04` |
| 主线伙伴身份迁移 | 0 | 1 | 0 | `final-migration-main-bp.trx` | `48199cb02d49dfa887095ccbd0b666afaeb7a58cecdc0863029cf81c62822e99` |
| 主线设备迁移 | 1 | 0 | 0 | `final-migration-main-machine.trx` | `fc74308217f5fc4d14d1f85e5f3cf7643ca24f7f92c05c6a7b7f26bd6f79bbca` |

`Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits` 与 `Business_partner_identity_forward_migration_observes_existing_rows_once_without_role_grants` 为已知主线失败。与独立复核在固定父提交 `80db5a88` 的 TRX 核对，方法名、错误正文和首个源码位置一致，分别见 `Wp0512EngineeringFreezePostgreSqlTests.cs:405` 和 `BusinessPartnerIdentityPostgreSqlTests.cs:286`。对照原件为 `r1-baseline-fingerprints.json`。权限反射与种子组 145 项全部通过。

### 席位与交付状态

PostgreSQL 实际使用 55472，固定 HTTP 监听观测为 55475。最终运行结束时席位范围无监听，隔离 PostgreSQL 已停止，编译和数据库工作目录已清理，日志与 TRX 留在证据根。DEV-2 仍登记 `CP6:WP04-08`，本地分支为 `codex/wp04-08`。远端任务分支仍指向 `e9a6022e`。本次新增内容仅提交到本地，席位保留供总控复核。

回执另作纯文档提交。最终验证运行在目录提交上，回执提交仅追加本节。

## PR、总控复核与有效时间

- 本卡候选为 `codex/wp04-08@185204f1d471cf12c8c6908750054853f9d35e31`，Draft PR [#1418](https://github.com/GTX537/CP6/pull/1418) 已登记。卡级 DONE 在本 PR 经总控复核、用户批准并合入后核验远端采用；当前不能据此声称已合并或目标已关闭。
- 首轮独立复核 [回执](D:/CP6-test-artifacts/WP04-08/coord-verify-20261212T024901Z/RECEIPT.md) 为 **FAIL**，唯一 B1 为 Fin 已批准的有证零费率传入 CALC2 时丢失政策依据。该裁定保留，未被撤销；其他复核项通过。首轮 Fin 既有用例 `rates-control.trx` 6/6，SHA-256 `b41024164e01d9c107e1d55619303744a2c993478582836e8fda361d4af1334c`；完整分组、两项主线同指纹失败及 TRX 指纹见 [首轮索引](D:/CP6-test-artifacts/WP04-08/coord-verify-20261212T024901Z/test-index.tsv)。
- R1 修复使 Fin 批准依据进入绑定与当前 Guard。有效业务红态 `red-evidence/baseline-b1.trx` 为 0/2，SHA-256 `a60d498daee0725317493481f76e65732f1a5152a31fcf56f3dfb591a24f2ffa`；最终 `final-r1-fin-zero.trx` 为 3/3，SHA-256 `e1f31af23cb69cdcf9272c75cd9f5669c6276353206297d8b002258cd689dd13`。R1 定向共 213/215，两个失败与固定主线同指纹，详见上方 R1 节及 [R1 索引](D:/CP6-test-artifacts/WP04-08/exec-20261212T033721Z/r1-test-index.tsv)。
- 总控 [R1 窄复核回执](D:/CP6-test-artifacts/WP04-08/coord-reverify-r1-20261212T043151Z/RECEIPT.md) 为 **PASS**，B1 关闭；六组 36/36、BLOCKER 0、NIT 0，WP04-07 草稿、Fin 既有行为、Core 目录和 WP08-02 资源事实通过。最终卡级结论为 **PASS（经 R1＋窄复核）**，不是改写首轮 FAIL。六组 TRX 均位于 `D:/CP6-test-artifacts/WP04-08/coord-reverify-r1-20261212T043151Z/trx/`，重算 SHA-256 如下：

| 窄复核分组 | 通过/失败/跳过 | TRX | SHA-256 |
| --- | ---: | --- | --- |
| Fin 零费率 | 3/0/0 | `fin-zero.trx` | `e3650e0307877164830a53764c61c707b7c86727ade65e3835b7c46c4f7a07b1` |
| WP04-07 草稿 | 4/0/0 | `estimate-draft.trx` | `9e5f5bbfa8f802cc87a59a59e05eb22bbfe1a1a9527612fb5d5a123acb20891b` |
| 草稿路由 | 1/0/0 | `estimate-draft-routes.trx` | `1b4f79b1201a5c743976796c92e45e93bbc3a8a01c316e53ae378d6088348a59` |
| Fin 既有费率 | 6/0/0 | `rates-control.trx` | `a8cdee8f3420eab2e111b9037a932ddd05f341e9e1d7259a2ebb9da775f39848` |
| Core 目录 | 5/0/0 | `core-catalog.trx` | `bc10c10bb2b5a625ecf8666047f438a124dbdd1e07072e93e8ce85235a4620fd` |
| WP08-02 资源事实 | 17/0/0 | `resource-fact.trx` | `bccb821ff738d88cc420ce9cce3fe9e57a49ae417ef2fa2255a390703b5d82e9` |

### 有效时间与预算

按两次派发目录 `launch.ps1` 与 `run.done` 的 UTC 末次写入时间计，首次 3476.805 秒，R1 3438.418 秒，合计 **6915.223 秒**；独立复核和本台账工作不计。L 原卡预算 28,800 秒、强制拆卡点 43,200 秒，未超预算。原始时间和计算见 `D:/CP6-test-artifacts/WP04-08/ledger-20261212/timing-exact.log`。

## 缺口改挂与剩余出口

ERP-EST-01 的 72 项和 ERP-PRICE-01 的 8 项原验收缺口责任卡均由 WP04-08 改挂为未完成的 WP04-09，原 `source_cases`、`revision_cases` 保持不变。WP04-08 已交付 CALC2 批准模型与公式、同 UoW 全来源 Guard、不可变 Run 与输入快照、精确舍入和守恒、缺项与假设披露（含 Fin 有证零费率）；正式封存 Version／Control／Usage 及 I03/I05 由 WP04-09 接续。PRICE 的 AC-P15/P19/P21/P22/P23/P24 已交付证据见 [原验收对照](AC-CROSSWALK.md) 及本报告；AC-P27 的 Version 和消费者正式决定由 WP04-09 接续，真实报价消费者与正式价格由 WP14-03 接续；AC-P25 的真实跨域及断连组合由 WP14-08 接续。真实外部撤权与断连由 WP14-08、Main 受理真实原件由 WP14-02、真实专业费率由 WP14-06 按 [逐项对照](AC-CROSSWALK.md) 接续；真实存量采用及环境切换由 WP14-09 接续。两个目标均保持未关闭。
