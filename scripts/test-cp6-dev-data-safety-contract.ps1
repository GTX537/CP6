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
    '$deploymentMutex.WaitOne(0)', 'Assert-DockerDaemon',
    '"240", "postgres"', 'Initialize-Cp6DevRoles', 'Wait-Cp6DevBackupReadiness.ps1',
    'Backup-Cp6DevDatabase.ps1', '"240", "redis", "rabbitmq", "kafka"',
    '@("stop", "web", "api")', '@("--profile", "migration", "run", "--rm", "db-init")',
    'Grant-Cp6DevRuntime', '"240", "api"', 'Assert-ComposeServiceImage -Service "api"',
    '/health/ready', '/health/release', '"240", "web"', 'Assert-ComposeServiceImage -Service "web"',
    '/release.json', '$deploymentMutex.ReleaseMutex()'
)
Assert-Order $pipeline @('lockBehavior: sequential','Revalidate automatic freshness','-Action Deploy','database-backup.json','backup-readiness.json','condition: always()')
$pg = Read-Contract 'scripts/Cp6.DevPostgres.psm1'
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
Write-Host 'DEV PostgreSQL 保护合同通过。'
