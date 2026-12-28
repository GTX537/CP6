using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed record RsvSelection(string Kind,string Quantity,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ReturnStockSpanV1[]? Spans,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] RsvRange[]? DemandRanges);
internal sealed record RsvUseLeg(Guid BindingId,Guid? AllocationId,ReturnStockSpanV1[] Spans,string Quantity,
    FulfilmentRefV1 DemandSourceLineage);
internal sealed record RsvUseInput(string UseRequestKey,string Producer,Guid ReservationId,Guid ClaimId,string Action,
    FulfilmentRefV1 ExecutionIdentity,string ExpectedClaimRevision,FulfilmentRefV1 SourceDecisionRef,RsvUseLeg[] Legs);
internal sealed record RsvUse(Guid UseId,FulfilmentRefV1 Reference,RsvUseInput Input,RsvRange[] Demand,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FulfilmentRefV1? Roster=null);
// TF-RSV-MOVE-1 由专业来源在同一事务提供完整规范选择。原 RU01 报文不能自报成员或批准。
internal sealed record RsvUseStage(string PostingKind,StockPostingLineEffectV1[] Selection,RsvUseInput[] Claims);
internal sealed record RsvUseGroup(string Digest,RsvUseStage Stage,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FulfilmentRefV1? Roster=null);
internal sealed record RsvUseSlot(RsvUseInput Input,RsvRange[] Demand);
internal sealed record RsvUseLookup(string Producer,Guid ReservationId,Guid ClaimId,string UseRequestKey);
internal sealed record RsvUseRevision(Guid UseId,string ExpectedUseRevision);
internal sealed record RsvUseBatch(FulfilmentRefV1 ExecutionIdentity,RsvUseRevision[] Uses);
internal sealed record RsvUseProtection(FulfilmentRefV1 UseRef,string ExpectedUseRevision,string GroupDigest,string State);
internal sealed record RsvOutcomeInput(string ExpectedUseRevision,FulfilmentRefV1 SourceReceipt,
    ReturnStockReceiptRefV1? StockReceipt,string Outcome);

// 专业 Owner 必须按原执行身份查询或关闭所有别名，连同原始多腿意图和退拣依据返回。同一事务复核。
internal sealed record RsvUseFact(RsvUseInput Request,string State,FulfilmentRefV1? SourceReceipt,
    ReturnStockReceiptRefV1? StockReceipt,bool AllAliasesClosed,FulfilmentRefV1? Disposition,bool ServiceAuthorized);
// 退拣或撤销作业权可以晚于执行回执。专业 Owner 按处置引用提供当前原件，覆盖原执行的全部腿。
internal sealed record RsvUseDisposition(FulfilmentRefV1 Reference,RsvUseInput Execution,FulfilmentRefV1 SourceReceipt,
    ReturnStockReceiptRefV1 StockReceipt,ReturnStockScopeV1 Scope,RsvValidity Validity,bool Current);
internal sealed record RsvParticipant(string Channel,string Producer,FulfilmentRefV1 Registration,bool Fenced);
internal sealed record RsvParticipants(FulfilmentRefV1 Reference,RsvParticipant[] Members,bool Complete,bool LegacyExcluded);
internal sealed record RsvPermit(FulfilmentRefV1 Reference,string Operation,Guid RequestId,Guid ReservationId,Guid ClaimId,
    FulfilmentRefV1 DemandRef,ReturnStockScopeV1 Scope,ReturnStockCodeV1 Purpose,RsvSelection Selection,
    RsvRange[] Demand,RsvValidity Validity,bool Current);
internal sealed record RsvInspection(RsvEvidence Source,Guid ReservationId,Guid ClaimId,RsvParticipants Participants,
    FulfilmentRefV1 Control,RsvPermit? Permit,RsvUseFact[] Facts,bool Authorized,RsvUseDisposition[]? Dispositions=null,
    RsvUseStage? Stage=null);
internal interface IReservationDispositionAuthorityV1 : IReservationAuthorityV1
{
    Task<RsvInspection?> InspectAsync(CP6Context db,OperationsAccessV1 actor,RsvRequest request,
        Guid reservation,Guid claim,string operation,FulfilmentRefV1? decision,RsvUseInput[] uses,bool forUpdate,CancellationToken ct);
}

// 专业数量参加者只提供原件读门，实际登记、持久围栏和提交判定均由预留 Owner 核对。
internal interface IReservationUseParticipantV1
{
    IReservationDispositionAuthorityV1 ReservationAuthority { get; }
}

internal sealed record RsvStop(Guid Id,Guid ReservationId,Guid ClaimId,RsvRange[] Demand,string Kind,
    FulfilmentRefV1 Basis,RsvUse[] Uses,string Revision,RsvPermit? Decision);
internal sealed record RsvFence(Guid Id,Guid ActionId,Guid ClaimId,RsvSelection Selection,RsvRange[] Demand,
    string Revision,FulfilmentRefV1 Control,RsvParticipants Participants,FulfilmentRefV1 WriterFence,
    RsvUse[] Uses,RsvUseFact[] Observations,RsvPermit Permit);
internal sealed record RsvProofOutcome(FulfilmentRefV1 UseRef,string Outcome,FulfilmentRefV1 Receipt,
    ReturnStockReceiptRefV1? StockReceipt,FulfilmentRefV1? Disposition);
internal sealed record RsvProof(string Schema,Guid ClaimId,Guid ReleaseActionId,RsvSelection Selection,
    string GateKey,string GateRevision,FulfilmentRefV1 ParticipantSetRef,RsvProofOutcome[] Outcomes,
    string[] PendingUseKeys,ReturnStockScopeV1 Scope,FulfilmentRefV1 AuthorityRef,bool Complete);
internal sealed record RsvReleasePlan(RsvSelection Selection,RsvMap[] Selected,Guid[] Rows,RsvProof Proof,
    FulfilmentRefV1 NoFurtherUseRef,FulfilmentRefV1 ReleaseDecisionRef);
