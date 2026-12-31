using CP6.Core.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.Infrastructure;

internal static class SpaceResourceLocks
{
    public static async Task<bool> TryAcquireTransactionAsync(
        DbContext context, string resource, int timeoutMs, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational()) return true;
        if (!context.Database.IsNpgsql())
            throw new InvalidOperationException("空间事务资源锁需要 PostgreSQL。");
        return await DatabaseResourceLocks.TryAcquireTransactionAsync(context, resource, timeoutMs, cancellationToken);
    }

    // 只有独立测试提供程序可以使用注入的时钟，未知关系提供程序不得绕过数据库时间检查。
    internal static bool UseDatabaseClock(DbContext context)
    {
        if (context.Database.IsNpgsql()) return true;
        if (context.Database.ProviderName is "Microsoft.EntityFrameworkCore.Sqlite" or "Microsoft.EntityFrameworkCore.InMemory")
            return false;
        throw new InvalidOperationException("空间数据库时钟需要 PostgreSQL。");
    }
}
