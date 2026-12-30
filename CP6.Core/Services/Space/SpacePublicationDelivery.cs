using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublicationDeliveryRequest(Guid TargetId, string ExpectedPublicationDigest, string ContextRef,
    string Reason, string AdapterRef);

public sealed record PublicationConsumerLocator(Guid WarehouseId, Guid OperationId, Guid PrecheckId, string Alias);

public sealed record PublicationDeliveryResult(Guid PublicationId, Guid TargetId, Guid DeliveryId,
    Guid AttemptId, long AttemptRevision, string OperationKey, string RequestDigest, string IntentDigest,
    PublicationConsumerLocator ConsumerLocator, string StorageLocator, byte[] Raw, string RawSha, int ByteLength,
    string ContentDigest, string SemanticDigest, string TransportState)
{
    public string OperationKind => "SOURCE_DELIVER";
    public string TargetKey => SpacePublicationParticipant.DeliveryKey(PublicationId, TargetId);
    public long ExpectedAttemptRevision => AttemptRevision;
    public SpaceDeliveryObservationV1? WmsResult { get; init; }
    internal SpaceCommandProofV1? CommandRef { get; init; }
    internal Guid RequesterId { get; init; }
    internal Guid ObserverId { get; init; }
    public string WmsAdoption => WmsResult?.Check == "PARTIAL_LEGACY" ? "PARTIAL_LEGACY" : WmsResult?.State ?? "UNKNOWN";
    public string? ErrorCode { get; init; }
    public bool OriginalResultAvailable => WmsResult != null && ErrorCode == null;
    public string[] AllowedSteps => TransportState is "UNKNOWN" or "RECEIVED" &&
        WmsResult?.PostCommit is not ("CONFIRMED" or "RELEASED") ? ["QUERY_ORIGINAL"] : [];
    public string SemanticVersion => "wms-intent-v1";
    [JsonIgnore] public bool NewlyQueued { get; init; }
}

public sealed partial class SpacePublicationParticipant
{
    private const string DeliveryOwner = "Main.Space.SourceDeliver.v1";
    private const string DeliveryContract = "SPACE-SOURCE-DELIVER/1";
    private const string DeliveryCanonical = "space-source-deliver-request-v1";
    public static string DeliveryKey(Guid publication, Guid target) => $"source-delivery:{publication:D}:{target:D}";
    private static OrderPriceCorrectionException Unavailable() => new("SPACE_DELIVERY_ORIGINAL_UNAVAILABLE", 503);
    private sealed record DeliveryInput(string Version, Guid PublicationId, PublicationDeliveryRequest Request);
    private sealed record DeliverySource(Guid DeliveryId, byte[] Raw, string RawSha, string PublicationDigest,
        string ContentDigest, string SemanticDigest, Guid Warehouse, Guid Precheck, string Alias,
        PublicationSealResult Seal, PublicationApproval Approval, Guid SealOperation, byte[] Snapshot,
        SpacePublicationEnvelopeV1 Envelope);

    private static byte[] DeliveryBytes(Guid publication, PublicationDeliveryRequest request) =>
        Encode(new DeliveryInput(DeliveryCanonical, publication, request));

    private static string DeliveryIntent(Guid publication, PublicationDeliveryRequest request, DeliverySource source) =>
        Digest(Encode(new { version = "space-source-deliver-intent-v1", publication, request.TargetId,
            request.ExpectedPublicationDigest, request.ContextRef, request.AdapterRef, source.DeliveryId,
            source.RawSha, source.SemanticDigest, source.Warehouse, source.Precheck }));

    // 只从同次封存的整份信封和前检原文取数，不从当前设计、旧发布号或展示页重新渲染。
    private sealed record FrozenTarget(Guid Delivery, byte[] Raw, string Sha, byte[] Snapshot, byte[] Metadata);
    private sealed record SnapshotProof(SpaceTargetPrecheckV1 Cut, SpaceTargetDefinitionV1 Definition);
    private sealed record ImageProof(string SnapshotDigest, string ContentDigest);
    private sealed record SealIntentProof([property: JsonPropertyName("binding")] PublicationApprovalBinding Binding,
        PublicationDecisionRef SourceDecisionRef);

    private async Task<DeliverySource> FrozenSourceAsync(Guid site, Guid model, Guid version, Guid publication,
        Guid target, CancellationToken ct, bool registered = false)
    {
        var seal = await ReadSealAsync(site, model, version, ct);
        if (seal == null || seal.Publication != publication) throw registered ? Unavailable() : Hidden();
        // 新请求先核对封存的唯一目标。错误子键不能借另一个目标的原件故障探知登记状态。
        if (!registered && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_space_gate_v1.bindings
                WHERE tenant_id={Tenant} AND publication_id={publication} AND binding_id={seal.Binding}
                    AND version_id={version} AND cardinality(target_ids)=1 AND NOT ({target}=ANY(target_ids))
                    AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
                UNION ALL SELECT FROM cp6_space_publication_v1.targets
                WHERE tenant_id={Tenant} AND publication_id={publication} AND target_id<>{target}
                    AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct)) throw Hidden();
        var result = await VerifyOriginalAsync(seal, ct);
        var proof = Decode<SealIntentProof>(seal.Intent);
        var approval = Decode<PublicationApproval>(seal.Approval);
        var binding = proof.Binding;
        if (binding?.Targets is not [var basis] || basis == null || binding.Identity == null || binding.Frontier == null ||
            binding.TenantId != Tenant || binding.SiteId != site || binding.ModelId != model ||
            binding.Identity.VersionId != version || binding.Identity.PublicationId != publication ||
            proof.SourceDecisionRef == null || approval.Decision != proof.SourceDecisionRef ||
            !Encode(binding).AsSpan().SequenceEqual(Encode(approval.Binding))) throw Unavailable();
        if (basis.TargetId != target) throw registered ? Unavailable() : Hidden();
        var stored = await db.Database.SqlQuery<FrozenTarget>($"""
            SELECT o.delivery_id AS "Delivery",t.raw AS "Raw",t.raw_sha AS "Sha",
                t.snapshot AS "Snapshot",t.metadata AS "Metadata"
            FROM cp6_space_publication_v1.targets t JOIN cp6_space_publication_v1.outbox o
                USING(tenant_id,publication_id,target_id,recorded_xact)
            WHERE t.tenant_id={Tenant} AND t.publication_id={publication} AND t.target_id={target}
                AND NOT o.sendable AND t.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct) ?? throw Unavailable();
        var metadata = Decode<ImageProof>(stored.Metadata);
        var snapshot = Decode<SnapshotProof>(stored.Snapshot);
        var snapshotDigest = Digest(stored.Snapshot);
        if (metadata.SnapshotDigest != snapshotDigest ||
            binding.SourceIntentDigest != ApprovalIntentDigest(binding.Identity, binding.Frontier, basis,
                snapshotDigest, result.ManifestDigest, result.MemberManifestDigest) ||
            snapshot.Cut is not { State: "READY", Action: "ADOPT", Members: { Length: > 0 } } cut ||
            cut.OperationId == Guid.Empty || cut.WarehouseId == Guid.Empty || stored.Delivery == Guid.Empty ||
            cut.TargetId != target || !SpaceAdoptionWireV1.Hash(cut.CutDigest) || cut.CutDigest != basis.CutDigest ||
            snapshot.Definition is not { } definition || definition.WarehouseId != cut.WarehouseId ||
            definition.SiteId != site || definition.TargetId != target || definition.Definition != cut.Definition)
            throw Unavailable();

        PublicationWireImage image;
        try
        {
            image = PublicationWire.Read(new(stored.Delivery, cut.OperationId, result.PublicationRef,
                stored.Sha, [new(1, 1, stored.Raw)]));
        }
        catch (OrderPriceCorrectionException) { throw Unavailable(); }
        var envelope = image.Envelope;
        var p = envelope.Publication;
        if (p.TenantId != Tenant || p.SourceId != publication || p.PublicationRef != result.PublicationRef ||
            p.PublicationVersion != result.PublicationVersion || p.SourceRevision != SpaceAdoptionWireV1.Rev(result.SourceRevision) ||
            p.Layout != version.ToString("D") || p.Site.Id != site || p.Site != definition.Site ||
            p.Definition.Id != target || p.Definition != cut.Definition || p.Definition.Version != basis.DefinitionVersion ||
            p.Definition.Digest != basis.DefinitionDigest || p.BaseLayout != basis.Layout || p.BaseReceipt != basis.ReceiptId ||
            approval.Decision != new PublicationDecisionRef(p.Approval.Owner, p.Approval.Id, p.Approval.Version, p.Approval.Digest) ||
            envelope.ContentDigest != metadata.ContentDigest || envelope.ManifestDigest != result.ManifestDigest ||
            envelope.MemberManifestDigest != result.MemberManifestDigest || cut.Members.Any(m => m == null) ||
            !p.Members.Order().SequenceEqual(cut.Members.Select(m => m.SourceLocationId).Order())) throw Unavailable();
        return new(stored.Delivery, stored.Raw, stored.Sha, result.IntentDigest, envelope.ContentDigest,
            SpaceAdoptionWireV1.Semantic(p, cut), cut.WarehouseId, cut.OperationId, result.PublicationRef,
            result, approval, seal.Operation, stored.Snapshot, envelope);
    }

    // 只认延迟约束明确拒绝的提交。清理失败不改变第一项提交异常的含义。
    private static bool ApprovalExpiredAtCommit(OrderPriceCorrectionException error)
    {
        if (error.Message != "OPERATIONS_OUTCOME_UNKNOWN") return false;
        var cause = error.InnerException is AggregateException { InnerExceptions.Count: 2 } pair
            ? pair.InnerExceptions[0] : error.InnerException;
        return cause?.GetBaseException() is Npgsql.PostgresException
        {
            SqlState: "23514", MessageText: "SPACE_DELIVERY_APPROVAL_EXPIRED" or InvalidApproval
        };
    }

    public async Task<PublicationDeliveryResult> PrepareDeliveryAsync(Guid actor, Guid site, Guid model, Guid version,
        Guid publication, string key, PublicationDeliveryRequest request, CancellationToken ct)
    {
        try { return await RegisterDeliveryAsync(actor, site, model, version, publication, key, request, ct); }
        catch (OrderPriceCorrectionException error) when (ApprovalExpiredAtCommit(error))
        {
            throw new OrderPriceCorrectionException(InvalidApproval, 409, error);
        }
    }

    private Task<PublicationDeliveryResult> RegisterDeliveryAsync(Guid actor, Guid site, Guid model, Guid version,
        Guid publication, string key, PublicationDeliveryRequest request, CancellationToken ct) =>
        owner.ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true, async (access, t) =>
        {
            access.RequirePhysicalSiteSourceAccess(db);
            if (actor != access.ActorId) throw Hidden();
            await RequireAsync(actor, false, t);
            var provider = DeliveryProvider;
            // 授权路径先取租户目标，再进入模型根。未配置来源的原登记仍只需原来的共享锁。
            if (provider != null)
            {
                await new SpaceFrozenWriteGateService(db, owner).HoldRootsAsync(site, model, version, t);
                if (!await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM public."Space_Model" m JOIN public."Space_ModelVersion" v
                        ON v."TenantId"=m."TenantId" AND v."ModelId"=m."Id"
                        WHERE m."TenantId"={Tenant} AND m."SiteId"={site} AND m."Id"={model}
                          AND v."Id"={version} AND NOT m."IsDeleted" AND NOT v."IsDeleted") AS "Value"
                    """).SingleAsync(t)) throw Hidden();
            }
            else if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM public."Space_Model" WHERE "TenantId"={Tenant} AND "Id"={model}
                    AND "SiteId"={site} AND NOT "IsDeleted" FOR SHARE) AS "Value"
                """).SingleAsync(t) || !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM public."Space_ModelVersion" WHERE "TenantId"={Tenant} AND "Id"={version}
                    AND "ModelId"={model} AND NOT "IsDeleted" FOR SHARE) AS "Value"
                """).SingleAsync(t)) throw Hidden();
            var target = request.TargetId;
            var prior = await LookupDeliveryAsync(site, model, version, publication, target, key, request, t);
            if (prior != null) return prior;
            await RequireAsync(actor, true, t, seal: true);
            var source = await FrozenSourceAsync(site, model, version, publication, target, t);
            if (request.ExpectedPublicationDigest != source.PublicationDigest)
                throw new OrderPriceCorrectionException("SPACE_PUBLICATION_STALE", 412);
            var intent = DeliveryIntent(publication, request, source);
            var delivery = source.DeliveryId;
            var slot = await SlotAsync(delivery, t);
            var last = await Attempts().Where(x => x.Delivery == delivery).OrderByDescending(x => x.Revision)
                .FirstOrDefaultAsync(t);
            var restart = last?.State == "QUEUED";
            if (slot == null && last == null)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_space_publication_v1.deliveries(tenant_id,publication_id,target_id,delivery_id,
                        consumer_operation_id,warehouse_id,precheck_id,consumer_alias,raw,raw_sha,
                        content_digest,semantic_digest,intent_digest)
                    VALUES({Tenant},{publication},{target},{delivery},{Guid.NewGuid()},{source.Warehouse},
                        {source.Precheck},{source.Alias},{source.Raw},{source.RawSha},{source.ContentDigest},
                        {source.SemanticDigest},{intent})
                    """, t);
                slot = await SlotAsync(delivery, t) ?? throw Unavailable();
            }
            else
            {
                if (slot == null || last == null || !last.Committed || !slot.Committed || last.Revision == long.MaxValue)
                    throw Unavailable();
                var previous = await VerifyAttemptAsync(site, model, version, source, slot, last, t);
                if (slot.Intent != intent) throw new OrderPriceCorrectionException("SOURCE_INTENT_CONFLICT", 409);
                if (restart && (await ProgressAsync(previous, t)).Current.TransportState != "STOPPED")
                    throw new OrderPriceCorrectionException("SOURCE_DELIVERY_PENDING", 409);
            }
            var bytes = DeliveryBytes(publication, request);
            var attempt = new AttemptRow(publication, target, delivery, Guid.NewGuid(), (last?.Revision ?? 0) + 1,
                key, actor, bytes, Digest(bytes), DeliveryCanonical, "HOLD_OWNER_GATE", false);
            var result = Materialize(source, slot, attempt);
            DeliveryMaterial? material = null;
            DeliveryAuthorization? authorization = null;
            // 独立批准绑定已提交的原槽和消费者操作号。首次生成的定位不能在本事务内获批。
            if (provider != null && slot.Committed)
            {
                material = await BuildDeliveryMaterialAsync(site, model, version, source, result, actor, request, provider, t);
                await RequireCurrentDeliveryAsync(material, t);
                await HoldDeliveryHeadAsync(delivery, t);
                var head = await Attempts().Where(x => x.Delivery == delivery).OrderByDescending(x => x.Revision)
                    .FirstOrDefaultAsync(t);
                if (head == null || head.Attempt != last!.Attempt || !head.Committed || head.Revision != last.Revision)
                    throw Unavailable();
                authorization = await ReadDeliveryApprovalAsync(material.Binding, provider, null, t);
                if (authorization != null) result = result with { TransportState = "QUEUED", NewlyQueued = true };
            }
            // 显式停止封闭的是一次未发送的尝试。保留原槽，不能用旧票或新的等待登记覆盖停止事实。
            if (restart && (authorization == null ||
                await UsedDeliveryApprovalAsync(delivery, authorization.Approval.Decision.Id, t)))
                throw new OrderPriceCorrectionException(InvalidApproval, 409);
            var proof = authorization == null ? null : Encode(authorization);
            var authorizationSha = proof == null ? null : Digest(proof);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_space_publication_v1.delivery_attempts(tenant_id,publication_id,target_id,delivery_id,
                    operation_key,attempt_id,attempt_revision,actor_id,request,request_digest)
                VALUES({Tenant},{publication},{target},{delivery},{key},{attempt.Attempt},{attempt.Revision},
                    {actor},{bytes},{attempt.Digest})
                """, t);
            if (proof != null) await AppendActivationAsync(attempt, proof, authorizationSha!, t);
            await new MainOwnerOperationJournalV1(db).Store(DeliveryOwner, DeliveryContract, attempt.Attempt, actor, bytes,
                Evidence(result), Objects(site, model, version, attempt), new { result.OperationKind, result.TargetKey,
                    result.OperationKey, result.RequestDigest, result.AttemptId, result.AttemptRevision, actor, site,
                    model, version, publication, target, delivery, intent, source.RawSha, result.TransportState,
                    AuthorizationSha = authorizationSha }, t);
            access.AtCommit(async final =>
            {
                var persisted = await Attempts().SingleOrDefaultAsync(x => x.Attempt == attempt.Attempt, final);
                var fixedSlot = await SlotAsync(delivery, final);
                if (persisted == null || persisted.Committed || fixedSlot == null ||
                    fixedSlot.Committed != (last != null)) throw Unavailable();
                var checkedResult = await VerifyAttemptAsync(site, model, version, source, fixedSlot, persisted, final, staged: true);
                if (!Encode(Evidence(checkedResult)).AsSpan().SequenceEqual(Encode(Evidence(result)))) throw Unavailable();
                await RequireAsync(actor, true, final, seal: true);
                if (authorization != null) await VerifyActivationAsync(material!, authorization, provider!, final);
            });
            return result;
        }, ct);
}
