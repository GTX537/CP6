# WP11-12 预算版本、复制分解与固定导入

Main 线 DEV-1，执行人 CP6-EXEC。于 2026-12-06 23:39:58 UTC 领取，三小时停模线为 2026-12-07 02:39:58 UTC。固定远端基线 `fa9ba4094db147442ac9dd23c25921439601b696`，树 `d2ed55751f685113afe6e957d77b0f07da2cb4dc`。WP02-10（#1238）、WP02-13（#1241）及余卡 WP02-13b（#1248）、WP11-04（#1365）、WP11-08（#1382）在该远端树均为 DONE。互斥资源是 `Main:fin-bud-owner` 与原卡登记的五个文件，DEV-2 的 WP11-05 信用资源及端口与本卡无交集。

依据 [WP11-12 原卡](../../task-plans/WP11.md#wp11-12)、[FIN-BUD-01](../../../design-handbook/modules/FIN-BUD-01.md)、有效 R1 及 finance-recovery 补充。原 AC 来自 FIN-BUD-01 R1 归档原文第 115–138 行，SHA-256 `4793a84b5a7d4d0e5361cf173a00f9032aa3e5806ed173ac12612be99a38e02f`，与 [commercial-finance](../../assessments/20261011/catalogs/commercial-finance.json#L65474) 的 24 条原件匹配。下文的本地执行结论使用隔离模拟业务原件，生产数据和远端采用有独立出口。

## 实施不变量

- 同一完整账套、日历、财年和 PNL 只有一个预算根。版号由根的持久计数分配。每次修改完整行与实际期间金额同事务推进版本头。写入使用版本绑定的 Base64 RV，历史读取使用修订号。行集不对外暴露中间状态。
- 批准版的准确修订是只读来源。复制只建立新的草稿，审批、激活和制单人由目标端定义。上年实际只接受 GL 已提交的精确 cut 与完整来源，逐项映射，任何期间或维度不明均拒绝附着。
- 固定模板预览按 SYS-FILE 原件、实际期间、当前专业主数据、版本头和当前主体核定。确认不携带任意行。重复桶、余数、旧行保留和一个完整结果在同一事务判断。
- 普通读取、预览和原键查回共用当前读权。不可读和未知同体。冲突、撤权和结果未知不得越过原键或依赖头。
- WP11-13 的独立激活和共同预算守门、WP11-17 的历史总账、WP11-48 的完整比较与实际原件发布及 WP14 系列的真实环境验收各自按依赖边推进。

## 原 scope 与验收

| 原要求 | 本卡路径及验证 |
| --- | --- |
| Root 上分配版本编号、完整行／期分解、批准版只复制为新 Draft | `BudgetDraftStoreV1.CreateVersion` 锁持久根计数，同一事务插入头和完整修订。`Revise` 用同一个头做 CAS。EVEN、SEASONAL、MANUAL 以真实期间身份、批准精度、舍入和 contra 政策计算并保存原输入。批准源快照保持原身份，目标拥有新版本、新行 ID 和本次 maker。 |
| 上年同 Cut 实际、明确期间与 master 映射、完整附着 | `BudgetDraftOwnerV1.Actual.cs` 先保存已提交的完整 GL 证据，再校验同币、上一财年、全期间显式一对一、每源桶准确对应目标及总额。附着重核目标日历、政策和主数据头。缺权威来源返回 `BUDGET_ACTUAL_CUT_UNPROVEN`。 |
| 固定导入、两种模式、整批与 Vue 确认 | `BudgetWorkbookV1` 复用固定 XLSX 被动解析器。预览持久化准确 SYS-FILE 引用与 SHA-256、文件状态、版本与依赖头、行内错误和前后金额。确认封闭 DTO，按原预览核定。UPSERT_EXACT 保留未列行，空或等价批返回 NO_CHANGE。Vue 展示全版合计和逐期差分。 |
| 正例：不同桶用同旧 RV 只一成 | `WP1112_distinct_buckets_share_one_real_version_cas_and_history`，两个 PostgreSQL 连接分别拿同一头，只有一个修订提交，另一侧 412。 |
| 正例：源快照保持不变，目标映射改变即失效 | `WP1112_an_approved_snapshot_creates_a_draft_and_command_recovery_survives_a_lost_reply`，`WP1112_prior_actual_needs_the_committed_cut_and_scope_and_retains_the_snapshot`。 |
| 反例：未知维度不得归入 ALL，多个原桶不得合并 | 上年映射与固定导入用例覆盖 UNKNOWN、两来源同目标桶及文件重复桶。服务端对照完整源集并要求显式 ALL 才进入通配。 |
| 反例：公式、宏、外链不执行，确认不重传任意 rows | `WP1112_workbook_rejects_formulas_macros_and_external_links` 与 `WP1112_confirm_accepts_only_original_preview_and_expected_head`，Vue 入口断言应用请求只有原键、预览 ID 和 RV。 |

## API 与 Owner 采用

- `/api/fin/budget/v1` 以 `X-Finance-Ledger` 选择服务端已登记的账套。options、财年 creation-contexts、budgets、versions/{id}/context、lines 以及精确历史修订读同一预算当前读门。访问根和版本前核对当前租户、环境、账套成员、可用菜单、view 动作与字段。版本内容同时复核每个被引用 master 的当前披露权。
- `BudgetDraftOwnerV1.cs` 的根、版本和行命令走 IAM 外层事务与原结果 journal。未知提交通过 `GET /commands/{route}/{id}` 或给定 `originalRouteKey` 的查询恢复，按原 actor、账套、准确版本、复制或导入原件重核。相同原键不同输入在通过原结果读门后返回 409。已确认中止才整笔重试。版本批准与激活交给 WP11-13。
- `BudgetDraftSourcesV1.cs` 消费 WP11-08 的可信期间读门、实际日期和期间行锁及首期已批准期初原件。常规月历须有 12 个连续完整实存月，其他 1–53 期布局需准确登记的 `Finance.FiscalCalendar.BudgetPeriods.v1` 原件。预算精度从当前账套专业政策头定位 `Finance.Budget.PlanningPolicy.v1`，保存 0–8 位精度、HALF_UP／HALF_EVEN、contra 决定及摘要。金额与合计使用整数运算保留完整 `decimal(28,8)` 值域。缺失或不支持的政策失败关闭。
- `GlAccountWorkflowOwnerV1.Budget.cs` 复用现行 FM 账套门、有效科目图与准确历史版本。精确成本中心采用 WP11-04 的 FM15 `BUDGET_DIMENSION`。登记要求实际服务类型 `BudgetDraftOwnerV1`、`Main.Fin.Budget.CenterUse.v1/` journal 前缀和 `Main.Fin.Budget.CenterUse.result.v1` 结果合同。中心批次按稳定原键 Stage、Enlist、Finalize，提交由预算外层事务持有。真实中心/对象注册由专业 Owner 提供。测试账户由真实 FM 版本图判定。
- `IBudgetActualSourceOwnerV1` 接收完整 S、actor、当前批准期间集、政策与可选确切 Cut，返回同一已提交快照的 manifest、分类原件与完整桶。预览和恢复从 `CanReadOriginalAsync` 重核真实 GL 披露。产品接入完整历史目录前拒绝生成新实际快照。测试用独立数据库连接发布隔离模拟原件，发布事务提交前不可读取。
- `BudgetDraftOwnerV1.Import.cs` 使用 FILE 既有原件与字节校验端口，不改 FILE 提供者。前端从受控 FILE 查准确定位符。预览只保存受权原件的差分和校验信息。确认核对原件、状态与字节摘要、DRAFT RV、专业主数据和预算政策，版本 CAS、完整行写及 ImportReceipt 同提交。产品实装使用受控 FILE，测试文件记录明确标记 SIMULATED。

## 原 AC 与剩余出口

| 原 AC | 当前证据或剩余归属 |
| --- | --- |
| BUD-01 | `WP1112_second_command_cannot_create_another_root_for_same_scope_and_calendar` 核对准确日历下不同键第二次创建只有冲突。 |
| BUD-02 | `WP1112_distinct_buckets_share_one_real_version_cas_and_history` 覆盖双连接、版本头冲突、原版明细不变。 |
| BUD-03 | 批准版复制、错误附着回滚和同 Cut 实际复制三组本地 PostgreSQL 用例。真实历史发布按 WP11-13、WP11-17 → WP11-48 接通，本卡提供 B19/B20 消费合同。 |
| BUD-04、05 | `BudgetDraftRulesTests` 覆盖精确尾差、三分支、无效权重、缺期、完整精度边界与 contra。固定模板限定 12 个真实期间。送审冻结原分解参数由 WP11-13 消费。 |
| BUD-06、07 | 映射／导入预览失效和坏行／重复桶整批拒绝见本卡 PostgreSQL 定向用例。 |
| BUD-08 | 准确同键回放、提交回包注入、同键跨路由独立回放、封闭确认 DTO 和 Vue 原键测试。旧路径与专业路径的最终切换由 WP14-09 验证。 |
| BUD-09 | `WP1112_import_preserves_unlisted_buckets_and_rejects_changed_file_duplicate_and_unknown_dimensions` 验证保留未列行，页面 Vitest 核同一预览差分与确认原体。 |
| BUD-10、11、12、13、14、24 | [WP11-13 直接依赖本卡](../../task-definitions.json#L22406)。冻结 Submission、maker 与 OA 原决定，独立激活及控制审批、唯一 Active、迟到或撤权和此类原结果恢复。 |
| BUD-15、16、17、18、21 | 本卡证明实际复制消费同 Cut 的已提交全集。原镜像、比较快照、匹配唯一最高具体度、未预算桶和差异比率，由 [WP11-13 → WP11-48](../../task-plans/WP11.md#wp11-48) 与 WP11-17 GL 历史目录联验。 |
| BUD-19、20、OPS-IF-034 | [WP11-13 直接依赖本卡](../../task-definitions.json#L22406)。其范围覆盖所有实际过账写者、对同预算的共用门、REQUIRED／NA 及真实额度竞争。 |
| BUD-22 | 旧 writer 和切换、历史原件、实际 Core 角色及应用回退由 [WP14-09 直接依赖边](../../task-definitions.json#L32151) 接续。本卡只前滚独立预算草稿表。 |
| BUD-23 | 本卡验证当前读门同体、换身份清恢复状态及迟到预览作废。端到端撤权与结果未知矩阵由 [WP14-08 直接依赖边](../../task-definitions.json#L31741) 接续。 |
| 真实闭环与生产资料 | [WP14-06 直接依赖边](../../task-definitions.json#L31119)。用真实已批准精度、准确 FILE、FM 成本中心／成本对象登记及真实 GL 事实发布验证实际运营。真实库前滚、环境及 PrimaryWriter 由后续卡取得逐次授权。 |

## 与固定主线对照

| 调用面 | 候选对照 |
| --- | --- |
| `BudgetService.cs`、`BudgetLineService.cs`、旧预算 HTTP DTO 与错误 | 主线对象继续走原入口。专业原件使用独立身份和数据库关系，旧写者无法在该关系上写入。专业确认不接收旧 multipart 文件或 rows，旧路由的采用切换留 WP14-09。 |
| `JournalEntryService.cs`、`BudgetGuard.cs`、WP11-08 写锁、WP11-14 GL 门 | 文件和既有预算过账控制保持基线。新路径复用已存在的加锁及账套读取，旧 GL 入账、已结期、原来源状态码与逆向语义沿原实现。 |
| `SheetPriceWorkbookV1.cs` | 现有 Read 传原固定价格列宽，原 ZIP、关系、文档类型及安全预算规则不变。增加按给定固定列宽读取供预算使用。 |
| Core ACL 和审查目录 | 前滚迁移产生独立根、头、修订和预览／实际原件。授权从原表直接 ACL 和 schema USAGE 派生。预算原件另需原期间权限，历史修订及预览不可改。审查目录仅增本卡迁移、一函数和两触发器，身份依赖投影与基线一致。 |
| 权限与页面 | 在 `OwnerPermissionRoutes.cs` 依 HTTP 动词和模板追加专业预算入口。原反射断言保留。原页面加专业草稿入口，专业状态、确认和恢复记录仅在对应账套及身份下应用。 |

## 自查表 A–G

| 项 | 证据或适用性 |
| --- | --- |
| A1 | `BudgetDraftOwnerV1.cs:49`、`:264` 和 `OrderOwnerResultAttribute.cs:14`。用例 `WP1112_revoked_or_cross_scope_and_missing_reads_return_identical_errors` 核对缺失、跨账套、撤动作和字段撤权的响应字节。 |
| A2 | `BudgetDraftOwnerV1.cs:220` 至 `:260`。同一账套有读权但非原主体的用户查询已命中结果，响应与未命中逐字节相同。上述读门用例复测，重放与异体冲突也走同门。 |
| A3 | 普通 `Detail` 与 `CommandOriginal` 均复用 `Open` 和 `RequireVersionDisclosure`。导入和实际所引用原件另外经过 `ReadImport`／`ReadActual`。见撤权与批准版回包用例。 |
| A4 | `OwnerPermissionRoutes.cs` 的 FinBudgetDraftOwner 及 `WP1112_budget_routes_are_registered_by_verb_and_template`。 |
| B1 | `BudgetDraftControllerV1.cs:13` 与新迁移中的原生表，旧预算、期间、GL 入口使用固定主线代码。主线对照见上表及既有回归。 |
| B2 | 旧控制器与 DTO 的文件差异为空。新 `BudgetImportConfirmV1` 封闭 DTO 用 `WP1112_confirm_accepts_only_original_preview_and_expected_head` 断言。 |
| B3 | 旧入口沿用主线，专业入口及价格解析复用的变更依据见主线对照表。 |
| C1 | 后端 Guid 值比较，前端 `budgetDraftRecovery.ts:24` 规范化 UUID。预算导入回执 Vitest 覆盖大小写。 |
| C2 | 新闭合 DTO 的 GUID 解析沿用预算 MVC 的按值语义。文档金额词法由 `BudgetDraftRulesV1.Parse` 验证。 |
| C3 | `WP1112_confirm_accepts_only_original_preview_and_expected_head` 和前端原预览、版本、命令比较用例。 |
| D1 | `20261206230000_BudgetDraftV1.cs` 的 `aclexplode` 派生，见 `WP1112_forward_preserves_legacy_rows_and_derives_only_direct_original_grants`。 |
| D2 | 同用例验证仅版本读权的角色读不到 originals，缺 schema USAGE 的角色不取得授权。 |
| D3 | 同用例验证 PUBLIC、纯成员直授为零，合法组成员读写、撤组后失权。 |
| D4 | 同用例逐表比较迁移前后预算根、版本、行和行期间摘要，Core 审查目录另经生成器逐对象核对。 |
| E1 | `budgetDraftRecovery.ts` 保存账套、原键、原体、`identityStamp`，换身份用例验证清除。 |
| E2 | `markBudgetRollback`／`replaceBudgetInput` 与原体回滚重试用例。结果未知的记录保留到确定回执。 |
| E3 | `BudgetDraftPanel.vue` 的 ticket、current 和 `previewImport`。组件用例验证撤权后迟到预览不显示。 |
| E4 | 账套、方案、版本切换及下列草稿入口均使被替换的已回滚提交键失效。未知记录只留原键查询。入口含新名称／财年、批准来源、控制方式、编辑／取消预算行、科目／成本中心／期间／金额／备注、文件或模式、实际政策／Cut 与映射的重新读取或修改、重开页面和身份变化。恢复模块和页面用例分别核对替换与迟到路径。 |
| E5 | `budgetDraftMessages.ts` 错误码映射经 i18n 显示。业务拒绝显示动作原因，已知回滚允许原体重试，未知才引导查询原结果。 |
| E6 | 下表列出比较字段和缺失规则。Vitest 覆盖两侧同缺、单侧缺失和非有限版本。 |
| F1 | `BudgetDraftStoreV1`、`BudgetDraftOwnerV1.MasterUse.cs` 和 `BudgetDraftControllerV1.Run`。预算参与者不提交，`WP1112_failed_attach_rolls_back_new_version_and_root_counter_then_retry_can_create_next_version` 验证整笔回滚。 |
| F2 | 同事务 IAM 40001 处理，原键持久化，批准版复制 COMMIT 回包丢失用例重新读取同结果。 |
| F3 | `BudgetDraftOwnerV1.Import.cs:116`、`BudgetDraftOwnerV1.MasterUse.cs:34` 与 `WP1112_second_center_batch_failure_rolls_back_the_entire_import`。65 项精确中心分两批。注入第二批凭证失败后，事务内保留过第一批，回滚后两批在外部读到的凭证、意图、结果均为零，版本和原键保持旧状态。用同一键、预览和 RV 重试得到完整 65 行并验证八位小数。 |
| G1 | 原 AC 与剩余出口表覆盖四个直接下游的 task-definitions 依赖边。 |
| G2 | 实际受影响消费者为预算专业草稿 HTTP 和 Vue，端到端消费真实 FM 科目版本及真实期间表，实际 GL 与 FILE 样本标记 SIMULATED。专业部署和下游采用另按上表。 |

| 回执比较字段 | 缺字段处理 |
| --- | --- |
| 意图和结果的命令键、路由、方案 ID | 用 `Object.hasOwn` 取各自必需字段后做精确路由、非空 UUID 值比较。首建根由原命令匹配新根，结果 UUID 仍须存在。 |
| 版本、期望头、新头、结果状态 | 新版本结果须有 UUID、修订 1 与有效 RV。既有版本需要意图期望 RV、结果原 RV 和结果新 RV 均存在且有效，修订号为正安全整数。NO_CHANGE 只准导入且保持原 RV 与修订号，其余必须推进 RV 且修订号恰好加一。 |
| 导入与实际映射的预览 ID | 需关联预览时，意图和结果双方必须有非空 UUID，空值、两侧同缺及迟到响应均拒绝。 |

## 本地验证

证据根目录为 `D:/CP6-test-artifacts/WP11-12/exec-20261206T233758Z`。每组的 `*-list.log` 记录实际预检枚举，TRX 保留原件。主线固定于 `fa9ba4094db147442ac9dd23c25921439601b696`。首轮受影响组采用 `edb383d071c650bc42a888a2ebfe9f48f2c0ec6a`，金额精度、RV、封闭确认及 65 行回滚补强后，预算专用 PostgreSQL、规则、权限反射和迁移用全组复测 `8fa6df519087cff2eee453b4a96bc04dd3c92e68`。后续产品文件摘要与该候选相同，前端测试另有补充。既有期结、预算旧入口、Core 目录与身份目录使用原成功结果，参与逻辑和环境保持一致。

| 本地用例组 | 通过／失败／跳过 | TRX 相对路径及 SHA-256 |
| --- | --- | --- |
| 预算、日记账、会计期间、GL 来源及初版新增用例 | 84／0／0 | `final/finance.trx` · `d945c8d788c31e61c254d83245fdcd93e6fc701c28894278ae3f3b00e30d10e7` |
| WP11-08 与 PGT017 期间共享门、并发、回包及保存点 | 33／0／0 | `final/pgtPeriods.trx` · `615d8c9795a82a809e8e9f89db78cddd53c10794942bc4c00faadd497ab708bc` |
| PGT017 预算既有路径 | 36／0／0 | `final/pgtBudget.trx` · `5b167bcbe58606fc829cff7eb13442ccbc74dfea8bdb898c98dd90a969ce33fc` |
| 权限反射、权限及财务种子与固定价格解析 | 180／0／0 | `final/permissionSeedAndParser.trx` · `43de8cedb45b9dbdbcd6498788605494af9bd633b77c57755b6ee54426521e97` |
| Core 审查目录 | 5／0／0 | `final/coreCatalog.trx` · `54235b50d5d5825475a8d05d5db5aba82b28f7e2f8655d911afceed6438dc14d` |
| 身份目录常规 | 5／0／0 | `final/directoryOrdinary.trx` · `f746252d8eabaf58bd15a9dd1d511f1c7b65e5c3d7b10a909490287c631f451d` |
| 身份目录授权 | 6／0／0 | `final/directoryAuthorization.trx` · `50c53598a4d76456077408db7afb78a4b087aa569ab8257fcc7ac2638a3c0251` |
| 身份目录业务函数 | 2／0／0 | `final/directoryFunctions.trx` · `12b4550c691de2923a74dfbafc944bef5672c0e2c988d3da5edad337c97478d7` |
| 身份目录安装 CLI，修正工具后复测 | 1／0／0 | `directory-install-rerun/directory-install.trx` · `a5c7bbef283acbe296f613331adb1f2e64d4eefd125c3adb6bad532bb155523f` |
| 身份目录丢失 COMMIT 回包恢复 | 1／0／0 | `final/directoryRecovery.trx` · `e597313929687e9a42e6990ddddfacb77ed7afd24187ef5bb73668651c510853` |
| 最终预算专用回归，含 65 行及完整精度 | 17／0／0 | `candidate-native/second-batch.trx` · `cddc3f6b1c6fa9f3e11bab48985dfd2df52005b4f7432b6bf07a2005c9775bdc` |
| 原键存在但当前主体无法披露，补强同体 404 | 1／0／0 | `candidate-read-gate/second-batch.trx` · `eb48655bfad50e5ea611bafc96b3dc346357da96dfe0ada117f2b54f4d4ed057` |

身份目录安装首轮执行误指到 `CP6.DatabaseCompatibility.Probe`，进程因缺少其项目目录而退出。用无业务数据的空输入复现后定位到工具选择，用实际 `CP6.TenantStorage` 重建并单独复跑，安装和读取通过。固定主线的 MAIN-HEALTH-06 历史去向第 22 与 23 项亦为通过。其余组无未解释失败或超时。

Core 生成器在迁移到最新的隔离 PostgreSQL 核对 1 项通过。`catalog.trx` 的 SHA-256 为 `8a9247bee3fa0a21594725a06edaf01df980bfdaa92c6ac696fb124dbafb6cea`。目录对固定主线仅增加本卡迁移、两条不可变触发器及一个租户解析函数。生成的 `IdentityDirectoryDependenciesV1.json` 与固定主线字节相同，差异记录 `catalog-dependencies.diff` 为空。

前端两个 Vitest 文件共 9 项通过。额外的组件用例覆盖已回滚后替换导入方式、文件和版本三个入口，`frontend-spec-final/run.log` 保留结果。`vue-tsc --build --force` 在最终 spec 上退出 0。`vite build` 使用同一套产品文件退出 0，输出见 `vite.log`。本地依赖树检查退出 0，直接运行已安装工具的 Node 入口。

未跑，原因：席位并行。`PGT017_budget_native_start_defers_the_connector_and_rolls_back_the_linked_graph` 的 HTTP 宿主写死端口 `0`，`IdentityDirectoryConfiguredHttp*`、`IdentityDirectoryHttpPostgres*` 有直接动态 HTTP 夹具。SQL Server/SQLite 预算旧后端、全量套件与 OrderPriceCorrection 慢用例均在此次 PostgreSQL 卡范围之外。

## 文件与状态

- 后端新增 `BudgetDraftContractsV1.cs`、`BudgetDraftRulesV1.cs`、`BudgetDraftSourcesV1.cs`、`BudgetDraftStoreV1.cs`、`BudgetDraftOwnerV1.cs` 及 Actual／Import／MasterUse 分部、`BudgetWorkbookV1.cs`、`GlAccountWorkflowOwnerV1.Budget.cs` 与 `BudgetDraftControllerV1.cs`。共享改动为 `SheetPriceWorkbookV1.cs` 固定列参数和 `Program.cs` 注册。
- 持久化新增 `20261206230000_BudgetDraftV1.cs`，更新 `IdentityDirectoryCoreCatalogV1.json`。测试新增 `CP6.Tests/Fin/BudgetDraft*Tests.cs` 四份，扩充 `OwnerPermissionRoutes.cs`。
- 前端新增 `api/fin/budgetDraft.ts`、`BudgetDraftPanel.vue`、`BudgetActualCopyPanel.vue`、消息与恢复模块及两份 Vitest spec，预算编辑页接入新面板。
- PostgreSQL 使用 55440–55443，固定 HTTP 在 55452–55464 的席位范围内。测试完成后先关闭 .NET 生成服务器，再清理本卡 `work/` 下的编译输出及 PostgreSQL 数据目录。原 TRX 与日志保留。
- 本地分支 `codex/wp11-12` 留在 DEV-1 供总控独立复核，后续由总控登记及处置。返还核对时 DEV-2 仍为 WP11-05，INTEGRATION-1 空闲。远端采用待总控复核，真实环境与下游按原依赖边验收。

## R1 上年实际复制另核预算报告授权

总控复核 FAIL 原件为 `D:/CP6-test-artifacts/WP11-12/coord-verify-20261207T010146Z/RECEIPT.md`，唯一阻塞是 [FIN-BUD-01 第 69 行](../../../design-handbook/modules/FIN-BUD-01.md#L69) 的 `bud.report` 在上年实际复制链中缺失。返工接续候选 `ac1012b2a3f2796e8daa063faf448af0472343a5`，固定主线 `fa9ba4094db147442ac9dd23c25921439601b696`。主线旧预算报告控制器使用 `fin-budget:view`，现有预算资源为菜单 622 的 `fin-budget`。R1 在该资源声明独立 `report` 动作，启动种子沿用 GL 专业动作的逐租户幂等声明方式，角色授权由 IAM 办理。普通预算与旧报告继续依据原路由合同。

| 入口 | R1 校验 |
| --- | --- |
| B19 签发、回读上年实际快照 | 签发和快照原件读取先核 `fin-budget:report`、原 GL 查看范围和字段，再取实际事实或原件。 |
| B20 生成及回读映射、B04 附着 | 映射预览经同一实际快照读门。映射原件在查询前经过同一读门。B04 的实际复制分支在命令处理前检查报告动作，随后重新核映射、源 Cut 及既有复制权。 |
| 实际来源草稿的明细、同键重放、异体冲突与原命令查询 | 统一由版本披露检查回到映射及实际原件的读门。当前无报告动作时返回与不存在逐字节同体的 404，先于异体冲突和任何持久化写入。 |
| 权限反射及种子 | 四条实际原件专用路由仍按动词与模板由事务内 Owner 判权，沿用同一个 404 响应过滤器。PostgreSQL 种子覆盖两租户，验证重复执行幂等及角色授予表无新增。 |

回归使用隔离 PostgreSQL、已提交的模拟 GL Cut 与隔离权限上下文，对照缺权、授予、撤权三个阶段。拒绝后核对根计数、头、修订、实际及映射原件的数量和新命令回执。BUD-03 的复制及 BUD-23 的撤权恢复增加本地证据。实际 GL 发布、真实资料和跨域端到端验收继续按上表的原依赖边办理。

### R1 定向验证

证据根目录为 `D:/CP6-test-artifacts/WP11-12/rework-r1-20261207T013946Z`。红态用例 `WP1112_prior_actual_requires_report_on_capture_mapping_attach_and_recovery` 在修复前命中缺权断言，`work/trx/red/run.log:6` 记录入口未给出预期拒绝。候选源码和测试的索引树为 `384213f9f4595a33676d2e65cc851da2f4dae760`。候选预检后逐组执行一次，同一用例转绿，五组共 231 通过、0 失败、0 跳过。

| 组 | 通过／失败／跳过 | TRX 路径及 SHA-256 |
| --- | --- | --- |
| 修复前红态 | 0／1／0 | `work/trx/red/tests.trx` · `c5ac3d6573f4a80037ef37befa9002a54d9c18e643f40c3d6398df9acbd1485b` |
| 预算规则、原生 PostgreSQL、旧预算组及预算反射 | 59／0／0 | `work/trx/budget/tests.trx` · `f76dfc2aeed314c01746c521334bb50bb45a03421a09bd22e9a079264e718833` |
| PGT017 预算 | 36／0／0 | `work/trx/budgetPgt017/tests.trx` · `721c73b9ff818639761473dfc63e5b947ac810e05d68cccfde186d34c00d85bc` |
| 迁移 | 20／0／0 | `work/trx/migrations/tests.trx` · `e046c1547761bec5976e9c9ba1ef483e189c75fcdf4cb394a848b37fa628ce88` |
| 六组权限反射 | 32／0／0 | `work/trx/reflections/tests.trx` · `3b579a59658ad05c88604fc1fbacb4d2df74a8d407b4306b96bbf45eee3f0ba0` |
| 权限及菜单种子 | 84／0／0 | `work/trx/seeds/tests.trx` · `6b7fe9e347c39fc167ff6c0f91079364bf82ab42a974fb6e355d117c939919b6` |

未跑，原因是席位并行。`PGT017_budget_native_start_defers_the_connector_and_rolls_back_the_linked_graph` 写死 HTTP 端口 0，已从预检筛选器排除。Core 目录生成器与前端测试是 R1 的条件项，本轮无迁移及前端改动，沿用总控复核通过的原证据。实际监听为 `127.0.0.1:55440` 和 `127.0.0.1:55452`。编译禁用构建服务器，收尾清理本卡编译输出、临时快照及 PostgreSQL 数据目录。保留原 TRX、日志、哈希表及 `closeout.json`，DEV-1 席位端口收尾无监听。

交付前远端 `main` 已推进至 `ab9a5238354987049b4acd0fc6cb22eb9c04abc7`（#1389，WP11-05）。三方预检发现 `IdentityDirectoryCoreCatalogV1.json` 的迁移登记与 `OwnerPermissionRoutes.cs` 的追加位置冲突，`Program.cs` 可自动合并。两卡的信用与预算权限条目互异。按单卡范围由总控整合两组路由并重生成合并后的 Core 目录，本轮测试证据对应固定基线上的 R1 候选。DEV-1 保留任务分支和席位登记供复核。


## R2 合并 WP11-05 并重生成 Core 审查目录

Main 线 DEV-1 以 `CP6-EXEC` 接续 `codex/wp11-12`。返工起点 `4b485d6a844dbc7f95a9d79f7deb04f217f6da49`，核实远端 `main` 为 `ab9a5238354987049b4acd0fc6cb22eb9c04abc7`（#1389）。开工复核 WP02-10、WP02-13 及拆分余卡 WP02-13b、WP11-04、WP11-08 均为 DONE。DEV-2 的 WP04-14 与本卡定义的互斥资源无交集。

| 路径 | 合并处理 |
| --- | --- |
| `CP6.Tests/OwnerPermissionRoutes.cs` | 追加合并两侧登记，完整保留 `FinBudgetActualReportOwner`、`FinBudgetDraftOwner` 和 `FinCreditOwner`。信用的 `GET /api/fin/credit/v1/policies/effective` 与 `GET /api/fin/credit/v1/bindings/uses` 均保留。 |
| `CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.json` | 合并提交采用主线原件，再用重放两侧迁移得到的生成器输出更新。 |
| `CP6.WebApi/Program.cs` | 自动合并。核对 `BudgetDraftOwnerV1`、`BudgetReportPermissionSeedV1`、`CreditGlRegistryV1` 和 `CreditPolicyOwnerV1` 均在。 |

合并提交 `bdd5dc0979f61294f852aec02751091659012c8c`，树 `a92dd24611b85cc57796af8ca7867f786fc2e45e`。对两个父树的 51 个变更路径核对对象及文件模式，三处重叠逐文件审阅。其他路径均来自对应父树。既有断言、旧预算入口、期间写门、GL 合同与预算过账控制沿各自父树行为。

### Core 目录差异

| 类型 | 相对固定主线的新增对象 |
| --- | --- |
| 迁移记录 | `20261206230000_BudgetDraftV1` |
| 函数 | `cp6_fin_budget_v1.runtime_tenant()`。`nonOwnerAcl` 为空，PUBLIC 无 EXECUTE。 |
| 触发器 | `cp6_fin_budget_v1.originals.budget_originals_immutable`，调用 `cp6_main_owner_v1.immutable()`。 |
| 触发器 | `cp6_fin_budget_v1.revisions.budget_revisions_immutable`，调用 `cp6_main_owner_v1.immutable()`。 |

目录 diff 恰增四条记录，全部逐条等于首轮预算迁移的记录。主线信用迁移及其目录对象保留。生成目录 SHA-256 为 `e5460b9985feb2e5453b1bf41b3e27e67221c966710f15d4be0a745d32c14f38`。生成、主线、R1 及仓内的 `IdentityDirectoryDependenciesV1.json` 字节相等，SHA-256 为 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。

### 最终候选验证

证据根目录为 `D:/CP6-test-artifacts/WP11-12/merge-r2-20261207T020528Z`。生成器在新的 PostgreSQL 18.6 夹具上执行，固定监听 `55440`。最终目录守卫清除 `CP6_CORE_REVIEW_OUTPUT`，用独立夹具复核正式嵌入目录。九个最终验证组在输入树 `e0d9d42384a8644332a5e34f7cb4e7e8437369de` 上各执行一次。首轮枚举因脱敏后理论用例的显示名相同而中止，按测试方法核对跨组重叠后重新枚举。正式测试启动前已复核端口和 280 项入选用例。

| 组 | 通过／失败／跳过 | TRX 路径与 SHA-256 |
| --- | --- | --- |
| Core 生成器，另计 | 1／0／0 | `trx/generator.trx` · `382e3aa0003cb73051ce95d1fb83dde7eaefd412f7cabe9d3155a0105cae9b35` |
| 预算草稿、规则及预算路由 | 19／0／0 | `trx/budgetDraft/tests.trx` · `456968946e7efcce7a2eda469d9161a0a5a69ef6b9393dd4579d83c964143a58` |
| 既有预算组 | 40／0／0 | `trx/budgetExisting/tests.trx` · `640a1fed6e4e90e9364ea9b2fd7a5b6d9f9b3f78c830074c369f6ddd2a032e55` |
| PGT017 预算 | 36／0／0 | `trx/pgt017Budget/tests.trx` · `2e7b89c093e9c20dca1c8df6cc7ac7d7034112ed75b017c8e562a2f25b943c32` |
| 信用政策、信用迁移与信用路由 | 11／0／0 | `trx/creditPolicy/tests.trx` · `a5b89f66853e3403d1c24d4de9b07e23f66f700197ce46b644b998778097e432` |
| Core 守卫 | 5／0／0 | `trx/coreCatalog/tests.trx` · `b55ab4839aba533ecd934a0583b20538a5692d41b85603781fffc25934d7d14a` |
| 身份目录非动态，首轮原件 | 19／14／0 | `trx/identityDirectory/tests.trx` · `a90ddaca8f60ecf4bebe10004af40ff0bda89c9bbc7345d26b52f91aaff978da` |
| 迁移回归 | 20／0／0 | `trx/migrations/tests.trx` · `cba4009a96e1f6376f66a41ec3123baf1a7554ebc998809e9e06bb9c54f4fe43` |
| 六组权限反射 | 32／0／0 | `trx/permissionReflection/tests.trx` · `f6772b3528a0717b9bf32e27b8248bbb8276d0ddefccb0bc3b657111e3e0ea08` |
| 权限及菜单种子 | 84／0／0 | `trx/permissionSeeds/tests.trx` · `d14094d1872f71afa5605014d5b7b577b33c403f728240566e8bd2d22e0390ad` |
| 身份目录授权补足 | 6／0／0 | `trx/identityAuthorization/tests.trx` · `8e1249355665123576fbe7a82ce9f70a7c6209f948104b1933df9e64a4228f78` |
| 身份目录业务函数补足 | 2／0／0 | `trx/identityBusinessFunctions/tests.trx` · `59d30afa1c861aa24cce5676b5ae0aaf6dc6371a41509f09ddfe617d5ed92a07` |
| 身份目录真实 CLI 安装补足 | 1／0／0 | `trx/identityInstallation/tests.trx` · `fe0e9a47838762ebc81f7ce724ec648ceec95b1fc49ec67fdb666d55a929bb1f` |
| 普通身份目录补足 | 5／0／0 | `trx/identityOrdinary/tests.trx` · `add119d9e1db34827443433de6c8b84d7c271b64fa40461f85eab85a30192c90` |

有效验证结果为 280 通过、0 未解决失败、0 跳过。权限反射 32 项和权限及菜单种子 84 项均通过。身份目录首轮将多个 xUnit 集合配置到同一个 PostgreSQL 根目录，后四个集合在 `CurrentPermissionConsumptionPostgreSqlTests.cs:79` 的新目录检查被拦截，14 项未进入测试方法。保留该批次 19 通过、14 夹具失败的 TRX。只对未进入测试方法的 14 项重新预检，四个集合各使用新的独立目录，6＋2＋1＋5 项全部通过。原 19 项及其他通过用例均未重跑。失败发生在本轮夹具启动，固定主线无须同名对照。

TRX 清单 SHA-256 为 `98c338286d4d3d280cfb9fea27697d6351170db936dcb0a6a54b6678daf836ff`。后端验证从 2026-12-07 02:14:53 UTC 至 02:29:20 UTC。前端 `vue-tsc --build --force` 退出 0。类型检查使用合并后的前端输入，后续更新文件为 Core 目录资源和本报告。前端组件行为复用原验证的两份 Vitest 共 9 项成功记录，源文件与前端依赖锁定文件均已比对。

未跑，原因是席位并行。`PGT017_budget_native_start_defers_the_connector_and_rolls_back_the_linked_graph` 使用端口 0。`IdentityDirectoryConfiguredHttpMatrixTests`、`IdentityDirectoryConfiguredHttpPostgresTests` 和 `IdentityDirectoryHttpPostgresTests` 使用动态 HTTP 端口。`WP1105_actual_credit_http_reads_closed_policy_wire_and_hides_original_use_after_permission_change` 断言 HTTP 端口为 55474–55479，超出 DEV-1 分配。信用真实 HTTP 的主线证据见 [WP11-05 交付报告](../WP11-05/DELIVERY.md#最终验证与交付)。全量、SQL Server／SQLite 预算组及非预算调价慢用例在本轮范围外。

PostgreSQL 实际监听 `127.0.0.1:55440`，PGT017 HTTP 实际监听 `127.0.0.1:55452`。运行日志、TRX、监听原件、预检名单与目录差异均保存在本轮证据根。隔离环境使用测试夹具和模拟业务原件。

### 原卡验收及剩余出口

预算头 CAS、批准源快照不变和目标变化使预览失效，见本轮预算草稿组。未知维度、同桶重复、固定导入被动解析和封闭确认由同组规则、反射及隔离 PostgreSQL 用例复核。Vue 差异确认沿用首轮组件证据。本轮原 AC 映射及归属参见上文「原 AC 与剩余出口」。WP11-13 接审批冻结、激活和过账控制，WP11-17 与 WP11-48 接真实 GL 历史及比较，WP14-06、WP14-08、WP14-09 分别接真实闭环、撤权恢复及旧写者切换。实际环境采用保持原卡登记状态。

### R2 自查表 A–G

| 自查项 | 证据 |
| --- | --- |
| A1 | `BudgetDraftPostgreSqlTests.cs:150`、`:283` 的 `WP1112_revoked_or_cross_scope_and_missing_reads_return_identical_errors` 与 `WP1112_prior_actual_requires_report_on_capture_mapping_attach_and_recovery` 覆盖缺失、越界及缺权／撤权的同体拒绝和零写入。 |
| A2 | `BudgetDraftPostgreSqlTests.cs:159` 比较原键未命中与命中不可读的渲染字节，`:283` 覆盖实际原件恢复及动作撤销。 |
| A3 | `BudgetDraftOwnerV1.cs:252`、`:260` 共用版本披露检查，`BudgetDraftOwnerV1.Actual.cs:138` 是实际原件共同读门。证据为上述两个预算 PostgreSQL 用例。 |
| A4 | `OwnerPermissionRoutes.cs:378` 起按动词与模板保留两个预算集合和 `FinCreditOwner`。`BudgetDraftPermissionAttributeTests.cs:14`、`CreditPolicyPermissionAttributeTests.cs:9` 及六组反射核对登记。 |
| B1 | `BudgetDraftControllerV1.cs:15` 使用专业入口。相对固定主线的 `BudgetController.cs`、`BudgetService.cs`、`BudgetGuard.cs`、`JournalEntryService.cs` 对象相同，旧预算组与 PGT017 预算组核对旧调用。 |
| B2 | 旧控制器及 DTO 对象相同，旧 PGT017 确认用例核对原入口。专业确认的封闭 DTO 由 `BudgetDraftPermissionAttributeTests.cs:34` 及首轮复核探针核对。 |
| B3 | N/A，本轮范围是合并登记及生成目录，父树逐文件比较未发现旧入口行为改动。 |
| C1 | `budgetDraftRecovery.ts:32` 通过 `glUuid` 规范化 UUID。首轮 `BudgetEditView.draft.spec.ts:30` 覆盖原命令、预览和版本按值匹配，文件对象已比对。 |
| C2 | `BudgetDraftControllerV1.cs:21` 沿用现有 JSON 转换与严格 DTO。`BudgetDraftPermissionAttributeTests.cs:34` 核对确认入口合同，原兼容入口对象与固定主线相同。 |
| C3 | 首轮 `BudgetEditView.draft.spec.ts:30` 覆盖大小写变体，沿用总控复核的同一前端源码与 Vitest 成功证据。 |
| D1 | `20261206230000_BudgetDraftV1.cs:68` 用 `aclexplode` 处理直接 ACL。`BudgetDraftMigrationPostgreSqlTests.cs:15` 验证 ACL 派生，生成目录的预算函数 `nonOwnerAcl` 为空。 |
| D2 | `BudgetDraftMigrationPostgreSqlTests.cs:59` 核对仅版本读权不可读 `originals`，缺 schema USAGE 不取得权限。 |
| D3 | `BudgetDraftMigrationPostgreSqlTests.cs:49`、`:76` 验证 PUBLIC 和纯成员直接授权为零、合法成员操作与撤组失权。 |
| D4 | `BudgetDraftMigrationPostgreSqlTests.cs:46`、`:79` 验证前滚前后四份历史原件摘要。最新迁移的 Core 目录另经生成器及无生成参数的守卫核对。 |
| E1 | `budgetDraftRecovery.ts:73`、`:84` 绑定原键、原文和 `identityStamp`。复用 `BudgetEditView.draft.spec.ts:76` 的换身份用例。 |
| E2 | `budgetDraftRecovery.ts:107`、`:114` 处理确认回滚的重试和改稿换键。复用 `BudgetEditView.draft.spec.ts:59` 的原体和原键用例。 |
| E3 | `BudgetDraftPanel.vue:214`、`:374` 校验当前请求票据、身份与账套。复用 `BudgetDraftPanel.spec.ts:108` 的撤权后迟到响应场景。 |
| E4 | `BudgetDraftPanel.vue:445`、`:451` 统一使被替换的键失效。入口清单见原自查 E4，复用 `BudgetDraftPanel.spec.ts:123` 的导入方式、受控文件及版本三条组件路径。 |
| E5 | `budgetDraftMessages.ts:53` 映射 `TECHNICAL_RETRY`，`BudgetEditView.draft.spec.ts:59` 区分确认回滚与保留未知原体。复用首轮证据。 |
| E6 | `budgetDraftRecovery.ts:27` 用 `Object.hasOwn` 校验必需字段，原回执表逐项列出缺字段处理。复用 `BudgetEditView.draft.spec.ts:38` 的两侧同缺、单侧缺失与非有限数字验证。 |
| F1 | `BudgetDraftControllerV1.cs:198` 采用 `IamAdministrationV1.cs:67` 的外层事务，`BudgetDraftPostgreSqlTests.cs:63` 的 `WP1112_failed_attach_rolls_back_new_version_and_root_counter_then_retry_can_create_next_version` 核对零残留。 |
| F2 | `BudgetDraftPostgreSqlTests.cs:100` 注入 COMMIT 回包丢失并按原键恢复。`BudgetDraftControllerV1.cs:198` 继续经 `IamAdministrationV1.cs:54` 处理 40001 整笔重试，双连接用例见 `BudgetDraftPostgreSqlTests.cs:30`。 |
| F3 | `BudgetDraftPostgreSqlTests.cs:481` 的 `WP1112_second_center_batch_failure_rolls_back_the_entire_import` 验证第二批失败整笔回滚，原键重试产出 65 行。 |
| G1 | `DELIVERY.md:36` 映射原 AC。复查直接依赖位于 `task-definitions.json:22406`、`:31119`、`:31741`、`:32151`，分别为 WP11-13、WP14-06、WP14-08、WP14-09。 |
| G2 | `BudgetDraftControllerV1.cs:16` 为预算合同消费者。`DELIVERY.md:27` 起列出 FM、期间、FILE 和 GL 模拟范围，历史发布及真实采用留在原依赖边。 |

### 分支、席位与收尾

R2 追加提交只更新 Core 审查目录和本报告。任务分支留在本地，远端同名分支仍为 `ac1012b2a3f2796e8daa063faf448af0472343a5`。工作区保留给总控复核，DEV-1 继续登记 `CP6:WP11-12`。本轮编译全部禁用构建服务器，收尾 `dotnet build-server shutdown` 退出 0。已清理本轮编译输出、临时目录和隔离 PostgreSQL 数据，收尾检查 DEV-1 分配端口无监听。

## 同 PR 登记与复核裁定

产品候选 `c1cb5bdb89a7ab4adf52917f4a583917c80dc1d8`，树 `30482a7778a4856c903dc6452c2bc47d7a7cb5c1`；总控已建立 Draft [PR #1390](https://github.com/GTX537/CP6/pull/1390) 并登记席位。本节与卡级 DONE 为同一 PR 的候选登记。只有 #1390 合并至受保护 `main`，且总控核实远端同时包含产品候选与本次台账提交后，本登记才生效；当前不表示远端已采用、目标验收通过或已部署。

| 轮次 | 结论与原件 |
| --- | --- |
| 总控独立复核 | **FAIL**。候选后端 267 通过、0 失败；独立探针 2 通过、1 失败。唯一阻塞为上年实际复制缺少 FIN-BUD-01 的独立预算报告授权。原件：`D:/CP6-test-artifacts/WP11-12/coord-verify-20261207T010146Z/RECEIPT.md`。 |
| R1 返工与验证 | `fin-budget` 声明独立 `report` 动作，上年实际复制链先核授权，缺权／撤权同体 404 且零写入。回归修复前 0/1、修复后通过；预算 59、PGT017 预算 36、迁移 20、权限反射 32、种子 84，均 0 失败。原件：`D:/CP6-test-artifacts/WP11-12/rework-r1-20261207T013946Z/`；返工卡：`D:/CP6-test-artifacts/WP11-12/WP11-12-REWORK-R1-CARD-20261207.md`。 |
| R1 总控直接复核 | 总控直接审查 R1 增量差异，裁定 **PASS**；依据 `D:/CP6-test-artifacts/WP11-12/WP11-12-LEDGER-CARD-20261207.md` 和上述返工卡。未记录精确复核时刻，台账核对时刻不是复核发生时刻。 |
| R2 合并与总控核对 | 合并 `main@ab9a5238`，预算和信用两侧路由及注册均保留。生成的 Core 目录相对主线仅增本迁移四个对象，依赖目录字节一致；总控核对 **PASS**。原件：`D:/CP6-test-artifacts/WP11-12/merge-r2-20261207T020528Z/`；依据 `D:/CP6-test-artifacts/WP11-12/WP11-12-MERGE-R2-CARD-20261207.md` 和台账卡。R2 有效 280/0；首轮 14 项夹具失败及隔离补跑如上节所述。 |

所属目标 FIN-BUD-01 仍为 `PLANNED`；24 项原 AC 和两项 OPS-IF-034 修订运行场景均保持 `NOT_RUN`。本卡局部证据不替代完整目标验收。四条直接依赖边 WP11-13、WP14-06、WP14-08、WP14-09，以及 WP11-17 的 GL 历史和 WP11-48 的实际比较，按 `roadmap.json` 所属目标 `completion_audit` 和上文「原 AC 与剩余出口」逐条归属；本 PR 不新增卡定义。

## 有效时间与迁移登记

各轮取 `launch.ps1` 最后写入 UTC 至 `run.done` 内容中完成 UTC 的差，不计轮间等待、总控复核或本次台账工作：

| 轮次 | 依据目录 | 起点 UTC | 终点 UTC | 秒数 |
| --- | --- | --- | --- | ---: |
| 首轮 | `D:/CP6-test-artifacts/WP11-12/dispatch-20261206/` | `2026-12-06T23:36:36.9681405Z` | `2026-12-07T01:00:01.3087054Z` | 5004.341 |
| R1 | `D:/CP6-test-artifacts/WP11-12/rework-r1-dispatch-20261207/` | `2026-12-07T01:36:51.6162938Z` | `2026-12-07T02:02:21.0189871Z` | 1529.403 |
| R2 | `D:/CP6-test-artifacts/WP11-12/merge-r2-dispatch-20261207/` | `2026-12-07T02:03:09.7134995Z` | `2026-12-07T02:33:51.1398770Z` | 1841.426 |
| 合计 | 原值相加后保留毫秒 | | | **8375.170** |

台账卡约数为 8374 秒；上表按原始时间戳重算。M 卡预算 14400 秒，未超预算，新增缓冲 0 秒。直接前置 WP02-10、WP02-13、WP11-04、WP11-08 及递归前置与拆分余卡共 30 项均为 DONE；四项直接前置及 WP02-13b 的远端包含关系已对照 `origin/main@ab9a5238` 核验。

新增前滚迁移 `20261206230000_BudgetDraftV1`，迁移验证原件为 `D:/CP6-test-artifacts/WP11-12/merge-r2-20261207T020528Z/trx/migrations/tests.trx`。按生成器更新 `IdentityDirectoryCoreCatalogV1.json`，相对主线仅增加本迁移四个目录对象；新增权限种子 `BudgetReportPermissionSeedV1` 声明 `fin-budget:report`。隔离 PostgreSQL 验证不表示真实业务库已经迁移。
