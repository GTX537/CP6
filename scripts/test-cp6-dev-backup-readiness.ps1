[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$gate = Join-Path $PSScriptRoot 'Wait-Cp6DevBackupReadiness.ps1'
function Assert-Failure([scriptblock]$Action, [string]$Expected) {
    try { & $Action | Out-Null }
    catch {
        if ($_.Exception.Message.Contains($Expected)) { return }
        throw '就绪探针未返回约定的错误。'
    }
    throw '不安全的就绪探针被错误放行。'
}
$sample = @{ FreeMemoryMiB = 3072; TotalMemoryMiB = 16384 }
$counter = @{ Sleep = 0; Login = 0 }
$options = @{
    ContainerId = 'a' * 64
    MaxWaitSeconds = 60
    MemoryProbe = { [pscustomobject]$sample }.GetNewClosure()
    SqlProbe = { $counter.Login++; $true }.GetNewClosure()
    SleepAction = { $counter.Sleep++ }.GetNewClosure()
}
$path = Join-Path ([IO.Path]::GetTempPath()) ("cp6-dev-readiness-" + [guid]::NewGuid().ToString('N') + '.json')
$env:CP6_DEV_DB_BACKUP_PASSWORD = $null
try {
    Assert-Failure { & $gate @options } '缺少 DEV 备份配置'
    $env:CP6_DEV_DB_BACKUP_PASSWORD = [guid]::NewGuid().ToString('N')
    $ready = & $gate @options
    if ($ready.status -ne 'passed' -or $ready.samples.Count -ne 3 -or $counter.Sleep -ne 2 -or $counter.Login -ne 3) {
        throw '未取得三次连续独立登录。'
    }
    $memory = [Collections.Generic.Queue[int]]::new([int[]]@(768,2048,2048,2048,2048,2048))
    $logins = [Collections.Generic.Queue[bool]]::new([bool[]]@($true,$false,$true,$true,$true))
    $options.MemoryProbe = { [pscustomobject]@{ FreeMemoryMiB = $memory.Dequeue(); TotalMemoryMiB = 16384 } }.GetNewClosure()
    $options.SqlProbe = { $logins.Dequeue() }.GetNewClosure()
    $ready = & $gate @options
    if ($ready.samples.Count -ne 6 -or $ready.samples[0].sqlReady -or $ready.samples[2].consecutiveSuccesses -ne 0 -or $logins.Count -ne 0) {
        throw '低内存和瞬时登录失败必须重置连续计数。'
    }
    $options.MemoryProbe = { [pscustomobject]@{ FreeMemoryMiB = 768; TotalMemoryMiB = 16384 } }
    $options.SqlProbe = { $counter.Login++; $true }.GetNewClosure()
    $options.MaxWaitSeconds = 20
    Assert-Failure { & $gate @options -EvidencePath $path } '就绪检查失败'
    $failed = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($failed.status -ne 'failed' -or $failed.samples.Count -ne 3 -or $counter.Login -ne 3) {
        throw '低内存期间不得访问数据库。'
    }
    $options.MemoryProbe = { [pscustomobject]@{ FreeMemoryMiB = 4096 } }
    Assert-Failure { & $gate @options } 'FreeMemoryMiB'
    $options.MemoryProbe = { [pscustomobject]$sample }.GetNewClosure()
    $options.SqlProbe = { throw 'synthetic-error-detail' }
    Assert-Failure { & $gate @options -EvidencePath $path } '就绪检查失败'
    if ((Get-Content -LiteralPath $path -Raw).Contains('synthetic-error-detail')) { throw '证据泄漏了原始异常。' }
    Write-Host 'DEV PostgreSQL 就绪门禁 6 项通过。'
}
finally {
    $env:CP6_DEV_DB_BACKUP_PASSWORD = $null
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
}
