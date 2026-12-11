#Requires -Version 7.4
[CmdletBinding()]
param(
    [string]$SourceRef = 'origin/main',
    [Parameter(Mandatory)][string]$WorkDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][ValidateRange(1024, 65535)][int]$Port,
    [Parameter(Mandatory)][string]$DotnetRoot,
    [string]$PgBinDirectory
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PgBaseline.Common.ps1')

$repository = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$git = Get-PgBaselineTool 'git' ''
$gitArgs = @('-c', 'core.longpaths=true', '-C', $repository)
$sha = (Invoke-PgBaselineProcess $git ($gitArgs + @('rev-parse', '--verify', '--end-of-options', "$SourceRef^{commit}"))).Trim()
Invoke-PgBaselineProcess $git ($gitArgs + @('merge-base', '--is-ancestor', $sha, 'refs/remotes/origin/main')) | Out-Null
$portProbe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $Port)
$portProbe.ExclusiveAddressUse = $true
try {
    $portProbe.Start()
} catch [Net.Sockets.SocketException] {
    throw "无法绑定 PostgreSQL 回环端口 $Port。$($_.Exception.Message)"
} finally {
    $portProbe.Stop()
}

$dotnetPath = (Resolve-Path -LiteralPath $DotnetRoot).Path
$dotnet = Get-PgBaselineTool 'dotnet' $dotnetPath
$work = [IO.Directory]::CreateDirectory($WorkDirectory).FullName
$runId = 'pg-baseline-' + [guid]::NewGuid().ToString('N')
$runLog = [IO.Directory]::CreateDirectory((Join-Path $work "$runId-logs")).FullName
$temp = [IO.Directory]::CreateDirectory((Join-Path $work $runId)).FullName
$cluster = $null
$clusterRoot = Join-Path $temp 'pg'
try {
    $source = Join-Path $temp 'source'
    $archive = Join-Path $temp 'source.zip'
    Invoke-PgBaselineProcess $git ($gitArgs + @('archive', '--format=zip', "--output=$archive", $sha)) `
        -LogFile (Join-Path $runLog 'git-archive.log') | Out-Null
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $source)
    Remove-Item -LiteralPath $archive -Force

    $buildTemp = [IO.Directory]::CreateDirectory((Join-Path $temp 'build-temp')).FullName
    $variables = @{
        DOTNET_ROOT = $dotnetPath
        TEMP = $buildTemp
        TMP = $buildTemp
        TMPDIR = $buildTemp
        DOTNET_CLI_USE_MSBUILD_SERVER = '0'
        MSBUILDDISABLENODEREUSE = '1'
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_NOLOGO = '1'
    }
    $build = Join-Path $temp 'build'
    $publish = Join-Path $temp 'publish'
    $project = 'CP6.WebApi/CP6.WebApi.csproj'
    $buildArgs = @($project, '--artifacts-path', $build, '--disable-build-servers', '-m:1', '-nodeReuse:false')
    Invoke-PgBaselineProcess $dotnet (@('restore') + $buildArgs) $variables $source `
        (Join-Path $runLog 'restore.log') -InheritEnvironment -StopOnNugetUnauthorized | Out-Null
    Invoke-PgBaselineProcess $dotnet (@('publish') + $buildArgs + @('--no-restore', '-c', 'Release',
        '-o', $publish, '-p:BuildInParallel=false', '-p:UseSharedCompilation=false')) $variables $source `
        (Join-Path $runLog 'publish.log') -InheritEnvironment | Out-Null

    $cluster = Start-PgBaselineCluster $clusterRoot $Port $PgBinDirectory $runLog
    $db = 'cp6_baseline'
    Invoke-PgBaselineSql $cluster postgres @('-c', "CREATE DATABASE $db TEMPLATE template0") | Out-Null
    Invoke-PgBaselineInit $cluster $db $dotnetPath (Join-Path $publish 'CP6.WebApi.dll') `
        (Join-Path $temp 'app') (Join-Path $runLog 'database-init.log')
    Export-PgBaselineArtifact $cluster $db $sha $source $OutputDirectory $PgBinDirectory
} finally {
    if ($cluster) { Stop-PgBaselineCluster $cluster }
    if (!(Test-Path -LiteralPath (Join-Path $clusterRoot 'data/postmaster.pid'))) {
        Remove-PgBaselineDirectory $temp $work
    }
}
