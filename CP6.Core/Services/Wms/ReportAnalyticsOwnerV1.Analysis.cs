using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.ReportAnalyticsProjectionV1;

namespace CP6.Core.Services.Wms;

public sealed partial class ReportAnalyticsOwnerV1
{
    private sealed record OccurrenceRow(Guid Movement, string Owner, Guid Original, string Line, string Digest,
        string? Schema, string? Kind, string? Mode, string? Producer, string? Occurrence, string? Effect);

    // 切点未内嵌发生叶子。只按已披露的库位流水取该切点可见的同一原账，不以执行号或流水条数替代业务发生。
    private async Task BindOccurrences(Scope scope,StockSourceManifestV1 source,Projection data,CancellationToken ct)
    {
        var ids = data.Evidence.Where(e => e.MovementId.HasValue && e.ReversesLegId == null)
            .Select(e => e.MovementId!.Value).ToArray();
        if (ids.Length == 0) return;
        var rows = await db.Database.SqlQuery<OccurrenceRow>($"""
            SELECT l.movement_id AS "Movement",l.terminal_owner AS "Owner",l.terminal_id AS "Original",
                   l.line_key AS "Line",e.result_digest AS "Digest",p.intent->'manifest'->>'schema' AS "Schema",
                   p.intent->'manifest'->>'postingKind' AS "Kind",p.intent->>'mode' AS "Mode",
                   p.leaf->>'producer' AS "Producer",p.leaf->>'occurrenceKey' AS "Occurrence",p.leaf->>'effectKey' AS "Effect"
            FROM cp6_stock_posting_v1.source_cuts c
            JOIN cp6_stock_posting_v1.legs l USING(tenant_id)
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            JOIN cp6_stock_posting_v1.results r ON (r.tenant_id,r.owner,r.terminal_id)=(l.tenant_id,l.terminal_owner,l.terminal_id)
            CROSS JOIN LATERAL (SELECT convert_from(l.body,'UTF8')::jsonb->'leaf' AS leaf,
                                        convert_from(r.original_intent,'UTF8')::jsonb AS intent) p
            WHERE c.tenant_id={db.CurrentTenantId} AND c.actor_id={scope.Report.ActorId} AND c.cut_id={source.CutId}
              AND l.movement_id=ANY({ids}) AND l.terminal_owner='WMS-STOCK-01' AND e.write_kind='POSTING'
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,c.stock_snapshot)
              AND p.intent->>'environment'={scope.Environment.ToString("D")}
            """).ToDictionaryAsync(r => r.Movement,ct);
        for (var i=0;i<data.Evidence.Length;i++)
        {
            var e = data.Evidence[i];
            if (e.MovementId is not Guid id || !rows.TryGetValue(id,out var r) ||
                r.Owner != e.Owner || r.Original.ToString("D") != e.Id || r.Line != e.LineKey || r.Digest != e.Digest ||
                r.Schema != "STK-SOURCE-EXECUTION-1" || r.Mode is not ("REAL" or "DEMO") ||
                r.Kind is not ("RECEIPT" or "SHIP" or "CONSUME" or "MOVE" or "RETURN" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE" or "ADJUSTMENT") ||
                string.IsNullOrWhiteSpace(r.Producer) || string.IsNullOrWhiteSpace(r.Occurrence) ||
                string.IsNullOrWhiteSpace(r.Effect)) continue;
            var occurrence = Guid.TryParse(r.Occurrence,out var key) ? key.ToString("D") : r.Occurrence;
            data.Evidence[i] = e with { Occurrence = new(r.Schema,r.Kind,r.Mode,r.Producer,
                StockPlanContractV1.Digest("WAREHOUSE-OCCURRENCE/1",new { r.Producer,occurrence }),
                StockPlanContractV1.Digest("WAREHOUSE-EFFECT/1",new { r.Producer,occurrence,r.Effect })) };
        }
    }

    private BridgeWindowV2 Window(Scope scope,string[] warehouses,DateTimeOffset at) =>
        new(db.CurrentTenantId,scope.Report.ActorId,warehouses,at < DateTimeOffset.MinValue.AddDays(30)
            ? DateTimeOffset.MinValue : at.AddDays(-30),at);

    private async Task<WarehouseAnalysisV2> CaptureAnalysis(Scope scope,AnalyticsRequestV1 request,
        StockSourceCutStoreV1.Capture cut,Projection data,FrozenCards cards,CancellationToken ct)
    {
        var at = request.AsOf ?? cut.Manifest.ObservedAt;
        var warehouses = data.Rows.Select(r => r.Warehouse).Distinct().Order(StringComparer.Ordinal).ToArray();
        var policies = new Dictionary<string,AnalyticsCalendarV1?>(StringComparer.Ordinal);
        // 当前报表已经在读取运营卡时锁过日历，历史报表单独取得同一读门。
        var historical = request.Mode != "CURRENT";
        var readable = historical && await ReadableCalendar(scope,ct);
        var full = WholeWarehouse(scope.Stock,OperationsOwnerV1.Stock);
        foreach (var warehouse in warehouses)
        {
            var granted = await WarehouseGrant(scope,warehouse,ct);
            full &= granted;
            var site = historical
                ? readable && granted ? (await SiteDay(warehouse,at,ct)).Site : null
                : cards.Cards.FirstOrDefault(c => c.Warehouse == warehouse && c.SiteId.HasValue)?.SiteId;
            policies.Add(warehouse,site == null ? null : calendars!.Value.Sites.Single(c =>
                c.TenantId == db.CurrentTenantId && c.SiteId == site));
        }
        await BindOccurrences(scope,cut.Manifest,data,ct);
        var window = Window(scope,warehouses,at);
        // 桥窗口使用 UTC，独立核整仓范围。站点日历只约束需要当地日期的库存指标。
        var source = bridge != null && !historical && full ? await bridge.CaptureAsync(db,window,ct) : null;
        var health = ReportAnalyticsMetricsV2.Bridge(window,source);
        var result = ReportAnalyticsMetricsV2.Calculate(at,cut.Manifest,cut.Facts,data,policies,full,health);
        await CheckAnalysis(scope,result,ct);
        return result;
    }

    private async Task CheckAnalysis(Scope scope,WarehouseAnalysisV2 analysis,CancellationToken ct)
    {
        if (analysis.Calendars.Any(c => c.SiteId.HasValue))
            (await scope.Report.SourceAsync(OperationsOwnerV1.PhysicalSite,ct)).RequirePhysicalSiteSourceAccess(db);
        foreach (var site in analysis.Calendars)
            if ((site.SiteId.HasValue || analysis.Bridge.Cut != null) && !await WarehouseGrant(scope,site.Warehouse,ct))
                throw Hidden();
        if (analysis.Abc.Any(a => a.Rank != null) && !WholeWarehouse(scope.Stock,OperationsOwnerV1.Stock)) throw Hidden();
        if (analysis.Bridge is { Cut: { } cut, Schema: { } schema, Digest: { } digest })
        {
            var window = Window(scope,analysis.Calendars.Select(c => c.Warehouse).ToArray(),analysis.AsOf);
            async Task Check(CancellationToken token)
            {
                if (bridge == null || !WholeWarehouse(scope.Stock,OperationsOwnerV1.Stock) ||
                    !await bridge.CanReadAsync(db,window,schema,cut,digest,token)) throw Hidden();
            }
            await Check(ct);
            scope.Report.AtCommit(Check);
        }
    }
}
