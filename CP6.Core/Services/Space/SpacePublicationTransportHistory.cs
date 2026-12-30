using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

public sealed partial class SpacePublicationParticipant
{
    private const string EventOwner = "Main.Space.DeliveryEvent.v1";
    private const string EventContract = "SPACE-DELIVERY-EVENT/1";
    private const string InvalidApproval = "SOURCE_DELIVERY_AUTHORIZATION_INVALID";
    private sealed record TransportEvent(Guid DeliveryId, Guid AttemptId, long Revision, string Kind,
        Guid RequesterId, Guid HandlerId, DeliveryAuthorization? Authorization, string? AuthorizationSha,
        SpaceDeliveryObservationV1? Result, SpaceCommandProofV1? CommandRef, string? ErrorCode);
    private sealed record EventRow(long Revision, string Kind, byte[] Body, Guid Handler, bool Complete);
    private sealed record Progress(PublicationDeliveryResult Current, DeliveryAuthorization Grant);

    private static OrderPriceCorrectionException StaleTransport() => new("RECOVERY_VERSION_STALE", 412);

    // 只恢复已提交的观察。双向核原日志，不能因归档缺尾行而退回可发送状态。
    private async Task<Progress> ProgressAsync(PublicationDeliveryResult queued, CancellationToken ct, long? through = null)
    {
        if (queued.TransportState != "QUEUED") throw StaleTransport();
        var delivery = queued.DeliveryId;
        var approval = await db.Database.SqlQuery<byte[]>($"""
            SELECT authorization_bytes AS "Value" FROM cp6_space_publication_v1.delivery_activations
              WHERE tenant_id={Tenant} AND delivery_id={delivery} AND attempt_id={queued.AttemptId}
                AND attempt_revision={queued.AttemptRevision} AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct) ?? throw Unavailable();
        var grant = Decode<DeliveryAuthorization>(approval);
        var binding = grant.Approval?.Body?.Binding;
        if (binding == null || grant.Fence == null || binding.TenantId != Tenant || binding.Consumer != queued.ConsumerLocator ||
            binding.RequesterId != queued.RequesterId || queued.RequesterId == Guid.Empty ||
            binding.PublicationId != queued.PublicationId || binding.IntentDigest != queued.IntentDigest ||
            binding.RawSha != queued.RawSha || binding.ByteLength != queued.ByteLength ||
            binding.SemanticDigest != queued.SemanticDigest || grant.Approval!.Decision != grant.Fence.Decision)
            throw Unavailable();
        var events = await db.Database.SqlQuery<EventRow>($"""
            WITH facts AS (
                SELECT * FROM cp6_space_publication_v1.delivery_events
                WHERE tenant_id={Tenant} AND delivery_id={delivery} AND attempt_id={queued.AttemptId}
                  AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ), history AS (
                SELECT operation_id,actor_id,object_ids,input_bytes,input_sha256,state,contract FROM cp6_main_owner_v1.operations
                WHERE tenant_id={Tenant} AND owner={EventOwner} AND object_ids[1]={delivery} AND object_ids[2]={queued.AttemptId}
                  AND xmin IS DISTINCT FROM pg_current_xact_id_if_assigned()::xid
            )
            SELECT coalesce(e.revision,0) AS "Revision",coalesce(e.kind,'') AS "Kind",coalesce(e.body,''::bytea) AS "Body",
                coalesce(j.actor_id,{Guid.Empty}) AS "Handler",
                (e.attempt_id={queued.AttemptId} AND j.object_ids=ARRAY[{delivery},{queued.AttemptId}]
                 AND j.contract={EventContract} AND j.state='COMMITTED' AND j.input_bytes=e.body
                 AND j.input_sha256=encode(sha256(e.body),'hex')) IS TRUE AS "Complete"
              FROM facts e FULL JOIN history j ON e.event_id=j.operation_id ORDER BY e.revision
            """).ToArrayAsync(ct);
        var progress = new Progress(queued, grant);
        foreach (var row in events)
        {
            if (!row.Complete) throw Unavailable();
            if (row.Revision > through) break;
            var change = Decode<TransportEvent>(row.Body);
            if (row.Revision != change.Revision || row.Kind != change.Kind || row.Handler != change.HandlerId ||
                !Encode(change).AsSpan().SequenceEqual(row.Body)) throw Unavailable();
            progress = Advance(progress, change);
        }
        return progress;
    }

    private static Progress Advance(Progress prior, TransportEvent e)
    {
        var r = prior.Current;
        if (e.DeliveryId != r.DeliveryId || e.AttemptId != r.AttemptId || r.AttemptRevision == long.MaxValue ||
            e.RequesterId != r.RequesterId || e.HandlerId == Guid.Empty ||
            e.Kind is "CLAIM" or "RENEW" or "PAUSE" && e.RequesterId != e.HandlerId ||
            e.CommandRef != null && (e.Result == null || e.CommandRef.OperationId == Guid.Empty ||
                !SpaceAdoptionWireV1.Hash(e.CommandRef.Digest)) ||
            (e.CommandRef != null) != (e.Result?.CommandDisclosure != null) ||
            e.Result != null && r.CommandRef != null && e.CommandRef == null ||
            e.Revision != r.AttemptRevision + 1 || (e.Kind is "RENEW" or "CLAIM") != (e.Authorization != null) ||
            (e.Kind == "OBSERVE") != (e.Result != null) ||
            (e.Kind is "PAUSE" or "UNAVAILABLE" or "CLAIM") != !string.IsNullOrEmpty(e.ErrorCode))
            throw Unavailable();
        if (e.Authorization is { } grant && (e.AuthorizationSha != Digest(Encode(grant)) ||
            grant.Approval?.Body?.Binding != prior.Grant.Approval.Body.Binding ||
            grant.Approval!.Decision != grant.Fence?.Decision ||
            (e.Kind == "CLAIM" ? grant != prior.Grant : grant.Approval.Decision.Id == prior.Grant.Approval.Decision.Id)))
            throw Unavailable();
        var state = (r.TransportState, e.Kind) switch
        {
            ("QUEUED", "PAUSE") => "PAUSED",
            ("PAUSED", "RENEW") => "QUEUED",
            ("QUEUED" or "PAUSED", "STOP") => "STOPPED",
            ("QUEUED", "CLAIM") => "UNKNOWN",
            ("UNKNOWN" or "RECEIVED", "UNAVAILABLE") => r.TransportState,
            ("UNKNOWN" or "RECEIVED", "OBSERVE") when CanObserve(r, e.Result!) => "RECEIVED",
            _ => throw Unavailable()
        };
        return new(r with { AttemptRevision = e.Revision, TransportState = state, WmsResult = e.Result ?? r.WmsResult,
            ObserverId = e.Result == null ? r.ObserverId : e.HandlerId,
            CommandRef = e.CommandRef ?? r.CommandRef, ErrorCode = e.ErrorCode }, e.Authorization ?? prior.Grant);
    }

    private static bool CanObserve(PublicationDeliveryResult r, SpaceDeliveryObservationV1 view)
    {
        var old = r.WmsResult;
        if (view.Transport != "RECEIVED" || view.Plan is not { } plan || plan.CanonicalId == Guid.Empty ||
            plan.ConsumerOperationId != r.ConsumerLocator.OperationId || plan.PrecheckId != r.ConsumerLocator.PrecheckId ||
            plan.WarehouseId != r.ConsumerLocator.WarehouseId || plan.RawDigest != r.RawSha ||
            plan.SemanticDigest != r.SemanticDigest || plan.Definition?.Id != r.TargetId ||
            (view.State == "APPLIED") != (view.Receipt != null) || (view.State == "SEALED_NO_EFFECT") != (view.Closure != null))
            return false;
        if (old == null) return true;
        if (!Encode(old.Plan).AsSpan().SequenceEqual(Encode(plan)) ||
            old.Receipt != null && !Encode(old.Receipt).AsSpan().SequenceEqual(Encode(view.Receipt)) ||
            old.Closure != null && old.Closure != view.Closure ||
            old.PostCommit is "CONFIRMED" or "RELEASED" && old.PostCommit != view.PostCommit) return false;
        return old.State switch
        {
            "OPEN" => true,
            "PREPARING" => view.State != "OPEN",
            "READY" => view.State is "READY" or "APPLIED" or "SEALED_NO_EFFECT",
            _ => old.State == view.State
        };
    }

    private async Task<Progress> AppendTransportAsync(OperationsAccessV1 access, Progress progress, string kind,
        DeliveryAuthorization? grant, SpaceDeliveryProofV1? result, string? error, CancellationToken ct)
    {
        var r = progress.Current;
        if (r.AttemptRevision == long.MaxValue) throw Unavailable();
        var change = new TransportEvent(r.DeliveryId, r.AttemptId, r.AttemptRevision + 1, kind, r.RequesterId,
            access.ActorId, grant, grant == null ? null : Digest(Encode(grant)), result?.Observation, result?.CommandRef, error);
        var next = Advance(progress, change);
        var id = Guid.NewGuid();
        var bytes = Encode(change);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.delivery_events(tenant_id,delivery_id,attempt_id,revision,event_id,kind,body)
            VALUES({Tenant},{r.DeliveryId},{r.AttemptId},{change.Revision},{id},{kind},{bytes})
            """, ct);
        await new MainOwnerOperationJournalV1(db).Store(EventOwner, EventContract, id, access.ActorId, bytes,
            new { change.Revision, next.Current.TransportState, next.Current.WmsAdoption }, [r.DeliveryId, r.AttemptId],
            new { kind, change.RequesterId, change.HandlerId, r.IntentDigest, r.ConsumerLocator, change.Revision,
                change.AuthorizationSha, error }, ct);
        access.AtCommit(async final =>
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_space_publication_v1.delivery_events
                  WHERE tenant_id={Tenant} AND delivery_id={r.DeliveryId} AND attempt_id={r.AttemptId}
                    AND event_id={id} AND body={bytes} AND recorded_xact=pg_current_xact_id()) AS "Value"
                """).SingleAsync(final)) throw Unavailable();
            await RequireAsync(access.ActorId, true, final, seal: true);
        });
        return next;
    }

    private async Task<PublicationDeliveryResult> CurrentTransportAsync(PublicationDeliveryResult original, CancellationToken ct)
    {
        if (original.TransportState != "QUEUED") return original;
        var current = (await ProgressAsync(original, ct)).Current;
        if (current.WmsResult is { } view)
        {
            var authority = await owner.AuthorityAsync(OperationsOwnerV1.Location, "query", ct);
            var access = new OperationsAccessV1(db, owner, authority);
            var reader = await targets.OpenAdoptionReader(access, original.ConsumerLocator.WarehouseId, ct);
            await reader.Definition(view.Plan.Definition, ct);
            if (view.Receipt != null) await reader.Locations(view.Plan.Members.Select(m => m.LocationId).ToArray(), ct);
            await owner.ValidateFinalAuthorityAsync(access, access.ActorId, ct);
            // 历史事件的本人说明只适用于当时的核验人，后来的读者不能继承。
            if (view.CommandDisclosure != null && access.ActorId != current.ObserverId)
                current = current with { WmsResult = view with { CommandDisclosure = "非本人，不披露" } };
        }
        return current;
    }
}
