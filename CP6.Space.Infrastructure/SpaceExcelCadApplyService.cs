using CP6.Core.Persistence;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.Infrastructure;

public sealed partial class SpaceExcelCadApplyService(
    SpaceContext context,
    ISpaceExecutionContext execution,
    ISpaceDesignAccessEvaluator access,
    IServiceProvider services,
    ISpaceClock clock,
    ISpaceDesignWriteAuthority? writeAuthority = null) : ISpaceExcelCadApplyService
{
    private const long MaximumArtifactBytes = 200L * 1024L * 1024L;
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public async Task<ConfirmSpaceExcelCadMatchResponse> ConfirmAsync(
        Guid versionId,
        Guid matchJobId,
        ConfirmSpaceExcelCadMatchRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();
        ValidateRequest(versionId, matchJobId, request);

        SpaceExcelCadApplyPins? original = null;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await ConfirmOnceAsync(versionId, matchJobId, request, idempotencyKey, PinAsync, cancellationToken);
            }
            catch (Exception error) when (context.Database.IsNpgsql() &&
                DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
            {
                context.ChangeTracker.Clear();
                if (attempt >= 3) throw Conflict("确认发生并发冲突，请按原编号和原内容重试。");
            }
        }

        async Task<SpaceExcelCadApplyPins> PinAsync(ApplyAuthority authority)
        {
            var mappings = services.GetService(typeof(ISpaceExcelMappingService)) as ISpaceExcelMappingService
                ?? new SpaceExcelMappingService(context, execution, clock);
            try
            {
                var pins = await SpaceExcelCadApplyEvidence.CaptureAsync(context, services, mappings,
                    authority.Version, authority.Artifact, authority.File, authority.Chain, original?.Templates, cancellationToken);
                if (original != null && JsonSerializer.Serialize(pins, JsonOptions) != JsonSerializer.Serialize(original, JsonOptions))
                    throw ArtifactInvalid("确认重试时原提案、来源或绑定已变化，请重新匹配。");
                return original = pins;
            }
            catch (InvalidDataException error) { throw ArtifactInvalid(error.Message); }
            catch (JsonException) { throw ArtifactInvalid("原匹配作业或映射定义不可读，请重新匹配。"); }
            catch (SpaceJobProcessingException e) when (e.FailureKind == SpaceJobFailureKind.Security)
            {
                throw ArtifactInvalid(e.Message);
            }
            catch (SpaceJobProcessingException e) when (e.FailureKind == SpaceJobFailureKind.Transient)
            {
                throw new SpaceProblemException(e.ErrorCode, 503, "暂时无法核实审核人权限，请稍后按原编号重试。",
                    recoveryAction: "retry-excel-cad-confirmation", retryable: true);
            }
        }
    }

    private async Task<ConfirmSpaceExcelCadMatchResponse> ConfirmOnceAsync(Guid versionId, Guid matchJobId,
        ConfirmSpaceExcelCadMatchRequest request, string idempotencyKey,
        Func<ApplyAuthority, Task<SpaceExcelCadApplyPins>> pin, CancellationToken cancellationToken)
    {
        var operation = $"excel-cad-apply:{versionId:N}:{matchJobId:N}";
        var keyHash = IdempotencyKeyHash(operation, idempotencyKey);
        var requestHash = Hash(JsonSerializer.Serialize(request, JsonOptions));
        var authority = await LoadAuthorityAsync(
            versionId,
            matchJobId,
            request,
            cancellationToken);
        var commandBatchId = DeterministicGuid(
            "space-excel-cad-apply-batch-v1",
            matchJobId,
            request.ArtifactPayloadSha256);
        // 原键回放仍以事务内的登记为准。预读仅用于跳过不需要的父文件核验。
        SpaceReviewedImport? chain = null;
        if (authority.Artifact.Import is { Reviews.Count: > 0 } &&
            !await context.IdempotencyRecords.AsNoTracking().AnyAsync(record =>
                record.PrincipalId == execution.ActorId && record.Operation == operation &&
                record.IdempotencyKeyHash == keyHash, cancellationToken))
            chain = await SpaceReviewedImport.PrepareAsync(context, services, authority.Artifact, cancellationToken);
        await using var transaction = context.Database.IsRelational()
            ? await SpaceDesignWriteTransaction.BeginAsync(context, writeAuthority, cancellationToken)
            : null;
        var committing = false;
        try
        {
            await AcquireFloorEditLockAsync(
                versionId,
                authority.Artifact.FloorLogicalId,
                cancellationToken);
            authority = await LoadAuthorityAsync(
                versionId,
                matchJobId,
                request,
                cancellationToken,
                verified: authority);
            if (await SpaceFrozenWriteGate.FrozenReplayAsync(context, versionId, writeAuthority, cancellationToken))
            {
                var original = await ReadReplayAsync(operation, keyHash, requestHash, cancellationToken)
                    ?? throw SpaceFrozenWriteGate.Rejected();
                await SpaceDesignWriteTransaction.CommitAsync(context, writeAuthority, transaction!, cancellationToken);
                return original;
            }
            await EnsureActiveEditLeaseAsync(
                versionId,
                authority.Artifact.FloorLogicalId,
                request.LeaseId,
                request.ClientInstanceId,
                cancellationToken);
            ValidateAuthorityRevisions(
                authority,
                request,
                commandBatchId);
            var concurrentReplay = await ReadReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
            {
                if (transaction is not null)
                {
                    committing = true;
                    await SpaceDesignWriteTransaction.CommitAsync(context, writeAuthority, transaction, cancellationToken);
                }
                return concurrentReplay;
            }
            var prior = await FindPriorApplyAsync(
                matchJobId,
                commandBatchId,
                cancellationToken);
            var job = prior?.Job;
            if (job != null && authority.Source.State == SpaceSourceState.PreviewReady &&
                await SpaceImportPreviewService.Successors(context, matchJobId).AnyAsync(cancellationToken))
                throw ArtifactInvalid("已有后继审核，请核对最新预览。原申请请按原编号查回。");
            var reused = job is not null;
            var now = RequireUtcNow();
            if (job is null)
            {
                // 仅首次受理选版，不能在原键或同批次回放时重新解释模板代码。
                var enqueue = CreatePinnedRequest(authority.Artifact, request, commandBatchId,
                    await pin(authority with { Chain = chain }));
                job = SpaceJob.CreateQueued(
                    execution.TenantId,
                    enqueue.JobType,
                    enqueue.SubjectType,
                    enqueue.SubjectId,
                    SpaceJobBusinessKey.Create(enqueue),
                    enqueue.InputHash,
                    enqueue.Priority,
                    enqueue.MaxAttempts,
                    execution.ActorId,
                    now,
                    CorrelationId(),
                    enqueue.PayloadJson);
                context.Jobs.Add(job);
                await context.SaveChangesAsync(cancellationToken);
            }

            var response = Response(
                versionId,
                matchJobId,
                job,
                commandBatchId,
                reused);
            context.IdempotencyRecords.Add(SpaceIdempotencyRecord.Create(
                execution.TenantId,
                execution.ActorId,
                operation,
                keyHash,
                requestHash,
                JsonSerializer.Serialize(response, JsonOptions),
                202,
                now.AddHours(24),
                now.AddDays(90)));
            await context.SaveChangesAsync(cancellationToken);
            if (!reused)
                await EnsureActiveEditLeaseAsync(versionId, authority.Artifact.FloorLogicalId, request.LeaseId,
                    request.ClientInstanceId, cancellationToken);
            if (transaction is not null)
            {
                committing = true;
                await SpaceDesignWriteTransaction.CommitAsync(context, writeAuthority, transaction, cancellationToken);
            }
            return response;
        }
        catch (DbUpdateException error) when (!committing && !DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
        {
            if (transaction is not null)
                await transaction.RollbackAsync(CancellationToken.None);
            context.ChangeTracker.Clear();
            var concurrentReplay = await ReadReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
                return concurrentReplay;
            throw Conflict(
                "The Draft or confirmation ledger changed while Apply was queued.");
        }
    }

    internal static SpaceExcelCadApplyJobPayload BuildPayload(SpaceExcelCadMatchArtifactV1 artifact,
        ConfirmSpaceExcelCadMatchRequest request, Guid batchId, SpaceExcelCadApplyPins pins)
    {
        var schema = pins.ReviewCount == null ? SpaceExcelCadApplyVersions.PinnedPayloadSchemaVersion :
            SpaceExcelCadApplyVersions.ReviewedPayloadSchemaVersion;
        return new SpaceExcelCadApplyJobPayload(schema,
            artifact.ModelVersionId, artifact.MatchJobId, request.ArtifactId, request.ArtifactPayloadSha256,
            artifact.ExcelSourceId, artifact.FloorLogicalId, request.ClientInstanceId, request.LeaseId,
            request.ExpectedFloorRevision, request.ExpectedContentRevision, batchId) { Pinned = pins };
    }

    private static SpaceJobEnqueueRequest CreatePinnedRequest(SpaceExcelCadMatchArtifactV1 artifact,
        ConfirmSpaceExcelCadMatchRequest request, Guid batchId, SpaceExcelCadApplyPins pins)
    {
        var payload = BuildPayload(artifact, request, batchId, pins);
        if (!SpaceExcelCadApplyEvidence.Valid(payload)) throw ArtifactInvalid(SpaceExcelCadApplyEvidence.Rematch);
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        if (json.Length > SpaceExcelCadApplyEvidence.MaximumPayloadLength)
            throw ArtifactInvalid(SpaceExcelCadApplyEvidence.CapacityMessage);
        return new SpaceJobEnqueueRequest(SpaceJobType.ExcelCadApply, SpaceJobSubjectType.ModelSource,
            artifact.ExcelSourceId, Hash(json), SpaceExcelCadApplyJobProcessor.Version,
            VariantKey: $"{artifact.ModelVersionId:N}:{artifact.MatchJobId:N}:{batchId:N}",
            MaxAttempts: 5, PayloadJson: json);
    }

    private async Task<ApplyAuthority> LoadAuthorityAsync(
        Guid versionId,
        Guid matchJobId,
        ConfirmSpaceExcelCadMatchRequest request,
        CancellationToken cancellationToken,
        ApplyAuthority? verified = null)
    {
        var scope = await (
                from match in context.Jobs.AsNoTracking()
                join source in context.Sources.AsNoTracking()
                    on match.SubjectId equals source.Id
                join version in context.Versions.AsNoTracking()
                    on source.ModelVersionId equals version.Id
                join model in context.Models.AsNoTracking()
                    on version.ModelId equals model.Id
                where match.Id == matchJobId &&
                      match.JobType == SpaceJobType.ExcelCadMatch &&
                      match.SubjectType == SpaceJobSubjectType.ModelSource &&
                      version.Id == versionId
                select new
                {
                    Match = match,
                    Source = source,
                    Version = version,
                    Model = model,
                })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw NotFound();
        EnsureWritable(scope.Model);
        var matchPayload = DeserializeMatch(scope.Match.PayloadJson);
        if (scope.Match.Status != SpaceJobStatus.Succeeded ||
            scope.Source.SourceType != SpaceSourceType.Excel ||
            matchPayload.ModelVersionId != versionId ||
            matchPayload.ExcelSourceId != scope.Source.Id ||
            matchPayload.ExpectedContentRevision != request.ExpectedContentRevision)
        {
            throw Conflict(
                "The Match Artifact is no longer attached to the current Draft revision.");
        }

        var persisted = await (
                from artifact in context.Artifacts.AsNoTracking()
                join file in context.Files.AsNoTracking()
                    on artifact.FileId equals file.Id
                where artifact.JobId == matchJobId &&
                      artifact.ArtifactType ==
                          SpaceArtifactType.ExcelCadMatchPreview
                select new { Artifact = artifact, File = file })
            .Take(2)
            .ToArrayAsync(cancellationToken);
        if (persisted.Length != 1)
            throw ArtifactInvalid(
                "The Match Job does not have exactly one authoritative artifact.");
        var stored = persisted[0];
        if (stored.Artifact.Id != request.ArtifactId ||
            stored.Artifact.ModelVersionId != versionId ||
            stored.Artifact.SourceId != scope.Source.Id ||
            stored.Artifact.SchemaVersion !=
                SpaceExcelCadMatchArtifactVersions.ArtifactSchema ||
            stored.File.State != SpaceFileState.Clean ||
            stored.File.SizeBytes is < 1 or > MaximumArtifactBytes)
        {
            throw ArtifactInvalid(
                "The selected authoritative Match Artifact identity is invalid.");
        }

        if (verified is not null &&
            (stored.File.Id != verified.File.Id ||
             stored.File.StorageKey != verified.File.StorageKey ||
             stored.File.SizeBytes != verified.File.SizeBytes ||
             stored.File.Sha256 != verified.File.Sha256))
        {
            throw ArtifactInvalid("The authoritative Match Artifact file changed before confirmation.");
        }

        var value = verified?.Artifact ?? await ReadArtifactAsync(stored.File, cancellationToken);
        if (value.TenantId != execution.TenantId || value.MatchJobId != matchJobId ||
            value.ModelVersionId != versionId ||
            value.ExcelSourceId != scope.Source.Id ||
            value.FloorLogicalId != matchPayload.FloorLogicalId || value.ExpectedContentRevision != request.ExpectedContentRevision ||
            value.ArtifactPayloadSha256 != request.ArtifactPayloadSha256)
        {
            throw ArtifactInvalid(value.Import == null ? SpaceExcelCadApplyEvidence.Rematch :
                "所选预览与当前确认不一致或尚不允许确认，请重新核对。");
        }
        if (!value.Preview.CanConfirm && value.Import is not { Reviews.Count: > 0 })
        {
            if (await SpaceImportPreviewService.Successors(context, matchJobId).AnyAsync(cancellationToken))
                throw ArtifactInvalid("原匹配已有后继审核，请重新核对最新预览。");
            throw ArtifactInvalid(value.Import == null ? SpaceExcelCadApplyEvidence.Rematch :
                "所选预览与当前确认不一致或尚不允许确认，请重新核对。");
        }

        var floor = await context.FloorRevisions.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.ModelVersionId == versionId &&
                        item.LogicalId == value.FloorLogicalId,
                cancellationToken)
            ?? throw NotFound();
        return new ApplyAuthority(scope.Version, scope.Source, floor, value, stored.File);
    }

    private static void ValidateAuthorityRevisions(
        ApplyAuthority authority,
        ConfirmSpaceExcelCadMatchRequest request,
        Guid commandBatchId)
    {
        var initialConfirmation =
            authority.Version.Status == SpaceVersionStatus.Draft &&
            authority.Source.State == SpaceSourceState.PreviewReady &&
            authority.Version.ContentRevision == request.ExpectedContentRevision;
        var alreadyApplied =
            authority.Source.State == SpaceSourceState.Imported &&
            authority.Source.ImportedCommandBatchId == commandBatchId &&
            authority.Version.ContentRevision >= request.ExpectedContentRevision + 1;
        if (!initialConfirmation && !alreadyApplied)
        {
            throw Conflict(
                authority.Source.State != SpaceSourceState.PreviewReady
                    ? "Excel 来源状态已变化，请核对来源和原应用结果后重新匹配。"
                    : "草稿内容或状态已变化，请刷新草稿并重新匹配。");
        }

        var expectedFloorRevision = alreadyApplied
            ? request.ExpectedFloorRevision + 1
            : request.ExpectedFloorRevision;
        if (authority.Floor.Revision != expectedFloorRevision)
        {
            throw Conflict(
                "楼层修订已变化，请刷新草稿并重新匹配。");
        }
    }

    private async Task<SpaceExcelCadMatchArtifactV1> ReadArtifactAsync(
        SpaceFile file,
        CancellationToken cancellationToken)
    {
        var store = services.GetService(typeof(ISpaceFileStore)) as
            ISpaceFileStore ?? throw new SpaceProblemException(
                SpaceErrorCodes.JobProcessorUnavailable,
                503,
                "Private Space artifact storage is not configured.",
                recoveryAction: "configure-space-file-storage",
                retryable: true);
        try
        {
            await using var stream = await store.OpenQuarantinedReadAsync(
                file.TenantId,
                file.Id,
                file.StorageKey,
                cancellationToken);
            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 64 * 1024,
                leaveOpen: false);
            var json = await reader.ReadToEndAsync(cancellationToken);
            if (Encoding.UTF8.GetByteCount(json) != file.SizeBytes ||
                !Hash(json).Equals(file.Sha256, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "The Match Artifact file hash or size changed.");
            }
            return SpaceExcelCadMatchArtifact.Deserialize(json);
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException)
        {
            throw ArtifactInvalid("匹配制品缺失或内容摘要已变化，请重新匹配。");
        }
    }

    private async Task<PriorApply?> FindPriorApplyAsync(
        Guid matchJobId,
        Guid commandBatchId,
        CancellationToken cancellationToken)
    {
        var candidates = await context.Jobs.AsNoTracking()
            .Where(item => item.JobType == SpaceJobType.ExcelCadApply)
            .OrderByDescending(item => item.RequestedAtUtc)
            .ToArrayAsync(cancellationToken);
        foreach (var job in candidates)
        {
            SpaceExcelCadApplyJobPayload payload;
            try
            {
                payload = DeserializePayload(job.PayloadJson);
            }
            catch (SpaceProblemException)
            {
                continue;
            }
            if (payload.SchemaVersion <
                    SpaceExcelCadApplyVersions.PayloadSchemaVersion &&
                job.Status != SpaceJobStatus.Succeeded)
            {
                continue;
            }
            if (payload.MatchJobId == matchJobId &&
                payload.CommandBatchId == commandBatchId &&
                job.Status is SpaceJobStatus.Queued or
                    SpaceJobStatus.Running or SpaceJobStatus.Succeeded)
            {
                return new PriorApply(job, payload);
            }
        }
        return null;
    }

    private async Task<ConfirmSpaceExcelCadMatchResponse?> ReadReplayAsync(
        string operation,
        string keyHash,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var record = await context.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.PrincipalId == execution.ActorId &&
                        item.Operation == operation &&
                        item.IdempotencyKeyHash == keyHash,
                cancellationToken);
        if (record is null)
            return null;
        if (!record.RequestHash.Equals(requestHash, StringComparison.Ordinal) ||
            record.ReplayUntilUtc < RequireUtcNow())
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.IdempotencyConflict,
                409,
                "The Idempotency-Key was already used with different or expired input.",
                recoveryAction: "use-new-idempotency-key");
        }
        return (JsonSerializer.Deserialize<ConfirmSpaceExcelCadMatchResponse>(
                    record.ResponseJson,
                    JsonOptions) ?? throw new InvalidOperationException(
                    "The Apply Job idempotency response is invalid.")) with
        {
            IdempotentReplay = true,
        };
    }

    private static SpaceExcelCadMatchJobPayload DeserializeMatch(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SpaceExcelCadMatchJobPayload>(
                       json,
                       JsonOptions) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw ArtifactInvalid("The stored Match Job payload is invalid.");
        }
    }

    private static SpaceExcelCadApplyJobPayload DeserializePayload(string json)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<SpaceExcelCadApplyJobPayload>(
                              json,
                              JsonOptions) ?? throw new JsonException();
            if (payload.SchemaVersion is < 1 or >
                    SpaceExcelCadApplyVersions.ReviewedPayloadSchemaVersion ||
                !SpaceExcelCadApplyEvidence.Valid(payload) ||
                (payload.SchemaVersion >= SpaceExcelCadApplyVersions.PinnedPayloadSchemaVersion &&
                    JsonSerializer.Serialize(payload, JsonOptions) != json) ||
                payload.ModelVersionId == Guid.Empty ||
                payload.MatchJobId == Guid.Empty ||
                payload.ArtifactId == Guid.Empty ||
                !IsSha256(payload.ArtifactPayloadSha256) ||
                payload.ExcelSourceId == Guid.Empty ||
                payload.FloorLogicalId == Guid.Empty ||
                (payload.SchemaVersion >=
                    SpaceExcelCadApplyVersions.PayloadSchemaVersion &&
                 (payload.ClientInstanceId == Guid.Empty ||
                  payload.LeaseId == Guid.Empty)) ||
                payload.ExpectedFloorRevision < 0 ||
                payload.ExpectedContentRevision < 0 ||
                payload.CommandBatchId == Guid.Empty)
            {
                throw new JsonException();
            }
            return payload;
        }
        catch (JsonException)
        {
            throw ArtifactInvalid("The stored Apply Job payload is invalid.");
        }
    }

    private static void ValidateResult(
        SpaceExcelCadApplyResultV1 result,
        SpaceExcelCadApplyJobPayload payload,
        Guid applyJobId)
    {
        if (result.SchemaVersion is < SpaceExcelCadApplyVersions.LegacySchemaVersion or
                > SpaceExcelCadApplyVersions.SchemaVersion ||
            !SpaceExcelCadApplyProof.ResultMatches(result, payload, applyJobId) ||
            result.ConfirmedBy == Guid.Empty ||
            result.ConfirmedAtUtc.Kind != DateTimeKind.Utc ||
            result.AppliedAtUtc.Kind != DateTimeKind.Utc ||
            !IsSha256(result.ApplyPlanSha256) ||
            (result.SchemaVersion >= SpaceExcelCadApplyVersions.SchemaVersion &&
             !SpaceExcelCadApplyProof.HasSealedHistory(result)))
        {
            throw ArtifactInvalid("The stored Apply result identity is invalid.");
        }
    }

    private static void ValidateRequest(
        Guid versionId,
        Guid matchJobId,
        ConfirmSpaceExcelCadMatchRequest request)
    {
        if (versionId == Guid.Empty || matchJobId == Guid.Empty ||
            !request.Confirmed || request.ArtifactId == Guid.Empty ||
            !IsSha256(request.ArtifactPayloadSha256) ||
            request.ExpectedContentRevision is < 0 or long.MaxValue ||
            request.ExpectedFloorRevision is < 0 or long.MaxValue ||
            request.ClientInstanceId == Guid.Empty ||
            request.LeaseId == Guid.Empty)
        {
            throw Invalid(
                "Explicit confirmation, artifact identity, edit lease and expected revisions are required.");
        }
    }

    private async Task EnsureActiveEditLeaseAsync(
        Guid versionId,
        Guid floorLogicalId,
        Guid leaseId,
        Guid clientInstanceId,
        CancellationToken cancellationToken)
    {
        var now = await ReadAuthoritativeUtcNowAsync(cancellationToken);
        var lease = await context.EditLeases.AsNoTracking()
            .SingleOrDefaultAsync(candidate =>
                candidate.ModelVersionId == versionId &&
                candidate.FloorLogicalId == floorLogicalId,
                cancellationToken);
        if (lease is null ||
            lease.LeaseId != leaseId ||
            lease.OwnerUserId != execution.ActorId ||
            lease.ClientInstanceId != clientInstanceId ||
            lease.IsExpired(now))
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.EditLeaseLost,
                409,
                "The floor edit lease is missing, expired, or owned by another session.",
                recoveryAction: "acquire-edit-lease");
        }
    }

    private async Task<DateTime> ReadAuthoritativeUtcNowAsync(
        CancellationToken cancellationToken)
    {
        var now = (context.Database.IsSqlServer() || context.Database.IsNpgsql())
            ? await DatabaseUtcClock.ReadUtcNowAsync(context, cancellationToken)
            : clock.UtcNow;
        return now.Kind == DateTimeKind.Utc
            ? now
            : DateTime.SpecifyKind(now, DateTimeKind.Utc);
    }

    private async Task AcquireFloorEditLockAsync(
        Guid versionId,
        Guid floorLogicalId,
        CancellationToken cancellationToken)
    {
        var resource = $"cp6:space:floor-edit:{execution.TenantId:N}:" +
                       $"{versionId:N}:{floorLogicalId:N}";
        if (!await SpaceResourceLocks.TryAcquireTransactionAsync(
                context, resource, 15000, cancellationToken))
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.EditLeaseHeld,
                409,
                "The floor edit session is busy.",
                recoveryAction: "retry-excel-cad-confirmation",
                retryable: true);
        }
    }

    private void EnsureReadable(SpaceModel model)
    {
        if (model.Mode != SpaceModelMode.DesignV1 ||
            model.CutoverState != SpaceModelCutoverState.DesignV1)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.DesignApiDisabled,
                404,
                "The Design API is not enabled for this Site.",
                recoveryAction: "use-legacy-api");
        }
        access.EnsureSiteAccess(model.SiteId, write: false);
    }

    private void EnsureWritable(SpaceModel model)
    {
        EnsureReadable(model);
        access.EnsureSiteAccess(model.SiteId, write: true);
    }

    private void EnsureExecutionContext()
    {
        if (execution.IsExternal)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.ExternalSubjectDenied,
                403,
                "External principals cannot confirm Excel/CAD Match Artifacts.",
                recoveryAction: "use-internal-space-principal");
        }
        if (execution.TenantId == Guid.Empty ||
            execution.ActorId == Guid.Empty ||
            execution.TenantId != context.CurrentTenantId)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.TenantScopeDenied,
                403,
                "The Space tenant scope was denied.",
                recoveryAction: "reauthenticate");
        }
    }

    private DateTime RequireUtcNow()
    {
        var now = clock.UtcNow;
        if (now.Kind != DateTimeKind.Utc)
            throw new InvalidOperationException("The Space clock must return UTC.");
        return now;
    }

    private Guid CorrelationId() =>
        execution is ISpaceCorrelationContext correlation &&
        correlation.CorrelationId != Guid.Empty
            ? correlation.CorrelationId
            : Guid.NewGuid();

    private static ConfirmSpaceExcelCadMatchResponse Response(
        Guid versionId,
        Guid matchJobId,
        SpaceJob job,
        Guid commandBatchId,
        bool replay) => new(
        matchJobId,
        job.Id,
        commandBatchId,
        job.Status.ToString(),
        $"/api/space/design/v1/versions/{versionId:D}/excel-cad-matches/" +
        $"{matchJobId:D}/confirmations/{job.Id:D}",
        replay);

    private static string IdempotencyKeyHash(string operation, string key)
    {
        var normalized = key?.Trim();
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Length > 200)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.IdempotencyKeyRequired,
                400,
                "A valid Idempotency-Key is required.",
                recoveryAction: "supply-idempotency-key");
        }
        return Hash($"{operation}\n{normalized}");
    }

    internal static Guid DeterministicGuid(
        string purpose,
        Guid identity,
        string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{purpose}\n{identity:N}\n{value}"));
        var guidBytes = bytes[..16];
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x50);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);
        return new Guid(guidBytes);
    }

    internal static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();

    internal static bool IsSha256(string? value) =>
        value is { Length: 64 } &&
        value.All(character =>
            Uri.IsHexDigit(character) && !char.IsUpper(character));

    private static SpaceProblemException Invalid(string detail) => new(
        SpaceErrorCodes.ExcelCadApplyInvalid,
        422,
        "The Excel/CAD confirmation request is invalid.",
        detail,
        "review-match-and-confirm-again");

    private static SpaceProblemException NotFound() => new(
        SpaceErrorCodes.ExcelCadApplyNotFound,
        404,
        "The Excel/CAD confirmation was not found.",
        recoveryAction: "reload-match");

    private static SpaceProblemException Conflict(string detail) => new(
        SpaceErrorCodes.ConcurrencyConflict,
        409,
        "The Draft changed before the Excel/CAD match could be applied.",
        detail,
        "rebuild-match-artifact",
        retryable: true);

    private static SpaceProblemException ArtifactInvalid(string detail) => new(
        SpaceErrorCodes.ExcelCadApplyArtifactInvalid,
        422,
        "The authoritative Excel/CAD Match Artifact cannot be applied.",
        detail,
        "rebuild-match-artifact");

    private sealed record ApplyAuthority(
        SpaceModelVersion Version,
        SpaceModelSource Source,
        SpaceFloorRevision Floor,
        SpaceExcelCadMatchArtifactV1 Artifact,
        SpaceFile File,
        SpaceReviewedImport? Chain = null);

    private sealed record PriorApply(
        SpaceJob Job,
        SpaceExcelCadApplyJobPayload Payload);
}
