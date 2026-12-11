# WP10-53 库存与运营入库取锁顺序探针

Main 线 DEV-2，执行方 CP6-EXEC，分支 codex/wp10-53。准入基线为 ea0fc58bb9c31927fc0a04b9690684c0e324caa8（#1412）。WP10-03（#1373）和 WP10-14（#1401）在主线为 DONE，合并提交均为本基线祖先。任务只采用其原过账与入库合同。 [原任务卡](../../task-plans/WP10.md#wp10-53) · [跨 Owner 锁序决定](../../decisions/DECISION-20261210-cross-owner-rc-admission.md)

## 探针结论

| 调查路径 | 实际取锁和事务结果 | 判定及证据 |
| --- | --- | --- |
| 公开 PreparePurchaseAsync 第二事务与带 Scope 的 Stock 预收集，同采购根 | 启动第二事务后验证同租户 OWNER_CALL 已提交，再观察实际准备写阶段。先到方持有同一 Stock 关系及 Canonical／叶集合。交换到达顺序后，后到方均在 IAM 等同一 singleton 的事务 ID，尚未进入运营／Stock／IN 业务锁区间。准备返回 READY，原许可查询读到已提交计划及原请求，状态为 UNKNOWN。 | 证伪该路径对可同时形成反向等待。final-resumed.trx 中 post=False、distinct=False 两种顺序。 |
| 公开 PostPurchaseAsync 与带 Scope 的 Stock 预收集，同采购根 | 实际经过 CommitWithinOwnerAsync、库存预收集、IN source／request 与原库存写入。两种到达顺序均先在 IAM 排队。两个事务结束后原许可查询返回同一 POSTED 请求及 SUCCEEDED Stock 操作。 | 证伪该路径对可同时形成反向等待。final-resumed.trx 中 post=True、distinct=False 两种顺序。 |
| 异采购根对照 | 两份模拟采购原件使用不同租户和 PO 根，共用同一 PostgreSQL 数据库。Stock advisory 地址集合不相交，运营与 Stock 仍持同一 T_Stock 关系 OID 的 ShareRowExclusiveLock。后到事务仍在 IAM 排队，随后各自完成。 | 证实共享物理表门与共享业务根是两个条件。final-resumed.trx 中 distinct=True。 |
| Stock 优先的现行 IN 准入参加者 | 在真实 Scope 和采购准入后执行 HoldPostedPurchaseForAdmissionAsync。原路径先取 Stock 关系与 advisory，再取 IN source、request，随后在同一外层事务经 QueryWithinOwnerAsync 和 Stock 原结果回读复核。该接线的回读沿 OperationsAccessV1.ActionAsync 取得权限，实际运行无运营关系门请求。 | 已运行的 IQC 入库参加片段没有 Stock → 运营表门的反向请求。final-resumed.trx 中 Stock_and_inbound_roots_reuse_physical_locks_and_reacquire_after_savepoint。 |
| 完工入库及生产倒冲 | 通过真实工单完工及委托调用进入 Receipt/post 和 Production/backflush，分别在实际写库存时观察 T_Stock、T_WorkOrder、T_InboundReceipt 的 ShareRowExclusiveLock。两条路径共用同一工单，观察到旧库存流水与 3 件完工、6 件倒冲的提交。库存写阶段无 Stock 来源 advisory 锁。 | 证实运营共同表门覆盖旧写者。样本只在工单和表域相交，未共享测试采购的 Canonical／叶或 IN 原根。final-resumed.trx 中 Completion_receipt_and_backflush_use_shared_relations_at_the_actual_legacy_stock_write。 |
| 通用封止与未运行的专业适配 | SealWithinOwnerAsync 在有计划分支先预收集 Stock，再调用来源闭合门，之后才取 IN 本地根。PRODUCTION／TRIAL 的协议登记或旧完工流水无法证明专业写者争同一业务地址。 | 封止仅静态对照。未执行的专业适配器、其他外层直接参加者及未纳入样本的业务链保留未证。 |

两个业务连接分别保留真实 Scope 授权和 OperationsOwner 授权。第三个连接旁观 pg_locks、pg_blocking_pids 及已提交事实。SQL 拦截器只在真实用例到达已知阶段时暂停，原生产 SQL、锁模式、隔离级别和业务提交决定均沿用主线。到货事件、库存专业依据和质量原件使用既有明确标记的隔离夹具，旧运营工单也为隔离样本。 [探针源码](../../../../CP6.Tests/Erp/StockOperationsLockOrderPostgreSqlTests.cs)

## 物理地址和顺序

| 锁阶段 | 地址及模式 | 核对方式 |
| --- | --- | --- |
| IAM 前缀 | cp6_authentication_v1.acquire() 汇入 cp6_platform_admin_guard_v1.root singleton。后到方的 transactionid ShareLock 等先到方同一个 XID 的 ExclusiveLock。 | pg_blocking_pids 只返回先到方，先到方无反向阻塞，等待方无列出的运营／IN 关系锁及 Stock advisory 锁。各轮记录 PID、XID、tuple 和模式。 |
| 运营关系门 | 同一数据库内实际 T_Stock、T_WorkOrder、T_InboundReceipt 的关系 OID，ShareRowExclusiveLock。 | 公开采购写阶段与两个旧运营库存写阶段均检查三张表。带 Scope 的 Stock 预收集与公开采购比较 T_Stock OID。 |
| Stock Canonical／叶及同批地址 | StockPostingSourceLedgerV1 按租户、锁类型和原业务身份生成 64 位物理地址。pg_locks 中以数据库、classid、objid、objsubid=1 表示，模式 ExclusiveLock。 | 在同根时精确比较两侧已取地址全集，异根时验证无交集。公开写者沿用运营前缀已取的 T_Stock 门，专用预收集先取缺失关系门再取 advisory。 |
| IN source → IN request | cp6_inbound_receipt_v1.source_roots 的租户／来源键和 requests 的租户／原请求 ID。两个函数分别 FOR UPDATE。 | 记录实际 SQL 顺序和根参数。已提交行由旁观连接按 tableoid、ctid 验证 FOR UPDATE NOWAIT 的 55P03。准备阶段可能在当前事务新建 source，旁观只对已提交 request 行作 NOWAIT。过账和 H3 对两行均取证。 |

现行公开写阶段的顺序为 IAM → 运营关系门 → Stock 预收集 → 采购当前门 → IN source → IN request。准备的首次事务只登记或复用原调用。实际过账在第二段本地根后由 PostSourceWithinOwnerAsync 复用已取得的地址并完成原业务写入。已证等待方向来自等待关系和锁地址，事务超时与确认回滚的 40001 仅作辅助记录。采购 PO 与 Stock 的前缀对照沿用 WP07-16。 [WP07-16 对照](../WP07-16/DELIVERY.md)

## 剩余出口与依赖边

本卡未发现同时可达的物理等待环，无锁序整改建议。WP10-53 在任务定义中没有直接下游，WP09-03 的既有采用边继续按原卡。实际专业签发及未运行入口保持未证。正式同原件业务链、真实库迁移与部署保留原验收和授权。

- WMS-STOCK-01 的 STK-TC-008 涉及库存同根关系和事务边界。本卡补充库存与 IN 的取锁证据。原 MOVE 双端守恒整例及 WP10-10 的接续交付沿用原映射。 [WP10-03 原 AC](../WP10-03/AC.md)
- WMS-IN-01 的 IN-AC-013、014、015、016 和 033 对应本次原计划读取、写阶段、原许可回读和 IQC 已实收参加片段。完整原输入、正式专业适配、丢提交回包和跨域联验沿用 WP10-14 的出口。 [WP10-14 原 AC](../WP10-14/AC.md)

## 本地验证

| 组 | 通过 | 失败 | 跳过 |
| --- | ---: | ---: | ---: |
| 新探针 | 8 | 0 | 0 |
| StockMovement | 21 | 0 | 0 |
| InboundReceiptProtocol | 4 | 0 | 0 |
| OperationsOwner | 21 | 0 | 0 |
| 总计 | 54 | 0 | 0 |

最终 TRX 为 trx/final-resumed.trx，SHA-256 a8270116f387c3af038c2aab7f81907ece096713b6eb2e48038dc3b5f90f1df6。StockMovementGlPostingTests 的 5 项通过，与 #1412 基线的期间门修复一致。最终组没有命中 MAIN-HEALTH-06 去向表里的已知失败。

同根过账的实测样本。IAM 等待 25196 → 21352。transactionid ShareLock 对 ExclusiveLock。等待方尚无运营／IN 关系门及 Stock advisory 锁。事务完成 25196=POSTED，21352=COMMITTED，40001=1。同一 Stock 关系 OID=20718。同采购根。Stock 地址=[-7343117116739652730,-3091309842522606301,5985568778058479374]，采购地址=[-7343117116739652730,-3091309842522606301,5985568778058479374]。

归档目录 D:/CP6-test-artifacts/WP10-53/exec-20261211T032427Z。编译使用本卡 work 目录、显式 DOTNET_ROOT 和禁用构建服务。PostgreSQL 18 及适用 HTTP 用例只使用 DEV-2 已核定端口。最终组按实际方法名预检四组，程序集哈希与执行过滤器一致。原始 TRX 中可按测试名核对等待、地址及事务结束。

## 总控复核与续做

- 同一候选的 [Draft PR #1413](https://github.com/GTX537/CP6/pull/1413) 已登记；本台账随同一 PR 交付，合并并核对远端采用后生效。
- 总控独立复核在新隔离 PostgreSQL 上定向执行 12 项，12 通过、0 失败、0 跳过；复核原回执末行为 FAIL，唯一 BLOCKER 是两条新探针将原键查询期望由 READY 改为 UNKNOWN。总控裁定确认该期望符合现行 Owner 合同，撤销 BLOCKER，结论按 **PASS_WITH_NITS** 登记。原回执：`D:/CP6-test-artifacts/WP10-53/coord-verify-20261211T105902Z/RECEIPT.md`；裁定：`D:/CP6-test-artifacts/WP10-53/coord-verify-20261211T105902Z/COORD-RULING.md`。复核方的流程 NIT 为首次席位状态输出超过单次回读上限，予以保留。
- 复核 TRX `D:/CP6-test-artifacts/WP10-53/coord-verify-20261211T105902Z/trx/coord.trx` 的 SHA-256：`eb95e3b7310c8a107765026bfbeae077d84a9fa6a1ecfec7d4f7c0c5bca34f3a`。执行方最终 54 通过、0 失败、0 跳过的范围见上文，未运行的专业适配路径仍未证。
- 执行方于 03:44Z 因宿主 bash fork 失败中断，10:46Z 在原席位和原会话续做；最终执行回执为 `D:/CP6-test-artifacts/WP10-53/exec-20261211T032427Z/RECEIPT.md`。

## 有效时间与预算

按执行派发原件计时，独立复核及本台账工作不计：首段 `dispatch-20261211/launch.ps1` 的最后写入时间 03:22:29.6829626Z 至中断时 `codex-run.jsonl` 的最后写入时间 03:44:01.5849333Z，共 1291.902 秒；首段无 `run.done`。续做段 `resume-dispatch-20261211/launch.ps1` 的最后写入时间 10:46:36.8543264Z 至 `run.done` 的最后写入时间 10:56:35.6983327Z，共 598.844 秒。两段合计 1890.746 秒（按整秒约 1891 秒）。补充卡按 M 卡上限 14400 秒登记，预算由 WP10-13 按授权划拨，剩余 12509.254 秒；未使用缓冲，低于 21600 秒强制拆卡线。
