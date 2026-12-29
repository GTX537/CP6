using System.Numerics;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Xunit;
using static CP6.Core.Services.Wms.ReportAnalyticsMetricsV2;

namespace CP6.Tests;

public sealed class ReportAnalyticsMetricsTests
{
    private static readonly Partition Each = new("SELF", null, "EA","1");
    private static Issue Line(string product, int units, string occurrence = "one", Partition? group = null) =>
        new(new("Products",product),product,group ?? Each,"Provider",occurrence,units * new BigInteger(100_000_000));

    [Fact]
    public void WP1045_incomplete_abc_orders_by_product_without_disclosing_score()
    {
        var masked = Rank([Line("B",40),Line("B",40,"two"),Line("A",20)],false);
        Assert.Equal(["A","B","A","B"],masked.Select(a => a.ProductId));
        Assert.All(masked,a => { Assert.Null(a.Score); Assert.Null(a.Rank); Assert.Null(a.Grade); });
    }

    [Theory]
    [InlineData("SOURCE")]
    [InlineData("EXTERNAL")]
    public void WP1045_missing_positive_source_only_obscures_returns(string opposite)
    {
        var at = new DateTimeOffset(2025,1,30,12,0,0,TimeSpan.Zero);
        var pool = Guid.NewGuid();
        var root = Guid.NewGuid();
        var original = Guid.NewGuid();
        var reference = new FulfilmentRefV1("Products","A","1",new string('a',64));
        var unit = new ReturnStockCodeV1("EA","1");
        var dimensions = new ReturnStockDimensionsV1(Guid.NewGuid(),reference,new("NOT_APPLICABLE",null,reference),
            new("SELF",reference),unit,unit,unit,new("NOT_TRACKED",null,null,reference),null,null);
        var birth = new StockSourceRootV1(root,dimensions,reference,original,"WMS-IN-01","1");
        var row = new AnalyticsRowV1(pool,"W","L","A","","SELF",null,"EA","1","LOCATION",null,"10.00000000",
            null,null,"NOT_EVALUATED",null,null,null,null,null);
        var inbound = new AnalyticsEvidenceV1(pool,"MOVEMENT",birth.OriginalOwner,original.ToString("D"),"1","digest",
            "schema","domain","in","other",null,"LOCATION","10",at,[new(root,"0","10")],LineKey:"1");
        var counter = inbound with { LegId="other",OppositeLegId="in",Position=opposite,SignedQuantity="-10" };
        var manifest = new StockSourceManifestV1(Guid.NewGuid(),pool,[pool],null,null,"CURRENT",null,"schema","domain",
            at,[],"COMPLETE",null,1,50,"digest");
        var calendar = new Dictionary<string,AnalyticsCalendarV1?> { ["W"]=new(Guid.NewGuid(),dimensions.SiteId,"UTC","1") };
        var health = Bridge(new(Guid.NewGuid(),Guid.NewGuid(),["W"],at.AddDays(-30),at),null);
        WarehouseAnalysisV2 Analyze(AnalyticsRowV1[] rows,AnalyticsEvidenceV1 leg) =>
            Calculate(at,manifest,[new(pool,"ROOT",Root:birth)],new(rows,[],[leg,counter],[]),calendar,true,health);

        var analysis = Analyze([row],inbound);
        var month = Assert.Single(analysis.Months);
        Assert.Null(month.Returns);
        Assert.Equal("RETURN_SOURCE_UNKNOWN",month.Reason);
        Assert.Contains("RETURN_SOURCE_UNKNOWN",analysis.Reasons);
        Assert.Equal("10.00000000",month.Inbound);
        Assert.Equal("10.00000000",month.Closing);
        Assert.DoesNotContain("INCOMPLETE_DENOMINATOR",analysis.Reasons);
        var missing = row with { PoolId=Guid.NewGuid(),Quantity=null,QuantityReason="STOCK_BOOK_UNPROVEN" };
        Assert.Contains("INCOMPLETE_DENOMINATOR",Analyze([row,missing],inbound).Reasons);
        var proven = inbound with { Occurrence=new("STK-SOURCE-EXECUTION-1","RETURN","REAL","Provider","event","effect") };
        Assert.Equal("10.00000000",Assert.Single(Analyze([row],proven).Months).Returns);
    }

    [Fact]
    public void WP1045_rank_complete_population_ties_occurrences_and_partitions()
    {
        var kg = Each with { Unit = "KG" };
        var input = Enumerable.Range(1,8).Select(i => Line("A",100,i.ToString())).Concat([
            Line("C",5000,group:kg),Line("B",5),Line("B",10),Line("B",135),Line("D",0)]).Reverse().ToArray();
        var result = Rank(input,true);
        var freq = result.Where(r => r.Metric == "FREQUENCY").ToArray();
        Assert.Equal(["A","B","C","D"],freq.Select(a => a.ProductId));
        Assert.Equal(["8","1","1","0"],freq.Select(a => a.Score));
        Assert.Equal(["A","B","C",null],freq.Select(a => a.Grade));
        Assert.Equal("NO_ACTIVITY",freq[3].State);
        Assert.Null(freq[3].Rank);
        Assert.All(freq,r => Assert.Equal("10",r.Denominator));
        var alone = Assert.Single(result,r => r.Unit == "KG");
        Assert.Equal("C",alone.Grade);
        Assert.Equal("5000.00000000",alone.Denominator);
        var grades = Rank([Line("A",800),Line("B",150),Line("C",50)],true);
        Assert.Equal(["A","B","C"],grades.Where(r => r.Metric == "QUANTITY").Select(r => r.Grade));
        var otherOwner = Each with {Owner="CUSTOMER",OwnerCode="X"};
        var separate = Rank([Line("A",800),Line("B",150,group:otherOwner),Line("C",50,group:Each with {UnitVersion="2"})],true);
        Assert.All(separate.Where(r => r.Metric == "QUANTITY"),r => Assert.Equal("C",r.Grade));
        var large = Rank(Enumerable.Range(0,5010).Select(i => Line($"P{i:D5}",1)).ToArray(),true);
        Assert.Equal(10020,large.Length);
        Assert.All(large.Where(a => a.Metric == "FREQUENCY"),a => Assert.Equal("5010",a.Denominator));
    }

    [Theory]
    [InlineData(0,true,"NO_DATA")]
    [InlineData(-1,true,"UNRESOLVED")]
    [InlineData(5,false,"INCOMPLETE_DENOMINATOR")]
    public void WP1045_zero_negative_or_masked_never_rank(int score,bool complete,string state)
    {
        var result = Rank([Line("P",score)],complete);
        Assert.Equal(2,result.Length);
        Assert.All(result,a => {
            Assert.Null(a.Grade);
            Assert.Null(a.Rank);
            Assert.Equal(state,a.State);
        });
        if (score < 0) Assert.Equal("-1.00000000",result.Single(a => a.Metric == "QUANTITY").Score);
    }

    [Theory]
    [InlineData(0,"D0_30")]
    [InlineData(30,"D0_30")]
    [InlineData(31,"D31_60")]
    [InlineData(60,"D31_60")]
    [InlineData(61,"D61_90")]
    [InlineData(90,"D61_90")]
    [InlineData(91,"OVER_90")]
    [InlineData(-1,"FUTURE_ANOMALY")]
    [InlineData(null,"UNKNOWN")]
    public void WP1045_original_age_boundaries(int? days,string bucket) => Assert.Equal(bucket,Bucket(days));

    [Fact]
    public void WP1045_exact_correction_excludes_cancelled_shares_once()
    {
        var root = Guid.NewGuid();
        var leg = new AnalyticsEvidenceV1(Guid.NewGuid(),"MOVEMENT","WMS-STOCK-01","id","1","digest",
            "schema","domain","leg","other",null,"LOCATION","-30",DateTimeOffset.UtcNow,[new(root,"0","30")],Account:"location");
        var partial = leg with { LegId="return",ReversesLegId="leg",SignedQuantity="5",Ranges=[new(root,"0","5")] };
        Assert.Equal(new ReturnStockSpanV1(root,"5","30"),Assert.Single(Remaining(leg,[partial])!));
        Assert.Empty(Remaining(leg,[partial,partial with { SignedQuantity="25",Ranges=[new(root,"5","30")] }])!);
        Assert.Null(Remaining(leg,[partial,partial]));
        Assert.Null(Remaining(leg,[partial with { Account = "other" }]));
        Assert.Null(Remaining(leg,[partial with { Ranges=[new(root,"29","34")] }]));
    }

    [Fact]
    public void WP1045_bridge_separate_receipts_manual_compensation_and_sample()
    {
        var end = DateTimeOffset.Parse("2025-05-01T00:00:00Z");
        var window = new BridgeWindowV2(Guid.NewGuid(),Guid.NewGuid(),["W"],end.AddDays(-30),end);
        var events = new[] {"SUCCESS","SUCCESS","SUCCESS","FAILED","DEAD"}
            .Select((s,i) => new BridgeEventV2(i.ToString(),end.AddDays(-i-1),s,i == 0 ? "APPLIED" : "UNKNOWN", $"B{i}")).ToArray();
        var cut = new BridgeCutV2(window,"INT-OPS/1","cut-1",end,true,events,null);
        var health = Bridge(window,cut);
        Assert.Equal("0.6",health.Transport.Rate);
        Assert.Equal(1,health.FailedRetryQueue);
        Assert.Equal(1,health.Dead);
        Assert.Null(health.Business.Rate);
        Assert.Equal(4,health.ApplicationUnknown);
        Assert.Equal("0.2",health.Application.Rate);
        var outcomes = new[] {"SUCCESS","SKIPPED","COMPENSATED","FAILED","SUCCESS"}
            .Select((s,i) => new BridgeReceiptV2($"B{i}",s)).ToArray();
        var complete = Bridge(window,cut with { Receipts = [..outcomes,outcomes[0]] });
        Assert.Equal("0.4",complete.Business.Rate);
        Assert.Equal(5,complete.Business.Denominator);
        Assert.Null(Bridge(window,cut with { Receipts = [..outcomes,new("B0","FAILED")] }).Business.Rate);
        Assert.Null(Bridge(window,cut with { Complete=false }).Transport.Denominator);
        Assert.Null(Bridge(window,cut with { Events = [..events,events[0]] }).Transport.Rate);
        Assert.Null(Bridge(window,cut with { Events = [events[0] with { CreatedAt=end }] }).Transport.Rate);
        Assert.Equal("NO_DATA",Bridge(window,cut with { Events = [],Receipts=[] }).Transport.State);
        var all = Enumerable.Range(1,60).Select(i => new BridgeEventV2(i.ToString(),end.AddHours(-i),
            i == 1 ? "PENDING" : "IN_FLIGHT","UNKNOWN",i.ToString())).ToArray();
        var recent = Bridge(window,cut with { Events = all });
        Assert.Equal(60,recent.Transport.Denominator);
        Assert.Equal(1,recent.Pending);
        Assert.Equal(59,recent.InFlight);
        Assert.Equal(10,recent.Recent.Length);
    }

    [Fact]
    public void WP1045_four_age_buckets_100_and_foreign_root_movement()
    {
        var at = DateTimeOffset.Parse("2025-06-30T00:00:00Z");
        var pool = Guid.NewGuid();
        var other = Guid.NewGuid();
        var calendar = new AnalyticsCalendarV1(Guid.NewGuid(),Guid.NewGuid(),"UTC","UTC/1");
        var input = new[] { 10,45,75,120 }.Select((days,i) => new Activity(pool,
            new(Guid.NewGuid(),"0",((i+1)*10).ToString()),1,at.AddDays(-days),true,false)).ToList();
        input.Add(new(other,new(Guid.NewGuid(),"0","5"),1,at.AddDays(-1),true,false));
        var result = Ranges(input,new Dictionary<Guid,AnalyticsCalendarV1?> { [pool]=calendar,[other]=calendar },at,90,out var invalid);
        Assert.Empty(invalid);
        var here = result.Where(r => r.PoolId == pool).OrderBy(r => r.AgeDays).ToArray();
        Assert.Equal(["10.00000000","20.00000000","30.00000000","40.00000000"],here.Select(r => r.Quantity));
        Assert.Equal(["D0_30","D31_60","D61_90","OVER_90"],here.Select(r => r.Bucket));
        Assert.True(here[3].HandlingIdle);
        Assert.False(Assert.Single(result,r => r.PoolId == other).HandlingIdle);
    }

    [Fact]
    public void WP1045_root_activity_ranges_age_conservation_and_missing_origin()
    {
        var day = new DateTimeOffset(2025,6,30,12,0,0,TimeSpan.Zero);
        var site = new AnalyticsCalendarV1(Guid.NewGuid(),Guid.NewGuid(),"UTC","UTC/1");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var roots = Enumerable.Range(0,6).Select(_ => Guid.NewGuid()).ToArray();
        var events = new List<Activity>();
        void Add(Guid pool,Guid root,string start,string end,int sign,int days,bool origin=false,bool demand=false)
            => events.Add(new(pool,new(root,start,end),sign,day.AddDays(-days),origin,demand));
        foreach (var (root,days) in roots.Zip(new[] { 30,31,61,91,100,-1 }))
            Add(a,root,"0","10",1,days,root!=roots[4]);
        Add(a,roots[3],"0","4",-1,1);
        Add(b,roots[3],"0","4",1,1);
        Add(a,roots[3],"4","6",-1,0,demand:true);
        var ranges = Ranges(events,new Dictionary<Guid,AnalyticsCalendarV1?> { [a]=site,[b]=site },day,90,out var invalid);
        Assert.Empty(invalid);
        Assert.Equal(58m,ranges.Sum(r => decimal.Parse(r.Quantity,System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(6,ranges.Select(r => r.Bucket).Distinct().Count());
        var moved = Assert.Single(ranges,r => r.PoolId == b);
        Assert.Equal(91,moved.AgeDays);
        Assert.Equal(1,moved.LocationDays);
        Assert.False(moved.HandlingIdle);
        Assert.True(moved.DemandIdle);
        var untouched = Assert.Single(ranges,r => r.PoolId == a && r.RootId == roots[3]);
        Assert.True(untouched.HandlingIdle);
        Assert.True(untouched.DemandIdle);
        Assert.Null(Assert.Single(ranges,r => r.Bucket == "UNKNOWN").DemandIdle);
        Assert.Null(Assert.Single(ranges,r => r.Bucket == "FUTURE_ANOMALY").HandlingIdle);
        events.RemoveAll(e => e.Pool == a && e.Span.RootId == roots[3] && e.Span.From == "0" && e.Sign < 0);
        Ranges(events,new Dictionary<Guid,AnalyticsCalendarV1?> { [a]=site,[b]=site },day,90,out var duplicates);
        Assert.True(duplicates.SetEquals([a,b]));
    }
}
