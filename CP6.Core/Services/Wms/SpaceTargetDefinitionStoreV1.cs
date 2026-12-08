using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

internal sealed class SpaceTargetDefinitionStoreV1(CP6Context db)
{
    private const string HeldSetting = "cp6.wms_space_target_v1_tenant";
    private Guid Tenant => db.CurrentTenantId;

    internal sealed record DefinitionBody(Guid WarehouseId, EngineeringSourceRefV1 Site, Guid TargetId,
        EngineeringSourceRefV1? Predecessor, Guid[] Members, SpaceTargetMappingV1[] Mappings);

    private sealed class DefinitionRow
    {
        public Guid TargetId { get; init; }
        public long Revision { get; init; }
        public string Digest { get; init; } = "";
        public byte[] Body { get; init; } = [];
    }

    private sealed class PrecheckRow
    {
        public string Digest { get; init; } = "";
        public byte[] Body { get; init; } = [];
    }

    internal async Task Hold(CancellationToken ct)
    {
        // SET LOCAL 随保存点回滚。持锁登记仅在取得锁后写入。
        var held = await db.Database.SqlQuery<string>($"""
            SELECT coalesce(pg_catalog.current_setting({HeldSetting}, true), '') AS "Value"
            """).SingleAsync(ct);
        if (held == Tenant.ToString("D")) return;

        var key = $"cp6.wms-space-target.v1/{Tenant:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({key}, 0))
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.set_config({HeldSetting}, {Tenant.ToString("D")}, true)
            """, ct);
    }

    private IQueryable<DefinitionRow> Versions() => db.Database.SqlQuery<DefinitionRow>($"""
        SELECT target_id AS "TargetId", revision AS "Revision", digest AS "Digest", body AS "Body"
        FROM cp6_wms_space_target_v1.definitions
        WHERE tenant_id={Tenant} AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
        """);

    internal async Task<SpaceTargetDefinitionV1?> Definition(Guid target, long? revision, CancellationToken ct)
    {
        var row = await Versions().Where(v => v.TargetId == target && (revision == null || v.Revision == revision))
            .OrderByDescending(v => v.Revision).FirstOrDefaultAsync(ct);
        return row == null ? null : Decode(row);
    }

    internal async Task<SpaceTargetDefinitionV1[]> Catalogue(Guid warehouse, int skip, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<DefinitionRow>($"""
            SELECT DISTINCT ON (target_id) target_id AS "TargetId", revision AS "Revision",
                digest AS "Digest", body AS "Body"
            FROM cp6_wms_space_target_v1.definitions
            WHERE tenant_id={Tenant} AND warehouse_id={warehouse}
                AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY target_id, revision DESC
            """).OrderBy(v => v.TargetId).Skip(skip).Take(50).ToArrayAsync(ct);
        return rows.Select(Decode).ToArray();
    }

    internal async Task<SpaceTargetDefinitionV1[]> MemberHistory(Guid[] members, Guid[] anchors, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<DefinitionRow>($"""
            SELECT target_id AS "TargetId", revision AS "Revision", digest AS "Digest", body AS "Body"
            FROM cp6_wms_space_target_v1.definitions
            WHERE tenant_id={Tenant} AND (member_ids && {members} OR anchor_ids && {anchors})
                AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).ToArrayAsync(ct);
        return rows.Select(Decode).ToArray();
    }

    internal async Task<SpaceTargetDefinitionV1> Append(Guid operation, long revision, DefinitionBody definition, CancellationToken ct)
    {
        var bytes = MainOwnerOperationJournalV1.Encode(definition);
        var digest = MainOwnerOperationJournalV1.Digest(bytes);
        var anchors = definition.Mappings.Select(m => m.OperationalLocationId!.Value).Distinct().ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_space_target_v1.definitions
                (tenant_id,warehouse_id,target_id,revision,operation_id,member_ids,anchor_ids,body,digest)
            VALUES ({Tenant},{definition.WarehouseId},{definition.TargetId},{revision},{operation},{definition.Members},{anchors},{bytes},{digest})
            """, ct);
        return View(definition, revision, digest);
    }

    internal async Task Store(SpaceTargetPrecheckV1 precheck, CancellationToken ct)
    {
        var body = MainOwnerOperationJournalV1.Encode(precheck);
        var digest = MainOwnerOperationJournalV1.Digest(body);
        var decisions = precheck.Members.Select(m => m.MappingDecision!.Id).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_space_target_v1.prechecks
                (tenant_id,target_id,revision,operation_id,decision_ids,body,digest)
            VALUES ({Tenant},{precheck.TargetId},{Revision(precheck.Definition)},{precheck.OperationId},{decisions},{body},{digest})
            """, ct);
    }

    internal async Task<SpaceTargetPrecheckV1?> Precheck(Guid? operation, Guid? decision, CancellationToken ct)
    {
        var ids = decision is { } value ? new[] { value } : Array.Empty<Guid>();
        var row = await db.Database.SqlQuery<PrecheckRow>($"""
            SELECT digest AS "Digest", body AS "Body"
            FROM cp6_wms_space_target_v1.prechecks
            WHERE tenant_id={Tenant} AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND (operation_id={operation} OR ({decision}::uuid IS NOT NULL AND decision_ids @> {ids}))
            ORDER BY operation_id
            LIMIT 1
            """).SingleOrDefaultAsync(ct);
        return row == null ? null : Decode<SpaceTargetPrecheckV1>(row.Body, row.Digest);
    }

    internal static long Revision(EngineeringSourceRefV1 reference) =>
        long.Parse(reference.Version, NumberStyles.None, CultureInfo.InvariantCulture);

    private static SpaceTargetDefinitionV1 Decode(DefinitionRow row)
    {
        var definition = Decode<DefinitionBody>(row.Body, row.Digest);
        if (definition.TargetId != row.TargetId) throw SpaceTargetDefinitionService.Unavailable();
        return View(definition, row.Revision, row.Digest);
    }

    private static T Decode<T>(byte[] bytes, string digest)
    {
        if (MainOwnerOperationJournalV1.Digest(bytes) != digest)
            throw SpaceTargetDefinitionService.Unavailable();
        return JsonSerializer.Deserialize<T>(bytes) ?? throw SpaceTargetDefinitionService.Unavailable();
    }

    private static SpaceTargetDefinitionV1 View(DefinitionBody definition, long revision, string digest) =>
        new(definition.WarehouseId, definition.Site.Id, definition.TargetId,
            new(SpaceTargetDefinitionService.DefinitionOwner, definition.TargetId, revision.ToString(CultureInfo.InvariantCulture), digest),
            definition.Site, definition.Predecessor, definition.Members, definition.Mappings);
}
