using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;

namespace CP6.Core.Services.Space;

internal sealed record PublicationClaimV1(PublicationDeliveryResult Delivery, Guid ClaimId, long Revision,
    long Generation, Guid? SandboxId, EngineeringSourceRefV1 Authorization, string EventDigest,
    SpaceTargetDefinitionV1 Definition, SpaceTargetPrecheckV1 Cut, SpacePublicationEnvelopeV1 Envelope);

public sealed partial class SpacePublicationParticipant
{
    private sealed record ClaimRow(Guid Id, long Revision, byte[] Body);

    // 仓库只复核认领当时的原件，不以今天的发送批准代替历史认领，也不倒取源写锁。
    internal async Task<PublicationClaimV1> ReadClaimOwnedAsync(OperationsAccessV1 access, Guid warehouse,
        SpaceNonReceiptCommandV1 command, CancellationToken ct)
    {
        access.RequireLocationTransaction(db);
        var slot = await SlotAsync(command.DeliveryId, ct);
        if (slot is not { Committed: true } || slot.Warehouse != warehouse) throw Hidden();
        var attempt = await Attempts().SingleOrDefaultAsync(a => a.Attempt == command.AttemptId
            && a.Delivery == command.DeliveryId && a.Committed, ct);
        if (attempt == null) throw Hidden();
        if (attempt.State != "QUEUED") throw Conflict();
        var origin = await db.Database.SqlQuery<DeliveryOrigin>($"""
            SELECT site_id AS "Site",model_id AS "Model",version_id AS "Version"
            FROM cp6_space_publication_v1.seals WHERE tenant_id={Tenant} AND publication_id={attempt.Publication}
              AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct) ?? throw Unavailable();
        var (site, model, version) = origin;
        await RequireDeliveryHistoryAsync(site, model, version, attempt.Publication, attempt.Target, ct);
        var source = await FrozenSourceAsync(site, model, version, attempt.Publication, attempt.Target, ct, registered: true);
        var queued = await VerifyAttemptAsync(site, model, version, source, slot, attempt, ct);
        var progress = await ProgressAsync(queued, ct);
        var current = progress.Current;
        if (current.TransportState is not ("UNKNOWN" or "RECEIVED")) throw Conflict();
        if (current.ConsumerLocator != new PublicationConsumerLocator(warehouse, command.ConsumerOperationId,
                command.PrecheckId, command.Alias) || current.RawSha != command.RawSha || current.ByteLength != command.ByteLength)
            throw Conflict();

        var claim = await db.Database.SqlQuery<ClaimRow>($"""
            SELECT event_id AS "Id",revision AS "Revision",body AS "Body"
            FROM cp6_space_publication_v1.delivery_events
            WHERE tenant_id={Tenant} AND delivery_id={current.DeliveryId} AND attempt_id={current.AttemptId}
              AND kind='CLAIM' AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct) ?? throw Unavailable();
        var journal = await new MainOwnerOperationJournalV1(db).ReadCommitted(EventOwner, claim.Id, ct);
        var expected = new { claim.Revision, TransportState = "UNKNOWN", WmsAdoption = "UNKNOWN" };
        var grant = progress.Grant;
        var approval = grant.Approval;
        var binding = approval.Body.Binding;
        var fence = grant.Fence;
        var request = Decode<DeliveryInput>(attempt.Request).Request;
        var snapshot = Decode<SnapshotProof>(source.Snapshot);
        var seal = source.Seal;
        var basis = new DeliveryApprovalBinding(Tenant, scope.EnvironmentId, binding.SandboxId, attempt.Actor,
            binding.SenderId, request.ContextRef, request.AdapterRef, site, current.PublicationId,
            seal.BindingId, source.Approval.Decision, seal.IntentDigest, source.Approval.Binding.Targets.Single(),
            current.IntentDigest, current.RawSha, current.ByteLength, current.ConsumerLocator, Digest(source.Snapshot),
            seal.ManifestDigest, seal.MemberManifestDigest, current.SemanticDigest);
        if (claim.Id == Guid.Empty || journal == null || !Matches(journal, claim.Body) ||
            !journal.Result.AsSpan().SequenceEqual(Encode(expected)) || Decode<TransportEvent>(claim.Body).Authorization != grant ||
            binding != basis || !scope.HasDeploymentEnvironment || binding.SandboxId == Guid.Empty ||
            binding.SenderId == Guid.Empty || approval.Body.Issuer != SourceOwner || approval.Body.Audience != "SOURCE_DELIVER" ||
            !Ref(approval.Decision, SourceOwner) || approval.Decision.Id == binding.Freeze.Id ||
            approval.Decision.Digest != Digest(Encode(approval.Body)) || approval.Body.Generation <= 0 ||
            fence.Generation != approval.Body.Generation || fence.Revoked || !fence.ProtectionAvailable ||
            fence.RequesterId != attempt.Actor || fence.SenderId != binding.SenderId || fence.ReceiverId == Guid.Empty ||
            fence.Capability != SpaceBinAdoptionParticipantV1.Capability) throw Unavailable();
        return new(current, claim.Id, claim.Revision, fence.Generation, binding.SandboxId, approval.Decision,
            Digest(claim.Body), snapshot.Definition, snapshot.Cut, source.Envelope);
    }
}
