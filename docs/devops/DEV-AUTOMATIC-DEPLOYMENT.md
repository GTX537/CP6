# DEV PostgreSQL 空库切换操作单

本页只用于单独获准的切换。仓库脚本和本地演练不代表已经部署。目标是 Compose 项目 `cp6-dev` 内的 `postgres:18.7`、数据库 `cp6_dev_pg`、命名卷 `cp6-dev_pg-data`。只用空库和现有一次性种子，不搬旧数据。旧 `CP6_DEV`、旧备份目录、宿主 SQL Server、私人根项目、演示站和公网 Tunnel 均不在操作范围。禁止 `down -v`、清卷和覆盖恢复。

## 切换当天按顺序执行

1. **用户本人确认窗口和权限。** 核对本次部署批准、Azure `cp6-dev` 的 Exclusive lock、专用非管理员代理、无旧任务排队和可用的同 SHA 成功 main 制品。核实 `cp6-dev-secrets` 中原迁移、运行、备份、RabbitMQ、JWT 五项锁定值可用。三个数据库值须不同，不要展开或抄到命令行。手动核准 Azure 流水线运行，自动开关和触发器保持原状。若存在未批准的排队任务，先不要启用代理。
2. **先离线核查自启风险。** 查上次关机前的全量清单、显式停止回执和之后的变更记录，按容器编号核对旧 DEV、私人根项目、演示站和 Tunnel 的最后状态与重启策略。对照 `deploy/lab/compose/compose.yaml`、根 `docker-compose.yml` 和 `deploy/demo/compose.yaml` 的 `restart`。采用 `unless-stopped` 的容器在引擎退出前若仍在运行，可能自行恢复并访问旧库。仅凭编排文件、引擎关闭或历史计数无法证明容器已显式停止。缺记录、记录过期、策略为 `always` 或有自启可能时，保持引擎和代理关闭，说明风险，请用户决定如何处理。不得为取证启动任何服务。
3. **获准后由用户本人启动 Docker Desktop。** 引擎本来就在运行时也先执行下列只读核查。使用同一 PowerShell 7.4 以上会话，固定到部署代理的本机 Linux 管道，不切换全局上下文。先保存时间、端点、引擎编号，再取首份清单。逐项对照离线记录（含引擎编号），发现意外启动、编号不符、缺记录或命令失败，暂停并交用户决定，不自动停止、重启或改策略。不得为取证启动服务或把另一引擎的清单作为基线。

```powershell
$ErrorActionPreference = 'Stop'
$endpoint = 'npipe:////./pipe/dockerDesktopLinuxEngine'
function Get-DeployEngine {
    if ($endpoint -cne 'npipe:////./pipe/dockerDesktopLinuxEngine') { throw '部署端点变化。' }
    $result = @(docker --host $endpoint info --format '{{.OSType}}|{{.ID}}')
    if ($LASTEXITCODE -or $result.Count -ne 1 -or $result[0] -cnotmatch '^linux\|([a-zA-Z0-9][a-zA-Z0-9:-]+)$') {
        throw '无法核实本机 Linux 引擎。'
    }
    $Matches[1]
}
function Assert-DeployEngine {
    if ((Get-DeployEngine) -cne $engineId) { throw '引擎编号不符，停止操作。' }
}
$engineId = Get-DeployEngine
[pscustomobject]@{ utc=[DateTime]::UtcNow; endpoint=$endpoint; engineId=$engineId }
function Get-ContainerInventory {
    Assert-DeployEngine
    $ids = @(docker --host $endpoint ps -a --no-trunc --format '{{.ID}}')
    if ($LASTEXITCODE) { throw '无法列出全部容器。' }
    foreach ($id in $ids) {
        docker --host $endpoint inspect --format '{{index .Config.Labels "com.docker.compose.project"}}|{{.Name}}|{{.Id}}|{{.HostConfig.RestartPolicy.Name}}|{{.State.Status}}|{{.State.StartedAt}}|{{.RestartCount}}' $id
        if ($LASTEXITCODE) { throw '无法核实容器状态。' }
    }
    Assert-DeployEngine
}
$inventory = @(Get-ContainerInventory)
$inventory
```

4. **保存本次保护基线。** 核实项目和名称，除获准变更的 `cp6-dev` 外全部保留，含无项目标签、停止状态的容器。保存下列输出和时间，另逐项记下原本不存在的服务。不要沿用历史数字。

```powershell
function Get-ProtectedState([string[]]$Rows) {
    foreach ($project in 'cp6','cp6-demo','cp6-public-tunnel') {
        if (!($Rows -clike "$project|*")) { "$project|不存在" }
    }
    $Rows | Where-Object { $_ -and $_ -cnotlike 'cp6-dev|*' } | Sort-Object
}
$before = @(Get-ProtectedState $inventory)
$before
```

5. **登记引擎并选择运行方式。** 获授权的流水线管理员在 Azure 的 **Agent Readiness → Variables** 和 **DEV CD → Variables** 各登记一个非秘密变量 `CP6_DEV_DOCKER_ENGINE_ID`，两处都填首份清单的 `$engineId` 原值。只放在部署作业的变量组里，代理检查和镜像封装阶段都取不到。逐处与批准记录核对。重装或重置 Docker 后若编号变化，暂停两条流水线，保留旧记录。管理员核实新引擎的管道、数据盘、卷、容器归属和所有保护项目，用户另批后从第 2 步重取基线、同步登记两处并重跑就绪检查。不能确认原卷、历史和保护项时继续停，不能直接改号放行。

   先执行 `Assert-DeployEngine`，用 `docker --host $endpoint compose version` 确认支持 raw env 和 `!reset`。用 `docker --host $endpoint image inspect postgres:18.7 --format '{{.Id}}'` 核对预置镜像，缺少时另获准后在同一端点准备并重核。核对 `docker --host $endpoint volume ls --filter name=cp6-dev_pg-data` 和容器清单。已有库时用 `docker --host $endpoint volume inspect --format '{{.Driver}} {{index .Labels "com.docker.compose.project"}} {{index .Labels "com.docker.compose.volume"}}' cp6-dev_pg-data` 核对 `local cp6-dev pg-data`，用 `docker --host $endpoint ps -a --no-trunc --filter volume=cp6-dev_pg-data` 核对唯一使用者。每条命令检查退出码，最后再执行 `Assert-DeployEngine`。任一不符即停。

   | 要做的事 | Agent Readiness | DEV CD 手动运行 |
   | --- | --- | --- |
   | 首次，容器、卷和两份历史目录都没有 | 勾选 `firstDevDatabase` | 只勾选 `firstDevDatabase` |
   | 续做首次，已有原容器、原卷及首次记录，从未验收成功 | 不勾首次，按已有库检查 | 只勾选 `resumeFirstDevDatabase` |
   | 重发，已有成功清单 | 不勾首次 | 两项均不勾 |

   自动触发只走重发。两项互斥。换选项须新开手动运行。续做不会建卷、清卷或重设角色，仍从第 1 步核对授权，使用新轮次重新备份、恢复核验。
6. **核对容量和访问控制。** 管理员在 Docker Desktop 的磁盘映像位置设置中确认实际数据目录和虚拟磁盘可用容量。核实两条路径及其祖先均无重定向。按下列命令查看宿主各盘余量。按源库规模给转储和临时恢复副本分别预留含增长、索引、日志和安全余量的空间，同盘时相加。虚拟磁盘内部也必须放得下恢复副本。无法确认或不足则停止。

```powershell
$data = Read-Host '已核实的 Docker 磁盘映像所在目录绝对路径'
Get-PSDrive -Name (@('C', [IO.Path]::GetPathRoot($data).Substring(0,1)) | Sort-Object -Unique) |
    Select-Object Name, @{Name='可用MiB'; Expression={[math]::Floor($_.Free / 1MB)}}
Get-CimInstance Win32_OperatingSystem | Select-Object @{Name='可用内存MiB'; Expression={[math]::Floor($_.FreePhysicalMemory / 1024)}}
```

   将该现存目录、转储和恢复各自的正整数 MiB 预算写入非秘密流水线变量 `CP6_DEV_DOCKER_DATA_PATH`、`CP6_DEV_DUMP_MIB`、`CP6_DEV_RESTORE_MIB`。按现场规模核定，不能套用开发演练阈值。确认目标和容量后，管理员仅在独立目录不存在时执行 `New-Item -ItemType Directory C:\CP6Backups\cp6-dev-pg`，限部署身份和授权管理员读写，用 `icacls C:\CP6Backups\cp6-dev-pg` 核对 ACL。转储未加密，由授权管理员按敏感数据留存，不能上传或自动删除。

7. **执行获准的检查和发布。** 用户在 `services.msc` 启用登记代理并确认 Online。按第 5 步运行 Agent Readiness，核实引擎编号、身份、工具、镜像和目录。仅在单独获准的 DEV CD 中从 Run pipeline → Resources 选择同 SHA 成功 main 制品。锁内先核实目标、内存、两盘预算和证据路径，再启动数据库。检查连续三次独立登录、`backup-readiness.json` 和 `database-backup.json`，确认 `restoreVerified` 和 `temporaryDatabaseRemoved` 都为真。将证据中核实的本轮路径赋给 `$dumpPath`，用 `Get-FileHash -Algorithm SHA256 -LiteralPath $dumpPath` 对照旁文件和证据。
8. **验收并复核保护项。** 执行 `Assert-DeployEngine`，核对 `docker --host $endpoint ps --filter label=com.docker.compose.project=cp6-dev`，命令失败即停。用 `Invoke-RestMethod` 请求 `http://127.0.0.1:19991/health/live` 和 `/health/ready`，均应为 Healthy。核对 `/health/release` 与 `http://127.0.0.1:18080/release.json` 的版本、SHA 和证据中两个镜像的构建及运行编号。确认管理员可登录，保持公网验证关闭。无论成功或失败，在原 PowerShell 会话执行下列复查，保存两份清单和引擎身份。原本缺失仍须缺失，原本停止仍须停止，编号、启动时间、重启次数和服务集合必须零变化。差异或无法取证均不通过，交用户决定。

```powershell
$after = @(Get-ProtectedState @(Get-ContainerInventory))
$after
$changes = Compare-Object -ReferenceObject $before -DifferenceObject $after -CaseSensitive
Assert-DeployEngine
[pscustomobject]@{ utc=[DateTime]::UtcNow; endpoint=$endpoint; engineId=$engineId }
if ($changes) { $changes; throw '保护项变化，暂停并交用户决定。' }
```

## 失败以后怎么办

“可重跑”指原因已排除、用户已批准新一轮，仍从第 1 步开始。“未停”指本轮还没发停止命令，上一轮已停的服务保持停机。先保留原卷、两份历史目录、转储、旁文件和本轮证据。不要启动旧版应用，不要清卷、删记录或把现场权限补登为成功。

| 失败点 | 旧应用 | 数据库里有什么 | 能否重跑、选哪项 | 何时交用户决定 |
| --- | --- | --- | --- | --- |
| 审批、制品、引擎、保护项或容量检查 | 未停 | 还没改库 | 排除原因后按原状态选 | 编号、归属、保护项或批准范围不明，先停 |
| 首次建卷或启动数据库 | 未停 | 可能仅有卷、容器或部分初始化 | 只有两者和历史目录都未生成才可选首次 | 只建成一部分或创建结果不明 |
| 建角色或登记首次空库失败 | 未停 | 角色可能不齐，首次记录可能不全 | 无法证明已完整初始化时不能重跑 | 管理员核对原件，不能自动补建 |
| 就绪、备份、校验、恢复或清理失败 | 未停 | 仍为原数据，可能另有临时库 | 排除故障后，从未成功选续做首次，已有成功选重发 | 临时库归属或清理不明、权限或内容变化 |
| 缓存、消息服务启动或停机前复核失败 | 未停 | 原数据，已有本轮备份 | 排除故障且原件相符，按有无成功清单选重发或续做首次 | 发现漂移、备份或登录不可信 |
| 停 Web/API 或迁移前复核失败 | 可能部分停止 | 本轮尚未迁移 | 确认停机状态和清单后按原模式，首次已建库选续做首次 | 停止结果不明或复核不符 |
| 迁移、授权或写待验收清单中断 | 已停 | 可能已提交部分或全部迁移 | 有迁移开始记录却没有完整待验收清单时不能直接重跑 | 必须按下文保全并另案决定 |
| 新 API/Web 启动、镜像、健康或版本检查失败 | 已停，新版可能部分启动 | 已迁移和授权，有待验收清单 | 排除故障并核对清单后，从未成功选续做首次，已有成功选重发 | 首次出现非种子数据、历史断开或权限变化 |
| 登记成功或回读失败 | 已停，新版可能在运行 | 已迁移，成功登记情况待查 | 完整成功记录经核实后选重发，只有完整待验收记录则按上一行 | 存在残件、末序号或摘要不一致 |
| 宿主成功后 Azure 复验或证据发布失败 | 已停，新版已启动 | 成功记录已留在本机 | 先核实实际运行版本和证据，确需再部署选重发 | 现场与成功记录不符、不能排除证据遗失 |

**迁移已提交但待验收清单没写成。** 保持停机。授权管理员只读保全原卷、最后一份成功清单（首次则保全空库记录）、迁移开始记录、既有待验收清单、转储和部署证据，记下运行编号、轮次、源码 SHA、镜像摘要。数据库管理员对照同一已核准制品，在另获准的隔离副本从可信备份前滚，逐项对照四套迁移历史、对象、三角色权限及首次种子。由独立复核人确认差异和数据影响，用户决定是否另案恢复。能从独立原件恢复本轮完整待验收记录时，核对其前一份成功清单、摘要和现场，再按表复入。确实未写成时，须另案批准并复核前滚修复与缺失记录的恢复方案，恢复到可验证的完整待验收或成功状态后才从第 1 步重新进入。无可信依据就继续停机。本脚本不补签、不倒退迁移。

**新版部分启动。** 引擎身份不符或无法确认时停止一切操作。仅在另获批准后，在原会话按项目和服务标签逐个核实运行中的 Web、API，跳过未启动的服务。先用 `Assert-DeployEngine` 和 `docker --host $endpoint ps --no-trunc --filter label=com.docker.compose.project=cp6-dev --filter "label=com.docker.compose.service=$service" --format '{{.ID}}'` 核实（`$service` 依次为 `web`、`api`）。命令失败、重复或归属不明即停。将已核实的唯一完整编号赋给 `$verifiedId`，再次执行 `Assert-DeployEngine` 后用 `docker --host $endpoint stop $verifiedId` 停止该服务，检查退出码并复核引擎和保护项。修复后前滚。任何人工恢复、数据处置、重新部署都须另行授权。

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

**恢复的时间边界。** 转储只覆盖 pg_dump 取快照时已经提交且可见的数据。快照之后、停应用之前提交的写入可能同时不在源摘要与恢复副本中。即使核对通过，从这份转储恢复也会丢失这段写入。核对不符会阻止迁移。恢复前须单独确认影响和补偿方案。

**中断处置。** 创建临时库回包丢失、进程硬中断或清理失败时，由授权数据库管理员按本轮转储名末尾的随机编号、创建记录和实例归属核对 `cp6_verify_<编号>`，检查连接并另获批准后仅清理该库。宿主管理员核对受限临时配置目录和不完整的转储，隔离保留，禁止按前缀批量清理。中断不代表临时库已移除。

Azure `lockBehavior: sequential` 取得环境锁后再次检查 main。宿主互斥量覆盖数据库准备、就绪、转储、恢复、基础设施、停应用、迁移、运行授权和健康检查。就绪要求可用内存至少 2048 MiB，间隔 10 秒，最多 600 秒，连续 3 次新建 psql 连接。登录与查询各限 5 秒。失败或低内存重新计数。

容器内管理员使用 peer，仅首次空库建立三种登录。重发前核对角色完整性、成员关系、有效写权、对象所有权和建对象能力，任何漂移或登录不符立即交授权管理员核查，不自动修复。独立集群内，只有专用备份登录拥有 `pg_read_all_data` 和 `BYPASSRLS`，保证含行级安全策略的表不漏行。不得将该身份用于 API。运行和迁移登录都没有这项豁免。

**三角色权限清单。** `scripts/Cp6.DevPostgres.psm1` 的 `Get-Cp6DevRoleManifest` 在同一只读快照内，按角色、模式、表、列、序列、函数签名逐项列出有效权限和转授权限。包含系统目录，排除内部 TOAST 和临时模式。按 `C` 顺序输出 UTF-8 JSON 行，换行固定为 LF。只存对象标识和权限，不存数据或函数正文。清单按连续十位序号和内容 SHA-256 命名，排他新建到 `C:\CP6Backups\cp6-dev-pg\role-manifests`。仅部署身份、SYSTEM 和本机管理员可访问，不上传、不覆盖、不自动清理。保留整套清单及父目录的访问控制。现场用 `icacls C:\CP6Backups\cp6-dev-pg\role-manifests` 核对。

**续做首次。** 第一次建好角色后，脚本在备份前登记空库和原容器编号。已有成功清单即不能再选续做。空库必须仍为空。已迁移时，四套历史按本次核准源码 SHA 逐条核对，只能是各自有序的前缀，还须与首次待验收记录的迁移摘要、有效权限以及启动 API 前的逐表种子摘要一致。即使行数相同，内容变了也要停。没有完整原件或有外来数据时请用户决定。

**重发。** 在登录核查后、停 Web/API 前和迁移前，核对上次成功清单，或者紧接该成功记录的最新一份待验收清单。权限和迁移历史必须同时匹配同一份，不能混用，选定后本轮固定。日常业务数据可以变化。迁移开始前另存开始记录。迁移和授权完成后，立即在 `role-manifests` 排他新建 `*.pending.json`，记录运行、轮次、源码、两份镜像、权限与历史摘要、上一成功序号和摘要。只有宿主锁内 API/Web 镜像、健康、版本都通过并复核现场无漂移，才登记成功清单。Azure 复验和发布证据另计。任一记录损坏都不得跳过。

**核对末份。** 同级受限目录 `deployment-records` 逐次保留空库、迁移开始、待验收和成功记录，每份都连到前一份的 SHA-256。两个目录一起保全，分别核对访问控制。对照最近一次 Azure 证据中的 `role-success.json`（成功序号 `SuccessNumber`、权限摘要 `SuccessDigest`）与本机末份 `.jsonl` 的文件名和 SHA-256。失败轮另核 `role-pending.json` 的 `Number`、`Digest` 和待验收文件。两个目录交叉检查可以识别单边丢尾。两个目录一起回退时须靠独立留存的部署证据识别。上传失败则先由管理员保全本轮原件，不能凭更早的 Azure 记录放行。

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

流水线证据只使用 `$(Pipeline.Workspace)\cp6-dev-evidence\run-$(Build.BuildId)\attempt-$(System.StageAttempt)`。每轮只创建固定名称的新文件，已有目录、意外条目或重定向均停止。仅发布本轮已核实目录，早退未产生证据时保留任务日志。另存引擎编号、保护项前后清单和比较结果。完整权限清单只留本机，部署证据只带编号、摘要及制品标识，`deployment.json` 的 `roleManifest` 对应本轮成功凭据。

保存 Azure Run ID、Environment 部署历史和 `cp6-dev-evidence-attempt-<N>`。其中 `backup-readiness.json` 记录内存、登录和连续计数，`database-backup.json` 记录文件长度、SHA-256、真实恢复核对和临时库清理，`deployment.json` 记录触发模式、CI/CD Run、镜像 ID、迁移和健康身份。`<N>` 使用只读的 `System.StageAttempt`。重试保留上轮证据，不能复用上次备份放行。
