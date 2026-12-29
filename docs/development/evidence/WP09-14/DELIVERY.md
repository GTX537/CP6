# WP09-14 同叶检验新周期及完整后继决定

在 Main 的 codex/wp09-14 上从 0494eab1d3e871e4abbc3867993ac8d7b655fed5 开始。DEV-2 只处理同一实收叶的专业重检，沿用原采购许可、入库请求、库存实物根和原映射。没有创建新收货、过账、商业验收或生产授权。

## 业务入口和版本

- 在 /api/wms/qc-inspection/purchase/v1/tasks/{task}/cycles 提交 I49，task 是已重开的前驱任务。请求带标准小写 D 形 Idempotency-Key、批准版 If-Match，以及 revision、contentDigest 两个字段。POST 同路径的 /check 以同键同体核对。GET /api/wms/qc-inspection/purchase/v1/operations/{key} 走既有历史披露门。沿用检验 query、add、edit、judge，路由按 HTTP 动词和模板进 OwnerPermissionRoutes。
- I49 在原 Part 上只追加一次新任务。任务保存根、周期数、准确前驱批准、已生效的范围及头摘要、旧决定和每个沿用槽的原观察。新旧槽按批准对应，样本、测量引用、原时间、复核和历史失败保持原值。按 QA-IQC-01.md 第 46 行，同周期同成员同测点的多特性共用一个样本。部分沿用时，待测特性可使用该样本，读数、测量号和复核仍需新建。没有沿用样本的位置须实际采样。原任务表已有租户、环境、收货、Part、周期唯一键。并发同批批准以同一个已提交新任务答复，每个受理的原编号只记自己的结果。
- I15/I16 重新采样、测量、独立复核并提交完整快照。新任务的观察头从 1 起。旧任务的修订和 REOPEN 只校验前驱。I19 至 I22 独立冻结、复核、决定。处置事件修订按任务计，原决定消息按族和 InspectionSource 连续计。首包仅 FULL_SNAPSHOT，保留替代关系，双路使用同一份语义和不同消息号。
- 原版 ScopeProof 随决定查询，按消息号查回 GR 和 Stock 原信封。GR 外层绑定原行和当前有效范围，Stock 使用映射反投影后的局部半开段。数量 80 不替代坐标上界 100。原任务、原包、原范围和已提交影响保持可读。再次作废按最新已提交周期推进，前一周期没有恢复效力。
- 只在来源、权属、期限、方法、逐槽批准、任务头、结果和义务均符合时推进。签发事务写目录、决定、双路信封、原命令与审计，终检复读当前目录、决定和每腿字节。原键只认已提交结果。确认回滚的 40001、40P01 最多三次整笔尝试，提交应答未明只查原编号。

### 来源再次更正后的观察和复测

同叶第二轮已激活、从未签发且仍为最新周期，来源更正将其重开后，以第二轮任务号取新选项、逐槽独立批准并激活第三轮。连续中断时，每次都从最新周期取观察。重评同时核对两组原件。已签发任务（含初检）仍要求当前头已核且与签发快照一致。更正前的旧失败允许未复核或被退回，按实际状态沿用。

1. 当前被重开的任务提供最新更正、范围、目录、任务与业务结果头及观察快照。按下表区分已核沿用、带入待复核和重新测量。待测位置不得从更早的已签发快照补读数，未完成的任务无需补造提交。接续后只能复核原批准依据，不能再为旧任务另制清单。
2. 最近一次真实签发的任务由周期所载前驱决定号定位。核对同根同叶、实物和入库引用、族、已提交决定、当时提交的完整快照及两路原包。分属两个任务时，批准依据另含 issuedTask，记录实际签发任务号、任务修订、处置修订、业务结果头、重开号及快照摘要。两组头都在同一 Part 锁后和提交前再核。

|第二轮中断时的观察|批准清单和第三轮办理方式|
|---|---|
|有效基础槽已核|REUSE 保留样本、当前读数、原时间、复核和全部历史，不允许直接改写沿用槽。当前为 PASS 但历史含 FAIL 时，沿用结论仍为 FAIL。|
|有效基础槽的当前头未核或被退回，历史含 FAIL|新旧槽两端均标 CARRY_PENDING，原因写 UNREVIEWED 或 RETURN，不给沿用结论。按原状带入，退回后在新槽更正并独立复核。原录入人、采样人不得自核。未完成复核不能提交、冻结或签发。|
|历史 FAIL 后改测|PriorFailures 逐版列失败引用和最后复核号。未核时复核号为空、reviewDisposition 为 UNREVIEWED，退回时保留退回号并写 RETURN。已有 VERIFIED 的历史行保留原编码。复核当前头不能消除历史失败。|
|空槽或无历史失败的未核读数|空槽不伪造测量行，未核读数按 NOT_VERIFIED 排除。待测槽标 NEW_MEASUREMENT，需真实采集和复核。|
|成员整件作废|核对基础槽、开组时的测量引用、批准、规则、子槽编号和成员坐标后按 VOID 排除。无需补齐组内读数、复核或裁决。|
|成员有效，复测未完成，所有子槽历史都无 FAIL|按 INCOMPLETE_RETEST 排除该组，基础槽按上列规则办理。开组后更正基础头、裁决后更正或再次复核导致旧裁决已不覆盖当前头的，也按未完成办理。|
|成员有效，未完成的复测有子槽曾经 FAIL|批准清单的基础槽行和新任务的对应槽均保存 retestFailures，逐版列原任务号、复测组号、子槽号、测量引用、复核号及 UNREVIEWED、RETURN 或 VERIFIED。基础槽已核则按 FAIL 沿用，未核则带入待复核，UNKNOWN 须先更正。无需补核旧子槽。即使基础读数合格、子槽已改测合格或新组全部合格，该件仍只能拒收。再次中断继续携带原引用。|

追溯被排除的复测组时，按批准清单 excludedRetests 的组号、基础槽和全部子槽号（含未测槽）查同版依据快照中的 episodes、slotEntries、rulings。开组批准和旧裁决批准引用分别见 approval 和 rulingApprovals。已签发任务整件作废的复测可从依据快照按组号查回。旧任务只读。

带入和沿用都须核对成员证明、坐标、方法及标准。旧槽号只在批准的历史记录中有效，新更正以新槽号追加，保留原测量号和连续版本。已核沿用与待复核观察分开保存，旧原件没有的可选字段不补写。旧任务继续拒绝写入。

第三轮首包 FULL_SNAPSHOT 覆盖整个有效范围。例如保留 [0,20) 与 [45,100)，只有原 10 件失败时为 65 件接受、10 件拒绝。若第二轮 [0,5) 另有失败，复核后为 60 件接受、15 件拒绝。两例都守恒为 75 件，流位置从第一轮的 1 接到 2。第二轮保留原任务、观察、失败和重开记录，零决定、零信封。原有周期唯一键、最新已提交任务、批准和 Part 锁共同排除重复激活。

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

前滚迁移 20270105110000_PurchaseInspectionSuccessorCycleV1 仅在既有 IQC 表增加后继原件约束和决定唯一索引。Core 身份目录同步，旧行不改写，无新增表、函数、触发器或 GRANT。部署前由本机主总控核对真实组权限，本卡没有读取生产授权。

### 普通组部署核对

按下表叠加各路径的共同依赖。所有被访问模式均需 USAGE，读取表或视图需 SELECT，直接调用的函数需 EXECUTE。行锁另需相应表至少一列的 UPDATE。SECURITY INVOKER 函数按调用者核内层权限，SECURITY DEFINER 内的表锁、行锁及函数由定义者代持。触发器由 PostgreSQL 调用，运行角色仍须能执行触发函数以内调用者身份访问的操作。本卡未授权。隔离库组对多个模式有宽读权和执行权，仅验证继承、提交与撤组。**部署前必须在全量迁移的隔离库用拟部署的最小权限组，从入口前切换为仅继承该组的成员，逐条跑到提交、查回、撤组失权后再放行。** 样本须包含直接授权订单（AUTHORIZED_PURCHASE）、供应商、币种、税码和汇率来源，并覆盖实际启用的 PR、RFQ、工程和专业来源。

|共同依赖|表、函数和锁|适用条件与代码依据|
|---|---|---|
|身份与读围栏|读 public 下的 Sys_Tenants、Sys_Users、Sys_Roles、Sys_UserRole、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm、Sys_Dept，及 cp6_authentication_v1.identity_admission_revisions。历史及写前原键探测对 cp6_platform_admin_guard_v1.root 取 FOR SHARE。|OperationsOwnerV1.cs 第 80–99、150–185、444–447 行，PostgreSqlPermissionReader、CurrentFieldPermissionSourceReaderV1、PostgreSqlOrganizationV1。按实际部门范围、菜单、字段和来源复查。|
|身份与写围栏|执行 cp6_authentication_v1.acquire() 及内层 cp6_platform_admin_guard_v1.acquire()，后者实际读并 UPDATE root.revision。IQC 读写租约还执行 cp6_scope_authorization_v1.writers_ready()，读该模式 environment、fences，对 fences 取 FOR UPDATE。writers_ready 读 pg_trigger 校验已启用的权限写围栏。|ScopeAuthorizationFenceV1.cs 第 52–96 行，AuthenticationPolicyGuardPostgreSqlV1.cs 第 10–17 行，PlatformAdminGuardPostgreSqlV1.cs 第 16–24 行。原键历史入口先取读围栏，税码回执再进写围栏。GR 更正走独立 Serializable 写围栏。|
|采购披露|读 cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers，查找绑定时读 rates、tax_uses，空集也要查询。读 cp6_pur_gr_v1 的 arrivals、receipts、facts，按原行映射读 slices。执行该模式 committed_facts(uuid,uuid,pg_snapshot) 和 committed_tuple(xid)，前者以调用者权限读 facts，后者核事务可见性。读 cp6_scope_authorization_v1.environment。|GoodsReceiptProviderV1.cs 第 154–169、230–247 行，GoodsReceiptStoreV1.cs 第 35–86 行，PurchaseOrderCommercialOwner.Receipt.cs 第 115–179、193–249 行。历史读取也须按 PO、到货、收货和更正原件过披露门。|
|采购锁及条件来源|订单根取事务咨询锁。RFQ 来源按单据和组加咨询锁，读 cp6_rfq_v1 的 rfqs、records、states、edits、links、site_access、source_versions、source_readers。直接或经 RFQ 有 PR 时，按原件读 cp6_main_owner_v1 的 pr_heads、pr_shares、pr_claims、pr_revisions、pr_lines、pr_assignments、pr_slots、pr_roots。执行 pr_hold_receipt_head(uuid,uuid)、pr_receipt_site_for(uuid,uuid,text,text,boolean)、pr_hold_receipt_grant(uuid,uuid)，由定义者执行 committed_tuple 并在 pr_heads、pr_access（锁定参数为真）、pr_shares 取 FOR SHARE。执行 cp6_pur_gr_v1.hold_arrival(uuid,uuid)、hold_receipt(uuid,uuid)，定义者在 arrivals、receipts 取 FOR UPDATE。|PurchaseOrderCommercialOwner.Receipt.cs 第 44–45、115–125 行，RfqRevisionOwner.Store.cs 第 246–261 行，PurchaseRequestSourceOwner.Queries.cs 第 288–311 行，20261210090000 迁移第 12–36 行。更正的 HoldRoots 只锁 PO、到货和收货。普通查回不取上述准入锁。|
|库存地址及入库|读 cp6_inbound_receipt_v1 的 requests、facts、source_roots，校验来源区间时读 source_ranges。对 source_roots 需 INSERT，即使命中 ON CONFLICT。执行 hold_source(uuid,text)、hold_request(uuid,uuid)，由定义者对 source_roots、requests 取 FOR UPDATE。库存原件按链读 cp6_stock_posting_v1 的 executions、results、aliases、source_uses、command_keys 及适用的 legs、root_legs、root_identities、pool_writes。|InboundReceiptProtocolV1.PurchaseQuality.cs 第 31–62 行，InboundReceiptStoreV1.cs 第 123–149 行。只读重评选项走 HasSources，不登记别名、不取下行写表锁。|
|库存预取表锁|public."T_Stock" 取 SHARE ROW EXCLUSIVE，核 UPDATE。cp6_stock_posting_v1 的 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 全部取 ROW EXCLUSIVE，隔离组以各表 INSERT 满足。核 pg_locks、pg_trigger、pg_proc、pg_class、pg_index 及绑定和索引目录可见性。|StockMoveLockPlanV1.cs 第 33–36 行，StockProfileExecutorV1.Posting.cs 第 11–12、104–165 行。仅地址预取和原件复读，六条路径都不实际改 T_Stock 或这 15 张过账表。不能仅授 SELECT 取这些锁。|
|工程、专业与目录|工程围栏启用且触达对应来源时执行 cp6_engineering_baseline_v1.hold_source(text)，定义者对对应来源保护表取 SHARE NOWAIT。旧结构探测读 public."__EFMigrationsHistory"。专业适配器按实际来源需有商业依据、技术绑定、方法、设备、复核、资格和复用规则原件读权。读 cp6_quality_policy_v1 的 revisions、source_originals、family_cuts，按引用核 inspection_sources、inspection_adoptions、task_contexts、effect_uses。|EngineeringBaselineSourceFenceV1.cs 第 19–45 行，20261130090000 迁移第 72–86 行，QualityPolicyOwnerV1.Reassessment.cs 第 30–94 行。专业模拟源不能证明生产适配器私有表的权限。目录 36、政策头 40、同 Part 41 用事务咨询锁，不对业务原件做 UPDATE。|
|检验与命令|读 cp6_wms_iqc_v1 的 tasks、observation_events、reassessments、dispositions、deliveries，按影响及用途读 impacts、effect_uses。读 cp6_main_owner_v1.operations，IQC 正式受理另需 INSERT，结果、对象和审计同一行。authority_gate 触发 cp6_authentication_v1.before_change()，内层再经上述两层 acquire() 更新 root。|MainOwnerOperationJournalV1.cs 第 40–84 行，20261022061500 迁移第 27–32 行。operations 的延迟触发函数 cp6_location_rule_review_control_v1.command_complete()、cp6_controlled_document_v1.availability_complete()、cp6_requirement_impact_v1.complete() 按 Owner 分支，IQC 不写这些模块。IQC 仅追加保护触发器不在 INSERT 时调用。|

### 条件来源的共同依赖

下表中的四条检验写路径指 I49、I15/I16、I19 和 I22，六条路径还包括 GR 来源更正和历史查回。直接授权订单由 Pur/PurchaseOrderCommercialOwner.cs 第 161–169、188–218 行及 PurchaseOrderCommercialOwner.Authorized.cs 第 55–105 行查供应商、币种、产品和财务绑定。RFQ 经 Pur/RfqRevisionOwner.Handoff.cs 第 79–114 行按原组凭据读取，RfqRevisionOwner.Store.cs 第 52–117、173–185 行按来源分支。路径以 CP6.Core/Services 为根。

|共同依赖|表、函数和锁|适用条件与代码依据|
|---|---|---|
|供应商原件|读 public."T_WebBusinessPartner"、public."M_Base"，main_bp 的 heads、profile_revisions、bases、base_grants、scopes。对 main_bp.bases、main_bp.base_grants、public."M_Base" 取 FOR SHARE，三表各需至少一列 UPDATE。|直接授权订单必经，RFQ 有 SUPPLIER 来源时必经。六条路径均适用。Erp/BusinessPartnerWorkspaceV1.Query.cs 第 12–23 行，Erp/BusinessPartnerWorkspaceV1.Store.cs 第 119–132、214–235 行。|
|产品原件|读 public."T_ProductMaster"，cp6_product_identity_v1 的 heads、versions。执行 cp6_product_identity_v1.payload(jsonb)。读 pg_trigger。|直接授权订单、RFQ 的 ITEM 来源及质量策略引用产品时。六条路径均适用。Erp/CommercialProductIdentityReader.cs 第 136–165 行的 ReadOwnedAsync。|
|币种原件|读 cp6_currency_policy_v1 的 heads、versions，并对两表执行 LOCK TABLE IN SHARE MODE。每表需 UPDATE、DELETE、TRUNCATE 或 MAINTAIN 之一，仅 SELECT 不够，工程围栏函数不代持。|直接授权订单必经，RFQ 有 CURRENCY 来源时必经。六条路径均适用，查回也取此锁。Erp/CurrencyPolicyStoreV1.cs 第 39–47 行，Erp/CurrencyPolicyOwnerV1.cs 第 48–57 行。|
|单位原件|读 cp6_uom_profile_v1 的 heads、versions。工程围栏启用时执行 cp6_engineering_baseline_v1.hold_source('uom')。未启用时直接对 heads、versions、product_heads、product_versions 取 SHARE 表锁，需上述写类权限之一。|激活、测量、冻结、签发必经。见 Mes/QualityPolicyOwnerV1.Inspection.cs 第 205 行及 Mes/QualityPolicyOwnerV1.Sources.cs 第 103–125 行的 Requirements，局部与规范单位不同时另经 Mes/QualityPolicyOwnerV1.Mapping.cs 第 55–68 行。Erp/UomProfileStoreV1.cs 第 40–47 行。|
|质量规格、产品映射和站点|读 cp6_quality_specification_v1 的 heads、versions、controls、records，执行 cp6_quality_specification_v1.ready()。规格读 cp6_engineering_product_v1 的 heads、versions，按映射引用读 mapping_heads、mapping_versions，另读 public."Space_Site"，cp6_physical_site_identity_v1 的 heads、versions 及 pg_trigger，执行 cp6_physical_site_identity_v1.payload(jsonb)。对应执行 hold_source('quality')、hold_source('engineering_product')、hold_source('site')。|四条检验写路径都核规格、工程产品和站点，映射按实际引用。Mes/QualitySpecificationStoreV1.cs 第 40–50 行，Mes/QualitySpecificationAuthorityService.Sources.cs 第 13–49、58–88 行，Plm/EngineeringProductStoreV1.cs 第 41–46 行，Space/PhysicalSiteIdentityReaderV1.cs 第 16–42 行。|
|受控文件|读 cp6_controlled_document_v1 的 heads、versions、availability，cp6_engineering_revision_v1 的 heads、working_versions，cp6_document_review_application_v1 的 applications、receipts，以及 cp6_file_content_v1 的 contents、heads、events、dispositions、disposition_completions。执行 cp6_controlled_document_v1.ready()、cp6_controlled_document_v1.availability_ready()，cp6_document_review_application_v1.ready()、cp6_file_content_v1.ready()、cp6_file_content_v1.workflow_ready()，以及 hold_source('revision')、hold_source('document')、按文件来源 hold_source('file')。|政策或规格引用受控文件时。Mes/QualityPolicyOwnerV1.Sources.cs 第 69–83 行的 ProfessionalDocuments，Plm/ControlledDocumentStoreV1.cs 第 28–38 行，Plm/ControlledDocumentOwnerV1.Sources.cs 第 17–81 行、Plm/DocumentReviewApplicationStoreV1.cs 第 14–57 行、Pub/FileContentStoreV1.cs 第 34–64 行。审查与文件的下层表须在最小组实跑时逐项确认。|
|PR 当前范围|读 cp6_main_owner_v1.pr_installations。更正和查回执行 cp6_main_owner_v1.pr_access_for(uuid,uuid)，由定义者对 pr_access 取 FOR SHARE。检验写路径用已列的 pr_receipt_site_for。|订单含 PR 份额时。Pur/PurchaseRequestSourceOwner.cs 第 93–136 行，Pur/PurchaseRequestSourceOwner.Queries.cs 第 281–286、338–366 行，20261201163500 迁移第 93–95 行。|
|财务上下文|读 cp6_fin_mfg_v1 的 contexts、members、ledgers。|订单绑定汇率或税码时。Fin/ManufacturingFinanceScopeV1.cs 第 96–105 行。|
|汇率原件|执行 cp6_fin_fx_v1.gate(uuid)（租户级事务咨询锁）和 cp6_fin_fx_v1.pin_context(uuid,uuid,uuid,uuid)（定义者对上述三张财务表取 FOR SHARE）。读 cp6_fin_fx_v1 的 consumer_intents、business_uses、consumer_results、use_bindings，按汇率版本读 series、facts，按选择读 observations。|cp6_po_v1.rates 有绑定，或 RFQ 有 FX、FX_REFERENCE、带汇率选择的 TERMS 来源时。检验写路径见 Fin/FxPublicationOwnerV1.Use.cs 第 273–369 行，更正和查回见同文件第 35–75 行，绑定及上下文见第 226–256 行，另见迁移 20261201110000 第 71–83 行。Fin/FxPublicationStoreV1.cs 第 14–59、103–135、172–180 行。|
|税码原件|读 cp6_fin_gl_v1 的 books，RFQ TAX 历史版本另读 versions。税码使用回执还要读 use_registrations、use_intents、use_receipts、use_results。执行 cp6_authentication_v1.acquire() 和 cp6_fin_gl_v1.pin_use_scope(uuid,uuid)（定义者对 use_scope_fences 取 FOR SHARE NOWAIT）。取账套共享事务咨询锁。读 cp6_po_v1.commands，RFQ 来源另读 cp6_rfq_v1.tax_receipts、commands。|cp6_po_v1.tax_uses 或 RFQ 选择有税码回执时。查回路径也会执行 acquire()，因此查回角色同样需要 root 的 UPDATE。Pur/PurchaseOrderCommercialOwner.Tax.cs 第 52–94 行，Pur/RfqRevisionOwner.Basis.cs 第 19–62 行，Fin/GlAccountWorkflowOwnerV1.Participation.cs 第 18–34、86–131 行，Fin/GlAccountScopeGateV1.cs 第 10–33 行、Fin/FinMasterUseParticipantV1.cs 第 196–218 行。|
|部门范围|读 cp6_operations_owner_v1.department_mappings。|上述产品、伙伴、单位、币种、规格等来源的数据范围为 2、3、4 时。Integration/StandaloneDepartmentScopeV1.cs 第 13–40 行。|
|偏差占用|读 cp6_main_owner_v1 的 deviation_scopes、deviation_versions、deviation_claim_originals、deviation_claim_shares、operations、release_reservation_shares，以及 cp6_engineering_baseline_v1.baselines 和 cp6_engineering_revision_v1.working_versions。|质量映射带 Deviation 时。Mes/QualityPolicyOwnerV1.Mapping.cs 第 41–53 行及第 126 行起，Plm/DeviationClaimStore.cs 第 23–76 行、Plm/ReleaseReservationStore.cs 第 20–56 行。放行预留的下层表须在最小组实跑时确认。|
|库存触发器校验的模式|cp6_stock_move_v1、cp6_stock_ordinary_authority_v1、cp6_storage_core、cp6_warehouse_draft_v1、cp6_stock_creation_writer_v2 的 USAGE。T_Stock 绑定校验用 to_regprocedure 按名解析这些模式的函数。|取库存预取锁的四条检验写路径。Wms/StockKernel/StockProfileSourceV1.cs 第 73–124 行的 ReadBindings。模式使用权按调用推断，待最小组实跑。|

相对 VERIFY-R1 清单，按实现补列了站点 payload、受控文件审查及内容表、放行预留份额。另区分了 PO 查空与有绑定、RFQ 税码版本与使用回执。未启用工程围栏时按 Plm/EngineeringBaselineSourceFenceV1.cs 第 39–51 行核各 Store 的直接 SHARE 表锁，文件还包括 draft_sets、draft_items、draft_bindings、disposition_attempts。hold_source 均属于 cp6_engineering_baseline_v1。

|实际入口|需叠加的共同依赖|本路径实际增量|
|---|---|---|
|I49 激活及核对|身份与读写围栏、采购披露及锁、库存地址及入库、库存预取表锁、工程专业与目录、检验与命令，并叠加上表全部适用来源|正式激活 INSERT tasks、operations。重演不重复建任务，核对回滚。前置 I42–46 独立制单及批准还需 INSERT reassessments、operations。|
|I15/I16 测量、复核、提交|同 I49，含旧任务、批准与双包复读|INSERT observation_events、operations。已冻结或已有决定时改测可追加 dispositions 的 REOPEN。已有当前决定时另需 INSERT impacts、cp6_quality_policy_v1.family_cuts 和 family_outbox。|
|I19 冻结、独立审核|同 I49，读本任务处置和用途|INSERT dispositions、operations，不签发消息。|
|I22 签发|同 I49，目录取写模式，复读已写决定和双包|INSERT dispositions、deliveries、operations、cp6_quality_policy_v1.family_cuts 和 family_outbox。替换本任务当前决定时另需 INSERT impacts。|
|GR 来源更正|身份写围栏、采购披露及 HoldRoots，按来源叠加供应商、产品、币种、PR 当前范围、财务上下文、汇率、税码和部门范围。读 cp6_pur_gr_v1.commands、cp6_wms_iqc_v1.receipt_dependencies 视图，命中变化叶时读 tasks、observation_events、dispositions、effect_uses 和 family_cuts，按 36、40、41 加锁|INSERT cp6_pur_gr_v1.facts、commands、acceptance_outbox。命中时 INSERT dispositions、family_cuts、family_outbox，有当前决定才 INSERT impacts。见 GoodsReceiptProviderV1.Scope.cs 第 131–158 行和 IqcSourceBarrierV1.cs 第 18–80 行。|
|历史、批准、双包和原键查回|身份与读围栏、采购披露、检验与命令，按任务及批准核专业证据。与更正相同，按来源叠加供应商、产品、币种、PR 当前范围、财务上下文、汇率、税码和部门范围|Serializable 同快照读原件，读 root 仍需行锁权限。币种直接取 SHARE 表锁，税码回执触发 acquire()，需 root.revision 更新权。无业务 INSERT。写前查空后继续试办的 /check 另按对应写路径核权。|

## 验收及剩余出口

|原验收|本卡用例或证据|剩余出口|
|---|---|---|
|AC-IQC-102、042，GR-AC098|Wp0914_P80 对照百件首检、两段有效范围、70/10、双包和旧原件|直接依赖方 WP07-07 独立复核商业范围、GR/PO 采用和展示|
|AC-IQC-107|Wp0914_D_only 验旧头 1→2 和新头 1。Wp0914_R1_other_leaf 验 C 的更正不打断 D。Wp0914_R1_void_first、void_before_sampling 和 Wp0914_R2 两例验跨过未签发周期，Wp0914_H1 验并发与恢复|WP14-04 联验商业与库存两种采用顺序|
|AC-IQC-038、041，GR-AC106|Wp0914_P80、Wp0914_H1 和检验分区回归覆盖错误坐标、错分、首次 DELTA。Wp0914_R2 两例核历史失败、独立复核、复测归属及分段守恒。Wp0914_R3_interruption_matrix 核子槽历史失败随清单进入后继，重新复测仍不可放行|WP07-07 校验商业接收、缺口和补链|
|AC-IQC-103、043、044|Wp0914_R1_three_gates 逐阶段核下表。Wp0914_migration 对比跨租户、缺版本、缺原键和撤组后的隐藏正文|专业门归本卡。WP09-07 只承担 NCR|
|AC-IQC-074、075|Wp0914_R1_void_first、decision_first 在两条连接实测阻塞双方。Wp0914_H1、P80 与原更正回归覆盖丢回包、第二路故障与保存点|库存接收另立补卡，普通 MOVE 仍拒绝，见下文|
|正三及旧合同|Wp0914_migration、原检验、目录和权限回归|不将普通组模拟作为生产部署证明|

task-definitions.json 中直接依赖 WP09-14 的只有 WP07-07。WP14-04、WP09-07 为分工说明。前端补齐处置视图和包的 resultSetHead、观察槽的 retestFailures 类型声明，没有调整商业消费、普通 MOVE、页面行为、台账或其他工作树。

同一隔离库的 Wp0914_R1_three_gates 按以下参数逐项尝试。每次拒绝都核对任务、处置、批准、信封、目录、目录消息和命令总数不变。最后用真实来源更正使正在审核的任务失效，确认旧决定原件仍可读。用例通过数据库命令拦截模拟头变化，原表保持只追加。

|注入或先成事实|I49|冻结|I22|
|---|---|---|---|
|同事务暂存另版 APPROVED|拒绝自写|拒绝自写|拒绝自写|
|复用批准的核验资格失效|拒绝|拒绝|拒绝|
|原任务多一次重开，事件总数不变|批准依据不符|批准依据不符|批准依据不符|
|专业方法版本变化|IQC_REUSE_METHOD_MISMATCH|IQC_REUSE_METHOD_MISMATCH|IQC_REUSE_METHOD_MISMATCH|
|只撤本动作资格|撤 ACTIVATE_CYCLE|撤 FREEZE|只撤 DECIDE，403 且无双包|
|来源更正抢先|IQC_REASSESSMENT_PREDECESSOR_REQUIRED|重新读取标签后遇 IQC_CYCLE_CHANGED|原批准包的标签过期，IQC_DISPOSITION_CHANGED|
|任务与包的绑定|跨任务套用批准被拒|新任务的包绑定本任务及结果头|跨任务错包、送审后本任务结果头变化均被拒|

### WP07-07 商业采用交接

多叶收货中，未变叶或先签发叶的 ScopeProof 仍绑定该叶当时的整单标签及版本。另一叶随后更正时，Pur/GoodsReceiptReductionV1.cs 第 20–24 行按当前整单标签和版本构造期望范围，可能返回 GR_QUALITY_SCOPE_MISMATCH。WP07-07 需核对原叶、逐版更正和当前有效范围，验证只改另一叶与本叶后改两种顺序，保留本叶失效检查。本卡未调整商业采用。

### 已知限制

以下情况由主控另立补卡，本轮没有打开旧任务写入口。

- 已签发后改测导致快照变化，或撤回后尚未重签就发生作废，前驱不再满足签发条件，返回 IQC_REASSESSMENT_PREDECESSOR_REQUIRED，当前无法续办。
- 保留槽的方法版本变化时先返回 IQC_REUSE_METHOD_MISMATCH，即使专业来源指定重测也不能直接改为新测量。
- 有效成员的基础槽或未完成复测有历史 FAIL，若专业来源要求 RequireNew 或新选择中没有对应槽，返回 IQC_FAILED_OBSERVATION_REQUIRED，尚不支持携带失败另测。
- 裁决仍覆盖当前读数及复核且成员仍有效，或只作废了复测成员的一部分，返回 IQC_RETEST_REUSE_UNSUPPORTED。请联系质量负责人隔离该批次，提交裁决和范围更正记录申请专项处理。归属证据对不上仍以 IQC_RETEST_INCOMPLETE 拒绝，须由质量负责人联系数据管理员核查。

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

第一轮七组共 31 条通过，0 失败、0 跳过。见各组 results/p001.trx、summary.json 及汇总 cases.txt、verified-results.txt。构建前后核对 10 个本轮源码与 4 份程序集摘要，专属端口结束时无监听。没有变更迁移、身份目录或路由，复用上述接合证据 cases.txt 第 2–9 行的路由和身份目录门禁。未执行全量或生产最小组验证。第一轮未覆盖未核失败和未完复测中断，第二轮按上表接续，仍拒绝丢弃有效基础槽的历史失败。

本机跟踪目标后续前进到 c4f0c253019638ee31037ff2994c4d5cf9d78bcf，出现 20270104100000_BusinessPartnerMappingRenewalV1，与本卡相对共同基线的变更在 Core 身份目录重叠。见 target-drift.txt。本轮没有接合该目标，采用前由主控按最新目标接合并核验目录。

2026-12-28 在候选 `86a9112b7` 上接合主线 `c4f0c2530`，将本卡迁移由 `20270103100000` 改为 `20270104110000`，迁移内容不变，Core 身份目录由原生成器重出，仅在 `20270104100000` 后追加本卡一条，证据见 `D:/CP6-test-artifacts/WP09-14/join2-20261228T233215Z/`。

## 第二轮返工验证

从 3549500b8afe36095855c5278e9116d96d5c8c70 开始。证据根为 D:/CP6-test-artifacts/WP09-14/r2-20261229T002501Z/。构建与测试逐次经 heavy-guard.ps1，十项目 Release /m:2，PostgreSQL 18 隔离库，沿用短夹具，单作业、单组限 900 秒。没有变更迁移、锁次序或授权。

|阶段|结果和证据|
|---|---|
|build-red、red|构建成功。只跑两条新增用例，red/logs/p001.test.log 第 6、25 行分别复现 IQC_FAILED_OBSERVATION_REQUIRED 和 IQC_RETEST_INCOMPLETE。|
|build-green、resume|构建 0 错误、317 警告。新增用例 2/2。一次建样分别覆盖五种失败状态和五组复测。旧任务快照不变，拒绝旧任务补核、录入人自核和未核提交、冻结、签发。两条路径分别签发 60/15 和 70/5，均为唯一完整决定和两路原件。再次中断的带入槽建组另用同库已提交快照在观察内核分支推演，不写入模拟后续周期。|
|current、interrupted|原卡 4/4。R1 受影响用例初跑 3/4，三处准入用例将旧批准包的签发拒绝码误写成 IQC_CYCLE_CHANGED，见 interrupted/logs/p001.test.log 第 6–13 行。更正推进处置版本，签发携带旧标签，在 IqcInspectionOwnerV1.Disposition.cs 第 98–99 行先返回 IQC_DISPOSITION_CHANGED。冻结重新取标签，在 IqcInspectionOwnerV1.Cycles.cs 第 97 行拒绝。|
|build-fix1、gates-fix1|只修签发断言和注释，纠错重编一次，0 错误、240 警告。失败单例复验 1/1。fix.ps1 核对改动范围，green 与 fix 的 sources、assemblies 清单证明产品程序集未变，复用已成功的 9 条。|
|history、selection|各 4/4。历史失败、改测、整件作废、复测组完整性、旧版清单摘要、成员及方法不符、待测槽回归。|

verify-final.ps1 逐项核对各组 summary.json、TRX、过滤条件及源码和程序集。定稿去重 18 条全部通过，无跳过，见 cases.txt、verified-results.txt。未跑无关组、全量、前端构建或生产最小组。权限按代码静态核对，见 permission-references.txt。处置类型声明按 IqcDispositionContractV1.cs 第 29–40 行补齐。

收尾时本机 origin/main 前进到 90ab2785b683b7c90673d7309b4a880c78301821，新增 20270105100000_TransferManagedRequestV1。本轮 8 个文件与主线增量没有重叠，整卡在 Core 身份目录和 OwnerPermissionRoutes.cs 两处重叠。见 target-drift.txt。未接合新主线，采用前由主控安排接合及复核。

2026-12-29 在候选 `bba793ad8` 上接合正式调拨甲段主线 `90ab2785b`，保留双方权限路由，将本卡迁移由 `20270104110000` 顺延为 `20270105110000`，迁移内容不变，原生成器重出的 Core 身份目录仅在 `20270105100000` 后追加本卡一条，证据见 `D:/CP6-test-artifacts/WP09-14/join3-20261229T015917Z/`。

## 第三轮返工验证

从 4578df120735cafdddd91d9de8143d0366b6c187 开始。证据根为 D:/CP6-test-artifacts/WP09-14/r3-20261229T024736Z/。两次十项目 Release /m:2 构建均为 0 错误、317 警告。构建和每组测试均经 heavy-guard.ps1。未改迁移、数据库结构、锁顺序或提交边界。

### 纯内存对照

Wp0914_R3_interruption_matrix_preserves_every_failure 独立于数据库夹具。基础槽取空、PASS 未核或已核、FAIL 未核或退回或已核、FAIL 改 PASS 未核或已核、UNKNOWN 共九态。每行再交叉成员保留或整件作废、未签发或已签发、一次或两次中断。首轮已签发后若再中断，第二次按尚未签发的后继办理。

|复测状态|组合|修复前不符|取得清单且结论通过|按约定拒绝|不可达|
|---|---:|---:|---:|---:|---:|
|无组|72|2|48|0|24|
|已建未测、部分全合格、测完未裁决，各 72|216|0|96|0|120|
|子槽 FAIL 未核、已核、改 PASS，各 72|216|48|96|0|120|
|裁决后更正、开组后更正基础，各 72|144|64|64|0|80|
|追加子槽 FAIL 退回|72|16|32|0|40|
|追加裁决后重新复核|72|32|32|0|40|
|追加裁决仍有效|72|0|12|12|48|
|合计|864|162|380|12|472|

派工九种复测状态共 648 格，304 格可办理，344 格不可达。扩展后三类不可达按首个不满足的条件归类。无基础读数不能开组 88 格，基础头未核不能形成有效裁决 40 格，观察或裁决不齐不能签发 344 格。12 格拒绝均为有效裁决与保留成员相交，返回 IQC_RETEST_REUSE_UNSUPPORTED，第一次即拒绝，无法进入第二次。

对照分支从相同观察补齐缺测、复核和可合法进行的裁决。开组后基础头变化或 UNKNOWN 需更正时，旧组无法继续合法裁决，以保留历史失败为判据。后继分支重算清单、生成任务原件、补齐基础观察，核对快照和接受、拒绝两种分区。子槽曾失败的成员再开组，即使全部合格也须裁为 UNACCEPTABLE。改测组在绿态增加同一子槽连续两版失败，逐版核对复核状态和批准清单缺项拒绝。见 matrix-red、matrix-green 下的 results/matrix.trx、rows.txt、summary.txt 和逐格对照 matrix-comparison.txt。红态 162 格全部转绿，另 218 格持续通过。

### PostgreSQL 定向验证

使用 PostgreSQL 18 隔离库和原短夹具，复用绿态构建，单作业、单组限 900 秒，未增加建样用例。技术与专业证据、复用规则、作废证明沿用上文模拟范围。

|组|结果及观察|
|---|---|
|resume|2/2。T2 未核或退回的旧失败经更正和复核，T3 签发 60 件接受、15 件拒收，再作废 1 件后批准并激活 T4。另一条用例在 T2 开八组复测，含裁决后更正的保留件与作废件。T2、T3 连续两次中断并正式提交，T4 保留原失败引用，签发 68 件接受、6 件拒收。基础 PASS 加子槽 FAIL 的 [0,1) 及基础 FAIL 加子槽 FAIL 的 [96,97) 均拒收。两条均核唯一决定、双路原件和旧快照。|
|interrupted|2/2。作废先成和采样前中断，沿用最近真实决定，空槽仍需采集。|
|history|4/4。首检旧失败未核仍按 FAIL 沿用，当前头未核、空复核号及失败测量引用错 Owner、空编号、错版本、错摘要仍拒绝。另核两版失败、更正、整件作废和原分区。|
|ruling|1/1。有效裁决和半件残留按限制拒绝，整件作废无需重裁，错归属仍拒绝。提示改为联系质量负责人，撤权与不存在响应同体。|

定稿连同内存用例去重 10 条通过，0 失败、0 跳过。见各组 results、summary.json、cases.txt、verified-results.txt 和 green-sources.txt、green-assemblies.txt。未重跑成功组，未跑全量、前端构建、真实下达长链或生产最小组验证。未触发 Actions。
