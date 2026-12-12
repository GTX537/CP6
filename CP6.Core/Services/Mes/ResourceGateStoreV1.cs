using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Mes;

public sealed record ResourceEffectSegmentV1(DateTimeOffset ValidFrom, DateTimeOffset? ValidTo, string Lifecycle);
public sealed record ResourceEffectPlanV1(string Version, EngineeringSourceRefV1 Site, ResourceEffectSegmentV1[] Segments);

internal sealed record ResourceGateSubjectV1(ResourceSourceVersionV1 Resource, ResourceCapabilitySnapshotV1? Capability,
    ResourceAssignmentVersionV1? Assignment, ResourceEffectPlanV1? Effect);

internal sealed partial class ResourceGateStoreV1(CP6Context db)
{
    private static readonly string[] ResourceRelations =
    [
        "public.\"M_Machine\"", "public.\"T_WorkCenter\"",
        "cp6_resource_source_v1.heads", "cp6_resource_source_v1.versions",
        "cp6_resource_capability_v1.heads", "cp6_resource_capability_v1.versions",
        "cp6_resource_assignment_v1.heads", "cp6_resource_assignment_v1.versions",
        "cp6_resource_control_v1.effect_plans",
        "public.\"Space_Site\"", "cp6_physical_site_identity_v1.heads", "cp6_physical_site_identity_v1.versions",
        "public.\"Sys_User\"", "public.\"Sys_Role\"", "public.\"Sys_UserRole\"", "public.\"Sys_RoleMenu\"",
        "public.\"Sys_RoleAction\"", "public.\"Sys_MenuAction\"", "public.\"Sys_Menus\"",
        "public.\"Sys_RoleDataScope\"", "public.\"Sys_RoleFieldPerm\"", "public.\"Sys_Dept\"", "public.\"Sys_Tenants\""
    ];

    private readonly ResourceAssignmentStoreV1 assignments = new(db);
    private readonly ResourceCapabilityStoreV1 capabilities = new(db);

    internal async Task Fence(CancellationToken ct, bool factSnapshot = false)
    {
        RequireTransaction(db, factSnapshot);
        // 依既有资源、归属、能力 Owner 的台账门持锁。确认外层事务尚无本轮依赖的数据写入。
        await assignments.Fence(false, ct);
        await capabilities.Fence(false, ct);
        await RequireNoLocalWrites(db, factSnapshot
            ? [.. ResourceRelations, "public.\"Sys_Users\"", "public.\"Sys_Roles\"", "public.\"Sys_RoleMenus\"",
                "public.\"Sys_Depts\"", "cp6_authentication_v1.identity_admission_revisions"]
            : ResourceRelations, ct);
    }

    internal async Task<ResourceGateSubjectV1> Read(OperationsAccessV1 root, string kind, Guid id, CancellationToken ct)
    {
        var reader = await root.SourceAsync(ResourceSourceStoreV1.Resource(kind), ct);
        var source = await assignments.Sources.Read(reader, kind, id, null, ct);
        reader.AtCommit(last => reader.RequireResourceSource(db, kind, id, last));
        if (!source.SourcePresent || source.Source.GetProperty("control").GetProperty("isDeleted").GetBoolean())
            throw NotFound();

        var capabilityVersion = await capabilities.Head(kind, id, ct);
        var capability = capabilityVersion.HasValue ? await capabilities.Read(kind, id, capabilityVersion, ct) : null;
        var assignment = kind == "MACHINE" ? await Assignment(id, ct) : null;
        return new(source, capability, assignment, await Effect(kind, id, null, ct));
    }

    internal Task<ResourceAssignmentVersionV1?> Assignment(Guid id, CancellationToken ct)
        => assignments.Read(id, null, ct);

    private sealed record EffectRow(long Revision, byte[] Body);

    internal async Task<ResourceEffectPlanV1?> Effect(string kind, Guid id, long? revision, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<EffectRow>($"""
            SELECT revision AS "Revision", body_bytes AS "Body"
            FROM cp6_resource_control_v1.effect_plans
            WHERE tenant_id={db.CurrentTenantId} AND kind={kind} AND resource_id={id}
              AND ({revision}::bigint IS NULL OR revision={revision})
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var plan = JsonSerializer.Deserialize<ResourceEffectPlanV1>(row.Body, EngineeringProductStoreV1.Json);
        if (plan is null || plan.Version != row.Revision.ToString(CultureInfo.InvariantCulture) || plan.Segments.Length == 0)
            throw new OrderPriceCorrectionException("RESOURCE_EFFECT_ORIGINAL_UNAVAILABLE", 503);
        return plan;
    }

    internal static async Task RequireNoLocalWrites(CP6Context db, string[] names, CancellationToken ct)
    {
        // PG 按事务和保存点持有 DML 关系锁。已由当前事务写入的权威来源不得参与决定。
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM pg_catalog.pg_locks l
                JOIN unnest({names}) n(name) ON l.relation=pg_catalog.to_regclass(n.name)
                WHERE l.pid=pg_backend_pid() AND l.granted AND l.locktype='relation' AND l.mode='RowExclusiveLock'
                  AND l.database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=current_database())
            ) AS "Value"
            """).SingleAsync(ct))
            throw new OrderPriceCorrectionException("RESOURCE_COMMITTED_SOURCE_REQUIRED", 412);
    }

    internal static async Task RequireLegacyWriterAsync(CP6Context db, string kind, Guid id, CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("SELECT pg_catalog.to_regnamespace('cp6_resource_control_v1') IS NOT NULL AS \"Value\"").SingleAsync(ct))
            return;

        // 未登记对象只查登记标记，不为旧租户读出新版本、站点或准入原件。
        var canReadPlan = await db.Database.SqlQueryRaw<bool>(
            "SELECT pg_catalog.has_table_privilege('cp6_resource_control_v1.effect_plans','SELECT') AS \"Value\"").SingleAsync(ct);
        var registered = canReadPlan
            ? await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_resource_control_v1.effect_plans
                    WHERE tenant_id={db.CurrentTenantId} AND kind={kind} AND resource_id={id}) AS "Value"
                """).SingleAsync(ct)
            : await db.Database.SqlQuery<bool>($"""
                SELECT cp6_resource_control_v1.is_managed({db.CurrentTenantId},{kind},{id}) AS "Value"
                """).SingleAsync(ct);
        if (registered)
            throw new OrderPriceCorrectionException("WRITE_TOKEN_REQUIRED", 428);
    }

    private static void RequireTransaction(CP6Context db, bool factSnapshot)
    {
        if (!db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty
            || db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != (factSnapshot
                ? System.Data.IsolationLevel.Serializable : System.Data.IsolationLevel.ReadCommitted))
            throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);
    }

    internal static OrderPriceCorrectionException NotFound() => new("RESOURCE_NOT_FOUND", 404);
}
