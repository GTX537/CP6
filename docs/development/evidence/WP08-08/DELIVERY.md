# WP08-08 最终产出、分批授权与制造检验总体

DEV-4，分支 `codex/wp08-08`。开工基线 `984f003f8e3ae31d885813f1252133837ddf3b23`。依据[任务定义](../../task-definitions.json)第 15579–15665 行、[单卡计划](../../task-plans/WP08.md#wp08-08)、[产出规范](../../../design-handbook/modules/MES-OUTPUT-01.md)第 36–133 行及[原验收目录](../../assessments/20261011/catalogs/operations.json)第 60957 行起。只交付普通 PRIMARY 最终候选的提供方。未关闭 MES-OUTPUT-01、109 项原验收或任何下游目标。

## 事实和边界

1. 生产原件在 `cp6_mes_exec_v1.events`，WO 已采纳决定在 `cp6_mes_wo_exec_v1.decisions`。准备命令只选根和执行命令。服务按冻结工艺关系找生成工序，核已提交命令、实际分段、输出目标、Basis、代次和准确的 WO 事实。无决定时返回 `WAITING_WO_FACT`，不写确认、不生成引用，可补齐后按原键续办。仅有运输 ACK、旧报工汇总、工单 CompletedQty 或自填数量都不能生成产出。
2. 准备事务完成来源复核后，使用 PostgreSQL 时钟签发 60 秒计划，主日志与本域命令当场互证。确认按事务开始时刻核期限，并复核原计划摘要、采纳原件和当前限制。原键重放不续期。生成工序的一代完工只占一次原物理域及稳定发生。用 GOOD 原段作物理坐标、制造原范围和产出坐标的等长映射。DEFECT 留在原范围。分区必须完整、连续、不交，序列为一个整单位。标签不参与身份。一次写入原命令、审计、最终身份、原范围、共享额度、质量总体和 WO、SUP、QA 发件原件。
3. `OutputSupplyCutV1` 从已提交 WO 的 SUP 交接和生成工序事实读取。来源后继已到、采纳滞后或旧版失效时给 UNKNOWN，数量为空。累计事实取当前版。已转入产出后按原坐标替换，不能再加上旧在制。质量可用量仍为空。专业供给聚合由 WP06-05 采用。
4. 工序质量上下文仅证明当时下达的 IPQC 义务。最终检验按完整 OUTPUT、实际基线、用途、版本和单位冻结。已有当前专业政策时投递 `OUT-QA-SOURCE-1`，初版无未来收货。无最终政策时保留实际产出与完整总体，标记 `QUALITY_POLICY_UNKNOWN`，不签新 Grant。既不推 PASS，也不把收货或制造完成视为既成事实。
5. 入库申请由 IN 原入口登记并提交 OWNER_CALL。按原 Actor 和 RequestKey 回读原文，核环境、摘要、准确 OutputRef、行、站点、单位、目的地、用途及范围。授权结果固定同一 allowance、每次独立的执行键和叶，以及含六字段 receiptSource、receiptLineKey、根内区间的 receiptSubject。源 [40,100) 对应该次根内 [0,60)。二者不能相互替代。
6. 原键查证使用已提交本域行及主日志，逐次核当前工单、报工、现场、专业原件和相关动作。确认中止才整笔同键重试。未知结果仅查原键，查无结果不能自动重发。授权原件中的 HELD 是历史签发状态，最终用前须同连接复核。
7. 关闭只封原请求。IN 已永久关闭且在同请求门确认无授权绑定、无库存计划及终态时，未发为 NOT_RESERVED，未派送的 HELD 可按准确区间 FENCED_NOT_SENT。其余为 FENCE_ONLY，不返额。后续真实派送、Stock 原终态、库存执行别名的完整闭锁和缩量后继仍需责任方联验。

## 入口与锁序

|入口|合同和最终核对|
|---|---|
|POST `/api/mes/output/v1/plans`、`/declarations`|封闭正文，工单与报工真实权限，独立 output.read、output.declare，多段另核 output.split。|
|GET `/api/mes/output/v1/{root}/plans/{operation}`、`/commands/{operation}`、`/outputs/{id}`|准备、确认和已提交产出各按原键查回。查无、越域与不可披露走同一隐藏错误。|
|POST `/internal/mes/output/v1/grants`、`/grants/original`、`/grants/close`、`/grants/close/original`|另核 output.receipt 及 IN 读取范围，新效果核 post。读取 IN 原请求，不接收自填库存证明。|
|`HoldForReceiptAsync`|仅进程内。校验外层原生写事务、准确 Grant 与完整 subject、WO 当前资格、专业政策、关闭门。不自行提交，不调用库存过账。|
|`SupplyForExecutionAsync`、`SupplyAsync`、`PopulationAsync`、`InspectionSourceAsync`|按相同读门提供当前代表、产出发件原件、完整检验总体和有政策的独立检验来源。|

权限动作仅登记，不自动授权角色。普通写入沿用 OperationsOwnerV1 和 ScopeAuthorizationFenceV1。WO 根复用 HoldExecutionRoot。EXEC 源由 WorkOrderExecutionAdoptionV1 按 measurement、basis、work 顺序持有，再进入 OUTPUT 互斥和 IN 请求门。锁登记沿用 OwnerAdmissionLocksV1，保存点回滚后重新取锁。入库方必须在来源门前预取 Stock Canonical 和叶，按既定顺序完成细资源及 IN 写集。本卡没有打开 Stock 执行适配器。

## 写者台账

|范围|基线或新增写者|处置|
|---|---|---|
|报工与计量|ProductionExecutionOwnerV1.RecordAsync、ProductionExecutionLedgerV1.Append|原 EXEC 仍是唯一计量写者。按已签工艺和物理身份取候选，不重报工。|
|旧工序|ProductionResultService 的 Start、Suspend、Resume、Report、Complete、RecalculateProcessHours，ProductionResultService.Owner.cs 的 RequireLegacyProduction|已登记下达根沿用既有拒绝。未登记走原合同。未改旧报工 DTO、状态机、查询、工时或补偿入口。|
|旧自动和委托入库|InboundService.Owner.cs 的 CreateFinishedGoodsFromWorkOrderAsync、ReceiveCompletedAsync → ReceiveFinished → InboundService.cs 的 CreateFinishedGoodsFromWorkOrderCoreAsync|查到同租户下达根时，在旧 CompletedQty 生成之前拒绝。沿原授权读取源单，未登记保留旧规则。|
|旧手工入库|ConfirmReceiptAsync → ConfirmOwnedReceiptAsync → RequireReceiptSources → ConfirmReceiptCoreAsync|指向受控工单时拒绝。无工单号或未登记的手工分批仍走旧合同，不能据此创建 FINAL_OUTPUT。|
|IN 原请求及 Stock|InboundReceiptProtocolV1.RegisterProductionAsync、PrepareProductionAsync、CommitWithinOwnerAsync，StockPostingSourceLedgerV1|只读取已提交申请和原调用。未改 IN 的库存写者，未向生产注册模拟适配器。ProductionInboundView.vue 保持原 IN 操作。|
|新增产出|FinalOutputOwnerV1、FinalOutputLedgerV1|独立只追加 schema，命令和业务行同事务，来源域与代次唯一，分区和 Grant 不再消耗执行量。旧原件不回填、不删除。|

## 迁移和专业来源

前滚迁移 `20261222223000_MesFinalOutputV1` 增加 commands、outputs、deliveries、grants、closures。强制租户 RLS 并复用原不可变触发器，目录仅登记五个触发器和一条迁移。业务原件授权随工单、执行、工单采纳、主日志的直接共同角色，涉及 IN 的授权和关闭表另需直接持有 IN 请求读权。写入另需采纳、日志共同写权。

短例以 WP08-07 的 PrepareExecution 提供已登记的隔离工程、预约、下达、材料计划、资源和现场专业输入。最终检验专业来源仅在测试构造时传入，绑定 DEMO、租户、Actor、版本、真实生成发生与范围。授权、事务、EXEC 计量、WO 采纳、IN 登记、原命令、关闭、审计与恢复执行真实路径。长例单独用实际签署、建单、质量审批、资源占用和下达，模拟现场及专业输入。生产没有默认专业来源。只有已部署的真实来源才能授权后续动作。

## 剩余出口

按任务定义的 14 条直接依赖逐项列出。WP09-06 是后续专业采用，未列作直接依赖。

|责任卡|剩余采用或联验|
|---|---|
|WP05-22|受测对象、样件与原始证据登记。|
|WP05-24|专业评价、复测和设计确认所需实际原件。|
|WP05-37|量产反馈的真实群体、配置和归集。|
|WP06-05|真实在制、产出、采购及库存事实的跨阶段去重、资格与供给快照。|
|WP08-09|更正、缩量、全执行集合闭锁、声明和制造完成。|
|WP08-12|真实时间槽、暂停和绩效分窗。|
|WP08-14|报工更正、迟到及 Basis 后继和副作用恢复。|
|WP09-05|过程与最终任务、检验覆盖、测量和复核。后续 WP09-06 负责专业应用。|
|WP10-15|正式地点、Stock 锁图、分批实际收货、派送和关闭证据、回写及检验映射后继。|
|WP11-40|按事实、范围和准确成本来源归集。|
|WP11-41|多产出分配、计划及凭证结转。|
|WP14-05|制造、追加料、报工、质量入库与领料联验。|
|WP14-08|跨 Owner 撤权、提交未明、迟到和恢复联验。|
|WP14-09|旧写者切换、存量来源及应用回退演练。|

## 验证与复用

详见[原验收分配与修订](AC.md)。证据根为 `D:/CP6-test-artifacts/WP08-08/exec-20261222T222318Z/`，各组的命令、退出记录和 TRX 分别为 `<组>.cmd.txt`、`<组>.end` 和 `<组>/results/p001.trx`。每次经 heavy-guard 独立取锁。十项目 Release、/m:2，测试用 run-cp6-tests.py、--no-build、--jobs 1，隔离 PostgreSQL 18，端口 55972–55980，结束后监听数为 0。

|证据组|执行结果与适用输入|
|---|---|
|build1、build2|首次缺少 Mes 服务命名空间，补齐后十项目通过。初次排队时补齐的用例和合同以取锁前 build1.defect.input 为准。|
|scope、races、sources|首组 2/3，另两组 3/3、4/4。两工序各 100、仅 ACK、40/60、两个 60、同键异体、准确坐标、在制滞后、保存点、外层回滚、双连接、收货身份和关闭、跨租户与撤权有实跑证据。|
|catalog、regression、unit|目录与身份依赖 2/2，旧生产入库、IN 原协议及 WO 生成证明 23/23，权限与旧服务等 33/33。|
|build3、forward|scope 的前滚例在设置角色写入样本时将空字节作为结果，触发 22P02。仅将该样本改成有效 JSON，再构建并单跑前滚 1/1。按 reuse.txt 核与 build2 的其他输入相同。|
|long|首次真实长例在确认时返回 OUTPUT_PLAN_EXPIRED。准备耗时 149.417 秒，签发早于耗时的来源终检，返回后立即确认也已过期。未计通过。|
|build4、window|调整签发时点与计划落库校验。最终构建 313 个警告、0 个错误。精确输入差异见 final-input-diff.txt。按影响复测 ACK、提交后丢应答、保存点并新增实际等到过期的探针，4/4 通过。其余路径复用前述结果，未重复跑相同输入。|
|long-fixed|原长例在变化后的签发路径上 1/1 通过，耗时 5115.8965 秒。实际签署、首根建单、质量审批、下达、开工、报工、完工和 WO 逐版采纳，确认 2 件按 1/1 分区，缺最终政策保留完整产出。阶段时钟见 long-fixed/work/permission-consumption-p001/wp0808-phases.tsv。|

累计 75 次执行，含 2 次已定位的失败及 3 项因签发输入变化而复测的成功用例。按不同用例计，最终通过 70 项，未跳过。未另跑全量、浏览器、真实库或远端验证。测试步骤含排队共 12473.81 秒，两轮真实长例占其中 10351.60 秒，超过实际总用时三分之一的目标。只保留一条真实长流程，首次失败后按变更输入复测。

## R1 关闭单按原申请复核当前库区

首轮独立复核 FAIL。同一工单分两次入库，A 的关闭编号与 B 的申请一起提交时，服务只核了 B 的读权，随后比较 A 的关闭正文。调岗后只负责 B 的管理员因此收到 409。R1 的查询和重复提交共用 `ResolveClose`，执行方验证通过。独立复核范围和时间见“再次接合与单卡登记”。

|入口|本轮核对的先后顺序|
|---|---|
|关闭查回与同键重放|FinalOutputOwnerV1.Receipt.cs 第 212–230、233–238、269–274 行。先核工单、动作和可读地点，写入先取编号锁。FinalOutputLedgerV1.cs 第 46–63 行按租户、根、操作人、关闭编号和种类关联已提交的关闭行、命令及原日志，排除当前事务。以保存的申请通过 Receipt.cs 第 24–54 行的产出、IN 申请及目的地检查，成功路径保留提交时复核。查无编号的查询也走读门并在比较前隐藏。当前不可读和查无同为 404、相同正文和 no-store。可读时按 IN 引用规范化后核原输入，同体返回原回执，异体为 409。新关闭仍须持写权限并核原调用。|
|产出确认|FinalOutputOwnerV1.cs 第 134–148、263–290 行。查回先核根和读取动作，再按原命令关联已提交的产出，复核工单事实及专业披露权。重复确认先取原结果、披露原产出，再比较正文。顺序已满足，未改。|
|入库授权|FinalOutputOwnerV1.Receipt.cs 第 24–54、91–104、143–154、187–189 行。按操作人及申请键读已提交 IN 申请，核其实际目的地后再比完整引用。授权按该申请行和产出定位，不能另指定一个关闭编号。沿用原顺序。|

### R1 接合与验证

代码提交 `27048ef6e76c8161d6bb9f384c039c144235e569`。按接合时读取的 `JOIN.txt` 普通合并 `4f92cab0d8ac281e089b099718f15b9347423f05`，受测提交 `2a384275d465a8c38d3ab0fe8e12d29b7338029e`。仅身份目录迁移列表冲突。保留双方 2554 个触发器、787 个函数和 374 条按时间排序的迁移。Program.cs 自动合并，相对接合对象只多本卡服务注册。未改 WP10-26 业务和登记。

证据根为 `D:/CP6-test-artifacts/WP08-08/r1-20261223T033109Z/`。各步单独经 heavy-guard，十项目 Release 构建使用 /m:2。测试用隔离 PostgreSQL 18、--no-build、--jobs 1、每组 900 秒。用例名、原件摘要及复用见 `verification-c1.json`、`reuse-c1.json`。每组命令、退出记录和原件见 `<组>.cmd.txt`、`<组>.end`、`<组>/results/p001.trx`。

|证据组|实测结果|
|---|---|
|red-build-c1、red-close|保留上段未提交用例。修复前构建通过，原步骤 1 项失败。TRX 第 11–17 行对应 FinalOutputRecoveryTests.cs 第 127 行，预期 404，实际 409。上段 red-build 只等锁，无成功记录。|
|build、close|接合后一次构建，313 个警告、0 个错误。关闭及披露 4/4。FinalOutputRecoveryTests.cs 第 60–138 行覆盖大写 UUID、可读异体、调岗、零可读地点、恢复权限和不增记录。第 89–109 行经控制器和异常过滤器逐字节比较响应并核 no-store。|
|sources、window|5/5 和 3/3。并发、保存点、回滚、旧快照、前滚权限、在制滞后、缺陷范围、ACK、计划签发及原键恢复通过。60 秒仍按确认事务开始时刻判断，见 FinalOutputOwnerV1.cs 第 112、166 行。|
|catalog、permissions|目录与依赖 2/2，MES 权限 12/12。使用 CP6_CORE_REVIEW_OUTPUT 生成，两个 JSON 均与受测提交逐字节相等，见 catalog-compare.json。55972–55980 结束后监听数为 0。|

接合后 26 项通过，0 跳过。复用首轮 regression 23 项、unit 中未重跑的旧服务等 21 项、long-fixed 1 项。FinalOutputReleaseTests.cs 第 20–105 行走签署、下达、执行、采纳、准备和确认，未调用授权或关闭。测试文件和 FinalOutputOwnerV1.cs 均未变，账本只新增 ClosedRequest，原 Original、Append、Publish 字节未变。接入的套件迁移只增加套件计划域和对应菜单动作，两项服务独立注册。目录和迁移组合已在本轮短例另验。长例复用首轮 5115.8965 秒结果，未在接合树重跑。未修复复核环境停库超时，未做全量、页面、实际库存应用、真实库迁移或远端操作。

保留上表全部下游和 [AC 分配](AC.md) 中的未覆盖场景。R1 首次登记因 ENG-BOM-01 第 5 条开放缺口仍由本卡负责而校验失败，草稿未提交。

## 再次接合与单卡登记

首轮独立复核 FAIL。2026-12-23 05:25:55 UTC，R1 代码及首次接合通过独立复核，结论截至 `f538df5241791a4ed069e95f63ddf02f290b04c5`。本次按派工普通合并 `917dd11b8e877989dc19ef2091a9834bb7369b79`，受测提交为 `fe636bc28f1d2634eef387e4dac8c29c52ae4fdb`。仅身份目录末尾迁移列表冲突。按时间合入预留组、库位采用与最终产出迁移，保留接合对象目录及本卡五个触发器。相对接合对象，Program.cs 只增加本卡服务注册。未改本卡产品逻辑、测试及任务定义。

证据根为 `D:/CP6-test-artifacts/WP08-08/ledger-20261223T053810Z/`。各步经 heavy-guard 单独取锁。十项目 Release 构建一次，313 个警告，0 个错误。隔离 PostgreSQL 18 使用 55972–55980，测试均为 `--no-build --jobs 1`，每组上限 900 秒。命令及结果见各组 .cmd.txt、.end、results/p001.trx 和 verification.json。

|组|本次结果|
|---|---|
|replay|开启生成输出，1/1。仓内生成器重放 376 条迁移，得到 2563 个触发器和 795 个函数。目录和依赖两个 JSON 与受测提交逐字节相等，见 catalog-compare.json。|
|catalog|关闭生成输出，目录及身份依赖正常校验 2/2。重放和校验使用同一测试方法的不同分支。|
|final|前滚及关闭 4/4。FinalOutputMigrationTests.cs 第 11–83 行核旧原件、直接授权与撤组。FinalOutputRecoveryTests.cs 第 26–138 行核未派送返额、撤权同体、原键重放。FinalOutputPostgreSqlTests.cs 第 184–254 行核 40/60 同谱系、只封闭不返额和查回。|

以上 7 次执行对应 6 个不同用例，0 跳过。端口结束监听数为 0。复用范围见 reuse.json。R1 其余 8 条短例和 12 项权限证据、首轮 23 项回归、21 项旧服务等用例和 1 条长例只沿用原树已验证的本卡行为。已核对本卡源文件、测试及关键依赖，建单工序投影提取为函数后五项赋值一致。新增排程读路径未进入最终产出，预留组及库位采用超出本次验证。未重跑权限反射全集、长例、全量或页面，未验证新排程入口、实际库存执行或远端采用。

开发有效工时为首轮 14575 秒加 R1 2884 秒，共 17459 秒，返工 1 轮。首轮复核 1716 秒，R1 复核约 1556 秒，本次接合登记另计。按主控裁定，ENG-BOM-01 第 5 条缺口仅将责任卡改为未完成的 WP14-05，由制造报工、质量、入库整链联验核对逐产出真实事件、数量更正、质量和批次谱系。缺口文字及 14 个原场景保持不变。ENG-BOM-01、MES-OUTPUT-01 保持开放，原 109 项分配和 14 条直接下游不变。

本次接合、说明与登记仍待独立复核。台账两项 SHA 均指登记前的本卡说明提交。主控推送后须经独立复核 PASS，随 #1509 受保护合入 main 并回读确认后，单卡 DONE 才生效。
