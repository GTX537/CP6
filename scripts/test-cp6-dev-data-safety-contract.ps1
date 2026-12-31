[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
function Read-Contract([string]$Path) {
    [IO.File]::ReadAllText((Join-Path $root $Path))
}
function Assert-Order([string]$Text, [string[]]$Steps) {
    $index = -1
    foreach ($step in $Steps) {
        $index = $Text.IndexOf($step, $index + 1, [StringComparison]::Ordinal)
        if ($index -lt 0) { throw "DEV 缺少步骤或顺序不符 $step" }
    }
}
$lab = Read-Contract 'scripts/Invoke-Cp6LabEnvironment.ps1'
$pipeline = Read-Contract 'azure-pipelines-dev.yml'
$backup = Read-Contract 'scripts/Backup-Cp6DevDatabase.ps1'
$gate = Read-Contract 'scripts/Wait-Cp6DevBackupReadiness.ps1'
Assert-Order $lab @(
    '$deploymentMutex.WaitOne(0)', 'Assert-DockerDaemon', 'Get-Cp6DevTarget', 'Assert-Cp6DevResources',
    'Protect-SecretDirectory -Path $temporaryRoot', 'New-Cp6DevVolume', '--no-recreate',
    '"240", "postgres"', 'Initialize-Cp6DevRoles', 'Assert-Cp6DevRoleManifest', 'Wait-Cp6DevBackupReadiness.ps1',
    'Backup-Cp6DevDatabase.ps1', '"240", "redis", "rabbitmq", "kafka"',
    'Assert-Cp6DevRoleManifest', '@("stop", "web", "api")', 'Assert-Cp6DevRoleManifest',
    '@("--profile", "migration", "run", "--rm", "db-init")',
    'Grant-Cp6DevRuntime', 'Get-Cp6DevRoleManifest', 'Save-Cp6DevPendingManifest', '"240", "api"', 'Assert-ComposeServiceImage -Service "api"',
    '/health/ready', '/health/release', '"240", "web"', 'Assert-ComposeServiceImage -Service "web"',
    '/release.json', 'Assert-Cp6DevEngine', 'Save-Cp6DevRoleManifest', '$deploymentMutex.ReleaseMutex()'
)
Assert-Order $pipeline @('lockBehavior: sequential','Revalidate automatic freshness','-Action Deploy','database-backup.json','backup-readiness.json','condition: always()')
$pg = Read-Contract 'scripts/Cp6.DevPostgres.psm1'
$writer = Read-Contract 'CP6.Core/Services/Mes/OeeEvidenceV1.cs'
$columns = [regex]::Match($writer,'INSERT INTO cp6_oee_legacy_v1\.calculations\s*\(([^)]+)\)').Groups[1].Value -replace '\s',''
$grant = [regex]::Match($pg,'GRANT INSERT\s*\(([^)]+)\)\s+ON cp6_oee_legacy_v1\.calculations TO cp6_dev_runtime').Groups[1].Value -replace '\s',''
if (!$columns -or $columns -cne $grant -or $grant.Split(',') -contains 'saved_at' -or
    $pg -match 'GRANT INSERT\s+ON cp6_oee_legacy_v1\.calculations') { throw '计算凭据追加授权必须与实际写入列一致，排除 saved_at。' }
Assert-Order $pipeline @('resumeFirstDevDatabase','default: false','CP6_RESUME_FIRST_DEV_DATABASE:',
    '$first -and $resume', '$env:CP6_TRIGGER_MODE -ne ''manual''', '-ResumeFirstDevDatabase:$resume',
    'Get-Cp6DevRoleHistory', "Last.Kind -cne 'Success'", '$roleManifest.Run', '$roleManifest.Attempt',
    '$roleManifest.SuccessDigest', '$roleManifest.GitSha', 'roleManifest = $roleManifest')
if ($pipeline.Contains('role-success.json')) { throw 'Azure 复验不得把独立副本当作成功登记。' }
Assert-Order $lab @('Get-Cp6DevRoleHistory','Initialize-Cp6DevRoles','Assert-Cp6DevRoleManifest',
    'Copy-Cp6DevRoleHistory','Backup-Cp6DevDatabase.ps1','Start-Cp6DevMigration','"--rm", "db-init"','Save-Cp6DevPendingManifest',
    '/health/live','/release.json','Save-Cp6DevRoleManifest')
Assert-Order $pg @('function Invoke-Cp6PgTool','Assert-Cp6DevContainer','New-Cp6PgProcess $ContainerId','CopyToAsync','GetAwaiter().GetResult()', '$process.WaitForExit()', 'Assert-Cp6DevEngine', 'return $output.Result.Trim()')
Assert-Order $backup @('Assert-Cp6DevEvidence','Assert-Cp6DevResources','Assert-Cp6DevRoles','CreateDirectory','Get-Cp6DevFingerprint cp6_dev_pg','Write-Cp6DevEvidence')
Assert-Order $gate @('Assert-Cp6DevEvidence','Assert-Cp6DevContainer','$answer = & $SqlProbe')
foreach ($source in $pipeline,$gate,$backup) {
    if ($source -match 'Set-Content.+Evidence|Set-Content\s+' + [char]96 + '\s+-LiteralPath \(Join-Path \$env:CP6_EVIDENCE_DIRECTORY') {
        throw '证据禁止覆盖写入。'
    }
}
foreach ($term in 'Build.BuildId','System.StageAttempt','firstDevDatabase','-FirstDevDatabase','Write-Cp6DevEvidence','Assert-Cp6DevEvidence','CP6_DEV_DOCKER_DATA_PATH','CP6_DEV_DUMP_MIB','CP6_DEV_RESTORE_MIB') {
    if (!$pipeline.Contains($term)) { throw "流水线缺少 $term" }
}
if ($pipeline.Contains('$(Pipeline.Workspace)\cp6-dev-evidence''') -or
    !$pipeline.Contains('cp6-dev-evidence\run-$(Build.BuildId)\attempt-$(System.StageAttempt)')) { throw '本地证据未按运行和轮次隔离。' }
$guide = Read-Contract 'docs/devops/DEV-AUTOMATIC-DEPLOYMENT.md'
$recovery = [regex]::Match($guide,'(?ms)^## 失败以后怎么办\s*(.*?)(?=^## )').Groups[1].Value
if ([regex]::Matches($recovery,'(?m)^\|').Count -ne 7) { throw '恢复表应包含表头、分隔行和五种状态。' }
Assert-Order $recovery @('怎么填参数','CP6 DEV CD','buildId=','Build.BuildId','Selected CI Run',
    'Deploy CP6 DEV','System.StageAttempt','/timeline?api-version=7.1',
    'Revalidate automatic freshness inside DEV lock','在 DEV 锁内检查 PostgreSQL、备份恢复、停旧应用并前滚',
    'stop web api','已停未迁移','不明','Get-Cp6DevRecovery -Run','部署账户','Deploy agent identity')
Assert-Order $recovery @('Get-Cp6DevRecovery','还没停旧应用','停了还没迁移','迁移了没有待验收清单','有待验收清单','已登记成功')
foreach ($term in 'role-history.json','补写','本机记录','role-pending.json','role-success.json') {
    if (!$guide.Contains($term)) { throw "缺少独立副本处置说明 $term" }
}
Assert-Order $guide @('unless-stopped','启动 Docker Desktop','docker --host $endpoint info','docker --host $endpoint ps -a','RestartPolicy','StartedAt','RestartCount','Compare-Object')
foreach ($source in $guide,$pipeline,$pg,$lab,(Read-Contract 'azure-pipelines-deploy-agent-readiness.yml')) {
    if ($source -cmatch '\bdocker\s+(?!(?:--host |@dockerEndpoint ))(?:info|compose|ps|exec|version|inspect|image|volume|stop|context|@\w+BuildArguments)\b') {
        throw '发现未锁定端点的 Docker 调用。'
    }
    if (!$source.Contains('npipe:////./pipe/dockerDesktopLinuxEngine')) { throw '未锁定本机引擎管道。' }
}
Assert-Order $pg @('function New-Cp6PgProcess','Assert-Cp6DevEngine',"'--host'", "'exec'")
Assert-Order $pipeline @('Verify release identity and write evidence','Assert-Cp6DevEngine','docker --host','Assert-Cp6DevEngine','Write-Cp6DevEvidence')
foreach ($block in [regex]::Matches($guide,'(?s)```powershell\s*(.*?)```')) {
    $errors = $null
    [Management.Automation.Language.Parser]::ParseInput($block.Groups[1].Value,[ref]$null,[ref]$errors) | Out-Null
    if ($errors) { throw '操作单 PowerShell 示例无法按原文解析。' }
}
foreach ($term in 'Get-PSDrive','临时恢复','快照之后','停应用之前','会丢失','firstDevDatabase','resumeFirstDevDatabase','失败以后怎么办','待验收清单','重装','role-success.json') {
    if (!$guide.Contains($term)) { throw "切换说明缺少 $term" }
}
foreach ($old in 'Cp6.Sqlcmd.psm1','Import-Cp6DevSnapshot.ps1','test-cp6-sqlcmd-resolution.ps1') {
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot $old)) { throw "旧工具仍在使用 $old" }
}
foreach ($text in $lab,$pipeline,$backup,$gate,$pg) {
    if ($text -match '(?i)down\s+(?:--volumes|-v)|volume\s+(prune|rm)|WITH\s+REPLACE|CP6DB|cp6_cp6-db-data|sqlcmd') {
        throw '存在清卷、旧工具或私人库操作。'
    }
}
foreach ($term in 'pg_dump','--format=custom','Get-FileHash','SHA256','pg_restore','--exit-on-error','--transaction-size=200','REVOKE ALL ON DATABASE','finally','DROP DATABASE','NewGuid','cp6_dev_backup','Get-Cp6DevFingerprint') {
    if (!$backup.Contains($term)) { throw "缺少备份与恢复保护 $term" }
}
foreach ($term in 'MinimumFreeMemoryMiB','RequiredConsecutiveSuccesses','Write-ReadinessEvidence','cp6_dev_backup','passed','failed') {
    if (!$gate.Contains($term)) { throw "缺少发布前检查 $term" }
}
foreach ($term in 'PGCONNECT_TIMEOUT','statement_timeout','--no-password','--env','pg_read_all_data','NOCREATEDB','NOSUPERUSER','REVOKE CREATE','cp6_dev_migrator','cp6_dev_runtime') {
    if (!$pg.Contains($term)) { throw "缺少工具或身份保护 $term" }
}
if ($pg -match '(?i)GRANT\s+(?:ALL|CREATE|pg_write_all_data)\b' -or
    $backup -match '(?i)--clean|--create|--if-exists' -or
    $pipeline -match '(?i)Export-Cp6DevSnapshot|Import-Cp6DevSnapshot|RESTORE VERIFYONLY') {
    throw '发现权限扩大、覆盖恢复或旧快照入口。'
}
foreach ($legacy in 'CP6_DEV','cp6-dev-pg') {
    $probe = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
    $denied = $false
    try {
        & (Join-Path $PSScriptRoot 'Backup-Cp6DevDatabase.ps1') -BackupRoot (Join-Path $probe $legacy) | Out-Null
    } catch { $denied = $_.Exception.Message.Contains('旧快照入口已停用') }
    if (!$denied -or (Test-Path -LiteralPath $probe)) { throw '旧入口或缺失容器 ID 的备份不能写入目录。' }
}
# 只在子进程内生成无业务含义的字节。固定容量流模拟写满，不能等仍持有管道的进程自行退出。
$module = Import-Module "$PSScriptRoot/Cp6.DevPostgres.psm1" -PassThru
try {
    # 用实际写入格式逐步生成两处原件。只读判定不应查询引擎、数据库或独立副本。
    & $module {
        function Assert-Cp6DevEngine { if (!$writing) { throw '判定查询了引擎。' } }
        function Invoke-Cp6PgTool { throw '判定访问了数据库。' }
        $path = Join-Path ([IO.Path]::GetTempPath()) ("cp6-history-" + [guid]::NewGuid().ToString('N'))
        $null = [IO.Directory]::CreateDirectory($path)
        function Test-Recovery($Attempt,$Stage,$Expected) {
            $result = Get-Cp6DevRecovery -BackupRoot $path -Run 123 -Attempt $Attempt -Stage $Stage
            $safe = $result -replace '部署账户：[^。]+。','部署账户已隐去。'
            if ($result -cnotmatch $Expected) { throw "恢复判断不符，预期 $Expected，实际 $safe" }
            Write-Host $safe
        }
        function Test-AdminRecovery($Stage,$Row,$Fault = '') {
            # 保留真实文件和目录。只在本次读取中提供另一账户的 Windows 所有者和访问规则。
            $agent = [Security.Principal.SecurityIdentifier]::new('S-1-5-19')
            function Get-Acl([string]$LiteralPath) {
                $owner = $agent
                if ($Fault -eq '不同所有者' -and (Split-Path -Leaf $LiteralPath) -eq 'role-manifests') {
                    $owner = [Security.Principal.SecurityIdentifier]::new('S-1-5-20')
                }
                $acl = [Security.AccessControl.DirectorySecurity]::new()
                $acl.SetOwner($owner)
                $acl.SetAccessRuleProtection(($Fault -ne '开启继承'),$false)
                $ids = @($owner.Value,'S-1-5-18','S-1-5-32-544')
                if ($Fault -eq '额外授权' -and (Split-Path -Leaf $LiteralPath) -eq 'deployment-records') {
                    $ids += [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
                }
                foreach ($id in $ids) {
                    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                        [Security.Principal.SecurityIdentifier]::new($id),'FullControl','ContainerInherit, ObjectInherit','None','Allow'))
                }
                return $acl
            }
            $result = Get-Cp6DevRecovery -BackupRoot $path -Run 123 -Attempt 1 -Stage $Stage
            if ($Fault) {
                $reason = if ($Fault -eq '不同所有者') { '所有者不一致' } else { '访问控制不符' }
                if (!$result.StartsWith('停下来，交用户决定。') -or !$result.Contains($reason) -or
                    $result -match 'firstDevDatabase|两项均不勾') {
                    throw "管理员查看时未阻断$Fault。"
                }
                Write-Host "通过 管理员查看时阻断$Fault"
            } else {
                $account = $agent.Translate([Security.Principal.NTAccount]).Value
                if (!$result.StartsWith("第 $Row 行") -or !$result.Contains("部署账户：$account。")) {
                    throw "管理员未能按代理所有者核实第 $Row 行并看到部署账户。"
                }
                Write-Host "通过 管理员查看代理原件第 $Row 行并核实部署账户"
            }
        }
        $saved = @{}
        $identity = @{BUILD_BUILDID='123'; SYSTEM_STAGEATTEMPT='1'; CP6_GIT_SHA='a'*40; CP6_API_IMAGE='sha256:'+('1'*64); CP6_WEB_IMAGE='sha256:'+('2'*64)}
        $writing = $false
        try {
            foreach ($name in $identity.Keys) {
                $saved[$name] = [Environment]::GetEnvironmentVariable($name)
                [Environment]::SetEnvironmentVariable($name,$identity[$name])
            }
            Test-Recovery 1 未停 '停下来，交用户决定.*缺失'
            Test-Recovery 1 未停且无目标 '第 1 行.*首次.*firstDevDatabase'
            $history = Get-Cp6DevRoleHistory $path -First
            $manifest = @{Bytes=[Text.Encoding]::UTF8.GetBytes("[]`n"); Digest=Get-Cp6DevDigest "[]`n"}
            foreach ($kind in 'Empty','Migrating','Pending','Success') {
                $writing = $true
                $history = Write-Cp6DevRecord $history $kind ('b'*64) $manifest @{MigrationDigest='C'*64}
                $writing = $false
                switch ($kind) {
                    Empty {
                        Test-AdminRecovery 未停 1
                        Test-AdminRecovery 已停未迁移 2
                        Test-Recovery 1 未停 '第 1 行.*记录 1.*续做首次'
                        Test-Recovery 1 已停未迁移 '第 2 行.*记录 1.*续做首次'
                        Test-Recovery 1 不明 '停下来，交用户决定.*停机'
                    }
                    Migrating {
                        Test-AdminRecovery 不明 3
                        Test-Recovery 1 不明 '第 3 行.*记录 2.*停下来，交用户决定'
                    }
                    Pending {
                        Test-AdminRecovery 不明 4
                        Test-Recovery 1 不明 '第 4 行.*记录 3.*续做首次.*resumeFirstDevDatabase'
                        Test-Recovery 1 未停 '停下来，交用户决定.*不符'
                    }
                    Success {
                        Test-AdminRecovery 不明 5
                        foreach ($fault in '额外授权','不同所有者','开启继承') { Test-AdminRecovery 不明 5 $fault }
                        Test-Recovery 1 不明 '第 5 行.*记录 4.*成功清单 1.*重发'
                        Test-Recovery 2 已停未迁移 '第 2 行.*记录 4.*重发'
                        Test-Recovery 2 不明 '停下来，交用户决定.*轮次'
                    }
                }
            }
            [IO.File]::WriteAllText(($history.Directory.EnumerateFiles('*.jsonl') | Select-Object -First 1).FullName,'损坏')
            Test-Recovery 1 不明 '停下来，交用户决定.*损坏'
        } finally {
            foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name,$saved[$name]) }
        }
    }
    # 仅构造子进程参数，不启动 Docker，不传入数据库配置。
    & $module {
        function docker {
            if (($args -join ' ') -cne '--host npipe:////./pipe/dockerDesktopLinuxEngine info --format {{.OSType}}|{{.ID}}') {
                throw '引擎身份查询未使用代理管道。'
            }
            $global:LASTEXITCODE = 0
            'linux|test-engine'
        }
        $oldHost = $env:DOCKER_HOST
        $oldEngine = $env:CP6_DEV_DOCKER_ENGINE_ID
        try {
            $env:DOCKER_HOST = 'npipe:////./pipe/dockerDesktopLinuxEngine'
            $env:CP6_DEV_DOCKER_ENGINE_ID = 'test-engine'
            foreach ($tool in 'psql','pg_dump','pg_restore') {
                $info = New-Cp6PgProcess ('a'*64) $tool @{}
                if (($info.ArgumentList[0..2] -join ' ') -cne '--host npipe:////./pipe/dockerDesktopLinuxEngine exec') {
                    throw "数据库工具 $tool 未锁定代理管道。"
                }
            }
            Write-Host '通过 三种数据库子进程显式指定代理管道'
        } finally {
            $env:DOCKER_HOST = $oldHost
            $env:CP6_DEV_DOCKER_ENGINE_ID = $oldEngine
        }
    }
    & $module {
        function script:Get-Cp6DevTarget { 'a' * 64 }
        function script:New-Cp6PgProcess {
            $info = [Diagnostics.ProcessStartInfo]::new((Get-Command pwsh.exe).Source)
            $info.Environment.Clear()
            $info.Environment['SystemRoot'] = $env:SystemRoot
            foreach ($arg in '-NoProfile','-NonInteractive','-File',$script:Child) { $info.ArgumentList.Add($arg) }
            $info
        }
        function script:Open-Cp6DevDump { [IO.MemoryStream]::new([byte[]]::new(16)) }
    }
    foreach ($failure in '写满','中断') {
        $child = Join-Path ([IO.Path]::GetTempPath()) ("cp6-dump-" + [guid]::NewGuid().ToString('N') + '.ps1')
        $command = if ($failure -eq '写满') { '[Console]::OpenStandardOutput().Write([byte[]]::new(32768)); Start-Sleep 20' } else { 'exit 23' }
        $command | Out-File -LiteralPath $child -NoClobber -Encoding utf8
        & $module { param($Path) $script:Child = $Path } $child
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $denied = $false
        try { Invoke-Cp6PgTool -ContainerId ('a'*64) -Tool pg_dump -WriteFile "$child.dump" | Out-Null }
        catch {
            $denied = if ($failure -eq '写满') { $_.Exception.GetBaseException() -is [NotSupportedException] }
                      else { $_.Exception.Message -match 'pg_dump.*23' }
        }
        if (!$denied -or $timer.Elapsed.TotalSeconds -ge 10) { throw "转储$failure 未及时阻断。" }
        Write-Host "通过 转储$failure 在 $($timer.ElapsedMilliseconds) 毫秒内阻断"
    }
} finally { Remove-Module -ModuleInfo $module }
Write-Host 'DEV PostgreSQL 保护合同通过。'
