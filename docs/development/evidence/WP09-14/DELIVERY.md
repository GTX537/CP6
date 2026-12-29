# WP09-14 同叶检验新周期及完整后继决定

在 Main 的 codex/wp09-14 上从 0494eab1d3e871e4abbc3867993ac8d7b655fed5 开始。DEV-2 只处理同一实收叶的专业重检，沿用原采购许可、入库请求、库存实物根和原映射。没有创建新收货、过账、商业验收或生产授权。

## 业务入口和版本

- 在 /api/wms/qc-inspection/purchase/v1/tasks/{task}/cycles 提交 I49，task 是已重开的前驱任务。请求带标准小写 D 形 Idempotency-Key、批准版 If-Match，以及 revision、contentDigest 两个字段。POST 同路径的 /check 以同键同体核对。GET /api/wms/qc-inspection/purchase/v1/operations/{key} 走既有历史披露门。沿用检验 query、add、edit、judge，路由按 HTTP 动词和模板进 OwnerPermissionRoutes。
- I49 在原 Part 上只追加一次新任务。任务保存根、周期数、准确前驱批准、已生效的范围及头摘要、旧决定和每个沿用槽的原观察。新旧槽按批准对应，样本、测量引用、原时间、复核和历史失败保持原值。按 QA-IQC-01.md 第 46 行，同周期同成员同测点的多特性共用一个样本。部分沿用时，待测特性可使用该样本，读数、测量号和复核仍需新建。没有沿用样本的位置须实际采样。原任务表已有租户、环境、收货、Part、周期唯一键。并发同批批准以同一个已提交新任务答复，每个受理的原编号只记自己的结果。
- I15/I16 重新采样、测量、独立复核并提交完整快照。新任务的观察头从 1 起。旧任务的修订和 REOPEN 只校验前驱。I19 至 I22 独立冻结、复核、决定。处置事件修订按任务计，原决定消息按族和 InspectionSource 连续计。首包仅 FULL_SNAPSHOT，保留替代关系，双路使用同一份语义和不同消息号。
- 原版 ScopeProof 随决定查询，按消息号查回 GR 和 Stock 原信封。GR 外层绑定原行和当前有效范围，Stock 使用映射反投影后的局部半开段。数量 80 不替代坐标上界 100。原任务、原包、原范围和已提交影响保持可读。再次作废按最新已提交周期推进，前一周期没有恢复效力。
- 只在来源、权属、期限、方法、逐槽批准、任务头、结果和义务均符合时推进。签发事务写目录、决定、双路信封、原命令与审计，终检复读当前目录、决定和每腿字节。原键只认已提交结果。确认回滚的 40001、40P01 最多三次整笔尝试，提交应答未明只查原编号。

### 首次签发前再次作废

同叶第二轮已激活、尚未签发时，新的来源更正先重开第二轮。以第二轮任务号取新选项、逐槽独立批准并激活第三轮。重评同时核对两组原件。

1. 当前被重开的任务提供最新更正、范围、目录、任务与业务结果头及观察快照。已有的可用测量按本次获批清单逐槽沿用，待测位置不得从更早的已签发快照补读数。未完成的任务无需伪造一次提交。保留范围内的失败仍受原有失败保留门约束。
2. 最近一次真实签发的任务由周期所载前驱决定号定位。核对同根同叶、实物和入库引用、族、已提交决定、当时提交的完整快照及两路原包。分属两个任务时，批准依据另含 issuedTask，记录实际签发任务号、任务修订、处置修订、业务结果头、重开号及快照摘要。两组头都在同一 Part 锁后和提交前再核。

第三轮签发的首包覆盖 [0,20) 与 [45,100)，65 件接受、10 件拒绝。流位置从第一轮的 1 接到 2。第二轮保留原任务、观察、失败和重开记录，零决定、零信封。原有按周期的唯一键允许同叶继续追加，最新已提交任务、批准和 Part 锁共同排除重复激活。决定号唯一索引继续按租户与环境定位真实原件，不需放宽约束。

只改 C 时，D 采用最后一次实际改变 D 的收货版本、标签和该版为止的原件摘要，槽号也固定到该版。整单读权、连续修订、每次更正凭据、范围收缩和完整性仍逐版核到最新，提交前同样复读。这样不需要重签未变叶的批准，也不会漏掉 D 自己的新更正。普通收货及库存移动的整单校验保持原样。

### 业务结果头与事件修订

按 QA-IQC-01.md 第 67、102、144 行，ResultSetHead 以任务为边界，从 1 起，每次已提交的 REOPEN 加 1。ResultRevision 仍是同一任务处置事件的序号，观察事件修订和消息位置各有自己的计数。下表是 D 例的实际口径。

|任务及事件|ResultRevision|ResultSetHead|已签发消息序号|
|---|---:|---:|---|
|T-D 冻结、批准、签发|1、2、3|均为 1|签发后为 1|
|T-D 来源更正并重开|4|2|保留历史 1|
|T-D2 激活、采集、复核及提交|0|1|尚未签发|
|T-D2 冻结、批准、签发|1、2、3|均为 1|签发后为 2|

旧任务号和旧业务头进入重评依据摘要，I49 及后续每次使用批准都重算。新处置包以新任务号及自己的业务头冻结，复核和签发比较准确值。两腿的 basisRef 绑定处置包摘要，决定引用绑定包与审核原件，流序号不充当结果头。旧包和旧重评原件的可选字段缺省时按旧编码查回，不回写。旧批准如果与当前完整依据不一致，须重新制单批准。

## 事务与权限

写入口沿用 Scope/IAM、PO、适用的 RFQ、PR、到货、GR、库存地址、IN 来源与请求、工程和专业证据、目录 36、政策头 40、任务 41。观察更正和签发直接预取目录写锁。源更正在采购根下同向持 36、40、41，不在任务锁后回取采购前缀。原任务与后继共用 Part 锁登记。批准和来源只读已提交原件。最终授权之后按同一数据库时点核商业与专业范围的交集。

前滚迁移 20270104110000_PurchaseInspectionSuccessorCycleV1 仅在既有 IQC 表增加后继原件约束和决定唯一索引。Core 身份目录同步，旧行不改写，无新增表、函数、触发器或 GRANT。部署前由本机主总控核对真实组权限，本卡没有读取生产授权。

### 普通组部署核对

按下表叠加各路径的共同依赖。所有被访问模式均需 USAGE，读取表或视图需 SELECT，直接调用的函数需 EXECUTE。行锁另需相应表至少一列的 UPDATE。SECURITY INVOKER 函数按调用者核内层权限，SECURITY DEFINER 内的表锁、行锁及函数由定义者代持。触发器由 PostgreSQL 调用，运行角色仍须能执行触发函数以内调用者身份访问的操作。本卡未授权。隔离库组对多个模式有宽读权和执行权，仅验证继承、提交与撤组。**部署前必须在全量迁移的隔离库用拟部署的最小权限组，从入口前切换为仅继承该组的成员，逐条跑到提交、查回、撤组失权后再放行。** 还要分别覆盖实际启用的 PR、RFQ、工程和专业来源。

|共同依赖|表、函数和锁|适用条件与代码依据|
|---|---|---|
|身份与读围栏|读 public 下的 Sys_Tenants、Sys_Users、Sys_Roles、Sys_UserRole、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm、Sys_Dept，及 cp6_authentication_v1.identity_admission_revisions。历史及写前原键探测对 cp6_platform_admin_guard_v1.root 取 FOR SHARE。|OperationsOwnerV1.cs 第 80–99、150–185、444–447 行，PostgreSqlPermissionReader、CurrentFieldPermissionSourceReaderV1、PostgreSqlOrganizationV1。按实际部门范围、菜单、字段和来源复查。|
|身份与写围栏|执行 cp6_authentication_v1.acquire() 及内层 cp6_platform_admin_guard_v1.acquire()，后者实际读并 UPDATE root.revision。IQC 读写租约还执行 cp6_scope_authorization_v1.writers_ready()，读该模式 environment、fences，对 fences 取 FOR UPDATE。writers_ready 读 pg_trigger 校验已启用的权限写围栏。|ScopeAuthorizationFenceV1.cs 第 52–96 行，AuthenticationPolicyGuardPostgreSqlV1.cs 第 10–17 行，PlatformAdminGuardPostgreSqlV1.cs 第 16–24 行。原键历史读只取读围栏。GR 更正走独立 Serializable 写围栏。|
|采购披露|读 cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers，按订单来源和税费证据读 rates、tax_uses。读 cp6_pur_gr_v1 的 arrivals、receipts、facts，按原行映射读 slices。执行该模式 committed_facts(uuid,uuid,pg_snapshot) 和 committed_tuple(xid)，前者以调用者权限读 facts，后者核事务可见性。读 cp6_scope_authorization_v1.environment。|GoodsReceiptProviderV1.cs 第 154–169、230–247 行，GoodsReceiptStoreV1.cs 第 35–86 行，PurchaseOrderCommercialOwner.Receipt.cs 第 115–179、193–249 行。历史读取也须按 PO、到货、收货和更正原件过披露门。|
|采购锁及条件来源|订单根取事务咨询锁。RFQ 来源按单据和组加咨询锁，读 cp6_rfq_v1 的 rfqs、basis_groups、records、states、edits、links、claim_bindings、site_access、source_versions、source_readers。直接或经 RFQ 有 PR 时，按原件读 cp6_main_owner_v1 的 pr_heads、pr_shares、pr_claims、pr_revisions、pr_lines、pr_assignments、pr_slots、pr_roots，按登记来源执行 pr_registry_for。执行 pr_hold_receipt_head(uuid,uuid)、pr_receipt_site_for(uuid,uuid,text,text,boolean)、pr_hold_receipt_grant(uuid,uuid)，由定义者执行 committed_tuple 并在 pr_heads、pr_access（锁定参数为真）、pr_shares 取 FOR SHARE。执行 cp6_pur_gr_v1.hold_arrival(uuid,uuid)、hold_receipt(uuid,uuid)，定义者在 arrivals、receipts 取 FOR UPDATE。|PurchaseOrderCommercialOwner.Receipt.cs 第 44–45、115–125 行，RfqRevisionOwner.Store.cs 第 246–261 行，PurchaseRequestSourceOwner.Queries.cs 第 288–311 行，20261210090000 迁移第 12–36 行。更正的 HoldRoots 只锁 PO、到货和收货。普通查回不取上述准入锁。|
|库存地址及入库|读 cp6_inbound_receipt_v1 的 requests、facts、source_roots，校验来源区间时读 source_ranges。对 source_roots 需 INSERT，即使命中 ON CONFLICT。执行 hold_source(uuid,text)、hold_request(uuid,uuid)，由定义者对 source_roots、requests 取 FOR UPDATE。库存原件按链读 cp6_stock_posting_v1 的 executions、results、aliases、source_uses、command_keys 及适用的 legs、root_legs、root_identities、pool_writes。|InboundReceiptProtocolV1.PurchaseQuality.cs 第 31–62 行，InboundReceiptStoreV1.cs 第 123–149 行。只读重评选项走 HasSources，不登记别名、不取下行写表锁。|
|库存预取表锁|public."T_Stock" 取 SHARE ROW EXCLUSIVE，核 UPDATE。cp6_stock_posting_v1 的 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 全部取 ROW EXCLUSIVE，隔离组以各表 INSERT 满足。核 pg_locks、pg_trigger、pg_proc、pg_class、pg_index 及绑定和索引目录可见性。|StockMoveLockPlanV1.cs 第 33–36 行，StockProfileExecutorV1.Posting.cs 第 11–12、104–165 行。仅地址预取和原件复读，六条路径都不实际改 T_Stock 或这 15 张过账表。不能仅授 SELECT 取这些锁。|
|工程、专业与目录|工程围栏启用且触达对应来源时执行 cp6_engineering_baseline_v1.hold_source(text)，定义者对对应来源保护表取 SHARE NOWAIT。旧结构探测读 public."__EFMigrationsHistory"。专业适配器按实际来源需有商业依据、技术绑定、方法、设备、复核、资格和复用规则原件读权。读 cp6_quality_policy_v1 的 revisions、source_originals、family_cuts，按引用核 inspection_sources、inspection_adoptions、task_contexts、effect_uses。|EngineeringBaselineSourceFenceV1.cs 第 19–45 行，20261130090000 迁移第 72–86 行，QualityPolicyOwnerV1.Reassessment.cs 第 30–94 行。专业模拟源不能证明生产适配器私有表的权限。目录 36、政策头 40、同 Part 41 用事务咨询锁，不对业务原件做 UPDATE。|
|检验与命令|读 cp6_wms_iqc_v1 的 tasks、observation_events、reassessments、dispositions、deliveries，按影响及用途读 impacts、effect_uses。读 cp6_main_owner_v1.operations，IQC 正式受理另需 INSERT，结果、对象和审计同一行。authority_gate 触发 cp6_authentication_v1.before_change()，内层再经上述两层 acquire() 更新 root。|MainOwnerOperationJournalV1.cs 第 40–84 行，20261022061500 迁移第 27–32 行。operations 的延迟触发函数 cp6_location_rule_review_control_v1.command_complete()、cp6_controlled_document_v1.availability_complete()、cp6_requirement_impact_v1.complete() 按 Owner 分支，IQC 不写这些模块。IQC 仅追加保护触发器不在 INSERT 时调用。|

|实际入口|需叠加的共同依赖|本路径实际增量|
|---|---|---|
|I49 激活及核对|身份与读写围栏、采购披露及锁、库存地址及入库、库存预取表锁、工程专业与目录、检验与命令|正式激活 INSERT tasks、operations。重演不重复建任务，核对回滚。前置 I42–46 独立制单及批准还需 INSERT reassessments、operations。|
|I15/I16 测量、复核、提交|同 I49，含旧任务、批准与双包复读|INSERT observation_events、operations。已冻结或已有决定时改测可追加 dispositions 的 REOPEN。已有当前决定时另需 INSERT impacts、cp6_quality_policy_v1.family_cuts 和 family_outbox。|
|I19 冻结、独立审核|同 I49，读本任务处置和用途|INSERT dispositions、operations，不签发消息。|
|I22 签发|同 I49，目录取写模式，复读已写决定和双包|INSERT dispositions、deliveries、operations、cp6_quality_policy_v1.family_cuts 和 family_outbox。替换本任务当前决定时另需 INSERT impacts。|
|GR 来源更正|身份写围栏、采购披露及 HoldRoots，读 cp6_pur_gr_v1.commands、cp6_wms_iqc_v1.receipt_dependencies 视图，命中变化叶时读 tasks、observation_events、dispositions、effect_uses 和 family_cuts，按 36、40、41 加锁|INSERT cp6_pur_gr_v1.facts、commands、acceptance_outbox。命中时 INSERT dispositions、family_cuts、family_outbox，有当前决定才 INSERT impacts。见 GoodsReceiptProviderV1.Scope.cs 第 131–158 行和 IqcSourceBarrierV1.cs 第 18–80 行。|
|历史、批准、双包和原键查回|身份与读围栏、采购披露、检验与命令，按任务及批准核专业证据|Serializable 同快照读原件，读 root 仍需行锁权限。无业务 INSERT。写前查空后继续试办的 /check 另按对应写路径核权。|

## 验收及剩余出口

|原验收|本卡用例或证据|剩余出口|
|---|---|---|
|AC-IQC-102、042，GR-AC098|Wp0914_P80 对照百件首检、两段有效范围、70/10、双包和旧原件|直接依赖方 WP07-07 独立复核商业范围、GR/PO 采用和展示|
|AC-IQC-107|Wp0914_D_only 验旧头 1→2 和新头 1。Wp0914_R1_other_leaf 验 C 的更正不打断 D。Wp0914_R1_void_first、void_before_sampling 验跨过未签发周期，Wp0914_H1 验并发与恢复|WP14-04 联验商业与库存两种采用顺序|
|AC-IQC-038、041，GR-AC106|Wp0914_P80、Wp0914_H1 和检验分区回归，错误坐标、错分、首次 DELTA、残留失败|WP07-07 校验商业接收、缺口和补链|
|AC-IQC-103、043、044|Wp0914_R1_three_gates 逐阶段核下表。Wp0914_migration 对比跨租户、缺版本、缺原键和撤组后的隐藏正文|专业门归本卡。WP09-07 只承担 NCR|
|AC-IQC-074、075|Wp0914_R1_void_first、decision_first 在两条连接实测阻塞双方。Wp0914_H1、P80 与原更正回归覆盖丢回包、第二路故障与保存点|库存接收另立补卡，普通 MOVE 仍拒绝，见下文|
|正三及旧合同|Wp0914_migration、原检验、目录和权限回归|不将普通组模拟作为生产部署证明|

task-definitions.json 中直接依赖 WP09-14 的只有 WP07-07。WP14-04、WP09-07 为分工说明。没有调整商业消费、普通 MOVE、页面、台账或其他工作树。

同一隔离库的 Wp0914_R1_three_gates 按以下参数逐项尝试。每次拒绝都核对任务、处置、批准、信封、目录、目录消息和命令总数不变。最后用真实来源更正使正在审核的任务失效，确认旧决定原件仍可读。用例通过数据库命令拦截模拟头变化，原表保持只追加。

|注入或先成事实|I49|冻结|I22|
|---|---|---|---|
|同事务暂存另版 APPROVED|拒绝自写|拒绝自写|拒绝自写|
|复用批准的核验资格失效|拒绝|拒绝|拒绝|
|原任务多一次重开，事件总数不变|批准依据不符|批准依据不符|批准依据不符|
|专业方法版本变化|不激活|不冻结|不签发|
|只撤本动作资格|撤 ACTIVATE_CYCLE|撤 FREEZE|只撤 DECIDE，403 且无双包|
|来源更正抢先|旧批准失效|已重开，禁止冻结|旧批准包失效|
|任务与包的绑定|跨任务套用批准被拒|新任务的包绑定本任务及结果头|跨任务错包、送审后本任务结果头变化均被拒|

### 库存接收交接

本卡交付到专业签发及双路原件复读。**跨任务的新决定目前不能在库存侧正常接收并应用。** 由主控另立补卡。下列文件默认在 CP6.Core/Services/Wms 下，Pur 指 CP6.Core/Services/Pur。WP10-46 已完成，WP14-04 负责联验，本轮没有改库存实现。

|现有阻点|补卡需验证的行为|
|---|---|
|StockIqcApplicationV1.cs 第 101–111、144 行要求前后任务相同。先到 T1 再到 T2 会冲突。|按同租户、环境、原收货叶、实物根、族与消息流核对实际签发的前驱、原件摘要和已提交应用。允许跨周期且中间无签发，不能仅移除任务号判断。|
|StockIqcApplicationV1.cs 第 30–41 行用当前任务补取前序消息。StockKernel/StockIqcStoreV1.cs 第 62–73 行以任务和消息号配对，后版先到时无法补取旧任务原包。|按流位置定位各自真实任务，再逐腿核对历史读权、消息原键和替代关系。实测后版先到、补链、原键恢复及重投唯一。|
|StockKernel/StockIqcStoreV1.cs 第 187–215 行以净量为连续上界和游标终点。IqcInspectionOwnerV1.Stock.cs 第 71–75 行直接比较原实收量和当前净量。|以原 100 的坐标上界和当前有效段的并集分别核对。80、75 均要能映射原位置，洞内不得产生应用、移动或 Use，旧决定不得恢复效力。|
|普通 MOVE 另有 Pur/GoodsReceiptProviderV1.MoveAdmission.cs 第 71–76 行调用 Inbound.cs 第 354–357 行拦截 VOID，IqcInspectionOwnerV1.MoveAdmission.cs 第 136–155 行以全部历史任务对照所选任务。|保持当前拒绝，后续按准确有效周期、段和已应用证明验收，两种提交先后分别验证零效果及历史追责。|

## 模拟范围

隔离库采用既有短夹具。技术证据、采样方案来源、专业资格、复用规则及上游作废证明由隔离适配器提供。首轮批量样本通过真实观察内核及追加存储准备，新测量通过业务入口采集和复核。故障探针仅在隔离数据库连接模拟提交丢回包、序列化失败、时钟越界、第二腿中断和保存点回滚。未验证生产证据来源和实际授权配置，未执行远端操作、Actions、发布或真实库迁移。

## 本机验证

证据根为 D:/CP6-test-artifacts/WP09-14/exec-20261228T185150Z/。steps.txt 给出各次排队、实跑和退出时间，step.ps1、guard.ps1、groups.ps1 记录实际配置。每个构建或测试步骤经 heavy-guard.ps1，十项目 Release /m:2，PostgreSQL 18 端口 55471–55479，测试 --no-build、--jobs 1，单组限 900 秒。

|阶段|结果和复用依据|
|---|---|
|build-red、red|先编译通过。红态单例在独立批准后确认 I49 不存在，断言失败。原测试见 red-case.cs.txt，输出见 red/logs/p001.test.log。|
|build1、build2|首次实现编译因 PreparedReassessment 的旧三项解构失败。改正后完整编译 0 错误、317 警告。|
|primary|2/2。P80、单叶 D 新测量和复核。|
|recovery|1/2。并发和回滚通过。迁移用例最后错误地将原租户身份带到另一个空租户上下文，得到非预期响应。故障原件保留在 recovery/logs/p001.test.log。|
|build3、migration-fix|修正为同库第二个真实租户、对应身份和读权。增量构建 0 错误、240 警告，该单例复验 1/1。build2.sha256、build3.sha256 对照产品三份程序集不变，sources-*.txt 显示 23 个改动源码与各自产物匹配，只有新增测试文件变化，复用其余已通过用例。|
|initial、gates|初检及迁移 4/4，WMS 权限路由 3/3，Core 身份目录 5/5。|
|disposition|处置、原包、恢复和分区 11/11。|
|source|来源更正及最终准入 3/3。|
|recheck、race、failure|既有重评、错误范围、重试、跨连接、保存点及历史失败 6/6、5/5、4/4。|
|approval|复测裁决、旧批准和普通角色 3/3。|

逐份 TRX 的用例名见 cases.txt，按名去重 48 项，定稿 48 通过、0 失败、0 跳过。原始两条失败分别为预期红态与上述夹具错误，没有重复执行成功用例。专属端口 55471–55479 结束时监听数为零。未跑全量、真实下达长链、前端或其他席位验证。未对 HTTP 响应耗时做等价测量，跨租户和撤权正文使用真实 Owner 与控制器比较，未穷举所有权限组合。

## 接合提示

复核时本地 origin/main 已前进到 6222d5dd2435c82bd1bdb31dee9eaf0eb9eda633。与开工头相比有三条新增迁移 20270102100000、20270102110000、20270102120000。重叠文件为 Core 身份目录和 OwnerPermissionRoutes.cs，权限清单的 IPQC 与 IQC 位于不同区段。按本轮要求没有合入这些提交。本轮结论只覆盖派工头上的候选，后续接合时保留各自迁移号与路由并复核目录。分支留在 DEV-2，推送、独立复核、采用和席位释放由主控安排。

提交前 git diff --check 指出新增测试末尾有一个多余空行。仅移除最后一个 CRLF，回补后摘要与编译原件一致，见 whitespace.txt。没有重跑同输入的成功验证。

2026-12-28 在候选 `89101c74d` 上接合主线 `6222d5dd2`，保留双方权限路由，原生成器重出的 Core 身份目录相对主线仅在 `20270102120000` 后追加本卡当时的后继周期迁移，依赖不变，构建、门禁和定向冒烟证据见 `D:/CP6-test-artifacts/WP09-14/join-20261228T204701Z/`。

## 第一轮返工验证

本轮以已接合的 b23b10cccb9b01467269a02eafa961c991209c60 为起点。证据根为 D:/CP6-test-artifacts/WP09-14/r1-20261228T213125Z/。原停工续接的 175 行用例与 r1-20261228T212100Z/red.cs.txt 摘要一致。全部构建、测试逐次由 heavy-guard.ps1 串行保护。steps.txt 记录输入和退出码，groups.ps1 列过滤条件。十项目 Release /m:2，PostgreSQL 18 独立库，测试沿用构建产物，单作业、单组上限 900 秒。

|阶段|实测及原件|
|---|---|
|build-red、red|编译通过。red/logs/p001.test.log 第 3–43 行复现同叶未签发无前驱、跨叶批准失效、混合特性缺共享样本。签发先到原行为通过。|
|build-heads、heads-red|补充探针编译通过。heads-red/logs/p001.test.log 第 3–28 行记录采样前作废无法续办，以及激活反向矩阵未抛预期异常。后续将自写注入限定在写事务，避免干扰冻结前单独查回。|
|build-green、build-fix1|首次产品编译成功，测试编译在 IqcReassessmentApprovalPostgreSqlTests.cs 第 814 行出现 CS1503。未复核的排除行没有复核号，既有已复核反例改为先断言取得 Guid。第 1 次纠错重编 0 错误、240 警告。|
|renew、controls|各 4/4。两种提交顺序、75 件完整签发、跨叶、混合样本、采样前及未复核读数、更正和授权矩阵、原 P80 与 D。签发先到在新签名和前驱校验下复验。|
|integrity|5/5。并发激活、两路回滚、迁移与组权，以及 WP09-04 的来源更正、处置与同流原件恢复。|
|basis、correction、history、approvals|分别 5/5、5/5、4/4、4/4。新依据及逐槽行编码影响 WP09-13 的重评、历史失败、复测、旧版清单、角色和前滚用例。|

最终七组共 31 条通过，0 失败、0 跳过。见各组 results/p001.trx、summary.json 及汇总 cases.txt、verified-results.txt。构建前后核对 10 个本轮源码与 4 份程序集摘要，专属端口结束时无监听。没有变更迁移、身份目录或路由，复用上述接合证据 cases.txt 第 2–9 行的路由和身份目录门禁。未执行全量或生产最小组验证。未复核读数不沿用。若保留范围内有不能证明可沿用的历史 FAIL，仍按 IQC_FAILED_OBSERVATION_REQUIRED 拒绝，不允许丢弃失败完成重评。

本机跟踪目标后续前进到 c4f0c253019638ee31037ff2994c4d5cf9d78bcf，出现 20270104100000_BusinessPartnerMappingRenewalV1，与本卡相对共同基线的变更在 Core 身份目录重叠。见 target-drift.txt。本轮没有接合该目标，采用前由主控按最新目标接合并核验目录。

2026-12-28 在候选 `86a9112b7` 上接合主线 `c4f0c2530`，将本卡迁移由 `20270103100000` 改为 `20270104110000`，迁移内容不变，Core 身份目录由原生成器重出，仅在 `20270104100000` 后追加本卡一条，证据见 `D:/CP6-test-artifacts/WP09-14/join2-20261228T233215Z/`。
