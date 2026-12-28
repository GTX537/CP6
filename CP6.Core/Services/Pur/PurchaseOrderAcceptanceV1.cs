using System.Globalization;
using System.Numerics;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;

namespace CP6.Core.Services.Pur;

internal sealed record PoAcceptedPortionV1(Guid PartId, Guid LineId, Guid ScheduleId, Guid PortionId, string Unit,
    string AcceptedQty, FulfilmentRangeV1[] AcceptedRanges);
internal sealed record PoAcceptanceSnapshotV1(Guid ApplicationId, Guid? PreviousId, Guid ReceiptId, Guid OrderId,
    Guid RevisionId, string Digest, string State, PoAcceptedPortionV1[] Lines);

// 一份 GR 只占一个投影位置。保留旧版，不把更正当作增量再次累计。
internal sealed class PurchaseOrderAcceptanceV1(CP6Context db)
{
    private static OrderPriceCorrectionException Conflict() => Error("GR_PO_ACCEPTANCE_CONFLICT", 409);

    internal static PoAcceptanceSnapshotV1 Project(GrAcceptanceFactV1 fact)
    {
        var portions = new List<PoAcceptedPortionV1>();
        foreach (var line in fact.Lines)
        {
            var ranges = new List<FulfilmentRangeV1>();
            foreach (var segment in line.Segments)
            {
                // 保留所有分区的精度障碍，不能靠先合计抵消两个不精确的边界。
                var from = ConvertExact(segment.From, line);
                var to = ConvertExact(segment.To, line);
                if (from == null || to == null) return Snapshot("PRECISION_BLOCKED", []);
                if (segment.Quality == "ACCEPTED") ranges.Add(new(from, to));
            }
            var accepted = ranges.Sum(range => Quantity(range.To) - Quantity(range.From));
            if (accepted > Quantity(line.OrderQuantity)) throw Conflict();
            portions.Add(new(line.PartId, line.LineId, line.ScheduleId, line.PortionId, line.OrderUnit.Id,
                Six(accepted), ranges.ToArray()));
        }
        return Snapshot("APPLIED", portions.ToArray());

        PoAcceptanceSnapshotV1 Snapshot(string state, PoAcceptedPortionV1[] lines) =>
            new(fact.Id, fact.PreviousId, fact.ReceiptId, fact.PoId, fact.PoRevisionId, Hash(fact), state, lines);
    }

    private static string Six(decimal n) => n.ToString("0.000000", CultureInfo.InvariantCulture);

    private static string? ConvertExact(string position, GrAcceptancePartV1 line)
    {
        static BigInteger Ticks(string n) => new(Quantity(n) * 100000000m);
        var original = Ticks(line.OriginalQuantity);
        var order = Ticks(line.OrderQuantity);
        if (original <= 0 || order <= 0 || Ticks(position) > original ||
            (line.Unit == line.OrderUnit && original != order)) throw Conflict();
        var ticks = BigInteger.DivRem(Ticks(position) * order, original * 100, out var remainder);
        return remainder.IsZero ? Six((decimal)ticks / 1000000m) : null;
    }

    internal async Task<PoAcceptanceSnapshotV1?> ReadHead(Guid receipt, string cut, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            WITH visible AS (SELECT application_id,previous_id,body FROM cp6_po_v1.acceptance_snapshots
                WHERE tenant_id={db.CurrentTenantId} AND receipt_id={receipt}
                  AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(writer_xid,{cut}::pg_snapshot))
            SELECT p.body AS "Value" FROM visible p WHERE NOT EXISTS
              (SELECT FROM visible n WHERE n.previous_id=p.application_id)
            """).SingleOrDefaultAsync(ct);
        return bytes == null ? null : Read<PoAcceptanceSnapshotV1>(bytes);
    }

    internal async Task Append(GrAcceptanceFactV1 fact, string cut, CancellationToken ct)
    {
        var head = await ReadHead(fact.ReceiptId, cut, ct);
        if (head?.ApplicationId != fact.PreviousId || head != null &&
            (head.OrderId != fact.PoId || head.RevisionId != fact.PoRevisionId)) throw Conflict();
        var projection = Project(fact);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.acceptance_snapshots
                (tenant_id,po_id,revision_id,receipt_id,application_id,previous_id,fact_digest,state,body)
            VALUES ({db.CurrentTenantId},{fact.PoId},{fact.PoRevisionId},{fact.ReceiptId},{fact.Id},
                    {fact.PreviousId},{projection.Digest},{projection.State},{Serialize(projection)})
            """, ct);
    }
}
