using CP6.Core.EFDbContext;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;

namespace CP6.Core.Services.Mes;

// MAT 原生 Ref 和 Evidence 与库存的扁平引用分开。数量和版本始终走十进制字符串。
public sealed record MatRef(string Owner, string Id, string Version);
public sealed record MatEvidence(MatRef Ref, string Digest);
public sealed record MatQuantity(string Value, MatRef UnitRef);
public sealed record MatRange(string PortionId, string From, string To);
public sealed record MatScope(string ScopeId, string ScopeVersion, MatRange[] Ranges);
public sealed record MatBinding(Guid RootWorkOrderId, Guid WorkOrderId, Guid SnapshotId, Guid MaterialLineId,
    Guid MaterialObligationId, Guid OperationId, string SnapshotDigest, string Purpose, MatScope ExecutionScope,
    MatRef MbomOccurrenceRef, MatRef ItemRef, MatRef SiteRef, MatRef UnitRef, MatRef UsageBasisRef,
    MatRef LossRuleRef, MatRef? SubstitutionRuleRef, MatEvidence TransitionRef, MatEvidence[] SourceProtectionRefs);

// 上游逐消费位置签发。源坐标由来源 Owner 指定，不由 MAT 按工单产量折算。
public sealed record MaterialPortionV1(string ShareKey, string Kind, MatRange Range, MatQuantity Quantity,
    MatEvidence Origin, MatEvidence Protection);
public sealed record WorkOrderMaterialPlanV1(Guid OccurrenceId, Guid OperationId, EngineeringSourceRefV1 Bom,
    string FrozenBindingDigest, EngineeringSourceRefV1 Specification, MatEvidence DerivedObligation,
    MatEvidence DerivedOccurrence, MatEvidence SourceLineage, MatRef NeedNode, MatScope Scope,
    MatEvidence UnitBasis, MatEvidence Usage, MatEvidence Loss, MatQuantity Planned, MatQuantity Original,
    MaterialPortionV1[] Portions, FulfilmentRefV1 StockItem, ReturnStockCodeV1 StockUnit,
    MatEvidence StockMapping, MatEvidence Allocation, string StockNumerator, string StockDenominator);

public sealed record MaterialPlanBatchV1(Guid TenantId, Guid EnvironmentId, string Mode, Guid RootId,
    Guid? SourcePortionId, string IntentDigest, WorkOrderMaterialPlanV1[] Lines);

// 计划/工程参加者持原预算至外层提交。不得另开连接，不接受 HTTP 传入的计划量。
public interface IWorkOrderMaterialPlanSourceV1
{
    Task<MaterialPlanBatchV1> HoldAsync(CP6Context db, ScopeAuthorizationLeaseV1 lease,
        ExecutionIntentIdentity intent, Guid? sourcePortionId, WorkOrderManufacturingSnapshotV1 snapshot, CancellationToken ct);
    Task RecordTransfersAsync(CP6Context db, ScopeAuthorizationLeaseV1 lease, WorkOrderIntakeReceiptV1 receipt,
        MaterialTransitionV1[] transfers, CancellationToken ct);
    Task ConfirmAsync(CP6Context db, ScopeAuthorizationLeaseV1 lease, MaterialPlanBatchV1 batch, CancellationToken ct);
}

public sealed record MaterialLineV1(Guid MaterialLineId, Guid MaterialObligationId,
    WorkOrderMaterialPlanV1 Plan, WorkOrderMaterialBindingV1 Engineering);
public sealed record MaterialShareV1(string ShareKey, MatRef SourceObligationRef, MatRef CurrentRepresentativeRef,
    MatScope Scope, MatQuantity GrossQuantity, MatEvidence UnitBasis, MatEvidence OriginEvidence);
public sealed record MaterialTransitionV1(Guid TransitionId, string TransitionRevision, MatBinding Binding,
    MatEvidence DerivedObligation, MatEvidence DerivedOccurrence, MatQuantity Transferred, MatQuantity Retained,
    MatQuantity Pending, MatEvidence UnitBasis, MaterialShareV1[] Representatives, MatEvidence[] Protections,
    MatEvidence WoReceipt, string BusinessDigest);
public sealed record MaterialApplicationV1(Guid ReceiptId, Guid MaterialObligationId, MatEvidence Transition,
    string BusinessDigest, string MaterialRevision);

public sealed record MaterialPendingV1(Guid ActionId, string NativeKind, MatQuantity? PotentialQuantity,
    MatScope Scope, MatEvidence? DisjointFromRequestedScopeProof);
public sealed record MaterialPhysicalV1(Guid OperationId, string Owner, string ResultDigest, string Kind,
    Guid ClaimId, Guid PoolId, ReturnStockSpanV1[] Spans, MatEvidence Confirmation, Guid? OriginalIssueId = null);
public sealed record MaterialClaimV1(Guid ClaimId, string ShareKey, MatEvidence Grant);
public sealed record MaterialFactPageV1(long Sequence, long Previous, MatEvidence Source, MaterialClaimV1[] Claims,
    MaterialPhysicalV1[] Movements, MaterialPendingV1[] Pending);
public sealed record MaterialSourceWindowV1(Guid TenantId, Guid EnvironmentId, string Mode, MatEvidence Binding,
    MatEvidence Transition, MatEvidence Lineage, MatEvidence Authority, Guid[] Pools, long LastSequence,
    MaterialFactPageV1[] Pages, MatEvidence? Completeness, MatEvidence[] Protections);
public sealed record MaterialReadGrantV1(Guid ActorId, Guid TenantId, Guid EnvironmentId, string Mode,
    string Consumer, string Permission, MatEvidence Binding, MatScope Scope, string Purpose, Guid? ServicePrincipalId);

// 来源持有实际作用域、用途、规划服务身份和专业当前门。没有登记时不能签发正式结果。
// 授权调用只核当前披露，历史查询不要求重新取得当时的数量窗口。
public interface IMaterialReadSourceV1
{
    Task<MaterialReadGrantV1?> AuthorizeAsync(CP6Context db, Guid actorId, MatBinding binding,
        string permission, CancellationToken ct);
    Task<MaterialSourceWindowV1> HoldAsync(CP6Context db, MaterialReadGrantV1 grant, CancellationToken ct);
    Task<bool> CanDiscloseAsync(CP6Context db, MaterialReadGrantV1 grant, MaterialSourceWindowV1 original,
        CancellationToken ct);
    Task ConfirmAsync(CP6Context db, MaterialReadGrantV1 grant, MaterialSourceWindowV1 window, CancellationToken ct);
}

public sealed record MatOffsetV1(string OffsetId, string ShareKey, MatEvidence OriginalFact, MatScope Scope,
    MatQuantity Quantity, string Category, MatRef ApplicableNeedNode, MatEvidence Qualification, string[] CoverageMembers,
    string[] SupersedesOffsetIds, MatEvidence[] ActiveProtection);
public sealed record MatMemberV1(string MemberId, string ShareKey, MatQuantity Quantity, MatScope Scope,
    MatEvidence OwnershipEvidence);
public sealed record MatCoverageV1(string State, MatScope RequestedScope, MatScope ActualScope, MatEvidence[] Cut,
    MatEvidence? CompletenessProof, MatScope[] MissingScopes);
public sealed record MatOffsetManifestV1(MatRef SourceObligationRef, string SourceShareKey,
    MatRef CurrentRepresentativeRef, MatQuantity Quantity);
public sealed record MatOpenActionV1(Guid ActionId, string Kind, MatQuantity? PotentialQuantity, MatScope Scope);
public sealed record RemainingBasisV1(MatEvidence Reference, MatBinding Binding, MatQuantity Planned,
    MatQuantity ConfirmedConsumedNet, ReturnStockSpanV1[] UnconsumedLineSpans, MatEvidence[] ReservationProtectionRefs,
    MatOpenActionV1[] UnresolvedActions, MatOffsetManifestV1[] OffsetManifest, MatEvidence[] ProtectionBindings,
    MatEvidence[] OwnerVector, bool CanCloseMaterialResponsibility);
public sealed record MaterialBasisRequestV1(string ExpectedMaterialRevision, MatEvidence[] AsKnownCut);
public sealed record MaterialReadRequestV1(string Schema, string RequestKey, string MappingVersion,
    MatEvidence BindingRef, string ExpectedMaterialRevision, MatScope RequestedScope, MatEvidence[] AsKnownCut,
    string BasisKind);
public sealed record ResidualHandoffV1(string Schema, string MappingVersion, MatEvidence CaptureRef, string RequestDigest,
    MatEvidence NativeRemainingBasisRef, string MaterialRevision, MatBinding Binding, MatEvidence SourceLineageRef,
    MatRef NeedNodeRef, string BasisKind, MatQuantity? InputQuantity, MaterialShareV1[] ResponsibilitySlices,
    MatOffsetV1[] Offsets, MatMemberV1[] OffsetCoverageMembers, string[] AlreadyAppliedOffsetSet,
    string[] ExcludeFromFurtherNettingSet, MatEvidence[] ProtectionBindings, MatEvidence TransitionRef,
    MaterialPendingV1[] UnresolvedActions, MatEvidence[] OwnerVector, MatCoverageV1 Coverage, string Knowledge,
    bool CanCloseMaterialResponsibility, bool EligibleForFormalSeal, string[] AllowedUses);
public sealed record MaterialContextV1(MatBinding Binding, MatEvidence BindingRef, string MaterialRevision,
    MatEvidence[] AsKnownCut, MatQuantity Planned, FulfilmentRefV1 Demand, FulfilmentRefV1 Technical,
    MaterialTransitionV1 Transition, MaterialApplicationV1 Application, string Knowledge, MatQuantity? Net,
    MatQuantity? Consumed, MatQuantity? LineSide, MatQuantity? Reserved, MatQuantity? Returned,
    MatEvidence[] Protections, MaterialPendingV1[] Pending, MatEvidence ObservationRef,
    MatScope[] MissingScopes, string[] MissingItems)
{
    public MaterialReadRequestV1 Request(string kind, string key) =>
        new("MAT-MRP-RESIDUAL-READ/1", key, "1.0.0", BindingRef, MaterialRevision, Binding.ExecutionScope, AsKnownCut, kind);
}

public interface IMaterialResidualReaderV1
{
    Task<MaterialContextV1> ContextAsync(Guid id, CancellationToken ct);
    Task<ResidualHandoffV1> ReadAsync(Guid obligation, MaterialReadRequestV1 request, CancellationToken ct);
    Task<ResidualHandoffV1> OriginalAsync(Guid obligation, string requestKey, CancellationToken ct);
    Task<RemainingBasisV1> RemainingAsync(Guid obligation, MaterialBasisRequestV1 request, CancellationToken ct);
}
