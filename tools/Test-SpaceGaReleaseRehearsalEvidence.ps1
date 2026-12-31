param(
    [Parameter(Mandatory)][string]$ManifestPath,
    [string]$ExpectedOwnerName,
    [switch]$AllowTestFixtures,
    [switch]$PostgreSqlCandidate
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SpaceGaJson.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$repoFullPath = [System.IO.Path]::GetFullPath($repo).TrimEnd(
    [System.IO.Path]::DirectorySeparatorChar,
    [System.IO.Path]::AltDirectorySeparatorChar)
$repoPrefix = $repoFullPath + [System.IO.Path]::DirectorySeparatorChar
$manifestFullPath = [System.IO.Path]::GetFullPath($ManifestPath)
$errors = [System.Collections.Generic.List[string]]::new()

function Fail-Rehearsal([string]$Message) { $errors.Add($Message) }
function Test-RehearsalText($Value) {
    return $null -ne $Value -and
        ![string]::IsNullOrWhiteSpace([string]$Value)
}
function Test-RehearsalSha($Value) {
    return [string]$Value -match '^[a-fA-F0-9]{64}$'
}
function Test-RehearsalGitOid($Value) {
    return [string]$Value -match '^[a-fA-F0-9]{40}$'
}
function Test-RehearsalPerson($Value) {
    if (!(Test-RehearsalText $Value) -or ([string]$Value).Length -gt 200) {
        return $false
    }
    $name = ([string]$Value).Trim()
    if ($name -match '^\d+$') { return $false }
    return $name -notmatch (
        '^(?i:tbd|pending|unknown|n/?a|owner|team|product|qa|wms|' +
        'admin|administrator|test|demo|simulated|\u5f85\u5b9a|' +
        '\u672a\u5b9a|\u8d1f\u8d23\u4eba|\u56e2\u961f)$')
}
function ConvertTo-RehearsalUtc($Value) {
    if ([string]$Value -notmatch (
        '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?Z$')) {
        return $null
    }
    try {
        $parsed = [DateTimeOffset]::Parse(
            [string]$Value,
            [System.Globalization.CultureInfo]::InvariantCulture,
            [System.Globalization.DateTimeStyles]::RoundtripKind)
        if ($parsed.Offset -ne [TimeSpan]::Zero) { return $null }
        return $parsed
    }
    catch { return $null }
}
function ConvertTo-RehearsalNumber($Value) {
    if ($null -eq $Value) { return $null }
    [double]$number = 0
    if (![double]::TryParse(
        [string]$Value,
        [System.Globalization.NumberStyles]::Float,
        [System.Globalization.CultureInfo]::InvariantCulture,
        [ref]$number)) { return $null }
    return $number
}
function ConvertTo-RehearsalInteger($Value) {
    if ($null -eq $Value) { return $null }
    [long]$number = 0
    if (![long]::TryParse(
        [string]$Value,
        [System.Globalization.NumberStyles]::Integer,
        [System.Globalization.CultureInfo]::InvariantCulture,
        [ref]$number)) { return $null }
    return $number
}
function Test-RehearsalEvidence {
    param(
        [Parameter(Mandatory)][string]$Id,
        $Evidence,
        [Parameter(Mandatory)][string]$OwnerName,
        [Parameter(Mandatory)][DateTimeOffset]$ExecutedAt
    )

    $uri = [string]$Evidence.uri
    $sha = [string]$Evidence.sha256
    $acceptedBy = [string]$Evidence.acceptedBy
    $acceptedAt = ConvertTo-RehearsalUtc $Evidence.acceptedAtUtc
    if (!(Test-RehearsalText $uri)) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_URI_REQUIRED: $Id requires an evidence URI."
        return
    }
    if (!(Test-RehearsalSha $sha)) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_SHA_INVALID: $Id requires a SHA-256."
    }
    if (!(Test-RehearsalPerson $acceptedBy) -or
        !$acceptedBy.Equals($OwnerName, [System.StringComparison]::OrdinalIgnoreCase)) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_OWNER_INVALID: $Id must be accepted by the DeliveryOwner."
    }
    if ($null -eq $acceptedAt -or $acceptedAt -lt $ExecutedAt -or
        $acceptedAt -gt [DateTimeOffset]::UtcNow.AddMinutes(5)) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_TIME_INVALID: $Id must be accepted after execution using a non-future UTC timestamp."
    }

    if ($uri -match '^[A-Za-z][A-Za-z0-9+.-]*:') {
        [Uri]$absoluteUri = $null
        if (![Uri]::TryCreate($uri, [UriKind]::Absolute, [ref]$absoluteUri)) {
            Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_URI_INVALID: $Id evidence URI is malformed."
            return
        }
        $isHttps = $absoluteUri.Scheme -eq 'https' -and
            [string]::IsNullOrWhiteSpace($absoluteUri.UserInfo)
        $isUrn = $absoluteUri.Scheme -eq 'urn' -and
            $absoluteUri.AbsoluteUri -match (
                '^urn:cp6-space-ga-evidence:[A-Za-z0-9]' +
                '[A-Za-z0-9:._-]{0,500}$')
        if (!$isHttps -and !$isUrn) {
            Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_URI_INVALID: $Id must use repository-relative, HTTPS or CP6 GA URN evidence."
        }
        elseif (!$AllowTestFixtures -and $isUrn -and
            $absoluteUri.AbsoluteUri -match ':test:') {
            Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_SYNTHETIC: $Id cannot use test evidence in formal mode."
        }
        return
    }

    if ([System.IO.Path]::IsPathRooted($uri)) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_PATH_ABSOLUTE: $Id uses an absolute path."
        return
    }
    $fullPath = [System.IO.Path]::GetFullPath((Join-Path $repo $uri))
    $normalized = $uri.Replace('\', '/')
    if (!$fullPath.StartsWith(
        $repoPrefix,
        [System.StringComparison]::OrdinalIgnoreCase)) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_PATH_ESCAPE: $Id escapes the repository."
        return
    }
    if ([System.IO.Path]::GetExtension($fullPath) -match '^(?i:\.dwg|\.dxf)$') {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_RAW_CAD_FORBIDDEN: $Id cannot reference raw CAD in Git."
        return
    }
    if (!$AllowTestFixtures -and $normalized -match '(^|/)tools/test-fixtures/') {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_SYNTHETIC: $Id cannot use a test fixture in formal mode."
        return
    }
    if (!(Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_MISSING: $Id evidence does not exist."
        return
    }
    if ((Test-RehearsalSha $sha) -and
        !((Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash.Equals(
            $sha,
            [System.StringComparison]::OrdinalIgnoreCase))) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_EVIDENCE_SHA_MISMATCH: $Id evidence hash does not match."
    }
}

# v2 仅显式核对独立候选，不能通过正式索引的 v1 入口关闭 WP8。
if ($PostgreSqlCandidate) {
    . (Join-Path $PSScriptRoot 'SpaceGaPostgreSqlRehearsal.ps1')
    Test-PgCandidate $manifestFullPath $ExpectedOwnerName $AllowTestFixtures.IsPresent
    return
}
if ([IO.Path]::GetFileName($manifestFullPath) -ceq 'rehearsal-postgresql-v2.json') {
    throw 'SPACE_GA_PG_VERSION：PostgreSQL 候选不能作为 v1 正式验收。'
}
if (!(Test-Path -LiteralPath $manifestFullPath -PathType Leaf)) {
    throw "Release rehearsal evidence manifest was not found: $manifestFullPath"
}
if (!$manifestFullPath.StartsWith(
    $repoPrefix,
    [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'Release rehearsal manifest must remain inside the repository.'
}

$manifest = Get-Content -LiteralPath $manifestFullPath -Raw |
    ConvertFrom-SpaceGaJson
if (($manifest.schemaVersion -isnot [int] -and $manifest.schemaVersion -isnot [long]) -or
    $manifest.schemaVersion -ne 1 -or
    $null -ne $manifest.PSObject.Properties['databaseEngine'] -or
    $null -ne $manifest.PSObject.Properties['evidenceKind'] -or
    $manifest.programId -ne 'CP6_SPACE_STUDIO_V1_CORE_GA' -or
    $manifest.deliveryMode -ne 'SoloDeveloper' -or
    $manifest.evidenceClass -ne 'WP8_RELEASE_REHEARSAL') {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_SCHEMA_INVALID: schema, program, delivery mode or evidence class is invalid.'
}
if ($manifest.conclusion -ne 'Pass') {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_CONCLUSION_INVALID: only a final Pass package can close WP8.'
}
$owner = [string]$manifest.ownerName
if (!(Test-RehearsalPerson $owner)) {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_OWNER_INVALID: one real DeliveryOwner is required.'
}
elseif ((Test-RehearsalPerson $ExpectedOwnerName) -and
    !$owner.Equals(
        $ExpectedOwnerName,
        [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_OWNER_MISMATCH: rehearsal owner must match the WP8 owner.'
}
$executedAt = ConvertTo-RehearsalUtc $manifest.executedAtUtc
if ($null -eq $executedAt -or
    $executedAt -gt [DateTimeOffset]::UtcNow.AddMinutes(5)) {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_TIME_INVALID: executedAtUtc must be a non-future UTC timestamp.'
    $executedAt = [DateTimeOffset]::MinValue
}
$commit = [string]$manifest.applicationCommitSha
if (!(Test-RehearsalGitOid $commit) -or
    !(Test-RehearsalSha $manifest.sourceSetSha256) -or
    !(Test-RehearsalSha $manifest.goldenDatasetSha256) -or
    !(Test-RehearsalSha $manifest.workerEnvironmentSha256)) {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_BASELINE_INVALID: commit, source set, golden dataset and Worker hashes are required.'
}
elseif (!$AllowTestFixtures) {
    & git -C $repoFullPath cat-file -e "$commit`^{commit}" 2>$null
    if ($LASTEXITCODE -ne 0) {
        Fail-Rehearsal 'SPACE_GA_REHEARSAL_COMMIT_MISSING: the tested commit is unavailable.'
    }
    else {
        & git -C $repoFullPath merge-base --is-ancestor $commit HEAD
        if ($LASTEXITCODE -ne 0) {
            Fail-Rehearsal 'SPACE_GA_REHEARSAL_COMMIT_NOT_ANCESTOR: the tested commit must be an ancestor.'
        }
    }

    $cadManifestPath = Join-Path $repo (
        'docs\space\acceptance\v1.3-ga\cad-start-formal-evidence-v1.0.0.json')
    $threePathManifestPath = Join-Path $repo (
        'docs\space\acceptance\v1.3-ga\three-path-formal-evidence-v1.0.0.json')
    $cadManifest = Get-Content -LiteralPath $cadManifestPath -Raw |
        ConvertFrom-SpaceGaJson
    $threePathManifest = Get-Content -LiteralPath $threePathManifestPath -Raw |
        ConvertFrom-SpaceGaJson
    if (!([string]$manifest.sourceSetSha256).Equals(
            [string]$cadManifest.sourceSetSha256,
            [System.StringComparison]::OrdinalIgnoreCase) -or
        !([string]$manifest.goldenDatasetSha256).Equals(
            [string]$cadManifest.goldenDatasetSha256,
            [System.StringComparison]::OrdinalIgnoreCase) -or
        !([string]$manifest.workerEnvironmentSha256).Equals(
            [string]$threePathManifest.workerEnvironmentSha256,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        Fail-Rehearsal 'SPACE_GA_REHEARSAL_BASELINE_MISMATCH: the rehearsal must reuse the accepted Source Set, Golden Dataset and Worker environment.'
    }
}
if ($manifest.environment.mode -ne 'ControlledReleaseRehearsal' -or
    $manifest.environment.deploymentClass -ne 'LocalControlledNonProduction' -or
    $manifest.environment.databaseEngine -isnot [string] -or
    $manifest.environment.databaseEngine -cne 'SQLServer' -or
    $manifest.environment.wmsSystem -ne 'CP6_WMS' -or
    $manifest.environment.wmsAdapter -ne
        'CP6.Space.Infrastructure.Cp6SpaceWmsAdapter' -or
    $manifest.environment.cp6WmsDataSourceKind -ne 'Real' -or
    $manifest.environment.controlledFaultInjection -ne $true -or
    $manifest.environment.publishedViewerOnly -ne $true -or
    $manifest.environment.signedJwtHttpSecurity -ne $true -or
    $manifest.environment.secretsByReferenceOnly -ne $true) {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_ENVIRONMENT_INVALID: controlled non-production SQL Server, the real CP6 WMS adapter, Published-only Viewer, signed-JWT HTTP security and secret references are required.'
}
$resultNames = @(
    'cadDwgDxfEndToEndPassed',
    'threeAuthoringPathsPassed',
    'publishAndWmsPassed',
    'publishedDraftIsolationPassed',
    'recoveryPassed',
    'securityNegativePassed',
    'noDuplicateWrites')
foreach ($resultName in $resultNames) {
    if ($manifest.results.$resultName -ne $true) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_RESULT_FAILED: $resultName must pass."
    }
}
$automaticMinutes = ConvertTo-RehearsalNumber (
    $manifest.recovery.automaticRecoveryMaxMinutes)
$manualMinutes = ConvertTo-RehearsalNumber (
    $manifest.recovery.manualRecoveryMaxMinutes)
if ($null -eq $automaticMinutes -or $automaticMinutes -lt 0 -or
    $automaticMinutes -gt 15 -or $null -eq $manualMinutes -or
    $manualMinutes -lt 0 -or $manualMinutes -gt 240 -or
    $manifest.recovery.oldPublishedRemainedAvailable -ne $true) {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_RECOVERY_FAILED: recovery must stay within 15/240 minutes and old Published must remain available.'
}
foreach ($severity in @('s1Open', 's2Open', 'blockingS3Open')) {
    if ((ConvertTo-RehearsalInteger $manifest.defects.$severity) -ne 0) {
        Fail-Rehearsal "SPACE_GA_REHEARSAL_DEFECTS_OPEN: $severity must be zero."
    }
}
foreach ($evidenceName in @('execution', 'publishWms', 'viewer', 'recovery', 'security')) {
    Test-RehearsalEvidence `
        -Id $evidenceName `
        -Evidence $manifest.evidence.$evidenceName `
        -OwnerName $owner `
        -ExecutedAt $executedAt
}

if (!$AllowTestFixtures) {
    $requiredSourcePaths = @(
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
    $sources = @($manifest.sources)
    $sourcePaths = @($sources | ForEach-Object {
        ([string]$_.path).Replace('\', '/')
    })
    if ($sources.Count -ne $requiredSourcePaths.Count -or
        @($sourcePaths | Sort-Object -Unique).Count -ne $sourcePaths.Count -or
        @($requiredSourcePaths | Where-Object { $_ -notin $sourcePaths }).Count -gt 0) {
        Fail-Rehearsal 'SPACE_GA_REHEARSAL_SOURCE_SET_INVALID: all release, WMS, Viewer, recovery and HTTP security sources are required exactly once.'
    }
    foreach ($source in $sources) {
        $path = ([string]$source.path).Replace('\', '/')
        $oid = [string]$source.gitBlobOid
        if ($path -notin $requiredSourcePaths -or !(Test-RehearsalGitOid $oid)) {
            Fail-Rehearsal 'SPACE_GA_REHEARSAL_SOURCE_IDENTITY_INVALID: every source needs a required path and Git blob OID.'
            continue
        }
        $commitOid = (& git -C $repoFullPath rev-parse "$commit`:$path" 2>$null |
            Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or !$commitOid.Equals(
                $oid,
                [System.StringComparison]::OrdinalIgnoreCase)) {
            Fail-Rehearsal "SPACE_GA_REHEARSAL_SOURCE_COMMIT_DRIFT: tested source identity changed: $path"
            continue
        }
        $headOid = (& git -C $repoFullPath rev-parse "HEAD`:$path" 2>$null |
            Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or !$headOid.Equals(
                $oid,
                [System.StringComparison]::OrdinalIgnoreCase)) {
            Fail-Rehearsal "SPACE_GA_REHEARSAL_SOURCE_HEAD_DRIFT: accepted rehearsal source changed after execution: $path"
        }
    }
}

$boundaries = $manifest.boundaries
if ($boundaries.productionDataClaimed -ne $false -or
    $boundaries.productionWmsClaimed -ne $false -or
    $boundaries.productionDeploymentPerformed -ne $false -or
    $boundaries.pilotRequired -ne $false -or
    $boundaries.distinctPersonReviewRequired -ne $false) {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_BOUNDARY_INVALID: controlled evidence cannot claim production data, production WMS, deployment, Pilot or multi-person review.'
}
$review = $manifest.selfReview
$reviewAt = ConvertTo-RehearsalUtc $review.acceptedAtUtc
if (!(Test-RehearsalPerson $review.acceptedBy) -or
    !([string]$review.acceptedBy).Equals(
        $owner,
        [System.StringComparison]::OrdinalIgnoreCase) -or
    $null -eq $reviewAt -or $reviewAt -lt $executedAt -or
    $reviewAt -gt [DateTimeOffset]::UtcNow.AddMinutes(5) -or
    $review.repeatable -ne $true -or
    $review.distinctPersonReviewRequired -ne $false) {
    Fail-Rehearsal 'SPACE_GA_REHEARSAL_REVIEW_INVALID: repeatable single-owner acceptance must follow execution.'
}

if ($errors.Count -gt 0) {
    throw ("Release rehearsal evidence validation failed:`n" +
        ($errors -join "`n"))
}
[ordered]@{
    programId = $manifest.programId
    evidenceClass = $manifest.evidenceClass
    conclusion = $manifest.conclusion
    ownerName = $owner
    resultCount = $resultNames.Count
} | ConvertTo-Json -Compress
