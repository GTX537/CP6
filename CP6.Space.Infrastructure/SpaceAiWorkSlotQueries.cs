using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.Infrastructure;

/// <summary>
/// Production work-slot queries on the caller's tenant and current transaction.
/// Complete acquisition additionally holds TenantLockResource across initialization, count and write.
/// </summary>
public static class SpaceAiWorkSlotQueries
{
    public static string TenantLockResource(Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ArgumentException("Tenant is required.", nameof(tenantId));
        return $"cp6:space:ai-work-slots:{tenantId:N}";
    }

    public static async Task EnsureAsync(SpaceContext context, Guid tenantId, CancellationToken cancellationToken = default)
    {
        RequireProtocol(context, tenantId);
        for (var slotNo = 1; slotNo <= SpaceTenantAiWorkSlot.PlatformSlotCount; slotNo++)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."Space_TenantAiWorkSlot"
                    ("TenantId", "SlotNo", "RunId", "LeaseOwner", "LeaseExpiresAtUtc")
                VALUES ({tenantId}, {slotNo}, NULL, NULL, NULL)
                ON CONFLICT ("TenantId", "SlotNo") DO NOTHING
                """, cancellationToken);
        }
    }

    public static async Task<SpaceTenantAiWorkSlot?> FindExistingAsync(
        SpaceContext context, Guid tenantId, Guid runId, CancellationToken cancellationToken = default)
    {
        RequireProtocol(context, tenantId);
        if (runId == Guid.Empty) throw new ArgumentException("Run is required.", nameof(runId));
        var query = context.TenantAiWorkSlots.FromSqlInterpolated($"""
            SELECT * FROM public."Space_TenantAiWorkSlot"
            WHERE "TenantId" = {tenantId} AND "RunId" = {runId}
            FOR UPDATE
            """);
        return (await query.AsTracking().ToListAsync(cancellationToken)).SingleOrDefault();
    }

    public static async Task<int> CountActiveAsync(
        SpaceContext context, Guid tenantId, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        RequireProtocol(context, tenantId);
        RequireUtc(nowUtc);
        return await context.TenantAiWorkSlots.AsNoTracking().CountAsync(
            slot => slot.TenantId == tenantId && slot.RunId != null && slot.LeaseExpiresAtUtc > nowUtc,
            cancellationToken);
    }

    public static async Task<SpaceTenantAiWorkSlot?> FindAvailableAsync(
        SpaceContext context, Guid tenantId, int maxConcurrentRuns, DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        RequireProtocol(context, tenantId);
        if (maxConcurrentRuns is < 1 or > SpaceTenantAiWorkSlot.PlatformSlotCount)
            throw new ArgumentOutOfRangeException(nameof(maxConcurrentRuns));
        RequireUtc(nowUtc);
        var query = context.TenantAiWorkSlots.FromSqlInterpolated($"""
            SELECT * FROM public."Space_TenantAiWorkSlot"
            WHERE "TenantId" = {tenantId} AND "SlotNo" <= {maxConcurrentRuns}
              AND ("RunId" IS NULL OR "LeaseExpiresAtUtc" <= {nowUtc})
            ORDER BY "SlotNo" LIMIT 1 FOR UPDATE SKIP LOCKED
            """);
        var originalTimeout = context.Database.GetCommandTimeout();
        context.Database.SetCommandTimeout(originalTimeout is > 0 ? Math.Min(originalTimeout.Value, 30) : 30);
        try
        {
            return (await query.AsTracking().ToListAsync(cancellationToken)).SingleOrDefault();
        }
        finally
        {
            context.Database.SetCommandTimeout(originalTimeout);
        }
    }

    private static void RequireProtocol(SpaceContext context, Guid tenantId)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (tenantId == Guid.Empty || tenantId != context.CurrentTenantId)
            throw new SpaceTenantScopeException("AI work-slot queries require the current Space tenant.");
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A caller transaction is required for AI work-slot queries.");
        if (!context.Database.IsNpgsql())
            throw new InvalidOperationException("空间 AI 工作槽需要 PostgreSQL。");
    }

    private static void RequireUtc(DateTime nowUtc)
    {
        if (nowUtc.Kind != DateTimeKind.Utc) throw new ArgumentException("The work-slot clock must be UTC.", nameof(nowUtc));
    }
}
