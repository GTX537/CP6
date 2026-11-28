using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static RequirementDefinitionV1 PermutationDefinition()
    {
        static EngineeringSourceRefV1 Reference() => new(EngineeringRequirementValuesV1.Owner, Guid.NewGuid(), "1", new string('a', 64));
        var criterion = new RequirementCriterionV1("K", "QUALITATIVE", "部件", "室温", "核对原文",
            QualitativeBasis: "两条原文", SourceClauseIds: ["a", "b"]);
        var relation = new RequirementRelationV1("R", "PARENT", Reference(), "覆盖原要求", "", "必需",
            [new("上甲", "a", "理由一"), new("上乙", "b", "理由二")]);
        return new(Reference(), ["a", "b"], "解释", "部件", "必需", ["问题一", "问题二"],
            [criterion, criterion with { Id = "其他判据" }], [relation, relation with { Id = "其他关系" }],
            Decomposition: new(Reference(), [Reference(), Reference()], "分解依据"));
    }

    // 直接写入隔离库的模拟历史原件，使比较也能检验重复项。正式草稿入口原有的唯一性校验仍由其自己执行。
    private static async Task<bool> HistoricalReviewMatches(Harness h, RequirementDefinitionV1 adopted,
        RequirementDefinitionV1 target, string[]? fields = null, string[]? criteria = null, string[]? relations = null,
        Func<RequirementSourceReviewV1, EngineeringSourceRefV1, RequirementSourceReviewV1[]>? reviews = null)
    {
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        var originals = new EngineeringRequirementStoreV1(h.Db);
        await originals.Fence(true, default);
        var first = await originals.Append(new EngineeringRequirementCommandV1
        {
            OperationId = Guid.NewGuid(), ObjectId = Guid.NewGuid(), Action = "CREATE", Reason = "SIMULATED 采用原版",
            Body = new("REQUIREMENT", "模拟原件", Requirement: adopted)
        }, h.User, default);
        var previous = await originals.Append(ReviseRequirement(first, first.Body with { Requirement = target }), h.User, default);
        var review = new RequirementSourceReviewV1(previous.Reference, target.Source, target.Source with { Version = "2" },
            ["a", "a", "b"], ["sourceContext"], fields ?? [], criteria ?? [], relations ?? [], "REVIEW_REQUIRED");
        var incoming = target with { Source = review.IncomingSource, SourceReviews = reviews?.Invoke(review, first.Reference) ?? [review] };
        await originals.Append(ReviseRequirement(previous, previous.Body with { Requirement = incoming }), h.User, default);
        var result = await RequirementSetService.RequiresSourceReview(originals, first, default);
        Assert.Equal(first.OriginalJson, (await originals.Read(first.Reference.Id, 1, default)).OriginalJson);
        Assert.Equal(previous.OriginalJson, (await originals.Read(previous.Reference.Id, 2, default)).OriginalJson);
        return result;
    }

    [TenantManagementPostgresTheory]
    [InlineData("interpretation")]
    [InlineData("applicableObject")]
    [InlineData("necessity")]
    public async Task Wp0514_selected_clauses_and_named_fields_ignore_permutations_but_keep_scope_and_value(string field)
    {
        await using var h = await Seed();
        var first = PermutationDefinition();
        var reordered = first with { ClauseIds = ["b", "a", "b"] };
        Assert.True(await HistoricalReviewMatches(h, first, reordered, fields: ["其他", field, "其他"]));
        Assert.True(await HistoricalReviewMatches(h, first, reordered, fields: [field, "其他", field]));
        Assert.False(await HistoricalReviewMatches(h, first, reordered with { ClauseIds = ["b", "A"] }, fields: [field]));
        Assert.False(await HistoricalReviewMatches(h, first,
            reordered with { Interpretation = "另一解释", ApplicableObject = "另一部件", Necessity = "可选" }, fields: [field]));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_questions_and_exact_decomposition_children_survive_only_equivalent_sets()
    {
        await using var h = await Seed();
        var first = PermutationDefinition();
        var questions = first with { ClarificationQuestions = ["问题二", "问题一", "问题二"] };
        Assert.True(await HistoricalReviewMatches(h, first, questions, fields: ["clarificationQuestions"]));
        Assert.False(await HistoricalReviewMatches(h, first, first with { ClarificationQuestions = ["问题一", "问题三"] }, fields: ["clarificationQuestions"]));

        var d = first.Decomposition!;
        var (a, b) = (d.Children[0], d.Children[1]);
        var reordered = d with { Children = [b, a, b] };
        Task<bool> Matches(RequirementDecompositionV1 candidate) =>
            HistoricalReviewMatches(h, first, first with { Decomposition = candidate }, fields: ["decomposition"]);
        Assert.True(await Matches(reordered));
        Assert.False(await Matches(d with { Children = [b] }));
        Assert.False(await Matches(d with { Children = [b, a with { Version = "2" }] }));
        Assert.False(await Matches(d with { Children = [b, a with { Digest = new string('b', 64) }] }));
        Assert.False(await Matches(reordered with { Parent = d.Parent with { Version = "2" } }));
        Assert.False(await Matches(reordered with { Basis = "其他分解依据" }));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_criterion_list_and_explicit_basis_permutations_preserve_only_the_same_named_criterion()
    {
        await using var h = await Seed();
        var first = PermutationDefinition();
        var (k, other) = (first.Criteria[0], first.Criteria[1]);
        var reordered = k with { SourceClauseIds = ["b", "a", "b"] };
        Task<bool> Matches(RequirementCriterionV1[] items, params string[] named) =>
            HistoricalReviewMatches(h, first, first with { Criteria = items }, criteria: named);
        Assert.True(await Matches([other, reordered, other], "无关", "K", "K"));
        Assert.True(await Matches([reordered, other, reordered], "K", "无关"));
        Assert.False(await Matches([other], "K"));
        Assert.False(await Matches([other, k with { SourceClauseIds = ["a"] }], "K"));
        Assert.False(await Matches([other, reordered with { MethodRequirement = "另一方法" }], "K"));
        Assert.False(await Matches([other, reordered], "k"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_relation_list_and_coverage_permutations_bind_exact_pairs_reasons_and_target()
    {
        await using var h = await Seed();
        var first = PermutationDefinition();
        var (r, other) = (first.Relations[0], first.Relations[1]);
        var (x, y) = (r.Coverage![0], r.Coverage[1]);
        var reordered = r with { Coverage = [y, x, y] };
        Task<bool> Matches(RequirementRelationV1[] items, params string[] named) =>
            HistoricalReviewMatches(h, first, first with { Relations = items }, relations: named);
        Assert.True(await Matches([other, reordered, other], "无关", "R", "R"));
        Assert.True(await Matches([reordered, other, reordered], "R", "无关"));
        Assert.False(await Matches([other], "R"));
        Assert.False(await Matches([r with { Coverage = [y with { ChildClauseId = x.ChildClauseId }, x with { ChildClauseId = y.ChildClauseId }] }], "R"));
        Assert.False(await Matches([r with { Coverage = [y, x with { Reason = "另一理由" }] }], "R"));
        Assert.False(await Matches([reordered with { Target = r.Target with { Digest = new string('c', 64) } }], "R"));
        Assert.False(await Matches([other, reordered], "r"));
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Wp0514_default_criterion_and_relation_bases_follow_the_selected_clause_set(bool criterion)
    {
        await using var h = await Seed();
        var d = PermutationDefinition();
        var first = d with { Criteria = [d.Criteria[0] with { SourceClauseIds = null }], Relations = [d.Relations[0] with { Coverage = null }] };
        var reordered = first with { ClauseIds = ["b", "a", "b"],
            Criteria = [first.Criteria[0] with { SourceClauseIds = [] }], Relations = [first.Relations[0] with { Coverage = [] }] };
        Task<bool> Matches(RequirementDefinitionV1 next) => HistoricalReviewMatches(h, first, next,
            criteria: criterion ? ["K"] : [], relations: criterion ? [] : ["R"]);
        Assert.True(await Matches(reordered));
        Assert.False(await Matches(reordered with { ClauseIds = ["b"] }));
        Assert.False(await Matches(reordered with { Criteria = d.Criteria, Relations = d.Relations }));
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Wp0514_review_row_permutations_union_only_named_areas_on_the_exact_member_and_source(bool reverse)
    {
        await using var h = await Seed();
        var d = PermutationDefinition();
        RequirementSourceReviewV1[] Order(params RequirementSourceReviewV1[] rows) => reverse ? rows.Reverse().ToArray() : rows;
        static RequirementSourceReviewV1 Miss(RequirementSourceReviewV1 r) => r with
        {
            Fields = ["K", "R"], CriterionIds = ["interpretation", "R"], RelationIds = ["K", "interpretation"],
            ChangedClauseIds = ["b", "a", "b"], ChangedSourceFields = ["interpretation", "K"]
        };
        Assert.True(await HistoricalReviewMatches(h, d, d, criteria: ["K"], reviews: (r, first) =>
            Order(Miss(r) with { PreviousRequirement = first }, Miss(r), r, r)));
        Assert.False(await HistoricalReviewMatches(h, d, d, criteria: ["K"], reviews: (r, first) =>
            Order(Miss(r) with { PreviousRequirement = first }, Miss(r), Miss(r), r with { Disposition = "RESOLVED" },
                r with { PreviousRequirement = r.PreviousRequirement with { Id = Guid.NewGuid() } },
                r with { PreviousRequirement = r.PreviousRequirement with { Owner = "其他 Owner" } })));
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => HistoricalReviewMatches(h, d, d, criteria: ["K"],
            reviews: (r, _) => Order(r, r with { PreviousSource = r.PreviousSource with { Version = "9" } })));
        Assert.Equal((503, "REQUIREMENT_SET_MEMBER_SOURCE_UNAVAILABLE"), (error.Status, error.Message));
        var badDigest = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => HistoricalReviewMatches(h, d, d, fields: ["interpretation"],
            reviews: (r, _) => Order(r, r with { PreviousRequirement = r.PreviousRequirement with { Digest = new string('f', 64) } })));
        Assert.Equal((503, "REQUIREMENT_SET_MEMBER_SOURCE_UNAVAILABLE"), (badDigest.Status, badDigest.Message));
    }
}
