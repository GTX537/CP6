$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$pipelinePath = Join-Path $repoRoot "azure-pipelines-deploy-agent-readiness.yml"

if (-not (Test-Path -LiteralPath $pipelinePath -PathType Leaf)) {
    throw "Deploy agent readiness pipeline was not found."
}

$pipeline = Get-Content -LiteralPath $pipelinePath -Raw

$requiredPatterns = [ordered]@{
    "manual trigger" = '(?m)^trigger:\s*none\s*$'
    "PR disabled" = '(?m)^pr:\s*none\s*$'
    "dedicated pool" = "name:\s*'CP6-Deploy'"
    "dedicated agent demand" = 'Agent\.Name\s+-equals\s+LAPTOP-3QQ44FJS'
    "no repository checkout" = 'checkout:\s*none'
    ".NET SDK 10 setup task" = "(?s)- task: UseDotNet@2.*?version: '10\.0\.404'"
    "Node.js 22 setup task" = "(?s)- task: NodeTool@0.*?versionSpec: '22\.x'"
    "dedicated Windows identity" = 'LAPTOP-3QQ44FJS\\cp6_deploy_agent'
    "non-admin assertion" = 'WindowsBuiltInRole\]::Administrator'
    "explicit Docker Desktop pipe" = 'dockerDesktopLinuxEngine'
    "Docker engine verification" = 'docker --host \$endpoint version'
    "Docker Compose verification" = 'docker --host \$endpoint compose version'
    "引擎身份" = '(?s)CP6_DEV_DOCKER_ENGINE_ID.*?Assert-DeployEngine.*?docker --host \$endpoint info.*?Assert-DeployEngine.*?docker --host \$endpoint version.*?Assert-DeployEngine'
    ".NET SDK 10 verification" = "dotnetVersion -notmatch '\^10\\\.'"
    "Node.js 22 verification" = "nodeVersion -notmatch '\^v22\\\.'"
    "npm execution verification" = 'npm\.cmd --version'
    "PowerShell 7" = 'Get-Command pwsh.exe'
    "PostgreSQL 18.7" = 'postgres:18\.7'
    "固定镜像" = 'docker --host \$endpoint image inspect'
    "容器内工具" = '(?s)psql.*pg_dump.*pg_restore'
    "独立目录" = 'cp6-dev-pg'
    "含停止容器" = 'docker --host \$endpoint ps -a --no-trunc'
    "卷归属" = 'docker --host \$endpoint volume inspect'
    "卷使用者" = 'volume=cp6-dev_pg-data'
    "首次声明" = 'firstDevDatabase'
}

foreach ($entry in $requiredPatterns.GetEnumerator()) {
    if ($pipeline -notmatch $entry.Value) {
        throw "Readiness pipeline is missing $($entry.Key)."
    }
}

$forbiddenPatterns = [ordered]@{
    "旧数据库" = 'KOUSQLSERVER|sqlcmd|Test-NetConnection'
    "启动或拉取" = 'docker\s+(?:--host \S+\s+)?(run|pull|start)\b'
    "Azure variable group" = '(?m)^\s*-?\s*group:'
    "deployment environment" = '(?m)^\s*environment:'
    "Docker build" = 'docker\s+(?:--host \S+\s+)?build'
    "Docker deployment" = 'docker\s+(?:--host \S+\s+)?compose.+\bup\b'
    "lab deployment script" = 'Invoke-Cp6LabEnvironment'
    "secret-like variable" = '(?i)password|jwt__secret|connectionstrings__'
}

foreach ($entry in $forbiddenPatterns.GetEnumerator()) {
    if ($pipeline -match $entry.Value) {
        throw "Readiness pipeline unexpectedly contains $($entry.Key)."
    }
}

Write-Host "CP6 deploy agent readiness contract test passed."
