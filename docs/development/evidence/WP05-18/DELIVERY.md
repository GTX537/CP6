# WP05-18 工程项目、迭代输入与任务确认

## 开工记录

总控派工，Main 线借用已绑定 CP6 的 DEV-2。分支 `codex/wp05-18`，基线 `546c3b22ddbe1753509ac14d9498474f48703162`。开工时远端同名分支、同分支 PR 和同卡开放 PR 均为空。DEV-1 登记 WP05-09，其 engineering-bom、ProductMaterial、ProductService 与本卡 engineering-iteration、FormSubmissionService、ApprovalDispatcher 资源无交集。

台账中 S01-02、S02-00、WP02-10、WP02-13、WP02-16、WP05-01、WP05-03、WP05-14 及其递归前置、拆分余卡均为 DONE。WP05-26 为 PLANNED，改型在批准 ECO 和准确父基线可用前拒绝，正向接入归 WP05-26 与 ITER 联验。

本卡通过原项目、里程碑、迭代、输入、计划版和任务入口建立及修改记录，保存准确来源和候选引用。验收覆盖同键重放、独立版本、权重与技术验证分别显示、Blocked 保留、零分母、跨 Owner 字段拒绝、独立交付确认与送审隔离。PLM-ITER-01 目录列 72 条 ITER TC、15 条 FB01、12 条 FB02，以及批准工作簿中的 30 条独立原 AC。候选评审包、决定应用、评价关闭分别接续 WP05-19/20/21；涉及 VER、REL、ECM 的结果需对应 Owner 的实际证据。逐项映射见下文。

## 实现前确定的不变量

1. 在可信租户、当前主体和已授权对象内，同一原操作、同载荷只产生一个编号、一份版本、一份原回执及审计。异载荷冲突、过期 CAS、越权和未知提交均保留可核对的原状态。PostgreSQL `40001` 由整笔事务重试，不转译为业务结论。
2. 每次写入均在原 Owner 事务与最终授权检查内执行。读取当前版、历史版、列表、来源及原操作时逐项核对象、动作和字段。页面展示的数据受其全部读取权限约束，权限版本变化立即清除私有数据，并丢弃迟到响应。
3. 项目激活与迭代开始、恢复均核当前有效负责人、成员、场地、日期、里程碑和适用输入。恢复时还须核原 Owner 的未决外部请求，仅有可证明安全的当前事实才解除暂停；拒绝时保留 HELD、版本和原键。
4. 需求输入和工程候选使用准确 Owner、对象、版本和摘要。输入采用与计划调整独立追加 InputVersion 和 PlanVersion，历史原件可回读。改型须经真实批准 ECO 和准确父基线；禁止客户端写 BOM、库存或指定技术结论。
5. 计划以准确十进制非取消任务权重为分母，Blocked、Submitted 仍计入。分子只计授权确认完成的任务，零分母返回空值并显示未知。改变计划权重或范围产生新计划版，执行状态不改变固定权重。
6. 只有当前指定且独立的授权确认人可确认 Submitted 任务；最终决定点核可读可用的准确交付原件及成员。完成只推进任务工作率。技术验证、用途许可各自保持其 Owner 的事实，缺证据显示未知。
7. 送审要求当前迭代可送审、固定输入/候选和显式的自批隔离策略。配置缺失、漂移、暂停或越权时不产生轮次或派发。沿用既有 OA 持久提交、原命令与 CAS 语义。

## 验证约束

### R1 返工前确认的不变量

1. ITER 的命令、影响评估及原键关闭只在数据库明确回滚的 40001 上重开整笔事务。每次从当前主体、授权、准确来源、CAS 和原键开始。连续冲突耗尽必须返回可重试的序列化冲突，原键可再次提交。提交结果未知时继续原查询协议。
2. 列表逐行核来源。无产品历史复核能验证登记原件时显示缺产品并限只读，无法证明准确来源或无权的行独立隔离，合法行按原排序补足页面。
3. 影响结果读取后继候选的实际来源，差异读取前后两版来源，评估后刷新重新取证。服务端随每个结果返回实际动作集合。页面只显示当前权限涵盖的结果，撤权后清除已显示及在途数据。
4. 129 个原编号分别对应原断言、已验部分和剩余归属。工作簿中的 30 条以批准原件的单元格定位。建议补卡与台账中已有的未完成卡分别标明。

首轮开发只运行定向用例，首轮候选 `16be7299` 执行了一次受影响 .NET 回归及前端全量。R1 仅复验受影响组。两轮均使用 PostgreSQL 18 回环隔离夹具和 SIMULATED 数据，端口限定 55471–55479。执行回执记录各自的命令、工具版本、候选树、计数和摘要。

## 实际改动与正反验收

采用仓内工程项目、需求集、文档、历史出处、操作日志和编号表。项目草稿允许负责人待定，原创建人可补全；激活、启动与恢复在业务事务及最终授权点核当前资料。恢复核本租户、环境、迭代的评审控制头、撤回投递与决定应用回执。输入、计划、任务继续追加不可更新的原版本。未引入数据库迁移。

| 派工卡验收 | 对应可检索用例或观察 |
|---|---|
| 同键同载荷只建一份；异载荷冲突 | `Wp0518_change_requires_authoritative_ECO_and_legacy_requires_an_exact_readable_original` 验证准确历史 Ref、业务号、同键原摘要及异体冲突。`Wp0518_concurrent_iteration_keys_allocate_distinct_numbers_and_input_changes_preserve_the_plan` 用两个实际连接建不同迭代。 |
| InputVersion 与 PlanVersion 独立 | 上述双连接用例从 (1,1) 经 (1,2) 到 (2,2)，读回两次原输入；`EngineeringIteration_input_replacement_is_explicit_and_unapproved_successor_or_unknown_original_cannot_resume` 核未批准后继和不可用来源。 |
| 负责人、场地、日期、里程碑、暂停恢复 | `Wp0518_draft_without_owner_needs_assignment_before_activation`、`EngineeringIteration_changed_project_site_requires_explicit_input_readoption_and_change_path_requires_real_ECO`、`Wp0518_resume_rechecks_project_owner_even_when_the_iteration_manager_is_enabled`。最终写时禁用负责人触发原授权版本 409 并回滚。`Wp0518_resume_waits_for_its_withdrawal_ack_after_lost_response` 经真实 OA 撤回、发送后应答丢失、查询原件确认后恢复。 |
| Submitted、交付原件、100% 与技术失败独立 | `EngineeringIteration_independent_task_confirmation_requires_native_file_deliverable_and_never_closes_iteration` 走原 FILE/受控文档与独立确认，核精确权重、确认人、100%、模拟 VER FAIL、历史误配为未知和阶段仍在设计中。Vue 用例“按固定权重显示工作进度”核同屏结果。生产未注册专业结果读取方时显示未知。 |
| Blocked 仍在分母、全部取消为未知 | `Wp0518_fixed_plan_after_weight_change_block_and_cancellation_retains_each_original` 以 3/1 改为 3/2、阻塞、取消并回读历史。零分母 API 为空，页面显示破折号。 |
| 缺真实批准 ECO 或准确父基线不能激活；非改型可继续 | `Wp0518_change_requires_authoritative_ECO_and_legacy_requires_an_exact_readable_original` 以外形完整但无真实批准的两条 Ref 请求建档并查原键，随后用可信登记的历史来源创建本轮。已有用例覆盖缺父基线和新品。旧版接受过的未核实改型允许其他可读迭代继续列出；该改型的直接读取仍须可信来源。真实 ECO 正例归 WP05-26。 |
| 严格字段合同、跨租户、分页及撤权 | `EngineeringIteration_actual_Program_HTTP_project_commands_replay_strict_input_and_revocation` 从真实登录和 HTTP POST 拒绝嵌套 stockQty、woMaterials、bom。`Wp0518_same_iteration_key_in_two_tenants_keeps_independent_inputs_and_originals` 核两租户同键。`Wp0518_list_applies_source_permissions_before_paging_and_rejects_foreign_scope` 核 20 个依赖已撤场地读权的项目与异连接授权栅栏。组件按逐行读权和工作区权限版本清数据。 |
| 缺自批隔离策略或处于暂停状态不得送审 | `Wp0518_candidate_keeps_exact_iteration_set_member_and_source_without_a_review_policy` 回读候选、迭代、需求集、原成员与来源后实际提交，核无策略或暂停均无轮次、无已提交原键。`IterationReview_complete_set_CAS_independence_and_current_policy_fail_closed` 补全自批、重复成员及撤销策略回归。 |
| PostgreSQL 序列化冲突与未知提交 | `Wp0518_serialization_retry_repeats_the_whole_command_with_one_number_and_receipt` 在版本 INSERT 注入实际 PG 40001，整个事务按原键重试一次，留下 PRJ0001、一份版本及回执。`EngineeringIteration_concurrent_project_edit_and_unknown_commit_preserve_one_version_and_number` 覆盖未知提交、按原键恢复及双连接 CAS。 |

## 对外出口

| 入口 | 权限、可见数据与一致性 |
|---|---|
| `GET /api/engineering-iterations/owner-v1`、`/{id}?version=` | 当前 ITER query、租户、成员或部门范围、对象、字段及所涉及原来源。逐行隔离读取的动作集合，目录按当前已提交版本的时间及 ID 倒序，从可读行分页。详情及历史回读准确版本，技术投影在原始字节外绑定环境、租户、准确迭代和 InputVersion。 |
| `GET /api/requirement-set/owner-v1`、`/{id}?version=` | 对外读投影追加每条需求集实际读取的动作键。成员和源件按自身 Owner 核对；内部输入、评审采用及历史摘要沿原合同。工程页面的列表和选定版本都校验这组权限。 |
| `GET …/scope`、`/creation-context`、`/members`、`/sites`、历史来源与文件下载 | 从同一上下文取得当前授权；名单只列启用成员。场地、产品、历史来源、受控文档和文件分别经原源读权，下载复核当前授权与准确 occurrence。创建沿用动作 add 与当前创建范围。 |
| `POST …/commands` 项目、迭代、输入与任务 | create 用唯一 OperationId/ObjectId，项目另核创建授权版本；已有对象核 expectedVersion 和 ETag。受派专用动作为 start、hold、resume、task-submit、task-confirm，其余沿用 add/edit。分配、启用、成员、固定输入、来源和交付依动作复核。 |
| `GET …/operations/{id}` 及 `POST …/operations/{id}/close` | 在当前原主体和租户上查持久原键，按当前对象/原来源读权披露。关闭未提交命令沿用原协议；不确定的提交先查原业务结果。 |
| 工程页面、候选和送审面板 | 按可读元数据、准确原件和单项动作分别控制。身份、权限版本或动作集合变化时清除目录、历史、输入、交付和迟到响应；刷新保留用户筛选。已有候选/送审继续用准确 Ref、当前 context ETag、显式策略和 OA 原回执。 |
| 模拟 VER 只读合同与恢复时查询的 OA 状态 | VER 读源须属于同一 DB 上下文、走原资源动作、提供相符的专业事实和证据 Ref；没有可用事实返回 UNKNOWN。OA 检查只披露本次能否恢复，不披露外部工单数据。 |

## 原验收及修订剩余出口

[原始追踪目录](../../assessments/20261011/catalogs/engineering-oa.json)登记 72 条 ITER 及 27 条共享断言。下表使用目录原 ID，所列用例片段可以在同树 TRX 或 Vitest 原件中检索。“覆盖”行仅在执行回执确认该用例通过时成立。“未完成”包括已有局部验证、尚未跑全原组合的情形。所有具名接续卡均已在开工基线上核对为 PLANNED。表中的补充卡为复核时的提议，临时归属见[同 PR 台账登记](#同-pr-台账登记)。

| 原编号 | 原场景 | 本卡观察与缺口 | 结果 / 接续 |
|---|---|---|---|
| `TC-PLM-ITER-01-001` | 工程项目建档 / 正常与留证 | 项目、编号及首版原件同事务，缺来源以未选产品呈现；未单独枚举跨域零写集。验收须对照产品、工单、库存三方写集。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 建档跨域写集） |
| `TC-PLM-ITER-01-002` | 空项目未填负责人即激活 | `Wp0518_draft_without_owner` 核负责人为空、422 OWNER_REQUIRED、草稿和原键未改。待直接核对拒绝前后的任务与工单零写集。 | 未完成 · 建议新补充卡（Main ITER 建档与 ERP 工单零写集） |
| `TC-PLM-ITER-01-003` | 输入要求纳入迭代 / 正常与留证 | `Wp0518_candidate_keeps` 与 `RequirementImpact_actual_FLOW` 核源、原成员、集、输入和显式后继；逐条工程目标采用与签署仍待联验。 | 未完成 · WP05-15 |
| `TC-PLM-ITER-01-004` | 客户需求由R1变为R2 | `RequirementImpact_actual_FLOW` 保留原采用；尚缺送审中收到 R2 后原包逐字核对。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-005` | 建立一轮工程迭代 / 正常与留证 | `Wp0518_change_requires` 与 `Wp0518_concurrent_iteration` 核业务号、理由、准确输入和原回执；创建后的 OA 派发状态另验。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-006` | 相同请求重复建迭代 | `Wp0518_change_requires` 对同一迭代键重放取得同一 ID、版本和摘要，序列未多取；`Wp0518_concurrent_iteration` 以独立连接重查原键。 | 覆盖 |
| `TC-PLM-ITER-01-007` | 新品无父基线 / 正常与留证 | `EngineeringIteration_changed_project_site` 与 `Wp0518_change_requires` 覆盖新品解释和改型拒绝；已发布状态及设计前未解析产品的专门判据尚缺。缺项由 ITER 与工程产品共同验设计前解析时点。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 新品来源解析） |
| `TC-PLM-ITER-01-008` | 改型缺父基线 | `EngineeringIteration_changed_project_site` 拒缺父基线，完整但无真实 ECO 的请求也拒绝；既有合同返回 503 ENGINEERING_PARENT_CHANGE_OWNER_REQUIRED，原提案指定 422 BASELINE_REQUIRED。 | 未完成 · WP05-26 |
| `TC-PLM-ITER-01-009` | 方案分支与比较 / 正常与留证 | `IterationCandidate_multiple_native_candidates` 核独立候选、父项和差异；否决后的附件保全未贯通。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-010` | 否决方案被新方案覆盖 | 未构造 A 已否决、B 新建后同时回读失败证据及理由。 | 未完成 · WP05-19、WP05-20 |
| `TC-PLM-ITER-01-011` | 技术对象精确引用 / 正常与留证 | `IterationCandidate_native_source_drift` 验证准确候选引用和 occurrence；图纸、BOM、工艺与配置四种技术源的完整实例待联验。 | 未完成 · WP05-19、WP05-11 |
| `TC-PLM-ITER-01-012` | 引用latest图纸 | 候选验证沿准确 Ref 合同；未以值 latest 的文档经送审入口核原指定 422 和零轮次。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-013` | 任务与交付物 / 正常与留证 | `EngineeringIteration_independent_task_confirmation` 验证原件、独立确认、退回及失败报告与完成可并存；免实物批准的权威/版本未接入。须由交付豁免签发方提供准确批准版本。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 任务交付豁免） |
| `TC-PLM-ITER-01-014` | 任务100%但试验失败 | 确认后工作率 100% 和模拟专业 FAIL 同时可见；真实 ADOPT 阻断以及其 409 错误码待实测。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-015` | 里程碑与进度 / 正常与留证 | `Wp0518_fixed_plan` 和独立确认覆盖权重、阻塞、取消及零分母；里程碑独立验收证据与决定尚未执行。须取得里程碑受派验收人的独立决定。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 里程碑验收决定） |
| `TC-PLM-ITER-01-016` | 所有任务取消/权重分母0 | `Wp0518_fixed_plan` 验证全取消时 Percent 为空且保留 IN_DESIGN；组件验证工作进度显示破折号。 | 覆盖 |
| `TC-PLM-ITER-01-017` | 开始设计与暂停 / 正常与留证 | `EngineeringIteration_exact_approved_input`、`Wp0518_resume_rechecks` 和 `Wp0518_resume_waits` 核启动、暂停、原阶段、当前来源与外部回执。待由试制 Owner 提供恢复时未自动推进外部执行的原事实。 | 未完成 · WP05-23 |
| `TC-PLM-ITER-01-018` | 暂停时并发提交评审 | `Wp0518_candidate_keeps` 以已提交的 HELD 原件和当前 CAS 送审，核 409 ITERATION_HELD、轮次为空和原键 UNKNOWN；原题中的暂停与送审双连接同时竞争未执行。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-019` | 提交方案评审 / 正常与留证 | `IterationReview_native_complete_package` 核固定包及阶段；完整差异、问题、验证策略和修订映射逐字段收口归送审。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-020` | 送审后修改BOM引用 | `IterationReview_native_complete_package` 核送审后编辑受锁；尚缺原 PATCH objectRefs、原指定错误码及双摘要对照。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-021` | 评审意见与问题 / 正常与留证 | `IterationApplication_open_issue_blocks` 核回复、独立核销和原件；逐发生位置、委托与全部问题级别未逐项运行。 | 未完成 · WP05-20 |
| `TC-PLM-ITER-01-022` | 问题作者自己关闭 | `IterationApplication_open_issue_blocks` 核独立复核路径；未以无权作者 VerifyClose 贯通正式 ADOPT 阻断。 | 未完成 · WP05-20、WP05-21 |
| `TC-PLM-ITER-01-023` | 评审决定应用 / 正常与留证 | `IterationApplication_open_issue_blocks` 与 `IterationWithdrawal_late_approved` 覆盖当前轮次和迟到事实；完整专业决定矩阵待复核。 | 未完成 · WP05-20 |
| `TC-PLM-ITER-01-024` | 旧OA通过回调迟到 | `IterationWithdrawal_late_approved_fact` 证明撤回旧轮的批准用原键取得 STALE RECEIPT；新轮摘要和旧回调抵达次序的原组合待验。 | 未完成 · WP05-20 |
| `TC-PLM-ITER-01-025` | 送审退回和再提交 / 正常与留证 | `IterationApplication_frozen_RETURN` 核退回阶段；退回原因、派生新 CandidateVersion、二次送审和全套历史待联验。 | 未完成 · WP05-19、WP05-20 |
| `TC-PLM-ITER-01-026` | 撤回与批准竞争 | `IterationApplication_and_withdraw_missing_outbox` 核两连接竞争一个有效控制迁移；两份请求审计的原断言待验。 | 未完成 · WP05-20 |
| `TC-PLM-ITER-01-027` | 验证计划交接 / 正常与留证 | 未向 VER 建立计划并凭准确 PlanId 关联本轮技术基线和验收条件。 | 未完成 · WP05-21、WP05-22 |
| `TC-PLM-ITER-01-028` | 验证计划请求超时 | 未注入 VER 建计划后丢失应答并按同键取得原 PlanId。 | 未完成 · WP05-21、WP05-22 |
| `TC-PLM-ITER-01-029` | 验证证据读取 / 正常与留证 | VER 投影已校验准确范围；生产源尚无完整样件、原报告、复用/复测包。 | 未完成 · WP05-22、WP05-24 |
| `TC-PLM-ITER-01-030` | 报告属于另一基线 | 尚未用独立基线 A 的专业报告申请采纳基线 B。 | 未完成 · WP05-24、WP05-21 |
| `TC-PLM-ITER-01-031` | 新版对旧验证影响 / 正常与留证 | 尚未以逐要求的 VER 批准评价区分可复用、需复测和不适用。 | 未完成 · WP05-24 |
| `TC-PLM-ITER-01-032` | 修改公差沿用旧PASS | 未用修改公差后的候选核旧 PASS 与新复用决定。 | 未完成 · WP05-24 |
| `TC-PLM-ITER-01-033` | 形成迭代评价 / 正常与留证 | 本卡确认任务不推进评价；四种结果类型及强制条件由评价入口实测。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-034` | REJECT迭代正常结案 | 尚未贯通失败原报告、理由、处置与 Closed + REJECT。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-035` | 关闭迭代 / 正常与留证 | 恢复会阻塞未决 OA 请求；结果型结案还要核问题移交、验证及外部执行。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-036` | 试制运行中结案 | 未构造 MES 试制进行中时的 Close / EXTERNAL_PENDING。 | 未完成 · WP05-21、WP05-23 |
| `TC-PLM-ITER-01-037` | 派生后续迭代 / 正常与留证 | 已评价或已关闭父迭代派生后继的行为未运行。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-038` | 派生后继重复请求 | 未执行已关闭父迭代同键重复派生且不继承旧 PASS。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-039` | 并行修改与重定基线 / 正常与留证 | EngineeringRebase 与 `IterationCandidate_native_source_drift` 覆盖受控差异和旧源；设计迭代三种选择的完整原例仍待核。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-040` | 并行分支写过期源 | `EngineeringRebase_rejects_unresolved` 与候选双连接 CAS 核拒绝过期；BL-A 到 B 并行冻结的原始组合待验证。 | 未完成 · WP05-12、WP05-19 |
| `TC-PLM-ITER-01-041` | 受控基线冻结交接 / 正常与留证 | `EngineeringBaseline_native_freeze` 为上游准确冻结回归，评价后再派生、新冻结请求与权限边界未贯通。 | 未完成 · WP05-12、WP05-21 |
| `TC-PLM-ITER-01-042` | 基线冻结响应丢失 | 上游基线原件可回读；冻结在 Owner 成功后丢 ACK 的 ITER 回链、无重复基线仍待测。 | 未完成 · WP05-12、WP05-21 |
| `TC-PLM-ITER-01-043` | 发布进度只读关联 / 正常与留证 | 尚未展示各工厂 REL 的接收、就绪、采用与准确源链接。 | 未完成 · WP05-34、WP05-36 |
| `TC-PLM-ITER-01-044` | 工厂仅部分采用 | 未构造一个工厂采用且另一个拒收后的 Partial。 | 未完成 · WP05-36 |
| `TC-PLM-ITER-01-045` | 工程变更上下文 / 正常与留证 | 伪造改型 Ref 已拒绝；真实 ECR/ECO 批准范围和对 WO、PO、Demand 的独立影响待接入。 | 未完成 · WP05-25、WP05-26 |
| `TC-PLM-ITER-01-046` | ITER试图越域写库存 | 实际 Program POST 对 stockQty、woMaterials、bom 返回 400，原键 UNKNOWN；原提案 PATCH / 422 及库存、WO 写集对照尚缺。须由 API、BOM、库存及工单 Owner 一起确认原 PATCH 状态码和写集。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 越域字段外部合同核对） |
| `TC-PLM-ITER-01-047` | 租户与对象授权 / 正常与留证 | `EngineeringIteration_membership`、current_field、`Wp0518_list_applies` 与候选撤权回归覆盖租户/对象/字段；完整跨域附件、审计回执矩阵待核。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-048` | 跨租户读取方案附件 | `IterationCandidate_current_source` 核跨租户读取拒绝；附件 Get/Export 的专门实例及下载地址掩码待测。 | 未完成 · WP05-19、WP05-21 |
| `TC-PLM-ITER-01-049` | 并发与业务幂等 / 正常与留证 | `Wp0518_change_requires`、`EngineeringIteration_concurrent_project_edit` 验证同键重放与 CAS；日志技术过期后仍凭业务原键的组合待测。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-050` | 同键载荷改变 | `Wp0518_change_requires` 和 `IterationCandidate_multiple_native` 核异载荷拒绝和原回执；当前合同错误标识为 ORIGINAL_OPERATION_INPUT_CONFLICT，原 ID 提案为 IDEMPOTENCY_CONFLICT。 | 未完成 · WP05-21；建议新补充卡（Main ITER 幂等错误标识核对） |
| `TC-PLM-ITER-01-051` | 来源与审计时间线 / 正常与留证 | 项目与迭代版本及操作理由只追加；关闭、追加更正和全链审计可见性未完整运行。 | 未完成 · WP05-20、WP05-21 |
| `TC-PLM-ITER-01-052` | 结案后删除失败报告引用 | 未以 Closed + REJECT 调用通用 PUT 删除失败报告。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-053` | 检索与受控导出 / 正常与留证 | `Wp0518_list_applies` 核来源授权先于分页，目录按更新时间和 ID 排序；多条件工作台和受控导出待验。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-054` | 导出隐藏敏感信息 | 未走含敏感字段、附件地址和公式文本的导出。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-055` | 取消与外部未决 / 正常与留证 | `Wp0518_resume_waits` 核撤回未决时保持 HELD；取消迭代时对在途试制、评审和冻结逐 Owner 收敛另验。 | 未完成 · WP05-21、WP05-23 |
| `TC-PLM-ITER-01-056` | 取消时回执未知 | 未联验未知验证请求下的 CancelPending 与查询原 Owner 后处置。 | 未完成 · WP05-21、WP05-23 |
| `TC-PLM-ITER-01-057` | 已关闭内容更正 / 正常与留证 | 未执行结案后的文本更正、影响说明和技术性改变分流。 | 未完成 · WP05-21、WP05-26 |
| `TC-PLM-ITER-01-058` | 已关闭技术内容变更 | 未对已关闭迭代走 Amendment 更换材料并核原冻结基线。 | 未完成 · WP05-21、WP05-26 |
| `TC-PLM-ITER-01-059` | 输入缺失与历史接续 / 正常与留证 | `EngineeringLegacy_HTTP_records` 与 `Wp0518_change_requires` 保留旧档原件和缺证项，ITER 本轮只采用准确 Ref；历史 BOM 缺证场景未单独运行。须保存旧 BOM 的原始缺证字段及来源对照。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main 工程历史 BOM 接续） |
| `TC-PLM-ITER-01-060` | 旧产品没有历史评审 | 测试由登记的历史出处生成新工程活动，验证未知；仅旧 Product 行与历史导入审阅的完整专例未运行。须从仅有旧产品行启动历史审阅。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main 工程历史审阅） |
| `TC-PLM-ITER-01-061` | 并发新建不同迭代号 | `Wp0518_concurrent_iteration` 以两个 PostgreSQL 连接、同项目不同键分别建迭代，核两个 ID、序号和原键。 | 覆盖 |
| `TC-PLM-ITER-01-062` | 幂等记录技术清理后重放 | 未在技术投递去重日志实际到期后验证创建映射。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-063` | 相同幂等键不同租户 | `Wp0518_same_iteration_key_in_two_tenants` 用两个合法租户同一 OperationId 建迭代，各自只取本租户原回执，跨租户对象读取拒绝。 | 覆盖 |
| `TC-PLM-ITER-01-064` | 没有审批配置 | `Wp0518_candidate_keeps` 用不存在的真实策略引用提交，原轮次为空；运行错误为 ITERATION_REVIEW_POLICY_UNAVAILABLE，原提案为 POLICY_REQUIRED。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-065` | CONTINUE无后续负责人 | 未以空交接责任提交 CONTINUE。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-066` | 源证据撤销或不可达 | 当前证据不可读时可保持技术未知；专业报告作废、保留时间与实际 ADOPT 阻断待验。 | 未完成 · WP05-24、WP05-21 |
| `TC-PLM-ITER-01-067` | 导出完成后权限撤销 | 未建立导出 Job 后撤权并验证重新下载。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-068` | BOM结构同物料不同位置 | `IterationCandidate_native_source_drift` 保留相同类型的两个 occurrence；同一 BOM Item 的两个具体位置与差异须由准确 BOM 实例验证。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-069` | OA派发失败 | `IterationReview_actual_C02_TLS_submission_intake_lost_ack` 核送审后原键恢复；创建迭代时派发超时及 DispatchPending 原例待核。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-070` | 工作权重范围变更 | `Wp0518_fixed_plan` 核 3/1 改为 3/2，回读原分母和计划版；工作态变化时技术投影保持 UNKNOWN。待在权重变更前后逐版联合核对历史工作比例与专业状态。 | 未完成 · WP05-24、建议新补充卡（Main ITER 历史比例与专业结果联验） |
| `TC-PLM-ITER-01-071` | 迭代终止后新回调 | 未投递取消后的 VER 成功回调并核迟到处置。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-072` | 软删除含子对象项目 | 已有子对象和审计的项目删除/归档入口及权限原例未运行。须覆盖父项目归档时子对象、权限和审计。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 项目归档） |
| `AC-PLM-FB01-001` | 计划已建但无试制许可 | 未用真实 VER 计划、无 REL 授权的 H42 启动受控制造。 | 未完成 · WP05-22、WP05-32 |
| `AC-PLM-FB01-002` | 变化通知不是复用决定 | 未在基线变化后逐要求消费 VER 复用决定。 | 未完成 · WP05-24 |
| `AC-PLM-FB01-003` | 正常各段独立交接 | 未贯通 H42/H43/H44/H46 的许可、原 WO、现场及验证各段。 | 未完成 · WP05-23、WP05-33、WP05-24 |
| `AC-PLM-FB01-004` | 集合不是来源包 | `Wp0518_candidate_keeps` 验证迭代→准确需求集→成员→原来源；双候选、双摘要与 ENG 冻结清单仍须同例。 | 未完成 · WP05-19、WP05-12 |
| `AC-PLM-FB01-005` | 新要求不覆盖在审版 | 当前冻结输入保留准确原件；未以同一个在审包接受 R2、再显式修订。 | 未完成 · WP05-19 |
| `AC-PLM-FB01-006` | 泛digest不能补双摘要 | 未以单个无语义历史 digest 试图冒作双摘要冻结。 | 未完成 · WP05-19、WP05-12 |
| `AC-PLM-FB01-007` | 报告充分证明FAIL | 已实际确认交付并用模拟读源投影 FAIL；完整 REQ 归集、证据充分和判不满足仍需专业源。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB01-008` | 高覆盖率不消硬失败 | 未构造九通过一强制 FAIL 后申请需求满足或 ADOPT。 | 未完成 · WP05-15、WP05-21 |
| `AC-PLM-FB01-009` | 有据不适用与缺证不同 | 未对照 Q1 有据不适用与 Q2 缺报告的满足性。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB01-010` | 独立复核正常通过 | 申请与有权独立确认已覆盖；仍需在同例核当前轮次决定、答复和其他域许可。 | 未完成 · WP05-20 |
| `AC-PLM-FB01-011` | 多一人会签不解除自批 | 已有送审分离策略和自批拒绝；未复现提出者兼主管、另有会签人的完整签署。 | 未完成 · WP05-19、WP05-20 |
| `AC-PLM-FB01-012` | 无人审批不得自动过 | 缺自批隔离策略已验证；必需专业角色未配置且禁止自动批准仍需本轮审批人员实例。 | 未完成 · WP05-19、WP05-20 |
| `AC-PLM-FB01-022` | ECO使用已出具结果 | 未以 QMS 本次观察已有结论但案件还有长期跟踪的状态关闭 ECO。 | 未完成 · WP05-28 |
| `AC-PLM-FB01-023` | 无暴露不能证明改善 | 未以零投诉且无实际暴露核 ECO 观察有效性。 | 未完成 · WP05-28、WP05-38 |
| `AC-PLM-FB01-024` | 失败活动正常终结 | 未走保留真实 FAIL 的 Closed + REJECT 与全部后果责任。 | 未完成 · WP05-21、WP05-24 |
| `AC-PLM-FB02-025` | REL与验证目标不同 | 未编制独立列出 TRIAL 用途及 CHANGE_VERIFICATION 目标的计划。 | 未完成 · WP05-22、WP05-32 |
| `AC-PLM-FB02-026` | 层级不是风险等级 | 未以低风险冒充受评对象层级送审。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-027` | 流程验证不当产品全通过 | 未以工艺已验证、产品未评的证据汇总需求。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB02-028` | 演示不能替规定试验 | 未以演示录像替代规定物理试验申请满足。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB02-029` | 显示译文不改语义 | 未以日文译名修正回读保留语义版本的旧计划。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-030` | 停用词条不抹历史 | 未核停用词条的旧计划可读及新计划选择。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-037` | 同目标改采样数量 | 未修订同基线采样数量并追踪原样件窗口和新范围。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-038` | 换Baseline是后继计划 | 未以新基线建立独立的后继验证计划。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-039` | 纯标题勘误不升技术版 | 未走已批准验证计划标题勘误及独立追加更正证据。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-040` | 小数点不是文字 | 未以小数点改变技术判据验证强制重审。 | 未完成 · WP05-22、WP05-24 |
| `AC-PLM-FB02-041` | Reviewer换人不换历史签字 | 未联验验证评审人改派与历史签名不变。 | 未完成 · WP05-22、WP05-24 |
| `AC-PLM-FB02-042` | 日期影响样件窗口 | 未验证延期越过样件观察窗口时的修订及重评。 | 未完成 · WP05-22、WP05-24 |

先前 99 条中的 8 项仅有补卡提议，分别是 ITER TC-001、007、013、015、046、059、060、072。上表逐行列明建议归属及所需原件，均未登记为排期或已分派卡。TC-050 同时有具名接续卡和补卡提议。独立复核指出 TC-002、017、070 缺少子断言，已分别订正为未完成。原 99 条中 4 条完整覆盖、95 条未完成。加上工作簿 30 条，129 条中 4 条完整覆盖、125 条未完成。

## 跨卡及已采纳补充验收

- WP05-14 移交的 AC-REQ-007、AC-REQ-008 在本入口由 `Wp0518_candidate_keeps_exact_iteration_set_member_and_source_without_a_review_policy` 核对候选固定的 ITER、输入、需求集、成员和来源。上游 `Wp0514_frozen_ENG_baseline_and_candidate_retain_original_RBS_members_after_an_added_requirement` 补验冻结基线。AC-PLM-FB01-004 对双候选、双摘要和冻结的完整要求保留给 WP05-19、WP05-12。
- `DR-PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING::PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING-POS` 未完成。当前调用原 OA 送审、决定和撤回链做回归；完整正向映射、双摘要及准确绑定由 WP05-19、WP05-20 接续。
- `DR-PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING::PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING-NEG` 未完成。当前核缺策略、旧回执和暂停拒绝；完整错误映射、轮次、历史隔离和专业决定反例由 WP05-19、WP05-20 接续。
- 采用 `CP6-WP05-01-ACCEPTANCE-BASIS/1.2.0`。本卡观察 WB-01/02/04/05/08/10/11/14/15/16/18 中涉及本入口的授权、原键、来源、进度、暂停和改型约束。WB-03/06/07/09/12/13/17 的完整前置头、深链回游、时间/操作映射、旧轮、导出和评价未逐项交付，归 WP05-19/20/21。R1-01 至 R1-06 的完整 OA 映射归 WP05-19/20，实时回归数据见本轮记录。[已采纳清单](../WP01-01/adoption-v1.2/manifest.json) [适用观察义务](../../task-deliveries/WP05-01/supplements/review-r1/README.md)
- WP05-61 继续负责工程 Intake/Progress 及面向 CRM 的准确纠错。

## 批准工作簿的 30 条独立原 AC

批准单与工作簿的 SHA-256 相符，工作簿摘要为 `262f327165510b91753a50598d6e5b5b86972a47bf31aecfcc76fbc0bcc30b38`。下列编号、验收预期和必须证据分别定位到「受入・テスト」所列三个单元格。原表均标为 NOT_RUN，本轮只将实际运行的子场景计入观察。[批准单](</D:/CP6/docs/CP6_完整成果归档_20261009/完整成果/docs/originals/73/735eb6730e4b3da9__APR-CP6-PLM-ITER-001.md>)、[工作簿](</D:/CP6/docs/CP6_完整成果归档_20261009/完整成果/docs/originals/26/262f327165510b91__PLM-ITER-01_工程项目迭代与方案评审_詳細設計書_v0.1_REVIEW.xlsx>)

| 原编号 | 场景与原表单元格 | 原断言要点 | 本卡证据与剩余验收 | 状态与归属 |
|---|---|---|---|---|
| `AC-PLM-ITER-01-001` | 工程项目建档（B11 / N13 / N17） | 建立产品工程目标、责任、计划日期和里程碑。产品尚未解析时允许草稿，但必须标明待解析。 项目和首份目标修订同事务保存，不生成产品、工单或库存。 | 已验建档、事务编号及里程碑。待核未解析标识和产品、工单、库存零写集。 | 未完成 · 建议新补充卡（Main ITER 建档与 ERP 库存联合取证） |
| `AC-PLM-ITER-01-002` | 输入要求纳入迭代（B44 / N46 / N50） | 从PLM-REQ引用明确RequestId/Revision，逐项登记工程目标、验收条件和来源证据。 更高需求修订到达只标待复核。不得静默替换当前要求。 | 已验准确需求集、原成员和后继影响。逐项工程目标和满足性签署待验。 | 未完成 · WP05-15 |
| `AC-PLM-ITER-01-003` | 建立一轮工程迭代（B77 / N79 / N83） | 保存本轮目的、责任人、原技术基线、计划范围及前轮关系。编号不是工程修订号。 产生IterationId、输入清单和幂等回执。OA派发未完成时显示待派发。 | 已验独立编号与同键回执。前轮关系、OA 待派发及重放须联验。 | 未完成 · WP05-19、WP05-21 |
| `AC-PLM-ITER-01-004` | 新品无父基线（B110 / N112 / N116） | 初次新品允许ParentBaselineId为空，但OriginType=NEW_PRODUCT且解释原因。改型必须引用父基线。 未知不是已发布。新产品身份可以尚未解析，进入设计前完成相应来源核验。 | 已验新品原因及改型拒绝。设计前产品核验和获批 ECO 正例待验。 | 未完成 · WP05-11、WP05-26 |
| `AC-PLM-ITER-01-005` | 方案分支与比较（B143 / N145 / N149） | 同一迭代建立多个候选方案，保留父方案/父基线、差异、风险和选择理由。 各方案独立CandidateVersion，否决方案及附件不可被删除。 | 已验方案原版与修订回执。多分支风险、选择原因及否决附件保留待验。 | 未完成 · WP05-19 |
| `AC-PLM-ITER-01-006` | 技术对象精确引用（B176 / N178 / N182） | 方案引用图纸、BOM、工艺、配置的明确对象ID/修订/摘要及发生位置，不接受latest。 技术内容由ENG/PLM-DOC拥有。本册只维护引用与候选差异。 | 已验准确方案引用。所有技术对象的发生位置和拒收 latest 待验。 | 未完成 · WP05-11、WP05-19 |
| `AC-PLM-ITER-01-007` | 任务与交付物（B209 / N211 / N215） | 任务绑定迭代/方案、负责人、到期日及交付物条件，提交与确认分离。 Done须有交付物引用或经批准的无需实物说明。实验失败报告也可作为已提交交付物。 | 已验提交、独立确认和受控文档。免实物批准、任务与方案的完整关联合同待验。 | 未完成 · 建议新补充卡（Main ITER 任务交付豁免及方案关联） |
| `AC-PLM-ITER-01-008` | 里程碑与进度（B242 / N244 / N248） | 按已确认任务权重汇总工作完成率。里程碑另有验收证据及决定。 完成率不改变迭代/验证/发布状态。无有效权重显示不适用，不显示100%。 | 已验固定权重和独立专业结果。待验里程碑的独立决定与证据。 | 未完成 · 建议新补充卡（Main ITER 里程碑验收，VER/REL 提供状态原件） |
| `AC-PLM-ITER-01-009` | 开始设计与暂停（B275 / N277 / N281） | 启动前核对目标、输入、责任、日历范围。暂停保留原阶段并控制写命令。 暂停不删除任务和历史。恢复需复核输入与权限，不自动继续外部试制。 | 已验开始、暂停、恢复及 OA 未决。外部试制保持暂停及责任待验。 | 未完成 · WP05-23 |
| `AC-PLM-ITER-01-010` | 提交方案评审（B308 / N310 / N314） | 冻结本轮ReviewPackage，含输入修订、候选内容清单、差异、问题与验证策略。 评审绑定RevisionDigest和轮次，提交后不能原地修改送审包。 | 已验证缺策略拒绝。完整送审包的验证策略、问题、摘要与轮次待验。 | 未完成 · WP05-19 |
| `AC-PLM-ITER-01-011` | 评审意见与问题（B341 / N343 / N347） | 每条问题绑定评审轮次、对象/发生位置、阻塞级别、责任和闭环证据。 作者回复不等于问题关闭。评审人或授权代理确认，保留修改历史。 | 问题级授权、发生位置和关闭证据待验。 | 未完成 · WP05-20 |
| `AC-PLM-ITER-01-012` | 评审决定应用（B374 / N376 / N380） | 只接受经授权、绑定当前ReviewRound与摘要的决定。技术结论由PLM复核。 重复回调不重复迁移。撤回旧轮次的迟到通过不得解锁新版本。 | 已沿用批准与撤回原协议。授权决定、旧回调和技术结论的完整矩阵待验。 | 未完成 · WP05-20 |
| `AC-PLM-ITER-01-013` | 送审退回和再提交（B407 / N409 / N413） | 退回进入InDesign。记录原因并派生新的CandidateVersion。再次送审生成新轮次。 原评审包、意见及决定保持可查，不能清空失败痕迹。 | 已回读候选版本。退回到再送审的两个完整轮次待验。 | 未完成 · WP05-19、WP05-20 |
| `AC-PLM-ITER-01-014` | 验证计划交接（B440 / N442 / N446） | 将当前受审基线、逐项验收条件和目的交PLM-VER。请求与结果有独立状态。 只有真实VerificationPlanId回执才显示已建计划。202/超时不代表已验证。 | 本卡读技术状态。真实验证计划回执及超时接续待验。 | 未完成 · WP05-22 |
| `AC-PLM-ITER-01-015` | 验证证据读取（B473 / N475 / N479） | 聚合PLM-VER的实际受测基线、样件、原始结果引用、复测/复用评价。 只读投影。没有源报告、来源无权访问或引用不一致必须明确阻塞。 | 已验证模拟专业 FAIL 与缺证 UNKNOWN。实际计划、样件、复测证据的逐项聚合待验。 | 未完成 · WP05-22、WP05-24 |
| `AC-PLM-ITER-01-016` | 新版对旧验证影响（B506 / N508 / N512） | 候选内容改变后逐要求重新判断旧报告可复用、需复测或不适用。 旧PASS不自动成为新版PASS。复用只能引用PLM-VER已批准评估。 | 已验证输入版本隔离。逐要求复用或重测的专业批准原件待验。 | 未完成 · WP05-24 |
| `AC-PLM-ITER-01-017` | 形成迭代评价（B539 / N541 / N545） | 记录ADOPT/REJECT/CONTINUE/TERMINATE结果、选定方案、满足情况、理由及未决影响。 ADOPT需相容验证结论。REJECT可保留失败结果并进入结论关闭，不伪造通过。 | 四种评价与相容验证的批准结论待验。 | 未完成 · WP05-21、WP05-24 |
| `AC-PLM-ITER-01-018` | 关闭迭代（B572 / N574 / N578） | 按结果类型执行关闭矩阵，核对问题处置、责任移交、验证和外部执行未决清单。 Closed只表示本轮工程活动结案。不自动量产发布、不关闭ECO、不清除原失败。 | 已验任务完成仍在设计阶段。问题、移交和外部未决的关闭矩阵待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-019` | 派生后续迭代（B605 / N607 / N611） | 从已评价/关闭迭代建立后继，复制引用时区分来源快照与新工作草稿。 父子关联与新ID一起提交。不复制旧PASS/审批。重复派生请求返回同一后继。 | 后继 ID、父子原子关系及重复派生的原回执待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-020` | 并行修改与重定基线（B638 / N640 / N644） | 显示源对象变化，保留三方差异。在InDesign明确选择继续原版、受控合并或新迭代。 CAS冲突返回409/412。不以最后保存覆盖并行工作，不自动合并已发布内容。 | 已核双连接 CAS、原版本及准确差异。三方受控变更和衍生的选择待验。 | 未完成 · WP05-12、建议新补充卡（Main ITER 与工程来源的三方重定基线联验） |
| `AC-PLM-ITER-01-021` | 受控基线冻结交接（B671 / N673 / N677） | 向ENG-REV提交已通过评审的候选对象版本清单及请求键。验证前可先冻结受测技术基线，评价后需要变更则形成新候选/新请求。 收到匹配BaselineId和摘要才记录冻结。冻结与验证先后无循环前置，且均不产生试制或量产授权。 | 冻结请求、批准的完整技术清单和匹配回执待验。 | 未完成 · WP05-12 |
| `AC-PLM-ITER-01-022` | 发布进度只读关联（B704 / N706 / N710） | 迭代展示PLM-REL按目标工厂的接收/就绪/采用状态和源链接。 不在本册写Published/Ready。一个工厂成功不覆盖另一工厂失败。 | 逐工厂展示、实际采用及单一工厂失败的隔离待验。 | 未完成 · WP05-34、WP05-36 |
| `AC-PLM-ITER-01-023` | 工程变更上下文（B737 / N739 / N743） | 已受控产品的改型迭代绑定ECR/ECO。可提出影响，但处置由各业务Owner执行。 未授权变更不得将选定方案直接写到现有WO/PO/Demand或库存。 | 已验无权威 ECO 拒绝。实际 ECR/ECO 范围、工单采购需求及库存零写集待验。 | 未完成 · WP05-25、WP05-26 |
| `AC-PLM-ITER-01-024` | 租户与对象授权（B770 / N772 / N776） | 项目、方案、需求、文件与回执在每次读写重新检查Tenant/Site/对象和动作权限。 跨租户ID不泄漏标题、是否存在和附件地址。服务端阻止隐藏字段越权。 | 已验跨租户、逐项来源撤权及隐藏字段。全部文件、方案与回执的无泄露矩阵待验。 | 未完成 · WP05-19、建议新补充卡（Main ITER 与 FILE、需求来源逐出口授权联验） |
| `AC-PLM-ITER-01-025` | 并发与业务幂等（B803 / N805 / N809） | RequestKey、PayloadDigest、ConcurrencyToken与业务修订号分开。状态动作带前置版本。 同键同载荷返回原业务回执。同键异载荷拒绝，过期技术日志不允许业务重复创建。 | 已验准确原键、异载荷、CAS、明确回滚重试。技术日志过期后恢复同一原件待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-026` | 来源与审计时间线（B836 / N838 / N842） | 保存需求、基线、决策、任务变更、暂停、回调、关闭和更正的操作者及原因。 只追加，不提供清空历史。审计可见范围和业务读取权限一致。 | 原键与阶段版本均留证。跨暂停、回调、关闭和更正的完整授权时间线待验。 | 未完成 · WP05-20、WP05-21 |
| `AC-PLM-ITER-01-027` | 检索与受控导出（B869 / N871 / N875） | 工作台按权限、项目、阶段、负责人、阻塞、更新时间查找。导出当前授权视图。 过滤前做授权。导出保留ID/修订/导出时点与掩码，不输出文件密链。 | 已验授权后分页及撤权。负责人、阻塞条件与脱敏导出原件待验。 | 未完成 · 建议新补充卡（Main ITER 检索及受控导出） |
| `AC-PLM-ITER-01-028` | 取消与外部未决（B902 / N904 / N908） | 尚未执行迭代可取消。有关联试制/评审/基线请求时先取消/查询相应Owner状态。 结果不明保持待处置。不能仅设置Cancelled掩盖仍运行的试制或迟到授权。 | 已验恢复等待 OA 撤回回执。取消时的试制、评审和基线未决全组合待验。 | 未完成 · WP05-12、WP05-20、WP05-23 |
| `AC-PLM-ITER-01-029` | 已关闭内容更正（B935 / N937 / N941） | 结案后发现文字/引用错误，以追加更正记录说明原因、原值、新值及影响。 不改冻结技术内容。技术变化派生新迭代/ECO。更正不会抹除原结论。 | 关闭后追加更正、技术变更派生与旧结论保留待验。 | 未完成 · WP05-21、WP05-26 |
| `AC-PLM-ITER-01-030` | 输入缺失与历史接续（B968 / N970 / N974） | 旧产品/BOM无工程迭代证据时登记LegacyReference与缺证项，只读回查。 不补造过去的验证、迭代或批准。不将现有工程字段自动作为本册已实现。 | 已验缺产品旧行保留原件、准确历史来源和未知标记。仅旧 BOM 的证据登记与历史迁入待验。 | 未完成 · 建议新补充卡（Main ITER 与工程 BOM 历史来源接续） |

## 运行原件及复核交接

### R1 返工

接续候选 `16be7299` 和原卡的 8 项直接前置。WP05-26 继续负责真实批准 ECO 的改型正例。R1 复核覆盖工程项目、迭代与任务命令、影响评估、候选和送审的写入入口及其原键。开发席位只修改 ITER 与需求读取投影及对应验收文件。

| 复核项 | 修复与本轮组合用例 |
|---|---|
| 40001 | 项目、迭代和任务的 16 个动作、影响评估、候选创建与修订、送审、三个 Owner 的原键关闭均从原事务边界重试。仅在数据库明确返回 40001 时重新取主体、原键、权限、来源与 CAS。连续两次失败沿用 Owner 的 HTTP 503 `TECHNICAL_RETRY`，保留 SQLSTATE。其余授权失败与未知提交走原协议。`Wp0518_R1_all_project`、`Wp0518_R1_candidate_submit`、`Wp0518_R1_successor_only_unit` 分别在原回执落库处注入一次和连续两次冲突。`Wp0518_R1_real_HTTP` 核实际 API 错误码、UNKNOWN 原键及重提后的唯一项目编号。 |
| 旧行 | `Wp0518_R1_mixed_legacy_rows` 将正常迭代、未采用产品但可核实的历史登记、摘要失配及不可访问的来源混排。可读旧行显示缺产品、专业状态未知，保留历史字节。其他无法证明的行不占页额。写入口继续要求准确的项目产品。 |
| 影响与差异 | ITER 影响结果含当前输入、案例及撤回原件实际用过的动作。后继差异含前后两个版本的实际动作，单位按菜单键 `erp-uom-profile:query` 传给页面。初次影响、差异和评估后刷新每次检查结果，撤权事件清除已显示数据并使早先请求失效。`Wp0518_R1_successor_only_unit` 使用真实单位来源及撤权，页面组合覆盖后继独有单位与受控文档两类读权。 |
| 原 AC | 逐项核对批准单、原工作簿单元格、99 条原目录和未完成卡状态。129 条的覆盖与剩余归属见上表。 |

40001 既可能出现在业务写入，也可能由 PostgreSQL 在 COMMIT 处理延迟约束时返回。后者以原执行错误判定，清理错误不能覆盖已确定的回滚结果。`Wp0518_R1_real_HTTP` 走实际 MVC 提交。`Wp0518_R1_unknown_commit` 核对应答丢失与清理阶段冲突的组合。`Wp0518_R1_retry_rechecks` 在第一笔回滚后从独立连接撤销创建权限，第二笔应返回 403 并保留 UNKNOWN 原键。

R1 只运行 ITER、WP05-14、原候选与送审、共享来源观察的受影响定向测试，以及工程迭代页面 Vitest、vue-tsc 和 Vite。第一次 vue-tsc 发现影响面板的三个旧测试输入缺少逐结果读权，已补齐测试数据，保留接口必填约束。修正后定向复验冲突分支与类型检查。全量记录沿用原候选各自的树与原件。R1 的源码树、修复行号、用例结果、TRX 摘要、累计时间与席位状态见[返工执行回执](</D:/CP6-test-artifacts/WP05-18/exec-20261129T035834Z-r1/RECEIPT.md>)。

### R2 返工

候选 `f634ad5d3ad873795c49ab5a33f75e716e96868a`（树 `6f8daed4a3d2aac92c64b45743ce1829221878c2`）收口缺产品历史迭代的页面只读路径。降级行在登记原键前拦截写操作，持锁复核时再次核可写性，暂停迭代场景达到零命令、零原键。确定拒绝只清理本次匹配的原键，可重试、应答丢失或结果未知时保留原键。

本轮定向页面 51/51 项通过，其中 27 项为 R2 新增用例。`vue-tsc --build --force` 和 Vite 各执行一次，退出码均为 0。后端沿用 R1 归档证据，唯一一轮全量沿用 `16be7299` 原件。[R2 执行回执及验证摘要](</D:/CP6-test-artifacts/WP05-18/exec-20261129T054226Z-r2/RECEIPT.md>)

### 首轮候选原件

本轮外部目录为 `D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z`。各项执行文件均保留实际命令、精简 PATH、工具版本、工作树状态、掩码环境变量和 SHA-256。开发中先记录明确失败，再在最小相关组复测；其中一次测试夹具构建失败源于文件存储接口的实例化，已换成现有模拟内容存储。另一次开发夹具未能绑定 55471，已核实例未启动，换用同一授权范围内的新端口重测。最终整组仅对本地候选执行一次，业务来源标记 SIMULATED。

| 原件 | 复核内容 |
|---|---|
| [执行回执](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/RECEIPT.md>) | 本地最终提交/树、完整 diff 统计、全量结果和摘要、基线对照、累计时间与清理。提交产生的 SHA 和测试后生成的摘要附在同树回执。 |
| [开工核对](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/entry.json>)、[最终候选](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/candidate.json>) | 远端、席位、互斥资源、递归前置及本地候选。 |
| [定向 PostgreSQL](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/green-net/results.trx>)、[分页和最终授权](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/dev4-net/results.trx>)、[组件定向](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/picker-green/run.json>) | 开发时的 7/7、5/5 及 24/24。工作区包含未提交改动，树身份详见对应 run.json。 |
| [最终 .NET TRX](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-net/results.trx>)、[执行参数及摘要](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-net/run.json>)、[选组依据](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/filters.json>) | SDK 10.0.404、Release、PG18 回环隔离实例；本卡及 REQ、ENG、WF 回归；九项当前权限消费测试使用独立夹具，见 [权限 TRX](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-permission/results.trx>)。 |
| [全量 Vitest](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-web/run.json>)、[vue-tsc](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-type/run.json>)、[Vite 构建](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-vite/run.json>) | 同一候选验证，在 C 盘独立快照内复用 npm ci 的已锁依赖。 |

交付时保留本地任务分支与 DEV-2 给总控独立复核。真实 ECO、VER、产线环境及远端采用状态各由后续责任方验收。

## 总控独立复核

| 轮次 | 候选 | 结论 | 原件 |
|---|---|---|---|
| R1 | `16be7299` | FAIL，退回 40001 整笔重试、旧历史行隔离、影响及差异读权、30 条工作簿原 AC 的出处和断言。 | [R1 复核](</D:/CP6-test-artifacts/WP05-18/coord-verify-20261129T033035Z/COORD-VERIFY.md>) |
| R2 | `eeeabec4` | FAIL，四项中三项闭合，仍有缺产品历史行从页面暂停迭代时发出写命令并登记原键。定向 PostgreSQL 中 WP05-18 43/43、WP05-14 49/49、首轮 40001 原场景 1/1。 | [R2 复核及 TRX](</D:/CP6-test-artifacts/WP05-18/coord-verify-r2-20261129T045949Z/COORD-VERIFY.md>) |
| R3 | `f634ad5d` | PASS，总控直接审阅页面和用例的增量，核对只读拦截、持锁复核和匹配原键清理，复用执行侧 R2 页面 51/51、类型检查和构建。 | [R3 总控结论](</D:/CP6-test-artifacts/WP05-18/coord-verify-r3-commander-20261129/COORD-VERIFY.md>) |

## 同 PR 台账登记

产品候选和 WP05-18 卡级 DONE 在同一个 PR 登记。台账分支从候选 `f634ad5d` 无冲突合并远端基线 `249b7f295d7184d0fe57137872221a01d4fd7fc3`，本地合并提交为 `2b7c7e7c93f4ec7b2992a84635de7c01ee9e5563`。[PR #1349](https://github.com/GTX537/CP6/pull/1349)

台账的 `source_sha` 与 `remote_main_sha` 固定同一个待核包含的产品候选祖先。卡级 DONE 在 PR 合入受保护 `main` 并核对远端包含产品候选和本次台账提交后生效，实际合并 SHA 以 PR 回执为准。各轮验证对应其记录的候选树，合并后的产品冒烟及远端采用留待合入后核对。WP05-18 无数据库迁移。

PLM-ITER-01 保持开放。99 条目录原场景中 4 条有隔离 PostgreSQL 与适用页面的 SIMULATED PASS 原件，95 条为 NOT_RUN。批准工作簿恢复的 30 条原 AC 以本报告的单元格出处逐项核对，均为 NOT_RUN。两条持久 OA 必需修订验收均为 NOT_RUN，由 WP05-19、WP05-20 接续。真实批准 ECO 改型正例接续 WP05-26，工程 Intake/Progress 接续 WP05-61。完整组合以[逐条验收出口](#原验收及修订剩余出口)为准。

125 条待验原场景中，111 条对应 17 张具名接续卡。仅有补充卡提议的 14 条包含原先点名的 8 条，等待总控统一授权。当前按下表临时关联最接近的未完成卡，补充卡立卡后改挂。已有具名卡的 4 条另含补充提议，原接续责任按逐条出口记录。

| 临时关联卡 | 原编号 | 关联依据 |
|---|---|---|
| WP05-11 | `TC-PLM-ITER-01-007` | 新品进入设计前的真实产品来源和准确版本核对。 |
| WP05-19 | `TC-PLM-ITER-01-013`、`AC-PLM-ITER-01-007` | 任务与方案、交付物和准确来源的关联。免实物批准需权威原件。 |
| WP05-21 | `TC-PLM-ITER-01-015`、`TC-PLM-ITER-01-072`、`AC-PLM-ITER-01-008`、`AC-PLM-ITER-01-027` | 独立里程碑决定、受控归档和按权导出，接续迭代评价及终态证据。 |
| WP05-23 | `TC-PLM-ITER-01-001`、`TC-PLM-ITER-01-002`、`TC-PLM-ITER-01-046`、`AC-PLM-ITER-01-001` | 使用真实执行链核对建档、拒绝及越域字段场景的工单与相关 Owner 零写集。 |
| WP05-41 | `TC-PLM-ITER-01-059`、`TC-PLM-ITER-01-060`、`AC-PLM-ITER-01-030` | 旧产品、BOM 和缺失评审的历史原件回读及接续。 |

## 有效时间与预算

| 执行轮次 | 有效时间 | 秒数 | 原件 |
|---|---|---:|---|
| 首轮 | 2 小时 1 分 10 秒 | 7270 | [首轮回执](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/RECEIPT.md>) |
| R1 返工 | 57 分 53 秒 | 3473 | [R1 回执](</D:/CP6-test-artifacts/WP05-18/exec-20261129T035834Z-r1/RECEIPT.md>) |
| R2 返工 | 13 分 48 秒 | 828 | [R2 回执](</D:/CP6-test-artifacts/WP05-18/exec-20261129T054226Z-r2/RECEIPT.md>) |
| 合计 | 3 小时 12 分 51 秒 | 11571 | [累计回执](</D:/CP6-test-artifacts/WP05-18/rework-r2-dispatch-20261129/codex-last.txt>) |

逐轮按回执秒数取整。L 预算 28800 秒，强制拆分线 43200 秒，预算余量 17229 秒，新增拆分 0。计入后计划累计 482722.051 秒，登记关闭卡 85 张。DEV-2 保留在 `codex/wp05-18` 供总控处理 PR #1349。
