# WP10-64 采购检验跨周期收件、应用与库存可用量

DEV-4，Main，分支 `codex/wp10-64`，首轮基线 `95b60237911f9c565e57401f347b016e25e8a2de`。R1 从 `648769a70d269d999121594d0284d92fd187feb4` 开始，按 [WP10-64 正式定义](../../task-definitions.json) 保留原消息键、空请求体、历史回执和原切点。无迁移、生产授权、权限目录或路由变化。

## 入口、权限与锁序

以下按实际入口和分支叠加。所有访问均限当前租户、环境、REAL 模式和调用主体。下文每个直接访问的模式均需 USAGE，表、视图需 SELECT，函数需 EXECUTE。行锁还需对应表至少一列的 UPDATE。定义者函数由定义者持有内层权限，调用者函数逐层检查当前角色。业务动作、数据范围和数据库授权分别核验。隔离成员继承了较宽的跨域读权和函数执行权，未验证生产最小组。

### 按入口核对

|入口|认证、业务动作和读写条件|路径依据|
|---|---|---|
|收件 IngestAsync|Serializable，先经下方两层 acquire。按库存、历史池、任务、采购和已有结果逐一核权。未收时另核 wms-stock 的 receipt.ingest、wms-inbound-receipt 的 query 及采购原件。IN 原号未登记另核 wms-inbound-receipt 的 post。两份收件同事务写操作账，命中原件不重写。|StockIqcApplicationV1.cs 70–101，InboundReceiptProtocolV1.PurchaseQuality.cs 83–115、.Participant.cs 201–205，StockIqcStoreV1.cs 90–112|
|原号查询、恢复探测 ReadAsync、RecoverAsync、ResumeAsync|Serializable，先取认证根 FOR SHARE，与收件共用历史池、任务、采购披露和已有结果的检查，不取库存图锁。恢复 GAP 先核 wms-stock 的 source.resume，逐位按真实任务重走收件，遇 RECEIVED 再走应用。各消息位独立提交，已有终态只读。|StockIqcApplicationV1.cs 33–56、70–101，OperationsOwnerV1.cs 460–466|
|应用及补位 Apply|RC，取两层 acquire 及范围写租约，复核原主体、wms-stock 的 query 和 source.resume。先查终态，已提交则退回查询。新执行叠加历史池、采购锁、库存地址预锁、IN 锁、已过账原件、专业与质量准入。原地址和消息地址一次收齐，随后工程、专业、目录 36、政策头 40、检验 Part 41。复核持锁集合、有效窗和前驱，向 cp6_stock_posting_v1 的 executions、aliases、outbox INSERT。真实应用另向 cp6_quality_policy_v1 的 task_contexts、effect_uses 和 cp6_wms_iqc_v1.effect_uses INSERT。补位无 Use。外层终检后一次提交。|StockIqcApplicationV1.cs 104–155，IqcInspectionOwnerV1.Final.cs 26–68、152–159，IqcInspectionOwnerV1.Stock.cs 15–39，StockPostingSourceLedgerV1.cs 254–289|
|实时量 AvailabilityAsync|库存读事务，先核池及用途，取实物、控制区间和其他四类限制。待检根有收件时核历史池、任务、采购、已有结果。当前已应用决定另核已过账原件和质量快照，含 cp6_stock_return_v1.movement_sequences。无应用写入、无 RC 租约。|StockOperationsService.cs 25–48，StockAvailabilityV1.cs 56–100，StockIqcRestrictionsV1.ReadAsync，StockIqcChainV1.cs 53–96|
|首次捕获 CaptureSourceCutAsync|库存读事务，先核请求池再读 cp6_stock_posting_v1.source_cuts，带前切点时先过旧切点披露。新捕获读取库存流水及关联池、原生范围、根和有效时间，必需 cp6_stock_return_v1 的 USAGE 和 movement_sequences 的 SELECT。CURRENT 有用途时叠加实时量路径，按 Claim 读影响池、版本及余额。经同一披露门后对 source_cuts INSERT，冲突后只重放。|StockOperationsService.SourceCut.cs 104–147，StockCommittedCutV1.cs 65–76，StockSourceFactsV1.cs 25–68、97–177、192–249|
|重读、同号重放、精确读取与导出|库存读事务。按租户、主体和原号读 source_cuts，重验锚点、原池、用途、价格字段、流水及各原生来源的当前披露权。检验来源另核对应库存根的全部历史池与历史任务。在冲突、游标和向量判定前核披露，提交前再核一次。无需重取当前资格、已过账 IN 或重新执行首次捕获的两处流水序列查询。|StockOperationsService.SourceCut.cs 53–89、157–210，StockSourceCutStoreV1.cs 24–42，StockIqcRestrictionsV1.CanDiscloseAsync，StockIqcStoreV1.cs 203–217|

### 逐表、函数和锁

|适用条件|权限和调用链|
|---|---|
|六个入口的身份与范围|并入 [WP04-42「身份与范围」](../WP04-42/DELIVERY.md#身份与范围) 第 45–48 行。public 的 Sys_Users、Sys_Tenants、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_RoleMenus、Sys_Menus、Sys_MenuAction、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope 及 cp6_authentication_v1.identity_admission_revisions。库存及独立对象范围 2–4 加 cp6_operations_owner_v1.department_mappings。核 wms-stock 的 query、各来源菜单、对象范围和字段，带价格的原切点需 UnitPrice 读权。|
|认证根和库存读事务|探测用 cp6_platform_admin_guard_v1.root 的 SELECT 和 FOR SHARE 行锁权限。两层 acquire 指 cp6_authentication_v1.acquire() 调 cp6_platform_admin_guard_v1.acquire()，需两个模式 USAGE、两个函数 EXECUTE、root 的 SELECT 和 UPDATE(revision)。实时量、首次捕获及重读各分支均走此默认认证门，再取下表 LockGraph(false) 的两组 SHARE 锁。本卡原生质量读取为 Serializable。见 OperationsOwnerV1.cs 216–226、278–292 和 StockOperationsService.SourceCut.cs 213–223。|
|历史池、实物与控制|收件、查询、恢复、应用、实时量、捕获和历史披露按根读 cp6_stock_posting_v1 的 pool_writes、legs、root_legs、executions。存在历史池时 SELECT public 的 T_Stock、T_Location、T_Warehouse，非管理员另读 T_WmsRoleScope。见 StockQuantityControlV1.cs 87–95 和 OperationsAccessV1.TransferRequest.cs 34–41。读实物、待检标识和控制区间另按路径读 T_StockTransaction、cp6_stock_posting_v1 的 results、line_effects、control_ranges、action_results、claim_spends，捕获根原件读 root_identities。库存流水范围见 OperationsAccessV1.Inventory.cs 61–77，Claim 见 StockControlRangesV1、StockClaimBalanceV1。|
|任务、收件和已有结果|检验历史核 wms-qc-inspection 的 query、任务范围和逐任务专业读权，读 cp6_wms_iqc_v1 的 tasks、observation_events、dispositions，后继回看 reassessments。消息链和两腿读 deliveries。收件及当前链读 cp6_main_owner_v1.operations。已有结果及前驱还读 cp6_stock_posting_v1 的 executions、outbox、aliases，以及 cp6_wms_iqc_v1 和 cp6_quality_policy_v1 各自的 effect_uses。见 IqcInspectionOwnerV1.cs 183–226、.Stock.cs 41–52，StockIqcChainV1.cs 141–210。|
|新写操作账|IN 与库存按需对 cp6_main_owner_v1.operations INSERT。authority_gate 触发 cp6_authentication_v1.before_change() 和两层 acquire。延迟函数 cp6_location_rule_review_control_v1.command_complete()、cp6_controlled_document_v1.availability_complete()、cp6_requirement_impact_v1.complete() 按 Owner 分支，不向这些模块写业务行。见 MainOwnerOperationJournalV1.cs 36–84。|
|采购披露和锁|pur-gr 的 query，pur-po 的 query、source.read、commercial.read 和 Source、Commercial、Result 字段读权，核站点、到货及更正依据。读 cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers、rates、tax_uses，cp6_pur_gr_v1 的 arrivals、receipts、facts、按映射读 slices，cp6_scope_authorization_v1.environment。cp6_pur_gr_v1.committed_facts 内读 facts，committed_tuple 核提交。写准入先取订单咨询锁，hold_arrival、hold_receipt 由定义者分别锁 arrivals、receipts FOR UPDATE。|
|库存地址预锁|public.T_Stock 取 SHARE ROW EXCLUSIVE，需 UPDATE。cp6_stock_posting_v1 的 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 均取 ROW EXCLUSIVE，隔离组以 INSERT 满足。读 pg_locks、pg_database、pg_trigger、pg_proc、pg_class、pg_index、pg_attribute、pg_namespace，按名核绑定需 cp6_rma_formal_v1、cp6_stock_move_v1、cp6_stock_ordinary_authority_v1、cp6_storage_core、cp6_warehouse_draft_v1、cp6_stock_creation_writer_v2 的 USAGE。咨询锁按事务和保存点登记。表锁不表示实际写入全部表。|
|IN 请求及锁|核 wms-inbound-receipt 的 query。读 cp6_inbound_receipt_v1 的 requests、facts，按来源及范围检查读 source_roots、source_ranges。应用预锁需 source_roots INSERT，hold_source 和 hold_request 由定义者锁来源及请求 FOR UPDATE。初检和后继入口见 InboundReceiptProtocolV1.PurchaseAdmission.cs 9–36、.PurchaseQuality.cs 31–64。|
|已过账 IN 的单据范围|有 ReceiptNo 时 SELECT public 的 T_InboundReceipt、T_InboundOrder、T_WorkOrder。本人范围或非管理员另读 T_InboundReceiptDetail。非管理员还按仓库、库区核 T_WmsRoleScope、T_Location。范围 2–4 另需 cp6_rma_formal_v1、cp6_order_owner_v1 的 USAGE，SELECT cp6_rma_formal_v1.inbound_receipt_sources、cp6_order_owner_v1.department_mappings 及 public 的 Sys_Dept、T_Order、T_OutboundOrder，非管理员加 T_OutboundOrderDetail。见 InboundReceiptProtocolV1.cs 152–168，OperationsAccessV1.ProductionInbound.cs 52–78，OperationsAccessV1.cs 81–82、107–130，OrderDepartmentScopeV1.cs 21–65。|
|已过账 IN 的库存原件|初检应用、后继应用、补位及已应用后的实时量和新切点核原计划，读 cp6_stock_posting_v1 的 results、aliases、executions、按来源读 source_uses，核原库位、预期池、结果池及 T_StockTransaction。成功的 STK-QUANTITY-SOURCE/1 必须有 cp6_stock_return_v1 模式 USAGE 及 cp6_stock_return_v1.movement_sequences 的 SELECT。含非分组 CapacityTransitions 时另需 cp6_capacity_v1 模式 USAGE 和 cp6_capacity_v1.operations 的 SELECT，并逐库位核范围。分组原件按组调用 CapacityOccupancyStoreV1.Group.cs 664–680，也读该表。均不需容量写入。见 StockMovementService.SourcePosting.cs 55–108、125–143、308–320，StockPostingDisclosureV1.cs 16–71，StockMovementSequenceV1.cs 19–25。|
|范围、专业和质量|应用写租约与当前质量快照均核 mes-quality-inspection 的 query，执行 cp6_scope_authorization_v1.writers_ready()，内读 pg_trigger，SELECT 该模式 environment、fences。仅 RC 租约对 fences 取 FOR UPDATE，需要该表行锁权限。见 ScopeAuthorizationFenceV1.cs 52–96，OperationsAccessV1.Inventory.cs 16–27，QualityPolicyOwnerV1.PurchaseAdmission.cs 151–178。按绑定读 cp6_quality_policy_v1 的 revisions、source_originals、family_cuts、inspection_sources、inspection_adoptions、task_contexts、effect_uses。按工程依据执行 cp6_engineering_baseline_v1.hold_source，定义者取 SHARE NOWAIT，旧结构探测读 public.__EFMigrationsHistory。专业来源逐项核商业条件、技术、程序、资格、复核和复用。实时量和带用途捕获还核用途许可、召回、盘点、技术和库位限制的完整来源与当前披露，重读按已存来源再次核权。|
|条件来源|RFQ、PR、供应商、产品、单位、币种、财税、受控文件、工程产品、偏差和放行按订单与技术引用启用。采购单据和组咨询锁在 GR 前，PR 的 pr_hold_receipt_head、pr_receipt_site_for、pr_hold_receipt_grant、pr_access_for 由定义者执行 committed_tuple 并在相应 pr_heads、pr_access、pr_shares 上 FOR SHARE。供应商需行锁权限，币种和未启用工程围栏的单位表需 SHARE 锁权限。税码使用回执也可触发两层 acquire。|

本清单同时引用 [WP09-14 交付](../WP09-14/DELIVERY.md) 第 59–90 行的逐表、内层函数、模式与锁权限，按本表实际触达的读写路径取用。本卡只消费已提交任务、批准、决定和两腿，不新增授权。既有移动与整单作废拒绝不变。

可用量、创建和重读切点还经过 OperationsOwnerV1.cs 第 518–543 行的 LockGraph(false)。先锁业务表，再锁主数据表，均为 SHARE，隔离组按 GraphTableNames(db, Stock) 的实际结果取得 MAINTAIN。只有 SELECT 时会在第一张 M_Machine 失败。业务和主数据两行位于 public。

|锁组|实际关系|
|---|---|
|业务|M_Machine、T_Order、T_OrderDetail、T_OrderProcess、T_OrderMaterial、T_OrderProcessNote、T_WorkOrder、T_WorkOrderProcess、T_WorkOrderMaterial、T_OutboundOrder、T_OutboundOrderDetail、T_Stock、T_StockTransaction、T_WmsSequence、T_MesSequence、T_ShippingPackage、T_MaterialShortage、T_ProductionResult、T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_StockTake、T_StockTakeDetail、T_DefectRecord、T_QualityInspection、T_QualityInspectionItem、T_QcInspection、T_QcInspectionItem、T_MachineDowntime、T_OeeDaily|
|主数据|T_WmsRoleScope、T_Location、T_Warehouse、T_OutboundRoutingRule、T_ProductProcess、T_ProductMaterial、T_ProductMaster、M_GenericCode、M_DefectCategory、M_InspectionTemplate|
|技术原件|快照未启用工程写围栏，EngineeringBaselineSourceFenceV1.Lock 第 48–51 行由调用者取 SHARE 表锁。按引用在 cp6_engineering_revision_v1 锁 heads、working_versions，在 cp6_controlled_document_v1 锁 heads、versions、availability，在 cp6_engineering_product_v1 锁 heads、versions、mapping_heads、mapping_versions，在 cp6_quality_specification_v1 锁 heads、versions、controls、records，在 cp6_uom_profile_v1 锁 heads、versions、product_heads、product_versions。站点与供应商分别锁 public.Space_Site、public.T_WebBusinessPartner 及 cp6_physical_site_identity_v1、cp6_business_partner_identity_v1 的 heads、versions。文件内容锁 cp6_file_content_v1 的 contents、heads、events、draft_sets、draft_items、draft_bindings、dispositions、disposition_attempts、disposition_completions。隔离组逐表配置 MAINTAIN。|

## 使用合同和剩余出口

调用 StockIqcChainV1.Resolve 前，调用方必须先在同一租户和提交切点证明目标是真实待检采购根，并核对当前可读范围。StockIqcRestrictionsV1.ReadAsync 从实物位置取根，再与 PendingPurchaseRoots 核对。零收件时 Resolve 可直接返回 Unapplied（未应用），这个结果不能证明根存在、可读或可写。

重评批准原件、快照、复用规则及批准人都匹配后，REASSESS_VERIFY 明确拒绝会使决定 Inactive（已失效）。实时量与新切点按整叶在库实物阻断，可新占为 0。依据不全或不匹配时按 Missing 处理，可用量为 UNKNOWN，数量留空。无读权时隐藏。固定切点只复核披露权，按历史任务取库存根并在当前已提交快照补查同根历史池，不重新计算已存数量、限制或摘要。恢复范围后可按原号重读。

|消费方|接入方式和保留边界|
|---|---|
|WP07-07|按真实任务和 STOCK 消息调用 StockIqcApplicationV1.ReadAsync。已收、已应用、当前可用量与 GR 商业决定分别取证。历史 APPLIED 可以查回，不能据此认定当前可用。商业侧自行核 GR 原件、逐叶相关版本和两端到达顺序，不依赖库存先应用。|
|WP10-65|StockIqcChainV1.Resolve 供同连接、同租户、同环境的 Serializable 库存读快照逐根解析。Chain.Root、Latest、Tasks、Notices、History、Head 提供原叶、实际有序任务、实发流位和当前头。Scope.Leaf、Revision、Digest、Changes 保留原上界和逐叶更正依据。普通移动批量准备、映射、多池实物及写前最终准入由该卡负责，现有整单作废保护保留。|
|WP10-66|同一解析结果给出 Cut、Application、OriginalExtent、Effective、Canonical 和 Excluded()。仅 Current 才能继续核对选段、当前位置和其他限制。Missing 表示缺证，Unreadable 按原读门隐藏，Inactive 表示决定失效或专业拒绝，Unapplied 表示未收或未应用。不能把只读结果当作写入许可。预留、拣配、出库、消耗另行在各自入口复核当次动作地址与真实 Use。|
|WP09-15 及 WP14-04|复测和重评特例由 WP09-15 承接。跨业务采购、检验、商业和库存的组合联验由 WP14-04 经原依赖承接。两者都不构成本卡直接前置。|

旧 GET、ingest 和 resume 的任务、消息、空正文及原编号不变。PENDING_SOURCE 等待实物来源，GAP 允许按原链补位，RECEIVED 允许持 source.resume 续办。SUPERSEDED 不产生 ApplicationId、可用量或 Use。APPLIED_WITH_NONCURRENT_SUBJECTS 只把有效域缺失的实物算作非当前。重试、断线和提交未明均保留原消息号，先查回。不可读与不存在统一隐藏，不能据 404 推断未提交。没有新用户可编辑的请求、草稿、页面或编号。

## 交付范围

外部到货和作废依据、人员专业资格、规则、技术依据、其他四类限制、预留需求和消耗授权用隔离适配器提供。首轮观察由原观察内核写入，周期激活、审核、签发、两腿、库存接收和应用、切点及可用量通过真实产品路径。故障注入用于验证缺证、过期、回滚、提交丢确认和等待次序。未运行全量、生产最小组、真实外部专业来源、部署、发布、真实库迁移或 Actions。

## 第一轮返工验收

证据根为 `D:/CP6-test-artifacts/WP10-64/r1-20261229T085630Z/`。两次十项目 Release 构建均为 /m:2、0 错误、318 条警告。red、green 分别为改动前后两项新增用例，使用相同测试源码和本机 PostgreSQL 18 隔离库。下表红态行号指 StockIqcCycleProjectionPostgreSqlTests.cs。原件见各组 results/p*.trx 和 logs/p*.test.log。

|验收项|原行为与复验结果|
|---|---|
|AC-IQC-074、075，历史库位撤权|Wp1064_history_cut 从同一根分两笔普通移动到 B、C，两笔终态不同。B 有 4 件，召回限制 1 件，可新占 3。只保留原位和 B 的范围时，red 第 78 行重读仍成功。green 中实时量、重读、同号重放、导出、同号改页大小均与缺切点的 404 响应同体。按 MVC 错误过滤器序列化后逐字节比较。恢复范围后重读和重放的全部事实、内容摘要、页面摘要及导出文本均保持原值。|
|AC-IQC-042、067、071，重评拒绝与缺证|Wp1064_reassessment_denial 用真实 P80 应用。隔离专业来源只拒绝 REASSESS_VERIFY，red 第 114 行得到 UNKNOWN。green 实时量和新切点均为 COMPLETE，实物 100 全部阻断，可新占 0。旧切点仍为 70。复用规则不匹配时未知，专业读权撤回时隐藏，恢复后实时量为 70，拒绝时保存的切点仍保留原摘要。|
|原号、历史切点与普通成员|cycle 的 Wp1064_sequential、Wp1064_member 均通过。按原号重读四份切点，可新占依次为 90、60、40、35，摘要逐份不变。普通组成员收件、恢复、应用、查询、捕获与重读后，撤组失权。|
|预留、发料与可用量|availability 的 Wp1046_ordinary_reservation、Wp1046_current_purchase_basis、StockAvailability_union 均通过。恢复预留和发料各自的单池及版本解析断言，另核池编号一致、发料版本递增。采购依据不符时不出数，旧切点保持原值。限制并集在释放提交前可新占 43，提交后 53。|

verified.txt 汇总 7 个独立用例，修正后全部通过，修正前 2 次预期失败，0 跳过。修正后构建前后及测试后核对变更源码，测试前后核对 Core、Tests、WebApi、Persistence.PostgreSql 程序集，输入一致。未重复运行同输入已通过项。

移动的仓库、路线、隔离及放行依据和其他四类限制由隔离适配器提供。普通移动、库存查询、捕获和披露使用产品路径。权限清单按源码逐入口复核，未用最小权限部署组逐表撤权，未测网络耗时或生产旧库。普通移动的写准入未改。

## 首轮验收与证据

基线登记后，本机 origin/main 更新到 `63ffc2e6a1b7b6e8fc2818f8faabac4262cbcbae`（#1576）。正式定义与派工附件的依赖、范围、路径、正反验收、资源和前置绑定相同。该登记只触及 12 个文档路径，无本卡交集。正式定义正反各两条复合项，按派工要求拆成下表三正三反。实际直接消费者为 WP07-07、WP10-65、WP10-66。

所有用例在本机 PostgreSQL 18 隔离库运行。证据根 `D:/CP6-test-artifacts/WP10-64/exec-20261229T062928Z/`。原始结果位于 `组名/results/p*.trx`，对应日志在 `组名/logs/p*.test.log`，部分组分两个分区。下表给出唯一用例前缀，cases.txt 列出完整用例名。steps.txt 保存命令和返回码，lock-times.txt 只列本卡取锁与释放。十项目构建使用 WP1064.slnx，Release、/m:2。测试每组单独排锁、--no-build、--jobs 1、900 秒，端口 55952–55999。

|验收|结果和实测路径|
|---|---|
|正一，STK-REV1-TC-018、AC-IQC-106/107|p80-member 的 Wp1064_P80 通过。新决定先收为 GAP，按原任务回补旧位，旧位无应用编号和 Use。middle 的 Wp1064_unsigned、Wp1064_positions 均通过。未签发周期不占位，撤回占位，顺序 1、3、2 可恢复，旧 APPLIED 不被改写。|
|正二，GR-AC097/098、AC-IQC-042|projection 的 Wp1064_sequential 通过。初检 90/10，合格段预留 30，排除 [20,40) 后有效 80，再排除 [50,55) 后 65/10。四个切点可新占 90、60、40、35，重放逐份摘要与数量一致。无预留 P80 可用 70，实物 100，质量应用物理增量 0。|
|正三，AC-IQC-069、STK-REV1-TC-024|projection 的 Wp1064_issued 通过。原号先发走 20，当前有效 60，非当前 20，洞内仍在库 20 被阻断，另预留 30，可新占 20，实物 80。member-leaves 的 Wp1064_only_D 通过，C 叶原包未变，D 叶单独接续，按实际池核算，同池期望 88，分池时 C 所在池期望 39。原 Hold [0,25) 与已发 20 的交集见 originals 的 Wp1046_gap 和下方真实领用回归。|
|反一，AC-IQC-067/071/074|checks 的 Wp1064_pending_source 通过。隔离连接隐藏真实前驱时拒绝收件，隐藏实物位置时 PENDING_SOURCE，恢复可见后 GAP。同事务暂存批准不能自证，双连接同号重试只生效一次。p80-member 的 Wp1064_P80 拒绝旧切点。middle 验证只重开不补替代、收件权不能代替续办权。|
|反二，AC-IQC-038/075|member-leaves 的 Wp1064_rejects 通过。取真实原件后分别替换根、收货、Part、族、前驱、Owner、版本及摘要，拒绝断链、重复位、越界、重叠位置、分区重叠和跨洞。大写来源 UUID 按值匹配。checks 的 Wp1064_member 从普通组成员进入，完成收件、补位、应用、查询、固定切点和查回，撤组后与缺键均为 404 且正文同体。|
|反三，STK-COR-AC-03|race 两例通过。两连接以 pg_blocking_pids 核实实际等待。应用先提交保留一份历史结果，更正先提交则原位仍是 RECEIVED，没有 Use。projection 的 Wp1064_sequential 验证周期过期、第二份索引失败整笔回滚、40001 整笔重试及确认丢失后原号恢复。|

### 构建、失败及复验

- build-red 编译通过。red 的单例在 StockIqcApplicationV1.cs 原第 38 行用新任务找旧消息，返回 404。
- build-green 编译通过。chain 的错链探针通过，P80 已完成应用，但读取摘要时状态枚举触发 JSON_NUMBER_FORBIDDEN。改用状态名称编码，不改原编码器。build-fix1 编译通过，p80-member 中 P80 全链通过。取锁前追加大写 UUID 和过期断言，sources-fix1-queued.txt 与 sources-fix1.txt 相同。
- p80-member 的普通组首次因 M_Machine 缺 SHARE 表锁权限失败，补 GraphTableNames 对应的隔离组 MAINTAIN。build-member 后 member-leaves 的两叶、大写标识及错链通过，普通组在未启用工程写围栏的快照路径缺工程版本 heads 表锁权限。补上表的技术原件锁权限，同时加入缺件、暂存批准和并发重试用例。build-checks 后 checks 两项通过。
- 上述五次构建均 0 错误。前三次各 318 条警告，后两次增量构建各 241 条警告。无编译错误重编，隔离角色配置纠错重编两次。binaries-fix1.txt、binaries-member.txt、binaries-checks.txt 中 Core、WebApi 和 Persistence.PostgreSql 一致，仅测试程序集变化，未重跑同输入已通过用例。缺件、时钟、暂存批准、第二写、提交回包和竞争次序由隔离连接注入，未对已有决定或执行结果做更新。
- originals 的 Wp1046_savepoint、Wp1046_gap、Wp1046_real_leaf、Wp1046_stale_approval 四条通过，包含同根两序锁计数、保存点重取、自写与旧提交切点、跨租户及撤权、同任务更正和撤回、历史查询与真实双索引。
- availability 的 Wp1046_ordinary_reservation、Wp1046_current_purchase、StockAvailability_union 三条通过。真实库存消耗后再应用 Hold [0,25)，当前 5、非当前 20，物理数量保持 80。覆盖已提交预留与限制并集、撤回前后保护、现行采购依据和历史切点隔离。
- issuance 的 Wp0914_P80、WP1061_ReceivedOnlyOwnApplicationLocksAndEngineeringControl 两条通过。检验新周期仍走原激活与独立审核，移动的仅接收、自写和工程限制保护未放宽。
- verified.txt 按 TRX 汇总 20 个独立用例，新增 11、回归 9，均有通过证据，0 跳过。25 次执行中 21 次通过、4 次失败，失败均已按上述原因修正并定向复验。错链用例补入大写 UUID 后重新验证。sources-checks.txt 与 sources-candidate.txt 的 21 个源码摘要一致，binaries-checks.txt 与 binaries-candidate.txt 一致。权限目录无变化，未运行目录门禁。
