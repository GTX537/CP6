# WP05-32 REL 用途政策与准确使用授权

Main DEV-1，基线 `36c8987f33167ac22cbca541b60f6ccca0313d59`，互斥资源 `Main:engineering-release`。开工核对 8 个直接前置和含拆分余卡的 62 个递归前置均为 DONE。开工时 DEV-2 的 WP11-03 占用财务资源。

## 实现前固定的不变量

| 编号 | 业务决定与组合验证 |
|---|---|
| 1 | 明确选择 ENGINEERING、TRIAL、PILOT、PRODUCTION 及版本化政策。每个用途逐条件核来源，空政策不能启用。首次工程、试制仅在其全部适用前置成立时签发，后验条件未接入时保持 RequiredFenced。 |
| 2 | ENG 冻结、ITER ADOPT、VER 申请和 ENG 的 release_intents 均不能签发许可。REL 按准确原委托、基线版本和摘要、Site 版本、用途、计量 profile、上限及有效窗口固定申请。独立有权主体签署，回执固定逐条件依据。 |
| 3 | 新用在一个许可版本内完整匹配；跨许可拼接、越量、单位或窗口不符均拒绝。新用检查与预约、消耗、建立工单独立。 |
| 4 | 拒绝、暂停、撤销、到期和当前新用门分别表达。控制追加版本并要求期望版本，历史按指定版本截断，原签发、原拒绝和原键结果保持。 |
| 5 | 每个出口按当前环境、租户、主体、动作、对象和字段授权。页面按每组数据的全部读权披露，权限版本变化即失效。写前验证可写性，原键恢复独立于前置列表，确定拒绝只清同键。 |
| 6 | 事务内固定来源、专业判断、决定、审计和回执。只在本卡资源串行本卡决定，复用既有来源围栏，普通来源写者保持原协议。40001 重试整笔，耗尽返回 503 TECHNICAL_RETRY。 |
| 7 | 迁移收回 PUBLIC 并逐对象继承最小授权。使用仅对来源有最小读取权限的登录验证前滚。若采用特权函数，固定全限定对象名及 pg_catalog, pg_temp 搜索路径。 |
| 8 | Purpose × 缺证 × 准确范围 × 暂停／撤销／到期 × 序列化冲突覆盖签发、新用及历史。恢复只查询原键。不同委托各有独立结果，旧基线禁止自动选择 latest。 |

## 最终候选与验收结果

原卡要求建立四用途政策、准确申请和 UseAuthorization Owner；合格的首次工程／试制可签发，依赖后验的用途保持 RequiredFenced。开工前按原台账复核直接前置与拆分余卡；先将八条不变量写入本报告，再开始产品代码。[前置逐项记录](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/prerequisites.json>)、[不变量与首次产品写入顺序](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/invariants-order.json>)、[开工时接续卡台账](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/remaining-task-states.json>)、[交付时远端台账与范围](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/delivery-scope.json>)。[派工卡](<D:/CP6-test-artifacts/WP05-32/WP05-32-CARD-20261201.md>)。

最终提交候选 `58aa6a2ffabacf8e595a46ba8449fa622d68341a`，源码树 `4c00930b0ba8e4203777e327f4eb621296f2d1d9`。含 1 项 PostgreSQL 前向迁移 `20261201060000_ReleaseUseAuthorization`。派工基线 `36c8987f33167ac22cbca541b60f6ccca0313d59`，树 `2392c59584f698f51bec35ec30cb2633ebb416e0`。候选和主线快照各自按 Git blob 校验，保留根 Directory.Build.props。[源码快照](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/candidate-source.json>)、[对照快照](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/baseline-source.json>)。

最终候选只跑一轮完整验证。15 个 .NET 分组覆盖 539 个去重方法，执行 591 项，通过 580、失败 11、未执行 0。本卡 7/7、WP05-12 冻结组 37/37，原时限的工程冻结和工程产品 HTTP 单项均通过。受影响前端 60/60 通过。全量 Vitest 共 3788 项断言，通过 3785，失败 3，另有 1 个文件收集失败。强制 vue-tsc 和 Vite 生产构建均通过。11 个后端失败、3 个前端断言失败和 1 个文件收集失败均在指定主线逐项重现，候选独有失败为 0。[测试工具链](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/toolchain.json>)、[选择器与实际覆盖](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/comparison-selection.json>)。

正例签发 ENGINEERING 和 TRIAL；PRODUCTION 在缺少后验时留下 RequiredFenced 和独立拒绝原件。数据库原件含 12 个业务事件版本。SHA-256 `96a40c4b63b11b20c83f4f1b0cd961f2a4808f730e3c7e56cb561aaa2730ab1a`。[准确申请、现场计量、签署和控制原件](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-release/originals/rel-use-chain.json>)。

冻结绑定、清单、输出关系、评审快照、原冻结回执及单工序链另有独立原件。[冻结原件索引](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-freeze/originals-index.json>)。

## 卡级登记

WP05-32 在 Main 线 DEV-1 由 CP6-EXEC 登记卡级 DONE。已登记的交付候选为 `3834216bd50d73626d00d9f85951e4950c427e76`，产品提交以本报告所列 `58aa6a2ff` 为准。fetch 后核实 `origin/main` 为 `708e01a6e3cec069b1d670bcbb3b522b20c51fc3`，在 `codex/wp05-32` 无冲突合入该基线，合并提交为 `45048763b8e33b8265ab0a3f7134a933bc9df98f`，与总控独立复核的合体树一致。卡级登记在 PR #1360 合入受保护主线并核实远端同时包含产品候选及本次台账提交后生效。实际远端合并 SHA 和采用核对以总控回执为准。[PR #1360](https://github.com/GTX537/CP6/pull/1360)

PLM-REL-01 保持 `PLANNED`。已定位的 122 条原场景和 6 条必需修订均为 `NOT_RUN`，继续追踪真实预约、计量与结清、建单回绑、技术发布及逐目标采用、正式用途后验和现场实例资格。ENG-PROD-01、ENG-REV-01、ENG-BOM-01、ENG-ROU-01、PLM-ITER-01、PLM-DOC-01、ENG-TOOL-01 中原挂本卡的缺口按原验收出口转交，保留原编号及验收状态。真实环境迁移及部署待单独验收。[原断言逐项处置](#原断言逐项处置)

## 总控独立复核

`coord-verify-20261201T113407Z` 首轮结论为 PASS，并逐项确认 11 个后端失败、3 个前端断言失败及 1 个收集失败与开工主线同例同错。复核合体树为 `e203d03f6e65eddc644159cac86b5cd9f4c64952`，在隔离 PostgreSQL 18.6 使用模拟业务数据，验证迁移按新库 `0600 → 0700` 和先有 0700 的库 `0700 → 0600` 两种顺序执行。REL 最小来源读权角色通过申请、核验、签署、新用及原键恢复。MES 最小业务登录通过意图登记和关闭，持久工单数为零。迁移前的冻结原件和原意图字节保留，业务调用无 `42501`。[复核回执](<D:/CP6-test-artifacts/WP05-32/coord-verify-20261201T113407Z/COORD-VERIFY.md>) · [迁移观测](<D:/CP6-test-artifacts/WP05-32/coord-verify-20261201T113407Z/reverse-observations.json>)

两个自构场景通过。父页面在查询权撤销后卸载 REL 子页面，迟到会话未发起原键查询。HTTP 在撤销并恢复 Meter 字段读权时，按同一原键得到 `200 → 403 FIELD_READ_FORBIDDEN → 200`，拒绝响应无受控数据披露。HTTP 首次正对照因探针宿主未带入冻结文件返回 `503 OUTPUT_RELATIONS_ORIGINAL_UNAVAILABLE`。补齐原文件后仅复跑该探针，产品程序集哈希一致。[首次 TRX](<D:/CP6-test-artifacts/WP05-32/coord-verify-20261201T113407Z/combined-upgrade/results.trx>) · [程序集及探针摘要](<D:/CP6-test-artifacts/WP05-32/coord-verify-20261201T113407Z/probe-source.json>)

| 独立复核原件 | 结果 | SHA-256 |
|---|---:|---|
| 复核回执 | PASS | `793f747477fffe8f9dd1651304033fb1b9f4bffb9654e375b14bb4fee6f7b992` |
| 候选 REL TRX | 7/7 | `a27becfa0d837750bae6b4be7595902b7f13fb0b4f0c4a258379cbf54a869d73` |
| 合体 REL TRX | 7/7 | `b1a0fdd930a9b2c51f11ba218c97ba8a199c3fc77e2f9b3fcb289098cde84e87` |
| 合体 WP08-17 TRX | 3/3 | `e5b603a157a29e9e32989be1aea9b7fc89ba2ccd38c7561be045e4494e4dcf2b` |
| 合体逆序迁移及自构 HTTP TRX | 1/1 | `550de3fa4d40633c339ba0cd3d17093a4248f290223380d59fcda8a9d77cb36e` |
| 合体受影响前端 Vitest | 60/60 | `52e0faf838a3e85d1bd05a8baee6e6de2a1e8f1c80cae8ee11184601f2d61784` |
| 父页面撤权自构 Vitest | 1/1 | `56026476567a6c4325a559bd1bd2dc9383d54738860b34e2b1bec76d49eaa106` |
| 自构 HTTP 首次正对照 TRX | 0/1 | `fd9ae4fa09b2cf3ea7e04c201c58d35e1d6389900e89ec31463070bc1dc5e0c7` |

[复核原件索引](<D:/CP6-test-artifacts/WP05-32/coord-verify-20261201T113407Z/result-index.json>) · [原 AC 与接续逐项核对](<D:/CP6-test-artifacts/WP05-32/coord-verify-20261201T113407Z/scope-ac.json>)

## 有效时间与预算

执行侧唯一一轮按 `handoff.json` 的 `elapsedSeconds` 登记 **20,637 秒**（5 小时 43 分 57 秒）。L 预算 28,800 秒，结余 8,163 秒，新增拆分 0。计划累计 693,578.051 秒，登记关闭卡 96 张。计时原件 SHA-256 为 `cc02daa0172040045cacec549d3c1230308036447c1c24e25a6fedc2abb1690f`。[计时原件](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/handoff.json>)

## 原验收出口

WP05-32 交付合格首次工程／试制的准确许可。WP05-42 接续正式用途后验，WP05-33 接续按原执行意图预约和控制额度，WP05-34 接续发布版、WP05-35 接续真实消费和安全结清、WP05-36 接续逐目标实际采用，WP08-03 接续真实工单，WP10-36 接续工具现场资格。各原场景已逐项列明实测依据和剩余出口。

交付前核实 WP08-17 已随 #1359 合入 main，提供 MES 原执行意图及其事务参加者。原执行意图用于后续联验的既有输入。尚缺的 REL 真实预约由 WP05-33 承接，实际计量与结清由 WP05-35 承接，真实建单与回绑由 WP08-03 承接，联合生产准入由 WP08-18 承接。逐项出口已按交付时的远端台账更新。[远端交付核对](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/delivery-scope.json>)。

## 实现与对外出口

ENG 的 `release_intents` 提供环境、租户、原请求人、冻结版本、用途、全部目标与摘要。REL 在本地事务中核对该行和 ENG 原命令，再由工程基线 Owner 核对原技术检查、已应用评审、冻结配置和输出关系。申请固定一个目标 Site、受控制造活动、目标、去向、停止条件、有效窗口和每个计量界限的工序发生 ID。专业签认人按当前用途逐项判定设计确认、生产准备、验证计划、质量、客户、偏离和现场工具是否适用，并记录依据。自制须有工艺；每项计量边界须能在冻结原工序中定位。签发时重新核对现场计量签认、用途签认与当前技术资格。签发人、申请人及政策签认人的独立性按原主体检查。

每个入口均经登录、当前环境／租户、`plm-release-use:query` 和 Scope、Meter、Decision 三字段读权。对象范围支持本人及全部。对工程原件复用 WP05-12 的对象、项目成员、动作、字段和来源围栏。下表路径相对于 `/api/release-use/owner-v1`，HTTP 响应禁止缓存。POST 使用已有 Cookie 会话及 CSRF 保护。

| 入口 | 当前授权、原命令及决定点 |
|---|---|
| GET `scope` | 返回当前主体／环境／租户、证据模式、字段可写性、四用途基础条件。 |
| GET `{dispatchId}?version=` | 委托需能按准确原件定位。无版本时返回该委托的当前事件或待申请；指定版本只披露该事件及当时已有的许可原件。 |
| GET `authorizations/{authorizationId}?version=` | 按许可身份与指定版本读取持久签署或控制原件；核对申请对象和原始工程来源权限。响应给出该版原字节的 SHA-256 引用。 |
| POST `commands` APPLY | 需要 apply、三字段写权和准确 ENG 委托。原键和期望版本 0 建立唯一申请。 |
| POST `commands` POLICY | 需要 policy 与 meter 及字段写权。原申请人和 ENG 请求人不得评审；不可遗漏分类判断及计量观测原件。专业后验必需时持久记录 RequiredFenced。 |
| POST `commands` SIGN／REJECT | 需要 decide 和字段写权。签发另核当前政策及计量负责人的资格、技术来源、工序和 Site；独立签发后取得稳定许可 ID。拒绝留存自己的原因和原回执。 |
| POST `commands` SUSPEND／REVOKE／EXPIRE | 需要 control 和字段写权，按期望版本串行追加控制事件。达到截止时刻后可登记到期；时间窗口在新用检查中即时生效。 |
| POST `{dispatchId}/check` | 当前查询权和完整来源权；同时匹配许可 ID、当前版本、整个范围和每项拟用量。有效窗口半开，原技术／Site／签认资格在同一决定事务内核查。本出口只给当次新用判断。 |
| GET `operations/{operationId}` | 在当前租户的 REL 日志中区分 UNKNOWN、CLOSED 与 COMMITTED。已有原键限原操作者，按当前读权披露准确版本。 |
| POST `operations/{operationId}/close` | 原结果已知时按准确委托与原动作返回原结果。关闭未知键需原动作写权、对象权及准确委托；与迟到写入竞争同一原键。POLICY 关闭还需 meter。 |
| 工程基线页中的「REL 用途许可」 | 用户先选择原基线并查询其委托，再选准确委托。支持首次申请、逐项评审、签署或拒绝、控制、带拟用量的新用检查、当前／指定版和原键恢复。页面按每份来源的全部读权显示；身份或权限版本变化即清除在途和已显示数据。 |

原命令字节、审计、结果和版本在同一事务提交。同键同体读原结果，异体 409，期望版本落后 412。数据库按当前租户下的操作键、委托键串行本卡写入；业务原件表只追加。WP05-12 的已有原件来源围栏沿用原协议。业务读取方始终区分用途许可、技术发布、实际消费和目标采用。技术发布的唯一 ReleaseId 槽位由 WP05-34 的真实发布版占用。

共享文件仅有三处接入。`OperationsOwnerV1` 按新资源键选择 REL 的三字段，已有资源继续使用原映射；`Program.cs` 登记权限与 Owner；已有工程基线页面传递选定委托和冻结工序。计量 profile 的标识沿用 REL-UNIT-START-v1、REL-QUANTITY-ENTRY-v1、REL-OPERATION-OCCURRENCE-v1。每个限制保留物件范围、工艺边界、发生 ID、原单位与十进制上限。现场负责人对每条限制分别签认观测办法和带版记录，签发依据固定整组记录的摘要。当前门逐限制判定。

## WP05-12 交来的原场景

| 原编号 | 本卡所承接的观察及整条接续 |
|---|---|
| AC-ENG-REV-01-019 | 按具体基线 ID／版本／摘要及委托恢复 REL 原件。完整两份已冻结 A／B 的端到端技术解析仍未完成。建议新补充卡「Main 工程历史基线双版本与 REL 联验」，技术发布消费暂挂 WP05-34。 |
| TC-ENG-REV-01-037 | 按具体基线 ID／版本／摘要及委托恢复 REL 原件。完整两份已冻结 A／B 的端到端技术解析仍未完成。建议新补充卡「Main 工程历史基线双版本与 REL 联验」，技术发布消费暂挂 WP05-34。 |
| TC-ENG-REV-01-038 | 缺少准确引用会被服务拒绝，页面要求显式选择。原场景中的外部 latest 技术解析请求仍未完成。建议与上述 Main 双版本联验同卡。 |
| AC-ENG-REV-01-021 | 同一冻结的 TRIAL 与 PRODUCTION 分别保留申请、评审和独立办理结果。两次技术发布的实际 ReleaseId 及真实目标回执未完成。接续 WP05-34、WP05-36；正式用途后验接续 WP05-42。 |
| TC-ENG-REV-01-041 | 同一冻结的 TRIAL 与 PRODUCTION 分别保留申请、评审和独立办理结果。两次技术发布的实际 ReleaseId 及真实目标回执未完成。接续 WP05-34、WP05-36；正式用途后验接续 WP05-42。 |
| AC-ENG-REV-01-022 | 许可返回原 Site、冻结版本、单位、上限、工序、窗口、逐条件依据和许可版本引用。执行方携这些引用请求实际预约／原执行意图尚未完成。接续 WP05-33。 |
| TC-ENG-REV-01-043 | 许可返回原 Site、冻结版本、单位、上限、工序、窗口、逐条件依据和许可版本引用。执行方携这些引用请求实际预约／原执行意图尚未完成。接续 WP05-33。 |
| TC-ENG-REV-01-044 | REL 新用门检查两个不同许可间的 Site／基线拼接及用途不符。执行 Owner 的实际拒绝和原执行回执未完成。接续 WP05-33、WP08-03。 |
| AC-ENG-REV-01-031 | 工程页面展示冻结状态、待发布回执及独立 REL 许可；REL 的原结果和当前新用单独读取。原工作台与 P05 两处同时观察各段状态的完整场景未完成。建议新补充卡「Main 工程工作台与 P05 状态联验」，目标状态接续 WP05-36。 |
| TC-ENG-REV-01-061 | 工程页面展示冻结状态、待发布回执及独立 REL 许可；REL 的原结果和当前新用单独读取。原工作台与 P05 两处同时观察各段状态的完整场景未完成。建议新补充卡「Main 工程工作台与 P05 状态联验」，目标状态接续 WP05-36。 |
| TC-ENG-REV-01-062 | 工程页面展示冻结状态、待发布回执及独立 REL 许可；REL 的原结果和当前新用单独读取。原工作台与 P05 两处同时观察各段状态的完整场景未完成。建议新补充卡「Main 工程工作台与 P05 状态联验」，目标状态接续 WP05-36。 |
| AC-PLM-FB01-001、014、025、026、027 | 逐项接续见下列原断言表。当前首次受控制造仅使用有工艺与输出绑定的自制原件；采购成品的技术冻结不构成自制依据。 |
| AC-E02 | 超过 ITER/OA 262144 字节的双工序、带工具全候选仍未完成。建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；实物资格接续 WP10-36，正式条件接续 WP05-42。 |
| PG04-A191 | 超过 ITER/OA 262144 字节的双工序、带工具全候选仍未完成。建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；实物资格接续 WP10-36，正式条件接续 WP05-42。 |
| WP05-06 工具参加 | 超过 ITER/OA 262144 字节的双工序、带工具全候选仍未完成。建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；实物资格接续 WP10-36，正式条件接续 WP05-42。 |
| WP05-10 制造与输出 | 超过 ITER/OA 262144 字节的双工序、带工具全候选仍未完成。建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；实物资格接续 WP10-36，正式条件接续 WP05-42。 |
| PE-ENG-TOOL-OWNER-PARTICIPANT-POS／NEG | 超过 ITER/OA 262144 字节的双工序、带工具全候选仍未完成。建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；实物资格接续 WP10-36，正式条件接续 WP05-42。 |
| PE-ENG-MULTI-OUTPUT-MANIFEST-POS／NEG、PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-POS／NEG | 单工序原件带准确输出绑定；双工序大候选、真实 CP22 role15 和正式采用分别未完成。见修订逐项行。 |

## 本卡正反验收与不变量实测

下表中的四个方法均在 `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests`。四个用途各执行一次政策组合，其他三个方法分别验证双许可、真实 HTTP 和 PostgreSQL 前滚。输入为明确标记的 SIMULATED 数据。

| 验收／不变量 | 方法与实际观察 |
|---|---|
| 按本用途前置办理（1、2、8） | `ReleaseUse_policy_matrix_requires_every_selected_condition_without_inheriting_other_purposes` 对四种用途逐一去掉一条必要条件，再检查空集合、缺失／未判定的专业适用性、缺失／重复／串用的现场计量原件及独立签发。ENGINEERING 和 TRIAL 可在无后验需求时签发。PILOT、PRODUCTION 与显式要求专业后验的申请保留 RequiredFenced。 |
| 真实首次试制／工程及逐条件签署（1、2、6、7） | `ReleaseUse_forward_minimal_login_independent_trial_signature_original_retry_and_current_gate` 从指定主线迁移起点形成单工序自制基线和三个真实 ENG 委托。迁移前后比较冻结原字节。业务登录由申请、政策与计量签认、独立签发三个主体办理。TRIAL 同时固定件数和净进入 kg 两个限制，签发保留原 Site、基线、窗口、冻结配置、输出关系和整组现场原件的摘要。ENGINEERING 单独签发，PRODUCTION 的后验缺项留痕后可独立拒绝。 |
| 原输入、拼接、超量与当前新用（2、3、8） | `ReleaseUse_two_permits_cannot_supply_each_others_site_baseline_or_version` 按两个许可双向互换现场、基线、许可身份和版本。政策矩阵覆盖三种 profile、单位、越界数量、多个同时生效的限制和半开窗口。前滚用例实际校验签发后的完整范围、去掉第二限制和混入另一委托。 |
| 独立事件和原键（4、6） | 前滚用例复验签发、暂停、撤销、到期、拒绝、未知及关闭原键，按许可 ID 和指定历史版本恢复原签发。两次注入真实 PostgreSQL 40001 后返回 503 TECHNICAL_RETRY，原键仍可查；一次冲突后同键整笔成功。检查不同主体／租户的原键与许可读权、Site 撤权及 REL 字段撤权。 |
| 无自动制造许可（2、3） | 前滚用例查询 REL 原命令，在技术冻结、已应用 ITER 评审及 ENG 委托均完成时仍为零。后验申请不会隐式签署；工程发布回执只保留真正的后续技术发布关联。政策矩阵拒绝 FREEZE、ITER_ADOPT、VER_REQUEST、分析和发运冒用制造活动。VER 实际建计划后查询 H42 的原场景按下方接续。 |
| HTTP 和页面（5） | `ReleaseUse_actual_HTTP_requires_current_query_exact_inputs_CSRF_and_no_cache` 使用真实 Program、Cookie 登录、CSRF 及三字段目录，验证安全响应、严格 JSON、未知与关闭原键、撤权后禁止披露。页面六例涵盖加载前置失败仍退避恢复、写前重查字段和版本、逐专业及逐计量签认、逐项拟用量、来源权限变更和原键竞争。 |

来源最小权限按隔离登录实际读过的关系、调用函数及其 SQL 依赖登记。41 个只读就绪函数在同一受限角色下分别返回 true。额外的 `cp6_approval_runtime_v2` 模式访问权供既有 `cp6_approval_start_v2.ready()` 解析目录对象，仅授 USAGE。迁移对本卡版本表逐对象继承 SELECT／INSERT，对写角色授触发函数 EXECUTE，PUBLIC 权限另行收回。运行时沿用现有两个 IAM 围栏列；来源表没有业务写权。隔离库测试还核实来源表无 MAINTAIN、财务表无额外读取、REL 请求没有发出来源级 LOCK TABLE。技术依据和权限证据见 [隔离登录的来源对象](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/source-access.json>)、[目录依赖](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/catalog-lookup-schemas.json>) 和 [受限角色就绪函数实测](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/dev-ready-audit.json>)。

## 全量失败逐项主线对照

每个失败方法在派工基线按相同 Release 配置和 PostgreSQL 18.6 单独选中一次。前端对三个失败文件安排一次基线 Vitest，逐断言和收集错误分别比对。[原始成对消息](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/comparison-details.json>)、[后端错误与调用位置](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/comparison-frames.json>)。

| 组别 | 失败方法或前端断言 | 主线对照与处置 |
|---|---|---|
| wo | `Operations_actual_Program_login_csrf_current_owner_and_transport_contracts` | PRE_EXISTING。两侧在 OperationsOwnerHttpPostgreSqlTests.cs 第 67 行均收到 HTTP 409 LOCATION_CONTROL_UNAVAILABLE，调用位置一致。 |
| wf-oa | `ReturnedWithdrawal_Iteration_real_sendback_delivers_original_and_recovers_lost_response` | PRE_EXISTING。两侧均在相同的迭代候选评审检查返回 ITERATION_REVIEW_CANDIDATE_NOT_READY，后续 Owner 调用相同。 Release 栈行号（候选/主线）为 ApprovalBusinessEvidenceV2.cs 47/53，对应文件 Git blob 相同。 |
| browser | `NativeBrowser_actual_iteration_application_reauthorization_has_continuous_PostgreSQL_receipts` | PRE_EXISTING。两侧均在相同的迭代候选评审检查返回 ITERATION_REVIEW_CANDIDATE_NOT_READY，后续 Owner 调用相同。 |
| iter | `IterationBusinessDelegation_new_actor_requires_explicit_application_authorization_and_keeps_receipt_chain` | PRE_EXISTING。两侧均在相同的迭代候选评审检查返回 ITERATION_REVIEW_CANDIDATE_NOT_READY，后续 Owner 调用相同。 Release 栈行号（候选/主线）为 ApprovalBusinessEvidenceV2.cs 49/53，对应文件 Git blob 相同。 |
| iter | `IterationApplicationAuthority_self_to_delegated_requires_explicit_reauthorization` | PRE_EXISTING。两侧均在相同的迭代候选评审检查返回 ITERATION_REVIEW_CANDIDATE_NOT_READY，后续 Owner 调用相同。 Release 栈行号（候选/主线）为 ApprovalBusinessEvidenceV2.cs 49/53，对应文件 Git blob 相同。 |
| iter | `IterationApplicationAuthority_revised_grant_requires_explicit_reauthorization` | PRE_EXISTING。两侧均在相同的迭代候选评审检查返回 ITERATION_REVIEW_CANDIDATE_NOT_READY，后续 Owner 调用相同。 Release 栈行号（候选/主线）为 ApprovalBusinessEvidenceV2.cs 49/53，对应文件 Git blob 相同。 |
| iter | `Wp0520_fb01_011_submitter_manager_cannot_approve_while_an_independent_cosigner_has_a_pending_task` | PRE_EXISTING。两侧均在相同的迭代候选评审检查返回 ITERATION_REVIEW_CANDIDATE_NOT_READY，后续 Owner 调用相同。 Release 栈行号（候选/主线）为 ApprovalBusinessEvidenceV2.cs 49/53，对应文件 Git blob 相同。 |
| iter | `IterationApplicationAuthority_delegated_to_self_requires_explicit_reauthorization` | PRE_EXISTING。两侧均在相同的迭代候选评审检查返回 ITERATION_REVIEW_CANDIDATE_NOT_READY，后续 Owner 调用相同。 Release 栈行号（候选/主线）为 ApprovalBusinessEvidenceV2.cs 49/53，对应文件 Git blob 相同。 |
| iter | `IterationApplicationAuthority_replaced_grant_requires_explicit_reauthorization` | PRE_EXISTING。两侧均在相同的迭代候选评审检查返回 ITERATION_REVIEW_CANDIDATE_NOT_READY，后续 Owner 调用相同。 Release 栈行号（候选/主线）为 ApprovalBusinessEvidenceV2.cs 49/53，对应文件 Git blob 相同。 |
| callers | `NativeApp_return_to_starter_preserves_frozen_subject_and_original_owner_can_withdraw` | PRE_EXISTING。两侧均在相同的迭代候选评审检查返回 ITERATION_REVIEW_CANDIDATE_NOT_READY，后续 Owner 调用相同。 Release 栈行号（候选/主线）为 IterationCandidateService.Reviews.cs 26/27、ApprovalBusinessEvidenceV2.cs 47/53，对应文件 Git blob 相同。 |
| sources | `EngineeringRebase_TC018_two_engineers_recover_an_occurrence_conflict_and_adopt_the_newer_frozen_baseline` | PRE_EXISTING。两侧均在 EngineeringRebaseFrozenPostgreSqlTests.cs 第 35 行触发原 HttpClient 15 秒时限，异常链及调用位置一致。 |
| web | `src/main.spec.ts / permission preload at application startup does not issue protected requests from login with a stale authenticated marker` | PRE_EXISTING。两侧均在 main.spec.ts 第 25 行期望至少一次调用，实际未调用。 |
| web | `src/main.spec.ts / permission preload at application startup retains preload on an authenticated workspace` | PRE_EXISTING。两侧均在 main.spec.ts 第 33 行期望调用一次，实际为零。 |
| web | `src/views/wms/StockQcOwner.spec.ts / 测试文件收集` | PRE_EXISTING。两侧在收集同一文件时均报告 vue-i18n 模拟缺少 createI18n 导出，未进入断言。 |
| web | `src/views/space/__tests__/SpaceHomeView.spec.ts / Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存` | PRE_EXISTING。两侧均在 SpaceHomeView.spec.ts 第 262 行收到 space.home.siteCount，期望值为「旧サイト数」。 |

菜单主键 23505 与缺 AuditAtUtc 列 42703 均未出现在本轮候选失败中。

## 分组计数和校验和

每份 TRX 或 Vitest JSON 均按文件字节校验。源码树栏对应上方完整树号。构建行登记退出码和执行日志的 SHA-256。完整命令、环境、逐例结果和错误原件见 [逐例索引](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/verified-results-index.json>)。

| 组别 | 源码树 | 通过／失败／未执行 | 端口 | 原件 SHA-256 |
|---|---|---|---|---|
| [base-browser](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-browser/results.trx>) | `2392c59584f6` | 0/1/0 | 55442 | `5526aaf8eead0731d8a723d5a5905bcc8edd4a7398081addd78642f2c502069d` |
| [base-build](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-build/output.log>) | `2392c59584f6` | 退出码 0 | — | `7097db611c3af1f4e3259a0aad4a9aac0c17640c9c6ca2b39415e643956736e7` |
| [base-callers](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-callers/results.trx>) | `2392c59584f6` | 0/1/0 | 55444 | `d1b9e86f1f6254f8482333cbada8a94b27406bb93efd0b3cf356d891a788b1b2` |
| [base-ci](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-ci/output.log>) | `2392c59584f6` | 退出码 0 | — | `0ec11ab800f85bcaf127bb624e038662ec6530765c2d68b43ac23a7b9ad048db` |
| [base-iter](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-iter/results.trx>) | `2392c59584f6` | 0/6/0 | 55443 | `09a6f3188d12fb77a07364d18c6a44576a23a30c6548e35bf6474d0a664aabb8` |
| [base-restore](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-restore/output.log>) | `2392c59584f6` | 退出码 0 | — | `955913338c7b850dc76c7d56d0c430406128acb94b95bd0915e634bbfcc95ceb` |
| [base-sources](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-sources/results.trx>) | `2392c59584f6` | 0/1/0 | 55445 | `f8d09c3801e40cc18a6d7ac604860a37c2e6aa890db56a6ea5bdb1ee6cf4e936` |
| [base-web](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-web/vitest.json>) | `2392c59584f6` | 8/3/0 | — | `e5ea97ea5efb12cf9f1bd2a454ea8fe91fdfaaa4a566f43c5c8a181108dbba67` |
| [base-wf-oa](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-wf-oa/results.trx>) | `2392c59584f6` | 0/1/0 | 55441 | `fabce44c9c8582020f848702d713470a2cbb6907e868aecca94a8c8898ba2e69` |
| [base-wo](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/base-wo/results.trx>) | `2392c59584f6` | 0/1/0 | 55440 | `130ce636683b50f26f5b3ca24991415d4bbad7c93ddaef6bdd7588b7477fc5e2` |
| [final-affected-web](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-affected-web/vitest.json>) | `4c00930b0ba8` | 60/0/0 | — | `97f81c38433e5a9ea753b2f5fd0e700e2d69abe417de078a831851202906f6a2` |
| [final-browser](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-browser/results.trx>) | `4c00930b0ba8` | 3/1/0 | 55454 | `a42e2364d1d69514f322889347692a8a2a82ee8811327b8ee415d5dee70fd82d` |
| [final-build](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-build/output.log>) | `4c00930b0ba8` | 退出码 0 | — | `a76f0eb106f50681f8b10b718bd10b6c267b39fe2c1511b5ee61eebfb4ea2737` |
| [final-callers](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-callers/results.trx>) | `4c00930b0ba8` | 142/1/0 | 55455 | `dad03d8f5fe1a0cef300f9b8219732c61535bbf4956d262f28bd6f055a2054c0` |
| [final-ci](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-ci/output.log>) | `4c00930b0ba8` | 退出码 0 | — | `d45a3e628ae4ff1ff7027b125c95ecef875482a648733e35a48111a8442361af` |
| [final-deviation](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-deviation/results.trx>) | `4c00930b0ba8` | 6/0/0 | 55450 | `c03892e971a09235c448d7bc686004bfd2a7df98e3843a40c097decf474c1432` |
| [final-engineering-http](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-engineering-http/results.trx>) | `4c00930b0ba8` | 1/0/0 | 55457 | `3611855798bb1ce7d0145c09b475faf522f9c0fa7e845b3711b952de88513bf5` |
| [final-engineering-identity](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-engineering-identity/results.trx>) | `4c00930b0ba8` | 79/0/0 | 55451 | `054a7bde8ee4d88302de443bfd6c4f6437718fc1c90734602f33ceabda4e0c55` |
| [final-freeze](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-freeze/results.trx>) | `4c00930b0ba8` | 37/0/0 | 55444 | `881acfbd00bfda06c01292ba4c1178c46ee8e2cb5d770d5e0a8ac4a0811b45fe` |
| [final-freeze-http](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-freeze-http/results.trx>) | `4c00930b0ba8` | 1/0/0 | 55453 | `15424a76d76b8e58be46bb84c2e553e67b2cff986c8235bbcb0fbd60c08b1f6c` |
| [final-iter](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-iter/results.trx>) | `4c00930b0ba8` | 79/6/0 | 55448 | `ddf9762287cb4b988ecba63bcf24938a1f575e346581983c5bca83ed4aa0de4b` |
| [final-owner](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-owner/results.trx>) | `4c00930b0ba8` | 18/0/0 | 55446 | `e7e7cd3d84c62cbac01e94dd8c00f61755c84e1bfcf27bc44ed25ad3b3bf151d` |
| [final-permissions](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-permissions/results.trx>) | `4c00930b0ba8` | 9/0/0 | 55447 | `60e7d5ad3c3acaa5b12bd105a87a686030c638bd88f51a9371e6e07de190aef0` |
| [final-registry](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-registry/results.trx>) | `4c00930b0ba8` | 1/0/0 | 55449 | `fa14b5e48f15d5c34561e8a9667a12b26c24874cc8a2b1932edf349e74058782` |
| [final-release](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-release/results.trx>) | `4c00930b0ba8` | 7/0/0 | 55443 | `539840d1289490401984f62c0661cc84a6a3e473a52da03f4119b71ff5698531` |
| [final-restore](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-restore/output.log>) | `4c00930b0ba8` | 退出码 0 | — | `bfc4bfb0eba28daa9526a8fad2d6418388805ebdd91e1e7d6b37487e80694a87` |
| [final-sources](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-sources/results.trx>) | `4c00930b0ba8` | 38/1/0 | 55456 | `c8ebd409bc59bc42f20f273373e675801aab7d4dc0e76657e7632e8822a0dfa8` |
| [final-type](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-type/output.log>) | `4c00930b0ba8` | 退出码 0 | — | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| [final-vite](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-vite/output.log>) | `4c00930b0ba8` | 退出码 0 | — | `8fb807cc2ed9d4ed9907c313f023a8f8ad618b1fc690dd413c98bf5cd69bdb2e` |
| [final-web](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-web/vitest.json>) | `4c00930b0ba8` | 3785/3/0 | — | `4639ba167653aa9c33934fb9be34eb78c924336b1f1c00b85cfe1c3ca0bc9f47` |
| [final-wf-oa](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-wf-oa/results.trx>) | `4c00930b0ba8` | 99/1/0 | 55452 | `3fab7dabf4f28cfa1a646fb045a5e1c343953e7d2e4eda3cef550e2c0bc5b1a5` |
| [final-wo](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/final-wo/results.trx>) | `4c00930b0ba8` | 60/1/0 | 55445 | `e2d1ad58895101ec0cd2be55d3d0153f13d8be995574926eac708b192a3a1a00` |

## 原件定位

按 PLM-REL-01 目标目录读取 122 条继承断言的完整前置、动作和预期，以原文件 SHA-256 复核；另读 WP05-01 的 6 项 R1、4 项细化和 19 项补充。原 ENG-REV 工作簿 `2b437f06188f83b105cd293a8c1c5fb92ffec2c0977529b9b240d8069509ba10` 读入 38 个工作表，含归属本卡的 AC／TC 正文。ITER、VER 工作簿分别读入 37、41 个工作表。逐表单元格与逐断言文本留在执行证据目录。

核对 RV01 整包 `4b1934e7747e8ac3f0cb6787469775d28cf891b1b35ff0a351323466e0bdbc91` 的目录，包内无 .xlsx。检索本地主档案、CP6-archives、派工证据与本仓 Git 历史，未定位独立旧 REL 48 项工作簿。登记可定位的《05_REL_当前阅读主册》、批准件及原逐条断言。独立旧 48 项沿用原缺件结论，建议新补充卡「Main REL 旧原册归档定位与原号核对」，暂挂 WP05-41，补充卡立卡后改挂。[总控归档检索原件](<D:/CP6-test-artifacts/WP05-32/coord-verify-20261201T113407Z/workbook-search.json>)

## 原断言逐项处置

台账中的同段 AC／TC 共用一条原断言。下表保留原目录行号；完整前置、动作、期望和原件 SHA-256 见执行证据 `original-assertions.json`。本表的“未完成”指整条原场景，包括该行所需的实际消费方。

| 原断言 | 原场景与原件行 | 整条结果、缺项及接续 |
|---|---|---|
| AC-PLM-FB01-001 | 计划已建但无试制许可（67） | 未完成。须由 VER 实际建计划并查询 H42 两段状态。接续 WP05-22、WP05-23、WP08-03。 |
| AC-PLM-FB01-002 | 变化通知不是复用决定（79） | 未完成。缺变化后逐项复用评估及 H53 结果。接续 WP05-24、WP05-42。 |
| AC-PLM-FB01-003 | 正常各段独立交接（91） | 未完成。缺 H42／43／44／46 从原工单到验证结果的联验。接续 WP05-23、WP08-03。 |
| AC-PLM-FB01-013 | 新规则不改旧Baseline（351） | 未完成。缺 CFG C2 发布后新活动独立解析。接续 WP05-39、WP05-42。 |
| AC-PLM-FB01-014 | MATCH无REL许可（363） | 部分已验证，整条未完成。冻结回归已由真实 MES 建单入口返回 REL_USE_AUTHORIZATION_REQUIRED，持久工单数为零。CFG MATCH 与 REL 用途缺项同屏并列的原场景接续 WP05-33、WP08-03。 |
| AC-PLM-FB01-015 | 历史采用与当前受阻并存（375） | 未完成。缺历史真实采用与新活动并列的目标工作台。接续 WP05-36。 |
| AC-PLM-FB01-016 | 获准试制产生最终证据（422） | 未完成。本卡签发限定试制，取样、强度评价和正式生产资格须接续。接续 WP05-23、WP05-24、WP05-42。 |
| AC-PLM-FB01-017 | 强制前置不能后移（434） | 未完成。已选专业缺项进入 RequiredFenced，仍需材料／质量原 Owner 事实与执行准入联验。接续 WP05-33、WP05-42。 |
| AC-PLM-FB01-018 | 试制失败不污染历史（446） | 未完成。缺试制失败实绩、实际结算及生产裁决。接续 WP05-24、WP05-35、WP05-42。 |
| AC-PLM-FB01-019 | 事后让步不倒签（493） | 未完成。缺事后让步、原违规时间及 WMS 实物发运回执。接续 WP05-31、WP05-36。 |
| AC-PLM-FB01-020 | 样品交付缺客户条件（505） | 未完成。尚缺客户同意与出库门。接续 WP05-36、WP05-42。 |
| AC-PLM-FB01-021 | 普通库存发运不再造制造（517） | 未完成。须由实际库存和发运 Owner 办理原出库。接续 WP05-36。 |
| AC-PLM-FB01-022 | ECO使用已出具结果（564） | 未完成。缺 QMS 原结论及 ECO 独立关闭。接续 WP05-28、WP05-38。 |
| AC-PLM-FB01-023 | 无暴露不能证明改善（576） | 未完成。缺实际暴露群体及效果观察裁决。接续 WP05-37、WP05-38。 |
| AC-PLM-FB01-024 | 失败活动正常终结（588） | 未完成。缺迭代失败分支和外部义务终结。接续 WP05-21、WP05-38。 |
| AC-PLM-FB01-025 | 采购成品的有据例外（635） | 采购成品按已批准策略保留技术不适用依据的部分复用 WP05-11，并由本轮工程来源回归核对。整条未完成，同一采购成品后续活动的独立用途决定未联验。正式用途接续 WP05-42。建议新补充卡「Main 采购成品后续非制造活动联验」，暂挂 WP05-42，补充卡立卡后改挂。 |
| AC-PLM-FB01-026 | 自制工艺缺失不是例外（647） | 未完成。自制缺工艺的来源检查已覆盖。尚缺对该缺项勾选不适用后实际请求冻结、返回责任与确认无新工艺的同一场景。建议新补充卡「Main 自制缺工艺冻结拒绝联验」，暂挂 WP05-21，与大原件出口分别追踪，补充卡立卡后改挂。 |
| AC-PLM-FB01-027 | 工具规格与实例分开（659） | 未完成。缺双工序完整送审及实物工具现场资格。建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，补充卡立卡后改挂。实物工具资格和正式后验分别接续 WP10-36、WP05-42。 |
| AC-PLM-FB02-001 | 100kg中80真实加工（291） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-002 | 领料并不等于投入（303） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-003 | 同运行内部回流不双计（315） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-004 | 面积不能直接换长度（327） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-005 | 表计复位不制造负量（339） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-006 | 不确定量不多放额度（351） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-007 | 6次里2次失败仍消费6（416） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-008 | 按钮重试不重复实际（428） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-009 | 未启动的拒绝操作（440） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-010 | 多腔一次与四件（452） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-011 | 计件已得但操作额度不足（464） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-33、WP05-35。 |
| AC-PLM-FB02-012 | 换计量配置不清历史（476） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-33、WP05-35。 |
| AC-PLM-FB02-013 | 少量销售补货仍可为生产（541） | 未完成。须按真实订单供给目的核正式用途与小数量无关。接续 WP05-42、WP08-18。 |
| AC-PLM-FB02-014 | PILOT不能遮掩缺设计证据（553） | 未完成。本卡验证缺设计依据的 PILOT 拒签，真实 VER 设计证据和产线启动待联验。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-015 | 生产许可不授权试验更改（565） | 未完成。尚无已获当前正式生产许可的完整后验场景。接续 WP05-42、WP08-18。 |
| AC-PLM-FB02-016 | 非实物分析不造许可（577） | 未完成。需 VER 实际建立无实物分析工作。接续 WP05-22、WP05-23。 |
| AC-PLM-FB02-017 | 多目标同一次试制不双计（589） | 未完成。缺两项目标、唯一意图和一次实际消费。接续 WP05-23、WP05-33、WP05-35。 |
| AC-PLM-FB02-018 | 旧Engineering字样未明（601） | 未完成。需旧自由文本来源及明确人工映射。接续 WP05-34、WP05-42。 |
| AC-PLM-FB02-019 | TRIAL样件拟售出（666） | 未完成。缺客户约定、样件及销售交付门。接续 WP05-36、WP05-42。 |
| AC-PLM-FB02-020 | 合法后续使用不再制造（678） | 未完成。缺既有实物、后续决定与真实出库。接续 WP05-36、WP05-42。 |
| AC-PLM-FB02-021 | 服务备件新制与现货（690） | 未完成。缺现货发运与新造备件的双链。接续 WP05-33、WP05-36。 |
| AC-PLM-FB02-022 | 返工不是补造（702） | 未完成。缺原物件返工与新物件补造的实际份额。接续 WP05-33、WP05-35。 |
| AC-PLM-FB02-023 | 一个批次混入新物件（714） | 未完成。缺批次新增两件的实物谱系。接续 WP05-33、WP05-35。 |
| AC-PLM-FB02-024 | 通知更正不改用途（726） | 未完成。须联验 ECN 标题更正和真实供给呈现。接续 WP05-27、WP05-36。 |
| AC-PLM-FB02-043 | v2草案不自动停所有v1（1166） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-044 | 新版准则不能复制旧PASS（1178） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-045 | 新证据不必新Plan（1190） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-046 | 旧执行键不能改挂（1202） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-047 | 关键原证据撤回（1214） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-048 | 旧样件有限复用（1226） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-049 | 缺必需试验不能条件确认（1291） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-050 | 明确限定已证明环境（1303） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-051 | 缩范围不能删失败要求（1315） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-052 | 工具实例前置可以独立（1327） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-42、WP10-36。 |
| AC-PLM-FB02-053 | 原试验仪器有效性不能后置（1339） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-054 | 监测不能替必需观察（1351） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-055 | 消费者不认识条件（1418） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-056 | 一次校验不代表全部实例（1430） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-42、WP10-36。 |
| AC-PLM-FB02-057 | 条件完成不覆写确认（1442） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-058 | 限定DEV试制不循环（1454） | 未完成。缺原 DEV 有界决定、真实暴露和执行中的条件复核。接续 WP05-30、WP05-31、WP05-42、WP08-18。 |
| AC-PLM-FB02-059 | DEV硬前置不可后置（1466） | 未完成。缺原 DEV 有界决定、真实暴露和执行中的条件复核。接续 WP05-30、WP05-31、WP05-42、WP08-18。 |
| AC-PLM-FB02-060 | 观察触发后有旧在制（1478） | 未完成。缺原 DEV 有界决定、真实暴露和执行中的条件复核。接续 WP05-30、WP05-31、WP05-42、WP08-18。 |
| AC-PLM-LR03-001 | 只有ACK（244） | 未完成。须有 MES 原执行键、建单／投产或可停止性证据。接续 WP05-33、WP05-35、WP08-03。 |
| AC-PLM-LR03-002 | 真实建单但未投产（256） | 未完成。须有 MES 原执行键、建单／投产或可停止性证据。接续 WP05-33、WP05-35、WP08-03。 |
| AC-PLM-LR03-003 | 普通草稿工单不冒授权执行（268） | 未完成。须有 MES 原执行键、建单／投产或可停止性证据。接续 WP05-33、WP05-35、WP08-03。 |
| AC-PLM-LR03-004 | 投产回执先于建单回执（280） | 未完成。须有 MES 原执行键、建单／投产或可停止性证据。接续 WP05-33、WP05-35、WP08-03。 |
| AC-PLM-LR03-005 | 投产与可停止性不同（292） | 未完成。须有 MES 原执行键、建单／投产或可停止性证据。接续 WP05-33、WP05-35、WP08-03。 |
| AC-PLM-LR03-006 | 6投入只有4良品（347） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-007 | 6预约只开工4（359） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-008 | 整批投入不是逐个良品计量（371） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-009 | 同单位返工与新替补（383） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-010 | kg量不能套计件（395） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-011 | 建单响应遗失（450） | 未完成。缺原执行意图、预约或 Claim 与工单的独立原回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-012 | 原6改8（462） | 未完成。缺原执行意图、预约或 Claim 与工单的独立原回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-013 | 预约成功Claim未知（474） | 未完成。缺原执行意图、预约或 Claim 与工单的独立原回执。接续 WP05-33、WP05-30。 |
| AC-PLM-LR03-014 | 撤销后重放成功查询（486） | 未完成。缺原执行意图、预约或 Claim 与工单的独立原回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-015 | 取消后真要重做（498） | 未完成。缺原执行意图、预约或 Claim 与工单的独立原回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-016 | 建单6只开工3后到期（553） | 未完成。缺停止与 MES 最终准入的先后及在制份额事实。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-017 | 停止先于最后准入（565） | 未完成。缺停止与 MES 最终准入的先后及在制份额事实。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-018 | 建立先于停止不等已制造（577） | 未完成。缺停止与 MES 最终准入的先后及在制份额事实。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-019 | 工序中不能瞬时停止（589） | 未完成。缺停止与 MES 最终准入的先后及在制份额事实。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-020 | 先后未知且有迟到事实（601） | 未完成。缺停止与 MES 最终准入的先后及在制份额事实。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-021 | 正常6最终只投产4（656） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-022 | 累计2后4（668） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-023 | 父累计与子明细（680） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-024 | 库存入库失败（692） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-025 | 余额可用不等许可有效（704） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-026 | NOT_FOUND但在途（759） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-027 | 确证从未发生（771） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-028 | 部分投产取消（783） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-029 | 根Cancelled子项未明（795） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-030 | 取消与创建竞争（807） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-031 | 6预约8实际（862） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-032 | 同键身份内容冲突（874） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-033 | 在制累计更正4到3（886） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-034 | 结清后更正（898） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-035 | 退回不等事件更正（910） | 未完成。须观察原预约的 C／R／P、实际计量及关闭或更正回执。接续 WP05-33、WP05-35。 |
| AC-PLM-LR03-036 | 切换点旧WO仍未开工（965） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-36。 |
| AC-PLM-LR03-037 | 正常试制无循环（977） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-23、WP05-33、WP05-35。 |
| AC-PLM-LR03-038 | REL4与DEV2（989） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-31、WP05-35。 |
| AC-PLM-LR03-039 | 采用已完成入库未完成（1001） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-35、WP05-36。 |
| AC-PLM-LR03-040 | 效果观察不能等总Closed（1013） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-37、WP05-38。 |
| AC-PLM-PG05-X003 | 安全释放20kg与库存未完：两层独立成立（70） | 未完成。缺余量安全终结和独立库存后果。接续 WP05-35、WP05-40。 |
| AC-PLM-PG05-X004 | 根单Closed但子执行未知：未结20不得释放（103） | 未完成。缺根单与全部子执行的终结证明。接续 WP05-35。 |
| AC-PLM-PG05-X008 | 两个租户同号ExecutionKey：不能用他租户回执恢复本租户（229） | 未完成。需两个租户的同号真实 ExecutionKey、预约和原回执。接续 WP05-33。 |
| AC-PLM-PG05-X009 | 确认送审后有关键新事实：不能凭旧Readiness签字（259） | 未完成。缺 VER 送审后新事实与最终专业决定。接续 WP05-24、WP05-42。 |
| AC-PLM-PG05-X011 | 新版Release不继承旧ACK和旧目标全覆盖（322） | 未完成。缺两个发布版及逐目标真实回执。接续 WP05-34、WP05-36。 |
| AC-PLM-PG05-X012 | 多产出B缺报：各账按自己的事件，整组不假关闭（353） | 未完成。缺多输出实际报告、REL 与 DEV 两账及质量后果。接续 WP05-31、WP05-35、WP05-36。 |
| AC-PLM-LR02-017 | 一发布多目标分许可（162） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-018 | 同版补发不新造发布（173） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-019 | 内容变化需后继（184） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-020 | 试制发布不等终验（195） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-021 | 全部ECN已读但无接受（246） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-27、WP05-36。 |
| AC-PLM-LR02-022 | 接受后缺工艺（257） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-023 | 就绪后许可撤销（268） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-024 | 不匹配许可不可拼（279） | 未完成。REL 新用门拒绝两许可拼接；发布目标 READY 的范围缺口仍须联验。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-025 | A采用B拒绝（330） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-026 | 应用回执先到（341） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-027 | 实际用了错误基线（352） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-028 | 工单采用不是完工（363） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-029 | 新版新增义务（414） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-030 | 移除未知目标（425） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-031 | 授权自然到期（436） | 未完成。REL 当前门及到期事件单独验证，尚缺既有接收、READY 与阶段影响。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-032 | 仅撤回ECN（447） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-27、WP05-36。 |

### WP05-01 修订验收、细项与补充材料

| 修订／细项 | 原观察点 | 整条结果、缺项及接续 |
|---|---|---|
| DR-PE-HANDOFF-NAMESPACE::PE-HANDOFF-NAMESPACE-POS | 准确来源解析到相应规范合同 | 未完成。需按采购和工程各自来源、合同和版本走真实接收；建议新补充卡「Main 跨域 H31／H41 命名空间联验」，工程使用接续 WP08-03。 |
| DR-PE-HANDOFF-NAMESPACE::PE-HANDOFF-NAMESPACE-NEG | 孤立H31/H41不得跨文档拼接 | 未完成。需按采购和工程各自来源、合同和版本走真实接收；建议新补充卡「Main 跨域 H31／H41 命名空间联验」，工程使用接续 WP08-03。 |
| DR-PE-ENG-MULTI-OUTPUT-MANIFEST::PE-ENG-MULTI-OUTPUT-MANIFEST-POS | 相同产品两个生成工序保两Occurrence，输入/操作/配置及双digest完整 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| DR-PE-ENG-MULTI-OUTPUT-MANIFEST::PE-ENG-MULTI-OUTPUT-MANIFEST-NEG | 缺输入/操作/配置、旧消费者只读PRODUCT或修改历史Baseline拒绝 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| DR-PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME::PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-POS | 精确role15子合同范围可进入后续编码清单 | 未完成。CP22 role15 的技术设计与生产采用分开；真实五方、PREPARE／CHECK／SNAPSHOT／CREATE 接续 WP05-42、WP08-03、WP08-18。 |
| DR-PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME::PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-NEG | 不得宣称18角色或运行已采用 | 未完成。CP22 role15 的技术设计与生产采用分开；真实五方、PREPARE／CHECK／SNAPSHOT／CREATE 接续 WP05-42、WP08-03、WP08-18。 |
| ENG-MULTI | 相同产品的两个发生位置 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| ENG-ORPHAN | 输出引用缺失工序或输入 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| ENG-OLD-BASELINE | 对旧基线后补关系 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| ENG-UNKNOWN-COMMIT | 原冻结响应丢失 | 已完成（SIMULATED）。最终候选冻结组的 Wp0512_in_limit_review_freezes_exact_output_recovers_original_and_preserves_parent_after_successor 在响应丢失后按原命令取回同一结果，数据库仅一份基线；建立后继后仍可读原件。 |
| WP05-01-REVIEW/CP22-01 | CP22 registry与真实前驱链 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-02 | 前置capture集合及preparation绑定 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-03 | 原issuer与authenticated SDK tuple | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-04 | current capture head及RequiredFenced | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-05 | PLM PurposePolicy依赖精确匹配 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-42、WP08-18。 |
| WP05-01-REVIEW/CP22-06 | CFG完整解析依赖 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-39、WP08-03。 |
| WP05-01-REVIEW/CP22-07 | ENG released内容与DAG依赖 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-34、WP08-03。 |
| WP05-01-REVIEW/CP22-08 | 单位和量义映射依赖 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-09 | ENG前置与五member manifest | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-34、WP08-03。 |
| WP05-01-REVIEW/CP22-10 | native EngineeringCheck和Snapshot链 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-11 | DEV仅当前有界正常路径 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-30、WP08-18。 |
| WP05-01-REVIEW/CP22-12 | REL用途授权全body及当前效力 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-42、WP08-18。 |
| WP05-01-REVIEW/CP22-13 | post-root预约独立事实 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-33。 |
| WP05-01-REVIEW/CP22-14 | Owner receipt流与历史真实链 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-15 | 历史批准与实际采用分轴 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/R1-07 | 多输出输入/配置与合法无输入依据 | 未完成。大候选与多输出原字节、双摘要或失联恢复须同批联验；建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；消费接续 WP05-34。 |
| WP05-01-REVIEW/R1-08 | RelationSet/Binding/原PRODUCT交叉身份 | 未完成。大候选与多输出原字节、双摘要或失联恢复须同批联验；建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；消费接续 WP05-34。 |
| WP05-01-REVIEW/R1-09 | 多输出摘要canonical及原字节 | 未完成。大候选与多输出原字节、双摘要或失联恢复须同批联验；建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；消费接续 WP05-34。 |
| WP05-01-REVIEW/R1-10 | 冻结写集/错误/未知及消费者采用 | 未完成。大候选与多输出原字节、双摘要或失联恢复须同批联验；建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；消费接续 WP05-34。 |

## 执行侧原交接

开工基线经远端核实。执行期间远端先后合入 WP11-03（#1358）与 WP08-17（#1359）。交付前核实远端 main 为 708e01a6e3cec069b1d670bcbb3b522b20c51fc3。WP11-03 分支及实际合入的 33 个路径、WP08-17 实际合入的 16 个路径，均与本卡 14 个路径无交集。互斥资源为 Main:engineering-release。两处最小服务注册、REL 资源字段分支和已有工程基线页接入的差异已审核。工作流在两侧核对事件、路径和依赖，无工作流变更。[范围与互斥复核](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/review-scope.json>)、[工作流审核](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/handoff-workflows.json>)、[相对当前 origin/main 的完整三点差异统计](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/handoff-stat.txt>)。

从 05:45:03 UTC 连续计时，至报告生成 20,587 秒，含全部等待及验证。固定 DEV-1 仍登记 CP6-EXEC，分支 codex/wp05-32 仅在本地，PR 为空，台账沿用开工状态。临时编译目录、快照、隔离库及其凭据已回收，55440–55464 无监听，临时根无关联进程。报告提交后的最终秒数、HEAD、树、工作区 status --porcelain 与席位状态见 [最终交接核对](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/handoff.json>)、[隔离环境回收](<D:/CP6-test-artifacts/WP05-32/exec-20261201T054600Z/cleanup.json>)。

WP05-32 READY-FOR-REVIEW
