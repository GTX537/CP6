# WP10-61 库存移动的实际质量使用、撤回屏障与并发恢复

DEV-2 在 `codex/wp10-61` 上从 `81d4d775f8c9045cc234af4fa4a7f7f7ec419450` 开发。范围为 Stock 来源过账已登记的普通 MOVE，来源仅为已提交采购收货。移库审批、在途收发、生产产出及部分作废后的重新激活不在本次交付。没有 HTTP、页面、迁移、生产角色或台账变更。

## 业务原件怎样对应

|核对项|依据与拒绝条件|
|---|---|
|出生与叶|沿用 WP10-60 的 root_identities、收货 results 和 executions。按根回到收货、Part、原库存操作、IN 请求、ScopeTag 和采购来源，拒绝当笔新写、来源不全和已作废叶。|
|免检|原 QualityBasis 为 EXPLICIT_SKIP，持有的 MAIN_QUALITY 原件与当前 NONE 或 EXEMPT、Ground、映射及无任务族相符。免检根不占用检验决定。|
|需检|原收货状态 PENDING，取得当前任务及提交的观察、专业决定、已提交的收件和应用。每行必须 RELEASED，决定的 Owner、编号、版本、摘要都匹配。未应用、已重开、已撤回、工程失效、不在 ACCEPTED 内或与开放义务重叠均不准入。|
|范围与用途|库存动作 MOVE，质量作用 ORDINARY_STOCK_USE / MOVE_OUT。按根合并多地点出腿的半开区间，按原 Mapping 投影至规范坐标，逐段核单位、离散性与覆盖。入腿只核守恒。保留实物原质态、货主、单位和召回门，不将 Pending 改写成 Passed。|
|实际库存结果|原命令与执行、首意图、环境、主体、回执和语义摘要相互绑定。按冻结的请求、清单、授权行、换算、容量和别名重算计划，对照每行两腿的原文、账户、增减量、流水及 root_legs 的确切区间。原命令别名只供恢复。|
|使用与影响|以 Stock 消息号和原命令号组成 OwnerIntentKey，沿用 QAP UseKey。QAP 保存双坐标、业务摘要及库存回执，IQC 反查索引保留决定、同一 UseKey、GuardDigest、出腿范围和库存原件。撤回读取已提交的使用集合，影响事件继续引用历史决定。移动先赢会使在途撤回审批的 UseDigest 过时，原审批必须拒绝。重新冻结、独立复核后才能形成覆盖该次移动的撤回决定。|

## 同一事务与锁序

Stock 外层持写围栏及 Scope。批量沿用仓库、位置、来源、PO、RFQ 或直接包、PR、到货、收货、IN 和执行地址前缀，再核 FX、税务和工程依据。历史回放和来源已拒绝时均不领取使用资格。采购原件按 Part 排序，先定位全部来源和映射。在 HoldCommercialDecisionsAsync 的回调里收齐程序、专业资格、R5 写资格和应用原件。按域排序持全部共享目录，再取一次政策头，最后按 Part 锁任务和空位。商业核对、观察更正及撤回沿同一方向进入，写方在锁任务前取强目录。已持政策头后不再调用单根的 FinalCurrentGuardAsync，不回取采购前缀，不升级目录。

任务锁内重验快照、专业审批、当前决定、映射、族和开放义务。原取批访问器用于第一笔写入前和提交前的复核，整批期限沿用同一个已提交切点。质量结果访问器只在外层库存终检执行，避免写前要求结果。先写库存、容量、流水、双腿、事件、执行和命令绑定，再按决定写 QAP 和 IQC，终检在原连接核两份实际写入并复读库存结果。最终授权返回后，库存外层再用数据库时钟检查四类移动证明、所有采购商业依据及政策期限的交集。确定失败由库存外层回滚，提交结果未知时保留原编号查回。

## 后续出口

|任务定义的直接依赖方|需接入和实测的业务场景|
|---|---|
|WP08-06|MAT 自有移动保留材料责任和原 Claim。消耗走 CONSUME，不重复经调拨记量。|
|WP10-10|正式调拨 T12 预核、T13 生效，Stage、Stock 和双方回执同事务。开工前处理 WP10-60 记载的占用终检重复查询。|
|WP10-11|按原发出和实到地点区分在途发出、收到和召回，重新核用途，收到不重复签发出库使用。|
|WP10-18|整树移动一次交齐各桶和成员，验证任一成员不合格时全树零新增。|
|WP10-19|暂存 MOVE 使用本入口，拣货和 SHIP 各走原动作与结果。|

WP10-15 的生产产出、WP09-13 与 WP09-14 的作废重评不在上述五条直接依赖边内。本卡不新增检验总体，不激活作废叶。

## 每行查询与普通角色

查询数按代码中实际的数据库调用计，未做吞吐基准。增加同一来源根、同一容量域的一行或若干段，新增质量逻辑增加 **0 次 SQL**。有需检根的每批移动在外层授权后新增 1 次数据库读钟，与行数无关。PrepareInspection、AdmitInspection 和两级登记按需检根执行，按行只做内存筛选、摘要和双腿核对。整批的任务清单及暂存检查合并在原期限查询内。旧的占用终检仍有行数乘以占用数的复核，归 WP10-10 的开工条件。

每个需检决定记录时和终检时各一次 R5 结果读取。每次取命令绑定 1 次、结果与执行 1 次、全部 legs 和 root_legs 各 1 次，普通库存披露再取流水序列 1 次、地点、流水和库存可读范围各 1 次，另按实际容量操作组每组 1 次。若增加新的容量操作组，两个读取阶段合计每份决定多 2 次。没有随每个 Claim 重取决定、来源锁或结果的循环。以上只分解成功结果核对段，不含既有 R5 收件、应用、池、权限和专业依据的按根查询，也不代表整个过账的查询总数。

复用 [WP10-60 交付记录](../WP10-60/DELIVERY.md)第 276 行的部署前核对项。新增路径要求核实以下普通角色权限，未接触生产 ACL，未给生产角色授权。隔离库功能通过不能证明生产登录已有这些权限。

|环节|需核实的读取、写入和锁权限|
|---|---|
|库存和采购前缀|既有 Scope、Stock 写围栏，PO、GR、IN 的登记函数、行及表锁，工程文档、主数据及专业资格读取。普通查询不足以替代行锁所需的 UPDATE 或表锁所需的相应权限。|
|IQC|cp6_wms_iqc_v1 的 tasks、observation_events、dispositions、deliveries、effect_uses 读取，effect_uses 插入与终检读取，原任务咨询锁。撤回方沿用 impacts 写入权限。|
|QAP|cp6_quality_policy_v1 的 revisions、source_originals、family_cuts、task_contexts、effect_uses 及所引专业原件的读取，目录和政策头的原锁，task_contexts 的冲突检查及插入、effect_uses 插入与复核。|
|结果与应用|cp6_main_owner_v1.operations，cp6_stock_posting_v1 的 root_identities、executions、outbox、command_keys、results、legs、root_legs、pool_writes，库存、地点、流水、cp6_stock_return_v1.movement_sequences 和 cp6_capacity_v1.operations 的读取，以及原过账写权。各模式还需 USAGE、相关函数 EXECUTE 和租户可见范围。|

## 验证环境与边界

证据根为 `D:/CP6-test-artifacts/WP10-61/exec-20261228T151847Z/`。本机 PostgreSQL 18 隔离库，端口 55471–55479。十项目 Release、/m:2，测试采用 run-cp6-tests.py、--no-build、--jobs 1、单组 900 秒，构建与测试逐次经 heavy-guard。测试使用原短夹具、模拟的外部商业与专业签发者、四类移动证明及测试角色。真实执行 PostgreSQL 事务、采购收货、IQC 注册与决定、Stock 收件应用、QAP、库存、容量、命令登记与影响引用。样本和测量使用已有短夹具写入。回包丢失及中止通过测试拦截器或数据库异常注入，不代表真实网络故障或自然死锁。

不跑全量、未触及的 HTTP 或页面、生产 IAM、真实库迁移、部署和 Actions。不声称生产专业提供者已经就绪。未改变权限或身份目录、角色迁移、旧入口注册和生产授权。

## 验收与证据索引

所有新增用例位于 CP6.Tests/Erp 的 StockMoveQualityUsePostgreSqlTests.cs 和 StockMoveQualityRacePostgreSqlTests.cs。下表用例省略共同前缀 `WP1061_`。分组的 summary.json 核期望数、发现数、执行数和跳过数，逐例证据见 results/p001.trx。legacy-post 和 window-impact 另有 p002.trx。

|原验收|覆盖及核对项|定位|
|---|---|---|
|AC-TRANSFER-002、003、018，AC-QAP-047、097|两根，一根在两个地点出库，三个选段生成六条库存腿。核目标增量 12、组回执、QAP 与 IQC 的相同使用键、决定、两套坐标和库存摘要。混入小数量豁免根只增加一份使用。|TwoAppliedRootsTwoPlacesOneUsePerDecision、ExemptPeerDoesNotConsumeAnotherDecision、AssertMoveUse|
|AC-QAP-048、054，AC-IQC-099|移动先赢后撤回，验证影响事件引用原使用、原命令可查、新移动被拒。提交确认丢失后新连接查回，别名可读但不能产生第二份使用。|WithdrawalSerializesWithPosting、WholeRetryLostReplyAndAlias|
|AC-QAP-046、049、050、102，AC-IQC-033，AC-TRANSFER-087|撤回先赢、测量更正重开和技术依据失效时不等通知即拒绝。仅收件、本事务应用、过期或撤权、错叶、错版本、第二根含拒绝段、专业来源缺失不留效果。|WithdrawalSerializesWithPosting、MeasurementReopensBeforeNewUse、ReceivedOnlyOwnApplicationLocksAndEngineeringControl、SecondRootAndResultFailuresRollBackEverything、LastAuthorizationWaitMustNotOutliveInspection|
|AC-QAP-051、052、053、114|同号异体，别名不能冒充原命令，缺腿、同量错区间、空结果、错命令、未登记结果读取器、第二份索引写失败、保存点重取、两种事务中止及丢确认。对照库存与容量快照、命令、结果、事件和两级索引。|SecondRootAndResultFailuresRollBackEverything、ReceivedOnlyOwnApplicationLocksAndEngineeringControl、WholeRetryLostReplyAndAlias|
|旧动作|采购独立预核、原隔离与撤权回放、来源出库和消耗、双占用移动、单根 IQC 应用、普通占用与消耗、保存点、最终使用复核。|legacy-post 的 8 项和 legacy-iqc 的 5 项|

## 失败依据及复验

|阶段|证据及处理|
|---|---|
|red|用实际已应用决定过账，旧入口报 STOCK_MOVE_QUALITY_USE_REQUIRED。保留 red.cs 和 red/results/p001.trx。|
|build-1、build-2|Json 与命名空间重名。改成显式使用 RmaFormalStoreV1.Json 后构建通过。|
|first、first2|原商业夹具以 UnixEpoch 为收货日，只覆盖前后一天。终检按实际数据库时间拒绝，符合规则。仅对新移动夹具将模拟商业截止时点设为已发布政策截止时点，实测两项通过。|
|build-3、build-4、proof|构建中追加的反例未进入 build-3 的测试程序集。用便携式 PDB 的源码校验值定位，保留 build-3-use.cs，将补充反例并入尚未实测的第二根用例。重新构建后两项通过。|
|race|5 项中 2 项通过。移动先提交时，撤回在串行化历史查询的授权围栏遇到 40001。将原键查询移入原有三次上限的整笔重试，不改变读权。另两项的第二个模拟来源没有旧计划，错误地期待异体冲突。修正为先验证不可读的 404，再补齐可读原件后验证冲突。|
|build-window、window-red|新增最终等待探针，模拟最后一次数据库时钟跨过采购和政策期限。原有写前和提交回调中的时点不能覆盖之后的授权等待，原本应拒绝的移动提交了。增加库存根的共同有效期核对。|
|build-final、final|7 项中 6 项通过，含两种中止重试、重启查回、混合免检和最后读钟。移动先赢的撤回已能继续执行，旧审批按 UseDigest 被 CONTENT_APPROVAL_STALE 拒绝。保留这项业务检查，补验按新影响范围重新审批。|
|window-impact|新增共同期限后，三项实际移动用例、旧地点类型窗口跨层复核和普通查询无额外取数两项回归全部通过。|
|build-reapprove、reapprove|只调整移动先赢后的测试步骤。旧撤回审批拒绝，重新冻结后使用摘要发生变化。独立复核并撤回后，原影响引用与库存回执保持一致，下一次移动被拒。定向筛选 moveFirst=True，1 项通过。|

## 最终取证

按用例最后一次适用结果去重，**26 项通过，0 失败，0 跳过**，含 10 项新增和 16 项回归。cases.json 保存历次结果，verified.json 列出采用的逐例原件。逐组对照发现、执行和跳过数，并核对 summary.json 和 TRX 的文件摘要。失败原件原样保留，不能将含失败的整组记为通过。

|采用来源|采用项数|适用范围|
|---|---:|---|
|legacy-post、legacy-iqc|8、5|原动作和独立预核。后续调整只涉及等待中止后重新查询 IQC 原键、受管实际使用的最终期限及新测试。|
|race|1|测量更正后 REOPEN 拒绝。未发生需要重试的事务中止，且拒绝在最终期限之前。|
|final|6|两种事务中止、撤回先提交、混合免检、最后期限、旧 IQC 审批与丢确认。|
|window-impact|5|三项新增多根、应用和回滚验证，另两项为旧地点窗口回归。|
|reapprove|1|移动先提交后重新审批的双连接验证。|

build-final 十项目 Release 为 0 错误、316 个警告。最后只改撤回用例，build-reapprove 为 0 错误、239 个警告。两个构建的源码校验清单仅 StockMoveQualityRacePostgreSqlTests.cs 不同。最后一次编译的 16 个变更源码均与 PDB 中的校验值一致，改动文件无编译警告。

本次只交付 DEV-2 本地提交。交付期间本地跟踪的 origin/main 前进到 `1fe60b4434de2b07b76d1e9b5a419e30b3b72c61`，与本卡无同路径改动。验证针对派工基线加本卡变更，未合入新主线，未推送、创建 PR 或释放席位。
