# WP10-07 库存预留请求、背书与分配

DEV-4，基线 `75902bec68e7b64a26810636254cf6323cadf2e4`，分支 `codex/wp10-07`。C1 授权在 Stock Owner 既有入口内做多位置适配。未改 WP10-04 的历史结论。前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP02-13b 和 WP10-04 均为 DONE，逐项核过 source 与 remote 为本地已确认 origin/main 祖先。依据为 [原卡](../../task-plans/WP10.md#wp10-07)、[WMS-RSV-01](../../../design-handbook/modules/WMS-RSV-01.md) 及原文第 51、53、711–746、761–797、914–936 行，Stock 原文第 374、518、890、1273–1276 行。

## 本卡行为

- 可信来源参加者在同一 CP6Context 和原生事务内按精确引用取得 H17、Demand/Release、Grant、来源版本、Scope、规则、当前准入与披露依据。请求由租户、Producer、ReservationRequestId 唯一确定。登记在途的需求区间，零库存效果。重新提交时原义相同则复用，异义拒绝。半开区间相邻允许，交叉拒绝。部分终态按原需求坐标的前段形成实际覆盖，残余必须指向先前原结果。登记与提交都检查累计额度，Stock 最终仍按自身来源账限制用量。
- `StockReservationPoolV1` 以租户、Site、产品、技术、货主、用途、基本单位和精度确定逻辑池，批次与位置保留在根和实际成员中。版本依据已提交的数量动作及真实行序列，冻结的向量还含逐行版本、仓位和根集合。锁内从 Stock 原生分录复算，要求选中区间的实际位置精确覆盖本次准入行，再沿旧入口逐行核版本、可见性、位置、质量及数量。保留单行原调用和旧原件编码。
- 预留、背书和分配分别有持久动作、不可变计划、准备及结果。按策略首个匹配规则和明示仓序，在完整原生切点内分段，核相同切点的五类限制。备选依次核 FEFO 或 FIFO、批和仓约束。手选审批在准备和最终决定点重核，批准快照与原意图同存。纯逻辑承诺无实物移动。背书将未背书份额依序映射到实际根，分配在自己的 RESERVED 上切片，保留前次承诺与背书历史。
- 原 UoW 先取得认证及 Stock 业务图围栏，再对登记和命令原件取同事务写锁，先按当前读权查历史。新数量效果预收集 Stock 的 Canonical、Grant、Claim 和根资源并重读原件与当前条件。调用 `ApplySourceActionWithinOwnerAsync`，只由外层提交。Stock、RSV 原结果、映射、审计、命令和各自 Outbox 同成同败。原键读取排除当前顶层事务，提交回调核实际原件。40001 和 40P01 沿用 Stock 重试，未确认提交只查原意图。
- 在现有出库路由页增加预留操作区。公开接口仍在 `/api/wms/reservations/v1`。按 Stock query、rsv-read、动作能力及专业范围共同判断。先验来源，再登记、草案、选案、准备与提交。页面分别展示新增实存占用、已承诺未背书和仅分配原占用。无权或无专业实例时不执行生产写入。

## 操作与回执

|入口|必须匹配的内容|缺字段处理|
|---|---|---|
|来源、登记及按来源查回|来源 Owner、id、version、digest，Producer、请求号与 RequestId|拒绝缺失或空值，不显示匹配成功|
|动作和计划|动作、请求、kind、方案引用、明确候选和选区数组|不能冻结未匹配方案|
|准备|同请求和动作、选案引用、Stock 和外层执行身份、意图引用及提交路径|禁止提交客户端拼接的替代动作|
|结果和查回|同动作、请求、执行身份、真实库存操作号、RSV 回执和已确认状态|保留 UNKNOWN，只允许查原键|

切换来源、编辑来源输入、按来源查回、身份变化和成功提交均在工作区统一清理对应草稿。手选修改丢弃旧方案和批准。原因、数量或批准修改使已回滚的重试键失效。写入前同步保存身份、定位、原键及正文摘要。按主规范第 185 行，敏感原正文只在内存中冻结，不写入浏览器持久存储。已确认回滚可同键同体重试。重挂载只按原定位查询，不重发数量动作。

## 采用边界

[原验收逐项核对](AC.md) 和 [旧写者台账](WRITERS.md) 记录已测及未测边界。新测试仅在隔离 PG18 采用明确模拟的外部提供者。生产未注入模拟服务，当前缺具名 `IReservationAuthorityV1` 时拒绝。实际 O-RSV-01 至 12、存量映射、生产切换、路由策略全生命周期、封闭、全 Use、投影修复、消息续办、导出及真实部署仍按原目标核对。本卡只消费当前策略，未改变旧出库或移动任务行为。不得据本次隔离验证启用重叠写者。

|直接依赖本卡的任务|保留出口|
|---|---|
|WP10-08|全 Use 登记、关闭、取消、释放与到期处置|
|WP14-04|采购来料、检验入库与供给更新闭环|
|WP14-05|制造追加料、报工质量入库与领料闭环|
|WP14-06|财务原义务、退货纠正与关账闭环|
|WP14-07|工程许可、OA 决定与 SPACE 实际采用闭环|
|WP14-08|跨域撤权、Unknown、迟到及恢复专项|
|WP14-09|PostgreSQL 旧写者兼容与迁移回退演练|

## 逐步验证口径

C1 验证目录为 `D:/CP6-test-artifacts/WP10-07/c1-20261219T230231Z/`，使用 .NET 10.0.404 和隔离 PostgreSQL 18.6。前置探针目录 `exec-20261219T224306Z` 保留同批两位各 15 的原失败。C1 将这条场景转入实际请求至分配的完整用例。

- 迁移前滚验证检查原件摘要、直接 ACL、撤组和不可变性。生成的目录与基线相比增加一条迁移和八个触发器，原条目未移除，身份目录依赖逐字节一致。按派工要求，仓外 `catalog/delta.json` 及全量生成结果供主控串行接合，`Review.targets` 将生成结果作为隔离构建的嵌入资源。共享目录未直接修改。
- `pg2` 定向 34 项全部通过，无跳过。包含本卡 18 项、WMS 权限 3 项、目录 2 项、库存原生提交观察与事务锁 4 项、其他直接关联的库存及路由回归 7 项。首轮 C1 的两条红态见 `pg1`。修正产品版本反例、缺字段错误码后均已转绿。
- 最终复查补足登记阶段序列化失败的整笔重试及已接受请求再次登记的状态，清理控制器成员命名告警。最终 `build5.log` 为十项目 Release，315 个警告、0 个错误，未见本卡新增源码告警。受影响的 `pg3` 单独复验 9 项通过，与上面 34 项不重复累加。
- `spec3.log` 中本页和旧路由组件 14 项全过，`type1.log` 的 vue-tsc 退出 0。浏览器用真实组件和隔离模拟回包验证两位候选、提交中刷新、只查原结果和单次发送，见 `browser/pending.log`、`browser/recovered.log` 与两张截图。未执行真实部署或生产环境验收。

## 共享迁移目录接合

C1 提交 `d3388a081db8c26e1c0db0b7da47a4d3a8774169` 时，共享目录仍由主控串行协调，上述仓外嵌入记录保留。本次按 CATALOG 派工，将 C1 官方工具生成的完整文件写入 `CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.json`。入仓内容的 SHA-256 为 `A89721F5A6D2CB1ABD2FDF1E6B398AD71314C5A9BB46751D9DD64AFB3112AC03`。

与已核主线 `75902bec68e7b64a26810636254cf6323cadf2e4` 相比，目录仅新增迁移 `20261219231000_StockReservationsV1` 及 `cp6_reservation_v1` 的 8 个触发器。`commands`、`demand_map`、`entries`、`outbox` 各增加 `authority_gate` 和 `immutable`。迁移由 356 条增至 357 条，触发器由 2484 个增至 2492 个，770 个函数均未变化。去掉新增条目及对应分隔逗号后可逐字节还原主线目录。此次未改迁移 SQL、授权、身份依赖或业务代码。

复用 C1 的 `pg2/results/p002.trx`。PostgreSQL 18.6 上的 `Reviewed_catalog_matches_packaged_migrations` 与 `Identity_dependencies_match_the_reviewed_definitions` 均通过，0 失败、0 跳过。已核对生成原件、C1 的 `Review.targets`、项目资源逻辑名、保留程序集中的目录与身份依赖字节、迁移及门禁源码和 TRX 摘要。此次只将相同资源从仓外接入仓内，未重跑构建或测试。实际合并树由独立复核席验证。

## WMS 操作目录接合

MENU 接续基于 `866ab6a574c58bc8dc3474dff45cd48474501e5c`。原业务用例在 ReservationOwnerPostgreSqlTests.cs 第 122–126 行显式配置操作，不能证明新租户的默认目录完整。核实菜单 403 已登记读取库存，但缺七项预留操作及真实 Stock 新效果所需的写入操作。本次仅补 OwnerActions 可选定义。管理员及标准角色的默认授权集合未增加这些操作，实际授权仍须走既有 IAM 流程。

|wms-stock 操作|中文操作名|使用位置与本次结果|
|---|---|---|
|rsv-read|读取库存预留|ReservationOwnerV1.cs 第 33–36 行和 OutboundRoutingView.vue 第 6 行，登记为可选操作|
|rsv-operation-read|查询预留操作原结果|ReservationOwnerV1.cs 第 35–36、106、280 行，登记为可选操作|
|rsv-register|登记库存预留请求|ReservationViewsV1.cs 第 81–84 行及 ReservationOwnerV1.cs 第 169 行，登记为可选操作|
|rsv-plan|制定库存预留方案|ReservationOwnerV1.cs 第 196、218 行，登记为可选操作|
|rsv-prepare|冻结库存预留方案|ReservationOwnerV1.cs 第 258 行，登记为可选操作|
|rsv-commit|提交库存预留与背书|ReservationOwnerV1.cs 第 288 行，登记为可选操作|
|rsv-allocate|分配已背书库存|ReservationOwnerV1.cs 第 196、219、259、288 行，登记为可选操作|
|query|读取库存|WmsPermissionSeed.cs 第 127 行已有定义，沿用且不重复登记|
|edit|执行库存写入|StockMovementService.SourceControl.cs 第 59 行在新增效果前要求此动作，补入库存共享操作目录|

既有操作的名称、排序和授权均保留。对于只有角色记录、没有操作定义的历史异常，自动补定义会使原未通过的 Stock 权限检查生效，因此这八个新增项遇到该情形时保持原状。原有配置入口和判定依据见 [写者台账](WRITERS.md)。未改预留业务、前端、共享迁移目录或提供者接线。

本次在十项目 Release 构建后定向执行 3 项，3 通过、0 失败、0 跳过。新增 `WP1007_stock_actions_are_selectable_per_tenant_without_implicit_grants_or_restart_changes` 在隔离 PostgreSQL 18 中用实际启动种子处理三个租户，按原 IAM 测试会话读取授权编辑器。新租户的九个必要选项各一条，两个附加角色聚合后未获得这些权限。重复启动不重建定义、不改变已有名称、排序、授权或缺定义的异常记录。既有 WMS 权限登记检查和查询幂等用例同时通过。输入和结果见 `D:/CP6-test-artifacts/WP10-07/menu-20261220T001421Z/` 下的 seed-before.json、seed-after.json、build-verified.json 和 pg2/summary.json。C1 业务与目录结果按原边界复用，生产授权和专业提供者采用仍分开核实。
