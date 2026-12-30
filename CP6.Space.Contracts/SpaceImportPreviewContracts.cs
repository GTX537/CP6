using System.Text.Json.Serialization;

namespace CP6.Space.Contracts;

// 原始作业和实际执行尝试独立于用户可重复使用的文件名。
public sealed record SpaceImportSourceV1(
    Guid SourceId, Guid FileId, string OriginalName, string Sha256, long SizeBytes,
    Guid JobId, Guid AttemptId, string ParserVersion, Guid MappingProfileId,
    int MappingProfileVersion, string MappingDefinitionSha256);

public sealed record SpaceImportMemberV1(
    string TargetSheet, string SourceSheet, int RowNumber,
    IReadOnlyDictionary<string, string?> Values, IReadOnlyDictionary<string, string?> Columns,
    string TransformSha256);

public sealed record SpaceImportFindingV1(string Severity, string Code, string Sheet,
    int? Row, string? Column, string? TargetField, string SuggestedActionCode);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SpaceImportReviewRequest(
    Guid ParentJobId, string ArtifactPayloadSha256, string ExcelRowId, string MatchEvidenceSha256,
    string Decision, string Reason, int? XMillimeters = null, int? YMillimeters = null);

public sealed record SpaceImportReviewV1(
    Guid ParentJobId, string ArtifactPayloadSha256, string ExcelRowId, string MatchEvidenceSha256,
    string Decision, string Reason, Guid ActorId, DateTime ReviewedAtUtc,
    SpaceExcelRackValuesV1 Before, SpaceExcelRackValuesV1 After);

// 整份原件参与制品摘要。分页只投影匹配行，工作簿其他工作表及原始问题仍保留在原件内。
public sealed record SpaceImportManifestV1(
    int SchemaVersion, Guid SiteId, SpaceImportSourceV1 Excel, SpaceImportSourceV1 Cad,
    Guid CadArtifactFileId, string CadArtifactFileSha256, Guid CadProducerJobId, string PreviewSetSha256,
    string? ProviderKey, string? ProviderVersion, string ProviderStatus,
    SpaceCadCoordinateMetadataV1 Coordinates, string OriginalProjectionSha256,
    IReadOnlyList<SpaceImportMemberV1> Members, IReadOnlyList<SpaceImportFindingV1> Findings,
    SpaceExcelEditorSnapshotV1 Editor, IReadOnlyList<SpaceImportReviewV1> Reviews);

public sealed record SpaceImportPreviewDto(
    int SchemaVersion, Guid SiteId, SpaceImportSourceV1 Excel, SpaceImportSourceV1 Cad,
    Guid ArtifactFileId, Guid CadArtifactId, Guid CadArtifactFileId, string CadArtifactFileSha256,
    Guid CadProducerJobId, string PreviewSetSha256,
    string? ProviderKey, string? ProviderVersion, string ProviderStatus,
    SpaceCadCoordinateMetadataV1 Coordinates, string OriginalProjectionSha256,
    int MemberCount, int FindingCount, bool IsCurrent, Guid? SuccessorJobId,
    IReadOnlyList<SpaceImportReviewV1> Reviews);

public sealed record SpaceImportReviewLookup(Guid OperationId, Guid ParentJobId, string ArtifactPayloadSha256,
    string State, string? Reason, Guid? JobId, SpaceImportReviewV1? Review);
