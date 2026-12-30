# 本机隔离演练。只替换 Docker 进程入口，PostgreSQL 客户端、数据库和 DatabaseInit 均实际执行。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('All','Forward','Backup','Failure')][string]$Scenario = 'All',
    [ValidateRange(55850,55899)][int]$Port = 55850,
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
$global:DevComposeCalls = [Collections.Generic.List[string]]::new()
function global:docker {
    if ($args[0] -eq 'info') { $global:LASTEXITCODE = 0; return }
    if ($args[0] -eq 'compose') {
        $global:DevComposeCalls.Add($args -join ' ')
        $global:LASTEXITCODE = 0
        if ($args -contains 'ps') { return 'a' * 64 }
        if ($args[-1] -eq 'postgres') { return }
        throw '备份失败后仍调用了后续编排。'
    }
    if ($args[0] -eq 'inspect' -and $args[-1] -ceq ('a' * 64)) {
        $global:LASTEXITCODE = 0
        return "true|cp6-dev|postgres|postgres:18.7|sha256:$('b' * 64)|cp6-dev_pg-data"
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
    function script:New-Cp6PgProcess($ContainerId, $Tool, $Variables) {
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
function Invoke-TestInit([string]$Database = 'cp6_dev_pg', [string]$Provider = 'PostgreSql') {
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
    $builder['Host'] = '127.0.0.1'
    $builder['Port'] = [string]$Port
    $builder['Database'] = $Database
    $info.Environment['ConnectionStrings__DefaultConnection'] = $builder.ConnectionString
    $info.Environment['Database__Provider'] = $Provider
    $info.Environment['Startup__Mode'] = 'DatabaseInit'
    $info.Environment['Startup__SkipDatabaseInitialization'] = 'false'
    $info.Environment['Startup__SkipHostedServices'] = 'true'
    $info.Environment['ASPNETCORE_ENVIRONMENT'] = 'Docker'
    $info.Environment['JWT__Secret'] = $env:CP6_JWT_SECRET
    $info.Environment['JWT__Issuer'] = 'cp6-lab-test'
    $info.Environment['JWT__Audience'] = 'cp6-lab-test'
    $info.Environment['CrmOidc__Enabled'] = 'false'
    $info.Environment['Space__Files__RootPath'] = Join-Path $run 'files'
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
function Test-Backup([string]$Name) {
    $proof = Join-Path $root "$Name.json"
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
    Initialize-Cp6DevRoles -ContainerId $container
    if ($Scenario -in 'All','Failure') {
        # 以实际 pg_dump 拒绝 SET ROLE，验证完整编排停在停机和迁移之前。
        & $pg { $script:Fault = 'pg_dump' }
        $blocked = $false
        $deploy = @{
            Environment = 'dev'; Action = 'Deploy'; EvidenceDirectory = $root
            DevBackupRoot = Join-Path $root 'cp6-dev-pg'
            ApiImage = 'sha256:' + ('1' * 64); WebImage = 'sha256:' + ('2' * 64)
        }
        try { & "$PSScriptRoot/Invoke-Cp6LabEnvironment.ps1" @deploy | Out-Null }
        catch {
            if (!$_.Exception.Message.Contains('pg_dump 失败')) { throw }
            $blocked = $true
        }
        Assert-Test ($blocked -and $global:DevComposeCalls.Count -eq 2 -and
            !($global:DevComposeCalls -match 'stop|db-init') -and !(Test-Path "$root/database-backup.json") -and
            (Read-TestDb "SELECT count(*) FROM pg_tables WHERE schemaname='public'") -eq '0') '真实备份失败阻断停机和迁移'
        & $pg { $script:Fault = 'pg_restore' }
        $blocked = $false
        try { Test-Backup 'fault' } catch {
            if (!$_.Exception.Message.Contains('pg_restore 失败')) { throw }
            $blocked = $true
        }
        Assert-Test ($blocked -and !(Test-Path "$root/fault.json") -and
            (Read-TestDb "SELECT count(*) FROM pg_database WHERE datname LIKE 'cp6_verify_%'") -eq '0') '恢复失败不留临时库和成功回执'
        & $pg { $script:Fault = '' }
        Test-Backup 'empty'
    }
    if ($Scenario -eq 'All') {
        $ready = & "$PSScriptRoot/Wait-Cp6DevBackupReadiness.ps1" -ContainerId $container -PollIntervalSeconds 1 -MaxWaitSeconds 10 -EvidencePath "$root/ready.json"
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
        Initialize-Cp6DevRoles -ContainerId $container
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
    if ($started) {
        & $pgCtl stop -w -m fast -D $data | Out-Null
        if ($LASTEXITCODE) { throw '演练集群停止失败。' }
        Write-Host '本轮临时集群已停止。'
    }
}
