# WP05-34 工单技术发布与逐目标交付

## 范围和责任

本卡交付 Main 的 PLM-REL-01 技术发布。基线为 `9ba10337757293a756b01412148d1b9ad606278b`，开发席 DEV-2，分支 `codex/wp05-34`，互斥资源 `Main:engineering-release`。执行入口见 [任务定义](../../task-definitions.json#L11299) 与 [原计划](../../task-plans/WP05.md#L2741)。沿用主控已核实的 S01-02、S02-00、WP02-10、WP02-13 含 13b、WP05-32 和 Platform WP02-12 的采用结论。包引用为 CP6.Platform.EntityFramework、CP6.Platform.Messaging 0.11.0。当前席位只核本地已采用的引用。

唯一可选的业务目标是按已建工单根和制造快照确定的一项技术义务。目标必须有原执行意图、已签署的用途许可、独立预约、冻结的完整工程依据和当前读权。工单原件沿用建单主体披露边界。现有操作员还须分别获授各业务动作，新增菜单动作不授予任何角色。不使用计划、采购或尚未接合的现场副本作为目标。未调用外部发布、发包、部署或真实库。

### 使用方式

1. 工程基线页查询用途发布委托，在“工单技术发布”中选择委托并输入工单根与制造快照标识。逐项核对站点、许可、适用窗口和资料要求。填写发布依据，签发完整目标集合。需要后继时先查询原版，选择“建立后继草稿”并重新列出全部目标。
2. 按发布标识和版本查询原件，逐目标选择投递或补发。页面展示原版必需项总数、尝试数、收件、业务答复、当前准备及其历史。发件事务已提交但目标回报未到时按原键核对。确认仍待收件时可按原键继续。业务读权变化时停止显示。
3. 工单责任人通过工单端独立接口查询交付及答复。答复输入为操作标识、工单根、交付标识、交付原文摘要、所见末次原结果版本、动作及原因。ACCEPT、REJECT、REQUEST_DATA 分别接受、拒绝、要求补充。接受后可 REPORT_MISSING 登记缺项或 CHECK 重新核查。不能直接写 READY 或 APPLIED。已拒绝的义务若需调整，回到发布端签发后继。
4. 当前技术准备只覆盖本版工单的工艺、文件、可选材料明细和相符的现行依据。原许可、工程来源或窗口变化时保留既有检查。生产使用还须经过原工单准入与各专业决定。

| 路由 | 职责与前置 |
|---|---|
| POST `/api/technical-releases/owner-v1/revisions` | 原版签发及有依据的后继。当前用途字段和 `plm-release-use:technical.issue`，全部工单与基础原件可读。 |
| GET `/api/technical-releases/owner-v1/{release}/operations/{operation}` | 按原键取签发决定，保留原版本、签署依据和完整目标。 |
| GET `/api/technical-releases/owner-v1/{release}/revisions/{revision}` | 查该版全部义务和 MES 当前可披露的原件，整版读门未满足时返回同体 404。 |
| POST `/api/technical-releases/owner-v1/attempts` | 按当前操作员显式调度工作进程，核 `plm-release-use:technical.send` 与 `mes-work-order:technical.receive`。原键同体恢复，补发使用新尝试标识。 |
| GET `/api/technical-releases/owner-v1/{release}/revisions/{revision}/attempts/{operation}` | 核原尝试及相同逻辑交付的首次收件。未取得收件不得推断已接受。 |
| GET `/api/mes/work-orders/technical-inbox/{root}/{delivery}` | 由工单 Owner 从原日志和当下可读的工单重建独立阶段。 |
| POST `/api/mes/work-orders/technical-inbox/responses` | 由工单 Owner 分别核 `technical.respond` 或 `technical.check`。重试及历史披露先核当前查询资格。 |

### 持久化与边界

- 首次核实顺序见仓外 `MES-FIRST.md`。目标端先实现并独立验证，随后接入发布侧。MES 不接收客户端自报的正式发布字节。发布工作进程将本地已提交的发件原文交给工单服务，双方各有原生命令事务和最终授权复核。
- 发布使用同一事务冻结技术依据、逐目标许可与预约引用、完整工单区间、采用定义和消息。按委托锁核当前版本和签署主体，按原工程委托核摘要、配置、评审与输出关系。允许在已批准的未来应用窗口前签发，准备核查仍要求当前在窗口内。未改技术快照上限。
- `cp6_main_owner_v1.technical_releases` 索引不可变版本，`technical_dispatch_links` 保留工程委托的首次发布关联，`technical_messages` 由平台 Cp6OutboxStore 写入独立原文字节。队列原件只追加。尝试和收件的权威状态来自各 Owner 的命令日志，查询以交付身份为准。工作进程按当前有权用户显式调度，没有后台代签或自动对外投递。
- H45 与 H46 均带 PLM、LR02、PLM-BC-LR02-002、各自的 PLM-XIF-R01-017 或 PLM-XIF-R01-019 和版本。补发复用完整原文，不重建义务。后继须引用当前发布版，保留原目标身份，变化项升范围版本。旧版未列入新范围的义务单列待处置，原结果和分母保持。没有授权本卡判实际切换后果。
- 兼容边界为新路由、显式菜单动作、工程委托只读反查与基线页新增操作区。原委托没有登记关联时仍按原逻辑返回。工单建单、下达、现场副本及旧 DTO 均未增加字段。没有新权限反射豁免。

## 剩余出口

| 直接依赖本卡 | 任务定义行 | 剩余责任 |
|---|---:|---|
| WP05-27 | 10678 | ECN 通知和跟踪，知悉不产生工单接受。 |
| WP05-36 | 11487 | 真实业务采用、当时相符性、覆盖、切换与未决后果。 |
| WP05-40 | 11895 | 继任及最后活动的专业处理。 |
| WP14-07 | 32246 | 跨域完整闭环。 |
| WP14-08 | 32542 | 跨域撤权、未知和迟到的恢复联验。 |
| WP14-09 | 32952 | 旧写者兼容演练。 |

技术包实物应用归 WP05-17，消费结算归 WP05-35。没有改变上述任务的状态、工时或批准范围。

## 验证记录

仓外原件根目录为 `D:/CP6-test-artifacts/WP05-34/exec-20261220T222132Z/`。表中目录下以 `partitions.json` 为完整过滤表达式，以 `summary.json`、`results/pNNN.trx` 为结果。每步单独经 `D:/CP6-local/tools/heavy-guard.ps1 WP0534-<步骤>`，HEAVY_WAIT 14400 秒。仅使用隔离 PostgreSQL 18 和本地回环。没有将真实业务数据或凭据写入材料。

- 构建用 `dotnet build CP6.Tests/CP6.Tests.csproj -c Release --no-restore /m:2 /p:UseSharedCompilation=false --disable-build-servers`。最终编译见 rel-scope-build.log，十项目 0 错误、314 警告，本卡文件无编译警告。
- 后端用 `python eng/development/run-cp6-tests.py --output <本组新目录> --pg-bin "C:/Program Files/PostgreSQL/18/bin" --ports 55471-55474 --jobs 1 --configuration Release --no-build --timeout-seconds 900 --filter <完整方法表达式>`。按末次适用结果去重共 13 项，13 通过、0 失败、0 跳过，逐项对应 verification-map.json，前次红态和目录导出不计通过。初次接收侧验证与后续发布接合分别保留，最后增加零可读工单前置门后补验其零范围、正常发布、恢复与撤权路径。其余原始通过记录按影响复用，未作全量回归。
- 所有真实业务验证均在隔离库内。复用现有 DEMO 工程专业输入和隔离内容存储，由真实冻结、独立许可、执行意图、预约和建单形成工单目标。传输延迟、事务故障、时间跨窗、页面接口使用明确的隔离样本。迁移结构用例的合同样本不代表发布成功。未运行生产环境、跨站独立专业资格、实物制造或真实采用。

| 原件目录 | 用例与结果 |
|---|---|
| mes-audit | Wp0534_MES_receives_exact_bytes_and_recovers_independent_originals，674.513 秒，接收、同体重放、异体冲突、独立阶段与原结果。 |
| mes-exact | Wp0534_owner_guard_ignores_provisional_results_and_relocks_after_rollback，8.629 秒，双连接和保存点。此组另一个用例的首次失败由 mes-audit 接续。 |
| rel-storage | p001 两项 MES 权限反射，p002 的 Identity_dependencies_match_the_reviewed_definitions，p003 的 Wp0534_closed_identity_namespace_scope_and_successor_contract。 |
| rel-storage-fix | p001 的 Reviewed_catalog_matches_packaged_migrations。补入隔离目录导出的 3 个不可变触发器及其定义摘要。 |
| rel-probe | Wp0534_forward_direct_grants_and_platform_outbox_rollback，9.616 秒。 |
| rel-pair-current | Wp0534_two_real_obligations_replay_identical_bytes_and_keep_unknown_denominator，690.714 秒。两张工单共享试制许可，分别绑定 0–2 和 2–4，A 两次尝试只有一次收件，B 未取得回执。 |
| rel-recovery、rel-scope | Wp0534_lost_commit_conflict_successor_and_revoked_disclosure。末次 478.988 秒。原键查回、同键冲突、合法后继、旧版禁止重投与失权。 |
| rel-rejection | Wp0534_rejection_serialization_retry_expiry_and_invisible_subkeys，523.278 秒。延迟收件、明确拒绝、40001、过期、MVC 同体与跨租户。 |
| rel-readiness | Wp0534_engineering_link_missing_documents_ready_then_revoked_keeps_original，659.885 秒。工程反查、缺项、就绪、撤销后当前受阻与历史保留。 |
| rel-scope | Wp0534_zero_read_scope_stops_before_any_release_key_lookup，10.906 秒。对原操作、子版和尝试检查数据库命令计数。 |

页面用 `node node_modules/vitest/vitest.mjs run src/views/plm/TechnicalReleaseDeliveryView.spec.ts src/views/plm/EngineeringBaselinesView.spec.ts --maxWorkers=1`，web-spec.log 记录 2 文件 52 项通过。web-tsc.log 对应 `node node_modules/vue-tsc/bin/vue-tsc.js --build`，无输出、退出 0。仓外 replay.mjs 以隔离模拟接口加载本次 Vue 组件，运行一次无头浏览器回放。web-replay.log 第 53 行确认两个目标、在途刷新、原键原正文核回和零重发。Vite 依赖预扫描未从磁盘找到内存模拟模块，跳过预打包。开发服务器实际加载和浏览器断言通过。未做真实用户登录或生产链路联调。

### 首次失败及处理

- mes-build 的日志开关被 PowerShell 拆开，改用普通构建参数。mes-pg 误调用旧工程接入 JSON 编码，改为显式原命令编码。mes-exact 的审计成员 action 和 Action 同名，改为 permission 及 Action，复验通过。
- rel-storage 暴露了未登记的三个触发器，以及旧认证表触发器要求的权限。用隔离目录输出只补入三行，原外键由夹具的旧命令写者准备。rel-storage-fix 发现测试结果为普通文本，改为合法 JSON 对象。没有给组成员附加认证权限。
- rel-pair 的测试授权目录缺少工单，补用包含工单的目录。rel-pair-authorized 在冻结后加动作，原基线变化门拒绝签发。改为在评审冻结前准备权限，rel-pair-current 通过，生产门未放宽。

## 自查表

下表行号以本卡提交为准。服务文件位于 CP6.Core/Services/Mes、Plm，控制器位于 CP6.WebApi/Controllers，迁移位于 CP6.Persistence.PostgreSql/Migrations/Core。组件与比对代码位于 cp6.web/src/views/plm、auth。用例索引见验证记录，失败原件保留于同一仓外目录。

| 项 | 核查依据与探针 |
|---|---|
| A1 | WorkOrderTechnicalInboxV1.cs:25、50、123，TechnicalReleaseDeliveryService.cs:69、84，ReleaseUseAuthorizationService.Technical.cs:14。拒绝用例用原 MVC 过滤器逐字节比较不存在、撤权、跨租户。未穷举全部字段和组织组合。 |
| A2 | TechnicalReleaseDeliveryService.cs:194，TechnicalReleaseDeliveryService.Attempts.cs:103，WorkOrderTechnicalInboxV1.cs:226。先查当前菜单动作及范围，再按原键检查完整原件。恢复用例覆盖不存在操作、撤权后的同体错误码。TechnicalReleaseDeliveryTests.cs:64 以拦截器确认零可读工单时三个子键查询均未访问发布索引。未做统计耗时测量。 |
| A3 | WorkOrderTechnicalInboxV1.cs:50 调用 WorkOrderService.Intake.cs:191 的原生读门。用途版本复用 ReleaseUseAuthorizationService.cs:36 和 99 的原披露、来源读权及最终校验。 |
| A4 | Mes/WorkOrderController.cs:130、Plm/TechnicalReleaseDeliveryController.cs:16。按入口声明 query，写动作在事务内另核。两项权限反射通过，未调整豁免。 |
| B1 | TechnicalReleaseLinkV1.cs:24–36。无登记关联时不进入新披露。工程反查使用原 IEngineeringReleaseReceiptSourceV1。 |
| B2 | N/A，新增路由，没有向旧 DTO 增加字段或更改旧请求解析。未做基线双程序重放。 |
| B3 | 工程委托存在正式关联时允许工程 Owner 核回原关联。EngineeringBaselineOwnerV1.Release.cs:130、TechnicalReleaseLinkV1.cs:17、任务定义 11321–11327。未改建单、下达、现场应用合同。 |
| C1 | WorkOrderTechnicalContractV1.cs:18、TechnicalReleaseDeliveryService.cs:45，后端使用 Guid，页面统一复用 workOrderIntakeRecovery.ts:18 的 sameWorkOrderId。无旧文本列迁移。 |
| C2 | 控制器沿用 guid 路由和封闭 DTO。摘要沿用 EngineeringProductValuesV1.cs:23，工单快照沿用 WorkOrderReleaseIdentityV1。 |
| C3 | TechnicalReleaseMigrationTests.cs:134 与 TechnicalReleaseDeliveryView.spec.ts:42、63，大写 UUID 按值匹配。 |
| D1 | 20261220221500_TechnicalReleaseDeliveryV1.cs:47–69，清除默认 ACL 后取直接 grantee 交集。前滚用例验证。 |
| D2 | 同迁移 58–65，按命令、许可版本、工单原件直接权限分配。单有版本与工单读权不能查收据。 |
| D3 | TechnicalReleaseMigrationTests.cs:21，PUBLIC、普通成员与只读主数据角色无新增直接授权。组内读写和撤组拒绝均验证。 |
| D4 | 同用例逐份比对旧命令摘要，迁移 83 禁止回退，两项目录门禁均通过。 |
| E1 | TechnicalReleaseDeliveryView.vue:48、190–204、226–232，原键、完整正文和单独的来源工单绑定 identityStamp、主体、租户、环境和证据模式。组件用例 81、146、260。 |
| E2 | 同组件 132–215，确认回滚保键，失联只查原操作，明确尝试仍待收件时才允许按原键继续。错工单或来源缺失保留未知。组件用例 132、146、170、227、239。 |
| E3 | 同组件 36–47、74、115、132–175、234–243，按请求序号、身份、原工单、当前对象及生命周期校验，补来源前再核本地原记录未变。组件用例 81、146、239、260。 |
| E4 | 组件内唯一草稿状态由同步 watch 统一失效。添加、移除、清空、改原因、切委托、切版本、建立后继、权限变化和卸载路径见 36–47、83、126、234–243。组件用例 227、260。 |
| E5 | 同组件 62、190–215，按错误码由 i18n 回退中文。暂时拒绝与正文冲突分开，工单已登记拒绝按原原因展示。组件用例 227、260。 |
| E6 | technicalRelease.ts:31–146，见下表。组件用例 63、114 覆盖两侧同缺与单侧缺。 |
| F1 | TechnicalReleaseOutboxV1.cs:38、57，在相同连接及事务写入。迁移用例强制后一次入队失败，原命令和发件均回滚。 |
| F2 | ReleaseUseAuthorizationService.Technical.cs:14、WorkOrderTechnicalInboxV1.cs:25。恢复用例在 COMMIT 后丢回包，拒绝用例注入 40001 并验证两次写入尝试仅有一份决定。 |
| F3 | TechnicalReleaseMigrationTests.cs:90–116 的第二目标唯一性失败和外层回滚。无新计量、配额扣减。 |
| G1 | DELIVERY.md:38–43，六条直接后继逐一对应任务定义。 |
| G2 | MES-FIRST.md、WorkOrderTechnicalInboxTests.cs:24、TechnicalReleaseDeliveryTests.cs:136。先验证 MES 收件，再由发布服务真实接合。 |
| H1 | WorkOrderTechnicalInboxTests.cs:79。未释放、释放、回滚保存点和外层回滚，另用独立连接读取。未签发基于墙钟的水位。 |
| H2 | TechnicalReleaseDeliveryTests.cs:85、195。不存在交付子键、撤权、跨租户使用同一 MVC 404 正文，操作子键及冲突重查走相同服务门。 |
| H3 | WorkOrderTechnicalInboxTests.cs:64、79。两实例按正反次序触同一根，回滚保存点前后分别只增加一次锁申请。此处是事务级咨询锁，无新增 FOR UPDATE。 |
| H4 | N/A，无 ETag 或 If-Match。尝试须同时匹配发布、目标、范围、交付与原文摘要，答复另核阶段版本。 |
| H5 | WorkOrderTechnicalContractV1.cs:18、46，TechnicalReleaseDeliveryService.Attempts.cs:103、120。拒绝用例模拟先取得发件、未取得收件、后到原字节核回。没有导入实际采用事件或后版先到的外部链，本项只验证本卡交付方向。 |
| H6 | N/A，本卡引用已有预约及范围，不创建经济量或消费桶。双工单用例验证两份独立预约，收件不写现场应用。 |
| H7 | N/A，CODE 卡。 |

### 回执比较盘点

| 比对对象 | 字段与依据 | 缺字段处理 |
|---|---|---|
| 发布原件 | technicalRelease.ts:47、76–100。原操作、发布与版本、主体、依据、逐工单基线与 Manifest、站点、许可、快照、窗口和条件。每版当前工单、目标及交付标识按 UUID 值各自唯一，逐张工单恰好匹配一项义务。 | 两侧逐项验证存在性，空引用、非有限版本、错来源、重复或缺少义务均拒绝恢复。 |
| 尝试与收件 | technicalRelease.ts:102–120。按原工单核 H46，另核交付与目标、范围、尝试、原摘要、主体和原决定。来源只存在待恢复记录中，不进入投递正文。 | 缺字段拒绝。旧记录缺工单先读相符的完整原版，保留原键和未知，再按原键确认。明确的 null 收件仍未知，不生成接受。 |
| 概览 | technicalRelease.ts:121–146。总数、当前目标唯一性、逐项身份、原件、历史版本顺序、接受和准备。 | 缺响应体、缺历史、缺站点或原件不一致均拒绝应用。 |

### 附加自查

| 项 | 核查依据 |
|---|---|
| 1 暂存原件 | WorkOrderTechnicalInboxV1.cs:50、123，保存点及锁探针覆盖四态。原件读取前排除本事务关系写入，不以进程内标记为证。 |
| 2 跨 Owner 引用 | TechnicalReleaseDeliveryService.cs:95，TechnicalReleaseMigrationTests.cs:134。缺失、空串、null、错 Owner、版本和摘要独立反例。 |
| 3 同根锁 | WorkOrderTechnicalInboxV1.cs:42，保存点及锁探针，正反顺序和重新取锁。 |
| 4 刷新在途 | TechnicalReleaseDeliveryView.spec.ts:81、146。签发或投递请求未完成卸载，重挂查询原键，未重复 POST。无强标签。 |
| 5 冲突及终态 | TechnicalReleaseDeliveryView.vue:62、190–215，组件用例 132、227、260 和恢复用例。明确回滚和暂停可恢复，真异体冲突不会覆盖原决定，补查原版被拒时继续保留未知。 |

## 原验收与修订覆盖

按 `engineering-oa.json /targets/10/source_sets` 登记顺序，复用同基线首轮 PRECHECK.md 与仓外 `exec-20261220T221050Z/AC.md` 的逐份 SHA256、逐项行号和原文比对。五组共 18、42、40、6、16 项。以下只列本次实际观察点，未将技术交付升级为完整业务场景通过。首轮历史证据、原台账和其他卡的验收结论不变。

| 原断言 | 本卡观察与边界 | 原责任出口 |
|---|---|---|
| AC-PLM-FB02-018 | 仅接受四种明确用途，旧字样没有默认映射。静态核对 Normalize，旧来源恢复未实跑。 | WP05-42 |
| AC-PLM-PG05-X011 | 补发原字节、后继不复制阶段、移出目标仍列待处置。两工单同域，未做跨站实际采用。 | WP05-36 |
| AC-PLM-LR02-017 | 每个目标独立核委托、许可、预约和范围。两根真实工单使用同一签署下不交叠的两份预约。不同许可正例未实跑。 | WP05-36 |
| AC-PLM-LR02-018 | 同一逻辑交付两次尝试、同原件和首次收件结果。 | WP05-36 |
| AC-PLM-LR02-019 | 正文异义拒绝，合法后继更新条件和范围版，保留旧版。未实跑替换整套工程基线。 | WP05-36 |
| AC-PLM-LR02-020 | 真实 TRIAL 许可与技术签发，不增加生产资格。 | WP05-36 |
| AC-PLM-LR02-021 | 单独收件后业务接受仍未知。独立 ECN 链未接入。 | WP05-27、WP05-36 |
| AC-PLM-LR02-022 | 收件、接受、资料缺项和准备分别保留，缺项说明由工单责任人提交。 | WP05-36 |
| AC-PLM-LR02-023 | 当前许可撤销后重评历史准备。新活动准入与专业实际处置另验。 | WP05-36 |
| AC-PLM-LR02-024 | 错 Owner、摘要、版本与标识在实际入口或合同探针拒绝，不能借用另一授权。 | WP05-36 |
| AC-PLM-LR02-025 | 双目标收件与未知并存，另测独立拒绝。未做 A 实际采用。 | WP05-36 |
| AC-PLM-LR02-026 | 发件先提交，查回空回执，后到原件按交付身份核回。应用先到的原业务事实未实施。 | WP05-36 |
| AC-PLM-LR02-027 | 固定要求基线、配置及输出引用，实际错用处置未实施。 | WP05-36 |
| AC-PLM-LR02-028 | 采用定义固定根、制造快照和范围。不生成开工、完工或入库。 | WP05-36 |
| AC-PLM-LR02-029 | 后继增加材料核查，目标 ID 沿用、范围升版、交付独立。 | WP05-36 |
| AC-PLM-LR02-030 | 移出未明目标仍列旧交付和待处置，原版分母不变。结构探针，未代判处置完成。 | WP05-36 |
| AC-PLM-LR02-031 | 以隔离时钟到达窗口末端，拒绝新尝试并保留原阶段。 | WP05-36 |
| AC-PLM-LR02-032 | ECN 未参与签发、许可或准备计算。通知撤回未实跑。 | WP05-27、WP05-36 |

| 修订目录原编号 | 观察与边界 |
|---|---|
| PE-HANDOFF-NAMESPACE-POS | 工单收件与投递核 H45、H46 原命名空间，保留版本和来源。 |
| PE-HANDOFF-NAMESPACE-NEG | 单独 H45 字样或其他 Sender 的样本被拒绝。 |
| PE-ENG-MULTI-OUTPUT-MANIFEST-POS | 消费冻结 Manifest、输出关系及其绑定摘要。实际签发用单一产出夹具，多产出整链未实跑。 |
| PE-ENG-MULTI-OUTPUT-MANIFEST-NEG | 输出关系或绑定缺失时拒绝，未改上游快照限制，缺失历史版仅静态核对。 |
| PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-POS | 保留专业设计和原分工，不推断 CP22 运行采用。 |
| PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-NEG | 未新增专业角色、活动准入或 CP22 额度，未运行跨专业链。 |

其余 104 项逐项保留原场景责任，均未在本卡运行。第一列为原编号与归档摘要前八位及行号，末列为 WP05-32 交付报告原行号和责任线索。历史责任不代表当前进度。

| 原断言与来源 | 场景 | 前卡行号与责任 |
|---|---|---|
| AC-PLM-FB01-001 494874d6 L67 | 计划已建但无试制许可 | 202 · WP05-22、WP05-23、WP08-03 |
| AC-PLM-FB01-002 494874d6 L79 | 变化通知不是复用决定 | 203 · WP05-24、WP05-42 |
| AC-PLM-FB01-003 494874d6 L91 | 正常各段独立交接 | 204 · WP05-23、WP08-03 |
| AC-PLM-FB01-013 494874d6 L351 | 新规则不改旧Baseline | 205 · WP05-39、WP05-42 |
| AC-PLM-FB01-014 494874d6 L363 | MATCH无REL许可 | 206 · WP05-33、WP08-03 |
| AC-PLM-FB01-015 494874d6 L375 | 历史采用与当前受阻并存 | 207 · WP05-36 |
| AC-PLM-FB01-016 494874d6 L422 | 获准试制产生最终证据 | 208 · WP05-23、WP05-24、WP05-42 |
| AC-PLM-FB01-017 494874d6 L434 | 强制前置不能后移 | 209 · WP05-33、WP05-42 |
| AC-PLM-FB01-018 494874d6 L446 | 试制失败不污染历史 | 210 · WP05-24、WP05-35、WP05-42 |
| AC-PLM-FB01-019 494874d6 L493 | 事后让步不倒签 | 211 · WP05-31、WP05-36 |
| AC-PLM-FB01-020 494874d6 L505 | 样品交付缺客户条件 | 212 · WP05-36、WP05-42 |
| AC-PLM-FB01-021 494874d6 L517 | 普通库存发运不再造制造 | 213 · WP05-36 |
| AC-PLM-FB01-022 494874d6 L564 | ECO使用已出具结果 | 214 · WP05-28、WP05-38 |
| AC-PLM-FB01-023 494874d6 L576 | 无暴露不能证明改善 | 215 · WP05-37、WP05-38 |
| AC-PLM-FB01-024 494874d6 L588 | 失败活动正常终结 | 216 · WP05-21、WP05-38 |
| AC-PLM-FB01-025 494874d6 L635 | 采购成品的有据例外 | 217 · WP05-11、WP05-42 |
| AC-PLM-FB01-026 494874d6 L647 | 自制工艺缺失不是例外 | 218 · WP05-21 |
| AC-PLM-FB01-027 494874d6 L659 | 工具规格与实例分开 | 219 · WP05-21、WP10-36、WP05-42 |
| AC-PLM-FB02-001 af24ff3f L291 | 100kg中80真实加工 | 220 · WP05-35 |
| AC-PLM-FB02-002 af24ff3f L303 | 领料并不等于投入 | 221 · WP05-35 |
| AC-PLM-FB02-003 af24ff3f L315 | 同运行内部回流不双计 | 222 · WP05-35 |
| AC-PLM-FB02-004 af24ff3f L327 | 面积不能直接换长度 | 223 · WP05-35 |
| AC-PLM-FB02-005 af24ff3f L339 | 表计复位不制造负量 | 224 · WP05-35 |
| AC-PLM-FB02-006 af24ff3f L351 | 不确定量不多放额度 | 225 · WP05-35 |
| AC-PLM-FB02-007 af24ff3f L416 | 6次里2次失败仍消费6 | 226 · WP05-35 |
| AC-PLM-FB02-008 af24ff3f L428 | 按钮重试不重复实际 | 227 · WP05-35 |
| AC-PLM-FB02-009 af24ff3f L440 | 未启动的拒绝操作 | 228 · WP05-35 |
| AC-PLM-FB02-010 af24ff3f L452 | 多腔一次与四件 | 229 · WP05-35 |
| AC-PLM-FB02-011 af24ff3f L464 | 计件已得但操作额度不足 | 230 · WP05-33、WP05-35 |
| AC-PLM-FB02-012 af24ff3f L476 | 换计量配置不清历史 | 231 · WP05-33、WP05-35 |
| AC-PLM-FB02-013 af24ff3f L541 | 少量销售补货仍可为生产 | 232 · WP05-42、WP08-18 |
| AC-PLM-FB02-014 af24ff3f L553 | PILOT不能遮掩缺设计证据 | 233 · WP05-24、WP05-42 |
| AC-PLM-FB02-015 af24ff3f L565 | 生产许可不授权试验更改 | 234 · WP05-42、WP08-18 |
| AC-PLM-FB02-016 af24ff3f L577 | 非实物分析不造许可 | 235 · WP05-22、WP05-23 |
| AC-PLM-FB02-017 af24ff3f L589 | 多目标同一次试制不双计 | 236 · WP05-23、WP05-33、WP05-35 |
| AC-PLM-FB02-019 af24ff3f L666 | TRIAL样件拟售出 | 238 · WP05-36、WP05-42 |
| AC-PLM-FB02-020 af24ff3f L678 | 合法后续使用不再制造 | 239 · WP05-36、WP05-42 |
| AC-PLM-FB02-021 af24ff3f L690 | 服务备件新制与现货 | 240 · WP05-33、WP05-36 |
| AC-PLM-FB02-022 af24ff3f L702 | 返工不是补造 | 241 · WP05-33、WP05-35 |
| AC-PLM-FB02-023 af24ff3f L714 | 一个批次混入新物件 | 242 · WP05-33、WP05-35 |
| AC-PLM-FB02-024 af24ff3f L726 | 通知更正不改用途 | 243 · WP05-27、WP05-36 |
| AC-PLM-FB02-043 af24ff3f L1166 | v2草案不自动停所有v1 | 244 · WP05-22、WP05-24、WP05-42 |
| AC-PLM-FB02-044 af24ff3f L1178 | 新版准则不能复制旧PASS | 245 · WP05-22、WP05-24、WP05-42 |
| AC-PLM-FB02-045 af24ff3f L1190 | 新证据不必新Plan | 246 · WP05-22、WP05-24、WP05-42 |
| AC-PLM-FB02-046 af24ff3f L1202 | 旧执行键不能改挂 | 247 · WP05-22、WP05-24、WP05-42 |
| AC-PLM-FB02-047 af24ff3f L1214 | 关键原证据撤回 | 248 · WP05-22、WP05-24、WP05-42 |
| AC-PLM-FB02-048 af24ff3f L1226 | 旧样件有限复用 | 249 · WP05-22、WP05-24、WP05-42 |
| AC-PLM-FB02-049 af24ff3f L1291 | 缺必需试验不能条件确认 | 250 · WP05-22、WP05-24、WP05-42 |
| AC-PLM-FB02-050 af24ff3f L1303 | 明确限定已证明环境 | 251 · WP05-22、WP05-24、WP05-42 |
| AC-PLM-FB02-051 af24ff3f L1315 | 缩范围不能删失败要求 | 252 · WP05-22、WP05-24、WP05-42 |
| AC-PLM-FB02-052 af24ff3f L1327 | 工具实例前置可以独立 | 253 · WP05-42、WP10-36 |
| AC-PLM-FB02-053 af24ff3f L1339 | 原试验仪器有效性不能后置 | 254 · WP05-24、WP05-42 |
| AC-PLM-FB02-054 af24ff3f L1351 | 监测不能替必需观察 | 255 · WP05-24、WP05-42 |
| AC-PLM-FB02-055 af24ff3f L1418 | 消费者不认识条件 | 256 · WP05-24、WP05-42 |
| AC-PLM-FB02-056 af24ff3f L1430 | 一次校验不代表全部实例 | 257 · WP05-42、WP10-36 |
| AC-PLM-FB02-057 af24ff3f L1442 | 条件完成不覆写确认 | 258 · WP05-24、WP05-42 |
| AC-PLM-FB02-058 af24ff3f L1454 | 限定DEV试制不循环 | 259 · WP05-30、WP05-31、WP05-42、WP08-18 |
| AC-PLM-FB02-059 af24ff3f L1466 | DEV硬前置不可后置 | 260 · WP05-30、WP05-31、WP05-42、WP08-18 |
| AC-PLM-FB02-060 af24ff3f L1478 | 观察触发后有旧在制 | 261 · WP05-30、WP05-31、WP05-42、WP08-18 |
| AC-PLM-LR03-001 d91d16d0 L244 | 只有ACK | 262 · WP05-33、WP05-35、WP08-03 |
| AC-PLM-LR03-002 d91d16d0 L256 | 真实建单但未投产 | 263 · WP05-33、WP05-35、WP08-03 |
| AC-PLM-LR03-003 d91d16d0 L268 | 普通草稿工单不冒授权执行 | 264 · WP05-33、WP05-35、WP08-03 |
| AC-PLM-LR03-004 d91d16d0 L280 | 投产回执先于建单回执 | 265 · WP05-33、WP05-35、WP08-03 |
| AC-PLM-LR03-005 d91d16d0 L292 | 投产与可停止性不同 | 266 · WP05-33、WP05-35、WP08-03 |
| AC-PLM-LR03-006 d91d16d0 L347 | 6投入只有4良品 | 267 · WP05-35 |
| AC-PLM-LR03-007 d91d16d0 L359 | 6预约只开工4 | 268 · WP05-35 |
| AC-PLM-LR03-008 d91d16d0 L371 | 整批投入不是逐个良品计量 | 269 · WP05-35 |
| AC-PLM-LR03-009 d91d16d0 L383 | 同单位返工与新替补 | 270 · WP05-35 |
| AC-PLM-LR03-010 d91d16d0 L395 | kg量不能套计件 | 271 · WP05-35 |
| AC-PLM-LR03-011 d91d16d0 L450 | 建单响应遗失 | 272 · WP05-33、WP05-35 |
| AC-PLM-LR03-012 d91d16d0 L462 | 原6改8 | 273 · WP05-33、WP05-35 |
| AC-PLM-LR03-013 d91d16d0 L474 | 预约成功Claim未知 | 274 · WP05-33、WP05-30 |
| AC-PLM-LR03-014 d91d16d0 L486 | 撤销后重放成功查询 | 275 · WP05-33、WP05-35 |
| AC-PLM-LR03-015 d91d16d0 L498 | 取消后真要重做 | 276 · WP05-33、WP05-35 |
| AC-PLM-LR03-016 d91d16d0 L553 | 建单6只开工3后到期 | 277 · WP05-33、WP05-35 |
| AC-PLM-LR03-017 d91d16d0 L565 | 停止先于最后准入 | 278 · WP05-33、WP05-35 |
| AC-PLM-LR03-018 d91d16d0 L577 | 建立先于停止不等已制造 | 279 · WP05-33、WP05-35 |
| AC-PLM-LR03-019 d91d16d0 L589 | 工序中不能瞬时停止 | 280 · WP05-33、WP05-35 |
| AC-PLM-LR03-020 d91d16d0 L601 | 先后未知且有迟到事实 | 281 · WP05-33、WP05-35 |
| AC-PLM-LR03-021 d91d16d0 L656 | 正常6最终只投产4 | 282 · WP05-33、WP05-35 |
| AC-PLM-LR03-022 d91d16d0 L668 | 累计2后4 | 283 · WP05-33、WP05-35 |
| AC-PLM-LR03-023 d91d16d0 L680 | 父累计与子明细 | 284 · WP05-33、WP05-35 |
| AC-PLM-LR03-024 d91d16d0 L692 | 库存入库失败 | 285 · WP05-33、WP05-35 |
| AC-PLM-LR03-025 d91d16d0 L704 | 余额可用不等许可有效 | 286 · WP05-33、WP05-35 |
| AC-PLM-LR03-026 d91d16d0 L759 | NOT_FOUND但在途 | 287 · WP05-33、WP05-35 |
| AC-PLM-LR03-027 d91d16d0 L771 | 确证从未发生 | 288 · WP05-33、WP05-35 |
| AC-PLM-LR03-028 d91d16d0 L783 | 部分投产取消 | 289 · WP05-33、WP05-35 |
| AC-PLM-LR03-029 d91d16d0 L795 | 根Cancelled子项未明 | 290 · WP05-33、WP05-35 |
| AC-PLM-LR03-030 d91d16d0 L807 | 取消与创建竞争 | 291 · WP05-33、WP05-35 |
| AC-PLM-LR03-031 d91d16d0 L862 | 6预约8实际 | 292 · WP05-33、WP05-35 |
| AC-PLM-LR03-032 d91d16d0 L874 | 同键身份内容冲突 | 293 · WP05-33、WP05-35 |
| AC-PLM-LR03-033 d91d16d0 L886 | 在制累计更正4到3 | 294 · WP05-33、WP05-35 |
| AC-PLM-LR03-034 d91d16d0 L898 | 结清后更正 | 295 · WP05-33、WP05-35 |
| AC-PLM-LR03-035 d91d16d0 L910 | 退回不等事件更正 | 296 · WP05-33、WP05-35 |
| AC-PLM-LR03-036 d91d16d0 L965 | 切换点旧WO仍未开工 | 297 · WP05-36 |
| AC-PLM-LR03-037 d91d16d0 L977 | 正常试制无循环 | 298 · WP05-23、WP05-33、WP05-35 |
| AC-PLM-LR03-038 d91d16d0 L989 | REL4与DEV2 | 299 · WP05-31、WP05-35 |
| AC-PLM-LR03-039 d91d16d0 L1001 | 采用已完成入库未完成 | 300 · WP05-35、WP05-36 |
| AC-PLM-LR03-040 d91d16d0 L1013 | 效果观察不能等总Closed | 301 · WP05-37、WP05-38 |
| AC-PLM-PG05-X003 f8187487 L70 | 安全释放20kg与库存未完：两层独立成立 | 302 · WP05-35、WP05-40 |
| AC-PLM-PG05-X004 f8187487 L103 | 根单Closed但子执行未知：未结20不得释放 | 303 · WP05-35 |
| AC-PLM-PG05-X008 f8187487 L229 | 两个租户同号ExecutionKey：不能用他租户回执恢复本租户 | 304 · WP05-33 |
| AC-PLM-PG05-X009 f8187487 L259 | 确认送审后有关键新事实：不能凭旧Readiness签字 | 305 · WP05-24、WP05-42 |
| AC-PLM-PG05-X012 f8187487 L353 | 多产出B缺报：各账按自己的事件，整组不假关闭 | 307 · WP05-31、WP05-35、WP05-36 |

## 2026-12-22 接合主线

DEV-2 从 `24e398e741e71e0e6f5d9b2ec20db42e2fb98c4a` 普通合并本地已核实的 `origin/main` 提交 `2abe0079db1f8c47515286b3f82c862606688110`。共同祖先为原开发基线。本次只接合和验证，原卡范围、返工轮次、122 项原验收与 6 条修订的观察边界不变。按接入目标重查六条直接依赖，更新上表中三处 WP14 行号。

本轮证据在 `D:/CP6-test-artifacts/WP05-34/sync-20261222T102616Z/`。两侧修改的文件交集只有下列两项，详见 `reuse-inputs.json`。

| 文件 | 处理及核对 |
|---|---|
| IdentityDirectoryCoreCatalogV1.json | 三段分别取双方完整并集，逐项比对后为 2,519 个触发器、784 个函数、369 条迁移。主线报工、预留处置、空间冻结、遥测四条迁移按时间排在本卡迁移之前。见 `catalog-union.json`。 |
| CP6.WebApi/Program.cs | 1150–1155 保留签发、投递和延迟解析的工程回查，1272–1275 保留收件、工序报工和报工依据接口。接口解析同一作用域的报工实例，收件不依赖该接口。六项各登记一次，两个方向与原补丁的稳定标识分别相同。见 `registrations.json`。 |

### 主线影响

| 主线增量 | 与技术交付的关系 |
|---|---|
| #1492 工序报工 | `ProductionExecutionOwnerV1.cs:57–81` 与 `WorkOrderTechnicalInboxV1.cs:50–57` 都读取已提交的工单和制造快照。前者还核工序下达和实绩，写 `cp6_mes_exec_v1.events`。后者按 H45/H46 和独立收件身份写原结果。未改既有工单读门、快照、PLM 服务或收件触发条件，收件不产生报工。 |
| #1494 站点冻结 | `SpaceFrozenWriteGateService.cs:66–76` 约束空间模型版本，`BizExceptionMiddleware.cs:46–54` 的新增处理限于 `/api/space`。本卡按原许可、委托和工单比对站点引用，未写空间版本。 |
| #1493 库存预留、#1500 库存配置、#1501 补货 | WMS 的库存预留和补货不改变 PLM 的 `ReleaseReservationService`。共享的 `OperationsOwnerV1.cs:297` 新增分支要求补货资源、generate 动作和最终校验回调，本卡 MES query 及 PLM 用途事务均不进入。 |
| #1497 遥测、#1499 任务登记 | 遥测使用独立 Owner 和路由。主线两处权限清单增量均在 WMS，MES 反射基线未放宽。任务登记未改本卡范围与依赖。 |

共同读取、依赖注入和目录有接合点，未发现改变双方业务决定的交叉。按派工只验证目录、迁移、权限和签发至收件路径，未扩跑其他业务用例。

### 本轮验证与未覆盖项

实际测试树为 `4c66d6b56fe5da8d1d8614507b47434b263b5ea1`。普通合并尚未提交时，测试器记录的 HEAD 仍为第一亲。各步骤分别使用本机重锁、Release、隔离 PostgreSQL 18 和 55471–55474 端口。测试使用 `--no-build --jobs 1 --timeout-seconds 900`。精确筛选见各步的 `*-filter.txt`。

| 步骤 | 本轮结果与原件 |
|---|---|
| 十项目构建 | 按原命令对 CP6.Tests 使用 `/m:2 --no-restore`，日志实际列出 9 个项目，314 条警告、0 错误。按测试器的 CLI 依赖另对 CP6.TenantStorage 使用相同参数并加 `--no-dependencies`，仅产出第十项，1 条 NU1510 警告、0 错误。见 `build.log`、`cli.log`、`projects.txt`。 |
| 目录重放 | `generate` 在输出模式导出目录。核心目录与工作区及 Git 原件逐字节相同，1,064,540 字节，SHA256 为 `2b5aeb600440a54a866aa8e10bd83cb895393afa1909dd46b050978c1d03dc7e`。依赖清单与 Git 原件逐字节相同，检出副本只有换行差异。见 `compare.json`。 |
| 五项门禁 | `gates` 的两项 MES 权限反射、身份依赖、迁移前滚与原子回滚通过。目录校验首次因 PowerShell 把普通空值传成空串，在生成模式参数检查处失败。用本地标记复现后改用显式空引用，只重跑这一方法，`catalog` 通过。最终 5 项通过、0 跳过。见 `parameter-check.json`、`results.json` 和两组 TRX。 |
| 双工单主路径 | `Wp0534_two_real_obligations_replay_identical_bytes_and_keep_unknown_denominator` 在 `pair`、`pair-retry` 两个新隔离库均达到 900 秒进程上限，未生成 TRX。含发现和清理的组耗时分别为 907.8 和 908.5 秒。未取得断言结果，两次均不计通过。隔离库已停止，见 `timeouts.json`。 |

历史 `rel-pair-current` 仅证明原卡候选，不能代替本轮主路径实测。其余 7 条后端方法按原件和相关输入复用，见 `reuse-inputs.json`、`reuse-results.json`。本卡页面、恢复逻辑、依赖锁和相关测试无变化，沿用原 2 个文件共 52 项前端测试、类型检查及隔离交互回放。未运行其他业务组、全量回归、真实库、实际采用或任何远端操作。

## 2026-12-22 R1 页面回执与目录接合

从 `9994fb10fd0b40c71965a5d440d7c599a2f38650` 接合本机已核实的 `origin/main` 提交 `691c693027e9c9acc8708124d03709862dc56530`。证据目录为 `D:/CP6-test-artifacts/WP05-34/r1-20261222T125918Z/`。原验收、修订、直接依赖及六条后续责任不变，见 `scope.json` 和上方剩余出口表。

### 页面确认条件

- 投递前从已校验的发布版目标取工单根，与 UNKNOWN、身份、原键和正文一起同步保存。`rootId` 在正文之外，投递和回查继续使用原合同。首次响应、按原键回查及明确待收件后的继续投递都要求 H46 工单与来源按 UUID 值相同。
- 回执不符时保留原记录并显示“结果未明”，禁止继续投递。旧记录缺工单时先读取原发布版，校验完整概览，再按发布、版本、目标、范围版本、交付和原文摘要找到唯一工单。仅在当前身份、请求及本地记录仍相符时补入来源，不覆盖已有工单。核实来源后仍保留原键，需再次选择“核对原操作”取得相符收件。原版读取失败不能据此认定投递回滚。
- 签发和概览共同要求每版当前目标的工单、目标、交付标识分别唯一。按规范化工单根逐项取出并移除已匹配义务，签发回执顺序可变。重复、缺项和多余项均拒绝。历史待处置义务仍单列。

### 接合与验证

主线仅与本卡共同改动核心目录及 `Program.cs`。目录把 `20261220174500_WmsControlV3` 放在遥测和本卡迁移之前。两侧并集含 2,544 个触发器、787 个函数及 370 条迁移，无重复。启动登记的两个方向分别与接合前的补丁标识相同，见 `catalog-union.json`、`registrations.json`。主线新增 WMS 功能审批与权限管理未改本卡 PLM、MES 判定或页面合同。

1. `WP0534.slnx` 按测试项目和租户命令行项目的引用收集十项目。对树 `b67ed6aa82a40132c9d2b4add2932ca441bace35` 运行一次 Release 构建，`/m:2 --no-restore`，313 条警告、0 错误。双工单用例在独立复核中耗时 1081.367 秒，原件为 `D:/CP6-test-artifacts/WP05-34-VERIFY/pair/results/p001.trx:8`。仅把该例超时从 880 秒调为 1800 秒，其他两个超时和全部断言不变，见 `timeout.diff`。本轮只编译，未重跑长用例。
2. 隔离 PostgreSQL 18 生成模式通过 1 项。核心目录 1,073,051 字节，生成的目录与依赖清单均与构建树中的 Git 文件逐字节相同，见 `generate/summary.json`、`compare.json`。依赖清单工作副本只有换行差异。
3. 修复前仅筛选新增的六个组件场景，错工单首次响应、错误回查、旧记录、重复目标签发与概览五项失败，正常逆序双目标通过。修复后本页全部 12 项通过，含工单字段单侧及双侧缺失、错误 Owner、大小写等值、在途刷新和迟到响应。见 `red.log:6–16` 和 `spec.log:4–18`。
4. 使用复核 `Independent.spec.ts` 的原样副本，仅选择之前失败的错工单回查、不同工单重复目标两项。两项均通过，另两项未选。见 `independent.log:4–10`。内部匹配函数现在要求调用方另传来源工单，缺失来源不得确认收件。类型检查 `vue-tsc --build` 退出 0，见 `typecheck-result.json`。
5. 以隔离模拟接口加载实际组件进行一次浏览器回放。两目标、原键同体、刷新零重发、错工单保键、大写同工单核销均通过，页面异常数为零，见 `replay.log:1`。未使用真实业务身份或外部收件服务。
6. 普通模式下两项目录门禁及本卡前滚均通过，3 项执行、0 失败、0 跳过。见 `catalog/results/p001.trx:8–9`、`p002.trx:8`。目录生成与门禁分别经本机重锁在隔离 PostgreSQL 18 上执行，使用 `--no-build --jobs 1 --timeout-seconds 900`。本轮端口已释放，见 `ports.json`。

前端验证树为 `a41452fce00a0c07361af07fc6d9037ed48ed7f9`，相对构建树仅增加本轮匹配逻辑、页面和组件用例的变更。其余历史证据只用于未改动的判定，见 `reuse.json`。未重跑全量、双工单长用例或既有权限反射，未执行远端操作、真实库迁移、实际发布或采用。
