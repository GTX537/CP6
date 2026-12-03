# WP10-02 交付自查

范围为固定席位 DEV-2 的 WMS-STOCK-01 登记 profile、经 REP/Transfer 的真实库存移库、WMS-IN 出生身份与对应原键读门。计数、产品源码树和 TRX 对照见 [交付报告](DELIVERY.md)。

| 项 | 证据或不适用原因 |
| --- | --- |
| A1 | ReplenishPlanningOwnerV1.StockProfile.cs 的 Opaque、StockOperationAsync、DiscloseStockCommand；TransferRootMoveV1.cs:80；StockBirthDisclosureV1.cs:24。StockProfile_HTTP_hidden_original_replay_and_conflict_match_missing_then_restore_all_bytes 对照缺键、另一租户、撤库存查询权、受控备注不可读和零仓库范围。StockProfile_registered_IN_birth_queries_replays_and_conflicts_share_receipt_and_stock_read_gates 对照 RMA 原键。 |
| A2 | ReplenishPlanningOwnerV1.StockProfile.cs:138 先查当前订单，再按原命令类型复用普通读门。StockProfileReviewPostgreSqlTests.cs:49 比较可读占键、零范围后与缺键同体和恢复后 409 正文。登记 RMA 继续在 DisclosePhysical 核对原件后才返回 409。两侧正文按字节核对，未作耗时统计等价验收。 |
| A3 | ReplenishPlanningOwnerV1.cs 的 Visible 与 ReplenishPlanningOwnerV1.Orders.cs:72 的普通订单、历史读取共用。RmaFormalOwnerV1.PhysicalStore.cs:130、RmaInboundAdapterV1.cs:184 与 StockBirthDisclosureV1.Require 共用普通工作读取。OperationsAccessV1.Inventory.cs:12、33、40 的菜单、部门、仓和准确流水门处理撤权。对应上述两条真实 HTTP 用例。 |
| A4 | StockController.cs:34、ReplenishPlanningController.cs 的 StockOperation 都是 GET，采用 service-level query 与对象门，以便返回稳定 404。反射用例、路由接受清单和 19 条基线均无改动。四组权限反射的逐项错误指纹见本轮 comparison.json。 |
| B1 | StockDirectMoveV1.cs:92 的 OpenSimulation 排除已有普通库存；旧 Apply/Move 仍通过同一物理 T_Stock writer guard；RmaFormalOwnerV1.PhysicalRegister.cs 按出生登记决定披露。StockMove_legacy_raw_writer_is_fenced_and_tenant_environment_do_not_alias、RmaPhysical_original_root_partial_receipt_updates_actual_stock_inbound_claims_and_preserves_original_recovery、Stock_original_recovery_requires_each_current_effect_id_actor_and_tenant。 StockProfileReviewPostgreSqlTests.cs:103 使用真实 HTTP 验证未登记 RMA 错配与原 403 字节一致。 |
| B2 | 原 v1/v2 Stock、REP、RMA 成功 DTO 和封闭输入无新增字段。打开 Stock 后的通用 REP 缺键、以及登记 RMA 的稳定 404 是 R1 指定的改动。StockProfile_real_parent_commits_one_closed_plan_and_receipt_for_the_original_intent （StockProfilePostgreSqlTests.cs:24）另验新内部 DTO 的含额外字段或缺少必需字段时均拒绝。旧程序重放来源为首轮 main-control.trx、两份 legacy-contract.json 及 comparison.json。 |
| B3 | R1 第 2–4 项授权在真实原生事务执行登记计划、未纳管 writer 拒绝及原件 404/409 读门。StockProfileRegistryV1.cs:75、StockProfile_external_and_unknown_writers_cannot_create_a_decision、[写者表](WRITERS.md)、[恢复表](RECOVERY.md)列明适用坐标、原 Owner 和旧日志范围。 |
| C1 | StockDirectMoveV1.cs:221 的 ValueRef、StockReceivedIdentityV1.cs 的收到时维度和物理行身份、StockProfileSourceV1 的 tenant/environment/operation 都按值核对。StockMove_one_location_cannot_register_independent_heads_for_the_same_metric_uuid。 |
| C2 | ReplenishPlanningValuesV1.cs:18 的外部 Key/Ref 校验和 StockDirectMoveContractV1 的旧类型继续适用；新内部 JSON 在 StockPlanContractV1.cs:34 单独封闭。StockProfile_real_parent_commits_one_closed_plan_and_receipt_for_the_original_intent；verify_plan.py 复核设计 schema 与摘要。 |
| C3 | StockDirectMovePostgreSqlTests.cs:182 的 StockMove_one_location_cannot_register_independent_heads_for_the_same_metric_uuid 将同一 UUID 用大写无连字符与标准 D 形写入，核对原 metric，而后验证真正不同的值。 |
| D1 | N/A。本卡无数据库迁移、生产 DDL 和新增 GRANT；StockProfileSourceV1.Capture 只读取真实 ACL 和目录。拒绝用例在隔离夹具事务中回滚临时授权。在 VerifyCreationWriter 中复用原 V2 安装器，验证合法安装与缺失原触发器，所有临时角色及目录变更随测试事务回滚。 |
| D2 | N/A。本卡无新增业务表、原件 SELECT 授权和 ACL 迁移。读门仍由原收货/库存/补货/调拨的业务权限决定。 |
| D3 | N/A。本卡无新 schema 或默认 ACL。StockProfile_unregistered_native_trigger_and_withdrawn_stock_read_leave_no_new_effect 另验临时 PUBLIC 写权使计划失败。 |
| D4 | N/A。本卡不迁移历史原件。StockRmaPostingV1.cs 只为新来源接收写出生身份；RmaPhysical_new_root_keeps_original_leaf_received_dimension_pool_and_exact_native_slice 比对真实存储字节。 |
| E1 | N/A。StockQueryView.vue 的查询入口未改，当前任务没有浏览器原键存储或身份切换改动。 |
| E2 | N/A。前端重试及草稿生命周期未改。后端保持原键重试和提交不明分支，见 F2。 |
| E3 | N/A。没有新增或修改页签、前端请求及迟到响应处理。 |
| E4 | N/A。没有清空、替换或删除共享存储中原键的改动。 |
| E5 | N/A。本卡未修改页面操作或 i18n。服务分别输出写前拒绝、已知可重试失败以及原提交不明，见 OperationsOwnerV1.StockProfile.cs 与 RetryStockCompletion。 |
| E6 | N/A。返工没有前端回执匹配、共享存储或字段比较变更，Vitest 不适用。后端原键比对的必需字段与缺字段处理见 [回执比较盘点](DELIVERY.md#回执比较盘点)。 |
| F1 | StockProfileExecutorV1.cs:40、210、279、302 的 Begin/Acquire/Validate/Commit 校验上下文、原句柄、连接、PID、数据库、主体、Serializable、XID 及真实锁；OperationsOwnerV1.StockProfile.cs 调用一次外层提交。StockProfile_real_parent_commits_one_closed_plan_and_receipt_for_the_original_intent、StockProfile_rejects_reverse_cycle_upgrade_missing_alias_wrong_connection_and_stale_handle_before_effect、RepExecution_final_parent_write_failure_rolls_back_stock_and_transfer。 StockProfileSourceV1.cs:66 在原生认证门更新前核对触发器。StockProfileReviewPostgreSqlTests.cs:17 核未知触发器拒绝和合法布局可提交。 |
| F2 | ReplenishPlanningOwnerV1.Execution.cs:143 的 RetryStockCompletion；StockMove_serialization_victim_recovers_original_then_retries_the_same_intent、StockMove_native_deadlock_restarts_real_rep_completion_with_original_key_and_one_receipt、RepExecution_lost_commit_ack_recovers_original_after_execute_revocation。StockMove_changed_location_membership 与 StockProfile_empty_writer_binding_insert 检查成员和空谓词改变后整笔解锁重收。 |
| F3 | StockDirectMoveV1.cs:246、343 的 CheckMove/Move 核实全部原容量及根修订，父终端与库存同一 commit。StockMove_two_products_in_different_pools_compete_for_one_location_metric、StockMove_source_target_write_failure_rolls_back_root_capacity_receipt_and_parent、Stock_original_second_leg_failure_rolls_back_sequence_stock_transactions_and_original。 |
| G1 | [剩余出口](DELIVERY.md#剩余出口)逐行给出七条直接边、18 种跨 Owner 写者及治理补卡，另有三项 WP10-01 接续。[AC 对照](AC.md)列 157 项原 AC、21 项修订；evidence-check.json 对照任务定义和原目录。 |
| G2 | OperationsOwnerV1.StockProfile.cs:13 → ReplenishPlanningOwnerV1.Execution.cs → TransferRootMoveV1.cs → StockDirectMoveV1.cs 为当前实际消费路径；另有 WMS-IN 的原生出生与回执。未纳管写者的失败和正例原件见全量 TRX、plan 及 LockReceipt。 |
