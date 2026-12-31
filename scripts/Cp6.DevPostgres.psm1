#requires -Version 7.2
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:DevDockerHost = 'npipe:////./pipe/dockerDesktopLinuxEngine'
function Assert-Cp6DevEngine {
    if ($env:DOCKER_HOST -and $env:DOCKER_HOST -cne $script:DevDockerHost) {
        throw [IO.InvalidDataException]::new('Docker 端点与部署代理不符。')
    }
    $engine = @(& docker --host $script:DevDockerHost info --format '{{.OSType}}|{{.ID}}' 2>$null)
    if ($LASTEXITCODE -or $engine.Count -ne 1 -or
        $env:CP6_DEV_DOCKER_ENGINE_ID -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9:-]+$' -or
        $engine[0] -cne "linux|$env:CP6_DEV_DOCKER_ENGINE_ID") {
        throw [IO.InvalidDataException]::new('Docker 引擎身份无法核实或与首份清单不符。')
    }
}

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

function Assert-Cp6DevVolume([string]$OnlyUser) {
    $format = '{{.Name}}|{{.Driver}}|{{if .Options}}{{len .Options}}{{else}}0{{end}}|{{index .Labels "com.docker.compose.project"}}|{{index .Labels "com.docker.compose.volume"}}'
    $metadata = @(& docker --host $script:DevDockerHost volume inspect --format $format cp6-dev_pg-data 2>$null)
    if ($LASTEXITCODE -or $metadata.Count -ne 1 -or $metadata[0] -cne 'cp6-dev_pg-data|local|0|cp6-dev|pg-data') {
        throw 'DEV PostgreSQL 卷归属、驱动或挂载选项不符。'
    }
    $users = @(& docker --host $script:DevDockerHost ps -a --no-trunc --filter 'volume=cp6-dev_pg-data' --format '{{.ID}}' 2>$null)
    if ($LASTEXITCODE -or $users.Count -ne [int][bool]$OnlyUser -or ($OnlyUser -and $users[0] -cne $OnlyUser)) {
        throw 'DEV PostgreSQL 数据卷使用者不符。'
    }
}

function Get-Cp6DevTarget {
    param([switch]$First, [switch]$AllowStopped)
    # 仅请求必要字段，不读取容器环境。清单查询失败不能当作空清单。
    Assert-Cp6DevEngine
    $image = @(& docker --host $script:DevDockerHost image inspect --format '{{.Id}}' postgres:18.7 2>$null)
    if ($LASTEXITCODE -or $image.Count -ne 1 -or $image[0] -cnotmatch '^sha256:[a-f0-9]{64}$') { throw 'DEV PostgreSQL 镜像身份不明。' }
    $ids = @(& docker --host $script:DevDockerHost ps -a --no-trunc --filter 'label=com.docker.compose.project=cp6-dev' --filter 'label=com.docker.compose.service=postgres' --format '{{.ID}}' 2>$null)
    if ($LASTEXITCODE) { throw '无法核对 DEV PostgreSQL 容器清单。' }
    $volumes = @(& docker --host $script:DevDockerHost volume ls --filter 'name=cp6-dev_pg-data' --format '{{.Name}}' 2>$null | Where-Object { $_ -ceq 'cp6-dev_pg-data' })
    if ($LASTEXITCODE) { throw '无法核对 DEV PostgreSQL 数据卷清单。' }
    if ($First) {
        if ($ids.Count -or $volumes.Count) { throw '首次空库要求 DEV PostgreSQL 容器和数据卷均不存在。' }
        return
    }
    if ($ids.Count -ne 1 -or $ids[0] -cnotmatch '^[a-f0-9]{64}$' -or
        $volumes.Count -ne 1 -or $volumes[0] -cne 'cp6-dev_pg-data') { throw 'DEV PostgreSQL 容器或卷缺失、重复或不符，禁止重发。' }
    Assert-Cp6DevVolume -OnlyUser $ids[0]
    $format = '{{.State.Status}}|{{index .Config.Labels "com.docker.compose.project"}}|{{index .Config.Labels "com.docker.compose.service"}}|{{.Config.Image}}|{{.Image}}|{{range .Mounts}}{{.Type}}:{{.Name}}@{{.Destination}}:{{.RW}}{{end}}'
    $actual = @(& docker --host $script:DevDockerHost inspect --format $format $ids[0] 2>$null)
    if ($LASTEXITCODE -or $actual.Count -ne 1 -or
        $actual[0] -cnotmatch '^(running|exited|created)\|cp6-dev\|postgres\|postgres:18\.7\|(sha256:[a-f0-9]{64})\|volume:cp6-dev_pg-data@/var/lib/postgresql:true$' -or
        $Matches[2] -cne $image[0] -or (!$AllowStopped -and $Matches[1] -cne 'running')) {
        throw 'DEV PostgreSQL 容器状态、项目、卷挂载或镜像不符。'
    }
    return $ids[0]
}

function New-Cp6DevVolume {
    param([switch]$First, [Parameter(Mandatory)][string]$BackupRoot)
    if (!$First) { throw '只有显式首次空库才允许创建 DEV 卷。' }
    Get-Cp6DevTarget -First
    Assert-Cp6DevResources -BackupRoot $BackupRoot
    Assert-Cp6DevEngine
    $created = @(& docker --host $script:DevDockerHost volume create --driver local --label 'com.docker.compose.project=cp6-dev' --label 'com.docker.compose.volume=pg-data' cp6-dev_pg-data 2>$null)
    if ($LASTEXITCODE -or $created.Count -ne 1 -or $created[0] -cne 'cp6-dev_pg-data') { throw '首次创建 DEV 数据卷失败，请核查实际状态。' }
    Assert-Cp6DevVolume
}

function Assert-Cp6DevContainer {
    param([Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ContainerId)
    if ((Get-Cp6DevTarget) -cne $ContainerId) { throw 'DEV PostgreSQL 容器编号不符。' }
}

function Assert-Cp6DevDirectory([string]$Path) {
    # 从盘根向下逐级检查，目录尚未建立时也不能跳过已有祖先或悬空链接。
    if ($Path -notmatch '^[A-Za-z]:[\\/]' -or $Path.Substring(2) -match '[:*?]|(^|[\\/])[^\\/]*[. ]([\\/]|$)') {
        throw 'DEV 目录必须是规范的本地绝对路径。'
    }
    $item = [IO.Path]::GetPathRoot($Path)
    foreach ($part in ($Path.Substring($item.Length) -split '[\\/]')) {
        if (!$part) { continue }
        $item = [IO.Path]::Combine($item,$part)
        try { $flags = [IO.File]::GetAttributes($item) }
        catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { break }
        if ($flags -band [IO.FileAttributes]::ReparsePoint) { throw 'DEV 目录不允许重定向。' }
        if (!($flags -band [IO.FileAttributes]::Directory)) { throw 'DEV 目录路径已被文件占用。' }
    }
}

$script:EvidenceNames = 'backup-readiness.json','database-backup.json','deployment-skipped.json','deployment.json','role-pending.json','role-success.json','role-history.json'
function Assert-Cp6DevEvidence {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory,ParameterSetName='File')][string]$Path,
        [Parameter(Mandatory,ParameterSetName='File')][string]$Name,
        [Parameter(Mandatory,ParameterSetName='Folder')][string]$Directory,
        [Parameter(ParameterSetName='Folder')][switch]$NewAttempt
    )
    if (!$env:PIPELINE_WORKSPACE -or $env:BUILD_BUILDID -cnotmatch '^[1-9][0-9]*$' -or
        $env:SYSTEM_STAGEATTEMPT -cnotmatch '^[1-9][0-9]*$') { throw '无法核实 DEV 证据工作区、运行编号或轮次。' }
    $expected = [IO.Path]::Combine($env:PIPELINE_WORKSPACE,'cp6-dev-evidence',"run-$env:BUILD_BUILDID","attempt-$env:SYSTEM_STAGEATTEMPT")
    Assert-Cp6DevDirectory $expected
    if ($PSCmdlet.ParameterSetName -eq 'File') {
        if ($Name -cnotin $script:EvidenceNames -or $Path.Replace('/','\') -cne [IO.Path]::Combine($expected,$Name).Replace('/','\')) {
            throw 'DEV 证据路径或文件名不属于本轮。'
        }
    } elseif ($Directory.Replace('/','\') -cne $expected.Replace('/','\')) { throw 'DEV 证据目录不属于本轮。' }
    if ([IO.Directory]::Exists($expected)) {
        if ($NewAttempt) { throw '本轮 DEV 证据目录已经存在，禁止复用。' }
        foreach ($entry in ([IO.DirectoryInfo]::new($expected)).EnumerateFileSystemInfos()) {
            if ($entry.Name -cnotin $script:EvidenceNames -or $entry.Name -eq $Name -or
                ($entry.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory))) {
                throw 'DEV 证据文件已存在、名称不符或发生重定向。'
            }
        }
    }
}

function Write-Cp6DevEvidence([string]$Path, [string]$Name, $Value) {
    Assert-Cp6DevEvidence -Path $Path -Name $Name
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Value | ConvertTo-Json -Depth 10))
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    Assert-Cp6DevEvidence -Path $Path -Name $Name
    $stream = [IO.File]::Open($Path,'CreateNew','Write','None')
    try { $stream.Write($bytes) } finally { $stream.Dispose() }
}

function Get-Cp6DevMemoryMiB {
    $os = Get-CimInstance Win32_OperatingSystem -Property FreePhysicalMemory
    [math]::Floor($os.FreePhysicalMemory / 1024)
}

function Assert-Cp6DevResources([string]$BackupRoot) {
    Assert-Cp6DevDirectory $BackupRoot
    if ([IO.Path]::GetFileName($BackupRoot) -cne 'cp6-dev-pg' -or $BackupRoot -match '[\\/]CP6_DEV[\\/]') {
        throw '仅允许 DEV 独立备份目录 cp6-dev-pg。'
    }
    if ((Get-Cp6DevMemoryMiB) -lt 2048) { throw 'DEV 宿主可用内存不足 2048 MiB。' }
    $data = $env:CP6_DEV_DOCKER_DATA_PATH
    Assert-Cp6DevDirectory $data
    if (![IO.Directory]::Exists($data) -or $env:CP6_DEV_DUMP_MIB -notmatch '^[1-9][0-9]{0,8}$' -or
        $env:CP6_DEV_RESTORE_MIB -notmatch '^[1-9][0-9]{0,8}$') { throw '请先核实 Docker 数据目录和转储、临时恢复的空间预算。' }
    $backupDrive = [IO.Path]::GetPathRoot($BackupRoot)
    $dataDrive = [IO.Path]::GetPathRoot($data)
    $required = @{}
    $required[$backupDrive] = [long]$env:CP6_DEV_DUMP_MIB * 1MB
    $required[$dataDrive] += [long]$env:CP6_DEV_RESTORE_MIB * 1MB
    foreach ($disk in $required.Keys) {
        $drive = [IO.DriveInfo]::new($disk)
        if (!$drive.IsReady -or $drive.DriveType -ne 'Fixed' -or $drive.AvailableFreeSpace -lt $required[$disk]) {
            throw 'DEV 备份盘或 Docker 数据盘空间不足，禁止启动或连接数据库。'
        }
    }
}

function New-Cp6PgProcess($ContainerId, $Tool, $Variables) {
    Assert-Cp6DevEngine
    $info = [Diagnostics.ProcessStartInfo]::new('docker')
    foreach ($arg in '--host',$script:DevDockerHost,'exec','-i','--user','postgres') { $info.ArgumentList.Add($arg) }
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

function Open-Cp6DevDump([string]$Path) {
    Assert-Cp6DevDirectory ([IO.Path]::GetDirectoryName($Path))
    [IO.File]::Open($Path,'CreateNew','Write','None')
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
    Assert-Cp6DevContainer -ContainerId $ContainerId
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
        if ($WriteFile) { $file = Open-Cp6DevDump $WriteFile }
        if ($ReadFile) { $file = [IO.File]::Open($ReadFile,'Open','Read','Read') }
        $process = [Diagnostics.Process]::Start($info)
        $errors = $process.StandardError.ReadToEndAsync()
        if ($WriteFile) { $output = $process.StandardOutput.BaseStream.CopyToAsync($file) }
        else { $output = $process.StandardOutput.ReadToEndAsync() }
        if ($ReadFile) { $file.CopyTo($process.StandardInput.BaseStream) }
        elseif ($Sql) { $process.StandardInput.WriteLine($Sql) }
        $process.StandardInput.Close()
        # 写盘失败时先观察复制任务，不能等仍在向满管道写入的转储进程退出。
        $output.GetAwaiter().GetResult() | Out-Null
        $process.WaitForExit()
        if ($process.ExitCode) {
            $state = [regex]::Match($errors.Result,'(?m)(?:ERROR|FATAL):\s+([0-9A-Z]{5}):').Groups[1].Value
            $suffix = if ($state) { "，SQLSTATE $state" } else { '' }
            throw "DEV PostgreSQL $Tool 失败，退出码 $($process.ExitCode)$suffix。"
        }
        Assert-Cp6DevEngine
        if (!$WriteFile) { return $output.Result.Trim() }
    }
    finally {
        try {
            if ($process -and !$process.HasExited) {
                $process.Kill($true)
                if (!$process.WaitForExit(5000)) { throw 'DEV PostgreSQL 工具未及时退出，请核查本轮残留。' }
            }
        } finally {
            if ($process) { $process.Dispose() }
            if ($file) { $file.Dispose() }
        }
    }
}

function Assert-Cp6DevRoles {
    param([Parameter(Mandatory)][string]$ContainerId)
    # 只读取有效权限。成员、PUBLIC、按列授权和对象属主都能影响实际写权。
    $check = @'
BEGIN READ ONLY;
SET LOCAL search_path = pg_catalog;
WITH roles AS (
  SELECT * FROM pg_roles WHERE rolname IN ('cp6_dev_migrator','cp6_dev_runtime','cp6_dev_backup')
), objects AS (
  SELECT c.oid, c.relkind, c.relowner, c.relname, n.nspname
    FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
   WHERE n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
     AND c.relkind IN ('r','p','v','m','f','S')
)
SELECT current_database()='cp6_dev_pg' AND current_setting('server_version_num')::int / 10000 = 18
   AND (SELECT count(*) FROM roles)=3
   AND NOT EXISTS (SELECT FROM roles r WHERE rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication
       OR NOT rolinherit OR rolconnlimit <> -1 OR rolvaliduntil IS NOT NULL OR rolconfig IS NOT NULL
       OR EXISTS (SELECT FROM pg_db_role_setting s WHERE s.setrole=r.oid)
       OR NOT rolcanlogin OR rolbypassrls <> (rolname='cp6_dev_backup')
       OR NOT has_database_privilege(r.oid,current_database(),'CONNECT'))
   AND NOT EXISTS (SELECT FROM pg_auth_members m JOIN roles r ON r.oid=m.member
       WHERE NOT (r.rolname='cp6_dev_backup' AND m.roleid='pg_read_all_data'::regrole
                  AND m.inherit_option AND m.set_option AND NOT m.admin_option))
   AND pg_has_role('cp6_dev_backup','pg_read_all_data','USAGE')
   AND (SELECT datdba='cp6_dev_migrator'::regrole FROM pg_database WHERE datname=current_database())
   AND has_database_privilege('cp6_dev_migrator',current_database(),'CREATE')
   AND has_schema_privilege('cp6_dev_migrator','public','CREATE')
   AND NOT EXISTS (SELECT FROM roles r WHERE r.rolname<>'cp6_dev_migrator' AND (
       has_database_privilege(r.oid,current_database(),'CREATE,TEMP')
       OR EXISTS (SELECT FROM pg_namespace n WHERE has_schema_privilege(r.oid,n.oid,'CREATE'))
       OR EXISTS (SELECT FROM pg_shdepend d WHERE d.refclassid='pg_authid'::regclass
                    AND d.refobjid=r.oid AND d.deptype='o')))
   AND NOT EXISTS (SELECT FROM objects o WHERE o.relowner<>'cp6_dev_migrator'::regrole
       OR CASE WHEN o.relkind='S' THEN has_sequence_privilege('cp6_dev_backup',o.oid,'USAGE,UPDATE')
          ELSE has_table_privilege('cp6_dev_backup',o.oid,'INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
            OR has_any_column_privilege('cp6_dev_backup',o.oid,'INSERT,UPDATE,REFERENCES')
            OR has_table_privilege('cp6_dev_runtime',o.oid,'TRUNCATE,TRIGGER,MAINTAIN')
            OR (o.nspname='public' AND o.relname IN ('__EFMigrationsHistory','__EFMigrationsHistory_Space',
                  '__EFMigrationsHistory_IdentityPriority','__EFMigrationsHistory_ErpIntegration')
                AND (has_table_privilege('cp6_dev_runtime',o.oid,'INSERT,UPDATE,DELETE')
                     OR has_any_column_privilege('cp6_dev_runtime',o.oid,'INSERT,UPDATE')))
            OR (o.relkind IN ('r','p') AND NOT (
                has_table_privilege('cp6_dev_migrator',o.oid,'INSERT')
                AND has_table_privilege('cp6_dev_migrator',o.oid,'UPDATE')
                AND has_table_privilege('cp6_dev_migrator',o.oid,'DELETE')))
          END);
COMMIT;
'@
    $valid = Invoke-Cp6PgTool -ContainerId $ContainerId -Probe -Sql $check
    if ($valid -cne 't') { throw 'DEV 数据库角色权限或所有权漂移，请管理员核查。' }
}

function Get-Cp6DevRoleManifest([string]$ContainerId) {
    # 同一只读快照。保留模式、对象、列或重载签名及各角色的有效权限，不读业务行或函数正文。
    # 不以 OID 或数据库区域设置排序。名称用 JSON 转义，避免分隔符、大小写和换行混淆。
    $sql = @'
BEGIN READ ONLY;
SET LOCAL search_path = pg_catalog;
WITH roles AS (
  SELECT rolname, oid FROM pg_roles WHERE rolname IN ('cp6_dev_migrator','cp6_dev_runtime','cp6_dev_backup')
), schemas AS (
  SELECT oid, nspname FROM pg_namespace WHERE nspname !~ '^pg_(temp_|toast)'
), relations AS (
  SELECT c.oid, n.nspname, c.relname, c.relkind FROM pg_class c JOIN schemas n ON n.oid=c.relnamespace
  WHERE c.relkind IN ('r','p','v','m','f','S')
), objects(kind, ns, obj, detail, id, att, rights) AS (
  SELECT 'schema', nspname, NULL::name, NULL::text, oid, NULL::smallint, ARRAY['USAGE','CREATE'] FROM schemas
  UNION ALL
  SELECT 'table', nspname, relname, relkind::text, oid, NULL,
         ARRAY['SELECT','INSERT','UPDATE','DELETE','TRUNCATE','REFERENCES','TRIGGER','MAINTAIN']
    FROM relations WHERE relkind <> 'S'
  UNION ALL
  SELECT 'column', c.nspname, c.relname, a.attname::text, c.oid, a.attnum,
         ARRAY['SELECT','INSERT','UPDATE','REFERENCES']
    FROM relations c JOIN pg_attribute a ON a.attrelid=c.oid
   WHERE c.relkind <> 'S' AND a.attnum>0 AND NOT a.attisdropped
  UNION ALL
  SELECT 'sequence', nspname, relname, NULL, oid, NULL, ARRAY['SELECT','UPDATE','USAGE']
    FROM relations WHERE relkind='S'
  UNION ALL
  SELECT 'function', n.nspname, p.proname, oidvectortypes(p.proargtypes), p.oid, NULL, ARRAY['EXECUTE']
    FROM pg_proc p JOIN schemas n ON n.oid=p.pronamespace
), entries AS (
  SELECT json_build_array(r.rolname,o.kind,o.ns,o.obj,o.detail,ARRAY(
    SELECT priv FROM unnest(o.rights) AS base(right_name)
    CROSS JOIN LATERAL (VALUES (right_name), (right_name || ' WITH GRANT OPTION')) AS options(priv)
    WHERE CASE o.kind
      WHEN 'schema' THEN has_schema_privilege(r.oid,o.id,priv)
      WHEN 'table' THEN has_table_privilege(r.oid,o.id,priv)
      WHEN 'column' THEN has_column_privilege(r.oid,o.id,o.att,priv)
      WHEN 'sequence' THEN has_sequence_privilege(r.oid,o.id,priv)
      WHEN 'function' THEN has_function_privilege(r.oid,o.id,priv)
    END
    ORDER BY priv COLLATE "C"
  ))::text AS entry
  FROM roles r CROSS JOIN objects o
  UNION ALL
  -- 全局范围用 null 表示。先记录条目本身，避免空数组经 aclexplode 展开后与未设置混淆。
  SELECT json_build_array(d.defaclrole::regrole::text,'default-record',n.nspname,d.defaclobjtype,
                          cardinality(d.defaclacl)=0)::text
    FROM pg_default_acl d LEFT JOIN pg_namespace n ON n.oid=d.defaclnamespace
  UNION ALL
  SELECT json_build_array(d.defaclrole::regrole::text,'default',n.nspname,d.defaclobjtype,
                          a.grantor::regrole::text,a.grantee::regrole::text,a.privilege_type,a.is_grantable)::text
    FROM pg_default_acl d LEFT JOIN pg_namespace n ON n.oid=d.defaclnamespace
    CROSS JOIN LATERAL aclexplode(d.defaclacl) a
)
SELECT entry FROM entries ORDER BY entry COLLATE "C";
COMMIT;
'@
    $rows = Invoke-Cp6PgTool -ContainerId $ContainerId -Sql $sql
    if (!$rows) { throw 'DEV 权限清单为空，停止部署。' }
    $bytes = [Text.Encoding]::UTF8.GetBytes($rows.Replace("`r`n","`n") + "`n")
    [pscustomobject]@{ Bytes = $bytes; Digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) }
}

function Get-Cp6DevDigest([string]$Text) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text)))
}

function Get-Cp6DevDatabaseState([string]$ContainerId, [switch]$Empty, [switch]$Complete) {
    # 只用已核准制品的完整提交，不用当前工作树，也不取数据库声称的最新版本作为预期。
    $folders = 'Core','ErpIntegration','IdentityPriority','Space'
    $expected = @{}
    foreach ($folder in $folders) { $expected[$folder] = [Collections.Generic.List[string]]::new() }
    if ($env:CP6_GIT_SHA -cnotmatch '^[0-9a-f]{40}$') { throw '无法核对 DEV 制品源码。' }
    $paths = @(& git -C (Split-Path $PSScriptRoot -Parent) ls-tree -r --name-only $env:CP6_GIT_SHA -- CP6.Persistence.PostgreSql/Migrations)
    if ($LASTEXITCODE) { throw '无法核对 DEV 制品迁移目录。' }
    foreach ($path in $paths) {
        if ($path -cmatch '^CP6.Persistence.PostgreSql/Migrations/([^/]+)/([0-9]{14}_[A-Za-z0-9_]+)\.cs$') {
            $expected[$Matches[1]].Add($Matches[2])
        }
    }
    $sql = @'
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL search_path = pg_catalog;
SET LOCAL timezone = 'UTC';
SELECT 'cp6-dev-state-v1';
'@
    if ($Empty) {
        $sql += @'

SELECT NOT EXISTS (SELECT FROM pg_namespace WHERE nspname NOT LIKE 'pg\_%' AND nspname NOT IN ('public','information_schema'))
   AND NOT EXISTS (SELECT FROM pg_class WHERE relnamespace='public'::regnamespace)
   AND NOT EXISTS (SELECT FROM pg_proc WHERE pronamespace='public'::regnamespace)
   AND NOT EXISTS (SELECT FROM pg_type WHERE typnamespace='public'::regnamespace)
   AND NOT EXISTS (SELECT FROM pg_largeobject_metadata);
'@
    } else {
        foreach ($folder in $folders) {
            $table = if ($folder -ceq 'Core') { '__EFMigrationsHistory' } else { "__EFMigrationsHistory_$folder" }
            $sql += @"

SELECT json_build_array('$folder',"MigrationId","ProductVersion") FROM public."$table" ORDER BY "MigrationId" COLLATE "C";
"@
        }
    }
    $rows = (Invoke-Cp6PgTool -ContainerId $ContainerId -Account cp6_dev_backup -Sql ($sql + "`nCOMMIT;")).Replace("`r`n","`n")
    $lines = $rows.Split("`n")
    if ($lines[0] -cne 'cp6-dev-state-v1') { throw 'DEV 迁移历史核对缺失。' }
    if ($Empty) {
        if ($lines.Count -ne 2 -or $lines[1] -cne 't') { throw '首次目标不是空库。' }
    } else {
        $counts = @{}
        foreach ($line in $lines[1..($lines.Length - 1)]) {
            $entry = ConvertFrom-Json -InputObject $line -NoEnumerate
            $folder = $entry[0]
            $index = [int]$counts[$folder]
            if ($folder -cnotin $folders -or $entry.Count -ne 3 -or !$entry[2] -or
                $index -ge $expected[$folder].Count -or $entry[1] -cne $expected[$folder][$index]) {
                throw 'DEV 迁移历史不是已核准制品的合法前缀。'
            }
            $counts[$folder] = $index + 1
        }
        foreach ($folder in $folders) {
            if (!$counts[$folder] -or ($Complete -and $counts[$folder] -ne $expected[$folder].Count)) {
                throw 'DEV 制品迁移历史不完整。'
            }
        }
    }
    [pscustomobject]@{ MigrationDigest = Get-Cp6DevDigest $rows }
}

function Get-Cp6DevInitialDataDigest([string]$ContainerId) {
    # 只在首次从空库完成 db-init 后、写待验收清单前比较。摘要不进入部署记录。
    $sql = @'
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL search_path = pg_catalog;
SET LOCAL timezone = 'UTC';
SELECT format($query$
  SELECT json_build_array(%L, count(*), encode(sha256(convert_to(coalesce(string_agg(h, '' ORDER BY h COLLATE "C"), ''),'UTF8')),'hex'))
    FROM (SELECT encode(sha256(convert_to(row_to_json(t)::text,'UTF8')),'hex') AS h FROM ONLY %I.%I t) s
$query$,format('%I.%I',n.nspname,c.relname),n.nspname,c.relname)
FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
WHERE c.relkind IN ('r','m') AND n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
ORDER BY n.nspname COLLATE "C", c.relname COLLATE "C"
\gexec
SELECT count(*) FROM pg_largeobject_metadata;
COMMIT;
'@
    $rows = Invoke-Cp6PgTool -ContainerId $ContainerId -Account cp6_dev_backup -Sql $sql
    if (!$rows.StartsWith('[')) { throw 'DEV 首次初始化内容核对缺失。' }
    Get-Cp6DevDigest $rows
}

function Assert-Cp6DevHistoryDirectory([IO.DirectoryInfo]$Directory, [switch]$Create) {
    Assert-Cp6DevDirectory $Directory.FullName
    $allowed = @([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-18','S-1-5-32-544')
    $Directory.Refresh()
    if (!$Directory.Exists) {
        if (!$Create) { return }
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true,$false)
        foreach ($sid in $allowed) {
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                [Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit, ObjectInherit','None','Allow'))
        }
        [IO.FileSystemAclExtensions]::Create($Directory,$acl)
        $Directory.Refresh()
        Assert-Cp6DevDirectory $Directory.FullName
    }
    $acl = [IO.FileSystemAclExtensions]::GetAccessControl($Directory)
    if (!$acl.AreAccessRulesProtected -or $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $allowed -or
        ($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference.Value -notin $allowed })) {
        throw 'DEV 权限清单目录访问控制不符，请管理员核查。'
    }
}

function Get-Cp6DevRecoveryOwner([IO.DirectoryInfo]$Records, [IO.DirectoryInfo]$Manifests) {
    # 另开会话的管理员只查看。首次备份失败时可能仅有部署记录目录。
    $owner = $null
    foreach ($directory in $Records,$Manifests) {
        Assert-Cp6DevDirectory $directory.FullName
        $directory.Refresh()
        if (!$directory.Exists) { continue }
        $acl = Get-Acl -LiteralPath $directory.FullName
        $sid = $acl.GetOwner([Security.Principal.SecurityIdentifier])
        if ($owner -and !$owner.Equals($sid)) { throw 'DEV 部署记录与权限清单目录的所有者不一致。' }
        $owner = $sid
        $allowed = @($owner.Value,'S-1-5-18','S-1-5-32-544')
        if (!$acl.AreAccessRulesProtected -or
            ($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) |
                Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference.Value -notin $allowed })) {
            throw 'DEV 历史目录访问控制不符，请管理员核查。'
        }
    }
    if ($owner) { return $owner.Translate([Security.Principal.NTAccount]).Value }
}

function Read-Cp6DevHistory([string]$BackupRoot, [switch]$VerifyAll) {
    $history = [pscustomobject]@{
        Root=$BackupRoot
        Directory=[IO.DirectoryInfo]::new([IO.Path]::Combine($BackupRoot,'role-manifests'))
        Records=[IO.DirectoryInfo]::new([IO.Path]::Combine($BackupRoot,'deployment-records'))
        Count=0; Digest=''; Approved=$null; Success=$null; Last=$null; Number=0; Head=''
        Summaries=[Collections.Generic.List[object]]::new()
    }
    if ($VerifyAll) {
        $account = Get-Cp6DevRecoveryOwner $history.Records $history.Directory
        $history | Add-Member -NotePropertyName DeploymentAccount -NotePropertyValue $account
    } else {
        Assert-Cp6DevHistoryDirectory $history.Directory
        Assert-Cp6DevHistoryDirectory $history.Records
    }
    # 两个目录交叉核对。即使末份与前一份权限完全相同，也不能静默退回。
    $files = [Collections.Generic.Dictionary[string,IO.FileInfo]]::new([StringComparer]::Ordinal)
    if ($history.Directory.Exists) {
        foreach ($file in $history.Directory.EnumerateFileSystemInfos()) {
            if ($file.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory)) {
                throw 'DEV 权限清单类型或路径异常。'
            }
            $files.Add($file.Name,$file)
        }
    }
    if ($history.Records.Exists) {
        foreach ($file in ($history.Records.EnumerateFileSystemInfos() | Sort-Object Name)) {
            $history.Number++
            if (($file.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory)) -or
                $file.Name -cnotmatch '^([0-9]{10})-([A-F0-9]{64})\.json$' -or [long]$Matches[1] -ne $history.Number -or
                $file.Length -gt 8192) { throw 'DEV 部署记录损坏或跳接。' }
            $hash = $Matches[2]
            $bytes = [IO.File]::ReadAllBytes($file.FullName)
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -cne $hash) { throw 'DEV 部署记录摘要损坏。' }
            $record = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json -NoEnumerate
            if ($VerifyAll) {
                # 禁止数组或数字字符串借助 PowerShell 隐式转换通过比较。
                if ($record -isnot [pscustomobject] -or $record.Number -isnot [long] -or $record.SuccessNumber -isnot [long]) {
                    throw 'DEV 部署记录格式或编号类型不符。'
                }
                foreach ($field in 'Previous','Kind','SuccessDigest','Run','Attempt','GitSha','ContainerId','ApiImage','WebImage','RoleDigest','MigrationDigest') {
                    if ($record.PSObject.Properties[$field]?.Value -isnot [string]) { throw "DEV 部署记录字段 $field 缺失或类型不符。" }
                }
            }
            $prior = $history.Last
            if ($record.Number -ne $history.Number -or $record.Previous -cne $history.Head -or
                $record.SuccessNumber -ne $history.Count -or $record.SuccessDigest -cne $history.Digest -or
                $record.RoleDigest -cnotmatch '^[A-F0-9]{64}$' -or $record.MigrationDigest -cnotmatch '^[A-F0-9]{64}$' -or
                $record.Run -cnotmatch '^[1-9][0-9]*$' -or $record.Attempt -cnotmatch '^[1-9][0-9]*$' -or
                $record.GitSha -cnotmatch '^[a-f0-9]{40}$' -or $record.ContainerId -cnotmatch '^[a-f0-9]{64}$' -or
                $record.ApiImage -cnotmatch '^sha256:[a-f0-9]{64}$' -or $record.WebImage -cnotmatch '^sha256:[a-f0-9]{64}$') {
                throw 'DEV 部署记录损坏或未接续上一份成功清单，禁止跳接。'
            }
            if ($record.Kind -cin 'Pending','Success') {
                foreach ($field in 'Run','Attempt','GitSha','ContainerId','ApiImage','WebImage') {
                    if (!$prior -or $record.$field -cne $prior.$field) { throw 'DEV 清单跨轮次跳接。' }
                }
            }
            switch -CaseSensitive ($record.Kind) {
                'Empty' {
                    if ($prior) { throw 'DEV 首次记录重复。' }
                }
                'Migrating' {
                    if (!$prior -or $prior.Kind -cnotin 'Empty','Pending','Success') { throw 'DEV 迁移记录跳接。' }
                    if ($VerifyAll -and !(($record.RoleDigest -ceq $prior.RoleDigest -and $record.MigrationDigest -ceq $prior.MigrationDigest) -or
                        ($history.Success -and $record.RoleDigest -ceq $history.Success.RoleDigest -and $record.MigrationDigest -ceq $history.Success.MigrationDigest))) {
                        throw 'DEV 迁移开始记录未接续同一份权限与迁移历史。'
                    }
                }
                'Pending' {
                    $name = $file.BaseName + '.pending.json'
                    if ($prior.Kind -cne 'Migrating' -or !$files.ContainsKey($name) -or
                        (Get-FileHash -LiteralPath $files[$name].FullName -Algorithm SHA256).Hash -cne $hash) {
                        throw 'DEV 待验收清单缺失、损坏或跳接。'
                    }
                    $null = $files.Remove($name)
                }
                'Success' {
                    if ($prior.Kind -cne 'Pending' -or $record.RoleDigest -cne $prior.RoleDigest -or
                        $record.MigrationDigest -cne $prior.MigrationDigest) {
                        throw 'DEV 成功清单与待验收清单之间跳接。'
                    }
                    $history.Count++
                    $history.Digest = $record.RoleDigest
                    $history.Success = $record
                    $name = '{0:D10}-{1}.jsonl' -f $history.Count,$history.Digest
                    if (!$files.ContainsKey($name)) { throw 'DEV 成功清单缺失。' }
                    $latest = $files[$name].FullName
                    if ($VerifyAll -and (Get-FileHash -LiteralPath $latest -Algorithm SHA256).Hash -cne $history.Digest) {
                        throw "DEV 第 $($history.Count) 份成功清单摘要损坏。"
                    }
                    $null = $files.Remove($name)
                }
                default { throw 'DEV 部署记录类型异常。' }
            }
            if ($record.Kind -cin 'Pending','Success') {
                $history.Summaries.Add([ordered]@{
                    Kind=$record.Kind; Run=$record.Run; Attempt=$record.Attempt; GitSha=$record.GitSha
                    ApiImage=$record.ApiImage; WebImage=$record.WebImage
                    Number=$record.Number; Digest=$hash; SuccessNumber=$history.Count; SuccessDigest=$history.Digest
                })
            }
            $history.Last = $record
            $history.Head = $hash
        }
        if (!$history.Number) { throw 'DEV 部署记录缺失。' }
    }
    if ($files.Count -or (!$VerifyAll -and $history.Count -and (Get-FileHash -LiteralPath $latest -Algorithm SHA256).Hash -cne $history.Digest)) {
        throw 'DEV 权限清单损坏或有中断残件，请管理员核查。'
    }
    return $history
}

function Get-Cp6DevRecovery {
    param(
        [Parameter(Mandatory)][string]$Run,
        [Parameter(Mandatory)][string]$Attempt,
        [ValidateSet('不明','未停','已停未迁移','未停且无目标')][string]$Stage = '不明',
        [string]$BackupRoot = 'C:\CP6Backups\cp6-dev-pg'
    )
    # 只读两处原件。停机发生在写 Migrating 之前，不能从缺少本轮记录倒推出停机状态。
    $stop = '停下来，交用户决定。'
    if ($Run -cnotmatch '^[1-9][0-9]*\z' -or $Attempt -cnotmatch '^[1-9][0-9]*\z') {
        return "$stop 运行编号或轮次不是正整数。"
    }
    try {
        $history = Read-Cp6DevHistory $BackupRoot -VerifyAll
    } catch {
        # 只显示模块的固定诊断，不回显损坏的 JSON、文件内容或系统异常。
        $reason = if ($_.Exception.Message.StartsWith('DEV ')) { $_.Exception.Message }
                  else { '本机记录无法读取或解析，请核实目录权限和记录格式。' }
        return "$stop $reason"
    }
    $last = $history.Last
    $current = "运行 $Run 第 $Attempt 轮"
    $approval = '记录无需另案决定，重跑仍须用户批准。'
    if (!$last) {
        if ($Stage -eq '未停且无目标' -and !$history.Directory.Exists -and [IO.Directory]::Exists($BackupRoot)) {
            return "第 1 行 还没停旧应用。$current 无记录，已确认容器和卷全无。首次只勾 firstDevDatabase。$approval"
        }
        return "$stop 本机记录缺失，无法证明首次目标和原件完整。"
    }
    $basis = "部署账户：$($history.DeploymentAccount)。依据运行 $($last.Run) 第 $($last.Attempt) 轮记录 $($history.Number)（$($last.Kind)）"
    if ($history.Count) { $basis += "，成功清单 $($history.Count)" }
    $option = if ($history.Count) { '重发，两项均不勾' } else { '续做首次，只勾 resumeFirstDevDatabase' }
    $same = $last.Run -ceq $Run -and $last.Attempt -ceq $Attempt
    if ($Stage -eq '未停且无目标' -or ($last.Kind -ceq 'Empty' -and $history.Directory.Exists)) {
        return "$stop $basis 与现场说明或权限清单目录不符。"
    }
    if ($last.Kind -ceq 'Migrating') {
        return "第 3 行 迁移了没有待验收清单。$basis。$stop 只有迁移开始记录，保持停机，不选任何选项。"
    }
    if ($same -and $last.Kind -cin 'Pending','Success') {
        if ($Stage -ne '不明') { return "$stop $basis 与所报停机阶段不符。" }
        $row = if ($last.Kind -ceq 'Pending') { '第 4 行 有待验收清单' } else { '第 5 行 已登记成功' }
        return "$row。$basis。获准后可选$option。$approval"
    }
    if (!$same -and ($Stage -eq '不明' -or [bigint]$Run -lt [bigint]$last.Run -or
        ($Run -ceq $last.Run -and [bigint]$Attempt -lt [bigint]$last.Attempt))) {
        return "$stop $current 与末份记录的运行编号或轮次不符，无法确认本轮停机阶段。$basis。"
    }
    if ($Stage -eq '不明') { return "$stop $basis。缺少本轮停机依据，无法区分第 1 行和第 2 行。" }
    $row = if ($Stage -eq '未停') { '第 1 行 还没停旧应用' } else { '第 2 行 停了还没迁移' }
    return "$row。$current，$basis。获准后可选$option。$approval"
}

function Get-Cp6DevRoleHistory([string]$BackupRoot, [switch]$First, [switch]$ResumeFirst) {
    $history = Read-Cp6DevHistory $BackupRoot
    if ($First) {
        if ($history.Directory.Exists -or $history.Records.Exists) { throw '首次部署已有权限清单目录或部署记录，请管理员核查。' }
    } elseif ($history.Last -and $history.Last.Kind -ceq 'Migrating') {
        throw 'DEV 迁移中断，待验收清单未完成，保持停机并交用户决定。'
    } elseif ($ResumeFirst) {
        if ($history.Count) { throw '已有成功清单，禁止续做首次。' }
        if (!$history.Last) { throw '首次空库记录缺失，无法证明归属，交用户决定。' }
    } elseif (!$history.Count) {
        throw '重发缺少上次成功部署的权限清单，请管理员核查。'
    }
    return $history
}

function Write-Cp6DevRoleCopy([string]$EvidenceDirectory, [string]$Name, $Value) {
    # 只容忍已核实的本机记录复制失败。目录越界、重定向、覆盖及本机写入错误照常阻断。
    try {
        Write-Cp6DevEvidence -Path (Join-Path $EvidenceDirectory $Name) -Name $Name -Value $Value
    } catch [IO.IOException], [UnauthorizedAccessException] {
        Write-Warning "DEV 独立副本 $Name 未写完整，按本机记录判断，下一轮补写。"
    }
}

function Copy-Cp6DevRoleHistory($History, [string]$EvidenceDirectory) {
    if (!$History.Summaries.Count) { return }
    # 不依赖旧工作区是否仍在。每轮在新目录补写，保留原记录身份，连续多轮写失败也可恢复。
    Write-Cp6DevRoleCopy $EvidenceDirectory 'role-history.json' ([ordered]@{
        Run=$env:BUILD_BUILDID; Attempt=$env:SYSTEM_STAGEATTEMPT; Records=$History.Summaries
    })
}

function Write-Cp6DevRecord($History, [string]$Kind, [string]$ContainerId, $Manifest, $State, [string]$EvidenceDirectory) {
    # 迁移开始和完成分别落盘。没有完成记录时，不能从当前库推断出一次成功的授权。
    $current = Read-Cp6DevHistory $History.Root
    if ($current.Head -cne $History.Head -or $current.Count -ne $History.Count -or $current.Digest -cne $History.Digest) {
        throw 'DEV 部署记录漂移，禁止追加清单。'
    }
    Assert-Cp6DevEngine
    $number = $current.Number + 1
    $record = [ordered]@{
        Number=$number; Previous=$current.Head; Kind=$Kind
        SuccessNumber=$current.Count; SuccessDigest=$current.Digest
        Run=$env:BUILD_BUILDID; Attempt=$env:SYSTEM_STAGEATTEMPT
        GitSha=$env:CP6_GIT_SHA; ApiImage=$env:CP6_API_IMAGE; WebImage=$env:CP6_WEB_IMAGE
        ContainerId=$ContainerId; RoleDigest=$Manifest.Digest
        MigrationDigest=$State.MigrationDigest
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($record | ConvertTo-Json -Compress))
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    $base = '{0:D10}-{1}' -f $number,$hash
    Assert-Cp6DevHistoryDirectory $current.Records -Create
    if ($Kind -in 'Pending','Success') {
        Assert-Cp6DevHistoryDirectory $current.Directory -Create
        if ($Kind -eq 'Pending') {
            Write-Cp6DevNewFile $current.Directory "$base.pending.json" $bytes
        } else {
            $name = '{0:D10}-{1}.jsonl' -f ($current.Count + 1),$Manifest.Digest
            Write-Cp6DevNewFile $current.Directory $name $Manifest.Bytes
        }
    }
    Write-Cp6DevNewFile $current.Records "$base.json" $bytes
    $saved = Read-Cp6DevHistory $current.Root
    if ($saved.Head -cne $hash -or $saved.Number -ne $number) { throw 'DEV 部署清单回读失败。' }
    if ($EvidenceDirectory) {
        $name = "role-$($Kind.ToLowerInvariant()).json"
        Write-Cp6DevRoleCopy $EvidenceDirectory $name $saved.Summaries[-1]
    }
    return $saved
}

function Write-Cp6DevNewFile([IO.DirectoryInfo]$Directory, [string]$Name, [byte[]]$Bytes) {
    $stream = [IO.File]::Open([IO.Path]::Combine($Directory.FullName,$Name),'CreateNew','Write','None')
    try { $stream.Write($Bytes); $stream.Flush($true) } finally { $stream.Dispose() }
}

function Initialize-Cp6DevFirstRecord([string]$ContainerId, $History) {
    $state = Get-Cp6DevDatabaseState $ContainerId -Empty
    $manifest = Get-Cp6DevRoleManifest $ContainerId
    Write-Cp6DevRecord $History Empty $ContainerId $manifest $state
}

function Assert-Cp6DevRoleManifest([string]$ContainerId, $History) {
    $current = Read-Cp6DevHistory $History.Root
    if (!$current.Last -or $current.Head -cne $History.Head) { throw 'DEV 部署记录漂移。' }
    if (!$current.Count -and $current.Last.ContainerId -cne $ContainerId) { throw '续做首次的容器与原记录不符。' }
    $manifest = Get-Cp6DevRoleManifest $ContainerId
    $state = Get-Cp6DevDatabaseState $ContainerId -Empty:($current.Last.Kind -ceq 'Empty')
    # 权限和历史必须来自同一份记录，不能分别命中不同轮次。第一次命中后固定到迁移前。
    $choices = if ($History.Approved) { $History.Approved } else { $current.Last; $current.Success }
    foreach ($choice in $choices) {
        if ($choice -and $choice.RoleDigest -ceq $manifest.Digest -and $choice.MigrationDigest -ceq $state.MigrationDigest) {
            $History.Approved = $choice
            return
        }
    }
    throw 'DEV 有效权限清单或迁移历史漂移，禁止停机、迁移或补授，请管理员核查。'
}

function Start-Cp6DevMigration([string]$ContainerId, $History) {
    if (!$History.Approved) { throw 'DEV 尚未核实迁移前状态。' }
    Write-Cp6DevRecord $History Migrating $ContainerId @{Digest=$History.Approved.RoleDigest} $History.Approved
}

function Save-Cp6DevPendingManifest([string]$ContainerId, $History, $Manifest, [string]$EvidenceDirectory) {
    if ($History.Last.Kind -cne 'Migrating') { throw 'DEV 缺少本轮迁移开始记录。' }
    $state = Get-Cp6DevDatabaseState $ContainerId -Complete
    Write-Cp6DevRecord $History Pending $ContainerId $Manifest $state $EvidenceDirectory
}

function Save-Cp6DevRoleManifest([string]$ContainerId, [string]$BackupRoot, $History, $Manifest, [string]$EvidenceDirectory) {
    if ($BackupRoot -cne $History.Root -or $History.Last.Kind -cne 'Pending' -or
        $History.Last.RoleDigest -cne $Manifest.Digest -or $History.Last.Run -cne $env:BUILD_BUILDID -or
        $History.Last.Attempt -cne $env:SYSTEM_STAGEATTEMPT) { throw 'DEV 验收轮次或权限漂移。' }
    $History.Approved = $History.Last
    Assert-Cp6DevRoleManifest $ContainerId $History
    $null = Write-Cp6DevRecord $History Success $ContainerId $Manifest $History.Last $EvidenceDirectory
}

function Initialize-Cp6DevRoles {
    param([Parameter(Mandatory)][string]$ContainerId, [switch]$First, [string]$BackupRoot = 'C:\CP6Backups\cp6-dev-pg')
    Assert-Cp6DevContainer -ContainerId $ContainerId
    Assert-Cp6DevResources -BackupRoot $BackupRoot
    $inputs = @{
        DEV_MIGRATOR = $env:CP6_DB_MIGRATOR_PASSWORD
        DEV_RUNTIME = $env:CP6_DB_RUNTIME_PASSWORD
        DEV_BACKUP = $env:CP6_DEV_DB_BACKUP_PASSWORD
    }
    foreach ($value in $inputs.Values) {
        if ([string]::IsNullOrWhiteSpace($value) -or $value -match '[\r\n]|\$\([^)]+\)') { throw 'DEV 数据库配置缺失或无效。' }
    }
    if (($inputs.Values | Sort-Object -Unique -CaseSensitive).Count -ne 3) { throw 'DEV 三个数据库登录必须相互独立。' }
    if ($First) {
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
  IF EXISTS (SELECT FROM pg_roles WHERE rolname IN ('cp6_dev_migrator','cp6_dev_runtime','cp6_dev_backup'))
     OR EXISTS (SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                WHERE n.nspname NOT LIKE 'pg\_%' AND n.nspname<>'information_schema') THEN
    RAISE EXCEPTION '首次初始化要求空库且角色不存在';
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
    }
    Assert-Cp6DevRoles -ContainerId $ContainerId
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
-- OEE 写日记录时由触发器取行版本，同一事务追加计算凭据。
GRANT USAGE ON SCHEMA cp6_storage_core, cp6_oee_legacy_v1 TO cp6_dev_runtime;
GRANT USAGE ON SEQUENCE cp6_storage_core.rowversion_v1 TO cp6_dev_runtime;
-- 与 OeeEvidenceV1.Save 一致，保存时间只由数据库生成。
REVOKE INSERT ON cp6_oee_legacy_v1.calculations FROM cp6_dev_runtime;
GRANT INSERT (id,tenant_id,daily_id,machine_id,profile,evidence_version,input_bytes,input_hash,
              result_bytes,result_hash,daily_version,observed_at,actor_kind,actor_id,actor_name)
  ON cp6_oee_legacy_v1.calculations TO cp6_dev_runtime;
-- 空库启动时审计清理只查询已启用的策略和未完成的计划，不需要候选明细或处置写权。
GRANT USAGE ON SCHEMA cp6_audit_v1 TO cp6_dev_runtime;
GRANT SELECT (tenant_id, retention_class, enabled, worker_enabled, sequence) ON cp6_audit_v1.policies TO cp6_dev_runtime;
GRANT SELECT (tenant_id, retention_class, mode, id) ON cp6_audit_v1.plans TO cp6_dev_runtime;
GRANT SELECT (tenant_id, plan_id) ON cp6_audit_v1.receipts TO cp6_dev_runtime;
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
   AND has_sequence_privilege('cp6_storage_core.rowversion_v1','USAGE')
   AND NOT has_table_privilege('cp6_oee_legacy_v1.calculations','INSERT')
   AND NOT has_column_privilege('cp6_oee_legacy_v1.calculations','saved_at','INSERT')
   AND (SELECT array_agg(attname::text ORDER BY attnum) FROM pg_attribute
         WHERE attrelid='cp6_oee_legacy_v1.calculations'::regclass AND attnum>0 AND NOT attisdropped
           AND has_column_privilege(attrelid,attnum,'INSERT')) =
       ARRAY['id','tenant_id','daily_id','machine_id','profile','evidence_version','input_bytes','input_hash',
             'result_bytes','result_hash','daily_version','observed_at','actor_kind','actor_id','actor_name']
   AND has_column_privilege('cp6_audit_v1.policies','worker_enabled','SELECT')
   AND has_column_privilege('cp6_audit_v1.plans','mode','SELECT')
   AND has_column_privilege('cp6_audit_v1.receipts','plan_id','SELECT')
   AND has_table_privilege('cp6_space_gate_v1.job_inputs','SELECT')
   AND NOT has_table_privilege('public."__EFMigrationsHistory"','INSERT,UPDATE,DELETE');
'@
    if ((Invoke-Cp6PgTool -ContainerId $ContainerId -Account cp6_dev_runtime -Probe -Sql $check) -cne 't') {
        throw 'DEV 运行身份的读权或建表限制不符合约定。'
    }
}

Export-ModuleMember -Function Assert-Cp6DevEngine,New-Cp6DevConnection,Get-Cp6DevTarget,New-Cp6DevVolume,Assert-Cp6DevContainer,
    Get-Cp6DevRecovery,Get-Cp6DevRoleHistory,Get-Cp6DevRoleManifest,Assert-Cp6DevRoleManifest,Save-Cp6DevRoleManifest,Copy-Cp6DevRoleHistory,
    Initialize-Cp6DevFirstRecord,Start-Cp6DevMigration,Save-Cp6DevPendingManifest,Get-Cp6DevInitialDataDigest,
    Assert-Cp6DevDirectory,Assert-Cp6DevEvidence,Write-Cp6DevEvidence,Assert-Cp6DevResources,
    Invoke-Cp6PgTool,Assert-Cp6DevRoles,Initialize-Cp6DevRoles,Grant-Cp6DevRuntime
