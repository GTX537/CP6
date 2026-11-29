# WP05-19 迭代方案全集、评审包与 OA 持久提交

> 同一 PR 的卡级 DONE 台账候选。生效条件见文末。[PR #1352](https://github.com/GTX537/CP6/pull/1352)

Main 线 DEV-1，CP6-EXEC，L 卡。开工基线为远端 `11a4a4f1278fa01cec7636f477b2fd042bd5908e`。已核对 7 项直接前置及全部递归前置与拆分余卡，合计 47 项 DONE。开工时同分支及同卡开放 PR 查询为空。开工时 DEV-2 与集成席位正在处理 WP05-06，其登记资源与本卡四项资源无交集。

本卡负责候选分支、准确技术引用及差异、问题独立版本、全候选评审包、ITER-OA-APPLICATION/1 映射和持久送审。正验收覆盖多候选双向相等、分列摘要、同键同轮及启动丢响应后按原 engineStartId 恢复。反验收覆盖首项代全集、同 ID 异版、缺项、超域、封闭 OA 枚举及旧回调隔离。WP05-18 移交的原场景包括 72 项 ITER TC、27 项共享 AC 和批准工作簿 30 项 AC。决定应用与评价关闭分别接续 WP05-20 与 WP05-21。

## R1 返工交付

合入 Main 的提交为 `7bb3815d172a24fdba2d4c5a2721091f9c40d553`。首轮受验提交 `5af5c77c01367dac93130eb41b3f5251b7355c76`、树 `6c7c69020c7e5376978d91eebdd69657236b54ee`。修正受验提交 `60ba6a27f6d642e8b374b5c2a9b59d2a9907dd42`、树 `ec17c04894e2ddd2be67aad2a77fb3a1b431be52`。两次均从完整 Git 树编译，根 Directory.Build.props 随快照核对。SIMULATED，隔离 PostgreSQL 18.6，.NET 10.0.404 Release，Node 20.19.0。[两树输入与复用记录](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/tree-comparison.json>)

| 复核项 | 实现位置 | 实际验证 |
|---|---|---|
| 业务角色读取与送审 | `CP6.Core/Services/Plm/IterationReviewStoreV1.cs:20` 与 `CP6.Persistence.PostgreSql/Migrations/Core/20261129114500_IterationReviewNativeIdentities.cs:36`，登记触发器在 `CP6.Persistence.PostgreSql/Migrations/Core/20261129114500_IterationReviewNativeIdentities.cs:140`，就绪检查核对触发器、函数与启用状态。 | `Wp0519_R1_forward_migration_business_login` 从旧 schema 前滚。独立普通登录无超级用户、属主和登记表写权；观察真实事务阻塞，登记提交后采用原 Round；读回及同键复送锁定原字节。 |
| 当前及旧包的冻结问题 | `cp6.web/src/views/plm/IterationReviewPanel.vue:51`、`cp6.web/src/views/plm/IterationReviewPanel.vue:83`、`cp6.web/src/views/plm/IterationReviewPanel.vue:150` | 页面组合在新增、修订、移除三种变化下各打开当前包→旧包→当前包，另核空包和撤权清理。 |
| 在审修改与双摘要（TC-020） | `CP6.WebApi/Controllers/Plm/IterationCandidateController.cs:20`、`CP6.Core/Services/Plm/IterationCandidateService.cs:108`、`CP6.Core/Services/Plm/EngineeringIterationService.Candidates.cs:16` | 真实 PATCH 在设计中验证原始引用、CAS 与原键；在审拒绝后版本、候选原字节、包引用及快照原件均相同。 |
| 缺策略（TC-064）与派发超时（TC-069） | `CP6.Core/Services/Plm/IterationReviewOwnerV1.cs:160`、`CP6.Tests/Erp/IterationReviewSubmissionHttpPostgreSqlTests.cs:127` | 缺策略拒绝并保持零轮次、零 Outbox、原键未知；OA 查询超时后保持在审与派发结果待确认。按原键查询、实际 TLS 接纳、丢响应恢复后只有一条 submission 及一个 FLOW。 |
| 范围与字段授权（TC-047、工作簿 AC-024） | `CP6.Tests/Erp/Wp0519ReworkPostgreSqlTests.cs:143` | 已授权读包、历史方案、文件下载及回执；跨租户与随机 ID 返回相同拒绝，隐藏字段、撤销 FILE 查询权后重新读取受阻。两个跨 Owner 剩余出口见下文各自原行。 |

承接的 129 项原 AC 中，10 项有覆盖原件，119 项继续开放。TC-020、TC-064、TC-069 在本轮闭合。TC-047 的技术副本授权与发放审计由 PLANNED 的 WP05-17 接续，工作簿 AC-024 的迭代决定/问题写入及回执授权矩阵由 PLANNED 的 WP05-20 接续。TC-013 和工作簿 AC-007 沿袭 WP05-18 缺少免实物批准原件的记录。浏览器的三个 PRE_EXISTING 场景上轮均停在“当前范围没有项目”；本轮未跑浏览器。送审后真实浏览器读取当前/旧包、决定应用及撤回重新授权正例由 WP05-20 联验，需求变更进入在审输入由 WP05-15 联验。[主线台账及完整前置](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/remote-60ba6a27.json>)

| 本轮定向组 | 通过 / 失败 / 跳过 | 原件与 SHA-256 |
|---|---:|---|
| 返工组合与完整 ApprovalDispatcherTests | 11 / 1 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/final-r1-direct/results.trx>) · `6b9395ebacde29ededc1bd3ec5bd4f0c5d301abb0df7bac06aaafcb7f573c6db` |
| 迭代组其余用例，含 WP05-18 | 71 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/final-iter-regression/results.trx>) · `42987655214ea0582bb22618cdefc9e4bbdec3be125e4fd6262894317ee72f6d` |
| 修正后定向复验 | 1 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/fix-directed/results.trx>) · `3665679ac67a7c960f695c2545154e993c984609820ca9fd05fd29235b95b2a7` |
| 四个受影响页面 Vitest（final-affected-web） | 92 / 0 / 0 | [JSON](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/final-affected-web/vitest.json>) · `91a911e5ceb572ce6c75ece70e454e32a6c7249664c80d3479d2ce29a1ce4c25` |
| final-type | 退出码 0 | [日志](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/final-type/output.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| final-vite | 退出码 0 | [日志](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/final-vite/output.log>) · `e1ad9dd09dd6c24ea70046ea027dde11f59729e7d511c0e8d980a740493464f3` |

两个初轮 .NET 筛选组互斥，覆盖原迭代组 75 项和完整派发组 7 项。复验后 83 个不同用例通过。首轮设计中 PATCH 的反例提供了与空原件相同的清单；修正为追加未登记的 BOM 引用，复验同时核对拒绝、有效修订及原键重放。每组使用独立的 C 盘夹具及派工范围内端口。[逐例、源码树和原件索引](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/verification-index.json>)

本轮执行范围由返工卡限定在上述组。全量沿用修正候选 `c5dcd216adfb1b8882f4232d386f368342517cb6` 的 R0 原件：全量 Vitest 3657 通过、3 失败，另有 1 个文件收集失败。历史服务端迭代、共享调用方及当前权限三组合计 281/281。R1 变更的迁移、Store 与页面以本轮定向原件验收。详情及基线同例对照见下文 R0 表。

相对 `origin/main@365c214e` 的交付含一项前滚迁移。本轮改动与 WP05-06 主线文件交集为零。C 盘夹具和编译目录已回收。此前累计 13,779 秒，统计至报告生成累计 19,006 秒（含等待）；交付时刻及最终精确秒数在回执。DEV-1 保留给总控复核。[完整差异统计](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/diff-stat.txt>) · [回收记录](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/cleanup.json>) · [最终回执](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/RECEIPT.md>)

## R1 实现前不变量

返工从总控复核的 `b0276cab` 接续。合并提交 `7bb3815d172a24fdba2d4c5a2721091f9c40d553` 的第二父提交为 `365c214ef3c6c9f3c89b343f1496e0f45ed1f03a`。总控角色探针读、写均得到了 42501。

1. 业务角色只能读取原始身份登记。部署登记和评审冻结在同一环境和租户内按事务顺序决定采用的原件。读回只核已保存的登记 ID。测试分离迁移属主、业务角色和登记写入方，核当前身份、授权、实际读写及并发等待。
2. 选定轮次的问题只从其不可变包读取，按问题 ID 和独立版本比对当前集合。新增、修订及当前集合缺失分别显示。切换旧包、刷新、撤权均须重新核对两边读权。设计中待送审的问题单独标明。
3. 在审技术引用修改拒绝且候选和包的摘要不动。未给评审策略时拒绝默认批准。派发超时保持迭代及同键恢复。租户／动作／对象／字段／附件均按当前权限读写。五项原 AC 按真实入口和剩余断言逐项核实，接续卡必须仍未完成。

## 首轮实现前不变量

1. 服务端在可信环境、租户和当前迭代内锁定完整候选集合。提交与冻结的每个身份、版、内容摘要及准确引用均须双向相等，拒绝遗漏、重复、异版、多项和超限。保存技术发生位置、准确父项、差异、独立问题版本以及输入的原件。
2. 评审包、技术清单、aggregate、OA snapshot 各按自身合同计算摘要。绑定持久保存原 Round、Package、Policy、技术身份与准确 OA 键。超域只可通过已登记的不可变双向别名映射。原始字节及摘要可回查。拒绝未注册映射和超传输上限的整体命令。
3. 同一事务内冻结 Package、Aggregate、Binding、Round、InReview、Owner Outbox、CommandReceipt 和 Audit。Owner 和路由来自服务端注册。相同原键与载荷恢复原轮次，异体冲突，未知提交按原键查询。OA 启动状态未知时查该 Submission 原 engineStartId。
4. 本地 rejectDisposition 只在冻结策略和映射内取 RETURN 或 REJECT。OA 的 Engineering 与决定保持封闭合同。持久路由只能由该路由的写入方驱动，旧同步回调不得并行改变 ITER。
5. 对外读取、原结果恢复及最终写入分别检查当前租户、主体、对象、动作、字段及所有原来源。页面数据只在全部所需读权有效时显示，身份或权限版本变动清空缓存并废弃在途响应。在登记原键前核可写性，确定性拒绝只清理匹配键，结果未知保留恢复入口。
6. 写权限、来源、角色、策略、可写状态、CAS 与审计在同一业务事务和最终决定点成立。PostgreSQL 40001 重开整笔写事务，耗尽返回 503 TECHNICAL_RETRY，保留原键可重试；旧轮和已冻结原件可按原授权重新读取。新增迁移函数须收回 PUBLIC EXECUTE。

## 实际交付与验收入口

沿用 `EngineeringIterationService`、`IterationCandidateService`、`IterationReviewOwnerV1` 和 OA 既有 TxS/TxE。每次提交固定完整本地集合，按准确候选身份排序，校验每项技术清单的算法、规范化版本与原文摘要。UI 可逐候选查看原技术依据、差分、问题版及各级摘要。读回从存储的评审包重新生成映射原件，逐字核对 OA 存档。注册源可提供非 UUID 原轮次、包及策略引用。派发服务地址、业务 Owner、授权和实际 actor 继续由服务端解析。

前滚迁移 `20261129114500_IterationReviewNativeIdentities` 添加可选服务端身份登记、提交所采用的登记 ID 及 OA 有效轮次唯一索引。登记按环境、租户、种类、来源 ID、版、摘要和批准注册版绑定，保存完整 schema 字节、schema SHA-256 和原身份字节。域内 Unicode 原值照录；超域引用使用该条不可变登记的 UUID。业务主体经原评审包读权回查。部署登记只通过受控数据库登记方操作。迁移收回 `PUBLIC EXECUTE`，旧行默认空登记并保留原 OA 键、原字节和授权。SQL 写栅验证当前候选全集，以及 aggregate 每个成员的身份、版、摘要、准确技术引用和原件。旧同步审批派发遇到 ITER 专用 bizType 时拒绝调用回调。

### 对外出口与写入条件

| 出口 | 返回及当前授权 | 原命令与并发 |
|---|---|---|
| 工程修订选择器列表；候选分页、准确详情、两版差异 | 工程修订或 ITER 的 query、租户、对象和字段，另含该项实际使用的产品、准确需求、技术来源及文档等 query。候选差异须同时能读两边及父项。每项随结果返回动作清单。 | 只读。冻结候选内容与显示用权限元数据独立。 |
| 评审上下文、详情、候选与问题在旧包中的引用 | 核 ITER、原迭代、候选各版、冻结问题所引用的历史轮次和每个证据原件。R2 到达时仅披露已授权读取的 R1 不再是当前版本；旧包中术语与字节保留原状。 | 上下文 ETag 绑定迭代、完整候选、策略、已有轮及每个问题的独立版本。上下文只读；详情重算 aggregate 与 binding。 |
| 候选创建与修订、提交策略与送审 | 当前主体分别有 candidate-write、review-policy 或 review-submit，并满足字段可写性。送审复核迭代可写、来源、策略与评审人分离及最终授权。策略和评审人选择均通过原授权目录。 | 持原键、载荷、迭代引用和 ETag。送审在同一事务落 InReview、包、aggregate、binding、round、Owner outbox、操作回执及审计。 |
| 问题列表、创建、答复、备注、独立验证、降级及原操作 | query 及准确包和证据；修改另核 review-issue、review-issue-verify 或 review-issue-degrade 和实际责任人、当前问题及适用策略。 | 以独立问题 revision、问题集合 ETag 和操作 ID 写入。回读记录的 actor、contract 和对象须匹配。 |
| 申请应用上下文、应用决定与重新授权、撤回及重新授权、业务授权列表与修订 | 延用原 query、review-apply、review-withdraw、review-delegate、对象与当前专业角色/委托，页面按实际 query 集显示。待办另需 OA query/approve 与 review-decide。 | 应用 ETag 和原回执、撤回控制 rowversion、授权 expectedVersion；整笔 40001 重试涵盖这些入口及原键关闭。OA 专用决定合同、专业签署及本地结果分别留证。 |
| 五类业务操作的查询、关闭、原结果重放 | 查对应 journal 的 actor、原 contract、对象与当前数据权限；未知键可由当前主体按原协议关闭，已提交返回当前仍可读的原结果。 | 复用 `RetrySerialization`。只有 PostgreSQL 40001 重开整笔事务，连续两次失败为 503 TECHNICAL_RETRY；查询原结果沿用原键。 |
| 浏览器候选、评审、问题及决定操作 | 动作、全部必要读权、主体与租户变化同步清空页面，废弃在途响应。可写行和当前阶段由页面在取得 Web Lock 及校验 scope 后再次确认。 | 原键按租户与 actor 保存；确定性拒绝仅移除匹配的原记录，丢响应、锁等待、限流、Retry-After 或原件不符保留。 |
| ITER 专用内部 OA 送审、TxE 和旧同步派发 | OA 使用已注册受众、固定服务身份及不可变包核验授权。直接浏览器参数不能选择 Owner。 | 接受后以 SubmissionId 作为 engineStartId，未知结果查同一原件。旧派发在调用已登记 callback 前拒绝该专用 bizType。 |


#### HTTP 路径与验权入口

以下均为现行路由。读请求逐项复核当前主体和原来源。写入与原键查询按上表的服务端动作、版本条件及回执执行。

| 业务入口 | 方法与路径 | 对应的授权、回执或 CAS |
|---|---|---|
| 修订选择器 | `GET /api/engineering-revisions/owner-v1` | 工程修订和该行每项来源的 query，只读。 |
| 候选列表 | `GET /api/iteration-candidates/owner-v1/{iterationId}` | 候选所属迭代、当前页每行及技术来源 query。 |
| 候选原版 | `GET /api/iteration-candidates/owner-v1/{iterationId}/{id}` | 准确 ID／version、源权限及字段。 |
| 两版差异 | `POST /api/iteration-candidates/owner-v1/{iterationId}/compare` | 两边准确技术来源及父项均可读。此 POST 只比较。 |
| 候选创建／修订 | `POST /api/iteration-candidates/owner-v1/commands` | candidate-write、迭代 ETag、修订 CAS 和原键。 |
| 候选原键查询 | `GET /api/iteration-candidates/owner-v1/operations/{id}` | 原命令主体、对象及当前可读结果。 |
| 候选未知键关闭 | `POST /api/iteration-candidates/owner-v1/operations/{id}/close` | 原键恢复或关闭既有 journal。 |
| 评审角色 | `GET /api/engineering-iterations/owner-v1/review-roles` | 已有专业角色目录与当前主体。 |
| 评审人选 | `GET /api/engineering-iterations/owner-v1/{id}/reviewers` | 当前迭代及候选评审人目录。 |
| 评审上下文 | `GET /api/engineering-iterations/owner-v1/{id}/review-context` | ITER query、候选／问题／证据读权、组合 ETag。 |
| 冻结策略 | `POST /api/engineering-iterations/owner-v1/{id}/review-policies` | review-policy、If-Match 和原操作 ID。 |
| 持久送审 | `POST /api/engineering-iterations/owner-v1/{id}/review-submissions` | review-submit、If-Match、完整候选与策略，同键恢复。 |
| 评审原键查询 | `GET /api/engineering-iterations/owner-v1/review-operations/{id}` | 核原 journal、actor、contract、对象及历史原件读权。 |
| 评审未知键关闭 | `POST /api/engineering-iterations/owner-v1/review-operations/{id}/close` | 按原 journal 关闭／取回；写冲突重开事务，耗尽返回可重试 503。 |
| 冻结原件 | `GET /api/engineering-iterations/owner-v1/{id}/review-submissions/{submission}` | 准确迭代／submission、历史候选、问题和附件原件读权。 |
| 应用上下文 | `GET /api/engineering-iterations/owner-v1/{id}/review-submissions/{submission}/application` | 当前轮、准确原包、当前主体与来源。 |
| 应用决定 | `POST /api/engineering-iterations/owner-v1/{id}/review-application` | review-apply、If-Match、原键与最终业务授权。 |
| 应用重新授权 | `POST /api/engineering-iterations/owner-v1/{id}/review-application/reauthorize` | review-apply、新命令、原回执与当前授权。 |
| 本轮业务委派 | `GET /api/engineering-iterations/owner-v1/{id}/review-submissions/{submission}/business-grants` | 原轮次、当前专业角色／主体及可读授权。 |
| 保存委派 | `POST /api/engineering-iterations/owner-v1/{id}/review-business-grants` | review-delegate、expectedVersion、原键与 acting-as。 |
| 委派原键查询 | `GET /api/engineering-iterations/owner-v1/review-business-grant-operations/{id}` | 核原 journal、actor、contract、对象及历史原件读权。 |
| 委派未知键关闭 | `POST /api/engineering-iterations/owner-v1/review-business-grant-operations/{id}/close` | 按原 journal 关闭／取回；写冲突重开事务，耗尽返回可重试 503。 |
| 应用原键查询 | `GET /api/engineering-iterations/owner-v1/review-application-operations/{id}` | 核原 journal、actor、contract、对象及历史原件读权。 |
| 应用未知键关闭 | `POST /api/engineering-iterations/owner-v1/review-application-operations/{id}/close` | 按原 journal 关闭／取回；写冲突重开事务，耗尽返回可重试 503。 |
| 问题列表 | `GET /api/engineering-iterations/owner-v1/{id}/review-issues` | 准确轮次、历史问题和各附件原件。 |
| 改写问题 | `POST /api/engineering-iterations/owner-v1/{id}/review-issues` | 按动作核 review-issue、verify 或 degrade，独立问题版本及 If-Match。 |
| 问题原键查询 | `GET /api/engineering-iterations/owner-v1/review-issue-operations/{id}` | 核原 journal、actor、contract、对象及历史原件读权。 |
| 问题未知键关闭 | `POST /api/engineering-iterations/owner-v1/review-issue-operations/{id}/close` | 按原 journal 关闭／取回；写冲突重开事务，耗尽返回可重试 503。 |
| 申请撤回 | `POST /api/engineering-iterations/owner-v1/{id}/review-submissions/{submission}/withdraw` | review-withdraw、控制 rowversion、原点和原键。 |
| 撤回重新授权 | `POST /api/engineering-iterations/owner-v1/{id}/review-submissions/{submission}/withdrawals/{previous}/reauthorize` | review-withdraw、blocked 原命令、当前 rowversion 及新键。 |
| 撤回原键查询 | `GET /api/engineering-iterations/owner-v1/review-withdrawal-operations/{id}` | 核原 journal、actor、contract、对象及历史原件读权。 |
| 撤回未知键关闭 | `POST /api/engineering-iterations/owner-v1/review-withdrawal-operations/{id}/close` | 按原 journal 关闭／取回；写冲突重开事务，耗尽返回可重试 503。 |

### 原卡正反验收与组合用例

| 正反验收 | 对应自动化与观察点 |
|---|---|
| 完整多候选、技术／原包／aggregate／快照摘要分别可证 | `Wp0519_registered_originals_complete_set_replay_and_lost_engine_start_keep_one_round`、`IterationReview_native_complete_package_atomic_stage_mapping_original_and_edit_lock`，及 21 项候选页面提交。 |
| 同键恢复同一包、轮次、回执和引擎实例 | 上述丢 TxE 响应用例；`IterationReview_actual_C02_TLS_submission_intake_lost_ack_original_recovery_and_native_FLOW_start` 走实际 OA HTTP 收件与原键。 |
| 不得只取首候选、缺项、重复身份、同 ID 异版或超域截断 | `Wp0519_registered_originals`、`Wp0519_returned_round`、`IterationReview_complete_set_beyond_page_limit_and_oversize_snapshot_never_truncates_or_freezes`；未知登记不产生 outbox 或业务原件。 |
| 域内准确键、超域持久 UUID、准确 schema/原值、未登记算法 | `Wp0519_native_round_and_registered_policy_alias_preserve_both_domains` 实际保留 100 个非 BMP 字符，长策略引用走别名；另一组合核长包、长轮次与域内策略；`Wp0519_unregistered_schema` 核来源未注册及原件不变。 |
| rejectDisposition 保留在本地，旧同步 callback 不能另写 | `IterationApplication_frozen_RETURN_and_REJECT_map_native_stages_without_implicit_closure`、`Wp0519_registered_originals` 及 `Wp0519_iteration_persistent_route_excludes_even_a_registered_legacy_callback` 的通过／拒绝两个分支。 |
| 原界面与数据库组合 | `Wp0519_concurrent_hold_and_submit`；`Wp0519_returned_round` 贯通退回、问题独立版、附件、再送审、后继需求和旧轮读取；`Wp0519_policy_and_submission_serialization`、`Wp0519_issue_grant_withdrawal_and_unknown_closures` 及 WP05-18 原键冲突回归；页面持锁检查、撤权事件、确定性拒绝与未知保留。 |

### 已采纳修订与跨卡义务

- 持久 OA 修订 `PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING-POS` 和 `-NEG` 的送审段见上表。R1-01 至 R1-04 在本卡核注册、完整成员、摘要域、UUID 别名、封闭载荷及原件。R1-05、R1-06 的决定 Inbox、GAP、BLOCKED 追加链、回执重投、外部专业效果和终态竞争仍由未完成 WP05-20 收口。两个跨段修订的整体验收保持开放。
- WP05-14 的 AC-REQ-007、AC-REQ-008 沿用已固定需求集、成员及输入；当前包保留 R1，R2 只触发后继观察。FB01-004 的实际 ENG 冻结归 WP05-12。已采纳基准为 CP6-WP05-01-ACCEPTANCE-BASIS/1.2.0。[批准清单](../WP01-01/adoption-v1.2/manifest.json)
- WB-01/02/04/05/08/10/11/14/15/16/18 已有 WP05-18 局部原件，本卡补送审原键、读权、冻结与暂停。WB-03 的完整前置头及 WB-12 的旧轮深读/排序由 WP05-20 接续；WB-06/07/09/13/17 的深链、时间/动作、导出与评价整体验收由 WP05-21 接续。原场景及原工作簿的每个缺口见下表；目标 PLM-ITER-01 保持开放。[适用观察义务](../../task-deliveries/WP05-01/supplements/review-r1/README.md)

## 原验收逐条出口

原目录 99 项以及批准工作簿 30 项均按原编号核对。每条未完成项保留未验断言和承接方，临时关联沿用上卡总控决定。具名未完成卡均已按基线台账复核，补充卡提议尚待立卡。标记“同树组合用例”的结论以本报告最终候选 TRX 和页面原件为准。来源见[逐项目录](../../assessments/20261011/catalogs/engineering-oa.json)与[WP05-18 交付](../WP05-18/DELIVERY.md)。

| 原编号 | 场景 | 验证及缺口 | 结果与出口 |
|---|---|---|---|
| `TC-PLM-ITER-01-001` | 工程项目建档 / 正常与留证 | WP05-18 交接记录：项目、编号及首版原件同事务，缺来源以未选产品呈现；未单独枚举跨域零写集。验收须对照产品、工单、库存三方写集。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 建档跨域写集）；临时归属 WP05-23 |
| `TC-PLM-ITER-01-002` | 空项目未填负责人即激活 | WP05-18 交接记录：`Wp0518_draft_without_owner` 核负责人为空、422 OWNER_REQUIRED、草稿和原键未改。待直接核对拒绝前后的任务与工单零写集。 | 未完成 · 建议新补充卡（Main ITER 建档与 ERP 工单零写集）；临时归属 WP05-23 |
| `TC-PLM-ITER-01-003` | 输入要求纳入迭代 / 正常与留证 | WP05-18 交接记录：`Wp0518_candidate_keeps` 与 `RequirementImpact_actual_FLOW` 核源、原成员、集、输入和显式后继；逐条工程目标采用与签署仍待联验。 | 未完成 · WP05-15 |
| `TC-PLM-ITER-01-004` | 客户需求由R1变为R2 | `Wp0519_returned_round` 在第二轮送审后创建同一需求集 R2，重读时明确观察后继，冻结的每个候选、原包和 OA 载荷仍使用 R1。组件用例“明确显示需求已有后继版本”核对提示，采用新版本须显式修订。 需求集的名称和适用范围已实际修订，客户需求原单发布 R2 后推送到在审输入的整条路径待验。 | 未完成 · 建议新补充卡（Main 客户需求原单版本推送至在审输入）；临时归属 WP05-15 |
| `TC-PLM-ITER-01-005` | 建立一轮工程迭代 / 正常与留证 | 已核迭代创建原键及送审 PENDING。原场景在创建迭代时观察前轮关系与 OA 待派发，两个业务时点的整例未运行。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-006` | 相同请求重复建迭代 | WP05-18 交接记录：`Wp0518_change_requires` 对同一迭代键重放取得同一 ID、版本和摘要，序列未多取；`Wp0518_concurrent_iteration` 以独立连接重查原键。 | 已覆盖 · WP05-18 原件 |
| `TC-PLM-ITER-01-007` | 新品无父基线 / 正常与留证 | WP05-18 交接记录：`EngineeringIteration_changed_project_site` 与 `Wp0518_change_requires` 覆盖新品解释和改型拒绝；已发布状态及设计前未解析产品的专门判据尚缺。缺项由 ITER 与工程产品共同验设计前解析时点。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 新品来源解析）；临时归属 WP05-11 |
| `TC-PLM-ITER-01-008` | 改型缺父基线 | WP05-18 交接记录：`EngineeringIteration_changed_project_site` 拒缺父基线，完整但无真实 ECO 的请求也拒绝；既有合同返回 503 ENGINEERING_PARENT_CHANGE_OWNER_REQUIRED，原提案指定 422 BASELINE_REQUIRED。 | 未完成 · WP05-26 |
| `TC-PLM-ITER-01-009` | 方案分支与比较 / 正常与留证 | `Wp0519_returned_round` 核对退回、两个独立 ID、准确父项与差异、旧技术附件、否决决定和问题补充意见。与父技术基线关联的多分支风险及选择判据仍需独立冻结场景。 | 未完成 · WP05-12 |
| `TC-PLM-ITER-01-010` | 否决方案被新方案覆盖 | 读回 A 的原版、技术附件、REJECTED 决定和问题补充意见，B 具有独立 ID 并引用 A。还需逐字比对原专业签署中的否决理由及其失败证据。 | 未完成 · WP05-20 |
| `TC-PLM-ITER-01-011` | 技术对象精确引用 / 正常与留证 | 已核准确受控文档、质量和配置原件。四类技术对象含工艺、BOM 的同轮发生位置与原指定动态修订拒绝仍待联合取证。 | 未完成 · WP05-11 |
| `TC-PLM-ITER-01-012` | 引用latest图纸 | 工程组件入口校验准确文档修订。本卡从服务端检查原件冻结，未以含 latest 的历史候选经原送审入口观察指定 422 EXACT_REVISION_REQUIRED 及零轮次。 | 未完成 · WP05-11 |
| `TC-PLM-ITER-01-013` | 任务与交付物 / 正常与留证 | PRE_EXISTING，沿袭 WP05-18 交付报告同编号原行。任务与已批准交付物、准确方案引用有原件；免实物批准与替代证据的权威原件未获该场景验证。 | 未完成 · 建议新补充卡（Main ITER 任务免实物批准与替代证据），暂挂 WP05-21 的关闭证据矩阵，补充卡立卡后改挂 |
| `TC-PLM-ITER-01-014` | 任务100%但试验失败 | WP05-18 交接记录：确认后工作率 100% 和模拟专业 FAIL 同时可见；真实 ADOPT 阻断以及其 409 错误码待实测。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-015` | 里程碑与进度 / 正常与留证 | WP05-18 交接记录：`Wp0518_fixed_plan` 和独立确认覆盖权重、阻塞、取消及零分母；里程碑独立验收证据与决定尚未执行。须取得里程碑受派验收人的独立决定。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 里程碑验收决定）；临时归属 WP05-21 |
| `TC-PLM-ITER-01-016` | 所有任务取消/权重分母0 | WP05-18 交接记录：`Wp0518_fixed_plan` 验证全取消时 Percent 为空且保留 IN_DESIGN；组件验证工作进度显示破折号。 | 已覆盖 · WP05-18 原件 |
| `TC-PLM-ITER-01-017` | 开始设计与暂停 / 正常与留证 | WP05-18 交接记录：`EngineeringIteration_exact_approved_input`、`Wp0518_resume_rechecks` 和 `Wp0518_resume_waits` 核启动、暂停、原阶段、当前来源与外部回执。待由试制 Owner 提供恢复时未自动推进外部执行的原事实。 | 未完成 · WP05-23 |
| `TC-PLM-ITER-01-018` | 暂停时并发提交评审 | `Wp0518_candidate_keeps` 在已暂停时核 409 ITERATION_HELD 与零轮次；`Wp0519_concurrent_hold` 另以两条原生连接同时竞争，同一 CAS 只提交一方。 | 已覆盖 · 同树组合用例 |
| `TC-PLM-ITER-01-019` | 提交方案评审 / 正常与留证 | 已逐项核候选、技术检查原件、问题版本、评审策略引用、映射及送审后锁定。原业务验证策略与外部 VER 计划的完整逐字段交接尚未联验。 | 未完成 · WP05-22 |
| `TC-PLM-ITER-01-020` | 送审后修改 BOM 引用 | 真实 PATCH 的 objectRefs 由当前来源检查逐项核对；设计中准确修订和原键重放，在审拒绝 409 IMMUTABLE_REVIEW，核对候选原件和评审包摘要。 | 已覆盖 · R1 定向 冻结技术引用 |
| `TC-PLM-ITER-01-021` | 评审意见与问题 / 正常与留证 | WP05-18 交接记录：`IterationApplication_open_issue_blocks` 核回复、独立核销和原件；逐发生位置、委托与全部问题级别未逐项运行。 | 未完成 · WP05-20 |
| `TC-PLM-ITER-01-022` | 问题作者自己关闭 | WP05-18 交接记录：`IterationApplication_open_issue_blocks` 核独立复核路径；未以无权作者 VerifyClose 贯通正式 ADOPT 阻断。 | 未完成 · WP05-20、WP05-21 |
| `TC-PLM-ITER-01-023` | 评审决定应用 / 正常与留证 | WP05-18 交接记录：`IterationApplication_open_issue_blocks` 与 `IterationWithdrawal_late_approved` 覆盖当前轮次和迟到事实；完整专业决定矩阵待复核。 | 未完成 · WP05-20 |
| `TC-PLM-ITER-01-024` | 旧OA通过回调迟到 | WP05-18 交接记录：`IterationWithdrawal_late_approved_fact` 证明撤回旧轮的批准用原键取得 STALE RECEIPT；新轮摘要和旧回调抵达次序的原组合待验。 | 未完成 · WP05-20 |
| `TC-PLM-ITER-01-025` | 送审退回和再提交 / 正常与留证 | `Wp0519_returned_round` 经真实 OA 否决并应用，核 IN_DESIGN 后同 ID 新版、独立分支、新轮次，以及原包、意见和决定的回读。 | 已覆盖 · 同树组合用例 |
| `TC-PLM-ITER-01-026` | 撤回与批准竞争 | WP05-18 交接记录：`IterationApplication_and_withdraw_missing_outbox` 核两连接竞争一个有效控制迁移；两份请求审计的原断言待验。 | 未完成 · WP05-20 |
| `TC-PLM-ITER-01-027` | 验证计划交接 / 正常与留证 | WP05-18 交接记录：未向 VER 建立计划并凭准确 PlanId 关联本轮技术基线和验收条件。 | 未完成 · WP05-21、WP05-22 |
| `TC-PLM-ITER-01-028` | 验证计划请求超时 | WP05-18 交接记录：未注入 VER 建计划后丢失应答并按同键取得原 PlanId。 | 未完成 · WP05-21、WP05-22 |
| `TC-PLM-ITER-01-029` | 验证证据读取 / 正常与留证 | WP05-18 交接记录：VER 投影已校验准确范围；生产源尚无完整样件、原报告、复用/复测包。 | 未完成 · WP05-22、WP05-24 |
| `TC-PLM-ITER-01-030` | 报告属于另一基线 | WP05-18 交接记录：尚未用独立基线 A 的专业报告申请采纳基线 B。 | 未完成 · WP05-24、WP05-21 |
| `TC-PLM-ITER-01-031` | 新版对旧验证影响 / 正常与留证 | WP05-18 交接记录：尚未以逐要求的 VER 批准评价区分可复用、需复测和不适用。 | 未完成 · WP05-24 |
| `TC-PLM-ITER-01-032` | 修改公差沿用旧PASS | WP05-18 交接记录：未用修改公差后的候选核旧 PASS 与新复用决定。 | 未完成 · WP05-24 |
| `TC-PLM-ITER-01-033` | 形成迭代评价 / 正常与留证 | WP05-18 交接记录：本卡确认任务不推进评价；四种结果类型及强制条件由评价入口实测。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-034` | REJECT迭代正常结案 | WP05-18 交接记录：尚未贯通失败原报告、理由、处置与 Closed + REJECT。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-035` | 关闭迭代 / 正常与留证 | WP05-18 交接记录：恢复会阻塞未决 OA 请求；结果型结案还要核问题移交、验证及外部执行。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-036` | 试制运行中结案 | WP05-18 交接记录：未构造 MES 试制进行中时的 Close / EXTERNAL_PENDING。 | 未完成 · WP05-21、WP05-23 |
| `TC-PLM-ITER-01-037` | 派生后续迭代 / 正常与留证 | WP05-18 交接记录：已评价或已关闭父迭代派生后继的行为未运行。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-038` | 派生后继重复请求 | WP05-18 交接记录：未执行已关闭父迭代同键重复派生且不继承旧 PASS。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-039` | 并行修改与重定基线 / 正常与留证 | 已验证受控差异与保留原件。旧版、受控重定及放弃三种处理的同轮比较未贯通。 | 未完成 · WP05-12 |
| `TC-PLM-ITER-01-040` | 并行分支写过期源 | 旧准确版进入新轮被拒。BL-A 到 BL-B 并发变更且沿原轮冻结的组合仍需工程基线。 | 未完成 · WP05-12 |
| `TC-PLM-ITER-01-041` | 受控基线冻结交接 / 正常与留证 | WP05-18 交接记录：`EngineeringBaseline_native_freeze` 为上游准确冻结回归，评价后再派生、新冻结请求与权限边界未贯通。 | 未完成 · WP05-12、WP05-21 |
| `TC-PLM-ITER-01-042` | 基线冻结响应丢失 | WP05-18 交接记录：上游基线原件可回读；冻结在 Owner 成功后丢 ACK 的 ITER 回链、无重复基线仍待测。 | 未完成 · WP05-12、WP05-21 |
| `TC-PLM-ITER-01-043` | 发布进度只读关联 / 正常与留证 | WP05-18 交接记录：尚未展示各工厂 REL 的接收、就绪、采用与准确源链接。 | 未完成 · WP05-34、WP05-36 |
| `TC-PLM-ITER-01-044` | 工厂仅部分采用 | WP05-18 交接记录：未构造一个工厂采用且另一个拒收后的 Partial。 | 未完成 · WP05-36 |
| `TC-PLM-ITER-01-045` | 工程变更上下文 / 正常与留证 | WP05-18 交接记录：伪造改型 Ref 已拒绝；真实 ECR/ECO 批准范围和对 WO、PO、Demand 的独立影响待接入。 | 未完成 · WP05-25、WP05-26 |
| `TC-PLM-ITER-01-046` | ITER试图越域写库存 | WP05-18 交接记录：实际 Program POST 对 stockQty、woMaterials、bom 返回 400，原键 UNKNOWN；原提案 PATCH / 422 及库存、WO 写集对照尚缺。须由 API、BOM、库存及工单 Owner 一起确认原 PATCH 状态码和写集。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 越域字段外部合同核对）；临时归属 WP05-23 |
| `TC-PLM-ITER-01-047` | 租户与对象授权 / 正常与留证 | 本卡核对包、历史候选、原回执与受控附件；跨租户已知和随机对象同结果，撤当前字段/FILE 读权阻断披露。技术包发放后的副本下载和审计由发放 Owner 持有，本卡无副本或发放审计写入权。 | 未完成 · WP05-17 技术包发放、副本替换与影响义务，接续副本和审计出口 |
| `TC-PLM-ITER-01-048` | 跨租户读取方案附件 | 版本化文档随原包及问题重新授权。跨租户 Get/Export 的文件地址掩码与多方独立下载证据待验。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-049` | 并发与业务幂等 / 正常与留证 | WP05-18 交接记录：`Wp0518_change_requires`、`EngineeringIteration_concurrent_project_edit` 验证同键重放与 CAS；日志技术过期后仍凭业务原键的组合待测。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-050` | 同键载荷改变 | WP05-18 交接记录：`Wp0518_change_requires` 和 `IterationCandidate_multiple_native` 核异载荷拒绝和原回执；当前合同错误标识为 ORIGINAL_OPERATION_INPUT_CONFLICT，原 ID 提案为 IDEMPOTENCY_CONFLICT。 | 未完成 · WP05-21；建议新补充卡（Main ITER 幂等错误标识核对） |
| `TC-PLM-ITER-01-051` | 来源与审计时间线 / 正常与留证 | WP05-18 交接记录：项目与迭代版本及操作理由只追加；关闭、追加更正和全链审计可见性未完整运行。 | 未完成 · WP05-20、WP05-21 |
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
| `TC-PLM-ITER-01-064` | 没有审批配置 | 未指定策略返回 422 POLICY_REQUIRED；同租户零送审、零派发，原键未知；配置独立审批策略后可送审。 | 已覆盖 · R1 定向 缺策略 |
| `TC-PLM-ITER-01-065` | CONTINUE无后续负责人 | WP05-18 交接记录：未以空交接责任提交 CONTINUE。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-066` | 源证据撤销或不可达 | WP05-18 交接记录：当前证据不可读时可保持技术未知；专业报告作废、保留时间与实际 ADOPT 阻断待验。 | 未完成 · WP05-24、WP05-21 |
| `TC-PLM-ITER-01-067` | 导出完成后权限撤销 | WP05-18 交接记录：未建立导出 Job 后撤权并验证重新下载。 | 未完成 · WP05-21 |
| `TC-PLM-ITER-01-068` | BOM结构同物料不同位置 | 候选与评审包保存 occurrence。两个实际 BOM Item 使用位置及差异的业务核对须采用准确工程源。 | 未完成 · WP05-11 |
| `TC-PLM-ITER-01-069` | OA 派发失败 | 已创建迭代显式送审；OA 查询超时保留在审迭代、原回执及待派发状态。沿原 commandId 查询再投递，一次接纳，回执丢失后原键找回同一 FLOW。 | 已覆盖 · R1 定向 实际 C02 TLS |
| `TC-PLM-ITER-01-070` | 工作权重范围变更 | WP05-18 交接记录：`Wp0518_fixed_plan` 核 3/1 改为 3/2，回读原分母和计划版；工作态变化时技术投影保持 UNKNOWN。待在权重变更前后逐版联合核对历史工作比例与专业状态。 | 未完成 · WP05-24、建议新补充卡（Main ITER 历史比例与专业结果联验） |
| `TC-PLM-ITER-01-071` | 迭代终止后新回调 | WP05-18 交接记录：未投递取消后的 VER 成功回调并核迟到处置。 | 未完成 · WP05-21、WP05-24 |
| `TC-PLM-ITER-01-072` | 软删除含子对象项目 | WP05-18 交接记录：已有子对象和审计的项目删除/归档入口及权限原例未运行。须覆盖父项目归档时子对象、权限和审计。 | 未完成 · 尚无已登记接续卡，建议新补充卡（Main ITER 项目归档）；临时归属 WP05-21 |
| `AC-PLM-FB01-001` | 计划已建但无试制许可 | WP05-18 交接记录：未用真实 VER 计划、无 REL 授权的 H42 启动受控制造。 | 未完成 · WP05-22、WP05-32 |
| `AC-PLM-FB01-002` | 变化通知不是复用决定 | WP05-18 交接记录：未在基线变化后逐要求消费 VER 复用决定。 | 未完成 · WP05-24 |
| `AC-PLM-FB01-003` | 正常各段独立交接 | WP05-18 交接记录：未贯通 H42/H43/H44/H46 的许可、原 WO、现场及验证各段。 | 未完成 · WP05-23、WP05-33、WP05-24 |
| `AC-PLM-FB01-004` | 集合不是来源包 | 已核双候选及技术、包、集合、快照独立摘要。从含两条需求的同一原请求到实际 ENG 冻结清单的完整交接待验。 | 未完成 · WP05-12 |
| `AC-PLM-FB01-005` | 新要求不覆盖在审版 | `Wp0519_returned_round` 在第二轮送审后创建同一需求集 R2，重读时明确观察后继，冻结的每个候选、原包和 OA 载荷仍使用 R1。组件用例“明确显示需求已有后继版本”核对提示，采用新版本须显式修订。 本轮核实了需求集后继。输入采用 R1 后从客户原单收到 R2 并显式修订的原场景，需跨来源联验。 | 未完成 · 建议新补充卡（Main 客户需求推送与评审输入显式修订）；临时归属 WP05-15 |
| `AC-PLM-FB01-006` | 泛digest不能补双摘要 | 组合用例拒绝技术清单算法或原文摘要不符。历史库仅有单一无语义 digest 的真实冻结例待验。 | 未完成 · WP05-12 |
| `AC-PLM-FB01-007` | 报告充分证明FAIL | WP05-18 交接记录：已实际确认交付并用模拟读源投影 FAIL；完整 REQ 归集、证据充分和判不满足仍需专业源。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB01-008` | 高覆盖率不消硬失败 | WP05-18 交接记录：未构造九通过一强制 FAIL 后申请需求满足或 ADOPT。 | 未完成 · WP05-15、WP05-21 |
| `AC-PLM-FB01-009` | 有据不适用与缺证不同 | WP05-18 交接记录：未对照 Q1 有据不适用与 Q2 缺报告的满足性。 | 未完成 · WP05-15、WP05-24 |
| `AC-PLM-FB01-010` | 独立复核正常通过 | WP05-18 交接记录：申请与有权独立确认已覆盖；仍需在同例核当前轮次决定、答复和其他域许可。 | 未完成 · WP05-20 |
| `AC-PLM-FB01-011` | 多一人会签不解除自批 | 送审有分权与专业角色检查。提出人兼主管且有第二会签人的完整签署防自批例待验。 | 未完成 · WP05-20 |
| `AC-PLM-FB01-012` | 无人审批不得自动过 | 已核无有效策略、缺评审人及 OA 缺专业人工角色的分层拒绝。原轮配置无人且消费端不自动批准的完整联验待验。 | 未完成 · WP05-20 |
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

### 批准工作簿

已按 SHA-256 `262f327165510b91753a50598d6e5b5b86972a47bf31aecfcc76fbc0bcc30b38` 核对原工作簿。表内单元格分别指向「受入・テスト」的场景、预期和所需证据。[批准工作簿](<D:/CP6/docs/CP6_完整成果归档_20261009/完整成果/docs/originals/26/262f327165510b91__PLM-ITER-01_工程项目迭代与方案评审_詳細設計書_v0.1_REVIEW.xlsx>)

| 原编号 | 场景与单元格 | 原断言 | 验证及缺口 | 结果与出口 |
|---|---|---|---|---|
| `AC-PLM-ITER-01-001` | 工程项目建档（B11 / N13 / N17） | 建立产品工程目标、责任、计划日期和里程碑。产品尚未解析时允许草稿，但必须标明待解析。 项目和首份目标修订同事务保存，不生成产品、工单或库存。 | WP05-18 交接记录：已验建档、事务编号及里程碑。待核未解析标识和产品、工单、库存零写集。 | 未完成 · 建议新补充卡（Main ITER 建档与 ERP 库存联合取证）；临时归属 WP05-23 |
| `AC-PLM-ITER-01-002` | 输入要求纳入迭代（B44 / N46 / N50） | 从PLM-REQ引用明确RequestId/Revision，逐项登记工程目标、验收条件和来源证据。 更高需求修订到达只标待复核。不得静默替换当前要求。 | WP05-18 交接记录：已验准确需求集、原成员和后继影响。逐项工程目标和满足性签署待验。 | 未完成 · WP05-15 |
| `AC-PLM-ITER-01-003` | 建立一轮工程迭代（B77 / N79 / N83） | 保存本轮目的、责任人、原技术基线、计划范围及前轮关系。编号不是工程修订号。 产生IterationId、输入清单和幂等回执。OA派发未完成时显示待派发。 | 已核独立编号、送审 PENDING 和重放。建迭代时保存前轮关系并同时显示待派发的原例待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-004` | 新品无父基线（B110 / N112 / N116） | 初次新品允许ParentBaselineId为空，但OriginType=NEW_PRODUCT且解释原因。改型必须引用父基线。 未知不是已发布。新产品身份可以尚未解析，进入设计前完成相应来源核验。 | WP05-18 交接记录：已验新品原因及改型拒绝。设计前产品核验和获批 ECO 正例待验。 | 未完成 · WP05-11、WP05-26 |
| `AC-PLM-ITER-01-005` | 方案分支与比较（B143 / N145 / N149） | 同一迭代建立多个候选方案，保留父方案/父基线、差异、风险和选择理由。 各方案独立CandidateVersion，否决方案及附件不可被删除。 | `Wp0519_returned_round` 核对退回、两个独立 ID、准确父项与差异、旧技术附件、否决决定和问题补充意见。与父技术基线关联的多分支风险及选择判据仍需独立冻结场景。 | 未完成 · WP05-12 |
| `AC-PLM-ITER-01-006` | 技术对象精确引用（B176 / N178 / N182） | 方案引用图纸、BOM、工艺、配置的明确对象ID/修订/摘要及发生位置，不接受latest。 技术内容由ENG/PLM-DOC拥有。本册只维护引用与候选差异。 | 已核准确受控文档、质量和配置原件。四类技术对象含工艺、BOM 的同轮发生位置与原指定动态修订拒绝仍待联合取证。 | 未完成 · WP05-11 |
| `AC-PLM-ITER-01-007` | 任务与交付物（B209 / N211 / N215） | 任务绑定迭代/方案、负责人、到期日及交付物条件，提交与确认分离。 Done须有交付物引用或经批准的无需实物说明。实验失败报告也可作为已提交交付物。 | PRE_EXISTING，沿袭 WP05-18 交付报告同编号原行。任务与已批准交付物、准确方案引用有原件；免实物批准与替代证据的权威原件未获该场景验证。 | 未完成 · 建议新补充卡（Main ITER 任务免实物批准与替代证据），暂挂 WP05-21 的关闭证据矩阵，补充卡立卡后改挂 |
| `AC-PLM-ITER-01-008` | 里程碑与进度（B242 / N244 / N248） | 按已确认任务权重汇总工作完成率。里程碑另有验收证据及决定。 完成率不改变迭代/验证/发布状态。无有效权重显示不适用，不显示100%。 | WP05-18 交接记录：已验固定权重和独立专业结果。待验里程碑的独立决定与证据。 | 未完成 · 建议新补充卡（Main ITER 里程碑验收，VER/REL 提供状态原件）；临时归属 WP05-21 |
| `AC-PLM-ITER-01-009` | 开始设计与暂停（B275 / N277 / N281） | 启动前核对目标、输入、责任、日历范围。暂停保留原阶段并控制写命令。 暂停不删除任务和历史。恢复需复核输入与权限，不自动继续外部试制。 | WP05-18 交接记录：已验开始、暂停、恢复及 OA 未决。外部试制保持暂停及责任待验。 | 未完成 · WP05-23 |
| `AC-PLM-ITER-01-010` | 提交方案评审（B308 / N310 / N314） | 冻结本轮ReviewPackage，含输入修订、候选内容清单、差异、问题与验证策略。 评审绑定RevisionDigest和轮次，提交后不能原地修改送审包。 | 已逐项核候选、技术检查原件、问题版本、评审策略引用、映射及送审后锁定。原业务验证策略与外部 VER 计划的完整逐字段交接尚未联验。 | 未完成 · WP05-22 |
| `AC-PLM-ITER-01-011` | 评审意见与问题（B341 / N343 / N347） | 每条问题绑定评审轮次、对象/发生位置、阻塞级别、责任和闭环证据。 作者回复不等于问题关闭。评审人或授权代理确认，保留修改历史。 | WP05-18 交接记录：问题级授权、发生位置和关闭证据待验。 | 未完成 · WP05-20 |
| `AC-PLM-ITER-01-012` | 评审决定应用（B374 / N376 / N380） | 只接受经授权、绑定当前ReviewRound与摘要的决定。技术结论由PLM复核。 重复回调不重复迁移。撤回旧轮次的迟到通过不得解锁新版本。 | WP05-18 交接记录：已沿用批准与撤回原协议。授权决定、旧回调和技术结论的完整矩阵待验。 | 未完成 · WP05-20 |
| `AC-PLM-ITER-01-013` | 送审退回和再提交（B407 / N409 / N413） | 退回进入InDesign。记录原因并派生新的CandidateVersion。再次送审生成新轮次。 原评审包、意见及决定保持可查，不能清空失败痕迹。 | `Wp0519_returned_round` 经真实 OA 否决并应用，核 IN_DESIGN 后同 ID 新版、独立分支、新轮次，以及原包、意见和决定的回读。 | 已覆盖 · 同树组合用例 |
| `AC-PLM-ITER-01-014` | 验证计划交接（B440 / N442 / N446） | 将当前受审基线、逐项验收条件和目的交PLM-VER。请求与结果有独立状态。 只有真实VerificationPlanId回执才显示已建计划。202/超时不代表已验证。 | WP05-18 交接记录：本卡读技术状态。真实验证计划回执及超时接续待验。 | 未完成 · WP05-22 |
| `AC-PLM-ITER-01-015` | 验证证据读取（B473 / N475 / N479） | 聚合PLM-VER的实际受测基线、样件、原始结果引用、复测/复用评价。 只读投影。没有源报告、来源无权访问或引用不一致必须明确阻塞。 | WP05-18 交接记录：已验证模拟专业 FAIL 与缺证 UNKNOWN。实际计划、样件、复测证据的逐项聚合待验。 | 未完成 · WP05-22、WP05-24 |
| `AC-PLM-ITER-01-016` | 新版对旧验证影响（B506 / N508 / N512） | 候选内容改变后逐要求重新判断旧报告可复用、需复测或不适用。 旧PASS不自动成为新版PASS。复用只能引用PLM-VER已批准评估。 | WP05-18 交接记录：已验证输入版本隔离。逐要求复用或重测的专业批准原件待验。 | 未完成 · WP05-24 |
| `AC-PLM-ITER-01-017` | 形成迭代评价（B539 / N541 / N545） | 记录ADOPT/REJECT/CONTINUE/TERMINATE结果、选定方案、满足情况、理由及未决影响。 ADOPT需相容验证结论。REJECT可保留失败结果并进入结论关闭，不伪造通过。 | WP05-18 交接记录：四种评价与相容验证的批准结论待验。 | 未完成 · WP05-21、WP05-24 |
| `AC-PLM-ITER-01-018` | 关闭迭代（B572 / N574 / N578） | 按结果类型执行关闭矩阵，核对问题处置、责任移交、验证和外部执行未决清单。 Closed只表示本轮工程活动结案。不自动量产发布、不关闭ECO、不清除原失败。 | WP05-18 交接记录：已验任务完成仍在设计阶段。问题、移交和外部未决的关闭矩阵待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-019` | 派生后续迭代（B605 / N607 / N611） | 从已评价/关闭迭代建立后继，复制引用时区分来源快照与新工作草稿。 父子关联与新ID一起提交。不复制旧PASS/审批。重复派生请求返回同一后继。 | WP05-18 交接记录：后继 ID、父子原子关系及重复派生的原回执待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-020` | 并行修改与重定基线（B638 / N640 / N644） | 显示源对象变化，保留三方差异。在InDesign明确选择继续原版、受控合并或新迭代。 CAS冲突返回409/412。不以最后保存覆盖并行工作，不自动合并已发布内容。 | WP05-18 交接记录：已核双连接 CAS、原版本及准确差异。三方受控变更和衍生的选择待验。 | 未完成 · WP05-12、建议新补充卡（Main ITER 与工程来源的三方重定基线联验） |
| `AC-PLM-ITER-01-021` | 受控基线冻结交接（B671 / N673 / N677） | 向ENG-REV提交已通过评审的候选对象版本清单及请求键。验证前可先冻结受测技术基线，评价后需要变更则形成新候选/新请求。 收到匹配BaselineId和摘要才记录冻结。冻结与验证先后无循环前置，且均不产生试制或量产授权。 | WP05-18 交接记录：冻结请求、批准的完整技术清单和匹配回执待验。 | 未完成 · WP05-12 |
| `AC-PLM-ITER-01-022` | 发布进度只读关联（B704 / N706 / N710） | 迭代展示PLM-REL按目标工厂的接收/就绪/采用状态和源链接。 不在本册写Published/Ready。一个工厂成功不覆盖另一工厂失败。 | WP05-18 交接记录：逐工厂展示、实际采用及单一工厂失败的隔离待验。 | 未完成 · WP05-34、WP05-36 |
| `AC-PLM-ITER-01-023` | 工程变更上下文（B737 / N739 / N743） | 已受控产品的改型迭代绑定ECR/ECO。可提出影响，但处置由各业务Owner执行。 未授权变更不得将选定方案直接写到现有WO/PO/Demand或库存。 | WP05-18 交接记录：已验无权威 ECO 拒绝。实际 ECR/ECO 范围、工单采购需求及库存零写集待验。 | 未完成 · WP05-25、WP05-26 |
| `AC-PLM-ITER-01-024` | 租户与对象授权（B770 / N772 / N776） | 项目、方案、需求、文件与回执在每次读写重新检查Tenant/Site/对象和动作权限。 跨租户ID不泄漏标题、是否存在和附件地址。服务端阻止隐藏字段越权。 | 本卡重验包和方案的字段授权、原回执、文件内容及跨租户不可枚举；WP05-18 迭代组核对站点/对象列表。后续决定应用、撤回和问题写入有独立动作及最终授权检查，未在本卡发起全站点/动作交叉场景。 | 未完成 · WP05-20 迭代决定应用、问题关闭与撤回竞争，接续决定写入、问题及回执的站点/动作矩阵 |
| `AC-PLM-ITER-01-025` | 并发与业务幂等（B803 / N805 / N809） | RequestKey、PayloadDigest、ConcurrencyToken与业务修订号分开。状态动作带前置版本。 同键同载荷返回原业务回执。同键异载荷拒绝，过期技术日志不允许业务重复创建。 | WP05-18 交接记录：已验准确原键、异载荷、CAS、明确回滚重试。技术日志过期后恢复同一原件待验。 | 未完成 · WP05-21 |
| `AC-PLM-ITER-01-026` | 来源与审计时间线（B836 / N838 / N842） | 保存需求、基线、决策、任务变更、暂停、回调、关闭和更正的操作者及原因。 只追加，不提供清空历史。审计可见范围和业务读取权限一致。 | WP05-18 交接记录：原键与阶段版本均留证。跨暂停、回调、关闭和更正的完整授权时间线待验。 | 未完成 · WP05-20、WP05-21 |
| `AC-PLM-ITER-01-027` | 检索与受控导出（B869 / N871 / N875） | 工作台按权限、项目、阶段、负责人、阻塞、更新时间查找。导出当前授权视图。 过滤前做授权。导出保留ID/修订/导出时点与掩码，不输出文件密链。 | WP05-18 交接记录：已验授权后分页及撤权。负责人、阻塞条件与脱敏导出原件待验。 | 未完成 · 建议新补充卡（Main ITER 检索及受控导出）；临时归属 WP05-21 |
| `AC-PLM-ITER-01-028` | 取消与外部未决（B902 / N904 / N908） | 尚未执行迭代可取消。有关联试制/评审/基线请求时先取消/查询相应Owner状态。 结果不明保持待处置。不能仅设置Cancelled掩盖仍运行的试制或迟到授权。 | WP05-18 交接记录：已验恢复等待 OA 撤回回执。取消时的试制、评审和基线未决全组合待验。 | 未完成 · WP05-12、WP05-20、WP05-23 |
| `AC-PLM-ITER-01-029` | 已关闭内容更正（B935 / N937 / N941） | 结案后发现文字/引用错误，以追加更正记录说明原因、原值、新值及影响。 不改冻结技术内容。技术变化派生新迭代/ECO。更正不会抹除原结论。 | WP05-18 交接记录：关闭后追加更正、技术变更派生与旧结论保留待验。 | 未完成 · WP05-21、WP05-26 |
| `AC-PLM-ITER-01-030` | 输入缺失与历史接续（B968 / N970 / N974） | 旧产品/BOM无工程迭代证据时登记LegacyReference与缺证项，只读回查。 不补造过去的验证、迭代或批准。不将现有工程字段自动作为本册已实现。 | WP05-18 交接记录：已验缺产品旧行保留原件、准确历史来源和未知标记。仅旧 BOM 的证据登记与历史迁入待验。 | 未完成 · 建议新补充卡（Main ITER 与工程 BOM 历史来源接续）；临时归属 WP05-41 |

## R0 验证原件

首轮候选 `ccfab09543a7efcca1026c7a6a449e4e84ed7e96`，源码树 `9c2185c28a4c26108f06957aec562f4f34afe219`，对应下表 .NET、浏览器以及首次前端检查。修正候选 `c5dcd216adfb1b8882f4232d386f368342517cb6`、树 `7cb79ab06bfff01a5dd1453009eb60054b2a85f3`，仅补齐评审面板 Vitest 夹具的类型字段。全部 .NET 源码、产品运行时、原生浏览器脚本、迁移和依赖输入经 Git 逐路径核对相同，复用首轮服务端和原生浏览器原件。受修正影响的前端定向、全量、类型与构建均在修正树复验一次。开发期间仅运行定向组。最终 .NET 采用 SDK 10.0.404、Release、PostgreSQL 18.6 和回环 SIMULATED 夹具。锁定 restore、build、test 复用同一 artifacts 目录。浏览器与前端使用按 Git blob 核对的候选快照，包含根 Directory.Build.props。Node 20.19.0，Vitest 4.1.11。[两树输入核对](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/corrected-product.json>) · [选组与准确筛选器](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/filters.json>) · [工具链](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/toolchain.json>) · [依赖核对](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/web-dependencies.json>)

| .NET 验证组 | 通过 / 失败 / 跳过 | PostgreSQL 端口 | TRX 及 SHA-256 |
|---|---:|---:|---|
| 迭代及本卡组合 | 75 / 0 / 0 | 55446 | [原件](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/final-iter/results.trx>) · `48b88a8c0b3ee2e667889e5661b0eaef9af60bc2684291bd6d9d65d0f097e3d9` |
| 需求、工程、OA/WF 与共享调用方 | 197 / 0 / 0 | 55447 | [原件](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/final-consumers/results.trx>) · `2b5ac8ffd1216cab5822768fc914bef4457b80960c146761a62ddf17757b4728` |
| 当前权限消费 | 9 / 0 / 0 | 55448 | [原件](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/final-permission/results.trx>) · `f138cd6b298e999823747f691516f0300c92345d5d7cbe8693a92e859e45fa39` |
| 原生浏览器、API、PostgreSQL | 1 / 3 / 0 | 55449 | [原件](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/final-browser/results.trx>) · `7a333ae20ac0dd11890aabc350482ae3f3765598fb366c8e6821886052accbb6` |
| 旧版写入与前滚兼容 | 1 / 0 / 0 | 55451 | [原件](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/baseline-migration-final-test/results.trx>) · `ed063f0cf03d8160fedb2f82507bc84e80b2a307cb36410fc6c4bb218c19a228` |
| 旧版持久写入、前滚、新版只读逐字回查 | 1 / 0 / 0 | 55453 | [原件](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/baseline-migration-checked-test/results.trx>) · `15ca697a284f84c7d2145ce33d08a4ab03d9bb7dcabf1445b9a533ab5064a102` |
| 派工基线原生浏览器同例对照 | 0 / 3 / 0 | 55452 | [原件](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/baseline-compare-browser/results.trx>) · `6445795c07d9ff22b89e3c55f4fbb5e9b3592d48462e36c5e461e2c76e968dc0` |

常规四组均在首轮源码树运行。前滚兼容用例以派工基线树 `a813cadd6014b09903cda0f9690eb2d01742036f` 编译旧应用，额外导入本卡迁移和独立测试探针。先在旧 schema 由旧程序送审，前滚后比较原包、OA submission、snapshot、角色授权、原操作恢复和异主体拒绝。新版程序随后以只读事务读取同一条旧记录并校验原字节。首次运行的 TRX 仅留下旧版读取端输出，独立命名目录修正探针装载后，附加 TRX 强制核验新版读取端输出及三份摘要。[两棵树与探针摘要](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/migration-sources.json>) · [独立读取端原件](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/migration-checked-sources.json>) · [夹具原件目录](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/fixture-proofs.json>)

| 前端验证 | 文件数 | 测试通过 / 失败 / 待运行 | 原件及 SHA-256 |
|---|---:|---:|---|
| 受影响组件与原键 | 10 | 142 / 0 / 0 | [JSON](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/final-affected-web/vitest.json>) · `8380def7ff2ab61bd1e9fe7d899476d0cdf22c694744b73420defc21232e662e` |
| 首轮全量 Vitest | 404 | 3657 / 3 / 0 | [JSON](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/final-web/vitest.json>) · `31381826eebdab619d866a45c241e44c98d89c28a113370412570d4df371d495` |
| 派工基线同文件对照 | 3 | 8 / 3 / 0 | [JSON](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/baseline-known-web/vitest.json>) · `ddaf363b622c0dff51aa039f7d79b5991346c0aa762e07f1f276d04818939df6` |
| 修正树受影响组件与原键 | 10 | 142 / 0 / 0 | [JSON](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/final-r2-affected-web/vitest.json>) · `184dcf85bf6c23e1cec161e39db716787592d857f3edb19ba23bd773a3d72dff` |
| 修正树全量 Vitest | 404 | 3657 / 3 / 0 | [JSON](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/final-r2-web/vitest.json>) · `251549633104993eb21dc90ca88daee0334a28e39ce40a5bb5a1f03d737480b7` |

最终候选的迭代、共享调用方和权限三组 281/281 通过。原生浏览器 1/4 通过，需求影响、决定应用重新授权、撤回重新授权三个场景均停在项目列表，未到达其后流程。三个失败在派工基线上各对照一次，失败选择器、页面“当前范围没有项目”和已完成步骤一致，均记 PRE_EXISTING。服务端的决定应用和撤回状态转换另有组合测试原件。

受影响前端 10 个文件、142 项全部通过。全量 404 个文件，3657/3660 项通过。main.spec.ts 两个预载断言、SpaceHomeView.spec.ts 旧词条渲染断言在两树相同，StockQcOwner.spec.ts 在两树均因 vue-i18n mock 缺 createI18n 导出而未收集用例。3 个文件均为 PRE_EXISTING。TC018 通过，指定后端错误码未出现在本次最终失败记录。

Release 编译通过（249 条编译警告、0 错误），修正评审面板测试夹具的完整类型后，vue-tsc --build --force 与 Vite 构建通过。

原卡正反验收表中的测试均按方法在最终原件中核对。WP05-19 具名组合的 9 个测试结果全部通过。 [按树核验索引](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/verification-index.json>) · [逐个失败的同例比对](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/verified-outcomes.json>)

## R0 差异、接续与交接

直接前置为 S01-02、S02-00、WP02-10、WP02-13、WP05-03、WP05-18、WP12-06，含递归及拆分余卡共 47 项 DONE。已核本卡两个业务互斥资源与两个文件锁。[前置与席位登记](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/entry.json>) · [逐文件授权范围](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/scope-review.json>)

R0 交付时，承接 WP05-18 的 129 条原 AC 中，7 条有覆盖原件，122 条留有逐条接续。未完成出口已对照交付前远端台账，逐项列在上表。PLM-ITER-01 保持开放。[129 条出口与接续卡状态](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/handoff-index.json>)

修正候选相对共同基线涉及 36 个文件，新增 1,185 行、删除 145 行。含一项前滚迁移。全差异的规格、权限、敏感信息、共享调用方与文件范围已集中审查。[修正候选逐文件 diff --stat](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/corrected-stat.txt>) · [首次集中审查](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/candidate-review.json>) · [修正及两树输入核对](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/corrected-product.json>) · [修正后工作流复核](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/workflows-r2.json>)

交付前远端 main 为 `365c214ef3c6c9f3c89b343f1496e0f45ed1f03a`，共同祖先为派工基线。远端先行合并 WP05-06，本卡与其变更文件交集为零，静态合并无冲突。共享整笔重试 helper 的新可选参数仍默认为两次。运行证据对应派工基线上的本卡产品树。[远端复核](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/handoff-remote.json>) · [最新主线依赖核对](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/remote-adoption-review.json>)

本地仅在 DEV-1 的 `codex/wp05-19` 提交。席位保持 active，留给总控独立复核。没有推送、PR、finish、Actions、部署或真实库迁移。结束已回收 C 盘本轮快照、编译产物及隔离库，55440–55464 无监听，本轮运行进程为零。[回收核验](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/cleanup.json>)

R0 自派工启动 11:24:56 UTC 至完成隔离库和构建目录回收共 3 小时 48 分钟（13722 秒），含运行等待。产品候选提交时 `git status --porcelain` 为空。最终另作一笔仅含本报告的本地证据提交。其 SHA、树、完整 `git diff --stat origin/main...HEAD`、交付时刻、累计用时、席位及提交后 porcelain 见[最终执行回执](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/RECEIPT.md>)。

WP05-19 READY-FOR-REVIEW

## R2 返工交付

受验提交为 `0cd21ad25b187afe9eaf234ee4a3939666efb491`，树为 `5d9e6d756369ddcf68cebe3382cb3b821053f2e9`。从 `main@365c214e` 最后一项 Core 迁移构建隔离旧库，并前滚至 `20261129114500_IterationReviewNativeIdentities`。前滚为原评审包的整表读者授予登记原件 SELECT，涵盖直接授权和组继承。普通业务登录实际读取、送审、回查冻结原件及同键恢复。断言旧 ACL 一致、列级读者无新表授权、新表读权无写入及转授权，撤出原读者组后失去新表读权。[R2 执行回执](<D:/CP6-test-artifacts/WP05-19/exec-20261129T175142Z-r2/RECEIPT.md>)

.NET SDK 10.0.404 Release、隔离 PostgreSQL 18.6 与 SIMULATED 业务数据下，R2 仅运行本卡定向，13/13 通过，零失败、零跳过。TRX SHA-256 为 `6ce9fe352dacde62688b8aabc6d1d6133587fbcb3b2c9fe4c1f7c465360fa4ca`。[R2 TRX](<D:/CP6-test-artifacts/WP05-19/exec-20261129T175142Z-r2/r2-direct/results.trx>)

台账采用 R0 修正候选 `c5dcd216` 的一次最终全量证据，R1 和 R2 仅定向复验。R0 服务端三组 281/281，PG18 前滚通过，Vue 定向 142/142，vue-tsc 与 Vite 通过。Vitest 全量 3657/3660，另外 1 个套件收集失败。三条断言失败和收集失败均与基线一致。真实浏览器 1/4，其余三项停在项目列表且与基线一致，记 PRE_EXISTING。R1 两树按不同用例合成 .NET 83/83，页面 92/92，vue-tsc 与 Vite 通过。[R0 回执](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/RECEIPT.md>) · [R1 回执](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/RECEIPT.md>)

## 总控独立复核

| 轮次 | 结论 | 核对范围与原件 |
| --- | --- | --- |
| R1 | FAIL | `b0276cab` 的三项阻塞为业务角色在登记表锁遇到 42501、页面混淆当前与冻结问题版本、五项原验收接续缺少明确归属。[R1 复核](<D:/CP6-test-artifacts/WP05-19/coord-verify-20261129T151911Z/COORD-VERIFY.md>) |
| R2 | FAIL | `a4140306` 已修复登记表锁、冻结问题和接续。独立旧库前滚发现已有业务读者缺新表 SELECT，测试预设默认授权掩盖了缺口。定向 12/12，派发 7/7，页面 20/20，自构 2/2，旧包前滚兼容 1/1。[R2 复核](<D:/CP6-test-artifacts/WP05-19/coord-verify-r2-20261129T172349Z/COORD-VERIFY.md>) |
| R3 | PASS | 总控直接审阅 `a4140306..0cd21ad2` 的迁移与测试两文件，核对存量读者逐对象授权、旧 ACL、列级授权边界及撤出原读者组后的读权回收，采用执行侧 R2 定向 13/13 原件。[R3 复核](<D:/CP6-test-artifacts/WP05-19/coord-verify-r3-commander-20261129/COORD-VERIFY.md>) |

## 有效时间与预算

| 执行轮次 | 有效秒数 | 依据 |
| --- | ---: | --- |
| R0 | 13,779 | [R0 最终执行回执](<D:/CP6-test-artifacts/WP05-19/exec-20261129T112827Z/RECEIPT.md>) |
| R1 返工 | 5,261 | [R1 执行回执](<D:/CP6-test-artifacts/WP05-19/exec-20261129T155333Z-r1/RECEIPT.md>) |
| R2 返工 | 1,378 | [R2 执行回执](<D:/CP6-test-artifacts/WP05-19/exec-20261129T175142Z-r2/RECEIPT.md>) |

执行侧累计 **20,418 秒（5 小时 40 分 18 秒）**，含各轮运行等待及回收。R0 使用最终执行回执的计时截点。L 预算 28,800 秒，余 8,382 秒，新增拆卡 0。单卡计划候选累计 530,971.051 秒，跨过 144 小时检查点。计划登记关闭卡 88 张、目标 11 项，累计拆卡 14 次。原号 DONE 110/375，含余卡的完整 DONE 107/375。

## 卡级台账生效

七个直接前置及其递归前置、拆分余卡共 47 项均为 DONE。台账登记时核实的 `origin/main@365c214ef3c6c9f3c89b343f1496e0f45ed1f03a` 已由 `7bb3815d172a24fdba2d4c5a2721091f9c40d553` 纳入候选。WP05-19 卡级 DONE 在 PR #1352 合入受保护 `main` 并核对远端包含产品候选和本次台账提交后生效。实际合并 SHA 以 PR 回执为准。

PLM-ITER-01 继续开放。99 条目录原场景和 30 条批准工作簿原 AC 共 10 条有覆盖原件，119 条仍为 NOT_RUN。两条持久 OA 必需修订的完整场景仍由 WP05-20 接续。真实浏览器缺证中的需求后继采用由 WP05-15 联验，送审后当前与旧包回读、决定应用与撤回重新授权由 WP05-20 联验。建议补充的原场景按逐条出口暂挂现有未完成卡，补充卡立卡后改挂。

台账提交保存在本地 `codex/wp05-19`，PR #1352 保持 Draft，DEV-1 保持 active，由总控接续。
