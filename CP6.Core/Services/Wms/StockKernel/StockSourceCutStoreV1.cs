using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed class StockSourceCutStoreV1(CP6Context db, Guid actor)
{
    internal sealed record Capture(StockSourceManifestV1 Manifest, Guid[] Cursors, StockSourceFactV1[] Facts,
        Guid[] DisclosurePools, Guid[] DisclosureMovements, StockNativeSourceHeadV1[] DisclosureSources, bool IncludesPrices)
    {
        internal StockSourcePageV1 Page(Guid? cursor)
        {
            var index = cursor is null ? 0 : Array.IndexOf(Cursors, cursor.Value) + 1;
            if (cursor is not null && index == 0) throw StockBirthDisclosureV1.Hidden();
            var next = index < Cursors.Length ? Cursors[index] : (Guid?)null;
            var status = Manifest.Coverage == "COMPLETE" && Cursors.Length != 0 ? "PARTIAL" : Manifest.Coverage;
            var page = new StockSourcePageV1(Manifest, index, cursor, next,
                Facts.Skip(index * Manifest.PageSize).Take(Manifest.PageSize).ToArray(), "", status);
            return page with { Digest = page.CalculateDigest() };
        }
    }

    internal async Task<Capture?> Read(Guid cutId, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value"
            FROM cp6_stock_posting_v1.source_cuts
            WHERE tenant_id={db.CurrentTenantId} AND actor_id={actor} AND cut_id={cutId}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        return bytes is null ? null : JsonSerializer.Deserialize<Capture>(bytes, StockPlanContractV1.Wire);
    }

    internal Task<int> Insert(Capture capture, StockCommittedCutV1 cut, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(capture, StockPlanContractV1.Wire);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.source_cuts(tenant_id,actor_id,cut_id,anchor_pool_id,stock_snapshot,body)
            VALUES({db.CurrentTenantId},{actor},{capture.Manifest.CutId},{capture.Manifest.AnchorPoolId},{cut.For(db)}::pg_snapshot,{bytes})
            ON CONFLICT (tenant_id,actor_id,cut_id) DO NOTHING
            """, ct);
    }
}
