using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using CP6.Platform.Messaging.NativeContracts;

namespace CP6.Core.Services.Mes;

// 一项义务只指向一个已登记的工单根和一份完整制造快照。范围取自原意图，不能由发送方扩大。
public sealed record WorkOrderTechnicalScopeV1(Guid TenantId, Guid EnvironmentId, string EvidenceMode,
    Guid RootId, EngineeringSourceRefV1 Snapshot, Guid DispatchId, string DispatchDigest,
    ReleaseUseRef Site, ReleaseUseRef Baseline, string ManifestDigest, ReleaseUseRef Configuration,
    ReleaseUseTechnical Technical, string Purpose, ReleaseUseRef Authorization, ReleaseReservationRef Reservation,
    string From, string To, string Unit)
{
    internal static WorkOrderTechnicalScopeV1 FromIntake(WorkOrderIntakeReceiptV1 receipt, WorkOrderManufacturingSnapshotV1 snapshot)
    {
        var source = snapshot.Source;
        var context = source.ExpectedScope;
        var original = snapshot.Reservation;
        var reference = WorkOrderReleaseIdentityV1.Snapshot(new(receipt.WorkOrderId, receipt.SnapshotId, receipt.SnapshotDigest, []));
        return new(context.TenantId, context.EnvironmentId, context.EvidenceMode, receipt.WorkOrderId, reference,
            source.DispatchId, source.DispatchDigest, original.Site, original.Baseline, original.ManifestDigest,
            original.Configuration, original.Technical, source.Purpose, original.Authorization, original.Reference,
            source.ScopeFrom, source.ScopeTo, source.Unit);
    }
}

public sealed record WorkOrderAdoptionDefinitionV1(string Owner, string Responsibility, string Event,
    string Granularity, string Coverage, string CloseCondition, string NewObjects, bool Required);

public sealed record WorkOrderTechnicalNoticeV1(string Contract, string Sender, Guid ReleaseId, int Revision,
    Guid TargetId, int ScopeVersion, Guid DeliveryId, WorkOrderTechnicalScopeV1 Scope, DateTimeOffset From,
    DateTimeOffset Until, string Requirements, string Reason, WorkOrderAdoptionDefinitionV1 Adoption)
{
    internal const string SenderOwner = "Main.Plm.TechnicalRelease.v1";
    internal const string Receiver = "Main.Mes.WorkOrderTechnicalInbox.v1";
    internal const string H45 = "PLM/LR02/PLM-BC-LR02-002/PLM-XIF-R01-017/H45/1";
    internal const string H46 = "PLM/LR02/PLM-BC-LR02-002/PLM-XIF-R01-019/H46/1";
    internal static readonly WorkOrderAdoptionDefinitionV1 Definition = new(Receiver, "工单技术责任人",
        "工单制造上下文固定本版技术依据", "工单根及其制造快照", "完整覆盖原工单范围",
        "原业务事件及版本、范围与当时前置经核实，未决后果已处理", "新增工单另建受控义务", true);

    internal static WorkOrderTechnicalNoticeV1 Create(Guid release, int revision, Guid target, int scopeVersion,
        Guid delivery, WorkOrderTechnicalScopeV1 scope, DateTimeOffset from, DateTimeOffset until, string requirements, string reason)
        => new(H45, SenderOwner, release, revision, target, scopeVersion, delivery, scope, from, until, requirements, reason, Definition);

    internal static WorkOrderTechnicalNoticeV1 Decode(byte[] bytes)
    {
        var raw = Cp6OriginalJson.Capture(bytes);
        var n = JsonSerializer.Deserialize<WorkOrderTechnicalNoticeV1>(raw.GetBytes());
        if (n is null || n.Sender != SenderOwner || n.Contract != H45 || n.Adoption != Definition ||
            n.ReleaseId == Guid.Empty || n.TargetId == Guid.Empty || n.DeliveryId == Guid.Empty ||
            n.Revision < 1 || n.ScopeVersion < 1 || n.ScopeVersion > n.Revision ||
            n.Scope?.Snapshot is null || n.Scope.RootId == Guid.Empty || n.Scope.Snapshot.Id == Guid.Empty ||
            n.Requirements is not ("ROUTING_DOCUMENTS" or "ROUTING_DOCUMENTS_MATERIALS") ||
            n.From >= n.Until || !ReleaseUsePolicy.Text(n.Reason) || !raw.Matches(MainOwnerOperationJournalV1.Encode(n)))
            throw new OrderPriceCorrectionException("TECHNICAL_DELIVERY_INVALID", 400);
        return n;
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderTechnicalResponseV1(Guid OperationId, Guid RootId, Guid DeliveryId,
    string PayloadDigest, int ExpectedVersion, string Action, string Reason);

public sealed record WorkOrderTechnicalReceiptV1(string Contract, string Owner, Guid ReleaseId, int Revision,
    Guid TargetId, int ScopeVersion, Guid DeliveryId, Guid RootId, string PayloadDigest, Guid OperationId,
    int Version, string State, string Reason, Guid ActorId, DateTimeOffset RecordedAt);

public sealed record WorkOrderTechnicalOriginalV1(WorkOrderTechnicalNoticeV1 Notice, WorkOrderTechnicalReceiptV1[] History,
    string Response, string Readiness, string? Blocker);
