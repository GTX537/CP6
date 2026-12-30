using CP6.Core.Persistence;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Space.Infrastructure;

public sealed partial class SpaceDesignV1Service :
    ISpaceDesignV1Service,
    ISpaceDesignCodingService
{
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;
    private const string BlankVersionMode = "Blank";
    private const string PublishedVersionMode = "PublishedVersion";
    private const string SystemTemplateVersionMode = "SystemTemplate";
    private const string TenantTemplateVersionMode = "TenantTemplate";
    private const string CodingDecisionModify = "modify";
    private const string CodingDecisionUnchanged = "unchanged";
    private const string CodingDecisionProtected = "protected";
    private const string CodingDecisionConflict = "conflict";

    private static readonly TimeSpan TemplateInitializationLeaseDuration =
        TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly SpaceContext _context;
    private readonly ISpaceExecutionContext _execution;
    private readonly ISpaceClock _clock;
    private readonly ISpaceCursorCodec _cursorCodec;
    private readonly ISpaceDesignAccessEvaluator _access;
    private readonly SpaceVersionCloneCoordinator _clone;
    private readonly SpaceSourceCoordinator _sources;
    private readonly ISpaceLocationCodeRuleProvider _codingRules;
    private readonly ISpaceDesignWriteAuthority? _writeAuthority;

    public SpaceDesignV1Service(
        SpaceContext context,
        ISpaceExecutionContext execution,
        ISpaceClock clock,
        ISpaceCursorCodec cursorCodec,
        ISpaceDesignAccessEvaluator access,
        SpaceVersionCloneCoordinator clone,
        SpaceSourceCoordinator sources,
        ISpaceLocationCodeRuleProvider? codingRules = null,
        ISpaceDesignWriteAuthority? writeAuthority = null)
    {
        _context = context;
        _execution = execution;
        _clock = clock;
        _cursorCodec = cursorCodec;
        _access = access;
        _clone = clone;
        _sources = sources;
        _codingRules = codingRules ?? EmptySpaceLocationCodeRuleProvider.Instance;
        _writeAuthority = writeAuthority;
    }

    private async Task<IDbContextTransaction> BeginModelEditAsync(CancellationToken ct, string? additionalPermission = null)
    {
        if (!_context.Database.IsNpgsql() || _writeAuthority is null)
            return await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        // PostgreSQL can abort at the root when an earlier holder changed its row.
        // Only retry admission here, before the Owner has made any changes.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SpaceDesignWriteTransaction.BeginAsync(_context, _writeAuthority, ct, additionalPermission);
            }
            catch (Exception error) when (DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
            {
                if (attempt == 3)
                    throw Conflict(SpaceErrorCodes.ConcurrencyConflict, "The Space write authority changed concurrently.",
                        "reload-current-resource");
            }
        }
    }

    private Task CommitModelEditAsync(IDbContextTransaction tx, CancellationToken ct)
        => SpaceDesignWriteTransaction.CommitAsync(_context, _writeAuthority, tx, ct);

    private sealed class EmptySpaceLocationCodeRuleProvider :
        ISpaceLocationCodeRuleProvider
    {
        public static readonly EmptySpaceLocationCodeRuleProvider Instance = new();

        public Task<SpaceLocationCodingCatalog> GetCatalogAsync(
            Guid siteId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SpaceLocationCodingCatalog(null, []));
    }

    public async Task<SpaceModelDto> GetModelAsync(
        Guid siteId,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        var model = await FindModelBySiteAsync(siteId, cancellationToken);
        EnsureReadable(model);
        return ToDto(model);
    }

    public async Task<SpacePage<SpaceVersionDto>> GetVersionsAsync(
        Guid siteId,
        string? status,
        int limit,
        string? cursor,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        limit = NormalizeLimit(limit);
        var parsedStatus = ParseOptionalEnum<SpaceVersionStatus>(
            status,
            nameof(status));
        var model = await FindModelBySiteAsync(siteId, cancellationToken);
        EnsureReadable(model);

        var filterHash = Hash(
            $"site={siteId:D}\nstatus={Normalize(status)}\nlimit={limit}");
        var offset = ReadOffset(cursor, "versions", filterHash);

        var query = _context.Versions
            .AsNoTracking()
            .Where(version =>
                version.ModelId == model.Id &&
                version.Purpose == SpaceModelVersionPurpose.Production);
        if (parsedStatus.HasValue)
            query = query.Where(version => version.Status == parsedStatus.Value);

        var rows = await query
            .OrderByDescending(version => version.VersionNo)
            .ThenBy(version => version.Id)
            .Skip(offset)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);
        var visibleVersionIds = rows
            .Take(limit)
            .Select(version => version.Id)
            .ToArray();
        var blockingCounts = visibleVersionIds.Length == 0
            ? new Dictionary<Guid, int>()
            : await _context.Issues
                .AsNoTracking()
                .Where(issue =>
                    issue.ModelVersionId.HasValue &&
                    visibleVersionIds.Contains(issue.ModelVersionId.Value) &&
                    issue.Status == SpaceIssueStatus.Open &&
                    issue.Severity == SpaceIssueSeverity.Blocking)
                .GroupBy(issue => issue.ModelVersionId!.Value)
                .Select(group => new
                {
                    VersionId = group.Key,
                    Count = group.Count(),
                })
                .ToDictionaryAsync(
                    item => item.VersionId,
                    item => item.Count,
                    cancellationToken);
        return Page(
            rows,
            limit,
            offset,
            "versions",
            filterHash,
            version => ToDto(
                version,
                model.SiteId,
                blockingCounts.GetValueOrDefault(version.Id)));
    }

    public async Task<SpaceVersionDto> GetVersionAsync(
        Guid versionId,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        var result = await (
                from version in _context.Versions.AsNoTracking()
                join model in _context.Models.AsNoTracking()
                    on version.ModelId equals model.Id
                where version.Id == versionId
                select new { Version = version, Model = model })
            .SingleOrDefaultAsync(cancellationToken);
        if (result is null)
            throw NotFound(SpaceErrorCodes.VersionNotFound, "Space version");

        EnsureReadable(result.Model);
        var openBlockingCount = await _context.Issues
            .AsNoTracking()
            .CountAsync(
                issue =>
                    issue.ModelVersionId == versionId &&
                    issue.Status == SpaceIssueStatus.Open &&
                    issue.Severity == SpaceIssueSeverity.Blocking,
                cancellationToken);
        return ToDto(result.Version, result.Model.SiteId, openBlockingCount);
    }

    public async Task<IReadOnlyList<SpaceSceneFloorDto>> GetFloorsAsync(
        Guid versionId,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        EnsureInternalEditor();
        var model = await FindModelByVersionAsync(versionId, cancellationToken);
        EnsureReadable(model);

        var floors = await _context.FloorRevisions
            .AsNoTracking()
            .Where(candidate =>
                candidate.ModelVersionId == versionId &&
                candidate.LifecycleState == SpaceLifecycleState.Active)
            .OrderBy(candidate => candidate.Level)
            .ThenBy(candidate => candidate.FloorCode)
            .ThenBy(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);
        return floors.Select(ToSceneDto).ToArray();
    }

    public async Task<CreateSpaceFloorResponse> CreateFloorAsync(
        Guid versionId,
        CreateSpaceFloorRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        EnsureInternalEditor();
        ArgumentNullException.ThrowIfNull(request);

        var relational = _context.Database.IsRelational();
        if (relational)
        {
            if (_context.Database.CurrentTransaction is not null ||
                System.Transactions.Transaction.Current is not null ||
                System.Transactions.TransactionsDatabaseFacadeExtensions.GetEnlistedTransaction(_context.Database) is not null)
            {
                throw new InvalidOperationException(
                    "Floor creation requires its own transaction; a caller transaction cannot be retried or committed here.");
            }

            _context.ChangeTracker.DetectChanges();
            if (_context.ChangeTracker.HasChanges())
            {
                throw new InvalidOperationException(
                    "Floor creation requires a clean context so caller changes are not saved or discarded by transaction recovery.");
            }
        }

        const int maximumAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await CreateFloorAttemptAsync(versionId, request, idempotencyKey, cancellationToken);
            }
            catch (Exception exception) when (relational &&
                DatabaseFailureClassifier.Classify(exception).CanRetryTransaction)
            {
                // Finish rollback/disposal before discarding the failed writes.
                // A fresh attempt rechecks access, replay and content revision.
                if (_context.Database.CurrentTransaction is not null)
                    throw new InvalidOperationException("Floor recovery requires the failed transaction to be disposed first.", exception);
                _context.ChangeTracker.Clear();
                if (attempt >= maximumAttempts)
                    throw;
            }
        }
    }

    private async Task<CreateSpaceFloorResponse> CreateFloorAttemptAsync(
        Guid versionId,
        CreateSpaceFloorRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var model = await FindModelByVersionAsync(versionId, cancellationToken);
        EnsureWritable(model);
        await SpaceFrozenWriteGate.DiscloseAsync(_context, versionId, _writeAuthority, cancellationToken);

        var normalizedRequest = new CreateSpaceFloorRequest(
            RequireText(request.FloorCode, 100, "floorCode"),
            RequireText(request.Name, 200, "name"),
            request.Level,
            request.Elevation,
            request.Height,
            request.ExpectedContentRevision,
            request.Width,
            request.Depth);
        if (normalizedRequest.Height < 0)
        {
            throw Invalid(
                "height",
                "height must be greater than or equal to zero.");
        }
        if (normalizedRequest.ExpectedContentRevision < 0)
        {
            throw Invalid(
                "expectedContentRevision",
                "expectedContentRevision must be greater than or equal to zero.");
        }
        if (normalizedRequest.Width.HasValue != normalizedRequest.Depth.HasValue ||
            normalizedRequest.Width is <= 0 ||
            normalizedRequest.Depth is <= 0)
        {
            throw Invalid(
                "floorBoundary",
                "width and depth must either both be omitted or both be positive millimeter values.");
        }

        var operation = $"create-floor:{versionId:D}";
        var requestHash = Hash(
            JsonSerializer.Serialize(normalizedRequest, JsonOptions));
        var keyHash = IdempotencyKeyHash(operation, idempotencyKey);
        var replay = await ReadFloorReplayAsync(
            operation,
            keyHash,
            requestHash,
            cancellationToken);
        if (replay is not null)
            return replay;

        await using var transaction = await BeginModelEditAsync(cancellationToken);
        try
        {
            await AcquireVersionFloorInitializationLockAsync(
                versionId,
                cancellationToken);
            replay = await ReadFloorReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (replay is not null)
            {
                await CommitModelEditAsync(transaction, cancellationToken);
                return replay;
            }

            await SpaceFrozenWriteGate.CheckAsync(_context, versionId, cancellationToken);
            var version = await _context.Versions
                              .SingleOrDefaultAsync(
                                  candidate => candidate.Id == versionId,
                                  cancellationToken)
                          ?? throw NotFound(
                              SpaceErrorCodes.VersionNotFound,
                              "Space version");
            if (version.Purpose != SpaceModelVersionPurpose.Production ||
                version.Status != SpaceVersionStatus.Draft)
            {
                throw Conflict(
                    SpaceErrorCodes.VersionStateInvalid,
                    "Only a production Draft version accepts new floors.",
                    "open-or-create-draft");
            }
            if (version.ContentRevision !=
                normalizedRequest.ExpectedContentRevision)
            {
                throw Conflict(
                    SpaceErrorCodes.ConcurrencyConflict,
                    $"Expected content revision " +
                    $"{normalizedRequest.ExpectedContentRevision}, but the " +
                    $"current revision is {version.ContentRevision}.",
                    "reload-design-project");
            }
            if (await _context.FloorRevisions.AnyAsync(
                    candidate =>
                        candidate.ModelVersionId == versionId &&
                        candidate.FloorCode == normalizedRequest.FloorCode,
                    cancellationToken))
            {
                throw Conflict(
                    SpaceErrorCodes.VersionConflict,
                    "The Draft already contains that floor code.",
                    "choose-another-floor-code");
            }

            var floor = SpaceFloorRevision.Create(
                _execution.TenantId,
                versionId,
                Guid.NewGuid(),
                model.SiteId,
                normalizedRequest.Level,
                normalizedRequest.FloorCode,
                normalizedRequest.Name,
                normalizedRequest.Elevation,
                normalizedRequest.Height);
            if (normalizedRequest.Width.HasValue &&
                normalizedRequest.Depth.HasValue)
            {
                floor.ConfigureBoundary(
                    RectangularBoundary(
                        normalizedRequest.Width.Value,
                        normalizedRequest.Depth.Value),
                    "LOCAL_MM_Z_UP");
            }
            _context.FloorRevisions.Add(floor);
            version.TouchContent();
            await _context.SaveChangesAsync(cancellationToken);

            var response = new CreateSpaceFloorResponse(
                ToSceneDto(floor),
                version.ContentRevision,
                IdempotentReplay: false);
            _context.IdempotencyRecords.Add(
                NewIdempotencyRecord(
                    operation,
                    keyHash,
                    requestHash,
                    JsonSerializer.Serialize(response, JsonOptions),
                    HttpCreated));
            await _context.SaveChangesAsync(cancellationToken);
            await CommitModelEditAsync(transaction, cancellationToken);
            return response;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<SpaceDesignSceneDto> GetSceneAsync(
        Guid versionId,
        Guid floorLogicalId,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        if (versionId == Guid.Empty)
            throw NotFound(SpaceErrorCodes.VersionNotFound, "Space version");
        if (floorLogicalId == Guid.Empty)
        {
            throw NotFound(
                SpaceErrorCodes.LogicalIdNotFound,
                "Space floor logical identity");
        }

        var scope = await (
                from version in _context.Versions.AsNoTracking()
                join model in _context.Models.AsNoTracking()
                    on version.ModelId equals model.Id
                where version.Id == versionId
                select new { Version = version, Model = model })
            .SingleOrDefaultAsync(cancellationToken);
        if (scope is null)
            throw NotFound(SpaceErrorCodes.VersionNotFound, "Space version");
        EnsureReadable(scope.Model);

        var floor = await _context.FloorRevisions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate =>
                    candidate.ModelVersionId == versionId &&
                    candidate.LogicalId == floorLogicalId,
                cancellationToken);
        if (floor is null)
        {
            throw NotFound(
                SpaceErrorCodes.LogicalIdNotFound,
                "Space floor logical identity");
        }

        var zones = await _context.ZoneRevisions
            .AsNoTracking()
            .Where(candidate =>
                candidate.ModelVersionId == versionId &&
                candidate.FloorLogicalId == floorLogicalId)
            .OrderBy(candidate => candidate.ZoneCode)
            .ThenBy(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);
        var zoneLogicalIds = zones
            .Select(candidate => candidate.LogicalId)
            .ToArray();
        var aisles = zoneLogicalIds.Length == 0
            ? []
            : await _context.AisleRevisions
                .AsNoTracking()
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    zoneLogicalIds.Contains(candidate.ZoneLogicalId))
                .OrderBy(candidate => candidate.AisleCode)
                .ThenBy(candidate => candidate.LogicalId)
                .ToArrayAsync(cancellationToken);
        var racks = await _context.RackRevisions
            .AsNoTracking()
            .Where(candidate =>
                candidate.ModelVersionId == versionId &&
                candidate.FloorLogicalId == floorLogicalId)
            .OrderBy(candidate => candidate.RackCode)
            .ThenBy(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);
        var rackLogicalIds = racks
            .Select(candidate => candidate.LogicalId)
            .ToArray();
        var rackLevels = rackLogicalIds.Length == 0
            ? []
            : await _context.RackLevelRevisions
                .AsNoTracking()
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    rackLogicalIds.Contains(candidate.RackLogicalId))
                .OrderBy(candidate => candidate.RackLogicalId)
                .ThenBy(candidate => candidate.LevelNo)
                .ThenBy(candidate => candidate.LogicalId)
                .ToArrayAsync(cancellationToken);
        var locations = await _context.LocationRevisions
            .AsNoTracking()
            .Where(candidate =>
                candidate.ModelVersionId == versionId &&
                candidate.FloorLogicalId == floorLogicalId)
            .OrderBy(candidate => candidate.LocationCode)
            .ThenBy(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);
        var elements = await _context.ElementRevisions
            .AsNoTracking()
            .Where(candidate =>
                candidate.ModelVersionId == versionId &&
                candidate.FloorLogicalId == floorLogicalId)
            .OrderBy(candidate => candidate.ElementType)
            .ThenBy(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);
        var elementRevisionIds = elements
            .Select(candidate => candidate.Id)
            .ToArray();
        var attributes = elementRevisionIds.Length == 0
            ? []
            : await _context.ElementAttributes
                .AsNoTracking()
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    elementRevisionIds.Contains(candidate.ElementRevisionId))
                .OrderBy(candidate => candidate.ElementRevisionId)
                .ThenBy(candidate => candidate.Namespace)
                .ThenBy(candidate => candidate.Key)
                .ToArrayAsync(cancellationToken);
        var locationLogicalIds = locations
            .Select(candidate => candidate.LogicalId)
            .ToArray();
        var locationExternalBindings = locationLogicalIds.Length == 0
            ? []
            : await _context.LocationExternalBindings
                .AsNoTracking()
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    locationLogicalIds.Contains(candidate.LocationLogicalId))
                .OrderBy(candidate => candidate.LocationLogicalId)
                .ThenBy(candidate => candidate.BindingMode)
                .ThenBy(candidate => candidate.ExternalLocationId)
                .ToArrayAsync(cancellationToken);
        var designTargetIds = rackLogicalIds
            .Concat(rackLevels.Select(candidate => candidate.LogicalId))
            .Concat(locationLogicalIds)
            .Distinct()
            .ToArray();
        var designAttributes = designTargetIds.Length == 0
            ? []
            : await _context.DesignAttributes
                .AsNoTracking()
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    designTargetIds.Contains(candidate.ObjectLogicalId))
                .OrderBy(candidate => candidate.ObjectType)
                .ThenBy(candidate => candidate.ObjectLogicalId)
                .ThenBy(candidate => candidate.Namespace)
                .ThenBy(candidate => candidate.Key)
                .ToArrayAsync(cancellationToken);

        return new SpaceDesignSceneDto(
            SpaceDesignSceneContract.SchemaVersion,
            SpaceDesignSceneContract.Authority,
            RuntimeOverlayIncluded: false,
            scope.Version.Id,
            scope.Model.SiteId,
            scope.Version.Status.ToString(),
            scope.Version.ContentRevision,
            scope.Version.ContentHash,
            ToSceneDto(floor),
            zones.Select(ToSceneDto).ToArray(),
            aisles.Select(ToSceneDto).ToArray(),
            racks.Select(ToSceneDto).ToArray(),
            rackLevels.Select(ToSceneDto).ToArray(),
            locations.Select(ToSceneDto).ToArray(),
            elements.Select(ToSceneDto).ToArray(),
            attributes.Select(ToSceneDto).ToArray(),
            locationExternalBindings.Select(ToSceneDto).ToArray(),
            designAttributes.Select(ToSceneDto).ToArray());
    }

    public async Task<SpacePublishedViewerSceneDto> GetPublishedSceneAsync(
        Guid siteId,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        var model = await FindModelBySiteAsync(siteId, cancellationToken);
        EnsureReadable(model);

        if (model.CurrentPublishedVersionId is not Guid publishedVersionId)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.VersionNotFound,
                404,
                "Current Published space version",
                recoveryAction: "publish-version");
        }

        var published = await _context.Versions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate =>
                    candidate.Id == publishedVersionId &&
                    candidate.ModelId == model.Id &&
                    candidate.Purpose == SpaceModelVersionPurpose.Production &&
                    candidate.Status == SpaceVersionStatus.Published,
                cancellationToken);
        if (published is null)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.VersionNotFound,
                404,
                "Current Published space version",
                recoveryAction: "reconcile-published-version");
        }

        var floorLogicalIds = await _context.FloorRevisions
            .AsNoTracking()
            .Where(candidate =>
                candidate.ModelVersionId == publishedVersionId &&
                candidate.LifecycleState == SpaceLifecycleState.Active)
            .OrderBy(candidate => candidate.Level)
            .ThenBy(candidate => candidate.FloorCode)
            .ThenBy(candidate => candidate.LogicalId)
            .Select(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);

        var floors = new List<SpaceDesignSceneDto>(floorLogicalIds.Length);
        foreach (var floorLogicalId in floorLogicalIds)
        {
            floors.Add(await GetSceneAsync(
                publishedVersionId,
                floorLogicalId,
                cancellationToken));
        }

        if (floors.Any(scene =>
                scene.ModelVersionId != publishedVersionId ||
                scene.SiteId != siteId ||
                scene.VersionStatus != SpaceVersionStatus.Published.ToString() ||
                scene.ContentRevision != published.ContentRevision ||
                !string.Equals(
                    scene.ContentHash,
                    published.ContentHash,
                    StringComparison.Ordinal) ||
                scene.RuntimeOverlayIncluded))
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.PublishedVersionChanged,
                409,
                "Published scene authority changed while it was being read.",
                recoveryAction: "reload-published-scene",
                retryable: true);
        }

        var publishedPointerIsCurrent = await _context.Models
            .AsNoTracking()
            .AnyAsync(
                candidate =>
                    candidate.Id == model.Id &&
                    candidate.CurrentPublishedVersionId == publishedVersionId,
                cancellationToken);
        var publishedAuthorityIsCurrent = await _context.Versions
            .AsNoTracking()
            .AnyAsync(
                candidate =>
                    candidate.Id == publishedVersionId &&
                    candidate.ModelId == model.Id &&
                    candidate.Purpose == SpaceModelVersionPurpose.Production &&
                    candidate.Status == SpaceVersionStatus.Published &&
                    candidate.ContentRevision == published.ContentRevision &&
                    candidate.ContentHash == published.ContentHash,
                cancellationToken);
        if (!publishedPointerIsCurrent || !publishedAuthorityIsCurrent)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.PublishedVersionChanged,
                409,
                "Published scene authority changed while it was being read.",
                recoveryAction: "reload-published-scene",
                retryable: true);
        }

        return new SpacePublishedViewerSceneDto(
            SpaceDesignSceneContract.SchemaVersion,
            SpaceDesignSceneContract.Authority,
            RuntimeOverlayIncluded: false,
            siteId,
            publishedVersionId,
            published.PublishedAtUtc,
            published.ContentRevision,
            published.ContentHash,
            floors);
    }

    public Task<ApplySpaceElementCommandBatchResponse>
        ApplyElementCommandsAsync(
            Guid versionId,
            Guid floorLogicalId,
            ApplySpaceElementCommandBatchRequest request,
            CancellationToken cancellationToken = default) =>
        RetryEditAsync(() => ApplyElementCommandsCoreAsync(
            versionId,
            floorLogicalId,
            request,
            maximumCommandCount: 100,
            cancellationToken));

    public Task<ApplySpaceElementCommandBatchResponse>
        ApplyCadElementCommandsAsync(
            Guid versionId,
            Guid floorLogicalId,
            ApplySpaceElementCommandBatchRequest request,
            CancellationToken cancellationToken = default) =>
        RetryEditAsync(() => ApplyElementCommandsCoreAsync(
            versionId,
            floorLogicalId,
            request,
            SpaceCadReviewWorkspaceVersions.MaximumApplyChanges,
            cancellationToken));

    private async Task<ApplySpaceElementCommandBatchResponse>
        ApplyElementCommandsCoreAsync(
            Guid versionId,
            Guid floorLogicalId,
            ApplySpaceElementCommandBatchRequest request,
            int maximumCommandCount,
        CancellationToken cancellationToken,
        Review? review = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();

        var inputHash = ElementInputHash(versionId, floorLogicalId, request);
        var requestHash = review == null ? inputHash : ReviewedHash(inputHash, review.Expected);

        await using var transaction = await BeginModelEditAsync(cancellationToken);
        try
        {
            var model = await FindModelByVersionAsync(versionId, cancellationToken);
            EnsureWritable(model);
            // 只读核对已经按本人过滤登记。预演不能因其他人的同号记录而改变结论。
            var original = review?.CheckingRegistration == true ? null :
                await ReadElementCommandReplayAsync(request.CommandBatchId, requestHash, review, cancellationToken);
            if (original != null)
            {
                await CommitModelEditAsync(transaction, cancellationToken);
                return original;
            }
            await SpaceFrozenWriteGate.CheckAsync(_context, versionId, cancellationToken);
            await AcquireFloorEditLockAsync(
                versionId,
                floorLogicalId,
                cancellationToken);
            await EnsureActiveEditLeaseAsync(
                versionId,
                floorLogicalId,
                request.LeaseId,
                request.ClientInstanceId,
                cancellationToken);
            var version = await _context.Versions
                              .SingleOrDefaultAsync(
                                  candidate => candidate.Id == versionId,
                                  cancellationToken)
                          ?? throw NotFound(
                              SpaceErrorCodes.VersionNotFound,
                              "Space version");
            if (version.Status != SpaceVersionStatus.Draft)
            {
                throw Conflict(
                    SpaceErrorCodes.VersionStateInvalid,
                    "Only a Draft version accepts editor commands.",
                    "open-or-create-draft");
            }
            if (request.ExpectedContentRevision.HasValue &&
                (version.ContentRevision != request.ExpectedContentRevision.Value ||
                 !string.Equals(
                     version.ContentHash,
                     request.ExpectedContentHash,
                     StringComparison.Ordinal)))
            {
                if (review != null)
                    throw Conflict(SpaceErrorCodes.VersionConflict, "草稿内容已变化，请保留修改并重新预览。", "preview-master-again");
                throw Conflict(
                    SpaceErrorCodes.ParseChangesetStale,
                    "The CAD changeset no longer matches the current Draft revision.",
                    "start-new-cad-parse");
            }

            var floor = await _context.FloorRevisions
                            .SingleOrDefaultAsync(
                                candidate =>
                                    candidate.ModelVersionId == versionId &&
                                    candidate.LogicalId == floorLogicalId,
                                cancellationToken)
                        ?? throw NotFound(
                            SpaceErrorCodes.LogicalIdNotFound,
                            "Space floor logical identity");
            if (floor.Revision != request.ExpectedFloorRevision)
            {
                throw Conflict(
                    SpaceErrorCodes.FloorRevisionConflict,
                    $"Expected floor revision {request.ExpectedFloorRevision}, " +
                    $"but the current revision is {floor.Revision}.",
                    "reload-floor-scene");
            }

            ValidateElementCommandBatch(request, maximumCommandCount);

            var targetIds = request.Commands
                .Where(command => command.Type !=
                    SpaceElementCommandContract.CreateElement)
                .Select(command => command.TargetLogicalId)
                .ToArray();
            var createIds = request.Commands
                .Where(command => command.Type ==
                    SpaceElementCommandContract.CreateElement)
                .Select(command => command.TargetLogicalId)
                .ToArray();
            var elements = await _context.ElementRevisions
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    candidate.FloorLogicalId == floorLogicalId &&
                    targetIds.Contains(candidate.LogicalId))
                .ToDictionaryAsync(
                    candidate => candidate.LogicalId,
                    cancellationToken);
            var racks = await _context.RackRevisions
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    candidate.FloorLogicalId == floorLogicalId &&
                    targetIds.Contains(candidate.LogicalId))
                .ToDictionaryAsync(
                    candidate => candidate.LogicalId,
                    cancellationToken);
            if (elements.Keys.Intersect(racks.Keys).Any() ||
                elements.Count + racks.Count != targetIds.Length)
            {
                throw NotFound(
                    SpaceErrorCodes.LogicalIdNotFound,
                    "Space editor object logical identity");
            }
            if (createIds.Length > 0 &&
                await LogicalIdsExistAsync(versionId, createIds, cancellationToken))
            {
                throw Conflict(
                    SpaceErrorCodes.CommandConflict,
                    "A CreateElement target logical identity already exists.",
                    "create-new-command-batch");
            }

            var elementRevisionIds = elements.Values
                .Select(element => element.Id)
                .ToArray();
            var loadedAttributes = await _context.ElementAttributes
                .Where(attribute =>
                    attribute.ModelVersionId == versionId &&
                    elementRevisionIds.Contains(attribute.ElementRevisionId))
                .ToListAsync(cancellationToken);
            var attributesByElement = loadedAttributes
                .GroupBy(attribute => attribute.ElementRevisionId)
                .ToDictionary(
                    group => group.Key,
                    group => group.ToList());
            var rackIds = racks.Keys.ToArray();
            var rackLevels = await _context.RackLevelRevisions
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    rackIds.Contains(candidate.RackLogicalId))
                .ToListAsync(cancellationToken);

            var sourceIds = request.Commands
                .Where(command => command.CreateElement?.SourceId is not null)
                .Select(command => command.CreateElement!.SourceId!.Value)
                .Distinct()
                .ToArray();
            var sources = sourceIds.Length == 0
                ? new Dictionary<Guid, SpaceModelSource>()
                : await _context.Sources
                    .Where(candidate =>
                        candidate.ModelVersionId == versionId &&
                        sourceIds.Contains(candidate.Id))
                    .ToDictionaryAsync(candidate => candidate.Id, cancellationToken);
            if (sources.Count != sourceIds.Length)
            {
                throw NotFound(
                    SpaceErrorCodes.SourceNotFound,
                    "Space CAD source");
            }
            var locations = await _context.LocationRevisions
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    candidate.FloorLogicalId == floorLogicalId &&
                    candidate.RackLogicalId.HasValue &&
                    rackIds.Contains(candidate.RackLogicalId.Value))
                .ToListAsync(cancellationToken);

            ValidateCommandTargets(
                request.Commands,
                elements,
                racks,
                rackLevels,
                locations,
                request.ChangesetSha256 is not null);
            await ValidateRackArrayCodesAsync(
                versionId,
                request.Commands,
                racks,
                review,
                cancellationToken);

            var batch = review?.CheckingRegistration == true ? null : SpaceElementCommandBatch.Create(
                _execution.TenantId,
                request.CommandBatchId,
                versionId,
                floorLogicalId,
                request.ClientInstanceId,
                request.LeaseId,
                request.ExpectedFloorRevision,
                request.ExpectedContentRevision,
                request.ExpectedContentHash,
            review?.Expected ?? request.ChangesetSha256,
                requestHash,
                _execution.ActorId,
                RequireUtcNow());
            if (batch != null) _context.ElementCommandBatches.Add(batch);

            var affectedElementCommands =
                new Dictionary<Guid, SpaceElementCommandDto>();
            var beforeElements =
                new Dictionary<Guid, SpaceSceneElementDto>();
            var beforeElementAttributes =
                new Dictionary<Guid,
                    IReadOnlyList<SpaceSceneElementAttributeDto>>();
            var affectedRacks = new Dictionary<Guid, SpaceRackRevision>();
            var affectedRackLevels =
                new Dictionary<Guid, SpaceRackLevelRevision>();
            var affectedLocations =
                new Dictionary<Guid, SpaceLocationRevision>();
            for (var index = 0; index < request.Commands.Count; index++)
            {
                var command = request.Commands[index];
                string beforeJson;
                string afterJson;
                string payloadJson;
                if (command.Type == SpaceElementCommandContract.CreateElement)
                {
                    var payload = command.CreateElement!;
                    var element = SpaceElementRevision.Create(
                        _execution.TenantId,
                        versionId,
                        command.TargetLogicalId,
                        floorLogicalId,
                        payload.ElementType,
                        payload.GeometryJson,
                        payload.ParentLogicalId);
                    element.ConfigurePlacement(
                        payload.X,
                        payload.Y,
                        payload.Z,
                        payload.RotationZ,
                        payload.Width,
                        payload.Height,
                        payload.Depth);
                    element.ConfigureBusinessLink(
                        payload.BusinessCode,
                        payload.LinkedEntityType,
                        payload.LinkedLogicalId);
                    if (payload.SourceId.HasValue)
                    {
                        element.AttachSource(
                            sources[payload.SourceId.Value],
                            payload.SourceRef);
                    }
                    _context.ElementRevisions.Add(element);
                    var attributes = new List<SpaceElementAttribute>();
                    ApplyElementAttributes(element, attributes, payload.Attributes);
                    elements[element.LogicalId] = element;
                    attributesByElement[element.Id] = attributes;
                    beforeJson = "{}";
                    payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
                    afterJson = ElementAuditJson(element, attributes);
                    affectedElementCommands[element.LogicalId] = command;
                }
                else if (elements.TryGetValue(
                        command.TargetLogicalId,
                        out var element))
                {
                    if (!attributesByElement.TryGetValue(
                            element.Id,
                            out var attributes))
                    {
                        attributes = [];
                        attributesByElement[element.Id] = attributes;
                    }

                    if (!beforeElements.ContainsKey(element.LogicalId))
                    {
                        beforeElements[element.LogicalId] = ToSceneDto(element);
                        beforeElementAttributes[element.LogicalId] = attributes
                            .Where(attribute => !attribute.IsDeleted)
                            .OrderBy(attribute => attribute.Namespace)
                            .ThenBy(attribute => attribute.Key)
                            .Select(ToSceneDto)
                            .ToArray();
                    }

                    beforeJson = ElementAuditJson(element, attributes);
                    payloadJson = ApplyElementCommand(
                        command,
                        element,
                        attributes);
                    afterJson = ElementAuditJson(element, attributes);
                    affectedElementCommands[element.LogicalId] = command;
                }
                else
                {
                    var rack = racks[command.TargetLogicalId];
                    var relatedLevels = rackLevels
                        .Where(level => level.RackLogicalId == rack.LogicalId)
                        .ToList();
                    var relatedLocations = locations
                        .Where(location =>
                            location.RackLogicalId == rack.LogicalId)
                        .ToList();
                    beforeJson = RackAuditJson(
                        rack,
                        relatedLevels,
                        relatedLocations);
                    if (command.Type ==
                        SpaceElementCommandContract.GenerateRackArray)
                    {
                        var generated = GenerateRackArray(
                            versionId,
                            floorLogicalId,
                            rack,
                            relatedLevels,
                            relatedLocations,
                            command.GenerateRackArray!,
                            review == null ? null : command.CommandId);
                        foreach (var generatedRack in generated.Racks)
                        {
                            racks[generatedRack.LogicalId] = generatedRack;
                            affectedRacks[generatedRack.LogicalId] =
                                generatedRack;
                        }
                        foreach (var level in generated.Levels)
                        {
                            rackLevels.Add(level);
                            affectedRackLevels[level.LogicalId] = level;
                        }
                        foreach (var location in generated.Locations)
                        {
                            locations.Add(location);
                            affectedLocations[location.LogicalId] = location;
                        }
                        payloadJson = JsonSerializer.Serialize(
                            command.GenerateRackArray,
                            JsonOptions);
                        afterJson = JsonSerializer.Serialize(
                            new
                            {
                                Source = JsonSerializer.Deserialize<JsonElement>(
                                    RackAuditJson(
                                        rack,
                                        relatedLevels,
                                        relatedLocations)),
                                GeneratedRacks = generated.Racks.Select(
                                    generatedRack =>
                                        JsonSerializer.Deserialize<JsonElement>(
                                            RackAuditJson(
                                                generatedRack,
                                                generated.Levels.Where(level =>
                                                    level.RackLogicalId ==
                                                    generatedRack.LogicalId),
                                                generated.Locations.Where(
                                                    location =>
                                                        location.RackLogicalId ==
                                                        generatedRack.LogicalId))))
                                    .ToArray(),
                            },
                            JsonOptions);
                    }
                    else
                    {
                        payloadJson = ApplyRackCommand(
                            command,
                            rack,
                            relatedLevels,
                            relatedLocations);
                        afterJson = RackAuditJson(
                            rack,
                            relatedLevels,
                            relatedLocations);
                        affectedRacks[rack.LogicalId] = rack;
                        foreach (var level in relatedLevels)
                            affectedRackLevels[level.LogicalId] = level;
                        foreach (var location in relatedLocations)
                            affectedLocations[location.LogicalId] = location;
                    }
                }

                if (batch == null) continue;
                _context.ElementCommandRecords.Add(
                    SpaceElementCommandRecord.Create(
                        _execution.TenantId,
                        command.CommandId,
                        batch,
                        index,
                        command.Type,
                        command.TargetLogicalId,
                        payloadJson,
                        beforeJson,
                        afterJson));
            }

            var sourceLocationIds = await ReviewChangesAsync(model, version, floor,
                request.CommandBatchId, inputHash, review, cancellationToken);
            floor.AdvanceRevision(request.ExpectedFloorRevision);
            version.TouchContent();
            await ProcessMasterChangesAsync(model, version, floorLogicalId, request.CommandBatchId,
                sourceLocationIds, review, cancellationToken);

            var affected = affectedElementCommands
                .OrderBy(pair => pair.Key)
                .Select(pair =>
                {
                    var element = elements[pair.Key];
                    var attributes = attributesByElement[element.Id];
                    return new SpaceElementCommandResultDto(
                        pair.Value.CommandId,
                        pair.Value.Type,
                        pair.Key,
                        ToSceneDto(element),
                        attributes
                        .Where(attribute => !attribute.IsDeleted)
                        .OrderBy(attribute => attribute.Namespace)
                        .ThenBy(attribute => attribute.Key)
                        .Select(ToSceneDto)
                        .ToArray(),
                        beforeElements.GetValueOrDefault(pair.Key),
                        beforeElementAttributes.GetValueOrDefault(pair.Key));
                })
                .ToArray();
            var response = new ApplySpaceElementCommandBatchResponse(
                request.CommandBatchId,
                floor.Revision,
                version.ContentRevision,
                affected,
                IdempotentReplay: false,
                affectedRacks.Values
                    .OrderBy(candidate => candidate.RackCode)
                    .ThenBy(candidate => candidate.LogicalId)
                    .Select(ToSceneDto)
                    .ToArray(),
                affectedRackLevels.Values
                    .OrderBy(candidate => candidate.RackLogicalId)
                    .ThenBy(candidate => candidate.LevelNo)
                    .Select(ToSceneDto)
                    .ToArray(),
                affectedLocations.Values
                    .OrderBy(candidate => candidate.RackLogicalId)
                    .ThenBy(candidate => candidate.LevelNo)
                    .ThenBy(candidate => candidate.ColumnNo)
                    .ThenBy(candidate => candidate.DepthNo)
                    .Select(ToSceneDto)
                    .ToArray());
            if (review?.Preview == true)
            {
                if (review.CheckingRegistration)
                {
                    await CheckOwnCommandIdsAsync(versionId, floorLogicalId, request.Commands.Select(x => x.CommandId).ToArray(),
                        SpaceErrorCodes.CommandConflict, cancellationToken);
                    await EnsureActiveEditLeaseAsync(versionId, floorLogicalId, request.LeaseId, request.ClientInstanceId, cancellationToken);
                }
                await EndPreviewAsync(transaction, cancellationToken);
                return response;
            }
            batch!.Complete(
                floor.Revision,
                version.ContentRevision,
                JsonSerializer.Serialize(response, JsonOptions));
            await _context.SaveChangesAsync(cancellationToken);
            await EnsureActiveEditLeaseAsync(versionId, floorLogicalId, request.LeaseId, request.ClientInstanceId, cancellationToken);
            await CommitModelEditAsync(transaction, cancellationToken);
            return response;
        }
        catch (Exception error) when (DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
        {
            // PostgreSQL 已明确整笔中止，释放事务后按原命令重试。提交确认未知不进入这里。
            _context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateException error) when (error.GetBaseException() is not Npgsql.PostgresException
            { SqlState: "23514", MessageText: "SOURCE_VERSION_FROZEN" })
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw Conflict(
                SpaceErrorCodes.CommandConflict,
                "The command batch conflicted with a concurrent editor write.",
                "reload-floor-scene");
        }
        catch (ArgumentException exception)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw Invalid("commands", exception.Message);
        }
        catch (OverflowException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw Invalid(
                "commands",
                "The command result exceeds the supported coordinate or sequence range.");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw;
        }
    }

    public Task<ApplySpaceLayoutCommandBatchResponse>
        ApplyLayoutCommandsAsync(
            Guid versionId,
            Guid floorLogicalId,
            ApplySpaceLayoutCommandBatchRequest request,
            CancellationToken cancellationToken = default) =>
        RetryEditAsync(() => ApplyLayoutCommandsCoreAsync(
            versionId,
            floorLogicalId,
            request,
            maximumCommandCount: 100,
            requestHashBinding: null,
            configureFloor: null,
            cancellationToken));

    private async Task<ApplySpaceLayoutCommandBatchResponse>
        ApplyLayoutCommandsCoreAsync(
            Guid versionId,
            Guid floorLogicalId,
            ApplySpaceLayoutCommandBatchRequest request,
            int maximumCommandCount,
            string? requestHashBinding,
            Action<SpaceFloorRevision>? configureFloor,
        CancellationToken cancellationToken,
        Review? review = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();

        var inputHash = LayoutInputHash(versionId, floorLogicalId, request, requestHashBinding);
        var requestHash = review == null ? inputHash : ReviewedHash(inputHash, review.Expected);

        await using var transaction = await BeginModelEditAsync(cancellationToken);
        try
        {
            var model = await FindModelByVersionAsync(versionId, cancellationToken);
            EnsureWritable(model);
            // 只读核对已经按本人过滤登记。预演不能因其他人的同号记录而改变结论。
            var original = review?.CheckingRegistration == true ? null :
                await ReadLayoutCommandReplayAsync(request.CommandBatchId, requestHash, review, cancellationToken);
            if (original != null)
            {
                await CommitModelEditAsync(transaction, cancellationToken);
                return original;
            }
            await SpaceFrozenWriteGate.CheckAsync(_context, versionId, cancellationToken);
            await AcquireFloorEditLockAsync(
                versionId,
                floorLogicalId,
                cancellationToken);
            await EnsureActiveEditLeaseAsync(
                versionId,
                floorLogicalId,
                request.LeaseId,
                request.ClientInstanceId,
                cancellationToken);

            var version = await _context.Versions
                              .SingleOrDefaultAsync(
                                  candidate => candidate.Id == versionId,
                                  cancellationToken)
                          ?? throw NotFound(
                              SpaceErrorCodes.VersionNotFound,
                              "Space version");
            if (version.Status != SpaceVersionStatus.Draft)
            {
                throw Conflict(
                    SpaceErrorCodes.VersionStateInvalid,
                    "Only a Draft version accepts layout commands.",
                    "open-or-create-draft");
            }

            var floor = await _context.FloorRevisions
                            .SingleOrDefaultAsync(
                                candidate =>
                                    candidate.ModelVersionId == versionId &&
                                    candidate.LogicalId == floorLogicalId,
                                cancellationToken)
                        ?? throw NotFound(
                            SpaceErrorCodes.LogicalIdNotFound,
                            "Space floor logical identity");
            if (floor.Revision != request.ExpectedFloorRevision ||
                version.ContentRevision != request.ExpectedContentRevision)
            {

                if (floor.Revision != request.ExpectedFloorRevision)
                {
                    throw Conflict(
                        SpaceErrorCodes.FloorRevisionConflict,
                        $"Expected floor revision {request.ExpectedFloorRevision}, " +
                        $"but the current revision is {floor.Revision}.",
                        "reload-floor-scene");
                }
                throw Conflict(
                    SpaceErrorCodes.VersionConflict,
                    $"Expected content revision {request.ExpectedContentRevision}, " +
                    $"but the current revision is {version.ContentRevision}.",
                    "reload-floor-scene");
            }

            ValidateLayoutCommandBatch(request, maximumCommandCount);
            configureFloor?.Invoke(floor);

            var newLogicalIds = ExpandCreatedLayoutLogicalIds(request.Commands);
            if (newLogicalIds.Count != newLogicalIds.Distinct().Count() ||
                await LogicalIdsExistAsync(
                    versionId,
                    newLogicalIds.ToArray(),
                    cancellationToken))
            {
                throw Conflict(
                    SpaceErrorCodes.CommandConflict,
                    "A layout command logical identity already exists.",
                    "create-new-command-batch");
            }

            var persistedZones = await _context.ZoneRevisions
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    candidate.FloorLogicalId == floorLogicalId)
                .ToListAsync(cancellationToken);
            var persistedZoneIds = persistedZones
                .Where(candidate =>
                    candidate.LifecycleState == SpaceLifecycleState.Active)
                .Select(candidate => candidate.LogicalId)
                .ToHashSet();
            var zoneCodes = persistedZones
                .Where(candidate =>
                    candidate.LifecycleState == SpaceLifecycleState.Active)
                .Select(candidate => candidate.ZoneCode)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var persistedAisles = await _context.AisleRevisions
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    persistedZoneIds.Contains(candidate.ZoneLogicalId))
                .ToListAsync(cancellationToken);
            var aisleZones = persistedAisles
                .Where(candidate =>
                    candidate.LifecycleState == SpaceLifecycleState.Active)
                .ToDictionary(
                candidate => candidate.LogicalId,
                candidate => candidate.ZoneLogicalId);
            var aisleCodes = persistedAisles
                .Where(candidate =>
                    candidate.LifecycleState == SpaceLifecycleState.Active)
                .Select(candidate => (candidate.ZoneLogicalId, candidate.AisleCode))
                .ToHashSet();
            var persistedRacks = await _context.RackRevisions
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    candidate.FloorLogicalId == floorLogicalId)
                .ToListAsync(cancellationToken);
            var rackCodes = persistedRacks
                .Where(candidate =>
                    candidate.LifecycleState == SpaceLifecycleState.Active)
                .Select(candidate => (candidate.ZoneLogicalId, candidate.RackCode))
                .ToHashSet();
            var persistedLevels = await _context.RackLevelRevisions
                .Where(candidate => candidate.ModelVersionId == versionId)
                .ToListAsync(cancellationToken);
            var persistedLocations = await _context.LocationRevisions
                .Where(candidate =>
                    candidate.ModelVersionId == versionId &&
                    candidate.FloorLogicalId == floorLogicalId)
                .ToListAsync(cancellationToken);
            var locationCodes = (await _context.LocationRevisions
                    .Where(candidate =>
                        candidate.ModelVersionId == versionId &&
                        candidate.LocationCode != null)
                    .Select(candidate => candidate.LocationCode!)
                    .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var zones = new Dictionary<Guid, SpaceZoneRevision>();
            var aisles = new Dictionary<Guid, SpaceAisleRevision>();
            var racks = new Dictionary<Guid, SpaceRackRevision>();
            var levels = new List<SpaceRackLevelRevision>();
            var locations = new List<SpaceLocationRevision>();
            var commandResults = new List<SpaceLayoutCommandResultDto>();
            var batch = review?.CheckingRegistration == true ? null : SpaceElementCommandBatch.Create(
                _execution.TenantId,
                request.CommandBatchId,
                versionId,
                floorLogicalId,
                request.ClientInstanceId,
                request.LeaseId,
                request.ExpectedFloorRevision,
                request.ExpectedContentRevision,
                expectedContentHash: null,
                changesetSha256: review?.Expected,
                requestHash,
                _execution.ActorId,
                RequireUtcNow());
            if (batch != null) _context.ElementCommandBatches.Add(batch);

            void EnsureRackParentIsValid(
                Guid zoneLogicalId,
                Guid? aisleLogicalId)
            {
                if (!persistedZoneIds.Contains(zoneLogicalId))
                {
                    throw NotFound(
                        SpaceErrorCodes.LogicalIdNotFound,
                        "Space zone logical identity");
                }
                if (aisleLogicalId.HasValue &&
                    (!aisleZones.TryGetValue(
                         aisleLogicalId.Value,
                         out var aisleZoneId) ||
                     aisleZoneId != zoneLogicalId))
                {
                    throw Invalid(
                        "commands.layoutRack.aisleLogicalId",
                        "The aisle must exist in the selected zone.");
                }
            }

            for (var index = 0; index < request.Commands.Count; index++)
            {
                var command = request.Commands[index];
                string afterJson;
                var beforeJson = "{}";
                string payloadJson;
                switch (command.Type)
                {
                    case SpaceLayoutCommandContract.CreateZone:
                    {
                        var payload = command.CreateZone!;
                        if (!zoneCodes.Add(payload.ZoneCode.Trim()))
                        {
                            if (review != null) review.Conflicts[command.TargetLogicalId] = "duplicate-code";
                            else
                                throw Conflict(
                                    SpaceErrorCodes.CommandConflict,
                                    $"Zone code '{payload.ZoneCode}' is already active on the floor.",
                                    "choose-unique-layout-code");
                        }
                        var zone = SpaceZoneRevision.Create(
                            _execution.TenantId,
                            versionId,
                            command.TargetLogicalId,
                            floorLogicalId,
                            payload.ZoneCode,
                            payload.ZoneType,
                            payload.Name);
                        zone.ConfigureShape(
                            payload.PolygonJson,
                            payload.Color,
                            payload.CapabilityFlags);
                        zones.Add(zone.LogicalId, zone);
                        persistedZoneIds.Add(zone.LogicalId);
                        _context.ZoneRevisions.Add(zone);
                        payloadJson = JsonSerializer.Serialize(
                            payload,
                            JsonOptions);
                        afterJson = JsonSerializer.Serialize(
                            ToSceneDto(zone),
                            JsonOptions);
                        break;
                    }
                    case SpaceLayoutCommandContract.CreateAisle:
                    {
                        var payload = command.CreateAisle!;
                        if (!persistedZoneIds.Contains(payload.ZoneLogicalId))
                        {
                            throw NotFound(
                                SpaceErrorCodes.LogicalIdNotFound,
                                "Space zone logical identity");
                        }
                        if (!AddScopedCode(
                                aisleCodes,
                                payload.ZoneLogicalId,
                                payload.AisleCode))
                        {
                            if (review != null) review.Conflicts[command.TargetLogicalId] = "duplicate-code";
                            else
                                throw Conflict(
                                    SpaceErrorCodes.CommandConflict,
                                    $"Aisle code '{payload.AisleCode}' is already active in the zone.",
                                    "choose-unique-layout-code");
                        }
                        var aisle = SpaceAisleRevision.Create(
                            _execution.TenantId,
                            versionId,
                            command.TargetLogicalId,
                            payload.ZoneLogicalId,
                            payload.AisleCode,
                            payload.Direction,
                            payload.Name);
                        aisle.ConfigureShape(
                            payload.PolygonJson,
                            payload.CenterlineJson);
                        aisles.Add(aisle.LogicalId, aisle);
                        aisleZones.Add(aisle.LogicalId, aisle.ZoneLogicalId);
                        _context.AisleRevisions.Add(aisle);
                        payloadJson = JsonSerializer.Serialize(
                            payload,
                            JsonOptions);
                        afterJson = JsonSerializer.Serialize(
                            ToSceneDto(aisle),
                            JsonOptions);
                        break;
                    }
                    case SpaceLayoutCommandContract.CreateRack:
                    {
                        var payload = command.CreateRack!;
                        if (!persistedZoneIds.Contains(payload.ZoneLogicalId))
                        {
                            throw NotFound(
                                SpaceErrorCodes.LogicalIdNotFound,
                                "Space zone logical identity");
                        }
                        if (payload.AisleLogicalId.HasValue &&
                            (!aisleZones.TryGetValue(
                                 payload.AisleLogicalId.Value,
                                 out var aisleZoneId) ||
                             aisleZoneId != payload.ZoneLogicalId))
                        {
                            throw Invalid(
                                "commands.createRack.aisleLogicalId",
                                "The aisle must exist in the selected zone.");
                        }
                        if (!AddScopedCode(
                                rackCodes,
                                payload.ZoneLogicalId,
                                payload.RackCode))
                        {
                            if (review != null) review.Conflicts[command.TargetLogicalId] = "duplicate-code";
                            else
                                throw Conflict(
                                    SpaceErrorCodes.CommandConflict,
                                    $"Rack code '{payload.RackCode}' is already active in the zone.",
                                    "choose-unique-layout-code");
                        }

                        var rack = SpaceRackRevision.Create(
                            _execution.TenantId,
                            versionId,
                            command.TargetLogicalId,
                            floorLogicalId,
                            payload.ZoneLogicalId,
                            payload.RackCode,
                            payload.AisleLogicalId,
                            payload.Name,
                            payload.RackType);
                        rack.ConfigureGeometry(
                            payload.X,
                            payload.Y,
                            payload.Z,
                            payload.RotationZ,
                            payload.Width,
                            payload.Depth,
                            payload.Height,
                            payload.TemplateVersionId);
                        racks.Add(rack.LogicalId, rack);
                        _context.RackRevisions.Add(rack);

                        foreach (var levelPayload in payload.Levels
                                     .OrderBy(candidate => candidate.LevelNo))
                        {
                            var level = SpaceRackLevelRevision.Create(
                                _execution.TenantId,
                                versionId,
                                WarehouseDeterministicIdentity
                                    .CreateRackLevelLogicalId(
                                        rack.LogicalId,
                                        levelPayload.LevelNo),
                                rack.LogicalId,
                                levelPayload.LevelNo,
                                levelPayload.BottomZ,
                                levelPayload.ClearHeight,
                                levelPayload.BinCount,
                                levelPayload.DepthCount,
                                levelPayload.CellWidth,
                                levelPayload.CellDepth,
                                levelPayload.MaxLoad,
                                levelPayload.BeamHeight);
                            levels.Add(level);
                            _context.RackLevelRevisions.Add(level);

                            for (var columnNo = 1;
                                 columnNo <= levelPayload.BinCount;
                                 columnNo++)
                            {
                                for (var depthNo = 1;
                                     depthNo <= levelPayload.DepthCount;
                                     depthNo++)
                                {
                                    var locationCode = CreateManualLocationCode(
                                        levelPayload.LocationCodePrefix,
                                        levelPayload.LevelNo,
                                        columnNo,
                                        depthNo);
                                    if (locationCode is not null &&
                                        !locationCodes.Add(locationCode))
                                    {
                                        if (review != null) review.Conflicts[WarehouseDeterministicIdentity.CreateLocationLogicalId(rack.LogicalId, levelPayload.LevelNo, columnNo, depthNo)] = "duplicate-code";
                                        else
                                            throw Conflict(
                                                SpaceErrorCodes.CommandConflict,
                                                $"Generated location code '{locationCode}' already exists.",
                                                "choose-unique-layout-code");
                                    }
                                    var location = SpaceLocationRevision.Create(
                                        _execution.TenantId,
                                        versionId,
                                        WarehouseDeterministicIdentity
                                            .CreateLocationLogicalId(
                                                rack.LogicalId,
                                                levelPayload.LevelNo,
                                                columnNo,
                                                depthNo),
                                        floorLogicalId,
                                        rack.LogicalId,
                                        locationCode,
                                        columnNo,
                                        levelPayload.LevelNo,
                                        depthNo,
                                        levelPayload.CellWidth,
                                        levelPayload.ClearHeight,
                                        levelPayload.CellDepth,
                                        levelPayload.MaxLoad,
                                        SpaceLocationCodeOrigin.Generated);
                                    locations.Add(location);
                                    _context.LocationRevisions.Add(location);
                                }
                            }
                        }
                        payloadJson = JsonSerializer.Serialize(
                            payload,
                            JsonOptions);
                        afterJson = RackAuditJson(
                            rack,
                            levels.Where(candidate =>
                                candidate.RackLogicalId == rack.LogicalId),
                            locations.Where(candidate =>
                                candidate.RackLogicalId == rack.LogicalId));
                        break;
                    }
                    case SpaceLayoutCommandContract.UpdateZone:
                    {
                        var payload = command.UpdateZone!;
                        var zone = FindActiveLayoutTarget(
                            zones,
                            persistedZones,
                            command.TargetLogicalId,
                            "Space zone logical identity");
                        beforeJson = JsonSerializer.Serialize(ToSceneDto(zone), JsonOptions);
                        zoneCodes.Remove(zone.ZoneCode);
                        if (!zoneCodes.Add(payload.ZoneCode.Trim()))
                        {
                            if (review != null) review.Conflicts[command.TargetLogicalId] = "duplicate-code";
                            else
                                throw Conflict(
                                    SpaceErrorCodes.CommandConflict,
                                    $"Zone code '{payload.ZoneCode}' is already active on the floor.",
                                    "choose-unique-layout-code");
                        }
                        zone.UpdateDefinition(
                            floorLogicalId,
                            payload.ZoneCode,
                            payload.ZoneType,
                            payload.Name);
                        zone.ConfigureShape(
                            payload.PolygonJson,
                            payload.Color,
                            payload.CapabilityFlags);
                        zones[zone.LogicalId] = zone;
                        payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
                        afterJson = JsonSerializer.Serialize(ToSceneDto(zone), JsonOptions);
                        break;
                    }
                    case SpaceLayoutCommandContract.UpdateAisle:
                    {
                        var payload = command.UpdateAisle!;
                        var aisle = FindActiveLayoutTarget(
                            aisles,
                            persistedAisles,
                            command.TargetLogicalId,
                            "Space aisle logical identity");
                        if (!persistedZoneIds.Contains(payload.ZoneLogicalId))
                        {
                            throw NotFound(
                                SpaceErrorCodes.LogicalIdNotFound,
                                "Space zone logical identity");
                        }
                        if (aisle.ZoneLogicalId != payload.ZoneLogicalId &&
                            ActiveRacks(persistedRacks, racks.Values).Any(candidate =>
                                candidate.AisleLogicalId == aisle.LogicalId))
                        {
                            throw Conflict(
                                SpaceErrorCodes.CommandConflict,
                                "An aisle with active racks cannot be moved to another zone.",
                                "create-new-aisle-and-move-racks");
                        }
                        beforeJson = JsonSerializer.Serialize(ToSceneDto(aisle), JsonOptions);
                        RemoveScopedCode(aisleCodes, aisle.ZoneLogicalId, aisle.AisleCode);
                        if (!AddScopedCode(
                                aisleCodes,
                                payload.ZoneLogicalId,
                                payload.AisleCode))
                        {
                            if (review != null) review.Conflicts[command.TargetLogicalId] = "duplicate-code";
                            else
                                throw Conflict(
                                    SpaceErrorCodes.CommandConflict,
                                    $"Aisle code '{payload.AisleCode}' is already active in the zone.",
                                    "choose-unique-layout-code");
                        }
                        aisle.UpdateDefinition(
                            payload.ZoneLogicalId,
                            payload.AisleCode,
                            payload.Direction,
                            payload.Name);
                        aisle.ConfigureShape(payload.PolygonJson, payload.CenterlineJson);
                        aisles[aisle.LogicalId] = aisle;
                        aisleZones[aisle.LogicalId] = aisle.ZoneLogicalId;
                        payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
                        afterJson = JsonSerializer.Serialize(ToSceneDto(aisle), JsonOptions);
                        break;
                    }
                    case SpaceLayoutCommandContract.UpdateRack:
                    {
                        var payload = command.UpdateRack!;
                        var rack = FindActiveLayoutTarget(
                            racks,
                            persistedRacks,
                            command.TargetLogicalId,
                            "Space rack logical identity");
                        EnsureRackParentIsValid(payload.ZoneLogicalId, payload.AisleLogicalId);
                        beforeJson = RackAuditJson(
                            rack,
                            RackLevelsFor(rack.LogicalId, persistedLevels, levels),
                            LocationsFor(rack.LogicalId, persistedLocations, locations));
                        RemoveScopedCode(rackCodes, rack.ZoneLogicalId, rack.RackCode);
                        if (!AddScopedCode(rackCodes, payload.ZoneLogicalId, payload.RackCode))
                        {
                            if (review != null) review.Conflicts[command.TargetLogicalId] = "duplicate-code";
                            else
                                throw Conflict(
                                    SpaceErrorCodes.CommandConflict,
                                    $"Rack code '{payload.RackCode}' is already active in the zone.",
                                    "choose-unique-layout-code");
                        }
                        rack.UpdateDefinition(
                            floorLogicalId,
                            payload.ZoneLogicalId,
                            payload.RackCode,
                            payload.AisleLogicalId,
                            payload.Name,
                            payload.RackType);
                        rack.ConfigureGeometry(
                            payload.X,
                            payload.Y,
                            payload.Z,
                            payload.RotationZ,
                            payload.Width,
                            payload.Depth,
                            payload.Height,
                            payload.TemplateVersionId);
                        racks[rack.LogicalId] = rack;
                        ReconcileRackLayout(
                            versionId,
                            floorLogicalId,
                            rack,
                            payload.Levels,
                            persistedLevels,
                            persistedLocations,
                            levels,
                            locations);
                        payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
                        afterJson = RackAuditJson(
                            rack,
                            RackLevelsFor(rack.LogicalId, persistedLevels, levels),
                            LocationsFor(rack.LogicalId, persistedLocations, locations));
                        break;
                    }
                    case SpaceLayoutCommandContract.DeleteRack:
                    {
                        var payload = command.DeleteObject!;
                        var rack = FindActiveLayoutTarget(
                            racks,
                            persistedRacks,
                            command.TargetLogicalId,
                            "Space rack logical identity");
                        var rackLevels = RackLevelsFor(
                            rack.LogicalId,
                            persistedLevels,
                            levels).ToArray();
                        var rackLocations = LocationsFor(
                            rack.LogicalId,
                            persistedLocations,
                            locations).ToArray();
                        RequireExplicitCascade(
                            payload,
                            rackLevels.Any(candidate => candidate.LifecycleState == SpaceLifecycleState.Active) ||
                            rackLocations.Any(candidate => candidate.LifecycleState == SpaceLifecycleState.Active),
                            "Rack",
                            "rack levels or locations");
                        beforeJson = RackAuditJson(rack, rackLevels, rackLocations);
                        ChangeRackLifecycle(
                            rack,
                            rackLevels,
                            rackLocations,
                            SpaceLifecycleState.RemoveRequested);
                        racks[rack.LogicalId] = rack;
                        AddAffected(levels, rackLevels);
                        AddAffected(locations, rackLocations);
                        RemoveScopedCode(rackCodes, rack.ZoneLogicalId, rack.RackCode);
                        payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
                        afterJson = RackAuditJson(rack, rackLevels, rackLocations);
                        break;
                    }
                    case SpaceLayoutCommandContract.DeleteAisle:
                    {
                        var payload = command.DeleteObject!;
                        var aisle = FindActiveLayoutTarget(
                            aisles,
                            persistedAisles,
                            command.TargetLogicalId,
                            "Space aisle logical identity");
                        var childRacks = ActiveRacks(persistedRacks, racks.Values)
                            .Where(candidate => candidate.AisleLogicalId == aisle.LogicalId)
                            .ToArray();
                        RequireExplicitCascade(
                            payload,
                            childRacks.Length > 0,
                            "Aisle",
                            "racks");
                        beforeJson = JsonSerializer.Serialize(ToSceneDto(aisle), JsonOptions);
                        foreach (var childRack in childRacks)
                        {
                            CascadeRackRemoval(
                                childRack,
                                persistedLevels,
                                persistedLocations,
                                racks,
                                levels,
                                locations);
                            RemoveScopedCode(
                                rackCodes,
                                childRack.ZoneLogicalId,
                                childRack.RackCode);
                        }
                        aisle.ChangeLifecycle(SpaceLifecycleState.RemoveRequested);
                        aisles[aisle.LogicalId] = aisle;
                        aisleZones.Remove(aisle.LogicalId);
                        RemoveScopedCode(aisleCodes, aisle.ZoneLogicalId, aisle.AisleCode);
                        payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
                        afterJson = JsonSerializer.Serialize(ToSceneDto(aisle), JsonOptions);
                        break;
                    }
                    case SpaceLayoutCommandContract.DeleteZone:
                    {
                        var payload = command.DeleteObject!;
                        var zone = FindActiveLayoutTarget(
                            zones,
                            persistedZones,
                            command.TargetLogicalId,
                            "Space zone logical identity");
                        var childAisles = ActiveAisles(persistedAisles, aisles.Values)
                            .Where(candidate => candidate.ZoneLogicalId == zone.LogicalId)
                            .ToArray();
                        var childRacks = ActiveRacks(persistedRacks, racks.Values)
                            .Where(candidate => candidate.ZoneLogicalId == zone.LogicalId)
                            .ToArray();
                        RequireExplicitCascade(
                            payload,
                            childAisles.Length > 0 || childRacks.Length > 0,
                            "Zone",
                            "aisles or racks");
                        beforeJson = JsonSerializer.Serialize(ToSceneDto(zone), JsonOptions);
                        foreach (var childRack in childRacks)
                        {
                            CascadeRackRemoval(
                                childRack,
                                persistedLevels,
                                persistedLocations,
                                racks,
                                levels,
                                locations);
                            RemoveScopedCode(
                                rackCodes,
                                childRack.ZoneLogicalId,
                                childRack.RackCode);
                        }
                        foreach (var childAisle in childAisles)
                        {
                            childAisle.ChangeLifecycle(SpaceLifecycleState.RemoveRequested);
                            aisles[childAisle.LogicalId] = childAisle;
                            aisleZones.Remove(childAisle.LogicalId);
                            RemoveScopedCode(
                                aisleCodes,
                                childAisle.ZoneLogicalId,
                                childAisle.AisleCode);
                        }
                        zone.ChangeLifecycle(SpaceLifecycleState.RemoveRequested);
                        zones[zone.LogicalId] = zone;
                        persistedZoneIds.Remove(zone.LogicalId);
                        zoneCodes.Remove(zone.ZoneCode);
                        payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
                        afterJson = JsonSerializer.Serialize(ToSceneDto(zone), JsonOptions);
                        break;
                    }
                    default:
                        throw new InvalidOperationException(
                            "The validated layout command type is invalid.");
                }

                commandResults.Add(
                    new SpaceLayoutCommandResultDto(
                        command.CommandId,
                        command.Type,
                        command.TargetLogicalId));
                if (batch == null) continue;
                _context.ElementCommandRecords.Add(
                    SpaceElementCommandRecord.Create(
                        _execution.TenantId,
                        command.CommandId,
                        batch,
                        index,
                        command.Type,
                        command.TargetLogicalId,
                        payloadJson,
                        beforeJson,
                        afterJson));
            }

            var sourceLocationIds = await ReviewChangesAsync(model, version, floor,
                request.CommandBatchId, inputHash, review, cancellationToken);
            floor.AdvanceRevision(request.ExpectedFloorRevision);
            version.TouchContent();
            await ProcessMasterChangesAsync(model, version, floorLogicalId, request.CommandBatchId,
                sourceLocationIds, review, cancellationToken);

            var response = new ApplySpaceLayoutCommandBatchResponse(
                request.CommandBatchId,
                floor.Revision,
                version.ContentRevision,
                commandResults,
                zones.Values.OrderBy(candidate => candidate.ZoneCode)
                    .Select(ToSceneDto).ToArray(),
                aisles.Values.OrderBy(candidate => candidate.AisleCode)
                    .Select(ToSceneDto).ToArray(),
                racks.Values.OrderBy(candidate => candidate.RackCode)
                    .Select(ToSceneDto).ToArray(),
                levels.OrderBy(candidate => candidate.RackLogicalId)
                    .ThenBy(candidate => candidate.LevelNo)
                    .Select(ToSceneDto).ToArray(),
                locations.OrderBy(candidate => candidate.RackLogicalId)
                    .ThenBy(candidate => candidate.LevelNo)
                    .ThenBy(candidate => candidate.ColumnNo)
                    .ThenBy(candidate => candidate.DepthNo)
                    .Select(ToSceneDto).ToArray(),
                IdempotentReplay: false);
            if (review?.Preview == true)
            {
                if (review.CheckingRegistration)
                {
                    await CheckOwnCommandIdsAsync(versionId, floorLogicalId, request.Commands.Select(x => x.CommandId).ToArray(),
                        SpaceErrorCodes.CommandConflict, cancellationToken);
                    await EnsureActiveEditLeaseAsync(versionId, floorLogicalId, request.LeaseId, request.ClientInstanceId, cancellationToken);
                }
                await EndPreviewAsync(transaction, cancellationToken);
                return response;
            }
            batch!.Complete(
                floor.Revision,
                version.ContentRevision,
                JsonSerializer.Serialize(response, JsonOptions));
            await _context.SaveChangesAsync(cancellationToken);
            await EnsureActiveEditLeaseAsync(versionId, floorLogicalId, request.LeaseId, request.ClientInstanceId, cancellationToken);
            await CommitModelEditAsync(transaction, cancellationToken);
            return response;
        }
        catch (Exception error) when (DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
        {
            // PostgreSQL 已明确整笔中止，释放事务后按原命令重试。提交确认未知不进入这里。
            _context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateException error) when (error.GetBaseException() is not Npgsql.PostgresException
            { SqlState: "23514", MessageText: "SOURCE_VERSION_FROZEN" })
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw Conflict(
                SpaceErrorCodes.CommandConflict,
                "The layout command batch conflicted with a concurrent editor write.",
                "reload-floor-scene");
        }
        catch (ArgumentException exception)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw Invalid("commands", exception.Message);
        }
        catch (OverflowException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw Invalid(
                "commands",
                "The layout exceeds the supported level or location count.");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<PreviewSpaceLocationCodesResponse>
        PreviewLocationCodesAsync(
            Guid versionId,
            Guid floorLogicalId,
            PreviewSpaceLocationCodesRequest request,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();
        EnsureInternalEditor();
        ValidateCodingPreviewRequest(request);
        await using var transaction = await BeginModelEditAsync(cancellationToken);
        var model = await FindModelByVersionAsync(versionId, cancellationToken);
        EnsureWritable(model);
        await SpaceFrozenWriteGate.CheckAsync(_context, versionId, cancellationToken);
        var proposal = await BuildLocationCodeProposalAsync(
            model,
            versionId,
            floorLogicalId,
            request.Mode,
            request.ScopeZoneLogicalId,
            request.ExpectedFloorRevision,
            request.ExpectedContentRevision,
            cancellationToken);
        await CommitModelEditAsync(transaction, cancellationToken);
        return proposal;
    }

    // 登记核对和实际写入共用写前快照，含再次读取本批要替换的全部库位。
    private async Task<(SpaceModelVersion Version, SpaceFloorRevision Floor, PreviewSpaceLocationCodesResponse Proposal,
        SpaceLocationCodeProposalItemDto[] Items, Dictionary<Guid, SpaceLocationRevision> Locations)> PrepareCodingAsync(
        SpaceModel model, Guid versionId, Guid floorLogicalId, ApplySpaceLocationCodesRequest request, CancellationToken cancellationToken)
    {
        await SpaceFrozenWriteGate.CheckAsync(_context, versionId, cancellationToken);
        await AcquireFloorEditLockAsync(
            versionId,
            floorLogicalId,
            cancellationToken);
        await EnsureActiveEditLeaseAsync(
            versionId,
            floorLogicalId,
            request.LeaseId,
            request.ClientInstanceId,
            cancellationToken);

        var version = await _context.Versions
                          .SingleOrDefaultAsync(
                              candidate => candidate.Id == versionId,
                              cancellationToken)
                      ?? throw NotFound(
                          SpaceErrorCodes.VersionNotFound,
                          "Space version");
        var floor = await _context.FloorRevisions
                        .SingleOrDefaultAsync(
                            candidate =>
                                candidate.ModelVersionId == versionId &&
                                candidate.LogicalId == floorLogicalId,
                            cancellationToken)
                    ?? throw NotFound(
                        SpaceErrorCodes.LogicalIdNotFound,
                        "Space floor logical identity");
        if (version.Status != SpaceVersionStatus.Draft)
        {
            throw Conflict(
                SpaceErrorCodes.VersionStateInvalid,
                "Only a Draft version accepts generated location codes.",
                "open-or-create-draft");
        }
        if (floor.Revision != request.ExpectedFloorRevision ||
            version.ContentRevision != request.ExpectedContentRevision)
        {
            throw Conflict(
                SpaceErrorCodes.CodingProposalStale,
                "The location coding preview no longer matches the current Draft revision.",
                "preview-location-codes-again");
        }

        var proposal = await BuildLocationCodeProposalAsync(
            model,
            versionId,
            floorLogicalId,
            request.Mode,
            request.ScopeZoneLogicalId,
            request.ExpectedFloorRevision,
            request.ExpectedContentRevision,
            cancellationToken);
        if (!string.Equals(
                proposal.ProposalHash,
                request.ProposalHash,
                StringComparison.Ordinal))
        {
            throw Conflict(
                SpaceErrorCodes.CodingProposalStale,
                "The location coding rules or Draft inputs changed after preview.",
                "preview-location-codes-again");
        }

        if (proposal.Items.Any(x => x.Decision == CodingDecisionConflict))
            throw Conflict(SpaceErrorCodes.CodingConflict, "预览仍有编码冲突，请修正规则后重新预览。", "preview-location-codes-again");
        var changedItems = proposal.Items
            .Where(item => item.Decision == CodingDecisionModify)
            .ToArray();
        if (changedItems.Length == 0)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CodingRuleInvalid,
                422,
                "The coding proposal contains no changes.",
                recoveryAction: "adjust-coding-scope-or-mode");
        }

        var changedIds = changedItems
            .Select(item => item.LocationLogicalId)
            .ToArray();
        var locations = await _context.LocationRevisions
            .Where(location =>
                location.ModelVersionId == versionId &&
                location.FloorLogicalId == floorLogicalId &&
                changedIds.Contains(location.LogicalId))
            .ToDictionaryAsync(
                location => location.LogicalId,
                cancellationToken);
        if (locations.Count != changedItems.Length)
        {
            throw Conflict(
                SpaceErrorCodes.CodingProposalStale,
                "A location from the coding preview is no longer available.",
                "preview-location-codes-again");
        }
        if (floor.Revision == long.MaxValue || version.ContentRevision == long.MaxValue)
            throw Invalid("commands", "楼层或草稿修订已达到上限。");
        return (version, floor, proposal, changedItems, locations);
    }

    public Task<ApplySpaceLocationCodesResponse> ApplyLocationCodesAsync(Guid versionId, Guid floorLogicalId,
        ApplySpaceLocationCodesRequest request, CancellationToken cancellationToken = default) =>
        RetryEditAsync(() => ApplyLocationCodesCoreAsync(versionId, floorLogicalId, request, cancellationToken));

    private async Task<ApplySpaceLocationCodesResponse>
        ApplyLocationCodesCoreAsync(
            Guid versionId,
            Guid floorLogicalId,
            ApplySpaceLocationCodesRequest request,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();
        EnsureInternalEditor();
        ValidateCodingApplyRequest(request);
        var requestHash = CodingRequestHash(versionId, floorLogicalId, request);

        await using var transaction = await BeginModelEditAsync(cancellationToken);
        try
        {
            var model = await FindModelByVersionAsync(versionId, cancellationToken);
            EnsureWritable(model);
            var original = await ReadLocationCodingReplayAsync(request.CommandBatchId, requestHash, cancellationToken);
            if (original != null)
            {
                await CommitModelEditAsync(transaction, cancellationToken);
                return original;
            }
            var (version, floor, proposal, changedItems, locations) =
                await PrepareCodingAsync(model, versionId, floorLogicalId, request, cancellationToken);

            var batch = SpaceElementCommandBatch.Create(
                _execution.TenantId,
                request.CommandBatchId,
                versionId,
                floorLogicalId,
                request.ClientInstanceId,
                request.LeaseId,
                request.ExpectedFloorRevision,
                request.ExpectedContentRevision,
                expectedContentHash: null,
                proposal.ProposalHash,
                requestHash,
                _execution.ActorId,
                RequireUtcNow());
            _context.ElementCommandBatches.Add(batch);

            var beforeByLocation = changedItems.ToDictionary(
                item => item.LocationLogicalId,
                item => JsonSerializer.Serialize(
                    ToSceneDto(locations[item.LocationLogicalId]),
                    JsonOptions));
            if (proposal.Mode == SpaceDesignCodingContract.Rebuild)
            {
                foreach (var item in changedItems)
                    locations[item.LocationLogicalId].ClearGeneratedLocationCode();
                await _context.SaveChangesAsync(cancellationToken);
            }

            for (var index = 0; index < changedItems.Length; index++)
            {
                var item = changedItems[index];
                var location = locations[item.LocationLogicalId];
                location.ApplyGeneratedLocationCode(item.ProposedCode!);
                var afterJson = JsonSerializer.Serialize(
                    ToSceneDto(location),
                    JsonOptions);
                _context.ElementCommandRecords.Add(
                    SpaceElementCommandRecord.Create(
                        _execution.TenantId,
                        CodingCommandId(request.CommandBatchId, item.LocationLogicalId),
                        batch,
                        index,
                        "ApplyGeneratedLocationCode",
                        item.LocationLogicalId,
                        JsonSerializer.Serialize(item, JsonOptions),
                        beforeByLocation[item.LocationLogicalId],
                        afterJson));
            }

            floor.AdvanceRevision(request.ExpectedFloorRevision);
            version.TouchContent();
            await _context.SaveChangesAsync(cancellationToken);

            var response = new ApplySpaceLocationCodesResponse(
                request.CommandBatchId,
                floor.Revision,
                version.ContentRevision,
                proposal.ProposalHash,
                changedItems.Length,
                changedItems,
                IdempotentReplay: false);
            batch.Complete(
                floor.Revision,
                version.ContentRevision,
                JsonSerializer.Serialize(response, JsonOptions));
            await _context.SaveChangesAsync(cancellationToken);
            await EnsureActiveEditLeaseAsync(
                versionId,
                floorLogicalId,
                request.LeaseId,
                request.ClientInstanceId,
                cancellationToken);
            await CommitModelEditAsync(transaction, cancellationToken);
            return response;
        }
        catch (Exception error) when (DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
        {
            // PostgreSQL 已明确整笔中止，释放事务后按原命令重试。提交确认未知不进入这里。
            _context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateException error) when (error.GetBaseException() is not Npgsql.PostgresException
            { SqlState: "23514", MessageText: "SOURCE_VERSION_FROZEN" })
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw Conflict(
                SpaceErrorCodes.CodingConflict,
                "The coding proposal conflicted with another Draft write.",
                "preview-location-codes-again");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task<SpacePage<SpaceAssetDto>> GetAssetsAsync(
        string? scope,
        string? category,
        int limit,
        string? cursor,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        limit = NormalizeLimit(limit);
        var parsedScope = ParseOptionalEnum<SpaceAssetScope>(
            scope,
            nameof(scope));
        var normalizedCategory = string.IsNullOrWhiteSpace(category)
            ? null
            : RequireText(category, 100, nameof(category));
        var filterHash = Hash(
            $"scope={Normalize(scope)}\ncategory={Normalize(normalizedCategory)}" +
            $"\nlimit={limit}");
        var offset = ReadOffset(cursor, "assets", filterHash);

        var query = _context.Assets.AsNoTracking();
        if (parsedScope.HasValue)
            query = query.Where(asset => asset.Scope == parsedScope.Value);
        if (normalizedCategory is not null)
            query = query.Where(asset => asset.Category == normalizedCategory);

        var assets = await query
            .OrderBy(asset => asset.Scope)
            .ThenBy(asset => asset.AssetCode)
            .ThenBy(asset => asset.Id)
            .Skip(offset)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);
        var assetIds = assets.Select(asset => asset.Id).ToArray();
        var versions = assetIds.Length == 0
            ? []
            : await _context.AssetVersions
                .AsNoTracking()
                .Where(version =>
                    assetIds.Contains(version.AssetId) &&
                    version.Status == SpaceAssetVersionStatus.Ready)
                .OrderByDescending(version => version.VersionNo)
                .ThenBy(version => version.Id)
                .ToArrayAsync(cancellationToken);
        var latestByAsset = versions
            .GroupBy(version => version.AssetId)
            .ToDictionary(group => group.Key, group => group.First());

        return Page(
            assets,
            limit,
            offset,
            "assets",
            filterHash,
            asset => ToDto(
                asset,
                latestByAsset.TryGetValue(asset.Id, out var latest)
                    ? latest
                    : throw new InvalidOperationException(
                        "A visible asset is missing its ready immutable version.")));
    }

    public async Task<CreateSpaceAssetResponse> CreateAssetAsync(
        CreateSpaceAssetRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();
        if (!string.Equals(
                request.Scope?.Trim(),
                SpaceAssetScope.Tenant.ToString(),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.AssetScopeDenied,
                403,
                "System asset writes are not available through the tenant API.",
                "Only scope=Tenant can be created through this endpoint.",
                "use-tenant-scope");
        }

        var assetCode = RequireText(request.AssetCode, 100, "assetCode");
        var name = RequireText(request.Name, 200, "name");
        var category = RequireText(request.Category, 100, "category");
        var format = ParseRequiredEnum<SpaceAssetFormat>(
            request.Format,
            "format");
        var now = RequireUtcNow();
        SpaceAsset asset;
        SpaceAssetVersion version;
        try
        {
            asset = SpaceAsset.CreateTenant(
                _execution.TenantId,
                assetCode,
                name,
                category,
                request.Description,
                _execution.ActorId,
                now);
            version = SpaceAssetVersion.CreateReady(
                asset,
                1,
                format,
                request.ParameterSchemaJson,
                request.PreviewRef,
                request.RenderArtifactRef,
                request.ContentHash,
                _execution.ActorId,
                now);
        }
        catch (ArgumentException exception)
        {
            throw Invalid("asset", exception.Message);
        }

        const string operation = "create-asset";
        var normalizedRequest = new CreateSpaceAssetRequest(
            asset.AssetCode,
            asset.Name,
            asset.Category,
            version.Format.ToString(),
            version.ParameterSchemaJson,
            version.ContentHash,
            asset.Description,
            version.PreviewRef,
            version.RenderArtifactRef,
            SpaceAssetScope.Tenant.ToString());
        var requestHash = Hash(
            JsonSerializer.Serialize(normalizedRequest, JsonOptions));
        var keyHash = IdempotencyKeyHash(operation, idempotencyKey);
        var replay = await ReadAssetReplayAsync(
            operation,
            keyHash,
            requestHash,
            cancellationToken);
        if (replay is not null)
            return replay;

        await using var transaction = await BeginModelEditAsync(cancellationToken);
        try
        {
            var concurrentReplay = await ReadAssetReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
            {
                await CommitModelEditAsync(transaction, cancellationToken);
                return concurrentReplay;
            }

            _context.Assets.Add(asset);
            _context.AssetVersions.Add(version);
            await _context.SaveChangesAsync(cancellationToken);

            var response = new CreateSpaceAssetResponse(
                ToDto(asset, version),
                IdempotentReplay: false);
            _context.IdempotencyRecords.Add(
                NewIdempotencyRecord(
                    operation,
                    keyHash,
                    requestHash,
                    JsonSerializer.Serialize(response, JsonOptions),
                    HttpCreated));
            await _context.SaveChangesAsync(cancellationToken);
            await CommitModelEditAsync(transaction, cancellationToken);
            return response;
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            var concurrentReplay = await ReadAssetReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
                return concurrentReplay;
            throw Conflict(
                SpaceErrorCodes.AssetConflict,
                "An asset with this code already exists or changed concurrently.",
                "choose-another-asset-code");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<IReadOnlyList<SpaceWarehouseTemplateDto>>
        GetWarehouseTemplatesAsync(
            string? scope,
            CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        EnsureInternalEditor();
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedScope = scope?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedScope) &&
            !string.Equals(
                normalizedScope,
                "System",
                StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(
                normalizedScope,
                "Tenant",
                StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid(
                "scope",
                "Supported warehouse template scopes are System and Tenant.");
        }

        var result = new List<SpaceWarehouseTemplateDto>();
        var includeSystem = string.IsNullOrWhiteSpace(normalizedScope) ||
            string.Equals(
                normalizedScope,
                "System",
                StringComparison.OrdinalIgnoreCase);
        var includeTenant = string.IsNullOrWhiteSpace(normalizedScope) ||
            string.Equals(
                normalizedScope,
                "Tenant",
                StringComparison.OrdinalIgnoreCase);
        if (includeSystem)
            result.AddRange(SpaceBuiltInWarehouseTemplates.List());
        if (includeTenant)
        {
            var templates = await _context.WarehouseTemplates
                .AsNoTracking()
                .OrderBy(template => template.NormalizedTemplateCode)
                .ThenBy(template => template.Id)
                .ToArrayAsync(cancellationToken);
            var templateIds = templates.Select(template => template.Id).ToArray();
            var versions = templateIds.Length == 0
                ? []
                : await _context.WarehouseTemplateVersions
                    .AsNoTracking()
                    .Where(version => templateIds.Contains(version.TemplateId))
                    .ToArrayAsync(cancellationToken);
            var currentVersionByTemplate = templates.ToDictionary(
                template => template.Id,
                template => template.CurrentVersion);
            var currentByTemplate = versions
                .Where(version =>
                    currentVersionByTemplate.TryGetValue(
                        version.TemplateId,
                        out var currentVersion) &&
                    version.VersionNo == currentVersion)
                .ToDictionary(version => version.TemplateId);
            result.AddRange(templates.Select(template =>
                ToDto(template, currentByTemplate[template.Id])));
        }
        return result;
    }

    public Task<CreateTenantSpaceWarehouseTemplateResponse> CreateTenantWarehouseTemplateAsync(
        CreateTenantSpaceWarehouseTemplateRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
        => CreateTenantWarehouseTemplateCoreAsync(request, idempotencyKey, cancellationToken);

    private async Task<CreateTenantSpaceWarehouseTemplateResponse> CreateTenantWarehouseTemplateCoreAsync(
        CreateTenantSpaceWarehouseTemplateRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken,
        (Guid VersionId, long ContentRevision)? draftSource = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();
        EnsureInternalEditor();
        cancellationToken.ThrowIfCancellationRequested();

        SpaceWarehouseTemplate template;
        SpaceWarehouseTemplateInstantiationPreviewDto preview;
        SpaceWarehouseTemplateVersion version;
        try
        {
            template = SpaceWarehouseTemplate.CreateTenant(
                _execution.TenantId,
                request.TemplateCode,
                request.Name,
                request.Description);
            var versionId = Guid.NewGuid();
            preview = SpaceWarehouseTemplatePlanCodec.Seal(
                template.Id,
                versionId,
                request.SchemaVersion,
                request.Floors,
                request.Zones,
                request.Aisles,
                request.Racks);
            version = SpaceWarehouseTemplateVersion.CreateReady(
                _execution.TenantId,
                versionId,
                template.Id,
                versionNo: 1,
                preview.SchemaVersion,
                SpaceWarehouseTemplatePlanCodec.SerializeContent(preview),
                preview.TemplateContentHash,
                preview.Counts.Floors,
                preview.Counts.Zones,
                preview.Counts.Aisles,
                preview.Counts.Racks,
                preview.Counts.Locations);
        }
        catch (ArgumentException exception)
        {
            throw Invalid("warehouseTemplate", exception.Message);
        }

        const string operation = "create-tenant-warehouse-template";
        var normalizedRequest = new CreateTenantSpaceWarehouseTemplateRequest(
            template.TemplateCode,
            template.Name,
            template.Description,
            preview.SchemaVersion,
            preview.Floors,
            preview.Zones,
            preview.Aisles,
            preview.Racks);
        var requestHash = Hash(
            JsonSerializer.Serialize(normalizedRequest, JsonOptions));
        var keyHash = IdempotencyKeyHash(operation, idempotencyKey);
        var replay = await ReadWarehouseTemplateReplayAsync(
            operation,
            keyHash,
            requestHash,
            cancellationToken);
        if (replay is not null)
            return replay;

        await using var transaction = await BeginModelEditAsync(cancellationToken);
        try
        {
            var concurrentReplay = await ReadWarehouseTemplateReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
            {
                await CommitModelEditAsync(transaction, cancellationToken);
                return concurrentReplay;
            }

            if (draftSource is { } source)
                await EnsureCurrentDraftTemplateSourceAsync(source.VersionId, source.ContentRevision, cancellationToken);

            _context.WarehouseTemplates.Add(template);
            _context.WarehouseTemplateVersions.Add(version);
            await _context.SaveChangesAsync(cancellationToken);
            var response = new CreateTenantSpaceWarehouseTemplateResponse(
                ToDto(template, version),
                IdempotentReplay: false);
            _context.IdempotencyRecords.Add(
                NewIdempotencyRecord(
                    operation,
                    keyHash,
                    requestHash,
                    JsonSerializer.Serialize(response, JsonOptions),
                    HttpCreated));
            await _context.SaveChangesAsync(cancellationToken);
            await CommitModelEditAsync(transaction, cancellationToken);
            return response;
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            var concurrentReplay = await ReadWarehouseTemplateReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
                return concurrentReplay;
            throw Conflict(
                SpaceErrorCodes.WarehouseTemplateConflict,
                "A tenant warehouse template with this code already exists.",
                "choose-another-template-code");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<SpaceDraftWarehouseTemplatePreviewDto>
        PreviewTenantWarehouseTemplateFromDraftAsync(
            Guid versionId,
            PreviewTenantSpaceWarehouseTemplateFromDraftRequest request,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = await BuildDraftWarehouseTemplatePlanAsync(
            versionId,
            request.ExpectedContentRevision,
            cancellationToken);
        return plan.Preview;
    }

    public async Task<CreateTenantSpaceWarehouseTemplateResponse>
        CreateTenantWarehouseTemplateFromDraftAsync(
            Guid versionId,
            CreateTenantSpaceWarehouseTemplateFromDraftRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsSha256(request.ProposalHash ?? string.Empty))
        {
            throw Invalid(
                "proposalHash",
                "A sealed Draft template proposal hash is required.");
        }
        var plan = await BuildDraftWarehouseTemplatePlanAsync(
            versionId,
            request.ExpectedContentRevision,
            cancellationToken);
        if (!string.Equals(
                request.ProposalHash,
                plan.Preview.ProposalHash,
                StringComparison.Ordinal))
        {
            throw Conflict(
                SpaceErrorCodes.WarehouseTemplateProposalStale,
                "The Draft changed after the tenant template preview.",
                "preview-draft-template-again");
        }

        return await CreateTenantWarehouseTemplateCoreAsync(
            new CreateTenantSpaceWarehouseTemplateRequest(
                request.TemplateCode,
                request.Name,
                request.Description,
                SpaceWarehouseTemplateContract.SchemaVersion,
                plan.Floors,
                plan.Zones,
                plan.Aisles,
                plan.Racks),
            idempotencyKey,
            cancellationToken,
            draftSource: (versionId, request.ExpectedContentRevision));
    }

    private async Task EnsureCurrentDraftTemplateSourceAsync(
        Guid versionId, long expectedContentRevision, CancellationToken cancellationToken)
    {
        var model = await FindModelByVersionAsync(versionId, cancellationToken);
        EnsureWritable(model);
        var version = await _context.Versions.AsNoTracking().SingleAsync(
            candidate => candidate.Id == versionId,
            cancellationToken);
        if (version.Purpose != SpaceModelVersionPurpose.Production ||
            version.Status != SpaceVersionStatus.Draft)
        {
            throw Conflict(
                SpaceErrorCodes.VersionStateInvalid,
                "Only a production Draft can be made into a tenant template.",
                "open-or-create-draft");
        }
        if (version.ContentRevision != expectedContentRevision)
        {
            throw Conflict(
                SpaceErrorCodes.ConcurrencyConflict,
                "The Draft changed before its template preview could be sealed.",
                "reload-design-project");
        }
    }

    private async Task<DraftWarehouseTemplatePlan>
        BuildDraftWarehouseTemplatePlanAsync(
            Guid versionId,
            long expectedContentRevision,
            CancellationToken cancellationToken)
    {
        EnsureExecutionContext();
        EnsureInternalEditor();
        if (versionId == Guid.Empty || expectedContentRevision < 0)
        {
            throw Invalid(
                "draftTemplate",
                "A Draft version and non-negative content revision are required.");
        }
        await EnsureCurrentDraftTemplateSourceAsync(versionId, expectedContentRevision, cancellationToken);

        var floors = await _context.FloorRevisions.AsNoTracking()
            .Where(candidate => candidate.ModelVersionId == versionId &&
                                candidate.LifecycleState == SpaceLifecycleState.Active)
            .OrderBy(candidate => candidate.Level)
            .ThenBy(candidate => candidate.FloorCode)
            .ThenBy(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);
        var zones = await _context.ZoneRevisions.AsNoTracking()
            .Where(candidate => candidate.ModelVersionId == versionId &&
                                candidate.LifecycleState == SpaceLifecycleState.Active)
            .OrderBy(candidate => candidate.ZoneCode)
            .ThenBy(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);
        var aisles = await _context.AisleRevisions.AsNoTracking()
            .Where(candidate => candidate.ModelVersionId == versionId &&
                                candidate.LifecycleState == SpaceLifecycleState.Active)
            .OrderBy(candidate => candidate.AisleCode)
            .ThenBy(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);
        var racks = await _context.RackRevisions.AsNoTracking()
            .Where(candidate => candidate.ModelVersionId == versionId &&
                                candidate.LifecycleState == SpaceLifecycleState.Active)
            .OrderBy(candidate => candidate.RackCode)
            .ThenBy(candidate => candidate.LogicalId)
            .ToArrayAsync(cancellationToken);
        var rackIds = racks.Select(candidate => candidate.LogicalId).ToArray();
        var levels = rackIds.Length == 0
            ? []
            : await _context.RackLevelRevisions.AsNoTracking()
                .Where(candidate => candidate.ModelVersionId == versionId &&
                                    rackIds.Contains(candidate.RackLogicalId) &&
                                    candidate.LifecycleState == SpaceLifecycleState.Active)
                .OrderBy(candidate => candidate.RackLogicalId)
                .ThenBy(candidate => candidate.LevelNo)
                .ToArrayAsync(cancellationToken);

        try
        {
            var floorPlans = floors.Select(floor =>
            {
                var bounds = ReadRectangularBounds(
                    floor.BoundaryJson,
                    $"Floor {floor.FloorCode} boundary");
                if (bounds.MinX != 0 || bounds.MinY != 0)
                {
                    throw new InvalidDataException(
                        $"Floor {floor.FloorCode} boundary must start at the local origin.");
                }
                return new SpaceWarehouseTemplateFloorPlanDto(
                    TemplateObjectKey("floor", floor.LogicalId),
                    floor.FloorCode,
                    floor.Name,
                    floor.Level,
                    floor.Elevation,
                    checked(bounds.MaxX - bounds.MinX),
                    checked(bounds.MaxY - bounds.MinY),
                    floor.Height);
            }).ToArray();
            var zonePlans = zones.Select(zone =>
            {
                var bounds = ReadRectangularBounds(
                    zone.PolygonJson,
                    $"Zone {zone.ZoneCode} polygon");
                return new SpaceWarehouseTemplateZonePlanDto(
                    TemplateObjectKey("zone", zone.LogicalId),
                    TemplateObjectKey("floor", zone.FloorLogicalId),
                    zone.ZoneCode,
                    TemplateZoneType(zone.ZoneType),
                    bounds.MinX,
                    bounds.MinY,
                    bounds.MaxX,
                    bounds.MaxY);
            }).ToArray();
            var aislePlans = aisles.Select(aisle =>
            {
                var centerline = ReadCenterline(
                    aisle.CenterlineJson,
                    $"Aisle {aisle.AisleCode} centerline");
                var floorLogicalId = zones
                    .Single(zone => zone.LogicalId == aisle.ZoneLogicalId)
                    .FloorLogicalId;
                return new SpaceWarehouseTemplateAislePlanDto(
                    TemplateObjectKey("aisle", aisle.LogicalId),
                    TemplateObjectKey("floor", floorLogicalId),
                    TemplateObjectKey("zone", aisle.ZoneLogicalId),
                    aisle.AisleCode,
                    centerline.StartX,
                    centerline.StartY,
                    centerline.EndX,
                    centerline.EndY);
            }).ToArray();
            var levelsByRack = levels
                .GroupBy(level => level.RackLogicalId)
                .ToDictionary(group => group.Key, group => group.ToArray());
            var rackPlans = racks.Select(rack =>
                BuildDraftTemplateRackPlan(rack, levelsByRack)).ToArray();

            var temporaryTemplateId = OperationId(Hash(
                $"draft-template\n{versionId:D}\n{expectedContentRevision}"));
            var temporaryVersionId = OperationId(Hash(
                $"draft-template-version\n{versionId:D}\n{expectedContentRevision}"));
            var sealedPlan = SpaceWarehouseTemplatePlanCodec.Seal(
                temporaryTemplateId,
                temporaryVersionId,
                SpaceWarehouseTemplateContract.SchemaVersion,
                floorPlans,
                zonePlans,
                aislePlans,
                rackPlans);
            var proposalHash = Hash(
                $"space-draft-template-preview-v1\n{versionId:D}\n" +
                $"{expectedContentRevision}\n{sealedPlan.TemplateContentHash}");
            return new DraftWarehouseTemplatePlan(
                new SpaceDraftWarehouseTemplatePreviewDto(
                    SpaceWarehouseTemplateContract.SchemaVersion,
                    versionId,
                    expectedContentRevision,
                    sealedPlan.TemplateContentHash,
                    proposalHash,
                    sealedPlan.Counts,
                    sealedPlan.Floors,
                    WritesTemplate: false),
                sealedPlan.Floors,
                sealedPlan.Zones,
                sealedPlan.Aisles,
                sealedPlan.Racks);
        }
        catch (Exception exception)
            when (exception is ArgumentException or
                  InvalidDataException or
                  InvalidOperationException or
                  OverflowException)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.WarehouseTemplateConflict,
                422,
                "The current Draft cannot be represented as a warehouse template.",
                exception.Message,
                "correct-draft-template-layout");
        }
    }

    public async Task<SpaceWarehouseTemplateInstantiationPreviewDto>
        PreviewWarehouseTemplateAsync(
            Guid templateId,
            PreviewSpaceWarehouseTemplateRequest request,
            CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        EnsureInternalEditor();
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (templateId == Guid.Empty || request.TemplateVersionId == Guid.Empty)
        {
            throw Invalid(
                "templateVersionId",
                "Template and template version identities are required.");
        }

        var resolved = await ResolveWarehouseTemplateAsync(
            templateId,
            request.TemplateVersionId,
            cancellationToken);
        return resolved.Preview;
    }

    public async Task<ApplySpaceWarehouseTemplateFloorResponse>
        ApplyWarehouseTemplateFloorAsync(
            Guid versionId,
            Guid floorLogicalId,
            Guid templateId,
            ApplySpaceWarehouseTemplateFloorRequest request,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();
        EnsureInternalEditor();
        var model = await FindModelByVersionAsync(versionId, cancellationToken);
        EnsureWritable(model);
        if (!await SpaceFrozenWriteGate.IsFrozenAsync(_context, versionId, cancellationToken))
            await EnsureActiveEditLeaseAsync(versionId, floorLogicalId, request.LeaseId, request.ClientInstanceId, cancellationToken);

        if (request.SchemaVersion != SpaceWarehouseTemplateContract.SchemaVersion)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CommandSchemaUnsupported,
                422,
                "The warehouse template Apply schema is not supported.",
                $"schemaVersion must be " +
                $"{SpaceWarehouseTemplateContract.SchemaVersion}.",
                "upgrade-client");
        }
        if (request.SiteId == Guid.Empty || request.SiteId != model.SiteId)
        {
            throw Conflict(
                SpaceErrorCodes.VersionConflict,
                "The target Site does not match the Draft version.",
                "reload-design-project");
        }
        if (templateId == Guid.Empty ||
            request.TemplateVersionId == Guid.Empty ||
            request.CommandBatchId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.TemplateFloorKey) ||
            !IsSha256(request.ProposalHash))
        {
            throw Invalid(
                "templateApply",
                "Template, floor, command batch and proposal identities are required.");
        }

        var resolved = await ResolveWarehouseTemplateAsync(
            templateId,
            request.TemplateVersionId,
            cancellationToken);
        var preview = resolved.Preview;
        if (!string.Equals(
                preview.ProposalHash,
                request.ProposalHash,
                StringComparison.Ordinal))
        {
            throw Conflict(
                SpaceErrorCodes.WarehouseTemplateProposalStale,
                "The warehouse template proposal changed after preview.",
                "preview-warehouse-template-again");
        }
        if (!SpaceBuiltInWarehouseTemplates.TryBuildFloorCommandBatch(
                preview,
                request.TemplateFloorKey,
                versionId,
                floorLogicalId,
                request.CommandBatchId,
                request.ClientInstanceId,
                request.LeaseId,
                request.ExpectedFloorRevision,
                request.ExpectedContentRevision,
                out var templateFloor,
                out var counts,
                out var commandBatch) ||
            templateFloor is null ||
            counts is null ||
            commandBatch is null)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.WarehouseTemplateFloorNotFound,
                404,
                "Warehouse template floor not found.",
                recoveryAction: "preview-warehouse-template-again");
        }

        var applied = await RetryEditAsync(() => ApplyLayoutCommandsCoreAsync(
            versionId,
            floorLogicalId,
            commandBatch,
            SpaceBuiltInWarehouseTemplates.MaximumFloorCommandCount,
            $"template\n{templateId:D}\n{request.TemplateVersionId:D}\n" +
            $"{request.ProposalHash}\n{templateFloor.Key}",
            floor => floor.ConfigureBoundary(
                TemplateFloorBoundary(templateFloor),
                "LOCAL_MM_Z_UP"),
            cancellationToken));
        return new ApplySpaceWarehouseTemplateFloorResponse(
            SpaceWarehouseTemplateContract.SchemaVersion,
            templateId,
            request.TemplateVersionId,
            preview.TemplateContentHash,
            preview.ProposalHash,
            templateFloor.Key,
            versionId,
            floorLogicalId,
            applied.FloorRevision,
            applied.VersionContentRevision,
            counts,
            applied.CommandBatchId,
            applied.IdempotentReplay);
    }

    private async Task<ResolvedWarehouseTemplate>
        ResolveWarehouseTemplateAsync(
            Guid templateId,
            Guid templateVersionId,
            CancellationToken cancellationToken)
    {
        var systemTemplate = SpaceBuiltInWarehouseTemplates.List()
            .SingleOrDefault(candidate => candidate.Id == templateId);
        if (systemTemplate is not null)
        {
            if (systemTemplate.LatestVersion.Id != templateVersionId)
            {
                throw Conflict(
                    SpaceErrorCodes.WarehouseTemplateVersionConflict,
                    "The requested warehouse template version is not current.",
                    "reload-template-catalog");
            }
            if (!SpaceBuiltInWarehouseTemplates.TryPreview(
                    templateId,
                    templateVersionId,
                    out var systemPreview) ||
                systemPreview is null)
            {
                throw new SpaceProblemException(
                    SpaceErrorCodes.WarehouseTemplateNotFound,
                    404,
                    "Warehouse template preview not found.",
                    recoveryAction: "reload-template-catalog");
            }
            return new ResolvedWarehouseTemplate(
                systemTemplate,
                systemPreview);
        }

        var tenantTemplate = await _context.WarehouseTemplates
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.Id == templateId,
                cancellationToken);
        if (tenantTemplate is null)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.WarehouseTemplateNotFound,
                404,
                "Warehouse template not found.",
                recoveryAction: "reload-template-catalog");
        }
        var tenantVersion = await _context.WarehouseTemplateVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate =>
                    candidate.Id == templateVersionId &&
                    candidate.TemplateId == templateId,
                cancellationToken);
        if (tenantVersion is null ||
            tenantVersion.VersionNo != tenantTemplate.CurrentVersion)
        {
            throw Conflict(
                SpaceErrorCodes.WarehouseTemplateVersionConflict,
                "The requested warehouse template version is not current.",
                "reload-template-catalog");
        }

        SpaceWarehouseTemplateInstantiationPreviewDto tenantPreview;
        try
        {
            tenantPreview = SpaceWarehouseTemplatePlanCodec.ReadAndSeal(
                templateId,
                templateVersionId,
                tenantVersion.ContentJson,
                tenantVersion.ContentHash);
        }
        catch (InvalidDataException exception)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.WarehouseTemplateVersionConflict,
                409,
                "The tenant warehouse template version is invalid.",
                exception.Message,
                "contact-support");
        }
        return new ResolvedWarehouseTemplate(
            ToDto(tenantTemplate, tenantVersion),
            tenantPreview);
    }

    public async Task<CreateSpaceVersionResponse> CreateVersionAsync(
        Guid siteId,
        CreateSpaceVersionRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();
        var model = await FindModelBySiteAsync(siteId, cancellationToken);
        EnsureWritable(model);

        var name = RequireText(request.Name, 200, "name");
        var createMode = request.CreateMode?.Trim();
        var isBlank = string.Equals(
            createMode,
            BlankVersionMode,
            StringComparison.Ordinal);
        var isPublishedClone = string.Equals(
            createMode,
            PublishedVersionMode,
            StringComparison.Ordinal);
        var isSystemTemplate = string.Equals(
            createMode,
            SystemTemplateVersionMode,
            StringComparison.Ordinal);
        var isTenantTemplate = string.Equals(
            createMode,
            TenantTemplateVersionMode,
            StringComparison.Ordinal);
        var isTemplate = isSystemTemplate || isTenantTemplate;
        if (!isBlank && !isPublishedClone && !isTemplate)
        {
            throw Invalid(
                "createMode",
                "Supported values are Blank, PublishedVersion, " +
                "SystemTemplate and TenantTemplate.");
        }
        if (!isPublishedClone && request.BasedOnVersionId.HasValue)
        {
            throw Invalid(
                "basedOnVersionId",
                "Only PublishedVersion drafts can specify a base version.");
        }
        if (isPublishedClone && !model.CurrentPublishedVersionId.HasValue)
        {
            throw Conflict(
                SpaceErrorCodes.VersionStateInvalid,
                "A current Published version is required.",
                "publish-or-bootstrap-version");
        }
        if (isPublishedClone &&
            request.BasedOnVersionId.HasValue &&
            request.BasedOnVersionId != model.CurrentPublishedVersionId)
        {
            throw Conflict(
                SpaceErrorCodes.VersionConflict,
                "basedOnVersionId is not the current Published version.",
                "reload-current-published-version");
        }

        ResolvedWarehouseTemplate? resolvedTemplate = null;
        if (isTemplate)
        {
            if (!request.TemplateId.HasValue ||
                request.TemplateId == Guid.Empty ||
                !request.TemplateVersionId.HasValue ||
                request.TemplateVersionId == Guid.Empty ||
                !IsSha256(request.TemplateProposalHash ?? string.Empty))
            {
                throw Invalid(
                    "template",
                    "Template modes require template, version and sealed proposal identities.");
            }
            resolvedTemplate = await ResolveWarehouseTemplateAsync(
                request.TemplateId.Value,
                request.TemplateVersionId.Value,
                cancellationToken);
            var expectedScope = isSystemTemplate ? "System" : "Tenant";
            if (!string.Equals(
                    resolvedTemplate.Template.Scope,
                    expectedScope,
                    StringComparison.Ordinal))
            {
                throw Invalid(
                    "createMode",
                    $"{createMode} cannot use a {resolvedTemplate.Template.Scope} template.");
            }
            if (!string.Equals(
                    request.TemplateProposalHash,
                    resolvedTemplate.Preview.ProposalHash,
                    StringComparison.Ordinal))
            {
                throw Conflict(
                    SpaceErrorCodes.WarehouseTemplateProposalStale,
                    "The warehouse template proposal changed after preview.",
                    "preview-warehouse-template-again");
            }
        }
        else if (request.TemplateId.HasValue ||
                 request.TemplateVersionId.HasValue ||
                 !string.IsNullOrWhiteSpace(request.TemplateProposalHash))
        {
            throw Invalid(
                "template",
                "Blank and PublishedVersion modes cannot contain template provenance.");
        }

        var operation = $"create-version:{siteId:D}";
        var normalizedRequest = new CreateSpaceVersionRequest(
            name,
            isPublishedClone ? model.CurrentPublishedVersionId : null,
            isBlank
                ? BlankVersionMode
                : isPublishedClone
                    ? PublishedVersionMode
                    : createMode!,
            resolvedTemplate?.Template.Id,
            resolvedTemplate?.Template.LatestVersion.Id,
            resolvedTemplate?.Preview.ProposalHash);
        var requestHash = Hash(
            JsonSerializer.Serialize(normalizedRequest, JsonOptions));
        var keyHash = IdempotencyKeyHash(operation, idempotencyKey);

        var replay = await ReadVersionReplayAsync(
            operation,
            keyHash,
            requestHash,
            cancellationToken);
        if (replay is not null)
            return replay;

        Guid startedVersionId;
        Guid startedJobId;
        bool startedReused;
        try
        {
            if (isBlank)
            {
                var started = await _clone.StartBlankAsync(
                    new SpaceBlankVersionRequest(
                        model.Id,
                        name,
                        OperationId(keyHash),
                        requestHash),
                    cancellationToken);
                startedVersionId = started.ModelVersionId;
                startedJobId = started.JobId;
                startedReused = started.Reused;
            }
            else if (isPublishedClone)
            {
                var started = await _clone.StartAsync(
                    new SpaceVersionCloneRequest(
                        model.Id,
                        name,
                        OperationId(keyHash))
                    {
                        ExpectedSourceVersionId = normalizedRequest.BasedOnVersionId,
                    },
                    cancellationToken);
                startedVersionId = started.ModelVersionId;
                startedJobId = started.JobId;
                startedReused = started.Reused;
            }
            else
            {
                var preview = resolvedTemplate!.Preview;
                var started = await _clone.StartBlankAsync(
                    new SpaceBlankVersionRequest(
                        model.Id,
                        name,
                        OperationId(keyHash),
                        requestHash,
                        isSystemTemplate
                            ? SpaceVersionCreationSource.SystemTemplate
                            : SpaceVersionCreationSource.TenantTemplate,
                        preview.TemplateId,
                        preview.TemplateVersionId,
                        preview.TemplateContentHash),
                    cancellationToken);
                startedVersionId = started.ModelVersionId;
                startedJobId = started.JobId;
                startedReused = started.Reused;
                await EnsureWarehouseTemplateDraftInitializedAsync(
                    model.SiteId,
                    startedVersionId,
                    preview,
                    keyHash,
                    cancellationToken);
            }
        }
        catch (SpaceVersionConflictException exception)
            when (exception.Message.Contains(
                "operation ID",
                StringComparison.OrdinalIgnoreCase))
        {
            throw Conflict(
                SpaceErrorCodes.IdempotencyConflict,
                "The Idempotency-Key was already used with different input.",
                "use-new-idempotency-key");
        }

        _context.ChangeTracker.Clear();
        var version = await _context.Versions
            .AsNoTracking()
            .SingleAsync(
                candidate => candidate.Id == startedVersionId,
                cancellationToken);
        var response = new CreateSpaceVersionResponse(
            version.Id,
            siteId,
            FormatVersionNo(version.VersionNo),
            version.Status.ToString(),
            RowVersion(version.RowVersion),
            startedJobId,
            $"/api/space/design/v1/jobs/{startedJobId:D}",
            startedReused);

        return await StoreVersionResultAsync(
            operation,
            keyHash,
            requestHash,
            response,
            cancellationToken);
    }

    private async Task EnsureWarehouseTemplateDraftInitializedAsync(
        Guid siteId,
        Guid versionId,
        SpaceWarehouseTemplateInstantiationPreviewDto preview,
        string versionKeyHash,
        CancellationToken cancellationToken)
    {
        foreach (var templateFloor in preview.Floors
                     .OrderBy(candidate => candidate.Level)
                     .ThenBy(candidate => candidate.FloorCode)
                     .ThenBy(candidate => candidate.Key))
        {
            _context.ChangeTracker.Clear();
            var floorKey = $"template-floor:{versionKeyHash}:{templateFloor.Key}";
            if (Encoding.UTF8.GetByteCount(floorKey) > 128)
                floorKey = $"template-floor-hash:{Hash(floorKey)}";
            var existingFloor = await _context.FloorRevisions
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    candidate => candidate.ModelVersionId == versionId &&
                                 candidate.FloorCode == templateFloor.FloorCode,
                    cancellationToken);
            Guid floorLogicalId;
            if (existingFloor is null)
            {
                var contentRevision = await _context.Versions
                    .AsNoTracking()
                    .Where(candidate => candidate.Id == versionId)
                    .Select(candidate => candidate.ContentRevision)
                    .SingleAsync(cancellationToken);
                var floorResult = await CreateFloorAsync(
                    versionId,
                    new CreateSpaceFloorRequest(
                        templateFloor.FloorCode,
                        templateFloor.Name,
                        templateFloor.Level,
                        templateFloor.Elevation,
                        templateFloor.Height,
                        contentRevision),
                    floorKey,
                    cancellationToken);
                floorLogicalId = floorResult.Floor.Revision.LogicalId;
            }
            else
            {
                var floorOperation = $"create-floor:{versionId:D}";
                var receipt = await FindIdempotencyAsync(floorOperation, IdempotencyKeyHash(floorOperation, floorKey),
                    cancellationToken);
                if (existingFloor.Level != templateFloor.Level ||
                    existingFloor.Name != templateFloor.Name ||
                    existingFloor.Elevation != templateFloor.Elevation ||
                    existingFloor.Height != templateFloor.Height ||
                    receipt is null ||
                    Deserialize<CreateSpaceFloorResponse>(receipt.ResponseJson).Floor.Revision.LogicalId != existingFloor.LogicalId)
                {
                    throw Conflict(
                        SpaceErrorCodes.WarehouseTemplateProposalStale,
                        "A partially initialized template floor was changed before retry.",
                        "abandon-draft-and-create-again");
                }
                floorLogicalId = existingFloor.LogicalId;
            }

            var commandBatchId = OperationId(Hash(
                $"template-command\n{versionKeyHash}\n{templateFloor.Key}"));
            _context.ChangeTracker.Clear();
            var completedBatch = await _context.ElementCommandBatches
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    candidate => candidate.Id == commandBatchId,
                    cancellationToken);
            if (completedBatch is not null)
            {
                var floorRevision = await _context.FloorRevisions.AsNoTracking()
                    .Where(candidate => candidate.ModelVersionId == versionId && candidate.LogicalId == floorLogicalId)
                    .Select(candidate => candidate.Revision)
                    .SingleAsync(cancellationToken);
                if (completedBatch.ModelVersionId != versionId ||
                    completedBatch.FloorLogicalId != floorLogicalId ||
                    completedBatch.AppliedBy != _execution.ActorId ||
                    completedBatch.ResponseJson is null ||
                    completedBatch.ResultFloorRevision != 1 ||
                    floorRevision != 1)
                {
                    throw Conflict(
                        SpaceErrorCodes.IdempotencyConflict,
                        "The template initialization command identity is inconsistent.",
                        "contact-support");
                }
                continue;
            }
            if (existingFloor is not null && existingFloor.Revision != 0)
                throw Conflict(SpaceErrorCodes.WarehouseTemplateProposalStale,
                    "A partially initialized template floor was changed before retry.",
                    "abandon-draft-and-create-again");

            var clientInstanceId = OperationId(Hash(
                $"template-client\n{versionKeyHash}\n{templateFloor.Key}"));
            var lease = await AcquireTemplateInitializationLeaseAsync(
                versionId,
                floorLogicalId,
                clientInstanceId,
                cancellationToken);

            try
            {
                _context.ChangeTracker.Clear();
                var revisions = await (
                        from version in _context.Versions.AsNoTracking()
                        join floor in _context.FloorRevisions.AsNoTracking()
                            on version.Id equals floor.ModelVersionId
                        where version.Id == versionId &&
                              floor.LogicalId == floorLogicalId
                        select new
                        {
                            Version = version.ContentRevision,
                        })
                    .SingleAsync(cancellationToken);
                await ApplyWarehouseTemplateFloorAsync(
                    versionId,
                    floorLogicalId,
                    preview.TemplateId,
                    new ApplySpaceWarehouseTemplateFloorRequest(
                        SpaceWarehouseTemplateContract.SchemaVersion,
                        siteId,
                        preview.TemplateVersionId,
                        preview.ProposalHash,
                        templateFloor.Key,
                        commandBatchId,
                        clientInstanceId,
                        lease.LeaseId,
                        ExpectedFloorRevision: 0,
                        ExpectedContentRevision: revisions.Version),
                    cancellationToken);
            }
            finally
            {
                await ReleaseTemplateInitializationLeaseAsync(
                    versionId,
                    floorLogicalId,
                    lease.LeaseId,
                    clientInstanceId,
                    cancellationToken);
            }
        }
    }

    private async Task<SpaceEditLease> AcquireTemplateInitializationLeaseAsync(
        Guid versionId,
        Guid floorLogicalId,
        Guid clientInstanceId,
        CancellationToken cancellationToken)
    {
        _context.ChangeTracker.Clear();
        await using var transaction = _context.Database.IsNpgsql() ? await BeginModelEditAsync(cancellationToken) : null;
        if (transaction is not null)
            await AcquireFloorEditLockAsync(versionId, floorLogicalId, cancellationToken);
        var now = transaction is not null ? await ReadAuthoritativeUtcNowAsync(cancellationToken) : RequireUtcNow();
        var lease = await _context.EditLeases.SingleOrDefaultAsync(
            candidate => candidate.ModelVersionId == versionId &&
                         candidate.FloorLogicalId == floorLogicalId,
            cancellationToken);
        if (lease is null)
        {
            lease = SpaceEditLease.Create(
                _execution.TenantId,
                versionId,
                floorLogicalId,
                _execution.ActorId,
                string.IsNullOrWhiteSpace(_execution.ActorDisplayName)
                    ? _execution.ActorId.ToString("D")
                    : _execution.ActorDisplayName!.Trim(),
                clientInstanceId,
                now,
                TemplateInitializationLeaseDuration);
            _context.EditLeases.Add(lease);
        }
        else if (lease.IsExpired(now))
        {
            lease.Reassign(
                _execution.ActorId,
                string.IsNullOrWhiteSpace(_execution.ActorDisplayName)
                    ? _execution.ActorId.ToString("D")
                    : _execution.ActorDisplayName!.Trim(),
                clientInstanceId,
                now,
                TemplateInitializationLeaseDuration);
        }
        else if (lease.IsOwnedBy(_execution.ActorId, clientInstanceId))
        {
            lease.Renew(
                lease.LeaseId,
                _execution.ActorId,
                clientInstanceId,
                now,
                TemplateInitializationLeaseDuration);
        }
        else
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.EditLeaseHeld,
                409,
                "The template floor is being edited in another session.",
                recoveryAction: "retry-template-initialization",
                retryable: true);
        }

        await _context.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
            await CommitModelEditAsync(transaction, cancellationToken);
        return lease;
    }

    private async Task ReleaseTemplateInitializationLeaseAsync(
        Guid versionId,
        Guid floorLogicalId,
        Guid leaseId,
        Guid clientInstanceId,
        CancellationToken cancellationToken)
    {
        try
        {
            _context.ChangeTracker.Clear();
            await using var transaction = _context.Database.IsNpgsql() ? await BeginModelEditAsync(cancellationToken) : null;
            if (transaction is not null)
                await AcquireFloorEditLockAsync(versionId, floorLogicalId, cancellationToken);
            var lease = await _context.EditLeases.SingleOrDefaultAsync(
                candidate => candidate.ModelVersionId == versionId &&
                             candidate.FloorLogicalId == floorLogicalId,
                cancellationToken);
            if (lease is null ||
                lease.LeaseId != leaseId ||
                !lease.IsOwnedBy(_execution.ActorId, clientInstanceId))
            {
                return;
            }
            lease.Release(
                leaseId,
                _execution.ActorId,
                clientInstanceId,
                transaction is not null ? await ReadAuthoritativeUtcNowAsync(cancellationToken) : RequireUtcNow());
            await _context.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await CommitModelEditAsync(transaction, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The five-minute lease expires safely if the request is cancelled.
        }
        catch (SpaceProblemException exception) when (exception.StatusCode is 401 or 403)
        {
            // A revoked session cannot release the lease. The original owner can resume with a fresh session.
        }
        catch (DbUpdateException)
        {
            // A concurrent lease transition is authoritative; do not mask the
            // completed template Apply with cleanup-only failure.
        }
    }

    public async Task<SpacePage<SpaceSourceDto>> GetSourcesAsync(
        Guid versionId,
        string? sourceType,
        string? state,
        int limit,
        string? cursor,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        limit = NormalizeLimit(limit);
        var parsedType = ParseOptionalEnum<SpaceSourceType>(
            sourceType,
            nameof(sourceType));
        var parsedState = ParseOptionalEnum<SpaceSourceState>(
            state,
            nameof(state));
        var model = await FindModelByVersionAsync(
            versionId,
            cancellationToken);
        EnsureReadable(model);

        var filterHash = Hash(
            $"version={versionId:D}\ntype={Normalize(sourceType)}" +
            $"\nstate={Normalize(state)}\nlimit={limit}");
        var offset = ReadOffset(cursor, "sources", filterHash);

        var query = _context.Sources
            .AsNoTracking()
            .Where(source => source.ModelVersionId == versionId);
        if (parsedType.HasValue)
            query = query.Where(source => source.SourceType == parsedType.Value);
        if (parsedState.HasValue)
            query = query.Where(source => source.State == parsedState.Value);

        var rows = await query
            .OrderByDescending(source => source.CreatedAtUtc)
            .ThenBy(source => source.Id)
            .Skip(offset)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);
        return Page(
            rows,
            limit,
            offset,
            "sources",
            filterHash,
            ToDto);
    }

    public async Task<CreateSpaceSourceResponse> CreateSourceAsync(
        Guid versionId,
        CreateSpaceSourceRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();
        var model = await FindModelByVersionAsync(
            versionId,
            cancellationToken);
        EnsureWritable(model);
        await SpaceFrozenWriteGate.DiscloseAsync(_context, versionId, _writeAuthority, cancellationToken);

        if (request.FileId == Guid.Empty)
            throw Invalid("fileId", "A scanned file is required.");
        var sourceType = ParseRequiredEnum<SpaceSourceType>(
            request.SourceType,
            "sourceType");
        if (sourceType is SpaceSourceType.Editor or SpaceSourceType.Template)
        {
            throw Invalid(
                "sourceType",
                "The scanned-source endpoint accepts only file-backed source types.");
        }
        var displayName = RequireText(
            request.DisplayName,
            260,
            "displayName");

        var operation = $"create-source:{versionId:D}";
        var normalizedRequest = new CreateSpaceSourceRequest(
            request.FileId,
            sourceType.ToString(),
            displayName);
        var requestHash = Hash(
            JsonSerializer.Serialize(normalizedRequest, JsonOptions));
        var keyHash = IdempotencyKeyHash(operation, idempotencyKey);
        var replay = await ReadSourceReplayAsync(
            operation,
            keyHash,
            requestHash,
            cancellationToken);
        if (replay is not null)
            return replay;

        await using var transaction = await BeginModelEditAsync(cancellationToken, additionalPermission: "space:source:upload");
        try
        {
            var concurrentReplay = await ReadSourceReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
            {
                await CommitModelEditAsync(transaction, cancellationToken);
                return concurrentReplay;
            }

            await SpaceFrozenWriteGate.CheckAsync(_context, versionId, cancellationToken);
            var version = await _context.Versions
                              .SingleOrDefaultAsync(
                                  candidate => candidate.Id == versionId,
                                  cancellationToken)
                          ?? throw NotFound(
                              SpaceErrorCodes.VersionNotFound,
                              "Space version");
            var file = await SpaceFileReferenceLock.LoadAsync(
                           _context,
                           _context.CurrentTenantId,
                           request.FileId,
                           includeDeleted: false,
                           cancellationToken)
                       ?? throw new SpaceProblemException(
                           SpaceErrorCodes.SourceUnsafe,
                           422,
                           "The source file is unavailable.",
                           "The file is missing, outside the tenant, or not clean.",
                           "upload-and-scan-source");

            var source = _sources.AddFileSource(
                version,
                file,
                sourceType,
                displayName);
            _context.Sources.Add(source);
            await _context.SaveChangesAsync(cancellationToken);

            var response = new CreateSpaceSourceResponse(
                ToDto(source),
                IdempotentReplay: false);
            _context.IdempotencyRecords.Add(
                NewIdempotencyRecord(
                    operation,
                    keyHash,
                    requestHash,
                    JsonSerializer.Serialize(response, JsonOptions),
                    HttpCreated));
            await _context.SaveChangesAsync(cancellationToken);
            await CommitModelEditAsync(transaction, cancellationToken);
            return response;
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            var concurrentReplay = await ReadSourceReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
                return concurrentReplay;
            throw Conflict(
                SpaceErrorCodes.SourceConflict,
                "The source is already attached or changed concurrently.",
                "reload-version-sources");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<SpaceSourceRemovalPreviewDto>
        GetSourceRemovalPreviewAsync(
            Guid versionId,
            Guid sourceId,
            CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        var model = await FindModelByVersionAsync(
            versionId,
            cancellationToken);
        EnsureReadable(model);

        var version = await _context.Versions
                          .AsNoTracking()
                          .SingleOrDefaultAsync(
                              candidate => candidate.Id == versionId,
                              cancellationToken)
                      ?? throw NotFound(
                          SpaceErrorCodes.VersionNotFound,
                          "Space version");
        var source = await _context.Sources
                         .AsNoTracking()
                         .SingleOrDefaultAsync(
                             candidate =>
                                 candidate.Id == sourceId &&
                                 candidate.ModelVersionId == versionId,
                             cancellationToken)
                     ?? throw NotFound(
                         SpaceErrorCodes.SourceNotFound,
                         "Space source");
        var references = await GetSourceRemovalReferencesAsync(
            version,
            source,
            cancellationToken);

        return SourceRemovalPreview(version, source, references);
    }

    public async Task<RemoveSpaceSourceResponse> RemoveSourceAsync(
        Guid versionId,
        Guid sourceId,
        RemoveSpaceSourceRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureExecutionContext();
        var model = await FindModelByVersionAsync(
            versionId,
            cancellationToken);
        EnsureWritable(model);
        await SpaceFrozenWriteGate.DiscloseAsync(_context, versionId, _writeAuthority, cancellationToken);
        if (request.ExpectedContentRevision < 0)
        {
            throw Invalid(
                "expectedContentRevision",
                "expectedContentRevision must be greater than or equal to zero.");
        }
        var expectedSourceRowVersion = ParseSourceRowVersion(
            request.ExpectedSourceRowVersion);

        var normalizedRequest = new RemoveSpaceSourceRequest(
            request.ExpectedContentRevision,
            Convert.ToBase64String(expectedSourceRowVersion));
        var operation = $"remove-source:{versionId:D}:{sourceId:D}";
        var requestHash = Hash(
            JsonSerializer.Serialize(normalizedRequest, JsonOptions));
        var keyHash = IdempotencyKeyHash(operation, idempotencyKey);
        var replay = await ReadSourceRemovalReplayAsync(
            operation,
            keyHash,
            requestHash,
            cancellationToken);
        if (replay is not null)
            return replay;

        await using var transaction = await BeginModelEditAsync(cancellationToken, additionalPermission: "space:source:upload");
        try
        {
            var concurrentReplay = await ReadSourceRemovalReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
            {
                await CommitModelEditAsync(transaction, cancellationToken);
                return concurrentReplay;
            }

            var version = await _context.Versions
                              .SingleOrDefaultAsync(
                                  candidate => candidate.Id == versionId,
                                  cancellationToken)
                          ?? throw NotFound(
                              SpaceErrorCodes.VersionNotFound,
                              "Space version");
            var source = await _context.Sources
                             .SingleOrDefaultAsync(
                                 candidate =>
                                     candidate.Id == sourceId &&
                                     candidate.ModelVersionId == versionId,
                                 cancellationToken)
                         ?? throw NotFound(
                             SpaceErrorCodes.SourceNotFound,
                             "Space source");
            await SpaceFrozenWriteGate.CheckAsync(_context, versionId, cancellationToken);
            if (version.Status != SpaceVersionStatus.Draft ||
                version.Purpose != SpaceModelVersionPurpose.Production)
            {
                throw Conflict(
                    SpaceErrorCodes.VersionStateInvalid,
                    "Only a production Draft version accepts source removal.",
                    "open-or-create-draft");
            }
            if (version.ContentRevision != request.ExpectedContentRevision ||
                !source.RowVersion.AsSpan().SequenceEqual(expectedSourceRowVersion))
            {
                throw Conflict(
                    SpaceErrorCodes.SourceConflict,
                    "The source or Draft revision changed after removal preview.",
                    "refresh-source-removal-preview");
            }

            var references = await GetSourceRemovalReferencesAsync(
                version,
                source,
                cancellationToken);
            if (references.Any(reference => reference.BlocksRemoval))
            {
                throw Conflict(
                    SpaceErrorCodes.SourceReferenced,
                    "The source is referenced and cannot be removed.",
                    "refresh-source-removal-preview");
            }

            source.Remove();
            version.TouchContent();
            await _context.SaveChangesAsync(cancellationToken);

            var response = new RemoveSpaceSourceResponse(
                source.Id,
                version.ContentRevision,
                PhysicalFileRetained: source.FileId.HasValue,
                IdempotentReplay: false);
            _context.IdempotencyRecords.Add(
                NewIdempotencyRecord(
                    operation,
                    keyHash,
                    requestHash,
                    JsonSerializer.Serialize(response, JsonOptions),
                    HttpOk));
            await _context.SaveChangesAsync(cancellationToken);
            await CommitModelEditAsync(transaction, cancellationToken);
            return response;
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            var concurrentReplay = await ReadSourceRemovalReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (concurrentReplay is not null)
                return concurrentReplay;
            throw Conflict(
                SpaceErrorCodes.SourceConflict,
                "The source changed concurrently.",
                "refresh-source-removal-preview");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<SpaceJobDto> GetJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        var job = await _context.Jobs
                      .AsNoTracking()
                      .SingleOrDefaultAsync(
                          candidate => candidate.Id == jobId,
                          cancellationToken)
                  ?? throw NotFound(SpaceErrorCodes.JobNotFound, "Space Job");
        var siteId = await ResolveJobSiteAsync(job, cancellationToken);
        if (!siteId.HasValue)
            throw NotFound(SpaceErrorCodes.JobNotFound, "Space Job");
        _access.EnsureSiteAccess(siteId.Value, write: false);

        var openIssues = _context.Issues
            .AsNoTracking()
            .Where(issue =>
                issue.JobId == jobId &&
                issue.Status == SpaceIssueStatus.Open);
        return new SpaceJobDto(
            job.Id,
            job.JobType.ToString(),
            job.SubjectType.ToString(),
            job.SubjectId,
            job.Status.ToString(),
            job.ProgressDone,
            job.ProgressTotal,
            job.ProgressStage,
            job.AttemptCount,
            job.MaxAttempts,
            job.Status == SpaceJobStatus.Queued
                ? job.NextAttemptAtUtc
                : null,
            job.LockExpiresAtUtc,
            job.CancellationRequestedAtUtc.HasValue,
            job.LastErrorCode,
            job.LastErrorSummary,
            await openIssues.CountAsync(
                issue => issue.Severity == SpaceIssueSeverity.Info,
                cancellationToken),
            await openIssues.CountAsync(
                issue => issue.Severity == SpaceIssueSeverity.Warning,
                cancellationToken),
            await openIssues.CountAsync(
                issue => issue.Severity == SpaceIssueSeverity.Blocking,
                cancellationToken),
            job.RequestedAtUtc,
            job.StartedAtUtc,
            job.FinishedAtUtc,
            job.ResultSummaryJson,
            RowVersion(job.RowVersion));
    }

    public async Task<SpacePage<SpaceIssueDto>> GetIssuesAsync(
        Guid versionId,
        string? severity,
        string? status,
        int limit,
        string? cursor,
        CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        limit = NormalizeLimit(limit);
        var parsedSeverity = ParseOptionalEnum<SpaceIssueSeverity>(
            severity,
            nameof(severity));
        var parsedStatus = ParseOptionalEnum<SpaceIssueStatus>(
            status,
            nameof(status));
        var model = await FindModelByVersionAsync(
            versionId,
            cancellationToken);
        EnsureReadable(model);

        var filterHash = Hash(
            $"version={versionId:D}\nseverity={Normalize(severity)}" +
            $"\nstatus={Normalize(status)}\nlimit={limit}");
        var offset = ReadOffset(cursor, "issues", filterHash);

        var query = _context.Issues
            .AsNoTracking()
            .Where(issue => issue.ModelVersionId == versionId);
        if (parsedSeverity.HasValue)
            query = query.Where(issue => issue.Severity == parsedSeverity.Value);
        if (parsedStatus.HasValue)
            query = query.Where(issue => issue.Status == parsedStatus.Value);

        var rows = await query
            .OrderByDescending(issue => issue.CreatedAtUtc)
            .ThenBy(issue => issue.Id)
            .Skip(offset)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);
        return Page(
            rows,
            limit,
            offset,
            "issues",
            filterHash,
            ToDto);
    }

    private static void ValidateElementCommandBatch(
        ApplySpaceElementCommandBatchRequest request,
        int maximumCommandCount)
    {
        if (request.SchemaVersion != SpaceElementCommandContract.SchemaVersion)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CommandSchemaUnsupported,
                422,
                "The command schema is not supported.",
                $"schemaVersion must be {SpaceElementCommandContract.SchemaVersion}.",
                "upgrade-client");
        }
        if (request.CommandBatchId == Guid.Empty)
            throw Invalid("commandBatchId", "A non-empty identity is required.");
        if (request.ClientInstanceId == Guid.Empty)
            throw Invalid("clientInstanceId", "A non-empty identity is required.");
        if (request.LeaseId == Guid.Empty)
            throw Invalid("leaseId", "A non-empty identity is required.");
        if (request.ExpectedFloorRevision < 0)
        {
            throw Invalid(
                "expectedFloorRevision",
                "A non-negative revision is required.");
        }
        if (request.ExpectedContentRevision < 0 ||
            !request.ExpectedContentRevision.HasValue &&
                request.ExpectedContentHash is not null ||
            request.ExpectedContentHash is not null &&
                !IsSha256(request.ExpectedContentHash) ||
            request.ChangesetSha256 is not null &&
                !IsSha256(request.ChangesetSha256))
        {
            throw Invalid(
                "expectedContentRevision",
                "A complete CAD changeset content fence is required.");
        }
        if (maximumCommandCount is < 1 or >
                SpaceCadReviewWorkspaceVersions.MaximumApplyChanges)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCommandCount));
        }
        if (request.Commands is null ||
            request.Commands.Count < 1 ||
            request.Commands.Count > maximumCommandCount)
        {
            throw Invalid(
                "commands",
                $"A command batch must contain between 1 and " +
                $"{maximumCommandCount} commands.");
        }
        if (request.Commands.Any(command => command is null))
            throw Invalid("commands", "Command entries cannot be null.");
        if (request.Commands.Any(command =>
                command.CommandId == Guid.Empty ||
                command.TargetLogicalId == Guid.Empty))
        {
            throw Invalid(
                "commands",
                "Every command and target must have a non-empty identity.");
        }
        if (request.Commands.Select(command => command.CommandId).Distinct().Count()
            != request.Commands.Count)
        {
            throw Invalid("commands", "Command identities must be unique.");
        }
        if (request.Commands
                .Select(command => command.TargetLogicalId)
                .Distinct()
                .Count() != request.Commands.Count)
        {
            throw Invalid(
                "commands",
                "A target can appear only once in an editor command batch.");
        }

        foreach (var command in request.Commands)
        {
            var payloadCount =
                (command.UpdateProperties is null ? 0 : 1) +
                (command.MoveObject is null ? 0 : 1) +
                (command.RotateObject is null ? 0 : 1) +
                (command.GenerateRackArray is null ? 0 : 1) +
                (command.CreateElement is null ? 0 : 1);
            switch (command.Type)
            {
                case SpaceElementCommandContract.UpdateProperties
                    when command.UpdateProperties is not null &&
                         payloadCount == 1:
                    ValidateOptionalElementType(
                        command.UpdateProperties.ElementType);
                    if (command.UpdateProperties.Attributes is null ||
                        command.UpdateProperties.Attributes.Count > 100)
                    {
                        throw Invalid(
                            "commands.updateProperties.attributes",
                            "At most 100 attributes are allowed.");
                    }
                    break;
                case SpaceElementCommandContract.MoveObject
                    when command.MoveObject is not null &&
                         payloadCount == 1:
                    break;
                case SpaceElementCommandContract.RotateObject
                    when command.RotateObject is not null &&
                         payloadCount == 1:
                    break;
                case SpaceElementCommandContract.GenerateRackArray
                    when command.GenerateRackArray is not null &&
                         payloadCount == 1:
                    ValidateRackArray(command.GenerateRackArray);
                    break;
                case SpaceElementCommandContract.CreateElement
                    when command.CreateElement is not null && payloadCount == 1:
                    ValidateCreateElement(command.CreateElement);
                    break;
                case SpaceElementCommandContract.DeleteObject
                    when payloadCount == 0:
                    break;
                case SpaceElementCommandContract.RestoreLogicalObject
                    when payloadCount == 0:
                    break;
                case SpaceElementCommandContract.UpdateProperties:
                    throw Invalid(
                        "commands.updateProperties",
                        "UpdateProperties requires only its strongly typed payload.");
                case SpaceElementCommandContract.MoveObject:
                    throw Invalid(
                        "commands.moveObject",
                        "MoveObject requires only its strongly typed payload.");
                case SpaceElementCommandContract.RotateObject:
                    throw Invalid(
                        "commands.rotateObject",
                        "RotateObject requires only its strongly typed payload.");
                case SpaceElementCommandContract.GenerateRackArray:
                    throw Invalid(
                        "commands.generateRackArray",
                        "GenerateRackArray requires only its strongly typed payload.");
                case SpaceElementCommandContract.CreateElement:
                    throw Invalid(
                        "commands.createElement",
                        "CreateElement requires only its strongly typed payload.");
                case SpaceElementCommandContract.DeleteObject:
                case SpaceElementCommandContract.RestoreLogicalObject:
                    throw Invalid(
                        "commands",
                        $"{command.Type} must not contain a payload.");
                default:
                    throw new SpaceProblemException(
                        SpaceErrorCodes.CommandSchemaUnsupported,
                        422,
                        "The command type is not supported.",
                        $"Unsupported command type '{command.Type}'.",
                        "upgrade-client");
            }
        }
    }

    private static void ValidateLayoutCommandBatch(
        ApplySpaceLayoutCommandBatchRequest request,
        int maximumCommandCount)
    {
        if (request.SchemaVersion != SpaceLayoutCommandContract.SchemaVersion)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CommandSchemaUnsupported,
                422,
                "The layout command schema is not supported.",
                $"schemaVersion must be {SpaceLayoutCommandContract.SchemaVersion}.",
                "upgrade-client");
        }
        if (request.CommandBatchId == Guid.Empty)
            throw Invalid("commandBatchId", "A non-empty identity is required.");
        if (request.ClientInstanceId == Guid.Empty)
            throw Invalid("clientInstanceId", "A non-empty identity is required.");
        if (request.LeaseId == Guid.Empty)
            throw Invalid("leaseId", "A non-empty identity is required.");
        if (request.ExpectedFloorRevision < 0)
        {
            throw Invalid(
                "expectedFloorRevision",
                "A non-negative revision is required.");
        }
        if (request.ExpectedContentRevision < 0)
        {
            throw Invalid(
                "expectedContentRevision",
                "A non-negative revision is required.");
        }
        if (maximumCommandCount < 1)
            throw new ArgumentOutOfRangeException(nameof(maximumCommandCount));
        if (request.Commands is null ||
            request.Commands.Count < 1 ||
            request.Commands.Count > maximumCommandCount)
        {
            throw Invalid(
                "commands",
                $"A layout command batch must contain between 1 and " +
                $"{maximumCommandCount} commands.");
        }
        if (request.Commands.Any(command => command is null))
            throw Invalid("commands", "Command entries cannot be null.");
        if (request.Commands.Any(command =>
                command.CommandId == Guid.Empty ||
                command.TargetLogicalId == Guid.Empty))
        {
            throw Invalid(
                "commands",
                "Every command and target must have a non-empty identity.");
        }
        if (request.Commands.Select(command => command.CommandId).Distinct().Count()
            != request.Commands.Count ||
            request.Commands.Select(command => command.TargetLogicalId).Distinct().Count()
            != request.Commands.Count)
        {
            throw Invalid(
                "commands",
                "Command and target identities must be unique in a batch.");
        }

        long generatedLocationCount = 0;
        var createdZoneIds = new HashSet<Guid>();
        var createdAisles = new Dictionary<Guid, Guid>();
        foreach (var command in request.Commands)
        {
            var payloadCount =
                (command.CreateZone is null ? 0 : 1) +
                (command.CreateAisle is null ? 0 : 1) +
                (command.CreateRack is null ? 0 : 1) +
                (command.UpdateZone is null ? 0 : 1) +
                (command.UpdateAisle is null ? 0 : 1) +
                (command.UpdateRack is null ? 0 : 1) +
                (command.DeleteObject is null ? 0 : 1);
            switch (command.Type)
            {
                case SpaceLayoutCommandContract.CreateZone
                    when command.CreateZone is not null && payloadCount == 1:
                    createdZoneIds.Add(command.TargetLogicalId);
                    break;
                case SpaceLayoutCommandContract.CreateAisle
                    when command.CreateAisle is not null && payloadCount == 1:
                    if (command.CreateAisle.ZoneLogicalId == Guid.Empty)
                    {
                        throw Invalid(
                            "commands.createAisle.zoneLogicalId",
                            "A non-empty zone identity is required.");
                    }
                    createdAisles.Add(
                        command.TargetLogicalId,
                        command.CreateAisle.ZoneLogicalId);
                    break;
                case SpaceLayoutCommandContract.CreateRack
                    when command.CreateRack is not null && payloadCount == 1:
                    ValidateCreateLayoutRack(command.CreateRack);
                    foreach (var level in command.CreateRack.Levels)
                    {
                        generatedLocationCount = checked(
                            generatedLocationCount +
                            (long)level.BinCount * level.DepthCount);
                    }
                    break;
                case SpaceLayoutCommandContract.UpdateZone
                    when command.UpdateZone is not null && payloadCount == 1:
                    break;
                case SpaceLayoutCommandContract.UpdateAisle
                    when command.UpdateAisle is not null && payloadCount == 1:
                    if (command.UpdateAisle.ZoneLogicalId == Guid.Empty)
                    {
                        throw Invalid(
                            "commands.updateAisle.zoneLogicalId",
                            "A non-empty zone identity is required.");
                    }
                    break;
                case SpaceLayoutCommandContract.UpdateRack
                    when command.UpdateRack is not null && payloadCount == 1:
                    ValidateUpdateLayoutRack(command.UpdateRack);
                    foreach (var level in command.UpdateRack.Levels)
                    {
                        generatedLocationCount = checked(
                            generatedLocationCount +
                            (long)level.BinCount * level.DepthCount);
                    }
                    break;
                case SpaceLayoutCommandContract.DeleteZone:
                case SpaceLayoutCommandContract.DeleteAisle:
                case SpaceLayoutCommandContract.DeleteRack:
                    if (command.DeleteObject is null || payloadCount != 1)
                    {
                        throw Invalid(
                            "commands.deleteObject",
                            $"{command.Type} requires only its strongly typed payload.");
                    }
                    break;
                case SpaceLayoutCommandContract.CreateZone:
                case SpaceLayoutCommandContract.CreateAisle:
                case SpaceLayoutCommandContract.CreateRack:
                case SpaceLayoutCommandContract.UpdateZone:
                case SpaceLayoutCommandContract.UpdateAisle:
                case SpaceLayoutCommandContract.UpdateRack:
                    throw Invalid(
                        "commands",
                        $"{command.Type} requires only its strongly typed payload.");
                default:
                    throw new SpaceProblemException(
                        SpaceErrorCodes.CommandSchemaUnsupported,
                        422,
                        "The layout command type is not supported.",
                        $"Unsupported command type '{command.Type}'.",
                        "upgrade-client");
            }
        }
        if (generatedLocationCount > 5_000)
        {
            throw Invalid(
                "commands.layoutRack.levels",
                "A layout batch can generate at most 5,000 locations.");
        }

        var seenZones = new HashSet<Guid>();
        var seenAisles = new HashSet<Guid>();
        foreach (var command in request.Commands)
        {
            if (command.Type == SpaceLayoutCommandContract.CreateZone)
                seenZones.Add(command.TargetLogicalId);
            if (command.Type == SpaceLayoutCommandContract.CreateAisle)
            {
                if (createdZoneIds.Contains(command.CreateAisle!.ZoneLogicalId) &&
                    !seenZones.Contains(command.CreateAisle.ZoneLogicalId))
                {
                    throw Invalid(
                        "commands",
                        "A CreateAisle command must follow the CreateZone command it references.");
                }
                seenAisles.Add(command.TargetLogicalId);
            }
            if (command.Type != SpaceLayoutCommandContract.CreateRack)
                continue;
            var rack = command.CreateRack!;
            if (createdZoneIds.Contains(rack.ZoneLogicalId) &&
                !seenZones.Contains(rack.ZoneLogicalId))
            {
                throw Invalid(
                    "commands",
                    "A CreateRack command must follow the CreateZone command it references.");
            }
            if (rack.AisleLogicalId.HasValue &&
                createdAisles.ContainsKey(rack.AisleLogicalId.Value) &&
                !seenAisles.Contains(rack.AisleLogicalId.Value))
            {
                throw Invalid(
                    "commands",
                    "A CreateRack command must follow the CreateAisle command it references.");
            }
        }
    }

    private static void ValidateCreateLayoutRack(
        SpaceCreateLayoutRackDto payload)
    {
        if (payload.ZoneLogicalId == Guid.Empty ||
            payload.AisleLogicalId == Guid.Empty ||
            payload.TemplateVersionId == Guid.Empty)
        {
            throw Invalid(
                "commands.createRack",
                "Zone, aisle and template identities cannot be empty.");
        }
        if (payload.Levels is null || payload.Levels.Count is < 1 or > 50)
        {
            throw Invalid(
                "commands.createRack.levels",
                "A rack must contain between 1 and 50 level specifications.");
        }
        if (payload.Levels.Any(level => level is null))
        {
            throw Invalid(
                "commands.createRack.levels",
                "Rack level entries cannot be null.");
        }
        if (payload.Levels.Select(level => level.LevelNo).Distinct().Count() !=
            payload.Levels.Count)
        {
            throw Invalid(
                "commands.createRack.levels",
                "Rack level numbers must be unique.");
        }
        foreach (var level in payload.Levels)
        {
            if (level.LevelNo <= 0 ||
                level.BottomZ < 0 ||
                level.ClearHeight <= 0 ||
                level.BinCount is < 1 or > 500 ||
                level.DepthCount is < 1 or > 20 ||
                level.CellWidth <= 0 ||
                level.CellDepth <= 0 ||
                level.BeamHeight < 0 ||
                level.MaxLoad < 0 ||
                level.LocationCodePrefix?.Trim().Length > 150)
            {
                throw Invalid(
                    "commands.createRack.levels",
                    "Rack level dimensions, counts or load are outside the supported range.");
            }
        }
        ValidateRackEnvelope(
            payload.Width,
            payload.Depth,
            payload.Height,
            payload.RotationZ,
            payload.Levels.Select(level => new RackEnvelopeLevel(
                level.LevelNo,
                level.BottomZ,
                level.ClearHeight,
                level.BinCount,
                level.DepthCount,
                level.CellWidth,
                level.CellDepth,
                level.BeamHeight)),
            "commands.createRack");
    }

    private static void ValidateUpdateLayoutRack(
        SpaceUpdateLayoutRackDto payload)
    {
        if (payload.ZoneLogicalId == Guid.Empty ||
            payload.AisleLogicalId == Guid.Empty ||
            payload.TemplateVersionId == Guid.Empty)
        {
            throw Invalid(
                "commands.updateRack",
                "Zone, aisle and template identities cannot be empty.");
        }
        if (payload.Levels is null || payload.Levels.Count is < 1 or > 50)
        {
            throw Invalid(
                "commands.updateRack.levels",
                "A rack must contain between 1 and 50 level specifications.");
        }
        if (payload.Levels.Any(level => level is null) ||
            payload.Levels.Select(level => level.LevelNo).Distinct().Count() !=
            payload.Levels.Count)
        {
            throw Invalid(
                "commands.updateRack.levels",
                "Rack level entries and level numbers must be non-null and unique.");
        }
        foreach (var level in payload.Levels)
        {
            if (level.LevelNo <= 0 ||
                level.BottomZ < 0 ||
                level.ClearHeight <= 0 ||
                level.BinCount is < 1 or > 500 ||
                level.DepthCount is < 1 or > 20 ||
                level.CellWidth <= 0 ||
                level.CellDepth <= 0 ||
                level.BeamHeight < 0 ||
                level.MaxLoad < 0)
            {
                throw Invalid(
                    "commands.updateRack.levels",
                    "Rack level dimensions, counts or load are outside the supported range.");
            }
        }
        ValidateRackEnvelope(
            payload.Width,
            payload.Depth,
            payload.Height,
            payload.RotationZ,
            payload.Levels.Select(level => new RackEnvelopeLevel(
                level.LevelNo,
                level.BottomZ,
                level.ClearHeight,
                level.BinCount,
                level.DepthCount,
                level.CellWidth,
                level.CellDepth,
                level.BeamHeight)),
            "commands.updateRack");
    }

    private static void ValidateRackEnvelope(
        int width,
        int depth,
        int height,
        decimal rotationZ,
        IEnumerable<RackEnvelopeLevel> sourceLevels,
        string fieldPath)
    {
        if (width <= 0 || depth <= 0 || height <= 0 ||
            rotationZ is < 0 or >= 360)
        {
            throw Invalid(
                fieldPath,
                "Rack dimensions must be positive and rotation must be in [0, 360).");
        }
        var previousTop = 0L;
        foreach (var level in sourceLevels.OrderBy(candidate => candidate.BottomZ))
        {
            var levelTop = checked(
                (long)level.BottomZ + level.BeamHeight + level.ClearHeight);
            if ((long)level.BinCount * level.CellWidth > width ||
                (long)level.DepthCount * level.CellDepth > depth ||
                levelTop > height ||
                level.BottomZ < previousTop)
            {
                throw Invalid(
                    $"{fieldPath}.levels",
                    $"Level {level.LevelNo} does not fit the rack envelope or overlaps another level.");
            }
            previousTop = levelTop;
        }
    }

    private sealed record RackEnvelopeLevel(
        int LevelNo,
        int BottomZ,
        int ClearHeight,
        int BinCount,
        int DepthCount,
        int CellWidth,
        int CellDepth,
        int BeamHeight);

    private static List<Guid> ExpandCreatedLayoutLogicalIds(
        IReadOnlyList<SpaceLayoutCommandDto> commands)
    {
        var result = commands
            .Where(command => command.Type is
                SpaceLayoutCommandContract.CreateZone or
                SpaceLayoutCommandContract.CreateAisle or
                SpaceLayoutCommandContract.CreateRack)
            .Select(command => command.TargetLogicalId)
            .ToList();
        foreach (var command in commands.Where(command =>
                     command.Type == SpaceLayoutCommandContract.CreateRack))
        {
            foreach (var level in command.CreateRack!.Levels)
            {
                result.Add(
                    WarehouseDeterministicIdentity.CreateRackLevelLogicalId(
                        command.TargetLogicalId,
                        level.LevelNo));
                for (var columnNo = 1; columnNo <= level.BinCount; columnNo++)
                for (var depthNo = 1; depthNo <= level.DepthCount; depthNo++)
                {
                    result.Add(
                        WarehouseDeterministicIdentity.CreateLocationLogicalId(
                            command.TargetLogicalId,
                            level.LevelNo,
                            columnNo,
                            depthNo));
                }
            }
        }
        return result;
    }

    private static bool AddScopedCode(
        HashSet<(Guid ScopeLogicalId, string Code)> codes,
        Guid scopeLogicalId,
        string code)
    {
        var normalized = code?.Trim() ?? string.Empty;
        if (codes.Any(candidate =>
                candidate.ScopeLogicalId == scopeLogicalId &&
                string.Equals(
                    candidate.Code,
                    normalized,
                    StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }
        codes.Add((scopeLogicalId, normalized));
        return true;
    }

    private static void RemoveScopedCode(
        HashSet<(Guid ScopeLogicalId, string Code)> codes,
        Guid scopeLogicalId,
        string code)
    {
        var match = codes.FirstOrDefault(candidate =>
            candidate.ScopeLogicalId == scopeLogicalId &&
            string.Equals(
                candidate.Code,
                code?.Trim(),
                StringComparison.OrdinalIgnoreCase));
        if (match != default)
            codes.Remove(match);
    }

    private static TRevision FindActiveLayoutTarget<TRevision>(
        IReadOnlyDictionary<Guid, TRevision> affected,
        IEnumerable<TRevision> persisted,
        Guid logicalId,
        string resourceName)
        where TRevision : SpaceRevisionEntity
    {
        var target = affected.GetValueOrDefault(logicalId) ??
                     persisted.SingleOrDefault(candidate =>
                         candidate.LogicalId == logicalId);
        if (target is null)
            throw NotFound(SpaceErrorCodes.LogicalIdNotFound, resourceName);
        if (target.LifecycleState != SpaceLifecycleState.Active)
        {
            throw Conflict(
                SpaceErrorCodes.CommandConflict,
                "The layout command requires an active target.",
                "reload-floor-scene");
        }
        return target;
    }

    private static IEnumerable<SpaceAisleRevision> ActiveAisles(
        IEnumerable<SpaceAisleRevision> persisted,
        IEnumerable<SpaceAisleRevision> affected) =>
        persisted.Concat(affected)
            .GroupBy(candidate => candidate.LogicalId)
            .Select(group => group.Last())
            .Where(candidate =>
                candidate.LifecycleState == SpaceLifecycleState.Active);

    private static IEnumerable<SpaceRackRevision> ActiveRacks(
        IEnumerable<SpaceRackRevision> persisted,
        IEnumerable<SpaceRackRevision> affected) =>
        persisted.Concat(affected)
            .GroupBy(candidate => candidate.LogicalId)
            .Select(group => group.Last())
            .Where(candidate =>
                candidate.LifecycleState == SpaceLifecycleState.Active);

    private static IEnumerable<SpaceRackLevelRevision> RackLevelsFor(
        Guid rackLogicalId,
        IEnumerable<SpaceRackLevelRevision> persisted,
        IEnumerable<SpaceRackLevelRevision> affected) =>
        persisted.Concat(affected)
            .Where(candidate => candidate.RackLogicalId == rackLogicalId)
            .GroupBy(candidate => candidate.LogicalId)
            .Select(group => group.Last());

    private static IEnumerable<SpaceLocationRevision> LocationsFor(
        Guid rackLogicalId,
        IEnumerable<SpaceLocationRevision> persisted,
        IEnumerable<SpaceLocationRevision> affected) =>
        persisted.Concat(affected)
            .Where(candidate => candidate.RackLogicalId == rackLogicalId)
            .GroupBy(candidate => candidate.LogicalId)
            .Select(group => group.Last());

    private void ReconcileRackLayout(
        Guid versionId,
        Guid floorLogicalId,
        SpaceRackRevision rack,
        IReadOnlyList<SpaceUpdateLayoutRackLevelDto> specifications,
        List<SpaceRackLevelRevision> persistedLevels,
        List<SpaceLocationRevision> persistedLocations,
        List<SpaceRackLevelRevision> affectedLevels,
        List<SpaceLocationRevision> affectedLocations)
    {
        var rackLevels = RackLevelsFor(
                rack.LogicalId,
                persistedLevels,
                affectedLevels)
            .ToDictionary(candidate => candidate.LevelNo);
        var rackLocations = LocationsFor(
                rack.LogicalId,
                persistedLocations,
                affectedLocations)
            .ToDictionary(
                candidate => (candidate.LevelNo, candidate.ColumnNo, candidate.DepthNo));
        var desiredLevels = specifications
            .Select(candidate => candidate.LevelNo)
            .ToHashSet();

        foreach (var level in rackLevels.Values.Where(candidate =>
                     candidate.LifecycleState == SpaceLifecycleState.Active &&
                     !desiredLevels.Contains(candidate.LevelNo)))
        {
            level.ChangeLifecycle(SpaceLifecycleState.RemoveRequested);
            AddAffected(affectedLevels, [level]);
            foreach (var location in rackLocations.Values.Where(candidate =>
                         candidate.LevelNo == level.LevelNo &&
                         candidate.LifecycleState == SpaceLifecycleState.Active))
            {
                location.ChangeLifecycle(SpaceLifecycleState.RemoveRequested);
                AddAffected(affectedLocations, [location]);
            }
        }

        foreach (var specification in specifications.OrderBy(candidate => candidate.LevelNo))
        {
            if (!rackLevels.TryGetValue(specification.LevelNo, out var level))
            {
                level = SpaceRackLevelRevision.Create(
                    _execution.TenantId,
                    versionId,
                    WarehouseDeterministicIdentity.CreateRackLevelLogicalId(
                        rack.LogicalId,
                        specification.LevelNo),
                    rack.LogicalId,
                    specification.LevelNo,
                    specification.BottomZ,
                    specification.ClearHeight,
                    specification.BinCount,
                    specification.DepthCount,
                    specification.CellWidth,
                    specification.CellDepth,
                    specification.MaxLoad,
                    specification.BeamHeight);
                persistedLevels.Add(level);
                _context.RackLevelRevisions.Add(level);
            }
            else
            {
                level.UpdateSpecification(
                    specification.LevelNo,
                    specification.BottomZ,
                    specification.ClearHeight,
                    specification.BinCount,
                    specification.DepthCount,
                    specification.CellWidth,
                    specification.CellDepth,
                    specification.MaxLoad,
                    specification.BeamHeight);
                level.Restore();
            }
            AddAffected(affectedLevels, [level]);

            for (var columnNo = 1; columnNo <= specification.BinCount; columnNo++)
            for (var depthNo = 1; depthNo <= specification.DepthCount; depthNo++)
            {
                if (!rackLocations.TryGetValue(
                        (specification.LevelNo, columnNo, depthNo),
                        out var location))
                {
                    location = SpaceLocationRevision.Create(
                        _execution.TenantId,
                        versionId,
                        WarehouseDeterministicIdentity.CreateLocationLogicalId(
                            rack.LogicalId,
                            specification.LevelNo,
                            columnNo,
                            depthNo),
                        floorLogicalId,
                        rack.LogicalId,
                        locationCode: null,
                        columnNo,
                        specification.LevelNo,
                        depthNo,
                        specification.CellWidth,
                        specification.ClearHeight,
                        specification.CellDepth,
                        specification.MaxLoad,
                        SpaceLocationCodeOrigin.Generated);
                    persistedLocations.Add(location);
                    _context.LocationRevisions.Add(location);
                }
                else
                {
                    location.UpdateGeneratedSpecification(
                        floorLogicalId,
                        rack.LogicalId,
                        columnNo,
                        specification.LevelNo,
                        depthNo,
                        specification.CellWidth,
                        specification.ClearHeight,
                        specification.CellDepth,
                        specification.MaxLoad);
                }
                AddAffected(affectedLocations, [location]);
            }

            foreach (var location in rackLocations.Values.Where(candidate =>
                         candidate.LevelNo == specification.LevelNo &&
                         candidate.LifecycleState == SpaceLifecycleState.Active &&
                         (candidate.ColumnNo > specification.BinCount ||
                          candidate.DepthNo > specification.DepthCount)))
            {
                location.ChangeLifecycle(SpaceLifecycleState.RemoveRequested);
                AddAffected(affectedLocations, [location]);
            }
        }
    }

    private static void RequireExplicitCascade(
        SpaceDeleteLayoutObjectDto payload,
        bool hasActiveChildren,
        string parentKind,
        string childDescription)
    {
        if (hasActiveChildren && !payload.Cascade)
        {
            throw Conflict(
                SpaceErrorCodes.CommandConflict,
                $"{parentKind} has active {childDescription}; explicit cascade is required.",
                "confirm-layout-cascade");
        }
    }

    private static void CascadeRackRemoval(
        SpaceRackRevision rack,
        List<SpaceRackLevelRevision> persistedLevels,
        List<SpaceLocationRevision> persistedLocations,
        IDictionary<Guid, SpaceRackRevision> affectedRacks,
        List<SpaceRackLevelRevision> affectedLevels,
        List<SpaceLocationRevision> affectedLocations)
    {
        var rackLevels = RackLevelsFor(
            rack.LogicalId,
            persistedLevels,
            affectedLevels).ToArray();
        var rackLocations = LocationsFor(
            rack.LogicalId,
            persistedLocations,
            affectedLocations).ToArray();
        ChangeRackLifecycle(
            rack,
            rackLevels,
            rackLocations,
            SpaceLifecycleState.RemoveRequested);
        affectedRacks[rack.LogicalId] = rack;
        AddAffected(affectedLevels, rackLevels);
        AddAffected(affectedLocations, rackLocations);
    }

    private static void AddAffected<TRevision>(
        List<TRevision> affected,
        IEnumerable<TRevision> candidates)
        where TRevision : SpaceRevisionEntity
    {
        foreach (var candidate in candidates)
        {
            if (affected.All(existing => existing.LogicalId != candidate.LogicalId))
                affected.Add(candidate);
        }
    }

    private static string? CreateManualLocationCode(
        string? prefix,
        int levelNo,
        int columnNo,
        int depthNo) =>
        string.IsNullOrWhiteSpace(prefix)
            ? null
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{prefix.Trim()}-L{levelNo:00}-C{columnNo:000}-D{depthNo:00}");

    private static string TemplateFloorBoundary(
        SpaceWarehouseTemplateFloorPlanDto floor) =>
        RectangularBoundary(floor.Width, floor.Depth);

    private static string RectangularBoundary(int width, int depth) =>
        JsonSerializer.Serialize(
            new
            {
                schemaVersion = 1,
                kind = "polygon",
                points = new[]
                {
                    new[] { 0, 0 },
                    new[] { width, 0 },
                    new[] { width, depth },
                    new[] { 0, depth },
                },
            },
            JsonOptions);

    private async Task<ApplySpaceLayoutCommandBatchResponse?>
        ReadLayoutCommandReplayAsync(
            Guid commandBatchId,
            string requestHash,
            Review? review,
            CancellationToken cancellationToken)
    {
        var batch = await _context.ElementCommandBatches
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.Id == commandBatchId,
                cancellationToken);
        if (batch is null)
            return null;
        await AuthorizeReplayAsync(batch, review, cancellationToken);
        if (!string.Equals(batch.RequestHash, requestHash, StringComparison.Ordinal))
        {
            throw Conflict(
                SpaceErrorCodes.CommandConflict,
                "The commandBatchId was already used with different input.",
                "create-new-command-batch");
        }
        if (batch.ResponseJson is null)
        {
            throw Conflict(
                SpaceErrorCodes.CommandConflict,
                "The layout command batch has not reached a replayable state.",
                "reload-floor-scene");
        }
        return Deserialize<ApplySpaceLayoutCommandBatchResponse>(
                batch.ResponseJson)
            with
        {
            IdempotentReplay = true,
        };
    }

    private async Task<ApplySpaceLocationCodesResponse?>
        ReadLocationCodingReplayAsync(
            Guid commandBatchId,
            string requestHash,
            CancellationToken cancellationToken)
    {
        var batch = await _context.ElementCommandBatches
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.Id == commandBatchId,
                cancellationToken);
        if (batch is null)
            return null;
        await AuthorizeReplayAsync(batch, null, cancellationToken);
        if (!string.Equals(batch.RequestHash, requestHash, StringComparison.Ordinal))
        {
            throw Conflict(
                SpaceErrorCodes.CodingConflict,
                "The commandBatchId was already used with different coding input.",
                "create-new-command-batch");
        }
        if (batch.ResponseJson is null)
        {
            throw Conflict(
                SpaceErrorCodes.CodingConflict,
                "The coding command batch is not replayable yet.",
                "reload-floor-scene");
        }
        return Deserialize<ApplySpaceLocationCodesResponse>(batch.ResponseJson) with
        {
            IdempotentReplay = true,
        };
    }

    private async Task<PreviewSpaceLocationCodesResponse>
        BuildLocationCodeProposalAsync(
            SpaceModel model,
            Guid versionId,
            Guid floorLogicalId,
            string mode,
            Guid? scopeZoneLogicalId,
            long expectedFloorRevision,
            long expectedContentRevision,
            CancellationToken cancellationToken)
    {
        var normalizedMode = NormalizeCodingMode(mode);
        var version = await _context.Versions
                          .AsNoTracking()
                          .SingleOrDefaultAsync(
                              candidate => candidate.Id == versionId,
                              cancellationToken)
                      ?? throw NotFound(
                          SpaceErrorCodes.VersionNotFound,
                          "Space version");
        if (version.Status != SpaceVersionStatus.Draft)
        {
            throw Conflict(
                SpaceErrorCodes.VersionStateInvalid,
                "Only a Draft version can preview generated location codes.",
                "open-or-create-draft");
        }
        var floor = await _context.FloorRevisions
                        .AsNoTracking()
                        .SingleOrDefaultAsync(
                            candidate =>
                                candidate.ModelVersionId == versionId &&
                                candidate.LogicalId == floorLogicalId,
                            cancellationToken)
                    ?? throw NotFound(
                        SpaceErrorCodes.LogicalIdNotFound,
                        "Space floor logical identity");
        if (floor.Revision != expectedFloorRevision ||
            version.ContentRevision != expectedContentRevision)
        {
            throw Conflict(
                SpaceErrorCodes.CodingProposalStale,
                "The requested coding base revision is stale.",
                "reload-floor-scene");
        }

        var zones = await _context.ZoneRevisions
            .AsNoTracking()
            .Where(zone =>
                zone.ModelVersionId == versionId &&
                zone.FloorLogicalId == floorLogicalId &&
                zone.LifecycleState == SpaceLifecycleState.Active &&
                (!scopeZoneLogicalId.HasValue ||
                 zone.LogicalId == scopeZoneLogicalId.Value))
            .OrderBy(zone => zone.ZoneCode)
            .ThenBy(zone => zone.LogicalId)
            .ToListAsync(cancellationToken);
        if (scopeZoneLogicalId.HasValue && zones.Count == 0)
        {
            throw NotFound(
                SpaceErrorCodes.LogicalIdNotFound,
                "Space zone logical identity");
        }
        var zoneIds = zones.Select(zone => zone.LogicalId).ToHashSet();
        var aisles = await _context.AisleRevisions
            .AsNoTracking()
            .Where(aisle =>
                aisle.ModelVersionId == versionId &&
                zoneIds.Contains(aisle.ZoneLogicalId) &&
                aisle.LifecycleState == SpaceLifecycleState.Active)
            .ToDictionaryAsync(aisle => aisle.LogicalId, cancellationToken);
        var racks = await _context.RackRevisions
            .AsNoTracking()
            .Where(rack =>
                rack.ModelVersionId == versionId &&
                rack.FloorLogicalId == floorLogicalId &&
                zoneIds.Contains(rack.ZoneLogicalId) &&
                rack.LifecycleState == SpaceLifecycleState.Active)
            .OrderBy(rack => rack.ZoneLogicalId)
            .ThenBy(rack => rack.X)
            .ThenBy(rack => rack.Y)
            .ThenBy(rack => rack.LogicalId)
            .ToListAsync(cancellationToken);
        var rackIds = racks.Select(rack => rack.LogicalId).ToHashSet();
        var locations = await _context.LocationRevisions
            .AsNoTracking()
            .Where(location =>
                location.ModelVersionId == versionId &&
                location.FloorLogicalId == floorLogicalId &&
                location.RackLogicalId.HasValue &&
                rackIds.Contains(location.RackLogicalId.Value) &&
                location.LifecycleState == SpaceLifecycleState.Active)
            .OrderBy(location => location.RackLogicalId)
            .ThenBy(location => location.LevelNo)
            .ThenBy(location => location.ColumnNo)
            .ThenBy(location => location.DepthNo)
            .ThenBy(location => location.LogicalId)
            .ToListAsync(cancellationToken);
        if (locations.Count > 10_000)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CodingRuleInvalid,
                422,
                "The coding preview exceeds the 10,000-location floor limit.",
                recoveryAction: "select-a-zone-scope");
        }

        RequireActiveDraft(model, version);
        var references = await ReadReferencesAsync(model, versionId,
            locations.Select(x => x.LogicalId).ToArray(), coding: true, cancellationToken);
        var catalog = await _codingRules.GetCatalogAsync(
            model.SiteId,
            cancellationToken);
        var selectedRules = new Dictionary<Guid, SpaceLocationCodingRuleDefinition>();
        var ruleIssues = new Dictionary<Guid, string>();
        foreach (var zone in zones)
        {
            try { selectedRules[zone.LogicalId] = PickCodingRule(catalog.Rules, floor, zone); }
            catch (SpaceProblemException error) when (error.Code is SpaceErrorCodes.CodingRuleInvalid or SpaceErrorCodes.CodingRuleNotFound)
            {
                ruleIssues[zone.LogicalId] = error.Code == SpaceErrorCodes.CodingRuleNotFound ? "missing-rule" : "invalid-rule";
            }
        }
        var zoneSequences = zones
            .Select((zone, index) => (zone.LogicalId, Sequence: index + 1))
            .ToDictionary(item => item.LogicalId, item => item.Sequence);
        var rackSequences = racks
            .GroupBy(rack => rack.ZoneLogicalId)
            .SelectMany(group => group.Select(
                (rack, index) => (rack.LogicalId, Sequence: index + 1)))
            .ToDictionary(item => item.LogicalId, item => item.Sequence);
        var rackById = racks.ToDictionary(rack => rack.LogicalId);
        var zoneById = zones.ToDictionary(zone => zone.LogicalId);
        var candidateItems = new List<SpaceLocationCodeProposalItemDto>();

        foreach (var location in locations)
        {
            var rack = rackById[location.RackLogicalId!.Value];
            var zone = zoneById[rack.ZoneLogicalId];
            selectedRules.TryGetValue(zone.LogicalId, out var rule);
            var protectedReason = CodingProtectionReason(location) ?? references.GetValueOrDefault(location.LogicalId)?.Reason;
            if (protectedReason is not null)
            {
                candidateItems.Add(ToCodingProposalItem(
                    location,
                    rack,
                    location.LocationCode,
                    CodingDecisionProtected,
                    protectedReason,
                    rule?.RuleId));
                continue;
            }
            if (rule == null)
            {
                candidateItems.Add(ToCodingProposalItem(location, rack, null, CodingDecisionConflict, ruleIssues[zone.LogicalId], null));
                continue;
            }
            if (normalizedMode == SpaceDesignCodingContract.FillEmpty &&
                location.LocationCode is not null)
            {
                candidateItems.Add(ToCodingProposalItem(
                    location,
                    rack,
                    location.LocationCode,
                    CodingDecisionUnchanged,
                    "already-coded",
                    rule.RuleId));
                continue;
            }

            aisles.TryGetValue(rack.AisleLogicalId ?? Guid.Empty, out var aisle);
            string code;
            try
            {
                code = AssembleDesignLocationCode(rule.Segments, catalog.SiteCode, floor, zone, aisle, rack,
                    location, zoneSequences, rackSequences);
            }
            catch (SpaceProblemException problem) when (problem.Code == SpaceErrorCodes.CodingRuleInvalid)
            {
                candidateItems.Add(ToCodingProposalItem(location, rack, null, CodingDecisionConflict, "sequence-overflow", rule.RuleId));
                continue;
            }
            if (string.IsNullOrWhiteSpace(code) || code.Length > 100)
            {
                candidateItems.Add(ToCodingProposalItem(location, rack, code, CodingDecisionConflict, "invalid-code", rule.RuleId));
                continue;
            }
            candidateItems.Add(ToCodingProposalItem(
                location,
                rack,
                code,
                string.Equals(
                    location.LocationCode,
                    code,
                    StringComparison.Ordinal)
                    ? CodingDecisionUnchanged
                    : CodingDecisionModify,
                string.Equals(
                    location.LocationCode,
                    code,
                    StringComparison.Ordinal)
                    ? "matches-rule"
                    : normalizedMode,
                rule.RuleId));
        }

        var changingCodes = candidateItems
            .Where(item => item.Decision == CodingDecisionModify)
            .Select(item => item.ProposedCode!)
            .ToArray();
        var duplicates = changingCodes
            .GroupBy(code => code, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changedLogicalIds = candidateItems
            .Where(item => item.Decision == CodingDecisionModify)
            .Select(item => item.LocationLogicalId)
            .ToHashSet();
        var reservedCodes = await _context.LocationRevisions
            .AsNoTracking()
            .Where(location =>
                location.ModelVersionId == versionId &&
                location.LocationCode != null &&
                !changedLogicalIds.Contains(location.LogicalId))
            .Select(location => location.LocationCode!)
            .ToListAsync(cancellationToken);
        var reservedSet = reservedCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < candidateItems.Count; i++)
        {
            var item = candidateItems[i];
            if (item.Decision != CodingDecisionModify) continue;
            var reason = duplicates.Contains(item.ProposedCode!) ? "duplicate-code"
                : reservedSet.Contains(item.ProposedCode!) ? "reserved-code" : null;
            if (reason != null) candidateItems[i] = item with { Decision = CodingDecisionConflict, Reason = reason };
        }

        var usedRules = selectedRules.Values
            .DistinctBy(rule => rule.RuleId)
            .OrderBy(rule => rule.ScopeType)
            .ThenBy(rule => rule.RuleName)
            .ThenBy(rule => rule.RuleId)
            .Select(ToCodingRuleDto)
            .ToArray();
        var ruleSetHash = Hash(JsonSerializer.Serialize(usedRules, JsonOptions));
        var proposalHash = Hash(JsonSerializer.Serialize(
            new
            {
                schemaVersion = SpaceDesignCodingContract.SchemaVersion,
                _execution.TenantId,
                model.SiteId,
                catalog.SiteCode,
                ruleIssues = ruleIssues.OrderBy(x => x.Key),
                references = references.OrderBy(x => x.Key),
                modelVersionId = versionId,
                floorLogicalId,
                mode = normalizedMode,
                scopeZoneLogicalId,
                baseFloorRevision = floor.Revision,
                baseContentRevision = version.ContentRevision,
                ruleSetHash,
                items = candidateItems,
            },
            JsonOptions));
        return new PreviewSpaceLocationCodesResponse(
            SpaceDesignCodingContract.SchemaVersion,
            versionId,
            floorLogicalId,
            normalizedMode,
            scopeZoneLogicalId,
            floor.Revision,
            version.ContentRevision,
            proposalHash,
            ruleSetHash,
            candidateItems.Count(item => item.Decision == CodingDecisionModify),
            candidateItems.Count(item => item.Decision == CodingDecisionUnchanged),
            candidateItems.Count(item => item.Decision == CodingDecisionProtected),
            usedRules,
            candidateItems);
    }

    private static void ValidateCodingPreviewRequest(
        PreviewSpaceLocationCodesRequest request)
    {
        if (request.SchemaVersion != SpaceDesignCodingContract.SchemaVersion)
            throw Invalid("schemaVersion", "The coding schema is not supported.");
        _ = NormalizeCodingMode(request.Mode);
        if (request.ScopeZoneLogicalId == Guid.Empty ||
            request.ExpectedFloorRevision < 0 ||
            request.ExpectedContentRevision < 0)
        {
            throw Invalid(
                "codingPreview",
                "Zone identity and expected revisions are invalid.");
        }
    }

    private static void ValidateCodingApplyRequest(
        ApplySpaceLocationCodesRequest request)
    {
        if (request.SchemaVersion != SpaceDesignCodingContract.SchemaVersion)
            throw Invalid("schemaVersion", "The coding schema is not supported.");
        _ = NormalizeCodingMode(request.Mode);
        if (request.CommandBatchId == Guid.Empty ||
            request.ClientInstanceId == Guid.Empty ||
            request.LeaseId == Guid.Empty ||
            request.ScopeZoneLogicalId == Guid.Empty ||
            request.ExpectedFloorRevision < 0 ||
            request.ExpectedContentRevision < 0 ||
            !IsSha256(request.ProposalHash))
        {
            throw Invalid(
                "codingApply",
                "Command, lease, revision and proposal hash fields are invalid.");
        }
    }

    private static string NormalizeCodingMode(string mode) =>
        mode?.Trim().ToLowerInvariant() switch
        {
            SpaceDesignCodingContract.FillEmpty =>
                SpaceDesignCodingContract.FillEmpty,
            SpaceDesignCodingContract.Rebuild =>
                SpaceDesignCodingContract.Rebuild,
            _ => throw Invalid(
                "mode",
                "mode must be fill-empty or rebuild."),
        };

    private static SpaceLocationCodingRuleDefinition PickCodingRule(
        IReadOnlyList<SpaceLocationCodingRuleDefinition> rules,
        SpaceFloorRevision floor,
        SpaceZoneRevision zone)
    {
        var candidates = rules.Where(rule =>
                rule.ScopeType == 2 &&
                string.Equals(
                    rule.ScopeFloorCode,
                    floor.FloorCode,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    rule.ScopeZoneCode,
                    zone.ZoneCode,
                    StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (candidates.Length == 0)
        {
            candidates = rules.Where(rule =>
                    rule.ScopeType == 1 &&
                    string.Equals(
                        rule.ScopeFloorCode,
                        floor.FloorCode,
                        StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
        if (candidates.Length == 0)
            candidates = rules.Where(rule => rule.ScopeType == 0).ToArray();
        if (candidates.Length == 0)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CodingRuleNotFound,
                422,
                "No coding rule applies to a selected zone.",
                $"No rule applies to zone {zone.ZoneCode} on floor {floor.FloorCode}.",
                "configure-coding-rule");
        }
        var selected = candidates.FirstOrDefault(rule => rule.IsDefault) ??
                       (candidates.Length == 1 ? candidates[0] : null);
        if (selected is null)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CodingRuleInvalid,
                422,
                "More than one coding rule applies without a default.",
                $"Zone {zone.ZoneCode} matches {candidates.Length} rules.",
                "choose-default-coding-rule");
        }
        ValidateCodingSegments(selected);
        return selected;
    }

    private static void ValidateCodingSegments(
        SpaceLocationCodingRuleDefinition rule)
    {
        var segments = rule.Segments;
        var supported = new HashSet<string>(StringComparer.Ordinal)
        {
            "fixed", "site-code", "floor-level", "zone-code", "zone-seq",
            "aisle-code", "aisle-seq", "rack-code", "rack-seq", "col",
            "level", "depth",
        };
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (segments.Count is < 1 or > 32 ||
            segments.Any(segment =>
                string.IsNullOrWhiteSpace(segment.Key) ||
                string.IsNullOrWhiteSpace(segment.Source) ||
                segment.Pad is null ||
                segment.Separator is null ||
                segment.FixedValue is null ||
                !keys.Add(segment.Key.Trim()) ||
                !supported.Contains(segment.Source) ||
                segment.Width is < 0 or > 200 ||
                segment.Pad.Length > 1 ||
                segment.Start < 0 ||
                segment.Step <= 0 ||
                segment.Separator.Length > 10 ||
                segment.FixedValue.Length > 200))
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CodingRuleInvalid,
                422,
                "A coding rule segment is invalid.",
                $"Rule {rule.RuleName} has an invalid or unsupported segment.",
                "repair-coding-rule");
        }
        var hasZone = segments.Any(segment =>
            segment.Source is "zone-code" or "zone-seq");
        var hasSiteFloor = segments.Any(segment => segment.Source == "site-code") &&
                           segments.Any(segment => segment.Source == "floor-level");
        if ((!hasZone && !hasSiteFloor) ||
            segments.Any(segment =>
                segment.Source is "aisle-code" or "aisle-seq" &&
                !segment.Optional) ||
            !segments.Any(segment =>
                segment.Source is "col" or "level" or "depth"))
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CodingRuleInvalid,
                422,
                "A coding rule cannot produce safely unique location codes.",
                $"Rule {rule.RuleName} is missing required zone/location or optional aisle semantics.",
                "repair-coding-rule");
        }
    }

    private static string? CodingProtectionReason(
        SpaceLocationRevision location)
    {
        if (location.ExternalBindingState != SpaceExternalBindingState.Unbound)
            return "wms-bound";
        return location.CodeOrigin switch
        {
            SpaceLocationCodeOrigin.Imported => "imported-code",
            SpaceLocationCodeOrigin.Adopted => "adopted-code",
            SpaceLocationCodeOrigin.Manual => "manual-code",
            _ => null,
        };
    }

    private static SpaceLocationCodeProposalItemDto ToCodingProposalItem(
        SpaceLocationRevision location,
        SpaceRackRevision rack,
        string? proposedCode,
        string decision,
        string reason,
        Guid? ruleId) =>
        new(
            location.LogicalId,
            rack.LogicalId,
            rack.RackCode,
            location.ColumnNo,
            location.LevelNo,
            location.DepthNo,
            location.LocationCode,
            proposedCode,
            decision,
            reason,
            ruleId);

    private static SpaceLocationCodingRuleDto ToCodingRuleDto(
        SpaceLocationCodingRuleDefinition rule) =>
        new(
            rule.RuleId,
            rule.RuleName,
            rule.ScopeType,
            rule.ScopeId,
            Hash(JsonSerializer.Serialize(rule, JsonOptions)));

    private static string AssembleDesignLocationCode(
        IReadOnlyList<SpaceLocationCodeSegmentDto> segments,
        string? siteCode,
        SpaceFloorRevision floor,
        SpaceZoneRevision zone,
        SpaceAisleRevision? aisle,
        SpaceRackRevision rack,
        SpaceLocationRevision location,
        IReadOnlyDictionary<Guid, int> zoneSequences,
        IReadOnlyDictionary<Guid, int> rackSequences)
    {
        var builder = new StringBuilder();
        foreach (var segment in segments)
        {
            var aisleSegment = segment.Source is "aisle-code" or "aisle-seq";
            if (aisleSegment && aisle is null && segment.Optional)
                continue;
            var value = segment.Source switch
            {
                "fixed" => segment.FixedValue,
                "site-code" => siteCode ?? string.Empty,
                "floor-level" => floor.Level.ToString(CultureInfo.InvariantCulture),
                "zone-code" => zone.ZoneCode,
                "zone-seq" => CodingSequence(segment, zoneSequences[zone.LogicalId]),
                "aisle-code" => aisle?.AisleCode ?? string.Empty,
                "aisle-seq" => CodingSequence(segment, 1),
                "rack-code" => rack.RackCode,
                "rack-seq" => CodingSequence(segment, rackSequences[rack.LogicalId]),
                "col" => CodingSequence(segment, location.ColumnNo),
                "level" => CodingSequence(segment, location.LevelNo),
                "depth" => CodingSequence(segment, location.DepthNo),
                _ => string.Empty,
            };
            if (segment.Upper)
                value = value.ToUpperInvariant();
            if (segment.Width > 0)
            {
                value = value.PadLeft(
                    segment.Width,
                    string.IsNullOrEmpty(segment.Pad) ? '0' : segment.Pad[0]);
            }
            builder.Append(value);
            builder.Append(segment.Separator);
        }
        return builder.ToString().TrimEnd('-', '_', '.', '/', ' ');
    }

    private static string CodingSequence(
        SpaceLocationCodeSegmentDto segment,
        int sequence)
    {
        try
        {
            return checked(segment.Start + (sequence - 1) * segment.Step)
                .ToString(CultureInfo.InvariantCulture);
        }
        catch (OverflowException)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CodingRuleInvalid,
                422,
                "A coding rule sequence exceeds the supported range.",
                $"Segment {segment.Key} overflowed for sequence {sequence}.",
                "repair-coding-rule");
        }
    }

    private static void ValidateRackArray(SpaceGenerateRackArrayDto payload)
    {
        int total;
        try
        {
            total = checked(payload.Rows * payload.Columns);
        }
        catch (OverflowException)
        {
            throw Invalid(
                "commands.generateRackArray",
                "The rack array dimensions are too large.");
        }
        if (payload.Rows is < 1 or > 100 ||
            payload.Columns is < 1 or > 100 ||
            total is < 2 or > 100)
        {
            throw Invalid(
                "commands.generateRackArray",
                "The rack array must contain between 2 and 100 total racks, including the template rack.");
        }
        if (payload.RowGap < 0 ||
            payload.ColumnGap < 0 ||
            payload.StaggerOffset < 0)
        {
            throw Invalid(
                "commands.generateRackArray",
                "Rack array gaps and stagger offset cannot be negative.");
        }
        if (string.IsNullOrWhiteSpace(payload.CodePrefix) ||
            payload.CodePrefix.Trim().Length > 90)
        {
            throw Invalid(
                "commands.generateRackArray.codePrefix",
                "A code prefix of at most 90 characters is required.");
        }
        if (payload.StartNumber < 0 ||
            payload.CodeDigits is < 1 or > 8)
        {
            throw Invalid(
                "commands.generateRackArray",
                "The code start number must be non-negative and codeDigits must be between 1 and 8.");
        }
    }

    private async Task<ApplySpaceElementCommandBatchResponse?>
        ReadElementCommandReplayAsync(
            Guid commandBatchId,
            string requestHash,
            Review? review,
            CancellationToken cancellationToken)
    {
        var batch = await _context.ElementCommandBatches
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.Id == commandBatchId,
                cancellationToken);
        if (batch is null)
            return null;
        await AuthorizeReplayAsync(batch, review, cancellationToken);
        if (!string.Equals(
                batch.RequestHash,
                requestHash,
                StringComparison.Ordinal))
        {
            throw Conflict(
                SpaceErrorCodes.CommandConflict,
                "The commandBatchId was already used with different input.",
                "create-new-command-batch");
        }
        if (batch.ResponseJson is null)
        {
            throw Conflict(
                SpaceErrorCodes.CommandConflict,
                "The command batch has not reached a replayable state.",
                "reload-floor-scene");
        }
        return Deserialize<ApplySpaceElementCommandBatchResponse>(
                batch.ResponseJson)
            with
        {
            IdempotentReplay = true,
        };
    }

    private static void ValidateCommandTargets(
        IReadOnlyList<SpaceElementCommandDto> commands,
        IReadOnlyDictionary<Guid, SpaceElementRevision> elements,
        IReadOnlyDictionary<Guid, SpaceRackRevision> racks,
        IReadOnlyCollection<SpaceRackLevelRevision> rackLevels,
        IReadOnlyCollection<SpaceLocationRevision> locations,
        bool isCadChangeset)
    {
        foreach (var command in commands)
        {
            if (command.Type == SpaceElementCommandContract.CreateElement)
                continue;
            var isElement = elements.TryGetValue(
                command.TargetLogicalId,
                out var element);
            var rack = isElement
                ? null
                : racks[command.TargetLogicalId];
            var lifecycle = isElement
                ? element!.LifecycleState
                : rack!.LifecycleState;
            var expectedLifecycle =
                command.Type ==
                SpaceElementCommandContract.RestoreLogicalObject
                    ? SpaceLifecycleState.RemoveRequested
                    : SpaceLifecycleState.Active;
            if (lifecycle != expectedLifecycle)
            {
                throw Conflict(
                    SpaceErrorCodes.CommandConflict,
                    $"{command.Type} requires a {expectedLifecycle} target.",
                    "reload-floor-scene");
            }
            if (command.Type ==
                    SpaceElementCommandContract.UpdateProperties &&
                !isElement)
            {
                throw Invalid(
                    "commands.updateProperties",
                    "UpdateProperties can target only a common element.");
            }
            if (isCadChangeset && isElement &&
                element!.IsManualCorrectionLocked)
            {
                throw Conflict(
                    SpaceErrorCodes.CadManualCorrectionLocked,
                    "A CAD changeset cannot replace a locked manual correction.",
                    "keep-manual-correction-or-unlock");
            }
            if (command.Type ==
                    SpaceElementCommandContract.UpdateProperties &&
                command.UpdateProperties!.ManualCorrectionLocked.HasValue)
            {
                if (element!.SourceId is null ||
                    string.IsNullOrWhiteSpace(element.SourceRef))
                {
                    throw Invalid(
                        "commands.updateProperties.manualCorrectionLocked",
                        "Only a source-backed element can lock a manual correction.");
                }
                if (element.IsManualCorrectionLocked ==
                    command.UpdateProperties.ManualCorrectionLocked.Value)
                {
                    throw Conflict(
                        SpaceErrorCodes.CommandConflict,
                        "The manual correction already has the requested lock state.",
                        "reload-floor-scene");
                }
            }
            if (command.Type ==
                    SpaceElementCommandContract.UpdateProperties &&
                element?.ModelAssetId is not null &&
                !string.IsNullOrWhiteSpace(
                    command.UpdateProperties!.ElementType) &&
                !string.Equals(
                    command.UpdateProperties.ElementType.Trim(),
                    element.ElementType,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid(
                    "commands.updateProperties.elementType",
                    "An asset-backed element cannot be retyped.");
            }
            if (command.Type ==
                    SpaceElementCommandContract.GenerateRackArray &&
                isElement)
            {
                throw Invalid(
                    "commands.generateRackArray",
                    "GenerateRackArray requires a rack template.");
            }
            if (command.Type !=
                    SpaceElementCommandContract.GenerateRackArray ||
                rack is null)
            {
                continue;
            }

            var generatedRackCount =
                checked(
                    command.GenerateRackArray!.Rows *
                    command.GenerateRackArray.Columns) - 1;
            var activeLevelCount = rackLevels.Count(candidate =>
                candidate.RackLogicalId == rack.LogicalId &&
                candidate.LifecycleState == SpaceLifecycleState.Active);
            var activeLocationCount = locations.Count(candidate =>
                candidate.RackLogicalId == rack.LogicalId &&
                candidate.LifecycleState == SpaceLifecycleState.Active);
            if (activeLevelCount == 0)
            {
                throw Invalid(
                    "commands.generateRackArray",
                    "The rack template must have at least one active design level.");
            }
            if (generatedRackCount * activeLevelCount > 2_000 ||
                generatedRackCount * activeLocationCount > 5_000)
            {
                throw Invalid(
                    "commands.generateRackArray",
                    "The array would exceed the 2,000-level or 5,000-location command limit.");
            }
        }
    }

    private async Task ValidateRackArrayCodesAsync(
        Guid versionId,
        IReadOnlyList<SpaceElementCommandDto> commands,
        IReadOnlyDictionary<Guid, SpaceRackRevision> racks,
        Review? review,
        CancellationToken cancellationToken)
    {
        var arrayCommands = commands
            .Where(command =>
                command.Type ==
                SpaceElementCommandContract.GenerateRackArray)
            .ToArray();
        if (arrayCommands.Length == 0)
            return;

        var existing = await _context.RackRevisions
            .AsNoTracking()
            .Where(candidate => candidate.ModelVersionId == versionId)
            .Select(candidate => new
            {
                candidate.ZoneLogicalId,
                candidate.RackCode,
            })
            .ToListAsync(cancellationToken);
        var reserved = existing
            .Select(candidate =>
                RackCodeKey(candidate.ZoneLogicalId, candidate.RackCode))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var command in arrayCommands)
        {
            var source = racks[command.TargetLogicalId];
            var payload = command.GenerateRackArray!;
            var generatedCount =
                checked(payload.Rows * payload.Columns) - 1;
            for (var index = 0; index < generatedCount; index++)
            {
                int number;
                try
                {
                    number = checked(payload.StartNumber + index);
                }
                catch (OverflowException)
                {
                    throw Invalid(
                        "commands.generateRackArray.startNumber",
                        "The generated rack code sequence is too large.");
                }
                var code = RackArrayCode(payload, number);
                if (code.Length > 100)
                {
                    throw Invalid(
                        "commands.generateRackArray.codePrefix",
                        "A generated rack code exceeds 100 characters.");
                }
                if (!reserved.Add(
                        RackCodeKey(source.ZoneLogicalId, code)))
                {
                    if (review != null)
                    {
                        review.Conflicts[ArrayRackId(versionId, command.CommandId, index)] = "duplicate-code";
                        continue;
                    }
                    throw Conflict(
                        SpaceErrorCodes.CommandConflict,
                        $"Rack code '{code}' already exists in the target zone.",
                        "change-rack-code-preview");
                }
            }
        }
    }

    private string ApplyElementCommand(
        SpaceElementCommandDto command,
        SpaceElementRevision element,
        List<SpaceElementAttribute> attributes)
    {
        switch (command.Type)
        {
            case SpaceElementCommandContract.UpdateProperties:
                var update = command.UpdateProperties!;
                var updateJson = ApplyElementProperties(
                    element,
                    attributes,
                    update);
                if (update.ManualCorrectionLocked.HasValue)
                {
                    element.SetManualCorrectionLock(
                        update.ManualCorrectionLocked.Value,
                        _execution.ActorId,
                        RequireUtcNow());
                }
                else
                {
                    element.MarkLockedManualCorrectionChanged(
                        _execution.ActorId,
                        RequireUtcNow());
                }
                return updateJson;
            case SpaceElementCommandContract.MoveObject:
                var move = command.MoveObject!;
                element.ConfigurePlacement(
                    move.X,
                    move.Y,
                    move.Z,
                    element.RotationZ,
                    element.Width,
                    element.Height,
                    element.Depth);
                element.MarkLockedManualCorrectionChanged(
                    _execution.ActorId,
                    RequireUtcNow());
                return JsonSerializer.Serialize(move, JsonOptions);
            case SpaceElementCommandContract.RotateObject:
                var rotation = command.RotateObject!;
                element.ConfigurePlacement(
                    element.X,
                    element.Y,
                    element.Z,
                    rotation.RotationZ,
                    element.Width,
                    element.Height,
                    element.Depth);
                element.MarkLockedManualCorrectionChanged(
                    _execution.ActorId,
                    RequireUtcNow());
                return JsonSerializer.Serialize(rotation, JsonOptions);
            case SpaceElementCommandContract.DeleteObject:
                element.ChangeLifecycle(
                    SpaceLifecycleState.RemoveRequested);
                element.MarkLockedManualCorrectionChanged(
                    _execution.ActorId,
                    RequireUtcNow());
                return "{}";
            case SpaceElementCommandContract.RestoreLogicalObject:
                element.ChangeLifecycle(SpaceLifecycleState.Active);
                element.MarkLockedManualCorrectionChanged(
                    _execution.ActorId,
                    RequireUtcNow());
                return "{}";
            default:
                throw new UnreachableException();
        }
    }

    private static string ApplyRackCommand(
        SpaceElementCommandDto command,
        SpaceRackRevision rack,
        IReadOnlyCollection<SpaceRackLevelRevision> rackLevels,
        IReadOnlyCollection<SpaceLocationRevision> locations)
    {
        switch (command.Type)
        {
            case SpaceElementCommandContract.MoveObject:
                var move = command.MoveObject!;
                rack.ConfigureGeometry(
                    move.X,
                    move.Y,
                    move.Z,
                    rack.RotationZ,
                    rack.Width,
                    rack.Depth,
                    rack.Height,
                    rack.TemplateVersionId);
                return JsonSerializer.Serialize(move, JsonOptions);
            case SpaceElementCommandContract.RotateObject:
                var rotation = command.RotateObject!;
                rack.ConfigureGeometry(
                    rack.X,
                    rack.Y,
                    rack.Z,
                    rotation.RotationZ,
                    rack.Width,
                    rack.Depth,
                    rack.Height,
                    rack.TemplateVersionId);
                return JsonSerializer.Serialize(rotation, JsonOptions);
            case SpaceElementCommandContract.DeleteObject:
                ChangeRackLifecycle(
                    rack,
                    rackLevels,
                    locations,
                    SpaceLifecycleState.RemoveRequested);
                return "{}";
            case SpaceElementCommandContract.RestoreLogicalObject:
                ChangeRackLifecycle(
                    rack,
                    rackLevels,
                    locations,
                    SpaceLifecycleState.Active);
                return "{}";
            default:
                throw new UnreachableException();
        }
    }

    private static void ChangeRackLifecycle(
        SpaceRackRevision rack,
        IEnumerable<SpaceRackLevelRevision> rackLevels,
        IEnumerable<SpaceLocationRevision> locations,
        SpaceLifecycleState lifecycle)
    {
        rack.ChangeLifecycle(lifecycle);
        var sourceLifecycle =
            lifecycle == SpaceLifecycleState.RemoveRequested
                ? SpaceLifecycleState.Active
                : SpaceLifecycleState.RemoveRequested;
        foreach (var level in rackLevels.Where(candidate =>
                     candidate.LifecycleState == sourceLifecycle))
        {
            level.ChangeLifecycle(lifecycle);
        }
        foreach (var location in locations.Where(candidate =>
                     candidate.LifecycleState == sourceLifecycle))
        {
            location.ChangeLifecycle(lifecycle);
        }
    }

    private Guid ArrayRackId(Guid version, Guid command, int sequence) =>
        OperationId(Hash(FormattableString.Invariant($"master-array\n{_execution.TenantId:D}\n{version:D}\n{command:D}\n{sequence}")));

    private RackArrayGeneration GenerateRackArray(
        Guid versionId,
        Guid floorLogicalId,
        SpaceRackRevision source,
        IReadOnlyCollection<SpaceRackLevelRevision> sourceLevels,
        IReadOnlyCollection<SpaceLocationRevision> sourceLocations,
        SpaceGenerateRackArrayDto payload,
        Guid? reviewedCommand)
    {
        var generatedRacks = new List<SpaceRackRevision>();
        var generatedLevels = new List<SpaceRackLevelRevision>();
        var generatedLocations = new List<SpaceLocationRevision>();
        var radians = (double)source.RotationZ * Math.PI / 180d;
        var cosine = Math.Cos(radians);
        var sine = Math.Sin(radians);
        var sequence = 0;
        for (var row = 0; row < payload.Rows; row++)
        {
            for (var column = 0; column < payload.Columns; column++)
            {
                if (row == 0 && column == 0)
                    continue;

                var localX =
                    column * ((long)source.Width + payload.ColumnGap) +
                    (row % 2 == 1 ? payload.StaggerOffset : 0);
                var localY =
                    row * ((long)source.Depth + payload.RowGap);
                var x = checked(
                    source.X +
                    (int)Math.Round(
                        localX * cosine - localY * sine,
                        MidpointRounding.AwayFromZero));
                var y = checked(
                    source.Y +
                    (int)Math.Round(
                        localX * sine + localY * cosine,
                        MidpointRounding.AwayFromZero));
                var rack = SpaceRackRevision.Create(
                    _execution.TenantId,
                    versionId,
                    reviewedCommand is Guid command ? ArrayRackId(versionId, command, sequence) : Guid.NewGuid(),
                    floorLogicalId,
                    source.ZoneLogicalId,
                    RackArrayCode(
                        payload,
                        checked(payload.StartNumber + sequence)),
                    source.AisleLogicalId);
                rack.ConfigureGeometry(
                    x,
                    y,
                    source.Z,
                    source.RotationZ,
                    source.Width,
                    source.Depth,
                    source.Height,
                    source.TemplateVersionId);
                generatedRacks.Add(rack);
                _context.RackRevisions.Add(rack);

                foreach (var sourceLevel in sourceLevels.Where(level =>
                             level.LifecycleState ==
                             SpaceLifecycleState.Active))
                {
                    var level = SpaceRackLevelRevision.Create(
                        _execution.TenantId,
                        versionId,
                        reviewedCommand == null ? Guid.NewGuid() :
                            WarehouseDeterministicIdentity.CreateRackLevelLogicalId(rack.LogicalId, sourceLevel.LevelNo),
                        rack.LogicalId,
                        sourceLevel.LevelNo,
                        sourceLevel.BottomZ,
                        sourceLevel.ClearHeight,
                        sourceLevel.BinCount,
                        sourceLevel.DepthCount,
                        sourceLevel.CellWidth,
                        sourceLevel.CellDepth,
                        sourceLevel.MaxLoad,
                        sourceLevel.BeamHeight);
                    generatedLevels.Add(level);
                    _context.RackLevelRevisions.Add(level);
                }
                foreach (var sourceLocation in sourceLocations.Where(
                             location =>
                                 location.LifecycleState ==
                                 SpaceLifecycleState.Active))
                {
                    var location = SpaceLocationRevision.Create(
                        _execution.TenantId,
                        versionId,
                        reviewedCommand == null ? Guid.NewGuid() : WarehouseDeterministicIdentity.CreateLocationLogicalId(
                            rack.LogicalId, sourceLocation.LevelNo, sourceLocation.ColumnNo, sourceLocation.DepthNo),
                        floorLogicalId,
                        rack.LogicalId,
                        locationCode: null,
                        sourceLocation.ColumnNo,
                        sourceLocation.LevelNo,
                        sourceLocation.DepthNo,
                        sourceLocation.Width,
                        sourceLocation.Height,
                        sourceLocation.Depth,
                        sourceLocation.MaxLoad,
                        SpaceLocationCodeOrigin.Generated,
                        SpaceExternalBindingState.Unbound);
                    generatedLocations.Add(location);
                    _context.LocationRevisions.Add(location);
                }
                sequence++;
            }
        }
        return new RackArrayGeneration(
            generatedRacks,
            generatedLevels,
            generatedLocations);
    }

    private static string RackArrayCode(
        SpaceGenerateRackArrayDto payload,
        int number) =>
        $"{payload.CodePrefix.Trim()}" +
        number.ToString(
            $"D{payload.CodeDigits}",
            CultureInfo.InvariantCulture);

    private static string RackCodeKey(Guid zoneLogicalId, string rackCode) =>
        $"{zoneLogicalId:D}\u001f{rackCode}";

    private sealed record RackArrayGeneration(
        IReadOnlyList<SpaceRackRevision> Racks,
        IReadOnlyList<SpaceRackLevelRevision> Levels,
        IReadOnlyList<SpaceLocationRevision> Locations);

    private string ApplyElementProperties(
        SpaceElementRevision element,
        List<SpaceElementAttribute> attributes,
        SpaceUpdateElementPropertiesDto payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.ElementType) &&
            !string.Equals(
                payload.ElementType.Trim(),
                element.ElementType,
                StringComparison.OrdinalIgnoreCase))
        {
            element.Retype(payload.ElementType);
        }
        element.UpdateGeometry(payload.GeometryJson);
        element.ConfigurePlacement(
            payload.X,
            payload.Y,
            payload.Z,
            payload.RotationZ,
            payload.Width,
            payload.Height,
            payload.Depth);
        element.ConfigureBusinessLink(
            payload.BusinessCode,
            payload.LinkedEntityType,
            payload.LinkedLogicalId);

        ApplyElementAttributes(element, attributes, payload.Attributes);
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static void ValidateOptionalElementType(string? elementType)
    {
        if (elementType is null)
            return;
        var normalized = elementType.Trim();
        if (normalized.Length == 0 ||
            !SpaceElementTypes.Supported.Contains(
                normalized,
                StringComparer.OrdinalIgnoreCase))
        {
            throw Invalid(
                "commands.updateProperties.elementType",
                "A supported Space element type is required when retyping an element.");
        }
    }

    private async Task<bool> LogicalIdsExistAsync(
        Guid versionId,
        Guid[] logicalIds,
        CancellationToken cancellationToken)
    {
        if (logicalIds.Length == 0)
            return false;
        return await _context.FloorRevisions.AnyAsync(item =>
                   item.ModelVersionId == versionId &&
                   logicalIds.Contains(item.LogicalId), cancellationToken) ||
               await _context.ZoneRevisions.AnyAsync(item =>
                   item.ModelVersionId == versionId &&
                   logicalIds.Contains(item.LogicalId), cancellationToken) ||
               await _context.AisleRevisions.AnyAsync(item =>
                   item.ModelVersionId == versionId &&
                   logicalIds.Contains(item.LogicalId), cancellationToken) ||
               await _context.RackRevisions.AnyAsync(item =>
                   item.ModelVersionId == versionId &&
                   logicalIds.Contains(item.LogicalId), cancellationToken) ||
               await _context.RackLevelRevisions.AnyAsync(item =>
                   item.ModelVersionId == versionId &&
                   logicalIds.Contains(item.LogicalId), cancellationToken) ||
               await _context.LocationRevisions.AnyAsync(item =>
                   item.ModelVersionId == versionId &&
                   logicalIds.Contains(item.LogicalId), cancellationToken) ||
               await _context.ElementRevisions.AnyAsync(item =>
                   item.ModelVersionId == versionId &&
                   logicalIds.Contains(item.LogicalId), cancellationToken);
    }

    private void ApplyElementAttributes(
        SpaceElementRevision element,
        List<SpaceElementAttribute> attributes,
        IReadOnlyList<SpaceElementAttributeWriteDto> requestedAttributes)
    {
        var existing = attributes.ToDictionary(
            AttributeKey,
            StringComparer.OrdinalIgnoreCase);
        var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var requested in requestedAttributes)
        {
            if (requested is null)
            {
                throw new ArgumentException(
                    "Attribute entries cannot be null.",
                    nameof(requestedAttributes));
            }
            var candidate = SpaceElementAttribute.Create(
                _execution.TenantId,
                element,
                requested.Namespace,
                requested.Key,
                requested.ValueType,
                requested.Value,
                requested.Unit);
            var key = AttributeKey(candidate);
            if (!retained.Add(key))
            {
                throw new ArgumentException(
                    "Element attribute namespace and key pairs must be unique.",
                    nameof(requestedAttributes));
            }
            if (existing.TryGetValue(key, out var current))
            {
                current.UpdateValue(
                    requested.ValueType,
                    requested.Value,
                    requested.Unit);
                continue;
            }

            attributes.Add(candidate);
            _context.ElementAttributes.Add(candidate);
        }

        foreach (var attribute in attributes.Where(attribute =>
                     !attribute.IsDeleted &&
                     !retained.Contains(AttributeKey(attribute))))
        {
            attribute.Remove();
        }
    }

    private static string ElementAuditJson(
        SpaceElementRevision element,
        IEnumerable<SpaceElementAttribute> attributes) =>
        JsonSerializer.Serialize(
            new
            {
                element.LogicalId,
                element.ElementType,
                element.GeometryJson,
                element.X,
                element.Y,
                element.Z,
                element.RotationZ,
                element.Width,
                element.Height,
                element.Depth,
                element.BusinessCode,
                element.LinkedEntityType,
                element.LinkedLogicalId,
                element.IsManualCorrectionLocked,
                element.UserCorrectionVersion,
                element.ManualCorrectionUpdatedBy,
                element.ManualCorrectionUpdatedAtUtc,
                LifecycleState = element.LifecycleState.ToString(),
                Attributes = attributes
                    .Where(attribute => !attribute.IsDeleted)
                    .OrderBy(attribute => attribute.Namespace)
                    .ThenBy(attribute => attribute.Key)
                    .Select(attribute => new
                    {
                        attribute.Namespace,
                        attribute.Key,
                        attribute.ValueType,
                        attribute.Value,
                        attribute.Unit,
                    })
                    .ToArray(),
            },
            JsonOptions);

    private static string RackAuditJson(
        SpaceRackRevision rack,
        IEnumerable<SpaceRackLevelRevision> rackLevels,
        IEnumerable<SpaceLocationRevision> locations) =>
        JsonSerializer.Serialize(
            new
            {
                rack.LogicalId,
                rack.FloorLogicalId,
                rack.ZoneLogicalId,
                rack.AisleLogicalId,
                rack.RackCode,
                rack.TemplateVersionId,
                rack.X,
                rack.Y,
                rack.Z,
                rack.RotationZ,
                rack.Width,
                rack.Depth,
                rack.Height,
                LifecycleState = rack.LifecycleState.ToString(),
                Levels = rackLevels
                    .OrderBy(level => level.LevelNo)
                    .Select(level => new
                    {
                        level.LogicalId,
                        level.LevelNo,
                        level.BottomZ,
                        level.ClearHeight,
                        level.BinCount,
                        level.DepthCount,
                        level.CellWidth,
                        level.CellDepth,
                        level.BeamHeight,
                        level.MaxLoad,
                        LifecycleState = level.LifecycleState.ToString(),
                    })
                    .ToArray(),
                Locations = locations
                    .OrderBy(location => location.LevelNo)
                    .ThenBy(location => location.ColumnNo)
                    .ThenBy(location => location.DepthNo)
                    .Select(location => new
                    {
                        location.LogicalId,
                        location.LocationCode,
                        location.ColumnNo,
                        location.LevelNo,
                        location.DepthNo,
                        location.Width,
                        location.Height,
                        location.Depth,
                        location.MaxLoad,
                        CodeOrigin = location.CodeOrigin.ToString(),
                        ExternalBindingState =
                            location.ExternalBindingState.ToString(),
                        LifecycleState =
                            location.LifecycleState.ToString(),
                    })
                    .ToArray(),
            },
            JsonOptions);

    private static string AttributeKey(SpaceElementAttribute attribute) =>
        $"{attribute.Namespace}\u001f{attribute.Key}";

    private async Task<SpaceModel> FindModelBySiteAsync(
        Guid siteId,
        CancellationToken cancellationToken)
    {
        if (siteId == Guid.Empty)
            throw NotFound(SpaceErrorCodes.ModelNotFound, "Space model");
        return await _context.Models
                   .AsNoTracking()
                   .SingleOrDefaultAsync(
                       model => model.SiteId == siteId,
                       cancellationToken)
               ?? throw NotFound(SpaceErrorCodes.ModelNotFound, "Space model");
    }

    private async Task EnsureActiveEditLeaseAsync(
        Guid versionId,
        Guid floorLogicalId,
        Guid leaseId,
        Guid clientInstanceId,
        CancellationToken cancellationToken)
    {
        var now = await ReadAuthoritativeUtcNowAsync(cancellationToken);
        var lease = await _context.EditLeases
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate =>
                candidate.ModelVersionId == versionId &&
                candidate.FloorLogicalId == floorLogicalId,
                cancellationToken);
        if (lease is null ||
            lease.LeaseId != leaseId ||
            lease.OwnerUserId != _execution.ActorId ||
            lease.ClientInstanceId != clientInstanceId ||
            lease.IsExpired(now))
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.EditLeaseLost,
                409,
                "The edit lease is no longer valid.",
                recoveryAction: "export-recovery-draft-or-reacquire",
                retryable: true);
        }
    }

    private static void ValidateCreateElement(SpaceCreateElementDto payload)
    {
        if (payload.Attributes is null || payload.Attributes.Count > 100)
        {
            throw Invalid(
                "commands.createElement.attributes",
                "At most 100 attributes are allowed.");
        }
        if (payload.ParentLogicalId == Guid.Empty)
        {
            throw Invalid(
                "commands.createElement.parentLogicalId",
                "Parent identity cannot be empty.");
        }
        if (string.IsNullOrWhiteSpace(payload.ElementType) ||
            payload.ElementType.Trim().Length > 64)
        {
            throw Invalid(
                "commands.createElement.elementType",
                "A bounded element type is required.");
        }
        if (payload.Width <= 0 || payload.Height <= 0 || payload.Depth <= 0)
        {
            throw Invalid(
                "commands.createElement",
                "Positive element dimensions are required.");
        }
        if (payload.SourceRef is not null &&
            (string.IsNullOrWhiteSpace(payload.SourceRef) ||
             payload.SourceRef.Trim().Length > 500))
        {
            throw Invalid(
                "commands.createElement.sourceRef",
                "Source reference is invalid.");
        }
        if (payload.SourceId == Guid.Empty ||
            payload.SourceId.HasValue != (payload.SourceRef is not null))
        {
            throw Invalid(
                "commands.createElement.sourceId",
                "Source identity and source reference must be supplied together.");
        }
        if (payload.LinkedLogicalId == Guid.Empty ||
            payload.LinkedLogicalId.HasValue !=
            !string.IsNullOrWhiteSpace(payload.LinkedEntityType))
        {
            throw Invalid(
                "commands.createElement.linkedLogicalId",
                "Linked entity type and logical identity must be supplied together.");
        }
        if (payload.LinkedEntityType?.Trim().Length > 100)
        {
            throw Invalid(
                "commands.createElement.linkedEntityType",
                "Linked entity type cannot exceed 100 characters.");
        }
    }


    private async Task<DateTime> ReadAuthoritativeUtcNowAsync(
        CancellationToken cancellationToken)
    {
        var now = (_context.Database.IsSqlServer() || _context.Database.IsNpgsql())
            ? await DatabaseUtcClock.ReadUtcNowAsync(_context, cancellationToken)
            : RequireUtcNow();
        return now.Kind == DateTimeKind.Utc
            ? now
            : DateTime.SpecifyKind(now, DateTimeKind.Utc);
    }

    private async Task AcquireFloorEditLockAsync(
        Guid versionId,
        Guid floorLogicalId,
        CancellationToken cancellationToken)
    {
        var resource = $"cp6:space:floor-edit:{_execution.TenantId:N}:" +
                       $"{versionId:N}:{floorLogicalId:N}";
        if (!await SpaceResourceLocks.TryAcquireTransactionAsync(
                _context, resource, 15000, cancellationToken))
        {
            throw Conflict(
                SpaceErrorCodes.CommandConflict,
                "The floor edit session is busy.",
                "retry-command-batch");
        }
    }

    private async Task AcquireVersionFloorInitializationLockAsync(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var resource = $"cp6:space:version-floor-init:{_execution.TenantId:N}:" +
                       $"{versionId:N}";
        if (!await SpaceResourceLocks.TryAcquireTransactionAsync(
                _context, resource, 15000, cancellationToken))
        {
            throw Conflict(
                SpaceErrorCodes.ConcurrencyConflict,
                "The version floor initialization session is busy.",
                "retry-floor-creation");
        }
    }

    private async Task<SpaceModel> FindModelByVersionAsync(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        if (versionId == Guid.Empty)
            throw NotFound(SpaceErrorCodes.VersionNotFound, "Space version");
        return await (
                   from version in _context.Versions.AsNoTracking()
                   join model in _context.Models.AsNoTracking()
                       on version.ModelId equals model.Id
                   where version.Id == versionId
                   select model)
               .SingleOrDefaultAsync(cancellationToken)
               ?? throw NotFound(SpaceErrorCodes.VersionNotFound, "Space version");
    }

    private async Task<Guid?> ResolveJobSiteAsync(
        SpaceJob job,
        CancellationToken cancellationToken)
    {
        if (job.SubjectType == SpaceJobSubjectType.ModelVersion)
        {
            return await (
                    from version in _context.Versions.AsNoTracking()
                    join model in _context.Models.AsNoTracking()
                        on version.ModelId equals model.Id
                    where version.Id == job.SubjectId
                    select (Guid?)model.SiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }
        if (job.SubjectType == SpaceJobSubjectType.ModelSource)
        {
            return await (
                    from source in _context.Sources.AsNoTracking()
                    join version in _context.Versions.AsNoTracking()
                        on source.ModelVersionId equals version.Id
                    join model in _context.Models.AsNoTracking()
                        on version.ModelId equals model.Id
                    where source.Id == job.SubjectId
                    select (Guid?)model.SiteId)
                .SingleOrDefaultAsync(cancellationToken);
        }
        if (job.SubjectType == SpaceJobSubjectType.File)
        {
            return await (
                    from source in _context.Sources.AsNoTracking()
                    join version in _context.Versions.AsNoTracking()
                        on source.ModelVersionId equals version.Id
                    join model in _context.Models.AsNoTracking()
                        on version.ModelId equals model.Id
                    where source.FileId == job.SubjectId
                    orderby source.CreatedAtUtc descending
                    select (Guid?)model.SiteId)
                .FirstOrDefaultAsync(cancellationToken);
        }
        return null;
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
        _access.EnsureSiteAccess(model.SiteId, write: false);
    }

    private void EnsureWritable(SpaceModel model)
    {
        EnsureReadable(model);
        _access.EnsureSiteAccess(model.SiteId, write: true);
    }

    private async Task<CreateSpaceVersionResponse?> ReadVersionReplayAsync(
        string operation,
        string keyHash,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var record = await FindIdempotencyAsync(
            operation,
            keyHash,
            cancellationToken);
        if (record is null)
            return null;
        EnsureMatchingIdempotency(record, requestHash);
        return Deserialize<CreateSpaceVersionResponse>(record.ResponseJson)
            with
        { IdempotentReplay = true };
    }

    private async Task<CreateSpaceSourceResponse?> ReadSourceReplayAsync(
        string operation,
        string keyHash,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var record = await FindIdempotencyAsync(
            operation,
            keyHash,
            cancellationToken);
        if (record is null)
            return null;
        EnsureMatchingIdempotency(record, requestHash);
        return Deserialize<CreateSpaceSourceResponse>(record.ResponseJson)
            with
            { IdempotentReplay = true };
    }

    private async Task<RemoveSpaceSourceResponse?>
        ReadSourceRemovalReplayAsync(
            string operation,
            string keyHash,
            string requestHash,
            CancellationToken cancellationToken)
    {
        var record = await FindIdempotencyAsync(
            operation,
            keyHash,
            cancellationToken);
        if (record is null)
            return null;
        EnsureMatchingIdempotency(record, requestHash);
        return Deserialize<RemoveSpaceSourceResponse>(record.ResponseJson)
            with
            { IdempotentReplay = true };
    }

    private async Task<CreateSpaceFloorResponse?> ReadFloorReplayAsync(
        string operation,
        string keyHash,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var record = await FindIdempotencyAsync(
            operation,
            keyHash,
            cancellationToken);
        if (record is null)
            return null;
        EnsureMatchingIdempotency(record, requestHash);
        return Deserialize<CreateSpaceFloorResponse>(record.ResponseJson)
            with
        { IdempotentReplay = true };
    }

    private async Task<CreateSpaceAssetResponse?> ReadAssetReplayAsync(
        string operation,
        string keyHash,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var record = await FindIdempotencyAsync(
            operation,
            keyHash,
            cancellationToken);
        if (record is null)
            return null;
        EnsureMatchingIdempotency(record, requestHash);
        return Deserialize<CreateSpaceAssetResponse>(record.ResponseJson)
            with
        { IdempotentReplay = true };
    }

    private async Task<CreateTenantSpaceWarehouseTemplateResponse?>
        ReadWarehouseTemplateReplayAsync(
            string operation,
            string keyHash,
            string requestHash,
            CancellationToken cancellationToken)
    {
        var record = await FindIdempotencyAsync(
            operation,
            keyHash,
            cancellationToken);
        if (record is null)
            return null;
        EnsureMatchingIdempotency(record, requestHash);
        return Deserialize<CreateTenantSpaceWarehouseTemplateResponse>(
                record.ResponseJson)
            with
            { IdempotentReplay = true };
    }

    private Task<SpaceIdempotencyRecord?> FindIdempotencyAsync(
        string operation,
        string keyHash,
        CancellationToken cancellationToken) =>
        _context.IdempotencyRecords
            .AsNoTracking()
            .SingleOrDefaultAsync(
                record =>
                    record.PrincipalId == _execution.ActorId &&
                    record.Operation == operation &&
                    record.IdempotencyKeyHash == keyHash,
                cancellationToken);

    private void EnsureMatchingIdempotency(
        SpaceIdempotencyRecord record,
        string requestHash)
    {
        if (!string.Equals(
                record.RequestHash,
                requestHash,
                StringComparison.Ordinal))
        {
            throw Conflict(
                SpaceErrorCodes.IdempotencyConflict,
                "The Idempotency-Key was already used with different input.",
                "use-new-idempotency-key");
        }
        if (record.ReplayUntilUtc < RequireUtcNow())
        {
            throw Conflict(
                SpaceErrorCodes.IdempotencyConflict,
                "The Idempotency-Key replay window has expired.",
                "use-new-idempotency-key");
        }
    }

    private async Task<CreateSpaceVersionResponse> StoreVersionResultAsync(
        string operation,
        string keyHash,
        string requestHash,
        CreateSpaceVersionResponse response,
        CancellationToken cancellationToken)
    {
        await using var transaction = _context.Database.IsNpgsql() ? await BeginModelEditAsync(cancellationToken) : null;
        _context.IdempotencyRecords.Add(
            NewIdempotencyRecord(
                operation,
                keyHash,
                requestHash,
                JsonSerializer.Serialize(
                    response with { IdempotentReplay = false },
                    JsonOptions),
                HttpAccepted));
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await CommitModelEditAsync(transaction, cancellationToken);
            return response;
        }
        catch (DbUpdateException)
        {
            if (transaction is not null)
                await transaction.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            var replay = await ReadVersionReplayAsync(
                operation,
                keyHash,
                requestHash,
                cancellationToken);
            if (replay is not null)
                return replay;
            throw;
        }
    }

    private SpaceIdempotencyRecord NewIdempotencyRecord(
        string operation,
        string keyHash,
        string requestHash,
        string responseJson,
        int httpStatusCode)
    {
        var now = RequireUtcNow();
        return SpaceIdempotencyRecord.Create(
            _execution.TenantId,
            _execution.ActorId,
            operation,
            keyHash,
            requestHash,
            responseJson,
            httpStatusCode,
            now.AddHours(24),
            now.AddDays(90));
    }

    private string IdempotencyKeyHash(
        string operation,
        string idempotencyKey)
    {
        var normalized = idempotencyKey?.Trim();
        if (string.IsNullOrWhiteSpace(normalized) ||
            Encoding.UTF8.GetByteCount(normalized) > 128 ||
            normalized.Any(char.IsControl))
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.IdempotencyKeyRequired,
                400,
                "A valid Idempotency-Key is required.",
                "Use 1 to 128 UTF-8 bytes without control characters.",
                "supply-idempotency-key");
        }
        return Hash(
            $"{_execution.TenantId:D}\n{operation}\n{normalized}");
    }

    private int ReadOffset(
        string? cursor,
        string resource,
        string filterHash)
    {
        if (string.IsNullOrWhiteSpace(cursor))
            return 0;
        var state = _cursorCodec.Decode(cursor, resource, filterHash);
        if (state.Offset < 0)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.CursorInvalid,
                400,
                "The cursor is invalid.",
                recoveryAction: "restart-pagination");
        }
        return state.Offset;
    }

    private SpacePage<TDto> Page<TEntity, TDto>(
        IReadOnlyList<TEntity> rows,
        int limit,
        int offset,
        string resource,
        string filterHash,
        Func<TEntity, TDto> map)
    {
        var hasMore = rows.Count > limit;
        var items = rows.Take(limit).Select(map).ToArray();
        var next = hasMore
            ? _cursorCodec.Encode(
                new SpaceCursorState(
                    resource,
                    filterHash,
                    checked(offset + limit)))
            : null;
        return new SpacePage<TDto>(items, next);
    }

    private static SpaceSceneRevisionDto ToSceneRevision(
        SpaceRevisionEntity revision) =>
        new(
            revision.Id,
            revision.LogicalId,
            revision.SourceId,
            revision.SourceRef,
            revision.LifecycleState.ToString(),
            RowVersion(revision.RowVersion));

    private static SpaceSceneFloorDto ToSceneDto(
        SpaceFloorRevision floor) =>
        new(
            ToSceneRevision(floor),
            floor.SiteLogicalId,
            floor.Level,
            floor.FloorCode,
            floor.Name,
            floor.Elevation,
            floor.Height,
            floor.BoundaryJson,
            floor.CoordinateSystem,
            floor.UnderlaySourceId,
            floor.UnderlayCalibrationId,
            floor.UnderlayScale,
            floor.UnderlayOffsetX,
            floor.UnderlayOffsetY,
            floor.UnderlayRotationZ,
            floor.Revision);

    private static SpaceSceneZoneDto ToSceneDto(
        SpaceZoneRevision zone) =>
        new(
            ToSceneRevision(zone),
            zone.FloorLogicalId,
            zone.ZoneCode,
            zone.Name,
            zone.ZoneType,
            zone.PolygonJson,
            zone.Color,
            zone.CapabilityFlags);

    private static SpaceSceneAisleDto ToSceneDto(
        SpaceAisleRevision aisle) =>
        new(
            ToSceneRevision(aisle),
            aisle.ZoneLogicalId,
            aisle.AisleCode,
            aisle.Name,
            aisle.PolygonJson,
            aisle.CenterlineJson,
            aisle.Direction);

    private static SpaceSceneRackDto ToSceneDto(
        SpaceRackRevision rack) =>
        new(
            ToSceneRevision(rack),
            rack.FloorLogicalId,
            rack.ZoneLogicalId,
            rack.AisleLogicalId,
            rack.RackCode,
            rack.Name,
            rack.RackType,
            rack.TemplateVersionId,
            rack.X,
            rack.Y,
            rack.Z,
            rack.RotationZ,
            rack.Width,
            rack.Depth,
            rack.Height);

    private static SpaceSceneRackLevelDto ToSceneDto(
        SpaceRackLevelRevision level) =>
        new(
            ToSceneRevision(level),
            level.RackLogicalId,
            level.LevelNo,
            level.BottomZ,
            level.ClearHeight,
            level.BinCount,
            level.DepthCount,
            level.CellWidth,
            level.CellDepth,
            level.BeamHeight,
            level.MaxLoad);

    private static SpaceSceneLocationDto ToSceneDto(
        SpaceLocationRevision location) =>
        new(
            ToSceneRevision(location),
            location.FloorLogicalId,
            location.RackLogicalId,
            location.LocationCode,
            location.ColumnNo,
            location.LevelNo,
            location.DepthNo,
            location.Width,
            location.Height,
            location.Depth,
            location.MaxLoad,
            location.CodeOrigin.ToString(),
            location.ExternalBindingState.ToString(),
            location.LocationType);

    private static SpaceSceneLocationExternalBindingDto ToSceneDto(
        SpaceLocationExternalBinding binding) =>
        new(
            binding.Id,
            binding.LocationLogicalId,
            binding.AdapterId,
            binding.WarehouseCode,
            binding.ExternalLocationId,
            binding.BindingMode.ToString(),
            binding.SourceId,
            binding.SourceRef);

    private static SpaceSceneDesignAttributeDto ToSceneDto(
        SpaceDesignAttribute attribute) =>
        new(
            attribute.Id,
            attribute.ObjectType,
            attribute.ObjectLogicalId,
            attribute.Namespace,
            attribute.Key,
            attribute.Value,
            attribute.Unit,
            attribute.SourceId,
            attribute.SourceRef);

    private static SpaceSceneElementDto ToSceneDto(
        SpaceElementRevision element) =>
        new(
            ToSceneRevision(element),
            element.FloorLogicalId,
            element.ParentLogicalId,
            element.ElementType,
            element.GeometryJson,
            element.ModelAssetId,
            element.ModelAssetScope?.ToString(),
            element.X,
            element.Y,
            element.Z,
            element.RotationZ,
            element.Width,
            element.Height,
            element.Depth,
            element.BusinessCode,
            element.LinkedEntityType,
            element.LinkedLogicalId,
            element.IsManualCorrectionLocked,
            element.UserCorrectionVersion,
            element.ManualCorrectionUpdatedBy,
            element.ManualCorrectionUpdatedAtUtc);

    private static SpaceAssetDto ToDto(
        SpaceAsset asset,
        SpaceAssetVersion latestVersion) =>
        new(
            asset.Id,
            asset.Scope.ToString(),
            asset.AssetCode,
            asset.Name,
            asset.Category,
            asset.Description,
            asset.Status.ToString(),
            new SpaceAssetVersionDto(
                latestVersion.Id,
                latestVersion.VersionNo,
                latestVersion.Format.ToString(),
                latestVersion.ParameterSchemaJson,
                latestVersion.PreviewRef,
                latestVersion.RenderArtifactRef,
                latestVersion.ContentHash,
                latestVersion.Status.ToString(),
                RowVersion(latestVersion.RowVersion)),
            RowVersion(asset.RowVersion));

    private static SpaceWarehouseTemplateDto ToDto(
        SpaceWarehouseTemplate template,
        SpaceWarehouseTemplateVersion latestVersion) =>
        new(
            template.Id,
            "Tenant",
            template.TemplateCode,
            template.Name,
            template.Description,
            "Active",
            new SpaceWarehouseTemplateVersionDto(
                latestVersion.Id,
                latestVersion.VersionNo,
                latestVersion.SchemaVersion,
                latestVersion.ContentHash,
                new SpaceWarehouseTemplateCountsDto(
                    latestVersion.FloorCount,
                    latestVersion.ZoneCount,
                    latestVersion.AisleCount,
                    latestVersion.RackCount,
                    latestVersion.LocationCount),
                "Ready"));

    private static SpaceSceneElementAttributeDto ToSceneDto(
        SpaceElementAttribute attribute) =>
        new(
            attribute.Id,
            attribute.ElementRevisionId,
            attribute.Namespace,
            attribute.Key,
            attribute.ValueType,
            attribute.Value,
            attribute.Unit);

    private static SpaceModelDto ToDto(SpaceModel model) =>
        new(
            model.Id,
            model.SiteId,
            model.Mode.ToString(),
            model.CutoverState.ToString(),
            model.ActiveDraftVersionId,
            model.CurrentPublishedVersionId,
            RowVersion(model.RowVersion));

    private static SpaceVersionDto ToDto(
        SpaceModelVersion version,
        Guid siteId,
        int openBlockingCount) =>
        new(
            version.Id,
            version.ModelId,
            siteId,
            FormatVersionNo(version.VersionNo),
            version.Name,
            version.Status.ToString(),
            version.BasedOnVersionId,
            version.ContentRevision,
            version.ContentHash,
            version.ValidatedHash,
            version.PublishedAtUtc,
            RowVersion(version.RowVersion),
            version.Purpose.ToString(),
            VersionCreationSource(version),
            version.SourceTemplateId,
            version.SourceTemplateVersionId,
            version.SourceTemplateContentHash,
            version.CreatedBy,
            version.CreatedAtUtc,
            version.ModifiedAtUtc ?? version.CreatedAtUtc,
            openBlockingCount);

    private static string VersionCreationSource(SpaceModelVersion version) =>
        version.CreationSource switch
        {
            SpaceVersionCreationSource.Blank =>
                SpaceVersionCreationSources.Blank,
            SpaceVersionCreationSource.PublishedVersion =>
                SpaceVersionCreationSources.PublishedVersion,
            SpaceVersionCreationSource.SystemTemplate =>
                SpaceVersionCreationSources.SystemTemplate,
            SpaceVersionCreationSource.TenantTemplate =>
                SpaceVersionCreationSources.TenantTemplate,
            _ => throw new InvalidDataException(
                "The Space version creation source is unsupported."),
        };

    private async Task<IReadOnlyList<SpaceSourceRemovalReferenceDto>>
        GetSourceRemovalReferencesAsync(
            SpaceModelVersion version,
            SpaceModelSource source,
            CancellationToken cancellationToken)
    {
        var tenantId = _execution.TenantId;
        var versionId = version.Id;
        var sourceId = source.Id;
        var sourceIdentity = sourceId.ToString("D");
        var references = new List<SpaceSourceRemovalReferenceDto>();

        void Add(string code, int count, bool blocksRemoval)
        {
            if (count > 0)
            {
                references.Add(
                    new SpaceSourceRemovalReferenceDto(
                        code,
                        count,
                        blocksRemoval));
            }
        }

        Add(
            SpaceSourceRemovalReferenceCodes.VersionNotDraft,
            version.Status == SpaceVersionStatus.Draft &&
            version.Purpose == SpaceModelVersionPurpose.Production
                ? 0
                : 1,
            blocksRemoval: true);
        Add(
            SpaceSourceRemovalReferenceCodes.SourceInProgress,
            source.State is SpaceSourceState.Scanning or SpaceSourceState.Parsing
                ? 1
                : 0,
            blocksRemoval: true);

        var jobs = _context.Jobs
            .IgnoreQueryFilters()
            .Where(job =>
                job.TenantId == tenantId &&
                ((job.SubjectType == SpaceJobSubjectType.ModelSource &&
                  job.SubjectId == sourceId) ||
                 (job.PayloadJson != null &&
                  job.PayloadJson.Contains(sourceIdentity))));
        var activeJobs = await jobs.CountAsync(
            job =>
                job.Status == SpaceJobStatus.Queued ||
                job.Status == SpaceJobStatus.Running,
            cancellationToken);
        var allJobs = await jobs.CountAsync(cancellationToken);
        Add(
            SpaceSourceRemovalReferenceCodes.ActiveJobs,
            activeJobs,
            blocksRemoval: true);
        Add(
            SpaceSourceRemovalReferenceCodes.JobAudit,
            allJobs - activeJobs,
            // 匹配原件引用两份原文件，CAD 文件不能只靠 Excel 一侧的制品外键保留。
            blocksRemoval: await jobs.AnyAsync(job => job.JobType == SpaceJobType.ExcelCadMatch &&
                job.Status == SpaceJobStatus.Succeeded, cancellationToken));

        Add(
            SpaceSourceRemovalReferenceCodes.Artifacts,
            await _context.Artifacts.IgnoreQueryFilters().CountAsync(
                artifact =>
                    artifact.TenantId == tenantId &&
                    artifact.ModelVersionId == versionId &&
                    artifact.SourceId == sourceId,
                cancellationToken),
            blocksRemoval: false);
        Add(
            SpaceSourceRemovalReferenceCodes.Issues,
            await _context.Issues.IgnoreQueryFilters().CountAsync(
                issue =>
                    issue.TenantId == tenantId &&
                    issue.ModelVersionId == versionId &&
                    issue.SourceId == sourceId,
                cancellationToken),
            blocksRemoval: false);
        Add(
            SpaceSourceRemovalReferenceCodes.CadPreparations,
            await _context.CadParsePreparations.IgnoreQueryFilters().CountAsync(
                preparation =>
                    preparation.TenantId == tenantId &&
                    preparation.ModelVersionId == versionId &&
                    preparation.SourceId == sourceId,
                cancellationToken),
            blocksRemoval: false);

        var generationRuns = _context.GenerationRuns
            .IgnoreQueryFilters()
            .Where(run =>
                run.TenantId == tenantId &&
                run.ModelVersionId == versionId &&
                run.SourceId == sourceId);
        var activeGenerationRuns = await generationRuns.CountAsync(
            run => run.IsCurrent,
            cancellationToken);
        var allGenerationRuns = await generationRuns.CountAsync(
            cancellationToken);
        Add(
            SpaceSourceRemovalReferenceCodes.ActiveGenerationRuns,
            activeGenerationRuns,
            blocksRemoval: true);
        Add(
            SpaceSourceRemovalReferenceCodes.GenerationAudit,
            allGenerationRuns - activeGenerationRuns,
            blocksRemoval: false);

        var underlayReferences = await _context.FloorRevisions.CountAsync(
            floor =>
                floor.ModelVersionId == versionId &&
                floor.UnderlaySourceId == sourceId,
            cancellationToken);
        Add(
            SpaceSourceRemovalReferenceCodes.Underlays,
            underlayReferences,
            blocksRemoval: true);
        var calibrationAudit = await _context.UnderlayCalibrations
            .IgnoreQueryFilters()
            .CountAsync(
                calibration =>
                    calibration.TenantId == tenantId &&
                    calibration.ModelVersionId == versionId &&
                    calibration.SourceId == sourceId,
                cancellationToken);
        Add(
            SpaceSourceRemovalReferenceCodes.Underlays,
            calibrationAudit,
            blocksRemoval: false);

        var designRevisionReferences =
            await _context.FloorRevisions.CountAsync(
                revision =>
                    revision.ModelVersionId == versionId &&
                    revision.SourceId == sourceId,
                cancellationToken) +
            await _context.ZoneRevisions.CountAsync(
                revision =>
                    revision.ModelVersionId == versionId &&
                    revision.SourceId == sourceId,
                cancellationToken) +
            await _context.AisleRevisions.CountAsync(
                revision =>
                    revision.ModelVersionId == versionId &&
                    revision.SourceId == sourceId,
                cancellationToken) +
            await _context.RackRevisions.CountAsync(
                revision =>
                    revision.ModelVersionId == versionId &&
                    revision.SourceId == sourceId,
                cancellationToken) +
            await _context.RackLevelRevisions.CountAsync(
                revision =>
                    revision.ModelVersionId == versionId &&
                    revision.SourceId == sourceId,
                cancellationToken) +
            await _context.LocationRevisions.CountAsync(
                revision =>
                    revision.ModelVersionId == versionId &&
                    revision.SourceId == sourceId,
                cancellationToken) +
            await _context.ElementRevisions.CountAsync(
                revision =>
                    revision.ModelVersionId == versionId &&
                    revision.SourceId == sourceId,
                cancellationToken);
        Add(
            SpaceSourceRemovalReferenceCodes.DesignRevisions,
            designRevisionReferences,
            blocksRemoval: true);

        var designMetadataReferences =
            await _context.LocationExternalBindings.CountAsync(
                binding =>
                    binding.ModelVersionId == versionId &&
                    binding.SourceId == sourceId,
                cancellationToken) +
            await _context.DesignAttributes.CountAsync(
                attribute =>
                    attribute.ModelVersionId == versionId &&
                    attribute.SourceId == sourceId,
                cancellationToken);
        Add(
            SpaceSourceRemovalReferenceCodes.DesignMetadata,
            designMetadataReferences,
            blocksRemoval: true);
        Add(
            SpaceSourceRemovalReferenceCodes.ImportAudit,
            source.ImportedCommandBatchId.HasValue ? 1 : 0,
            blocksRemoval: false);

        return references;
    }

    private static SpaceSourceRemovalPreviewDto SourceRemovalPreview(
        SpaceModelVersion version,
        SpaceModelSource source,
        IReadOnlyList<SpaceSourceRemovalReferenceDto> references) =>
        new(
            source.Id,
            source.FileId,
            source.DisplayName,
            source.SourceType.ToString(),
            source.State.ToString(),
            version.ContentRevision,
            RowVersion(source.RowVersion),
            references.All(reference => !reference.BlocksRemoval),
            PhysicalFileRetained: source.FileId.HasValue,
            references);

    private static SpaceSourceDto ToDto(SpaceModelSource source) =>
        new(
            source.Id,
            source.ModelVersionId,
            source.SourceType.ToString(),
            source.FileId,
            source.DisplayName,
            source.Sha256,
            source.State.ToString(),
            source.ParserVersion,
            source.MappingProfileId,
            source.MappingProfileVersion,
            source.Unit,
            source.ScaleToMillimeters,
            RowVersion(source.RowVersion));

    private static SpaceIssueDto ToDto(SpaceModelIssue issue) =>
        new(
            issue.Id,
            issue.ModelVersionId,
            issue.SourceId,
            issue.JobId,
            issue.Severity.ToString(),
            issue.Code,
            issue.SourceRef,
            issue.TargetLogicalId,
            issue.MessageArgsJson,
            issue.SuggestedActionCode,
            issue.Status.ToString(),
            issue.ResolutionCommandBatchId,
            issue.AcknowledgedBy,
            issue.AcknowledgedAtUtc,
            issue.AcknowledgementReason,
            issue.CreatedAtUtc);

    private void EnsureExecutionContext()
    {
        if (_execution.TenantId == Guid.Empty ||
            _execution.ActorId == Guid.Empty ||
            _execution.TenantId != _context.CurrentTenantId)
        {
            throw new SpaceProblemException(
                SpaceErrorCodes.TenantScopeDenied,
                403,
                "The Space tenant scope was denied.",
                recoveryAction: "reauthenticate");
        }
    }

    private void EnsureInternalEditor()
    {
        if (!_execution.IsExternal)
            return;
        throw new SpaceProblemException(
            SpaceErrorCodes.ExternalSubjectDenied,
            403,
            "External principals cannot access Draft design APIs.",
            recoveryAction: "use-internal-space-editor");
    }

    private static int NormalizeLimit(int limit)
    {
        if (limit == 0)
            return DefaultPageSize;
        if (limit is < 1 or > MaxPageSize)
        {
            throw Invalid(
                "limit",
                $"limit must be between 1 and {MaxPageSize}.");
        }
        return limit;
    }

    private static TEnum? ParseOptionalEnum<TEnum>(
        string? value,
        string field)
        where TEnum : struct, Enum =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : ParseRequiredEnum<TEnum>(value, field);

    private static TEnum ParseRequiredEnum<TEnum>(
        string? value,
        string field)
        where TEnum : struct, Enum
    {
        if (!Enum.TryParse<TEnum>(value?.Trim(), ignoreCase: true, out var parsed) ||
            !Enum.IsDefined(parsed))
        {
            throw Invalid(field, $"'{value}' is not a supported {field}.");
        }
        return parsed;
    }

    private static string RequireText(
        string? value,
        int maxLength,
        string field)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrWhiteSpace(normalized) ||
            normalized.Length > maxLength)
        {
            throw Invalid(
                field,
                $"{field} is required and cannot exceed {maxLength} characters.");
        }
        return normalized;
    }

    private DateTime RequireUtcNow()
    {
        var now = _clock.UtcNow;
        if (now.Kind != DateTimeKind.Utc)
            throw new InvalidOperationException("The Space clock must return UTC.");
        return now;
    }

    private static string Normalize(string? value) =>
        value?.Trim().ToLowerInvariant() ?? string.Empty;

    private static string Hash(string value) =>
        Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();

    private static bool IsSha256(string value) =>
        value.Length == 64 &&
        value.All(character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static Guid OperationId(string keyHash)
    {
        var bytes = Convert.FromHexString(keyHash)[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions)
        ?? throw new InvalidOperationException(
            "The persisted Space idempotency response is invalid.");

    private static string FormatVersionNo(long versionNo) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"V{versionNo:000000}");

    private static byte[] ParseSourceRowVersion(string? value)
    {
        try
        {
            var parsed = Convert.FromBase64String(value?.Trim() ?? string.Empty);
            if (parsed.Length != 8)
                throw new FormatException();
            return parsed;
        }
        catch (FormatException)
        {
            throw Invalid(
                "expectedSourceRowVersion",
                "A valid SQL row-version token is required.");
        }
    }

    private static string RowVersion(byte[] rowVersion) =>
        Convert.ToBase64String(rowVersion ?? []);

    private static SpaceWarehouseTemplateRackPlanDto BuildDraftTemplateRackPlan(
        SpaceRackRevision rack,
        IReadOnlyDictionary<Guid, SpaceRackLevelRevision[]> levelsByRack)
    {
        if (!rack.AisleLogicalId.HasValue ||
            !levelsByRack.TryGetValue(rack.LogicalId, out var levels) ||
            levels.Length == 0)
        {
            throw new InvalidDataException(
                $"Rack {rack.RackCode} requires an aisle and at least one active level.");
        }
        if (rack.Width <= 0 || rack.Depth <= 0 || rack.Height <= 0 ||
            rack.Width % levels[0].BinCount != 0 ||
            rack.Depth % levels[0].DepthCount != 0 ||
            rack.Height % levels.Length != 0)
        {
            throw new InvalidDataException(
                $"Rack {rack.RackCode} dimensions cannot form a reusable regular grid.");
        }

        var levelHeight = rack.Height / levels.Length;
        var cellWidth = rack.Width / levels[0].BinCount;
        var cellDepth = rack.Depth / levels[0].DepthCount;
        for (var index = 0; index < levels.Length; index++)
        {
            var level = levels[index];
            if (level.LevelNo != index + 1 ||
                level.BottomZ != index * levelHeight ||
                level.BeamHeight != 100 ||
                level.ClearHeight != levelHeight - 100 ||
                level.BinCount != levels[0].BinCount ||
                level.DepthCount != levels[0].DepthCount ||
                level.CellWidth != cellWidth ||
                level.CellDepth != cellDepth)
            {
                throw new InvalidDataException(
                    $"Rack {rack.RackCode} levels are not a regular template grid.");
            }
        }

        return new SpaceWarehouseTemplateRackPlanDto(
            TemplateObjectKey("rack", rack.LogicalId),
            TemplateObjectKey("floor", rack.FloorLogicalId),
            TemplateObjectKey("zone", rack.ZoneLogicalId),
            TemplateObjectKey("aisle", rack.AisleLogicalId.Value),
            rack.RackCode,
            rack.X,
            rack.Y,
            rack.Z,
            rack.RotationZ,
            rack.Width,
            rack.Depth,
            rack.Height,
            levels[0].BinCount,
            levels.Length,
            levels[0].DepthCount);
    }

    private static RectangularBounds ReadRectangularBounds(
        string json,
        string label)
    {
        var points = ReadIntegerPoints(json, label);
        if (points.Length != 4 || points.Distinct().Count() != 4)
            throw new InvalidDataException($"{label} must contain four unique points.");
        var minX = points.Min(point => point.X);
        var minY = points.Min(point => point.Y);
        var maxX = points.Max(point => point.X);
        var maxY = points.Max(point => point.Y);
        if (minX >= maxX || minY >= maxY)
            throw new InvalidDataException($"{label} has no positive area.");
        var corners = new HashSet<(int X, int Y)>
        {
            (minX, minY),
            (maxX, minY),
            (maxX, maxY),
            (minX, maxY),
        };
        if (points.Any(point => !corners.Contains(point)))
            throw new InvalidDataException($"{label} must be an axis-aligned rectangle.");
        return new RectangularBounds(minX, minY, maxX, maxY);
    }

    private static CenterlineBounds ReadCenterline(string json, string label)
    {
        var points = ReadIntegerPoints(json, label);
        if (points.Length != 2 || points[0] == points[1])
            throw new InvalidDataException($"{label} must contain two distinct points.");
        return new CenterlineBounds(
            points[0].X,
            points[0].Y,
            points[1].X,
            points[1].Y);
    }

    private static (int X, int Y)[] ReadIntegerPoints(string json, string label)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("points", out var points) ||
                points.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"{label} does not contain a points array.");
            }
            return points.EnumerateArray().Select(point =>
            {
                if (point.ValueKind != JsonValueKind.Array ||
                    point.GetArrayLength() != 2 ||
                    !point[0].TryGetInt32(out var x) ||
                    !point[1].TryGetInt32(out var y))
                {
                    throw new InvalidDataException(
                        $"{label} points must use two integer millimeter coordinates.");
                }
                return (x, y);
            }).ToArray();
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"{label} is not valid JSON.", exception);
        }
    }

    private static string TemplateObjectKey(string kind, Guid logicalId) =>
        $"{kind}:{logicalId:N}";

    private static string TemplateZoneType(short zoneType) => zoneType switch
    {
        1 => "Receiving",
        2 => "Storage",
        3 => "Shipping",
        4 => "Picking",
        5 => "Packing",
        0 => "Other",
        _ => throw new InvalidDataException(
            $"Zone type {zoneType} is not supported by warehouse templates."),
    };

    private static SpaceProblemException Invalid(
        string field,
        string detail) =>
        new(
            SpaceErrorCodes.RequestInvalid,
            400,
            "The request is invalid.",
            $"{field}: {detail}",
            "correct-request");

    private static SpaceProblemException NotFound(
        string code,
        string resource) =>
        new(
            code,
            404,
            $"{resource} was not found.",
            recoveryAction: "reload-resource");

    private static SpaceProblemException Conflict(
        string code,
        string detail,
        string recoveryAction) =>
        new(
            code,
            409,
            "The Space request conflicts with current state.",
            detail,
            recoveryAction);

    private sealed record ResolvedWarehouseTemplate(
        SpaceWarehouseTemplateDto Template,
        SpaceWarehouseTemplateInstantiationPreviewDto Preview);

    private sealed record DraftWarehouseTemplatePlan(
        SpaceDraftWarehouseTemplatePreviewDto Preview,
        IReadOnlyList<SpaceWarehouseTemplateFloorPlanDto> Floors,
        IReadOnlyList<SpaceWarehouseTemplateZonePlanDto> Zones,
        IReadOnlyList<SpaceWarehouseTemplateAislePlanDto> Aisles,
        IReadOnlyList<SpaceWarehouseTemplateRackPlanDto> Racks);

    private sealed record RectangularBounds(
        int MinX,
        int MinY,
        int MaxX,
        int MaxY);

    private sealed record CenterlineBounds(
        int StartX,
        int StartY,
        int EndX,
        int EndY);

    private const int HttpOk = 200;
    private const int HttpCreated = 201;
    private const int HttpAccepted = 202;
}
