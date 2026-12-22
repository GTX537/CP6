# WP08-19 工单采纳车间执行事实与按版查证

DEV-2 使用登记别名 WP08-19x，分支 `codex/wp08-19x`。基线 `1c4e358e57cf11b06891805bf7b93ac6e857ec0f`。范围依据[任务定义](../../task-definitions.json)第 16502–16629 行、[工单设计](../../../design-handbook/modules/MES-WO-01.md)第 61、87 行及[产出设计](../../../design-handbook/modules/MES-OUTPUT-01.md)第 56 行。

## 从执行到工单

EXEC 的 `WorkOrderDeliveryAsync` 只从已提交命令、原回执及含 WO 目标的发件原件构造投递。工单以 `MES-EXEC`、执行代次、工序业务修订和整份事件摘要识别源事实。现场 MES_SITE 来源修订和产出候选 Basis 分别保留。每版回执保存发生时的下达、快照、工序、冻结预约版本、身份域和物理区间。按连续前驱回到同一代开工。跨工序另核已提交完工、冻结依赖和准确承接。不会按工序代码、消息号、累计良品数或运输确认推算产出。

|入口|用途|
|---|---|
|POST `/internal/mes/work-orders/execution-events`|封闭原包包含 operationId、messageId、eventId、rootId、fact、event。授权后先独立保存原始字节、摘要与待核意图，再处理一次。已采纳返回 200，缺证返回 202，异体返回 409 并保留双方。|
|POST `/internal/mes/work-orders/{root}/execution-events/{operation}/resolve`|补齐前驱或确认回滚后，按原命令从已提交收件续办。|
|GET `/api/mes/work-orders/{root}/execution-commands/{operation}`|未明先按原键查证。原确认和当前资格分列，查无结果不能推出原提交失败。|
|GET `/api/mes/work-orders/{root}/execution-facts/{generation}/revisions/{revision}`|授权查询精确的 APPLIED 原件、来源、范围、前驱、计量、证据版本和当前限制。|
|`HoldForAdmissionAsync`|供 O05 在同一可信上下文、连接和 RC 写事务复核准确事实及生成候选。由外层提交。|

当前读权沿用工单、报工、专业来源和发生动作的读门。新效果另需工单 start。菜单、对象、租户、缺修订和缺原键均沿原有隐藏错误。授权在最终决定点复核。既有工单和报工路由、DTO、权限反射豁免及下达锁地址不变。

## 写者和一致性

- 收件命令在 IAM 与运营表门之后按 UUID 排序持有运输标识锁。收件原文只追加。重复投递可换运输键和事件号，按同一业务原件查回首次采纳。异体冲突保留新原文及原件链接。
- 采纳、按版查证、原键回读和 O05 参加者共享来源读取。先核当前权限、工单来源和已提交下达，持有下达及暂停共用的根锁，再沿资源披露、EXEC 计量域、依据和工序门复读原件。保存点回滚撤销对应事务锁登记。事件与决定都排除本事务顶层 writer_xid。暂停先后来自同根互斥下已提交的执行原件和暂停操作，时刻按 UTC 微秒表达。资源运行与停机冲突时保留历史并标明受限。
- 采纳事务在主日志写入不可变原命令、结果和审计，连同决定、根内 evidenceVersion 和通知一次提交。工序链复合外键禁止跳版，唯一连续末版有效。已提交的更高 EXEC 版尚未采纳时保留旧确认，限制新增作用。补链后按原键续办。40001 整笔恢复，未知结果只查原键。
- 按准确发生与限制逐项计算 Covered、UncoveredExposure 及各自新增值。通知以采纳命令唯一，后继不重复前驱计量。现有 EXEC 普通入口仍拒超预算输入。这里只通知计量，不写许可余额、库存、质量结论或产出。
- 前滚迁移 `20261222150000_MesWorkOrderExecutionAdoptionV1` 在独立 schema 追加四表，复用可信租户映射、强制 RLS 和原件保护。读者需直接持有工单、执行、下达和操作日志读权，写者另需下达和日志写权。剔除默认授权。旧原件不回填。Core 目录仅增四个保护触发器和一条迁移。

## 验收与剩余出口

|原验收|本卡证据入口（用例前缀 Wp0819_）|界限|
|---|---|---|
|两道工序各 100|two_hundreds、按版查询、O05 参加者|逐工序确认各 100。仅生成工序的准确候选可选。|
|WO-AC-040|late_start_after_machine_stop、real_release_late_start|设备停机待核后新报工仍被拦截。R1 另证真实下达后记录开工，暂停后送达仍按原时间和绑定采纳，暂停继续有效。|
|WO-AC-046|gap_alias、savepoints_cut、second_participant|同版换运输号、换事件号、同槽异体、并发、应答丢失和原键恢复。|
|WO-AC-047|gap_alias|后版先到保留旧确认，拒越版，缺口补齐后一次推进。|
|负验收、迁移|closed_wire、read_and_recovery、savepoints_cut、forward_keeps|无原件、错绑定、错身份、错范围、撤权、隔离、暂存、目录、旧原件与授权。|

[任务定义](../../task-definitions.json)仅 WP08-08 直接依赖本卡。OUTPUT-AC-008 的 WAITING_WO_FACT、producingExecutionFactRefs 的消费、40/60 分批和准确谱系联验留给 WP08-08。本卡不关闭模块或改变原验收台账。

## 主线接合与 R1 验证

从原交付 `a0e027af016f339dc5023bdb78e1f275565efa3b` 普通合并派工指定的本机 `origin/main` 提交 `a5345809ea2dfa67e8ae88c193f6e17f32d1823c`，合并提交为 `6cf36ca250c4834d1f799665addd8fad18302135`。工单控制器两组路由均保留。唯一冲突在 Core 审查目录的迁移末尾，按时间依次接入技术发布和工单采纳。R1 未修改产品逻辑、迁移或原有业务断言。

本轮证据根为 `D:/CP6-test-artifacts/WP08-19/r1-20261222T185515Z/`。各重步骤独立经 `heavy-guard.ps1` 取锁。按十项目 Release 构建一次，之后在隔离 PostgreSQL 18 使用 `--no-build --jobs 1`。筛选式和命令参数见各组 `*.args.json`。

|核验|结果及原件|
|---|---|
|构建|十项目、`/m:2`、0 错误、313 个警告。见 `build.log`、`build-input.txt`。|
|目录重放|生成模式 1/1。Core 目录和身份依赖投影均与 Git 中的文件逐字节一致。按完整条目核对两侧并集，触发器 2,549 个、函数 787 个、迁移 372 条，无重复。见 `generated/`、`union-replay.txt`。|
|常规门禁|审查目录、身份依赖 2/2 通过，见 `catalog/results/p001.trx`。生成模式与常规门禁的同名用例只计一次。|
|前滚与主路径|前滚保留旧原件及直接授权、两道工序各 100 的准确候选 2/2 通过，见 `smoke/results/p001.trx`。|
|真实下达与暂停|外层限时 5,400 秒，单次实跑 1/1 通过。用例 3,459.842 秒，分组 3,496.0 秒。见 `long/results/p001.trx`、`long/logs/p001.json`。|

目标用例复用真实签署与首根建单。只有该用例为质量计划和政策传入 `verifyCreateReplay: false`。两个 CREATE、独立审批、冻结及启用仍执行。其余调用默认检查同键重放。双根准备沿用同一授权版本、第二根相邻份额及排序。原调用方均为长用例，[WP08-04b](../WP08-04b/DELIVERY.md) 记录两组分别耗时 2,736.4 秒、3,903.2 秒，[WP08-07](../WP08-07/DELIVERY.md) 记录另一组在 900 秒超限。本轮按派工仅静态核对这三处，见 `static-build.txt`。

本次长用例保留夹具提供的模拟现场、资源专业证据和质量来源，真实执行签署、预约建单、质量审批、资源占用、下达、开工、投递构造、暂停和采纳。断言确认 `APPLIED`、`Restricted`、`Suspended`、暂停操作号、发生时刻、完整范围和占用命令号均正确，再独立回读到 `SUSPENDED`。通过后参照 WP05-34 的用例属性登记方式，设置 `Timeout = 4_500_000` 毫秒，较实测多约 30%。按本轮一次构建的要求，登记后静态比对受测源码，未重新编译或重跑。

阶段原件为 `long/work/permission-consumption-p001/wp0819-phases.tsv`。首次和第二次执行上下文读取分别为 75.726、76.261 秒。自首次读取起仅两步超过 120 秒。开工记录 507.135 秒，读取下达原件与复核当前准入两处都读取工单快照、质量依据和资源占用。采纳 153.163 秒，独立收件与续办事务均加载工单并核对下达、质量及资源。详见 `performance.md` 的调用链及重复查询位置。计时只到阶段，保留各处复核。

本轮实跑 5 个不同用例，0 失败、0 跳过。加上 24 项原轮历史证据，合计覆盖 29 个不同用例。运行期间本机 `origin/main` 前移至 `0c4bd69fb73e496dd24d5d7c23408ded76c8062d`，新增差异涉及质量服务。本轮结果仅覆盖指定主线接合后的受测输入，未纳入后续主线变更。

## 原轮验证与模拟范围

证据根为 `D:/CP6-test-artifacts/WP08-19/exec-20261222T144835Z/`。按改动影响使用本地十项目 Release、PostgreSQL 18 隔离库和现有受控测试入口。服务测试按 WP08-07 的 PrepareExecution 提供模拟现场、工程、预约、下达、质量和资源专业输入。真实执行工单组装、建单、MAT、权限、时序和停机 Owner、EXEC 事件、WO 采纳、通知、审计、回滚与原件恢复。模拟适配器未注册到生产。接口验证调用工单控制器及其错误过滤器，没有运行浏览器或独立 HTTP 服务。

|证据|结果|
|---|---|
|`build3.log`|十项目 Release 通过，313 个警告，0 个错误。本卡文件无编译警告。|
|`adoption-final/results/p001.trx`|7/7 业务用例通过，含设备停机时的迟到、运输异体原键回读、收件及采纳各自丢应答、同连接保存点与双连接切点。|
|`adoption/results/p001.trx`|复用其中的 forward_keeps 前滚及授权 1 项。业务用例按后续变更的最终结果计。|
|`catalog/results/p001.trx`|审查目录及身份依赖 2/2 通过。两轮输入清单 build2-input.txt 和 build3-input.txt 的迁移、目录、旧服务输入相同。|
|`late/logs/p001.json`|原轮真实下达、暂停及迟到联验达到 900 秒上限，无 TRX。独立复核在 2,700 秒超限，末行是首次读取执行上下文。两次均未计通过。|
|`regression1/results/p001.trx`、`p002.trx`|11/11 通过。MES 权限、下达授权重试及撤权、工序计量与材料目标。|
|`regression2/results/p001.trx`|7/7 通过。原键、暂停、并发、保存点、设备冲突及跨域承接。|

原轮有 28 项不同用例通过，另有 1 项超时未证。原始选择式见 `filters.txt`。R1 从其中取 24 项历史结果，另 4 项采用接合后的常规门禁和前滚、主路径结果。原轮与本轮的采纳服务、执行账本、下达锁及迁移一致，控制器保留了本卡和主线两侧增量。权限反射等历史结果只说明原轮覆盖，未重跑合并后的全套权限检查。见本轮 `reuse-trx.txt`、`short-trx.txt` 与 `static-build.txt`。未运行远端验证、真实库或全量。

## 草稿 #1506 接合 WP10-46

从产品头 `6f8736306d4a55152bee237d8aba5cd2120cfe11` 普通合并本机指定的 `origin/main` 提交 `0c4bd69fb73e496dd24d5d7c23408ded76c8062d`。相对共祖 `a5345809ea2dfa67e8ae88c193f6e17f32d1823c`，本卡 10 个文件与主线 48 个文件无交集，自动合并无冲突。补充本文前逐文件比对，两侧内容均与各自来源相同，未改产品逻辑和测试断言。下表行号对应接合后的 `CP6.Core/Services/`。

|工单步骤|实际读取和决定点|
|---|---|
|质量准备与下达|Mes/WorkOrderReleaseOwnerV1.cs 第 104、138–181 行先准备质量依据，下达时按工序核质量义务及资源占用。Mes/QualityPolicyOwnerV1.WorkOrderRelease.cs 第 16–26、30–84 行准备时登记，准入时复读已提交原件、映射、当前政策及目录，按 IPQC 工序核范围和义务。|
|资源占用|Mes/WorkOrderReleaseOwnerV1.ResourceClaims.cs 第 30–39、57–76 行通过 MES 写事务、范围租约、冻结快照及未下达检查，交资源 Owner 预检与占用。该入口不取库存观察资格。下达时核对应占用命令。|
|开工与暂停|Mes/ProductionExecutionOwnerV1.cs 第 57–76、225–228 行对新命令走当前准入。Mes/ProductionExecutionSourcesV1.cs 第 63–81 行及 Mes/WorkOrderReleaseOwnerV1.Control.cs 第 134–164 行复读下达，持根锁检查暂停并再核质量和资源。暂停读取下达时也经 DiscloseOriginal 核质量原件。|
|投递与采纳|Mes/WorkOrderExecutionAdoptionV1.cs 第 48、69–93 行按历史路径调用 Load。Mes/ProductionExecutionSourcesV1.cs 第 70–83 行核准确质量原件及占用，采纳保留发生时绑定和当前限制，不走新开工准入。|

|WP10-46 改动|接合判断|
|---|---|
|Mes/QualityPolicyOwnerV1.Families.cs 第 24–50 行|ReadDirectory 先经 DirectoryOriginal 校验摘要、回填状态、域、阶段和修订，再经 ReadCutEvidence 读取相同的族头、义务及成员证据。工单仍走完整读取。|
|Mes/QualityPolicyOwnerV1.Mapping.cs 第 34–51、70–98、101–123、152–194 行|MapReferences 提取原有引用序列。ReadMapEvidence 仍先校验映射再读证据及偏差。准备时仍锁目录与政策并登记，原件回读仍核指定目录摘要、政策版本和抽样证据。|
|Mes/QualityPolicyOwnerV1.Inspection.cs 第 264–294 行|两处 403、404 的处理仅对库存观察者有变化。工单没有观察标记，仍按 INCOMPLETE_RULE_SET 返回 UNKNOWN。|
|Mes/QualityPolicyOwnerV1.Final.cs 第 104–110、156–160 行|AllowsOrdinaryUse 提取原族状态、处置、范围覆盖且无未结义务的判断。工单核质量义务和原件，不进入此最终使用守卫。|
|Integration/OperationsOwnerV1.cs 第 192–198、233–234 行|stockQualitySnapshot 默认为假，仅允许无委托的 Stock 查询开启。唯一显式传入处为 Wms/StockOperationsService.cs 第 25–32 行。MES 沿用原事务隔离选择。|
|Sys/ScopeAuthorizationFenceV1.cs 第 42–78、90–102 行|原 Root 仍要求 ReadCommitted、身份门及映射覆盖，AcquireAsync 仍锁行签发租约。RequireStockSnapshot 单独要求 Serializable，不签发写租约。|

观察标记仅由 Mes/QualityPolicyOwnerV1.PurchaseAdmission.cs 第 117–141 行的采购库存查询取得。Integration/OperationsAccessV1.Inventory.cs 第 13–45 行要求库存只读上下文，使用独立来源缓存并绑定环境及事务。普通读者在 Mes/QualitySpecificationAuthorityService.cs 第 32–36 行仍取租约，在 Plm/DocumentReviewApplicationStoreV1.cs 第 47–57 行仍走 Ready。未发现改变上述工单行为的分支。

### 接合验证与生效条件

证据根为 `D:/CP6-test-artifacts/WP08-19/ledger-20261222T202027Z/`。普通合并尚未提交时构建，运行器记录的 HEAD 为第一父提交。实际受测树为 `7a66361a09db735f1ce68b1c42fa7337bd18c740`，见 `build-input.txt`、`static.txt` 和 `verification.json`。构建和两组测试逐次经 heavy-guard 获取重锁。十项目 Release `/m:2` 一次构建通过，313 个警告、0 个错误。隔离 PostgreSQL 18 使用 `--no-build --jobs 1 --timeout-seconds 900`，两组合计 5/5，0 失败、0 跳过。

|原件|本轮实测|
|---|---|
|`smoke/results/p001.trx`|Wp0819_two_hundreds 核两道各 100 且只选生成工序。Wp0819_read_and_recovery 核缺修订、缺原键、跨租户和撤权同体。QualityFinal_transfer_keeps_original_obligation_and_covers_every_coordinate 直接调用 Families 的 ApplyFamilyChange，覆盖 REGISTER、转移缺口拒绝和完整转移。该短例只测族规则，未走库存查询或工单整链。|
|`catalog/results/p001.trx`|Reviewed_catalog_matches_packaged_migrations 和 Identity_dependencies_match_the_reviewed_definitions 均通过。|

首轮执行 900 秒超时，首轮独立复核 2,700 秒超时，结论为 BLOCKED。未见产品问题，唯一缺口是长例无结果。R1 在接合前产品头 `6f873630` 对应的业务输入上实测 3,459.842 秒通过，随后登记 4,500 秒上限。本次构建已包含该属性，未重跑长例。接合后的下达、占用、开工、暂停与采纳整链留给夜间全量，尚无该输入的整链结果。

R1 增量、本次接合和台账登记仍待同一次独立复核。只有复核 PASS、随 #1506 受保护合入 main 并回读核实产品和登记后，WP08-19 单卡 DONE 才生效。复核不通过则登记不合入。MES-WO-01 与原验收保持开放，WP08-08 继续承担上述产出联验。
