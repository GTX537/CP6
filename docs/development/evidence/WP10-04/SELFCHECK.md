# WP10-04 执行方自查

对应总控执行清单 A–H（2026-12-02，含 2026-12-07 增补）。用例、红态和复验原件的最终结果见 [交付报告](DELIVERY.md)。

| 项 | 实现和探针 |
| --- | --- |
| A1 | StockOperationsService.AvailabilityAsync 与 StockBirthDisclosureV1.Hidden。StockAvailability_owner_reads_actual_pool_claim_and_restriction_cut_then_hides_revoked_scope 用实际 MVC Owner 错误过滤器比对字节。 |
| A2 | StockMovementService.SourceControl 的 ReadClaimStateWithinOwnerAsync 先按原命令过当前披露门。StockClaim_missing_claim_revision_and_command_have_same_body_as_revoked_original 比较不存在的主体、修订和原键与撤权。 |
| A3 | 普通库存读取在 OperationsAccessV1.InventoryStocks。可用量沿用 StockOperationsService.ReadAsync，Claim 原件沿用 StockPostingDisclosureV1.StockReader。 |
| A4 | OwnerPermissionRoutes 的 GET /api/wms/stock/v1/pools/{poolId:guid}/availability 精确登记。观察受影响权限反射与种子组。 |
| B1 | StockController 旧查询和调整仍使用原服务，WP10-03 原写者边界沿用。见 [写者台账](WRITERS.md)及库存查询和 StockMovementService 回归。 |
| B2 | N/A。旧 HTTP 入口和 DTO 原封闭格式未改。新增 GET 单独登记，前端旧列表请求继续使用原路径。 |
| B3 | WP10-04 新行为只用于已登记的来源动作、精确更正、续办以及独立可用量查询。[写者台账](WRITERS.md)记录各原入口的实际范围。 |
| C1 | 库存根、绑定、修订关联由 UUID 值和数值前驱决定。StockQueryView.matchesAvailability 按规范化 UUID 比较请求和返回目标。 |
| C2 | 新 GET 沿用 StockController 的 guid 路由约束。现有封闭库存请求的标识协议保持原验证。 |
| C3 | StockQueryView.spec.ts 的“查看精确生产可用量并按值匹配大小写不同的库存标识”和缺标识用例。 |
| D1 | 前滚给 executions 增加顶层事务列，给 claim_spends 增加关联原出库的恢复列。StockClaim_forward_migration_preserves_original_bytes_and_direct_acl 比对两张原表及所属 schema ACL。 |
| D2 | N/A。迁移使用两张原表沿用的授权。对象清单和迁移差异见交付报告。 |
| D3 | StockPosting_forward_keeps_old_originals_and_derives_receipt_usage_only_from_direct_original_acl 校验 PUBLIC、直接持有角色、纯成员及撤组。 |
| D4 | StockClaim_forward_migration_preserves_original_bytes_and_direct_acl 从冻结历史点迁到最新，比较原件摘要和 ACL。 |
| E1 | N/A。新增的是只读面板，现有命令恢复记录保持原路径。 |
| E2 | N/A。新查询没有提交键。原意图键的服务端行为由 StockPosting_control_source_exact_claim_hold_transitions_and_cas 复核。 |
| E3 | StockQueryView.openAvailability 同时核身份、请求序号、当前面板及池值。组件用例覆盖两库存切换、迟到结果和撤权清屏。 |
| E4 | N/A。该面板没有草稿。关闭、身份变化、选行替换、重载和分页经 clearAvailability 作废读请求。 |
| E5 | 新查询展示本地化的完整量、缺范围证明或查询失败。N/A 原决定拒绝和回滚提示，这些流程仍在原写命令内。 |
| E6 | 见下方比较表。StockQueryView.spec.ts 覆盖两侧都缺池标识、仅返回缺标识、空 UUID 和缺数量。 |
| F1 | SourceControl 和 SourcePosting 参加者只在原生 Owner 内追加。StockPosting_second_batch_overdraw_and_native_rollback_leave_no_original_or_source_usage 和更正回归核零孤儿。 |
| F2 | StockProfileExecutorV1.RetryPosting 只整笔重试确认中止的原意图。StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 注入两类 PostgreSQL 异常并验证原回执。 |
| F3 | StockPosting_second_batch_overdraw_and_native_rollback_leave_no_original_or_source_usage 核第二批不足回滚。StockPosting_control_source_exact_claim_hold_transitions_and_cas 另核重绑目标不足原份额仍有效。 |
| G1 | [采用边](ADOPTION.md)逐项登记任务定义的 19 张直接下游。[原 AC](AC.md)记录各业务出口。 |
| G2 | 已登记的库存过账和更正 Owner 调用共用门。真实查询入口使用生产同一 StockOperationsService，在隔离库用模拟专业覆盖验证实际池/Claim。 |
| H1 | StockClaim_same_transaction_savepoint_does_not_publish_a_revision 的主线红态为期望 0、实际 1。StockClaim_cut_issued_before_commit_excludes_late_grant 补测提前取得的切点，见 red-claim-retry.trx 与 green-core.trx。 |
| H2 | StockClaim_missing_claim_revision_and_command_have_same_body_as_revoked_original 和 StockAvailability_owner_reads_actual_pool_claim_and_restriction_cut_then_hides_revoked_scope 均通过，见 green-posting.trx。原键冲突沿用 StockPostingSourceLedgerV1 的当前披露校验。 |
| H3 | StockClaim_root_and_claim_locks_are_reused_and_reacquired_after_savepoint 通过，见 green-posting.trx。两个参加者共根、共 Claim 时累计 4 个事务锁，回滚保存点后再次参与累计 7 个。 |
| H4 | Claim 修订以原 Grant 命令和 Claim 身份为作用域。StockClaim_native_consumption_spends_only_its_own_binding_and_preserves_the_other_claim 用两个修订同为 1 的 Claim 核错目标，随后核原耗用份额和重复纠正。通过，见 claim-h4-verified.trx。适用的 RMA ETag 仍走原 Owner。 |
| H5 | StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping。red-continuation.trx 的红态为第 3 条先到时没有报缺前驱。补齐后以相同 InboxLocator 恢复，重发返回同一原结果，见通过的 claim-restore-retry.trx。 |
| H6 | StockClaim_restriction_union_counts_overlap_once_and_gaps_stay_unknown、StockClaim_native_consumption_spends_only_its_own_binding_and_preserves_the_other_claim、StockPosting_control_source_exact_claim_hold_transitions_and_cas。重叠量只扣一次，目录晚到为 UNKNOWN，各桶净额守恒。通过结果见 green-core.trx、claim-restore-retry.trx 和 claim-h4-verified.trx。 |
| H7 | N/A，本卡类型为 CODE。 |

## 界面响应匹配

| 比较字段 | 缺字段处理 |
| --- | --- |
| 选中池 id 与响应 poolId | 选中池需是有效的非空 UUID。返回字段需为自有属性、有效 UUID，且按值等于当前选中池。任何一侧缺失均丢弃。 |
| 身份、当前面板和读请求序号 | 读取前捕获身份，响应到达时核当前身份、面板和请求。旧请求的成功或失败均丢弃。 |
| COMPLETE 的状态及精确数量 | 状态是自有属性。六项数量各自存在、非空，格式为精确十进制文本。 |
| UNKNOWN 的状态、原因、可用量 | 原因须存在且非空，freeForNewClaim 是自有属性且显式为 null。缺失值不作为未知或 0 展示。 |

## PostgreSQL 探针入口

| 项 | 用例位置 |
| --- | --- |
| A1、A2、H2 | [可用量读取](../../../../CP6.Tests/Erp/StockAvailabilityOwnerPostgreSqlTests.cs#L35)、[Claim 原键和修订比较](../../../../CP6.Tests/Erp/StockAvailabilityOwnerPostgreSqlTests.cs#L66) |
| D4 | [前滚与原摘要](../../../../CP6.Tests/Erp/StockClaimCommittedPostgreSqlTests.cs#L114) |
| F1、F3 | [第二批不足](../../../../CP6.Tests/Erp/StockPostingSourcesPostgreSqlTests.cs#L70)、[Claim 动作](../../../../CP6.Tests/Erp/StockControlPostingPostgreSqlTests.cs#L70) |
| F2 | [原键重试与提交未明](../../../../CP6.Tests/Erp/StockSourcePostingPostgreSqlTests.cs#L72) |
| H1 | [同事务保存点](../../../../CP6.Tests/Erp/StockClaimCommittedPostgreSqlTests.cs#L16)、[双连接切点](../../../../CP6.Tests/Erp/StockClaimCommittedPostgreSqlTests.cs#L37) |
| H3 | [同根和 Claim 共锁](../../../../CP6.Tests/Erp/StockClaimCommittedPostgreSqlTests.cs#L85) |
| H4、H6 | [本 Claim 消费](../../../../CP6.Tests/Erp/StockClaimIssuePostgreSqlTests.cs#L14)、[准确覆盖并集](../../../../CP6.Tests/Erp/StockClaimCommittedPostgreSqlTests.cs#L54) |
| H5 | [补前驱与相同原定位](../../../../CP6.Tests/Erp/StockContinuationPostgreSqlTests.cs#L52) |
