using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.WebApi.Controllers.Plm;

namespace CP6.Tests.Plm;

public sealed class ConfigurationSubstitutionTests
{
    private static readonly EngineeringSourceRefV1 Configuration = Ref(1);
    private static readonly EngineeringSourceRefV1 Catalogue = Ref(2);
    private static readonly EngineeringSourceRefV1 Site = Ref(3);
    private static readonly BusinessPartnerIdentityRefV1 Customer = new("customer", Id(4), "1", new string('a', 64));
    private static readonly SubstitutionMaterialV1 A = Member(5), B = Member(6), C = Member(7), D = Member(8);
    private static readonly SubstitutionDemandV1 Demand = new(Ref(9), Id(10), A);
    private static readonly SubstitutionScopeV1 Scope = new(Site, Customer, [], "MANUFACTURE",
        "2026-01-01T00:00:00.000000Z", "2027-01-01T00:00:00.000000Z", false);
    private static readonly UomProfileInputV1 FixtureProfile = new()
        { DimensionKey = "COUNT", QuantityScale = 2, Numerator = "1", Denominator = "1" };

    [Fact]
    public void Direction_complete_combination_and_loss_explain_consumption()
    {
        var rule = Rule(11, B, C);
        var request = Request(B, C);
        var matched = Resolve(request, rule);
        Assert.Equal("MATCH", matched.Status);
        Assert.Equal(rule.Id, matched.SelectedRuleId);
        Assert.Equal(new[] { "8.00", "8.00" }, Assert.Single(matched.Candidates).Consumption.Select(x => x.Quantity));
        var member = matched.Candidates[0].Consumption[0];
        Assert.Equal(("3", "2", "1", "2"), (member.PerUnitNumerator, member.PerUnitDenominator,
            member.LossPerUnitNumerator, member.LossPerUnitDenominator));
        Assert.Equal("NO_MATCH", Resolve(Request(B), rule).Status);
        Assert.Equal("NO_MATCH", Resolve(request with { Required = Demand with { Material = B } }, rule).Status);
        Assert.Equal("NO_MATCH", Resolve(Request(B, D), rule).Status);
        Assert.Equal("NO_MATCH", Resolve(request with { Required = Demand with { OccurrenceId = Id(99) } }, rule).Status);
    }

    [Fact]
    public void Choice_is_explicit_where_two_complete_combinations_are_feasible()
    {
        var left = Rule(11, B);
        var right = Rule(12, C);
        var request = Request(B, C);
        Assert.Equal(("UNKNOWN", "CHOICE_REQUIRED"), (Resolve(request, left, right).Status, Resolve(request, left, right).Reason));
        Assert.Equal(right.Id, Resolve(request with { Choice = new(Catalogue, right.Id) }, left, right).SelectedRuleId);
        Assert.Equal("CHOICE_STALE", Resolve(request with { Choice = new(Ref(90), right.Id) }, left, right).Reason);
        Assert.Equal("CONFLICT", Resolve(request, left with { Disposition = "MANDATORY" },
            right with { Disposition = "MANDATORY" }).Status);
    }

    [Fact]
    public void Choosing_the_first_rule_does_not_resolve_a_mandatory_conflict()
    {
        var first = Rule(11, B) with { Disposition = "MANDATORY" };
        var second = Rule(12, C) with { Disposition = "MANDATORY" };
        var request = Request(B, C) with { Choice = new(Catalogue, first.Id) };
        var result = Resolve(request, first, second);
        Assert.Equal(("CONFLICT", "MANDATORY_RULE_CONFLICT"), (result.Status, result.Reason));
        Assert.Null(result.SelectedRuleId);
        Assert.Equal(new[] { first.Id, second.Id }, result.Candidates.Select(candidate => candidate.RuleId));
        Assert.Contains("REL", result.FurtherChecks);
    }

    [Fact]
    public void Scope_is_half_open_and_unproven_sequence_is_never_guessed()
    {
        var rule = Rule(11, B);
        var request = Request(B);
        Assert.Equal("MATCH", Resolve(request with { At = Scope.ValidFrom }, rule).Status);
        Assert.Equal("NO_MATCH", Resolve(request with { At = Scope.ValidTo }, rule).Status);
        Assert.Equal("NO_MATCH", Resolve(request with { Customer = Customer with { Id = Id(70) } }, rule).Status);
        Assert.Equal("NO_MATCH", Resolve(request with { Site = Site with { Id = Id(71) } }, rule).Status);
        Assert.Equal("NO_MATCH", Resolve(request with { Activity = "SHIP" }, rule).Status);
        Assert.Equal("UNKNOWN", Resolve(request, rule with { Scope = Scope with { RequiresSequence = true } }).Status);
    }

    [Fact]
    public void Prohibition_and_unproven_candidate_prevent_unique_match()
    {
        var request = Request(B, C);
        var left = Rule(11, B);
        var right = Rule(12, C);
        var denied = Resolve(request, left, left with { Id = Id(13), Disposition = "PROHIBITED" });
        Assert.Equal("NO_MATCH", denied.Status);
        Assert.Equal("UNKNOWN", Resolve(request, left, right with { Scope = Scope with { RequiresSequence = true } }).Status);
        Assert.Contains("REL", Resolve(request, left).FurtherChecks);
        Assert.Contains("COMMERCIAL", Resolve(request, left).FurtherChecks);
    }

    [Fact]
    public void Exact_profile_does_not_implicitly_round_and_simulated_ceiling_uses_native_pack_multiple()
    {
        var memberProfile = FixtureProfile with { PackMultiple = "0.25" };
        var rule = Rule(11, B);
        var basis = new SubstitutionBasisV1("3", FixtureProfile,
            [Measure(B) with { FromProfile = memberProfile, ToProfile = memberProfile }]);
        var catalogue = new SubstitutionCatalogueV1(Catalogue, "", Configuration, [rule], Id(100), "SIMULATED", Scope.ValidFrom);
        var query = Request(B) with { RequiredQuantity = "1" };
        var evidence = new Dictionary<Guid, SubstitutionBasisV1> { [rule.Id] = basis };
        var exact = ConfigurationSubstitutionRulesV1.Resolve(query, catalogue, evidence);
        Assert.Equal("UNKNOWN", exact.Status);
        Assert.Equal("QUANTITY_UNPROVEN", Assert.Single(exact.Candidates).Reason);
        var rounded = ConfigurationSubstitutionRulesV1.Resolve(query, catalogue with { Rules = [rule with { Rounding = "CEILING" }] }, evidence);
        var member = Assert.Single(Assert.Single(rounded.Candidates).Consumption);
        Assert.Equal(("MATCH", "1.50", "1", "3"), (rounded.Status, member.Quantity, member.LossPerUnitNumerator, member.LossPerUnitDenominator));
    }

    [Fact]
    public void ConfigurationSubstitutionPermissionAttributeTests_registers_authenticated_routes_by_verb_and_template()
    {
        const string route = "/api/configuration-substitutions/owner-v1/";
        Type[] controllers = [typeof(ConfigurationSubstitutionController)];
        HashSet<(string Verb, string Template)> expected =
        [
            ("GET", route + "scope"), ("GET", route + "{id:guid}"),
            ("POST", route + "publications"), ("POST", route + "resolutions"),
            ("GET", route + "{id:guid}/operations/{operation:guid}"),
            ("POST", route + "{id:guid}/operations/{operation:guid}/close")
        ];
        Assert.Equal(expected.Count, OwnerPermissionRoutes.CheckedMethods(controllers, expected).Count);
        PermissionHttpEndpoints.AssertHttpEndpoints(expected, PermissionHttpEndpoints.HttpEndpoints(controllers).Select(x => x.Identity));
    }

    private static SubstitutionResolutionV1 Resolve(SubstitutionResolveV1 request, params SubstitutionRuleV1[] rules)
    {
        var cut = new SubstitutionCatalogueV1(Catalogue, "", Configuration, rules, Id(100), "SIMULATED", Scope.ValidFrom);
        return ConfigurationSubstitutionRulesV1.Resolve(request, cut,
            rules.ToDictionary(rule => rule.Id, rule => new SubstitutionBasisV1("2", FixtureProfile, rule.Provided.Select(Measure).ToArray())));
    }

    private static SubstitutionMeasureV1 Measure(SubstitutionMaterialV1 material) =>
        new(material, "3", "1", material.Unit, material.Unit, FixtureProfile, FixtureProfile);

    private static SubstitutionResolveV1 Request(params SubstitutionMaterialV1[] supply) =>
        new(Id(101), Configuration, Demand, Site, Customer, [], "MANUFACTURE", Scope.ValidFrom, "4",
            supply.Select(member => new SubstitutionSupplyV1(member, "20")).ToArray());

    private static SubstitutionRuleV1 Rule(int id, params SubstitutionMaterialV1[] supply) =>
        new(Id(id), Demand, supply, Scope, "ALTERNATIVE", "EXACT", Demand.Bom, Id(200));

    private static SubstitutionMaterialV1 Member(int id) =>
        new(Ref(id), new("unit", Id(201), "1", new string('a', 64)));

    private static EngineeringSourceRefV1 Ref(int id) => new("source", Id(id), "1", new string('a', 64));
    private static Guid Id(int value) => new(value, 0, 0, new byte[8]);
}
