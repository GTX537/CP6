using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderIntakeCommandV1(ExecutionIntentIdentity Intent, ReleaseReservationRef Reservation,
    string AuthorityVersion, Guid? DepartmentId, DeviationClaimSeal[]? DeviationSeals = null,
    WorkOrderSubstitutionSelectionV1[]? Substitutions = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderSubstitutionSelectionV1(Guid OccurrenceId, Guid ResolutionOperationId);

public sealed record WorkOrderIntakeReceiptV1(ExecutionIntentIdentity Intent, Guid WorkOrderId, string WorkOrderNo,
    Guid SnapshotId, string SnapshotDigest);

public sealed record WorkOrderIntakeResultV1(string State, ExecutionIntentIdentity Intent, WorkOrderIntakeReceiptV1? Receipt = null);

public sealed record WorkOrderOperationOccurrenceV1(EngineeringSourceRefV1 Routing, RoutingOperationV1 Operation,
    EngineeringCheckOperationInputV1 FrozenUse);

public sealed record WorkOrderMaterialBindingV1(EngineeringSourceRefV1 Bom, BomOccurrenceV1 Occurrence,
    Guid[] OperationOccurrenceIds, SubstitutionResolutionV1? Substitution,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EngineeringSourceRefV1? Specification = null);

public sealed record WorkOrderManufacturingSnapshotV1(Guid Id, Guid RootId, string EngineeringCut,
    ExecutionIntentRequest Source, ReleaseReservationReceipt Reservation, DeviationClaimReceipt? Deviation,
    EngineeringSourceRefV1 Revision, EngineeringSourceRefV1 Configuration, string BaselineOriginal,
    WorkOrderOperationOccurrenceV1[] Operations, WorkOrderMaterialBindingV1[] Materials,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MaterialLineV1[]? MaterialLines = null);

public interface IWorkOrderIntakeOperationsV1
{
    Task<WorkOrderIntakeReceiptV1> CreateFromIntentAsync(WorkOrderIntakeCommandV1 command, CancellationToken ct);
    Task<WorkOrderIntakeResultV1> FindByIntentAsync(ExecutionIntentIdentity intent, CancellationToken ct);
    Task<WorkOrderManufacturingSnapshotV1> ReadManufacturingSnapshotAsync(Guid rootId, Guid snapshotId, CancellationToken ct);
}

// 由 CP22 计划来源 Owner 在同连接参加。其 Hold 校验已提交份额，写入随工单同一事务提交。
internal interface ICp22WorkOrderSourceBudgetV1
{
    Guid OriginalSourcePortionId { get; }

    Task<Cp22WorkOrderAdmissionV1> HoldAsync(CP6Context db, ScopeAuthorizationLeaseV1 lease,
        ExecutionIntentOriginal intent, CancellationToken ct);
}

internal abstract class Cp22WorkOrderAdmissionV1
{
    internal abstract Task ConfirmAsync(CancellationToken ct);
    internal abstract Task RecordCreatedAsync(WorkOrderIntakeReceiptV1 receipt, CancellationToken ct);
}
