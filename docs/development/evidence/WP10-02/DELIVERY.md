# WP10-02 库存身份、来源根及组合资源注册内核

R1 交付范围是已登记的 WMS-STOCK-01 profile、原生资源计划执行器、WMS-IN 出生身份及 REP → Transfer → Stock。其他 Owner 列入未纳管登记；计划一旦涉及其写者，即拒绝新效果。

## 总控首轮复核返工

返工以 b863907a176dfb17d282efde3634d58ff2763627 为起点。总控复核记录在 D:/CP6-test-artifacts/WP10-02/coord-verify-20261203T181635Z/RECEIPT.md。独立复核中的同键双连接、第五触发器、依赖边、组合树 133/133 按原记录复用。

| 阻塞 | 修正与证据 |
| --- | --- |
| 认证门及其他 X 关系上的原生触发器 | [原生触发器登记](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileRegistryV1.cs#L49) 逐表列出已登记集合。认证根登记空集合。Scope 围栏和 31 个非 T_Stock 的公开 X 关系分别验证原迁移触发器的集合、启用状态、DDL 和函数摘要。取齐关系锁后在首次会更新认证根的取锁操作前重核目录。 |
| REP 把可读的已占键报成缺键 | [读取占用原件](../../../../CP6.Core/Services/Wms/Replenish/ReplenishPlanningOwnerV1.StockProfile.cs#L63) 按原保存文档的类型复用普通读门再比较动作和摘要。可读 dispatch 键占用返回原 409 REP_COMMAND_CONFLICT，范围收窄后与缺键 404 的正文同体。 |
| 未登记 RMA 的错配报成缺键 | [原物理命令查询](../../../../CP6.Core/Services/Wms/RmaFormalOwnerV1.PhysicalRegister.cs#L125) 对已存在的未登记申请重新检查原绑定。A 有可读命令而以 B 查询，HTTP 返回原 403 OBJECT_FORBIDDEN。真实缺键保持原 NOT_OBSERVED。[旧入口逐项盘点](WRITERS.md#返工的旧入口逐项盘点) |

### 目录校验分支盘点

| 目录分支 | 关系与判定 |
| --- | --- |
| 库存、Transfer、REP 的 24 个租户/环境关系 | 仍核对原定的 immutable 或空触发器集合，以及原外键、约束、唯一索引、规则和 ACL。S 模式的租户/环境关系也经过这个分支。 |
| T_Stock | 仍按原证明核对四个必需触发器和合法库存 V2 的第五个触发器。 |
| 其他 33 个 X 关系 | 认证根、Scope 围栏、31 个旧公开关系均按逐表白名单核对。认证根和 MES 序号是显式空集合。任何未知、额外、缺失、停用或定义不符的业务触发器都拒绝。数据库自动生成的外键内部触发器属于原生约束，目录白名单核对的是独立触发器写者。 |
| 剩余 11 个 S 关系 | 旧主数据只读围栏和 Scope environment。这些表在本 profile 仅用于查准入事实和持锁；它们的签名仍进入目录快照。只读 S 分支是唯一直接接受的分支。 |
| 成员查询的默认 true | Predicate 的默认值覆盖整租户/环境集合，用于刷新所需的完整根、份额等母目录。它决定预读行集，触发器仍按关系校验。 |

隔离 PostgreSQL 目录原件 catalogue-red.txt 包含 34 个 X 关系（含 T_Stock）的实际目录，用于把已知触发器逐项对回对应迁移。首轮复核标记的允许分支缩至只读 S。计划阶段、关系锁取得次序、容量与终端写入沿用原实现。

### 回执比较盘点

| 回执位置 | 比较依据 | 缺字段处理 |
| --- | --- | --- |
| REP 登记终态和原占用键 | 原 actor 与键定位命令，原 resultId 定位保存版本，订单原件经 Visible 和备注投影，正文逐字节比较。 | 缺键、原版本不存在或原正文不可完整披露走稳定 404。匹配终态才可按该原键重放库存结果。 |
| Stock 原 operation | 通过有权限的原 order 根据原登记的调拨请求找准确原 operation 和 Receipt，再核对两腿、根份额及 Claim。 | 缺少原回执、原 operation 不符或任一被引用对象不可披露时返回稳定 404。 |
| RMA 原 physical command | 按非空申请 UUID 和原 command UUID 查询，校验原操作者、申请及原实收、流水与池读权。 | 缺少供匹配的原结果不能作为一次成功查回；登记与旧对象按 [原键恢复表](RECOVERY.md) 各自处理。 |

E6 的浏览器回执匹配与 Vitest 不适用。返工在 PostgreSQL、服务 Owner 和 HTTP 边界验收，未增加前端回执比对。

### 定向验证

修正产品提交 `2a931c0b4e936c6eb7845e7104597ffe74ff8030`，定向源码树 `96af23324408c643ab166f5a6a814c3742aece27`。隔离回环 PostgreSQL 18.6，Release SDK 10.0.404，先验证原候选的 3 项失败，再运行返工定向。测试固定串行。

| 纳入仓内的复核用例 | 原候选 | 修正后 |
| --- | --- | --- |
| [StockProfile_review_rejects_an_unknown_authentication_gate_trigger_before_effects](../../../../CP6.Tests/Erp/StockProfileReviewPostgreSqlTests.cs#L17) | Failed | Passed |
| [StockProfile_review_visible_dispatch_key_conflicts_and_hidden_key_matches_missing](../../../../CP6.Tests/Erp/StockProfileReviewPostgreSqlTests.cs#L49) | Failed | Passed |
| [RmaPhysical_review_unregistered_queries_keep_the_wrong_application_HTTP_response](../../../../CP6.Tests/Erp/StockProfileReviewPostgreSqlTests.cs#L103) | Failed | Passed |

| 定向组 | 通过 | 失败 | 跳过 |
| --- | ---: | ---: | ---: |
| RmaPhysicalReturn | 13 | 0 | 0 |
| 三个复核用例 | 3 | 0 | 0 |
| StockDirectMove | 16 | 0 | 0 |
| ReplenishExecution | 9 | 0 | 0 |
| 四组权限反射 | 14 | 7 | 0 |
| StockProfile | 7 | 0 | 0 |
| RmaFormal 和入口 | 13 | 0 | 0 |

合计 82 项，75 通过，7 失败，0 跳过。7 项反射失败与总控在主线实测的错误指纹逐项一致，归 MAIN-HEALTH-01。反射新增失败 0，其他定向均通过。

证据目录为 `D:/CP6-test-artifacts/WP10-02/exec-r2-20261203T191444Z/`。red.trx 的 SHA-256 为 `61a6da04dc94e1331f89baaf596d67d12ba0fa3f52162e19135901ccff2c72cb`，directed.trx 为 `2b0b38e1e229a304fd818f8d57ccae5428550bfb6311f826ba467cd1038e2469`。逐例结果、主线错误与相同指纹见 comparison.json。

同一真事务的计划与回执独立校验通过，79 个唯一物理资源、98 个别名、86 条边，见 directed-contract.json。V2 写者和并发恢复仍在定向内。此前 PASS 的组合树是总控独立复核的原始结果。

本轮仅执行指定定向。C 盘隔离目录关停和回收见 cleanup.json。最终提交、工作区状态和含上轮的有效秒数见 handoff.json。

## 续执行 R1 验收记录（独立复核前）

**修正后待处理新增失败为 0。** 初始候选定向 45/45 通过。该候选唯一一次受影响全量共 406 项，通过 / 失败 / 跳过为 **393 / 13 / 0**。8 项错误指纹与主线一致，5 项首次失败均出现在安装可选库存 V2 建账写者后。修正产品登记后只运行一次受影响定向，**102/102 通过**，逐项覆盖这 5 个用例。首轮 398 项全部纳入全量，另含首轮修正的收货菜单回归 1 项和 R1 的 7 项。

串行 Release 验证使用 .NET SDK 10.0.404、PostgreSQL 18.6 和 DEV-2 专用端口。全量产品提交为 `880e897fdcfe2684b38449f93ec579dff587a7b0`，树为 `600ef10058337bcf6af57d4f0cf2739ea42fefcf`。gates 和 full 使用同一源码树及 C 盘隔离构建。修正产品提交为 `6cfb4fb62e27011f310315c30c2006be3476d1c4`，树为 `f31e7d5c0f5699e80ca6398c30212088193f784f`。两棵产品树之间只改写者登记、原生目录验证和同一项回归测试。原始 TRX、筛选、耗时、摘要、逐项错误对照和计划/回执保存在 `D:/CP6-test-artifacts/WP10-02/exec-r1-20261203T132900Z/`。

| 验证 | 通过 / 失败 / 跳过 | TRX SHA-256 |
| --- | --- | --- |
| 读门与恢复定向（recovery.trx） | 18 / 0 / 0 | `fe79a573f5309adc5356790cc5d855b7fce949485aa89f27dc80bdd9a02fc70e` |
| 全量前定向（gates.trx） | 45 / 0 / 0 | `bdcce67d9d1e62558b22ba5ebfc6f2f612e90c5ddee7976cb22bcc53986d5c02` |
| 修正前受影响全量（full.trx） | 393 / 13 / 0 | `759a25d5ee4b5f365271e78e6278df3c8f540b1ffb249262c19b95bde7387912` |
| 修正后受影响定向（repaired.trx） | 102 / 0 / 0 | `7a09e7b058e49d8968bdb7593a7a6ef4f2b5d8efe2a35bacadb266b27aa3bd2e` |

| 全量范围 | 通过 / 失败 / 跳过 |
| --- | --- |
| 库存内核、退回实收、REP/Transfer | 77 / 5 / 0 |
| 库存旧入口、流水、部门、库位控制 | 98 / 0 / 0 |
| WP10-01 库位与既有消费者 | 41 / 1 / 0 |
| 物料身份、工程、单位、容量与意图提供者 | 34 / 0 / 0 |
| ERP/MES/WMS 权限反射 | 9 / 7 / 0 |
| Bridge、库存铁律与其他既有业务 | 134 / 0 / 0 |

| 全量失败用例 | 主线失败指纹（SHA-256 前 12 位） | 归属 |
| --- | --- | --- |
| `OrderPriceCorrectionPostgreSqlTests.LocationInitialization_forward_migration_preserves_each_original_direct_acl_and_group_membership` | `fab769d3f8e1` | MAIN-HEALTH-01 |
| `ErpPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` | `729194f2ae64` | MAIN-HEALTH-01 |
| `MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged` | `068154991efc` | MAIN-HEALTH-01 |
| `MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey` | `8cbe9315a9bd` | MAIN-HEALTH-01 |
| `MesPermissionAttributeTests.MesControllers_AreDiscovered` | `c3f16ab1f2f2` | MAIN-HEALTH-01 |
| `WmsPermissionAttributeTests.EveryMutatingAction_HasRequirePermission_WithConventionalKey` | `d4337d8ade6d` | MAIN-HEALTH-01 |
| `WmsPermissionAttributeTests.ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent` | `c7382e388d1a` | MAIN-HEALTH-01 |
| `WmsPermissionAttributeTests.WmsControllers_AreDiscovered` | `7d0bb0d1b8c0` | MAIN-HEALTH-01 |

| 本轮全量新增失败 | 全量观测 | 修正后同例 |
| --- | --- | --- |
| `StockMove_native_deadlock_restarts_real_rep_completion_with_original_key_and_one_receipt` | 首次锁前即失败，死锁观测窗口超时 | Passed |
| `StockProfile_empty_writer_binding_insert_recollects_the_same_seal_and_preserves_the_closed_receipt` | 完整写者名单核验返回 LOCK_PLAN_UNPROVEN | Passed |
| `RepExecution_real_transfer_stock_claim_and_same_cut_arrival_use_simulated_business_inputs` | 完整写者名单核验返回 LOCK_PLAN_UNPROVEN | Passed |
| `StockProfile_unregistered_native_trigger_and_withdrawn_stock_read_leave_no_new_effect` | 先得到 422，未到当前读权复核 | Passed |
| `RepExecution_unknown_physical_stop_preserves_source_and_target_protection` | 完整写者名单核验返回 LOCK_PLAN_UNPROVEN | Passed |

StockCreationWriterStorageV2.cs:82、133 在原数据库安装 AFTER INSERT 的 cp6_stock_creation_note_insert_v2。全量中，5 项新增失败均在正式安装用例通过后发生。在本轮回环夹具的测试数据库中，26 个有开账的模拟租户均能匹配全部容量引用。目录显示 4 个必需触发器加这个合法的第 5 个。修正按安装标记核对精确触发器、函数身份、正文摘要、执行角色、时机及 search_path。缺少 V2 触发器、未知触发器和额外列写权均保持拒绝。增强的 StockProfile_unregistered_native_trigger 用真实 V2 安装器或已安装布局验证正常读取，事务内移除准确触发器后验证拒绝，再回滚。目录探针见 catalog-shared.txt、capacity-discovery.txt，逐例修正对照见 correction-comparison.json。

失败对照复用指定主线的 main-control.trx（SHA-256 `0d41f5aa9f9696529239995e95e7a6a846135511c98f89bc5c04925f37679645`）。数据库临时名规范化后按完整错误正文逐项比较，双方指纹见 comparison.json。权限反射及库位迁移归 MAIN-HEALTH-01。首轮发生收货菜单冲突的两个用例均通过，工程基线的 15 秒 HTTP 超时本轮未复现。R1 未修改收货菜单或工程 HTTP 夹具。

独立校验器以设计库 contracts.schema.json 及语义规则核验从真实外层事务导出的 ResourcePlan / LockReceipt。分别校验全量和修正定向两份原件，以下为修正定向的结果。六阶段共有 79 个唯一物理资源、98 个别名、86 条依赖。原计划、按序取得的物理资源/模式及 PostgreSQL XID 逐项一致。Stock profile 的配套正向、拒绝与恢复场景见下文的七条用例。

开发定向曾暴露原生触发器证明缺少原 warehouse_draft_use 参数。按现存迁移和数据库目录补上准确参数、触发范围和实现摘要后，继续验证额外触发器与列级写权限均会拒绝新效果。早期开发轮次的失败与最终候选分别计数，详见 validation.json。

本地交接保留 DEV-2 的 codex/wp10-02。报告整理时已累计 19,784 秒，含续作前 9,673 秒。最终交接提交、树、准确累计秒数及工作区状态见 handoff.json。此次仅本地提交，待总控复核。两侧工作流检查、受限改动、席位独占及临时数据库停止记录分别见 workflows.json、handoff-source.json、seat-final.json 及 cleanup.json。

## 范围与验收

派工基线为 Main `66f423229d81b0dbbb120e1bf93e76b8f51c9bf7`，席位 DEV-2，分支 `codex/wp10-02`。原卡要求建立 Dimension、InventoryPool、Root、Slice、SourceOccurrence 和原 canonical 身份，注册 F−1、F0、Canonical、Scope、DETAIL、LOCAL_TERMINAL 以及原局部边。取锁前收全闭包与空行保护，按物理身份折叠别名及最强锁模式。资源变化后回滚，重收原意图的完整集合。[任务定义](../../task-plans/WP10.md#wp10-02)

正向验收要求两个不同产品竞争同一个 Location/Metric 容量，验证一次物理取锁和唯一外层原生事务。反向验收要求反向边、循环、锁升级、遗漏别名、跨连接提交、未知写者、跨租户和失权均无法产生新效果。历史原件保留，披露复核当前读权，提交状态未知只恢复原键。

开工核实 origin 为 GTX537/CP6，远端尚无同名分支或同卡 PR。八个直接前置连同递归依赖、拆分余卡共 17 张卡，均已标记 DONE。各卡的采用提交均在所属仓的远端 main 历史内，包括 WP02-13b。Main 和 Platform 提交、源码来源摘要及 DEV-1/DEV-2 互斥资源交集保存在 entry.json。DEV-1 的 WP09-02 与本卡没有互斥资源重叠。

库存原规 157 条用例直接列在已接受的 Markdown 原件内。另逐工作表读取 WP10-01 所引 WMS-MASTER R04 原始 XLSX（153 表、6,937 个有值单元格，SHA-256 `c1bc30822a75df9735fc8945472e3bcaafcb26466cd8fcb052cae2aa823f722e`），接续项见下。保留工作表、原坐标、原文和摘要的证据为 wp10-01-workbook.json。

## 实施前固定的不变量

| 对象 | 最终决定与观察 |
| --- | --- |
| 维度与份额 | 租户内的产品、收到时技术身份、货主、原用途、基本单位决定维度。库存池再绑定 Site。Root 保存准确接收来源、原 Site、初始数量。Slice 半开区间守恒，Root 及其原技术版本可追溯。 |
| 来源 | 原生产者与 executionKey 确定父键。原生产者、occurrenceKey 和 effectKey 确定叶。只有经证明的整组等价才可登记别名。 |
| 容量 | 两个库存池进入同一库位和指标时竞争同一物理容量。适用域和全部指标在写入前确定。单个限制不足时，根、两腿、容量与回执一起回滚。 |
| 组合事务 | 原生连接、事务、主体和库绑定唯一。预读得到所有物理资源、别名、空行谓词、强度与局部边，锁后核对登记版本和成员。未知写者或改变的成员禁止新效果。 |
| 恢复 | 同键重试保留意图和正文。接收提交确认失败只能按原键查询。读取已提交结果、重放及返回占键冲突均复核所有被引用原件的当前普通读权。 |
| 兼容 | 未登记对象沿用原入口、原 DTO 和原拒绝。既有库存、序号、来源摘要及 Owner 原件保留。 |

## 来自 WP10-01 的接续

| 原件 | 本卡责任 | 整体验收 |
| --- | --- | --- |
| WP10-01 DELIVERY 第 63 行 | WMS-IN 在当前 application 的 Site、Warehouse 和 Location 上验收到货，保存准确来源，模拟接收资料须匹配同一 Site。移库再查两个原生库位的准确编码和当前隔离状态。 | 接收、测试库存移库已覆盖。其他 Owner 的跨域准入见下表；全数量入口接 WP10-03。 |
| MASTER `TC-027`，第 338 行 | F032 的生产保留量 10 保留原 Owner、来源根和准确份额。 | 接收固定货主、库位与来源，移库保留原 claim。原工单 10 的完整消费/释放接 WP10-02 → WP10-03 → WP10-04 → WP10-07；WP14-05 做制造整链。 |
| MASTER `TC-029`，第 340 行 | 可拣库位中的库存仍受原用途和质量资格约束。 | 保存原用途；当前质量、控制并集和安全释放接 WP10-02 → WP10-03 → WP10-04。停用和恢复再沿 WP10-04 → WP10-06。 |

依据见 [WP10-01 交付](../WP10-01/DELIVERY.md)。

## 本卡先建的 Stock profile

原派工基线的 WP02-10/13、WP10-47、WP05-02 及其拆分余卡已经 DONE。组合执行器是技术合同，task-definitions 没有将该交付绑定到另一前置卡。按 R1 裁定，本卡提供真实 PostgreSQL 实现。将来 WP02 若交付平台版，可用相同封闭合同改接调用方。其他 Owner 扩大写入范围时，须先证明自己的原生写者和原局部顺序。

| 实现 | 真实输入、决定点和证据 |
| --- | --- |
| StockProfileSourceV1.cs 的 Capture；ReplenishPlanningOwnerV1.StockProfile.cs 的 StockIntent | 从真实租户/环境、原 order 和 prepare-registration、原 Transfer request/head、来源叶、根/份额、Claim、原 operation、两端库位/指标、writer_bindings、源目录和空终端开始无锁收集。保存 PostgreSQL 后端、数据库及关系 OID、主体、实际 writer 及成员摘要。一次分配终端 UUID，整个原键重试复用它们。 |
| StockProfileRegistryV1.cs；StockResourceRegistrationV1.cs:15 | 逐表登记 F−1、F0、Canonical、Scope、DETAIL、LOCAL_TERMINAL 和原局部边，记录准确键和空谓词。按物理关系/行键合并别名，选用最强模式。私有关系的实际 FK、唯一索引、约束、规则及 T_Stock 的原生触发器和写权限进入 writer 证明。 |
| StockProfileExecutorV1.cs 的 Begin、Acquire、Validate、Commit；OperationsOwnerV1.StockProfile.cs:13 | 同一 CP6Context、NpgsqlConnection、后端 PID、数据库、主体与 Serializable outer transaction。先取得预收的关系门再建立首个可见性快照，随后按序取原权限行、容量、root head 及终端。含空集的关系门覆盖并发插入。锁后重读 generation、来源、准入、成员与原 CAS；同一物理资源无需重复取锁。提交前检查 pg_locks；只有原生提交确认后才构造 COMMITTED LockReceipt。 |
| StockPlanContractV1.cs；封闭 ResourcePlan / LockReceipt | 摘要按域名、NUL、UTF-8 规范正文计算。JSON 拒绝缺少的必需成员、非法 null 和额外属性。计划及回执属于内部参加者。原 Stock、REP 和 RMA 成功 DTO 保持原合同。plan/receipt 原件用设计库同一 schema 和 ResourcePlan 语义验证器独立核对。 |
| ReplenishPlanningOwnerV1.Execution.cs；TransferRootMoveV1.cs；StockDirectMoveV1.cs | REP complete/stop 由真实 Transfer、独立批准人、设备和源闭合决定。Move 与 Seal 应用原 Stock canonical/operation，写入或封闭唯一决定，保留根与两腿、当前容量、原回执。原键、当前披露权和 digest 在返回原件或指示占键前检查。 |
| WMS-IN 原出生事实与 RMA 回执 | 保留 StockReceivedIdentityV1 与 StockRmaPostingV1 的原父键、逐行叶、收到时维度、Site 池、准确份额。旧 RETURN 原件按原合同。已登记新根的工作读取、命令查询和重放共用原收货、库存流水及库位读门。 |

来源采用本模块显式 SIMULATED 开账和本地 WMS_TRANSFER 来源。表门覆盖完整的本地刷新闭包，包含多个租户共用的 PostgreSQL 关系，可能使不同租户的登记移库等待同一张表。该实现保证原子性和隔离，吞吐量尚未作性能验收。不同业务 Owner、不同 native storage 或跨库的写入在此版本被拒。

### 实现定位

| 决定点 | 源码 |
| --- | --- |
| 源集合、writer 和空谓词 | [StockProfileSourceV1.cs:128](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileSourceV1.cs#L128) |
| 写者登记和拒绝名单 | [StockProfileRegistryV1.cs:18](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileRegistryV1.cs#L18) |
| 冻结顺序及 native outer UoW | [StockProfileExecutorV1.cs:40](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileExecutorV1.cs#L40) |
| 获取并绑定原事务 | [StockProfileExecutorV1.cs:210](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileExecutorV1.cs#L210) |
| 锁后重核和原句柄提交 | [StockProfileExecutorV1.cs:279](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileExecutorV1.cs#L279) |
| 回执出具 | [StockProfileExecutorV1.cs:302](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileExecutorV1.cs#L302) |
| 外层权限与事务编排 | [OperationsOwnerV1.StockProfile.cs:13](../../../../CP6.Core/Services/Wms/StockKernel/OperationsOwnerV1.StockProfile.cs#L13) |
| 正式 REP 消费 | [ReplenishPlanningOwnerV1.Execution.cs:94](../../../../CP6.Core/Services/Wms/Replenish/ReplenishPlanningOwnerV1.Execution.cs#L94) |
| Transfer 调用库存参加者 | [TransferRootMoveV1.cs:142](../../../../CP6.Core/Services/Wms/Transfer/TransferRootMoveV1.cs#L142) |
| 出生身份保存 | [StockRmaPostingV1.cs:73](../../../../CP6.Core/Services/Wms/StockRmaPostingV1.cs#L73) |
| 封闭 DTO 及规范摘要 | [StockPlanContractV1.cs:25](../../../../CP6.Core/Services/Wms/StockKernel/StockPlanContractV1.cs#L25) |

### 接入与拒绝

父 Owner 提交原 tenant/environment、actor、order、command、sourceDemand/stage、两端库位、原 operation 和准确根区间。首次 discovery、原生 UoW、取锁与锁后再发现由 ExecuteStockProfileAsync 串接。写者未登记、反向边、循环、漏别名或要求升级时返回 LOCK_PLAN_UNPROVEN；外层事务、连接或证明不符返回 NATIVE_UOW_UNPROVEN。原成员/修订改变使本次事务完整回滚。已确认的序列化/死锁冲突仅重进原意图，连续失败沿用 TECHNICAL_RETRY。确认丢失返回 OPERATIONS_OUTCOME_UNKNOWN，以原 REP command 或 Stock operation 查询，保留原件。稳定 404 与所有披露分支见 [原键读门表](RECOVERY.md)。

## 剩余出口

| 直接依赖 | 使用本卡交付的原件及验收 |
| --- | --- |
| WP10-02 → WP10-03 | 库存十二种 WriteKind 的通用数量入口、完整正式来源和跨包装别名、Claim 与持有/消费的逐笔合同。 |
| WP10-02 → WP14-04 | 正式采购、GR、IQC、入库份额与原收货回执。 |
| WP10-02 → WP14-05 | 正式制造材料、报工、追加料、退料、工单保留与库存收据。 |
| WP10-02 → WP14-06 | 真实退货义务、RMA、IN、原 movement/份额与财务精度。 |
| WP10-02 → WP14-07 | 工程版本、SPACE、品项用途与当前主数据准入。 |
| WP10-02 → WP14-08 | 跨域权限/迟到交错、出库、更正、原键与 worker。 |
| WP10-02 → WP14-09 | 部署环境的角色、迁移、旧写者及切换一致性。 |

| 在 registry 拒绝的来源或写者 | 正式采用及剩余验收归属 |
| --- | --- |
| FUL | WP14-08，原履约目录 F−1 与源 head。 |
| DEL | WP14-08，原 F0 movement epoch 及 K1→S2→S3→E4→D5→L6→O7。 |
| OUT | WP14-08，原出库 permit、更正及迟到写。 |
| RSV | WP10-03 → WP10-04 → WP10-07，原 reservation/claim 与容量去重。 |
| RMA | WP14-06，真实授权、E/A/P、H30 和所有历史写者。 |
| IN 的其余 source adapter | WP14-04、WP14-06，正式收货、返还与原 manifest。 |
| QA | WP10-03 → WP10-04、WP14-04，当前质量准入、控制和原放行。 |
| MASTER | WP10-03、WP14-07，真实 Site/仓/库位与所有目录写者。 |
| PLM | WP14-07，收到时技术版本与工程变更。 |
| MAT | WP14-05，材料原消耗与退料。 |
| EXEC | WP14-05，正式制造执行的原自然键。 |
| OUTPUT | WP14-05，报工来源及 E→source→Stock fine 顺序。 |
| IMPORT | WP14-09，导入/回填的角色和原件核对。 |
| MANUAL | WP10-03、WP14-09，正式人工数量变更与生产角色。 |
| WORKER | WP14-08、WP14-09，迟到 worker 及实际运行身份。 |
| MIGRATION | WP14-09，真实迁移窗口的 ACL、历史摘要和版本。 |
| CUTOVER | WP14-09，实际切换、旧程序集与回退验证。 |
| REPAIR | WP14-09，维修工具和实际写身份。 |
| 未知名称、未登记原生写者或未来跨库来源 | 待立补充卡（相关 Owner 全写者登记），由总控分派后再启用。 |
| 通用平台版执行器 | 待立补充卡（WP02 组合资源计划平台执行器），平台采用按原合同对照本卡原件。 |

逐原编号的 157 项与 21 项修订见 [AC](AC.md)。[旧写者与 14 个 Stock HTTP 入口](WRITERS.md)逐项记录准确物理范围。[A–G 自查表](SELFCHECK.md)列出含 E6 的 25 项证据或不适用原因。

## R1 拒绝路径及用例清单

新增七个真实 PostgreSQL 用例。每行列出真实测试方法和决定点，原始输出可按方法名在 TRX 中定位。

| 用例 | 决定点及核对 |
| --- | --- |
| [StockProfile_real_parent_commits_one_closed_plan_and_receipt_for_the_original_intent](../../../../CP6.Tests/Erp/StockProfilePostgreSqlTests.cs#L24) | 合法 REP 命令只提交一次。六阶段计划、最强锁、唯一物理键与原生回执一致。闭合 wire 的额外/缺少字段均拒绝，规范正文覆盖中文、非 BMP 字符与控制符。原键重放不给第二份提交证明。 |
| [StockProfile_rejects_reverse_cycle_upgrade_missing_alias_wrong_connection_and_stale_handle_before_effect](../../../../CP6.Tests/Erp/StockProfilePostgreSqlTests.cs#L59) | 在真实数据库分别呈现逆序、反向边、自环、遗漏 alias，拒绝带 S 的原事务、跨连接/外层事务、漏端点、未复核的 commit、用第二连接的句柄 commit、原事务结束后的重入及跨租户。核对零决定。 |
| [StockProfile_external_and_unknown_writers_cannot_create_a_decision](../../../../CP6.Tests/Erp/StockProfilePostgreSqlTests.cs#L131) | 从实际 REP 入口送入 DEL 原来源，拒绝新效果；对 18 个未纳管 Owner/入口标识及 1 个未知名称分别断言拒绝。 |
| [StockProfile_unregistered_native_trigger_and_withdrawn_stock_read_leave_no_new_effect](../../../../CP6.Tests/Erp/StockProfilePostgreSqlTests.cs#L153) | 真实库存 V2 建账写者安装后按原定义通过；安装标记下缺少其原触发器、存在额外原生触发器或未登记列级写权，均在写前拒绝。撤销独立库存读权时，父命令、库存决定随事务回滚；恢复权限后同键可执行。 |
| [StockProfile_empty_writer_binding_insert_recollects_the_same_seal_and_preserves_the_closed_receipt](../../../../CP6.Tests/Erp/StockProfilePostgreSqlTests.cs#L217) | 原空 writer_binding 在两次读取间由第二连接填入。核对两个不同外层事务、同一意图及唯一封闭决定；已封闭键同体、异体、撤权和恢复均由原读门决定。 |
| [StockProfile_registered_IN_birth_queries_replays_and_conflicts_share_receipt_and_stock_read_gates](../../../../CP6.Tests/Erp/StockProfilePostgreSqlTests.cs#L253) | 逐一撤销库存、收货 query，另使准确库存池不可见。对照缺键、读原件、重放、异体及恢复，用真实 RMA HTTP 核对完整字节，保留一份收货原件。 |
| [StockProfile_HTTP_hidden_original_replay_and_conflict_match_missing_then_restore_all_bytes](../../../../CP6.Tests/Erp/StockProfilePostgreSqlTests.cs#L310) | 从真实 REP/Stock HTTP 对照原键、异体、异租户、零仓库范围、独立查询撤权、字段不可读；户内权限恢复后逐字节返回原结果。 |

复用的真实并发与回滚用例包括 StockMove_two_products_in_different_pools、StockMove_two_location_aliases、StockMove_changed_location_membership、StockMove_native_deadlock、StockMove_serialization_victim、RepExecution_current_independent_approver_revocation、RepExecution_lost_commit_ack、RepExecution_final_parent_write_failure、RmaPhysical_failure_after_stock_rolls_back_every_participant。固定筛选由 suite-filter.txt 保存。

## 首轮验证记录（R1 前）

原件目录为 `D:/CP6-test-artifacts/WP10-02/exec-20261203T104029Z/`。SDK 10.0.404、Release、PostgreSQL 18.6、Python 3.14.4。backend.ps1 固定精简 PATH、两逻辑核、MSBuild 单节点和串行测试集合。每轮在 C 盘新建回环夹具，同一构建中的 restore、build、test 共用 artifacts-path。数据库业务输入使用 SIMULATED 资料。原有内存单测只作旧调用方回归。

开发定向依次为 preflight 2/2，capacity 1/2，identities 2/4，participant 12/15，recovered 4/4，gates 19/19，membership 6/6。首轮容量测试未观察到新拒绝，重新固定编译输入后补验。接收夹具因旧菜单主键 9144 冲突中断，改用仓库既有的按菜单键准备方法。40001 断言改为核对 EF 包装异常中的 PostgreSQL SQLSTATE。各轮 TRX 均保留，前期失败没有计入候选通过数。

前端源文件和依赖锁没有改动。已安装 426 个包与锁文件的版本、完整性相符，必需包缺失为 0。Vitest、vue-tsc 及 Vite 构建不适用。没有生产迁移、制品、部署或真实库操作。源码取证时，工具输出曾带出仓内隔离测试夹具的口令常量，交付正文未复述该值。

## 首轮全量、主线与修正后验证（R1 前）

受影响全量在产品提交 `00a8adec2bbdca100881be1ad077160e750a79fd`、树 `b2d4e99e4ac1f3bc2b71dd6d39feca31a93193a8` 上运行一次。集中复核补强了参加者的事务身份。REP 和 Transfer 传入原 Owner，Stock 登记创建时的 EF 事务，写入和原键读取同时验证实际 Npgsql 连接。事务绑定提交为 `bb5c46158cb22827d0627f6f7c077af14bd5b2c3`。随后修正两个 Owner 共用的测试夹具对收货菜单的编号，最终定向源码提交为 `4e5c4aaf570cd2f79908def28e2c5ae1d399e6fc`，树为 `c6a64d1c44296e9bf5d0ce872ba0b60bb171a561`。

主线对照采用 `66f423229d81b0dbbb120e1bf93e76b8f51c9bf7`，树为 `8cfa22b8f5ce15d52cf4bc5f5231527db0c9c0f8`。首次编译因隔离副本缺少 WebApi 链接的 ClientSemanticVersion.cs 中止，尚未执行测试。从对应 Git blob 补齐后逐项核对了 5042 个源码、项目输入和资源文件，扣除检出换行后内容均与该提交一致。随后仅运行一次失败对照及三个旧 HTTP 合同探针。

| 运行与原件（相对上述证据目录） | 通过 / 失败 / 跳过 | TRX SHA-256 |
| --- | --- | --- |
| final.trx | 387 / 11 / 0 | `d4aee1dbb5fbe0265f3e7644cad9dd6d0a9890e3bab06f12a4f54466a98d6472` |
| main-control.trx | 6 / 8 / 0 | `0d41f5aa9f9696529239995e95e7a6a846135511c98f89bc5c04925f37679645` |
| ownership.trx | 99 / 0 / 0 | `d0da4495ec9758b28e4cc0fe8c95ea1c368b8a1e0e7a9a111ee6796a23af7a11` |

三个对应的 Release 构建均为 0 个错误；全量、主线、修正候选分别有 276、209、276 条编译警告。详见同名前缀的 build.log。

| 受影响全量组 | 通过 / 失败 / 跳过 |
| --- | --- |
| 库存内核、退回实收、REP/Transfer | 74 / 0 / 0 |
| 库存旧入口、流水、部门、库位控制 | 96 / 2 / 0 |
| WP10-01 库位与既有消费者 | 41 / 1 / 0 |
| 物料身份、工程、单位、容量与意图提供者 | 33 / 1 / 0 |
| ERP/MES/WMS 权限反射 | 9 / 7 / 0 |
| Bridge、库存铁律与其他既有业务 | 134 / 0 / 0 |

| 全量失败用例 | 主线同例 | 修正候选定向 | 判定 |
| --- | --- | --- | --- |
| `CP6.Tests.ErpPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` | Failed | 不在本轮范围 | PRE_EXISTING。相同错误正文。 |
| `OrderPriceCorrectionPostgreSqlTests.EngineeringBaseline_actual_Program_HTTP_freeze_closed_body_CSRF_reads_and_original_cancellation` | Passed | Passed | 全量候选在 POST 超过 15 秒；主线与修正候选定向均通过。超时原因未确认。 |
| `WmsPermissionAttributeTests.ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent` | Failed | 不在本轮范围 | PRE_EXISTING。相同错误正文。 |
| `CP6.Tests.MesPermissionAttributeTests.MesControllers_AreDiscovered` | Failed | 不在本轮范围 | PRE_EXISTING。相同错误正文。 |
| `CP6.Tests.MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey` | Failed | 不在本轮范围 | PRE_EXISTING。相同错误正文。 |
| `WmsPermissionAttributeTests.WmsControllers_AreDiscovered` | Failed | 不在本轮范围 | PRE_EXISTING。相同错误正文。 |
| `WmsPermissionAttributeTests.EveryMutatingAction_HasRequirePermission_WithConventionalKey` | Failed | 不在本轮范围 | PRE_EXISTING。相同错误正文。 |
| `OrderPriceCorrectionPostgreSqlTests.Stock_inheritance_completed_production_receipt_and_backflush_use_their_actual_stock` | Passed | Passed | 候选共享夹具 23505。修正重复收货菜单后通过。 |
| `OrderPriceCorrectionPostgreSqlTests.Stock_inheritance_receipt_and_quality_parent_do_not_require_new_independent_stock_grants` | Passed | Passed | 候选共享夹具 23505。修正重复收货菜单后通过。 |
| `CP6.Tests.MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged` | Failed | 不在本轮范围 | PRE_EXISTING。相同错误正文。 |
| `OrderPriceCorrectionPostgreSqlTests.LocationInitialization_forward_migration_preserves_each_original_direct_acl_and_group_membership` | Failed | 不在本轮范围 | PRE_EXISTING。仅隔离库运行生成的数据库名不同，其余错误正文相同。 |

每条失败的两侧错误指纹见 comparison.json。B2 的 Stock、REP 和未登记库位三个旧 HTTP 探针在全量与主线对照的实际结果见对应 TRX。未登记库位原始响应的 JSON 差异字段为 traceId；逐字段对照见 comparison.json，基线及候选的请求、原始正文和稳定字段另保存在两个 legacy-contract.json。WP10-01 的 404 原始探针只说明库位读门，未作为库存组合原件披露的证据。

全量选取由 suite-filter.txt 固定。ownership-filter.txt 记录修正后唯一定向重验，包括直接移库、REP 起草/计划/执行与 Transfer、RMA、旧库存继承和工程 HTTP 超时用例。异连接测试检查两个真实事务、原事务已结束后旧参加者失效、第二连接无法读取或写入以及独立提交后的回执状态。RmaPhysical_receipt_grants_keep_the_shared_menu_for_the_production_inbound_owner 串起两套原夹具及相同收货菜单。原 PostgreSQL 日志提取的两次 23505 冲突键见 fixture-menus.json。十轮测试各自的精确时间、TRX 指纹及计数见 validation.json。

## 同 PR 台账登记

WP10-02 由 Main 线 DEV-2 的 CP6-EXEC 执行。八项直接前置及递归前置、拆分余卡共 17 项完整 DONE。产品候选 `ba4ff5e7dfa8921f04d0d54a36c483267857db31`，树 `5bf6451689b0a85dcf2700cb7c5072cbaef76bc2`。本地合并提交 `55d5e4e0e6640a780ade07015e3d81e08be3c5bc` 纳入主线 `f9038ed867b660fc54c685b74e722f39f0276fc1`，无冲突。在合并树按 Release 单节点编译一次，退出 0，278 个警告、0 个错误。编译记录只支持合并树的编译检查。 [PR #1371](https://github.com/GTX537/CP6/pull/1371) · [合并记录](<D:/CP6-test-artifacts/WP10-02/exec-ledger-20261203T201756Z/merge.json>) · [构建原件](<D:/CP6-test-artifacts/WP10-02/exec-ledger-20261203T201756Z/build.log>)

台账登记卡级 DONE。PR #1371 合入受保护的 main 后，由总控核对远端同时包含产品候选和本次台账提交，登记方生效。remote_main_sha 记远端须包含的产品候选祖先，实际远端合并 SHA 由总控在合并后记录。

### 总控裁定

原卡把通用组合执行器列为外部技术前置，未绑定未交付的前置卡。总控撤销首轮 BLOCKED，允许本卡先建 WMS-STOCK-01 的 Stock profile 并用真实 PostgreSQL 验证。该 profile 的消费路径为 REP → Transfer → Stock。其他 Owner 写者按未纳管登记，计划一旦涉及即拒绝新效果。通用 WP02 平台执行器及未知 Owner 的全写者登记进入总控治理积压，已有下游保留对原场景的接续责任。 [R1 裁定原件](<D:/CP6-test-artifacts/WP10-02/WP10-02-RULING-R1-CARD-20261203.md>)

### 总控两轮复核

| 轮次 | 结论 | 复核事实与原件 |
| --- | --- | --- |
| 首轮 | FAIL | 认证门漏验触发器，REP 可读占用键返回 404，未登记 RMA 错配由 403 变成 200。执行器、并发与组合树 133/133 通过。 [首轮回执](<D:/CP6-test-artifacts/WP10-02/coord-verify-20261203T181635Z/RECEIPT.md>) · [组合树 TRX](<D:/CP6-test-artifacts/WP10-02/coord-verify-20261203T181635Z/combined.trx>) |
| R1 | PASS | 候选 79/86，7 项反射失败与主线同指纹。业务定向 61/61，原探针 3/3，候选与主线 RMA 缺键各 1/1，新增失败为 0。 [R1 回执](<D:/CP6-test-artifacts/WP10-02/coord-verify-r1-20261203T194108Z/RECEIPT.md>) · [复核计数](<D:/CP6-test-artifacts/WP10-02/coord-verify-r1-20261203T194108Z/results.json>) |

执行侧受影响全量 393/406，8 项失败与主线一致，余 5 项在修正定向 102/102 中逐项通过。返工定向 75/82，7 项均为主线反射既有失败，新增失败 0。本卡无新增迁移。 [全量与主线比较](<D:/CP6-test-artifacts/WP10-02/exec-r1-20261203T132900Z/comparison.json>) · [修正定向](<D:/CP6-test-artifacts/WP10-02/exec-r1-20261203T132900Z/correction-comparison.json>) · [返工定向](<D:/CP6-test-artifacts/WP10-02/exec-r2-20261203T191444Z/comparison.json>)

### WMS-STOCK-01 原验收与跟踪

目标保持 PLANNED，completion_audit 为 OPEN_GAPS。主体卡 WP10-03、WP10-04、WP10-05、WP10-46 尚未完成。157 条原 AC 中 1 条完整通过、30 条部分验证、126 条未运行。STK-TC-104 对照原输入，两种产品各拟移入 10，两个库存池竞争同一库位和指标的容量 10，实测只有一条库存决定成功，未成功的原份额留在原位。其余 156 条原 AC 和 21 条必需修订在验收目录保留 NOT_RUN。专业采用路径逐条保留，下面五行用于跟踪。 [原 AC 对照](AC.md) · [逐例审计](<D:/CP6-test-artifacts/WP10-02/exec-ledger-20261203T201756Z/case-audit.json>) · [STK-TC-104 定向 TRX](<D:/CP6-test-artifacts/WP10-02/exec-r2-20261203T191444Z/directed.trx>)

| 现有跟踪卡 | 原 AC／必需修订 | 跟踪范围 |
| --- | ---: | --- |
| WP10-03 | 141／4 | 真实库存数量、全 WriteKind、来源等价、空集保护与原键恢复。由 WP10-04/05/06/07 沿逐原 AC 依赖承接控制、读模型、停止恢复与 Claim。通用 WP02 组合资源计划平台执行器和缺口 Owner 全写者登记为待立补充卡，暂挂本卡下游跟踪，由总控管理积压，立卡后改挂。 |
| WP14-04 | 0／7 | 采购 GR、IQC 和正式 WMS-IN 采用。退货原义务、RMA/IN 原份额、财务更正的 3 条修订由 WP14-06 正式验收，此行一并跟踪接收入库闭环。 |
| WP14-05 | 4／8 | 制造 MAT、EXEC、OUTPUT、退料与工单保留沿实际原料、报工、入出库及库存回执联验。 |
| WP14-08 | 10／2 | 原履约、DEL/OUT F−1/F0、跨域权限、迟到、原键恢复与 worker 的实际采用。6 条工程版本、空间及技术准入原 AC 由 WP14-07 正式验收，在此跟踪跨域接续。 |
| WP14-09 | 1／0 | 部署角色、导入、维修和旧 writer、迁移与切换窗口核对。 |

### 有效时间与预算

首轮 9,673 秒取 exec-20261203T104029Z/handoff.json 的 elapsedSeconds。裁定续做 10,205 秒取 exec-r1-20261203T132900Z/handoff.json 的累计值减首轮。返工 1,409 秒取 exec-r2-20261203T191444Z/handoff.json 的 reworkEffectiveSeconds。各段从领取或恢复至执行侧交付核验，包含本地验证。轮间等待、总控独立复核与台账登记另计。L 卡预算 28,800 秒，执行累计 21,287 秒，余额 7,513 秒。计划累计 907,687.327 秒，缓冲累计 127,985.256 秒，closed_cards 共 107 张。 [首轮](<D:/CP6-test-artifacts/WP10-02/exec-20261203T104029Z/handoff.json>) · [裁定续做](<D:/CP6-test-artifacts/WP10-02/exec-r1-20261203T132900Z/handoff.json>) · [返工](<D:/CP6-test-artifacts/WP10-02/exec-r2-20261203T191444Z/handoff.json>)
