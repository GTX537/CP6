[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$lab = Join-Path $PSScriptRoot 'Invoke-Cp6LabEnvironment.ps1'
function Assert-DevRejection([hashtable]$Options) {
    try { & $lab -Environment dev -Action Config @Options | Out-Null }
    catch {
        if ($_.Exception.Message -match 'DEV.*PostgreSQL') { return }
        throw 'DEV 未在读取部署配置前拒绝错误的数据库类型或目标。'
    }
    throw 'DEV 接受了错误的数据库类型或目标。'
}
Assert-DevRejection @{ DatabaseProvider = 'SqlServer' }
Assert-DevRejection @{ DatabaseProvider = 'other' }
Assert-DevRejection @{ SqlHost = 'host.docker.internal' }
Assert-DevRejection @{ SqlPort = 1433 }
Assert-DevRejection @{ SqlHost = 'localhost\KOUSQLSERVER' }
$env:Database__Provider = 'SqlServer'
try { Assert-DevRejection @{} } finally { $env:Database__Provider = $null }
$env:ConnectionStrings__DefaultConnection = 'Server=localhost;Initial Catalog=CP6_DEV'
try { Assert-DevRejection @{} } finally { $env:ConnectionStrings__DefaultConnection = $null }
Write-Host 'DEV 数据库类型和地址拒绝测试通过，共 7 种情形。'
