#requires -Version 7.2
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function New-Cp6DevConnection {
    param([ValidateSet('cp6_dev_migrator','cp6_dev_runtime')][string]$Account,
          [Parameter(Mandatory)][string]$Value)
    $builder = [Data.Common.DbConnectionStringBuilder]::new()
    $builder['Host'] = 'postgres'
    $builder['Port'] = '5432'
    $builder['Database'] = 'cp6_dev_pg'
    $builder['Username'] = $Account
    $builder['Password'] = $Value
    $builder['Search Path'] = 'public'
    return $builder.ConnectionString
}

function Assert-Cp6DevContainer {
    param([Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ContainerId)
    $format = '{{.State.Running}}|{{index .Config.Labels "com.docker.compose.project"}}|{{index .Config.Labels "com.docker.compose.service"}}|{{.Config.Image}}|{{.Image}}|{{range .Mounts}}{{if eq .Destination "/var/lib/postgresql"}}{{.Name}}{{end}}{{end}}'
    $actual = & docker inspect --format $format $ContainerId 2>$null
    if ($LASTEXITCODE -ne 0 -or $actual -cnotmatch '^true\|cp6-dev\|postgres\|postgres:18\.7\|(sha256:[a-f0-9]{64})\|cp6-dev_pg-data$') {
        throw 'DEV PostgreSQL 容器、项目、卷或镜像不符。'
    }
    $running = $Matches[1]
    $expected = & docker image inspect --format '{{.Id}}' postgres:18.7 2>$null
    if ($LASTEXITCODE -ne 0 -or $expected -cne $running) { throw 'DEV PostgreSQL 镜像身份不符。' }
}

function New-Cp6PgProcess($ContainerId, $Tool, $Variables) {
    $info = [Diagnostics.ProcessStartInfo]::new('docker')
    foreach ($arg in 'exec','-i','--user','postgres') { $info.ArgumentList.Add($arg) }
    # 仅传变量名。值限制在本次子进程内，不在命令行、文件或日志里展开。
    foreach ($key in $Variables.Keys) {
        $info.Environment[$key] = $Variables[$key]
        $info.ArgumentList.Add('--env')
        $info.ArgumentList.Add($key)
    }
    $info.ArgumentList.Add($ContainerId)
    $info.ArgumentList.Add($Tool)
    return $info
}

function Invoke-Cp6PgTool {
    param(
        [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ContainerId,
        [ValidateSet('postgres','cp6_dev_migrator','cp6_dev_backup','cp6_dev_runtime')][string]$Account = 'postgres',
        [string]$Database = 'cp6_dev_pg',
        [ValidateSet('psql','pg_dump','pg_restore')][string]$Tool = 'psql',
        [string[]]$Options = @(), [string]$Sql, [string]$ReadFile, [string]$WriteFile,
        [hashtable]$Variables = @{}, [switch]$Probe
    )
    $Variables.PGCONNECT_TIMEOUT = '5'
    $Variables.PGCLIENTENCODING = 'UTF8'
    if ($Probe) { $Variables.PGOPTIONS = '-c statement_timeout=5000' }
    if ($Account -ne 'postgres') {
        $Variables.PGPASSWORD = switch ($Account) {
            cp6_dev_backup { $env:CP6_DEV_DB_BACKUP_PASSWORD }
            cp6_dev_runtime { $env:CP6_DB_RUNTIME_PASSWORD }
            cp6_dev_migrator { $env:CP6_DB_MIGRATOR_PASSWORD }
        }
        if ([string]::IsNullOrWhiteSpace($Variables.PGPASSWORD)) { throw '缺少 DEV PostgreSQL 登录配置。' }
        $Options += @('--host','127.0.0.1')
    }
    if ($Tool -eq 'psql') { $Options += @('-X','-qAt','-v','ON_ERROR_STOP=1','-v','VERBOSITY=verbose') }
    $info = New-Cp6PgProcess $ContainerId $Tool $Variables
    foreach ($arg in @('--no-password','--username',$Account,'--dbname',$Database) + $Options) {
        $info.ArgumentList.Add($arg)
    }
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $info.RedirectStandardOutput = $info.RedirectStandardError = $true
    $info.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $info.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $file = $null
    $process = $null
    try {
        if ($WriteFile) { $file = [IO.File]::Open($WriteFile,'CreateNew','Write','None') }
        if ($ReadFile) { $file = [IO.File]::Open($ReadFile,'Open','Read','Read') }
        $process = [Diagnostics.Process]::Start($info)
        $errors = $process.StandardError.ReadToEndAsync()
        if ($WriteFile) { $output = $process.StandardOutput.BaseStream.CopyToAsync($file) }
        else { $output = $process.StandardOutput.ReadToEndAsync() }
        if ($ReadFile) { $file.CopyTo($process.StandardInput.BaseStream) }
        elseif ($Sql) { $process.StandardInput.WriteLine($Sql) }
        $process.StandardInput.Close()
        $process.WaitForExit()
        $output.GetAwaiter().GetResult() | Out-Null
        if ($process.ExitCode) {
            $state = [regex]::Match($errors.Result,'(?m)(?:ERROR|FATAL):\s+([0-9A-Z]{5}):').Groups[1].Value
            $suffix = if ($state) { "，SQLSTATE $state" } else { '' }
            throw "DEV PostgreSQL $Tool 失败，退出码 $($process.ExitCode)$suffix。"
        }
        if (!$WriteFile) { return $output.Result.Trim() }
    }
    finally {
        if ($file) { $file.Dispose() }
        if ($process) { $process.Dispose() }
    }
}

function Initialize-Cp6DevRoles {
    param([Parameter(Mandatory)][string]$ContainerId)
    $inputs = @{
        DEV_MIGRATOR = $env:CP6_DB_MIGRATOR_PASSWORD
        DEV_RUNTIME = $env:CP6_DB_RUNTIME_PASSWORD
        DEV_BACKUP = $env:CP6_DEV_DB_BACKUP_PASSWORD
    }
    foreach ($value in $inputs.Values) {
        if ([string]::IsNullOrWhiteSpace($value) -or $value -match '[\r\n]|\$\([^)]+\)') { throw 'DEV 数据库配置缺失或无效。' }
    }
    if (($inputs.Values | Sort-Object -Unique -CaseSensitive).Count -ne 3) { throw 'DEV 三个数据库登录必须相互独立。' }
    $sql = @'
\getenv migrator DEV_MIGRATOR
\getenv runtime DEV_RUNTIME
\getenv backup DEV_BACKUP
BEGIN;
SET LOCAL log_statement = 'none';
SET LOCAL log_min_error_statement = 'panic';
SET LOCAL password_encryption = 'scram-sha-256';
DO $check$
BEGIN
  IF current_database() <> 'cp6_dev_pg' OR current_setting('server_version_num')::int / 10000 <> 18 THEN
    RAISE EXCEPTION 'DEV PostgreSQL 目标不匹配';
  END IF;
  IF inet_client_addr() IS NULL THEN ALTER ROLE postgres PASSWORD NULL; END IF;
END $check$;
SELECT format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION %s PASSWORD %L',
              name, CASE WHEN name='cp6_dev_backup' THEN 'BYPASSRLS' ELSE 'NOBYPASSRLS' END, value)
FROM (VALUES ('cp6_dev_migrator', :'migrator'), ('cp6_dev_runtime', :'runtime'), ('cp6_dev_backup', :'backup')) AS roles(name,value)
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = name)
\gexec
DO $check$
BEGIN
  IF EXISTS (SELECT FROM pg_roles WHERE rolname IN ('cp6_dev_migrator','cp6_dev_runtime','cp6_dev_backup')
     AND (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR NOT rolcanlogin
       OR rolbypassrls <> (rolname='cp6_dev_backup')))
     OR EXISTS (SELECT FROM pg_auth_members m JOIN pg_roles r ON r.oid=m.member
       WHERE r.rolname IN ('cp6_dev_migrator','cp6_dev_runtime','cp6_dev_backup')
       AND NOT (r.rolname='cp6_dev_backup' AND m.roleid='pg_read_all_data'::regrole)) THEN
    RAISE EXCEPTION 'DEV 数据库角色权限漂移';
  END IF;
END $check$;
ALTER DATABASE cp6_dev_pg OWNER TO cp6_dev_migrator;
REVOKE ALL ON DATABASE cp6_dev_pg FROM PUBLIC, cp6_dev_runtime, cp6_dev_backup;
GRANT CONNECT ON DATABASE cp6_dev_pg TO cp6_dev_runtime, cp6_dev_backup;
REVOKE CREATE ON SCHEMA public FROM PUBLIC, cp6_dev_runtime, cp6_dev_backup;
GRANT USAGE ON SCHEMA public TO cp6_dev_runtime;
-- pg_dump 必须完整读取启用行级安全的表。只有独立集群的只读备份登录可跨行策略。
GRANT pg_read_all_data TO cp6_dev_backup;
-- 迁移按原表的直接授权派生各模块权限，必须在首次建表前登记。
ALTER DEFAULT PRIVILEGES FOR ROLE cp6_dev_migrator IN SCHEMA public
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cp6_dev_runtime;
ALTER DEFAULT PRIVILEGES FOR ROLE cp6_dev_migrator IN SCHEMA public
  GRANT USAGE, SELECT ON SEQUENCES TO cp6_dev_runtime;
COMMIT;
'@
    Invoke-Cp6PgTool -ContainerId $ContainerId -Variables $inputs -Sql $sql | Out-Null
    foreach ($account in 'cp6_dev_migrator','cp6_dev_runtime') {
        $identity = Invoke-Cp6PgTool -ContainerId $ContainerId -Account $account -Probe -Sql 'SELECT current_user'
        if ($identity -cne $account) { throw 'DEV PostgreSQL 实际登录身份不符。' }
    }
}

function Grant-Cp6DevRuntime {
    param([Parameter(Mandatory)][string]$ContainerId)
    $sql = @'
BEGIN;
REVOKE INSERT, UPDATE, DELETE ON public."__EFMigrationsHistory", public."__EFMigrationsHistory_Space",
  public."__EFMigrationsHistory_IdentityPriority", public."__EFMigrationsHistory_ErpIntegration" FROM cp6_dev_runtime;
GRANT USAGE ON SCHEMA cp6_authentication_v1, cp6_platform_admin_guard_v1 TO cp6_dev_runtime;
GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(), cp6_platform_admin_guard_v1.acquire() TO cp6_dev_runtime;
GRANT SELECT, UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO cp6_dev_runtime;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA cp6_authentication_v1 TO cp6_dev_runtime;
COMMIT;
'@
    Invoke-Cp6PgTool -ContainerId $ContainerId -Account cp6_dev_migrator -Sql $sql | Out-Null
    $check = @'
SELECT current_user = 'cp6_dev_runtime'
   AND NOT has_database_privilege(current_database(),'CREATE,TEMP')
   AND NOT EXISTS (SELECT FROM pg_namespace WHERE has_schema_privilege(oid,'CREATE'))
   AND has_table_privilege('public."Sys_Users"','SELECT')
   AND has_function_privilege('cp6_authentication_v1.acquire()','EXECUTE')
   AND has_function_privilege('cp6_platform_admin_guard_v1.acquire()','EXECUTE')
   AND has_column_privilege('cp6_platform_admin_guard_v1.root','revision','UPDATE')
   AND has_table_privilege('cp6_space_gate_v1.job_inputs','SELECT')
   AND NOT has_table_privilege('public."__EFMigrationsHistory"','INSERT,UPDATE,DELETE');
'@
    if ((Invoke-Cp6PgTool -ContainerId $ContainerId -Account cp6_dev_runtime -Probe -Sql $check) -cne 't') {
        throw 'DEV 运行身份的读权或建表限制不符合约定。'
    }
}

Export-ModuleMember -Function New-Cp6DevConnection,Assert-Cp6DevContainer,Invoke-Cp6PgTool,Initialize-Cp6DevRoles,Grant-Cp6DevRuntime
