# WP08-17　MES 原执行意图

**首轮执行结果。** 后端 216/226，10 项在开工主线逐项同败，错误文本完全相同。本卡 2 项 PostgreSQL 组合用例、WP05-12 的 25 项工程冻结与 REL 用例全部通过。首次全量 Vitest 已收集的断言为 3783/3786，另有两个文件收集失败。三个失败断言与一个收集错误在主线复现。余下一个收集回归及一个类型错误已修正，三个直接调用规格 22/22、全项目类型检查和 Vite 构建通过。完整 MES-WO-01 的 121 项原验收逐条接续见文末。

## 卡级登记

WP08-17 在 Main 线 DEV-2 的 `codex/wp08-17` 登记卡级 DONE。总控已登记 Draft PR，交付候选为 `10c2d83af43c2272d088fbff8238695b0f5831e3`。fetch 后核实 `origin/main` 仍为开工基线 `44ef0b93caad9934ac18b432f4a87a2099dd712d`。PR #1359 合入受保护 main，并核对远端同时包含产品候选和本次台账提交后生效。实际合并 SHA 和合并后冒烟以总控回执为准。[PR #1359](https://github.com/GTX537/CP6/pull/1359)

本卡新增 PostgreSQL 前滚迁移 `20261201070000_MesExecutionIntent`，已用隔离 PostgreSQL 18.6 和模拟业务数据验证。实际环境迁移、发布及部署分别按授权执行。

MES-WO-01 保持 PLANNED。83 项 WO-AC、32 项 WO-R1-AC、6 段必需场景及 8 项必需修订运行场景均为 NOT_RUN。WP08-03 承接真实建单与回绑，WP05-33 承接 REL 预约，WP05-30 承接 DEV Claim，WP08-18 承接联合生产准入。WO-AC-079 导出撤权暂挂 WP08-03，补充卡立卡后改挂。[原 AC 逐条出口](#原-ac-逐条出口)

## 总控独立复核

首轮 `coord-verify-20261201T091313Z` 对 `e64195ee` 判定 FAIL。前滚把意图写权绑定到旧工单 INSERT，旧工单只读的最小业务登录登记和关闭时遇到新增对象的 42501。手动查键后发起关闭，收到确定拒绝时面板仍锁住原键。[首轮复核原件](<D:/CP6-test-artifacts/WP08-17/coord-verify-20261201T091313Z/COORD-VERIFY.md>)

R2 `coord-verify-r2-20261201T102014Z` 判定 PASS，两项阻塞均已闭合。受验产品提交为 `cafe9dcc64cfa6df12e9116ec30aba193702c3b8`，树为 `bde4ebb4525d8ba1e97929b2e90fd93b55a3e958`，交付候选与该提交只差 DELIVERY。总控各复跑一次首轮自构业务和页面场景。最小业务登录在前滚后通过登记、同键回放、关闭和事务内参加者，本卡新增对象的 42501 为 0。确定拒绝解锁匹配键，跨标签的新键和断网时的原键均保留。503 保留原键复用 R1 面板证据。[R2 复核原件](<D:/CP6-test-artifacts/WP08-17/coord-verify-r2-20261201T102014Z/COORD-VERIFY.md>)

| R2 原件 | 通过 / 执行 | SHA-256 |
|---|---:|---|
| 复核回执 | PASS | `15109b9d581e2126f06b035098e70262e5334e8a927aa27c254bb17fc091f5b3` |
| 最小登录前滚、登记及关闭 | 1 / 1 | [TRX](<D:/CP6-test-artifacts/WP08-17/coord-verify-r2-20261201T102014Z/business-pg/results.trx>) · `495933936fd8b70a3434a2b9e5c772a39ec4f3b70b18bbbbc75ac6b3a8ae268f` |
| 面板关闭及原键恢复 | 1 / 1 | [Vitest JSON](<D:/CP6-test-artifacts/WP08-17/coord-verify-r2-20261201T102014Z/self-page/vitest.json>) · `90e0706df31316e5a225d1dcd4e7bdc610b26c11456d99e7e18c8b71913dcb3e` |

## 有效时间与预算

| 执行轮次 | 有效秒数 | 累计秒数 | 计时原件 |
|---|---:|---:|---|
| 首轮全量及修正后定向复验 | 10,508.883 | 10,508.883 | [首轮 FINAL.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/FINAL.json>) |
| R1 两项返工及定向复验 | 1,500.475 | 12,009.358 | [R1 FINAL.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T094750Z-r1/FINAL.json>) |

执行侧按 R1 最终回执累计登记 12,009 秒，在 M 预算 14,400 秒之内。执行侧全量运行一次，后续按受影响范围定向复验。总控 R2 复跑两项阻塞并复用同一产品树的 R1 定向原件。

## R1 返工

起点 `e64195ee`，主线 `44ef0b93`。修前复核已在业务登录与手动查键的实际入口复现两项阻塞。[总控复核原件](<D:/CP6-test-artifacts/WP08-17/coord-verify-20261201T091313Z/COORD-VERIFY.md>)

1. 工单是意图的只读来源。业务登录持有原操作日志追加权和准确工程来源列的读权时，前滚应赋予本卡两张表的登记、回读和锁函数的执行权。仅有读取能力的角色保持只读，PUBLIC 无新增权限。
2. 手动查到 PENDING 后，关闭仍先保存本次原键。确定拒绝只释放当前作用域内与本次相符的原键。其他标签页写入的新键、断网及结果未知时的原键继续用于恢复。

### R1 修正与覆盖

产品提交 `cafe9dcc64cfa6df12e9116ec30aba193702c3b8`，验证树 `bde4ebb4525d8ba1e97929b2e90fd93b55a3e958`。锁定还原与 Release 编译退出 0。测试从该提交逐 Git blob 校验导出，包含根 Directory.Build.props，使用 .NET SDK 10.0.404、Node 20.19.0 和 PostgreSQL 18.6。本轮只运行派工指定的定向验证。

| 改动文件与决定点 | R1 实际覆盖 |
|---|---|
| `CP6.Persistence.PostgreSql/Migrations/Core/20261201070000_MesExecutionIntent.cs:49` | 旧工单 SELECT 和原操作日志 SELECT 维持读取入口，以日志 INSERT 和工程委托、基线所需列的 SELECT 识别意图写者。只为该写者授予两张意图表的 INSERT 和 hold 的 EXECUTE。新增前滚用例还验证只有日志追加或只有工程读取的对照角色均无这些写权限，PUBLIC 无 schema USAGE 或 hold EXECUTE。 |
| `CP6.Tests/Mes/ExecutionIntentPostgreSqlTests.cs:189`、`:279` | 两个前滚用例共用非属主登录夹具。旧工单只授 SELECT，工程来源只授指定列。新增 `Wp0817_R1_read_only_work_order_login_registers_replays_holds_and_closes_after_upgrade` 从 main 最后一项迁移前滚，前后均检查旧工单的表级、列级写权。实际业务登录承接登记、回放和关闭 HTTP，核对相同预留根、原字节、终态，并在自身同一事务调用 ReadOriginalAsync 和 HoldPendingAsync。工单计数为零。 |
| `cp6.web/src/views/mes/work-order/ExecutionIntentPanel.vue:156` | 登记和关闭均在浏览器锁内调用 sendWithSavedKey。写前保存原键，确定拒绝后核对身份及当前保存键，再释放匹配键并刷新输入。未明结果继续按原键恢复。 |
| `cp6.web/src/views/mes/work-order/ExecutionIntentPanel.spec.ts:70` | 从空保存区手动查询 PENDING 原件。分别验证匹配 403 后输入解锁、另一标签写入的新键在 403 后保留、断网与 HTTP 503 后原键保留。每项均断言提交的是原 CAS 身份，发送时键已落盘，并核对最终输入值及可编辑性。原 4 项面板断言全部保留。 |
| `docs/development/evidence/WP08-17/DELIVERY.md` | 记录修前复核、提交树、定向结果、原件和工时。原 AC 的 121 个剩余出口沿用首轮逐条记录。 |

### R1 定向复验

| 测试与构建 | 结果 | 原件及 SHA-256 |
|---|---:|---|
| PostgreSQL，原 `Wp0817_original_replay_conflict_unknown_close_and_participant_serialize_with_whole_transaction_retry`、原 `Wp0817_main_upgrade_minimal_source_login_and_HTTP_preserve_original_bytes_and_check_current_access`，以及新增的 R1 业务登录用例 | 3/3 | [TRX](<D:/CP6-test-artifacts/WP08-17/exec-20261201T094750Z-r1/r1-pg/results.trx>) · `7d05a543195bad53d8ff775592d7337577350f8d30db1a6b210d180914146a49` |
| Vitest，ExecutionIntentPanel 8/8、WorkOrderCreationOwner 7/7、OperationsOwner 11/11 | 26/26 | [Vitest JSON](<D:/CP6-test-artifacts/WP08-17/exec-20261201T094750Z-r1/r1-web/vitest.json>) · `6c814aa7d96b813e22ab0cb938c3e09908a44c7a771c07cf67be79c5ccfc35b5` |
| 全项目 `vue-tsc --build --force` | 退出 0 | [类型检查](<D:/CP6-test-artifacts/WP08-17/exec-20261201T094750Z-r1/r1-types/output.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| Vite build | 退出 0 | [构建日志](<D:/CP6-test-artifacts/WP08-17/exec-20261201T094750Z-r1/r1-vite/output.log>) · `0825df3910b4db50a671eafe04e959f261d58a485b6e3b7d28c099647da17d74` |

前滚、原字节回放、参加者、关闭竞争和 40001 由三个 PostgreSQL 用例覆盖。登记和关闭共用恢复逻辑，因此重验面板全部用例及两个直接调用规格。其余 Owner、控制器、路由、原创建入口和底层交易协议在 R1 均无差异，按返工卡复用首轮完整回归及总控的十项主线同败对照。隔离实例日志中权限拒绝诊断为 0，回环端口 55471 已释放，55471–55479 均无监听。本轮 C 盘临时树、构建输出及隔离库已回收。[PostgreSQL 原始日志](<D:/CP6-test-artifacts/WP08-17/exec-20261201T094750Z-r1/r1-pg/postgres.log>) · [验证索引](<D:/CP6-test-artifacts/WP08-17/exec-20261201T094750Z-r1/verification.json>) · [回收核对](<D:/CP6-test-artifacts/WP08-17/exec-20261201T094750Z-r1/cleanup.json>)

DEV-2 保留 `CP6:WP08-17`，分支 `codex/wp08-17`。本轮只作本地提交。交付 HEAD 与树、相对 `04245bf5d` 的完整 diff --stat、计时及空的 status --porcelain 见提交后记录。[最终交接记录](<D:/CP6-test-artifacts/WP08-17/exec-20261201T094750Z-r1/FINAL.json>)

### R1 差异

`git diff --stat 04245bf5d..HEAD`

```text
.../Core/20261201070000_MesExecutionIntent.cs      |   8 +-
 CP6.Tests/Mes/ExecutionIntentPostgreSqlTests.cs    | 118 +++++++++++++++--
 .../mes/work-order/ExecutionIntentPanel.spec.ts    |  32 +++++
 .../views/mes/work-order/ExecutionIntentPanel.vue  |  36 ++++--
 docs/development/evidence/WP08-17/DELIVERY.md      | 143 +++++++++++++++++++++
 5 files changed, 309 insertions(+), 28 deletions(-)
```

## 入口与验收边界

Main DEV-2，基线 `44ef0b93caad9934ac18b432f4a87a2099dd712d`。原卡目标 MES-WO-01。开工前核对远端 main、同名分支及 PR、互斥文件和两个开发席位。S01-02、S01-07、S02-00、WP02-03、WP02-10、WP02-13、WP05-12 连同递归前置和拆分余卡共 62 项 DONE。DEV-1 在途 WP05-32，负责 REL 用途许可。

WP05-12 提供冻结的工程基线及用途委托原件。以工程发起的准备请求为本卡可用来源，保存 MES 原请求、准确来源与快照引用、现场、请求范围、原主体及预留根身份。正验覆盖无预约 PENDING、零业务效果、REL/DEV 读取同一份意图。负验覆盖同键异体、提交未知、关闭与准入竞争。真实创建、源及各专业 Owner 的最终联合授权、创建回执回绑分别接续 WP08-03、WP05-33、WP05-30、WP08-18。现有工单创建入口继续执行 WP05-12 无用途许可拒绝合同。

## 实现前固定的不变量

1. 租户、部署环境和主体由服务端确定。执行键与发起 Owner 定位唯一意图。同键同字节返回原登记回执；异体 409。禁止换键绕开同一准确来源份额。数量按十进制文本验证。
2. 工程来源取自 WP05-12 准确委托，基线版本、摘要、现场、用途取自其固定内容。请求份额只表达所需范围。登记与原回执、审计原子提交，预留身份永久固定，WO、库存、材料、额度效果均为零。
3. 原登记回执与当前状态分别读取。未观察到原键、数据库提交结果未知、已有 WO 缺少原回执时，只允许继续按原键核查。只在持有同一意图的事务锁并确认未建时永久关闭。关闭和最终准入共用同一行；迟到参加者不能重新开放。
4. REL/DEV 读取原意图及最终参加者在调用方的真实 PostgreSQL 事务中核对原键、完整内容身份、预留根与当前状态。真实 WO 和创建回执的写者是 WP08-03。不得将读到意图或获得参加者响应作为投产许可。
5. 每个出口检查当前主体、租户、环境、动作、对象与实际披露字段。对外只返回请求所需技术引用，原工程内容遵循其 Owner 读取协议。最终授权采用 WP02-10 已交付的同连接检查。运行时的业务锁限于意图表或具体行。
6. 所有本卡写入口在 40001 时从授权及数据读取开始重跑整笔事务，耗尽返回 503 TECHNICAL_RETRY。其他提交不明保持原键。参加者的整笔重试归事务根。
7. 页面按每份响应的全部读权展示，权限版本变化立即清空旧响应。登记原键前检查可写性。页面恢复独立查询原键；确定拒绝只清匹配原键，网络失败保留原键。
8. 前滚只新增本卡对象，收回 PUBLIC，按原业务读写能力逐对象授权。用仅具有来源读取能力的业务角色验证前滚前后、原件一致性、历史回读、同键同体与异体、未知、关闭竞争及 40001 组合。

## 实现与对外出口

新增前滚迁移 `20261201070000_MesExecutionIntent`。原执行键以租户、发起来源和 execution key 唯一。当前接入的来源是 WP05-12 工程用途委托。它提供稳定的委托、基线、技术摘要、用途和现场版本。数量区间及单位表示 MES 申请的份额。数据库保留登记时间、原主体、请求原始 UTF-8 字节及摘要、环境、证据模式和唯一预留根。关闭追加单独的永久记录。登记、关闭分别与原操作日志及审计原子写入。

| 出口 | 权限、原命令与决定点 |
|---|---|
| GET `/api/mes/work-orders/execution-intents/scope` | 当前 MES query；从会话返回主体、租户、部署环境和证据模式。读写共用同一原生授权围栏。 |
| POST `execution-intents/check` | MES query、add，工程基线和现场 query。核对预期身份、当前对象范围、准确委托与基线引用和可登记的半开区间，返回请求摘要。无意图、预约或工单写入。 |
| POST `execution-intents` | 新登记重复全部服务端检查。同键回放由当前原主体、MES query、工程基线及现场读权控制。按原字节比较，异体返回 409。允许接收意图时仍未承诺准入。 |
| GET `execution-intents?executionRequestKey=…` | 当前原主体、环境和租户下按原键定位。披露时核对 MES、基线和现场读权，部门范围使用对应工程修订的部门绑定。未观察到原件返回 NOT_OBSERVED。原结果与当前状态一并返回。 |
| POST `execution-intents/close` | 准确原键、预留根、请求摘要三项 CAS。在同一行锁下核查工单及原回执；新关闭需要 MES add 及上述读权，重读关闭结果需要当前读权。关闭不释放专业 Owner 的额度。 |
| `ReadOriginalAsync` | REL 预约（WP05-33）、DEV Claim（WP05-30）可用当前 MES 查询身份在同一 CP6Context 与实际事务租约中读取同一不可变请求及当前头。本人、部门或全部数据范围按现行授权检查。 |
| `HoldPendingAsync` | 最终事务以原主体、同一物理连接与租约进入，读取并锁定准确意图。核原三项 CAS、当前 PENDING、MES add/query、基线与现场权。参加者保留锁至根事务结束，40001 由根重跑全部参加者。 |
| 工单录入页的工程执行意图面板 | 按实际来源及返回的全部 readActions 展示。权限版本事件和身份切换清空响应；按原身份范围恢复键。写前在浏览器锁内重复当前作用域与可写性核对，预检后才保存键。预检和登记发送同一请求；仅清匹配键的确定拒绝。 |

WP08-03 应在自己的真实 WO 创建事务中使用最终参加者，复查源、REL 和全部必需 DEV 的最终准入，以固定的 reservedRoot 创建工单，再把实际创建回执与请求回绑。查询约定为 `Main.Mes.ExecutionIntent.Created.v1` 日志按预留根定位，输入为 MES 原字节，原主体及 object_ids 对应同一根，结果带真实创建操作号、工单 ID 和单号。缺任一事实或有矛盾时，当前头为 CREATION_OUTCOME_UNKNOWN。PLAN 转换、真实 Reservation、Claim、生产许可与工单创建 / 下达均需后续 Owner 接入。

## 正反验收及不变量对应

两项在最终候选上均通过。以下两个 PostgreSQL 方法均属于 `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests`，使用独立回环 PostgreSQL 18、合成工程冻结和用途委托。组合用例为 `Wp0817_original_replay_conflict_unknown_close_and_participant_serialize_with_whole_transaction_retry`。前滚及 HTTP 用例为 `Wp0817_main_upgrade_minimal_source_login_and_HTTP_preserve_original_bytes_and_check_current_access`。前端用例均位于 `ExecutionIntentPanel.spec.ts`。

| 派工验收与不变量 | 验证入口及可观察结果 |
|---|---|
| 正例一。不依赖 REL 预约登记原意图（1、2） | 组合及前滚用例直接冻结 WP05-12 来源，登记后首态 PENDING，无创建回执，工单、库存、材料计数均为零。同键同体双连接竞争只返回一个根，回读字节及登记时间一致。 |
| 正例二。REL、DEV 准确引用和最终回绑（3、4） | 组合用例在同一事务、同一模拟主体下分别按 REL 和 DEV 的调用方式读取原件，根身份、摘要与原主体固定。另用合成消费事务在持锁期间写一条模拟 WO 与一份创建回执，原键查询及重放均得到同一根和回执。真实 REL/DEV 调用方分别由 WP05-33、WP05-30 采用，真实 WO 创建及原事务回绑由 WP08-03 验收。 |
| 反例一。准备意图不构成准入或生产许可；同键异体 409（1、2、5） | 组合用例对同键仅追加一个空格即拒绝。前滚及 HTTP 用例提交带首尾空白的字节，同键变更序列化返回 409；撤现场读权后原键返回 403，响应无原摘要。保留 WP05-12 无用途许可的原创建门。 |
| 反例二。未明不能关闭成无效果或换根（3、4、6） | 组合用例覆盖提交成功、回执丢失后由另一连接按原键找回；出现 WO 而无创建回执时返回 CREATION_OUTCOME_UNKNOWN，拒绝关闭及同源份额换键。关闭与最终参加者竞争，阻塞证据取自 PostgreSQL；关闭后到达的参加者拒绝，原登记回放仍为同一根。 |
| 权限、精度和持久化（1、5、8） | 组合用例核对作用域 CAS、精确数量、来源摘要和过精度输入，错摘要或错连接不能参加。前滚用例自基线最后一项迁移建库，对原委托按字节比较；非属主业务登录只读必要来源列，能登记、回放并关闭，PUBLIC 无 hold 执行权。HTTP 检查原包、禁缓存、防伪请求和撤权。 |
| 事务重试（6） | 在操作日志写入处注入实际 SQLSTATE 40001。登记的失败/重试和提交回执丢失组合到同一调用；两次冲突返回 503 TECHNICAL_RETRY，无意图残留。关闭耗尽后仍为 PENDING。 |
| 页面恢复、权限版本、确定性拒绝（7） | “登记前再查可写性，并保留十进制原文、预留根与关闭条件”；“保存原键前撤销写权不发送，确定拒绝只清匹配的键”；“来源权限版本变化清除缓存；作用域读取失败时退避并按原键恢复”；“用途委托全部来源读权和未知提交恢复独立核验”。旧工单页面的七项行为由 WorkOrderCreationOwner.spec.ts 复验。 |

## 源码树、验证与交接

首次完整候选 `6bdfcaa79c8b2c2d9ab4c55b5a85969275f675f1`，树 `81ffa9c7a8ddf539cbfe25edf6973dbd1b8c3924`。前端定向修正 `04245bf5d0d2f354c2b44a76a7d86bc41c0deaed`，树 `007547583cc429e87079646d5f2f2aa7dcbea54a`。对照主线 `44ef0b93caad9934ac18b432f4a87a2099dd712d`，树 `3587b1bbaf860849f738f49230c318da60bb6040`。各测试从提交逐 blob 校验导出，含同一根 Directory.Build.props。每项 run.json 的 source 指向实际测试树。

候选和主线各自锁定还原及 Release 编译退出 0。使用 .NET SDK 10.0.404、Release、同一树独立的 --artifacts-path，锁定还原、编译和测试。PostgreSQL 18、回环端口 55471–55479，模拟来源、模拟业务数据和 DEMO 证据模式。前端与后端顺序执行。修正只涉及 MES 前端，两个提交的全部后端路径无差异。

开发阶段仅作定向验证，两个未提交的工作树快照各 2/2。其 TRX 分别为 [首次组合](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/targeted/results.trx>)，SHA-256 `a3b74472b179d2ab1a425c7bddf8e14a95a9dff4f5a78cb1dc6a3650cdd1842c`；[补充检查](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/dev-candidate-target/results.trx>)，SHA-256 `b987216782390d99cace3e855b2b106bf9d1d1e0427c9025d70676949984b6f0`。最终判定采用下列提交树的实跑原件。

### PostgreSQL 与后端调用方

| 组 | 树 | 通过 / 总数 | 失败 | TRX 原件与 SHA-256 |
|---|---|---:|---:|---|
| final-adjacent | `81ffa9c7a8dd` | 17 / 18 | 1 | [results.trx](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-adjacent/results.trx>) · `58a8c48830e2b128cf332732f06e8b88dea57e4a6100b37e10665b772b9fa5f9` |
| final-engineering | `81ffa9c7a8dd` | 25 / 25 | 0 | [results.trx](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-engineering/results.trx>) · `850cefe340c19d1b8a3fd64dcd923269dfbfce4d6593a211d75dc99c692dce01` |
| final-intent | `81ffa9c7a8dd` | 2 / 2 | 0 | [results.trx](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-intent/results.trx>) · `f10114ccb7fa25ef20118c820399fde4466d4d25cc6457dcf773d4da73f958c3` |
| final-mes | `81ffa9c7a8dd` | 94 / 97 | 3 | [results.trx](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-mes/results.trx>) · `a8f8b9ffac23033b78b300580e0845ed85ce3e3b53db28f4487eabd31b4b7c60` |
| final-mes-owner | `81ffa9c7a8dd` | 78 / 84 | 6 | [results.trx](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-mes-owner/results.trx>) · `4f80ddffe219f60caa850fc0ae5e30d9af0fac7e0a38894e030eb662fc4d84e8` |
| main-native-control | `3587b1bbaf86` | 0 / 10 | 10 | [results.trx](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/main-native-control/results.trx>) · `c554931e66f8ef4f28b7346e4e2fdec4319e113e896febc8d521c9794f9299a1` |

首次完整后端包含 226 个不同的已发现用例，包含按 Theory 参数展开的各行。文件与方法选择器见 [regression-source.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/regression-source.json>) 和 [supplement-selectors.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/supplement-selectors.json>)，实际发现映射见 [coverage.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/coverage.json>)。

### 浏览器、类型与构建

| 组 | 树 | 结果 | 原件与 SHA-256 |
|---|---|---|---|
| final-web-build | `81ffa9c7a8dd` | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-web-build/output.log>) · `7afea4c514650a80a01166fde04879351ac2abb34ebb7411942993affadfa124` |
| final-web-full | `81ffa9c7a8dd` | 文件 409，失败 4；用例 3783/3786，失败 3 | [vitest.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-web-full/vitest.json>) · `0a9ab166adb828febd5f5889fdd913eb046338219ac8577deb03e5df550709b5` |
| final-web-target | `81ffa9c7a8dd` | 文件 2，失败 0；用例 11/11，失败 0 | [vitest.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-web-target/vitest.json>) · `cb15393a1772e4e7a99d0edec2b25d9af747d1ffa589494844c182b7949321af` |
| final-web-types | `81ffa9c7a8dd` | 退出码 2 | [output.log](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-web-types/output.log>) · `3dc47046351e14f270dc8bd30725197f21bbd666003b646636df59f715a600ab` |
| fix-web-build | `007547583cc4` | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/fix-web-build/output.log>) · `1fe7da082286ad5baa53ab105cd6110b2ebfe51b64bfb3a91bb94ee3491b9b24` |
| fix-web-target | `007547583cc4` | 文件 3，失败 0；用例 22/22，失败 0 | [vitest.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/fix-web-target/vitest.json>) · `2020169e107c44daee872962a5bb5859ea9922fd6cd8eaabea03fde22fe2f172` |
| fix-web-types | `007547583cc4` | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/fix-web-types/output.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| main-web-control | `3587b1bbaf86` | 文件 4，失败 3；用例 19/22，失败 3 | [vitest.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/main-web-control/vitest.json>) · `7524010a2fdc654b53afab5c8bde0e355b44caa6bfc1e222db22d5ede3a44643` |
| main-web-types | `3587b1bbaf86` | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/main-web-types/output.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |

### 全量失败逐项对照

主线严格使用开工提交。前端首次全量中未收集的文件单列，Vitest 的用例计数只包含已经收集的断言。

| 用例或文件 | 候选与主线 | 处置 |
|---|---|---|
| `W687_completion_finance_actual_HTTP_collects_and_settles_after_backflush` | Failed / Failed | PRE_EXISTING。相同财务夹具写入 Sys_Menus，违反主键 PK_Sys_Menus，SQLSTATE 23505。 |
| `W687_completion_finance_zero_keeps_the_collected_sheet_without_a_journal` | Failed / Failed | PRE_EXISTING。相同财务夹具写入 Sys_Menus，违反主键 PK_Sys_Menus，SQLSTATE 23505。 |
| `W687_completion_finance_needs_both_finance_actions(missing: "collect")` | Failed / Failed | PRE_EXISTING。相同财务夹具写入 Sys_Menus，违反主键 PK_Sys_Menus，SQLSTATE 23505。 |
| `Operations_actual_Program_login_csrf_current_owner_and_transport_contracts` | Failed / Failed | PRE_EXISTING。同一 Operations HTTP 路径返回 409 LOCATION_CONTROL_UNAVAILABLE。 |
| `W687_completion_finance_third_gl_leg_rolls_back_and_finance_can_recover_manually` | Failed / Failed | PRE_EXISTING。相同财务夹具写入 Sys_Menus，违反主键 PK_Sys_Menus，SQLSTATE 23505。 |
| `W687_completion_finance_needs_both_finance_actions(missing: "settle")` | Failed / Failed | PRE_EXISTING。相同财务夹具写入 Sys_Menus，违反主键 PK_Sys_Menus，SQLSTATE 23505。 |
| `CP6.Tests.MesPermissionAttributeTests.MesControllers_AreDiscovered` | Failed / Failed | PRE_EXISTING。相同反射权限断言。Expected: 11 Actual:   18 |
| `CP6.Tests.MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged` | Failed / Failed | PRE_EXISTING。相同反射权限断言。Expected: Tuple ("mes-machine", "query") Actual:   Tuple ("mes-machine", "add") |
| `CP6.Tests.MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey` | Failed / Failed | PRE_EXISTING。相同反射权限断言。MachineController.CreateOperation requires its own action |
| `EngineeringRebase_TC018_two_engineers_recover_an_occurrence_conflict_and_adopt_the_newer_frozen_baseline` | Failed / Failed | PRE_EXISTING。两树的冻结 HTTP 用例均触发相同 15 秒 HttpClient 限时。 |
| main.spec.ts · permission preload at application startup does not issue protected requests from login with a stale authenticated marker | 双方失败 | PRE_EXISTING。同一启动断言。 |
| main.spec.ts · permission preload at application startup retains preload on an authenticated workspace | 双方失败 | PRE_EXISTING。同一启动断言。 |
| OperationsOwner.spec.ts · (文件收集) | 候选收集失败；主线 11/11 | 页面模块提前初始化路由。修正将客户端加载推迟到面板挂载，既有 WMS 规格未改。详见 fix-web-target。 |
| StockQcOwner.spec.ts · (文件收集) | 双方失败 | PRE_EXISTING。同一 vue-i18n 模拟模块缺少 createI18n 导出。 |
| SpaceHomeView.spec.ts · Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存 | 双方失败 | PRE_EXISTING。同一工作区入口断言。 |
| vue-tsc · ExecutionIntentPanel 数量范围 | 候选 TS18048；主线通过 | 拆分十进制文本时提供默认整数段。修正树执行全项目 vue-tsc、Vite 和三个直接调用规格。 |

### 互斥范围及席位

集中复核工作树与开工主线完整差异，覆盖权限、恢复、精度、迁移、现有调用方及敏感信息。仅新增执行意图、前滚迁移、用例、工单入口及本报告。DEV-1 的 WP05-32、REL Owner、FILE、CRM、工作流和状态台账均无差异。DEV-2 的 codex/wp08-17 保留本地提交供总控复核。

修正后产品候选相对开工主线的文件差异（含当时的交付报告草稿）如下。

```text
CP6.Core/Services/Mes/ExecutionIntentService.cs    | 342 +++++++++++++++++++++
 CP6.Core/Services/Mes/WorkOrderService.cs          |  10 +-
 .../Core/20261201070000_MesExecutionIntent.cs      |  60 ++++
 CP6.Tests/Mes/ExecutionIntentPostgreSqlTests.cs    | 266 ++++++++++++++++
 CP6.WebApi/Controllers/Mes/WorkOrderController.cs  |  42 +++
 cp6.web/src/api/mes/executionIntents.ts            |  38 +++
 cp6.web/src/views/mes/WorkOrderEntryView.vue       |   2 +
 .../mes/work-order/ExecutionIntentPanel.spec.ts    |  92 ++++++
 .../views/mes/work-order/ExecutionIntentPanel.vue  | 226 ++++++++++++++
 docs/development/evidence/WP08-17/DELIVERY.md      | 163 ++++++++++
 10 files changed, 1239 insertions(+), 2 deletions(-)
```

逐项对照原件为 [后端](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/native-ab.json>) 和 [前端](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/frontend-ab.json>)。证据总索引 [final-index.json](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/final-index.json>)。

截止本报告落盘，从派工 2026-12-01T06:09:37.5604915Z 到 2026-12-01T09:04:17.6295419Z 累计 10480.069 秒，含构建、测试及清理等待。登记席位为 Main DEV-2，任务 CP6:WP08-17，Owner CP6-EXEC。已停止 7 个本轮 PostgreSQL 18.6 隔离实例，55471–55479 无监听，本轮进程已退出，C 盘临时源码、编译产物与隔离库已回收。最终提交后的 HEAD、树、完整 diff --stat、工时及 status --porcelain 另存交接原件。[清理记录](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/cleanup.json>) · [提交后交接记录](<D:/CP6-test-artifacts/WP08-17/exec-20261201T061133Z/FINAL.json>)

## 原 AC 逐条出口

原目录 operations.json 的 MES-WO-01 共 115 个具名 AC 和 6 段必需连续场景。归档目标页及 CURRENT 指定的验收表载体为 v1.1 原正文，SHA-256 为 `a2acf9ec58f2e1726c2c1a0799c4cfc5dbd37dde29406443b2c4fb384a93462a`。逐条读取原表 L3142 起的具名行和 6 段原场景，核对 121 个目录锚点。这里只验原意图提供方。以下各行记录完整业务断言的剩余验证，均为未完成。各接续卡在开工基线均未 DONE。

| 原编号（原文行） | 待联验的实际场景 | 未完成的断言与接续卡 |
|---|---|---|
| WO-AC-001（3142） | 来源只是MRP建议/原Sales订单，尝试直接创建 | 未完成。拒SOURCE_NOT_AUTHORIZED；可保存合法准备但无Root/源Converted/REL消费。 接续 WP08-03。 |
| WO-AC-002（3143） | 同根键、同完整请求，两个不同CommandId并行建单 | 未完成。一个RootIdentity/RootWO/SourceBinding；另一原结果或同CreateCase；不新编号第二工单。 接续 WP08-03。 |
| WO-AC-003（3144） | 原ExecutionKey改数量/品号/Purpose或快照重发 | 未完成。ROOT_REQUEST_CONTENT_CONFLICT；保原Root，异文不覆盖。 接续 WP08-03。 |
| WO-AC-004（3145） | 不同ExecutionKey争同SourcePortion | 未完成。源最终Guard/唯一保护只允许合法一次；不能因为不同UUID双消费。 接续 WP08-03。 |
| WO-AC-005（3146） | 同一订单两行相同品号但源授权份额不同 | 未完成。准确SourcePortion/OutputOccurrence分别识别；不能按WebOrderNo+ProductCd错误合并。 接续 WP08-03。 |
| WO-AC-006（3147） | Source已变更控制/取消，旧Grant之后提交 | 未完成。最终拒绝或受控清理既得Claim；没有用旧源数据新建Root。 接续 WP08-03。 |
| WO-AC-007（3148） | 创建已commit，回包丢失后原Command/ExecutionKey查询 | 未完成。返回同Root/Snapshot/原时间；通知恢复不二次建单。 接续 WP08-03。 |
| WO-AC-008（3149） | REL已预约、必要DEV Claim未知 | 未完成。CreateCase WAITING，已得引用保留；不Created/不单方返额。接续 WP08-03、WP08-18，WP05-33 提供真实 REL 预约，WP05-30 联验必要 DEV Claim 未明。 |
| WO-AC-009（3150） | 没有发生执行且创建需撤回，但原发起已可提交 | 未完成。须永久Fence与原Owner完整未建证明；NOT_FOUND或本地回滚不够。 接续 WP08-03。 |
| WO-AC-010（3151） | 换SourceVersion尝试重用同根键新建 | 未完成。返回原根或语义冲突；版本不进入根唯一键产生第二Root。 接续 WP08-03。 |
| WO-AC-011（3152） | 跨Tenant源Ref/他人SourcePortion／隐藏来源查询 | 未完成。404/授权空；不暴露存在/合计/隐藏行数，不产生任何源效果。 接续 WP08-03。 |
| WO-AC-012（3153） | 实际GuardMode不同库或旧写路径未参与 | 未完成。GUARD_MODE_UNSUPPORTED；相关新效果受阻，合法普通准备/历史不被全局封禁。 接续 WP08-03。 |
| WO-AC-013（3154） | 缺经营品号与工程对象精确映射 | 未完成。工程检查UNKNOWN且阻建真实Root；不以同Code/名称匹配。 接续 WP08-03。 |
| WO-AC-014（3155） | PRODUCTION缺制造必要确认；TRIAL最终试验结论尚待样件 | 未完成。前者阻；后者仅按TRIAL实际先决条件，不要求未来结果循环先PASS。 接续 WP08-03、WP08-18。 |
| WO-AC-015（3156） | CFG有多个未裁决候选/图缺页 | 未完成。CONFIGURATION_NOT_UNIQUE/INCOMPLETE；不选第一条/删问题成员。 接续 WP08-03。 |
| WO-AC-016（3157） | 原明确Fail后依赖服务暂不可达 | 未完成。保原Fail与新查询不可用，不重置为无失败/自动通过。 接续 WP08-03。 |
| WO-AC-017（3158） | 检查后工程停止/Purpose到期，最后创建或释放竞争 | 未完成。最终Guard按生效/原键条件拒新效果；旧Check不永久放行。 接续 WP08-03、WP08-18。 |
| WO-AC-018（3159） | Site/Schedule改变跨资源或技术生效切点 | 未完成。旧Check/ReleasePlan变STALE，新明确重评；不把时间字符串当无限许可。 接续 WP08-04、WP08-11。 |
| WO-AC-019（3160） | 相同物料两个MBOM Occurrence、不同消耗位置 | 未完成。保两行义务/来源位置；不按MaterialCd合并。 接续 WP08-03、WP08-05。 |
| WO-AC-020（3161） | EBOM一到多/多到一与辅助材料映射 | 未完成。按准确MappingRef与用途/损耗派生；无证明不假1:1。 接续 WP08-03、WP08-05。 |
| WO-AC-021（3162） | 100良品、良率0.8、每投入2；另已按每良品2.5 | 未完成。两正确基准均250；不再除0.8得312.5。 接续 WP08-03、WP08-05。 |
| WO-AC-022（3163） | 80分两批且每批固定损耗2 | 未完成。材料84；重分批使依赖需重评，不能总量相同就当快照等价。 接续 WP08-03、WP08-05。 |
| WO-AC-023（3164） | 制造快照A已用后工程发布B | 未完成。旧Root/Actual仍A；不latest覆写；新用变化走7.4明确后继。 接续 WP08-03。 |
| WO-AC-024（3165） | 构造快照中断/超上限/部分子表插入失败 | 未完成。整个Root创建回滚或候选受阻；无半套Created，无静默截断。 接续 WP08-03。 |
| WO-AC-025（3166） | Template导出/附图改变但技术摘要是否变化各不同 | 未完成。Manifest与TechnicalDigest按各原算法校验；不把两digest互换。 接续 WP08-03。 |
| WO-AC-026（3167） | 多产出A/B且B缺Spec/生成位置 | 未完成。只不能忽略B的必要技术门；不复制A技术通过或另造一根全量Root。 接续 WP08-03。 |
| WO-AC-027（3168） | RES ReferenceCheck MATCH但未有NEW_ADOPTION预检/Claim | 未完成。不Released，不把描述匹配当可制造或预留库存。 接续 WP08-04、WP08-18。 |
| WO-AC-028（3169） | ACTIVE机器普通采用不改资料 | 未完成。正确调用NEW_ADOPTION，不能造ACTIVATE/ASSIGN伪动作取得预检。 接续 WP08-04、WP08-18。 |
| WO-AC-029（3170） | 计划A后提交绑定B/日期B/用途B | 未完成。完整候选摘要/Expected检查拒绝，无新采用关系。 接续 WP08-04、WP08-18。 |
| WO-AC-030（3171） | 三个操作Claim只得两个，第三未知 | 未完成。ReleaseIntent保持未决；Root不Released，已有Claim未知不TTL归零。 接续 WP08-04、WP08-18。 |
| WO-AC-031（3172） | Release已commit，OwnerOutcome投递失败 | 未完成。真实WO绑定可查，重投同载荷/原Claim；不重建Root/第二采用。 接续 WP08-04、WP08-18。 |
| WO-AC-032（3173） | Root已Released但未见任何实际进入 | 未完成。REL消费仍0，库存/产出0仅在真实完整证据允许时确认；不把全部100当已投产。 接续 WP08-04、WP08-18。 |
| WO-AC-033（3174） | 同一机器版未变但WC已停用/归属切点变化 | 未完成。最终RES条件拒绝相关新采用/新工作；不只核机器单行版本。 接续 WP08-04、WP08-18。 |
| WO-AC-034（3175） | 外协Vendor绑定 | 未完成。用EXTERNAL_PROCESS的原Owner合同，不建假Machine；缺实际外协准入阻该操作。 接续 WP08-04、WP08-18。 |
| WO-AC-035（3176） | 在局部取消范围上执行全根Resume | 未完成。取消Fence优先，SAFE份额不重新开放；其他可恢复暂停范围单独检查。 接续 WP08-04、WP08-18。 |
| WO-AC-036（3177） | 暂停请求时已有MAY_EXECUTE子作业 | 未完成。新请求立刻Fence，原子项仍未知/待安全结果；不宣称物理立即停止。 接续 WP08-04、WP08-18。 |
| WO-AC-037（3178） | 恢复期间REL停止或DEV Scope额度变化 | 未完成。新Resume最终Guard失败，旧Token不复活；原已发生历史保留。 接续 WP08-04、WP08-18。 |
| WO-AC-038（3179） | 计划日期变但Snapshot技术组成不变 | 未完成。追加Schedule与资格检查；不生成假Actual或改旧Snapshot。 接续 WP08-04、WP08-11。 |
| WO-AC-039（3180） | 新技术/Purpose或数量请求想普通PATCH旧Root | 未完成。拒绝；源新授权+原未执行范围有据处理后才可后继，不换键逃逸份额保护。 接续 WP08-15。 |
| WO-AC-040（3181） | 源停止后晚到之前实际执行事实 | 未完成。保真实际及发生/控制先后证据；不得拒收历史使量变0。 接续 WP08-07、WP08-18。 |
| WO-AC-041（3182） | 同一子执行key换Message/Command反复派发 | 未完成。一Binding一个原工作身份；运输重试不新操作Occurrence。 接续 WP08-04、WP08-18。 |
| WO-AC-042（3183） | 拆两个子批覆盖同一根部分范围且试图总量超根 | 未完成。拒Scope冲突/超界；一个Root的子数增加不增加权利或消费。 接续 WP08-04、WP08-18。 |
| WO-AC-043（3184） | 一个单位经过多Route操作及同单位有据返工 | 未完成。UNIT-START只计首次；另有限操作/DEV暴露仍独立，不能自动获返工权。 接续 WP08-07、WP08-18。 |
| WO-AC-044（3185） | 新报废补做改名为旧单位返工 | 未完成。原实际谱系检查拒规避；真新单位需新准入份额。 接续 WP08-07、WP08-18。 |
| WO-AC-045（3186） | 源设备计数器复位、累计下降无更正依据 | 未完成。隔离计量异常；不自动返额或把下降当NET新数量。 接续 WP08-07、WP08-18。 |
| WO-AC-046（3187） | 同Owner事实版本换运输键等价重传/异文重传 | 未完成。前者别名一次效果，后者冲突保双方；另以新eventId重复相同物理Occurrence仍不得再计；不最后到覆盖。 接续 WP08-07、WP08-18。 |
| WO-AC-047（3188） | 可信后继版本缺前驱/冲突 | 未完成。保旧已确认投影＋待核后继/未知限制，不能最新待核抹旧实际。 接续 WP08-07、WP08-18。 |
| WO-AC-048（3189） | 注册Binding成功后进程退出且未见Delivered | 未完成。MAY_EXECUTE责任保留；恢复同原Binding，不当未发生返额。 接续 WP08-04、WP08-18。 |
| WO-AC-049（3190） | 100已投产40，取消60先Fence，新增10后请求 | 未完成。10拒CONTROL_FENCED；在完整安全Proof后才取消60/请求对应返额。 接续 WP08-15。 |
| WO-AC-050（3191） | 新增10 Binding先成立，后取消60但未回实际 | 未完成。PENDING/保护上界10；不得返60或删除原绑定。 接续 WP08-15。 |
| WO-AC-051（3192） | 上述10后来真实投产，原Cancel60准备 | 未完成。原Scope不满足，REPLAN_REQUIRED；新有权申请50，不静默改量。 接续 WP08-15。 |
| WO-AC-052（3193） | NoFurtherProof漏一个子作业或CoverCut有洞 | 未完成。Finalize阻断明确缺成员/事实，不以最大seq或Root标签通过。 接续 WP08-15。 |
| WO-AC-053（3194） | 取消60同时别的订单在共享根/来源有执行 | 未完成。按SourceAllocation/Scope保留其他受益份额，不总量扣别订单。 接续 WP08-15。 |
| WO-AC-054（3195） | 不同Profile映射未知却按60比例释放DEV/REL | 未完成。拒未证映射；每Meter独立保未知，不以同数字当等价。 接续 WP08-15。 |
| WO-AC-055（3196） | 4单位已投产、3良1废、余2有据未执行 | 未完成。REL是C4/R2/P0；报废1不返，WO最终产出与消费不同。 接续 WP08-18、WP05-35。 |
| WO-AC-056（3197） | 实际8超有效预约6 | 未完成。保真实8及UncoveredExposure2，不改Q8或只报6。 接续 WP08-18、WP05-35。 |
| WO-AC-057（3198） | 消费4有据更正3但无额外安全结清证明 | 未完成。少的1为待核未结/受影响证明，不自动R增加。 接续 WP08-18、WP05-35。 |
| WO-AC-058（3199） | 产出40、QC通过20、入库30 | 未完成。分阶段同源事实显示；不能加90或借入库当全部合格。 接续 WP08-08。 |
| WO-AC-059（3200） | 工序合计GoodQty60但最终输出仅40 | 未完成。最终产出按OutputOccurrence40；不拿各工序累计做FG供给。 接续 WP08-08。 |
| WO-AC-060（3201） | 制造完成按钮时仍有MAY_EXECUTE/未知子 | 未完成。CompletionCheck阻断，不能转人工任务绕过。 接续 WP08-09、WP08-15。 |
| WO-AC-061（3202） | 计划100完成40＋有据取消60、输出闭包完整 | 未完成。可按短产/取消原因完成；不补目标100实际、不自动QCPASS。 接续 WP08-09、WP08-15。 |
| WO-AC-062（3203） | RootCompleted但REL/DEV/源结清未知 | 未完成。Close按对应必需义务阻断，不能用COMPLETED清所有Owner。 接续 WP08-09、WP08-15。 |
| WO-AC-063（3204） | 与未执行份额无关的质量/库存义务未结且独立性可证 | 未完成。只允许其准确安全份额结清；不据此全部WO或财务关闭。 接续 WP08-09、WP08-15。 |
| WO-AC-064（3205） | 财务OPEN但已接受独立责任且其他ClosePolicy满足 | 未完成。WO可非财务关闭并保Finance OPEN及Ref；不填0或伪成本已结。 接续 WP08-09、WP08-15。 |
| WO-AC-065（3206） | 关闭后真实修订/迟到暴露与旧Proof矛盾 | 未完成。原ClosureRecord保留，新增PostCloseReconciliation和当前风险，不重写历史时点。 接续 WP08-09、WP08-15。 |
| WO-AC-066（3207） | Firm派生80，其中50转换至WO材料行 | 未完成。TransitionManifest显示WO50＋旧30；不保旧80再加新50，未知不再爆料。 接续 WP08-03、WP08-05。 |
| WO-AC-067（3208） | WO供给100后最终Output40再Stock30 | 未完成。同源代表阶段转移，不能100＋40＋30；准确份额/质量资格不重复。 接续 WP08-08。 |
| WO-AC-068（3209） | TRIAL创建需要未来最终验证PASS才有样件 | 未完成。不得设置因果循环；验证计划/实际启动前置必须满足，最终结论后产生。 接续 WP08-03、WP08-18。 |
| WO-AC-069（3210） | 已通过TRIAL样件拟给客户使用 | 未完成。保TRIAL历史，走当前用途/QC/实物重评；不改Root Purpose、不重复制造计量。 接续 WP08-03、WP08-18。 |
| WO-AC-070（3211） | TRIAL6后另有真正量产100 | 未完成。新PRODUCTION源/许可/ExecutionKey/Root，不能借试制额度或根键。 接续 WP08-03、WP08-18。 |
| WO-AC-071（3212） | 实际样件Baseline不同计划Baseline | 未完成。SampleTrace保真实并给VER差异，拒手改成计划基线。 接续 WP08-03、WP08-18。 |
| WO-AC-072（3213） | 2次操作分别A2+B1，两个Profile同时限次/件 | 未完成。次数2、产出各自行、单位独立量义；失败已开始操作仍计次。 接续 WP08-07、WP08-18。 |
| WO-AC-073（3214） | 联产B质量未知且A已合格 | 未完成。B义务保留，不复制A通过；Root技术/Scope和实际产物关系可追。 接续 WP08-08。 |
| WO-AC-074（3215） | 中间产物再次进入Root定义边界内下一操作 | 未完成。按原Profile边界判断，不将同一单位再次首次投产或重复FG供给。 接续 WP08-07、WP08-18。 |
| WO-AC-075（3216） | 外部需要多个独立Root | 未完成。源明确不同ExecutionKey和不重复份额；首版一个键不能一键多根全量。 接续 WP08-03。 |
| WO-AC-076（3217） | 原Actor在CreateCase恢复前撤权 | 未完成。Stage B重新核原Actor，不借worker服务权；已commit原结果按现读权返回。 接续 WP08-03。 |
| WO-AC-077（3218） | Intent租约过期后旧worker复活 | 未完成。终态/Lease重核拒旧worker效果，新持有人沿同原业务身份续办。 接续 WP08-04、WP08-18。 |
| WO-AC-078（3219） | Outbox重试十次仍失败 | 未完成。显式DELIVERY_BLOCKED可见原义务，不删除通知或重复领料/建单。 接续 WP08-09、WP08-15。 |
| WO-AC-079（3220） | 导出生成后撤对象/Site/字段读取权 | 未完成。WP08-03 提供真实根和快照。导出后的首字节鉴权建议新补充卡，由 Main MES 工单导出 Owner 联合 FILE 验收撤权后的下载。暂挂 WP08-03，补充卡立卡后改挂。 |
| WO-AC-080（3221） | 旧入口仍按WorkOrderNo/品号全表重插子项与新协议双写 | 未完成。实际接线Gate关闭直到单写映射/适配有证；不迁移猜历史。 接续 WP08-03。 |
| WO-AC-081（3222） | JSON含重复键、未知权限布尔、超scale或无offset | 未完成。文档规定结构拒绝，不能解析后默取最后值/1倍换算/当前时刻。 接续 WP08-03。 |
| WO-AC-082（3223） | RES后继当前效果UNKNOWN但旧FactRevision/成功未变 | 未完成。依赖当前性的WO门受限；旧历史成功保留，不能沿旧CURRENT开新执行。 接续 WP08-04、WP08-18。 |
| WO-AC-083（3224） | 一条义务Received但尚无Owner应用结果 | 未完成。未达到SATISFIED，关闭显示准确原键回查；不以ACK数量给完成度。 接续 WP08-09、WP08-15。 |
| WO-R1-AC-001（3245） | RootRevision4/Control2/Evidence2/Registry2准备Cancel；新Binding登记仅Registry3 | 未完成。旧Cancel409 BINDING_REGISTRY_CHANGED，无Case/SAFE；不能用资料版未变放行。 接续 WP08-15、WP08-09。 |
| WO-R1-AC-002（3246） | Completion/ClosureCheck后，一个子Binding以准确Proof关闭并推进Registry | 未完成。旧Check不可用于Complete/Close；重新GET/Check后才能提交，不把更安全变化默忽略。 接续 WP08-15、WP08-09。 |
| WO-R1-AC-003（3247） | Cancel/Finalize/Complete/Close及SuccessorCreate分别漏expectedBindingRegistryRevision | 未完成。400 REQUIRED；不填服务器当前值；四域旧客户端不被静默兼容。 接续 WP08-15、WP08-09。 |
| WO-R1-AC-004（3248） | ClosureProof带期望Registry5，被采纳后关闭Binding使Registry6 | 未完成。原Proof仍保存期望5；ValidationRecord记录6；汇总Proof/Finalize用当前6，不要求原文自改导致循环。 接续 WP08-15、WP08-09。 |
| WO-R1-AC-005（3249） | Proof到达前Registry已变；或同一Proof/Binding注册等价重传 | 未完成。前者留STALE不能关闭/SAFE；后者只原结果，不再次推进Registry或新造Binding。 接续 WP08-15、WP08-09。 |
| WO-R1-AC-006（3250） | Plan/Check中只修改Registry依赖而其他候选相同；伪带旧digest | 未完成。完整ExpectedJson/digest及最终比较拒绝；原同键成功回查不被现在版本改成失败。 接续 WP08-15、WP08-09。 |
| WO-R1-AC-007（3251） | Cancel60已SAFE_FINALIZED/尚未Close，P60后可信B2 Actual10被采纳 | 未完成。旧Case/P60/Receipt不改；当前P60全域安全撤销，[40,50)Actual、余50UNKNOWN；Reconciliation与Guard/通知同事务，无SAFE/Actual重叠。 接续 WP08-15、WP08-18、WP05-35。 |
| WO-R1-AC-008（3252） | 无新Actual，但原Owner撤销或更正P60的安全范围 | 未完成。受影响不可分Proof当前覆盖转UNKNOWN；不虚写已发生50，不保原SAFE继续结清。 接续 WP08-15、WP08-18、WP05-35。 |
| WO-R1-AC-009（3253） | REL已回历史C40/R60/P0，且R60部分已被其他意图使用，随后反证10 | 未完成。旧R60只留历史；当前UNKNOWN/Guard阻相关新用；保他方真实关系，REL/Source/DEV各自后继，不WO强写余额或删别人占用。 接续 WP08-15、WP08-18、WP05-35。 |
| WO-R1-AC-010（3254） | Root已COMPLETED未CLOSED，旧Completion依赖P60，后到Actual10 | 未完成。Lifecycle里程碑可保COMPLETED，但completionValidity待复核，Close阻；不创建PostClose；新Check/CompletionRecord才能恢复。 接续 WP08-15、WP08-18、WP05-35。 |
| WO-R1-AC-011（3255） | Root已CLOSED后同样反证 | 未完成。保ClosureRecord/CLOSED，生成关联PostCloseReconciliation和当前风险；不重写历史或自动重开/第二Close。 接续 WP08-15、WP08-18、WP05-35。 |
| WO-R1-AC-012（3256） | 仅未验证或Scope不符的Output/Actual载荷，随后完成真实核验 | 未完成。先持久待核和可信风险阻断，不伪实际数量；确证后采纳Actual与撤SAFE原子发生，失败无半投影。 接续 WP08-15、WP08-18、WP05-35。 |
| WO-R1-AC-013（3257） | SAFETY_REVOKED通知2后收到旧SAFE通知1/旧成功回执；运输别名重复 | 未完成。原结清键版本链阻旧当前复活；重复无新结清；缺前驱/同版异文保持UNKNOWN/冲突，非max号。 接续 WP08-15、WP08-18、WP05-35。 |
| WO-R1-AC-014（3258） | 明确新裁决实际50/安全50，P50与Source/REL/DEV最新结果齐；另只有ACK/UNKNOWN | 未完成。前者追加REVALIDATED/RESOLVED及新有效Scope而原60历史不变；后者不能resolve，任何独立剩余冲突不被连带清掉。 接续 WP08-15、WP08-18、WP05-35。 |
| WO-R1-AC-015（3259） | 同一真实输出v1换MessageId及合规businessId重传 | 未完成。一个OutputIdentity/OutputRevision，一次40；只别名增加，运输序列不是产出计数。 接续 WP08-08、WP08-09。 |
| WO-R1-AC-016（3260） | 同actualOutputRef或StableKey被另Root/Binding报入 | 未完成。保存OutputIdentityConflict，原Canonical不改，第二Root不取得40；跨Tenant不泄露另一身份。 接续 WP08-08、WP08-09。 |
| WO-R1-AC-017（3261） | 一个Binding在同Scope产生A/B，分别有独立真实输出键/OutputOccurrence | 未完成。两产出合法按各Item/UOM/技术映射显示；同制造范围不重复REL首次投入。 接续 WP08-08、WP08-09。 |
| WO-R1-AC-018（3262） | 两个Binding各产A，或只有跨Binding汇总40但无准确分解 | 未完成。有真实独立键/Scope则同计划OutputLine合法归集；无分解则LINEAGE_PENDING，不猜20/20或重复汇总+子项。 接续 WP08-08、WP08-09。 |
| WO-R1-AC-019（3263） | 同输出有权CORRECTION40→38，绑定实际投入Scope仍40 | 未完成。只替代同谱系当前量38，保旧40；不加78、退REL2或生报废；引用v1的声明闭包失效。 接续 WP08-08、WP08-09。 |
| WO-R1-AC-020（3264） | 缺producingExecutionFactRefs、引用未采纳/另Binding事实、映射不覆盖 | 未完成。结构400或持久待核/冲突，无有效产出增量；旧已确认事实保留并标当前性受限。 接续 WP08-08、WP08-09。 |
| WO-R1-AC-021（3265） | 真实Output谱系映射与当前SAFE取消范围相交 | 未完成。在同一采纳事务触发F02，不接受Output同时保持SAFE；Output量不直接当REL计量。 接续 WP08-08、WP08-09。 |
| WO-R1-AC-022（3266） | DECLARATION_CLOSED空集合含完整零Proof；另一请求夹带Quantity或缺闭包 | 未完成。前者有据零声明不造0值OutputIdentity；后者拒绝/待核；声明本身不增加数量。 接续 WP08-08、WP08-09。 |
| WO-R1-AC-023（3267） | 旧40已发生，旧60变技术B，完整源映射/Proof/新许可已齐 | 未完成。一后继Intent和唯一新RootB60；旧快照/40不改；旧60当前TRANSFERRED_NO_EXECUTION，Source与新Root最终同事务。 接续 WP08-15、WP08-03。 |
| WO-R1-AC-024（3268） | 相同余量改Purpose；仅把旧TRIAL枚举改PRODUCTION无新授权 | 未完成。有准确新Source/Purpose许可才后继；缺证拒绝，原试制历史/许可不复用为量产。 接续 WP08-15、WP08-03。 |
| WO-R1-AC-025（3269） | 后继换Site，新Source/旧Site与新Site权限及许可分别变化 | 未完成。双范围/currentGuard成立才创建新根；旧Actual Site不改，无权整体拒绝、不暴露隐藏范围。 接续 WP08-15、WP08-03。 |
| WO-R1-AC-026（3270） | 同后继键换Command重复；另一后继键/不同新份额争同旧Scope | 未完成。前者原Intent/Root，异文冲突；后者Hold/Source保护拒双承接，不因不同UUID通过。 接续 WP08-15、WP08-03。 |
| WO-R1-AC-027（3271） | 最终事务源facade或新Snapshot写失败；另在commit成功后回包丢失 | 未完成。前者无Applied转移/无新Root而前期Hold/预约仍可查；后者按原Key返回唯一Root/Transfer，不二次建根。 接续 WP08-15、WP08-03。 |
| WO-R1-AC-028（3272） | 后继CreateCase已发外部预约结果未知，调用方换HTTP键或一次NOT_FOUND | 未完成。原业务键/Case/Hold保护，返回同工作/UNKNOWN；不换ExecutionKey或释放旧Source重试。 接续 WP08-15、WP08-03。 |
| WO-R1-AC-029（3273） | 旧60改新100；或跨量纲，或新数量小于旧范围 | 未完成。新增40须独立additionalSourcePortions；非1:1要显式scope/quantity mapping；不足/未分配旧余量阻，不能凭60担保100或静默丢量。 接续 WP08-15、WP08-03。 |
| WO-R1-AC-030（3274） | 新SourceDescriptor含successorContext，尝试普通POST work-orders绕旧Proof | 未完成。SUCCESSOR_PATH_REQUIRED，无新Root；登记不要求未来WOId，正常准备能提供Create后所需准确候选/Scope。 接续 WP08-15、WP08-03。 |
| WO-R1-AC-031（3275） | 转移前Proof失效；或已经新RootCreated后旧范围出现可信Actual10 | 未完成。前者阻Create；后者保两Root/Transfer历史，SuccessorSafetyReconciliation与相关Guard阻受影响新执行、各源结果UNKNOWN，不删新Root。 接续 WP08-15、WP08-03。 |
| WO-R1-AC-032（3276） | 未创建后继请求withdraw，旧worker随后到达；另已Created时withdraw | 未完成。有完整无迟到创建/清理证明才能WITHDRAWN_SAFE且永久封新根键；旧worker不新建，旧Fence不自动开放；已Created拒撤回，走新根正常控制。 接续 WP08-15、WP08-03。 |
| 原文 L2348–2355 | 16.4 试制与量产来源分离 | 未完成。TRIAL 6 EA 的实际投产、样品追溯和另起量产来源接续 WP08-03、WP08-18。 |
| 原文 L2362–2431 | 16.6 资料版本未变，子闭包已变 | 未完成。Registry 2→3 后拒绝旧取消计划及完整证明重算接续 WP08-15。 |
| 原文 L2432–2743 | 16.7 可信迟到 10 推翻历史取消 60 的安全结论 | 未完成。准确风险范围、后继通知、REL 安全结清与迟到纠正接续 WP08-15、WP05-35。 |
| 原文 L2744–2886 | 16.8 产出更正不改变实际投入谱系 | 未完成。40→38 的产出更正、同业务键回放及旧声明失效接续 WP08-08、WP08-09。 |
| 原文 L2887–3110 | 16.9 旧 40 已发生，余 60 以新技术建立唯一后继根 | 未完成。旧范围保护、源映射和真实新工单回执须跨 Owner 同事务联验，接续 WP08-15、WP08-03。 |
| 原文 L3113–3135 | 17.1 十六项实施任务及其真实接线 | 未完成。真实建单、下达、制造完成、关闭和生产许可分别接续 WP08-03、WP08-04、WP08-09、WP08-15、WP08-18；导出撤权另见 WO-AC-079，暂挂 WP08-03，补充卡立卡后改挂。 |
