# WP10-49 WMS 完整 Canonical Target 与正式映射提供者

## 实现不变量

- WMS 按可信租户、Site、仓库和稳定 Canonical Target 保存整个成员范围及 Mapping 决定。成员全集和准确版本出自 WMS 原件。目录可在 SPACE 来源为空或尚未采用时读取。
- 每个来源成员在一个前检中只出现一次。旧来源身份 S 与旧消费锚 B 同值，原运营锚 L 按 Mapping 决定及真实库位读取。缺成员、重复候选、身份冲突、无可靠前驱保持 UNKNOWN，禁止按编码猜测或创建缺失原件。
- 前检在完整范围读门之后，绑定原定义、映射、当前业务和控制版本、初始化能力及其依赖版。写入只追加原件和原结果。历史查回要求当前完整读权。效果前在外层事务复核，前检自身不授予采用、启用、库存或停止效果。
- CREATE 计划使用 WP10-01 已交付的隔离初始化能力，REUSE_EXISTING 读取原 L 与控制。前检不写 Native Location、WmsBin 或 SPACE 指针。停止控制提供 WMS 当前前驱，跨 Owner 停止的保护和结果仍交给 WP10-51。
- 原键按同键同体查回，有权读取原件后才报告异体冲突。读门复用仓、Site、库位全域与关联对象的当前权限。未命中与不可披露返回同一正文。
- 版本按受 PostgreSQL 事务锁保护的原件序列定位。截点的稳定摘要取自已提交事实，当前事务自写的来源记录或前检不参加读取。角色授权沿用对应原件直授及 schema USAGE。

## 实施顺序

1. 先在真实 Program 验证无源、未登记时的目录读取入口。随后覆盖完整成员、留痕、前检失效和权限同体。
2. 加入 PostgreSQL 只追加的原定义与前检原件，接入 Main Owner 事务、授权和操作原结果账。
3. 复用库位初始化与当前控制。提供独立读和复核接口，在库位页面消费目录。
4. 按派工卡预检、执行受影响集、补齐原验收对照及自查表。

## 开工与适用范围

总控通过 Codex CLI 派发 WP10-49，DEV-2 以 CP6-EXEC 登记 CP6:WP10-49。派工时间为 2026-12-07 10:20:33 UTC，3 小时时限至 13:20:33 UTC。开工远端 GTX537/CP6 的 main 为 6d1f7c4cc575d6558f9979638006ec75add19db6（#1393），无同名远端任务分支和 PR。

台账直接前置 S01-07、S02-00、WP02-03、WP02-10、WP02-13、WP10-01、WP10-47 逐项为 DONE。WP02-13 拆分余卡 WP02-13b 为 DONE。WP10-01 的剩余出口是 ILocationAdoptionDecisionsV1 所需正式决定、完整成员及 S/B/L 各版原件。WP10-47 提供单位与容量指标精确读取，CREATE 预案沿用 WP10-01 的初始化隔离和容量 UNKNOWN，规则或库存效果仍由各 Owner 在其最终效果点核验。

本卡互斥资源为 Main:WMS-MASTER-01、Main:warehouse-master、WarehouseController.cs、WmsBinDeactivator.cs、LocationListView.vue、WmsBinConsumerRetryFenceTests.cs。开工时 DEV-1 的 WP04-19 为订单设计卡，互斥资源 Main:erp-ord-owner。

执行期间远端主线推进至 5d39099c789bae138017b77bfa39677412c464ba（#1394 WP04-19）。这段差异共八个订单设计文档和台账路径，与本卡 19 个路径无交集。任务分支保留派工基线，验证范围继续对应实际候选产品文件。

- [任务定义](../../task-definitions.json) · [原卡范围](../../task-plans/WP10.md#wp10-49) · [状态台账](../../roadmap.json)
- [PostgreSQL 基线](../../08-postgresql-baseline.md) · [实施评估](../../assessments/20261011/implementation-assessment.json) · [WMS-MASTER-01](../../../design-handbook/modules/WMS-MASTER-01.md) · [operations 原验收目录](../../assessments/20261011/catalogs/operations.json)
- [WP10-01 接续与原验收出口](../WP10-01/DELIVERY.md#下一张卡怎样接入) · [WP10-47 原 Owner 目录取证](../WP10-47/DELIVERY.md#原范围与候选交付)

## 合同与采用界面

HTTP 前缀为 /api/wms/warehouse/{warehouse:guid}/space-targets-v1。仓库、目标、源身份和操作键用原生 UUID 按值比较。响应采用现有 WMS Owner 的 code、data 与 no-store。对象缺失、越权范围及错版本共用 404 SPACE_TARGET_NOT_FOUND。

| 动词与相对路径 | 调用条件及结果 |
| --- | --- |
| GET / | 当前 wms-location:query 的仓库完整可读范围，加 wms-warehouse:query 及已登记站点的普通源读权。page 每页最多 50 个目标，一个目标的成员不分页裁切。 |
| GET /{target} | 同一读门。可用 version 查精确历史定义。返回定义 ref、前驱 ref、Site ref、成员全集和 Owner 映射候选。 |
| POST /{target} | 另要求当前仓库编辑动作与完整仓库控制范围。提交原键、准确 expectedDefinition（初版为显式 null）、整个 memberIds 和显式 S/B/L 映射。CREATE 的 L 按计划分配，REUSE 固定原 L。成功只追加定义及原结果。 |
| POST /{target}/prechecks | 交回精确 definition、operationId、整组 memberIds 与 ADOPT 或 STOP。CREATE 额外核验当前新增动作、部门范围、层级策略和实际初始化能力。READY 返回固定 cut 与逐成员 Mapping ref，UNKNOWN 保留原目标和原键，STALE 表示前驱已过期。输出的 admissionGrant 为 false。 |
| GET /{target}/prechecks/{operation} | 读取前检并复核当前完整定义、仓、Site、源 S、消费 B、作业 L、本域控制和初始化前驱。成员范围或当前向量变化后，旧 READY 显示 STALE。 |
| GET /operations/{operation} | 原提交人按同一读门恢复原定义或原前检。原键异体在原件可读后返回 409 ORIGINAL_OPERATION_INPUT_CONFLICT。接到 OPERATIONS_OUTCOME_UNKNOWN 时按原键查回。 |

LocationListView 使用已选仓库的 WMS 目录，逐个显示完整定义与 S/B/L 计划。重复候选显示「映射待核实」。用当前仓库、身份和请求序号约束后到响应。目录可在正式 SPACE 源不存在时读取。已有唯一显式 Site 原绑定的旧仓和 WP10-01 已登记仓可发版，旧 SiteCode 回退不构成正式关系。

## PostgreSQL 原件与采用边界

cp6_wms_space_target_v1.definitions 保存定义版本、前驱、成员和 Mapping，prechecks 保存某定义上观察到的完整结果。不可变触发器沿用 Main 原件守卫，原键与审计复用 MainOwnerOperationJournalV1 并随外层事务提交。版本与 Mapping 摘要由规范化输入、真实前驱和固定向量产生。同一语义 cut 内相同成员的 Mapping ref 稳定。完整目标、来源、B、L 和规则控制各自保留自己的版本轴。

SpaceTargetDefinitionService 实现 ILocationAdoptionDecisionsV1。WP10-50 可用 PinAdoptionOwnedAsync，在同一外层写事务内先按准确目标、前检 ID 与 cut 锁定整个计划，再按返回顺序调用 LocationDraftOwnerV1.EnlistSpaceAsync。CREATE 走 WP10-01 唯一隔离初始化器，按计划层级和实体锚生成 DRAFT／QUARANTINED。REUSE 保留原 L、控制和数量。已采纳原键沿用 WP10-01 的历史读与恢复。真实 SPACE 封存、源批准、全组业务提交、来源停止及恢复由后继 Owner 衔接。

STOP 前检提供完整目标上的源 S 原始状态和原版、B 的确切前驱、L 的业务版本及本域控制版本。调用方按完整 M 引用该证据，选中停止集合 D，其余成员按 KEEP 处理。独立 Owner 的真实保护份额、停止切点决定、恢复结果及库存准入由各责任卡完成。

## 原验收对应与剩余出口

| 派工范围与验收 | 本卡结论 |
| --- | --- |
| 发布完整 TargetDefinition、Canonical 成员范围、S／B／L 原映射与能力版本 | 通过。真实 HTTP 的查回结果包含整个成员范围，REUSE 固定原作业锚，CREATE 给出唯一计划锚、能力及层级版本。 |
| 提供 CREATE、REUSE_EXISTING、STOP 的前检、当前前驱、原 Mapping 决定与固定 cut | 通过。相同 cut 返回稳定的 Mapping ref；成员、源原版、初始化或控制前驱变更使旧前检失效。原键可恢复同一结果。 |
| 空源与未采用仍可读，SPACE 可见子集不能拼造正式 Target | 通过。空源目录与明细读门使用 WMS 原件；缺成员和歧义为 UNKNOWN，全仓读权与逐成员读取在原件披露之前复核。 |
| SPACE 冻结前取完整证据，CREATE 与 WP10-01 共用初始化，REUSE 保留原锚与原控制 | 通过本卡提供者验收。新 PostgreSQL 用例将正式前检交给实际库位参加者，并检查初始化隔离和原控制。真实 SPACE 冻结及生产采用归下游。 |
| 不读 SPACE current，缺成员或歧义保持 UNKNOWN，部分授权不能取得完整 Target | 通过。使用缺 SPACE 当前指针的隔离夹具和真实 HTTP 的跨租户、部分权限、撤权和未命中同体测试。 |

| 原验收 | 本卡提供者覆盖 | 整条原验收的后续出口 |
| --- | --- | --- |
| MD-TC-013、MD-TC-037、主文第 2128 行连续场景 | 目录返回精确定义，前检和原键查询返回可定位的原件。 | WP10-50 接完整 GET→Precheck→Adopt→Operation→Resume，WP13-08 接 SPACE 源封存。 |
| AC-013、TC-036、TC-037、TC-038、TC-039 | 真实 Site 绑定、前驱和完整成员证据，旧逐位发布版按原比较域保留，缺映射保持 UNKNOWN，部分授权无法读取完整原件。 | WP13-01 验证真实历史源定位和 lineage，WP13-08 固定准确 Layout／Publication，WP10-50 复核实际采用权限和完整源。 |
| AC-018、TC-081 | 规范成员集合、不重叠当前目标、固定 cut、同键和同 cut 的原件读取。 | WP10-50 接跨操作者与传输键的整组防重和不可拆原子采用。 |
| AC-024、TC-071 | 真实 S/B/L，REUSE 稳定作业锚，CREATE 共享初始化，变更使旧前检失效。 | WP10-50 接库存引用影响、整组谱系和原发布结果。 |
| TC-034、TC-035、TC-091、TC-093、TC-147 | 前检保留规则、许可和控制的原 Owner，REUSE 读取现有控制并保持原锚原值。 | WP10-50 复验分域字段采用及旧规则属性与本域 Selector／人工限制的组合。 |
| TC-068、TC-069 | 源、B、L 和控制各版本分别固定。同源声明版的原始记录变化后旧候选失效。 | WP10-51 接真实源停止及恢复的版本和迟到竞争，WP10-50 接源同槽异义的立账和隔离。 |

原验收的身份、行号和工作簿单元格沿用 WP10-01 的 acceptance-originals.json、workbook-cells.json。原工作簿 SHA-256 为 c1bc30822a75df9735fc8945472e3bcaafcb26466cd8fcb052cae2aa823f722e。PAGE06 A18/A29 对应目录与原键，PAGE07 A18/A29/A43 对应完整成员和前检，PAGE08 AH18/A29 对应停止前驱，PAGE09 A18/A29 对应历史查询与恢复。上表归属本卡改变的段落。既有全目标去向按 WP10-01 原验收逐项表保留，整条联用未运行的状态保持 NOT_RUN。

| task-definitions.json 直接下游 | 采用点及剩余出口 |
| --- | --- |
| [WP10-50](../../task-plans/WP10.md#wp10-50) | 固定真实发布和 WMS 前检，接整组原子采用、B 镜像、映射原结果、outbox、恢复和回执。 |
| [WP10-51](../../task-plans/WP10.md#wp10-51) | 固定 STOP 完整范围及控制前驱，按 D／KEEP 采用真实 Owner 停止、恢复和未知结果合同。 |
| [WP13-01](../../task-plans/WP13.md#wp13-01) | 在 SPACE 源身份、lineage 入口读取 WMS 正式匹配，保留未知旧来源和真实映射版本。 |
| [WP13-08](../../task-plans/WP13.md#wp13-08) | SOURCE_FREEZE 固定 WMS 全成员原件、前检 cut 与能力版，并通过 SPACE 实际源封存和独立授权。 |
| [WP14-04](../../task-plans/WP14.md#wp14-04) | 用真实完整目标、初始化身份和采购检验入库原效果联验。 |
| [WP14-05](../../task-plans/WP14.md#wp14-05) | 用同一正式 L、控制和制造领料质量原件联验。 |
| [WP14-06](../../task-plans/WP14.md#wp14-06) | 固定原锚和影响，在退货纠正及财务关闭时核对原效果。 |
| [WP14-07](../../task-plans/WP14.md#wp14-07) | 工程许可、OA、真实 SPACE 封存和 WMS 全组采用闭环。 |
| [WP14-08](../../task-plans/WP14.md#wp14-08) | 跨域撤权、未知、迟到对各原件和控制切点的联验。 |
| [WP14-09](../../task-plans/WP14.md#wp14-09) | 授权后的真实旧写者兼容及前滚、切换和回退演练。 |

本地使用明确隔离的模拟业务数据，经 Main API、PostgreSQL 和现有初始化参加者执行。企业真实映射、已封存 SPACE 源以及跨 Owner 停止能力的正式环境采用由上表相应依赖边核收。

## 共用入口兼容性

| 共用文件 | 必要性与验证 |
| --- | --- |
| CP6.WebApi/Program.cs | 只登记新 WMS 提供者的请求作用域服务。真实 Program 的新旧 HTTP 路径均经原 Owner 授权管线。 |
| CP6.Tests/OwnerPermissionRoutes.cs | 为两个新 POST 声明精确动词和路由模板，权限反射组保留既有判据。 |
| LocationDraftOwnerV1.cs、LocationDraftOwnerV1.Space.cs | 复用同一个初始化参加者。正式 Mapping 计划在同一事务重绑当前操作者的创建权限；旧接口维持原请求和授权。旧消费栅栏、仓位及权限组检验原调用。 |
| LocationListView.vue、WarehouseMasterOwnerView.vue | 用现有页面选仓入口挂载只读目录和新可选插槽。原页面操作继续走原入口，相关组件规格覆盖原路径。 |
| IdentityDirectoryCoreCatalogV1.json | 打包最新 Core 迁移的审查目录。新增两个原件守卫触发器和迁移标识，IdentityDirectoryDependenciesV1.json 的 SHA-256 仍为 0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd。 |

使用先前主线程序保存的 WP10-01 原请求，与候选真实 Program 的两个未登记请求逐一对照。旧改名请求的 400 正文逐字节一致。草稿接口的 400 问题正文在去掉传输 traceId 后一致。旧路由差异为空。原始请求、状态、正文和逐条对照保存在本卡运行目录。

## 本地验证

隔离环境使用 .NET SDK 10.0.404、PostgreSQL 18.6 和 Node 20.19.0。编译目录、夹具及缓存置于本卡运行目录，构建关闭构建服务器。PostgreSQL 使用 55471–55473，固定 HTTP 使用 55474–55479。最终候选通过 18 个 .NET 分组的预检，共 383 个不同的测试方法，含参数化测试共 437 项用例，最终 437 通过、0 失败、0 跳过。端口采样越界数为 0。

| 范围 | 通过数及证据 |
| --- | --- |
| WMS 仓库、库位、初始化、旧消费栅栏与规则审批 | 89 + 58 项。旧合同的两个主线请求逐条对照。 |
| SPACE 旧发布、标准仓验收包及 WmsBin 兼容 | 67 项。首次 61 通过、6 项在类初始化失败，原因是外置编译目录缺少仓库验收包。补置与候选同内容的主线原件后，仅复测这 6 项，全部通过。首次和复测各自保留 TRX。 |
| 本卡目标定义、前检与真实 HTTP | 9 项，连同新迁移共 10 项，本卡定向组也有完整的 10 项通过记录。基线红态 HTTP 探针返回预期的 404。 |
| PostgreSQL 前滚迁移及迁移清单 | 23 + 7 项断言通过。迁移组的 TenantManagementPostgres 夹具在等待磁盘检查点时清理超时，保留进程退出码 1。数据库随后正常关闭，断言结果为 23 通过、0 失败。新迁移也已在定向组正常退出。 |
| 既有权限反射与种子 | 32 + 89 项，均为 0 失败。 |
| 非动态身份目录及 Core 最新目录守卫 | 63 项，含 Core 审查目录守卫 5 项。 |
| Web 三份相关组件规格与生产构建 | Vitest 54 通过、0 失败、0 跳过，vue-tsc --build --force 与 Vite build 退出码均为 0。 |

未跑，原因：席位并行。排除动态 HTTP 宿主的 NativeBrowser_actual_location_rule_BLOCKED_reauthorization_and_lost_response_recovery_preserve_original_facts、LocationRuleReview_actual_C02_TLS_decision_receipt_and_chain_preserve_originals_after_lost_ack、LocationRuleReview_actual_C02_TLS_submission_intake_lost_ack_and_read_only_recovery，以及 IdentityDirectoryConfiguredHttpMatrixTests、IdentityDirectoryConfiguredHttpPostgresTests 和 IdentityDirectoryHttpPostgresTests 三个身份目录类。

测试、迁移断言与夹具关闭、主线对照、端口采样和原验收快照保存在 `D:/CP6-test-artifacts/WP10-49/exec-20261207T102033Z`。逐组文件及完整 SHA-256 见 TRX-SHA256.tsv；开发红态和定向 PostgreSQL 原件见 red、directed-v5。前端最终 Vitest JSON 的 SHA-256 为 e228ed02d5c1631162abefb6285a68b4b61044562ab56cf72d47491c059c7408。构建和测试绑定候选树 6aab2a27b48d542e727d608a091a76cfd40666d5，最终提交在该树后的差异仅为本报告。

## A–G 交付自查表

| 条目 | 证据或不适用原因 |
| --- | --- |
| A1 | SpaceTargetDefinitionService.cs:269、417。SpaceTargetDefinition_HTTP_pins_full_roster_and_hides_originals_from_partial_scope 比较部分范围、跨租户、撤查询动作、旧版和未命中的 HTTP 字节。新目录不投影姓名、条码等受字段权约束的旧字段。 |
| A2 | SpaceTargetDefinitionService.cs:232、251。SpaceTargetDefinition_HTTP_pins_full_roster_and_hides_originals_from_partial_scope 对比命中但不可披露及未知原键。SpaceTargetDefinition_replays_same_original_after_40001_and_lost_commit_response 覆盖同键和异体。 |
| A3 | SpaceTargetDefinitionService.cs:269、293、320。目录复用 RequireMaster、MasterLocations、HasWholeLocationReadRange 和 PhysicalSiteIdentityReaderV1。真实 Program 的部分范围、撤权及跨租户测试走该路径。 |
| A4 | OwnerPermissionRoutes.cs:192。两个写路径均以 HTTP 动词和路由模板登记，运行 WmsPermissionAttributeTests 与既有反射组。 |
| B1 | WarehouseController.SpaceTargets.cs:8，LocationDraftOwnerV1.Space.cs:57。正式路由与既有路由隔离，初始化参数适配限 WMS 映射 Owner。运行既有仓库、库位、旧消费栅栏与审批组。 |
| B2 | LocationDraftPostgreSqlTests.cs:200 的真实 Program 回归与 WP10-01 主线原请求逐项相符。旧改名正文逐字节一致，草稿正文除传输 traceId 一致。见运行目录 LEGACY-CONTRACT-COMPARISON.tsv。 |
| B3 | 不适用。旧 CRUD、旧发布同步停用、旧消费重试与旧 Vue 写入保持原行为。新计划通过 WP10-01 已有参加者入口消费。 |
| C1 | SpaceTargetDefinitionService.cs:368、SpaceTargetDefinitionStoreV1.cs:47。类型使用 Guid／uuid，成员排序按值。LocationListView.spaceTargets.spec.ts:41 验证大小写不同仍准确对位。 |
| C2 | WarehouseController.SpaceTargets.cs:8、SpaceTargetDefinitionContractV1.cs:6。沿用 GUID 路由约束及封闭请求，保持既有 LocationDraftCommandV1 的输入校验。 |
| C3 | SpaceTargetDefinitionHttpPostgreSqlTests.cs:13 的真实 HTTP 用例以大写 D 形仓库 UUID 读取。 |
| D1 | 20261207100000_WmsSpaceTargetDefinitionsV1.cs:48。表直授仅派生自原操作表 ACL 与其 schema USAGE。SpaceTargetDefinition_forward_migration_preserves_originals_and_derives_only_direct_group_access 验证原表直授但无原 schema USAGE 的角色。 |
| D2 | SpaceTargetDefinitionMigrationPostgreSqlTests.cs:28。仅可读原仓库主数据的角色无两张原件表的直接权限。 |
| D3 | SpaceTargetDefinitionMigrationPostgreSqlTests.cs:44、66。PUBLIC、纯成员和默认额外授予均核对，真实组成员读写可执行，撤组后读失败。 |
| D4 | SpaceTargetDefinitionMigrationPostgreSqlTests.cs:15。隔离库从前一版迁至最新，旧 journal、仓库与源位逐行 SHA-256 不变。 |
| E1 | 不适用。新增页只读取目录，未创建原键或保存命令。 |
| E2 | 不适用。新增页无写请求及回滚重试。API 原键恢复另由 F2 验证。 |
| E3 | SpaceTargetCatalogue.vue:72、100。LocationListView.spaceTargets.spec.ts:59 验证身份切换时丢弃迟到响应。当前仓库和请求序号亦参与检查。 |
| E4 | 不适用。新增页无草稿。既有草稿页的原键处理未改，受影响集保留 LocationDraftView.spec.ts。 |
| E5 | 不适用于决定拒绝。目录失败有简体中文只读错误反馈，无执行或恢复按钮。 |
| E6 | 不适用于回执匹配。新增页对目录结果核验定义身份、版本、摘要和成员，缺少定义身份的实际组件用例见 LocationListView.spaceTargets.spec.ts:59。 |
| F1 | SpaceTargetDefinitionService.cs:152、SpaceTargetDefinitionService.Evidence.cs:119。保存点回滚后旧锁凭据失效并重新取锁。SpaceTargetDefinition_pins_ordered_complete_plan_for_one_outer_commit_and_rolls_back_second_member_failure 验证外层事务。 |
| F2 | SpaceTargetDefinitionService.cs:229。SpaceTargetDefinition_replays_same_original_after_40001_and_lost_commit_response 注入 SQLSTATE 40001 与 COMMIT 回包丢失，再按原键读唯一原件。 |
| F3 | SpaceTargetDefinitionPostgreSqlTests.cs:227。整组父子目标先提交候选父，再于第二个真实初始化入口注入拒绝，核对外层回滚零孤儿，随后同前检完成原整组。 |
| G1 | [直接下游表](#原验收对应与剩余出口) 覆盖任务定义十条依赖边。运行目录 DEPENDENCY-EDGES.tsv 保存逐条定义摘录。 |
| G2 | SpaceTargetDefinitionPostgreSqlTests.cs:64、117、227。真实库位参加者分别消费 REUSE、CREATE 与整组前检。真实 Program 和库位目录组件采用 WMS Owner 的接口。 |

## R1 同事务同根锁复用

从 `080e2433` 接续 `codex/wp10-49`，合入经远端核实的 `main@5d39099c`。合并带入 8 个主线文档和台账文件，冲突为 0。R1 的范围是正式 Target 采用时 Site 与库位层级的锁请求。原范围、验收及实际下游出口见[原验收对应与剩余出口](#原验收对应与剩余出口)。

正式计划在现有 Owner 锁序内取锁。先在读取 Site 原件时取得 `SHARE`，再在含 CREATE 的采用前检进入层级围栏时直接取得 `SHARE ROW EXCLUSIVE`。两个登记均写在已成功取锁之后，采用主线 `FiscalPeriodWriteGateV1` 与 `OrderSourceFacts.LockNative` 的 `pg_catalog.set_config(..., true)`。PostgreSQL 在保存点回滚时同步撤销之后取得的锁与登记。后续读取、初始化、提交重核仍验证 Site、层级原件和业务版本。

| 共用文件 | 改动必要性与旧调用方证据 |
| --- | --- |
| `PhysicalSiteIdentityReaderV1.cs` | 统一原件表的锁 SQL。正式采用显式启用事务局部登记，其余调用沿用 `EngineeringBaselineSourceFenceV1.Lock`。原 Site 租户、授权、触发器及原件摘要检查继续执行。 |
| `LocationHierarchyStoreV1.cs` | 增加正式采用专用的层级写锁入口。原 `Fence` 保留读写模式及 `ready()` 检查。 |
| `LocationDraftOwnerV1.cs`、`LocationDraftOwnerV1.Space.cs` | 正式 `MappingOwner` 共享初始化与提交重核沿用同一登记。手工创建、查询及旧 SPACE 决定继续调用原围栏。`LocationDraft_manual_creation_keeps_site_and_hierarchy_lock_requests` 验证旧锁模式。`LocationDraft_real_program_HTTP_closed_DTO_required_parent_level_and_durable_result`、仓库与库位回归、旧消费栅栏及首轮 `LEGACY-CONTRACT-COMPARISON.tsv` 验证旧请求、状态码和错误语义。 |
| `SpaceTargetDefinitionService.cs`、`SpaceTargetDefinitionService.Evidence.cs` | 在外层正式采用和效果读入口启用锁登记。普通目录、查询前检、STOP 继续沿用原路径。cut、已提交事实、当前前驱、完整成员与读门继续走原判定。 |

`20261207100000_WmsSpaceTargetDefinitionsV1`、`IdentityDirectoryCoreCatalogV1.json` 及前端路径相对 `080e2433` 内容相同。迁移、前端用例沿用独立复核原件，Core 目录因合并主线在 R1 单独复跑。生产采用与真实库迁移见原剩余出口。

| H3 阶段 | 红态 Site／层级 | 绿态 Site／层级 |
| --- | --- | --- |
| 保存点内连续锁定同一计划两次 | 4／2 | 1／1 |
| 回滚后锁定计划，再依次 REUSE、CREATE 至提交 | 9／3 | 1／1 |

红态层级在回滚重取后依次请求 `SHARE`、`SHARE ROW EXCLUSIVE`、`SHARE`。绿态在两个阶段分别只请求一次 `SHARE ROW EXCLUSIVE`，两个阶段的 Site 请求均为 `SHARE`。回滚使旧计划引用失效，重新锁定后 REUSE 保留原 ETag、业务版和控制版，CREATE 仍由原初始化参加者写为 `QUARANTINED`。

隔离 PostgreSQL 的 SQL 计数、用例结果、方法预检与逐组 TRX 哈希保存在返工运行目录。 [锁计数](<D:/CP6-test-artifacts/WP10-49/rework-r1-20261208T012343Z/review/probe-results.json>) · [红态 TRX](<D:/CP6-test-artifacts/WP10-49/rework-r1-20261208T012343Z/red/tests.trx>) · [目标组绿态 TRX](<D:/CP6-test-artifacts/WP10-49/rework-r1-20261208T012343Z/final-space-target/tests.trx>)

### R1 定向验证

红态在合并后的原实现上运行，1 项按预期因重复取锁失败。候选每组先按已审核清单执行 `--list-tests`，定向五组各跑一次，227 通过、0 失败、0 跳过。定向完成时间为 `2026-12-08T01:43:00Z`，受测源码树为 `ed7a979f131c819d8e7b0908a2cbc0b4c6b22082`。PDB 中六个产品源码文件及两个测试文件的 SHA-256 与工作区逐项一致。

| 组 | 通过／失败／跳过 | TRX SHA-256 |
| --- | --- | --- |
| 红态 H3 | 0／1／0 | `c94e6b8f29608f064201cfc3c7daf926201d99b25b03aae4b04f5ecf99810841` |
| Target 定义、前检与真实 HTTP | 11／0／0 | `f8cf421685031b7a8d878e34588fdabfe3ca5a89403d14f8913d9ea78779301f` |
| 仓库与库位主数据、初始化及 WmsBin 重试栅栏 | 90／0／0 | `b677139352b14511be56184ccee1676e364aa1ac85e28fde2442d903f7807b17` |
| IdentityDirectory Core 审查目录 | 5／0／0 | `a358f903280eec6657e5498d6a2324669eab4cf814e60c3d967f1644784475ed` |
| 权限反射 | 32／0／0 | `2a5e65f203aea0ef5cf80f521c973a0f51e95ea7dbc496311cb47f2d12901fd0` |
| 权限种子 | 89／0／0 | `e26bcfe730f236900e1401560a515847066795f8e0eb66eadeeb52d9c4d59e41` |

旧手工创建路径实测 Site 4 次，层级依次为 `SHARE ROW EXCLUSIVE`、`SHARE`。隔离 PostgreSQL 使用 55471，固定 HTTP 宿主使用 55474、55475，业务端口越界为 0。VSTest 控制端口单独登记。编译禁用构建服务器，测试脚本显式设置 `DOTNET_ROOT`。 [逐组原件](<D:/CP6-test-artifacts/WP10-49/rework-r1-20261208T012343Z/TRX-SHA256.tsv>) · [旧路径 SQL 计数](<D:/CP6-test-artifacts/WP10-49/rework-r1-20261208T012343Z/review/legacy-locks.json>)

独立复核的迁移组为 23 个断言通过、0 失败，夹具关闭等待超时，进程退出码 1，PostgreSQL 后续正常关闭。独立复核前端为 54 项通过，`vue-tsc` 退出码 0。本轮按源码和迁移目录的内容一致性复用这些证据。动态 HTTP 宿主和浏览器场景未跑，原因是席位并行。 [独立复核原件](<D:/CP6-test-artifacts/WP10-49/coord-verify-20261207T120519Z/RECEIPT.md>)

静态复核以核实的 `origin/main` 为基线。R1 的八个源文件逐段审查，原候选另外十二个产品与验证路径内容一致，本报告追加 R1 小节。工作流两侧静态检查无触发风险变化。收尾时 DEV-2 登记 `CP6:WP10-49`，固定端口监听为 0，外置编译输出及 PG 数据目录已删除，TRX 保留供总控复核。 [源码复核](<D:/CP6-test-artifacts/WP10-49/rework-r1-20261208T012343Z/review/diff-review.json>) · [工作流检查](<D:/CP6-test-artifacts/WP10-49/rework-r1-20261208T012343Z/review/workflow-final.json>) · [清理结果](<D:/CP6-test-artifacts/WP10-49/rework-r1-20261208T012343Z/cleanup.json>)

### R1 自查表

| 条目 | 证据或适用性 |
| --- | --- |
| A1 | `SpaceTargetDefinitionHttpPostgreSqlTests.cs:29`。真实 HTTP 用例比较不存在、零范围、跨租户和动作撤权的 404 正文字节。独立复核 `CoordProbes.cs:53` 另验证部分可读真锚。 |
| A2 | `SpaceTargetDefinitionHttpPostgreSqlTests.cs:107`。有权时的未命中与范围收窄后的原键、前检及冲突响应逐字节相同。`SpaceTargetDefinitionService.cs:232` 在读 journal 前执行范围门。 |
| A3 | `SpaceTargetDefinitionService.cs:270`。原 `RequireMaster`、`HasWholeLocationReadRange` 和 Site 权限检查仍为共用入口。真实 HTTP 范围和撤权行为见 A1。 |
| A4 | `OwnerPermissionRoutes.cs:192`。原登记以 HTTP 动词和路由模板定位，R1 权限反射复验。 |
| B1 | `LocationDraftOwnerV1.cs:79`、`:147` 和 `LocationDraftOwnerV1.Space.cs:60`。手工创建与旧 SPACE 保留老入口和围栏，正式 Mapping 显式启用。手工锁计数、仓库／库位及消费栅栏复验。 |
| B2 | `LocationDraftPostgreSqlTests.cs:200` 的真实 Program 封闭 DTO 回归。首轮 `LEGACY-CONTRACT-COMPARISON.tsv:2` 与 `:3` 对照同请求 400，草稿正文比较去除传输 `traceId`，旧改名正文逐字节一致。 |
| B3 | N/A。旧库位调用的锁、权限、错误和状态路径按 B1、B2 验证。 |
| C1 | `SpaceTargetDefinitionService.cs:372` 按 `Guid` 值排序与去重，候选完整性用例复跑。前端大小写匹配沿用 `LocationListView.spaceTargets.spec.ts:41`。 |
| C2 | `WarehouseController.SpaceTargets.cs:8` 仍使用原 GUID 路由约束和封闭 DTO，原请求合同见 B2。 |
| C3 | `SpaceTargetDefinitionHttpPostgreSqlTests.cs:13` 以大写 D 形仓库 UUID 调用真实目录。 |
| D1 | `20261207100000_WmsSpaceTargetDefinitionsV1.cs:48`。独立复核迁移 TRX 的 `SpaceTargetDefinition_forward_migration_preserves_originals_and_derives_only_direct_group_access` 核对原 ACL 直授与 schema USAGE。 |
| D2 | `SpaceTargetDefinitionMigrationPostgreSqlTests.cs:28`，独立复核迁移 TRX 验证仅可读原仓库主数据的角色无两张新原件表直授。 |
| D3 | 同迁移用例 `:44`、`:66`，验证 PUBLIC、纯成员、组内读写和撤组后失权。 |
| D4 | 同迁移用例 `:11`，前滚前后原 journal、仓库和源位摘要相等。迁移 blob 与独立复核候选一致。 |
| E1 | N/A。目录页为只读查询，原键由 Owner API 管理。 |
| E2 | N/A。目录页没有可重试的写请求，API 原键恢复见 F2。 |
| E3 | `SpaceTargetCatalogue.vue:72`、`:100`。原 `LocationListView.spaceTargets.spec.ts:59` 验证切换身份丢弃迟到结果，沿用独立复核 Vitest 原件。 |
| E4 | N/A。目录页没有草稿，既有草稿页仍由原组件负责。 |
| E5 | N/A。目录页没有业务决定拒绝流程，原只读错误提示见 `SpaceTargetCatalogue.vue`。 |
| E6 | N/A。目录页没有可提交意图或回执匹配。原组件缺身份字段与迟到响应的验证同 E3。 |
| F1 | `SpaceTargetDefinitionPostgreSqlTests.cs:238`、`:408`。外层提交、保存点重取、第二成员失败回滚以及零孤儿由 PostgreSQL 用例验证。 |
| F2 | `SpaceTargetDefinitionPostgreSqlTests.cs:469`。`SpaceTargetDefinition_replays_same_original_after_40001_and_lost_commit_response` 注入序列化失败和 COMMIT 回包丢失，按原键取回唯一原件。 |
| F3 | `SpaceTargetDefinitionPostgreSqlTests.cs:408`。`SpaceTargetDefinition_pins_ordered_complete_plan_for_one_outer_commit_and_rolls_back_second_member_failure` 覆盖第二成员拒绝、全组回滚、同计划恢复。 |
| G1 | [直接下游表](#原验收对应与剩余出口)与 `DEPENDENCY-EDGES.tsv:2` 至 `:11` 对应任务定义十条直接依赖。 |
| G2 | `SpaceTargetDefinitionPostgreSqlTests.cs:238`。真实 `LocationDraftOwnerV1` 在同一事务采用 REUSE 和 CREATE。正式整组消费者和环境接续归各自依赖。 |
| H1 | `SpaceTargetDefinition_committed_cut_excludes_same_transaction_definition_and_precheck`。在同事务暂存定义和 precheck，当前版本与锁定入口拒绝自写事实，第二连接看不到暂存定义。后续独立提交的新版本使原 cut 变为 STALE 且保留摘要。 |
| H2 | `SpaceTargetDefinition_HTTP_pins_full_roster_and_hides_originals_from_partial_scope`。有权时的缺目标、缺版本、缺前检及缺原键与不可读响应比较状态和正文。范围收窄后 STALE、UNKNOWN 与原键冲突分支均为同体 404。 |
| H3 | `SpaceTargetDefinition_shared_initializer_locks_each_root_once_and_reacquires_after_savepoint_rollback`。红绿锁计数、模式以及保存点回滚后旧计划失效证据见本节运行原件。 |
| H4 | `SpaceTargetDefinition_catalogue_works_without_any_source_publication_or_current_pointer`。A、B 拥有相同版本号。使用 A 的版本原件写 B 返回 `400 SPACE_TARGET_INPUT_INVALID`，随后读 B 确认原版。 |
| H5 | N/A。本卡提供固定 Mapping 决定和 cut，后版入站、缺口与补链由 WP10-50、WP13-08 采用。 |
| H6 | N/A。本卡没有跨桶转移或计量账。`SpaceTargetDefinition_rejects_subsets_and_ambiguous_mapping_without_creating_effects` 仍覆盖同一成员的歧义匹配返回 UNKNOWN 和零作业效果。 |
| H7 | N/A。R1 为 CODE 卡，实际锁序、采用及回滚由 H3 的 PostgreSQL 探针验证。 |

## 同 PR 台账登记与复核

- 交付候选 `1230cba53b18cbb379cfd8e6b9f808024845b9a6`，树 `6117c32958f9a8e98058a0d3498854cccbc580f2`；同 PR 台账登记见 [PR #1395](https://github.com/GTX537/CP6/pull/1395)。
- 独立复核对首轮候选 `080e2433` 判 **FAIL**：.NET 379/0、前端 54/0，但同事务 Site 重复取锁 9 次、层级 3 次且有 SHARE 后升级。完整性、cut 与前驱、REUSE／CREATE、读门同体、迁移断言及证据均通过；迁移组 23 项断言通过后夹具清理超时，进程退出 1。原件：`D:/CP6-test-artifacts/WP10-49/coord-verify-20261207T120519Z/RECEIPT.md`。
- R1 在真实 PostgreSQL 探针先复现红态，再取得 Site／层级各 1 次的绿态；五组定向 227 通过、0 失败、0 跳过。原件：`D:/CP6-test-artifacts/WP10-49/rework-r1-20261208T012343Z/RECEIPT.md`、`TRX-SHA256.tsv`。
- 总控依据 `D:/CP6-test-artifacts/WP10-49/WP10-49-REWORK-R1-CARD-20261208.md` 直接复核 R1 增量 diff，判 **PASS**：事务局部 `set_config(..., true)` 登记随保存点回滚；Site 一次 SHARE、层级一次 SHARE ROW EXCLUSIVE，无升级；只读路径 `forEffect=false` 不触达写锁，旧手工路径锁行为及错误码不变。裁定登记原件：`D:/CP6-test-artifacts/WP10-49/WP10-49-LEDGER-CARD-20261208.md`。
- 此为卡级 DONE 登记：待 #1395 合入受保护的 main，且总控核对远端同时包含候选和本台账提交后生效。`remote_main_sha` 暂存候选祖先，并非已经确认的远端合并 SHA。目标级原 AC、实际下游采用和未运行联用场景仍按[剩余出口](#原验收对应与剩余出口)分别验收。

### 有效时间与迁移登记

两轮均按 `launch.ps1` 最后写入 UTC 至 `run.done` 内完成 UTC 计算，首轮 6,204.979 秒，R1 1,434.977 秒，合计 7,639.956 秒；不计轮间等待、总控复核或本台账工作。M 卡预算 14,400 秒，未超预算。原件分别位于 `D:/CP6-test-artifacts/WP10-49/dispatch-20261207/` 和 `D:/CP6-test-artifacts/WP10-49/rework-r1-dispatch-20261208/`。

本卡新增前滚迁移 `20261207100000_WmsSpaceTargetDefinitionsV1`。迁移证据来自隔离 PostgreSQL 和模拟数据；真实业务库未迁移。
