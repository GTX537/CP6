# WP09-15 甲段，同单未变批次的首检续办

本段登记号 WP09-15a。基线 `333ab8cc949733e6d53e75deb1ea4f0cb53a8cd2` 包含采购商业验收合并 #1590。主总控追加范围仅限同单另一叶作废时，已经登记、未首签、本叶从未变化的任务按原号继续。沿用原任务、样本、初始槽、原叶标签和签发协议。不新建周期，不修改许可、采购、库存应用、迁移、HTTP 合同或页面。验收按已知任务号进入，未承诺候选列表重新发现。

## 业务边界与终检

- `IqcInspectionOwnerV1.cs` 的 HoldTaskSource 只让已登记、未首签且本叶从未改变的任务续办首检。首检包括按原方案开复测组（EPISODE）和裁决（RULING）。同单另一叶部分作废前后都可以开组，已有组可继续测量、复核、裁决并随首份 FULL_SNAPSHOT 签发。本叶任一版有变化，两项都拒绝。登记、取消、一般 FINAL_CURRENT、其他包种仍走原准入。后继走 HoldCycle。库存的单根 SOURCE_APPLICATION 分支不变。
- `IqcPurchaseSourceV1.cs` 持收货后由采购 LockedScope 区分更正。仅在 VOID_SUCCESSOR 且无历史签发、没有目录决定或转移时按原 Part 复用 StockLeafAdmission。采购 `GoodsReceiptProviderV1.Inbound.cs` 第 321–331、379–403 行及 `.StockScope.cs` 第 46–89 行逐版从原实收复演，核更正引用、版序、数量和每版范围，发现本叶变化、证据不可读或本事务自写即拒绝。发现叶与专业依据共用该准入。原整单 VOID 拒绝保留。
- 先查原键，写事务按 Scope、IAM、PO 及适用 RFQ/PR、到货、GR、原库存地址、IN 来源与请求、工程和专业依据、目录 36、政策 40、Part 41 取锁，写目录路径预取写模式。更正持同一采购前缀，仅重开有效范围改变的叶，见 `IqcSourceBarrierV1.cs` 第 18–49 行。
- RequireTaskCurrent 保留 RequireCurrent 与 MatchesCurrent，在锁后及终检按最新已提交叶、任务原文摘要、准确来源、IN、Root、Operation、原标签、观察头、处置头与现权核对。复用 RequireMoveTask 的标识核对，不进入移动流程。采购、IN、政策及 HoldProgram、HoldAction 的回调复核原件与资格。只读快照终检也拒绝暂存事件。新签发的决定和 GR、STOCK 原包由 WrittenPair 核实同事务实际写入，外层唯一提交。

## 逐入口权限与锁

以下各行按调用顺序叠加。所列模式需 USAGE，读表需 SELECT，函数需 EXECUTE。锁和写入所需的额外权限单列。普通业务角色按组继承，本段无迁移、授权脚本或新增接口。生产部署的最小权限未实测。

### 宿主与身份

1. HTTP 请求先到 Program.cs 第 3910–3946 行。PrivacyRestoreAdmissionMiddlewareV1 在认证前经 PrivacyRestoreNativeV1.Marker 查询 pg_catalog.pg_database，需 pg_catalog 的 USAGE、该表 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。恢复标记分支另读候选库 cp6_privacy_disposition_v1.restore_admission，两端执行 inet_server_addr()、inet_server_port() 核库身份，控制源持认证完成锁至响应结束，读 cp6_scope_authorization_v1.environment 和 cp6_privacy_disposition_v1 的 restore_epoch、restore_outcomes。恢复专权不授给普通业务组。准入异常返回 503、no-store。见 PrivacyRestoreAdmissionV1.cs 第 13–49 行。
2. 登录及会话由宿主认证，按路径读 cp6_authentication_v1 的 access_sessions、session_evidence、identity_admission_revisions 及 public 的 Sys_RefreshTokens、Sys_Tenants、Sys_Users。身份签发和刷新由认证服务办理，IQC 不代写。租户解析、CSRF、强制改密和授权后进 Wms 控制器。读 public 的 Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm，部门范围另读 cp6_operations_owner_v1.department_mappings。按当前人、租户、环境、组织、菜单、动作、字段和任务范围复判。这里没有 Space 控制器写操作或其任务输入，不触发 Space_AuditEvent、cp6_cp936_length_v1、cp6_space_gate_v1.job_inputs。内部快照由外层持身份租约进入，无独立 HTTP。
3. Serializable 查原键和历史取 cp6_platform_admin_guard_v1.root FOR SHARE。新写用 ReadCommitted，执行 cp6_authentication_v1.acquire() 及内层 cp6_platform_admin_guard_v1.acquire()，后者更新 root.revision。cp6_scope_authorization_v1.writers_ready() 读 pg_trigger，租约读 environment、fences，取 fences FOR UPDATE。组需相应行锁 UPDATE 权。提交前 OperationsOwnerV1.ValidateFinalAuthorityAsync 复核全部登记检查、权限版本与当前人。见 ScopeAuthorizationFenceV1.cs 第 52–96 行、OperationsOwnerV1.cs 第 481–499 行。

### 采购首检共用来源

|环节|对象、函数和模式|
|---|---|
|采购披露|pur-gr query、pur-po query/source.read/commercial.read 及对应字段。cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers、rates、tax_uses。cp6_pur_gr_v1 的 arrivals、receipts、slices、facts，函数 committed_facts 内读 facts，以 pg_current_snapshot、pg_visible_in_snapshot 和 pg_current_xact_id_if_assigned 核已提交事实，committed_tuple(xid) 内核 pg_xact_status。采购适配器按当前人核到货、许可和每次更正证据。|
|采购准入|PO 事务咨询锁，适用时取 RFQ 单和组、PR 头及授权。cp6_rfq_v1 的 rfqs、records、states、edits、links、site_access、source_versions、source_readers。cp6_main_owner_v1 的 pr_installations、pr_heads、pr_shares、pr_claims、pr_revisions、pr_lines、pr_assignments、pr_slots、pr_roots。pr_hold_receipt_head、pr_receipt_site_for、pr_hold_receipt_grant 及读路径 pr_access_for 由定义者核 committed_tuple，对 pr_heads、pr_access、pr_shares 按需 FOR SHARE。cp6_pur_gr_v1.hold_arrival 和 hold_receipt 由定义者对到货、收货 FOR UPDATE。|
|库存地址与 IN|public.T_Stock 取 SHARE ROW EXCLUSIVE，需 UPDATE。cp6_stock_posting_v1 的 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 预取 ROW EXCLUSIVE，组以 INSERT 满足，读原过账，首检不写库存。核 pg_locks、pg_trigger、pg_proc、pg_class、pg_index 及 to_regprocedure 绑定，需 cp6_stock_move_v1、cp6_stock_ordinary_authority_v1、cp6_storage_core、cp6_warehouse_draft_v1、cp6_stock_creation_writer_v2 的 USAGE。wms-inbound-receipt query，读 cp6_inbound_receipt_v1 的 requests、facts、source_ranges、source_roots，source_roots 需 INSERT，hold_source、hold_request 由定义者在来源根和请求上 FOR UPDATE。|
|专业依据及政策|mes-quality-inspection query。按来源执行 cp6_engineering_baseline_v1.hold_source(text)，定义者取 SHARE NOWAIT。读 public.__EFMigrationsHistory 和 cp6_quality_policy_v1 的 revisions、source_originals、family_cuts、inspection_sources、inspection_adoptions、task_contexts、effect_uses。按原方法、资格、时窗、计划、总体和映射核锁定原件。目录 36、政策 40、Part 41 取事务咨询锁，使用 pg_advisory_xact_lock 或共享模式及 hashtextextended。|
|条件依赖|复用 [WP09-14 的逐表清单](../WP09-14/DELIVERY.md) 第 78–90 行。供应商 main_bp.bases、base_grants 与 public.M_Base 的 FOR SHARE 需列 UPDATE，币种 cp6_currency_policy_v1 和未启用工程围栏的 cp6_uom_profile_v1 取 SHARE 需写类权限。按引用叠加产品、规格、站点、受控文件、单位、偏差及其 ready、payload 和 hold_source 内层表。汇率 cp6_fin_fx_v1.gate、pin_context 对财务 contexts、members、ledgers 取共享锁，税码 cp6_fin_gl_v1.pin_use_scope 对 use_scope_fences 取 FOR SHARE NOWAIT，税码回执另执行认证 acquire。未用专业适配器的私有表权限没有据此推定通过。|
|IQC 与命令|wms-qc-inspection query，范围 1 限创建人或受派人，范围 5 按菜单现权。cp6_wms_iqc_v1 的 tasks、observation_events、dispositions、deliveries、effect_uses、impacts、reassessments。cp6_main_owner_v1.operations 读原键，新受理 INSERT 命令、结果及审计，authority_gate 触发 cp6_authentication_v1.before_change() 再经两层 acquire。延迟触发 cp6_location_rule_review_control_v1.command_complete、cp6_controlled_document_v1.availability_complete、cp6_requirement_impact_v1.complete 按 Owner 分支。|

### 各动作差异

|入口|共用路径上的权限与动作|
|---|---|
|GET tasks、operations、处置、deliveries、scope-proof|只用身份读围栏、采购披露、专业原件和 IQC 已提交历史，原键按原操作者及版本查，缺失或撤权隐藏。没有新增或修改 GET 路由。|
|POST assignments、start|上述写前查原键和完整来源，edit，目录共享，追加 observation_events、operations。|
|POST sampling、measurements、measurement-batches|edit，目录预取写模式。追加 observation_events、operations，若使未签包失效还需 dispositions 的 INSERT。批量只写一个完整事件。|
|POST reviews、submissions|独立复核用 judge，目录写模式，写入同测量。提交用 edit，目录共享，追加 observation_events、operations。|
|POST episodes（EPISODE）|judge，目录预取写模式。核原方案的复测规则、基础槽读数、观察摘要及独立批准，追加 observation_events、operations。使未签包失效时还需 dispositions 的 INSERT。|
|POST rulings（RULING）|judge，目录预取写模式。核原组、基础读数、全部复测槽及复核、观察摘要与独立批准，按原规则裁决。追加 observation_events、operations，使未签包失效时还需 dispositions 的 INSERT。两项都在 Part 锁后和提交前复核本叶与业务头。|
|HoldCurrentSnapshotWithinOwnerAsync|外层授权和同连接事务，query，完整来源与目录共享，复核已提交的提交摘要，不独立提交。|
|POST disposition/packets、reviews|冻结 edit、审包 judge，目录共享，追加 dispositions、operations，复核标签、原人和独立批准。|
|POST disposition/decisions|judge，预取目录写锁，追加 cp6_quality_policy_v1 的 family_cuts、family_outbox，IQC dispositions、deliveries 两腿及 operations。首签无旧用途唤醒。缺一腿整笔回滚。确认未明只按原键读回，明确回滚才允许同键同体重试。|
|旁批作废、后继与 GR 消费|仅作联验。作废 scope.void 持 PO、到货、GR 后取受影响组的 36、40、41，写 facts、commands、acceptance_outbox、目录及相应 dispositions、impacts。后继权限见 [WP09-14](../WP09-14/DELIVERY.md)。GR 收件 ingest.quality，检查 inspection.read，应用 acceptance.apply，读写 quality_inbox、acceptance_applications、acceptance_commands、acceptance_outbox 及 cp6_po_v1.acceptance_snapshots，按同组前缀锁所有叶。详见 [WP07-07](../WP07-07/DELIVERY.md) 第 488–498 行。|

## 本段验收及剩余出口

|验收或依赖|甲段承担|余项与责任|
|---|---|---|
|同单补项|C 40 未首签，D 60 首签后作废 [20,30)。C 按原号采样、单笔和批量测量、独立复核、按方案复测裁决、提交、处置到首份 FULL_SNAPSHOT。D 重评按原流程。检查双方顺序、缺一叶、双包、资格、最终头和 GR 实际应用。|D 作废时 C 尚未登记，之后要发现并登记 C 的首检，归乙段。作废叶无签发锚另起周期未在本段验证。|
|AC-IQC-033、099、042|只验证本段原号恢复和首次签发。|同单有过作废后，已签发的 C 再要撤回或改判，归乙段。乙段还原签后改测、撤回及未签中间轮，核流尾和双路替换。丁处理方法换版和指定另测。|
|AC-IQC-098、102、107|本段保留 C 既有真实读数和原始槽，未将复测裁决带到新周期。|丙在获准成员和规则相同时沿用有效整组与失败，验证连续更正至第三轮及整件作废。|
|AC-IQC-103、038、041|核拒绝断版、错绑、撤权、变更本叶和错误目标标签。|乙至丁继续覆盖错成员、跨洞、篡改、漏失败、旧方法、过期批准、首份 DELTA 和旧编码对照。|
|AC-IQC-096、099|本段独立复核、二次 INITIAL、撤组、跨租户、保存点、并发、双包回滚和原键查回。|丙、丁仍须证明中断复测失败、另测保留限制和未完成组不可洗白。|
|直接下游 WP14-04|task-definitions.json 的 dependencies 反查仅此一边。|整链联验由 WP14-04 负责，甲不代为关闭。|
|采购和库存消费|WP07-07 已在基线合并，实测采购 Owner 消费。WP10-64 已 DONE。两者为既有消费关系。|库存应用、可用量和普通使用不在本段，未把出站当成库存已采用。|

## 验证边界

- 隔离 PostgreSQL，十项目 Release、/m:2。heavy-guard 每次单独申请，纯测试 --no-build、--jobs 1，每组不超过四例。证据根 `D:/CP6-test-artifacts/WP09-15/a-20261230T065419Z/`，命令与排队见 steps.txt、timing.txt，候选代码见 green-inputs.json。无远程 Actions、真实库、发布或部署。
- 新例文件为 `CP6.Tests/Erp/IqcReassessmentContinuationPostgreSqlTests.cs`。采购、IN、IQC、QAP、重评制单及批准、签发、GR 收件和商业应用走真实业务逻辑与数据库。两个续办例的 C 由公开 Owner 逐次采样、单笔和批量测量、复核与提交。D 及仅考察已提交头的例子复用 `IqcDecisionFixture.cs` 的 SubmitSamples，用实际领域规则和存储合并建立观察前置。撤组及缺失同体在控制器核对，未启动完整 HTTP 宿主。
- 夹具模拟外部专业原件、资格响应、商业时窗和作废证明。隔离探针模拟查询缺版、证据撤销、错绑、保存点撤销、第二腿故障、数据库事务回滚及提交回包丢失。普通角色以隔离组授权验证业务路径，不代表生产最小权限。没有模拟决定、双包或商业结果。
- 未运行全量、生产角色部署、浏览器、真实外部专业适配器或端到端库存应用。未改页面、原号恢复协议或查询路由。未使用旧卡报告代替本次结果。

## 甲段首次实测

以下行号和结果对应 WP09-15a 的提交 `89f900409d9047d522c975dee28969397be078db`。

|步骤和原件|结果|
|---|---|
|build-red.log、red/results/p001.trx|原产品构建成功。仅新增 Wp0915_A_registered_C 失败，D 已重评，C 按原号分派报 NOT_FOUND_OR_NOT_VISIBLE，调用点见新例第 71 行。|
|build-green.log|候选构建成功。两次各 317 条警告、0 错误，无编译错误重编。|
|green-flow/results/p001.trx|2/2，零跳过。新例第 22、25 行。已登记或测完 20 件的 C 继续，单笔和批量均实测，拒绝重复 INITIAL、自核、再次登记和签后补写。缺一批无命令、无应用，齐后 READY，实际 GR 接受 39 + 49 = 88。第二腿失败和双包保存点回滚均无残留。注入 40001、40P01，再丢提交回包，按原号查回首份决定与两腿。|
|green-gates/results/p001.trx|3/3，零跳过。新例第 185 行连续三次旁批更正，分别在 C 待复核、冻结后和决定前。覆盖当前快照、最终自写、断版、证据撤权、错绑、计划变化、错误标签、普通组、撤组与跨租户。第 339、342 行双连接实际争锁，本叶更正先赢时无决定，签发先赢时保留两腿和一条影响。|
|regression-iqc/results/p001.trx、p002.trx|3/3 与 1/1，零跳过。Wp0903_Original_key 核原号、非规范标识、既有采测复测和快照。Wp0904_H4_H6 核原处置、独立复核及丢确认。Wp0914_R1_other_leaf_void 核另一叶更正保留后继批准。Wp0904_H3 核同根锁两个次序及回滚重取。|

以上候选合计 9/9 通过。红态单独保存。测试基于开工提交及本卡代码，非整卡完成证明。验证期间 main 前进，收尾对照目标及差异见派工回执，未在本分支合入其他变更。

## 甲段返工 WP09-15b

本轮以 `5278a3a93492c2054885de9cfef0dae201824daf` 为基线。证据在 `D:/CP6-test-artifacts/WP09-15/b-20261230T080424Z/`。十项目 Release 构建后，原实现的两例均在预期动作报 `NOT_FOUND_OR_NOT_VISIBLE`，见 `red/results/p001.trx`。本轮采用相同测试源码核对修复，实际运行范围、结果和未覆盖项见本轮回执。

|隔离库用例|核对内容|
|---|---|
|Wp0915_B_open_retest_survives_D_void_and_both_parts_apply|C 第 40 件原读数失败，先开组再由 D 作废。两槽测量、独立复核后仍须裁决，原实现在第 84 行被拒。核原失败引用、重新提交、冻结、审包、首签双包及 GR 实际应用，应接受 C 40 件和 D 49 件。|
|Wp0915_B_retest_after_D_void_stops_when_C_changes|D 先作废，原实现在第 62 行开组被拒。核开组、两槽复核与裁决后，再作废 C 的另一段。此后对未开组的槽开组、对完整原组再裁决都应返回 404，观察摘要不变且没有签发。|

两例复用 `IqcDecisionFixture.cs` 的 SubmitSamples 建立首轮观察。开复测、测量、复核、裁决和签发均调用实际 Owner，外部专业依据、资格、商业时窗和作废证明沿用隔离夹具。
