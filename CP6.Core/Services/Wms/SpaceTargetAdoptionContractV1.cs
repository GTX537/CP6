using System.Text.Json.Serialization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using EI = CP6.Core.Services.Wms.ExecutionIntentStoreV1;

namespace CP6.Core.Services.Wms;

// 发布、准确批准与保护只通过专业来源交接。浏览器仅能引用已接收的本地原件。
internal sealed record SpaceTransportPartV1(int Ordinal, int Total, byte[] Bytes);
internal sealed record SpaceDeliveryV1(Guid OperationId, Guid PrecheckId, string Alias, string RawDigest, SpaceTransportPartV1[] Parts);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SpaceNonReceiptCommandV1(Guid OperationId, Guid DeliveryId, Guid AttemptId,
    Guid ConsumerOperationId, Guid PrecheckId, string Alias, string RawSha, int ByteLength);

public sealed record SpaceNonReceiptProofV1(string Version, Guid TenantId, Guid EnvironmentId, Guid? SandboxId,
    Guid WarehouseId, SpaceNonReceiptCommandV1 Command, Guid ClaimId, long ClaimRevision, long Generation,
    EngineeringSourceRefV1 Authorization, string EventDigest, EngineeringSourceRefV1 Site,
    EngineeringSourceRefV1 Definition, string MemberManifestDigest, string CutDigest, string SemanticDigest,
    string Slot, Guid IssuerId);

public sealed record SpaceNonReceiptViewV1(string State, bool Effective, SpaceNonReceiptProofV1? Proof = null,
    Guid? CanonicalId = null, string? Reason = null)
{
    public bool RedispatchAllowed => false;
}
internal sealed record SpaceManifestItemV1(Guid SourceId, string Action, string Revision, string Code, string Path, string Attributes);
internal sealed record SpacePublicationV1(string SchemaVersion, Guid TenantId, string System, string Namespace,
    EngineeringSourceRefV1 Site, Guid SourceId, string PublicationRef, string PublicationVersion,
    string SourceRevision, string Layout, string BaseLayout, Guid? BaseReceipt, EngineeringSourceRefV1 Definition,
    EngineeringSourceRefV1 Approval, EngineeringSourceRefV1? Partition, Guid[] Members, string[] Dependencies,
    string Kind, SpaceManifestItemV1[] Items, string PlanHash, string ProducerRequestDigest, string ProducerIntentDigest);
internal sealed record SpacePublicationEnvelopeV1(SpacePublicationV1 Publication, string ContentDigest,
    string ManifestDigest, string MemberManifestDigest);
internal sealed record SpacePublicationAuthorityV1(Guid TenantId, Guid ActorId, string Audience, EngineeringSourceRefV1 Site,
    EngineeringSourceRefV1 Definition, EngineeringSourceRefV1 Approval, EngineeringSourceRefV1? Partition,
    string RawDigest, DateTimeOffset ExpiresAt);
internal sealed record SpaceGuardRequestV1(Guid TenantId, Guid CanonicalId, EI.Binding Binding, EI.ActionView Action,
    EngineeringSourceRefV1? Decision);
internal sealed record SpaceGuardResponseV1(EI.OwnerOutcome Outcome, EngineeringSourceRefV1? Decision, DateTimeOffset ExpiresAt);

internal interface ISpaceAdoptionSourceV1
{
    Guid? SandboxId { get; }
    // 只参加本库原生事务，锁住已提交的准确发布、分区、批准和该执行的保护。不得在这里发起运输。
    Task<SpacePublicationAuthorityV1?> CurrentOwnedAsync(OperationsAccessV1 access, Guid tenant, Guid actor,
        string rawDigest, CancellationToken ct);
    Task<bool> GuardCurrentOwnedAsync(OperationsAccessV1 access, Guid tenant, Guid executionId,
        string candidateDigest, string scopeDigest, EngineeringSourceRefV1 guard, CancellationToken ct);
    // 按原动作回读外部回执，不能把外形合法的引用直接记为已确认。
    Task<bool> MatchesOutcomeOwnedAsync(OperationsAccessV1 access, SpaceGuardRequestV1 request,
        SpaceGuardResponseV1 response, CancellationToken ct);
    // 在本地事务外按 Prepare.RequestKey / Action.Id 先查原件，必要时同键重送。释放须永久封原准备键。
    Task<SpaceGuardResponseV1?> DispatchAsync(SpaceGuardRequestV1 request, CancellationToken ct);
}

// 仅具备封存原件读权的来源可声明两套版本。没有证据时不能退回到数字碰巧相等的旧协议。
internal sealed record SpaceBoundRevisionV1(string LegacyPublishVersion, string SourceLocationRevision,
    string NativeEtag, SpaceManifestItemV1? Retained);

internal interface IBoundSpaceAdoptionSourceV1 : ISpaceAdoptionSourceV1
{
    Task<IReadOnlyDictionary<Guid, SpaceBoundRevisionV1>> RevisionsOwnedAsync(OperationsAccessV1 access,
        SpaceDeliveryV1 delivery, SpaceTargetPrecheckV1 cut, CancellationToken ct);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SpaceAdoptionStepV1(string Kind, Guid AttemptId, string AttemptRevision, string ExecutionRevision);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SpaceAdoptionCommandV1(Guid OperationId, Guid CanonicalId, string SemanticDigest,
    SpaceAdoptionStepV1 Step, string Etag);
public sealed record SpaceAdoptionHeadersV1(Guid Target, Guid OperationId, string? Tag);
public sealed record SpaceAdoptionRegistrationV1(Guid WarehouseId, SpaceAdoptionCommandV1 Command,
    string Registration, SpaceAdoptionViewV1? Result = null, string? Reason = null);

public sealed record SpaceAdoptionLineV1(Guid SourceId, Guid LocationId, string Mode, string Code, string Revision,
    string Change, string? PlannedCode, int? Level, Guid? ParentId, EngineeringSourceRefV1 Mapping);
public sealed record SpaceAdoptionPlanV1(Guid WarehouseId, Guid CanonicalId, Guid ConsumerOperationId, Guid PrecheckId,
    EngineeringSourceRefV1 Site, EngineeringSourceRefV1 Definition, string PublicationRef, string PublicationVersion,
    string Layout, string BaseLayout, Guid? BaseReceipt, string Kind, string RawDigest, string SemanticDigest,
    string MemberManifestDigest, string CutDigest, SpaceAdoptionLineV1[] Members);
public sealed record SpaceAdoptionWriteV1(Guid SourceId, Guid LocationId, Guid OperationId, string Action,
    string Effect, string LocationEtag, string BinDigest, string NativeDigest);
public sealed record SpaceAdoptionReceiptV1(EngineeringSourceRefV1 Reference, Guid CanonicalId, Guid ExecutionId,
    string SemanticDigest, string WriteSetDigest, SpaceAdoptionWriteV1[] WriteSet);
public sealed record SpaceAdoptionViewV1(SpaceAdoptionPlanV1 Plan, string Transport, string Check, string State,
    string PostCommit, string Etag, SpaceAdoptionStepV1? Next, SpaceAdoptionStepV1? Abandon,
    SpaceAdoptionReceiptV1? Receipt, EngineeringSourceRefV1? Closure, SpaceAdoptionCommandV1? Command)
{
    public bool AdmissionGrant => false;
    public string Runtime => "UNPROVEN";
}

internal sealed record SpaceAdoptionOriginalV1(SpaceAdoptionPlanV1 Plan, SpacePublicationEnvelopeV1 Envelope,
    SpaceTargetPrecheckV1 Cut, string WarehouseCode, string[] Dependencies, string Check,
    EI.Space Space, Guid PublicationId, Guid ExecutionId, string ScopeDigest);
internal sealed record SpaceAdoptionDecisionV1(SpaceAdoptionReceiptV1? Receipt, EngineeringSourceRefV1? Closure);
