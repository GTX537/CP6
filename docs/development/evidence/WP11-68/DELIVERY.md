# WP11-68 财务与成本旧用例回归修复

## 开工和合同依据

- Main 线借用 DEV-2，工作目录 `D:/CP6-worktrees/dev-2`，本地分支 `codex/wp11-68`。开工远端基线 `603cd77b670b153bc3545d8e31dbc843d48fc8cd`，来源为登记卡定义的 PR #1411。WP11-08 已登记 DONE，期间门提交 `95ad2895` 是基线祖先。
- 27 条验收名单取总控本机 `WP11-68-REPRO-20261210/local-failures.json`。本卡使用本机模拟业务数据、Windows .NET 及隔离 PostgreSQL。基线与候选的编译、数据库和临时目录均位于本卡执行目录。使用前核对了 DEV-2 状态和卡定义的全部 11 项互斥资源。
- 期间合同依据为 [WP11-08 交付报告](../WP11-08/DELIVERY.md) 的已采用写者、兼容用途和 R6 夹具审计，以及 [FIN-CLOSE-01](../../../design-handbook/modules/FIN-CLOSE-01.md) 的批准日历、写入准入与关账规则。模拟期间由 WP11-08 已有的 `SimulatedFiscalCalendar.PrepareAsync` 预建，随后通过真实业务入口读期过账。

## 归因与实现

基线照原过滤器复现 27 条，名单无差异。12 条直接返回 `CALENDAR_GAP`。原清单中的 11 条 `Assert.Equal` 实际包含 8 条金额差异和 3 条状态差异，其余 4 条分别在单行、成功、重复拒绝及单条查询断言失败。对照各入口的实际记账日，27 条均归为夹具缺期间。金额为零的场景均因对应凭证未生成。业务日期、计算口径、期望金额及所有原断言保留。

AP 使用原发票日。库存桥按库存事务日，完工成本沿 WP11-08 已登记的旧处理日，出货用确认生成的原发票日。成本接出货两条用例分别补当前结转日与固定发票日所落期间，保留历史发票日。采购到 AP 两条用例共用 2026-06-12 的发票日期和类内数据库夹具。DateTime.Today 用于原产品已经采用当天时间的场景，固定日期沿原输入值。

本卡的共享改动限于测试类内的初始化路径。AP 账龄及红字、成本差异、跨模块油路、盘点、完工成本、采购到 AP 和库存 GL 共用各自类内已有初始化入口。定向运行覆盖这些入口的 33 条调用方，包括缺单价、生产入库、出库不记库存凭证和零成本初次跳过等旧反例。跨文件的 `SimulatedFiscalCalendar`、产品服务、期间门、迁移、触发器、权限和台账没有文件差异。

## 27 条逐条根因表

文件位置均相对 `CP6.Tests/`。失败点行号取本卡指定基线，补齐位置行号取候选。红态为 `baseline.trx`，绿态为 `targeted.trx`。

| 序号 | 用例 | 基线失败点 | 归类 | 根因与原断言依据 | 补齐位置 | 基线 → 定向候选 |
| ---: | --- | --- | --- | --- | --- | --- |
| 1 | `CostSettleActualTests.Settle_CreditsActualLaborOverhead_FgAtStandard_VarianceToCogs` | `CostSettleActualTests.cs:34` | 夹具缺期间 | `CALENDAR_GAP` 截断成本结转，三张凭证未生成。实际料工费 1,560、FG 标准 1,700，差额 140 贷 COGS，WIP 借贷净零。 | `CostSettleActualTests.cs:21` | 失败 → 通过 |
| 2 | `ApAgingAndCreditMemoTests.Aging_BucketsByDueDate` | `Fin/ApAgingAndCreditMemoTests.cs:52` | 夹具缺期间 | 四张发票的同一发票日缺期，`CreateAsync` 拒绝，账龄行为空。按原到期日应为 100／200／400／800，合计 1,500。 | `Fin/ApAgingAndCreditMemoTests.cs:21` | 失败 → 通过 |
| 3 | `ApAgingAndCreditMemoTests.CreditMemo_Posts_DebitAp_CreditExpenseTax_ReconcileMatched` | `Fin/ApAgingAndCreditMemoTests.cs:76` | 夹具缺期间 | 普通发票和红字共用发票日，缺期使红字建票返回失败。红字借应付 300、贷材料 300，原应付 1,000 减 300 后余额 700。 | `Fin/ApAgingAndCreditMemoTests.cs:21` | 失败 → 通过 |
| 4 | `ApAgingAndCreditMemoTests.FinAp_CreateInvoiceFromPurchase_Posts_AndIsIdempotent` | `Fin/ApAgingAndCreditMemoTests.cs:105` | 夹具缺期间 | 采购建票返回 `CALENDAR_GAP`，未形成已过账 AP。数量 2 × 单价 500＝1,000，重放仍只一张。 | `Fin/ApAgingAndCreditMemoTests.cs:21` | 失败 → 通过 |
| 5 | `CostVarianceSettleTests.EndToEnd_SettleThenShip_NoStandard_FgNetsZero_CogsEqualsActual` | `Fin/CostVarianceSettleTests.cs:238` | 夹具缺期间 | 结转当天缺期，首段结转失败。出货沿用原发票日另补期间。无标准，FG 按实际 550 借贷抵消，COGS＝550，差异凭证零张。 | `Fin/CostVarianceSettleTests.cs:169–170` | 失败 → 通过 |
| 6 | `CostVarianceSettleTests.EndToEnd_SettleThenShip_WithStandard_FgNetsZero_CogsEqualsActual` | `Fin/CostVarianceSettleTests.cs:202` | 夹具缺期间 | 结转当天缺期，首段结转失败。出货沿用原发票日另补期间。FG 标准 500 借贷抵消，COGS＝500＋50＝实际 550。 | `Fin/CostVarianceSettleTests.cs:169–170` | 失败 → 通过 |
| 7 | `CostVarianceSettleTests.Settle_ActualEqualsStandard_NoVarianceVoucher` | `Fin/CostVarianceSettleTests.cs:124` | 夹具缺期间 | `CALENDAR_GAP` 阻断成本凭证。实际和标准各 800，FG＝800，无差异凭证。 | `Fin/CostVarianceSettleTests.cs:26` | 失败 → 通过 |
| 8 | `CostVarianceSettleTests.Settle_ActualOverStandard_PostsVarianceDebitCogs_FgAtStandard_WipNetsZero` | `Fin/CostVarianceSettleTests.cs:56` | 夹具缺期间 | `CALENDAR_GAP` 阻断成本凭证。实际 900，FG 标准 800，COGS 借 100，WIP 净零。 | `Fin/CostVarianceSettleTests.cs:26` | 失败 → 通过 |
| 9 | `CostVarianceSettleTests.Settle_ActualUnderStandard_PostsVarianceCreditCogs_FgAtStandard_WipNetsZero` | `Fin/CostVarianceSettleTests.cs:94` | 夹具缺期间 | `CALENDAR_GAP` 阻断成本凭证。实际 700，FG 标准 800，COGS 贷 100，WIP 净零。 | `Fin/CostVarianceSettleTests.cs:26` | 失败 → 通过 |
| 10 | `CostVarianceSettleTests.Settle_NoStandardCost_KeepsActualFullAmount_NoVarianceVoucher` | `Fin/CostVarianceSettleTests.cs:145` | 夹具缺期间 | `CALENDAR_GAP` 阻断成本凭证。无标准，FG 按实际 500 入账，无差异凭证。 | `Fin/CostVarianceSettleTests.cs:26` | 失败 → 通过 |
| 11 | `CostVarianceSettleTests.Settle_Replay_DoesNotDuplicateVarianceVoucher` | `Fin/CostVarianceSettleTests.cs:269` | 夹具缺期间 | 首次结转即返回 `CALENDAR_GAP`。实际 900、标准 800，原断言为 WIP、FG、VAR 各一张，重放返回 `E-FIN-402`。 | `Fin/CostVarianceSettleTests.cs:26` | 失败 → 通过 |
| 12 | `OilRouteE2ETests.E1_PurchaseReceipt_ToGl_DebitInventory_CreditGrni` | `Fin/OilRouteE2ETests.cs:113` | 夹具缺期间 | 库存收货成功，桥接凭证因交易日缺期未生成，库存借方实测 0。10 × 30＝300，应借库存、贷 GRNI。 | `Fin/OilRouteE2ETests.cs:55` | 失败 → 通过 |
| 13 | `OilRouteE2ETests.E2_OrderToShip_ToAr_AndCogs` | `Fin/OilRouteE2ETests.cs:186` | 夹具缺期间 | 发票日期取出货确认当天，缺期导致 AR 没建票，查询无行。收入 10 × 100＝1,000，按工单标准 40 × 10 结转 COGS 400。 | `Fin/OilRouteE2ETests.cs:55` | 失败 → 通过 |
| 14 | `OilRouteE2ETests.E3_WorkOrderComplete_FullChain_BackflushCollectSettleVariance` | `Fin/OilRouteE2ETests.cs:261` | 夹具缺期间 | 反冲、归集完成，结转当天缺期，成本单停在 `Collected`。实际 20 × 5＝100、标准 18 × 5＝90、差额 10 入 COGS，WIP 净零。 | `Fin/OilRouteE2ETests.cs:55` | 失败 → 通过 |
| 15 | `OilRouteE2ETests.E4_StockTakeFreeze_LossApproval_ToGl_Unfreeze` | `Fin/OilRouteE2ETests.cs:345` | 夹具缺期间 | 盘亏库存调整完成，桥接凭证被期间门拒绝，待处理损失借方实测 0。差量 5 × 5＝25，应借待处理损失、贷库存。 | `Fin/OilRouteE2ETests.cs:55` | 失败 → 通过 |
| 16 | `StockTakeAdjustGlTests.ApproveGain_Generates_AdjustGain_DebitInventory_CreditNonOpIncome` | `Fin/StockTakeAdjustGlTests.cs:121` | 夹具缺期间 | 盘盈实物已调整，缺期使桥接凭证未生成，库存借方实测 0。盈余 4 × 8＝32，借库存、贷营业外收入。 | `Fin/StockTakeAdjustGlTests.cs:39` | 失败 → 通过 |
| 17 | `StockTakeAdjustGlTests.ApproveLoss_Generates_AdjustLoss_DebitPendingLoss_CreditInventory` | `Fin/StockTakeAdjustGlTests.cs:91` | 夹具缺期间 | 盘亏实物已调整，缺期使桥接凭证未生成，损失借方实测 0。亏损 5 × 5＝25，借待处理损失、贷库存。 | `Fin/StockTakeAdjustGlTests.cs:39` | 失败 → 通过 |
| 18 | `StockTakeAdjustGlTests.Approve_PropagatesUnitPrice_FromStockSnapshot_ToAdjTxn_AndVoucher` | `Fin/StockTakeAdjustGlTests.cs:147` | 夹具缺期间 | 盘点明细和调整事务已传单价 7，缺期使凭证未生成，损失借方实测 0。差量 3 × 7＝21。 | `Fin/StockTakeAdjustGlTests.cs:39` | 失败 → 通过 |
| 19 | `StockTakeAdjustGlTests.Scrap_ViaApplyAsync_Generates_InventoryScrapped_DebitNonOpExpense_CreditInventory` | `Fin/StockTakeAdjustGlTests.cs:194` | 夹具缺期间 | 报废移动已记，缺期使桥接凭证未生成，营业外支出借方实测 0。报废 2 × 50＝100，借营业外支出、贷库存。 | `Fin/StockTakeAdjustGlTests.cs:39` | 失败 → 通过 |
| 20 | `WorkOrderCompleteCostFlowTests.Complete_ThroughRealProductionResultService_BackflushThenCollectThenSettle` | `Fin/WorkOrderCompleteCostFlowTests.cs:179` | 夹具缺期间 | 反冲 20、归集 100 已完成，结转当天缺期，成本单停在 `Collected`。原 20 × 5＝100 的 WIP／FG 凭证和 WIP 净零应成立。 | `Fin/WorkOrderCompleteCostFlowTests.cs:45` | 失败 → 通过 |
| 21 | `WorkOrderCompleteCostFlowTests.Hook_CollectThenSettle_PostsWipAndFgVouchers_ByRole_MarksSettled` | `Fin/WorkOrderCompleteCostFlowTests.cs:76` | 夹具缺期间 | 首次结转返回 `CALENDAR_GAP`。实际 110 × 5＝550，标准 100 × 5＝500，COGS 借差异 50，WIP 净零。 | `Fin/WorkOrderCompleteCostFlowTests.cs:45` | 失败 → 通过 |
| 22 | `WorkOrderCompleteCostFlowTests.Hook_RepeatTrigger_NoDuplicateVouchers` | `Fin/WorkOrderCompleteCostFlowTests.cs:134` | 夹具缺期间 | 首次结转返回 `CALENDAR_GAP`，无法进入已结转重放路径。实际 550 对标准 500，三张成本凭证和一张成本单的原断言保留。 | `Fin/WorkOrderCompleteCostFlowTests.cs:45` | 失败 → 通过 |
| 23 | `WorkOrderCompleteCostFlowTests.Hook_ZeroTotalActual_SkipsSettle_SheetStaysCollected` | `Fin/WorkOrderCompleteCostFlowTests.cs:271` | 夹具缺期间 | 初次零成本仍跳过。补录反冲后重放时缺期，无法结转。补录 10 × 5＝50，原断言要求恢复到 `Settled`。 | `Fin/WorkOrderCompleteCostFlowTests.cs:45` | 失败 → 通过 |
| 24 | `PurchaseToApIntegrationTests.FullChain_Idempotent_SameSupplierInvoice_NotDoubleBilled` | `Pur/PurchaseToApIntegrationTests.cs:144` | 夹具缺期间 | 首单 AP 在发票日缺期，匹配结果为 `Suspended`，第二次未命中只针对 `Passed`／`Released` 的 `E-PUR-043` 守卫。补期后首单成功，重复受拒，AP 仍一张。 | `Pur/PurchaseToApIntegrationTests.cs:32` | 失败 → 通过 |
| 25 | `PurchaseToApIntegrationTests.FullChain_Po_To_Receipt_To_Match_BuildsRealPostedApInvoice_WithPoId` | `Pur/PurchaseToApIntegrationTests.cs:84` | 夹具缺期间 | 发票日缺期导致财务建票失败，采购匹配挂起。价款 10 × 100＝1,000，进项税 100，AP 总额 1,100，原凭证借贷相等。 | `Pur/PurchaseToApIntegrationTests.cs:32` | 失败 → 通过 |
| 26 | `StockMovementGlPostingTests.ApplyAsync_PurchaseInbound_Generates_InventoryReceived` | `Wms/StockMovementGlPostingTests.cs:80` | 夹具缺期间 | 库存移动仍成功，交易日缺期使凭证未生成，库存借方实测 0。10 × 30＝300，借库存、贷 GRNI。 | `Wms/StockMovementGlPostingTests.cs:38` | 失败 → 通过 |
| 27 | `StockMovementGlPostingTests.ApplyAsync_StockTakeGain_Generates_AdjustGain` | `Wms/StockMovementGlPostingTests.cs:135` | 夹具缺期间 | 盘盈移动仍成功，交易日缺期使凭证未生成，库存借方实测 0。4 × 25＝100，借库存、贷营业外收入。 | `Wms/StockMovementGlPostingTests.cs:38` | 失败 → 通过 |


## 反向探针和金额守恒

| 项 | 探针 | 结果 |
| --- | --- | --- |
| 缺期 | `WP1168_ordinary_post_rejects_unavailable_period` 中的无期间模拟 | PostgreSQL 返回 `CALENDAR_GAP`、零凭证、零新增期间 |
| 未向普通写开放 | 同探针中的 `Closing` | PostgreSQL 返回 `E-FIN-112`、零凭证、状态保持 |
| 已月结 | 同探针中的 `Closed` | PostgreSQL 返回 `E-FIN-112`、零凭证、状态保持 |
| 年度锁定 | 同探针中的 `YearClosed` | PostgreSQL 返回 `E-FIN-404`、零凭证、状态保持 |
| 撤掉补铺期间 | `Settle_CreditsActualLaborOverhead_FgAtStandard_VarianceToCogs` | 同一旧用例在未补期的基线返回 `CALENDAR_GAP`，补齐后原金额及 WIP 净零断言通过 |
| 借贷与成本净额 | `WP1108_receivable_and_payable_writes_use_the_approved_period_without_inserting`、`EndToEnd_SettleThenShip_*`、`FullChain_Po_To_Receipt_To_Match_BuildsRealPostedApInvoice_WithPoId` | PostgreSQL 应收应付凭证借贷平衡。成本出货的原 FG 借贷净零、COGS 等于实际 550、适用的 WIP 净零，以及采购 AP 的借贷恒等均通过定向候选 |


## PostgreSQL 补跑与基线对照

执行原件目录为 `D:/CP6-test-artifacts/WP11-68/exec-20261211T014247Z`。TRX 在 `trx/`，每组的预检、过滤范围、退出码和摘要附在同目录的相应脚本及 `logs/`。两次编译均退出 0，基线与候选各有 315 条既有编译警告。脚本显式指定 `DOTNET_ROOT`，用单 MSBuild 节点并禁用编译服务。PostgreSQL 18.6 使用本卡 55471，HTTP 宿主使用 55474–55479。

| 运行 | 总数 | 通过 | 失败 | 跳过 | 退出码 | TRX 与 SHA-256 |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 指定基线，原过滤器，未启 PostgreSQL | 380 | 304 | 27 | 49 | 1 | `baseline.trx` · `f64e91e67fe88ec657eead7da62077075fb6e4bfebbcd51994cb2fb4eea59e9c` |
| 指定基线，原过滤器加 WP11-08 期间门，启 PostgreSQL | 413 | 384 | 27 | 2 | 1 | `baseline-pg.trx` · `5a45290488d18003a60900265174c670750a7d0988f8fd082e189b73437a5f46` |
| 候选八组定向 | 33 | 33 | 0 | 0 | 0 | `targeted.trx` · `16720eeee4b917bb64f6b52ec6d5d58f14fdca2f45a55387380720f74778fae7` |
| 候选 PostgreSQL 期间拒绝探针 | 4 | 4 | 0 | 0 | 0 | `period-rejection.trx` · `4668b97bad6b3278b007b903d3c966e6cf8ce976f471b2347132f7151bf9868b` |
| 候选最终受影响集，启 PostgreSQL | 645 | 643 | 0 | 2 | 0 | `final.trx` · `8ba9615473527553e0ffcdf6e9330fcc4a21ce52262f68a30e6dfb0ceef8bfe1` |

最终预检命中 645 条，均与筛选范围相符。原过滤器 380 条、WP11-08 期间门及 R6 组 33 条、本卡拒绝探针 4 条、额外财务 PGT017 组 228 条。财务 PGT017 按实际类 `OrderPriceCorrectionPostgreSqlTests` 和方法筛选，方法名单在 `logs/fin-pgt-approved.json`。候选、主线与原本机 TRX 的逐条对照见 `logs/baseline-comparison.json` 和 `logs/final-check.json`。

原先跳过的 49 条中，47 条是 PostgreSQL 场景，基线带 PostgreSQL 和候选均全部通过。另两条在同一过滤范围内保留主线的跳过原因。CreditPolicy PostgreSQL 组包含的 `WP1105_actual_credit_http_reads_closed_policy_wire_and_hides_original_use_after_permission_change` 在带库基线与候选均通过，无须纳入修复。额外的 228 条财务 PGT017 用例全部通过。PG 补跑没有产生应纳入修复的问题。

| 未覆盖场景 | 原因及范围 |
| --- | --- |
| `BudgetLineVersionConcurrencySqlServerTests.Stale_version_token_rejects_second_writer_on_a_different_line` | SQL Server 专用，按 PostgreSQL 验收范围保留主线跳过 |
| `BudgetSqliteTests.BudgetLine_UniqueIndex_SqliteStructural_Skipped` | 主线固定跳过的 SQLite 结构占位 |
| `PGT017_budget_native_start_defers_the_connector_and_rolls_back_the_linked_graph` | 写死端口 0，席位并行，预检阶段排除，计数在最终 645 条之外 |
| 全库全量、真实库、部署与远端采用 | 卡级定向本地验证范围 |

## 原卡验收与剩余出口

| 卡定义条目 | 验收结论 |
| --- | --- |
| 范围 1，指定主线复现 | 原过滤器 380 条中的同一份 27 条红态，较总控本机清单差集为空 |
| 范围 2，逐条归因与修复 | 27 条均为夹具缺期间。沿用批准期间夹具，未发现产品误挡 |
| 范围 3，金额与 PostgreSQL | 凭证缺失引起的金额及状态差异已逐条说明。47 条原 PostgreSQL 跳过项补跑通过 |
| 正向 1，27 条全部通过 | 定向和最终均为 27／27。原断言和期望值保留，修复位置见表 |
| 正向 2，WP11-08 正反向与财务 PostgreSQL 验证 | 33 条期间门和 R6、4 条反向探针、47 条原 PostgreSQL 跳过项和 228 条额外财务 PGT017 用例全部通过，所选范围新增失败为 0 |
| 反向 1，期间拒绝语义 | 缺期、Closing、Closed、YearClosed 的原拒绝码及零凭证已在隔离 PostgreSQL 实测。产品期间门无差异 |
| 反向 2，业务守恒和范围 | 原断言删除或修改 0 处。交付仅含测试和报告。业务预期、其他 Owner 表结构、触发器与迁移无差异 |

本卡是 `WP11-08 → WP11-68` 的补充回归卡，卡定义中没有 WP11-68 直接后继。补齐测试期间并验证 C14、C25 和 C28 的既有边界。生产日历及开账原件、真实会计日期、跨 Owner 完整义务及批准、正式锁期和年度调整、采用与回退演练仍按 [WP11-08 原 AC 剩余出口](../WP11-08/DELIVERY.md#原-ac-剩余出口与依赖边) 及其既有依赖边办理。真实环境及 FIN-CLOSE-01 完整目标验收未运行。

## 同一 PR 与总控复核

- 同一 PR：[Draft PR #1412](https://github.com/GTX537/CP6/pull/1412)。本报告原有正文记录产品候选 `9c9295e2812712edf9fac2ec5438548ff70c3995` 的执行范围；本台账登记随同一 PR 交付，远端采用待合并后核实。
- 总控独立复核结论为 **PASS_WITH_NITS**，候选 60／60 通过、0 失败、0 跳过；回执原件为 `D:/CP6-test-artifacts/WP11-68/coord-verify-20261211T024742Z/RECEIPT.md`。NIT 1：六个使用本地当天铺期的旧类存在月末跨午夜取期风险；NIT 2：`Pgt017FiscalPeriodPostgreSqlTests.cs` 未列入本卡互斥清单，复核时无在途占用冲突。总控已接受两项 NIT，不返工。
- 独立复核 TRX SHA-256：父提交 `trx/baseline.trx` 为 `7f5a59b5b7fb8d8be0d9e7b9d37cb614daebed350b97fc36bc927a8577cdbe8f`（4 条预期失败）；候选 `trx/candidate.trx` 为 `68ab8cfb550fe0d685c2dbbc3b89dd9ff19981b333485a2431500a1fda56ba1f`（60／60 通过）。
- WP07-16、WP09-03 记为主线同指纹的 `StockMovementGlPostingTests` 两条，`ApplyAsync_PurchaseInbound_Generates_InventoryReceived` 和 `ApplyAsync_StockTakeGain_Generates_AdjustGain`，已由本卡补齐夹具期间修复；逐条依据见上表第 26、27 条。
