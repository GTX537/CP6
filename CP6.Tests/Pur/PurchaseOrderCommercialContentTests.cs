using CP6.Core.Services.Pur;
using static CP6.Core.Services.Pur.PurchaseOrderCommercialOwner;

namespace CP6.Tests.Pur;

public sealed class PurchaseOrderCommercialContentTests
{
    [Fact]
    public void September_acceptance_uses_original_calendar_and_exposes_hard_date_conflicts()
    {
        var accepted = DateTimeOffset.Parse("2026-09-29T23:00:00Z");
        var policy = new ConfirmPolicy(Guid.NewGuid(), "模拟原摘要", "UTC", true, accepted.AddDays(30), true, []);
        var original = new Calendar("UTC", new(2026, 9, 1), new(2026, 10, 31),
            [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
            [new(2026, 10, 1), new(2026, 10, 2)], []);
        var delivery = new RfqDelivery(5, "WORKING_DAY", null, null, "PO_CONFIRMED", null, new("CALENDAR", "模拟采购日历", "1"), "BUYER");
        var originalDate = new DateOnly(2026, 10, 8);
        Assert.Equal((new DateOnly(2026, 9, 29), originalDate, "MEETS"),
            AssessDelivery(delivery, accepted, policy, original, originalDate, "HARD"));
        Assert.Equal("LATE_REQUESTED", AssessDelivery(delivery, accepted, policy, original, originalDate.AddDays(-1), "REQUESTED").Result);
        string Failure(RfqDelivery terms, Calendar? calendar, DateOnly hardDate) => Assert.Throws<CP6.Core.Services.Erp.OrderPriceCorrectionException>(
            () => AssessDelivery(terms, accepted, policy, calendar, hardDate, "HARD")).Message;
        Assert.Equal("PO_DELIVERY_CONFLICT", Failure(delivery, original, originalDate.AddDays(-1)));
        Assert.Equal("PO_DELIVERY_CONFLICT", Failure(delivery with { PromisedDate = originalDate.AddDays(1), JointInterpretation = "SAME_DATE" }, original, originalDate));
        Assert.Equal("PO_DELIVERY_UNRESOLVED", Failure(delivery, original with { Through = new(2026, 10, 3) }, originalDate));
        Assert.Equal("PO_DELIVERY_UNRESOLVED", Failure(delivery, original with { Open = [new(2026, 10, 1)] }, originalDate));
    }

    [Fact]
    public void Source_sets_use_one_canonical_order_but_price_tiers_keep_their_business_order()
    {
        var a = new RfqRef("模拟来源", "甲", "1");
        var b = new RfqRef("模拟来源", "乙", "2");
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var first = new { commercialRefs = new[] { a, b }, scheduleIds = ids, lines = new[] { new { grants = ids, tiers = new[] { "第一阶梯", "第二阶梯" } } } };
        var same = new { commercialRefs = new[] { b, a }, scheduleIds = ids.Reverse(), lines = new[] { new { grants = ids.Reverse(), tiers = new[] { "第一阶梯", "第二阶梯" } } } };
        var different = new { commercialRefs = new[] { a, b }, scheduleIds = ids, lines = new[] { new { grants = ids, tiers = new[] { "第二阶梯", "第一阶梯" } } } };
        Assert.Equal(Canonical(first), Canonical(same));
        Assert.NotEqual(Canonical(first), Canonical(different));
        Assert.NotEqual(Canonical(first), Canonical(new { commercialRefs = new[] { a, b with { Version = "3" } }, first.scheduleIds, first.lines }));
    }

    [Fact]
    public void Reordered_statements_fill_gaps_and_forks_quarantine_only_the_affected_schedule()
    {
        var schedule = Guid.NewGuid();
        var other = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var ack = Guid.NewGuid();
        var instant = DateTimeOffset.Parse("2026-09-29T16:00:00Z");
        var input = new Statement(schedule, new("供应商", "接受", "1"), null, "原流", 1, "ACCEPTED", "60.000000", "EA", "", instant, new("模拟", "证明", "1"), null);
        Statement Signed(Statement item) => item with { SemanticHash = ResponseHash("供应商甲", revision, "模拟发布摘要", item) };
        var first = Signed(input);
        var second = Signed(input with { Sequence = 2, PredecessorResponseRef = first.ResponseRef, ResponseRef = new("供应商", "反报价", "1"), Response = "COUNTEROFFER" });
        var independent = Signed(input with { ScheduleId = other, Quantity = "40.000000", ResponseRef = new("供应商", "另一交期", "1") });
        Assert.Equal("PENDING_PREDECESSOR", ProjectResponseHeads([(ack, second)])[schedule].State);
        var recovered = ProjectResponseHeads([(ack, second), (Guid.NewGuid(), first), (Guid.NewGuid(), first), (ack, independent)]);
        Assert.Equal("CURRENT", recovered[schedule].State);
        Assert.Equal("2", recovered[schedule].HeadRevision);
        Assert.Equal(second.ResponseRef, recovered[schedule].Response?.ResponseRef);
        Assert.Equal("1", recovered[other].HeadRevision);
        var fork = Signed(second with { ResponseRef = new("供应商", "撤回", "1"), Response = "WITHDRAWN" });
        var conflict = ProjectResponseHeads([(ack, first), (ack, second), (ack, fork), (ack, independent)]);
        Assert.Equal("CONFLICT", conflict[schedule].State);
        Assert.Null(conflict[schedule].Response);
        Assert.Equal("CURRENT", conflict[other].State);
        Assert.NotEqual(first.SemanticHash, Signed(first with { EffectiveAt = instant.AddMinutes(1) }).SemanticHash);
    }
}
