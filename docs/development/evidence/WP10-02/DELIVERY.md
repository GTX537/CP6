# WP10-02 库存身份、来源根及组合资源注册内核

**BLOCKED。** WMS-IN 新生库存根和 REP 经 Transfer 的直接移库已接入。WP02 的组合执行器及跨 Owner 写者登记尚缺可核验的运行原件，完整资源锁与原键披露仍由本卡负责。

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
| WP10-01 DELIVERY 第 63 行 | WMS-IN 在当前 application 的 Site、Warehouse 和 Location 上验收到货，保存准确来源，模拟接收资料须匹配同一 Site。移库再查两个原生库位的准确编码和当前隔离状态。 | 接收、测试库存移库已覆盖。正式跨 Owner 库存准入仍需本卡上游登记；全数量入口接 WP10-03。 |
| MASTER `TC-027`，第 338 行 | F032 的生产保留量 10 保留原 Owner、来源根和准确份额。 | 接收固定货主、库位与来源，移库保留原 claim。原工单 10 的完整消费/释放接 WP10-02 → WP10-03 → WP10-04 → WP10-07；WP14-05 做制造整链。 |
| MASTER `TC-029`，第 340 行 | 可拣库位中的库存仍受原用途和质量资格约束。 | 保存原用途；当前质量、控制并集和安全释放接 WP10-02 → WP10-03 → WP10-04。停用和恢复再沿 WP10-04 → WP10-06。 |

依据见 [WP10-01 交付](../WP10-01/DELIVERY.md)。

## 实际消费者与接入合同

| 入口 | 原权威、必需输入与效果 | 本卡边界 |
| --- | --- | --- |
| WMS-IN → Stock 新生根 | `RmaInboundAdapterV1.cs:40,48,80` 从实际 application、物理行、原出货和当前库位构造清单。库存参加者 `StockRmaPostingV1.cs:69` 取原 execution manifest、数量/UOM、准确来源快照、货主、收到时技术身份、原用途、Site/仓/库位。核对每个 WMS-IN 物理行 UUID 及 RECEIVE 叶，随原 movement 和半开份额一起写 root_receipts。 | `StockReceivedIdentityV1.cs:29` 的完整成员摘要按来源行排序，保留原清单、原回执次序和原摘要。数量不符或成员重复拒绝 STOCK_RECEIPT_MANIFEST_MISMATCH。已有根 RETURN 保留原移动与范围。旧原件按原字节读取。外部业务来源在夹具中显式标记 SIMULATED。 |
| REP → Transfer → Stock 直接移库 | `TransferRootMoveV1.cs:101,112` 在原命令、当前独立批准、设备和双端权限核对后调用 `StockDirectMoveV1.Move`。原始输入包含租户所在上下文、环境、canonical、OperationId、准确 source demand/stage、两个 LocationRef、完整根和范围。已登记容量原键为 (tenant, environment, 原 DomainRef 的 owner/id 散列)。 | 对同一地点和指标只许一个容量头。按原两端库位的容量成员收集，按物理键去重后在外层连接上取最强行锁。已登记根判定包括完整数量、双腿、claim 和当前容量。申请超过剩余容量返回 STOCK_CAPACITY_INSUFFICIENT。 |
| 登记与异常 | `StockResourceRegistrationV1.cs:15` 检查所需别名、唯一物理身份、阶段、原局部边及最强强度。直接移库查原 PostgreSQL 五表锁、原写入触发器、原 opening 与精确 writer_bindings。缺失、冲突与 S→X 升级拒绝 LOCK_PLAN_UNPROVEN。 | 无事务或异连接拒绝 STOCK_QUANTITY_TRANSACTION_REQUIRED。REP complete 的已知 40001/40P01 从原键重进整笔 Owner 事务和授权，两次仍失败返回 TECHNICAL_RETRY。提交确认不明仍为 OPERATIONS_OUTCOME_UNKNOWN；只按原 command 恢复。 |

### 尚缺的上游事实

原卡 [WP10.md 第 161 行](../../task-plans/WP10.md#wp10-02) 明列 WP02 负责 CP6-COMPOSED-RESOURCE-PLAN/1 的 PostgreSQL 执行器与 all-writer 登记。roadmap 对本卡规定未交付的真实提供者不可用 stub 绕过。统一 [事务与恢复规范 §1.1–1.2](../../../design-handbook/remediation/03-transactions-and-recovery.md) 要求真实 databaseBinding、主体、原生资源/空行谓词、全写者版本、必要局部边，及同一 Serializable transaction 持锁后的成员重核。

* Main 的 WP02-10 提供原结果、原审计、同连接授权和 outbox。WP02-13/13b 负责审计及留存。三个交付及递归前置均已入远端。Main 的 OperationsOwnerV1.cs:199 对库存和 REP 开 READ COMMITTED；本地已存在的 ExecutionIntentStoreV1.cs:60 和 CapacityOccupancyStoreV1.cs:50 分别只覆盖意图和容量域。
* 以 Main `66f423229`、Platform `a07edc241` 和 Main 锁定的 Platform 0.11.0 核验，代码及已交付包未定位到该合同的执行入口和相应全写者登记。现行 [资源登记](../../../design-handbook/remediation/assets/finance-recovery/resource-registry.json) 第 3 行状态为 DESIGN_ONLY_RUNTIME_UNPROVEN。检索范围、命中及原有 Owner 的能力见原件 provider-lookup.json。
* Stock 的成员检查和真实行锁覆盖已登记移库子集。DEL/OUT 的 F−1/F0、原 movement epoch、RMA/IN 和 QA 原成员变更、跨库主体、空 site / alias / entitlement 谓词及完整 writer generation 均无来自各原 Owner 的运行登记。已交付子集不会生成全域 LockReceipt。全域拒绝、从零锁重收及逐件披露保留在本卡。

建议总控登记 WP02 补充交付，或提供已采用版本的源码、原生 UoW 入口和各 Owner 已登记写者清单。恢复后由本卡固定版本并验全图的资源增删、反向边、未知写者、提交确认、统一 404。当前依赖图的七条下游均消费本卡，现有任务没有负责补齐这个上游出口的未完成前置。

现有 WMS-IN 在准备时生成原 executionKey，并和该物理工作的计划一起保存（RmaInboundAdapterV1.cs:49,51）。Stock 记录来源实际交付的父键与叶。同一工作重放已有原件；其他来源适配器重包装或拆包时的全组等价，必须向原 Owner 取得证明。本卡没有把两个碰巧数量相等的清单登记为同一个 canonical。

## 下游逐边出口

| task-definitions 中的直接依赖 | 接入动作与剩余原 AC |
| --- | --- |
| WP10-02 → WP10-03 | 采用收到时维度、Site 池、父键/叶、精确范围和当前容量。补齐通用数量过账、拒绝、别名、封闭及原结果。 |
| WP10-02 → WP14-04 | 按真实收货/检验/入库来源和原份额核对库存与供给。 |
| WP10-02 → WP14-05 | 核对材料、报工和追加料各次真实消耗，验证原库存收据/来源叶和质量许可。 |
| WP10-02 → WP14-06 | 原退回、原义务与更正逐份关联，保留原根、回执与财务精度。 |
| WP10-02 → WP14-07 | 工程收到时版本、原用途、正式 SPACE 决定与准确库位/当前准入联合验收。 |
| WP10-02 → WP14-08 | 跨域撤权、迟到、空成员改变、原键未知与旧 worker 并发下，不产生第二自然键。 |
| WP10-02 → WP14-09 | 对真实部署的角色、旧写者与迁移/切换组验证完整封锁、回退和原件。 |

核对材料包括[157 条原 AC 与 21 条 R1 对照](AC.md)、[旧写者、13 个控制器入口和页面操作](WRITERS.md)、[原键恢复读门对照](RECOVERY.md)及 [A–G 自查](SELFCHECK.md)。

## 正反验收与不变量

下列用例使用完整名称的唯一前缀定位。最终结果见后面的验证表。

| 要求 | 实测或尚缺 |
| --- | --- |
| 收到时身份、源叶、Site 池、根/份额、原件不漂移 | RmaPhysical_new_root_keeps_original_leaf、RmaPhysical_original_root_partial_receipt、RmaPhysical_multiple_lines_share_one_stock_pool。最后一项检查相同来源成员换序摘要相同，改真实数量摘要变化。 |
| 一处容量、多产品与最强别名锁 | StockMove_two_products_in_different_pools、StockMove_two_location_aliases、StockMove_one_location_cannot_register。两连接、两产品池、各 10、上限 10。观察真实 FOR UPDATE 的次数和所附 DbTransaction。 |
| 逆边、循环、漏别名、强度升级、异连接 | StockMove_registry_preserves_stage（图编译）、StockMove_two_location_aliases（PostgreSQL 原事务、S→X 拒绝及回滚）、StockMove_incomplete_registered_writer_set（旧原件仍存在）。全链原边、跨库原主体与新 owner 登记待证。 |
| 闭包在读和取锁之间改变 | StockMove_changed_location_membership 由第二连接在两次读取之间恢复准确开账成员。REP 整笔从原键重收，两个实际 EF 事务、最终一条 Stock 决定。空 canonical 受既有 decisions 表门保护；跨域空成员谓词待证。 |
| 跨租户与当前无权 | StockMove_legacy_raw_writer_is_fenced、RmaPhysical_current_location_capacity_rights、RepExecution_current_independent_approver_revocation。检验已采用路径的新效果。完整 all-writer 准入和不可区分 404 缺口见恢复表。 |
| 已确认失败、未知提交和回滚 | StockMove_serialization_victim、StockMove_native_deadlock、RepExecution_lost_commit_ack、RmaPhysical_lost_commit_ack、RepExecution_final_parent_write_failure、Stock_original_second_leg_failure。死锁和序列化冲突使用数据库产生的 SQLSTATE。 |

## 验证环境与开发定向记录

原件目录为 `D:/CP6-test-artifacts/WP10-02/exec-20261203T104029Z/`。SDK 10.0.404、Release、PostgreSQL 18.6、Python 3.14.4。backend.ps1 固定精简 PATH、两逻辑核、MSBuild 单节点和串行测试集合。每轮在 C 盘新建回环夹具，同一构建中的 restore、build、test 共用 artifacts-path。数据库业务输入使用 SIMULATED 资料。原有内存单测只作旧调用方回归。

开发定向依次为 preflight 2/2，capacity 1/2，identities 2/4，participant 12/15，recovered 4/4，gates 19/19，membership 6/6。首轮容量测试未观察到新拒绝，重新固定编译输入后补验。接收夹具因旧菜单主键 9144 冲突中断，改用仓库既有的按菜单键准备方法。40001 断言改为核对 EF 包装异常中的 PostgreSQL SQLSTATE。各轮 TRX 均保留，前期失败没有计入候选通过数。

前端源文件和依赖锁没有改动。已安装 426 个包与锁文件的版本、完整性相符，必需包缺失为 0。Vitest、vue-tsc 及 Vite 构建不适用。没有生产迁移、制品、部署或真实库操作。源码取证时，工具输出曾带出仓内隔离测试夹具的口令常量，交付正文未复述该值。

## 候选、主线与修正后验证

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

## 本地交接与恢复

本地代码差异为 9 个文件，新增 759 行、删除 20 行，其中 6 个产品文件和 3 个测试文件。另有本目录 5 个交付文档。最终本地提交、源码树、逐文件 diff、活动席位、工作区状态及准确用时见原件 handoff.json。未修改迁移、质检、台账和工作流。静态审查核对了 origin/main 与候选的工作流事件、过滤和依赖，结果见 workflows.json。

现状为 **BLOCKED**。DEV-2 保留在 `codex/wp10-02`，供总控复核或接续。取得原 WP02 执行器和各原 Owner 写者登记后，继续验证完整闭包、原件读门和拒绝路径。仅经总控独立复核后进入后续登记流程。
