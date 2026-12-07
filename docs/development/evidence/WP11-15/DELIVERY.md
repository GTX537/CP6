# WP11-15 · GL 冻结审批、决定入站与独立应用

## 基线与执行边界

- 执行 `WP11-15-R1` 及原派工卡。主线 `ca3936ab6244027db5efa38c394b0adca56151c8`，树 `feb30ef74ec48dfa1be68dc20d9241771c6eb4b2`。DEV-1 登记 `CP6:WP11-15`，任务分支 `codex/wp11-15`。开工核对 WP02-10、WP02-13 及拆分任务 WP02-13b、WP11-14、WP12-07 已 DONE。
- 受测产品与测试文件树见验证表。提交 SHA 和含报告的完整树见执行回执。本次使用实际 OA 业务服务和 PostgreSQL，服务身份、财务原件、审批人及政策均登记为隔离 `DEMO` 模拟。
- 基础证据目录 `D:/CP6-test-artifacts/WP11-15/exec-20261207T030145Z/`。首次定向 PostgreSQL 使用 `55440–55442`，OA 既有组使用 `55443–55445`，固定主线对照使用 `55446–55448`，最终 GL、财务和 Core 使用 `55449–55451`。兼容 HTTP 使用卡内 `55455–55464`。

## 原 scope 与验收

| 原 scope 或验收 | 本卡交付 | 原验收映射与证据 |
| --- | --- | --- |
| MANUAL／AUTO 准确 JournalRevision 送审，Outbox 同事务，同意图派发恢复 | MANUAL 核对期间、当前会计主数据选择、累计 makers 和精确借贷金额。AUTO 固定来源、发布政策、完整 READY 计划及适用腿。原修订字节摘要、冻结快照、Submission、原键、待审业务态和 Outbox 同事务保存。派发凭同键先查原结果。 | FIN-GL-01 第 80 行、AC-03-01。`GlSourceApplication.Approval.cs:69`、`:173`，`WP1115_manual_freezes_current_master_selections_exact_amount_and_all_makers`、`WP1115_same_outbox_recovers_lost_dispatch_ack_without_second_submit`。 |
| I0 原 bytes、I1 受信 Subject、三类 Actor、连续流、旧 revision STALE、冲突隔离 | I0 持久保存原字节、摘要和授权审计，返回待验证。I1 读取 OA 原决定和已接受的绑定、时间线、流程、政策及原票据，核对连续性和当前提交。HUMAN 校验原主体、实际处理人及委托，SYSTEM 终态沿用真实人票要求，WITHDRAWAL 绑定原送审人。高序号留存 `GAP`，已写事实稳定复用，矛盾原件单独保存。 | FIN-GL-01 第 81 行、AC-03-03 至 AC-03-07。`GlApprovalFactReceiverV1.cs:107`、`:145`、`:178`，`GlApprovalEvidenceV1.cs:56`、`:103`、`:124`，`WP1115_uncommitted_decision_cannot_apply_and_conflicting_instance_keeps_first_fact`、`WP1115_old_revision_is_stale_and_missing_or_revoked_GL_command_returns_same_error`。 |
| APPLIED／BLOCKED 应用回执链、REJECTED 业务结果、Vue 审批／业务状态分栏 | GL 独立应用命令核对账套、当前授权和政策、期间及事件锁、修订与行版本、已提交决定，说明随原键保存。拒绝回执为 `APPLIED/JOURNAL_REJECTED`，业务为 `REJECTED`。已批准但过账参加者待接入时写 `BLOCKED`，结果键、回执、回执 Outbox 同一事务，连续回执保留 `previousReceiptId`。Vue 分列显示审批、业务及应用状态。 | FIN-GL-01 第 82 行、AC-03-02、AC-03-08、AC-03-10、AC-R2-04。`GlSourceApplication.Approval.cs:196`、`:229`，`GlApprovalStoreV1.cs:197`，`GlJournalApprovalPanel.vue:3`。物理过账成功闭环见剩余出口。 |
| 正例一：拒绝可 APPLIED，Journal 仍 Rejected | 实际 OA 拒绝决定完成 I0、I1、独立应用和 OA 原回执入账。注入应用 COMMIT 回包丢失后，原命令恢复同一结果，原业务不重做。 | AC-03-10。`WP1115_actual_OA_reject_receipt_is_applied_without_posting_and_original_is_recoverable`。 |
| 正例二：同实例矛盾决定隔离，无 Posting | 按同实例、原决定及内容摘要判断，冲突单独写原字节，首个事实及回执保持原样。 | AC-03-07、AC-03-10。`WP1115_uncommitted_decision_cannot_apply_and_conflicting_instance_keeps_first_fact`。 |
| 反例一：回调／HTTP 202 不能直接 Post | 202 只表示冻结送审命令已记录或入站字节待验证。旧回调和旧 Journal writer 继续使用原表，新 Journal ID 无法走旧过账。 | AC-03-02。`GlApprovalFactControllerV1.cs:17`，`WP1115_actual_OA_reject_receipt_is_applied_without_posting_and_original_is_recoverable`。 |
| 反例二：SYSTEM 不能冒充需要真实人票的 HUMAN 审查 | SYSTEM 带准确政策引用时仍核对真实 `ApprovalVoteV2` 数量、原主体、实际处理人和业务读证据。任一 maker 或送审人经委托后仍在排斥集内。`SYSTEM_POLICY` 只接受冻结政策明确列出的非空要求集合和工作流原证。 | AC-03-03 至 AC-03-05。`GlApprovalEvidenceV1.cs:63`、`:103`、`:124`，`WP1115_system_terminal_actor_with_empty_human_votes_is_ineligible`，既有 OA 委托票与历史制单人组。 |
| 撤回与应用竞争 | 同事件锁仲裁。应用先提交后撤回 409。撤回先提交后迟到批准 `STALE`。已记录 BLOCKED 的流保留原回执及精确前序。 | AC-03-06、AC-03-09。`GlSourceApplication.Approval.cs:300`，`WP1115_blocked_receipt_and_withdraw_winner_keep_exact_predecessor_without_posting`、`WP1115_withdrawal_uses_original_submitting_actor_and_OA_native_terminal_proof`。 |

原验收定位为 `docs/development/assessments/20261011/catalogs/commercial-finance.json:51632–51754`、`:52490–52495`。业务绑定样例见 `docs/design-handbook/evidence/operations-reading.json:82482–82490`、`:87885–87897`。固定端点和三型原件引用见 `FIN-GL-01.md:90`、`:96`、`:101` 及其引用原件第 94–110 行。

## OA 追加分支与旧回调

| 文件 | 必要性及兼容证据 |
| --- | --- |
| `CP6.Core/Services/Oa/ApprovalBusinessProfileV2.cs:17–55` | 追加闭合 `Finance GL / FinJournalPost` 和 `GL_JOURNAL_POST`、`GL_REVERSAL_POST`，`gl.journal-approval/1.0`，决定 `/internal/finance-gl/approval-results/v2`，回执流 `/internal/finance-gl/approval-application-streams/`。GL Subject kind 同时确定回执动作及应用单元。五个已有 Owner 继续返回原字段、路由及状态。 |
| `CP6.Core/Services/Oa/ApprovalBusinessEvidenceV2.cs:14–81`、`ApprovalTaskDecisionOwnerV2.ConnectorResume.cs:52–57` | 只为 GL 新增读取冻结原件、投票政策、撤回和人票要求。已获授权的连接器恢复使用 GL 冻结政策和既存人票，浏览器读权仍由原入口判定。旧 Owner 继续调用原证据实现。 |
| `CP6.Core/Services/Oa/ApprovalReceiptIngestionV2.cs:47–78`、`:174–177` | 追加 GL 当前服务、精确 Subject、动作和本地回执原件检查，沿用 Gap、冲突、继续配送及原结果协议。 |
| `CP6.Persistence.PostgreSql/Migrations/Core/20261207030000_GlApprovalV1.cs`、`CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.json` | OA 回执登记和停留记录的白名单追加 `Finance GL`。共享 `complete()` 追加独立 GL 路径，继续按原五个 Owner 的来源校验。审查目录只追加 GL 对象和迁移，并重算 `complete()`。`IdentityDirectoryDependenciesV1.json` 的 SHA-256 与主线一致 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。 |
| `CP6.Core/Services/Wms/ToolApprovalDeliveryV1.cs`、`ToolApplicationDeliveryV2.cs`、`ToolWithdrawalDeliveryV1.cs` | 复用查询优先、租期和回包恢复。GL 使用固定 schema 和分绑定查询，已有调用使用原默认 Profile。 |
| `CP6.WebApi/Program.cs:887–897`、`BackgroundServices/GlApprovalWorkerV1.cs`、`Services/ApprovalReceiptChainTransportV2.cs` | 追加 GL 适配、固定路由的链查询和按配置启用的投递作业。默认不启用 GL 后台作业，隔离夹具仍通过实际 OA Owner 走完整流程。 |
| `CP6.Tests/OwnerPermissionRoutes.cs:367–388`、`CP6.Persistence.PostgreSql/GlJournalPermissionSeedV1.cs` | 按动词和精确路由追加 GL 入口。动作标签 `review-decide`、`review-withdraw` 单独登记，种子未给任何角色增权。 |

| 入口 | 去向与验证 |
| --- | --- |
| `JournalApprovalCallback.cs:18`、`:42` 的旧同步 OA 审批通过调用 | 原同步 API、错误码和通过即写旧凭证语义保留。依赖旧 `BizType/BizId` 与 `Fin_JournalEntry`，本卡 OA 实例来源为精确冻结的 native submission。相关 W618 历史审批、委托与原 writer 用例为兼容证据。 |
| `JournalEntryService.cs`、`JournalEntryController.cs` | 继续承担旧入口。WP11-14 的旧表边界和新来源读门继续生效。对 native journal 调用旧回调时找不到旧凭证，旧 writer 返回 `E-FIN-130`，定向用例核对无 Posting。 |
| `GlJournalControllerV1.cs:105–132`、`GlApprovalFactControllerV1.cs:12–42` | `submit`、I0 及 I1 只记录审批进度。唯一业务应用入口为独立 `apply-decision`，使用原有原键查询和当前授权。 |

## 自查（A–G）

| 项 | 结论与证据 |
| --- | --- |
| A1 | `GlSourceApplication.Approval.cs:33`、`GlJournalControllerV1.cs:135` 复用 GL 读门和缺失响应。`WP1115_old_revision_is_stale_and_missing_or_revoked_GL_command_returns_same_error` 比较存在但撤权与缺失的状态及原错误体。 |
| A2 | `GlSourceApplication.Approval.cs:75`、`:235`、`:294` 先判账套原件可读再按原键查。`GlSourceApplication.cs:310` 共用原结果路径。上述旧修订用例及提交回包丢失用例覆盖。 |
| A3 | `GlSourceApplication.Approval.cs:33` 对 MANUAL 复用草稿字段披露，对 AUTO 复用原来源读门。审批参与人仍过同一账套与动作授权，见 `:340`。 |
| A4 | `CP6.Tests/OwnerPermissionRoutes.cs` 和 `WP1115_native_approval_uses_registered_tenant_bound_service_routes` 以 HTTP 动词和精确模板验证。 |
| B1 | 旧 `JournalApprovalCallback.cs` 业务路径保持，新增 native GL 通过 WP11-14 存量边界隔离。见旧回调表及拒绝应用用例。 |
| B2 | N/A。旧请求 DTO 和路由无变更。新增的 `submit`、`apply-decision`、`withdraw` 使用闭合 DTO，见 `GlSourceApplication.Approval.cs:15`。 |
| B3 | 仅 native GL 活动冻结修订限制再编辑。旧入口语义见旧回调表。`GlSourceApplication.cs:227` 和原 scope 冻结要求对应。 |
| C1 | 后端领域身份以 `Guid` 比较，Vue 复用 `glUuid`。`glJournalApproval.ts:36` 及 `glJournalApproval.spec.ts:40` 比较大写、花括号和规范形式。 |
| C2 | 外部 OA 字段沿用已有 `ApprovalDecisionWireV2.Parse` 与 `ApprovalSubmissionWireV2` 严格校验。应用、撤回和原键沿用 GL 的 Guid 路由模型与 JSON 入口。 |
| C3 | `glJournalApproval.spec.ts:40` 大写及花括号。旧兼容 HTTP 原键测试 `WP1108_original_http_uses_the_ordinary_read_gate_and_hides_missing_keys` 使用大写键。 |
| D1 | 本卡迁移按 `aclexplode` 读取直接 ACL 并结合 schema `USAGE`。`WP1115_forward_preserves_legacy_original_and_derives_GL_only_direct_ACL` 声明继承成员及默认 ACL 验证。 |
| D2 | 同一迁移用例中独立 `versionReader`、`commandReader` 都无法读回执，合法组合有选择性读写。 |
| D3 | 同一用例核对 schema、表、函数 PUBLIC 与纯成员直接授权均为零，成员按组合成功读写、撤组后 SQLSTATE `42501`。 |
| D4 | 迁移从 `20261206234040_CreditPolicyRegistryV1` 前滚。本卡的旧凭证探针在迁移前后比较完整原行摘要，目录生成同时核对既有目录与依赖项。 |
| E1 | `glJournalApproval.ts:92`、`GlJournalApprovalPanel.vue:97` 持久化原键、原请求正文、工作身份，切换身份用 `identityStamp` 读取自己的记录。 |
| E2 | `GlJournalApprovalPanel.vue:97`、`:127`、`:138` 保留不确定结果，确认回滚复用原键，改说明换键，确定响应清理。`glJournalApproval.spec.ts:105` 实际点击“按原键重试”和“查询原结果”。 |
| E3 | `GlJournalApprovalPanel.vue:69`、`:73`、`:175` 对成功、异常及刷新使用同一请求代际、身份、账套、Journal、事件和修订校验。`glJournalApproval.spec.ts:125` 切换凭证后注入迟到应用回执。 |
| E4 | 换账套、凭证或修订、切来源腿、关闭编辑、身份变化均使页面旧请求失效，保留未确认原键供恢复。确定失败、确定回执、已确认回滚后修改说明由 `clearApproval` 统一释放。普通草稿新建、关闭、换账套由 `GlJournalDraftPanel.vue:174`、`:197`、`:256` 的草稿 store 处理，由现有组件按钮用例验证。 |
| E5 | `GlJournalApprovalPanel.vue:54`、`:147` 分别显示已应用的业务 `REJECTED`、技术回滚或原键待确认提示。状态刷新仍核对目标。 |
| E6 | 见下表。`glJournalApproval.spec.ts:22`、`:59` 覆盖两侧同缺、单侧缺、继承字段、空字符串、非有限数字。 |
| F1 | 新独立应用参加原外层 GL UoW，写入后不自行提交。`GlSourceApplication.Approval.cs:69`、`:229`、`:300`。I0／I1 另有明确事务入口。 |
| F2 | GL HTTP writer 复用 `IamAdministrationV1.cs:47` 整笔 40001 重试，其注入覆盖为 `WP1108_lost_commit_acknowledgement_recovers_the_same_period_original`。I0／I1 复用 `EngineeringIterationService.RetrySerialization`，见 `GlApprovalFactReceiverV1.cs:76`。本卡拒绝用例在 GL 应用事务注入 COMMIT 回包丢失并按原键恢复，配送 ACK 另有定向测试。 |
| F3 | 本卡冻结、单条决定和单次回执均按事务提交，多批资金、预算及物理分录原子过账由 WP11-16。 |
| G1 | 见剩余出口及下游依赖表。 |
| G2 | 本卡以真实 OA intake/start/decide/withdraw/receipt 与 PostgreSQL 为资格消费者，真实部署登记与逐腿过账由后续采用。 |

| 表面 | 比较字段 | 缺字段处理 |
| --- | --- | --- |
| `submit` 写响应及原结果 | `commandId`、`journalId`、`eventId`、`revision`、`state`，响应 `approval.submissionId` | 共有标识在意图和响应分别验证为自有非空规范 UUID，修订必须两侧正的安全整数，响应必须具有 `PENDING_REVIEW` 和非空送审标识。初次送审标识由服务端生成。 |
| `withdraw` 写响应及原结果 | 上述共有标识及两侧 `submissionId` | 共有字段两侧逐个校验。结果必须有 `WITHDRAW_PENDING`，不满足时保留恢复记录。 |
| `apply-decision` 写响应及原结果 | 上述共有标识及两侧 `submissionId`、`decisionId` | 两侧都须有非空的送审、决定 UUID。只接受闭合结果状态。拒绝、撤回、受阻、失效分别显示。 |
| 状态查询 | `journalId`、`revision`、`rowVersion`、`approvalState`、`businessState`、`application`、`outcomeCode`、动作布尔值及适用回执身份 | 目标与响应共有标识都须存在。响应每个字段须存在，未送审或未应用时适用的可空字段可显式为 `null`。阶段要求送审或决定身份时，空值和缺字段均拒绝。行版本和说明同时随应用命令原样重试。 |

## 剩余出口与下游依赖

| 剩余出口 | 采用边及验收归属 |
| --- | --- |
| 逐腿实际财务过账、审批成功从 `BLOCKED` 过到 `APPLIED`、完成事实与来源通知 | `task-definitions.json:22644`，WP11-16 直接依赖 WP11-15。承接 AC-03-02 的实际 Posted、AC-03-08 的成功恢复、Posting/Audit/Completion 及下游 Owner 通知。 |
| 真实冲销请求、镜像分录、单独逆向动作和反向业务完成 | `task-definitions.json:22722`，WP11-17 依赖 WP11-16。固定 `GL_REVERSAL_POST` 绑定由本卡交付，真实反向业务原件及 REVERSE_POST 由 WP11-17 采用。 |
| 实际 OA 部署实例、真实审批人、生产服务授权与固定 Policy／Binding／Flow，真实数据和 PrimaryWriter 启用 | `task-definitions.json:31122`、`:31744`、`:32154`，WP14-06、WP14-08、WP14-09 按各自环境阶段引用 WP11-15。每阶段仍需核实批准、实际环境和远端采用。当前 GL 撤回只接受原送审人本人。委托撤回需要真实的 GL 业务授权凭证，已有 OA 任务委托仅用于人票。 |

## 验证与工作区交接

| 验证组 | 通过 | 失败 | 跳过 | TRX SHA-256 | 证据目录下原件 |
| --- | ---: | ---: | ---: | --- | --- |
| OA 绑定 | 10 | 0 | 0 | `cb800b0e79e627a982416b57e52e3fc5d51316daf87ca21948b60673917d7672` | `final-r2-oaBinding/result.trx` |
| OA 协议 | 56 | 0 | 0 | `fe020aa8eca60b69c46a5573f24a9ec486bf7170752af52c5444044f1b38736d` | `final-r2-verified-oa/result.trx` |
| OA 配送 | 30 | 0 | 0 | `8977be5914fb551048633ef335bdc4dd8b14f486c382e235dac423adc31d45ab` | `final-r2-verified-oaDelivery/result.trx` |
| OA 业务消费方 | 106 | 0 | 0 | `2ba701a7e2a48979fa61f3cc5d4d5ced1f5673b0293bfe63c42774a37a180256` | `final-r2-verified-consumers/result.trx` |
| OA 迭代授权补充 | 23 | 0 | 0 | `02016ca322aafd7730c597c111f4b888152cc8a8078e787fe03a34cd6c26d61b` | `final-iteration-followup/result.trx` |
| GL、旧凭证、期间与预算 | 130 | 0 | 0 | `4fe4c09fa485dc03b6b8ebe008b2ef9d0dbc5914330b8d23ead932f75be34e36` | `final-fin/result.trx` |
| GL 最终定向和 OA 原连接器 | 12 | 0 | 0 | `3facaa3ce5d1c015c5b802ce5bb3a257c7df82f04991edf78fd24314fc59083a` | `final-gl-connector/result.trx` |
| 权限反射和种子 | 176 | 0 | 0 | `4e06145fe1196d967cc170dfd330e9c630924d756902bf31020be18287ce2810` | `final-r2-permission/result.trx` |
| Core 审查目录 | 5 | 0 | 0 | `ecd0a0f9ffdb904f890ef28c2a0ef49325affcb15d61618fc72d1c2a9b41681f` | `final-core-review/result.trx` |
| Core 租户身份读取 | 14 | 0 | 0 | `765988f64dac13dd27abe565cfcd39f3a5ac741b6b11315bbf3d9726f5568162` | `final-core-reader/result.trx` |
| Core 业务函数 | 2 | 0 | 0 | `b5665a91eefc0ed32a4eba7ad4dd01ab1bf31bc1682fa7d4d42049609adac15c` | `final-core-functions/result.trx` |
| CRM 身份目录 | 11 | 0 | 0 | `2cbc3526d271b1d1c6a5156cdc4bd1a6e5a4d174d38bf7f209ae3828bd40e5b2` | `final-core-crm/result.trx` |
| Core 安装 CLI | 1 | 0 | 0 | `b92970354d4d6815d4a87d73f78c406d6086ef63a010b58cefec0831d0fe2117` | `final-core-cli/result.trx` |
| Core 安装恢复 | 1 | 0 | 0 | `251b1817d935f6b32a70846527a3569cbed06ab4129394cf5af310e5448e14bf` | `final-core-recover/result.trx` |
| Core 配置与授权（复用通过项） | 24 | 0 | 0 | `207168f562d6c05626c26b59069b5361da484c1620b9a96df85de60e18d7acd0` | `final-core-catalog/result.trx` 的通过项 |

Vue 凭证审批、凭证草稿与原键组件规格 14／14，`vue-tsc --build --force` 和 Vite 构建均通过。Vitest JSON 原件 `final-r2-frontend/vitest.json`，SHA-256 `a4f8100661d740518978e679d8884bc73fe90bbc20ce7197bf7e09b14127b426`。

| 固定主线对照 | 候选有效验证 | 主线有效验证 | 主线 TRX SHA-256 |
| --- | --- | --- | --- |
| `Explicit_installation_and_read_only_inspection_use_the_real_cli_and_target_identity` | 1 通过 | `main@ca3936ab` 1 通过 | `13d7014b2f5f584b3b224e521f3beab44efd621a96e5bcbfd7840dc967c8dd55` |
| 其余受影响集 | 见上表 | 无实际失败方法需对照 | — |

验证以 PostgreSQL 18、.NET SDK 10.0.404 和 Node 20.19.0 为本地输入。最终产品与测试树为 `6bc9abfd3f8bf3cc5e46c54d8ea39e89690a1839`。OA 绑定、协议、配送、业务消费方、权限和前端沿用验证树 `e3649ba0e27430094131169b96a261840b2db817` 的结果。最终增量只涉及 GL 后台恢复取政策、OA 连接器入口的 GL 分支和相关定向测试。最终树单独验证了原 OA 连接器、GL 全部定向项、迭代授权补充、财务及 Core。

运行器曾把部分套件的 PostgreSQL 端口传成 `-`。笔误只造成夹具初始化失败，已改为显式数字端口。Core 首次把多个 xUnit 集合放进同一个新建根目录，导致后续集合拒绝复用。配置和授权测试在该次运行实际通过 24 项，剩余集合随后使用独立根目录。安装夹具的程序最终固定为实际的 `CP6.TenantStorage`，候选和 `main@ca3936ab` 的同名方法均通过。

复核席位时有一次状态输出超出单次回读限额，随后只保存本卡及并行席位相关字段。一次 CLI 探针产生的系统临时文件已收回本卡临时目录。

| 预检排除 | 用例／组 | 结果 |
| --- | --- | --- |
| OA 动态 HTTP／TLS | `App_intake_real_http_service_signature_token_registry_scope_and_revocation_are_required`、`App_receipt_real_http_current_service_and_subject_protect_pending_and_recorded_queries`、`App_fact_real_http_registered_service_token_and_subject_grant_protect_receive_and_queries`、`Decision_delivery_actual_C02_TLS_receiver_lost_ACK_and_current_read_recovery`、`Receipt_recovery_actual_TLS_C02_signed_chain_resumes_after_lost_page`、`Tool_delivery_actual_C02_token_endpoint_HTTP_intake_lost_ACK_and_read_only_recovery`、`Application_receipt_delivery_actual_TLS_C02_original_ack_loss_and_read_only_recovery` | 未跑，原因：席位并行。 |
| 业务消费方动态 HTTP／TLS | 受控文档、要求集、迭代、库位规则的 `*actual_C02_TLS*` 送审及完整投递用例。当前授权 HTTP 用例在支持固定端口时纳入既有组。 | 未跑，原因：席位并行。 |
| IdentityDirectory 动态 HTTP | `IdentityDirectoryConfiguredHttpMatrixTests`、`IdentityDirectoryConfiguredHttpPostgresTests`、`IdentityDirectoryHttpPostgresTests` | 未跑，原因：席位并行。 |
| 慢旧订单／预算整图 | 无关 OrderPriceCorrection 慢组及固定排除的 `PGT017_budget_native_start_defers_the_connector_and_rolls_back_the_linked_graph`。从同一 partial 测试类只选本卡相关 OA、期间、预算和旧凭证审批方法。 | 未跑，原因：派工卡验证范围。 |


## 改动文件

```text
CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.json
CP6.Core/Services/Fin/GlApprovalEvidenceV1.cs
CP6.Core/Services/Fin/GlApprovalFactReceiverV1.cs
CP6.Core/Services/Fin/GlApprovalStoreV1.cs
CP6.Core/Services/Fin/GlPostingPlanV1.cs
CP6.Core/Services/Fin/GlSourceApplication.Approval.cs
CP6.Core/Services/Fin/GlSourceApplication.cs
CP6.Core/Services/Fin/GlSourceContractV1.cs
CP6.Core/Services/Fin/GlSourceStoreV1.cs
CP6.Core/Services/Fin/JournalApprovalCallback.cs
CP6.Core/Services/Oa/ApprovalBusinessEvidenceV2.cs
CP6.Core/Services/Oa/ApprovalBusinessProfileV2.cs
CP6.Core/Services/Oa/ApprovalReceiptIngestionV2.cs
CP6.Core/Services/Oa/ApprovalTaskDecisionOwnerV2.ConnectorResume.cs
CP6.Core/Services/Wms/ToolApplicationDeliveryV2.cs
CP6.Core/Services/Wms/ToolApprovalDeliveryV1.cs
CP6.Core/Services/Wms/ToolWithdrawalDeliveryV1.cs
CP6.Persistence.PostgreSql/GlJournalPermissionSeedV1.cs
CP6.Persistence.PostgreSql/Migrations/Core/20261207030000_GlApprovalV1.cs
CP6.Tests/Erp/GlJournalApprovalPostgreSqlTests.cs
CP6.Tests/Fin/GlApprovalMigrationPostgreSqlTests.cs
CP6.Tests/Fin/GlJournalPermissionAttributeTests.cs
CP6.Tests/OwnerPermissionRoutes.cs
CP6.WebApi/BackgroundServices/GlApprovalWorkerV1.cs
CP6.WebApi/Controllers/Fin/GlJournalControllerV1.cs
CP6.WebApi/Controllers/Internal/GlApprovalFactControllerV1.cs
CP6.WebApi/Program.cs
CP6.WebApi/Services/ApprovalReceiptChainTransportV2.cs
cp6.web/src/views/fin/GlJournalApprovalPanel.vue
cp6.web/src/views/fin/GlJournalDraftPanel.vue
cp6.web/src/views/fin/glJournalApproval.spec.ts
cp6.web/src/views/fin/glJournalApproval.ts
docs/development/evidence/WP11-15/DELIVERY.md
```

任务分支保留在本地 DEV-1，席位保持登记，待总控按裁定复核。工作区移交状态及提交 SHA／树见执行回执。临时 PostgreSQL、编译和诊断目录已清理，验证原件保留在执行证据目录。合并、真实库迁移、发包和部署仍由治理流程授权。

## R2 回执链补缺与主线目录重生成

Main 线 DEV-1 在 `codex/wp11-15` 接续。起点 `50359bdfbbec5d080914966a04158ca3ea7bec6a`，合入已核实的主线 `18250c16c47b7641c11f59d3ef7647141afa3209`（WP04-14）。直接前置 WP02-10、WP02-13、WP11-14、WP12-07 和拆分余卡 WP02-13b 在状态台账均为 DONE。复核 FAIL 原件为 `D:/CP6-test-artifacts/WP11-15/coord-verify-20261207T054415Z/RECEIPT.md`，独立探针见该目录下 `CoordGlApprovalProbes.cs:97–132` 和 `trx/probe/gl-approval-probes/run.log:9–27`。

WP12-07 的 TxR 仅推进连续回执。原 OA-APP 规范 §16.5 第 677 行规定用注册 action 映射应用单元。链页与入站登记须使用同一个 Owner 应用单元。WMS 库位规则、PLM 受控文档与要求集用各业务原件标识，PLM 迭代以 `PLM_ITER_REVIEW_DECISION` 为应用单元。GL 的本卡迁移 `20261207030000_GlApprovalV1.cs:289–294` 将应用单元固定为回执 `action`。GL 产出回执与 OA 入站均用冻结 `SubjectKind`。`GlApprovalFactReceiverV1.cs:308–310` 复用 `ApprovalBusinessProfileV2.ApplicationUnit`，两个绑定分别输出 `GL_JOURNAL_POST` 和 `GL_REVERSAL_POST`。此修复只涉及 GL 读取链页的应用单元。两种绑定经同一入口映射核对，真实冲销原件、独立请求与镜像分录写者归 WP11-17，当前回归通过 GL 凭证真实链路执行。 [WP12-07 回执合同](../../approval-receipt-return-v2.md)

`GlJournalApprovalPostgreSqlTests.cs:300–388` 新增 `WP1115_second_gl_receipt_first_recovers_the_chain_and_rejection_in_oa`。隔离 PostgreSQL 内先产生 `BLOCKED` 第 1 版，再产生 `APPLIED/JOURNAL_REJECTED` 第 2 版，向 OA 先投第 2 版并确认 202 及缺失第 1 版。授权的模拟服务送回真实 GL 链页，OA 恢复调用分页并核对已入历史的顺序、准确前驱及终态原件，GL 过账腿计数为零。红态在 `RECOVERED` 断言处实际得到 `RECEIPT_CHAIN_CONFLICT`，证据为 `rework-r2-20261207T075811Z/trx/red-for-review/run.log:7–25`，TRX SHA-256 `91ab2c208b994b5a21cfd3e4511a21700e7bd125ba4617b3a0fa640b7d5963cf`。

### Core 审查目录

`git merge --no-ff origin/main` 的唯一冲突为 `IdentityDirectoryCoreCatalogV1.json`。依据 MAIN-HEALTH-05 R2，在 PostgreSQL 18 通过 `CP6_CORE_REVIEW_OUTPUT` 运行 `IdentityDirectoryCoreCatalogPostgresTests.Reviewed_catalog_matches_packaged_migrations`。生成器 1 通过，TRX SHA-256 `c6afccab5a1ac031e5208b0e27652f14b99449cc7a56cfa06457efb3c6a51d00`。`OwnerPermissionRoutes.cs:115–121,394–397` 与 `Program.cs:887–897,1165–1166` 保有销售草稿与 GL 审批两侧登记。

| 目录项目 | 相对 `origin/main` 的差异 |
| --- | --- |
| 迁移历史 | 329 → 330，仅增加 `20261207030000_GlApprovalV1`，主线 `20261207020000_SalesOrderDraftV1` 保留。 |
| 函数 | 738 → 743，新增 5 项。既有 `cp6_approval_receipt_v2.complete()` 的定义摘要更新为原 GL 迁移的值。 |
| 触发器 | 2396 → 2413，新增 17 项。 |
| 身份依赖基线 | 生成、主线、返工起点与工作区文件逐字节一致。SHA-256 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。 |

对照脚本将每个新增及修订对象与原 GL 候选相对原主线的增量逐项比对，结果完全相同。重生成的目录 SHA-256 为 `fb74feb46d6a0c983cc8a1222e812a5a39e85c69244b7ea5f944500f324e7be2`，对象清单见 `D:/CP6-test-artifacts/WP11-15/rework-r2-20261207T075811Z/catalog-comparison.json`。

### R2 验证原件

绿态见 `rework-r2-20261207T075811Z/trx/final-gl/run.log:15`。同一用例恢复到 `RECOVERED`，OA 连续版本为 `2`，缺口清除，历史顺序及终态原件均匹配 GL。GL 审批组 10 项通过，TRX SHA-256 `79adb992252f9f8506eaf206f7e9bb1fd8b59d17cb35de4f8ad8d016f9118e5e`。

PostgreSQL 迁移组 16 项断言通过，0 失败、0 跳过。组退出码 1 来自 `TenantManagementPostgres` 夹具 `DisposeAsync` 停止超时，见 `trx/final-migration-pg/run.log:23–35`。本卡 PostgreSQL 后续完成关闭，见 `logs/migration-pg-shutdown.txt`。此次只执行一次最终迁移组。

前端 `glJournalApproval.spec.ts` 6 项通过，Vitest JSON SHA-256 `325d5485efce3637d85ce3540a6b73e70fe45bfa49c701642618121e89332e5a`。首次类型检查的隔离快照缺 SDK 与仓内合同输入。补齐同一提交的配套路径后，`vue-tsc --build --force` 退出码 0，Vitest 通过结果直接复用。首次席位状态输出超出单次回读限额，随后只回读本卡及三席摘要。第一次目录生成的 PostgreSQL 根目录未使用夹具要求的前缀，修正启动脚本后独立生成成功。

动态 HTTP／TLS 方法按预检排除，原因是席位并行，清单见 `trx/preflight-oa/excluded.txt`。用例使用隔离模拟服务与审批数据，未执行真实环境迁移或部署。最终分组计数、退出码及 TRX SHA-256 见 `D:/CP6-test-artifacts/WP11-15/rework-r2-20261207T075811Z/TRX-SHA256.tsv`。

### R2 自查表

| 项 | R2 核对与证据 |
| --- | --- |
| A1 | 链页仍在返回前调用 `Subject` 和 `Final`，见 `GlApprovalFactReceiverV1.cs:277–278,307`。最终 GL 组复测 `WP1115_old_revision_is_stale_and_missing_or_revoked_GL_command_returns_same_error` 的读门同体。 |
| A2 | `GlSourceApplication.Approval.cs:75,235,294` 的范围门和原键恢复沿用原设计，复测 `WP1115_same_outbox_recovers_lost_dispatch_ack_without_second_submit`。 |
| A3 | 复查 `GlApprovalFactReceiverV1.cs:260–265,275–278,307`，普通结果与链页共用 `Subject`、`Final`。 |
| A4 | `OwnerPermissionRoutes.cs:115–121,394–397` 及 `WP1115_native_approval_uses_registered_tenant_bound_service_routes` 对照动词与模板，合并两侧均保留。 |
| B1 | `GlApprovalFactReceiverV1.cs:308–310` 只计算 GL 链页返回值，既有 Owner 仍走各自入口。最终 OA 业务组复测 WMS、PLM 回执。 |
| B2 | N/A。R2 无请求 DTO、HTTP 路由与状态码改动。 |
| B3 | N/A。R2 的行为修正限于 GL 链页应用单元。旧回调边界按本报告的旧回调去向表执行。 |
| C1 | GL 应用单元取闭合绑定 `SubjectKind`。实例、流和前驱仍按 `Guid` 比较，见 `ApprovalReceiptRecoveryV2.cs:170–182` 和 `WP1115_second_gl_receipt_first_recovers_the_chain_and_rejection_in_oa`。 |
| C2 | `GlApprovalFactReceiverV1.cs:270–274` 的链页输入与 `ApprovalReceiptRecoveryV2.cs:176–183` 的回执解析使用既有规范。 |
| C3 | `glJournalApproval.spec.ts:43` 的“UUID 按值比较”覆盖大写与花括号。 |
| D1 | `20261207030000_GlApprovalV1.cs:306–389` 与 `WP1115_forward_preserves_legacy_original_and_derives_GL_only_direct_ACL` 核对原 ACL 直接持有人。 |
| D2 | 同一迁移用例按版本读者、命令读者分别检查回执读取权限。 |
| D3 | 同一迁移用例核对 PUBLIC 与纯成员直接授权为零、合法组读取写入以及撤组失权。 |
| D4 | 同一迁移用例比较前滚前后原凭证。目录生成对照 `catalog-comparison.json` 验证身份依赖基线和增量。 |
| E1 | `glJournalApproval.ts:92` 与 `glJournalApproval.spec.ts:50` 核对原键、原正文和身份切换。 |
| E2 | `GlJournalApprovalPanel.vue:97,127,138` 与 `glJournalApproval.spec.ts:105` 核对确认回滚复用原键、结果未确认保留原键。 |
| E3 | `GlJournalApprovalPanel.vue:69,73,175` 与 `glJournalApproval.spec.ts:125` 核对凭证切换后迟到响应失效。 |
| E4 | N/A。R2 无草稿入口改动。已交付入口清单及组件按钮证据见本报告原自查 E4。 |
| E5 | `GlJournalApprovalPanel.vue:54,147` 区分已应用业务拒绝与技术回滚。`glJournalApproval.spec.ts:65,105` 分别覆盖这两类状态。 |
| E6 | `glJournalApproval.spec.ts:29` 核对两侧同缺、单侧缺、空串、继承以及非有限数。必需字段的缺失处理见本报告前端回执比较表。 |
| F1 | `GlSourceApplication.Approval.cs:229–296` 的业务应用随外层 GL 事务提交。新测试 `GlJournalApprovalPostgreSqlTests.cs:350–365,379–386` 证实回执恢复调用在 OA 事务外读取 GL，恢复后无 GL 过账腿。 |
| F2 | `WP1115_actual_OA_reject_receipt_is_applied_without_posting_and_original_is_recoverable` 在 COMMIT 回包丢失后按原键恢复。`WP1108_lost_commit_acknowledgement_recovers_the_same_period_original` 覆盖既有期间恢复。 |
| F3 | N/A。R2 不写多批次分录或预算，逐腿过账归 WP11-16。 |
| G1 | 剩余出口表映射 `task-definitions.json:22644,22722,31122,31744,32154`。合并主线后的回执仍保留实际部署、过账和冲销采用出口。 |
| G2 | `WP1115_second_gl_receipt_first_recovers_the_chain_and_rejection_in_oa` 通过实际 OA Intake、OA 决定、GL 业务应用和 OA TxR，运输用隔离模拟调用真实链页。 |

### R2 最终受影响组与交接

最终候选后端 566 通过、0 失败、0 跳过。各组使用 .NET SDK 10.0.404、PostgreSQL 18.6 和 Node 20.19.0。独立目录生成和设计红态分别计数。

| 验证组 | 通过／失败／跳过 | 进程退出码 | TRX SHA-256 |
| --- | --- | ---: | --- |
| GL 审批 | 10／0／0 | 0 | `79adb992252f9f8506eaf206f7e9bb1fd8b59d17cb35de4f8ad8d016f9118e5e` |
| GL 前滚迁移 | 1／0／0 | 0 | `906307397fb283270b5099ab84a42b03f94e01c11c1237c0490dfbb8381aa36f` |
| 旧凭证 | 24／0／0 | 0 | `c9a5fabebac38366d5e6efd9735120ffe15c6efe76be9571356787be2f3d8b99` |
| GL 来源 | 8／0／0 | 0 | `edb2e3b846529f9fe8f00dc62f9cd6d19637e49bfb434ce3d69dd75b8522f50f` |
| 会计期间与期间门 | 43／0／0 | 0 | `7f71710c79930c3cf24fe9981d01ad572e147fdc832dbc5db1860cfeba4fa25b` |
| 销售草稿 | 14／0／0 | 0 | `54ecbce81418bd73f4f533b9e8d61284435223cc0a10be8c607efdfa96219c27` |
| OA 审批协议 | 88／0／0 | 0 | `6e0a4b19a613610fee4fd6540cdb2919e53067c55b6bfb27e1aa9d2608856250` |
| PLM 审批 | 91／0／0 | 0 | `aeeba94123f5119533bc4bee85801d1806b0418a0c47bea9864daef137f8cffb` |
| WMS 库位规则和 Tool 投递／应用 | 45／0／0 | 0 | `213a999845de6d7a1c6eedf1b59fc77a0fd076fa46b86ef7412db44b9f7c900d` |
| Tool 申请、审批和撤回 | 25／0／0 | 0 | `333b1033046f306df3ca2ce728126d205a533055de2d615e33df9176ef5ab40b` |
| PostgreSQL 迁移 | 16／0／0 | 1 | `84ad10ee2f6f415fc62c6d5670812cb9101fb489367111bff5e9dc9a032de673` |
| 迁移单元 | 11／0／0 | 0 | `950e376f6ffac829d61fd13f4ffbcad559f61d924440a4a0baa21a6ffae4c6ec` |
| Core 审查目录 | 5／0／0 | 0 | `ae724bcd7f620ba47ca5bf8c5db8875cbec9ac5410ca4cf23bddd601534c7687` |
| 权限反射与种子 | 185／0／0 | 0 | `9299409d3f7bc06b207047c736786a9a2e5d9d5012f55294d3fcb979c6f894d8` |

集中审查覆盖相对最新主线的 33 个路径，利用独立复核原件和文件同一性核对延续原 27 项结论，复查 6 个有差异的路径。此次产品修复限于 GL 链页返回值，回归新增隔离模拟服务、准确 Subject 和两版原回执。合并后的销售草稿与 GL 审批分别由 API 及权限用例验证。完整差异、路径核对与凭据筛查证据见执行目录。

隔离编译输出、前端快照及 PostgreSQL 数据于 2026-12-07 09:34:47 UTC 清理。卡内端口全部释放。两个 R2 提交保存在本地 `codex/wp11-15`，DEV-1 仍登记 WP11-15，交总控复核。提交及树对照见执行回执。

## R3 主线合并与台账登记

[Draft PR #1393](https://github.com/GTX537/CP6/pull/1393) 用于同一分支提交产品候选与卡级台账。产品候选为 `09e452d9dc847ab9fcad6d41ae96e20cb4789d49`，树 `6b8ae6922983531d386630e3ac01468e0c753896`，合并主线 `8fda719ab133c4a103b106c7629c085f800c77b2`（#1392，WP11-06）。`merge-tree --write-tree origin/main HEAD` 与产品候选树一致。台账在 Draft PR 合并受保护主线且总控核实远端同时包含产品与台账提交后生效。FIN-GL-01 保持开放。

### 执行、复核与裁定

| 轮次 | 结论与原件 |
| --- | --- |
| 首轮开工核对 | BLOCKED。OA 封闭准入缺 GL。原件 `D:/CP6-test-artifacts/WP11-15/exec-20261207T025425Z/DELIVERY.md`。 |
| 总控裁定与 R1 | 按 `D:/CP6-test-artifacts/WP11-15/WP11-15-RULING-R1-CARD-20261207.md`，参照 PLM／WMS 先例追加 GL 分支。R1 后端 601 通过、0 失败，Vue 14 通过、0 失败。原件 `D:/CP6-test-artifacts/WP11-15/exec-20261207T030145Z/DELIVERY.md`。 |
| 总控独立复核 | FAIL。候选定向 583 项通过。链页 `applicationUnitId` 与 OA 入站异源，补链出现 `RECEIPT_CHAIN_CONFLICT`。唯一阻塞及探针见 `D:/CP6-test-artifacts/WP11-15/coord-verify-20261207T054415Z/RECEIPT.md`。 |
| R2 返工与总控直接复核 | 补链回归先红后绿，后端 566 通过、0 失败。迁移广组的 16 项断言通过，夹具清理超时单列。总控按 R3 派工卡直接复核差异判 PASS，链页与入站共用 `ApprovalBusinessProfileV2.For(GlOwner).ApplicationUnit(...)`。 |
| R3 执行侧核对 | 仅 Core 审查目录冲突，按 MAIN-HEALTH-05 R2 重生成。销售草稿、信用和 GL 审批的路由、DI 与种子登记均保留。定向结果见下表。总控独立核对待执行。 |

| R3 验证组 | 通过／失败／跳过 | 退出码 | TRX SHA-256 |
| --- | --- | --- | --- |
| Core 目录生成器 | 1／0／0 | 0 | `fef57fd91a4f213e36f83ad2d63b4608f0b273cb2c4c7d486069fed391b9541b` |
| Core 目录守卫 | 5／0／0 | 0 | `a567c95d70b740aa265300e76b5dcd1461b533d2fcb5cebe15c94396f5fcc9ed` |
| GL 审批 | 10／0／0 | 0 | `4afd2bd5f657f7542a66dfd192ea742482a59c382ce7af6d0767b8eed8577fc7` |
| GL／信用前滚迁移 | 2／0／0 | 0 | `8811742f24d0814dd86b638e66a5bdfca802ae4c791feb8ab3b856901a3a8ab0` |
| 信用敞口 | 3／0／0 | 0 | `24ba344d7354022f93db5d561d9def527fb225531e92c5db061971f40118066a` |
| 权限反射 | 35／0／0 | 0 | `8ec3b2b8fa398bfb1123a781ad40effc0fc9e2330d3e8e7da42290d521b80ff1` |
| 权限种子 | 89／0／0 | 0 | `71bc4bb99ee1b3f8c0bf5fc13dc0f0104ea5858a24e5d1959eb90fabe33829db` |

最终定向 144 项通过、0 失败、0 跳过，生成器单列。迁移组进程退出 0，夹具正常清理。使用 PostgreSQL 18 隔离实例、卡内端口及模拟原件。全量、动态 HTTP 宿主、前端重跑和真实环境不在 R3 定向范围。证据目录为 `D:/CP6-test-artifacts/WP11-15/merge-r3-20261207T095105Z/`。

### 有效时间与迁移登记

- 首轮 02:53:50→03:00:26（396 秒）、R1 03:01:27→05:41:35（9,608 秒）、R2 07:57:31→09:36:10（5,919 秒），小计 15,923 秒。各轮以派工目录 launch.ps1 写入至 run.done 为准，R3 以 2026-12-07T09:49:45.164904+00:00 至 2026-12-07T10:05:15.653691+00:00 估计 930 秒（估计，以原件为准）。不计轮间等待和总控复核。
- 累计 16,853 秒，M 卡预算 14,400 秒，超出 2,453 秒计入缓冲，未达 21,600 秒强制拆卡点。首轮开工核对发现 OA 封闭准入缺 GL，经总控裁定扩入本卡。独立复核 FAIL 后返工回执链，R3 合并 #1392 并重生成审查目录。
- 新增前滚 `20261207030000_GlApprovalV1`。相对新主线，Core 审查目录新增 1 条迁移记录、5 个函数、17 个触发器，`cp6_approval_receipt_v2.complete()` 更新 GL 分支定义摘要，未移除对象。依赖基线 SHA-256 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`，生成结果与新主线逐字节一致。
- `GlJournalPermissionSeedV1` 追加 GL 审批动作，OA 的业务 Profile、证据及回执入站追加 GL 封闭分支，连接器恢复沿用同源证据。WMS `ToolApprovalDeliveryV1`、`ToolApplicationDeliveryV2`、`ToolWithdrawalDeliveryV1` 保留已交付入口并供 GL 适配。

### 剩余目标出口

WP11-15 卡级验收采用本报告证据。WP11-16、WP11-17 承接实际逐腿、业务完成和冲销。WP14-06、WP14-08、WP14-09 承接真实 OA、跨域证据和环境采用。原 WP11-62 的 AR 义务、资金核销和历史 Cut 缺口依据 [WP11-62 剩余出口](../WP11-62/DELIVERY.md#原-ac-与后续出口) 分别归入 WP11-26、WP11-28、WP11-34 及其明示接续任务。目标审查的 79 项原 AC、28 项必需修订的通过计数保持原值。
