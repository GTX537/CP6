# DEV PostgreSQL 空库切换操作单

本页只用于单独获准的切换。仓库脚本和本地演练不代表已经部署。目标是 Compose 项目 `cp6-dev` 内的 `postgres:18.7`、数据库 `cp6_dev_pg`、命名卷 `cp6-dev_pg-data`。只用空库和现有一次性种子，不搬旧数据。旧 `CP6_DEV`、旧备份目录、宿主 SQL Server、私人根项目、演示站和公网 Tunnel 均不在操作范围。禁止 `down -v`、清卷和覆盖恢复。

## 切换当天按顺序执行

1. **用户本人确认窗口和权限。** 核对本次部署批准、Azure `cp6-dev` 的 Exclusive lock、专用非管理员代理、无旧任务排队和可用的同 SHA 成功 main 制品。核实 `cp6-dev-secrets` 中原迁移、运行、备份、RabbitMQ、JWT 五项锁定值可用。三个数据库值须不同，不要展开或抄到命令行。手动核准 Azure 流水线运行，自动开关和触发器保持原状。若存在未批准的排队任务，先不要启用代理。
2. **用户本人启动 Docker Desktop 的 Linux 引擎。** 在 PowerShell 7.4 以上执行 `docker info --format '{{.OSType}}'`、`docker compose version`，确认 Linux 和支持 raw env、`!reset` 的 Compose。运行 `docker volume ls --filter name=cp6-dev_pg-data`，首次应无该卷。若已存在，先核归属，不得清理或当空库使用。运行 `docker image inspect postgres:18.7 --format '{{.Id}}'`，如尚未准备，获准后执行 `docker pull postgres:18.7` 并重核。
3. **准备独立备份目录并启用代理。** 由管理员执行 `New-Item -ItemType Directory -Force C:\CP6Backups\cp6-dev-pg`，限制为部署身份和授权管理员可读写，用 `icacls C:\CP6Backups\cp6-dev-pg` 核对 ACL 和剩余空间。用户在 `services.msc` 启用并启动已登记的部署代理，在 Azure 确认其 Online。手动运行已获准的 Agent Readiness，确认专用身份、工具、镜像和目录。首次无数据库容器时，登录和恢复在下一步实测。
4. **执行获准的 DEV CD。** 在 Azure 的 Run pipeline → Resources 选择含 PostgreSQL 迁移的成功 main 制品，核对提交 SHA。进入锁后应先见 PostgreSQL 健康和 3 次连续独立登录，再见 `backup-readiness.json`、`database-backup.json`。确认 `restoreVerified` 和 `temporaryDatabaseRemoved` 都为真。转储留在独立目录，按证据中的精确文件路径运行 `Get-FileHash -Algorithm SHA256 -LiteralPath <转储路径>`，应与旁文件和证据相同。没有有效制品时停止，不能用本机构建顶替。
5. **验收。** 执行 `docker ps --filter label=com.docker.compose.project=cp6-dev --format '{{.Names}} {{.Status}}'`。分别执行 `Invoke-RestMethod http://127.0.0.1:19991/health/live`、`Invoke-RestMethod http://127.0.0.1:19991/health/ready`，两者应为 Healthy。核对 `/health/release` 与 `http://127.0.0.1:18080/release.json` 的版本和 SHA 与制品一致，并核对 `cp6-dev-evidence-attempt-<轮次>` 中两个镜像的构建 ID 和运行 ID。确认管理员可登录并按本机流程处理首次账户，保持公网验证关闭，除非另有切换授权。

**失败处置。** 备份、校验、恢复或清理失败时尚未停旧应用，禁止继续迁移。保留证据和卷，核对空间、登录、权限和写入活动后再获准重试。迁移开始后保持维护窗口，禁止自动套回旧 API。身份不符或新应用部分启动时，经批准按项目及服务标签核实唯一容器，再用 `docker stop <已核实的 Web 容器 ID> <已核实的 API 容器 ID>` 停止对外服务。修复后前滚。临时库清理失败交管理员核查本轮实例，任何人工恢复、数据处置、重新部署都须另行授权。

## 自动和手动模式

Azure Pipeline 变量控制行为：

| 变量 | 初始值 | 作用 |
| --- | --- | --- |
| `CP6_DEV_AUTO_DEPLOY_ENABLED` | `false` | `false` 时 completion trigger 只完成分类并安全跳过；手动发布仍可运行 |
| `CP6_DEV_PUBLIC_VERIFICATION_ENABLED` | `false` | 独立 Tunnel 切换前只验证本机；切换后设为 `true`，同时验证公网 API/Web 身份 |

自动模式只接受当前 `origin/main` 的成功 CI Run；同仓库 completion trigger 会从触发 CI 的提交启动。Pipeline 在分类阶段和取得 DEV 环境锁之后各检查一次 `origin/main`；如果排队或构建期间已有更新的 `main`，旧自动任务会标记为 superseded 并安全跳过，不因旧 checkout 假红，也不覆盖新版本。

手动模式在 **Run pipeline → Resources** 中选择一个已成功的 `GTX537.CP6/main` Run。Pipeline 会通过 Azure REST 回读其 `completed/succeeded`、分支和完整 Git SHA。选择旧 Run 属回退操作，必须先把 `CP6_DEV_AUTO_DEPLOY_ENABLED` 设为 `false`，避免回退完成后又被新自动任务立即覆盖。

发布身份固定为：

- Release version：`0.0.0-dev.<完整 Git SHA>`；
- API：`cp6-api:dev-<完整 Git SHA>`；
- Web：`cp6-web:dev-<完整 Git SHA>`；
- 禁止 `latest`。

GitHub `client-contract` 在 hosted Runner 完成 API/Web/客户端/Android/R2 source 门禁后生成与完整 Git SHA 绑定、含逐文件长度和 SHA-256 的 Runtime Artifact。Azure 基础流水线只接受同仓库、同 SHA、指定成功工作流的未过期产物，验证 GitHub 归档摘要和内部 manifest 后转存为 `cp6-dev-runtime` Pipeline Artifact。DEV Pipeline 只下载所选成功 `main` Azure Run 的这一份 Artifact，再次核对身份、完整文件集合和哈希，由两个仅含运行时的 Dockerfile 封装镜像，不重复运行 .NET/Node 编译。所选提交仍在隔离 Git worktree 中物化，流水线编排脚本始终来自当前 `main`。完整 SHA Tag 用于人类检索，封装任务同时通过 Docker `--iidfile` 捕获不可变 `sha256` image ID；部署和证据都使用这个 ID，避免另一条任务重写同名本机 Tag 后部署错镜像。当前阶段镜像只保存在这一台 Docker Desktop；跨机器或长期精确回退必须改为消费现有 GHCR 的不可变 digest，不能增加第二个 Registry 真相源。

## 锁内门禁与证据

Azure `lockBehavior: sequential` 取得环境锁后再次检查 main。宿主互斥量覆盖数据库准备、就绪、转储、恢复、基础设施、停应用、迁移、运行授权和健康检查。就绪要求可用内存至少 2048 MiB，间隔 10 秒，最多 600 秒，连续 3 次新建 psql 连接。登录与查询各限 5 秒。失败或低内存重新计数。

容器内管理员使用 peer，首次只创建缺失的角色。以后不覆盖既有登录，异常权限或登录不符时停止，由授权管理员核查。独立集群内，只有专用备份登录拥有 `pg_read_all_data` 和 `BYPASSRLS`，保证含行级安全策略的表不漏行。不得将该身份用于 API。运行和迁移登录都没有这项豁免。

备份身份经 TCP 使用 `pg_dump --format=custom`。转储保留在独立目录，不上传 Azure，不自动清理。脚本只创建随机临时库，撤销公共访问，使用迁移身份执行 `pg_restore --exit-on-error --transaction-size=200`。分批避免耗尽共享锁，全部成功后才核对表数据、迁移历史与文件 SHA-256。无论成败，只删除本次创建的临时库。临时库不重新导入角色和 ACL。源库并发改变导致核对不符时按失败处理。没有成功证据的转储不得用于恢复。原 sqlcmd 查找和 .bak 导入已移除，旧导出脚本也不再适用。

通过后启动 Redis、RabbitMQ、Kafka，停止 Web/API，使用同一固定 API 镜像运行 `db-init`。运行身份无建表权限。API 跳过初始化，健康和版本通过后再启动 Web。流水线保留逐次证据，公网入口由独立流程管理。DEV 只用于本机学习和测试，生产候选与部署仍按 GitHub R2/GHCR。

## 历史记录（旧引擎，不能作为本次验收）


截至 2026-08-25 的外部运行记录：

| Run | 模式/结果 | 是否计入三次成功 | 证据结论 |
| --- | --- | --- | --- |
| `#93` / `dev-20260825.1` | completion trigger；Succeeded | 否 | `CP6_DEV_AUTO_DEPLOY_ENABLED=false` 时 Build/Deploy 均为 Skipped，证明自动门安全关闭 |
| `#94` / `dev-20260825.2` | Manual；Failed | 否 | 备份与 VERIFYONLY 成功；宿主 `KOUSQLSERVER` 已有 701/17300 内存耗尽事件并处于退化状态，db-init 元数据查询超时，API/Web 未启动 |
| `#95` / `dev-20260825.3` | Manual；Succeeded | **是，1/3** | SQL 服务恢复后完成新备份、迁移、不可变镜像核对、本机健康与 Pipeline Artifact 归档 |
| `#98` / `dev-20260825.5` | Manual；Canceled | 否 | 分类通过并选择 CI #96；API publish 内存告警后人工取消，Deploy Skipped。Docker OOM 导致根 `cp6-db`/`cp6-api` 自动重启，因此该次明确不合格 |
| `#101` / `dev-20260825.7` | Manual；Canceled | 否 | 正确选择 `main@76d0832e`；串行 Docker publish 仍把 VM 推到 95.83%，安全取消后 Deploy Skipped，无备份/迁移/DEV 镜像切换。根 `cp6-db` RestartCount 由 1→2、`cp6-api` 由 2→3，因此明确不合格 |
| `#104` / `dev-20260825.8` | completion trigger；Succeeded | 否 | 选择成功 CI #102；自动开关为 `false`，Build/Deploy 安全跳过 |
| `#106` / `dev-20260825.9` | Manual；Failed | 否 | 错误资源版本在 YAML 解析前失败；没有 Timeline、Job、备份或部署，属于无效排队 |
| `#107` / `dev-20260825.10` | Manual；Canceled | 否 | 正确选择 CI #102；宿主 publish 内存峰值导致新 SQL 连接超时，立即取消，Deploy Skipped、备份和根 API/DB 基线不变；旧 DEV API RestartCount 16→17，明确不合格 |
| `#119` / `dev-20260825.11` | completion trigger；Succeeded | 否 | 选择 main CI #118；自动开关为 `false`，Package/Deploy 安全跳过 |
| `#120` / `dev-20260825.12` | Manual；Succeeded | **是，2/3** | 复用 main #118 Artifact；独立 CHECKSUM/VERIFYONLY 备份、迁移、API/Web 身份、健康与证据 Artifact 全部成功 |
| `#121` / `dev-20260825.13` | Manual；Succeeded | **是，3/3** | 再次独立分类、验证/封装、备份、部署和证据发布；SQL/公网七容器基线保持不变 |
| `#123` / `dev-20260825.14` | completion trigger；Succeeded | 否 | 选择 main CI #122；当时自动开关仍为 `false`，Package/Deploy 安全跳过 |
| `#124` / `20260826.1` | 基础 CI Manual；Succeeded | 否 | 自动开关改为 `true` 后重跑同一 main SHA；观察期内没有出现第二个 completion DEV Run，不用手动 DEV 冒充自动验收 |
| `#125` / `dev-20260826.1` | completion trigger；Succeeded | 自动验收 | `ResourceTrigger` 绑定 CI #124，完整完成 Package、CHECKSUM/VERIFYONLY 备份、Deploy、健康/身份与证据；根 API/DB 基线未漂移 |
| `#126` / `20260826.2` | 基础 CI；Succeeded | 否 | PR #26 合入后的 main Artifact 桥成功，并自动触发 #127 |
| `#127` / `dev-20260826.2` | completion trigger；Failed | 否 | Package 成功后宿主内存使用 95.16%，SQL prelogin 超时；备份前失败关闭，无新备份/迁移/切换，暴露并促成备份前就绪门禁 |
| `#129` / `dev-20260826.3` | completion trigger；Failed | 安全门禁验收 | 绑定 main CI #128 / `318bcb2d...`；31 次采样仅 1328～1861 MiB，SQL/备份均未启动，备份/迁移/切换全部 Skipped。主机在门禁结束约 3 分 36 秒后自然恢复到 2 GiB 以上，因此等待窗口由 300 调整为 600 秒，不降低阈值 |
| `#130` / `20260826.4` | 基础 CI；Succeeded | 否 | 绑定 main `50a1db6d...`，同 SHA GitHub Runtime Artifact 下载、逐文件校验和 Azure Artifact 发布全部成功，并自动触发 #131 |
| `#131` / `dev-20260826.4` | completion trigger；Failed | 部署成功、证据重试缺口 | 首次 Deploy attempt 的 61 次采样仅 1254～1756 MiB，在 SQL/备份前失败；关闭非关键应用并重试同一 `DeployDev` 后，就绪、CHECKSUM/VERIFYONLY 备份、迁移、健康与 `50a1db6d...` 身份均成功，根 API/DB 未漂移。Run 最终仅因 attempt 1 已占用固定 `cp6-dev-evidence` 名称，attempt 2 发布同名 Artifact 被拒绝而失败；证据名现加入 `System.StageAttempt` 防重名 |
| `#132` / `20260826.5` | 基础 CI；Succeeded | 否 | PR #30 合入 `main@08813896...` 后以 `individualCI` 自动运行；下载同 SHA GitHub Runtime Artifact、验证并发布 Azure Artifact，随后自动触发 #133 |
| `#133` / `dev-20260826.5` | completion trigger；Succeeded | **最终自动验收通过** | `pipelineTriggerType=PipelineCompletion` 绑定 CI #132；readiness 三次为 2184/2383/2411 MiB 且 SQL=True，随后完成第 7 份 CHECKSUM/VERIFYONLY 备份、迁移、API/Web 健康/完整 SHA 身份与 `cp6-dev-evidence-attempt-1` 发布，根 API/DB 基线未漂移 |

Run #95 发布 `0.0.0-dev.92` / `47ca8441898af69d1e66bc1acb6c51129dbe9c18`；API/Web
分别在 `127.0.0.1:19991` / `127.0.0.1:18080` Healthy。Run #101 恢复后的根基线为
`cp6-db` RestartCount `2` / StartedAt `2026-08-25T15:06:55Z`、`cp6-api` RestartCount `3` /
StartedAt `2026-08-25T15:07:03Z`。这些是旧链当日证据。#95/#120/#121 及 #132→#133 不代表 PostgreSQL 已切换。历史 Tunnel 与快照操作已从现行步骤撤下，原始记录可查本页基线版本。

## 每次发布的留存项

保存 Azure Run ID、Environment 部署历史和 `cp6-dev-evidence-attempt-<N>`。其中 `backup-readiness.json` 记录内存、登录和连续计数，`database-backup.json` 记录文件长度、SHA-256、真实恢复核对和临时库清理，`deployment.json` 记录触发模式、CI/CD Run、镜像 ID、迁移和健康身份。`<N>` 使用只读的 `System.StageAttempt`。重试保留上轮证据，不能复用上次备份放行。
