using System.Text.Json.Serialization;

namespace CP6.Core.Services.Wms;

public sealed record FeatureValues(bool ProductionMoveEnabled, bool SerialLpnEnabled, int ScanRetentionDays);
public sealed record FeatureBasis(ControlRef WarehouseRef, string WarehouseCd, string Presence, ControlRef? EffectiveRef,
    string EffectiveRevision, FeatureValues EffectiveValues, string ConfigurationEpoch);
public sealed record FeatureContext(ControlRef ContextRef, ControlOriginal BaseContextOriginal, ControlRef WarehouseRef,
    string WarehouseCd, string Presence, ControlRef? EffectiveRef, string EffectiveRevision, FeatureValues EffectiveValues,
    string ConfigurationEpoch, ControlRef? ActiveChangeRef, string ScopeRevision, DateTimeOffset ObservedAt,
    string TargetKey, ControlRef FeaturePolicyRef);
public sealed record CreateFeature(ControlRef WarehouseRef, string WarehouseCd, ControlRef BaseContextRef,
    string BaseRevision, FeatureValues TargetValues, string Reason, string ChangeTicket, string? EvidenceUri,
    ControlRef[] EvidenceRefs, ControlRef FeaturePolicyRef, string ShutdownPolicy);
public sealed record SubmitFeature(ControlRef RequestSnapshotRef, ControlRef PrerequisiteSnapshotRef,
    string ExpectedBaseRevision, ControlRef ApprovalPolicyRef);
public sealed record PrepareDrain(ControlRef DecisionRef, ControlRef RequestSnapshotRef, string BaseRevision,
    ControlRef ShutdownPolicyRef, ControlRef ParticipantManifestRef);
public sealed record ApplyFeature(ControlRef RequestSnapshotRef, ControlRef DecisionRef, ControlRef PrerequisiteSnapshotRef,
    string BaseRevision, ControlHead[] ExpectedPrerequisiteHeads, ControlRef? DrainBindingRef);
public sealed record CancelFeature(ControlRef RequestSnapshotRef, string Reason, Guid? OriginalApplicationKey);
public sealed record DrainCommandKey(string ContractVersion, string Command, string TargetKey, Guid OperationId);
public sealed record ReleaseDrain(DrainCommandKey OriginalDrainKey, ControlRef DrainBindingRef,
    ControlOriginal ClosureOriginal, ControlRef ExpectedGateHead);
public sealed record ControlHead(string Owner, string SubjectKey, string Role, ControlRef HeadRef);
public sealed record FeatureQualification(Guid Environment, Guid Tenant, string Warehouse, string Kind,
    string Owner, string ContractVersion, string Source, string[] Writers);
public sealed record FeatureProof(ControlHead Head, DateTimeOffset ValidFrom, DateTimeOffset ValidUntil, ControlOriginal Original);
public sealed record FeaturePrerequisites(ControlRef SnapshotRef, ControlRef ParticipantManifestRef, string Coverage,
    FeatureProof[] Checks, string[] Missing, ControlHead[] Heads, DateTimeOffset? ValidUntil);
public sealed record FeatureSnapshot(ControlRef SnapshotRef, Guid ChangeId, Guid CreationOperationId, CreateFeature Body,
    ControlOriginal BaseContextOriginal, FeatureValues BaseValues, Guid RequesterId, string ScopeDigest,
    string InputDigest, DateTimeOffset CreatedAt);
public sealed record FeatureDecision(ControlRef Reference, Guid SubmissionId, Guid InstanceId, Guid Handler,
    string State, DateTimeOffset DecidedAt, string Original, string EvidenceDigest);
public sealed record FeatureChange(FeatureSnapshot Request, int Sequence, string Decision, string Application,
    FeaturePrerequisites? Prerequisite = null, Guid? SubmissionId = null, Guid? RequestedInstance = null,
    ControlRef? DrainRef = null, FeatureDecision? Approval = null, FeatureReceipt? ApplicationReceipt = null,
    DrainCommandKey? DrainKey = null, ControlRef? ReleaseRef = null)
{
    [JsonIgnore] public Guid Id => Request.ChangeId;
    [JsonIgnore] public string Warehouse => Request.Body.WarehouseCd;
    public string Revision => $"{Request.ChangeId:D}/{Sequence}";
    [JsonIgnore] public bool Terminal => Application is "APPLIED" or "STALE" || Decision is "REJECTED" or "CANCELLED";
    [JsonIgnore] public bool NeedsRelease => Application=="STALE" && DrainRef!=null && ReleaseRef==null;
    [JsonIgnore] public bool Closing => Request.BaseValues.ProductionMoveEnabled && !Request.Body.TargetValues.ProductionMoveEnabled
        || Request.BaseValues.SerialLpnEnabled && !Request.Body.TargetValues.SerialLpnEnabled;
}
public sealed record FeatureReceipt(Guid OperationId, string Command, string TargetKey, string InputDigest,
    Guid ChangeId, string Code, string? ChangeRevision, Guid? SubmissionId = null, string? NewRevision = null,
    ControlRef? DrainRef = null, ControlRef? Before = null, ControlRef? After = null, bool Terminal = true,
    string? DrainOutcome = null, string? ConfigurationEpoch = null, ControlRef? Successor = null,
    ControlRef? RequestSnapshotRef = null, ControlRef? RollbackRef = null);
public sealed record OpenIntent(string Owner, string OwnerCommandKey, string InputDigest, string Status, string RangeRef);
public sealed record DrainView(string State, string Coverage, ControlRef? GateRef, OpenIntent[]? OpenIntents)
{
    public int? OpenIntentCount => Coverage == "COMPLETE" ? OpenIntents?.Length : null;
}
public sealed record FeatureView(FeatureChange Change, FeatureContext Effective, FeaturePrerequisites Prerequisites,
    FeatureDecision? Decision, DrainView Drain, object Propagation, ControlOriginal? ClosureOriginal = null);
public interface IWmsControlFeatures
{
    Task<FeatureContext> FeatureAsync(string warehouse, CancellationToken ct = default);
    Task<FeatureView> ChangeAsync(Guid id, CancellationToken ct = default);
    Task<FeatureReceipt> CreateFeatureAsync(ControlCommand<CreateFeature> command, CancellationToken ct = default);
    Task<FeatureReceipt> SubmitFeatureAsync(Guid id, ControlCommand<SubmitFeature> command, CancellationToken ct = default);
    Task<FeatureReceipt> PrepareDrainAsync(Guid id, ControlCommand<PrepareDrain> command, CancellationToken ct = default);
    Task<FeatureReceipt> ReleaseDrainAsync(Guid id, ControlCommand<ReleaseDrain> command, CancellationToken ct = default);
    Task<FeatureReceipt> ApplyFeatureAsync(Guid id, ControlCommand<ApplyFeature> command, CancellationToken ct = default);
    Task<FeatureReceipt> CancelFeatureAsync(Guid id, ControlCommand<CancelFeature> command, CancellationToken ct = default);
    Task<FeatureReceipt> OriginalFeatureAsync(Guid operationId, string command, string target, CancellationToken ct = default);
}
