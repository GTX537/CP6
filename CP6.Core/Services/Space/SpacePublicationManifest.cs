using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;

namespace CP6.Core.Services.Space;

// 仅由本机设计快照构造。外部预览请求不能提供来源、运算结果或映射。
public sealed record PublicationDesign(Guid TenantId, Guid SiteId, Guid ModelId, Guid VersionId, long ContentRevision,
    Guid? CurrentVersionId, Guid? BasedOnVersionId, string Kind, string ContentHash, string? PlanHash,
    string RuleSetVersion, string AdapterId, string CapabilityHash, PublicationLocation[] Locations,
    PublicationAlias[] Aliases, byte[] Snapshot, string PlanVersion);
public sealed record PublicationLocation(Guid LogicalId, Guid FloorId, string? Code, string? BeforeHash, string? AfterHash,
    bool Active, string Path, string Attributes, Guid[] Dependencies);
public sealed record PublicationAlias(Guid LogicalId, string AdapterId, string WarehouseCode, string ExternalId, string Mode);
public sealed record PublicationGap(string Code, Guid? LogicalId = null);

internal sealed record PublicationOriginal(Guid OperationId, long Observation, SpaceSourceItemV1 Item, byte[] Raw);
internal sealed record VersionItemBinding(Guid VersionId, long ContentRevision, Guid LogicalId,
    PublicationOriginal Original, string NativeEtag, string LegacyPublishVersion);
internal sealed record PublicationBase(string Layout, EngineeringSourceRefV1 Receipt, Guid[] Members, SpaceManifestItemV1[] Items);
internal sealed record PublicationAssessment(PublicationGap[] Gaps, PublicationManifest? Candidate = null)
{
    internal string? ManifestDigest => Candidate?.ManifestDigest;
    internal string? MemberManifestDigest => Candidate?.MemberManifestDigest;
}

// 一个候选始终只对应一个有正式定义的完整目标。无分区依据，缺口不能通过切小目标消失。
internal sealed partial class PublicationManifest
{
    internal PublicationDesign Design { get; }
    internal SpaceTargetDefinitionV1 Definition { get; }
    internal SpaceTargetPrecheckV1 Cut { get; }
    internal string WarehouseCode { get; }
    internal VersionItemBinding[] Bindings { get; }
    internal PublicationBase? Base { get; }
    internal string[] Dependencies { get; }
    internal SpaceManifestItemV1[] Items { get; }
    internal byte[] SourceSnapshot { get; }
    internal string SnapshotDigest { get; }
    internal string ManifestDigest { get; }
    internal string MemberManifestDigest { get; }
    internal int MinimumEnvelopeBytes { get; }

    private PublicationManifest(PublicationDesign design, SpaceTargetDefinitionV1 definition, SpaceTargetPrecheckV1 cut,
        string warehouse, VersionItemBinding[] bindings, PublicationBase? prior, string[] dependencies, SpaceManifestItemV1[] items)
    {
        Design = design;
        Definition = definition;
        Cut = cut;
        WarehouseCode = warehouse;
        Bindings = bindings.OrderBy(x => x.LogicalId).ToArray();
        Base = prior;
        Dependencies = dependencies;
        Items = items;
        SourceSnapshot = Snapshot();
        SnapshotDigest = Digest(SourceSnapshot);
        // 与既有 Source 同字段、同顺序。取得批准后再经原合同逐域核对。
        ManifestDigest = Digest(Encode(Items));
        MemberManifestDigest = Digest(Encode(new
        {
            Definition.Definition, Members = Definition.MemberIds, Dependencies, Partition = (EngineeringSourceRefV1?)null
        }));
        MinimumEnvelopeBytes = PublicationWire.MinimumBytes(this);
    }

    private byte[] Snapshot() => Encode(new
    {
        version = "space-source-snapshot-v1", Design, Definition, Cut, WarehouseCode, Bindings, Base, Dependencies, Items
    });

    internal static PublicationAssessment Assess(PublicationDesign design, SpaceTargetDefinitionV1 target,
        SpaceTargetPrecheckV1 cut, string warehouse, VersionItemBinding[] bindings, PublicationBase? prior)
    {
        var gaps = new HashSet<PublicationGap>();
        void Block(string code, Guid? id = null) => gaps.Add(new(code, id));
        PublicationAssessment Rejected() => new(gaps.OrderBy(x => x.LogicalId).ThenBy(x => x.Code, StringComparer.Ordinal).ToArray());
        var members = target.MemberIds.ToHashSet();
        if (target.MemberIds.Length > PublicationWire.MaxItems || design.Locations.Length > PublicationWire.MaxItems ||
            cut.Members.Length > PublicationWire.MaxItems) Block("MANIFEST_TOO_LARGE");
        if (members.Count == 0 || members.Count != target.MemberIds.Length || members.Contains(Guid.Empty) ||
            !target.MemberIds.SequenceEqual(members.Order())) Block("TARGET_MEMBERS_INVALID");
        if (design.TenantId == Guid.Empty || design.SiteId != target.SiteId || target.Site.Id != design.SiteId ||
            !Ref(target.Site, EngineeringProductValuesV1.SiteOwner) || !Ref(target.Definition, SpaceTargetDefinitionService.DefinitionOwner) ||
            target.Definition.Id != target.TargetId || target.WarehouseId == Guid.Empty || !Text(warehouse) ||
            cut.State != "READY" || cut.Action != "ADOPT" || cut.OperationId == Guid.Empty || !Hash(cut.CutDigest) ||
            cut.Definition != target.Definition || cut.WarehouseId != target.WarehouseId || cut.TargetId != target.TargetId)
            Block("TARGET_PRECHECK_INVALID");
        if (!Hash(design.PlanHash) || !Text(design.PlanVersion) || design.Snapshot.Length == 0 ||
            Digest(design.Snapshot) != design.ContentHash ||
            design.VersionId == Guid.Empty || design.ModelId == Guid.Empty || design.ContentRevision < 0 ||
            design.Kind is not ("FULL_SNAPSHOT" or "DELTA")) Block("SOURCE_PLAN_UNPROVEN");
        if (!Hash(design.CapabilityHash) || !Text(design.AdapterId) || !Text(design.RuleSetVersion))
            Block("CAPABILITY_UNPROVEN");
        if (design.Locations.Select(x => x.LogicalId).Distinct().Count() != design.Locations.Length)
            Block("DUPLICATE_LOCATION");
        var ids = design.Locations.Select(x => x.LogicalId).ToHashSet();
        if (!members.IsSubsetOf(ids)) Block("TARGET_MEMBERS_MISSING");
        foreach (var id in ids.Except(members)) Block("NOT_IN_TARGET", id);
        if (!members.SetEquals(ids)) Block("PARTITION_AUTHORIZATION_MISSING");
        if (cut.Members.Length != members.Count || !members.SetEquals(cut.Members.Select(x => x.SourceLocationId)) ||
            target.Mappings.Length != members.Count || !members.SetEquals(target.Mappings.Select(x => x.SourceLocationId)))
            Block("MAPPING_INCOMPLETE");
        if (bindings.Select(x => x.LogicalId).Distinct().Count() != bindings.Length ||
            bindings.Any(x => !ids.Contains(x.LogicalId))) Block("SOURCE_BINDING_CONFLICT");
        if (gaps.Any(x => x.Code is "MANIFEST_TOO_LARGE" or "DUPLICATE_LOCATION" or "TARGET_MEMBERS_INVALID"
            or "MAPPING_INCOMPLETE" or "SOURCE_BINDING_CONFLICT")) return Rejected();

        var sources = bindings.ToDictionary(x => x.LogicalId);
        var mappings = target.Mappings.ToDictionary(x => x.SourceLocationId);
        var evidence = cut.Members.ToDictionary(x => x.SourceLocationId);
        var anchors = new HashSet<Guid>();
        var decisions = new HashSet<Guid>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var dependencies = new SortedSet<string>(StringComparer.Ordinal)
        {
            $"SITE:{design.SiteId:D}", $"MODEL:{design.ModelId:D}", $"WAREHOUSE:{target.WarehouseId:D}"
        };
        CheckAliases(design, warehouse, members, dependencies, Block);
        CheckBase(design, prior, members, Block);
        var previous = prior?.Items.ToLookup(x => x.SourceId);
        var items = new List<SpaceManifestItemV1>();
        foreach (var location in design.Locations.OrderBy(x => x.LogicalId))
        {
            var id = location.LogicalId;
            if (!members.Contains(id)) continue;
            if (location.Dependencies.Length == 0 || location.Dependencies.Contains(Guid.Empty) ||
                !location.Dependencies.Contains(location.FloorId)) Block("DEPENDENCY_MISSING", id);
            foreach (var dependency in location.Dependencies) dependencies.Add($"DESIGN:{dependency:D}");
            if (location.AfterHash == null && design.Kind == "FULL_SNAPSHOT") Block("MISSING_FROM_SNAPSHOT", id);
            if (!location.Active) Block("SOURCE_LIFECYCLE_REQUIRED", id);
            if (!Text(location.Code) || !codes.Add(LocationDraftOwnerV1.Key(location.Code!)))
                Block("SOURCE_CODE_CONFLICT", id);
            var member = evidence[id];
            CheckMapping(member, mappings[id], evidence, members, anchors, decisions, dependencies, Block);
            if (!sources.TryGetValue(id, out var binding))
            {
                Block("SOURCE_BINDING_MISSING", id);
                continue;
            }
            var original = binding.Original;
            var item = original.Item;
            if (binding.VersionId != design.VersionId || binding.ContentRevision != design.ContentRevision ||
                item.TenantId != design.TenantId || item.Site != target.Site || item.SourceLocationId != id ||
                item.FloorId != location.FloorId || item.LocationCode != location.Code || !Hash(item.ItemDigest) ||
                !original.Raw.AsSpan().SequenceEqual(Encode(item)) || original.OperationId == Guid.Empty || original.Observation <= 0 ||
                string.IsNullOrWhiteSpace(item.NativeLocator) || string.IsNullOrWhiteSpace(item.NativeEtag) ||
                binding.NativeEtag != member.SourceNativeEtag || binding.LegacyPublishVersion != member.SourcePublishRevision ||
                item.PublishVersion != binding.LegacyPublishVersion || item.Status != member.SourceStatus)
                Block("SOURCE_BINDING_CONFLICT", id);
            if (item.Mapping is { } recorded && recorded != new SpaceSourceMappingV1(target.WarehouseId, target.TargetId,
                id, id, member.OperationalLocationId, member.Mode, member.MappingDecision!)) Block("MAPPING_CONFLICT", id);
            var revision = SpaceSourceIdentityService.PublicationRevision(item.SourceLocationRevision);
            _ = SpaceSourceIdentityService.PublicationRevision(item.NativeVersion);
            if (item.InvalidNative != null || (revision == 1
                    ? item.PreviousRevision != null || item.PreviousDigest != null
                    : item.PreviousRevision != Rev(revision - 1) || !Hash(item.PreviousDigest)))
                Block("SOURCE_PREDECESSOR_INVALID", id);

            var line = new SpaceManifestItemV1(id, "UPSERT", item.SourceLocationRevision!, location.Code!,
                location.Path, location.Attributes);
            var old = previous?[id].FirstOrDefault();
            if (old != null && (SpaceSourceIdentityService.PublicationRevision(old.Revision) > revision ||
                old.Revision == line.Revision && location.AfterHash != null && old != line))
                Block("SOURCE_REVISION_CONFLICT", id);
            if (design.Kind == "DELTA" && (location.AfterHash == null ||
                location.BeforeHash == location.AfterHash && old == line))
            {
                // 省略只保留已证明的原成员。没有旧项不允许凭空声称 KEEP。
                if (old == null || old.Revision != line.Revision || old.Code != line.Code)
                    Block("BASE_UNPROVEN", id);
                continue;
            }
            if (location.AfterHash != null) items.Add(line);
        }
        if (items.Count > PublicationWire.MaxItems) Block("MANIFEST_TOO_LARGE");
        if (gaps.Count != 0) return Rejected();
        var candidate = new PublicationManifest(design, target, cut, warehouse, bindings, prior,
            dependencies.ToArray(), items.ToArray());
        if (candidate.MinimumEnvelopeBytes > PublicationWire.MaxBytes) return new([new("ENVELOPE_TOO_LARGE")]);
        return new([], candidate);
    }

    private static void CheckBase(PublicationDesign design, PublicationBase? prior, HashSet<Guid> members,
        Action<string, Guid?> block)
    {
        if (prior == null)
        {
            if (design.CurrentVersionId != null || design.BasedOnVersionId != null || design.Kind == "DELTA")
                block("BASE_UNPROVEN", null);
            return;
        }
        if (design.CurrentVersionId == null || design.BasedOnVersionId != design.CurrentVersionId ||
            !Guid.TryParseExact(prior.Layout, "D", out var version) || version != design.CurrentVersionId ||
            !Ref(prior.Receipt, Owner) || prior.Members.Except(members).Any() ||
            prior.Members.Distinct().Count() != prior.Members.Length ||
            prior.Items.Select(x => x.SourceId).Distinct().Count() != prior.Items.Length ||
            !prior.Members.ToHashSet().SetEquals(prior.Items.Select(x => x.SourceId)))
            block("BASE_UNPROVEN", null);
    }

    private static void CheckAliases(PublicationDesign design, string warehouse, HashSet<Guid> members,
        SortedSet<string> dependencies, Action<string, Guid?> block)
    {
        var external = new HashSet<Guid>();
        var primary = design.Aliases.Where(x => x.Mode == "WmsPrimary").ToLookup(x => x.LogicalId);
        foreach (var alias in design.Aliases)
        {
            // 本机适配器的外部身份为 B。历史文本按 Guid 值比较，不由别名反推成员或 L。
            if (!members.Contains(alias.LogicalId) || alias.WarehouseCode != warehouse || alias.AdapterId != design.AdapterId ||
                alias.Mode is not ("WmsPrimary" or "WmsAlias") ||
                !Guid.TryParse(alias.ExternalId, out var id) || id != alias.LogicalId || !external.Add(id) ||
                primary[alias.LogicalId].Count() != 1)
            {
                block("ALIAS_CONFLICT", alias.LogicalId);
                continue;
            }
            dependencies.Add($"ALIAS:{id:D}");
        }
    }

    private static void CheckMapping(SpaceTargetMemberEvidenceV1 member, SpaceTargetMappingV1 mapping,
        Dictionary<Guid, SpaceTargetMemberEvidenceV1> evidence, HashSet<Guid> members, HashSet<Guid> anchors,
        HashSet<Guid> decisions, SortedSet<string> dependencies, Action<string, Guid?> block)
    {
        var id = member.SourceLocationId;
        var anchor = member.OperationalLocationId;
        if (mapping.BinId != id || member.BinId != id || anchor == Guid.Empty || members.Contains(anchor) ||
            !anchors.Add(anchor) || mapping.OperationalLocationId != anchor || mapping.Mode != member.Mode ||
            !Ref(member.MappingDecision, SpaceTargetDefinitionService.MappingOwner) ||
            !decisions.Add(member.MappingDecision!.Id))
            block("MAPPING_CONFLICT", id);
        dependencies.Add($"S:{id:D}");
        dependencies.Add($"B:{id:D}");
        dependencies.Add($"L:{anchor:D}");
        if (member.Mode == "REUSE_EXISTING")
        {
            if (member.OperationalPredecessor == null || mapping.PlannedCreation != null || member.PlannedCreation != null)
                block("MAPPING_CONFLICT", id);
            return;
        }
        if (member.Mode != "CREATE" || mapping.PlannedCreation is not { } plan || member.PlannedCreation is not { } actual ||
            member.OperationalPredecessor != null || !Text(actual.Code, 30) ||
            (actual with { ParentLocationId = plan.ParentLocationId }) != plan)
        {
            block("MAPPING_CONFLICT", id);
            return;
        }
        if (member.InitializationCapability != LocationDraftOwnerV1.Capability ||
            !Ref(member.HierarchyPolicy, LocationHierarchyStoreV1.Owner) ||
            !long.TryParse(member.HierarchyRevision, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var hierarchy) ||
            hierarchy < 0 || Rev(hierarchy) != member.HierarchyRevision) block("CAPABILITY_UNPROVEN", id);
        var parent = plan.ParentLocationId;
        if (plan.ParentSourceLocationId is { } parentSource)
        {
            if (parent != null || !evidence.TryGetValue(parentSource, out var parentMember) || parentSource == id ||
                parentMember.PlannedCreation is { } ancestor && ancestor.Level >= plan.Level)
            {
                block("DEPENDENCY_MISSING", id);
                return;
            }
            parent = parentMember.OperationalLocationId;
            dependencies.Add($"S:{parentSource:D}");
        }
        else if (parent != null && string.IsNullOrWhiteSpace(member.ExistingParentEtag)) block("DEPENDENCY_MISSING", id);
        if (parent != actual.ParentLocationId || parent == anchor || parent == Guid.Empty) block("DEPENDENCY_MISSING", id);
        if (parent != null) dependencies.Add($"L:{parent:D}");
    }
}
