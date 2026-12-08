# WP10-05 自查 A–H

用例保留在 [切点隔离用例](../../../../CP6.Tests/Erp/StockSourceCutPostgreSqlTests.cs)、[迁移隔离用例](../../../../CP6.Tests/Erp/StockSourceCutMigrationPostgreSqlTests.cs)和 [窗口用例](../../../../cp6.web/src/views/wms/StockSourceCutDialog.spec.ts)。用例计数、哈希和红态到绿态的文件定位见 [交付报告](DELIVERY.md)。

| 项 | 证据或适用性 |
| --- | --- |
| A1 | `StockSourceCut_history_pages_replay_native_facts_and_reject_substituted_pages` 比较缺 cut／页、跨租户、专业披露撤权、普通 Stock 查询撤权的 404 正文。 |
| A2 | `StockOperationsService.SourceCut.cs` 的 `LoadSourceCut` 先通过作用域门，原键以租户、操作人共同定位。缺记录、其他目标和欠披露统一按同一 MVC 响应返回。 |
| A3 | `StockOperationsService.cs:25` 的普通查询事务、`OperationsAccessV1.Inventory.cs:33` 的库存范围及移动范围进入切点捕获和每次原件输出。 |
| A4 | `OwnerPermissionRoutes.cs:293` 通过 HTTP 动词和路由模板登记三个入口。反射与种子断言继续按原套件验证。 |
| B1 | 新路由、专用分页与切点原表。WP10-04 可用量复用切点提取，旧凭据、查询、命令及 DTO 由原入口处理。 |
| B2 | 现有 DTO 无字段调整。新增捕获 DTO 封闭成员，采用统一 MVC 解析。旧请求由原库存 API 与旧前端用例回归。 |
| B3 | 旧库存可用量改用扩展后的同一 `StockCommittedCutV1` 捕获语句，兼容结论由 `StockAvailability_union_and_committed_quantities_during_native_release` 和原可用量组覆盖。 |
| C1 | C# Pool、Cut 和 Cursor 使用 Guid 值，确切向量排序后逐项比对。前端 UUID 规范化后比较两侧。 |
| C2 | 捕获的单个 Idempotency-Key 要求原小写 D 形并等于请求 CutId。路径 Guid 读取沿用当前 WMS 路由。 |
| C3 | `回执比较拒绝两侧同缺或单侧缺字段，合法 UUID 按值比较` 包含大写响应及无效标识。 |
| D1 | `StockSourceCut_forward_keeps_originals_and_only_inherits_direct_acl` 核对直接表 ACL 和原 schema USAGE。 |
| D2 | 同一迁移探针证明只读局部原件的角色无法取得整套库存快照。 |
| D3 | 同一迁移探针核对 PUBLIC／纯成员零直接权限，合法组成员的实际插入、读回与撤组失权。 |
| D4 | 同一迁移探针逐字节摘要比对升级前后的原 Stock Execution。Core 审查目录用 PostgreSQL 18 实际生成。 |
| E1 | `StockSourceCutDialog.vue` 的 `remember` 保存原键、原请求及 identityStamp。重开按原身份恢复。身份变化使在途请求和原记录失效。 |
| E2 | `确认回滚后用准确原请求重试，第二次回包未明后仅可查原键` 验证确认回滚与 UNKNOWN 分流。 |
| E3 | `show` 校验身份、请求序号、目标 Pool、Cut、游标和摘要。下载也绑定当前快照。挂载和卸载控制迟到响应。 |
| E4 | 切点对话框关闭保留原待定请求。身份变更、已确定结果及已确定客户端拒绝调用同一存储键失效路径。确认回滚重试前先撤销重试标记。 |
| E5 | 五种语言的 `stockSourceCutMessages.ts` 区分捕获已回滚、结果未明和读取失败。未明使用原查询，已回滚可同键重试。 |
| E6 | `stockSourceCutPage.ts` 使用 Object.hasOwn、有效 UUID、非空摘要和有限整数。允许的空 RequestedUse、effectiveAt、首游标必须在契约中显式存在。Vitest 覆盖两侧同缺、单侧缺和大写。 |
| F1 | `StockSourceCut_same_transaction_excludes_pending_claim_and_historical_cut_keeps_its_amounts` 中捕获随外层事务提交或回滚，回滚后的原键查询为 404。 |
| F2 | `StockSourceCut_confirmed_abort_retries_same_key_and_commit_ack_loss_reads_original` 注入 PostgreSQL 40001、40P01 和 COMMIT 回包丢失。回执沿同键恢复。 |
| F3 | N/A。新动作只冻结读取结果，不取得或调整库存份额。数量端原分组仍由现有 Stock 回归验证。 |
| G1 | [采用边](ADOPTION.md) 逐行映射任务定义的 23 条依赖。 |
| G2 | `StockQueryView` 的库存切点、原页查询和 CSV 使用真实 Stock 读取端口。其他专业消费者各自接入。 |

## 回执配对盘点

| 字段 | 缺字段处理 |
| --- | --- |
| 意图 Cut ID、Pool ID、响应 Cut ID 和 Anchor | 必须有自有字段及非空有效 UUID，按值比较。任一侧缺失拒收回执。 |
| 结果 Schema、摘要域、内容摘要和页摘要 | 自有字段，必须符合已知原合同和非空摘要；后续页必须匹配第一次返回的内容摘要。 |
| 页序号、Cursor 和 NextCursor | 自有字段，必须是有效整数或对应的标准 UUID。只有协议定义的首／尾游标可为显式 null。 |
| Scope 与 RequestedUse | 库存窗口意图为一个真实 Pool 和显式空用途，响应同字段按值匹配。缺用途或缺有效日字段拒收。 |

## H 节对抗探针

| 项 | 探针名与结果定位 |
| --- | --- |
| H1 | `StockSourceCut_same_transaction_excludes_pending_claim_and_historical_cut_keeps_its_amounts` 在外层事务写入释放后捕获，保留提交前的 Claim30。提交后后继为 Claim20，原件仍为 30。双连接复用 `StockClaim_cut_issued_before_commit_excludes_late_grant`。 |
| H2 | `StockSourceCut_history_pages_replay_native_facts_and_reject_substituted_pages` 含缺切点、缺游标、跨切点游标、撤销源读取、无权时的有效向量冲突及导出。逐字节匹配。 |
| H3 | N/A。新读取路径不增加根的显式业务锁或锁升级。原有库存写者的事务内锁登记由 `StockClaim_root_and_claim_locks_are_reused_and_reacquired_after_savepoint` 回归。 |
| H4 | `StockSourceCut_legacy_negative_book_stays_unexplained_and_csv_quotes_fullwidth_formula` 以 A 池切点查 B 池，拒绝。历史分页探针另以旧游标查后继 cut，拒绝。 |
| H5 | `StockSourceCut_history_pages_replay_native_facts_and_reject_substituted_pages` 先交迟到页、缺尾页和跨切点页均无法验完整，按原切点补齐恢复并核同 digest。 |
| H6 | 同一分页探针复演 P100、R30、Q25 交 10 得 55。未来缺证探针返回 UNKNOWN 和 null。复用 `StockClaim_restriction_union_counts_overlap_once_and_gaps_stay_unknown` 的迟到占用状态探针。 |
| H7 | N/A。本卡为 CODE 卡。 |

`red-contract/Build.log` 保留新合同缺失的红态。`green-probes/tests.trx` 保留价格探针按默认动作字段策略实际可见的红态。夹具显式施加字段撤权后的结果见交付报告中的最终切点组。
