#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ContainerId,
    [ValidateRange(1,1048576)][int]$MinimumFreeMemoryMiB = 2048,
    [ValidateRange(1,20)][int]$RequiredConsecutiveSuccesses = 3,
    [ValidateRange(0,86400)][int]$MaxWaitSeconds = 600,
    [ValidateRange(1,3600)][int]$PollIntervalSeconds = 10,
    [string]$EvidencePath,
    [string]$BackupRoot = 'C:\CP6Backups\cp6-dev-pg',
    [scriptblock]$MemoryProbe = {
        $os = Get-CimInstance Win32_OperatingSystem -Property FreePhysicalMemory,TotalVisibleMemorySize
        [pscustomobject]@{
            FreeMemoryMiB = [math]::Floor($os.FreePhysicalMemory / 1024)
            TotalMemoryMiB = [math]::Floor($os.TotalVisibleMemorySize / 1024)
        }
    },
    [scriptblock]$SqlProbe = {
        # 每次单独启动 psql，拒绝只读、恢复中或错误目标。
        $query = "SELECT current_database()='cp6_dev_pg' AND current_user='cp6_dev_backup' AND NOT pg_is_in_recovery() AND current_setting('transaction_read_only')='off' AND pg_has_role(current_user,'pg_read_all_data','USAGE')"
        (Invoke-Cp6PgTool -ContainerId $ContainerId -Account cp6_dev_backup -Probe -Sql $query) -ceq 't'
    },
    [scriptblock]$SleepAction = { param([int]$Seconds) Start-Sleep -Seconds $Seconds }
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Cp6.DevPostgres.psm1')
if ($EvidencePath) { Assert-Cp6DevEvidence -Path $EvidencePath -Name 'backup-readiness.json' }
Assert-Cp6DevContainer -ContainerId $ContainerId
if ([string]::IsNullOrWhiteSpace($env:CP6_DEV_DB_BACKUP_PASSWORD)) { throw '缺少 DEV 备份配置。' }
$started = [DateTime]::UtcNow
$timer = [Diagnostics.Stopwatch]::StartNew()
$samples = [Collections.Generic.List[object]]::new()
$consecutive = 0
function Write-ReadinessEvidence([string]$Status, [string]$Reason) {
    $result = [pscustomobject]@{
        schemaVersion = 2
        environment = 'cp6-dev'
        database = 'cp6_dev_pg'
        status = $Status
        reason = $Reason
        startedAtUtc = $started.ToString('o')
        completedAtUtc = [DateTime]::UtcNow.ToString('o')
        policy = @{
            minimumFreeMemoryMiB = $MinimumFreeMemoryMiB
            requiredConsecutiveSuccesses = $RequiredConsecutiveSuccesses
            maxWaitSeconds = $MaxWaitSeconds
            pollIntervalSeconds = $PollIntervalSeconds
            sqlLoginTimeoutSeconds = 5
            sqlQueryTimeoutSeconds = 5
        }
        samples = $samples.ToArray()
    }
    if ($EvidencePath) {
        Write-Cp6DevEvidence -Path $EvidencePath -Name 'backup-readiness.json' -Value $result
    }
    return $result
}
$limit = [math]::Ceiling($MaxWaitSeconds / [double]$PollIntervalSeconds)
for ($poll = 0; $poll -le $limit; $poll++) {
    $snapshot = & $MemoryProbe
    if (!$snapshot -or !$snapshot.PSObject.Properties['FreeMemoryMiB'] -or !$snapshot.PSObject.Properties['TotalMemoryMiB'] -or
        $null -eq $snapshot.FreeMemoryMiB -or $snapshot.FreeMemoryMiB -lt 0 -or $snapshot.TotalMemoryMiB -le 0 -or
        $snapshot.FreeMemoryMiB -gt $snapshot.TotalMemoryMiB) {
        Write-ReadinessEvidence failed '内存探针数据无效。' | Out-Null
        throw '内存探针须返回有效的 FreeMemoryMiB 和 TotalMemoryMiB。'
    }
    $safe = [long]$snapshot.FreeMemoryMiB -ge $MinimumFreeMemoryMiB
    $ok = $false
    if ($safe) {
        # 目标、空间或权限不明必须立即停止，只有实际登录探针可重试。
        Assert-Cp6DevContainer -ContainerId $ContainerId
        Assert-Cp6DevResources -BackupRoot $BackupRoot
        Assert-Cp6DevRoles -ContainerId $ContainerId
        try {
            $answer = & $SqlProbe
            $ok = $answer -is [bool] -and $answer
        } catch [IO.InvalidDataException] {
            # 登录子进程前后发现端点或引擎不符时，不能按瞬时登录失败继续轮询。
            throw
        } catch { $ok = $false }
    }
    if ($ok) { $consecutive++ } else { $consecutive = 0 }
    $samples.Add([pscustomobject]@{
        sampledAtUtc = [DateTime]::UtcNow.ToString('o')
        freeMemoryMiB = $snapshot.FreeMemoryMiB
        totalMemoryMiB = $snapshot.TotalMemoryMiB
        freeMemoryPercent = [math]::Round(100 * $snapshot.FreeMemoryMiB / $snapshot.TotalMemoryMiB,2)
        memoryReady = $safe
        sqlReady = $ok
        consecutiveSuccesses = $consecutive
    })
    Write-Host "DEV 可用内存 $($snapshot.FreeMemoryMiB) MiB，PostgreSQL 连续登录 $consecutive/$RequiredConsecutiveSuccesses。"
    if ($consecutive -ge $RequiredConsecutiveSuccesses -and ($MaxWaitSeconds -eq 0 -or $timer.Elapsed.TotalSeconds -le $MaxWaitSeconds)) {
        return Write-ReadinessEvidence passed '内存和连续独立登录均达标。'
    }
    $remaining = $MaxWaitSeconds - $timer.Elapsed.TotalSeconds
    if ($poll -eq $limit -or $remaining -le 0) { break }
    & $SleepAction ([math]::Min($PollIntervalSeconds,[math]::Ceiling($remaining)))
}
Write-ReadinessEvidence failed '超时前未满足内存和连续登录要求。' | Out-Null
throw 'DEV 备份就绪检查失败，禁止迁移。'
