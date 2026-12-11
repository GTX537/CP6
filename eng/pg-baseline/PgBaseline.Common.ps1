Set-StrictMode -Version Latest

function Get-PgBaselineTool([string]$Name, [string]$Directory) {
    if ($Directory) {
        $extension = if ($IsWindows) { '.exe' } else { '' }
        return (Get-Item -LiteralPath (Join-Path $Directory "$Name$extension") -ErrorAction Stop).FullName
    }
    return (Get-Command $Name -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
}

function New-PgBaselineProcess {
    param(
        [string]$File,
        [string[]]$Arguments,
        [hashtable]$Variables = @{},
        [string]$WorkingDirectory,
        [switch]$InheritEnvironment
    )
    $info = [Diagnostics.ProcessStartInfo]::new($File)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    if ($WorkingDirectory) { $info.WorkingDirectory = $WorkingDirectory }
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }

    # 仅传入运行时所需的主机路径；配置和凭据由调用方显式给定。
    if (!$InheritEnvironment) {
        $info.Environment.Clear()
        foreach ($name in 'SystemRoot', 'WINDIR', 'PATH', 'PATHEXT', 'HOME', 'USERPROFILE',
            'LOCALAPPDATA', 'APPDATA', 'TEMP', 'TMP', 'TMPDIR', 'LANG') {
            $value = [Environment]::GetEnvironmentVariable($name)
            if ($null -ne $value) { $info.Environment[$name] = $value }
        }
    }
    foreach ($entry in $Variables.GetEnumerator()) {
        $info.Environment[$entry.Key] = [string]$entry.Value
    }
    return $info
}

function Invoke-PgBaselineProcess {
    param(
        [string]$File,
        [string[]]$Arguments,
        [hashtable]$Variables = @{},
        [string]$WorkingDirectory,
        [string]$LogFile,
        [string]$InputFile,
        [int]$TimeoutSeconds = 900,
        [switch]$NoRedirect,
        [switch]$InheritEnvironment,
        [switch]$StopOnNugetUnauthorized
    )
    $info = New-PgBaselineProcess $File $Arguments $Variables $WorkingDirectory -InheritEnvironment:$InheritEnvironment
    $info.RedirectStandardInput = [bool]$InputFile
    if (!$NoRedirect) {
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        $info.StandardOutputEncoding = [Text.Encoding]::UTF8
        $info.StandardErrorEncoding = [Text.Encoding]::UTF8
    }
    $process = [Diagnostics.Process]::Start($info)
    $inputStream = $null
    try {
        if (!$NoRedirect) {
            $out = $process.StandardOutput.ReadToEndAsync()
            $err = $process.StandardError.ReadToEndAsync()
        }
        if ($InputFile) {
            $inputStream = [IO.File]::OpenRead($InputFile)
            try {
                $inputStream.CopyTo($process.StandardInput.BaseStream)
            } catch [IO.IOException] {
                # 由下方的退出码报告子进程拒绝输入的实际原因。
                if (!$process.HasExited -and !$process.WaitForExit(1000)) { throw }
            } finally {
                $process.StandardInput.Close()
            }
        }
        if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw "进程超时（$([IO.Path]::GetFileName($File))）。"
        }
        if (!$NoRedirect) {
            $stdout = $out.GetAwaiter().GetResult()
            $stderr = $err.GetAwaiter().GetResult()
            if ($LogFile) {
                $logText = $stdout + $stderr
                foreach ($key in 'PGPASSWORD', 'ConnectionStrings__DefaultConnection', 'JWT__Secret') {
                    if ($Variables[$key]) { $logText = $logText.Replace($Variables[$key], '[已遮蔽]') }
                }
                [IO.File]::WriteAllText($LogFile, $logText)
            }
        }
        if ($StopOnNugetUnauthorized -and ($stdout + $stderr) -match '(?i)\b401\b.*Unauthorized|\(401\)') {
            throw 'NUGET-401'
        }
        if ($process.ExitCode -ne 0) {
            $detail = if ($LogFile) { "见 $LogFile" } elseif (!$NoRedirect) { $stderr.Trim() }
            throw "进程 $([IO.Path]::GetFileName($File)) 退出码 $($process.ExitCode)。$detail"
        }
        if (!$NoRedirect) { return $stdout }
    } finally {
        if ($inputStream) { $inputStream.Dispose() }
        $process.Dispose()
    }
}

function Remove-PgBaselineDirectory([string]$Path, [string]$Parent) {
    $target = Get-Item -LiteralPath $Path -ErrorAction Stop
    $owner = Get-Item -LiteralPath $Parent -ErrorAction Stop
    if ($target.Parent.FullName -cne $owner.FullName -or
        ($target.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "拒绝清理不在当前任务目录中的路径 $Path"
    }
    Remove-Item -LiteralPath $target.FullName -Recurse -Force
}

function Start-PgBaselineCluster([string]$Root, [int]$Port, [string]$PgBinDirectory, [string]$LogDirectory) {
    if (Test-Path -LiteralPath $Root) { throw "集群目录已存在 $Root" }
    if ($IsWindows) {
        [IO.Directory]::CreateDirectory($Root) | Out-Null
    } else {
        [IO.Directory]::CreateDirectory($Root, [IO.UnixFileMode]'UserRead, UserWrite, UserExecute') | Out-Null
    }
    $password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $passwordFile = Join-Path $Root 'initdb-password'
    $data = Join-Path $Root 'data'
    $psql = Get-PgBaselineTool 'psql' $PgBinDirectory
    $initdb = Get-PgBaselineTool 'initdb' $PgBinDirectory
    $pgCtl = Get-PgBaselineTool 'pg_ctl' $PgBinDirectory
    $version = (Invoke-PgBaselineProcess $initdb @('--version')).Trim()
    if ($version -notmatch '^initdb \(PostgreSQL\) 18(?:\.|\s|$)') { throw "要求 PostgreSQL 18，实际为 $version" }
    try {
        [IO.File]::WriteAllText($passwordFile, "$password`n")
        Invoke-PgBaselineProcess $initdb @('-D', $data, '-U', 'cp6_baseline_owner', "--pwfile=$passwordFile",
            '--auth-host=scram-sha-256', '--auth-local=scram-sha-256', '--no-locale', '-E', 'UTF8') `
            -LogFile (Join-Path $LogDirectory 'initdb.log') | Out-Null
    } finally {
        if (Test-Path -LiteralPath $passwordFile) { Remove-Item -LiteralPath $passwordFile -Force }
    }
    [IO.File]::AppendAllText((Join-Path $data 'postgresql.conf'), @"

listen_addresses = '127.0.0.1'
port = $Port
unix_socket_directories = ''
password_encryption = 'scram-sha-256'
timezone = 'UTC'
log_timezone = 'UTC'

"@)
    # Windows 的 postgres 会继承 pg_ctl 的管道句柄。用 -l 写独立日志，且不重定向 pg_ctl。
    try {
        Invoke-PgBaselineProcess $pgCtl @('-D', $data, '-l', (Join-Path $LogDirectory 'postgres.log'), '-w', 'start') -NoRedirect
    } catch {
        if (Test-Path -LiteralPath (Join-Path $data 'postmaster.pid')) {
            Invoke-PgBaselineProcess $pgCtl @('-D', $data, '-m', 'fast', '-w', 'stop') -NoRedirect
        }
        throw
    }
    return @{
        Data = $data; PgCtl = $pgCtl; Psql = $psql; Port = $Port
        Variables = @{ PGCLIENTENCODING = 'UTF8'; PGPASSWORD = $password }
        Connection = @('-h', '127.0.0.1', '-p', [string]$Port, '-U', 'cp6_baseline_owner', '-w')
    }
}

function Stop-PgBaselineCluster([hashtable]$Cluster) {
    Invoke-PgBaselineProcess $Cluster.PgCtl @('-D', $Cluster.Data, '-m', 'fast', '-w', 'stop') -NoRedirect
}

function Invoke-PgBaselineSql([hashtable]$Cluster, [string]$Database, [string[]]$Arguments, [string]$InputFile) {
    $psqlArguments = $Cluster.Connection + @('-X', '-qAt', '-v', 'ON_ERROR_STOP=1', '-d', $Database) + $Arguments
    Invoke-PgBaselineProcess $Cluster.Psql $psqlArguments $Cluster.Variables -InputFile $InputFile
}

function Get-PgBaselineAppVariables([hashtable]$Cluster, [string]$Database, [string]$DotnetRoot, [string]$AppRoot) {
    $secret = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    return @{
        DOTNET_ROOT = $DotnetRoot
        ASPNETCORE_ENVIRONMENT = 'Development'
        Database__Provider = 'PostgreSql'
        ConnectionStrings__DefaultConnection = "Host=127.0.0.1;Port=$($Cluster.Port);Database=$Database;Username=cp6_baseline_owner;Password=$($Cluster.Variables.PGPASSWORD);SSL Mode=Disable"
        ConnectionStrings__Redis = ''
        Startup__Mode = 'DatabaseInit'
        Startup__SkipDatabaseInitialization = 'false'
        Startup__SkipHostedServices = 'true'
        JWT__Secret = $secret
        JWT__Issuer = 'cp6-pg-baseline-local'
        JWT__Audience = 'cp6-pg-baseline-local'
        CrmOidc__Enabled = 'false'
        Space__Files__RootPath = (Join-Path $AppRoot 'space-files')
    }
}

function Invoke-PgBaselineInit([hashtable]$Cluster, [string]$Database, [string]$DotnetRoot, [string]$Application,
    [string]$AppRoot, [string]$LogFile) {
    [IO.Directory]::CreateDirectory($AppRoot) | Out-Null
    $dotnet = Get-PgBaselineTool 'dotnet' $DotnetRoot
    $variables = Get-PgBaselineAppVariables $Cluster $Database $DotnetRoot $AppRoot
    Invoke-PgBaselineProcess $dotnet @($Application, '--contentRoot', $AppRoot) `
        $variables $AppRoot $LogFile | Out-Null
}

function Get-PgBaselineSchema([hashtable]$Cluster, [string]$Database, [string]$PgDump) {
    $pgArguments = $Cluster.Connection + @('--schema-only', '--no-owner', '-d', $Database)
    $schema = Invoke-PgBaselineProcess $PgDump $pgArguments $Cluster.Variables
    # Windows 转换工具输出时，函数正文原有的 CRLF 可能变为 CRCRLF。
    $schema = [regex]::Replace($schema, '\r+\n', "`n")
    # pg_dump 18 每次随机生成一对限制元命令。只删除其头尾标记，保留 DDL 和 ACL。
    $opening = [regex]::Match($schema, '(?m)^\\restrict ([A-Za-z0-9]+)\n')
    if (!$opening.Success) { throw '无法识别 pg_dump 18 的 schema 输出。' }
    $closing = [regex]::Match($schema, '(?m)^\\unrestrict ' + $opening.Groups[1].Value + '(?:\n[ \t]*)*\z')
    if (!$closing.Success) { throw 'schema 导出的限制标记不匹配。' }
    return $schema.Remove($closing.Index, $closing.Length).Remove($opening.Index, $opening.Length)
}

function Export-PgBaselineArtifact {
    param(
        [hashtable]$Cluster,
        [string]$Database,
        [string]$SourceSha,
        [string]$SourceRoot,
        [string]$OutputDirectory,
        [string]$PgBinDirectory
    )
    $snapshot = Join-Path $SourceRoot 'deploy/seed-data/sys_lang.json'
    $snapshotRows = @(Get-Content -LiteralPath $snapshot -Raw | ConvertFrom-Json)
    # 基准库的词条使用该提交的版本化快照。此操作仅用于尚未导出的新私有库。
    Invoke-PgBaselineSql $Cluster $Database @('-c', 'TRUNCATE TABLE public."Sys_Langs" RESTART IDENTITY') | Out-Null
    $import = Join-Path $PSScriptRoot '../../deploy/import-langs.pg.sql'
    Invoke-PgBaselineSql $Cluster $Database @('-f', $import) $snapshot | Out-Null
    Invoke-PgBaselineSql $Cluster $Database @('-f', (Join-Path $PSScriptRoot 'remove-admin-credential.sql')) | Out-Null

    $pgDump = Get-PgBaselineTool 'pg_dump' $PgBinDirectory
    $version = (Invoke-PgBaselineSql $Cluster $Database @('-c', 'SHOW server_version')).Trim()
    $schema = Get-PgBaselineSchema $Cluster $Database $pgDump
    $schemaSha256 = [Convert]::ToHexString(
        [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($schema))).ToLowerInvariant()
    $counts = Invoke-PgBaselineSql $Cluster $Database @('-f', (Join-Path $PSScriptRoot 'table-counts.sql')) |
        ConvertFrom-Json -AsHashtable
    if ($counts['public."Sys_Langs"'] -ne $snapshotRows.Count -or $snapshotRows.Count -eq 0) {
        throw '基准库词条数量与提交快照不一致。'
    }
    $histories = [ordered]@{}
    foreach ($table in '__EFMigrationsHistory', '__EFMigrationsHistory_Space',
        '__EFMigrationsHistory_IdentityPriority', '__EFMigrationsHistory_ErpIntegration') {
        $ids = Invoke-PgBaselineSql $Cluster $Database @('-c', "SELECT `"MigrationId`" FROM public.`"$table`" ORDER BY 1")
        $histories[$table] = @($ids -split '\r?\n' | Where-Object { $_ })
        if ($histories[$table].Count -eq 0) { throw "迁移记录为空 $table" }
    }

    $stem = "cp6-main-$($SourceSha.Substring(0, 8))-pg18"
    $output = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
    $dump = Join-Path $output "$stem.dump"
    $manifest = Join-Path $output "$stem.manifest.json"
    if ((Test-Path -LiteralPath $dump) -or (Test-Path -LiteralPath $manifest)) {
        throw "目标制品已存在 $stem"
    }
    $stage = [IO.Directory]::CreateDirectory((Join-Path $output ('.stage-' + [guid]::NewGuid().ToString('N')))).FullName
    try {
        $stagedDump = Join-Path $stage "$stem.dump"
        $stagedManifest = Join-Path $stage "$stem.manifest.json"
        $pgArguments = $Cluster.Connection + @('-Fc', '--file', $stagedDump, '-d', $Database)
        Invoke-PgBaselineProcess $pgDump $pgArguments $Cluster.Variables | Out-Null
        [ordered]@{
            formatVersion = 1
            mainSha = $SourceSha
            postgresMajor = 18
            postgresVersion = $version
            dumpFile = "$stem.dump"
            dumpBytes = (Get-Item -LiteralPath $stagedDump).Length
            dumpSha256 = (Get-FileHash -LiteralPath $stagedDump -Algorithm SHA256).Hash.ToLowerInvariant()
            schemaSha256 = $schemaSha256
            schemaNormalization = 'pg_dump --schema-only --no-owner; UTF-8 LF; strip paired restrict markers'
            migrations = $histories
            tableRowCounts = $counts
        } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $stagedManifest -Encoding utf8
        [IO.File]::Move($stagedDump, $dump)
        try {
            [IO.File]::Move($stagedManifest, $manifest)
        } catch {
            Remove-Item -LiteralPath $dump -Force
            throw
        }
        return [pscustomobject]@{ Dump = $dump; Manifest = $manifest }
    } finally {
        Remove-PgBaselineDirectory $stage $output
    }
}
