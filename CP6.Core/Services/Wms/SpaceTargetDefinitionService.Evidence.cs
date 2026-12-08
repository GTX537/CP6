using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Wms;

public sealed partial class SpaceTargetDefinitionService
{
    private const string EvidenceLock = "cp6.wms_space_target_v1_evidence_held";
    private sealed record Observation(string WarehouseEtag, EngineeringSourceRefV1 Site, SpaceTargetMemberEvidenceV1[] Members);

    private sealed class NativeControl
    {
        public Guid Id { get; init; }
        public long? Business { get; init; }
        public long? Control { get; init; }
        public long? LocalControl { get; init; }
    }

    private static string Cut(SpaceTargetDefinitionV1 definition, string action, Observation observation) =>
        Digest(Encode(new { definition.Definition, action, observation }));

    private async Task<Observation?> Observe(OperationsAccessV1 access, ReadAuthority scope,
        SpaceTargetDefinitionV1 definition, string action, CancellationToken ct)
    {
        // 整包读取以 WMS 成员原件为驱动，不从调用方的可见子集或 SPACE 当前发布指针反推全集。
        if (definition.Mappings.Length != definition.MemberIds.Length
            || !definition.Mappings.Select(m => m.SourceLocationId).Order().SequenceEqual(definition.MemberIds)
            || definition.Mappings.Select(m => m.OperationalLocationId).Distinct().Count() != definition.MemberIds.Length)
            return null;

        var site = await WarehouseSite(access, scope, ct);
        if (!site.Enabled) return null;
        await HoldEvidence(ct);
        if (!await OnlyCommittedInputs(ct)) return null;

        var tenant = db.CurrentTenantId;
        var memberIds = definition.MemberIds;
        var sourceRows = await (from location in db.Space_Locations.AsNoTracking()
            join floor in db.Space_Floors.AsNoTracking() on location.FloorId equals (Guid?)floor.Id
            where location.TenantId == tenant && floor.TenantId == tenant && floor.SiteId == site.Reference.Id
                && !location.IsDeleted && !floor.IsDeleted && memberIds.Contains(location.Id)
            select new { location.Id, location.RowVersion, location.Version, location.Status }).ToDictionaryAsync(x => x.Id, ct);
        if (sourceRows.Count != memberIds.Length) return null;

        var bins = await db.WmsBins.IgnoreQueryFilters().AsNoTracking()
            .Where(b => b.TenantId == tenant && memberIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
        if (bins.Values.Any(b => b.IsDeleted || b.WarehouseCd != scope.Warehouse.WarehouseCd
            || b.Version < 0 || b.RowVersion is not { Length: 8 })) return null;

        var creates = action == "ADOPT"
            ? definition.Mappings.Where(m => m.Mode == "CREATE").OrderBy(m => m.PlannedCreation!.Level)
                .ThenBy(m => m.SourceLocationId).ToArray()
            : [];
        var existing = definition.Mappings.Except(creates).ToArray();
        var existingIds = existing.Select(m => m.OperationalLocationId!.Value)
            .Concat(creates.Select(m => m.PlannedCreation!.ParentLocationId).OfType<Guid>()).Distinct().ToArray();
        var authorized = await scope.Locations.MasterLocations(ct, includeInitialization: true);
        var locations = await authorized.Where(l => l.WarehouseCd == scope.Warehouse.WarehouseCd && existingIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, ct);
        if (locations.Count != existingIds.Length) return null;
        var controls = await ReadControls(existingIds, ct);

        var results = new List<SpaceTargetMemberEvidenceV1>(memberIds.Length);
        foreach (var mapping in existing)
        {
            var source = sourceRows[mapping.SourceLocationId];
            var bin = bins.GetValueOrDefault(mapping.BinId);
            if (source.RowVersion is not { Length: 8 } || source.Version < 0 || source.Status is < 0 or > 2
                || (action == "STOP" && (bin == null || bin.Version != source.Version)))
                return null;
            var anchor = locations[mapping.OperationalLocationId!.Value];
            var control = controls.GetValueOrDefault(anchor.Id);
            var predecessor = new SpaceTargetNativePredecessorV1(OperationsAccessV1.MasterEtag(anchor),
                RevisionText(control?.Business), RevisionText(control?.Control), RevisionText(control?.LocalControl),
                anchor.IsBlocked, anchor.IsPickable, anchor.IsInitializationQuarantined);
            results.Add(new(mapping.SourceLocationId, mapping.BinId, anchor.Id, mapping.Mode,
                Convert.ToBase64String(source.RowVersion), RevisionText(source.Version)!, source.Status,
                bin == null ? null : OperationsAccessV1.MasterEtag(bin), RevisionText(bin?.Version), bin?.IsActive,
                predecessor, null, null, null, null));
        }

        if (creates.Length != 0)
        {
            var context = await ReadCreation(access, definition.WarehouseId, scope.ForAdoption, ct);
            if (context == null) return null;
            var revision = long.Parse(context.HierarchyRevision, CultureInfo.InvariantCulture);
            var bySource = definition.Mappings.ToDictionary(m => m.SourceLocationId);
            if (!await CheckAvailableCodes(scope.Warehouse, creates, ct)) return null;
            foreach (var mapping in creates)
            {
                var source = sourceRows[mapping.SourceLocationId];
                var plan = mapping.PlannedCreation!;
                if (source.RowVersion is not { Length: 8 } || source.Version < 0 || source.Status is < 0 or > 2
                    || !CanCreate(context.Creation, plan.DepartmentId)
                    || !BindParent(context.Policy, locations, controls, bySource, plan, out var parent)) return null;
                var bin = bins.GetValueOrDefault(mapping.BinId);
                var evidence = new SpaceTargetMemberEvidenceV1(mapping.SourceLocationId, mapping.BinId,
                    mapping.OperationalLocationId!.Value, mapping.Mode,
                    Convert.ToBase64String(source.RowVersion), RevisionText(source.Version)!, source.Status,
                    bin == null ? null : OperationsAccessV1.MasterEtag(bin), RevisionText(bin?.Version), bin?.IsActive,
                    null, context.FenceCapability, context.Policy.Reference, RevisionText(revision),
                    plan with { ParentLocationId = parent })
                {
                    ExistingParentEtag = parent is { } id && locations.TryGetValue(id, out var row)
                        ? OperationsAccessV1.MasterEtag(row) : null
                };
                results.Add(evidence);
                revision = checked(revision + 1);
            }
        }

        return new(OperationsAccessV1.MasterEtag(scope.Warehouse), site.Reference, results.ToArray());
    }

    private async Task HoldEvidence(CancellationToken ct)
    {
        if ((await EvidenceStamp(ct)).Length != 0) return;
        // 源拓扑与旧消费表按已交付 SPACE 锁序锁定；库位和仓库由外层 Main Owner 锁图保护。
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE public."Space_Floor", public."Space_Location", public."T_WmsBin",
                cp6_location_draft_v1.locations, cp6_location_control_v1.controls IN SHARE MODE
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.set_config({EvidenceLock}, {Guid.NewGuid().ToString("N")}, true)
            """, ct);
    }

    private Task<string> EvidenceStamp(CancellationToken ct) => db.Database.SqlQuery<string>($"""
        SELECT coalesce(pg_catalog.current_setting({EvidenceLock}, true), '') AS "Value"
        """).SingleAsync(ct);

    private Task<bool> OnlyCommittedInputs(CancellationToken ct) => db.Database.SqlQueryRaw<bool>("""
        SELECT current_setting('track_counts')::boolean AND NOT EXISTS (
            SELECT FROM pg_catalog.pg_stat_xact_user_tables s
            WHERE s.relid IN ('public."Space_Site"'::regclass,'public."Space_Floor"'::regclass,
                'public."Space_Location"'::regclass,'public."T_WmsBin"'::regclass,'public."T_Warehouse"'::regclass,
                'public."T_Location"'::regclass,'cp6_warehouse_draft_v1.warehouses'::regclass,
                'cp6_location_draft_v1.locations'::regclass,'cp6_location_control_v1.controls'::regclass,
                'cp6_physical_site_identity_v1.heads'::regclass,'cp6_physical_site_identity_v1.versions'::regclass,
                'cp6_location_hierarchy_v1.heads'::regclass,'cp6_location_hierarchy_v1.versions'::regclass,
                'public."T_InkLot"'::regclass,'public."T_BarcodeAlias"'::regclass,'public."T_InboundOrderDetail"'::regclass,
                'public."T_InboundReceiptDetail"'::regclass,'public."T_RmaDetail"'::regclass)
              AND (s.n_tup_ins <> 0 OR s.n_tup_upd <> 0 OR s.n_tup_del <> 0 OR EXISTS (
                  SELECT FROM pg_catalog.pg_locks l WHERE l.pid=pg_backend_pid()
                    AND l.relation=s.relid AND l.mode='AccessExclusiveLock' AND l.granted
              ))
        ) AS "Value"
        """).SingleAsync(ct);

    private Task<Dictionary<Guid, NativeControl>> ReadControls(Guid[] anchors, CancellationToken ct) =>
        db.Database.SqlQuery<NativeControl>($"""
            SELECT ids.id AS "Id", native.business_revision AS "Business",
              native.control_revision AS "Control", local_control.revision AS "LocalControl"
            FROM unnest({anchors}) AS ids(id)
            LEFT JOIN cp6_location_draft_v1.locations native
              ON native.tenant_id={db.CurrentTenantId} AND native.id=ids.id
            LEFT JOIN cp6_location_control_v1.controls local_control
              ON local_control.tenant_id={db.CurrentTenantId} AND local_control.location_id=ids.id
            """).ToDictionaryAsync(x => x.Id, ct);

    private async Task<LocationDraftContextV1?> ReadCreation(OperationsAccessV1 access, Guid warehouse, bool forAdoption,
        CancellationToken ct)
    {
        try
        {
            var add = await access.ActionAsync(OperationsOwnerV1.Location, "add", ct);
            return await initializer.ContextOwnedAsync(add, warehouse, ct, forAdoption);
        }
        catch (OrderPriceCorrectionException e) when (e.Message is "INITIALIZATION_FENCE_UNSUPPORTED"
            or "HIERARCHY_POLICY_UNAVAILABLE" or "HIERARCHY_POLICY_DISABLED" or "HIERARCHY_CURRENT_TREE_INCOMPATIBLE")
        {
            return null;
        }
    }

    private async Task<bool> CheckAvailableCodes(Warehouse warehouse, SpaceTargetMappingV1[] creates, CancellationToken ct)
    {
        var codes = creates.Select(m => m.PlannedCreation!.Code).ToArray();
        var normalized = codes.Select(LocationDraftOwnerV1.Key).ToHashSet(StringComparer.Ordinal);
        if (normalized.Count != codes.Length) return false;
        var reserved = creates.Select(m => m.OperationalLocationId!.Value).ToArray();
        var tenant = db.CurrentTenantId;
        if (await db.Locations.IgnoreQueryFilters().AnyAsync(l => l.TenantId == tenant && reserved.Contains(l.Id), ct)
            || await db.WmsBins.IgnoreQueryFilters().AnyAsync(b => b.TenantId == tenant && reserved.Contains(b.Id), ct))
            return false;
        var anchors = await db.Locations.IgnoreQueryFilters().Where(l => l.TenantId == tenant && l.WarehouseCd == warehouse.WarehouseCd)
            .Select(l => l.LocationCd).ToArrayAsync(ct);
        if (anchors.Any(code => normalized.Contains(LocationDraftOwnerV1.Key(code)))) return false;
        return await db.Database.SqlQuery<bool>($"""
            SELECT bool_and(cp6_location_draft_v1.reserve_code({tenant}, code)) AS "Value"
            FROM unnest({codes}) AS candidates(code)
            """).SingleAsync(ct);
    }

    private static bool CanCreate(WarehouseDraftCreationV1 creation, Guid? department) =>
        department == null ? creation.AllowsUnbound : creation.Departments.Any(d => d.Id == department);

    private static bool BindParent(LocationHierarchyPolicyV1 policy, Dictionary<Guid, Location> existing,
        Dictionary<Guid, NativeControl> controls, Dictionary<Guid, SpaceTargetMappingV1> mappings,
        SpaceTargetCreationV1 plan, out Guid? parent)
    {
        parent = plan.ParentLocationId;
        int? parentLevel = null;
        if (plan.ParentSourceLocationId is { } parentSource)
        {
            var plannedParent = mappings[parentSource];
            parent = plannedParent.OperationalLocationId;
            if (plannedParent.Mode == "CREATE") parentLevel = plannedParent.PlannedCreation!.Level;
        }
        if (parent == null) return policy.Original.RootLevels.Contains(plan.Level);
        if (parentLevel == null)
        {
            if (!existing.TryGetValue(parent.Value, out var row) || !row.IsInitializationQuarantined
                || controls[parent.Value].Business == null) return false;
            parentLevel = row.LocationLevel;
        }
        return policy.Original.Edges.Contains(new(parentLevel.Value, plan.Level));
    }

    private static string? RevisionText(long? value) => value?.ToString(CultureInfo.InvariantCulture);
}
