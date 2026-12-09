using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

public sealed partial class ResourceWriteGateV1
{
    // 调用方必须已经持有排程与执行两个实际 Owner 的当前准入权限。
    internal async Task RegisterScopeWithinOwnersAsync(OperationsAccessV1 scheduling, OperationsAccessV1 execution,
        EngineeringSourceRefV1 site, ResourceAdmissionScopeV1 declaration, CancellationToken ct)
    {
        if (scheduling.RequireResourceAdmissionCaller(db) != "SCHED" ||
            execution.RequireResourceAdmissionCaller(db) != "EXEC" ||
            scheduling.ActorId != execution.ActorId)
            throw Error("RESOURCE_ADMISSION_OWNER_REQUIRED", 403);
        if (declaration is null || site is null || declaration.Id == Guid.Empty || declaration.SiteId != site.Id
            || declaration.To <= declaration.From || !HasPostgresPrecision(declaration.From) || !HasPostgresPrecision(declaration.To)
            || declaration.Paths is null || declaration.Paths.Length != 2
            || string.IsNullOrWhiteSpace(declaration.EvidenceReference))
            throw Error("RESOURCE_SCOPE_DECLARATION_INVALID", 400);

        await RequireSite(scheduling, site, ct);
        await RequireSite(execution, site, ct);
        var scope = OperationsOwnerV1.Freeze(declaration);
        var revision = Revision(scope.Version);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE cp6_resource_control_v1.scope_declarations IN SHARE ROW EXCLUSIVE MODE", ct);
        await ResourceGateStoreV1.RequireNoLocalWrites(db, ["cp6_resource_control_v1.scope_declarations"], ct);
        var current = await db.Database.SqlQuery<long?>($"""
            SELECT revision AS "Value" FROM cp6_resource_control_v1.scope_declarations
            WHERE tenant_id={db.CurrentTenantId} AND scope_id={scope.Id} AND site_id={scope.SiteId}
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (revision != checked((current ?? 0) + 1)) throw Error("RESOURCE_SCOPE_VERSION_CHANGED", 412);
        var body = EngineeringProductStoreV1.Encode(scope);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_control_v1.scope_declarations(tenant_id,scope_id,site_id,revision,body_bytes)
            VALUES({db.CurrentTenantId},{scope.Id},{scope.SiteId},{revision},{body})
            """, ct);
    }

    public async Task<ResourceEffectPlanV1> ReadEffectAsync(string kind, Guid id, string version, CancellationToken ct = default)
    {
        var exact = Revision(version);
        try
        {
            return await Authority.ExecuteAsync(Resource(kind), "query", false, async (access, token) =>
            {
                var store = new ResourceGateStoreV1(db);
                await store.Fence(token);
                await store.Read(access, kind, id, token);
                var plan = await store.Effect(kind, id, exact, token) ?? throw ResourceGateStoreV1.NotFound();
                await RequireSite(access, plan.Site, token, requireCurrent: false);
                return plan;
            }, ct, readOnlyAuthorityFence: true);
        }
        catch (CP6.Core.Services.Erp.OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw ResourceGateStoreV1.NotFound();
        }
    }
}
