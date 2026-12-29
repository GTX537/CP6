using System.Globalization;
using System.Numerics;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.ReportAnalyticsProjectionV1;

namespace CP6.Core.Services.Wms;

public sealed record WarehouseAnalysisV2(string Schema, Guid SourceCut, string SourceDigest, DateTimeOffset AsOf,
    string Algorithm, int IdleDays, string Period, string Scope, ReportCalendarV2[] Calendars, ReportMonthV2[] Months,
    ReportAbcV2[] Abc, int TotalRanges, ReportRangeV2[] Ranges, BridgeHealthV2 Bridge, string[] Reasons);
public sealed record ReportCalendarV2(string Warehouse, Guid? SiteId, string? Zone, string? Revision, string? Day, string? Reason);
public sealed record ReportMonthV2(Guid PoolId, string Warehouse, string Product, string Owner, string? OwnerCode,
    string? Unit, string? UnitVersion, string? Opening, string? Inbound, string? Outbound, string? Adjustment,
    string? Closing, string? TransferNet, string? Returns, string? Reason);
public sealed record ReportAbcV2(string Metric, string ProductOwner, string ProductId, string Product,
    string? Owner, string? OwnerCode, string? Unit, string? UnitVersion, string? Score, string? Cumulative,
    string? Denominator, int? Rank, string? Grade, string State);
public sealed record ReportRangeV2(Guid PoolId, Guid RootId, string From, string To, string Quantity,
    DateTimeOffset? ReceivedAt, DateTimeOffset? EnteredAt, DateTimeOffset? DemandAt, int? AgeDays, int? LocationDays,
    string Bucket, bool? HandlingIdle, bool? DemandIdle);

public sealed record BridgeWindowV2(Guid TenantId, Guid ActorId, string[] Warehouses, DateTimeOffset Start, DateTimeOffset End);
public sealed record BridgeEventV2(string Id, DateTimeOffset CreatedAt, string Transport, string Application, string BusinessId);
public sealed record BridgeReceiptV2(string BusinessId, string Outcome);
public sealed record BridgeCutV2(BridgeWindowV2 Window, string Schema, string Cut, DateTimeOffset ObservedAt,
    bool Complete, BridgeEventV2[] Events, BridgeReceiptV2[]? Receipts);
public sealed record ReportRateV2(int? Numerator, int? Denominator, string? Rate, string State);
public sealed record BridgeHealthV2(DateTimeOffset Start, DateTimeOffset End, string? Schema, string? Cut,
    DateTimeOffset? ObservedAt, string? Digest, ReportRateV2 Transport, ReportRateV2 Business, ReportRateV2 Application,
    int? FailedRetryQueue, int? Dead, int? InFlight, int? Pending, int? ApplicationUnknown, BridgeEventV2[] Recent);

// 仅接收已授权的完整创建窗口。提供者必须在当前事务内重核该窗口全部成员和业务字段的披露权。
public interface IReportBridgeSourceV2
{
    Task<BridgeCutV2?> CaptureAsync(CP6Context db, BridgeWindowV2 window, CancellationToken ct);
    Task<bool> CanReadAsync(CP6Context db, BridgeWindowV2 window, string schema, string cut, string digest, CancellationToken ct);
}

internal static partial class ReportAnalyticsMetricsV2
{
    internal const string DefinitionV2 = "WAREHOUSE_ANALYTICS/2";
    internal const int IdleDays = 90;
    internal sealed record Product(string Owner,string Id);
    internal sealed record Partition(string Owner,string? OwnerCode,string Unit,string UnitVersion);
    internal sealed record Issue(Product Product,string Code,Partition Group,string Producer,string Occurrence,BigInteger Net);

    // 输入是已按原腿扣减冲正的有符号份额。零分行也保留在已经冻结的产品集合中。
    internal static ReportAbcV2[] Rank(Issue[] input,bool complete)
    {
        var result = new List<ReportAbcV2>();
        foreach (var group in input.GroupBy(i => i.Group))
            Append(group.ToArray(),group.Key);
        Append(input,null);
        return result.ToArray();

        void Append(Issue[] population,Partition? partition)
        {
            var frequency = partition == null;
            var invalid = population.Any(i => i.Net.Sign < 0);
            var known = complete && !invalid;
            var scores = population.GroupBy(i => i.Product).Select(g => new
            {
                Product = g.Key, Code = g.First().Code,
                Score = frequency ? new BigInteger(g.Where(i => i.Net.Sign > 0)
                    .Select(i => (i.Producer,i.Occurrence)).Distinct().Count()) :
                    g.Aggregate(BigInteger.Zero,(sum,i) => sum+i.Net)
            });
            // 缺分母时不能从行序推断被隐藏的得分。
            var ordered = (complete
                ? scores.OrderByDescending(i => i.Score).ThenBy(i => i.Product.Owner,StringComparer.Ordinal)
                    .ThenBy(i => i.Product.Id,StringComparer.Ordinal)
                : scores.OrderBy(i => i.Product.Id,StringComparer.Ordinal).ThenBy(i => i.Product.Owner,StringComparer.Ordinal))
                .ToArray();
            string Write(BigInteger n) => frequency ? n.ToString(CultureInfo.InvariantCulture) : Format(n,38);
            var total = ordered.Aggregate(BigInteger.Zero,(sum,i) => sum+i.Score);
            BigInteger cumulative = 0;
            var rank = 0;
            foreach (var item in ordered)
            {
                var state = invalid ? "UNRESOLVED" : !complete ? "INCOMPLETE_DENOMINATOR" :
                    total.IsZero ? "NO_DATA" : item.Score.IsZero ? "NO_ACTIVITY" : "RANKED";
                var ranked = state == "RANKED";
                cumulative += item.Score;
                result.Add(new(frequency ? "FREQUENCY" : "QUANTITY",item.Product.Owner,item.Product.Id,item.Code,
                    partition?.Owner,partition?.OwnerCode,partition?.Unit,partition?.UnitVersion,
                    !complete || invalid && frequency ? null : Write(item.Score), ranked ? Write(cumulative) : null,
                    known ? Write(total) : null,ranked ? ++rank : null,
                    ranked ? ReportAbcPolicyV1.Grade(cumulative,total) : null,state));
            }
        }
    }

    internal static BridgeHealthV2 Bridge(BridgeWindowV2 window,BridgeCutV2? source)
    {
        static ReportRateV2 Rate(int n,int d) => d == 0 ? new(0,0,null,"NO_DATA") :
            new(n,d,((decimal)n/d).ToString("0.########",CultureInfo.InvariantCulture),"KNOWN");
        var unknown = new ReportRateV2(null,null,null,"UNKNOWN");
        BridgeHealthV2 Missing() => new(window.Start,window.End,null,null,null,null,unknown,unknown,unknown,
            null,null,null,null,null,[]);
        if (source is not { Complete:true, Schema:"INT-OPS/1", Events.Length: <= 100000 } ||
            string.IsNullOrWhiteSpace(source.Cut) || source.ObservedAt < window.End ||
            source.Window.TenantId != window.TenantId || source.Window.ActorId != window.ActorId ||
            source.Window.Start != window.Start || source.Window.End != window.End ||
            !source.Window.Warehouses.SequenceEqual(window.Warehouses)) return Missing();
        var events = source.Events;
        if (events.Any(e => string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.BusinessId) ||
            e.CreatedAt < window.Start || e.CreatedAt >= window.End ||
            e.Transport is not ("SUCCESS" or "FAILED" or "DEAD" or "IN_FLIGHT" or "PENDING") ||
            e.Application is not ("APPLIED" or "UNKNOWN" or "FAILED" or "SKIPPED" or "COMPENSATED")) ||
            events.DistinctBy(e => e.Id).Count() != events.Length) return Missing();
        var business = unknown;
        if (source.Receipts is { } receipts)
        {
            var keys = events.Select(e => e.BusinessId).ToHashSet(StringComparer.Ordinal);
            var distinct = receipts.Distinct().ToArray();
            if (keys.SetEquals(distinct.Select(r => r.BusinessId)) && distinct.Length == keys.Count &&
                distinct.All(r => r.Outcome is "SUCCESS" or "FAILED" or "SKIPPED" or "COMPENSATED"))
                business = Rate(distinct.Count(r => r.Outcome == "SUCCESS"),keys.Count);
        }
        int Count(string state) => events.Count(e => e.Transport == state);
        return new(window.Start,window.End,source.Schema,source.Cut,source.ObservedAt,
            StockPlanContractV1.Digest("WAREHOUSE-BRIDGE/1",source),Rate(Count("SUCCESS"),events.Length),business,
            Rate(events.Count(e => e.Application == "APPLIED"),events.Length),Count("FAILED"),Count("DEAD"),
            Count("IN_FLIGHT"),Count("PENDING"),events.Count(e => e.Application == "UNKNOWN"),
            events.OrderByDescending(e => e.CreatedAt).ThenBy(e => e.Id,StringComparer.Ordinal).Take(10).ToArray());
    }
}
