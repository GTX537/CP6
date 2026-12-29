# WP10-64 采购检验跨周期收件、应用与库存可用量

DEV-4，Main，分支 `codex/wp10-64`，派工基线 `95b60237911f9c565e57401f347b016e25e8a2de`。本轮定义取派工附件 PROPOSAL.md 第 448–635 行。原件只追加，保留原消息键、空请求体、历史回执和原切点。无迁移、生产授权、权限目录或路由变化。

## 入口、权限与锁序

下表各行按实际入口累加。在同一租户、环境、REAL 模式和调用主体下，访问的各模式均需 USAGE，表和视图需 SELECT，函数需 EXECUTE。行锁另需至少一列 UPDATE。定义者函数在其自身权限下取内部锁，调用者函数按当前角色检查。普通成员测试在隔离库给组配置跨域读权和函数执行权，不能据此认定生产最小组已验收。

|入口|业务授权、事务和对象|
|---|---|
|共同身份与披露|库存 query、检验 query、采购入库及原件披露、全部历史池和逐任务专业读权。读 public 的 Sys_Tenants、Sys_Users、Sys_Roles、Sys_UserRole、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm、Sys_Dept、T_Stock、T_StockTransaction，cp6_authentication_v1.identity_admission_revisions，cp6_scope_authorization_v1.environment。读围栏对 cp6_platform_admin_guard_v1.root 取 FOR SHARE。|
|收件及恢复探测|Serializable。未收件写入需 receipt.ingest 和 IN 写者。写前执行 cp6_authentication_v1.acquire()，内层 cp6_platform_admin_guard_v1.acquire() 读并 UPDATE root。读 cp6_wms_iqc_v1.tasks、observation_events、reassessments、dispositions、deliveries、effect_uses 和 cp6_main_owner_v1.operations。IN 和库存的两份收件在 operations 同事务 INSERT。authority_gate 调 before_change() 和前述两层 acquire()，延迟检查 command_complete()、availability_complete()、complete() 按 Owner 分支，见下方依据。原号恢复逐位重新授权并分别提交。|
|应用与补位|RC，锁定原主体，另需 source.resume。cp6_scope_authorization_v1.writers_ready() 核 pg_trigger，fences 取 FOR UPDATE。单笔采购前缀后一次收齐原地址和消息地址，IN 锁后再进工程、专业、目录 36、政策头 40、检验 Part 41。复核持锁集合、有效窗和前驱后 INSERT executions、aliases、outbox，真实应用另 INSERT cp6_quality_policy_v1.task_contexts、effect_uses 及 cp6_wms_iqc_v1.effect_uses。最后核原件、索引、终态和授权，外层一次提交。补位不得形成 Use。|
|库存地址预锁|public.T_Stock 取 SHARE ROW EXCLUSIVE，需 UPDATE。cp6_stock_posting_v1 的 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 均取 ROW EXCLUSIVE，隔离组以 INSERT 满足。按实际读上述账、pg_locks、pg_trigger、pg_proc、pg_class、pg_index、绑定及索引目录。咨询锁沿用既有事务和保存点登记。|
|采购及 IN|读 cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers、rates、tax_uses，cp6_pur_gr_v1.arrivals、receipts、slices、facts。committed_facts 内读 facts，committed_tuple 核提交。写准入先取订单咨询锁，hold_arrival、hold_receipt 由定义者分别锁 arrivals、receipts FOR UPDATE。读 cp6_inbound_receipt_v1.requests、facts、source_roots、source_ranges，预锁需 source_roots INSERT，hold_source 和 hold_request 由定义者锁来源及请求 FOR UPDATE。|
|专业与质量|按绑定及引用读 cp6_quality_policy_v1.revisions、source_originals、family_cuts、inspection_sources、inspection_adoptions、task_contexts、effect_uses。按工程依据调用 cp6_engineering_baseline_v1.hold_source，定义者取 SHARE NOWAIT，旧结构探测读 public.__EFMigrationsHistory。专业来源逐项核商业条件、技术、程序、资格、复核和复用。|
|可用量和切点|Serializable，同快照核全历史池、库存实物和控制范围、当前限制及其他四类原生头。读取上述库存原件。固定切点另读 cp6_stock_posting_v1.source_cuts，首次保存需 INSERT，重新披露已存切点时核历史任务和所有来源。实时投影不取得 RC 租约、不创建别名或应用。|
|条件来源|RFQ、PR、供应商、产品、单位、币种、财税、受控文件、工程产品、偏差和放行依订单与技术引用启用。采购单据和组咨询锁在 GR 前，PR 的 pr_hold_receipt_head、pr_receipt_site_for、pr_hold_receipt_grant、pr_access_for 由定义者执行 committed_tuple 并在相应 heads、access、shares 上 FOR SHARE。供应商需行锁权限，币种和未启用工程围栏的单位表需 SHARE 锁权限。详见下方逐表和内层函数依据。|

共同依赖、条件来源的逐表与函数清单沿用 [WP09-14 交付](../WP09-14/DELIVERY.md) 第 59–90 行。本卡仅消费已提交任务、批准、决定和两腿，未向这些表授写权。既有移动与整单作废拒绝不变。

可用量、创建和重读切点还经过 OperationsOwnerV1.cs 第 518–543 行的 LockGraph(false)。先锁业务表，再锁主数据表，均为 SHARE，隔离组按 GraphTableNames(db, Stock) 的实际结果取得 MAINTAIN。只有 SELECT 时会在第一张 M_Machine 失败。业务和主数据两行位于 public。

|锁组|实际关系|
|---|---|
|业务|M_Machine、T_Order、T_OrderDetail、T_OrderProcess、T_OrderMaterial、T_OrderProcessNote、T_WorkOrder、T_WorkOrderProcess、T_WorkOrderMaterial、T_OutboundOrder、T_OutboundOrderDetail、T_Stock、T_StockTransaction、T_WmsSequence、T_MesSequence、T_ShippingPackage、T_MaterialShortage、T_ProductionResult、T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_StockTake、T_StockTakeDetail、T_DefectRecord、T_QualityInspection、T_QualityInspectionItem、T_QcInspection、T_QcInspectionItem、T_MachineDowntime、T_OeeDaily|
|主数据|T_WmsRoleScope、T_Location、T_Warehouse、T_OutboundRoutingRule、T_ProductProcess、T_ProductMaterial、T_ProductMaster、M_GenericCode、M_DefectCategory、M_InspectionTemplate|
|技术原件|快照未启用工程写围栏，EngineeringBaselineSourceFenceV1.Lock 第 48–51 行由调用者取 SHARE 表锁。按引用在 cp6_engineering_revision_v1 锁 heads、working_versions，在 cp6_controlled_document_v1 锁 heads、versions、availability，在 cp6_engineering_product_v1 锁 heads、versions、mapping_heads、mapping_versions，在 cp6_quality_specification_v1 锁 heads、versions、controls、records，在 cp6_uom_profile_v1 锁 heads、versions、product_heads、product_versions。站点与供应商分别锁 public.Space_Site、public.T_WebBusinessPartner 及 cp6_physical_site_identity_v1、cp6_business_partner_identity_v1 的 heads、versions。文件内容锁 cp6_file_content_v1 的 contents、heads、events、draft_sets、draft_items、draft_bindings、dispositions、disposition_attempts、disposition_completions。隔离组逐表配置 MAINTAIN。|

## 使用合同和剩余出口

|消费方|接入方式和保留边界|
|---|---|
|WP07-07|按真实任务和 STOCK 消息调用 StockIqcApplicationV1.ReadAsync。已收、已应用、当前可用量与 GR 商业决定分别取证。历史 APPLIED 可以查回，不能据此认定当前可用。商业侧自行核 GR 原件、逐叶相关版本和两端到达顺序，不依赖库存先应用。|
|WP10-65|StockIqcChainV1.Resolve 供同连接、同租户、同环境的 Serializable 库存读快照逐根解析。Chain.Root、Latest、Tasks、Notices、History、Head 提供原叶、实际有序任务、实发流位和当前头。Scope.Leaf、Revision、Digest、Changes 保留原上界和逐叶更正依据。普通移动批量准备、映射、多池实物及写前最终准入由该卡负责，现有整单作废保护保留。|
|WP10-66|同一解析结果给出 Cut、Application、OriginalExtent、Effective、Canonical 和 Excluded()。仅 Current 才能继续核对选段、当前位置和其他限制。Missing 表示缺证，Unreadable 按原读门隐藏，Inactive 表示决定失效或专业拒绝，Unapplied 表示未收或未应用。不能把只读结果当作写入许可。预留、拣配、出库、消耗另行在各自入口复核当次动作地址与真实 Use。|
|WP09-15 及 WP14-04|复测和重评特例由 WP09-15 承接。跨业务采购、检验、商业和库存的组合联验由 WP14-04 经原依赖承接。两者都不构成本卡直接前置。|

旧 GET、ingest 和 resume 的任务、消息、空正文及原编号不变。PENDING_SOURCE 等待实物来源，GAP 允许按原链补位，RECEIVED 允许持 source.resume 续办。SUPERSEDED 不产生 ApplicationId、可用量或 Use。APPLIED_WITH_NONCURRENT_SUBJECTS 只把有效域缺失的实物算作非当前。重试、断线和提交未明均保留原消息号，先查回。不可读与不存在统一隐藏，不能据 404 推断未提交。没有新用户可编辑的请求、草稿、页面或编号。

## 交付范围

外部到货和作废依据、人员专业资格、规则、技术依据、其他四类限制、预留需求和消耗授权用隔离适配器提供。首轮观察由原观察内核写入，周期激活、审核、签发、两腿、库存接收和应用、切点及可用量通过真实产品路径。故障注入用于验证缺证、过期、回滚、提交丢确认和等待次序。未运行全量、生产最小组、真实外部专业来源、部署、发布、真实库迁移或 Actions。

## 验收与证据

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
