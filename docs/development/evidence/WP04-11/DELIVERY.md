# WP04-11　整版接受、客户决定和重新谈价

## 甲段范围和基线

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

### 当前状态与受理报价重新谈价的已知限制

受理报价的 Q28 依赖十分钟有效期内的客户关系证明。证明过期后页面显示“当前接受状态未确认”，已登记的接受和历史仍然保留，不能据此判定接受失效。WP04-12 下单前须重新续证并复核当前关系、报价和接受事实，不能仅凭本页状态放行。核对使用续证登记的接受时，缺少 customer.decide 权限的人员会收到 404，不能据此认定没有登记。

受理来源的首版和后继版在保存、封存、签发、登记接受时均核十分钟关系证明，同版 CONFIRM 不延长期限。乙段没有覆盖过期后的再谈，丙段首版缺办证入口且审批受选源票期限限制。经丙段第一轮返工，正式报价页可凭受理账户办理续证并明确选用，已保存的稿件跨日审批仍核各来源自身期限。外部账户、签认、专业证据和商业来源须可用，缺少权限、证明或有效来源时不能继续。详见下文“跨日再谈与续证”。

## 页面核对与原号去留

工作稿沿用最近封存版号。页面单列当前已签发版本和版号，送审、待撤回及待应用决定期间也可办理。查证和提交前均按版读取封存原件，核对当前主体、报价根、修订先后与签发文件，客户、币种和金额取自封存版。接受重试仍须在页面锁内核实原请求可办且版号与当前版一致。历史版停止操作见乙段原号处理。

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

## 乙段　客户停止决定、公司撤回和后继草稿

从 #1577 合并头 `8d4e7d3bcc4a75b7ac4d7384df9f0801ab7e96a2` 续接，以下内容更新甲段中尚未交付停止和再协商的说明。证据根为 `D:/CP6-test-artifacts/WP04-11/b-20261229T090057Z/`。甲段时间、返工和验收记录保留。

|业务入口|本次处理|不改变的原件|
|---|---|---|
|Q32、Q19、Q20|从 I08 取准确动作。REJECT 只接 ISSUED，REVOKE_ACCEPTANCE 要求同版原接受和后来独立的撤销证据。另核客户、代表、法人、整版文件、文档字节摘要、内容摘要、时间、授权和计划。只有接受需要 SALES_CONFIRM 和新交易有效期。|原 ACCEPT、首个 PROVEN、原文件、报价正文、金额、原 BP 和 EST 用途。|
|Q21|公司凭原因及该版控制强标签撤回 DRAFT 或 ISSUED。客户已接受时请办理客户撤销。到期不会自动撤回。|当前工作稿、其他版本的控制和活跃接受指针。|
|Q22、已登记的 REVISE、Q13|当前封版的根标签和准确原版建立同根后继工作稿，保留行身份和父摘要，清旧审查及选源。旧入口不能跳过协商权限。重选来源、重新审批后才可封存，ParentVersion 精确指向前版。受理来源另受上文十分钟证明限制。核每个祖先的终结和采用清单。|建稿不改变前版承诺。已签发先撤回，仅事实未证不能替代，有在用来源或缺清单不能封新版。|
|Q25、Q29、Q28|原号披露和正式历史使用当前身份与读权。历史按第 3 次控制与 Fact1 查回原接受。includeDecisions 返回依序的决定，includeControl 返回准确版控制。当前门仍须有效指针，停止后不提供当前接受证明。|历史有效不代表现在可新用。没有用浏览器时钟或更新时间推断状态。|

### 锁和持久化

所有动作仍在同一个 PostgreSQL 原生 RC 事务中。先取得可信身份、授权和租约。Q32 先保护证据后持根。停止预览在持证前取计划原号。写方按主体和原编号取 offer-command，只重放已提交的同义结果。跨入口查到原件先用原披露门，隐藏冲突的披露探针回滚保存点。仅协商再占同一地址的正式操作锁。共同顺序为 offer-business、适用的受理根和消息流准备、适用的 I08、报价根、准确版和控制、接受事实和采用清单，最后写控制、决定、影响和适用消息。后继封存保留 Q13 原有审批人、商业与工程估算锁序，根内只读终结和采用原件。采用方沿用同一 root 和事务内锁登记。提交前复读原件和共同库时，40001 整笔重试，确认丢失仅按原号恢复。

前滚迁移 `20270107100000_QuoteDecisionStopV1` 紧随甲段。放开停止行的空用途，约束接受必须有用途、拒绝和撤销不得有新用途，每版最多一次客户停止，控制修订唯一。只给直接持有相关原件读增权限和模式使用权的角色增加活跃指针 DELETE。未新建表、触发器、函数、角色或生产模拟服务。使用 operations 中受保护的原命令、审计、采用清单与逐单 OrderSourceStopped，原件摘要和实收请求头随原号保存。新接受的首份清单在同一事务登记。找不到清单或校验不全时不能声称没有采用。迁移不为旧接受猜测清单。

受理报价只沿冻结路由，发布前后核前驱摘要、版号、控制、四位净额、币别与有效期。停止取原封版金额，不按当前价重算。直报不发 H06，停止历史版不回退当前流。报价侧只记录影响，不更改已用订单、回执或配额。后续 WP04-12 必须在相同根锁内同步核报价决定，登记对应的真实订单、用途和责任，并办理有据释放。

### 乙段逐入口权限

以下各行均另需上文“身份与范围”和“公共读和签发原件”所列的模式 USAGE、函数 EXECUTE、行锁与表权限。每个入口均查 public 下 Sys_Users、Sys_Tenants、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_RoleMenus、Sys_Menus、Sys_MenuAction、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope，以及 identity_admission_revisions、department_mappings、root、environment、fences。共同需要 query、command.read、price.read、source.read、组织范围和金额单价读权，含估算行须 costbasis.read、估算范围和金额读权。新动作只入菜单动作目录，不预授任何角色。

|入口|附加动作和逐表权限|
|---|---|
|Q32 停止证据|customer.evidence.read、document.read，I08 原件和代表权，controls、issued_documents、document_plans、operations、use_receipts、customer_decisions、acceptance_facts、active_acceptances 读。页面先按版读签发文件，工作稿还先按版读正式报价。确认前锁内重读。|
|Q19 停止预览|Q32 加 customer.decide 和 acceptance_plans 读增。停止证据及预览不经受理读门，预览成功不保证能提交。|
|Q20 停止和核对|Q19 读权与动作，加 bindings、claims 读，operations、customer_decisions、controls 读增，只有撤销才精确删除指向原接受的 active_acceptances。计划只读。逐单影响写 operations。受理来源按下文区分当前版和历史版。|
|Q21 公司撤回和核对|control、bindings、claims、controls、operations 读，controls、operations 增。已签发时还核 document.read、issued_documents、document_plans、use_receipts 原件。未签发时核没有签发清单。页面提交前先读正式工作头，工作稿还读原封版，再以 includeControl 读控制，须 audit.read，受理来源还须 commercial-intake 的 query、result 和伙伴 mapping.read。|
|Q22 重新谈价和核对|negotiate、edit、金额单价写权，bindings、claims、controls 读，operations 读增。页面锁内先读正式工作头。受理来源建稿及核对还须 commercial-intake 的 query、result 和伙伴 mapping.read。已登记封版的旧 REVISE 另核 negotiate。未登记仍沿用旧合同。|
|Q13|原封存全部权限另加 controls、customer_decisions、active_acceptances、acceptance_facts、operations 读。|
|Q25 原号与 Q29 历史|原号按本人核 command.read。历史须 audit.read，includeDecisions 即使为空或只有公司撤回也须 customer.evidence.read、document.read。页面查客户决定历史还按版读签发文件。读 bindings、claims、controls、operations，客户决定另读 acceptance_plans、customer_decisions、acceptance_facts 和对应证据。原接受沿用上文历史用途披露。受理来源另核下文受理读权。|
|Q28 核对当前状态|页面按当前版读 readiness，沿用上文 Q28 的 query、customer.evidence.read、document.read 和当前依赖复核，不能用历史记录替代。|
|受理读权|ReadOrigin 核 commercial-intake 的 query、result，均须覆盖法人、必读字段和 requestReason，并核伙伴 mapping.read、法人和据点范围，见上文 BP 读门。适用于控制读取、Q22、历史版停止、动作原号查回及历史披露。无需选用当前映射证明。|
|受理停止与冲突|当前版停止核 commercial-intake 的 query、result 和上文受理原件、受理发布、消息登记各行，含冻结路由、目录与流锁、outbox 读增、deliveries 增。历史版停止只核受理读权，不续发消息。两者均不增续证或新用途。核对未命中时按办理路径试写再回滚，已登记及跨入口原号冲突按命中原件的披露清单核权。|

### 乙段页面核对与原号处理

同一报价和同一办理身份共用一份未决记录。登记前在页面锁内重新读取客户证据，或完整读取工作头并复核封版控制。新请求只在这些检查完成后分配编号。在网络写入前同步保存 UNKNOWN、主体、根、版号、原编号、原文和强标签。刷新只恢复，不自动发送。换身份撤下视图，原记录按租户、环境、经办人及代办人隔离。对本人标识 SELF 使用 quoteOwner 规则，金额和来源等原件逐项核对。

新版封存后，先按原编号查回或核对。公司撤回、客户拒绝、客户撤销仍针对原版。只有本人选择重试，且锁内再次核对返回与原请求完整匹配的 NOT_OBSERVED，页面才按原版地址、原编号、原强标签和原文发送。重试收到 412 也要保留原号。若核对确认原控制已变或出现其他终局，由本人点击“再次核对并结束原请求”，复核仍为终局才清号。接受和重新谈价不能越过已封存的后继版重发。旧版回执标明所属版本，处理完原号后不再挡住新版的客户答复和公司撤回。

|页面路径|核对和作废入口|缺字段处理|
|---|---|---|
|客户证据、预览、确认|证据编号、续证编号或公司操作变化作废旧预览。动作必须与证据用途相同，只有 ACCEPT 可选关系续证。重取的 proof 和 expiresAt 随查询新签发，提交仍使用原计划。|身份、客户、法人、整版文档、证据引用及代表、时间、用途、强标签缺失或不符均不提交。|
|公司撤回、重新谈价|选择动作、取消、改原因清理未发草稿。锁内重取完整报价，剔除仅写回执携带的 request，身份另按 quoteOwner 核实。撤回还读控制。重新谈价核实草稿标签比原修订增加一次，成功后按原根重新读取。|原因、根、版本、控制、金额币别或摘要缺失不发送。撤回没有草稿标签，协商必须有。|
|原号直返、核对、查回|共用 matchesCommand 和 matchesOutcome，按原请求核经办人、动作、完整正文、强标签、决定、控制后继和登记时间。新旧单据、根、版本、头、阶段、身份、跨页存储及卸载使在途响应失效。|双方分别用 Object.hasOwn 核必填、非空和有限数字。双方同缺、单侧缺、错 Owner 均拒绝。可空原因、客户请求、草稿标签和续证号按动作区分。|
|历史与当前|接受和撤销按先后展示，原事实与当前状态分开。没有正式件时只显示最近封存版，不暗示已经签发。|原件、文件或历史顺序不符不展示。未知状态不带观察时间和证明。|

|响应|首次发送|曾经结果不明的重试|组件证据|
|---|---|---|---|
|成功、已登记|整份回执匹配才清号|同一规则，查回也可清号|真实回执逐叶、公司操作、接受回执和当前状态|
|写入前业务拒绝、来源变化|400、409、412、422 仅 no-store、同号、明确回滚且非异体才清号，重新核实|保留原号，按原文核对，撤权时先恢复权限|首次或重试的回滚矩阵、原号异体|
|明确异体冲突|保号核对|保号，复核仍冲突才由本人结束|原号指向别的操作|
|确认回滚 503、暂时失败|保号，核对允许后同号同体重试|同左，不将暂时拒绝标成终局|回滚矩阵、暂时拒绝|
|断线、无缓存保护、响应不匹配|保存 UNKNOWN，查回|保号，继续查回|提交前持久化、公司操作|
|404、权限变更|撤下受限显示，保号|保号，查空不证明没登记|权限撤回、刷新和查回|
|预览超时、不可逆后继|若已证首次回滚可清号，否则核对|保号，复核终局后本人结束|预览过期和原号去留|
|换人、换单、迟到|原身份保号，新主体看不到|同左，旧响应不更新页面|换身份、跨页、卸载后查回|

未联验生产 I08、实际 CRM 投递、生产数据库授权、实际 H07 订单与配额。所有客户证据、受理机构、时钟和已采用来源均为隔离夹具。采用方在 PostgreSQL 写入受保护的清单及订单、回执、分配标识和原件摘要，停止事务逐单记影响。没有模拟出真实 Sales 转单功能。报价原件、审批、工程、EST、BP 用途、目录、消息、提交及恢复使用产品路径。前端使用 Vitest、实际 Vue 组件及模拟网络，四份动作回执取自隔离库真实类型序列化。

### 乙段验收与证据

各组位于本段证据根，后端按 results 下的 TRX 同名用例取最后结果。隔离库首次排队时 55476 无法绑定，actions、migration 两次都在开库前退出。此后在批准范围内只用 55471–55475。测试器、十项目 Release /m:2、组件和类型检查均逐步经过 heavy-guard，普通测试使用 --no-build、--jobs 1、每组 900 秒。没有跑全量或 Actions。

|验收|用例及结果|
|---|---|
|正二、反一，AC077–081|red 缺迁移，拒绝及撤销证据不被甲段接受。actions-pg 首次 9/12。checks-pg 对变化和新增输入 9/9。Reject_requires 核动作错、缺证、仅改时间、旧接受许可、同号异体、40001 和确认丢失。Revoke_preserves 核原号、首个事实和历史原件。Expired_and_frozen 核过期、伙伴冻结及旧价格失效仍能停止，漏写决定后全笔回滚。|
|AC149–151|Two_orders_before_stop 与 Stop_before_second_adoption 两个先后，核两份在用来源、逐单影响、不新办、在用不替代。Acceptance_wins 和 Withdrawal_wins 证明接受和公司撤回只有一个成功。Seal_first 和 Withdrawal_first 验证未撤回不能封存，先明确撤回才可封存，后继稿须重新审批。Negotiate_after_rejection 按新价重取工程结论后重新送审并封存，前版摘要不变。|
|AC198、204|Unproven_alone 在单独的临时库放开首事实的两条检查，仅用于模拟丙段未证修订和撤下控制。原版仅失效力不能替代，真实客户撤销后仍需完整采用清单，缺清单拒绝，复原后封存成功。当时产品未放开首事实约束。丙段实测见下文。|
|原链和回归|Intake_rejection 验证 DRAFT、ISSUED、REJECTED、新版 DRAFT 连续四条，原三条不变。related-pg 6/6，含甲段普通组成员、证据和旧预览、后继工作稿、模拟已封后继后停止历史版、受理续证、签发和原件下载。|
|迁移与目录|migration-pg 1/1，14 类旧原件摘要、直接权限、纯成员及撤组。catalog-pg 2/2，身份目录与依赖逐项一致。|
|动作和路由|perms 18/18，控制器按 HTTP 动词和模板逐一核对，菜单动作精确匹配，既有角色授权集合不变。|
|逐单影响回滚|impact-pg 注入第二单漏写，首次返回 409，混淆清单缺失与写失败。修正为 TECHNICAL_RETRY 503 后 retry-pg 1/1。确认原接受与活跃指针保留，决定、命令和第一单影响无残留。同号重试后逐份核模拟订单、采用回执和原配额摘要。|
|页面|red-ui 3 条失败，ui-votes 3/3。ui-actions 25/27，两条公司操作因 SELF 被误按 UUID 比较而拒绝。修后 ui-company 2/2。ui-related 选中 3/3，未选中项不计。首次类型检查发现断言误用 get().exists()，改为 find().exists()，ui-type 与最终 type-final 均退出 0。|

过期用例初次比较了库时无法表达的亚微秒，调整为精确微秒并保留已越过报价期限的断言。采用在前的用例实测首等为事务锁，调整为核实际等待类型、阻塞进程、独占咨询锁和最终结果。改价后旧工程结论绑定原正文，保留旧结论拒绝断言，改走新正文的工程提交。以上经 checks-pg 验证。迁移和目录输入未变，复用 migration-pg 和 catalog-pg。原号切点与事务内根锁登记沿用甲段 intake-fix/results/p001.trx 中 WP0411A2_Command_cut 的结果。

后端按用例名去重后 41 项通过，无跳过，见 coverage.json。前端接受和动作组件 27 项、工作台 3 项通过。十项目构建 red-build、actions-build、checks-build、impact-build、retry-build 各有不同输入且均为零错误，最终 314 条警告。checks-build 补充工程结论、时钟和并发探针，impact-build 只增加第二单漏写用例，retry-build 只修正该异常分类并收紧错误码断言，复用未受影响的成功结果。未运行全量。

本机只向登记分支交付。本轮开工后跟踪引用 origin/main 前进至 `5da8cbd27283cb2219099c5dee73a532a8286ef7`，#1578 新增差异 22 个路径，与本段 25 个路径无交集。未将该主线合入分支，也未将组合输入计作本轮实测。按派工不自行推送、操作 PR、台账、席位、生产库或部署。

### 乙段第一轮返工增量

本次基于已合入 #1578 的 `70a09b1d2`，证据在 `D:/CP6-test-artifacts/WP04-11/r1b-20261229T110043Z/`。未修改服务端实现和迁移。

- red-ui 的 4 项、red-votes 的 2 项均复现锁内核对后没有重发。red-accepted 另复现旧版接受回执挡住新版撤回。修后 green-ui 选中 29 项均通过，含 8 项新增用例，另外 6 项未选中。type 退出 0。组件使用模拟网络，覆盖旧版停止原号重发、明确拒绝后复核、改原文、换人、换报价、迟到响应及新版入口恢复。
- 十项目 Release 构建一次，316 条警告、0 个错误。successor-pg 只跑新增的 WP0411B_Withdraw_then_issue_and_accept_successor_preserves_first_history，隔离 PostgreSQL 通过 1/1。直接报价第一版签发后撤回，第二版重新审批、封存、签发并登记整版接受。核对第一版封存摘要、控制、撤回历史及签发和撤回原号，均未改变。客户答复及外部来源沿用隔离夹具，未联验跨日受理报价。

## 丙段一　受理报价显式选用续证

从 e8269f34e75e54a3ae7a9538a6709fd358146bd8 续接。丙段首版只接通了已提交续证的选用，页面没有办理入口，审批超过选源票期限仍会失败。两个限制由下文第一轮返工处理。经办人按本次操作主动选证，服务端不查最新号、不自动续期。另号复制、普通报价写入口、预览和送审不接受选证。未选时不序列化新增字段，沿用原观察和原件摘要。直接报价不允许选证。

选源票受保护的 Criteria、保存请求、封存请求与版本内容、签发原件与伙伴用途逐一核对 MappingRenewalId。封存后的版本可查回该引用，换键重放原封存不得替换引用。正式文件不暴露内部续证号。关系已改、较新相反观察、守卫或签认失效、过期等沿用 WP04-42 的拒绝分支。独立伙伴 ISSUE 不能利用新入口。

### 逐入口权限和锁序

下表每行都包含上文“身份与范围”“公共读和签发原件”“受理、续证和有条件的工程来源”的适用表、函数和锁。每一入口均核 public 下 Sys_Users、Sys_Tenants、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_RoleMenus、Sys_Menus、Sys_MenuAction、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope 的 SELECT，以及 identity_admission_revisions、department_mappings、environment、fences、root。范围门查部门树和映射，fences 行锁，root 更新 revision。逐模式 USAGE，行锁另需列 UPDATE，表锁和函数执行见上述清单。受理来源查 commercial-intake 的 query、result、法人和必读字段，以及伙伴 mapping.read、法人和据点范围。四张映射锁表、映射修订、观察、身份、决定、事件和伙伴依赖沿用上述清单。选证只增加 main_bp.mapping_renewals 的 SELECT，不要求独立续证写权。未新增角色、授权、表或函数。

|入口|动作、原件与具体顺序|
|---|---|
|选源、保存及未登记原号试办|query、command.read、edit、price.read、source.read、金额与单价写权和草稿范围，估算行加 costbasis.read。保存先占共同原号。受理根和冻结路由 → BP 法人共享门 → 映射、伙伴和依赖、指定证明 → 运营图、商业、汇率、估算 → 报价根。选源只读，保存写 operations、bindings、claims 与选源记录，沿用 [来源存储权限](../WP04-41/DELIVERY.md#事务与权限)。|
|封存及未登记原号试办|基础读写同上，动作为 version.seal 和 confirm。先预定位审批人、占共同原号和 offer-business，在 BP 前准备受理发布，之后按原序核审批、工程、估算和报价根。根内核前驱、终结和采用清单，登记封版、控制和适用的 H06。沿用乙段 Q13 清单。|
|签发及未登记原号试办|issue、document.read，逐表见 [签发权限清单](../WP04-41/DELIVERY.md#丙段普通角色权限清单)。审批预定位 → 共同原号、伙伴原号、业务锁 → 受理发布 → BP 及依赖、证明 → 运营图及专业门 → 报价根、文档、用途、控制和 H06。|
|已登记原号和历史|复用各自原件的披露门，先核原业务读权和受理来源，签发另核伙伴用途和正式件。无新用途、无续期。|

各写入口均在最后一次等待后使用共同时点复核右开期限、已持门和当前观察。根后不补早序锁。页面以身份、报价、版本及原号隔离未决请求。修改交接标识、来源类型、续证号、工作稿或切换目标都会使选源票失效。保存和封存比较完整原文，签发以 sameIssue 比较计划、模板、摘要、长度与选证。缺字段处理沿用原校验，原文有选证而回执缺少或不同均保号。首次签发有同号、no-store 和明确回滚证明的关系拒绝可重新选证，重试和未明结果仍保号。

### 第一块验证

证据根 D:/CP6-test-artifacts/WP04-11/c-20261229T153142Z。red-pg 两条新例在读取旧封闭合同处失败，red-ui 两条缺输入框。renew-build 十项目 Release，316 条警告，零错误。renew-pg/results/p001.trx 6/6、无跳过。WP0411C1_Intake_renegotiation_pins_renewal_until_acceptance 先把验时时钟推进一天验证拒绝，再置于原证明右端与续证有效窗口交集。实跑拒绝后协商、错号、未选、次份续证替换、到期、显式保存、审批、封存查回、签发与接受、解除映射后的保存拒绝。WP0411C1_Manual_and_independent_issue_cannot_select_a_renewal 验直报和独立用途。另验 WP0411B_Intake_rejection、WP0411A3_Intake、WP0441C_Manual_issue、WP0442_Expired_LINKED。未实测外部机构或所有来源同时跨日。renew-ui 7 项通过，379 项不在筛选范围。renew-type 退出 0。测试按本段逐步取锁，见 steps.log。

## 丙段二　接受证据更正

第一块独立提交 `769cfa2b01adddca807a86f7f38c6b17183b7823`。本段沿用原接受决定、正式文件、量价、订单和分配。更正新增的是证据修订，不替客户作撤销决定，不创建交易用途，不发赢单。I18 由独立提供方按租户、环境、经办人、根、原版、决定和评估编号返回有权读取的评估。无注册时拒绝，隔离库中的 I18 和 I08 使用预置材料及同一原生事务，未注册到生产。换证要求两方核实同一客户、原版、正式文件和整版对客内容。代表、答复及收到时间以新证据为准，仍不得单改时间。

### 原件与并发

- Q42 写 CORRECTION_READ，Q43 在同一报价根上重核原评估和原始接受，展示全部采用回执和分配，写 CORRECTION。两类计划都绑定经办人、当前事实、控制标签、工作稿、最新封版、独立停止、活跃接受、采用集合、授权及评估版本。提交前使用共同数据库时点复读。只有持锁且证据完整的计划可以执行。数据库允许无协调方的 UNPROVEN 读记录，禁止附带伪证明，也不允许派生可执行计划。
- Q44 在共同原号锁内先核已提交终态和读权。同号异体或不同有效前提头返回 COMMAND_KEY_REUSED。保留实际收到的控制、事实、空意图头以及原号，受保护原件另绑定规范化头、方法、路由和完整正文。Fact 标签准确绑定原决定和正整数修订。缺少前提返回 428，弱标签、列表、重复、星号或控制字符返回 400。新号目标不符返回 PRECONDITION_BODY_MISMATCH。
- 新提交按身份与租约 → offer-command → offer-business → 适用的受理根、目录、消息流 → 历史披露、I18、适用的 I08 → 报价根 → 控制、事实、活跃指针和采用集 → 原件、逐单影响及适用 H06。预定位只确定是否准备 H06，根内重新核对全部前提，变化则回滚。试办重用同一路径，明确回滚。40001 由外层整笔重试，提交结果未知仅核原号。采用方先核已提交视图，持同一根，确认事实全链、指针和准确证据，再判断能否使用来源。接收影响只按决定串行，不反向拿报价根。
- 根修订由工作稿修订与各版追加的更正数量组成，每次更正递增一。事实保留原决定，追加前驱摘要和准确修订。已证换证只推进事实与指针。未证撤下时仅移除本决定的指针，控制追加 WITHDRAWN。有据恢复仅限当前头、仅因本链撤效、无独立停止、其他活跃接受和祖先争议。后继工作稿不妨碍恢复。已封后继和独立停止仅可更正历史，争议时当前读取不返回已确认。只有受理来源当前控制实际转换才沿用原版净额发布 H06。
- I19 由 operations 存完整事件、逐单责任和接收记录。租户、报价、决定与 FactRevision 唯一，业务地址由决定和修订生成。接收时核已提交事件和原文，缺前驱记 WAITING_PREDECESSOR，异体记 CONFLICT。补齐前驱后允许重投，重放不覆盖新结果。未证只产生 BLOCKED，重新证明只产生 OWNER_REVALIDATION_REQUIRED。缺第二单时与事实、控制、原号和首单一起回滚。未实现 WP04-12 的真实转单、配额、释放或销售端调度。

### 普通角色与前滚迁移

每行均需上文“身份与范围”“公共读和签发原件”“历史用途和完整准入”及有受理来源时的“受理、续证和有条件的工程来源”对应的读门、表锁、行锁和函数。每个入口均查 public 下 Sys_Users、Sys_Tenants、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_RoleMenus、Sys_Menus、Sys_MenuAction、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope。另读 identity_admission_revisions、department_mappings、environment、fences 和 root，租约与组织映射按甲段复核。逐模式 USAGE，各链函数 EXECUTE，适用的行锁至少一列 UPDATE，平台 root 的 revision 实际递增。均须 query、command.read、price.read、source.read、金额单价读权、组织范围及适用的估算披露。审批历史、伙伴历史、财务上下文和受理原件逐表见前文，不重办交易用途。

|入口|动作及补充权限|
|---|---|
|Q42|acceptance-fact.correct、customer.evidence.read、audit.read、document.read。读 cp6_main_owner_v1.operations、cp6_quote_v1.bindings、claims、seals、controls、issued_documents、document_plans、acceptance_plans、customer_decisions、acceptance_facts、active_acceptances 和 main_bp.use_receipts，correction_plans 读增。I18 原件和适用的 I08 须在同库事务内可保护。|
|Q43|同 Q42，复读 CORRECTION_READ，核完整采用清单，再追加 CORRECTION。|
|Q44、未登记原号核对|同 Q42 业务读门和更正动作，correction_plans 只读。operations、acceptance_facts 读增，active_acceptances 读增删，controls 仅撤效与恢复时追加。受理当前控制变化另需乙段发布控制、代次、结果、outbox 和 deliveries 的全部相应权限。|
|Q25、同号重放与已登记核对|command.read 及同一历史披露权，含 audit.read、customer.evidence.read、document.read、I18 和替换证据可读。未要求现有更正写权。|
|Q28、同步采用门和 I19|Q28 沿用甲段逐入口权限并复读准确更正链、I18 和当前证据。采用门重核原控制、原件、活跃指针、祖先和更正事件。I19 接收需 operations 读增、事务咨询锁和已提交视图检查。|

前滚迁移 `20270108100000_QuoteAcceptanceCorrectionV1` 保持首事实只能 PROVEN。仅新增 correction_plans，撤销 PUBLIC 和其他默认直接授权后，按 operations、customer_decisions、acceptance_facts、active_acceptances、controls 五表及模式直接 ACL 交集授予。未扩展纯继承成员、主数据读者或应用角色。无新函数和触发器。未核生产实授。

### 页面恢复和回执核对

正式报价页分别展示原接受与证据状态。更正输入包括原版号、原决定、评估编号。换号、换版、切报价、切身份、关闭页面会作废在途结果和预览。身份和根各自保存原请求，未核实不会因换稿清除。实际发送前持页面锁重读存档，再调用同一路径试办、核实双标签和全部影响。只读查回不依赖页面锁，清号、重试和结束才取锁。

|比较对象|核对方式|缺字段处理|
|---|---|---|
|评估与计划|核原版和决定、评估身份、事实摘要、两个标签、根修订、承诺与停止状态、影响清单及原评估完整内容|每侧先检必填项、有限数、准确标识和日期。仅未证时可无替换证据。|
|原号与直接返回、查回、试办|比身份、根、原号、规范化标识、完整请求及两标签，再核新事实、控制、效果、事件和经办人|一侧或双方同缺都拒绝，不清除原号。|
|草稿与切换|更正的版号、决定和评估各自变化均撤下上次预览。选源、封存和签发入口见丙段一|未决请求与编辑区分离，改另一项操作不清号。|

|服务端结果|首次发送|此前未明后的重试|
|---|---|---|
|已登记且回执匹配|显示事实与本次效果，持锁清号|同左|
|带 no-store、同号回滚证明的 400、409 业务拒绝、412、422 或计划过期|清号并提示重新查询|保号，重新核对。确证原计划已失效时本人再次核实后结束|
|同号异义、正文不符、无回滚证明|保号，查回原件|保号，查回原件|
|404、撤权|撤下受限内容，保号，恢复权限后查回|同左|
|503 回滚、暂时失败、断线、确认丢失|保号，先核实，查空再按原文重试|同左，不将未命中当作未提交证明|

### 丙段验收对照

以下用例在 CP6.Tests/Erp 下。R 为 QuoteAcceptanceRacePostgreSqlTests.cs，I 为 QuoteAcceptancePostgreSqlTests.cs，M 为 QuoteAcceptanceMigrationPostgreSqlTests.cs。甲乙段证据复用上文同名表及原目录，丙段证据均在第一块列出的 c-20261229T153142Z 下。新增用例前缀为 WP0411C1 或 WP0411C2。

|原验收或编号|实现和证据|
|---|---|
|正一|甲段 Ordinary_member、Commit_loss、Concurrent_acceptance 确认原接受同号重放返回同一事实。丙段 fact-related 重验普通成员和查回，fact-pg 证实更正后原接受仍返回首事实，用途数量不变。不扣订单配额。|
|正二|乙段 Revoke_preserves 及协商、两单责任，丙段 I 的 Intake_renegotiation 与 R 的 Impact_rollback、Unproven_alone。原接受、原签发、已办订单、回执和分配保持原义，后继不得回退。真实转单未联验。|
|反一|甲段过期边界、冻结和已封后继，乙段真实停止及旧许可拒绝。丙段续证原证到期、错号、解链拒绝和恢复与封存双序。|
|反二|甲乙段同号异体、部分接受、仅改时间、缺客户证据和拒绝证据错用。丙段 Dual_tags、Check_rolls_back：缺 I18、缺证、异客户、仅改时间、伪撤销、评估变化和双标签不符均不得改写原决定。|
|174、176、198、204|R 的 Unproven_alone 现走真实 Q42–44，替代乙段直接插入模拟事实。未证无虚假撤销，拒封后继，真实撤销后才可能替代。Intake_publishes 验换证、未证、恢复和再换证的 H06 序列。|
|175、180、181、217|Impact_rollback 验两单漏写、同控制连续换证、通知前同步阻断、后版先到、补链、重放、同修订异体、原订单摘要和重核责任。|
|177、201–203|Unproven_alone 验真实停止后补证、已封后继后再补证、新版已接受，隔离读取中遮去旧停止模拟历史缺陷。旧版只修历史，保留新版指针，当前未确认，拒新采用。未把旧缺陷算成合法替代。|
|178、179、212–216、218|Dual_tags 验伪撤销、同号异头、双标签语法、对象错配、OWS、40001 与丢回包、撤写后重放、撤读及不存在同体。Check_rolls_back 验两个连接同号等待，原号锁内查回已提交事实。撤权与等待分别注入。|
|199、200|Restore_before_successor_seal 与 Refused_successor_seal_before_restore 以两个连接及阻塞观察核相反先后，封存均被拒，旧版仅恢复一次。|
|205–208|Impact_rollback 仅验证报价侧。旧 Fact1、修订后错配原 A 均拒绝，新事实与准确证据可取得同根采用集合。未创建真实销售单、扣量或替代销售方的重新核验。|
|209–211|Q42/Q43 验证类型化计划、原读与完整计划向量。M 的 Correction_migration 逐份比较旧原件，允许缺协调方且无证明的未证读，拒绝缺证明的已证读，核普通组、纯继承、默认权限和撤组。|

专业评估、客户证据、商业目录、组织输入、模板、部分时点、受理权威和客户账户原响应按隔离合同模拟。逐单样本通过受保护命令账落盘，采用、原件、控制、权限、审批、报价、用途、文档、影响和消息登记走产品路径。未跑全量、真实 CRM、外部机构、生产环境、Actions、部署、发包或真实库迁移。

### 结果与复用

- 后端和门禁按 TRX 用例名去重，共 38 项通过。renew-pg 6 项，fact-smoke 的 p001 是迁移 1 项，perms-pg 18 项，catalog-only 2 项，fact-pg 6 项，fact-related 4 项，replay-pg 1 项。上述最终结果无跳过。旧路径在装完本段迁移的隔离库实跑。各步使用本席 55471–55475，测试 --no-build、--jobs 1，十项目 Release /m:2，均按步骤经 heavy-guard。
- 页面共 22 项通过，包括 renew-ui 7 项、correction-ui 中未受夹具问题影响的 1 项、correction-ui2 的 3 项、correction-fields 的 10 项及 correction-sample 的 1 项。Vitest 按名筛除项不计。最后 sample-type 退出 0。未重复相同输入的成功验证，后续只改测试类型或新增用例时复用原结果。
- red-pg 和 red-ui 见第一块。fact-red-pg 在缺少迁移及空评估实现处失败，fact-red-ui 缺更正输入。correction-ui 的三个新例在组件完成挂载前取控件，补等待后通过。fields-type 的测试样本状态类型推宽，改用 CorrectionReceipt，fields-final-type 通过。catalog-pg 与另一组同时取到测试锁后端口重叠，未开库，不计通过。按原输入单跑 catalog-only。fact-smoke 的 p002 在序列化同名不同大小写的引用字段时失败。事实摘要和审计摘要改用不同业务名，fact-refs-build 后由 fact-pg 复验。replay-build 只增加双连接与评估反例及实际回执样本，239 条警告、零错误。未增加返工轮次。
- 上文甲乙段未交付丙段的描述为当时记录。丙段首轮独立复核要求修正换证、未决核对及跨日说明。返工增量见下文。尚未核丙段远端采用，不在此登记 DONE。

## 丙段第一轮返工（WP04-11z）

### 跨日再谈与续证

1. 有权经办人从原版发起再谈。后继草稿保留原要约关系，不能借建稿撤销客户决定。选择已受理的客户需求，填写原交接标识。关系证明过期时，在当前步骤填写该受理单的 CRM 账户编号，点击办理续证。页面按法人和账户读取映射，核准已关联的报价客户、关系修订和摘要，按本次编号向伙伴工作区办理。没有权限时请有伙伴映射权限的经办人办理并提供证明编号。
2. 新证明从账户来源的签认时刻起十分钟内有效，右端不含。办理成功只带入本步骤。本人仍须核对来源、保存，再送审。批准后若关系证明已过期，在封存步骤重新办理或明确填入有效编号。签发、登记接受各自在相应步骤选证。关系、授权、原件或来源失效时拒绝，不能靠续证改变要约客户。旧证明过期后原决定仍可查，Q28 仍可能返回未确认。
3. [ERP-QTN-01 的来源与评审约定](../../../design-handbook/modules/ERP-QTN-01.md#来源评审与版本)中十分钟约束选源到保存。保存时仍验整张票及提交点。保存后的送审、应用批准、封存重取当前可见来源，核明细、政策、汇率、工程、估算及各自期限，原有审批资格、分离和封存业务键不变。接收审批消息仍按原审批流。保留 SelectionExpiresAt、评审快照、版本原件和旧摘要。失效时改稿重选、重新审批。此变更同时涵盖普通正式报价和受理报价，不延长文档预览、接受或更正计划。
4. 仓内 IQuoteCommercialSourceV1 仅有隔离宿主 DemoQuoteHost，水位为本稿 Digest(Sources)，与其他报价和墙钟无关。保留水位相等、完整来源摘要相等和锁后复读。外部商业适配器仍须按本稿给出稳定水位。真实商业来源、受理路由与资格、CRM 账户及签认、模板、客户证据 I08 和专业评估 I18 需相应宿主及授权。无来源不放行，隔离证据不证明生产接通。

### 两个续证入口的权限与锁

以下均为登录后由伙伴 Owner 核权，沿用上文身份、菜单、角色、动作、字段、部门和租户范围表，以及 [WP04-42 的逐表、逐函数清单](../WP04-42/DELIVERY.md#bp-读门写门与证明)。不新增动作、豁免、数据库对象或角色授权。模式 USAGE、锁列 UPDATE、函数 EXECUTE 和触发器按该清单逐项适用。

|入口|逐步核验|
|---|---|
|POST /api/main/v1/bp/mapping-renewals|Idempotency-Key 标识本人原号。先过 command-result.read、mapping.read、法人、据点与伙伴档案可见性，原号原文命中即恢复。新办理另需 mapping、适用的 query、profile-query 和伙伴依赖读权。按 WP04-42 读映射槽、修订、反向认领、权威、守卫、签认、观察、事件和伙伴闭包。事务外取账户原件，写事务先法人排他门再原号锁，重验范围及同一关系。在 main_bp 的 mapping_renewals、mapping_renewal_commands、mapping_renewal_audit 各 SELECT、INSERT，回读及终检后同提交。|
|GET /api/main/v1/bp/mapping-renewals/{commandId}，查询参数 legalEntityKey|command-result.read、mapping.read、法人和据点范围先于查号。读门按 WP04-42 读 use_writer_scopes、scopes、bases、base_grants、M_Base。按租户、本人原号联读命令与审计，命中后读证明、mapping_slots、伙伴档案 heads、profile_revisions、T_WebBusinessPartner 和当前范围。不重新取证，不需新办动作。查回旧号不延长期限，不替代报价侧使用时复核。|

页面办理前复用 GET /api/main/v1/bp/mapping 的 mapping.read、法人、据点和当前伙伴读门。办理和查回只返回法人、账户、伙伴、映射修订、语义摘要、命令编号、证明编号及期限，不返回内部签认原件。

### 换证和原号恢复

- 原决定、客户、法人、版号、文档和整版商业摘要固定。新答复须不早于签发、早于报价到期、不晚于原决定登记，收到时间不早于答复且不得在核验时点之后。不能绕过 I18 专业评估、I08 代表权和无附加条件的整版接受。撤销与已提交事实链最近一次确证比先后和证据编号。旧错证不再决定先后。未证撤下仍只要求订单方阻断，有据恢复只转为待重新核实。
- 原号已登记先按现行读权恢复。未登记且计划已核实时，先比当前控制标签，再看更正计划截止，之后才准备受理消息。根内重算、订单影响和最终时点复核仍在原事务。别人先办导致控制改变时返回 CORRECTION_PLAN_STALE，控制未变但到期返回 CORRECTION_PLAN_EXPIRED。页面由本人再核一次才结束。本人已不可读的预览号与空号试办同形，实际更正仍不允许覆盖。

|页面入口|核对和失效点|缺字段处理|
|---|---|---|
|选源保存、封存、签发和接受前的续证|共用 QuoteMappingRenewal。以租户、环境、本人、代理、报价和步骤隔离。新办取页面锁，重新核对报价、版本和可见映射。换身份、报价、原稿、交接或当前操作目标、手填选证和卸载均使在途答复失效。跨窗口按存档同步，原请求与编辑区分开。|关系输入与回执各自检查法人、账户、伙伴、十进制修订和语义摘要。按值核 UUID，命令编号另核本人原号。回执须有合法证明编号和完整截止时间。单缺、双缺、空值或异体不带入、不清号。|
|续证发送与恢复|发送前持久化 UNKNOWN、原号、原文、报价标签、目标和主体。查回不等写锁，清号与重试取锁复核。刷新不自动重发。只查回命令本身，不存账户签认原件。|缺 no-store、未知结果、暂时失败或无可靠答复均保留原号。首次明确输入、关系、来源或权限拒绝可改正另办。重试先查原号，404 不证明未登记，仍只按原号原文发送。重试拒绝保号。已核实但过期的原件清号，须重新办理。|
|更正和客户撤销|更正原文、双标签与原号沿用丙段二，换证时展示真实代表、答复和收到时间。撤销沿用乙段原件核对。|真实换证没有有效证明时不接受。核对未决仅按原号原文及明确失效原因显示结束入口。|

### 整卡原验收与本轮增量

|原验收|主证据和本轮补证|
|---|---|
|正一，同号重放、同一事实、不扣配额|甲段 Ordinary_member、Commit_loss、Concurrent_acceptance。丙段 Dual_tags 和 Check_rolls_back 再核同号、原接受、重复写和用途数量。|
|正二，合法后继、保留历史和责任|乙段 Revoke_preserves、协商和两单责任。丙段 Impact_rollback、Intake_renegotiation。返工 Replacement_rechecks 验换真实代表、晚到证据、按当前答复撤销，原件不变。|
|反一，拒绝过期、撤回、变化后沿用旧许可|甲段时间边界和封存后继，乙段停止优先，丙段续证到期及关系变更。返工另核跨日来源变化、到期、不可见，过期更正不能复活旧许可。|
|反二，拒绝异体、缺证和单改时间|甲乙段同号异体及部分接受，丙段双证、双标签和冲突。返工核客户、原版、整版内容不符以及四项时间越界。|

### 本轮证据与未覆盖项

开工头为 `0809999476ac9cef5bdafeb1193c3f6182be1c4f`。换证 `146a71f1f`，未决核对 `0b0d54deb`，续证入口 `495f7864a`，选源期限 `2d2d2afea`。证据根为 `D:/CP6-test-artifacts/WP04-11/r1c-20261229T181320Z/`。步骤、筛选、退出码、等锁及去重结果见 steps.log、guard-waits.json、verified-tests.json。每步独立经本机重锁，十项目 Release /m:2，隔离 PostgreSQL 端口 55850–55854，测试 --no-build、--jobs 1。

|项目|实测、失败与复验|
|---|---|
|换证和未决核对|correction-red 复现旧换证条件拒绝及缺路由，overnight-red 复现过期计划先答证据错误。replacement 4/4 通过，含真实代表和晚到补件、撤销次序、双标签、订单重核及回包丢失。fixture 的 Intake_correction 用不同经办人先后办理撤下和恢复，控制变更优先于过期，旧预览号失去读权后试办和空号同形。|
|续证|renewal-api 2/2 通过。已有再谈样本用控制器办理、原号查回及显式选用，覆盖未授权、失去读权、关系解除、来源缺失、同号恢复和冲突。实际精简回执见 renewal.json。受理跨日封存样本把应用钟和数据库验时推进一天，原关系证明过期拒绝，以次日账户签认办理续证，封存后在次日再谈、重新选源、保存。|
|审批期限|overnight-red 的直报、受理和普通正式稿均在保存后报 QUOTE_CONTEXT_STALE。overnight 4/7 通过，含提交时票据边界、已保存稿送审、来源变化、撤权、单价到期回滚、恢复与封存两种顺序及受理消息。另 3 项由 fixture 3/3 补验。测试时钟先对齐 PostgreSQL 精度，防止模拟库时早于工程观察。另一经办人默认只可读本人估算，先验受限时 404，再给隔离角色配置可读原估算的范围。两项夹具修正共重编一次，未改变产品时间边界和权限。|
|门禁和回归|routes 14/14，含新路由核权和原有豁免检查。related 4/4，含 WP0441 直接封存、签发、WP0442_Expired_LINKED 和 WP0411C1 直接报价拒绝选证。按原件去重共 31 项，含隔离库 17 项、权限路由 14 项，无跳过。未修改数据库结构。|
|前端|evidence-red 缺时间提示，renewal-red 缺入口。renewal-ui 28 项通过，另 4 项未提示重新选源，补提示后 source-ui 4/4。correction-ui 6/6。去重共 38 项通过，不计筛除项。web-type 退出 0。断线、撤权、身份切换、跨页存档、迟到回包和证明错配通过组件模拟，未连接外部系统。|

四次构建均 0 错误，前三次各 316 条警告，夹具重编 239 条警告。首两次分别建立原始失败和换证修复后的复现条件，第三次编入更正早判和保存后的复核，末次只改测试。未重复未受影响的成功验证。未跑全量、真实外部适配器、生产权限组、生产库、Actions、发包或部署。以上为本机增量，未登记整卡完成。

## 其余验收出口

|责任方|范围|
|---|---|
|WP04-11|丙段本地证据见上文，独立复核、远端采用和台账归主总控。|
|WP04-11（本轮 WP04-11z 第 3 项）|补续证办理、原号查回及正式报价页选证入口。WP04-42 仍为内部续证合同的提供方，不将本次接入归回已完成的前置卡。|
|WP04-11（本轮 WP04-11z 第 4 项）|选源票的十分钟期限仅限保存，审批及封存按本稿来源重新核验。本卡承接旧行为修正和直报、受理跨日验证。|
|WP04-12（任务定义 6006）|还需 WP04-14 和本卡余项完成，接 Q23、Q24、Q33–35、I10、I11、H07，订单草稿、配额、尾差和不重复扣量。以真实销售原件联验 F08、报价采用登记、完整性和整单释放。|
|WP14-02（35554）|CRM 入站、转化、商业交接和原链恢复。|
|WP14-03（35666）|报价订单、需求释放与计划转单联验。|
|WP14-06（36242）|财务原义务、退货纠正及关账闭环。|
|WP14-08（36815）|跨域撤权、未确认、迟到及恢复专项。|
|WP14-09（37252）|PostgreSQL 旧写者兼容、迁移及应用回退演练。|
