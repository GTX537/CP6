#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DumpPath,
    [Parameter(Mandatory)][string]$ManifestPath,
    [Parameter(Mandatory)][string]$PgHost,
    [int][ValidateRange(1, 65535)]$Port = 5432,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z_][A-Za-z0-9_]{0,62}$')][string]$Database,
    [Parameter(Mandatory)][string]$User,
    [string]$PgPassFile,
    [ValidateSet('disable', 'allow', 'prefer', 'require', 'verify-ca', 'verify-full')]
    [string]$SslMode = 'prefer',
    [string]$PgBinDirectory
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PgBaseline.Common.ps1')

$dump = Get-Item -LiteralPath $DumpPath
$manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json -AsHashtable
if ($manifest.formatVersion -ne 1 -or $manifest.mainSha -cnotmatch '^[0-9a-f]{40}$' -or
    $manifest.postgresMajor -ne 18 -or $manifest.dumpSha256 -notmatch '^[0-9a-fA-F]{64}$') {
    throw 'manifest 格式或 PostgreSQL 大版本无效。'
}
$expectedName = "cp6-main-$($manifest.mainSha.Substring(0, 8))-pg18.dump"
if ($dump.PSIsContainer -or $dump.Name -cne $expectedName -or $manifest.dumpFile -cne $expectedName -or
    $manifest.dumpBytes -ne $dump.Length -or
    (Get-FileHash -LiteralPath $dump.FullName -Algorithm SHA256).Hash -ine $manifest.dumpSha256) {
    throw 'dump 的文件名、大小或 SHA-256 与 manifest 不一致。'
}

$restore = Get-PgBaselineTool 'pg_restore' $PgBinDirectory
$restoreVersion = (Invoke-PgBaselineProcess $restore @('--version')).Trim()
if ($restoreVersion -notmatch '^pg_restore \(PostgreSQL\) 18(?:\.|\s|$)') {
    throw "要求使用 PostgreSQL 18 pg_restore，实际为 $restoreVersion"
}
$toc = Invoke-PgBaselineProcess $restore @('--list', $dump.FullName)
if ($toc -notmatch '(?m)^;\s+Dumped from database version: 18(?:\.|\s|$)') {
    throw 'dump 源数据库大版本与 manifest 不一致。'
}

$psql = Get-PgBaselineTool 'psql' $PgBinDirectory
$variables = @{ PGCLIENTENCODING = 'UTF8'; PGSSLMODE = $SslMode }
if ($PgPassFile) { $variables.PGPASSFILE = (Get-Item -LiteralPath $PgPassFile).FullName }
$connection = @('-h', $PgHost, '-p', [string]$Port, '-U', $User, '-d', $Database, '-w')
$serverVersion = (Invoke-PgBaselineProcess $psql ($connection + @('-X', '-qAt', '-v', 'ON_ERROR_STOP=1',
    '-c', 'SHOW server_version_num')) $variables).Trim()
if ($serverVersion -notmatch '^18[0-9]{4}$') {
    throw '目标数据库的 PostgreSQL 大版本必须为 18。'
}

$emptyDatabaseSql = @"
SELECT NOT (
    EXISTS (SELECT FROM pg_namespace WHERE nspname NOT IN ('public', 'information_schema') AND nspname !~ '^pg_')
    OR EXISTS (SELECT FROM pg_class WHERE relnamespace = 'public'::regnamespace)
    OR EXISTS (SELECT FROM pg_proc WHERE pronamespace = 'public'::regnamespace)
    OR EXISTS (SELECT FROM pg_type WHERE typnamespace = 'public'::regnamespace)
    OR EXISTS (SELECT FROM pg_extension WHERE extname <> 'plpgsql')
);
"@
$isEmpty = (Invoke-PgBaselineProcess $psql ($connection + @('-X', '-qAt', '-v', 'ON_ERROR_STOP=1',
    '-c', $emptyDatabaseSql)) $variables).Trim()
if ($isEmpty -ne 't') { throw '目标数据库已有对象，请指定专用空数据库。' }

Invoke-PgBaselineProcess $restore ($connection + @('--single-transaction', '--exit-on-error',
    '--no-owner', $dump.FullName)) $variables | Out-Null
[pscustomobject]@{ Database = $Database; MainSha = $manifest.mainSha; Sha256 = $manifest.dumpSha256 }
