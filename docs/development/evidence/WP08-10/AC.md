# WP08-10 验收范围

来源为 [任务卡](../../task-plans/WP08.md#wp08-10)、[原始目录](../../assessments/20261011/catalogs/operations.json)、[排程设计](../../../design-handbook/modules/MES-SCHED-01.md) 和 [R1](../../../design-handbook/remediation/08-acceptance-catalog.json)。本卡定义没有单列 `runtime_case_ids`。下列名称为用例前缀或组件文件名。表中列明预期覆盖，未运行的证据均为 UNPROVEN。执行数字见 [交付记录](DELIVERY.md)。

- **本卡**沿签署主链与双发生短夹具取证。Wp0810_local_candidate 核同一数据库事务中的本地捕获、原件、重演、执行锁与披露拒绝。Wp0810_real_intake 使用隔离库的签署、预约与建单。Wp0810_committed_execution 复用 WP08-07 双发生夹具，读取真实提交的报工原件，只证明执行读取参加者及双轴投影。两者不合称已跑通正式下达、执行和排程应用。相同过程码、多个根共用路线、不同单位另有纯算法探针。
- **回归**指 W240–245 已采用的排程流程，保留原模拟资料标签。后端回归复用首次交付 regression/partitions.json 列出的 25 项。未选的 Rebind、Arrangement_mid_group_failure 和 Queue_empty_capture 仅作既有用例定位。
- **UNPROVEN** 指未以真实工单证明的正式应用、执行或跨域效果，不用于关闭 MES-SCHED-01。

| 原 AC | 范围与证据 |
| --- | --- |
| SCHED-AC01 | 回归 Board_capture_filters_KPI、Board_actual_HTTP，Site、筛选、KPI 与翻页共用捕获。真实候选只接收同一准确 Site，无全厂 KPI。 |
| SCHED-AC02 | Wp0810_real_intake 的计划未排与无事实，Wp0810_committed_execution 的开工、累计报工及完工分离，SchedulingWorkOrderPanel.spec.ts 核单端时间、执行锁和虚构完工区间。回归 Board_unplanned。 |
| SCHED-AC03 | Wp0810_real_intake 核准原快照，Wp0810_committed_execution 验同码双发生的独立执行代次，Wp0810_same_code 验跨根复用同一路线。面板在建索引前拒绝根内重复发生、错误前序和工厂错配。回归 Board_detail_exact。 |
| SCHED-AC04 | 回归 Board_expired、SchedulingBoardPanel.spec.ts 的旧页保留。 |
| SCHED-AC05 | 本卡 SchedulingWorkOrderPanel.spec.ts 切换标识后舍弃迟到响应，回归 SchedulingBoardPanel.spec.ts 慢查询。 |
| SCHED-AC06 | 回归 SchedulingBoardPanel.spec.ts 日周及 DST、Scheduling_unplanned_root。现场无时区的旧时间不擅自折算。 |
| SCHED-AC07 | 回归 Board_partial_scope。候选只展示用户所选工单，逐工单保留原量义，不生成总产量。 |
| SCHED-AC08 | 回归 Board_unplanned_unknown、SchedulingBoardPanel.spec.ts 首次失败与空集。 |
| SCHED-AC09 | 回归 Board_legacy_inspection，历史已检验不推断关闭。 |
| SCHED-AC10 | Wp0810_same_code 保留整根缓冲与未改工序，回归 Scheduling_root_time_only 和 Scheduling_root_expands。正式五域后继属 WP08-11，UNPROVEN。 |
| SCHED-AC11 | Wp0810_local_candidate 拒逆序时段，Wp0810_same_code 验启用窗口、越界冲突。SchedulingWorkOrderFields.spec.ts 核手工改期与整根包络，面板拒绝错配的资源窗口。缺少专业许可时保持不可应用。回归 Scheduling_root_expands、Scheduling_unplanned_root。 |
| SCHED-AC12 | Wp0810_local_candidate 中已提交 START 使原捕获过时。回归 Scheduling_started_or_revoked。正式应用的最终决定点属 WP08-11，UNPROVEN。 |
| SCHED-AC13 | Wp0810_local_candidate 同键原体与异体，回归 Scheduling_root_time_only。真实业务组应用去重 UNPROVEN。 |
| SCHED-AC14 | Wp0810_local_candidate 在真实提交后注入丢应答并按原键读本地文档。Wp0810_real_intake 完整签署、跨人冻结、缩小范围隐藏、恢复后原键 HTTP 逐字节查回通过。面板在途刷新、缺队列、缺原因与同步少成员均保留原键。 |
| SCHED-AC15 | Wp0810_real_intake、Wp0810_local_candidate。适配未完成，预览可回读，无正式应用资格。 |
| SCHED-AC16 | Wp0810_local_candidate 经 HTTP 拒绝额外 machineCd 并核原模型错误正文和 no-store，Wp0810_candidate_routes 核三条新路由在结果阶段保留拒绝正文和状态。回归 Scheduling_actual_HTTP、Scheduling_two_prepared_plans。 |
| SCHED-AC17 | 回归 Rebind_unknown_original、Rebind_binding_receipt_failure。真实换机 WP08-11，UNPROVEN。 |
| SCHED-AC18 | 回归 Rebind_stop_wins、Rebind_revocation、Rebind_concurrent_stop。真实换机 WP08-11，UNPROVEN。 |
| SCHED-AC19 | Wp0810_same_code、Wp0810_local_candidate 在相同捕获上重演清单摘要。页面对照完整捕获和原命令，核未改成员、依据、排名、门和原因，不重算摘要。回归 Arrangement_stable_manifest。 |
| SCHED-AC20 | 回归 Arrangement_stable_manifest 的 1.3 天旧口径。真实候选不借用历史默认时长。 |
| SCHED-AC21 | 回归 Arrangement_unknown_constraints。真实快照无资源保留 UNASSIGNED，已执行的工序不自动移动。 |
| SCHED-AC22 | 本卡 Wp0810_same_code、Wp0810_real_intake。显式估算仍带 UNKNOWN_CONSTRAINT，无依据时不生成建议时段。 |
| SCHED-AC23 | 回归 Arrangement_manifest_500、SchedulingArrangementPanel.spec.ts。真实候选最多 500 项，不截根，真实批应用 UNPROVEN。 |
| SCHED-AC24 | Wp0810_local_candidate 验过期与开工后的旧捕获，原结果不自动换基线。回归 Arrangement_concurrent_commands、Board_expired。 |
| SCHED-AC25 | 本卡 Wp0810_same_code 冻结前序与资源重叠，回归 Arrangement_started_member、Scheduling_root_expands。真实原子应用 UNPROVEN。 |
| SCHED-AC26 | 回归 Arrangement_mid_group_failure、SchedulingArrangementPanel.spec.ts 部分完成与未知。实际应用 WP08-11，UNPROVEN。 |
| SCHED-AC27 | 回归 Arrangement_started_member、Arrangement_vacates_exact。跨根应用依赖 WP08-11，UNPROVEN。 |
| SCHED-AC28 | Wp0810_same_code 按物理资源合并建议队列，保留每项准确发生键，版本不一致时阻断自动安排。SchedulingWorkOrderFields.spec.ts 核队列引用、成员、位置、排名、执行状态与只读标志。回归 Queue_reorders_whole_manifest。不推进正式队列版本。 |
| SCHED-AC29 | Wp0810_same_code 排除执行中移位，未知占用不推断为空档。回归 Queue_current_EXEC_lock、Queue_position_technical。 |
| SCHED-AC30 | 回归 Queue_partial_scope、Queue_empty_capture。真实候选的 completeForWrite 始终为 false。 |
| SCHED-AC31 | 回归 Queue_concurrent_plans。真实候选根不执行正式队列 CAS。 |
| SCHED-AC32 | 回归 Rebind_commits_full_root、Rebind_migration_preserves。真实绑定及迁移 WP08-11，UNPROVEN。 |
| SCHED-AC33 | 本卡 Wp0810_same_code、Wp0810_real_intake。建议排名不授予执行权，也不生成令牌。 |
| SCHED-AC34 | Wp0810_committed_execution 和 Wp0810_same_code 分别验证读执行事实及建议位置锁定。回归 Queue_current_EXEC_lock、Queue_missing_membership。正式队列的事件投递未联验。 |
| SCHED-AC35 | Wp0810_committed_execution 重放旧报工后完工头未倒退，回归 Queue_current_EXEC_lock。正式队列事件投递未联验。 |
| SCHED-AC36 | 回归 Scheduling_two_prepared_plans。真实工单保留 Intake 旧写者边界，不建立新 opening。 |
| DR-OPS-IF-035::OPS-IF-035-POS | 本卡完整组建议可读。全 Root、六阶段当前资格后统一应用由 WP08-11 承接，UNPROVEN。 |
| DR-OPS-IF-035::OPS-IF-035-NEG | Wp0810_local_candidate 和 Scheduling_actual_HTTP 拒绝越界输入，不扩大原白名单。Wp0810_real_intake 已到达并通过末尾断言，候选唯一，无旧 opening、正式根、应用或队列版本写入，机器、实际和计划开始、工单状态不变。 |
