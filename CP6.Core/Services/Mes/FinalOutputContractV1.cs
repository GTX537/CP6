using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;

namespace CP6.Core.Services.Mes;

public sealed record OutputPrepareCommandV1(Guid OperationId, Guid RootId, Guid ExecutionId);
public sealed record OutputPreparationV1(Guid OperationId, Guid RootId, string State, OutputPlanV1? Plan,
    EngineeringSourceRefV1[] ProducingExecutionFactRefs);
public sealed record OutputPlanV1(Guid ExecutionId, ProductionOutputAllowanceV1 Candidate,
    WorkOrderExecutionReceiptV1 Fact, DateTimeOffset ExpiresAt, string Digest);
public sealed record OutputPartitionV1(string Label, string From, string To, bool Serial = false);
public sealed record OutputDeclarationV1(Guid OperationId, Guid RootId, Guid PlanId, string PlanDigest,
    OutputPartitionV1[] Partitions);
public sealed record OutputCoordinateV1(QualityRangeV1 Physical, QualityRangeV1 Produced, QualityRangeV1 Output);
public sealed record OutputDeclarationReceiptV1(Guid OperationId, FinalOutputV1 Output);

public sealed record OutputInspectionBindingV1(Guid Tenant, Guid Environment, string Mode, Guid Actor,
    Guid Root, Guid Generation, Guid IdentityDomain, Guid ActualId, Guid TechnicalOutput,
    EngineeringSourceRefV1 Candidate, EngineeringProductRefV1 Product, EngineeringSourceRefV1 Site,
    EngineeringSourceRefV1 Baseline, EngineeringSourceRefV1 Configuration, string Purpose, string Stage,
    UomProfileRefV1 Unit, QualityRangeV1 Range, string CoverageDigest);
public sealed record OutputInspectionProofV1(OutputInspectionBindingV1 Binding, EngineeringSourceRefV1 Policy,
    EngineeringSourceRefV1 Plan, string Mode, string UnitKind);

// 专业来源保持准确总体、政策和计划的当前头至事务结束。缺证保留实际产出，不开放新收货。
public interface IOutputInspectionSourceV1
{
    Task<OutputInspectionProofV1?> HoldAsync(CP6Context db, Guid actor, OutputInspectionBindingV1 binding, CancellationToken ct);
    Task<bool> CanReadAsync(CP6Context db, Guid actor, OutputInspectionProofV1 proof, CancellationToken ct);
}

public sealed record OutputReceiptSubjectV1(ReturnStockWireSourceV1 ReceiptSource, string ReceiptLineKey,
    QualityRangeV1 Range);
public sealed record OutputReceiptMappingV1(MatRef ReceiptRef, string LineId, QualityRangeV1 OutputRange,
    QualityRangeV1 RootRange, FulfilmentRefV1? ConversionRef, OutputReceiptSubjectV1 ReceiptSubject);
public sealed record OutputPopulationV1(Guid SourceKey, string Revision, OutputInspectionBindingV1 Binding,
    OutputInspectionProofV1? Policy, OutputReceiptMappingV1[] ReceiptMappings);
public sealed record OutputQualitySourceV1(string Schema, Guid SourceKey, string Revision, MatEvidence? PreviousRef,
    MatEvidence OutputRef, QualityRangeV1[] OutputRanges, MatRef OutputUnitRef, MatRef ActualBaselineRef,
    MatRef PurposeRef, FulfilmentRefV1 PolicyRef, string Stage, OutputReceiptMappingV1[] ReceiptMappings,
    FulfilmentRefV1? SampleBatchRef, MatEvidence SourceCoverageRef);

// 同一工单份额只返回一种当前代表。后继尚未采纳或转移有矛盾时，数量保持未知。
public sealed record OutputSupplyCutV1(string State, WorkOrderExecutionReceiptV1 Fact, string? WorkInProcess,
    OutputSupplyV1? Produced, bool Restricted);
public sealed record FinalOutputV1(Guid Id, FulfilmentRefV1 Reference, string LineKey, string Quantity,
    ReturnStockCodeV1 Unit, EngineeringSourceRefV1 Site, WorkOrderExecutionReceiptV1 Fact,
    ProductionOutputAllowanceV1 Candidate, EngineeringSourceRefV1[] ProducingExecutionFactRefs,
    OutputCoordinateV1[] Coordinates, OutputPartitionV1[] Partitions, FulfilmentRefV1 Allowance,
    OutputPopulationV1 Quality)
{
    public string Kind => "FINAL_OUTPUT";
    public bool ManufacturingCompleted => false;
    public string QualityDecision => "NOT_DECIDED";
    public string PhysicalReceipt => "NOT_RECEIVED";
}

public sealed record OutputSupplyV1(Guid RootId, Guid ReleaseId, Guid SnapshotId, string SnapshotDigest,
    Guid IdentityDomain, Guid ActualId, Guid TechnicalOutput, EngineeringSourceRefV1 ExecutionFact,
    FulfilmentRefV1 OutputRef, ReturnStockCodeV1 Unit, string Purpose, string OccurredAt,
    QualityRangeV1 OriginalScope, OutputCoordinateV1[] Coordinates, string Produced, string WorkInProcess,
    string Defect, Guid QualitySourceKey, OutputReceiptMappingV1[] ReceiptMappings)
{
    public string Schema => "OUT-SUPPLY-1";
    public string? Available => null;
}

public sealed record OutputGrantCommandV1(Guid RootId, Guid OutputId, Guid RequestKey, FulfilmentRefV1 Request);
public sealed record OutputGrantV1(Guid RequestKey, FulfilmentRefV1 Request, FulfilmentRefV1 GrantRef,
    FulfilmentRefV1 OutputRef, FulfilmentRefV1 Allowance, string Ceiling, ReturnStockOccurrenceV1 Leaf,
    OutputReceiptSubjectV1 Subject, QualityRangeV1 SourceRange, OutputCoordinateV1[] Coordinates,
    Guid QualitySourceKey, EngineeringSourceRefV1 ProducingFact, string WorkOrderNo, InboundProductionRequestV1 Input)
{
    public string State => "HELD";
}
public sealed record OutputCloseCommandV1(Guid OperationId, OutputGrantCommandV1 Original);
public sealed record OutputClosureV1(Guid OperationId, Guid RequestKey, FulfilmentRefV1 Request,
    FulfilmentRefV1? GrantRef, string State, bool BudgetReleased);
