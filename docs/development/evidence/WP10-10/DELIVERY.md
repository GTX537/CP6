# WP10-10 调拨请求、来源预算与本地整组移动

本轮 **BLOCKED**。本地基线为 `51f1056e12c6ff3572d87b5145a397ca7b8a6732`。仅交回首次缺席关闭的独立修复及预留联验。正式调拨请求、现场指令、阶段、来源入口和页面均未交付。未改变 Stock、容量、旧调拨写者、数据库或权限合同。未修改台账，也未执行远端操作。

## 阻塞证据

[调拨规范第 6 节](../../../design-handbook/modules/WMS-TRANSFER-01.md#6-唯一事务资源顺序与容量)要求按各根的准确换算，在同一容量域汇总整个阶段后核限并更新一次。原 [AC-TRANSFER-010](../../assessments/20261011/catalogs/operations.json#L102372) 和 [AC-TRANSFER-101](../../assessments/20261011/catalogs/operations.json#L103555) 明确包含两个位置映射到同一域。

隔离 PostgreSQL 18 实证保存在 `D:/CP6-test-artifacts/WP10-10/exec-20261223T155832Z/`。仓外 `CapacityProbe.cs` 使用已提交的两笔预留，先登记、整组核齐、保护，再经 `PostSourceWithinOwnerAsync` 一次过账。两根互换，第一根 4 EA × 11 KG，第二根分 6 EA 和 5 EA 两段，每 EA 为 4 KG。每处初始和最终都是 44 KG。只模拟外部专业来源、换算和规则证明，容量份额经真实服务登记，库存、授权、事务和预留保护均真实执行。此探针复现内部接口约束，未运行正式调拨 Stage。

|探针（前缀 WP1010Probe_）|期望与实测|
|---|---|
|shared_domain_both_legs|共同域 88 KG，双腿净变化为零。实际在 StockPostingCapacityV1.cs:53 拒绝 STOCK_CAPACITY_SOURCE_REQUIRED，域版本保持 3。|
|two_full_locations_zero_net|两域各限 44 KG。任一行先入对方都会暂时超过上限，整组净变化为零。实际在 StockPostingCapacityV1.cs:121 拒绝 CAPACITY_LIMIT_EXCEEDED，域版本保持 1、2。|
|two_locations_high_limit_control|两域各限 200 KG，同一构型成功。各域实物仍为 44 KG，版本分别由 1 到 4、2 到 5，每域更新三次。|

前两项在抛出验收失败前，已核实原容量快照、预留及库存执行等留存计数、库存实物及占用合计不变，未进入来源最终决定。详见 `red/logs/p001.test.log` 第 3–24、47–69 行及 `red/results/p001.trx` 第 10–11 行。测试源码只通过证据目录的 `Probe.targets` 进入修复前构建，未把失败断言改成通过条件。

- [正式 MOVE](../../../../CP6.Core/Services/Wms/StockKernel/StockPostingManifestV1.cs#L164) 要求两个库位不同。[容量域键](../../../../CP6.Core/Services/Wms/CapacityOccupancyStoreV1.Contracts.cs#L91) 包含库位。[过账目录](../../../../CP6.Core/Services/Wms/StockKernel/StockPostingCapacityV1.cs#L37) 按每腿实际仓位匹配，无法声明一个域覆盖两个位置。
- [库存参加者](../../../../CP6.Core/Services/Wms/StockMovementService.SourcePosting.cs#L153) 核对共同使用保护后逐行调用容量。每片在 [Mutate](../../../../CP6.Core/Services/Wms/CapacityOccupancyStoreV1.cs#L121) 内单独核限并升版。每笔事务只能打开一次容量会话。改变行序不能让两个满载位置先腾出空间。调整限额、漏报域、改用独立的模拟开账根或另记容量都会破坏原合同。
- 恢复条件为库存与容量 Owner 提供真实位置到共享域映射、全组各根换算和域头一次裁决，沿用库存原件与预留共同保护。由主控安排该内部缺口，复验上述场景后再续接本卡。未擅自修改依赖或指定新卡。

## 首次缺席关闭与写者边界

- [登记入口](../../../../CP6.Core/Services/Wms/Reservations/ReservationUseRegistrationControlV1.cs#L58) 只在有签发、未建组、首次缺席关闭时省去占用反查。[逐笔核对](../../../../CP6.Core/Services/Wms/Reservations/ReservationUsesV1.cs#L56) 仍逐一读取当前原件，核读权、环境、版本、绑定、谱系、范围及数量，按签发顺序给全部成员建槽。同一事务写组、槽、缺席决定、命令、审计和待发消息。关闭一笔仅封该笔，其他已绑定的槽仍需分别确认。
- 普通登记、核齐、保护仍核对完整选择内的全部已提交占用。已有组的缺席关闭、无签发、未登记旧入口、HTTP 请求形状和未命中披露保持原判定。[库存最终门](../../../../CP6.Core/Services/Wms/Reservations/ReservationUseGateV1.cs#L200) 要求每个决定均为 use，任何 absent 均阻止整组过账。旧 native 请求、按行执行、REP 直接移动和移动作业均未被登记为新写者。
- 分人操作时，后登记者必须能读全组。保护只覆盖已登记的预留，选择内的空余仍可能被他单占用。保护后若原库存池版本失效，原计划必须拒绝，按原键找回 EXECUTION_UNKNOWN，不得另起执行或推断已释放。F2 仍需由同一正式指令生成选择和库存计划。

## 原验收与剩余出口

|原项|本轮边界|
|---|---|
|006、007、054、055|仅验证预留组和库存入口的有关分项。完整选择、正式指令、原准备、Stock 回执与 RU02 补投仍归本卡联验。|
|010、101、102–104|共享容量域及按域净变化存在上述阻塞。有限零、无限、旧无限、未知等完整子门仍须验证。|
|001–005、008–009、011–036、097–100、105–106、112|需求和请求三段映射、独立审批、三坐标、30 拆 20＋10、未知不重占、多根整组、计量和质量仍未交付。旧实现不抵销本卡验收。|
|037–046、047–076|本卡保留具名在途坐标、本地未知及关闭分项。实际跨仓接收、差异、纠错关联和全路径恢复由 WP10-11 续验。|
|077–093、107–111、OPS-IF-018|本卡仍须交付 MAT 只读、原创建与永久关闭、当前权限、隔离和恢复。MAT 数量仍归 WP08-06，IN/OUT 无新增写入口。|
|094–096|导出、消费者和证据未核完，无独立完整导出责任卡的确认，不关闭原项。|

[任务定义](../../task-definitions.json#L19231) 中的 17 条直接后继边均保留。未将未完成分项转交下游，也未将单独探针计为 112 条原 AC 或 755 项必需连续场景通过。

|直接后继|续验范围|
|---|---|
|WP06-11|CP22 真实转单、原创建与关闭证明|
|WP07-12|委外发料预算与移交|
|WP10-06|库位停用、恢复和退役|
|WP10-11|跨仓在途、差异与全路径恢复|
|WP10-12|移动作业采用与恢复|
|WP10-18|成员树与整树移动|
|WP10-29|库位优化派发、停止和结果采用|
|WP10-31|补货执行、取消和完整阶段恢复|
|WP10-36|版模保管与实物使用|
|WP10-41|样品移动与借还|
|WP13-15|运营建议的真实执行回执|
|WP14-04|采购来料与供给更新|
|WP14-05|制造与领料|
|WP14-06|财务原义务与纠正|
|WP14-07|工程许可与实际采用|
|WP14-08|跨域撤权、未知与迟到|
|WP14-09|旧写者兼容与迁移回退|

## 修复和隔离验证

证据均在上文同一目录，重步骤逐一通过 `heavy-guard.ps1`。十项目 `dotnet build Verify.slnx -c Release /m:2 --no-restore`。修复前构建附加仓外容量探针，修复后构建撤下探针，两次各 0 错误、313 警告。测试使用 `eng/development/run-cp6-tests.py --no-build --jobs 1 --timeout-seconds 900 --ports 55952-55960`。各组过滤详见对应目录的 `partitions.json`。

- `red` 共 4 项，1 通过、3 失败、0 跳过。除两项容量阻塞外，首次缺席关闭在旧代码中因 USE_GROUP_INCOMPLETE 失败。修复前测试差异见 `first-close-red.patch`。
- `targeted` 共 17 项，16 通过、1 失败、0 跳过。使用组用例位于 [ReservationUseGroupsPostgreSqlTests.cs](../../../../CP6.Tests/Erp/ReservationUseGroupsPostgreSqlTests.cs#L688)。F1 在第 808 行的用例通过，抢空余时登记无留存，首次缺席关闭成功，按原键读回 CLOSED_NEVER_REGISTERED。对方真实释放后，登记、核齐、保护、库存过账仍均失败，没有 MOVE 流水。另验无签发关闭、漏报、错版、绑定、抢先登记与关闭、40001、提交回包丢失、撤权、跨租户及原键。
- F3 在隔离数据中预建 20 笔真实预留、21 条使用腿，逐笔 RU01 共 12,743 毫秒，一次整组核齐 619 毫秒，见 `targeted/results/p001.trx` 第 39 行。计时排除准备数据，不推算 500 笔上限。F4 验证后登记人只能读自己一笔时被拒，配齐读权后成功。F6 验证保护后空余被抢，过账报 STOCK_POOL_VERSION_CONFLICT，原键在另一连接仍返回两笔原保护，实物不变。
- 唯一未通过的保存点探针在原测试中直接断言底层日志不可见，错误被 OperationsOwnerV1.cs:322–323 包装为 AUTHORITY_FENCE_UNAVAILABLE。原测试差异保留在 `targeted-tests.patch`，失败见 `targeted/logs/p001.test.log`。后续单独核实日志可见性和实际预留恢复判定，不把底层读取当成已通过的恢复门。
- `scope-build` 仅更改上述探针，0 错误、236 警告。`scope` 只复测 [保存点用例](../../../../CP6.Tests/Erp/ReservationUseGroupsPostgreSqlTests.cs#L878)，1 通过、0 失败、0 跳过。其余 16 项复用 `targeted`，没有重复测试，合计 17 项预留行为有通过证据。保存点内、保存点释放后外层尚未提交、回滚到保存点、外层回滚均未读回已提交的预留决定。回滚保存点后，原提交回调检出实际写入已失效。
- **底层日志限制仍存在。** `scope/results/p001.trx` 第 10–13 行显示，保存点内和释放后，行的 xmin 与外层事务编号不同，[ReadCommitted](../../../../CP6.Core/Services/Integration/MainOwnerOperationJournalV1.cs#L36) 单独调用会读到本事务暂存行，回滚到保存点后不可见。[预留恢复](../../../../CP6.Core/Services/Wms/Reservations/ReservationViewsV1.cs#L110) 先查 [带 writer_xid 的命令](../../../../CP6.Core/Services/Wms/Reservations/ReservationStoreV1.cs#L177)，实际 restore 返回 RESERVATION_NOT_FOUND，useLookup 返回 UNKNOWN，独立连接无留存。直接日志断言仍属未满足项，未改公用依赖。后续调拨不得单独用该读取证明已经提交。
- 定向组实际 450 秒，超过建议的 3–5 分钟，未达 900 秒上限。六步合计等锁 1,732 秒，含等待的验证占比超过三分之一。未跑全量、其他业务组、前端、浏览器、真实库、迁移、目录生成、生产外部来源、远端 Actions 或部署。无新增迁移或页面。使用过的 55952–55960 端口复核无监听。
