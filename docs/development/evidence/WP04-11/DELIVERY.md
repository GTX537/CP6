# WP04-11 甲段　登记客户对整版报价的接受

## 范围和基线

本机 DEV-2，分支 `codex/wp04-11`，开工基线 `fd39299006646ef2431049080ea435aa0a0e357c`。首次启动 2026-12-29T04:28:56.406935Z。依据 [任务定义](../../task-definitions.json) 5816–5991、[任务计划](../../task-plans/WP04.md#wp04-11-报价签发客户决定与接受更正)、[报价合同](../../../design-handbook/modules/ERP-QTN-01.md) 和本轮 CARD-A。WP02-10、WP02-13、WP02-13b、WP04-10、40、41 已登记完成。42 的 #1572 在基线内，开工按派工裁定，随后在 origin/main 的 225c51f78 核实 #1575 已登记 DONE。台账及状态页由总控维护。

证据根 `D:/CP6-test-artifacts/WP04-11/a-20261229T042856Z/`。每个步骤见 steps.log 和同名日志，后端见各组 results 目录下的 TRX。构建使用该目录 WP0411.slnx 的十项目 Release、/m:2，测试用仓内 run-cp6-tests.py、PostgreSQL 18、55471–55479、--no-build、--jobs 1、每组 900 秒，逐次经 heavy-guard。仅测试夹具模拟外部权威，未操作生产或真实业务库。

## 已验证的行为

- 本地提交 `3239aa716de1d5954e6737df8f26018d914b1743`。原号按租户、主体与 Guid 值在来源、预览、签发和独立用途间互斥。沿用两种原物理地址。签发回读直接核同事务原用途，预览在绘制前后均核占号。异入口先核原件披露，保存点回滚释放临时读锁，隐藏时走空号试办且不能覆盖。过期提示保留原号，只有服务端确认宽限期结束或后继已替代才允许结束。
- red-pg 三例原来均失败，occ-pg 7/7 通过。覆盖前后顺序、第二连接在预览两次事务间占号、隐藏、空号、签发查回及到期 0/59/60 秒。occ-related 3/3 通过，覆盖真实签发丢回包、两用途和原关系续证。red-ui 1 例失败，green-ui 选中 17 例通过，未选中的 366 例不计。首次提交后的触发检查见 occ-workflows.json。
- 直接报价正一、反一和反二见 accept-pg 4/4。普通组成员从真实封存、签发后的 Q32 开始，办理 Q19、核对、Q20、Q25、Q28、Q29，撤组验证失权。关键行用 PostgreSQL 的 xmin 核同事务。原号同体只返回同一决定和首事实，异体及异标签冲突，另号同版不能再次接受。双连接只一次成功，注入 40001 后整笔重试，再丢失提交确认，查回原事实。校验拒绝不同客户、法人、版本、文件标识、摘要、长度、商业内容、部分接受、附条件、无代表权、仅改时间和来源失效，复核到期边界、暂写后到期和撤权。失败查无新增决定、事实、指针、控制、用途或接受命令。直报零消息。
- accept-red-route 无对应控制器，accept-red-migration 无对应迁移。accept-perm 8/8 通过，按 HTTP 动词和模板核动作，不增豁免。accept-migration 1/1 通过，迁移前后逐份比较十类原件，核直接读写组、读组、部分权限组、纯成员、PUBLIC 和撤组。新动作 customer.evidence.read 只加入目录，角色由部署方配置。
- I08 在隔离夹具按明确的查找坐标返回预置原件、持锁状态、权限代次和期限。模拟答复不注册到生产。真实使用 PostgreSQL 事务、身份与租约、审批、工程、估算、伙伴、PDF、原结果和审计路径。商业、组织、模板、账户与受理权威采用上游隔离来源，未实联外部服务。客户接受不登记订单、占量、信用、赢单或 F09。

## 原件、事务与锁序

按报价合同 Q20、Q22，登记接受以同一租户、环境、报价根下版号最大的已提交 SEAL 原件为准。REVISE、保存、送审和批准只推进工作稿修订。原版仍为 ISSUED 且其余条件有效时，旧预览和重新查证、预览都可用。接受不修改工作稿，建稿也不改变原版控制或当前指针。签发、独立伙伴用途、复制、撤回送审和封存保持原工作头要求。

查证、预览、登记、当前状态在原锁序的报价根内核最新封存原件和该版控制。登记提交前再核原件、ACCEPTED 控制、决定及指针。原号核对预读到已封后继、已有接受或计划到期时，持根重读后才能给出终局，直接退出，不再取前序锁。其余请求按完整顺序试办。先建稿再接受和先接受再建稿都保留原接受与后继稿。已签发或已接受的原承诺未终结时，后继封存仍由 QUOTE_PREDECESSOR_UNPROVEN 拒绝。

Q32 按本人当前范围查封版、ISSUED 控制、签发原命令、用途、清单与文件，核实际字节和长度。对客摘要按整版客户、法人、币种、有效期、行数量和单位、单价、净税含税、条款、舍入与工程条件独立投影。内部备注、成本、定价理由和私有版本摘要不参与。证据查询回执绑定主体、租户、环境、目标和观察，Q19 持门复验后保存受保护的精确计划。Q20 复读原计划和原件。控制由 2 追加为 3，每版单一首次接受，每根单一活跃指针。原头及旧文件保留。无法证明对客内容时不登记。

|入口|同一连接中获取保护的先后|
|---|---|
|伙伴独立入口|身份、范围、预定位审批人 → offer-command → partner-command → 原件判定 → 受理来源及伙伴门 → 运营图、商业、汇率、审批、工程和估算 → 报价根 → 原件、用途。|
|来源、预览和签发|沿用 [WP04-41](../WP04-41/DELIVERY.md) 的原次序，共同原号锁内增加已提交原件的双向检查。预览绘制时不持锁。跨入口披露没有递归事务。|
|Q32|身份与租约 → 报价版本和当前读权 → I08 → 报价根 → 对照封版头和控制，最终重核代表权和有效时点。|
|Q19、Q20、Q28|身份、租约及审批人 → 共同原号 → 伙伴原号 → offer-business → 有受理来源时交接根、目录及适用消息流 → BP 法人共享门、映射槽及反查、权威、角色依赖、指定续证 → 运营图、商业、汇率、审批、工程、估算 → I08 → 报价根、认领、版本、控制和事实 → 适用原件、审计与消息。根下只核已持门，最后通过 PartnerValidation.Validate 使用共同库时。Q19 不登记用途，Q28 核原用途，不以新用途证明旧用途。|
|Q25、Q29|原身份、范围、原版和当前披露权 → 证据披露及原用途读门 → 原计划、命令和事实。查回不重办交易。Q29 用 includeDecisions=true 选择接受历史，原请求仍返回原签发历史。|

## 普通角色权限

下表每个入口都需要下节“身份与范围”的全部适用权限，再逐行叠加对应业务集合。每个模式均需 USAGE，表读为 SELECT，追加为 INSERT。SHARE、SHARE ROW EXCLUSIVE 另需表级锁权限，行锁除读权外至少需一列 UPDATE。表锁不表示会修改业务数据。签发原入口见 [WP04-41 普通角色清单](../WP04-41/DELIVERY.md#丙段普通角色权限清单)，独立续证见 [WP04-42 部署前权限核对](../WP04-42/DELIVERY.md#部署前权限核对)。未核生产实授。

|入口|所需集合和操作|
|---|---|
|Q32 查客户证据|公共读、签发原件、I08 披露与持门，报价根咨询锁。需 customer.evidence.read 和 document.read。不增用途和消息。|
|Q19 预览|Q32 加 customer.decide、金额和价格写权、完整准入、现有事实查空以及 acceptance_plans 读增。|
|Q20 登记、原号核对|新登记需 Q19 的业务准入、已存计划读和提交集合。核对需 command.read，可办时试写后整笔回滚。已登记命中走查回集合。|
|Q25 原号查回、Q29 历史|公共读、签发原件、证据披露、历史用途、接受四表读。查回需 command.read，历史需 audit.read。两者均核 customer.evidence.read 和 document.read。|
|Q28 当前状态|公共读、签发原件、I08、接受四表读、历史用途及完整准入中的当前依赖复核，不写新用途。需 query、customer.evidence.read、document.read，选用续证的限制见下文。|
|伙伴、来源、预览和签发的交叉检查|原入口权限加 operations 读。命中另一入口时按该入口的历史披露集合核读权，只有可读才披露冲突。|

Q32、Q19、Q20、原号核对、Q25、Q28、Q29 均经 ExecuteOfferAsync 和 RequireDisclosure。共同核 query、command.read、price.read、source.read、报价范围和 UnitPrice、Amount 可读。有估算行还需 costbasis.read、估算来源范围和金额读权。按版读取签发文件和报价时同样核当前读权。

### 身份与范围

与 [WP04-42 身份与范围](../WP04-42/DELIVERY.md#身份与范围) 同步。每个入口进入时和提交前由 OperationsOwnerV1 核权，业务动作不代替数据库授权。

|对象|直接权限与使用条件|
|---|---|
|public."Sys_Users"、"Sys_Tenants"、"Sys_Roles"、"Sys_UserRole"、"Sys_Dept"|逐表 SELECT，核主体、租户、启用状态、角色和递归部门树。审批复核还查实际处理人和委托人。|
|public."Sys_RoleMenus"、"Sys_Menus"、"Sys_MenuAction"、"Sys_RoleAction"、"Sys_RoleFieldPerm"、"Sys_RoleDataScope"|逐表 SELECT，核菜单、动作、字段、数据范围，最终授权时重读。|
|cp6_authentication_v1.identity_admission_revisions|SELECT，核身份、组织和角色版本。|
|cp6_operations_owner_v1.department_mappings|SELECT，部门及部门树范围按业务对象映射，再核健康部门树。|
|cp6_platform_admin_guard_v1.root|报价路径 SELECT、UPDATE(revision)，acquire() 递增修订。BP 路径 SELECT 和行锁列权限，HoldIamAsync 取 FOR SHARE。|

### 公共读和签发原件

- cp6_scope_authorization_v1.environment 和 fences 读，WF_AUTH 行 FOR UPDATE。函数 EXECUTE 依次为 cp6_authentication_v1.acquire()、cp6_platform_admin_guard_v1.acquire()、cp6_scope_authorization_v1.writers_ready()。
- cp6_main_owner_v1.operations、cp6_quote_v1.bindings、claims、controls、document_plans、issued_documents 和 main_bp.use_receipts 读。核签发原件不修改暂存计划。接受四表为 cp6_quote_v1.acceptance_plans、customer_decisions、acceptance_facts、active_acceptances。I08 外部提供方未注册时拒绝，无本地假证据表。
- pg_catalog 下 pg_locks、pg_stat_xact_all_tables、pg_database、pg_trigger 读。调用 pg_current_snapshot、pg_current_xact_id_if_assigned、pg_backend_pid、current_setting、set_config、hashtextextended、pg_advisory_xact_lock、pg_advisory_xact_lock_shared、clock_timestamp、current_database、unnest、format、to_regclass、to_regprocedure、to_jsonb、jsonb_build_object、rtrim、count。

### 历史用途和完整准入

- main_bp.scopes、use_writer_scopes、bases、base_grants、option_values 读和 FOR SHARE，隔离组用 revision、primary_writer、base_cd、base_cd、code 的 UPDATE 支持。public."M_Base" 读和 FOR SHARE，public."M_Staff" 读和行版本复核。main_bp.heads、profile_revisions、relations 读。完整准入对 public."T_WebBusinessPartner"、cp6_business_partner_identity_v1.heads、versions 取 SHARE 表锁。函数 EXECUTE 覆盖 main_bp.lock_use_scope、use_scope_held、use_scope_key、use_guards_ready 和 cp6_business_partner_identity_v1.payload。
- 财务引用按需读 cp6_fin_mfg_v1.ledgers、members、contexts 并取 SHARE NOWAIT。完整准入追加 public."Fin_BankAccount"、cp6_bp_finance_ref_v1.scopes、links、versions、frontiers、guards 的读和 SHARE NOWAIT，读 cp6_fin_gl_v1.roots，旧银行资料需 cp6_bp_finance_ref_v1.bank_proof 调用 bank_material。汇率读 cp6_fin_fx_v1.series、facts、policies、bases、qualifications、source_observations、scope_events，需 gate、pin_context 及 mod、pg_snapshot_xmax、pg_xact_status。历史披露不重新办理交易。
- 运营图按 WP04-41 DELIVERY 第 269–277 行逐表取锁。SHARE ROW EXCLUSIVE 覆盖 public 下 T_Order、T_OrderDetail、T_OrderProcess、T_OrderMaterial、T_OrderProcessNote、T_WorkOrder、T_WorkOrderProcess、T_WorkOrderMaterial、T_OutboundOrder、T_OutboundOrderDetail、T_Stock、T_StockTransaction、T_WmsSequence、T_MesSequence、T_ShippingPackage、T_MaterialShortage、T_ProductionResult、T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_StockTake、T_StockTakeDetail、T_DefectRecord、T_QualityInspection、T_QualityInspectionItem、T_QcInspection、T_QcInspectionItem、M_Machine、T_MachineDowntime、T_OeeDaily。SHARE 覆盖 T_WmsRoleScope、T_Location、T_Warehouse、T_OutboundRoutingRule、T_ProductProcess、T_ProductMaterial、T_ProductMaster、M_GenericCode、M_DefectCategory、M_InspectionTemplate。
- 审批读 cp6_approval_decision_v2.decisions、cp6_approval_intake_v2.submissions。依次核 EXECUTE 的 ready 链为 cp6_approval_decision_v2.ready、ready_before_recovery，cp6_approval_tasks_v2.ready，cp6_approval_start_v2.ready、ready_before_subflows，cp6_approval_intake_v2.ready，cp6_approval_binding_v2.ready，cp6_workflow_authoring_v2.activation_ready、publication_ready、ready。工程和估算沿用原版 Q17 的技术与采用复核，不重新登记估算用途。

### 提交和间接调用

- cp6_main_owner_v1.operations、main_bp.use_receipts、cp6_quote_v1.controls、customer_decisions、acceptance_facts、active_acceptances 读增。用途表 ROW EXCLUSIVE。没有对旧决定、旧事实、旧文件的更新或删除授权。接受四表先撤销 PUBLIC 和所有非属主角色的默认表权限，再按 operations、controls、issued_documents、use_receipts 的直接 SELECT 和对应模式的直接 USAGE 取角色交集。写者另需除 issued_documents 外三表的直接 INSERT。不向仅继承组权限的成员直接授权。
- operations 触发 cp6_authentication_v1.before_change 及两层 acquire。延迟检查 cp6_location_rule_review_control_v1.command_complete、cp6_controlled_document_v1.availability_complete、cp6_requirement_impact_v1.complete。已安装触发器由数据库调用。外键检查 RI_FKey_check_ins、RI_FKey_check_upd，另用 convert_from、convert_to、sha256、encode、octet_length、jsonb_typeof、jsonb_build_array。新迁移不添加函数或触发器。
- 只核登记的守卫包括 main_bp.guard_use_business_partner、guard_use_scope_catalogue、guard_existing_root、protect_history，cp6_business_partner_identity_v1.record_change、immutable，cp6_bp_finance_ref_v1.record_legacy、immutable。检索了 pg_trigger、pg_proc、prosrc、FULL JOIN、CATALOG_UNPROVEN。未放宽未知对象拒绝规则。

### 受理、续证和有条件的工程来源

下表沿用 WP04-42 已登记的分支清单。本人续证原号和续证三表写权只用于 BP 独立续证入口。Q19、Q20、Q28 对受理来源沿用该表，Q25、Q29 只走历史披露。独立续证在本次接受事务前提交。Q19 只准备发布，Q20 登记发布，Q28 只核前驱和当前原件。

|条件|原件和读写|锁与复验|
|---|---|---|
|BP 读门和独立续证写门|main_bp.use_writer_scopes、scopes、bases、base_grants、public."M_Base" 各 SELECT|读门取法人共享锁和 scopes FOR SHARE。独立续证写门取法人排他锁和命令咨询锁，再取 public."T_WebBusinessPartner" 的 SHARE ROW EXCLUSIVE 表锁和 scopes FOR UPDATE。两者均对 bases、base_grants、M_Base 取 FOR SHARE。|
|本人原号|main_bp.mapping_renewal_commands、mapping_renewal_audit SELECT，命中后 main_bp.mapping_renewals、mapping_slots SELECT|按租户、主体、命令核对完整关联，命中另需下行档案。ReadMappingSlot 的历史分支只读|
|伙伴档案|public."T_WebBusinessPartner"、main_bp.heads、profile_revisions、scopes、bases、base_grants、public."M_Base" 各 SELECT|QuoteProfile → VisibleAsync → ReadHead 联查 heads 和 profile_revisions，按当前可读据点核验，bases、base_grants、M_Base FOR SHARE。覆盖原号、取证前置、写入及两条报价路径|
|当前映射|main_bp.mapping_slots、mapping_reverse_claims、mapping_use_guards、mapping_authorities 各 SELECT 和 FOR SHARE。main_bp.mapping_revisions、mapping_account_observations、mapping_account_identities、mapping_owner_decisions、mapping_events 各 SELECT|取证前置、写入和选证按槽、认领、守卫、两权威核验。写入和选证还查同权威的较新观察，终检仍只读|
|伙伴角色闭包|伙伴档案加 main_bp.relations、option_values 各 SELECT|取证前置、写入及选证均经 ReadUsePartnerAsync。option_values 和据点 M_Base FOR SHARE，relations 只读。每个依赖角色另过档案读门|
|追加及终检|main_bp.mapping_renewals、mapping_renewal_commands、mapping_renewal_audit 各 SELECT、INSERT|三表随 INSERT 取 ROW EXCLUSIVE。回读写集，复查当前关系、观察及共同期限。已有映射、观察、命令、决定和用途均无新增写权需求|
|报价显式选证|main_bp.mapping_renewals SELECT|按指定编号开封，终检重读。无需续证命令和审计读权。未选证、签发和历史查回均不读此表|
|历史披露|main_bp.use_receipts SELECT、伙伴档案。受理来源再加 BP 读门|HoldQuoteAsync 的 creation 为空时只核 query、result 和授权期限，ReadQuoteMapping 核法人和据点。原件命中不进入新交易运营图，不读当前映射证明|
|受理原件|erp_integration.ic_inbox_v1、ic_slot_v1、ic_handoff_v1、ic_request_v1、ic_decision_v1、ic_intake_v1、ic_command_v1、ic_execution_v1、ic_result_v1 各 SELECT|交接根咨询锁，Find 读 ic_request_v1.generation，Lookup 另读 operations。已登记报价另读 cp6_quote_v1.bindings、claims 并复核冻结路由。此处不访问发布用的 ic_generation_v1，不写控制或交付|
|新交易伙伴|BP 读门、当前映射、伙伴角色闭包与指定证明。cp6_business_partner_identity_v1.heads、versions 及 public."T_WebBusinessPartner" SELECT|法人 S，use_writer_scopes 和 scopes FOR SHARE，伙伴主表与两张身份表 SHARE 表锁。核客户和各依赖角色的身份原件|
|受理发布|erp_integration.ic_generation_v1 读增改和 FOR NO KEY UPDATE，ic_result_v1 与 ic_source_publication_v1 读增，ic_source_control_v1 读增及 UPDATE(watermark)、FOR UPDATE|交接根后取目录和报价消息流咨询锁。空位用事务锁。ic_immutable_v1、ic_preserve_original_v1 拦截更新或删除。|
|消息登记|cp6_quote_v1.outbox 读增、deliveries 追加。投递者另需读取和更新租约|只对同版 ISSUED 的真实后继登记 ACCEPTED。直报不写消息。|

以下表按实际引用累加，Q19、Q20、Q28 进入交易复核，原号和历史只核披露。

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

|条件|函数及内层调用|
|---|---|
|按引用进入的工程原件|各自的 ready() 按分支核 EXECUTE，含 cp6_engineering_baseline_v1、cp6_engineering_bom_v1、cp6_engineering_routing_v1、cp6_engineering_manufacturing_v1、cp6_engineering_iteration_v1、cp6_iteration_candidate_v1、cp6_requirement_set_v1、cp6_engineering_requirement_v1、cp6_requirement_evaluation_v1、cp6_output_relations_v1、cp6_controlled_document_v1。核 pg_trigger、to_regclass、to_regprocedure、format、unnest、current_setting|
|评审及结清分支|cp6_iteration_review_control_v1.effects_ready() → 同模式 ready() → cp6_iteration_review_v1.ready()，另经 cp6_approval_withdraw_v2.ready() 进入审批链。评审登记另查 pg_trigger、pg_class、pg_namespace、pg_proc。委托核同一控制模式 business_grants_ready() → cp6_scope_authorization_v1.writers_ready()。cp6_iteration_review_application_v1.ready() → cp6_iteration_review_fact_v1.ready() → 评审及审批链。涉及结清再核 cp6_iteration_withdrawal_delivery_v1.ready()、cp6_iteration_application_delivery_v1.ready()，后者经 cp6_approval_receipt_v2.ready()、cp6_tool_application_v2.ready()、cp6_tool_approval_fact_v2.ready() 复核审批链|
|估算与纸价|估算根和价格身份锁复用 pg_locks、pg_database 和上述咨询锁函数。纸价目录核 pg_trigger、pg_class，按合同核不可变触发器。检查保护目录不要求写入价格、估算或发件箱|
|续证三表|INSERT 触发 main_bp.require_mapping_scope_writer() → use_scope_held() → use_scope_key()。保护触发器 protect_history() 只在覆盖、删除、清空时拒绝。列约束用 octet_length、isfinite。复合外键与提交时反向外键由 PostgreSQL 内部 RI_FKey_check_ins() 核对，内部参照检查不要求业务角色直接更新被引用表|
|身份与映射|身份查询另用 jsonb_agg、bpcharsend 和 starts_with。检验 mapping_renewals、mapping_renewal_commands、mapping_renewal_audit 的保护触发器。|
|汇率|gate(uuid) 使用 hashtextextended 和 pg_advisory_xact_lock。pin_context(uuid,uuid,uuid,uuid) 以 SECURITY DEFINER 对 ledgers、members、contexts 取 FOR SHARE 并用 clock_timestamp。|

## 分块提交与验证复用

|块|本地提交|验证证据与结论|
|---|---|---|
|占号|3239aa716|前述 occ-pg、occ-related、green-ui。后续接入接受原件后，combined-pg 5/5 覆盖双向占号、绘制期间抢号、伙伴单独占号及旧签发真实写入。|
|直接接受|9b4c081af|accept-pg、accept-perm、accept-migration、accept-catalog。安装全部迁移后 Reviewed_catalog_matches_packaged_migrations 通过。读取实际安装目录与仓内登记逐项比对，未单独另存目录生成输出。|
|受理与续证|1e8fc490b|intake-red 未接入受理。intake-pg 旧受理签发通过，新增用例暴露前驱有效期精度问题。CommercialWireV1.cs 100–110 只输出毫秒，已按相同序列化选项比较，报价原期限未截短。intake-fix 2/2，覆盖续证、原件与根锁保存点。|
|F08 和原号终局|fd199bc5f|fx-red 发现受保护计划未显式保存原选率。fx-pg 3/3，含业务日命中后继真实版本拒绝、原选率保持、旧汇率暂停及普通成员。check-red 暴露测试时间截断。decide-pg 5/5，含精确端点、最早可表示的到期库时、终检失败、客户冻结、错版和撤权同体、受理、原号与回包丢失。|
|页面|fa9e479ad|accept-ui-red 缺证据入口。accept-ui 逐字段检查通过，组件初次取输入早于挂载更新，等挂载后 accept-ui-mounted 15/15。ui-ends-red 复现未提供独立核对和接受历史。最终 ui-complete 18/18，ui-linked 选中 17/17，ui-type 退出 0。未选中的 366 例不计通过。仅去除测试文件末尾多余空行后复用。|

甲段初交最后一次十项目 Release 构建 0 错误、316 条警告。后端按 TRX 的 testName 去重取末次结果，coverage.json 共 30 项通过，包含门禁。前端最终两组 35 项通过，Vitest 的筛选排除不计。每组独立排队，未跑全量。red-build、occ-build、accept-red-build、accept-build、intake-red-build、intake-build、intake-fix-build、fx-build、decide-build 各对应新的测试或产品输入，全部编译成功。无编译错误重试。测试夹具捕获构造参数产生的 CS9124 已修正。时间探针一次修正并与产品终局核对一同构建。没有将重编次数计为新派工或重置返工轮次。

### 验收覆盖与未测

|原验收|实际路径|边界|
|---|---|---|
|正一|QuoteAcceptanceRacePostgreSqlTests.cs 的 Ordinary_member、Draft_keeps、Draft_commits、Acceptance_commits、Concurrent_acceptance、Commit_loss。首次接受、同号重放、异号双连接、按原号恢复。只追加一次 SALES_CONFIRM 和一次事实。|代码没有订单、配额和赢单写入，未联验后续 H07。|
|反一|同文件的 Evidence_mismatch、Newer_seal、Frozen_customer、Acceptance_pins 和 QuoteAcceptancePostgreSqlTests.cs 的 Intake_requires。上界前一刻允许，到达上界拒绝。已封后继、冻结、换率、证明失效和失权不能用旧许可。|真实 REVISE 不改变原签发版。甲段的 SealOffer 仍拒绝替代已签发或已接受的前版。仅在隔离库模拟已封后继，未实现乙段撤回。|
|反二|同文件 195，逐项变更或移除客户、法人、文件、版本、代表、证据引用、范围、时间、附加条件与摘要。|I08 由隔离来源提供。无生产 I08 时新办理拒绝，Q28 不给已确认结论。|
|正二|原接受和历史接口保留。|拒绝、停止、再协商、更正、既有订单责任等后续场景按出口表续接。|

受理来源取同一冻结路由，只对该版 ISSUED 发 ACCEPTED。按原单价格、币种、有效期和前驱摘要登记第三序。净额固定四位，税和含税额为 null，核 I13 全链、回放、重投和原号。普通组成员从续证到提交及查回，撤组后失权。隔离用例将验时时钟推进至初始观察的十分钟右端点，再用真实独立续证和指定证明办理。单做 CONFIRM、只续未选、等待后到期都不放行。未把该时间探针计为真实连续数日或全部其他来源同时跨日的成功联验。未在生产注册模拟源，未连接生产证据、真实客户机构或 CRM 接收端。F08 经过 FIN-FX 版本、适用日期、用途、币对、账套、控制和时间线核对，未调用 F09 冻结。过期与已接受报价不能借本次登记自动撤回或替代。

### 当前状态的已知限制

受理报价的 Q28 依赖十分钟有效期内的客户关系证明。证明过期后页面显示“当前接受状态未确认”，已登记的接受和历史仍然保留，不能据此判定接受失效。WP04-12 下单前须重新续证并复核当前关系、报价和接受事实，不能仅凭本页状态放行。核对使用续证登记的接受时，缺少 customer.decide 权限的人员会收到 404，不能据此认定没有登记。

## 页面核对与原号去留

工作稿沿用最近封存版号。页面单列当前已签发版本和版号，送审、待撤回及待应用决定期间也可办理。查证和提交前均按版读取封存原件，核对当前主体、报价根、修订先后与签发文件，客户、币种和金额取自封存版。原号重试仍须在页面锁内核实原请求可办且版号一致。

普通成员用例按服务端真实类型序列化接受回执，隔离样本 acceptance.json 已固化进 QuoteAcceptancePanel.spec.ts。界面按 head 的 recoveryScope 和报价根存最小可重发原件，身份戳只用于在途检查。身份切换撤下界面并按主体隔离保留记录。存档包含原号、原正文、版本、强标签、状态及已发送标志，不持久化查询证明、文件或下载票据。

|入口|核对内容|缺字段处理|
|---|---|---|
|取证与预览|quoteAcceptance.ts 41–80。实际签发文件与查询回执逐字段相符，核主体、客户、法人、报价净额、文件摘要、答复范围与所选续证。再次查证的查证票据及期限因重新签发可变，提交时仍核原计划期限。|必填逐侧 Object.hasOwn，空串、null、非法时间、非有限数和错误 Owner 均不采用。可空续证编号允许缺省或 null。|
|直接回执、按原号查回、核对|quoteAcceptance.ts 81–104。先比完整请求和强标签，再核登记人、决定、首事实、作用编号和摘要。UUID 按值比较。|缺原文或回执字段均不显示成功，不清号。逐个去除必填字段，并测双方同缺与单侧缺。|
|历史与当前|quoteAcceptance.ts 105–122。历史逐项核实文件和当前目标。已知接受时与原事实比较，未确认不带证明和观察时间。|只接受合法且一致的回执，撤权清视图。|

QuoteAcceptancePanel.vue 153–186 统一处理改证、改续证、身份变化、换单、换版、换头和多标签页事件。230–325 重取证据、预览、提交前再取证和同步保存。撤权、查询失败、清空旧预览、成功或确认回滚均不将旧许可带入新请求。提交、重试及结束取浏览器锁，查回和核对不等待写锁才发查询。查回后仅在取得锁且本地原件仍相同时清除。断线、存储不可用、页面锁不可用、查询失败各有提示。

|服务端或传输结果|首次发送|曾经未明后的重试|用例|
|---|---|---|---|
|登记成功|完整匹配后清号|核对命中或重放同一事实后清号|QuoteAcceptancePanel.spec.ts 139、240、384|
|登记前 400、422|原号和回滚证据一致才清，重新核对|保留原号，继续查回或核对|同文件 357|
|登记后异体冲突|保号，单独核对|保号，复核冲突后本人结束|357、407|
|确认回滚 503、暂时失败|保号，核实可办后原文重试|保号，仍须核对|357、407|
|断线、回包错误、缺禁止缓存头|保号，不自动发送|保号，按原文查回|217、240、357|
|404、权限变化|保号，撤下敏感视图，恢复权限后查|相同，查空不证明没有登记|271、328、357、384|
|来源或预览变化、过期|明确本次回滚且原号相符才清|保留。只有固定预览到期、不可逆后继或真实原号异义，经本人再次核对才能结束。后继草稿不终结原号。|139、295、328、357、407|
|另一页换号、身份变化、迟到|作废在途显示，不覆盖另一页|同样按主体和请求序号再核|240、271|

未用浏览器直连生产页面。前端通过 Vue 组件、真实服务端样本和模拟网络响应验证。未以模拟自相矛盾的响应放宽后端合同。本段不提供更正、撤销或下单按钮。

## 主线接合

本地任务只改报价、对应测试与证据。未推送、未操作 PR、台账、席位、其他工作树或远端自动化。未更新生产、发包或执行真实库迁移。主线 95b602379 已合入 WP10-10，随后 63ffc2e6a 更新台账和任务定义，迁移登记已是 20270106110000。git merge-tree 预演只报 IdentityDirectoryCoreCatalogV1.json 尾部迁移列表重叠。证据根 IdentityDirectoryCoreCatalogV1.joined.json 由两个方向分别构造并逐字比较，join-check.txt 核对候选目录 396 个迁移名与主线加本卡的迁移源码集合零差异，末尾顺序为 20270106100000_TransferManagedMoveV1、20270106110000_QuoteAcceptanceFactV1。此文件只供接合核查。未在本分支合入主线，未将两条并列迁移一起安装的验证计为通过。总控接合后应按新输入复核目录、迁移和受影响的共同 Owner 路径。
接合更新（2026-12-29）：已在本地合入主线 `63ffc2e6a`，原生成器确认调拨后紧接报价接受迁移，十项目 Release 构建及身份目录与依赖、权限目录与种子、普通成员、受理续证、报价迁移和调拨目录共 25 项定向检查通过，证据见 `D:/CP6-test-artifacts/WP04-11/join-20261229T070133Z/`。

## 甲段第一轮返工

本轮基线为接合头 `30aafdc1f`，证据根为 `D:/CP6-test-artifacts/WP04-11/r1-20261229T075104Z/`。以下结果更新初交中关于后继草稿的结论。

|检查|本轮证据|
|---|---|
|封存版与工作稿|red-draft 4 条分别复现查证失败、旧预览误判终局、建稿先提交时拒绝接受、接受先提交时当前状态未确认。accept 首次 8/9，含已封后继拒绝旧预览、重新预览及查证。双连接均经 pg_blocking_pids 核实第二个写方实际等待，提交后草稿保留、指针指向原事实。|
|独立伙伴用途与后继封存|accept 中 Draft_keeps 已完成查证、预览、登记、查回、历史和当前状态。额外的独立用途检查排在登记之后，先命中同版 SALES_CONFIRM 去重。将检查前移至登记前，保持 QUOTE_STALE 断言并核零写入。仅重编测试变更，probe 1/1，含批准后的后继封存拒绝及原事实复核。|
|共用检查与迁移|shared 3/3，覆盖受理续证、独立伙伴用途和手工签发。red-migration 复现非属主默认授权残留，migration 1/1，覆盖四表默认授权、直接持权交集、撤组和旧原件摘要。|
|页面|red-ui 2 条及 red-workbench 1 条复现查证入口缺失。ui-accept 20/20、ui-workbench 选中 6/6、ui-type 退出 0。模拟后继草稿变更币种、无合计、错版读取、原号重试及送审中的操作边界。未选中的 378 条不计入结果。|

catalog 的身份目录和依赖检查 2/2。按 TRX 用例名取末次结果，后端 15/15，无跳过，详见 results.txt 和 coverage.json。三次十项目 Release 构建均为 0 错误，前两次各 316 条警告，修正测试次序后增量构建 239 条警告。第三次只改一条用例，复用其余相同输入的成功结果。

## 其余验收出口

|责任方|范围|
|---|---|
|WP04-11 乙段|正二及反一的拒绝、客户撤销、公司撤回、再协商，终结与采用责任核对。过期不自动撤回。|
|WP04-11 丙段|正二及反二的接受更正、证据修订、影响事件、争议和历史补证。|
|WP04-12|还需 WP04-14 和本卡余项完成，接 Q23、Q24、Q33–35、I10、I11、H07，订单草稿、配额、尾差和不重复扣量。|
|WP14-02|CRM 入站、转化、商业交接和原链恢复。|
|WP14-03|报价订单、需求释放与计划转单联验。|
|WP14-06|财务原义务、退货纠正及关账闭环。|
|WP14-08|跨域撤权、未确认、迟到及恢复专项。|
|WP14-09|PostgreSQL 旧写者兼容、迁移及应用回退演练。|
