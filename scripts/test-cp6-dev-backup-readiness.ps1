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
$module = Import-Module "$PSScriptRoot/Cp6.DevPostgres.psm1" -PassThru
& $module {
    function script:Get-Cp6DevTarget { 'a' * 64 }
    function script:Get-Cp6DevMemoryMiB { 4096 }
    function script:Invoke-Cp6PgTool { 't' }
}
$priorContext = @($env:PIPELINE_WORKSPACE,$env:BUILD_BUILDID,$env:SYSTEM_STAGEATTEMPT)
$priorStorage = @($env:CP6_DEV_DOCKER_DATA_PATH,$env:CP6_DEV_DUMP_MIB,$env:CP6_DEV_RESTORE_MIB)
$env:CP6_DEV_DOCKER_DATA_PATH = [IO.Path]::GetTempPath()
$env:CP6_DEV_DUMP_MIB = '1'
$env:CP6_DEV_RESTORE_MIB = '1'
$options.BackupRoot = Join-Path $env:CP6_DEV_DOCKER_DATA_PATH 'cp6-dev-pg'
$env:PIPELINE_WORKSPACE = Join-Path ([IO.Path]::GetTempPath()) ("cp6-dev-readiness-" + [guid]::NewGuid().ToString('N'))
$env:BUILD_BUILDID = '74'
$env:SYSTEM_STAGEATTEMPT = '1'
$path = Join-Path $env:PIPELINE_WORKSPACE 'cp6-dev-evidence/run-74/attempt-1/backup-readiness.json'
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
    $priorHost = $env:DOCKER_HOST
    try {
        $env:DOCKER_HOST = 'npipe:////./pipe/other'
        $options.SqlProbe = { Assert-Cp6DevEngine }
        $sleeps = $counter.Sleep
        Assert-Failure { & $gate @options } 'Docker 端点'
        if ($counter.Sleep -ne $sleeps) { throw '引擎不符禁止按登录失败重试。' }
    } finally { $env:DOCKER_HOST = $priorHost }
    $options.SqlProbe = { throw 'synthetic-error-detail' }
    Assert-Failure { & $gate @options -EvidencePath $path } '证据'
    $env:SYSTEM_STAGEATTEMPT = '2'
    $path = Join-Path $env:PIPELINE_WORKSPACE 'cp6-dev-evidence/run-74/attempt-2/backup-readiness.json'
    Assert-Failure { & $gate @options -EvidencePath $path } '就绪检查失败'
    if ((Get-Content -LiteralPath $path -Raw).Contains('synthetic-error-detail')) { throw '证据泄漏了原始异常。' }
    Write-Host 'DEV PostgreSQL 就绪门禁、拒绝覆盖和轮次隔离通过。'
}
finally {
    $env:CP6_DEV_DB_BACKUP_PASSWORD = $null
    $env:PIPELINE_WORKSPACE,$env:BUILD_BUILDID,$env:SYSTEM_STAGEATTEMPT = $priorContext
    $env:CP6_DEV_DOCKER_DATA_PATH,$env:CP6_DEV_DUMP_MIB,$env:CP6_DEV_RESTORE_MIB = $priorStorage
    Remove-Module -ModuleInfo $module
}
