using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryMathV1;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed partial class InventoryValuationOwnerV1
{
    private sealed record PoolState(long Version, Balance Balance, string Digest);
    private sealed record PoolRow(byte[] Original, string Numerator, string Denominator);
    private sealed record OriginalAmount(string Quantity, string Raw, long Version);

    private async Task<PoolState> HoldPool(Guid ledger, string pool, CancellationToken ct)
    {
        // 首次接管老池时从不可变收货行还原，不改旧层或制造历史版本。
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_inv_v1.pool_heads(tenant_id,ledger_id,pool_key,revision)
              SELECT {Tenant},{ledger},{pool},coalesce(max(pool_revision),0) FROM cp6_fin_inv_v1.effects
              WHERE tenant_id={Tenant} AND ledger_id={ledger} AND pool_key={pool}
            ON CONFLICT DO NOTHING
            """, ct);
        var version = await db.Database.SqlQuery<long>($"""
            SELECT revision AS "Value" FROM cp6_fin_inv_v1.pool_heads
            WHERE tenant_id={Tenant} AND ledger_id={ledger} AND pool_key={pool} FOR UPDATE
            """).SingleAsync(ct);
        var row = await db.Database.SqlQuery<PoolRow>($"""
            SELECT original AS "Original",value_n AS "Numerator",value_d AS "Denominator"
            FROM cp6_fin_inv_v1.pool_revisions WHERE tenant_id={Tenant} AND ledger_id={ledger}
              AND pool_key={pool} AND revision={version}
            """).SingleOrDefaultAsync(ct);
        if (row != null)
        {
            var original = JsonSerializer.Deserialize<Revision>(row.Original, WireOptions) ?? throw Corrupt();
            var value = new Fraction(BigInteger.Parse(row.Numerator, CultureInfo.InvariantCulture),
                BigInteger.Parse(row.Denominator, CultureInfo.InvariantCulture));
            var current = Balance.Empty.Move(Qty(original.AfterQty), value);
            var check = current.Snapshot(pool, version, Balance.Empty) with
            {
                BeforeQty = original.BeforeQty, BeforeUnroundedValue = original.BeforeUnroundedValue,
                DeltaQty = original.DeltaQty, DeltaUnroundedValue = original.DeltaUnroundedValue
            };
            if (check != original || Money(original.BeforeUnroundedValue) + Money(original.DeltaUnroundedValue) != Money(original.AfterUnroundedValue)
                || Qty(original.BeforeQty) + Money(original.DeltaQty) != current.Quantity) throw Corrupt();
            return new(version, current, Hash(original));
        }
        var old = await db.Database.SqlQuery<OriginalAmount>($"""
            SELECT s.base_qty AS "Quantity", l.raw_wire AS "Raw", e.pool_revision AS "Version"
            FROM cp6_fin_inv_v1.effects e JOIN cp6_fin_inv_v1.lines l USING(tenant_id,ledger_id,effect_id,uow_id)
            JOIN cp6_fin_inv_v1.sources s USING(tenant_id,ledger_id,part_id)
            WHERE e.tenant_id={Tenant} AND e.ledger_id={ledger} AND e.pool_key={pool} ORDER BY e.pool_revision
            """).ToArrayAsync(ct);
        if (old.Length != version || old.Where((x, i) => x.Version != i + 1).Any()) throw Corrupt();
        return new(version, old.Aggregate(Balance.Empty, (total, x) => total.Move(Qty(x.Quantity), Money(x.Raw))),
            Hash(new { ledger, pool, old }));
    }

    private async Task AdvancePool(Guid ledger, Revision snapshot, Balance after, Guid uow, CancellationToken ct)
    {
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_inv_v1.pool_heads SET revision={snapshot.RevisionNumber}
            WHERE tenant_id={Tenant} AND ledger_id={ledger} AND pool_key={snapshot.PoolId}
              AND revision={snapshot.PreviousRevision}
            """, ct) != 1) throw Stale();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_inv_v1.pool_revisions(tenant_id,ledger_id,pool_key,revision,uow_id,original,value_n,value_d)
            VALUES({Tenant},{ledger},{snapshot.PoolId},{snapshot.RevisionNumber},{uow},{Bytes(snapshot)},
              {Digits(after.Value.N)},{Digits(after.Value.D)})
            """, ct);
    }
}
