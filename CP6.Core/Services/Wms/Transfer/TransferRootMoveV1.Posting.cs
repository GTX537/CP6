using System.Numerics;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.StockKernel.StockDirectMoveValuesV1;

namespace CP6.Core.Services.Wms.Transfer;

internal sealed partial class TransferRootMoveV1
{
    private sealed record SourceRange(string Segment, decimal DemandFrom, decimal DemandTo, decimal RequestFrom,
        decimal RequestTo, string Root, decimal RootFrom, decimal RootTo);

    // 计划中的两腿只实现一次来源发生。已持有的组合资源同时保护缺行、设备发生键和已冻结的需求范围。
    private async Task RequirePostingSource(TransferRootStateV1 state, CancellationToken ct)
    {
        var request = state.Request;
        if (!StockProfileExecutorV1.Covers(db, "cp6_transfer_root_v1.source_ranges") ||
            !StockProfileExecutorV1.Covers(db, "cp6_transfer_root_v1.occurrences"))
            throw StockProfileRegistryV1.Unproven();
        if (string.IsNullOrWhiteSpace(state.Device) || string.IsNullOrWhiteSpace(state.OccurrenceKey) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT FROM cp6_transfer_root_v1.occurrences
                  WHERE tenant_id={Tenant} AND environment_id={environment} AND device={state.Device}
                    AND occurrence_key={state.OccurrenceKey} AND canonical={request.OriginalBusinessKey}) AS "Value"
                """).SingleAsync(ct))
            throw Error("SOURCE_EXECUTION_PROOF_MISSING", 422);

        var rows = await db.Database.SqlQuery<SourceRange>($"""
            SELECT segment AS "Segment", demand_from AS "DemandFrom", demand_to AS "DemandTo",
                request_from AS "RequestFrom", request_to AS "RequestTo", root_id AS "Root",
                root_from AS "RootFrom", root_to AS "RootTo"
              FROM cp6_transfer_root_v1.source_ranges
             WHERE tenant_id={Tenant} AND environment_id={environment} AND canonical={request.OriginalBusinessKey}
            """).ToDictionaryAsync(row => row.Segment, ct);
        BigInteger cursor = 0;
        foreach (var range in request.RangeMap)
        {
            var amount = Amount(range.RootSpan);
            var end = cursor + amount;
            if (amount <= 0 || Number(range.DemandFrom) != cursor || Number(range.RequestFrom) != cursor ||
                Number(range.DemandTo) != end || Number(range.RequestTo) != end ||
                !rows.Remove(range.SegmentKey, out var stored) || stored.Root != Key(range.RootSpan.RootRef) ||
                Scaled(stored.DemandFrom) != cursor || Scaled(stored.RequestFrom) != cursor ||
                Scaled(stored.DemandTo) != end || Scaled(stored.RequestTo) != end ||
                Scaled(stored.RootFrom) != Number(range.RootSpan.From) || Scaled(stored.RootTo) != Number(range.RootSpan.To))
                throw Error("SOURCE_BINDING_MISMATCH", 400);
            cursor = end;
        }
        if (rows.Count != 0 || cursor != Number(request.Quantity, positive: true))
            throw Error("SOURCE_BINDING_MISMATCH", 400);
    }

    // 数据库列为 numeric(21,8)，缩放值最多 21 位，decimal 可精确表示。
    private static BigInteger Scaled(decimal quantity) => new(quantity * 100_000_000m);
}
