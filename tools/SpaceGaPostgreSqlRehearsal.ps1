# PostgreSQL 演练 v2 使用独立待验材料。只有原 v1 验证器处理正式 GA 清单。
. (Join-Path $PSScriptRoot 'SpaceGaPostgreSqlRecovery.ps1')

function Test-PgInteger($Value) { return $Value -is [int] -or $Value -is [long] }
function Test-PgDigest($Value) { return $Value -is [string] -and $Value -cmatch '\A[a-f0-9]{64}\z' }
function Test-PgId($Value) {
    return $Value -is [string] -and $Value -cmatch '\A[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}\z' -and
        $Value -cne [guid]::Empty.ToString()
}
function Assert-PgFile([string]$Path) {
    if (![IO.File]::Exists($Path) -or ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) -or
        [IO.FileInfo]::new($Path).Length -eq 0) {
        throw ("SPACE_GA_PG_MISSING：缺少非空原件 {0}，演练待验。" -f [IO.Path]::GetFileName($Path))
    }
}
function Get-PgHash([string]$Path) {
    Assert-PgFile $Path
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Write-PgJson([string]$Path, $Document) {
    $json = ConvertTo-Json -InputObject $Document -Depth 32
    [IO.File]::WriteAllText($Path, $json + [char]10, [Text.UTF8Encoding]::new($false))
}
function Assert-PgUniqueKeys([Text.Json.JsonElement]$Node) {
    if ($Node.ValueKind -eq 'Object') {
        $keys = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($property in $Node.EnumerateObject()) {
            if (!$keys.Add($property.Name)) { throw 'SPACE_GA_PG_JSON：原件包含重复字段。' }
            Assert-PgUniqueKeys $property.Value
        }
    } elseif ($Node.ValueKind -eq 'Array') {
        foreach ($element in $Node.EnumerateArray()) { Assert-PgUniqueKeys $element }
    }
}
function Read-PgDocument([string]$Path) {
    Assert-PgFile $Path
    $text = [IO.File]::ReadAllText($Path)
    $doc = [Text.Json.JsonDocument]::Parse($text)
    try {
        if ($doc.RootElement.ValueKind -ne 'Object') { throw 'SPACE_GA_PG_JSON：仅接受 JSON 对象。' }
        Assert-PgUniqueKeys $doc.RootElement
    } finally { $doc.Dispose() }
    return ConvertFrom-Json -InputObject $text -AsHashtable
}
function Test-PgSame($Actual, $Expected) {
    $a = ConvertTo-Json -InputObject $Actual -Depth 32 -Compress
    $b = ConvertTo-Json -InputObject $Expected -Depth 32 -Compress
    return $a.Equals($b, [StringComparison]::Ordinal)
}
function New-PgHeader($Class, $Commit, $Kind, $RunId) {
    return [ordered]@{
        schemaVersion = 2
        evidenceClass = $Class
        databaseEngine = 'PostgreSQL'
        applicationCommitSha = $Commit
        evidenceKind = $Kind
        runId = $RunId
    }
}
function Assert-PgHeader($Document, $Class, $Commit, $Kind, $RunId) {
    $expected = New-PgHeader $Class $Commit $Kind $RunId
    if (!(Test-PgId $RunId) -or $Kind -cnotin 'Synthetic', 'Controlled' -or $Document.Contains('sqlServer')) {
        throw 'SPACE_GA_PG_IDENTITY：运行标识、引擎或材料类型不符。'
    }
    foreach ($key in $expected.Keys) {
        if (!(Test-PgSame $Document[$key] $expected[$key])) {
            throw "SPACE_GA_PG_IDENTITY：$Class 的 $key 缺失或不匹配。"
        }
    }
}

function Get-PgRehearsalPlan {
    $publish = 'CP6.Space.IntegrationTests.SpacePublishOrchestratorPostgreSqlTests'
    $wms = 'CP6.Space.IntegrationTests.Cp6SpaceWmsAdapterPostgreSqlTests'
    $viewer = 'CP6.Space.IntegrationTests.SpaceDesignScenePostgreSqlTests'
    # 前两条均输出重试延迟。新增防篡改一条，P46 仍是独立必需输入。
    $integration = @(
        "$publish.Wms_timeout_keeps_production_and_automatic_retry_completes"
        "$publish.Wms_retry_rejects_tampered_persisted_mutation_before_applying"
        "$publish.Success_activates_runtime_and_partial_requires_reconciliation"
        "$publish.Historical_version_is_republished_as_new_attempt_without_rewriting_history"
        "$wms.Migration_adapter_and_transaction_contracts_close"
        "$wms.Inventory_spatial_filter_joins_container_to_its_unique_stock_owner"
        "$wms.Abc_query_translates_and_enforces_warehouse_and_half_open_window"
        "$viewer.Published_viewer_scene_uses_only_current_published_pointer"
    )
    $security = @('CP6.Tests.Space.SpaceReleaseRehearsalHttpSecurityTests.Signed_external_tokens_fail_closed_over_real_http')
    foreach ($plan in @(
        [ordered]@{name = 'integration'; project = 'CP6.Space.IntegrationTests/CP6.Space.IntegrationTests.csproj'; tests = $integration}
        [ordered]@{name = 'security'; project = 'CP6.Tests/CP6.Tests.csproj'; tests = $security}
    )) {
        $plan.filter = ($plan.tests | ForEach-Object { "FullyQualifiedName=$_" }) -join '|'
        $plan
    }
}

function Read-PgTestResult([string]$Directory, $Plan, [string]$Kind) {
    $path = Join-Path $Directory "$($Plan.name)-v2.trx"
    Assert-PgFile $path
    $xml = [xml]::new()
    $xml.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create($path, [Xml.XmlReaderSettings]::new())
    try { $xml.Load($reader) } finally { $reader.Dispose() }
    $run = $xml.DocumentElement
    $marker = $run.GetAttribute('cp6EvidenceKind')
    if (($Kind -ceq 'Synthetic' -and $marker -cne 'Synthetic') -or
        ($Kind -ceq 'Controlled' -and $run.HasAttribute('cp6EvidenceKind')) -or
        $Kind -cnotin 'Synthetic', 'Controlled') {
        throw 'SPACE_GA_PG_IDENTITY：合成 TRX 与受控运行不可互换。'
    }
    $definitions = @($run.TestDefinitions.UnitTest)
    $results = @($run.Results.UnitTestResult)
    $n = $Plan.tests.Count
    if ($run.LocalName -cne 'TestRun' -or $run.NamespaceURI -cne 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010' -or
        $run.ResultSummary.outcome -cne 'Completed' -or $definitions.Count -ne $n -or $results.Count -ne $n -or
        $run.Results.ChildNodes.Count -ne $n -or $run.TestDefinitions.ChildNodes.Count -ne $n) {
        throw "SPACE_GA_PG_COUNT：$($Plan.name) 必须有 $n 个完整定义和结果。"
    }
    $counters = $run.ResultSummary.Counters
    foreach ($key in 'total', 'executed', 'passed', 'failed', 'notExecuted') {
        $expected = if ($key -in 'failed', 'notExecuted') { '0' } else { [string]$n }
        if ($null -eq $counters -or $counters.GetAttribute($key) -cne $expected) {
            throw "SPACE_GA_PG_COUNT：$key 与 $expected 不符，禁止空集、漏跑或跳过。"
        }
    }
    foreach ($counter in $counters.Attributes) {
        if ($counter.Name -cnotin 'total', 'executed', 'passed' -and $counter.Value -cne '0') {
            throw 'SPACE_GA_PG_COUNT：存在错误、未完成或相互矛盾的计数。'
        }
    }
    $byId = @{}
    $executions = @{}
    $remaining = [Collections.Generic.HashSet[string]]::new([string[]]$Plan.tests, [StringComparer]::Ordinal)
    foreach ($def in $definitions) {
        $name = "$($def.TestMethod.className).$($def.TestMethod.name)"
        if (!(Test-PgId $def.id) -or !(Test-PgId $def.Execution.id) -or $def.name -cne $name -or
            $byId.ContainsKey($def.id) -or $executions.ContainsKey($def.Execution.id) -or !$remaining.Remove($name)) {
            throw 'SPACE_GA_PG_TEST：测试类、方法、定义或执行标识不匹配。'
        }
        $byId[$def.id] = $def
        $executions[$def.Execution.id] = $true
    }
    $delays = @()
    # 只排除夹具输出的同引擎命令诊断。错引擎、残缺行和多余摘要仍参与唯一性检查。
    $diagnostic = '^Provider=PostgreSql; Stage=[\w-]+; SQLSTATE=(?:[A-Z0-9]{5}|none); NativeCode=(?:-?[0-9]+|none); Kind=\w+\.$'
    foreach ($row in $results) {
        $def = $byId[$row.testId]
        if (!$def -or $row.executionId -cne $def.Execution.id -or $row.testName -cne $def.name -or $row.outcome -cne 'Passed') {
            throw 'SPACE_GA_PG_TEST：测试结果重复、未通过或与定义不符。'
        }
        $byId.Remove($row.testId)
        if ($Plan.name -ne 'integration') { continue }
        $lines = ([string]$row.Output.StdOut) -split '\r?\n'
        $provider = @($lines -imatch '^\s*Provider\s*=')
        $migration = @($provider -cnotmatch $diagnostic)
        if ($migration.Count -ne 1 -or $migration[0] -cnotmatch
            '^Provider=PostgreSql; Core migrations=[1-9][0-9]*; Space migrations=[1-9][0-9]*; pending=0; WP[56] owner verified; shared database\.$') {
            throw 'SPACE_GA_PG_PROVIDER：缺少受管 PostgreSQL 和双迁移历史核对记录。'
        }
        if ($row.testName -cin $Plan.tests[0..1]) {
            $metrics = @($lines -cmatch '^SPACE_GA_AUTOMATIC_RECOVERY_DELAY_SECONDS=')
            if ($metrics.Count -ne 1 -or $metrics[0] -cnotmatch '^SPACE_GA_AUTOMATIC_RECOVERY_DELAY_SECONDS=([0-9]+(?:\.[0-9]+)?)$') {
                throw 'SPACE_GA_PG_METRIC：每个重试用例必须有唯一有效的延迟。'
            }
            $seconds = [double]::Parse($Matches[1], [Globalization.CultureInfo]::InvariantCulture)
            if (![double]::IsFinite($seconds) -or $seconds -gt 900) { throw 'SPACE_GA_PG_METRIC：自动恢复超过 900 秒。' }
            $delays += $seconds
        }
    }
    $summary = [ordered]@{
        name = $Plan.name
        project = $Plan.project
        filter = $Plan.filter
        tests = $Plan.tests
        total = $n
        executed = $n
        passed = $n
        failed = 0
        notExecuted = 0
        trxSha256 = Get-PgHash $path
    }
    if ($Plan.name -eq 'integration') {
        if ($delays.Count -ne 2) { throw 'SPACE_GA_PG_METRIC：重试延迟不完整。' }
        $summary.automaticRecoveryDelaySeconds = [Math]::Max($delays[0], $delays[1])
    }
    return $summary
}

function Get-PgCleanCommit([string]$Repo) {
    $status = @(git -C $Repo status --porcelain --untracked-files=all)
    if ($LASTEXITCODE -ne 0 -or $status.Count) { throw 'SPACE_GA_PG_COMMIT：演练要求干净工作区。' }
    $commit = git -C $Repo rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or $commit -cnotmatch '\A[a-f0-9]{40}\z') { throw 'SPACE_GA_PG_COMMIT：无法确定受测版本。' }
    return $commit
}

function Get-PgBlobDigest([string]$Repo, [string]$Oid) {
    # 对对象的原始字节取摘要，避免工作树换行或 PowerShell 文本转换影响。
    $info = [Diagnostics.ProcessStartInfo]::new('git', "cat-file blob $Oid")
    $info.WorkingDirectory = $Repo
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $process = [Diagnostics.Process]::Start($info)
    try {
        $digest = [Security.Cryptography.SHA256]::HashData($process.StandardOutput.BaseStream)
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw 'SPACE_GA_PG_SOURCE：受测对象读取失败。' }
        return [Convert]::ToHexString($digest).ToLowerInvariant()
    } finally { $process.Dispose() }
}

function Get-PgSources([string]$Repo, $Commit) {
    if ($Commit -isnot [string] -or $Commit -cnotmatch '\A[a-f0-9]{40}\z' -or
        (git -C $Repo cat-file -t $Commit 2>$null) -cne 'commit') {
        throw 'SPACE_GA_PG_COMMIT：需要本机已有的完整提交。'
    }
    git -C $Repo merge-base --is-ancestor $Commit HEAD
    if ($LASTEXITCODE -ne 0) { throw 'SPACE_GA_PG_COMMIT：受测提交不在当前历史中。' }
    $paths = @(
        'CP6.Space.Infrastructure/SpacePublishOrchestrator.cs'
        'CP6.Space.Infrastructure/SpacePublishOrchestrator.Execution.cs'
        'CP6.Space.Infrastructure/Cp6SpaceWmsAdapter.cs'
        'CP6.WebApi/Middleware/SpaceExecutionContextMiddleware.cs'
        'CP6.Space.IntegrationTests/SpacePublishOrchestratorPostgreSqlTests.cs'
        'CP6.Space.IntegrationTests/Cp6SpaceWmsAdapterPostgreSqlTests.cs'
        'CP6.Space.IntegrationTests/SpaceDesignScenePostgreSqlTests.cs'
        'CP6.Space.IntegrationTests/SpacePostgreSqlFactAttribute.cs'
        'CP6.Space.IntegrationTests/SpaceRelationalFixture.cs'
        'CP6.Tests/Space/SpaceReleaseRehearsalHttpSecurityTests.cs'
        'tools/SpaceGaPostgreSqlRecovery.ps1'
        'tools/SpaceGaPostgreSqlRehearsal.ps1'
        'tools/Invoke-SpaceGaReleaseRehearsal.ps1'
        'tools/Test-SpaceGaReleaseRehearsalEvidence.ps1'
    )
    $entries = @(git -C $Repo ls-tree -r $Commit -- @paths)
    if ($LASTEXITCODE -ne 0 -or $entries.Count -ne $paths.Count) { throw 'SPACE_GA_PG_SOURCE：受测提交缺少必需来源。' }
    $blobs = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $entries) {
        if ($entry -cnotmatch '^100(?:644|755) blob ([a-f0-9]{40})\t(.+)$') { throw 'SPACE_GA_PG_SOURCE：需要普通文件。' }
        $blobs.Add($Matches[2], $Matches[1])
    }
    $changed = @(git -C $Repo diff --no-ext-diff --name-only $Commit HEAD -- @paths)
    if ($LASTEXITCODE -ne 0 -or $changed.Count) { throw "SPACE_GA_PG_SOURCE_HEAD_DRIFT：受测版本与 HEAD 不同 $changed。" }
    git -C $Repo diff --quiet --no-ext-diff HEAD -- @paths
    if ($LASTEXITCODE -ne 0) { throw 'SPACE_GA_PG_SOURCE_HEAD_DRIFT：工作区来源与 HEAD 不同。' }
    foreach ($path in $paths) {
        if (!$blobs.ContainsKey($path)) { throw "SPACE_GA_PG_SOURCE：受测提交缺少 $path。" }
        $oid = $blobs[$path]
        [ordered]@{ path = $path; gitBlobOid = $oid; sha256 = Get-PgBlobDigest $Repo $oid }
    }
}

function Get-PgBaselines([string]$Repo, [string]$Kind, [string]$OwnerName) {
    $checks = [ordered]@{ 'cad-start' = 'CadStart'; 'three-path' = 'ThreePath'; 'golden-cad' = 'GoldenCad'; 'viewer' = 'Viewer' }
    foreach ($key in $checks.Keys) {
        $path = "docs/space/acceptance/v1.3-ga/$key-formal-evidence-v1.0.0.json"
        $file = Join-Path $Repo $path
        $manifest = Read-PgDocument $file
        if ($Kind -ceq 'Controlled') {
            $options = @{ManifestPath = $file}
            if ($key -ne 'golden-cad') { $options.ExpectedOwnerName = $OwnerName }
            $result = & (Join-Path $PSScriptRoot "Test-SpaceGa$($checks[$key])Evidence.ps1") @options | ConvertFrom-Json
            if ($result.conclusion -cne 'Pass') { throw "SPACE_GA_PG_BASELINE：$key 正式基线未通过。" }
        }
        # 旧基线只证明原版本的接受范围，不转换其数据库身份。
        $reference = [ordered]@{ path = $path; sha256 = Get-PgHash $file; schemaVersion = $manifest.schemaVersion }
        if ($key -in 'cad-start', 'three-path') {
            $reference.databaseEngine = $manifest.environment.databaseEngine
            if ($reference.databaseEngine -cne 'SQLServer') { throw 'SPACE_GA_PG_BASELINE：历史基线引擎与版本不符。' }
            $hashes = if ($key -eq 'cad-start') { 'sourceSetSha256', 'goldenDatasetSha256' } else { 'workerEnvironmentSha256' }
            foreach ($hash in $hashes) {
                if (!(Test-PgDigest $manifest[$hash])) { throw "SPACE_GA_PG_BASELINE：基线缺少 $hash。" }
                $reference[$hash] = $manifest[$hash]
            }
        }
        $reference
    }
}

function Get-PgRunRecord($Directory, $Plan, $Commit, $Kind, $RunId) {
    $record = New-PgHeader 'TEST_RUN' $Commit $Kind $RunId
    $record += [ordered]@{
        configuration = 'Release'
        project = $Plan.project
        filter = $Plan.filter
        exitCode = 0
        trxSha256 = Get-PgHash (Join-Path $Directory "$($Plan.name)-v2.trx")
    }
    return $record
}
function Write-PgRunRecord($Directory, $Plan, $Commit, $Kind, $RunId) {
    $record = Get-PgRunRecord $Directory $Plan $Commit $Kind $RunId
    Write-PgJson (Join-Path $Directory "$($Plan.name)-v2.log") $record
}

function Get-PgCandidateDocument {
    param($Directory, $Commit, $Kind, $OwnerName, $Presented, [switch]$CreateProofs)
    $repo = Split-Path -Parent $PSScriptRoot
    $sources = @(Get-PgSources $repo $Commit)
    if (!$CreateProofs -and !(Test-PgSame $Presented.sources $sources)) {
        throw 'SPACE_GA_PG_SOURCE：来源集合、路径、对象或原始字节摘要不符。'
    }
    $recovery = Read-PgRecovery $Directory $Commit $Kind
    $runId = $recovery.runId
    $baselines = @(Get-PgBaselines $repo $Kind $OwnerName)
    $baselinePaths = @($baselines.path)
    git -C $repo diff --quiet --no-ext-diff $Commit HEAD -- @baselinePaths
    if ($LASTEXITCODE -ne 0) { throw 'SPACE_GA_PG_BASELINE：受测提交与当前基线不符。' }
    git -C $repo diff --quiet --no-ext-diff HEAD -- @baselinePaths
    if ($LASTEXITCODE -ne 0) { throw 'SPACE_GA_PG_BASELINE：基线存在未提交的变更。' }
    $execution = New-PgHeader 'EXECUTION' $Commit $Kind $runId
    $files = @('recovery-v2.json', 'recovery-observations-v2.json')
    foreach ($plan in (Get-PgRehearsalPlan)) {
        $logName = "$($plan.name)-v2.log"
        $record = Read-PgDocument (Join-Path $Directory $logName)
        $expected = Get-PgRunRecord $Directory $plan $Commit $Kind $runId
        if (!(Test-PgSame $record $expected)) { throw 'SPACE_GA_PG_PROOF：执行记录与版本、筛选或 TRX 摘要不符。' }
        $execution[$plan.name] = Read-PgTestResult $Directory $plan $Kind
        $files += @($logName, "$($plan.name)-v2.trx")
    }
    # 只在确切用例、两组运行记录和独立 P46 输入齐备后派生摘要。复验时逐件重算。
    $publish = New-PgHeader 'PUBLISH_WMS' $Commit $Kind $runId
    $publish += [ordered]@{
        adapter = 'CP6.Space.Infrastructure.Cp6SpaceWmsAdapter'
        dataSourceKind = if ($Kind -ceq 'Controlled') { 'Real' } else { 'Synthetic' }
        trxSha256 = $execution.integration.trxSha256
        tests = $execution.integration.tests
        partialWriteReconciliationPassed = $true
        idempotentReplayPassed = $true
        noDuplicateWrites = $true
        publishedDraftIsolationPassed = $true
        oldPublishedRemainedAvailable = $true
        automaticRecoveryDelaySeconds = $execution.integration.automaticRecoveryDelaySeconds
        recovery = $recovery
    }
    $http = New-PgHeader 'HTTP_SECURITY' $Commit $Kind $runId
    $http += [ordered]@{
        trxSha256 = $execution.security.trxSha256
        tests = $execution.security.tests
        transport = 'KestrelLoopbackHttp'
        signedJwtHttpSecurity = $true
        externalRolesDenied = @('Customer', 'Supplier', '3PL')
        publishedPortalReadPassed = $true
        publishedPortalWriteDenied = $true
        internalControlPlanePassed = $true
    }
    $proofs = [ordered]@{ 'execution-v2.json' = $execution; 'publish-wms-v2.json' = $publish; 'security-v2.json' = $http }
    foreach ($name in $proofs.Keys) {
        $path = Join-Path $Directory $name
        if ($CreateProofs) { Write-PgJson $path $proofs[$name] }
        elseif (!(Test-PgSame (Read-PgDocument $path) $proofs[$name])) {
            throw "SPACE_GA_PG_PROOF：$name 与原始测试和恢复记录不符。"
        }
        $files += $name
    }
    $candidate = New-PgHeader 'WP8_POSTGRESQL_CANDIDATE' $Commit $Kind $runId
    $candidate += [ordered]@{
        programId = 'CP6_SPACE_STUDIO_V1_CORE_GA'
        deliveryMode = 'SoloDeveloper'
        ownerName = $OwnerName
        conclusion = 'Pending'
        formalAcceptance = $false
        P46Completed = $false
        deploymentClass = 'LocalControlledNonProduction'
        productionDataClaimed = $false
        productionWmsClaimed = $false
        productionDeploymentPerformed = $false
        automaticRecoveryLimitSeconds = 900
        manualRecoveryLimitSeconds = 14400
        requiredReview = @('PostgreSqlProtocol', 'CurrentBaselines', 'P46Originals', 'ZeroS1S2BlockingS3', 'DeliveryOwner')
        baselines = $baselines
        evidence = @(foreach ($name in $files) {
            [ordered]@{ fileName = $name; sha256 = Get-PgHash (Join-Path $Directory $name) }
        })
        sources = $sources
    }
    return $candidate
}

function Write-PgCandidate($Directory, $Commit, $Kind, $OwnerName) {
    $candidate = Get-PgCandidateDocument $Directory $Commit $Kind $OwnerName -CreateProofs
    Write-PgJson (Join-Path $Directory 'rehearsal-postgresql-v2.json') $candidate
}

function Test-PgCandidate($Path, $ExpectedOwnerName, [bool]$Synthetic) {
    $document = Read-PgDocument $Path
    if ([IO.Path]::GetFileName($Path) -cne 'rehearsal-postgresql-v2.json' -or
        !(Test-PgInteger $document.schemaVersion) -or $document.schemaVersion -ne 2) {
        throw 'SPACE_GA_PG_VERSION：只允许 PostgreSQL v2 待验清单。'
    }
    $kind = if ($Synthetic) { 'Synthetic' } else { 'Controlled' }
    Assert-PgHeader $document 'WP8_POSTGRESQL_CANDIDATE' $document.applicationCommitSha $kind $document.runId
    if ($Synthetic) { $ExpectedOwnerName = 'Synthetic' }
    elseif (!(Test-RehearsalPerson $ExpectedOwnerName) -or $ExpectedOwnerName -eq 'Synthetic') {
        throw 'SPACE_GA_PG_OWNER：受控候选须核对真实负责人。'
    }
    $directory = Split-Path -Parent $Path
    $expected = Get-PgCandidateDocument $directory $document.applicationCommitSha $kind $ExpectedOwnerName $document
    if (!(Test-PgSame $document $expected)) {
        throw 'SPACE_GA_PG_PACKAGE：候选内容、运行标识、负责人、基线或必需原件摘要不一致。'
    }
    [ordered]@{
        evidenceKind = $kind
        conclusion = 'Pending'
        applicationCommitSha = $document.applicationCommitSha
        formalAcceptance = $false
        P46Completed = $false
        integrationTests = 8
        securityTests = 1
        sources = $document.sources.Count
        requiredReview = $document.requiredReview
    } | ConvertTo-Json -Compress
}
