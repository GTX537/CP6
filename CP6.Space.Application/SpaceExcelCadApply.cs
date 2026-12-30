using CP6.Space.Contracts;
using CP6.Space.Domain;
using System.Text.Json.Serialization;

namespace CP6.Space.Application;

public sealed record SpaceExcelCadApplyJobPayload(
    int SchemaVersion,
    Guid ModelVersionId,
    Guid MatchJobId,
    Guid ArtifactId,
    string ArtifactPayloadSha256,
    Guid ExcelSourceId,
    Guid FloorLogicalId,
    Guid ClientInstanceId,
    Guid LeaseId,
    long ExpectedFloorRevision,
    long ExpectedContentRevision,
    Guid CommandBatchId)
{
    // 旧作业原字节不增加空字段。三代载荷必须包含固定证据。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpaceExcelCadApplyPins? Pinned { get; init; }
}

public sealed record SpaceExcelCadApplyPins(
    Guid SiteId, string MatchInputSha256, Guid ArtifactFileId, string ArtifactFileSha256,
    string ProposalSha256, string WorkbookProjectionSha256, string EditorSnapshotSha256,
    SpaceImportSourceV1 Excel, SpaceImportSourceV1 Cad,
    Guid CadArtifactId, Guid CadArtifactFileId, string CadArtifactFileSha256, string PreviewSetSha256,
    string BindingsSha256, SpaceExcelBindingAuthority? BindingAuthority,
    IReadOnlyList<SpaceExcelCadTemplatePin> Templates)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReviewCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewsSha256 { get; init; }
}

public sealed record SpaceExcelCadTemplatePin(
    string Code, Guid AssetId, SpaceAssetScope Scope, Guid OwnerTenantId,
    Guid VersionId, long VersionNo, string ContentHash, string DefinitionSha256);

public interface ISpaceExcelCadApplyJobStepExecutor
{
    Task<SpaceJobStepOutput> ExecuteAsync(
        SpaceJobStepExecution execution,
        CancellationToken cancellationToken = default);
}

public interface ISpaceExcelCadApplyService
{
    Task<ConfirmSpaceExcelCadMatchResponse> ConfirmAsync(
        Guid versionId,
        Guid matchJobId,
        ConfirmSpaceExcelCadMatchRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<SpaceExcelCadApplyDto> GetAsync(
        Guid versionId,
        Guid matchJobId,
        Guid applyJobId,
        CancellationToken cancellationToken = default);

    Task<CompensateSpaceExcelCadApplyResponse> CompensateAsync(
        Guid versionId,
        Guid matchJobId,
        Guid applyJobId,
        CompensateSpaceExcelCadApplyRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default);
}

public sealed class SpaceExcelCadApplyJobProcessor(
    ISpaceExcelCadApplyJobStepExecutor executor) : ISpaceJobProcessor
{
    public const string Version = "space-excel-cad-apply-v3";
    public const string ApplyConfirmedArtifact = nameof(ApplyConfirmedArtifact);

    public SpaceJobType JobType => SpaceJobType.ExcelCadApply;
    public SpaceJobSubjectType SubjectType => SpaceJobSubjectType.ModelSource;
    public string ProcessorVersion => Version;
    public IReadOnlyList<string> StepCodes { get; } = [ApplyConfirmedArtifact];

    public Task<SpaceJobStepOutput> ExecuteStepAsync(
        SpaceJobStepExecution execution,
        CancellationToken cancellationToken = default)
    {
        if (execution.StepNo == 1 &&
            execution.StepCode == ApplyConfirmedArtifact)
        {
            return executor.ExecuteAsync(execution, cancellationToken);
        }

        throw new SpaceJobProcessingException(
            SpaceJobFailureKind.Bug,
            "SPACE_EXCEL_CAD_APPLY_STEP_INVALID",
            "The Excel/CAD Apply Job step is invalid.");
    }
}
