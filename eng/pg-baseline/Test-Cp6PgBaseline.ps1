#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DumpPath,
    [Parameter(Mandatory)][string]$ManifestPath,
    [Parameter(Mandatory)][string]$WorkDirectory,
    [string]$PgBinDirectory
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PgBaseline.Common.ps1')

$dump = Get-Item -LiteralPath $DumpPath
$hash = (Get-FileHash -LiteralPath $dump.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = Get-Content -LiteralPath $ManifestPath -Raw
if (($manifest | ConvertFrom-Json).dumpSha256 -ine $hash) { throw '扫描输入与 manifest 摘要不一致。' }
$pgRestore = Get-PgBaselineTool 'pg_restore' $PgBinDirectory
$work = [IO.Directory]::CreateDirectory($WorkDirectory).FullName
$scanRoot = [IO.Directory]::CreateDirectory((Join-Path $work ('pg-scan-' + [guid]::NewGuid().ToString('N')))).FullName
$patterns = [ordered]@{
    privateKey = '-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----|<masterKey(?:\s|>)|<RSAKeyValue>'
    token = '\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|(?:AKIA|ASIA)[A-Z0-9]{16}|eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{16,})\b'
    passwordHash = '\$2[aby]\$[0-9]{2}\$[./A-Za-z0-9]{53}|SCRAM-SHA-256\$[0-9]+:'
    connectionString = '(?i)(?:postgres(?:ql)?|sqlserver|amqps?|rediss?)://[^\s:@/]+:[^\s@/]+@|\b(?:host|server|data source)\s*=\s*[^;\r\n]{1,128};(?:[^;\r\n]{1,128};){0,8}\s*(?:username|user id|uid|password|pwd)\s*='
    email = '(?i)\b[A-Z0-9._%+-]+@(?!example\.(?:com|net|org)\b|[A-Z0-9.-]+\.(?:example|invalid|test)\b)[A-Z0-9.-]+\.[A-Z]{2,}\b'
}
$sensitiveField = '(?i)^(password|passwordhash|passwordsalt|quickpinhash|totpsecret|twofactorsecret(?:encrypted)?|(?:encrypted)?clientsecret|refreshtoken|accesstoken|signingkey|privatekey|apisecret|apikey|credentialhash|connectionstring|email|mail|mobile|phone|phonenumber|bankaccount(?:number)?|idcard(?:number)?|nationalid|firstname|lastname|givenname|familyname|realname|personaladdress|emergencyphone)$'
$findings = [ordered]@{}
$rowsByTable = [ordered]@{}
$sensitiveColumnCount = 0

function Find-PgBaselinePatterns([string]$Line, [string]$Part) {
    foreach ($pattern in $patterns.GetEnumerator()) {
        if ($Line -match $pattern.Value) {
            $key = "$Part/$($pattern.Key)"
            $findings[$key] = 1 + [int]$findings[$key]
        }
    }
}

try {
    $schema = Join-Path $scanRoot 'schema.sql'
    $data = Join-Path $scanRoot 'data.sql'
    Invoke-PgBaselineProcess $pgRestore @('--schema-only', '--file', $schema, $dump.FullName) | Out-Null
    Invoke-PgBaselineProcess $pgRestore @('--data-only', '--file', $data, $dump.FullName) | Out-Null
    Find-PgBaselinePatterns $manifest 'manifest'
    foreach ($line in [IO.File]::ReadLines($schema)) { Find-PgBaselinePatterns $line 'schema' }

    $table = ''
    foreach ($line in [IO.File]::ReadLines($data)) {
        if (!$table) {
            if ($line -match '^COPY (.+?) \((.*)\) FROM stdin;$') {
                $table = $Matches[1]
                $columns = @($Matches[2] -split ', ' | ForEach-Object { $_.Trim('"') })
                $rowsByTable[$table] = 0
                $checkColumns = for ($i = 0; $i -lt $columns.Count; $i++) {
                    if ($columns[$i].Replace('_', '') -match $sensitiveField -or
                        ($table -match '(?:^|\.)"?DataProtectionKeys"?$' -and $columns[$i] -eq 'Xml')) { $i }
                }
                $sensitiveColumnCount += @($checkColumns).Count
            } elseif ($line -match '(?i)^(?:INSERT INTO |SELECT pg_catalog\.(?:lo_|lowrite))') {
                throw 'dump 包含扫描脚本未覆盖的数据表示。'
            } else {
                Find-PgBaselinePatterns $line 'data-metadata'
            }
            continue
        }
        if ($line -eq '\.') {
            $table = ''
            continue
        }
        $rowsByTable[$table]++
        $fields = $line.Split("`t")
        if ($fields.Count -ne $columns.Count) { throw "COPY 列数不符 $table" }
        foreach ($index in $checkColumns) {
            if ($fields[$index] -ne '\N' -and $fields[$index] -ne '') {
                $key = "$table/$($columns[$index])"
                $findings[$key] = 1 + [int]$findings[$key]
            }
        }
        Find-PgBaselinePatterns $line $table
    }
    if ($table -or $rowsByTable.Count -eq 0) { throw '未完成 dump 数据扫描。' }
    [pscustomobject]@{
        status = if ($findings.Count -eq 0) { 'PASS' } else { 'FAIL' }
        dumpSha256 = $hash
        manifestSha256 = (Get-FileHash -LiteralPath $ManifestPath -Algorithm SHA256).Hash.ToLowerInvariant()
        copyTableCount = $rowsByTable.Count
        copyRowCount = ($rowsByTable.Values | Measure-Object -Sum).Sum
        sensitiveColumnCount = $sensitiveColumnCount
        populatedTables = $rowsByTable.GetEnumerator() | Where-Object Value -gt 0 |
            ForEach-Object { [pscustomobject]@{ table = $_.Key; rows = $_.Value } }
        findings = $findings
    } | ConvertTo-Json -Depth 5
    if ($findings.Count -ne 0) { throw '扫描发现疑似凭据或个人数据，请核验报告中的类别和列。' }
} finally {
    Remove-PgBaselineDirectory $scanRoot $work
}
