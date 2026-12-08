# WP10-04 库存 Claim、限制并集、纠正与安全释放

Main 线 DEV-1，执行者 CP6-EXEC，任务分支 `codex/wp10-04`。基线 `5d39099c789bae138017b77bfa39677412c464ba`（#1394），总控派工卡日期 2026-12-07。

## 范围和不变量

| 原卡范围 | 库存 Owner 的行为 |
| --- | --- |
| Claim、背书、分配、拣货、消费、释放、重绑 | 每一份额只有一个有效占用状态。`Granted = Unbacked + OpenBacked + ConsumedNet + ReleasedNet`。只释放准确的未耗份额，只消耗来源授权的本 Claim。旧、新绑定整组交换。 |
| 质量、召回、盘点、技术、地点限制 | 在同一库存根和同一已提交快照中按半开区间求并集。P100、R30、Q25 交 10 得 55。覆盖未知、重复或源和目录不一致时返回 UNKNOWN，保留缺口。 |
| 更正、对账、Hold、来源应用 | 沿用来源准入、锁序、最终授权、不可变原件、原键和外层 UoW。先过当前普通读取门，再披露冲突或历史结果。结果未明时保留原意图，时间推移不能释放份额。 |

直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP10-03 与拆分余卡 WP02-13b 均已核对为 DONE。两个开发席位分别占用库存数量与库位主数据资源。测试使用本卡隔离 PostgreSQL 和分配端口。真实库迁移、切换和正式启用由 WP14 负责。

## 改动面

- 库存内核沿用 WP10-03 的执行流水、事务级锁登记、库存及原件读取门。已提交事实的切点由 PostgreSQL 快照和原执行流水的顶层事务 ID 决定。旧执行从前滚迁移的提交水位起可读。库存服务按真实范围和原生流水校验 Claim 的各桶，并返回当前有权读取的原结果。
- 库存查询的生产可用量使用独立 GET 和同一普通 Stock Owner 读取门。缺任一专业 Owner 的同切点完整证明时返回 `UNKNOWN`。原查询仍使用原 DTO、原分页和原端点。前端按池标识、身份和请求匹配明细，适用五个本地化语言。
- 共用文件中，`StockController.cs` 单独挂载查询，`OwnerPermissionRoutes.cs` 登记准确 GET 模板，`StockReadTenancyConfiguration.cs` 为该查询注入可选专业范围提供者，Core 审查目录追加本卡迁移。旧查询接口、表实体、平台主注册和既有权限断言沿用主线。租户路由库存读库具备完整原件前仍返回 `UNKNOWN`。各旧写者的精确适用范围见 [写者台账](WRITERS.md)。

正反验收和修订条目见 [原 AC 映射](AC.md)。各专业 Owner 的接入边及真实剩余出口见 [19 张直接下游](ADOPTION.md)。冻结来源见 [任务定义全部引用](SOURCES.md)，自查结果及探针见 [A–H 自查表](SELFCHECK.md)。

## 隔离定向验证

| 验收 | 已执行结果 |
| --- | --- |
| Claim 守恒与独立消耗 | 原生收货 100，两个 Claim 分别预留 30 和 10。用第一个 Claim 消费第二笔的份额被拒。正确领耗 20 后实物 80、实存占用 20，另一笔仍完整。 |
| 更正与原件 | 原错误领耗具有准确审批、恢复和源闭合证据时，实物回到 100、实存占用回到 40。已拣耗的 20 恢复为预留，旧切点仍显示已耗 20。缺独立恢复依据、使用新键或重复补偿均被拒，撤销当前披露后原纠正回查为 404。 |
| 专业范围并集 | 实际 PostgreSQL 库存根与隔离模拟的专业证明给出 P100／R30／Q25，交 10 得可用 55。叠加完全重合的 Hold 仍为 55。缺范围或目录先后不一致时可用量返回 UNKNOWN 和 null。 |
| Claim 与 Hold 安全释放 | 已授权且执行闭合的准确动作可释放。有未明执行时保留原份额，换键被拒。重绑目标不足保留原绑定，经过校验的重叠范围可原子重绑。 |
| 当前读权和历史 | 核对不存在、无对应版本、原键缺失和撤权的响应字节。库存快照排除本事务自写，并以双连接证明较早切点排除晚到提交。 |
| 重试及来源继续 | 复用生产过账入口的 40001、40P01 与丢失提交确认用例。来源先到的第 3 条因缺前驱拒绝，补齐两条已应用原件后用同一 InboxLocator 恢复。 |

专业质量、恢复审批、来源闭合和补链原件由带明确标记的测试夹具提供。库存过账、库存写入、Claim、执行流水、前滚、原结果读门和精确范围计算运行在本地隔离的正式实现上。

红态 `red-claim-retry.trx` 显示主线在外层事务提交前把 Claim 修订从 0 算到了 1。更正后在 `green-core.trx` 复验通过。红态 `red-continuation.trx` 显示主线未拦截缺前驱的来源应用，修复后在 `claim-restore-retry.trx` 复验通过。该定向复验四项通过，涵盖恢复、释放、前滚和来源续办。

补齐 STK-TC-082 正例后，改稿前启动的库存批次已停止。其部分原件 `candidate-stock.trx` 供诊断，最终计数来自 `final-*` 批次与明确标注的隔离复验。

## 主线对照

对照对象为同一基线的隔离构建。以下已有测试在主线快照中复现，证据为 `baseline-stock-gl.trx`，同组实际结果为 4 通过、6 失败。

| 用例 | 主线期望值／实际值 |
| --- | --- |
| StockMovementGlPostingTests.ApplyAsync_StockTakeGain_Generates_AdjustGain | 100／0 |
| StockMovementGlPostingTests.ApplyAsync_PurchaseInbound_Generates_InventoryReceived | 300／0 |
| StockTakeAdjustGlTests.ApproveGain_Generates_AdjustGain_DebitInventory_CreditNonOpIncome | 32／0 |
| StockTakeAdjustGlTests.ApproveLoss_Generates_AdjustLoss_DebitPendingLoss_CreditInventory | 25／0 |
| StockTakeAdjustGlTests.Scrap_ViaApplyAsync_Generates_InventoryScrapped_DebitNonOpExpense_CreditInventory | 100／0 |
| StockTakeAdjustGlTests.Approve_PropagatesUnitPrice_FromStockSnapshot_ToAdjTxn_AndVoucher | 21／0 |

最终库存批次中，`Stock_read_tenancy_uses_ordinary_logins_and_the_current_stock_owner_scope` 先提交共用数据库的读库权限安装。随后两项测试在夹具前置阶段失败。相同三项在主线共用夹具中依序执行，复现同样的两条错误。安装修改源数据库的 ACL，备份恢复夹具随后比较新库元数据时报错。安装留下的两个 schema 和策略也不满足下一次安装的前置条件。见 [读库测试](../../../../CP6.Tests/Erp/StockReadTenancyPostgreSqlTests.cs#L198)和 [原安装门](../../../../CP6.Core/Persistence/Tenancy/StockReadStorageV1.cs#L55)。

| 用例 | 主线共用夹具 | 最终代码独立结果 |
| --- | --- | --- |
| Stock_outbox_restore_candidate_cannot_redispatch_the_sources_original | `PRIVACY_RESTORE_DATABASE_METADATA_MISMATCH`，`baseline-stock-shared.trx` | 通过，`isolated-outbox-restore.trx`。主线独立也通过，见 `baseline-outbox-compare.trx`。 |
| StockProfile_unregistered_native_trigger_and_withdrawn_stock_read_leave_no_new_effect | `ConfigurationRejected`，`baseline-stock-shared.trx` | 通过，`isolated-stock-profile.trx`。 |

## 端口排除

| 用例或组 | 结果 |
| --- | --- |
| Stock_V1_adjustment_uses_current_authority | 未跑，原因：席位并行。夹具依赖动态 PostgreSQL 丢包代理。 |
| W620_lost_producer_and_FIN_commit、W636_lost_stock_and_finance_commit | 未跑，原因：席位并行。使用指定范围外或动态的代理端口。 |
| IdentityDirectoryHttpPostgresTests、IdentityDirectoryConfiguredHttpPostgresTests、IdentityDirectoryConfiguredHttpMatrixTests | 未跑，原因：席位并行。宿主请求动态 HTTP 端口。 |

## 最终验证

| 组 | 总数 | 通过 | 失败 | 跳过 |
| --- | ---: | ---: | ---: | ---: |
| 库存与 WMS 收发、盘点、来源、更正等受影响组 | 350 | 342 | 8 | 0 |
| 权限反射、种子、迁移归属与目录配置 | 175 | 175 | 0 | 0 |
| 库存租户原件、读库、移动、Outbox、写入栅栏 | 5 | 5 | 0 | 0 |
| Core 审查目录 | 5 | 5 | 0 | 0 |
| 非动态身份目录授权、业务函数、安装、恢复、读取与 CRM 持久层 | 35 | 35 | 0 | 0 |
| 后端合计 | 570 | 562 | 8 | 0 |
| 库存查询、质检、命令与 API 前端 | 26 | 26 | 0 | 0 |

后端的 8 条失败均在主线复现。两条共用夹具失败各自在最终代码的独立复验中通过。库存读库和身份目录安装首次因缺本地验证 CLI 退出，补建该工具并分别指定 DLL 和 apphost 后，两个原用例各通过 1 项，计入上表。改稿前 WebSocket 超时用例在最终批次通过，按规定另单独复验 1 项通过。

StockQueryView 等 4 份定向 spec 全通过。`vue-tsc --build --force` 和生产构建退出码均为 0。Core 目录生成器在最新迁移上通过，生成的审查目录只追加本卡迁移编号。依赖基线文件 SHA-256 一致，见 `catalog-final-hashes.txt`。

原始 TRX、每组 SHA-256、端口、筛选器、执行时间和退出状态位于 `D:/CP6-test-artifacts/WP10-04/exec-20261207T112902Z`。按最终有效结果汇总在 `final-validation.json`，含原始及重跑原件的哈希索引在 `trx-summary.json`。A–H 对抗用例在 `final-stock.trx` 通过，自查表列出定向红绿原件。

## 交付边界

变更 35 个文件，清单在同批证据目录的 `changed-files.txt`。独立复核及远端采用由总控接续。本卡运行隔离 PostgreSQL，不涉及真实库迁移、PrimaryWriter 启用、发布或部署。生产可用量等候五类专业 Owner 的同切点覆盖后给出精确值，真实来源和业务端到端验收按采用边接续。

## R1 可用量投影与已提交切点对齐

远端 `main` 在返工开工和复验前均为 `5d39099c789bae138017b77bfa39677412c464ba`。任务分支已经包含该提交，合并检查返回 `Already up to date`。

可用量先通过普通库存读门，在一条 PostgreSQL 语句中读取账面实物量、已占量和 `StockCommittedCutV1` 的快照。按原过账执行的顶层事务 ID 识别本事务写入，使用库存流水和登记的占用差额还原已提交账面量。库存根发现、根位置、Claim 和限制证明使用该快照。相同切点上的账面量与根或 Claim 仍不符时，返回 `STOCK_POOL_COVERAGE_UNKNOWN`。

| 场景 | 提交前 | 同一事务暂存后 | 外层提交后 |
| --- | --- | --- | --- |
| 五类限制覆盖，已占 30，释放 10 | 可用 43 | 可用 43，已占 30 | 可用 53，已占 20 |
| 释放 10 后分配另一 Claim 的既有份额 | 可用 33 | 两次可用均为 33，复用暂存释放份额被拒 | 可用 43，两笔 Claim 分别守恒 |
| 原生耗用 20，实物与已占同步减少 | 实物 100，已占 40，可用 55 | 实物 100，已占 40，可用 55 | 实物 80，已占 20，可用 55 |

三个用例在旧实现上均复现事务内 `UNKNOWN / STOCK_POOL_COVERAGE_UNKNOWN`。红态 `red/tests.trx` 的 SHA-256 为 `3e61856cadff97129fa2095fcb5c980b6ca8d9a534be5671978610a8666061a9`。正式断言见 [库存释放和分配](../../../../CP6.Tests/Erp/StockAvailabilityCommittedPoolPostgreSqlTests.cs#L37)及 [原生耗用](../../../../CP6.Tests/Erp/StockClaimIssuePostgreSqlTests.cs#L164)。真实缺根用例使用有账面实物的隔离旧库存和完整的模拟限制证明，检查结果仍为 `UNKNOWN`，可用量为空。

R1 对应 STK-TC-063–075 的提交切点及 STK-TC-019、020、022、024–029 的消费、释放和份额守恒。后继的真实专业原件、整场景复验与环境采用见 [原 AC](AC.md)及 [直接采用边](ADOPTION.md)。

三项红态探针在候选库存批次全部转绿。库存批次原件为 33 通过、3 失败、0 跳过。两个库存总账失败与主线对照同指纹。第三项在查询前发现夹具库存已经发空。修正夹具，使旧库存保留 200 个账面实物后，单独复验缺根用例通过。按用例计，库存有效结果为 34 通过、2 项既有失败。租户库存移动 1/1，权限反射和种子 167/167。迁移、Core 审查目录及前端沿用同基线的独立复核证据。

运行日志、TRX 与 SHA-256、自查表和端口证据保存在 `D:/CP6-test-artifacts/WP10-04/rework-r1-20261208T012253Z/`。实际 PostgreSQL 监听为 `127.0.0.1:55440`，复验结束后清理本轮编译输出和隔离数据库。工作区及 DEV-1 保留供总控复核。

## R2 主线合并与审查目录

产品候选 `3f468e0d4497b9da436506cef29dad5ca78a84cb`，树 `dc0d2358bcce57bd4f5fd800e42197c3dfaa70d6`，并入已核实的 `main@5ad320e9f8ae1c32286ec856762ce65f7b2ea2a2`。Core 审查目录是唯一冲突，按 PostgreSQL 生成器以完整迁移历史重生成。WP10-49 的两条正式 Target POST 与本卡可用量 GET 均保留。

相对新主线，迁移历史 332→333，新增 `20261207120000_StockCommittedExecutionsV1`。目录函数 744→744、触发器 2417→2417。新增目录对象和定义与本卡原增量相等。身份依赖基线逐字节相等，SHA-256 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。

| 验证组 | 总数 | 通过 | 失败 | 跳过 | TRX SHA-256 |
| --- | ---: | ---: | ---: | ---: | --- |
| Core 目录生成器 | 1 | 1 | 0 | 0 | `be046f62d3773bc8eca03c49e5909f47bb3870f32a3de6f6819aa1b69e41d5c8` |
| Core 审查目录守卫 | 5 | 5 | 0 | 0 | `3dc8829b2d75f4d8ae51aed1a7e21586b4cedb966e25e8275d9632f46f4ea332` |
| StockAvailability／StockClaim | 10 | 10 | 0 | 0 | `b87c8ad078d626c332f1d3219df7ca67ca788ddddc273efc96a50648d9cc2d39` |
| SpaceTargetDefinition | 11 | 11 | 0 | 0 | `17dc2ea0de91761de28d9c35f7384b87a44928bdce3f0ca0296f555d73dc9da7` |
| PostgreSQL 前滚与迁移归属 | 11 | 11 | 0 | 0 | `3493c158472dea4c96867a52672a0c821364f976d6f0d7dada96d430a19cd184` |
| 权限反射和种子 | 167 | 167 | 0 | 0 | `025b41c81e0f8ae0dbc0b51b515ec2583d64ae10ac7244f6a7a5709b128ad7a0` |

生成器另计 1/1。重编译后的定向结果为 204 项，204 通过、0 失败、0 跳过。迁移断言通过，测试进程正常退出，隔离库已停止。用例清单、端口实测、TRX 与目录等价性原件位于 `D:/CP6-test-artifacts/WP10-04/merge-r2-20261208T020913Z/results/`。未执行全量或前端复跑，相关历史原件按各轮注明的范围复用。

## 独立复核与总控裁定

| 轮次 | 原始结论与依据 |
| --- | --- |
| 首轮独立复核 | **中断，无结论**。原因为 OpenAI 内容审核。原件 `D:/CP6-test-artifacts/WP10-04/coord-verify-20261207T135153Z/INTERRUPTED.md`。 |
| 重跑独立复核（Sol xhigh） | **FAIL**。库存主批 361 项，353 通过，8 项与当时主线同指纹。迁移 10/10，前端 3/3。唯一阻塞为同事务暂存释放后可用量 43→UNKNOWN（Pool 与已提交切点不一致，H1）。原件 `D:/CP6-test-artifacts/WP10-04/coord-verify-20261208T002659Z/RECEIPT.md`。 |
| R1 增量总控直接复核 | **PASS**。CapturePool 在同一语句读账面值与快照，只冲回本事务登记写入。既有用例只增加断言。原件 `D:/CP6-test-artifacts/WP10-04/WP10-04-REWORK-R1-CARD-20261208.md`。 |
| R2 合并和目录重生成 | **执行侧 PASS，总控待核**。合并已核实主线 5ad320e9f8ae1c32286ec856762ce65f7b2ea2a2，解决唯一的 Core 审查目录冲突。相对新 main 增加 1 条本卡迁移、0 个函数、0 个触发器。目录增量与原卡一致，身份依赖基线逐字节一致。隔离生成 1/1，重编译后定向 204 项，204 通过、0 失败、0 跳过。迁移断言通过，测试进程正常退出，隔离库已停止。原件 `D:/CP6-test-artifacts/WP10-04/merge-r2-20261208T020913Z/results/targeted-summary.json`。 |

## 有效时间

首轮 2026-12-07 11:25:39Z 至 13:50:21Z，共 8,682 秒。R1 为 2026-12-08 01:22:27Z 至 01:52:48Z，共 1,821 秒。R2 从 2026-12-08T02:07:54+00:00 已计至 2026-12-08T02:28:32+00:00，约 1,237 秒。合计约 11,740 秒，估计，以原件为准。L 卡台账预算 28,800 秒，强制拆卡点 43,200 秒，本卡计缓冲 0 秒。各轮按派工目录的 `launch.ps1` 至 `run.done` 核算，复核时长另列。

## 卡级登记生效

[PR #1396](https://github.com/GTX537/CP6/pull/1396) 当前为 Draft。本提交登记 WP10-04 的卡级 DONE 候选。受保护 main 合并且总控核对远端包含产品候选和本次台账提交后，卡级登记生效。目标仍由全部责任卡、原 AC、必需修订和真实环境采用共同验收。见 [原 AC](AC.md) 与 [直接采用边](ADOPTION.md)。
