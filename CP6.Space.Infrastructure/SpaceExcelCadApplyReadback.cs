using System.Text.Json;
using CP6.Core.Persistence;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.Infrastructure;

// 后台写入、撤销和按原编号查回共用的纯比较。这里只比字段，不读库，也不决定怎样处置。
internal static class SpaceExcelCadApplyProof
{
    internal static bool ResultMatches(SpaceExcelCadApplyResultV1 result, SpaceExcelCadApplyJobPayload payload, Guid applyJobId) =>
        result.MatchJobId == payload.MatchJobId && result.ApplyJobId == applyJobId &&
        result.ArtifactId == payload.ArtifactId && result.ArtifactPayloadSha256 == payload.ArtifactPayloadSha256 &&
        result.ModelVersionId == payload.ModelVersionId && result.ExcelSourceId == payload.ExcelSourceId &&
        result.FloorLogicalId == payload.FloorLogicalId && result.CommandBatchId == payload.CommandBatchId &&
        result.ExpectedFloorRevision == payload.ExpectedFloorRevision &&
        result.ResultFloorRevision == payload.ExpectedFloorRevision + 1 &&
        result.ExpectedContentRevision == payload.ExpectedContentRevision &&
        result.ResultContentRevision == payload.ExpectedContentRevision + 1;

    internal static bool HasSealedHistory(SpaceExcelCadApplyResultV1 result) =>
        SpaceExcelCadApplyService.IsSha256(result.HistorySha256) && result.HistoryCommandCount > 0;

    internal static bool BatchMatches(SpaceElementCommandBatch batch, SpaceExcelCadApplyJobPayload payload, string planSha256) =>
        CommonBatchMatches(batch, payload, planSha256) && batch.ClientInstanceId == payload.ClientInstanceId &&
        batch.LeaseId == payload.LeaseId && batch.ExpectedContentRevision == payload.ExpectedContentRevision &&
        batch.ChangesetSha256 == planSha256;

    // 旧协议的批次用匹配作业号当客户端号，没有写入编辑租约、原内容版和变更摘要。
    internal static bool LegacyBatchMatches(SpaceElementCommandBatch batch, SpaceExcelCadApplyJobPayload payload, string planSha256) =>
        CommonBatchMatches(batch, payload, planSha256) && batch.ClientInstanceId == payload.MatchJobId &&
        batch.LeaseId is null && batch.ExpectedContentRevision is null && batch.ChangesetSha256 is null;

    private static bool CommonBatchMatches(SpaceElementCommandBatch batch, SpaceExcelCadApplyJobPayload payload, string planSha256) =>
        batch.Id == payload.CommandBatchId && batch.ModelVersionId == payload.ModelVersionId &&
        batch.FloorLogicalId == payload.FloorLogicalId && batch.ExpectedFloorRevision == payload.ExpectedFloorRevision &&
        batch.RequestHash == planSha256 && batch.ResponseJson is not null &&
        batch.ResultFloorRevision == payload.ExpectedFloorRevision + 1 &&
        batch.ResultVersionContentRevision == payload.ExpectedContentRevision + 1;
}

public sealed partial class SpaceExcelCadApplyService
{
    // 缺必需字段、字段为空或重复都按原件损坏处理，不能由默认值补成零。
    private static readonly JsonSerializerOptions ProofJson = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    public Task<SpaceExcelCadApplyDto> GetAsync(Guid versionId, Guid matchJobId, Guid applyJobId,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        if (versionId == Guid.Empty || matchJobId == Guid.Empty || applyJobId == Guid.Empty) throw NotFound();
        return ReadCommittedAsync(() => ReadOriginalAsync(versionId, matchJobId, applyJobId, cancellationToken), cancellationToken);
    }

    // 与导入预览相同的读权和会话门。只用自己的快照，调用方事务里尚未提交的写入不能当作结果。
    private async Task<T> ReadCommittedAsync<T>(Func<Task<T>> read, CancellationToken ct)
    {
        if (!context.Database.IsRelational()) return await read();
        if (context.Database.IsNpgsql() && writeAuthority is null) throw NotFound();
        if (context.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null ||
            context.ChangeTracker.HasChanges())
            throw ReadConflict();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await SpaceDesignWriteTransaction.BeginAsync(context, writeAuthority, ct,
                    requiredPermission: "space:model:read");
                var result = await read();
                await SpaceDesignWriteTransaction.CommitAsync(context, writeAuthority, transaction, ct);
                return result;
            }
            catch (Exception error) when (DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
            {
                if (attempt == 3) throw ReadConflict();
            }
            catch (SpaceProblemException error) when (error.StatusCode is 403 or 404)
            {
                throw NotFound();
            }
        }
    }

    private async Task<SpaceExcelCadApplyDto> ReadOriginalAsync(Guid versionId, Guid matchJobId, Guid applyJobId, CancellationToken ct)
    {
        var scope = await (from job in context.Jobs.AsNoTracking()
            join source in context.Sources.AsNoTracking() on job.SubjectId equals source.Id
            join version in context.Versions.AsNoTracking() on source.ModelVersionId equals version.Id
            join model in context.Models.AsNoTracking() on version.ModelId equals model.Id
            where job.Id == applyJobId && job.JobType == SpaceJobType.ExcelCadApply &&
                job.SubjectType == SpaceJobSubjectType.ModelSource && version.Id == versionId
            select new { Job = job, Source = source, Model = model }).SingleOrDefaultAsync(ct) ?? throw NotFound();
        EnsureReadable(scope.Model);

        var payload = ReadOriginalPayload(scope.Job);
        // 匹配号不属于这次应用时，等同于没有这个子资源。
        if (payload.MatchJobId != matchJobId) throw NotFound();
        if (payload.ModelVersionId != versionId)
            throw ArtifactInvalid("The stored Apply Job does not match the requested chain.");

        var steps = await (from step in context.JobSteps.AsNoTracking()
            join attempt in context.JobAttempts.AsNoTracking() on step.AttemptId equals attempt.Id
            where attempt.JobId == applyJobId && step.StepCode == SpaceExcelCadApplyJobProcessor.ApplyConfirmedArtifact &&
                (step.Status == SpaceJobStepStatus.Succeeded || step.Status == SpaceJobStepStatus.Reused)
            select new { step.CheckpointJson, step.OutputHash }).ToArrayAsync(ct);
        var batch = await context.ElementCommandBatches.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == payload.CommandBatchId, ct);

        // 两样都没有只说明还不能证明，不表示已经回滚。保留作业原状态，结果留空。
        SpaceExcelCadApplyResultV1? result = null;
        IReadOnlyList<SpaceImportReviewV1>? reviews = null;
        if (steps.Length != 0 || batch is not null)
        {
            var records = new List<SpaceExcelCadApplyResultV1>(steps.Length + 1);
            foreach (var step in steps)
            {
                if (step.CheckpointJson is null || Hash(step.CheckpointJson) != step.OutputHash)
                    throw ArtifactInvalid("原作业的检查点与封存摘要不一致。");
                records.Add(ParseOriginal<SpaceExcelCadApplyResultV1>(step.CheckpointJson));
            }
            if (batch is not null) records.Add(ParseOriginal<SpaceExcelCadApplyResultV1>(batch.ResponseJson));
            result = records[0];
            if (records.Any(item => item != result))
                throw ArtifactInvalid("原作业留下的结果记录互相矛盾。");
            var owner = scope.Job;
            if (steps.Length == 0 && result.ApplyJobId != applyJobId)
            {
                // 作业失败后可以对同一匹配重新确认，两次作业共用批次号。核实批次确属后一作业，本作业就仍是未写入。
                owner = await context.Jobs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == result.ApplyJobId &&
                    item.JobType == SpaceJobType.ExcelCadApply && item.SubjectType == SpaceJobSubjectType.ModelSource &&
                    item.SubjectId == scope.Job.SubjectId, ct) ?? throw ArtifactInvalid("原命令批次不属于任何应用作业。");
            }
            reviews = await ValidateOriginalAsync(owner, scope.Source, owner == scope.Job ? payload : ReadOriginalPayload(owner), batch, result, ct);
            if (owner != scope.Job) result = null;
        }
        if (result == null)
            reviews = payload.Pinned?.ReviewCount == null ? null : await ValidateOriginalArtifactAsync(payload, null, ct);

        return new SpaceExcelCadApplyDto(matchJobId, applyJobId, payload.CommandBatchId, scope.Job.Status.ToString(),
            payload.ExpectedContentRevision, result, IdempotentReplay: scope.Job.AttemptCount > 1,
            scope.Job.LastErrorCode, scope.Job.LastErrorSummary) { Reviews = reviews };
    }

    internal static SpaceExcelCadApplyJobPayload ReadOriginalPayload(SpaceJob job)
    {
        var payload = DeserializePayload(job.PayloadJson);
        if (Hash(job.PayloadJson) != job.InputHash)
            throw ArtifactInvalid("原应用作业的载荷与输入摘要不一致。");
        if (payload.ExcelSourceId != job.SubjectId ||
            payload.CommandBatchId != DeterministicGuid("space-excel-cad-apply-batch-v1", payload.MatchJobId, payload.ArtifactPayloadSha256))
            throw ArtifactInvalid("The stored Apply Job does not match the requested chain.");
        if (payload.SchemaVersion >= SpaceExcelCadApplyVersions.PayloadSchemaVersion)
            ParseOriginal<SpaceExcelCadApplyJobPayload>(job.PayloadJson);
        return payload;
    }

    private async Task<IReadOnlyList<SpaceImportReviewV1>?> ValidateOriginalAsync(SpaceJob job, SpaceModelSource source, SpaceExcelCadApplyJobPayload payload,
        SpaceElementCommandBatch? batch, SpaceExcelCadApplyResultV1 result, CancellationToken ct)
    {
        var sealedHistory = result.SchemaVersion == SpaceExcelCadApplyVersions.SchemaVersion;
        var versionMatches = sealedHistory
            ? payload.SchemaVersion >= SpaceExcelCadApplyVersions.PayloadSchemaVersion && SpaceExcelCadApplyProof.HasSealedHistory(result)
            : payload.Pinned == null &&
              result is { SchemaVersion: SpaceExcelCadApplyVersions.LegacySchemaVersion, HistorySha256: null, HistoryCommandCount: 0 };
        if (!versionMatches || !SpaceExcelCadApplyProof.ResultMatches(result, payload, job.Id) ||
            (payload.Pinned != null && result.ApplyPlanSha256 != SpaceExcelCadApplyEvidence.PlanHash(job.InputHash)) ||
            result.ConfirmedBy != job.RequestedBy || !SameStoredTime(result.ConfirmedAtUtc, job.RequestedAtUtc) ||
            result.AppliedAtUtc.Kind != DateTimeKind.Utc || !IsSha256(result.ApplyPlanSha256))
            throw ArtifactInvalid("The stored Apply result identity is invalid.");

        if (batch is null)
        {
            // 新版协议先提交批次再写检查点。只剩检查点时缺原件，不能推定成功。
            if (sealedHistory) throw ArtifactInvalid("原应用结果缺少已提交的命令批次。");
        }
        else
        {
            var batchMatches = sealedHistory
                ? SpaceExcelCadApplyProof.BatchMatches(batch, payload, result.ApplyPlanSha256)
                : SpaceExcelCadApplyProof.LegacyBatchMatches(batch, payload, result.ApplyPlanSha256);
            if (!batchMatches || batch.AppliedBy != job.RequestedBy || !SameStoredTime(result.AppliedAtUtc, batch.AppliedAtUtc))
                throw ArtifactInvalid("原命令批次与应用作业不一致。");
            if (sealedHistory)
            {
                var history = await context.ElementCommandRecords.AsNoTracking()
                    .Where(item => item.CommandBatchId == batch.Id).OrderBy(item => item.SequenceNo).ToArrayAsync(ct);
                if (history.Length != result.HistoryCommandCount || ComputeHistorySha256(history) != result.HistorySha256)
                    throw ArtifactInvalid("原命令历史缺失或已改变。");
            }
        }

        if ((source.State != SpaceSourceState.Imported || source.ImportedCommandBatchId != payload.CommandBatchId) &&
            !(sealedHistory && await WasUndoneAsync(payload, result, ct)))
            throw ArtifactInvalid("来源没有关联到原命令批次。");
        return await ValidateOriginalArtifactAsync(payload, result, ct);
    }

    // 撤销会解除来源与原批次的关联。原结果仍成立，但要有同一作业、同一历史的撤销批次作证。
    private async Task<bool> WasUndoneAsync(SpaceExcelCadApplyJobPayload payload, SpaceExcelCadApplyResultV1 result, CancellationToken ct)
    {
        var candidates = await context.ElementCommandBatches.AsNoTracking()
            .Where(item => item.ModelVersionId == payload.ModelVersionId && item.FloorLogicalId == payload.FloorLogicalId &&
                item.ChangesetSha256 == result.HistorySha256 && item.Id != payload.CommandBatchId)
            .Select(item => new { item.Id, item.ResponseJson, item.ResultFloorRevision, item.ResultVersionContentRevision })
            .ToArrayAsync(ct);
        return candidates.Any(item =>
        {
            var undo = ParseOriginal<CompensateSpaceExcelCadApplyResponse>(item.ResponseJson);
            return undo.Direction == SpaceExcelCadCompensationDirections.Undo && undo.CommandBatchId == item.Id &&
                undo.ApplyJobId == result.ApplyJobId && undo.MatchJobId == result.MatchJobId &&
                undo.HistorySha256 == result.HistorySha256 && undo.HistoryCommandCount == result.HistoryCommandCount &&
                undo.FloorRevision == item.ResultFloorRevision && undo.VersionContentRevision == item.ResultVersionContentRevision &&
                undo.VersionContentRevision > result.ResultContentRevision;
        });
    }

    private async Task<IReadOnlyList<SpaceImportReviewV1>?> ValidateOriginalArtifactAsync(SpaceExcelCadApplyJobPayload payload, SpaceExcelCadApplyResultV1? result,
        CancellationToken ct)
    {
        var match = await context.Jobs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == payload.MatchJobId, ct);
        if (match is not { JobType: SpaceJobType.ExcelCadMatch, SubjectType: SpaceJobSubjectType.ModelSource, Status: SpaceJobStatus.Succeeded } ||
            match.SubjectId != payload.ExcelSourceId || Hash(match.PayloadJson) != match.InputHash)
            throw ArtifactInvalid("原匹配作业与应用作业不一致。");
        var input = DeserializeMatch(match.PayloadJson);
        var stored = await (from artifact in context.Artifacts.AsNoTracking()
            join file in context.Files.AsNoTracking() on artifact.FileId equals file.Id
            where artifact.Id == payload.ArtifactId && artifact.JobId == payload.MatchJobId &&
                artifact.ModelVersionId == payload.ModelVersionId && artifact.SourceId == payload.ExcelSourceId &&
                artifact.ArtifactType == SpaceArtifactType.ExcelCadMatchPreview
            select file).SingleOrDefaultAsync(ct);
        if (input.ModelVersionId != payload.ModelVersionId || input.ExcelSourceId != payload.ExcelSourceId ||
            input.FloorLogicalId != payload.FloorLogicalId || input.ExpectedContentRevision != payload.ExpectedContentRevision ||
            stored is null || stored.State != SpaceFileState.Clean || stored.SizeBytes is < 1 or > MaximumArtifactBytes)
            throw ArtifactInvalid("原匹配制品与应用作业不一致。");

        SpaceExcelCadMatchArtifactV1 original;
        try
        {
            original = await ReadArtifactAsync(stored, ct);
        }
        catch (SpaceProblemException error) when (error.Code == SpaceErrorCodes.ExcelCadApplyArtifactInvalid)
        {
            // 底层错误可能带有存储路径，对外只说明原件不可用。
            throw ArtifactInvalid("原匹配制品缺失或已损坏。");
        }
        var rows = SpaceImportSelection.From(original).Racks.ToLookup(row => row.Disposition);
        if (original.TenantId != execution.TenantId || original.MatchJobId != payload.MatchJobId ||
            (payload.Pinned is { } pins && !SpaceExcelCadApplyEvidence.MatchesOriginal(pins, original, stored, match.InputHash)) ||
            original.ModelVersionId != payload.ModelVersionId || original.ExcelSourceId != payload.ExcelSourceId ||
            original.FloorLogicalId != payload.FloorLogicalId || original.ExpectedContentRevision != payload.ExpectedContentRevision ||
            original.ArtifactPayloadSha256 != payload.ArtifactPayloadSha256 ||
            result != null && (result.CreatedRackCount != rows[SpaceExcelCadMatchDisposition.New].Count() ||
                result.UpdatedRackCount != rows[SpaceExcelCadMatchDisposition.Update].Count() ||
                result.UnchangedRackCount != rows[SpaceExcelCadMatchDisposition.Unchanged].Count()))
            throw ArtifactInvalid("原应用结果与匹配制品不一致。");
        return payload.Pinned?.ReviewCount == null ? null : original.Import!.Reviews;
    }

    private static T ParseOriginal<T>(string? json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json ?? "", ProofJson) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw ArtifactInvalid("原应用记录不可读或缺少必需字段。");
        }
    }

    // 数据库时间精度是微秒，结果正文保留到百纳秒。
    private static bool SameStoredTime(DateTime value, DateTime stored) =>
        value.Kind == DateTimeKind.Utc && Math.Abs(value.Ticks - stored.Ticks) <= TimeSpan.TicksPerMicrosecond;

    private static SpaceProblemException ReadConflict() => new(SpaceErrorCodes.ConcurrencyConflict, 409,
        "The Excel/CAD confirmation could not be read from one committed snapshot.", "数据正在变化，请按原编号重新查询。",
        "refresh-confirmation", retryable: true);
}
