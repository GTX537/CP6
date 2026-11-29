# WP05-18 工程项目、迭代输入与任务确认

## 开工记录

总控派工，Main 线借用已绑定 CP6 的 DEV-2。分支 `codex/wp05-18`，基线 `546c3b22ddbe1753509ac14d9498474f48703162`。开工时远端同名分支、同分支 PR 和同卡开放 PR 均为空。DEV-1 登记 WP05-09，其 engineering-bom、ProductMaterial、ProductService 与本卡 engineering-iteration、FormSubmissionService、ApprovalDispatcher 资源无交集。

台账中 S01-02、S02-00、WP02-10、WP02-13、WP02-16、WP05-01、WP05-03、WP05-14 及其递归前置、拆分余卡均为 DONE。WP05-26 为 PLANNED，改型在批准 ECO 和准确父基线可用前拒绝，正向接入归 WP05-26 与 ITER 联验。

本卡通过原项目、里程碑、迭代、输入、计划版和任务入口建立及修改记录，保存准确来源和候选引用。验收覆盖同键重放、独立版本、权重与技术验证分别显示、Blocked 保留、零分母、跨 Owner 字段拒绝、独立交付确认与送审隔离。PLM-ITER-01 目录列 72 条 ITER TC、15 条 FB01、12 条 FB02，以及无法恢复的历史 30 条 AC。候选评审包、决定应用、评价关闭分别接续 WP05-19/20/21；涉及 VER、REL、ECM 的结果需对应 Owner 的实际证据。逐项映射见下文。

## 实现前确定的不变量

1. 在可信租户、当前主体和已授权对象内，同一原操作、同载荷只产生一个编号、一份版本、一份原回执及审计。异载荷冲突、过期 CAS、越权和未知提交均保留可核对的原状态。PostgreSQL `40001` 由整笔事务重试，不转译为业务结论。
2. 每次写入均在原 Owner 事务与最终授权检查内执行。读取当前版、历史版、列表、来源及原操作时逐项核对象、动作和字段。页面展示的数据受其全部读取权限约束，权限版本变化立即清除私有数据，并丢弃迟到响应。
3. 项目激活与迭代开始、恢复均核当前有效负责人、成员、场地、日期、里程碑和适用输入。恢复时还须核原 Owner 的未决外部请求，仅有可证明安全的当前事实才解除暂停；拒绝时保留 HELD、版本和原键。
4. 需求输入和工程候选使用准确 Owner、对象、版本和摘要。输入采用与计划调整独立追加 InputVersion 和 PlanVersion，历史原件可回读。改型须经真实批准 ECO 和准确父基线；禁止客户端写 BOM、库存或指定技术结论。
5. 计划以准确十进制非取消任务权重为分母，Blocked、Submitted 仍计入。分子只计授权确认完成的任务，零分母返回空值并显示未知。改变计划权重或范围产生新计划版，执行状态不改变固定权重。
6. 只有当前指定且独立的授权确认人可确认 Submitted 任务；最终决定点核可读可用的准确交付原件及成员。完成只推进任务工作率。技术验证、用途许可各自保持其 Owner 的事实，缺证据显示未知。
7. 送审要求当前迭代可送审、固定输入/候选和显式的自批隔离策略。配置缺失、漂移、暂停或越权时不产生轮次或派发。沿用既有 OA 持久提交、原命令与 CAS 语义。

## 验证约束

开发阶段只运行定向用例。最终候选按卡执行一次受影响 .NET 回归及前端全量，使用 PostgreSQL 18 回环隔离夹具和 SIMULATED 数据，端口限定 55471–55479。原件存放在本卡 `exec-<UTC>` 目录，记录命令、工具版本、候选树、计数和摘要。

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

[原始追踪目录](../../assessments/20261011/catalogs/engineering-oa.json)登记 72 条 ITER 及 27 条共享断言。下表使用目录原 ID，所列用例片段可以在同树 TRX 或 Vitest 原件中检索。“覆盖”行仅在执行回执确认该用例通过时成立。“未完成”包括已有局部验证、尚未跑全原组合的情形。所有具名接续卡均已在开工基线上核对为 PLANNED。建议新补充卡仅记录缺口归属，未更改卡定义或台账。

| 原编号 | 原场景 | 本卡观察与缺口 | 结果 / 接续 |
|---|---|---|---|
| `TC-PLM-ITER-01-001` | 工程项目建档 / 正常与留证 | 项目、编号及首版原件同事务，缺来源以未选产品呈现；未单独枚举跨域零写集。 | 未完成 · 建议新补充卡（Main ITER 建档跨域写集） |
| `TC-PLM-ITER-01-002` | 空项目未填负责人即激活 | `Wp0518_draft_without_owner` 核负责人为空、422 OWNER_REQUIRED、草稿和原键未改。 | 覆盖 |
| `TC-PLM-ITER-01-003` | 输入要求纳入迭代 / 正常与留证 | `Wp0518_candidate_keeps` 与 `RequirementImpact_actual_FLOW` 核源、原成员、集、输入和显式后继；逐条工程目标采用与签署仍待联验。 | 未完成 · WP05-15 |
| `TC-PLM-ITER-01-004` | 客户需求由R1变为R2 | `RequirementImpact_actual_FLOW` 保留原采用；尚缺送审中收到 R2 后原包逐字核对。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-005` | 建立一轮工程迭代 / 正常与留证 | `Wp0518_change_requires` 与 `Wp0518_concurrent_iteration` 核业务号、理由、准确输入和原回执；创建后的 OA 派发状态另验。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-006` | 相同请求重复建迭代 | `Wp0518_change_requires` 对同一迭代键重放取得同一 ID、版本和摘要，序列未多取；`Wp0518_concurrent_iteration` 以独立连接重查原键。 | 覆盖 |
| `TC-PLM-ITER-01-007` | 新品无父基线 / 正常与留证 | `EngineeringIteration_changed_project_site` 与 `Wp0518_change_requires` 覆盖新品解释和改型拒绝；已发布状态及设计前未解析产品的专门判据尚缺。 | 未完成 · 建议新补充卡（Main ITER 新品来源解析） |
| `TC-PLM-ITER-01-008` | 改型缺父基线 | `EngineeringIteration_changed_project_site` 拒缺父基线，完整但无真实 ECO 的请求也拒绝；既有合同返回 503 ENGINEERING_PARENT_CHANGE_OWNER_REQUIRED，原提案指定 422 BASELINE_REQUIRED。 | 未完成 · WP05-26 |
| `TC-PLM-ITER-01-009` | 方案分支与比较 / 正常与留证 | `IterationCandidate_multiple_native_candidates` 核独立候选、父项和差异；否决后的附件保全未贯通。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-010` | 否决方案被新方案覆盖 | 未构造 A 已否决、B 新建后同时回读失败证据及理由。 | 未完成 · WP05-19、WP05-20 |
| `TC-PLM-ITER-01-011` | 技术对象精确引用 / 正常与留证 | `IterationCandidate_native_source_drift` 验证准确候选引用和 occurrence；图纸、BOM、工艺与配置四种技术源的完整实例待联验。 | 未完成 · WP05-19、WP05-11 |
| `TC-PLM-ITER-01-012` | 引用latest图纸 | 候选验证沿准确 Ref 合同；未以值 latest 的文档经送审入口核原指定 422 和零轮次。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-013` | 任务与交付物 / 正常与留证 | `EngineeringIteration_independent_task_confirmation` 验证原件、独立确认、退回及失败报告与完成可并存；免实物批准的权威/版本未接入。 | 未完成 · 建议新补充卡（Main ITER 任务交付豁免） |
| `TC-PLM-ITER-01-014` | 任务100%但试验失败 | 确认后工作率 100% 和模拟专业 FAIL 同时可见；真实 ADOPT 阻断以及其 409 错误码待实测。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-015` | 里程碑与进度 / 正常与留证 | `Wp0518_fixed_plan` 和独立确认覆盖权重、阻塞、取消及零分母；里程碑独立验收证据与决定尚未执行。 | 未完成 · 建议新补充卡（Main ITER 里程碑验收决定） |
| `TC-PLM-ITER-01-016` | 所有任务取消/权重分母0 | `Wp0518_fixed_plan` 验证全取消时 Percent 为空且保留 IN_DESIGN；组件验证工作进度显示破折号。 | 覆盖 |
| `TC-PLM-ITER-01-017` | 开始设计与暂停 / 正常与留证 | `EngineeringIteration_exact_approved_input`、`Wp0518_resume_rechecks` 和 `Wp0518_resume_waits` 核启动、暂停、原阶段、当前来源与外部回执。 | 覆盖 |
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
| `TC-PLM-ITER-01-046` | ITER试图越域写库存 | 实际 Program POST 对 stockQty、woMaterials、bom 返回 400，原键 UNKNOWN；原提案 PATCH / 422 及库存、WO 写集对照尚缺。 | 未完成 · 建议新补充卡（Main ITER 越域字段外部合同核对） |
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
| `TC-PLM-ITER-01-059` | 输入缺失与历史接续 / 正常与留证 | `EngineeringLegacy_HTTP_records` 与 `Wp0518_change_requires` 保留旧档原件和缺证项，ITER 本轮只采用准确 Ref；历史 BOM 缺证场景未单独运行。 | 未完成 · 建议新补充卡（Main 工程历史 BOM 接续） |
| `TC-PLM-ITER-01-060` | 旧产品没有历史评审 | 测试由登记的历史出处生成新工程活动，验证未知；仅旧 Product 行与历史导入审阅的完整专例未运行。 | 未完成 · 建议新补充卡（Main 工程历史审阅） |
| `TC-PLM-ITER-01-061` | 并发新建不同迭代号 | `Wp0518_concurrent_iteration` 以两个 PostgreSQL 连接、同项目不同键分别建迭代，核两个 ID、序号和原键。 | 覆盖 |
| `TC-PLM-ITER-01-062` | 幂等记录技术清理后重放 | 未在技术投递去重日志实际到期后验证创建映射。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-063` | 相同幂等键不同租户 | `Wp0518_same_iteration_key_in_two_tenants` 用两个合法租户同一 OperationId 建迭代，各自只取本租户原回执，跨租户对象读取拒绝。 | 覆盖 |
| `TC-PLM-ITER-01-064` | 没有审批配置 | `Wp0518_candidate_keeps` 用不存在的真实策略引用提交，原轮次为空；运行错误为 ITERATION_REVIEW_POLICY_UNAVAILABLE，原提案为 POLICY_REQUIRED。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-065` | CONTINUE无后续负责人 | 未以空交接责任提交 CONTINUE。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-066` | 源证据撤销或不可达 | 当前证据不可读时可保持技术未知；专业报告作废、保留时间与实际 ADOPT 阻断待验。 | 未完成 · WP05-24、WP05-21 |
| `TC-PLM-ITER-01-067` | 导出完成后权限撤销 | 未建立导出 Job 后撤权并验证重新下载。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-068` | BOM结构同物料不同位置 | `IterationCandidate_native_source_drift` 保留相同类型的两个 occurrence；同一 BOM Item 的两个具体位置与差异须由准确 BOM 实例验证。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-069` | OA派发失败 | `IterationReview_actual_C02_TLS_submission_intake_lost_ack` 核送审后原键恢复；创建迭代时派发超时及 DispatchPending 原例待核。 | 未完成 · WP05-19 |
| `TC-PLM-ITER-01-070` | 工作权重范围变更 | `Wp0518_fixed_plan` 核 3/1 改为 3/2，回读原分母和计划版；工作态变化时技术投影保持 UNKNOWN。 | 覆盖 |
| `TC-PLM-ITER-01-071` | 迭代终止后新回调 | 未投递取消后的 VER 成功回调并核迟到处置。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-072` | 软删除含子对象项目 | 已有子对象和审计的项目删除/归档入口及权限原例未运行。 | 未完成 · 建议新补充卡（Main ITER 项目归档） |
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

## 跨卡及已采纳补充验收

- WP05-14 移交的 AC-REQ-007、AC-REQ-008 在本入口由 `Wp0518_candidate_keeps_exact_iteration_set_member_and_source_without_a_review_policy` 核对候选固定的 ITER、输入、需求集、成员和来源。上游 `Wp0514_frozen_ENG_baseline_and_candidate_retain_original_RBS_members_after_an_added_requirement` 补验冻结基线。AC-PLM-FB01-004 对双候选、双摘要和冻结的完整要求保留给 WP05-19、WP05-12。
- `DR-PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING::PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING-POS` 未完成。当前调用原 OA 送审、决定和撤回链做回归；完整正向映射、双摘要及准确绑定由 WP05-19、WP05-20 接续。
- `DR-PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING::PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING-NEG` 未完成。当前核缺策略、旧回执和暂停拒绝；完整错误映射、轮次、历史隔离和专业决定反例由 WP05-19、WP05-20 接续。
- 采用 `CP6-WP05-01-ACCEPTANCE-BASIS/1.2.0`。本卡观察 WB-01/02/04/05/08/10/11/14/15/16/18 中涉及本入口的授权、原键、来源、进度、暂停和改型约束。WB-03/06/07/09/12/13/17 的完整前置头、深链回游、时间/操作映射、旧轮、导出和评价未逐项交付，归 WP05-19/20/21。R1-01 至 R1-06 的完整 OA 映射归 WP05-19/20，实时回归数据见本轮记录。[已采纳清单](../WP01-01/adoption-v1.2/manifest.json) [适用观察义务](../../task-deliveries/WP05-01/supplements/review-r1/README.md)
- 历史 30 条独立 AC 仍为 `NOT_INVENTORIED`，原编号及原断言不可恢复。没有依据逐条命名或映射。建议新补充卡由 Main 验收治理追索有出处的旧原件，并保持与已恢复 99 条的独立记账。WP05-61 工程 Intake/Progress 及面向 CRM 的准确纠错仍由其本卡执行。

## 运行原件及复核交接

本轮外部目录为 `D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z`。各项执行文件均保留实际命令、精简 PATH、工具版本、工作树状态、掩码环境变量和 SHA-256。开发中先记录明确失败，再在最小相关组复测；其中一次测试夹具构建失败源于文件存储接口的实例化，已换成现有模拟内容存储。另一次开发夹具未能绑定 55471，已核实例未启动，换用同一授权范围内的新端口重测。最终整组仅对本地候选执行一次，业务来源标记 SIMULATED。

| 原件 | 复核内容 |
|---|---|
| [执行回执](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/RECEIPT.md>) | 本地最终提交/树、完整 diff 统计、全量结果和摘要、基线对照、累计时间与清理。提交产生的 SHA 和测试后生成的摘要附在同树回执。 |
| [开工核对](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/entry.json>)、[最终候选](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/candidate.json>) | 远端、席位、互斥资源、递归前置及本地候选。 |
| [定向 PostgreSQL](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/green-net/results.trx>)、[分页和最终授权](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/dev4-net/results.trx>)、[组件定向](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/picker-green/run.json>) | 开发时的 7/7、5/5 及 24/24。工作区包含未提交改动，树身份详见对应 run.json。 |
| [最终 .NET TRX](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-net/results.trx>)、[执行参数及摘要](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-net/run.json>)、[选组依据](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/filters.json>) | SDK 10.0.404、Release、PG18 回环隔离实例；本卡及 REQ、ENG、WF 回归；九项当前权限消费测试使用独立夹具，见 [权限 TRX](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-permission/results.trx>)。 |
| [全量 Vitest](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-web/run.json>)、[vue-tsc](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-type/run.json>)、[Vite 构建](</D:/CP6-test-artifacts/WP05-18/exec-20261129T012829977Z/final-vite/run.json>) | 同一候选验证，在 C 盘独立快照内复用 npm ci 的已锁依赖。 |

交付时保留本地任务分支与 DEV-2 给总控独立复核。真实 ECO、VER、产线环境及远端采用状态各由后续责任方验收。
