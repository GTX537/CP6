[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Wms','Oidc','C02')][string]$Suite,
    [Parameter(Mandatory)][ValidateRange(1,65535)][int]$Port
)
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot/WmsPostgreSql.psm1"
$entry = Get-IntegrationSuite $Suite
Initialize-IntegrationDatabase $entry.Role $Port
switch ($Suite) {
    'Wms' {
        $failed = @()
        foreach ($group in Get-WmsGroups $entry.RequiredCaseNames) {
            try {
                Invoke-IntegrationGroup $entry.Project $group.Filter $group.Names "evidence/sql/$($group.File)"
            } catch {
                $failed += $group.File
                Write-Warning "WMS 分组未通过 $($group.File)"
            }
        }
        Merge-WmsReports 'evidence/sql' $entry.RequiredCaseNames
        if ($failed.Count) { throw "WMS 分组执行失败 $($failed -join ', ')" }
    }
    'Oidc' {
        Invoke-IntegrationGroup $entry.Project 'FullyQualifiedName~CP6.Oidc.IntegrationTests.GrantStoreRelationalTests' `
            $entry.RequiredCaseNames 'evidence/oidc/crm-oidc-sql.trx'
    }
    'C02' {
        dotnet run --project $entry.Project -c Release --no-build --no-restore -- `
            evidence/c02-identity "$env:RUNNER_TEMP/c02-identity-private" provider-case PostgreSql all-provider
        if ($LASTEXITCODE) { throw 'C02 身份事务测试失败。' }
        $result = Get-Content -LiteralPath evidence/c02-identity/summary.json -Raw | ConvertFrom-Json
        if ($result.conclusion -ne 'success' -or $result.provider -ne 'PostgreSql' -or
            $result.passed -ne $entry.ExpectedCases -or $result.failed -ne 0 -or $result.skipped -ne 0 -or
            (Compare-Object -CaseSensitive $entry.RequiredCaseNames $result.cases.name)) {
            throw 'C02 身份事务未全部通过。'
        }
    }
}
