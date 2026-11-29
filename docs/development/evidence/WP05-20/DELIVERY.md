# WP05-20 迭代决定应用、问题关闭与撤回竞争

Main 线 DEV-1，L 卡。派工基线为 `b5a2c7fbc395dbea53a01d8bf1750df5a34273d9`，分支为 `codex/wp05-20`。本卡负责 ITER 的决定接收、阻塞关闭、应用与撤回的唯一业务结果，以及 OA 回执投影。七个直接前置 S01-02、S02-00、WP02-10、WP02-13、WP05-19、WP12-07、WP12-19 连同递归及拆分余卡共 49 项均为 DONE。开工核对远端 main、同卡分支、PR、席位与互斥资源通过。

## 实现前确定的不变量

1. 可信路由绑定服务、环境和租户。Inbox 保存原始字节和摘要，同 EventId 同体重送取得原结果，异体隔离。业务事件按实例、主体修订和决定去重，消费者只推进连续序列。
2. 应用锁定当前控制头，再比对 Round、Binding、Package、Policy、Aggregate、技术摘要、决定原事实及当前主体授权。OA Approved 和 ITER Applied 分别留证。批准还须逐项核对所有阻塞问题的有效版本与独立验证人，作者、答复和备注均不能代替验证。
3. 同一事务提交阶段转换、ApplicationReceipt、Outbox、审计及原命令结果。应用与撤回使用同一个控制 CAS。应用先胜时撤回携带原回执冲突；撤回先胜时旧轮迟到事实仅得 STALE，后继轮和冻结历史可逐字回查。
4. 丢回执只重送原件。OA 仅按连续 revision 投影；阻塞重授权按原链追加，终态不可变。RETURN 与 REJECT 采用冻结的本地映射，后者进入待评价；应用成功不能代办关闭、验证或生产许可。
5. 读、写、重放、关闭未知原键均复核租户、当前主体、站点、对象、动作、字段和全部来源。页面按每类数据的全部读权显示，权限版或身份变化清空缓存并废弃在途结果。登记原键前复核可写性，确定性拒绝清除匹配键，未知结果保留原键。历史版按对应版本截断。
6. PostgreSQL 40001 在每个写入口重试完整事务，耗尽返回 503 TECHNICAL_RETRY。锁内不跨网络。若需要前滚迁移，逐对象参照同 schema 已登记业务角色授予实际语句所需最小权限、收回 PUBLIC，以非属主业务登录在从派工基线前滚的库核对原件、锁和授权。

组合验收同时观察应用、撤回、迟到旧轮、回执丢失、撤权和序列化重试下的版本、状态、原件、审计与写集。原验收出口含 72 条 ITER TC、27 条共享 AC、30 条批准工作簿 AC、两条持久 OA 必需修订及 WP05-19 交来的浏览器联验。

## 交付范围与采用边界

工作定义为原 bytes Inbox 与重复事件判定、GAP 隔离、当前控制头和冻结 Round／Binding 复核、阻塞关闭、决定应用及撤回竞争。输出为可操作的 Owner 入口、持久原结果、正反例自动化及受影响入口回归。批准经过独立验证和技术证据核对才推进阶段。撤回与应用只产生一个业务结果，拒绝与退回分别按送审时的策略处理。原 AC 的其余目标还包括评价、结案、试制、验证、基线、外部采用等独立出口，逐项归属见后表。

开工比对了任务定义、单卡计划、PLM-ITER-01 模块、共享消费者映射、WP05-19 合并版交付报告、目录原文和批准工作簿。工作簿 SHA-256 为 `262f327165510b91753a50598d6e5b5b86972a47bf31aecfcc76fbc0bcc30b38`。互斥资源为 `Main:engineering-iteration`、`Main:oa-owner-route-plm-iter`、`FormSubmissionService.cs` 与 `ApprovalDispatcher.cs`。OA 使用原持久路由及验证过的决定证据，文件可见性沿用 FILE 提供者的既有合同。当前实现使用已有表、索引、权限、租户咨询锁和角色授权，本卡迁移数为零。

## 对外出口与授权

以下业务路由的共同前缀为 `/api/engineering-iterations/owner-v1`，`id` 为项目内迭代，`submission` 为准确送审，`op` 为原命令。人员入口按当前登录租户、站点、对象及字段读取全部所需来源。服务入口使用服务身份、环境、租户、注册、送审授权和证据模式。组合测试同时检查业务状态、原文字节、版本、事务写集和原回执。

| 出口 | 当前授权与可见内容 | 原命令、版本与竞争处理 |
| --- | --- | --- |
| `POST /internal/plm/iteration-review-results/v1` | 接收方核服务及送审收发授权。当传入事件键碰撞到另一送审，还需读取原送审的权限。业务事实核 OA 决定证据及冻结载荷。 | 比对原字节摘要，改变空白也进入隔离。既有隔离表按事件、规范化载荷摘要与原因保留首份冲突原文；重复应答返回该事实已保存的关联号。另一个运输键携带同一业务决定不产生第二条应用流；无连续前件的事实保留 GAP。整笔 40001 重试使用同一原件。 |
| 服务端 `GET` 事件、应用流和 `receipts` 快照分页 | 事件及流映射先核当前服务与对应送审的查询权；只能看到该作用域的原确认、应用状态及连续回执。 | 原键、流、锚点与签名游标沿用既有合同；丢确认先查原件，必要时重投相同 Outbox 原文。 |
| `GET {id}/review-submissions/{submission}/application` | 工程读权、来源与字段核验后，返回该送审的决定理由、证据集引用和签署摘要。页面使用返回的必需读权。 | 校验送审原件、Round、Binding、策略、候选及技术清单摘要；签署依据来自该送审自己的持久决定。 |
| `POST {id}/review-application` 及 `/reauthorize` | 实际人须有 `review-apply`。代理时核准确轮次、委托动作、当前授权，原 BLOCKED 的授权变化需显式接续。 | If-Match、原命令、前一回执及共同控制头。事务内复核所有阻塞问题及所需来源，写 Owner 阶段、回执、Outbox 和操作审计；撤回已胜的过期 CAS 另留拒绝审计，响应 412。 |
| `POST {id}/review-submissions/{submission}/withdraw` 和 `withdrawals/{previous}/reauthorize` | `review-withdraw`、原人责任及当前委托在事务内复核。读取已应用冲突回执还须通过该回执对应的冻结包授权。 | 控制行版本与当前 RoundLink 比对；应用已胜返回原 Applied 回执。原撤回已 BLOCKED 时，显式新命令接续原授权事实。 |
| `GET/POST {id}/review-issues` | 查询须能读问题所涉包、每次答复的受控证据。动作分登记／答复／说明、降级和独立验证。验证同时检查实际人与委托人的分权、指定评审人、专业资格和证据可见性。 | If-Match、作用域、原 issueId、发生路径和准确 issue revision；核销及委托授权随问题版本持久化。操作原件按请求产生时的版本截断。 |
| `GET …/business-grants`、`POST {id}/review-business-grants` | 读核送审包；授权人须具备 `review-delegate` 与所委派动作的业务责任，授权验证还要求本人为该冻结包的合格评审人。 | 授权载明轮次、实际受托人、动作、有效期及授权版本；新键修订／撤销时复核期望版本，显式复授产生独立原件。 |
| 应用、问题、撤回与授权的 `*-operations/{op}` 查询与 `/close` | 只有原主体、原租户且仍有对象和必要来源读权才可获取原结果；跨租户未知键按未知处理。 | 原操作只读回放；确定未提交时保存 CLOSED，含原业务结果的键返回已提交原件。派生撤回冲突和被拒变更的审计分别保留。 |
| OA 专业签署与回执投影 | 已认证 OA 待办、当前实际人／委托人与工程专业策略同时满足；原证据与 ITER 包、轮次和完整绑定对应。投影只授予已注册服务的对应送审。 | 签署与应用为两笔业务；相同回执重送不再执行业务，连续 revision 和前驱消费 BLOCKED → APPLIED。 |
| 工程迭代目录、送审列表、评审包及本轮处理面板 | 首次导航收到权限版本事件时废弃旧请求，用新版本重读目录。切换来源与轮次后按完整读权显示，当前问题与送审时的冻结问题分别标明。 | 每轮显示可核对的 RoundId。浏览器写锁内复核身份、权限、可写状态与当前授权，使用既有原键恢复与确定性拒绝清理。 |

## 本地候选与验证结果

最终候选提交 `b444cd25d5060e20273e78315f73bf48461b3c01`，受验源码树 `22293b4c0ae1e40f9f53de9214dc74fe3cfeced9`。包括根 Directory.Build.props 和锁文件在内，共 18251 个跟踪条目逐 Git blob 核对，独立快照登记见 [候选源码证明](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-web-source.json>)。
先于实现保存的 [不变量原稿](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/invariants-before-code.md>)、[前置与原始档案核对](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/entry.json>)、[整树差异审查](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/review-candidate.json>) 与 [两侧工作流和依赖检查](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/workflows-candidate.json>) 均已留存。

PostgreSQL 18.6，本机回环，SIMULATED 合成数据；产品记录使用 DEMO 证据模式。.NET SDK 10.0.404 Release、Node 20.19.0。restore／build／test 共享同一 artifacts-path。各组按源码树绑定，命令、端口、环境与用例清单见 [筛选与发现清单](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/filters.json>) 和 [验证索引](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/verification-index.json>)。

| 步骤 | 通过／失败／其余或退出码 | 原件与 SHA-256 |
| --- | --- | --- |
| `baseline-build` | 退出 0 | [日志](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/baseline-build/output.log>) · `3cc9a29ffe89bd17aef26e7ba993885dd818bd5a5a708a10d6fa5681536f62d1` |
| `baseline-restore` | 退出 0 | [日志](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/baseline-restore/output.log>) · `723289e8157ae2a19a554bb08bb26231835e98c974143a05e12b35aa29f267c8` |
| `baseline-tests-failures` | 0／2／0 | [TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/baseline-tests-failures/results.trx>) · `7c7b879c5ae81a718f8ab2055012a489da8cfbbd771ea9e99125f523f83450da` |
| `baseline-web-failures` | 8／3／0（断言） | [Vitest](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/baseline-web-failures/vitest.json>) · `31fcd021a9f61250fb9ef1c8943d59b75ed395fe99e14575ba066f1d04332db0` |
| `final-affected-web` | 94／0／0（断言） | [Vitest](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-affected-web/vitest.json>) · `7a7a5d21cf78cde3a5ff970b371da3489ff5cea1b4d675fe43c2a0c59e7e14fa` |
| `final-browser` | 4／0／0 | [TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-browser/results.trx>) · `b8caaffee0b23fc7a174bddde345b33b0e9b38cc28e17ee2d9cb8a17690e0432` |
| `final-build` | 退出 0 | [日志](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-build/output.log>) · `3e6f6e38d74dd4f47c44ec4a5c31305228ba15e9c42e29a015e10206aa70d6c3` |
| `final-iter` | 84／0／0 | [TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-iter/results.trx>) · `f4b6a07d8aa4f68976c1b966caec449d4376567657e5a40f81bb3d0cadf9ac17` |
| `final-oa-additions` | 1／0／0 | [TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-oa-additions/results.trx>) · `4033ada0008d06efd915df982a216d94184fa9c7a06905500ace91bdcabe2cd3` |
| `final-owner` | 39／11／0 | [TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-owner/results.trx>) · `96aca2e6420b825bf6fbd7df5e7b26529dce32f3641ca6b321a5f61016a975b3` |
| `final-recheck-permission` | 9／0／0 | [TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-recheck-permission/results.trx>) · `e430467a4e8541ad99af00e32c40cdb1a0f756e5e9911efa70669639a081ad8b` |
| `final-restore` | 退出 0 | [日志](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-restore/output.log>) · `d19089236a620fe5ea6196676f149fd896bee7c1f7472588e271ebe411d5b5c1` |
| `final-subflow` | 1／0／0 | [TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-subflow/results.trx>) · `470fcc46cc9023fadd40f5c7583b7179a60e9c317a1b0746b278f8cb463d8aad` |
| `final-type` | 退出 0 | [日志](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-type/output.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| `final-vite` | 退出 0 | [日志](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-vite/output.log>) · `397594298992154429edd9bd6f59fedeb455dc0ac95ab2eb2baaf4ba90729e79` |
| `final-web` | 3689／3／0（断言） | [Vitest](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-web/vitest.json>) · `51e2126daf48fa1e3a64183bd2fd5cffe81a4fb66906341f4727ddba3b5c2112` |
| `final-wf-oa` | 89／0／0 | [TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-wf-oa/results.trx>) · `a68b7c409833eaa0b431b5b0a454a7c5877c2de67c5209a18fed6a41400699b4` |

表中 `final-` 步骤均取自上述候选树，包括独立夹具复验；`baseline-` 步骤均取自派工基线树 `56238ea4deec68239aa7b1eb7a0456905e30fcdf`。各树上的失败与复验分别计数。

候选的 `git diff --stat origin/main...HEAD` 结果如下。最终证据提交的差异另登记于回执。

```text
CP6.Core/Services/Integration/OperationsOwnerV1.cs |   2 +-
 .../Plm/IterationReviewApplicationStoreV1.cs       |   5 +-
 .../Services/Plm/IterationReviewFactReceiverV1.cs  |  45 ++-
 .../Plm/IterationReviewOwnerV1.Application.cs      |  56 +++-
 .../Plm/IterationReviewOwnerV1.Decision.cs         |   2 +-
 .../Plm/IterationReviewOwnerV1.Delegation.cs       |  15 +-
 .../Services/Plm/IterationReviewOwnerV1.Issues.cs  |  64 +++-
 .../Plm/IterationReviewOwnerV1.Withdrawal.cs       |  11 +-
 CP6.Core/Services/Plm/IterationReviewStoreV1.cs    |   5 +-
 CP6.Tests/Erp/IterationBrowserPostgreSqlTests.cs   |  33 +++
 ...onReviewApplicationBoundariesPostgreSqlTests.cs |   7 +
 .../IterationReviewApplicationPostgreSqlTests.cs   |   5 +
 CP6.Tests/Erp/Wp0519PostgreSqlTests.cs             |  16 +-
 .../Erp/Wp0520IterationDecisionPostgreSqlTests.cs  | 327 +++++++++++++++++++++
 .../Controllers/Plm/IterationReviewController.cs   |   2 +-
 cp6.web/scripts/oa-iteration-browser.mjs           | 146 +++++----
 cp6.web/src/api/plm/iterationReviewActions.ts      |   9 +-
 .../views/plm/EngineeringIterationsView.spec.ts    |  13 +
 .../src/views/plm/EngineeringIterationsView.vue    |  12 +-
 .../views/plm/IterationReviewActionsPanel.spec.ts  |  25 +-
 .../src/views/plm/IterationReviewActionsPanel.vue  |  88 +++++-
 cp6.web/src/views/plm/IterationReviewPanel.vue     |   2 +-
 docs/development/evidence/WP05-20/DELIVERY.md      |  37 +++
 23 files changed, 801 insertions(+), 126 deletions(-)
```

基线对照使用派工时的 `b5a2c7fb`（树 `56238ea4deec68239aa7b1eb7a0456905e30fcdf`）。本卡定向、迭代、工作流／OA 和真实浏览器均通过。219 个 .NET 方法展开为 229 个用例，复验后 227 个通过、2 个与派工基线同败、0 个跳过。受影响前端 94/94 通过，全量 Vitest 的 3 个断言失败及 1 个文件收集失败均在基线同样复现。

- 首轮 .NET 为 218 通过、11 失败。Owner 组的两个夹具类各自要求新建 PostgreSQL 根目录，9 个权限用例在业务断言前因共用根目录而退出。修正运行分组后，仅将这 9 个原方法放到独立空根和端口 55457，以同一候选树、同一 Release 构建复验一次，9/9 通过。逐一对应的方法与原失败组见 [复验范围](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/recheck-scope.json>)，每个结果见 [复验 TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/final-recheck-permission/results.trx>)。
- 两项 .NET 基线同败记为 PRE_EXISTING。TC018 在冻结基线恢复流程出现同一处 15 秒 HTTP 超时。OperationsOwner 的真实登录与传输用例在当前库位控制返回 409 LOCATION_CONTROL_UNAVAILABLE。两侧各有独立 TRX，错误逐项比较见 [候选与基线对照](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/comparison.json>)。
- 受影响前端 94/94 通过。全量 Vitest 通过 3689/3692 个断言，main.spec.ts 的初始化预加载两项和 SpaceHomeView.spec.ts 的旧翻译一项失败；StockQcOwner.spec.ts 的 vue-i18n 模拟缺少 createI18n 导出，文件收集失败，单列于断言数外。三个文件对照基线均复现相同原因，记为 PRE_EXISTING。vue-tsc 强制重建和 Vite 构建均成功。
- 实际浏览器 4/4 通过，覆盖历史包与签署回读、应用与撤回各自重新授权，以及需求影响丢响应后按原键恢复。产品代码在候选后无修订。初轮、基线、夹具复验各自的运行命令、构建来源和停止检查见 [验证索引](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/verification-index.json>)；各次夹具留存的结构化原件见 [夹具原件索引](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/fixture-proofs.json>)。

### 派工卡正反验收与不变量

| 观察点 | 同一场景内的断言及对应测试 |
| --- | --- |
| 原 bytes、异体、事件别名、GAP 和 40001 | `Wp0520_gap_wire_bytes_retry_and_revocation_preserve_one_decision_across_both_winners`。连续两次序列化中止返回 503 TECHNICAL_RETRY，原件未写入；原 bytes 再投，同键空白差异隔离，新事件同决定回到同一流，GAP 与缺绑定、候选集被替换的决定不能推进阶段。 |
| OA 签署和 Owner 应用、完整冻结集合与问题 | `IterationApplication_open_issue_blocks_then_independent_verification_applies_atomic_stage_and_receipt_chain`。批准到达时保留 IN_REVIEW；阻塞原件生成 BLOCKED，独立验证后仅追加一份 APPLIED 回执，前驱及版本连续，读原键仍返回原结果。 |
| 应用 × 撤回 × 新轮次 × 丢回执 | `Wp0520_gap_wire_bytes_retry_and_revocation_preserve_one_decision_across_both_winners`。强制两种胜负顺序，核分支、回执重投和后继摘要。两连接实竞及缺 Outbox 原子回滚由 IterationApplication_and_withdraw_missing_outbox 补足；冲突审计按各自日志 owner 区分。 |
| 授权验证、问题级别和原键 | `Wp0520_issue_occurrence_delegation_revocation_independent_verification_and_original_receipts`。答复与独立核销为不同主体；观察发生位置、受控文件、撤销并重授的准确代理、当前权失效和按版本读取，单独核非阻塞降级仍未关闭。 |
| 拒绝和退回 | `IterationApplication_frozen_RETURN_and_REJECT_map_native_stages_without_implicit_closure`。冻结 RETURN 令阶段回设计，冻结 REJECT 令阶段待评价且保留当前送审；缺 reject 映射在策略入口被拒，见 Wp0520_named_cosigner。 |
| 专业签署分权与无人审批 | R0 验证缺员无送审和单待办委托自批拒绝；额外会签人持有独立待办时的自批拒绝由 R1 的 FB01-011 原场景覆盖。 |
| 租户／主体／站点／动作／字段 | `Wp0520_ac024_site_action_field_actor_and_tenant_gate_issue_decision_and_conflict_receipts`。真实 PostgreSQL 权限变更覆盖决定、问题、撤回及原回执；旧决定签署和证据的读权限随当前授权复核。 |
| 历史原件、签署理由与证据 | `Wp0519_returned_round_keeps_frozen_issue_original_and_branch_after_requirement_successor`。逐字读否决意见、原证据集、附件与问题版本，分支和需求后继各有独立历史。 |
| 真实浏览器 | `NativeBrowser_actual_iteration_current_and_returned_round_preserve_original_decision_and_digest`。通过登录和目录依次回读 R2、R1、R2，逐轮对比冻结摘要与各自决定。应用和撤回重新授权另有真实 Chrome、Program、PG 的连续回执断言。 |

WP05-19 留下的工程迭代空目录会同时挡住需求后继影响入口。真实浏览器现已通过需求影响申请、评估与丢响应按原键恢复，并核对原需求输入保留；该组原件与两条重新授权及历史轮次回读同见 `final-browser`。

修订 `PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING-POS` 和 `-NEG` 的登记范围包括多运输一决定、完整候选且阻塞关闭、缺拒绝映射、集合漂移与旧轮迟到。R1-01 至 R1-04 沿用 WP05-19 送审段，并在本候选回归。R1-05 至 R1-06 的 Inbox、应用、撤回与投影段见上表。外部许可的原 AC 仍按下表验收。

### 原 AC 逐项接续

原目录 99 条和批准工作簿 30 条均有独立行。沿用证据来自基线已合入的 [WP05-19 交付报告](../WP05-19/DELIVERY.md)。本地运行通过仅记载所观察的业务边界。各项未完成原因、责任卡和无已登记卡时的建议归属逐项列出。

#### ITER 目录 72 条

| 原编号 | 场景 | 证据或缺口 | 出口 |
| --- | --- | --- | --- |
| `TC-PLM-ITER-01-001` | 工程项目建档 / 正常与留证 | WP05-18 交接记录：项目、编号及首版原件同事务，缺来源以未选产品呈现；未单独枚举跨域零写集。验收须对照产品、工单、库存三方写集。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 建档跨域写集）；临时归属 WP05-23 |
| `TC-PLM-ITER-01-002` | 空项目未填负责人即激活 | WP05-18 交接记录：`Wp0518_draft_without_owner` 核负责人为空、422 OWNER_REQUIRED、草稿和原键未改。待直接核对拒绝前后的任务与工单零写集。 | 未完成 · 建议新补充卡（Main ITER 建档与 ERP 工单零写集）；临时归属 WP05-23 |
| `TC-PLM-ITER-01-003` | 输入要求纳入迭代 / 正常与留证 | WP05-18 交接记录：`Wp0518_candidate_keeps` 与 `RequirementImpact_actual_FLOW` 核源、原成员、集、输入和显式后继；逐条工程目标采用与签署仍待联验。 | 未完成 · WP05-15 |
| `TC-PLM-ITER-01-004` | 客户需求由R1变为R2 | 沿用 WP05-19 合并版证据。`Wp0519_returned_round` 在第二轮送审后创建同一需求集 R2，重读时明确观察后继，冻结的每个候选、原包和 OA 载荷仍使用 R1。组件用例“明确显示需求已有后继版本”核对提示，采用新版本须显式修订。 需求集的名称和适用范围已实际修订，客户需求原单发布 R2 后推送到在审输入的整条路径待验。 | 未完成 · 建议新补充卡（Main 客户需求原单版本推送至在审输入）；临时归属 WP05-15 |
| `TC-PLM-ITER-01-005` | 建立一轮工程迭代 / 正常与留证 | 沿用 WP05-19 合并版证据。已核迭代创建原键及送审 PENDING。原场景在创建迭代时观察前轮关系与 OA 待派发，两个业务时点的整例未运行。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-006` | 相同请求重复建迭代 | WP05-18 交接记录：`Wp0518_change_requires` 对同一迭代键重放取得同一 ID、版本和摘要，序列未多取；`Wp0518_concurrent_iteration` 以独立连接重查原键。 | 已覆盖 · WP05-18 原件 |
| `TC-PLM-ITER-01-007` | 新品无父基线 / 正常与留证 | WP05-18 交接记录：`EngineeringIteration_changed_project_site` 与 `Wp0518_change_requires` 覆盖新品解释和改型拒绝；已发布状态及设计前未解析产品的专门判据尚缺。缺项由 ITER 与工程产品共同验设计前解析时点。 | 未完成 · 建议新补充卡（Main ITER 新品来源解析与工程源联验）；暂挂 WP05-12，补充卡立卡后改挂 |
| `TC-PLM-ITER-01-008` | 改型缺父基线 | WP05-18 交接记录：`EngineeringIteration_changed_project_site` 拒缺父基线，完整但无真实 ECO 的请求也拒绝；既有合同返回 503 ENGINEERING_PARENT_CHANGE_OWNER_REQUIRED，原提案指定 422 BASELINE_REQUIRED。 | 未完成 · WP05-26 |
| `TC-PLM-ITER-01-009` | 方案分支与比较 / 正常与留证 | 沿用 WP05-19 合并版证据。`Wp0519_returned_round` 核对退回、两个独立 ID、准确父项与差异、旧技术附件、否决决定和问题补充意见。与父技术基线关联的多分支风险及选择判据仍需独立冻结场景。 | 未完成 · WP05-12 |
| `TC-PLM-ITER-01-010` | 否决方案被新方案覆盖 | `Wp0519_returned_round…`。旧方案 A 的冻结版本、受控证据及否决意见逐项与 OA 原专业签署一致。验证签署中的否决票原文、证据集引用和 SHA-256，并核 B 对 A 的准确父引用。 | 已覆盖 · 本卡本地模拟验收 |
| `TC-PLM-ITER-01-011` | 技术对象精确引用 / 正常与留证 | 沿用 WP05-19 合并版证据。已核准确受控文档、质量和配置原件。四类技术对象含工艺、BOM 的同轮发生位置与原指定动态修订拒绝仍待联合取证。 | 未完成 · 建议新补充卡（Main 工程源固定证明与完整性检查责任域；原卡已结束，此场景仍缺联验原件）；暂挂 WP05-12，补充卡立卡后改挂 |
| `TC-PLM-ITER-01-012` | 引用latest图纸 | 沿用 WP05-19 合并版证据。工程组件入口校验准确文档修订。WP05-19从服务端检查原件冻结，未以含 latest 的历史候选经原送审入口观察指定 422 EXACT_REVISION_REQUIRED 及零轮次。 | 未完成 · 建议新补充卡（Main 工程源固定证明与完整性检查责任域；原卡已结束，此场景仍缺联验原件）；暂挂 WP05-12，补充卡立卡后改挂 |
| `TC-PLM-ITER-01-013` | 任务与交付物 / 正常与留证 | 沿用 WP05-19 合并版证据。PRE_EXISTING，沿袭 WP05-18 交付报告同编号原行。任务与已批准交付物、准确方案引用有原件；免实物批准与替代证据的权威原件未获该场景验证。 | 未完成 · 建议新补充卡（Main ITER 任务免实物批准与替代证据），暂挂 WP05-21 的关闭证据矩阵，补充卡立卡后改挂 |
| `TC-PLM-ITER-01-014` | 任务100%但试验失败 | WP05-18 交接记录：确认后工作率 100% 和模拟专业 FAIL 同时可见；真实 ADOPT 阻断以及其 409 错误码待实测。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-015` | 里程碑与进度 / 正常与留证 | WP05-18 交接记录：`Wp0518_fixed_plan` 和独立确认覆盖权重、阻塞、取消及零分母；里程碑独立验收证据与决定尚未执行。须取得里程碑受派验收人的独立决定。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 里程碑验收决定）；临时归属 WP05-21 |
| `TC-PLM-ITER-01-016` | 所有任务取消/权重分母0 | WP05-18 交接记录：`Wp0518_fixed_plan` 验证全取消时 Percent 为空且保留 IN_DESIGN；组件验证工作进度显示破折号。 | 已覆盖 · WP05-18 原件 |
| `TC-PLM-ITER-01-017` | 开始设计与暂停 / 正常与留证 | WP05-18 交接记录：`EngineeringIteration_exact_approved_input`、`Wp0518_resume_rechecks` 和 `Wp0518_resume_waits` 核启动、暂停、原阶段、当前来源与外部回执。待由试制 Owner 提供恢复时未自动推进外部执行的原事实。 | 未完成 · WP05-23 |
| `TC-PLM-ITER-01-018` | 暂停时并发提交评审 | 沿用 WP05-19 合并版证据。`Wp0518_candidate_keeps` 在已暂停时核 409 ITERATION_HELD 与零轮次；`Wp0519_concurrent_hold` 另以两条原生连接同时竞争，同一 CAS 只提交一方。 | 已覆盖 · 同树组合用例 |
| `TC-PLM-ITER-01-019` | 提交方案评审 / 正常与留证 | 沿用 WP05-19 合并版证据。已逐项核候选、技术检查原件、问题版本、评审策略引用、映射及送审后锁定。原业务验证策略与外部 VER 计划的完整逐字段交接尚未联验。 | 未完成 · WP05-22 |
| `TC-PLM-ITER-01-020` | 送审后修改 BOM 引用 | 沿用 WP05-19 合并版证据。真实 PATCH 的 objectRefs 由当前来源检查逐项核对；设计中准确修订和原键重放，在审拒绝 409 IMMUTABLE_REVIEW，核对候选原件和评审包摘要。 | 已覆盖 · R1 定向 冻结技术引用 |
| `TC-PLM-ITER-01-021` | 评审意见与问题 / 正常与留证 | `Wp0520_issue_occurrence…`。冻结候选的 JSON 发生路径、责任人、期限、阻塞级别、受控答复原件与版本可回查。撤销授权后代理核销被拒，重新授权后独立核销；另一个问题经授权降为非阻塞，仍保持 OPEN。 | 已覆盖 · 本卡本地模拟验收 |
| `TC-PLM-ITER-01-022` | 问题作者自己关闭 | `Wp0520_issue_occurrence…`。提出人／答复人即使选委托人也无法自验；独立代理验证门禁已运行。正式 ADOPT 的评价决定与阻塞问题联验须由评价卡提供原件。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-023` | 评审决定应用 / 正常与留证 | `Wp0520_gap_wire…`。Inbox 核完整绑定，批准还核冻结候选及技术结论、问题和当前轮次。相同决定多运输、撤回后新轮迟到和回执重投均核对业务版本。 | 已覆盖 · 本卡本地模拟验收 |
| `TC-PLM-ITER-01-024` | 旧OA通过回调迟到 | `Wp0520_gap_wire…`。撤回旧轮并送审本轮，再投旧批准，保存 STALE；旧包、本轮快照字节和当前工程版本均逐一比对。 | 已覆盖 · 本卡本地模拟验收 |
| `TC-PLM-ITER-01-025` | 送审退回和再提交 / 正常与留证 | 沿用 WP05-19 合并版证据。`Wp0519_returned_round` 经真实 OA 否决并应用，核 IN_DESIGN 后同 ID 新版、独立分支、新轮次，以及原包、意见和决定的回读。 | 已覆盖 · 同树组合用例 |
| `TC-PLM-ITER-01-026` | 撤回与批准竞争 | `IterationApplication_and_withdraw_missing…`。两连接竞争同一控制头；分别按应用与撤回日志合同比对两份请求审计，唯一生效迁移与失败方的原回执／412 可回查。两种固定提交顺序另有组合原件。 | 已覆盖 · 本卡本地模拟验收 |
| `TC-PLM-ITER-01-027` | 验证计划交接 / 正常与留证 | WP05-18 交接记录：未向 VER 建立计划并凭准确 PlanId 关联本轮技术基线和验收条件。 | 未完成 · WP05-21、WP05-22 |
| `TC-PLM-ITER-01-028` | 验证计划请求超时 | WP05-18 交接记录：未注入 VER 建计划后丢失应答并按同键取得原 PlanId。 | 未完成 · WP05-21、WP05-22 |
| `TC-PLM-ITER-01-029` | 验证证据读取 / 正常与留证 | WP05-18 交接记录：VER 投影已校验准确范围；生产源尚无完整样件、原报告、复用/复测包。 | 未完成 · WP05-22、WP05-24 |
| `TC-PLM-ITER-01-030` | 报告属于另一基线 | WP05-18 交接记录：尚未用独立基线 A 的专业报告申请采纳基线 B。 | 未完成 · WP05-24、WP05-21 |
| `TC-PLM-ITER-01-031` | 新版对旧验证影响 / 正常与留证 | WP05-18 交接记录：尚未以逐要求的 VER 批准评价区分可复用、需复测和不适用。 | 未完成 · WP05-24 |
| `TC-PLM-ITER-01-032` | 修改公差沿用旧PASS | WP05-18 交接记录：未用修改公差后的候选核旧 PASS 与新复用决定。 | 未完成 · WP05-24 |
| `TC-PLM-ITER-01-033` | 形成迭代评价 / 正常与留证 | WP05-18 交接记录：WP05-19确认任务不推进评价；四种结果类型及强制条件由评价入口实测。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-034` | REJECT迭代正常结案 | WP05-18 交接记录：尚未贯通失败原报告、理由、处置与 Closed + REJECT。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-035` | 关闭迭代 / 正常与留证 | WP05-18 交接记录：恢复会阻塞未决 OA 请求；结果型结案还要核问题移交、验证及外部执行。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-036` | 试制运行中结案 | WP05-18 交接记录：未构造 MES 试制进行中时的 Close / EXTERNAL_PENDING。 | 未完成 · WP05-21、WP05-23 |
| `TC-PLM-ITER-01-037` | 派生后续迭代 / 正常与留证 | WP05-18 交接记录：已评价或已关闭父迭代派生后继的行为未运行。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-038` | 派生后继重复请求 | WP05-18 交接记录：未执行已关闭父迭代同键重复派生且不继承旧 PASS。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-039` | 并行修改与重定基线 / 正常与留证 | 沿用 WP05-19 合并版证据。已验证受控差异与保留原件。旧版、受控重定及放弃三种处理的同轮比较未贯通。 | 未完成 · WP05-12 |
| `TC-PLM-ITER-01-040` | 并行分支写过期源 | 沿用 WP05-19 合并版证据。旧准确版进入新轮被拒。BL-A 到 BL-B 并发变更且沿原轮冻结的组合仍需工程基线。 | 未完成 · WP05-12 |
| `TC-PLM-ITER-01-041` | 受控基线冻结交接 / 正常与留证 | WP05-18 交接记录：`EngineeringBaseline_native_freeze` 为上游准确冻结回归，评价后再派生、新冻结请求与权限边界未贯通。 | 未完成 · WP05-12、WP05-21 |
| `TC-PLM-ITER-01-042` | 基线冻结响应丢失 | WP05-18 交接记录：上游基线原件可回读；冻结在 Owner 成功后丢 ACK 的 ITER 回链、无重复基线仍待测。 | 未完成 · WP05-12、WP05-21 |
| `TC-PLM-ITER-01-043` | 发布进度只读关联 / 正常与留证 | WP05-18 交接记录：尚未展示各工厂 REL 的接收、就绪、采用与准确源链接。 | 未完成 · WP05-34、WP05-36 |
| `TC-PLM-ITER-01-044` | 工厂仅部分采用 | WP05-18 交接记录：未构造一个工厂采用且另一个拒收后的 Partial。 | 未完成 · WP05-36 |
| `TC-PLM-ITER-01-045` | 工程变更上下文 / 正常与留证 | WP05-18 交接记录：伪造改型 Ref 已拒绝；真实 ECR/ECO 批准范围和对 WO、PO、Demand 的独立影响待接入。 | 未完成 · WP05-25、WP05-26 |
| `TC-PLM-ITER-01-046` | ITER试图越域写库存 | WP05-18 交接记录：实际 Program POST 对 stockQty、woMaterials、bom 返回 400，原键 UNKNOWN；原提案 PATCH / 422 及库存、WO 写集对照尚缺。须由 API、BOM、库存及工单 Owner 一起确认原 PATCH 状态码和写集。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 越域字段外部合同核对）；临时归属 WP05-23 |
| `TC-PLM-ITER-01-047` | 租户与对象授权 / 正常与留证 | 沿用 WP05-19 合并版证据。WP05-19核对包、历史候选、原回执与受控附件；跨租户已知和随机对象同结果，撤当前字段/FILE 读权阻断披露。技术包发放后的副本下载和审计由发放 Owner 持有，WP05-19无副本或发放审计写入权。 | 未完成 · WP05-17 技术包发放、副本替换与影响义务，接续副本和审计出口 |
| `TC-PLM-ITER-01-048` | 跨租户读取方案附件 | 沿用 WP05-19 合并版证据。版本化文档随原包及问题重新授权。跨租户 Get/Export 的文件地址掩码与多方独立下载证据待验。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-049` | 并发与业务幂等 / 正常与留证 | WP05-18 交接记录：`Wp0518_change_requires`、`EngineeringIteration_concurrent_project_edit` 验证同键重放与 CAS；日志技术过期后仍凭业务原键的组合待测。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-050` | 同键载荷改变 | WP05-18 交接记录：`Wp0518_change_requires` 和 `IterationCandidate_multiple_native` 核异载荷拒绝和原回执；当前合同错误标识为 ORIGINAL_OPERATION_INPUT_CONFLICT，原 ID 提案为 IDEMPOTENCY_CONFLICT。 | 未完成 · WP05-21；建议新补充卡（Main ITER 幂等错误标识核对） |
| `TC-PLM-ITER-01-051` | 来源与审计时间线 / 正常与留证 | `Wp0520_issue_occurrence…`。已验问题原版、追加答复、授权版本、核销和决定、撤回的原键及读权。跨评价、关闭、关闭后更正的完整授权时间线待接续。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-052` | 结案后删除失败报告引用 | WP05-18 交接记录：未以 Closed + REJECT 调用通用 PUT 删除失败报告。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-053` | 检索与受控导出 / 正常与留证 | WP05-18 交接记录：`Wp0518_list_applies` 核来源授权先于分页，目录按更新时间和 ID 排序；多条件工作台和受控导出待验。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-054` | 导出隐藏敏感信息 | WP05-18 交接记录：未走含敏感字段、附件地址和公式文本的导出。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-055` | 取消与外部未决 / 正常与留证 | WP05-18 交接记录：`Wp0518_resume_waits` 核撤回未决时保持 HELD；取消迭代时对在途试制、评审和冻结逐 Owner 收敛另验。 | 未完成 · WP05-21、WP05-23 |
| `TC-PLM-ITER-01-056` | 取消时回执未知 | WP05-18 交接记录：未联验未知验证请求下的 CancelPending 与查询原 Owner 后处置。 | 未完成 · WP05-21、WP05-23 |
| `TC-PLM-ITER-01-057` | 已关闭内容更正 / 正常与留证 | WP05-18 交接记录：未执行结案后的文本更正、影响说明和技术性改变分流。 | 未完成 · WP05-21、WP05-26 |
| `TC-PLM-ITER-01-058` | 已关闭技术内容变更 | WP05-18 交接记录：未对已关闭迭代走 Amendment 更换材料并核原冻结基线。 | 未完成 · WP05-21、WP05-26 |
| `TC-PLM-ITER-01-059` | 输入缺失与历史接续 / 正常与留证 | WP05-18 交接记录：`EngineeringLegacy_HTTP_records` 与 `Wp0518_change_requires` 保留旧档原件和缺证项，ITER 本轮只采用准确 Ref；历史 BOM 缺证场景未单独运行。须保存旧 BOM 的原始缺证字段及来源对照。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main 工程历史 BOM 接续）；临时归属 WP05-41 |
| `TC-PLM-ITER-01-060` | 旧产品没有历史评审 | WP05-18 交接记录：测试由登记的历史出处生成新工程活动，验证未知；仅旧 Product 行与历史导入审阅的完整专例未运行。须从仅有旧产品行启动历史审阅。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main 工程历史审阅）；临时归属 WP05-41 |
| `TC-PLM-ITER-01-061` | 并发新建不同迭代号 | WP05-18 交接记录：`Wp0518_concurrent_iteration` 以两个 PostgreSQL 连接、同项目不同键分别建迭代，核两个 ID、序号和原键。 | 已覆盖 · WP05-18 原件 |
| `TC-PLM-ITER-01-062` | 幂等记录技术清理后重放 | WP05-18 交接记录：未在技术投递去重日志实际到期后验证创建映射。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-063` | 相同幂等键不同租户 | WP05-18 交接记录：`Wp0518_same_iteration_key_in_two_tenants` 用两个合法租户同一 OperationId 建迭代，各自只取本租户原回执，跨租户对象读取拒绝。 | 已覆盖 · WP05-18 原件 |
| `TC-PLM-ITER-01-064` | 没有审批配置 | 沿用 WP05-19 合并版证据。未指定策略返回 422 POLICY_REQUIRED；同租户零送审、零派发，原键未知；配置独立审批策略后可送审。 | 已覆盖 · R1 定向 缺策略 |
| `TC-PLM-ITER-01-065` | CONTINUE无后续负责人 | WP05-18 交接记录：未以空交接责任提交 CONTINUE。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-066` | 源证据撤销或不可达 | WP05-18 交接记录：当前证据不可读时可保持技术未知；专业报告作废、保留时间与实际 ADOPT 阻断待验。 | 未完成 · WP05-24、WP05-21 |
| `TC-PLM-ITER-01-067` | 导出完成后权限撤销 | WP05-18 交接记录：未建立导出 Job 后撤权并验证重新下载。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-068` | BOM结构同物料不同位置 | 沿用 WP05-19 合并版证据。候选与评审包保存 occurrence。两个实际 BOM Item 使用位置及差异的业务核对须采用准确工程源。 | 未完成 · 建议新补充卡（Main 工程源固定证明与完整性检查责任域；原卡已结束，此场景仍缺联验原件）；暂挂 WP05-12，补充卡立卡后改挂 |
| `TC-PLM-ITER-01-069` | OA 派发失败 | 沿用 WP05-19 合并版证据。已创建迭代显式送审；OA 查询超时保留在审迭代、原回执及待派发状态。沿原 commandId 查询再投递，一次接纳，回执丢失后原键找回同一 FLOW。 | 已覆盖 · R1 定向 实际 C02 TLS |
| `TC-PLM-ITER-01-070` | 工作权重范围变更 | WP05-18 交接记录：`Wp0518_fixed_plan` 核 3/1 改为 3/2，回读原分母和计划版；工作态变化时技术投影保持 UNKNOWN。待在权重变更前后逐版联合核对历史工作比例与专业状态。 | 未完成 · WP05-24、建议新补充卡（Main ITER 历史比例与专业结果联验） |
| `TC-PLM-ITER-01-071` | 迭代终止后新回调 | WP05-18 交接记录：未投递取消后的 VER 成功回调并核迟到处置。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-072` | 软删除含子对象项目 | WP05-18 交接记录：已有子对象和审计的项目删除/归档入口及权限原例未运行。须覆盖父项目归档时子对象、权限和审计。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 项目归档）；临时归属 WP05-21 |

#### 共享目录 27 条

| 原编号 | 场景 | 证据或缺口 | 出口 |
| --- | --- | --- | --- |
| `AC-PLM-FB01-001` | 计划已建但无试制许可 | WP05-18 交接记录：未用真实 VER 计划、无 REL 授权的 H42 启动受控制造。 | 未完成 · WP05-22、WP05-32 |
| `AC-PLM-FB01-002` | 变化通知不是复用决定 | WP05-18 交接记录：未在基线变化后逐要求消费 VER 复用决定。 | 未完成 · WP05-24 |
| `AC-PLM-FB01-003` | 正常各段独立交接 | WP05-18 交接记录：未贯通 H42/H43/H44/H46 的许可、原 WO、现场及验证各段。 | 未完成 · WP05-23、WP05-33、WP05-24 |
| `AC-PLM-FB01-004` | 集合不是来源包 | 沿用 WP05-19 合并版证据。已核双候选及技术、包、集合、快照独立摘要。从含两条需求的同一原请求到实际 ENG 冻结清单的完整交接待验。 | 未完成 · WP05-12 |
| `AC-PLM-FB01-005` | 新要求不覆盖在审版 | 沿用 WP05-19 合并版证据。`Wp0519_returned_round` 在第二轮送审后创建同一需求集 R2，重读时明确观察后继，冻结的每个候选、原包和 OA 载荷仍使用 R1。组件用例“明确显示需求已有后继版本”核对提示，采用新版本须显式修订。 本轮核实了需求集后继。输入采用 R1 后从客户原单收到 R2 并显式修订的原场景，需跨来源联验。 | 未完成 · 建议新补充卡（Main 客户需求推送与评审输入显式修订）；临时归属 WP05-15 |
| `AC-PLM-FB01-006` | 泛digest不能补双摘要 | 沿用 WP05-19 合并版证据。组合用例拒绝技术清单算法或原文摘要不符。历史库仅有单一无语义 digest 的真实冻结例待验。 | 未完成 · WP05-12 |
| `AC-PLM-FB01-007` | 报告充分证明FAIL | WP05-18 交接记录：已实际确认交付并用模拟读源投影 FAIL；完整 REQ 归集、证据充分和判不满足仍需专业源。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB01-008` | 高覆盖率不消硬失败 | WP05-18 交接记录：未构造九通过一强制 FAIL 后申请需求满足或 ADOPT。 | 未完成 · WP05-15、WP05-21 |
| `AC-PLM-FB01-009` | 有据不适用与缺证不同 | WP05-18 交接记录：未对照 Q1 有据不适用与 Q2 缺报告的满足性。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB01-010` | 独立复核正常通过 | `IterationApplication_open_issue_blocks…`。已核 A 答复、独立 B 核销和签署、当前轮次的连续回执、工单与库存写集。外部 VER／REL 的许可授予与拒绝须有对应 Owner 同例观测。 | 未完成 · 建议新补充卡（Main ITER 与 VER／REL 独立许可联验），建议由 WP05-22、WP05-23 接续 |
| `AC-PLM-FB01-011` | 多一人会签不解除自批 | `Wp0520_fb01_011_submitter_manager_cannot_approve_while_an_independent_cosigner_has_a_pending_task`。原送审人为 A，C 的直属主管为 A。OA 为冻结名单中的 B、C 生成同一实例下的两个独立待办。B 委托 A 签署后，A 尝试批准得到 403 SOD_VIOLATION；两个待办原版本可回读，零票、零决定，业务仍为评审中。C 随后按原版本签署成功，B 仍待签。 | 已覆盖 · R1 本地 PostgreSQL 模拟验收 |
| `AC-PLM-FB01-012` | 无人审批不得自动过 | `Wp0520_named_cosigner…`。必需角色启用但无人配员时送审返回具体错误，阶段、原键、送审清单、业务批准记录均逐一核对。 | 已覆盖 · 本卡本地模拟验收 |
| `AC-PLM-FB01-022` | ECO使用已出具结果 | WP05-18 交接记录：未以 QMS 本次观察已有结论但案件还有长期跟踪的状态关闭 ECO。 | 未完成 · WP05-28 |
| `AC-PLM-FB01-023` | 无暴露不能证明改善 | WP05-18 交接记录：未以零投诉且无实际暴露核 ECO 观察有效性。 | 未完成 · WP05-28、WP05-38 |
| `AC-PLM-FB01-024` | 失败活动正常终结 | WP05-18 交接记录：未走保留真实 FAIL 的 Closed + REJECT 与全部后果责任。 | 未完成 · WP05-21、WP05-24 |
| `AC-PLM-FB02-025` | REL与验证目标不同 | WP05-18 交接记录：未编制独立列出 TRIAL 用途及 CHANGE_VERIFICATION 目标的计划。 | 未完成 · WP05-22、WP05-32 |
| `AC-PLM-FB02-026` | 层级不是风险等级 | WP05-18 交接记录：未以低风险冒充受评对象层级送审。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-027` | 流程验证不当产品全通过 | WP05-18 交接记录：未以工艺已验证、产品未评的证据汇总需求。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB02-028` | 演示不能替规定试验 | WP05-18 交接记录：未以演示录像替代规定物理试验申请满足。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB02-029` | 显示译文不改语义 | WP05-18 交接记录：未以日文译名修正回读保留语义版本的旧计划。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-030` | 停用词条不抹历史 | WP05-18 交接记录：未核停用词条的旧计划可读及新计划选择。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-037` | 同目标改采样数量 | WP05-18 交接记录：未修订同基线采样数量并追踪原样件窗口和新范围。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-038` | 换Baseline是后继计划 | WP05-18 交接记录：未以新基线建立独立的后继验证计划。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-039` | 纯标题勘误不升技术版 | WP05-18 交接记录：未走已批准验证计划标题勘误及独立追加更正证据。 | 未完成 · WP05-22 |
| `AC-PLM-FB02-040` | 小数点不是文字 | WP05-18 交接记录：未以小数点改变技术判据验证强制重审。 | 未完成 · WP05-22、WP05-24 |
| `AC-PLM-FB02-041` | Reviewer换人不换历史签字 | WP05-18 交接记录：未联验验证评审人改派与历史签名不变。 | 未完成 · WP05-22、WP05-24 |
| `AC-PLM-FB02-042` | 日期影响样件窗口 | WP05-18 交接记录：未验证延期越过样件观察窗口时的修订及重评。 | 未完成 · WP05-22、WP05-24 |

#### 批准工作簿 30 条

| 原编号 | 工作簿项目 | 原判据 | 证据或缺口 | 出口 |
| --- | --- | --- | --- | --- |
| `AC-PLM-ITER-01-001` | 工程项目建档（B11 / N13 / N17） | 建立产品工程目标、责任、计划日期和里程碑。产品尚未解析时允许草稿，但必须标明待解析。 项目和首份目标修订同事务保存，不生成产品、工单或库存。 | WP05-18 交接记录：已验建档、事务编号及里程碑。待核未解析标识和产品、工单、库存零写集。 | 未完成 · 建议新补充卡（Main ITER 建档与 ERP 库存联合取证）；临时归属 WP05-23 |
| `AC-PLM-ITER-01-002` | 输入要求纳入迭代（B44 / N46 / N50） | 从PLM-REQ引用明确RequestId/Revision，逐项登记工程目标、验收条件和来源证据。 更高需求修订到达只标待复核。不得静默替换当前要求。 | WP05-18 交接记录：已验准确需求集、原成员和后继影响。逐项工程目标和满足性签署待验。 | 未完成 · WP05-15 |
| `AC-PLM-ITER-01-003` | 建立一轮工程迭代（B77 / N79 / N83） | 保存本轮目的、责任人、原技术基线、计划范围及前轮关系。编号不是工程修订号。 产生IterationId、输入清单和幂等回执。OA派发未完成时显示待派发。 | 沿用 WP05-19 合并版证据。已核独立编号、送审 PENDING 和重放。建迭代时保存前轮关系并同时显示待派发的原例待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-004` | 新品无父基线（B110 / N112 / N116） | 初次新品允许ParentBaselineId为空，但OriginType=NEW_PRODUCT且解释原因。改型必须引用父基线。 未知不是已发布。新产品身份可以尚未解析，进入设计前完成相应来源核验。 | WP05-18 交接记录：已验新品原因及改型拒绝。设计前产品核验和获批 ECO 正例待验。 | 未完成 · 建议新补充卡（Main 工程源固定证明与完整性检查责任域；原卡已结束，此场景仍缺联验原件）、WP05-26 |
| `AC-PLM-ITER-01-005` | 方案分支与比较（B143 / N145 / N149） | 同一迭代建立多个候选方案，保留父方案/父基线、差异、风险和选择理由。 各方案独立CandidateVersion，否决方案及附件不可被删除。 | 沿用 WP05-19 合并版证据。`Wp0519_returned_round` 核对退回、两个独立 ID、准确父项与差异、旧技术附件、否决决定和问题补充意见。与父技术基线关联的多分支风险及选择判据仍需独立冻结场景。 | 未完成 · WP05-12 |
| `AC-PLM-ITER-01-006` | 技术对象精确引用（B176 / N178 / N182） | 方案引用图纸、BOM、工艺、配置的明确对象ID/修订/摘要及发生位置，不接受latest。 技术内容由ENG/PLM-DOC拥有。本册只维护引用与候选差异。 | 沿用 WP05-19 合并版证据。已核准确受控文档、质量和配置原件。四类技术对象含工艺、BOM 的同轮发生位置与原指定动态修订拒绝仍待联合取证。 | 未完成 · 建议新补充卡（Main 工程源固定证明与完整性检查责任域；原卡已结束，此场景仍缺联验原件）；暂挂 WP05-12，补充卡立卡后改挂 |
| `AC-PLM-ITER-01-007` | 任务与交付物（B209 / N211 / N215） | 任务绑定迭代/方案、负责人、到期日及交付物条件，提交与确认分离。 Done须有交付物引用或经批准的无需实物说明。实验失败报告也可作为已提交交付物。 | 沿用 WP05-19 合并版证据。PRE_EXISTING，沿袭 WP05-18 交付报告同编号原行。任务与已批准交付物、准确方案引用有原件；免实物批准与替代证据的权威原件未获该场景验证。 | 未完成 · 建议新补充卡（Main ITER 任务免实物批准与替代证据），暂挂 WP05-21 的关闭证据矩阵，补充卡立卡后改挂 |
| `AC-PLM-ITER-01-008` | 里程碑与进度（B242 / N244 / N248） | 按已确认任务权重汇总工作完成率。里程碑另有验收证据及决定。 完成率不改变迭代/验证/发布状态。无有效权重显示不适用，不显示100%。 | WP05-18 交接记录：已验固定权重和独立专业结果。待验里程碑的独立决定与证据。 | 未完成 · 建议新补充卡（Main ITER 里程碑验收，VER/REL 提供状态原件）；临时归属 WP05-21 |
| `AC-PLM-ITER-01-009` | 开始设计与暂停（B275 / N277 / N281） | 启动前核对目标、输入、责任、日历范围。暂停保留原阶段并控制写命令。 暂停不删除任务和历史。恢复需复核输入与权限，不自动继续外部试制。 | WP05-18 交接记录：已验开始、暂停、恢复及 OA 未决。外部试制保持暂停及责任待验。 | 未完成 · WP05-23 |
| `AC-PLM-ITER-01-010` | 提交方案评审（B308 / N310 / N314） | 冻结本轮ReviewPackage，含输入修订、候选内容清单、差异、问题与验证策略。 评审绑定RevisionDigest和轮次，提交后不能原地修改送审包。 | 沿用 WP05-19 合并版证据。已逐项核候选、技术检查原件、问题版本、评审策略引用、映射及送审后锁定。原业务验证策略与外部 VER 计划的完整逐字段交接尚未联验。 | 未完成 · WP05-22 |
| `AC-PLM-ITER-01-011` | 评审意见与问题（B341 / N343 / N347） | 每条问题绑定评审轮次、对象/发生位置、阻塞级别、责任和闭环证据。 作者回复不等于问题关闭。评审人或授权代理确认，保留修改历史。 | `Wp0520_issue_occurrence…`。结合冻结轮次、精确发生位置、阻塞等级、责任人及受控答复验证；同例核对当前授权代理确认、撤权、原件读权和增量历史。 | 已覆盖 · 本卡本地模拟验收 |
| `AC-PLM-ITER-01-012` | 评审决定应用（B374 / N376 / N380） | 只接受经授权、绑定当前ReviewRound与摘要的决定。技术结论由PLM复核。 重复回调不重复迁移。撤回旧轮次的迟到通过不得解锁新版本。 | `Wp0520_gap_wire…`。服务、轮次、集合、技术清单和策略绑定均需精确；先投 GAP、缺项及漂移集合，再按原键、别名事件和旧轮次投递，业务只迁移一次。 | 已覆盖 · 本卡本地模拟验收 |
| `AC-PLM-ITER-01-013` | 送审退回和再提交（B407 / N409 / N413） | 退回进入InDesign。记录原因并派生新的CandidateVersion。再次送审生成新轮次。 原评审包、意见及决定保持可查，不能清空失败痕迹。 | 沿用 WP05-19 合并版证据。`Wp0519_returned_round` 经真实 OA 否决并应用，核 IN_DESIGN 后同 ID 新版、独立分支、新轮次，以及原包、意见和决定的回读。 | 已覆盖 · 同树组合用例 |
| `AC-PLM-ITER-01-014` | 验证计划交接（B440 / N442 / N446） | 将当前受审基线、逐项验收条件和目的交PLM-VER。请求与结果有独立状态。 只有真实VerificationPlanId回执才显示已建计划。202/超时不代表已验证。 | WP05-18 交接记录：WP05-19读技术状态。真实验证计划回执及超时接续待验。 | 未完成 · WP05-22 |
| `AC-PLM-ITER-01-015` | 验证证据读取（B473 / N475 / N479） | 聚合PLM-VER的实际受测基线、样件、原始结果引用、复测/复用评价。 只读投影。没有源报告、来源无权访问或引用不一致必须明确阻塞。 | WP05-18 交接记录：已验证模拟专业 FAIL 与缺证 UNKNOWN。实际计划、样件、复测证据的逐项聚合待验。 | 未完成 · WP05-22、WP05-24 |
| `AC-PLM-ITER-01-016` | 新版对旧验证影响（B506 / N508 / N512） | 候选内容改变后逐要求重新判断旧报告可复用、需复测或不适用。 旧PASS不自动成为新版PASS。复用只能引用PLM-VER已批准评估。 | WP05-18 交接记录：已验证输入版本隔离。逐要求复用或重测的专业批准原件待验。 | 未完成 · WP05-24 |
| `AC-PLM-ITER-01-017` | 形成迭代评价（B539 / N541 / N545） | 记录ADOPT/REJECT/CONTINUE/TERMINATE结果、选定方案、满足情况、理由及未决影响。 ADOPT需相容验证结论。REJECT可保留失败结果并进入结论关闭，不伪造通过。 | WP05-18 交接记录：四种评价与相容验证的批准结论待验。 | 未完成 · WP05-21、WP05-24 |
| `AC-PLM-ITER-01-018` | 关闭迭代（B572 / N574 / N578） | 按结果类型执行关闭矩阵，核对问题处置、责任移交、验证和外部执行未决清单。 Closed只表示本轮工程活动结案。不自动量产发布、不关闭ECO、不清除原失败。 | WP05-18 交接记录：已验任务完成仍在设计阶段。问题、移交和外部未决的关闭矩阵待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-019` | 派生后续迭代（B605 / N607 / N611） | 从已评价/关闭迭代建立后继，复制引用时区分来源快照与新工作草稿。 父子关联与新ID一起提交。不复制旧PASS/审批。重复派生请求返回同一后继。 | WP05-18 交接记录：后继 ID、父子原子关系及重复派生的原回执待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-020` | 并行修改与重定基线（B638 / N640 / N644） | 显示源对象变化，保留三方差异。在InDesign明确选择继续原版、受控合并或新迭代。 CAS冲突返回409/412。不以最后保存覆盖并行工作，不自动合并已发布内容。 | WP05-18 交接记录：已核双连接 CAS、原版本及准确差异。三方受控变更和衍生的选择待验。 | 未完成 · WP05-12、建议新补充卡（Main ITER 与工程来源的三方重定基线联验） |
| `AC-PLM-ITER-01-021` | 受控基线冻结交接（B671 / N673 / N677） | 向ENG-REV提交已通过评审的候选对象版本清单及请求键。验证前可先冻结受测技术基线，评价后需要变更则形成新候选/新请求。 收到匹配BaselineId和摘要才记录冻结。冻结与验证先后无循环前置，且均不产生试制或量产授权。 | WP05-18 交接记录：冻结请求、批准的完整技术清单和匹配回执待验。 | 未完成 · WP05-12 |
| `AC-PLM-ITER-01-022` | 发布进度只读关联（B704 / N706 / N710） | 迭代展示PLM-REL按目标工厂的接收/就绪/采用状态和源链接。 不在本册写Published/Ready。一个工厂成功不覆盖另一工厂失败。 | WP05-18 交接记录：逐工厂展示、实际采用及单一工厂失败的隔离待验。 | 未完成 · WP05-34、WP05-36 |
| `AC-PLM-ITER-01-023` | 工程变更上下文（B737 / N739 / N743） | 已受控产品的改型迭代绑定ECR/ECO。可提出影响，但处置由各业务Owner执行。 未授权变更不得将选定方案直接写到现有WO/PO/Demand或库存。 | WP05-18 交接记录：已验无权威 ECO 拒绝。实际 ECR/ECO 范围、工单采购需求及库存零写集待验。 | 未完成 · WP05-25、WP05-26 |
| `AC-PLM-ITER-01-024` | 租户与对象授权（B770 / N772 / N776） | 项目、方案、需求、文件与回执在每次读写重新检查Tenant/Site/对象和动作权限。 跨租户ID不泄漏标题、是否存在和附件地址。服务端阻止隐藏字段越权。 | `Wp0520_ac024…`。承接 WP05-19 的评审包、 FILE、候选和跨租户不可枚举证据；本卡按站点、动作、隐藏字段、他人原键和跨租户 ID 检查决定应用、撤回、问题写入及回执。另验服务查询权撤销后拒读。 | 已覆盖 · 本卡本地模拟验收 |
| `AC-PLM-ITER-01-025` | 并发与业务幂等（B803 / N805 / N809） | RequestKey、PayloadDigest、ConcurrencyToken与业务修订号分开。状态动作带前置版本。 同键同载荷返回原业务回执。同键异载荷拒绝，过期技术日志不允许业务重复创建。 | WP05-18 交接记录：已验准确原键、异载荷、CAS、明确回滚重试。技术日志过期后恢复同一原件待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-026` | 来源与审计时间线（B836 / N838 / N842） | 保存需求、基线、决策、任务变更、暂停、回调、关闭和更正的操作者及原因。 只追加，不提供清空历史。审计可见范围和业务读取权限一致。 | `Wp0520_issue_occurrence…`。核对问题及回调、撤回和准入失败的持久审计。原工作簿还要求需求、基线、暂停、关闭和更正串成有权限约束的全链，待评价关闭联验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-027` | 检索与受控导出（B869 / N871 / N875） | 工作台按权限、项目、阶段、负责人、阻塞、更新时间查找。导出当前授权视图。 过滤前做授权。导出保留ID/修订/导出时点与掩码，不输出文件密链。 | WP05-18 交接记录：已验授权后分页及撤权。负责人、阻塞条件与脱敏导出原件待验。 | 未完成 · 建议新补充卡（Main ITER 检索及受控导出）；临时归属 WP05-21 |
| `AC-PLM-ITER-01-028` | 取消与外部未决（B902 / N904 / N908） | 尚未执行迭代可取消。有关联试制/评审/基线请求时先取消/查询相应Owner状态。 结果不明保持待处置。不能仅设置Cancelled掩盖仍运行的试制或迟到授权。 | `Wp0520_gap_wire…`。评审撤回原件、竞争、迟到回调、丢回执和结果恢复已验。试制和基线仍未决时经实际 Owner 查询再取消尚待合并联验。 | 未完成 · WP05-12、WP05-23 |
| `AC-PLM-ITER-01-029` | 已关闭内容更正（B935 / N937 / N941） | 结案后发现文字/引用错误，以追加更正记录说明原因、原值、新值及影响。 不改冻结技术内容。技术变化派生新迭代/ECO。更正不会抹除原结论。 | WP05-18 交接记录：关闭后追加更正、技术变更派生与旧结论保留待验。 | 未完成 · WP05-21、WP05-26 |
| `AC-PLM-ITER-01-030` | 输入缺失与历史接续（B968 / N970 / N974） | 旧产品/BOM无工程迭代证据时登记LegacyReference与缺证项，只读回查。 不补造过去的验证、迭代或批准。不将现有工程字段自动作为本册已实现。 | WP05-18 交接记录：已验缺产品旧行保留原件、准确历史来源和未知标记。仅旧 BOM 的证据登记与历史迁入待验。 | 未完成 · 建议新补充卡（Main ITER 与工程 BOM 历史来源接续）；临时归属 WP05-41 |

## 分支、席位与计时

129 条原 AC 中，20 条有覆盖原件，109 条有未完成接续。工作区由 CP6-EXEC 持有 Main DEV-1，分支 `codex/wp05-20` 保留供总控复核。
交付核验时远端 main 为 `cd1cb8649e03e8c50a6ce3c67c288159808b6d1d`，其在派工基线之后合入 WP05-11 #1353。验收使用派工基线上的候选；另按最新远端复核了两侧工作流、变动路径和互斥资源，本卡 23 个文件与主线新增的 32 个变动文件交集为空。本地保留分支与席位，未推送、建 PR、登记完成或执行 finish。
自 DEV-1 登记（2026-11-29 18:38:15 UTC）至报告生成，持续执行和验证累计 11583 秒；登记前开工核验约 2 分钟。停止、无监听及回收见 [隔离资源回收原件](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/cleanup.json>)。

[本地交付回执](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/RECEIPT.md>) 登记交付提交及其树、相对远端主线的最终 diffstat、有效秒数、工作区与停机核对。

## R1 返工不变量

1. 授予或续授独立核销时，实际授权人须具备本轮 `review-issue-verify` 且在所选送审包的冻结评审名单中。表单与写锁内按同一条件复核，资格不足时既不生成原键，也不发出请求。本人撤销原有授权仍走原撤销合同。确定性拒绝仅清除匹配原键，结果未知或 503 保留原键。
2. FB01-011 要求 A 为提出人兼主管，A 发起批准时 C 的独立会签待办仍有效。须观察拒绝发生后 C 的原待办、投票、决定与业务状态，保留单待办委托测试作为独立辅助证据。

## R1 复核修正与验证

上轮总控在交付 `2f52b9223` 指出两项缺口。原单待办代签测试未覆盖额外会签人同时在场，本轮已更正原验收表。[实现前保存的不变量](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/invariants-before-code.md>)。

| 修正位置 | 已验证的可观察结果 |
| --- | --- |
| [IterationReviewActionsPanel.vue](../../../../cp6.web/src/views/plm/IterationReviewActionsPanel.vue) 第 25、27、207、221 行 | 选项和保存按钮按实际授权人的核销权限、所选冻结名单控制；写锁内按本次请求的 enabled 与 actions 在生成、保存原键前重查。原授权人可按准确版本撤销旧委托。 |
| [IterationReviewActionsPanel.spec.ts](../../../../cp6.web/src/views/plm/IterationReviewActionsPanel.spec.ts) 第 75、99、126 行 | 覆盖缺动作、缺名单、两者皆缺及两者皆有，覆盖等待范围校验时资格变化。前三种均断言无原键写入、无业务请求。合格人成功后清键，确定 403 清匹配键，另一命令已替换的键得以保留；503 及拒绝响应丢失保留原键。另验失去资格仍可撤销本人原授权。 |
| [Wp0520IterationDecisionPostgreSqlTests.cs](../../../../CP6.Tests/Erp/Wp0520IterationDecisionPostgreSqlTests.cs) 第 14、52、56、62 行；[IterationReviewApplicationPostgreSqlTests.cs](../../../../CP6.Tests/Erp/IterationReviewApplicationPostgreSqlTests.cs) 第 37、44 行 | 用真实 Owner 提交 B、C 两个评审人，启动原生 OA 全员会签。核对 A 为提出人兼主管、分权拒绝、不产生票或决定、C 的原待办可继续签署及 B 待签。后端改动仅在测试和夹具。 |

首轮候选 `1bb5262a1df20257670b30a8cd77cc95b167b496`，源码树 `40bd3345a29825e1e6d28856656898a0ad709cf1`。修正后的最终候选 `a4ee6a4703cc8c66728af3111adffd492174d204`，源码树 `2aa490f64c8f1a777a835a10ff975b8d62247ee1`。每次均按 Git 校验 18251 个跟踪条目，包含根 Directory.Build.props。两个候选仅面板测试文件有差异；首轮的后端与最终树逐路径一致。[修正与复用清单](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/correction.json>)。

| 步骤与源码树 | 结果 | 原件及 SHA-256 |
| --- | --- | --- |
| 首轮面板，`40bd3345a` | 19/22。三个组合用例替换整个 detail 触发换轮清空，未执行到原键断言。 | [Vitest](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/final-panel/vitest.json>) · `3d131ad6f6aec9be057b312095e9666cf1365d640e893dd2aa3a2d6913c86ff8` |
| FB01 后端定向组，`40bd3345a` | 3/3 通过，零跳过，执行一次。 | [TRX](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/final-fb01/results.trx>) · `c9f1fca97a6949778a9289846e8463b2eb67052f193e1e7d0312570af4dd8e5b` |
| 修正面板，`2aa490f64` | 22/22 通过，零跳过。改为在同一送审包内改变资格与名单，整份面板 spec 复验一次。 | [Vitest](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/final-corrected-panel/vitest.json>) · `2d8255cf9b825ecc076270894377fe008e62b656dbad90bef2a0072d43880c4f` |
| vue-tsc --build --force，`2aa490f64` | 退出 0，执行一次。 | [日志](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/final-corrected-type/output.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| Vite build，`2aa490f64` | 退出 0，执行一次。 | [日志](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/final-corrected-vite/output.log>) · `6dd4b43ee6ba58a64be04131c809a0d27c7b9edcf33207e30805fbd48057f60c` |

FB01 定向组的另两项为单待办委托后自批拒绝、送审时分权与必需角色缺员拒绝。日志与逐例状态见 [验证索引](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/verification-index.json>)。本轮运行使用 .NET SDK 10.0.404 Release、Node 20.19.0、隔离 PostgreSQL 18 和合成数据。端口 55446。本轮全量运行次数为零。

PLM-ITER-01 共 129 条原验收，20 条有原件，109 条未完成。后者 104 条已有未完成接续卡，5 条仅有具名建议补卡。本轮迁移数为零。

DEV-1 保留，分支 `codex/wp05-20`。R1 接续时远端任务分支已在 `2f52b9223`，本轮只作本地提交。端口 55440–55464 无监听，临时构建与数据库已回收，本轮残留进程为零。[清理原件](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/cleanup.json>)。

自 R1 的 resume 登记至报告生成用时 886 秒，计入上轮 11,604 秒后累计 12490 秒。最终本地交付 SHA、工作区状态、有效秒数及相对最新远端主线的差异见 [R1 本地交付回执](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/RECEIPT.md>)。

WP05-20 READY-FOR-REVIEW

## 总控独立复核

R1 复核首轮产品 `b444cd25` 与交付 `2f52b922`，结论 **FAIL**。独立定向及自构共 37/37 通过。审阅指出核销委托登记原键前缺授权人动作与冻结名单资格检查，以及 FB01-011 缺额外会签人持独立待办的原场景。[R1 复核原件](<D:/CP6-test-artifacts/WP05-20/coord-verify-20261129T215556Z/COORD-VERIFY.md>)。

R2 由总控直接审阅 `e08d4691`（树 `76b8c14e`）及返工证据，结论 **PASS**。核销授权在登记原键前校验 `review-issue-verify` 和本轮冻结评审名单。FB01-011 中 A 为提出人兼主管、C 持独立会签任务时，A 的批准返回 `403 SOD_VIOLATION`，随后 C 仍可按原版本签署。本轮依据执行侧后端定向 3/3、面板 22/22、vue-tsc 和 Vite 原件审阅。[R2 复核原件](<D:/CP6-test-artifacts/WP05-20/coord-verify-r2-commander-20261129/COORD-VERIFY.md>)。

## 有效时间与预算

初轮 11,604 秒，R1 返工 897 秒，累计 **12,501 秒（3 小时 28 分 21 秒）**。L 预算 28,800 秒，剩余 16,299 秒，强制拆分线 43,200 秒。新增拆卡 0。[初轮计时](<D:/CP6-test-artifacts/WP05-20/exec-20261129T183815Z/RECEIPT.md>) · [R1 计时](<D:/CP6-test-artifacts/WP05-20/exec-20261129T223757Z-r1/RECEIPT.md>)。

## 同 PR 台账与采用

Main 线 DEV-1 在同一 Draft PR 登记 WP05-20 卡级 `DONE`。本地合并提交 `11fb79c958abe8332db506422b73df589eb65030` 纳入 `origin/main@cd1cb8649e03e8c50a6ce3c67c288159808b6d1d`，冲突 0。合入受保护 `main` 并核对远端同时包含产品候选 `e08d4691fa0ba58ab0f6230875b2ac8eb08018f7` 和本次台账提交后生效。实际合并 SHA 以 PR 回执为准。[PR #1354](https://github.com/GTX537/CP6/pull/1354)。

PLM-ITER-01 的 `completion_audit` 为 `OPEN_GAPS`。129 条原 AC 中 20 条有本地模拟验收原件，109 条为 `NOT_RUN`，按表中 16 张未完成卡接续。104 条沿用在册归属，TC-PLM-ITER-01-007、011、012、068 和 AC-PLM-ITER-01-006 暂挂 WP05-12 的当前工程源复核，补充卡立卡后改挂。

两条持久 OA 必需修订已有本卡 Main ITER 正反例原件，含真实 VER 的跨消费者联验为 `NOT_RUN`，由 WP05-22 接续。ENG-REV-01 原挂 WP05-20 的八条工程联验回到 WP05-12 的准确来源、重复决定与撤回及真实冻结回执，共享 AC-PLM-FB01-005 由 WP05-15 接续客户原单版本。
