using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;

namespace CP6.Tests.Mes;

public sealed class IpqcPlanTests
{
    [Fact]
    public void Wp0905_reference_kinds_are_disjoint_and_guid_text_compares_by_value()
    {
        var original = Guid.NewGuid();
        var alias = Guid.Parse(original.ToString("D").ToUpperInvariant());
        var kinds = new[] { "DOMAIN", "MEMBER_SET", "RESOLUTION", "CONTEXT", "SELECTION" };
        var identities = kinds.Select(k => IpqcIdentityV1.Derive(k, original)).ToArray();
        Assert.Equal(kinds.Length, identities.Distinct().Count());
        Assert.DoesNotContain(original, identities);
        Assert.Equal(identities, kinds.Select(k => IpqcIdentityV1.Derive(k, alias)));
        Assert.NotEqual(IpqcIdentityV1.Derive("SELECTION", original, "A"), IpqcIdentityV1.Derive("SELECTION", original, "B"));
    }

    [Fact]
    public void Wp0905_population_output_skips_defect_coordinates_and_keeps_physical_identity()
    {
        var actual = Guid.NewGuid();
        var reference = new EngineeringSourceRefV1("Main.Mes.IpqcSource.v1", Guid.NewGuid(), "1", new string('a', 64));
        OutputCoordinateV1[] coordinates = [
            new(new("10", "40"), new("0", "30"), new("0", "30")),
            new(new("50", "110"), new("40", "100"), new("30", "90"))
        ];
        var members = IpqcOwnerV1.PhysicalMembers(actual, reference, coordinates, [new("0","90")]);
        Assert.Equal(90, members.Length);
        Assert.Equal($"{actual:D}/39", members[29].MemberId);
        Assert.Equal($"{actual:D}/50", members[30].MemberId);
        Assert.Equal(new QualityRangeV1("30","31"), members[30].Range);
        Assert.Throws<OrderPriceCorrectionException>(() => IpqcOwnerV1.PhysicalMembers(actual, reference,
            [coordinates[0], coordinates[1] with { Physical = new("30","90") }], [new("0","90")]));
        Assert.Throws<OrderPriceCorrectionException>(() => IpqcOwnerV1.PhysicalMembers(actual, reference,
            coordinates, [new("0","100")]));
    }

    [Fact]
    public void Wp0905_plan_all_slots_and_deterministic_roster_reject_unknown_algorithm()
    {
        var document = new EngineeringSourceRefV1("测试方法", Guid.NewGuid(), "1", new string('a', 64));
        var members = Enumerable.Range(0, 100).Select(i => new QualityMemberV1($"实物{i}",
            new(i.ToString(), (i + 1).ToString()), document)).ToArray();
        var population = new QualityPopulationV1(null!, DateTimeOffset.UtcNow, "100", document,
            [new("0", "100")], "DISCRETE", document, members, document, true, QualityPolicyOwnerV1.Membership(members));
        var plan = new QualityPolicyRefV1(Guid.NewGuid(), 1, 3, new string('b', 64));
        QualityCharacteristicV1[] rules =
        [
            new("厚度", "FULL_COUNT", document, "ALL", [], null),
            new("色差", "COUNT_TABLE", document, "CANONICAL_HASH_ORDER", [new(1, 100, 1, 0, 1)], null, document, document)
        ];
        var roster = QualityPolicyOwnerV1.Sample(population, plan, rules);
        var decision = new QualityPolicyResolutionV1("REQUIRED", null, 8, plan, plan, null, rules, roster);
        var id = Guid.NewGuid();
        var slots = IpqcPlanBuilderV1.Slots(id, population, decision);
        Assert.Equal(101, slots.Length);
        Assert.Equal(101, slots.Select(s => s.Id).Distinct().Count());
        Assert.Equal(100, slots.Count(s => s.RequirementId == "厚度"));
        Assert.Equal(Assert.Single(roster[1].Members).MemberId, slots.Last().MemberId);
        Assert.Equal(slots, IpqcPlanBuilderV1.Slots(id, population, decision));
        Assert.Equal("UNSUPPORTED_PLAN", Assert.Throws<OrderPriceCorrectionException>(() =>
            IpqcPlanBuilderV1.Slots(id, population, decision with
            { Instructions = [rules[0], rules[1] with { Selection = "RANDOM" }] })).Message);
        Assert.Throws<OrderPriceCorrectionException>(() => IpqcPlanBuilderV1.Slots(id, population, decision with
            { Sampling = [roster[0] with { Members = members[..99] }, roster[1]] }));
        Assert.Throws<OrderPriceCorrectionException>(() =>
            IpqcPlanBuilderV1.Slots(id, population with { Members = members[..99] }, decision));
    }

    [Fact]
    public void Wp0905_output_rejects_unbound_receipt_subject()
    {
        var first = new OutputPopulationV1(Guid.NewGuid(), "1", null!, null, []);
        IpqcOwnerV1.ValidateFirstOutput(first);
        var changed = first with { ReceiptMappings = [new(new("IN","A","1"), "A", new("0","40"), new("0","40"), null, null!)] };
        Assert.Equal("RECEIPT_SUBJECT_REQUIRED", Assert.Throws<OrderPriceCorrectionException>(() =>
            IpqcOwnerV1.ValidateFirstOutput(changed)).Message);
        Assert.Equal("UNSUPPORTED_MAPPING_REVISION", Assert.Throws<OrderPriceCorrectionException>(() =>
            IpqcOwnerV1.ValidateFirstOutput(first with { Revision = "2" })).Message);
    }
}
