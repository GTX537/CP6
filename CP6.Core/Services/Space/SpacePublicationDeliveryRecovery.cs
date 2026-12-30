using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

public sealed partial class SpacePublicationParticipant
{
    private sealed record SlotRow(Guid Publication, Guid Target, Guid Delivery, Guid ConsumerOperation, Guid Warehouse,
        Guid Precheck, string Alias, byte[] Raw, string Sha, int Length, string Locator, string Content,
        string Semantic, string SemanticVersion, string Intent, bool Committed);
    private sealed record AttemptRow(Guid Publication, Guid Target, Guid Delivery, Guid Attempt, long Revision,
        string Key, Guid Actor, byte[] Request, string Digest, string Canonicalization, string State, bool Committed);

    public Task<Guid> VersionForDeliveryAsync(Guid delivery, CancellationToken ct) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT s.version_id AS "Value" FROM cp6_space_publication_v1.outbox o
            JOIN cp6_space_publication_v1.seals s USING(tenant_id,publication_id,recorded_xact)
            WHERE o.tenant_id={Tenant} AND o.delivery_id={delivery}
              AND o.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);

    private Task<SlotRow?> SlotAsync(Guid delivery, CancellationToken ct) =>
        db.Database.SqlQuery<SlotRow>($"""
            SELECT publication_id AS "Publication",target_id AS "Target",delivery_id AS "Delivery",
                consumer_operation_id AS "ConsumerOperation",warehouse_id AS "Warehouse",precheck_id AS "Precheck",
                consumer_alias AS "Alias",raw AS "Raw",raw_sha AS "Sha",byte_length AS "Length",
                storage_locator AS "Locator",content_digest AS "Content",semantic_digest AS "Semantic",
                semantic_version AS "SemanticVersion",intent_digest AS "Intent",
                recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Committed"
            FROM cp6_space_publication_v1.deliveries WHERE tenant_id={Tenant} AND delivery_id={delivery}
            """).SingleOrDefaultAsync(ct);

    private IQueryable<AttemptRow> Attempts() => db.Database.SqlQuery<AttemptRow>($"""
        SELECT publication_id AS "Publication",target_id AS "Target",delivery_id AS "Delivery",
            attempt_id AS "Attempt",attempt_revision AS "Revision",operation_key AS "Key",actor_id AS "Actor",
            request AS "Request",request_digest AS "Digest",canonicalization_version AS "Canonicalization",
            transport_state AS "State",recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Committed"
        FROM cp6_space_publication_v1.delivery_attempts WHERE tenant_id={Tenant} AND operation_kind='SOURCE_DELIVER'
        """);

    private static Guid[] Objects(Guid site, Guid model, Guid version, AttemptRow attempt) =>
        [site, model, version, attempt.Publication, attempt.Target, attempt.Delivery, attempt.Attempt];

    // 日志保留固定结果和原件定位。原字节只从交付槽读取，任何摘要或长度不符都不回退到日志重建。
    private static object Evidence(PublicationDeliveryResult r) => new
    {
        r.OperationKind, r.TargetKey, r.OperationKey, r.RequestDigest, r.IntentDigest, r.PublicationId, r.TargetId,
        r.DeliveryId, r.AttemptId, r.AttemptRevision, r.TransportState, r.ConsumerLocator, r.StorageLocator,
        r.RawSha, r.ByteLength, r.ContentDigest, r.SemanticDigest, r.SemanticVersion
    };

    private PublicationDeliveryResult Materialize(DeliverySource source, SlotRow slot, AttemptRow attempt)
    {
        if (slot.Delivery != source.DeliveryId || slot.Delivery != attempt.Delivery ||
            slot.Target != attempt.Target || slot.Publication != attempt.Publication ||
            slot.ConsumerOperation == Guid.Empty || slot.Warehouse != source.Warehouse ||
            slot.Precheck != source.Precheck || slot.Alias != source.Alias ||
            slot.Locator != $"cp6_space_publication_v1.deliveries/{Tenant:D}/{slot.Delivery:D}" ||
            slot.Length != source.Raw.Length || slot.Sha != source.RawSha || !slot.Raw.AsSpan().SequenceEqual(source.Raw) ||
            slot.Content != source.ContentDigest || slot.Semantic != source.SemanticDigest ||
            slot.SemanticVersion != "wms-intent-v1" || attempt.Canonicalization != DeliveryCanonical ||
            attempt.State != "HOLD_OWNER_GATE" || attempt.Attempt == Guid.Empty || attempt.Revision < 1)
            throw Unavailable();
        return new(slot.Publication, slot.Target, slot.Delivery, attempt.Attempt, attempt.Revision, attempt.Key,
            attempt.Digest, slot.Intent, new(slot.Warehouse, slot.ConsumerOperation, slot.Precheck, slot.Alias),
            slot.Locator, slot.Raw, slot.Sha, slot.Length, slot.Content, slot.Semantic, attempt.State);
    }

    private async Task<PublicationDeliveryResult> VerifyAttemptAsync(Guid site, Guid model, Guid version,
        DeliverySource source, SlotRow slot, AttemptRow attempt, CancellationToken ct, bool staged = false)
    {
        var result = Materialize(source, slot, attempt);
        var input = Decode<DeliveryInput>(attempt.Request);
        if (input.Version != DeliveryCanonical || input.PublicationId != slot.Publication || input.Request == null ||
            input.Request.TargetId != slot.Target || input.Request.ExpectedPublicationDigest != source.PublicationDigest ||
            DeliveryIntent(slot.Publication, input.Request, source) != slot.Intent) throw Unavailable();
        var journal = new MainOwnerOperationJournalV1(db);
        var entry = staged ? await journal.Read(DeliveryOwner, attempt.Attempt, ct)
            : await journal.ReadCommitted(DeliveryOwner, attempt.Attempt, ct);
        if (attempt.Committed == staged || !staged && !slot.Committed ||
            entry is not { State: "COMMITTED", Contract: DeliveryContract } || entry.Actor != attempt.Actor ||
            entry.Digest != attempt.Digest || !Matches(entry, attempt.Request) ||
            !entry.Objects.SequenceEqual(Objects(site, model, version, attempt)) ||
            !entry.Result.AsSpan().SequenceEqual(Encode(Evidence(result)))) throw Unavailable();
        return result;
    }

    public async Task<PublicationDeliveryResult?> LookupDeliveryAsync(Guid site, Guid model, Guid version,
        Guid publication, Guid target, string key, PublicationDeliveryRequest? request, CancellationToken ct)
    {
        var attempt = await Attempts().SingleOrDefaultAsync(x => x.Publication == publication && x.Target == target &&
            x.Key == key && x.Committed, ct);
        if (attempt == null) return null;
        var result = await RecoverDeliveryAsync(site, model, version, attempt, ct);
        if (request != null && !attempt.Request.AsSpan().SequenceEqual(DeliveryBytes(publication, request)))
            throw new OrderPriceCorrectionException("REQUEST_CONTENT_CONFLICT", 409);
        return result;
    }

    public async Task<PublicationDeliveryResult> DeliveryAsync(Guid site, Guid model, Guid version, Guid delivery,
        CancellationToken ct)
    {
        var attempt = await Attempts().Where(x => x.Delivery == delivery && x.Committed)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        if (attempt == null)
        {
            if ((await SlotAsync(delivery, ct))?.Committed == true) throw Unavailable();
            throw Hidden();
        }
        return await RecoverDeliveryAsync(site, model, version, attempt, ct);
    }

    private async Task<PublicationDeliveryResult> RecoverDeliveryAsync(Guid site, Guid model, Guid version,
        AttemptRow attempt, CancellationToken ct)
    {
        var slot = await SlotAsync(attempt.Delivery, ct) ?? throw Unavailable();
        var source = await FrozenSourceAsync(site, model, version, attempt.Publication, attempt.Target, ct);
        return await VerifyAttemptAsync(site, model, version, source, slot, attempt, ct);
    }
}
