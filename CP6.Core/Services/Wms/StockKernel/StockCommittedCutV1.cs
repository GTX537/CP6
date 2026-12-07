using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

// 只在库存 Owner 内发放。PostgreSQL 快照保留当时在途的事务，不以墙钟推断先后。
internal sealed class StockCommittedCutV1
{
    private readonly CP6Context context;
    private readonly Guid tenant;
    private readonly string snapshot;

    private StockCommittedCutV1(CP6Context context, string snapshot)
        => (this.context, tenant, this.snapshot) = (context, context.CurrentTenantId, snapshot);

    internal static async Task<StockCommittedCutV1> Capture(CP6Context db, CancellationToken ct)
    {
        var snapshot = await db.Database.SqlQueryRaw<string>(
            """SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync(ct);
        return new StockCommittedCutV1(db, snapshot);
    }

    internal string For(CP6Context db)
    {
        if (!ReferenceEquals(db, context) || db.CurrentTenantId != tenant)
            throw RmaFormalStoreV1.Error("STOCK_CUT_SCOPE_MISMATCH", 409);
        return snapshot;
    }
}
