using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;

namespace CP6.Core.Services.Space;

public sealed partial class SpacePublicationParticipant
{
    private sealed record DeliverySnapshot(PublicationDesign Design, SpaceTargetDefinitionV1 Definition,
        SpaceTargetPrecheckV1 Cut, string WarehouseCode, VersionItemBinding[] Bindings, PublicationBase? Base);
    private sealed record SealInput([property: JsonPropertyName("request")] PublicationSealRequest Request);
    private sealed record DeliveryMaterial(PublicationDeliveryResult Result, PublicationManifest Manifest,
        DeliveryApprovalBinding Binding, SpacePublicationV1 Publication, PublicationSealResult Seal);
    private sealed record DeliveryOrigin(Guid Site, Guid Model, Guid Version);
    private sealed record FrozenLocation(Guid LogicalId, byte[] Original);

    // 按已登记尝试找回原请求人和稳定意图。只有源端取模型锁，仓库回核不倒取发送槽或模型写门。
    private async Task<DeliveryMaterial> DeliveryMaterialAsync(Guid attemptId, IPublicationDeliveryOwner provider,
        bool holdRoots, CancellationToken ct)
    {
        try { return await ReadDeliveryMaterialAsync(attemptId, provider, holdRoots, ct); }
        catch (JsonException) { throw Unavailable(); }
        // 封存读取会把 JSON null 或不完整写集归为发布未知。交付授权只能报告原件不可用。
        catch (OrderPriceCorrectionException error) when (error.Message == "SPACE_PUBLICATION_UNKNOWN")
        {
            throw Unavailable();
        }
    }

    private async Task<DeliveryMaterial> ReadDeliveryMaterialAsync(Guid attemptId, IPublicationDeliveryOwner provider,
        bool holdRoots, CancellationToken ct)
    {
        if (!scope.Owns(db) || !scope.HasDeploymentEnvironment || provider.SenderId == Guid.Empty ||
            provider.SandboxId != SandboxId || SandboxId == Guid.Empty || attemptId == Guid.Empty) throw Unproven();
        var attempt = await Attempts().SingleOrDefaultAsync(x => x.Attempt == attemptId && x.Committed, ct)
            ?? throw Unproven();
        var publication = attempt.Publication;
        var origin = await db.Database.SqlQuery<DeliveryOrigin>($"""
            SELECT site_id AS "Site",model_id AS "Model",version_id AS "Version"
            FROM cp6_space_publication_v1.seals WHERE tenant_id={Tenant} AND publication_id={publication}
              AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct) ?? throw Unproven();
        var (site, model, version) = origin;
        if (holdRoots) await new SpaceFrozenWriteGateService(db, owner).HoldRootsAsync(site, model, version, ct);
        await RequireDeliveryHistoryAsync(site, model, version, publication, attempt.Target, ct);
        var slot = await SlotAsync(attempt.Delivery, ct) ?? throw Unproven();
        DeliverySource source;
        try
        {
            source = await FrozenSourceAsync(site, model, version, publication, attempt.Target, ct, registered: true);
        }
        // CompleteAsync 在 PostgreSQL 内解析原信封；只转换原件解码、JSON 转换及成员数组形状错误。
        catch (Npgsql.PostgresException error) when (error.SqlState is "22021" or "22P02" or "22P05" or "22023")
        {
            throw Unavailable();
        }
        var result = await VerifyAttemptAsync(site, model, version, source, slot, attempt, ct);
        var request = Decode<DeliveryInput>(attempt.Request).Request;
        return await BuildDeliveryMaterialAsync(site, model, version, source, result, attempt.Actor, request, provider, ct);
    }

    private async Task<DeliveryMaterial> BuildDeliveryMaterialAsync(Guid site, Guid model, Guid version,
        DeliverySource source, PublicationDeliveryResult result, Guid requester, PublicationDeliveryRequest request,
        IPublicationDeliveryOwner provider, CancellationToken ct)
    {
        if (!scope.Owns(db) || !scope.HasDeploymentEnvironment || provider.SenderId == Guid.Empty ||
            provider.SandboxId != SandboxId || SandboxId == Guid.Empty) throw Unproven();
        var publication = result.PublicationId;
        var seal = source.Seal;
        var approval = source.Approval;
        var p = source.Envelope.Publication;
        var frozen = Decode<DeliverySnapshot>(source.Snapshot);
        var design = frozen.Design;
        if (approval.Audience != "SOURCE_FREEZE" || approval.Revoked || approval.Binding.Identity.Abandoned ||
            p.System != PublicationWire.SystemName || p.Namespace != PublicationWire.Namespace || p.Partition != null ||
            design.TenantId != Tenant || design.SiteId != site || design.ModelId != model || design.VersionId != version ||
            design.ContentRevision != seal.ContentRevision || design.ContentHash != seal.ContentHash ||
            design.CurrentVersionId != seal.PreviousCurrent || design.Kind != p.Kind || design.PlanHash != p.PlanHash ||
            approval.Binding.Frontier.Revision != seal.SourceRevision - 1 ||
            !Encode(frozen.Definition.MemberIds).AsSpan().SequenceEqual(Encode(p.Members))) throw Unproven();

        // 用封存的快照重核规则和摘要。不得从最新设计重建、填默认值或覆盖原字节。
        var manifest = PublicationManifest.Assess(design, frozen.Definition, frozen.Cut, frozen.WarehouseCode,
            frozen.Bindings, frozen.Base).Candidate ?? throw Unproven();
        if (!manifest.SourceSnapshot.AsSpan().SequenceEqual(source.Snapshot) ||
            manifest.ManifestDigest != seal.ManifestDigest || manifest.MemberManifestDigest != seal.MemberManifestDigest ||
            !manifest.Dependencies.SequenceEqual(p.Dependencies) || !manifest.Items.SequenceEqual(p.Items))
            throw Unproven();
        var command = await Commands(version).SingleAsync(x => x.Operation == source.SealOperation && x.Committed, ct);
        var original = Decode<SealInput>(command.Request).Request;
        if (!command.Request.AsSpan().SequenceEqual(RequestBytes(original)) || original.SourceDecisionRef != approval.Decision ||
            original.ContextRef != approval.Binding.ContextRef || original.PreviewDigest != approval.Binding.PreviewDigest ||
            manifest.ProducerDigests(new(approval.Binding.Identity, p.Approval, p.SourceRevision,
                original.ContextRef, original.PreviewDigest, original.Reason)) != (p.ProducerRequestDigest, p.ProducerIntentDigest))
            throw Unproven();

        var rows = await db.Database.SqlQuery<FrozenLocation>($"""
            SELECT r.logical_id AS "LogicalId",r.original AS "Original"
            FROM cp6_space_publication_v1.source_refs r JOIN cp6_space_publication_v1.seals s
                USING(tenant_id,publication_id,version_id,recorded_xact)
            WHERE r.tenant_id={Tenant} AND r.publication_id={publication} AND r.version_id={version}
              AND r.content_revision={seal.ContentRevision} AND r.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).ToDictionaryAsync(x => x.LogicalId, ct);
        if (rows.Count != manifest.Bindings.Length || manifest.Bindings.Any(b =>
            !rows.TryGetValue(b.LogicalId, out var row) || !row.Original.AsSpan().SequenceEqual(Encode(b))))
            throw Unproven();
        await new SpaceSourceIdentityService(db, owner, targets).RequireDeliveryOriginalsAsync(site, manifest.Bindings, ct);
        var basis = new DeliveryApprovalBinding(Tenant, scope.EnvironmentId, provider.SandboxId, requester,
            provider.SenderId, request.ContextRef, request.AdapterRef, site, publication, seal.BindingId,
            approval.Decision, seal.IntentDigest, approval.Binding.Targets.Single(), result.IntentDigest,
            result.RawSha, result.ByteLength, result.ConsumerLocator, manifest.SnapshotDigest,
            manifest.ManifestDigest, manifest.MemberManifestDigest, result.SemanticDigest);
        return new(result, manifest, basis, p, seal);
    }

    private async Task RequireCurrentDeliveryAsync(DeliveryMaterial material, CancellationToken ct)
    {
        var manifest = material.Manifest;
        var design = manifest.Design;
        var cut = manifest.Cut;
        var actor = material.Binding.RequesterId;
        await RequireDeliveryModelAsync(material, ct);
        var evidence = await EvidenceAsync(actor, design, new(cut.WarehouseId, cut.TargetId,
            cut.Definition.Version, cut.Definition.Digest) { PrecheckId = cut.OperationId, CutDigest = cut.CutDigest }, ct);
        var frontier = await FrontierAsync(design.ModelId, ct);
        if (evidence.TargetState == "UNKNOWN") throw Hidden();
        if (!evidence.Frozen || evidence.GateRevision != material.Seal.FreezeRevision || evidence.Unresolved ||
            evidence.TargetState != "CURRENT" || evidence.Gaps.Length != 0 ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_space_gate_v1.heads WHERE tenant_id={Tenant}
                  AND version_id={design.VersionId} AND binding_id={material.Binding.BindingId}
                  AND revision={evidence.GateRevision}) AS "Value"
                """).SingleAsync(ct) ||
            evidence.EvidenceDigest != Digest(Encode(new { definition = manifest.Definition, cut, prior = manifest.Base, manifest.WarehouseCode })) ||
            frontier.PublicationId != material.Binding.PublicationId || Rev(frontier.Revision) != material.Publication.SourceRevision ||
            !Encode(evidence.Sources.Select(x => x.Binding).OrderBy(x => x?.LogicalId)).AsSpan()
                .SequenceEqual(Encode(manifest.Bindings)))
            throw new OrderPriceCorrectionException("SOURCE_DELIVERY_PREDECESSOR_STALE", 412);
        await new SpaceAdoptionStoreV1(db).RequireCoverage(ct);
        await RequireDeliveryWritersAsync(material, ct);
        await RequireDeliveryBinsAsync(manifest, ct);
    }

    // 发送前阻止未接管的旧目录、同旧号内容漂移和无前驱的省略。WMS 仍独立复核其写门。
    private async Task RequireDeliveryBinsAsync(PublicationManifest manifest, CancellationToken ct)
    {
        var ids = manifest.Definition.MemberIds;
        var bins = await db.WmsBins.IgnoreQueryFilters().AsNoTracking()
            .Where(b => b.TenantId == Tenant && ids.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
        var managed = (await db.Database.SqlQuery<Guid>($"""
            SELECT bin_id AS "Value" FROM cp6_space_bin_v1.anchors WHERE tenant_id={Tenant} AND bin_id=ANY({ids})
            """).ToArrayAsync(ct)).ToHashSet();
        var entries = manifest.Items.ToDictionary(x => x.SourceId);
        var previous = manifest.Base?.Items.ToDictionary(x => x.SourceId);
        var dependencies = manifest.Dependencies.Select(d => "SOURCE:" + d).ToHashSet(StringComparer.Ordinal);
        var members = manifest.Cut.Members.ToDictionary(m => m.SourceLocationId);
        foreach (var binding in manifest.Bindings)
        {
            var id = binding.LogicalId;
            var changed = entries.TryGetValue(id, out var line);
            line ??= previous?.GetValueOrDefault(id) ?? throw Unproven();
            SpaceTargetAdoptionService.AddMemberDependencies(dependencies, manifest.Cut.WarehouseId, members[id], line.Code);
            var legacy = Number(binding.LegacyPublishVersion);
            if (!bins.TryGetValue(id, out var bin))
            {
                if (!changed) throw Unproven();
                continue;
            }
            if (!managed.Contains(id) || bin.IsDeleted || bin.IsActive || bin.LocationCode != line.Code ||
                bin.WarehouseCd != manifest.WarehouseCode || bin.Version > legacy || !changed && bin.Version != legacy ||
                bin.Version == legacy && (bin.PathJson != line.Path || bin.AttrsJson != line.Attributes)) throw Unproven();
        }
        var deps = dependencies.ToArray();
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_wms_adoption_v1.writers w
                LEFT JOIN cp6_wms_adoption_v1.decisions d USING(tenant_id,canonical_id)
                WHERE w.tenant_id={Tenant} AND d.canonical_id IS NULL
                  AND (w.target_id={manifest.Cut.TargetId} OR w.dependencies && {deps})) AS "Value"
            """).SingleAsync(ct)) throw new OrderPriceCorrectionException("SOURCE_DELIVERY_WRITER_BUSY", 409);
    }
}

public sealed partial class SpaceSourceIdentityService
{
    // 只查封存所指的已提交观察和原操作，不用修订大小或同号的新观察替换它。
    internal async Task RequireDeliveryOriginalsAsync(Guid site, VersionItemBinding[] bindings, CancellationToken ct)
    {
        var ids = bindings.Select(b => b.Original.OperationId).ToArray();
        var rows = await Originals(site).Where(x => ids.Contains(x.Operation)).ToDictionaryAsync(x => x.Operation, ct);
        if (rows.Count != bindings.Length || bindings.Any(b =>
            !rows.TryGetValue(b.Original.OperationId, out var row) || row.Source != b.LogicalId ||
            row.Sequence != b.Original.Observation || row.Revision != PublicationRevision(b.Original.Item.SourceLocationRevision) ||
            !row.Body.AsSpan().SequenceEqual(b.Original.Raw))) throw Unproven();
    }
}
