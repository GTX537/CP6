# 只在专用的临时 PostgreSQL 服务上执行。数据库随服务回收，夹具无权接管其他库。
function Initialize-IntegrationDatabase {
    param([ValidateSet('corewms', 'oidcidentity')][string]$Role, [int]$Port)
    $owner = [guid]::NewGuid().ToString('N')
    $name = 'CP6Compat_WP6_{0}_{1}_{2}' -f [datetime]::UtcNow.ToString('yyyyMMdd'), $owner.Substring(0, 8), $Role
    $sql = @(
        '-X', '-w', '-h', '127.0.0.1', '-p', $Port, '-U', 'postgres', '-d', 'postgres', '-v', 'ON_ERROR_STOP=1',
        '-c', ('CREATE DATABASE "{0}"' -f $name),
        '-c', ('COMMENT ON DATABASE "{0}" IS ''DB-COMPAT-01-WP6:{1}''' -f $name, $owner)
    )
    & psql @sql
    if ($LASTEXITCODE) { throw '无法创建或标记本轮 PostgreSQL 隔离库。' }
    $env:CP6_COMPAT_SCOPE = 'WP6'
    $env:CP6_COMPAT_DATABASE_NAME = $name
    $env:CP6_TEST_DATABASE_OWNER = $owner
    $connection = "Host=127.0.0.1;Port=$Port;Database=$name;Username=postgres;SSL Mode=Disable"
    if ($Role -eq 'corewms') {
        $env:CP6_WMS_TEST_PROVIDER = 'PostgreSql'
        $env:CP6_WMS_TEST_CONNECTION = $connection
    } else {
        $env:CP6_OIDC_TEST_PROVIDER = 'PostgreSql'
        $env:CP6_OIDC_TEST_CONNECTION = $connection
        $env:CP6_C02_TEST_POSTGRES = $connection
    }
}

function Assert-IntegrationTrx {
    param([string]$Path, [string[]]$Expected)
    [xml]$report = Get-Content -LiteralPath $Path -Raw -ErrorAction Stop
    $summary = $report.TestRun.ResultSummary
    $results = @($report.TestRun.Results.UnitTestResult)
    if (!$Expected.Count -or $summary.outcome -ne 'Completed' -or
        $summary.Counters.total -ne [string]$Expected.Count -or
        $summary.Counters.executed -ne [string]$Expected.Count -or
        $summary.Counters.passed -ne [string]$Expected.Count -or
        $summary.Counters.failed -ne '0' -or $summary.Counters.notExecuted -ne '0' -or
        $results.Count -ne $Expected.Count -or @($results | Where-Object outcome -ne 'Passed').Count -or
        (Compare-Object -CaseSensitive $Expected $results.testName)) {
        throw '集成测试未全部执行并通过，或报告与登记用例不一致。'
    }
}

function Invoke-IntegrationGroup {
    param([string]$Project, [string]$Filter, [string[]]$Expected, [string]$Report, [string]$ArtifactsPath)
    $build = if ($ArtifactsPath) { @('--artifacts-path', $ArtifactsPath) } else { @() }
    $file = Split-Path $Report -Leaf
    if (Test-Path -LiteralPath $Report) { throw "报告已存在，拒绝复用旧结果 $file" }
    dotnet test $Project -c Release --no-build --no-restore @build --filter $Filter `
        --logger "trx;LogFileName=$file" --results-directory (Split-Path $Report) `
        --blame-hang-timeout 900s -- RunConfiguration.MaxCpuCount=1
    if ($LASTEXITCODE) { throw "集成测试失败 $file" }
    Assert-IntegrationTrx $Report $Expected
}

# 复用已经登记的真库用例清单，避免筛选器漂移时少跑或空跑。
function Get-IntegrationSuite {
    param([ValidateSet('Wms','Oidc','C02')][string]$Suite)
    $id = @{ Wms = 'wms-business'; Oidc = 'oidc-provider'; C02 = 'identity-provider' }[$Suite]
    $manifest = Get-Content "$PSScriptRoot/../eng/database-compatibility/required-cases.json" -Raw | ConvertFrom-Json
    $entry = $manifest.Entries | Where-Object Id -eq $id
    if ($entry.ExpectedCases -ne $entry.RequiredCaseNames.Count -or
        $entry.ExpectedCases -ne @{ Wms = 25; Oidc = 27; C02 = 28 }[$Suite] -or
        ($entry.RequiredCaseNames | Sort-Object -Unique).Count -ne $entry.ExpectedCases) {
        throw "集成用例清单不完整 $Suite"
    }
    return $entry
}

function Get-WmsGroups {
    param([string[]]$Cases)
    $original = @($Cases | Where-Object { $_ -notlike '*.Bug163_*' })
    $transactions = @($Cases | Where-Object { $_ -like '*.Bug163_*' })
    if ($original.Count -ne 8 -or $transactions.Count -ne 17) { throw 'WMS 用例分组不完整。' }
    $ordered = $original + $transactions
    for ($i = 0; $i -lt $ordered.Count; $i += 4) {
        $group = @($ordered | Select-Object -Skip $i -First 4)
        [pscustomobject]@{
            Names = $group
            Filter = ($group | ForEach-Object { "FullyQualifiedName=$_" }) -join '|'
            File = 'wms-{0}.trx' -f ($i / 4 + 1)
        }
    }
}

function Merge-WmsReports {
    param([string]$Directory, [string[]]$Cases)
    $report = $null
    foreach ($group in Get-WmsGroups $Cases) {
        $path = Join-Path $Directory $group.File
        [xml]$part = Get-Content -LiteralPath $path -Raw -ErrorAction Stop
        if (Compare-Object -CaseSensitive $group.Names $part.TestRun.Results.UnitTestResult.testName) {
            throw "分组报告存在缺失或重复用例 $($group.File)"
        }
        if (!$report) { $report = $part; continue }
        foreach ($section in 'Results','TestDefinitions','TestEntries') {
            foreach ($item in $part.TestRun.$section.ChildNodes) {
                $null = $report.TestRun.$section.AppendChild($report.ImportNode($item, $true))
            }
        }
        $report.TestRun.Times.finish = $part.TestRun.Times.finish
        if ($part.TestRun.ResultSummary.outcome -ne 'Completed') {
            $report.TestRun.ResultSummary.outcome = 'Failed'
        }
        foreach ($counter in $part.TestRun.ResultSummary.Counters.Attributes.Name) {
            $report.TestRun.ResultSummary.Counters.$counter = [string](
                [int]$report.TestRun.ResultSummary.Counters.$counter + [int]$part.TestRun.ResultSummary.Counters.$counter)
        }
    }
    $target = Join-Path $Directory 'wms-sql.trx'
    $report.Save([IO.Path]::GetFullPath($target))
    # 保留失败的原始结果以便定位。只有全量通过的报告才能交给下游。
    Assert-IntegrationTrx $target $Cases
}
