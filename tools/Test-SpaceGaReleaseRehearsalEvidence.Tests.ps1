param([string]$ExportValidManifestPath)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SpaceGaHistoricalTestFixture.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$validator = Join-Path $PSScriptRoot 'Test-SpaceGaReleaseRehearsalEvidence.ps1'
$hostExecutable = (Get-Process -Id $PID).Path
$passed = 0

function New-RehearsalEvidence([string]$Id) {
    return [pscustomobject]@{
        uri = "urn:cp6-space-ga-evidence:test:rehearsal:$Id"
        sha256 = '1' * 64
        acceptedBy = 'Zhang Wei'
        acceptedAtUtc = '2026-08-27T15:05:00Z'
    }
}

function New-ValidRehearsalManifest {
    return [pscustomobject]@{
        schemaVersion = 1
        programId = 'CP6_SPACE_STUDIO_V1_CORE_GA'
        deliveryMode = 'SoloDeveloper'
        evidenceClass = 'WP8_RELEASE_REHEARSAL'
        conclusion = 'Pass'
        ownerName = 'Zhang Wei'
        executedAtUtc = '2026-08-27T15:00:00Z'
        applicationCommitSha = 'a' * 40
        sourceSetSha256 = 'b' * 64
        goldenDatasetSha256 = 'c' * 64
        workerEnvironmentSha256 = 'd' * 64
        environment = [pscustomobject]@{
            mode = 'ControlledReleaseRehearsal'
            deploymentClass = 'LocalControlledNonProduction'
            databaseEngine = 'SQLServer'
            wmsSystem = 'CP6_WMS'
            wmsAdapter = 'CP6.Space.Infrastructure.Cp6SpaceWmsAdapter'
            cp6WmsDataSourceKind = 'Real'
            controlledFaultInjection = $true
            publishedViewerOnly = $true
            signedJwtHttpSecurity = $true
            secretsByReferenceOnly = $true
        }
        results = [pscustomobject]@{
            cadDwgDxfEndToEndPassed = $true
            threeAuthoringPathsPassed = $true
            publishAndWmsPassed = $true
            publishedDraftIsolationPassed = $true
            recoveryPassed = $true
            securityNegativePassed = $true
            noDuplicateWrites = $true
        }
        recovery = [pscustomobject]@{
            automaticRecoveryMaxMinutes = 12
            manualRecoveryMaxMinutes = 180
            oldPublishedRemainedAvailable = $true
        }
        defects = [pscustomobject]@{
            s1Open = 0
            s2Open = 0
            blockingS3Open = 0
        }
        evidence = [pscustomobject]@{
            execution = New-RehearsalEvidence 'execution'
            publishWms = New-RehearsalEvidence 'publish-wms'
            viewer = New-RehearsalEvidence 'viewer'
            recovery = New-RehearsalEvidence 'recovery'
            security = New-RehearsalEvidence 'security'
        }
        boundaries = [pscustomobject]@{
            productionDataClaimed = $false
            productionWmsClaimed = $false
            productionDeploymentPerformed = $false
            pilotRequired = $false
            distinctPersonReviewRequired = $false
        }
        selfReview = [pscustomobject]@{
            acceptedBy = 'Zhang Wei'
            acceptedAtUtc = '2026-08-27T15:05:00Z'
            repeatable = $true
            distinctPersonReviewRequired = $false
        }
    }
}

function New-HistoricalRehearsalManifest([string]$Commit) {
    $paths = @(
        'CP6.Space.Infrastructure/SpacePublishOrchestrator.cs',
        'CP6.Space.Infrastructure/SpacePublishOrchestrator.Execution.cs',
        'CP6.Space.Infrastructure/Cp6SpaceWmsAdapter.cs',
        'CP6.WebApi/Middleware/SpaceExecutionContextMiddleware.cs',
        'CP6.Space.IntegrationTests/SpacePublishOrchestratorSqlServerTests.cs',
        'CP6.Space.IntegrationTests/Cp6SpaceWmsAdapterSqlServerTests.cs',
        'CP6.Space.IntegrationTests/SpaceDesignSceneSqlServerTests.cs',
        'CP6.Space.IntegrationTests/SpaceReleaseRehearsalRecoverySqlServerTests.cs',
        'CP6.Tests/Space/SpaceReleaseRehearsalHttpSecurityTests.cs',
        'tools/Invoke-SpaceGaReleaseRehearsal.ps1')
    $ga = 'docs/space/acceptance/v1.3-ga'
    $cad = & git -C $repo show "${Commit}:$ga/cad-start-formal-evidence-v1.0.0.json" |
        Out-String | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw "历史 CAD 基线缺失 $Commit。" }
    $threePath = & git -C $repo show "${Commit}:$ga/three-path-formal-evidence-v1.0.0.json" |
        Out-String | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw "历史三路径基线缺失 $Commit。" }
    $manifest = New-ValidRehearsalManifest
    $manifest.applicationCommitSha = $Commit
    $manifest.sourceSetSha256 = $cad.sourceSetSha256
    $manifest.goldenDatasetSha256 = $cad.goldenDatasetSha256
    $manifest.workerEnvironmentSha256 = $threePath.workerEnvironmentSha256
    $manifest | Add-Member -NotePropertyName sources -NotePropertyValue @(
        Get-SpaceGaTestSources $repo $Commit $paths)
    return $manifest
}

if (![string]::IsNullOrWhiteSpace($ExportValidManifestPath)) {
    $exportPath = [System.IO.Path]::GetFullPath($ExportValidManifestPath)
    [void](New-Item -ItemType Directory -Path (Split-Path -Parent $exportPath) -Force)
    New-HistoricalRehearsalManifest (Get-SpaceGaTestCommit $repo) | ConvertTo-Json -Depth 100 |
        Set-Content -LiteralPath $exportPath -Encoding UTF8
    exit 0
}

function New-RehearsalTestManifest {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][scriptblock]$Mutation
    )
    $manifest = New-ValidRehearsalManifest
    & $Mutation $manifest
    $path = Join-Path $tempDirectory "$Name.json"
    $manifest | ConvertTo-Json -Depth 100 |
        Set-Content -LiteralPath $path -Encoding UTF8
    return $path
}

function Invoke-RehearsalCase {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$ManifestPath,
        [Parameter(Mandatory)][bool]$ShouldPass,
        [string]$ExpectedError,
        [string]$ExpectedOwnerName,
        [bool]$AllowTestFixtures = $true,
        [string]$ValidatorPath = $validator,
        [string]$ExpectedSourcePath
    )
    $args = @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $ValidatorPath,
        '-ManifestPath', $ManifestPath)
    if ($AllowTestFixtures) { $args += '-AllowTestFixtures' }
    if (![string]::IsNullOrWhiteSpace($ExpectedOwnerName)) {
        $args += @('-ExpectedOwnerName', $ExpectedOwnerName)
    }
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $hostExecutable @args 2>&1 | Out-String
        $exitCode = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $old }
    if ($ShouldPass -and $exitCode -ne 0) {
        throw "$Name should pass but exited $exitCode.`n$output"
    }
    if (!$ShouldPass -and $exitCode -eq 0) {
        throw "$Name should fail but exited 0.`n$output"
    }
    if (!$ShouldPass -and $output -notmatch [regex]::Escape($ExpectedError)) {
        throw "$Name did not report '$ExpectedError'.`n$output"
    }
    if ($ExpectedSourcePath -and $output -cnotmatch [regex]::Escape($ExpectedSourcePath)) {
        throw "$Name 未报告指定源码 $ExpectedSourcePath。`n$output"
    }
    $script:passed++
    $global:LASTEXITCODE = 0
}

$tempDirectory = Join-Path $PSScriptRoot (
    'test-fixtures/.tmp-rehearsal-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $tempDirectory)
try {
    $validPath = New-RehearsalTestManifest 'valid' { param($manifest) }
    Invoke-RehearsalCase -Name 'valid controlled rehearsal' `
        -ManifestPath $validPath -ShouldPass $true

    Invoke-RehearsalCase -Name 'formal mode rejects test evidence' `
        -ManifestPath $validPath -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_EVIDENCE_SYNTHETIC' `
        -AllowTestFixtures $false

    $ownerPath = New-RehearsalTestManifest 'owner' {
        param($manifest); $manifest.ownerName = '00001'
    }
    Invoke-RehearsalCase -Name 'owner must be real' `
        -ManifestPath $ownerPath -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_OWNER_INVALID'

    Invoke-RehearsalCase -Name 'owner matches WP8 owner' `
        -ManifestPath $validPath -ShouldPass $false `
        -ExpectedOwnerName 'Different Person' `
        -ExpectedError 'SPACE_GA_REHEARSAL_OWNER_MISMATCH'

    $environmentPath = New-RehearsalTestManifest 'environment' {
        param($manifest); $manifest.environment.publishedViewerOnly = $false
    }
    Invoke-RehearsalCase -Name 'Published-only environment is required' `
        -ManifestPath $environmentPath -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_ENVIRONMENT_INVALID'

    $wrongEngine = New-RehearsalTestManifest 'wrong-engine' {
        param($manifest); $manifest.environment.databaseEngine = 'PostgreSQL'
    }
    Invoke-RehearsalCase -Name '旧版不接受 PostgreSQL 引擎' `
        -ManifestPath $wrongEngine -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_ENVIRONMENT_INVALID'

    $wrongVersion = New-RehearsalTestManifest 'wrong-version' {
        param($manifest); $manifest.schemaVersion = 2
    }
    Invoke-RehearsalCase -Name '旧原件仅改版本号不能成为新版' `
        -ManifestPath $wrongVersion -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_SCHEMA_INVALID'

    $mixed = New-RehearsalTestManifest 'mixed' {
        param($manifest)
        $manifest | Add-Member -NotePropertyName databaseEngine -NotePropertyValue 'PostgreSQL'
        $manifest | Add-Member -NotePropertyName evidenceKind -NotePropertyValue 'Synthetic'
    }
    Invoke-RehearsalCase -Name '拒绝新旧引擎身份并存' `
        -ManifestPath $mixed -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_SCHEMA_INVALID'

    $resultPath = New-RehearsalTestManifest 'result' {
        param($manifest); $manifest.results.publishAndWmsPassed = $false
    }
    Invoke-RehearsalCase -Name 'all release results pass' `
        -ManifestPath $resultPath -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_RESULT_FAILED'

    $recoveryPath = New-RehearsalTestManifest 'recovery' {
        param($manifest); $manifest.recovery.automaticRecoveryMaxMinutes = 16
    }
    Invoke-RehearsalCase -Name 'recovery threshold is enforced' `
        -ManifestPath $recoveryPath -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_RECOVERY_FAILED'

    $defectPath = New-RehearsalTestManifest 'defect' {
        param($manifest); $manifest.defects.s1Open = 1
    }
    Invoke-RehearsalCase -Name 'blocking defects are closed' `
        -ManifestPath $defectPath -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_DEFECTS_OPEN'

    $boundaryPath = New-RehearsalTestManifest 'production-boundary' {
        param($manifest)
        $manifest.boundaries.productionDeploymentPerformed = $true
    }
    Invoke-RehearsalCase -Name 'controlled rehearsal is not deployment' `
        -ManifestPath $boundaryPath -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_BOUNDARY_INVALID'

    $evidenceOwnerPath = New-RehearsalTestManifest 'evidence-owner' {
        param($manifest); $manifest.evidence.viewer.acceptedBy = 'Different Person'
    }
    Invoke-RehearsalCase -Name 'Owner accepts evidence' `
        -ManifestPath $evidenceOwnerPath -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_EVIDENCE_OWNER_INVALID'

    $timePath = New-RehearsalTestManifest 'evidence-time' {
        param($manifest); $manifest.evidence.security.acceptedAtUtc = '2026-08-27T14:00:00Z'
    }
    Invoke-RehearsalCase -Name 'evidence follows execution' `
        -ManifestPath $timePath -ShouldPass $false `
        -ExpectedError 'SPACE_GA_REHEARSAL_EVIDENCE_TIME_INVALID'

    # 这对父子提交在十份源码中仅修改了发布编排测试。以下用例均走正式校验。
    $after = 'b619ddb90c4e08e9704744c35fb278b273718166'
    $before = & git -C $repo rev-parse --verify "$after^"
    if ($LASTEXITCODE -ne 0) { throw '缺少发布测试变更之前的版本。' }
    $history = New-SpaceGaHistoricalTestFixture -Parent $tempDirectory -Commit $after -RehearsalOnly
    $formal = @{
        ValidatorPath = Join-Path $history 'tools/Test-SpaceGaReleaseRehearsalEvidence.ps1'
        AllowTestFixtures = $false
    }
    foreach ($commit in @($after, $before)) {
        $sample = New-HistoricalRehearsalManifest $commit
        foreach ($item in $sample.evidence.PSObject.Properties.Value) {
            $item.uri = $item.uri.Replace(':test:', ':integration:')
        }
        $path = Join-Path $history "rehearsal-$commit.json"
        $sample | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $path -Encoding UTF8
        if ($commit -eq $after) {
            Invoke-RehearsalCase @formal -Name '演练十份源码与场景版本一致' `
                -ManifestPath $path -ShouldPass $true

            $sample.sources[0].gitBlobOid = $sample.sources[1].gitBlobOid
            $sample | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $path -Encoding UTF8
            Invoke-RehearsalCase @formal -Name '拒绝错配的受测源码对象' `
                -ManifestPath $path -ShouldPass $false -ExpectedError 'SPACE_GA_REHEARSAL_SOURCE_COMMIT_DRIFT'

            $sample.sources = @($sample.sources[1..9])
            $sample | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $path -Encoding UTF8
            Invoke-RehearsalCase @formal -Name '拒绝只有九份源码的演练' `
                -ManifestPath $path -ShouldPass $false -ExpectedError 'SPACE_GA_REHEARSAL_SOURCE_SET_INVALID'
        }
        else {
            Invoke-RehearsalCase @formal -Name '发布测试变更后拒绝旧清单' `
                -ManifestPath $path -ShouldPass $false -ExpectedError 'SPACE_GA_REHEARSAL_SOURCE_HEAD_DRIFT' `
                -ExpectedSourcePath 'CP6.Space.IntegrationTests/SpacePublishOrchestratorSqlServerTests.cs'
        }
    }

    [ordered]@{
        suite = 'CP6_SPACE_GA_RELEASE_REHEARSAL_EVIDENCE'
        passed = $passed
        failed = 0
    } | ConvertTo-Json -Compress
}
finally {
    if (Test-Path -LiteralPath $tempDirectory) {
        [System.IO.Directory]::Delete($tempDirectory, $true)
    }
}
