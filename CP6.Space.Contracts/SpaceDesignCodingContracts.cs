namespace CP6.Space.Contracts;

public sealed record SpaceMasterCommand(
    ApplySpaceElementCommandBatchRequest? Elements,
    ApplySpaceLayoutCommandBatchRequest? Layout,
    string? ProposalHash = null);

public sealed record SpaceMasterCheck(SpaceMasterCommand? Master, ApplySpaceLocationCodesRequest? Coding);

public readonly record struct SpaceMasterContext(Guid TenantId, Guid ActorId, Guid ModelVersionId, Guid FloorLogicalId,
    long FloorRevision, long ContentRevision);

public readonly record struct SpaceMasterRegistration(Guid ModelVersionId, Guid FloorLogicalId, Guid CommandBatchId,
    string Registration, string Assessment, string? Reason = null);

public sealed record SpaceMasterChange(string Kind, Guid LogicalId, string? Before, string After,
    string? Reference, string? Conflict, bool Published = false);

public sealed record SpaceMasterProposal(Guid ModelVersionId, Guid FloorLogicalId, Guid CommandBatchId,
    long BaseFloorRevision, long BaseContentRevision, string ProposalHash,
    IReadOnlyList<SpaceMasterChange> Changes, System.Text.Json.JsonElement Expected)
{
    public int PublishedLocationCount => Changes.Count(x => x.Published);
}

public static class SpaceDesignCodingContract
{
    public const int SchemaVersion = 1;
    public const string FillEmpty = "fill-empty";
    public const string Rebuild = "rebuild";
}

public sealed record SpaceLocationCodeSegmentDto(
    string Key,
    string Name,
    string Source,
    int Width,
    string Pad,
    int Start,
    int Step,
    string Separator,
    bool Upper,
    string FixedValue,
    bool Optional);

public sealed record PreviewSpaceLocationCodesRequest(
    int SchemaVersion,
    string Mode,
    Guid? ScopeZoneLogicalId,
    long ExpectedFloorRevision,
    long ExpectedContentRevision);

public sealed record SpaceLocationCodingRuleDto(
    Guid RuleId,
    string RuleName,
    int ScopeType,
    Guid? ScopeId,
    string RuleHash);

public sealed record SpaceLocationCodeProposalItemDto(
    Guid LocationLogicalId,
    Guid RackLogicalId,
    string RackCode,
    int ColumnNo,
    int LevelNo,
    int DepthNo,
    string? CurrentCode,
    string? ProposedCode,
    string Decision,
    string Reason,
    Guid? RuleId);

public sealed record PreviewSpaceLocationCodesResponse(
    int SchemaVersion,
    Guid ModelVersionId,
    Guid FloorLogicalId,
    string Mode,
    Guid? ScopeZoneLogicalId,
    long BaseFloorRevision,
    long BaseContentRevision,
    string ProposalHash,
    string RuleSetHash,
    int ChangedCount,
    int UnchangedCount,
    int ProtectedCount,
    IReadOnlyList<SpaceLocationCodingRuleDto> Rules,
    IReadOnlyList<SpaceLocationCodeProposalItemDto> Items);

public sealed record ApplySpaceLocationCodesRequest(
    int SchemaVersion,
    Guid CommandBatchId,
    Guid ClientInstanceId,
    Guid LeaseId,
    string Mode,
    Guid? ScopeZoneLogicalId,
    long ExpectedFloorRevision,
    long ExpectedContentRevision,
    string ProposalHash);

public sealed record ApplySpaceLocationCodesResponse(
    Guid CommandBatchId,
    long FloorRevision,
    long VersionContentRevision,
    string ProposalHash,
    int AppliedCount,
    IReadOnlyList<SpaceLocationCodeProposalItemDto> AppliedItems,
    bool IdempotentReplay);
