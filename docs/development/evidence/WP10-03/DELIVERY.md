# WP10-03 库存唯一数量过账、移动与原结果恢复

## 卡定义及接续范围

Main 线借用 DEV-2，分支 `codex/wp10-03`，执行者 CP6-EXEC。开工主线为 `5ab2da52dc07a380ddf818ee645ad64877725b98`。直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP09-02、WP10-02 及其传递前置和拆分余卡共 72 项；逐项核了台账 DONE、远端合并提交及祖先关系。跨仓状态与各份依据的摘要在验证目录 entry.json。席位保持登记，任务台账及目标完成状态由总控处理。

| 原卡字段 | 本次交付 |
| --- | --- |
| scope | 实现原 WriteKind 合法来源 RECEIPT／MOVE／CONSUME／SHIP／调整等数量效果与原回执；物理量、来源预算、容量、质量、用途与审计 outbox 同 QuantityUoW；manual／import／job／legacy 入同门，未知 commit 以原 command 或 Stock 操作查回。 |
| acceptance_positive | 合法多腿移动同 Root 守恒；任一腿失败整笔回滚；提交后丢确认只回原 receipt。 |
| acceptance_negative | 同品码的不同 Owner、技术或单位不能混账；不可负量、无源补货、默认质量通过或截断占用差异。跨租户、当前无权的新效果拒绝；原件保留，输出重核当前披露；UNKNOWN 保持原键。 |
| 原规及修订 | [原 AC 与修订逐条映射](AC.md)覆盖 114 条 STK-TC、40 条 STK-REV1-TC、3 条 STK-COR-AC 与 21 条必需修订。original-cases.json 保存每条原始输入、期望和行号。WMS-MASTER-01 工作簿 153 张表、6,937 个有值单元格的阅读记录见 entry.json。|
| 互斥范围 | Main:WMS-STOCK-01、Main:inventory-mutation、StockMovementService.cs、Stock.cs、StockController.cs、StockQueryView.vue、StockMovementServiceTests.cs。兼容路径通过原服务参与点和已登记库存表纳管；无需变更所有列名文件。 |

## 已实现的库存行为

- **原子过账。** 来源 Owner 提供已持久化的计划、叶、真实执行身份、数量及单位、预算、用途和质量决定。库存方独立核清单、半开区间、换算、池版本和物理份额。同一来源的两个移动腿共用一次预算。收货、移库、在途发收、出货、消耗、退回和盘盈亏写入同一库存 Owner。回执保存根、双腿、原生库存流水、池版本、命令与审计事件。跨站点移动保留原出生站点，转入池按实际目的站点登记。原库存表天然键碰撞但维度不同时拒绝该写入。
- **库存占用。** 六种 Claim 与两种 Hold 使用同一事务内的真实来源原件、授权需求、版本和根区间。RSV／UNRSV 写入原生库存流水。领用他人份额、重复消费或越过冻结会回滚。外部申请的完整审批业务由需求或质量 Owner 持有。
- **容量和质量。** 原库位限制与现存量在过账时复核。对于来源计划指定的已登记容量域，数量和容量共用同一连接；准确未收份额、独立新增凭证与原物理份额由容量服务处理。库存回执保留指向容量原件的摘要。WMS-IN 登记的质检收货调用 WP09-02 的真实 guard 与持久使用原件；原 AC-QAP-114 的 [10,60) → [50,100) 成功，等量错坐标失败时同步回滚。质检依据、模拟范围与原动作均在对应测试中明示。
- **写者。** 迁移在原生 T_Stock 注册了延迟约束。涉及已登记库存池的数量变化须匹配实际前后值、版本、业务结果和相应原生流水。登记集合按租户与实际库存位置/身份判断。目录校验核写入关系、触发器定义、唯一索引和角色 ACL。逐个旧写者及原暂挂项见 [写者表](WRITERS.md)。
- **原结果与错误。** 值相同的 UUID、等价的小数和无序集合使用统一语义；有业务次序的集合保序。经来源证明的两个传输身份可以指向同一个库存结果。来源终局拒绝或封闭使用零数量的持久记录，已提交原件继续可查。持久封闭的原意图仍可查询；晚到的新增过账返回 410。相同业务键不同内容先过当前读门。40001、40P01 仅在已参加数量事务且 PostgreSQL 确认中止时整笔重试；COMMIT 丢回包按原命令恢复。核对已登记 RMA、处置、冲正、REP、通用库存和控制原件的每类读权见 [读门对照](RECOVERY.md)。
- **发布边界。** 首次写入和相关查询仍在原业务 Owner 内；外部网络调用不属于库存事务。没有新增通用 HTTP 过账口。RMA 的已登记业务链通过真实控制器、实收入库、库存流水和质量 Owner 走完整场景。新 RMA GET 可按申请、work、库存操作查精确原件。REP 的登记执行沿用原 Transfer/Stock 顺序。无新增前端，现有面板无新的回执字段匹配、草稿清理或恢复按钮。

## 不变量与实测入口

| 提交时必须成立的条件 | 对应回归 |
| --- | --- |
| 同一物理资源只锁一次，空域和范围的新成员受原生事务保护 | StockMove_two_location_aliases_acquire_one_capacity_row_in_the_outer_transaction、StockProfile_rejects_reverse_cycle_upgrade_missing_alias_wrong_connection_and_stale_handle_before_effect |
| 正常移动的来源、目的与原根守恒，第二批不足不能部分成功 | StockMove_source_target_write_failure_rolls_back_root_capacity_receipt_and_parent、StockPosting_second_batch_overdraw_and_native_rollback_leave_no_original_or_source_usage |
| 授权叶与整组别名唯一，累计额度及实物份额不能重复消耗 | StockPosting_cross_wrapper_original_scope_conflicts_and_shared_budget_under_two_connections、StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox |
| 原根的技术身份、货主、单位、序号等稳定，目的站点取真实库位 | StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox、RmaPhysical_new_root_keeps_original_leaf_received_dimension_pool_and_exact_native_slice |
| 持有、需求归属与精确占用量不得截断或串用 | StockPosting_control_source_exact_claim_hold_transitions_and_cas、ReturnDisposition_new_source_exact_spans_preserve_other_reservations_and_detect_pool_changes |
| 容量义务仅实现一次，度量有确切转换，失败撤回库存、份额及原件 | StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox、Capacity_realization_consumes_exact_obligation_once_and_aliases_never_add_quantity |
| 质量使用与数量作用的原始半开区间相同；禁止无据放行 | StockReceipt_policy_uses_native_movement_and_rolls_back_equal_quantity_at_wrong_coordinates、QualityFinal_population_original_leaf_or_full_population_exact_effect_and_native_rollback |
| 错误事务重试使用原键，COMMIT 丢确认读原件，确定拒绝和无效果封闭持久 | StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox、RmaPhysical_lost_commit_ack_recovers_original_and_revocation_retains_received_ranges |
| 当前无法披露时返回与缺键一致的 404；恢复后只能读到原件 | RmaPhysical_actual_HTTP_runs_native_receipt_and_recovers_with_current_read_rights、StockProfile_HTTP_hidden_original_replay_and_conflict_match_missing_then_restore_all_bytes |
| 独立接收、续办和对账遵守原单位、批准、组范围；既有合同及 ACL 保持 | StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping、StockPosting_forward_keeps_old_originals_and_derives_receipt_usage_only_from_direct_original_acl |

## 采用合同

| 调用方持有的业务事实 | 库存方提供者及调用顺序 |
| --- | --- |
| 上游已批准计划、原叶与预算、当前普通读资格、受控地点、质量及用途 | 在外层 OperationsOwner 原生 UoW 中交给 IStockQuantitySourceV1。ReadPlanAsync 只返回当前可披露的原计划。HoldCurrentAsync 和 RequireFinalAsync 分别处理本次新效果和提交点复核。调用 PostSourceWithinOwnerAsync，原键查 ReadSourcePostingWithinOwnerAsync 或 ReadSourceCommandWithinOwnerAsync。跨传输键重放需提供规范来源、实际传输身份和来源 Owner 的整组别名决定。源方终局拒绝需要持久决定；无效果封闭还需要 operation.seal 及独立闭合证据。 |
| 所有将参与的来源、根和共享额度 | 组合动作先调用 StockPostingSourceLedgerV1.Precollect 汇集实际资源。单一动作由 Hold 直接收集。共享资源经 StockResourceRegistrationV1 归并；迟到的新资源要求重新收集同一意图。 |
| 容量谱系、原份额、度量转换、专业委托与当前限额 | 在相应行声明实际仓位和指标、来源与目的腿、当前版本、每个准确根区间和有据关系。REALIZE_UNRECEIVED 关联已登记未收份额，KNOWN_NONE 要求独立来源决定，RELEASE_PHYSICAL 校验实际出生根；容量未覆盖则拒绝该已登记域的过账。 |
| 专业需求、占用、持有、领取及释放 | IStockControlSourceV1 返回原定义、本次可读主体、范围和版本。ApplySourceActionWithinOwnerAsync 冻存动作、根区间、真实流水与审计；复核当前写权、占用归属和版本。 |
| 对账组及所有原腿、准确报告单位；或接收流、epoch、sequence、业务摘要和别名依据 | IStockContinuationSourceV1 的 ReadAsync、CanReadResultAsync、ApplyAsync 和 RequireFinalAsync 参与同一原生事务。SOURCE_APPLICATION 与 RECONCILIATION_APPLY 的专业授权独立于普通查询权。上游须保存实际结果并产生当前可读且可证实的原件指针。 |

通用库存测试明确模拟来源 Owner 的批准与最终准入，物理库存、容量、锁、预算、审计、原生事务使用 PostgreSQL。控制及续办用例同样区分专业提供者和实际数据库操作。已取得物理注册的范围使用 T_Stock 的 SHARE ROW EXCLUSIVE 门保护空池和空范围；不同租户并发库存写入也可能等待该关系门，未测跨租户吞吐上限。已登记容量域的目录门也会串行化同类域写入。

## 剩余出口与依赖边

下表与 task-definitions.json 中直接依赖 WP10-03 的 13 张卡逐项对齐。间接边、原验收逐条原始输入及目标整体判断见 [逐项映射](AC.md)。原工作簿 TC-027／029 的库位流程保留 WP10-01 既有证据。对历史回执、原调拨和既有授占条件的检查不替代专业 Owner 的全部生产采用。

原 AC 的 157 行按证据登记为 11 行已按原输入复演、103 行部分验证、43 行后继整例未运行。21 条必需修订另列。接续卡将按上游原件和实际消费环境复演，WP10-03 的收尾范围为当前分支定向复验和交付复核。

| 直接后继 | 原验收剩余的业务事实与采用动作 |
| --- | --- |
| WP08-06 | MES 领退料以批准物料行、实际单位、领取与退回的根坐标接入，核对材料消耗及原命令。 |
| WP09-06 | IPQC/FQC 将实际检验、授权放行或拒绝绑定数量效果，验证专业质量分区、召回与当前资格。 |
| WP10-04 | 专业控制、占用释放及冲正按原 Claim、冻结、全部原腿和原报告单位接入，补验完整业务闭合与工具入口。 |
| WP10-10 | 调拨请求按真实批准、在途账户、阶段及承接保管人执行两端移动，核对旧任务原键与后续调拨场景。 |
| WP10-13 | 入库/任务提供真实未收义务、准确实现区间、转换、独立收据及后续确认；对应 STK-TC-105 与 REV1-TC-025–032，去重后核联动时序。 |
| WP10-19 | 出货 Owner 给出可用库存、需求绑定、准确装运/外部保管来源、回写与重试；验真实分批与回执披露。 |
| WP11-35 | Finance 按库存原经济效果和原冲正处理计价、精度、所有权及独立消费状态。 |
| WP14-04 | 采购、收货与 IQC 的专业上下游在相同原叶、预算及质量结果上联验。 |
| WP14-05 | 制造领退料／完工／质检集成按各自原决定、实收和消息重试交叉核对。 |
| WP14-06 | RMA、处置、商业及财务联动按原货、原根与原价/款项依据验真实后继。 |
| WP14-07 | 工程版本、技术资格、SPACE 实际资源及作用域在同一实际业务场景验证。 |
| WP14-08 | 跨域消息、竞态撤权及 UNKNOWN 恢复，逐接收方观察实际状态，核对源异体/别名与原决定。 |
| WP14-09 | 正式迁移采用、历史库存/悬账、环境转换、版本与回执指针对齐各仓远端。 |

## 验证与交付

执行原件保存在 `D:/CP6-test-artifacts/WP10-03/exec-20261204T015540Z/`。Release 构建使用 .NET SDK 10.0.404；PostgreSQL 18 在 DEV-2 的 55471–55479 范围创建隔离夹具，同一轮限制单项目/单测试集合并行。前端与 .NET 串行。验证只修改隔离数据库。以每轮 Git tree、筛选器、TRX 及关停记录核对实际覆盖。清单见 [交付前自查](SELFCHECK.md)。

### 上一会话的全量与主线对照

上一会话于 2026-12-04 01:51Z–07:51Z 执行，计 6 小时。总控在 L 卡检查点停掉上一模型。本会话自 08:26:49Z 开始，最迟 11:26:49Z 停手，接收本地产品提交、三个暂存夹具和五份交付草稿，复用已完成的验证原件。

| 验证 | 源码身份 | 结果 |
| --- | --- | --- |
| 候选受影响 .NET 全量，`final.trx` | 产品提交 `1b2951642821a469326c10169e08ab89c8d42194`，`source-provider` 树 `ec664c7f56b93d8242f809f35794d7b481e7ab23` | 836 通过／14 失败／0 跳过，共 850 条。该树早于本次三个夹具的修正。 |
| 主线 .NET 单次对照，`main-control.trx` | 远端主线 `5ab2da52dc07a380ddf818ee645ad64877725b98`，`source-baseline` 另加同请求探针，树 `88addab995ccc0dc1b808a574656c6dc521b4b26` | 4 通过／12 失败／0 跳过，共 16 条。 |
| 前端受影响组，`front-final.json` | 上一会话候选，详见 `report-front.md` | 76/76 通过，8 个文件成功收集。第 9 个文件 `StockQcOwner.spec.ts` 收集 0，主线同况，记为未覆盖。 |

| 对照项 | 候选全量 | 主线对照 | 归属或结果 |
| --- | --- | --- | --- |
| ERP · EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| MES · AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| MES · EveryNonGetAction_IsGuarded_WithConventionalKey | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| MES · MesControllers_AreDiscovered | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| OAWF · EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| PlanPub · EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| PlanPub · ReadPermissions_MatchCurrentDeclaredBindings | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| PlanPub · ResourceKeys_MatchIndependentOracle_Exactly | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| WMS · EveryMutatingAction_HasRequirePermission_WithConventionalKey | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| WMS · ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| WMS · WmsControllers_AreDiscovered | 失败 | 失败 | MAIN-HEALTH-01，消息逐字一致。 |
| LocationInitialization_forward_migration_preserves_each_original_direct_acl_and_group_membership | 失败 | 失败 | MAIN-HEALTH-01，SQLSTATE 42501，归一化随机夹具标识后消息一致。 |
| StockProfile_registered_IN_birth_queries_replays_and_conflicts_share_receipt_and_stock_read_gates | 失败 | 通过 | 本卡测试夹具，软删登记池触发 P0001。 |
| Stock_inheritance_receipt_and_quality_parent_do_not_require_new_independent_stock_grants | 失败 | 通过 | 本卡测试夹具，共享菜单编号不一致触发 23505。 |
| RmaPhysical_actual_HTTP_runs_native_receipt_and_recovers_with_current_read_rights | 通过 | 通过 | 旧封闭请求和既有读权的对照探针。 |
| RmaPhysical_review_unregistered_queries_keep_the_wrong_application_HTTP_response | 通过 | 通过 | 未登记申请兼容探针。 |

整条失败消息比较使用 TRX 的 `ErrorInfo/Message`，仅统一换行符。11 项同指纹包含消息里的完整端点清单，新 GET 的动词、路由和授权特性另有反射用例。归属脚本及每条消息 SHA-256 位于收尾原件目录的 `compare-trx.py` 和 `failure-fingerprints.json`。

### 候选独有失败

- 库存原键读门用例原用 `IsDeleted=true` 模拟池不可读。登记池的延迟触发器拒绝该软删，抛出 `P0001 / STOCK_REGISTERED_POSTING_REQUIRED`。夹具现在断言该保护生效，再通过正式 IAM 部门映射让单个池不可读。缺键、原键查询、同体重放和异体占用键的 404 正文逐字节比较，恢复映射后回到原回执，仍只保留一份收货原件。
- 入库及质检继承用例在 `GrantQuality` 的 `SaveChangesAsync` 阶段失败。退货处置或冲正先用工程夹具登记全局 `wms-stock-qc`，旧工程夹具使用默认编号，质检夹具随后按 429 查找并再次插入同一个 MenuKey。工程夹具复用质检菜单 429，并新增退货先登记、质检后授权的回归。入库及质检继承用例的权限和库存断言保持原样。

### 收尾定向复验

收尾原件位于 `D:/CP6-test-artifacts/WP10-03/exec-closeout-20261204T082649Z/`。定向源码树 `85f53d86985b3d66a3d5961d1b992f381e0772e7` 由原产品提交和三个测试夹具组成。每轮筛选器、源码树、TRX 和实例关停记录使用同标签保存。

| 轮次 | PostgreSQL | 通过／失败／跳过 | 覆盖与结论 |
| --- | --- | --- | --- |
| `targeted-focus.trx` | 18.6，55473 | 82／11／0，共 93 条 | 两项候选独有失败均通过，同菜单后授权和实收部门范围两项补验通过。数量及 GET 声明 15/15。原六组反射 21 通过、11 项既有失败同指纹，另有同一筛选命中的两组反射 42/42 通过。 |
| `targeted-related.trx` | 18.6，55474 | 94／0／0 | StockProfile 9、库存继承 23、RMA 实收 15、工程映射 9、质检 Owner 16、退货处置 9、冲正 9、部门映射探针 4。两项原失败在同组排序下再次通过。 |

`targeted-focus.trx` 的 SHA-256 为 `62f4f7ba8fd20374f57cd7760ac8d0f246fe0095627432a427ffd21310f1cdb0`，`targeted-related.trx` 为 `cc53dca2f6a135018e226fb40662310f5d589b31badd76c875fca74c2138eaf6`。两轮共用同一源码树，均有实例关停记录。收尾只执行定向组，全量、迁移对照及前端沿用上一会话相应树的结果。A2 未量化响应时延，`StockQcOwner.spec.ts` 仍收集 0。真实库迁移和部署保留后续审批及验收。

最终提交位于本地 `codex/wp10-03`。本报告属于该提交的树，提交后生成的 [最终提交与树回执](<D:/CP6-test-artifacts/WP10-03/exec-closeout-20261204T082649Z/closeout-receipt.json>) 固定最终 SHA 和完整树，并核对证据目录以外的内容与定向源码树一致。收尾文件为三个 PostgreSQL 测试夹具与本目录五份证据，产品代码沿用前述产品提交。

### 旧合同与集中审查

同一封闭 DTO 探针在候选和主线均返回 400，正文均为 405 字节且 SHA-256 一致，原始摘要分别为 `closed-candidate.txt` 和 `closed-baseline.txt`。上一会话用 `source-review.json` 记录完整产品差异的规格、质量、权限、迁移、敏感字段和范围检查。本会话核对基线、产品树，复查三个夹具和证据，以及本卡新增 GET 对权限反射的影响。

### 席位与用时

截至报告写入，本次收尾用时 00:32:07，含上一会话累计 06:32:07。提交后核验完成时的秒数见最终回执。DEV-2 保持 CP6-EXEC 的 WP10-03 活动登记，保留本地任务分支待总控复核。远端主线、工作区状态、工作流静态审查、两个隔离端口关停及席位记录的提交后检查一并写入最终回执。

## R1 库存关系锁去重

- **根因。** 通用数量移库先由写事务的 `LockGraph` 将 `public."T_Stock"` 纳入 `SHARE ROW EXCLUSIVE` 关系门，随后来源台账又为同一后端、同一事务、同一关系和模式发出锁请求。修复前以原探针场景复现，应用拦截记录为 2 次，PostgreSQL 同时只报告 1 条已授予的关系锁。见 [OperationsOwnerV1.cs:212](../../../../CP6.Core/Services/Integration/OperationsOwnerV1.cs#L212)、[OperationsOwnerV1.cs:328](../../../../CP6.Core/Services/Integration/OperationsOwnerV1.cs#L328)、[StockPostingSourceLedgerV1.cs:115](../../../../CP6.Core/Services/Wms/StockKernel/StockPostingSourceLedgerV1.cs#L115)。
- **改法。** 来源过账从当前后端、当前数据库与关系 OID 读取已授予的关系锁。写门已持有或有覆盖它的更强模式时直接复用，仅持 `SHARE` 时以 `LOCK_PLAN_UNPROVEN` 拒绝升级。无外层写门时，先锁库存关系再锁过账关系。原有 `LockGraph` 继续覆盖原始 SQL 写者并执行 `SET LOCAL lock_timeout = '10s'`。通用写入口先建事务、取关系门、再调用参加者，带已有事务重入该入口会被拒绝。来源批次仍按原生事务句柄登记及复用。见 [StockProfileExecutorV1.Posting.cs:89](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileExecutorV1.Posting.cs#L89)、[OperationsOwnerV1.cs:183](../../../../CP6.Core/Services/Integration/OperationsOwnerV1.cs#L183)。
- **隔离级别。** 通用移库走 `OperationsOwnerV1.ExecuteAsync` 的现有 `READ COMMITTED`，本路径未接入完整的 OPS-IF-003 组合计划，派工卡未另指定其隔离级别。复用关系门依照手册的物理身份折叠及同事务持锁要求。见 [OperationsOwnerV1.cs:206](../../../../CP6.Core/Services/Integration/OperationsOwnerV1.cs#L206)、[事务手册 §1.1](../../../design-handbook/remediation/03-transactions-and-recovery.md#11-计划获取及提交)。
- **验收与剩余出口。** WP10-03 的范围仍以原合法 WriteKind 数量效果、同事务来源预算／容量／质量／用途／审计、旧写者纳管及原键恢复为准。双连接用例只模拟上游来源批准，实际执行先入库 10、两个不同原键争用同一根区间、关系锁等待、提交及原键查询，补证 STK-TC-008 的数量守恒与原结果。正式在途业务链的原单据回放仍由 WP10-10 承接，原 AC 与其他依赖出口见 [AC.md](AC.md) 和本报告的剩余出口表。

### R1 定向结果

原件为 `D:/CP6-test-artifacts/WP10-03/exec-r1-20261204T100339Z/`。候选代码验证树为 `09d97650098dcbd268ff4a75a9254503f3091dc4`。PostgreSQL 18.6 的复现和候选回归分别使用隔离端口 55471 和 55472，反射运行分配 55473。

| 运行 | 通过 | 失败 | 跳过 | TRX SHA-256 |
| --- | ---: | ---: | ---: | --- |
| 修复前复现 `red.trx` | 1 | 1 | 0 | `46b908f32047237760cc08bb1d4bf32ff6268889f2751eef25fe76db05201c4d` |
| 修复后定向 `targeted.trx` | 68 | 0 | 0 | `c3f69743ed61b04f272e8650f6200d1ebbab5335bce42ea2a28836eaa2c6b274` |
| 权限反射 `reflection.trx` | 64 | 11 | 0 | `33853daa628c2f9eb13048f5df5a6e8149fcf452d4ccd367f347c57013640fc5` |

- 68 项包括 R1 新用例 2、StockDirectMove 16、StockProfile 10、RmaPhysicalReturn 16、ReplenishExecution 9、StockMovementServiceTests 14、StockPostingMigrationPostgreSqlTests 1。新移库用例观察到另一后端等待首个后端，最终库存 4／6，一份持久移库结果、两条原生账腿、按原键查询正文相同，首笔实际发出 1 次取锁请求。独立入口在两个连续事务中各取锁一次，事务内重复调用复用，已有更强模式时额外请求为零，仅持 `SHARE` 时拒绝升级。见 [StockPostingRelationLockPostgreSqlTests.cs:37](../../../../CP6.Tests/Erp/StockPostingRelationLockPostgreSqlTests.cs#L37)、[StockPostingRelationLockPostgreSqlTests.cs:227](../../../../CP6.Tests/Erp/StockPostingRelationLockPostgreSqlTests.cs#L227)。
- 反射 11 项既有失败与已核实主线 `5ab2da52dc07a380ddf818ee645ad64877725b98` 的 `exec-20261204T015540Z/main-control.trx` 逐项消息指纹一致，新增失败为零，原库存回执 GET 声明用例通过。主线 TRX SHA-256 为 `b832fc3fc01fc85d6455308db35bd0d757d5dd9999006aee7abf6e9b0cf0665a`。逐项指纹见 `reflection-summary.json`。
- 本轮运行范围为表内定向组。F2 复用了此前通用来源的 40001／40P01 和实际 COMMIT 丢确认用例，R1 重新执行了移库与补货的整笔重试和 RMA 原键查回。见 [R1 自查](SELFCHECK.md#r1-关系锁返工自查)。
- 截至记录定向结果，R1 用时 00:33:50，累计 07:06:52。最终提交、工作流静态检查、远端基线回读、端口关闭与用时见原件目录的 `receipt.json`。DEV-2 保持 WP10-03 活动登记，任务分支保留供总控复核。

## R2 保存点回滚后的库存与过账持锁

- **根因。** `ROLLBACK TO SAVEPOINT` 释放保存点以后取得的关系锁和事务级来源键锁。原 `PostingBatches` 随 C# 事务句柄存活，命中后直接返回，导致库存写门实测为 1 → 0 → 0。若外层预先取得全部关系锁，回滚后旧缓存仍会把已撤销的键集当成当前批次，拒绝合法的替换键。两条回归均在 R1 候选上复现。参见 [PostgreSQL 保存点与锁](https://www.postgresql.org/docs/18/explicit-locking.html)。
- **改法。** 每次进入从 `pg_locks` 核对当前后端和数据库已授予的锁，按 OID 检查 `T_Stock` 写门和 14 张过账关系，并核实缓存键对应的来源锁。有效批次仍只允许已收集键的子集。批次证明失效时，先按库存关系、过账关系的顺序补锁，再校验写者、按原顺序补缺失的来源锁，全部成功后登记键集。只有 `SHARE` 且需要写锁的关系拒绝升级。来源锁的有符号 `bigint` 按 PostgreSQL 目录的高低位还原。见 [实时持锁与批次核对](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileExecutorV1.Posting.cs#L96)、[关系锁补取](../../../../CP6.Core/Services/Wms/StockKernel/StockProfileExecutorV1.Posting.cs#L132)和 [PostgreSQL pg_locks](https://www.postgresql.org/docs/18/view-pg-locks.html)。
- **原入口边界。** 本次改动位于 WP10-03 新增的数量过账参加者。沿用 `OperationsOwnerV1.LockGraph` 的原关系门与锁超时，以及外层事务的一次提交。正向验收仍以合法多腿同 Root 守恒、任一腿失败整笔回滚、提交丢确认按原键返回原回执为准。原 AC 剩余出口沿用上表 13 条依赖边，STK-TC-008 正式在途原单据回放由 WP10-10 承接。负向验收范围见 [原 AC 逐项映射](AC.md)。

### R2 定向结果

原件为 `D:/CP6-test-artifacts/WP10-03/exec-r2-20261204T112127Z/`。候选验证代码树为 `dfbb8b5bfade81be2ae0f123cd4ebdf676bf8fa2`。新增用例使用 PostgreSQL 18.6 的本地隔离实例，验证全过程只用测试夹具。

| 运行 | 通过 | 失败 | 跳过 | TRX SHA-256 |
| --- | ---: | ---: | ---: | --- |
| 修复前复现 `red.trx` | 0 | 2 | 0 | `411127a6f7d77f28fcc02c756b966983545d22bc470455f24d470b1c7eda6193` |
| 修复后新增用例 `green.trx` | 2 | 0 | 0 | `52d66fd0bcd63eca10f510a9e1cbe64f2713f941c150f1a5c15c30beacab94a6` |
| 七组候选定向 `candidate.trx` | 70 | 0 | 0 | `2b4f817f3c6c44e724ea49ce1a0f4780249ded8a5ed661133b1be6c7cd8db8ac` |
| 权限反射 `reflection.trx` | 64 | 11 | 0 | `4b455c3261ceeba070d533446320501bb9a392b861af5719dcab2ccefdb27058` |
| 首轮原探针 `probe-first.trx` | 1 | 0 | 0 | `b42f5d63d06518dd8f0195af901fdcb12cbf98ff52beb4081a005f96d769d5a4` |
| R1 原探针 `probe-r1.trx` | 2 | 0 | 0 | `587c60ecbac5ca8fdfddf8defebad956af381335d64d9f0795d8d87319b26af9` |

- 七组按源文件归组为关系锁 4、StockDirectMove 16、StockProfile 11、RmaPhysicalReturn 15、ReplenishExecution 9、StockMovementServiceTests 14、StockPostingMigrationPostgreSqlTests 1。相对 R1 总控候选的用例名逐项核对，只有两条新增保存点用例，详见 `candidate-case-delta-vs-r1.json`。双连接移库实际等待写门，首笔请求一次，库存 4／6，持久结果一份、移动腿两条，按原键查回一致。
- 反射 11 项失败与主线 `5ab2da52dc07a380ddf818ee645ad64877725b98` 的失败消息逐项同指纹。主线原件 `exec-20261204T015540Z/main-control.trx` 的 SHA-256 为 `b832fc3fc01fc85d6455308db35bd0d757d5dd9999006aee7abf6e9b0cf0665a`。库存回执 GET 的授权声明用例通过，完整对照见 `reflection-summary.json`。
- 首轮原探针重新观察到第二后端实际等待和一次显式库存关系锁请求。R1 原探针保存点锁数为 1 → 0 → 1，复用同一物理连接时新事务重新取得一次写门。探针原文件哈希见 `probe-sources.sha256`。
- [R2 自查](SELFCHECK.md#r2-保存点返工自查)列出 B3、F1、F2 的取锁、外层回滚、40001／40P01 整笔重试和 COMMIT 丢确认按原键恢复证据。验证限定于上表，各 PostgreSQL 实例使用 DEV-2 专用端口，停机记录、筛选器、摘要和 TRX 随原件保留。
- 截至复跑原探针并完成摘要回读，R2 用时 00:37:34，累计 07:45:30。提交后核验的完整时长、提交树、端口与席位状态见原件目录 `receipt.json`。任务分支留在 DEV-2 供总控复核。

## 同 PR 台账登记与总控独立复核

产品候选为 `86c2368cb1c7990eac1b0919e2efc6933118ede1`，对应 [Draft PR #1373](https://github.com/GTX537/CP6/pull/1373)。本次同一 PR 只补台账及交付说明，不增加产品、测试或迁移改动。新增前滚迁移 `20261204010000_StockPostingSourcesV1` 的测试原件纳入台账 `migration_original`，隔离测试库通过不代表真实库迁移或部署。

| 总控独立复核 | 结论与范围 | 原件 |
| --- | --- | --- |
| 首轮 | **FAIL**：同一事务两次请求 `T_Stock` 的 `SHARE ROW EXCLUSIVE`；候选 298/310、组合树 296/308，各有 12 项与主线同指纹。 | `D:/CP6-test-artifacts/WP10-03/coord-verify-20261204T090250Z/COORD-VERIFY-RECEIPT.md` |
| R1 | **FAIL**：保存点回滚后再入漏锁，写门 1 → 0 → 0；候选 68/68、组合树 18/18，反射 64/75 中 11 项与主线同指纹。 | `D:/CP6-test-artifacts/WP10-03/coord-verify-r1-20261204T103903Z/COORD-VERIFY-R1-RECEIPT.md` |
| R2 | **PASS**：写门恢复为 1 → 0 → 1；候选 70/70、组合树 20/20，三份探针合计 4/4，反射 64/75 中 11 项与主线同指纹。 | `D:/CP6-test-artifacts/WP10-03/coord-verify-r2-20261204T120005Z/COORD-VERIFY-R2-RECEIPT.md` |

执行方首轮在 L 卡检查点被总控停模型，受影响全量及主线对照的剩余运行由总控脚本接续，原件为 `D:/CP6-test-artifacts/WP10-03/exec-20261204T015540Z/commander-continue.log`。唯一一次全量为 836/850：12 项与主线同名同指纹，另两项为夹具问题；两项修复后在收尾定向 94/94 中复验。R1 定向 68/68；R2 新增 2/2、七组定向 70/70。各轮源码树与未重复范围见前文，不把较早树的全量冒充最终树重跑。

原 AC 中 `STK-REV1-TC-015` 的后继整例未运行；总控 2026-12-04 裁定由 WP14-08 接续，覆盖跨域消息、竞态撤权与 UNKNOWN 恢复，见 [AC.md](AC.md)。其余未完成原 AC、21 条必需修订及专业 Owner 采用继续按本报告的 13 条直接依赖边接续；三个已按原输入复演的容量场景仍需正式来源采用。

PR #1373 合入受保护的 main 后，总控须核对远端同时包含产品候选和本次台账提交，本次卡级 DONE 登记方生效。台账 `remote_main_sha` 暂记远端须包含的产品候选祖先，实际远端合并 SHA 由总控合并后记录；WMS-STOCK-01 目标保持 PLANNED／OPEN_GAPS。

## 有效时间与预算

执行方首轮 21,600 秒、收尾 1,982 秒、R1 2,094 秒、R2 2,334 秒，累计 **28,010 秒**；依据 `D:/CP6-test-artifacts/WP10-03/exec-r2-20261204T112127Z/receipt.json` 的 `total_elapsed_seconds` 及各轮回执。L 卡预算为 28,800 秒，本卡未使用缓冲、未新增拆卡。总控独立复核、脚本接续和本次台账登记另计，不并入执行方累计。
