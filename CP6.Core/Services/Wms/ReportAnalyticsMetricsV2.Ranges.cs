using System.Numerics;
using static CP6.Core.Services.Wms.ReportAnalyticsProjectionV1;

namespace CP6.Core.Services.Wms;

internal static partial class ReportAnalyticsMetricsV2
{
    internal sealed record Activity(Guid Pool,ReturnStockSpanV1 Span,int Sign,DateTimeOffset? At,bool Origin,bool Demand);
    private sealed record Edge(BigInteger Position,int Index,int Direction);
    internal static string Bucket(int? days) => days switch
    {
        null => "UNKNOWN", < 0 => "FUTURE_ANOMALY", <= 30 => "D0_30", <= 60 => "D31_60", <= 90 => "D61_90", _ => "OVER_90"
    };

    // 在每个原根上扫描区间端点。只有最终余额为一的库位能持有该段，另一库位的出入不刷新这一段。
    internal static ReportRangeV2[] Ranges(List<Activity> events,IReadOnlyDictionary<Guid,AnalyticsCalendarV1?> sites,
        DateTimeOffset at,int idleDays,out HashSet<Guid> invalid)
    {
        var bad = new HashSet<Guid>();
        var result = new List<ReportRangeV2>();
        var zones = sites.ToDictionary(p => p.Key,p => p.Value == null ? null :
            TimeZoneInfo.FindSystemTimeZoneById(p.Value.TimeZone));
        foreach (var root in events.GroupBy(e => e.Span.RootId).OrderBy(g => g.Key))
        {
            var items = root.ToArray();
            var edges = items.SelectMany((e,i) => new[] { new Edge(Units(e.Span.From),i,1),new Edge(Units(e.Span.To),i,-1) })
                .OrderBy(e => e.Position).ToArray();
            var balance = new Dictionary<Guid,int>();
            var births = new SortedSet<(DateTimeOffset? At,int Index)>();
            var demand = new SortedSet<(DateTimeOffset? At,int Index)>();
            var entries = new Dictionary<Guid,SortedSet<(DateTimeOffset? At,int Index)>>();
            for (var i=0;i<edges.Length-1;i++)
            {
                var edge = edges[i];
                var e = items[edge.Index];
                var pool = e.Pool;
                var next = balance.GetValueOrDefault(pool) + edge.Direction*e.Sign;
                if (next == 0) balance.Remove(pool);
                else balance[pool] = next;
                void Update(SortedSet<(DateTimeOffset? At,int Index)> times)
                {
                    if (edge.Direction == 1) times.Add((e.At,edge.Index));
                    else times.Remove((e.At,edge.Index));
                }
                if (e.Origin) Update(births);
                if (e.Demand) Update(demand);
                if (e.Sign > 0)
                {
                    if (!entries.TryGetValue(pool,out var times)) entries.Add(pool,times = []);
                    Update(times);
                }
                var end = edges[i+1].Position;
                if (end == edge.Position || balance.Count == 0) continue;
                if (balance.Count != 1 || balance.First().Value != 1)
                {
                    bad.UnionWith(balance.Keys);
                    continue;
                }
                var id = balance.First().Key;
                var zone = zones[id];
                var received = births.Count == 1 ? births.Min.At : null;
                var here = entries[id];
                var entered = here.Min.At.HasValue ? here.Max.At : null;
                var consumed = demand.Count == 0 || demand.Min.At.HasValue ? demand.Max.At : null;
                int? Days(DateTimeOffset? since) => zone != null && since.HasValue ?
                    (TimeZoneInfo.ConvertTime(at,zone).Date-TimeZoneInfo.ConvertTime(since.Value,zone).Date).Days : null;
                var age = Days(received);
                var locationDays = Days(entered);
                var demandDays = demand.Count == 0 ? age : Days(consumed);
                bool? Idle(int? days) => age is >= 0 && days is >= 0 ? Math.Min(age.Value,days.Value) >= idleDays : null;
                result.Add(new(id,root.Key,Format(edge.Position),Format(end),Format(end-edge.Position),
                    received,entered,consumed,age,locationDays,Bucket(age),Idle(locationDays),Idle(demandDays)));
            }
        }
        invalid = bad;
        return result.Where(r => !bad.Contains(r.PoolId)).ToArray();
    }
}
