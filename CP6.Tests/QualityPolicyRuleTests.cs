using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;

namespace CP6.Tests;

public class QualityPolicyRuleTests
{
    private static EngineeringSourceRefV1 Ref(string owner) => new(owner, Guid.NewGuid(), "1", new string('a', 64));

    [Fact]
    public void Sampling_recomputes_exact_original_members_across_holes_and_never_infers_a_result()
    {
        var standard=Ref("QUALITY");
        var members=Enumerable.Range(0,100).Select(i=>new QualityMemberV1($"UNIT-{i:D3}",
            new(i.ToString(),(i+1).ToString()),Ref("MES"))).ToArray();
        var pop=new QualityPopulationV1(null!,DateTimeOffset.UnixEpoch,"100",Ref("MES"),[new("0","100")],"DISCRETE",Ref("MES"),members,null);
        pop=pop with {Membership=QualityPolicyOwnerV1.Membership(members)};
        var plan=new QualityPolicyRefV1(Guid.NewGuid(),1,4,new string('c',64));
        var count=new QualityCharacteristicV1("LABEL","COUNT_TABLE",standard,"CANONICAL_HASH_ORDER",
            [new(10,100,10,0,1)],null,standard,standard);
        QualitySamplingInstructionV1 Pick(QualityPopulationV1 p) => QualityPolicyOwnerV1.Sample(p,plan,[count]).Single();
        var first=Pick(pop);
        Assert.Equal(10,first.Members.Select(m=>m.MemberId).Distinct().Count());
        Assert.Equal(first.Members,Pick(pop with {Members=members.Reverse().ToArray()}).Members);
        Assert.False(first.MeasuredFactsPresent);Assert.False(first.DecisionPresent);
        Assert.Throws<OrderPriceCorrectionException>(()=>Pick(pop with {Members=members[..20]}));
        Assert.Throws<OrderPriceCorrectionException>(()=>Pick(pop with {Members=[..members[..99],members[0]]}));
        var revised=pop with {PopulationQuantity="90",Ranges=[new("0","40"),new("50","100")],
            Members=members.Where((_,i)=>i<40||i>=50).ToArray()};
        revised=revised with {Membership=QualityPolicyOwnerV1.Membership(revised.Members)};
        Assert.DoesNotContain(Pick(revised).Members,m=>int.Parse(m.Range.From) is >=40 and <50);
        var fractional=pop with {PopulationQuantity="1",Ranges=[new("0.5","1.5")],Members=[members[0] with {Range=new("0.5","1.5")}]};
        fractional=fractional with {Membership=QualityPolicyOwnerV1.Membership(fractional.Members)};
        Assert.Equal("UNIT_NOT_EXACT",Assert.Throws<OrderPriceCorrectionException>(()=>Pick(fractional)).Message);
        var points=count with {Kind="MEASUREMENT_POINTS",Selection="POINTS_ONLY",Bands=[],PointTemplate=standard,Method=standard};
        var continuous=QualityPolicyOwnerV1.Sample(pop with {UnitKind="CONTINUOUS",Members=[]},plan,[points]).Single();
        Assert.Empty(continuous.Members);Assert.Null(continuous.RequiredCount);Assert.False(continuous.DecisionPresent);
    }

    [Fact]
    public void Count_table_requires_complete_approved_bands_and_preserves_acceptance_numbers()
    {
        var bands = new[] { new QualityCountBandV1(10, 19, 10, 0, 1), new QualityCountBandV1(20, 100, 12, 1, 2) };
        QualityPolicyRules.ValidateCountTable(bands, 10, 100);
        Assert.Equal("PLAN_COVERAGE_GAP", Assert.Throws<OrderPriceCorrectionException>(() =>
            QualityPolicyRules.ValidateCountTable([bands[0], bands[1] with { MinimumPopulation = 21 }], 10, 100)).Message);
        Assert.Equal("UNSUPPORTED_PLAN", Assert.Throws<OrderPriceCorrectionException>(() =>
            QualityPolicyRules.ValidateCountTable([bands[0] with { SampleCount = 11 }, bands[1]], 10, 100)).Message);
    }

    [Fact]
    public void Ground_proves_each_requirement_and_rejects_consumptive_basis()
    {
        var doc = Ref("Main.Plm.ControlledDocument.v1");
        var req = new QualityRequirementV1("LABEL", "标识", "核对", "逐件核对", doc, null, null, null, null,
            "APPLIES", null, true, false, null);
        var waived = new QualityGroundDecisionV1("LABEL", "WAIVED", doc, doc);
        Assert.Equal("MANDATORY_NOT_WAIVABLE", Assert.Throws<OrderPriceCorrectionException>(() =>
            QualityPolicyRules.ValidateGround("EXEMPT", [req], [waived], "NONCONSUMPTIVE")).Message);
        Assert.Equal("UNSUPPORTED_BUDGET", Assert.Throws<OrderPriceCorrectionException>(() =>
            QualityPolicyRules.ValidateGround("EXEMPT", [req], [waived], "MONTHLY_QUANTITY")).Message);
        var na = req with { Applicability = "NOT_APPLICABLE", ApplicabilityBasis = doc };
        QualityPolicyRules.ValidateGround("NONE", [na], [new("LABEL", "NOT_APPLICABLE", doc, null)], "NONCONSUMPTIVE");
        Assert.Throws<OrderPriceCorrectionException>(() => QualityPolicyRules.ValidateGround("NONE", [na, req with { Id = "PACK" }],
            [new("LABEL", "NOT_APPLICABLE", doc, null)], "NONCONSUMPTIVE"));
    }
}
