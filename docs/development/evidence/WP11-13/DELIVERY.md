# WP11-13 预算审批、独立激活与过账额度门

基线：`origin/main@9d993db50cd0162283250a954805d5678d2d6bc8`，`codex/wp11-13`，Windows DEV-4。前置 WP02-10、WP02-13（含 WP02-13b）、WP11-12、WP12-07 已 DONE；WP12-12 已合入 #1459。本文是隔离验收记录，不是生产批准。服务身份、账套、政策、权限、主数据及授权原件在本机 PostgreSQL 18 中使用合成数据，审批使用真实 Workflow 内核与接收器。业务服务间传输用隔离适配器，未签发真实服务身份。

## 范围与决定点

| 原范围 | 交付及验证 |
| --- | --- |
| 完整 Submission、makers、决定 Inbox、独立 ActivationRequest 和 receipt | `BudgetDraftOwnerV1.Approval.cs:105` 验当前版本、期间、专业主数据、政策、桶及原分解，按版本收集所有 maker，推进 CAS，冻结替代头、全部明细、精度、原权重、快照摘要及新 round，与 Outbox 和原结果一并提交。准确身份是 `Main Finance / A5_Budget / BUDGET_VERSION`。I0 保存入站字节，I1 核对原决定、绑定、摘要、审批人、代理与 SOD。批准不触碰激活头。 |
| 唯一 Active、旧 round、终态、撤权及原键 | `BudgetDraftOwnerV1.Activation.cs:53` 使用准确 submissionId、decisionId、expectedRv、replaces。只取已提交事实，复核当前读权与 activate、版本、期间、主数据及政策；锁根后核撤回、既有回执、被替代头。以不可变激活记录和含 NULL 的唯一前驱约束形成单链，不覆盖旧版。拒绝/撤回可记应用结果，不生效；迟到批准记 STALE。旧原键按 actor、账套、路由、对象历史再授权，保留原 receiptId 和时间。 |
| 显式 REQUIRED/NOT_APPLICABLE，普通、自动、逆向和政策写者 | `JournalEntryService.cs` 三个实际置账点都进 `BudgetPostingGuardV1.Check`。代工和普通 `AutoVoucherEngine.cs:103` 已委托同一实现。仅对原生预算政策头已登记或已有激活的租户启用；旧表没有账套，不以“仅有一本账”推断。未登记手工仍走原 `BudgetGuard`，未登记自动与红冲沿用基线。已登记时旧送审、独立旧激活和旧批准回调不能切换 Active。 |
| 正例：批准后独立生效、两版争头 | `WP1113_approval_does_not_activate_and_lost_commit_reply_returns_the_same_receipt`、`WP1113_two_approved_versions_compete_for_one_active_head_loser_is_412`。提交丢回复用原命令，一成一 412。 |
| 正例：余额 100 并发 60 | `WP1113_two_automatic_sixties_compete_for_one_hundred_and_only_a_real_mirror_releases_it`。真实两连接自动过账一成一拒；伪负向拒绝，原镜像提交后释放。 |
| 反例：自动过账不能豁免 | `WP1113_registered_automatic_post_with_unknown_mapping_never_takes_legacy_bypass`，另测缺政策、缺 Active、原件显式 NA 和多行合并。 |
| 反例：旧回调不能直接激活、政策不能锁外改变 | `WP1113_legacy_callback_cannot_activate_after_registration_and_NA_requires_the_original_policy`。已登记旧回调保留原状态。`FinancePolicyOwnerV1` 原写门 SHARE ROW EXCLUSIVE 与读取方 SHARE 使用同一 controls 表锁，保持到外层事务结束。 |

## 适配和限制

- 普通过账先过会计期间门及原有银行门。注册读锁与预算政策头写入互斥。旧科目精确匹配 `legacy_gl_decisions`、源行摘要与 `legacy_gl_candidates`、FM 生效段；跨账套、缺映射、不明维度不推测。政策必须是同一账套、日期、币种和事件的唯一已发布原件，事件键约定为 `LEGACY_GL_<VoucherSource 的英文大写名>`，例如 `LEGACY_GL_AP`、`LEGACY_GL_MANUAL`、`LEGACY_GL_REVERSAL`。校验专业发布原件与引用摘要及唯一预算要求。实装发布和账套登记须由各自 Owner 完成。
- REQUIRED 在锁根后读取激活头、日历、同期间或累计历史，按原票及实际镜像各自日期计量，保留 Reversed 原票。借贷按费用/收入方向和同桶净额计算，整数 8 位精度；WARN 保留证据，BLOCK 超额拒绝。旧票缺可证的专业中心/成本对象绑定时不把未知维度降级为 ALL。账上实际来自 GL 原票，不以 postings 当第二主账。
- `BudgetApprovalGateV1` 采用与期间门相同的事务本地登记；保存点回滚同时撤销登记和根锁。激活、撤回、应用与额度改变时用根的 MVCC 写入推进并发围栏，不改变逻辑版号。业务与 journal、回执、出站由外层事务提交。预算 HTTP 写使用 IAM Serializable；已知中止按原键重进，提交未知只回原查询路径。过账参加者不在外层 UoW 内单独重试。
- `Program.cs` 追加证据、事实接收器和默认关闭的五路预算 transport/worker。固定服务 URI 为 `/internal/finance-budget/approval-results/v2` 和 `/internal/finance-budget/approval-application-streams/`。原服务令牌授权、Tenant、当前登记、精确 Subject 和读写权保留。预算权限声明只增加菜单动作，不发角色授权。接口豁免按动词与模板登记；不更改其他 Owner 的授权或原断言。
- 预算页分列审批、应用和当前生效版。版本上下文与审批响应必须同账套票据、同版本 ID、同 RV。按钮冻结送审、撤回、独立激活、记录拒绝和改稿；已批准版本可复制。未知状态同步保留原身份、原键、原正文和 RV，换身份清除。恢复查询不自动重发。切换账套、方案、版、导入预览或修改说明会使已确认回滚的旧意图失效。

## OA 封闭名单和授权记录

首次停工发现回执登记和原件核对缺失，AUTH-1 扩准回执侧。第二次停工发现申请决定投递租约时还有独立名单，AUTH-2 扩准投递和对应 C# 封闭名单。两次均未重置预算，非返工。

原五方 F5 = `Main.Wms.ToolDisposition.v1`、`Main.Plm.ControlledDocument.v1`、`Main.Plm.RequirementSet.v1`、`Main.Plm.EngineeringIteration.v1`、`Main.Wms.LocationRuleProposal.v1`。F6 = F5 + `Finance GL`；B = `Main Finance`。下表各自只追加 B，未把 Finance GL 补到决定投递的 F5。

| 对象 | 原 → 新 | C# 位置 |
| --- | --- | --- |
| `cp6_approval_receipt_v2.registrations.registrations_owner_check` | F6 → F6+B | `ApprovalReceiptIngestionV2.Service`、`ApprovalBusinessProfileV2.For` |
| `cp6_approval_receipt_v2.subject_grants.subject_grants_owner_check` | F6 → F6+B | `ApprovalReceiptIngestionV2.Subject` 的原精确匹配继续适用，未另开通道 |
| `cp6_approval_receipt_v2.complete()` | F6 → F6+B | `ApprovalBusinessProfileV2.FactText`、`ApplicationUnit`、`ApprovalReceiptIngestionV2.ReceiveAsync`。只加预算已提交原件核验，应用单元使用精确 subjectId。补链复用 `ApprovalReceiptRecoveryV2`，未修改该文件。 |
| `cp6_approval_delivery_v2.validate()` | F5 → F5+B | `ApprovalDecisionDeliveryV2` 复用 `ApprovalBusinessProfileV2.For` 的固定路由及事实表，不更改租约或 Outbox 逻辑。 |
| OA 本地参与者 | F6 → F6+B | `ApprovalBusinessEvidenceV2` 的 Intake、Decision、ConnectorResumePolicy、Requirements、Withdrawal；`ApprovalBusinessProfileV2` 的 Owner、Subject、BizType、schema、路由。 |
| 既有回执与撤回共用投递器 | 工装、Finance GL → 工装、Finance GL、B | `ToolApplicationDeliveryV2`、`ToolWithdrawalDeliveryV1` 构造器的生产方白名单和一一对应的固定 schema/撤回身份。送审走 `ToolApprovalDeliveryV1` 的 Profile 映射。 |

`20261216150000_BudgetApprovalV1.cs` 为唯一新增 Core 迁移。保留旧函数体、CHECK 及触发器绑定；没有新增触发器。隔离 Down 仅允许无预算新原件的场景，拒绝舍弃已入账历史。旧六方登记摘要、两条 CHECK 去除新增值、两个函数体去除新增分支后逐字比较，Down 再逐一核对。按直接持有原件 ACL 与 schema USAGE 分配，纯成员撤组失权。目录生成器输出相对原目录只改两个 OA 函数摘要、新增六个预算函数和迁移 ID；身份依赖 SHA-256 保持 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。

## FIN-BUD-01 原 AC 对照

本卡以 WP11-13 三项 scope 为边界，不把 WP11-12 已交付功能、后续历史比较、跨域演练或生产资格重记为本卡完成。用例前缀 WP1112 表示前置回归，WP1113 表示本卡探针。

| AC | 结论及证据 |
| --- | --- |
| BUD-01 | 前置回归：WP1112_second_command 唯一预算根。 |
| BUD-02 | 前置回归：WP1112_distinct_buckets 同一 RV 竞争和历史。 |
| BUD-03 | 前置回归：WP1112_an_approved_snapshot、WP1112_prior_actual。精确历史目录留 WP11-48。 |
| BUD-04 | WP1112_even、manual_and_seasonal 验分解；送审重算明细，快照包含原 spreadInput、算法、期间金额。不把实际 EVEN 浏览器场景称为另跑 SEASONAL 全链。 |
| BUD-05 | 前置回归：精度、权重、期间完整性及未知维度；送审复核全部当前选择。 |
| BUD-06 | 前置回归：WP1112_import_preserves、PGT017_budget_valid_workbook。 |
| BUD-07 | 前置回归：WP1112_second_center_batch_failure 和重复桶整批回滚。 |
| BUD-08 | 前置回归：丢回包原键、当前权、封闭确认 DTO；本卡另测送审与应用原件。旧环境切换留 WP14-09。 |
| BUD-09 | 前置回归：WP1112_import_preserves 未列明细原样保留。 |
| BUD-10 | WP1113_approval_does_not_activate、WP1113_actual_browser。批准时 NOT_APPLIED，明确执行后 APPLIED。 |
| BUD-11 | WP1113_pending_is_frozen：冻结期间不可改，撤回后迟到批准 STALE，不动生效版。拒绝、撤回后仅修订命令可创建新稿，重提新 round；已送审原件不得废弃。 |
| BUD-12 | WP1113_two_approved_versions 同一前驱竞争，结果 200、412，唯一激活头。 |
| BUD-13 | 审批核 maker、starter、委托人和办理人；激活复核当前动作。现有 App_decision_delegated_vote 和本卡撤权读门用例；未单独运行预算代理自审浏览器场景。 |
| BUD-14 | WP1113_approval_does_not_activate：外层回滚不留激活；提交丢回复查同一 receipt 和时间。 |
| BUD-15 | 比较、历史 cut 及方差方向留 WP11-48。本卡只在过账门保留原票及已过账镜像的净影响。 |
| BUD-16 | `BudgetApprovalGateV1.ValidateBuckets` 拒同桶、同级交叉；运行不接受不明维度或多义映射。没有为未登记真实成本对象源伪造准确身份。 |
| BUD-17 | 历史比较 UNBUDGETED 留 WP11-48；本卡 REQUIRED 没有可证额度时不放行。 |
| BUD-18 | 比较端零预算、缺预算与比率留 WP11-48。 |
| BUD-19 | WP1113_two_automatic_sixties 及 R2 B03：剩 100 双 60 只有一笔入账，YTD 补记逐期核对到年末，同桶先合并，预检不是凭证。 |
| BUD-20 | WP1113_registered_automatic_post、WP1113_legacy_callback 及 R2 B02：自动与手工必须取政策，NA 保存原政策引用；真实镜像经同一门。R3 补齐收付款、外注五类已登记原件和正向过账，见 R3 事件表。 |
| BUD-21 | R2 B03/B04：当前守门按原票与镜像各自的记账期计量，不支持对镜像再次发起红冲。历史比较归 WP11-48，未改变旧红冲凭证日期约定。 |
| BUD-22 | 未登记保持原逻辑；已登记但旧账套不可证时拒绝新效果，WP1113_registered_automatic_post。真实迁移演练留 WP14-09。 |
| BUD-23 | 预算页身份、请求代次和账套票据；BudgetDraftPanel.spec 撤权迟到响应和刷新原键；跨域撤权演练留 WP14-08。 |
| BUD-24 | WP1113_budget_profile_is_exact 拒绝 BUDGET_CONTROL 与普通内容审批混用。没有提供用版本批准关闭控制的命令，不声称已实装独立退休控制流程。 |

## 原结果和故障分类

| 位置 | 核对 | 缺字段处理 |
| --- | --- | --- |
| `budgetDraftRecovery.ts` | 本地身份 stamp、账套、route、command、root、version、预期 RV/修订和响应；送审核下一版，撤回核原 submission，激活核 decision、receipt、真实应用时间 | 使用 Object.hasOwn、规范 UUID、正整数修订和非空 RV；任一侧必需值缺失、空串、null、无效时间或两侧同缺均不能清 UNKNOWN。 |
| `BudgetDraftPanel.vue` | 发请求前同步存储，同 stamp 刷新先查询，错票、迟到、撤权时不写当前画面。显式 TECHNICAL_RETRY 才允许同体重试，重试前重置在途标志。 | 版本上下文与审批回读缺身份或 RV 不展示。状态拒绝与已写入业务拒绝分开，回滚拒绝不伪造成功回执。 |
| OA 到预算及回执返回 | 精确租户、环境、服务、业务方、提交、Subject、决定、原载荷、摘要、流、前驱，链页、登记和入站共用 Profile | 202 不等于业务生效；不符就拒绝或留冲突。真实缺口保留，按原流补链。 |

## 直接后继与未覆盖

| 依赖边 | 剩余出口 |
| --- | --- |
| WP11-16 | 新 GL 全 Plan 逐腿过账采用预算最终门，不由本卡代替新 GL 完成。 |
| WP11-48 | 历史 GL 正反原件、准确知识 cut、映射、政策与完整比较。 |
| WP14-06 | 财务整体链路、真实集成环境的结算、退货、纠正和关账。 |
| WP14-08 | 跨域撤权、未知结果与迟到恢复演练。 |
| WP14-09 | 存量账套确认、旧写者切换、前向迁移和兼容回退演练。 |

未连接真实库、未运行 Actions、未部署或切换生产写者。真实服务配置、专业资格、历史对象映射由相应 Owner 交付。未运行的动态端口或异构数据库用例不列为通过。

## 受影响验证、红转绿及复现

证据根：`D:/CP6-test-artifacts/WP11-13/exec-20261216T145622Z/`。下表路径相对此根。基线代码不含预算准入，`red-route2` 原因分别是 BUSINESS_EVIDENCE_OWNER_UNAVAILABLE 和投递函数没有 Main Finance。首次 `red-route` 因 PowerShell 转发 MSBuild 冒号参数错误退出，修正为斜线参数后重跑，未记测试。目录重放采用 PostgreSQL 18，DEV-4 端口 55952，Vite 55961，Main 55962–55999。各步均经 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP11-13-<步骤> <命令...>`；单步限时 1800 秒（前端 1200），`work/run.ps1` 显式设置 DOTNET_ROOT，禁用构建服务器，每组独立先 list 后 test。

| 阶段 | 通过/失败/跳过 | 相对路径及 SHA-256 |
| --- | --- | --- |
| red-route2 | 0/2/0 | `red-route2/tests.trx` · `da307f9ea89ff4a994d4a027e3d0b44338c8717d5919f6082807e7afb88fe790` |
| approval1 | 8/5/1 | `approval1/tests.trx` · `77446137777e873fccf1a46ac686add1660d14b383c41edbf76b1bc8811a5747` |
| approval2 | 15/0/0 | `approval2/tests.trx` · `3756f7152a48092e46e02b0fbc9e9f958730bef6be83f4dab86fa6b2100d7cdf` |
| catalog1 | 1/0/0 | `catalog1/tests.trx` · `79fc9e5bd1972f803d43c858841cbbb8e78bef5d4a0da273f0ef86e4838fbfcb` |
| final-gates | 48/16/0 | `final-gates/tests.trx` · `94bc1074d63a94e7494cf16f5bd13320263269c4c40a7272b23cce794e98b7bb` |
| final-fin | 118/0/0 | `final-fin/tests.trx` · `23cd88ce6831ed47da45e4c490e0ccc60bbebe41b28a053fc611a51a594a1ef1` |
| final-oa | 48/0/0 | `final-oa/tests.trx` · `4a3d660eb368c67de30574c0bc5816ace717d5e8c13c68ad7b84feb67f86a937` |
| final-budget | 16/0/0 | `final-budget/tests.trx` · `7c358b14e898fdcf2b549d012d4488a70b98531aaffee08bf0d22b11a27d24f7` |
| final-probes | 2/0/0 | `final-probes/tests.trx` · `0c6325b046f1c7e663b92b4678c612cb7ff33281f08ab77804cd9ae95c728670` |
| adjacent-down | 1/0/0 | `adjacent-down/tests.trx` · `355194d72cb53802d89f60a0d6ec353fe2b43999937f3a5ec328760519ded1ae` |

最终 231 个不同 .NET 测试名通过，含本卡 19 项；各候选 TRX 中同名去重（WP1115 服务路由同时落在 OA 与权限组，Down 针对测试定位修改复验）。汇总只计算完成的绿色结果，不计跳过、失败和目录生成步骤。

- `approval1` 的自动过账在没有准确账套绑定时错误成功。另四项是夹具更新已终态租约、伪造身份未同步改 Subject、旧科目对照排序规则和重复读取 ACK 的 JSON 类型；改为精确待验证行、同步投递身份、显式排序与读取已提交事实。Chrome 在该轮尚未启用，单列跳过。`approval2` 含浏览器全部通过。
- 目录生成按 MAIN-HEALTH-05 R2 执行。清除输出变量后，`final-gates` 的 `Reviewed_catalog_matches_packaged_migrations`、`Identity_dependencies_match_the_reviewed_definitions` 与权限门均通过。该组另一个夹具不能复用同一 PostgreSQL 根，16 项在初始化阶段全部报相同的 owner root must be new；改用新目录 `final-budget` 单跑，未弱化夹具或断言。
- `final-fin` 覆盖 Budget、JournalEntry、审核与红冲、AutoVoucher、预算回调、PGT017 旧预算以及 W699 财务政策；`final-oa` 覆盖 WP1115 原 GL、OA intake/决定/投递/回执/补链。按变更影响不跑全量。SQL Server、SQLite 及要求 0/动态监听的 App_intake/receipt HTTP、Decision_delivery/Receipt_recovery TLS、PGT017_budget_native_start_defers 等不执行，不算作通过。没有触发生产服务。
- Chrome 实测：`final-budget/oa.png`、`before.png`、`active.png`。实际 Main HTTP 预算回读、一次 POST activate 200 与生效后回读见 `final-budget/result.json`，SHA-256 `5ca801ad86d0932bb365f4768c2dda506baba3e15a8630479bc50d704231a678`。浏览器验证 OA 收件页与批准后独立激活；投票动作经真实服务，不把它称为浏览器审批投票。
- 前端：`node node_modules/vitest/vitest.mjs run src/views/fin/BudgetDraftPanel.spec.ts` 先 5 通过、2 失败（缺送审入口、激活回执不识别）。加 `src/views/fin/BudgetEditView.draft.spec.ts` 后 11 通过；`node node_modules/vue-tsc/bin/vue-tsc.js --build --force` 退出 0。`web-red.log` 哈希 `4257ffd6074c879a9ac945fb7c1b196eca8ca0d82022ad39fd2fd1a0f92c779e`，`web-green1.log` 哈希 `f30c4c8d92610f834c0724f20f4ed4e20f38fc4e3550a8be606fb5b9e8aaa880`。
- 产品和首批测试树 `c606ce70c60dee325a30277785d8e9f435222603`。最终报告前树 `138c3fa10ab5beb67beb1063a6fb79dceb49144c`，差异仅为两个测试文件：补充双序锁和重叠桶，以及把 Down 的目标前版改为动态相邻迁移。仅重跑这三个用例。其余产品和既有回归输入未变。
- 本机复现从仓根运行 `pwsh -NoProfile -File <证据根>/work/run.ps1 <新步骤名> '<筛选>' -Build`。脚本对每次 dotnet 调用单独持锁；同一构建后续组省略 -Build。生成目录另传 -Generate 并只选 Reviewed_catalog，用全新目录单独验证两个目录门。原始清单在各组 `list.log`，不得复用已存在的输出目录或在未分配的席位直接使用本机端口。候选筛选如下：

```text
red-route2 : FullyQualifiedName~BudgetApprovalMigrationPostgreSqlTests
approval1 / approval2 : FullyQualifiedName~WP1113
catalog1 : FullyQualifiedName~IdentityDirectoryCoreCatalogPostgresTests.Reviewed_catalog_matches_packaged_migrations
final-gates : FullyQualifiedName~WP1113|FullyQualifiedName~IdentityDirectoryCoreCatalogPostgresTests.Reviewed_catalog_matches_packaged_migrations|FullyQualifiedName~IdentityDirectoryCoreCatalogPostgresTests.Identity_dependencies_match_the_reviewed_definitions|FullyQualifiedName~Fin.BudgetDraftPermissionAttributeTests|FullyQualifiedName~Fin.GlJournalPermissionAttributeTests|FullyQualifiedName~OawfPermissionAttributeTests|FullyQualifiedName~OawfPermissionSeedTests|FullyQualifiedName~ErpPermissionAttributeTests|FullyQualifiedName~ErpPermissionSeedTests|FullyQualifiedName~WmsPermissionAttributeTests|FullyQualifiedName~MesPermissionAttributeTests|FullyQualifiedName~MesPermissionSeedTests
final-fin : (FullyQualifiedName~Fin.Budget|FullyQualifiedName~Fin.JournalEntryServiceTests|FullyQualifiedName~Fin.JournalApprovalIntegrationTests|FullyQualifiedName~Fin.JournalReversalTests|FullyQualifiedName~Fin.AutoVoucherEngineTests|FullyQualifiedName~PGT017_budget_|FullyQualifiedName~W699_native_finance_policy|FullyQualifiedName~WP1112_)&FullyQualifiedName!~SqlServer&FullyQualifiedName!~Sqlite&FullyQualifiedName!~WP1113&FullyQualifiedName!~BudgetDraftPermissionAttributeTests&FullyQualifiedName!~PGT017_budget_native_start_defers
final-oa : (FullyQualifiedName~WP1115_|FullyQualifiedName~App_receipt_|FullyQualifiedName~App_intake_|FullyQualifiedName~App_decision_|FullyQualifiedName~Decision_delivery_|FullyQualifiedName~Receipt_recovery_)&FullyQualifiedName!~_http&FullyQualifiedName!~_tls&FullyQualifiedName!~_c02
final-budget : FullyQualifiedName~WP1113&FullyQualifiedName!~WP1113_participants_reverse_order&FullyQualifiedName!~WP1113_intersecting_equal_specificity&FullyQualifiedName!~BudgetDraftPermissionAttributeTests
final-probes : FullyQualifiedName~WP1113_participants_reverse_order|FullyQualifiedName~WP1113_intersecting_equal_specificity
adjacent-down : FullyQualifiedName~WP1113_original_OA_routes_grants_and_receipt_proof_survive_forward_and_down
```

## A–H 自查表

命名以仓内文件为准。P = `CP6.Tests/Erp/BudgetApprovalProbesPostgreSqlTests.cs`，A = `CP6.Tests/Erp/BudgetApprovalPostgreSqlTests.cs`，J = `CP6.Tests/Erp/BudgetPostingPostgreSqlTests.cs`，M = `CP6.Tests/Fin/BudgetApprovalMigrationPostgreSqlTests.cs`。红态仅指实际运行过的失败；未对每个绿例单独反向修改产品制造失败。

| 项 | 对照与证据 |
| --- | --- |
| A1 | P:31 `WP1113_missing_children_and_existing_revoked_approval_have_identical_404_bytes`，缺版本/跨账套、角色不可读、错误环境及无 view，比较过滤器实际状态码和序列化正文。WP1112_revoked_or_cross_scope 补字段撤权。 |
| A2 | `BudgetDraftOwnerV1.cs:249`、:262，P:31 缺原键与命中但非本人同体。未单独做耗时统计。 |
| A3 | `BudgetDraftOwnerV1.Approval.cs:74` 复用普通 Detail、Open、RequireVersionDisclosure；菜单、角色、字段权不另行简化。 |
| A4 | `OwnerPermissionRoutes.cs` 按动词/模板扩展，`BudgetDraftPermissionAttributeTests.cs:15` 和 WP1112_budget_routes；未放宽通用豁免。 |
| B1 | `BudgetPostingGuardV1.cs:88` 登记后才核政策和映射；`BudgetService.cs` 旧入口用同一登记门。旧自动/回调基线与 J:71 已登记反例分开。 |
| B2 | N/A：没有改变旧请求 DTO 或宽化旧解析入口。新增三个独立封闭 DTO；沿用 WP1112_confirm 的未知字段 400 反例，未另启旧程序逐字节重放。 |
| B3 | J:71、A:349，注册后阻止旧回调激活和自动绕行，依据原卡反例；真实旧写者切换不在本卡。 |
| C1 | `BudgetDraftRulesV1.cs:43`、`BudgetDraftOwnerV1.Activation.cs:53` 头按 Guid 字节绑定，前端用 glUuid。 |
| C2 | M:15，Subject、业务方、固定用途精确匹配，继续使用 OA 原 wire 校验及封闭 DTO。 |
| C3 | J:71 大写 D 格式旧回调；BudgetDraftPanel.spec 激活版本大写值，WP1112_confirm 输入大写 Guid。 |
| D1 | M:41 迁移前创建真实组和纯成员，逐对象按原件直接 ACL 与原 schema USAGE 分配。 |
| D2 | M:41 仅版本读者读不到回执，写组可读写但无 UPDATE。 |
| D3 | M:41 检查 PUBLIC、默认 ACL 及纯成员直接授权，撤组后失权。 |
| D4 | M:41 旧登记行 SHA、去新增值后的两项 CHECK 和去新增分支后的原函数全文、隔离 Down。原迁移不变，未添加或重绑触发器。 |
| E1 | `budgetDraftRecovery.ts:105`，原键、命令体、RV、账套和身份绑定后先存再发。 |
| E2 | `budgetDraftRecovery.ts:128`、:136，确认回滚同体重试，重试前先标在途。 |
| E3 | `BudgetDraftPanel.vue:463`、:503，核请求代次、当前票据和身份。撤权丢迟到响应。 |
| E4 | `BudgetDraftPanel.vue:493`、:501，`budgetDraftRecovery.ts:143`。改稿/换票清已回滚键，未决不换键；组件实际切版与刷新用例。 |
| E5 | `BudgetDraftPanel.vue:467`、`budgetDraftMessages.ts`。已提交拒绝、等待和回滚错误分开，不把 409 当已生效。 |
| E6 | `budgetDraftRecovery.ts:32`。WP1113 激活回执逐字段匹配用例覆盖双侧缺、单缺、空、错值、无时间。 |
| F1 | A:370 回滚后同键重做、J:117 任一额度失败不留下凭证或预算证据。 |
| F2 | A:370 注入 COMMIT 回复丢失。HTTP 经 IAM 整笔重入，预算命令另识别 40P01；入站重用已知中止重试。未额外注入独立的真实死锁环。 |
| F3 | J:117 多桶及拆行同桶失败，WP1112_second_center_batch_failure 导入回归。 |
| G1 | 本报告剩余出口逐一对应 task-definitions 的五条后继边。 |
| G2 | 本卡实际消费 WP12-07 并在三种过账路径采用守门；未将 WP11-16 的后续新 GL 采用算作本卡通过。 |
| H1 | P:180 `WP1113_cut_on_second_connection_does_not_import_a_later_committed_fact`，P:196 `WP1113_uncommitted_decision_in_a_released_savepoint_cannot_authorize_activation`，保存点释放前后均不可授权，旧快照不补入新事实。 |
| H2 | P:31 `WP1113_missing_children_and_existing_revoked_approval_have_identical_404_bytes`，不以空键或原件存在性泄露。 |
| H3 | P:77 `WP1113_root_lock_is_single_and_savepoint_rollback_forgets_it`，同根两次计一次，回滚保存点后重取。另见 P:95 的双序参加者计数和政策写者互斥。 |
| H4 | P:220 `WP1113_pending_is_frozen_and_late_approval_cannot_replace_active_after_withdrawal`，同修订异对象 RV 412。 |
| H5 | M:15、M:41 身份与迁移先红后绿；A:404 `WP1113_rejected_decision_second_receipt_first_recovers_the_exact_chain` 后版先到，经实际回执接收和恢复补齐。P:248 租户、未登记、GL 冒用、缺原件。 |
| H6 | P:160 等级重叠和重复桶、J:117 `WP1113_second_bucket_or_split_debit_exceeds_limit_and_neither_evidence_nor_voucher_survives`，J:153 `WP1113_two_automatic_sixties_compete_for_one_hundred_and_only_a_real_mirror_releases_it`。额度只取一次 GL 原票与实际镜像，不再叠加证据索引；没有第二份异步余额目录。 |
| H7 | N/A，CODE 卡。 |

## 12-16 附加自查

| 项 | 证据 |
| --- | --- |
| 1 保存点与暂存 | P:77、:95、:180、:196、A:370。保存点后回滚重取，释放但外层未提交不能应用，外层回滚不留原件。审批命令结果额外校验事务可见性，没有内存成功标志。 |
| 2 跨 Owner 引用 | M:15、P:248、A:404，原 wire 验证 Scope、Subject、policy、payloadDigest、decision、回执前驱；前端只持有业务 ID，不自行签发 Owner 引用。未对全部 wire 字段做逐字段变异矩阵。 |
| 3 同根重复锁 | P:77 实际 PostgreSQL 指令计数，A:286 双版和 J:153 双过账竞争；P:95 `WP1113_participants_reverse_order_lock_once_and_pending_activation_has_no_spendable_quota` 在保存点两侧交换激活/过账的顺序，累计同一根 1、2 次，并核对政策写锁无法抢入。 |
| 4 请求在途刷新 | `BudgetDraftPanel.spec.ts` 送审 Promise 未完成卸载、同身份重新挂载，只查原键，不再 POST。 |
| 5 409 与终态 | `BudgetDraftPanel.vue:467` 与 A:404。暂拒不制造业务终态；审批政策暂变产生 BLOCKED，恢复政策后可追加 APPLIED，不覆盖旧证据。 |

## 交接基线

2026-12-16 16:54 UTC 复核发现 main 前进至 `35f8e01d486ef3419fceebc9cc2a92d1ca33f41e`（#1460 WP13-01）。从派工基线到该提交的文件与本卡仅 `IdentityDirectoryCoreCatalogV1.json` 重叠。新迁移 `20261216004000_SpaceSourceIdentitiesV1` 排在本卡之前。本卡不自行合并或改写基线；总控按合并顺序处理目录，在合并树重生成并复跑双门及相邻 Down。此处的测试结果只对派工基线上的候选负责。

## R1：来源准入与历史释放（D5 第 1 轮）

本节取代初交记录中 BUD-19、BUD-20、BUD-21 的本卡结论和目录交接说明。初交 `ce0fa019d9e0eda7d29b25774061667a3c987945` 被独立静态复核退回，原因是混合政策的无证明负向会恢复额度、手工来源字段会选择错误政策。返工沿用 DEV-4 和 `codex/wp11-13`。

- 第一次核实 main 为 `35f8e01d486ef3419fceebc9cc2a92d1ca33f41e`，合并提交 `1cb63fd61a7b996fee321a66d40c03d775a22941`。随后 #1461、#1462 进入 main，复核 `405b5b81f9d7215dadcdd83dcf0ab09981f36fc8` 并再次合入，合并提交 `1adbfa65f99c1044ac2569d6bdf8f5cbea4440e2`。两次只在 Core 目录尾部冲突，最终顺序为 SpaceSourceIdentitiesV1、SupplyCutV1、BudgetApprovalV1。没有更改 OA、旧迁移、触发器、权限或台账。
- 两次均以 MAIN-HEALTH-05 R2 生成目录。按 Git 行尾规则比较，生成文件与对应树的 blob 分别为 `fe31310cf2b3d251be82509468ac50ad6e92e66d` 和 `467b395977c0922ea3963865796aa78e708eb083`。两次独立依赖基线的 SHA-256 均为 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。
- 本轮测试树（未含本节报告）`7332dd74b5aae15ac105ee7c375fd4fe8c94a2b1`。首轮红态是在第一次合并后的原产品实现上运行；第一次修复构建在第二次合并前完成，单列为阶段证据。最终计数只取第二次合并构建后的结果。

### 两项修复

1. **B01。** `BudgetPostingGuardV1.cs:164` 在既有根锁内，按原票、预算桶和会计期间合并同票分录。正向仍取 GL；普通无反向关系的净负数不抵减，不能跨凭证抵消。只有已实际过账的镜像才能产生释放。两侧分别回读历史 policy_id 对应的批准政策、原事件、适用性、凭证及其已提交的 postings 证明。原件非 REQUIRED、镜像为 NA 均不能释放。自称镜像却无法证明原件时拒绝新效果，不用当前政策补历史。
2. **镜像关系。** `BudgetPostingGuardV1.History.cs:26` 核对租户/账套、凭证、期间、政策批准原件、引用、摘要、实际分录和来源。核对借贷互换的完整行多重集、来源单号、双方状态及反向唯一性。自动红冲只在 ReverseCore 创建期间允许原票尚为 Posted，待复核红冲必须已有原票反向引用。历史要求原票 Reversed、镜像 Posted，原票和镜像按各自日期且各算一次。postings 不作为第二份金额。注册前没有证明的历史不授予负向释放权。
3. **B02。** `JournalEntryService.cs:52` 在登记后把新建手工稿归为 Manual，清除外部自动和红冲标记。送复核再查一次，最终门按入口选择来源，不接受自称自动的存量待复核稿。真实反向由独立镜像检查处理。未登记仍用旧手工预算检查与旧自动路径，不扩旧 DTO。
4. **自动入口。** `AutoVoucherEngine.cs:103` 传递实际事件和选中的规则，`BudgetPostingSourceV1.cs:33` 核对租户、事件、规则、日期和来源单号；AP 发票回读原票，核开票方向、金额及明细。直接自动入口不以单号单独定性，结账复用原已消费的准入对象。没有可证明的来源时不授予 NA。旧 AP 模拟夹具补齐原件、规则和单号，缺 Active 场景把 inline Entry() 改为有同一前置的变量，原失败码和断言含义不变。
5. **边界。** 本卡未开放控制退休、未来 GL 逐腿过账或完整历史比较，未签发真实业务资格，也未切换存量账套。原范围的其他验收和五条后继边见上文。实际部署需确认原票可回读和政策已登记；本轮新增业务正例集中在 AP 和手工来源，不把未逐个实跑的其他来源称为已完成全链验收。

### R1 探针

A = `CP6.Tests/Erp/BudgetPostingR1PostgreSqlTests.cs`，P = `CP6.Tests/Erp/BudgetPostingR1ProbesPostgreSqlTests.cs`，E = `CP6.Tests/Erp/BudgetPostingR1EvidencePostgreSqlTests.cs`。初次 9 项中 7 红，正向/兼容两项原本即绿。另两项后加，不虚构红态。

| 位置 / 测试名 | 初始 red → green1 → 最终 final-r1 | 覆盖 |
| --- | --- | --- |
| P:60 `WP1113R1_B01_B02_reviewed_mirror_releases_once_replay_and_competing_AP_conserve_quota` | 通过 → 通过 → 通过 | 人工红冲在复核前不释放；复核、重复请求、重复红冲、双连接竞争后只消费一次。 |
| P:46 `WP1113R1_B01_exempt_reversal_does_not_release_a_required_charge` | 失败 → 通过 → 通过 | 即使业务红冲真实，NA 镜像也不释放 REQUIRED 消耗。 |
| E:10 `WP1113R1_B01_mirror_keeps_its_own_period_and_original_policy_after_republication` | 未运行 → 通过 → 通过 | 原票 1 月、镜像 2 月，替换政策后仍按原政策与真实期间计量。 |
| A:84 `WP1113R1_B01_mixed_60_negative_60_60_refuses_last_AP_without_residue` | 失败 → 通过 → 通过 | AP 60、手工 NA −60、AP 60：末笔超额且保留发票草稿，无凭证或额外占用。 |
| P:22 `WP1113R1_B01_old_unproven_negative_and_split_NA_rows_never_restore_capacity` | 失败 → 通过 → 通过 | 无证明旧贷方、同一 NA 票分拆借贷均不补额度。 |
| P:114 `WP1113R1_B02_automatic_document_number_and_AP_label_alone_cannot_choose_NA` | 失败 → 通过 → 通过 | 借用真实小额发票单号的 120 自动凭证无原业务证明。 |
| A:123 `WP1113R1_B02_existing_pending_AP_and_raw_auto_are_not_origin_evidence` | 失败 → 通过 → 通过 | 已存待复核稿自报 AP、裸自动输入均不授权新效果。 |
| P:93 `WP1113R1_B02_false_pending_reversal_without_origin_backlink_cannot_use_NA` | 失败 → 通过 → 通过 | 没有原票反向引用的待复核镜像即使选到 NA 也被拒绝。 |
| E:43 `WP1113R1_B02_invalid_policy_owner_id_version_or_digest_never_establishes_NA` | 未运行 → 通过 → 通过 | 四个政策引用字段各做缺失、null、空串、错值，16 组全拒。 |
| A:101 `WP1113R1_B02_manual_120_claiming_AP_is_not_exempt_but_real_AP_is` | 失败 → 通过 → 通过 | 手工 120 填 AP、真实单号和自动标记仍拒绝，真实 AP 发票按 NA 通过。 |
| P:129 `WP1113R1_B02_unregistered_manual_path_keeps_prior_source_and_behavior` | 通过 → 通过 → 通过 | 未登记租户沿用旧来源、单号和流程，不新增预算占用。 |

### 最终覆盖与原件

证据根 `D:/CP6-test-artifacts/WP11-13/exec-20261216T191132Z/`。以 TRX 的 UnitTestResult.testName 对照初交证据根 `D:/CP6-test-artifacts/WP11-13/exec-20261216T145622Z/` 的 final-gates、final-fin、final-oa、final-budget、final-probes、adjacent-down 绿色名单。在第二次合并的构建上，catalog2、reg-budget、reg-fin、final-oa、final-permissions、final-r1 共 243 次通过、失败 0、跳过 0。WP1115 服务路由在两个筛选器中重复一次，按名称去重后 **242 项通过 = 原 231 项（含 WP1113 原 19 项）+ R1 新增 11 项**。原名遗漏 0，7 项红态全部关闭。reg-budget 的预列举在第二次合入前完成，实际运行在 generate2-build 成功后；两次合入没有改动该组源文件。没有把验收前的临时组加进最终计数。

| 阶段 | 通过/失败/跳过 | 相对路径及 SHA-256 |
| --- | --- | --- |
| generate | 1/0/0 | `generate/tests.trx` · `0cd36b0811ec1d9b2464449f0c988f501b10322fd2de8e23f6a981e6192dd5c9` |
| catalog | 2/0/0 | `catalog/tests.trx` · `ad6e9545ab4be3c61a81938ecfa83538c880ccbb4b52949d76aa2fcca7e446e3` |
| red | 2/7/0 | `red/tests.trx` · `b9e27c350ec8e3ac501e4cf94c257b630f72f37cd59f3124edc12bee13d60bb4` |
| green1 | 15/0/0 | `green1/tests.trx` · `03453c50d65c6072e5539b69804cd3d68ce97013c32d03863177979db3500a75` |
| reg-permissions | 46/0/0 | `reg-permissions/tests.trx` · `3b6935edd1ecb4370a8e1c12e79067064d5a604b4dfc154c59c798d5795ba52e` |
| reg-oa | 48/0/0 | `reg-oa/tests.trx` · `1018e8e4295d08b72630f88f87f83ee8679439494b4f0516ec3b9af823eb012d` |
| generate2 | 1/0/0 | `generate2/tests.trx` · `31ce0352d87b47d9d1a1a7de96b1f4bfc3ee559ee7a53f48da913eb374efed65` |
| catalog2 | 2/0/0 | `catalog2/tests.trx` · `ddab0d008d223cb549290312d1575669c6134b400d2b73e680de87ea3e3daca2` |
| reg-budget | 14/0/0 | `reg-budget/tests.trx` · `211e78b491b7b1c114e8fd5ecf10a590fb5fceec09dcb789ed3abcfca905897c` |
| reg-fin | 118/0/0 | `reg-fin/tests.trx` · `b78e6e4945a463bdb67a6f6414e4fafdd6f97f2d199ad1b01be6b8885326f581` |
| final-oa | 48/0/0 | `final-oa/tests.trx` · `a99b59511c24ea7e4144ea6ea36dcde9a4670cbe5eb83ea7092d303d75fdb2e5` |
| final-permissions | 46/0/0 | `final-permissions/tests.trx` · `246697831ca5f149d0f7242b4a1ee7a94b3b0ec6bed8bcaabfba59190ec8d323` |
| final-r1 | 15/0/0 | `final-r1/tests.trx` · `61c6b5aa2b83fff67d64d4122438536460047933071344b9efac67a60d07c1d6` |

- `generate2` 的新目录文件 SHA-256 为 `13efa9dc5fd2050567c71639fb112879be5937ae4f455327110cfbe3ceffdf42`（LF）。用新的 PostgreSQL 根单独运行 `Reviewed_catalog_matches_packaged_migrations`、`Identity_dependencies_match_the_reviewed_definitions`，两项均通过。相邻 Down 由 reg-budget 重跑。
- 前端没有改动，仍重跑两份预算 Vitest 11/11 和 `vue-tsc --build --force`（退出 0）。组合树 `vitest2.log` SHA-256 为 `51b8254d0c46e745e080f41678b8a42ce7a7483344d68f7f8f2cd04892b76657`。原 19 项中的 Chrome 和实际 Main HTTP 场景也已通过，`reg-budget/result.json` SHA-256 为 `b5f325286177d250c76625719527b853142fa06827f46a5a686159911e12ceea`，预算独立激活一次 POST 200。另存 `oa.png`、`before.png`、`active.png`。
- 各重步骤均由 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP11-13-R1-<步骤> <命令...>` 独占执行。复现用证据根 `work/run.ps1 <新步骤名> '<筛选>' -Build`，设置 DOTNET_ROOT，关闭构建服务器，先 --list-tests 再运行，每组 PG 目录独立。重复用同一构建时去掉 -Build；生成目录传 -Generate，只选生成入口。DEV-4 端口 PG 55952，Vite 55961，实际 Main HTTP 55962–55999。前端命令在 cp6.web 运行，也分别经重锁。未运行全量、Actions、真实库操作、部署或其他席位任务。

```text
generate / generate2 : FullyQualifiedName~IdentityDirectoryCoreCatalogPostgresTests.Reviewed_catalog_matches_packaged_migrations
catalog / catalog2 : FullyQualifiedName~IdentityDirectoryCoreCatalogPostgresTests.Reviewed_catalog_matches_packaged_migrations|FullyQualifiedName~IdentityDirectoryCoreCatalogPostgresTests.Identity_dependencies_match_the_reviewed_definitions
red : FullyQualifiedName~WP1113R1_
green1 / final-r1 : FullyQualifiedName~WP1113R1_|FullyQualifiedName~WP1113_two_automatic|FullyQualifiedName~WP1113_second_bucket|FullyQualifiedName~WP1113_participants_reverse_order|FullyQualifiedName~WP1113_registered_automatic_post
reg-fin : (FullyQualifiedName~Fin.Budget|FullyQualifiedName~Fin.JournalEntryServiceTests|FullyQualifiedName~Fin.JournalApprovalIntegrationTests|FullyQualifiedName~Fin.JournalReversalTests|FullyQualifiedName~Fin.AutoVoucherEngineTests|FullyQualifiedName~PGT017_budget_|FullyQualifiedName~W699_native_finance_policy|FullyQualifiedName~WP1112_)&FullyQualifiedName!~SqlServer&FullyQualifiedName!~Sqlite&FullyQualifiedName!~WP1113&FullyQualifiedName!~BudgetDraftPermissionAttributeTests&FullyQualifiedName!~PGT017_budget_native_start_defers
reg-budget : FullyQualifiedName~WP1113_&FullyQualifiedName!~BudgetDraftPermissionAttributeTests&FullyQualifiedName!~WP1113_two_automatic&FullyQualifiedName!~WP1113_second_bucket&FullyQualifiedName!~WP1113_participants_reverse_order&FullyQualifiedName!~WP1113_registered_automatic_post
reg-oa / final-oa : (FullyQualifiedName~WP1115_|FullyQualifiedName~App_receipt_|FullyQualifiedName~App_intake_|FullyQualifiedName~App_decision_|FullyQualifiedName~Decision_delivery_|FullyQualifiedName~Receipt_recovery_)&FullyQualifiedName!~_http&FullyQualifiedName!~_tls&FullyQualifiedName!~_c02
reg-permissions / final-permissions : FullyQualifiedName~Fin.BudgetDraftPermissionAttributeTests|FullyQualifiedName~Fin.GlJournalPermissionAttributeTests|FullyQualifiedName~OawfPermissionAttributeTests|FullyQualifiedName~OawfPermissionSeedTests|FullyQualifiedName~ErpPermissionAttributeTests|FullyQualifiedName~ErpPermissionSeedTests|FullyQualifiedName~WmsPermissionAttributeTests|FullyQualifiedName~MesPermissionAttributeTests|FullyQualifiedName~MesPermissionSeedTests
vitest / vitest2 : node node_modules/vitest/vitest.mjs run src/views/fin/BudgetDraftPanel.spec.ts src/views/fin/BudgetEditView.draft.spec.ts
tsc / tsc2 : node node_modules/vue-tsc/bin/vue-tsc.js --build --force
```

### R1 自查 A–H

以下位置相对仓根。G 为 `CP6.Core/Services/Fin/BudgetPostingGuardV1.cs`，H 为 `BudgetPostingGuardV1.History.cs`，S 为 `JournalEntryService.cs`，O 为 `BudgetPostingSourceV1.cs`，U 为 `CP6.Tests/Erp/BudgetApprovalProbesPostgreSqlTests.cs`。A/P/E 为下列 R1 探针的测试文件，具体方法名和红绿结果见探针表。

| 项 | 证据、结果与边界 |
| --- | --- |
| A1 | U:31 `WP1113_missing_children_and_existing_revoked_approval_have_identical_404_bytes`，重跑真实查询与读门错误字节对照。本轮不增读端点。 |
| A2 | `BudgetDraftOwnerV1.cs:249`、U:31，原键不存在及非本人同体；无新的原结果路由。 |
| A3 | N/A：本轮没有新读入口。业务原件只在预算最终门内部取证，不向调用方披露。 |
| A4 | N/A：未改权限豁免或路由；重新执行权限反射及种子组。 |
| B1 | S:52、:94，G:89，P:129 `WP1113R1_B02_unregistered_manual_path_keeps_prior_source_and_behavior`。原未登记提供者分支与来源值保留。 |
| B2 | N/A：未改请求 DTO、路由和序列化，无新请求字段。未单独启动旧程序做请求重放。 |
| B3 | A:84、:101、:123。R1 B01/B02 要求改变已登记的历史负向记账、制单来源及最终政策准入。 |
| C1 | G:43、H:26、:72，关系按 Guid 值和数据库 UUID 比较，政策引用按原 FinancePolicy 引用合同核对。 |
| C2 | `BudgetDraftPermissionAttributeTests.cs` 原封闭输入测试；不改变公开的 Guid 解析与 RowVersion 格式。 |
| C3 | `BudgetPostingPostgreSqlTests.cs` 的 WP1113_legacy_callback 大写 D 格式预算版本，前端激活匹配大写版本。 |
| D1 | N/A：本轮不新增表、函数或授权。原迁移 ACL 回归 WP1113_original_OA_routes。 |
| D2 | N/A：不新增授权，原迁移仅版本角色的结果读权反例重跑。 |
| D3 | N/A：不调整角色，原 PUBLIC、纯成员、撤组探针重跑。 |
| D4 | 只解决目录顺序，保留原迁移。单独重放目录和两个门；WP1113_original_OA_routes 验相邻前版和 Down。 |
| E1 | N/A：未改页面。BudgetDraftPanel.spec.ts:101 同身份刷新与原键回归。 |
| E2 | N/A：未改重试交互；`budgetDraftRecovery.ts:128` 保留同体重试和在途防重。 |
| E3 | N/A：未改请求状态；`BudgetDraftPanel.vue:463` 原撤权后迟到回读测试重跑。 |
| E4 | N/A：无新增草稿替换入口；`BudgetDraftPanel.vue:493` 切换与改稿用例保留。 |
| E5 | N/A：本轮仅后端准入，未改前端结果分类；原组件错误分支及旧审批拒绝测试重跑。 |
| E6 | N/A：不新增前端回执字段。`budgetDraftRecovery.ts:32` 原双缺与单缺规格重跑；后端政策引用另有 E:43 的变异矩阵。 |
| F1 | G:89、A:84，复核及自动过账沿外层事务，不自行提交。未通过的 AP 发票仍为草稿，末票及占用为零。 |
| F2 | P:60 重复复核、重复红冲、同发票重放不多写。原 WP1113_approval_does_not_activate 注入提交丢回包，IAM 既有 40001 与预算命令 40P01 处理未改。本轮未注入额外死锁。 |
| F3 | WP1113_second_bucket_or_split_debit 与 P:22，在凭证内按桶净计，多桶任一失败不写凭证或占用。 |
| G1 | 反查 task-definitions 直接依赖仍为 WP11-16、WP11-48、WP14-06、WP14-08、WP14-09，沿用报告的逐边剩余出口。 |
| G2 | A:84、:101 实际调用 ApInvoiceService、自动引擎、JournalEntryService 和 PG；不以未来 GL 逐腿实现代替本轮验证。 |
| H1 | H:26–37 限定已提交的历史证明；U:180 双连接旧 cut、U:196 保存点内决定不能授权使用。本轮不新增提交水位。 |
| H2 | U:31 缺子键和撤权 404 同体。R1 不改读入口。 |
| H3 | U:77、:95，同一事务两序及保存点后计数；G:128 根内处理，历史校验不再取根锁。 |
| H4 | U:220 同修订跨版本 RV 被拒；R1 不增标签。 |
| H5 | `BudgetApprovalPostgreSqlTests.cs:404` 后版先到、缺口、补链闭合回归，未扩改 OA。 |
| H6 | A:84、P:22、:46、:60、E:10。负向必须按票、桶、期间和唯一合法镜像证明；原票和镜像分别入账，postings 仅作证明。没有第二异步用量目录。 |
| H7 | N/A：CODE 返工，不是 DESIGN 卡。 |

### 12-16 五项附加自查

| 项 | 证据及结论 |
| --- | --- |
| 1 保存点与暂存原件 | U:95、:180、:196。四个时点（保存点内、释放未提交、回滚到保存点、外层回滚）均不以暂存命令授权新效果。历史证明按数据库已提交性读取，不添加内存成功标志。 |
| 2 跨 Owner 引用 | G:43、H:26、E:43 `WP1113R1_B02_invalid_policy_owner_id_version_or_digest_never_establishes_NA`：owner、id、version、digest 各做缺失、null、空串和错误值共 16 种，均不能得到 NA。 |
| 3 同根重复锁 | U:95 `WP1113_participants_reverse_order_lock_once_and_pending_activation_has_no_spendable_quota`。激活先和过账先分别计数，两序各取一次，保存点回滚后累计 2 次。 |
| 4 刷新在途 | 前端 WP1113 送审请求在途刷新用例：未完成卸载后重新挂载，原键查回，不再次发写请求。 |
| 5 409 与终态 | 预算不足、依据缺失不写成功或永久冲突；A:84、P:60 首次余额不足，镜像实际过账后才允许新竞争。审批应用既有 BLOCKED→APPLIED 补链重跑。 |

## R2：倒序补记、红冲资格与自动原件

从 `dbc115e06952367ff3a5d4affeac17d86ef91f77` 普通合并 `origin/main@96d31967486a3a549d20850cc40bf1def894df8a`，合并提交 `68f739e0da5352fb8186a7f6e327d7b1b39377a1`。只解 Core 目录冲突，实际链为 004000 → 005000 IqcDispositionV1 → 035500 SupplyCutV1 → 150000 BudgetApprovalV1；未插入远端没有的 020000。未改迁移、依赖、OA、前端、台账。R2 更新原 AC BUD-19/20/21；其余 21 项及五条直接下游边仍按前表分工。R2 结论优先于 R1 对生成事件的描述。

- B03：`BudgetPostingGuardV1.cs:164` 在原预算根锁内按票、桶、期间归集，日期须落在对应冻结期间。原票即使变为 Reversed 仍计入；仅已证实的已过账镜像按镜像所在期释放。正向 YTD 从年初累加历史及限额，在本期到年末的每一个截止点各比较一次“原累计 + 本票净额”，不把本票重复累加；PERIOD 只看当期。任一 BLOCK 超额即退出，不写 postings 或凭证。匹配证据带截止期间 ID。
- B04：`JournalEntryService.cs:233` 在已登记分支按租户和原票 ID 取行锁，`BudgetPostingGuardV1.History.cs:72` 以不跟踪查询重读，手工和自动共用原票资格、镜像逐行反向、已提交原证、唯一性及互指检查。通过前不取号、不写草稿、不改原票。复核与自动最终写入继续核政策；已登记不允许对镜像再冲。未登记不加原票锁或新限制。
- B02：`BudgetPostingSourceV1.cs:10` 将原件 `Id` 与 `RuleId` 分开，摘要绑定行号、科目、借贷、维度、往来方、币种、汇率和原币额。`BudgetPostingSourceV1.Originals.cs:11` 在登记范围回读当前租户启用的规则与规则行，`AutoVoucherEngine.cs:64` 复用生成逻辑，按查证后的事件复算并逐行比较；不是按传入的模板 ID 认领原业务。原件、效果或规则不可证时，在取 NA 前拒绝，不落凭证或占用。未登记不进入新逻辑。没有改造其他 Owner 的独占入口。

### R2 生成事件逐类核对

| 事件 | 原件和效果 | 覆盖或未完成项 |
| --- | --- | --- |
| AP.InvoicePosted | `Fin_ApInvoice` 草稿和行，租户、单号、日期、正向、供应商、币种汇率、总额税额、费用科目/中心/金额多重集，按当前规则复算 | 真实 AP NA、原件 ID 和独立规则 ID；直接 AP 仍核拆行和对方科目 |
| AP.CreditMemo | 同 AP，以原票 IsCreditMemo 选择贷项方向 | 同一检查；未另跑真实贷项成功用例 |
| AR.Revenue | `Fin_ArInvoice` 草稿有明细，核租户、单号、日期、方向、客户、币种汇率、净额税额总额，复算效果 | 真实 AR 过账，缺票拒绝 |
| AR.CreditMemo | 同 AR，以原票 IsCreditMemo 选择红字 | 缺票拒绝，未另跑真实贷项成功用例 |
| AR.Cogs | 同 AR 草稿，未挂成本凭证，CostAmount 正数且与唯一金额一致，限定本位币、无额外维度，复算效果 | 真实 AR 成本 NA；缺票、金额、方向、日期、分录不符 |
| AR.CogsReversal | 同成本，以原票 IsCreditMemo 选择回冲 | 非红字原票不能回冲 |
| Inventory.Received | `T_StockTransaction` 同租户未删除、单号、日期，IN + INBOUND | PG 保存精度和 WMS 暂存原值交叉核对后按原精度计价 |
| Inventory.Scrapped | 同库存，SCRAP | 缺原件拒绝 |
| Inventory.AdjustGain | 同库存，ADJ + STOCKTAKE，数量为正 | 负调整冒充盘盈拒绝 |
| Inventory.AdjustLoss | 同库存，ADJ + STOCKTAKE，数量为负 | 方向和金额错拒绝；真实库存行按数量乘单价、离零舍入两位后取绝对值 |
| AP.Payment | `PaymentService.cs:41` 先生成、后 Add 付款原单，当前没有可回读原件 | 已登记拒绝。需扩准该入口，核付款 ID、银行科目、金额、日期、供应商及效果，原件与凭证同事务提交 |
| AP.Prepayment | 同付款，须由原件 IsPrepayment 证明方向 | 已登记拒绝，需同一付款入口扩准 |
| AR.Receipt | `ReceiptService.cs:41` 先生成、后 Add 收款原单 | 已登记拒绝。需扩准该入口，核收款 ID、银行科目、金额、日期、客户及效果，原件与凭证同事务提交 |
| AR.Advance | 同收款，须由原件 IsAdvance 证明方向 | 已登记拒绝，需同一收款入口扩准 |
| Subcontract.CostPosted | `SubcontractService.cs:142` 按本次完工量、行单价和支给材料计算；`Pur/Contracts/FinCostServiceAdapter.cs:28` 未传完工量及行 ID | 已登记拒绝。需扩准适配器，绑定 PO 行 ID、完工量、日期与本次总成本，在同事务复核单价、材料明细和分录 |

后五类不是已完成的正向接入。缺证一律拒绝会阻断已登记账套相应的正常新过账；不能用模板、推算出的数量或调用栈冒充原件。需总控裁定扩准或拆卡，不能把拒绝反例当作业务成功。未登记旧入口和已存在凭证的幂等短路不产生新效果。

### R2 探针与复现

证据根 `D:/CP6-test-artifacts/WP11-13/exec-20261217T081607Z/`。红态按第 0 步在合并提交上只加测试，未另建 dbc115e0 工作树。`git diff --name-only dbc115e0 68f739e0 -- CP6.Core/Services/Fin` 仅三个 AssetDraft 文件，本轮被测产品文件与 dbc115e0 完全相同；合并后的迁移目录和其他依赖不冒充未合入时的树。红态原件为 `red/test.log` 和 `red/tests.trx`。测试名共同前缀 `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.WP1113R2_`，下表行号相对 `CP6.Tests/Erp/`，T、B、I 分别为 `BudgetPostingR2PostgreSqlTests.cs`、`BudgetPostingR2SourcePostgreSqlTests.cs`、`BudgetPostingR2InventoryPostgreSqlTests.cs`。

| 探针位置 / 方法名后缀 | red → green → final | 数据库断言 |
| --- | --- | --- |
| T:13、19 B03_january_then_february_only_one_AP_posts、B03_january_holds_root_february_waits | 通过 → 通过 → 通过 | 正序对照；第二张仍草稿，仅原票一张和一笔占用 |
| T:16、22 B03_february_then_january_only_one_AP_posts、B03_february_holds_root_january_waits | 失败 → 通过 → 通过 | 倒序不再放行；两种竞争用 T:42 两连接和 pg_blocking_pids 确认等待后放锁 |
| T:75 B03_later_release_cannot_mask_intermediate_YTD_excess | 失败 → 通过 → 通过 | 三月镜像不能冲抵二月底的超额；三月仍可记 100 |
| T:98 B04_posted_mirror_cannot_be_reversed_again_and_full_amount_is_available | 失败 → 通过 → 通过 | 手工和自动二次红冲均拒绝，镜像 Posted、互指不改，无新待复核或占用，再入 100 成功 |
| T:148 B04_two_manual_reversals_wait_and_only_one_draft_wins | 失败 → 通过 → 通过 | 旧版第二连接报 23505；现正常拒绝，只有一份互指的待审稿 |
| T:123 B04_unregistered_reversal_retains_legacy_review_behavior | 未跑 → 通过 → 通过 | 追加兼容对照，未登记仍允许发起旧复核，不写预算占用 |
| B:45、48、51、54、57 B02_missing_AR_invoice_cannot_claim_cost_NA、B02_wrong_cost_cannot_claim_cost_NA、B02_wrong_direction_cannot_claim_cost_NA、B02_wrong_date_cannot_claim_cost_NA、B02_wrong_effect_cannot_claim_cost_NA | 5 失败 → 5 通过 → 5 通过 | 逐例拒绝，原应收仍为草稿，凭证和 postings 均为零 |
| B:87 B02_real_AR_cost_and_AP_under_NA_bind_distinct_rule_and_document_ids | 失败 → 通过 → 通过 | 原为模板 ID；现 AR 收入、成本及 AP 合计三份 NA，逐份核原件 ID、类型和规则 ID |
| B:116 B02_template_alone_is_not_an_original_for_any_other_event | 失败 → 通过 → 通过 | 其余 11 类缺票模板矩阵均拒绝 |
| I:44 B02_inventory_requires_stock_direction_and_valuation_before_NA | 失败 → 通过 → 通过 | 错方向、错金额不写，真实盘亏原件 ID 一致 |
| I:13 B02_stock_move_uses_original_precision_not_rounded_unit_price | 未跑 → 通过 → 通过 | 追加精度对照，单价 0.120049 落库 0.1200，1000 件按原值记 120.05 |

运行 `pwsh -NoProfile -File <证据根>/work/run.ps1 <red或green或final> 'FullyQualifiedName~WP1113R2_' -Build`。green 后将手写文件由 `.Generated.cs` 更名为 `.Originals.cs` 以免误认自动生成，并显式拒绝空库存映射，final 重新构建。余组 `work/groups.ps1` 逐项取本报告 R1 筛选式，`generate` 用 `-Generate`，独立 `catalog` 跑两门，`green1` 跑 R1 核心，另跑 `reg-fin`、`reg-budget`、`reg-oa`、`reg-permissions`。每步经 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP11-13-R2-<步骤>`，先 `--list-tests` 后 `--no-build --no-restore`，PG18 55952 独立数据目录，Vite 55961，Main 55962–55999。未调用全量、远程 Actions 或真实库。

- `generate/IdentityDirectoryCoreCatalogV1.json` SHA-256 `7560c8ef9604dbd89fcba4e63fb7f6a71a701ec49065c8854cc71edfdf4ed85b`，`generate/IdentityDirectoryDependenciesV1.json` SHA-256 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。`git hash-object --no-filters` 与仓内 LF blob 逐个相同，身份依赖相对 main 无差异。目录两门、相邻前滚和 Down 都通过。
- `work/web.ps1 vitest` 两文件 11/11，`vitest.log` SHA-256 `660ea54917da2dd95fd6ead3de856bf666b773854f20c938b2f7fcdf93f1420d`。`work/web.ps1 tsc` 执行 `vue-tsc --build --force` 返回 0。`BudgetBrowserPostgreSqlTests.cs:13` 真实 Main HTTP + Chrome 通过，数据库激活一次；`work/permission-consumption-reg-budget/budget-browser/result.json` SHA-256 `30b265636af3a4f197077f6aa002a61acb0f80de48bd495ff8e713876947fd8d`，同处保留 `before.png`、`oa.png`、`active.png`。

### R2 验证汇总

初交及 R1 的 23 份 TRX 并集与 `WP11-13-VERIFY-R1/191132-names.txt` 均为 242 个用例名。`work/report.ps1 -Final final` 核对本次 catalog、green1、reg-budget、reg-fin、reg-oa、reg-permissions 六组共 243 次，去重 242，缺 0、多 0。加 final 的 17 项合计 259 个不同用例通过，13 个失败反例没有遗留。生成器另计；不重复计入 red、green 或前端。表内为通过/失败/跳过，路径相对本轮证据根。

| 组 | 计数 | TRX 与 SHA-256 |
| --- | --- | --- |
| catalog | 2/0/0 | `catalog/tests.trx` · `e7808ecac185ea94b0d7666af2a15f01d32fb270564908d8d0aef6ea1e8a65c8` |
| final | 17/0/0 | `final/tests.trx` · `c99c183d5d1f394ac4217dd02dbd357360c3d0f5b11e02af5afcbad03b4d85e0` |
| generate | 1/0/0 | `generate/tests.trx` · `a3e8750af78649e296151d4818b7cf15d49b9fa70a0acdf92ede3b0d2a4f8f6b` |
| green | 17/0/0 | `green/tests.trx` · `03b2bb18bad45446124b4914db999e9b997f4346edc0c9f2a7373cdee23de8ee` |
| green1 | 15/0/0 | `green1/tests.trx` · `b1621ee40007f0c05e1a04aea7aec1b5e35609bd0a5f1b8626c61b153d82debc` |
| red | 2/13/0 | `red/tests.trx` · `99ad9642efc5f2952297f684fa07c64789095607879235242d50d8820fd04bf5` |
| reg-budget | 14/0/0 | `reg-budget/tests.trx` · `1f7dd54611f4d02f4edc49bff2644a2ed7cd3ccdbfc4e7dd6fa4239c0a723d4e` |
| reg-fin | 118/0/0 | `reg-fin/tests.trx` · `f73f380e40e8b666aafbb14be464c32dc237f5c6a9d2807b5a6d8cece7222df9` |
| reg-oa | 48/0/0 | `reg-oa/tests.trx` · `d7ad6fe6883fd8c9a7b6b3cac9612e4d15e31cf7b3dc193cf23ab8fcff166809` |
| reg-permissions | 46/0/0 | `reg-permissions/tests.trx` · `df876daa40f95991fa1134d02cf1d6318d43b1b8f2575b8c9baff5bb1ec0bd74` |

锁等待按各 guard 输出合计 19,267 秒，并发等待按秒取并集 11,160 秒，扣除本卡同时持锁执行的秒数，净等锁 8,672 秒（含清理等待 266 秒）。保留各步日志、TRX、重放文件及浏览器证据。9 个临时 PG 数据目录与隔离构建目录已清理，55952–55999 无监听。B02 未完成的五类及最小扩准见 R2 事件表，不能按整卡通过交接。

## R3：已登记账套的收付款与外注成本

本节取代 R2 事件表最后五行及其阻塞结论。原 AC BUD-20 的正向缺口按 R3 扩准处理；其他事件、B03、B04、审批、迁移、HTTP 请求与前端不变。剩余出口仍为前表的五条依赖边。从 `4773a01c182ef2173328e86490b6ab3f37e537b4` 普通合入 `origin/main@602e6c37b3c534254d9a9e40bcab9fb2a19f0894`，合并提交 `e833cf6d22cc17c66c6cb24b47785ca44529c017`。只解 Core 目录冲突，顺序为 004000 → 005000 → 020000 EstimateVersionV2 → 035500 SupplyCutV1 → 150000 BudgetApprovalV1。

| 事件 | 新过账依据 | 拒绝探针 |
| --- | --- | --- |
| AP.Payment | `PaymentService.cs:65` 同事务先写付款原单，以 PaymentId 回读，IsPrepayment 为假；借供应商往来、贷银行 | 冒充预付、换供应商 |
| AP.Prepayment | 同一入口，原件 IsPrepayment 为真，采用预付规则 | 改金额、换原单 ID |
| AR.Receipt | `ReceiptService.cs:65` 同事务先写收款原单，以 ReceiptId 回读，IsAdvance 为假；借银行、贷客户往来 | 冒充预收、改日期 |
| AR.Advance | 同一入口，原件 IsAdvance 为真，采用预收规则 | 换银行科目、改汇率 |
| Subcontract.CostPosted | `SubcontractService.cs:207`、`FinCostServiceAdapter.cs:27`，同租户、上下文和事务内绑定 PO 行 ID、单号、行号、成品、业务入口实参完工量、本地记账日期、单价和材料集合，重算加工费、材料及总成本 | 同改完工量和成本、改单价、等额换材料明细、改总额、互换借贷科目 |

- `BudgetPostingSourceV1.Originals.cs:11` 收付款遇外层事务设保存点，业务拒绝撤销本笔采番与原单。回读仅接受本事务可见、尚未提交且未关联凭证的 Posted 原单；核单号、日期、往来方、原币金额、币种、汇率和银行账户对应科目。成功才回填凭证 ID。未登记仍在生成后写原单。
- 外注先锁 PO 头、行，再按 ID 锁材料；登记材料与核算共用 PO 行锁，防漏新增。最终按行 ID 重读，逐项核材料 ID、物料、数量和单价。完工量取本次原始命令而非计划量；不增加完工凭证表。未登记不启用上述原件校验，适配器沿用原日期来源。三入口复用外层事务，无外层才由共同写门提交。原引擎已过账幂等短路不变。
- `BudgetPostingSourceV1.cs:59` 仅对四种收付款开放受核实的头部 ID；外注只接受本次有效的采购准入。五类均在取政策之前核原件，按持锁回读的当前规则复算分录，原件 ID 与 RuleId 分开保存，不能以 NA 跳过。
- 证据根 `D:/CP6-test-artifacts/WP11-13/exec-20261217T225751Z/`。新增反例在合并提交只加测试后运行：`work/run.ps1 red 'FullyQualifiedName~WP1113R3_' -Build`，0 通过、18 失败、0 跳过；四种收付款正例报 BUDGET_SOURCE_UNPROVEN，外注正例报 E-PUR-078，八例未见前置原单，五例外注未见外层事务。修复后同筛选式 `cash-cost` 18/18 通过，见各组 `test.log` 与 `tests.trx`。
- `BudgetPostingR3CashPostgreSqlTests.cs:87` 四种业务以 40 × 1.5 占用 60，限额 100 再记 60 整笔拒绝，重放无重复。第 132 行八例故意提交外层事务仍无原单、凭证或占用。`BudgetPostingR3SubcontractPostgreSqlTests.cs:90` 完工 4 × 10 加材料 2 × 10，只占用一次 60；第 115 行五例拒绝并核对回滚。均使用隔离 PG18 与实际引擎；单价和材料由同事务数据库变更注入。

### R3 必要回归

按 12 月 17 日口径，红态和修复后的两个不同代码版本各构建一次，构建禁用服务器并用隔离输出；所有重步骤均预设 `HEAVY_WAIT=14400`，经 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP11-13-R3-<组>-<步骤>`。每个测试组以 `dotnet test CP6.Tests/CP6.Tests.csproj --no-build --no-restore` 执行，限时 900 秒。命令和完整筛选式在证据根的 `work/run.ps1`、`work/groups.ps1`。修复后 195 次通过、0 失败、0 跳过；生成器与目录检查复用一个测试名，去重 194 项。

- 新增 18，服务组 73（收付款、核销、外注、采购对账、成本适配器、自动凭证、预算守门），预算过账 33（原 31 项及登记映射、同根锁），PGT017 应付 28、应收 39。对应目录为 `cash-cost`、`services`、`budget`、`ap`、`ar`。
- `generate` 1、`catalog` 2、`forward` 1。PG18 生成的 Core 目录、身份依赖分别与提交的 LF blob `1c3518a746ca020cddfc443adf239d8327a63833`、`052222c587e9b08a181b1af805e5ae4207798b27` 逐字节一致（`git hash-object --no-filters`，非 Windows 工作副本换行）。相邻版前滚与 Down 通过。
- 本轮未改变前端、OA、迁移或公开请求，不重跑旧 23 份 TRX、浏览器、前端或全量。没有超 15 分钟的单组。全量留给夜间任务；未触碰真实库或触发 Actions。

## R4：防止同一上下文把待写值与旧凭证一起提交

本节补充 R3 的五类登记准入，不改变未登记账套、公开合同或取号实现。仅在登记分支，付款和收款在取号前将业务时间截到 PostgreSQL 微秒精度，原单、事件和凭证均精确比对该值。共同核验拒绝本笔原单、银行账户和凭证相关的待写项。凭证关联保存后、退出保存点或自有事务前，重新读库核实原单、关联、银行科目、往来方、日期、借贷、原币和汇率；本位币沿用不填外币分录字段的合同。拒绝走原有回滚路径。外注在锁住 PO、行和材料后及财务复核时检查相关跟踪项，按原行 ID 及当前归属识别移出、移入和新增的材料，拒绝时不替调用方保存。

本轮证据根 `D:/CP6-test-artifacts/WP11-13/exec-20261218T144753Z/`。新增筛选 `FullyQualifiedName~CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.WP1113R4_`：`BudgetPostingR4CashPostgreSqlTests.cs` 覆盖四类原单跟踪改写、关联保存后的库内变化、独立提交回读、七位小数、相邻微秒与错日；`BudgetPostingR4SubcontractPostgreSqlTests.cs` 覆盖外层提交及回滚和头、行、材料待写。初次付款保存后探针改已过账分录被原触发器 E-FIN-160 拒绝，改用凭证头时间差一微秒验证最终回读，不计作同条件红转绿。原 AC 其余出口沿用前表；同月取号竞争不在本轮范围。

## R5：外注成本保存后复核与本笔回滚

本轮仅补 BUD-20 登记外注。起点 `53f956886c826c25200eaac4c929c99d478169f6` 已包含本机目标 `5b281b77acdfcb49a600b51845e05a6592643bda`。此前核实的单价、材料可能在财务首次保存时由同一上下文写成其他值，行锁不能阻止该事务自身写入。本次修复不涉及未登记路径、收付款、并发取号、OA、前端、迁移或目录；其余原 AC 和后继出口仍按前表分工。

- `SubcontractService.cs:61` 以锁定且不受跟踪的头、行和材料为依据，绑定当前业务请求、租户、上下文、事务、完工量和微秒业务时间。财务返回后再次查库，比对身份、版本和材料全集，复算加工费、材料与总成本，拒绝待写差异。第 295 行起保存点覆盖预算写入、采番、凭证及复核。失败回滚本笔，解除新项跟踪，恢复既有跟踪值与状态并保留调用方决定权。业务错配沿用 E-PUR-078；未知异常不转为业务成功或拒绝。
- `FinCostServiceAdapter.cs:49` 以原幂等键定位实际凭证，区分已过账重放与新过账；新凭证核 ID、号、状态、来源、日期、借贷和关联待写状态。`BudgetPostingGuardV1.cs:161` 仅对成功写入的外注决定保留原摘要与引用。`BudgetPostingGuardV1.Subcontract.cs:14` 回读实际分录、原件绑定和本事务证明，核对政策、期间、科目映射和生效依据；REQUIRED 以落库分录重新核算各桶额度，排除已计入历史的本笔再逐项比较，不二次占用。内存记录不作为已提交事实。
- 红态复用 `D:/CP6-test-artifacts/WP11-13-VERIFY-R3/funds/results/p001.trx` 的 INT2_VR3_PO_first_financial_save_must_not_mix_costs：行单价 20.01、外层提交，原件 100.04；材料单价 30.01、外层回滚，回滚前原件 100.02。两者原 GL 借方均为 60、证明 1 条、限额 100，均未按预期拒绝。仅证明隔离服务层情形，不推断 HTTP 可触发。
- `BudgetPostingR5SubcontractPostgreSqlTests.cs:68` 移植上述两参及交叉两参，核服务拒绝、外层结束前已恢复、先存标记、再次保存及新上下文零残留。第 104 行覆盖自有事务下保存后材料待写、凭证日期和证明错配；第 144 行覆盖同一外层重试取锁、未提交不可见、重放仅一笔。8 项均通过，只有原两参有同场景红态。
- 证据 `D:/CP6-test-artifacts/WP11-13/exec-r5-20261218T155451Z/`，`work/run.ps1` 保存筛选与命令。十项目 Release 构建一次，0 错误；隔离 PG18 及直接相关外注回归使用 --no-build，`results/cost.trx` 去重 30 通过、0 失败、0 跳过（R5 8、R4 8、R3 6、采购成本服务 5、适配器 3）。无其他组、真实库或 Actions。

## R6：登记外注在最后一次异步核验后同步检查待写项

本轮仅修 BUD-20。R5 的采购待写检查早于预算证明回读，期间同一上下文仍可能产生变化，随外层后续保存入库。起点 `ebb48e58d9212d296a64a068e03333d8a2caeec0`。不改未登记路径、公开合同、共同预算门、取号或其他领域；其余 AC 及五条后继出口沿用前表。

- `CP6.Core/Services/Pur/Contracts/FinCostServiceAdapter.cs:49` 仅在原异步核验通过后返回已核对的不跟踪凭证和分录。原幂等分支仍按已有凭证身份判定。`CP6.Core/Services/Pur/SubcontractService.cs:315` 在判成功前复用锁定的 PO 头、行、材料快照及该凭证，依次同步检查采购和财务待写项，中间不再异步读库。关闭自动检测时显式检测，不改变调用方配置。有差异则沿用 R5 保存点回滚、跟踪恢复与 E-PUR-078。
- 上轮 `D:/CP6-test-artifacts/WP11-13-VERIFY-R4/funds/results/p001.trx` 中 INT2_VR4_cost_late_change_cannot_join_outer_save 的 proof-read 失败：提交后实际成本 100.02，借贷及预算计入额 60，限额 100；voucher-save 是通过对照。仅为隔离服务层模拟，不推断 HTTP 可触发。
- `CP6.Tests/Erp/BudgetPostingR6SubcontractPostgreSqlTests.cs:74` 移植两种时点并补测证明回读时的材料、头、产品行、凭证和分录变化，含关闭自动检测。断言拒绝后跟踪和库内原值恢复、先存标记保留；随后仅新增另一标记并保存、提交，新上下文核对两标记和本笔零残留。本轮证据根 `D:/CP6-test-artifacts/WP11-13/exec-r6-20261219T021004Z/`。
- 本轮阻塞：`build-guard.log:3` 记录 NIGHTLY 占锁，排队 7,866 秒超时（退出码 75）；未启动 Release 构建或测试，未启动本卡 PG。复用上轮红态仅说明缺陷，不证明候选通过。静态差异检查通过；待总控协调重锁并安排验证。
