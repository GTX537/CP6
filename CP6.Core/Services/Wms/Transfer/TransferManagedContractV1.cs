using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Wms.Transfer;

// 三处沿用同一库存根和基准单位。实际在途发收及过账另有独立合同。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferCoordinateV1(Guid SiteId, Guid WarehouseId, Guid LocationId, Guid RootId,
    string Lot, InventoryCodeRefV1 Unit);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferManagedRouteV1(EngineeringSourceRefV1 SourceRef, Guid StockId,
    string DemandFrom, string RootFrom, TransferCoordinateV1 Origin, TransferCoordinateV1 Destination,
    TransferCoordinateV1 Transit);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferManagedLineInputV1(TransferRequestLineInputV1 Request, TransferManagedRouteV1 Route);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferManagedCreateV1(Guid OperationId, string DraftKey, [property: JsonRequired] Guid? DepartmentId,
    TransferManagedLineInputV1[] Lines, string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferManagedEditV1(Guid OperationId, string ExpectedVersion, string ExpectedRevision, string Etag,
    string ContentDigest, [property: JsonRequired] Guid? DepartmentId, TransferManagedLineInputV1[] Lines, string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferManagedDecisionV1(Guid OperationId, string ExpectedRevision, string Etag, string ContentDigest,
    string Reason, [property: JsonRequired] Guid? StageId, TransferStageSelectionV1[] Lines);

// 由调拨规则来源对该目录和根签发，随申请展示给批准人。客户端没有填写对应关系的入口。
public sealed record TransferStockIdentityV1(InventoryOwnerIdentityV1 CatalogueOwner, InventoryCodeRefV1 CataloguePurpose,
    ReturnStockOwnerV1 StockOwner, ReturnStockCodeV1 StockPurpose);
public sealed record TransferManagedLineV1(TransferRequestLineV1 Request, TransferManagedRouteV1 Route,
    EngineeringSourceRefV1 TransitSiteRef, Guid[] StockRows,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TransferStockIdentityV1? Identity = null);
public sealed record TransferManagedPieceV1(Guid SegmentId, TransferStageSelectionV1 Selection,
    string RequestTo, string DemandFrom, string DemandTo, Guid RootId, string RootFrom, string RootTo);
public sealed record TransferManagedStageV1(Guid Id, Guid AllocatedBy, string State,
    TransferManagedPieceV1[] Lines, Guid? ReportedBy = null, Guid? ConfirmedBy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TransferManagedMoveV1? Move = null);
public sealed record TransferManagedMoveV1(Guid IssueOperationId, Guid Issuer, Guid Performer, string Device,
    string Scan, Guid PrepareOperationId, Guid ExecuteOperationId, ReturnStockPlanRefV1 Intent,
    string InstructionDigest, string SelectionDigest, string CapacityDigest, Guid[] Uses, string? GroupDigest,
    string Posting, ReturnStockReceiptRefV1? Receipt, Guid[] Movements, string? Quantity, string? ReceiptDigest);
public sealed record TransferManagedViewV1(Guid Id, string DraftKey, Guid CreatorId, Guid? DepartmentId,
    TransferDeploymentV1 Deployment, string Version, string Revision, string State, string ContentDigest, string Etag,
    TransferManagedLineV1[] Lines, Guid? SubmitterId, TransferRequestApprovalV1? Approval, TransferManagedStageV1[] Stages,
    string Allocated, string Completed, string Unknown,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TransferPlanningReceiptV1[]? Planning = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? AuthorId = null);
public sealed record TransferPlanningReceiptV1(Guid Tenant, TransferDeploymentV1 Deployment, Guid RequestId,
    Guid StageId, Guid EventId, ReturnStockReceiptRefV1 Receipt, string ReceiptDigest, string State);
public sealed record TransferManagedResultV1(Guid OperationId, TransferManagedViewV1 Request,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Outcome = null);

// 由签发方在本机同一工作单元内查当前原件。客户端不能提供签发结果或领退料判定。
internal sealed record TransferManagedRuleV1(Guid Tenant, TransferDeploymentV1 Deployment, string Kind,
    TransferManagedRouteV1 Route, InventoryIdentityRefV1 Catalogue, string Quantity, Guid[] StockRows,
    DateTimeOffset ValidUntil, MatEvidence? MatLink = null, TransferStockIdentityV1? Identity = null,
    string PreviousVersion = "0");
internal interface ITransferManagedRulesV1
{
    Task<TransferManagedRuleV1?> CurrentAsync(CP6Context db, OperationsAccessV1 reader, Guid id, CancellationToken ct);
}
