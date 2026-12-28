# WP04-42 同一客户关系的账户续证

本卡基线为 Main `41274e9eae434db499b4f23b490cbd129f7ee129`。报价受理来源签发后，BP 可以在原观察到期时为同一有效关系重新取证。续证只给本域保存观察和签认，不改变映射、决定、用途、报价期限或客户意图。完整的客户接受仍由 WP04-11 实现。

## 内部合同和事务

- `RenewMappingAsync` 接收原编号、法人、账户、伙伴、映射修订和语义摘要。租户与主体来自本次授权。先在短读事务核本人读权及已登记结果，再核当前关系、权威、业务版和伙伴角色。释放事务后向已登记账户来源请求原始响应。没有可验证的响应或签认即拒绝。
- 新写事务按 IAM、法人 X、命令咨询锁、伙伴表和法人目录、映射槽、反向认领、使用守卫、账户及决定权威、伙伴和角色依赖、证明的顺序办理。两次事务比较主体、授权版本、租户、关系坐标、决定编号和位置、身份与业务版、权威代次及摘要。按原始来源时间计算十分钟右开窗口，拒绝原件重用。使用数据库时间复核，提交前再查证明、命令和审计，全部授权等待后再核决定和观察期限。
- `RecoverMappingRenewalAsync` 只读本人原号。历史不以当下交易资格为条件。没有披露权与未命中同形。同号同体返回同一证明，同号异体只在通过披露后报冲突。已确认的 40001 从首次查号和取证开始整笔重试，提交确认丢失保留原号查回。查空不能证明先前请求已经回滚。
- 报价内部命令可传 `MappingRenewalId`。省略时 JSON 不增加字段，旧输入和用途指纹保持原值。仅有源 ACCEPT 接受非空编号。消费在 IAM、报价命令、受理根后取得法人 S，沿原映射、权威、伙伴和依赖顺序开封指定证明，确认同一原生事务、当前关系及签认。核验失败直接拒绝。既不按时间选证，也不自动使用刷新或 CONFIRM 产生的观察。
- 选证的账户引用指向新原件，另以 `ACCOUNT_MAPPING_RENEWAL` 记录目录 Owner、证明编号、版本 1 和摘要。经运营图、商业、审批、工程、估算和报价根后整组复验，SALES_CONFIRM 与 Main.QTN 消费原件同提交。既有 PartnerValidation 在最后一次授权等待后取相同库时，核对受理、报价、工程、财务、决定和选定观察各自的期限。保存点沿用事务内映射代次，旧引用失效后须重取。原号披露先于冲突，WP04-41 的 IssueGates 保持原位。

同一法人 X 与 S 在映射行之前互斥，续证不取受理、运营图、报价根或跨 Owner 结果账，消费不反向索取法人 X。不同法人的写者只向同一方向进入命令与伙伴表。证明只追加，消费读取不升级，后段复核不补取前序锁。写者使用 BP 独立命令和审计表，避免在持有 IAM 共享门后通过其他 Owner 的写触发器升级根锁。

### 较新观察的判定和先后次序

追加与显式选证均以本次开封材料的 source_as_of 为界。在同一租户、法人、账户、权威摘要内，只要存在来源时刻严格更晚且非 ACTIVE、业务版不同、身份摘要或账户代码不同的普通观察，立即拒绝。检查所有符合条件的行，后来的相同内容不能掩盖中途的停用。没有相反事实也只按原材料算十分钟。普通 B15、CONFIRM、未选证的用途和原号查回不做这项准入判断。

1. ProbeMappingAccount 的取证在锁外，实际写入重新执行 OperationsOwnerV1.ExecuteCoreAsync。已切换租户先经 HoldIamAsync 对 IAM 单行取 FOR SHARE，再由 MappingAccess → ScopeAsync 取法人 S，复核权威后才写普通观察。
2. 续证写入也先持 IAM 共享门，再取法人 X，与上一步的 S 互斥。报价的 ExecuteQuotePartnerAsync 则在进入受理根之前经 AuthenticationCompletionGateV1.AcquireAsync 调到 cp6_platform_admin_guard_v1.acquire()，更新同一 IAM 根行的 revision，和 B15 的 FOR SHARE 互斥。两条共享法人门之间无需升级。各路径都先 IAM 后法人，未新增锁或反向等待。
3. 若观察先完成，READ COMMITTED 下持门后的新语句看到已提交行。若续证或选证在先，普通写者等它结束。续证在写入前及授权终检后的 MappingRenewalFinalCheck 各查一次。报价在指定证明比对后查，PartnerValidation.Validate 在财务和员工复读后、共同取时前再查，覆盖暂写前和最终提交前。回退保存点后从当前映射代次取检查，无旧句柄复用。

## 迁移和权限来源

按派工裁定使用 `20270104100000_BusinessPartnerMappingRenewalV1`，仅前滚，不回填、不注册外部来源。在原 mapping_slots 上增加租户、法人、账户、作用域四列唯一约束，供 mapping_renewal_slot_fk 完整引用，不改既有行。审计的 mapping_renewal_audit_command_fk 按租户、主体、命令、法人和证明一并引用命令表。命令再引用同一法人证明，反向延迟外键阻止孤立证明提交。原始响应、签认和绑定材料按租户、证明编号和用途保护。原件写门、禁止覆盖、禁止清空各自核触发器，Core 身份目录与迁移一起核对。

默认 ACL 先收回 PUBLIC 和非属主直接权限。按 `aclexplode` 的相同直接持有人取交集，基础须具 mapping_account_observations、mapping_revisions、mapping_owner_decisions 的 SELECT。持有 use_receipts SELECT 的消费组只获得 mapping_renewals SELECT。另有 commands、mapping_audit SELECT 及这两表与 mapping_account_observations INSERT 的写组，获得三张新增表 SELECT、INSERT。不会将继承权限展开到成员，也不给仅查档案或版本的角色增权。

## 部署前权限核对

以下按实际调用累加，适用于本卡五条内部路径。每个列出的模式都要 USAGE。列出 SELECT 的对象逐表核读权，FOR SHARE、FOR UPDATE 另需对应表至少一列 UPDATE。下文的表锁均要核表级权限。PostgreSQL 18 的 SHARE、SHARE ROW EXCLUSIVE 和 ROW EXCLUSIVE 可由表级 UPDATE、DELETE、TRUNCATE 或 MAINTAIN 等满足，ROW EXCLUSIVE 也可由表级 INSERT 满足。按角色既有能力选择，行锁的一列 UPDATE 不等于表级 UPDATE。只需锁的表不由此推导出业务写权。本文不执行授权。

|入口|共同前置和按条件叠加的权限|
|---|---|
|续证取证前置|身份与范围、BP 读门、本人原号。未命中再核当前映射与伙伴角色闭包。短事务结束后才请求账户来源|
|续证写入|重新核身份、BP 写门与本人原号。未命中再核当前映射、伙伴角色闭包、追加及终检|
|续证原号查回|身份与范围、BP 读门和本人原号。命中时核档案，不要求当前成交资格|
|报价选用|身份与范围、报价共同门。未命中且显式选证才进入受理原件、当前映射与伙伴角色闭包、指定证明、运营图、商业及审批、工程、适用的财务和估算、新用途与消费登记|
|报价历史查回|身份与范围、报价共同门、历史披露。新命令命中原号也走本行，先核权再处理异体。按原用途叠加历史财务、估算及其来源读权|

### 身份与范围

|对象|直接读写|锁和条件|
|---|---|---|
|public."Sys_Users"、"Sys_Tenants"、"Sys_Roles"、"Sys_UserRole"、"Sys_Dept"|SELECT|当前主体、租户、角色、启用状态和递归部门树。审批复验同样读取实际处理人及委托人|
|public."Sys_RoleMenus"、"Sys_Menus"、"Sys_MenuAction"、"Sys_RoleAction"、"Sys_RoleFieldPerm"、"Sys_RoleDataScope"|SELECT|菜单、动作、字段与数据范围，在最终授权点重读|
|cp6_authentication_v1.identity_admission_revisions|SELECT|主体、角色和组织版本|
|cp6_operations_owner_v1.department_mappings|SELECT|部门或部门树范围按业务对象映射，再与健康部门树核对|
|cp6_platform_admin_guard_v1.root|BP 路径 SELECT 及行锁列权限，报价路径 SELECT、UPDATE(revision)|BP 的 HoldIamAsync 对 singleton 取 FOR SHARE，报价的 acquire() 实际递增 revision|

依据为 OperationsOwnerV1.AuthorityCoreAsync、ValidateRootAuthorityAndKindWindowAsync、CurrentFieldPermissionSourceReaderV1、PostgreSqlPermissionReader、PostgreSqlOrganizationV1、OperationsAccessV1.BusinessPartner 和 StandaloneDepartmentScopeV1。业务动作与数据库授权分别核实。BP 前置及写入查 command-result.read、mapping.read、mapping 和适用的 query、profile-query，原号查回不重新发起 mapping。报价复核 query、command.read、price.read、source.read、适用的 costbasis.read、customer.decide、金额和价格字段，以及各来源的当前读权。

### BP 读门、写门与证明

|步骤|对象与直接读写|锁和用途|
|---|---|---|
|BP 读门和写门|main_bp.use_writer_scopes、scopes、bases、base_grants、public."M_Base" 各 SELECT|查切换登记。读门取法人 S、scopes FOR SHARE。写门先取法人 X 和命令咨询锁，再取 public."T_WebBusinessPartner" 的 SHARE ROW EXCLUSIVE 表锁、scopes FOR UPDATE。两者均对 bases、base_grants、M_Base 取 FOR SHARE|
|本人原号|main_bp.mapping_renewal_commands、mapping_renewal_audit SELECT，命中后 main_bp.mapping_renewals、mapping_slots SELECT|按租户、主体、命令核对完整关联，命中另需下行档案。ReadMappingSlot 的历史分支只读|
|伙伴档案|public."T_WebBusinessPartner"、main_bp.heads、profile_revisions、scopes、bases、base_grants、public."M_Base" 各 SELECT|QuoteProfile → VisibleAsync → ReadHead 联查 heads 和 profile_revisions，按当前可读据点核验，bases、base_grants、M_Base FOR SHARE。覆盖原号、取证前置、写入及两条报价路径|
|当前映射|main_bp.mapping_slots、mapping_reverse_claims、mapping_use_guards、mapping_authorities 各 SELECT 和 FOR SHARE。main_bp.mapping_revisions、mapping_account_observations、mapping_account_identities、mapping_owner_decisions、mapping_events 各 SELECT|取证前置、写入和选证按槽、认领、守卫、两权威核验。写入和选证还查同权威的较新观察，终检仍只读|
|伙伴角色闭包|伙伴档案加 main_bp.relations、option_values 各 SELECT|取证前置、写入及选证均经 ReadUsePartnerAsync。option_values 和据点 M_Base FOR SHARE，relations 只读。每个依赖角色另过档案读门|
|追加及终检|main_bp.mapping_renewals、mapping_renewal_commands、mapping_renewal_audit 各 SELECT、INSERT|三表随 INSERT 取 ROW EXCLUSIVE。回读写集，复查当前关系、观察及共同期限。已有映射、观察、命令、决定和用途均无新增写权需求|
|报价显式选证|main_bp.mapping_renewals SELECT|按指定编号开封，终检重读。无需续证命令和审计读权。未选证、签发和历史查回均不读此表|

### 报价共同门、历史与新交易

|路径|对象与直接读写|锁和条件|
|---|---|---|
|共同门|cp6_scope_authorization_v1.environment、fences SELECT，cp6_main_owner_v1.operations SELECT|WF_AUTH 行 FOR UPDATE。对本人伙伴命令取事务咨询锁，读取报价、封存版与原消费，不以冲突替代披露检查|
|历史披露|main_bp.use_receipts SELECT、伙伴档案。受理来源再加 BP 读门|HoldQuoteAsync 的 creation 为空时只核 query、result 和授权期限，ReadQuoteMapping 核法人和据点。原件命中不进入新交易运营图，不读当前映射证明|
|受理原件|erp_integration.ic_inbox_v1、ic_slot_v1、ic_handoff_v1、ic_request_v1、ic_decision_v1、ic_intake_v1、ic_command_v1、ic_execution_v1、ic_result_v1 各 SELECT|交接根咨询锁，Find 读 ic_request_v1.generation，Lookup 另读 operations。已登记报价另读 cp6_quote_v1.bindings、claims 并复核冻结路由。此处不访问发布用的 ic_generation_v1，不写控制或交付|
|新交易伙伴|BP 读门、当前映射、伙伴角色闭包与指定证明。cp6_business_partner_identity_v1.heads、versions 及 public."T_WebBusinessPartner" SELECT|法人 S，use_writer_scopes 和 scopes FOR SHARE，伙伴主表与两张身份表 SHARE 表锁。核客户和各依赖角色的身份原件|
|商业及审批|public."M_Staff"、cp6_approval_decision_v2.decisions、cp6_approval_intake_v2.submissions、cp6_main_owner_v1.operations SELECT|员工按标识和行版本乐观复读。核原批准者、审批原件、报价链与商业来源，报价根取事务咨询锁|
|新用途与消费登记|main_bp.use_receipts、cp6_main_owner_v1.operations 各 SELECT、INSERT|用途账显式 ROW EXCLUSIVE，结果账随 INSERT 加锁。先核已提交视图，再暂写并读回两侧原件，同事务提交。只读试办不登记|

运营图按 OperationsOwnerV1.GraphTableNames 展开，以下均在 public。LockQuotePartnerGraphAsync 对第一组取 SHARE ROW EXCLUSIVE，对第二组取 SHARE。随后 LockEngineeringQuoteGraphAsync 对两组均要求 SHARE，已持有的强锁持续到事务结束。

|组别|表|
|---|---|
|第一组|T_Order、T_OrderDetail、T_OrderProcess、T_OrderMaterial、T_OrderProcessNote、T_WorkOrder、T_WorkOrderProcess、T_WorkOrderMaterial|
|第一组|T_OutboundOrder、T_OutboundOrderDetail、T_Stock、T_StockTransaction、T_WmsSequence、T_MesSequence、T_ShippingPackage、T_MaterialShortage、T_ProductionResult|
|第一组|T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_StockTake、T_StockTakeDetail|
|第一组|T_DefectRecord、T_QualityInspection、T_QualityInspectionItem、T_QcInspection、T_QcInspectionItem、M_Machine、T_MachineDowntime、T_OeeDaily|
|第二组|T_WmsRoleScope、T_Location、T_Warehouse、T_OutboundRoutingRule、T_ProductProcess、T_ProductMaterial、T_ProductMaster、M_GenericCode、M_DefectCategory、M_InspectionTemplate|

### 工程、估算和财务的条件分支

下表只累加所选原件实际经过的分支。工程复验由 FormalQuoteOwnerV1.Technical 进入 EngineeringQuoteOwnerV1.CheckQuotePartner。估算按 FormalQuoteEstimateV1.ReadQuoteUses 或 RecheckQuoteUse 向下展开。历史未引用估算时不走估算链。对表锁，SheetPriceSourceFenceV1 读取本事务实际锁并仅补缺项。

|条件|对象与 SELECT|锁和内层调用|
|---|---|---|
|报价工程策略和判定|cp6_main_owner_v1.operations，cp6_engineering_product_v1.heads、versions、mapping_heads、mapping_versions|工程策略、判定各取事务咨询锁。后四表 SHARE 表锁。法人来源另读 main_bp.scopes 并取 FOR SHARE|
|产品、场地|public."T_ProductMaster"、cp6_product_identity_v1.heads、versions，public."Space_Site"、cp6_physical_site_identity_v1.heads、versions|产品主表已在运营图中。场地三表取 SHARE 表锁。分别调用 cp6_product_identity_v1.payload(jsonb)、cp6_physical_site_identity_v1.payload(jsonb)|
|映射有技术范围|cp6_engineering_revision_v1.heads、working_versions|HoldScopeSources → HoldCurrentDraft 对 heads 取 FOR SHARE，需一列 UPDATE，再读工作版。适用制造基线时两表另取 SHARE 表锁|
|制造基线及检查|cp6_engineering_baseline_v1.baselines、release_intents，cp6_engineering_check_v1.runs，cp6_configuration_rule_v1.heads、versions|基线按环境与租户取共享咨询锁，runs 取 SHARE ROW EXCLUSIVE，配置两表 SHARE。依据 EngineeringBaselineOwnerV1.View 和 EngineeringSourceCheckService.CandidateSource|
|制造原件按引用|cp6_engineering_bom_v1、cp6_engineering_routing_v1、cp6_engineering_manufacturing_v1、cp6_tool_specification_v1 各自的 heads、versions，cp6_output_relations_v1.heads、versions、controls、records，cp6_controlled_document_v1.heads、versions、availability|对应的 Store 读门取 SHARE 表锁。引用旧产品工艺或材料时复用 public."T_ProductProcess"、"T_ProductMaterial" 的读权和 SHARE 表锁|
|迭代及需求|cp6_engineering_iteration_v1、cp6_iteration_candidate_v1、cp6_requirement_set_v1、cp6_engineering_requirement_v1 各自的 heads、versions，cp6_requirement_evaluation_v1.heads、controls、records|逐组 SHARE 表锁。按 ReviewSource 复验成员、来源和评估。迭代评审复用审批原件与环境、租户共享咨询锁|
|迭代评审原件|cp6_iteration_review_v1.policies、submissions、native_identities，cp6_iteration_review_control_v1.heads、issues、business_grants，cp6_iteration_review_fact_v1.streams、facts，cp6_iteration_review_application_v1.applications、receipts|按实际评审、授权或委托关系读取。核已结请求时另查 cp6_iteration_review_control_v1.withdrawals、cp6_iteration_withdrawal_delivery_v1.delivery、cp6_iteration_application_delivery_v1.delivery|
|估算历史与选用共有|cp6_estimate_price_v2.estimate_drafts、versions、calculation_runs、usages|按原版、草稿及其父版、计算原件、用途复核披露。按绑定叠加以下来源。历史不取新估算根锁|
|新交易估算复验|上述四表加 cp6_estimate_price_v2.controls、usage_corrections|GuardAdoption 先核计算来源，按估算编号顺序取 estimate-draft 咨询锁再核控制。主来源认领仍读 estimate_drafts。不新增 EST 用途|
|估算客户、产品和材料|伙伴主表、据点、伙伴档案及 cp6_business_partner_identity_v1.heads、versions，产品主表及 cp6_product_identity_v1.heads、versions|客户身份三表 SHARE，调用伙伴及产品 payload。工程、工序引用依 ReadTechnicalSource 叠加上列映射、基线或工艺路线读门|
|估算币种和单位|cp6_currency_policy_v1.heads、versions，cp6_uom_profile_v1.heads、versions|各自取 SHARE 表锁。单位门另对 cp6_uom_profile_v1.product_heads、product_versions 取 SHARE，读取产品换算时再核两表 SELECT|
|估算纸价|cp6_sheet_price_v1.versions、cp6_estimate_price_v2.coverage_policies|回读原价及覆盖依据。现行复验另读 cp6_sheet_price_v1.identities、controls，public."M_Staff"、"M_GenericCode"，核身份咨询锁、价目保护目录、适用产品、币种、单位和据点|
|纸价或工程引用文件|cp6_file_content_v1.contents、heads、events、dispositions、disposition_completions 和父工程修订|文件五表及同模式 draft_sets、draft_items、draft_bindings、disposition_attempts 均取 SHARE，父修订 heads、working_versions 取 SHARE。核 cp6_file_content_v1.ready() 和 workflow_ready()，纸价复验有文件时另按存储合同核原字节|
|估算制造费率|cp6_fin_mfg_v1.ledgers、members、rate_heads、rate_versions、timeline、rate_controls，依上下文和零费率依据另读 contexts、policies、rate_bases，及工作中心、产品、工序|ManufacturingFinanceScopeV1.GateAsync(false) 对 public."Fin_CostCenter" 和 cp6_fin_mfg_v1 下 ledgers、members、center_versions、policies、rate_bases、qualifications、work_orders、rate_heads、rate_versions、timeline、standard_basis_versions、standard_basis_heads 取 SHARE。当前版本另核资源原件|
|工作中心当前版本|public."T_WorkCenter"、"T_ProductProcess"、cp6_resource_source_v1.heads、versions|ResourceSourceStoreV1 对 public."M_Machine"、"T_WorkCenter"、资源 heads 和 versions 取 SHARE，核 cp6_resource_source_v1.payload(text,jsonb)|
|伙伴财务与历史财务|cp6_fin_mfg_v1.ledgers、members、contexts|三表 SHARE NOWAIT，核当前成员、法人、上下文和共同期限。历史从 main_bp.profile_revisions 还原引用，复核字段权和摘要即止|
|新交易伙伴财务|另读 public."T_WebBusinessPartner"、"Fin_BankAccount"、cp6_bp_finance_ref_v1.scopes、links、versions、frontiers、guards，以及伙伴身份原件与适用的 cp6_fin_gl_v1.roots|伙伴主表、银行表及五张引用表取 SHARE NOWAIT。旧银行按下表调用证明函数|
|报价汇率|cp6_fin_mfg_v1.ledgers、members、contexts，cp6_fin_fx_v1.series、facts|OpenAdmissionFrame 先取租户咨询锁并由定义者钉住三行。调用者还要直接读取三表及已提交币对、汇率、时间线和控制原件。CheckPartnerRate 和最终时钟共同复验|

### 函数、触发器和系统目录

应用函数及下列用户触发函数除单列的 SECURITY DEFINER 外均为 SECURITY INVOKER。调用组逐层核普通函数 EXECUTE，包括内层函数。已安装的触发函数由数据库间接调用，不给业务组另授直接执行权。只检查登记的函数不当作调用。系统函数按 pg_catalog 默认执行权核实，收紧过默认权限的库也要逐项检查。

|路径|直接及内层调用|
|---|---|
|五条路径|身份查询用 jsonb_build_object、jsonb_agg、convert_from、bpcharsend，部门范围用 starts_with。已提交检查读 pg_locks、pg_stat_xact_all_tables，使用 pg_current_snapshot、pg_backend_pid、current_setting。按条件另用 rtrim、count、to_regclass、clock_timestamp|
|法人门|main_bp.lock_use_scope(uuid,text,boolean) → main_bp.use_scope_held(uuid,text,boolean) → main_bp.use_scope_key(uuid,text)。核 pg_locks、pg_database SELECT 和 current_database、pg_backend_pid、hashtextextended、pg_advisory_xact_lock_shared、pg_advisory_xact_lock。BP 写入的命令锁也用后者|
|当前映射和守卫|main_bp.use_guards_ready() 及应用查询核 pg_trigger SELECT、current_setting、unnest、format、to_regclass。核 main_bp.guard_use_business_partner()、guard_use_scope_catalogue()、guard_existing_root()、require_mapping_scope_writer()、protect_history() 等登记。取证前置只核已用的守卫，写入及选证还核三张续证表的九个保护触发器|
|两条报价路径|cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire()。cp6_scope_authorization_v1.writers_ready() 读 pg_trigger，调用 current_setting、unnest、format、to_regclass。复用命令及来源锁用 current_setting、set_config、hashtextextended、pg_advisory_xact_lock，读命令原件另用 pg_current_xact_id_if_assigned|
|身份及财务|cp6_business_partner_identity_v1、cp6_product_identity_v1、cp6_physical_site_identity_v1 的 payload(jsonb) 及适用的 cp6_resource_source_v1.payload(text,jsonb) 均从 to_jsonb 取得参数，内层用 jsonb_build_object。旧银行执行 cp6_bp_finance_ref_v1.bank_proof(jsonb,uuid) → cp6_bp_finance_ref_v1.bank_material(jsonb)，另用 encode、sha256、convert_to、jsonb_build_array|
|汇率|cp6_fin_fx_v1.gate(uuid) → hashtextextended、pg_advisory_xact_lock。调用者需 cp6_fin_fx_v1.pin_context(uuid,uuid,uuid,uuid) EXECUTE，该函数为 SECURITY DEFINER，由定义者在 ledgers、members、contexts 上 SELECT 并取 FOR SHARE，调用 clock_timestamp。已提交检查还用 mod、pg_snapshot_xmax、pg_xact_status|
|审批原件|逐层 EXECUTE，cp6_approval_decision_v2.ready() → 同模式 ready_before_recovery() → cp6_approval_tasks_v2.ready() → cp6_approval_start_v2.ready() → 同模式 ready_before_subflows() → cp6_approval_intake_v2.ready() → cp6_approval_binding_v2.ready() → cp6_workflow_authoring_v2.activation_ready() → 同模式 publication_ready() → ready()。核 pg_trigger 和 to_regprocedure，不因核登记而读取审批运行实例|
|按引用进入的工程原件|各自的 ready() 按分支核 EXECUTE，含 cp6_engineering_baseline_v1、cp6_engineering_bom_v1、cp6_engineering_routing_v1、cp6_engineering_manufacturing_v1、cp6_engineering_iteration_v1、cp6_iteration_candidate_v1、cp6_requirement_set_v1、cp6_engineering_requirement_v1、cp6_requirement_evaluation_v1、cp6_output_relations_v1、cp6_controlled_document_v1。核 pg_trigger、to_regclass、to_regprocedure、format、unnest、current_setting|
|评审及结清分支|cp6_iteration_review_control_v1.effects_ready() → 同模式 ready() → cp6_iteration_review_v1.ready()，另经 cp6_approval_withdraw_v2.ready() 进入审批链。评审登记另查 pg_trigger、pg_class、pg_namespace、pg_proc。委托核同一控制模式 business_grants_ready() → cp6_scope_authorization_v1.writers_ready()。cp6_iteration_review_application_v1.ready() → cp6_iteration_review_fact_v1.ready() → 评审及审批链。涉及结清再核 cp6_iteration_withdrawal_delivery_v1.ready()、cp6_iteration_application_delivery_v1.ready()，后者经 cp6_approval_receipt_v2.ready()、cp6_tool_application_v2.ready()、cp6_tool_approval_fact_v2.ready() 复核审批链|
|估算与纸价|估算根和价格身份锁复用 pg_locks、pg_database 和上述咨询锁函数。纸价目录核 pg_trigger、pg_class，按合同核不可变触发器。检查保护目录不要求写入价格、估算或发件箱|

|写入对象|数据库间接执行|
|---|---|
|续证三表|INSERT 触发 main_bp.require_mapping_scope_writer() → use_scope_held() → use_scope_key()。保护触发器 protect_history() 只在覆盖、删除、清空时拒绝。列约束用 octet_length、isfinite。复合外键与提交时反向外键由 PostgreSQL 内部 RI_FKey_check_ins() 核对，内部参照检查不要求业务角色直接更新被引用表|
|main_bp.use_receipts|history_sequence 由数据库标识列生成。列约束用 octet_length、jsonb_typeof，外键按内部 RI 执行。protect_history() 不在正常追加时调用|
|cp6_main_owner_v1.operations|默认时间用 clock_timestamp，authority_gate 间接调用 cp6_authentication_v1.before_change() → 上述两层 acquire()。延迟检查为 cp6_location_rule_review_control_v1.command_complete()、cp6_controlled_document_v1.availability_complete()、cp6_requirement_impact_v1.complete()，最后一项先用 convert_from 解析结果。按 Owner 分流，不给报价组开其他 Owner 私表|
|仅读取或检查|身份、场地、产品及财务原件核 pg_trigger 中的采集和不可变保护，含 record_change()、immutable()、cp6_bp_finance_ref_v1.record_legacy()。读取或加锁不触发源表写函数。迁移安装者另按 pg_class、pg_roles 和 aclexplode 核直接 ACL，运行组无需安装或授权权限|

**部署放行条件**为在隔离库按启用分支建立最小权限组，用仅继承对应组权限的普通成员从入口跑完取证、续证写入、原号查回、报价选证和历史查回，核提交及撤组失权后再放行。受理、商业、财务上下文和估算外部来源按实际登记适配器另核其私有依赖，未登记不放行。本卡仅列核对清单，没有更改生产授权。隔离夹具的宽授权与撤组验证不能代替最小组实跑。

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

## 第一轮返工验证

本轮基线为 `18c4d98c3366904d1f6ad3443ad5b8cfaa784451`，含已核对的 origin/main `6222d5dd2435c82bd1bdb31dee9eaf0eb9eda633`。增量证据在 `D:/CP6-test-artifacts/WP04-42/r1-20261228T213125Z/`。以下六项新增用例统一使用 WP0442_R1_ 前缀。

|用例|原实现 red/results/p001.trx|修订后 catalog-gen/results/p003.trx|
|---|---|---|
|Inactive_observation|取证后普通观察先提交停用、再提交一致内容，旧材料仍成功追加|拒绝且证明、命令、审计均为零，旧 ISSUE 可查，同号重新取得更新材料后成功|
|Changed_business_version|证明提交后先提交另一业务版，旧证明仍能消费|拒绝且无新用途和报价消费，原证明、本人原号与旧 ISSUE 可查|
|Consistent_observation|通过|较新一致观察允许续证且不延长。届满拒绝，两侧回滚。正常选证先行时，另一连接普通观察在 IAM 根等待，提交后原消费可查|
|Foreign_keys|同户错槽、跨户同账户槽、两对审计互换均能写入|三次均得到 PostgreSQL 23503，分别核对两次作用域外键和一次审计命令外键名称|
|Ordinary_observation|通过|原样重放普通观察的响应与签认，收到 ACCOUNT_ORIGINAL_REPLAYED，三表为零|
|Valid_other_customer|错证拒绝后正确证明对照失败。测试在工程选版后才创建第二条关系，推进法人修订|两条关系都在选版前建立。同一租户、法人、修订下的另一客户有效证明被拒。相同报价改选匹配证明成功|

两次十项目 Release 构建均为 0 错误、318 个警告。测试准备顺序修正与产品修改一同编入第二次构建。迁移在 catalog-gen/results/p002.trx 通过，六类原件摘要一致，直接权限边界及撤组保持。p003 的六项新增和四项受影响回归共 10/10 通过，无跳过。回归为 WP0442_Expired_LINKED、Ordinary_member、Selection_expiry、Same_root，覆盖原期限与 CONFIRM、普通成员、最终等待后到期回滚、同根去重和保存点重取。两项首轮即通过的用例在新增准入查询及复合外键安装后验证了新输入。

catalog-gen/results/p001.trx 只用于重出目录。generated 下的 Core 目录与仓库文件仅有换行差异，依赖清单逐字节相同，见 directory-comparison.log。此次只增改约束与索引，未改变受审函数、用户触发器或迁移号。正式门禁见 catalog/results/p001.trx，目录比对、依赖清单、旧布局和两个拒绝探针 5/5 通过。合计迁移 1 项、业务 10 项、目录 5 项，本轮去重后 16 项通过，无失败或跳过。未重跑其他旧用例。
