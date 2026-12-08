using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

internal sealed class EngineeringBomMaterialStoreV1(CP6Context db, EngineeringSourceCutV1? cut = null)
{
    // 写者先持 BOM 原件写锁，决定、审批和工单固定共享同一锁序。
    internal async Task Fence(CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty || db.Database.CurrentTransaction == null)
            throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503);
        await EngineeringBaselineSourceFenceV1.Lock(db, "bom_material", "LOCK TABLE cp6_engineering_bom_v1.material_approvals,cp6_engineering_bom_v1.work_order_material_refs IN ROW SHARE MODE", ct);
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT (count(*)=2 AND EXISTS (
              SELECT FROM pg_catalog.pg_trigger guard WHERE guard.tgrelid='cp6_engineering_bom_v1.work_order_material_refs'::regclass
                AND guard.tgname='material_ref_owner' AND guard.tgtype=7 AND guard.tgenabled IN ('O','A') AND guard.tgqual IS NULL
                AND guard.tgfoid='cp6_engineering_bom_v1.check_material_work_order()'::regprocedure)) AS "Value" FROM pg_catalog.pg_trigger t
            WHERE (t.tgrelid,t.tgname) IN (('cp6_engineering_bom_v1.material_approvals'::regclass,'material_approval_immutable'),
              ('cp6_engineering_bom_v1.work_order_material_refs'::regclass,'material_ref_immutable'))
              AND t.tgfoid='cp6_scope_authorization_v1.immutable()'::regprocedure AND t.tgtype=58
              AND t.tgenabled IN ('O','A') AND t.tgqual IS NULL
            """).SingleAsync(ct)) throw Error("BOM_MATERIAL_STORE_UNAVAILABLE", 503);
    }

    private sealed record ApprovalRow(byte[] Bytes, string Digest, Guid Operation);
    internal async Task<BomMaterialApprovalV1?> Approval(EngineeringSourceRefV1 bom, CancellationToken ct)
    {
        var version = Revision(bom.Version);
        if (cut is not null && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_engineering_bom_v1.material_approvals
              WHERE tenant_id={db.CurrentTenantId} AND bom_id={bom.Id} AND revision={version}
                AND (substitution_writer_xid IS NULL OR
                     (substitution_writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                      AND pg_catalog.pg_visible_in_snapshot(substitution_writer_xid, CAST({cut.Snapshot} AS pg_snapshot))))) AS "Value"
            """).SingleAsync(ct)) return null;
        var row = await db.Database.SqlQuery<ApprovalRow>($"""
            SELECT body_bytes AS "Bytes", digest AS "Digest", operation_id AS "Operation" FROM cp6_engineering_bom_v1.material_approvals
            WHERE tenant_id={db.CurrentTenantId} AND bom_id={bom.Id} AND revision={version}
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var original = JsonSerializer.Deserialize<BomMaterialApprovalV1>(row.Bytes, EngineeringProductStoreV1.Json);
        if (original?.TenantId != db.CurrentTenantId || original.Bom != bom || original.OperationId != row.Operation
            || EngineeringProductStoreV1.Digest(row.Bytes) != row.Digest) throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503);
        return original;
    }

    internal async Task AddApproval(BomMaterialApprovalV1 value, CancellationToken ct)
    {
        var bytes = EngineeringProductStoreV1.Encode(value);
        if (bytes.Length > 8388608) throw Error("BOM_SIZE_LIMIT", 400);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_engineering_bom_v1.material_approvals(tenant_id,bom_id,revision,operation_id,body_bytes,digest)
            VALUES({db.CurrentTenantId},{value.Bom.Id},{Revision(value.Bom.Version)},{value.OperationId},{bytes},{EngineeringProductStoreV1.Digest(bytes)})
            """, ct);
    }

    internal sealed record ApprovalWindow(long Version, DateTimeOffset From, DateTimeOffset To);
    private sealed record ScopeRow(long Version, string Options, string Starts, string Ends);

    internal async Task<List<ApprovalWindow>> OverlappingWindows(EngineeringSourceRefV1 bom, BomMaterialScopeV1 scope,
        bool later, CancellationToken ct)
    {
        var version = Revision(bom.Version);
        var visible = cut is null ? null : await db.Database.SqlQuery<long>($"""
            SELECT revision AS "Value" FROM cp6_engineering_bom_v1.material_approvals
            WHERE tenant_id={db.CurrentTenantId} AND bom_id={bom.Id}
              AND CASE WHEN {later} THEN revision>{version} ELSE revision<{version} END
              AND (substitution_writer_xid IS NULL OR
                   (substitution_writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                    AND pg_catalog.pg_visible_in_snapshot(substitution_writer_xid, CAST({cut.Snapshot} AS pg_snapshot))))
            """).ToArrayAsync(ct);
        var rows = await db.Database.SqlQuery<ScopeRow>($"""
            WITH scopes AS MATERIALIZED (
              SELECT a.revision, convert_from(v.body_bytes,'UTF8')::jsonb->'body'->'materialScope' AS scope
              FROM cp6_engineering_bom_v1.material_approvals a JOIN cp6_engineering_bom_v1.versions v
                USING(tenant_id,bom_id,revision)
              WHERE a.tenant_id={db.CurrentTenantId} AND a.bom_id={bom.Id}
                 AND CASE WHEN {later} THEN a.revision>{version} ELSE a.revision<{version} END
                 AND (CAST({visible} AS bigint[]) IS NULL OR a.revision=ANY(CAST({visible} AS bigint[]))))
            SELECT revision AS "Version", scope->>'options' AS "Options", scope->>'validFrom' AS "Starts",
              scope->>'validTo' AS "Ends" FROM scopes WHERE scope->'businessProduct'->>'id'={scope.BusinessProduct.Id.ToString()}
                AND scope->>'workOrderBaseCode'={scope.WorkOrderBaseCode} AND scope->>'customerCode'={scope.CustomerCode}
            """).ToArrayAsync(ct);
        var from = EngineeringBomValuesV1.MaterialTime(scope.ValidFrom);
        var to = EngineeringBomValuesV1.MaterialTime(scope.ValidTo);
        var windows = new List<ApprovalWindow>();
        foreach (var row in rows)
        {
            var start = EngineeringBomValuesV1.MaterialTime(row.Starts);
            var end = EngineeringBomValuesV1.MaterialTime(row.Ends);
            if (end <= from || start >= to) continue;
            var options = JsonSerializer.Deserialize<EngineeringOptionV1[]>(row.Options, EngineeringProductStoreV1.Json)
                ?? throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503);
            if (EngineeringBomValuesV1.SameOptions(options, scope.Options))
                windows.Add(new(row.Version, start < from ? from : start, end > to ? to : end));
        }
        return windows;
    }

    // 每两个相邻边界间有效的是覆盖该片段的最高版本。边界同刻统一处理，保持左闭右开。
    internal static HashSet<long> EffectiveVersions(List<ApprovalWindow> windows)
    {
        var boundaries = windows.SelectMany(w => new[] { (At: w.From, w.Version, Starts: true), (At: w.To, w.Version, Starts: false) });
        var active = new SortedSet<long>();
        var effective = new HashSet<long>();
        foreach (var boundary in boundaries.OrderBy(b => b.At).GroupBy(b => b.At))
        {
            foreach (var change in boundary)
            {
                if (change.Starts) active.Add(change.Version);
                else active.Remove(change.Version);
            }
            if (active.Count != 0) effective.Add(active.Max);
        }
        return effective;
    }

    internal sealed record PinRow(Guid BomId, long Revision, Guid OperationId, string WorkOrderNo,
        DateTimeOffset FixedAt, byte[] Options);
    internal Task<PinRow?> Pin(Guid order, CancellationToken ct) => db.Database.SqlQuery<PinRow>($"""
        SELECT bom_id AS "BomId", revision AS "Revision", operation_id AS "OperationId", work_order_no AS "WorkOrderNo",
          fixed_at AS "FixedAt", options_bytes AS "Options" FROM cp6_engineering_bom_v1.work_order_material_refs
        WHERE tenant_id={db.CurrentTenantId} AND work_order_id={order}
        """).SingleOrDefaultAsync(ct);

    internal Task AddPin(BomWorkOrderMaterialRefV1 pin, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO cp6_engineering_bom_v1.work_order_material_refs(tenant_id,work_order_id,bom_id,revision,operation_id,fixed_at,work_order_no,options_bytes)
        VALUES({db.CurrentTenantId},{pin.WorkOrderId},{pin.Approval.Bom.Id},{Revision(pin.Approval.Bom.Version)},
          {pin.OperationId},{pin.FixedAt},{pin.WorkOrderNo},{EngineeringProductStoreV1.Encode(pin.Options)})
        """, ct);
}
