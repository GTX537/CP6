# WP08-04b 工单下达与当前执行准入剩余验收

接续 deferred 任务 WP08-04b（服务器 state，finished_head 77b9862b）。本机 DEV-4 的登记号为 `WP08-04b-WIN`，分支为 `codex/wp08-04b-win`。原卡号、范围和验收归属不变。

**首轮独立复核未通过 B2。** 首轮本机 23 次执行均通过，另复用服务器 M，但同号暂停只验证了另一根未预占该暂停号的情形。复核发现另一根的合法暂停能使本根同一请求从 409 变为 404。R1 的复现、修正和验收结论见文末。

R1 之前的行号、补丁、构建和测试数据均对应首轮候选 `9b5c0bf0`。B3–B5 的原验证边界保留。

## 首轮范围与候选

- [任务定义](../../task-definitions.json) 第 15088 行起规定 B2–B5。[父卡报告](../WP08-04/DELIVERY.md) 第 384–389 行保留了这四项。B1 已由 F1 核销。直接前置 WP08-04 为 DONE，#1436 已合入 `0875d5640033078a63e50785430fa3e2fe62ff34`。父卡 R5 的 `9d3b84e3` 是该合并的祖先，四个合同文件到本机开工基线均无差异。
- 从 `origin/main@e30d7c6c55b45e0a452f85bcc816609b8601ea4a` 合入 `origin/codex/wp08-04b@77b9862bea6efc3e2900f40f10c637747a8a79ae`，验证头 `77a026a9e14ac53aa74b543b6fec5b82b1fb76ad`，树 `87dd522686762298ad0cd7cdbf822235b77cdd6d`。
- 在合并头用 Python 读取 `git diff e30d7c6c55b45e0a452f85bcc816609b8601ea4a -- CP6.Core CP6.Tests` 的字节流，另加 `--binary` 重核。两次都与交接的 `candidate.patch` 完全相同，共 30,484 字节，SHA-256 为 `202c1a4c51e344d76d25e5c3389b85488eebfbedcad5644ae64957f51a54a789`。产品仅改暂停入口 3 行，正式测试增加 277 行、删除 6 行。
- 下文 T 指 [WorkOrderReleasePostgreSqlTests.cs](../../../../CP6.Tests/Mes/WorkOrderReleasePostgreSqlTests.cs)，I 指 [WorkOrderIntakePostgreSqlTests.cs](../../../../CP6.Tests/Mes/WorkOrderIntakePostgreSqlTests.cs)。服务文件相对 `CP6.Core/Services/`，组名与正式过滤器见验证表。

## B2 合同决定与原始失败

**同一工单 Root 的暂停必须另取 OperationId。** [MES-WO-01](../../../design-handbook/modules/MES-WO-01.md) 第 59、63、71、101、111、115 行约束当前准入、控制、原键恢复与披露，没有明确规定同号语义。按派工卡允许的拒绝分支保留现有三路通知合同，待总控确认。不同 Root 未增加全局限制。

1. [通知迁移](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261212024500_MesWorkOrderReleaseV1.cs) 第 13–21 行以 `(tenant_id, root_id, operation_id, target)` 为主键，未包含 `kind`。下达已占用 EXEC、MAT、SUP 三键。见 `Mes/WorkOrderReleaseOwnerV1.cs:100–122`。读取按根、快照、操作号取三条，见 `Mes/WorkOrderReleaseOwnerV1.Control.cs:41–49`。
2. 父卡拆卡复核在 `fbc646cb` 实走 `CoordWp0804_F2_SuspensionWithReleaseOperationIdMustNotFailAsAnUnavailableFence`。同号暂停触发 `23505 handoffs_pkey`，Owner 返回 `503 AUTHORITY_FENCE_UNAVAILABLE`。0 通过、1 失败、0 跳过。已复核 `D:/CP6-test-artifacts/WP08-04/split-verify-20261213T173604Z/trx/F2-20261213T180726815Z.trx`，SHA-256 为 `aec051891731e15d0a64d099809714d5604b9c47d8f1ea53ea8b8aa6e726740a`。同一复核目录的 `logs/F2-Test-20261213T180726815Z.json` 记录完整过滤器和退出码 1。下达、暂停和通知迁移三份产品文件从该红态到开工基线无差异。服务器另用 `bash /tmp/w4b/probe.sh` 提取基线 SQL 复现撞键，见交接 `RECEIPT.md` 第 50 行起，未另计为 Owner 测试。
3. 首轮[暂停入口](../../../../CP6.Core/Services/Mes/WorkOrderReleaseOwnerV1.Control.cs) 第 64–99 行先查暂停原键。仅在未命中时才核准确下达、动作和工单身份，按 Guid 值比较，命中同号返回 `409 WORK_ORDER_SUSPEND_OPERATION_CONFLICT`。P 重放了 F2 的单根冲突，未覆盖另一根已占用暂停原键的分支。

## B4 同根后继的可达性

工单 Root 目前只能绑定一份制造快照。工程修订和现场槽位各自可以换版。逐入口核对如下。

| 入口 | 不变量与证据 |
| --- | --- |
| 执行意图、普通及 CP22 建单 | `Mes/ExecutionIntentService.cs:249–277,338–345` 首次按执行请求键分配新根，异体冲突。`Mes/WorkOrderService.Intake.cs:36–108` 的两个入口共用同一实现。有原件时先核披露权及正文，返回原回执或拒绝冲突。只有 PENDING 才可首次写入。 |
| 制造快照写入与读取 | `Mes/WorkOrderService.IntakeSnapshot.cs:108–111` 创建快照，`Mes/WorkOrderService.Intake.cs:126–146,182–205,249–270` 同事务写快照、根回执及意图绑定。读时必须与根回执中的快照号、摘要、预约一致。 |
| 工程后继及迟到批准 | `Plm/EngineeringBaselineOwnerV1.Successor.cs:41–65` 核对已冻结修订与 ETag 再追加工作版和候选。`Plm/EngineeringBaselineOwnerV1.cs:118–148` 对原键只披露旧冻结，新请求重核评审、候选与技术绑定。`Plm/IterationCandidateService.Reviews.cs:24–27` 拒绝已失效的评审来源。 |
| 迟到 QAP | `Mes/WorkOrderReleaseOwnerV1.cs:46–53,133–156,159–191` 读取准确快照并按工序构造质量要求。`Mes/WorkOrderReleaseContractV1.cs:44–49` 统一生成快照引用与工序键。`Mes/QualityPolicyOwnerV1.WorkOrderRelease.cs:30–54,86–96` 核已提交来源、部件键、技术和用途。另一根不能沿用旧质量义务。 |
| 现场换版 | `Mes/WorkOrderReleaseOwnerV1.TechnicalCopies.cs:46–91` 在同根同槽核准确前序，追加应用版并封止前版。旧键只回原件，已应用的旧包换键拒绝。换版不写工单制造快照。 |

## 原 AC 逐行核销与对抗探针

正 1、正 2 和反 1、反 2 按任务定义 `acceptance_positive`、`acceptance_negative` 的原顺序编号。行号沿用父卡覆盖表。下表的结论限于本卡负责的判定与效果。

| 父卡行号及 AC | 卡项 | 实测结果与正式探针 |
| --- | --- | --- |
| 195 · ENG-BOM-01 AC-PLM-FB01-014 | B3 反 1、正 2 | M，T:87–136,145–202，普通材料行经解析和采用复核均 MATCH，REL 版本 0。真实建单返回 409，六项全零。R 验证合法签署和准确预约，**通过**。 |
| 199 · ENG-ROU-01 AC-PLM-FB01-014 | B3 反 1、正 2 | M，T:147–174，另取工序用料发生项、规则、解析、委托和根，并核冻结路线及准确工序。MATCH、REL 版本 0、同一许可错误及六项全零，R 正对照，**通过**。 |
| 203 · WO-AC-027 | B5 反 2 | P，T:542–558，技术、质量义务和资源预检齐备，少必要 Claim，实际 Owner 返回 `409 WORK_ORDER_RESOURCE_CLAIM_REQUIRED`。SQL 查无下达决定、Root 绑定及三路通知，**通过**。 |
| 206 · WO-AC-030 | B5 反 2 | P，T:559–599，在原请求上只补实际 Claim，完整组可下达。第二根缺 QAP 时两根均 DRAFT，错用另一根 QAP 返回 409。**通过**，多工序 UNKNOWN 与份额另验。 |
| 207 · WO-AC-031 | B2 正 1 | P，T:413–434,581–615，乱序暂停 404。注入 40001 后整笔重试一次，共两次尝试，提交回包丢失报未知，按原键取回。原体重放成功，改体和换键均拒绝，仍只有三条下达通知。跨根原键见 R1。 |
| 211 · WO-AC-035 | B2 正 1 | P，T:616–656，无另一根预占时大写同号两次均为 409，暂停写入尝试 0，SQL 核零暂停及 RELEASED 原三路，独立 EXEC 可准入。异号暂停后新执行被 `WORK_ORDER_EXECUTION_SUSPENDED` 拒绝。跨根冲突见 R1。 |
| 212 · WO-AC-036 | B2 正 1 | P，T:637–657,743–760，异号暂停原键重放不增写，EXEC、MAT、SUP 各一。暂停后重复同号仍拒绝，原下达有权可查。撤权后原件与缺失子键均 404 且正文逐字节相同。仅撤暂停动作及跨根原件见 R1。 |
| 386 · 拆卡补充 | B4 正 2、反 2 | S，T:301–355，工程 3→4 后重放旧批准只得父基线，移用返回 `422 ITERATION_REVIEW_CANDIDATE_NOT_READY`，新操作 UNKNOWN，后继仍 DRAFT / NOT_REQUESTED，基线和工单快照各一。旧来源新下达 412。P，T:660–695，两槽错用前序 412，换版封止后旧键及原 QAP 重放不改变头和暂停。intake，I:282–310，原快照摘要不变，撤权后同体，**通过**。 |

### 证据边界

- M 中两次技术匹配均先经 `ResolveAsync`，再经 `AdoptResolution`。无签发委托没有可用预约，使用格式合法的未签发引用。带和不带解析号都调用 `CreateFromIntentAsync`，均明确命中 `REL_USE_AUTHORIZATION_REQUIRED`，意图保持 PENDING。许可检查先于预约查找及制造快照冻结，见 `Mes/WorkOrderService.Intake.cs:80–91`、`Plm/ReleaseReservationService.cs:252–260`、`Plm/ReleaseUseAuthorizationService.Reservations.cs:19–26`。
- 六项 SQL 计数依次为工单、制造快照、建单回执与绑定、下达与控制、通知、实绩。两行均为 `0/0/0/0/0/0`。技术前置已有冻结工程基线。配置材料清单和零输入生产 MBOM 是两份原件，未证明生产 MBOM 已实际采用替代料。两行共用一个 M 用例。原始摘录位于 `H/evidence-s1/s1m/195-BOM.txt` 和 `199-ROU.txt`，已逐行比对原 TRX 输出。
- R，T:22–83 及 I:29–40,62–73，使用签署版 3 的准确预约。保存点内先自写决定，采用返回 `412 RESOURCE_COMMITTED_SOURCE_REQUIRED`。同事务持有和确认只调用一次执行意图锁，回滚保存点后再取一次。第二连接提交暂停前确认原预约，提交后拒绝新准入。签署见 `CP6.Tests/Plm/ReleaseReservationTests.cs:57–104`。
- B3、B4、B5 验证既有产品门，没有需要修复的产品红态。早期 M 因材料夹具单位长度失败，未到产品门。服务器改用已有合法单位后取得正式 M 通过原件，详见 `H/RECEIPT.md` 第 53 行及 `H/RECEIPT-S1.md`。本机合入候选后未另改源码或夹具。

### 对抗探针核对

| 自查 | 正式用例与结果 |
| --- | --- |
| H1 已提交事实 | R，T:36–45,61–83，排除同事务自写，双连接暂停前后分别检查原预约和新准入。通过。 |
| H2 读门同体 | P，T:743–760，S，T:335–355，及 I:302–326。缺失原键、快照、工序、暂停号、前后版副本与撤权后的原件按 404 和 UTF-8 正文比较。通过。 |
| H3 同根锁 | R，T:47–58、I:29–40，拦截实际执行意图 hold，确认期间不重复，保存点回滚后重取。通过。 |
| H4 版本与目标 | P，T:665–679，两槽版本相同，跨槽错用前序拒绝，正确绑定成功。通过。无新 HTTP ETag。 |
| H5 跨 Owner 标识 | M，T:158–174，S，T:301–333，P，T:572–575,680–693，规则采用、后继先到与旧键恢复通过。无新补链协议。 |
| H6、H7 | 未改计量桶或份额合同。本卡为 CODE，设计卡引用门不适用。 |

## 验证方法与原件

按[变更影响](../../verification-by-impact.md)只跑交接指定的 Owner、建单恢复、迁移与授权回归。无控制器、权限反射豁免、前端、迁移或生成目录改动。未跑全量、额外的 permissions-v3、浏览器或 Actions。本机 PostgreSQL 18.6 隔离库覆盖本卡判定点。P 使用模拟现场包和测试质量来源，工程、许可、建单、资源 Claim、质量义务和下达均调用实际服务。未证明真实包发放、现场执行或生产环境资格。

本机证据根 W 为 `D:/CP6-test-artifacts/WP08-04b/exec-20261215T170137Z/work`，交接根 H 为 `D:/CP6-local/dispatch/DEV-4/WP08-04b/handoff`。名称为小写目录，intake 对应 intake-recovery。将下表表达式代入命令模板即可还原各次命令。Markdown 中的竖线为 VSTest 的“或”。

| 组 | 正式过滤器 |
| --- | --- |
| M | `FullyQualifiedName~Wp0804b_bom_and_routing_matches` |
| R | `FullyQualifiedName~Wp0804_created_root_holds_original_reservation_and_rechecks_withdrawal` |
| S | `FullyQualifiedName~Wp0804_missing_quality_obligation_leaves_no_release_binding_or_handoff` |
| P | `FullyQualifiedName~Wp0804_release_recovers_committed_original_and_keeps_execution_separate` |
| release | `(FullyQualifiedName~Wp0804_\|FullyQualifiedName~Work_order_release_)&FullyQualifiedName!~Wp0804_release_recovers_committed_original_and_keeps_execution_separate` |
| intake | `FullyQualifiedName~Wp0803_work_order_adopts_original_intent_and_recovers_lost_commit` |
| operations | `FullyQualifiedName~Bug1420_\|FullyQualifiedName~Operations_actual_Program_\|FullyQualifiedName~Operations_raw_revocation_\|FullyQualifiedName~Operations_trusted_department_` |

```powershell
pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP08-04b-<组> python -X utf8 eng/development/run-cp6-tests.py --pg-bin 'C:/Program Files/PostgreSQL/18/bin' --ports <范围> --jobs 1 --configuration Release --output '<W>/<组>' --filter '<表达式>' [--no-build]
```

- W 下 `run.ps1` 与各组 `<组>.args.json` 保存入口和实参。R 启动后脚本补入仅适用于 P 的进程设置，S 首次预检后缩小后续端口范围。显式设 `DOTNET_ROOT=C:/Program Files/dotnet`、`Cp6PostgreSqlDevelopment=true`、`NuGetAudit=false`、`CP6_BASELINE_TRACE=<W>/<组>.trace`。runner 禁用构建服务器与共享编译，先用 `--list-tests` 发现用例，再按分区复核名单。R 使用 55952–55999，Release 测试项目 314 条警告、CLI 1 条警告，均为 0 错误。其后核对源码和 `W/build.json` 中 6 个构建文件的 SHA-256，复用同一份构建加 `--no-build`。
- S 首次预检时 55971 已被占用，退出 1，未进入测试，无 TRX。保留 `W/s-port-preflight/s/summary.json`。S 及后续组使用 55952–55957。P 沿用父卡 `positive-final-20261214T004412Z/run.ps1:105–111,151–152` 的本次进程亲和性 0x14、`DOTNET_PROCESSOR_COUNT=6` 和 `DOTNET_gcServer=1`，原 4,500,000 毫秒时限不变。
- 服务器 M 和 R 的完整运行参数在 `H/evidence-s1/s1m/command.txt`、`H/evidence-s1/s1r/command.txt`。均为 `python3 eng/development/run-cp6-tests.py --pg-bin /usr/lib/postgresql/18/bin --ports 55440-55464 --jobs 1 --configuration Release --no-build --output /tmp/w4b/<s1m或s1r> --filter '<表达式>'`。交接基线 `b067a79b` 加同一候选补丁。对比合并头，产品、正式用例、项目和依赖输入一致，runner 新增的 Linux 可选 HTTP 时限未用于这两组。M 依派工卡复用，不在本机重复执行。

### R 并发超时结论

按本卡判据归为**服务器环境慢**。服务器 R 分组耗时 7073.2 秒，在 T:75 等待第二连接暂停 REL 时收到 Npgsql 读取超时。首连接先观察到阻塞，确认原预约后才提交。第二连接栈经过 `Plm/ReleaseUseAuthorizationService.cs:45–51`、`Sys/ScopeAuthorizationFenceV1.cs:50–54,70–73` 和 `Sys/AuthenticationCompletionGateV1.cs:10–14`，尚在进入业务主体前的授权锁。服务器 13:58:15.653 UTC 记录更新 `cp6_platform_admin_guard_v1.root` 被取消，见 `H/evidence-s1/s1r/pg-cancel-and-stop.log`，SHA-256 为 `34dc4496309a3d6740005afe0329b2192c7cd76b040acaec6250bb4a2b3e33c6`。

Windows R 分组耗时 580.8 秒，用例 552.987 秒。T:61–83 实际观察到并发阻塞，首连接提交后暂停完成，下一次准入返回 `409 REL_SUSPENDED`，原建单回执仍能读回。两连接均沿用 `CP6.Tests/Platform/TenantManagementPostgresFixture.cs:85–96` 的 60 秒命令时限。T:257–268 的 40 秒只限等待观察到阻塞。未改业务门、夹具、连接池、命令时限或断言。两次分组总耗时不能换算为单条 SQL 等待时长，未取得服务器逐秒锁快照。release 复跑 R 用例耗时 551.712 秒，同样通过。

### 结果与 SHA-256

分区耗时包含预检及收尾。本机各正式分区退出码均为 0，实际 TRX 名单及条数与计划和预检相同。本机 23 次通过，R、S 各执行两次，去重为 21 个用例（含不同理论参数）。另复用 M 一项。历史失败单列，未抵消或计入本机通过数。

| 组 | 通过/失败/跳过 | 秒 | TRX | SHA-256 |
| --- | ---: | ---: | --- | --- |
| M 服务器复用 | 1/0/0 | 2825.4 | `H/evidence-s1/s1m/p001.trx` | `225057431d6173ddd4c214654521cdf546e78d6ec6d8f79558dc6e8acee1cbe4` |
| R 服务器失败 | 0/1/0 | 7073.2 | `H/evidence-s1/s1r/p001.trx` | `1806b357e7cacdde80bef35c3724b1ff2d35d93f85d509c0880e2a752e5cc7af` |
| R | 1/0/0 | 580.8 | `W/r/results/p001.trx` | `0e8dc37a534633ce0d58e6cfa2b8ebbce69b9792536c7c6b0872629e926c57f1` |
| S | 1/0/0 | 480.1 | `W/s/results/p001.trx` | `cce9f81ec573bf9c2c308709cd7ce05e27e43d0560ee4650bbed7405faf2d9e5` |
| P | 1/0/0 | 3777.3 | `W/p/results/p001.trx` | `0ca08b5a0ef564200c62e752704504c722664a213e2774080c4ff6d9b76f1ed3` |
| release | 2/0/0 | 5.9 | `W/release/results/p001.trx` | `a330114a7c1c4f95f71aac1e425135c810fa22557569872d224ed6e79fcedb9c` |
| release | 6/0/0 | 1060.7 | `W/release/results/p002.trx` | `1276cd1f6828c45b9ef6608735545fbcb31160b3f9915722bf61fc75c6cc7c43` |
| intake | 2/0/0 | 1158.8 | `W/intake/results/p001.trx` | `d90c08e1d09ae510959e4122c04cb983917f54cbb852569da45ba3205c0a0064` |
| operations | 10/0/0 | 339.8 | `W/operations/results/p001.trx` | `5667c60c322042a1504f13cd467e2a8e9c1a7c381dafb6673e0e892ebf170ac0` |

P 的 20 个检查点见 `W/p.checkpoints.log`，SHA-256 为 `e17a29cbd46f5fec1f7d76b7a89f803a5fea2d79985e56773fd1a7b2ce594bc3`。其中第 5 项记录缺 Claim 零写，第 13 项记录同号暂停零效果，第 17–20 项覆盖暂停后拒执行、现场换版、工程撤回与历史隐藏。隔离库的模拟中止见 `W/p/work/permission-consumption-p001/postgres.log` 第 21 行。

release 两个分区合计 8/8，覆盖权限、种子、前滚、直接授权、事务重试、计划复用和 R、S。intake 2/2 覆盖 TRIAL 与 ENGINEERING。operations 10/10 覆盖 Bug1420 的六个授权场景、实际 Program 宿主、撤权前后两种顺序及部门映射。

## 剩余出口与采用边界

[任务定义](../../task-definitions.json) 中除本余卡外，直接依赖 WP08-04 的 12 张卡如下。按父卡拆分规则，它们继续等待 WP08-04b 完成。这里只核 WO 侧判定与持久化，三路 PENDING 不能证明下游已经收到。三路重投及实收按父卡第 207 行由 WP08-07、WP08-06、WP08-18 联验。

| 原依赖边 | 待联验内容 |
| --- | --- |
| WP08-04 → WP05-07 | 工具文档、双角色资格与影响闭合。 |
| WP08-04 → WP05-17 | 真实 PLM 发放、撤回、纸本去向及现场副本替换。 |
| WP08-04 → WP05-23 | 试制申请与实际执行关联、取消和恢复。 |
| WP08-04 → WP05-27 | ECN 逐对象发布、影响及实际采用。 |
| WP08-04 → WP05-36 | 逐目标下达、现场代次、后继切换与后果关闭。 |
| WP08-04 → WP08-06 | MAT 实收、材料义务、领退料和反冲的真实数量事务。 |
| WP08-04 → WP08-07 | EXEC 实收、工序执行资格、子作业、计量预算与报工。 |
| WP08-04 → WP08-11 | 排程应用、换机、资源重判及恢复。 |
| WP08-04 → WP08-18 | 正式 REL／DEV 多限制、真实生产、多工序 UNKNOWN、份额、范围取消与恢复。 |
| WP08-04 → WP14-05 | 追加料、报工、质量入库及领料闭环。 |
| WP08-04 → WP14-08 | 跨域撤权、未知结果、迟到与恢复。 |
| WP08-04 → WP14-09 | PostgreSQL 旧写者兼容、真实迁移和切换演练。 |

WP06-11 另接 CP22 真实来源与份额，WP05-42 接正式后验用途，WP08-05 保持原文件互斥。这三项不计入上表的 12 条边。其余原 AC 分工见[父卡全表](../WP08-04/DELIVERY.md)。本次不关闭 MES-WO-01 总目标。服务器 INTEGRATION-1 独立复核、GitHub 推送、PR、合并、远端采用、台账和席位处置由总控接续。未做真实库迁移、部署或发布。

## R1 双根复验

**R1 本机复验通过，待服务器独立复核。** 新增双根用例在原实现上复现 404，修正后两种顺序均返回专用 409。完整 P 通过。父卡 207、211、212 行的 B2 正 1 在本卡范围内核销。其余下游出口不变。

复验期间 `origin/main` 从 `e30d7c6c` 前进到 `7a0aa370`（#1453）。新增差异限于 8 个测试宿主和认证测试相关文件，未触及本卡三条路径、产品、数据库迁移或运行器。双根和 P 均通过 Owner 和控制器夹具直接执行，不启动该认证 HTTP 宿主。R1 按派工从原候选追加提交，未合入 #1453，未在合并树上构建或复跑。

### 复核结论与修正

服务器 INTEGRATION-1 对 `9b5c0bf00f06a4f1a4b74f57f832522fde8b2745` 静态复核 FAIL。首轮把“早于写入”当成充分条件，漏掉了先读另一根暂停原件时的 404。下文 C 指 `CP6.Core/Services/Mes/WorkOrderReleaseOwnerV1.Control.cs`，T 指 `CP6.Tests/Mes/WorkOrderReleasePostgreSqlTests.cs`，行号均取 R1 版。

- 同租户下，A 用 X 下达，B 用 Y 下达。B 可合法用 X 暂停并引用 Y。[原键迁移](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261022061500_MainOwnerOperationsV1.cs) 第 14–21 行和 [MainOwnerOperationJournalV1](../../../../CP6.Core/Services/Integration/MainOwnerOperationJournalV1.cs) 第 36–44 行均以租户、Owner、操作号定位，未区分根。通知主键包含根，三次提交互不冲突。首轮实现先查暂停原键，A 再以 X 暂停时读到 B 的对象列表，导致同一请求由 409 变成 404。
- C:68–80 先核 query 和工单读身份。两号相等时在暂停命令锁和暂停原键查询前调用 C:104–111，按 C:134–141 核准确下达绑定、原件和当前披露权，再核 `release.suspend` 和写身份。有权才返回 `409 WORK_ORDER_SUSPEND_OPERATION_CONFLICT`。原件披露仍经 `WorkOrderReleaseOwnerV1.cs:204–228`，内部 403／404 沿用第 231–236 行的隐藏语义。
- C:78–101 保留异号的命令锁、已提交原件披露、正文比对和重放顺序。异号首次写入也复用同一核权函数，成功原件重放无需重新取得暂停动作权。未修改日志键、迁移、DTO、普通读取、下达或执行准入合同。

### 探针与原 AC

T:736–813、878–984 在同一隔离库、同租户、同一操作者下实际创建两根工单，分别准备质量义务、预检、Claim 和下达。两根使用同一签署许可的相邻份额、各自的快照和成员、互不重叠的资源时间窗。沿用测试侧模拟的质量来源与专业资源证据，质量、资源、下达、暂停和恢复均调用实际 Owner。P 与新用例共用建单和资源激活准备步骤，保留 P 的原断言。

| 探针及对应 AC | 判定依据 |
| --- | --- |
| B 预占前后，207、211 | T:842–859 对 A 发两次同体请求，中间让 B 按 X 暂停。比较状态及业务码。T:414–431 计暂停命令锁和原件 INSERT 尝试。 |
| 三路与原件，211、212 | T:816–840,851–858,875 核 A 暂停原件和根绑定为零，A、B 各自的 RELEASED 及 B 的 SUSPENDED 均为 EXEC、MAT、SUP 三条 PENDING。总数从 6 变为 9，回读 B 原暂停回执并逐字节对比。 |
| 错下达号、仅撤暂停动作及异号重放，207、212 | T:861–870 用 B 的 Y 作为 A 的两个操作号，再单独撤掉暂停动作。两种拒绝均与不存在的暂停原件同体。B 仍能按 X 重放已成功的异号暂停。 |
| 撤查询权，212 | T:871–875 在上一步后再撤 query，A 的同号申请、B 的异号重放和暂停原键读取都按 I:313–326 核 404 与 UTF-8 正文。P，T:708–725 另验单独撤 query。 |
| 完整 P 回归，203、206、207、211、212、386 | T:471–725 覆盖缺 Claim、第二根缺 QAP、40001 重试、提交丢回包、同号零效果、异号围栏、旧副本与原 QAP 重放、工程撤回和撤权。 |

### 复验命令与证据

本轮证据根 W1 为 `D:/CP6-test-artifacts/WP08-04b/exec-20261215T200628Z/work`。`W1/run.ps1` 对每次构建和测试单独取锁，将下列命令分别接在 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP08-04b-R1-<步骤>` 之后执行。各次实参、退出码、时间和摘要分别保存在 `*.args.json`、`*.exit`、`*.begin`、`*.end`、`*.source.json`、`*.build.json` 和 `*.verified.json`。

```powershell
dotnet build CP6.Tests/CP6.Tests.csproj -c Release --disable-build-servers -p:UseSharedCompilation=false
dotnet build tools/CP6.TenantStorage/CP6.TenantStorage.csproj -c Release --disable-build-servers -p:UseSharedCompilation=false
python -X utf8 eng/development/run-cp6-tests.py --pg-bin 'C:/Program Files/PostgreSQL/18/bin' --ports 55952-55957 --jobs 1 --configuration Release --no-build --output '<W1>/<组>' --filter '<表达式>'
```

- red、green 各执行两次构建及一次 runner，步骤名为组名加 `-tests`、`-cli` 和组名本身。新用例过滤器为 `FullyQualifiedName~Wp0804b_same_number_suspension_is_independent_of_another_roots_suspension`。P 的步骤名为 `p`，过滤器为 `FullyQualifiedName~Wp0804_release_recovers_committed_original_and_keeps_execution_separate`，复用 green 的程序集。
- 运行器显式使用本机 .NET 10、PostgreSQL 18.6 和回环端口，沿用上轮 P 的进程亲和性及 .NET 进程设置，未调整时限。对各组先列出用例。仅跑 R1 要求的双根用例和 P。R、M、S、release、intake 和 operations 沿用首轮适用范围，未计作 R1 执行。
- 三个测试分组均从 `9b5c0bf0` 的工作树取输入。red 只有测试差异，`W1/red.patch` SHA-256 为 `75aba412bf2c5f20e073d2b09af0f795bf0c083f616006c00132ef83993ba6eb`。green 增加 C 的修正。测试源文件两次 SHA-256 同为 `b66a0c9c1e2a5e513cbc867786e28fb75c7fc5d8dce958a7207f39d080eb800d`。

| 分组 | 通过/失败/跳过 | 分组秒数 | TRX 相对 W1 的路径 | SHA-256 |
| --- | ---: | ---: | --- | --- |
| red 原实现 | 0/1/0 | 2766.9 | `red/results/p001.trx` | `5ea856080d2f347053417e17ee5e74b9ead3aedaaa0dfd64475d60aebbcddc4d` |
| green 修正后 | 1/0/0 | 2736.4 | `green/results/p001.trx` | `d3ac7231d76d3e6ac3d097bdffb376a9e273d16d18388608381e40b5fdf22a79` |
| P 完整回归 | 1/0/0 | 3903.2 | `p/results/p001.trx` | `65e8c7049322ca9fc0092c2b4621cf2b008963aec3cd22261c5c9ae3800af498` |

red 的 T:847,855 记录 B 预占前 A 为 409，预占后为 `404 RESOURCE_NOT_FOUND`。green 的相同两次调用均为 `409 WORK_ORDER_SUSPEND_OPERATION_CONFLICT`。首次申请和 B 提交后的累计暂停写尝试分别为 0、2，全部由 B 写入。期间暂停命令锁仅 B 取得一次。只撤 `release.suspend` 后，B 的异号重放再次取得命令锁，回执相同且未增加写入。错误下达号和撤权对照均通过。

green 和 P 的两份源码、六个构建文件摘要逐项一致。相对 `9b5c0bf0` 的 `git diff --binary -- CP6.Core CP6.Tests` 与 `W1/green.patch`、`W1/p.patch` 逐字节一致，SHA-256 均为 `888802ac8466d43831efe7ffd30cdda74e1c1be09c2fb1a92d0cf54376e6dd73`。P 的 20 个检查点见 `W1/p/work/permission-consumption-p001/wp0804-release-checkpoints.log`。两个阶段的 Release 构建均为 0 错误，测试项目各有 315 条警告，CLI 各有 2 条警告。三组原件及回执保留，三个隔离库均停机并清理，未执行真实库操作。
