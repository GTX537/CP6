# PERF-AUTH-ROOT-01 认证根等待与业务伙伴预登记

## 范围和证据边界

本卡由主总控在 DEV-4 单独派发。Main 基线为 `35f8e01d486ef3419fceebc9cc2a92d1ca33f41e`，工作分支为 `codex/perf-auth-root-01`。该基线的 `task-definitions.json` 和 `roadmap.json` 没有本卡，依据派工目录的 CARD、PROMPT、SCOPE-REVIEW-LEAD 执行。范围为根等待误报、预取与决定点复核、同机测量和安全回归。主总控确认无产品前置。原始证据位于 `D:/CP6-test-artifacts/PERF-AUTH-ROOT-01/exec-20261216T173728Z/`，以下文件名相对该目录。

## 400 的来源

本机正常四组均未触发 30 秒等待。四组结束后另开一个隔离库事务，取得同一认证根并保持 38 秒，8 个同会话请求并发。基线 8/8 返回 HTTP 400，耗时 30.128–30.195 秒。未调整应用、驱动或数据库超时。额外的阻塞组不计入正常分位数。

例如 `before2/per-request.csv` 的 `blocked8` 第 5 号请求，追踪标识 `cda16564ebd9a6bd30980c4c4dbfc21a`，后端 PID 18712。根语句有 476 个锁等待采样，最大查询年龄 30,063.499 毫秒。PG 记录 `57014 / user request`，驱动报 `NpgsqlException → TimeoutException`，执行策略再包成 `InvalidOperationException`。结合受控等待、客户端未中止、超时链、同 PID 的取消事件可判定为驱动读超时发起语句取消。单独的 57014 不能确定取消来源。基线 `OperationsOwnerV1.IsExpectedOwnerFailure` 允许该外层异常直接上抛，`BusinessPartnerController.Create` 将其当业务校验返回 400。对照 `commands.csv`、`activity.csv`、`pg-errors.csv` 和 `http.csv`。数据库初始化阶段的错误不属于请求窗口。

Linux 补测 2 原编号 5 留下约 30 秒根等待和事务中止，缺少异常类型及 SQLSTATE。它与本机复现吻合，不能据此断言历史样本的确切 SQLSTATE。

## 同机测量方法

Windows 本机 PostgreSQL 18、Release、同一个脚本和启动探针、独立新库、同租户同角色。调用 `POST /api/business-partners?preRegister=true`，沿用参考请求体、账号与会话准备、串行预热和采样顺序。并发组按同账号 4、同账号 8、不同账号 8、不同账号 4 的顺序，每组先预热两轮再发 50 次。不同账号使用真实登录后的 8 份独立测试会话，按并发数选用。计时全程持本机重任务锁。PG 逐语句计时、锁等待日志、约 50 毫秒活动采样、EF 连接日志和独立 .NET 探针两轮一致。参考副本未附 Linux 探针 DLL，Windows 启动探针源码在 `probe/StartupHook.cs`，只输出分类、异常类型、SQLSTATE、合成追踪标识、PID 及时间。保留失败行，逐笔核对成功预登记编号和创建者。

HTTP 从发起到读完正文。成功请求按最近秩取 p50/p95，50 次成功取第 25、48 个值。成功吞吐按成功数除以首发到最后完整响应的窗口。按追踪标识找到 EF 根命令和事务提交事件，限定同一 PID 和时间窗，再用 PG 的根语句完成到同事务 COMMIT 完成之差计算持有时间代理值，精度为毫秒。该值不含排队等根时间。数据为顺序短测，受热身、调度、锁排队及日志开销影响，不外推生产容量。

## 实现和锁内复核

- `CP6.Core/Services/Integration/OperationsOwnerV1.cs` 只为未切换且动作固定的伙伴新增、编辑在原 Read Committed 事务内、认证根前预取当前会话、角色、字段、菜单动作、数据范围及组织版本。预取不会产生写权限。原键命令的动作分派仍在围栏内。切换后的 Scope 路径保留原 IAM 共享锁。
- 获根后再次检查写入方切换状态。若发生切换，当前尝试回滚，返回 503 要求重新走入口。原业务表组、主数据表组、锁模式和顺序不变。写前重读原始身份及当前权限，比较用户、角色、策略、字段、目录、范围、组织版本和失效时间。角色或菜单动作撤销后恢复也会推进相应版本。以锁内结果进入业务体并写审计。提交前执行原对象检查、重新求值上述权限，最后再验原会话。
- `OperationsAccessV1.BusinessPartner.cs` 和 `BusinessPartnerService.Owner.cs` 使同一时点的写入、档案回读共用一次权限读取。可回读仍须同时具备启用菜单下的 `query` 和 `profile-query`。无回读权限仍返回空数据，名称字段继续独立遮罩，隐藏字段不能借编辑改写。
- 已确认回滚时，伙伴请求中的驱动超时、取消、锁不可用（55P03）、查询取消（57014），以及固定新增和编辑中的序列化失败（40001）或死锁（40P01）返回 `503 TECHNICAL_RETRY`。未改正式命令已有的整笔序列化重试分派。提交已发出或回滚失败仍优先返回 `503 OPERATIONS_OUTCOME_UNKNOWN`。业务校验、动作拒绝与重复代码沿用原结果，服务不盲目重放。
- 旧入口只提供业务键 `BpCd`，两个相同预登记竞争时保留一次写入和一次明确的 E10035。正式工作区按 `Idempotency-Key`、原正文和强标签执行同键重放。没有增加外部协议字段、权限豁免、表、函数、触发器、迁移或目录变更，未改 Program.cs、OA 和超时配置。

## 本机前后对照

下表均为毫秒，吞吐为成功请求数/秒，持有列为根完成到 COMMIT 完成。每行实际并发峰值按同一时刻已开始根命令、尚未结束事务的追踪数核对。原始明细见 `before2/` 与 `after/` 的 `summary.csv`、`per-request.csv`、`verified.txt`。每轮 HTTP 共 466 次，实际核对 308 条预登记及对应创建者，含预热和串行。两轮的请求追踪、分组和账号逐一对应。

| 账号 | 并发 | 版本 | 成功/总计 | 失败率 | HTTP p50 | HTTP p95 | 吞吐 | 持有 p50 | 持有 p95 |
|---|---:|---|---:|---:|---:|---:|---:|---:|---:|
| 同账号 | 4 | 基线 | 50/50 | 0% | 176.078 | 476.326 | 13.868 | 72 | 90 |
| 同账号 | 4 | 候选 | 50/50 | 0% | 142.646 | 300.595 | 22.665 | 43 | 52 |
| 同账号 | 8 | 基线 | 50/50 | 0% | 355.404 | 1054.531 | 13.469 | 77 | 92 |
| 同账号 | 8 | 候选 | 50/50 | 0% | 185.526 | 784.368 | 23.969 | 40 | 56 |
| 不同账号 | 4 | 基线 | 50/50 | 0% | 254.665 | 521.352 | 12.632 | 80 | 89 |
| 不同账号 | 4 | 候选 | 50/50 | 0% | 148.352 | 580.178 | 19.630 | 50 | 64 |
| 不同账号 | 8 | 基线 | 50/50 | 0% | 393.659 | 927.674 | 12.862 | 77 | 86 |
| 不同账号 | 8 | 候选 | 50/50 | 0% | 160.596 | 1120.098 | 19.720 | 50 | 64 |

正式组每笔锁内权限聚合由 4 次降至 2 次，串行每请求 SQL 执行数由 93 降至 87。四组持有 p50、p95 均下降，成功吞吐均上升。不同账号 4、8 路 HTTP p95 分别上升 11.3% 和 20.7%。查看各组第 48 个请求，4 路的根语句执行时间从 412.899 升至 483.762 毫秒，持有时间从 89 降至 62 毫秒。8 路的根语句从 836.732 升至 1039.069 毫秒，持有时间从 80 降至 49 毫秒。候选这两笔在根上等待的末次采样年龄分别为 478.747 和 1000.425 毫秒。尾部仍有根排队，不能据单轮短测认定所有分位均改善。详见 `comparison.log`。

| 单独强制等待 | 完成 | 失败率 | 返回结果 | 成功耗时及持有 | 请求耗时范围 |
|---|---:|---:|---|---|---:|
| 基线同账号 8 路 | 8/8 | 100% | 8 × 400 | 无成功、无提交 | 30128.379–30195.017 |
| 候选同账号 8 路 | 8/8 | 100% | 8 × 503 TECHNICAL_RETRY | 无成功、无提交 | 30132.415–30178.571 |

两轮 16 个受控请求均观察到同一超时链及 PG 57014。候选同一 5 号追踪在 PID 31028 有 469 个根锁等待采样，最大查询年龄 30,040.213 毫秒，HTTP 503。对照 `measure-before2.log`、`measure-after.log` 第 28–37 行。启动失败的 `measure-before.log` 未产生样本。修复 Windows 子进程环境与管道后才开始有效对照。

**补测 2 背景，跨机，不可直接比。** cp6dev/Linux 串行 50 笔 p50/p95 为 852/1905 毫秒，吞吐 1.067。同账号 4 路 50 笔 p50/p95 为 5448/13899 毫秒，吞吐 0.616，48 笔等待认证根，累计至少 196 秒。8 路中断，不同账号组未运行，未给这些组补算分位数。来源为派工目录 `diag-ref/REPORT.md` 第 25–55 行。

### 复核输入

| 输入 | SHA-256 |
|---|---|
| 基线 CP6.Core.dll | `37EC97377EA34AF069FB72F2BDE35DDC207B2ADD5B58D72099026AF524F4031F` |
| 候选 CP6.Core.dll | `200B71039FF5B79FC0D8C37DFBC4278A81407CCFE76F3681099E938CEA4FFE2D` |
| 基线 CP6.WebApi.dll | `EBC980BF07BBBA25133CD9E9B18B6CDE9C1E085B26FBE351312D79D11CD46097` |
| 候选 CP6.WebApi.dll | `75170D6C0189D55E6FE7BBDB1CD8F7C1421C9D540D64B434B531D5CBDA6A6DBC` |
| 两轮 measure_diag.py | `AFE621310E1F6C5BF56F143B0C0B94AAB48DD8D9EFDB662F60202C0FDD5AF62F` |
| 两轮 Trace.dll | `6CDD7BDE11A6D33848303FB6F992FCB760F7F21ADBE430F81ED19ADDAF5B30AC` |
| 基线 per-request.csv | `C074B9B5F3DA8306CDBD20137C384A10649BDCB2654F5E0086ACF8D3D1111A80` |
| 候选 per-request.csv | `CECE2E42C7DCCB5EC120DBFEDB6450E244E21C09EC07CE6481528A7CAD89CCF7` |

## 对抗探针与回归复核

自动用例在 `CP6.Tests/Erp/BusinessPartnerAuthenticationRootPostgreSqlTests.cs`。表中的名称省略共同前缀 `Partner_root_`。所有故障组按各自退出状态保留，不与成功样本混算。

| 验收 | 红态及证据 | 候选要求与实测依据 |
|---|---|---|
| 1 撤权 | red.trx 的 revoke 原本拒绝，但缺少锁前权限读取 | `rechecks_prefetch_against_committed_changes` 在截获根命令时用另一连接撤销 add，检查锁前字段和角色聚合已经执行。锁内 ACTION_FORBIDDEN，插入计数和六类原件均为零。 |
| 2 范围与切换 | red.trx 的 scope 仍写入，cutover 仅报围栏不可用 | 同方法的 scope 将范围 5 改为 1，旧意图 AUTHORITY_CHANGED。切换写入方则 TECHNICAL_RETRY，两种情况均在写入前停止。 |
| 3 ABA | red.trx 的 role-aba 和 menu-aba 均放行 | 同方法分别撤销再恢复角色动作、菜单动作，均按新的修订拒绝。 |
| 4 同账号同意图 | red.trx 旧键已防重，竞争双方均缺少预取。原正常回执重放已通过。加强后的 key-red.trx 用基线产品等锁，正式工作区返回 500 | `concurrent_pre_registration_uses_one_root_per_attempt_and_one_business_key` 用屏障同时到根。另由 `identical_command_key_returns_the_same_committed_receipt` 真实等锁拿到 503，核对六类原件为零，再持原命令键、预览和标签并发重试，只有一次写入和一次重放，两份回执逐字相同。 |
| 5 错误终态 | red.trx 的 5 种包装错误均直接抛 InvalidOperationException。before2 的真实阻塞组 8 个 400 | `transient_wrapper_rolls_back_and_permits_explicit_retry` 检查明确回滚，无自动重放，手动同体重试只写一笔。after 的 8 个 503 均为 TECHNICAL_RETRY。前端用例见下。 |

补充的 `has_one_acquisition_and_two_locked_permission_reads_for_both_participant_orders` 用两种访问顺序对根 SQL 和权限聚合计数。原回读终检故障用例改在 UPDATE 已返回、事务未提交时注入，避免依赖固定的第 4 次查询。新增 `lost_commit_acknowledgement_is_unknown_and_never_replayed` 复用 CommitFault，在数据库已提交后模拟回包丢失，以新连接验证实际行数。

初次伙伴组 `green.trx` 中 14 个新探针通过。扩展的旧伙伴迁移用例在基线和候选均因遗漏菜单动作而失败，见 `migration-base.trx` 及 `green.trx`。核对既有迁移 `20261120162000_BusinessPartnerCommandAuditReadV1.cs` 第 11–18 行后，仅在 BusinessPartnerIdentityPostgreSqlTests.cs:286 的精确动作清单补入 `command-result.audit.read`，保留“角色无自动授权”断言。没有更改迁移或权限数据。

前两项跳过已分别用 [Unicode 官方 15.0.0 测试数据](https://raw.githubusercontent.com/unicode-org/unicodetools/main/unicodetools/data/ucd/15.0.0/NormalizationTest.txt) 和仓库自带的 `cp6.web/e2e/business-partner-workspace-http.mjs` 补跑。浏览器脚本的临时副本只调整本地模块路径、代理端口 55954 和无头 Chrome 通道。真实 Vue 构建加 Main HTTP 验证退休成功回包丢失，传输重试只用一把命令键，刷新只查询原件。结果见 `wp04-01-browser.json` 和 `vue-partner-workspace.png`。未将跨仓 CRM 候选用例计作通过。

### 执行记录

运行环境为 Windows、.NET SDK 10.0.404、PostgreSQL 18，独立实例与 API 只用 DEV-4 的 55952–55999。构建、测试、计时及探针均通过 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 PAR-<步骤>`。Release 构建使用 `--disable-build-servers /m:2 /nodeReuse:false -p:UseSharedCompilation=false`，保留分析器，输出定向至本卡临时目录，关闭本轮 NuGet 审计。两轮有效测量参数见 `measure_diag.py`，PG 55962，HTTP 55963，输出目录依次为 before2 和 after。离线比对为 `summarize.py`、`check.py`。测试通过 `test.ps1` 显式设置 DOTNET_ROOT 及本卡夹具端口，传入 Release 测试程序集，筛选见 `filters.json` 和 `partner-final.ps1`。TRX 在 `trx/` 下，`verify-trx.py` 核对逐案结果、计数和文件摘要。

基线与候选 WebApi 构建均无编译错误，保留既有告警。加强的等锁同键用例在 `key-red` 用新测试程序集配合核过散列的基线产品 DLL 单独重放。第一次伙伴验证后只调整了旧权限测试清单并增加提交未知测试，产品程序集散列保持不变。两项目录门禁实际执行 `Reviewed_catalog_matches_packaged_migrations` 和 `Identity_dependencies_match_the_reviewed_definitions`。认证组覆盖状态、会话连续性、入口、策略、SSO、复用宿主与字段来源。权限组覆盖当前权限、过滤器、链路、服务、聚合、ERP 属性、字段判定与来源、目录及平台管理员过滤器。

最终按目录、权限、认证和伙伴四组计 **293 通过、0 失败、1 跳过**。唯一跳过为 `PGT017_verified_Sso_primary_resolves_the_same_accepted_factor_lockout`，专用跨仓 CRM 候选和观测连接不在本卡 Main 隔离夹具内，见 `Pgt017CrmLoginLockoutPostgreSqlTests.cs` 第 501–513、600–605 行。伙伴 52 项已含全部 15 个新后端探针、Unicode 和真实浏览器。另跑的 17 项是 15 个新探针及终检回滚、迁移动作清单的定向复核，不重复累加。历史失败和跳过原样列出。

| TRX | 通过 | 失败 | 跳过 | SHA-256 |
|---|---:|---:|---:|---|
| red.trx | 2 | 13 | 0 | `C02BEE85A3B15563D7199C1A7CEC818CEEB2D6D79F1C4B336A69D128DAEAF8DD` |
| key-red.trx | 0 | 1 | 0 | `1CC5004A1EE058660377CA6E81E962D661C72B3ECCA651BA06DEB6274E32FFBA` |
| migration-base.trx | 0 | 1 | 0 | `71B157D25539CC552DAB031C643F99D279C67683483B3C1768350DD3933EFCAF` |
| green.trx | 48 | 1 | 2 | `4C19A0C9C0AA7D15DD786F556F0AE39D03FEF783CA47A2A174CEC72306B31300` |
| unicode.trx | 1 | 0 | 0 | `F7DFB90C3BDC19FA4ECC9A10295352A29B9C373FE2378A2D59E7EE9F10596A3C` |
| browser.trx | 1 | 0 | 0 | `EEF2F7F6A7423DA6E5227BDE820272FE458C8C23F9789B9A168EF7A44DA112A8` |
| catalog.trx | 2 | 0 | 0 | `BDB2B06F09EAA74C4FD470D1CE264C0388E5E136AFC3F7A40758D880B6B48C2B` |
| permission.trx | 107 | 0 | 0 | `06DE867E838E7ACBA8C5BEC4FE7AF9D2E45A745342F3C0848BDF2DD321F8BBF0` |
| auth.trx | 132 | 0 | 1 | `3E6EB456F4339BBCAD60581F9556B73F3F8E6EBB6BC6701C58D6745ED7202CB8` |
| partner-final.trx | 52 | 0 | 0 | `1D646E110DD0951A2E300989602060D65C8D39567AD6487F57A18299D2A40EF2` |
| probes-final.trx | 17 | 0 | 0 | `3333C34079A1185A70B6FF3D1A3F38B80C6FDC0CD413718A9F5990FCFD9CDBE8` |

前端 `cp6.web/src/views/erp/BusinessPartnerAuthenticationRoot.spec.ts:18–58` 使用真实页面、Pinia 和 bpApi，模拟 HTTP 边界的 503 与 403。两次均保留原稿，第二次 POST 只在再次点击后发出，原业务键、正文及预登记参数相同。首次 npm 入口未解析到 Vitest，改用本地 Vitest 后发现测试替身将 primary 传给原生按钮，选择器失配。改为按登记文案定位，未修改产品界面。最终 Vitest 1/1，`web-final.log` SHA-256 为 `7D48FE15029F952120B83F83B4BE4EE826A282A90B8DBDA998B8F7AE402585D1`。Vite 构建通过，有分块大小提示。vue-tsc 应用类型检查退出 0。前端易失状态用模拟响应核验，驱动取消及状态码由真实 HTTP 组独立核验。

## 原 AC 与剩余出口

| 事项 | 本卡出口 | 余项与归属 |
|---|---|---|
| 8 路 400 | 同机控制组逐笔匹配追踪、异常链、取消来源和 HTTP，503 可重试，提交未知仍保留 UNKNOWN | 历史 Linux 单笔缺失的异常原件无法回补。跨机独立复测由主总控安排。 |
| 缩短根持有 | 按原会话重新取权，角色及菜单 ABA、范围、切换和提交终检均有探针。保留原根与表锁 | 不同账号尾部仍有等待。按派工范围锁粒度、分区、业务表组模式及锁序留给 PERF-BP-FENCE 先设计。 |
| 验证 | 四组同机前后测量、五类对抗探针、目录门禁与 Main 影响回归 | PGT017 跨仓 CRM 候选用例不适用本次环境。未运行四仓全量回归及 Actions。 |
| 采用与处置 | DEV-4 仅本地提交。已停止本卡隔离实例，按精确路径删除 PG 数据、编译输出，保留脱敏证据、脚本和 TRX | 未推送、未开 PR、未改台账，不宣称远端采用或部署。保留任务分支，交主总控独立复核、移交及席位处置。 |

本卡没有任务定义依赖边或其他未完成的原 AC。重步骤见 `heavy-evidence.csv`，25 步合计持锁 2722 秒。各命令输出的等锁秒数相加为 7954 秒，包含同时排队及本卡自己持锁的时间。按秒合并重叠区间并扣除本卡持锁，净等锁约 2422 秒。未达到有效 2 小时检查点。收尾记录见 `cleanup.log`。
