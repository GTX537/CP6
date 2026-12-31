# 本机隔离演练。Docker 编排和 Web 静态页用替身，数据库、DatabaseInit 与 API 用本机进程。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('All','Forward','Backup','Failure','Preflight','Drift','Redeploy','ResumeBackup','ResumeHealth','InitialDrift','EmptyAcl','Runtime')][string]$Scenario = 'All',
    [ValidateScript({ $_ -in 55471..55479 -or $_ -in 55850..55899 -or $_ -in 55952..55999 })][int]$Port = 55952,
    [string]$PgBin = 'C:\Program Files\PostgreSQL\18\bin'
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $root) { throw '演练必须使用新目录。' }
if ((Get-PSDrive C).Free -lt 25GB -or (Get-PSDrive D).Free -lt 30GB) { throw '磁盘未达到起库线。' }
$repo = Split-Path $PSScriptRoot -Parent
$api = Join-Path $repo 'CP6.WebApi/bin/Release/net10.0/CP6.WebApi.dll'
if (!(Test-Path $api)) { throw '请先完成 Release 构建。' }
$null = New-Item -ItemType Directory -Path $root
$data = Join-Path $root 'data'
$pgCtl = Join-Path $PgBin 'pg_ctl.exe'
$env:CP6_DB_MIGRATOR_PASSWORD = [guid]::NewGuid().ToString('N') + ';$"!'
$env:CP6_DB_RUNTIME_PASSWORD = [guid]::NewGuid().ToString('N')
$env:CP6_DEV_DB_BACKUP_PASSWORD = [guid]::NewGuid().ToString('N')
$env:CP6_RABBITMQ_PASSWORD = [guid]::NewGuid().ToString('N')
$env:CP6_JWT_SECRET = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
$container = 'a' * 64
$env:PIPELINE_WORKSPACE = $root
$env:BUILD_BUILDID = '123'
$env:SYSTEM_STAGEATTEMPT = '1'
$env:CP6_TRIGGER_MODE = 'manual'
$env:CP6_DEV_DOCKER_DATA_PATH = $root
$env:CP6_DEV_DUMP_MIB = '32'
$env:CP6_DEV_RESTORE_MIB = '256'
$global:DevFault = ''
$global:DevConnections = 0
$global:DevComposeCalls = [Collections.Generic.List[string]]::new()
$env:DOCKER_HOST = 'npipe:////./pipe/dockerDesktopLinuxEngine'
$env:CP6_DEV_DOCKER_ENGINE_ID = '01234567-89ab-cdef-0123-456789abcdef'
$global:DevChecks = 0
$global:DevDeployment = $false
$global:DevMigrationCount = 0
$global:DevScenario = $Scenario
$site = @{ Process=$null; Port=$(if ($Port -eq 55999) { 55998 } else { $Port + 1 }) }
function global:docker {
    $global:LASTEXITCODE = 0
    if ($args[0] -cne '--host' -or $args[1] -cne 'npipe:////./pipe/dockerDesktopLinuxEngine') { throw '错误端点。' }
    $args = $args[2..($args.Count - 1)]
    $id = 'a' * 64
    if ($args[0] -eq 'ps') {
        if ($args -notcontains '-a' -or $args -notcontains '--no-trunc') { throw '遗漏停止容器或完整编号。' }
        if ($global:DevFault -in '空库','已有卷','首次','已建卷') { return }
        if ($args -contains 'volume=cp6-dev_pg-data' -and $global:DevFault -eq '共用卷') { 'c' * 64 }
        return $id
    }
    if ($args[0] -eq 'volume') {
        if ($args[1] -eq 'ls') {
            if ($global:DevFault -notin '缺卷','空库','首次') { 'cp6-dev_pg-data' }
            return
        }
        if ($args[1] -eq 'inspect') {
            if ($global:DevFault -eq '错归属') { return 'cp6-dev_pg-data|local|0|other|pg-data' }
            return 'cp6-dev_pg-data|local|0|cp6-dev|pg-data'
        }
        $global:DevComposeCalls.Add('建卷')
        if ($global:DevFault -eq '首次' -and $args[1] -eq 'create' -and
            $args -contains 'com.docker.compose.project=cp6-dev' -and $args -contains 'com.docker.compose.volume=pg-data') {
            $global:DevFault = '已建卷'
            return 'cp6-dev_pg-data'
        }
        throw '不应建卷。'
    }
    if ($args[0] -eq 'info') {
        $global:DevChecks++
        if ($global:DevFault -eq '引擎变化' -and $global:DevChecks -gt 1) { return 'linux|another-engine' }
        if ($global:DevFault -eq '身份缺失') { return 'linux|' }
        return 'linux|01234567-89ab-cdef-0123-456789abcdef'
    }
    if ($args[0] -eq 'exec' -and $args[-1] -eq '--version' -and $args[-3] -ceq $id) { return 'PostgreSQL 18.7' }
    if ($args[0] -eq 'compose') {
        $global:DevComposeCalls.Add($args -join ' ')
        $global:LASTEXITCODE = 0
        if ($args -contains 'ps') { return $(if ($args[-1] -eq 'api') { '1' * 64 } else { '2' * 64 }) }
        if ($args[-1] -eq 'postgres') {
            if ($global:DevFault -eq '已建卷') { $global:DevFault = '' }
            return
        }
        if ($global:DevDeployment) {
            if ($args -contains 'stop') { Stop-TestApi }
            elseif ($args[-1] -eq 'api') { Start-TestApi }
            elseif ($args[-1] -eq 'db-init') {
                $global:DevMigrationCount++
                Invoke-TestInit
                if ($global:DevScenario -eq 'Redeploy' -and $global:DevMigrationCount -eq 2) {
                    Read-TestDb 'CREATE TABLE public."New,Table" ("MixedCase" int GENERATED ALWAYS AS IDENTITY (SEQUENCE NAME public."NewSequence"))' cp6_dev_migrator | Out-Null
                }
            }
            return
        }
        throw '备份失败后仍调用了后续编排。'
    }
    if ($global:DevDeployment -and $args[0] -eq 'image' -and $args[-1] -cmatch '^sha256:[12]{64}$') { return $args[-1] }
    if ($global:DevDeployment -and $args[0] -eq 'inspect' -and $args[-1] -cmatch '^[12]{64}$') { return "sha256:$($args[-1])" }
    if ($args[0] -eq 'inspect' -and $args[-1] -ceq ('a' * 64)) {
        $global:LASTEXITCODE = 0
        $project = if ($global:DevFault -eq '其他项目') { 'other' } else { 'cp6-dev' }
        $volume = if ($global:DevFault -eq '停止错卷') { 'other' } else { 'cp6-dev_pg-data' }
        $state = if ($global:DevFault -in '停止错卷','停止') { 'exited' } else { 'running' }
        $digest = if ($global:DevFault -eq '错镜像') { 'c' * 64 } else { 'b' * 64 }
        return "$state|$project|postgres|postgres:18.7|sha256:$digest|volume:$volume@/var/lib/postgresql:true"
    }
    if ($args[0] -eq 'image' -and $args[-1] -ceq 'postgres:18.7') {
        $global:LASTEXITCODE = 0
        return "sha256:$('b' * 64)"
    }
    throw '演练禁止调用真实 Docker。'
}
$pg = Import-Module (Join-Path $PSScriptRoot 'Cp6.DevPostgres.psm1') -PassThru
& $pg {
    param($Bin, $ListenPort, $Admin)
    $script:Bin = $Bin
    $script:ListenPort = $ListenPort
    $script:Admin = $Admin
    $script:Fault = ''
    $script:ReadInitial = ${function:Get-Cp6DevInitialDataDigest}
    function script:Get-Cp6DevInitialDataDigest($ContainerId) {
        if ($global:DevMigrationCount -ne 1) { throw '待验收后不得重新扫描初始数据。' }
        $value = & $script:ReadInitial $ContainerId
        if ($global:DevScenario -eq 'InitialDrift' -and !$script:Injected) {
            $script:Injected = $true
            Invoke-Cp6PgTool -ContainerId $ContainerId -Account cp6_dev_migrator -Sql @'
INSERT INTO public."Sys_DictTypes" ("Id","TypeCode","TypeName","Enable","OrderNo","CreateDate")
VALUES (-4567,'initial_probe','首次清单前探针',true,1,now());
'@ | Out-Null
        }
        return $value
    }
    $script:Injected = $false
    $script:WriteEvidence = ${function:Write-Cp6DevEvidence}
    function script:Write-Cp6DevEvidence($Path,$Name,$Value) {
        if ($global:DevScenario -eq 'ResumeHealth' -and $env:SYSTEM_STAGEATTEMPT -eq '1' -and $Name -eq 'role-pending.json') {
            throw [IO.IOException]::new('演练待验收副本写满。')
        }
        if ($global:DevScenario -eq 'Redeploy' -and $env:SYSTEM_STAGEATTEMPT -eq '3' -and $Name -eq 'role-success.json') {
            throw [UnauthorizedAccessException]::new('演练成功副本写入被拒。')
        }
        & $script:WriteEvidence -Path $Path -Name $Name -Value $Value
    }
    function script:New-Cp6PgProcess($ContainerId, $Tool, $Variables) {
        $global:DevConnections++
        if ($global:DevFault) { throw '演练禁止在拒绝前传入配置或连接。' }
        if ($ContainerId -cne ('a' * 64)) { throw '禁止连接非演练实例。' }
        $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $script:Bin "$Tool.exe"))
        $info.Environment.Clear()
        $info.Environment['SystemRoot'] = $env:SystemRoot
        $info.Environment['PGHOST'] = '127.0.0.1'
        $info.Environment['PGPORT'] = [string]$script:ListenPort
        $info.Environment['PGPASSWORD'] = $script:Admin
        if ($script:Fault -eq $Tool) { $info.ArgumentList.Add('--role=cp6_dev_runtime') }
        foreach ($key in $Variables.Keys) { $info.Environment[$key] = $Variables[$key] }
        return $info
    }
} $PgBin $Port ([guid]::NewGuid().ToString('N'))
function Read-TestDb([string]$Query, [string]$Account = 'postgres', [string]$Database = 'cp6_dev_pg') {
    Invoke-Cp6PgTool -ContainerId $container -Account $Account -Database $Database -Sql $Query
}
function Assert-Test([bool]$Condition, [string]$Name) {
    if (!$Condition) { throw "失败 $Name" }
    Write-Host "通过 $Name"
}
$deploy = @{
    Environment = 'dev'; Action = 'Deploy'; EvidenceDirectory = Join-Path $root 'cp6-dev-evidence/run-123/attempt-1'
    DevBackupRoot = Join-Path $root 'cp6-dev-pg'
    ApiImage = 'sha256:' + ('1' * 64); WebImage = 'sha256:' + ('2' * 64)
}
if ($Scenario -eq 'Preflight') {
    & $pg {
        function script:Get-Cp6DevMemoryMiB { if ($global:DevFault -eq '低内存') { 512 } else { 8192 } }
    }
    $failures = [Collections.Generic.List[string]]::new()
    function Test-Denial($Name, $Pattern, [scriptblock]$Action) {
        $global:DevComposeCalls.Clear()
        $global:DevConnections = 0
        $denied = $false
        try { & $Action | Out-Null } catch { $denied = $_.Exception.Message -match $Pattern }
        $status = if ($denied -and !$global:DevComposeCalls.Count -and !$global:DevConnections) { '通过' }
                  else { $failures.Add($Name); '失败' }
        Write-Host "$status $Name 编排或建卷 $($global:DevComposeCalls.Count) 次，连接或传值 $global:DevConnections 次"
    }
    Test-Denial '首次和续做互斥' '互斥' { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy -FirstDevDatabase -ResumeFirstDevDatabase }
    $env:CP6_TRIGGER_MODE = 'automatic'
    Test-Denial '自动不得续做' '手动' { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy -ResumeFirstDevDatabase }
    $env:CP6_TRIGGER_MODE = 'manual'
    $env:DOCKER_HOST = 'npipe:////./pipe/other'
    Test-Denial '端点不一致' 'Docker.*端点' { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy }
    $env:DOCKER_HOST = 'npipe:////./pipe/dockerDesktopLinuxEngine'
    $env:CP6_DEV_DOCKER_ENGINE_ID = 'other-engine'
    Test-Denial '与清单身份不一致' 'Docker.*引擎' { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy }
    Test-Denial '续做引擎不符' 'Docker.*引擎' { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy -ResumeFirstDevDatabase }
    $env:CP6_DEV_DOCKER_ENGINE_ID = '01234567-89ab-cdef-0123-456789abcdef'
    foreach ($case in '身份缺失','引擎变化') {
        $global:DevFault = $case
        $global:DevChecks = 0
        Test-Denial $case 'Docker.*引擎' { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy }
    }
    foreach ($case in '停止错卷','缺卷','空库','错归属','共用卷','错镜像','其他项目','低内存','备份盘不足','数据盘不足') {
        $global:DevFault = $case
        $env:CP6_DEV_DUMP_MIB = if ($case -eq '备份盘不足') { '99999999' } else { '32' }
        $env:CP6_DEV_RESTORE_MIB = if ($case -eq '数据盘不足') { '99999999' } else { '256' }
        $expected = if ($case -match '不足') { '空间不足' } elseif ($case -eq '低内存') { '内存不足' } else { '容器|卷|镜像' }
        Test-Denial $case $expected { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy }
        Test-Denial "续做 $case" $expected { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy -ResumeFirstDevDatabase }
    }
    $env:CP6_DEV_RESTORE_MIB = '256'
    $global:DevFault = '已有卷'
    Test-Denial '首次已有卷' '首次.*卷' { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy -FirstDevDatabase }
    $global:DevFault = ''
    Test-Denial '已有库缺权限清单' '缺少.*权限清单' { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy }
    $global:DevFault = '其他项目'
    Test-Denial '独立角色初始化' '容器' { Initialize-Cp6DevRoles -ContainerId $container }
    Test-Denial '独立备份' '容器' { & "$PSScriptRoot/Backup-Cp6DevDatabase.ps1" -ContainerId $container -BackupRoot $deploy.DevBackupRoot }
    $gate = "$PSScriptRoot/Wait-Cp6DevBackupReadiness.ps1"
    $sample = { [pscustomobject]@{FreeMemoryMiB=4096; TotalMemoryMiB=8192} }
    Test-Denial '独立登录' '容器' { & $gate -ContainerId $container -MemoryProbe $sample -MaxWaitSeconds 0 }
    Test-Denial '独立工具' '容器' { Invoke-Cp6PgTool -ContainerId $container -Account cp6_dev_backup -Sql 'SELECT 1' }
    Assert-Test (!(Test-Path $deploy.EvidenceDirectory) -and !(Test-Path $deploy.DevBackupRoot)) '门禁拒绝不建目录'
    $global:DevFault = '证据'
    $null = New-Item -ItemType Directory -Path $deploy.EvidenceDirectory
    $prior = Join-Path $deploy.EvidenceDirectory 'backup-readiness.json'
    [IO.File]::WriteAllText($prior,'原件')
    Test-Denial '证据已存在' '证据' { & $gate -ContainerId $container -EvidencePath $prior -MaxWaitSeconds 0 -MemoryProbe $sample }
    if ([IO.File]::ReadAllText($prior) -cne '原件') { $failures.Add('覆盖原件') }
    Test-Denial '证据越界' '证据' { & $gate -ContainerId $container -EvidencePath "$root/old.dump" -MaxWaitSeconds 0 -MemoryProbe $sample }
    Test-Denial '备份证据越界' '证据' { & "$PSScriptRoot/Backup-Cp6DevDatabase.ps1" -ContainerId $container -EvidencePath $prior -BackupRoot $deploy.DevBackupRoot }
    Test-Denial '拒绝旧轮次目录' '证据' { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy }
    $env:SYSTEM_STAGEATTEMPT = '2'
    $target = New-Item -ItemType Directory -Path "$root/target"
    $link = Join-Path $root 'cp6-dev-evidence/run-123/attempt-2'
    $null = New-Item -ItemType Junction -Path $link -Target $target.FullName
    Test-Denial '证据目录重定向' '重定向' { & $gate -ContainerId $container -EvidencePath "$link/backup-readiness.json" -MaxWaitSeconds 0 -MemoryProbe $sample }
    Test-Denial '备份祖先重定向' '重定向' { & "$PSScriptRoot/Backup-Cp6DevDatabase.ps1" -ContainerId $container -BackupRoot "$link/missing/cp6-dev-pg" }
    if ((Get-ChildItem $target.FullName -Force) -or (Test-Path "$root/old.dump")) { $failures.Add('越界写入') }
    if ($failures.Count) { throw "拒绝探针失败 $($failures -join '，')" }
    $global:DevFault = '停止'
    Assert-Test ((Get-Cp6DevTarget -AllowStopped) -ceq $container) '仅启动前允许归属正确的已停止容器'
    $global:DevFault = '空库'
    Get-Cp6DevTarget -First
    Assert-Test (!$global:DevComposeCalls.Count -and !$global:DevConnections) '显式首次且容器与卷均不存在，只读核对通过'
    $global:DevFault = '首次'
    New-Cp6DevVolume -First -BackupRoot $deploy.DevBackupRoot
    Assert-Test ($global:DevFault -eq '已建卷' -and $global:DevComposeCalls.Count -eq 1) '首次仅创建一个有归属且未被使用的卷'
    return
}
function New-TestHost([string]$Database, [string]$Provider, [switch]$Runtime) {
    $run = Join-Path $root ([guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $run
    $info = [Diagnostics.ProcessStartInfo]::new((Get-Command dotnet.exe).Source)
    $info.Environment.Clear()
    foreach ($name in 'SystemRoot','TEMP','TMP','PATH') {
        $info.Environment[$name] = [Environment]::GetEnvironmentVariable($name)
    }
    $info.WorkingDirectory = $run
    $info.UseShellExecute = $false
    $info.RedirectStandardError = $info.RedirectStandardOutput = $true
    $info.ArgumentList.Add($api)
    $info.ArgumentList.Add('--contentRoot')
    $info.ArgumentList.Add($run)
    $builder = [Data.Common.DbConnectionStringBuilder]::new()
    $builder.set_ConnectionString((New-Cp6DevConnection -Account cp6_dev_migrator -Value $env:CP6_DB_MIGRATOR_PASSWORD))
    if ($builder['Host'] -cne 'postgres' -or $builder['Database'] -cne 'cp6_dev_pg' -or
        $builder['Username'] -cne 'cp6_dev_migrator' -or $builder['Password'] -cne $env:CP6_DB_MIGRATOR_PASSWORD) {
        throw '迁移连接渲染或引用不正确。'
    }
    if ($Runtime) {
        $builder.set_ConnectionString((New-Cp6DevConnection -Account cp6_dev_runtime -Value $env:CP6_DB_RUNTIME_PASSWORD))
        $builder['Application Name'] = 'cp6-dev-rehearsal'
    }
    $builder['Host'] = '127.0.0.1'
    $builder['Port'] = [string]$Port
    $builder['Database'] = $Database
    $info.Environment['ConnectionStrings__DefaultConnection'] = $builder.ConnectionString
    $info.Environment['Database__Provider'] = $Provider
    $info.Environment['Startup__Mode'] = if ($Runtime) { 'Api' } else { 'DatabaseInit' }
    $info.Environment['Startup__SkipDatabaseInitialization'] = $Runtime.IsPresent.ToString()
    $info.Environment['Startup__SkipHostedServices'] = (!$Runtime).ToString()
    $info.Environment['ASPNETCORE_ENVIRONMENT'] = 'Docker'
    $info.Environment['JWT__Secret'] = $env:CP6_JWT_SECRET
    $info.Environment['JWT__Issuer'] = 'cp6-lab-test'
    $info.Environment['JWT__Audience'] = 'cp6-lab-test'
    $info.Environment['CrmOidc__Enabled'] = 'false'
    $info.Environment['Space__Files__RootPath'] = Join-Path $run 'files'
    return $info
}
function Invoke-TestInit([string]$Database = 'cp6_dev_pg', [string]$Provider = 'PostgreSql') {
    $info = New-TestHost $Database $Provider
    $process = [Diagnostics.Process]::Start($info)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    if (!$process.WaitForExit(170000)) { $process.Kill($true); throw 'DatabaseInit 超时。' }
    $detail = $stdout.Result + $stderr.Result
    if ($Provider -ne 'PostgreSql') {
        Assert-Test ($process.ExitCode -ne 0 -and $detail.Contains('SqlServer') -and $detail.Contains('PostgreSql')) '真实宿主拒绝 SqlServer'
        return
    }
    if ($process.ExitCode -ne 0) {
        $codes = [regex]::Matches($detail,'\b[A-Z]\w*Exception\b|(?m)\b[0-9A-Z]{5}: |Migration [0-9]{14}') | Select-Object -ExpandProperty Value -Unique
        throw "DatabaseInit 失败，错误类别 $($codes -join ',')"
    }
}
function Get-TestRowCounts {
    # 只取表名和条数，不把任何行内容带出演练库。
    $query = @'
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL search_path = pg_catalog;
SELECT format('SELECT %L, count(*) FROM ONLY %I.%I', format('%I.%I',n.nspname,c.relname), n.nspname,c.relname)
FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
WHERE c.relkind IN ('r','m') AND n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
\gexec
COMMIT;
'@
    $counts = @{}
    foreach ($line in (Read-TestDb $query cp6_dev_backup) -split '\r?\n') {
        $table,$count = $line -split '\|'
        $counts[$table] = [long]$count
    }
    return $counts
}
function Stop-TestApi {
    $process = $site.Process
    if (!$process) { return }
    try {
        $exited = $process.HasExited
        if (!$exited) { $process.Kill() }
        if (!$process.WaitForExit(10000)) { throw '本轮 API 未停止。' }
        Write-Host "本轮 API 已停止，端口 $($site.Port)"
        $detail = $site.Output.Result + $site.Errors.Result
        $categories = [regex]::Matches($detail,'(?m)^(?:fail|crit): [\w.]+|\b\w+Exception\b|\b[0-9A-Z]{5}(?=: )|permission denied for (?:schema|table|sequence|function) [\w.]+') |
            Select-Object -ExpandProperty Value -Unique
        if ($categories) { Write-Host "API 诊断类别 $($categories -join '，')" }
        if ($exited -or $detail -match '(?m)\b42501\b|permission denied|^(fail|crit):') { throw 'API 异常退出、权限不足或出现非预期错误。' }
    } finally {
        $process.Dispose()
        $site.Process = $null
    }
}
function Start-TestApi {
    if ($site.Process -or ($site.Port -notin 55850..55899 -and $site.Port -notin 55952..55999)) { throw '演练 API 必须独占登记的回环端口。' }
    $before = Get-TestRowCounts
    $startTime = Read-TestDb 'SELECT extract(epoch FROM clock_timestamp())'
    $info = New-TestHost cp6_dev_pg PostgreSql -Runtime
    $site.Url = "http://127.0.0.1:$($site.Port)"
    $info.Environment['ASPNETCORE_URLS'] = $site.Url
    $info.Environment['Release__Version'] = $env:CP6_RELEASE_VERSION
    $info.Environment['Release__GitSha'] = $env:CP6_GIT_SHA
    $info.Environment['Release__ApiImageDigest'] = $env:CP6_API_DIGEST
    $info.Environment['Release__WebImageDigest'] = $env:CP6_WEB_DIGEST
    $info.Environment['Storage__Provider'] = 'Local'
    $info.Environment['Storage__LocalRoot'] = Join-Path $info.WorkingDirectory 'uploads'
    $info.Environment['Security__Cookie__Secure'] = 'false'
    $info.Environment['Security__TwoFactor__EmailFallbackEnabled'] = 'false'
    $site.Process = [Diagnostics.Process]::Start($info)
    $site.Output = $site.Process.StandardOutput.ReadToEndAsync()
    $site.Errors = $site.Process.StandardError.ReadToEndAsync()
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($site.Process.HasExited -or $timer.Elapsed.TotalSeconds -gt 90) { throw 'API 启动失败或超时。' }
        Start-Sleep -Milliseconds 500
        $listening = Get-NetTCPConnection -LocalPort $site.Port -State Listen -OwningProcess $site.Process.Id -ErrorAction SilentlyContinue
    } until ($listening)
    Assert-Test ($listening.LocalAddress -ceq '127.0.0.1' -and
        (Read-TestDb "SELECT count(*)>0 FROM pg_stat_activity WHERE application_name='cp6-dev-rehearsal' AND usename='cp6_dev_runtime'") -ceq 't') "真实 API 仅监听回环 $($site.Port)，普通运行身份已连接"
    # OEE 和审计清理分别延后 20 秒和 30 秒。必须观察到首轮执行，不能只等监听端口。
    Start-Sleep -Seconds 35
    $after = Get-TestRowCounts
    foreach ($name in $after.Keys | Sort-Object) {
        $delta = $after[$name] - $before[$name]
        if ($delta) { Write-Host "启动增量 $name $delta" }
    }
    Assert-Test ($after['public."DataProtectionKeys"'] -eq 1 -and $before['public."DataProtectionKeys"'] -eq [int]($global:DevMigrationCount -gt 1)) '首次启动真实持久化，后续启动不重复'
    Assert-Test ($after['cp6_oee_legacy_v1.calculations'] -gt $before['cp6_oee_legacy_v1.calculations'] -and
        $after['public."T_OeeDaily"'] -gt 0) 'OEE 托管服务已持久化日记录和本轮计算凭据'
    $saved = Read-TestDb "SELECT count(*) FROM cp6_oee_legacy_v1.calculations
        WHERE saved_at BETWEEN to_timestamp($startTime) AND clock_timestamp() AND actor_kind='OEE_WORKER_V1'"
    Assert-Test ([long]$saved -eq $after['cp6_oee_legacy_v1.calculations'] - $before['cp6_oee_legacy_v1.calculations']) '本轮计算凭据的保存时间均在数据库计时窗口内'
    $denied = $false
    try { Read-TestDb "INSERT INTO cp6_oee_legacy_v1.calculations(saved_at) VALUES ('2000-01-01 UTC')" cp6_dev_runtime | Out-Null }
    catch { if (!$_.Exception.Message.Contains('42501')) { throw }; $denied = $true }
    Assert-Test $denied '运行身份直接指定 saved_at 被拒绝，SQLSTATE 42501'
    $limited = Read-TestDb @'
SELECT NOT has_sequence_privilege('cp6_storage_core.rowversion_v1','UPDATE')
   AND NOT has_table_privilege('cp6_oee_legacy_v1.calculations','SELECT,INSERT,UPDATE,DELETE,TRUNCATE')
   AND NOT has_column_privilege('cp6_oee_legacy_v1.calculations','saved_at','INSERT')
   AND NOT has_any_column_privilege('cp6_audit_v1.policies','INSERT,UPDATE')
   AND NOT has_any_column_privilege('cp6_audit_v1.plans','INSERT,UPDATE')
   AND NOT has_any_column_privilege('cp6_audit_v1.receipts','INSERT,UPDATE')
   AND NOT has_column_privilege('cp6_audit_v1.plans','candidates','SELECT')
   AND NOT has_any_column_privilege('cp6_audit_v1.exports','SELECT');
'@ cp6_dev_runtime
    Assert-Test ($limited -ceq 't') '运行身份不能改序列值、读取或改写计算凭据、写审计计划或读取候选和导出明细'
}
function Test-Backup([string]$Name) {
    $env:SYSTEM_STAGEATTEMPT = switch ($Name) { fault {'2'} empty {'3'} seeded {'4'} }
    $proof = Join-Path $root "cp6-dev-evidence/run-123/attempt-$env:SYSTEM_STAGEATTEMPT/database-backup.json"
    $result = & "$PSScriptRoot/Backup-Cp6DevDatabase.ps1" -ContainerId $container -BackupRoot (Join-Path $root 'cp6-dev-pg') -EvidencePath $proof
    Assert-Test ($result.restoreVerified -eq $true -and $result.lengthBytes -gt 0 -and
        $result.sha256 -eq (Get-FileHash -LiteralPath $result.backupPath -Algorithm SHA256).Hash -and
        (Test-Path -LiteralPath "$($result.backupPath).sha256") -and
        (Read-TestDb "SELECT count(*) FROM pg_database WHERE datname LIKE 'cp6_verify_%'") -eq '0') "$Name 自定义格式、摘要、恢复及临时库清理"
}
$started = $false
try {
    # Windows 的 initdb 要求文件名，用只允许当前用户打开的管道传入本轮随机值。
    $init = Join-Path $PgBin 'initdb.exe'
    $pipeName = 'cp6-' + [guid]::NewGuid().ToString('N')
    $pipe = [IO.Pipes.NamedPipeServerStream]::new($pipeName,'Out',1,'Byte','Asynchronous, CurrentUserOnly')
    try {
        $connect = $pipe.WaitForConnectionAsync()
        $start = [Diagnostics.ProcessStartInfo]::new($init)
        $start.RedirectStandardError = $start.RedirectStandardOutput = $true
        foreach ($arg in '-D',$data,'-U','postgres','-A','scram-sha-256',"--pwfile=\\.\pipe\$pipeName",'-E','UTF8','--no-locale','--no-sync') {
            $start.ArgumentList.Add($arg)
        }
        $initProcess = [Diagnostics.Process]::Start($start)
        if (!$connect.Wait(10000)) { throw '隔离 initdb 未打开管道。' }
        $writer = [IO.StreamWriter]::new($pipe)
        $writer.WriteLine((& $pg { $script:Admin }))
        $writer.Dispose()
        if (!$initProcess.WaitForExit(60000) -or $initProcess.ExitCode) { throw '隔离 initdb 失败。' }
    } finally { $pipe.Dispose() }
    & $pgCtl start -w -D $data -l "$root/postgres.log" -o "-p $Port -h 127.0.0.1 -c log_min_error_statement=panic"
    if ($LASTEXITCODE) { throw '隔离集群启动失败。' }
    $started = $true
    $version = Read-TestDb 'SHOW server_version' postgres postgres
    Write-Host "隔离 PostgreSQL $version，端口 $Port"
    Read-TestDb 'CREATE DATABASE cp6_dev_pg' postgres postgres | Out-Null
    if ($Scenario -in 'Redeploy','ResumeBackup','ResumeHealth','InitialDrift','EmptyAcl','Runtime') {
        # 把编排中的 API 请求转到本轮进程。仅 Web 静态版本页使用替身。
        function Invoke-RestMethod([string]$Uri) {
            if ($Uri -ceq 'http://127.0.0.1:18080/release.json') { return [pscustomobject]@{version='0.0.0-lab'; gitSha=$env:CP6_GIT_SHA} }
            if ($Uri -cnotmatch '^http://127\.0\.0\.1:19991(/health/(live|ready|release))$' -or
                !$site.Process -or $site.Process.HasExited) { throw '禁止访问其他服务。' }
            $path = $Matches[1]
            $options = @{Uri=$site.Url + $path; NoProxy=$true; MaximumRedirection=0; TimeoutSec=20}
            $result = Microsoft.PowerShell.Utility\Invoke-RestMethod @options
            if ($path -eq '/health/release') {
                Assert-Test ($result.latestMigration -and $result.apiImageDigest -ceq $env:CP6_API_DIGEST -and
                    $result.webImageDigest -ceq $env:CP6_WEB_DIGEST) '真实 API 返回迁移水位和制品标识'
            } else { Assert-Test ($result.status -ceq 'Healthy') "真实 $path 健康" }
            if ($global:DevFailHealth -and $path -eq '/health/ready') {
                # 只在本次新建且无标记的隔离库设临时恢复标记，触发真实的就绪请求拒绝。
                Assert-Test ((Read-TestDb "SELECT shobj_description(oid,'pg_database') IS NULL FROM pg_database WHERE datname=current_database()") -ceq 't') '演练库原本无恢复标记'
                Read-TestDb "COMMENT ON DATABASE cp6_dev_pg IS 'CP6-PRIVACY-RESTORE-CANDIDATE/v1/$([guid]::NewGuid())'" | Out-Null
                try {
                    Microsoft.PowerShell.Utility\Invoke-RestMethod @options | Out-Null
                    throw '注入故障后就绪请求仍成功。'
                } catch [Microsoft.PowerShell.Commands.HttpResponseException] {
                    Assert-Test ([int]$_.Exception.Response.StatusCode -eq 503 -and
                        $_.ErrorDetails.Message -match 'PRIVACY_RESTORE_QUARANTINED') '正常写入后真实就绪检查返回 503'
                    throw
                } finally { Read-TestDb 'COMMENT ON DATABASE cp6_dev_pg IS NULL' | Out-Null }
            }
            return $result
        }
        function Set-Attempt([int]$Number) {
            # 重发每轮验收后释放本轮 API 和大清单占用，避免影响下一组权限探针。
            # 首次健康失败的续做保留运行中的 API，直到编排实际发出停止命令。
            if ($global:DevScenario -in 'Redeploy','Runtime') {
                Stop-TestApi
                [GC]::Collect()
            }
            $env:SYSTEM_STAGEATTEMPT = [string]$Number
            $deploy.EvidenceDirectory = Join-Path $root "cp6-dev-evidence/run-123/attempt-$Number"
            $global:DevComposeCalls.Clear()
        }
        function Test-BlockedRun([string]$Name, [string]$Reason, [hashtable]$Options, [switch]$BeforeBackup) {
            $global:DevComposeCalls.Clear()
            $blocked = $false
            try { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy @Options | Out-Null }
            catch {
                if ($Reason -ceq '503') {
                    if ($_.Exception -isnot [Microsoft.PowerShell.Commands.HttpResponseException] -or
                        [int]$_.Exception.Response.StatusCode -ne 503) { throw }
                } elseif ($_.Exception.Message -notmatch $Reason) { throw }
                $blocked = $true
            }
            Assert-Test ($blocked -and (!$BeforeBackup -or (!(Test-Path $deploy.EvidenceDirectory) -and
                !($global:DevComposeCalls -match '建卷|stop|db-init')))) $Name
        }
        function Assert-VerifiedBackup {
            $proof = Get-Content -LiteralPath "$($deploy.EvidenceDirectory)/database-backup.json" -Raw | ConvertFrom-Json
            Assert-Test ($proof.restoreVerified -and $proof.temporaryDatabaseRemoved -and
                $proof.sha256 -eq (Get-FileHash -LiteralPath $proof.backupPath).Hash -and
                (Test-Path "$($deploy.EvidenceDirectory)/backup-readiness.json")) "第 $env:SYSTEM_STAGEATTEMPT 轮独立备份和恢复"
        }
        function Assert-RoleCopy([int]$Attempt,[string]$Kind) {
            $copy = Get-Content -LiteralPath "$($deploy.EvidenceDirectory)/role-history.json" -Raw | ConvertFrom-Json
            $source = @($copy.Records | Where-Object { $_.Run -ceq '123' -and $_.Attempt -ceq "$Attempt" -and $_.Kind -ceq $Kind })
            $file = '{0:D10}-{1}.json' -f $source[0].Number,$source[0].Digest
            Assert-Test ($copy.Run -ceq '123' -and $copy.Attempt -ceq $env:SYSTEM_STAGEATTEMPT -and $source.Count -eq 1 -and
                $source[0].Digest -ceq (Get-FileHash -LiteralPath "$($deploy.DevBackupRoot)/deployment-records/$file").Hash -and
                $source[0].GitSha -ceq $env:CP6_GIT_SHA -and $source[0].ApiImage -ceq $deploy.ApiImage -and
                $source[0].WebImage -ceq $deploy.WebImage) "第 $env:SYSTEM_STAGEATTEMPT 轮补写第 $Attempt 轮 $Kind 副本并保留原标识"
        }
        $global:DevDeployment = $true
        $global:DevFault = '首次'
        $manifest = Join-Path $deploy.DevBackupRoot 'role-manifests'
        $global:DevFailHealth = $false
        if ($Scenario -eq 'InitialDrift') {
            Test-BlockedRun '首次迁移后、清单前出现额外业务行，拒绝启动' '待验收清单写入前数据已变化' @{FirstDevDatabase=$true}
            Assert-Test (!$site.Process -and !(Test-Path $manifest) -and
                (Read-TestDb 'SELECT count(*) FROM public."Sys_DictTypes" WHERE "Id"=-4567') -ceq '1') '保留现场且未发待验收清单'
            Set-Attempt 2
            Test-BlockedRun '只有迁移开始记录时禁止续做' '迁移中断' @{ResumeFirstDevDatabase=$true} -BeforeBackup
            return
        }
        if ($Scenario -in 'ResumeBackup','ResumeHealth','EmptyAcl') {
            $resume = @{ResumeFirstDevDatabase=$true}
            if ($Scenario -in 'ResumeBackup','EmptyAcl') {
                & $pg { $script:Fault = 'pg_dump' }
                Test-BlockedRun '首次备份失败，尚未停旧应用' 'pg_dump 失败' @{FirstDevDatabase=$true}
                & $pg { $script:Fault = '' }
                Assert-Test (!($global:DevComposeCalls -match 'stop|db-init') -and $global:DevMigrationCount -eq 0) '无停机或迁移'
                Set-Attempt 2
                if ($Scenario -eq 'EmptyAcl') {
                    $acl = "SELECT cardinality(defaclacl) FROM pg_default_acl WHERE defaclrole='cp6_dev_migrator'::regrole AND defaclnamespace=0 AND defaclobjtype='r'"
                    $empty = Get-Cp6DevRoleHistory $deploy.DevBackupRoot -ResumeFirst
                    Assert-Test ((Read-TestDb $acl) -ceq '') '登记空库时无全局新表默认权限记录'
                    Read-TestDb 'ALTER DEFAULT PRIVILEGES REVOKE ALL ON TABLES FROM cp6_dev_migrator' cp6_dev_migrator | Out-Null
                    Assert-Test ((Read-TestDb $acl) -ceq '0') '撤权后全局新表默认权限明确为空'
                    $changed = Get-Cp6DevRoleManifest $container
                    Assert-Test ($changed.Digest -cne $empty.Last.RoleDigest) '清单能区分没有记录与显式空列表'
                    $lines = [Text.Encoding]::UTF8.GetString($changed.Bytes)
                    Assert-Test ($lines.Contains('["cp6_dev_migrator", "default-record", null, "r", true]') -and
                        $lines.Contains('["cp6_dev_migrator", "default-record", "public", "r", false]') -and
                        $lines.Contains('["cp6_dev_migrator", "default", "public", "r", "cp6_dev_migrator", "cp6_dev_runtime", "INSERT", false]')) '全局空记录、模式非空记录和具体授权均保留'
                    Test-BlockedRun '续做在备份和停机前拒绝空默认权限' '有效权限清单或迁移历史漂移' $resume -BeforeBackup
                    Assert-Test ((Read-TestDb $acl) -ceq '0' -and (Get-Cp6DevRoleHistory $deploy.DevBackupRoot -ResumeFirst).Number -eq 1) '未补授、未登记迁移开始'
                    return
                }
                Read-TestDb 'ALTER ROLE cp6_dev_runtime NOINHERIT' | Out-Null
                Test-BlockedRun '续做拒绝角色属性被改' '漂移' $resume -BeforeBackup
                Read-TestDb 'ALTER ROLE cp6_dev_runtime INHERIT' | Out-Null
                Read-TestDb 'CREATE TABLE public.stray(id int); INSERT INTO public.stray VALUES (1)' cp6_dev_migrator | Out-Null
                Test-BlockedRun '续做拒绝非空目标' '漂移|空库' $resume -BeforeBackup
                Read-TestDb 'DROP TABLE public.stray' cp6_dev_migrator | Out-Null
            } else {
                $global:DevFailHealth = $true
                Test-BlockedRun '首次迁移后健康检查失败' '503' @{FirstDevDatabase=$true}
                $global:DevFailHealth = $false
                Assert-VerifiedBackup
                Assert-Test (!(Test-Path "$($deploy.EvidenceDirectory)/role-pending.json")) '待验收副本写满仍按本机记录验收'
                Assert-Test (@(Get-ChildItem $manifest -Filter '*.pending.json').Count -eq 1 -and
                    !(Get-ChildItem $manifest -Filter '*.jsonl')) '首次待验收不能算作成功'
                Set-Attempt 2
                Test-BlockedRun '无成功记录时普通重发拒绝' '缺少.*成功' @{} -BeforeBackup
                $seedQuery = 'SELECT md5(string_agg(row_to_json(t)::text, $$$$)) FROM public."Sys_Tenants" t'
                $seedBefore = Read-TestDb $seedQuery
                $revision = 'SELECT count(*) FROM cp6_dict_v1.revisions WHERE type_code=''resume_probe'''
                Assert-Test ((Read-TestDb $revision) -ceq '0') '本次隔离字典探针尚无修订'
                Read-TestDb 'INSERT INTO public."Sys_DictTypes" ("Id","TypeCode","TypeName","Enable","OrderNo","CreateDate") VALUES (-4567,''resume_probe'',''续做探针'',true,1,now())' cp6_dev_migrator | Out-Null
                Assert-Test ((Read-TestDb $revision) -ceq '1') '额外业务行和修订在续做前均存在'
                Read-TestDb 'GRANT DELETE ON cp6_platform_admin_guard_v1.root TO cp6_dev_runtime' | Out-Null
                Test-BlockedRun '待验收后仍拒绝权限漂移' '漂移' $resume -BeforeBackup
                Read-TestDb 'REVOKE DELETE ON cp6_platform_admin_guard_v1.root FROM cp6_dev_runtime' | Out-Null
                Read-TestDb 'ALTER DEFAULT PRIVILEGES IN SCHEMA public REVOKE DELETE ON TABLES FROM cp6_dev_runtime' cp6_dev_migrator | Out-Null
                Test-BlockedRun '待验收后仍拒绝默认授权漂移' '漂移' $resume -BeforeBackup
                Read-TestDb 'ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT DELETE ON TABLES TO cp6_dev_runtime' cp6_dev_migrator | Out-Null
                Read-TestDb 'INSERT INTO public."__EFMigrationsHistory" VALUES (''20990101000000_Foreign'', ''10.0'')' cp6_dev_migrator | Out-Null
                Test-BlockedRun '拒绝制品外历史' '迁移历史|前缀' $resume -BeforeBackup
                Read-TestDb 'DELETE FROM public."__EFMigrationsHistory" WHERE "MigrationId"=''20990101000000_Foreign''' cp6_dev_migrator | Out-Null
            }
            & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy @resume | Out-Null
            Assert-VerifiedBackup
            if ($Scenario -eq 'ResumeHealth') {
                Assert-RoleCopy 1 Pending
                Assert-Test ((Read-TestDb $revision) -ceq '1' -and
                    (Read-TestDb 'SELECT count(*) FROM public."Sys_DictTypes" WHERE "Id"=-4567') -ceq '1') '续做保留业务行和修订'
            }
            Assert-Test (!($global:DevComposeCalls -match '建卷') -and
                (Read-TestDb 'SELECT (SELECT count(*) FROM public."Sys_Users"), (SELECT count(*) FROM public."Sys_Tenants")') -ceq '1|1' -and
                ($Scenario -eq 'ResumeBackup' -or (Read-TestDb $seedQuery) -ceq $seedBefore) -and
                @(Get-ChildItem $manifest -Filter '*.jsonl').Count -eq 1) "$Scenario 续做成功，原卷、管理员和租户各一份"
            Set-Attempt 3
            Test-BlockedRun '已有成功清单禁止续做首次' '已有.*成功' $resume -BeforeBackup
            return
        }
        & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy -FirstDevDatabase | Out-Null
        Assert-VerifiedBackup
        Assert-Test ($global:DevMigrationCount -eq 1 -and (Get-Cp6DevRoleHistory $deploy.DevBackupRoot).Count -eq 1) '首次隔离部署完成并登记成功'
        Set-Attempt 2
        if ($Scenario -eq 'Runtime') {
            & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy | Out-Null
            Assert-VerifiedBackup
            Assert-Test ($global:DevMigrationCount -eq 2 -and (Get-Cp6DevRoleHistory $deploy.DevBackupRoot).Count -eq 2) '正常重发完成并登记第二份成功清单'
            return
        }
        function Test-RoleChange([string]$Change, [string]$Undo, [string]$Check) {
            $migrationCount = $global:DevMigrationCount
            Read-TestDb $Change | Out-Null
            Test-BlockedRun "停机和备份前拒绝 $Change" '漂移' @{} -BeforeBackup
            Assert-Test ($global:DevMigrationCount -eq $migrationCount -and
                (Read-TestDb "SELECT $Check") -ceq 't') '未迁移或自动修复权限'
            Read-TestDb $Undo | Out-Null
        }
        Test-RoleChange 'GRANT DELETE ON cp6_platform_admin_guard_v1.root TO cp6_dev_runtime' 'REVOKE DELETE ON cp6_platform_admin_guard_v1.root FROM cp6_dev_runtime' "has_table_privilege('cp6_dev_runtime','cp6_platform_admin_guard_v1.root','DELETE')"
        Test-RoleChange 'GRANT INSERT ON cp6_space_gate_v1.job_inputs TO cp6_dev_runtime' 'REVOKE INSERT ON cp6_space_gate_v1.job_inputs FROM cp6_dev_runtime' "has_table_privilege('cp6_dev_runtime','cp6_space_gate_v1.job_inputs','INSERT')"
        Test-RoleChange 'REVOKE UPDATE(revision) ON cp6_platform_admin_guard_v1.root FROM cp6_dev_runtime' 'GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO cp6_dev_runtime' "NOT has_column_privilege('cp6_dev_runtime','cp6_platform_admin_guard_v1.root','revision','UPDATE')"
        Test-RoleChange 'GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO cp6_dev_backup' 'REVOKE UPDATE(revision) ON cp6_platform_admin_guard_v1.root FROM cp6_dev_backup' "has_column_privilege('cp6_dev_backup','cp6_platform_admin_guard_v1.root','revision','UPDATE')"
        Test-RoleChange 'REVOKE SELECT ON cp6_platform_admin_guard_v1.root FROM cp6_dev_migrator' 'GRANT SELECT ON cp6_platform_admin_guard_v1.root TO cp6_dev_migrator' "NOT has_table_privilege('cp6_dev_migrator','cp6_platform_admin_guard_v1.root','SELECT')"
        Test-RoleChange 'REVOKE EXECUTE ON FUNCTION cp6_platform_admin_guard_v1.acquire() FROM cp6_dev_runtime' 'GRANT EXECUTE ON FUNCTION cp6_platform_admin_guard_v1.acquire() TO cp6_dev_runtime' "NOT has_function_privilege('cp6_dev_runtime','cp6_platform_admin_guard_v1.acquire()','EXECUTE')"
        Test-RoleChange 'GRANT SELECT ON cp6_platform_admin_guard_v1.root TO cp6_dev_runtime WITH GRANT OPTION' 'REVOKE GRANT OPTION FOR SELECT ON cp6_platform_admin_guard_v1.root FROM cp6_dev_runtime' "has_table_privilege('cp6_dev_runtime','cp6_platform_admin_guard_v1.root','SELECT WITH GRANT OPTION')"
        $first = @(Get-ChildItem -LiteralPath $manifest -File -Filter '*.jsonl')
        Assert-Test ($first.Count -eq 1) '拒绝未新增清单'
        $hash = (Get-FileHash -LiteralPath $first[0].FullName).Hash
        $global:DevFailHealth = $true
        Test-BlockedRun '重发新增对象后健康失败' '503' @{}
        $global:DevFailHealth = $false
        Assert-VerifiedBackup
        $pending = Get-ChildItem $manifest -Filter '*.pending.json' | Sort-Object Name | Select-Object -Last 1
        $record = Get-Content -LiteralPath $pending.FullName -Raw | ConvertFrom-Json
        Assert-Test ($record.SuccessNumber -eq 1 -and $record.SuccessDigest -ceq $hash -and $record.Run -ceq '123' -and
            $record.Attempt -ceq '2' -and $record.GitSha -ceq $env:CP6_GIT_SHA -and $record.ApiImage -ceq $deploy.ApiImage -and
            $record.WebImage -ceq $deploy.WebImage -and $record.MigrationDigest -cmatch '^[0-9A-F]{64}$' -and
            $record.RoleDigest -cne $hash -and !(Test-Path "$($deploy.EvidenceDirectory)/role-success.json")) '待验收绑定制品和上一份成功清单'
        Set-Attempt 3
        # 只在隔离副本注入损坏，保留真实演练生成的原件。跳接时连文件摘要一起重算。
        function Test-BrokenHistory([string]$Fault) {
            $copy = Join-Path $root "$Fault/cp6-dev-pg"
            foreach ($folder in 'role-manifests','deployment-records') {
                $source = Get-Item -LiteralPath (Join-Path $deploy.DevBackupRoot $folder)
                $target = [IO.DirectoryInfo]::new((Join-Path $copy $folder))
                [IO.FileSystemAclExtensions]::Create($target,[IO.FileSystemAclExtensions]::GetAccessControl($source))
                foreach ($file in $source.EnumerateFiles()) {
                    if ($Fault -eq '丢失成功末份' -and $file.Name -clike '0000000003-*.jsonl') { continue }
                    if ($Fault -eq '待验收未写成' -and $file.Name.StartsWith($pending.Name.Substring(0,10))) { continue }
                    if ($Fault -eq '待验收损坏' -and $file.Name -ceq $pending.Name) {
                        [IO.File]::WriteAllText((Join-Path $target.FullName $file.Name),'{}')
                    } elseif ($Fault -eq '待验收跳接' -and $file.Name.StartsWith($pending.Name.Substring(0,10))) {
                        $changed = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
                        $changed.SuccessNumber = 0
                        $bytes = [Text.Encoding]::UTF8.GetBytes(($changed | ConvertTo-Json -Compress))
                        $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
                        [IO.File]::WriteAllBytes((Join-Path $target.FullName ($file.Name -creplace '[A-F0-9]{64}',$digest)),$bytes)
                    } else { $file.CopyTo((Join-Path $target.FullName $file.Name)) | Out-Null }
                }
            }
            $old = $deploy.DevBackupRoot
            $deploy.DevBackupRoot = $copy
            try { Test-BlockedRun $Fault '损坏|跳接|中断|缺失|未完成' @{} -BeforeBackup }
            finally { $deploy.DevBackupRoot = $old }
        }
        foreach ($fault in '待验收损坏','待验收跳接','待验收未写成') { Test-BrokenHistory $fault }
        Test-RoleChange 'GRANT UPDATE ON SEQUENCE public."NewSequence" TO cp6_dev_runtime' 'REVOKE UPDATE ON SEQUENCE public."NewSequence" FROM cp6_dev_runtime' 'has_sequence_privilege(''cp6_dev_runtime'',''public."NewSequence"'',''UPDATE'')'
        & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy | Out-Null
        Assert-VerifiedBackup
        Assert-Test (!(Test-Path "$($deploy.EvidenceDirectory)/role-success.json") -and
            (Get-Cp6DevRoleHistory $deploy.DevBackupRoot).Count -eq 2) '成功副本写入被拒，仍从本机读回第二份成功登记'
        Set-Attempt 4
        & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy | Out-Null
        Assert-VerifiedBackup
        Assert-RoleCopy 3 Success
        Assert-Test ((Read-TestDb 'SELECT (SELECT count(*) FROM public."Sys_Users"), (SELECT count(*) FROM public."Sys_Tenants")') -ceq '1|1') '重发后管理员和租户各一份'
        $files = @(Get-ChildItem -LiteralPath $manifest -File -Filter '*.jsonl' | Sort-Object Name)
        Assert-Test ($files.Count -eq 3 -and $global:DevMigrationCount -eq 4 -and
            (Get-FileHash -LiteralPath $files[0].FullName).Hash -ceq $hash -and
            (Get-FileHash -LiteralPath $files[1].FullName).Hash -cne $hash -and
            (Get-FileHash -LiteralPath $files[2].FullName).Hash -ceq (Get-FileHash -LiteralPath $files[1].FullName).Hash
        ) '迁移新增表和序列后再次重发成功，原件未覆盖'
        $tip = Get-Content -LiteralPath "$($deploy.EvidenceDirectory)/role-success.json" -Raw | ConvertFrom-Json
        Assert-Test ($tip.SuccessNumber -eq 3 -and $tip.SuccessDigest -ceq (Get-FileHash $files[-1].FullName).Hash) '部署证据保存末份序号和摘要'
        Set-Attempt 5
        Test-BrokenHistory '丢失成功末份'
        $history = Get-Cp6DevRoleHistory -BackupRoot $deploy.DevBackupRoot
        $new = Get-Cp6DevRoleManifest -ContainerId $container
        $obsolete = $history.PSObject.Copy()
        $obsolete.Count--
        $blocked = $false
        try { Save-Cp6DevRoleManifest $container $deploy.DevBackupRoot $obsolete $new }
        catch { $blocked = $_.Exception.Message -match '漂移' }
        Assert-Test ($blocked -and @(Get-ChildItem -LiteralPath $manifest -File -Filter '*.jsonl').Count -eq 3) '旧轮次不能追加清单'
        $broken = Join-Path $manifest ('0000000004-' + ('A' * 64) + '.jsonl')
        '中断残件' | Out-File -LiteralPath $broken -NoClobber
        $blocked = $false
        try { Get-Cp6DevRoleHistory -BackupRoot $deploy.DevBackupRoot | Out-Null }
        catch { $blocked = $_.Exception.Message -match '损坏' }
        Assert-Test $blocked '末份清单损坏不得回退到旧基线'
        return
    }
    if ($Scenario -in 'All','Failure') {
        # 无历史清单的空库必须走显式首次，在本轮初始化后让真实 pg_dump 拒绝 SET ROLE。
        & $pg { $script:Fault = 'pg_dump' }
        $global:DevFault = '首次'
        $blocked = $false
        try { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy -FirstDevDatabase | Out-Null }
        catch {
            if (!$_.Exception.Message.Contains('pg_dump 失败')) { throw }
            $blocked = $true
        }
        Assert-Test ($blocked -and $global:DevComposeCalls.Count -eq 2 -and
            !($global:DevComposeCalls -match 'stop|db-init') -and !(Test-Path "$($deploy.EvidenceDirectory)/database-backup.json") -and
            !(Test-Path "$($deploy.DevBackupRoot)/role-manifests") -and
            (Read-TestDb "SELECT count(*) FROM pg_tables WHERE schemaname='public'") -eq '0') '真实备份失败阻断停机和迁移，不建立清单'
        & $pg { $script:Fault = '' }
    } else {
        Initialize-Cp6DevRoles -ContainerId $container -First -BackupRoot $deploy.DevBackupRoot
    }
    if ($Scenario -in 'All','Drift') {
        Read-TestDb 'CREATE TABLE public.drift_probe(id int)' cp6_dev_migrator | Out-Null
        $bad = 0
        foreach ($grant in 'UPDATE ON public.drift_probe TO cp6_dev_backup',
                           'UPDATE(id) ON public.drift_probe TO cp6_dev_backup',
                           'CREATE ON SCHEMA public TO cp6_dev_runtime',
                           'CREATE ON SCHEMA public TO PUBLIC',
                           'TEMP ON DATABASE cp6_dev_pg TO cp6_dev_runtime') {
            Read-TestDb "GRANT $grant" | Out-Null
            $rejected = $false
            try { Initialize-Cp6DevRoles -ContainerId $container -BackupRoot $deploy.DevBackupRoot } catch { $rejected = $_.Exception.Message -match '漂移' }
            $unchanged = Read-TestDb "SELECT has_any_column_privilege('cp6_dev_backup','public.drift_probe','UPDATE') OR has_schema_privilege('cp6_dev_runtime','public','CREATE') OR has_database_privilege('cp6_dev_runtime',current_database(),'TEMP')"
            if (!$rejected -or $unchanged -ne 't') { $bad++; Write-Host "失败 漂移被放行或自动改写 $grant" }
            else { Write-Host "通过 拒绝并保留漂移 $grant" }
            Read-TestDb ("REVOKE " + $grant.Replace(' TO ',' FROM ')) | Out-Null
        }
        foreach ($change in @(
            @('ALTER TABLE public.drift_probe OWNER TO cp6_dev_backup','ALTER TABLE public.drift_probe OWNER TO cp6_dev_migrator'),
            @('REVOKE UPDATE ON public.drift_probe FROM cp6_dev_migrator','GRANT UPDATE ON public.drift_probe TO cp6_dev_migrator')
        )) {
            Read-TestDb $change[0] | Out-Null
            $rejected = $false
            try { Assert-Cp6DevRoles -ContainerId $container } catch { $rejected = $_.Exception.Message -match '漂移' }
            Assert-Test $rejected "拒绝漂移 $($change[0])"
            Read-TestDb $change[1] | Out-Null
        }
        Read-TestDb 'DROP TABLE public.drift_probe' cp6_dev_migrator | Out-Null
        Assert-Test (!$bad) '复用前识别角色漂移'
    }
    if ($Scenario -in 'All','Failure') {
        & $pg { $script:Fault = 'pg_restore' }
        $blocked = $false
        try { Test-Backup 'fault' } catch {
            if (!$_.Exception.Message.Contains('pg_restore 失败')) { throw }
            $blocked = $true
        }
        Assert-Test ($blocked -and !(Test-Path "$root/cp6-dev-evidence/run-123/attempt-2/database-backup.json") -and
            (Read-TestDb "SELECT count(*) FROM pg_database WHERE datname LIKE 'cp6_verify_%'") -eq '0') '恢复失败不留临时库和成功回执'
        & $pg { $script:Fault = '' }
        Test-Backup 'empty'
    }
    if ($Scenario -eq 'All') {
        $ready = & "$PSScriptRoot/Wait-Cp6DevBackupReadiness.ps1" -ContainerId $container -PollIntervalSeconds 1 -MaxWaitSeconds 10 -BackupRoot $deploy.DevBackupRoot -EvidencePath "$root/cp6-dev-evidence/run-123/attempt-3/backup-readiness.json"
        Assert-Test ($ready.samples.Count -ge 3 -and $ready.status -eq 'passed') '三次独立备份登录'
        Invoke-TestInit -Provider SqlServer
    }
    if ($Scenario -in 'All','Backup') {
        Invoke-TestInit
        Grant-Cp6DevRuntime -ContainerId $container
        $seedSql = @'
SELECT (SELECT count(*) FROM public."Sys_Users"),
       (SELECT count(*) FROM public."Sys_Tenants"),
       (SELECT count(*) FROM public."__EFMigrationsHistory"),
       (SELECT count(*) FROM public."__EFMigrationsHistory_Space"),
       (SELECT count(*) FROM public."__EFMigrationsHistory_IdentityPriority"),
       (SELECT count(*) FROM public."__EFMigrationsHistory_ErpIntegration");
'@
        $seed = Read-TestDb $seedSql cp6_dev_runtime
        Assert-Test ($seed -match '^1\|1\|[1-9]\d*\|[1-9]\d*\|[1-9]\d*\|[1-9]\d*$') "首轮管理员、租户及四套迁移 $seed"
        $original = Read-TestDb 'SELECT md5(string_agg(md5(row_to_json(u)::text), $$,$$ ORDER BY "Id")) FROM public."Sys_Users" u'
        Initialize-Cp6DevRoles -ContainerId $container -BackupRoot $deploy.DevBackupRoot
        Invoke-TestInit
        Grant-Cp6DevRuntime -ContainerId $container
        Assert-Test ((Read-TestDb $seedSql cp6_dev_runtime) -ceq $seed -and
            (Read-TestDb 'SELECT md5(string_agg(md5(row_to_json(u)::text), $$,$$ ORDER BY "Id")) FROM public."Sys_Users" u') -ceq $original) '重复初始化未重复写入种子和迁移'
        foreach ($command in 'CREATE TABLE public.forbidden(id int)','CREATE SCHEMA forbidden','CREATE TEMP TABLE forbidden(id int)') {
            $rejected = $false
            try { Read-TestDb $command cp6_dev_runtime | Out-Null } catch { $rejected = $_.Exception.Message.Contains('42501') }
            Assert-Test $rejected "运行身份拒绝 $command"
        }
        $access = Read-TestDb @'
BEGIN;
SELECT cp6_authentication_v1.acquire();
SELECT 1 FROM public."Sys_Users" WHERE "Enable" LIMIT 1;
SELECT count(*) FROM cp6_space_gate_v1.job_inputs;
ROLLBACK;
'@ cp6_dev_runtime
        Assert-Test ($access -match '1') '普通登录可进入认证锁、身份表和空间输入表'
        $roles = Read-TestDb @'
SELECT count(*)=3 AND bool_and(rolbypassrls=(rolname='cp6_dev_backup') AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole)
FROM pg_roles WHERE rolname IN ('cp6_dev_migrator','cp6_dev_runtime','cp6_dev_backup');
'@
        Assert-Test ($roles -ceq 't') '只有备份身份可读取行级安全保护的完整数据，三者都不是超级用户'
        $denied = $false
        try { Read-TestDb 'DELETE FROM public."Sys_Users" WHERE false' cp6_dev_backup | Out-Null }
        catch { $denied = $_.Exception.Message.Contains('42501') }
        Assert-Test $denied '备份身份禁止写业务表'
        Test-Backup 'seeded'
    }
    if ($Scenario -in 'All','Forward') {
        # 第二个空库先应用真实 Core 迁移到上一版，再交给同一宿主补齐其余迁移。
        Read-TestDb 'CREATE DATABASE cp6_previous OWNER cp6_dev_migrator' postgres postgres | Out-Null
        $bin = Split-Path $api -Parent
        $framework = Get-ChildItem (Join-Path (Split-Path (Get-Command dotnet.exe).Source) 'shared/Microsoft.AspNetCore.App/10.*') -Directory |
            Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
        foreach ($library in 'DependencyInjection.Abstractions','DependencyInjection','Logging.Abstractions','Logging',
            'Caching.Abstractions','Caching.Memory','Options','Primitives','Configuration.Abstractions') {
            [Reflection.Assembly]::LoadFrom((Join-Path $framework.FullName "Microsoft.Extensions.$library.dll")) | Out-Null
        }
        foreach ($file in 'Microsoft.EntityFrameworkCore','Microsoft.EntityFrameworkCore.Relational','CP6.Core','CP6.Persistence.PostgreSql') {
            [Reflection.Assembly]::LoadFrom((Join-Path $bin "$file.dll")) | Out-Null
        }
        $options = [Microsoft.EntityFrameworkCore.DbContextOptionsBuilder[CP6.Core.EFDbContext.CP6Context]]::new()
        $database = [CP6.Core.Persistence.DatabaseOptions]::new([CP6.Core.Persistence.DatabaseProvider]::PostgreSql)
        $old = [Data.Common.DbConnectionStringBuilder]::new()
        $old.set_ConnectionString((New-Cp6DevConnection -Account cp6_dev_migrator -Value $env:CP6_DB_MIGRATOR_PASSWORD))
        $old['Host'] = '127.0.0.1'
        $old['Port'] = [string]$Port
        $old['Database'] = 'cp6_previous'
        [CP6.Core.Persistence.DatabaseContextOptions]::Configure($options, $database, $old.ConnectionString,
            'CP6.Persistence.PostgreSql','__EFMigrationsHistory','public') | Out-Null
        $context = [CP6.Core.EFDbContext.CP6Context]::new($options.Options,$null,$null,$null)
        try {
            $migrations = @([Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions]::GetMigrations($context.Database))
            [Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions]::Migrate($context.Database, $migrations[-2])
        } finally { $context.Dispose() }
        $history = 'SELECT count(*) FROM public."__EFMigrationsHistory"'
        $before = Read-TestDb $history postgres cp6_previous
        Assert-Test ([int]$before -eq $migrations.Count - 1) '旧版本迁移水位'
        $check = 'SELECT md5(string_agg("MigrationId" || "ProductVersion", $$,$$ ORDER BY "MigrationId")) FROM public."__EFMigrationsHistory" WHERE "MigrationId" <= ' + "'$($migrations[-2])'"
        $previous = Read-TestDb $check postgres cp6_previous
        Invoke-TestInit cp6_previous
        Assert-Test ((Read-TestDb $history postgres cp6_previous) -eq $migrations.Count -and
            (Read-TestDb $check postgres cp6_previous) -ceq $previous) "第二版从 $($migrations[-2]) 前滚至 $($migrations[-1])，原历史未变"
    }
}
finally {
    try { Stop-TestApi } finally {
        if ($started) {
            & $pgCtl stop -w -m fast -D $data | Out-Null
            if ($LASTEXITCODE) { throw '演练集群停止失败。' }
            Write-Host '本轮临时集群已停止。'
        }
    }
}
