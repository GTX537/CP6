using System.ComponentModel.DataAnnotations;

namespace CP6.Space.Contracts;

public sealed record SpacePage<T>(
    IReadOnlyList<T> Items,
    string? NextCursor);

public sealed record SpaceModelDto(
    Guid Id,
    Guid SiteId,
    string Mode,
    string CutoverState,
    Guid? ActiveDraftVersionId,
    Guid? CurrentPublishedVersionId,
    string RowVersion);

public static class SpaceVersionCreationSources
{
    public const string Blank = "Blank";
    public const string PublishedVersion = "PublishedVersion";
    public const string SystemTemplate = "SystemTemplate";
    public const string TenantTemplate = "TenantTemplate";
}

public sealed record SpaceVersionDto(
    Guid Id,
    Guid ModelId,
    Guid SiteId,
    string VersionNo,
    string Name,
    string Status,
    Guid? BasedOnVersionId,
    long ContentRevision,
    string? ContentHash,
    string? ValidatedHash,
    DateTime? PublishedAtUtc,
    string RowVersion,
    string Purpose,
    string CreationSource,
    Guid? SourceTemplateId,
    Guid? SourceTemplateVersionId,
    string? SourceTemplateContentHash,
    Guid? CreatedBy,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    int OpenBlockingCount);

// 旧编辑器的显示依据。槽位与发布指针独立于冻结事实，不代表写许可或外部采纳。
public sealed record SpaceVersionCompatibilityDto(
    [property: Required] Guid VersionId,
    [property: Required] Guid ModelId,
    [property: Required] Guid SiteId,
    [property: Required] string Status,
    [property: Required] long ContentRevision,
    [property: Required] string CreationSource,
    [property: Required] string FreezeState,
    [property: Required] string CompatibilityCode,
    Guid? FrozenBindingId,
    Guid? ActiveDraftVersionId,
    Guid? CurrentPublishedVersionId);

public sealed record SpaceVersionCompatibilityHidden(
    [property: Required] int Code,
    [property: Required] string Message);

public sealed record CreateSpaceVersionRequest(
    string Name,
    Guid? BasedOnVersionId,
    string CreateMode = "PublishedVersion",
    Guid? TemplateId = null,
    Guid? TemplateVersionId = null,
    string? TemplateProposalHash = null);

public sealed record CreateSpaceVersionResponse(
    Guid Id,
    Guid SiteId,
    string VersionNo,
    string Status,
    string RowVersion,
    Guid JobId,
    string JobStatusUrl,
    bool IdempotentReplay);

public sealed record CreateSpaceFloorRequest(
    string FloorCode,
    string Name,
    int Level,
    int Elevation,
    int Height,
    long ExpectedContentRevision,
    int? Width = null,
    int? Depth = null);

public sealed record CreateSpaceFloorResponse(
    SpaceSceneFloorDto Floor,
    long VersionContentRevision,
    bool IdempotentReplay);

public sealed record SpaceSourceDto(
    Guid Id,
    Guid ModelVersionId,
    string SourceType,
    Guid? FileId,
    string DisplayName,
    string Sha256,
    string State,
    string? ParserVersion,
    Guid? MappingProfileId,
    long? MappingProfileVersion,
    string? Unit,
    decimal? ScaleToMillimeters,
    string RowVersion);

public sealed record CreateSpaceSourceRequest(
    Guid FileId,
    string SourceType,
    string DisplayName);

public sealed record CreateSpaceSourceResponse(
    SpaceSourceDto Source,
    bool IdempotentReplay);

public static class SpaceSourceRemovalReferenceCodes
{
    public const string VersionNotDraft = "VERSION_NOT_DRAFT";
    public const string SourceInProgress = "SOURCE_IN_PROGRESS";
    public const string ActiveJobs = "ACTIVE_JOB_REFERENCE";
    public const string JobAudit = "JOB_AUDIT_REFERENCE";
    public const string Artifacts = "ARTIFACT_REFERENCE";
    public const string Issues = "ISSUE_REFERENCE";
    public const string CadPreparations = "CAD_PREPARATION_REFERENCE";
    public const string ActiveGenerationRuns = "ACTIVE_GENERATION_REFERENCE";
    public const string GenerationAudit = "GENERATION_AUDIT_REFERENCE";
    public const string Underlays = "UNDERLAY_REFERENCE";
    public const string DesignRevisions = "DESIGN_REVISION_REFERENCE";
    public const string DesignMetadata = "DESIGN_METADATA_REFERENCE";
    public const string ImportAudit = "IMPORT_AUDIT_REFERENCE";
}

public sealed record SpaceSourceRemovalReferenceDto(
    string Code,
    int Count,
    bool BlocksRemoval);

public sealed record SpaceSourceRemovalPreviewDto(
    Guid SourceId,
    Guid? FileId,
    string DisplayName,
    string SourceType,
    string State,
    long VersionContentRevision,
    string SourceRowVersion,
    bool CanRemove,
    bool PhysicalFileRetained,
    IReadOnlyList<SpaceSourceRemovalReferenceDto> References);

public sealed record RemoveSpaceSourceRequest(
    long ExpectedContentRevision,
    string ExpectedSourceRowVersion);

public sealed record RemoveSpaceSourceResponse(
    Guid SourceId,
    long VersionContentRevision,
    bool PhysicalFileRetained,
    bool IdempotentReplay);

public sealed record SpaceFileDto(
    Guid Id,
    string OriginalName,
    string? ContentType,
    string? Extension,
    long SizeBytes,
    string? Sha256,
    string State,
    string? ScanResultCode,
    string RowVersion);

public sealed record UploadSpaceUnderlayResponse(
    SpaceFileDto File,
    SpaceSourceDto Source,
    Guid? ScanJobId,
    string? JobStatusUrl,
    bool Reused);

public static class SpaceUnderlayHistoryVersions
{
    public const int SchemaVersion = 1;
}

public static class SpaceUnderlayCompensationDirections
{
    public const string Undo = "Undo";
    public const string Redo = "Redo";
}

public sealed record AttachSpaceUnderlayRequest(
    Guid? SourceId,
    long ExpectedFloorRevision,
    long ExpectedContentRevision,
    Guid ClientInstanceId,
    Guid LeaseId,
    Guid CommandBatchId);

public sealed record SpaceUnderlayHistoryDto(
    int SchemaVersion,
    Guid OriginalCommandBatchId,
    string OperationType,
    string HistorySha256);

public sealed record AttachSpaceUnderlayResponse(
    SpaceSceneFloorDto Floor,
    long VersionContentRevision,
    SpaceUnderlayHistoryDto History,
    bool IdempotentReplay);

public sealed record SpaceUnderlayCalibrationPointDto(
    decimal PixelX,
    decimal PixelY,
    int WorldX,
    int WorldY);

public sealed record SaveSpaceUnderlayCalibrationRequest(
    Guid FloorLogicalId,
    int PageNumber,
    int PixelWidth,
    int PixelHeight,
    SpaceUnderlayCalibrationPointDto Point1,
    SpaceUnderlayCalibrationPointDto Point2,
    SpaceUnderlayCalibrationPointDto ValidationPoint,
    long ExpectedFloorRevision,
    long ExpectedContentRevision,
    Guid ClientInstanceId,
    Guid LeaseId,
    Guid CommandBatchId);

public sealed record SpaceUnderlayCalibrationDto(
    Guid Id,
    Guid ModelVersionId,
    Guid FloorLogicalId,
    Guid SourceId,
    int PageNumber,
    int PixelWidth,
    int PixelHeight,
    SpaceUnderlayCalibrationPointDto Point1,
    SpaceUnderlayCalibrationPointDto Point2,
    SpaceUnderlayCalibrationPointDto ValidationPoint,
    decimal MillimetersPerPixel,
    int OffsetX,
    int OffsetY,
    decimal RotationZ,
    decimal ValidationErrorMillimeters,
    decimal ErrorThresholdMillimeters,
    DateTime CreatedAtUtc,
    Guid? CreatedBy);

public sealed record SaveSpaceUnderlayCalibrationResponse(
    SpaceSceneFloorDto Floor,
    SpaceUnderlayCalibrationDto Calibration,
    long VersionContentRevision,
    SpaceUnderlayHistoryDto History,
    bool IdempotentReplay);

public sealed record CompensateSpaceUnderlayRequest(
    int SchemaVersion,
    string Direction,
    Guid OriginalCommandBatchId,
    string HistorySha256,
    Guid CommandBatchId,
    Guid ClientInstanceId,
    Guid LeaseId,
    long ExpectedFloorRevision,
    long ExpectedContentRevision);

public sealed record CompensateSpaceUnderlayResponse(
    int SchemaVersion,
    Guid OriginalCommandBatchId,
    Guid CommandBatchId,
    string Direction,
    string HistorySha256,
    SpaceSceneFloorDto Floor,
    long VersionContentRevision,
    bool IdempotentReplay);

public sealed record SpaceJobDto(
    Guid Id,
    string JobType,
    string SubjectType,
    Guid SubjectId,
    string Status,
    long ProgressDone,
    long ProgressTotal,
    string? ProgressStage,
    int AttemptCount,
    int MaxAttempts,
    DateTime? NextAttemptAtUtc,
    DateTime? LockExpiresAtUtc,
    bool CancellationRequested,
    string? LastErrorCode,
    string? LastErrorSummary,
    int OpenInfoCount,
    int OpenWarningCount,
    int OpenBlockingCount,
    DateTime RequestedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? FinishedAtUtc,
    string? ResultSummaryJson,
    string RowVersion);

public sealed record SpaceIssueDto(
    Guid Id,
    Guid? ModelVersionId,
    Guid? SourceId,
    Guid? JobId,
    string Severity,
    string Code,
    string? SourceRef,
    Guid? TargetLogicalId,
    string MessageArgsJson,
    string? SuggestedActionCode,
    string Status,
    Guid? ResolutionCommandBatchId,
    Guid? AcknowledgedBy,
    DateTime? AcknowledgedAtUtc,
    string? AcknowledgementReason,
    DateTime CreatedAtUtc);
