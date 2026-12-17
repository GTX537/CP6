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

## R1 · 正式命令的事务中止分类

本节更新上轮只在固定动作上识别 40001、40P01 的结论。起点 `e3e48c9977cad73e63fd5e8c65c988b19e8972c6`，第 0 步获取 `origin/main@405b5b81f9d7215dadcdd83dcf0ab09981f36fc8` 并无冲突合并为 `77c28fd964bc5a28ca692bca77976bba899e327e`。树 `177fbe055edc0db4524a11b2a3cb99ee3e6f9369` 与 INTEGRATION-2 复核一致。R1 证据目录为 `D:/CP6-test-artifacts/PERF-AUTH-ROOT-01/exec-R1-20261216T220141Z/`。原卡没有独立台账依赖边，本轮只处理复核 B01、相应重试提示和测试。

正式建档先用 `profile-query` 开启写事务，取得根后才按原命令选择最终动作。原逻辑以初始动作是否为 add/edit 决定如何处理序列化失败和死锁，导致执行策略包装后的异常越过正式控制器。R1 在 `OperationsOwnerV1.cs:283–343` 先核对事务阶段及回滚结果，再按底层异常分类。下表针对伙伴写命令。

| 条件 | 返回或处理 |
|---|---|
| 写事务已确认回滚，底层为 40001、40P01、55P03、57014、驱动超时或取消 | HTTP 503，`code=TECHNICAL_RETRY`。带原命令键的正式请求提示 `retry=RETRY_SAME_KEY`。 |
| 未确认回滚或提交结果未知 | HTTP 503，`OPERATIONS_OUTCOME_UNKNOWN` 和 `QUERY_ORIGINAL`，不使用失败语句的 SQLSTATE 推断回滚。 |
| 主体已明确作出业务拒绝 | 保留原码，包括带数据库内因的 409 异体冲突。 |
| 银行绑定资料确认 | 仅资料确认且属于本人的银行绑定变更时，已回滚的 40001 或数据库明确拒绝 COMMIT 的 40001 允许整笔重做，沿用最多三次。提交回包丢失、回滚确认丢失、40P01 均不触发此自动重试。普通资料仍保留原提交阶段 UNKNOWN 处理。 |

`BusinessPartnerWorkspaceV1.Commands.cs:75–100` 通过明确的提交失败类型区分 PostgreSQL 拒绝 COMMIT 与提交前回滚确认丢失，避免从一组异常中的第一项推断可重试。`BusinessPartnerWorkspaceController.cs:157–165` 保留原 JSON 字段、状态码和其他 503 提示。新增提示值只用于带幂等键的 TECHNICAL_RETRY。现有页面按状态码保留原请求，不自动重放。无前端产品改动。

未改认证策略、权限豁免、身份和权限预取、最终决定点复核、根语句、业务表组或持锁区间。按 R1 复用上轮四组测量，未重跑 p95。无超时调整、迁移、目录、Program.cs 或 OA 改动。第 0 步合入的 WP06-04 目录与迁移属于主线。PERF-BP-FENCE 边界、历史 Linux 原始证据缺口及远端采用安排不变。

### 红绿与对照

| 探针 | 合并树产品 | R1 产品 |
|---|---|---|
| 复核原件 `Verify_partner_formal_create_aborted_root` | 40001、40P01 的原始和包装四例均逸出 InvalidOperationException。55P03 对照通过 | 五例均为 503 TECHNICAL_RETRY，根与回滚各一次，六类正式原件计数全零 |
| `Partner_transaction_formal_command_uses_confirmed_outcome_before_dynamic_action` | 11 例中 9 例失败。已回滚的 55P03 和 57014 两个对照组提示 CONTACT_OWNER，40001 丢失回滚确认仍读取预览一次 | 11/11。正式建档和资料变更都检查状态、code、retry、根、回滚和六类原件。资料变更的多层异常包含 DbUpdateException、InvalidOperationException、PostgresException。回滚确认丢失不再读取预览，已确认中止的 40001 读取一次。 |
| `Partner_root_identical_command_key_returns_the_same_committed_receipt` | 真实 HTTP 等锁返回 TECHNICAL_RETRY，但提示 CONTACT_OWNER | 同时断言 503、TECHNICAL_RETRY、RETRY_SAME_KEY。回滚后六类原件均空，同键同体同标签并发只产生一份回执。 |
| `Partner_root_transient_wrapper_rolls_back_and_permits_explicit_retry` | 六例均通过 | 六例保持通过，每例依次覆盖固定新增和编辑。55P03、57014、40001、40P01、驱动超时、取消均可手动整笔重试。 |
| 主动拒绝、回滚与提交回包丢失 | 409、正式建档丢回滚确认、原 UPDATE 后失确认及提交后丢回包原有对照均通过 | 409 保留业务原码。回滚确认失败及提交回包丢失仍按 UNKNOWN 处理。另连数据库确认实际状态。 |
| 银行绑定整笔重试 | 沿用既有专项合同 | `Supplier_bank_forward_minimum_login_proof_successor_revocation_exports_originals_and_known_abort` 通过。CheckBindingRetry 以隔离库触发器验证 COMMIT 时 40001 三次耗尽、再次同键请求中语句级 40001 后成功、同键原回执重放。普通资料对照只尝试一次。 |

正式建档 40001、40P01 为控制器加真实隔离 PG 事务的语句发送前故障注入。未宣称构造物理死锁。HTTP 原键测试另用真实 Kestrel 和独立持根连接。六类原件分别为 heads、profile_revisions、relations、commands、audit、state_history。

### R1 复验输入

- 全部重步骤经 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 PAR-R1-<步骤>`。显式指定 DOTNET_ROOT，Release 构建保留分析器，使用 `--disable-build-servers /m:2 /nodeReuse:false -p:UseSharedCompilation=false`。仅本卡隔离 PostgreSQL 18，端口 55952–55999。筛选原件为 `filters.json`、`partner-final.ps1`，TRX 在 `trx/`，逐例核对脚本为 `verify.py`。
- 复核探针 `Reliability.cs` SHA-256 为 `B5C6155CA2036E95C0A47EDEE97FDF5F1B8F22D8952E54DF66361F129DE4212C`。只在临时目录用 Review.targets 加入测试程序集。两次 reliability 使用相同测试 DLL，SHA-256 为 `39308753B4A002F141231878210BCE1486B9318820C3D0C7389DE3DEB0FA0D74`。绿态逐一替换、核对候选产品 DLL，证据见 `reliability-products.json`。其余绿态用正常构建程序集，未引入复核源码。
- 候选 Core SHA-256 为 `5AD13A88A5917DFB2CB280CB9B4D98F16E6BD54FEA112AE8EE19B71E3EC679A1`，WebApi 为 `0B33718677BDB6E07415AB4B56107E4BF4DC7F9DDF61DCD5F930CD24EA169F52`，测试为 `C753564EA96BEAF9C7245EDD2C9DFA084C49763EC319B6B27E58D29C4BF146A2`。源码、修复前后程序集散列分别见 `candidate-sources.json`、`build-red-sha.txt` 和 `build-sha.txt`。

- 前端 Vue 应用及 Node 配置按 `vue-tsc --build --force` 校验，退出码 0。Vite 构建通过，有既有分块大小提示。仓库预登记组件 1/1，复核方 Resume.spec.ts 副本 4/4。首次临时 Vitest 配置的 vue-router 路径不匹配，未执行用例。按本机包入口修正临时配置后通过，未改复核探针或前端产品源码。覆盖在途卸载、同身份刷新只查原键、两种 503 保留原键、真实 409 不自动重放。
- `web.log` SHA-256 为 `3D7098C7272EB04CEF1E678F9E1BD33505CF3B6FD30BDC1DB879FBA2A59F59F7`，`resume-fixed.log` 为 `D6499BE66FC59C2F6B01E5859220C2FC8AC00334A5533AC1F5E3E9CB8C6BE30E`。真实浏览器回归沿用上轮本机脚本，用无头 Chrome 加载本轮新构建的 Vue 产物，结果见 `partner-evidence/wp04-01-browser.json`。成功回包丢失只使用一个退休键，刷新后未重复退休。
- 绿态 7 组按完整用例名和理论参数去重为 **317 通过、0 失败、1 跳过**。r1 与 partner-final 重叠 8 项，不重复累计。catalog、permission、auth 与上轮逐案一致。partner-final 保留上轮 52 项，增加固定动作 40P01。唯一跳过为 `PGT017_verified_Sso_primary_resolves_the_same_accepted_factor_lockout`，需要本卡范围之外的跨仓 CRM 候选及观测连接。两组红态保留用于对照。

| TRX | 通过 | 失败 | 跳过 | SHA-256 |
|---|---:|---:|---:|---|
| reliability-red.trx | 6 | 4 | 0 | `502323DD37D92B7713AA1BF0B00947581DDAAE3DDC97AFB959F54C10FE9D8466` |
| red.trx | 10 | 10 | 0 | `2AECD6409CACF9B4CEF1D9EE90EDB45E169B932F98A8A46737EC136CB952862C` |
| reliability.trx | 10 | 0 | 0 | `BBAD3881C40D4900F039F5A864BAE43A6CA3F8DB9A592BDFB7EF734EEF19166A` |
| r1.trx | 20 | 0 | 0 | `9774DF28648CA9637A5CB349EBBD83016166F7AA059C83DD75A69FCF92C611A8` |
| bank.trx | 1 | 0 | 0 | `2CA86D7E11D737C243BEA1EEB17833F8B007358C30A407DBB26200ECFD114CE1` |
| catalog.trx | 2 | 0 | 0 | `04491493D6FA1627AC72B55B2C8684ACF5C093071FABE99D4EC9F1FF61005E62` |
| permission.trx | 107 | 0 | 0 | `45425CF71564147EA3EF408420C333C76500FFB16D5768669EBA3A034E35C553` |
| auth.trx | 132 | 0 | 1 | `784B1183FA9655A324BE9BE5785C384C9FCB0CE2945DCACB95902FB2AC624538` |
| partner-final.trx | 53 | 0 | 0 | `3EE7E0D8244E2B5E9BE331AF4AE2734D601DEE239AD2BA832BB2A08AF019744D` |

R1 的 16 个重步骤共持锁 1957 秒。各命令排队秒数相加为 7268 秒，按秒合并重叠队列并扣除本卡持锁后，净等锁约 3422 秒。原件见 `heavy-evidence.csv`。本轮 B01 和重试提示已闭合，独立复核及远端采用由总控处理。未推送，未开 PR、改台账、部署或运行 Actions。

## R2 · 银行绑定提交结果的判定

R2 修复 B02，替代 R1 中仅凭提交阶段和最内层 40001 判断数据库拒绝的实现。R1 的 B01、授权、预取、根语句、业务锁、决定点和超时保持不变。本轮没有改变持锁区间，按返工卡不重测 p95。原 AC 的剩余出口仍为 PERF-BP-FENCE、跨仓专用夹具、历史 Linux 证据缺口及总控负责的远端采用。

- 起点为 `e6a6e6e405567dd21170a683d7d3c03f423545ab`。第 0 步获取并无冲突合入 `origin/main@a7e60fbbe914d3673c45dddeff4410265a661c76`，合并提交 `8d14c483d891b4360560f5b2e6ae85c019ee2c0c`，树 `b3913c01c47b310486b23b723d81fae7fb540e8f`。R2 只改 OperationsOwnerV1.cs、BusinessPartnerTransactionFailurePostgreSqlTests.cs 和本报告。
- 本轮证据相对 `D:/CP6-test-artifacts/PERF-AUTH-ROOT-01/exec-R2-20261217T040244Z/`。红态另从起点树 `c964bd1ef34c66f7e79519921b57ee7e97f2448a` 导出临时副本。仅叠加新测试和复核测试，产品保持 e6a6e6e4。绿态全部从合并后工作树构建。复核原件 Extra.cs 和 Reliability.cs 与独立复核的 latest 副本散列相同，只在临时构建中引用。
- 复核的 io-40001 红态是一次提交完成后回调抛出 IOException，内含模拟 40001。原逻辑丢失外层语义，发起第二个事务。两次均由独立连接证实 committed，调用端误收到成功。R2 还验证了回调直接抛出同型异常、包装异常以及在独立连接执行另一条真实 SQL 产生 40001，三者都会在原版触发错误重入。

### 判定边界

`OperationsOwnerV1.cs:302–307,326–356` 仅检查原始提交异常，要求直接的 PostgresException 40001。没有放行任何包装。只有直接异常仍不够，因为提交后回调也可以抛出同型的数据库错误。异常分支用 CLR 栈帧的声明类型核实 NpgsqlTransaction → EF RelationalTransaction → 当前 OperationsOwnerV1 的直接返回路径，识别异步状态机所属类型。既不匹配错误文案，也不读取栈文本。回调介入、类型信息缺失、非本次提交的错误或路径不符均不生成重试标记。驱动、EF 或运行时升级若改变这些帧，可能减少自动重试，调用方将得到 UNKNOWN 并按原键查回。升级时须复验真实延迟触发器。

事后回滚只用于原有清理及错误留存，不能证明提交失败。语句阶段仍由已确认回滚的原规则处理 40001、40P01、55P03、57014、超时和取消。银行绑定只对本人预览的已知序列化中止整笔重试，最多三次。未知结果保持 `503 OPERATIONS_OUTCOME_UNKNOWN / QUERY_ORIGINAL`。真实拒绝与明确回滚继续区分。

### 反例与证明范围

`BusinessPartnerTransactionFailurePostgreSqlTests.cs:107–240` 使用真实隔离库、实际 Owner、银行绑定重试循环、本人受保护预览和控制器结果映射。测试把业务体替换为读取事务号，在提交成功回调注入异常，或在提交前中止并丢失回滚确认。独立连接通过 `pg_xact_status` 查询每个事务，不用异常、内存标记或回滚尝试反推结果。该组证明调用次数和结果分类，不声称发生物理断网或重复落账。实际绑定落库与真实 HTTP 由单独回归验证。

| 案例 | e6a6e6e4 红态 | R2 实测 |
|---|---|---|
| 复核原件与仓库用例的 io-40001 | 各执行两次，两个 committed，误报成功 | 各仅一次 committed，UNKNOWN |
| 单独 IOException、内含 40P01、双子项 AggregateException | 均已正确处理 | 保持一次 committed，UNKNOWN |
| callback-wrapper、callback-direct、callback-command | 各两次 committed，误报成功 | 各一次 committed，UNKNOWN，不读取重试预览 |
| rollback-lost 配 40001 | 已确认实际 aborted，但调用端丢失确认 | 保持一次 aborted，UNKNOWN，不读取重试预览 |
| 本人银行变更的已确认语句中止和服务端 COMMIT 拒绝 | 沿用既有正向合同 | Extra 及 bank 组验证三次上限、非本人不自动重做、无残留、原键重试和回执一致 |

### 验证输入和复验方法

- 每个重步骤独立经 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 PAR-R2-<步骤>`，显式设置 DOTNET_ROOT。构建使用 Release、`--disable-build-servers /m:2 /nodeReuse:false -p:UseSharedCompilation=false`，保留分析器。测试用本机 PostgreSQL 18 新建隔离实例，只使用 DEV-4 的 55952–55999。原筛选式在 `filters.json`、`partner-final.ps1`，红态和复核额外测试通过 `Review.targets` 在临时构建中引用原件。正式回归卸下这些额外测试后只重建测试项目。
- 原件 Extra.cs 的 SHA-256 为 `1C220A50F415B1C50F765030F5F16ACE3040BE14303336A10DD8AF4721C3AECF`，Reliability.cs 为 `B5C6155CA2036E95C0A47EDEE97FDF5F1B8F22D8952E54DF66361F129DE4212C`。仓库新增用例所在源文件红绿两次散列均为 `D7DBE51B7FBCCB080D1AC55C0F7FAA4C46BD165D5CAB7601F0EB6F46471C6EBE`。
- 复核构建和正常构建的 Core、WebApi、PostgreSQL 产品程序集逐份 SHA-256 一致，见 `review-assemblies.json` 和 `normal-assemblies.json`。Core 为 `BFE30782F205C17BEEC7ACFF8AD740C78B64197D8E0A94480DB942EEF4C13ABC`。红态产品见 `red-assemblies.txt`。两次测试程序集分别为 `E573153E57A19DE3DC7CFF0B98D5E3F8F92E2BCA8CBCC1C0DB6148F4C0B8F1C2` 和 `D8B4CC5775EA2571D54D030EC9BC6805D5BC7E96452EEF37EAEAB5C17BE26C70`。Extra、Reliability 和真实供方银行专项运行于带复核用例的合并树构建，其余候选组运行于正常构建。
- 红态共 12 项，7 通过、5 失败。包括复核原件提交组 4 项和新增组 8 项，io-40001 的两种测试入口分别计入。红态失败现场在 `red.log` 第 9–76 行及 `trx/red.trx`。绿态 Extra 共 12 项，含相同 4 个提交用例。仓库新增 8 项均通过，7 个提交后异常各一笔 committed，回滚确认丢失一笔 aborted，8 项均未读取重试预览，控制器返回 503 和 QUERY_ORIGINAL。
- 前端 Vitest 旧预登记 1/1，独立复核 Resume 4/4，覆盖同身份刷新只查原键、两种 503 保留键和真实 409 不自动重放。vue-tsc --build --force 及 Vite 退出 0，Vite 有分块大小提示。详见 `web.log`、`resume.log`、`type.log`、`vite.log` 和 `heavy-evidence.csv`。未修改前端源代码。

### 结果、去重和未覆盖项

R1 七组按原筛选复验，使用认证组同输入复跑结果后，逐案名称、理论参数、状态和重复次数均与 R1 一致。七组 325 条通过记录，剔除 r1 与 partner-final 重叠的 8 项，合计 **317 通过、0 失败、1 跳过**。首轮 10 个复核原件已包含在这七组的 reliability 内。另有 Extra 12 项和仓库 R2 新增 8 项，总计 **337 通过、0 失败、1 跳过**。这是按不同测试名和参数计算的数量，其中独立探针和仓库用例有相同场景。红态和复跑不重复累计。

- 认证组首次 131/1/1。既有 `AuthenticationStatePostgreSqlTests.cs:112–130` 并发轮换对照 `family=false` 预期 E-SEC-007，实得 E-SEC-008，见 `auth.log:7–16`。该用例直接调用认证服务，未经过伙伴写入。没有修改代码、程序集、过滤式或超时。另起隔离 PG 整组复跑 132/0/1，两个 family 取值都通过。首次差异未复现，原因未确定，保留首次 TRX，不宣称该并发问题已修复。
- 唯一跳过为 `PGT017_verified_Sso_primary_resolves_the_same_accepted_factor_lockout`，需要独立 CRM 候选和观测连接，与 R1 一致。没有把它计作通过。catalog 实跑打包迁移及身份依赖两项，伙伴 53 项包含真实 Chrome、Main HTTP 和 Unicode 15。浏览器丢失退休成功响应后只用了一个命令键，刷新未重复退休，原件在 `partner-evidence/`。
- `verify.py` 核对每份 TRX 的逐项结果、重复次数和计数，复核原件 Extra 逐项对照 INTEGRATION-2 最新复核组。原始数据在 `trx/`，汇总见 `verified.txt`。web.log 的 SHA-256 为 `8EEDF6C549DDCB3DF7E367C75E934F08D91A1B263C13856BFFAA29DDC21E0AF4`，resume.log 为 `A9470CDF2AD8EB9CE884BBDDE65716C70B82186EA6B77615F3E399357C5F7375`。

| TRX | 通过 | 失败 | 跳过 | SHA-256 |
|---|---:|---:|---:|---|
| red.trx | 7 | 5 | 0 | `A35270B65E2343C6EA2FA28EE1EBA22950ADA5CF881BEAB55D9D1F03A9D7BB1C` |
| r2.trx | 8 | 0 | 0 | `563EB1BB1B25D2A7F9533C1D85071E9563BA0E837F54283ED543D5FF3102626F` |
| extra.trx | 12 | 0 | 0 | `4EABDCE15675F58881F253BC772FE3609CB3505C2AD14E9F81A9394A1454BAD7` |
| auth-repeat.trx | 132 | 0 | 1 | `7E4A8CEC3B6B1C711BEE0FEA9D12B05FBC652E6EB9074308585C7587B1ADDDAE` |
| catalog.trx | 2 | 0 | 0 | `05438FF8F39EA926C9EDC23155CB898293233F68A4CBB5758AF5A7C562611E90` |
| permission.trx | 107 | 0 | 0 | `705592D27A1A39CB344D776B0031C53322FDE779CBA1A70790D0768856123425` |
| auth.trx | 131 | 1 | 1 | `A15B6045BCA32E54514644DFD27C062FA4B92261289A7D93677A2878430BBB56` |
| partner-final.trx | 53 | 0 | 0 | `B9283D2C274A6C1EA26945A093FFBC05709DD74D6139992B0D92EE0A3F3A39EE` |
| reliability.trx | 10 | 0 | 0 | `1C11DD3BC18EFCBAB903B5E1A35596292C9CDBE4ADE3ED0A1E80224CF6B5D7F8` |
| r1.trx | 20 | 0 | 0 | `201CA90E1668B52D8D633B2E97525A2F8DF844A4BE6EA3654A7EB6BCE7E7AA89` |
| bank.trx | 1 | 0 | 0 | `F225FF202D3ADD0189C8B350BCBE5367BBC649B893D83585B3704F3F04A9C4AB` |

18 个重步骤共持锁 2539 秒。每个命令排队时间相加为 12262 秒，按秒合并重叠区间为 9794 秒，再扣除本卡自己持锁的重叠时间，净等锁约 9135 秒。明细见 `heavy-evidence.csv`。本轮没有推送、开 PR、改台账、执行 Actions 或自行释放席位。B02 交总控安排最后独立复核。

## R3 · 按本次驱动提交的实际结果判定（BLOCKED，未验证）

R3 经用户追加授权，只处理 B02 尾项。起点 `7d26720b8e90a18aff31b556a75de2ff4c9d065e`，获取并普通合入 `origin/main@d0471ead0bad4657f3b0c86c30370b868729b9c4`，合并提交 `44668ed07a050c74c400b14f290bc1e570789055`。合并树 `63db32a2ea66ad8681723d17c3aeeaa4f48c88dc` 与 INTEGRATION-2 复核树一致。

复核在同一合并树上确认，提交后回调直接转交另一连接的 Npgsql 或 EF 提交任务时，旧实现把另一笔事务的 40001 算作本次拒绝。两种情况均观察到本次业务事务两次 committed、读取一次预览、调用方收到成功。见 `D:/CP6-test-artifacts/PERF-AUTH-ROOT-01-VERIFY-R2/boundary/logs/p001.test.log` 第 18、36 行。这是复核的历史失败证据。

本轮删除栈帧判断。伙伴写入沿用 EF 事务事件的提交前、抑制、提交后及错误通知，原 Owner 负责跟踪清理、回滚和释放。只在提交前回调结束后核对当前 EF 事务、绑定的 NpgsqlTransaction 实例及连接，且只在该实例的 CommitAsync 调用内记录直接返回的 40001。标记限于本次执行，外层核对异常对象身份。提交前后回调、其他连接、包装异常或事后回滚均不能提供此证据。语句阶段确认回滚的分类、本人预览和三次上限不变。参照 [EF Core 10.0.15 的提交与释放流程](https://github.com/dotnet/efcore/blob/v10.0.15/src/EFCore.Relational/Storage/RelationalTransaction.cs#L149-L191)，升级 EF 时应核对事件及清理约定。

新增 `Partner_commit_boundary_retries_only_the_current_driver_commit` 五例。forward-npgsql 与 forward-ef 由第三连接核对两边的 pg_xact_status，要求业务只提交一次、回调事务中止、不读取预览，并返回 503 UNKNOWN 和 QUERY_ORIGINAL。before-40001 检查提交前回调失败。own-commit 通过延迟触发器使本次首次提交失败，要求第二次成功。own-limit 检查三次上限。测试一并核对事件顺序、事务实例、事务 ID 和连接释放。未改授权、预取、最终复核、根语句、持锁区间或超时。未改前端、迁移和目录。

证据目录为 `D:/CP6-test-artifacts/PERF-AUTH-ROOT-01/exec-R3-20261217T133719Z/`。按本轮必要测试口径，修复前只选 5 个新增用例，候选只选 BusinessPartnerTransactionFailurePostgreSqlTests.cs 的 25 例和 BusinessPartnerAuthenticationRootPostgreSqlTests.cs 的 16 例。两个文件均属同一分部类，按文件内的方法筛选。旧 337 项、前端、浏览器、目录和性能组不在本轮范围。

**验证阻塞。** 首次红态构建经 heavy-guard 排队 7200 秒，之后按剩余墙钟预算分别限时等待 5500、660、85 秒，全部退出 75。合计净等锁 13445 秒，持锁 0 秒，未实际启动 dotnet。仅调整守卫排队上限，未更改应用或测试超时。见 red-build.log、red-build-run.log、red-build-last.log、red-window.log、heavy-evidence.csv 和 wait-times.json。最后一个持锁标签为 PGT-rest。未干预其他席位。

| 输入 | 实跑 | 状态 |
|---|---:|---|
| 7d26720b 红态，仅新增五例 | 0/5 | NOT_RUN，未取得构建锁 |
| 合并树候选，事务故障文件 | 0/25 | NOT_RUN |
| 合并树候选，认证根文件 | 0/16 | NOT_RUN |

没有本轮 TRX。静态核对了允许文件、红态产品原件、两边新增测试文件一致性、筛选式及差异格式。编译、转交反例、真实服务端正例、三次上限、回调和释放行为均未在本轮实际验证。此前的复核失败不计为本轮测试，不能据本节宣布 B02 已闭合。红态临时导出已清理，无本轮 PostgreSQL 实例或编译输出，端口 55952–55999 无监听。待主总控安排可持锁的续验窗口，按证据目录 RESUME.md 先完成新增红态，再按同一输入一次执行两文件回归。未推送，未开 PR 或改台账。
