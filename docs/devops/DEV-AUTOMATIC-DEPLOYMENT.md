# DEV PostgreSQL 空库切换操作单

本页只用于单独获准的切换。仓库脚本和本地演练不代表已经部署。目标是 Compose 项目 `cp6-dev` 内的 `postgres:18.7`、数据库 `cp6_dev_pg`、命名卷 `cp6-dev_pg-data`。只用空库和现有一次性种子，不搬旧数据。旧 `CP6_DEV`、旧备份目录、宿主 SQL Server、私人根项目、演示站和公网 Tunnel 均不在操作范围。禁止 `down -v`、清卷和覆盖恢复。

## 切换当天按顺序执行

1. **用户本人确认窗口和权限。** 核对本次部署批准、Azure `cp6-dev` 的 Exclusive lock、专用非管理员代理、无旧任务排队和可用的同 SHA 成功 main 制品。核实 `cp6-dev-secrets` 中原迁移、运行、备份、RabbitMQ、JWT 五项锁定值可用。三个数据库值须不同，不要展开或抄到命令行。手动核准 Azure 流水线运行，自动开关和触发器保持原状。若存在未批准的排队任务，先不要启用代理。

   从本次批准记录取发布窗口和完整的 40 位提交号（Git SHA）。在 Azure DevOps 项目中打开 **Pipelines → Environments → cp6-dev → Approvals and checks**，应有独占锁。到 **Project settings → Agent pools → CP6-Deploy** 对照登记的代理和任务队列，再到部署机 `services.msc` 查看对应代理服务的“登录身份”，应为登记的专用账户。由变量组管理员在 **Pipelines → Library** 核实上述五项的配置状态，只确认结果。缺少批准记录或任一项无法核实就停。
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

   先执行 `Assert-DeployEngine`，用 `docker --host $endpoint compose version` 查看版本，对照 Docker 的 [env_file 格式](https://docs.docker.com/reference/compose-file/services/#env_file)和[合并规则](https://docs.docker.com/reference/compose-file/merge/#reset-value)确认支持 raw env 和 `!reset`。用 `docker --host $endpoint image inspect postgres:18.7 --format '{{.Id}}'` 核对预置镜像，应返回 `sha256:` 加 64 位十六进制数，缺少时另获准后在同一端点准备并重核。查 `docker --host $endpoint volume ls --filter name=cp6-dev_pg-data` 中的精确卷名，再用 `docker --host $endpoint ps -a --no-trunc --filter label=com.docker.compose.project=cp6-dev --filter label=com.docker.compose.service=postgres --format '{{.ID}}'` 查数据库容器，包含已停止的。首次要求两者都没有。已有库时两者应各有一个，用 `docker --host $endpoint volume inspect --format '{{.Driver}} {{index .Labels "com.docker.compose.project"}} {{index .Labels "com.docker.compose.volume"}}' cp6-dev_pg-data` 核对 `local cp6-dev pg-data`，用 `docker --host $endpoint ps -a --no-trunc --filter volume=cp6-dev_pg-data` 核对唯一使用者就是刚查到的容器。每条命令的 `$LASTEXITCODE` 都应为 `0`，最后再执行 `Assert-DeployEngine`。任一不符即停。

   上轮中断、验收失败或副本缺失时，先按[失败以后怎么办](#失败以后怎么办)运行只读命令。只有输出允许选择选项、现场复核一致且用户批准新一轮后，才按下表操作。

   | 要做的事 | Agent Readiness | DEV CD 手动运行 |
   | --- | --- | --- |
   | 首次，容器、卷和两份历史目录都没有 | 勾选 `firstDevDatabase` | 只勾选 `firstDevDatabase` |
   | 续做首次，已有原容器、原卷及首次记录，从未验收成功 | 不勾首次，按已有库检查 | 只勾选 `resumeFirstDevDatabase` |
   | 重发，已有成功清单 | 不勾首次 | 两项均不勾 |

   自动触发只走重发。两项互斥。换选项须新开手动运行。续做不会建卷、清卷或重设角色，仍从第 1 步核对授权，使用新轮次重新备份、恢复核验。
6. **核对容量和访问控制。** 管理员在 Docker Desktop 的磁盘映像位置设置中确认实际数据目录和虚拟磁盘可用容量。下面的 `$data` 填该设置显示的现存本地目录绝对路径，勿填磁盘文件名。核实该目录、`C:\CP6Backups\cp6-dev-pg` 及其已有祖先均无重定向。由数据库管理员根据最近一次同库容量记录和转储大小估算两项预算，首次空库按本次初始化规模估算。转储预留增长和安全余量，临时恢复还要算上索引和日志。用下面的输出逐盘核对，备份盘能放下转储，数据盘能放下临时恢复副本，同盘时两项相加。虚拟磁盘内部也必须放得下恢复副本，可用内存至少 2048 MiB。无法确认或不足则停止。

```powershell
$data = Read-Host '已核实的 Docker 磁盘映像所在目录绝对路径'
Get-PSDrive -Name (@('C', [IO.Path]::GetPathRoot($data).Substring(0,1)) | Sort-Object -Unique) |
    Select-Object Name, @{Name='可用MiB'; Expression={[math]::Floor($_.Free / 1MB)}}
Get-CimInstance Win32_OperatingSystem | Select-Object @{Name='可用内存MiB'; Expression={[math]::Floor($_.FreePhysicalMemory / 1024)}}
```

   在 **DEV CD → Variables** 填三项非秘密变量。`CP6_DEV_DOCKER_DATA_PATH` 照填 `$data`，`CP6_DEV_DUMP_MIB` 填转储预算，`CP6_DEV_RESTORE_MIB` 填恢复预算。两项预算都向上取整为 MiB，只填 1 至 9 位正整数，不带单位。确认目标和容量后，管理员仅在独立目录不存在时执行 `New-Item -ItemType Directory C:\CP6Backups\cp6-dev-pg`，限部署身份和授权管理员读写，用 `icacls C:\CP6Backups\cp6-dev-pg` 核对 ACL。转储未加密，由授权管理员按敏感数据留存，不能上传或自动删除。

7. **执行获准的检查和发布。** 用户在 `services.msc` 启用第 1 步核实的代理，在代理池确认 Online。按第 5 步运行 Agent Readiness，须成功，日志里的 `Deploy agent identity` 和“部署引擎”应分别与第 1、3 步一致。在 **Pipelines → GTX537.CP6 → Runs** 找到 `main` 上成功且提交号与第 1 步完全相同的构建。打开摘要确认有 `cp6-dev-runtime`，从这个构建摘要网址的 `buildId=` 后记下数字，供选择上游制品时核对。仅在单独获准的 **CP6 DEV CD → Run pipeline** 中选择 `main`，在 **Resources → cp6ci** 选刚核实的构建，按第 5 步勾选。锁内先核实目标、内存、两盘预算和证据路径，再启动数据库。

   打开本次 DEV 发布的运行摘要，在已发布的制品中找 `cp6-dev-evidence-attempt-<N>`。`<N>` 是下文[怎么填参数](#怎么填参数)第 2 步查到的部署轮次。`backup-readiness.json` 的 `status` 应为 `passed`，`samples` 最后一项的 `consecutiveSuccesses` 应为 `3`。`database-backup.json` 的 `restoreVerified` 和 `temporaryDatabaseRemoved` 都应为 `true`。从该文件的 `backupPath` 取本轮 `.dump` 的完整路径，确认位于 `C:\CP6Backups\cp6-dev-pg` 后执行 `$dumpPath = Read-Host '本轮转储完整路径'` 并粘贴路径。`Get-FileHash -Algorithm SHA256 -LiteralPath $dumpPath` 的 `Hash` 应与同名 `.dump.sha256` 旁文件的首段和 `sha256` 字段一致，忽略字母大小写。发布失败或缺件时按下文处理，不拿上轮证据代替。
8. **验收并复核保护项。** 执行 `Assert-DeployEngine`，核对 `docker --host $endpoint ps --filter label=com.docker.compose.project=cp6-dev`，命令失败即停。用 `Invoke-RestMethod` 请求 `http://127.0.0.1:19991/health/live` 和同一地址的 `/health/ready`，两项 `status` 均应为 `Healthy`。同一地址的 `/health/release` 与 `http://127.0.0.1:18080/release.json` 的 `version`、`gitSha` 应分别等于本轮 `deployment.json` 的 `releaseVersion`、`gitSha`，完整提交号还须匹配第 1 步。逐项检查 `images.api` 和 `images.web`，各自的 `builtId` 与 `runningId` 应一致。确认管理员可登录，保持公网验证关闭。无论成功或失败，在原 PowerShell 会话执行下列复查，保存两份清单和引擎身份。原本缺失仍须缺失，原本停止仍须停止，编号、启动时间、重启次数和服务集合必须零变化。差异或无法取证均不通过，交用户决定。

```powershell
$after = @(Get-ProtectedState @(Get-ContainerInventory))
$after
$changes = Compare-Object -ReferenceObject $before -DifferenceObject $after -CaseSensitive
Assert-DeployEngine
[pscustomobject]@{ utc=[DateTime]::UtcNow; endpoint=$endpoint; engineId=$engineId }
if ($changes) { $changes; throw '保护项变化，暂停并交用户决定。' }
```

## 失败以后怎么办

保留原卷、转储、旁文件、本轮日志和证据。确认发布已结束，无人继续写入。即使没有生成证据目录，也可以先从 Azure 查下面三项。查的是出问题的那次发布，不填准备重跑的轮次。

### 怎么填参数

1. **运行编号（`-Run`）。** 在 Azure DevOps 项目中点 **Pipelines → CP6 DEV CD → Runs**，按失败时间和提交号找到那次 DEV 发布，打开运行摘要。确认页头是 `CP6 DEV CD`，从浏览器地址栏 `_build/results?buildId=` 后只抄连续数字，遇到 `&` 就停。这是本次发布的 `Build.BuildId`。不要抄 `dev-日期.序号`、上游 `GTX537.CP6` 构建编号或日志里的 `Selected CI Run`。有本轮 `deployment.json` 时应与 `cd.runId` 一致，`ci.runId` 属于上游。
2. **部署轮次（`-Attempt`）。** 在同一运行点 **Stages → Deploy CP6 DEV**（`DeployDev`），从阶段的尝试记录中选中失败时间对应的那次，抄 `Attempt` 后的数字。这是 `System.StageAttempt`，首次为 `1`，同一阶段每重试一次加一。不要用作业、任务或上游构建的重试次数，也不要从运行显示名推算。

   页面没标轮次时，在已登录的浏览器另开标签，保留摘要网址中 `/_build/` 前的完整项目地址，后面接 `/_apis/build/builds/运行编号/timeline?api-version=7.1`，把“运行编号”换成第 1 步的数字。在[运行时间线](https://learn.microsoft.com/en-us/rest/api/azure/devops/build/timeline/get?view=azure-devops-rest-7.1)的 `records` 里找 `type` 为 `Stage`、`name` 为 `Deploy CP6 DEV` 的同一项，核对开始、结束时间和结果，取该项的 `attempt`。若后来又重试过，查该项的 `previousAttempts`，将每条的 `timelineId` 接在 `/timeline` 后、`?` 前，中间加 `/`。在相应时间线按 `recordId` 找到 `id` 相同的阶段，核对失败时间后取该轮的 `attempt`。编号和轮次都应是无前导零的正整数。任一项找不到、对不上或阶段未运行，就停下交用户核实，不猜数字。
3. **停机阶段（`-Stage`）。** 在刚选的那次尝试下点 **Backup, deploy, and verify cp6-dev**。先看 `Revalidate automatic freshness inside DEV lock`，再看“在 DEV 锁内检查 PostgreSQL、备份恢复、停旧应用并前滚”。后者按顺序执行备份恢复、启动基础服务、停机前复核、`stop web api`、停机后复核、写迁移开始记录、运行 `db-init`。按本轮完整日志选一个值。

   - `未停`。前一个任务失败且后一个明确跳过，或后一个明确在停机前退出，例如报内存不足、备份恢复失败。仅仅没看到停止日志不算。
   - `未停且无目标`。已证实未停，且首次切换失败后按切换步骤第 5 步复查，数据库容器和卷都没有，在部署机 `C:\CP6Backups\cp6-dev-pg` 下也确认没有 `deployment-records` 和 `role-manifests`。若只建成一部分或无法读取目录就停，不能选首次。
   - `已停未迁移`。日志确认 Web、API 都已停止，且明确在停机后复核时退出，或明确未能新建迁移开始记录。对照下方原件附注，确认 `deployment-records` 中没有匹配本轮 `Run` 和 `Attempt` 的 `Migrating` 记录，且本轮未执行 `db-init`。只看到正在停止、只停了一个、写入结果不清楚都不算。
   - `不明`。拿不准就填这个。不能区分停机前后时，命令会叫你停。**本轮**已有迁移开始、待验收或成功记录时也填 `不明`，由命令核实原件后判断。若只有**上轮**成功，本轮尚未开始迁移，仍按本轮停机日志填。后续 `Verify release identity and write evidence` 或 `Publish DEV deployment evidence` 失败，不能据此认定本轮还没迁移。

### 运行只读命令

授权的本机管理员可另开管理员 PowerShell 7.4 以上会话。在部署机上打开本次发布使用的仓库根目录，以能看到 `azure-pipelines-dev.yml` 和 `scripts\Cp6.DevPostgres.psm1` 为准。按上面三步依次填入。命令只读本机 `C:\CP6Backups\cp6-dev-pg` 下的 `deployment-records` 和 `role-manifests`，不连接数据库、不调用 Docker、不写文件。无需查副本或手算编号。

```powershell
Import-Module .\scripts\Cp6.DevPostgres.psm1 -Force -ErrorAction Stop
Get-Cp6DevRecovery -Run (Read-Host 'DEV 发布运行编号') -Attempt (Read-Host 'DeployDev 阶段轮次') -Stage (Read-Host '未停、已停未迁移、未停且无目标或不明')
```

有原件时，先把输出的“部署账户”与第 1 步登记的代理服务登录身份和 Agent Readiness 日志中的 `Deploy agent identity` 对照。三者须指向同一账户。命令按目录所有者识别部署账户，两个目录都存在时所有者须相同。目录须关闭继承，允许项仅限所有者、SYSTEM 和本机管理员组。只有首次尚无目标和历史目录时才没有账户可显示。查不到、对不上或发现额外授权就停，不为查看而改权限。

先看命令给出的行号、运行、轮次、记录编号和选项，再核实下表的现场条件。命令失败、输出“停下来，交用户决定”、本机原件残缺、怀疑两处同时回退，或目标、权限、保护项有变化，均不选任何选项。保全两目录及访问控制、独立证据与停机日志，记录异常位置和已知影响，交用户决定。不要清卷、删记录、补签或启动旧版应用。

重跑均须排除原因并取得用户对新一轮的批准，从第 1 步重新核对并备份。首次只勾 `firstDevDatabase`，续做首次只勾 `resumeFirstDevDatabase`，重发两项均不勾。前轮已停的服务保持停机。

| 只读命令输出 | 还要确认什么 | 获准后选哪项 | 何时交用户决定 |
| --- | --- | --- | --- |
| 第 1 行 还没停旧应用 | 未发停止命令，查预检、建库、就绪、备份恢复、清理和基础设施日志 | 目标和历史全无选首次。已有原件时按输出选续做首次或重发 | 只建成一部分、角色或空库记录不全、临时库清理不明、备份或授权不可信 |
| 第 2 行 停了还没迁移 | 查清 Web/API 停止结果和迁移前复核结果，包括新建开始记录被拒的情况 | 按输出选续做首次或重发 | 停止结果不明、缺原件或迁移前复核不通过 |
| 第 3 行 迁移了没有待验收清单 | 即使只写成开始记录、尚未执行 db-init，也按此行 | 保持停机，不选任何选项 | 一律保全并交用户另案决定，包括迁移、授权、建目录、写清单或回读中断 |
| 第 4 行 有待验收清单 | 核对目标、权限、迁移历史和制品。新版可能尚未启动，也可能已写入数据或验收失败 | 从未成功选续做首次，有过成功选重发。`role-pending.json` 副本没写成也适用 | 成功登记有残件、运行版本或部分启动状态无法确认 |
| 第 5 行 已登记成功 | 核实实际运行版本。即使 `role-success.json` 写失败、Azure 复验或上传失败，宿主登记仍有效 | 确需再部署只选重发。副本缺失由下一轮补写 | 现场与记录不符、怀疑两处历史一起回退或原件无法核实 |

**只有迁移开始记录。** 授权管理员保全上述原件及源码 SHA 和镜像摘要。数据库管理员另获准后，用同一制品在隔离副本从可信备份前滚，核对四套迁移历史、对象和三角色权限。首次从空库迁移还要核对初始化内容。独立复核人确认差异与数据影响，由用户决定另案前滚及记录恢复方案。恢复到完整可验证的待验收或成功状态后才可重新进入，无可信依据就继续停机。

**新版部分启动。** 引擎身份不符或无法确认时停止一切操作。仅在另获批准后，在原会话按项目和服务标签逐个核实运行中的 Web、API，跳过未启动的服务。先用 `Assert-DeployEngine` 和 `docker --host $endpoint ps --no-trunc --filter label=com.docker.compose.project=cp6-dev --filter "label=com.docker.compose.service=$service" --format '{{.ID}}'` 核实（查 Web 前设 `$service = 'web'`，查 API 前设 `$service = 'api'`）。命令失败、重复或归属不明即停。只有刚才的查询返回唯一一行 64 位完整编号且与本轮该服务一致时，才执行 `$verifiedId = Read-Host '粘贴该服务的完整容器编号'` 并粘贴这一行，再次执行 `Assert-DeployEngine` 后用 `docker --host $endpoint stop $verifiedId` 停止该服务，检查退出码并复核引擎和保护项。修复后前滚。任何人工恢复、数据处置、重新部署都须另行授权。

## 自动和手动模式

在 **CP6 DEV CD → Variables** 查看两个开关，用本次批准记录核对现值。下表是初始值，不能据此改写现场值。切换时自动开关保持原状，公网验证须为 `false`。

| 变量 | 初始值 | 作用 |
| --- | --- | --- |
| `CP6_DEV_AUTO_DEPLOY_ENABLED` | `false` | `false` 时 completion trigger 只完成分类并安全跳过；手动发布仍可运行 |
| `CP6_DEV_PUBLIC_VERIFICATION_ENABLED` | `false` | 独立 Tunnel 切换前只验证本机；切换后设为 `true`，同时验证公网 API/Web 身份 |

自动模式只接受当前 `origin/main` 的成功 CI Run；同仓库 completion trigger 会从触发 CI 的提交启动。Pipeline 在分类阶段和取得 DEV 环境锁之后各检查一次 `origin/main`；如果排队或构建期间已有更新的 `main`，旧自动任务会标记为 superseded 并安全跳过，不因旧 checkout 假红，也不覆盖新版本。

手动模式在 **Run pipeline → Resources** 中选择一个已成功的 `GTX537.CP6/main` Run。Pipeline 会通过 Azure REST 回读其 `completed/succeeded`、分支和完整 Git SHA。选择旧 Run 属回退操作，必须先把 `CP6_DEV_AUTO_DEPLOY_ENABLED` 设为 `false`，避免回退完成后又被新自动任务立即覆盖。

以下三项由流水线自动生成。其中 `<完整 Git SHA>` 取第 7 步所选上游构建的完整提交号，与发布批准记录核对。

- Release version：`0.0.0-dev.<完整 Git SHA>`；
- API：`cp6-api:dev-<完整 Git SHA>`；
- Web：`cp6-web:dev-<完整 Git SHA>`；
- 禁止 `latest`。

GitHub `client-contract` 在 hosted Runner 完成 API/Web/客户端/Android/R2 source 门禁后生成与完整 Git SHA 绑定、含逐文件长度和 SHA-256 的 Runtime Artifact。Azure 基础流水线只接受同仓库、同 SHA、指定成功工作流的未过期产物，验证 GitHub 归档摘要和内部 manifest 后转存为 `cp6-dev-runtime` Pipeline Artifact。DEV Pipeline 只下载所选成功 `main` Azure Run 的这一份 Artifact，再次核对身份、完整文件集合和哈希，由两个仅含运行时的 Dockerfile 封装镜像，不重复运行 .NET/Node 编译。所选提交仍在隔离 Git worktree 中物化，流水线编排脚本始终来自当前 `main`。完整 SHA Tag 用于人类检索，封装任务同时通过 Docker `--iidfile` 捕获不可变 `sha256` image ID；部署和证据都使用这个 ID，避免另一条任务重写同名本机 Tag 后部署错镜像。当前阶段镜像只保存在这一台 Docker Desktop；跨机器或长期精确回退必须改为消费现有 GHCR 的不可变 digest，不能增加第二个 Registry 真相源。

## 锁内门禁与证据

**恢复的时间边界。** 转储只覆盖 pg_dump 取快照时已经提交且可见的数据。快照之后、停应用之前提交的写入可能同时不在源摘要与恢复副本中。即使核对通过，从这份转储恢复也会丢失这段写入。核对不符会阻止迁移。恢复前须单独确认影响和补偿方案。

**中断处置。** 创建临时库回包丢失、进程硬中断或清理失败时，先停下交用户决定。由授权数据库管理员按本轮转储名末尾的随机编号、创建记录和实例归属核对 `cp6_verify_<编号>`，检查连接并另获批准后仅清理该库。保留清理结果和复查记录，归属或清理结果不明时禁止继续。宿主管理员核对受限临时配置目录和不完整的转储，隔离保留，禁止按前缀批量清理。

Azure `lockBehavior: sequential` 取得环境锁后再次检查 main。宿主互斥量覆盖数据库准备、就绪、转储、恢复、基础设施、停应用、迁移、运行授权和健康检查。就绪要求可用内存至少 2048 MiB，间隔 10 秒，最多 600 秒，连续 3 次新建 psql 连接。登录与查询各限 5 秒。失败或低内存重新计数。

容器内管理员使用 peer，仅首次空库建立三种登录。重发前核对角色完整性、成员关系、有效写权、对象所有权和建对象能力，任何漂移或登录不符立即交授权管理员核查，不自动修复。独立集群内，只有专用备份登录拥有 `pg_read_all_data` 和 `BYPASSRLS`，保证含行级安全策略的表不漏行。不得将该身份用于 API。运行和迁移登录都没有这项豁免。

**三角色权限清单。** `scripts/Cp6.DevPostgres.psm1` 的 `Get-Cp6DevRoleManifest` 在同一只读快照内，按角色、模式、表、列、序列、函数签名逐项列出有效权限和转授权限。包含系统目录，排除内部 TOAST 和临时模式。按 `C` 顺序输出 UTF-8 JSON 行，换行固定为 LF。只存对象标识和权限，不存数据或函数正文。清单按连续十位序号和内容 SHA-256 命名，排他新建到 `C:\CP6Backups\cp6-dev-pg\role-manifests`。仅部署身份、SYSTEM 和本机管理员可访问，不上传、不覆盖、不自动清理。保留整套清单及父目录的访问控制。现场用 `icacls C:\CP6Backups\cp6-dev-pg\role-manifests` 核对。

默认权限先按角色、范围（全局为 `null`，否则为模式名）、对象类型和是否为空登记 `default-record`，再逐项列出授权。没有默认权限记录与明确撤空的含义不同。两者发生变化会在停旧应用前阻断。旧格式清单不能替换新基线，禁止手动更新摘要或跳过漂移检查。

**续做首次。** 建好角色后，脚本在备份前登记空库和原容器编号。仅有空库记录时必须仍为空。首次从空库迁移，在新应用启动前核对初始化内容。待验收清单写成后，API 可能已经写入数据。登记成功、续做和重发均核对目标、三角色权限、四套迁移历史及制品标识，不再将表内数据与初始种子比较。历史必须与同份清单的摘要相符，且逐条匹配本次核准源码 SHA 下的有序迁移前缀，前滚后必须完整。已有成功清单就不能再选续做。

**重发。** 在登录核查后、停 Web/API 前和迁移前，核对上次成功清单，或者紧接该成功记录的最新一份待验收清单。权限和迁移历史必须同时匹配同一份，不能混用，选定后本轮固定。日常业务数据可以变化。迁移开始前另存开始记录。迁移和授权完成后，立即在 `role-manifests` 排他新建 `*.pending.json`，记录运行、轮次、源码、两份镜像、权限与历史摘要、上一成功序号和摘要。只有宿主锁内 API/Web 镜像、健康、版本都通过并复核现场无漂移，才登记成功清单。Azure 复验和发布证据另计。任一记录损坏都不得跳过。

**附注，供复核原件时使用。** 先运行 `Get-Cp6DevRecovery`。同级受限目录 `deployment-records` 按十位编号连续保存记录，`Previous` 串联上一份文件的 SHA-256。按 `Run`、`Attempt`、`Kind` 定位。`Pending` 的 `Number` 对应文件名前十位，摘要取文件名后段，记录和同名 `*.pending.json` 的实算 SHA-256 都须与之相同。`Success` 原件中的 `SuccessNumber`、`SuccessDigest` 指写入前的上一次成功。本次序号为 `SuccessNumber` 加一，摘要取 `RoleDigest`，与对应 `*.jsonl` 文件名和实算 SHA-256 核对。独立副本和补写摘要中的 `Digest` 及累加后的成功序号由回读产生。两目录可识别单边丢尾，无法排除同时回退。若有疑点，与另存的轮次证据核对并交用户决定，不用副本回填。

**独立副本。** 本机记录写完并回读后才尝试写 `role-pending.json` 或 `role-success.json`。未到相应步骤就没有该文件。副本写入失败时记录警告，按完整的本机记录判断。下一轮核对通过后在新目录用 `role-history.json` 补写历次待验收和成功摘要，外层标明补写轮次，内层保留原运行、轮次、制品和摘要。原目录不改。Azure 复验从本机核实本轮成功登记，上传失败时管理员保全本轮已有原件，不能以旧轮次或补写副本代替本轮复验。备份就绪、转储与恢复核验仍是必经步骤。

备份身份经 TCP 使用 `pg_dump --format=custom`。转储保留在独立目录，不上传 Azure，不自动清理。脚本只创建随机临时库，撤销公共访问，使用迁移身份执行 `pg_restore --exit-on-error --transaction-size=200`。分批避免耗尽共享锁，全部成功后才核对表数据、迁移历史与文件 SHA-256。无论成败，只删除本次创建的临时库。临时库不重新导入角色和 ACL。源库并发改变导致核对不符时按失败处理。没有成功证据的转储不得用于恢复。原 sqlcmd 查找和 .bak 导入已移除，旧导出脚本也不再适用。

通过后启动 Redis、RabbitMQ、Kafka，停止 Web/API，使用同一固定 API 镜像运行 `db-init`。运行身份无建表权限。API 跳过初始化并启用托管服务，健康和版本通过后再启动 Web。流水线保留逐次证据，公网入口由独立流程管理。DEV 只用于本机学习和测试，生产候选与部署仍按 GitHub R2/GHCR。

**核对延迟启动的任务。** 授权管理员在 API 启动约 35 秒后复查 OEE 和审计清理日志，确认两项任务已执行，只记录错误类别与对象名。OEE 使用 `cp6_storage_core.rowversion_v1` 序列，只能向 `cp6_oee_legacy_v1.calculations` 追加实际写入的 15 列，`saved_at` 由数据库生成。审计待办扫描只读 `cp6_audit_v1` 中策略、计划、回执的必要列。任务报错或无法确认结果时暂停验收，保留原件交用户决定，即使已登记成功也不得补授或换用迁移、备份身份。空库启动验证不覆盖启用保留策略后的实际处置。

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
