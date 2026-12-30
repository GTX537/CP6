# WP10-66 甲段交付核对

Main 甲段初版由 DEV-4 在 `codex/wp10-66a` 交付。DEV-3 在 `codex/wp10-66b` 从已接合主线的 `081784c7216af16444ab67e0cfefb8b399984337` 执行 R1。范围见 [WP10-66 定义](../../task-definitions.json)。无迁移、无新授权动作、无新 HTTP 路由，未改页面。

## 两个变更

1. 读取更正范围时，使用采购原件中的库存有效段和排除段，避免把件数边界反投影成整箱。检验签发和实际使用仍按检验坐标核准。原 120 件部分作废 5 件后，整批处于重开待核状态，不能按 115 件直接放行。同库存行另一根的 48 件仍可用。旧切点读回保持原摘要。见独立提交 `48bfb01ee4d923bb6b5b5006fc3c1d4a0909acd1`。
2. 正式预留从完整池的已提交实物段识别采购待检根，使用同请求 StockIqcUseV1。历史位置保留在池向量，已用完或已移离该行的根不因历史记录取得采购锁。原需求签发者负责订单、份额、Grant、路由和技术等依据，质量由实际 IQC 和库存应用决定。采购段的四类专业限制必须逐一匹配用途、问题、切点、原件及披露权。旧来源仍用原预留依据。候选按占用、接受段、排除段和限制端点拆分。分配仅认本 Claim 独占的 RESERVED 段，继续检查其他限制。后备仓、部分满足、人工选段和原有位置核对不能覆盖缺证。自动选货若涉及采购且跨根，按原路由先后在允许的仓库和批号组内寻找首个足量根。仍需跨根时不能准备。人工选段不自动改选。库存控制再次核对实际正向变化。

## 执行路径和事务

- 实时可用量、报表和预留详情读取在库存原生 Serializable 快照上核实披露、历史池、已提交采购及任务链、审批窗口和当前应用。预留详情仍按真实 Claim 列余额。无来源时不推断可用量。既有未采用质量参加者的其他库存读入口保持原约束。
- 计划和准备在原生 RC 事务中先按需求和完整池定位。Scope、历史池、PO、适用 RFQ 或直接包、PR、到货、收货之后，预收现存采购根的原收货地址，再按序持有 IN 来源与请求。核原过账、相关更正、工程与专业依据，最后按 36 目录、40 政策、41 Part 分批取锁。每次计划、准备均独立核当前证据，不写 Claim 或使用。不能证明的根按段排除，整池账实、授权或共享锁异常仍整笔拒绝。仅选中根的有效窗参与最后一次授权等待后的检查。
- CREATE 在请求权限、准备原件和业务摘要通过后，首次预锁就合并原收货和动作。仍核原键、预算、已提交池版本和确定拒绝条件。BACK 和 ALLOCATE 同样合并地址，再核原 Claim、位置、保护屏障、原创建用途和允许正向变化。终检重算同一冻结计划，按库存实际结果和原命令反查使用。使用记录、IQC 索引、控制变化、余额、执行、命令及出站随外层一次提交，40001、40P01 只在确认中止后整笔重进。
- 原号查询、已有别名回放、纯逻辑承诺、未背书余额和独立释放不签发普通使用。释放仍须原决定、真实名册、使用围栏、处置和 NoFurtherUse 证明。先前已提交的使用不随重开撤销。已验收入库且未经更正的货沿用普通移动的商业期限规则，核商业起日，商业截止日不再限制预留和分配。检验政策、重检有效窗和专业依据仍需有效。
- 代码依据为 ReservationOwnerV1.cs:24–51、165–190、269–419，ReservationPurchaseQualityV1.cs:9–82、ReservationPlannerV1.cs:110–137、143–299，InboundReceiptProtocolV1.PurchaseAdmission.cs:9–35，StockIqcOrdinaryAdmissionV1.cs:16–353，StockMovementService.SourceControl.cs:39–185，StockIqcResultSourceV1.cs:48–160。库存公共锁登记沿用 StockProfileExecutorV1.Posting.cs:98–167 和 OwnerAdmissionLocksV1，保存点失锁后须按原协议重取。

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

重检窗口为左闭右开。过期保留原占用，提示“这一批暂不能新占用，等质检重新签发”。当前没有仅因过期即可重新签发的入口，按主总控 R1 裁定由 WP09-15 后段承接并登记。等待期间可选其他合格批次、查原号或按已有决定安全释放。缺证提示“可用依据不全，请补齐后刷新”。自动选择找不到单独够用的根且必须跨根时，`CROSS_ROOT_NOT_SUPPORTED` 表示“需要跨批，暂不支持”。已预留包含已分配和已拣未发量，按余额分列，不能相加。固定切点标明原时点，保留原号查回与合法处置入口。生产缺少四类专业来源时不得以模拟结果放行。

|服务端答复|首次发送|此前结果未明的重试|
|---|---|---|
|登记前明确拒绝、400、422|确认无效果后可改稿换号|保留原号与原正文，先查原件|
|登记后异体冲突|查回原请求和已登记内容|保留原号，查回后核对内容|
|确认回滚、暂时失败|TECHNICAL_RETRY 可同号同体重试|先查原号，核实未登记才重发|
|断线、提交未明|只查原号|继续查原号，不换号|
|404、撤权|恢复权限后核实，不能据此断言未登记|保留原号，恢复原身份后查回|
|来源变化或过期|NO_NEW_EFFECT、CHECK_INPUT 时核实来源后重做计划|保留原号，先查已提交事实，原保护照旧|
|已写入 POOL_STALE 确定拒绝|核对已提交拒绝后，按 CREATE_SUCCESSOR 创建后继|查回同一拒绝再创建后继，禁止再次使用旧意图|

## R1 逐批准入和状态出路

|情形|预留人员可以采取的操作|保护和结果|
|---|---|---|
|未更正，已过商业截止日|检验政策、专业依据及其他限制仍有效时照常预留、补足和分配。|只占选中的合格段，已耗用根不取 Part 锁。|
|一根过期、待应用、撤回中或依据不完整|先用其他合格批次。缺口涉及未知段时返回 409 STOCK_RESTRICTION_COVERAGE_UNKNOWN，核实原件后重做计划。|不给部分满足，不释放原占用。由来源方补证、库存方应用决定，过期则待质检重新签发。|
|专业明确拒绝、实物已占或确实不足|按候选排除原因处理，选择其他合格实物或补货。|不把明确拒绝当成缺证，不把已分配量重复计入可用量。|
|只选中旧库存，采购四类来源未接|沿用旧来源，预留、逻辑补足与本 Claim 分配均按原合同。|只有需要采购货时才因缺证拒绝。|
|先取尾数会跨根|48 加 120 要 60 时只取后者。要 130 时须等到单根足量或按业务重新安排需求。|第 3 项旧断言误把先取尾数当成只能跨根，现按单根能否独立满足判定。|
|选中依据变化、排除根恢复、他单抢先提交|依据变化重做计划。确认池推进已登记确定拒绝后，用原请求创建后继动作。|不改写冻结结果。同批不超占，不同批仍遵守同一个池版本。|

证据目录为 `D:/CP6-test-artifacts/WP10-66/b-20261230T134452Z/`。初版测试行号仅指初版。当前测试见 ReservationIqcCyclePostgreSqlTests.cs:225、262、293、340、395、474、505、572、603 和 StockIqcCycleUsePostgreSqlTests.cs:18、83。红态 red-r1 在 60 件选择、重检过期、旧根用完后商业截止三个场景复现。混合来源首次建样因库存行质量状态不同触发 STOCK_POOL_DIMENSION_CONFLICT，改为两个库位后 red-mixed 在预留计划处复现缺源 409。

R1 绿态使用同一十项目 Release 构建，0 个错误、317 个警告。隔离 PostgreSQL 18 共 26 条不同用例通过，失败和跳过均为 0。新用例 new-r1 4 条，原 22 条分为 rsv2-gates 3 条、rsv2-stock 4 条、green-void 3 条、regression-locks 4 条、regression-evidence 4 条和 regression-rsv 4 条。已将 9 份 TRX 的用例名和结果与清单逐项匹配，核对每份文件摘要，见 `verified-results.json` 和 `trx-check.json`。

双连接分别请求 48 和 60 件，同池版本推进时由后继动作重做，最终合计占用 108 件。余下 60 件时两单各抢 40 件，只有一单成功，最后占用 148 件。时间探针把数据库读钟推进 2 小时，越过 1 小时商业截止日，保留 12 小时检验政策窗。未更正根可留可分，更正根的重检窗已过则不可选。再推进到政策窗外，未更正根也不能新增占用。未改库存实时量和报表的整行完整性合同。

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
- 本段不完成整卡。STK-TC-019、AC-IQC-073、AC-QAP-047 的 PICK 与已拣后过期、既有 REBIND 参加口和失败保护归乙段，SHIP、CONSUME 的准确实物出腿、结果、权限和索引归丙段。两段分别继续覆盖 AC-IQC-071/072、AC-QAP-054/097 的相应动作。多根普通使用仍拒绝。同单多个采购根可共用库存行。免检货与待检货的库存行质量状态不同，实际收货拒绝合入同一行，混合来源按同料同批号、同一预留池的两个库位验证。对真实无法出具完整证据的库存行，池级合同仍答 UNKNOWN，不给该行编造部分可用总数。完整发运业务由 WP10-19 采用，领退料、实耗和反冲由 WP08-06 采用，完整重绑由 WP10-54 采用，暂存移动归 WP10-65。
- task-definitions.json:16654–16675、16730 仅有 WP08-13 直接依赖 WP10-66，承接重新预留。上述业务采用者不作为新增直接依赖。未改台账，不提前关闭原验收或后续卡。
