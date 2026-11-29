# WP05-11 工程源固定证明与完整性检查

> 同一 PR 的 WP05-11 卡级 DONE 台账候选，生效条件见下文。[PR #1353](https://github.com/GTX537/CP6/pull/1353)

## 总控独立复核

总控 R1 为 `FAIL`。使用同一候选的两道不同工序复核，确认范围只覆盖首道，第二道却取得 `EXACT_OPERATION_INPUT`，整次 CheckRun 为 `PASS`。R1 在 `e455f12b` 补跑修正轮遗漏的 19 项直接消费者用例，19/19 通过。[R1 回执](<D:/CP6-test-artifacts/WP05-11/coord-verify-20261129T181240Z/COORD-VERIFY.md>)、[补跑 TRX](<D:/CP6-test-artifacts/WP05-11/coord-verify-20261129T181240Z/gap.trx>)。

总控 R2 为 `PASS_WITH_NITS`。远端候选 `e9a5f3b128cacb55737f1f164b2ef7a77e6d8287`，树 `726f304458109ae9877f2c52ad640820ad948340`，受验产品 `bef68ac3787b8a9d28c82241b52e342a57c99308`。同构反例保留首道完整证明，第二道逐工序判定范围错配，整次 `BLOCK`。混合旧轮的第二道被认定来源已变，整次 `BLOCK`。独立受验环境为 .NET SDK 10.0.404 Release、隔离 PostgreSQL 18.6 和 SIMULATED 数据。[R2 回执](<D:/CP6-test-artifacts/WP05-11/coord-verify-r2-20261129T203412Z/COORD-VERIFY.md>)。

| R2 独立验证 | 通过／执行 | 原件 SHA-256 |
| --- | ---: | --- |
| [定向 TRX](<D:/CP6-test-artifacts/WP05-11/coord-verify-r2-20261129T203412Z/targeted.trx>) | 9/9 | `5eae76ad3f6e0f9b5e41fbf5c40092b9d04b736956eb368b61cabf58095ace44` |
| [自构 TRX](<D:/CP6-test-artifacts/WP05-11/coord-verify-r2-20261129T203412Z/custom.trx>) | 2/2 | `c87bd31cc380ed3a4dcafdcd0670f11af8a4624e6f4da6d5cbe203bed4dabc6d` |

两项非阻塞建议如下。

1. 工具关联页提供按路线版本勾选工序、选择配置及预览范围，替代手填 JSON。
2. 组合测试分别断言错配整次为 `BLOCK`、旧自然语言范围整次为 `UNKNOWN`。R2 已核对保存原件中的实际分类。

按新测试口径，`5dd901e4` 是唯一全量轮。后端 313/318 的三项 HTTP 超时在 `e455f12b` 按原时限复验通过，另两项后端失败及前端 3 个断言、1 个收集失败均与固定基线一致。`e455f12b` 定向 155/155、组件 20/20、vue-tsc、Vite 通过，另计总控补跑 19/19。返工定向 106 个不同后端用例取 `07037b84` 的 104 个通过结果和 `bef68ac3` 的同名两项复验。页面 54/54、vue-tsc 与 Vite 在 `07037b84` 执行，按同一 `cp6.web` 子树复用。[R2 证据核对](<D:/CP6-test-artifacts/WP05-11/coord-verify-r2-20261129T203412Z/evidence-audit.json>)。

## 有效时间与预算

| 执行轮次 | 有效秒数 | 依据 |
| --- | ---: | --- |
| 初轮 | 18,869 | [最终状态 elapsedSeconds](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-state.json>) |
| R1 返工 | 6,327 | [最终状态 reworkSeconds](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/final-state.json>) |

执行侧累计 **25,196 秒（6 小时 59 分 56 秒）**，采用 R1 最终状态的 `cumulativeSeconds`。L 预算 28,800 秒，余 3,604 秒，新增拆卡 0。计划累计 556,167.051 秒，登记关闭卡 89 张。

## 卡级台账生效

WP05-11 按 PR #1353 登记卡级 DONE。9 个直接前置及递归依赖、拆分余卡共 33 项全部 DONE。登记前 fetch 核实 `origin/main@b5a2c7fbc395dbea53a01d8bf1750df5a34273d9` 已由 `34c55ed64d84a38efb37e47e364034a4535eae23` 纳入候选。PR 合入受保护 `main` 并核对远端同时包含产品候选 `e9a5f3b128cacb55737f1f164b2ef7a77e6d8287` 和本次台账提交后生效，实际合并 SHA 以 PR 回执为准。迁移数为 0。[严格前置原件](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/inputs.json>)。

ENG-REV-01 的 `completion_audit` 为 `OPEN_GAPS`。114 条原场景中，TC-ENG-REV-01-018 和 AC-PLM-FB01-025 有 SIMULATED PASS 原件。112 条原场景和 8 条完整必需修订保持 `NOT_RUN`，按下文逐条接续。AC-ENG-REV-01-001、TC-ENG-REV-01-001／002 暂挂同目标的后继卡 WP05-12，补充卡立卡后改挂。采购成品的实际用途由 WP05-32／42 接续。[逐条核对](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/ac-reassignment.json>)。

共享场景 AC-PLM-FB01-025 在 ENG-PROD-01 的完整出口保持 `NOT_RUN`。技术检查采用本卡模拟原件，主归属接续至 WP05-12 核对冻结，实际用途接续 WP05-32／42。 [原接续记录](../WP05-10/DELIVERY.md#原-ac-与接续)。

本次台账提交保留在本地 `codex/wp05-11`，DEV-2 继续由 `CP6-EXEC` 持有。下文保留执行侧交接各轮记录。

## 总控返工 R1 交付

总控原反例在第二道工序留下了肯定项。本轮对每个发生位置单独读取双方确认的不可变提案范围，再按原合同核当轮决定及应用回执。[总控反例 TRX](<D:/CP6-test-artifacts/WP05-11/coord-verify-20261129T181240Z/custom.trx>)。

原分支头 `987ff1a8633eca223e1faedfa5bce0da6838ad66`，合入指定主线 `b5a2c7fbc395dbea53a01d8bf1750df5a34273d9` 的双亲合并提交 `34c55ed64d84a38efb37e47e364034a4535eae23`。产品与首轮定向提交 `07037b849132c60cc8b6ab12ec37196e2c5fcf0d`，源码树 `e9546bacf184d0fa58412c3dcb312402683da637`。夹具修正提交 `bef68ac3787b8a9d28c82241b52e342a57c99308`，源码树 `66a1eebc92b1b64c785dd6ddfe06d7b76afa0da6`。两树仅有组合测试的夹具顺序不同。产品、页面及其他用例相同，两次签出各自核对全部 Git blob 和根 Directory.Build.props。[首轮定向快照](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/before-fixture-r1-source.json>)、[夹具修正快照](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-source.json>)。

| 修正位置 | 判定与影响 |
| --- | --- |
| `ToolAssociationOwnerV1.EngineeringCheck.cs:22`、`ToolAssociationOwnerV1.EngineeringCheck.cs:80` | 沿用 WP05-06 原提案的两个适用范围字段。工程检查读取双方原文确认的 JSON。工艺范围包含准确工艺引用 routing 与 occurrenceIds，配置范围为准确配置引用。系统逐项核 Owner、ID、版本、摘要及当前位置。旧自然语言缺少版本证明时给出 UNKNOWN，明确位置、版本或配置不匹配给出 BLOCK。旧原件与回执摘要保持可读。 |
| `EngineeringSourceCheckService.Operations.cs:122`、`EngineeringSourceCheckService.Operations.cs:111` | 将本次发生位置、工艺和配置交给 Owner 固定。仅当本位置子项及工艺原件中指向该位置的技术缺项全部消解时生成 EXACT_OPERATION_INPUT。缺项携带具体工序路径，未证明的工序阻止整体 PASS。 |
| `ToolAssociationPanel.vue:45` | 在原提案表单说明两种准确引用的填写方式。沿用原接口、两方确认、CAS、原命令和读写权限。 |
| `Wp0511SourceCheckPostgreSqlTests.cs:174`、`Wp0511SourceCheckPostgreSqlTests.cs:435` | 使用同一路线两道工序核对范围与工序质量缺项。另在 CheckRun 已插入后于原命令日志处注入 40001，核实整笔重试、同键回读与唯一原件。 |

**其他来源核对。** 工艺 Owner 在 `EngineeringRoutingOwnerV1.Sources.cs:127` 逐道核对质量规格和参数，`EngineeringRoutingOwnerV1.Evidence.cs:52` 核批准引用、要求 ID、适用性、量纲单位、方法及值域。修正前局部完成标记只看工具，可掩盖已有的工序质量缺项。本轮给第二道单独增加缺少质量依据的参数，验证第一道仍取得完整标记、第二道留下该参数的缺项。BOM Owner 对每个物料发生位置核实工艺位置存在性，输出关系在 `EngineeringSourceCheckService.OutputRelations.cs:45` 以组成路径和物料位置核对映射。输出关系对准确路线逐位置收齐完整标记后才消解下游缺项，资源目录也按同一工序加载。

| 双 Role 场景 | 第一道完整 | 第二道完整 | CheckRun | 定位码与模拟原件 |
| --- | --- | --- | --- | --- |
| 全部工序 | 是 | 是 | PASS | EXACT_OPERATION_INPUT，[保存的范围、双 Role 与 CheckRun](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-wp0511/operation-scope-745f2c0c-8287-4d25-abca-1ce0c37caa9d.json>) |
| 仅第一道 | 是 | 否 | BLOCK | TOOL_ASSOCIATION_OPERATION_SCOPE_MISMATCH，[保存的范围、双 Role 与 CheckRun](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-fixture-final/operation-scope-ba02b3d2-1c53-4be6-af41-984de9e06cec.json>) |
| 错误工序 | 否 | 否 | BLOCK | TOOL_ASSOCIATION_OPERATION_SCOPE_MISMATCH，[保存的范围、双 Role 与 CheckRun](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-fixture-final/operation-scope-eac6d7e4-ddab-4137-9b27-be990f403185.json>) |
| 错误路线版本 | 否 | 否 | BLOCK | TOOL_ASSOCIATION_OPERATION_SCOPE_MISMATCH，[保存的范围、双 Role 与 CheckRun](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-fixture-final/operation-scope-97b849e8-a2fc-4b17-91ec-82acd42f8494.json>) |
| 错误配置 | 否 | 否 | BLOCK | TOOL_ASSOCIATION_CONFIGURATION_SCOPE_MISMATCH，[保存的范围、双 Role 与 CheckRun](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-fixture-final/operation-scope-73dbbaaf-0aca-40f8-9bcf-9beb09f262fc.json>) |
| 原自然语言 | 否 | 否 | UNKNOWN | TOOL_ASSOCIATION_OPERATION_SCOPE_REQUIRED，[保存的范围、双 Role 与 CheckRun](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-fixture-final/operation-scope-0c3c10bb-bb33-4627-aafd-b62f4f697e20.json>) |
| 旧轮 | 否 | 否 | BLOCK | TOOL_ASSOCIATION_SOURCE_CHANGED，[保存的范围、双 Role 与 CheckRun](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-fixture-final/operation-scope-edc17414-3af8-409d-99a2-0fb65184bf5a.json>) |

**定向验证。** .NET SDK 10.0.404、Release、隔离 PostgreSQL 18.6 和模拟数据。开发编译曾因 JSON 选项的同名命名空间失败，明确指定原件序列化器后编译通过。首轮组合夹具尝试同时确认同一实物的第二份关联，原 Owner 按独占约束返回 TOOL_ASSOCIATION_ALREADY_CONFIRMED。夹具改为更换旧轮、逐次撤回上一份确认，产品代码保持同一版本。组合用例复验一次。

WP05-08 工艺参数用例在 CapabilitySetup → GrantMachine 保存菜单时出现 23505 / IX_Sys_Menus_MenuKey，尚未调用本次工序核对。固定主线同方法单独通过，本轮修正后同方法亦通过。首次冲突仅在组合运行时观察到，未登记为稳定的主线失败。[固定主线定向 TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/baseline-menu/results.trx>) `73dd8aa4c70f7976e720336c2a285d2eb006e6dc7ce286a7d6251d78cecf37ae`。

| 定向组 | 源码提交 | 通过／执行 | 端口 | TRX 与 SHA-256 |
| --- | --- | ---: | ---: | --- |
| wp0511 | `07037b849` | 8/9 | 55471 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-wp0511/results.trx>) `894455897691e7c9311a2279621b6d532d4eaa0223366ca876afbd011435274e` |
| check | `07037b849` | 26/27 | 55472 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-check/results.trx>) `3c24dbf337a546292eca4a77bc0ca6c36aa0a0a64c8d3acb588e011c7e9f306f` |
| relations | `07037b849` | 42/42 | 55473 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-relations/results.trx>) `4ede072692712c4415563c322576d749f3ac3ff7d2a2656655ee14f29c592134` |
| tools | `07037b849` | 28/28 | 55474 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-tools/results.trx>) `1c13ba1dbcba63dca4a5cafa96fe5c88800b6fb3b561afd05cf9e347fd04ca63` |
| 修正后定向复验 | `bef68ac37` | 2/2 | 55475 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-fixture-final/results.trx>) `60c8820604869d007f07b3140901f0281439bf3d7e7cb1801852dccbc4e129fd` |

共 98 个方法，参数展开后 106 个不同后端用例通过，共执行 106 个，跳过 0。修正影响的全部场景在组合复验中重新执行，其他用例按各自源码树复用。[方法清单](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/groups.json>)、[结果与场景摘要](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/coverage.json>)。

受影响页面 Vitest 只执行一轮，工程检查页 20 项、工具关联页 34 项均通过。强制类型检查和 Vite 生产构建各一次通过。[页面 Vitest](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-vitest/vitest.json>) `34063fcc7a24a22e4faee2b45192b5d5625d535efbe0b7ea8262807c96ecf174`，[vue-tsc](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-type/run.json>)、[Vite](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/r1-vite/run.json>)。

**第三项 HTTP 超时。** 前轮工具规格用例在登录夹具 OrderPriceCorrectionHttpPostgreSqlTests.cs:19 达到原 15 秒上限，当时尚未进入工程检查。前轮固定主线 `365c214e` 与当时的修正候选 `e455f12b` 均在原时限下通过该用例。归入登录夹具／环境时限观察，现有原件无法定位当次变慢的根因，亦无证据指向本卡产品缺陷。本轮沿用派工指定范围。[前轮错误对照](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/comparison.json>)。

**接续责任。** AC-ENG-REV-01-004 改挂 WP05-20 与 WP05-12，分别核送审组成的来源迭代与冻结端的准确引用。TC-ENG-REV-01-007 改挂 WP05-20，核 BOM3、Route2、Doc5 三个版本原件。TC-ENG-REV-01-008 改挂 WP05-12，核 latest、标题、文件名被拒绝。其余联合条目已移除 DONE 的 WP05-19。AC-ENG-REV-01-001、TC-ENG-REV-01-001／002 保留建议新补充卡，各行给出 Main 工程修订与产品身份 Owner 的复验范围。114 条原场景中 2 条既有模拟通过，109 条有未完成卡，3 条建议补卡。8 条修订均有未完成接续。[逐条主线状态核对](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/ac-reassignment.json>)。

相对新主线的完整差异及本轮五个文件均已核对。本卡无新增迁移。DEV-2 保留本地分支 codex/wp05-11。接手时远端任务分支已位于 `987ff1a8`。本轮仅在 DEV-2 本地提交，未推送、建 PR 或执行 finish。[代码范围](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/source-review.json>)、[总差异统计](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/final-diff-stat.txt>)、[工作流检查](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/candidate-workflows.json>)。

截至报告定稿，本轮 6284 秒，加前轮 18,869 秒共 25153 秒。本轮超过 5,400 秒目标。完整执行指定的输出关系与双 Role 回归，并对菜单冲突作一次固定主线对照、对修正夹具作一次复验。所有本轮实例均已停机，55471–55479 无监听，C 盘本轮临时目录已回收。最后提交后的累计秒数、工作区与远端核对见原件。[回收记录](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/cleanup.json>)、[最终席位状态](<D:/CP6-test-artifacts/WP05-11/exec-20261129T184420Z-r1/final-state.json>)。

## 总控返工 R1：实现前的不变量

1. 两个 Role 对同一不可变提案范围的当轮确认，只能用于范围中列明的准确工艺版本、发生位置和配置版本。旧回执中的自然语言范围继续按原字节展示；缺少可核对的版本或位置时，该工序须给出具体缺项。
2. 同一工具出现在两道工序时，各自核对已确认范围。只覆盖第一道时，第一道可以通过，第二道不能产生 `EXACT_OPERATION_INPUT`，整体不能通过。错误路线、配置、位置或已更换的轮次均不能提供本轮证明。
3. 每一项质量参数、物料发生位置、工艺缺项和资源目录只能由相应位置的来源消解。工序尚有未解决的技术缺项时，不能提前向下游报告工序输入完整。冻结消费重新核对这些不变量。

## 前轮本地交付与验证

基线 `365c214ef3c6c9f3c89b343f1496e0f45ed1f03a`。首轮提交 `5dd901e4334b3fe0ebc1c72723ca59bcbc7bc24a`，树 `83adfca1b0cdd3085176d5f2ad8daa31af085058`。修正候选 `e455f12b0ad48e40fbb551babd7457c88242e0a1`，树 `45389a92d41765ea79a35e57b229b7d0cef9f5fa`。两次验收分别按实际源码树登记。[首轮快照](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-web-source.json>)、[修正快照](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-source.json>)、[基线快照](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/main-source.json>)。

SDK 10.0.404、Release、PostgreSQL 18.6，仅回环，数据为 SIMULATED。每份快照逐 Git blob 校对，包含根 Directory.Build.props；同树的 restore、build 和 test 共用 C 盘 artifacts-path。首轮完整范围 281 个方法展开为 318 项，313 通过、5 失败、0 跳过。

| 首轮组 | 方法 | 通过／总数 | 端口 | TRX 与 SHA-256 |
| --- | ---: | ---: | ---: | --- |
| check | 27 | 28/29 | 55471 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-check/results.trx>) `fb050408c6baff79377ab54d020a2b9457e98ba1c70c0d50c76c5c8310a5f8b4` |
| relations | 36 | 42/42 | 55472 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-relations/results.trx>) `7e5d9c74efd5389176faa27dab0ba38e9d0ccbec60faef500864fcd0b6212c2a` |
| engineering | 81 | 92/94 | 55473 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-engineering/results.trx>) `4249d228ff1e4bc4578fa4acd985a3e8bebc0791b0ab8aaa276e52cc5fb822a1` |
| tools | 61 | 66/67 | 55474 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-tools/results.trx>) `bfa7af4996d49879ab996a747085781b3e33446d8696c3ca1e2390901c79f7d0` |
| quality | 36 | 39/39 | 55475 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-quality/results.trx>) `3a350f8d3b12d5ceb44eac743eb47afa1f1b83de8609bfb6fab8d56eb5dfb23b` |
| operations | 20 | 24/25 | 55476 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-operations/results.trx>) `a4b829eaa0d5ea0a6424142cfddd69ff6d6e1ac1ab9c0d024c4dc428ee23c2d0` |
| consumers | 20 | 22/22 | 55477 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-consumers/results.trx>) `910804b757f0e86ba4d652be84def7de189ece334030e60dd5e1a03871324541` |

基线仅对照候选失败的五个方法，3 项通过，2 项同败。[基线 TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/baseline-failures/results.trx>) `ad291b763b614f5ee2d9f6ee6374467551565ae875e3ba22f2585d822e2e1e3e`。

| 首轮未通过用例 | 主线对照与最终处置 |
| --- | --- |
| `EngineeringBaseline_actual_Program_HTTP_freeze_closed_body_CSRF_reads_and_original_cancellation` | 主线通过。首轮 HTTP 超时，修正候选在原 15 秒限制下通过。 |
| `EngineeringRebase_TC018_two_engineers_recover_an_occurrence_conflict_and_adopt_the_newer_frozen_baseline` | 主线通过。首轮 HTTP 超时，修正候选在原 15 秒限制下通过。 |
| `ConfigurationRule_forward_migration_preserves_legacy_configuration_original_candidate_and_grants` | PRE_EXISTING，两树相同的错误原文为 42703: column "AuditAtUtc" of relation "Sys_FieldAuditLogs" does not exist |
| `Tool_specification_actual_HTTP_commands_history_csrf_recovery_and_current_revocation` | 主线通过。首轮 HTTP 超时，修正候选在原 15 秒限制下通过。 |
| `Operations_actual_Program_login_csrf_current_owner_and_transport_contracts` | PRE_EXISTING，两树相同的错误原文为 LOCATION_CONTROL_UNAVAILABLE |

修正后进行一轮影响面复验，共 155 项，155 通过，0 失败，0 跳过。包括完整工程检查和冻结、工程修订／重定基线、工具 HTTP、输出关系、质量／文档及直接消费者。已通过且未受修正影响的首次结果按原树保留。

| 修正组 | 通过／总数 | 端口 | TRX 与 SHA-256 |
| --- | ---: | ---: | --- |
| check | 30/30 | 55474 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-check/results.trx>) `bc096bd33de89bf05ce43fd4f66a79947d7cee35aa2b7eaf7f6cbc0bf254b36d` |
| rebase-tools | 22/22 | 55475 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-rebase-tools/results.trx>) `5f62970b1b1e0d419573fba6e221382026efb9cccaccff3d07a5e760c5782988` |
| relations | 42/42 | 55476 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-relations/results.trx>) `db2eb4d017f7805752203bbb614cd96812471f535e30cba5e3d1ea81da9f4f7e` |
| quality | 39/39 | 55477 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-quality/results.trx>) `caececc3ca934e6945de7893fac541f7444f855e8375460ab232aa5779088dd4` |
| consumers | 22/22 | 55478 | [TRX](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-consumers/results.trx>) `0ba49a81a14d1aee691cd4c9d98c5e83ce164b7be992d7fc3c25466cc720e104` |

前端定向组件 20/20。首轮完整 Vitest 3683/3686 通过，3 项断言失败，0 跳过。独立收集失败另列。修正候选的前端改动仅涉及工序面板的可空引用显示，受影响组件在其源码树另行复验。[首轮 Vitest](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-vitest/vitest.json>) `c9a8380fa0d8142950d3d8de3a23c910d31389d293d798bfefb8dd1931bdc13d`。

[基线 Vitest](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/baseline-vitest/vitest.json>) `44ba65670917b1f3696be49d673cb488420c9a62e1f6bebf13ae4e94768d8980`。以下断言或收集失败在两树错误一致。

- PRE_EXISTING，`src/main.spec.ts / permission preload at application startup does not issue protected requests from login with a stale authenticated marker`。
- PRE_EXISTING，`src/main.spec.ts / permission preload at application startup retains preload on an authenticated workspace`。
- PRE_EXISTING，`src/views/wms/StockQcOwner.spec.ts / <suite>`。
- PRE_EXISTING，`src/views/space/__tests__/SpaceHomeView.spec.ts / Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存`。

首轮 vue-tsc 报告新工序模板两处 TS2532，基线类型检查通过。修正树的受影响组件 20/20、vue-tsc --build --force 和 Vite 生产构建通过。[修正组件 Vitest](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-web/vitest.json>) `bb71544ca53c931cdb35c40355281da64e6f07b203a1183910dbdf6f64becd83`，[首轮类型检查](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-type/run.json>)、[基线类型检查](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/baseline-type/run.json>)、[修正类型检查](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-type/run.json>)、[修正 Vite 构建](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-vite/run.json>)。

[首轮全部方法](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/scope.json>)、[修正复验方法](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-scope.json>)、[逐项错误对照](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/comparison.json>)、[最终判定](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/verified-disposition.json>)。开发中的夹具授权、旧格式命令日志外键及命名空间问题均已修正，开发定向记录不计入已提交候选的最终通过数。

完整差异已审查，未改迁移、FILE 提供者、Program.cs、台账及 WP05-19 互斥文件。[首轮源码审查](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/source-review.json>)、[修正后的完整源码审查](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-review.json>)、[修正后的工作流审查](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-workflows.json>)、[修正候选差异统计](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-diff-stat.txt>)、[交付 HEAD 差异统计](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-diff-stat.txt>)。

从 DEV-2 登记至报告定稿有效经过 18819 秒，提交后核对的累计秒数见最终工作区原件。20 个隔离实例均已停机，55471–55479 无监听，本轮临时目录已回收。DEV-2 仍由 CP6:WP05-11 占用，分支 codex/wp05-11 本地保留供总控复核。远端同名分支与 PR 未创建。[停机、端口及临时目录回收](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/cleanup.json>)、[最终工作区与席位](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/final-state.json>)。

## 开工依据

DEV-2，Main 线，分支 `codex/wp05-11`。远端、工作区及本地跟踪引用同为 `365c214ef3c6c9f3c89b343f1496e0f45ed1f03a`。登记时席位干净，远端同名分支及同卡 PR 均为零。Main:engineering-baseline 与 WP05-19 的迭代和 OA 资源无交集。

本卡扩展现有工程检查、持久原件与可操作入口。验收准确候选、全部当前技术来源与工具共同参加的可复验 CheckRun，以及源不可达时保留旧证据并定位本次 UNKNOWN。仅采用真实 PostgreSQL Owner。缺失最终参加者、历史签名、顺序 GET 或旧 WP0 原型均无法产生肯定冻结输入。后继冻结事务由 WP05-12 验收，现场用途由 WP05-32、WP05-42 验收。

## 实现前固定的不变量

1. 命令固定候选、工作快照、配置、原生来源、政策和可选证明的准确版本。每项结论可从保存的位置、原件、水位、政策或具体缺项复验。批准的品类例外才能给出不适用。
2. 工艺发生位置引用准确的工具规格和资源。以真实技术、实物及当前轮双 Role 的原生证据证明所选关联；以准确能力目录及其生效条件证明资源技术输入。用途、现场许可、评审及最终冻结仍由各自 Owner 决定。
3. 源不可达产生本次具体位置的 UNKNOWN，旧 CheckRun 原件保持原始字节。已知冲突记 BLOCK。缺参加者不能从缓存、签名、早期读取或同型号实例补齐。历史关联按版本截断。
4. 最终点在同一 PostgreSQL 事务复核当前原生参与者、策略、配置、主体、权限、字段和数据范围。源、控制轮次、权限或配置漂移使旧检查失效。最终使用重进各 Owner。
5. 读取详情、列表、原命令和内部消费均按当前租户、主体、对象、动作及字段授权。页面按每类数据全部读权展示；身份或权限版本变化清理数据并丢弃迟到响应。
6. 写入在登记原键之前核对当前可写性。候选引用和 Etag 维护原 CAS，确定性拒绝清除匹配的本次待恢复键，未知结果沿原键恢复。40001 在事务外用同一输入和原键整笔重试，耗尽返回 503 TECHNICAL_RETRY。
7. 仅在确需增加持久结构时前滚迁移；新增函数须收回 PUBLIC EXECUTE，迁移前后原件与有效授权一致。

## 首轮差异与修正不变量

首轮候选的冻结详情与 TC018 冻结请求触及用例原 15 秒上限，固定主线同例通过。工具规格用例在登录时超时，亦列入同条件复验。前端工序模板重复索引可空关联，首轮 vue-tsc 报告两处 TS2532。修正前固定以下条件。

1. 一次事务内，相同租户、主体、资源、动作、范围及版本的权限观察可以在最终授权列表中合并。每个对象、字段、文件和业务源的事务结束回调必须全部执行。不同权限水位分开保留。
2. 当前读取者与检查作者相同时，初次比较可采用本事务已取得的授权；最终决定点仍使用原作者重新取权。读取其他作者的原件始终独立鉴权。
3. 已观察的受控文档原件可直接逐成员复核文件。文件字节验证、当时显示的缺项、最终水位和提交点复核保持原合同。新增用例 `Wp0511_repeated_authority_joins_once_and_runs_each_source_final_check` 核对合并后的授权数与两个来源回调的实际执行数。
4. 工序面板只显示仍存在的关联标识。复验采用原接口、原断言、原 HTTP 超时及相同的受影响组件。

## 前置、接续与变更

按远端提交递归核对 9 个直接前置 S01-02、S02-00、WP02-10、WP02-13、WP05-03、WP05-06、WP05-10、WP05-16、WP09-11。含拆分余卡共 33 项全部 DONE。逐卡条目、114 条原断言及原文摘要保存在 [开工原件](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/inputs.json>)。设计工作簿共 38 张表，逐表内容见 [工作簿快照](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/original-workbook.json>)。

| 改动 | 本卡形成的证明 | 剩余业务出口 |
| --- | --- | --- |
| WP05-06 工具参加 | 工序位置逐一固定技术规格、工程产品、原生版模。指定实物时须固定 WMS 实例的技术字段、准确提案投影、同轮工程与实物两份决定及其应用回执。回执绑定来源、合同、模式版本、采用证据及查询摘要。最终点复核生效区间、当前头、两个原主体和授权。 | FB01-027、AC-E02、PG04-A191 的正式冻结由 WP05-12 承接，后续实际使用及维护资格由 WP05-32、WP05-42、WP10-36 承接。 |
| WP05-10 制造与输出 | 同一候选核对 EBOM、MBOM、Route 及逐输出的独立专业决定。逐物料映射按发生位置匹配。路线、作业文档、工具和能力按工序匹配。未覆盖的位置继续保留缺项。 | FB01-025／026、AC-CFG-004、PG04-A071／A072 进入 WP05-12 最终冻结。PG03-M004 的现场异常由 WP08-08 承接。PG03-A019／A020 的受控版本与现场输入分别由 WP05-12、WP08-01 承接。 |
| 其余原生来源 | 保存选项与组成策略原件、配置与候选原件、质量规格控制水位、受控文档与文件状态、现场、单位与工时基准、资源与能力目录、替代规则、供料与商业物料映射的准确引用。技术来源的原生缺项保存在 pin 内，逐位置裁决另存。 | 状态为 UNKNOWN 或 BLOCK 时，冻结消费入口拒绝该检查。旧版记录按原字节披露，旧证明缺少新增的必需技术来源时须重检。 |
| 存储与事务 | 复用现有 PostgreSQL 不可变记录。每个新 pin 同存水位原文、摘要及本事务参加方式。查看时独立比较原执行主体与当前读取者。外部来源暂缺时仍按对象与字段核历史原件。对无法重建读取权限的原件保留字节并返回拒绝或暂不可用。 | 本卡没有数据库迁移，未执行实际库迁移、发布或部署。 |

## 原生来源登记与最终参加方式

每个实际 pin 记录发生位置、Owner、对象、版本、摘要、原生 schema、原件／获准的证据字段、快照水位原文与 SHA-256。`FINAL_RECHECK` 的依据是本事务复读；`HELD_IN_CURRENT_UOW` 表示本次逐项调用了对应的固定能力。每次冻结消费重新进入 Owner。

| 技术输入 | 原生 schema 或合同 | 当前水位与决定点 |
| --- | --- | --- |
| 候选、工程产品、配置与策略 | 工程修订／候选引用，cp6_engineering_product_v1，cp6_configuration_rule_v1 | 核 Revision、Candidate、Etag 和工作快照摘要。策略核准确版本、当前激活引用、批准状态与适用品类。 |
| EBOM、MBOM、工艺和供料 | cp6_engineering_bom_v1、cp6_engineering_routing_v1、cp6_product_identity_v1 | 核发生位置、准确头与原生缺项。规则、材料映射、商业物料、用量单位及嵌套路线分别参加。 |
| 作业文档和内容 | cp6_controlled_document_v1、cp6_file_content_v1 | 逐成员记录不可变内容引用、摘要、可用状态和状态版本；正向结果复核文件字节。 |
| 质量规格、现场和单位 | cp6_quality_specification_v1、cp6_physical_site_identity_v1、cp6_uom_profile_v1、cp6_uom_time_v1 | 规格记录控制／批准／要求摘要／可用性，合格原件进入质量 HoldExact。现场、单位、基准及依赖按原生版本复核。 |
| 资源与能力目录 | cp6_resource_source_v1、cp6_resource_capability_v1 | 绑定同一工序中的资源、控制状态和批准能力目录，同时核有效条件、时间和输出单位。 |
| 工具规格与版模 | cp6_tool_specification_v1、cp6_plate_mold_source_v1 | 固定技术控制、准确产品和版模原生行版本。仅选规格的工序可形成技术证明。 |
| 选定的实物与当前轮决定 | cp6_tool_instance_v1、cp6_tool_association_v1、两份 Role 自身的 ContractId | WMS 复核实物当前版本和状态，工程端与实物端各自复核此轮原生决定。检查保存 Round、Generation、控制版本、查询及应用摘要。 |
| 逐输出专业采用 | Main.Plm.EngineeringOutputRelationsSource/1 | 独立保留版本原件、控制、策略及资格回执；准确制造组成与逐输出映射通过后调用输出关系 HoldExact。 |

## 对外出口、权限与原命令

下列 HTTP 路径均以 `/api/engineering-source-checks/owner-v1` 为前缀，沿用已认证租户、当前主体及禁止共享缓存的合同。来源读取与最终校验共用实际 PostgreSQL 事务。

| 出口 | 当前授权与返回 | 原命令或并发条件 |
| --- | --- | --- |
| GET scope | 工程修订 query，只返回当前租户与主体 | 无写入 |
| POST commands | 新命令要求工程修订 edit 和行范围，各来源通过自己的 query、对象及字段范围 | 原键、准确 Revision／Candidate／政策和 Etag，新增可选工序绑定；相同键只披露原结果，输入冲突拒绝。40001 整笔最多两次。 |
| GET {id} | 工程修订 query，重新鉴权原件涉及的对象、字段与选定关联，返回原字节及当前新鲜度 | 无写入。原作者或源控制变化使既有 PASS 过期。 |
| GET revisions/{id} | 在租户与修订范围内，逐行独立复核完整读权 | 可选 throughVersion，先按不可变记录中的工作版本截断，再分页；旧客户端省略时保留原查询。 |
| GET operations/{id} | 工程修订 query，只披露本主体同合同原命令。COMMITTED 再走原件权限 | 原键查询 UNKNOWN／COMMITTED／CLOSED |
| POST operations/{id}/close | 查询权及原主体所有权，真实日志操作 | 关闭同一未提交原键。已提交命令按原件读取，40001 保留原键，耗尽返回 503 TECHNICAL_RETRY。 |
| 工程检查页与工序选择 | 按实际 readActions 全集显示。实物关联额外要求规格、版模、工程产品和实物四类读权。身份或权限版本变化时清除内容并忽略迟到结果。 | 仅当前可写候选能登记恢复键。确定性拒绝只清本次键；失联或技术重试保留原键。列表和详情均在所选版本内。 |
| 内部 CandidateSource／HoldExact及冻结消费者 | 按消费事务当前读取主体检查，另复核原检查作者、每项来源和回执。选定工具的两个决定由各自原主体参与。 | HoldExact 要求现行 PASS、准确摘要与最终点再读。原件查看、候选送审及预检均不发现场或发布许可。 |

## 不变量与组合用例

| 验收 | 执行用例 | 修正候选结果 |
| --- | --- | --- |
| 完整自制候选、两道工序、技术规格、独立资源目录与任选当前实物双 Role；另验仅技术规格、缺必需 Route、撤回及不产生许可 | `Wp0511_internal_candidate_holds_operation_catalogue_document_and_current_tool_roles` | 通过 |
| 一次真实 40001 后政策／文档／质量原件分别不可达，当次精确缺项与旧原件字节可复核。撤字段权后拒绝历史读取 | `Wp0511_policy_document_quality_outage_with_retry_keeps_authorized_originals_and_denies_revoked_fields` | 通过 |
| 选定角色原件不可达叠加真实 40001，保留每道工序的准确关联位置与 UNKNOWN | `Wp0511_internal_candidate_holds_operation_catalogue_document_and_current_tool_roles` | 通过 |
| WP0 原型和签名引用无法替代当前原生参加者；撤原作者写权后旧 PASS 失效 | `Wp0511_prototype_and_signed_reference_cannot_substitute_for_a_native_participant` | 通过 |
| Check 与 Close 都用同键整笔重试，冲突耗尽后可查原键，无半次提交 | `Wp0511_serialization_retries_entire_check_and_close_with_the_original_key` | 通过 |
| 旧格式不写回、历史按被查看工作版本截断；真实 HTTP 鉴权、CSRF、CAS、分页及恢复 | `Wp0511_legacy_purchased_check_keeps_exact_bytes_and_requires_live_participants`、`Wp0511_historical_revision_history_excludes_checks_from_later_candidates`、`EngineeringSourceCheck_actual_HTTP_CSRF_strict_input_CAS_history_and_recovery` | 通过 |
| 采购成品有据不适用、同事务变化与跨连接固定、不可达原件保留、租户字段范围边界 | `EngineeringSourceCheck_native_sources_policy_NA_persisted_original_and_same_key_recovery`、`EngineeringSourceCheck_same_UoW_policy_change_is_rechecked_and_rolled_back`、`EngineeringSourceCheck_native_hold_blocks_actual_policy_withdrawal_until_commit`、`EngineeringSourceCheck_tenant_field_scope_and_closed_original_do_not_leak_or_repeat` | 通过 |
| 页面权限变化、原键恢复、确定性拒绝、晚到响应、当前双 Role 绑定与历史截断 | `EngineeringSourceCheckView.spec.ts` | 20/20 通过 |

## 原 AC、TC 与修订验收

ENG-REV-01 共 114 条分配。来源为主册 32 AC、70 TC 及 FB01 原件的 12 条共用 AC。原断言、来源散列及工作簿逐表内容见执行原件。下表按原编号记录，本轮以模拟数据通过 2 条，另 112 条逐条列明缺口与接续责任。下列 8 条修订验收亦逐条保留接续责任。

| 原编号 | 原观察点 | 本轮结果及剩余出口 |
| --- | --- | --- |
| AC-ENG-REV-01-001 | 统一产品身份与技术修订 | 未完成。建议新补充卡，由 Main 工程修订 Owner 主责、产品身份 Owner 配合。覆盖 P100 建立独立 R-B、来源关系、身份不变，以及未解析产品的拒绝。 暂挂 WP05-12，补充卡立卡后改挂。 |
| AC-ENG-REV-01-002 | 新品与改型的来源谱系 | 未完成。须按真实父基线与新品空父的两条谱系复核后继修订。 接续 WP05-12。 |
| AC-ENG-REV-01-003 | 修订、配置、草稿历史分离 | 未完成。须在两个尺寸配置间切换，核对工作快照、越界输入与修订身份。 接续 WP05-39。 |
| AC-ENG-REV-01-004 | 按职责装配精确组成清单 | 未完成。接续 WP05-20、WP05-12。迭代决定应用时须将来源迭代与 BOM3、Route2、Doc5 的 Owner 和版本一并传递，冻结时复查准确清单并拒绝不可解析引用。 |
| AC-ENG-REV-01-005 | 重复物料与发生位置 | 未完成。两个位置的数量、关系和漏位置在最终冻结门联验。 接续 WP05-12。 |
| AC-ENG-REV-01-006 | 配置适用性与例外 | 未完成。采购品技术检查与批准例外在本卡验证，自制品适用性绕过在冻结入口联验。 接续 WP05-12。 |
| AC-ENG-REV-01-007 | 不可变文件证据引用 | 未完成。须在正式冻结前后更换 URL 和文件字节，核对原基线证据状态。 接续 WP05-12。 |
| AC-ENG-REV-01-008 | 预检与最终检查分离 | 未完成。本卡交付同事务预检参加者；正式冻结须重验全部技术头、策略、评审与授权。 接续 WP05-12。 |
| AC-ENG-REV-01-009 | 三方差异与显式重定基线 | 未完成。双冻结基线的 CAS 冲突已按 TC-018 复验；选择保留 BL-A 的正常路径与适用性核验仍待联验。接续 WP05-12。 |
| AC-ENG-REV-01-010 | 送审包绑定技术内容 | 未完成。将同版技术内容绑定迭代评审包，并在最终冻结拒绝旧轮。 接续 WP05-12。 |
| AC-ENG-REV-01-011 | 评审决定及撤回 | 未完成。重复决定与撤回需在当前迭代轮次实际应用。 接续 WP05-20。 |
| AC-ENG-REV-01-012 | 验证前允许冻结受测基线 | 未完成。以评审通过、尚无验证的候选发起冻结，核验不可变基线和独立用途状态。 接续 WP05-12。 |
| AC-ENG-REV-01-013 | 一致快照与防检查后变化 | 未完成。本卡固定来源及参与能力，原场景仍须观察冻结竞争与基线写入。 接续 WP05-12。 |
| AC-ENG-REV-01-014 | 持久冻结回执与部分失败 | 未完成。模拟冻结提交后丢响应，并按原键核回执与原子回滚。 接续 WP05-12。 |
| AC-ENG-REV-01-015 | 业务幂等与来源唯一性 | 未完成。并发不同原键指向同一候选，核对唯一冻结身份。 接续 WP05-12。 |
| AC-ENG-REV-01-016 | 内容摘要协议与可验证清单 | 未完成。技术摘要有定向回归，包级变更与旧审批的完整联验待后续执行。 接续 WP05-12。 |
| AC-ENG-REV-01-017 | 冻结后技术内容不可修改 | 未完成。新修订与旧工单同时存在时检验基线不可变及历史可读。 接续 WP05-12、WP05-41。 |
| AC-ENG-REV-01-018 | 真实冻结回执应用到ITER | 未完成。ITER 应用真实冻结回执并隔离上下文错配。 接续 WP05-12、WP05-20。 |
| AC-ENG-REV-01-019 | 精确基线解析与反latest | 未完成。按订单所指基线解析，并对未指定或歧义状态执行选取规则。 接续 WP05-12、WP05-32。 |
| AC-ENG-REV-01-020 | 验证证据与受测版本关联 | 未完成。对变更前后基线做验证证据覆盖和逐要求复用评价。 接续 WP05-22、WP05-24。 |
| AC-ENG-REV-01-021 | 发布委托与唯一Owner | 未完成。两种用途分别形成实际授权、拒绝及原回执。 接续 WP05-32、WP05-42。 |
| AC-ENG-REV-01-022 | 用途范围与工程约束相交 | 未完成。执行端交叉核对工厂、用途和数量上限。 接续 WP05-32、WP05-33。 |
| AC-ENG-REV-01-023 | Where-used引用与水位 | 未完成。按各 Owner 的实际引用水位做完整及不可达反查。 接续 WP05-25。 |
| AC-ENG-REV-01-024 | 工程变更与并行方案冲突 | 未完成。两个并行变更须有正式 ECO 及显式合并、重送审决定。 接续 WP05-25、WP05-26。 |
| AC-ENG-REV-01-025 | 冻结取消与迟到成功 | 未完成。取消与冻结提交竞争须按冻结原键判定唯一终态。 接续 WP05-12。 |
| AC-ENG-REV-01-026 | 来源证据失效与修复 | 未完成。原文件恢复或新字节替换后核对冻结版本及修复审计。 接续 WP05-12、WP05-17。 |
| AC-ENG-REV-01-027 | 历史工程资料接续 | 未完成。存量工程资料逐类取证、核准映射与冻结；使用真实业务档案另由 Owner 核定。 接续 WP05-12。 |
| AC-ENG-REV-01-028 | 服务端权限与可见范围 | 未完成。本次按当前读权保护 CheckRun，原用例还含基线下载和跨租户负例。 接续 WP05-12、WP05-17。 |
| AC-ENG-REV-01-029 | 受控导出与证据留存 | 未完成。按当前字段掩码导出冻结清单，核原版本、水位及字面单元。 接续 WP05-17。 |
| AC-ENG-REV-01-030 | 技术停用及历史支持 | 未完成。分别处理停用后的新活动和旧工单支持。 接续 WP05-40、WP05-41。 |
| AC-ENG-REV-01-031 | 可解释状态与失败恢复 | 未完成。联验已冻结与 REL 待处理的工作台状态。 接续 WP05-12、WP05-32。 |
| AC-ENG-REV-01-032 | 跨册一致性与留痕 | 未完成。固定双候选和双摘要，与旧 ITER 合同及冻结请求联验。 接续 WP05-12。 |
| TC-ENG-REV-01-001 | 统一产品身份与技术修订，正常/预期路径 | 未完成。建议新补充卡，由 Main 工程修订 Owner 主责。复验 P100 建立 R-B，核对 ProductId、独立 RevisionId、来源关系与页面回读。 暂挂 WP05-12，补充卡立卡后改挂。 |
| TC-ENG-REV-01-002 | 统一产品身份与技术修订，异常/边界路径 | 未完成。建议新补充卡，由 Main 工程修订 Owner 主责、产品身份 Owner 配合。复验未解析产品直接冻结，核对责任方提示与数据库未创建虚拟产品。 暂挂 WP05-12，补充卡立卡后改挂。 |
| TC-ENG-REV-01-003 | 新品与改型的来源谱系，正常/预期路径 | 未完成。须按真实父基线与新品空父的两条谱系复核后继修订。 接续 WP05-12。 |
| TC-ENG-REV-01-004 | 新品与改型的来源谱系，异常/边界路径 | 未完成。须按真实父基线与新品空父的两条谱系复核后继修订。 接续 WP05-12。 |
| TC-ENG-REV-01-005 | 修订、配置、草稿历史分离，正常/预期路径 | 未完成。须在两个尺寸配置间切换，核对工作快照、越界输入与修订身份。 接续 WP05-39。 |
| TC-ENG-REV-01-006 | 修订、配置、草稿历史分离，异常/边界路径 | 未完成。须在两个尺寸配置间切换，核对工作快照、越界输入与修订身份。 接续 WP05-39。 |
| TC-ENG-REV-01-007 | 按职责装配精确组成清单，正常/预期路径 | 未完成。接续 WP05-20。用 BOM3、Route2、Doc5 走一次迭代决定应用，回读候选逐成员版本、Owner 与来源迭代。 |
| TC-ENG-REV-01-008 | 按职责装配精确组成清单，异常/边界路径 | 未完成。接续 WP05-12。以 latest、标题或文件名提交替代准确组成引用，核对冻结入口的拒绝回执及数据库无写入。 |
| TC-ENG-REV-01-009 | 重复物料与发生位置，正常/预期路径 | 未完成。两个位置的数量、关系和漏位置在最终冻结门联验。 接续 WP05-12。 |
| TC-ENG-REV-01-010 | 重复物料与发生位置，异常/边界路径 | 未完成。两个位置的数量、关系和漏位置在最终冻结门联验。 接续 WP05-12。 |
| TC-ENG-REV-01-011 | 配置适用性与例外，正常/预期路径 | 未完成。采购品技术检查与批准例外在本卡验证，自制品适用性绕过在冻结入口联验。 接续 WP05-12。 |
| TC-ENG-REV-01-012 | 配置适用性与例外，异常/边界路径 | 未完成。采购品技术检查与批准例外在本卡验证，自制品适用性绕过在冻结入口联验。 接续 WP05-12。 |
| TC-ENG-REV-01-013 | 不可变文件证据引用，正常/预期路径 | 未完成。须在正式冻结前后更换 URL 和文件字节，核对原基线证据状态。 接续 WP05-12。 |
| TC-ENG-REV-01-014 | 不可变文件证据引用，异常/边界路径 | 未完成。须在正式冻结前后更换 URL 和文件字节，核对原基线证据状态。 接续 WP05-12。 |
| TC-ENG-REV-01-015 | 预检与最终检查分离，正常/预期路径 | 未完成。本卡交付同事务预检参加者；正式冻结须重验全部技术头、策略、评审与授权。 接续 WP05-12。 |
| TC-ENG-REV-01-016 | 预检与最终检查分离，异常/边界路径 | 未完成。本卡交付同事务预检参加者；正式冻结须重验全部技术头、策略、评审与授权。 接续 WP05-12。 |
| TC-ENG-REV-01-017 | 三方差异与显式重定基线，正常/预期路径 | 未完成。双冻结基线的 CAS 冲突已按 TC-018 复验；选择保留 BL-A 的正常路径与适用性核验仍待联验。接续 WP05-12。 |
| TC-ENG-REV-01-018 | 三方差异与显式重定基线，异常／边界路径 | SIMULATED 通过。双工程人员在 BL-A／BL-B 下争写同一发生位置，实际 HTTP 412、同键回读、数据库冲突原件与显式解决均已核对。[本轮场景原件](<D:/CP6-test-artifacts/WP05-11/exec-20261129T125447Z/r1-rebase-tools/tc-018.json>) `5ac09a8382682eeb1319a25223d9521cd0994fd19a1d4473d1f8234b8d8526e1`。 |
| TC-ENG-REV-01-019 | 送审包绑定技术内容，正常/预期路径 | 未完成。将同版技术内容绑定迭代评审包，并在最终冻结拒绝旧轮。 接续 WP05-12。 |
| TC-ENG-REV-01-020 | 送审包绑定技术内容，异常/边界路径 | 未完成。将同版技术内容绑定迭代评审包，并在最终冻结拒绝旧轮。 接续 WP05-12。 |
| TC-ENG-REV-01-021 | 评审决定及撤回，正常/预期路径 | 未完成。重复决定与撤回需在当前迭代轮次实际应用。 接续 WP05-20。 |
| TC-ENG-REV-01-022 | 评审决定及撤回，异常/边界路径 | 未完成。重复决定与撤回需在当前迭代轮次实际应用。 接续 WP05-20。 |
| TC-ENG-REV-01-023 | 验证前允许冻结受测基线，正常/预期路径 | 未完成。以评审通过、尚无验证的候选发起冻结，核验不可变基线和独立用途状态。 接续 WP05-12。 |
| TC-ENG-REV-01-024 | 验证前允许冻结受测基线，异常/边界路径 | 未完成。以评审通过、尚无验证的候选发起冻结，核验不可变基线和独立用途状态。 接续 WP05-12。 |
| TC-ENG-REV-01-025 | 一致快照与防检查后变化，正常/预期路径 | 未完成。本卡固定来源及参与能力，原场景仍须观察冻结竞争与基线写入。 接续 WP05-12。 |
| TC-ENG-REV-01-026 | 一致快照与防检查后变化，异常/边界路径 | 未完成。本卡固定来源及参与能力，原场景仍须观察冻结竞争与基线写入。 接续 WP05-12。 |
| TC-ENG-REV-01-027 | 持久冻结回执与部分失败，正常/预期路径 | 未完成。模拟冻结提交后丢响应，并按原键核回执与原子回滚。 接续 WP05-12。 |
| TC-ENG-REV-01-028 | 持久冻结回执与部分失败，异常/边界路径 | 未完成。模拟冻结提交后丢响应，并按原键核回执与原子回滚。 接续 WP05-12。 |
| TC-ENG-REV-01-029 | 业务幂等与来源唯一性，正常/预期路径 | 未完成。并发不同原键指向同一候选，核对唯一冻结身份。 接续 WP05-12。 |
| TC-ENG-REV-01-030 | 业务幂等与来源唯一性，异常/边界路径 | 未完成。并发不同原键指向同一候选，核对唯一冻结身份。 接续 WP05-12。 |
| TC-ENG-REV-01-031 | 内容摘要协议与可验证清单，正常/预期路径 | 未完成。技术摘要有定向回归，包级变更与旧审批的完整联验待后续执行。 接续 WP05-12。 |
| TC-ENG-REV-01-032 | 内容摘要协议与可验证清单，异常/边界路径 | 未完成。技术摘要有定向回归，包级变更与旧审批的完整联验待后续执行。 接续 WP05-12。 |
| TC-ENG-REV-01-033 | 冻结后技术内容不可修改，正常/预期路径 | 未完成。新修订与旧工单同时存在时检验基线不可变及历史可读。 接续 WP05-12、WP05-41。 |
| TC-ENG-REV-01-034 | 冻结后技术内容不可修改，异常/边界路径 | 未完成。新修订与旧工单同时存在时检验基线不可变及历史可读。 接续 WP05-12、WP05-41。 |
| TC-ENG-REV-01-035 | 真实冻结回执应用到ITER，正常/预期路径 | 未完成。ITER 应用真实冻结回执并隔离上下文错配。 接续 WP05-12、WP05-20。 |
| TC-ENG-REV-01-036 | 真实冻结回执应用到ITER，异常/边界路径 | 未完成。ITER 应用真实冻结回执并隔离上下文错配。 接续 WP05-12、WP05-20。 |
| TC-ENG-REV-01-037 | 精确基线解析与反latest，正常/预期路径 | 未完成。按订单所指基线解析，并对未指定或歧义状态执行选取规则。 接续 WP05-12、WP05-32。 |
| TC-ENG-REV-01-038 | 精确基线解析与反latest，异常/边界路径 | 未完成。按订单所指基线解析，并对未指定或歧义状态执行选取规则。 接续 WP05-12、WP05-32。 |
| TC-ENG-REV-01-039 | 验证证据与受测版本关联，正常/预期路径 | 未完成。对变更前后基线做验证证据覆盖和逐要求复用评价。 接续 WP05-22、WP05-24。 |
| TC-ENG-REV-01-040 | 验证证据与受测版本关联，异常/边界路径 | 未完成。对变更前后基线做验证证据覆盖和逐要求复用评价。 接续 WP05-22、WP05-24。 |
| TC-ENG-REV-01-041 | 发布委托与唯一Owner，正常/预期路径 | 未完成。两种用途分别形成实际授权、拒绝及原回执。 接续 WP05-32、WP05-42。 |
| TC-ENG-REV-01-042 | 发布委托与唯一Owner，异常/边界路径 | 未完成。两种用途分别形成实际授权、拒绝及原回执。 接续 WP05-32、WP05-42。 |
| TC-ENG-REV-01-043 | 用途范围与工程约束相交，正常/预期路径 | 未完成。执行端交叉核对工厂、用途和数量上限。 接续 WP05-32、WP05-33。 |
| TC-ENG-REV-01-044 | 用途范围与工程约束相交，异常/边界路径 | 未完成。执行端交叉核对工厂、用途和数量上限。 接续 WP05-32、WP05-33。 |
| TC-ENG-REV-01-045 | Where-used引用与水位，正常/预期路径 | 未完成。按各 Owner 的实际引用水位做完整及不可达反查。 接续 WP05-25。 |
| TC-ENG-REV-01-046 | Where-used引用与水位，异常/边界路径 | 未完成。按各 Owner 的实际引用水位做完整及不可达反查。 接续 WP05-25。 |
| TC-ENG-REV-01-047 | 工程变更与并行方案冲突，正常/预期路径 | 未完成。两个并行变更须有正式 ECO 及显式合并、重送审决定。 接续 WP05-25、WP05-26。 |
| TC-ENG-REV-01-048 | 工程变更与并行方案冲突，异常/边界路径 | 未完成。两个并行变更须有正式 ECO 及显式合并、重送审决定。 接续 WP05-25、WP05-26。 |
| TC-ENG-REV-01-049 | 冻结取消与迟到成功，正常/预期路径 | 未完成。取消与冻结提交竞争须按冻结原键判定唯一终态。 接续 WP05-12。 |
| TC-ENG-REV-01-050 | 冻结取消与迟到成功，异常/边界路径 | 未完成。取消与冻结提交竞争须按冻结原键判定唯一终态。 接续 WP05-12。 |
| TC-ENG-REV-01-051 | 来源证据失效与修复，正常/预期路径 | 未完成。原文件恢复或新字节替换后核对冻结版本及修复审计。 接续 WP05-12、WP05-17。 |
| TC-ENG-REV-01-052 | 来源证据失效与修复，异常/边界路径 | 未完成。原文件恢复或新字节替换后核对冻结版本及修复审计。 接续 WP05-12、WP05-17。 |
| TC-ENG-REV-01-053 | 历史工程资料接续，正常/预期路径 | 未完成。存量工程资料逐类取证、核准映射与冻结；使用真实业务档案另由 Owner 核定。 接续 WP05-12。 |
| TC-ENG-REV-01-054 | 历史工程资料接续，异常/边界路径 | 未完成。存量工程资料逐类取证、核准映射与冻结；使用真实业务档案另由 Owner 核定。 接续 WP05-12。 |
| TC-ENG-REV-01-055 | 服务端权限与可见范围，正常/预期路径 | 未完成。本次按当前读权保护 CheckRun，原用例还含基线下载和跨租户负例。 接续 WP05-12、WP05-17。 |
| TC-ENG-REV-01-056 | 服务端权限与可见范围，异常/边界路径 | 未完成。本次按当前读权保护 CheckRun，原用例还含基线下载和跨租户负例。 接续 WP05-12、WP05-17。 |
| TC-ENG-REV-01-057 | 受控导出与证据留存，正常/预期路径 | 未完成。按当前字段掩码导出冻结清单，核原版本、水位及字面单元。 接续 WP05-17。 |
| TC-ENG-REV-01-058 | 受控导出与证据留存，异常/边界路径 | 未完成。按当前字段掩码导出冻结清单，核原版本、水位及字面单元。 接续 WP05-17。 |
| TC-ENG-REV-01-059 | 技术停用及历史支持，正常/预期路径 | 未完成。分别处理停用后的新活动和旧工单支持。 接续 WP05-40、WP05-41。 |
| TC-ENG-REV-01-060 | 技术停用及历史支持，异常/边界路径 | 未完成。分别处理停用后的新活动和旧工单支持。 接续 WP05-40、WP05-41。 |
| TC-ENG-REV-01-061 | 可解释状态与失败恢复，正常/预期路径 | 未完成。联验已冻结与 REL 待处理的工作台状态。 接续 WP05-12、WP05-32。 |
| TC-ENG-REV-01-062 | 可解释状态与失败恢复，异常/边界路径 | 未完成。联验已冻结与 REL 待处理的工作台状态。 接续 WP05-12、WP05-32。 |
| TC-ENG-REV-01-063 | 跨册一致性与留痕，正常/预期路径 | 未完成。固定双候选和双摘要，与旧 ITER 合同及冻结请求联验。 接续 WP05-12。 |
| TC-ENG-REV-01-064 | 跨册一致性与留痕，异常/边界路径 | 未完成。固定双候选和双摘要，与旧 ITER 合同及冻结请求联验。 接续 WP05-12。 |
| TC-ENG-REV-01-065 | 业务幂等与来源唯一性，并发两笔真实冻结。 | 未完成。并发不同原键指向同一候选，核对唯一冻结身份。 接续 WP05-12。 |
| TC-ENG-REV-01-066 | 一致快照与防检查后变化，在最终检查与冻结提交间改变原生来源。 | 未完成。本卡固定来源及参与能力，原场景仍须观察冻结竞争与基线写入。 接续 WP05-12。 |
| TC-ENG-REV-01-067 | 持久冻结回执与部分失败，清理技术 Inbox 后重放长期业务回执。 | 未完成。模拟冻结提交后丢响应，并按原键核回执与原子回滚。 接续 WP05-12。 |
| TC-ENG-REV-01-068 | 服务端权限与可见范围，撤权后按冻结原键查询。 | 未完成。本次按当前读权保护 CheckRun，原用例还含基线下载和跨租户负例。 接续 WP05-12、WP05-17。 |
| TC-ENG-REV-01-069 | 内容摘要协议与可验证清单，只更正评审评论并比较两种摘要。 | 未完成。技术摘要有定向回归，包级变更与旧审批的完整联验待后续执行。 接续 WP05-12。 |
| TC-ENG-REV-01-070 | 发布委托与唯一Owner，从 MES／REL 对已冻结未发布对象尝试量产。 | 未完成。两种用途分别形成实际授权、拒绝及原回执。 接续 WP05-32、WP05-42。 |
| AC-PLM-FB01-001 | 计划已建但无试制许可 | 未完成。VER 已建计划但未获 REL 许可，实际验证制造门。 接续 WP05-22、WP05-32。 |
| AC-PLM-FB01-002 | 变化通知不是复用决定 | 未完成。变化通知仍待逐要求复用评价。 接续 WP05-24。 |
| AC-PLM-FB01-003 | 正常各段独立交接 | 未完成。联验 H42／43／44／46 的各段原事实。 接续 WP05-23、WP05-35、WP05-36。 |
| AC-PLM-FB01-004 | 集合不是来源包 | 未完成。在冻结交接读回原需求包、成员与双候选／双摘要。 接续 WP05-12。 |
| AC-PLM-FB01-005 | 新要求不覆盖在审版 | 未完成。新需求到达时保持在审输入的原版本。 接续 WP05-20。 |
| AC-PLM-FB01-006 | 泛digest不能补双摘要 | 未完成。旧泛摘要经真实评审和冻结合同验其拒绝。 接续 WP05-12。 |
| AC-PLM-FB01-013 | 新规则不改旧Baseline | 未完成。旧基线的固定配置与新活动的现行配置独立解析。 接续 WP05-12、WP05-39。 |
| AC-PLM-FB01-014 | MATCH无REL许可 | 未完成。配置匹配后仍须经过用途及制造准入。 接续 WP05-32、WP05-42。 |
| AC-PLM-FB01-015 | 历史采用与当前受阻并存 | 未完成。旧采用回执和新活动限制须在同一工作台可查。 接续 WP05-35、WP05-36。 |
| AC-PLM-FB01-025 | 采购成品的有据例外 | SIMULATED 通过。 `EngineeringSourceCheck_native_sources_policy_NA_persisted_original_and_same_key_recovery`。本卡直接验证采购成品的政策版本、BOM／Route 不适用与完整规格，后续实际用途另验。 用途接续 WP05-32、WP05-42。 |
| AC-PLM-FB01-026 | 自制工艺缺失不是例外 | 未完成。自制品缺工艺的检查门已覆盖；通过冻结入口重放才完成原场景。 接续 WP05-12。 |
| AC-PLM-FB01-027 | 工具规格与实例分开 | 未完成。本卡区分固定技术规格和所选实物关联；正式冻结、未来实例实际使用及维护资格仍待验。 接续 WP05-12、WP05-32、WP05-42。 |

四项设计处置的八条正反例按原修订目录核对。

| 修订验收编号 | 本卡边界与待验出口 |
| --- | --- |
| DR-PE-HANDOFF-NAMESPACE::PE-HANDOFF-NAMESPACE-POS | 未完成。命名空间及 H41 真实回执由 WP05-12 跨册验收。 |
| DR-PE-HANDOFF-NAMESPACE::PE-HANDOFF-NAMESPACE-NEG | 未完成。命名空间及 H41 真实回执由 WP05-12 跨册验收。 |
| DR-PE-ENG-MULTI-OUTPUT-MANIFEST::PE-ENG-MULTI-OUTPUT-MANIFEST-POS | 未完成。逐输出技术关系参与预检，WP05-12 验收同事务基线绑定及旧基线拒绝补造。 |
| DR-PE-ENG-MULTI-OUTPUT-MANIFEST::PE-ENG-MULTI-OUTPUT-MANIFEST-NEG | 未完成。逐输出技术关系参与预检，WP05-12 验收同事务基线绑定及旧基线拒绝补造。 |
| DR-PE-ENG-TOOL-OWNER-PARTICIPANT::PE-ENG-TOOL-OWNER-PARTICIPANT-POS | 未完成。当前工具双 Role 与同事务参加在本卡实测，WP05-12 验收最终冻结竞争。 |
| DR-PE-ENG-TOOL-OWNER-PARTICIPANT::PE-ENG-TOOL-OWNER-PARTICIPANT-NEG | 未完成。当前工具双 Role 与同事务参加在本卡实测，WP05-12 验收最终冻结竞争。 |
| DR-PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME::PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-POS | 未完成。完整专业采用及现场资格由 WP05-32／42 联验。 |
| DR-PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME::PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-NEG | 未完成。完整专业采用及现场资格由 WP05-32／42 联验。 |

WP05-11 READY-FOR-REVIEW
