# WP10-13 IN 不可变请求、来源计划与原结果协议

Main 线 DEV-1 的候选从远端 `4e8d81390433e03753ac1f9d47a2b2b512e272f8` 开始。S01-02、S01-05、S02-00、WP02-10、WP02-13、WP02-13b、WP10-03 均为 DONE。库存已提交切点采用 #1396 的 WP10-04。派工范围、验收和全部八个设计来源见 [原卡](../../task-plans/WP10.md#wp10-13) 及 [任务定义](../../task-definitions.json)。

原卡固定输入

- [PostgreSQL 存储基线](../../08-postgresql-baseline.md)
- [2026-10-11 实施评估](../../assessments/20261011/implementation-assessment.json)
- [WMS-IN-01 入库设计](../../../design-handbook/modules/WMS-IN-01.md)
- [事务与恢复修订](../../../design-handbook/remediation/03-transactions-and-recovery.md)
- [计划与物料映射修订](../../../design-handbook/remediation/05-planning-material-mapping.md)
- [恢复合同 schema](../../../design-handbook/remediation/assets/finance-recovery/contracts.schema.json)
- [Owner 采用目录](../../../design-handbook/remediation/assets/finance-recovery/owner-adoption.json)
- [运营原 AC 目录](../../assessments/20261011/catalogs/operations.json)

## 范围与验收

| 原范围或验收 | 实际实现与边界 |
| --- | --- |
| RequestRoot、Intent、StockPlan、OwnerCall、Manifest、分批身份 | 生产及试制请求按租户、发起人和原请求键唯一。采购在租户内按原 GR Operation 唯一。原输入字节、原调用、专业 Grant、准确清单、Stock 原准备和终态只追加。原 IN 收货号与库存 OperationId 分别保存。 |
| IN intent、GR intent、Stock EFFECT-2、行摘要 | 本域使用规范 JSON 按 IN intent 域摘要。采购保留原 GR hash、原父项和逐行子项。EFFECT-2 经原 Stock Provider 核定，逐行摘要走 Stock 清单绑定。 |
| grant／prepare／query／seal 和同资源参加者 | IN 先提交原调用，随后读取已提交的真实来源授权。冻结保留准确来源、区间与原 Stock 计划。Stock 预收 Canonical／叶，专业来源取门，再取本地份额根和请求根。最终物理数量经 Stock Owner；IN 凭证与终态随同一外层 UoW 提交。 |
| 准确 40／60 与原意图重放 | 隔离 Output100 的 `[0,40)`、`[40,100)` 原叶各入一次。重放返回原 Stock 操作号和 IN 收货号，累计量维持 100。重叠的 `[20,60)` 与另键的 `[40,100)` 被拒。 |
| 整 WO、默认仓／批次和不完整 adapter | 原 Output、行、Site、Warehouse、Location、范围、单位和 Lot 条件均由原合同绑定。库位查不到即拒绝。缺完整来源保持 FENCED，无意图、无 Stock 计划。现阶段产品注册表无专业来源启用，真实采购、生产与试制接续各责任卡。 |
| 当前无权、跨租户、披露及未知结果 | 使用可信租户与当前 Owner 读／写门。同键冲突及原结果均经对象定位和披露复核。已提交事实永久保留。40001／40P01 在原库存写事务上按同一 Work 键重试；COMMIT 回包丢失依据原键读回。只查不到关闭事实时保留 UNKNOWN。 |

已提交事实读取排除当前 PostgreSQL 顶层事务写入，并按快照复核可见性。暂存区间继续占用互斥保护，只有已提交的准确封闭证据才释放。库存余额与可用量仍由原库存 Owner 读取，本域没有库存可用量计算或直接数量更新。

## 入口和写者

| 入口 | 当前准入、原键和锁 |
| --- | --- |
| `POST /api/wms/inbound/v1/production-receipts` | 收货普通 query 门后，按当时的 post 与目的范围登记。原 `requestKey` 等于唯一 Idempotency-Key，重放按原语义键和摘要读取。 |
| `GET /api/wms/inbound/v1/production-receipts/{id}` | 当前普通读门与准确目的范围；回原输入版本和对象绑定强 ETag。 |
| `POST /api/wms/inbound/v1/production-receipts/{id}/prepare` | 在公开状态或冲突前先查当前读权，首登记查 post。只接受请求自身的唯一强 If-Match 和正确根版本、原输入摘要。保留原准备命令键，缺完整来源时回 FENCED。 |
| `GET /api/wms/inbound/v1/works/{id}`、`POST /api/wms/inbound/v1/receipt-results/query` | 按已提交 Work 或发起人原键定位。普通收货、Stock 原件、来源披露一并复核。不存在和越权返回同一 404 正文。 |
| `RegisterPurchaseWithinOwnerAsync`、`PrepareWithinOwnerAsync` | 采购参加者在可信同库事务中读原 GR 信封、准确授权、原逐行清单及原 Stock posting。生产／试制参加者按本域请求根及真实 MES Output 叶和 Grant。 |
| `CommitWithinOwnerAsync`、`QueryWithinOwnerAsync`、`StartCloseWithinOwnerAsync`、`SealWithinOwnerAsync` | 调用方持有原生 UoW。提交点复核当前动作、专业门和原 Stock Plan。关闭先保留原关闭调用，再使用类型对应的源证据，已有 Stock 计划走原 Stock seal。 |
| `ConfirmReceiptAsync`／旧入库页 | 未纳入精准来源登记的手工和旧收货仍经原入口，按旧合同处理。新查询面板可查看原请求和收货号，与旧草稿独立。旧场景由后端与前端受影响回归覆盖。 |
| `ReceivePurchaseWithinOwnerAsync`／`WmsReceiveServiceAdapter` | 旧采购参与入口登记为历史写者。真实 GR／PO 计划与新参加者的同库采用由 WP10-14 接续。 |
| `CreateFinishedGoodsFromWorkOrderAsync`、`ReceiveCompletedAsync` | 旧整 WO 与默认成品库仅属于历史入口。原 OUTPUT／Grant 分批的正式采用由 WP10-15 接续。 |
| `ReceiveInspectionWithinOwnerAsync`／RMA 物理收货 | 原质检与 RMA 的专用写者保留其原证据路径。实际 RMA 授权、库存和物理认领的组合由 WP10-22 接续。 |

`InboundService.cs` 追加可选来源注册表，以便已有 Owner 实例通过原 DI 进入协议。构造函数原默认参数后追加可选参数。分部类公开协议入口，既有方法用例维持原断言。控制器只追加绝对路径版本路由。权限反射按 HTTP 动词和模板逐条登记，旧登记及 Program 保持原调用关系。

## 依赖边和剩余出口

| 直接依赖 WP10-13 | 本卡合同的采用方式 |
| --- | --- |
| WP10-14 | 用实际 `PUR_GR` 原 Operation／原 GR 意图、PO permit、ArrivalSlice 和 IQC 证据接采购参加者。按同库原事务执行全行，保存原回执与采购账关系。 |
| WP10-15 | 用真实 FINAL_OUTPUT、准确 E/P 份额和 Grant 接生产及试制。完成开始、消耗、关闭阶段、全派送权威证明及原回执补链。 |
| WP10-22 | 采用原收货定位、披露、关门和同资源模式，RMA 保持独立原发运、退回和处置域。 |
| WP14-04 | 复演采购／GR／IQC 的原商业来源、原范围、容量转化与真实收货结果。 |
| WP14-05 | 复演生产、领退料、完工分批、质检和供应事件的端到端采用。 |
| WP14-06 | 联验 RMA、处置和财务按原收货及 Stock 结果回读；保历史原件。 |
| WP14-07 | 联验实际工程许可、现场、SPACE 与试制用途的精确身份和现场数据。 |
| WP14-08 | 用实际各 Owner 联验撤权、迟到、原键 UNKNOWN、消息互斥和完整补链。 |
| WP14-09 | 经批准验证环境切换、存量资料映射、正式启用与旧 writer 交接。 |

`task-definitions.json` 的九条直接依赖如上。派工备注同时列举 WP07-06，它通过 WP10-14 形成 GR 授权提供边。WP07-06 交付原 GR 授权、原 hash、叶和当前许可查询，WP10-14 将该提供者与本卡参加者在同一原生事务对接。

全量原 AC 及 R1 条目见 [逐项映射](AC.md)。源模拟只在隔离测试夹具，包含精确 Output、GR、质量与关闭证明；真实 PostgreSQL 运行收货、Stock、锁、权限、过账 Outbox 及原结果。原模块级生产验收和正式部署各按自己的责任卡复验。

## 验证

受验证源码树为 `d809e93fdc305eac0cf1280cd16ac2398cdc7553`。最终交付提交只进一步追加本卡文档证据。后端用 .NET Release 与 PostgreSQL 18。测试脚本显式设置 `DOTNET_ROOT`，关闭构建服务器。数据库夹具使用 55440–55451 的空闲端口，HTTP 夹具使用 55452–55464。各组均先列测试预检，再执行受影响集。

| 组 | 测试数 | 通过 | 失败 | 跳过 |
| --- | ---: | ---: | ---: | ---: |
| 本卡、入库、采购适配器和库存业务 | 342 | 333 | 9 | 0 |
| 权限反射、种子和迁移归属 | 175 | 175 | 0 | 0 |
| 库存原件、读取、租户移动、Outbox 与写入栅栏 | 5 | 5 | 0 | 0 |
| Core 审查目录 | 5 | 5 | 0 | 0 |
| 非动态身份目录 | 24 | 24 | 0 | 0 |
| 后端原始候选计数 | 551 | 542 | 9 | 0 |
| 入库前端 Vitest | 11 | 11 | 0 | 0 |

四项 `InboundProtocol_*` PostgreSQL 探针在最终业务组通过，包括原键同形字节比较、40／60、换键重执保护、两行第二行回滚、原结果、撤权、双连接快照及保存点持锁。前端 `vue-tsc --build --force` 和 Vite 生产构建通过。 [A–H 自查](SELFCHECK.md)

Core 生成器只增加本卡迁移、三个函数、四个触发器。依赖基线字节一致。本卡前滚探针在原收货头和行逐份摘要相等后，验证只授原权限直接持有角色，撤组后原访问失权。动态代理测试 `Stock_V1_adjustment_uses_current_authority`、`W620_lost_producer_and_FIN_commit`、`W636_lost_stock_and_finance_commit` 和 `IdentityDirectoryHttpPostgresTests`、`IdentityDirectoryConfiguredHttpPostgresTests`、`IdentityDirectoryConfiguredHttpMatrixTests` 的记录为“未跑，原因：席位并行”。

六个既有总账断言在固定远端主线的独立快照逐项同指纹复现。两个库存共用夹具失败 `PRIVACY_RESTORE_DATABASE_METADATA_MISMATCH` 与 `ConfigurationRejected` 也在固定主线的同类共用夹具中同指纹复现。候选的 WebSocket 超时与两个库存夹具用例各自单独复测一次，三项通过。按每个受影响用例的最后一次结果计，后端 551 项中 545 项通过、六项固定主线既有失败、零跳过。上表保留首轮统计。

验证原件位于 `D:/CP6-test-artifacts/WP10-13/exec-20261208T023649Z`。`validation-index.json` 记录各组计数和 TRX SHA-256，`main-comparison.json` 逐项记录两侧失败指纹，`new-probes.json` 记录本卡探针。`candidate-business/tests.trx` 的 SHA-256 为 `b5ea1970b6361eb30cbb3bd2aee265d3cde092fab3ffb7b735a001c1e680a538`。

## 工作区交接

集中审查覆盖原范围、授权与租户、事务与精度、迁移 ACL、敏感信息及改动路径。部分早期工具输出超过单次 20 KB 上限，后续状态和日志先落盘再分段查看。早期失效的编译产物已用独立干净目标重建，上表计数来自干净构建。

隔离库和本卡编译输出已清理。`cleanup.done` 记录 DEV-1 端口清理时无监听，`fixture-closure/` 保留夹具停库和版本证据。提交留在本地 `codex/wp10-13`，DEV-1 保留给总控复核。交接核对时 DEV-2 登记 WP05-39，INTEGRATION-1 已登记其总控复核。两张卡定义的互斥资源无交集。若两卡均更新 Core 审查目录，后合并卡按派工要求基于届时主线重生成。


## 同 PR 台账登记与复核

- 交付候选 `6b870ffa078ae059742f185cffd44f90910c37c4`，树 `f0f4b248416aecb8e8e7bb938864e3035a1adb12`；同 PR 台账登记见 [PR #1397](https://github.com/GTX537/CP6/pull/1397)。
- 复核 Codex 首轮和重跑均被 OpenAI 内容审核中断，未给出结论；原件分别为 `D:/CP6-test-artifacts/WP10-13/coord-verify-20261208T044300Z/INTERRUPTED.md`、`D:/CP6-test-artifacts/WP10-13/coord-verify-20261208T045337Z/`。
- 总控接手后裁定 **PASS_WITH_NITS**：静态审查六项 PASS；inbound 40/40，stock 292/301（9 项与主线同指纹），另有 4 项共享夹具冲突在候选与基线单跑均通过；migration 4/4、catalog 5/5、permission 175/175、Vitest 11/11，`vue-tsc` 退出 0。复核方独立探针未执行；动态 HTTP 因席位并行未跑。原件：`D:/CP6-test-artifacts/WP10-13/coord-verify-20261208T045337Z/RECEIPT.md`。
- 此为卡级 DONE 登记：待 #1397 合入受保护的 main，且总控核对远端同时包含候选和本台账提交后生效。`remote_main_sha` 暂存候选祖先，并非已确认的远端合并 SHA。WMS-IN-01 原 AC、实际下游采用和未运行联用场景仍按[剩余出口](#依赖边和剩余出口)分别验收。
- 严格前置为 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP02-13b、WP10-03；含拆分余卡且均为 DONE，已核对其候选为现有远端主线祖先。核对原件：`D:/CP6-test-artifacts/WP10-13/ledger-codex-20261208T0544Z/strict-prerequisites.txt` 与 `ancestry-check.txt`。

### 有效时间与迁移登记

按 `dispatch-20261208/launch.ps1` 最后写入 UTC `2026-12-08T02:34:25.4957185Z` 至 `run.done` 内容完成 UTC `2026-12-08T04:09:52.5316968Z` 计算，执行有效时间为 **5,727.036 秒**；不计总控复核及本台账工作。L 卡预算 28,800 秒，强制拆卡点 43,200 秒，未使用缓冲。原件位于 `D:/CP6-test-artifacts/WP10-13/dispatch-20261208/`。

本卡新增前滚迁移 `20261208030000_InboundReceiptProtocolV1`。迁移证据来自隔离 PostgreSQL 与模拟来源；未迁移真实业务库。
