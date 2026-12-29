# WP10-10 正式调拨甲段

DEV-4 本地交付范围为需求、受管请求、阶段份额、批准和停止、三坐标、领退料只读关联、原编号查回与占用终检提速。整卡仍需乙段实际执行。指定 Main 基线 6222d5dd2435c82bd1bdb31dee9eaf0eb9eda633，续接起点 52ff389f5c72b488fc4aa09c8b9f122feec6fed7。证据根为 D:/CP6-test-artifacts/WP10-10/a-20261228T221938Z/。各项均为本地证据。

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

|路径|动作及关系|函数和内层调用|
|---|---|---|
|全部受管入口|wms-transfer-request/query；身份门、当前目录、部门、站点仓位映射和环境租约。下表的公共读集及关系图每条路径均要准备。业务图读走 SHARE、写走 SHARE ROW EXCLUSIVE，主数据 SHARE。认证根 UPDATE，fences 用 SELECT FOR UPDATE。另按部门范围读 cp6_operations_owner_v1.department_mappings。|cp6_authentication_v1.acquire → cp6_platform_admin_guard_v1.acquire，cp6_scope_authorization_v1.writers_ready，cp6_transfer_environment_v1.ready → source_profiles。|
|请求 GET、原编号 GET、同号重放|请求、角色范围、wms-stock/query、全部相关库存行与三个位置。原编号追加读 operations 和 managed_versions，回查该版本及 writer_xid。按原编号写路重放仍取写关系锁，不产生新版本。|原件比较和摘要在服务内完成，数据库核 pg_current_xact_id_if_assigned。|
|创建与新别名|新建须 add，别名只追加 operations。按命令再按创建槽取 pg_advisory_xact_lock，首次创建按来源排序再取预算锁。预算头 SELECT FOR UPDATE、INSERT、UPDATE；demand_versions 和 evidence_ids 追加；bindings 读写。|hashtextextended、pg_advisory_xact_lock、pg_current_xact_id。预算及绑定触发 claim_evidence_id、budget_guard、binding_guard，约束调用 valid_map、valid_ranges、measure、sha256。|
|创建、提交和批准|按动作 add、submit、approve。还原 wms-inventory-identity、product、uom-profile、plm-engineering-product、space-site 及库存读权。涉及客户时读业务伙伴原件和范围，含技术基线时沿相应目录取工程基线及依赖。核签发人与商品、单位和站点当前原件。|cp6_inventory_identity_v1.ready、cp6_physical_site_identity_v1.payload、cp6_product_identity_v1.payload。受管版本只 INSERT；日志 INSERT 走认证及下列原有约束触发器。|
|分配、标未明|managed-stage。分配同批准的来源集，附加复核原批准人及读取其他相交根当前阶段。标未明只需原份额、当前范围及绑定。每次写均追加版本与命令。|同上对应读写及预算锁，无 Stock 写者调用。|
|停止、拒绝、确认未发生|停止用 managed-stop，拒绝用 approve，独立确认用 managed-confirm。单段停止、未明保留时只追加版本和日志，整份释放另需预算头、绑定的 SELECT 与 UPDATE。|释放使用 budget_guard、binding_guard。日志内层认证与延迟原件核对见下。|
|MAT 关联 GET|签发方在原事务按主体和当前任务判读权，并核 wms-stock/query 和库存关联。无绑定或数量写。|共用环境及时间复核，缺真实签发方拒绝。|
|既有受管 MOVE 终检|沿原 Stock 写者及所有登记人读权，原部门映射、库存及库存流水均保持原有访问。不增表、不加授权，沿用 [WP10-60](../WP10-60/DELIVERY.md)、[WP10-61](../WP10-61/DELIVERY.md) 和 [WP10-62](../WP10-62/DELIVERY.md) 的过账与名册合同。|沿原继承校验和名册签发人终检，未增加数据库函数。|

下表取自 pg1/results/p003.trx 普通角色用例提交前 pg_locks 与 pg_stat_xact_user_functions 记录，原始摘录为 access.txt。CREATE、RECOVER、SUBMIT、STOP 依次为创建、按号读、提交、读后停止。函数列是该连接观测到的调用集合，含前序调用和延迟触发器，不代表每次只读都会写预算。具体调用按上表区分。触发器由数据库执行，不单独授给终端登录。禁止更新和删除的触发器另复用 cp6_rma_formal_v1.immutable()。授权需相应 schema 的 USAGE；查询需要 SELECT，取 SHARE 表锁的来源还要能取锁，隔离夹具对来源使用 MAINTAIN，对共同业务图使用既有 UPDATE。夹具为测业务路径给测试组广泛读取和函数调用能力，不能把该脚本照搬到生产。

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

按 [任务定义](../../task-definitions.json#L19884)、[原验收](../../assessments/20261011/catalogs/operations.json#L102264) 和本轮分段逐项划界。表内编号省略 AC-TRANSFER-。本地请求只写受管版本、原编号日志、来源需求与绑定。阶段分配不证明实物可用，不产生准备、指令、预留使用、移动、容量或质量结果。

|原项|甲段核对与剩余责任|
|---|---|
|001、003、012、020|本地创建、明确三个位置、两根选择、第二根失败、同一请求及根的相交段。库存空白起点、实际位置与原子过账留乙段。|
|002、004–011、013–019|乙段实物双腿、Claim、Use、容量、资格、用途、所有者、质量和串号。WP10-59 至 62 提供基础能力，旧容量探针不作本卡正式联验。|
|021、022、033、034|同槽并发、同号异体、重放原 201 与当前 GET 分开，写权撤回后仍按当前读权披露。|
|023、036、099|来源预算键跨请求稳定，重复或超额分配整笔拒绝。非零需求映射贯穿绑定与阶段。跨仓分收归 WP10-11。|
|024–028|内容冻结、审批分离、批准人当前权、版本和修订分开，批准不写库存。准备与实际执行的批准终检归乙段。|
|029–032、050|草稿撤回、未执行段停止、未明继续占用。停与真实执行竞争、原准备关闭和已过账处置归乙段。|
|035|甲段没有受管改稿命令。同稿重放不产生业务修订。旧原生改稿维持原合同，受管改稿原验收未据此关闭。|
|037–046、057–076|保留在途坐标。跨仓、损失、纠错、补链、迟到事实和案例归 WP10-11。|
|047–049、051–056|甲段只证明本地原编号和未明份额。Stock 准备、执行回执、永久拒绝、Use 关闭、后继与真实回包恢复归乙段。|
|077–080|工单、义务、领料和退料只返回 MES_MAT 引用与独立摘要，不登记第二份数量。实物领耗退归 WP08-06。|
|081–086、OPS-IF-018|甲段拒绝非本地签发。IN/OUT 保留各自写者。在途接收归 WP10-11，规划、SLOT、REP、外部来源版本补链及原创建槽纯查与永久关闭归 WP10-63。|
|087–090|原生 heads、旧按行准备与直接移库不接受管请求。新旧实物写者切换、技术控制和旧流水归属留乙段联验。|
|091–093|数量与版本用字符串，当前范围或读权撤销同体隐藏。页面、关闭窗口恢复归 WP10-63。|
|094–096|整卡保留导出与消费者应用证据缺口，未据静态检查判通过。|
|097–098|阶段同义重排、改配对冲突、原始需求段与根段映射。实际发货留乙段，分收留 WP10-11。|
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
|WP10-63|CP22、SLOT、REP、原创建槽纯查及永久关闭、本地页面|
|WP13-15|运营建议实际执行回执|
|WP14-04|采购来料与供给更新|
|WP14-05|制造与领料|
|WP14-06|财务原义务与纠正|
|WP14-07|工程许可与实际采用|
|WP14-08|跨域撤权、未知与迟到|
|WP14-09|旧写者兼容与迁移回退|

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

### 复用依据与失败保留

- 仅运行十项目 Release /m:2 和定向组，逐次使用 heavy-guard，测试经 run-cp6-tests.py --no-build --jobs 1 --timeout-seconds 900，端口 55952–55960。steps.log、disk.log 和各组的 partitions.json、summary.json、results/*.trx 保存执行顺序、选项、计数与逐例结果。
- red 四项按预期失败。初次实现构建的 Json 同名冲突已用 Store.Json 解决。green 的两个权限目录组 9 项通过。其余 18 项在迁移阶段因角色物理表名错误失败，改用 Sys_RoleAction 后才计数据库结果。
- pg1 三档及两项身份目录通过，受管请求 11 项通过、2 项未通过。原作用域终检变更已按不可读隐藏，保存点探针改在外层仍持锁时按两连接直接查询原件，外层结束后再查公开入口。target1 的三项受管请求均通过。原有成功项按未变更路径复用，没有把失败批次整体计作通过。
- rsvquality 质量移动 3 项、预留回归 17 项通过。move 中普通角色及跨站点 4 项通过，另三项遇单占用夹具重复添加同一原件。对完全相同的夹具实例只建一个字典项，不接受两个不同对象的重复 Claim。target1 的末次撤权探针已经验证回滚，错误期待内部码；改按 StockMovementService.MoveAdmission.cs 第 19 行的实际 404 隐藏合同核对。
- recheck/p001 只复验 3 项单占用夹具和 1 项最后继承撤权，4 项均通过。按最后适用结果去重，**56 项通过、0 失败、0 跳过**。其中权限目录 9、身份目录 2、受管请求 14、三档与最后继承撤权 4、预留 17、质量移动 3、带占用移动 7。verified.json、verified-counts.txt 逐项关联实测，核对了发现、执行、跳过、摘要和重复项。
- 最后 fixture1-build 十项目 Release 为 0 错误、241 警告。fixture1-pdb.json 核对 18 份变更 C# 源码与 PDB。相对 scope1 只改两个测试夹具，未改变产品。相对 migration1，scope1 的产品差异仅为受管入口对作用域撤回的隐藏处理，复验了该路径。权限路由目录和无关用例沿用先前实测。使用的 55952–55960 已无监听。
- 本轮执行中 origin/main 已前进到 c4f0c253019638ee31037ff2994c4d5cf9d78bcf。按派工不自行合入 WP04-42，保留主控后续接合。重叠文件为 IdentityDirectoryCoreCatalogV1.json 和 OperationsOwnerV1.cs，接合时保留两方终检及迁移顺序，复验合并后的身份目录与相关回归。本报告不证明新主线已采用。
- 甲段后续按 JOIN-A 接合 Main `c4f0c253019638ee31037ff2994c4d5cf9d78bcf`（#1572），在提交前保留客户资格续证与调拨两项终检，Core 身份目录按原生成器核对，调拨迁移紧随续证迁移，定向验证证据见 `D:/CP6-test-artifacts/WP10-10/join-20261229T003502Z/`。
