#requires -Version 7.2
[CmdletBinding()]
param(
    [ValidatePattern('^[a-f0-9]{64}$')][string]$ContainerId,
    [string]$BackupRoot = 'C:\CP6Backups\cp6-dev-pg',
    [string]$EvidencePath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Cp6.DevPostgres.psm1')
$directory = [IO.Path]::GetFullPath($BackupRoot)
if (![IO.Path]::IsPathFullyQualified($BackupRoot) -or (Split-Path -Leaf $directory) -cne 'cp6-dev-pg' -or
    $directory -match '(?i)(^|[\\/])CP6_DEV([\\/]|$)' -or !$ContainerId) {
    throw '仅允许 cp6-dev PostgreSQL 容器和独立的 cp6-dev-pg 目录，旧快照入口已停用。'
}
if ($EvidencePath) { Assert-Cp6DevEvidence -Path $EvidencePath -Name 'database-backup.json' }
Assert-Cp6DevContainer -ContainerId $ContainerId
Assert-Cp6DevResources -BackupRoot $BackupRoot
Assert-Cp6DevRoles -ContainerId $ContainerId
if ([string]::IsNullOrWhiteSpace($env:CP6_DEV_DB_BACKUP_PASSWORD)) { throw '缺少 DEV 备份配置。' }
Assert-Cp6DevDirectory $directory
[IO.Directory]::CreateDirectory($directory) | Out-Null
Assert-Cp6DevDirectory $directory
$nonce = [guid]::NewGuid().ToString('N')
$path = Join-Path $directory ("cp6_dev_pg_{0}_{1}.dump" -f [DateTime]::UtcNow.ToString('yyyyMMdd_HHmmss_fff'),$nonce)
$verify = "cp6_verify_$nonce"

function Get-Cp6DevFingerprint([string]$Database) {
    # 同一只读快照逐表核对行数和行内容，包含迁移历史。只返回摘要，不输出业务行。
    $query = @'
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL timezone = 'UTC';
SET LOCAL search_path = pg_catalog;
SELECT 'cp6-pg-verify-v1';
SELECT format('SELECT %L, count(*), coalesce(bit_xor(hashtextextended(row_to_json(t)::text, 0)),0) FROM ONLY %I.%I AS t',
              format('%I.%I',n.nspname,c.relname), n.nspname,c.relname)
FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
WHERE c.relkind='r' AND n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
ORDER BY n.nspname COLLATE "C", c.relname COLLATE "C"
\gexec
COMMIT;
'@
    $rows = Invoke-Cp6PgTool -ContainerId $ContainerId -Account cp6_dev_backup -Database $Database -Sql $query
    if (!$rows.StartsWith('cp6-pg-verify-v1')) { throw 'DEV 恢复核对缺少结果。' }
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($rows)))
}

$source = Get-Cp6DevFingerprint cp6_dev_pg
Assert-Cp6DevDirectory $directory
Invoke-Cp6PgTool -ContainerId $ContainerId -Account cp6_dev_backup -Tool pg_dump -Options @('--format=custom') -WriteFile $path
$dump = Get-Item -LiteralPath $path
if ($dump.Length -le 5) { throw 'DEV 转储文件为空。' }
$hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
Assert-Cp6DevDirectory $directory
$sidecar = [IO.File]::Open("$path.sha256",'CreateNew','Write','None')
try { $sidecar.Write([Text.Encoding]::ASCII.GetBytes("$hash  $($dump.Name)`n")) }
finally { $sidecar.Dispose() }
$created = $false
try {
    Invoke-Cp6PgTool -ContainerId $ContainerId -Database postgres -Sql "CREATE DATABASE $verify OWNER cp6_dev_migrator TEMPLATE template0" | Out-Null
    $created = $true
    Invoke-Cp6PgTool -ContainerId $ContainerId -Database postgres -Sql "REVOKE ALL ON DATABASE $verify FROM PUBLIC; GRANT CONNECT ON DATABASE $verify TO cp6_dev_backup;" | Out-Null
    # 整库单事务会耗尽默认共享锁空间。分批只写临时库，任一批失败即销毁该库。
    Invoke-Cp6PgTool -ContainerId $ContainerId -Database $verify -Account cp6_dev_migrator -Tool pg_restore -ReadFile $path -Options @(
        '--exit-on-error','--transaction-size=200','--no-owner','--no-privileges')
    if ($source -cne (Get-Cp6DevFingerprint $verify) -or
        $hash -ne (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash) {
        throw 'DEV 恢复内容或转储摘要不符，禁止迁移。'
    }
}
finally {
    # 仅清理由本次 CREATE 成功建立的随机临时库。清理失败同样禁止发布。
    if ($created -and $verify -cmatch '^cp6_verify_[a-f0-9]{32}$') {
        Invoke-Cp6PgTool -ContainerId $ContainerId -Database postgres -Sql "DROP DATABASE $verify" | Out-Null
    }
}
$evidence = [pscustomobject]@{
    schemaVersion = 2
    database = 'cp6_dev_pg'
    createdAtUtc = [DateTime]::UtcNow.ToString('o')
    backupPath = $path
    lengthBytes = $dump.Length
    sha256 = $hash
    format = 'custom'
    restoreVerified = $true
    fingerprint = $source
    temporaryDatabaseRemoved = $true
}
if ($EvidencePath) {
    Write-Cp6DevEvidence -Path $EvidencePath -Name 'database-backup.json' -Value $evidence
}
return $evidence
