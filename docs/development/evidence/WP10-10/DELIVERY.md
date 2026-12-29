# WP10-10 正式调拨甲段

DEV-4 本地交付范围为需求、受管请求、阶段份额、批准和停止、三坐标、领退料只读关联、原编号查回与占用终检提速。整卡仍需乙段实际执行。指定 Main 基线 6222d5dd2435c82bd1bdb31dee9eaf0eb9eda633，续接起点 52ff389f5c72b488fc4aa09c8b9f122feec6fed7。证据根为 D:/CP6-test-artifacts/WP10-10/a-20261228T221938Z/。各项均为本地证据。

甲段第一轮返工从 abf47e497816efc250b9dafa3e54dec70bbec2c9 开始，已接合 Main c4f0c253019638ee31037ff2994c4d5cf9d78bcf。增量证据在 D:/CP6-test-artifacts/WP10-10/r1a-20261229T010652Z/。以下未另标的运行原件仍指甲段首轮证据根。

## 实现与边界

- [受管合同](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedContractV1.cs) 与 [独立入口](../../../../CP6.WebApi/Controllers/Wms/TransferManagedRequestController.cs) 使用 /api/wms/transfer/v1。写入要求 Idempotency-Key 与正文 OperationId 相同。创建和别名返回同一原始 201，按原编号返回原始快照，当前请求另读。正文强标签由环境、对象、修订、状态、内容、批准和阶段共同生成，传入 If-Match 时还要求同一强标签。上限按请求和单次阶段分别检查，超限整体拒绝。
- [来源](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedSources.cs) 在同一连接内读外部签发、当前库存行、商品、单位、仓位和站点。按签发来源标识固定预算键，沿用 [TransferDemandBudgetV1](../../../../CP6.Core/Services/Wms/Transfer/TransferDemandBudgetV1.cs) 的精确区间、绑定和触发器。一个来源原件对应一个本地需求，绑定整个已签发范围，阶段再分片。输入换算经当前单位目录，在途坐标保留独立站点引用。MES_MAT 保留三成员 MatRef 和独立摘要，只读关联。外部来源适配未登记时拒绝，生产没有默认签发者。
- [阶段](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedStages.cs) 同时记录请求、来源和根的半开区间及等长映射。来源和根可以从非零点开始。标为 UNKNOWN 后仍占用，禁止直接停止该段，必须由具备独立确认权且非分配人、非报告人的主体确认未发生。整单停止防止新分配，仍有未明确份额时保持 STOPPING 和原绑定，全部明确后释放。只有乙段的真实库存结果才能使完成量增加。甲段不提供伪造完成量的入口。
- [存储](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedStoreV1.cs) 只追加完整修订。外层不接受嵌套事务，读原结果时同时核日志主体、合同、对象、环境、原修订和顶层 writer_xid。旧日志在子事务内仅凭 xmin 不能证明已提交。原件先过当前披露门，再处理正文冲突。新旧请求不会互相选中。
- [占用终检](../../../../CP6.Core/Services/Wms/Reservations/ReservationAuthorityV1.cs) 对本次继承对象核事务、组织版本和每位签发人的当前权限，继续执行每份使用的来源、名册、动作、占用、版本和执行结果检查。实际流水逐笔复核由 [根回调](../../../../CP6.Core/Services/Integration/OperationsAccessV1.StockInheritance.cs) 统一执行。保留首次缺席关闭逐笔核对，普通登记仍查整组选段的已提交占用。

## 事务与锁次序

1. 进入 OperationsOwnerV1 的原生 ReadCommitted 工作单元，认证根、业务关系、主数据、当前 query 主体和可读范围。读写分支均校验作用域根、租户租约和已登记的环境。未授权或无范围到此即止。
2. 写请求先锁原命令，再按租户、环境、沙箱、主体、草稿锁创建槽。已提交的原编号先披露，创建别名再回看首次原编号。只读请求不建槽。只有新命令追加对应动作的当前权限检查。
3. 创建先查编制部门和各行签发，再核原生库位、商品、单位、站点、库存范围。提交、批准、分配按原版本和强标签核当前状态。分配另核批准者当前权及范围。按全部预算键一次有序打开事务级锁，关联来源头和绑定。阶段在共同写围栏内对照本请求和其他请求相交的根段。停止及未发生确认只收窄原份额。
4. 同事务追加受管版本与命令原件，别名仅追加命令。当前对象、环境、来源参加者、角色和目录逐项终检，签发方复读完成后用同一数据库时点核全组期限。外层唯一提交。确证 40001 或 40P01 整笔重试一次，提交确认丢失保持原号查回。

不同需求的预算锁互不排斥。同一库存根的区间不重叠依赖原有公共写锁，包含认证根和业务图的 SHARE ROW EXCLUSIVE。若缩小锁范围，必须保留从读取其他请求最新占用到提交的等价串行保证。

分配和提交前分别从原批准记录取得批准人，独立核 approve，再用该主体的请求和库存 query 重查可读范围。与普通读取共用 CheckManagedVisibility，分配人的库存权限不参与批准人判断。三处坐标的 Unit.Id 在生成创建原件前统一为小写 D 形 UUID，签发复读和商品目录对照使用同一规则。批次、草稿及业务键、单位版本仍逐字匹配，其他 UUID 写法没有放宽。

## 占用终检和行数上限

相同三档建数，复用 WP10-60 的已登记名册和库存移动夹具。计时仅包围过账调用，排除建数、准备、构建和等锁。红态与修正后各测一次，用查询数验证消除了重复扫描，单次耗时只作本机参考。实测原件为证据根的 red/logs/p001.test.log 第 14、28、42 行和 pg1/results/p001.trx 第 10、15、20 行。历史列来自 WP10-60-VERIFY-C2/cost-20261228T061953718578Z/result，不拿它与不同负载下的本轮耗时计算提速。

|行 × 占用|历史毫秒|继承版本查询前 → 后|全部语句前 → 后|本轮过账毫秒前 → 后|末腿后语句前 → 后|
|---|---:|---:|---:|---:|---:|
|21 × 2|2859|84 → 42|7346 → 7178|4518 → 3965|1818 → 1650|
|50 × 2|4615|200 → 100|10217 → 9817|7934 → 6599|2369 → 1969|
|50 × 10|6312|600 → 100|13289 → 11289|10763 → 8832|4465 → 2465|

单笔上限取 50 行，常量为 TransferRequestOwnerV1.ManagedLineLimit。每行初写和最终验证各一次，50 行增加至 10 份占用后仍是 100 次版本查询。实测最大档省去 2000 条语句，末腿后仍有 2465 条。没有向 500 行外推，也没有改库存服务或旧请求的行数上限。

## 部署前权限与锁核对

[迁移](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20270105100000_TransferManagedRequestV1.cs) 只前滚。新表先撤 PUBLIC 和安装者默认授权，再按 events、operations、bindings 三份原件的直接 grantee 逐权限取交集。只有 SELECT 和 INSERT，不给只读版本角色、继承成员或 PUBLIC 直授。不修改旧原件和角色授予，旧角色存在孤立动作时不自动激活该动作。已登记租户的动作只入 Sys_MenuAction。部署前核实租户具备菜单和动作定义，按业务职责单独授权。

### 七个入口的普通角色清单

这里按 [受管入口](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.Managed.cs)、[动作分派](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedStages.cs) 和 [预算存储](../../../../CP6.Core/Services/Wms/Transfer/TransferDemandBudgetV1.cs) 列当前迁移下的权限。下文同一模式后连续列出的对象都归该模式。对实际使用的模式核 USAGE，读表核 SELECT，调用函数核 EXECUTE。显式表锁与行锁分别核对。PostgreSQL 18 可用 MAINTAIN 满足这里的 SHARE 和 SHARE ROW EXCLUSIVE 表锁，不能只靠 SELECT 或 INSERT。FOR UPDATE、FOR SHARE 另需目标表至少一列 UPDATE。不要为取锁开放无关业务写入。

|入口|本次动作和读取|锁与新增效果|
|---|---|---|
|创建|新稿用 add，核编制部门、下述商品来源和签发原件。相同原号或草稿命中时先核原件可读，再比正文。|写公共锁 → 命令锁 → 主体草稿锁。新稿按键序取预算锁，读写预算和绑定，追加版本及日志。新别名只追加日志，原号重放没有新增效果。|
|提交|submit，核现有请求、强标签、内容和全部商品来源。|写公共锁 → 命令锁 → 来源 → 预算锁，读活动绑定，追加版本及日志。|
|批准或拒绝|approve，排除编制人和提交人。批准复核商品来源，拒绝只复核现有请求及绑定。|同提交，拒绝跳过商品来源并整单释放绑定。|
|分配或标未明|managed-stage。分配另按原批准人复核查询、批准、对象、部门、三库位和关联库存行，重读签发与商品来源。标未明只核原阶段及绑定。|同提交。分配在公共写锁内另读 managed_versions 中其他请求同根的最新阶段。标未明跳过商品来源，保留绑定。|
|停止|managed-stop，核请求或指定阶段。未明阶段禁止单独停止。|写公共锁 → 命令锁 → 预算锁。读活动绑定，追加版本及日志。整单无未明段才关闭并释放，有未明段保留 STOPPING。|
|确认未发生|managed-confirm，核未明阶段，排除分配人和报告人。|同停止。仅在 STOPPING 最后一段未明解除后整单释放。|
|查回|按请求读当前版本。按原号读日志及其准确版本，核主体、环境、已提交状态和当前读权。|读公共锁，无命令、草稿、预算锁，无追加。写路重放仍取写公共锁和相应命令、草稿锁。|

**公共路径。** 所有入口均须 wms-transfer-request/query。读取受管请求时另须 wms-stock/query，逐一核当前请求对象、部门、来源、目的、在途库位和关联库存行。分配人的权限不能代替原批准人的权限。MAT 关联只读沿用环境门、签发与关联库存可读核对，既有移动终检沿用文末所列合同。

- [认证根和关系图](../../../../CP6.Core/Services/Integration/OperationsOwnerV1.cs#L275) 先调用 cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire()。两层按调用者权限执行，读写入口均需 cp6_platform_admin_guard_v1.root 的 SELECT 和 revision 列 UPDATE，更新 singleton 行至事务结束。业务图为下方实测表 ShareRowExclusiveLock 的全部 31 张 public 表，读用 SHARE，写用 SHARE ROW EXCLUSIVE。主数据为该表首三行 ShareLock 中的 10 张 public 表，读写均 SHARE。纯取锁的关系按锁权限核，不据此授予全图读取。
- 身份与范围读取 public 下的 Sys_Tenants、Sys_Users、Sys_UserRole、Sys_Roles、Sys_RoleMenus、Sys_RoleAction、Sys_MenuAction、Sys_Menus、Sys_RoleDataScope、Sys_RoleFieldPerm、Sys_Dept、T_WmsRoleScope、T_Warehouse、T_Location、T_Stock，及 cp6_authentication_v1.identity_admission_revisions。按部门限制库存、商品等来源对象时另读 cp6_operations_owner_v1.department_mappings。请求本身按原编制人及部门核范围，不查旧请求 heads。
- [作用域](../../../../CP6.Core/Services/Sys/ScopeAuthorizationFenceV1.cs#L52) 复用认证根，读 cp6_scope_authorization_v1.environment，读 fences 并对租户环境的 WF_AUTH 行 FOR UPDATE，提交前复核。writers_ready() 查 pg_catalog.pg_trigger，经 current_setting、unnest、format、to_regclass 核写者登记。public 下的 Sys_TenantSsoConfigs、Wf_FlowDelegate、Wf_ApproverMap 在此仅解析表名。
- [环境](../../../../CP6.Core/Services/Wms/Transfer/TransferEnvironmentStoreV1.cs#L31) 对 cp6_transfer_environment_v1.binding、tenants、versions 取 SHARE 并读，入口及终检调用 ready() → source_profiles()。按 [九项来源登记](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261030007000_TransferEnvironmentV1.cs#L91)，所有入口都要能解析 cp6_product_identity_v1.versions、cp6_business_partner_identity_v1.versions、cp6_uom_profile_v1.versions 和 product_versions、cp6_engineering_product_v1.versions 和 mapping_versions、cp6_physical_site_identity_v1.versions、cp6_engineering_baseline_v1.baselines、cp6_inventory_identity_v1.versions。以上七个模式均须 USAGE。ready() 只经 to_regclass、to_regprocedure 和 pg_trigger 核登记，含 capture、advance、validate、provenance、namespace_insert 和作用域 immutable 的函数身份，不执行这些写触发器。仅实际查来源时读 source_namespaces 及下述原表。
- 查回和写路需按路径读 cp6_transfer_request_v1.managed_versions，原号、别名及写路另读 cp6_main_owner_v1.operations。命令、草稿经 hashtextextended 和 pg_advisory_xact_lock(bigint) 串行，预算锁按预算键排序后用同一锁函数。读原件核 pg_current_xact_id_if_assigned()，追加版本用 pg_current_xact_id()，日志和全组签发期限用 clock_timestamp()。新版本 INSERT 会触发至 Sys_Tenants 的外键检查。外键内部 KEY SHARE 由数据库执行，不据此给登录角色额外 UPDATE。
- 仅新效果需要上述版本表和日志表 INSERT。日志的 BEFORE 语句触发 cp6_authentication_v1.before_change() → acquire() → cp6_platform_admin_guard_v1.acquire()。延迟触发 cp6_controlled_document_v1.availability_complete()、cp6_location_rule_review_control_v1.command_complete()、cp6_requirement_impact_v1.complete()，后者解码结果。调拨日志不满足三个函数中各自的 Owner 分支，不因此读取文档、撤回和影响业务表。触发函数由数据库按现有登记执行，无需给登录角色单独直授触发函数。其内按调用者权限执行的语句和普通函数仍须有权。禁止更新、删除和清空受管版本的 cp6_rma_formal_v1.immutable() 不在正常插入路径。
- [预算与约束](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261026114000_TransferLocalDemandBudgetV1.cs#L18) 均在 cp6_transfer_local_v1。新建及后续决定读 bindings。创建另读 budgets 并 FOR UPDATE，读 demand_versions，首次登记 INSERT budgets、demand_versions，绑定时 UPDATE budgets.revision 并 INSERT bindings。插入预算或绑定均由 claim_evidence_id() 向 evidence_ids INSERT。释放另读并锁 budgets，UPDATE 预算修订和 bindings 的 state、closed_revision。只有查活动绑定时无需预算头写权。budget_guard() 在推进需求版本时读前后 demand_versions 及活动 bindings，binding_guard() 锁预算头 FOR UPDATE，插入时查版本和相交绑定。外键在预算头、版本、绑定间核引用，含延迟检查。CHECK 调用 valid_ranges(numrange[])、measure(numrange[])、valid_map(numrange[],numrange[],numeric) → valid_ranges，摘要用 encode、sha256。区间核对还用 cardinality、array_ndims、array_lower、unnest、generate_subscripts、isempty、lower、upper、lower_inf、upper_inf、lower_inc、upper_inc、scale、sum、bool_and、range_agg。

### 商品来源及条件分支

创建新稿、提交、批准和分配经过 [ResolveManaged](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedSources.cs) → Resolve → TransferProductSourcesV1.ReadWithinOwner → [InventoryIdentityOwnerV1.Sources](../../../../CP6.Core/Services/Wms/InventoryIdentityOwnerV1.Sources.cs)。先核当前主体对 wms-inventory-identity、product、uom-profile、plm-engineering-product、space-site 及库存的查询和对象范围，按决定原件另核签发人的 approve、confirm-inventory 等动作。来源终检与初读需要同一组权限。下面的 SHARE 均指表锁，另列的 FOR SHARE 和 FOR UPDATE 指行锁。未特别说明的读取仅需 SELECT 及相应模式 USAGE。

|适用条件与代码入口|读取及锁|函数和其他条件|
|---|---|---|
|商品、货权、用途和单位|cp6_inventory_identity_v1 的 heads、versions，cp6_uom_profile_v1 的 heads、versions、product_heads、product_versions，cp6_engineering_product_v1 的 heads、versions、mapping_heads、mapping_versions 均读并取 SHARE。读 public."T_ProductMaster" 及 cp6_product_identity_v1 的 heads、versions，主表已有公共 SHARE。|cp6_inventory_identity_v1.ready()、cp6_product_identity_v1.payload(jsonb)。商品、单位、映射和子来源逐个核环境出处。|
|站点与仓位|public."Space_Site"、cp6_physical_site_identity_v1.heads、versions 读并取 SHARE，复用仓库、库位和角色范围。|cp6_physical_site_identity_v1.payload(jsonb)。来源、目的、在途各按仓库站点映射核对。|
|客户货权，BusinessPartnerIdentityOwnerV1.ReadOwnedAsync|public."T_WebBusinessPartner"、cp6_business_partner_identity_v1.heads、versions 均读并取 SHARE，当前行与历史版本分别核对，提交前再读当前行。|cp6_business_partner_identity_v1.payload(jsonb)，核 erp-business-partner/query、业务伙伴对象范围及 BpName 读权。库存 OwnerCd 还须匹配当前 BpCd。|
|商品映射附法人或技术范围，EngineeringProductMappingService.HoldScopeSources|法人读 main_bp.scopes 并 FOR SHARE。技术范围读 cp6_engineering_revision_v1.heads 并 FOR SHARE，另读 working_versions。|按引用核工程修订查询、产品与配置原件。两者可独立于明确技术基线出现。|
|明确技术基线，EngineeringBaselineOwnerV1.Source → Store、View|复用作用域门，cp6_engineering_revision_v1.heads、working_versions 读并取 SHARE。当前迁移下按环境和租户取共享事务咨询锁，读 cp6_engineering_baseline_v1.baselines、release_intents、release_links。|plm-engineering-baseline/query 及对象范围。to_regclass 探测 release_intents，hashtextextended、pg_advisory_xact_lock_shared、cp6_engineering_baseline_v1.ready()。外层资源是 TransferRequest，未启用独立工程基线的 hold_source，不能据此省掉以下来源锁。|

**技术基线的下层读取。** 按 [基线 View](../../../../CP6.Core/Services/Plm/EngineeringBaselineOwnerV1.cs#L34) 依次核来源检查、冻结评审、原件引用的产出关系和发布意图。每项按实际引用核业务查询、字段和对象范围，专业决定按保存的签发人复核。表中列出的 ready() 均须 EXECUTE，来源观察和提交前复读也适用。下表不包含创建基线、修改评审或发布的权限。

|调用条件|表和锁|函数及间接调用|
|---|---|---|
|EngineeringSourceCheckService.CandidateSource → View → Evaluate、AuthorizeHistoricalPins、CheckAuthor|cp6_engineering_check_v1.runs 读取时也取 **SHARE ROW EXCLUSIVE**。复用修订、商品、映射、站点和单位，读 cp6_configuration_rule_v1.heads、versions 并取 SHARE。修订状态还读 baselines，未冻结时再读迭代头、版本及评审 submissions。|复核检查作者和历史引用。按 [组件](../../../../CP6.Core/Services/Plm/EngineeringSourceCheckService.Sources.cs#L129) 与工序绑定叠加以下分支。|
|EBOM、MBOM、路线、制造原件|cp6_engineering_bom_v1、cp6_engineering_routing_v1、cp6_engineering_manufacturing_v1 各自的 heads、versions 读并取 SHARE。旧材料或工艺引用按需读公共图的 T_ProductMaterial、T_ProductProcess。|分别调用所在模式的 ready()。复用父修订、配置规则、工程或商业产品、映射、场地、单位，路线按步骤核规格、机台、工作中心和工装。|
|机台或工作中心、资源能力与工时基准|public."M_Machine"、public."T_WorkCenter" 及 cp6_resource_source_v1.heads、versions 取 SHARE，按类型读主表和来源版本。能力和工时分别读 cp6_resource_capability_v1、cp6_uom_time_v1 的 heads、versions 并取 SHARE。|cp6_resource_source_v1.payload(text,jsonb)，能力另核 cp6_resource_capability_v1.ready() 和 approval_ready()。按引用复核单位和时间基准。|
|版模、工具规格，工序绑定另核实物关联|public."T_PlateMold"、cp6_plate_mold_source_v1 和 cp6_tool_specification_v1 的 heads、versions 读并取 SHARE。有关联时对 cp6_tool_association_v1.proposals、heads、versions、decisions、rounds、native_evidence、evidence_inbox、applications 取 SHARE，读提案、投影、决定、轮次、原证和应用。|cp6_plate_mold_source_v1.payload(jsonb)。关联表及证据表经 pg_trigger 核触发器，复核工程和实物两方的当前资格。|
|ToolInstanceStoreV1.Fence、HoldExactAsync|public."T_PlateMoldStock"、cp6_tool_instance_v1.heads、versions、registration_links 读并取 SHARE，同时对 cp6_tool_disposition_v1.facts 取 SHARE。按登记关联另读伙伴、产品、仓库、库位与角色范围。|cp6_tool_instance_v1.payload(jsonb)，核 pg_trigger、实物范围、字段和关联客户名披露。|
|质量规格、标准文档、评审交付物和问题证据|cp6_quality_specification_v1.heads、versions、controls、records 及 cp6_controlled_document_v1.heads、versions、availability 按引用读并取 SHARE。配置了评审环境时另读 cp6_document_review_application_v1.applications、receipts。|cp6_quality_specification_v1.ready()、cp6_controlled_document_v1.ready() 和 availability_ready()。文档审批走下列文档评审函数链。核父修订、站点、产品和规格单位。|
|文档内容和 FILE 原件|cp6_file_content_v1.contents、heads、events、dispositions、disposition_completions 读并取 SHARE。同模式 draft_sets、draft_items、draft_bindings、disposition_attempts 一并取 SHARE。|cp6_file_content_v1.ready()、workflow_ready()。可用性判定还须按文件存储合同核原始字节。|
|[冻结评审](../../../../CP6.Core/Services/Plm/IterationReviewOwnerV1.Freeze.cs#L14) → ApplicationContextAsync → Prepare、DisclosePackage|cp6_engineering_iteration_v1、cp6_iteration_candidate_v1 的 heads、versions 分别读并取 SHARE。项目成员复核对 public."Sys_Users" 另取 SHARE。旧评审来源另读 cp6_engineering_revision_v1.legacy_references。|两个模式各调 ready()。复读项目、迭代、候选前版、父候选的来源检查和历史问题证据。迭代成员、评审策略和实际投票人与被代理人分别重核。|
|评审策略、提交包和控制头|按环境和租户取共享事务咨询锁，读 cp6_iteration_review_v1.policies、submissions、native_identities，cp6_iteration_review_control_v1.issues、heads。此路径对 heads **FOR UPDATE**。|pg_advisory_xact_lock_shared、hashtextextended、cp6_iteration_review_v1.ready()、cp6_iteration_review_control_v1.effects_ready()。读提交包和批准决定，未进入评审写入或结清命令。|
|评审事实、应用和凭证|读 cp6_iteration_review_fact_v1.streams、facts，cp6_iteration_review_application_v1.applications、receipts。ApprovalDecisionSourceV2.Read 读 cp6_approval_decision_v2.decisions、cp6_approval_intake_v2.submissions，若命中撤回决定另读 cp6_approval_withdraw_v2.commands。|cp6_iteration_review_application_v1.ready()、cp6_approval_decision_v2.ready() 及下列内层函数。|
|迭代输入、需求版本与专业评估|cp6_requirement_set_v1、cp6_engineering_requirement_v1 的 heads、versions 和 cp6_requirement_evaluation_v1.heads、controls、records 读并取 SHARE。读 cp6_requirement_set_review_application_v1.applications、receipts，获批来源另读 cp6_requirement_set_review_fact_v1.streams、facts 及 cp6_requirement_set_review_v1.submissions，并复核审批决定。|前三个模式各调 ready()，评审应用调 cp6_requirement_set_review_application_v1.ready()。逐一复核成员、旧版、依赖、澄清、来源和单位。引用专业冲突结论还须有对应权威读取方。|
|迭代影响及需求依据|RequireImpactClear 读 cp6_requirement_impact_v1.requests、cases、assessments 和需求集、迭代版本。未获批输入进入影响评估时另读 dispatches。|cp6_requirement_impact_v1.ready()。有外部影响参加者时另核其实际读取合同。|
|需求来源及答复引用|销售订单读 public."T_Order"、"T_OrderDetail" 并按原协议 FOR UPDATE，读 cp6_sales_order_source_v1.legacy_originals，核已确认范围时另读 confirmed_scopes。工程接收原件读 cp6_engineering_intake_v1.requests。文档或文件来源另读 cp6_act_file_v1.grants。|订单复用 current_setting、set_config 和订单范围、价格金额读权。接收原件要求实际来源读权。普通文件排除活动专用附件时调用 cp6_act_file_v1.hold_source_v1(uuid)，该 SECURITY DEFINER 函数由定义者在 sources 上 FOR SHARE。|
|可选产出关系，EngineeringOutputRelationsOwnerV1.Source → View、ReadSources|cp6_output_relations_v1.heads、versions、controls、records 读并取 SHARE，读政策、资格、控制和各版本。|cp6_output_relations_v1.ready()。展开制造原件、两类 BOM、路线、父修订、投入产出规格、关系与映射证明文档、商品映射和换算。按控制原件复核策略人和资格人，来源检查引用同样走本分支。|

**按调用者执行的函数和模式。** 下面每个调用层都需对应模式 USAGE 和函数 EXECUTE，含 SECURITY INVOKER 的内层函数。用 regclass、regprocedure 或 to_regclass、to_regprocedure 查登记时只需能解析对应名称。登记检查不会因此读取整套工作流业务数据。

- 迭代控制走 cp6_iteration_review_control_v1.effects_ready() → 同模式 ready() → cp6_iteration_review_v1.ready()，另经 cp6_approval_withdraw_v2.ready() 进入审批决定检查。
- 迭代走 cp6_iteration_review_application_v1.ready() → cp6_iteration_review_fact_v1.ready() → cp6_iteration_review_v1.ready()。需求集走 cp6_requirement_set_review_application_v1.ready() → cp6_requirement_set_review_fact_v1.ready() → cp6_requirement_set_review_v1.ready()。文档走 cp6_document_review_application_v1.ready() → cp6_document_review_fact_v1.ready() → cp6_document_review_v1.ready()。三个事实模式的 ready() 还分别调用 cp6_approval_decision_v2.ready()。文档仅查审批结果时，事实与评审模式用于登记检查，不因此要求读取全部任务和事实表。
- 审批决定检查走 cp6_approval_decision_v2.ready() → 同模式 ready_before_recovery() → cp6_approval_tasks_v2.ready() → cp6_approval_start_v2.ready() → 同模式 ready_before_subflows() → cp6_approval_intake_v2.ready() → cp6_approval_binding_v2.ready() → cp6_workflow_authoring_v2.activation_ready() → 同模式 publication_ready() → ready()。还要能解析 cp6_approval_runtime_v2.children。
- 公共模式含 pg_catalog、public、cp6_authentication_v1、cp6_platform_admin_guard_v1、cp6_scope_authorization_v1、cp6_transfer_environment_v1 和九项来源登记的七个模式。按上表叠加实际使用的原件、预算、部门映射、工程、审批及条件来源模式。核 pg_catalog 下 pg_trigger、pg_class、pg_namespace、pg_proc 的读取和常规内置函数，包括 current_setting、format、unnest、to_regclass、to_regprocedure、encode、convert_to、convert_from、to_jsonb、jsonb_build_object、bpcharsend、starts_with，以及上述事务、区间、时钟和聚合函数。

**部署前实跑。** 用按清单配置的最小权限组，从取锁前切换为普通角色，在隔离库将创建、提交、独立批准、分配、停止、确认未发生和查回各跑到终检及提交。样本须含客户货权和带明确技术基线的商品，覆盖原件中实际引用的评审、产出关系等条件分支。再核撤组失权。本轮只列清单，未授权，未把原广授权夹具当作最小权限验证。

### 既有运行观察

既有 MOVE 终检保留原 Stock 写者、登记人的部门映射、库存和流水读权，沿用 [WP10-60](../WP10-60/DELIVERY.md)、[WP10-61](../WP10-61/DELIVERY.md) 和 [WP10-62](../WP10-62/DELIVERY.md) 的过账与名册合同。未增加表、授权或函数。

下表取自 pg1/results/p003.trx 普通角色用例提交前 pg_locks 与 pg_stat_xact_user_functions 记录，原始摘录为 access.txt。CREATE、RECOVER、SUBMIT、STOP 依次为创建、按号读、提交、读后停止。EXECUTE 行是该连接观测到的调用集合，含前序调用和延迟触发器。具体调用及权限以上方逐路径清单为准。隔离夹具对来源使用 MAINTAIN，对公共业务图使用既有 UPDATE，并给测试组广泛读取和函数调用能力，不能把该脚本照搬到生产。

|实测操作|锁或调用|对象|
|---|---|---|
|CREATE|AccessShareLock|`cp6_transfer_local_v1.demand_versions`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`cp6_authentication_v1.identity_admission_revisions`、`cp6_main_owner_v1.operations`、`cp6_scope_authorization_v1.environment`、`cp6_transfer_environment_v1.binding`、`cp6_transfer_environment_v1.tenants`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`cp6_transfer_environment_v1.versions`、`cp6_transfer_request_v1.managed_versions`、`public.Sys_Dept`、`public.Sys_MenuAction`、`public.Sys_Menus`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`public.Sys_RoleAction`、`public.Sys_RoleDataScope`、`public.Sys_RoleFieldPerm`、`public.Sys_RoleMenus`、`public.Sys_Roles`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`public.Sys_Tenants`、`public.Sys_UserRole`、`public.Sys_Users`、`public.T_Location`、`public.T_Stock`|
|CREATE、RECOVER、SUBMIT、STOP|AccessShareLock|`public.T_Warehouse`、`public.T_WmsRoleScope`|
|CREATE、SUBMIT|AccessShareLock|`cp6_engineering_product_v1.heads`、`cp6_engineering_product_v1.mapping_heads`、`cp6_engineering_product_v1.mapping_versions`、`cp6_engineering_product_v1.versions`、`cp6_inventory_identity_v1.heads`|
|CREATE、SUBMIT|AccessShareLock|`cp6_inventory_identity_v1.versions`、`cp6_physical_site_identity_v1.heads`、`cp6_physical_site_identity_v1.versions`、`cp6_product_identity_v1.heads`、`cp6_product_identity_v1.versions`|
|CREATE、SUBMIT|AccessShareLock|`cp6_transfer_environment_v1.source_namespaces`、`cp6_uom_profile_v1.heads`、`cp6_uom_profile_v1.product_heads`、`cp6_uom_profile_v1.product_versions`、`cp6_uom_profile_v1.versions`|
|CREATE、SUBMIT|AccessShareLock|`public.Space_Site`、`public.T_ProductMaster`|
|CREATE、SUBMIT、STOP|AccessShareLock|`cp6_transfer_local_v1.bindings`|
|CREATE、RECOVER、SUBMIT、STOP|EXECUTE|`cp6_authentication_v1.acquire`、`cp6_authentication_v1.before_change`、`cp6_inventory_identity_v1.ready`、`cp6_physical_site_identity_v1.payload`、`cp6_platform_admin_guard_v1.acquire`|
|CREATE、RECOVER、SUBMIT、STOP|EXECUTE|`cp6_product_identity_v1.payload`、`cp6_scope_authorization_v1.writers_ready`、`cp6_transfer_environment_v1.ready`、`cp6_transfer_environment_v1.source_profiles`、`cp6_transfer_local_v1.binding_guard`|
|CREATE、RECOVER、SUBMIT、STOP|EXECUTE|`cp6_transfer_local_v1.budget_guard`、`cp6_transfer_local_v1.claim_evidence_id`、`cp6_transfer_local_v1.measure`、`cp6_transfer_local_v1.valid_map`、`cp6_transfer_local_v1.valid_ranges`|
|RECOVER、SUBMIT、STOP|EXECUTE|`cp6_controlled_document_v1.availability_complete`、`cp6_location_rule_review_control_v1.command_complete`、`cp6_requirement_impact_v1.complete`|
|CREATE|RowExclusiveLock|`cp6_transfer_local_v1.demand_versions`、`cp6_transfer_local_v1.evidence_ids`|
|CREATE、RECOVER、SUBMIT、STOP|RowExclusiveLock|`cp6_platform_admin_guard_v1.root`|
|CREATE、STOP|RowExclusiveLock|`cp6_transfer_local_v1.bindings`、`cp6_transfer_local_v1.budgets`|
|CREATE、SUBMIT、STOP|RowExclusiveLock|`cp6_main_owner_v1.operations`、`cp6_transfer_request_v1.managed_versions`|
|CREATE|RowShareLock|`cp6_transfer_local_v1.demand_versions`|
|CREATE、RECOVER、SUBMIT、STOP|RowShareLock|`cp6_scope_authorization_v1.fences`|
|CREATE、STOP|RowShareLock|`cp6_transfer_local_v1.budgets`|
|CREATE、SUBMIT、STOP|RowShareLock|`public.Sys_Tenants`|
|CREATE、RECOVER、SUBMIT、STOP|ShareLock|`cp6_transfer_environment_v1.binding`、`cp6_transfer_environment_v1.tenants`、`cp6_transfer_environment_v1.versions`、`public.M_DefectCategory`、`public.M_GenericCode`|
|CREATE、RECOVER、SUBMIT、STOP|ShareLock|`public.M_InspectionTemplate`、`public.T_Location`、`public.T_OutboundRoutingRule`、`public.T_ProductMaster`、`public.T_ProductMaterial`|
|CREATE、RECOVER、SUBMIT、STOP|ShareLock|`public.T_ProductProcess`、`public.T_Warehouse`、`public.T_WmsRoleScope`|
|CREATE、SUBMIT|ShareLock|`cp6_engineering_product_v1.heads`、`cp6_engineering_product_v1.mapping_heads`、`cp6_engineering_product_v1.mapping_versions`、`cp6_engineering_product_v1.versions`、`cp6_inventory_identity_v1.heads`|
|CREATE、SUBMIT|ShareLock|`cp6_inventory_identity_v1.versions`、`cp6_physical_site_identity_v1.heads`、`cp6_physical_site_identity_v1.versions`、`cp6_uom_profile_v1.heads`、`cp6_uom_profile_v1.product_heads`|
|CREATE、SUBMIT|ShareLock|`cp6_uom_profile_v1.product_versions`、`cp6_uom_profile_v1.versions`、`public.Space_Site`|
|RECOVER、STOP|ShareLock|`public.M_Machine`、`public.T_DefectRecord`、`public.T_InboundOrder`、`public.T_InboundOrderDetail`、`public.T_InboundReceipt`|
|RECOVER、STOP|ShareLock|`public.T_InboundReceiptDetail`、`public.T_MachineDowntime`、`public.T_MaterialShortage`、`public.T_MesSequence`、`public.T_OeeDaily`|
|RECOVER、STOP|ShareLock|`public.T_Order`、`public.T_OrderDetail`、`public.T_OrderMaterial`、`public.T_OrderProcess`、`public.T_OrderProcessNote`|
|RECOVER、STOP|ShareLock|`public.T_OutboundOrder`、`public.T_OutboundOrderDetail`、`public.T_ProductionResult`、`public.T_QcInspection`、`public.T_QcInspectionItem`|
|RECOVER、STOP|ShareLock|`public.T_QualityInspection`、`public.T_QualityInspectionItem`、`public.T_ShippingPackage`、`public.T_Stock`、`public.T_StockTake`|
|RECOVER、STOP|ShareLock|`public.T_StockTakeDetail`、`public.T_StockTransaction`、`public.T_WmsSequence`、`public.T_WorkOrder`、`public.T_WorkOrderMaterial`|
|RECOVER、STOP|ShareLock|`public.T_WorkOrderProcess`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.M_Machine`、`public.T_DefectRecord`、`public.T_InboundOrder`、`public.T_InboundOrderDetail`、`public.T_InboundReceipt`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_InboundReceiptDetail`、`public.T_MachineDowntime`、`public.T_MaterialShortage`、`public.T_MesSequence`、`public.T_OeeDaily`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_Order`、`public.T_OrderDetail`、`public.T_OrderMaterial`、`public.T_OrderProcess`、`public.T_OrderProcessNote`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_OutboundOrder`、`public.T_OutboundOrderDetail`、`public.T_ProductionResult`、`public.T_QcInspection`、`public.T_QcInspectionItem`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_QualityInspection`、`public.T_QualityInspectionItem`、`public.T_ShippingPackage`、`public.T_Stock`、`public.T_StockTake`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_StockTakeDetail`、`public.T_StockTransaction`、`public.T_WmsSequence`、`public.T_WorkOrder`、`public.T_WorkOrderMaterial`|
|CREATE、SUBMIT、STOP|ShareRowExclusiveLock|`public.T_WorkOrderProcess`|

## 原编号与操作员处理

原命令只读查回按当前可见性返回原结果。操作号由调用方保留，不把查不到解释为没有创建。创建槽纯查、原槽永久关闭及页面身份存档归 WP10-63。甲段不签发未登记证明，没有向页面提供主动清除原号的依据。

|答复|首次发送|已有未明发送后的重试|证据，用例省略 WP1010_managed_|
|---|---|---|---|
|原 201 或已登记决定|匹配主体、编号、正文及原快照后结束本命令，当前状态另读|按原号读取或同号同体重放，别名仍指首次结果|concurrent_aliases、http_recovery、stage_preserves|
|登记前校验拒绝|明确未写入时可修稿重新发送|保留此前原号和原体，先核此前结果|coordinates、mixed_units、distinct_demands|
|已登记同号异体、异稿同槽|保留原结果，按原号核实，不能覆盖|原号继续查询，不按冲突正文续办|concurrent_aliases、stage_preserves|
|临时冲突或确证回滚|还原条件后同号同体再试；40001、40P01 由外层整笔重试一次|原号继续查回或同体再试，不把临时冲突登记为终态|distinct_demands、lost_ack、WP1061_WholeRetryLostReplyAndAlias|
|断线或提交回复丢失|保留原号，查询已提交版本|保留原号，仍不换号重执|lost_ack、staged_journal|
|404、跨租户、撤权或零范围|不推断原件存在性，恢复有权身份再查|保留原号，不能凭 404 清号|http_recovery、box_conversion、exact_etags|
|依据变化、过期、摘要或标签不匹配|明确回滚后刷新依据和当前版本再决定|先查原号，已提交则读原快照，不用新正文覆盖|coordinates、lost_ack、exact_etags|
|阶段结果未明|保留阶段编号和份额，可分配其余不交叠段|复核原阶段；未发生由独立人员确认，不能直接释放|unknown_holds、two_roots|

## 先前交付与不覆盖项

历史停工回执和容量探针保留在 52ff389f5c72b488fc4aa09c8b9f122feec6fed7 的本文件，以及 D:/CP6-test-artifacts/WP10-10/exec-20261223T155832Z/。WP10-59 至 62 已进入本轮基线，不补跑当时失败的容量探针。保留首次缺席关闭的 [逐笔核对](../../../../CP6.Core/Services/Wms/Reservations/ReservationUsesV1.cs) 和 [登记路径](../../../../CP6.Core/Services/Wms/Reservations/ReservationUseRegistrationControlV1.cs)，沿用共同名册与签发检查。旧 native、REP 和直接移库没有新 DTO、动作或迁移回填。

隔离签发夹具模拟需求依据、根到库存行的引用、有效期和领退料分类。真实产品路径执行当前角色和范围、环境注册、商品、换算、库存行读取、分人批准、预算、回滚、原件、别名和查回。计时及既有移动回归沿用 WP10-60、WP10-61 的外部专业夹具，在隔离库实际执行对应 Stock 路径。受管请求本身没有过账、现场指令、预留使用或质量使用。没有生产接入验收、全量回归、真实库迁移、Actions、推送、PR 或部署。

## 原验收出口与写者边界

按 [任务定义](../../task-definitions.json#L19884)、[原验收](../../assessments/20261011/catalogs/operations.json#L102264) 和本轮分段逐项划界。表内编号省略 AC-TRANSFER-。[台账分工](../../roadmap.json#L185173) 将 033、083–086、088–089、091–094、099 共 12 条交 [WP10-63](../../task-definitions.json#L25282) 主验，其余 100 条由 WP10-10 保留原责或追踪。跨卡联验与 WP10-11 的在途、分收和差异责任保留。本地请求只写受管版本、原编号日志、来源需求与绑定。阶段分配不证明实物可用，不产生准备、指令、预留使用、移动、容量或质量结果。

|原项|甲段核对与剩余责任|
|---|---|
|001、003、012、020|本地创建、明确三个位置、两根选择、第二根失败、同一请求及根的相交段。库存空白起点、实际位置与原子过账留乙段。|
|002、004–011、013–019|乙段实物双腿、Claim、Use、容量、资格、用途、所有者、质量和串号。WP10-59 至 62 提供基础能力，旧容量探针不作本卡正式联验。|
|021、022、034|甲段已验同槽并发、同号异体、原件按当前读权披露。乙段补实际 POSTED 后撤新写权的 T13/SO01 重放。|
|033|甲段已验原 201 与当前 GET 分开。WP10-63 主验迟到回执不能覆盖页面的较新版本。|
|023、036|甲段已验来源预算键跨请求稳定，重复或超额分配整笔拒绝。乙段补真实执行时同一 Allowance 上限 10、两行 4 和 7 合计超额的整组拒绝。|
|024–028|内容冻结、审批分离、批准人当前权、版本和修订分开，批准不写库存。准备与实际执行的批准终检归乙段。|
|029–032、050|草稿撤回、未执行段停止、未明继续占用。停与真实执行竞争、原准备关闭和已过账处置归乙段。|
|035|未测受管 T06。甲段只验同稿创建重放，未提供受管改稿。乙段补 DRAFT 等值完整改稿返回 NO_CHANGE，业务版本、事件及需求额度保持不变。旧原生改稿不能充作证据。|
|037–046、057–076|保留在途坐标。跨仓、损失、纠错、补链、迟到事实和案例归 WP10-11。|
|047–049、051–056|甲段只证明本地原编号和未明份额。Stock 准备、执行回执、永久拒绝、Use 关闭、后继与真实回包恢复归乙段。|
|077–080|工单、义务、领料和退料只返回 MES_MAT 引用与独立摘要，不登记第二份数量。实物领耗退归 WP08-06。|
|081–082|甲段拒绝非本地签发。IN/OUT 保留各自写者。乙段联验 OUT 暂存不能转抄，在途接收归 WP10-11。|
|083–086、OPS-IF-018|WP10-63 主验具名来源的真实绑定与排他委托、缺前驱、补链只应用一次及同标识异文隔离，续接 CP22、SLOT、REP、原创建槽纯查和永久关闭。|
|087、090|甲段隔离原生 heads、旧按行准备与受管请求。乙段联验技术屏障与阶段竞争及同范围新旧实物写者切换。|
|088–089|WP10-63 主验旧流水只读。成对双腿显示原量，不重做 MOVE。缺腿或来源未知时保留空量及待归属状态。|
|091–093|甲段已验字符串版本、八位小数和撤权隐藏。WP10-63 主验页面收发精度、关闭刷新按原阶段恢复、部分可读与字段限制。|
|094|甲段未测导出。WP10-63 主验 T34 受控导出、下载前再次核权和撤权拒绝，保留原 cut 与未知标签。|
|095|甲段未测实际消费。WP10-10 乙段保留或追踪真实 POSTED 与 Planning 仅 RECEIVED 的独立证据，不能重过账。WP10-63 按其正验联验 T31 页面区分收到和应用，实际应用由消费者证明。|
|096|甲段已分列实测、模拟、静态核对和未测项。静态检查不计业务通过，原验收状态不变。乙段汇齐整卡证据后交独立复核，执行席不自判通过。|
|097|甲段只验两行两根同组成功或回滚。每行只有一个 StockId 和 RootId，同一来源不能重复成行，**一行跨两个根未覆盖**。乙段判断并补齐单行多根分段映射及真实发货，WP10-11 联验只收 A 的 100..102 后对应请求 10..12、来源 1010..1012、在途 8。|
|098|甲段已验阶段同义重排、改配对冲突和非零区间映射。乙段补真实执行的原件绑定。|
|099|甲段已验本地非零需求段和跨请求排他。WP10-63 主验具名来源准确份额及换版不重置余额，WP10-11 联验分收归属。|
|100–104、106|容量及真实指令绑定归乙段。|
|105、112|真实换算引用与固定八位、宽合计、混单位拒绝。库存可执行性归乙段。|
|107–111|甲段核对环境、租户、原始命令及重放。准备回执、知识头、在途 CAS 与缺口恢复留乙段和 WP10-11。|

任务定义中直接后继共 18 条，逐边保留。以下仅说明采用范围，不宣称后继已接通。

|直接后继|续验范围|
|---|---|
|WP06-11|CP22 实际转单与关闭证明|
|WP07-12|委外发料预算与移交|
|WP10-06|库位停用、恢复和退役|
|WP10-11|跨仓在途、差异与全路径恢复|
|WP10-12|移动作业采用与恢复|
|WP10-18|成员树与整树移动|
|WP10-29|库位优化派发、停止和结果采用|
|WP10-31|补货执行、取消和完整阶段恢复|
|WP10-36|版模保管与实物使用|
|WP10-41|样品移动与借还|
|WP10-63|CP22、SLOT、REP、原创建槽纯查及永久关闭、本地页面、旧双腿和缺腿只读、T34 导出及下载撤权|
|WP13-15|运营建议实际执行回执|
|WP14-04|采购来料与供给更新|
|WP14-05|制造与领料|
|WP14-06|财务原义务与纠正|
|WP14-07|工程许可与实际采用|
|WP14-08|跨域撤权、未知与迟到|
|WP14-09|旧写者兼容与迁移回退|

## 乙段交接

- 甲段尚无完成入口。[关闭处理](../../../../CP6.Core/Services/Wms/Transfer/TransferRequestOwnerV1.ManagedStages.cs) 调用 Release 整笔释放绑定，[Occupied](../../../../CP6.Core/Services/Wms/Transfer/TransferManagedStoreV1.cs) 跳过 CLOSED。乙段启用完成量前必须只释放未执行部分，未明继续占用，已关闭请求的已完成段仍须计入并按真实库存结果核根段。以完成 20、停止余 10、再申请原段验证已完成份额不可复用。
- 当前本地需求以版本 1、预期前版 0 登记。乙段接通同来源换版时，按原预算身份及实际前版推进，核已消费、未明和原绑定释放后的余额，防止重置或新版永久冲突。与 WP10-63 的具名来源换版联验。本轮只交接这两项，未改关闭、占用或预算代码。

## 验收定位

[受管请求用例](../../../../CP6.Tests/Erp/TransferManagedRequestPostgreSqlTests.cs) 的前缀为 WP1010_managed_。HTTP 通过实际主机和当前主体访问。SQL 只在隔离 PostgreSQL 18 中执行。表内为原件目录和相应方法的唯一前缀。

|验收|用例与观察|原件|
|---|---|---|
|30 分 20 与 10，未明不复制|unknown_holds 核原需求 80 至 100、根 50 至 70，阻重复 20、允许剩余 10，独立确认后重新分配。two_roots 核第二根超额整笔拒绝、两根一起未明及停止待定。|pg1/results/p003.trx|
|同槽与恢复|concurrent_aliases 两连接、三别名，重放原响应与当前 GET 分开。lost_ack 注入 40001 再丢 COMMIT 确认，按号恢复。http_recovery 对比不可读、缺失与跨租户响应字节，核 Idempotency-Key、强标签与 no-store。|pg1/results/p003.trx|
|三坐标、MAT 及精度|coordinates 逐处改批次、单位、根、站点、仓库和库位，核四类领退料只读及缺签发方。box_conversion 核 2 BOX 到 24 EA 和零范围。stage_preserves 合计 18 万亿，同义重排与改配对冲突。mixed_units 核混单位写前拒绝与第二份预算冲突回滚。|pg1/results/p003.trx|
|迁移与旧入口|versions_are_separate 在装完迁移后执行原生创建。forward_only 逐表逐行比摘要、原 ACL 直接交集、登录撤组与入口到提交。旧表与函数清点见 schema-review.txt，同步了 Core 触发器和迁移号。|pg1/results/p003.trx、pg1/results/p002.trx|
|原件四态、撤权、同根|staged_journal 在保存点内、回滚到保存点、释放保存点但外层未提交、外层回滚分别核对原件读门与第二连接。exact_etags 核对象错标、撤销批准权和日志后撤权。distinct_demands 核 51 行拒绝、不同需求相交根、未知、独立确认和同号重试。|target1/results/p002.trx|
|终检与原移动|TransferRosterCostPostgreSqlTests 三档及最后一次继承撤销。ReservationUseGroupsPostgreSqlTests 和质量移动用例验单组保护、保存点、首次缺席、末次授权及提交确认。|red、pg1、rsvquality、move、target1 及复验原件|

### 甲段返工第一轮

增量证据根下的 red/results/p001.trx 记录修复前 5 项。单撤批准人的请求查询、库存查询或库存行范围时，分配仍能成功。合法大写单位创建报 TRANSFER_COORDINATE_MISMATCH。以上 4 项失败。原先在写日志时撤权的 1 项已被公共检查拦截，随后把注入点移到日志写入后、按批准人身份复读库存权限时，并断言确实命中。

green-build.log 记录十项目 Release 构建，0 错误、318 警告。green-pdb.json 核对 5 份变更源码。green/partitions.json、green/results/p001.trx 和 green-results.txt 记录下列 10 项全部通过，无跳过。与下方首轮历史结果分开计数。

|用例前缀|增量观察|
|---|---|
|approver_read_access，4 项|批准人与分配人分属两角色。三种分配前撤权和提交前收窄批准人库存范围均返回 404，修订不变、无新阶段、无成功日志。权限恢复后原号重试并查回。|
|unit_id_value，1 项|三处大写单位创建、原号和同稿别名重放均返回原快照。签发方改用大写后仍可提交。更换单位、版本、去连字符或带空白均拒绝。|
|concurrent_demands，1 项|两个不同数据库会话、两个已批准需求同时申请同一根的 [50,70)，只产生一个阶段。另一方收到范围冲突，没有成功原件。|
|exact_etags、coordinates、concurrent_aliases、unknown_holds，4 项|复验强标签与批准动作、三坐标、同稿别名、未明份额保留及确认释放。|

### 甲段首次交付的复用依据与失败保留

- 仅运行十项目 Release /m:2 和定向组，逐次使用 heavy-guard，测试经 run-cp6-tests.py --no-build --jobs 1 --timeout-seconds 900，端口 55952–55960。steps.log、disk.log 和各组的 partitions.json、summary.json、results/*.trx 保存执行顺序、选项、计数与逐例结果。
- red 四项按预期失败。初次实现构建的 Json 同名冲突已用 Store.Json 解决。green 的两个权限目录组 9 项通过。其余 18 项在迁移阶段因角色物理表名错误失败，改用 Sys_RoleAction 后才计数据库结果。
- pg1 三档及两项身份目录通过，受管请求 11 项通过、2 项未通过。原作用域终检变更已按不可读隐藏，保存点探针改在外层仍持锁时按两连接直接查询原件，外层结束后再查公开入口。target1 的三项受管请求均通过。原有成功项按未变更路径复用，没有把失败批次整体计作通过。
- rsvquality 质量移动 3 项、预留回归 17 项通过。move 中普通角色及跨站点 4 项通过，另三项遇单占用夹具重复添加同一原件。对完全相同的夹具实例只建一个字典项，不接受两个不同对象的重复 Claim。target1 的末次撤权探针已经验证回滚，错误期待内部码；改按 StockMovementService.MoveAdmission.cs 第 19 行的实际 404 隐藏合同核对。
- recheck/p001 只复验 3 项单占用夹具和 1 项最后继承撤权，4 项均通过。按最后适用结果去重，**56 项通过、0 失败、0 跳过**。其中权限目录 9、身份目录 2、受管请求 14、三档与最后继承撤权 4、预留 17、质量移动 3、带占用移动 7。verified.json、verified-counts.txt 逐项关联实测，核对了发现、执行、跳过、摘要和重复项。
- 最后 fixture1-build 十项目 Release 为 0 错误、241 警告。fixture1-pdb.json 核对 18 份变更 C# 源码与 PDB。相对 scope1 只改两个测试夹具，未改变产品。相对 migration1，scope1 的产品差异仅为受管入口对作用域撤回的隐藏处理，复验了该路径。权限路由目录和无关用例沿用先前实测。使用的 55952–55960 已无监听。
- 本轮执行中 origin/main 已前进到 c4f0c253019638ee31037ff2994c4d5cf9d78bcf。按派工不自行合入 WP04-42，保留主控后续接合。重叠文件为 IdentityDirectoryCoreCatalogV1.json 和 OperationsOwnerV1.cs，接合时保留两方终检及迁移顺序，复验合并后的身份目录与相关回归。本报告不证明新主线已采用。
- 甲段后续按 JOIN-A 接合 Main `c4f0c253019638ee31037ff2994c4d5cf9d78bcf`（#1572），在提交前保留客户资格续证与调拨两项终检，Core 身份目录按原生成器核对，调拨迁移紧随续证迁移，定向验证证据见 `D:/CP6-test-artifacts/WP10-10/join-20261229T003502Z/`。
