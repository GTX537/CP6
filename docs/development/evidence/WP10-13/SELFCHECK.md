# WP10-13 执行自查

依据 `EXEC-SELFCHECK-20261202.md`。隔离 PostgreSQL 探针和构建原件由 [交付报告](DELIVERY.md) 索引。

| 项 | 证据或适用说明 |
| --- | --- |
| A1 | `InboundReceiptProtocolV1.cs:174`。分批探针对越租户、撤销来源可见性、未登记根及未命中 Work 分别执行；缺失和撤权由同一个 MVC 过滤器生成同体正文。 |
| A2 | `InboundReceiptProtocolV1.cs:152`。按原键定位后复用当前收货位置、源血缘、收货详情和 Stock 原结果的门；没有可读结果时与原键未命中同形。 |
| A3 | `InboundReceiptProtocolV1.cs:152` 调用 `OperationsAccessV1.RequireReceipt`、`TransferLocations` 及原 Stock 查询。新增路由进入既有 Owner 当前菜单和动作门。 |
| A4 | `OwnerPermissionRoutes.cs:178` 按动词和路由模板追加五项。权限反射和种子按受影响集验证，主线已有豁免条目未重排。 |
| B1 | `InboundService.Owner.cs:91` 与 `InboundReceiptController.cs` 的旧 Confirm 动作保留原路径。 `InboundServiceTests`、`WmsReceiveServiceAdapterTests`、旧入库 Owner 用例覆盖。 |
| B2 | N/A。旧入口继续使用原 DTO 及绑定器，本卡封闭 ProductionRequest 和 GR 原附件在独立路径解析。 |
| B3 | N/A。旧入库写流程无行为变更；本卡版本路由及写者登记见交付报告。 |
| C1 | `InboundReceiptProtocolContractsV1.cs` 的 CanonicalId 和 SameReference。分批探针用大写旧来源 UUID 绑定小写生产原件，按值经过准备、过账和恢复。 |
| C2 | `InboundReceiptProtocolContractsV1.cs` 的 WireGuid。外部命令键和源目标 UUID 只接受小写 D 形。 |
| C3 | `InboundProtocol_split_exact_source_replays_original_and_keeps_unknown_key` 验证外部大写拒绝且不改原件。 |
| D1 | `20261208030000_InboundReceiptProtocolV1.cs:98`。直接 grantee、原表 ACL 与原 schema USAGE；迁移探针分别给角色原表权及欠缺 schema USAGE。 |
| D2 | 同一前滚迁移探针验证仅有仓库主资料权限的角色不能读取 IN 原请求，欠缺原 schema USAGE 的角色不能写原事实。 |
| D3 | `InboundProtocol_forward_migration_preserves_history_and_derives_direct_receipt_acl`。故意加纯成员的默认表／schema／函数授权后迁移。PUBLIC 与纯成员直接授权为零，有效组成员读写通，撤组后失权。 |
| D4 | 同一迁移探针前后逐份比较旧收货头与明细摘要；迁移 Down 明确使用前滚。 |
| E1 | N/A。新面板只读原请求，不产生或重执提交命令。已发的读取与当前身份绑定。 |
| E2 | N/A。版本面板不提交新业务。未知时保留原键，按钮可按同键重查。 |
| E3 | `InboundReceiptView.vue:193` 与 `ProductionInboundOwner.spec.ts:92`。同时等待当前请求序号、原键和身份的匹配，旧键和旧身份的异步结果均丢弃。 |
| E4 | 版本面板的清空键、替换键、路由和身份切换均回到同一 clearOriginal。旧收货草稿走原 store／组件路径。 |
| E5 | `InboundReceiptView.vue` 的 scoped i18n。FENCED、UNKNOWN、已拒绝或关闭及原件不可读各有独立提示。 |
| E6 | `inboundOriginalResult.ts:14`。匹配前验证双方原键和状态存在且非空；POSTED 另要求收货号是自有非空字段。 `InboundReceiptOriginal.spec.ts:12` 覆盖两侧同缺、单侧缺、null、空串、继承字段及他键。 |
| F1 | `InboundReceiptProtocolV1.Participant.cs:87`。IN、Stock 过账与原终态随同一外层事务提交；分批探针在正式第二行失败时回滚第一行、库存和 IN 收货凭证。 |
| F2 | `InboundProtocol_split_exact_source_replays_original_and_keeps_unknown_key` 在最终准入真实产生 40001、40P01，按原 Work 重试。在实际 COMMIT 后注入丢回包，原键恢复无重复库存。 |
| F3 | 同一探针的 GR 两行。第二行写入前注入拒绝，原两行库存和 IN 凭证全部回滚；按原意图恢复后一次完成。 |
| G1 | [交付报告的直接边](DELIVERY.md#依赖边和剩余出口) 与 [94 条原 AC](AC.md) 逐条核对，另外记录 WP07-06 原授权提供路径。 |
| G2 | 真实 IN Owner 经既有 Stock 数量 Owner 过账。夹具登记明确标记的上游原件，实际业务来源由列明的直接依赖接续。 |
| H1 | **InboundProtocol_committed_cut_and_native_lock_registration_follow_savepoints**。同事务先写 Grant，红态 `inbound-directed/tests.trx` 的 SHA-256 为 `8c3648e7d44828315651c5abf0861cbb83d1db3c11b69da6064de2dfe9f90171`。显式排当前顶层写事务后 `inbound-probes/tests.trx` 转绿，SHA-256 为 `98ac6c59caa53b4e2e92f3f485d37fa5ebbe6232df98b8e8a46a1de0d09b11ab`。双连接验证提交前 cut 永远忽略该事实，新 cut 只见已提交事实。 |
| H2 | **InboundProtocol_split_exact_source_replays_original_and_keeps_unknown_key** 通过。存在但撤权、根未命中及 Work 子键未命中，经 `OriginalErrorBody` 字节比较。当前读门在暴露冲突、闭合或 UNKNOWN 之前执行。 |
| H3 | **InboundProtocol_committed_cut_and_native_lock_registration_follow_savepoints** 通过。拦截器分别记录请求和来源 `FOR UPDATE` 调用，同事务重复触达各执行一次，回滚保存点后各重新执行一次。 |
| H4 | **InboundProtocol_split_exact_source_replays_original_and_keeps_unknown_key** 通过。两个根具有相同版本与输入摘要，拿 A 的 ETag 准备 B 被拒绝，返回 412。 |
| H5 | **InboundProtocol_split_exact_source_replays_original_and_keeps_unknown_key** 通过。原来源缺失时 FENCED，真实型模拟 Grant 补齐后按原 Work 准备。大写原 Output UUID 与小写请求全程按值匹配。采购 GR 原 hash、IN 意图及库存效果分域，过账与按原键恢复后同一库存操作。 |
| H6 | **InboundProtocol_split_exact_source_replays_original_and_keeps_unknown_key** 通过。准确 40／60 两份总计 100，重复原意图只回原凭证。专业模拟目录再次给出重叠授权及另键原份额时，本域保护范围拒绝重复计量。 |
| H7 | N/A。WP10-13 是实现卡，原设计定在任务定义和设计手册。 |
