# WP10-10 正式调拨乙一段

本轮 DEV-4 从 `d2c612bf623cee29c9448aacef4b4b0d391c660c` 续接甲段。核实主线 `c4f0c253019638ee31037ff2994c4d5cf9d78bcf`。证据根为 `D:/CP6-test-artifacts/WP10-10/b1-20261229T014405Z/`。本节覆盖甲段报告所说的乙一段交接，甲段原记录和后继表保留。

2026-12-29 接合主线 `fd39299006646ef2431049080ea435aa0a0e357c`（#1571），保留后继周期与撤回核查，未作废且已应用的合格段沿用原移动准入，作废后的跨任务库存应用与移动仍受 [WP09-14 库存接收交接](../WP09-14/DELIVERY.md#库存接收交接) 所列限制，证据见 `D:/CP6-test-artifacts/WP10-10/joinb1-20261229T041730Z/`。

### 乙一段返工第一轮

在 `840e713903c34f8528254df7e6d36f0416dd8a6e` 上普通接合 `225c51f78381ebd8c0163df36fb985d59b8614ef`，只有四份台账文档变化。增量证据在 `D:/CP6-test-artifacts/WP10-10/r1b-20261229T044845Z/`。本轮覆盖下述固定编号、逐行身份对应及部署前条件权限。其余交付范围和未覆盖项沿用乙一段。

## 现场指令、准备与执行

[决定入口](../../../../CP6.WebApi/Controllers/Wms/TransferManagedRequestController.cs) 的同一封闭正文增加 ISSUE、PREPARE、EXECUTE 三个动作值。StageId 必填，Lines 为空。正文不接收预留、计划、价款、完成量或回执。首次提交仍以正文 OperationId 和请求头 Idempotency-Key 的同一 UUID 为准。修订、强标签和内容摘要来自当前请求。签发返回固定的 PrepareOperationId 与 ExecuteOperationId，未明或断线按各自原号走 GET operations，禁止改用其他编号。缺少来源登记时不能签发。

|步骤|生效依据|持久结果与恢复|
|---|---|---|
|签发|有 managed-issue 权限，对已批准且已分配阶段签发。核原批准人当前权限、登记环境、现场设备、扫描、执行人、阶段全部片段、真实根位置、货主、用途、库存清单、容量和预留清单。|阶段为 ISSUED。相同操作返回原件。同主体同文换未占用的号只写别名，返回首签原件。改稿冲突。准备号和执行号从首签提交起专用。|
|准备|managed-prepare 和原指令执行人。用已提交的实际占用双向核对，按原名册、版本和段映射登记并保护整组。无预留选择也反查实际占用。|阶段为 PREPARED。保留准备前冻结的清单、请求、容量、转换、使用组、两个原号和预留逐笔引用。保守占用记入 Unknown，不能按未发生直接关闭。准备不挪动实物或扣第二次预留。|
|执行|managed-execute、库存 edit 及各参加者当前权限。保留唯一原生库存写根，使用 PostSourceWithinOwnerAsync，核对当笔 writer_xid、命令、库存原件原文、语义摘要、每行真实数量和双腿。|阶段为 COMPLETED，库存为 POSTED。完成量按实际回执 Roots 合计。来源、预留执行结果、质量使用、容量、审计与阶段同一外层提交。确定回滚的 40001 或 40P01 仅整笔重试一次。|
|查回|按当前请求 query、库存 query、原主体、环境、部门、地点、库存历史行和流水披露。先核可见性，再判异体。|仅原编号日志与准确已提交修订相符才披露。新写权限撤回不抹去原件。请求现状可单独显示与库存事件精确对应的 Planning 收件证据。RECEIVED 仅表示已收，不能触发库存重做或推断已应用。|
|停止|managed-stop。准备前仍可停止，准备后拒绝简单停止。已完成段保持完成。|整单关闭时在原预算锁内释放整行中的未执行份额。部分完成时关闭整行原绑定并重绑准确完成段，全部完成时保留原绑定。后续同一签发范围只能申请剩余段。库存根能否再移动取决于真实库存落点。|

### 批准行与实物

[采购签发](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Inbound.cs#L56) 取得专业来源的收货行和库存授权，核两份 Dimensions 一致后保留原引用。[库存出生登记](../../../../CP6.Core/Services/Wms/StockKernel/StockPostingLegsV1.cs#L67) 将其写到 root_identities，后续沿用。货主是类型加 FulfilmentRef，原用途是带版本的代码。[商品目录](../../../../CP6.Core/Services/Wms/InventoryIdentityOwnerV1.cs#L137) 对 SELF 返回 PARTY，对 CUSTOMER 返回客户引用，用途取 PURPOSE 的 UUID。收货合同没有保证这两套编号共用。

[调拨规则](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedContractV1.cs) 对准确目录版本、来源和根签发 Identity，列明目录货主、目录用途、库存货主、库存原用途。该字段只来自受信规则源，进入申请行、内容摘要、批准人看到的原文和原号恢复。两端同一编号体系时可直接核身份。只有签发的对应关系能解释不同命名方或不同用途代码。两边保留各自版本和适用摘要，按类型、所有方和编号核身份，UUID 按值比较，同版本引用还要核摘要。不同版本本身不构成错配。批准后替换已签的对应原文仍会使原审批失效。隔离采购使用的外部货主登记在目录，RETURN 按实际退回用途登记，业务规则来源模拟签发对应关系。生产尚无默认签发来源。

建申请、送审、批准、分配和三个移动动作在[来源复核](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedSources.cs)按同一库存切点读已提交出生原件，先核整组历史行读权。正式路径缺根或不可见统一隐藏，原模拟需求在未登记实物时仍可先申请，不能据此签发正式移动。[选段复核](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.LocalSelection.cs)按根和准确区间配回批准行，核每个选段的货主、原始用途和计划 Use，并维持整组同一货主。提交前按配对重核计划，复读同一登记、规则和签发依据。错误用 TRANSFER_OWNER_MISMATCH 或 TRANSFER_PURPOSE_MISMATCH 加申请原文行号和中文提示，不回传实际货主、用途、库存行或根编号。

## 锁次序与准入

签发、准备和执行的根均为 OperationsOwnerV1 的 Stock/query 写事务，调拨 query 是同一根的派生参加者。普通读回和停止保留甲段 TransferRequest 根。两种根共用认证根、运营表有序写门与主数据门。其后依次取得 Scope 根及租约、环境门、原号锁、请求和原批准者与签发者披露、站点及单位、商品目录、预算键全序。只读查回不取命令和预算锁。重放跳过新写准入。停止只走预算收窄路径。

[命令锁](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedStoreV1.cs#L18)在环境门之后、草稿和请求处理之前取得。签发一次生成候选准备号和执行号，与传入号互异且非空，按 Guid 全序逐个取同一租户的 TF/command 事务咨询锁。其他写者只取传入号，创建随后才锁草稿。等锁后的独立语句检查主日志既有命令和别名，并按首签 audit_json 中 Move 的两个号查占用。首签与请求版本同提交，原日志只追加，停止后也不复用。读占用和出生依据不额外取行锁，不在预算或库存之后回取命令锁。准备和执行还须命中当前请求、阶段、动作、执行人和原号。已经记入原命令的号按既有原件重放及异体冲突处理。

准备对已提交原件执行 ReservationSessionV1.CheckStage、ReservationUseGateV1.Admit 与实际名册复核。在预留表门内写入整组、原槽、逐份登记和保护，持容量来源及目录门复验两端、父链和转换。准备事务不取采购前缀。各登记只随外层提交，读原件始终排除当前顶层事务写入。库存执行是新的单一事务，不能把准备写集当成已提交事实。

执行在调拨前缀后沿 WP10-60/61 原序。位置和启用证明 → PO、RFQ、PR、到货、GR → 执行与收货共用的库存关系和按物理键排序的地址 → IN 来源和请求、FX、税 → 工程和专业资格 → 共享目录及政策头 → 按 Part 锁任务和缺位 → 预留名册、库存预取和容量域。已持的物理锁按既有登记复用，后序复核不补前序锁。所有调拨写者先过同一个公共写门，采购、检验及库存参加者不反向取得调拨命令或预算锁。原生事务、连接、租户和写根由原校验执行。末次授权和来源回读后用数据库时点核对整组时限。

生产没有默认签发机构。隔离夹具模拟签发的本地业务规则、现场事实、专业授权及计量来源，沿用 WP10-60 的隔离采购和地点证明。生产代码只读这些来源合同，不提供客户端自证途径。收件测试由隔离夹具代表下游独立签发主日志收件原件。没有调用真实 Planning 应用、部署、发布、真实库迁移或远程 Actions。

## 部署前逐入口权限清单

甲段下方的公共表图、商品来源及条件分支为本表公共部分。每项模式都核 USAGE，读表核 SELECT，行锁另核至少一列 UPDATE，SHARE 和 SHARE ROW EXCLUSIVE 按 PostgreSQL 18 核 MAINTAIN 或相应写权，普通函数含内层调用核 EXECUTE。写触发器按实表登记检查，内部的调用者权限单独核对。夹具为隔离库授权，不能用作生产授权脚本。

|入口|所需公共部分与新增条件|写入、锁、函数|
|---|---|---|
|签发|甲段公共读写与分配的全部来源，另读 cp6_stock_posting_v1.root_identities、root_legs、legs、pool_writes、executions 和签发方的计划、登记、容量证明。|原号与预算咨询锁。插入 cp6_transfer_request_v1.managed_versions 和 cp6_main_owner_v1.operations。重发别名只插入后者。见下文公共触发器。|
|准备|签发同组，另核 wms-stock 的 rsv-read、rsv-use-register、rsv-use-close 和名册签发者当前权。有 Claim 才写使用。无 Claim 也读实物控制区间。|cp6_reservation_v1.entries、commands、demand_map、outbox 取 SHARE ROW EXCLUSIVE，entries、commands、outbox 及主日志 INSERT。读控制范围、原件、名册、控制头、部署和版本。容量来源行锁，cp6_capacity_v1.domains 读和 SHARE。插入调拨版本和日志。|
|执行|公共门、签发与使用组读。另核库存 edit，真实写入与流水权限、原名册签发权、rsv-read 和 rsv-use-close、采购和质量原件的当前披露权。|见本节采购与库存全表。预算 UPDATE revision，预留 entries、commands、outbox 追加 EXECUTED。插入调拨版本与主日志。|
|查回|公共读门和环境、当前对象、原日志与版本。已签发时读库存历史行，完成后读 T_StockTransaction。当前请求另读 cp6_stock_posting_v1.outbox 及对应下游日志。|读路径无原号、预算及库存地址锁，无结果写入。原号重放仍走公共写门与原号锁。未配置下游签发时不显示收件结论。|
|停止|查回所需的对象和历史范围，甲段预算原件，完整和部分完成分别处理。|原号锁、预算锁。部分完成需 budgets UPDATE、bindings UPDATE 和 INSERT、evidence_ids INSERT，budget_guard、binding_guard、claim_evidence_id 及下方区间函数。追加版本和主日志。|

### 采购与库存全表

下列清单与甲段公共表、商品条件表合用，适用准备或执行时逐一核对。适用模式包括 public 和下列每个 cp6_* 前缀。readiness 中只解析对象也须有相应模式 USAGE。嵌套调用用当前数据库的函数签名核查，触发器由数据库触发，不向普通角色直授触发函数。只有明确的写集需要 INSERT 或 UPDATE。公共图和目录取表锁的权限不能由只读假定。

- 所有写入口沿用 `cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire()`、`cp6_scope_authorization_v1.writers_ready()`、`cp6_transfer_environment_v1.ready() → source_profiles()`。环境、Scope、商品及触发器完整清单见下方甲段“公共路径”“商品来源及条件分支”。权限或版本签发发生变化须重新授权。调拨受管版本已有 `cp6_rma_formal_v1.immutable()`，本次不新增表、触发器、函数，也不改变直接 ACL。新增动作只进 Sys_MenuAction，未授任何角色，存在孤立旧授权时跳过该动作。
- 库存原件在 `cp6_stock_posting_v1`。执行需按原顺序对 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 补 ROW EXCLUSIVE。按实际查询核 SELECT，移动只追加本次 aliases、command_keys、executions、legs、line_effects、outbox、pool_writes、results、root_legs、source_uses，不新建出生根或消耗 Claim。真实库存使用 public.T_Stock 的 SELECT、INSERT、UPDATE，T_StockTransaction 的 SELECT、INSERT，T_WmsSequence 读写，cp6_stock_return_v1.movement_sequences 读写，cp6_storage_core.rowversion_v1 序列 USAGE。普通写入还须核租户行策略、cp6_operations_owner_v1.department_mappings 的读取及流水继承 INSERT、cp6_authentication_v1.identity_admission_revisions 的插入和修订更新权。按实际审计路径核安全日志。
- 预留有登记时读取 cp6_reservation_v1 的 entries、commands、demand_map、outbox 和当前名册及其全渠道原件。名册读取复用 cp6_main_owner_v1.operations。cp6_stock_move_v1.writer_bindings、cp6_wms_ctrl_v3.gates、cp6_scope_authorization_v1.environment 取 SHARE 并核登记，另读 public.T_OutboundOrder、T_OutboundOrderDetail、T_Stock 以及库存控制和已过账原件。登记、保护和使用结果写 entries、commands、outbox，触发 authority_gate → cp6_authentication_v1.before_change()。准备和执行均依赖名册登记人的权限、组织版本、业务范围、当前外部来源和需求控制原件。实际签发源必须持有当前事务，模拟表不进入生产清单。容量在 cp6_capacity_v1，准备查 domains，执行对其取 SHARE ROW EXCLUSIVE 及行锁，核 SELECT、UPDATE，operations、shares、used_ranges 核 SELECT、INSERT，按实际域核权限，不得只核目标库位。
- 采购、地点和工程从空间、主数据、PO、RFQ、PR、GR、IN、财税、工程与检验的原授权路径进入。逐项核 `cp6_physical_site_identity_v1.payload(jsonb)`、`cp6_location_hierarchy_v1.ready()`、`cp6_location_control_v1.ready()` 与 `open_blocks(uuid,uuid)`、`cp6_location_draft_v1.ready()`、`cp6_location_kind_v1.lock_read()`、`cp6_pur_gr_v1.hold_arrival(uuid,uuid)`、`hold_receipt(uuid,uuid)`、`committed_tuple(xid)`、`committed_facts(uuid,uuid,pg_snapshot)`、`cp6_inbound_receipt_v1.hold_source(uuid,text)`、`hold_request(uuid,uuid)`、`cp6_engineering_baseline_v1.hold_source(text)`。PR 适用时查 cp6_main_owner_v1.pr_heads、pr_shares、pr_claims 及原件，对实际 FOR SHARE 行核锁权。外币路径还要核 FX 的 gate、账套、成员、上下文及原率、税码和税使用。其他采购分支按[原采购锁表](../../decisions/DECISION-20261210-cross-owner-rc-admission.md)逐项补齐。
- 受控文档与质量使用 `cp6_quality_specification_v1.ready()`、`cp6_controlled_document_v1.ready()`、`availability_ready()`、`cp6_file_content_v1.ready()`、`workflow_ready()`，以及 cp6_document_review_application_v1、cp6_document_review_fact_v1、cp6_document_review_v1、cp6_approval_decision_v2、cp6_approval_tasks_v2、cp6_approval_start_v2、cp6_approval_intake_v2、cp6_approval_binding_v2、cp6_workflow_authoring_v2 的 ready()。含 cp6_approval_decision_v2.ready_before_recovery()、cp6_approval_start_v2.ready_before_subflows()、cp6_workflow_authoring_v2.activation_ready() 和 publication_ready()。子流程、空间和库存写门的名称解析另核 cp6_approval_runtime_v2、cp6_space_bin_v1、cp6_stock_ordinary_authority_v1、cp6_rma_formal_v1、cp6_storage_core。需检时读 cp6_quality_policy_v1 的 revisions、family_cuts、task_contexts 和决定映射，读 cp6_wms_iqc_v1 的 tasks、dispositions、observation_events 以及收件、应用原件。两模式的 effect_uses 分别核读和 INSERT，撤回或影响记录不由移动写。
- 触发链逐项核 cp6_authentication_v1.before_change()、cp6_operations_owner_v1.mapping_revision() 和 mapping_validate()、cp6_authentication_v1.bump_admission_revision(uuid,text)、cp6_capacity_v1.balance_validate()、domain_update()、use_validate()、cp6_privacy_disposition_v1.gate()、cp6_privacy_security_fields_v1.native_row()、cp6_stock_move_v1.reject_legacy_writer()、cp6_stock_ordinary_authority_v1.before_write()、cp6_stock_posting_v1.check_pool_write()、cp6_storage_core.set_rowversion_v1()、cp6_warehouse_draft_v1.use_guard()，以及下方预算和主日志的延迟约束。内置函数按原入口保留 pg_advisory_xact_lock、pg_advisory_xact_lock_shared、pg_locks、hashtextextended、pg_current_snapshot、pg_current_xact_id、pg_current_xact_id_if_assigned、pg_visible_in_snapshot、pg_xact_status 和 clock_timestamp。普通数据库身份须核租户和继承，不能用库主或超级用户结果代替。

**普通身份与实测边界。** 在隔离 PostgreSQL 库中使用普通组成员，在申请第一道门之前 SET ROLE，实跑签发、准备、执行、按原号查回与关闭，撤组后按关系 OID 核表权并实查 42501。夹具给测试组批量授予隔离模式下的查询、锁和函数调用权，写集另列。这验证了普通成员可以走到真实提交和撤组失权，没有验证最小授权或生产连接身份。乙一段首轮 role/results/p001.trx 记录 841 条。R1 以增量证据 posting/results/p001.trx 和 role-verified.txt 更新附表，共 846 条不重复入口记录，签发 151、准备 157、执行 335、查回 109、停止 94。新增签发及准备各一次 root_identities 读取，准备另观察到三项已有的主日志延迟触发函数。三者按调用者权限运行，调拨 Owner 不进入相应业务表分支。按关系和锁级去掉入口重复后为 348 项，含模拟表。下表按入口合并，覆盖本次两根免检、无预留、无额外计量域样本。其他分支按前述条件追加。

### 五入口的条件权限补表（R1 静态核对）

以下按实际原件叠加到实测附表。每个身份对本列涉及的模式核 USAGE，对所读表核 SELECT，对普通函数及内层调用核 EXECUTE。未写锁级的读为 ACCESS SHARE。取 FOR SHARE 或 FOR UPDATE 的身份还要有目标表至少一列 UPDATE，显式 SHARE、SHARE ROW EXCLUSIVE 表锁核 MAINTAIN 或相应写权。SECURITY DEFINER 内部由函数定义者取得权限。触发函数由数据库触发，安装时核建触发器者的 TRIGGER 和函数 EXECUTE，运行时按函数执行身份核内层依赖。以下核对未做最小授权实测。

|执行条件|调用者要核的模式、表、锁和函数|定义者、内层调用与触发器|
|---|---|---|
|直接采购订单，或直接采购及询价转单带采购申请份额|在 `cp6_po_v1` 读 orders、site_access、events、evidence、evidence_readers、rates、tax_uses，按订单取事务咨询锁。非 RFQ 还读 revisions、授权包 evidence。有关联 PR 时读 `cp6_main_owner_v1.pr_heads`，按头、站点、份额顺序执行同模式的 `pr_hold_receipt_head(uuid,uuid)`、`pr_receipt_site_for(uuid,uuid,text,text,boolean)`、`pr_hold_receipt_grant(uuid,uuid)`。重读 PR 叶另读 pr_installations、pr_slots、pr_revisions、pr_assignments、pr_lines、pr_shares、pr_roots，核 pur-pr:query 和对象、字段读权。调用者执行 `cp6_pur_gr_v1.committed_tuple(xid)`。|三个 PR 函数均以定义者在 `cp6_main_owner_v1` 分别读并锁 pr_heads、pr_access（末参 true）、pr_shares 的行，均为 FOR SHARE。false 分支只读。定义者也须能调用 `cp6_pur_gr_v1.committed_tuple(xid)`，内层用 pg_current_xact_id_if_assigned、age、pg_xact_status。无需为这三个锁给调用者直授表写权。|
|订单或询价有外币使用原件|读 `cp6_po_v1.rates`、`cp6_fin_fx_v1` 的 consumer_intents、business_uses、consumer_results、use_bindings 和 `cp6_fin_mfg_v1` 的 contexts、ledgers、members。执行 `cp6_fin_fx_v1.gate(uuid)` 及 `pin_context(uuid,uuid,uuid,uuid)`。询价准确汇率另读 series、facts，条款有选择原件另读 observations。|调用者查 pg_locks，gate 内用 hashtextextended、pg_advisory_xact_lock。上下文锁登记还用 current_setting、set_config。pin_context 以定义者在 `cp6_fin_mfg_v1` 对 ledgers、members、contexts 取 FOR SHARE，并用 clock_timestamp 核期限。终检按当前主体复读上下文。无新汇率使用写入。|
|采购税回执，独立于外币分支|在 `cp6_po_v1` 读 tax_uses、evidence、evidence_readers、commands。在 `cp6_fin_mfg_v1` 复读 contexts、members、ledgers。在 `cp6_fin_gl_v1` 读 books、use_registrations、use_intents、use_receipts、use_results，执行 `pin_use_scope(uuid,uuid)`。询价税码历史另读 versions。|调用者查 pg_locks、pg_backend_pid，用 hashtextextended、pg_try_advisory_xact_lock_shared 取得账套共享咨询锁。pin_use_scope 的定义者读并对 `cp6_fin_gl_v1.use_scope_fences` 取 FOR SHARE NOWAIT，锁冲突返回 40001。回执按 pg_current_xact_id 排除本事务，回调再读采购原命令及主体权限。无税使用写入。|
|需检、决定已应用|在 `cp6_wms_iqc_v1` 读 tasks、dispositions、**deliveries**、observation_events、effect_uses。在 `cp6_quality_policy_v1` 读 revisions、source_originals、family_cuts、task_contexts、effect_uses。读 `cp6_main_owner_v1.operations` 的收件和应用原件、`cp6_stock_posting_v1` 的 executions、outbox、pool_writes、legs、root_legs。|调用者以 hashtextextended、pg_advisory_xact_lock_shared 锁质量族目录和政策头，再以 pg_advisory_xact_lock 锁任务。交付只读，按 pg_current_xact_id_if_assigned 和 pg_visible_in_snapshot 核已提交切点。两份 effect_uses 核 INSERT 和外键，qap_immutable 仅拦改删及清表。移动不追加 deliveries、收件或应用原件。|
|已安装库存创建写者，尤其新建目标库存行|调用者对 `cp6_stock_creation_writer_v2` 要有 USAGE，库存写门用 to_regnamespace、to_regprocedure 解析 `note_insert()`，核 pg_trigger、pg_proc、pg_namespace 与 pg_get_userbyid。新建行另核 `public."T_Stock"` 的 INSERT 和原库存写门。|AFTER INSERT 触发 `note_insert()`，定义者 `cp6_stock_creation_executor_v2` 读 pg_proc、pg_roles，用 aclexplode 核 session_user 是否直接持有 `record_department(uuid,uuid,uuid,uuid)` 的 EXECUTE。命中且租户符合 `cp6_tenancy_v1.current_tenant_id()` 才插入同模式 inserted_stock。该表插入后延迟触发 `clear_insert()`，同一定义者须有模式 USAGE、函数调用权和表 INSERT、SELECT、DELETE。移动不主动调用 record_department 或 record_audit，不给普通调用者直授两项触发函数。|

其余条件按入口核对如下。

- 签发、准备、执行及有实物根的创建、送审、批准、分配均在 `cp6_stock_posting_v1` 读 root_identities、executions 和历史 legs、root_legs、pool_writes。固定号占用核 `cp6_main_owner_v1.operations` 的原签发记录，创建、决定及别名沿用同一读权。准备有预留时对 `cp6_reservation_v1` 的 entries、commands、demand_map、outbox 取 SHARE ROW EXCLUSIVE。准备对 `cp6_capacity_v1.domains` 取 SHARE，执行的容量写门见上表。
- 执行遇 RFQ 时，`cp6_rfq_v1` 另核 source_readers、source_versions、records、rfqs、edits、states、links、site_access 的读取，按资源、组取咨询锁。直接采购和 RFQ 均按引用叠加以下读权。商品引用读 `cp6_product_identity_v1` 的 heads、versions 和 public 的 T_ProductMaster。币种读 `cp6_currency_policy_v1` 的 heads、versions，取 SHARE。供应商读 `main_bp` 的 heads、profile_revisions、bases、base_grants、scopes 及 public 的 T_WebBusinessPartner 和 M_Base，按 BasesAsync 对 bases、base_grants、M_Base 取 FOR SHARE。采购申请、汇率和税码按上表叠加。
- 执行调用 `cp6_pur_gr_v1.hold_arrival`、`hold_receipt` 与 `cp6_inbound_receipt_v1.hold_source`、`hold_request`，定义者分别对 arrivals、receipts、source_roots、requests 取 FOR UPDATE。`cp6_pur_gr_v1.committed_facts` 由调用者读 facts 及快照。`cp6_engineering_baseline_v1.hold_source` 的定义者核 pg_trigger 和 source_before_write 触发器登记，对相应 source_guard_* 取 SHARE NOWAIT。
- 查回与停止都按已有指令复核历史库存行，已过账再读 public 的 T_StockTransaction。仅当前请求有已过账回执时联查 `cp6_stock_posting_v1.outbox` 和 `cp6_main_owner_v1.operations` 的 Planning 收件。按号查回不补写收件。停止有部分完成才重绑，整行完成只保留原绑定，无完成则仅释放。两入口均不因历史订单带外币或采购税重新参加财税使用。

### 五入口关系锁与函数实测附表

按同一锁级和相同入口集合合并。表内一个对象属于所列全部入口。EXECUTE 所列包含普通函数及由数据库触发的函数。未在提交前统计中出现的延迟触发器、只解析名称的模式、需检、有预留、客户货权及外币分支仍依上文逐项核查。签发及查回也包含别名和原号重放的观察。准备包括最后读计划发生变化后读取当前请求的共享锁。隔离夹具的两张模拟签发表不进入生产清单。

|入口|关系锁或调用|原名|
|---|---|---|
|停止|AccessShareLock|`cp6_transfer_local_v1.demand_versions`|
|准备、执行|AccessShareLock|`cp6_capacity_v1.domains`、`cp6_stock_posting_v1.action_results`、`cp6_stock_posting_v1.claim_spends`、`cp6_stock_posting_v1.control_ranges`|
|执行|AccessShareLock|`cp6_controlled_document_v1.availability`、`cp6_controlled_document_v1.heads`、`cp6_controlled_document_v1.versions`、`cp6_document_review_application_v1.applications`、`cp6_document_review_application_v1.receipts`|
|执行|AccessShareLock|`cp6_engineering_baseline_v1.baselines`、`cp6_engineering_iteration_v1.heads`、`cp6_engineering_iteration_v1.versions`、`cp6_engineering_revision_v1.heads`、`cp6_engineering_revision_v1.working_versions`|
|执行|AccessShareLock|`cp6_file_content_v1.contents`、`cp6_file_content_v1.disposition_completions`、`cp6_file_content_v1.dispositions`、`cp6_file_content_v1.events`、`cp6_file_content_v1.heads`|
|执行|AccessShareLock|`cp6_inbound_receipt_v1.facts`、`cp6_inbound_receipt_v1.requests`、`cp6_inbound_receipt_v1.source_roots`、`cp6_iteration_review_v1.submissions`、`cp6_location_control_v1.controls`|
|执行|AccessShareLock|`cp6_location_control_v1.events`、`cp6_location_draft_v1.locations`、`cp6_location_hierarchy_v1.heads`、`cp6_location_hierarchy_v1.versions`、`cp6_location_kind_v1.heads`|
|执行|AccessShareLock|`cp6_location_kind_v1.versions`、`cp6_operations_owner_v1.department_mappings`、`cp6_po_v1.events`、`cp6_po_v1.evidence`、`cp6_po_v1.evidence_readers`|
|执行|AccessShareLock|`cp6_po_v1.orders`、`cp6_po_v1.rates`、`cp6_po_v1.site_access`、`cp6_po_v1.tax_uses`、`cp6_pur_gr_v1.arrivals`|
|执行|AccessShareLock|`cp6_pur_gr_v1.facts`、`cp6_pur_gr_v1.receipts`、`cp6_quality_policy_v1.family_cuts`、`cp6_quality_policy_v1.revisions`、`cp6_quality_policy_v1.source_originals`|
|执行|AccessShareLock|`cp6_quality_policy_v1.task_contexts`、`cp6_quality_specification_v1.controls`、`cp6_quality_specification_v1.heads`、`cp6_quality_specification_v1.records`、`cp6_quality_specification_v1.versions`|
|执行|AccessShareLock|`cp6_reservation_v1.entries`、`cp6_rfq_v1.edits`、`cp6_rfq_v1.links`、`cp6_rfq_v1.records`、`cp6_rfq_v1.rfqs`|
|执行|AccessShareLock|`cp6_rfq_v1.site_access`、`cp6_rfq_v1.source_versions`、`cp6_rfq_v1.states`、`cp6_stock_move_v1.writer_bindings`、`cp6_stock_posting_v1.aliases`|
|执行|AccessShareLock|`cp6_stock_posting_v1.command_keys`、`cp6_stock_posting_v1.results`、`cp6_stock_posting_v1.source_uses`、`cp6_stock_return_v1.movement_sequences`|
|签发、准备、执行|AccessShareLock|`cp6_stock_posting_v1.root_identities`|
|执行|AccessShareLock|`cp6_warehouse_draft_v1.consumer_fences`、`cp6_warehouse_draft_v1.warehouses`、`cp6_wms_iqc_v1.dispositions`、`cp6_wms_iqc_v1.observation_events`、`cp6_wms_iqc_v1.tasks`|
|执行|AccessShareLock|`public.T_InboundOrder`、`public.T_InboundReceipt`、`public.T_InboundReceiptDetail`、`public.T_StockTake`、`public.T_StockTakeDetail`|
|执行|AccessShareLock|`public.T_WmsSequence`、`public.T_WorkOrder`|
|执行、查回、停止|AccessShareLock|`public.T_StockTransaction`|
|签发、准备、执行|AccessShareLock|`cp6_engineering_product_v1.heads`、`cp6_engineering_product_v1.mapping_heads`、`cp6_engineering_product_v1.mapping_versions`、`cp6_engineering_product_v1.versions`、`cp6_inventory_identity_v1.heads`|
|签发、准备、执行|AccessShareLock|`cp6_inventory_identity_v1.versions`、`cp6_physical_site_identity_v1.heads`、`cp6_physical_site_identity_v1.versions`、`cp6_product_identity_v1.heads`、`cp6_product_identity_v1.versions`|
|签发、准备、执行|AccessShareLock|`cp6_transfer_environment_v1.source_namespaces`、`cp6_uom_profile_v1.heads`、`cp6_uom_profile_v1.product_heads`、`cp6_uom_profile_v1.product_versions`、`cp6_uom_profile_v1.versions`|
|签发、准备、执行|AccessShareLock|`public.Space_Site`、`public.T_ProductMaster`|
|签发、准备、执行、停止|AccessShareLock|`cp6_transfer_local_v1.bindings`|
|签发、准备、执行、查回、停止|AccessShareLock|`cp6_authentication_v1.identity_admission_revisions`、`cp6_main_owner_v1.operations`、`cp6_scope_authorization_v1.environment`、`cp6_stock_posting_v1.executions`、`cp6_stock_posting_v1.legs`|
|签发、准备、执行、查回、停止|AccessShareLock|`cp6_stock_posting_v1.pool_writes`、`cp6_stock_posting_v1.root_legs`、`cp6_transfer_environment_v1.binding`、`cp6_transfer_environment_v1.tenants`、`cp6_transfer_environment_v1.versions`|
|签发、准备、执行、查回、停止|AccessShareLock|`cp6_transfer_request_v1.managed_versions`、`public.Sys_Dept`、`public.Sys_MenuAction`、`public.Sys_Menus`、`public.Sys_RoleAction`|
|签发、准备、执行、查回、停止|AccessShareLock|`public.Sys_RoleDataScope`、`public.Sys_RoleFieldPerm`、`public.Sys_RoleMenus`、`public.Sys_Roles`、`public.Sys_Tenants`|
|签发、准备、执行、查回、停止|AccessShareLock|`public.Sys_UserRole`、`public.Sys_Users`、`public.T_Location`、`public.T_Stock`、`public.T_Warehouse`|
|签发、准备、执行、查回、停止|AccessShareLock|`public.T_WmsRoleScope`|
|停止|EXECUTE|`cp6_transfer_local_v1.binding_guard`、`cp6_transfer_local_v1.claim_evidence_id`、`cp6_transfer_local_v1.valid_map`、`cp6_transfer_local_v1.valid_ranges`|
|执行|EXECUTE|`cp6_approval_binding_v2.ready`、`cp6_approval_decision_v2.ready`、`cp6_approval_decision_v2.ready_before_recovery`、`cp6_approval_intake_v2.ready`、`cp6_approval_start_v2.ready`|
|执行|EXECUTE|`cp6_approval_start_v2.ready_before_subflows`、`cp6_approval_tasks_v2.ready`、`cp6_controlled_document_v1.availability_ready`、`cp6_controlled_document_v1.ready`、`cp6_document_review_application_v1.ready`|
|执行|EXECUTE|`cp6_document_review_fact_v1.ready`、`cp6_document_review_v1.ready`、`cp6_engineering_baseline_v1.hold_source`、`cp6_file_content_v1.ready`、`cp6_file_content_v1.workflow_ready`|
|执行|EXECUTE|`cp6_inbound_receipt_v1.hold_request`、`cp6_inbound_receipt_v1.hold_source`、`cp6_location_control_v1.open_blocks`、`cp6_location_control_v1.ready`、`cp6_location_draft_v1.ready`|
|执行|EXECUTE|`cp6_location_hierarchy_v1.ready`、`cp6_location_kind_v1.lock_read`、`cp6_pur_gr_v1.committed_facts`、`cp6_pur_gr_v1.committed_tuple`、`cp6_pur_gr_v1.hold_arrival`|
|执行|EXECUTE|`cp6_pur_gr_v1.hold_receipt`、`cp6_quality_specification_v1.ready`、`cp6_stock_move_v1.reject_legacy_writer`、`cp6_stock_ordinary_authority_v1.before_write`、`cp6_storage_core.set_rowversion_v1`|
|执行|EXECUTE|`cp6_warehouse_draft_v1.use_guard`、`cp6_workflow_authoring_v2.activation_ready`、`cp6_workflow_authoring_v2.publication_ready`、`cp6_workflow_authoring_v2.ready`|
|执行、停止|EXECUTE|`cp6_transfer_local_v1.budget_guard`|
|签发、准备|EXECUTE|`cp6_controlled_document_v1.availability_complete`、`cp6_location_rule_review_control_v1.command_complete`、`cp6_requirement_impact_v1.complete`|
|签发、准备、执行|EXECUTE|`cp6_inventory_identity_v1.ready`、`cp6_physical_site_identity_v1.payload`、`cp6_product_identity_v1.payload`|
|签发、准备、执行、停止|EXECUTE|`cp6_authentication_v1.before_change`|
|签发、准备、执行、查回、停止|EXECUTE|`cp6_authentication_v1.acquire`、`cp6_platform_admin_guard_v1.acquire`、`cp6_scope_authorization_v1.writers_ready`、`cp6_transfer_environment_v1.ready`、`cp6_transfer_environment_v1.source_profiles`|
|停止|RowExclusiveLock|`cp6_transfer_local_v1.bindings`、`cp6_transfer_local_v1.evidence_ids`|
|执行|RowExclusiveLock|`cp6_stock_posting_v1.action_results`、`cp6_stock_posting_v1.aliases`、`cp6_stock_posting_v1.claim_spends`、`cp6_stock_posting_v1.command_keys`、`cp6_stock_posting_v1.control_ranges`|
|执行|RowExclusiveLock|`cp6_stock_posting_v1.executions`、`cp6_stock_posting_v1.legs`、`cp6_stock_posting_v1.line_effects`、`cp6_stock_posting_v1.outbox`、`cp6_stock_posting_v1.pool_writes`|
|执行|RowExclusiveLock|`cp6_stock_posting_v1.resolved_ranges`、`cp6_stock_posting_v1.results`、`cp6_stock_posting_v1.root_identities`、`cp6_stock_posting_v1.root_legs`、`cp6_stock_posting_v1.source_uses`|
|执行|RowExclusiveLock|`cp6_stock_return_v1.movement_sequences`、`public.T_Stock`、`public.T_StockTransaction`、`public.T_WmsSequence`|
|执行、停止|RowExclusiveLock|`cp6_transfer_local_v1.budgets`|
|签发、准备、执行、停止|RowExclusiveLock|`cp6_main_owner_v1.operations`、`cp6_transfer_request_v1.managed_versions`|
|签发、准备、执行、查回、停止|RowExclusiveLock|`cp6_platform_admin_guard_v1.root`|
|停止|RowShareLock|`cp6_transfer_local_v1.budgets`、`cp6_transfer_local_v1.demand_versions`|
|执行|RowShareLock|`cp6_inbound_receipt_v1.requests`、`cp6_inbound_receipt_v1.source_roots`、`cp6_pur_gr_v1.arrivals`、`cp6_pur_gr_v1.receipts`、`cp6_stock_posting_v1.executions`|
|执行|RowShareLock|`cp6_stock_posting_v1.legs`|
|签发、准备、执行、停止|RowShareLock|`public.Sys_Tenants`|
|签发、准备、执行、查回、停止|RowShareLock|`cp6_scope_authorization_v1.fences`|
|准备|ShareLock|`cp6_capacity_v1.domains`|
|执行|ShareLock|`cp6_engineering_baseline_v1.source_guard_document`、`cp6_engineering_baseline_v1.source_guard_engineering_product`、`cp6_engineering_baseline_v1.source_guard_file`、`cp6_engineering_baseline_v1.source_guard_quality`、`cp6_engineering_baseline_v1.source_guard_revision`|
|执行|ShareLock|`cp6_engineering_baseline_v1.source_guard_site`、`cp6_engineering_baseline_v1.source_guard_uom`、`cp6_location_control_v1.controls`、`cp6_location_control_v1.events`、`cp6_location_draft_v1.locations`|
|执行|ShareLock|`cp6_location_hierarchy_v1.heads`、`cp6_location_hierarchy_v1.versions`、`cp6_location_kind_v1.heads`、`cp6_location_kind_v1.versions`、`cp6_warehouse_draft_v1.warehouses`|
|执行|ShareLock|`public.Pur_GoodsReceipt`、`public.Space_AbcSnapshot`、`public.T_BarcodeAlias`、`public.T_ClientDevice`、`public.T_CrossDockOrder`|
|执行|ShareLock|`public.T_DeviceActivation`、`public.T_InkLot`、`public.T_IotSensor`、`public.T_KitMaster`、`public.T_KitOrder`|
|执行|ShareLock|`public.T_LabelJob`、`public.T_LogisticsUnit`、`public.T_LpnPolicy`、`public.T_MobileTask`、`public.T_MobileTaskReservation`|
|执行|ShareLock|`public.T_Pallet`、`public.T_PaperRoll`、`public.T_PlateMoldStock`、`public.T_RemnantMaterial`、`public.T_ReplenishOrder`|
|执行|ShareLock|`public.T_RmaDetail`、`public.T_RmaHeader`、`public.T_SampleStock`、`public.T_SlottingPlan`、`public.T_SpaceDispatchApprovalRequest`|
|执行|ShareLock|`public.T_StockSerial`、`public.T_StockSerialTransaction`、`public.T_WcsTask`、`public.T_WmsBin`、`public.T_WmsFeatureFlag`|
|执行|ShareLock|`public.T_WmsFeatureFlagChange`|
|签发、准备、执行|ShareLock|`cp6_engineering_product_v1.heads`、`cp6_engineering_product_v1.mapping_heads`、`cp6_engineering_product_v1.mapping_versions`、`cp6_engineering_product_v1.versions`、`cp6_inventory_identity_v1.heads`|
|签发、准备、执行|ShareLock|`cp6_inventory_identity_v1.versions`、`cp6_physical_site_identity_v1.heads`、`cp6_physical_site_identity_v1.versions`、`cp6_uom_profile_v1.heads`、`cp6_uom_profile_v1.product_heads`|
|签发、准备、执行|ShareLock|`cp6_uom_profile_v1.product_versions`、`cp6_uom_profile_v1.versions`、`public.Space_Site`|
|签发、准备、执行、查回|ShareLock|`public.M_Machine`、`public.T_DefectRecord`、`public.T_InboundOrder`、`public.T_InboundOrderDetail`、`public.T_InboundReceipt`|
|签发、准备、执行、查回|ShareLock|`public.T_InboundReceiptDetail`、`public.T_MachineDowntime`、`public.T_MaterialShortage`、`public.T_MesSequence`、`public.T_OeeDaily`|
|签发、准备、执行、查回|ShareLock|`public.T_Order`、`public.T_OrderDetail`、`public.T_OrderMaterial`、`public.T_OrderProcess`、`public.T_OrderProcessNote`|
|签发、准备、执行、查回|ShareLock|`public.T_OutboundOrder`、`public.T_OutboundOrderDetail`、`public.T_ProductionResult`、`public.T_QcInspection`、`public.T_QcInspectionItem`|
|签发、准备、执行、查回|ShareLock|`public.T_QualityInspection`、`public.T_QualityInspectionItem`、`public.T_ShippingPackage`、`public.T_Stock`、`public.T_StockTake`|
|签发、准备、执行、查回|ShareLock|`public.T_StockTakeDetail`、`public.T_StockTransaction`、`public.T_WmsSequence`、`public.T_WorkOrder`、`public.T_WorkOrderMaterial`|
|签发、准备、执行、查回|ShareLock|`public.T_WorkOrderProcess`|
|签发、准备、执行、查回、停止|ShareLock|`cp6_transfer_environment_v1.binding`、`cp6_transfer_environment_v1.tenants`、`cp6_transfer_environment_v1.versions`、`public.M_DefectCategory`、`public.M_GenericCode`|
|签发、准备、执行、查回、停止|ShareLock|`public.M_InspectionTemplate`、`public.T_Location`、`public.T_OutboundRoutingRule`、`public.T_ProductMaster`、`public.T_ProductMaterial`|
|签发、准备、执行、查回、停止|ShareLock|`public.T_ProductProcess`、`public.T_Warehouse`、`public.T_WmsRoleScope`|
|执行|ShareRowExclusiveLock|`cp6_capacity_v1.domains`|
|签发、准备、执行、查回、停止|ShareRowExclusiveLock|`public.M_Machine`、`public.T_DefectRecord`、`public.T_InboundOrder`、`public.T_InboundOrderDetail`、`public.T_InboundReceipt`|
|签发、准备、执行、查回、停止|ShareRowExclusiveLock|`public.T_InboundReceiptDetail`、`public.T_MachineDowntime`、`public.T_MaterialShortage`、`public.T_MesSequence`、`public.T_OeeDaily`|
|签发、准备、执行、查回、停止|ShareRowExclusiveLock|`public.T_Order`、`public.T_OrderDetail`、`public.T_OrderMaterial`、`public.T_OrderProcess`、`public.T_OrderProcessNote`|
|签发、准备、执行、查回、停止|ShareRowExclusiveLock|`public.T_OutboundOrder`、`public.T_OutboundOrderDetail`、`public.T_ProductionResult`、`public.T_QcInspection`、`public.T_QcInspectionItem`|
|签发、准备、执行、查回、停止|ShareRowExclusiveLock|`public.T_QualityInspection`、`public.T_QualityInspectionItem`、`public.T_ShippingPackage`、`public.T_Stock`、`public.T_StockTake`|
|签发、准备、执行、查回、停止|ShareRowExclusiveLock|`public.T_StockTakeDetail`、`public.T_StockTransaction`、`public.T_WmsSequence`、`public.T_WorkOrder`、`public.T_WorkOrderMaterial`|
|签发、准备、执行、查回、停止|ShareRowExclusiveLock|`public.T_WorkOrderProcess`|

## 验收分工与保留出口

甲段的原验收表和直接后继 18 条继续适用。本段仅更新下列本地移动场景，未关闭整卡目标。未触及 WP10-63 的页面、来源适配或创建槽永久关闭，也没有实施 WP10-11 的在途和分收。

|原项|乙一段验证路径|责任边界|
|---|---|---|
|001、002、003、012、020|真实创建、独立审批和阶段分配后进入 ISSUE、PREPARE、EXECUTE。二十件实物移动、两个预留、两根整组、末腿回滚、相邻成功、交叠和漏选拒绝。|原根 100 及 Claim 30 的精确样本和同根分处两地的 4、6 样本沿用并复核库存参加者。正式请求的两根样本按各自 StockId 分行。|
|005、007、014、015、016、017、019|使用登记不扣第二次，漏 Claim、预留事实不全、错误用途、货主、位置容量超限、半份串号均拒绝。|未覆盖全部容量域组合、跨站或多分配矩阵。|
|006|正式阶段实测两份 Claim 各 10、两份 Use 同组保护和完成。|单 Claim 跨两个 Binding 的 4＋6 只生成一个 Use 见 [WP10-56](../WP10-56/DELIVERY.md#L69)、[WP10-62](../WP10-62/DELIVERY.md#L47)。该组合尚未走正式 Stage。|
|010|正式阶段实测容量准备、目标超限拒绝和双腿提交。|同域出入各 10、净零仍持锁并核对两端见 [WP10-59](../WP10-59/DELIVERY.md#L72)。正式阶段未逐锁验证该组合。|
|011|正式阶段实测第二根末腿失败整组回滚，未引入另一商品抢占同一容量域。|不同池同域竞争、规则变化见 [WP10-59](../WP10-59/DELIVERY.md#L73)。正式阶段等待后重读并拒绝的组合仍待联验。|
|023、036|真实执行对同一 Allowance 归并 4 和 7，对上限 10 拒绝。已完成 20 的绑定在关闭后仍保留，释放的尾段 10 可新申请。|同来源换版和旧入口切换留乙二。|
|024–028、034、098、106|签发、准备和执行重新核当前批准、签发、授权与内容，异体冲突。真实过账后撤新写权仍能按原号读取，跨环境或无权不能制造效果。|撤回换人留乙二。|
|029–032、047–056、107–112|登记及保护整组提交，准备保留原号，回包丢失查回原结果，拒绝换号，确证中止按原号整笔重试。|停止与执行并发矩阵、已准备未执行关闭和永久拒绝后继留乙二。跨仓及差异、补链仍归 WP10-11。|
|077–082、095、096|复核 MAT 只读分流。库存 POSTED 与下游 RECEIVED 按不同原件展示，原执行回执不改。|消费应用由下游证明，未验页面、真实上线签发、生产权限或远端采用。|
|035、087、090、097|本段未实施。|等值改稿、同范围写者切换和一行跨两根由乙二承接。|

### 原编号处理

原命令查询只披露当前可读且已提交的原件。404 同时覆盖不存在和不可读，单独收到 404 不能证明未发生。新指令先签发再准备和执行。后两步的编号由首签固定，任何分支均不能更换阶段执行号。调用端的刷新、清存档、身份切换、跨页面和换人由 WP10-63 与乙二段按各自范围承接。

|观察|首次发送|原先未明后重试|
|---|---|---|
|成功或原号已登记|保留原结果。请求现状另读。|同号同体取原结果，库存在同一阶段只应用一次。|
|TRANSFER_OPERATION_RESERVED|先核所选指令。误用固定号的命令未登记，不占用该号，准备、执行仍按原指令继续。|保留原编号与原文，先读原操作和当前阶段。不能因别名被拒就把原动作判为失败或换执行号。|
|行货主或用途不对应|写入前拒绝，按行号核对签发依据。无权查看时仅返回 404。|保留原号，查原件及阶段，恢复原依据后同号重试。被拒的尝试不改份额和实物。|
|登记前输入错误、超限或缺原件|核实原因并修正。准备和执行继续使用首签固定编号。|保留原号和原正文，先读日志及阶段，避免把迟到提交当成无效果。|
|异体冲突、过时修订或强标签|查原指令并按最新版本核实。不得让异体覆盖已有原件。|先查原号，可读时对照首次原件，未核实前不重做。|
|确定回滚、暂时失败或容量不足|40001、40P01 由服务整笔再试一次，复核余额和准入后仍用原号。|未决仍查原号，同一阶段和原准备不换号。|
|断线或确认丢失|保留原号，查原操作，不释放占用。|只按原阶段核实，不能据 404 断言未登记。|
|撤权、跨租户或不可读|无新写。恢复原身份和可读范围后查询。|保留编号。仅撤新写权时，原结果仍按当前可读性查回。|
|来源变化、过期或撤回待决|拒绝新效果。依据恢复后核原阶段和版本。|先核既有原件，无原件时保持占用，待恢复后同号处理。永久关闭留乙二。|

## 乙一段返工第一轮验证

增量证据根内，red-build 和 green-build 为十项目 Release /m:2，均为 0 错误、318 警告。每次构建和每组测试独立经 heavy-guard。隔离 PostgreSQL 采用 --no-build、--jobs 1，每组限 900 秒。按最后一次适用的 TRX 核对，WP1010_B1_ 的 14 个方法共 18 项通过，跳过 0 项。详见 b1-coverage.txt 和分组原件。

|组|实测与复用|
|---|---|
|red|4 项均复现旧实现未拒绝。签发重发占用执行号，单根、两根整组指向另一法人，计划用途自洽却不符批准依据。|
|identity|3 项错配和 1 项规则对应通过，拒绝前后对比实物、份额、原件及版本。覆盖建请求缺失或错误依据、分配前及提交前改依据、恢复原依据。客户和 UUID 大小写在同一比较函数验证，未做客户收货到过账全链。固定号用例走到最终余额断言时失败，误将无预留的目标已分配量期望为 20。|
|fixed-build、fixed|仅改该断言并补来源余额。重编 0 错误、241 警告，8 份变动源码均与最终 PDB 匹配。只重验该单例，通过。核候选号碰撞、两种别名、停止、另一请求、建稿和双连接争同号。原执行重放无新增写入，两端实物 80 和 20，已分配量均为 0。沿用 identity 其余 4 项。|
|posting|6 项通过。有预留时目标实物和已分配量均为 20，带质量使用的回滚重试、串号半份拒绝、两根末腿失败、40001、40P01 和超额拒绝均实测。role-check.txt 对照五入口，去除模拟表 7 条后为 839 条，差异 0。|
|quality|4 项库存历史与质量裁定、3 项动作权限和原件保留通过。未改迁移、身份或权限目录。|
|managed|9 项受管请求回归通过，覆盖并发创建别名、坐标与领退料分流、丢确认、单位 UUID、交叠需求、保存点未提交、普通组读写、HTTP 隐藏同体和两根未明。|
|stock|WP1060C_BothEndsAndAncestors、WP1060C_OwnerAndMetadata 均通过，沿库存入口核两端和父链、货主及元数据。|

按本轮最后一次适用的结果合计 29 项通过、0 失败、0 跳过。verified-counts.txt、observations.json 和 last-results.json 保留历次观察和采用结果，已核对每份 TRX 的 SHA256、发现数、列出数及执行数。受脱敏影响的单例由分区唯一差集和总数核对。未重跑原输入成功项、全量或远端 Actions，未验证生产签发、生产最小授权或大规模历史日志下的占号查询性能。底层库存对已落库维度及移动证明原文的完整性检查保持不变。

## 乙一段首轮验证记录

本机只执行[任务定义](../../task-definitions.json#L19884) 范围内的 PostgreSQL 定向验证。每个构建和测试组分别经 heavy-guard，十项目 Release /m:2，测试为 --no-build、--jobs 1、单组 900 秒，使用 55952–55960。最后一次 role-build 为 0 错误、318 警告。role-pdb.json 与提交前摘要检查包含本轮全部 31 份 C# 文件。没有运行全量或外部 Actions。

### 三条裁定与原件

- [检验准入](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Final.cs) 在普通移动见到原决定对应的 WITHDRAW 处于 FROZEN 或 APPROVED 时暂停。仅专业来源明确给出相符的失效、撤销或拒绝依据才放行。原撤回决定已经生效时仍按原协议失去当前决定。原来的移动先赢用例先验证有效待办会阻止移动，再模拟审批过期，确认迟到的旧审批不能覆盖新使用。
- [库存历史](../../../../CP6.Core/Services/Wms/StockKernel/StockIqcStoreV1.cs) 从同一可见切点的出生和移动腿反查根去过的全部库存行。即使本次移动的区间从未去过先前的库位，也须可读那个库存行。准备、执行及查回分别走当前披露。未登记旧请求和直接移库没有改接到本协议。
- 仅对已通过普通质量使用准入、确认应用且选段合格的根，在移动复核与最后期限检查中排除采购商业截止时间。原发生时间和商业依据起点、来源、版本、有效叶、质量政策、资格和移动证明继续核对。免检与其他未取得该使用的根继续检查商业期限。具体见 [移动核查](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.MoveAdmission.cs) 及 [整组期限](../../../../CP6.Core/Services/Wms/StockKernel/StockMoveQualityUseV1.cs)。

### 分组与复用

|证据组|结果及采用范围|
|---|---|
|red-build、red|原起点新增 3 例，全部预期失败。原程序未识别签发、未安装本次迁移、待审撤回未阻止移动。失败日志和 TRX 留存。|
|local-build、compile-build|首次实现构建多传一个取消参数，移除后重新编译通过。|
|local、local2|首组 2 项通过。第二组 3 项通过，普通角色在完成全部写入并撤组后，按表名探测权限时因失去模式 USAGE 返回 42501。该项明确计失败。|
|role-build、role|改为按 OID 核对并实际访问表断言 42501，补充同类型不同法人、跨环境隐藏、计划替换、两连接迟到请求和按原签发范围复核。3 项通过，覆盖普通成员 40P01、20 件与预留、需检相邻段。原版的 40001、OVER、串号半份分别复用 local、local2 两组中的适用结果，这三条未在末次构建下单独重跑。新增的共同读门、签发、计划终检路径由 role 和 managed 复核，库存重试、额度及串号原算式未变。|
|quality、qreg|三条裁定 4 项，直接回归 5 项。包含两个撤回顺序、仅收到未应用、末次授权等待跨越政策期限和第二根失败。|
|managed、rsv|受管回归 20 项，新增权限、前滚与动作目录 3 项，直接预留回归 15 项。|
|catalog、auth|Core 身份目录及依赖 2 项、权限目录 9 项。末次构建未改迁移、目录、路由或权限反射配置。|
|locks、move|库存根锁和名册容量 4 项、原子组和位置 5 项。|
|move2|5 项通过，覆盖跨站授权、逐份 Grant、两端和父链、货主及技术用途。|

以上按最后一次适用结果统计为 **78 项通过，0 失败，0 跳过**。其中乙一段 13、甲段受管请求 20、预留 15、库存 14、质量 5、身份目录 2、权限目录 9。证据根下的 verified-counts.txt、last-results.json、observations.json、各组 partitions.json、summary.json 和 results/p*.trx 分别保留分组、末次结果、历次观察、发现、退出码与原件。检查了每份 TRX 的 SHA256，以及发现、列出、执行和跳过数。脱敏工具遮住的两个单例名按各自分区唯一差集和已核通过数定位。失败批次未整体计作通过。

本轮的执行测试在 [TransferLocalPostingPostgreSqlTests](../../../../CP6.Tests/Erp/TransferLocalPostingPostgreSqlTests.cs) 中，裁定、目录和原件探针在 [TransferManagedMovePostgreSqlTests](../../../../CP6.Tests/Erp/TransferManagedMovePostgreSqlTests.cs) 中。使用已有采购、检验、名册和容量夹具，没有在产品代码中加入模拟通道。审批状态来源由夹具按同事务、同主体和请求摘要模拟，实际决定、库存应用、使用记录及回滚走产品路径。真实业务签发、最小生产授权和 Planning 应用未测。

执行期间本地 origin/main 更新到 90ab2785b683b7c90673d7309b4a880c78301821，第二父提交为本轮起点 d2c612bf623cee29c9448aacef4b4b0d391c660c，两者树均为 e5fc732af7a0c733d42482b798c8138cdc0fe0a9。完整差异为空。本轮不另改分支历史，未推送或操作 PR、台账与席位，乙一段仍待主控与独立复核。

---

下方保留甲段交付原文，乙一段接续的项目以本节实测为准。

# WP10-10 正式调拨甲段

DEV-4 本地交付范围为需求、受管请求、阶段份额、批准和停止、三坐标、领退料只读关联、原编号查回与占用终检提速。整卡仍需乙段实际执行。指定 Main 基线 6222d5dd2435c82bd1bdb31dee9eaf0eb9eda633，续接起点 52ff389f5c72b488fc4aa09c8b9f122feec6fed7。证据根为 D:/CP6-test-artifacts/WP10-10/a-20261228T221938Z/。各项均为本地证据。

甲段第一轮返工从 abf47e497816efc250b9dafa3e54dec70bbec2c9 开始，已接合 Main c4f0c253019638ee31037ff2994c4d5cf9d78bcf。增量证据在 D:/CP6-test-artifacts/WP10-10/r1a-20261229T010652Z/。以下未另标的运行原件仍指甲段首轮证据根。

## 实现与边界

- [受管合同](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedContractV1.cs) 与 [独立入口](../../../../CP6.WebApi/Controllers/Wms/TransferManagedRequestController.cs) 使用 /api/wms/transfer/v1。写入要求 Idempotency-Key 与正文 OperationId 相同。创建和别名返回同一原始 201，按原编号返回原始快照，当前请求另读。正文强标签由环境、对象、修订、状态、内容、批准和阶段共同生成，传入 If-Match 时还要求同一强标签。上限按请求和单次阶段分别检查，超限整体拒绝。
- [来源](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedSources.cs) 在同一连接内读外部签发、当前库存行、商品、单位、仓位和站点。按签发来源标识固定预算键，沿用 [TransferDemandBudgetV1](../../../../CP6.Core/Services/Wms/Transfer/TransferDemandBudgetV1.cs) 的精确区间、绑定和触发器。一个来源原件对应一个本地需求，绑定整个已签发范围，阶段再分片。输入换算经当前单位目录，在途坐标保留独立站点引用。MES_MAT 保留三成员 MatRef 和独立摘要，只读关联。外部来源适配未登记时拒绝，生产没有默认签发者。
- [阶段](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedStages.cs) 同时记录请求、来源和根的半开区间及等长映射。来源和根可以从非零点开始。标为 UNKNOWN 后仍占用，禁止直接停止该段，必须由具备独立确认权且非分配人、非报告人的主体确认未发生。整单停止防止新分配，仍有未明确份额时保持 STOPPING 和原绑定，全部明确后释放。只有乙段的真实库存结果才能使完成量增加。甲段不提供伪造完成量的入口。
- [存储](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedStoreV1.cs) 只追加完整修订。外层不接受嵌套事务，读原结果时同时核日志主体、合同、对象、环境、原修订和顶层 writer_xid。旧日志在子事务内仅凭 xmin 不能证明已提交。原件先过当前披露门，再处理正文冲突。新旧请求不会互相选中。
- [占用终检](../../../../CP6.Core/Services/Wms/Reservations/ReservationAuthorityV1.cs) 对本次继承对象核事务、组织版本和每位签发人的当前权限，继续执行每份使用的来源、名册、动作、占用、版本和执行结果检查。实际流水逐笔复核由 [根回调](../../../../CP6.Core/Services/Integration/OperationsAccessV1.StockInheritance.cs) 统一执行。保留首次缺席关闭逐笔核对，普通登记仍查整组选段的已提交占用。

## 事务与锁次序

1. 进入 OperationsOwnerV1 的原生 ReadCommitted 工作单元，认证根、业务关系、主数据、当前 query 主体和可读范围。读写分支均校验作用域根、租户租约和已登记的环境。未授权或无范围到此即止。
2. 写请求先锁原命令，再按租户、环境、沙箱、主体、草稿锁创建槽。已提交的原编号先披露，创建别名再回看首次原编号。只读请求不建槽。只有新命令追加对应动作的当前权限检查。
3. 创建先查编制部门和各行签发，再核原生库位、商品、单位、站点、库存范围。提交、批准、分配按原版本和强标签核当前状态。分配另核批准者当前权及范围。按全部预算键一次有序打开事务级锁，关联来源头和绑定。阶段在共同写围栏内对照本请求和其他请求相交的根段。停止及未发生确认只收窄原份额。
4. 同事务追加受管版本与命令原件，别名仅追加命令。当前对象、环境、来源参加者、角色和目录逐项终检，签发方复读完成后用同一数据库时点核全组期限。外层唯一提交。确证 40001 或 40P01 整笔重试一次，提交确认丢失保持原号查回。

不同需求的预算锁互不排斥。同一库存根的区间不重叠依赖原有公共写锁，包含认证根和业务图的 SHARE ROW EXCLUSIVE。若缩小锁范围，必须保留从读取其他请求最新占用到提交的等价串行保证。

分配和提交前分别从原批准记录取得批准人，独立核 approve，再用该主体的请求和库存 query 重查可读范围。与普通读取共用 CheckManagedVisibility，分配人的库存权限不参与批准人判断。三处坐标的 Unit.Id 在生成创建原件前统一为小写 D 形 UUID，签发复读和商品目录对照使用同一规则。批次、草稿及业务键、单位版本仍逐字匹配，其他 UUID 写法没有放宽。

## 占用终检和行数上限

相同三档建数，复用 WP10-60 的已登记名册和库存移动夹具。计时仅包围过账调用，排除建数、准备、构建和等锁。红态与修正后各测一次，用查询数验证消除了重复扫描，单次耗时只作本机参考。实测原件为证据根的 red/logs/p001.test.log 第 14、28、42 行和 pg1/results/p001.trx 第 10、15、20 行。历史列来自 WP10-60-VERIFY-C2/cost-20261228T061953718578Z/result，不拿它与不同负载下的本轮耗时计算提速。

|行 × 占用|历史毫秒|继承版本查询前 → 后|全部语句前 → 后|本轮过账毫秒前 → 后|末腿后语句前 → 后|
|---|---:|---:|---:|---:|---:|
|21 × 2|2859|84 → 42|7346 → 7178|4518 → 3965|1818 → 1650|
|50 × 2|4615|200 → 100|10217 → 9817|7934 → 6599|2369 → 1969|
|50 × 10|6312|600 → 100|13289 → 11289|10763 → 8832|4465 → 2465|

单笔上限取 50 行，常量为 TransferRequestOwnerV1.ManagedLineLimit。每行初写和最终验证各一次，50 行增加至 10 份占用后仍是 100 次版本查询。实测最大档省去 2000 条语句，末腿后仍有 2465 条。没有向 500 行外推，也没有改库存服务或旧请求的行数上限。

## 部署前权限与锁核对

[迁移](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20270105100000_TransferManagedRequestV1.cs) 只前滚。新表先撤 PUBLIC 和安装者默认授权，再按 events、operations、bindings 三份原件的直接 grantee 逐权限取交集。只有 SELECT 和 INSERT，不给只读版本角色、继承成员或 PUBLIC 直授。不修改旧原件和角色授予，旧角色存在孤立动作时不自动激活该动作。已登记租户的动作只入 Sys_MenuAction。部署前核实租户具备菜单和动作定义，按业务职责单独授权。

### 七个入口的普通角色清单

这里按 [受管入口](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.Managed.cs)、[动作分派](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedStages.cs) 和 [预算存储](../../../../CP6.Core/Services/Wms/Transfer/TransferDemandBudgetV1.cs) 列当前迁移下的权限。下文同一模式后连续列出的对象都归该模式。对实际使用的模式核 USAGE，读表核 SELECT，调用函数核 EXECUTE。显式表锁与行锁分别核对。PostgreSQL 18 可用 MAINTAIN 满足这里的 SHARE 和 SHARE ROW EXCLUSIVE 表锁，不能只靠 SELECT 或 INSERT。FOR UPDATE、FOR SHARE 另需目标表至少一列 UPDATE。不要为取锁开放无关业务写入。

|入口|本次动作和读取|锁与新增效果|
|---|---|---|
|创建|新稿用 add，核编制部门、下述商品来源和签发原件。相同原号或草稿命中时先核原件可读，再比正文。|写公共锁 → 命令锁 → 主体草稿锁。新稿按键序取预算锁，读写预算和绑定，追加版本及日志。新别名只追加日志，原号重放没有新增效果。|
|提交|submit，核现有请求、强标签、内容和全部商品来源。|写公共锁 → 命令锁 → 来源 → 预算锁，读活动绑定，追加版本及日志。|
|批准或拒绝|approve，排除编制人和提交人。批准复核商品来源，拒绝只复核现有请求及绑定。|同提交，拒绝跳过商品来源并整单释放绑定。|
|分配或标未明|managed-stage。分配另按原批准人复核查询、批准、对象、部门、三库位和关联库存行，重读签发与商品来源。标未明只核原阶段及绑定。|同提交。分配在公共写锁内另读 managed_versions 中其他请求同根的最新阶段。标未明跳过商品来源，保留绑定。|
|停止|managed-stop，核请求或指定阶段。未明阶段禁止单独停止。|写公共锁 → 命令锁 → 预算锁。读活动绑定，追加版本及日志。整单无未明段才关闭并释放，有未明段保留 STOPPING。|
|确认未发生|managed-confirm，核未明阶段，排除分配人和报告人。|同停止。仅在 STOPPING 最后一段未明解除后整单释放。|
|查回|按请求读当前版本。按原号读日志及其准确版本，核主体、环境、已提交状态和当前读权。|读公共锁，无命令、草稿、预算锁，无追加。写路重放仍取写公共锁和相应命令、草稿锁。|

**公共路径。** 所有入口均须 wms-transfer-request/query。读取受管请求时另须 wms-stock/query，逐一核当前请求对象、部门、来源、目的、在途库位和关联库存行。分配人的权限不能代替原批准人的权限。MAT 关联只读沿用环境门、签发与关联库存可读核对，既有移动终检沿用文末所列合同。

- [认证根和关系图](../../../../CP6.Core/Services/Integration/OperationsOwnerV1.cs#L275) 先调用 cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire()。两层按调用者权限执行，读写入口均需 cp6_platform_admin_guard_v1.root 的 SELECT 和 revision 列 UPDATE，更新 singleton 行至事务结束。业务图为下方实测表 ShareRowExclusiveLock 的全部 31 张 public 表，读用 SHARE，写用 SHARE ROW EXCLUSIVE。主数据为该表首三行 ShareLock 中的 10 张 public 表，读写均 SHARE。纯取锁的关系按锁权限核，不据此授予全图读取。
- 身份与范围读取 public 下的 Sys_Tenants、Sys_Users、Sys_UserRole、Sys_Roles、Sys_RoleMenus、Sys_RoleAction、Sys_MenuAction、Sys_Menus、Sys_RoleDataScope、Sys_RoleFieldPerm、Sys_Dept、T_WmsRoleScope、T_Warehouse、T_Location、T_Stock，及 cp6_authentication_v1.identity_admission_revisions。按部门限制库存、商品等来源对象时另读 cp6_operations_owner_v1.department_mappings。请求本身按原编制人及部门核范围，不查旧请求 heads。
- [作用域](../../../../CP6.Core/Services/Sys/ScopeAuthorizationFenceV1.cs#L52) 复用认证根，读 cp6_scope_authorization_v1.environment，读 fences 并对租户环境的 WF_AUTH 行 FOR UPDATE，提交前复核。writers_ready() 查 pg_catalog.pg_trigger，经 current_setting、unnest、format、to_regclass 核写者登记。public 下的 Sys_TenantSsoConfigs、Wf_FlowDelegate、Wf_ApproverMap 在此仅解析表名。
- [环境](../../../../CP6.Core/Services/Wms/Transfer/TransferEnvironmentStoreV1.cs#L31) 对 cp6_transfer_environment_v1.binding、tenants、versions 取 SHARE 并读，入口及终检调用 ready() → source_profiles()。按 [九项来源登记](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261030007000_TransferEnvironmentV1.cs#L91)，所有入口都要能解析 cp6_product_identity_v1.versions、cp6_business_partner_identity_v1.versions、cp6_uom_profile_v1.versions 和 product_versions、cp6_engineering_product_v1.versions 和 mapping_versions、cp6_physical_site_identity_v1.versions、cp6_engineering_baseline_v1.baselines、cp6_inventory_identity_v1.versions。以上七个模式均须 USAGE。ready() 只经 to_regclass、to_regprocedure 和 pg_trigger 核登记，含 capture、advance、validate、provenance、namespace_insert 和作用域 immutable 的函数身份，不执行这些写触发器。仅实际查来源时读 source_namespaces 及下述原表。
- 查回和写路需按路径读 cp6_transfer_request_v1.managed_versions，原号、别名及写路另读 cp6_main_owner_v1.operations。命令、草稿经 hashtextextended 和 pg_advisory_xact_lock(bigint) 串行，预算锁按预算键排序后用同一锁函数。读原件核 pg_current_xact_id_if_assigned()，追加版本用 pg_current_xact_id()，日志和全组签发期限用 clock_timestamp()。新版本 INSERT 会触发至 Sys_Tenants 的外键检查。外键内部 KEY SHARE 由数据库执行，不据此给登录角色额外 UPDATE。
- 仅新效果需要上述版本表和日志表 INSERT。日志的 BEFORE 语句触发 cp6_authentication_v1.before_change() → acquire() → cp6_platform_admin_guard_v1.acquire()。延迟触发 cp6_controlled_document_v1.availability_complete()、cp6_location_rule_review_control_v1.command_complete()、cp6_requirement_impact_v1.complete()，后者解码结果。调拨日志不满足三个函数中各自的 Owner 分支，不因此读取文档、撤回和影响业务表。触发函数由数据库按现有登记执行，无需给登录角色单独直授触发函数。其内按调用者权限执行的语句和普通函数仍须有权。禁止更新、删除和清空受管版本的 cp6_rma_formal_v1.immutable() 不在正常插入路径。
- [预算与约束](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261026114000_TransferLocalDemandBudgetV1.cs#L18) 均在 cp6_transfer_local_v1。新建及后续决定读 bindings。创建另读 budgets 并 FOR UPDATE，读 demand_versions，首次登记 INSERT budgets、demand_versions，绑定时 UPDATE budgets.revision 并 INSERT bindings。插入预算或绑定均由 claim_evidence_id() 向 evidence_ids INSERT。释放另读并锁 budgets，UPDATE 预算修订和 bindings 的 state、closed_revision。只有查活动绑定时无需预算头写权。budget_guard() 在推进需求版本时读前后 demand_versions 及活动 bindings，binding_guard() 锁预算头 FOR UPDATE，插入时查版本和相交绑定。外键在预算头、版本、绑定间核引用，含延迟检查。CHECK 调用 valid_ranges(numrange[])、measure(numrange[])、valid_map(numrange[],numrange[],numeric) → valid_ranges，摘要用 encode、sha256。区间核对还用 cardinality、array_ndims、array_lower、unnest、generate_subscripts、isempty、lower、upper、lower_inf、upper_inf、lower_inc、upper_inc、scale、sum、bool_and、range_agg。

### 商品来源及条件分支

创建新稿、提交、批准和分配经过 [ResolveManaged](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedSources.cs) → Resolve → TransferProductSourcesV1.ReadWithinOwner → [InventoryIdentityOwnerV1.Sources](../../../../CP6.Core/Services/Wms/InventoryIdentityOwnerV1.Sources.cs)。先核当前主体对 wms-inventory-identity、product、uom-profile、plm-engineering-product、space-site 及库存的查询和对象范围，按决定原件另核签发人的 approve、confirm-inventory 等动作。来源终检与初读需要同一组权限。下面的 SHARE 均指表锁，另列的 FOR SHARE 和 FOR UPDATE 指行锁。未特别说明的读取仅需 SELECT 及相应模式 USAGE。

|适用条件与代码入口|读取及锁|函数和其他条件|
|---|---|---|
|商品、货权、用途和单位|cp6_inventory_identity_v1 的 heads、versions，cp6_uom_profile_v1 的 heads、versions、product_heads、product_versions，cp6_engineering_product_v1 的 heads、versions、mapping_heads、mapping_versions 均读并取 SHARE。读 public."T_ProductMaster" 及 cp6_product_identity_v1 的 heads、versions，主表已有公共 SHARE。|cp6_inventory_identity_v1.ready()、cp6_product_identity_v1.payload(jsonb)。商品、单位、映射和子来源逐个核环境出处。|
|站点与仓位|public."Space_Site"、cp6_physical_site_identity_v1.heads、versions 读并取 SHARE，复用仓库、库位和角色范围。|cp6_physical_site_identity_v1.payload(jsonb)。来源、目的、在途各按仓库站点映射核对。|
|客户货权，BusinessPartnerIdentityOwnerV1.ReadOwnedAsync|public."T_WebBusinessPartner"、cp6_business_partner_identity_v1.heads、versions 均读并取 SHARE，当前行与历史版本分别核对，提交前再读当前行。|cp6_business_partner_identity_v1.payload(jsonb)，核 erp-business-partner/query、业务伙伴对象范围及 BpName 读权。库存 OwnerCd 还须匹配当前 BpCd。|
|商品映射附法人或技术范围，EngineeringProductMappingService.HoldScopeSources|法人读 main_bp.scopes 并 FOR SHARE。技术范围读 cp6_engineering_revision_v1.heads 并 FOR SHARE，另读 working_versions。|按引用核工程修订查询、产品与配置原件。两者可独立于明确技术基线出现。|
|明确技术基线，EngineeringBaselineOwnerV1.Source → Store、View|复用作用域门，cp6_engineering_revision_v1.heads、working_versions 读并取 SHARE。当前迁移下按环境和租户取共享事务咨询锁，读 cp6_engineering_baseline_v1.baselines、release_intents、release_links。|plm-engineering-baseline/query 及对象范围。to_regclass 探测 release_intents，hashtextextended、pg_advisory_xact_lock_shared、cp6_engineering_baseline_v1.ready()。外层资源是 TransferRequest，未启用独立工程基线的 hold_source，不能据此省掉以下来源锁。|

**技术基线的下层读取。** 按 [基线 View](../../../../CP6.Core/Services/Plm/EngineeringBaselineOwnerV1.cs#L34) 依次核来源检查、冻结评审、原件引用的产出关系和发布意图。每项按实际引用核业务查询、字段和对象范围，专业决定按保存的签发人复核。表中列出的 ready() 均须 EXECUTE，来源观察和提交前复读也适用。下表不包含创建基线、修改评审或发布的权限。

|调用条件|表和锁|函数及间接调用|
|---|---|---|
|EngineeringSourceCheckService.CandidateSource → View → Evaluate、AuthorizeHistoricalPins、CheckAuthor|cp6_engineering_check_v1.runs 读取时也取 **SHARE ROW EXCLUSIVE**。复用修订、商品、映射、站点和单位，读 cp6_configuration_rule_v1.heads、versions 并取 SHARE。修订状态还读 baselines，未冻结时再读迭代头、版本及评审 submissions。|复核检查作者和历史引用。按 [组件](../../../../CP6.Core/Services/Plm/EngineeringSourceCheckService.Sources.cs#L129) 与工序绑定叠加以下分支。|
|EBOM、MBOM、路线、制造原件|cp6_engineering_bom_v1、cp6_engineering_routing_v1、cp6_engineering_manufacturing_v1 各自的 heads、versions 读并取 SHARE。旧材料或工艺引用按需读公共图的 T_ProductMaterial、T_ProductProcess。|分别调用所在模式的 ready()。复用父修订、配置规则、工程或商业产品、映射、场地、单位，路线按步骤核规格、机台、工作中心和工装。|
|机台或工作中心、资源能力与工时基准|public."M_Machine"、public."T_WorkCenter" 及 cp6_resource_source_v1.heads、versions 取 SHARE，按类型读主表和来源版本。能力和工时分别读 cp6_resource_capability_v1、cp6_uom_time_v1 的 heads、versions 并取 SHARE。|cp6_resource_source_v1.payload(text,jsonb)，能力另核 cp6_resource_capability_v1.ready() 和 approval_ready()。按引用复核单位和时间基准。|
|版模、工具规格，工序绑定另核实物关联|public."T_PlateMold"、cp6_plate_mold_source_v1 和 cp6_tool_specification_v1 的 heads、versions 读并取 SHARE。有关联时对 cp6_tool_association_v1.proposals、heads、versions、decisions、rounds、native_evidence、evidence_inbox、applications 取 SHARE，读提案、投影、决定、轮次、原证和应用。|cp6_plate_mold_source_v1.payload(jsonb)。关联表及证据表经 pg_trigger 核触发器，复核工程和实物两方的当前资格。|
|ToolInstanceStoreV1.Fence、HoldExactAsync|public."T_PlateMoldStock"、cp6_tool_instance_v1.heads、versions、registration_links 读并取 SHARE，同时对 cp6_tool_disposition_v1.facts 取 SHARE。按登记关联另读伙伴、产品、仓库、库位与角色范围。|cp6_tool_instance_v1.payload(jsonb)，核 pg_trigger、实物范围、字段和关联客户名披露。|
|质量规格、标准文档、评审交付物和问题证据|cp6_quality_specification_v1.heads、versions、controls、records 及 cp6_controlled_document_v1.heads、versions、availability 按引用读并取 SHARE。配置了评审环境时另读 cp6_document_review_application_v1.applications、receipts。|cp6_quality_specification_v1.ready()、cp6_controlled_document_v1.ready() 和 availability_ready()。文档审批走下列文档评审函数链。核父修订、站点、产品和规格单位。|
|文档内容和 FILE 原件|cp6_file_content_v1.contents、heads、events、dispositions、disposition_completions 读并取 SHARE。同模式 draft_sets、draft_items、draft_bindings、disposition_attempts 一并取 SHARE。|cp6_file_content_v1.ready()、workflow_ready()。可用性判定还须按文件存储合同核原始字节。|
|[冻结评审](../../../../CP6.Core/Services/Plm/IterationReviewOwnerV1.Freeze.cs#L14) → ApplicationContextAsync → Prepare、DisclosePackage|cp6_engineering_iteration_v1、cp6_iteration_candidate_v1 的 heads、versions 分别读并取 SHARE。项目成员复核对 public."Sys_Users" 另取 SHARE。旧评审来源另读 cp6_engineering_revision_v1.legacy_references。|两个模式各调 ready()。复读项目、迭代、候选前版、父候选的来源检查和历史问题证据。迭代成员、评审策略和实际投票人与被代理人分别重核。|
|评审策略、提交包和控制头|按环境和租户取共享事务咨询锁，读 cp6_iteration_review_v1.policies、submissions、native_identities，cp6_iteration_review_control_v1.issues、heads。此路径对 heads **FOR UPDATE**。|pg_advisory_xact_lock_shared、hashtextextended、cp6_iteration_review_v1.ready()、cp6_iteration_review_control_v1.effects_ready()。读提交包和批准决定，未进入评审写入或结清命令。|
|评审事实、应用和凭证|读 cp6_iteration_review_fact_v1.streams、facts，cp6_iteration_review_application_v1.applications、receipts。ApprovalDecisionSourceV2.Read 读 cp6_approval_decision_v2.decisions、cp6_approval_intake_v2.submissions，若命中撤回决定另读 cp6_approval_withdraw_v2.commands。|cp6_iteration_review_application_v1.ready()、cp6_approval_decision_v2.ready() 及下列内层函数。|
|迭代输入、需求版本与专业评估|cp6_requirement_set_v1、cp6_engineering_requirement_v1 的 heads、versions 和 cp6_requirement_evaluation_v1.heads、controls、records 读并取 SHARE。读 cp6_requirement_set_review_application_v1.applications、receipts，获批来源另读 cp6_requirement_set_review_fact_v1.streams、facts 及 cp6_requirement_set_review_v1.submissions，并复核审批决定。|前三个模式各调 ready()，评审应用调 cp6_requirement_set_review_application_v1.ready()。逐一复核成员、旧版、依赖、澄清、来源和单位。引用专业冲突结论还须有对应权威读取方。|
|迭代影响及需求依据|RequireImpactClear 读 cp6_requirement_impact_v1.requests、cases、assessments 和需求集、迭代版本。未获批输入进入影响评估时另读 dispatches。|cp6_requirement_impact_v1.ready()。有外部影响参加者时另核其实际读取合同。|
|需求来源及答复引用|销售订单读 public."T_Order"、"T_OrderDetail" 并按原协议 FOR UPDATE，读 cp6_sales_order_source_v1.legacy_originals，核已确认范围时另读 confirmed_scopes。工程接收原件读 cp6_engineering_intake_v1.requests。文档或文件来源另读 cp6_act_file_v1.grants。|订单复用 current_setting、set_config 和订单范围、价格金额读权。接收原件要求实际来源读权。普通文件排除活动专用附件时调用 cp6_act_file_v1.hold_source_v1(uuid)，该 SECURITY DEFINER 函数由定义者在 sources 上 FOR SHARE。|
|可选产出关系，EngineeringOutputRelationsOwnerV1.Source → View、ReadSources|cp6_output_relations_v1.heads、versions、controls、records 读并取 SHARE，读政策、资格、控制和各版本。|cp6_output_relations_v1.ready()。展开制造原件、两类 BOM、路线、父修订、投入产出规格、关系与映射证明文档、商品映射和换算。按控制原件复核策略人和资格人，来源检查引用同样走本分支。|

**按调用者执行的函数和模式。** 下面每个调用层都需对应模式 USAGE 和函数 EXECUTE，含 SECURITY INVOKER 的内层函数。用 regclass、regprocedure 或 to_regclass、to_regprocedure 查登记时只需能解析对应名称。登记检查不会因此读取整套工作流业务数据。

- 迭代控制走 cp6_iteration_review_control_v1.effects_ready() → 同模式 ready() → cp6_iteration_review_v1.ready()，另经 cp6_approval_withdraw_v2.ready() 进入审批决定检查。
- 迭代走 cp6_iteration_review_application_v1.ready() → cp6_iteration_review_fact_v1.ready() → cp6_iteration_review_v1.ready()。需求集走 cp6_requirement_set_review_application_v1.ready() → cp6_requirement_set_review_fact_v1.ready() → cp6_requirement_set_review_v1.ready()。文档走 cp6_document_review_application_v1.ready() → cp6_document_review_fact_v1.ready() → cp6_document_review_v1.ready()。三个事实模式的 ready() 还分别调用 cp6_approval_decision_v2.ready()。文档仅查审批结果时，事实与评审模式用于登记检查，不因此要求读取全部任务和事实表。
- 审批决定检查走 cp6_approval_decision_v2.ready() → 同模式 ready_before_recovery() → cp6_approval_tasks_v2.ready() → cp6_approval_start_v2.ready() → 同模式 ready_before_subflows() → cp6_approval_intake_v2.ready() → cp6_approval_binding_v2.ready() → cp6_workflow_authoring_v2.activation_ready() → 同模式 publication_ready() → ready()。还要能解析 cp6_approval_runtime_v2.children。
- 公共模式含 pg_catalog、public、cp6_authentication_v1、cp6_platform_admin_guard_v1、cp6_scope_authorization_v1、cp6_transfer_environment_v1 和九项来源登记的七个模式。按上表叠加实际使用的原件、预算、部门映射、工程、审批及条件来源模式。核 pg_catalog 下 pg_trigger、pg_class、pg_namespace、pg_proc 的读取和常规内置函数，包括 current_setting、format、unnest、to_regclass、to_regprocedure、encode、convert_to、convert_from、to_jsonb、jsonb_build_object、bpcharsend、starts_with，以及上述事务、区间、时钟和聚合函数。

**部署前实跑。** 用按清单配置的最小权限组，从取锁前切换为普通角色，在隔离库将创建、提交、独立批准、分配、停止、确认未发生和查回各跑到终检及提交。样本须含客户货权和带明确技术基线的商品，覆盖原件中实际引用的评审、产出关系等条件分支。再核撤组失权。本轮只列清单，未授权，未把原广授权夹具当作最小权限验证。

### 既有运行观察

既有 MOVE 终检保留原 Stock 写者、登记人的部门映射、库存和流水读权，沿用 [WP10-60](../WP10-60/DELIVERY.md)、[WP10-61](../WP10-61/DELIVERY.md) 和 [WP10-62](../WP10-62/DELIVERY.md) 的过账与名册合同。未增加表、授权或函数。

下表取自 pg1/results/p003.trx 普通角色用例提交前 pg_locks 与 pg_stat_xact_user_functions 记录，原始摘录为 access.txt。CREATE、RECOVER、SUBMIT、STOP 依次为创建、按号读、提交、读后停止。EXECUTE 行是该连接观测到的调用集合，含前序调用和延迟触发器。具体调用及权限以上方逐路径清单为准。隔离夹具对来源使用 MAINTAIN，对公共业务图使用既有 UPDATE，并给测试组广泛读取和函数调用能力，不能把该脚本照搬到生产。

|实测操作|锁或调用|对象|
|---|---|---|
|CREATE|AccessShareLock|`cp6_transfer_local_v1.demand_versions`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`cp6_authentication_v1.identity_admission_revisions`、`cp6_main_owner_v1.operations`、`cp6_scope_authorization_v1.environment`、`cp6_transfer_environment_v1.binding`、`cp6_transfer_environment_v1.tenants`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`cp6_transfer_environment_v1.versions`、`cp6_transfer_request_v1.managed_versions`、`public.Sys_Dept`、`public.Sys_MenuAction`、`public.Sys_Menus`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`public.Sys_RoleAction`、`public.Sys_RoleDataScope`、`public.Sys_RoleFieldPerm`、`public.Sys_RoleMenus`、`public.Sys_Roles`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`public.Sys_Tenants`、`public.Sys_UserRole`、`public.Sys_Users`、`public.T_Location`、`public.T_Stock`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`public.T_Warehouse`、`public.T_WmsRoleScope`|
|CREATE、SUBMIT|AccessShareLock|`cp6_engineering_product_v1.heads`、`cp6_engineering_product_v1.mapping_heads`、`cp6_engineering_product_v1.mapping_versions`、`cp6_engineering_product_v1.versions`、`cp6_inventory_identity_v1.heads`|
|CREATE、SUBMIT|AccessShareLock|`cp6_inventory_identity_v1.versions`、`cp6_physical_site_identity_v1.heads`、`cp6_physical_site_identity_v1.versions`、`cp6_product_identity_v1.heads`、`cp6_product_identity_v1.versions`|
|CREATE、SUBMIT|AccessShareLock|`cp6_transfer_environment_v1.source_namespaces`、`cp6_uom_profile_v1.heads`、`cp6_uom_profile_v1.product_heads`、`cp6_uom_profile_v1.product_versions`、`cp6_uom_profile_v1.versions`|
|CREATE、SUBMIT|AccessShareLock|`public.Space_Site`、`public.T_ProductMaster`|
|CREATE、SUBMIT、STOP|AccessShareLock|`cp6_transfer_local_v1.bindings`|
|CREATE、RECOVER、SUBMIT、STOP|EXECUTE|`cp6_authentication_v1.acquire`、`cp6_authentication_v1.before_change`、`cp6_inventory_identity_v1.ready`、`cp6_physical_site_identity_v1.payload`、`cp6_platform_admin_guard_v1.acquire`|
|CREATE、RECOVER、SUBMIT、STOP|EXECUTE|`cp6_product_identity_v1.payload`、`cp6_scope_authorization_v1.writers_ready`、`cp6_transfer_environment_v1.ready`、`cp6_transfer_environment_v1.source_profiles`、`cp6_transfer_local_v1.binding_guard`|
|CREATE、RECOVER、SUBMIT、STOP|EXECUTE|`cp6_transfer_local_v1.budget_guard`、`cp6_transfer_local_v1.claim_evidence_id`、`cp6_transfer_local_v1.measure`、`cp6_transfer_local_v1.valid_map`、`cp6_transfer_local_v1.valid_ranges`|
|RECOVER、SUBMIT、STOP|EXECUTE|`cp6_controlled_document_v1.availability_complete`、`cp6_location_rule_review_control_v1.command_complete`、`cp6_requirement_impact_v1.complete`|
|CREATE|RowExclusiveLock|`cp6_transfer_local_v1.demand_versions`、`cp6_transfer_local_v1.evidence_ids`|
|CREATE、RECOVER、SUBMIT、STOP|RowExclusiveLock|`cp6_platform_admin_guard_v1.root`|
|CREATE、STOP|RowExclusiveLock|`cp6_transfer_local_v1.bindings`、`cp6_transfer_local_v1.budgets`|
|CREATE、SUBMIT、STOP|RowExclusiveLock|`cp6_main_owner_v1.operations`、`cp6_transfer_request_v1.managed_versions`|
|CREATE|RowShareLock|`cp6_transfer_local_v1.demand_versions`|
|CREATE、RECOVER、SUBMIT、STOP|RowShareLock|`cp6_scope_authorization_v1.fences`|
|CREATE、STOP|RowShareLock|`cp6_transfer_local_v1.budgets`|
|CREATE、SUBMIT、STOP|RowShareLock|`public.Sys_Tenants`|
|CREATE、RECOVER、SUBMIT、STOP|ShareLock|`cp6_transfer_environment_v1.binding`、`cp6_transfer_environment_v1.tenants`、`cp6_transfer_environment_v1.versions`、`public.M_DefectCategory`、`public.M_GenericCode`|
|CREATE、RECOVER、SUBMIT、STOP|ShareLock|`public.M_InspectionTemplate`、`public.T_Location`、`public.T_OutboundRoutingRule`、`public.T_ProductMaster`、`public.T_ProductMaterial`|
|CREATE、RECOVER、SUBMIT、STOP|ShareLock|`public.T_ProductProcess`、`public.T_Warehouse`、`public.T_WmsRoleScope`|
|CREATE、SUBMIT|ShareLock|`cp6_engineering_product_v1.heads`、`cp6_engineering_product_v1.mapping_heads`、`cp6_engineering_product_v1.mapping_versions`、`cp6_engineering_product_v1.versions`、`cp6_inventory_identity_v1.heads`|
|CREATE、SUBMIT|ShareLock|`cp6_inventory_identity_v1.versions`、`cp6_physical_site_identity_v1.heads`、`cp6_physical_site_identity_v1.versions`、`cp6_uom_profile_v1.heads`、`cp6_uom_profile_v1.product_heads`|
|CREATE、SUBMIT|ShareLock|`cp6_uom_profile_v1.product_versions`、`cp6_uom_profile_v1.versions`、`public.Space_Site`|
|RECOVER、STOP|ShareLock|`public.M_Machine`、`public.T_DefectRecord`、`public.T_InboundOrder`、`public.T_InboundOrderDetail`、`public.T_InboundReceipt`|
|RECOVER、STOP|ShareLock|`public.T_InboundReceiptDetail`、`public.T_MachineDowntime`、`public.T_MaterialShortage`、`public.T_MesSequence`、`public.T_OeeDaily`|
|RECOVER、STOP|ShareLock|`public.T_Order`、`public.T_OrderDetail`、`public.T_OrderMaterial`、`public.T_OrderProcess`、`public.T_OrderProcessNote`|
|RECOVER、STOP|ShareLock|`public.T_OutboundOrder`、`public.T_OutboundOrderDetail`、`public.T_ProductionResult`、`public.T_QcInspection`、`public.T_QcInspectionItem`|
|RECOVER、STOP|ShareLock|`public.T_QualityInspection`、`public.T_QualityInspectionItem`、`public.T_ShippingPackage`、`public.T_Stock`、`public.T_StockTake`|
|RECOVER、STOP|ShareLock|`public.T_StockTakeDetail`、`public.T_StockTransaction`、`public.T_WmsSequence`、`public.T_WorkOrder`、`public.T_WorkOrderMaterial`|
|RECOVER、STOP|ShareLock|`public.T_WorkOrderProcess`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.M_Machine`、`public.T_DefectRecord`、`public.T_InboundOrder`、`public.T_InboundOrderDetail`、`public.T_InboundReceipt`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_InboundReceiptDetail`、`public.T_MachineDowntime`、`public.T_MaterialShortage`、`public.T_MesSequence`、`public.T_OeeDaily`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_Order`、`public.T_OrderDetail`、`public.T_OrderMaterial`、`public.T_OrderProcess`、`public.T_OrderProcessNote`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_OutboundOrder`、`public.T_OutboundOrderDetail`、`public.T_ProductionResult`、`public.T_QcInspection`、`public.T_QcInspectionItem`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_QualityInspection`、`public.T_QualityInspectionItem`、`public.T_ShippingPackage`、`public.T_Stock`、`public.T_StockTake`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_StockTakeDetail`、`public.T_StockTransaction`、`public.T_WmsSequence`、`public.T_WorkOrder`、`public.T_WorkOrderMaterial`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_WorkOrderProcess`|

## 原编号与操作员处理

原命令只读查回按当前可见性返回原结果。操作号由调用方保留，不把查不到解释为没有创建。创建槽纯查、原槽永久关闭及页面身份存档归 WP10-63。甲段不签发未登记证明，没有向页面提供主动清除原号的依据。

|答复|首次发送|已有未明发送后的重试|证据，用例省略 WP1010_managed_|
|---|---|---|---|
|原 201 或已登记决定|匹配主体、编号、正文及原快照后结束本命令，当前状态另读|按原号读取或同号同体重放，别名仍指首次结果|concurrent_aliases、http_recovery、stage_preserves|
|登记前校验拒绝|明确未写入时可修稿重新发送|保留此前原号和原体，先核此前结果|coordinates、mixed_units、distinct_demands|
|已登记同号异体、异稿同槽|保留原结果，按原号核实，不能覆盖|原号继续查询，不按冲突正文续办|concurrent_aliases、stage_preserves|
|临时冲突或确证回滚|还原条件后同号同体再试；40001、40P01 由外层整笔重试一次|原号继续查回或同体再试，不把临时冲突登记为终态|distinct_demands、lost_ack、WP1061_WholeRetryLostReplyAndAlias|
|断线或提交回复丢失|保留原号，查询已提交版本|保留原号，仍不换号重执|lost_ack、staged_journal|
|404、跨租户、撤权或零范围|不推断原件存在性，恢复有权身份再查|保留原号，不能凭 404 清号|http_recovery、box_conversion、exact_etags|
|依据变化、过期、摘要或标签不匹配|明确回滚后刷新依据和当前版本再决定|先查原号，已提交则读原快照，不用新正文覆盖|coordinates、lost_ack、exact_etags|
|阶段结果未明|保留阶段编号和份额，可分配其余不交叠段|复核原阶段；未发生由独立人员确认，不能直接释放|unknown_holds、two_roots|

## 先前交付与不覆盖项

历史停工回执和容量探针保留在 52ff389f5c72b488fc4aa09c8b9f122feec6fed7 的本文件，以及 D:/CP6-test-artifacts/WP10-10/exec-20261223T155832Z/。WP10-59 至 62 已进入本轮基线，不补跑当时失败的容量探针。保留首次缺席关闭的 [逐笔核对](../../../../CP6.Core/Services/Wms/Reservations/ReservationUsesV1.cs) 和 [登记路径](../../../../CP6.Core/Services/Wms/Reservations/ReservationUseRegistrationControlV1.cs)，沿用共同名册与签发检查。旧 native、REP 和直接移库没有新 DTO、动作或迁移回填。

隔离签发夹具模拟需求依据、根到库存行的引用、有效期和领退料分类。真实产品路径执行当前角色和范围、环境注册、商品、换算、库存行读取、分人批准、预算、回滚、原件、别名和查回。计时及既有移动回归沿用 WP10-60、WP10-61 的外部专业夹具，在隔离库实际执行对应 Stock 路径。受管请求本身没有过账、现场指令、预留使用或质量使用。没有生产接入验收、全量回归、真实库迁移、Actions、推送、PR 或部署。

## 原验收出口与写者边界

按 [任务定义](../../task-definitions.json#L19884)、[原验收](../../assessments/20261011/catalogs/operations.json#L102264) 和本轮分段逐项划界。表内编号省略 AC-TRANSFER-。[台账分工](../../roadmap.json#L185173) 将 033、083–086、088–089、091–094、099 共 12 条交 [WP10-63](../../task-definitions.json#L25282) 主验，其余 100 条由 WP10-10 保留原责或追踪。跨卡联验与 WP10-11 的在途、分收和差异责任保留。本地请求只写受管版本、原编号日志、来源需求与绑定。阶段分配不证明实物可用，不产生准备、指令、预留使用、移动、容量或质量结果。

|原项|甲段核对与剩余责任|
|---|---|
|001、003、012、020|本地创建、明确三个位置、两根选择、第二根失败、同一请求及根的相交段。库存空白起点、实际位置与原子过账留乙段。|
|002、004–011、013–019|乙段实物双腿、Claim、Use、容量、资格、用途、所有者、质量和串号。WP10-59 至 62 提供基础能力，旧容量探针不作本卡正式联验。|
|021、022、034|甲段已验同槽并发、同号异体、原件按当前读权披露。乙段补实际 POSTED 后撤新写权的 T13/SO01 重放。|
|033|甲段已验原 201 与当前 GET 分开。WP10-63 主验迟到回执不能覆盖页面的较新版本。|
|023、036|甲段已验来源预算键跨请求稳定，重复或超额分配整笔拒绝。乙段补真实执行时同一 Allowance 上限 10、两行 4 和 7 合计超额的整组拒绝。|
|024–028|内容冻结、审批分离、批准人当前权、版本和修订分开，批准不写库存。准备与实际执行的批准终检归乙段。|
|029–032、050|草稿撤回、未执行段停止、未明继续占用。停与真实执行竞争、原准备关闭和已过账处置归乙段。|
|035|未测受管 T06。甲段只验同稿创建重放，未提供受管改稿。乙段补 DRAFT 等值完整改稿返回 NO_CHANGE，业务版本、事件及需求额度保持不变。旧原生改稿不能充作证据。|
|037–046、057–076|保留在途坐标。跨仓、损失、纠错、补链、迟到事实和案例归 WP10-11。|
|047–049、051–056|甲段只证明本地原编号和未明份额。Stock 准备、执行回执、永久拒绝、Use 关闭、后继与真实回包恢复归乙段。|
|077–080|工单、义务、领料和退料只返回 MES_MAT 引用与独立摘要，不登记第二份数量。实物领耗退归 WP08-06。|
|081–082|甲段拒绝非本地签发。IN/OUT 保留各自写者。乙段联验 OUT 暂存不能转抄，在途接收归 WP10-11。|
|083–086、OPS-IF-018|WP10-63 主验具名来源的真实绑定与排他委托、缺前驱、补链只应用一次及同标识异文隔离，续接 CP22、SLOT、REP、原创建槽纯查和永久关闭。|
|087、090|甲段隔离原生 heads、旧按行准备与受管请求。乙段联验技术屏障与阶段竞争及同范围新旧实物写者切换。|
|088–089|WP10-63 主验旧流水只读。成对双腿显示原量，不重做 MOVE。缺腿或来源未知时保留空量及待归属状态。|
|091–093|甲段已验字符串版本、八位小数和撤权隐藏。WP10-63 主验页面收发精度、关闭刷新按原阶段恢复、部分可读与字段限制。|
|094|甲段未测导出。WP10-63 主验 T34 受控导出、下载前再次核权和撤权拒绝，保留原 cut 与未知标签。|
|095|甲段未测实际消费。WP10-10 乙段保留或追踪真实 POSTED 与 Planning 仅 RECEIVED 的独立证据，不能重过账。WP10-63 按其正验联验 T31 页面区分收到和应用，实际应用由消费者证明。|
|096|甲段已分列实测、模拟、静态核对和未测项。静态检查不计业务通过，原验收状态不变。乙段汇齐整卡证据后交独立复核，执行席不自判通过。|
|097|甲段只验两行两根同组成功或回滚。每行只有一个 StockId 和 RootId，同一来源不能重复成行，**一行跨两个根未覆盖**。乙段判断并补齐单行多根分段映射及真实发货，WP10-11 联验只收 A 的 100..102 后对应请求 10..12、来源 1010..1012、在途 8。|
|098|甲段已验阶段同义重排、改配对冲突和非零区间映射。乙段补真实执行的原件绑定。|
|099|甲段已验本地非零需求段和跨请求排他。WP10-63 主验具名来源准确份额及换版不重置余额，WP10-11 联验分收归属。|
|100–104、106|容量及真实指令绑定归乙段。|
|105、112|真实换算引用与固定八位、宽合计、混单位拒绝。库存可执行性归乙段。|
|107–111|甲段核对环境、租户、原始命令及重放。准备回执、知识头、在途 CAS 与缺口恢复留乙段和 WP10-11。|

任务定义中直接后继共 18 条，逐边保留。以下仅说明采用范围，不宣称后继已接通。

|直接后继|续验范围|
|---|---|
|WP06-11|CP22 实际转单与关闭证明|
|WP07-12|委外发料预算与移交|
|WP10-06|库位停用、恢复和退役|
|WP10-11|跨仓在途、差异与全路径恢复|
|WP10-12|移动作业采用与恢复|
|WP10-18|成员树与整树移动|
|WP10-29|库位优化派发、停止和结果采用|
|WP10-31|补货执行、取消和完整阶段恢复|
|WP10-36|版模保管与实物使用|
|WP10-41|样品移动与借还|
|WP10-63|CP22、SLOT、REP、原创建槽纯查及永久关闭、本地页面、旧双腿和缺腿只读、T34 导出及下载撤权|
|WP13-15|运营建议实际执行回执|
|WP14-04|采购来料与供给更新|
|WP14-05|制造与领料|
|WP14-06|财务原义务与纠正|
|WP14-07|工程许可与实际采用|
|WP14-08|跨域撤权、未知与迟到|
|WP14-09|旧写者兼容与迁移回退|

## 乙段交接

- 甲段尚无完成入口。[关闭处理](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedStages.cs) 调用 Release 整笔释放绑定，[Occupied](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedStoreV1.cs) 跳过 CLOSED。乙段启用完成量前必须只释放未执行部分，未明继续占用，已关闭请求的已完成段仍须计入并按真实库存结果核根段。以完成 20、停止余 10、再申请原段验证已完成份额不可复用。
- 当前本地需求以版本 1、预期前版 0 登记。乙段接通同来源换版时，按原预算身份及实际前版推进，核已消费、未明和原绑定释放后的余额，防止重置或新版永久冲突。与 WP10-63 的具名来源换版联验。本轮只交接这两项，未改关闭、占用或预算代码。

## 验收定位

[受管请求用例](../../../../CP6.Tests/Erp/TransferManagedRequestPostgreSqlTests.cs) 的前缀为 WP1010_managed_。HTTP 通过实际主机和当前主体访问。SQL 只在隔离 PostgreSQL 18 中执行。表内为原件目录和相应方法的唯一前缀。

|验收|用例与观察|原件|
|---|---|---|
|30 分 20 与 10，未明不复制|unknown_holds 核原需求 80 至 100、根 50 至 70，阻重复 20、允许剩余 10，独立确认后重新分配。two_roots 核第二根超额整笔拒绝、两根一起未明及停止待定。|pg1/results/p003.trx|
|同槽与恢复|concurrent_aliases 两连接、三别名，重放原响应与当前 GET 分开。lost_ack 注入 40001 再丢 COMMIT 确认，按号恢复。http_recovery 对比不可读、缺失与跨租户响应字节，核 Idempotency-Key、强标签与 no-store。|pg1/results/p003.trx|
|三坐标、MAT 及精度|coordinates 逐处改批次、单位、根、站点、仓库和库位，核四类领退料只读及缺签发方。box_conversion 核 2 BOX 到 24 EA 和零范围。stage_preserves 合计 18 万亿，同义重排与改配对冲突。mixed_units 核混单位写前拒绝与第二份预算冲突回滚。|pg1/results/p003.trx|
|迁移与旧入口|versions_are_separate 在装完迁移后执行原生创建。forward_only 逐表逐行比摘要、原 ACL 直接交集、登录撤组与入口到提交。旧表与函数清点见 schema-review.txt，同步了 Core 触发器和迁移号。|pg1/results/p003.trx、pg1/results/p002.trx|
|原件四态、撤权、同根|staged_journal 在保存点内、回滚到保存点、释放保存点但外层未提交、外层回滚分别核对原件读门与第二连接。exact_etags 核对象错标、撤销批准权和日志后撤权。distinct_demands 核 51 行拒绝、不同需求相交根、未知、独立确认和同号重试。|target1/results/p002.trx|
|终检与原移动|TransferRosterCostPostgreSqlTests 三档及最后一次继承撤销。ReservationUseGroupsPostgreSqlTests 和质量移动用例验单组保护、保存点、首次缺席、末次授权及提交确认。|red、pg1、rsvquality、move、target1 及复验原件|

### 甲段返工第一轮

增量证据根下的 red/results/p001.trx 记录修复前 5 项。单撤批准人的请求查询、库存查询或库存行范围时，分配仍能成功。合法大写单位创建报 TRANSFER_COORDINATE_MISMATCH。以上 4 项失败。原先在写日志时撤权的 1 项已被公共检查拦截，随后把注入点移到日志写入后、按批准人身份复读库存权限时，并断言确实命中。

green-build.log 记录十项目 Release 构建，0 错误、318 警告。green-pdb.json 核对 5 份变更源码。green/partitions.json、green/results/p001.trx 和 green-results.txt 记录下列 10 项全部通过，无跳过。与下方首轮历史结果分开计数。

|用例前缀|增量观察|
|---|---|
|approver_read_access，4 项|批准人与分配人分属两角色。三种分配前撤权和提交前收窄批准人库存范围均返回 404，修订不变、无新阶段、无成功日志。权限恢复后原号重试并查回。|
|unit_id_value，1 项|三处大写单位创建、原号和同稿别名重放均返回原快照。签发方改用大写后仍可提交。更换单位、版本、去连字符或带空白均拒绝。|
|concurrent_demands，1 项|两个不同数据库会话、两个已批准需求同时申请同一根的 [50,70)，只产生一个阶段。另一方收到范围冲突，没有成功原件。|
|exact_etags、coordinates、concurrent_aliases、unknown_holds，4 项|复验强标签与批准动作、三坐标、同稿别名、未明份额保留及确认释放。|

### 甲段首次交付的复用依据与失败保留

- 仅运行十项目 Release /m:2 和定向组，逐次使用 heavy-guard，测试经 run-cp6-tests.py --no-build --jobs 1 --timeout-seconds 900，端口 55952–55960。steps.log、disk.log 和各组的 partitions.json、summary.json、results/*.trx 保存执行顺序、选项、计数与逐例结果。
- red 四项按预期失败。初次实现构建的 Json 同名冲突已用 Store.Json 解决。green 的两个权限目录组 9 项通过。其余 18 项在迁移阶段因角色物理表名错误失败，改用 Sys_RoleAction 后才计数据库结果。
- pg1 三档及两项身份目录通过，受管请求 11 项通过、2 项未通过。原作用域终检变更已按不可读隐藏，保存点探针改在外层仍持锁时按两连接直接查询原件，外层结束后再查公开入口。target1 的三项受管请求均通过。原有成功项按未变更路径复用，没有把失败批次整体计作通过。
- rsvquality 质量移动 3 项、预留回归 17 项通过。move 中普通角色及跨站点 4 项通过，另三项遇单占用夹具重复添加同一原件。对完全相同的夹具实例只建一个字典项，不接受两个不同对象的重复 Claim。target1 的末次撤权探针已经验证回滚，错误期待内部码；改按 StockMovementService.MoveAdmission.cs 第 19 行的实际 404 隐藏合同核对。
- recheck/p001 只复验 3 项单占用夹具和 1 项最后继承撤权，4 项均通过。按最后适用结果去重，**56 项通过、0 失败、0 跳过**。其中权限目录 9、身份目录 2、受管请求 14、三档与最后继承撤权 4、预留 17、质量移动 3、带占用移动 7。verified.json、verified-counts.txt 逐项关联实测，核对了发现、执行、跳过、摘要和重复项。
- 最后 fixture1-build 十项目 Release 为 0 错误、241 警告。fixture1-pdb.json 核对 18 份变更 C# 源码与 PDB。相对 scope1 只改两个测试夹具，未改变产品。相对 migration1，scope1 的产品差异仅为受管入口对作用域撤回的隐藏处理，复验了该路径。权限路由目录和无关用例沿用先前实测。使用的 55952–55960 已无监听。
- 本轮执行中 origin/main 已前进到 c4f0c253019638ee31037ff2994c4d5cf9d78bcf。按派工不自行合入 WP04-42，保留主控后续接合。重叠文件为 IdentityDirectoryCoreCatalogV1.json 和 OperationsOwnerV1.cs，接合时保留两方终检及迁移顺序，复验合并后的身份目录与相关回归。本报告不证明新主线已采用。
- 甲段后续按 JOIN-A 接合 Main `c4f0c253019638ee31037ff2994c4d5cf9d78bcf`（#1572），在提交前保留客户资格续证与调拨两项终检，Core 身份目录按原生成器核对，调拨迁移紧随续证迁移，定向验证证据见 `D:/CP6-test-artifacts/WP10-10/join-20261229T003502Z/`。

## 乙二甲 · WP10-10b2a 原申请、撤稿与未来编号

本轮从 `7fef5a7130153ffc18a362c5984024ed4d27ffde` 开始。上文的甲、乙一及返工记录按原提交保留。本段只提交独立复核，不结整卡，不开下游。原件根为 `D:/CP6-test-artifacts/WP10-10/b2a-20270101T153059Z`。所有数据库执行限本机一次性 PostgreSQL 18。

### 申请人与仓管的操作

- T04 仍按原草稿、原主体查首份 201。现状另读。改稿或撤稿不覆盖首份原文和已登记别名。
- T06 在现有 `POST /api/wms/transfer/v1/requests/{id}/decisions/EDIT` 发送完整 [TransferManagedEditV1](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedContractV1.cs#L23)。给出 OperationId、ExpectedVersion、ExpectedRevision、Etag、ContentDigest、DepartmentId（无部门也要显式传 null）、全部 Lines、Reason。Idempotency-Key 与操作号按 D 形 UUID 的值相同，If-Match 仅一份，等于正文强标签。服务按目标、修订、原摘要及内容版复核。只有 DRAFT 且无提交、批准及阶段可改。输入按原行键排序、坐标单位按有效 D 形 UUID 规范化，行数仍限 1–50，精度、权属、用途、三坐标、签发与时窗沿原路径。
- 等值结果 Outcome 为 NO_CHANGE。原业务状态、作者、版本、修订、时点、事件、预算和绑定均不动，只追加命令。实改结果为 CHANGED，保持创建人及原行键对应的行号，另记 AuthorId，内容版及修订各进一，重新封存摘要与强标签。批准、拒绝及后续核原批准人均排除最新改稿人。无实改的旧记录省略新增空字段，旧合同不扩展输入。
- T36 在原决定入口用 WITHDRAW，沿用原决定正文，StageId 为 null，Lines 为空。DRAFT 或 SUBMITTED 且从无阶段、无批准记录才可关闭。按旧申请、原行、绑定原文及活动状态整组释放，不凭现场未发生假设创建库存回执。已批准或有阶段使用原 T18。未明、已准备、已执行的处置仍沿乙一边界。
- 原键恢复仍先核当前可见范围、原主体、环境、历史行和字段。等值原件由主日志中准确的操作号、结果字节、动作、顶层事务及相应业务修订原文共同证明。未查到时保留原号和原文，不换号。确证中止按原键整笔重试一次，COMMIT 未明换连接查原号。失去新写权只可按现有读权恢复。旧修订或标签冲突先取现状，更改正文使用新号。

### 角色、锁和内层依赖

下表与本报告原“七个入口的普通角色清单”“公共路径”“商品来源及条件分支”和乙一库存历史、触发器清单合用。各模式需 USAGE，读取需 SELECT，执行函数需 EXECUTE，显式表锁按原 MAINTAIN 或对应表权限，行锁还需 UPDATE。读为 ACCESS SHARE，写为 ROW EXCLUSIVE，未变动的授权不从继承权限另行直授。隔离组按原夹具的较宽读权验证，未证明生产最小授权。

|入口及动作|事务内顺序、效果和额外权限|
|---|---|
|T04 add、T06 edit|TransferRequest/query 的 RC 写根，认证 acquire 两层、公共业务图 SHARE ROW EXCLUSIVE 和主数据 SHARE，Scope 的 WF_AUTH 行锁与租约、环境三表 SHARE、租户命令咨询锁。仅 T04 另取主体草稿锁。查 cp6_main_owner_v1.operations，复用首签占号检查。T06 先读 cp6_transfer_request_v1.managed_versions 并核历史可读，比较原版，再核部门、商品、站点、单位、签发和库存出生。按新旧键并集一次调用 TransferDemandBudgetV1.Open，去重并按 ordinal 取 pg_advisory_xact_lock。旧绑定逐份核对。|
|等值和实改分支|等值读 cp6_transfer_local_v1 的 bindings、budgets、demand_versions，只 INSERT operations，审计记录 pg_current_xact_id()。实改和新建先按签发版本、PreviousVersion、稳定 BudgetKey 与原身份 RegisterLocal，核所有 ACTIVE 段，再在相同事务释放旧绑定并绑定全组。budgets FOR UPDATE、INSERT/UPDATE，demand_versions INSERT，bindings INSERT/UPDATE，claim_evidence_id 写 evidence_ids，budget_guard 核旧版与覆盖，binding_guard 锁头、核有效范围、映射和交叠。未通过整笔回滚。实改 INSERT managed_versions 和 operations，沿原认证门、外键和日志延迟触发器。最后复核当前权限、登记及签发，外层一次提交。|
|T36 withdraw、T18 收尾|同写根和命令锁，核现有可见性、动作、阶段、强标签、摘要。收窄份额不取新商品签发锁。预算键全序后核原绑定并 Release，UPDATE budgets、bindings，追加修订和日志。部分已耗在同锁内读取现版 OPEN 需求和准确旧完成段再 Bind，保留旧执行原文。未明保持原保护。|
|原号查询和写路回放|GET 走 TransferRequest/query 读根和库存 query，公共图 SHARE，Scope、环境及现权重核，不取命令或预算锁。写路回放保留写门和原命令锁。按租户、合同、主体读 operations，核 managed_versions 和 pg_current_xact_id_if_assigned()。NO_CHANGE 另核日志 writerXid 排除保存点自写。|
|未来号查询及首签|ISSUE 沿乙一 Stock/query 写根及 managed-issue，入号及候选两号按 Guid 排序取同租户 TF/command 事务咨询锁。其他写入取入号。等锁后独立语句按日志首签查准备号与执行号，跨环境占号，无额外行锁、表或函数。PREPARE、EXECUTE、库存及预留参加者沿用乙一原序。|

### 原验收与下一段

|原项|本地核验及未关闭部分|
|---|---|
|035|完整改稿按规范排序及单位 UUID 等值，NO_CHANGE 不动业务证据。实改核第二行失败、旧 CAS、跨对象标签、独立批准与提交未明查回。|
|023|两个连接同一授权各要 30，只能一份草稿成功。同申请、同旧修订、同来源第二版并发改为 20 或 10，只能一方获新修订。|
|036|本段只验草稿同源 4 和 7 对 10 的整笔拒绝。受管草稿同一来源不能重复成行。正式阶段共用 Allowance 的两行超限按乙一原证据单列。|
|099|本地 1000..1016 映射到请求 0..16，换版不重置余额。旧版未明 20 和其余保护 10 不可挤掉。先跳版后补链、旧前版、同版异文、缩小覆盖、同版同文和身份替换分开核验。具名来源及分收 1010..1012 留 WP10-63、WP10-11。|
|029、030、034、107–112 中的本地部分|DRAFT、SUBMITTED 撤稿，原创建/别名、占号、现权恢复和旧版保护。停止与执行竞争、原准备关闭、永久拒绝和后继、换人、技术屏障和写者切换均未做。|

[原定义](../../task-definitions.json#L20079)和本报告第 443–496 行的责任表继续适用。一行跨两根的映射与实际发货、停止及关闭全矩阵仍由 WP10-10 余段承接。直接依赖边复核共 18 条，新增 WP10-63 与原 17 条均保留。按 task-definitions.json 行号逐边为 WP06-11/13838、WP07-12/15075、WP10-06/19766、WP10-11/20250、WP10-12/20369、WP10-18/20831、WP10-29/21896、WP10-31/22055、WP10-36/22470、WP10-41/22892、WP10-63/25468、WP13-15/35187、WP14-04/35860、WP14-05/36073、WP14-06/36290、WP14-07/36585、WP14-08/36958、WP14-09/37404。WP10-63 的适配、创建槽纯查与永久关闭、旧流水、页面和 T34，WP10-11 的在途、发收、召回、损失、纠错与知识头均未实施。

基线中 [WP07-07](../WP07-07/DELIVERY.md) 和 [WP10-64](../WP10-64/DELIVERY.md) 已完成。保留收件与应用区分、重评失效或缺证及有效段核对。WP10-65 仍为 PLANNED，普通移动部分作废后的逐叶证明和联合预锁不能提前计入。[WP10-66](../WP10-66/DELIVERY.md) 已采用甲段的预留按根识别和候选切分，整卡仍为 PLANNED。未改检验、采购、库存或预留写者。检验撤回审批待决仍暂停新用，按原证明恢复，保留全部历史行读门。只有已应用的合格段通过普通使用门后才不单受采购商业截止日限制，政策与资格仍须有效。

### 占号计划及取舍

在隔离库用 20270125100000 旧目标建样。6 万条定形日志混入同租户同 Owner 的普通记录、首签、没有 Move 的别名、其他租户及其他环境占号，另有真实建稿等原件。拦截 [ReservedBy](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedStoreV1.cs#L42) 实际送出的 EF 投影、参数和数组，用相同语句 PREPARE 后取 EXPLAIN (ANALYZE, BUFFERS)。每种情形都调用实际查询核结果，单独比较同一库迁移前后每条日志的 SHA256、两表 ACL 及建稿原件。未关闭顺序扫描。原始 SQL 及 28 份计划见 single/results/p001.trx:10–587，提取见 single-metrics.json。

- red2 复现旧查询默认计划扫整表、通用计划按原主键读租户历史。plan 用租户、Owner、合同前导和 OR，默认计划未命中只读 6 块，但通用计划仍过滤 4,999 行。indexes 尝试单语句 UNION ALL，两个索引均出现却各自扫描另一编号，通用计划未命中共访问 8,204 块，两支各过滤 4,999 行。该次弱断言通过不作为性能合格证据，后补断言核两个 Index Cond 和零逐行过滤。natural 将编号前置仍有 4,999 行被过滤。
- 定稿保留原 OR、ANY(text[])、参数化 tenant_id / owner / contract、LIMIT 1 和固定的 managed-issue 部分谓词。仅在两条编号文本表达式上各建一个非唯一 B-tree，不把三个公共列放进索引。这样通用计划也要按编号定位，再核原租户、Owner 和合同。不按环境缩小查找，不改日志或 ACL，不强转路径，不建占号表。两种计划均 BitmapOr。跨租户同号只取候选再过滤，其他环境同号保持占用。
- 下表按迁移前 → 后给出单次观察，时间单位为毫秒。过滤为 Rows Removed by Filter，块为顶层 shared hit，并非磁盘物理读。取锁包含无争用咨询锁语句往返，锁内查询含客户端拦截和断言。实际索引条件与数据库耗时取 PREPARE 的 EXPLAIN，客户端计时不等于整笔持锁时长，也不作为生产时延保证。

|计划|样本|过滤行|缓冲块|取锁|锁内查询|数据库执行|
|---|---|---:|---:|---:|---:|---:|
|默认|准备号|15 → 0|4 → 5|0.527 → 0.416|6.871 → 5.321|0.046 → 0.034|
|默认|执行号|15 → 0|4 → 5|0.476 → 0.423|5.951 → 5.792|0.037 → 0.031|
|默认|两号|15 → 0|4 → 5|0.448 → 0.424|4.471 → 6.311|0.027 → 0.030|
|默认|未命中|60,014 → 0|2,314 → 4|0.385 → 0.425|20.320 → 5.736|10.930 → 0.030|
|默认|无 Move 别名|60,014 → 0|2,314 → 4|0.405 → 0.431|20.072 → 6.505|10.631 → 0.030|
|默认|其他租户|60,014 → 1|2,314 → 5|0.424 → 0.427|20.688 → 7.612|10.744 → 0.032|
|默认|其他环境|18 → 0|4 → 5|0.436 → 0.395|4.033 → 5.201|0.022 → 0.031|
|通用|准备号|2 → 0|815 → 5|0.424 → 0.402|9.152 → 5.074|2.709 → 0.038|
|通用|执行号|2 → 0|815 → 5|0.459 → 0.470|9.158 → 10.595|2.899 → 0.032|
|通用|两号|2 → 0|815 → 5|0.535 → 0.396|9.133 → 5.779|2.887 → 0.041|
|通用|未命中|60,000 → 0|3,125 → 4|0.388 → 0.407|22.885 → 5.426|13.220 → 0.035|
|通用|无 Move 别名|60,000 → 0|3,125 → 4|0.390 → 0.414|22.020 → 5.995|13.089 → 0.037|
|通用|其他租户|60,000 → 1|3,125 → 5|0.399 → 0.389|21.680 → 4.972|12.768 → 0.033|
|通用|其他环境|4 → 0|815 → 5|0.412 → 0.416|9.386 → 5.834|2.897 → 0.040|

### 执行记录及复用

所有步骤经 heavy-guard。本席端口 55952–55999 内的隔离 PostgreSQL 18，原夹具 pg_ctl -w start。十项目 Release /m:2、--no-restore。定向测试 --no-build、--jobs 1，每组最多 4 个展开用例。下表按最后适用的用例去重，逐份核对运行摘要、TRX 和 SHA256。旧失败、未启动和部分成功分列，未把失败组整体计为通过。

|原件组|实测和采用|
|---|---|
|red、red2|旧程序拒绝 WITHDRAW，无 EditManagedAsync，跳版误报同版冲突。首次占号样本的非 JSON 字节被既有日志触发器拒绝，修正样本后 red2-build 重编 1 次，red2 复现旧计划。red2 的封闭合同用作基线。|
|draft、plan|draft 4 项通过，plan 采用 023、036 两项通过。计划失败和旧合同对照另列。两组与定稿的服务、预算、占号 SQL 和草稿用例输入一致，改动的索引物理布局、控制器及额外探针分别补验。|
|indexes|采用预算换主体及单位、旧合同重放、受管 HTTP 共 3 项。旧原生和受管创建在同一额外字段请求上均为 400，除动态 traceId 外，序列化响应摘要与 red2 逐一相同。HTTP 实测新旧正文错投、单一强标签、回放、撤回和 404 字节。该中间版本的分支查询性能不采用。|
|route-red、routes、routes2|独立 PUT 未登记被反射门拒绝，撤去该路由，改用原决定模板和 MVC 封闭正文。routes 因 55958 不可用在预检结束，未执行用例。改用本席其他登记端口，routes2 两项通过，公共登记未改。|
|numbers|3 项通过。两连接用 pg_blocking_pids 确认相互等待的方向，分配和签发别名先占号时拒绝同号候选，首签先占号时拒绝上报，停止后不可重用。正式 MOVE 丢确认后查回，旧版已耗 20 仍受保护，第二版新增 10 可用，关单后仅原尾段 10 可再申请。与定稿仅迁移索引列不同，最终布局另验。|
|single、catalog|最终占号计划 1 项和 Core 身份目录 2 项通过。单独核对迁移序列及依赖定义，保留历史日志和权限。|
|access|4 项通过。实测 40001、提交回包丢失、保存点与跨连接可见性、并发创建和原 201、普通组读写和撤组失权。改稿 40P01 及第二行回滚见 draft。|
|allowance|正式阶段共用 Allowance 上限 10、两根 4 加 7 的 OVER 单例通过。核实超额不产生任何部分过账。|

普通组实跑在 access/results/p001.trx:223–651，按路径提取到 roles.json。等值 122 条、等值回读 86 条、实改 128 条、撤稿 93 条关系锁及函数观测。等值只有认证根和主日志的写锁，回读仅认证根，实改还写预算、绑定、证据编号和业务修订，撤稿不写新证据编号。函数统计中可能含同连接先前调用，实际直接和内层依赖以入口代码、触发器及上表路径为准。实改样本同来源版本内换量，换来源版本还需 demand_versions 的 INSERT 和 budgets.current_version 的 UPDATE。未向生产角色授权。

本轮采用 22 个不同用例，0 失败、0 跳过。最终 single-build 增量构建 0 错误，有既有 NU1510 警告 1 项。13 份变更 C# 与 PDB 匹配，含身份目录的 14 份输入见 single-input.txt、single-pdb.json。较早的 red-build、red2-build、green-build、candidate-build、number-build 仅对应各自输入。除 red2 的夹具修正，其余重编均有产品差异。实测仅在隔离夹具模拟业务规则、现场签发、专业来源与收件，权限、预算、库存、预留、容量、日志和恢复使用产品路径。

甲段与乙一返工的其他同输入证据按上文 215–229、503–538 行复用。质量撤回、商业截止、全历史可读和 MAT 分流沿原专项记录，不计本轮新增通过。未执行全量、真实库、生产签发、发布、部署或远端 Actions。执行期间本地已保存的 origin/main 前进到 `c9af998fe201cd87b4e552b70a0cca035cc8779d`，仅新增 WP07-10a 的采购退货服务、测试和报告，与本卡无重叠。未联网或接合，主控在采用前按最新目标复核。
