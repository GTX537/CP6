# DEVOPS-PGBASE-01 · PostgreSQL 18 基准库

本卡从 `origin/main` 的 `ea0fc58bb9c31927fc0a04b9690684c0e324caa8` 开工，在 DEV-1 的 `codex/devops-pgbase-01` 执行。范围覆盖本机生成和还原、PostgreSQL 词条脚本、本地 Compose 文件和历史库升级验证。卡片只登记在固定席位工具中，无任务定义依赖或原 AC 余卡。

## 生成与还原

生成脚本从本地已核实的 `origin/main` 或其祖先提交导出源码并编译。它启动独立的 UTF-8 PostgreSQL 18 集群，使用仅监听回环地址的 SCRAM 连接，在禁用后台服务的条件下执行现有 `DatabaseInit`。manifest 记录完整源码 SHA、PostgreSQL 版本、四条迁移链、归档大小及 SHA-256、各表行数和归一化 schema SHA-256。行数按物理分区分别计入表键。schema 比较保留 DDL 与 ACL，统一换行为 LF，去掉 `pg_dump` 每次随机生成的配对限制标记。归档与 manifest 保存在 Git 工作区之外。[生成脚本](../../../../eng/pg-baseline/New-Cp6PgBaseline.ps1)

用 PowerShell 7.4 或以上版本和该提交要求的 .NET SDK 执行。下面的工作、输出目录和端口是本卡示例。传入 `-PgBinDirectory` 可使用未加入 PATH 的 PostgreSQL 18 工具。

```powershell
pwsh -File eng/pg-baseline/New-Cp6PgBaseline.ps1 -SourceRef origin/main `
  -WorkDirectory 'D:/CP6-test-artifacts/DEVOPS-PGBASE-01/manual/work' `
  -OutputDirectory 'D:/CP6-test-artifacts/pg-baseline/manual' -Port 55443 `
  -DotnetRoot 'C:/Program Files/dotnet'
```

先在目标 PostgreSQL 18 创建专用空库，并为还原角色提供 libpq 密码文件。Linux 可将路径指向权限为 `0600` 的文件。将归档和 manifest 放到同一可信来源提供的目录后执行还原脚本。脚本检查归档文件名、大小、SHA-256、源和目标 PostgreSQL 大版本，保留归档 ACL，使用目标登录角色作为对象所有者，并在一个事务内提交还原。[还原脚本](../../../../eng/pg-baseline/Restore-Cp6PgBaseline.ps1)

```powershell
pwsh -File eng/pg-baseline/Restore-Cp6PgBaseline.ps1 `
  -DumpPath $dump -ManifestPath $manifest -PgHost 127.0.0.1 -Port 55442 `
  -Database cp6_restored -User cp6_baseline_owner -PgPassFile $privatePgPassFile
```

扫描脚本会解码归档、扫描 schema、COPY 数据和 manifest，并报告命中类别和字段计数。扫描结果与隔离建库及种子来源共同作为证据。模式检测覆盖常见令牌、密码哈希、私钥、带凭据的连接串及常见个人信息字段。[扫描脚本](../../../../eng/pg-baseline/Test-Cp6PgBaseline.ps1)

## 首管理员裁定

BUG-801 的首管与初始角色绑定由同一事务建立。当前 `DatabaseInit` 在 `CP6.WebApi/Program.cs:1876–1881` 调用固定首装口令，`CP6.WebApi/Seed/InitialAdministratorSeed.cs:14–36` 在已有用户时直接返回，并使用 BCrypt 保存首装密码。该路径没有部署注入口令配置。Web 登录在 `CP6.WebApi/Controllers/Sys/AuthController.cs:142–147` 通过 BCrypt 校验，`CP6.Core/Services/Sys/BCryptPasswordHasher.cs:15` 对无效哈希返回失败。

生成器保留首管记录 ID 和种子引用，把密码置空并设置 `MustChangePassword`。归档内没有可登录管理员，重跑 `DatabaseInit` 保持这项裁定。后续如需提供管理员登录，应另行确认受支持的部署凭据注入或恢复入口。

## PostgreSQL 词条和 Compose

导出脚本产出包含全局词条与租户覆盖的 UTF-8 JSON。导入脚本从客户端标准输入读取 JSON，按 `(LangKey, TenantId)` 在事务中 upsert，保留既有行的 ID 和审计字段。目标库须先具备 PostgreSQL 版 `Sys_Langs` 表及其 `NULLS NOT DISTINCT` 唯一索引。[导出脚本](../../../../deploy/export-langs.pg.sql) · [导入脚本](../../../../deploy/import-langs.pg.sql)

当前主线的 `DatabaseInit` 原生种子生成 4,166 条词条，版本化快照有 4,427 条。仅执行 upsert 会得到 5,408 条，含 981 个只在运行时种子中的键。按本卡词条计数要求，**生成器仅在私有新库内以该提交的快照作为导出归档的完整词条集**。981 个原生种子独有键留在当前产品种子中。独立词条导入保留目标库中未出现在导入文件里的其他键。后续运行 `DatabaseInit` 会再次补入当时种子所需的缺失键。

本地 Compose 包括 PostgreSQL 18、Redis、RabbitMQ、Kafka、一次性 `db-init`、API 和 Web。API 等待初始化成功。运行者通过受控配置提供 `POSTGRES_PASSWORD`、`CP6_PG_CONNECTION`、`RABBITMQ_PASSWORD` 和 `JWT_SECRET`。连接配置指向 `cp6-db:5432` 的 `cp6` 库，并与 PostgreSQL 服务本地口令相符。Compose 的空库初始化沿用产品首装行为。API 和 Web 的主机端口只绑定回环地址。[本地 PostgreSQL Compose](../../../../deploy/pg/compose.yaml)

## 本机验收

Windows、本机 PostgreSQL 18.6、.NET SDK 10.0.404。最终生成端口为 55443，还原库端口为 55442，API 为 55452，词条探针为 55440。全部服务使用回环地址，API 使用进程内缓存和私有测试配置。验收证据位于 `D:/CP6-test-artifacts/DEVOPS-PGBASE-01/exec-20261211T110000Z/logs/`。

| 验收项 | 结果与证据 |
| --- | --- |
| 同提交独立生成两次 | 两次 schema SHA-256 一致，且与独立新库一致。摘要为 `1798a263a1f85e1f0c79ac90f73a7929fba0799b00295b26908f157b992e877e`。见 `normalized-acceptance/repeat-schema.json`、`fresh-schema.json`。 |
| 独立空库还原并启动真实 API | 还原后有词条 4,427、菜单 199、角色菜单绑定 172、菜单动作 615。两个健康入口均返回 200。就绪响应使用主线注册名 `sqlserver` 和 `redis`，实例实际配置为 PostgreSQL 和进程内缓存。见 `normalized-acceptance/restored-reference-data.json`、`api.json`、`CP6.WebApi/Program.cs:147–154`。 |
| 首管与还原反向探针 | 首管记录仍可承接种子引用，口令字段为空。模拟口令登录返回 400 和 `E-SEC-001`，没有签发会话。错误 SHA-256、错误 manifest 大版本和非空目标均被拒绝。见 `normalized-acceptance/api.json`、`restore-negatives.json`。 |
| 实际前滚 | 卡片示例 `34027970` 与基线之间没有迁移文件差异，选其前一主线提交 `11cde9abbac8dd3372ce3a6ce842d935d7937ee8` 实测。旧归档还原后以当前 `DatabaseInit` 前滚，Core 迁移记录从 342 到 343，新增 `20261210134000_PurchaseInspectionOwnerV1`。四条迁移链与新库一致，升级库词条 5,408、菜单及权限完整，首管口令仍为空。见 `normalized-acceptance/upgrade.json`、`upgraded-reference-data.json`。 |
| 归档扫描 | 当前两份及历史一份归档和 manifest 的扫描均为 PASS。当前第一份扫描覆盖 1,311 个 COPY 表、7,293 行，manifest 同样合计 7,293 行，数据保护密钥表为 0 行。输入来自提交快照和私有空库种子。见 `final-current-1.scan.json`、`final-current-2.scan.json`、`final-old.scan.json`。 |
| PostgreSQL 词条幂等 | 专用空库安装 schema 与现有写入栅栏要求的系统单例。用户表与词条表起始均为 0 行。两次导入后均为 4,427 行，导出 SHA-256 相同。模拟全局词条与租户覆盖共存，更新保留原 ID，重复键导致实际更新冲突时整批回滚。见 `normalized-acceptance/lang/idempotence.json`。 |
| Compose | `docker compose config --quiet` 退出 0。见 `compose-config.exit`。 |

独立新库与历史库前滚后的归一化 schema 保留 16 处文本差异，未发现对象增减。直接还原当前归档后得到同一组差异与同一 schema 摘要 `fb3948511b7dcbcdaf74d78d19ce20312396d9cc171761364b709061ff0a1e20`。15 处差异只涉及括号，`cp6_lang_v1.tenant_entries` 的 CHECK 将数组整体类型转换重新输出为元素类型转换。完整对照见 `normalized-acceptance/fresh-restore.diff`、`upgrade.diff` 与 `schema-diff-objects.json`。

- 财务和收货定义含 `cp6_bp_finance_ref_v1.links`、`cp6_bp_finance_ref_v1.versions`、`cp6_fin_credit_v1.policies`、`cp6_fin_mfg_v1.center_calendar`、`cp6_fin_mfg_v1.finance_command_bindings`、`cp6_inbound_receipt_v1.requests`。
- 通用和流程定义含 `cp6_iteration_review_v1.native_identities`、`cp6_lang_v1.tenant_entries`、`cp6_lead_maintenance_v1.evidence`、`cp6_mes_execution_v1.intents`、`cp6_oa_conn_v1.result_quarantine`、`cp6_oa_notification_v1.owner_sources`。
- Space 定义含 `public.Space_PlanningComparison`、`public.Space_PlanningComparisonEntry`、`public.Space_PlanningComparisonRisk`、`public.Space_PlanningDecisionRecord`。

## 交接

Linux 还原、Docker 实例还原、CI 发布留待后续。Docker Desktop 守护进程当前不可用，本轮执行了 Compose 文件解析校验。发布沿用 [ADR-DEVOPS-001](../../adr/ADR-DEVOPS-001-RELEASE-AUTHORITY-AND-REGISTRY.md)。

候选提交留在 DEV-1 的本地任务分支，席位留给总控独立复核。外部回执记录候选 SHA、工作区和清理状态。
