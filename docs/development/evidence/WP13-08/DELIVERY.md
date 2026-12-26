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
- 复用现有租户 Target 锁和原生证据锁登记。预留仍先锁 Model、Version、heads。准确 Definition、READY/ADOPT、截点和完整库位读门均由 WMS 复查。以设计与原版的位置并集核对全目标，逐项比 S/B/L、正式决定、依赖、父子、别名、能力与前驱。没有正式分区依据不拆目标。FULL 缺项标记 REVIEW_REQUIRED，DELTA 仅对有前驱证据的遗漏项 KEEP，无删除或自造线枚举。首次有明确初始依据才用 INITIAL，后续沿已提交 APPLIED 原回执还原基线。
- 旧位置发布号和正 int64 修订原值分列。线型采用 `CP6.Space` 与 `space-location-publication`，schemaVersion 为字符串 `1`。完整成员和操作各最多 2000。无批准时只报告已知字段字节下界，不能视为已通过完整信封限额。提供完整输入后按原 WMS Source、Decode 校验规范域、顺序与原字节，完整 UTF-8 信封最大 2097152 字节，技术分包不得绕过。分别保留原件字节、原生 PlanHash 与规则版本、源快照、raw SHA-256、sourceContent、manifest、memberManifest、producer request/intent 与各版本。说明只影响请求，技术前检换键不改变同截点的业务意图。WMS semanticDigest 仍由接收端决定。旧接收端仍对照旧发布号，未证兼容时不交付。

### 乙段验收覆盖与未覆盖

以下为代码和用例位置，**均未运行**。甲段既有通过记录只证明甲段输入。乙段未构建、未启动数据库、未运行测试或 Actions。

| 原验收 | 本步实现与定向用例 | 仍需核实 |
|---|---|---|
| PUB01–04 | 完整目标在分页前判断，沿用甲段授权、情景和游标约束。见 `SpacePubManifest_preview_cloned_source_exact_cut_hidden_subkeys_and_invalid_lineage` 与 `SpacePubPreview_` | 复测来源变化、零写、撤权与过滤。丙段核冻结拒绝 |
| PUB05–08 | FULL、DELTA、同版异内容和实际前驱，旧批次未改。见 `SpacePubManifest_whole_scope_mapping_dependencies_aliases_and_predecessors` | 复测零效果，丙段核原件不被覆写 |
| PUB09–13、23 | 仅源意图、映射、完整范围、分包、前驱和 WMS 未知分栏。见上述范围用例及 `SpacePubManifest_whole_limits_precede_transport_and_strict_roundtrip` | WP10-50、WP13-09/10 负责实际采用、复用 L、原键与晋升 |
| PUB14–22 | 本步不提交决定、不投递、无停复用或恢复入口 | 丙丁段核 19–21 的源端原键与回查。WP13-09/10、WP10-51、WP13-11 核其余消费及停复用 |
| PUB24–27、R2 /cases/0–2 | 权威映射、同码异 ID、原始与规范域、最大值、非法版本和历史头。另见 `SpacePubManifest_strict_revision_lineage_and_wire_numbers_have_no_effect` 与 `SpacePubManifest_exact_committed_head_rejects_history_and_savepoint_writes` | 丙段加永久引用、存储和恢复，丁段核历史显示与 S5。R2 /cases/3、4、6、7–8 保留原出口 |

本步的隔离用例仅把外部批准和前驱材料用于内存合同核对，不代表生产签发或 WMS 已采用。未确认可用的生产批准或独立分区授权，不补默认值。上列六条直接和七条间接下游全部保持原依赖。

### 全量结束后的定向验证

待主总控另派。脚本及项目清单保存在 `D:/CP6-test-artifacts/WP13-08/b-20261226T153008Z/`。用 `run-b.ps1 -Step <组名> -Head <完整候选提交>` 逐次经 heavy-guard 执行。先 `build`，再按 `manifest`、`preview`、`source`、`target`、`adoption`、`writer`、`unit` 分组核对。主测试复用 Release 输出，单作业、隔离 PostgreSQL。无命中、未执行或失败均不算通过。第二步须核对实际候选、发现数与 TRX，并保留失败及修订后的对应证据。
