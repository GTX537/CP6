using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;

namespace CP6.Tests.Mes;

public sealed class IpqcPlanTests
{
    // 在两次模拟派发之间只换派发号和使用许可。故意给两条绑定不同的规格，检查冻结后的选择。
    [Fact]
    public void Wp0905_output_policy_selects_each_release_and_prefers_it_over_general()
    {
        EngineeringSourceRefV1 Ref(string owner) => new(owner, Guid.NewGuid(), "1", new string('a', 64));
        var site = Ref("SITE");
        var baseline = Ref("BASELINE");
        var config = Ref("CONFIG");
        var doc = Ref("DOCUMENT");
        var now = DateTimeOffset.UtcNow;
        var scope = new QualityPolicyScopeV1(new("PRODUCT", Guid.NewGuid(), "1", doc.Digest), site, "FQC", "OUTPUT",
            "PRODUCTION", new("UNIT", Guid.NewGuid(), "1", doc.Digest), "1", "2", now.AddHours(-1), now.AddHours(1),
            null, doc, config, null, null);
        QualityTechnicalBindingV1 Release() => new(scope, Ref("SPEC"), Ref("CONTROL"), baseline, null,
            Guid.NewGuid(), new("REL", Guid.NewGuid(), "1", doc.Digest));
        var first = Release();
        var second = Release();
        var general = second with { DispatchId = null, UseAuthorization = null };
        var output = new OutputInspectionBindingV1(Guid.NewGuid(), Guid.NewGuid(), "DEMO", Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Ref("OUTPUT"), scope.Product,
            site, baseline, config, scope.Purpose, scope.Stage, scope.PopulationUnit, new("0", "1"), doc.Digest);
        var plan = new QualityPolicyRefV1(Guid.NewGuid(), 1, 4, doc.Digest);
        var policy = new QualityPolicyRefV1(Guid.NewGuid(), 1, 4, doc.Digest);
        Check([first, second], first);
        Check([first, second], second);
        Check([general, first], first);
        Check([first, general], first);

        void Check(QualityTechnicalBindingV1[] bindings, QualityTechnicalBindingV1 expected)
        {
            var id = Guid.Parse(expected.DispatchId!.Value.ToString("D").ToUpperInvariant());
            var source = new ExecutionIntentRequest("测例", new(output.Tenant, output.Actor, output.Environment, output.Mode),
                id, doc.Digest, baseline, doc.Digest, site, scope.Purpose, "0", "1", "EA");
            var reservation = new CP6.Entity.DomainModels.Plm.ReleaseReservationReceipt(new(Guid.NewGuid(), 1, doc.Digest),
                source.ExecutionRequestKey, output.Root, doc.Digest, expected.UseAuthorization!, output.Actor, Guid.NewGuid(),
                id, null!, doc.Digest, null!, null!, scope.Purpose, null!, "0", "1", []);
            var snapshot = new WorkOrderManufacturingSnapshotV1(Guid.NewGuid(), output.Root, "1", source,
                reservation, null, Ref("REVISION"), config, "", [], []);
            var selected = QualityPolicyOwnerV1.SelectIpqcOutputBinding(bindings, output, snapshot);
            Assert.NotNull(selected);
            Assert.Same(expected, selected);
            var ranges = new[] { output.Range };
            var members = new[] { new QualityMemberV1("A", output.Range, doc) };
            var population = new QualityPopulationV1(selected, now, "1", doc, ranges, "DISCRETE", doc, members, doc,
                true, QualityPolicyOwnerV1.Membership(members));
            var requirement = new QualityRequirementV1("外观", "外观", "目测", "完好", doc, null, null, null, null,
                "APPLIES", null, true, false, null);
            var admission = new IpqcAdmissionV1(null!, new(output.Tenant, output.Environment, output.Mode, doc, doc,
                population), null!, policy, plan, [requirement]);
            var context = new QualityTaskContextV1(null!, "1", ranges, ranges, ranges, 1, doc.Digest, "A", selected, []);
            QualityCharacteristicV1[] rules = [new(requirement.Id, "FULL_COUNT", doc, "ALL", [], null)];
            var decision = new QualityPolicyResolutionV1("REQUIRED", null, 1, policy, plan, null, rules,
                QualityPolicyOwnerV1.Sample(population, plan, rules));
            var frozen = IpqcPlanBuilderV1.Freeze(Guid.NewGuid(), admission, context, decision, doc.Digest)!;
            Assert.Equal(expected.Specification, Assert.Single(frozen.Instructions).SpecificationRef);
            Assert.Equal(QualityPolicyOwnerV1.IpqcReference("QA-PLAN", plan), frozen.PlanRef);
        }
    }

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
