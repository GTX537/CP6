# WP11-02 税码与成本中心专业版本发布

本报告随 PR #1355 登记 WP11-02 卡级 `DONE`。候选 `29990d8cc93b95cfaa1c911c650c60dc81f42676` 的受验产品提交为 `3e55d3a2ae29e23cc82517c6bad202961b2dc1f9`，产品树为 `307d75560efbea11ae6db8a4a13774e54c5e20bd`。两提交间的文件差异仅为本报告。[PR #1355](https://github.com/GTX537/CP6/pull/1355)

## 总控独立复核

| 轮次 | 原回执 | 复核要点 |
|---|---|---|
| [首轮](<D:/CP6-test-artifacts/WP11-02/coord-verify-20261130T005700Z/COORD-VERIFY.md>) | `FAIL` | 科目页刷新恢复已闭合。指出来源表锁权限、专业页第二笔覆盖原键、部分原场景接续及旧建税码事务入口四处缺口。 |
| [R2](<D:/CP6-test-artifacts/WP11-02/coord-verify-r2-20261130T022020Z/COORD-VERIFY.md>) | `FAIL` | 两个首轮失败场景各 1/1。另补跑九个既有组 350/350，其中 17 例与 Fin 定向 35/35 重叠，真实浏览器 1/1。最小来源函数授权、账套列表 503 后查原键及范围外费率资格行为仍待修正。 |
| [R3](<D:/CP6-test-artifacts/WP11-02/coord-verify-r3-20261130T044910Z/COORD-VERIFY.md>) | `FAIL` | 最小来源函数授权、范围外入口及专业页恢复三项闭合。独立 .NET 3/4、页面 2/2，零跳过。唯一失败为旧建税码业务 400 前先写标记的自构探针。 |

| R3 独立原件 | 通过 / 执行 | SHA-256 |
|---|---:|---|
| [最小权限前滚、三类来源查询和发布 TRX](<D:/CP6-test-artifacts/WP11-02/coord-verify-r3-20261130T044910Z/r3-forward/results.trx>) | 1/1 | `a8215aea7912ad5ec305c348a58219b2cf97c7c4ac0fc799ce12fbe68601b7cf` |
| [范围外费率资格提交中止 TRX](<D:/CP6-test-artifacts/WP11-02/coord-verify-r3-20261130T044910Z/r3-rate/results.trx>) | 1/1 | `ebd7b226feb8e4fd7534147a18e4a10c8c3d72bc50e0be318537dd4041103ba6` |
| [旧建税码最终身份复核 TRX](<D:/CP6-test-artifacts/WP11-02/coord-verify-r3-20261130T044910Z/r3-expiry/results.trx>) | 1/1 | `5ae78aa15876fc5acfed30046810d0f1e6b34b424d10727aae90add4896ae779` |
| [旧建税码 400 前置写入自构 TRX](<D:/CP6-test-artifacts/WP11-02/coord-verify-r3-20261130T044910Z/r3-partial/results.trx>) | 0/1 | `dac832f71e3549f6b4254482e326b5b66e634cf77dc780a209b8151e026d1e22` |
| [账套列表 503 与多账套原键恢复 Vitest](<D:/CP6-test-artifacts/WP11-02/coord-verify-r3-20261130T044910Z/r3-pages/vitest.json>) | 2/2 | `70444a472490f5df40039ced07d1f8d8778636e695496ad2f7cc8a87da584e88` |

总控最终裁定 `PASS_WITH_NITS`。旧建税码在候选和主线均沿用 `RollbackOnFailure=false`，两项常规拒绝均在写入前发生。独立探针在 400 前人为写入一行，留存的是测试标记，新增税码零条。身份到期返回 `401 REAUTH_REQUIRED`，新增税码零条。总控将探针结果定为 `PRE_EXISTING`。若后续在业务拒绝前加入写操作，已有写入可能随 400 提交。该项随专业发布原件验收补卡建议登记。[总控裁定](<D:/CP6-test-artifacts/WP11-02/coord-verify-r3-20261130T044910Z/COMMANDER-RULING.md>)

执行侧按受验源码树拼接。仅首轮在 `186982d0` 执行全量，后端 465/470。Vitest 3707/3710，另有一套件收集失败，前端失败均有基线同败对照。`a105cbc9` 按修正影响复验 321/324，余两项基线同败，科目刷新恢复在 R1 定向闭合。R2 首次 Fin 30/31，登录超时原例与资格改动相关四例在树 `1bf33995` 复跑 5/5。总控代提交 `5b91dc3a`，其树与该验证树仅差本报告。R3 复验 .NET 去重 305/305（含真实浏览器 1/1）、专业页 10/10、vue-tsc 与 Vite 退出 0。各轮源码、覆盖关系和原件见下文。

## 有效时间与预算

| 执行轮次 | 本轮秒数 | 累计秒数 |
|---|---:|---:|
| [首轮最终交接](<D:/CP6-test-artifacts/WP11-02/exec-20261129T211228Z/handoff.json>)，原件 11,527.15，按 R1 承前整数计 | 11,527 | 11,527 |
| [R1 返工](<D:/CP6-test-artifacts/WP11-02/exec-20261130T002525Z-r1/handoff.json>) | 1,633 | 13,160 |
| [R2 返工](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/handoff-r2.json>) | 3,158 | 16,318 |
| [R3 返工](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/handoff-r3.json>) | 3,146 | 19,464 |

累计 19,464 秒（5 小时 24 分 24 秒），涵盖来源表锁与函数授权、专业页原键恢复和范围外写入口行为的三轮返工。M 预算 14,400 秒，按总控授权将超出的 5,064 秒计入缓冲。距 21,600 秒强制拆分线 2,136 秒，新增拆分 0。计划累计有效时间 588,132.051 秒，缓冲累计 105,138.256 秒，登记关闭卡 91 张。[超预算派工授权](<D:/CP6-test-artifacts/WP11-02/WP11-02-LEDGER-CARD-20261130.md>)

## 卡级台账生效

登记前 fetch 核实 `origin/main@9dab9909ffb71f7036b3092853b65eff2229bfc9` 已由 `4015bc93260eee147085810e78b8f9ead0618705` 纳入候选。五项直接前置及递归、拆分余卡共 19 项全部 `DONE`。新增前滚迁移 `20261129211500_FinanceMasterProfessionalVersions` 已在隔离 PostgreSQL 验证旧原件、非属主最小授权与三类来源发布。

卡级 `DONE` 在 #1355 经保护分支流程合入 `main` 且核实远端同时包含产品候选和本次台账提交后生效，实际合并提交以 PR 回执为准。本地候选分支 `codex/wp11-02` 保留于 Main 线 DEV-2，Owner `CP6-EXEC`，租约为 `active`。

### FIN-MASTER-01 接续

目标保持开放。156 项原 AC 已通过 70 项，其中 26 项为本卡模拟业务实测。239 项附录 C 已通过 69 项。单列必需修订运行场景为 0。86 项原 AC 和 170 项附录 C 保持 `NOT_RUN`，逐条承接见下文矩阵。

R2 修订了其中 90 项的归属。31 项由 WP11-03 和 WP11-04 承接，含双方联验的 AC-R1-24。59 项分属专业发布原件验收（1 项原 AC、50 项附录 C）和字段披露与安全定位（3 项原 AC、5 项附录 C）两项建议。台账分别暂挂在 WP11-04 与 WP11-03，补充卡立卡后改挂。[R2 逐项归属原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/ac-r2.json>)

---

## 2026-11-30 返工 R3

DEV-2 / Main / FIN-MASTER-01。接续候选 `5b91dc3aeeab3aa1d8617f192f1f4f5eb015ffe0`，其主线基线为 `9dab9909ffb71f7036b3092853b65eff2229bfc9`。本轮产品提交 `3e55d3a2ae29e23cc82517c6bad202961b2dc1f9`，树 `307d75560efbea11ae6db8a4a13774e54c5e20bd`。含报告的最终本地提交和树单列于交接原件。[本轮源码清单](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/product.json>) · [最终提交](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/handoff-r3.json>)

**验收范围。** 沿 WP11-01 两步发布及原回执链，覆盖专业税码、开票税额冻结和成本中心来源。此前已核定 19 项直接、递归及拆分前置均为 DONE，本轮沿主线复查。86 项原 AC 和 170 个附录场景仍待验。沿用 R2 的 90 项承接结论，其中 31 项改挂已有卡，59 项分属两项补卡建议。FIN-MASTER-01 保持开放。[实现前不变量](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/invariants.md>) · [完整差异审查](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/review-r3.json>)

### 四项不变量与实测

| 事项 | 修复和组合断言 |
|---|---|
| 财务普通登录对部门、设备、工序的来源访问 | `CP6.Persistence.PostgreSql/Migrations/Core/20261129211500_FinanceMasterProfessionalVersions.cs:195` 复用旧账套 books 的逐对象 SELECT 受权角色，仅补 `payload(text,jsonb)`、`ready()` 的 EXECUTE。来源 schema 的 USAGE 和表 SELECT 由原角色提供。夹具在前滚前以 ACL 断言两项执行权均缺失，前滚后核两项函数可执行、来源写函数仍拒绝、来源表仅可读和新表的最小 ACL。DDL 由属主前滚，业务由升级前创建的非属主、非超管登录完成。`CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:54`、`CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:217`。三类选项及发布均实际返回 200；税码发布、开票与后继采用同时核验。[三类来源与发布](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-fin/wp11-02-centers.json>) · [权限日志计数](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/source-permissions.json>) |
| 账套目录暂时不可用仍能恢复原键 | `cp6.web/src/views/fin/ProfessionalMasterView.vue:157` 先按当前主体和类别读取本地未决键并锁写。`cp6.web/src/views/fin/ProfessionalMasterView.vue:167` 在列表请求暂时失败时保持该锁，复用共享退避计时器及身份代次保护。取回合法账套后按精确原键查询。组件用例 `cp6.web/src/views/fin/ProfessionalMasterView.spec.ts:241` 核对首次 503、5 秒边界、同键终态回执和全过程仅一笔写。[专业页逐例结果](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-pages/vitest.json>) |
| 范围外资格保留原事务协议 | `CP6.Core/Services/Fin/ManufacturingQualificationOwnerV1.cs:30` 对非本卡用途恢复主线单次事务。费率资格真实提交首次中止时返回 503 OPERATIONS_OUTCOME_UNKNOWN，尝试 1 次，落库 0。专业税码、中心资格继续使用明确的三次已知中止重试。用例在 `CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:546` 与 `CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:622`。[费率主线协议](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-fin/wp11-02-rate-protocol.json>) · [专业资格重试](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-fin/wp11-02-qualification-retry.json>) |
| 旧建税码产生 400 后仍复核最终主体 | `CP6.WebApi/Controllers/Fin/ApMasterController.cs:48` 沿用主线默认拒绝策略。`CP6.WebApi/Controllers/Fin/FinanceMasterWriteV1.cs:34` 仅在调用方要求拒绝即回滚时提前返回。已生效的真实登录先建税码并确认重复返回 400，同一登录再次命中重复查询时用隔离 PG 栅栏挂起，待已签发访问令牌到期后释放。最终结果为 401 REAUTH_REQUIRED，业务行仍为 1 条。用例 `CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:505`。[提交前到期证据](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-fin/wp11-02-expired-tax-rejection.json>) |

### 九个 FinanceMasterWriteV1 调用入口

下表以事务的业务发起入口为单位。专业税码和成本中心原件仍由原财务 Owner 决定。共保留六个直接入口，三个间接消费者恢复主线行为。

| 控制器与入口 | 本轮处置 | 业务依据 |
|---|---|---|
| ApMasterController.CreateTax | 保留三次已知中止重试，恢复 400 的末次主体复核 | 旧建税码直接检查专业登记及唯一性。 |
| ApInvoiceController.Create | 保留 | 直接录入 AP 税与中心；逐次从原始票头和行计算，拒绝回滚。 |
| ArInvoiceController.Create | 保留 | 直接录入 AR 税与中心；逐次从原始草稿计算，拒绝回滚。 |
| BudgetLineController.Upsert | 保留 | 预算行直接核对旧成本中心和预算版本。 |
| BudgetLineController.ImportConfirm | 保留 | 工作簿导入直接核对中心，独立尝试重新打开上传原件。 |
| AssetDepreciationController.Run | 保留 | 手工计提直接按设备与生效区间推导中心。 |
| ArInvoiceController.CreditMemo | 恢复 main | 红字按原外层事务处理已有红字与新建分支，整段方法与主线一致。 |
| AssetDisposalController.Confirm | 恢复 main | 处置仅间接触发计提，整个控制器与主线同一 blob。 |
| PeriodController.Close | 恢复 main | 结账仅间接触发计提，恢复原 WriteAsync；整个控制器与主线同一 blob。 |

### 定向结果

.NET 10.0.404 Release、隔离 PostgreSQL 18、Node 20.19.0、Chrome 和标记为 SIMULATED 的业务数据。C 盘快照含根 Directory.Build.props。共享 CurrentWriteAuthorityAttribute 与主线同一 blob，既有 IAM 公开执行入口沿用总控同源的 66/66 记录。本轮实际组数和每条实例另见执行索引。[定向执行索引](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/validation-r3.json>)

| 组 | 通过 / 执行 | 实际批次（重叠用例只执行一次） |
|---|---:|---|
| Fin 定向 | 37 / 37 | r3-fin |
| AP 发票 | 35 / 35 | r3-ap、r3-fin |
| AR 发票与红字 | 45 / 45 | r3-ar、r3-fin |
| AP 主数据 | 22 / 22 | r3-apmaster、r3-fin |
| 折旧与处置 | 59 / 59 | r3-assets、r3-fin |
| 预算行和导入 | 53 / 53 | r3-budget、r3-fin |
| 会计期间 | 28 / 28 | r3-fin、r3-period |
| MES 资源来源 | 13 / 13 | r3-mes |
| PLM 工艺 Store | 30 / 30 | r3-plm |
| 制造资格（Fin 内） | 5 / 5 | r3-fin |

| 实际批次 | 产品树 | 通过 / 执行或退出码 | 输出 | SHA-256 |
|---|---|---:|---|---|
| AP 发票 | 307d75560e | 33 / 33 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-ap/results.trx>) | `322c5dc929f0cc7bedcae9bced77deaeeb8e952addb146d5ffef414272fffef0` |
| AP 主数据 | 307d75560e | 17 / 17 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-apmaster/results.trx>) | `587bed72bf94ee34dc839c166fd0aee5992666b4459aa2080d0fade1b2845c20` |
| AR 发票与红字 | 307d75560e | 41 / 41 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-ar/results.trx>) | `b292f07cf74f51d48a4b9dcacab667ec0c03c77520c4b5d72a8e086bbacef5f4` |
| 折旧与处置 | 307d75560e | 56 / 56 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-assets/results.trx>) | `183943b5711608db298fae4772ee7454c37e6f1209b1c8bad422db0e209905d9` |
| 科目真实浏览器 | 307d75560e | 1 / 1 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-browser/results.trx>) | `0a9b70208b24e639b8cc8b08243643f2af5ed04495fd1f53dab2f850c3fa2247` |
| 预算行和导入 | 307d75560e | 51 / 51 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-budget/results.trx>) | `4c27b9290987a1748ae81771208dc3a0d8d47df960381da95bb6d1acd473979b` |
| Fin 定向 | 307d75560e | 37 / 37 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-fin/results.trx>) | `ca89e92fedd9b3acd0a50ccc8348d7f106e7bded16208b4df1abc5fd5f95153c` |
| MES 资源来源 | 307d75560e | 13 / 13 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-mes/results.trx>) | `15fac501d034719fa07fb55354bfc4b6f88e31572b758c77a7ea479ae7400fba` |
| 专业页 Vitest | 307d75560e | 10 / 10 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-pages/vitest.json>) | `4a684bf9bb574331151ab176c0da9b8bbf6b43a0d3423366a9a7e3c6f92107f9` |
| 会计期间 | 307d75560e | 26 / 26 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-period/results.trx>) | `c450f5b6ba73c2f9b93b511fe1f61396e5756fac7951301ac589a981bb78364f` |
| PLM 工艺 Store | 307d75560e | 30 / 30 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-plm/results.trx>) | `ba87c7bc279b50f4a2f4abd4a120a63cc58db3a7c7260f5c0070ffe43009b5b0` |
| vue-tsc --build --force | 307d75560e | 退出 0 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-types/output.log>) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| Vite | 307d75560e | 退出 0 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/r3-vite/output.log>) | `3226bc4a12a85fe6ac0b9f3199545cf5de132570a6df7e03771e3a7b4db96e70` |

本轮各受影响组在同一产品树执行一次。去重后 .NET 共 305/305 例，含一条真实浏览器情景。页面 Vitest 10/10，强制类型检查与 Vite 构建退出 0。各批次首轮全部通过。Fin 的 PostgreSQL 日志及 37 份 API 日志中，SQLSTATE 42501 与权限拒绝匹配均为 0。浏览器原发布 POST 共一次，同键 GET 返回 200，暂停、恢复、历史、退休和模板草稿后续断言实际通过。

累计至 2026-11-30 04:43:52 UTC，本轮 3,146 秒，承前 16,318 秒，累计 19,464 秒。M 预算 14,400 秒，超出部分用于总控授权的前滚与协议复核。R3 停报线 21,000 秒。本轮产品增量 10 个文件，产品树相对主线共 45 个文件，与 WP05-20 的 29 条路径交集为零。DEV-2 保持活动，C 盘临时根已回收，55471–55479 监听为零。[清理凭据](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/cleanup.json>) · [相对主线的产品差异](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/main-to-product-stat.txt>) · [最终 origin/main...HEAD 差异统计](<D:/CP6-test-artifacts/WP11-02/exec-20261130T035127Z-r3/main-to-head-stat.txt>)


## 2026-11-30 返工 R2

已在 Main 线 DEV-2 合入 `9dab9909ffb71f7036b3092853b65eff2229bfc9`。合并提交 `4015bc93260eee147085810e78b8f9ead0618705` 的第一父为 `c0e26c0dac399baada5caea164f2ad30fd3804c2`。派工基线为 `cd1cb864`。首次验证使用暂存树 `073471f7cd375efaa73cdff1d6d4f468b6fbb216`，修正后的产品树为 `1bf33995ad31710a22c4cb6aa753f80883d05137`。两次快照均由 Git blob 导出到 C 盘，含根 `Directory.Build.props`。[首次源码清单](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-source.json>) · [修正源码差异](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/correction-source.json>)

原卡沿 WP11-01 的独立送审、复核、发布和原回执链登记专业税码与成本中心。正验核对后继税率生效后原票的税额及历史回执、设备在有效区间的唯一归属及父型。反验覆盖销项可抵扣、来源缺证与设备重叠。五个直接前置连同递归和拆分余卡共 19 项，均已 DONE。原 AC 仍有 86 项待验，附录 C 仍有 170 项待验。FIN-MASTER-01 保持开放。[实现前不变量](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/invariants.md>) · [完整差异复核](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/review-r2.json>)

### 不变量与组合验证

| 不变量 | 修复位置与可复现证据 |
|---|---|
| 财务读取他域来源仅需 SELECT | `CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.Professional.cs:96` 的设备、工序查询使用所在成本中心可序列化事务的快照，核对精确版本、摘要、状态及工序发生项。原来源写入路径继续使用各 Owner 的原门。税码与中心用例由旧 Core 迁移 `20261129114500` 升级到 `20261129211500`。DDL 由对象属主执行，业务 HTTP 由升级前创建的非属主、非超管角色执行。`CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:54`。 |
| 仅有操作键也能自动恢复，并锁住写入 | `cp6.web/src/views/fin/ProfessionalMasterView.vue:171` 按当前主体、种类、授权账套选择原槽并 GET。`cp6.web/src/views/fin/ProfessionalMasterView.vue:274` 复查当前槽后才清键。确定性 4xx 仅清本次记录，503、未知与错键保留。两页共享回执键与目标校验及 5、10、20、30 秒封顶退避。仅有定位键时只查询，重送须有原命令和服务端明确允许。Vitest 覆盖刷新、写入尝试、不同账套、迟到 4xx 与换键。 |
| PostgreSQL 已知中止后整笔重试 | `CP6.Core/Services/Sys/IamAdministrationV1.cs:47` 在新事务中重做授权、业务、保存和提交。`CP6.WebApi/Controllers/Fin/ApMasterController.cs:43` 接入财务委托。执行期 40001 后第二次建成，提交期三次中止返回 503 TECHNICAL_RETRY，数据库零残留，再发成功且仅一行。旧 AP 票按原始金额重算一次不可抵扣成本。 |
| 资格签发与其他专业写入口采用同一原命令和当前权 | `CP6.Core/Services/Fin/ManufacturingQualificationOwnerV1.cs:35` 保留原主体、权限目录版本、账套、独立签发、期满复核和原命令比对。签发仅访问资格相关表。用例在资格决定的提交处注入三次中止，核原资格有效、同键重发撤销一次、原回执一致及中心资格授予。 |
| 源码树与实测一致 | 浏览器在真实发布成功后模拟断连。刷新 GET 命中原键并逐字段比对，发布 POST 仅一次，随后实际完成暂停、恢复、历史、退休与模板草稿。[五步回执](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-browser/result.json>) |

### 组合断言定位

| 组合 | 源码位置及结果原件 |
|---|---|
| 非属主税码发布、开票、后继变更与旧税额 | `CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:101`，[税码与发票原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-fin/wp11-02-tax.json>)。 |
| 非属主设备、工序、部门选项与发布，原版本和有效期重叠 | `CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:205`，[成本中心原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-fin/wp11-02-centers.json>)。来源快照入口为 `CP6.Core/Services/Mes/ResourceSourceStoreV1.cs:53` 和 `CP6.Core/Services/Plm/EngineeringRoutingStoreV1.cs:49`。[两组数据库权限日志核对](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/pg-authority-r2.json>) |
| 仅原键刷新、写锁、503 退避、匹配或迟到的 4xx | `cp6.web/src/views/fin/ProfessionalMasterView.vue:118`、`cp6.web/src/views/fin/ProfessionalMasterView.vue:246`、`cp6.web/src/views/fin/ProfessionalMasterView.vue:308`。组合断言位于 `cp6.web/src/views/fin/ProfessionalMasterView.spec.ts:173`、`:216`。[页面逐例输出](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-pages/vitest.json>) |
| 旧建税码执行和提交中止、旧 AP 发票重算、资格签发提交中止 | `CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:444`、`CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:493`、`CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs:528`。[建税码回执](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-fin/wp11-02-legacy-tax-retry.json>) · [资格回执](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-check-fin/wp11-02-qualification-retry.json>) |

### 来源读取与写入边界

| 来源或出口 | 实际校验和权限 |
|---|---|
| 部门 | `public."Sys_Dept"` 与 IAM `identity_admission_revisions` 在同一快照读取。核 pub-dept:query、租户、组织树、可用祖先及准确修订。IAM 登录记录用户修订后，夹具收回共享修订表写权，再发起首个财务请求。 |
| 设备与工作中心 | `public."M_Machine"`、`cp6_resource_source_v1.heads/versions` 仅读取。核当前对象权、采集触发器、实际行正文、当前版本及 SHA-256。夹具同时收回工作中心写权。 |
| 工序 | `cp6_engineering_routing_v1.heads/versions` 仅读取。核当前路由对象、不可变版本的产品和修订身份、摘要及 occurrenceId。夹具同时收回工程产品、工程修订与部门映射表写权。 |
| 登记、账套、资格 | 税政策、中心登记、旧身份、账套成员与专业资格按租户、法人账套、用途和日期读取。变更触发器通过 IAM 根排序。税策略、旧发票税冻结及中心组合原件分别见 [税冻结](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-fin/wp11-02-tax.json>)、[三种中心](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-fin/wp11-02-centers.json>)。 |
| 历史与前滚授权 | 新旧 Core 迁移之间预先配置普通财务登录。四张新表逐表检查 SELECT、所需 INSERT、属主及 PUBLIC，其他写权按断言排除。业务登录通过真实 HTTP 执行选择、送审、批准、发布、AP 开票和旧税冻结回读。 |
| 财务写入 | 专业命令、预览、冻结 AP/AR 继续在统一 Owner 下操作。旧建税码、AP/AR 录入、应收红字、预算行与导入、折旧、处置确认和月结走财务入口的整笔重试。既有制造资格入口对调用方业务整笔重试三次。发票使用原请求副本，导入每次打开原工作簿。跨域参与者仍由业务发起方负责外层事务，正式 FM15 采用归 WP11-04。共享 CurrentWriteAuthorityAttribute 的 blob 与主线一致。 |

### 原 AC 承接

对照 R3 原文、395 个来源定位、383 项任务定义、状态台账与阶段前置，逐项更新下方矩阵原有 15 项原 AC 和 75 个附录场景的理由及承接方。WP11-03 承接 10 项原 AC 和 20 个附录场景。Q01/Q02/Q06 与 EX01 的实际输入均为 SUPPLIER_BANK。AC-R1-24 由 WP11-03 与 WP11-04 分别接银行查询导出和 LG01 的旧银行原件。其余 4 项原 AC、55 个场景按两个主题建议补卡：专业发布原件验收 1+50，字段披露与安全定位 3+5。WP14-10 的前置要求原验收已通过。此次仅登记承接，已验计数未增加。[逐项清单及候选卡定义](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/ac-r2.json>)

### 本轮执行结果

.NET 10.0.404 Release、隔离 PostgreSQL 18、Node 20.19.0、Chrome 及 SIMULATED 数据。本轮实测树、每条用例与环境参数见索引。[执行索引](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/validation-r2.json>)

| 验证 | 源码树 | 通过 / 执行或退出码 | 输出 | SHA-256 |
|---|---|---:|---|---|
| 真实浏览器 | 073471f7cd | 1/1 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-browser/results.trx>) | `230b56b0aa5eed6cba0ebb2f80c44e7cf1942641b8da65c3ad4ab1f0b32e5eba` |
| Fin 定向 | 073471f7cd | 30/31 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-fin/results.trx>) | `31bcca27aa4b3d42e18cecf0394d9a410dc8f38554dd55d318cccbc23304cf2e` |
| 两页 Vitest | 073471f7cd | 21/21 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-pages/vitest.json>) | `50d1801b0d6cc5cab1087f60ca56da2c56cd2bd61cd2a9b4cc3d993e174e6ca0` |
| vue-tsc --build --force | 073471f7cd | 退出 0 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-types/output.log>) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| Vite 构建 | 073471f7cd | 退出 0 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-vite/output.log>) | `f065fb19313c36fdb4f5d0f230451a49bedde2284d82ed50f1453ff40fb04e50` |
| Fin 定向复验 | 1bf33995ad | 5/5 | [原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/r2-check-fin/results.trx>) | `d9e1dcefa059c61266b592ad9b70cc29ba5b97fdae385a40654998620f4238bd` |

首次 Fin 唯一失败为 `Gl_owner_freezes_submitted_content_and_only_one_successor_or_new_timeline_can_win`。在 `CP6.Tests/Erp/GlAccountWorkflowRecoveryPostgreSqlTests.cs:121`，第二次制作人登录超过 HTTP 客户端的 15 秒时限。保留首次失败 TRX，同一用例按原超时、原断言复验通过。修正树只更改专业资格签发实现及对应测试文件。复验另外四例为 `Professional_qualification_checks_source_read_only_login_and_retries_whole_decision` 和既有制造资格调用方 W697、W698、W699。首次通过的其余 30 例使用首轮产品树登记。科目浏览器所走的发布与回查路径未受资格签发修正影响。前端源码及依赖相同。浏览器、页面、类型和构建沿用首轮树的结果。科目页面 12 例、专业主数据页面 9 例通过；强制类型构建确认 ProfessionalMasterView.vue 的 TS2322 已消除。两组 PostgreSQL 与业务服务日志核对 SQLSTATE 42501 和来源权限拒绝，命中数在两组的数据库日志和合计 37 份 API 日志中均为零。

实际范围含原卡的一条前滚迁移。合并后相对 `origin/main...HEAD` 的已提交差异为 37 个文件。含 R2 的完整产品差异为 47 个文件。WP05-20 共 29 条路径，与产品差异交集为 0。报告与产品代码按路径暂存于 DEV-2 的 `codex/wp11-02`，供总控复核。[已提交差异](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/main-to-head-stat.txt>) · [含暂存产品的完整差异](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/combined-stat.txt>) · [回收原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/cleanup.json>)

截至 2026-11-30 02:15:40 UTC，本轮 3,158 秒，承前 13,160 秒，累计 16,318 秒。超出 M 预算 1,918 秒，用于总控授权的非属主前滚、失联写恢复和 40001 整笔复验。拆分线为 21,600 秒。席位保持 active，端口监听与本轮临时根均已回收。工作区最终暂存清单见 [交接状态](<D:/CP6-test-artifacts/WP11-02/exec-20261130T012302Z-r2/handoff-r2.json>)。

## 2026-11-30 返工 R1

返工接续 DEV-2 的 8a045d56d084，沿用原卡范围及全部前置。产品候选 ba8b49e09260339809b9d43fca729dca999f0961，源码树 cbd7cf2f9191032b4f2c4fb77b846f41bf3a20fd。本轮接手时的失败是发布响应丢失后刷新，权限版本事件将命令裁成定位器，页面只对带正文的命令自动 GET，故未查询原回执。下列验证均使用同一提交快照。 [验证索引](<D:/CP6-test-artifacts/WP11-02/exec-20261130T002525Z-r1/validation.json>) · [真实浏览器原件](<D:/CP6-test-artifacts/WP11-02/exec-20261130T002525Z-r1/r1-browser/result.json>) · [交接记录](<D:/CP6-test-artifacts/WP11-02/exec-20261130T002525Z-r1/handoff.json>)

### 修复与不变量

| 位置 | 行为及验证 |
|---|---|
| cp6.web/src/views/fin/GlAccountView.vue:329、397、466 | 权限事件同步清正文；首载、刷新和切换账套时，按当前主体及可信环境、租户、模式、法人和账套，立即用同一原键读取。完整记录和定位器共用恢复分支。查询凭当前历史读权、账套 token、原键及服务端原主体检查定位原对象。 |
| cp6.web/src/auth/glAccountRecovery.ts:23、29、33、45 | 沿用原 sessionStorage 格式和权限降级操作。终态须匹配原键，有原科目时也校验对象；清理前复查当前登记，过期成功或 4xx 均不能误清新键。 |
| cp6.web/src/views/fin/GlAccountView.vue:363、466、511、663 | 确定性 4xx 复用 definitiveRejection。503、未观察到及不确定结果保留原键，以 5、10、20、30 秒封顶退避 GET。写操作与查询互斥，仅持定位器时没有重送正文；权限或身份变更、卸载使旧任务失效。 |
| cp6.web/src/views/fin/ProfessionalMasterView.vue:160 | 核对原 TS2322 的修正仍在：存储联合类型为仅定位器分支声明可选 never 类型的 kind，以 kind 的存在性收窄后才赋给待恢复命令。本轮以 vue-tsc --build --force 的实际结果判定。 |

### 浏览器逐步原件

1. 真实新增 Options 及父项、保存草稿并重开；制作人送审后无复核按钮。
2. 独立复核者从当前业务头批准；单独批准未启用且没有有效版本。
3. 拦截真实成功发布后的响应；刷新原键回读逐字段相等，只发送一次写入。
4. 暂停保留发布时间线；按当前时间线批准恢复、恢复及查看准确原草稿。
5. 退休终态、标准模板经真实双步预览和提交只生成暂停草稿。
6. 回放同一浏览器自己的私有命令缓存并触发权限版本事件，同步只留下 identity、scope 和 operationRef。原键仍等于发布回执；发布 POST 共 1 次。刷新观察到原键 GET 返回 200，回执逐字段相等。

原浏览器脚本 Git blob 为 dac1781c5ad40d68784d2db59c0fff3490504f45，与接手提交逐字节相同。模拟制作人与独立复核者使用真实 Chrome、API 及本地 PostgreSQL。浏览器原件 SHA-256 为 ea172cc0aa114b6ff9a2c4f74e1c23923af22ccf9137bdce6a29fc02a46140d3。

### 五项复验

| 验证及覆盖 | 结果 | 原件路径及 SHA-256 |
|---|---|---|
| 真实科目发布、断连恢复及后续操作 | 1/1 通过 | r1-browser/results.trx · 65406b2407f726be8bb951fcae9e2392cd91c2d5aac6bf02d657f027f18f207a |
| Fin 科目发布链、原操作、权限、区间及专业税码和中心 | 12/12 通过 | r1-fin/results.trx · 519692eeab3817c3429448452970b0900955b793ec6df614b1ae3c1dda6ab748 |
| 科目及专业主数据页面 | 19/19 通过 | r1-pages/vitest.json · 9bb9b4a5634d2b7cff82a0d3a7fdcb45d146e9d0cba38c7d4025c93515b32d32 |
| vue-tsc --build --force，含 ProfessionalMasterView.vue | 通过 | r1-types/output.log · e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855 |
| Vite 构建 | 通过 | r1-vite/output.log · 7390038dd3d9e74537eaa34fa874f290cd68c590a5c617cbcf685f9d60e821df |

Fin 组逐条结果及两个页面文件的具名断言均收录在本轮验证索引。Fin 的 8 项科目和 4 项专业组合重新验证 API 权限、独立复核、历史投影、并发原键、模板、TaxFreeze 及准确成本中心来源。本轮浏览器只有一条用例，分别记录上述五段业务操作与缓存断言。

| 页面文件 | 实际执行的用例 | 结果 |
|---|---|---|
| GlAccountView.spec.ts | 只持定位器时自动选回原账套，查询期间锁写，确定回执按原键清理并显示 | passed |
| GlAccountView.spec.ts | 遇到 503、未观察到原件及未知结果按退避查询，期间不重复写 | passed |
| GlAccountView.spec.ts | 确定性 403 仅清理匹配的原键 | passed |
| GlAccountView.spec.ts | 迟到的拒绝不能误清后来登记的另一原键 | passed |
| GlAccountView.spec.ts | 迟到的成功不能误清后来登记的另一原键 | passed |
| GlAccountView.spec.ts | 不查询其他主体的原键 | passed |
| GlAccountView.spec.ts | 不查询其他租户的原键 | passed |
| GlAccountView.spec.ts | 不查询其他环境的原键 | passed |
| GlAccountView.spec.ts | 收到不匹配的原键时保留原请求，仅重查 | passed |
| GlAccountView.spec.ts | 收到不匹配的对象时保留原请求，仅重查 | passed |
| GlAccountView.spec.ts | 历史读权被撤回时清除命令正文，直到重新取得读权才查询 | passed |
| GlAccountView.spec.ts | 旧命令在权限事件后只保留定位器，过期响应丢弃，卸载停止重查 | passed |
| ProfessionalMasterView.spec.ts | 从空白专业选择取得六位比例，先核可写性；确定性拒绝清除原键 | passed |
| ProfessionalMasterView.spec.ts | 提交失联保留原请求，按原键查询且不重复写 | passed |
| ProfessionalMasterView.spec.ts | 字段或对象权限版本变化后清理待恢复正文，保留原键可查 | passed |
| ProfessionalMasterView.spec.ts | 部门与设备分开选源，提交固定设备身份、版本与摘要 | passed |
| ProfessionalMasterView.spec.ts | 历史按所选修订读取；权限版本事件清除旧资料并丢弃迟到响应 | passed |
| ProfessionalMasterView.spec.ts | 按机器推导时点变更后不展示前一次核验 | passed |
| ProfessionalMasterView.spec.ts | 只按当前票种历史权读冻结原税额，保留大额十进制原文 | passed |

### 环境与交接

指定起点 cd1cb8649e03e8c50a6ce3c67c288159808b6d1d，远端 main 核实为 9dab9909ffb71f7036b3092853b65eff2229bfc9，变更路径互斥。返工产品只改科目页、其原键恢复模块及页面用例，既有迁移及其余产品改动复用前轮证据。使用 .NET SDK 10.0.404 Release、Node 20.19.0、本地 PostgreSQL 18 和 SIMULATED 数据。C 盘快照含根 Directory.Build.props，restore 与 test 同一 artifacts-path；两个后端组先完成，再执行前端三项。浏览器、Fin、Vitest、类型、构建各一次。旧全量结果及逐项 156+239 验收归属见下方原交付记录。

已回收本轮 C 盘快照、编译输出及两个隔离 PG 夹具。浏览器端口 55471，Fin 端口 55472；55471–55479 监听 0，本轮进程 0。cleanup.json 摘要 de56f2da1ef5abd6cf9cf11b18dfc25209e19b617e2163ea8ca011cda86cc978。分支 codex/wp11-02 保留于 DEV-2，产品提交后 git status --porcelain 为空。未推送、建 PR、合并、部署或 finish，席位保持 active。文档提交后实际 SHA、树、工作区和完整 diff 见 handoff.json、handoff-stat.txt。

有效工时从接手前 11,527 秒起算。本轮至证据核对 2026-11-30 00:52:01 UTC 计 1,597 秒，累计 13,124 秒。末次文档提交后的实测累计见交接记录。

产品候选相对 origin/main 分歧点的完整统计为 37 files changed, 3199 insertions(+), 165 deletions(-)。返工产品增量为三个文件，321 行新增、63 行删除。逐文件统计及最终文档提交后的统计均保存在本轮目录。 [产品逐文件统计](<D:/CP6-test-artifacts/WP11-02/exec-20261130T002525Z-r1/product-stat.txt>) · [最终逐文件统计](<D:/CP6-test-artifacts/WP11-02/exec-20261130T002525Z-r1/handoff-stat.txt>)

---

## 前轮交付原件

## 开工与验收边界

Main DEV-2，基线 `cd1cb8649e03e8c50a6ce3c67c288159808b6d1d`。远端同卡分支及 PR 查询为空；WP05-20 与本卡四项互斥资源交集为空。直接前置 WP02-10、WP02-13（含 WP02-13b）、WP05-08、WP08-16、WP11-01 及递归前置共 19 项完整 DONE。

本卡沿 WP11-01 的原键、主体、版本、独立复核与完整时间线维护税码和成本中心，提供精确发票税冻结及安全消费选择。正验为后继税率不影响旧票、Machine 在指定区间恰有一个有效映射且父型合法。反验为销项可抵扣、同机器多个中心、缺准确 Owner 均拒绝。WP11-01 独立移交 AC-TX、AC-CC 和旧字段及共享出口；基线已采用 WP11-65 的 BP 原件与共同门，正式银行发布与消费采用分别由未完成的 WP11-03、WP11-04 接续。

## 实现前不变量

1. 同一可信租户、法人、账套和资料类型内永久保留编码；草稿、提案、独立专业决定、单次预览、发布均沿统一事务与原键。CAS 绑定账套、对象、提案、控制和时间线各头，后继仅切换半开区间，按历史定位读取当次正文。
2. 税率以六位十进制比例串传输。方向、可抵扣、用途、法域、分类及整个有效期须由同版专业政策覆盖。OUTPUT 只允许不可抵扣；合法零率须有证，缺税码、失证和不适用均封闭。
3. 发票 Owner 冻结准确税版本、比例、可抵扣、计算政策及实际金额。后继不得改变旧票或采购已有税依据；提交、失败回滚和原请求回读均保持冻结值。
4. 成本中心分别要求准确组织、工序、设备来源身份。父图同账套、无环、最多 32 层，DEPARTMENT 可有三型子节点，PROCESS 可有 PROCESS 或 MACHINE，MACHINE 为叶。候选扫描全部相关边界；暂停保持机器占位，退休从业务日截断。
5. 相同机器稳定身份在同一区间最多归属一个中心。显式中心与按机器推导须执行同一资格核验，包含全部父、来源、控制、业务日期及用途；零或多个结果均封闭。
6. 所有出口重新确认当前租户、主体、账套、对象、动作和全部所需字段；列表、详情、历史、原回执、选择页服从当前披露权。权限版本事件清缓存，迟到响应不得回填。
7. 写入意图先核可写性，再保存原键；确定性 4xx 清理待恢复状态，未知结果仅恢复同主体、原键和同正文。PostgreSQL 40001 按完整事务重试，耗尽返回 503 TECHNICAL_RETRY。
8. 每项新增数据库对象撤销 PUBLIC 并按同 schema 对象授业务角色最小权限；以非属主从 main 前滚验证真实读写及并发锁。候选按源码树登记，未执行用例逐项保留实际归属。

## 实现及权限出口

资料正文按种类解析，保留原科目 JSON、原命令摘要和通知路由。税码、成本中心分别使用独立动作、资格、根编码唯一域和刷新路由。三类资料共用账套修订、提案、决定、单次预览、完整时间线、暂停恢复、原键、事务审计和 Outbox。Program.cs 仅替换原字段注册调用，集中注册科目、税码、成本中心及发票字段。税码固定六位比例，票据金额以十进制字符串出站。真实 AP/AR 服务计算金额及不可抵扣成本，原税额从行结果冻结，不经 JavaScript 浮点计算。

| HTTP 或业务出口 | 当前决定和返回范围 | 原键、版本与事务 |
|---|---|---|
| GET `/api/fin/{tax,center}/owner-v1/options` | 当前登录、税码或中心 view、当前成员与已登记账套，签发绑定主体的上下文 | 统一账套门内签发短期 token |
| GET 同前缀 `roots`、`parent-options` | 当前法人账套，普通行按各字段裁剪；详情、父选项须读齐专业字段，父项按指定日期和可作父的类型选择 | 查询包含账套头，列表不构成可执行许可 |
| GET `roots/{id}/workflow` | 租户、账套、种类、view、全部字段；含来源的当前或历史正文核该来源当前对象读权 | 返回所选对象、提案与时间线的头，动作列表按当前身份、制作人、字段和资格计算 |
| GET `roots/{id}/revisions`、`roots/{id}/history` | 同账套对象、view、history、全部字段，历史来源按当前对象权披露 | 按 proposalId 与 revision 读取当时版本及当时决定 |
| GET `professional-options` | 税政策按账套、日期、启用状态；中心需对应的部门、工程工艺或设备读权、对象范围和账套来源登记 | 设备读 WP08-16 当前原件；工序读 WP05-08 准确工艺版本、摘要及发生项；部门核 IAM 版本与完整树 |
| GET `templates/legacy` | view、history、全部专业字段；仅返回当前租户和账套已登记的旧行及创建、修改原值 | 旧类型和裸设备串保留原值，统一标为 LEGACY_UNPROVEN |
| POST `commands` | 当前 view、对应种类的 add/edit/submit/review/release/deactivate/restore/retire；内容写、控制字段、独立审核、专业资格和准确来源各在所属决定点复核 | create 校账套头，其余核对象、提案、控制与时间线头；发布再核准确预览；旧回执按当前历史读权、主体及原正文核对 |
| POST `roots/{id}/publish-preview`，GET `commands/{key}` | 前者核发布资格、全字段和最终来源；后者核账套、主体、种类、history 与字段 | 预览绑定单次消费与完整候选；未观察到原键只返回时点状态。明确 40001 重新执行整笔事务，三次耗尽返回 503 TECHNICAL_RETRY |
| GET `selection` | 当前 view 与全部字段；显式中心和机器推导共用整条父链、来源、用途和唯一域；税码核日期、法域、分类、币种、政策和用途 | 返回业务日的准确版本及只读观察；新开票时重新核验 |
| POST `/api/fin/{ap,ar}/invoice/professional-drafts` | 当前可信租户、账套、税 view、税全部字段、对应发票 add 和票种字段；应付和应收分别核 AP_INPUT 和 AR_OUTPUT | 原键、账套 CAS、逐行版本 CAS；真实发票行、税冻结、原结果及审计同一事务，数据库延迟核票行与冻结一致 |
| GET 同票种 `professional-drafts/commands/{key}` | 当前税 history、票种 tax-history、双方字段权、账套和原主体 | 按票种与原键回读原净额、实际税额、六位比例、版本、政策和价税合计 |
| 旧 `ap/master/tax-code` 读写、`fin/cost-center` 查询与原发票建票入口 | 已登记专业资料的租户需经版本入口；旧列表按同条查询过滤。未登记租户保留原零维度约定，有值的未知或停用税码拒绝 | 旧表写入受 PostgreSQL 门约束；采购原键恢复不得用新政策重算旧含税成本 |
| 预算新增维度、工作簿预览及确认，资产折旧预览、计提和处置计提 | 新建预算桶及工作簿核启用中心；旧桶修订保留历史维度；折旧明确指定中心须可用，设备查到两个结果即拒绝 | 已登记专业中心的旧入口不能凭裸 ID 完成新采用。预算、成本、资产的正式外层采用由 WP11-04 接续 |
| Vue `/fin/master/tax-codes`、`/fin/master/cost-centers` 和既有科目页 | 账套、类别、当前可写动作、详情、当前来源选项、历史、冻结票据各按所需权显示。权限版本变化移除私有待恢复正文，清空旧详情和在途结果 | 写前检查可写性；确定性 4xx 清键；未知保留精确原请求。字段/对象权限变化后仅保留原键可查 |
| 旧 AP、AR 草稿及采购、发运建票 | 沿原发票 add 或实际业务调用方权限；登记税码与登记中心分别生效。中心已登记时，带裸中心 ID 的新行拒 COST_CENTER_VERSION_REQUIRED | 原采购请求缺冻结原件读权时保留旧结果并拒不确定恢复 |
| 已保存金额及维度的最终数据库写入 | AP、AR 行、预算桶、折旧明细向共同登记门取共享锁；仅新建或换中心需要重新判定，历史未变维度可保留 | 登记事务与业务写在同一根上排序，普通票行不推进 IAM 管理修订；无公共函数调用权 |

数据库迁移 `20261129211500_FinanceMasterProfessionalVersions` 仅前滚。税政策可撤销，已登记政策身份与旧身份登记不可覆盖；业务登录对配置表只读，对冻结表有与旧版本表对应的 SELECT、INSERT，无 UPDATE、DELETE 和 TRUNCATE。生产映射、真实凭据、生产发布和实际环境切换由其所属后续任务独立处理。

## 原始验收口径

原目录以 `fe3093133f8fa6ca73a051c558dfd3b6141235c5235bbf28f9f5dd132a9310a8` 的 R3 正文同时承载 156 项原 AC 与附录 C 的 239 个具名预期，配套原文包为 `f9cf6a484e702c0d2a99192245b6b0d18c46a422e57496679658e24d9fb60555`。逐项来源、行号、完整请求及预期见本轮 `original-inventory.json`。经 WP11-01、WP11-65 两次交付，基线累计核销 44/156、69/239，单列必需修订为 0。固定范围原件明确将 FIN-MASTER-01_機能詳細設計書.xlsx 登记为 PLANNED_NOT_CREATED；独立验收原件 77497c17842aa0fe、范围 0dada274f6379709 及回执 c1a2fd96ef69d6ab 的完整 SHA-256 见 original-companions.json；本轮实际验收预算导入另使用原入口生成的合成 XLSX。资料类型合同、共同消费者映射以及完整原正文均沿基线合并版。[设计入口](../../../design-handbook/modules/FIN-MASTER-01.md) · [原目录](../../assessments/20261011/catalogs/commercial-finance.json) · [科目交付](../WP11-01/DELIVERY.md) · [BP 交付](../WP11-65/DELIVERY.md)

## 组合验收与不变量

测试命名空间为 `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests`。专业组通过真实 HTTP 主机、PostgreSQL 原表和 SIMULATED 专业政策，读取并比对业务结果。页面组件使用模拟 API，科目浏览器回归另经 Chrome、真实 API 和数据库。

| 不变量 | 真实入口及关键断言 | 用例或原件 |
|---|---|---|
| 1、2、3、7、8 | 从主线最后一条迁移前写入 0.112233 的旧税码；前滚后保留旧值，用非属主实做发布。0.100000 的应付净额 123.45、税额 12.35、合计 135.80，有限期发布 0.200000 后按原键回读及复送仍逐字一致。拒负数、指数、超精度、缺方向、销项可抵扣及未经证实的旧采购税码；提交时注入一次 40001，第二次原子成功 | `Professional_tax_freezes_real_invoice_and_preserves_old_segments_and_receipt`；`wp11-02-tax.json` |
| 2、3、6、7 | 先用无政策的零率送审，再由有证零率开真实应收票。未知税码、错法域、旧版本 CAS、建票无权各自拒绝；提交连续三次 40001 得 503，发票和操作原件均未残留；解除注入后原请求开票一次。暂停后新票拒绝，原票可查，撤票据字段读权后回读拒绝 | `Professional_zero_output_requires_policy_and_invoice_rights_and_preserves_retry_identity`；`wp11-02-ar.json` |
| 1、4、5、6 | 发布部门→工序→设备中心，工序指向准确工艺版本和 occurrence；重叠不能发布、相邻可发布、设备不能作父。缺来源、父暂停、来源撤销、注入双映射均失败封闭；显式选中心和按机器推导得到相同结果，恢复仍复查，退休后保留准确历史 | `Professional_center_checks_exact_machine_source_parent_type_and_interval_uniqueness`；`wp11-02-centers.json` |
| 5、8 | 成本中心代码存在但停用时，用真实 XLSX 经预算预览及确认均被拒；原桶主键及行版本保持 | `Professional_legacy_budget_import_rejects_inactive_code_without_changing_an_existing_bucket` |
| 1、6、7 | 空白税页显式选政策并显示 10%，空白中心页选择设备原身份；当前不可写不能发起，确定性拒绝清原键，未知结果查询原件。历史按所选修订；撤权和过期响应不能回填，日期变更清选择结果，原票金额按字符串显示 | `src/views/fin/ProfessionalMasterView.spec.ts` 的 7 项断言，见定向 Vitest JSON |
| 1、6、7、8 | WP11-01 全发布链、有限期间、独立复核、预览并发、原回执、旧模板与不可写入口；真实浏览器的刷新断连恢复按独立 TRX 记录 | `Gl_owner_*` 两个回归组的 TRX 与浏览器 `result.json` |

### 原卡四项验收

| 原卡验收 | 修正候选上的实测结果 | 对应用例 |
|---|---|---|
| 正例：已冻结税版本不因新税率重算旧票 | 通过。应付行净额 123.45，旧税率 0.100000、税额 12.35；发布 0.200000 后重送及回读仍得原票合计 135.80 | `Professional_tax_freezes_real_invoice_and_preserves_old_segments_and_receipt` |
| 正例：机器恰一有效映射，父型合法 | 通过。部门→工序→设备链可发布，半开端点相邻接替可发布；机器作为父节点被拒 | `Professional_center_checks_exact_machine_source_parent_type_and_interval_uniqueness` |
| 反例：OUTPUT 申报 recoverable=true | 通过。组合在创建时收到 TAX_COMBINATION_INVALID；准确销项税再用于新 AP 时收到 TAX_USE_DENIED | `Professional_tax_freezes_real_invoice_and_preserves_old_segments_and_receipt`、`Professional_zero_output_requires_policy_and_invoice_rights_and_preserves_retry_identity` |
| 反例：多映射或缺 Owner 身份 | 通过。缺准确来源的部门、工序、设备不能送审；同机器交叠不能发布；注入双映射后显式及推导两条查询均拒绝 | `Professional_center_checks_exact_machine_source_parent_type_and_interval_uniqueness` |

复验在应付入口同时验证错法域和销项错用；审核及已预览的发布分别遇到撤销政策时再次拒绝。成本中心验真实外法人父、自指与两级环，验证只登记中心时 AP、AR 旧建票和四张业务表的裸中心写入均被拦截。

科目浏览器在刷新后的原键查询处失败，后续权限事件清缓存断言未执行。原件见 r1-browser/result.json 及 failure.png。

## 候选、环境与执行范围

规定基线为 `cd1cb8649e03e8c50a6ce3c67c288159808b6d1d`。首轮提交 `186982d0d9096b69b00845010a184c9f5c0f09d8`、树 `a406562d68dc882db904cbe8bc3a40d4805911b3`。修正后的产品提交 `a105cbc9108680c2369a4a39cd3e2b3fe4e0125c`、树 `1a1ecd540765e562049a22227f637aa2a6ae49b6`。原件目录 `D:/CP6-test-artifacts/WP11-02/exec-20261129T211228Z`；下表路径均相对此目录。交付末次文档提交只追加本报告；其 SHA、树、实际全差异和最终工作区核对另存 handoff.json 与 handoff-stat.txt。

最终产品快照逐 Git blob 验证 18269 项，根目录含 Directory.Build.props。package-lock SHA-256 为 `f9e3dc5844c826554cf54e2b30d6b1ae2b4bfa56ea8c3f39ddafd8957d6b21bc`。Node 20.19.0、.NET SDK 10.0.404 Release；PG 18.6、回环及独立临时集群，发布、发票、预算及来源均为 SIMULATED。restore 与 test 共享本树的 --artifacts-path，.NET 完成后运行 Vue。执行命令、起止时刻、脱敏环境、端口、退出码、源码树及日志 SHA 均在各组 run.json。

按源码树核对的证据入口。[验证索引](<D:/CP6-test-artifacts/WP11-02/exec-20261129T211228Z/validation-index.json>) · [一次基线对照](<D:/CP6-test-artifacts/WP11-02/exec-20261129T211228Z/failure-comparison.json>) · [修正覆盖范围](<D:/CP6-test-artifacts/WP11-02/exec-20261129T211228Z/r1-coverage.json>) · [清理记录](<D:/CP6-test-artifacts/WP11-02/exec-20261129T211228Z/cleanup.json>) · [最终交接](<D:/CP6-test-artifacts/WP11-02/exec-20261129T211228Z/handoff.json>)

### 首轮完整范围

| TRX 路径 | 执行 | 通过 | 失败 | 跳过 | PG 端口 | SHA-256 |
|---|---:|---:|---:|---:|---:|---|
| `final-professional/results.trx` | 4 | 4 | 0 | 0 | 55471 | `b1c8118478f43644c3d5a2088b6648501054d2b322f90f789b82c1a90f94e6a6` |
| `final-gl/results.trx` | 8 | 8 | 0 | 0 | 55472 | `d791f56e88c49dee8df9ab1f95cb6592eedd9f3da4ba1a45c9b948c68eca2201` |
| `final-browser/results.trx` | 1 | 0 | 1 | 0 | 55473 | `777a99f87361b8559a8b3e737eb9aa544d4dcfa1baa69892e7bd332d6e578093` |
| `final-legacy-fin/results.trx` | 127 | 127 | 0 | 0 | 55474 | `45727b9d7d75f70aad12b207eea6e01b492ec04d8e4abe80506db9842ca45550` |
| `final-source/results.trx` | 54 | 52 | 2 | 0 | 55475 | `158ae3004a3840f7082209e527f29e744e1e95dfd400381fc567ff4e24154897` |
| `final-participation/results.trx` | 31 | 30 | 1 | 0 | 55476 | `050c93f6529aa68810a17561b7eb236260f00b18b39da1ed10d04ddeaff29efc` |
| `final-iam-owner/results.trx` | 9 | 9 | 0 | 0 | 55477 | `ecd83a0c2a32c4cd3d836e6617ef3d201cee0034997bd94747c1970cba4c425e` |
| `final-iam-configuration/results.trx` | 39 | 39 | 0 | 0 | 55478 | `c9689f7cc1bd77268063225f3935e44f41e3cfd1fa60a8e7b9eaac61ca6a8afa` |
| `final-native-fin/results.trx` | 197 | 196 | 1 | 0 | 55479 | `fc51fdab36f6974438cac9dfad9541aed92538d1e4ea03fc59eae8e155e4d7b2` |

### 主线原失败对照

| TRX 路径 | 执行 | 通过 | 失败 | 跳过 | PG 端口 | SHA-256 |
|---|---:|---:|---:|---:|---:|---|
| `baseline-browser/results.trx` | 1 | 0 | 1 | 0 | 55471 | `1b53270b1c4c4a0516fdc53944b3875c852c85a19b11dfceb1f24b956038f455` |
| `baseline-source/results.trx` | 2 | 1 | 1 | 0 | 55472 | `95755f06823edf5e5fd35bed15b57459b9e7e1574ac5245a69aa711c9099f7b8` |
| `baseline-participation/results.trx` | 4 | 4 | 0 | 0 | 55473 | `31e5f28043d7744ca3f9cb428c073ec54373257ffebbe3f28e7a7340b22babaf` |
| `baseline-native-fin/results.trx` | 1 | 0 | 1 | 0 | 55474 | `29f10a05abf8e2cfbfe88258ee76a8401380281ae2d2c73c78b64b8dc6a2c9c4` |
| `baseline-tc018/results.trx` | 1 | 0 | 1 | 0 | 55479 | `b037fa6236e0c87770bb868f8b3ac9474be5e1b6d97f2e48972ac257f0c3b7d1` |

### 修正影响复验

| TRX 路径 | 执行 | 通过 | 失败 | 跳过 | PG 端口 | SHA-256 |
|---|---:|---:|---:|---:|---:|---|
| `r1-professional/results.trx` | 4 | 4 | 0 | 0 | 55471 | `adf342e3d494e656139612fb80e0a844acf2fca49b5ffa339155bfd22f3d2035` |
| `r1-browser/results.trx` | 1 | 0 | 1 | 0 | 55472 | `4232a39a4e246a5329640c32718378803ad743fd5b31781e3ed852154bef0b21` |
| `r1-legacy-fin/results.trx` | 82 | 82 | 0 | 0 | 55473 | `89b796cdf541fb36eb5903244b2aa9753b5aeed5f681a1b20541039a1c2b1b55` |
| `r1-source/results.trx` | 54 | 52 | 2 | 0 | 55476 | `9e29a9a3ad8a9f95a322196bb44fbc23a456d7b6915c78bace0931c1db14bc1e` |
| `r1-participation/results.trx` | 23 | 23 | 0 | 0 | 55474 | `31c79f8dd604a55bf1c08034fa4ba2a0cf5823d62dbd008f62d18034c2a5f82f` |
| `r1-native-fin/results.trx` | 160 | 160 | 0 | 0 | 55475 | `f6d242c6afa7975bbcb9de5fba9eef2d9cdf0ccbc9fb5342f6a26ccfe29a48b4` |

### Vue、类型与打包

| 原件 | 文件/用例 | 结果 | SHA-256 |
|---|---|---|---|
| `final-vue-targeted/vitest.json` | 1 个文件，7 项 | 7 过，0 败，0 跳过 | `e0fe379d469c4ed1096c8d6d5f19b0d40fd9b846f9ff3498b8046a827ed6ed1c` |
| `final-vitest/vitest.json` | 405 个文件，3710 项 | 3707 过，3 败，0 跳过 | `008be8ec532d6654ec16ccbef32184826107f7d215af5f0cb272a20501ea7b45` |
| `final-types/output.log` | vue-tsc --build --force | 退出 2 | `180013ce9e5b707a50a2bd61f3b8e33d25c2f51cf7a4e7d119b37729c3553e08` |
| `final-vite/output.log` | Vite build | 通过 | `441120954dfa6af2b89832c5c96b5a356f8b0164a797e2a177c62c563073a386` |
| `baseline-vitest/vitest.json` | 3 个文件，11 项 | 8 过，3 败，0 跳过 | `f387bde957f63bfe3a0ddbeb6e0fa126938e64df314ea74cba5ea485879de030` |
| `baseline-types/output.log` | vue-tsc --build --force | 通过 | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| `r1-vue-targeted/vitest.json` | 1 个文件，7 项 | 7 过，0 败，0 跳过 | `bb5bc6abe7d5cc85f08cbf76f23edadd2744bc622577bcaffc42435cbd27bf26` |
| `r1-types/output.log` | vue-tsc --build --force | 通过 | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| `r1-vite/output.log` | Vite build | 通过 | `3cdacb1cfb3a65b63e51a2d6f74b40e994e49ac7cb5b02c4c821aae113e16ce9` |

## 完整回归、基线对照与修正复验

首轮后端执行 470 条，465 过、5 败、0 跳过，共 309 个独立测试方法。Theory 的各数据行分别计数。源码过滤还识别出 6 个普通夹具方法：AdvanceTo、BackflushAsync、NotifyInboundReceivedAsync、NotifyOutboundShippedAsync、NotifyStockChangedAsync、NotifyStockTakeCompletedAsync。这些方法没有 Fact 或 Theory 标记，未计入执行数。TC018 在真实 PostgreSQL 完成并通过。

主线对照固定为派工基线 cd1cb864，源码树 8f796da81529fdf2851f194249349af9cc0c3d8f。后端按首轮失败方法各对照一次，W620 保留原 4 条 Theory 数据。前端按失败文件对照一次，同时核对首轮新增的类型错误。表中 PRE_EXISTING 均取本轮同一错误的实际对照。

| 原失败 | 本轮主线对照 | 修正、复验或复用 |
|---|---|---|
| Gl_owner_browser_checks_actual_workflow_and_original_operation_recovery | 同败，PRE_EXISTING | 规定的 Node 20 缺 Promise.withResolvers，改兼容原语并保留原浏览器情景。修正树已成功取得真实发布回执并模拟断连。刷新后 45 秒内未发出 GET commands/{原键}，与基线 Promise 报错不同。仅保留定位键后的自动查询尚未收口；其后的暂停、恢复、历史及新缓存断言未执行。修正树该条失败，见修正树 TRX。 |
| W631_forward_match_migration_retains_existing_row_keys_and_validates_tenant_relationship | 同败，PRE_EXISTING | 旧迁移查询不存在的 AuditAtUtc；保留原 TRX，复用对照。 |
| W620_selected_shipment_retry_and_real_Main_pause_use_one_commit_order(cancellation: False, pauseFirst: False) | 基线通过 | 真实发运建票推进了管理修订，改同根共享锁，并保留暂停与重试的原断言。修正树该条通过。 |
| EngineeringRouting_legacy_preview_uses_actual_rows_keeps_decimal_originals_and_rejects_changed_import | 基线通过 | 整组中夹具尝试重复写菜单主键 9144；改用已有按菜单键建数的夹具，原业务断言保持。修正树该条通过。 |
| Operations_actual_Program_login_csrf_current_owner_and_transport_contracts | 同败，PRE_EXISTING | 真实操作入口仍返回 LOCATION_CONTROL_UNAVAILABLE。修正树该条失败，见修正树 TRX。 |
| main.spec.ts / permission preload at application startup does not issue protected requests from login with a stale authenticated marker | 同败，PRE_EXISTING | 原全量和基线出现相同的断言或套件加载失败，复用对照。 |
| main.spec.ts / permission preload at application startup retains preload on an authenticated workspace | 同败，PRE_EXISTING | 原全量和基线出现相同的断言或套件加载失败，复用对照。 |
| StockQcOwner.spec.ts / （套件加载） | 同败，PRE_EXISTING | 原全量和基线出现相同的断言或套件加载失败，复用对照。 |
| SpaceHomeView.spec.ts / Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存 | 同败，PRE_EXISTING | 原全量和基线出现相同的断言或套件加载失败，复用对照。 |

全量 Vitest 的 405 个文件中，402 个文件通过，3 个文件失败。3707/3710 条已发现断言通过；StockQcOwner.spec.ts 的 createI18n mock 在套件发现前失败，未另计一条断言。首轮 vue-tsc 报 ProfessionalMasterView.vue 的 TS2322，基线类型检查通过。Vite 首轮构建成功。

修正树后端复验 324 条，321 过、3 败、0 跳过。各方法和参数化样本分别见 r1-coverage.json 和对应 TRX。修正树组件、类型和打包结果见上表。

| 修正面 | 受影响复验与复用依据 |
|---|---|
| AP、AR 裸中心及普通票行数据库锁 | r1-professional、r1-legacy-fin、r1-native-fin 重新覆盖建票、采购建票、资产、预算和直接消费；r1-participation 重新覆盖发运、退货、采用和管理修订。W631 的同败历史迁移复用单次基线。 |
| 专业组合用例、政策重新确认、原主体历史 | r1-professional 重新走非属主从主线前滚、真实服务、金额与版本组合。 |
| 科目与专业页面恢复、真实路由和浏览器运行时 | r1-browser 重跑原浏览器流程，r1-vue-targeted 重新跑 7 个组件用例，r1-types、r1-vite 从修正树构建。 |
| 工艺工序旧预览用例的菜单建数 | r1-source 重跑与首轮相同的 54 条，包含 TC018、工艺、设备及 OperationsOwner。 |
| 未变动的输入 | 首轮 final-gl、final-iam-owner、final-iam-configuration 的全部成功项及未受改动的财务子组保留首轮结果。其余前端文件复用首轮全量结果。 |

开发期仅运行定向。dev-professional-fences 首次暴露迁移 SQL，修正后在 dev-professional-nonowner 实测非属主。dev-matrix3、dev-matrix4 两次没有发现测试，不记通过。最终成功证据采用两次已提交候选各自的源码树；首轮全范围、基线一次对照和修正影响一次复验的原始退出码均保留。

### 前轮科目刷新恢复待办（历史记录）

真实浏览器已收到服务端发布成功结果，模拟断连后刷新成功。页面重新取得 Options 和 Roots，45 秒内没有按原键查询回执。LayoutView 在刷新导航版本时广播权限事件，GlAccountView 会把待恢复命令裁成定位器。当前自动恢复分支只消费完整 command，因此定位器只填入手工查询栏。浏览器日志、截图及请求序列见 r1-browser/results.trx、r1-browser/failure.png 和 r1-browser/result.json。此次不归为 PRE_EXISTING。

恢复位置为 codex/wp11-02 的 GlAccountView.vue。下一次经授权的定向修正应在同一身份、账套与当前历史读权下，用定位器自动读取原回执。仅保留定位器时只能查询；后续验证应断言旧正文已清除、未知结果不重发、已提交写入次数为 1，并完成原浏览器后续步骤。

### TC018 对照

首轮完整范围的 TC018 通过。修正树重新执行整组来源测试时，第一次冻结工程基线的真实 HTTP 请求超过测试客户端 15 秒，方法在 EngineeringRebaseFrozenPostgreSqlTests.cs 第 69 行退出。该次记录失败。基线在自己的原提交及独立 PostgreSQL 夹具中只对照一次，结果为 Failed，判定为 PRE_EXISTING。逐树耗时、错误栈位置及三个 TRX 的摘要见 tc018-comparison.json。

## 原 AC 逐项接续

156 项中基线已验 44 项，本卡实测新增 26 项，其余 86 项列到具体出口。表中“本卡实测”引用前述专业组合与页面用例；此处仅记录本地验证，采纳由总控复核。

| 原编号 | 原场景及预期 | 状态 | 实际证据或缺少的验证 | 未完成接续 |
|---|---|---|---|---|
| AC-GL-01 | 空白页面首次打开新增。独立Options/父选项取得合法Scope与scheme，不能依赖付款页先打开 | 基线已验 | WP11-01。从科目菜单首次打开，真实 Options 返回现选法人、账套和 CN-GAAP；新增表单自己读取父项。 | — |
| AC-GL-02 | 创建标准科目草稿。全部14旧字段有保留/衍生/专用动作映射，Root先SUSPENDED | 基线已验 | WP11-01。十五个 HTTP 属性中一个为旧行 Id，其余十四个旧字段均有原值和映射。新根暂停，待核币种保持空值。 | — |
| AC-GL-03 | 同Scope同Code第二个不同内容创建。CODE_CONFLICT，原Root不变 | 基线已验 | WP11-01。同一账套规范化后相同编码的第二次创建为 CODE_CONFLICT，原科目保持。 | — |
| AC-GL-04 | 跨法人/账套同Code但无当前Scope证明。LEDGER_CONTEXT_UNPROVEN，不落错误法人；合法各Scope唯一域独立 | 基线已验 | WP11-01。两个可信法人及账套各自成功使用同一编码，跨主体上下文、缺上下文及跨账套对象均为 404。 | — |
| AC-GL-05 | 父为自身或构成环。PARENT_CYCLE且零图写 | 基线已验 | WP11-01。自指草稿和两条已发布上级关系构成的环均为 PARENT_CYCLE。 | — |
| AC-GL-06 | 有效区间中途父从GROUP变POSTABLE。整区间扫描拒CHILD_INTERVAL_CONFLICT，非只验fromDate | 基线已验 | WP11-01。上级在有效期中途由 GROUP 改为 POSTABLE，预览拒 CHILD_INTERVAL_CONFLICT。 | — |
| AC-GL-07 | 父链超过32层。DEPENDENCY_LIMIT，不能截断尾部当合法 | 基线已验 | WP11-01。真实发布父链 32 层并读取推导层级；第 33 层发布预览返回 DEPENDENCY_LIMIT。 | — |
| AC-GL-08 | 同scheme/role已有有效其他Root。完整域预览不可应用ROLE_INTERVAL_CONFLICT | 基线已验 | WP11-01。相邻半开期间允许角色继任，重叠期间拒 ROLE_INTERVAL_CONFLICT，暂停仍占用该角色期间。 | — |
| AC-GL-09 | 自动Role查0项或多项。分别NOT_CONFIGURED/UNPROVEN，无首资产兜底 | 基线已验 | WP11-01。角色查零项返回 NOT_CONFIGURED；故障投影多项返回 UNPROVEN，均不选第一科目。 | — |
| AC-GL-10 | 非POSTABLE新采用。拒绝，不能直接记GROUP | 未完整运行 | 须接入真实总账消费与原回执。 | WP11-04 |
| AC-GL-11 | 控制科目手工采用。拒绝；自动采用还须注册subledger匹配 | 未完整运行 | 须接入真实总账消费与原回执。 | WP11-04 |
| AC-GL-12 | RequirePartner=true但只有非空字符串。缺真实BP资格拒绝，不造UseReceipt | 未完整运行 | WP11-01 已证单凭非空伙伴串拒绝。本卡提供原件精确查验和持锁门。正式科目消费的 BP UseReceipt 和业务效果归 WP11-04。 | WP11-04 |
| AC-GL-13 | SINGLE币种不同或BASE_ONLY不合本位币。CURRENCY_MISMATCH，不能将null补JPY | 基线已验 | WP11-01。单一 USD 不接受 CNY，本位币 CNY 不接受 JPY；符合明确 USD 的读取仅为时点观察。 | — |
| AC-GL-14 | 专业批准contra-account组合。只按精确批准组合，不硬编码Type天然方向 | 基线已验 | WP11-01。独立专业人员对准同一 Version 及有效区间批准资产类贷方备抵科目，正式发布保持贷方。 | — |
| AC-GL-15 | 模板含缺父/重复code/无权字段。全批零草稿，不创建一半 | 基线已验 | WP11-01。缺上级、重复编码、超过深度及字段只读均整批拒绝，根数和 Scope 修订保持。 | — |
| AC-GL-16 | 模板preview成功后Scope变。FM20拒STALE，不直接导入active | 基线已验 | WP11-01。预览后同账套新增草稿，旧预览应用返回 STALE，合法导入只创建暂停草稿。 | — |
| AC-GL-17 | 停用后新GL普通采用。DENIED；原GL07Receipt不变 | 未完整运行 | 须接入真实总账消费与原回执。 | WP11-04 |
| AC-GL-18 | 历史红冲引用停用科目。只回准确HISTORY_ONLY，FIN-GL独立更正守卫 | 未完整运行 | 须接入真实总账消费与原回执。 | WP11-04 |
| AC-TX-01 | 新建税码表单。不默认Rate/Direction/Recoverable/法域，显式专业选择 | 本卡实测 | 页面初始须选择专业政策；无选择不能保存，选择后请求携完整字段。 | — |
| AC-TX-02 | 比例0.100000。存六位字符串，显示10%，不存百分整数10 | 本卡实测 | 数据库发布文本为 0.100000，页面显示 10%；AP 按比例计实际税额。 | — |
| AC-TX-03 | 负率/科学计数/超decimal(9,6)。INVALID_INPUT，不静默截断四舍五入 | 本卡实测 | 负率、指数、千位整数、七位小数和前置空白均收 INVALID_INPUT。 | — |
| AC-TX-04 | 税码Direction=0或缺失。封闭枚举拒绝，不按采购页面猜INPUT | 本卡实测 | 字符串 0 拒绝；缺方向的 JSON 也被 HTTP 拒绝。 | — |
| AC-TX-05 | OUTPUT可抵扣true。组合拒绝，输入税设置不移作销项 | 本卡实测 | OUTPUT 加可抵扣以及 INPUT 带销项用途均拒绝。 | — |
| AC-TX-06 | 政策不含率或适用组合。不得批准/发布；技术精度域不等职业许可 | 本卡实测 | 先送审再撤销税政策，独立批准失败；批准并生成预览后再撤销，准确预览发布也失败。恢复政策后重新预览成功。 | — |
| AC-TX-07 | 明确有证0率。可选合法零税版本，区别未配置/未知 | 本卡实测 | 真实 AR 用当前有证的 0.000000 建票，原税额为 0.00；无政策时送审失败。 | — |
| AC-TX-08 | TaxId不存在。拒MASTER_NOT_CONFIGURED_NO_ZERO_FALLBACK | 本卡实测 | AR 提交不存在的准确税根返回 MASTER_NOT_CONFIGURED_NO_ZERO_FALLBACK。 | — |
| AC-TX-09 | 新AP用途与方向/法域不匹配。拒准确字段，不自动换税码 | 本卡实测 | 对正确 INPUT 提交错法域 AP，以及对已发布 OUTPUT 提交 AP，两者都在发票入口得到 TAX_USE_DENIED。 | — |
| AC-TX-10 | 更改Rate后有限区间发布。完整时间线左旧/中新/右旧三段 | 本卡实测 | 发布 0.200000 的限期后继，断言三段投影、准确原引用并读取中段与后段。 | — |
| AC-TX-11 | 查询替换结束后的日期。回原v1而非MAX(sequence) | 本卡实测 | 替换结束日按半开区间读取 v1，有限后继未覆盖右侧。 | — |
| AC-TX-12 | 新版本发布后旧AP/PO原金额。原Owner结果/原税率Ref保持，不由FM重算 | 未完整运行 | 已验 AP 税冻结、同键重读与旧采购缺版本拒绝；须对账已存在采购单的准确原税依据与金额。 | WP11-04 |
| AC-TX-13 | 政策撤销或读取离线。当前DENY/UNKNOWN，不能把缺项归零 | 本卡实测 | 撤销准确税政策后原查询收 TAX_POLICY_UNPROVEN。 | — |
| AC-TX-14 | includeInactive=false列表后用停用Id直调。仍最终拒绝，UI过滤不代守卫 | 本卡实测 | 暂停后持准确原 ID 再开 AR 被拒；先前票据的原结果仍按当前披露权读取。 | — |
| AC-BK-01 | 把旧BankAccount当供应商受益资料。明确NOT_THIS_KIND，保自身GlAccountId语义 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-02 | 供应商银行请求含GlAccountId。封闭DTO拒UNKNOWN_FIELD，不生成资金映射 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-03 | Root供应商与实际Payee不同。完整Supplier→AP→Schedule→Payee链精确成立 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-04 | 只有SupplierId但真实链终点不同。BP_PAYEE_CHAIN_MISMATCH | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-05 | 新Secret首次保存。只生成未核验草稿，验证列表空 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-06 | 原Owner核验已保存Secret承诺。KEEP附准确证据新v2，然后送审，不含未来Ref循环 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-07 | REPLACE新银行号还带旧verificationRef。清空核验并阻发布，旧核验不能挪用 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-08 | 同masked值但SecretRef不同。按真实秘密承诺/版本比较，不认同账户 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-09 | 审批人无secret.reveal。不能盲审BANK_REVIEW_DISCLOSURE_REQUIRED | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-10 | 人类普通历史/详情读取。SecretRef/承诺/核验证据按当前字段权REDACTED | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-11 | 无揭示权调用Reveal。WITHHELD，无原账号响应 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-12 | 有揭示权但RevealAudit存储失败。不披露明文，no-store响应不降级 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-13 | KEEP而界面值masked/null。保原Secret，不写空，不将mask当帐号 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-14 | LOCAL无规则或IBAN校验失败。可保未完草稿，不能送审；格式正确不等归属 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-15 | 非本册RECEIPT_BANK/CREDIT_MASTER。去准确Owner或UNPROVEN，不授新维护权 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-16 | BP冻结请求缺可信boundBpId。UNPROVEN，不增加body字段猜主体 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-17 | BP NEW_TRADE基础银行引用。当前完整字段返回，非PaymentAuthorization | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-18 | 银行当前启用但实际付款尚未发生。UseReceipt.isPaymentAuthorization=false；本册不发转款 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-19 | 专业银行核验撤销。当前新采用拒；历史版本和原付款准备不改 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-BK-20 | 银行Root试图换supplierBpId。稳定身份拒，必要另新Root，不覆盖历史 | 未完整运行 | 需供应商受益银行所有者的实际请求与原件。 | WP11-03 |
| AC-CC-01 | 成本中心空白页新建。有独立Options/字段/父及源选择，不拿Budget lookup冒维护 | 本卡实测 | 独立账套及三类来源选项、父选项、设备来源选择，由 HTTP 与组件组合覆盖。 | — |
| AC-CC-02 | Type默认0或错误值。枚举拒，保原值于Legacy历史 | 本卡实测 | 用类型 0 创建专业中心被拒，旧表中 0 与裸设备串可按原值读回。 | — |
| AC-CC-03 | Machine中心无真实MachineRef。草稿未证，不能批准/发布/新采用 | 本卡实测 | 无来源设备可存为草稿，送审收 CENTER_SOURCE_UNPROVEN。 | — |
| AC-CC-04 | Department无OrganizationRef或Process无ProcessRef。缺对应Owner身份阻有效采用，不模糊名称匹配 | 本卡实测 | 部门及工序各缺准确来源时送审拒绝；完整组织、工艺版本与 occurrence 经真实源读取。 | — |
| AC-CC-05 | 跨Scope/自指/环父链。拒绝，不挂外法人中心 | 本卡实测 | 在另一法人账套建立同类型真实根，当前账套引用被拒；自指和未发布父子构成的间接环均返回 PARENT_CYCLE。 | — |
| AC-CC-06 | Machine节点新增子中心。类型结构拒绝 | 本卡实测 | 设备中心下新增部门的发布预览收 CHILD_INTERVAL_CONFLICT。 | — |
| AC-CC-07 | 同Machine两个Root有效区间重叠。MACHINE_INTERVAL_CONFLICT，完整候选不可应用 | 本卡实测 | 同设备重叠中心不能发布；左右端相接另一个根可发布。 | — |
| AC-CC-08 | 显式CostCenterId。与Machine推导同样最终当前核验 | 本卡实测 | 显式中心与按设备推导均执行唯一域；注入两段后两条路同拒。 | — |
| AC-CC-09 | Machine来源离线/不完整。UNPROVEN，不用缓存active或first行 | 本卡实测 | 撤销设备来源登记后，显式选择收 CENTER_SOURCE_UNPROVEN；恢复后重新核读。 | — |
| AC-CC-10 | Budget导入按Code存在但停用。新采用拒，不自动清成null维度 | 本卡实测 | 真实 XLSX 导入预览报致命错误、确认拒绝，已存预算桶 ID 和行版本保持。 | — |
| AC-CC-11 | 暂停父中心。子新采用循父链拒；旧成本结果仍可读 | 未完整运行 | 暂停父中心已阻断子选择；待真实成本消费者读取历史结果。 | WP11-04 |
| AC-CC-12 | 恢复中心但机器已有冲突。必须重核当前完整唯一域，旧Decision不能覆盖新冲突 | 本卡实测 | 恢复前注入区间冲突；准确独立决定仍被 MACHINE_INTERVAL_CONFLICT 拒绝。 | — |
| AC-CC-13 | 退休中心。关闭未来投影不删原Role/Use历史；原Owner更正另处理 | 未完整运行 | 退休、相邻接替和按旧 Proposal 读取已验；须接原 Owner 的 Role、Use 与历史更正。 | WP11-04 |
| AC-CC-14 | 旧LinkMachineId只有裸串。标UNPROVEN，不自动合成Owner/version/digest | 本卡实测 | 旧 LinkMachineId 与旧枚举可按原值读回，只返回 LEGACY_UNPROVEN。 | — |
| AC-EV-01 | DRAFT修订。新Version/ProposalRevision，旧body/hash不变 | 基线已验 | WP11-01。修改草稿形成新 Version 与 ProposalRevision，旧 Version 的 body 摘要保持。 | — |
| AC-EV-02 | SUBMITTED上直接改内容。拒绝，先撤回再开合法新草稿 | 基线已验 | WP11-01。已送审原内容不可修改，撤回后通过新 Proposal 继续。 | — |
| AC-EV-03 | 已RELEASED开后继。OPEN_SUCCESSOR新ProposalId，旧终态不改 | 基线已验 | WP11-01。已发布根打开后继取得不同 ProposalId，旧提案与版本仍可精确读取。 | — |
| AC-EV-04 | 两个并发OPEN_SUCCESSOR。Scope X+ActiveProposalCAS至多一成功 | 基线已验 | WP11-01。双宿主从同一头提交后继，仅一笔成功，另一笔 STALE。 | — |
| AC-EV-05 | maker同真实principal批准自己内容。MAKER_CANNOT_REVIEW，即使拥有review动作权 | 基线已验 | WP11-01。制作人具备复核 IAM 和专业资格，仍收到 MAKER_CANNOT_REVIEW。 | — |
| AC-EV-06 | 审批后内容变或撤回后旧审批晚到。精确subject/revision拒STALE，无恢复APPROVED | 基线已验 | WP11-01。撤回后带旧头的审批返回 STALE，历史主体保持。 | — |
| AC-EV-07 | 只批准未发布。Root仍不可新采用 | 基线已验 | WP11-01。独立复核批准后页面仍显示暂停，当前业务日无有效版本。 | — |
| AC-EV-08 | 首次合法发布。Release/完整Timeline/Root启用/Command同commit | 基线已验 | WP11-01。首次合法发布同时落发布、时间线、当前控制、原回执、审计及 Outbox；注入最后一步失败时整组回滚。 | — |
| AC-EV-09 | 替换区间零长度/逆序/过去日期。拒绝；日期边界按ledger业务日 | 基线已验 | WP11-01。区间长度为零及开始日期早于账套业务日均拒 INVALID_EFFECTIVE_INTERVAL。 | — |
| AC-EV-10 | 有限区间替换。旧余段保留、无重叠；to排除 | 基线已验 | WP11-01。有限期后继生成左旧、中新、右旧三段；段边界和原 Version 引用经逐项断言。 | — |
| AC-EV-11 | 空洞日期。NO_EFFECTIVE_VERSION，不填最新版本 | 基线已验 | WP11-01。未来起日之前返回 NO_EFFECTIVE_VERSION，当前观察不回最高版本。 | — |
| AC-EV-12 | 发布预览后头/来源/日期变。STALE，真实新preview后才能新意图 | 基线已验 | WP11-01。原预览在专业依据、Scope 修订或账套业务日变化后均返回 STALE。 | — |
| AC-EV-13 | 同preview换新command。PREVIEW_ALREADY_USED，不能重复Release | 基线已验 | WP11-01。两宿主、同复核人、两个操作键消费同一预览，状态组合 200/409，失败为 PREVIEW_ALREADY_USED。 | — |
| AC-EV-14 | 暂停与新采用，暂停先X。新采用DENIED，零UseReceipt | 未完整运行 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-15 | 采用先S并提交，再暂停。真实原Receipt保留，后续新effect仍拒 | 未完整运行 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-16 | 相同useKey原成功重放。回原Receipt，不受新写能力重判 | 未完整运行 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-17 | 同useKey不同payload或换useKey同effect。冲突；不生第二个效果采用 | 未完整运行 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-18 | consumer只有共用DbContext没有外层DBTx。OWNER_PARTICIPANT_UNPROVEN | 未完整运行 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-19 | 真实消费者外层Uow。Intent先存→Use→最终结果→单commit；失败全回滚 | 未完整运行 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-20 | 恢复采用原首次审批而非RESTORE Decision。拒绝，不直接IsActive=true | 基线已验 | WP11-01。暂停状态拿首次 APPROVE Decision 恢复，返回 RESTORE_DECISION_REQUIRED。 | — |
| AC-EV-21 | 合法RESTORE Decision匹配当前Timeline/Control。恢复推进control/scope，原Release不改 | 基线已验 | WP11-01。对准确当前时间线单独批准恢复，启用时推进控制与 Scope，历史发布保持。 | — |
| AC-EV-22 | 退休后恢复。终态拒绝，不重用旧Root/code | 基线已验 | WP11-01。退休不可逆，持原恢复批准仍为 ROOT_RETIRED。 | — |
| AC-EV-23 | 专业服务离线时紧急暂停。可按当前IAM/Scope成功，专业服务不阻紧急阻用 | 基线已验 | WP11-01。将模拟专业源设为离线后，紧急暂停成功，原 Release 不变，依赖职业源的恢复审批仍拒绝。 | — |
| AC-EV-24 | 原命令提交成功但响应丢失。OUTCOME_UNKNOWN后原键查真实Receipt | 基线已验 | WP11-01。Chrome 截获真实成功提交的回包并断线，刷新用原键回读逐字段相等；发布写只发一次。 | — |
| AC-EV-25 | 有历史读权而无release权查原命令。安全回原，不重执新release | 基线已验 | WP11-01。撤销 release 保留历史读权，原操作回执逐字段相等并无第二次发布。 | — |
| AC-EV-26 | 当前历史披露权也撤销。RECEIPT_WITHHELD，原Receipt未删除 | 基线已验 | WP11-01。撤销历史动作和单独遮罩字段均返回 RECEIPT_WITHHELD，数据库保留原回执。 | — |
| AC-EV-27 | 查询NOT_OBSERVED。不是永久无效果，只原键/原body恢复 | 基线已验 | WP11-01。查询 NOT_OBSERVED 明确不证明永久零效果；故障解除后按原键原内容重试成功。 | — |
| AC-EV-28 | Q1旧allow迟于Q2新UNKNOWN。generation/head/frontier拒安装，仅history | 未完整运行 | 缺持久查询 worker、源 cut 与重启次序。 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| AC-EV-29 | 页面刷新或worker重启。持久QueryHead仍UNKNOWN；旧epoch不写当前 | 未完整运行 | 缺持久查询 worker、源 cut 与重启次序。 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| AC-EV-30 | 真正新当前源cut恢复。新readKey、完整Owner集合、rev3后ALLOW；不复用旧cut | 未完整运行 | 缺持久查询 worker、源 cut 与重启次序。 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| AC-SEC-01 | 客户端传Tenant/Creator/Id/审批状态。封闭DTO拒，多租户来源可信Context | 未完整运行 | 三类资料使用闭集请求，待银行种类的闭集请求。 | WP11-03 |
| AC-SEC-02 | 相同Code冲突目标隐藏。安全DUPLICATE_REQUIRES_AUTHORIZED_REVIEW不泄root/name | 未完整运行 | 需隐秘银行根与重复建根者的可见性边界。 | WP11-03 |
| AC-SEC-03 | 无权银行字段显示。REDACTED不同于EMPTY，不回写clear | 未完整运行 | 需秘密字段无权、空值与清除三种状态。 | WP11-03 |
| AC-SEC-04 | 历史安全locator读取。当前字段权限仍生效，遮罩响应无原ref/hash | 未完整运行 | 需银行安全定位及撤权后的原字段裁剪。 | WP11-03 |
| AC-SEC-05 | 原Role/代码索引与新Scope不同。准确LegacyAdapter带Scope，不跨ledger FirstOrDefault | 未完整运行 | 需旧资料适配器核对准确账套、角色与原件。 | WP11-04 |
| AC-SEC-06 | 导出完整固定有权集合。完整manifest与稳定排序，max10000，不反射实体 | 未完整运行 | 需正式导出会话逐页验权、快照及清单。 EX01 以 SUPPLIER_BANK 和 maskedAccount 启动，此银行导出会话贯穿 EX02/EX03。 | WP11-03 |
| AC-SEC-07 | 导出银行数据。只masked，CSV公式转义不改内部原值 | 未完整运行 | 需银行真实掩码、CSV 与表格公式值。 | WP11-03 |
| AC-SEC-08 | 导出时当前撤权。后续/重复page拒且无body | 未完整运行 | 需正式导出会话逐页验权、快照及清单。 EX01 以 SUPPLIER_BANK 和 maskedAccount 启动，此银行导出会话贯穿 EX02/EX03。 | WP11-03 |
| AC-SEC-09 | 导出snapshot水位变化。STALE，显式新start，不混两个快照 | 未完整运行 | 需正式导出会话逐页验权、快照及清单。 原规范第 316 行规定 FM22 的水位和重开行为。在 WP11-03 受控银行导出的同一快照会话验 stale 与显式新 start。 | WP11-03 |
| AC-SEC-10 | BP一次批量漏项/重复/混Scope。整体UNPROVEN/拒，不虚构guardRevision | 未完整运行 | 重复/缺项被拒绝，其他账套查不到来源，部分批次无 guardRevision。FM27 精确批量请求和完整银行消费归 WP11-03。 | WP11-03 |
| AC-SEC-11 | REAL收到DEMO Secret或Owner证明。模式/路由拒绝，演示证据不能上生产 | 未完整运行 | 待检银行实际 Secret 及跨模式请求。 | WP11-03 |
| AC-SEC-12 | 签名/hash存在但源Owner不可解析。UNPROVEN，不把摘要当信任/专业批准 | 未完整运行 | 本卡已核准确来源与撤销；待银行外域不可解析场景。 | WP11-03 |
| AC-LEG-01 | 旧四表全部自有/共同字段。33+6项逐字段保留/适配/历史处置有据 | 未完整运行 | 已保留税码和中心的旧字段；需合并银行旧原件及正式绑定逐字段证明。 | WP11-03、WP11-04 |
| AC-LEG-02 | 旧Tenant继承与过时注释冲突。以真实BaseTenantEntity/EF为准，不能说没有Tenant | 未完整运行 | 已保留税码和中心的旧字段；需合并银行旧原件及正式绑定逐字段证明。 | WP11-03、WP11-04 |
| AC-LEG-03 | 缺旧法人/账套/日期。UNPROVEN，保原原值，不补默认地区/JPY/批准 | 未完整运行 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-04 | 旧本方账户与供应商账户。不混Owner/身份；LG01不能Binding新供应商 | 未完整运行 | 需银行准确区分本方账户与供应商受益账户。 | WP11-03 |
| AC-LEG-05 | 旧GL seed/import仍能直接写。O-FM-03不闭合，只阻相应真实开启 | 基线已验 | WP11-01。已登记版本账套的旧 import/create/update/deactivate 均为 409，SQL 写被约束拒绝，两种 seed 保留旧原件和已发布版本。 | — |
| AC-LEG-06 | 旧AP/AR未知税回零路径。消费适配未证，不能声称新守卫已部署 | 未完整运行 | 本轮 AP/AR 拒绝未知税且冻结实际税；正式消费者切换和逐入口采用仍待验。 | WP11-04 |
| AC-LEG-07 | 旧Payment/AP内层已保存。需要真实外层事务证明，不凭DbContext假原子 | 未完整运行 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-08 | 旧Reverse直接Posted。历史更正采用单列，不能声称全部writer已接门 | 未完整运行 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-09 | 旧报表读当前Type/NormalSide。标历史适配未证，缺版本不跳过异常行 | 未完整运行 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-10 | Legacy snapshot检查后原行变化。FM25原row/hash复核拒STALE，零绑定 | 未完整运行 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-11 | Legacy绑定无单writer/Scope证明。ADOPTION_GATE_UNPROVEN，不推历史专业批准 | 未完整运行 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-12 | 本候选静态检查与分数。业务全部NOT_RUN；作者无自PASS/接受/Main增量 | 未完整运行 | 需独立复核者对原评分、原静态示例及正式采用分别确认。 独立复核 R3 原候选评分和静态示例的 NOT_RUN，保留作者、接受与远端采用的区别。WP14-10 开工前要求原验收已通过。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| AC-R1-01 | 保存后无Release草稿刷新。FM28返回真实ProposalId/revision/控制头，不从SourceRef猜 | 未完整运行 | 需银行草稿、准确历史或 FM26R、FM27 的完整业务回执。 | WP11-03 |
| AC-R1-02 | 独立Reviewer新会话。FM03真实RootId→FM28→准确FM08 | 基线已验 | WP11-01。另一个真实浏览器会话按列表读取 RootId，再读真实提案状态，审批准确原提案。 | — |
| AC-R1-03 | 历史Proposal准确选中与撤权。完整历史revision可选；无权WITHHELD无摘要 | 未完整运行 | 需银行草稿、准确历史或 FM26R、FM27 的完整业务回执。 | WP11-03 |
| AC-R1-04 | BP 2^53相邻合法版本。原字符串无损比较；不转number | 基线已验 | WP11-65。实际 Main 返回 2^53−1、2^53 和 2^53+1 三个相邻 BP 版本字符串，与各自持久版本精确一致。 | — |
| AC-R1-05 | BP Int64最大版本及越界。max合法，max+1/前导零/数字JSON拒 | 基线已验 | WP11-65。Int64 最大值原字节往返。实际查询拒绝前导零、负数、零、指数和 max+1，声明为字符串的应用 DTO 拒绝 JSON 数字。 | — |
| AC-R1-06 | 持久FinanceLink全新会话无key。原五字段+可信BP上下文恢复真实绑定 | 未完整运行 | 已保存的五字段由 Main 内部桥及独立新会话恢复。FM26R 发放新键的全链归 WP11-03。 | WP11-03 |
| AC-R1-07 | 旧key过期。FM27拒旧key；新FM26R新key不更新BP | 未完整运行 | 本卡证实过期账套上下文拒绝。银行短期 key 的过期和重签归 FM26R/FM27，WP11-03。 | WP11-03 |
| AC-R1-08 | 另一Actor恢复及错误主体。按新Actor授权重建；错误主体WRONG_SUBJECT | 未完整运行 | 新 Actor 使用自身账套上下文，旧 token 拒绝，错伙伴来源拒绝。FM26R 新键与精确 `WRONG_SUBJECT` 回执归 WP11-03。 | WP11-03 |
| AC-R1-09 | 恢复时撤权/原件失证/Owner离线。安全NOT_AUTHORIZED/UNPROVEN，不造enabled | 未完整运行 | 补证字段撤权、摘要不匹配与来源离线失败关闭。完整 FM26R 的错误和新 key 状态归 WP11-03。 | WP11-03 |
| AC-R1-10 | 持久Link后真实后继发布。精确旧Ref保真、enabled=false，不自动升级 | 未完整运行 | 后继模拟发布后仍返回旧版本，`enabled=false`。实际科目之外的正式银行后继发布、FM26R 重签与 FM27 拒采用归 WP11-03。 | WP11-03 |
| AC-R1-11 | 专业批准activate=false。首次发布仍SUSPENDED；改true不复用批准 | 基线已验 | WP11-01。旧原件映射后通过独立复核并首次发布，activate=false 保持暂停；恢复走独立决定。 改变启用位推进 ProposalRevision，拿 false 决定预览 true 返回 ACTIVATION_SUBJECT_MISMATCH。 | — |
| AC-R1-12 | 有历史暂停Root伪首次启用。INITIAL_ENABLE_NOT_FIRST_RELEASE；需要RESTORE | 基线已验 | WP11-01。有发布时间线的暂停根申报首次启用，返回 INITIAL_ENABLE_NOT_FIRST_RELEASE。 | — |
| AC-R1-13 | 同Owner/id/version两正文。不可变身份唯一拒冲突，TX后继独立ProposalId | 本卡实测 | WP11-01 既证同版本正文不可变；本卡发布税后继取得不同 ProposalId，原 AP 仍引用旧版本。 | — |
| AC-R1-14 | cut后安装前外域撤销。安装仅时点观察，不宣称当前许可 | 未完整运行 | 需跨域变更与查询工作者的持久观察次序。 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。外域实测可向 WP14-08 取证，查询产品归银行 Owner。 | WP11-03 |
| AC-R1-15 | 安装后返回前外域再次撤销。OBSERVED_AS_OF且currentEligibility=UNPROVEN | 未完整运行 | 需跨域变更与查询工作者的持久观察次序。 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。外域实测可向 WP14-08 取证，查询产品归银行 Owner。 | WP11-03 |
| AC-R1-16 | 来源离线历史重读。只原时点观察，TTL/通知不代当前证明 | 未完整运行 | 需跨域变更与查询工作者的持久观察次序。 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。外域实测可向 WP14-08 取证，查询产品归银行 Owner。 | WP11-03 |
| AC-R1-17 | Query worker与页面Actor不同。持久ownerActor仍准确，worker接管不换槽 | 未完整运行 | 需跨域变更与查询工作者的持久观察次序。 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| AC-R1-18 | 机器中心完整依赖。父Organization与Machine门均保持到外层commit | 未完整运行 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-19 | 完整资源计划缺Machine门。实给缺门proof拒，零UseReceipt | 未完整运行 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-20 | 普通布尔字段隐藏。无原Version及间接摘要，两候选无法验证 | 未完整运行 | 需对原定位器、权限裁剪、间接摘要或多入口建立独立观察。 核 GL 布尔字段隐藏后的候选不可区分性。WP11-03 仅覆盖银行披露，WP11-04 的消费回执未覆盖 FM03/FM04 普通读者。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| AC-R1-21 | 嵌套SourceRef值字段隐藏。整字段REDACTED，不留下间接oracle | 未完整运行 | 需对原定位器、权限裁剪、间接摘要或多入口建立独立观察。 核中心机器 SourceRef 的递归遮罩。WP11-03 仅覆盖银行披露，WP11-04 的消费回执未覆盖 FM03/FM04 普通读者。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| AC-R1-22 | 字段撤权后的命令与历史。原成功保真，公开回WITHHELD/NOT_VISIBLE无原摘要 | 未完整运行 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-23 | locator错root/Actor/Scope。统一NOT_FOUND_OR_NOT_VISIBLE不泄存在 | 未完整运行 | 需对原定位器、权限裁剪、间接摘要或多入口建立独立观察。 核精确版本定位在错根、跨账套和跨主体时的统一响应。WP11-03 仅覆盖银行披露，WP11-04 的消费回执未覆盖 FM03/FM04 普通读者。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| AC-R1-24 | Legacy/Query/Export安全定位。安全随机locator，无原快照/策略摘要 | 未完整运行 | 需对原定位器、权限裁剪、间接摘要或多入口建立独立观察。 原定位列 LG01（Fin_BankAccount 旧原件）及 Q09、EX01、EX02（银行查询和导出）。分别由旧资料绑定与受控银行读取验证随机定位和摘要隐藏。 | WP11-03、WP11-04 |
| AC-R1-25 | 真实Owner意图同Uow暂存读取。完整subject/ref/registration/uow proof后才采用 | 未完整运行 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-26 | 同intent Ref换日/币种/items。逐字subject不匹配拒，不靠Master各自合法 | 未完整运行 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-27 | 别的事务或只有同DbContext。UNPROVEN，不假称同MainUow | 未完整运行 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-28 | 最后消费者实际结果。同intent/subjectDigest/uowId/Receipt唯一commit | 未完整运行 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-29 | 原成功重放和新的业务效果。原Receipt不变，新效果须新精确intent和当前门 | 未完整运行 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-30 | 领域负例先有准确Owner意图。缺税/错Payee/缺源不能借不匹配旧intent造结果 | 未完整运行 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R2-01 | FM28有无时间线。timelineRef/Body/expectedRevision同次一致，null三者成组 | 基线已验 | WP11-01。首发前时间线引用、正文和修订均为空；有发布时正文与引用来自同一次准确读取。 | — |
| AC-R2-02 | 暂停后仍暂停发布后继。新Timeline2、Control仍暂停、旧暂停Receipt保Timeline1 | 基线已验 | WP11-01。暂停时发布后继仍暂停；暂停回执按原键返回旧 r1 引用，当前为 r2。 | — |
| AC-R2-03 | 另一Reviewer准备恢复。实际列表→FM28当前Ref→RESTORE Subject，无私有原件前驱 | 基线已验 | WP11-01。独立复核者由列表及工作流读取取当前时间线，单独批准恢复并由真实页面提交。 | — |
| AC-R2-04 | 拿旧暂停TimelineRef恢复。明确TIMELINE_SUBJECT_STALE，不猜当前id | 基线已验 | WP11-01。携旧时间线引用批准恢复，或持旧时间线决定恢复，均明确返回 TIMELINE_SUBJECT_STALE。 | — |
| AC-R2-05 | BP高位控制版本穿过银行预览。完整9007199254740993字符串及银行核验撤销控制6，从真实各Owner到Preview/Release/原键回执一致 | 未完整运行 | BP 提供者能传原 `9007199254740993` 字符串。银行核验撤销控制 6、真实 Preview/Release 及原键回执归 WP11-03。 | WP11-03 |
| AC-R2-06 | BP依赖观察极限及错误域。Int64 max合法，MAIN-BP number/超界/null成功观察拒 | 未完整运行 | BP 侧验证最大合法版本，并拒绝超界和数字。银行完整依赖观察字段、银行业务预览和实际 Owner 写入仍归 WP11-03。 | WP11-03 |

## 附录 C 具名场景

共 239 项，基线全断言已验 69 项。专业组合测试采用本地 SIMULATED 原件和真实 HTTP、数据库断言，未逐字段重放附录的所有原封套；其余 170 项分别列出所需原入口。

| 原编号 | 原场景及预期 | 状态 | 实际证据或缺少的验证 | 未完成接续 |
|---|---|---|---|---|
| GP01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP04 | FM08。不同真实principal复核；批准尚未生效。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完整运行 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GL01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL04 | FM08。不同真实principal复核；批准尚未生效。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 基线已验 | WP11-01 的同号原件。 | — |
| TX01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM01 的原输入与完整 OptionsResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM05 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM07 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM03 的原输入与完整 ListResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX04 | FM08。不同真实principal复核；批准尚未生效。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM08 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM09 的原输入与完整 ReleasePreviewResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM10 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BK01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK02W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK02R | FM06。先BK02保存Secret和空核验草稿；Owner核验准确承诺后，KEEP原Secret修订v2，消除创建输入依赖未来核验的循环。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK04 | FM08。不同真实principal复核；批准尚未生效。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| CD01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM01 的原输入与完整 OptionsResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CD02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM05 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CD3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CD03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM07 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CD3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM03 的原输入与完整 ListResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CD3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CD04 | FM08。不同真实principal复核；批准尚未生效。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM08 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CD3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CD05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM09 的原输入与完整 ReleasePreviewResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CD06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对部门中心 FM10 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM01 的原输入与完整 OptionsResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM05 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM07 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM03 的原输入与完整 ListResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC04 | FM08。不同真实principal复核；批准尚未生效。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM08 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM09 的原输入与完整 ReleasePreviewResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CC06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM10 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| GL07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| GL07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| GL07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| TX07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| TX07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| TX07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| BK07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| CC07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| CC07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| CC07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV01 | FM12。先前GL07已真实示例commit，停用保其原历史；本次X先于下一个新采用。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV02P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV02 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV03 | FM15。相同原useKey终态重放，原Receipt不改；当前停用不撤销历史，也不允许新effect。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV04 | FM18。历史更正引用不要求重新启用GL；更正审批和结果仍FIN-GL。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| TX08W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX08 | FM06。已RELEASED头仅允许OPEN_SUCCESSOR语义，创建新ProposalId而不修改已释放旧Proposal；具体路由分支见补充规则。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM06 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX9W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX09 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM07 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX9W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM03 的原输入与完整 ListResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX9W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX10 | FM08。不同真实principal复核；批准尚未生效。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM08 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX9W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX11 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM09 的原输入与完整 ReleasePreviewResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX12 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对税码 FM10 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| TX13 | FM04。有限替换后2026-11-02仍回v1；不按版本号最大取v2，不改TX07原采用。 | 未完整运行 | 已按本地业务日期验证有限期替换后的原版本，原 FM04 指定日期及逐字段输出待核对 逐字段核对税码 FM04 的原输入与完整 ReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。TX07 的历史采用由 WP11-04 对账，本行还须核 2026-11-02 的 FM04 读出。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| EV05WL | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 基线已验 | WP11-01 的同号原件。 | — |
| EV05W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| EV05 | FM08。恢复Decision精确绑定timeline和control，不借原首次发布批准。 | 基线已验 | WP11-01 的同号原件。 | — |
| EV06 | FM13。恢复不改原Version/Release/UseReceipt；Scope推进。 | 基线已验 | WP11-01 的同号原件。 | — |
| EV07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG01 | FM05。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 基线已验 | WP11-01 的同号原件。 | — |
| NG02P | REQUIRED_CONSUMER_INTENT_READ。准确Owner意图先核真，随后才对实际缺税/错Payee/缺Machine给领域拒绝。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG02 | FM15。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG03P | REQUIRED_CONSUMER_INTENT_READ。准确Owner意图先核真，随后才对实际缺税/错Payee/缺Machine给领域拒绝。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG03 | FM15。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG04P | REQUIRED_CONSUMER_INTENT_READ。准确Owner意图先核真，随后才对实际缺税/错Payee/缺Machine给领域拒绝。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG04 | FM15。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG05 | FM10。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 基线已验 | WP11-01 的同号原件。 | — |
| NG06 | FM08。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 基线已验 | WP11-01 的同号原件。 | — |
| RC01 | FM10。示例故障发生在同一BK06真实示例commit后的传输；不是重新执行BK06。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| RC02 | FM17。查询人只有原历史查询权、没有release权，安全回原Receipt，零新Release。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| RC03 | FM17。历史读权撤销时隐藏原体；不删除/篡改原回执。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| RC04 | FM17。未观察到不证明永久零效果；仅同原key/body重送，不能另造重复资料。 | 基线已验 | WP11-01 的同号原件。 | — |
| BP01 | FM26。准确选择先生成服务端完整key绑定，再被冻结BP request引用。 | 未完整运行 | 精确来源和当前主体已核；FM26 的银行选择、短期键及选择证据归 WP11-03。 | WP11-03 |
| BP02 | FM27。BP可信调用上下文boundBpId已匹配，先持FM门后BP门；只基础引用，不付款。 | 未完整运行 | 同一 Main 实际事务产生准确来源和持锁事实；正式 FM27 供应商来源与冻结请求格式验收归 WP11-03。 | WP11-03 |
| BP03 | FM27。相同原body缺可信boundBpId上下文时，不可猜主体，不扩冻结DTO。 | 未完整运行 | 错主体、缺可信作用域返回 `UNPROVEN`。FM27 的 `BOUND_BP_CONTEXT_UNPROVEN` 正式响应归 WP11-03。 | WP11-03 |
| BPR01 | REQUIRED_BP_FINANCE_LINK_READ。BP已合法持久的原五字段FinanceLink；全新会话无旧opaqueKey/localStorage。非递归adapter只读原link行，不扩冻结BP DTO。 | 基线已验 | WP11-65。独立 Main 持久链接读回主体、法人、`PAYMENT_BANK`、准确五字段、当前无损 BP 版本、UTC 读取时刻和实际模式。 | — |
| BPR02 | FM27。单独新会话晚于旧key expiry；完整key与FinanceLink不同，不要求BP存key。 | 未完整运行 | 过期账套 token 被拒绝。原 FM27 银行 key 的过期出口归 WP11-03。 | WP11-03 |
| BPR03 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 未完整运行 | 换人走原持久链接和当前授权。原 FM26R 新键和绑定回执归 WP11-03。 | WP11-03 |
| BPR04 | FM27。新Actor当前授权读原Link，准确K2只给对应主体/Actor；事务内重核后可以显示原银行引用。 | 未完整运行 | 新主体当前有权保留历史读和原版本；原 FM27 的新键、请求回显和银行属性归 WP11-03。 | WP11-03 |
| BPR05 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 未完整运行 | 错主体和错账套均无原件。FM26R 精确错误封套归 WP11-03。 | WP11-03 |
| BPR06 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 未完整运行 | 当前 field scope 撤权后原件隐藏。FM26R 拒绝新 key 的结果归 WP11-03。 | WP11-03 |
| BPR07 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 未完整运行 | 错摘要不选后继，不泄露原件。FM26R 的原定未证原因和无效绑定回执归 WP11-03。 | WP11-03 |
| BPR08W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已模拟后继来源供 BP 回读。银行 Workflow 读取真实 Proposal 和准确 Head 归 WP11-03。 | WP11-03 |
| BPR08 | FM06。真实新Proposal/Version，保旧Link准确v2，不自动升级。 | 未完整运行 | 模拟后继源下已证旧引用保真。FM06 真正 Proposal/Version 变更归 WP11-03。 | WP11-03 |
| BK20W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK20 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK20W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK20W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK21 | FM08。不同真实principal复核；批准尚未生效。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK20W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK22 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK23 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BPR09 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 未完整运行 | 已证后继不替换旧引用并返回不可采用。原 FM26R 重绑 key 归 WP11-03。 | WP11-03 |
| BPR10 | FM26R。Owner离线明确UNPROVEN，不能从持久原Ref猜当前主体仍有效。 | 未完整运行 | Main 财务读离线返回 `UNPROVEN`。FM26R 调用 BP 当前身份 Owner 失联的合同封套归 WP11-03。 | WP11-03 |
| BPR64-1 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number；文书边界，业务NOT_RUN。 | 基线已验 | WP11-65。精确 `9007199254740991` 小于相邻版本。 | — |
| BPR64-2 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number；文书边界，业务NOT_RUN。 | 基线已验 | WP11-65。精确 `9007199254740992` 小于 `9007199254740993`。 | — |
| BPR64-3 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number；文书边界，业务NOT_RUN。 | 基线已验 | WP11-65。精确 `9007199254740993` 大于前一版本。 | — |
| BPR64-4 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number；文书边界，业务NOT_RUN。 | 基线已验 | WP11-65。精确 `9223372036854775807` 原样相等。 | — |
| Q01 | FM21A。开始先持久增generation并当前UNKNOWN，不保旧allow作当前。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q01C | REQUIRED_CURRENT_SOURCE_CAPTURE。真正新的readKey捕获完整Owner当前cut；历史原件版本未改，cut单独记录当前读取。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q02 | FM21A。开始先持久增generation并当前UNKNOWN，不保旧allow作当前。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q02C | REQUIRED_CURRENT_SOURCE_CAPTURE。真正新的readKey捕获完整Owner当前cut；历史原件版本未改，cut单独记录当前读取。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q03 | INTERNAL_QUERY_APPLY。来源新撤销已知，但完整源集合重核尚未结束，当前保持UNKNOWN，不补为allow。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q04 | INTERNAL_QUERY_APPLY。Q1旧ALLOW晚到，不能覆盖Q2 UNKNOWN/新frontier；历史原响应保留。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q05 | FM21B。页面重开仍读持久UNKNOWN。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q06 | FM21A。开始先持久增generation并当前UNKNOWN，不保旧allow作当前。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q06R | INTERNAL_QUERY_TAKEOVER。真实持久Job CAS接管原query，epoch1→2且换claim；不靠叙述假定已换代。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q07 | INTERNAL_QUERY_APPLY。重启接管已令epoch2，epoch1即使generation正确也不能当前安装。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| Q07C | REQUIRED_CURRENT_SOURCE_CAPTURE。真正新的readKey捕获完整Owner当前cut；历史原件版本未改，cut单独记录当前读取。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| QR01 | REQUIRED_SOURCE_REVOCATION_OBSERVATION。外域rev4在真实cut捕获后、安装前提交；FM本地Scope未写，安装只能选择时点观察。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。外域实测可向 WP14-08 取证，查询产品归银行 Owner。 | WP11-03 |
| Q08 | INTERNAL_QUERY_APPLY。完整新rev3 cut可成为选中时点观察；随后来源rev4不改变这份历史，也不授当前资格。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| QR01B | REQUIRED_SOURCE_REVOCATION_OBSERVATION。另一外域控制revision在安装后/返回前发生，FM本地Scope仍不变。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。外域实测可向 WP14-08 取证，查询产品归银行 Owner。 | WP11-03 |
| Q09 | FM21B。只报告cut捕获时的历史观察，currentEligibility=UNPROVEN；响应时不冒称外域仍允许，FM15另走真实最终门。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。 | WP11-03 |
| IS01 | FM05。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 基线已验 | WP11-01 的同号原件。 | — |
| BK08 | FM16。无当前揭示权不返回原账号，原Version继续保存。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| GD01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 基线已验 | WP11-01 的同号原件。 | — |
| GD02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 基线已验 | WP11-01 的同号原件。 | — |
| GD3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| GD03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 基线已验 | WP11-01 的同号原件。 | — |
| GD3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 基线已验 | WP11-01 的同号原件。 | — |
| GD3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| GD04 | FM08。不同真实principal复核；批准尚未生效。 | 基线已验 | WP11-01 的同号原件。 | — |
| GD3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| GD05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 基线已验 | WP11-01 的同号原件。 | — |
| CM01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM01 的原输入与完整 OptionsResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM05 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM07 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM03 的原输入与完整 ListResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM04 | FM08。不同真实principal复核；批准尚未生效。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM08 的原输入与完整 CommandResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM28 的原输入与完整 WorkflowReadResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完整运行 | 已在本卡 PostgreSQL 发布链执行同类动作，待按原附录逐字段核对完整输出封套 逐字段核对设备中心 FM09 的原输入与完整 ReleasePreviewResult。WP11-03 维护银行，WP11-04 验消费采用。均不负责此专业版本出口。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| NG07 | FM06。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 基线已验 | WP11-01 的同号原件。 | — |
| BK09 | FM04。历史读取用安全VersionLocator及独立disclosureDecisionId；Secret原件/承诺/核验证据不对普通读者泄露。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| EX01 | FM22A。固定有权完整1行集合，不含明文账号；snapshot变化不得继续当新当前。 | 未完整运行 | 完整导出会话 EX01 以 SUPPLIER_BANK 和 maskedAccount 启动，此银行导出会话贯穿 EX02/EX03。 | WP11-03 |
| EX02 | FM22B。实际完整CSV页、BOM/CRLF、mask，历史下载不改原值。 | 未完整运行 | 完整导出会话 EX01 以 SUPPLIER_BANK 和 maskedAccount 启动，此银行导出会话贯穿 EX02/EX03。 | WP11-03 |
| EX03 | FM22B。重复页也按当前权限；撤权后没有body泄露。 | 未完整运行 | 完整导出会话 EX01 以 SUPPLIER_BANK 和 maskedAccount 启动，此银行导出会话贯穿 EX02/EX03。 | WP11-03 |
| LG01 | FM24。源账号原文受限保存，普通检查遮罩/无权字段不以null冒已空；不能把本方账户绑定供应商账户。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| WR01 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| WR02 | FM28。历史列表的真实ProposalId/revision可直接选中；EXACT不回当前另一Proposal，不授旧状态写。 | 基线已验 | WP11-01 的同号原件。 | — |
| WR03 | FM28。新会话撤权或字段被遮罩时不返回Proposal/Decision或可穷举原件摘要。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA02W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA02R | FM06。activate改变即ProposalRevision推进和既有批准清除；内容不变可复用Version，批准主体仍变。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA04 | FM08。不同真实principal复核；批准尚未生效。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA07 | FM09。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 基线已验 | WP11-01 的同号原件。 | — |
| KA08 | FM09。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 基线已验 | WP11-01 的同号原件。 | — |
| QR02 | FM21B。来源已rev5，只重披露SourceCut时点观察；currentEligibility恒UNPROVEN。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。外域实测可向 WP14-08 取证，查询产品归银行 Owner。 | WP11-03 |
| QR03 | FM21B。外域离线也只披露既有历史观察；不得补当前许可。 | 未完整运行 | 持久查询及外域观察 Q01/Q02/Q06 的输入为 SUPPLIER_BANK，本项属于同一银行资格查询的读取、撤销或恢复链。外域实测可向 WP14-08 取证，查询产品归银行 Owner。 | WP11-03 |
| IR01 | REQUIRED_CONSUMER_INTENT_READ。同一个已暂存Ref改变准确请求值，逐字subject比较拒绝；不能靠各Master本身合法放行。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR02 | REQUIRED_CONSUMER_INTENT_READ。同一个已暂存Ref改变准确请求值，逐字subject比较拒绝；不能靠各Master本身合法放行。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR03 | REQUIRED_CONSUMER_INTENT_READ。同一个已暂存Ref改变准确请求值，逐字subject比较拒绝；不能靠各Master本身合法放行。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR04 | REQUIRED_CONSUMER_INTENT_READ。即使databaseBinding字符串相同，同一DbContext/另一个事务不能读成同Uow暂存证明。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR05 | REQUIRED_CONSUMER_INTENT_READ。即使databaseBinding字符串相同，同一DbContext/另一个事务不能读成同Uow暂存证明。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR06 | REQUIRED_RESOURCE_PROOF_CHECK。完整计划包含Machine和父Organization；故意缺Machine门，不能产生正向UseReceipt。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| PR01 | FM04。布尔值遮罩同时不返回原Version/Root/Timeline/Control摘要；locator是独立随机映射，不能确认false/true候选。 | 未完整运行 | 跨入口的精确定位与字段裁剪 核普通 GL 读取同时隐藏布尔值及原版本、根、时间线摘要。WP11-03 仅覆盖银行披露，WP11-04 的消费回执未覆盖 FM03/FM04 普通读者。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| PR02 | DOCUMENT_HASH_ORACLE_CHECK。两个候选摘要都无法与人类响应任何源摘要比较；完整DEMO原件仅给设计审阅，不代表普通HTTP披露。 | 未完整运行 | 跨入口的精确定位与字段裁剪 用原两个 GL 候选逐字段核对普通读者响应。WP11-03 仅覆盖银行披露，WP11-04 的消费回执未覆盖 FM03/FM04 普通读者。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| PR03A | FM03。普通Reader从安全列表取得精确locator，再读字段投影。 | 未完整运行 | 跨入口的精确定位与字段裁剪 从中心列表取得授权的随机定位器。WP11-03 仅覆盖银行披露，WP11-04 的消费回执未覆盖 FM03/FM04 普通读者。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| PR03 | FM04。FieldValue内部SourceRef也受递归原件披露门，不把隐藏机器证据hash透传。 | 未完整运行 | 跨入口的精确定位与字段裁剪 通过中心定位器核对内嵌机器来源字段。WP11-03 仅覆盖银行披露，WP11-04 的消费回执未覆盖 FM03/FM04 普通读者。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| PR04 | FM17。仍有history权但requirePartner被遮罩，整份原CommandReceipt的hash/嵌套Ref也隐去；原持久Receipt不改。 | 基线已验 | WP11-01 的同号原件。 | — |
| PR05 | FM18。历史回执完整Ref闭包不具备当前披露权即安全整拒，不附原receiptRef。 | 未完整运行 | 原消费者外层意图、采用与结果 | WP11-04 |
| PR06 | FM04。错root/跨Scope/错Actor/随机token都统一不可见；不能只按VersionId忽略绑定。 | 未完整运行 | 跨入口的精确定位与字段裁剪 绑定 GL 的原定位器与请求根，逐一验证错误定位组合。WP11-03 仅覆盖银行披露，WP11-04 的消费回执未覆盖 FM03/FM04 普通读者。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| RS01 | FM12。新真实暂停；原暂停命令Receipt只保此时旧TimelineRef，后继发布不会改它。 | 基线已验 | WP11-01 的同号原件。 | — |
| RS02W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| RS02 | FM06。实际FM28前驱给全头；后继独立Proposal/Version，activate=false，不借发布恢复。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL30W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL30 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL30W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL30W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL31 | FM08。不同真实principal复核；批准尚未生效。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL30W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL32 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 基线已验 | WP11-01 的同号原件。 | — |
| GL33 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 基线已验 | WP11-01 的同号原件。 | — |
| RS03 | FM17。当前有权查询原暂停成功回执，仍然返回旧TimelineRef；不把历史回执改成新Timeline。 | 基线已验 | WP11-01 的同号原件。 | — |
| RS04L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 基线已验 | WP11-01 的同号原件。 | — |
| RS04 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 基线已验 | WP11-01 的同号原件。 | — |
| RS04S | FM08。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 基线已验 | WP11-01 的同号原件。 | — |
| RS05 | FM08。RESTORE Subject的timelineRef逐字来自另一Reviewer自己的FM28响应，不能使用fixture私有索引或旧暂停回执。 | 基线已验 | WP11-01 的同号原件。 | — |
| RS06 | FM13。真实新Timeline2、当前Control5及已批准RESTORE共同重核，控制6启用；旧Timeline/暂停回执仍保真。 | 基线已验 | WP11-01 的同号原件。 | — |
| BR01 | REQUIRED_BP_IDENTITY_READ。同一BP当前身份范围经过真实Owner只读桥给出合法大于2^53的控制版本字符串；节点/边原版本仍准确。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BR02 | REQUIRED_BANK_VERIFICATION_CURRENT。原有权专业Owner新事实恢复同一准确Secret/主体/币种核验；完整原件，演示仍不是真实银行核验。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BR03W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BR03 | FM06。实际FM28前驱给全头；后继独立Proposal/Version，activate=false，不借发布恢复。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK40W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK40 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK40W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK40W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK41 | FM08。不同真实principal复核；批准尚未生效。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK40W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK42 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BK43 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |
| BR04 | FM17。原成功发布回执仍精确指含高位BP控制版本的预览；没有转换、截断或省为null。 | 未完整运行 | 供应商银行、秘密或持久银行引用 | WP11-03 |

## 交付核对

累计有效时间以派工开工 2026-11-29 21:11:03 UTC 至交付核对 2026-11-30 00:22:13 UTC 连续计 11470 秒。DEV-2 从席位登记至该时刻 11385 秒。覆盖实现、定向开发、完整范围、主线对照、一次影响复验和清理。最终文档提交后的准确时刻、累计秒数见 handoff.json。

产品提交 a105cbc9108680c2369a4a39cd3e2b3fe4e0125c，树 1a1ecd540765e562049a22227f637aa2a6ae49b6。相对分歧点 cd1cb8649e03e8c50a6ce3c67c288159808b6d1d 集中检查 35 条路径，包含一个 PostgreSQL 前滚迁移。程序入口仅将原两行字段注册换为一个集中注册调用。涉及的旧读取、业务采用与数据库边界列在出口清单；工艺测试只补菜单夹具准备一行。核对授权、账套边界、历史披露、原键和金额精度，git diff --check 通过，新增行扫描未发现凭据形态、跳过测试或临时目录硬编码。修正复验结果为「科目页发布成功后模拟断连，刷新未自动按原键查询回执」。

远端 main 为 9dab9909ffb71f7036b3092853b65eff2229bfc9，指定基线之后变动 29 条路径，与本卡 35 条路径交集为零，分歧点仍为 cd1cb8649e03e8c50a6ce3c67c288159808b6d1d。完整回归及主线对照均登记在指定基线血缘上。两侧工作流及实际路径已静态核对，变更工作流 0；详细事件和使用的依赖见 r1-workflows.json，交付文档提交后的同项核对见 handoff-workflows.json。

前置 19 项完整 DONE，WP11-01 的税、中心、旧模板和共享页面接续已逐项核对；共同消费者及银行的原剩余出口分别归仍为 PLANNED 的 WP11-04 和 WP11-03。新增建议卡的归属见逐项矩阵，待总控定卡。卡锁为 Main:fin-master-owner、GlAccountService.cs、GlAccountView.vue、GlAccountController.cs，WP05-20 互斥交集为空。工作位于 DEV-2，CRM、DEV-1、集成席及 FILE 提供者均无本卡改动。

临时根已回收，24 个本轮夹具均无 postmaster.pid，55471–55479 监听为 0，本轮残留进程为 0。复核 23 份业务或专项 JSON 的留存摘要；原始日志、TRX、Vue 与 Chrome 原件保存在 D 盘本轮目录。验证环境仅使用本地合成数据。数据库未向真实环境迁移。

分支 codex/wp11-02 保留在 DEV-2，登记任务 CP6:WP11-02 为 active，Owner CP6-EXEC。产品提交后 git status --porcelain 输出为空；末次仅提交本报告后的结果以 handoff.json 为准。未推送、建 PR、合并、运行 Actions 或部署，按派工要求保留席位，未执行 finish。

产品候选的 git diff --stat origin/main...HEAD 如下，分歧点为指定基线。末次交付文档的精确行数单列于外部 handoff-stat.txt。

```text
CP6.Core/Services/Fin/ApInvoiceService.cs          |  43 ++-
 CP6.Core/Services/Fin/ApMasterService.cs           |   4 +-
 CP6.Core/Services/Fin/ArInvoiceService.cs          |  27 +-
 CP6.Core/Services/Fin/AssetDepreciationService.cs  |  31 +-
 CP6.Core/Services/Fin/BudgetLineService.cs         |  18 +-
 CP6.Core/Services/Fin/FinanceLegacyMasterGateV1.cs |  35 ++
 CP6.Core/Services/Fin/FinanceMasterContentV1.cs    | 109 ++++++
 CP6.Core/Services/Fin/GlAccountGraphV1.cs          |  53 ++-
 .../Services/Fin/GlAccountWorkflowContractsV1.cs   |   8 +-
 .../Fin/GlAccountWorkflowOwnerV1.Commands.cs       |  41 +-
 .../Fin/GlAccountWorkflowOwnerV1.InvoiceTax.cs     | 170 +++++++++
 .../Fin/GlAccountWorkflowOwnerV1.Professional.cs   | 227 +++++++++++
 .../Fin/GlAccountWorkflowOwnerV1.Templates.cs      |   4 +-
 CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.cs  |  97 +++--
 CP6.Core/Services/Fin/GlAccountWorkflowStoreV1.cs  |  32 +-
 .../Fin/ManufacturingQualificationOwnerV1.cs       |   2 +-
 CP6.Core/Services/Sys/IamAdministrationV1.cs       |  12 +-
 ...1129211500_FinanceMasterProfessionalVersions.cs | 227 +++++++++++
 CP6.Tests/Erp/EngineeringRoutingPostgreSqlTests.cs |   1 +
 .../FinanceProfessionalMasterPostgreSqlTests.cs    | 425 +++++++++++++++++++++
 .../GlAccountWorkflowLifecyclePostgreSqlTests.cs   |   8 +-
 .../Controllers/Fin/AssetDepreciationController.cs |   1 +
 CP6.WebApi/Controllers/Fin/CostCenterController.cs |   3 +-
 .../Fin/FrozenTaxInvoiceControllerV1.cs            |  34 ++
 .../Fin/GlAccountWorkflowControllerV1.cs           |  46 ++-
 CP6.WebApi/Program.cs                              |   3 +-
 cp6.web/scripts/gl-account-workflow-browser.mjs    |  23 +-
 cp6.web/src/api/fin/professionalMaster.ts          |  61 +++
 cp6.web/src/router/index.ts                        |   5 +
 cp6.web/src/views/fin/GlAccountView.vue            |  60 ++-
 cp6.web/src/views/fin/ProfessionalDraftEditor.vue  |  99 +++++
 .../src/views/fin/ProfessionalMasterContent.vue    |  32 ++
 .../src/views/fin/ProfessionalMasterView.spec.ts   | 171 +++++++++
 cp6.web/src/views/fin/ProfessionalMasterView.vue   | 288 ++++++++++++++
 docs/development/evidence/WP11-02/DELIVERY.md      |  45 +++
 35 files changed, 2314 insertions(+), 131 deletions(-)
```

WP11-02 READY-FOR-REVIEW
