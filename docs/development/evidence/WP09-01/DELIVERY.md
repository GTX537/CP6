# WP09-01 质量计划、策略与豁免依据

**交付状态为 READY-FOR-REVIEW。** AC-QAP-028、AC-QAP-105 维持部分覆盖，剩余出口暂挂 WP09-02、WP14-04。MASTER／ENG 整项技术 NA 签发及当前头补充卡立卡后改挂。[总控裁决](<D:/CP6-test-artifacts/WP09-01/WP09-01-BLOCKED-RULING-20261202.md>)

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
| 页面、QAP 命令 · [QualityInspectionController.Policy.cs:83](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L83) | POST /api/mes/inspections/policy/commands。operationId、objectId、version、kind、action、expected(draft/control/catalog)、reason。建稿及修订携 input，后继携 previous，签批携对应 reviewPacketId。原回执含 operationId、action、reference、state 和三个控制值。原键 GET policy/versions/{id}/{version}/operations/{operationId}。 |
| 目录与版本 · [QualityPolicyOwnerV1.cs:112](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L112) · [QualityPolicyOwnerV1.Sources.cs:14](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Sources.cs#L14) | GET policy/context、options、catalog 和 versions。options 固定独立规格 owner/id/version/digest。目录按原规格分页。输入的技术分支为准确 Frozen 或有权 NA。独立的 QualityRequirements、site、stage、sourceKind、purpose、总体单位和允许区间须一致。 |
| 参与来源 · [QualityPolicyOwnerV1.Inspection.cs:84](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L84) · [QualityPolicyContractV1.cs:92](../../../../CP6.Core/Services/Mes/QualityPolicyContractV1.cs#L92) | 下游在原 PostgreSQL 事务传 CP6Context、OperationsAccessV1、准确 source 与 expectedControl。登记读者返回 tenant/environment/mode、准确控制、来源发生时刻、完整总体及必要用途。最终重核源和目录。唯一规则返回准确 Plan 或 Ground，零匹配、多匹配、不可完整披露分别为 NO_RULE、CONFLICT、INCOMPLETE_RULE_SET，均无授予引用。 |
| 真实 MES 质检 · [QualityInspectionService.Policy.cs:10](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L10) · [QualityPolicyOwnerV1.Inspection.cs:275](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L275) | GET policy/preview 指定 workOrder。POST policy/entries 带 operationId、expectedSource、expectedCatalog、policy 原引用及原质检 DTO。创建／订正在同一事务保留原质检单、待检状态、采用明细和原回执。GET policy/entries/operations/{operation}?workOrder=... 在当前质检、工单和策略范围内恢复。 |
| 原命令及错误 · [QualityPolicyOwnerV1.cs:148](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L148) · [qualityPolicyRecovery.ts:55](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L55) | 同键异体为 409 SAME_KEY_DIFFERENT_PAYLOAD。过时 expected 为 409 EXPECTED_MISMATCH。无当前读权与不存在为相同 404。确认 40001 回滚并耗尽整笔重试为 TECHNICAL_RETRY，可原键同体续试。OPERATIONS_OUTCOME_UNKNOWN 或未观察到原件，保留同一键并先读原操作。 |
| 外部技术 NA · [QualityPolicyContractV1.cs:77](../../../../CP6.Core/Services/Mes/QualityPolicyContractV1.cs#L77) · [QualityPolicyOwnerV1.Sources.cs:145](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Sources.cs#L145) | MASTER／ENG 的已登记读取者必须在外层事务返回签发方、原始固定引用、当前控制头、授权范围、有效期及底层原件。当前未登记有效签发方时，选项不披露该证据，正式资格不能取得。测试的 MASTER 与 QUALITY 专业条款发布数据均为 SIMULATED。 |

| 旧 writer | 精确登记边界与结果 |
| --- | --- |
| POST /api/mes/inspections · [QualityInspectionService.Owner.cs:36](../../../../CP6.Core/Services/Mes/QualityInspectionService.Owner.cs#L36) | 受信租户／环境／工单已登记时要求原键命令。其他工单保留原创建、原质检 DTO 和 QC 联动。 |
| PUT /api/mes/inspections/{no} · [QualityInspectionService.Owner.cs:57](../../../../CP6.Core/Services/Mes/QualityInspectionService.Owner.cs#L57) | 按原质检单、旧工单及请求新工单查登记，防止搬移逃出。实际登记的确定测量由检验任务 Owner 签发。未登记走原订正。无环境的历史程序只要命中已登记实体就交还受控入口。 |

源登记不由普通 QAP 请求签发。采购、制造、任务族及 Stock 的原写者由下表的 Owner 持有。MES 单据采用保留待检状态，采用回执中保存完整批准计划／依据、成员指令与控制版本。真实工作单和单据由原 MES 服务持久化，测试中的外部签发、来源总体和专业依据明确标记为模拟。

## 剩余出口

| task-definitions.json 中以本卡为直接前置的卡 | 本卡交接与对方未完成出口 |
| --- | --- |
| WP09-02 · PLANNED | 采用 source/expectedControl、准确规则原版及整事务参与者。接原源身份、Alias/EffectMap、TaskFamily 和 F01–F04，核 36/40 锁序及 Stock 物理原业务键。本卡 MES 采用不能结清库存、任务或专业测量。 |
| WP14-04 · PLANNED | 由采购在真实 GR 合同验证同一来源的估价、总体、待检/豁免、收货和 Stock 回执。沿 WP09-02 的最终门完成采购串联。 |
| WP14-05 · PLANNED | 接制造工序／输出、真实 Frozen 与 REL 用途，核 Output 更正、TRIAL、坐标及采用原件。发布目标四轴的基础能力无适合本卡的直接提供者，详见逐 AC 建议。 |
| WP14-08 · PLANNED | 跨 Owner 未知、撤权、晚到、重复与恢复。按原键查询，保留历史并重新核现行权限与专业义务。 |
| WP14-09 · PLANNED | 旧 writer 全量盘点、基线重放、受控切换／epoch 演练。现场切换与真实库迁移另案授权。 |

技术 NA 提供者合同的基线核查如下。WP05-02 的修订／配置对应及 WP05-11 的 PURCHASED_FINISHED 组成项不适用都没有签发整项技术 NA。检索基线四个产品项目的技术 NA 类型、Schema 及绑定字段为零命中，随后逐项检查了原映射、专业组成约束、冻结及独立规格。归档第 14.5 节明订该事实属于 MASTER／ENG。当前未核到可对整项原件签发并查询当前头的上游合同，总控已将此合同归入补充卡待办。此项只影响真实签发链，模拟正例保留其原证据性质。[authority-audit.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/authority-audit.json>)

[逐条原 AC 及连续步骤](AC-MAPPING.md) 对 116 条 AC 和 97 条原步骤逐行列原号、原件行、实际覆盖及责任。R1 的 OPS-IF-013／014／016／045 使用设计夹具作核对，包括后继计划、独立批准和准确总体。COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION 的 GR 逐叶范围与最终物理采用交 WP09-02／WP14-04。设计夹具没有计为本次运行结果。原任务定义及状态台账保持基线。

## 交付前自查

| 项 | 代码证据 | 实际用例或探针 |
| --- | --- | --- |
| A1 | [QualityInspectionController.Policy.cs:12](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L12)、[QualityPolicyOwnerV1.cs:78](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L78) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L399)。[QualityPolicy_draft_prepares_without_plan_and_old_packet_cannot_approve_successive_content](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L117)（异租户）。 |
| A2 | [QualityPolicyOwnerV1.cs:148](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L148)、[QualityPolicyOwnerV1.Inspection.cs:275](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L275) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L399)。同主体有权时查询原键，零范围先经过普通对象门。普通／原键两侧的回环耗时另存 [recheck-http-hidden.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-http-hidden.json>)，单次观察不作恒时保证。 [QualityPolicy_inspection_original_checks_frozen_plan_scope_and_recovers_exact_HTTP_receipt_after_restore](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L222) 验证质检原键在计划范围收窄后与缺失键同体，恢复范围后返回原回执。[wp09-01-r1-inspection-receipt.json](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/wp09-01-r1-inspection-receipt.json>) |
| A3 | [QualityPolicyOwnerV1.cs:63](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L63)、[QualityInspectionController.Policy.cs:71](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L71) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L399)。菜单动作、源动作及规格字段均重核。 |
| A4 | [QualityInspectionController.Policy.cs:59](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L59)、[MesPermissionSeed.cs:76](../../../../CP6.WebApi/Seed/MesPermissionSeed.cs#L76)。 | [EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption](../../../../CP6.Tests/ErpPermissionAttributeTests.cs#L136)。ERP 19 条端点明细及 MES 逐项对照见执行记录。没有增加反射豁免。 |
| B1 | [QualityPolicyOwnerV1.Inspection.cs:14](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L14)、[QualityInspectionService.Owner.cs:36](../../../../CP6.Core/Services/Mes/QualityInspectionService.Owner.cs#L36) | [QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L189)。跨模式登记及未登记旧创建／订正。 |
| B2 | [QualityInspectionController.cs:51](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.cs#L51) | [QualityInspection_legacy_HTTP_replays_identical_open_body_and_invalid_type](../../../../CP6.Tests/Erp/QualityInspectionLegacyContractPostgreSqlTests.cs#L13)。两树重放同一 JSON，修正树按相同序号初值核对完整有效正文，400 原件保留 traceId。 |
| B3 | [QualityInspectionService.Owner.cs:57](../../../../CP6.Core/Services/Mes/QualityInspectionService.Owner.cs#L57)、[QualityInspectionService.Policy.cs:10](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L10) | [QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L189)。登记范围和两个旧入口见写者表。 |
| C1 | [QualityPolicyContractV1.cs:10](../../../../CP6.Core/Services/Mes/QualityPolicyContractV1.cs#L10)、[qualityPolicyRecovery.ts:8](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L8) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L399)。前端完整原引用按值核对。 |
| C2 | [QualityInspectionController.Policy.cs:71](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L71)、[QualityPolicyRules.cs:122](../../../../CP6.Core/Services/Mes/QualityPolicyRules.cs#L122) | [QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L399)。ASP.NET Guid 及原 PLM、UOM 引用验证器。 |
| C3 | [qualityPolicyRecovery.ts:15](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L15)、[QualityPolicyBoundariesPostgreSqlTests.cs:409](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L409) | [成功支持大写 UUID](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L84)。 |
| D1 | [20261202162000_QualityPolicyLifecycleV1.cs:107](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L107)、[20261202162000_QualityPolicyLifecycleV1.cs:103](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L103) | [QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L12)。直接 ACL grantee。 |
| D2 | [20261202162000_QualityPolicyLifecycleV1.cs:131](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L131)、[20261202162000_QualityPolicyLifecycleV1.cs:135](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L135) | [QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L12)。版本读者、回执组和签发写权分别断言。 |
| D3 | [20261202162000_QualityPolicyLifecycleV1.cs:91](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L91)、[QualityPolicyMigrationPostgreSqlTests.cs:79](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L79) | [QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L12)。PUBLIC、纯成员直接授权为零。 |
| D4 | [20261202162000_QualityPolicyLifecycleV1.cs:153](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202162000_QualityPolicyLifecycleV1.cs#L153)、[QualityPolicyMigrationPostgreSqlTests.cs:32](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L32) | [QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L12)。前后原件逐行摘要见迁移 JSON。 |
| E1 | [qualityPolicyRecovery.ts:19](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L19)、[qualityPolicyRecovery.ts:30](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L30) | [换身份会清除原正文](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L72)。 |
| E2 | [qualityPolicyRecovery.ts:50](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L50)、[qualityPolicyRecovery.ts:88](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L88) | [确认回滚仍能原键同体重试](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L57)。未知先查。 |
| E3 | [qualityPolicyRecovery.ts:49](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L49)、[qualityPolicyRecovery.ts:60](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L60)、[qualityPolicyRecovery.ts:68](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L68) | [拒收旧工单的迟到成功](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L156)、[原键查询已确认时，原提交迟到的回滚错误不会重建恢复记录](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L109)。另测错对象和原键匹配。 [qualityPolicyRecovery.ts:93](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L93) 重新读取当前身份的待恢复记录。[刷新质量目录后，迟到的确定回执清除原键及查询按钮](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L129) 验证迟到成功清除旧按钮。 |
| E4 | [qualityPolicyRecovery.ts:42](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L42)、[QualityPolicyPanel.vue:147](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L147) | [实际新建、关闭、选中旧版和后继按钮](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L57)、[编制后继时保留多项准确绑定](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L94)。仅改名称沿用准确冻结、许可与全部绑定。替换入口含新建、选择版本、后继、关闭、改字段、选规格、切工单、身份变化、恢复、卸载和刷新质量目录。[QualityPolicyPanel.vue:165](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L165) 调用清稿入口。[刷新质量目录后，迟到的确定回执清除原键及查询按钮](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L129)。 |
| E5 | [QualityPolicyPanel.vue:123](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L123)、[qualityPolicyRecovery.ts:89](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L89) | [确认回滚仍能原键同体重试](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L57)。确认回滚显示业务原因，提交未知只给原键查询。 |
| F1 | [QualityPolicyOwnerV1.Inspection.cs:84](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L84)、[QualityInspectionService.Policy.cs:51](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L51) | [QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L189)。已写原 MES 行后采用失败也整笔回滚。 |
| F2 | [QualityPolicyOwnerV1.cs:60](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L60)、[QualityPolicyOwnerV1.Inspection.cs:275](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L275) | [QualityPolicy_second_binding_rolls_back_and_confirmed_40001_retries_whole_command](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L196)。[QualityPolicy_technical_NA_requires_original_label_successor_replaces_active_and_recovery_reads_original](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L147) 注入 COMMIT 回包丢失。 |
| F3 | [QualityPolicyOwnerV1.Sources.cs:206](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Sources.cs#L206)、[QualityPolicyBoundariesPostgreSqlTests.cs:204](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L204) | [QualityPolicy_second_binding_rolls_back_and_confirmed_40001_retries_whole_command](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L196)。第二区间/绑定失败，版本、原命令及评审包无残留。 |
| G1 | [task-definitions.json:16098](../../../../docs/development/task-definitions.json#L16098)、[roadmap.json:223283](../../../../docs/development/roadmap.json#L223283) 和[原验收清单](AC-MAPPING.md)。 | [preflight.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/preflight.json>)。逐条核对五项反向直接依赖及其状态。 |
| G2 | [QualityPolicyContractV1.cs:92](../../../../CP6.Core/Services/Mes/QualityPolicyContractV1.cs#L92)、[QualityInspectionService.Policy.cs:10](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L10) | [QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key](../../../../CP6.Tests/Erp/QualityPolicyPostgreSqlTests.cs#L189)。原 MES 单号、持久采用、原键恢复与登记旧路。 |

## 本地执行记录

开工于 2026-12-02 16:01:24 UTC。本轮源码快照逐 blob 核实，运行于 .NET SDK 10.0.404 Release、PostgreSQL 18 回环独立实例和 Node 20.19.0。restore 与 test 共用各自的 C 盘 artifacts-path，包含根 Directory.Build.props 与链接的客户端版本源文件。.NET 和前端依次运行。前端依赖使用相同 package-lock.json。新增业务链在原生 PostgreSQL 中运行。沿用的部分 MES／库存单测使用原 InMemory 夹具。所有业务数据和外部签发样本均为 SIMULATED。前端编译缓存和产物均在 C 盘本轮依赖副本内或输出目录。

| 执行轮次 | 提交、Git 树 | 用例结果 | 原件 SHA-256 |
| --- | --- | --- | --- |
| 受影响后端全量，一次 | `d65cd252c023775c0bdd7624cb188b2a5c651b9c`／`fca56bf94308e48cca1da771a4d56c575d86a398` | 172 条，151 通过，21 失败，0 其他 | [final-backend.trx](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/final-backend.trx>) · `09b9459f79943249da36cbd91e414d49dd5c1e8bf14d0700250e65527aff0771` |
| 主线逐项对照，一次 | `e702d852290274c74e0d264b048624e8ab6db407`／`6fbcf5bda4e59806b99538f47c43f56161679790` | 31 条，27 通过，4 失败，0 其他 | [baseline-backend.trx](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/baseline-backend.trx>) · `40a3693933c0944158f5cc7f46e7403536e9a040730c3d33aa6dd7fb1bacd663` |
| 修正后受影响复验 | `c43623cbd319d57c70eccc1af6493dd136ef481d`／`4167b812d89f79a43ac8d6c533a29f4de6e85319` | 74 条，70 通过，4 失败，0 其他 | [recheck-backend.trx](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-backend.trx>) · `fde3aa049a232208b3932b036acd7c0c46b899c7975462df127ddf837d0e6a5d` |

候选、主线、修正树分别核实 7254、7235、7259 份跟踪源码。主线额外复制了与全量候选逐字节一致的旧 HTTP 合同探针，SHA-256 为 `9a62dfa7129df1a4d396bbbb44b33c254187f576e47acf37b95eee29d5720600`。修正后探针在独立数据库保留原请求及断言，另连续重放两次以对齐共享质检流水号的初值。首份归档漏了项目引用的客户端源文件，仅还原／编译阶段退出。补齐后从上述固定树运行。[snapshot-build-before-linked-client.log](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/snapshot-build-before-linked-client.log>) [final-src.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/final-src.json>) [baseline-src.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/baseline-src.json>) [recheck-src.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-src.json>)

独立 REL 探针使用全量候选的产品代码及记录的两份测试夹具，1 条，1 通过，0 失败，0 其他。真实 TRIAL 签署、计划送审、暂停后拒绝以及原键回读均走 PostgreSQL。该探针的冻结来源清单含本产品一件质量原件。[rel-probe-inputs.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/rel-probe-inputs.json>) [rel-freeze-products.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/rel-freeze-products.json>) [rel-probe.trx](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/rel-probe.trx>) · `fb91c22b953cf6b21185591e74a3d45a2ca84418fa0f237e9fd6132b158dc69f`。

### 原卡正反验收

116 条原 AC 中，20 条本卡断言已验、46 条部分覆盖，50 条原跨域场景未运行。97 条连续步骤逐条列于附件。技术 NA 的正例使用显式模拟签发方。

| 原要求和逐 AC 表用语 | 实际用例与结果 |
| --- | --- |
| 空目录、候选与目录版本 | `QualityPolicy_empty_catalog_has_no_authored_policy_or_adoption`，1 条，1 通过，0 失败，0 其他。 |
| 版本、技术 NA 的必检要求、互斥后继同提交、提交回包丢失后的原件 | `QualityPolicy_technical_NA_requires_original_label_successor_replaces_active_and_recovery_reads_original`，1 条，1 通过，0 失败，0 其他。 |
| 独立评审、缺计划可编制、退回后旧包不得审批、跨租户拒绝 | `QualityPolicy_draft_prepares_without_plan_and_old_packet_cannot_approve_successive_content`，1 条，1 通过，0 失败，0 其他。 |
| 依据、NONE／EXEMPT 独立批准、撤权、原件读取与旧 expected | `QualityPolicy_ground_creation_replay_independent_approval_stale_expectation_and_revocation`，2 条，2 通过，0 失败，0 其他。 |
| 实际签署的 TRIAL 用途许可进入计划送审，暂停后阻止新资格，独立质量不消费预留 | `QualityPolicy_signed_REL_permit_qualifies_exact_trial_and_suspension_blocks_new_review`，1 条，1 通过，0 失败，0 其他。 |
| 竞争、同时启用、签发方控制改变阻止新效果 | `QualityPolicy_competing_activations_leave_one_active_and_revoked_NA_blocks_new_effect`，1 条，1 通过，0 失败，0 其他。 |
| 冻结、专业依据、工程成员和独立要求 | `QualityPolicy_Frozen_origin_pins_actual_engineering_member_and_independent_quality_document`，1 条，1 通过，0 失败，0 其他。 |
| 规则、NO_RULE／CONFLICT、hint 不选赢家、跨模式旧写者、真实待检、外层回滚、范围和实际原键 | `QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key`，1 条，1 通过，0 失败，0 其他。 |
| 恢复、当前披露、读权、字段和作用域，HTTP 正反字节 | `QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes`，1 条，1 通过，0 失败，0 其他。 |
| 多绑定第二项失败及 40001 整笔重试 | `QualityPolicy_second_binding_rolls_back_and_confirmed_40001_retries_whole_command`，1 条，1 通过，0 失败，0 其他。 |
| 逐项不可豁免、累计预算拒绝、不建余额 | `Ground_proves_each_requirement_and_rejects_consumptive_basis`，1 条，1 通过，0 失败，0 其他。 |
| 抽样、测点、完整物理成员、空洞区间与不可伪造结果 | `Sampling_recomputes_exact_original_members_across_holes_and_never_infers_a_result`，1 条，1 通过，0 失败，0 其他。 |
| 计数表完整批准档、原 Ac/Re | `Count_table_requires_complete_approved_bands_and_preserves_acceptance_numbers`，1 条，1 通过，0 失败，0 其他。 |
| 旧未登记 HTTP 允许附加字段、无效类型原样拒绝 | `QualityInspection_legacy_HTTP_replays_identical_open_body_and_invalid_type`，1 条，1 通过，0 失败，0 其他。 |
| 只前滚、旧行逐份摘要与直接角色授权 | `QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders`，1 条，1 通过，0 失败，0 其他。 |

旧入口使用相同原始请求。全量候选在共享库取得尾号 0001，主线取得 0003。修正树在独立库连续三次重放原请求，初值相同的 200 正文与两份原件分别逐字节相等，SHA-256 为 `f9f0bf048104e28f22ef231d3770da2deb7a482e517eda9c30f88499fcae73cc` 和 `c402e4cf4b710c3d7f87216668018cda24343b57161b4e7d3ed24aa72a95df74`。无效类型的 400 同比仅去除动态 traceId，规范化正文 SHA-256 为 `80272cdd7f8b11cc27607551926803f76a0b239464993cffd4ad6aa57755808c`，两份原正文完整保留。[candidate-legacy-http.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/candidate-legacy-http.json>) [baseline-legacy-http.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/baseline-legacy-http.json>) [recheck-legacy-http.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-legacy-http.json>) [legacy-http-comparison.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/legacy-http-comparison.json>)

### 受影响回归组

| 组 | 全量候选 |
| --- | --- |
| 本卡提供者、真实质检采用和旧 HTTP 合同 | 15 条，15 通过，0 失败，0 其他 |
| 原 MES 质检、质量 Owner 和 WMS QC 接缝 | 30 条，17 通过，13 失败，0 其他 |
| WP09-11 独立规格 | 13 条，13 通过，0 失败，0 其他 |
| 工程冻结及工程来源 | 23 条，23 通过，0 失败，0 其他 |
| 修订／厂区、单位、受控文档及可用性 | 47 条，44 通过，3 失败，0 其他 |
| REL 用途与真实预留协议 | 11 条，11 通过，0 失败，0 其他 |
| ERP／MES 反射、菜单、权限目录互锁 | 33 条，28 通过，5 失败，0 其他 |

### 后端全量失败与主线逐项对照

| 原用例 | 全量候选的失败原因 | 主线一次对照／修正后受影响复验 |
| --- | --- | --- |
| `Quality_owners_final_failure_and_lost_ack_preserve_actual_outcome(lostAck: True)` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_final_failure_and_lost_ack_preserve_actual_outcome(lostAck: False)` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `EngineeringMapping_two_sites_keep_original_ERP_keys_and_require_both_Owner_actions` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_manual_stock_QC_requires_all_linked_objects_and_inventory_source` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_MES_failure_creates_defect_and_marks_only_exact_linked_stock` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_direct_inspection_judge_receipt_native_precision_and_duplicate_denial` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged` | Assert.Equal() Failure: Values differ Expected: Tuple ("mes-machine", "query") Actual:   Tuple ("mes-machine", "add") | PRE_EXISTING，两树原错误同文。复验 Failed。 |
| `MesPermissionAttributeTests.MesControllers_AreDiscovered` | Assert.Equal() Failure: Values differ Expected: 11 Actual:   18 | PRE_EXISTING，两树原错误同文。复验 Failed。 |
| `EngineeringMapping_business_ABA_invalidates_adoption_and_current_revocation_protects_history_and_recovery` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_linked_QC_needs_source_but_direct_QC_does_not` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_freezes_request_and_only_publishes_after_confirmed_commit` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_final_revoke_is_atomic_and_parent_child_authorities_are_rechecked` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `ErpPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` | 变更端点权限点缺失/键不合约定/豁免冲突: BusinessPartnerWorkspaceController.Query：变更端点缺 [RequirePermission] 且不在只读 POST 豁免清单 BusinessPartnerWorkspaceController.Export：变更端点缺 [RequirePermission] 且不在只读 POST 豁免清单 | PRE_EXISTING，两树原错误同文。复验 Failed。 |
| `Quality_owners_update_preserves_existing_child_owner_and_related_defect_graph` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_MES_missing_shared_stock_writer_rolls_back_inspection_defect_and_sequence` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_self_scope_checks_soft_deleted_children_and_source_permissions` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_actual_HTTP_permissions_CSRF_read_cache_and_old_session` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `Quality_owners_receipt_fault_rolls_back_judgement_stock_and_original_state` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "IX_Sys_Menus_MenuKey" | 主线通过，候选回归。复验 Passed。 |
| `PermissionSeedInterlockTests.Mes_Decorators_AreSubsetOf_Seed` | [MES] 「贴点⊆权限能力目录」互锁失败: QualityInspectionController.PolicyCommand：贴点 (mes-quality-inspection=306, query) 在 MesPermissionSeed 中无对应 (MenuId,ActionCode) 行——权限能力目录漏登记（目录存在不等于角色已获权） QualityInspectionController.PolicyEntry：贴点 (mes-qualit | 主线通过，候选回归。复验 Passed。 |
| `MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey` | MachineController.CreateOperation requires its own action | PRE_EXISTING，两树原错误同文。复验 Failed。 |
| `EngineeringMapping_commit_failure_rolls_back_confirmation_and_original_then_exact_CAS_writers_arbitrate` | Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | 主线通过，候选回归。复验 Passed。 |

ERP 反射失败中的端点数为候选 19、主线 19，两侧明细集合完全相同。MES 的控制器数量及两个动作断言见表。原反射测试和豁免表保持基线文件。每项方法名、两树原始错误及修正结果见 [backend-comparison.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/backend-comparison.json>) 和 [final-assessment.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/final-assessment.json>)。

| ERP 反射涉及的控制器 | 两树报告的相同操作 |
| --- | --- |
| `BusinessPartnerWorkspaceController` | `Query`、`Export`、`History`、`CreatePreview`、`Create`、`ProfilePreview`、`Profile`、`Register`、`Hold`、`Retire`、`Restore`、`AccountProbe`、`MappingContext`、`MappingPreview`、`MappingApply`、`MappingDecisionBinding`、`MappingReconcile`、`MappingCorrectionContext` |
| `CommercialProductIdentityController` | `ReadQualification` |

### 前端、权限目录与恢复修正

| 执行 | 源码 | 结果 | 原件 SHA-256 |
| --- | --- | --- | --- |
| components | `fca56bf94308` | 10 条，10 通过，0 失败，0 待办／跳过 | [components.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/components.json>) · `fc5560af0a2cd8740f17f68150bbe772cade42987372986f84872bea9e435f95` |
| vitest-all | `fca56bf94308` | 3567 条，3564 通过，3 失败，0 待办／跳过 | [vitest-all.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/vitest-all.json>) · `cb96740278910e5edb044237a382cf038781877c8add4057edc9f74bc9c4fbf8` |
| completed-frontend-suites | `fca56bf94308` | 322 条，322 通过，0 失败，0 待办／跳过 | [completed-frontend-suites.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/completed-frontend-suites.json>) · `1798f7ac33bdb94e1fc9ca007dbb3e3b04b2ab14b135a6ee00fa00fc812a5682` |
| baseline-vitest | `6fbcf5bda4e5` | 11 条，8 通过，3 失败，0 待办／跳过 | [baseline-vitest.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/baseline-vitest.json>) · `3c5c7b297b498de757ba9d73377d07bb0afa781dc98dfc26a704e87a733eb56e` |
| recheck-components | `4167b812d89f` | 12 条，12 通过，0 失败，0 待办／跳过 | [recheck-components.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-components.json>) · `062d5b50ea9ffd609389f526040bfa8209a3908ad1a2ee79213b7bc9f00f7be2` |
| vue-tsc | `fca56bf94308` | 退出码 2 | [vue-tsc.log](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/vue-tsc.log>) · `061ed05ca952ea9f40b57c7aafbe411d592eca4ab590673a71c6c4aededbce5b` |
| vite | `fca56bf94308` | 退出码 0 | [vite.log](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/vite.log>) · `e693ca0fc922467e2f5f7221189d864ba075be6fdadfc7a6431335ac4cf1b27c` |
| baseline-vue-tsc | `6fbcf5bda4e5` | 退出码 0 | [baseline-vue-tsc.log](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/baseline-vue-tsc.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| recheck-vue-tsc | `4167b812d89f` | 退出码 0 | [recheck-vue-tsc.log](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-vue-tsc.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| recheck-vite | `4167b812d89f` | 退出码 0 | [recheck-vite.log](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-vite.log>) · `2c4f47959c60da992e47a106b6030b165e941771af2c4145a83efcaf5c814578` |

前端全量启动一次。首轮 10 个套件因快照漏收仓内 Space SDK 或两份派工合同 JSON，未能加载。核实原 Git blob 后只补跑这 10 个套件。原首轮保留，按同一源码树、逐文件去重后的实际合计为 415 个文件、3889 条、3886 通过、3 失败、0 跳过。[frontend-sdk-inputs.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/frontend-sdk-inputs.json>) [frontend-contract-inputs.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/frontend-contract-inputs.json>) [frontend-effective.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/frontend-effective.json>)

| 全量前端失败项 | 主线对照及原因 |
| --- | --- |
| src/main.spec.ts · permission preload at application startup does not issue protected requests from login with a stale authenticated marker | 两树均失败。主线 AssertionError: expected "vi.fn()" to be called at least once。 |
| src/main.spec.ts · permission preload at application startup retains preload on an authenticated workspace | 两树均失败。主线 AssertionError: expected "vi.fn()" to be called once, but got 0 times。 |
| src/views/wms/StockQcOwner.spec.ts | 主线亦在载入阶段报告同一错误。[vitest] No "createI18n" export is defined on the "vue-i18n" mock. Did you forget to return it from "vi.mock"? If you need to partially mock a module, you can use "importOriginal" helper inside:。 |
| src/views/space/__tests__/SpaceHomeView.spec.ts · Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存 | 两树均失败。主线 AssertionError: expected 'space.home.siteCount' to be '旧サイト数' // Object.is equality。 |

目录互锁查出两个新增 POST 的 query 未登记。修正统一启动目录及存量菜单的前滚登记。新租户角色需显式授权。原键恢复增加请求级标识，已由查询确认的记录不会被先前提交的迟到失败重建。仅改后继名称时沿用准确的多项绑定、冻结及已签用途。收紧组件动作、阶段映射和测试调用的静态类型。[successor-binding-red.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/successor-binding-red.json>) [recovery-race-red.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recovery-race-red.json>)。新增 PostgreSQL 场景各用独立数据库，同库两租户和双连接并发仍共享各自的业务库。候选共享夹具中的质检和工单菜单分别为 32985、32986，修正树的旧夹具实测恢复为 306、302，与原质检用例一致。两条新增 Ground 用例先于第一次旧质检冲突，主线首先执行同名旧质检并通过。主线及复验对每项 23505 分别登记，旧断言保留。扩展了真实签署的 REL、普通读／原键读及前端原键确认后的迟到回包场景。[candidate-fixture-menu-snapshot.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/candidate-fixture-menu-snapshot.json>) [recheck-fixture-menu-snapshot.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-fixture-menu-snapshot.json>) [fixture-order-evidence.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/fixture-order-evidence.json>) [rel-probe.trx](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/rel-probe.trx>) 。[recovery-race-red.log](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recovery-race-red.log>) [frontend-comparison.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/frontend-comparison.json>)

完整运行产生的业务原件按候选、主线、定向诊断及修正树登记于 [provider-evidence.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/provider-evidence.json>)。原件与模拟边界见 [authority-audit.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/authority-audit.json>)、[candidate-http-hidden.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/candidate-http-hidden.json>)、[candidate-migration.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/candidate-migration.json>)、[recheck-migration.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-migration.json>)。独立规格、受控文档、工程冻结、质检单、PG 锁及原键为实际程序。MASTER 签发方、专业批准输入、文件和来源总体使用显式模拟。原 GR、专业测量终判及库存物理动作按逐 AC 表的接续边界登记。没有执行部署、真实库迁移或 Actions。

回环 HTTP 在 5 种撤权／零范围条件下，对普通对象、原键及缺失目标取得 20 次同体 404。正文 SHA-256 为 `1abc6772ede19b154d3008d3125a73d72145e6f178d4325242f6eaa9fad04911`。记录耗时 352.9 至 579.9 毫秒。原键读取前走普通读权门，单轮回环观测不能给出恒时保证。[recheck-http-hidden.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-http-hidden.json>)

前滚迁移前后逐份比较 22 份旧原件。两侧摘要逐份相等。PUBLIC 及纯成员直授残留 0，撤组后已失权。[recheck-migration.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/recheck-migration.json>) · `9a185a749e03462e8b9080d7558097e0dec9a33462c6571d58f3163738184f22`。

全量候选的 vue-tsc 共 13 项诊断，5 项来自遗漏的原合同 JSON 及其后续类型推断，8 项位于本卡组件和测试。主线诊断 0 项，修正源码及完整输入的诊断 0 项。逐项 TypeScript 错误和后端三树对照分别见 [type-diagnostics.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/type-diagnostics.json>) [final-assessment.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/final-assessment.json>)。

## 交回总控

本地分支 `codex/wp09-01` 的产品与测试候选为 `c43623cbd319d57c70eccc1af6493dd136ef481d`，树为 `4167b812d89f79a43ac8d6c533a29f4de6e85319`。相对开工主线的源码候选统计为 `30 files changed, 3330 insertions(+), 5 deletions(-)`，包含前滚迁移 `20261202162000_QualityPolicyLifecycleV1`。随后的提交仅补充本报告。完整最终差异与报告提交 SHA、树及累计有效秒数分别载于 [diff-stat.txt](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/diff-stat.txt>)、[final-receipt.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/final-receipt.json>)。

DEV-2 保留 ACTIVE，供总控复核。执行方只在本地提交。最终席位、远端主线、同卡分支／PR 和双侧工作流核查见 [final-seats.txt](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/final-seats.txt>)、[final-remote-heads.txt](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/final-remote-heads.txt>)、[final-pr-list.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/final-pr-list.json>)、[workflow-handoff.log](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/workflow-handoff.log>)。C 盘本轮编译、前端快照及回环库的回收原件见 [cleanup.json](<D:/CP6-test-artifacts/WP09-01/exec-20261202T160124Z/cleanup.json>)。

总控确认技术 NA 仍执行不可豁免检查、互斥后继同次提交替换原 Active 的模拟 MASTER 正例已通过。整项技术 NA 签发及当前头读取属于 MASTER／ENG 提供者合同，归入补充卡待办。AC-QAP-028、AC-QAP-105 维持部分覆盖，剩余出口暂挂 WP09-02、WP14-04，补充卡立卡后改挂。[总控裁决](<D:/CP6-test-artifacts/WP09-01/WP09-01-BLOCKED-RULING-20261202.md>)

## R1 复核返工

质检原回执和同键重放复用策略、冻结计划、Ground 的普通读取判定，逐项核对原版本、修订与摘要。来源沿用工单和质检单的读取范围，按回执原来源版次读取。受控文件和独立质量规格引用复用各自读取入口。引用失去读权时统一返回 404，已提交日志原文保留。[QualityPolicyOwnerV1.Inspection.cs:275](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L275) · [QualityPolicyOwnerV1.Inspection.cs:302](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L302) · [QualityPolicyStoreV1.cs:104](../../../../CP6.Core/Services/Mes/QualityPolicyStoreV1.cs#L104)。

范围缩为本人后，策略和质检单仍可读，冻结计划、原键及缺失键均返回 404。原键与缺失键的 HTTP 正文字节相同。同键写入亦返回 404。恢复范围后，同一原键的完整 HTTP 正文与收窄前相同，原日志三次摘要一致，采用记录保持一条。[QualityPolicy_inspection_original_checks_frozen_plan_scope_and_recovers_exact_HTTP_receipt_after_restore](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L222) · [wp09-01-r1-inspection-receipt.json](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/wp09-01-r1-inspection-receipt.json>)。

总控原探针以相同源码加入本轮临时快照。复核原件返回 200、1 条指令和 1 条抽样，本轮返回 404、0 条指令和 0 条抽样。[复核原件](<D:/CP6-test-artifacts/WP09-01/coord-verify-20261202T211504Z/coord-receipt-scope.json>) · [coord-receipt-scope.json](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/coord-receipt-scope.json>)。

刷新质量目录使原草稿提交键失效。同一身份的迟到确定响应清除旧键后，待查询按钮随存储刷新。新草稿、现行忙碌状态及目录遵从当前请求。原代码复现旧按钮残留，修正后组件通过。首次编译发现新增用例的 JSON 反序列化重载不明确，显式指定选项类型后通过，该次编译未运行测试。[qualityPolicyRecovery.ts:93](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L93) · [刷新质量目录后，迟到的确定回执清除原键及查询按钮](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L129) · [frontend-red.json](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/frontend-red.json>)。

| 轮次 | 结果 | 原件与 SHA-256 |
| --- | --- | --- |
| 后端首轮定向组及总控探针 | 12／13 通过 | [r1-backend.trx](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/r1-backend.trx>) · `3572856c059a8e18e15fa251b5d170a9399882a43926ce4308be3e9e68674629` |
| 新增 HTTP 用例单项复验 | 1／1 通过 | [r1-recheck.trx](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/r1-recheck.trx>) · `6174006c296d7769ede679f929921e9806f759cf0e200570c3a601a0e3b52915` |
| QualityPolicyPanel 与 recovery | 8／8 通过 | [r1-frontend.json](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/r1-frontend.json>) · `c0e906af0b4df3b87088d613872faedf7d4be883f65d9abe83aad94f22519599` |

首轮未通过的 HTTP 场景在准备阶段发现乙缺少工程项目成员身份。采用现有夹具的成员参数修正后，仅复验该场景。首轮候选 `b32cc4161cc36e86b360e92ad39bd4a77beedb3e`，树 `de1d6cdad436a1dde456887afd528940c1049c7c`。复验前后产品代码与其他用例输入相同。合计后端 13／13 通过，0 跳过，生命周期 3／3、边界 9／9、总控探针 1／1。单项复验候选提交 `7e744fd1f8acb29a42df081f659e44b19a212b60`，源码树 `2cc0c3ed45367f01febdc733481cf147498d299a`。命令恢复、事务和权限负例沿用本卡定向组。用例范围、源码及总控探针指纹见 [r1-source.json](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/r1-source.json>)、[r1-results.json](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/r1-results.json>)。本轮使用各自的隔离 PostgreSQL 场景库及 DEMO 输入。回环耗时留在 HTTP 原件中，单次观测只用于定位。

AC-QAP-028、AC-QAP-105 仍部分覆盖，按裁决暂挂 WP09-02、WP14-04。最终本地提交、席位、远端及工作区状态见 [r1-final.json](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/r1-final.json>)，临时资源清理见 [cleanup.json](<D:/CP6-test-artifacts/WP09-01/exec-20261203T002843Z-r1/cleanup.json>)。[返工卡](<D:/CP6-test-artifacts/WP09-01/WP09-01-REWORK-R1-CARD-20261202.md>)。

WP09-01 R1 READY-FOR-REVIEW
