# WP14-11 原例与证据索引

行号为原 FAILED.tsv 物理行号，含表头。来源为本机 `D:/CP6-test-artifacts/COORD/REPORTS/NIGHTLY-FAIL-LEDGER/REPORT.md` 第 29–43、53–60、173–209、211–315 行。四列依次是 2026 年 12 月以下四批，`pNNN:行` 指该批 results 下同名 TRX 的结果块起行，横线表示未跑到。前三批位于 `D:/CP6-test-artifacts/COORD/REPORTS/NIGHTLY-1222-TRIAGE/keep/<批次>/results/`，末批位于 `D:/CP6-nightly/<批次>/run/results/`。

|18 日|19 日|20 日|22 日|
|---|---|---|---|
|20261218T170004Z-5b281b77|20261219T170123Z-ea981fff|20261220T170005Z-9ba10337|20261222T170005Z-a5345809|

## 环境影响清单

这 23 例只查前置，业务断言均未执行。43、44 的 18 日结果沿用派工表，20 日按摘要保留参数，p097:11、37 两段初始化异常不能按顺序分配给参数。

|清单行|组|带参全名|18 日|19 日|20 日|22 日|
|---:|---|---|---|---|---|---|
|4|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.Http_cut_proves_empty_or_exact_results_and_refuses_stale_pages`|败 p003:194|败 p003:137|败 p003:18|—|
|5|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.Http_receipt_only_then_current_actor_prepares_and_reads_original`|败 p003:126|败 p003:80|败 p003:122|—|
|6|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.Revised_auth_lost_after_commit_reply_is_unknown_until_http_original_read`|败 p003:22|败 p003:107|败 p003:180|—|
|7|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.Revised_auth_missing_identity_uses_closed_problem_before_owner_dispatch`|败 p003:87|败 p003:148|败 p003:80|—|
|8|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.Revised_http_ack_only_after_durable_receive_or_quarantine`|败 p003:41|败 p003:19|败 p003:101|—|
|9|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.Revised_http_problems_bind_strong_preconditions_limits_and_current_rights`|败 p003:168|败 p003:30|败 p003:70|—|
|10|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.Revised_http_retry_when_transport_commit_cannot_be_confirmed`|败 p003:11|败 p003:195|败 p003:8|—|
|11|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.Revised_http_unknown_never_retries_or_rejects_and_original_key_recovers`|败 p003:142|败 p003:119|败 p003:163|—|
|12|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.S_candidates_bound_waiter_is_unique_read_only_and_old_reference_expires_on_promotion`|败 p003:55|败 p003:57|败 p003:148|—|
|13|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.S_candidates_first_delivery_after_wrong_predecessor_is_a_bound_conflict_without_effect`|败 p003:178|败 p003:93|败 p003:138|—|
|14|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.S_candidates_waiting_and_predecessor_conflict_share_one_stable_position_across_pages`|败 p003:109|败 p003:174|败 p003:52|—|
|15|E01|`CP6.Tests.Erp.CommercialIntakePostgreSqlTests.S_detail_hash_conflict_requires_visible_original_and_preserves_command_preconditions`|败 p003:73|败 p003:9|败 p003:33|—|
|27|E01|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Commercial_directory_routes_engineering_original_to_WP0560`|败 p030:57|败 p041:53|败 p037:17|—|
|37|E02|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.PGT017_OIDC_family_logout_and_order_write_take_the_same_root_first(logoutFirst: False)`|过 p048:137|—|败 p097:86|—|
|38|E02|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.PGT017_OIDC_family_logout_and_order_write_take_the_same_root_first(logoutFirst: True)`|过 p048:41|—|败 p097:73|—|
|39|E02|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.PGT017_access_only_logout_and_business_share_the_commit_fence(native: False, logoutFirst: False)`|过 p048:116|—|败 p097:21|—|
|40|E02|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.PGT017_access_only_logout_and_business_share_the_commit_fence(native: False, logoutFirst: True)`|过 p048:77|—|败 p097:60|—|
|41|E02|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.PGT017_access_only_logout_and_business_share_the_commit_fence(native: True, logoutFirst: False)`|过 p048:128|—|败 p097:99|—|
|42|E02|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.PGT017_access_only_logout_and_business_share_the_commit_fence(native: True, logoutFirst: True)`|过 p048:21|—|败 p097:47|—|
|43|E02|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.PGT017_admitted_credential_write_commits_even_when_it_invalidates_its_own_session(policy: False)`|过 派工表|—|败 p097:258|—|
|44|E02|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.PGT017_admitted_credential_write_commits_even_when_it_invalidates_its_own_session(policy: True)`|过 派工表|—|败 p097:255|—|
|30|E03|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.FormFiles_actual_HTTP_scans_binds_downloads_exact_bytes_and_denies_current_hidden_or_forged_scope`|败 p036:22|败 p062:15|败 p056:32|—|
|32|E04|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Label_gateway_actual_Main_cold_recovery_does_not_print_twice`|败 p040:68|败 p079:8|败 p069:45|—|

## 定向复验清单

各行对应下文同号实测。旧批源码、制品和共享前序与本次不等价，且缺少关键阶段观测。旧批通过不作为本次成功复用。

|清单行|组|带参全名|18 日|19 日|20 日|22 日|
|---:|---|---|---|---|---|---|
|53|U01|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.RepExecution_HTTP_independent_approval_dispatch_move_and_original_receipt`|败 p062:10|—|—|—|
|54|U01|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.RepExecution_current_independent_approver_revocation_blocks_final_stock_effect`|败 p062:178|—|—|—|
|79|U02|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.StockMove_native_deadlock_restarts_real_rep_completion_with_original_key_and_one_receipt`|败 p070:586|—|—|—|
|16|U03|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests+FxHistoryAdmissionPostgreSqlTests.Three_ports_match_original_rfq_facts_including_the_exact_reference_and_bound_result`|败 p001:2621|败 p001:5049|败 p001:1719|过 p002:9|
|97|U04|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Wp0520_fb01_011_submitter_manager_cannot_approve_while_an_independent_cosigner_has_a_pending_task`|败 p084:45|—|—|—|
|101|U05|`CP6.Tests.Persistence.Tenancy.IdentityBaselineHttpPostgresTests.Writes_between_pages_snapshots_and_final_directory_reject_the_attempt_and_fresh_attempt_recovers`|过 p007:34|过 p007:51|败 p007:52|—|
|25|U06|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Business_partner_wp04_03_seven_field_original_late_projection_and_proven_correction_keep_exact_history`|败 p029:65|过 p039:9|过 p035:20|—|
|47|U07|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.PGT017_space_source_metadata_worker_commit_uses_current_tenant(phase: "excel-preview", order: "pause-first")`|败 p056:27|—|过 p144:9|—|
|26|U08|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Carrier_two_native_blocked_event_appends_preserve_both_accepted_observations`|过 p029:10|过 p041:47|败 p037:71|—|
|31|U08|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Gl_owner_scans_child_and_role_intervals_and_rejects_invalid_new_uses`|败 p037:85|过 p065:14|过 p058:9|—|
|88|U09|`CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Tool_actual_usage_new_tenant_capabilities_do_not_grant_record_policy_recognize_or_apply`|败 p074:34|—|—|—|

## 首次执行与取证方式

- 证据根同 [交付说明](DELIVERY.md)。`run/cases.json` 为 11 行全名，`run/logs/discovery.log` 为一次总发现，`run/partitions.json` 和 `run/logs/pNNN.list.log` 为分区与执行前核名。`run/results/pNNN.trx` 保留结果，以下位置为 TRX 物理行。用脱敏回读的 testName、参数、开始时刻、耗时与 outcome 逐项对齐，`run/pNNN-index.json` 按开始时刻排序。表内秒数为用例耗时，分区耗时另含夹具与启动。
- 先在基线加本次测试侧观测，再用 `build.proj` 对 CP6.Tests 和 CP6.TenantStorage 两个根项目的十项目闭包一次 Release 构建。复用现有还原资产。程序集、依赖、运行时配置、夹具与运行器摘要在 `run/inputs.json`，每组执行前比对。启用 `CP6_WP1411_OBSERVE=1`，仅记录受控字段。下文 Wn 表示该组 `run/work/permission-consumption-pNNN/weekly.jsonl` 第 n 行。
- 每组新建独立 PostgreSQL 18.6 集群，权限库 55471，普通组另预留租户库 55472、恢复库 55473、HTTP 55474–55479，订单组恢复库 55472、HTTP 55473–55479，空间宿主指定 55478。各组内单线程，使用原有模拟业务资料、伙伴桥接响应和受控并发时序。U03、U06、U09 通过隔离库旁路连接只读观测，不在产品路径更改锁、重试或提交。U08 仅留首错类别和进程阶段，未把启动正文写入报告。
- 历史失败点见原报告 185–201。各行“通过”只表明本次执行通过且无首次偏离，旧批根因未据此认定。历史事务是否提交缺直接证据时保持未确认，不能从失败状态推断回滚。未按 P01 合并归因。

### 16 · U03 询价发行与历史汇率

`p001:8`，40.667 秒，通过。原先在 `RunRfqFlow("FX")` 准备发行时遇到伙伴用途锁序拒绝。本组仅此例，重建批准、披露与发行前序。W2、W3 分别为发行栈外与发行栈内进入用途门前的观测。在 Serializable 下，门检查的九个关系中只见 T_ProductMaster 的 AccessShareLock，未见其他已授予模式。按原例核对三路读取、精确引用、原命令和绑定结果，撤权后与不存在一致，回滚保存点后通过最终复核并提交。未证明旧批当时持有何锁。见 `FxHistoryAdmissionPostgreSqlTests.cs:26–106`、`BpUseScopeGate.cs:75–84`。

### 101 · U05 目录重采

`p002:8`，161.176 秒，通过。本组仅此例，按 page → snapshot → final 在第一页、快照、最终目录读取间变更角色。原先在第二次采集读取快照返回 503。本次 W1–6 的首次拒绝依次为 C02_BASELINE_HTTP_409、C02_BASELINE_INVALID、C02_BASELINE_BOUNDARY_CHANGED，阶段分别耗时 13.742、14.830、29.944 秒。三次第二轮重采分别用时 41.905、28.996、28.883 秒，结果非空且来源匹配。每阶段按原例恢复角色，结束无残余借用。最末重采在启动后 161.019 秒完成，即使从签发前开始算也在默认五分钟内。未重现 503，不推断旧批过期或部分发布。见 `IdentityBaselineHttpPostgresTests.cs:42–86`、`IdentityDirectoryConfiguredHttpHost.cs:192–196`。

### 25 · U06 解绑后对账

`p003:8`，84.429 秒，通过。本组实际顺序 25 → 26 → 31。旧批在解绑后只轮询一次，读取终次观察为空。本次沿用七字段原件、迟到投影、纠正、版本 13 对账和版本 14 解绑，确认旧事件重发完成后新建版本 14 查询。W2–5 按同一作业 Guid 对齐，入队 QUEUED、领取前 QUEUED、保存前 RUNNING 且领取一次并持有效租约、完成后 COMPLETE 且释放租约并留下观察。原接口读回 MATCHES_CURRENT，旧事件字节、历史用途和原订单效果不变。见 `BusinessPartnerMappingProjectionPostgreSqlTests.cs:293–339`，分区原件 `wp04-03-reconcile-correction.json`。旧批未记录领取与租约，不能断定当时未执行。

### 26 · U08 承运宿主

`p003:10`，9.049 秒，通过。旧批在自有 API 就绪前退出，缺退出码与首错。此次 W7–9 启动、监听就绪、夹具主动停止，首错类别为空，停止前未自行退出，停止后退出码 -1。持闸后首写等待、第二写再等待首写，释放后两次追加均为 200，两个事件都保留，库存不变。见 `CarrierLifecyclePostgreSqlTests.Behavior.cs:44–75` 与分区原件 `carrier-two-appends.json`。

### 31 · U08 总账宿主

`p003:9`，67.690 秒，通过。旧批同样止于就绪前，无法确认是否与承运同因。此次 W10–12 宿主按总账设置启动并就绪，无启动首错，夹具主动停止前未自行退出，停止后退出码 -1。建立父子组、子科目及角色期间后，重复编码返回 409，子级和角色区间冲突按约拒绝，毗邻区间可发布，组科目、控制科目及未证伙伴用途不可直接放行。见 `GlAccountWorkflowGraphPostgreSqlTests.cs:44–120`。两例共同观测点为 `Platform/AuthenticationStatePostgreSqlTests.cs:308–360,390–400`，未使用既往启动正文推断原因。

### 54 · U01 撤权后拒绝完成

`p004:9`，9.276 秒，通过。本组实际顺序 54 → 47 → 53。旧批完成时得到 422，预期 403。此次发出任务后撤销独立批准人的批准动作，执行 complete 在 W1 得到 403 ACTION_FORBIDDEN，原单保持 TASK_ISSUED，租户库存移动决定数为零。见 `ReplenishExecutionPostgreSqlTests.cs:171–181`。未证旧批首拒业务码。

### 47 · U07 Excel 预览暂停先行

`p004:10`，34.565 秒，通过。仅复验 excel-preview、pause-first，旧批在等待认证门时工作器提前结束。W3–5 记录暂停方等待控制方的租户更新、工作器等待暂停方的认证门，两边均为 transactionid，第一条等待的后端正是第二条的阻塞方。解除控制后工作器处理 1 项、无错误。源状态从 Parsing 保持 Parsing，作业退回 Queued 并记录 SPACE_ARTIFACT_TENANT_INACTIVE，暂停期间处理 0 项。恢复后原作业第二次尝试成功，源为 PreviewReady，制品保持一致，同键再发指向原作业。见 `SpaceSourceMetadataWriteAuthorityPostgreSqlTests.cs:111–229` 与分区原件 `space-source-metadata-excel-preview-pause-first.json`、`space-source-metadata-excel-preview-pause-first-resumed.json`。

### 53 · U01 HTTP 完成与原回执

`p004:8`，15.328 秒，通过。旧批完成返回 422，预期 200。此次注册后独立批准、创建人派发、完成，W8 记录 HTTP 200、无拒绝码、该租户一条库存移动决定。生命周期 MOVED，库存回执引用唯一，以原命令键查询返回 200 和 MOVED。见 `ReplenishExecutionPostgreSqlTests.cs:127–160`。未证旧批 422 与已修库存问题同因。

### 97 · U04 独立会签

`p005:8–24`，78.136 秒，失败。组内实际顺序 97 → 88 → 79。原例期望提出人不得代签、独立会签人可以签署。旧批和本次都在独立签署时被候选就绪检查拒绝。

- AC-PLM-FB01-011 的提出人代签分支已实测。向提出人委派另一人的待办后，提出人代签得到 403 SOD_VIOLATION。两份待办不变，零票、零决定，阶段 IN_REVIEW，无应用回执。见 `Wp0520IterationDecisionPostgreSqlTests.cs:35–60,73`。
- AC-PLM-FB01-010 的独立签署未通过。预期独立人任务完成、无终局决定且另一人仍待审。W1 显示送审和签前版本均为 1，引用一致且当前有效，首个不满足的候选条件为 SourceDrift=CHANGED，有 1 项发现，技术检查 PASS 且清单存在。该观察取自签前原有 ContextAsync，未取代签署人的事务内复核。实际在第 75 行 DecideAsync 得到 ITERATION_REVIEW_CANDIDATE_NOT_READY，合同状态 422。没有到达第 77–80 行的成功断言。
- 失败栈 `run/logs/p005.test.log:3–16` 指向 `ApprovalTaskDecisionOwnerV2.cs:150` → `IterationReviewOwnerV1.Decision.cs:30` → `IterationReviewOwnerV1.cs:223` → `IterationCandidateService.Reviews.cs:24–27`。在写票和提交之前拒绝，沿第 195–201 行回滚，未报未知提交。没有独立的失败后读库断言。按 `IterationCandidateService.cs:31–41`，来源过时或变化项都可能导致 CHANGED，现有证据未记录该发现的具体字段，不能判断是否为夹具输入漂移或产品误判。
- 交主控按 WP05-20 的独立会签路径跟进。周六保留此失败与分支断言。若需继续定位，按批准范围对照送审时的技术检查、迭代输入与签前发现项，先区分真实漂移和错误拒绝。不得跳过就绪门。未确认为产品回归，未另行复跑。

### 88 · U09 权限播种

`p005:26`，38.796 秒，通过。旧批在保存时读取超时，尚未到权限断言。本次在行 97 后创建新租户、准备登记授权，先验四个动作不存在，再调用 WmsPermissionSeed.EnsureSeeded。W2–5 显示可见租户 2，先后两次 SavingChanges 观测的待写数分别为 665、252。两事件相隔约 309 毫秒，自最后事件计时至播种返回 40 毫秒，首个事件到返回约 348 毫秒。两个计数是快照，不能相加或当作两次事务提交。保存期间 10 毫秒间隔抽样见 Client 和 CPU_OR_RUNNING（等待类型为空），未采到 Lock，不能排除采样间隙短等待。已到达菜单 443 四个动作、角色零授权断言。见 `ToolActualUsagePostgreSqlTests.cs:261–315`、`WmsPermissionSeed.cs:149–156,218–219`。未重建旧分区规模，未推断唯一键冲突。

### 79 · U02 原生死锁恢复

`p005:25`，6.914 秒，通过。旧批只见等待任务取消，完成方原错未确认。本次发出补货任务，对端先持根，完成方进入根锁回调，反向等待形成真实 40P01。W6–7 显示对端已提交，完成路径进入两个不同事务，完成返回 MOVED。进入 finally 时回调已到达、未取消，等待方正常结束，双方没有向用例逸出的异常。原键查询 COMMITTED，库存移动决定恰为一条。见 `StockDirectMovePostgreSqlTests.cs:220–250,285–339`。保留原 25 秒取消和 finally 等待，不将旧批取消直接归入 P01。

## R1 定向复验

本机原件根 `D:/CP6-test-artifacts/WP14-11/r1-20261223T194616Z/`。接合主线与夹具、观测隔离及故障探针的红绿过程见 [交付说明](DELIVERY.md)。总发现见 `run/logs/discovery.log`，最终测试程序集对应 `green/run/inputs.json`。下表按开始时刻列出带参清单行，参数和原历史见上方同号索引。`pNNN:行` 指 `green/run/results/pNNN.trx`，W 指 `green/run/work/permission-consumption-pNNN/weekly.jsonl`。各组前序、耗时和结果见 `green/run/pNNN-index.json` 与 `green/run/logs/pNNN.json`。用例耗时按秒保留三位小数。

|清单行|结果块|秒|结论与原断言证据|
|---:|---|---:|---|
|16|p001:8|36.338|通过。询价发行完成，三路读取、原始引用和绑定结果一致。W2–3 均为 Serializable，只见 T_ProductMaster 的 AccessShareLock。两次调用栈标志均为 false，不能按栈区分发行内外，保留首次对应记录。|
|101|p002:8|159.483|通过。W1–6 的三次拒绝依次为 C02_BASELINE_HTTP_409、C02_BASELINE_INVALID、C02_BASELINE_BOUNDARY_CHANGED。每次重采均有结果且来源一致，最末恢复约 159.333 秒，在五分钟内。|
|25|p003:9|79.638|通过。W2–5 的目标作业由 QUEUED 到 RUNNING，再到 COMPLETE，领取一次且保存前租约有效，完成后释放并产生观察，原件读回 MATCHES_CURRENT。|
|26|p003:10|8.312|通过。W7–9 记录宿主就绪、无启动首错、夹具主动停止，退出码 -1。两次受阻追加均成功，库存不变。|
|31|p003:8|68.026|通过。W10–12 记录宿主就绪、无启动首错、夹具主动停止，退出码 -1。科目、角色区间冲突和毗邻发布等原断言均通过。|
|54|p004:9|7.517|通过。W1 为 403 ACTION_FORBIDDEN，撤权后原单保持 TASK_ISSUED，库存决定为 0。|
|47|p004:8|32.798|通过。仅 excel-preview、pause-first。W3–5 为两次 transactionid 等待，暂停方后端与工作器阻塞方一致。放行后处理 1 项、无错误，暂停退回和恢复后第二次成功的断言通过。|
|53|p004:10|13.808|通过。W8 为 200、无拒绝码、库存决定 1 条。MOVED、唯一回执引用和原键查询均符合预期。|
|97|p005:8|77.637|通过。W1 为同一引用、版本 1、当前有效、UNCHANGED、发现 0、技术 PASS、清单存在。提出人代签被拒，独立会签成功。|
|88|p005:10|35.417|通过。W2–5 可见租户 2，待写快照为 665、252，最后一次保存事件至播种返回 34 毫秒。采样有 CPU_OR_RUNNING 和 Client，不能排除采样间隙的等待。菜单动作 4 项、角色授权 0 项。|
|79|p005:9|6.784|通过。W6 在等待结束后记录 40P01、两个不同事务、对端已提交、未取消。原完成为 MOVED，原键查回 COMMITTED，库存决定 1 条。|

**第 97 行根因和修正。** 首次 10 过 1 败保持原样。首次第 97 行的测试夹具在送审后才为委派补菜单和动作权限，推进了角色 72 的权限版本。技术检查使用的权限见证随之失效，候选出现来源漂移，独立签署被就绪门拒绝。根因证据见 `D:/CP6-test-artifacts/COORD/REPORTS/WP14-11/WP14-11-VERIFY/RECEIPT.md:58–63` 和其中引用的夹具红绿原件。

本轮合入的 `Erp/Wp0520IterationDecisionPostgreSqlTests.cs:21–25,38` 在技术检查前备齐权限，送审后仍创建真实委派。第 54–62、75 行确认提出人被拒（403 SOD_VIOLATION）、待办未变、零票零决定、仍在评审且无应用回执。第 77–82 行确认独立人任务完成、无终局决定，另一待办仍待审。两条判据合计一例，保留事务内就绪复核。

R1 通过 11、复用 0、失败 0、未运行 0、无法复现 0、原因未确认 0，合计 11。其余 10 例原历史异常未重现，未证实其历史根因。首次环境证据继续按当时时点引用，真实扫描器和标签客户端探针两例仍未验证。
