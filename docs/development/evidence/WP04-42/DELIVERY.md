# WP04-42 同一客户关系的账户续证

本卡基线为 Main `41274e9eae434db499b4f23b490cbd129f7ee129`。报价受理来源签发后，BP 可以在原观察到期时为同一有效关系重新取证。续证只给本域保存观察和签认，不改变映射、决定、用途、报价期限或客户意图。完整的客户接受仍由 WP04-11 实现。

## 内部合同和事务

- `RenewMappingAsync` 接收原编号、法人、账户、伙伴、映射修订和语义摘要。租户与主体来自本次授权。先在短读事务核本人读权及已登记结果，再核当前关系、权威、业务版和伙伴角色。释放事务后向已登记账户来源请求原始响应。没有可验证的响应或签认即拒绝。
- 新写事务按 IAM、法人 X、命令咨询锁、伙伴表和法人目录、映射槽、反向认领、使用守卫、账户及决定权威、伙伴和角色依赖、证明的顺序办理。两次事务比较主体、授权版本、租户、关系坐标、决定编号和位置、身份与业务版、权威代次及摘要。按原始来源时间计算十分钟右开窗口，拒绝原件重用。使用数据库时间复核，提交前再查证明、命令和审计，全部授权等待后再核决定和观察期限。
- `RecoverMappingRenewalAsync` 只读本人原号。历史不以当下交易资格为条件。没有披露权与未命中同形。同号同体返回同一证明，同号异体只在通过披露后报冲突。已确认的 40001 从首次查号和取证开始整笔重试，提交确认丢失保留原号查回。查空不能证明先前请求已经回滚。
- 报价内部命令可传 `MappingRenewalId`。省略时 JSON 不增加字段，旧输入和用途指纹保持原值。仅有源 ACCEPT 接受非空编号。消费在 IAM、报价命令、受理根后取得法人 S，沿原映射、权威、伙伴和依赖顺序开封指定证明，确认同一原生事务、当前关系及签认。核验失败直接拒绝。既不按时间选证，也不自动使用刷新或 CONFIRM 产生的观察。
- 选证的账户引用指向新原件，另以 `ACCOUNT_MAPPING_RENEWAL` 记录目录 Owner、证明编号、版本 1 和摘要。经运营图、商业、审批、工程、估算和报价根后整组复验，SALES_CONFIRM 与 Main.QTN 消费原件同提交。既有 PartnerValidation 在最后一次授权等待后取相同库时，核对受理、报价、工程、财务、决定和选定观察各自的期限。保存点沿用事务内映射代次，旧引用失效后须重取。原号披露先于冲突，WP04-41 的 IssueGates 保持原位。

同一法人 X 与 S 在映射行之前互斥，续证不取受理、运营图、报价根或跨 Owner 结果账，消费不反向索取法人 X。不同法人的写者只向同一方向进入命令与伙伴表。证明只追加，消费读取不升级，后段复核不补取前序锁。写者使用 BP 独立命令和审计表，避免在持有 IAM 共享门后通过其他 Owner 的写触发器升级根锁。

## 迁移和权限来源

按派工裁定使用 `20270104100000_BusinessPartnerMappingRenewalV1`，仅前滚，不回填、不改旧表、不注册外部来源。证明、命令和审计一一对应，数据库外键及延迟完整性约束阻止单独提交。原始响应、签认和绑定材料按租户、证明编号和用途保护。原件写门、禁止覆盖、禁止清空各自核触发器，Core 身份目录与迁移一起核对。

默认 ACL 先收回 PUBLIC 和非属主直接权限。按 `aclexplode` 的相同直接持有人取交集，基础须具 mapping_account_observations、mapping_revisions、mapping_owner_decisions 的 SELECT。持有 use_receipts SELECT 的消费组只获得 mapping_renewals SELECT。另有 commands、mapping_audit SELECT 及这两表与 mapping_account_observations INSERT 的写组，获得三张新增表 SELECT、INSERT。不会将继承权限展开到成员，也不给仅查档案或版本的角色增权。

## 部署前权限核对

按下列路径逐项核实登录角色最终继承的能力。所有涉及的模式须具 USAGE，表须有表中列出的读写权，普通函数含 SECURITY INVOKER 逐层核 EXECUTE。FOR SHARE 和 FOR UPDATE 还需要表中至少一列的 UPDATE 权。表锁要单独核实，SHARE 或 SHARE ROW EXCLUSIVE 均不能由 SELECT 或 INSERT 推定。下列清单不执行授权。隔离组复用已有夹具的宽授权，不能证明生产最小授权已配置。

### BP 查回、取证和写入

|步骤|表、视图与权限|锁及函数|
|---|---|---|
|本人查回和取证前置|当前身份、角色、菜单、字段和数据范围沿 OperationsOwnerV1。cp6_platform_admin_guard_v1.root SELECT 及行锁列权限，main_bp.use_writer_scopes、scopes、bases、base_grants、public."M_Base" SELECT|IAM 根 FOR SHARE，法人 S，scopes、bases、base_grants、M_Base FOR SHARE。按 command-result.read、mapping.read、profile-query 及据点核本人披露，取证另核 mapping|
|原号命中|main_bp.mapping_renewal_commands、mapping_renewals、mapping_renewal_audit、mapping_slots、heads、public."T_WebBusinessPartner" SELECT|本人和法人范围，历史无需重取来源。不存在或不可披露同一 404。异体冲突在披露后判断|
|当前映射和权威|main_bp.mapping_slots、mapping_reverse_claims、mapping_use_guards、mapping_authorities SELECT 并有行锁列权限。mapping_revisions、mapping_account_observations、mapping_account_identities、mapping_owner_decisions、mapping_events SELECT|映射槽、反向认领、守卫和两种权威 FOR SHARE。来源读取在两次事务之间，事务内只核本地原件与签认|
|写入|以上权限加 public."T_WebBusinessPartner" 的 SHARE ROW EXCLUSIVE 表锁权，main_bp.scopes FOR UPDATE，main_bp.heads、profile_revisions、relations、option_values SELECT，option_values FOR SHARE|IAM 根后法人 X、命令咨询锁、伙伴表、法人目录与据点、映射、伙伴角色闭包。无先读后升级|
|追加与终检|main_bp.mapping_renewals、mapping_renewal_commands、mapping_renewal_audit 各 SELECT、INSERT|INSERT 自动取 ROW EXCLUSIVE。外键依 PostgreSQL 内部 RI_FKey_check_ins() 核原件及同一事务完整性。写入触发 main_bp.require_mapping_scope_writer() → use_scope_held() → use_scope_key()。更新、删除及清空由 protect_history() 拒绝。触发函数由数据库自动调用，不给业务组增授直接执行权|
|共同函数|pg_catalog.pg_locks、pg_database、pg_trigger、pg_stat_xact_all_tables SELECT|main_bp.lock_use_scope(uuid,text,boolean) → use_scope_held(uuid,text,boolean) → use_scope_key(uuid,text)，以及 use_guards_ready()。内层用 current_database、pg_backend_pid、hashtextextended、pg_advisory_xact_lock、pg_advisory_xact_lock_shared。另核 current_setting、set_config、to_regclass、unnest、pg_current_snapshot、clock_timestamp、rtrim、octet_length 等内置函数|

### 报价消费与历史

|步骤|对象和能力|
|---|---|
|原命令、已登记版及披露|cp6_authentication_v1.identity_admission_revisions、cp6_scope_authorization_v1.environment、fences SELECT，fences 的 WF_AUTH 行 FOR UPDATE。cp6_platform_admin_guard_v1.root SELECT、UPDATE(revision)。cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire() 实际更新根，cp6_scope_authorization_v1.writers_ready() 检查触发器。cp6_main_owner_v1.operations SELECT，cp6_quote_v1.bindings、claims SELECT。原号命中先核当前受理、映射、伙伴、角色、财务、估算的披露权和 main_bp.use_receipts SELECT，命中后不进新交易图|
|受理、原件和用途|erp_integration.ic_inbox_v1、ic_slot_v1、ic_handoff_v1、ic_request_v1、ic_decision_v1、ic_intake_v1、ic_command_v1、ic_execution_v1、ic_result_v1 SELECT。受理根、命令和报价根用事务咨询锁。法人共享与 BP 当前映射读取同上，另核 main_bp.use_writer_scopes FOR SHARE。选证仅需 main_bp.mapping_renewals SELECT。未选证、签发和手工报价不读新表。无需读续证命令和审计|
|资格|public."T_WebBusinessPartner" SELECT 及 SHARE 表锁，角色、据点和选项同上。cp6_business_partner_identity_v1.heads、versions SELECT 及 SHARE 表锁，payload(jsonb) EXECUTE。public."M_Staff" SELECT，按标识及行版本复验|
|可选财务|public."Fin_BankAccount"、"T_WebBusinessPartner"、cp6_fin_mfg_v1.ledgers、members、contexts、cp6_bp_finance_ref_v1.scopes、links、versions、frontiers、guards SELECT，SHARE 表锁 NOWAIT。cp6_fin_gl_v1.roots 及伙伴身份原件 SELECT。旧银行资料调用 cp6_bp_finance_ref_v1.bank_proof(jsonb,uuid) → bank_material(jsonb)。历史按引用读取，不重验新交易资格|
|运营图的 SHARE ROW EXCLUSIVE 表锁|public 下 T_Order、T_OrderDetail、T_OrderProcess、T_OrderMaterial、T_OrderProcessNote、T_WorkOrder、T_WorkOrderProcess、T_WorkOrderMaterial、T_OutboundOrder、T_OutboundOrderDetail、T_Stock、T_StockTransaction、T_WmsSequence、T_MesSequence、T_ShippingPackage、T_MaterialShortage、T_ProductionResult、T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_StockTake、T_StockTakeDetail、T_DefectRecord、T_QualityInspection、T_QualityInspectionItem、T_QcInspection、T_QcInspectionItem、M_Machine、T_MachineDowntime、T_OeeDaily|
|运营图的 SHARE 表锁|public 下 T_WmsRoleScope、T_Location、T_Warehouse、T_OutboundRoutingRule、T_ProductProcess、T_ProductMaterial、T_ProductMaster、M_GenericCode、M_DefectCategory、M_InspectionTemplate。表锁本身不写这些表|
|审批与可选汇率|cp6_approval_decision_v2.decisions、cp6_approval_intake_v2.submissions SELECT。执行链依次为 cp6_approval_decision_v2.ready()、ready_before_recovery()、cp6_approval_tasks_v2.ready()、cp6_approval_start_v2.ready()、ready_before_subflows()、cp6_approval_intake_v2.ready()、cp6_approval_binding_v2.ready()、cp6_workflow_authoring_v2.activation_ready()、publication_ready()、ready()。涉及汇率时追加 cp6_fin_fx_v1.gate(uuid)、pin_context(uuid,uuid,uuid,uuid)（SECURITY DEFINER），mod、pg_snapshot_xmax、pg_xact_status|
|新用途和原结果|main_bp.use_receipts SELECT、INSERT 及 ROW EXCLUSIVE 表锁，cp6_main_owner_v1.operations SELECT、INSERT。operations 的 authority_gate 触发 cp6_authentication_v1.before_change() → 上述两层 acquire()。提交延迟触发 cp6_location_rule_review_control_v1.command_complete()、cp6_controlled_document_v1.availability_complete()、cp6_requirement_impact_v1.complete()。另核 pg_current_xact_id_if_assigned、to_regprocedure、format、to_jsonb、jsonb_build_object、jsonb_typeof、convert_from、count 及前列共同函数|

清单核对依据为本卡迁移与入口、OperationsOwnerV1.Quote.cs、OperationsOwnerV1.GraphTableNames、CommercialIntakeService.QuoteSource.cs、WP04-41 DELIVERY 第 239–331 行。客户接受、发文、H06 和生产签认机构的部署权限不从这份清单产生。

## 前置和剩余出口

|任务定义依赖|本卡使用或保留的出口|
|---|---|
|WP02-03|当前主体、菜单、动作及字段权限，在提交前复核|
|WP02-10|租户、法人和据点范围，按本次范围披露|
|WP02-13，含拆分 WP02-13b|既有 Owner 事务、原结果与终检。BP 续证原号独立，报价用途不自行提交|
|WP03-05|账户身份、原始响应、业务版与已有签认合同，生产接线未启用|
|WP04-01|伙伴档案、当前资格与角色闭包|
|WP04-02|法人门、伙伴用途及历史恢复|
|WP04-03|映射、反向认领、守卫、决定、七字段事件和 B15–B18 保持既有合同|
|WP04-40|真实已封存报价受理根和用途参加路径，显式消费已提交证明|
|WP04-41（相邻签发路径）|保留 ISSUE 原证明及签发期限，不把续证交给签发|
|WP04-11（唯一直接下游）|签发至跨日接受的完整正反联验、客户证据、停止、更正、恢复及 F08|
|WP04-12（经 WP04-11）|H07 实接和销售草稿，不由本卡提前认定已下单|

## 隔离验证和原验收覆盖

证据根为 `D:/CP6-test-artifacts/WP04-42/exec-20261228T200359Z/`。十项目 Release /m:2 使用该目录的 WP0442.slnx 和 step.ps1。逐次由 heavy-guard 互斥。测试经仓库 run-cp6-tests.py 使用 PostgreSQL 18、--no-build、--jobs 1、55952–55999，每组 900 秒。按首次成功输入复用 TRX，不能将目录生成计作目录比对。

|验收|用例及证据|
|---|---|
|原观察到期、显式指定、同号及原始响应重放、旧用途不变|catalog-gen/results/p003.trx 的 WP0442_Expired_LINKED。比较关系、槽、认领、决定、观察、事件、投递及用途的逐行摘要。两份证明中选较早的一份，原 ISSUE 和新 ACCEPT 各可查回。未经选择，刷新观察和 CONFIRM 后仍拒绝|
|禁止降级与错用|同组 Explicit_selection、Manual_quote、Hidden_original、Unlink_relink、Reject_wrong_account。覆盖错误编号、错误目标、跨户、撤权、直报、解绑重绑、同伙伴纠错、冲突、停用、身份及业务版变化、两种权威变更、签认字段缺失或不符。取证过程检查未持本地事务|
|抢占、保存点、失败恢复|同组 Concurrent_key、Replacement_and_selected、Same_root、Self_written、Audit_rollback、Selection_expiry。验证两连接先后胜负、事务内只取一次映射锁，回退重取、错误连接、原件保护、未生效和右端点、丢审计、整笔重试和提交回包丢失|
|只前滚和最小授权|catalog-gen/results/p002.trx 的 Migration_preserves 通过，逐份比较迁移前观察、槽、修订、决定、事件和命令。目录生成在 p001，只有九个触发器和迁移号新增，依赖清单不变。final/results/p001.trx 身份目录 5/5，无跳过|

初始 red/results 两项按预期失败，分别为缺迁移及旧内部命令拒绝选证字段。catalog-gen 业务组 12/13，普通角色已完成续证、查回和消费，撤组后用该成员按表名查询权限因模式已不可见报 42501。改用成员核模式、配置连接按成员核三表，并为同一用例增加真实报价根等待后到期检查。三次构建均 0 错误，依次为红态 318、实现 318、目录和用例更新后 316 个警告。旧的 12 项成功用例对应的业务代码未再改动。

外部账户及其签认、受理机构、组织和商业来源使用既有隔离夹具。原观察和证明到期通过替换数据库取时结果模拟，40001 在 PostgreSQL 事务中注入，提交回包丢失在驱动提交后注入。实际运行本仓持锁、签认复核、原件保护、事务及回滚恢复。未接生产来源、真实库或 CRM，未改信用、采购、旧 HTTP 和前端，未全量回归，也不认定跨日客户已接受。

末轮 `final/results/p002.trx` 8/8 通过，无跳过。Ordinary_member 从普通角色进入，确认真实报价根等待，模拟最终时点刚好到期，核两侧一起回滚，再以同号成功并核撤组失权。另有 WP04-03 真实 C03 与 I02，WP0440 的直报、受理、账户截止及保存点四例，WP0441C 的 Manual_issue 和 Real_intake 各一例。连同目录五项、本卡迁移及首轮复用的十二项，按用例去重共 26 项通过。目录生成不计入该数。

交付核对时本机 origin/main 已至 `6222d5dd2435c82bd1bdb31dee9eaf0eb9eda633`（#1570），只前移台账和状态页四个文件，WP04-41 已登记 DONE。与本卡文件无交集。保留核准开工头，未合并其他席位的迁移，未操作 PR、远端分支、Actions、台账或席位。
