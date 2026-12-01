# WP05-12 工程基线冻结、后继与准确发布委托

**总控 R3 独立复核 PASS。** 执行侧定向候选 114/114、主线 11/11。卡级 DONE 随 [Main PR #1357](https://github.com/GTX537/CP6/pull/1357) 登记，受保护 main 回读同时包含产品候选和本次台账提交后生效。ENG-REV-01 保持开放。[执行侧 R3 回执](#r3-复核回执)

**R2 已完成本地验证。** WP05-12 受影响后端合并两树共有 15 个不同用例通过，页面 47/47，类型与构建通过。WP05-19/20 为 19/20，唯一失败已同主线和前一候选逐条对照。来源登录、AC 接续、用时和逐组 TRX 见文末 [R2 复核回执](#r2-复核回执)。

## 总控独立复核

PR 的产品候选为 `45f3572a41c71b3ca4c59a2e804de0ff338100c1`，实际受验产品及测试提交为 `d73f0942191f2da540f7f511611fc59cf6a1eb03`（树 `a3719dc9301c44c07e708b69b01ec313fd885be0`）。登记前以 `95d05e9b6544e30216c500631e54c09ba2cad3cc` 无冲突并入已核实的 `origin/main@2e3066cd0f0a44510480581a2af5f93644716dff`。实际采用 SHA 以合并后的远端回执为准。DEV-1 的 `codex/wp05-12` 保留给总控。

| 轮次 | 结论 | 实测及出处 |
| --- | --- | --- |
| R1 | FAIL | 来源只读业务登录的用途委托、页面挂载时原键恢复、前序五条移交的具名接续有阻塞。三项由 R2 修正及复核覆盖。[R1 独立复核](<D:/CP6-test-artifacts/WP05-12/coord-verify-20261130T072243Z/COORD-VERIFY.md>) |
| R2 | FAIL | 两个特权函数的目录名称解析及普通来源写者新增锁超时为阻塞。后端回归执行 1,415 项，1,355 通过、60 失败、零跳过，其中九项纳入 R3 回归对照。[R2 独立复核](<D:/CP6-test-artifacts/WP05-12/coord-verify-r2-20261130T101626Z/COORD-VERIFY.md>) |
| R3 | PASS | 隔离 PostgreSQL 18.6 和模拟业务数据。候选 19/19、当前主线 `2e3066cd` 11/11，含九项回归两侧各 9/9，零失败、零跳过。两项 R2 阻塞、路由检查顺序和普通修订 CAS 零行行为均已复核。14 份 TRX 的 SHA-256 和通过数逐份重算一致。[R3 独立复核](<D:/CP6-test-artifacts/WP05-12/coord-verify-r3-20261201T045525Z/COORD-VERIFY.md>) · [逐组 TRX 和 SHA-256](<D:/CP6-test-artifacts/WP05-12/coord-verify-r3-20261201T045525Z/TRX-SHA256.md>) |

执行侧的全量只在 R1 的 `4f7e9772` 运行一次，后端 567/580，受影响前端 62/62，全量 Vitest 3,717/3,720，另有一个文件收集错误。三个前端失败与收集错误在主线同败，vue-tsc 和 Vite 退出 0。后端 11 项与基线同败，其余两项在 `2e153a4b` 的定向 6/6 中复验通过。R2、R3 按各自源码树定向补验，R3 独立复核另外重核了执行侧 21 份 TRX。各轮计数保留实际运行范围，合并后的台账快照复用这些记录。[R1 实跑索引](#最终验证) · [R2 修正影响](#验证与修正影响) · [R3 执行侧原件](#定向计数与-sha-256)

### 总控裁定及剩余出口

- 现行 ITER/OA 快照上限为 262,144 B。两份超限候选的 422、按原键查回拒绝和零写入已有证据。原双工序含工具的完整评审、基线冻结及多输出绑定联验保持 `NOT_RUN`。补充卡建议「Main ITER/OA 大原件准确引用/分包协议」暂挂未完成卡 WP05-21，补充卡立卡后改挂。正式用途、工具现场资格及工单快照仍由 WP05-32／WP05-42、WP10-36 和 WP08-03 等各原行所列卡接续。[超限范围裁定](<D:/CP6-test-artifacts/WP05-12/WP05-12-CONTINUE-R1-CARD-20261130.md>)
- 系统目录同名 TEMP 直接用例保持 `NOT_RUN`。总控接受两份已安装函数的模式限定、目录及查找路径核验，加上与私有围栏同名 TEMP 关系时锁命中真实围栏的实测。本场景按裁定解除卡级阻塞。[TEMP 裁定](<D:/CP6-test-artifacts/WP05-12/exec-20261201T031723Z-r3/COMMANDER-RULING-TEMP.md>)

### 原场景台账索引

共核对 114 项原场景。17 项采用执行侧首轮已通过的模拟原件，2 项沿用 WP05-11 已有原件。95 项原场景及 8 项完整必需修订保持 `NOT_RUN`。其中 82 项原场景有具名接续，13 项仍需补卡。五组主归属汇总如下，多方联验按本报告原行保留各自责任。

| 台账主归属 | 对应出口 |
| --- | --- |
| WP05-21 | H41、准确来源、双摘要、评审决定、冻结回执及原键恢复。WP14-08 接续跨域撤权与恢复。工程源检查与品类政策、源预留与冻结、工程清单协议，以及 ITER/OA 大原件和本报告所列交接协议补充卡建议暂挂 WP05-21，补充卡立卡后改挂。 |
| WP05-17 | 技术原件、副本、披露、受控导出与历史证据。WP05-40／WP05-41 接续技术停用、存量支持、历史归档及复用原件。 |
| WP05-26 | 工程变更、修订谱系和发生位置。WP05-25 接续准确反查与 Owner 水位，WP05-39 接续完整配置、准确组成及发生位置。产品身份、首次修订、空父基线和三方重定基线补充卡建议暂挂 WP05-26，补充卡立卡后改挂。 |
| WP05-22 | VER 真实 Plan、准确受测版本与冻结依赖。WP05-23 接续真实试制申请及执行，WP05-24 接续逐要求复用、复测和专业评价。 |
| WP05-32 | 正式用途许可、试制额度、执行回执、采用、现场资格和工单边界。WP05-33、WP05-35、WP05-36、WP05-42、WP08-03、WP10-36 按各原行接续。 |

原暂挂 WP05-12 的产品、BOM、工艺、迭代、受控文档、发布和工具目标缺口一并转入对应台账组。WP05-21 接续 H41 与跨 OA 联验，补卡建议暂挂该卡。各目标保留原验收状态与已知责任，BOM 结构、既有用量、工单和工具现场原件继续按[额外交接](#四份交付的额外交接)所列卡验收。

### 有效时间与预算

| 执行轮次 | 有效秒 | 累计秒 | 原件 |
| --- | ---: | ---: | --- |
| 首轮 | 8,147 | 8,147 | [`elapsedSeconds`](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/handoff-git.json>) |
| R1 | 20,470 | 28,617 | [`r1Seconds`](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/handoff.json>) |
| R2 | 6,576 | 35,193 | [`r2Seconds`](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/handoff-r2.json>) |
| R3 | 5,692 | 40,885 | [`thisRound` 与最终 `totalSeconds`](<D:/CP6-test-artifacts/WP05-12/exec-20261201T031723Z-r3/handoff-r3.json>) |

累计 40,885 秒（11 小时 21 分 25 秒）。超 L 预算 28,800 秒的 12,085 秒计入缓冲，距 43,200 秒强制拆分线尚余 2,315 秒。总控授权按原卡完成，新增拆分 0。越预算用于 OA 快照上限的范围裁定、跨模块来源围栏与授权，以及三轮独立复核所需返工和九项定向回归。[台账派工及预算授权](<D:/CP6-test-artifacts/WP05-12/WP05-12-LEDGER-CARD-20261201.md>)

入账快照累计 644,168.051 秒、缓冲累计 117,223.256 秒，跨过 168 有效小时检查点。原号 DONE 115/375，含全部余卡的完整 DONE 112/375，关闭目标 11/125，本卡新增拆分 0。

## R2 实现前不变量

- WP05-12 以工程基线为事务所有者。用途委托读取当前源身份、版本和权限，在提交点复核，对工程修订 heads、working_versions 等来源只使用既有读权。基线并发仲裁在本域。冻结、查原键、取消、后继与用途委托从主线前滚、用非属主业务角色核验。后继中由修订 Owner 创建新候选的合法写入须与读取父来源的权限区分。
- 恢复与列表加载独立。已持久化的原键按当前身份、环境、租户、对象和动作自动查询。返回身份匹配且为确定终态才结束；确定性 4xx 只移除对应键。503、未决状态或未知响应保留原键、锁住相关写入并退避。旧身份或旧原键的返回不能影响新上下文。
- 上卡五行逐项以本卡实际验证或在册未完成卡闭合。原始 29 项逐项复查在册范围、理由和负责方。大原件超上限联验继续为 NOT_RUN，由总控登记协议补充卡。

## R1 交付

两个超限送审样本均返回 HTTP 422。原键可查询至 REJECTED，基线、成员、冻结意图和评审回执均为零。259,245 字节的完整限内候选通过了评审应用、冻结原键恢复、独立绑定复算、后继、迟到取消和无许可工单拒绝。大原件的多输出及双工具角色跨评审联验登记为 NOT_RUN。

全量候选 4f7e9772c8fd 的后端结果为 567/580，前端为 3,717/3,720。后端 11 项与主线同败，其余两项在修正树定向复验通过。前端 3 个失败断言及 1 个文件收集错误均在主线复现。最终复核候选 2e153a4b1fee 的树为 c5c1841cbcb10d8ae731bad32e3d4726b608f431。逐项对照与 TRX 见[本轮结果](#r1-结果与剩余出口)。

## R1 续作前不变量

沿用 Main DEV-1 的 `Main:engineering-baseline` 和 ENG-REV-01 范围。超限送审在现行 262,144 字节限制处确定拒绝；原主体可按原键确认拒绝，同键异体冲突，且无 OA 投递、已应用回执、基线、成员或冻结意图。限内正例必须从按现行协议登记的完整候选开始，按同一组标识串起已应用评审、冻结原键、不可变技术原文、独立输出绑定、后继、迟到取消和无许可工单拒绝。对内部制造大原件跨 OA 的各项验收按 `NOT_RUN` 转交 Main ITER/OA 大原件准确引用/分包协议补充卡。验收分别保留原件与准确字节数。

## 开工范围与验收

2026-11-29 23:17:05 UTC 在 DEV-1 登记 CP6:WP05-12。远端与起点均为 `9dab9909ffb71f7036b3092853b65eff2229bfc9`。唯一互斥资源为 `Main:engineering-baseline`。六项直接前置 S01-02、S02-00、WP02-10、WP02-13、WP05-11、WP05-20 及其递归依赖、拆分余卡在入场台账均为 DONE。DEV-2 正在处理 WP11-02 财务主数据。

本卡消费当前已应用的技术评审、两组候选身份、独立的技术和评审摘要以及准确 CheckRun。冻结时核对当前来源、配置、策略和授权。在一个 PostgreSQL 事务固定 Baseline、成员、原技术清单、输出关系原件、绑定、操作回执、审计和结果意图。提供准确读取、比较、引用、后继、原键查询和取消。用途委托关联以 REL Owner 的原件为准。

正例验收要求响应丢失可按原键取回同一基线，技术原件和独立绑定均可复验，验证前可以冻结。反例要求漂移或不完整的输出绑定产生零基线，迟到取消保留成功回执，工单需要独立许可，历史原件只能按原时点披露。原目录 114 项涉及修订建档、组成、评审、冻结、验证、用途与采用。WP05-09/10 的发生位置、WP05-11 的内部制造冻结、WP05-20 的真实评审回链是本卡组合场景的输入。待验的各项记录在最终矩阵中。

## 实现前不变量

| 检查点 | 可观察结果与组合用例设计 |
| --- | --- |
| 提交时的身份和资格 | 按可信租户和环境，把当前的迭代候选、工程候选、评审轮次与应用回执、包摘要、技术摘要、策略、配置和各源准确版本连到同一 CheckRun；在原事务的最终点核准。逐工序结论取自原检查。撤回、换版、撤权、同产品缺一个输出或异配置时回滚全部写集。 |
| 原子性与历史 | Baseline/Members、原 manifest 字节、关系原件及独立绑定、原回执、audit/outbox 一起可见。输出版与配置、主产品和生成工序逐项匹配。旧基线只披露当时字节；请求完整输出而当时缺项时返回 422。后继保留父基线，新工作版重新检查和评审。历史按请求版本截断。 |
| 幂等与竞争 | 原调用者同键同体取得原回执，异体冲突，另一主体无权取得。取消先提交则原键封闭，冻结先提交则迟到取消取得既有成功结果。模拟丢响应、源变化、撤权及序列化冲突须核对最终行数与原字节。每个写入口遇 40001 整笔重试，耗尽返回 503 TECHNICAL_RETRY。 |
| 权限与披露 | 每个出口核租户、主体、动作、对象与字段；差异两端、引用中的每个对象、历史操作结果以及当前来源分别取权。页面按该类数据需要的读权展示，身份、权限版本变化时废弃缓存与在途响应。写前核可写性再登记原键，确定性拒绝清除待恢复键。 |
| 状态与委托 | 冻结、评审、验证、用途许可、目标采用各有独立事实。未获 REL 许可时不可创建 WO。ENG 的委托固定原键和准确输入；只有可验证的真实 REL Owner 回执才能形成发布关联。 |
| 存储及验收 | 如需前滚迁移，逐对象收回 PUBLIC 权限并按实际锁、读写语句给业务角色最小授权。使用隔离 PG 18 和非属主业务登录验证前滚与旧原件。开发仅定向，最终候选依实际改动跑一次规定范围，修正后按影响面复验。 |

## 已实现的对外出口与决定点

路径前缀为 `/api/plm-engineering-baselines/owner-v1`。所有入口采用受信登录、当前租户、部署环境和权限版本围栏。原件的来源权限包括其工程修订、评审、文档、FILE、质量及出现的其他提供者。服务端生成操作键对应的结果，浏览器仅持久化恢复所需标识。

| 动作和出口 | 对象、授权、CAS 与恢复 |
| --- | --- |
| GET `scope`、列表、`{id}`、`choices/{iteration}` | 基线 query。列表逐基线核对来源，候选按本轮可披露范围、当前 CheckRun 与双摘要回读。准确 ID 的 `requireOutputs=true` 要求历史确有独立绑定。技术原件保留原冻结时内容，当前来源资格和能否开后继分别报告。 |
| POST `freeze` | freeze 动作与目标修订范围、源对象和所有专业决定的当前授权。按两候选、配置、ETag、已应用回执、轮次和两种摘要比较。消费 WP05-11 已存原件并重核资格；包含输出的候选将冻结输入所固定的整版关系字节与当前所有者版本逐字比较。最终新写与原键日志同一事务。 |
| GET `operations/{id}`、POST `cancel` | query 复核原主体与结果基线所有读权。取消有独立 cancel 原键，携带目标准确原键、预期 UNKNOWN 和理由。与冻结串行仲裁，已提交返回原结果。 |
| GET `diff`、`{id}/where-used` | 两个准确基线分别鉴权；原生后继逐项检查修订读权。已知的 REL 引用须经注册读取者再次校验及授权，此汇总最多列出 20 条已核实的本地发布关联，更多委托可在分页记录中逐页核对；下游完整覆盖单列 UNKNOWN。 |
| POST `successor`、GET/POST `successor-operations/{id}[/close]` | 对象级 successor 与父基线 query、修订 edit 及其范围，校验父摘要、修订版本、ETag 和当前冻结头。结果恢复只对原主体，分别授权父基线与后继修订。封闭未知键需 successor。 |
| POST `{id}/release-intents` | release-request 作用域、基线与来源 query、物理场所完整范围读权。逐目标校验已启用及准确版本，提交时再核。持久化目的、全部目标、原基线与技术摘要，202 返回委托回执。同键异体冲突。 |
| GET `{id}/release-intents`、`release-operations/{id}`、POST `release-operations/{id}/close` | 逐基线和场所读权、当前可披露的 REL 关联。原键结果仅原主体可取，封闭未知键另需 release-request。已受理的原委托保持可恢复。 |
| POST `release-operations/{id}/receipt` | release-request、原基线和场所读权。从注册的 REL 原回执读取方取得准确发布与回执引用，再核环境、租户、原请求与委托摘要、所有者和读权。重复核对返回同一已存关联，缺回执保留待处理。 |
| MES 工单创建及旧写入入口 | `WorkOrderDto.BaselineId` 表达指定工程基线的受控制造用途。当前缺可消费的 REL 用途许可；受控业务请求在分配工单前拒绝。工单创建命令及 DTO 拒绝未登记字段，旧合同字段与既存原命令保持编码。实际许可、额度和创建用快照的责任由 WP05-32、WP08-03 接续。 |
| 工程基线页面与原键恢复 | 迭代行、候选、原基线、后继、委托、差异和引用按数据所需读权展示。身份或权限版本事件使缓存和迟到响应过期。登记原键前重验可写性，确定拒绝释放本键；不确定的响应保留原键查询或受控取消。 |

迁移 `20261129232500_EngineeringReleaseIntents` 仅增加 ENG 委托及其核实关联。复用既有 schema、基线和操作日志外键，沿已有 intents 的逐对象 SELECT／INSERT 分配权限。新旧写者在环境与租户咨询锁上协调，关系原件及关联均受追加写约束；读取验证触发器身份和启用状态。历史基线不回填新绑定或新委托。

## 评审交接的实测边界

隔离 PostgreSQL 中，原两道工序、两个生成位置、工具技术角色与实物角色的 CheckRun 达到 PASS。原件为 388,358 字节，SHA-256 为 `d718084d261d4f5da0cb8b42a3af79765b5601eee771ea50cf0c930a6b5fdcec`。现行登记把完整技术原文写入聚合成员；Base64 载体的字节数下界已为 517,812。ITER 原入口在 OA 投递前以 `ITERATION_REVIEW_OA_SNAPSHOT_TOO_LARGE` 拒绝。现行快照上限为 262,144 字节，07 共同映射规定大原件另行登记准确引用或分包协议。Main 已有别名登记限 ROUND、PACKAGE、POLICY。可用容量、原件固定、实际冻结和用途授权分别记录。此场景实际未产生评审回执或冻结绑定。

## 首轮原回执定向修正的不变量

原回执只在核对原主体、基线、评审和技术源的当前读取权限后披露。资格已撤回时，仍有读权的主体可以恢复原事实。详情所需的当前资格可由一次成功的原生完整核验取得；资格异常时另行核准历史原件的读权。冻结提交保留逐源、逐对象及独立专业人员的最终回调。只合并同主体、动作、权限版本和组织水位完全相同的授权复核。真实 HTTP 保持原测试的 15 秒限时。

### 首轮两种自制技术包的实际送审结果

| 工序与工艺来源 | CheckRun 字节 | 登记技术引用字节 | 整个候选成员字节 | OA 允许整份快照字节 |
| --- | ---: | ---: | ---: | ---: |
| 双工序、工具技术与实物两方、重复主产品两处生成 | 388,355 | 439,817 | 587,356 | 262,144 |
| 单工序、双输出、受控无输入依据 | 221,470 | 257,180 | 343,840 | 262,144 |

前节 388,358 字节的完整原件来自第一次双工序运行。上表为修正前的实现树定向组合重新生成的两个独立 CheckRun，各有自己的原键与时点。每项均由原迭代候选、原 CheckRun 与登记的 `technical-reference/1` 生成。真实 ITER 提交在封装后返回 422。双工序负例同时核实 baselines、members、intents 为零。单工序正例保留了预期的后续断言，运行在送审阶段中止。尚无这两个样本的已应用决定、冻结原回执和独立绑定。[大小与完整发生位置原件](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/oa-size-boundary.json>)。首次原 CheckRun 的离线逐字节复核确认，唯一关系 pin 固定了 68,076 字节的原关系版本，SHA-256 等于原引用摘要，wire 原件可恢复两个不同产出位置。[关系 pin 原件复核](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/relation-pin-check.json>)。[共同映射登记](../../../design-handbook/remediation/07-shared-consumer-mappings.md)、[原技术成员](../../../../CP6.Core/Services/Plm/IterationReviewMappingV1.cs)、[送审上限](../../../../CP6.Core/Services/Plm/IterationReviewOwnerV1.cs)。

总控 R1 裁定由 Main ITER/OA 牵头，ENG 提供原件与联验，建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。该卡须明确双向原字节、摘要、租户与环境、完整候选集合及现行读权，再用同一双工序工具技术包联验评审、冻结、原键恢复、迟到取消与关系篡改回滚。登记、排程与并入统一补充卡授权由总控负责。

## 首轮源码、环境与验证方式

本地实现提交 `6f82cae587bd82ef1dbc3da7190025f4521824a0`，Git 树 `123c0f08f9cc3ab192c977082507a33c18fd9a34`。修正前提交 `d4b03fbbeea5d12dd997f8f00efdf90f8595fc79`，树 `0f5b5bfa5633a482df6ddb32c0b7180fe64d59ad`。两次隔离源码均逐一核对 18,263 个 Git blob，包含根 Directory.Build.props。最初的开发定向编译时 HEAD 仍是任务起点，运行元信息单独记录当时的修改清单。事后用六份 portable PDB 的源码文档校验值逐文件比对修正前实现树。4,381 份源码匹配，含全部改动的 C#，差异仅为同一 Git 内容的检出换行。本报告提交只追加交付记录。[源码登记](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/source-proof.json>)、[修正前检出证明](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/checkpoint-source.json>)、[修正后逐文件检出证明](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/fix-source.json>)。

开发和定向复核使用 .NET SDK 10.0.404 Release、PostgreSQL 18.6、Node 20.19.0 和 SIMULATED 数据。PG 仅监听回环，本轮实际端口为 55440、55441、55442、55443、55444、55446、55447、55448、55449、55450、55451、55452。`run.json` 留有选择器、编译隔离目录、PG 端口、运行时间与日志摘要；restore 和 test 共用对应构建的 artifacts-path。迁移从主线最后版本 `20261129114500_IterationReviewNativeIdentities` 前滚至本卡新版本。技术验收在本地进行。远端采用、实际生产部署、真实 REL 许可及后继 WO 未执行。

开发时先登记迭代评审角色会改变原专业资格水位，组合夹具改由原专业人按当前授权重新核准同一关系版本，并在角色稳定后生成新的原生 CheckRun。前端用例显式提交实际表单，区分确定拒绝与未知响应的原键处置。

Main 的运行配置尚未注册正式 REL 读取方。用途委托的真实 HTTP 用例采用 90 秒请求上限，验证 ENG 委托、按原键回读及待回执状态；既有冻结 HTTP 用例保留 15 秒原上限。带发布关联的正负例以同一事务内的模拟 REL 权威表为来源，校验准确请求键、委托摘要、Owner、对象及读权；生产许可和使用水位归 WP05-32。

Release 构建成功。新增测试中的 GRANT/REVOKE 按本夹具生成的固定前缀和 GUID 角色名构造标识符，EF1002 对该语句给出警告。角色名来自测试进程，连接凭据不写入日志。[构建输出](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/fix-build/output.log>)。

### 首轮修正影响面与复验

修正只在 ENG 基线及其迭代评审读取适配器内，涉及详情、列表、原键、同候选复用、后继和它们的直接消费者。资格正常时复用同一次原生评审核验，恢复回执时仍核完整历史原件的读权。最终来源与每个专业人的复核仍执行，完全相同的授权水位使用 WP05-11 已有合并方式。送审快照、候选原件、大小限制及确定错误码均沿用原合同。

修正后的原限时 HTTP 单跑见 fix-http；冻结、回滚、取消、两连接、授权隔离、后继、迁移、委托和 TC018 直接消费的定向组见 fix-native。修正前两项内部制造用例在迭代送审阶段返回，执行路径尚未调用本次修正的入口，大小门和零基线原件按原树复用。前端与锁文件的 Git blob 在两棵树相同，复用 checkpoint-web 和 checkpoint-focused-type。

### 首轮对照及前端

E2E 原 HTTP 用例在本卡的 POST freeze 达到原 15 秒限时。主线对照按原测试、原 SDK 和同一端口区间独立执行，计 1 项、0 通过、1 失败。对照结果见 [主线 TRX](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/baseline-http-control/results.trx>)，SHA-256 `e91a5fb88d1aa6ad9a1dfe06fe5509b2de71991c890d73a0fead357bc5459fd9`。修正前主线与开发组合均在 POST freeze（原测试第 33 行）达到 15 秒，修正前实现树单独运行已完成冻结，GET 原回执（第 34 行）超时。修正后相同用例仍失败，第 33 行。固定主线同一入口同一错误，登记 PRE_EXISTING。 修正前实现树单跑 1 项（通过 0／失败 1），[修正前单跑 TRX](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/checkpoint-http-quiet/results.trx>)，SHA-256 `97d053d83272e642431ee1c1ba28dcddd7e38f1e1cfc0ec08300f18bf85374c6`。

受影响组件 EngineeringBaselinesView 定向 Vitest 共 14 项，14 通过，0 失败。[组件结果](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/checkpoint-web/vitest.json>)，SHA-256 `40c5bc3f7c5571c0a475803623c309b450dddab6868816161b87590f92963c0c`。

改动范围的 vue-tsc 类型检查包含页面、组件测试、API、恢复逻辑及其导入的类型依赖，退出码 0。[定向配置与运行元信息](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/checkpoint-focused-type/run.json>)。

首轮交付时，完整后端受影响组、全量 Vitest、全项目 vue-tsc、Vite 构建及仅在全量遇到的已知失败对照留至最终候选。按当前实现树，待执行的 8 个后端组共有 445 个去重方法选择器，理论展开后计数以 TRX 为准。[待执行方法范围](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/scope.json>)。首轮只执行定向，先前尝试保留各次 run.json，逐次来源、计数、TRX 路径、摘要及诊断状态汇入 [运行索引](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/run-index.json>)。

TC018 首轮与指定主线同位置同错误，登记 PRE_EXISTING。主线对照 Failed，TRX SHA-256 为 `78bb16679e77f3c27c2a030de532c7e21728be62c44079c8e0a58636c691650d`。 [TC018 主线对照](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/baseline-tc018-control/results.trx>)。

## 首轮定向测试与原验收

| 执行 | 总数 | 通过 | 失败 | 跳过 | TRX 原件及 SHA-256 |
| --- | ---: | ---: | ---: | ---: | --- |
| dev-contract-boundaries（d4b03fbbe） | 6 | 4 | 2 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/dev-contract-boundaries/results.trx>) `15462d98c302d7130285619476cd7ba3719c94d57715e931fbb9ee578a817810` |
| checkpoint-native（d4b03fbbe） | 7 | 7 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/checkpoint-native/results.trx>) `e33bfcc914c816502f05152d8563285a6ed49fdb4437e56c37df3279629bbbdc` |
| fix-http（6f82cae58） | 1 | 0 | 1 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/fix-http/results.trx>) `3337be7714c6acba723894d8db879b6bcb7b12cccee78a6d75a7a65ed3da92ce` |
| fix-native（6f82cae58） | 15 | 14 | 1 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/fix-native/results.trx>) `a7db89bfe4936d5f6dc37ae8925585205224f1b453f06c442e5f3dd5a7d66ca3` |

| 完整用例名 | 结果 | 运行 |
| --- | --- | --- |
| `Wp0512_large_two_operation_tool_check_preserves_OA_limit_and_has_no_frozen_effects` | 通过 | dev-contract-boundaries |
| `Wp0512_release_HTTP_requires_exact_inputs_and_recovers_accepted_dispatch_without_a_permit` | 通过 | fix-native |
| `EngineeringBaseline_actual_Program_HTTP_freeze_closed_body_CSRF_reads_and_original_cancellation` | 失败，System.Threading.Tasks.TaskCanceledException : The request was canceled due to the configured HttpClient.Timeout of 15 seconds elapsing. ---- System.TimeoutException : Th | fix-http |
| `Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits` | 通过 | fix-native |
| `Wp0512_internal_review_freeze_preserves_every_occurrence_and_recovers_original_after_retry` | 失败，CP6.Core.Services.Erp.OrderPriceCorrectionException : ITERATION_REVIEW_OA_SNAPSHOT_TOO_LARGE | dev-contract-boundaries |
| `Wp0512_retry_final_revocation_cancel_and_lost_response_arbitrate_original_write_set` | 通过 | fix-native |
| `EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery` | 通过 | fix-native |
| `EngineeringBaseline_output_binding_mapping_preserves_native_manifest_and_complete_relation_without_claiming_internal_freeze` | 通过 | fix-native |
| `EngineeringBaseline_withdrawn_technical_source_rejects_new_freeze_and_leaves_no_original_effect` | 通过 | fix-native |
| `EngineeringBaseline_original_disclosure_enforces_actual_actor_tenant_scope_and_every_native_source_read` | 通过 | fix-native |
| `EngineeringBaseline_unapplied_review_and_wrong_technical_review_bindings_are_rejected_without_partial_baseline` | 通过 | fix-native |
| `EngineeringBaseline_missing_member_intent_and_final_professional_revocation_roll_back_every_effect` | 通过 | fix-native |
| `EngineeringBaseline_two_connections_unique_candidate_and_cancellation_vs_commit_have_one_durable_outcome` | 通过 | fix-native |
| `Wp0511_repeated_authority_joins_once_and_runs_each_source_final_check` | 通过 | fix-native |
| `EngineeringBaseline_department_freeze_and_original_recovery_require_current_parent_mapping(type: 2)` | 通过 | fix-native |
| `EngineeringBaseline_department_freeze_and_original_recovery_require_current_parent_mapping(type: 3)` | 通过 | fix-native |
| `EngineeringBaseline_department_freeze_and_original_recovery_require_current_parent_mapping(type: 4)` | 通过 | fix-native |
| `EngineeringRebase_TC018_two_engineers_recover_an_occurrence_conflict_and_adopt_the_newer_frozen_baseline` | 失败，System.Threading.Tasks.TaskCanceledException : The request was canceled due to the configured HttpClient.Timeout of 15 seconds elapsing. ---- System.TimeoutException : Th | fix-native |

### 首轮派工卡正反验收与不变量

| 可观察结果 | 原入口、测试结果及缺口 |
| --- | --- |
| 冻结响应丢失可按原键取回同一 Baseline 和原清单 | `Wp0512_retry_final_revocation_cancel_and_lost_response_arbitrate_original_write_set`（fix-native，通过）。采购成品在来源撤回后保留已提交原结果。 |
| 原 manifest 与独立多输出绑定均可逐字复验 | `EngineeringBaseline_output_binding_mapping_preserves_native_manifest_and_complete_relation_without_claiming_internal_freeze`（fix-native，通过）核对封闭映射。`Wp0512_internal_review_freeze_preserves_every_occurrence_and_recovers_original_after_retry`（dev-contract-boundaries，失败）在真实送审时遇大小门，后续真实绑定和故障注入尚未执行。 |
| 受测基线可在验证前冻结，评审、用途和采用各轴独立 | `EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery`（fix-native，通过）；`Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits`（fix-native，通过）。采购成品路径实际冻结、前滚读回及用途委托分域观察。 |
| 来源漂移、撤权或评审错配时零写入 | `EngineeringBaseline_withdrawn_technical_source_rejects_new_freeze_and_leaves_no_original_effect`（fix-native，通过）、`EngineeringBaseline_unapplied_review_and_wrong_technical_review_bindings_are_rejected_without_partial_baseline`（fix-native，通过）、`EngineeringBaseline_missing_member_intent_and_final_professional_revocation_roll_back_every_effect`（fix-native，通过）。 |
| 输出发生位置完整性 | `Wp0512_large_two_operation_tool_check_preserves_OA_limit_and_has_no_frozen_effects`（dev-contract-boundaries，通过）观察到原技术检查合格且超限拒绝产生零基线。双输出冻结阶段独立绑定不一致的数据库回滚仍待越过上游送审门。 |
| 同候选并发、取消竞争及丢响应 | `EngineeringBaseline_two_connections_unique_candidate_and_cancellation_vs_commit_have_one_durable_outcome`（fix-native，通过）及冻结 40001／末端撤权组合，检查原操作、基线、成员与结果意图。 |
| 无 REL 许可拒绝工单，历史不可补造 | `Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits`（fix-native，通过）。新旧工单创建入口均拒绝，工单与库存写集为空。以非属主业务登录验证旧基线原件、新增权限及原键三类写入口的 40001 重试。 |
| 每个披露对象和专业来源读权 | `EngineeringBaseline_original_disclosure_enforces_actual_actor_tenant_scope_and_every_native_source_read`（fix-native，通过）。页面测试核对历史迭代、权限变更、确定拒绝和迟到私有响应。 |
| 正式 HTTP、CSRF、封闭委托及原操作恢复 | `Wp0512_release_HTTP_requires_exact_inputs_and_recovers_accepted_dispatch_without_a_permit`（fix-native，通过）。原冻结 HTTP 用例的单独主线比较见前表。 |

## 原始目录、跨卡交接及必需修订

核对原 ENG 主册、12 项 FB01 和原工作簿全部 38 张表。工作簿 SHA-256 为 `2b437f06188f83b105cd293a8c1c5fb92ffec2c0977529b9b240d8069509ba10`，102 项 ENG AC/TC 保留「受入・テスト」坐标，FB01 逐项核对主册。原编号共 114 项，当轮模拟通过 17 项，沿用以前模拟证据 2 项，本轮未覆盖完整原场景 95 项。下表按完整原场景判定。每一项建议新补充卡只指明实际缺口及建议 Owner，本卡保留原编号和原状态台账。

| 原编号 | 原观察点与工作簿单元格 | 结果、依据及接续 |
| --- | --- | --- |
| AC-ENG-REV-01-001 | 统一产品身份与技术修订（B9） | 未完成。尚缺完整原场景记录「建立技术修订R-B，ProductId保持P100，产生独立RevisionId及来源关系，拒绝并显示产品解析责任方；不创建虚拟产品」。建议新补充卡（Main 工程修订与产品身份）。原动作覆盖 P100 已解析与未解析两条路径。获准 ECO 只涉及改型工程工作，不能承接首次独立修订、页面解析责任方和虚拟产品零写入。 |
| AC-ENG-REV-01-002 | 新品与改型的来源谱系（B17） | 未完成。尚缺完整原场景记录「建立新品工作稿并说明来源，ParentBaselineId为空且有明确原因；允许继续设计，拒绝派生，不用BASELINE-0补空」。接续 WP05-26 的获准改型工作，持真实产品、父基线及批准范围交 ENG，核缺父或自指的拒绝。首次新品空父、原因与继续设计另见 TC-ENG-REV-01-003，该出口仍待专门取证。 |
| AC-ENG-REV-01-003 | 修订、配置、草稿历史分离（B25） | 未完成。尚缺完整原场景记录「分别保存C1和C2工作快照，配置内容和版本可分别追溯，拒绝越界字段，不改变修订身份」。接续 WP05-39。 |
| AC-ENG-REV-01-004 | 按职责装配精确组成清单（B33） | 未完成。尚缺完整原场景记录「加入候选组成清单，分别保存准确版本与Owner，保留来源迭代，拒绝不能精确解析的引用」。接续 WP05-21 的 H41 冻结请求及真实回执，以来源迭代回读候选；WP05-17 按基线核包成员的原 Owner 与准确版本，分别对照 BOM3、Route2、Doc5 及不可解析项。 |
| AC-ENG-REV-01-005 | 重复物料与发生位置（B41） | `NOT_RUN`。尚缺完整原场景记录「形成组成清单并比较，保留两个位置，各自数量/关联完整，完整性校验发现丢位置并阻塞冻结」。接续 WP05-39 按 occurrence 对照同一螺钉在 A、B 两处的组合与单位量，WP05-21 以 H41 观察漏项时的冻结结果。 原内部制造大候选的跨评审前置保留建议新补充卡（Main ITER/OA 大原件准确引用／分包协议）。 |
| AC-ENG-REV-01-006 | 配置适用性与例外（B49） | 未完成。尚缺完整原场景记录「按适用策略检查，BOM/Route显示NOT_APPLICABLE并保存规则版本，后端拒绝不合法的适用性绕过」。建议新补充卡（Main 工程源检查与品类政策）。应在同一验收记录对照采购成品策略版与自制品缺工艺拒绝。配置替代规则按供需匹配，用途许可按 Purpose 裁决，两者均不拥有 BOM／Route 技术适用性。 |
| AC-ENG-REV-01-007 | 不可变文件证据引用（B57） | 未完成。尚缺完整原场景记录「预检并冻结包含D5的基线，保存D5精确身份；URL变化不改变基线，检测哈希不符，拒绝冻结或标记冻结后的证据不可用」。接续 WP05-17。 |
| AC-ENG-REV-01-008 | 预检与最终检查分离（B65） | SIMULATED 通过。`EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery`（fix-native）、`EngineeringBaseline_withdrawn_technical_source_rejects_new_freeze_and_leaves_no_original_effect`（fix-native）、`EngineeringBaseline_missing_member_intent_and_final_professional_revocation_roll_back_every_effect`（fix-native）。 |
| AC-ENG-REV-01-009 | 三方差异与显式重定基线（B73） | 未完成。尚缺完整原场景记录「审查差异并选择保留A，保存保留理由与适用性核验，CAS拒绝后保存冲突清单，不最后写入者获胜」。建议新补充卡（Main 工程修订三方重定基线）。已有改型卡处理批准范围与义务版本，未包含技术候选保留 BL-A 的理由、适用性核验及 CAS 后的冲突清单。 |
| AC-ENG-REV-01-010 | 送审包绑定技术内容（B81） | 未完成。尚缺完整原场景记录「提交技术评审，固定C7/manifestDigest及本轮评审包，拒绝旧轮次资格，不冻结C8」。接续 WP05-21。以其真实 H41 请求分别提交已通过的 C7 和持旧回执的 C8，核原轮次、双摘要及 ENG 原键结果，记录 C8 的零冻结。 |
| AC-ENG-REV-01-011 | 评审决定及撤回（B89） | 未完成。尚缺完整原场景记录「应用决定，只应用一次，返回同一结果，记为STALE_DECISION且不得解锁新内容」。接续 WP05-21。 |
| AC-ENG-REV-01-012 | 验证前允许冻结受测基线（B97） | SIMULATED 通过。`EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery`（fix-native）、`Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits`（fix-native）。 |
| AC-ENG-REV-01-013 | 一致快照与防检查后变化（B105） | 未完成。尚缺完整原场景记录「预留引用并在提交前复核证明，清单来自同一声明视图，可逐项复核，DEPENDENCY_UNPINNABLE，不写成功基线」。建议新补充卡（Main 工程源检查与冻结）。该条要求两个可预留来源在同一声明视图下可复验，并要求仅支持 latest 的提供者触发 DEPENDENCY_UNPINNABLE。H41 与下游发放卡均不提供此类源适配器或预留协议。 |
| AC-ENG-REV-01-014 | 持久冻结回执与部分失败（B113） | 未完成。尚缺完整原场景记录「ITER查询原键后重试，返回原BaselineId/摘要，整体回滚或操作仍Pending；不可Accepted且清单残缺」。接续 WP05-21。 |
| AC-ENG-REV-01-015 | 业务幂等与来源唯一性（B121） | 未完成。尚缺完整原场景记录「并发冻结，最多一份有效冻结身份，其他回原身份或明确冲突，409 KEY_PAYLOAD_CONFLICT，不写第二基线」。接续 WP05-21 的 H41 原请求恢复。发送两把键冻结同一准确候选，再以其中的原键改 BOM 版本，联合读取 ENG 的唯一基线、原结果及实际 409 码，对照原合同 KEY_PAYLOAD_CONFLICT。 |
| AC-ENG-REV-01-016 | 内容摘要协议与可验证清单（B129） | 未完成。尚缺完整原场景记录「按CD-ENG-01规范化，技术摘要一致；角色/请求时间不入技术清单，摘要必须变化且旧评审不能复用为新内容通过」。建议新补充卡（Main 工程清单协议）。真实 Plan 可固定双摘要，但没有未完成卡负责 CD-ENG-01 规范化、键序等价与角色／请求时间排除；组成变动的 H41 交接另见 TC-ENG-REV-01-032。 |
| AC-ENG-REV-01-017 | 冻结后技术内容不可修改（B137） | 未完成。尚缺完整原场景记录「创建修订B候选，BL-A及其引用仍可查看，拒绝；管理员权限不等于可改历史」。接续 WP05-41。 |
| AC-ENG-REV-01-018 | 真实冻结回执应用到ITER（B145） | 未完成。尚缺完整原场景记录「ITER消费回执，该请求关联正确基线且只应用一次，隔离CONTEXT_MISMATCH，原请求仍待确认」。接续 WP05-21。 |
| AC-ENG-REV-01-019 | 精确基线解析与反latest（B153） | 未完成。尚缺完整原场景记录「请求技术清单，返回BL-A精确内容而不是新版BL-B，拒绝自动选择；UI提示人工/策略选择入口」。接续 WP05-32。 |
| AC-ENG-REV-01-020 | 验证证据与受测版本关联（B161） | 未完成。尚缺完整原场景记录「查看两版验证覆盖，B标待影响评估/复测，A保持原证据，拒绝或检测缺少复用评价」。接续 WP05-22、WP05-24。 |
| AC-ENG-REV-01-021 | 发布委托与唯一Owner（B169） | 未完成。尚缺完整原场景记录「分别交PLM-REL，保留两个发布操作的独立资格/回执，禁止自动发布，库存/WO不变」。接续 WP05-32、WP05-42。 |
| AC-ENG-REV-01-022 | 用途范围与工程约束相交（B177） | 未完成。尚缺完整原场景记录「解析A的试制执行条件，只读返回相关限制及真实授权引用，由执行Owner拒绝越范围，本册不扩范围补通过」。接续 WP05-32、WP05-33。 |
| AC-ENG-REV-01-023 | Where-used引用与水位（B185） | 未完成。尚缺完整原场景记录「反查BL-A使用，按Owner列出对象行与水位，显示UNKNOWN/不完整，禁止宣称0引用」。接续 WP05-25。 |
| AC-ENG-REV-01-024 | 工程变更与并行方案冲突（B193） | 未完成。尚缺完整原场景记录「比较并建立合并候选，保留两来源及合并决定，重新送审，拒绝并提示基线已漂移」。接续 WP05-25、WP05-26。 |
| AC-ENG-REV-01-025 | 冻结取消与迟到成功（B201） | SIMULATED 通过。`EngineeringBaseline_two_connections_unique_candidate_and_cancellation_vs_commit_have_one_durable_outcome`（fix-native）、`Wp0512_retry_final_revocation_cancel_and_lost_response_arbitrate_original_write_set`（fix-native）。 |
| AC-ENG-REV-01-026 | 来源证据失效与修复（B209） | 未完成。尚缺完整原场景记录「恢复原哈希文件并复核，原基线不重编，修复审计可查，拒绝恢复成功，需新技术版本」。接续 WP05-17。 |
| AC-ENG-REV-01-027 | 历史工程资料接续（B217） | 未完成。尚缺完整原场景记录「登记LegacyReference设计路径，显示证据不足与已知引用，明确禁止，需要逐类映射与批准」。接续 WP05-41。 |
| AC-ENG-REV-01-028 | 服务端权限与可见范围（B225） | 未完成。尚缺完整原场景记录「下载授权清单，只含授权内容和水位，404或项目约定不泄露响应，无内容写入」。接续 WP05-17。 |
| AC-ENG-REV-01-029 | 受控导出与证据留存（B233） | 未完成。尚缺完整原场景记录「导出结构清单，版本/来源/水位完整，敏感列按权限处理，作为字面文本输出，不在Excel执行」。接续 WP05-17。 |
| AC-ENG-REV-01-030 | 技术停用及历史支持（B241） | 未完成。尚缺完整原场景记录「分别解析新销售与旧支持，返回各自限制和来源决定，禁止，历史可追溯仍成立」。接续 WP05-40、WP05-41。 |
| AC-ENG-REV-01-031 | 可解释状态与失败恢复（B249） | 未完成。尚缺完整原场景记录「查看工作台及P05，FROZEN与发布待处理分别显示，检查/验收拒绝此呈现」。接续 WP05-32。 |
| AC-ENG-REV-01-032 | 跨册一致性与留痕（B257） | 未完成。尚缺完整原场景记录「按跨册对照完善合同，明确ReviewPackageDigest/TechnicalManifestDigest，版本化适配，返回合同不明确/待定，不自动放行」。接续 WP05-21。 |
| TC-ENG-REV-01-001 | 统一产品身份与技术修订，正常/预期路径（B268） | 未完成。尚缺完整原场景记录「建立技术修订R-B，ProductId保持P100，产生独立RevisionId及来源关系」。建议新补充卡（Main 工程修订与产品身份）。原动作在无 ECO 前提下从 P100 建立 R-B，核同 ProductId、独立 RevisionId 与来源。未完成的 ECO 卡交付已批准工程义务，不覆盖该首次建档。 |
| TC-ENG-REV-01-002 | 统一产品身份与技术修订，异常/边界路径（B276） | 未完成。尚缺完整原场景记录「产品尚未解析时直接冻结，拒绝并显示产品解析责任方；不创建虚拟产品」。建议新补充卡（Main 工程修订、产品身份与冻结）。须从未解析产品的草稿直接请求冻结，观测解析责任方及零虚拟产品。下游 H41 和用途许可均使用已具备准确身份的候选。 |
| TC-ENG-REV-01-003 | 新品与改型的来源谱系，正常/预期路径（B284） | 未完成。尚缺完整原场景记录「建立新品工作稿并说明来源，ParentBaselineId为空且有明确原因；允许继续设计」。建议新补充卡（Main 工程修订）。须从无历史基线的新产品起草，读回空父基线、明确原因并继续设计。ECO 改型与 ITER 评价后继均有前案，不覆盖首次工程稿。 |
| TC-ENG-REV-01-004 | 新品与改型的来源谱系，异常/边界路径（B292） | 未完成。尚缺完整原场景记录「改型不带父基线或提供自身为父，拒绝派生，不用BASELINE-0补空」。接续 WP05-26 的真实批准 ECO 工程工作委托，协同 ENG 用同一改型命令分别缺父或自指，读回拒绝及零派生，核对批准范围和实际接收。 |
| TC-ENG-REV-01-005 | 修订、配置、草稿历史分离，正常/预期路径（B300） | 未完成。尚缺完整原场景记录「分别保存C1和C2工作快照，配置内容和版本可分别追溯」。接续 WP05-39。 |
| TC-ENG-REV-01-006 | 修订、配置、草稿历史分离，异常/边界路径（B308） | 未完成。尚缺完整原场景记录「客户端把数据库ETag写入RevisionCode，拒绝越界字段，不改变修订身份」。接续 WP05-39。 |
| TC-ENG-REV-01-007 | 按职责装配精确组成清单，正常/预期路径（B316） | 未完成。尚缺完整原场景记录「加入候选组成清单，分别保存准确版本与Owner，保留来源迭代」。接续 WP05-21 在 H41 上读回来源迭代及候选，WP05-17 按准确基线逐成员核技术包，对照编制时 BOM3、Route2、Doc5 的原 Owner／版本。 |
| TC-ENG-REV-01-008 | 按职责装配精确组成清单，异常/边界路径（B324） | 未完成。尚缺完整原场景记录「提交latest或只有标题/文件名，拒绝不能精确解析的引用」。接续 WP05-17 核完整成员及准确 Owner 引用。以 latest、标题或文件名代替受控版，回查源候选装配和发放两端的拒绝或缺项。 |
| TC-ENG-REV-01-009 | 重复物料与发生位置，正常/预期路径（B332） | `NOT_RUN`。尚缺完整原场景记录「形成组成清单并比较，保留两个位置，各自数量/关联完整」。接续 WP05-39，按 occurrence、完整供给组合与每需求单位消耗核对 A、B 的各自用量和关联。 原内部制造大候选的跨评审前置保留建议新补充卡（Main ITER/OA 大原件准确引用／分包协议）。 |
| TC-ENG-REV-01-010 | 重复物料与发生位置，异常/边界路径（B340） | `NOT_RUN`。尚缺完整原场景记录「以物料代码分组后只提交一项，完整性校验发现丢位置并阻塞冻结」。接续 WP05-39 核供给组合的完整发生位置，WP05-21 以缺位置的 H41 请求联验拒绝及原键，检查零基线。 原内部制造大候选的跨评审前置保留建议新补充卡（Main ITER/OA 大原件准确引用／分包协议）。 |
| TC-ENG-REV-01-011 | 配置适用性与例外，正常/预期路径（B348） | 未完成。尚缺完整原场景记录「按适用策略检查，BOM/Route显示NOT_APPLICABLE并保存规则版本」。建议新补充卡（Main 工程源检查与品类政策）。采购例外有原源检查，仍须按 BOM 和 Route 两行核页面显示与所存规则版。配置替代规则处理 Required／Provided，正式用途卡处理许可，均不维护这两行。 |
| TC-ENG-REV-01-012 | 配置适用性与例外，异常/边界路径（B356） | `NOT_RUN`。尚缺完整原场景记录「自制品无工艺但勾不适用，后端拒绝不合法的适用性绕过」。建议新补充卡（Main 工程源检查与品类政策）。用自制品缺工艺、人工勾不适用核最终冻结否决。关系检查、正式用途与替代匹配不能充任技术适用性 Owner。 原内部制造大候选的跨评审前置保留建议新补充卡（Main ITER/OA 大原件准确引用／分包协议）。 |
| TC-ENG-REV-01-013 | 不可变文件证据引用，正常/预期路径（B364） | 未完成。尚缺完整原场景记录「预检并冻结包含D5的基线，保存D5精确身份；URL变化不改变基线」。接续 WP05-17。 |
| TC-ENG-REV-01-014 | 不可变文件证据引用，异常/边界路径（B372） | 未完成。尚缺完整原场景记录「文件地址同名但字节已被替换，检测哈希不符，拒绝冻结或标记冻结后的证据不可用」。接续 WP05-17。 |
| TC-ENG-REV-01-015 | 预检与最终检查分离，正常/预期路径（B380） | SIMULATED 通过。`EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery`（fix-native）。 |
| TC-ENG-REV-01-016 | 预检与最终检查分离，异常/边界路径（B388） | SIMULATED 通过。`EngineeringBaseline_missing_member_intent_and_final_professional_revocation_roll_back_every_effect`（fix-native）、`EngineeringBaseline_withdrawn_technical_source_rejects_new_freeze_and_leaves_no_original_effect`（fix-native）。 |
| TC-ENG-REV-01-017 | 三方差异与显式重定基线，正常/预期路径（B396） | 未完成。尚缺完整原场景记录「审查差异并选择保留A，保存保留理由与适用性核验」。建议新补充卡（Main 工程修订三方重定基线）。保留 BL-A 的工程差异选择、理由和适用性须从同一重定命令回读；既有 ECO 义务修订与迭代结果评价都不写该决定。 |
| TC-ENG-REV-01-018 | 三方差异与显式重定基线，异常／边界路径（B404） | 沿用 WP05-11 已合并交付的 SIMULATED 原件。双工程人员同位置冲突的既有原件见 WP05-11 的 TC-018。TC018 首轮与指定主线同位置同错误，登记 PRE_EXISTING。主线对照 Failed，TRX SHA-256 为 `78bb16679e77f3c27c2a030de532c7e21728be62c44079c8e0a58636c691650d`。 |
| TC-ENG-REV-01-019 | 送审包绑定技术内容，正常/预期路径（B412） | SIMULATED 通过。`EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery`（fix-native）、`EngineeringBaseline_unapplied_review_and_wrong_technical_review_bindings_are_rejected_without_partial_baseline`（fix-native）。 |
| TC-ENG-REV-01-020 | 送审包绑定技术内容，异常/边界路径（B420） | 未完成。尚缺完整原场景记录「候选改成C8仍使用C7通过回执，拒绝旧轮次资格，不冻结C8」。接续 WP05-21，以其 H41 请求把 C7 的已应用评审用于 C8，核 ENG 拒绝、不生成 C8 基线和原请求可查。 |
| TC-ENG-REV-01-021 | 评审决定及撤回，正常/预期路径（B428） | 未完成。尚缺完整原场景记录「应用决定，只应用一次，返回同一结果」。接续 WP05-21。 |
| TC-ENG-REV-01-022 | 评审决定及撤回，异常/边界路径（B436） | 未完成。尚缺完整原场景记录「已撤回轮次迟到的通过，记为STALE_DECISION且不得解锁新内容」。接续 WP05-21。 |
| TC-ENG-REV-01-023 | 验证前允许冻结受测基线，正常/预期路径（B444） | SIMULATED 通过。`EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery`（fix-native）、`Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits`（fix-native）。 |
| TC-ENG-REV-01-024 | 验证前允许冻结受测基线，异常/边界路径（B452） | SIMULATED 通过。`EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery`（fix-native）、`Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits`（fix-native）。 |
| TC-ENG-REV-01-025 | 一致快照与防检查后变化，正常/预期路径（B460） | SIMULATED 通过。`EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery`（fix-native）、`EngineeringBaseline_missing_member_intent_and_final_professional_revocation_roll_back_every_effect`（fix-native）。 |
| TC-ENG-REV-01-026 | 一致快照与防检查后变化，异常/边界路径（B468） | 未完成。尚缺完整原场景记录「源仅返回可变latest且无快照能力，DEPENDENCY_UNPINNABLE，不写成功基线」。建议新补充卡（Main 工程源检查与冻结）。场景需要实际只返回 latest 的来源及 DEPENDENCY_UNPINNABLE；下游缺成员或未知 H41 仅观察结果，均无法替代该源合同。 |
| TC-ENG-REV-01-027 | 持久冻结回执与部分失败，正常/预期路径（B476） | 未完成。尚缺完整原场景记录「ITER查询原键后重试，返回原BaselineId/摘要」。接续 WP05-21。 |
| TC-ENG-REV-01-028 | 持久冻结回执与部分失败，异常/边界路径（B484） | SIMULATED 通过。`EngineeringBaseline_missing_member_intent_and_final_professional_revocation_roll_back_every_effect`（fix-native）。 |
| TC-ENG-REV-01-029 | 业务幂等与来源唯一性，正常/预期路径（B492） | SIMULATED 通过。`EngineeringBaseline_two_connections_unique_candidate_and_cancellation_vs_commit_have_one_durable_outcome`（fix-native）。 |
| TC-ENG-REV-01-030 | 业务幂等与来源唯一性，异常/边界路径（B500） | 未完成。尚缺完整原场景记录「相同Key改BOM版本，409 KEY_PAYLOAD_CONFLICT，不写第二基线」。接续 WP05-21，在真实 H41 重排／恢复时复用原键改 BOM 版本，核 ENG 409 的协议码、原回执和基线唯一；已有同键仅改理由的用例不覆盖该载荷。 |
| TC-ENG-REV-01-031 | 内容摘要协议与可验证清单，正常/预期路径（B508） | 未完成。尚缺完整原场景记录「按CD-ENG-01规范化，技术摘要一致；角色/请求时间不入技术清单」。建议新补充卡（Main 工程清单协议）。需输入键序不同且角色／请求时间不同的技术原文，独立按 CD-ENG-01 复算。后续 Plan 与发放卡固定提供的摘要，均不实现该规范化。 |
| TC-ENG-REV-01-032 | 内容摘要协议与可验证清单，异常/边界路径（B516） | `NOT_RUN`。尚缺完整原场景记录「组成修订或发生位置变化，摘要必须变化且旧评审不能复用为新内容通过」。接续 WP05-21 在发生位置或组成修订变更后检查旧评审对新 H41 请求的拒绝，WP05-22 对照受测 Plan 固定的工程候选及双摘要。 原内部制造大候选的跨评审前置保留建议新补充卡（Main ITER/OA 大原件准确引用／分包协议）。 |
| TC-ENG-REV-01-033 | 冻结后技术内容不可修改，正常/预期路径（B524） | 未完成。尚缺完整原场景记录「创建修订B候选，BL-A及其引用仍可查看」。接续 WP08-03、WP05-41。 |
| TC-ENG-REV-01-034 | 冻结后技术内容不可修改，异常/边界路径（B532） | 未完成。尚缺完整原场景记录「管理员尝试PATCH BL-A组成，拒绝；管理员权限不等于可改历史」。接续 WP08-03、WP05-41。 |
| TC-ENG-REV-01-035 | 真实冻结回执应用到ITER，正常/预期路径（B540） | 未完成。尚缺完整原场景记录「ITER消费回执，该请求关联正确基线且只应用一次」。接续 WP05-21。 |
| TC-ENG-REV-01-036 | 真实冻结回执应用到ITER，异常/边界路径（B548） | 未完成。尚缺完整原场景记录「另一候选的成功回执误投，隔离CONTEXT_MISMATCH，原请求仍待确认」。接续 WP05-21。 |
| TC-ENG-REV-01-037 | 精确基线解析与反latest，正常/预期路径（B556） | 未完成。尚缺完整原场景记录「请求技术清单，返回BL-A精确内容而不是新版BL-B」。接续 WP05-32。 |
| TC-ENG-REV-01-038 | 精确基线解析与反latest，异常/边界路径（B564） | 未完成。尚缺完整原场景记录「空BaselineId仅要求latest，拒绝自动选择；UI提示人工/策略选择入口」。接续 WP05-32。 |
| TC-ENG-REV-01-039 | 验证证据与受测版本关联，正常/预期路径（B572） | 未完成。尚缺完整原场景记录「查看两版验证覆盖，B标待影响评估/复测，A保持原证据」。接续 WP05-22、WP05-24。 |
| TC-ENG-REV-01-040 | 验证证据与受测版本关联，异常/边界路径（B580） | 未完成。尚缺完整原场景记录「复制A的Passed标志给B，拒绝或检测缺少复用评价」。接续 WP05-22、WP05-24。 |
| TC-ENG-REV-01-041 | 发布委托与唯一Owner，正常/预期路径（B588） | 未完成。尚缺完整原场景记录「分别交PLM-REL，保留两个发布操作的独立资格/回执」。接续 WP05-32、WP05-42。 |
| TC-ENG-REV-01-042 | 发布委托与唯一Owner，异常/边界路径（B596） | SIMULATED 通过。`Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits`（fix-native）。 |
| TC-ENG-REV-01-043 | 用途范围与工程约束相交，正常/预期路径（B604） | 未完成。尚缺完整原场景记录「解析A的试制执行条件，只读返回相关限制及真实授权引用」。接续 WP05-32、WP05-33。 |
| TC-ENG-REV-01-044 | 用途范围与工程约束相交，异常/边界路径（B612） | 未完成。尚缺完整原场景记录「Site B或普通量产引用试制授权，由执行Owner拒绝越范围，本册不扩范围补通过」。接续 WP05-32、WP05-33。 |
| TC-ENG-REV-01-045 | Where-used引用与水位，正常/预期路径（B620） | 未完成。尚缺完整原场景记录「反查BL-A使用，按Owner列出对象行与水位」。接续 WP05-25。 |
| TC-ENG-REV-01-046 | Where-used引用与水位，异常/边界路径（B628） | 未完成。尚缺完整原场景记录「某源超时返回空列表，显示UNKNOWN/不完整，禁止宣称0引用」。接续 WP05-25。 |
| TC-ENG-REV-01-047 | 工程变更与并行方案冲突，正常/预期路径（B636） | 未完成。尚缺完整原场景记录「比较并建立合并候选，保留两来源及合并决定，重新送审」。接续 WP05-25、WP05-26。 |
| TC-ENG-REV-01-048 | 工程变更与并行方案冲突，异常/边界路径（B644） | 未完成。尚缺完整原场景记录「ECO2后写覆盖ECO1已冻结基线，拒绝并提示基线已漂移」。接续 WP05-25、WP05-26。 |
| TC-ENG-REV-01-049 | 冻结取消与迟到成功，正常/预期路径（B652） | SIMULATED 通过。`EngineeringBaseline_two_connections_unique_candidate_and_cancellation_vs_commit_have_one_durable_outcome`（fix-native）、`Wp0512_retry_final_revocation_cancel_and_lost_response_arbitrate_original_write_set`（fix-native）。 |
| TC-ENG-REV-01-050 | 冻结取消与迟到成功，异常/边界路径（B660） | SIMULATED 通过。`Wp0512_retry_final_revocation_cancel_and_lost_response_arbitrate_original_write_set`（fix-native）。页面定向用例 preserves unknown state and reuses a durable cancellation key when its response is lost 验证用户端仍保留未知原键。 |
| TC-ENG-REV-01-051 | 来源证据失效与修复，正常/预期路径（B668） | 未完成。尚缺完整原场景记录「恢复原哈希文件并复核，原基线不重编，修复审计可查」。接续 WP05-17。 |
| TC-ENG-REV-01-052 | 来源证据失效与修复，异常/边界路径（B676） | 未完成。尚缺完整原场景记录「用不同内容文件覆盖旧URL，拒绝恢复成功，需新技术版本」。接续 WP05-17。 |
| TC-ENG-REV-01-053 | 历史工程资料接续，正常/预期路径（B684） | 未完成。尚缺完整原场景记录「登记LegacyReference设计路径，显示证据不足与已知引用」。接续 WP05-41。 |
| TC-ENG-REV-01-054 | 历史工程资料接续，异常/边界路径（B692） | 未完成。尚缺完整原场景记录「批量把所有旧资料标FROZEN/RELEASED，明确禁止，需要逐类映射与批准」。接续 WP05-41。 |
| TC-ENG-REV-01-055 | 服务端权限与可见范围，正常/预期路径（B700） | 未完成。尚缺完整原场景记录「下载授权清单，只含授权内容和水位」。接续 WP05-17。 |
| TC-ENG-REV-01-056 | 服务端权限与可见范围，异常/边界路径（B708） | 未完成。尚缺完整原场景记录「猜测另租户BaselineId/回执Key，404或项目约定不泄露响应，无内容写入」。接续 WP05-21 的真实 H41 原请求查询及 WP14-08 的跨域授权专项。以另租户猜测真实 BaselineId／回执键并核响应不泄露及无写入。 |
| TC-ENG-REV-01-057 | 受控导出与证据留存，正常/预期路径（B716） | 未完成。尚缺完整原场景记录「导出结构清单，版本/来源/水位完整，敏感列按权限处理」。接续 WP05-17。 |
| TC-ENG-REV-01-058 | 受控导出与证据留存，异常/边界路径（B724） | 未完成。尚缺完整原场景记录「单元值以=HYPERLINK开头，作为字面文本输出，不在Excel执行」。接续 WP05-17。 |
| TC-ENG-REV-01-059 | 技术停用及历史支持，正常/预期路径（B732） | 未完成。尚缺完整原场景记录「分别解析新销售与旧支持，返回各自限制和来源决定」。接续 WP05-40、WP05-41。 |
| TC-ENG-REV-01-060 | 技术停用及历史支持，异常/边界路径（B740） | 未完成。尚缺完整原场景记录「把旧基线从查询和引用中删除，禁止，历史可追溯仍成立」。接续 WP05-40、WP05-41。 |
| TC-ENG-REV-01-061 | 可解释状态与失败恢复，正常/预期路径（B748） | 未完成。尚缺完整原场景记录「查看工作台及P05，FROZEN与发布待处理分别显示」。接续 WP05-32。 |
| TC-ENG-REV-01-062 | 可解释状态与失败恢复，异常/边界路径（B756） | 未完成。尚缺完整原场景记录「用一个总状态绿色覆盖所有阶段，检查/验收拒绝此呈现」。接续 WP05-32。 |
| TC-ENG-REV-01-063 | 跨册一致性与留痕，正常/预期路径（B764） | 未完成。尚缺完整原场景记录「按跨册对照完善合同，明确ReviewPackageDigest/TechnicalManifestDigest，版本化适配」。接续 WP05-21。 |
| TC-ENG-REV-01-064 | 跨册一致性与留痕，异常/边界路径（B772） | 未完成。尚缺完整原场景记录「不标语义就把旧digest与技术hash比较，返回合同不明确/待定，不自动放行」。接续 WP05-21。 |
| TC-ENG-REV-01-065 | 业务幂等与来源唯一性，并发两笔真实冻结。（B780） | SIMULATED 通过。`EngineeringBaseline_two_connections_unique_candidate_and_cancellation_vs_commit_have_one_durable_outcome`（fix-native）。 |
| TC-ENG-REV-01-066 | 一致快照与防检查后变化，在最终检查与冻结提交间改变原生来源。（B788） | 未完成。尚缺完整原场景记录「冻结提交与资格撤销竞争，按确定的水位/仲裁协议拒绝或保留已成立基线与后续限制；禁止宣称无条件跨库原子」。接续 WP14-08 的跨域撤权与恢复专项。用两个真实 Owner 的水位记录冻结决定点与撤销先后，按实际同库／跨域合同复查原键和后续限制。 |
| TC-ENG-REV-01-067 | 持久冻结回执与部分失败，清理技术 Inbox 后重放长期业务回执。（B796） | 未完成。尚缺完整原场景记录「重放同一冻结来源，不产生第二基线；查询原业务身份或明确已归档，不把缺缓存当首次请求」。接续 WP05-21。 |
| TC-ENG-REV-01-068 | 服务端权限与可见范围，撤权后按冻结原键查询。（B804） | SIMULATED 通过。`EngineeringBaseline_original_disclosure_enforces_actual_actor_tenant_scope_and_every_native_source_read`（fix-native）。 |
| TC-ENG-REV-01-069 | 内容摘要协议与可验证清单，只更正评审评论并比较两种摘要。（B812） | 未完成。尚缺完整原场景记录「比较技术摘要与包级摘要，TechnicalManifestDigest保持；ReviewPackageDigest可变化但评审上下文明确，不互相替代」。接续 WP05-21 的 H41 与 WP05-22 的真实受测 Plan。仅变评审评论时，回读两个上下文的原技术摘要与各自评审包摘要，再核两端按各自含义固定。 |
| TC-ENG-REV-01-070 | 发布委托与唯一Owner，从 MES／REL 对已冻结未发布对象尝试量产。（B820） | SIMULATED 通过。`Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits`（fix-native）。 |
| AC-PLM-FB01-001 | 计划已建但无试制许可 | 未完成。尚缺完整原场景记录「VER 已建计划但未获 REL 许可，实际验证制造门」。接续 WP05-22、WP05-32、WP08-03。 |
| AC-PLM-FB01-002 | 变化通知不是复用决定 | 未完成。尚缺完整原场景记录「变化通知仍待逐要求复用评价」。接续 WP05-24。 |
| AC-PLM-FB01-003 | 正常各段独立交接 | 未完成。尚缺完整原场景记录「联验 H42／43／44／46 的各段原事实」。接续 WP05-23、WP05-35、WP05-36。 |
| AC-PLM-FB01-004 | 集合不是来源包 | 未完成。尚缺完整原场景记录「在冻结交接读回原需求包、成员与双候选／双摘要」。接续 WP05-21、建议新补充卡（Main ENG 原需求与完整技术清单交接）。 |
| AC-PLM-FB01-005 | 新要求不覆盖在审版 | 未完成。尚缺完整原场景记录「新需求到达时保持在审输入的原版本」。接续 WP05-21。 |
| AC-PLM-FB01-006 | 泛digest不能补双摘要 | 未完成。尚缺完整原场景记录「旧泛摘要经真实评审和冻结合同验其拒绝」。接续 WP05-21、建议新补充卡（Main 历史单摘要映射与冻结拒绝）。 |
| AC-PLM-FB01-013 | 新规则不改旧Baseline | 未完成。尚缺完整原场景记录「旧基线的固定配置与新活动的现行配置独立解析」。接续 WP05-39。 |
| AC-PLM-FB01-014 | MATCH无REL许可 | 未完成。尚缺完整原场景记录「配置匹配后仍须经过用途及制造准入」。接续 WP05-32、WP05-42。 |
| AC-PLM-FB01-015 | 历史采用与当前受阻并存 | 未完成。尚缺完整原场景记录「旧采用回执和新活动限制须在同一工作台可查」。接续 WP05-35、WP05-36。 |
| AC-PLM-FB01-025 | 采购成品的有据例外 | 沿用 WP05-11 已合并交付的 SIMULATED 原件。此处为采购成品的技术适用性，正式用途接续 WP05-32、WP05-42。 |
| AC-PLM-FB01-026 | 自制工艺缺失不是例外 | `NOT_RUN`。自制品缺工艺的源检查已有定向证据，原冻结拒绝场景待联验。建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。正式用途接续 WP05-32、WP05-42。 |
| AC-PLM-FB01-027 | 工具规格与实例分开 | `NOT_RUN`。所选实物和技术规格的完整跨评审冻结及后续实际使用待联验。建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。正式用途接续 WP05-32、WP05-42，现场工具资格接续 WP10-36。 |

### 四份交付的额外交接

| 交接编号或段落 | 交出卡 | 本卡边界及未完成出口 |
| --- | --- | --- |
| AC-E02、PG04-A191 | WP05-11 | `NOT_RUN`。原两道工具工序及双角色的完整评审、冻结、恢复和迟到取消须在登记的大原件协议落地后联验。建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。正式用途接续 WP05-32、WP05-42，现场工具资格接续 WP10-36。 |
| PG03-A020 | WP05-11 | 工序技术版本已进入准确检查。现场执行须使用已许可的冻结包，接续 WP08-01、WP08-03。 |
| PG03-M004 | WP05-11 | 交接注明该现场异常由 WP08-08 承接，本次没有生成现场产出原件。 |
| AC-CFG-004 | WP05-09、WP05-10 | 未完成。冻结段用例 `Wp0512_reviewed_freeze_rejects_changed_bom_cycle_or_unknown_child_without_effects(true)` 从已应用评审的限内候选出发，由 BOM Owner 保存 A→B→A，核两端发生位置、CheckRun 的 BLOCK、冻结拒绝与三表零写入。接续 WP05-39，在其按 occurrence 解析完整供给组合时沿用相同循环路径，核有效配置不含该循环。 |
| AC-PLM-PG03-M007 | WP05-09、WP05-10 | `NOT_RUN`。共同基线中逐产出的工单固定及后继规格改版后的旧产物回读尚缺真实 WO，接续 WP08-03、WP08-08。 大候选跨评审的前置由建议新补充卡「Main ITER/OA 大原件准确引用/分包协议」承接。 |
| AC-PLM-PG03-M008 | WP05-09、WP05-10 | `NOT_RUN`。共同基线中逐产出的工单固定及后继规格改版后的旧产物回读尚缺真实 WO，接续 WP08-03、WP08-08。 大候选跨评审的前置由建议新补充卡「Main ITER/OA 大原件准确引用/分包协议」承接。 |
| AC-PLM-PG03-A016 | WP05-09、WP05-10 | `NOT_RUN`。`Wp0512_frozen_ebom_rejects_direct_edits_and_successor_preserves_original` 验限内真实基线的 EBOM 拒绝原版保存，后继版新增用量行，原 EBOM／基线字节保持。原条文还要求改动已冻结的既存用量行；该限内 EBOM 是零材料行，不能据此判通过。接续 WP08-03，用真实 RootWO/Snapshot/MaterialBinding 固定有材料行的 EBOM，协同 BOM Owner 向原版改量，复核拒写、后继及旧工单绑定。含原双工序内部制造样本的联验依总控裁定待 ITER/OA 大原件准确引用／分包协议。 |
| AC-PLM-PG04-A071 | WP05-09、WP05-10 | 未完成。原正常路径要求同一 P 的左右位置、各自用量及完整层级。R2 冻结门用例保留两个同物料位置及用量 2／3，并另核循环或未知子项；全层级均已解析的 CFG 页面仍缺原件。接续 WP05-39，按 occurrence 核完整供给组合、单位量及已选配置，核结构复核本身的基线与许可零写入。 |
| AC-PLM-PG04-A072 | WP05-09、WP05-10 | 未完成。冻结段用例 `Wp0512_reviewed_freeze_rejects_changed_bom_cycle_or_unknown_child_without_effects` 分别保留循环位置的 BLOCK、缺准确子项的 UNKNOWN 和已知行，原签署冻结拒绝，基线／成员／意图为零。接续 WP05-39，在其准确 Required／Provided 解析端核缺必需子版的 UNKNOWN、所涉依赖及原位置的可见性。 |
| AC-PLM-PG03-M002 | WP05-10 | 旧批次名称须与已批准产出组共同复验，接续 WP08-08。 |
| AC-PLM-PG03-A019 | WP05-10 | 受控工艺版本及工作现场准入仍需复验，接续 WP08-01、WP08-03。 |
| WP05-06 工具参加 | WP05-11 | `NOT_RUN`。工具技术方及实物方在同一大候选的现行资格、最终撤回及冻结原件须联验。建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。正式用途接续 WP05-32、WP05-42，现场工具资格接续 WP10-36。 |
| WP05-10 制造与输出 | WP05-11 | `NOT_RUN`。用双工序同产品的两个生成位置重验完整清单、独立绑定及篡改回滚。建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。正式用途接续 WP05-32、WP05-42。 |
| TC-PLM-ITER-01-007 | WP05-20 | 未完成。被核对象是 ITER 从 PLANNED 进入 IN_DESIGN 的来源，时点早于 ENG 冻结。现行 START 重核项目与需求源；项目产品非空时核准确工程产品，产品为空时没有专门的“已核来源／仍未解析”原件。接续 WP05-21，用 CONTINUE 所需真实新品后继从起草走到首次 START，核空父原因、准确来源与阶段记录；沿真实后继发现的来源缺口由 Main ITER、工程产品 Owner 处理。WP05-26 仅接真实批准 ECO 的改型分支。 |
| TC-PLM-ITER-01-009 | WP05-20 | 多方案、风险及选择理由和真实父基线的三方处理未全程验证。接续 WP05-21、WP05-26。 |
| TC-PLM-ITER-01-011 | WP05-20 | `NOT_RUN`。准确图、物料与工艺在同轮的逐位置原件及动态引用拒绝需联验。建议新补充卡（Main 工程来源、ITER 与基线）；真实 WO 接续 WP08-03。 大候选跨评审的前置由建议新补充卡「Main ITER/OA 大原件准确引用/分包协议」承接。 |
| TC-PLM-ITER-01-012 | WP05-20 | `NOT_RUN`。准确图、物料与工艺在同轮的逐位置原件及动态引用拒绝需联验。建议新补充卡（Main 工程来源、ITER 与基线）；真实 WO 接续 WP08-03。 大候选跨评审的前置由建议新补充卡「Main ITER/OA 大原件准确引用/分包协议」承接。 |
| TC-PLM-ITER-01-039 | WP05-20 | 多方案、风险及选择理由和真实父基线的三方处理未全程验证。接续 WP05-21、WP05-26。 |
| TC-PLM-ITER-01-040 | WP05-20 | 多方案、风险及选择理由和真实父基线的三方处理未全程验证。接续 WP05-21、WP05-26。 |
| TC-PLM-ITER-01-041 | WP05-20 | 冻结所有者可按原键取回事实，ITER 的 H41 请求、错误回执与迟到结果归并由 WP05-21 接续。 |
| TC-PLM-ITER-01-042 | WP05-20 | 冻结所有者可按原键取回事实，ITER 的 H41 请求、错误回执与迟到结果归并由 WP05-21 接续。 |
| TC-PLM-ITER-01-068 | WP05-20 | `NOT_RUN`。准确图、物料与工艺在同轮的逐位置原件及动态引用拒绝需联验。建议新补充卡（Main 工程来源、ITER 与基线）；真实 WO 接续 WP08-03。 大候选跨评审的前置由建议新补充卡「Main ITER/OA 大原件准确引用/分包协议」承接。 |
| AC-PLM-ITER-01-005 | WP05-20 | 多方案、风险及选择理由和真实父基线的三方处理未全程验证。接续 WP05-21、WP05-26。 |
| AC-PLM-ITER-01-006 | WP05-20 | `NOT_RUN`。准确图、物料与工艺在同轮的逐位置原件及动态引用拒绝需联验。建议新补充卡（Main 工程来源、ITER 与基线）；真实 WO 接续 WP08-03。 大候选跨评审的前置由建议新补充卡「Main ITER/OA 大原件准确引用/分包协议」承接。 |
| AC-PLM-ITER-01-020 | WP05-20 | 多方案、风险及选择理由和真实父基线的三方处理未全程验证。接续 WP05-21、WP05-26。 |
| AC-PLM-ITER-01-021 | WP05-20 | 冻结所有者可按原键取回事实，ITER 的 H41 请求、错误回执与迟到结果归并由 WP05-21 接续。 |
| AC-PLM-ITER-01-028 | WP05-20 | 冻结所有者可按原键取回事实，ITER 的 H41 请求、错误回执与迟到结果归并由 WP05-21 接续。 |

### R2 原 AC 和前序移交的归属核对

总控复核的 114 条原编号中有 95 条待验。原先仅有建议的 29 条已逐行重查，其中 16 条找到在册未完成卡可做的联验，13 条仍需补卡。连同原先的 66 条，共 82 条至少有一项具名接续。具名接续覆盖的动作、仍缺的段落及 Owner 均在原行，合计通过数沿用原来的 17 条本轮模拟和 2 条既有证据。五条额外交接单独计数。[原始复核清单](<D:/CP6-test-artifacts/WP05-12/coord-verify-20261130T072243Z/remaining-ac.json>)、[逐行核对、卡定义及状态](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/ac-remap.json>)。

循环与未知结构取自 WP05-09 第 175、228、229 行，WP05-10 第 153、203、204 行，WP05-11 第 182 行。A071 正常路径要在完整结构中同时显示同一物料的两个位置和各自用量，A072 指定失败要保留问题位置与已知行。A016 原动作是直接修改冻结结构的既有用量，见 WP05-09 第 213 行及 WP05-10 第 191 行。R2 以限内真实评审候选验证冻结边界，原双工序超限样本、冻结 EBOM 既有行改量与后续工单消费保持 `NOT_RUN`。[WP05-09 移交](../WP05-09/DELIVERY.md)、[WP05-10 移交](../WP05-10/DELIVERY.md)、[WP05-11 移交](../WP05-11/DELIVERY.md)、[原验收目录](../../assessments/20261011/catalogs/engineering-oa.json)。

TC-PLM-ITER-01-007 在 WP05-20 第 136 行及第 327 行暂挂 ENG。ITER 的新品起草、设计前来源复核及获准改型是三个观察时点。WP05-21 的真实后继提供第一、二个时点的业务入口，WP05-26 提供改型的批准来源。原场景能否通过须由这两个 Owner 的实际原件判定。[WP05-20 移交](../WP05-20/DELIVERY.md)、[原场景](../../task-deliveries/WP05-01/cases.json)、[卡定义](../../task-definitions.json)、[状态台账](../../roadmap.json)。

### ENG-REV-01 必需修订

| 登记与方向 | 此轮观察及未完成出口 |
| --- | --- |
| DR-PE-HANDOFF-NAMESPACE::PE-HANDOFF-NAMESPACE-POS | 未完成。ENG 回执查询已在 Owner 出口验证。跨册 H41 的完整源、合同、版本及原键应用接续 WP05-21。 |
| DR-PE-HANDOFF-NAMESPACE::PE-HANDOFF-NAMESPACE-NEG | 未完成。采购 H31 与 ENG H41 的跨册同号拒绝尚缺联测。建议新补充卡（Main 采购、ITER 及 ENG 交接合同），ITER 归并接续 WP05-21。 |
| DR-PE-ENG-MULTI-OUTPUT-MANIFEST::PE-ENG-MULTI-OUTPUT-MANIFEST-POS | `NOT_RUN`。重复主产品的两个发生位置已固定在 CheckRun；大候选的已应用决定及多输出独立绑定待联验。建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。正式用途接续 WP05-32、WP05-42。 |
| DR-PE-ENG-MULTI-OUTPUT-MANIFEST::PE-ENG-MULTI-OUTPUT-MANIFEST-NEG | `NOT_RUN`。大候选缺少或篡改一个输出的冻结回滚待联验。建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。正式用途接续 WP05-32、WP05-42。 |
| DR-PE-ENG-TOOL-OWNER-PARTICIPANT::PE-ENG-TOOL-OWNER-PARTICIPANT-POS | `NOT_RUN`。同一双工序工具大候选、两份专业决定在评审与最终冻结中的共同参与待联验。建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。正式用途接续 WP05-32、WP05-42，现场工具资格接续 WP10-36。 |
| DR-PE-ENG-TOOL-OWNER-PARTICIPANT::PE-ENG-TOOL-OWNER-PARTICIPANT-NEG | `NOT_RUN`。在已应用的双工序候选冻结前撤回一方资格、零写入及原键恢复待联验。建议新补充卡：Main ITER/OA 大原件准确引用/分包协议。正式用途接续 WP05-32、WP05-42，现场工具资格接续 WP10-36。 |
| DR-PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME::PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-POS | 未完成。完整角色 15 的实际专业采用及后验资格接续 WP05-32、WP05-42；实际工单快照接续 WP08-03。 |
| DR-PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME::PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-NEG | 未完成。未核现场资格不能从委托/模拟回执升级为正式许可。完整专业角色边界及下游执行拒绝接续 WP05-32、WP05-42、WP08-03。 |

## 首轮交付边界与席位（历史记录）

开工时确认的 6 项直接前置包含在 61 个已去重的直接、递归与拆分依赖中，各项均为 DONE。开工核实 origin 无同名任务分支与同卡 PR。复核的 origin/main 是 `9dab9909ffb71f7036b3092853b65eff2229bfc9`。涉及 1 个前向迁移，实施差异覆盖 29 个文件。DEV-2 的 WP11-02、FILE 提供者、Program.cs、原卡及 roadmap 没有文件差异。未触发 Actions。[本地工作流与路径核对](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/fix-workflows.json>)。

实现提交完成时 `git status --porcelain` 输出为空。实现提交相对任务基线的差异如下。包含本交付报告的最终 `git diff --stat origin/main...HEAD`、报告提交和工作树状态另存 [最终差异统计](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/handoff-stat.txt>)、[最终 Git 核对](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/handoff-git.json>)。

```text
.../OperationsAccessV1.EngineeringBaseline.cs      |   2 +-
 .../Services/Mes/WorkOrderCreationOperationsV1.cs  |   2 +
 CP6.Core/Services/Mes/WorkOrderService.Owner.cs    |  17 +-
 .../Services/Plm/EngineeringBaselineContractV1.cs  |   4 +-
 .../Plm/EngineeringBaselineOwnerV1.Release.cs      | 196 +++++++++++
 .../Plm/EngineeringBaselineOwnerV1.Successor.cs    |  19 +-
 .../Services/Plm/EngineeringBaselineOwnerV1.cs     |  89 ++++-
 .../Services/Plm/EngineeringBaselineReleaseV1.cs   |  32 ++
 .../Services/Plm/EngineeringBaselineStoreV1.cs     |  25 +-
 .../Services/Plm/EngineeringSourceCheckService.cs  |   8 +-
 .../Services/Plm/IterationReviewOwnerV1.Freeze.cs  |   2 +-
 CP6.Entity/DTOs/Mes/WorkOrderDto.cs                |   6 +
 .../20261129232500_EngineeringReleaseIntents.cs    |  80 +++++
 .../Erp/EngineeringBaselinePostgreSqlTests.cs      |   8 +-
 .../EngineeringOutputRelationsPostgreSqlTests.cs   |  15 +-
 .../Erp/EngineeringSourceCheckPostgreSqlTests.cs   |   3 +-
 CP6.Tests/Erp/IterationCandidatePostgreSqlTests.cs |   3 +-
 .../IterationReviewApplicationPostgreSqlTests.cs   |   4 +-
 CP6.Tests/Erp/IterationReviewPostgreSqlTests.cs    |  19 +-
 CP6.Tests/Erp/UomProfileOwnerPostgreSqlTests.cs    |   6 +-
 CP6.Tests/Erp/Wp0511SourceCheckPostgreSqlTests.cs  |  12 +-
 .../Erp/Wp0512EngineeringFreezePostgreSqlTests.cs  | 361 +++++++++++++++++++++
 CP6.Tests/Erp/Wp0519ReworkPostgreSqlTests.cs       |   3 +-
 .../Plm/EngineeringBaselinesController.cs          |  24 ++
 cp6.web/src/api/plm/engineeringBaselines.ts        |  22 +-
 cp6.web/src/auth/baselineRecovery.ts               |  25 +-
 .../src/views/plm/EngineeringBaselinesView.spec.ts |  77 ++++-
 cp6.web/src/views/plm/EngineeringBaselinesView.vue |  95 +++++-
 docs/development/evidence/WP05-12/DELIVERY.md      |  47 +++
 29 files changed, 1119 insertions(+), 87 deletions(-)
```

截至 2026-11-30 01:32:20 UTC，从 DEV-1 登记起累计 8,115 秒。席位登记为 CP6:WP05-12 active，本地分支 codex/wp05-12 保留；没有推送、PR 或 finish。所有本轮测试实例已停机，C 盘临时目录已回收。[实例、监听与回收核验](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/cleanup.json>)、[席位登记](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/seat-handoff.json>)。结果原件保存在 [本轮证据目录内的逐项状态](<D:/CP6-test-artifacts/WP05-12/exec-20261129T231705Z/assessment-status.json>)。

首轮累计有效用时在收尾时为 8,147 秒。R1 继续使用同一席位与分支。

## R1 结果与剩余出口

DEV-1 在指定 Main 基线续作，候选提交 `4f7e9772c8fd119cc0cfed9db4feaccd26b733e6`，树 `be2dffe147c69c60438287d3b0e5df9e1333b914`。此树用于本轮全量。隔离检出逐文件核对 18,263 个 Git blob，含根 Directory.Build.props。使用 .NET SDK 10.0.404 Release、PostgreSQL 18.6、Node 20.19.0 及 SIMULATED 合成数据。[候选检出记录](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-web-source.json>)。

### 超限送审和按原键查询

同一已校验的送审请求在 OA 大小检查处将确定拒绝登记到 ITER 原操作日志，提交后 POST 返回 422。GET 和关闭请求均可回读原拒绝，包含原迭代及错误码，同键异体仍为 409。原键日志按租户、环境、原主体和对象读权披露。面板收到确定拒绝时清除原键；响应丢失时，须以同一操作、迭代及错误码恢复。成功操作沿用原响应结构。

| 真实 HTTP 样本 | CheckRun 字节 | 成员字节 | POST 与原键 GET | 基线／成员／冻结意图 | 送审／投递／应用回执 |
| --- | ---: | ---: | --- | --- | --- |
| 1 道工序、双输出 | 221,470 | 343,840 | 422 `REJECTED`，原键 `a943a1aa-95fc-40ff-8519-d39eeaa4a111` | 0／0／0 | 0／0／0 |
| 2 道工序、双输出 | 388,358 | 587,360 | 422 `REJECTED`，原键 `1abcc93c-07c6-4aba-8639-8a99674f0a4e` | 0／0／0 | 0／0／0 |

用例 `Wp0512_oversized_submission_is_rejected_on_original_key_without_business_effects` 两组均通过。返回 `ITERATION_REVIEW_OA_SNAPSHOT_TOO_LARGE`，重复送审、关闭与再次查询均保留原拒绝。[两次超限提交及原键查询结果](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-directed-r1/rejection-verified.json>)。

### 限内正例的同一条工程链路

用例 `Wp0512_in_limit_review_freezes_exact_output_recovers_original_and_preserves_parent_after_successor` 使用有目录和工时依据的单工作中心、单道工序、一个发生位置和一份受控作业正本。文档和质量规格均走各自的专业审批。完整 OA 快照 259,245 字节，上限 262,144。[限内正例独立复算及原件索引](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-directed-r1/chain-verified.json>)。

| 验收点 | 实测原件或结果 |
| --- | --- |
| 评审应用 | OA 实际投票、接收并应用的回执 `e799d148-5726-4eac-9470-7c6ae19b9dfa`，与冻结命令相同。 |
| 事务回滚与丢响应恢复 | 存储边界篡改绑定触发 P0001 `ENGINEERING_BASELINE_BINDING_INVALID`。延迟约束报错时 Owner 报 503 `OPERATIONS_OUTCOME_UNKNOWN`，按键查询 UNKNOWN，三表均为零。随后 40001 整笔重试并提交，以 IO 异常模拟丢响应。仅凭原键 `fe837070-d487-42f3-b661-7d89a13d488f` 取回已提交的 Baseline `513cfefb-f612-4145-8afb-0a8a1e0b2c89`。 |
| 原件与绑定 | 从真实快照解码技术原文、重算原技术清单 SHA-256 `6da09a97b0a2c72d6ac38a3efb99fa3b53b8342c0d4c5cc2774942ea230efcd5`，与冻结回执相同。从 CheckRun 固定的关系版本取出相同 wire 原字节，复算关系摘要 `975f56f5783711b7121bf6fb7637e641309d80e350996e9a9e4834d39c351844` 和独立绑定摘要 `88cc15cbd5555316a7fa342d9fe5aca1a1f64c2f36ccc73ccef8bffdbc156b53`，与各自原登记及回执相同。 |
| 后继及迟到取消 | 新候选 `86529689-dc3c-44c5-aed9-b7b0d8bd768c` 的父基线等于原 Baseline；迟到取消返回 `COMMITTED` 与同一原结果，后继建立后父清单逐字相同。 |
| 无许可工单 | 以该 Baseline 发起实际 WO 创建返回 `REL_USE_AUTHORIZATION_REQUIRED`。工单记录为零，基线验证和发布两轴保持 NOT_REQUESTED。 |

### 原 AC 改写

AC-E02、PG04-A191、PE-ENG-MULTI-OUTPUT-MANIFEST-POS／NEG、PE-ENG-TOOL-OWNER-PARTICIPANT-POS／NEG、FB01-026／027、WP05-06 工具及 WP05-10 多输出交接均按 `NOT_RUN` 登记。相关 ENG／PG03／ITER 工作簿编号的接续已写回各自原行。总控负责登记建议新补充卡「Main ITER/OA 大原件准确引用/分包协议」，Main ITER/OA 负责双向原字节、摘要、租户／环境、完整候选集合、当前读权，ENG 用同一双工序含工具技术包联验评审、冻结、恢复、迟到取消和关系篡改回滚；正式用途接续 WP05-32／42，工具现场资格接续 WP10-36，工单快照接续 WP08-03。

### 最终验证

定向与八组全量 TRX 来自上列全量候选树。修正后复验另列源码树。先执行续作定向；后端全量按八组分片，同一方法只进一组。所有后端组完成后执行前端。定向和全量分别计数。

| 运行 | 总数 | 通过 | 失败 | 跳过 | TRX 与 SHA-256 |
| --- | ---: | ---: | ---: | ---: | --- |
| final-directed-r1 | 3 | 3 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-directed-r1/results.trx>) `8492e0bcbfff570e478868b026eb734456acb84775a25dca0d5b3102f0cf5feb` |
| final-freeze | 38 | 38 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-freeze/results.trx>) `084985b3f02f50136d2bde06a83eea4da96e66059297100503e1a05ae30ca97d` |
| final-relations | 42 | 42 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-relations/results.trx>) `d562930614aa8eb8864b7768f4477cbe1b974d332a43ec796688039a5e03dcec` |
| final-materials | 68 | 67 | 1 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-materials/results.trx>) `ca1c0c066199b431339d15a84e6132083f68015df0461e17e1156b0c7eae4f83` |
| final-tools | 54 | 54 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-tools/results.trx>) `afce27ba017af720310e40af7c8afbe713cb90b6e6f26381ffd807bd1959f6d2` |
| final-iter | 83 | 76 | 7 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-iter/results.trx>) `5d0d10d5cbac458eb166e8ed4ea069a64efb344ac98ccea00b7eece09a0833e0` |
| final-browser | 5 | 3 | 2 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-browser/results.trx>) `0afc5c76441c894009dd616a01cbc0145959802703ca54fca3a475e6f60c5978` |
| final-wo | 61 | 60 | 1 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-wo/results.trx>) `9099f1ef39f130fb0a26d2ac40aa1925010096ecdc4aa28cad097db06f7008c3` |
| final-callers | 229 | 227 | 2 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-callers/results.trx>) `f871de1bc33e72e97e553681fa4e2be6d1735b2fbc5f638f258c9cb1f38a11e8` |

修正后候选提交 2e153a4b1feefc4fd3134864f41421aff864ac81，树 c5c1841cbcb10d8ae731bad32e3d4726b608f431。完整套件中的超分页用例原本断言 UNKNOWN。按续作合同补验原键、迭代、拒绝码及空结果。校正只修改该测试方法，产品与其余测试的 Git blob 相同。定向复验含超分页、两种制造超限、缺少 outbox 的未知结果以及限内完整冻结链路。浏览器历次评审包另以原脚本和原限时单跑。[修正影响与完整选择器](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/recheck.json>)。

| 修正后运行 | 总数 | 通过 | 失败 | 跳过 | TRX 与 SHA-256 |
| --- | ---: | ---: | ---: | ---: | --- |
| final-r2-boundary | 5 | 5 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-r2-boundary/results.trx>) `e13e0768cb48d25d0522283749751839e47e7aaf093701263529e6022bb6d2bb` |
| final-r2-browser | 1 | 1 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-r2-browser/results.trx>) `0587f403de7977b361d2e46b8f836bb97560364b5bc2798abe1a55b0e19f08ed` |

全量后端共 580 项，通过 567、失败 13、跳过 0。逐方法与预先登记的范围均已核对。[全量计数及失败明细](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/backend-summary.json>)。

受影响前端通过 62／62，失败 0，跳过 0，全量 Vitest 通过 3,717／3,720，失败 3，跳过 0。文件收集失败另记。[受影响前端](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-affected-web/vitest.json>)、[全量前端](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-web/vitest.json>)。全项目 vue-tsc 强制构建退出码 0，Vite 构建退出码 0。[vue-tsc 日志](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-type/output.log>)、[Vite 日志](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-vite/output.log>)。

#### 主线对照与修正后复验

同轮主线提交 `9dab9909ffb71f7036b3092853b65eff2229bfc9`，树 `312b3ba069e6c53f7fe0472b8c538156ce1a3627`，使用相同 SDK、锁文件与 PostgreSQL 大版本，在新的隔离库执行。冻结 HTTP 在候选树通过原 15 秒限时。菜单 23505 与 AuditAtUtc 42703 在本轮全量中未出现。[主线选择器](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/baseline-selection.json>)、[两树错误与调用位置](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/backend-comparison.json>)。

| 后端失败用例 | 本轮主线结果与处理 |
| --- | --- |
| `EngineeringRebase_TC018_two_engineers_recover_an_occurrence_conflict_and_adopt_the_newer_frozen_baseline` | PRE_EXISTING。TC018 的原 HTTP 请求达到 15 秒限时。 |
| `IterationApplicationAuthority_self_to_delegated_requires_explicit_reauthorization` | PRE_EXISTING。候选在投票／退回链路被判为未就绪，返回 ITERATION_REVIEW_CANDIDATE_NOT_READY。 |
| `IterationBusinessDelegation_new_actor_requires_explicit_application_authorization_and_keeps_receipt_chain` | PRE_EXISTING。候选在投票／退回链路被判为未就绪，返回 ITERATION_REVIEW_CANDIDATE_NOT_READY。 |
| `IterationApplicationAuthority_replaced_grant_requires_explicit_reauthorization` | PRE_EXISTING。候选在投票／退回链路被判为未就绪，返回 ITERATION_REVIEW_CANDIDATE_NOT_READY。 |
| `IterationReview_complete_set_beyond_page_limit_and_oversize_snapshot_never_truncates_or_freezes` | 主线通过旧的 UNKNOWN 断言。R1 全量按新合同返回 REJECTED。已在修正树验证原键、原迭代、拒绝码及空结果。 |
| `IterationApplicationAuthority_delegated_to_self_requires_explicit_reauthorization` | PRE_EXISTING。候选在投票／退回链路被判为未就绪，返回 ITERATION_REVIEW_CANDIDATE_NOT_READY。 |
| `Wp0520_fb01_011_submitter_manager_cannot_approve_while_an_independent_cosigner_has_a_pending_task` | PRE_EXISTING。候选在投票／退回链路被判为未就绪，返回 ITERATION_REVIEW_CANDIDATE_NOT_READY。 |
| `IterationApplicationAuthority_revised_grant_requires_explicit_reauthorization` | PRE_EXISTING。候选在投票／退回链路被判为未就绪，返回 ITERATION_REVIEW_CANDIDATE_NOT_READY。 |
| `NativeBrowser_actual_iteration_current_and_returned_round_preserve_original_decision_and_digest` | 全量从退回轮切回当前轮时，review-context 请求中止，页面原件显示客户端 10 秒超时，浏览器在原 45 秒窗口内未找到摘要。主线同例通过。修正树保留原脚本与两个时限，独立复验通过，并按当前轮、退回轮、当前轮核对三份准确摘要。记录为未稳定复现的超时。[首跑请求与页面](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-browser/iteration-history-browser/index.json>)、[复验请求与结果](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-r2-browser/iteration-history-browser/index.json>)。 |
| `NativeBrowser_actual_iteration_application_reauthorization_has_continuous_PostgreSQL_receipts` | PRE_EXISTING。候选在投票／退回链路被判为未就绪，返回 ITERATION_REVIEW_CANDIDATE_NOT_READY。 |
| `Operations_actual_Program_login_csrf_current_owner_and_transport_contracts` | PRE_EXISTING。HTTP 409 LOCATION_CONTROL_UNAVAILABLE。 |
| `NativeApp_return_to_starter_preserves_frozen_subject_and_original_owner_can_withdraw` | PRE_EXISTING。候选在投票／退回链路被判为未就绪，返回 ITERATION_REVIEW_CANDIDATE_NOT_READY。 |
| `ReturnedWithdrawal_Iteration_real_sendback_delivers_original_and_recovers_lost_response` | PRE_EXISTING。候选在投票／退回链路被判为未就绪，返回 ITERATION_REVIEW_CANDIDATE_NOT_READY。 |

| 主线定向 | 总数／通过／失败／跳过 | TRX 与 SHA-256 |
| --- | --- | --- |
| baseline-control-browser | 2／1／1／0 | [原件](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/baseline-control-browser/results.trx>) `aea3418e59efb8524357b513d7aad9cac47b06b02f8574b5d7f814693e739e23` |
| baseline-control-service | 10／1／9／0 | [原件](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/baseline-control-service/results.trx>) `cecead057c2ec8ae08291a1a6344e56849028747b6123748c3760e3a72195fe2` |
| baseline-control-tc018 | 1／0／1／0 | [原件](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/baseline-control-tc018/results.trx>) `cbf812fa95fb0934e419b89bcd6a7b3a7bd9821b7787a3a421d61061d759a1bc` |

前端三个失败断言与主线同轮逐条一致。main.spec.ts 的两个权限预载断言均记录零次调用，SpaceHomeView.spec.ts 的缓存语言断言实际得到词条键。StockQcOwner.spec.ts 在收集时缺少 vue-i18n mock 的 createI18n 导出，未进入用例执行。三个文件登记为 PRE_EXISTING。

候选全量 Vitest JSON 的 SHA-256 为 `4d06f283ec0505491eb9d1a9ea7e1af4a292b29eb8cccfc0275184dc10567b88`，主线定向 JSON 为 `10ab17d96fe2f7bc9e6857a5ea5db5ba524e7de3af59748c52ddd16dd3f7196a`。[用例、收集错误及原始输出对照](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/web-comparison.json>)。

在全量冻结组重新生成的独立正例中，完整 OA 原文为 259,245 字节，SHA-256 为 `e90d26325e4b1442774a69fbaf180ed2189eb0345136a44afbbfb0e6995bbfdf`。按原键得到基线 `22b0708e-3d1a-4fa1-898f-3137586d2299`，独立绑定摘要 `233840e0e6d5d6c1f5b1ad517d1084bb99bb966e4cfd57ba28dce76d6857f96c`。[全量原件独立复算](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-freeze/chain-verified.json>)、[全量双超限核对](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-freeze/rejection-verified.json>)。

候选与修正树的差异仅为超分页用例的原键拒绝断言，其余套件复用全量结果。[复验用例与树](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/recheck.json>)、[复验原件独立复算](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-r2-boundary/chain-verified.json>)。

续作开发定向阶段保留了初次构建和夹具失败。dev-chain 的三例未通过，dev-source-only 两个超限用例已通过，限内篡改用例的异常断言尚未匹配 Owner 的 503 包装。校准断言后，在全量候选定向 3/3 中同时验证 503 和内部触发器错误。开发前端 22/22 通过。[各次运行、树、工作区状态及原件摘要](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/all-runs-r1.json>)。

全量树、对照主线及修正树的运行后 Git blob 逐文件核验见 [全量树](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/final-web-postrun-source.json>)、[主线](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/main-postrun-source.json>)、[修正树](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/corrected-web-postrun-source.json>)。完整补丁和修正前后产品路径核对见 [产品及测试路径核对](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/corrected-diff-review.json>)。

交付时远端 Main 为 `8f55afde022f547225af61a8bbbfb482f9be3b8a`，相对指定基线追加 8f55afde0 Merge pull request #1355 from GTX537/codex/wp11-02。远端变更 51 个路径，本卡 41 个，交集 0 个。回归对照使用派工指定的共同祖先 `9dab9909ffb71f7036b3092853b65eff2229bfc9`。[远端差异与路径交集](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/remote-delta.json>)、[修正树与新远端的工作流核对](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/corrected-workflows.json>)。

### 变更及席位交接

全量候选相对指定主线改动 40 个文件，新增 1,584 行、删除 114 行。修正后候选改动 41 个文件，新增 1,590 行、删除 115 行。包含上轮 ENG 委托前滚迁移一项，R1 沿用原操作日志。对初轮完整实现差异及本轮实际新增路径已集中核对。[工作流、路径与依赖核对](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/candidate-workflows.json>)、[候选逐文件差异统计](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/candidate-stat.txt>)。

原轮有效 8,147 秒，计至 R1 报告截点累计 28,074 秒。DEV-1 保留在本地分支 `codex/wp05-12`，交总控复核，未执行 push、PR 或 finish。本地状态与相对交付时 origin/main 的逐路径统计见 [完整 diff --stat](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/handoff-stat.txt>)。[隔离实例、端口及临时根回收](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/cleanup.json>)、[最终本地 HEAD、远端和累计用时](<D:/CP6-test-artifacts/WP05-12/exec-20261130T013628Z-r1/handoff.json>)。

## R2 复核回执

本轮处理工程基线来源读取、页面原键恢复和前序 AC 移交。最初任务分支 `c9d98473` 以 `--no-ff` 合入已核实的 `origin/main@8f55afde`，合并提交 `49c739b220b9f5cc56b2e07c0451565103735ffc`。原卡前置和原始 114 个编号见下文。R2 运行范围以本节为准。

### 来源读取和并发

| 入口或来源 | 当前事务的权限、锁与观测 |
| --- | --- |
| 主线公共业务图和 IAM | 沿用总控隔离夹具对 public 与 cp6_* 存量表的 SELECT 读取基线。保留主线公共表锁，业务登录对指定公共图另授 `MAINTAIN`，对 IAM 根和租户授权围栏分别授 `UPDATE(revision)`、`UPDATE(epoch)`。环境绑定、租户、当前人员和提交时授权均在该事务复核。 |
| 基线、成员、冻结意图、后继与用途委托 | 由环境／租户咨询锁仲裁，原键以所有者和租户为界。基线写入和原键回执同事务提交。用途委托另核目标准确现场，正式许可仍由 REL 签发。 |
| 工程修订、产品、配置、检查、迭代候选、需求和评审 | 在准确来源上使用 SELECT。基线通过自有 guard 表持有 SHARE，来源写者以 ROW EXCLUSIVE 协调。同组读读、写写相容。先写后读遇冲突整笔回滚重试，普通写者等有限时间后继续。需求影响的请求、案例、评估共用迭代 guard。原生审批和 ITER 读权仍走原协议。 |
| 技术组成 | BOM、物料、制造、输出、工艺、资源、能力、质量、单位、时间、工具规范／实例／关联／处置、工模以及现场各按准确版本读取。来源组按需核查对应写触发器。工艺和资源在独立读取实现中复核摘要与当前头。 |
| 文件、受控文档、销售归属和法人映射 | 受控文件读原件、当前可用性和实际字节。订单根、明细和部门过滤复用已有公共业务图。法人的来源查询保留租户和版本约束。 |
| 后继的真实目标写入 | 单独验证工程修订 `edit`、预期版本与 ETag。仅在推进工作版时需要更新修订头两列、插入工作版六列。撤回列权限后仍可读回与重放原键。 |

按组的表名、函数合同和分支适用性见[来源锁逐组检查](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/source-lock-audit-final.md>)和[购入成品登录读取函数](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/read-call-audit.md>)。技术、工具、ACT 等可选来源的静态核查与普通登录实际访问组分别登记。

### 页面与原键

`EngineeringBaselinesView.vue` 在取得当前范围后立即查询已存的冻结、后继、取消或用途委托原键。恢复独立于列表，待决写操作受锁。503、UNKNOWN 和不匹配响应保留登记，定时查询以 5、10、20、30 秒退避。取消另有按自身原键查询的 GET；确定拒绝取消时继续查询原冻结键。后端核对当事人、原命令摘要、目标冻结键、当前读权和结果中的对象。前端按存储记录的完整身份做比较后才处理异步结果。

### AC 接续

前序移交五行已在原矩阵逐行改挂。AC-CFG-004、PG04-A071、PG04-A072 的结构解析接续 WP05-39。PG03-A016 的既有材料行改量接续 WP08-03。TC-PLM-ITER-01-007 的新品首次进入设计接续 WP05-21，批准变更来源接续 WP05-26。29 条原建议中，16 条增加具名未完成卡，13 条仍需补卡，当前没有覆盖其余动作的在册卡。内部制造超 OA 快照上限的完整场景继续为 NOT_RUN，出口为「Main ITER/OA 大原件准确引用／分包协议」。[原行、职责与阶段定义比对](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/ac-remap.json>)

### 修复位置与证据边界

| 返工项 | 文件及定位 | 不变量对应的组合验证 |
| --- | --- | --- |
| 来源读取与真实工作版推进 | `CP6.Core/Services/Integration/OperationsOwnerV1.cs:207`、`CP6.Core/Services/Plm/EngineeringBaselineSourceFenceV1.cs:17`、`EngineeringBaselineStoreV1.cs:29`、`EngineeringRevisionStoreV1.cs:153`；迁移 `20261130090000_EngineeringBaselineSourceFences.cs:12`、`:49`、`:85` | 非属主业务登录从 `20261129211500_FinanceMasterProfessionalVersions` 前滚，冻结全新候选，核保留的旧基线原字节，逐一调用范围、候选、列表、详情、差异、where-used、原键、后继、取消和用途委托。独立来源写者与两个 SELECT 读者验证先后顺序与重试。 |
| 页面挂载、刷新与取消原件 | `cp6.web/src/views/plm/EngineeringBaselinesView.vue:89`、`:108`、`:192`；`cp6.web/src/auth/baselineRecovery.ts:58`、`:92`；`CP6.Core/Services/Plm/EngineeringBaselineOwnerV1.cs:188`、`:196`；`CP6.WebApi/Controllers/Plm/EngineeringBaselinesController.cs` 的 `cancel-operations/{id}` | 四种原键 × 列表成功或首次 503 × 提交回执或确定拒绝共 16 格；另核未决写锁、503 退避、迟到结果、同号换对象和换身份。HTTP 实际端点取回先取消和迟到取消两种原结果。 |
| 前序五行与其余 29 行 | `CP6.Tests/Erp/Wp0512BomFreezeGatesPostgreSqlTests.cs:23`、`:89`；本报告“R2 原 AC 和前序移交的归属核对”与各原行 | 已应用评审后改变 EBOM 当前头，核不同发生位置、逐项发现以及两级拒绝。真实限内冻结 EBOM 拒绝直接修改，合法后继的新增行保留原版。既存材料行改量、超大 OA 原件和真实 WO 的覆盖只以各自接续卡实证认定。 |

### 验证与修正影响

首轮源码 `451c88da1b398c14d2b60fab1ddcc2823f4766ce`，树 `116021938eb25d90226ed39c75cad00962bc4ce6`。修正候选 `b411204a037bba203bcf0d7c9f1b33d878a346c9`，树 `1900b1b30441538176a458ea62848bd9cd717403`。服务器端新增 WP05-12 来源围栏前向迁移。首轮前端验证与 .NET 还原、编译部分重叠，前端三项全部结束后才启动 PostgreSQL 定向测试。Vite 使用独立输出目录。两轮均从 Git blob 校验的 C 盘独立源码构建，包含根 `Directory.Build.props`。本地 SDK 10.0.404，PostgreSQL 18.6。两份测试快照结束后逐一与 Git blob 比较，每树 18,285 个受控文件，变动为零。本轮仅执行卡内定向验证。

| 组别 | 通过／执行 | 源码 | 端口 | TRX SHA-256 |
| --- | ---: | --- | ---: | --- |
| [首轮本卡组合](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-native/results.trx>) | 13/14 | `451c88da1b39` | 55444 | `8e847d4a761e1a762fdd5aa6cbf1ccf858d101bd8d7c20ec55267afc3a99721b` |
| [首轮主线前滚](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-migration/results.trx>) | 0/1 | `451c88da1b39` | 55440 | `bab5c05fb26b199da982daa5f8199289a6ac31db66de88255c431ce180344c47` |
| [WP05-19/20](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-review/results.trx>) | 19/20 | `451c88da1b39` | 55442 | `3c43772725d0722465d15444d1045d93e7aff762caeb52599c688dd5e820c802` |
| [修正后前滚与源并发](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-r2-auth/results.trx>) | 2/2 | `b411204a037b` | 55447 | `c3745be4379187c141c463371ef3f3507d597275f9e14e2fdc291e779fdca3a3` |
| [修正后循环与未知来源](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-r2-bom/results.trx>) | 2/2 | `b411204a037b` | 55451 | `6270b61977534f0009873f93471d85f0a6404fca8a4cd9cbbf9bf3a756b5d5d1` |
| [修正后限内完整链路](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-r2-inlimit/results.trx>) | 1/1 | `b411204a037b` | 55449 | `cea7895a63e3fa30c924fab8bee2ff0a9d2ca5a125b747155b2f34dcdfd7258c` |

1. 首轮迁移登录缺少受控文档 `availability_ready()` 的 EXECUTE。修正后显式授予 38 项存量函数执行权，新迁移另按基线读 ACL 授予 `hold_source(text)`。首轮竞争用例的来源写者缺少既有触发器查询目录所需的 `SELECT(tenant_id)`。复验中两项均通过。购入成品场景的普通登录实际读取了 13 个来源组，直接表锁共 3 种公共图 SQL。临时工作版目标列权撤回后，仍可查后继原键并重放。[权限、委托及原件](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-r2-auth/migration-r2-readonly.json>)。
2. 修正的迁移还将 `cp6_requirement_impact_v1.requests/cases/assessments` 纳入既有 iteration 组。最新清单为 28 组、81 张不同关系，未运行的可选组合在逐组清单中单列。购入成品冻结、内部制造限内正例、两种结构反例分别验证实际迭代读取与最终拒绝。[修正树来源覆盖](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/source-lock-final.json>)、[准确表和函数](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/corrected-audit.json>)。
3. 限内 OA 快照实测 259,249 字节。从 OA 数据独立复算技术清单、发生位置、关系绑定、原冻结回执、后继、迟到取消和工单拒绝。两个原超限样本均为 422，原键 REJECTED，OA 投递和基线／成员／意图写入为零。[限内链路复算](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-r2-inlimit/chain-verified.json>)。
4. 循环和未知子项先使已评审的旧候选在 ITER 返回 422，再以新 CheckRun 在 ENG 冻结输入门取得 412。两例基线、成员、意图计数均为零。未知子项的原发现为 UNKNOWN，新 CheckRun 同时有旧输出关系与新组成不匹配，其整份状态为 BLOCK。[循环原件](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-r2-bom/bom-gate-cycle.json>)、[未知子项原件](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-r2-bom/bom-gate-unknown.json>)。
5. 本次修正没有更改前端源树、依赖或构建参数。受影响页面 47/47，新用例 33 个；`vue-tsc --build --force` 和 Vite 各一次退出 0。[页面原件](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-page/vitest.json>)、[类型检查](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-type/run.json>)、[Vite](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-vite/run.json>)。
6. WP05-19/20 唯一失败为 `Wp0520_fb01_011_submitter_manager_cannot_approve_while_an_independent_cosigner_has_a_pending_task`，错误 `ITERATION_REVIEW_CANDIDATE_NOT_READY`。R1 主线 9dab9909 对照、总控独立复核 c9d98473 与本轮三份 TRX 的方法、结果和消息一致，登记 PRE_EXISTING。[三树对照](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/known-review.json>)。

逐个用例、每次执行的输入树、成功复用和失败原文见[完整索引](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/final-test-index.json>)。前滚测试的数据、读权、来源保护、真实事务与本地 PostgreSQL 均有实证。外部正式 REL 签发和生产环境仍由既定接续卡验收。

### 用时、分支与资源

原累计 28,617 秒。至本报告截点 10:11:28 UTC，本轮 6,512 秒，累计 35,129 秒。超 L 预算用于三项总控返工及其复验，仍在获准的 37,800 秒停线内。DEV-1 的 `codex/wp05-12` 保留给总控，含本卡实现与报告的本地提交。C 盘本轮构建和隔离库已回收。两处曾临时编辑的 WP11-02 路径在首次验证前即已还原到合入版本，最终相对主线差异与 #1355 的 51 条路径交集为空。[工作流与范围](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/corrected-workflows.json>)、[隔离资源回收](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/cleanup.json>)。

交付报告提交后，由[最终交接核对](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/handoff-r2.json>)记录提交、树、最终分秒、远端主线和分支、PR、工作树与席位；[最终差异统计](<D:/CP6-test-artifacts/WP05-12/exec-20261130T082256Z-r2/handoff-stat.txt>)记录相对主线的完整改动。

WP05-12 READY-FOR-REVIEW

## R3 复核回执

产品和测试提交 `d73f0942191f2da540f7f511611fc59cf6a1eb03`，树 `a3719dc9301c44c07e708b69b01ec313fd885be0`。实际对照为总控 R2 指定的 `8f55afde022f547225af61a8bbbfb482f9be3b8a`，树 `fe5514f453d51917c76c23b9179ae377272799a6`。开工时远端 main 为 `2e3066cd`。R3 的两次本地代码提交在运行候选业务用例前完成，初次主线编译被总控中断，随后在同一快照上完成。两个快照都带根 Directory.Build.props，SDK 10.0.404、Release、PostgreSQL 18。本轮使用模拟业务数据，仅执行定向测试。

候选 114/114，主线 11/11。9 个复核回归分别为 9/9。原卡 15 个定向用例全部在本轮产品树通过。下表每个分组对应一份 TRX，组之间按测试实例去重。编译输入、逐例结果和旧失败出处分别见原件目录中的 probe-inputs.json、trx-index.json、regression-origin.json。

### 不变量和修复

| 验收 | 文件及行 | 组合与观察 |
| --- | --- | --- |
| 特权函数的固定名称解析 | 20261130090000_EngineeringBaselineSourceFences.cs 第 49、72 行 | 两个已安装的 SECURITY DEFINER 函数均为 pg_catalog, pg_temp，读取覆盖清单用 pg_catalog.pg_trigger。普通调用会话创建与私有围栏同名的 TEMP 表，读写两种锁均落到真实围栏 OID。系统目录使用安装定义与真实目录回查取证。 |
| 写者等待由调用方决定 | 同一迁移第 52、86 行 | 写侧直接取 ROW EXCLUSIVE。读侧 SHARE NOWAIT 遇在途写报 40001。六族组件都检验读先到、写先到与重读。真实 FreezeAsync 与六族业务写全部通过。配置撤回先行时无新基线。 |
| 路由与资源来源的错误优先级 | EngineeringBaselineTechnicalSourcesV1.cs 第 17、63 行。EngineeringRoutingOwnerV1.cs 第 71 行 | 普通及基线调用均先围栏和就绪，再核对象。缺对象且就绪失败两例同为 503。三个资源调用点保留各自的版本解析器及普通路径的调用顺序。 |
| 修订 CAS 零行 | EngineeringRevisionStoreV1.cs 第 158 行 | 普通修订继续原写入序列。真实冻结后继必须先推进父头，再登记后继原件。故障注入同时验证普通路径及后继的 412，原有并发 CAS 与前滚后的真实后继另有定向覆盖。 |
| 部门归属 6 项 | WorkCenterOwnerPostgreSqlTests.cs 第 189 行。ReplenishOwnerPostgreSqlTests.cs 第 243 行 | 旧迁移重放替换全库 mapping_validate()。复核第 3 组中，工作中心旧迁移先于币种三例，补充指示旧迁移先于文件三例。两份旧定义都缺这三个对象分支。在各自库里重放，两租户仍同库。事后从原测试实例只读核实，共享库的三个分支均在、两个旧定义各在独立库。详见 post-run-catalogs.json。 |
| Plate 与工具关联种子 2 项 | PlateMoldSourcePostgreSqlTests.cs 第 191 行。ToolAssociationPostgreSqlTests.cs 第 454 行 | 原异常终止在 ERP/WMS 全租户权限种子的 SaveChanges，复核用例分别运行了 17 分 33 秒和 57 分 39 秒。两个种子实现、SaveChanges 与主线同 blob。本轮把测试输入固定在单例独立库，保留真实种子与断言。两侧 Plate 均为 1 租户、41 项菜单动作、31 项角色动作。工具关联均为 1、190、127。旧场次的具体 PG 等待事件缺原件。 |
| 工程产品 HTTP 1 项 | EngineeringProductOwnerPostgreSqlTests.cs 第 27 行。AuthenticationStatePostgreSqlTests.cs 中的 AuthenticationApiProcess | 复核超时发生在登录。用例、请求时限和登录辅助代码与主线相同。本轮两侧各单独启动一个 PG 和一个用例，均为 1 租户、1 用户、5 项菜单动作、4 项角色动作。整个用例主线 00:00:10.3143440，候选 00:00:11.7582832。这次对照未重现 15 秒请求超时。未重放历史大组负载。 |

### 主线与候选写入对照

| 场景 | 主线 | 候选 |
| --- | --- | --- |
| UOM 原生写者，调用方 lock_timeout=0 | 11.5 秒持锁窗后提交，12634 ms，独立读回 | 同一持锁窗后提交，11775 ms，独立读回 |
| Space 同一候选站点写真 | 在 Space_Site 上等待，冻结提交后写入并独立读回 | 在 source_guard_site 上等待，冻结提交后写入并独立读回 |

上述四份 TRX 对应 PG 日志均无锁超时消息。候选的 Space 业务用例同时计入六族组。其他来源 Store 在常规事务继续沿用原表锁，owner-paths.json 登记逐文件的 R2 和 R3 来源与锁语句，两个拼接行分别保留 FOR SHARE 和 FOR UPDATE。R3 产品树的差异审查见 scope-review.json。DEV-2 的 WP11-02 差异交集为空。

### 定向计数与 SHA-256

| 原件组 | 通过/执行 | TRX SHA-256 |
| --- | ---: | --- |
| candidate-business | 6/6 | `28d558feaccdba027c841e41a43a33ca0a9c72e70c44ca366e29372066ab4c84` |
| candidate-dept | 6/6 | `3c12252d5651c17660b7358effcb1cee9e2ce3327423258183e390edca2f56bc` |
| candidate-engineering-http | 1/1 | `73a3cdb8eaaa69a6c9015668f7b65ed218684dbd567e5c6d1799f48f8362c754` |
| candidate-families | 7/7 | `a384163836970a166f85a2883414c23b2db49f9877182345574cff4741c5572a` |
| candidate-freeze | 9/9 | `554d1050b55015949131277939b798efe12272c5900ab85e420166f6ef787220` |
| candidate-originals | 4/4 | `05f2e9f194dac87bd667621d97949c3364d7aa5a1dba2c261621874b39eaa37d` |
| candidate-plate | 1/1 | `997274f00819921ad6926fc40eeccd3933f6a1ddb87eae638f7470b6540b673f` |
| candidate-revision-store | 12/12 | `570ae6a06864360eb48f79ea51eb4bdb25521b6354dadc7644805460f4a6db09` |
| candidate-routing-store | 14/14 | `71f2d75899c9895a63d20246a44bb6e6e968152061788c3cdbf2f34ce9dd372d` |
| candidate-site-store | 16/16 | `33d9145a6668751ca62576506e9ed67b3990723d995a494c1b990b101092528b` |
| candidate-source-order | 7/7 | `9c6de38a0a86cceba6e48dd060078d2d2bd6f3c3b1969738979ddcf57bf82cfd` |
| candidate-tool-seed | 1/1 | `d945fe0f09f6cfe13bf42ba506fdf161ed3ea7e06c13a5db233aee3ccd5dca76` |
| candidate-uom-store | 28/28 | `88db164fc372655183be86469277ac15e3f170087d5bb67a13cc0b8a7ef2bbbd` |
| candidate-uom-wait | 1/1 | `68d6630b6d3a3069dec3be0af3a492c75f61b95ebf990759ab6c3afd17fe23b6` |
| candidate-upgrade | 1/1 | `b54305029cb7cfe4c71f7a56847e11f821d3c673e5f5e179b6415a5e9aee4ced` |
| main-dept | 6/6 | `a3f1bf8061418f120cbee6e73cf65824cc40ae5308a7e45ed206a2538480c328` |
| main-engineering-http | 1/1 | `b5d11753cb2fa9c2dc4509ff1476b4d3e24df455c4a87007bfe464de78c7454f` |
| main-plate | 1/1 | `00155d01e4489c8bda1e1a733d41234dfd5f5128838f33b68a98e8a19550ca9a` |
| main-space | 1/1 | `7254e509968bbc67307be25fbbad4689fb7ccb6137820b090f1c8ad776a548aa` |
| main-tool-seed | 1/1 | `92f61b784e99266a50fa898b683a17b57bac10b50a93cbf6dc608482adcabc95` |
| main-uom-wait | 1/1 | `7056f73036967572b22a6d360e6ce4915d95bd6408535711d0c9387b645cf378` |

原件目录为 `D:/CP6-test-artifacts/WP05-12/exec-20261201T031723Z-r3`。对照和候选的分组、端口、代码树、命令及起止时间记录在各组 run.json。9 项原断言逐例核对见 original-assertions.json。C 盘快照、编译目录及 21 个隔离 PG 已回收。执行侧 R3 交接时 DEV-1 保留，分支仅本地提交。内部制造大原件跨 OA 上限仍为 NOT_RUN，接续 Main ITER/OA 大原件准确引用/分包协议。原 AC 其余出口沿用本报告前文。

截至汇总原件的保守累计用时 40,839 秒（上轮 35,193 秒、本轮 5,646 秒，自 03:17:23 UTC 起连续计入）。最终提交和远端回读后的秒数见 handoff-r3.json。

系统目录同名 TEMP 表直接调用仍为 `NOT_RUN`。总控接受已安装函数目录与查找路径的核验，以及普通登录下与私有围栏同名时锁命中真实围栏的实测。[总控裁定](#总控裁定及剩余出口)
