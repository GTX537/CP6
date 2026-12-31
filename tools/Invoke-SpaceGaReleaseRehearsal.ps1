param(
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$OwnerName,
    [string]$RecoveryDirectory
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SpaceGaPostgreSqlRehearsal.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$directory = [IO.Path]::GetFullPath($EvidenceDirectory)
if ([string]::IsNullOrWhiteSpace($RecoveryDirectory)) {
    throw 'SPACE_GA_PG_MISSING：尚无独立 PostgreSQL 恢复原件，P46 待验。'
}
if ([string]::IsNullOrWhiteSpace($OwnerName) -or $OwnerName -match '^\d+$|^(Synthetic|test|pending|unknown)$') {
    throw '必须指定真实交付负责人。'
}
if ([IO.Path]::GetRelativePath($repo, $directory) -notmatch '^\.\.[\\/]' -and
    [IO.Path]::GetPathRoot($directory) -eq [IO.Path]::GetPathRoot($repo)) {
    throw '演练原件必须保存在仓库外。'
}
if (Test-Path -LiteralPath $directory) {
    if (!(Test-Path -LiteralPath $directory -PathType Container) -or
        @(Get-ChildItem -LiteralPath $directory -Force).Count) {
        throw '演练目录必须为新目录或空目录。'
    }
}
$commit = Get-PgCleanCommit $repo
# 先验恢复、基线和受测版本。运行身份由既有受管夹具核实，脚本不读写连接参数。
$recovery = Read-PgRecovery $RecoveryDirectory $commit 'Controlled'
$null = Get-PgBaselines $repo 'Controlled' $OwnerName
$null = Get-PgSources $repo $commit
if ([Environment]::GetEnvironmentVariable('CP6_SPACE_TEST_PROVIDER') -cne 'PostgreSql') {
    throw 'SPACE_GA_PG_PROVIDER：请显式选择受管 PostgreSQL 空间业务库。'
}

[void][IO.Directory]::CreateDirectory($directory)
foreach ($file in 'recovery-v2.json', 'recovery-observations-v2.json') {
    [IO.File]::Copy((Join-Path $RecoveryDirectory $file), (Join-Path $directory $file))
}
if (!(Test-PgSame (Read-PgRecovery $directory $commit 'Controlled') $recovery)) {
    throw 'SPACE_GA_PG_DIGEST：演练准备期间恢复输入发生变化。'
}
foreach ($plan in (Get-PgRehearsalPlan)) {
    $arguments = @('test', (Join-Path $repo $plan.project), '--configuration', 'Release', '--nologo',
        '--filter', $plan.filter, '--results-directory', $directory, '--logger', "trx;LogFileName=$($plan.name)-v2.trx")
    # 不复制可能含连接信息的控制台输出。单独保留绑定命令、提交及 TRX 摘要的执行记录。
    & dotnet @arguments *> $null
    if ($LASTEXITCODE -ne 0) { throw "演练 $($plan.name) 返回 $LASTEXITCODE，停止生成。" }
    $null = Read-PgTestResult $directory $plan 'Controlled'
    Write-PgRunRecord $directory $plan $commit 'Controlled' $recovery.runId
}
if ((Get-PgCleanCommit $repo) -cne $commit) { throw 'SPACE_GA_PG_COMMIT：演练期间受测提交发生变化。' }
Write-PgCandidate $directory $commit 'Controlled' $OwnerName
$manifest = Join-Path $directory 'rehearsal-postgresql-v2.json'
& (Join-Path $PSScriptRoot 'Test-SpaceGaReleaseRehearsalEvidence.ps1') -ManifestPath $manifest -PostgreSqlCandidate -ExpectedOwnerName $OwnerName
