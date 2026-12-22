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
|WO-AC-040|late_start_after_machine_stop、real_release_late_start|设备停机待核后采纳过去开工且新报工仍被拦截。另一路真实工单下达、暂停全链超限，未证。|
|WO-AC-046|gap_alias、savepoints_cut、second_participant|同版换运输号、换事件号、同槽异体、并发、应答丢失和原键恢复。|
|WO-AC-047|gap_alias|后版先到保留旧确认，拒越版，缺口补齐后一次推进。|
|负验收、迁移|closed_wire、read_and_recovery、savepoints_cut、forward_keeps|无原件、错绑定、错身份、错范围、撤权、隔离、暂存、目录、旧原件与授权。|

[任务定义](../../task-definitions.json)仅 WP08-08 直接依赖本卡。OUTPUT-AC-008 的 WAITING_WO_FACT、producingExecutionFactRefs 的消费、40/60 分批和准确谱系联验留给 WP08-08。本卡不关闭模块或改变原验收台账。

## 验证与模拟范围

证据根为 `D:/CP6-test-artifacts/WP08-19/exec-20261222T144835Z/`。按改动影响使用本地十项目 Release、PostgreSQL 18 隔离库和现有受控测试入口。服务测试按 WP08-07 的 PrepareExecution 提供模拟现场、工程、预约、下达、质量和资源专业输入。真实执行工单组装、建单、MAT、权限、时序和停机 Owner、EXEC 事件、WO 采纳、通知、审计、回滚与原件恢复。模拟适配器未注册到生产。接口验证调用工单控制器及其错误过滤器，没有运行浏览器或独立 HTTP 服务。

|证据|结果|
|---|---|
|`build3.log`|十项目 Release 通过，313 个警告，0 个错误。本卡文件无编译警告。|
|`adoption-final/results/p001.trx`|7/7 业务用例通过，含设备停机时的迟到、运输异体原键回读、收件及采纳各自丢应答、同连接保存点与双连接切点。|
|`adoption/results/p001.trx`|复用其中的 forward_keeps 前滚及授权 1 项。业务用例按后续变更的最终结果计。|
|`catalog/results/p001.trx`|审查目录及身份依赖 2/2 通过。两轮输入清单 build2-input.txt 和 build3-input.txt 的迁移、目录、旧服务输入相同。|
|`late/logs/p001.json`|真实下达、暂停及迟到联验单组达到 900 秒上限，无 TRX，留夜间全量。设备停机待核的结果不替代工单暂停联验。|
|`regression1/results/p001.trx`、`p002.trx`|11/11 通过。MES 权限、下达授权重试及撤权、工序计量与材料目标。|
|`regression2/results/p001.trx`|7/7 通过。原键、暂停、并发、保存点、设备冲突及跨域承接。|

合计 28 项不同用例通过，0 项断言失败，0 项跳过，另有 1 项超时未证。原始单组选择式见 `filters.txt`。未运行远端验证、真实库或全量。执行期间本地 origin/main 前移至 `a06d621e3d321ed7a666012aac77821f4a81f38e`。本卡保留派工基线，工单控制器两处增量分开，Core 审查目录迁移列表末行重叠，待主控串行接合后重核，见 `base-advance.txt`。
