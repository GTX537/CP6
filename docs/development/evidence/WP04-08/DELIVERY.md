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
