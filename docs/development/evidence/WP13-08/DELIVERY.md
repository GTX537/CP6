# WP13-08 甲段 · 完整预览与发布编号预留

基线为 Main `58076cd52f9565f298f67607dd8ef1dd29d481cd`。本段只提供预览、预留与按设计版查原。源批准、封存、交付和晋升仍关闭，整卡及下游未放行。

## 使用与边界

在独立的 `/api/space/publications/v1` 下，四个入口均拒绝外部主体。模型读取沿用 `space:model:read`、当前会话和设计站点门。预留还要求菜单 900 的 `source:publish` 定义和当前显式授权。种子不自动授给管理员，遇到缺定义的悬空授权时保持关闭，清理后方可登记。原有 `model:publish` 及旧设计 OpenAPI 清单保持原义。

|入口|输入和结果|
|---|---|
|POST `previews`|给出 siteId、modelId、versionId、expectedContentRevision、expectedPublishedVersionId（首次为 INITIAL）、targetDefinitionRef（warehouseId、targetId、version、digest）与 manifestKind（FULL_SNAPSHOT 或 DELTA）。返回全量问题、诊断资格、校验与能力、写门及模型修订、差异页和 previewId。|
|GET `previews/{id}/items`|重复核实原件，按 objectType、action、floorLogicalId、blockingOnly 筛选，limit 1–200，nextCursor 续页。主体、组织、筛选、条数、版本或实际摘要变化须重新查看。|
|POST `reservations`|提交 previewId 与 previewDigest，按准确输入再算一次。生产草稿可预留，情景版拒绝。返回 identity 与新的 freezeContext 字段，明确尚需源批准。|
|GET `versions/{versionId}/reservation`|只依赖当前模型读权和站点，按版取原身份，撤写后仍可查。不存在、跨租户与撤读同为无差别 404。查无不证明未提交。|

[规范原文](../../../design-handbook/contracts/platform-engineering-contracts.json) 第 6245 行要求“旧preview内容修订失效仍拒绝”和“重复preview共用此reservation”。同一租户和设计版永久占一槽。新内容修订须重新预览，原 publicationId、publicationRef、publicationVersion、reservationRef 与初始预留版本不变，绑定新摘要的 contextRef 随之更新。每个独立发布身份的首版为字符串 `1`，与设计版号、旧库位发布号及逐位置修订号分域。版本废弃、软删除或物理删除时，同事务置墓碑。禁止擦除、复活或回收给别版。

## 数据与事务

- `SpacePublicationFreezeService` 在现有 Space Serializable 事务中按模型读权与站点验证，Core 参加者共用连接和原事务。权限在入口和提交前复核。仅预留请求先取得租户 Target 协调锁，然后依次保护模型、版本与写门。仅确定回滚的 40001 和 40P01 整笔有限重试，提交未知按版查回。
- 真实验证引擎复算内容，匹配版本、内容修订、哈希、规则、适配器及能力。未有匹配运行时只比较对象，不虚构 ValidationRun 或 PlanHash。旧对象差异逻辑和写门未决检查提取为共用方法。按逻辑号展示前后值、变化类型及问题。FULL 缺项需复核，DELTA 遗漏保留。
- 预览在普通来源、仓库与完整库位读门内读取已提交的定义和观察。缺范围或缺证据时返回 UNKNOWN 或 503，不补号，不输出正式映射或接收决定。只展示旧 `Space_Location.Version` 与已记录的逐位置修订及差异，不据此判断可交付。局部诊断与最终发布分开，`requiresSourceApproval=true`，`canPublish=false`。
- 唯一 Space 前滚为 `20261225010000_SpacePublicationFreezeV1`。预留及其索引只跟随已有冻结原件直接角色，未改 Core 迁移目录。原件与 Main 审计同事务写入，原件回读核对顶层事务和日志。未写 Binding、WMS、现行指针、版本状态、内容修订或验证摘要，未引入新 outbox。旧发布页、旧批次、反向采纳及运行态物化入口均保留。

## 验收分工与剩余出口

|原 AC|甲段范围|其余验收归属|
|---|---|---|
|PUB01、02、03、04|预览无业务写，改稿旧预览失效，筛选不缩全集，情景诊断与禁止预留|乙丙补完整目标及冻结拒绝，丁接入原页面|
|PUB05、06、07、08|完整快照缺项和增量遗漏的显示语义，拒绝旧摘要，不改旧部分结果|乙丙固定清单及同版冲突，丁复验旧批次|
|PUB09、10、11、12|仅核准确目标定义与成员覆盖|乙补源意图、映射和原子范围，WP10-50、WP13-09 联验采用及复用|
|PUB13、14|批准、采用及运行态分栏，未知不作成功|丁、WP13-09、WP13-10 交付及运行态恢复|
|PUB15、16、17、18|无停止操作|WP10-51、WP13-11 停用、拒绝和恢复|
|PUB19、20、21|同版唯一预留、并发重试和丢回包查原|丙丁补 SOURCE_FREEZE 原键、异体与归档缺口，WP13-09 补交付和续传|
|PUB22、23|固定模型指针及修订，不晋升|乙丙固定前驱，WP13-09、WP13-10 补采用和晋升|
|PUB24、25、26、27|逻辑号匹配，旧号与源修订分列，无来源销毁|乙丙补 S/B/L 对应、原始与规范摘要、来源保留|
|R2 和 R1|R2 /cases/3 仅预留身份，/6 仅预留回查。复用 WP13-02 永久门、WP13-04 外部边界|乙补 0–2，丙丁补 3、4、6、7–8 与 R1 S5 正反，交付、克隆、晋升和停止由对应后继卡验收|

|task-definitions.json 直接下游|仍需交付|
|---|---|
|WP13-09|准确冻结原件、固定目标及交付恢复合同|
|WP13-11|原发布、完整目标、停止后继及成员保护依据|
|WP13-12|不可解冻绑定、准确前驱和后继草稿槽|
|WP14-07|源批准、完整发布与跨域实际采用证据|
|WP14-08|撤权、未知、迟到及恢复全链实测|
|WP14-09|旧写者围栏、迁移与回退演练|

间接下游为 WP13-05、10、13、14、15、17 和 WP14-10。批准签发、撤销、分区依据、完整清单上限和各目标真实采用均未在本段交付。没有生产审批模拟放行、真实环境迁移或远端采用。

## 本轮验证

证据目录为 `D:/CP6-test-artifacts/WP13-08/a-20261226T051844Z/`，以下路径相对该目录。所有重步骤经本机 heavy-guard 逐次串行。最终 `release.slnx` 收全 13 个项目及引用，`release.log` 显示全部输出到 Release，/m:2、0 错、336 条警告。新入口、动作和迁移的静态存在性探针由基线 11 项缺失转为候选 11 项命中，见 `red.log` 与 `green.log`，不计入业务测试。

|组与 TRX|发现与执行|本轮结果|
|---|---|---|
|`preview2/results/p001.trx`|1 个 PostgreSQL HTTP 用例|1 通过。真实 IAM 与设计站点、WMS 定义与来源、验证引擎、全量与旧游标、情景、四并发请求、40001、提交丢回包、改稿、撤权与跨租户同体。|
|`migrate2/result.trx`|1 个隔离库用例|1 通过。原件前后相等、五项精确历史、直接 ACL、撤组、双连接与保存点、作废及防改写。|
|`space-first/result.trx`、`core-first/result.trx`、`repeat/result.trx`|各 1 个独立空库用例|3 通过。两种安装顺序、幂等脚本执行两遍。|
|`gate/results/p001.trx`|2 个冻结门回归|2 通过。原件、保存点及旧写门。|
|`permissions2/results/p001.trx`|71 个发现条目（48 个方法），含参数行共 109 例|109 通过。精确入口权限、控制面外部主体与既有种子回归。新动作的真实授权及悬空授权在 preview2 另测。|
|`plan/result.trx`|6 个差异引擎用例|6 通过。复用原对象差异顺序及计算。|

最终合计 **122 通过、0 失败、0 未执行**。安装与运行均用本机隔离 PostgreSQL，原有纯单元及种子回归按原夹具执行。所有隔离实例已停止，10:07:21Z 检查本轮证据目录无 postmaster.pid，55471–55479 无监听。

旧结果单列。首份构建清单遗漏传递项目，顶层为 Release 而部分依赖输出 Debug，旧权限组 110 例不计入最终结果。仅编测试项目时因旧 Release 引用缺控制器报错，见 `fixture.log`。旧 `preview/results/p001.trx` 在测试准备时误写已发布快照，已改为先建全量再发布。旧 `migrate/result.trx` 在合法作废时报 23514，原因是更新前比较了尚未计算的生成列，已改为更新后核对并在违规时整笔回滚。原始证据保留，最终测试按实际 Release 引用及修订输入重验。

测试输入为隔离租户、模拟站点、历史来源与设计数据。首笔序列化失败经库内探针触发，提交回包丢失由客户端收包后在解读前抛错模拟。未注入物理断网，未执行生产迁移、全量回归、旧页面浏览器回归或跨仓采用。独立控制面沿用现有审计过滤器，旧 OpenAPI 清单和客户端文件未改。未单跑兼容探针宿主，五项历史由新迁移用例直接核实。

## 乙段第一步 · 逐位置修订与完整清单

本段从甲段合入点 `e129beed7190aade9896a0234bd9b3899c6ff446` 开始。只交付源端判断、内存清单和待执行的定向用例。丙段需在决定事务中重算并核对预览，取得独立批准和正式前驱后才可一次写入。本步不单独落库，不增加迁移、写入口、角色授予或生产模拟批准。甲段预留的既有写入行为不变。

### 预览与来源

- 原 `targetDefinitionRef` 可同时增加 `precheckId` 和 `cutDigest`。未指定仍能诊断，缺前检不产生完整清单。只传一个、空 GUID 或摘要格式错误返回 400。隐藏对象保持原读门，附属目标或来源不可见仍为 UNKNOWN。模型不可读、跨租户或不存在沿用相同 404。预览增加 `boundLocations`、`manifestOperations`、`minimumEnvelopeBytes`、`manifestDigest` 和 `memberManifestDigest`。不返回原件、映射决定或受限位置。计算均先于筛选和分页。
- 用同一 PostgreSQL 事务内的验证原文、设计快照、物理位置、已提交源观察和准确 WMS 前检形成证据。原始观察按租户、站点、逻辑号查最新序号，核登记事务、准确修订、操作原件和来源内容。设计原件与物化父版分别采用原写者的逐位投影。未改克隆沿用原修订。缺位置、设计不符、头已变、越界和读权缺口不算完整。有记录但原版本或位置修订不合法时返回 422 `SOURCE_LOCATION_VERSION_INVALID`，保留原 lineage。严格线型非法返回 400。
- 复用现有租户 Target 锁和原生证据锁登记。预留先取 Target，再锁 Model、Version、heads。准确 Definition、READY/ADOPT、截点和完整库位读门均由 WMS 复查。以设计与原版的位置并集核对全目标，逐项比 S/B/L、正式决定、依赖、父子、别名、能力与前驱。没有正式分区依据不拆目标。FULL 缺项标记 REVIEW_REQUIRED，DELTA 仅对有前驱证据的遗漏项 KEEP，无删除或自造线枚举。首次有明确初始依据才用 INITIAL，后续沿已提交 APPLIED 原回执还原基线。
- 旧位置发布号和正 int64 修订原值分列。线型采用 `CP6.Space` 与 `space-location-publication`，schemaVersion 为字符串 `1`。完整成员和操作各最多 2000。无批准时只报告已知字段字节下界，不能视为已通过完整信封限额。提供完整输入后按原 WMS Source、Decode 校验规范域、顺序与原字节，完整 UTF-8 信封最大 2097152 字节，技术分包不得绕过。分别保留原件字节、原生 PlanHash 与规则版本、源快照、raw SHA-256、sourceContent、manifest、memberManifest、producer request/intent 与各版本。说明只影响请求，技术前检换键不改变同截点的业务意图。WMS semanticDigest 仍由接收端决定。旧接收端仍对照旧发布号，未证兼容时不交付。

### 乙段验收覆盖与未覆盖

下表为第一步的实现及待测清单。第二步实测和属性修订复验见下文。

| 原验收 | 本步实现与定向用例 | 仍需核实 |
|---|---|---|
| PUB01–04 | 完整目标在分页前判断，沿用甲段授权、情景和游标约束。见 `SpacePubManifest_preview_cloned_source_exact_cut_hidden_subkeys_and_invalid_lineage` 与 `SpacePubPreview_` | 复测来源变化、零写、撤权与过滤。丙段核冻结拒绝 |
| PUB05–08 | FULL、DELTA、同版异内容和实际前驱，旧批次未改。见 `SpacePubManifest_whole_scope_mapping_dependencies_aliases_and_predecessors` | 复测零效果，丙段核原件不被覆写 |
| PUB09–13、23 | 仅源意图、映射、完整范围、分包、前驱和 WMS 未知分栏。见上述范围用例及 `SpacePubManifest_whole_limits_precede_transport_and_strict_roundtrip` | WP10-50、WP13-09/10 负责实际采用、复用 L、原键与晋升 |
| PUB14–22 | 本步不提交决定、不投递、无停复用或恢复入口 | 丙丁段核 19–21 的源端原键与回查。WP13-09/10、WP10-51、WP13-11 核其余消费及停复用 |
| PUB24–27、R2 /cases/0–2 | 权威映射、同码异 ID、原始与规范域、最大值、非法版本和历史头。另见 `SpacePubManifest_strict_revision_lineage_and_wire_numbers_have_no_effect` 与 `SpacePubManifest_exact_committed_head_rejects_history_and_savepoint_writes` | 丙段加永久引用、存储和恢复，丁段核历史显示与 S5。R2 /cases/3、4、6、7–8 保留原出口 |

本步的隔离用例仅把外部批准和前驱材料用于内存合同核对，不代表生产签发或 WMS 已采用。未确认可用的生产批准或独立分区授权，不补默认值。上列六条直接和七条间接下游全部保持原依赖。

### 第一步留存的验证计划

第一步交回时等待另派。脚本及项目清单保存在 `D:/CP6-test-artifacts/WP13-08/b-20261226T153008Z/`。用 `run-b.ps1 -Step <组名> -Head <完整候选提交>` 逐次经 heavy-guard 执行。先 `build`，再按 `manifest`、`preview`、`source`、`target`、`adoption`、`writer`、`unit` 分组核对。主测试复用 Release 输出，单作业、隔离 PostgreSQL。无命中、未执行或失败均不算通过。第二步须核对实际候选、发现数与 TRX，并保留失败及修订后的对应证据。

### 乙段第二步与属性修订复验

第一步的待测记录保留为历史。第二步证据在 `D:/CP6-test-artifacts/WP13-08/b-20261226T153008Z/`，各组目录以提交全号区分。三个输入各构建一次，均为 Release、316 条警告、0 错误。首轮 `66e32c99c` 的清单组 4/5，夹具误向未激活仓写库位。改用已绑定仓和独立库位后，`14d922b01` 的清单组 5/5。该提交的预览组 0/1，四个并发预留中，首笔注入回滚后又可能连续遇到三次权限根竞争，最后一个请求耗尽四次尝试。

`c7b01ca12` 将预留写从最多四次改为最多五次整笔尝试，含首笔。仅对确认回滚的 40001、40P01 重开事务，重查授权、预览及原件。读仍最多四次。超时和提交未知均不进入此循环，按设计版查回。封存另按丙段的原键协议处理。该输入的预览 1、源身份 18、目标 12、采用 3、改稿 7、单元 18 全过，复用上一输入的清单 5，七组合计 64/64，零失败、零跳过。

独立复核在 `2f913c96d` 重现只新增 `Custom/Temperature=4 C` 时内容和位置摘要都变了，仍把修订 7 计作当前绑定。原件为 `D:/CP6-test-artifacts/WP13-08-VERIFY-B/ReviewVB.cs:413–446`、`probe-events.txt:4` 和 `manifest-probes/results/p001.trx`。本次在 `46f29d163` 合并树上修正，未改写旧提交。

- 设计写者在原事务中把本次属性变更应用到草稿投影，保存后再与实际内容核对。写者、预览与封存共用 `DesignRowsAsync`。按租户、版、Location 和逻辑号取有效行，以 PostgreSQL 的 `C` 排序规则按名称空间、键排序，每项同时保留值和可空单位。属性行号、来源引用和物理顺序不参与比较。空集合拼接空数组，旧 JSON 数组字节和摘要不变。有属性时只比较含属性的摘要。物化父版必须与克隆逐位相同，设计观察还须匹配准确版本、摘要和原生标签。历史原件不回填。
- 有观察但不匹配时仍展示历史修订，状态为 `STALE`，不能计入绑定。准确前检下报告逐位 `SOURCE_BINDING_MISSING`，筛选楼层不会隐藏缺口。Ready 且验证有效也不能据此取得批准对象，封存返回 422 `SOURCE_MANIFEST_INCOMPLETE`，不写绑定、发布、目标、来源引用、命令、待发记录或审计。没有给 Excel/CAD 新增签发权限。测试以域对象模拟未签发变更，并用原设计写者在隔离库内提交批次，未实跑导入作业。
- 无前检的预览在 Serializable 快照中沿原读门核验仓站、全仓范围、定义、历史决定和成员，不取租户目标协调锁，仍报 `TARGET_PRECHECK_MISSING`。有前检时在查定义前取锁。预留和封存仍在写根先取锁，旧采用接口仍按原路径取锁。双连接用例让独立事务持有目标锁，带历史映射的预览在释放前完成。旧编辑、旧发布与反向采纳的请求和响应合同未变。
- 性能留作后续。独立复核对 1980 个位置实测，带前检且每位一条观察为 6574.41 和 6874.37 毫秒，每位八条为 9262.60 毫秒。历史较深时无前检也变慢。见原复核 `probe-events.txt:7–13`。本轮未优化历史查询或重测大样本，不能据此推算生产分位。

本轮复测包括下文丙段的封存、交错和恢复组。代码为 `dbcfc7af386c937fc718f7e38aba5d3b9cc09b01`。证据根为 `D:/CP6-test-artifacts/WP13-08/br1-20261227T032057Z/`。十项目 Release 构建一次，316 条警告、0 错误。七组共发现、执行、通过 **54 条**，失败和跳过均为 0。清单 6、预览 1、源身份 18、改稿写者 7、封存 8、封存交错 9、恢复 5。各组见代码提交号目录下对应的 `.ok`、`summary.json` 和 `results/p001.trx`，汇总及原件摘要见 `verification.txt`。八次交锁前均无端口监听。

`SpacePubManifest_ReviewVB_AttributeOnlyChange_MustNotInheritSourceRevision` 实测原样克隆绑定 1，只加属性后绑定 0，值改、单位改和软删除均给出缺口。恢复原内容仍能核对原观察，写者提交新增、更新和删除后分别取得修订 8、9、10。相同修订异内容由 `SpacePubManifest_whole_scope_mapping_dependencies_aliases_and_predecessors` 拒绝。`SpacePubFreeze_attribute_gap_on_ready_clone_rejects_before_approval_without_writes` 实测拒绝前后写集相等。其余 15 组比对用例源码、主测试脚本和原 TRX，沿用历史 340 条通过记录，见 `reuse-inputs.json`、`reuse-counts.txt`。它们未在本轮重跑，未计入 54 条。

## 丙段 · 源批准、一次封存与原键查回

从 DEV-2 的 `3c342272d1a3c63aa4970916d5e81c355d2308f7` 接续。本轮只写代码、用例及静态检查。下表不登记运行通过。未开生产批准、交付、实际采用、晋升、停复用或页面。

### 入口和决定

- `POST /api/space/publications/v1/publications` 使用单个 `Idempotency-Key`，原样保留 1–80 个字符。正文为 versionId、previewId、previewDigest、contextRef、expectedContentRevision、expectedWriteGateRevision、sourceDecisionRef（owner、id、version、digest）及 reason。创建返回 201，已提交原件返回 200。入口先核模型读权，避免旧写权或票据过期挡住同键回放。新增命令在事务内要求当前 model:read、model:publish 和 source:publish，终检再次确认。外部主体无例外。
- `GET /api/space/publications/v1/operations/lookup` 只收 operationKind、targetKey、operationKey。使用可信租户、SOURCE_FREEZE 和 `source-version:{versionId}`，GUID 按值解析后统一为小写 D。原操作键不转 GUID。每个原键只对应一个已存 Main 日志号。规范请求保留原票据、上下文、期望值、决定和说明。异体返回 REQUEST_CONTENT_CONFLICT。异键按决定、固定全量快照、准确预览和前驱核意图，票据和说明不改变业务意图。等价命令关联同一发布与绑定，不同意图返回 SOURCE_INTENT_CONFLICT。
- `GET /api/space/publications/v1/publications/{id}` 读原件、信封原字节、批准依据与当前源前驱。两个读入口复用当前普通模型、会话及站点门，缺失和不可读统一隐藏。归档不齐或提交未知保留原键。只有 Owner 已确认回滚的 40001/40P01 整笔有限重试。提交未知只回查一次，查不到不补写。
- 预留的 approvalBinding 只在完整候选就绪时给出待签输入。批准来自 `IPublicationApprovalSource` 在原事务内持有的本地专业原件。精确比租户、站点、模型、预留、预览、业务意图及源和目标前驱，检查签发方、原生引用、受众、已提交事务、有效期及撤销。生产默认 `UnavailablePublicationApprovalSource` 返回 503。仅隔离测试模拟外部批准及旧发布方，批准原件标记 SIMULATED。没有持锁联网、自动授权或自签兜底。

### 锁序与写集

|入口|决定前顺序及保护|
|---|---|
|新封存|Main Owner 的 PhysicalSite/query 写事务取得原 IAM、公共图围栏。第一把域锁为租户 Target，随后 Model、Version、heads.lock_xact、匹配验证运行、站点、Floor、Location、WmsBin、draft.locations、controls。末锁后重算整份预览。持有准确批准后复用 FreezeOwnedAsync。终检再核当前会话、权限、批准、来源、前驱、验证、指针及命令。|
|旧冻结|已提交原键仍按原读权披露。新绑定同样先取 Target、Model、Version、写门，再核物理站点。共用 heads 登记，保存点回滚后重新取锁。|
|编辑、作业和旧发布|保留原资格、原始入口和永久门。未决写入拒绝封存。旧发布仍由 SpacePublishOrchestrator 检查写门、提交 Publishing，版本触发器咬合真实写点。交错用例用两条连接观察锁等待。|
|读原件及回放|当前读门后核原命令、Main 日志、封存、Binding、目标、来源条数和不可发送记录的关联。无批准服务或已撤写权仍能查原。|

新增 Space 前滚 `20261226010000_SpacePublicationSealV1`，保留旧五项和 Core 目录。seals 用模型锁、连续前驱外键和唯一序号追加。targets 固定完整源快照与清单信封，source_refs 留逐位置原文，commands 固定规范输入和日志号，outbox 强制不可发送。只跟随 bindings 直接角色，移除默认授权，拒绝更新、删除、截断和 Down。清草稿只在恰好指向本版时执行，分别保存原 RowVersion 和清槽后的实际值。版本仍 Ready，旧 current、内容修订和验证摘要保持原值。

现有 WMS 的 RequireDisjointHead 禁止目标重叠，乙段 Assess 要求未获分区授权时完整覆盖模型。当前允许的完整集合为一个正式目标。超限或需要分区时整笔拒绝。第二目标失败探针在首目标已写、待发记录尚未落库时注入第二次目标插入冲突，只证明要验证的回滚边界。没有模拟合法分区或放行多目标运输。

### 原验收对应

以下按 foundation.json 的 /targets/23 分列源端验收和后续出口。丙段已完成本地定向验证，乙丙段经 #1560 合入主线。丁段基于 `0f58cd6cedee34bf61f70921edaf91e206b34a5d` 接合，页面、HTTP 和隔离库证据见下方“丁段验证状态与剩余出口”。各段计数按各自输入记录。

|原 AC|本段检查点和剩余出口|
|---|---|
|PUB01|甲乙预览与真实来源全量复算，预览不写 WMS。|
|PUB02|编辑交错、验证或模型修订变化拒绝旧预览。|
|PUB03|只看楼层也检查全部位置及目标，缺成员拒绝。|
|PUB04|情景版拒绝封存。|
|PUB05|FULL 缺项沿用乙段问题，封存不删除成员。|
|PUB06|DELTA 遗漏仅沿已证前驱 KEEP。|
|PUB07|同槽异意图冲突，原件不可覆盖。|
|PUB08|旧发布与新封存互斥。丁段单独标明旧批次完成或部分成功均不能证明完整采用。|
|PUB09|源端两票据、两键同意图共一个 Binding。消费者 Canonical 留 WP10-50、WP13-09。|
|PUB10|重核映射和准确目标定义，消费冲突留 WP13-09。|
|PUB11|按完整集合和信封验限，保持原子目标。运输联验留 WP13-09。|
|PUB12|不改复用 L 或库存控制。真实消费留 WP10-50、WP13-09。|
|PUB13|源端 FROZEN、待授权、WMS 和 Runtime 未知分列。丁段页面仅在核对回执后显示“已封存，待授权”。|
|PUB14|不恢复 Runtime，留 WP13-09、WP13-10。|
|PUB15|库存和任务引用保护留 WP10-51、WP13-11。|
|PUB16|未知覆盖不放行停用留 WP10-51、WP13-11。|
|PUB17|迟到 UPSERT 防复活留 WP10-51、WP13-11。|
|PUB18|恢复必须生成后继，不重开旧取消任务，留 WP13-11。|
|PUB19|已提交回包丢失按原键回查同发布及绑定。交付和续传留 WP13-09。|
|PUB20|查无和归档缺口不重造身份。丁段在当前标签保留未决原键和正文，查无不重发。|
|PUB21|同键异体拒绝，原键优先于过期票据。|
|PUB22|不重做 APPLIED，不推进 current。后续晋升留 WP13-09、WP13-10。|
|PUB23|冻结内复核 source frontier、定义、cut 和 APPLIED 前驱。消费代次留 WP13-09、WP13-10。|
|PUB24|复用乙段同码异 ID 拒绝。|
|PUB25|原件保留 S/B/L 和准确映射，不互换位置号。|
|PUB26|保留 native、raw、sourceContent、manifest、memberManifest、生产者请求和意图各自的规范版本与摘要。|
|PUB27|原文和引用随封存永久保留，外部文件生命周期仍须原 Owner 验证。|

R2 /cases/0–2 复用乙段严格修订、最大值和旧号分域用例，3、4、6 用 SpacePubRecovery_，7–8 用 SpacePubFreeze_ 及 SpaceFrozen_。R1 S5 正反回归沿 SpaceS5_、Review1304 和外部主体矩阵。本段不新增外部披露。上文六条直接边、七条传递边均保持原出口。WP13-12 只可消费已提交永久绑定，WP14-07/08/09 保留采用、撤权恢复及迁移回退联验。

### 丙段实测依据

丙段第二步用 `c2-20261226T173428Z/run-c.ps1` 逐组持锁执行。覆盖封存、并发交错、恢复、清单、预览、写门、旧发布、验证、权限、门户、复核、迁移、两种安装顺序、重复安装、S5 和活动查询。已通过组的输入、用例和原件可在下列历史记录核对。生产批准来源、真实分区和跨仓采用仍须独立验证。

据本机派工目录 `WP13-08/RECEIPT-C.md:89–170`，丙段第二步最终输入 `ef1786b18332ecb8c6a8f8cd13cb5e2c67a0eb50` 的 17 组发现 287 项，展开执行 334 条，334 通过、0 失败、0 跳过，另有 4 条新库抽测。最初夹具和读取作用域问题及复验见该回执第 130–136 行，逐条验收见第 138–170 行。原件在 `D:/CP6-test-artifacts/WP13-08/c2-20261226T173428Z/` 的 rows.md、summary-c2.json 及对应提交目录。以上仅为丙段历史证据，未计入丁段。

## 丁段　发布管理页的独立封存

在 `/space/publish` 的 SpacePublishManagementView.vue 内加入 SpacePublicationFreeze.vue，独立选择设计版、目标定义、前检与清单类型。模型读权可诊断、翻页、按版查号及读取原件。预留另需 source:publish，新封存还需 model:publish。权限来自现有权限仓，外部主体继续由控制面拒绝。未改路由、授权、旧反向采纳、旧发布动作、批次状态、服务端产品代码或迁移。

页面保留全量问题和阻断数，旧发布号与逐位置修订分列。来源为 STALE 时，历史修订不能作为当前绑定，也不能据此封存。服务端能确认绑定缺口，未说明导入方式。页面据此作条件说明，若 Excel/CAD 只改了库位属性，即使导入成功且验证为 Ready，缺少匹配的新来源修订仍不能封存。用户可联系设计负责人核实来源修订后重新预览。

管理页沿用的版本列表只返回生产版，见 SpaceDesignV1Service.cs:134–138。组件收到 PlanningScenario 时按情景版显示，仅供诊断。本段未扩大版本列表或规划读权。

预留不代表批准。批准来源未配置时明确不能封存。已确认回执显示“已封存，待授权”，仓库采用和运行状态均未知。旧批次完成或部分成功均不能证明完整采用。原件已有目标信封字节及摘要，沿原读门下载，不另建清单入口。

### 改稿与恢复

下列文件除特别标明外位于 `cp6.web/src/views/space/lifecycle/`。usePublicationFreeze.ts 的 invalidate 统一作废序号和重试键。入口包括切站点、模型或现行版本变动、切设计版或内容修订及状态变动、修改仓库、目标、版本、摘要、前检、截点、清单类型及阻断筛选、修改批准编号、批准版本、批准摘要或说明、清空、重新预览、按版查号、权限或身份变动。翻页只沿原预览。改稿后不把旧回应展示在新稿上。卸载后旧面板不再处理原件。

发送前将身份戳、规范定位、原键、完整原请求和预期回执写入当前标签的 sessionStorage 并回读。无法保存则不发。刷新优先查未决原件。带站点参数时，只有当前站点最新一次范围加载成功或失败才结束首次等待。切站再切回也作废旧请求。旧响应不能写入模型、版本或活动，不能提示错误、提前挂载封存面板或启动深链验证。无站点或站点不匹配时仍可按原编号查回，无模型读权时不展示、不查询。换身份由组件及 auth/identity.ts 的 clearTabIdentity 清理旧身份记录。未提供跨设备或关闭标签后的恢复保证。

封存返回 503 SOURCE_APPROVAL_UNAVAILABLE 或 503 TECHNICAL_RETRY 时，未改稿可手动同键同体重试。改稿后收到这两类明确回滚，仅在当前仍有模型读权、身份未变、内存中的未决原件与标签内保存的原件仍一致时结清该记录。若原编号查回仍在途，同时作废该查询。若查回先返回 404，页面提示访问受限或找不到记录，隐藏预览明细和预留编号，保留未决原件及本地批准输入和说明，不据此认定仍有读权。随后明确回滚只结清原件，仍有写权且预览与预留上下文未失效时，用户可带新稿主动封存并使用新键。查回 401、403 或权限变动仍清理草稿。切版、清空等主动失效不会被旧响应撤销。

未决时只能按原编号查回，不自动重发。迟到的成功、未知、冲突或查无不能据此清除原件，回执不符仍保留原件。管理页的验证、预览、发布、活动详情、人工重试和历史回退也按各自的请求序号核对，切站或卸载后不再写回或继续轮询。

本次预留后尚未确认封存时禁用“读取原件和清单”，避免误读清空已填的批准说明。封存确认后可直接读取，已有封存也可按设计版查号后读取。

|回执比较位置|核对内容|缺字段处理|
|---|---|---|
|publicationContract.ts 的 matchesPreview、matchesContext|站点、模型、版、内容、现行指针、清单类型、目标及前检，两侧预览、预留、写门和批准绑定|必需值逐项核自有字段、类型和非空。可空前检须成对。初始指针仅接受明确空值对应 INITIAL。|
|matchesPage、sameFrontier|单次网络响应最多 50 条，合并后按筛选总数复核。续页序号递增，续页和预留的来源前驱均与原预览比对。|游标须显式返回，末页为 null。前驱修订和发布编号须在两侧自有，只有修订为 0 时编号才为 null。|
|validPending、matchesResult|身份与原定位、请求、预期发布号和版、内容、验证、模型、前驱、修订和两类清单摘要，另核绑定号、意图及待授权状态|两侧各自先验。缺失、空串、继承属性、非有限数和不安全整数均不能确认。逐位置修订始终为十进制字符串。|
|matchesOriginal|原发布与版本，已知绑定、修订、摘要、目标、投递号及原文|缺项或错配不展示清单。原文摘要由原件服务核实，页面不重签。|

### 丁段验证状态与剩余出口

第一步交付页面和用例，第二步守卫忙，未启动的验证均未计通过。第三步前端复验后，三份页面和两份身份用例去重共 77 条通过，两组类型检查通过。见 `D:/CP6-test-artifacts/WP13-08/d-20261227T082325Z/` 的 d2-attempts.json、d3-0-* 和 d3-1-*。各步按当时的输入分别记录，次数不累加。

第四步实测原件在 `D:/CP6-test-artifacts/WP13-08/d4-20261228T115701Z/`。各次构建与测试经 heavy-guard，隔离 PostgreSQL 和宿主只在持锁期间运行。以下只计各组最终输入。

|检查|实测结果|原件|
|---|---|---|
|页面与类型|封存 43、发布管理 7、旧发布 12，共 62 条通过，无失败或跳过。两组类型检查分别覆盖 9 个文件加项目声明、565 个根文件，均退出 0，无诊断。|red.out、red-import.out、red-scenario.out、red-refresh.out、pages.out、freeze-final.out、management-final.out、types-refresh.end、refs-refresh.end|
|Release|13 个项目一次构建成功，337 条警告、0 错误。含仓外浏览器夹具的 1 条断言写法警告。|release.slnx、browser.targets、build.out|
|SpacePubHttp_|发现及通过 8 条，无失败或跳过。外部主体拒绝 7 条，隔离库 HTTP 1 条，含原键查回、撤写后回放、撤读与不存在的子键逐字节同体。|http-run/summary.json、http-run/results/p001.trx 和 p002.trx|
|历史复用|丙段 permissions 182、portal 8、review 53 条均通过。既有用例与对应读取、过滤器、权限种子和门户输入未变。新增外部拒绝由本轮 SpacePubHttp_ 覆盖。历史结果不重复计入。|reuse-inputs.txt、reuse-diff.txt、reuse.json 与丙段 TRX|

浏览器使用隔离 Chromium、Vite、实际 Vue 页面和本机 WebApi。模型、生产版列表及封存接口经测试进程转交真实宿主，批准仅来自测试工程的隔离夹具。站点选项、前端权限及身份切换、旧活动和旧反向采纳响应用测试数据。情景版由仓外页面向相同组件传入隔离库真实版本，预览仍由宿主计算。没有运行生产登录、实际 Excel/CAD 文件导入或旧采纳写入。

- `gap2-ui/observations.jsonl` 和同目录中英文截图记录 Ready 版的 5 个对象、2 个阻断问题。仅看阻断显示 1 行，问题数不变。切到情景版后迟到的生产版响应未覆盖新结果。旧 Completed、PartialSuccess 和反向采纳的导入与跳过分别展示。
- `seal2-ui/observations.jsonl`、`sealed-zh.png` 和 `database-ok.txt` 记录 59 个对象按 50 和 9 分页、清空后拒收旧页、预留、封存 201 和读取原件 200。核对了发布号、绑定号、目标、原文摘要及两份清单摘要。现行版、Ready、内容修订、验证摘要、运行库位和仓位未变，只有一份绑定和一条待授权且不可发送的发件记录。
- `loss2-ui/observations.jsonl`、`pending-en.png` 和 `recovered-en.png` 记录截断封存回包后撤写留读，刷新先按原编号查回 200，未重发。撤读后原件返回 404，更新前端权限后面板隐藏。
- `absent4-ui/observations.jsonl` 和同目录中英文截图记录预留失联后按版查号、缺批准来源 503 后不自动重试、手动同键同体重试和换身份后不再恢复。独立情景库位无来源时显示无法核实，未补修订。第四步改稿后未展示旧错误，但迟到的明确回滚仍遗留原编号，刷新查无且无法重新预览。第五步修正此项。

四组浏览器检查没有页面异常。控制台错误均对应两次主动截断、两次 503 和两次 404。最初在响应头前断开连接时观察到浏览器网络层再次发出请求，见 `absent2-ui` 和 `loss-ui`。后续在收到响应头后截断正文，确认页面进入未知状态并按原编号恢复。此结果不保证底层网络只投递一次。

第五步针对独立复核发现的迟到回滚补验，原件在 `D:/CP6-test-artifacts/WP13-08/d4-20261228T125152Z-d5/`。沿用第四步已构建的宿主和夹具，仅运行以下增量。

- `red.err` 和 `overlap.err` 记录修复前的 8 条失败。两种明确回滚各覆盖改说明、切版、清空，另有预留阶段误读原件、回滚与查回交错。修复后 `pages.out` 记录封存 59 条、发布管理 7 条全部通过，无失败或跳过。未改稿手动重试保持原键和正文，改稿后主动提交换键，迟到成功、未知、冲突、查无和已替换记录均有对照。两组类型检查见 `types.end` 与 `refs.end`，均退出 0，无诊断。
- `rollback-ui/observations.jsonl`、`rollback-zh.png`、`preview-zh.png` 和 `database-ok.txt` 记录同一组真实浏览器验证。缺批准来源时暂缓交付宿主的 503，改说明后释放响应，新说明保留，重新预览返回 200。封存只发送一次，刷新未查旧编号。除预期的 503 外无控制台错误，页面异常和网络失败均为 0。封存写集、现行版、Ready、修订、验证摘要、运行库位和仓位均未变。

第六步针对查回与回滚、切站与范围加载的返回顺序补验。原件在 `D:/CP6-test-artifacts/WP13-08/d6-20261228T131706Z/`。

- 修复前 `red.err` 和 `extra.err` 分别记录 9 条和 3 条失败。修复后 `pages.out` 记录封存页 64 条、管理页 20 条全部通过，无失败或跳过。两种明确回滚均覆盖先查无、保留新输入、结清原件和主动换键。另核查回受限和撤读清理。两站正反顺序和旧站失败均只按新站查回一次，已核实的绑定和新站版本得以保留。另核切回原站、验证、预览、活动详情、发布及回退迟返。
- 两组 `vue-tsc --noEmit` 沿用第五步配置，仅调整缓存目录。`types.end` 和 `refs.end` 均退出 0，无诊断。第六步仅做组件和类型验证，未重跑浏览器、.NET 或数据库验证。

原 AC 以本页前表和丁段回执逐项对照。六条直接及七条间接依赖保留原出口。生产批准、Excel/CAD 导入事务签发新来源修订、运输、仓库采用、运行态和晋升均未在本段交付。
