using CP6.Core.Services.Wms;

namespace CP6.Core.Services.Pur;

public sealed record PoWorkParticipants(GoodsReceiptProviderV1 Receipts, InboundReceiptProtocolV1 Inbound);

internal sealed record PoDeliveryChange(string Quantity, DateOnly Date);
internal sealed record PoWorkItem(string ScheduleId, string PortionId, string Quantity, PoDeliveryChange[] Deliveries);
internal sealed record PoWorkInput(string Operation, string Kind, string WorkId, string RevisionId, string ExpectedVersion,
    string Reason, PoWorkItem[] Items);
internal sealed record PoWorkProof(RfqRef Reference, FulfilmentRefV1 ProposalRef, Guid OrderId, Guid RevisionId, Guid ReleaseId, string ProposalHash,
    string ScopeHash, string Decision, string Basis, DateTimeOffset ValidThrough);
internal sealed record PoWorkAlias(string Kind, Guid Key, string Digest);
internal sealed record PoStockAlias(string Producer, string Execution, Guid Operation, string Digest, string Proof);
internal sealed record PoArrivalScope(Guid Id, string Digest, PoWorkAlias[] Aliases);
internal sealed record PoPathPart(Guid Id, string ArrivalLine, FulfilmentRangeV1 ArrivalRange, Guid LineId, Guid ScheduleId,
    Guid PortionId, string PoQuantity, GoodsReceiptLineScopeV1 Scope, GoodsReceiptLineAmountsV1 Amounts);
internal sealed record PoReceiptPath(Guid ReceiptId, Guid ArrivalId, string IntentHash, string ScopeTag, string State,
    Guid? Permit, Guid? RequestId, Guid? InboundWorkId, Guid? StockOperation, Guid? CloseKey, string? CloseDigest,
    PoWorkAlias[] Aliases, PoStockAlias[] StockAliases, PoPathPart[] Parts);
internal sealed record PoWorkSource(Guid LineId, Guid ScheduleId, Guid PortionId, Guid ClaimId, Guid GrantId, long GrantVersion,
    Guid PrId, Guid PrLineId, Guid RootId, string SourceDigest, string UomCode, string Initial, string Effective, string Received,
    string InTransit, string Disposed, string Transferred, string OverExecution, string? Available, string State);
internal sealed record PoWorkHold(Guid PortionId, string From, string To);
internal sealed record PoTransfer(Guid FromPortion, Guid ToSchedule, Guid ToPortion, string Quantity, DateOnly Date);
internal sealed record PoWorkCut(PoWorkSource[] Items, PoArrivalScope[] Arrivals, PoReceiptPath[] Paths);
internal sealed record PoWorkState(Guid WorkId, Guid RevisionId, Guid ReleaseId, string Version, long Generation, string Kind,
    string Operation, string Phase, string Outcome, string SourceState, string ProposalHash, string ScopeHash, PoWorkInput Proposal,
    PoWorkHold[] Holds, PoWorkCut Frozen, PoWorkCut Current, string[] Dependencies, RfqRef[] Proofs, Guid? ApplicationId,
    Guid? SuccessorRevisionId, PoTransfer[] Transfers, PoSourceDisposition[] Dispositions, string? ReasonCode, string Reason);
internal sealed record PoFulfilmentView(Guid OrderId, Guid RevisionId, Guid ReleaseId, string Version, PoWorkSource[] Items,
    PoArrivalScope[] Arrivals, PoReceiptPath[] Paths, PoWorkState[] Works, string[] Actions);
