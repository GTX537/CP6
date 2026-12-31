# 仅供空间 GA 自测。此提交首次收录完整的 WP8 索引，Viewer 和演练源码均与原件相符。
function Get-SpaceGaTestCommit([string]$Repo) {
    $commit = 'b21655c4323e75a7c55e02609fa3d7ca15996a70'
    & git -C $Repo merge-base --is-ancestor $commit HEAD
    if ($LASTEXITCODE -ne 0) { throw "空间 GA 自测缺少历史祖先 $commit，请提供完整历史。" }
    return $commit
}

function Get-SpaceGaTestSources([string]$Repo, [string]$Commit, [string[]]$Paths) {
    $entries = @(& git -C $Repo ls-tree -r $Commit -- @Paths)
    if ($LASTEXITCODE -ne 0 -or $entries.Count -ne $Paths.Count) {
        throw "空间 GA 自测的历史源码清单不完整，提交 $Commit。"
    }
    $blobs = @{}
    foreach ($entry in $entries) {
        if ($entry -cnotmatch '^100(?:644|755) blob ([a-f0-9]{40})\t(.+)$') {
            throw "空间 GA 自测需要普通源码文件，提交 $Commit。"
        }
        $blobs[$Matches[2]] = $Matches[1]
    }
    foreach ($path in $Paths) {
        if (!$blobs.ContainsKey($path)) { throw "历史源码缺失 $Commit $path。" }
        if ($path -cmatch '/(\w+Tests)\.cs$') {
            $type = $Matches[1]
            & git -C $Repo grep -q -E "class[[:space:]]+$type\b" $Commit -- $path
            if ($LASTEXITCODE -ne 0) { throw "历史源码类型不匹配 $Commit $path $type。" }
        }
        [pscustomobject]@{ path = $path; gitBlobOid = $blobs[$path] }
    }
}

function New-SpaceGaHistoricalTestFixture {
    param([string]$Parent, [string]$Commit, [switch]$RehearsalOnly)

    $source = Split-Path -Parent $PSScriptRoot
    & git -C $source merge-base --is-ancestor $Commit HEAD
    if ($LASTEXITCODE -ne 0) { throw "无法核实空间 GA 自测祖先 $Commit。" }
    $objects = & git -C $source rev-parse --path-format=absolute --git-path objects
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $objects -PathType Container)) {
        throw '找不到空间 GA 自测所需的 Git 对象目录。'
    }

    # 独立的裸 Git 视图只借读已有对象，不检出工作树，不改调用者的 HEAD、索引或环境。
    $root = Join-Path $Parent "space-ga-history-$Commit"
    [void](New-Item -ItemType Directory -Path $root)
    [void](New-Item -ItemType Directory -Path (Join-Path $root 'refs'))
    [void](New-Item -ItemType Directory -Path (Join-Path $root 'objects/info') -Force)
    [IO.File]::WriteAllText((Join-Path $root 'objects/info/alternates'), "$objects`n")
    [IO.File]::WriteAllText((Join-Path $root 'HEAD'), "$Commit`n")
    [IO.File]::WriteAllText((Join-Path $root 'config'), "[core]`n`tbare = true`n")
    $view = @(& git -C $root rev-parse --is-bare-repository HEAD)
    if ($LASTEXITCODE -ne 0 -or ($view -join ' ') -cne "true $Commit") {
        throw "空间 GA 自测未能隔离历史版本 $Commit。"
    }

    # 数据取自明确的历史提交。验收逻辑始终用本次受测脚本，不能回退到旧校验器。
    $ga = 'docs/space/acceptance/v1.3-ga'
    if ($RehearsalOnly) {
        $inputs = @("$ga/cad-start-formal-evidence-v1.0.0.json",
            "$ga/three-path-formal-evidence-v1.0.0.json")
        $scripts = @('SpaceGaJson.ps1', 'Test-SpaceGaReleaseRehearsalEvidence.ps1')
    }
    else {
        $index = & git -C $root show "HEAD:$ga/ga-evidence-index.json" | Out-String | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or !$index.gates) { throw '历史 GA 索引不可用。' }
        $inputs = @($ga, '.gitattributes', 'tools/test-fixtures/space-ga-evidence/attestation-fixture.txt') +
            @($index.gates.evidencePaths | Where-Object { !$_.StartsWith("$ga/") } | Sort-Object -Unique)
        $scripts = @('SpaceGaJson.ps1', 'SpaceGaHistoricalTestFixture.ps1',
            'Test-SpaceGaEvidence.ps1', 'Test-SpaceGaGoldenCadCandidates.ps1', 'Test-SpaceGaViewerEvidence.ps1')
        foreach ($suite in 'BaselineGovernance', 'ManualModeling', 'CadStart', 'ThreePath',
            'ReleaseRehearsal', 'GoldenCad', 'Kickoff') {
            $scripts += @("Test-SpaceGa${suite}Evidence.ps1", "Test-SpaceGa${suite}Evidence.Tests.ps1")
        }
    }
    $archive = Join-Path $root 'inputs.zip'
    & git -C $root archive --format=zip "--output=$archive" HEAD -- @inputs
    if ($LASTEXITCODE -ne 0) { throw "空间 GA 历史夹具导出失败 $Commit。" }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $root)
    if (!$RehearsalOnly) {
        # 裸视图没有检出索引，CAD 自测仍须读取该版本的二进制属性。
        [void](New-Item -ItemType Directory -Path (Join-Path $root 'info'))
        Copy-Item -LiteralPath (Join-Path $root '.gitattributes') -Destination (Join-Path $root 'info/attributes')
    }
    $tools = Join-Path $root 'tools'
    [void](New-Item -ItemType Directory -Path $tools -Force)
    foreach ($scriptName in $scripts) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $scriptName) -Destination $tools
    }
    return $root
}
