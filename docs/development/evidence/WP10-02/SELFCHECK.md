# A–G 自查

检查对象是已登记的直接移库、WMS-IN 新来源接收，以及原卡要求的跨域组合 profile。这里把既有行为与仍待兑现的要求分别写明。用例的最终计数和所在源码树见 [交付报告](DELIVERY.md)。

| 项 | 结论及可复查的证据 |
| --- | --- |
| A1 | **组合门未通过。** Stock 原入口 `StockMovementService.OriginalOperations.cs:125,137,169` 在不可读时为 403，未命中为 UNKNOWN。回归 `Stock_original_recovery_requires_each_current_effect_id_actor_and_tenant` 只覆盖原协议。WP10-01 的库位 HTTP 404 双向测试只证明库位自身。 |
| A2 | **组合门未通过。** `ReplenishPlanningOwnerV1.cs:251` 未命中 UNKNOWN，RMA 在 `RmaFormalOwnerV1.PhysicalRegister.cs:107` 的 NOT_OBSERVED 与命中不可读不同。闭键和异体冲突在部分读门前出现。现有协议回归为 RepDraft_prepare_lost_ack_recovers_after_revoke_and_current_source_scope_protects_history 及 Stock_original_concurrent_same_key_applies_once_unknown_close_prevents_late_application。逐对象证据见 [恢复对照](RECOVERY.md)。 |
| A3 | **组合门未通过。** 现有 RMA 普通读取与恢复共享 `RmaFormalOwnerV1.PhysicalStore.cs:138` 的 IN receipt 读门。现有 Stock 对两腿复用 `OperationsAccessV1.Inventory.cs:33,40`。相应用例为 RmaPhysical_actual_HTTP_runs_native_receipt_and_recovers_with_current_read_rights 与 Stock_original_recovery_requires_each_current_effect_id_actor_and_tenant。跨 Owner 的准确 source/claim/root 逐份读门待接。 |
| A4 | 没有新增 HTTP action 或反射豁免。ERP/MES/WMS 三组在原基线和候选的逐项结果见 DELIVERY；原接受清单保留。 |
| B1 | `StockDirectMoveV1.OpenSimulation/Move` 先读取原结果；新登记及新效果再核原写门和开账成员。`StockRmaPostingV1.cs:72,96` 只在新来源 RECEIPT 添出生身份。 `StockMove_incomplete_registered_writer_set_blocks_new_effect_and_keeps_prior_original` 及 `RmaPhysical_original_root_partial_receipt_updates_actual_stock_inbound_claims_and_preserves_original_recovery`。 |
| B2 | 原 Stock v1/v2、RMA、REP 的 HTTP DTO 和反序列化入口均沿用基线。附相同基线/候选程序的 `LocationInitialization_unregistered_closed_draft_request_keeps_the_original_HTTP_contract` 探针与逐字段对照；适用范围是该探针实际调用的未登记库位合同。已有 Stock/REP/RMA HTTP 用例见全量。 |
| B3 | 只对已登记直接移库的缺失写门、歧义指标、资源变化和已确认的整笔失败增加显式处理。未登记的 legacy Apply/Move 及真实 RETURN 保留原路。依据 WP10.md:153、157、161；数据库兼容用例见 B1、F1。 |
| C1 | `StockDirectMoveV1.ValueRef/RequireDistinctLocationMetrics/Measure` 对 UUID 指标按值比较，保留原 Owner、版本、digest、物理 DomainRef 原键和历史字节。`StockReceivedIdentityV1.cs:41,56` 将 WMS-IN 物理行 UUID 与原行按值关联。 |
| C2 | 外部 Stock、RMA、REP 输入契约未修改。来源的原行名、合作方字符串键、原生 DomainRef 哈希及历史摘要保留原文。见 `StockDirectMoveContractV1.cs:50,63`；`StockReceivedIdentityV1.cs:33,53`。 |
| C3 | `StockMove_one_location_cannot_register_independent_heads_for_the_same_metric_uuid` 覆盖 D 形、无连字符大写、同指标两头拒绝和合法同版换写法的精确换算。 |
| D1 | N/A。本卡无生产迁移，无新增表、函数或 GRANT；旧 trigger 的有效性由新效果入口读取。 |
| D2 | N/A。数据库权限未重发，库存内部出生字段随原 root_receipts 的原读权保存。 |
| D3 | N/A。没有新 schema、默认 ACL 或角色直接授权；未宣称回归中既有库位迁移问题通过。 |
| D4 | N/A。无需对存量根或旧回执做数据迁移。首次提交与原键重放字节由 `RmaPhysical_new_root_keeps_original_leaf_received_dimension_pool_and_exact_native_slice` 比对。 |
| E1 | N/A。未改前端存储或身份切换。页面仅 `StockQueryView.vue:205,218,244` 涉及所核读/写入口。 |
| E2 | N/A。未改前端重试或草稿。后端的同键事务重试与确认丢失见 F2。 |
| E3 | N/A。未改 UI 请求、页签、响应匹配或在途请求。 |
| E4 | N/A。未增加草稿替换/清空入口，无共享存储原键删除操作。 |
| E5 | StockQueryView 的错误显示和 i18n 没有改动。现有 REP 消费页 `ReplenishDraftPanel.vue:81` 直接读取服务返回的 message。组合错误按原因码本地化、区分已作决定与写前回滚的页面验收待正式入口采用。 |
| F1 | `StockDirectMoveV1.cs:18,327` 绑定原 Owner 的上下文、创建参加者时的事务及实际 Npgsql 连接。`StockDirectMovePostgreSqlTests.cs:326` 的 StockMove_two_location_aliases 用例检查一次 FOR UPDATE、外部回滚、换事务后旧参加者失效；第二连接开独立事务，Move 和 Original 均在 SQL 前被拒，提交后没有新效果。同一用例也核对 S→X 拒绝。`RepExecution_final_parent_write_failure_rolls_back_stock_and_transfer`、`RmaPhysical_failure_after_stock_rolls_back_every_participant_then_original_retry_applies_once` 核对父事务失败。全 profile 的 Serializable nativeUoW 未获证。 |
| F2 | `StockMove_serialization_victim_recovers_original_then_retries_the_same_intent`、`StockMove_native_deadlock_restarts_real_rep_completion_with_original_key_and_one_receipt` 和 `RepExecution_lost_commit_ack_recovers_original_after_execute_revocation`；资源成员重读另见 `StockMove_changed_location_membership_rolls_back_and_recollects_same_rep_command`。 |
| F3 | `Stock_original_second_leg_failure_rolls_back_sequence_stock_transactions_and_original`、`RmaPhysical_multiple_lines_share_one_stock_pool_and_keep_disjoint_root_lineage`、`Capacity_realization_failure_after_consumption_rolls_back_before_retry_and_net_growth_checks_limit` 与双产品容量竞争。跨 Owner 全部谓词仍待上游登记。 |
| G1 | [七条直接消费边及三项 WP10-01 接续](DELIVERY.md)、[157 条原 AC 与 21 条 R1 原编号](AC.md)。entry.json 保存按 task-definitions/roadmap 提取的递归前置和直接下游。 |
| G2 | `RmaInboundAdapterV1.cs:40,80` 和 `TransferRootMoveV1.cs:101,112` 为实际消费者。阻断依据是 WP10.md:161 的上游执行器/登记，以及 roadmap entry_conditions 的真实采用条件。已读上游原件及定位证据见 provider-lookup.json。 |
