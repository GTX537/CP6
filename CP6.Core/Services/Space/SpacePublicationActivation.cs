using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;

namespace CP6.Core.Services.Space;

public sealed partial class SpacePublicationParticipant
{
    // 只有可信宿主可注入独立来源。正式宿主没有注册，沿原路径登记等待。
    internal IPublicationDeliveryOwner? DeliveryProvider { get; init; }

    private async Task RequireDeliveryModelAsync(DeliveryMaterial material, CancellationToken ct)
    {
        var d = material.Manifest.Design;
        var seal = material.Seal;
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(
              SELECT FROM public."Space_Model" m
              JOIN public."Space_ModelVersion" v ON v."TenantId"=m."TenantId" AND v."ModelId"=m."Id"
              JOIN cp6_space_gate_v1.bindings b ON b.tenant_id=m."TenantId" AND b.model_id=m."Id" AND b.version_id=v."Id"
              WHERE m."TenantId"={Tenant} AND m."SiteId"={d.SiteId} AND m."Id"={d.ModelId} AND v."Id"={d.VersionId}
                AND NOT m."IsDeleted" AND NOT v."IsDeleted" AND m."Mode"=1 AND m."CutoverState"=5
                AND m."CurrentPublishedVersionId" IS NOT DISTINCT FROM {seal.PreviousCurrent}
                AND v."Purpose"=0 AND v."Status"=2 AND v."ContentRevision"={seal.ContentRevision}
                AND v."ContentHash"={seal.ContentHash} AND v."ValidatedHash"=v."ContentHash"
                AND v."RuleSetVersion"={d.RuleSetVersion} AND v."WmsCapabilityHash"={d.CapabilityHash}
                AND b.site_id=m."SiteId" AND b.binding_id={seal.BindingId} AND b.publication_id={seal.PublicationId}
                AND b.publication_version::text={seal.PublicationVersion} AND b.gate_revision={seal.FreezeRevision}
                AND b.content_revision=v."ContentRevision" AND b.content_hash=v."ContentHash"
                AND b.validated_hash=v."ValidatedHash" AND b.rules=v."RuleSetVersion" AND b.capability_hash=v."WmsCapabilityHash"
                AND b.previous_current IS NOT DISTINCT FROM m."CurrentPublishedVersionId"
                AND b.recorded_xact<>pg_current_xact_id()) AS "Value"
            """).SingleAsync(ct)) throw new OrderPriceCorrectionException("SOURCE_DELIVERY_REVISION_STALE", 412);
    }

    private async Task RequireDeliveryWritersAsync(DeliveryMaterial material, CancellationToken ct)
    {
        var manifest = material.Manifest;
        var site = manifest.Design.SiteId;
        var warehouse = manifest.Cut.WarehouseId;
        var code = manifest.WarehouseCode;
        var binding = SpaceTargetAdoptionService.WriterBinding(
            new(scope.EnvironmentId, SandboxId == null ? "PRODUCTION" : "SIMULATION", SandboxId), Tenant, warehouse, code);
        // 旧发布按站点独占。保留未决和部分结果，不允许它们与新尝试并发进入同一仓库。
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE public."Space_PublishAttempt",public."Space_PublishBatch",
                cp6_space_bin_v1.protections,public."T_WmsFeatureFlag",cp6_wms_ctrl_v3.gates IN SHARE MODE
            """, ct);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(
              SELECT FROM public."Space_PublishAttempt" a WHERE a."TenantId"={Tenant} AND a."SiteId"={site}
                AND (a."OwnsPublishSlot" OR a."Status" NOT IN (5,6)
                  OR EXISTS(SELECT FROM public."Space_PublishBatch" b WHERE b."TenantId"=a."TenantId"
                      AND b."AttemptId"=a."Id" AND b."Status" IN (1,4,5)))
              ) AS "Value"
            """).SingleAsync(ct)) throw new OrderPriceCorrectionException("SOURCE_DELIVERY_LEGACY_BUSY", 409);
        if (await db.Database.SqlQuery<bool>($"""
              SELECT EXISTS(SELECT FROM cp6_space_bin_v1.protections g
                WHERE g.tenant_id={Tenant} AND g.warehouse_id={warehouse}
                  AND (g.epoch<>1 OR g.binding<>{JsonSerializer.Serialize(binding)}::jsonb
                    OR g.recorded_xact=pg_current_xact_id())) AS "Value"
            """).SingleAsync(ct)) throw new OrderPriceCorrectionException("SOURCE_DELIVERY_WRITER_BUSY", 409);
        if (!await new FeatureGate(db, scope.EnvironmentId).Installed(ct) ||
            await FeatureGate.Blocks(db, code, true, ct) || await FeatureGate.Blocks(db, code, false, ct))
            throw new OrderPriceCorrectionException("SOURCE_DELIVERY_WAREHOUSE_BLOCKED", 409);
    }

    private async Task HoldDeliveryHeadAsync(Guid delivery, CancellationToken ct)
    {
        var root = $"space-delivery:{Tenant:D}:{delivery:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({root},0));
            SELECT set_config('cp6.delivery_head',{root},true)
            """, ct);
    }

    private Task<bool> UsedDeliveryApprovalAsync(Guid delivery, Guid decision, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(
              SELECT FROM cp6_space_publication_v1.delivery_activations
              WHERE tenant_id={Tenant} AND delivery_id={delivery}
                AND convert_from(authorization_bytes,'UTF8')::jsonb->'Approval'->'Decision'->>'Id'={decision.ToString("D")}
              UNION ALL
              SELECT FROM cp6_space_publication_v1.delivery_events
              WHERE tenant_id={Tenant} AND delivery_id={delivery} AND kind='RENEW'
                AND convert_from(body,'UTF8')::jsonb->'Authorization'->'Approval'->'Decision'->>'Id'={decision.ToString("D")}
            ) AS "Value"
            """).SingleAsync(ct);

    private async Task AppendActivationAsync(AttemptRow attempt, byte[] proof, string sha, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.delivery_activations(tenant_id,delivery_id,attempt_id,attempt_revision,
                authorization_bytes,authorization_sha)
            VALUES({Tenant},{attempt.Delivery},{attempt.Attempt},{attempt.Revision},{proof},{sha});
            INSERT INTO cp6_space_publication_v1.delivery_observations(tenant_id,delivery_id,attempt_id,attempt_revision)
            VALUES({Tenant},{attempt.Delivery},{attempt.Attempt},{attempt.Revision})
            """, ct);
    }

    private async Task VerifyActivationAsync(DeliveryMaterial material, DeliveryAuthorization authorization,
        IPublicationDeliveryOwner provider, CancellationToken ct)
    {
        var result = material.Result;
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(
                SELECT FROM cp6_space_publication_v1.delivery_activations x
                JOIN cp6_space_publication_v1.delivery_observations q
                  USING(tenant_id,delivery_id,attempt_id,attempt_revision,recorded_xact)
                WHERE x.tenant_id={Tenant} AND x.delivery_id={result.DeliveryId} AND x.attempt_id={result.AttemptId}
                  AND x.attempt_revision={result.AttemptRevision} AND x.recorded_xact=pg_current_xact_id()
                  AND q.transport_state='QUEUED' AND x.authorization_bytes={Encode(authorization)}) AS "Value"
            """).SingleAsync(ct)) throw Unavailable();
        await RequireCurrentDeliveryAsync(material, ct);
        if (await ReadDeliveryApprovalAsync(material.Binding, provider, null, ct) != authorization)
            throw new OrderPriceCorrectionException(InvalidApproval, 409);
    }
}
