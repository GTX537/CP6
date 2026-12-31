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

$script:EvidenceNames = 'backup-readiness.json','database-backup.json','deployment-skipped.json','deployment.json'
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
       OR NOT rolcanlogin OR rolbypassrls <> (rolname='cp6_dev_backup')
       OR NOT has_database_privilege(r.oid,current_database(),'CONNECT'))
   AND NOT EXISTS (SELECT FROM pg_auth_members m JOIN roles r ON r.oid=m.member
       WHERE NOT (r.rolname='cp6_dev_backup' AND m.roleid='pg_read_all_data'::regrole
                  AND m.inherit_option AND NOT m.admin_option))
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
)
SELECT entry FROM entries ORDER BY entry COLLATE "C";
COMMIT;
'@
    $rows = Invoke-Cp6PgTool -ContainerId $ContainerId -Sql $sql
    if (!$rows) { throw 'DEV 权限清单为空，停止部署。' }
    $bytes = [Text.Encoding]::UTF8.GetBytes($rows.Replace("`r`n","`n") + "`n")
    [pscustomobject]@{ Bytes = $bytes; Digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) }
}

function Get-Cp6DevRoleHistory([string]$BackupRoot, [switch]$First) {
    $directory = [IO.DirectoryInfo]::new([IO.Path]::Combine($BackupRoot,'role-manifests'))
    Assert-Cp6DevDirectory $directory.FullName
    $history = [pscustomobject]@{ Directory=$directory; Count=0; Digest='' }
    if ($First) {
        if ($directory.Exists) { throw '首次部署已有权限清单目录，请管理员核查。' }
        return $history
    }
    if (!$directory.Exists) { throw '重发缺少上次成功部署的权限清单，请管理员核查。' }
    $allowed = @([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-18','S-1-5-32-544')
    $acl = [IO.FileSystemAclExtensions]::GetAccessControl($directory)
    if (!$acl.AreAccessRulesProtected -or $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $allowed -or
        ($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference.Value -notin $allowed })) {
        throw 'DEV 权限清单目录访问控制不符，请管理员核查。'
    }
    # 成功次序只认连续编号，拒绝跳号、重复、意外文件和重定向。不按文件时间回退。
    foreach ($entry in ($directory.EnumerateFileSystemInfos() | Sort-Object Name)) {
        $history.Count++
        if (($entry.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory)) -or
            $entry.Name -cnotmatch '^([0-9]{10})-([A-F0-9]{64})\.jsonl$' -or [long]$Matches[1] -ne $history.Count) {
            throw 'DEV 权限清单序号、类型或路径异常，请管理员核查。'
        }
        $history.Digest = $Matches[2]
        $latest = $entry.FullName
    }
    if (!$history.Count -or (Get-FileHash -LiteralPath $latest -Algorithm SHA256 -ErrorAction Stop).Hash -cne $history.Digest) {
        throw 'DEV 上次成功部署的权限清单缺失或损坏，请管理员核查。'
    }
    return $history
}

function Assert-Cp6DevRoleManifest([string]$ContainerId, $History) {
    if ($History.Count -and (Get-Cp6DevRoleManifest $ContainerId).Digest -cne $History.Digest) {
        throw 'DEV 有效权限清单漂移，禁止停机、迁移或补授，请管理员核查。'
    }
}

function Save-Cp6DevRoleManifest([string]$ContainerId, [string]$BackupRoot, $History, $Manifest) {
    $current = Get-Cp6DevRoleHistory -BackupRoot $BackupRoot -First:(!$History.Count)
    if ($current.Count -ne $History.Count -or $current.Digest -cne $History.Digest -or
        (Get-Cp6DevRoleManifest $ContainerId).Digest -cne $Manifest.Digest) {
        throw 'DEV 验收期间权限或清单漂移，不登记新基线，请管理员核查。'
    }
    Assert-Cp6DevEngine
    if (!$current.Count) {
        # 目录从创建起禁止继承宽松的宿主权限。仅部署身份、SYSTEM 和本机管理员有权访问。
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true,$false)
        foreach ($sid in [Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-18','S-1-5-32-544') {
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                [Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit, ObjectInherit','None','Allow'))
        }
        [IO.FileSystemAclExtensions]::Create($current.Directory,$acl)
    }
    Assert-Cp6DevDirectory $current.Directory.FullName
    $name = '{0:D10}-{1}.jsonl' -f ($current.Count + 1),$Manifest.Digest
    $path = [IO.Path]::Combine($current.Directory.FullName,$name)
    $stream = [IO.File]::Open($path,'CreateNew','Write','None')
    try { $stream.Write($Manifest.Bytes); $stream.Flush($true) } finally { $stream.Dispose() }
    $saved = Get-Cp6DevRoleHistory -BackupRoot $BackupRoot
    if ($saved.Count -ne $current.Count + 1 -or $saved.Digest -cne $Manifest.Digest) { throw 'DEV 权限清单回读失败。' }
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

Export-ModuleMember -Function Assert-Cp6DevEngine,New-Cp6DevConnection,Get-Cp6DevTarget,New-Cp6DevVolume,Assert-Cp6DevContainer,
    Get-Cp6DevRoleHistory,Get-Cp6DevRoleManifest,Assert-Cp6DevRoleManifest,Save-Cp6DevRoleManifest,
    Assert-Cp6DevDirectory,Assert-Cp6DevEvidence,Write-Cp6DevEvidence,Assert-Cp6DevResources,
    Invoke-Cp6PgTool,Assert-Cp6DevRoles,Initialize-Cp6DevRoles,Grant-Cp6DevRuntime
