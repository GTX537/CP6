# WP11-07 信用预留、特批与 Sales AR 最终参与

## 范围和版本

DEV-2 借位 Main，在 codex/wp11-07 执行。起点为本地已核实的 origin/main 和 HEAD `75902bec68e7b64a26810636254cf6323cadf2e4`。WP02-10、WP02-13、WP02-13b、WP11-05、WP11-06、WP11-65 的 source 与 remote_main 均为基线祖先。按 [任务定义](../../task-definitions.json)、[WP11 计划](../../task-plans/WP11.md#wp11-07)、[FIN-CREDIT-01](../../../design-handbook/modules/FIN-CREDIT-01.md)、[C05 交付](../WP11-06/DELIVERY.md) 和 R1 执行。[逐项验收表](AC.md) 记录 104 个原场景和 6 个修订的边界。

| 原卡要求 | 提供者与验收定位 |
|---|---|
| C06 完整 15 类锁重算、预留、特批及原结果 | CreditBookingLocksV1、CreditReservationV1、CreditExceptionOwnerV1、CreditBookingOwnerV1。R 竞争、L 未知提交和发运、X 授权与撤销、H 读门 |
| Sales 消费、减少、AR 最终参加 | CreditFinalParticipantsV1。L、S、I、J 采用同一 CP6Context 和 PostgreSQL Serializable 事务。没有公开消费路由 |
| lineage 转 AR_OPEN、FinanceReceipt、切换约束 | CreditBookingStoreV1、CreditCutoverV1 和 20261220001000_CreditBookingsV1。I 单一计量，G 启用和回退，M 前滚和授权 |

## 调用合同与专业来源

C01 单独检查 credit-options-read，以订单号经普通订单范围、价格与金额读权查回原订单标识和可用账套。C03、C04、C02 和 C05 使用现有 Owner。C06 输入为原命令键、C05 的六字段评估引用、可选特批和可选替换预留。订单、交期、客户、政策、准确币种和增量由服务端再取。调用方无权提交额度或可用余额。有效目录必须有 Sales 和 FIN-CREDIT 对同一正文的两份已提交证明。缺证、断链、冲突、过时或 FX 不足均不签发预留。多交期可以随原目录共同核证 SalesTargets。A 核对每项与完整交期相同、币种一致且合计精确等于销售行原额。未提供旧目录可选字段时保留其原字节，缺少逐项分摊依据时不推测调价分配。

- C07 读取预留，C08 在强标签下释放或登记到期。预留只计正差额。零差额发运仍需当前核查。已消费、已释放、已到期、已替换的记录不能再消费。释放不修改订单本金或 AR。
- C09 对 HOLD 提交申请。C10 使用独立 Finance 审核人的当前权限及专业证据。证据种类为 `EXCEPTION_DECISION`，正文采用 `DecisionClaim`，绑定申请、政策、主体、审批人、决定、币种上限、期限和理由。C11 撤销、C12 查询。普通查询不返回审批人和专业证据。使用次数在最终参加事务内追加。UNKNOWN 不能用特批变为 PASS。
- C13 以当前租户、账套、主体、POST、规范路由和原键查询。先核披露再回放或报告异体，未命中和撤权都返回 404。原账、审计、信用事件和 Outbox 一起提交。重试只针对已知回滚，40001 由外层整笔恢复。提交结果不明时保留原键。
- C14–C16 在 `/api/fin/credit/v1/admin/cutover/{step}` 使用 prepare、activate、rollback。按伙伴冻结签发水位、原目录和逐订单逐交期采用清单，激活重新比对并排空共享写许可。回退要求期限内、未产生新效果且清单不变。管理员路由只供授权管理者调用，本次没有执行真实切换。

### 最终参加与锁序

销售调用 SalesCreditParticipant.ConsumeAsync 或 SalesExposureReductionParticipant.ReduceAsync。应收调用 FinArFinalPostParticipant.PostAsync。调用人传现行事务、账套上下文、CreditFinalInputV1 和本地业务回调。回调按原 operation 在同一 Main 原结果账记录真实业务结果，返回确切原字节。参加者查验调用人、原事务、输入、结果和订单，再写信用后继与两方 Outbox。调用人承担唯一提交、失败回滚和 40001 整笔重试。最终声明使用延迟外键，防止缺少 FIN-CREDIT Outbox 时只提交外围写入。C13 保留外围结果原字节、逐交期后继、Transfer 和 D13 原件及开账金额。AR 使用 WP11-05 的可逆类型绑定、WP11-62 的 D13 发布和 WP11-06 的互斥计量。GL 入账完成、资金、履约各有独立原件。

| 顺序 | 资源与持有方式 |
|---|---|
| 1–3 | IAM 共享门、租户和法人的 BpScopeGuard S、BP 命令或 useKey X |
| 4–7 | 有账号时锁 MappingScope 并验当前 Owner 选择、ReverseClaim、BpRoot、角色和状态 S，无账号保留空类并查反向占用 |
| 8–10 | 按订单 ID 顺序取 Sales 根及行，消费或减少的目标 X，其余 S。随后锁政策及身份绑定 S、账套伙伴 CreditScope X |
| 11–13 | AR 时钟与前沿，过账 X 其余 S。lineage X、ReservationSet 预留与消费 X，减少和 AR 过账 S |
| 14–15 | 特批普通检查 S，决定、撤销和实际使用 X。最后按原操作键锁 CommandResult X 并二次查重 |

每步证明绑定 PostgreSQL 实际事务、租户、坐标和模式。销售根复用 OrderSourceFacts.LockNative 的事务内登记，保存点回滚撤销登记。BP 变更仍由原工作区持独占 Guard，不新增 BP 写者。

### 写者台账

| 入口 | 本卡边界 |
|---|---|
| CreditControlService、旧 /api/fin/ar/credit/check 和订单信用观察 | 保留旧查询和 DTO，不产生预留或许可 |
| 旧销售订单头、明细及旧应收发票 | 迁移的 credit_order_epoch、credit_line_epoch、credit_invoice_epoch 检查旧、新客户的登记范围。未切换照旧。启用或封存后拒绝旧写者。原业务命令仍由原 Owner 保留 |
| C05 观察 | 沿用原入口，启用后计入新效果，避免带结果回退 |
| C06、C08、C09–C11、管理、三条内部参加路径 | 通过同一个 CreditBookingOwnerV1 写门和不可变事件账，不向角色直接授权 |
| 权限目录 | FinCostViewSeed 和迁移只登记动作。IamRolePolicyAdministrationV1.Catalog 从 Sys_MenuAction 读取，RolePolicyEditor.vue 逐项显示可选权限。既有角色未获新授权 |

### 页面回执比较

| 路径 | 必须相符 | 缺字段处理 |
|---|---|---|
| C05 | 身份、请求序号、订单、动作、规范路由、原命令、评估 ID、修订、摘要及完整主体 | 缺任何必需字段丢弃，保留待确认 |
| 预留与特批申请 | 上述命令坐标、FinanceReceipt、评估引用六字段、结果子键及状态 | 两侧同缺、空串、错 Owner 或非法 UUID 均无效 |
| 释放、决定、撤销 | 路由对象、标签绑定、状态、返回的订单与动作 | 不使用缺失值参与相等比较，数值须为有限整数 |
| C07、C12、C13 | 当前身份、对象、读序号、当前订单和原查询键 | 隐藏、缺键及未能核实的响应不覆盖当前页面 |

页面通过 store 的 draftRevision 作废旧准备。details 替换、setOperationType、loadFromDto、clearForm、reset 以及调用它们的新建、清空、换单、换身份入口统一失效。在途原键与原正文另以 identityStamp 绑定，发出前即为待确认。刷新只能按原键查询。明确回滚可同键重试，改稿放弃旧键。信用页面不执行正式销售确认。

## 剩余出口

| task-definitions.json 直接依赖边 | 原验收剩余责任 |
|---|---|
| WP04-16 | 正式商业确认审批、报价或直接来源、真实销售预留消费、当前 BP 和技术终核、H08 及取消恢复 |
| WP11-27 | 应收收入事件、独立 FinancePlan、GL 完成、真实发票过账和 AR 最终参加 |
| WP14-06 | 真实专业参数、资金、贷项、FX、准确净额、各 Owner 原键和最终效果联验 |
| WP14-08 | 真实撤权、未知提交、迟到结果、ATP 观察与跨域恢复 |
| WP14-09 | 历史规模、旧命令墓碑与原件、真实权限、写者清单、生产切换和兼容回退演练 |

共用登记冲突点为 Program.cs、OwnerPermissionRoutes.cs、FinCostViewSeed.cs、Core 迁移顺序和 IdentityDirectoryCoreCatalogV1.json。由总控在集成时串行处理。未修改台账、触发 Actions、部署、发包或执行真实数据库操作。

## 探针索引

表内行号指向 CP6.Tests/Fin/ 下的用例，模拟边界和退出结果见下方验证记录。

| 标记 | 文件与行号 | 用例 |
|---|---|---|
| R | [CreditReservationPostgreSqlTests.cs:18](../../../../CP6.Tests/Fin/CreditReservationPostgreSqlTests.cs#L18) | `WP1107_reserve_race_recomputes_and_replays_only_committed_intent` |
| L | [CreditReservationPostgreSqlTests.cs:55](../../../../CP6.Tests/Fin/CreditReservationPostgreSqlTests.cs#L55) | `WP1107_lost_commit_preserves_delta_and_final_rollback_restores_reservation` |
| P2 | [CreditReservationPostgreSqlTests.cs:85](../../../../CP6.Tests/Fin/CreditReservationPostgreSqlTests.cs#L85) | `WP1107_second_schedule_failure_cannot_commit_outer_use_or_partial_shipment` |
| X | [CreditBookingBoundaryPostgreSqlTests.cs:140](../../../../CP6.Tests/Fin/CreditBookingBoundaryPostgreSqlTests.cs#L140) | `WP1107_approval_requires_independent_current_reviewer_and_committed_subject_evidence` |
| S | [CreditBookingBoundaryPostgreSqlTests.cs:18](../../../../CP6.Tests/Fin/CreditBookingBoundaryPostgreSqlTests.cs#L18) | `WP1107_reduction_rollback_original_and_stale_schedule_rejection` |
| I | [CreditBookingBoundaryPostgreSqlTests.cs:51](../../../../CP6.Tests/Fin/CreditBookingBoundaryPostgreSqlTests.cs#L51) | `WP1107_ar_post_uses_real_binding_and_transfers_exactly_once_or_rolls_back` |
| H | [CreditBookingProbePostgreSqlTests.cs:76](../../../../CP6.Tests/Fin/CreditBookingProbePostgreSqlTests.cs#L76) | `WP1107_closed_fields_precision_and_recovery_hidden_under_revocation` |
| J | [CreditBookingProbePostgreSqlTests.cs:19](../../../../CP6.Tests/Fin/CreditBookingProbePostgreSqlTests.cs#L19) | `WP1107_uncommitted_original_and_lock_registration_follow_savepoints` |
| G | [CreditBookingProbePostgreSqlTests.cs:120](../../../../CP6.Tests/Fin/CreditBookingProbePostgreSqlTests.cs#L120) | `WP1107_cutover_rollback_requires_clean_epoch_and_current_manifest` |
| M | [CreditPolicyMigrationPostgreSqlTests.cs:14](../../../../CP6.Tests/Fin/CreditPolicyMigrationPostgreSqlTests.cs#L14) | `WP1107_booking_forward_preserves_sources_and_never_grants_inherited_rights_directly` |
| A | [CreditReservationPostgreSqlTests.cs:125](../../../../CP6.Tests/Fin/CreditReservationPostgreSqlTests.cs#L125) | `WP1107_options_and_certified_schedule_targets_require_full_authority_and_exact_sum` |

## 验证与复用

证据目录为 `D:/CP6-test-artifacts/WP11-07/exec-20261220T001858Z/`。所有构建、测试及类型检查均经 heavy-guard.ps1 单步互斥。十项目清单见 WP1107.slnx，最终生产及测试文件采用 candidate-files.txt 中的 Git 对象。调试阶段每次源码输入改变后再构建，最终复用 build5。运行器只把工作区根和租户 CLI 定位指向本次授权路径，原发现、分组、端口、超时和清理逻辑不变。

| 证据 | 结果 |
|---|---|
| build5.log | 十项目 Release /m:2，0 错误，319 个警告。保留原项目依赖与分析器警告，无本卡新增文件的编译警告。 |
| final/summary.json、final/results、final-filter.txt | 42 项全部执行通过，失败 0、跳过 0。路由 1，Core 审查目录 2，信用业务与迁移 34，订单与 BP 5。含本卡全部 11 个 PostgreSQL 用例。 |
| pg2-review、final/logs/p002.test.log | 实机 PG18 生成后核对仅新增 7 个触发器、2 个函数、1 个迁移号，身份依赖投影按行结束符归一完全相等。最终编译原件复跑两项目录门禁通过。 |
| ui2.log、ui3.log、type3.log | 先跑 3 个文件 11 项全通过。增加独立选项读权后，最新面板 7 项全通过，另 5 项既有敞口回归沿用 ui2。vue-tsc --build --force 通过。 |
| browser/result.log、cleanup-check.txt | 一次 gstack 浏览器回放在途刷新，1 次写、1 次按原键查询，未命中保留待确认。回放使用失联传输模拟，未模拟财务成功。回放服务和本卡 PG 均已停止，55471–55480 无监听。 |

原失败证据保留在 pg1–pg4、type1.log。pg1 的 3 个失败源于 Outbox 外键未指定两列唯一键。pg2 目录及迁移通过，8 项因模拟伙伴携带未登记的采购字典默认值被真实 BP 读门拒绝，改为仅登记所需角色资料。pg3 通过 6 项，另 3 项发现保存点子事务号不能等同顶层号、外域空字符不能在 PostgreSQL 用文本 JSON 拆读、禁止自审应保留明确拒绝。改用同一 Serializable 快照内写前、写后原账比对和原始字节反序列化，单列自审错误。pg4 相关 4 项通过。首次类型检查的 Axios 配置与测试断言类型已修正。

数据边界为隔离模拟账套、伙伴、销售目录、特批证明与外层业务回调。实际执行 Main 授权、BP I02、Sales 确认原件读取、专业政策、双目录、预留账、最终参加、AR 发布、GL 可逆身份使用、原账和 Outbox 持久化。未对外发送消息，未证明真实生产审批、真实切换、正式商业确认及正式财务过账。原场景整套逐向量运行、真实权限矩阵、旧系统命令迁移和全站回归未运行。
