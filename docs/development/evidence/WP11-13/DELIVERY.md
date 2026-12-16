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
| BUD-19 | WP1113_two_automatic_sixties：剩 100 双 60 只有一笔入账，同桶先合并，预检不是凭证。 |
| BUD-20 | WP1113_registered_automatic_post 和 WP1113_legacy_callback：自动与手工必须取政策，NA 保存原政策引用；真实镜像经同一门。 |
| BUD-21 | 历史跨期镜像归 WP11-48，当前守门按期间记录两侧。本卡未改变旧红冲凭证日期约定。 |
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
