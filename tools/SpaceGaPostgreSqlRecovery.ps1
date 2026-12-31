# P46 只核对两份已提供的观察原件，不连接数据库，也不创建或恢复备份。
function Test-PgPublishedState($State) {
    return $State -is [Collections.IDictionary] -and
        (Test-PgId $State.publishedVersionId) -and
        (Test-PgDigest $State.publishedHash) -and
        (Test-PgDigest $State.wmsStateSha256) -and
        (Test-PgInteger $State.wmsWriteCount) -and $State.wmsWriteCount -gt 0 -and
        $State.available -is [bool] -and $State.available
}

function Test-PgPreservedState($Before, $After) {
    return (Test-PgPublishedState $After) -and
        $Before.publishedVersionId -ceq $After.publishedVersionId -and
        $Before.publishedHash -ceq $After.publishedHash -and
        $Before.wmsWriteCount -eq $After.wmsWriteCount -and
        $Before.wmsStateSha256 -ceq $After.wmsStateSha256
}

function Read-PgRecovery([string]$Directory, [string]$Commit, [string]$Kind) {
    $receipt = Read-PgDocument (Join-Path $Directory 'recovery-v2.json')
    $path = Join-Path $Directory 'recovery-observations-v2.json'
    $observations = Read-PgDocument $path
    Assert-PgHeader $receipt 'P46_RECOVERY' $Commit $Kind $receipt.runId
    Assert-PgHeader $observations 'P46_OBSERVATIONS' $Commit $Kind $receipt.runId
    # v1 在环境对象中声明引擎。两份外部原件若保留该声明，均须与已核实的 v2 头一致。
    foreach ($document in $receipt, $observations) {
        if ($document.psbase.Keys -notcontains 'environment') { continue }
        $environment = $document['environment']
        if ($environment -isnot [Collections.IDictionary] -or
            ($environment.psbase.Keys -contains 'databaseEngine' -and
                !(Test-PgSame $environment['databaseEngine'] $document.databaseEngine))) {
            throw "SPACE_GA_PG_IDENTITY：$($document.evidenceClass) 的旧环境与顶层引擎不符。"
        }
    }
    if (!(Test-PgDigest $receipt.observationsSha256) -or $receipt.observationsSha256 -cne (Get-PgHash $path)) {
        throw 'SPACE_GA_PG_DIGEST：P46 观察原件摘要与恢复记录不符。'
    }
    $before = $observations.before
    if (!(Test-PgPublishedState $before) -or $before.wmsWriteCount -ne 1) {
        throw 'SPACE_GA_PG_STATE：缺少恢复前的已发布指针、内容或唯一 WMS 写入。'
    }
    if ($observations.failedRestoreObserved -isnot [bool] -or !$observations.failedRestoreObserved -or
        !(Test-PgPreservedState $before $observations.afterFailedRestore)) {
        throw 'SPACE_GA_PG_PRESERVE：未证实恢复失败后旧发布及 WMS 状态完整可用。'
    }
    if ($receipt.restoreOutcome -isnot [string] -or $receipt.restoreOutcome -cne 'Restored') {
        throw 'SPACE_GA_PG_RESTORE_FAILED：旧发布仍可用，恢复未成功，P46 待验。'
    }
    if ($receipt.databaseVersion -isnot [string] -or $receipt.databaseVersion -cnotmatch '\A[1-9]\d*\.\d+(\.\d+)?\z' -or
        $receipt.backupTool -isnot [string] -or $receipt.backupTool -cne 'pg_dump' -or
        $receipt.restoreTool -isnot [string] -or $receipt.restoreTool -cne 'pg_restore') {
        throw 'SPACE_GA_PG_RECOVERY：缺少 PostgreSQL 版本或同引擎备份恢复依据。'
    }
    foreach ($flag in 'isolatedRestore', 'databaseCheckPassed', 'temporaryDatabaseAndBackupRemoved') {
        if ($receipt[$flag] -isnot [bool] -or !$receipt[$flag]) {
            throw "SPACE_GA_PG_RECOVERY：缺少隔离恢复、数据库检查或清理依据 $flag。"
        }
    }
    if (!(Test-PgInteger $observations.backupBytes) -or $observations.backupBytes -le 0 -or
        !(Test-PgDigest $observations.backupSha256) -or
        !(Test-PgDigest $observations.verifiedBackupSha256) -or
        !(Test-PgDigest $observations.restoreInputSha256) -or
        $observations.backupSha256 -cne $observations.verifiedBackupSha256 -or
        $observations.backupSha256 -cne $observations.restoreInputSha256) {
        throw 'SPACE_GA_PG_CHECKSUM：备份非空、复核摘要及实际恢复输入必须一致。'
    }
    $fault = $observations.fault
    if (!(Test-PgPublishedState $fault) -or $fault.publishedHash -ceq $before.publishedHash -or
        $fault.wmsWriteCount -ne 2 -or $fault.wmsStateSha256 -ceq $before.wmsStateSha256 -or
        !(Test-PgPreservedState $before $observations.restored)) {
        throw 'SPACE_GA_PG_STATE：缺少故障差异，或恢复后的发布指针、内容与 WMS 不符。'
    }
    $seconds = $observations.manualRestoreSeconds
    if ((!(Test-PgInteger $seconds) -and $seconds -isnot [double]) -or
        ![double]::IsFinite($seconds) -or $seconds -lt 0 -or $seconds -ge 14400) {
        # 原恢复用例要求严格小于 240 分钟，比清单上限更严格。
        throw 'SPACE_GA_PG_METRIC：人工恢复用时必须非负且小于 14400 秒。'
    }
    return [ordered]@{
        runId = $receipt.runId
        databaseVersion = $receipt.databaseVersion
        manualRestoreSeconds = $seconds
        backupBytes = $observations.backupBytes
        backupSha256 = $observations.backupSha256
        publishedVersionId = $before.publishedVersionId
        publishedHash = $before.publishedHash
        wmsWriteCount = $before.wmsWriteCount
        wmsStateSha256 = $before.wmsStateSha256
    }
}
