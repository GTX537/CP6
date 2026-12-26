using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;

namespace CP6.Core.Services.Mes;

// 客户端只确认已披露的现场原件。工序、许可、数量分段及最终产出均由服务端重新取得。
public sealed record ProductionExecutionIntentV1(Guid RootId, Guid SnapshotId, string SnapshotDigest, Guid ReleaseId,
    Guid OccurrenceId, Guid ProcessId, string WorkOrderNo, Guid Generation, Guid IdentityDomain, string ExpectedRevision,
    string EvidenceDigest, EngineeringSourceRefV1 Source, string Action, string Mode, string Good, string Defect,
    string OccurredAt, string PriorGood, string PriorDefect, string Output, ProductionMaterialTargetV1[] Targets);

public sealed record ProductionExecutionCommandV1(Guid OperationId, ProductionExecutionIntentV1 Intent);

public sealed record ProductionExecutionRowV1(Guid OccurrenceId, Guid ProcessId, string ProcessCode, string Name,
    string State, string Revision, string Good, string Defect, ProductionExecutionIntentV1? Intent);

public sealed record ProductionExecutionContextV1(Guid RootId, string WorkOrderNo, Guid SnapshotId, string SnapshotDigest,
    Guid ReleaseId, bool Suspended, ProductionExecutionRowV1[] Operations);

public sealed record ProductionExecutionReceiptV1(Guid OperationId, ProductionExecutionIntentV1 Intent, string Revision,
    string State, string Good, string Defect, string AddedGood, string AddedDefect,
    ProductionMaterialBasisV1[] Materials, ProductionOutputAllowanceV1[] Outputs);

public sealed record ProductionMaterialBasisV1(Guid ObligationId, EngineeringSourceRefV1 Basis,
    EngineeringSourceRefV1? Previous, MatEvidence Binding, Guid ApplicationId, string Selector, Guid BasisDomainId, string Quantity);

public sealed record ProductionOutputAllowanceV1(Guid OccurrenceId, Guid OutputId, EngineeringSourceRefV1 Basis,
    string Quantity, string Unit);

// 所有版本均按各自原件固定，Scope 坐标与现场物理坐标仅在等量平移映射下相通。
public sealed record ProductionScopeV1(ExecutionIntentScope Authority, Guid RootId, Guid SnapshotId, string SnapshotDigest,
    Guid ReleaseId, string WorkOrderNo, Guid ProcessId, Guid OccurrenceId, EngineeringSourceRefV1 Routing, string Purpose, string From,
    string To, string Unit, string? Delivery, string ProcessDigest, ReleaseReservationRef Reservation,
    Guid? ClaimId, string? ClaimDigest, string QualityDigest);

public sealed record ProductionPartV1(string From, string To, string Classification);
public sealed record ProductionMeterV1(ReleaseUseMeter Limit, string Value);
public sealed record ProductionRunV1(ResourceSourceRefV1 Machine, Guid FactId, Guid EventId, string TimelineVersion);
// 现场原件给出已登记的累计来源域。开工固定其完整目标映射，域标识即租户内的依据业务标识。
public sealed record ProductionMaterialTargetV1(Guid ObligationId, MatEvidence Binding, Guid ApplicationId, string Selector,
    Guid BasisDomainId);

public sealed record ProductionRegistrationV1(Guid OccurrenceId, Guid Generation, Guid IdentityDomain, Guid StableOccurrenceId);

// 现场登记的同批承接关系。两端各有自己的身份，完工命令和回执摘要固定准确前驱。
public sealed record ProductionTransferV1(Guid RootId, ReleaseReservationRef Reservation, string From, string To,
    string Unit, string PhysicalFrom, string PhysicalTo, ProductionRegistrationV1 Predecessor,
    Guid CompletionId, string CompletionDigest, ProductionRegistrationV1 Successor);

// 现场按同一冻结发生和身份域签发。份额使用工单范围坐标，单位引用固定到原版。
public sealed record ProductionScopeMappingV1(EngineeringSourceRefV1 Registration, string ScopeId, string ScopeVersion,
    string Unit, UomProfileRefV1 UnitRef, MatRange[] Portions);

public sealed record ProductionEvidenceV1(ProductionScopeV1 Scope, EngineeringSourceRefV1 Source,
    EngineeringSourceRefV1 Permit, EngineeringSourceRefV1 Qualification, Guid Generation, Guid IdentityDomain,
    Guid StableOccurrenceId, string PhysicalFrom, string PhysicalTo, string ExpectedRevision,
    string Action, string Mode, string Good, string Defect, ResourceFactTimeV1 Time,
    ProductionPartV1[] Parts, ProductionMeterV1[] Meters, ProductionRunV1[] Runs, ProductionMaterialTargetV1[] Targets)
{
    // 仅同域可沿用原有的直接映射。缺省时保留历史原件的序列化字节和摘要。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProductionTransferV1[]? Transfers { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProductionScopeMappingV1? ScopeMapping { get; init; }
}

// 现场 Owner 在本连接持有身份域、同量纲映射、跨域承接登记、人员资格、原许可与确认事实，直至最终决定。
// 未接入时不能将客户端报数或当前时钟当成已确认的现场原件。
public interface IProductionEvidenceSourceV1
{
    Task<ProductionEvidenceV1?> HoldAsync(CP6Context transaction, ProductionScopeV1 scope, CancellationToken ct);
    Task<bool> ConfirmAsync(CP6Context transaction, ProductionEvidenceV1 evidence, CancellationToken ct);
    Task<bool> CanDiscloseAsync(CP6Context transaction, Guid actor, ProductionEvidenceV1 evidence, CancellationToken ct);
}

public interface IProductionBasisProviderV1
{
    Task<ProductionMaterialBasisV1> MaterialAsync(Guid root, Guid operation, Guid obligation,
        EngineeringSourceRefV1 basis, string purpose, CancellationToken ct = default);
    Task<ProductionOutputAllowanceV1> OutputAsync(Guid root, Guid operation, Guid output,
        EngineeringSourceRefV1 basis, CancellationToken ct = default);
}
