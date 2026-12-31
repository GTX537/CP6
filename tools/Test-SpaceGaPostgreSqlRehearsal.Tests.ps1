param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('Core', 'Package', 'All')][string]$Scope = 'All'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$entry = Join-Path $PSScriptRoot 'Invoke-SpaceGaReleaseRehearsal.ps1'
$validator = Join-Path $PSScriptRoot 'Test-SpaceGaReleaseRehearsalEvidence.ps1'
# 仅解析正式入口的参数，离线自测绝不调用演练入口。
$parameters = (Get-Command -Name $entry).Parameters
if ($parameters.ContainsKey('SqlServerInstance') -or !$parameters.ContainsKey('RecoveryDirectory')) {
    throw 'SPACE_GA_PG_ENTRY：活动入口尚未隔离旧库，缺少独立恢复输入。'
}
. (Join-Path $PSScriptRoot 'SpaceGaPostgreSqlRehearsal.ps1')
$root = [IO.Path]::GetFullPath($OutputDirectory)
[void](New-Item -ItemType Directory -Path $root)
$passed = 0
$rejected = 0

function Confirm-Case([string]$Name, [scriptblock]$Action, [string]$Code) {
    try { $null = & $Action }
    catch {
        if (!$Code -or !$_.Exception.Message.Contains("SPACE_GA_PG_$Code：")) { throw }
        $script:rejected++
        Write-Host "已拒绝 $Name ($Code)"
        return
    }
    if ($Code) { throw "$Name 未拒绝。" }
    $script:passed++
    Write-Host "通过 $Name"
}

$commit = git -C $repo rev-parse HEAD
$run = '11111111-1111-4111-8111-111111111111'
$kind = 'Synthetic'
$plans = @(Get-PgRehearsalPlan)
$integration = $plans[0]
$security = $plans[1]

function New-SyntheticRecovery {
    $published = [ordered]@{
        publishedVersionId = '77777777-7777-4777-8777-777777777777'
        publishedHash = 'a' * 64
        wmsWriteCount = 1
        wmsStateSha256 = 'b' * 64
        available = $true
    }
    $mutated = [ordered]@{} + $published
    $mutated.publishedHash = 'c' * 64
    $mutated.wmsWriteCount = 2
    $mutated.wmsStateSha256 = 'd' * 64
    $observations = New-PgHeader 'P46_OBSERVATIONS' $commit $kind $run
    $observations += [ordered]@{
        before = $published
        fault = $mutated
        restored = [ordered]@{} + $published
        afterFailedRestore = [ordered]@{} + $published
        failedRestoreObserved = $true
        backupBytes = 4096
        backupSha256 = 'e' * 64
        verifiedBackupSha256 = 'e' * 64
        restoreInputSha256 = 'e' * 64
        manualRestoreSeconds = 36.5
    }
    $receipt = New-PgHeader 'P46_RECOVERY' $commit $kind $run
    $receipt += [ordered]@{
        databaseVersion = '18.1'
        backupTool = 'pg_dump'
        restoreTool = 'pg_restore'
        isolatedRestore = $true
        databaseCheckPassed = $true
        temporaryDatabaseAndBackupRemoved = $true
        restoreOutcome = 'Restored'
    }
    return @{receipt = $receipt; observations = $observations}
}

function Set-SyntheticRecovery($Pair) {
    $path = Join-Path $root 'recovery-observations-v2.json'
    Write-PgJson $path $Pair.observations
    $Pair.receipt.observationsSha256 = Get-PgHash $path
    Write-PgJson (Join-Path $root 'recovery-v2.json') $Pair.receipt
}

$migrationSummary = 'Provider=PostgreSql; Core migrations=403; Space migrations=9; pending=0; WP5 owner verified; shared database.'
$wmsDiagnostic = 'Provider=PostgreSql; Stage=wms-adapter; SQLSTATE=23505; NativeCode=none; Kind=UniqueConstraint.'

function New-SyntheticTrx($Plan) {
    $definitions = @()
    $results = @()
    foreach ($name in $Plan.tests) {
        $id = [guid]::NewGuid()
        $execution = [guid]::NewGuid()
        $class, $method = $name -split '\.(?=[^.]+$)'
        $definitions += "<UnitTest name='$name' id='$id'><Execution id='$execution'/><TestMethod className='$class' name='$method'/></UnitTest>"
        $message = 'Synthetic'
        if ($Plan.name -eq 'integration') {
            $message = $migrationSummary
            # 此用例主动触发唯一约束，正常通过时同一份输出还会带有命令诊断。
            if ($method -ceq 'Migration_adapter_and_transaction_contracts_close') { $message += '&#xD;&#xA;' + $wmsDiagnostic }
            if ($method.StartsWith('Wms_timeout_')) { $message += '&#xD;&#xA;SPACE_GA_AUTOMATIC_RECOVERY_DELAY_SECONDS=5.5' }
            if ($method.StartsWith('Wms_retry_')) { $message += '&#xD;&#xA;SPACE_GA_AUTOMATIC_RECOVERY_DELAY_SECONDS=900' }
        }
        $results += "<UnitTestResult testName='$name' testId='$id' executionId='$execution' outcome='Passed'><Output><StdOut>$message</StdOut></Output></UnitTestResult>"
    }
    $n = $Plan.tests.Count
    [xml]("<TestRun xmlns='http://microsoft.com/schemas/VisualStudio/TeamTest/2010' cp6EvidenceKind='Synthetic'>" +
        "<Results>$results</Results><TestDefinitions>$definitions</TestDefinitions>" +
        "<ResultSummary outcome='Completed'><Counters total='$n' executed='$n' passed='$n' failed='0' notExecuted='0'/></ResultSummary></TestRun>")
}

function Save-SyntheticTrx($Plan, $Xml) {
    $Xml.Save((Join-Path $root "$($Plan.name)-v2.trx"))
}

if ($Scope -ne 'Package') {
    Confirm-Case '精确筛选对应受测源码' {
        if ($plans.Count -ne 2 -or $integration.tests.Count -ne 8 -or $security.tests.Count -ne 1) { throw '用例数变化。' }
        foreach ($plan in $plans) {
            $expected = ($plan.tests | ForEach-Object { "FullyQualifiedName=$_" }) -join '|'
            if ($plan.filter -cne $expected) { throw '筛选不精确。' }
            foreach ($test in $plan.tests) {
                $namespace, $class, $method = $test -split '\.(?=[^.]+(?:\.[^.]+)?$)'
                $file = if ($namespace -ceq 'CP6.Tests.Space') { "CP6.Tests/Space/$class.cs" } else { "$namespace/$class.cs" }
                foreach ($expression in @("^namespace $namespace;", "^public sealed class $class\b", "^    public (async )?Task $method\(\)")) {
                    git -C $repo grep -q -E $expression HEAD -- $file
                    if ($LASTEXITCODE -ne 0) { throw "源码不匹配 $test" }
                }
                Write-Host "$file $test"
            }
        }
    }
    foreach ($plan in $plans) {
        Confirm-Case "合成 $($plan.name) 精确全通过" {
            Save-SyntheticTrx $plan (New-SyntheticTrx $plan)
            $summary = Read-PgTestResult $root $plan $kind
            if ($plan.name -eq 'integration' -and $summary.automaticRecoveryDelaySeconds -ne 900) { throw '未取两次延迟最大值。' }
        }
    }
    Confirm-Case '合成 TRX 不能改用受控身份' {
        Read-PgTestResult $root $integration 'Controlled'
    } 'IDENTITY'
    $trxCases = @(
        @('空结果', 'COUNT', { $xml.TestRun.Results.RemoveAll() }),
        @('少一项但计数不变', 'COUNT', { $xml.TestRun.Results.RemoveChild($rows[0]) }),
        @('错误类型', 'TEST', { $defs[0].TestMethod.className = 'Old.Tests' }),
        @('同名顶替', 'TEST', { $rows[0].testName = $rows[1].testName }),
        @('执行标识串换', 'TEST', { $rows[0].executionId = $rows[1].executionId }),
        @('跳过', 'TEST', { $rows[0].outcome = 'NotExecuted' }),
        @('缺计数', 'COUNT', { $xml.TestRun.ResultSummary.Counters.RemoveAttribute('notExecuted') }),
        @('汇总同时报错', 'COUNT', { $xml.TestRun.ResultSummary.Counters.SetAttribute('error','1') }),
        @('错误引擎', 'PROVIDER', { $rows[2].Output.StdOut = 'Provider=SqlServer' }),
        @('WMS 仅有诊断', 'PROVIDER', { $wmsRow.Output.StdOut = $wmsDiagnostic }),
        @('WMS 重复迁移摘要', 'PROVIDER', { $wmsRow.Output.StdOut += [char]10 + $migrationSummary }),
        @('WMS 诊断混入旧引擎', 'PROVIDER', { $wmsRow.Output.StdOut = $migrationSummary + [char]10 + $wmsDiagnostic.Replace('PostgreSql','SqlServer') }),
        @('WMS 诊断后夹带未清迁移', 'PROVIDER', { $wmsRow.Output.StdOut += '; pending=1' }),
        @('WMS 旧引擎摘要配当前诊断', 'PROVIDER', { $wmsRow.Output.StdOut = $migrationSummary.Replace('PostgreSql','SqlServer') + [char]10 + $wmsDiagnostic }),
        @('WMS 迁移未清', 'PROVIDER', { $wmsRow.Output.StdOut = $wmsRow.Output.StdOut.Replace('pending=0','pending=1') }),
        @('WMS 摘要缺有效归属', 'PROVIDER', { $wmsRow.Output.StdOut = $wmsRow.Output.StdOut.Replace('WP5','WP4') }),
        @('WMS 合格摘要旁另有无效摘要', 'PROVIDER', { $wmsRow.Output.StdOut += [char]10 + $migrationSummary.Replace('Space migrations=9','Space migrations=0') }),
        @('无自动恢复指标', 'METRIC', { $rows[0].Output.StdOut = $rows[2].Output.StdOut }),
        @('自动恢复超时', 'METRIC', { $rows[1].Output.StdOut = $rows[1].Output.StdOut.Replace('=900','=900.01') }),
        @('重复延迟', 'METRIC', { $rows[1].Output.StdOut += [char]10 + 'SPACE_GA_AUTOMATIC_RECOVERY_DELAY_SECONDS=5' })
    )
    foreach ($case in $trxCases) {
        Confirm-Case $case[0] {
            $xml = New-SyntheticTrx $integration
            $rows = $xml.TestRun.Results.UnitTestResult
            $wmsRow = $rows | Where-Object testName -CLike '*.Migration_adapter_and_transaction_contracts_close'
            $defs = $xml.TestRun.TestDefinitions.UnitTest
            $null = & $case[2]
            Save-SyntheticTrx $integration $xml
            Read-PgTestResult $root $integration $kind
        } $case[1]
    }
    Confirm-Case 'HTTP 同数量错类' {
        $xml = New-SyntheticTrx $security
        $xml.TestRun.TestDefinitions.UnitTest.TestMethod.className = 'Other.Tests'
        Save-SyntheticTrx $security $xml
        Read-PgTestResult $root $security $kind
    } 'TEST'

    Confirm-Case '缺少 P46 原件' { Read-PgRecovery $root $commit $kind } 'MISSING'
    Confirm-Case '合成恢复前后相符且失败时保留已发布版本' {
        Set-SyntheticRecovery (New-SyntheticRecovery)
        $result = Read-PgRecovery $root $commit $kind
        if ($result.manualRestoreSeconds -ne 36.5 -or $result.backupBytes -ne 4096) { throw '未读取原指标。' }
    }
    Confirm-Case '合成不能顶替实测' { Read-PgRecovery $root $commit 'Controlled' } 'IDENTITY'
    Confirm-Case 'P46 两份原件的新旧引擎声明一致' {
        $pair = New-SyntheticRecovery
        $pair.receipt.environment = @{databaseEngine = 'PostgreSQL'}
        $pair.observations.environment = @{databaseEngine = 'PostgreSQL'}
        Set-SyntheticRecovery $pair
        Read-PgRecovery $root $commit $kind
    }
    $recoveryCases = @(
        @('旧版恢复', 'IDENTITY', { $r.schemaVersion = 1 }),
        @('旧库恢复', 'IDENTITY', { $o.databaseEngine = 'SQLServer' }),
        @('P46 恢复记录的旧环境与顶层引擎冲突', 'IDENTITY', { $r.environment = @{databaseEngine = 'SQLServer'} }),
        @('P46 观察记录的旧环境与顶层引擎冲突', 'IDENTITY', { $o.environment = @{databaseEngine = 'SQLServer'} }),
        @('P46 恢复记录的旧环境不是对象', 'IDENTITY', { $r.environment = @(@{databaseEngine = 'SQLServer'}) }),
        @('P46 观察记录的旧引擎声明为空', 'IDENTITY', { $o.environment = @{databaseEngine = $null} }),
        @('不同运行', 'IDENTITY', { $o.runId = [guid]::NewGuid().ToString() }),
        @('错提交', 'IDENTITY', { $r.applicationCommitSha = '0' * 40 }),
        @('旧备份工具', 'RECOVERY', { $r.backupTool = 'BACKUP DATABASE' }),
        @('校验和不同', 'CHECKSUM', { $o.verifiedBackupSha256 = '1' * 64 }),
        @('恢复输入被换', 'CHECKSUM', { $o.restoreInputSha256 = '2' * 64 }),
        @('空备份', 'CHECKSUM', { $o.backupBytes = 0 }),
        @('缺少两侧摘要', 'CHECKSUM', { $o.Remove('backupSha256'); $o.Remove('verifiedBackupSha256') }),
        @('指针改变', 'STATE', { $o.restored.publishedVersionId = [guid]::NewGuid().ToString() }),
        @('内容改变', 'STATE', { $o.restored.publishedHash = 'f' * 64 }),
        @('两侧缺 WMS', 'STATE', { $o.before.Remove('wmsWriteCount'); $o.restored.Remove('wmsWriteCount') }),
        @('WMS 数量改变', 'STATE', { $o.restored.wmsWriteCount = 2 }),
        @('WMS 内容改变', 'STATE', { $o.restored.wmsStateSha256 = 'c' * 64 }),
        @('无真实变更对照', 'STATE', { $o.fault = $o.before }),
        @('未证明失败保留', 'PRESERVE', { $o.Remove('afterFailedRestore') }),
        @('失败后已发布版本不可用', 'PRESERVE', { $o.afterFailedRestore.available = $false }),
        @('恢复失败但旧版本可用', 'RESTORE_FAILED', { $r.restoreOutcome = 'Failed' }),
        @('恢复失败且旧发布变化', 'PRESERVE', { $r.restoreOutcome = 'Failed'; $o.afterFailedRestore.publishedHash = 'c' * 64 }),
        @('人工恢复超时', 'METRIC', { $o.manualRestoreSeconds = 14401 }),
        @('人工恢复达到原用例排除的边界', 'METRIC', { $o.manualRestoreSeconds = 14400 }),
        @('人工恢复非数', 'METRIC', { $o.manualRestoreSeconds = 'NaN' }),
        @('清理标记非布尔值', 'RECOVERY', { $r.temporaryDatabaseAndBackupRemoved = 'false' }),
        @('缺数据库检查', 'RECOVERY', { $r.Remove('databaseCheckPassed') })
    )
    foreach ($case in $recoveryCases) {
        Confirm-Case $case[0] {
            $pair = New-SyntheticRecovery
            $o = $pair.observations
            $r = $pair.receipt
            & $case[2]
            Set-SyntheticRecovery $pair
            Read-PgRecovery $root $commit $kind
        } $case[1]
    }
    Confirm-Case '原始观察文件变更' {
        Set-SyntheticRecovery (New-SyntheticRecovery)
        [IO.File]::AppendAllText((Join-Path $root 'recovery-observations-v2.json'), ' ')
        Read-PgRecovery $root $commit $kind
    } 'DIGEST'
    Confirm-Case '同一份恢复记录重复声明引擎' {
        Set-SyntheticRecovery (New-SyntheticRecovery)
        $path = Join-Path $root 'recovery-v2.json'
        $json = [IO.File]::ReadAllText($path).Insert(1, '"databaseEngine":"SQLServer",')
        [IO.File]::WriteAllText($path, $json)
        Read-PgRecovery $root $commit $kind
    } 'JSON'
}

if ($Scope -ne 'Core') {
    $candidate = Join-Path $root 'rehearsal-postgresql-v2.json'
    $options = @{ ManifestPath = $candidate; PostgreSqlCandidate = $true; AllowTestFixtures = $true }
    Set-SyntheticRecovery (New-SyntheticRecovery)
    foreach ($plan in $plans) {
        Save-SyntheticTrx $plan (New-SyntheticTrx $plan)
        Write-PgRunRecord $root $plan $commit $kind $run
    }
    Confirm-Case '合成材料只返回待验，不产生签字' {
        Write-PgCandidate $root $commit $kind 'Synthetic'
        $answer = & $validator @options | ConvertFrom-Json
        if ($answer.conclusion -cne 'Pending' -or $answer.evidenceKind -cne $kind -or
            $answer.formalAcceptance -ne $false -or $answer.P46Completed -ne $false) { throw '候选误报通过。' }
    }
    $valid = [IO.File]::ReadAllText($candidate)
    if ($valid -match 'acceptedBy|acceptedAtUtc|selfReview') { throw '候选包含签字。' }
    Confirm-Case '正式入口不接纳合成 v2' { & $validator -ManifestPath $candidate } 'VERSION'
    Confirm-Case '受控入口不接纳合成 v2' {
        & $validator -ManifestPath $candidate -PostgreSqlCandidate
    } 'IDENTITY'
    Confirm-Case 'v2 入口不回读 v1 原件' {
        $legacy = Join-Path $repo 'docs/space/acceptance/v1.3-ga/release-rehearsal-formal-evidence-v1.0.0.json'
        & $validator -ManifestPath $legacy -PostgreSqlCandidate -AllowTestFixtures
    } 'VERSION'
    $mutations = @(
        @('旧版标记', 'VERSION', { $m.schemaVersion = 1 }),
        @('错引擎标记', 'IDENTITY', { $m.databaseEngine = 'SQLServer' }),
        @('提交不存在', 'COMMIT', { $m.applicationCommitSha = '0' * 40 }),
        @('旧提交没有新版合同', 'SOURCE', { $m.applicationCommitSha = '21a81767a0155a8cc92325acc3e3cdcc076ee930' }),
        @('缺源码', 'SOURCE', { $m.sources = $m.sources[1..($m.sources.Count - 1)] }),
        @('重复源码', 'SOURCE', { $m.sources[0] = $m.sources[1] }),
        @('旧测试源顶替', 'SOURCE', { $m.sources[4].path = 'CP6.Space.IntegrationTests/SpacePublishOrchestratorSqlServerTests.cs' }),
        @('错误对象', 'SOURCE', { $m.sources[0].gitBlobOid = $m.sources[1].gitBlobOid }),
        @('错误摘要', 'SOURCE', { $m.sources[0].sha256 = $m.sources[1].sha256 }),
        @('大写摘要非规范', 'SOURCE', { $m.sources[0].sha256 = $m.sources[0].sha256.ToUpperInvariant() }),
        @('错配运行标识', 'PACKAGE', { $m.runId = [guid]::NewGuid().ToString() }),
        @('未签先通过', 'PACKAGE', { $m.conclusion = 'Pass' }),
        @('重复证据', 'PACKAGE', { $m.evidence[0] = $m.evidence[1] }),
        @('缺失 Viewer 依据', 'PACKAGE', { $m.baselines = $m.baselines[0..2] }),
        @('缺少 WMS 证明', 'PACKAGE', { $m.evidence = @($m.evidence | Where-Object fileName -ne 'publish-wms-v2.json') })
    )
    foreach ($case in $mutations) {
        Confirm-Case $case[0] {
            $m = $valid | ConvertFrom-Json -AsHashtable
            & $case[2]
            Write-PgJson $candidate $m
            & $validator @options
        } $case[1]
    }
    [IO.File]::WriteAllText($candidate, $valid)
    foreach ($file in @('publish-wms-v2.json', 'security-v2.json', 'execution-v2.json',
        'recovery-v2.json', 'recovery-observations-v2.json', 'integration-v2.trx', 'security-v2.trx',
        'integration-v2.log', 'security-v2.log')) {
        Confirm-Case "缺原件 $file" {
            $path = Join-Path $root $file
            $held = "$path.held"
            [IO.File]::Move($path, $held)
            try { & $validator @options } finally { [IO.File]::Move($held, $path) }
        } 'MISSING'
    }
    Confirm-Case '替换发布证明并重算清单摘要' {
        $path = Join-Path $root 'publish-wms-v2.json'
        $original = [IO.File]::ReadAllText($path)
        try {
            $proof = $original | ConvertFrom-Json -AsHashtable
            $proof.noDuplicateWrites = $false
            Write-PgJson $path $proof
            $m = $valid | ConvertFrom-Json -AsHashtable
            ($m.evidence | Where-Object fileName -eq 'publish-wms-v2.json').sha256 = Get-PgHash $path
            Write-PgJson $candidate $m
            & $validator @options
        } finally {
            [IO.File]::WriteAllText($candidate, $valid)
            [IO.File]::WriteAllText($path, $original)
        }
    } 'PROOF'
}
[ordered]@{ suite = 'PG_WP8_SYNTHETIC'; scope = $Scope; positive = $passed; negative = $rejected; failed = 0 } |
    ConvertTo-Json -Compress
