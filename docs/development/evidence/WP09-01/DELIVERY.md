# WP09-01 质量计划、策略与豁免依据

## 验收边界

Main 的 DEV-2 席位从 `e702d852290274c74e0d264b048624e8ab6db407` 领取。12 项直接前置与拆分依赖合计 64 项均已 DONE，12 份直接交付的远端采用提交均是此基线的祖先。本卡与 DEV-1 的 WP05-30 互斥资源交集为空。

WP09-11 的完整独立规格是计划和逐要求豁免的输入。质量 Owner 保存 Plan、Ground 和 Policy 各版本、固定的送审包、独立批准和原操作结果。Catalog 在决定点判定适用规则。实际来源若引用冻结工程或受限用途，须取准确原件。基础规格可在冻结前编制。

正验覆盖技术 NA 物料的不可豁免检查和互斥后继原子替换。反验覆盖 NO_RULE、CONFLICT、hint、累计免检额度、跨租户、撤权、已提交结果披露及 UNKNOWN 原键恢复。原件目录有 116 条原 AC 和 97 个必需连续步骤，原表载于归档 Markdown。逐行编号、正文及 97 份步骤原 JSON 见 [来源复核](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/originals.json>)。

## 实现前不变量

| 决定点 | 必须保持的业务事实 |
| --- | --- |
| 准备与批准 | 草稿可保缺项，送审固定原版、来源与输入，批准者与作者分离。计划冻结、Ground 独立批准、策略启用分开记账。 |
| 要求与抽样 | 完整读取 WP09-11。技术 NA 只由有权 MASTER 或 ENG 原件证明。全检、计数表、测点保留专业标准原义。NONE 逐项核不适用，EXEMPT 逐项核豁免。累计额度返回 UNSUPPORTED_BUDGET。 |
| 当前目录 | 以租户、环境的共同决定锁串行控制。一条都不匹配为 NO_RULE，多条为 CONFLICT。后继停旧、启新和目录推进同一提交，保存全部历史。 |
| 旧写者与消费者 | 未登记对象按原入口处理。登记范围采用当前权威来源、原输入及当前规则。参加者随真实消费者事务提交，失败回滚。质量策略不签发库存放行或专业实测结果。 |
| 身份、披露与恢复 | 对准确对象按当前菜单、动作、字段及范围检查。原操作按原主体、环境、键和正文恢复，历史与当前状态分别读取。确认回滚的重试保持原意图，未知提交先查原键。 |

直接下游为 WP09-02（源映射、任务族及最终门）、WP14-04（采购联验）、WP14-05（制造联验）、WP14-08（跨域恢复）和 WP14-09（旧写者切换演练）。[前置与依赖边原件](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/preflight.json>)

## 实现、接口与写者

运行账号通过现有 MES 质检菜单进入。新增动作是 policy-draft、plan-approve、ground-approve、policy-approve、policy-control，由当下读写范围决定可执行性。原命令、审计和版本在同一 PostgreSQL 事务写入。数据库为证据模式和可信租户、环境分别保存目录与原件。普通查询重新核对当前可见范围和原来源字段。正式改变资格时在同一事务检查独立规格及其当前头、受控文档、总体单位和被引用的冻结或用途源。

| 调用方与入口 | 必传事实、输出与恢复 |
| --- | --- |
| 页面、QAP 命令 · [QualityInspectionController.Policy.cs:83](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L83) | POST /api/mes/inspections/policy/commands。operationId、objectId、version、kind、action、expected(draft/control/catalog)、reason；建稿及修订携 input，后继携 previous，签批携对应 reviewPacketId。原回执含 operationId、action、reference、state 和三个控制值。原键 GET policy/versions/{id}/{version}/operations/{operationId}。 |
| 目录与版本 · [QualityPolicyOwnerV1.cs:112](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L112) · [QualityPolicyOwnerV1.Sources.cs:14](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Sources.cs#L14) | GET policy/context、options、catalog 和 versions。options 固定独立规格 owner/id/version/digest；目录按原规格分页。输入的技术分支为准确 Frozen 或有权 NA；独立的 QualityRequirements、site、stage、sourceKind、purpose、总体单位和允许区间须一致。 |
| 参与来源 · [QualityPolicyOwnerV1.Inspection.cs:83](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L83) · [QualityPolicyContractV1.cs:92](../../../../CP6.Core/Services/Mes/QualityPolicyContractV1.cs#L92) | 下游在原 PostgreSQL 事务传 CP6Context、OperationsAccessV1、准确 source 与 expectedControl。登记读者返回 tenant/environment/mode、准确控制、来源发生时刻、完整总体及必要用途。最终重核源和目录。唯一规则返回准确 Plan 或 Ground，零匹配、多匹配、不可完整披露分别为 NO_RULE、CONFLICT、INCOMPLETE_RULE_SET，均无授予引用。 |
| 真实 MES 质检 · [QualityInspectionService.Policy.cs:10](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L10) · [QualityPolicyOwnerV1.Inspection.cs:274](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L274) | GET policy/preview 指定 workOrder；POST policy/entries 带 operationId、expectedSource、expectedCatalog、policy 原引用及原质检 DTO。创建／订正在同一事务保留原质检单、待检状态、采用明细和原回执。GET policy/entries/operations/{operation}?workOrder=... 在当前质检、工单和策略范围内恢复。 |
| 原命令及错误 · [QualityPolicyOwnerV1.cs:148](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L148) · [qualityPolicyRecovery.ts:55](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L55) | 同键异体为 409 SAME_KEY_DIFFERENT_PAYLOAD；过时 expected 为 409 EXPECTED_MISMATCH。无当前读权与不存在为相同 404；确认 40001 回滚并耗尽整笔重试为 TECHNICAL_RETRY，可原键同体续试。OPERATIONS_OUTCOME_UNKNOWN 或未观察到原件，保留同一键并先读原操作。 |
| 外部技术 NA · [QualityPolicyContractV1.cs:77](../../../../CP6.Core/Services/Mes/QualityPolicyContractV1.cs#L77) · [QualityPolicyOwnerV1.Sources.cs:145](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Sources.cs#L145) | MASTER／ENG 的已登记读取者必须在外层事务返回签发方、原始固定引用、当前控制头、授权范围、有效期及底层原件。当前未登记有效签发方时，选项不披露该证据，正式资格不能取得。测试的 MASTER 与 QUALITY 专业条款发布数据均为 SIMULATED。 |

| 旧 writer | 精确登记边界与结果 |
| --- | --- |
| POST /api/mes/inspections · [QualityInspectionService.Owner.cs:36](../../../../CP6.Core/Services/Mes/QualityInspectionService.Owner.cs#L36) | 受信租户／环境／工单已登记时要求原键命令；其他工单保留原创建、原质检 DTO 和 QC 联动。 |
| PUT /api/mes/inspections/{no} · [QualityInspectionService.Owner.cs:57](../../../../CP6.Core/Services/Mes/QualityInspectionService.Owner.cs#L57) | 按原质检单、旧工单及请求新工单查登记，防止搬移逃出；实际登记的确定测量由检验任务 Owner 签发。未登记走原订正。无环境的历史程序只要命中已登记实体就交还受控入口。 |

源登记不由普通 QAP 请求签发。采购、制造、任务族及 Stock 的原写者由下表的 Owner 持有。MES 单据采用保留待检状态，采用回执中保存完整批准计划／依据、成员指令与控制版本。真实工作单和单据由原 MES 服务持久化，测试中的外部签发、来源总体和专业依据明确标记为模拟。

## 剩余出口

| task-definitions.json 中以本卡为直接前置的卡 | 本卡交接与对方未完成出口 |
| --- | --- |
| WP09-02 · PLANNED | 采用 source/expectedControl、准确规则原版及整事务参与者；接原源身份、Alias/EffectMap、TaskFamily 和 F01–F04，核 36/40 锁序及 Stock 物理原业务键。本卡 MES 采用不能结清库存、任务或专业测量。 |
| WP14-04 · PLANNED | 由采购在真实 GR 合同验证同一来源的估价、总体、待检/豁免、收货和 Stock 回执。沿 WP09-02 的最终门完成采购串联。 |
| WP14-05 · PLANNED | 接制造工序／输出、真实 Frozen 与 REL 用途，核 Output 更正、TRIAL、坐标及采用原件。发布目标四轴的基础能力无适合本卡的直接提供者，详见逐 AC 建议。 |
| WP14-08 · PLANNED | 跨 Owner 未知、撤权、晚到、重复与恢复；按原键查询，保留历史并重新核现行权限与专业义务。 |
| WP14-09 · PLANNED | 旧 writer 全量盘点、基线重放、受控切换／epoch 演练；现场切换与真实库迁移另案授权。 |

前置硬事实另行记录。WP05-02 的修订／配置对应及 WP05-11 的 PURCHASED_FINISHED 组成项不适用都没有签发整项技术 NA。检索基线四个产品项目的技术 NA 类型、Schema 及绑定字段为零命中，随后逐项检查了原映射、专业组成约束、冻结及独立规格。归档第 14.5 节明订该事实属于 MASTER／ENG。当前未核到可对整项原件签发并查询当前头的上游合同，建议总控登记 Main MASTER／ENG 补充卡或指出已采用合同。此项只影响真实签发链，模拟正例保留其原证据性质。[authority-audit.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/authority-audit.json>)

[逐条原 AC 及连续步骤](AC-MAPPING.md) 对 116 条 AC 和 97 条原步骤逐行列原号、原件行、实际覆盖及责任。R1 的 OPS-IF-013／014／016／045 使用设计夹具作核对，包括后继计划、独立批准和准确总体。COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION 的 GR 逐叶范围与最终物理采用交 WP09-02／WP14-04。设计夹具没有计为本次运行结果。原任务定义及状态台账保持基线。

## 交付前自查

| 项 | 代码证据 | 实际用例或探针 |
| --- | --- | --- |
| A1 | [QualityInspectionController.Policy.cs:12](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L12)、[QualityPolicyOwnerV1.cs:78](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L78) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L221)；[QualityPolicy_draft_prepares_without_plan_and_old_packet_cannot_approve_successive_content](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L117)（异租户）。 |
| A2 | [QualityPolicyOwnerV1.cs:148](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L148)、[QualityPolicyOwnerV1.Inspection.cs:274](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L274) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L221)；同主体有权时查询原键，零范围先经过普通对象门。普通／原键两侧的回环耗时另存 [recheck-http-hidden.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-http-hidden.json>)，单次观察不作恒时保证。 |
| A3 | [QualityPolicyOwnerV1.cs:63](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L63)、[QualityInspectionController.Policy.cs:71](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L71) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L221)；菜单动作、源动作及规格字段均重核。 |
| A4 | [QualityInspectionController.Policy.cs:59](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L59)、[MesPermissionSeed.cs:76](../../../../CP6.WebApi/Seed/MesPermissionSeed.cs#L76)。 | [EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption](../../../../CP6.Tests/ErpPermissionAttributeTests.cs#L136)；ERP 19 条端点明细及 MES 逐项对照见执行记录。没有增加反射豁免。 |
| B1 | [QualityPolicyOwnerV1.Inspection.cs:13](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L13)、[QualityInspectionService.Owner.cs:36](../../../../CP6.Core/Services/Mes/QualityInspectionService.Owner.cs#L36) | [QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L189)；跨模式登记及未登记旧创建／订正。 |
| B2 | [QualityInspectionController.cs:51](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.cs#L51) | [QualityInspection_legacy_HTTP_replays_identical_open_body_and_invalid_type](../../../../CP6.Tests/Erp/QualityInspectionLegacyContractPostgreSqlTests.cs#L13)；两树重放同一 JSON，修正树按相同序号初值核对完整有效正文，400 原件保留 traceId。 |
| B3 | [QualityInspectionService.Owner.cs:57](../../../../CP6.Core/Services/Mes/QualityInspectionService.Owner.cs#L57)、[QualityInspectionService.Policy.cs:10](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L10) | [QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L189)；登记范围和两个旧入口见写者表。 |
| C1 | [QualityPolicyContractV1.cs:10](../../../../CP6.Core/Services/Mes/QualityPolicyContractV1.cs#L10)、[qualityPolicyRecovery.ts:8](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L8) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L221)；前端完整原引用按值核对。 |
| C2 | [QualityInspectionController.Policy.cs:71](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L71)、[QualityPolicyRules.cs:122](../../../../CP6.Core/Services/Mes/QualityPolicyRules.cs#L122) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L221)；ASP.NET Guid 及原 PLM、UOM 引用验证器。 |
| C3 | [qualityPolicyRecovery.ts:15](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L15)、[QualityPolicyBoundariesPostgreSqlTests.cs:231](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L231) | [成功支持大写 UUID](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L84)。 |
| D1 | [20261202162000_QualityPolicyLifecycleV1.cs:107](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L107)、[20261202162000_QualityPolicyLifecycleV1.cs:103](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L103) | [QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L12)；直接 ACL grantee。 |
| D2 | [20261202162000_QualityPolicyLifecycleV1.cs:131](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L131)、[20261202162000_QualityPolicyLifecycleV1.cs:135](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L135) | [QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L12)；版本读者、回执组和签发写权分别断言。 |
| D3 | [20261202162000_QualityPolicyLifecycleV1.cs:91](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L91)、[QualityPolicyMigrationPostgreSqlTests.cs:79](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L79) | [QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L12)；PUBLIC、纯成员直接授权为零。 |
| D4 | [20261202162000_QualityPolicyLifecycleV1.cs:153](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L153)、[QualityPolicyMigrationPostgreSqlTests.cs:32](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L32) | [QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L12)；前后原件逐行摘要见迁移 JSON。 |
| E1 | [qualityPolicyRecovery.ts:19](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L19)、[qualityPolicyRecovery.ts:30](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L30) | [换身份会清除原正文](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L72)。 |
| E2 | [qualityPolicyRecovery.ts:50](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L50)、[qualityPolicyRecovery.ts:88](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L88) | [确认回滚仍能原键同体重试](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L57)；未知先查。 |
| E3 | [qualityPolicyRecovery.ts:22](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L22)、[qualityPolicyRecovery.ts:68](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L68) | [拒收旧工单的迟到成功](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L129)、[原键查询已确认时，原提交迟到的回滚错误不会重建恢复记录](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L109)；另测错对象和原键匹配。 |
| E4 | [qualityPolicyRecovery.ts:42](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L42)、[QualityPolicyPanel.vue:147](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L147) | [实际新建、关闭、选中旧版和后继按钮](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L57)、[编制后继时保留多项准确绑定](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L94)；仅改名称沿用准确冻结、许可与全部绑定。替换入口含新建、选择版本、后继、关闭、改字段、选规格、切工单、身份变化、恢复与卸载。 |
| E5 | [QualityPolicyPanel.vue:123](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L123)、[qualityPolicyRecovery.ts:89](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L89) | [确认回滚仍能原键同体重试](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L57)；确认回滚显示业务原因，提交未知只给原键查询。 |
| F1 | [QualityPolicyOwnerV1.Inspection.cs:83](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L83)、[QualityInspectionService.Policy.cs:51](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L51) | [QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L189)；已写原 MES 行后采用失败也整笔回滚。 |
| F2 | [QualityPolicyOwnerV1.cs:60](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L60)、[QualityPolicyOwnerV1.Inspection.cs:274](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L274) | [QualityPolicy_second_binding_rolls_back_and_confirmed_40001_retries_whole_command](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L196)；[QualityPolicy_technical_NA_requires_original_label_successor_replaces_active_and_recovery_reads_original](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L147) 注入 COMMIT 回包丢失。 |
| F3 | [QualityPolicyOwnerV1.Sources.cs:206](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Sources.cs#L206)、[QualityPolicyBoundariesPostgreSqlTests.cs:204](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L204) | [QualityPolicy_second_binding_rolls_back_and_confirmed_40001_retries_whole_command](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L196)；第二区间/绑定失败，版本、原命令及评审包无残留。 |
| G1 | [task-definitions.json:16098](../../../../docs/development/task-definitions.json#L16098)、[roadmap.json:223283](../../../../docs/development/roadmap.json#L223283) 和[原验收清单](AC-MAPPING.md)。 | [preflight.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/preflight.json>)；逐条核对五项反向直接依赖及其状态。 |
| G2 | [QualityPolicyContractV1.cs:92](../../../../CP6.Core/Services/Mes/QualityPolicyContractV1.cs#L92)、[QualityInspectionService.Policy.cs:10](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L10) | [QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L189)；原 MES 单号、持久采用、原键恢复与登记旧路。 |
