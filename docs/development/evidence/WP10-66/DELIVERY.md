# WP10-66 预留、分配和单根拣货交付核对

Main 甲段初版由 DEV-4 在 `codex/wp10-66a` 交付。DEV-3 在 `codex/wp10-66b` 从已接合主线的 `081784c7216af16444ab67e0cfefb8b399984337` 执行 R1。DEV-2 在 `codex/wp10-66c` 从 `e8988432c17d3222242cb2346e53e07c15e7ddf1` 执行 R2。DEV-3 在 `codex/wp10-66d` 从 `bdc90a73a8fcd7c56fd9b0f3089ddafb0ee1d051` 执行 R3。DEV-4 在 `codex/wp10-66e` 从 `c3ce3e28a166f15668cc80aefa3f9338d3f293cb` 执行 R4，前一位执行者中断后由 Claude 代理接手。DEV-4 在 `codex/wp10-66f` 从 `1bde940d0dbae379bb43780240dd2ba2672cbf26` 执行 R5。文中 R1 至 R3 各段的测试行号属于各自提交，R4 段和代码依据的行号属于 R4 提交。范围见 [WP10-66 定义](../../task-definitions.json)。无迁移、无新授权动作、无新 HTTP 路由，未改页面。

## 两个变更

1. 读取更正范围时，使用采购原件中的库存有效段和排除段，避免把件数边界反投影成整箱。检验签发和实际使用仍按检验坐标核准。原 120 件部分作废 5 件后，整批处于重开待核状态，不能按 115 件直接放行。同库存行另一根的 48 件仍可用。旧切点读回保持原摘要。见独立提交 `48bfb01ee4d923bb6b5b5006fc3c1d4a0909acd1`。
2. 正式预留从完整池的已提交实物段识别采购待检根，使用同请求 StockIqcUseV1。历史位置保留在池向量，已用完或已移离该行的根不因历史记录取得采购锁。原需求签发者负责订单、份额、Grant、路由和技术等依据，质量由实际 IQC 和库存应用决定。采购段的四类专业限制必须逐一匹配用途、问题、切点、原件及披露权。旧来源仍用原预留依据。候选按占用、接受段、排除段和限制端点拆分。分配仅认本 Claim 独占的 RESERVED 段，继续检查其他限制。后备仓、部分满足、人工选段和原有位置核对不能覆盖缺证。自动选货若涉及采购且跨根，按原路由先后在允许的仓库和批号组内寻找首个足量根。找不到足量根时，在原分组内按原次序只用非采购库存凑齐。仍不够且允许部分满足时，先尝试达到最低量的单根，再尝试同组旧库存组合。只有确实需要跨采购根时才以跨批为由拒绝准备。人工选段不自动改选。库存控制再次核对实际正向变化。

## 执行路径和事务

- 实时可用量、报表和预留详情读取在库存原生 Serializable 快照上核实披露、历史池、已提交采购及任务链、审批窗口和当前应用。预留详情仍按真实 Claim 列余额。无来源时不推断可用量。既有未采用质量参加者的其他库存读入口保持原约束。
- 计划和准备在原生 RC 事务中先按需求和完整池定位。Scope、历史池、PO、适用 RFQ 或直接包、PR、到货、收货之后，预收现存采购根的原收货地址，再按序持有 IN 来源与请求。核原过账、相关更正、工程与专业依据，最后按 36 目录、40 政策、41 Part 分批取锁。每次计划、准备均独立核当前证据，不写 Claim 或使用。不能证明的根按段排除，整池账实、授权或共享锁异常仍整笔拒绝。仅选中根的有效窗参与最后一次授权等待后的检查。
- CREATE 在请求权限、准备原件和业务摘要通过后，首次预锁就合并原收货和动作。仍核原键、预算、已提交池版本和确定拒绝条件。BACK 和 ALLOCATE 同样合并地址，再核原 Claim、位置、保护屏障、原创建用途和允许正向变化。终检重算同一冻结计划，按库存实际结果和原命令反查使用。使用记录、IQC 索引、控制变化、余额、执行、命令及出站随外层一次提交，40001、40P01 只在确认中止后整笔重进。
- 原号查询、已有别名回放、纯逻辑承诺、未背书余额和独立释放不签发普通使用。释放仍须原决定、真实名册、使用围栏、处置和 NoFurtherUse 证明。先前已提交的使用不随重开撤销。已验收入库且未经更正的货沿用普通移动的商业期限规则，核商业起日，商业截止日不再限制预留和分配。检验政策、重检有效窗和专业依据仍需有效。
- 代码依据为 ReservationOwnerV1.cs:24–55、164–191、271–423，ReservationRejectionV1.cs:39–99，ReservationPurchaseQualityV1.cs:9–102、ReservationPlannerV1.cs:71–139、144–310，InboundReceiptProtocolV1.PurchaseAdmission.cs:9–35，StockIqcOrdinaryAdmissionV1.cs:16–440，StockMovementService.SourceControl.cs:39–185，StockIqcResultSourceV1.cs:48–160。库存公共锁登记沿用 StockProfileExecutorV1.Posting.cs:98–167 和 OwnerAdmissionLocksV1，保存点失锁后须按原协议重取。

## 授权、模式和锁

以下按路径叠加。直接访问的表需要所在模式 USAGE 及相应对象权限，函数逐层需要 EXECUTE。调用者权限函数按实际访问逐表授权，定义者权限函数由定义者持有内部权限。行锁需要 SELECT 和相应 UPDATE 权限。SHARE 表锁还需 MAINTAIN 或等价管理权限，SHARE ROW EXCLUSIVE 需 UPDATE 等写权限。仅有 SELECT 或仅有 INSERT 不能替代这些表锁权限。

|路径|需要的权限及锁|
|---|---|
|所有请求进入宿主|Program.cs 的 PrivacyRestoreAdmissionMiddlewareV1 先核恢复状态。普通库需 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。Program.cs:3910，PrivacyRestoreAdmissionMiddlewareV1.cs:8–26。带恢复标记才读候选 cp6_privacy_disposition_v1.restore_admission，核数据库标识，并由恢复专用身份在源库取认证锁，核 cp6_scope_authorization_v1.environment、恢复版本和 cp6_privacy_disposition_v1.restore_outcomes。失败返回 503、no-store。这些条件权限不给普通库存角色。预留属于 WMS，未经过 Space 写接口的强制审计。|
|认证、会话、动作和范围|按登录和会话类型读 cp6_authentication_v1 的 identity_admission_revisions、access_sessions、session_evidence、interactions，public.Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens、Sys_BrowserSessions（网页会话族）、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_RoleMenus、Sys_Menus、Sys_MenuAction、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope。涉及部门范围时读 cp6_operations_owner_v1.department_mappings。cp6_authentication_v1.acquire() 内调 cp6_platform_admin_guard_v1.acquire()，需要 cp6_platform_admin_guard_v1 的 USAGE，锁 root 需 SELECT、UPDATE(revision)。按当前主体核 wms-stock/query、rsv-read、数据范围和价格字段，最后等待后复核。|
|预留读和原号查回|OutboundRoutingController.Reservations.cs 的 ReadReservation、OriginalReservationCommand、LookupOperation 等进入 ReservationOwnerV1。命令查回另需 rsv-operation-read，先核主体、来源、成员及真实库存原件。读 cp6_reservation_v1.entries、commands、demand_map 和 cp6_scope_authorization_v1.environment。原结果查回不重新签发质量资格。|
|预留写|RegisterRequest、CreateAction、CreatePlan、PrepareAction、CommitAction 依次按 rsv-register、rsv-plan、rsv-prepare、rsv-commit 或 rsv-allocate 及实际动作授权。OperationsOwnerV1.LockGraph 先按 GraphTableNames(db,Stock,true) 的业务表集合取 SHARE ROW EXCLUSIVE，再按主数据集合取 SHARE。读入口两组均为 SHARE。写入前锁 cp6_reservation_v1.entries、commands、demand_map、outbox 四表 SHARE ROW EXCLUSIVE，追加按路径需 INSERT，authority_gate 触发认证锁。登记、逻辑创建和安全释放不凭空增加新的实物使用。|
|完整池、历史位置、候选、控制和原件|读 public.T_Stock、T_StockTransaction、T_Warehouse、T_Location、T_WmsRoleScope，cp6_stock_return_v1.movement_sequences，cp6_stock_posting_v1 的 root_identities、root_legs、legs、pool_writes、executions、results、action_results、control_ranges、claim_spends、line_effects、command_keys、aliases、outbox。结合 pg_visible_in_snapshot、pg_current_snapshot、pg_current_xact_id_if_assigned 排除暂存量，核完整向量、Grant、需求和 Claim 版本。|
|采购根与质量决定|核 pur-po 的 query、source.read、commercial.read 和相应字段，pur-gr/query、wms-inbound-receipt/query、wms-qc-inspection/query，核任务、专业证据及历史池披露。采购订单、适用 RFQ 或直接包、PR、到货和收货按规范顺序。读取 cp6_scope_authorization_v1.environment，fences 的行锁需 SELECT 和 UPDATE。cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers、rates、tax_uses，cp6_pur_gr_v1 的 arrivals、receipts、facts、slices。committed_facts 内读 facts，committed_tuple 核提交。hold_arrival、hold_receipt 在定义者下锁相应行。|
|库存预锁及 IN|public.T_Stock 用 SHARE ROW EXCLUSIVE。cp6_stock_posting_v1 的 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 用 ROW EXCLUSIVE，取锁需对应写权。读 pg_catalog 的 pg_locks、pg_database、pg_trigger、pg_proc、pg_class、pg_index、pg_attribute、pg_namespace，核绑定和锁登记。cp6_inbound_receipt_v1 的 requests、facts、source_roots、source_ranges，hold_source、hold_request 锁来源和请求，已登记的根不靠补写通过。|
|检验、政策及使用|cp6_wms_iqc_v1 的 tasks、observation_events、dispositions、reassessments、deliveries、effect_uses，cp6_main_owner_v1.operations，cp6_quality_policy_v1 的 family_cuts、task_contexts、effect_uses。按工程、专业、目录 36、政策 40、Part 41 的顺序。写前、提交前核当前证据和实际效果。按分支追加 task_contexts、两个 effect_uses、库存动作、控制段、执行、命令、别名和出站，库存变动另需 public.T_Stock 更新、T_WmsSequence 插入或更新、T_StockTransaction 和 movement_sequences 插入。无独立提交。|
|库存实时量和报表切点|StockOperationsService.AvailabilityAsync、CaptureSourceCutAsync、ReadSourceCutAsync、ExportSourceCutAsync 沿用 Serializable 读门，捕获另需 cp6_stock_posting_v1.source_cuts 的 INSERT，旧切点只复核披露、读取原量。采购、工程、主数据、目录和触发器内层的逐表清单沿用 [WP10-64 的入口和权限核对](../WP10-64/DELIVERY.md#入口权限与锁序)，未增加数据库对象。|

采购及条件权限还包括以下路径，均沿用现行接口。范围 2–4 的部门路径还需 cp6_order_owner_v1.department_mappings、cp6_rma_formal_v1.inbound_receipt_sources 和 public 的 Sys_Dept、T_Order、T_OutboundOrder、T_OutboundOrderDetail。已过账入库读取 T_InboundReceipt、T_InboundReceiptDetail、T_InboundOrder、T_WorkOrder。有容量原件时读 cp6_capacity_v1.operations。PR 函数 pr_hold_receipt_head、pr_receipt_site_for、pr_hold_receipt_grant、pr_access_for 按定义者权限核 committed_tuple 并对 pr_heads、pr_access、pr_shares 持 FOR SHARE。范围和专业读取还需 mes-quality-inspection/query，cp6_scope_authorization_v1.writers_ready() 内读 pg_trigger，cp6_quality_policy_v1 的 revisions、source_originals、inspection_sources、inspection_adoptions。工程来源按 cp6_engineering_baseline_v1.hold_source 取 SHARE NOWAIT，快照路径的工程表锁和条件授权见 [WP10-64](../WP10-64/DELIVERY.md) 第 24–45 行和 [WP09-14](../WP09-14/DELIVERY.md) 第 59–90 行。真实名册入口另按 [WP10-62](../WP10-62/DELIVERY.md) 的登记、动态完整性和旧写者门。

## 后续页面与原编号

重检窗口为左闭右开。过期保留原占用，提示“这一批暂不能新占用，等质检重新签发”。当前没有仅因过期即可重新签发的入口，按主总控 R1 裁定由 WP09-15 后段承接并登记。等待期间可选其他合格批次、查原号或按已有决定安全释放。缺证提示“可用依据不全，请补齐后刷新”。自动选择用尽单根、旧库存组合和获准的单根或旧库存组合部分量后仍必须跨采购根时，`CROSS_ROOT_NOT_SUPPORTED` 表示“需要跨批，暂不支持”。已预留包含已分配和已拣未发量，按余额分列，不能相加。固定切点标明原时点，保留原号查回与合法处置入口。生产缺少四类专业来源时不得以模拟结果放行。

|服务端答复|首次发送|此前结果未明的重试|
|---|---|---|
|登记前明确拒绝、400、422|确认无效果后可改稿换号|保留原号与原正文，先查原件|
|登记后异体冲突|查回原请求和已登记内容|保留原号，查回后核对内容|
|确认回滚、暂时失败|TECHNICAL_RETRY 可同号同体重试|先查原号，核实未登记才重发|
|断线、提交未明|只查原号|继续查原号，不换号|
|404、撤权|恢复权限后核实，不能据此断言未登记|保留原号，恢复原身份后查回|
|来源变化或过期|未冻结时核实后重做计划。已冻结新建在 CHECK_INPUT 下保留原意图，恢复依据后提交原号。重算结果与冻结时确有不同，登记确定拒绝后建后继，不限于质量变化，见「R4 冻结单的结局」。补足、分配可另建草案|保留原号，先查已提交事实，原保护照旧|
|已写入 POOL_STALE 确定拒绝|核对已提交拒绝后，按 CREATE_SUCCESSOR 创建后继|查回同一拒绝再创建后继，禁止再次使用旧意图|

## 逐批准入和状态出路

|情形|预留人员可以采取的操作|保护和结果|
|---|---|---|
|未更正，已过商业截止日|检验政策、专业依据及其他限制仍有效时照常预留、补足和分配。|只占选中的合格段，已耗用根不取 Part 锁。|
|一根过期、待应用、撤回中或依据不完整|先用其他合格批次。缺口涉及未知段时返回 409 STOCK_RESTRICTION_COVERAGE_UNKNOWN，核实原件后重做计划。|不给部分满足，不释放原占用。由来源方补证、库存方应用决定，过期则待质检重新签发。|
|专业明确拒绝、实物已占或确实不足|按候选排除原因处理，选择其他合格实物或补货。|不把明确拒绝当成缺证，不把已分配量重复计入可用量。|
|只选中旧库存，采购四类来源未接|沿用旧来源，预留、逻辑补足与本 Claim 分配均按原合同。|只有需要采购货时才因缺证拒绝。|
|先取尾数会跨根|48 加 120 要 60 时只取后者。要求全部 130 件且无旧库存组合时，等补货或重新安排需求。最低量 40 时，48 加 20 要 60 可给 48。旧 30、采购 20、旧 30 要 100，最低 60 时选两个旧根各 30，不产生采购使用。|第 3 项旧断言误把先取尾数当成只能跨根，现按单根能否独立满足判定。|
|选中依据变化、排除根恢复、他单抢先提交|未冻结时重做计划。已冻结新建若池推进，或同一池重算出的候选、原因、数量已变，核实无库存效果并写入确定拒绝后用原请求建后继。临时缺证保留原意图。未明只查原号。补足和分配可另建草案。|不改写冻结结果。同批不超占，不同批仍遵守同一个池版本。|

R1 证据目录为 `D:/CP6-test-artifacts/WP10-66/b-20261230T134452Z/`。初版测试行号仅指初版。R1 提交测试见 ReservationIqcCyclePostgreSqlTests.cs:225、262、293、340、395、474、505、572、603 和 StockIqcCycleUsePostgreSqlTests.cs:18、83。红态 red-r1 在 60 件选择、重检过期、旧根用完后商业截止三个场景复现。混合来源首次建样因库存行质量状态不同触发 STOCK_POOL_DIMENSION_CONFLICT，改为两个库位后 red-mixed 在预留计划处复现缺源 409。

R1 绿态使用同一十项目 Release 构建，0 个错误、317 个警告。隔离 PostgreSQL 18 共 26 条不同用例通过，失败和跳过均为 0。新用例 new-r1 4 条，原 22 条分为 rsv2-gates 3 条、rsv2-stock 4 条、green-void 3 条、regression-locks 4 条、regression-evidence 4 条和 regression-rsv 4 条。已将 9 份 TRX 的用例名和结果与清单逐项匹配，核对每份文件摘要，见 `verified-results.json` 和 `trx-check.json`。

双连接分别请求 48 和 60 件，同池版本推进时由后继动作重做，最终合计占用 108 件。余下 60 件时两单各抢 40 件，只有一单成功，最后占用 148 件。时间探针把数据库读钟推进 2 小时，越过 1 小时商业截止日，保留 12 小时检验政策窗。未更正根可留可分，更正根的重检窗已过则不可选。再推进到政策窗外，未更正根也不能新增占用。未改库存实时量和报表的整行完整性合同。

## R3 按取证阶段处理

同一池按实物根判断。库存人员可以从候选的 `span.rootId`、实物段及 `reasons` 定位问题批。原通用排除原因保留在前，逐批取证的原始原因附在后。未知段始终不可选，手选命中未知段或自动选择的差额需要未知批时，仍返回 409 `STOCK_RESTRICTION_COVERAGE_UNKNOWN`。已作废、已明确拒绝、已受限制的段继续按已知限制排除。

|阶段|处理|
|---|---|
|范围及共用原件|先核主体、披露权、实物、池和收货单。整池或整单前提不成立时整笔中止。已耗尽或离开本行的根不因历史记录参加。|
|共享目录与政策锁前的逐批取证|逐根核任务链、已应用原件、收货行、规格、文件、工程、单位、政策、计划、专业依据和成员。业务结论默认仅该批未知。初检的 ResolveCurrent 返回 UNKNOWN 或重检抛出这个解析结论时，无论原因都只排除该批。规格换版与撤回、文件停用、单位换版均按此处理。政策或程序与原冻结版本不符，在取锁前排除。|
|共享锁前的筛选（R4）|用锁后的同一个判断先核一遍，不符只排除该批并保留原因，见「R4 锁前锁后对照」。|
|共享锁及其后的核对|统一持目录、政策和 Part 锁。锁前已经筛过，此时确认头、复读、最终授权、提交回调、实际使用仍出现异常，说明其间有变化，整笔中止，重试后由锁前归到该批。取证时整条链无法解出的根不能入选，复读只比对其已提交任务、决定和收件集合，变化或暂存即中止。既有有效窗仍按同一数据库时点判定，选中根末检越窗不放行。|
|冻结后发生变化|当事人仍按原号提交。重算结果变化、依据齐全且确认没有新增效果时，写入 REJECTED_FINAL，原号可查回，按 CREATE_SUCCESSOR 建后继。权限丢失、临时缺证或技术故障不能单凭错误码写终态。|

逐批取证直接异常的整笔中止短名单以 StockIqcOrdinaryAdmissionV1.cs 的 `LeafUnproven` 为判据。R4 的锁前筛选另将 IQC_REASSESSMENT_CHANGED 和 IQC_CYCLE_CHANGED 归到该批，因为此时它们说的是这一批与原批准不符。同码在锁后出现仍整笔中止。

- 参数、身份、读权和不可见对象包括 400、401、403、404，以及 NOT_FOUND_OR_NOT_VISIBLE、OBJECT_FORBIDDEN、QAP_EFFECT_NOT_AUTHORIZED、IQC_PROFESSIONAL_AUTHORITY_REVOKED。
- 数据库、取消和其他非业务异常直接上抛。5xx 中仅 503 的 IQC_ORIGINAL_UNPROVEN、STOCK_QUALITY_ORIGINAL_UNPROVEN、IQC_OBSERVATION_HISTORY_UNPROVEN 按该批原件未证处理。技术及协议中止码包括 OWNER_PROTOCOL_NOT_READY、QUALITY_POLICY_CONTEXT_UNAVAILABLE、QUALITY_SPEC_ORIGINAL_UNAVAILABLE、IQC_PROFESSIONAL_PROGRAM_NOT_READY、IQC_PROFESSIONAL_SOURCE_NOT_READY、IQC_REUSE_RULE_UNAVAILABLE、TECHNICAL_RETRY。
- 整笔重做或完整性异常包括 EXPECTED_MISMATCH、POOL_STALE、IQC_CURRENT_BLOCKED、IQC_TASK_HEAD_CHANGED、IQC_DISPOSITION_CHANGED、IQC_OBSERVATION_SET_CHANGED、IQC_CYCLE_CHANGED、IQC_REASSESSMENT_CHANGED、IQC_PROGRAM_CHANGED、IQC_PROFESSIONAL_EVIDENCE_CHANGED、IQC_REUSE_RULE_CHANGED、STOCK_POOL_COVERAGE_UNKNOWN、CONSUMER_RESULT_REQUIRED。

R3 证据目录为 `D:/CP6-test-artifacts/WP10-66/d-20261230T200522Z/`。十项目 Release 构建 build-green2 为 0 个错误、317 个警告。隔离 PostgreSQL 18 上的 green-r3 共 4 条通过，失败、跳过均为 0。其他回归见本轮回执及逐项 TRX。

|ReservationIqcCyclePostgreSqlTests.cs|red-r3 观察|green-r3 实测|
|---|---|---|
|初检和重检，258、261|冻结 B 后，A 的规格获批新版，两个提交均整笔报 422 QUALITY_SPEC_SOURCE_UNAVAILABLE。|同料两批各有独立规格。两名审核人批准新版后，旧命令查回 REJECTED_FINAL 和 NO_NEW_EFFECT，后继取 B 的 13 件。撤回新版后再取 B 的 13 件。A 始终不可选并显示原码。|
|逐批和整笔异常，338|指定批查询注入文件停用和单位换版，分别整笔返回 409 和 422。未列出的业务原因也中止，原件未证只显示通用原因。|上述结论仅挡 A，手选 A 或差额仍需 A 时返回依据不全。对象不可见、技术故障、协议未就绪和期望不符均按原协议中止。补充任务链探针，首次取证的 IQC_ORIGINAL_UNPROVEN 只排除 A，锁后复读同码整笔返回 503。文件和单位为来源答复注入，未办理文件或单位主数据变更。|
|旧库存最低量，394|旧 30、采购 20、旧 30 要 100，最低 60，不能准备。|实际只占两处旧货各 30，余 40，采购使用次数未增加。|

## R2 与 R3 选货、冻结及原号

|状态或变化|经办人及下一步|最终保护|
|---|---|---|
|同单某批或整单有效范围为空|库存人员按已锁定的采购作废原件排除实物，预留人员可使用其他合格货。合格 40、作废 30，要 60 时允许部分给 40，否则提示库存不足。|作废不等于出库。保留库存实物和原使用，不算未知，不占作废段。|
|按原路由会跨采购根|依次尝试足量单根、足量旧库存组合、达到最低量的单根、达到最低量的旧库存组合。只有仍需跨采购根才拒绝跨批。|不跨仓批分组，不替换人工选择。BACK 和 ALLOCATE 不接受不足量。实际缺口涉及未知时不以部分满足代替补证。|
|新建已冻结，池版本未变|R4 起按冻结输入重算整份计划，不再只比质量头。依据齐全而结果不同时，经办人按已提交的 REJECTED_FINAL 建后继。|提交前再核变化，原命令、库存结果、暂存动作和 Claim 版本均须证明没有效果。原动作始终查回同一拒绝。|
|外部限制暂缺、人员权限变动、最后一次授权后越窗|由对应来源补证或恢复原权限。未决定时保留原号，核实后再按原意图提交。重检越窗为 IQC_CYCLE_EXPIRED，其他预留质量窗越界为 STOCK_RESTRICTION_COVERAGE_UNKNOWN。|不把缺少可比较原件、普通 409 或越窗回滚记成已决定。已登记拒绝才换后继。|
|提交丢应答、另一方先办完|原经办人只查原号。查回成功就沿用，查回确定拒绝才建后继。读权恢复前保留原号和正文，核实不到时由库存方对账，不能猜测无效果。|已成功的旧命令不再占用，未知不释放保护。|

以下为 R3 提交 b8724dd4944c721ab3c857afabd6f1407fc57edb 的行号，R4 见下节。代码见 ReservationPlannerV1.cs:110–138、173–218、228–308，ReservationPurchaseQualityV1.cs:27–57，ReservationRejectionV1.cs:39–78，StockIqcOrdinaryAdmissionV1.cs:17–60、119–151、230–324、355–397 和 OperationsAccessV1.Warehouse.cs:45–54。原权限表继续适用，没有新增访问对象。最后一次等待后，预留使用与写前相同的单次数据库读钟判断，移动继续使用原来的移动错误码。

R1 的 Wp1066_R1_expired_cycle_excludes_only_its_leaf_and_blocks_partial_when_needed 原先在排除根恢复后重新提交旧意图。R2 要求新建已冻结且质量依据变化、无效果已证时登记确定拒绝，因此改为验证 CREATE_SUCCESSOR 和新动作成功，保留“缺证不部分满足”及数量断言。其他上轮断言不变。

## R4 锁前锁后对照

`RequireLeaf`（StockIqcOrdinaryAdmissionV1.cs:302–320）是逐批资格的唯一判断。锁前在 :241–251 调用，用 `Preview` 给出的准入和重检 `Ready`。锁后在 :265 调用，用 `Confirm` 的结果。锁前不符只排除这一批，候选原因里保留原码。锁后仍不符，整笔中止。

|锁后按单批核对的内容|锁后位置|锁前对应|
|---|---|---|
|重检批准资格、批准依据版本、作者与批准人、清单、依据摘要（含复用规则、成员证据、商业依据）|:265 → VerifyCycle → RequireApproved，Reassessment.cs:252–267|:245 同一调用。批准资格与依据由 PlanReassessment 锁前取得（:183）|
|重算的周期、当前任务、任务链版本|:265 → VerifyCycle，Cycles.cs:107–118|:245 同一调用|
|重检的质量族未转移、当前决定和范围一致|:265 → VerifyCycle，Cycles.cs:119–126|:245 同一调用。目录换版另由 PlanReassessment 在 :183 按 STALE_FAMILY_PROOF 排除|
|来源映射、成员证据、抽样、政策、计划、程序、范围标签、库存根、入库请求|:265 → RequireCurrent 或 MatchesCurrent|:245 同一调用。政策、计划、抽样、程序不符更早在 :194–216 排除|
|观察快照、当前决定、决定的作者、批准人和依据版本|:265 → MatchesDisposition，Final.cs|:245 同一调用，依据在 :231 取得|
|质量族未关闭事项|:265 → AllowsOrdinaryUse|:245 同一调用|
|选中段都在合格范围|Begin → RequireAccepted，:427|:245 的合格范围无未关闭事项，加提交时 :222 的覆盖核对。计划阶段不合格段已在候选中排除|
|检验单位等于规范单位|Begin，:414 起|不单列。有库存应用的批在质量应用时已要求两者相等，Final.cs 的 UNIT_NOT_EXACT|

以下几项只能在锁后核，因为它们问的是锁前锁后之间有没有变，不是这一批本身合不合格。不符时整笔中止。

|锁后核对|锁前读过的同一份内容|
|---|---|
|目录摘要未变，Reassessment.cs（Mes）:99–106 和 ApplyMapping|锁前 ReadDirectory 的结果，并由 Preview 复核一次|
|政策目录版本一致且未换版，HoldPlannedPolicies|锁前各批解析所用的目录版本|
|重检前驱的观察、处置、批准头未变，CheckHeads|PlanReassessment 刚读取的头|
|选中批的任务、决定和快照未变，Select → RecheckAtCommit|HoldCommercialOriginals 读取的同一份|
|无法解出原件的批，任务、决定和收件集合未变，Resolve → MissingHead|同一函数在锁前记下的摘要|

## R4 冻结单的结局

提交时在已持有的请求、Claim 和库存来源锁内，用冻结的输入重算一次计划（ReservationRejectionV1.cs:41–58）。提交前的终检再算一次。质量头对未知批同时记下原因（StockIqcRestrictionsV1.cs:97）。

区分办法是看依据是否齐全，再看变化是否还在。依据齐全、两次重算都与冻结时不同，再交也不会成功，登记确定拒绝。依据暂缺，或终检时变化已经消失，答可重试，不写终态。

|提交时的情形|答复|下一步|
|---|---|---|
|重算与冻结相同|成功|按原件查回|
|选中的批资格变化|409 POOL_STALE，CREATE_SUCCESSOR|用原请求建后继，改选其他合格批|
|未选中的批转为未知、恢复，或只换了原因|同上|同上，合格批照常入选|
|同池新增召回、限制，路由换版或到期，库位停用，商品到期|同上|同上。限制本身仍在时，后继计划会说明当前原因|
|余量不足且差额涉及已知原因的未知批|同上|后继计划答 409 STOCK_RESTRICTION_COVERAGE_UNKNOWN，来源补证后同一后继继续|
|人工选段批准被撤销、被替代、到期或内容改版|同上|后继重新选段并取得新批准|
|池版本已推进|同上。不再先要求人工批准仍有效|同上|
|冻结时有检验依据的行，限制来源仍接着却答不全；来源当前性未核实；候选依据缺失|原错误码，CHECK_INPUT|来源恢复后按原号再交。期间另有真实变化的，恢复后转为确定拒绝|
|冻结时就没有接限制来源，只选旧库存，之后路由、批准或旧库存限制有变（R5）|409 POOL_STALE，CREATE_SUCCESSOR|用原请求建后继。缺来源与变化无关，不算暂缺|
|冻结后宿主不再接入限制来源（R5）|同上|同上，采购批在来源接回前不可选|
|锁前锁后之间才变，或终检时变化已消失|409，CHECK_INPUT|按原号重试。仍有变化时会落到确定拒绝|
|无读权、动作撤权、批准人失去资格|403 或 404|恢复权限后按原号再交，或查回。批准人永久失去资格的处理见表后说明|
|数据库错误、提交未明|503，按原协议|同号重试或只查原号|
|预留请求本身到期或来源授予改变|RESERVATION_EXPIRED 等原错误码|这张请求不能再预留，由需求方重新签发。原方案不占库存|

补足和分配没有单一草案限制，原方案不能提交时直接新建一笔动作。

批准人永久失去资格（例如离职）时，提交一直答 403 APPROVAL_AUTHORITY_INVALID，预留人员自己改不了。由批准来源的管理人员把该批准撤销或标为替代，或等批准到期。之后预留人员按原号再交一次，系统登记确定拒绝，再用原请求建后继，由另一名有资格的人批准。等待期间原方案不占库存。

「依据暂缺」只在下列情形答可重试（ReservationPurchaseQualityV1.cs 的 `Recheck` 和 `ReadAsync`）：

|限制来源读不到的情形|会不会自己恢复|处理|
|---|---|---|
|来源接着，冻结时该行有检验依据，现在四类答复缺一类、缺原件头或切点不符|会。由该限制来源的负责方恢复|可重试，等来源恢复。来源若停用并从宿主撤下，下一次提交转为确定拒绝|
|读取期间采购根的状态恰好变化，本行一时没有可核的采购根|会。下次提交重新取数|可重试|
|来源没有接入，或冻结后撤下|不会|不算暂缺。照常比较，有变化就确定拒绝|
|来源接着，冻结时该行就没有依据，现在仍没有|不一定|不算暂缺。没有变化就正常提交，有变化就确定拒绝|
|该行采购货已全部移走|不适用|空答复是正常结果，不算暂缺|

旧库存自己的限制来源答不全时，在比较之前就按 STOCK_RESTRICTION_COVERAGE_UNKNOWN 上抛，可重试。这类来源答全了才能冻结。

上表中库位停用、商品到期、路由到期、批准被替代、批准内容改版、池推进时批准已失效，由代码推演，没有单独的用例。批准到期由 R5 用例覆盖。其余情形有用例，见 R4、R5 实测和 R2、R3 两节。预留请求到期或来源授予改变沿用原有规则，本轮未改。

## R4 实测依据

证据目录为 `D:/CP6-test-artifacts/WP10-66/e-20261230T225319Z/`。十项目 Release 构建 build-red、build-green、build-green2 均为 0 个错误、317 个警告。build-green2 只改了一处测试预期，产品代码与 build-green 相同。重检批换成员证据时，锁前重算抽样即不符，原因是 QAP_SOURCE_MISMATCH，原预期写成了 IQC_REASSESSMENT_CHANGED。隔离 PostgreSQL 18。逐项结果见 `verified-results.json`。

|用例|红态观察|绿态核对内容|
|---|---|---|
|Wp1066_R4_reinspection_precheck_and_selected_successor|撤销重检批准资格后，提交答 IQC_REASSESSMENT_CHANGED，没有后继。|A 为重检批。依次撤批准资格、改复用规则、换批准依据、改商业有效期、换决定依据、重发映射、换成员证据、新增未关闭事项。每次先冻结 A，再变化，提交得到确定拒绝，后继改选 B，A 不可选且显示原因。|
|Wp1066_R4_initial_precheck_and_directory_race|换决定依据后，提交答 STOCK_QUALITY_INPUT_CONFLICT，没有后继。|A 为初检批，核决定依据、映射、成员、未关闭事项四类。两条用例都让未关闭事项恰在取目录锁前由另一连接提交，首次整笔中止答 CHECK_INPUT，重试后归到 A 并确定拒绝。|
|Wp1066_R4_frozen_during_specification_review_records_changed_reason|新版批准后，提交答 CHECK_INPUT，没有后继。|规格先修订，再冻结 B，再批准新版。提交 B 得到确定拒绝，后继成功取 13 件。|
|Wp1066_R4_frozen_other_leaf_recall_and_transient_change|另一批新增召回后答 CHECK_INPUT，没有后继。|召回、路由换版都有后继。变化只出现一次读取时答 CHECK_INPUT，原号再交成功。选中的大批转为未知且余量不足时确定拒绝，恢复后由后继完成。|

四条旧用例随规则调整。WP1007_forbid_simulation_incomplete_scope_expiry_and_wrong_technical_use 把路由换版移到最后，并核有后继，因为换版现在是确定拒绝。WP1007_manual_exact_authority_required_at_freeze_and_again_at_commit 原先撤销批准后再恢复、沿用原方案提交，现改为撤销即确定拒绝，由后继重新取得批准。WP1007_atomic_final_guard_and_serialization_retry_use_same_intent 因提交前多核一次来源，终检由第二次变为第三次，写入与回滚的断言不变。Wp1066_http_two_segments_allocate_own_and_protect_remaining_forty 原先在冻结后新增召回、解除召回后沿用原方案提交，按 R4 裁定改为原方案确定拒绝、由后继完成。这条在 build-green2 上因旧断言失败，改后由主总控在提交 e5fc619217298993d414547565bcbdd1ab6bb79f 上补跑通过。

R4 新例 4 条、三条调整过的旧用例和回归 36 条均通过。其中 Wp1066_http_two_segments_allocate_own_and_protect_remaining_forty 和 regression-locks 四条由主总控补跑，其余由执行方跑完。

## R5 实测依据

证据目录为 `D:/CP6-test-artifacts/WP10-66/f-20261231T023718Z/`。十项目 Release 构建 build-red、build-green 均为 0 个错误、320 个警告。隔离 PostgreSQL 18。R5 新例 2 条、R4 新例 4 条以及 green-gates、regression-rsv、rsv2-gates、rsv2-stock 四组共 15 条在本轮构建上重跑，逐项结果见 `verified-results.json`。其余回归没有重跑，理由见本轮回执。

|用例|红态观察|绿态核对内容|
|---|---|---|
|Wp1066_R5_frozen_legacy_without_controls_always_has_a_successor|路由换版后提交答 CHECK_INPUT，没有后继。|旧库存加采购批，四类限制来源没有接。冻结旧库存 5 件后，依次让路由换版、人工批准撤销、人工批准到期、旧库存新增召回。四次都是确定拒绝，后继成功，共占 20 件，采购批没有新增使用。|
|Wp1066_R5_short_control_gap_keeps_original_and_removed_source_ends_it|缺答复和恢复后的核对原本就通过。宿主撤下来源后提交答 CHECK_INPUT，没有后继。|来源接着但缺召回答复时答 CHECK_INPUT，恢复后原号成功。暂缺期间路由也换版，恢复后转为确定拒绝。冻结后宿主撤下来源，确定拒绝，后继在同一宿主成功。|

## R2 实测依据

证据目录为 `D:/CP6-test-artifacts/WP10-66/c-20261230T162916Z/`。十项目 Release 构建未关闭共享编译，使用 /m:2，构建后释放服务。红态和绿态均为 0 个错误、317 个警告。各次测试使用 PostgreSQL 18 隔离库、DEV-2 端口段、单作业和同版本免构建参数。以下 6 条新增用例已通过，其他回归结果以本轮回执和逐项 TRX 为准。

|事项|红态观察|绿态用例及结果|
|---|---|---|
|N1 到期、停用和换版|red-policy 中旧批先因同日到期的技术依据抛 TECHNICAL_NA_UNPROVEN，停用后抛 NO_RULE，换版本身已有防护。未把首次到期记作直接复现 EXPIRED。|ReservationIqcCyclePostgreSqlTests.cs:243。把旧技术依据延至政策结束后 4 天，程序和数据库时钟同时推进 2 天。另一批政策延长 3 天。到期、停用、换版三次各取另一批 12 件，共 36 件。|
|N2 旧库存组合|red-stock 中旧 30、采购 20、旧 40 要 60 不能准备。|同文件:296。实际选旧 30 加旧 30，采购没有新增使用。限制最后 40 后要 45 明确拒绝跨批。|
|N3 作废不进未知|red-stock 中整批作废后仍答 409 STOCK_RESTRICTION_COVERAGE_UNKNOWN。|同文件:329。同单 30 已作废、40 合格，整量不足时为 INSUFFICIENT_ELIGIBLE，允许部分时实际占用 40。|
|N4 已冻结新建|red-stock 中另一批更正后只提示 CHECK_INPUT。|同文件:374。外部限制缺失保持原动作，更正后查回确定拒绝，后继提交丢确认只查原号，原拒绝重放后仍只占 30。|
|客户最低量|red-stock 中最低 40 仍拒绝准备。|同文件:352。48 加 20 要 60，最低 50 拒绝跨批，最低 40 只取 48，尚缺 12。|
|最后读钟|red-policy 在最后一次授权等待后返回 STOCK_MOVE_QUALITY_UNPROVEN。|同文件:416。返回 STOCK_RESTRICTION_COVERAGE_UNKNOWN，回滚后原意图可继续，无遗留占用。|

## 甲段初版的历史证据

隔离证据目录为 `D:/CP6-test-artifacts/WP10-66/a-20261230T094727Z/`。每组原件在对应目录的 `results/p*.trx`、`logs/p*.test.log`，分区组同时含 p001、p002。汇总索引为 `verified-results.json`。执行命令和排队记录见 `steps.txt`、`timing.txt`。本段使用十项目 Release 构建、PostgreSQL 18 全部当前迁移、单作业、每组最多四条。控制器用例经 DefaultHttpContext.RequestServices 和实际服务注册执行，未启动外部 HTTP 服务。

|判据|实际行为与探针|证据|
|---|---|---|
|部分作废与报表|同料、同批号、同库位两根，库存共 168 件。120 件作废 [20,25) 后重开，另一根 48 件保持可用。核实时量、切点数量、质量排除、导出及旧摘要。另核同单只有 D 更正、专业明确拒绝。|red-void 在 LocalEffective 复现 UNIT_NOT_EXACT，green-void 3/3。StockIqcCycleUsePostgreSqlTests.cs:80–105。|
|RSV-TC-085、RSV-TC-019、AC-IQC-070|已实际应用初检，再更正并重评，合格 [0,20)、[40,90)。预留 30 选 [0,20)、[40,50)，手动跨洞失败。自分配后账面仍占 30，另一份额请求 50 只能再留 40。再作废后已占 70 及四份既有使用保留。无洞下 90 留 30 余 60。10 箱等于 100 件时逻辑登记不调用质量源，补足 15 件核前两箱，剩 75 件合格可用。|ReservationIqcCyclePostgreSqlTests.cs:150–257、350 起，rsv2-gates 和 rsv2-stock。|
|AC-IQC-071、AC-IQC-072、RSV-TC-032|每次缺少四类限制之一均拒绝，来源失权隐藏，第二段召回整笔回滚，明确撤销专业资格不得准备。初版曾把 48 加 120 要 60 拦下，R1 将该断言纠正为选中 120 那一根。单根部分作废后未变根仍可独立预留。过期探针覆盖计划、准备、提交前、暂存分配后终检、已预留和已分配的详情。四渠道签发并排空后独立释放 10 件，原占用余 20，详情仍为未知。|预留用例 150–350，rsv2-gates 3/3 和 rsv2-stock 4/4。后者含既有部分箱预留与消耗、大小写来源与断链反例。|
|AC-QAP-054、AC-QAP-097|同原号与新命令别名回放同一结果。按真实库存效果独立回查检验段和 QAP、IQC 两份使用原件。第二份索引异常无新增 Claim，确认中止的 40001、40P01 整笔重进，提交成功丢回复后只按原编号查回。缺真实外部限制没有生产后备放行。普通成员由隔离组继承权限，进入控制器前 SET ROLE，成功后撤组与不存在同体。|预留用例 173–225、350 起，GoodsReceiptPartialBoxPostgreSqlTests.cs:30–52。|
|旧入口|原免检来源双库位、逻辑补足、跨租户和撤权读门、双连接竞争释放和补足。|regression-rsv 4/4，ReservationOwnerPostgreSqlTests.cs:55、90，ReservationRecoveryPostgreSqlTests.cs:22，ReservationDispositionRecoveryPostgreSqlTests.cs:94。|
|原件、保存点和补链|保存点内自写、释放保存点未提交、回滚及双连接观察不混入已提交切点。库存和预留来源锁反序不重复，回滚后重取。后版先到恢复实际前驱和合法段。|regression-locks 4/4，StockIqcApplicationPostgreSqlTests.cs:53、StockIqcCycleApplicationPostgreSqlTests.cs:37、ReservationRecoveryPostgreSqlTests.cs:60、106。|
|撤回、竞争和拒绝|直接控制复核准确段和撤回。两个预留竞争只成功一个。已确认同池推进与暂时拒绝区分，丢确认可查回真实拒绝。UUID 大小写、封闭请求保持原有规则。|regression-evidence 4/4，StockIqcApplicationPostgreSqlTests.cs:499、ReservationGatesPostgreSqlTests.cs:234、263、ReservationRevisionPostgreSqlTests.cs:152。|

六组共 22 条不同用例通过，失败和跳过均为 0。其中 3 条来自独立修复版本的 green-void，保留其原件作为部分作废的证据。其余 19 条在 build-rsv2 上执行，该次构建 0 错误、317 条警告。此后仅整理测试文件末尾空行和文档。两次测试夹具修正各重编一次，产品修订与测试增强合并到同一次构建。分支仍基于派工起点。交付时目标已到 `04ddb6c5ff01d2ca6057ae5de8390ff886f41036`，其间 6 个文件与本段无交集，未合并或验证合并结果。

最初 red-rsv 的外部测试摘要把枚举写成数字，测试修正后 red-rsv2 在计划处复现 409 STOCK_RESTRICTION_COVERAGE_UNKNOWN。rsv1-create 两条通过，rsv1-gates 两条通过、一条因测试重建订单时换了有效期而未匹配原件。保留相同窗口并断言摘要相等后普通成员通过。后续构建同时补入待撤回保护、当前限制依赖、真实实收量、重开与释放探针。仅以最后一次相应输入的结果计通过数。未运行全量、远端 Actions 或真实库操作。

## 隔离边界和剩余出口

- 采购、入库、检验、质量政策、库存及预留使用实际数据库原件。隔离专业提供者模拟订单签发、Grant、路由、商品与商业技术依据、检验观察、四类外部限制、合法释放决定。过窗由数据库读钟拦截，提交失败与断连由拦截器注入。普通角色使用较宽的隔离组权限，未证明生产最小授权。当前未发现 IStockNonQualityRestrictionsV1 的完整生产实现。生产没有可信源时拒绝或显示未知。
- 没有实测真实网络丢包、自然死锁、所有部门与字段撤权组合、所有多订单财税组合、真实浏览器多标签切换、逐种拒绝与每种浏览器清号动作的逐一组合。旧入口的 PostgreSQL 用例与既有合同核对，未另起主线服务做 HTTP 差异重放。
- 本段不完成整卡。STK-TC-019、AC-IQC-073、AC-QAP-047 的 PICK 与已拣后过期、既有 REBIND 参加口和失败保护归乙段，SHIP、CONSUME 的准确实物出腿、结果、权限和索引归丙段。两段分别继续覆盖 AC-IQC-071/072、AC-QAP-054/097 的相应动作。涉及采购的多根普通使用仍拒绝。同单多个采购根可共用库存行。免检货与待检货的库存行质量状态不同，实际收货拒绝合入同一行，混合来源按同料同批号、同一预留池的两个库位验证。对真实无法出具完整证据的库存行，池级合同仍答 UNKNOWN，不给该行编造部分可用总数。完整发运业务由 WP10-19 采用，领退料、实耗和反冲由 WP08-06 采用，完整重绑由 WP10-54 采用，暂存移动归 WP10-65。
- task-definitions.json:16654–16675、16730 仅有 WP08-13 直接依赖 WP10-66，承接重新预留。上述业务采用者不作为新增直接依赖。未改台账，不提前关闭原验收或后续卡。

## 乙段补核拆合采购申请的条件读权

三条路径只要回查的 PR 是拆合生成的新申请，就都可能缺权。依据是 PurchaseRequestSourceOwner.Queries.cs:265–286、343–369。ReadHead 联查 pr_heads、pr_revisions、pr_slots。无原槽或来源为 RESTRUCTURE 时，还要在调用者身份下查 cp6_main_owner_v1.pr_movement_heads，证明首版没有前驱且有目标键。读已提交事实还要执行 cp6_pur_gr_v1.committed_tuple(xid)。普通申请不走这次附加查询。

|调用身份及入口|到达条件读的路径|只具原入口读权时|
|---|---|---|
|仓储预留、分配及采购拣货|StockIqcOrdinaryAdmissionV1.HoldReservationAsync → GoodsReceiptProviderV1.MoveAdmission.cs:21–32 → PurchaseOrderCommercialOwner.MoveAdmission.cs:8–29，随后按直采包或 RFQ 回查 PR 份额|缺 movement 表读权时不能证明拆合来源，不得改按免检处理|
|仓储普通移动|IqcInspectionOwnerV1.MoveAdmission.cs:28 进入同一 HoldMoveReceiptsAsync，核原收货与订单披露|相同条件下会失败。没有采购叶的移动不因此增权|
|收货及到货依据复核人员|GoodsReceiptProviderV1.Scope.cs:230–247 → PurchaseOrderCommercialOwner.Receipt.cs:115–139。直采按授权包，RFQ 按 RfqRevisionOwner.Store.cs:251 取 PR 头、站点和份额锁。披露走 PurchaseOrderCommercialOwner.Authorized.cs:125–126 或 RfqRevisionOwner.Store.cs:82–83，进入 RfqLeafForAdmissionAsync 或 RfqLeafForDiscoveryAsync|只拿到锁函数执行权仍不足，查询在函数外。没有引用 PR 的订单不增加这项要求|

迁移 20270119100000_PurchaseRequestMovementsV1.cs:82–106 只向在 pr_changes、pr_shares、pr_assignments、pr_outbox、operations 五表直接拥有同类权限的非超级角色复制该权限。旧 PR 八表读者可能只获 committed_tuple 执行权。继承自不同角色的读权不能保证同一组满足五表条件。建议仅给获准处理相应原件的业务读组补 cp6_main_owner_v1 的 USAGE 和 pr_movement_heads 的 SELECT，并核 cp6_pur_gr_v1 的 USAGE 与 committed_tuple 执行权。无需为此给仓储角色拆合写权限或另外四张业务表的整组权限。本轮按代码和迁移核对，未读取生产角色，未做授权变更。

## 乙段 WP10-66g 的办理边界

仓库已分配 30 件，拣出 10 件后，预留详情仍显示保护 30 件。其中 20 件已分配未拣，10 件已拣未发。原位置的实物量、流水和实物腿保持不变。按原 Claim、allocationId、原始用途、真实使用登记和执行引用定位。拣货只处理这一根本次选中的段，不对同料整池重新选货。申请期限、名册期限和重检期限各自有效。末次授权等待后，用数据库时钟再核期限，截止时点不含在内。

|状态|仓库、来源方及质检的下一步|原编号和保护|
|---|---|---|
|已分配且有效，尚未登记|由 OUT 冻结准确选择，按当前 Claim 修订和分配号向预留登记使用。缺少生产专业来源时先由来源负责人接入并取得有效签发|登记前明确拒绝可核实无登记后改稿。登记未明只查原号|
|已登记，未执行或暂时缺证|先查使用及库存原号。由专业方恢复名册、补齐召回、盘点、技术或位置依据，再核准同一执行。没有接入来源的，须接入并重新核实|暂时拒绝保留原登记。若依据已永久变更，由 OUT 核清所有别名、签发未执行结论并关闭旧使用，按现有分配重新登记|
|其他人已办、同效果别名、权限变化|按当前读门核对原控制和登记。失权由权限管理员处理，恢复后再查。已办不得重拣|读不到不能认定未办。别名查回同一效果，旧使用保留|
|错段、跨洞、多根、错执行或错分配|仓库按原分配重新核对。确知旧执行无效果后由来源方关闭该使用，必要时分根重做计划|不改原段。不能让新的使用覆盖未明旧执行|
|已分配或已拣后重检过期、撤回或重开|暂停该批新用，仓库可以另选有证批次。过期由质检负责人按 WP09-15 跟进重新签发，库存负责人应用新决定。尚无单纯到期的重新签发入口，未完成前只能查回或受控处置|重检过窗答 IQC_CYCLE_EXPIRED。缺证答 STOCK_RESTRICTION_COVERAGE_UNKNOWN。实时依据不全时可新占数量为 null，历史切点和使用不变|
|预留自身到期、需要退拣或调整|需求方处理到期、停止或重新签发。OUT 核原拣货与实物处置，独立释放决定、完整名册、排空围栏、退拣或移动依据和 NoFurtherUse 齐备后，预留人员才能按准确段安全释放|到期不自动释放。处置不明仍保留原占用，由来源和库存负责人对账|
|单位不整、版本推进、故障或失答|按库存精确段换算所触及的检验单位，不能准确证明时由计量和质检人员核实。版本推进时先查已办效果。技术故障由库存负责人按执行号对账|确认整笔回滚才同号同体重试。已发送而结果不明时保留原号及原文，恢复或重试收到 404、冲突或拒绝也不得换号|

### 入口、权限和锁序

1. **预留经办人和使用登记人。** HTTP 公共路径沿用上文「授权、模式和锁」逐项清单，含恢复标记分支、浏览器会话族、认证根、IAM 和字段权。原有控制器登记、计划、准备、提交、查回及当前详情的权限不变。使用登记、查使用另需 rsv-read 和 rsv-use-register，结案需 rsv-use-close。写路径在 OperationsOwnerV1 库存 RC 外层取得认证和库存写图、主数据读图，再由 ReservationSessionV1.HoldWrites 锁预留四表。原号、申请、Grant、需求映射、位置、当前名册、UseFence 和停止记录在锁内检查。读原件先核主体及对象可见性，写入命令和出站与原动作同事务。
2. **渠道登记人和名册签发人。** 分别使用 rsv-channel-in、rsv-channel-mat、rsv-channel-out、rsv-channel-transfer 和 rsv-roster-issue。按 WP10-62 在同一预留写门内读写 cp6_main_owner_v1.operations，按签发主体复验权限、成员和各自有效期。ReservationWriterCoverageV1.Hold、Gates、Capture 读 public 的 T_OutboundOrder、T_OutboundOrderDetail、T_Stock 和库存出生及已提交分录，核 pg_catalog 的 pg_locks、pg_trigger、pg_class、pg_proc，查旧拣货入口。cp6_stock_move_v1.writer_bindings、cp6_wms_ctrl_v3.gates、cp6_scope_authorization_v1.environment 在此分支另有 SHARE 表锁，不能只授普通 SELECT。环境普通读取路径不因这项条件锁增加写权。
3. **拣货执行方。** 既有内部 ApplySourceActionWithinOwnerAsync 由库存根事务调用，无新 HTTP 路由。先以 wms-stock/query 和来源原件读权查原号、别名、库存行和位置，命中保留原使用。未命中须 edit 和已授权的冻结动作。已登记采购 Claim 再共用预留四表写门及正式名册，按登记的提交事实检查准确申请、需求、执行身份、版本与屏障。源方只提交动作依据，质量服务由同请求的 ReservationAuthorityV1 解析。未接入 IReservationProfessionalV1 或四类非质量限制来源不能靠自报名册放行。
4. **采购和检验参加者。** 以同一主体、租户、环境、CP6Context 和 RC 事务按 Scope、PO、RFQ 或直接包、PR、到货、收货、原入库及本动作库存地址排序并集、IN 来源及请求、工程、专业、目录 36、政策 40、Part 41 的顺序预锁。库存控制复用原地址，核已提交实物、分配段、位置及四限制，按原申请用途签发 PICK。实际 ALLOCATED 负变化与 PICKED 正变化须同段同绑定。按正变化反查应用决定、根、接受范围和检验坐标。控制、执行、命令与别名、出站、QAP 和 IQC 使用只随外层提交。无数量变化，不为本动作新增 T_StockTransaction 或根腿。
5. **处置人及只读查询人。** 释放计划与提交分别走 rsv-release-plan、rsv-release-commit，停止及期限操作按 rsv-demand-control。原使用结案需来源原件和已提交库存执行。拣货原号查回经库存 query、来源 CanRead 和位置读门，不重新签发使用。实时与固定切点、应用与反查的读权沿用上文。WMS 不经 Space 写审计，无新增 GET、表、触发器或函数。各模式需 USAGE，行锁 FOR SHARE、FOR UPDATE 需相应 SELECT 和 UPDATE，表锁按上文区分 SHARE、SHARE ROW EXCLUSIVE 与 ROW EXCLUSIVE。调用者权限函数的内表及定义者锁见甲段清单和 WP10-64、WP09-14。

### 乙段实测和剩余出口

隔离 PostgreSQL 18 原件在 `D:/CP6-test-artifacts/WP10-66/g-20261231T091718Z/`。每组见组名下的 results/p001.trx 和 logs/p001.test.log。verified-results.json 含逐项结果和 TRX 摘要。以甲段合入后的 0217889d 为基线。red-pick 三条分别在过期、缺限制和错 Grant 处只答 STOCK_QUALITY_NOT_RELEASED。首次绿态编译因 Json 同名失败，限定为 RmaFormalStoreV1.Json 后 build-green2 通过，0 错误、322 个警告。另核对了使用的两种视图，登记回放能确认 REGISTERED_NOT_EXECUTED，来源未结案时只读执行状态仍为 EXECUTION_UNKNOWN。

下表用例均在 ReservationIqcCyclePostgreSqlTests.cs，方法名共同前缀为 Wp1066_G_。采购、IQC、应用、预留、名册四渠道登记与签发、使用登记、库存控制及结果反查均走实际服务及数据库。外部订单、OUT 动作及执行状态、处置证据、专业观察、路由和四限制来自隔离适配器。拣货经内部控制口，未增加 OUT 的正式 HTTP 办理入口。没有完整生产来源时不放行。

|验收|组和用例|已核实结果|
|---|---|---|
|STK-TC-019、AC-IQC-073、AC-QAP-047、AC-QAP-054|green-a 的 pick_ten_once_alias_and_reopened_original、boxes_pick_tail_across_two_and_read_gate|原 100 件重评后接受 70，预留并分配 30，拣出 10。负段和正段同根、同绑定，实物和腿数不变。原号、命令别名及重开后查回同一次使用。10 箱对应 100 件，拣 [8,17) 共 9 件，两索引按 [0,2) 箱核对。不可见与无此原号同为 404 和同一错误码。|
|AC-IQC-071/072、RSV-TC-032|green-a 的 expired_allocation_rejects_only_new_pick、missing_restrictions_and_second_span_rollback|精确过窗为 IQC_CYCLE_EXPIRED。四项依次缺证均为 STOCK_RESTRICTION_COVERAGE_UNKNOWN。第二段召回无效果，恢复后准确使用 [15,20)、[40,45)，只占原 30。|
|已拣后过期和独立处置|green-b 的 picked_expired_preserves_until_independent_disposition、expired_picked_leaf_preserves_other_root|数据库越窗，实时可新占为空，旧切点摘要不变，原号和已拣仍在。无退拣处置依据拒绝，补齐独立决定、排空及处置后释放 10，保护余 20。同行另一根可新留 17，实占合计 47。|
|AC-QAP-054/097、AC-IQC-072|green-b 的 failure_second_index_retry_and_lost_commit、last_wait_expiry_authority_and_version_rollback|第二索引故障回滚，无原控制，恢复后原号办成。40001、40P01 各确认中止并整笔重试，模拟成功丢回复后从原号查回。撤销限制披露、锁后召回变化和最后等待后越窗均无新增效果。|
|AC-IQC-071、RSV-TC-032、AC-QAP-097|green-c 的 wrong_grant_and_execution_never_pick、cross_gap_allocation_and_revoked_roster、uncommitted_registration_savepoint_and_missing_use|错 Grant 的 Owner、版本、空摘要、空 id，错执行版本、错池修订、错分配、跨洞、多根和名册目录变更均被拒。登记缺失、同事务保存点未释放或已释放仍看不到已提交的使用。外层回滚后另行正式登记，同号办成。|
|未分配、待应用、撤回|green-supplement 的 unallocated_pending_and_withdrawn_never_use_old_grant|预留 30 只分配 10，未分配的段不能登记拣货。重评仅收件未应用时答缺证，随后撤回也不使用旧资格。仍有已分配 10、未分配 20、已拣 0，没有新增控制或使用。|

直接回归分两组。regression-a 的 Wp1066_http_two_segments、Wp1066_http_plain_member、Wp1066_R1_exempt_and_purchase、Wp1066_R1_spent_leaf 四条通过。regression-b 的 WP1008_real_pick、WP1008_pick_recorded、WP1007_same_root_locks 三条通过，覆盖独立处置、原件保持、两种取锁顺序及保存点后重取。以上与 green-a、green-b、green-c 使用 build-green2。补例 build-supplement 只调整测试，0 错误、245 个警告，与 build-green2 的 CP6.Core.dll 摘要相同。其余甲段结果沿用已采用的 #1605，未重跑全量。

静态复查后，将同事务暂存拣货对原号恢复的隐藏条件限于已登记的采购 Claim。最终 build-readgate 为十项目 Release，0 错误、322 个警告。此增量只影响库存控制原号读门和对应测试。未改正常写入、使用登记、检验准入、释放或锁登记。回归复用上述未受影响的输入和原件。

green-readgate 两个分区均通过。p001 加强 boxes_pick_tail_across_two_and_read_gate，核事务内已写的原件可供参加者核对、此时按原号恢复仍为 404，提交后可查。p002 的 StockPosting_control_source_exact_claim_hold_transitions_and_cas 核旧控制与原号。共 20 个不同用例通过，新增 12 个，回归 8 个，0 跳过。含加强后复验共 21 条通过记录。见 trx-check.json。派工基线以后本地跟踪的 origin/main 已到 10614f81，新增 26 个文件变化，与本段无同文件，未接合或验证该组合。

**重绑缺口。** 基线产品中唯一调用 ApplySourceActionWithinOwnerAsync 的 ReservationOwnerV1.Commit 经 ReservationStockV1.cs:20–21 只产生 CREATE、BACKING、ALLOCATE、RELEASE。StockReservationPoolV1.cs:385–397 的逻辑池不接受 CLAIM_REBIND，SourceControl 也禁止已登记 Claim 省掉该池。StockQuantityActionV1.cs:120–123 保留等量检查，StockQuantityControlV1.cs:221–240、272–296 保留独立保护、本人 RESERVED 及同动作原位替换，StockIqcUseV1.ForControl 仅从 newSpans 取 RESERVE。没有可从真实预留到达的重绑写者，未人为签发放行或把未登记的控制测试算作已登记重绑。重绑成功只记新段、第二段失败保留旧段这两项仍缺真实调用证据，须在 WP10-54 提供合法业务入口后联验。

本段不核销 WP10-66。丙段还须核 SHIP、CONSUME 实物出腿、异单位发运、原号和双索引，逐动作补原正反验收。直接后继仍仅 WP08-13。WP10-19、WP08-06、WP10-54、WP10-65 与 WP09-15 的分工见上文。未测试真实网络丢包、自然死锁、完整生产外部源、生产最小权限和大池压力。原生限制不扩容，准确使用最多 500 腿，单项控制最多 2000 段。仅对选中根和涉及位置核对新增使用，逐段控制查询及位置切分的开销仍随段数增长。
