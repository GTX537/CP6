# WP10-66 甲段交付核对

Main 甲段初版由 DEV-4 在 `codex/wp10-66a` 交付。DEV-3 在 `codex/wp10-66b` 从已接合主线的 `081784c7216af16444ab67e0cfefb8b399984337` 执行 R1。DEV-2 在 `codex/wp10-66c` 从 `e8988432c17d3222242cb2346e53e07c15e7ddf1` 执行 R2。范围见 [WP10-66 定义](../../task-definitions.json)。无迁移、无新授权动作、无新 HTTP 路由，未改页面。

## 两个变更

1. 读取更正范围时，使用采购原件中的库存有效段和排除段，避免把件数边界反投影成整箱。检验签发和实际使用仍按检验坐标核准。原 120 件部分作废 5 件后，整批处于重开待核状态，不能按 115 件直接放行。同库存行另一根的 48 件仍可用。旧切点读回保持原摘要。见独立提交 `48bfb01ee4d923bb6b5b5006fc3c1d4a0909acd1`。
2. 正式预留从完整池的已提交实物段识别采购待检根，使用同请求 StockIqcUseV1。历史位置保留在池向量，已用完或已移离该行的根不因历史记录取得采购锁。原需求签发者负责订单、份额、Grant、路由和技术等依据，质量由实际 IQC 和库存应用决定。采购段的四类专业限制必须逐一匹配用途、问题、切点、原件及披露权。旧来源仍用原预留依据。候选按占用、接受段、排除段和限制端点拆分。分配仅认本 Claim 独占的 RESERVED 段，继续检查其他限制。后备仓、部分满足、人工选段和原有位置核对不能覆盖缺证。自动选货若涉及采购且跨根，按原路由先后在允许的仓库和批号组内寻找首个足量根。找不到足量根时，在原分组内按原次序只用非采购库存凑齐。仍不够且允许部分满足时，取首个达到最低量的单根。只有确实需要跨采购根时才以跨批为由拒绝准备。人工选段不自动改选。库存控制再次核对实际正向变化。

## 执行路径和事务

- 实时可用量、报表和预留详情读取在库存原生 Serializable 快照上核实披露、历史池、已提交采购及任务链、审批窗口和当前应用。预留详情仍按真实 Claim 列余额。无来源时不推断可用量。既有未采用质量参加者的其他库存读入口保持原约束。
- 计划和准备在原生 RC 事务中先按需求和完整池定位。Scope、历史池、PO、适用 RFQ 或直接包、PR、到货、收货之后，预收现存采购根的原收货地址，再按序持有 IN 来源与请求。核原过账、相关更正、工程与专业依据，最后按 36 目录、40 政策、41 Part 分批取锁。每次计划、准备均独立核当前证据，不写 Claim 或使用。不能证明的根按段排除，整池账实、授权或共享锁异常仍整笔拒绝。仅选中根的有效窗参与最后一次授权等待后的检查。
- CREATE 在请求权限、准备原件和业务摘要通过后，首次预锁就合并原收货和动作。仍核原键、预算、已提交池版本和确定拒绝条件。BACK 和 ALLOCATE 同样合并地址，再核原 Claim、位置、保护屏障、原创建用途和允许正向变化。终检重算同一冻结计划，按库存实际结果和原命令反查使用。使用记录、IQC 索引、控制变化、余额、执行、命令及出站随外层一次提交，40001、40P01 只在确认中止后整笔重进。
- 原号查询、已有别名回放、纯逻辑承诺、未背书余额和独立释放不签发普通使用。释放仍须原决定、真实名册、使用围栏、处置和 NoFurtherUse 证明。先前已提交的使用不随重开撤销。已验收入库且未经更正的货沿用普通移动的商业期限规则，核商业起日，商业截止日不再限制预留和分配。检验政策、重检有效窗和专业依据仍需有效。
- 代码依据为 ReservationOwnerV1.cs:24–51、165–190、269–419，ReservationPurchaseQualityV1.cs:9–114、ReservationPlannerV1.cs:110–137、143–309，InboundReceiptProtocolV1.PurchaseAdmission.cs:9–35，StockIqcOrdinaryAdmissionV1.cs:15–399，StockMovementService.SourceControl.cs:39–185，StockIqcResultSourceV1.cs:48–160。库存公共锁登记沿用 StockProfileExecutorV1.Posting.cs:98–167 和 OwnerAdmissionLocksV1，保存点失锁后须按原协议重取。

## 授权、模式和锁

以下按路径叠加。直接访问的表需要所在模式 USAGE 及相应对象权限，函数逐层需要 EXECUTE。调用者权限函数按实际访问逐表授权，定义者权限函数由定义者持有内部权限。行锁需要 SELECT 和相应 UPDATE 权限。SHARE 表锁还需 MAINTAIN 或等价管理权限，SHARE ROW EXCLUSIVE 需 UPDATE 等写权限。仅有 SELECT 或仅有 INSERT 不能替代这些表锁权限。

|路径|需要的权限及锁|
|---|---|
|所有请求进入宿主|Program.cs 的 PrivacyRestoreAdmissionMiddlewareV1 先核恢复状态。普通库需 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。Program.cs:3910，PrivacyRestoreAdmissionMiddlewareV1.cs:8–26。带恢复标记才读候选 cp6_privacy_disposition_v1.restore_admission，核数据库标识，并由恢复专用身份在源库取认证锁，核 cp6_scope_authorization_v1.environment、恢复版本和 cp6_privacy_disposition_v1.restore_outcomes。失败返回 503、no-store。这些条件权限不给普通库存角色。预留属于 WMS，未经过 Space 写接口的强制审计。|
|认证、会话、动作和范围|cp6_authentication_v1.identity_admission_revisions，public.Sys_Users、Sys_Tenants、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_RoleMenus、Sys_Menus、Sys_MenuAction、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope。涉及部门范围时读 cp6_operations_owner_v1.department_mappings。cp6_authentication_v1.acquire() 内调 cp6_platform_admin_guard_v1.acquire()，锁 root，需 SELECT、UPDATE(revision)。按当前主体核 wms-stock/query、rsv-read、数据范围和价格字段，最后等待后复核。|
|预留读和原号查回|OutboundRoutingController.Reservations.cs 的 ReadReservation、OriginalReservationCommand、LookupOperation 等进入 ReservationOwnerV1。命令查回另需 rsv-operation-read，先核主体、来源、成员及真实库存原件。读 cp6_reservation_v1.entries、commands、demand_map 和 cp6_scope_authorization_v1.environment。原结果查回不重新签发质量资格。|
|预留写|RegisterRequest、CreateAction、CreatePlan、PrepareAction、CommitAction 依次按 rsv-register、rsv-plan、rsv-prepare、rsv-commit 或 rsv-allocate 及实际动作授权。OperationsOwnerV1.LockGraph 先按 GraphTableNames(db,Stock,true) 的业务表集合取 SHARE ROW EXCLUSIVE，再按主数据集合取 SHARE。读入口两组均为 SHARE。写入前锁 cp6_reservation_v1.entries、commands、demand_map、outbox 四表 SHARE ROW EXCLUSIVE，追加按路径需 INSERT，authority_gate 触发认证锁。登记、逻辑创建和安全释放不凭空增加新的实物使用。|
|完整池、历史位置、候选、控制和原件|读 public.T_Stock、T_StockTransaction、T_Warehouse、T_Location、T_WmsRoleScope，cp6_stock_return_v1.movement_sequences，cp6_stock_posting_v1 的 root_identities、root_legs、legs、pool_writes、executions、results、action_results、control_ranges、claim_spends、line_effects、command_keys、aliases、outbox。结合 pg_visible_in_snapshot、pg_current_snapshot、pg_current_xact_id_if_assigned 排除暂存量，核完整向量、Grant、需求和 Claim 版本。|
|采购根与质量决定|核 pur-po 的 query、source.read、commercial.read 和相应字段，pur-gr/query、wms-inbound-receipt/query、wms-qc-inspection/query，核任务、专业证据及历史池披露。采购订单、适用 RFQ 或直接包、PR、到货和收货按规范顺序。cp6_scope_authorization_v1.fences 需锁权限。cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers、rates、tax_uses，cp6_pur_gr_v1 的 arrivals、receipts、facts、slices。committed_facts 内读 facts，committed_tuple 核提交。hold_arrival、hold_receipt 在定义者下锁相应行。|
|库存预锁及 IN|public.T_Stock 用 SHARE ROW EXCLUSIVE。cp6_stock_posting_v1 的 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 用 ROW EXCLUSIVE，取锁需对应写权。读 pg_catalog 的 pg_locks、pg_database、pg_trigger、pg_proc、pg_class、pg_index、pg_attribute、pg_namespace，核绑定和锁登记。cp6_inbound_receipt_v1 的 requests、facts、source_roots、source_ranges，hold_source、hold_request 锁来源和请求，已登记的根不靠补写通过。|
|检验、政策及使用|cp6_wms_iqc_v1 的 tasks、observation_events、dispositions、reassessments、deliveries、effect_uses，cp6_main_owner_v1.operations，cp6_quality_policy_v1 的 family_cuts、task_contexts、effect_uses。按工程、专业、目录 36、政策 40、Part 41 的顺序。写前、提交前核当前证据和实际效果。按分支追加 task_contexts、两个 effect_uses、库存动作、控制段、执行、命令、别名和出站，库存变动另需 public.T_Stock 更新、T_WmsSequence 插入或更新、T_StockTransaction 和 movement_sequences 插入。无独立提交。|
|库存实时量和报表切点|StockOperationsService.AvailabilityAsync、CaptureSourceCutAsync、ReadSourceCutAsync、ExportSourceCutAsync 沿用 Serializable 读门，捕获另需 cp6_stock_posting_v1.source_cuts 的 INSERT，旧切点只复核披露、读取原量。采购、工程、主数据、目录和触发器内层的逐表清单沿用 [WP10-64 的入口和权限核对](../WP10-64/DELIVERY.md#入口权限与锁序)，未增加数据库对象。|

采购及条件权限还包括以下路径，均沿用现行接口。范围 2–4 的部门路径还需 cp6_order_owner_v1.department_mappings、cp6_rma_formal_v1.inbound_receipt_sources 和 public 的 Sys_Dept、T_Order、T_OutboundOrder、T_OutboundOrderDetail。已过账入库读取 T_InboundReceipt、T_InboundReceiptDetail、T_InboundOrder、T_WorkOrder。有容量原件时读 cp6_capacity_v1.operations。PR 函数 pr_hold_receipt_head、pr_receipt_site_for、pr_hold_receipt_grant、pr_access_for 按定义者权限核 committed_tuple 并对 pr_heads、pr_access、pr_shares 持 FOR SHARE。范围和专业读取还需 mes-quality-inspection/query，cp6_scope_authorization_v1.writers_ready() 内读 pg_trigger，cp6_quality_policy_v1 的 revisions、source_originals、inspection_sources、inspection_adoptions。工程来源按 cp6_engineering_baseline_v1.hold_source 取 SHARE NOWAIT，快照路径的工程表锁和条件授权见 [WP10-64](../WP10-64/DELIVERY.md) 第 24–45 行和 [WP09-14](../WP09-14/DELIVERY.md) 第 59–90 行。真实名册入口另按 [WP10-62](../WP10-62/DELIVERY.md) 的登记、动态完整性和旧写者门。

## 后续页面与原编号

重检窗口为左闭右开。过期保留原占用，提示“这一批暂不能新占用，等质检重新签发”。当前没有仅因过期即可重新签发的入口，按主总控 R1 裁定由 WP09-15 后段承接并登记。等待期间可选其他合格批次、查原号或按已有决定安全释放。缺证提示“可用依据不全，请补齐后刷新”。自动选择用尽单根、旧库存组合和获准的单根部分量后仍必须跨采购根时，`CROSS_ROOT_NOT_SUPPORTED` 表示“需要跨批，暂不支持”。已预留包含已分配和已拣未发量，按余额分列，不能相加。固定切点标明原时点，保留原号查回与合法处置入口。生产缺少四类专业来源时不得以模拟结果放行。

|服务端答复|首次发送|此前结果未明的重试|
|---|---|---|
|登记前明确拒绝、400、422|确认无效果后可改稿换号|保留原号与原正文，先查原件|
|登记后异体冲突|查回原请求和已登记内容|保留原号，查回后核对内容|
|确认回滚、暂时失败|TECHNICAL_RETRY 可同号同体重试|先查原号，核实未登记才重发|
|断线、提交未明|只查原号|继续查原号，不换号|
|404、撤权|恢复权限后核实，不能据此断言未登记|保留原号，恢复原身份后查回|
|来源变化或过期|未冻结时核实后重做计划。已冻结新建在 CHECK_INPUT 下保留原意图，恢复依据后提交原号。质量变化经核实并登记确定拒绝后才建后继。补足、分配可另建草案|保留原号，先查已提交事实，原保护照旧|
|已写入 POOL_STALE 确定拒绝|核对已提交拒绝后，按 CREATE_SUCCESSOR 创建后继|查回同一拒绝再创建后继，禁止再次使用旧意图|

## 逐批准入和状态出路

|情形|预留人员可以采取的操作|保护和结果|
|---|---|---|
|未更正，已过商业截止日|检验政策、专业依据及其他限制仍有效时照常预留、补足和分配。|只占选中的合格段，已耗用根不取 Part 锁。|
|一根过期、待应用、撤回中或依据不完整|先用其他合格批次。缺口涉及未知段时返回 409 STOCK_RESTRICTION_COVERAGE_UNKNOWN，核实原件后重做计划。|不给部分满足，不释放原占用。由来源方补证、库存方应用决定，过期则待质检重新签发。|
|专业明确拒绝、实物已占或确实不足|按候选排除原因处理，选择其他合格实物或补货。|不把明确拒绝当成缺证，不把已分配量重复计入可用量。|
|只选中旧库存，采购四类来源未接|沿用旧来源，预留、逻辑补足与本 Claim 分配均按原合同。|只有需要采购货时才因缺证拒绝。|
|先取尾数会跨根|48 加 120 要 60 时只取后者。要求全部 130 件且无旧库存组合时，等补货或重新安排需求。最低量 40 时，48 加 20 要 60 可给 48。|第 3 项旧断言误把先取尾数当成只能跨根，现按单根能否独立满足判定。|
|选中依据变化、排除根恢复、他单抢先提交|未冻结时重做计划。已冻结新建若池推进，或同一池的采购质量头已变，核实无库存效果并写入确定拒绝后用原请求建后继。临时缺证保留原意图。未明只查原号。补足和分配可另建草案。|不改写冻结结果。同批不超占，不同批仍遵守同一个池版本。|

R1 证据目录为 `D:/CP6-test-artifacts/WP10-66/b-20261230T134452Z/`。初版测试行号仅指初版。R1 提交测试见 ReservationIqcCyclePostgreSqlTests.cs:225、262、293、340、395、474、505、572、603 和 StockIqcCycleUsePostgreSqlTests.cs:18、83。红态 red-r1 在 60 件选择、重检过期、旧根用完后商业截止三个场景复现。混合来源首次建样因库存行质量状态不同触发 STOCK_POOL_DIMENSION_CONFLICT，改为两个库位后 red-mixed 在预留计划处复现缺源 409。

R1 绿态使用同一十项目 Release 构建，0 个错误、317 个警告。隔离 PostgreSQL 18 共 26 条不同用例通过，失败和跳过均为 0。新用例 new-r1 4 条，原 22 条分为 rsv2-gates 3 条、rsv2-stock 4 条、green-void 3 条、regression-locks 4 条、regression-evidence 4 条和 regression-rsv 4 条。已将 9 份 TRX 的用例名和结果与清单逐项匹配，核对每份文件摘要，见 `verified-results.json` 和 `trx-check.json`。

双连接分别请求 48 和 60 件，同池版本推进时由后继动作重做，最终合计占用 108 件。余下 60 件时两单各抢 40 件，只有一单成功，最后占用 148 件。时间探针把数据库读钟推进 2 小时，越过 1 小时商业截止日，保留 12 小时检验政策窗。未更正根可留可分，更正根的重检窗已过则不可选。再推进到政策窗外，未更正根也不能新增占用。未改库存实时量和报表的整行完整性合同。

## R2 逐批原因归属

StockIqcOrdinaryAdmissionV1.LeafUnproven 仅用于已定位单根的应用、依据、程序和当前性核对。先按阶段区分，再按原因处理。共享的采购原件、权限、目录锁、锁后确认、实际使用和提交回调不进入逐根降级。三类已有 503 原件未证码仅表示该根原件无法证明，其他技术错误照原协议处理。

|入口与原因|归属和处置|
|---|---|
|StockChainAsync、Application 的 STOCK_QUALITY_INPUT_CONFLICT、IQC_APPLICATION_MISMATCH、IQC_MAPPING_INCOMPLETE、IQC_ORIGINAL_UNPROVEN、STOCK_QUALITY_ORIGINAL_UNPROVEN、IQC_OBSERVATION_HISTORY_UNPROVEN，缺已提交任务、决定、撤回中或待应用|该批原件或应用未证，未知。复读才发生的链、头或摘要差异整笔中止。|
|已核清有效范围为空、专业评价明确不可用、不合格或已排除段|该批或该段已知不可用，不能占用，不占未知。|
|计划政策 ResolveCurrent、ResolvePolicies 与重评 PlanReassessment 的 EXPIRED、NO_RULE（含停用）、CONFLICT、INCOMPLETE_RULE_SET、IQC_INSPECTION_NOT_REQUIRED、POLICY_SCOPE_MISMATCH、PLAN_NOT_FROZEN、PLAN_MISSING、PLAN_COVERAGE_GAP、GROUND_MISSING、GROUND_NOT_APPROVED、GROUND_BASIS_MISSING、UNSUPPORTED_PLAN、UNSUPPORTED_BUDGET、MANDATORY_NOT_WAIVABLE、NO_APPLICABLE_WAIVER、WAIVER_AUTHORITY_MISSING、REQUIREMENT_NOT_APPLICABLE_UNPROVEN|该批政策、计划或豁免依据未知。政策换版即使解析成功仍须核原冻结依据。|
|PROFESSIONAL_BASIS_MISSING、PROFESSIONAL_SCOPE_MISMATCH、PURPOSE_UNPROVEN、SUPPLIER_SCOPE_UNPROVEN、QUALITY_REQUIREMENTS_INCOMPLETE、QUALITY_REQUIREMENT_SCOPE_MISMATCH、QUALITY_REQUIREMENT_CONFLICT、TECHNICAL_BINDING_MISMATCH、TECHNICAL_MEMBER_CHANGED、TECHNICAL_NA_UNPROVEN、TECHNICAL_NA_AUTHORITY_UNREGISTERED|该批技术和专业依据未知。|
|QAP_SOURCE_MISMATCH、QAP_SOURCE_UNAVAILABLE、SOURCE_QUANTITY_MISMATCH、COMMERCIAL_POLICY_UNAVAILABLE、EFFECT_MAPPING_INCOMPLETE、EFFECT_MAPPING_UNAVAILABLE、SCOPE_NOT_COVERED、COORDINATE_NOT_AUTHORIZED、UNIT_NOT_EXACT、UNIT_SOURCE_CHANGED、DEV_CLAIM_SCOPE_MISMATCH、INCOMPLETE_POPULATION、MEMBER_SET_INCOMPLETE、MEMBER_SET_CONFLICT、FAMILY_CURRENT_UNAVAILABLE、STALE_FAMILY_PROOF|该批既存来源、单位、成员或族依据未知。共用目录、政策锁和确认中的变化整笔中止。|
|IQC_REASSESSMENT_PREDECESSOR_REQUIRED、IQC_REASSESSMENT_INCOMPLETE、IQC_RESULT_INCOMPLETE、IQC_REUSE_METHOD_MISMATCH、IQC_FAILED_OBSERVATION_REQUIRED、IQC_FAILED_REVIEW_REQUIRED、IQC_PROFESSIONAL_PROGRAM_UNPROVEN、IQC_OBSERVATION_PROGRAM_UNPROVEN、IQC_SAMPLING_POPULATION_UNPROVEN、IQC_POINT_TEMPLATE_UNPROVEN、IQC_MEMBER_UNPROVEN、IQC_TASK_BASIS_CHANGED、核原批准与新依据不符的 IQC_REASSESSMENT_CHANGED、窗口外|该批重评或专业依据未知。核重评头变化与被暂存的事实不在此列。|
|Hidden、OBJECT_FORBIDDEN、NOT_FOUND_OR_NOT_VISIBLE、401/403/404、QAP_EFFECT_NOT_AUTHORIZED、IQC_PROFESSIONAL_AUTHORITY_REVOKED、IQC_PROFESSIONAL_PROGRAM_NOT_READY、IQC_PROFESSIONAL_SOURCE_NOT_READY、IQC_REUSE_RULE_UNAVAILABLE、OWNER_PROTOCOL_NOT_READY、QUALITY_POLICY_CONTEXT_UNAVAILABLE、QUALITY_SPEC_ORIGINAL_UNAVAILABLE、数据库或取消异常|失权、上下文或技术故障，整笔中止，保留原码和事务语义。|
|EXPECTED_MISMATCH、IQC_CURRENT_BLOCKED、IQC_OBSERVATION_SET_CHANGED、IQC_CYCLE_CHANGED、确认头 IQC_REASSESSMENT_CHANGED、IQC_PROGRAM_CHANGED、IQC_PROFESSIONAL_EVIDENCE_CHANGED、IQC_REUSE_RULE_CHANGED、末检 EXPIRED、POOL_STALE、IQC_CYCLE_EXPIRED、STOCK_RESTRICTION_COVERAGE_UNKNOWN、IQC_TASK_HEAD_CHANGED、STOCK_POOL_COVERAGE_UNKNOWN、CONSUMER_RESULT_REQUIRED、整池完整性和实际效果不符|并发、锁后变化、选中段终检或整池故障，整笔中止。新建冻结提交仅在已核实质量变化且确认无库存效果时按既有拒绝协议登记。|
|QAP_COMMAND_INVALID、QAP_INPUT_INVALID、QAP_SCOPE_INVALID、QAP_QUANTITY_INVALID、QAP_RANGES_INVALID、IQC_EVIDENCE_REFERENCE_INVALID、IQC_STREAM_POSITION_INVALID、非法上下文或动作、参数格式|调用错误，原样上抛。其他未列原因一律整笔中止，禁止按状态码批量吞错。|

## R2 选货、冻结及原号

|状态或变化|经办人及下一步|最终保护|
|---|---|---|
|同单某批或整单有效范围为空|库存人员按已锁定的采购作废原件排除实物，预留人员可使用其他合格货。合格 40、作废 30，要 60 时允许部分给 40，否则提示库存不足。|作废不等于出库。保留库存实物和原使用，不算未知，不占作废段。|
|按原路由会跨采购根|先找整单足量根，再只用非采购库存按原顺序组合，仍不够才尝试达到客户最低量的第一批。未达最低量拒绝跨批。|不跨仓批分组，不替换人工选择。BACK 和 ALLOCATE 不接受不足量。实际缺口涉及未知时不以部分满足代替补证。|
|新建已冻结，池版本未变|比较计划依赖中 IQC 的行、版本和质量原件摘要。完整可读且质量依据变化时，经办人按已提交的 REJECTED_FINAL 建后继。|提交前再核变化，原命令、库存结果、暂存动作和 Claim 版本均须证明没有效果。原动作始终查回同一拒绝。|
|外部限制暂缺、人员权限变动、最后一次授权后越窗|由对应来源补证或恢复原权限。未决定时保留原号，核实后再按原意图提交。重检越窗为 IQC_CYCLE_EXPIRED，其他预留质量窗越界为 STOCK_RESTRICTION_COVERAGE_UNKNOWN。|不把缺少可比较原件、普通 409 或越窗回滚记成已决定。已登记拒绝才换后继。|
|提交丢应答、另一方先办完|原经办人只查原号。查回成功就沿用，查回确定拒绝才建后继。读权恢复前保留原号和正文，核实不到时由库存方对账，不能猜测无效果。|已成功的旧命令不再占用，未知不释放保护。|

代码见 ReservationPlannerV1.cs:110–138、173–218、228–308，ReservationPurchaseQualityV1.cs:27–57，ReservationRejectionV1.cs:39–78，StockIqcOrdinaryAdmissionV1.cs:17–60、119–151、230–324、355–397 和 OperationsAccessV1.Warehouse.cs:45–54。原权限表继续适用，没有新增访问对象。最后一次等待后，预留使用与写前相同的单次数据库读钟判断，移动继续使用原来的移动错误码。

R1 的 Wp1066_R1_expired_cycle_excludes_only_its_leaf_and_blocks_partial_when_needed 原先在排除根恢复后重新提交旧意图。R2 要求新建已冻结且质量依据变化、无效果已证时登记确定拒绝，因此改为验证 CREATE_SUCCESSOR 和新动作成功，保留“缺证不部分满足”及数量断言。其他上轮断言不变。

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
