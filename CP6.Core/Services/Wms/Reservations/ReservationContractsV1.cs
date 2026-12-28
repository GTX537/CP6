using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed record RsvRange(string From,string To);
internal sealed record RsvDemand(string Owner,string DocumentId,string LineId,string LineageKey);
internal sealed record RsvShare(RsvDemand Identity,RsvRange Range,ReturnStockCodeV1 BaseUomRef);
internal sealed record RsvValidity(string Kind,DateTimeOffset ValidFrom,DateTimeOffset? ValidTo,FulfilmentRefV1 BasisRef);
internal sealed record RsvResidual(Guid OriginalRequestId,ReturnStockReceiptRefV1 OriginalOutcome,RsvRange Range);
internal sealed record RsvLot(string Kind,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string[]? LotIds);
internal sealed record RsvCustomer(string Kind,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FulfilmentRefV1? Reference,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FulfilmentRefV1? BasisRef);
internal sealed record RsvSource(string Schema,string Producer,string ReservationRequestId,string RequestVersion,
    FulfilmentRefV1 DemandRef,FulfilmentRefV1? ReleaseRef,RsvShare DemandShare,FulfilmentRefV1 SourceGrantRef,
    StockReservationDomainV1 Dimensions,string InputQuantity,ReturnStockCodeV1 InputUomRef,FulfilmentRefV1? ConversionRef,
    string RequestedBaseQuantity,string Mode,string PartialPolicy,string? MinAcceptQuantity,Guid[] WarehouseIds,
    RsvLot LotConstraint,string OutboundUse,RsvCustomer Customer,DateTimeOffset NeedAt,RsvValidity Validity,
    FulfilmentRefV1 PolicyDomainRef,RsvResidual? ResidualOf,FulfilmentRefV1 SourceControlRef,FulfilmentRefV1 AuthorityRef,bool Simulation);
internal sealed record RsvApproval(string ApprovalBusinessKey,FulfilmentRefV1 ApprovalRef,string ApprovalRevision,
    Guid TenantId,Guid SiteId,FulfilmentRefV1 PolicyDomainRef,Guid ActionId,string PlanDigest,string? BusinessDigest,
    string RequestedQuantity,string SelectedSpansDigest,FulfilmentRefV1 RoutePolicyRef,string SelectorRevision,
    ReturnStockScopeV1 SourceScope,FulfilmentRefV1 DemandRef,Guid? ClaimId,FulfilmentRefV1 Authority,RsvValidity Validity,
    FulfilmentRefV1? RevokeRef,FulfilmentRefV1? SupersedeRef);
internal sealed record RsvApproved(RsvApproval Snapshot,Guid Approver,bool Qualified,bool Revoked,bool Superseded);
internal sealed record RsvRule(int Rank,Guid[] WarehouseIds,string[]? Customers,string[]? Products,string? Prefix,
    FulfilmentRefV1? CodePolicy,string[]? Uses);
internal sealed record RsvRoute(FulfilmentRefV1 Reference,FulfilmentRefV1 Domain,string SelectorRevision,
    RsvValidity Validity,string Method,string WarehouseMode,string LotMode,string ManualMode,RsvRule[] Rules,
    string Fallback,Guid[] FallbackWarehouses,long MinimumShelfSeconds,FulfilmentRefV1 ShelfPolicy,bool Active);
internal sealed record RsvEligibility(Guid Root,Guid Row,Guid Warehouse,Guid Location,Guid Site,string? LotId,
    DateTimeOffset? ReceivedAt,string ExpiryKnowledge,DateTimeOffset? ExpiryAt,bool Serial,
    string Quality,FulfilmentRefV1 QualityRef,FulfilmentRefV1 LocationRef,FulfilmentRefV1 UseRef,
    ReturnStockCodeV1 Purpose,bool TechnicalUseAllowed,bool LocationReady);
internal sealed record RsvGrant(FulfilmentRefV1 Reference,RsvDemand Demand,ReturnStockCodeV1 Unit,
    string Granted,string Revision,RsvRange AuthorizedRange,bool LogicalAllowed,bool PartialAllowed);
internal sealed record RsvConversion(FulfilmentRefV1 Reference,ReturnStockCodeV1 From,ReturnStockCodeV1 To,
    string Numerator,string Denominator);

// 仅受信任的专业参加者构造。H17、源控制、切换范围和手选批准均须在调用方事务内锁定并在最终决定点重读。
internal sealed record RsvEvidence(CP6Context Db,IDbContextTransaction Transaction,Guid Tenant,Guid Actor,
    Guid Environment,string Mode,FulfilmentRefV1 Reference,RsvSource Request,RsvGrant Grant,
    FulfilmentRefV1 Current,ReturnStockScopeV1 Scope,FulfilmentRefV1 WriterFence,
    bool Readable,bool Active,bool Complete,bool KernelExclusive,bool ReleaseExempt,
    bool LogicalPolicy,bool PartialPolicy,RsvConversion? Conversion,RsvRoute? Route,
    string? ProductCode,FulfilmentRefV1? CodePolicy,RsvEligibility[] Eligibility,RsvApproved? Approval,
    bool SimulationEligibilityChange=false,bool SimulationStockReceipt=false,RsvWriterDirectory? Directory=null);

internal interface IReservationAuthorityV1 : IStockRestrictionSourceV1
{
    Task<RsvEvidence?> ResolveAsync(CP6Context db,OperationsAccessV1 actor,FulfilmentRefV1 source,
        string operation,FulfilmentRefV1? approval,bool forUpdate,CancellationToken ct);
}

internal sealed record RsvRequest(Guid Id,Guid Environment,string Mode,FulfilmentRefV1 Reference,
    RsvSource Source,ReturnStockScopeV1 Scope,RsvGrant Grant);
internal sealed record RsvAction(Guid Id,Guid RequestId,Guid? ReservationId,Guid ClaimId,string Kind,
    string Quantity,string Reason,Guid Actor,JsonElement Input,Guid? SuccessorOf=null);
internal sealed record RsvRejection(Guid ActionId,ReturnStockPlanRefV1 Intent,RsvIdentity Identity,
    ReturnStockPoolVersionV1 Expected,ReturnStockPoolVersionV1 Observed,JsonElement Result);
internal sealed record RsvPlanInput(Guid ClientPlanKey,string ExpectedActionRevision,string? ExpectedClaimRevision,
    FulfilmentRefV1? PolicyRef,ReturnStockSpanV1[]? ManualSelection);
internal sealed record RsvCandidate(string CandidateKey,Guid WarehouseId,Guid LocationId,string? LotId,
    ReturnStockSpanV1 Span,string AvailableForThisAction,string SelectedQuantity,int RouteRank,string LotSortKey,
    string ExpiryKnowledge,DateTimeOffset? ExpiryAt,DateTimeOffset? ReceivedAt,string Quality,string Disposition,string[] Reasons);
internal sealed record RsvDependency(string Kind,string Key,string Revision,string Digest);
internal sealed record RsvPlan(ReturnStockPlanRefV1 PlanRef,string BusinessDigest,RsvPlanInput Input,
    StockReservationPoolV1 Pool,string Granted,ReturnStockSpanV1[] Spans,RsvCandidate[] Candidates,
    RsvRoute? Route,FulfilmentRefV1? Decision,RsvDependency[] Dependencies,string? Block,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] RsvReleasePlan? Disposition=null);
internal sealed record RsvIdentity(StockSourceCanonicalV1 Locator,string WriteKind,string BusinessSchema,string BusinessDigest);
internal sealed record RsvPreparation(RsvPlan Plan,ReturnStockPlanRefV1 Intent,RsvIdentity Identity,
    StockActionDefinitionV1 Definition,StockActionInputV1 StockRequest,Guid Binding,Guid Command,
    RsvApproval? Approval,string? ApprovalDigest,string Reason);
internal sealed record RsvMap(RsvRange Demand,ReturnStockSpanV1? Span,Guid Event,Guid? Binding,Guid? Allocation);
internal sealed record RsvEffect(Guid ReservationId,Guid ActionId,StockControlReceiptV1 Stock,RsvMap[] Map,
    JsonElement Result,ReturnStockReceiptRefV1 Receipt);
internal sealed record RsvCommand(Guid Key,string Step,Guid Target,JsonElement Body);
