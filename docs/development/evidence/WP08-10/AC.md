# WP08-10 验收范围

来源为 [任务卡](../../task-plans/WP08.md#wp08-10)、[原始目录](../../assessments/20261011/catalogs/operations.json)、[排程设计](../../../../design-handbook/modules/MES-SCHED-01.md) 和 [R1](../../../../design-handbook/remediation/08-acceptance-catalog.json)。本卡定义没有单列 `runtime_case_ids`。下列名称为用例前缀或组件文件名。表中列明预期覆盖，未运行的证据均为 UNPROVEN。执行数字见 [交付记录](DELIVERY.md)。

- **本卡**指真实建单和排程消费链，试制样本及工程文件来自隔离夹具。相同过程码、多个根共用路线、不同单位的组合另有纯算法探针。
- **回归**指 W240–245 已采用的排程流程，保留原模拟资料标签。其通过仅覆盖既有口径。
- **UNPROVEN** 指未以真实工单证明的正式应用、执行或跨域效果，不用于关闭 MES-SCHED-01。

| 原 AC | 范围与证据 |
| --- | --- |
| SCHED-AC01 | 回归 Board_capture_filters_KPI、Board_actual_HTTP，Site、筛选、KPI 与翻页共用捕获。真实候选只接收同一准确 Site，无全厂 KPI。 |
| SCHED-AC02 | 本卡 Wp0810_real_intake，计划未排、实际未知保留空值和原因。回归 Board_unplanned。 |
| SCHED-AC03 | 本卡 Wp0810_real_intake 核准原快照，Wp0810_same_code 校验同码与跨根复用同一路线的独立身份。回归 Board_detail_exact。 |
| SCHED-AC04 | 回归 Board_expired、SchedulingBoardPanel.spec.ts 的旧页保留。 |
| SCHED-AC05 | 本卡 SchedulingWorkOrderPanel.spec.ts 切换标识后舍弃迟到响应，回归 SchedulingBoardPanel.spec.ts 慢查询。 |
| SCHED-AC06 | 回归 SchedulingBoardPanel.spec.ts 日周及 DST、Scheduling_unplanned_root。现场无时区的旧时间不擅自折算。 |
| SCHED-AC07 | 回归 Board_partial_scope。候选只展示用户所选工单，逐工单保留原量义，不生成总产量。 |
| SCHED-AC08 | 回归 Board_unplanned_unknown、SchedulingBoardPanel.spec.ts 首次失败与空集。 |
| SCHED-AC09 | 回归 Board_legacy_inspection，历史已检验不推断关闭。 |
| SCHED-AC10 | 回归 Scheduling_root_time_only 和 Scheduling_root_expands。真实候选只冻结包络，正式五域后继属 WP08-11，UNPROVEN。 |
| SCHED-AC11 | 回归 Scheduling_root_expands、Scheduling_unplanned_root。本卡无可信来源许可窗，建议窗口超界保留冲突，禁止应用。 |
| SCHED-AC12 | 回归 Scheduling_started_or_revoked。真实执行最终决定点属 WP08-11，UNPROVEN。 |
| SCHED-AC13 | 本卡 Wp0810_real_intake 同键原体与异体，回归 Scheduling_root_time_only。真实业务组应用去重 UNPROVEN。 |
| SCHED-AC14 | 本卡 Wp0810_real_intake 内 CheckCandidateRecovery 模拟提交后丢包及原键查询，SchedulingWorkOrderPanel.spec.ts 在途刷新。 |
| SCHED-AC15 | 本卡 Wp0810_real_intake、Wp0810_real_intake 内 CheckCandidateRecovery。适配未完成，预览可回读，无正式应用资格。 |
| SCHED-AC16 | 本卡 Wp0810_real_intake 拒绝额外 machineCd，回归 Scheduling_actual_HTTP、Scheduling_two_prepared_plans。 |
| SCHED-AC17 | 回归 Rebind_unknown_original、Rebind_binding_receipt_failure。真实换机 WP08-11，UNPROVEN。 |
| SCHED-AC18 | 回归 Rebind_stop_wins、Rebind_revocation、Rebind_concurrent_stop。真实换机 WP08-11，UNPROVEN。 |
| SCHED-AC19 | 本卡 Wp0810_same_code、Wp0810_real_intake 在相同捕获上重演清单摘要，回归 Arrangement_stable_manifest。 |
| SCHED-AC20 | 回归 Arrangement_stable_manifest 的 1.3 天旧口径。真实候选不借用历史默认时长。 |
| SCHED-AC21 | 回归 Arrangement_unknown_constraints。真实快照无资源保留 UNASSIGNED，已执行的工序不自动移动。 |
| SCHED-AC22 | 本卡 Wp0810_same_code、Wp0810_real_intake。显式估算仍带 UNKNOWN_CONSTRAINT，无依据时不生成建议时段。 |
| SCHED-AC23 | 回归 Arrangement_manifest_500、SchedulingArrangementPanel.spec.ts。真实候选最多 500 项，不截根，真实批应用 UNPROVEN。 |
| SCHED-AC24 | 回归 Arrangement_concurrent_commands、Board_expired。真实候选提交前重新读取并核对整个捕获，原结果不自动换基线。 |
| SCHED-AC25 | 本卡 Wp0810_same_code 冻结前序与资源重叠，回归 Arrangement_started_member、Scheduling_root_expands。真实原子应用 UNPROVEN。 |
| SCHED-AC26 | 回归 Arrangement_mid_group_failure、SchedulingArrangementPanel.spec.ts 部分完成与未知。实际应用 WP08-11，UNPROVEN。 |
| SCHED-AC27 | 回归 Arrangement_started_member、Arrangement_vacates_exact。跨根应用依赖 WP08-11，UNPROVEN。 |
| SCHED-AC28 | 回归 Queue_reorders_whole_manifest。真实建议顺序仅绑定发生项，不推进正式队列版本。 |
| SCHED-AC29 | 回归 Queue_current_EXEC_lock、Queue_position_technical。 |
| SCHED-AC30 | 回归 Queue_partial_scope、Queue_empty_capture。真实候选的 completeForWrite 始终为 false。 |
| SCHED-AC31 | 回归 Queue_concurrent_plans。真实候选根不执行正式队列 CAS。 |
| SCHED-AC32 | 回归 Rebind_commits_full_root、Rebind_migration_preserves。真实绑定及迁移 WP08-11，UNPROVEN。 |
| SCHED-AC33 | 本卡 Wp0810_same_code、Wp0810_real_intake。建议排名不授予执行权，也不生成令牌。 |
| SCHED-AC34 | 回归 Queue_current_EXEC_lock、Queue_missing_membership。真实执行事件采用 UNPROVEN。 |
| SCHED-AC35 | 回归 Queue_current_EXEC_lock，保留重复及旧事件的原有处理。真实执行事件采用 UNPROVEN。 |
| SCHED-AC36 | 回归 Scheduling_two_prepared_plans。真实工单保留 Intake 旧写者边界，不建立新 opening。 |
| DR-OPS-IF-035::OPS-IF-035-POS | 本卡完整组建议可读。全 Root、六阶段当前资格后统一应用由 WP08-11 承接，UNPROVEN。 |
| DR-OPS-IF-035::OPS-IF-035-NEG | 本卡 Wp0810_real_intake 和 Scheduling_actual_HTTP，拒绝越界输入，不扩大原白名单，未产生单条 WO 调度效果。 |
