# DEVOPS-LINUX-01 Linux 测试兼容与全量跑法

DEV-2 登记任务为 `DEVOPS-LINUX-01B`，基线为 `ccec783c9145a5c0dc47d390c6251b7a6666b362`，分支为 `codex/devops-linux-01b`。范围为移植草案卡 1 第 1–6 条。本卡只在席位工具登记，六项验收出口均在下表。

| 条目 | 根因与改动 | 验证入口 |
| --- | --- | --- |
| 1. PostgreSQL 夹具 | Ubuntu 的 PostgreSQL 默认 socket 目录可能由系统账号持有。`CurrentPermissionPostgresFixture` 与 `TenantStoragePostgresFixture` 共用 `FixturePlatform.PostgreSqlSocketSetting`，在非 Windows 上将 socket 绑定到权限受限的夹具根，支持目录名中的引号、逗号和空格。`TenantManagement` 及目录系列委托至前者。ERP 租户、身份租户、服务撤销和服务令牌系列委托至后者。恢复副本也沿用前者。 | `PostgresFixturePlatformTests.PostgreSqlSocketSettingUsesOnlyThePrivateRoot` 强制两平台分支，Windows 对照运行权限和租户两套真实 PostgreSQL 夹具。 |
| 2. CSV 与文本导出 | `StringBuilder.AppendLine` 在 Linux 写 LF，在 Windows 写 CRLF。OTD、往来单位、订单、产品、版型清单和标签、MES 计划达成、WMS 报表与 Space Excel 预检的行分隔符改为显式 CRLF。同类纯文本下载覆盖订单简易传票和 FSC 回退文件。原表头、内容、转义、精度和 BOM 沿用现有规则。已有跨平台固定换行的未出货订单、原生业务伙伴工作区和库存导出沿用各自实现。Space 测试数据生成器的固定 LF 属于其既有输出。 | OTD 现有 BOM 和行分隔断言，WMS 报表完整字节内容断言，Space CSV 和 FSC 末行断言，以及订单可读范围内的导出测试。 |
| 3. 可执行文件名 | `PrivacyRestoreCandidateFixture` 把 `pg_dump` 和 `pg_restore` 拼成固定的 Windows 文件名。两个 CRM 跨仓测试同样写死 `dotnet.exe`，询价集成夹具还使用机器专属路径。相关宿主统一使用平台扩展名。调查到的 AutoCAD 和 Windows 原生容量工具仍沿用其 Windows 专用合同。 | `PostgresFixturePlatformTests.ExecutablePathUsesPlatformExtension` 在 Windows 强制两种文件名，原生恢复测试执行实际 `pg_dump` 和 `pg_restore`。CRM 跨仓执行按脚本前置单列。 |
| 4. 审批详情路由 | `UriKind.Absolute` 在 Unix 可把以斜线开头的路径识别成绝对文件 URI。审批面板和待办共用的 `RenderDetailRoute` 按根相对路径判断，拒绝含外部路径前缀、反斜线或控制字符的模板，保留业务键的 URI 转义和原有占位符约束。 | Windows 原程序集探针和候选探针对照合法链接与三个编码边界，此外运行面板、待办及新路径测试。 |
| 5. 超时 | DatabaseInit 子进程、目录 HTTP、普通认证 HTTP 和目录数据库等待的默认预算保留原值。允许按验证环境显式覆盖。目录测试以实际 PostgreSQL 锁状态或连接池租约归还为条件，使用取消预算，并在等待目标状态时提前报告已经完成或失败的请求。目录 HTTP 夹具复用席位端口，便于固定端口验证。 | 八条源线索逐项记录在下表。`OwnedTestTimeoutTests` 覆盖默认值、显式秒数、错误值、条件达成及请求提前失败。 |
| 6. 全量运行工具 | `eng/development/run-cp6-tests.py` 使用默认 bin/obj，构建并设置三个 CLI 路径。两个指定业务证明独立成区。订单定价按方法及其理论数据行切段，每段有独立进程、PG 根和端口。跨仓 CRM 项在分区计划显式记录。 | Windows 用实际发现列表核对全量计划，并定向运行小分段。运行方式见 [DevOps 入口](../../README.md#本地运行-cp6tests)。 |

## 超时线索

| 用例 | 编译后执行路径及判定 |
| --- | --- |
| `DatabaseInit_bootstraps_once_and_preserves_existing_account_and_role_configuration` | 同一用例启动多次 DatabaseInit。每个子进程按退出事件等待，默认各 180 秒。超时保留对应场景与日志位置。 |
| `DatabaseInit_resumes_after_migrations_and_default_role_without_restoring_its_navigation` | 已迁移且角色已备的场景也走同一退出等待。日志区分子进程无进展和长期初始化，保持原通过标准。 |
| `Aborted_HTTP_request_cancels_blocked_query_and_returns_pool_capacity` | 先观察目录读取的 PostgreSQL 锁等待，再发取消，等待实际池借用数归零。 |
| `Source_expiring_while_directory_query_waits_discards_result_and_releases_lease` | 先观察实际锁等待，再推进测试时钟。继续验证 503、后续恢复及租约归还。 |
| `Cancelled_product_collection_releases_blocked_PG_query_and_recovers_pool_capacity` | 使用同一锁状态探针，在取消后检查租约归还。若租约持续存在，保留 PostgreSQL 活动和请求计数诊断。 |
| `Mutable_original_options_cannot_expand_or_retarget_the_frozen_host` | 目录 HTTP 客户端默认仍为 20 秒。可配置请求预算，继续以原行为和授权断言判定。 |
| `Current_revocation_and_tenant_eligibility_use_ordinary_identity_on_every_read` | 使用相同的目录 HTTP 客户端预算。必须继续实测每次读取的当前撤权和租户资格。 |
| `Actual_five_PIN_failures_require_fresh_full_authentication_even_if_device_fields_are_restored` | 实际 API 进程已按监听就绪信号等待，随后由客户端等候请求完成。默认仍为 30 秒，显式测试调用参数优先。 |

服务器的八条错误仅用来定位路径。Windows 父提交的目录 HTTP 夹具写死端口 0，因此按席位要求不运行该组父提交。相关错误的 Linux 复现、阈值原因及产品缺陷归属须在后续 Linux 执行时确定。

Windows 父提交中，`configured` 和 `migrated-role-only` 子进程约用 115 秒。较慢环境有可能触及 180 秒的单进程预算。目录锁等待用例的 8 秒是测试观测预算，目录和 PIN 用例的 20／30 秒是客户端预算。后续 Linux 若继续失败，应凭观测到的锁状态、HTTP 结果及子进程日志区分测试预算耗尽和业务失败。

## 验证记录

Windows 本机使用 .NET SDK 10.0.404 和 PostgreSQL 18.6，在分配端口 55471–55479 执行定向验证。验证记录、用例预检、实际 TRX 和 SHA-256 位于执行回执目录。WSL Ubuntu 经前轮核对缺少 .NET SDK 10 和 PostgreSQL 18，本轮按重开补记沿用该结论。Linux 平台实跑和全量结果留给总控指定环境验证，并与本回执的 Windows 结果配对。

- 合规的 Windows 父子对照共有 117 条，按用例名逐条比对结果一致。候选新增单元探针 31 条，权限反射 60 条，均通过。父提交的恢复组原始 TRX 包含一条使用端口 0 的 TCP 提交回包代理用例，该条从对照计数剔除。候选预检排除了该代理的两个用例。
- 候选发现 9,223 条用例，计划分为 81 区，其中订单定价 57 段，6 条 CRM 跨仓用例另记。普通分区、两个指定单例和首个订单定价分段的发现及预检计数一致。
- 候选 Windows 定向验证通过 232 条，失败和跳过均为 0，其中固定端口目录组 20 条、目录 CLI 1 条、WMS Owner 补验 3 条。目录组实测 PostgreSQL 使用 55471，HTTP 使用 55474。
- 全量脚本另通过 3 条 Windows 冒烟。正常入口构建测试与 CLI，库存读取场景实际调用租户 CLI，两个订单定价分段使用各自 PostgreSQL 根目录，主库端口分别为 55471、55475。两份 TRX 的执行时间区间重叠。
