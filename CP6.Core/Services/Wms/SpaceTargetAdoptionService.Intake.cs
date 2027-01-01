using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using EI = CP6.Core.Services.Wms.ExecutionIntentStoreV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;
using static CP6.Core.Services.Wms.SpaceTargetDefinitionService;

namespace CP6.Core.Services.Wms;

public sealed partial class SpaceTargetAdoptionService
{
    internal async Task<SpaceAdoptionViewV1> ReceiveAsync(Guid warehouse, SpaceDeliveryV1 delivery, CancellationToken ct = default)
    {
        // 复制分块后固定首份原始字节。分块本身不创建业务目标或准备动作。
        if (delivery?.Parts == null) throw Invalid();
        var (envelope, raw) = Decode(delivery);
        var sizes = delivery.Parts.Select(x => x.Bytes.Length).ToArray();
        var p = envelope.Publication;
        if (p.TenantId != Tenant) throw Hidden();
        var slot = Slot(p);
        await Run(warehouse, true, async (access, reader, t) =>
        {
            var store = new SpaceTargetDefinitionStoreV1(db);
            await store.Hold(t);
            var original = await Store.Delivery(delivery.OperationId, t);
            if (original != null)
            {
                await Disclose(reader, warehouse, original.Id, t);
                if (original.Check != delivery.PrecheckId || original.Alias != delivery.Alias
                    || !original.Raw.AsSpan().SequenceEqual(raw)) throw Conflict();
                return original.Id;
            }
            // 原号已收回放不重做。其余到达均为原代，包括换号、别名和不同分块。
            await RequireOpenDelivery(warehouse, delivery.OperationId, slot, t);
            var existing = await Store.BySlot(slot, t);
            if (existing != null) await Disclose(reader, warehouse, existing.Plan.CanonicalId, t);
            var definition = await reader.Definition(p.Definition, t);
            var cut = await store.Precheck(delivery.PrecheckId, null, t) ?? throw Hidden();
            if (cut.WarehouseId != warehouse || cut.TargetId != p.Definition.Id) throw Hidden();
            if (cut is not { State: "READY", Action: "ADOPT" } || !Hash(cut.CutDigest)
                || cut.Definition != p.Definition || definition.Site != p.Site
                || !definition.MemberIds.SequenceEqual(p.Members.Order())
                || !definition.MemberIds.SequenceEqual(cut.Members.Select(m => m.SourceLocationId).Order())) throw Conflict();
            var semantic = Semantic(p, cut);
            if (existing != null && existing.Plan.SemanticDigest != semantic) throw Conflict();
            await Authorize(access, warehouse, "space-receive", t);
            // 同一个已收操作的只读回放已在上面返回。新来源不得换定位、换前检或借旧别名绕过绑定。
            var revisions = source is IBoundSpaceAdoptionSourceV1 bound
                ? await bound.RevisionsOwnedAsync(access, delivery, cut, t) : null;
            SpaceAdoptionOriginalV1 item;
            if (existing == null)
            {
                if (!await reader.Current(cut, t)) throw Stale();
                item = await Plan(delivery, envelope, cut, reader.WarehouseCode, semantic, revisions, t);
                await CurrentSource(access, item, t);
                var ei = await EI.Open(db, item.Space, Authority(item.Plan.CanonicalId), t);
                var intent = await ei.Admit(new(CommandOwner, delivery.OperationId.ToString("D")), ProtectionPlan(item), t);
                item = item with { ExecutionId = intent.Id };
                await Store.Receive(item, t);
            }
            else
            {
                item = existing;
                // 同义别名只追加运输原件。历史决定和保护不因新技术前检重新执行。
                if (item.Plan.RawDigest != delivery.RawDigest || source is IBoundSpaceAdoptionSourceV1)
                    await CurrentSource(access, item with { Plan = item.Plan with { RawDigest = delivery.RawDigest }, Envelope = envelope }, t);
            }
            await Store.RecordDelivery(access, item, delivery, raw, sizes, t);
            return item.Plan.CanonicalId;
        }, ct);
        return await DeliveryAsync(warehouse, delivery.OperationId, ct);
    }

    private async Task<SpaceAdoptionOriginalV1> Plan(SpaceDeliveryV1 delivery, SpacePublicationEnvelopeV1 envelope,
        SpaceTargetPrecheckV1 cut, string warehouse, string semantic,
        IReadOnlyDictionary<Guid, SpaceBoundRevisionV1>? revisions, CancellationToken ct)
    {
        var sandbox = Source.SandboxId;
        if (Source is IBoundSpaceAdoptionSourceV1 && revisions?.Count != cut.Members.Length) throw Unproven();
        var p = envelope.Publication;
        var ids = p.Members;
        var sources = await db.Space_Locations.AsNoTracking().Where(s => s.TenantId == Tenant && ids.Contains(s.Id))
            .Select(s => new { s.Id, s.LocationCode, s.Version }).ToDictionaryAsync(s => s.Id, ct);
        var bins = await db.WmsBins.IgnoreQueryFilters().AsNoTracking().Where(b => b.TenantId == Tenant && ids.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, ct);
        var managed = (await db.Database.SqlQuery<Guid>($"""
            SELECT bin_id AS "Value" FROM cp6_space_bin_v1.anchors WHERE tenant_id={Tenant} AND bin_id=ANY({ids})
            """).ToArrayAsync(ct)).ToHashSet();
        var items = p.Items.ToDictionary(x => x.SourceId);
        var lines = new List<SpaceAdoptionLineV1>();
        var dependencies = p.Dependencies.Select(x => "SOURCE:" + x).ToHashSet(StringComparer.Ordinal);
        var check = "READY";
        foreach (var m in cut.Members)
        {
            var id = m.SourceLocationId;
            if (!sources.TryGetValue(id, out var s) || !Text(s.LocationCode) || s.Version < 0
                || m.SourcePublishRevision != Rev(s.Version) || m.BinId != id || !Ref(m.MappingDecision, MappingOwner)) throw Stale();
            var bin = bins.GetValueOrDefault(id);
            var line = items.GetValueOrDefault(id);
            var expectedRevision = m.SourcePublishRevision;
            if (revisions != null)
            {
                if (!revisions.TryGetValue(id, out var proof) || proof.LegacyPublishVersion != m.SourcePublishRevision
                    || proof.NativeEtag != m.SourceNativeEtag || Number(proof.SourceLocationRevision) == 0) throw Unproven();
                expectedRevision = proof.SourceLocationRevision;
                if (line == null && (p.Kind != "DELTA" || proof.Retained is not { } old || old.SourceId != id
                    || old.Revision != expectedRevision || old.Code != s.LocationCode || bin == null
                    || bin.PathJson != old.Path || bin.AttrsJson != old.Attributes)) throw Stale();
            }
            string change;
            if (bin != null && !managed.Contains(id))
            {
                check = "PARTIAL_LEGACY";
                change = "LEGACY";
            }
            else if (line == null)
            {
                if (p.Kind == "FULL_SNAPSHOT")
                {
                    if (check == "READY") check = "MISSING_FROM_SNAPSHOT";
                    change = "MISSING";
                }
                else
                {
                    if (bin == null || m.Mode != "REUSE_EXISTING" || bin.Version != s.Version
                        || bin.LocationCode != s.LocationCode) throw Stale();
                    change = "CHECK";
                }
            }
            else
            {
                if (line.Revision != expectedRevision || line.Code != s.LocationCode
                    || bin != null && (bin.Version > s.Version || bin.LocationCode != s.LocationCode
                        || bin.IsDeleted || bin.IsActive || bin.Version == s.Version
                        && (bin.PathJson != line.Path || bin.AttrsJson != line.Attributes))) throw Conflict();
                change = bin == null ? "INSERT" : bin.Version == s.Version ? "CHECK" : "UPDATE";
            }
            var c = m.PlannedCreation;
            lines.Add(new(id, m.OperationalLocationId, m.Mode, s.LocationCode!, m.SourcePublishRevision, change,
                c?.Code, c?.Level, c?.ParentLocationId, m.MappingDecision!));
            AddMemberDependencies(dependencies, cut.WarehouseId, m, s.LocationCode!);
        }
        var head = await Store.Current(cut.TargetId, ct);
        if (head != null)
        {
            var prior = await Store.Load(cut.WarehouseId, head.CanonicalId, ct);
            if (prior.Plan.Members.Any(x => !ids.Contains(x.SourceId)) && check == "READY")
                check = p.Kind == "FULL_SNAPSHOT" ? "MISSING_FROM_SNAPSHOT" : "INCOMPLETE_TARGET";
        }
        var deps = dependencies.Order(StringComparer.Ordinal).ToArray();
        var plan = new SpaceAdoptionPlanV1(cut.WarehouseId, Guid.NewGuid(), delivery.OperationId, cut.OperationId,
            p.Site, cut.Definition, p.PublicationRef, p.PublicationVersion, p.Layout, p.BaseLayout, p.BaseReceipt, p.Kind,
            delivery.RawDigest, semantic, envelope.MemberManifestDigest, cut.CutDigest!, lines.ToArray());
        var space = new EI.Space(scope.EnvironmentId, sandbox == null ? "PRODUCTION" : "SIMULATION", sandbox);
        return new(plan, envelope, cut, warehouse, deps, check, space, Guid.NewGuid(), Guid.Empty,
            Digest(Encode(new { Tenant, p.Site, p.Definition, p.Partition, deps, cut.CutDigest })));
    }

    internal static void AddMemberDependencies(HashSet<string> dependencies, Guid warehouse,
        SpaceTargetMemberEvidenceV1 member, string code)
    {
        dependencies.Add($"B:{member.SourceLocationId:D}");
        dependencies.Add($"L:{member.OperationalLocationId:D}");
        dependencies.Add($"CODE:{warehouse:D}:{LocationDraftOwnerV1.Key(code)}");
        if (member.PlannedCreation?.ParentLocationId is { } parent) dependencies.Add($"L:{parent:D}");
        if (member.PlannedCreation != null) dependencies.Add($"HIERARCHY:{warehouse:D}");
    }

    private sealed record NativeBin(Guid Id, string Body);
    private async Task<SpaceBinMemberV1[]> BindLines(SpaceAdoptionOriginalV1 item, Guid actor, CancellationToken ct)
    {
        var ids = item.Envelope.Publication.Members;
        var old = await db.Database.SqlQuery<NativeBin>($"""
            SELECT b."Id" AS "Id", to_jsonb(b)::text AS "Body" FROM public."T_WmsBin" b
            WHERE b."TenantId"={Tenant} AND b."Id"=ANY({ids})
            """).ToDictionaryAsync(x => x.Id, ct);
        var bins = await db.WmsBins.AsNoTracking().Where(b => b.TenantId == Tenant && ids.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, ct);
        var entries = item.Envelope.Publication.Items.ToDictionary(x => x.SourceId);
        var at = DateTime.SpecifyKind((await Now(ct)).UtcDateTime, DateTimeKind.Unspecified);
        var by = actor.ToString("D");
        return item.Plan.Members.Select(m =>
        {
            var b = bins.GetValueOrDefault(m.SourceId);
            var before = old.GetValueOrDefault(m.SourceId)?.Body;
            if ((b == null) != (before == null) || (m.Change == "INSERT") != (b == null)) throw Stale();
            var next = b == null ? new SpaceBinImageV1(m.SourceId, Tenant, item.WarehouseCode, m.Code,
                Number(m.Revision), entries[m.SourceId].Path, entries[m.SourceId].Attributes, false, false,
                at, by, at, by, null, null) : SpaceBinImageV1.From(b);
            if (m.Change == "UPDATE")
                next = next with { Version = Number(m.Revision), PathJson = entries[m.SourceId].Path,
                    AttrsJson = entries[m.SourceId].Attributes, LastPublishedAt = at, LastPublishedBy = by,
                    ModifyDate = at, Modifier = by };
            return new SpaceBinMemberV1(m.Mapping.Id, before, next);
        }).ToArray();
    }
}
