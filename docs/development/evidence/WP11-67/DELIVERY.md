# WP11-67 财务 FX 历史读取的 ReadCommitted 准入

派工基线为 CP6 origin/main 606e5848472c38b2eaf2b05de20f29f82f8820ca。直接前置 WP11-10 已由 #1364 交付，候选 35498f81f0020907d722fa08ea270cb0e843227b 是该基线的祖先。台账中没有 WP11-10 的拆分余卡。本卡依照 [跨 Owner 事务隔离决定](../../decisions/DECISION-20261210-cross-owner-rc-admission.md) 追加 FX 历史准入。 [任务原卡](../../task-plans/WP11.md#wp11-67) · [WP11-10 交付](../WP11-10/DELIVERY.md)

## 准入不变量与调用合同

调用方在可信租户的同一个 CP6Context 和同一条 PostgreSQL 连接上开启原生 ReadCommitted 事务。先取身份共同根及 Scope 租约，再按决定记录的全序取本场景的采购、库存及入库根。FX 阶段先复用或取得原租户 gate，再由原 pin_context 一次钉住同一账套、当前成员和上下文三行。随后按当前普通读权、启用菜单和锁后上下文读已提交的原件。共享租户门检查实际持锁，三行登记依 PostgreSQL 事务与保存点回滚。调用者把 atCommit 回调登记在原授权最终复核处，在同一事务上执行。回调重读权限、上下文、账套、业务日及币种，超时和撤权按入口的隐藏合同处理。

| 追加入口 | 原件和返回 |
| --- | --- |
| ReadRateInConsumerForAdmissionAsync | 按租户、账套、Legal／Mode、Series 和完整 FxExactRef 读取原版本。复用原 Workflow、原精确版本引用生成器，返回精确原率文本。 |
| RequireChosenHistoryForAdmissionAsync | 按租户、账套、actor、context、选择 UUID 和 USE_SELECTION 读取已提交选择，校对原 Rate 引用。保留原历史选择的过期语义。 |
| ReadBoundInConsumerForAdmissionAsync | 以原命令、Owner、路由、用途和主体读同一 UoW 的 Intent、Use、Result、Binding，重用原回执解码与摘要生成器，校对原选择的摘要和率文本，返回原 Used。 |

四事实依据 uow 识别外层暂存写入。原 Series、Workflow、选择与上下文使用 PostgreSQL MVCC 判断可见性，按库存内核的 xmin 纪元方法排除顶层与保存点子事务暂存行。原 NativeTransaction 串行级别校验及原入口代码、签发、旧测试和原回执按 WP11-10 保存。准入事务只读业务原件，使用原 gate 和行锁。

## 原 AC 与剩余出口

| 依赖边 | 本卡证据和接续 |
| --- | --- |
| WP07-16 → WP11-67 | F09、F10、F11、F12 的采购历史读取子范围。现行真实 RFQ 流生成 FIN-FX-USE/1 原件，以相同选择、版本、命令、Use 与 Result 对照三条准入入口。WP07-16 把 RFQ 递归 FX／TERMS／FX_REFERENCE 和 PO 原绑定接到对应新入口，保留采购当前披露与原键合同。采购／Stock／FX／财税跨 Owner 反序由该卡凭真实入口验证。 |
| WP09-03 → WP11-67、WP07-16 | 经 WP07-16 采用同一事务的采购历史证据，复核已提交 IN／GR／Stock 原叶、QAP Context、自己的 Scope 和最终权限。F09、F12 的采购来源仅随实际接线覆盖。IQC 的业务正反验收由 WP09-03 完成。 |

WP11-10 的其他 FIN-FX-01 原 AC 出口沿其 DELIVERY 的依赖表接续。本卡证据用于 FX 提供者准入。正式采购和 IQC 采用、生产环境及真实库验证按各责任卡和独立授权处理。

## 逐项验收

| 原卡 | 结论与证据 |
| --- | --- |
| 范围 1 | FxPublicationOwnerV1.Use.cs:273、:287、:306 分别追加三个专用端口，所有旧入口与原 NativeTransaction 保持原调用级别。用例 Three_ports_match_original_rfq_facts_including_the_exact_reference_and_bound_result 包含旧 RC 三条拒绝。 |
| 范围 2 | FxPublicationStoreV1.cs:19、:31 复用 FX 租户门及原 pin_context，Use、Result 与选择等原件从锁后可见的已提交行读取。原读权、期限和上下文在同一事务最终点复核。 |
| 范围 3 | 原 RFQ 流产生实际四事实，以旧 Serializable 和同租户 RC 读取逐值对照。正式接线和回归责任按上表交 WP07-16、WP09-03。 |
| 正向 1 | 三支对同一 FX 版本、摘要、原选择和固定 RFQ 命令通过。原 Used 的金额用途、原率、UseRef 和 Result 整体相等。 |
| 正向 2 | 准入先因 advisory 等待生产实现的 Use 写者，提交后读回原选择与原结果。持锁时正式 FX 后继发布等待 advisory，撤员与上下文换档等待 transactionid。拦截器核实门与同一上下文只取一次，保存点回滚仅重取已释放的锁。FX、PO、RFQ 旧组通过。 |
| 反向 1 | Rate、选择和四事实暂存至释放的保存点，均返回隐藏响应。错账套、租户、版本、用途、缺子键及撤权与缺失的原正文逐字节相同。过期选择仍可历史读取，上下文时钟到期后，最终检查阻止提交。 |
| 反向 2 | 发布新率 0.000000000001 后，旧证据仍读回 1234567890123456.123456789012。新准入的 use_gate 调用计数为零。代码差异未涉及其他 Owner、旧测试或数据库结构。 |

## 验证与交接

本机 .NET SDK 10.0.404 Release、隔离 PostgreSQL 18，数据库端口 55440／55441，HTTP 55452–55464。旧 RFQ 与 FX 产品实现使用隔离的模拟业务数据，四事实与原件由真实 PostgreSQL 保存。双会话 Use 写入探针的采购结果标为模拟。真实采购原件另外由完整 RFQ 流生成。各组先 list-tests 后执行，编译仅本地运行。最终产品与测试源码树为 25ab5db699f0e16f32147616c5e0203259cf47a8，受影响集 196 项通过、失败 0、未执行 0。回归组只在最终 Release 候选运行一次。采用的主线对照、TRX 与自查见执行目录。

- [测试结果及 TRX SHA-256](<D:/CP6-test-artifacts/WP11-67/exec-20261210T064705Z/TEST-RESULTS.md>)
- [主线对照](<D:/CP6-test-artifacts/WP11-67/exec-20261210T064705Z/MAIN-COMPARISON.md>)
- [A–H 自查](<D:/CP6-test-artifacts/WP11-67/exec-20261210T064705Z/SELFCHECK.md>)

派工登记由 DEV-1／CP6-EXEC 在 2026-12-10T06:49:09Z 领取。候选保存于本地 codex/wp11-67，DEV-1 留给总控复核。WP07-16 的跨 Owner 完整锁序及 WP09-03 的 IQC 采用为待接续出口。部署、真实库迁移和远端采用均待各自授权与验证。
