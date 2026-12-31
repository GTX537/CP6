using System.Data;
using CP6.Core.Persistence;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Space.Infrastructure;

public interface ISpaceArtifactWriteAuthority
{
    Task<DateTime?> AuthorizeTenantAsync(SpaceContext context, CancellationToken cancellationToken);
    void ConfirmTenantExpiry(DateTime? expiresAt);
    Task AuthorizeImportReviewerAsync(SpaceContext context, Guid actor, CancellationToken ct) =>
        throw new SpaceJobProcessingException(SpaceJobFailureKind.Transient, "SPACE_DESIGN_AUTHORITY_REQUIRED",
            "无法核实审核人的当前权限，请稍后按原编号重试。");
    Task AuthorizeDesignActorAsync(SpaceContext context, Guid actor, SpaceJobType kind, CancellationToken ct) =>
        throw new SpaceJobProcessingException(SpaceJobFailureKind.Security, "SPACE_DESIGN_AUTHORITY_REQUIRED",
            "无法核对作业原申请人的设计权限。");
}

internal sealed class SpaceArtifactWriteTransaction(
    SpaceContext context,
    SpaceJobLease lease,
    ISpaceFileStore? files,
    IDbContextTransaction? transaction,
    ISpaceArtifactWriteAuthority? authority,
    DateTime? expiresAt,
    SpaceJob? currentJob,
    bool completingJob = false) : IAsyncDisposable
{
    private readonly List<(Guid FileId, string StorageKey)> _published = [];
    private readonly DateTime? _completionLeaseExpiry = completingJob ? currentJob?.LockExpiresAtUtc : null;
    private bool _preservePublished;
    private Guid? _designVersion;

    // 匹配预览只提交隔离文件和制品，沿用已受理作业的读取资格。任何来源或场景写回均须另核申请人。
    private bool MatchArtifactOnly => files != null && currentJob?.JobType == SpaceJobType.ExcelCadMatch;

    internal SpaceJob? CompletionJob => completingJob ? currentJob : null;

    internal async Task RequireDesignAsync(Guid versionId, CancellationToken ct)
    {
        if (!context.Database.IsNpgsql()) return;
        if (currentJob == null || authority == null)
            throw new SpaceJobLeaseLostException("无法确认原作业的当前领取。");
        if (!MatchArtifactOnly)
            await authority.AuthorizeDesignActorAsync(context, currentJob.RequestedBy, currentJob.JobType, ct);
        await SpaceFrozenWriteGate.CheckWorkerAsync(context, currentJob, versionId, ct);
        _designVersion = versionId;
    }

    internal static Task<SpaceArtifactWriteTransaction> BeginMetadataAsync(SpaceContext context, SpaceJobLease lease,
        ISpaceArtifactWriteAuthority? authority, CancellationToken cancellationToken, bool completingJob = false)
    {
        if (context.Database.IsNpgsql() && authority is null)
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Resource, SpaceErrorCodes.JobProcessorUnavailable,
                "Main authority is unavailable for the source processing write.");

        return BeginAsync(context, lease, null, authority, cancellationToken, completingJob);
    }

    internal static async Task<SpaceArtifactWriteTransaction> BeginAsync(SpaceContext context, SpaceJobLease lease,
        ISpaceFileStore? files, ISpaceArtifactWriteAuthority? authority, CancellationToken cancellationToken,
        bool completingJob = false)
    {
        if (!context.Database.IsRelational())
            return new(context, lease, files, null, null, null, null);

        var main = context.Database.IsNpgsql() ? authority : null;
        for (var attempt = 1; ; attempt++)
        {
            var isolation = completingJob ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable;
            var tx = await context.Database.BeginTransactionAsync(isolation, cancellationToken);
            try
            {
                if (main is null)
                    return new(context, lease, files, tx, null, null, null);

                var expiry = await main.AuthorizeTenantAsync(context, cancellationToken);
                var jobs = completingJob
                    ? context.Jobs.FromSqlInterpolated($"""
                        SELECT j.* FROM public."Space_Job" AS j
                        WHERE j."TenantId" = {lease.TenantId} AND j."Id" = {lease.JobId}
                        FOR UPDATE
                        """)
                    : context.Jobs.FromSqlInterpolated($"""
                        SELECT j.* FROM public."Space_Job" AS j
                        WHERE j."TenantId" = {lease.TenantId} AND j."Id" = {lease.JobId}
                        FOR SHARE
                        """).AsNoTracking();
                var job = await jobs.SingleOrDefaultAsync(cancellationToken)
                    ?? throw new SpaceJobLeaseLostException("The artifact Job is no longer available.");
                await VerifyLeaseAsync(context, job, lease, cancellationToken, completingJob);
                return new(context, lease, files, tx, main, expiry, job, completingJob);
            }
            catch (Exception error) when (main is not null && DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
            {
                await tx.DisposeAsync();
                if (attempt == 3)
                    throw new SpaceJobProcessingException(SpaceJobFailureKind.Transient, "SPACE_ARTIFACT_AUTHORITY_CHANGED",
                        "The artifact write authority changed concurrently.");
            }
            catch
            {
                await tx.DisposeAsync();
                throw;
            }
        }
    }

    internal async Task PublishAsync(Guid fileId, ISpaceQuarantineWriteSession session, CancellationToken cancellationToken)
    {
        if (files is null)
            throw new InvalidOperationException("Artifact publication requires private file storage.");
        await session.CommitAsync(cancellationToken);
        _published.Add((fileId, session.StorageKey));
    }

    internal async Task<SpaceModelSource> LockMetadataSourceAsync(SpaceModelSource input, SpaceFile inputFile,
        CancellationToken cancellationToken)
    {
        if (!context.Database.IsNpgsql())
            return input;

        await RequireDesignAsync(input.ModelVersionId, cancellationToken);

        // The preceding step may have tracked these rows. Lock and read the current
        // file before its source, in the same order as the file-state owner.
        context.ChangeTracker.Clear();
        var file = await SpaceFileReferenceLock.LoadAsync(context, lease.TenantId, inputFile.Id, includeDeleted: false, cancellationToken);
        if (file is not { State: SpaceFileState.Clean } || file.Sha256 != inputFile.Sha256 ||
            file.StorageKey != inputFile.StorageKey || file.SizeBytes != inputFile.SizeBytes)
        {
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Security, SpaceErrorCodes.SourceUnsafe,
                "The current source file is not clean or no longer matches the Job input.");
        }

        var source = await context.Sources.FromSqlInterpolated($"""
            SELECT s.* FROM public."Space_ModelSource" AS s
            WHERE s."TenantId" = {lease.TenantId} AND s."Id" = {input.Id}
            FOR UPDATE
            """).SingleOrDefaultAsync(cancellationToken);
        if (source is null)
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Input, SpaceErrorCodes.SourceNotFound,
                "The source is no longer available.");
        if (source.ModelVersionId != input.ModelVersionId || source.SourceType != input.SourceType ||
            source.FileId != file.Id || source.Sha256 != input.Sha256 || source.ParserVersion != input.ParserVersion ||
            source.MappingProfileId != input.MappingProfileId || source.MappingProfileVersion != input.MappingProfileVersion ||
            source.Unit != input.Unit || source.ScaleToMillimeters != input.ScaleToMillimeters || source.TransformJson != input.TransformJson)
        {
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Input, SpaceErrorCodes.SourceUnsafe,
                "The current source no longer matches the Job input.");
        }

        return source;
    }

    internal async Task CommitAsync(CancellationToken cancellationToken, Action<DateTime>? confirmDeadline = null)
    {
        if (transaction is null)
        {
            _preservePublished = true;
            return;
        }

        if (currentJob is not null)
        {
            if (_designVersion is Guid version)
            {
                var held = await context.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_space_gate_v1.heads
                        WHERE tenant_id={currentJob.TenantId} AND version_id={version} AND binding_id IS NULL
                          AND lock_xact=pg_current_xact_id_if_assigned()) AS "Value"
                    """).SingleAsync(cancellationToken);
                if (!held) throw new SpaceJobProcessingException(SpaceJobFailureKind.Transient,
                    "SPACE_GATE_STALE", "原作业的版本锁已失效，请按原键恢复。");
                if (!MatchArtifactOnly)
                    await authority!.AuthorizeDesignActorAsync(context, currentJob.RequestedBy, currentJob.JobType, cancellationToken);
            }
            // Completion already changed the exclusively locked Job and released its lease in the same transaction.
            var now = completingJob
                ? await DatabaseUtcClock.ReadUtcNowAsync(context, cancellationToken)
                : await VerifyLeaseAsync(context, currentJob, lease, cancellationToken);
            if (completingJob && _completionLeaseExpiry!.Value <= now)
                throw new SpaceJobLeaseLostException("The Job lease expired before commit.");
            authority!.ConfirmTenantExpiry(expiresAt);
            confirmDeadline?.Invoke(now);
        }
        cancellationToken.ThrowIfCancellationRequested();

        // A lost acknowledgement can follow a committed catalog that owns these objects.
        _preservePublished = true;
        try
        {
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception)
        {
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Transient, "SPACE_ARTIFACT_COMMIT_UNKNOWN",
                "The Job write commit outcome is unknown. A later Job attempt recovers its persisted output.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (transaction is not null)
                await transaction.DisposeAsync();
        }
        finally
        {
            if (!_preservePublished)
            {
                foreach (var (fileId, storageKey) in _published)
                {
                    try
                    {
                        await files!.DeleteAsync(lease.TenantId, fileId, storageKey, CancellationToken.None);
                    }
                    catch
                    {
                        // Retention cleanup remains the fallback for orphaned objects.
                    }
                }
            }
        }
    }

    private static async Task<DateTime> VerifyLeaseAsync(SpaceContext context, SpaceJob job, SpaceJobLease lease,
        CancellationToken cancellationToken, bool completingJob = false)
    {
        if (job.JobType != lease.JobType || job.SubjectType != lease.SubjectType || job.SubjectId != lease.SubjectId ||
            job.InputHash != lease.InputHash || job.AttemptCount != lease.AttemptNo ||
            job.LeaseRevision < lease.LeaseRevision || job.LeaseRevision < job.AttemptCount)
            throw new SpaceJobLeaseLostException("The Job no longer matches this worker lease.");
        var now = await DatabaseUtcClock.ReadUtcNowAsync(context, cancellationToken);
        job.EnsureLease(lease.AttemptId, lease.WorkerId, now);
        if (!completingJob && job.CancellationRequestedAtUtc.HasValue)
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Transient, "SPACE_ARTIFACT_JOB_CANCEL_PENDING",
                "The artifact Job has a pending cancellation.");
        return now;
    }
}
