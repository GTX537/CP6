# WP08-02 执行自查

参照 `COORD/EXEC-SELFCHECK-20261202.md` A–H。所有验证使用本地隔离 PostgreSQL、固定 HTTP 夹具或有标记的页面测试。后端证据在本卡证据根的 `logs` 及 `trx`。原验收范围见 [AC-CROSSWALK.md](AC-CROSSWALK.md)。

| 条目 | 证据 |
| --- | --- |
| A1 | `ResourceFactOwnerV1.ReadAsync` 与 `ResourceWriteGateV1.Facts.cs`。`Wp0802_postgres_fixed_http_original_fact_and_conflict_denial_match_absence_bytes` 对照实际 404 正文，跨租户由 `Wp0802_postgres_foreign_tenant_cannot_stage_or_recover_original` 验证。 |
| A2 | `ResourceFactOwnerV1.DiscloseAsync` 和 `ProcessAsync` 按原 Actor、命令、事实和当前 Site 核披露。后台撤权、缺失 Intent、缺失原键和缺失冲突对照见 H2。 |
| A3 | `ResourceWriteGateV1.ReadForFactAsync` 调用原 `ReadCondition`、站点读门与 `ResourceGateStoreV1.Fence`。最终资源门组覆盖资料、归属、生命周期、能力和原结果读取。 |
| A4 | `MesPermissionAttributeTests.ResourceGateOwnerRoutes` 按 HTTP 动词与模板登记。新动作目录无角色自动授予，最终权限反射与种子组回读。 |
| B1 | 新事实有独立动作。未登记机器继续用旧的状态、停机、创建和资料路由，`final-legacy` 覆盖原角色及动作。 |
| B2 | `Wp0801_postgres_unregistered_legacy_http_rejects_unknown_field_and_accepts_original_shape` 用主线与候选实际程序发送同形 DTO 及未知字段。证据为 `baseline-old-wire` 和 `final-wp0801` 的 JSON 校验正文及 TRX。 |
| B3 | 共用入口改动及旧写者关系见交付报告。现用编排、旧 DTO 与状态计量由既有设备及资源门用例复测。 |
| C1 | `ResourceFactPredecessorV1` 的 Actor、命令和事件使用 UUID 值，源谱系使用共用 `SourceCommandAsync`。前端复用 `resourceUuid` 比较。 |
| C2 | HTTP 延用 MVC UUID 路由和 DTO，版本走既有 `ResourceSourceStoreV1.Revision`。传输键、目标键、业务来源键及必需原键空值在 Owner 入口拒绝。 |
| C3 | `resourceFactRecovery.spec.ts` 的大写 UUID 用例通过。同一用例核错对象、错原键及迟到响应。 |
| D1 | `20261212002000_ResourceFactV1.cs` 按源表 ACL 的具名直授与原 schema USAGE 交集逐表派生。目录复放比对只新增本卡对象。 |
| D2 | 源版本读角色无法访问 Evidence、Intent 或回执。ACL 前滚用例验证版本只读角色、事实写组和来源绑定独立权限。 |
| D3 | `Wp0802_postgres_forward_migration_preserves_resource_original_and_derives_acl_from_direct_owner` 验 PUBLIC 和纯成员零直授、组成员可以读写、移除组失权和 RLS 跨租户拒绝。 |
| D4 | 同一前滚探针验证原资源 JSON 等字节。已审查的 343 个原迁移项、762 个函数和 2456 个原触发器在生成目录中逐项保留。 |
| E1 | `ResourceFactPanel.vue` 持久保存身份戳与原键，正文在原标签页内随同键冻结。Vitest 覆盖跨刷新恢复和换身份后作废。 |
| E2 | `ResourceFactPanel.spec.ts` 的确认回滚同键同体、返回编辑后换键、结果未知时只查原键的场景。 |
| E3 | `ResourceFactPanel.vue` 的 `inLock` 和 `apply` 绑定页面生命周期、身份、设备、原键及当前请求。测试覆盖迟到的异设备和换身份响应。 |
| E4 | 当前入口为已确认回滚返回编辑、成功终态清草稿、取消结束、切身份和卸载。上两种允许换键的动作仅通过清理原键的同一页面状态。未知的本地键在卸载后保留。页面测试覆盖返回编辑、终态和换身份。 |
| E5 | 终态拒绝显示前驱变动等业务原因。写入前 DTO／权限拒绝提示当前原因。确认回滚独立显示同键重试。 |
| E6 | 下表盘点请求与回执字段。 `resourceFactRecovery.spec.ts` 对每个 UUID 验两侧同缺和单侧缺。 |
| F1 | `ResourceFactStoreV1` 原件写入没有独立提交，Stage B 与 Main Owner UoW 原子合并。失效意图与事实、冲突和回执同事务。 |
| F2 | `Wp0802_postgres_confirmed_abort_retries_same_original` 的 40001／40P01 两个注入和 `Wp0802_postgres_lost_commit_ack_recovers_original_without_another_fact` 的 A/B 两段回包丢失。 |
| F3 | `Wp0802_postgres_stale_fact_predecessor_and_incomplete_conflict_leave_no_half_effect` 对第二成员前驱错误比较整个时间线和冲突原件摘要，再以完整成员完成。 |
| G1 | [交付报告](DELIVERY.md) 对应六条直接下游边及各自剩余出口，并附逐项原验收。 |
| G2 | 设备页面已接入本卡 Owner，固定 HTTP 验证实际路由。正式 OEE、报工和跨域采用各自沿台账边接续。 |

## E6 回执比较

| 比较 | 两侧字段 | 缺字段处理 |
| --- | --- | --- |
| 发出或重查原键 | machineId、commandId | 双侧 own property 后比规范 UUID。任一缺失、空串、null、undefined 或无效 UUID 拒绝。 |
| 已取得 READY 的续办结果 | intentId、evidenceId 加上述两项 | 已知 READY 身份时，双侧 intentId、evidenceId 必须成对存在并有效。首次收件要求返回完整服务端身份。 |
| 终态外层到终态原件 | machineId、commandId、intentId、evidenceId | 全部字段双侧存在且可规范化。缺一项即保留原键。 |
| 状态组合 | lookupState、intentState、retryMode、commandResult、status、decisionOutcome、拒绝时 errorCode | 状态只接受封闭组合。处理中要求明示 null，终态要求完整原件。拒绝原因须有非空错误码。当前比较无数字字段。 |

## H 对抗探针

| 条目 | 探针与验证 |
| --- | --- |
| H1 | `Wp0802_postgres_cut_excludes_own_writes_and_later_commit` 在同一事务写入并读切点，再用另一连接提交。另用 `Wp0802_postgres_current_resource_gate_rejects_a_self_written_effect_plan` 验证已提交资源门排除自写版本。 |
| H2 | `Wp0802_postgres_worker_cannot_replace_revoked_original_actor_and_disclosure_matches_absence` 覆盖 A 后撤销原 Actor 动作和当前披露权。固定 HTTP 探针复核原命令、事实和冲突子键的 404 正文。 |
| H3 | `Wp0802_postgres_resource_lock_uses_same_address_once_and_reacquires_after_savepoint` 记录真实 `pg_try_advisory_xact_lock` 参数，资源根相同地址第一次取锁一次，回滚到保存点后再取一次。 |
| H4 | N/A。事实写使用完整 FactPredecessor，条件不经 ETag 或 If-Match。错误有效事件和第二成员决定版本均由前驱探针拒绝。 |
| H5 | `Wp0802_postgres_out_of_order_source_keeps_one_lineage_and_preserves_human_end` 验证后版先到、缺前驱、同／换运输键恢复、同源版异体拒绝、补前驱和人工 END 后的来源冲突。 |
| H6 | `Wp0802_postgres_stale_fact_predecessor_and_incomplete_conflict_leave_no_half_effect` 验证重叠候选维持旧有效区间、读取显示 CONFLICTED、整组第二成员失败无半写、完整处置保留记录原件。具体 OEE 计量由 WP08-12。 |
| H7 | N/A。本卡为 CODE，设计引用见交付报告和 205 项原验收映射。 |

| 红态到候选 | 隔离对照捕获的回归 | 候选结果 |
| --- | --- | --- |
| H1 | 放行本事务写入后，原本应不可见的 Intent 被读到。 | 同一断言通过，另验证将来提交不可见和资源门拒绝自写效力计划。 |
| H2 | 跳过 403 同体映射后，实际结果变为 403。 | 原键、缺失子键与撤权探针通过，固定 HTTP 三类读键的状态码和正文相同。 |
| H3 | 跳过持锁登记后，同一物理地址实际取锁两次。 | 正常路径取一次，保存点回滚后同一地址取第二次。 |
| H5 | 改用错误的来源前驱版后，人工结束后的待核候选未形成。 | 原来源前驱一致，候选保留新观察，有效头保留人工结束。 |
| H6 | 移除全组成员比较后，不完整组被错误提交。 | 不完整组和第二成员错误均保留整个旧时间线。 |

隔离对照 `trx/mutation-h.trx` 执行五项并全部命中预期断言，SHA-256 `D0C88C1F08D6ED6843B5E9DF0783D2A4CBA2CDE391461D1202ED4374D3183CD4`。候选 `trx/final-new-recheck.trx` 15 项通过，SHA-256 `A5B9E33EB39B241EABC8AE0B88F0133C5E5B194273EAFC1564FD5D6885D878A2`。红态变更只存在仓外隔离副本。首个迁移反证见 `trx/red.trx`。
