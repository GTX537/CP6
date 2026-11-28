# WP05-14 需求集批准、冲突裁决与后继影响

Main 线 DEV-1，分支 `codex/wp05-14`，起点 `30519cafd23f85737a1b764b42e3e1245d39addd`（#1343）。目标为 PLM-REQ-01 的需求定义批准、适用边界裁决和采用链。专业满足性、冻结和制造许可各由本领域 Owner 作决定。

## 开工与交付边界

开工前按远端 main 核对 S01-02、S02-00、WP02-10、WP02-13、WP05-13、WP12-06、WP12-07。递归含拆分子卡共 41 项，均为 DONE。Main 已采用 WP05-13 与 WP05-60。原远端同卡分支和 PR 查询为空。DEV-1 由 CP6-EXEC 登记，外部中断后在同席位 resume。互斥资源为 `Main:engineering-requirements`、`ProductService.cs` 和 `ApprovalDispatcher.cs`，与 CRM WP03-19 无重叠。递归清单、基线、远端和资源记录见 [开工原件](</D:/CP6-test-artifacts/WP05-14/exec-20261128T065055287Z/entry.json>) 和 [恢复核对](</D:/CP6-test-artifacts/WP05-14/exec-20261128T065055287Z/resume.json>)。

- 送审与批准。沿用需求集页面、原操作 API、OA 收件、专业任务、签署和 Owner 应用。冻结集合原件、成员与来源准确版本、解释依据、评价输入摘要、判据、必需缺项和独立的说明性待办。经显式选择的缺项包可退回。正签和应用复核必需范围、当前来源、影响评估、权限及原专业规则。
- 冲突与排除。原来源条款限定客户、产品、配置、期限、必要性和豁免条件。经当前来源确认和冲突裁决授权后，两个互斥客户范围可分别保留双方条款。先前已解决的准确范围分离可支持显式排除全部可选且允许来源决定的成员。ECM／DEV 读取专业 Owner 的准确版本、摘要和所裁决的双方来源，重核当前资格。活动 DEV 始终保留原需求集的冲突义务。
- 后继与撤销。按条保留判据、澄清、分解、关系和 WP05-60 的原 `REVIEW_REQUIRED` 记录。沿用已有实际 ITER 后继评估及晚到采用。专业采用方在同一事务登记准确意图，回复匹配原采用版、用途、原键和候选版，未接收、阻塞、保留和准备采用分别展示。对已批准的历史版可发起处置申请，ITER 在独立收件表记录原件。旧采用、执行状态和原专业结果继续沿原链回读。
- 数据与授权。前滚迁移 `20261128100000_RequirementImpactDispatchV1` 增加需求集交接原件和 ITER 撤销申请收件，以租户、准确版本、原操作和摘要约束写入。旧包、原键和摘要保留原规范字节。商业来源沿原销售行与计划确认复核准许的字段。CRM ACT 附件实际采用为 `UNPROVEN_G03`，WP03-19 已完成；工程来源快照联验由 WP03-20 接续，真实 Guard 与跨仓链路沿 WP14 验收。

## 原卡验收与自动化

| 原卡出口 | 实际执行用例 |
| --- | --- |
| 正向，批准后回读准确成员、来源、判据、签署和原键 | `Wp0514_frozen_members_criteria_and_signatures_recover_original_without_ENG_or_REL_effect`、`RequirementSetReview_actual_Program_HTTP_professional_votes_exact_approval_and_read_only_recovery` |
| 正向，范围分离可追溯且保留双方原文 | `Wp0514_two_customer_scopes_preserve_both_originals_and_only_exclude_after_exact_disjoint_decision`、`RequirementConflict_disjoint_customers_need_real_source_decision_then_professional_submission_and_keep_originals` |
| 反向，审批与 ENG 冻结、REL／制造资格分别决定 | `Wp0514_frozen_members_criteria_and_signatures_recover_original_without_ENG_or_REL_effect`、`EngineeringBaseline_unapplied_review_and_wrong_technical_review_bindings_are_rejected_without_partial_baseline` |
| 反向，阻止删去必需／不利项、复用旧签署 | `Wp0514_new_required_scope_after_FLOW_decision_rejects_owner_application_preserving_signed_original`、`RequirementSet_missing_approval_exclusion_omission_and_conflict_never_pass_submission`、`RequirementExclusion_cannot_hide_current_or_ancestral_conflicts_by_marking_a_member_optional` |
| 已解决冲突和专业决定的范围 | `Wp0514_professional_outcome_binds_exact_scope_sources_and_current_ECM_or_limited_DEV`、`Wp0514_authorized_DEV_applies_only_to_bound_activity_and_keeps_both_required_originals` |
| 来源、并发、最终门和跨租户 | `Wp0514_native_sales_confirmation_qualifies_only_selected_line_fields_and_current_source`、`Wp0514_submission_waits_for_source_writer_and_rechecks_at_final_gate`、`Wp0514_approval_waits_for_source_writer_and_preserves_frozen_package`、`RequirementImpact_current_permissions_hidden_consumer_and_coverage_CAS_fail_without_disclosing_partial_zero` |
| WP05-60 原条款重评及准确引用 | `Wp0514_set_successor_reuses_exact_M03_clause_review_and_preserves_unaffected_criterion` |
| 前滚、原键恢复及收件原子性 | `Wp0514_forward_migration_preserves_REQ_bytes_original_operation_and_current_authorization`、`Wp0514_successor_and_approved_original_withdrawal_enlist_exact_ITER_VER_and_active_WO_receipts_atomically` |

原件采用 SIMULATED 场景。Main 的销售原件、REQ、ITER、审批、权限、事务与 PostgreSQL 均走原 Owner。ECM／DEV 和外部 VER／WO 的专业端使用模拟参与方。专业端上线采用分别由 WP05-25～28（ECM）、WP05-29～30（DEV）、WP05-22／24（VER）和 WP05-23（试制执行）接续。跨仓真实附件与下游采用单独计证。

## PLM-REQ-01 原 AC 逐条出口

“本候选”指对应自动化在本候选的场景范围，运行结果、用例全名及 TRX 见回执。接续行记录本卡未运行的专业场景。完整原断言见 [原 AC 目录](../../assessments/20261011/catalogs/engineering-oa.json)。

| 原 AC | 本候选用例或接续卡 | 覆盖范围与接续理由 |
| --- | --- | --- |
| AC-PLM-PG03-A001 | 本候选 `EngineeringRequirement_wp0513_reply_is_fixed_to_an_earlier_question_and_old_source` | 原问题与答复分别保留。真实 CRM 客户答复与工程来源快照由 WP03-20 和相应商业来源 Owner 联验。 |
| AC-PLM-PG03-A002 | 本候选 `EngineeringRequirement_wp0513_reply_is_fixed_to_an_earlier_question_and_old_source` | 原问题与答复分别保留。真实 CRM 客户答复与工程来源快照由 WP03-20 和相应商业来源 Owner 联验。 |
| AC-PLM-PG03-A003 | 本候选 `EngineeringRequirement_wp0513_per_clause_coverage_keeps_disjoint_children_and_holes` | 按父条款核对子项与未覆盖范围。 |
| AC-PLM-PG03-A004 | 本候选 `EngineeringRequirement_wp0513_per_clause_coverage_keeps_disjoint_children_and_holes` | 按父条款核对子项与未覆盖范围。 |
| AC-PLM-PG03-A005 | 本候选 `Wp0514_frozen_members_criteria_and_signatures_recover_original_without_ENG_or_REL_effect` | 实际 FLOW 两人签署，Owner 应用准确原集合，成员、判据、签署依据可回读。可用于需求定义，另需工程冻结与许可。 |
| AC-PLM-PG03-A006 | 本候选 `Wp0514_frozen_open_items_reach_real_FLOW_for_return_and_cannot_be_signed_as_approved` | 必需单位缺项随原件送审，只允许退回。缺项与原签署不能被筛选或改名消去。 |
| AC-PLM-PG03-A007 | 接续 WP05-15 | 对指定需求集和目标汇总准确专业证据，固定满足性签署范围与证据版。 |
| AC-PLM-PG03-A008 | 接续 WP05-15 | 签署门在报告齐全时仍保留专业 FAIL、未满足及提交任务完成的分立状态。 |
| AC-PLM-FB01-001 | 接续 WP05-23，许可事实取 WP05-32 | H42 分列计划、试制申请和 REL 许可。只有计划时，WP05-23 的最终准入不发出 MES 根工单请求。 |
| AC-PLM-FB01-002 | 接续 WP05-24 | H53 的逐要求适用性由 VER 给出 REUSE、RETEST 或 N/A，只有基线变化通知时保留待评。 |
| AC-PLM-FB01-003 | 接续 WP05-23，联验 WP05-22、WP05-24、WP05-32 | 试制 Owner 贯通 H42/H43/H44/H46 的原申请、许可和根子执行关联。真实投产取执行 Owner，受测对象及专业结果分别取 VER。 |
| AC-PLM-FB01-004 | 接续 WP05-12，输入取 WP05-18、WP05-19 | 冻结清单核对方案和双摘要，联查源包、原要求、需求集及 ITER 精确送审输入的独立引用。 |
| AC-PLM-FB01-005 | 接续 WP05-19 | 在审包固定原来源和输入版，新的来源变化可查，采用后继走显式修订。 |
| AC-PLM-FB01-006 | 接续 WP05-12 | 冻结门核双候选双摘要的声明语义，旧通用摘要保留待核而无冻结资格。 |
| AC-PLM-FB01-007 | 接续 WP05-15 | REQ 汇总分开显示任务提交、证据充分、VER 专业 FAIL 与需求未满足。 |
| AC-PLM-FB01-008 | 接续 WP05-15，联验 WP05-20 | 整体满足性保留强制失败和复测责任。迭代采用在本 Owner 门复核相同硬约束。 |
| AC-PLM-FB01-009 | 接续 WP05-15 | 逐目标区分有依据的 N/A 与报告缺证，汇总保留两类原状态。 |
| AC-PLM-PG04-A001 | 本候选 `EngineeringRequirement_wp0513_exact_doc_original_http_and_current_disclosure` | 按正确来源条款回读原件，核对同名后继和当前授权。销售确认行另见本卡商业来源用例。 |
| AC-PLM-PG04-A002 | 本候选 `EngineeringRequirement_wp0513_exact_doc_original_http_and_current_disclosure` | 按正确来源条款回读原件，核对同名后继和当前授权。销售确认行另见本卡商业来源用例。 |
| AC-PLM-PG04-A003 | 本候选 `EngineeringRequirement_wp0513_per_clause_coverage_keeps_disjoint_children_and_holes` | 按父条款核对子项与未覆盖范围。 |
| AC-PLM-PG04-A004 | 本候选 `EngineeringRequirement_relations_reject_historical_self_proof_and_retain_uncovered_clauses` | 拒绝把循环关系计入覆盖，保留其余有效条款。 |
| AC-PLM-PG04-A005 | 本候选 `EngineeringRequirement_exact_criteria_keep_unknown_units_and_endpoints_without_guessing` | 逐项保存原方法、条件、定量端点与定性依据。实际验证设计与执行由 WP05-22／24 接续。 |
| AC-PLM-PG04-A006 | 本候选 `RequirementEvaluation_unknown_boundary_native_unit_precision_and_disabled_base_fail_closed` | 缺单位、未知边界与不可用基准阻止评价。 |
| AC-PLM-PG04-A007 | 本候选 `RequirementEvaluation_independent_fixed_approval_original_replay_and_new_draft_preserve_prior_approval`、`RequirementEvaluation_unknown_boundary_native_unit_precision_and_disabled_base_fail_closed` | 两名独立专业人员对准确送审原件投票，回读原包、批准和历史版，用途为 DEFINITION_ONLY。定量判据只有在单位和端点依据齐备后进入批准。 |
| AC-PLM-PG04-A008 | 本候选部分覆盖 `Wp0514_device_resolution_in_method_does_not_supply_missing_source_precision`；接续 WP05-22、WP05-24 | 模拟测力仪的方法说明含 0.1 N，来源精度留空时须补精度，送审被拒，端点和原件保留。尚未运行操作者将设备默认值手工填作来源精度后对具体仪器证据的追溯，由验证计划和专业评价接续。 |
| AC-PLM-PG04-A009 | 本候选 `RequirementConflict_overlap_rejects_fake_separation_and_forbidden_deviation_but_retains_ecm_pending`、`Wp0514_two_customer_scopes_preserve_both_originals_and_only_exclude_after_exact_disjoint_decision` | 实际登记的交集为 OVERLAP，伪分离和禁止的偏离均被拒绝，原要求与条款保留。另对准确客户范围分离及其排除边界执行裁决。 |
| AC-PLM-PG04-A010 | 本候选 `RequirementConflict_unknown_scope_or_distinct_namespaces_never_prove_separation_or_allow_deviation`、`RequirementConflict_disjoint_customers_need_real_source_decision_then_professional_submission_and_keep_originals` | 不同标识体系保留 UNKNOWN，伪分离命令被拒。同一体系的不同客户产生 DISJOINT，经有效的来源裁决后可送审，两方成员和原来源可回读。 |
| AC-PLM-PG04-A011 | 本候选 `Wp0514_two_customer_scopes_preserve_both_originals_and_only_exclude_after_exact_disjoint_decision` | 两客户各形成可追溯的需求集。先在原版裁决真实交集，再在同一范围保留原成员并批准可选条款排除。 |
| AC-PLM-PG04-A012 | 本候选 `RequirementConflict_overlap_rejects_fake_separation_and_forbidden_deviation_but_retains_ecm_pending` | 不可豁免条件与双方原文继续可见。已批准的活动 DEV 和当前 ECM 结果另见本卡专业结果用例。 |
| AC-PLM-PG04-A013 | 本候选 `Wp0514_frozen_members_criteria_and_signatures_recover_original_without_ENG_or_REL_effect` | 实际 FLOW 两人签署，Owner 应用准确原集合，成员、判据、签署依据可回读。可用于需求定义，另需工程冻结与许可。 |
| AC-PLM-PG04-A014 | 本候选部分覆盖 `Wp0514_unconfirmed_member_with_borrowed_approval_remains_visible_and_cannot_be_submitted_as_approved`、`Wp0514_frozen_open_items_reach_real_FLOW_for_return_and_cannot_be_signed_as_approved`。浏览器联验建议新补充卡，归属 Main／WP05（PLM-REQ-01），待总控授权。 | 后端已实测借用其他需求的批准被拒，原输入可查，未确认成员与缺项可见，真实 FLOW 可退回。浏览器场景尚未运行。建议在需求集页面人为勾选该成员、夹带另一需求的批准提交 S@1，再到专业评审页面核对缺项、退回及原签署，确认未触发 ENG 冻结或制造许可。WP14-01 已完成设计映射，该行仍为 NOT_RUN，Owner 为 WP05。 台账跟踪暂挂 WP05-15，补充卡立卡后改挂。 |
| AC-PLM-PG04-A015 | 本候选 `RequirementImpact_actual_FLOW_successor_approval_and_explicit_input_replacement_preserve_old_adoption` | 后继草案、原版批准和实际采用分别可读。明确批准后仍经迭代 Owner 才替换输入。 |
| AC-PLM-PG04-A016 | 本候选 `Wp0514_successor_and_approved_original_withdrawal_enlist_exact_ITER_VER_and_active_WO_receipts_atomically` | 真实 ITER 及 SIMULATED VER／活动 WO 分开记录采用、请求、回执和处置。后继经实际 FLOW 审批。原库存、工单、专业 FAIL 保留。实际 VER、WO 接线由 WP05-22／23／24 接续。 |
| AC-PLM-PG04-A017 | 本候选 `Wp0514_successor_and_approved_original_withdrawal_enlist_exact_ITER_VER_and_active_WO_receipts_atomically` | 真实 ITER 及 SIMULATED VER／活动 WO 分开记录采用、请求、回执和处置。后继经实际 FLOW 审批。原库存、工单、专业 FAIL 保留。实际 VER、WO 接线由 WP05-22／23／24 接续。 |
| AC-PLM-PG04-A018 | 本候选 `Wp0514_approval_waits_for_source_writer_and_preserves_frozen_package` | 两个连接竞争，提交后的来源变化阻断旧依据。新范围与 M03 条款重评另见本卡对应定向用例。 |
| AC-PLM-PG04-A019 | 接续 WP05-15 | 分配分别保留 ITER、VER 原请求、真实接收及完成，由各 Owner 提供后续事实。 |
| AC-PLM-PG04-A020 | 接续 WP05-15 | 传递 ACK 仅证明已发，等待 VER 实际接收或计划，保留另一工程分配的已知结果。 |
| AC-PLM-PG04-A021 | 接续 WP05-15 | 逐必需条件核对同一 Baseline 的准确计划和结果，独立保留覆盖与专业结论。 |
| AC-PLM-PG04-A022 | 接续 WP05-15 | 显示错目标或未覆盖条件，保留原关联以待适用性复核，任务完成不足以证明覆盖。 |
| AC-PLM-PG04-A023 | 接续 WP05-15 | 汇总适用性、证据完整性、专业结果和满足性四维，完整 FAIL 继续显示。 |
| AC-PLM-PG04-A024 | 接续 WP05-15，适用性事实取 WP05-24 | 后继 Baseline 缺专业适用证据时保持待评，保留原目标证据及已知失败。 |
| AC-REQ-001 | 本候选 `EngineeringRequirement_wp0513_exact_doc_original_http_and_current_disclosure` | 按正确来源条款回读原件，核对同名后继和当前授权。销售确认行另见本卡商业来源用例。 |
| AC-REQ-002 | 本候选 `EngineeringRequirement_wp0513_reply_is_fixed_to_an_earlier_question_and_old_source` | 原问题与答复分别保留。真实 CRM 客户答复与工程来源快照由 WP03-20 和相应商业来源 Owner 联验。 |
| AC-REQ-003 | 本候选 `EngineeringRequirement_wp0513_per_clause_coverage_keeps_disjoint_children_and_holes` | 按父条款核对子项与未覆盖范围。 |
| AC-REQ-004 | 本候选 `EngineeringRequirement_wp0513_per_clause_coverage_keeps_disjoint_children_and_holes` | 按父条款核对子项与未覆盖范围。 |
| AC-REQ-005 | 本候选 `EngineeringRequirement_exact_criteria_keep_unknown_units_and_endpoints_without_guessing` | 逐项保存原方法、条件、定量端点与定性依据。实际验证设计与执行由 WP05-22／24 接续。 |
| AC-REQ-006 | 本候选 `RequirementEvaluation_unknown_boundary_native_unit_precision_and_disabled_base_fail_closed` | 缺单位、未知边界与不可用基准阻止评价。 |
| AC-REQ-009 | 本候选 `Wp0514_two_customer_scopes_preserve_both_originals_and_only_exclude_after_exact_disjoint_decision` | 两客户各形成可追溯的需求集。先在原版裁决真实交集，再在同一范围保留原成员并批准可选条款排除。 |
| AC-REQ-010 | 本候选 `RequirementConflict_overlap_rejects_fake_separation_and_forbidden_deviation_but_retains_ecm_pending` | 不可豁免条件与双方原文继续可见。已批准的活动 DEV 和当前 ECM 结果另见本卡专业结果用例。 |
| AC-REQ-007 | 本候选 `Wp0514_frozen_ENG_baseline_and_candidate_retain_original_RBS_members_after_an_added_requirement` | 真实 ENG 基线回到其准确送审迭代、RBS 和原成员。新增要求产生独立影响义务。其他工程候选入口归 WP05-18。 |
| AC-REQ-008 | 本候选 `Wp0514_frozen_ENG_baseline_and_candidate_retain_original_RBS_members_after_an_added_requirement` | 真实 ENG 基线回到其准确送审迭代、RBS 和原成员。新增要求产生独立影响义务。其他工程候选入口归 WP05-18。 |
| AC-REQ-015 | 接续 WP05-24，后继要求取 WP05-14 | 受控放宽后重新评价适用性，现行结论按新依据形成，旧 FAIL 仍可回查。 |
| AC-REQ-016 | 本候选 `Wp0514_successor_and_approved_original_withdrawal_enlist_exact_ITER_VER_and_active_WO_receipts_atomically` | 真实 ITER 及 SIMULATED VER／活动 WO 分开记录采用、请求、回执和处置。后继经实际 FLOW 审批。原库存、工单、专业 FAIL 保留。实际 VER、WO 接线由 WP05-22／23／24 接续。 |
| AC-REQ-011 | 接续 WP05-15 | 两个必需条件分别连接同目标的两个准确 VER 结果，再按完整覆盖汇总。 |
| AC-REQ-012 | 接续 WP05-15 | 单项 PASS 仅覆盖对应条件，另一缺项保留，整体保持待核。 |
| AC-REQ-013 | 接续 WP05-15，许可事实取 WP05-32、WP05-42 | 签署准确覆盖范围，生产用途仍由 REL 按其条件独立决定。 |
| AC-REQ-014 | 接续 WP05-15 | 强制 FAIL 时拒绝整体满足签署，显式保留失败和缺项。 |
| AC-PLM-FB02-025 | 接续 WP05-22，REL 用途取 WP05-32 | VER 计划独立声明主次验证目标和范围，另引用 REL 的 TRIAL 用途身份。 |
| AC-PLM-FB02-026 | 接续 WP05-22 | 核计划层级按实际受测对象登记，风险和评审由各自政策裁决。 |
| AC-PLM-FB02-027 | 接续 WP05-15，专业结果取 WP05-24 | REQ 分开汇总 PROCESS 证据与产品必需性能缺项，保留各自适用对象。 |
| AC-PLM-FB02-028 | 接续 WP05-15，方法判断取 WP05-24 | 复核提交满足性时的原物理试验要求，演示录像保留为原证据，所缺试验仍阻断。 |
| AC-PLM-FB02-029 | 接续 WP05-22 | 按总控裁定由验证计划接入准确语义版、显示修订记录和历史回读，语言包可复用 WP02-17。 |
| AC-PLM-FB02-030 | 接续 WP05-22 | 按总控裁定由验证计划保留旧词条版本引用，并按当前可用性策略选择新计划词条。 |
| AC-PLM-FB02-049 | 接续 WP05-24，试制许可取 WP05-32 | 设计确认前检验必需试验齐备，独立获准试制仅可用于取得所缺证据。 |
| AC-PLM-FB02-050 | 接续 WP05-24，正式用途联验 WP05-42 | 固定有证的 E1 确认范围和独立性证据，E2 保持未确认，REL 复核范围上限。 |
| AC-PLM-FB02-051 | 接续 WP05-24 | 条件确认时核验同一范围的原必需项和不可豁免 FAIL，合法变更须有准确后继依据。 |
| AC-PLM-FB02-052 | 接续 WP05-24，执行联验 WP05-23、WP05-33 | 确认签署可记录有责任人和验收条件的独立工具实例前置，实际准入仍核当前实例。 |
| AC-PLM-FB02-053 | 接续 WP05-24，原证据取 WP05-22 | 原试验仪器有效性属于当前证据充分性，未知时阻断设计确认，等待原证据核验。 |
| AC-PLM-FB02-054 | 接续 WP05-28，设计确认联验 WP05-24 | 关闭水位核对明确要求的真实暴露与现场观察；在当前确认中要求该结果时由 VER 核实。 |
| AC-PLM-PG05-X009 | 接续 WP05-24，正式用途联验 WP05-42 | 签署前重核 Quality/VER 新事实和原送审快照，关键要求转重评，REL 依据当前准确范围授权。 |

## R1 返工不变量与用例

| 不变量 | 定向验证 |
| --- | --- |
| 重评只涉及 WP05-60 原件点名的字段、判据及关系。沿原成员逐版核对内容与条款依据，来源换版核对受理原件。字段移除、重建或人工改绑会中断原采用链。集合读取、最终门共用判定，需求页及评审页显示服务端原结果。 | `Wp0514_historical_member_without_decomposition_and_exact_adopter_receive_distinct_M03_results` 覆盖 A 未采用分解、B 准确采用。另以 `Wp0514_deleted_then_recreated_criterion_does_not_reach_an_earlier_adopter`、`Wp0514_manually_rebound_source_does_not_carry_identical_criterion_bytes`、`Wp0514_set_successor_reuses_exact_M03_clause_review_and_preserves_unaffected_criterion` 验证同名重建、人工改绑、连续保留及自然来源换版。 |
| 外部交接和迭代差异使用同一组件，逐条呈现原件内的准确前值、后值及成员标识。 | 组件用例「只有外部采用方时按各自交接原件展示判据前后值、新增和移除项」分别核对 VER 的 11.125 → 12.875、无前项的新增、WO 的移除和准确摘要。 |
| AC 的证据对应实际动作及断言，部分覆盖同时登记剩余场景和接续卡。 | PG04-A007 至 A010 及 A014 见上表。A008、A014 分别保留设备精度溯源和真实浏览器端到端的出口。 |

三项返工已在本地候选 `88255a333cc4e81c117d7873e2be0ede627a990d` 完成。定向期间累计有效时间为 19,001 秒，定向原件见 [R1 返工回执](</D:/CP6-test-artifacts/WP05-14/exec-20261128T181249941Z-r1/RECEIPT.md>)。

## 总控授权的最终全量验证

总控批准在原候选一次完成全量。验证树为 `86d511ee54d4d796c0c5e8072b777447ca1175d2`，比较主线为 `04668d2b64849bad52ce70df7c172819ec0c886a`。后端 .NET SDK 10.0.404 Release 与隔离 PostgreSQL 18 串行完成九组，共 433/433，去重 431 个用例，跳过 0。TC018 在原时限内通过。

TC018 1/1，C02 1/1，WP05-14 18/18，WP05-60 工程受理 16/16，REQ 需求 118/118，WP05-02 95/95，工程 43/43，工艺 69/69，工作流 72/72。各组 TRX、SHA-256 和程序集摘要见 [本轮全量回执](</D:/CP6-test-artifacts/WP05-14/exec-20261128T184528371Z-final-r1/RECEIPT.md>)。

后端停库后，候选 Vitest 实测 3572/3575，共 404 个文件。指定主线三个已知文件实测 8/11。三个失败断言和一个收集错误在指定主线上逐项复现，均记为 PRE_EXISTING。7 个受影响组件的 50 个用例通过，vue-tsc 与 Vite 生产构建均退出 0。

## R2 重评比较与验证范围

每个重评标记绑定准确成员、前版、来源和 M03 点名的字段、判据或关系。同一版的裁定取并集，各版持续采用的项目取交集。选定条款、显式判据条款、澄清问题、覆盖项及分解子成员按集合比较，换序或重复保留采用关系。覆盖项保留父子条款配对及原因，子成员保留 Owner、ID、版本和摘要。真实增删、换源、改版或标量依据变化仍可区分。规范化仅用于重评，两个版本的原件仍按各自顺序回读。

真实 M03 回归固定第 2、3 版的同一判据 K，第 4 版另改解释。摘要变化后，两份历史集合都收到重评，独立成员继续按自身依据判断。置换用例同时覆盖读取与提交时复核。按 R2 卡仅运行 WP05-14、REQ 需求与 WP05-60 工程受理三个组。全量及前端沿用上节 `88255a333` 的原件。各比较点的正反例、A014 归属核对、当前候选、计数与 TRX 摘要见 [R2 返工回执](</D:/CP6-test-artifacts/WP05-14/exec-20261128T211124143Z-r2/RECEIPT.md>)。

## 候选证据与工作区

首轮证据根目录为 [首轮执行原件](</D:/CP6-test-artifacts/WP05-14/exec-20261128T065055287Z/>)。正式目录以 `final-<候选提交前12位>` 标识，`final-verification.json` 记录候选提交、树、程序集摘要、环境变量脱敏快照、每组命令、用例结果和 TRX SHA-256。`web-verification.json` 对照同一候选全量 Vitest 与基线三个指定文件，并记录 vue-tsc、Vite 结果。最终计数、基线对照、有效时间、资源回收和席位核对见 [执行回执](</D:/CP6-test-artifacts/WP05-14/exec-20261128T065055287Z/RECEIPT.md>)。

本地执行 .NET SDK 10.0.404 Release、隔离 PostgreSQL 18，随后运行前端。构建和隔离库位于本次 C 盘临时目录，D 盘证据目录仅归档命令、日志和结果。有效时间扣除本地 01:53 至 04:31:26 的中断。交付给总控独立复核，席位保留在本地任务分支。

## 同 PR 台账登记

本卡在 [PR #1345](https://github.com/GTX537/CP6/pull/1345) 登记卡级 DONE，产品候选为 `a4a7b4301a6305060cf0b6e5515b7da22b59de15`，树为 `c02fa54d964ed4288163297c6a06795880c321ff`。台账的 `source_sha` 和 `remote_main_sha` 固定待核包含的产品祖先。卡级 DONE 随 PR 合入受保护 main，且核对远端同时包含该产品提交和本次台账提交后生效。实际合并 SHA 以 PR 回执为准。PLM-REQ-01 保持开放，两个尚未交付的主体卡为 WP05-15、WP05-61。原 70 项 AC 的业务全链状态保持 NOT_RUN。

前滚迁移 `20261128100000_RequirementImpactDispatchV1` 已随产品候选在隔离 PostgreSQL 验证。

## 总控独立复核

| 轮次 | 结论 | 核对内容 |
| --- | --- | --- |
| [R1 原件](</D:/CP6-test-artifacts/WP05-14/coord-verify-20261128T141633659Z/COORD-VERIFY.md>) | FAIL | 历史成员重评范围扩大，外部采用方的页面缺少准确前后值，部分 AC 引用缺少对应动作。 |
| [R2 原件](</D:/CP6-test-artifacts/WP05-14/coord-verify-r2-20261128T205252448Z/COORD-VERIFY.md>) | FAIL | 仅交换判据 K 的来源条款顺序导致旧成员漏标，A014 原接续卡已完成。 |
| [R3 原件](</D:/CP6-test-artifacts/WP05-14/coord-verify-r3-20261128T215454720Z/COORD-VERIFY.md>) | PASS_WITH_NITS | R2 阻塞已闭合。真实 M03 的两版准确成员都收到重评，原件顺序保留；A014 的后端证据核实，浏览器联验待补充。 |

R3 在同一候选执行两个定向组，共 32 个不同用例通过，失败和跳过均为 0。两条非阻塞意见涉及标量反例逐项隔离和带父版的异常重复成员原件，详见 R3 原件。

| R3 组别 | 通过／实测 | TRX SHA-256 |
| --- | ---: | --- |
| [WP05-14 定向组](</D:/CP6-test-artifacts/WP05-14/coord-verify-r3-20261128T215454720Z/target/wp0514/results.trx>) | 31/31 | `8cba38fb9265a88f1bfaba5e6fa309589292d88d59c760c04c6e4427d29f0e52` |
| [R2 原条款换序用例](</D:/CP6-test-artifacts/WP05-14/coord-verify-r3-20261128T215454720Z/target/criterion-order/results.trx>) | 1/1 | `0def146c05db56f3bbcedcb6861fc33bfabccc2c404a97b2c27822fc8995a849` |

最终全量取 `88255a333cc4e81c117d7873e2be0ede627a990d`，.NET 九组 433/433，Vitest 3572/3575，三个既有失败文件在 `04668d2b` 上逐项同败，类型检查和生产构建通过。后续在 `a4a7b4301a6305060cf0b6e5515b7da22b59de15` 执行 R2 的三个受影响组，165/165。各轮均按实际被测树登记。[最终全量与九组 TRX](</D:/CP6-test-artifacts/WP05-14/exec-20261128T184528371Z-final-r1/RECEIPT.md>) · [R2 定向与三组 TRX](</D:/CP6-test-artifacts/WP05-14/exec-20261128T211124143Z-r2/RECEIPT.md>)。

## 有效时间与预算

| 执行轮次 | 有效秒 | 原件 |
| --- | ---: | --- |
| 初轮含中断后的续跑 | 17035 | [4 小时 43 分 55 秒](</D:/CP6-test-artifacts/WP05-14/dispatch-20261128/codex-last.txt>) |
| R1 返工定向 | 1966 | [32 分 46 秒](</D:/CP6-test-artifacts/WP05-14/rework-r1-dispatch-20261128/codex-last.txt>) |
| 授权的最终全量 | 7370 | [2 小时 2 分 50 秒](</D:/CP6-test-artifacts/WP05-14/final-r1-dispatch-20261128/codex-last.txt>) |
| R2 返工定向 | 2556 | [42 分 36 秒](</D:/CP6-test-artifacts/WP05-14/rework-r2-dispatch-20261128/codex-last.txt>) |

执行侧初轮 17035 秒，已扣外部中断 2 小时 38 分 26 秒。R1 返工 1966 秒，最终全量 7370 秒，R2 返工 2556 秒。累计 28927 秒，不含停报等待、总控独立复核和 Main 台账登记。超 M 预算 14527 秒计入缓冲，超 21600 秒拆分线 7327 秒。总控授权越线完成最终验证，当前范围无可拆余项，按派工登记新增拆分 0。返工覆盖历史成员的重评范围、外部交接前后值、AC 引用和判据条款换序。

计划累计由 408,311.051 秒增至 437,238.051 秒，越过 120 小时检查点。预算缓冲已用累计由 78,203.256 秒增至 92,730.256 秒。总控授权见[本次台账派工卡](</D:/CP6-test-artifacts/WP05-14/WP05-14-LEDGER-CARD-20261128.md>)。
