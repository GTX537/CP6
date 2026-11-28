using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Plm.EngineeringIntakeWireV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<RequirementSetService> IntakeReviewSets(Harness h, EngineeringRequirementService native)
    {
        await RegisterScope(h);
        await GrantUomProfile(h);
        foreach (var action in new[] { "query", "add", "edit" })
            await EngineeringAction(h, "plm-requirement-set", action);
        var evaluations = new RequirementEvaluationService(h.Db, EvaluationAuthority(h), ScopeFence(h), new("DEMO"), native);
        return new(h.Db, SetAuthority(h), evaluations, ScopeFence(h));
    }

    private static async Task<Guid> AdoptIntakeMember(RequirementSetService sets, EngineeringRequirementSnapshotV1 requirement)
    {
        var member = new RequirementSetMemberV1(requirement.Reference, null, null, "INCLUDED", "固定准确成员");
        var id = Guid.NewGuid();
        await sets.CommandAsync(new RequirementSetCommandV1 {
            OperationId = Guid.NewGuid(), ObjectId = id, Action = "CREATE", Reason = "SIMULATED 历史采用",
            ExpectedAuthorityVersion = (await sets.CreationContextAsync()).AuthorityVersion,
            Body = new("SET", "SIMULATED 原需求集", "原客户范围", "按准确成员核对", [member], [])
        });
        return id;
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_historical_member_without_decomposition_and_exact_adopter_receive_distinct_M03_results()
    {
        await using var h = await Seed();
        using var f = await PrepareIntakeHarnessAsync(h);
        var native = f.Native();
        var sets = await IntakeReviewSets(h, native);
        var initial = f.Build(await f.PrepareAsync());
        await f.Provider().ReceiveAsync(f.Caller, await f.PublishAsync(initial), default);
        var accepted = IntakeResult(await f.OriginalAsync(initial));
        var id = Guid.Parse(accepted.Engineering!.EngineeringRequestId);
        var first = await native.ReadAsync(id);
        var definition = first.Body.Requirement!;
        Assert.Null(definition.Decomposition);
        var setA = await AdoptIntakeMember(sets, first);

        var child = await CreateRequirement(native, new("REQUIREMENT", "SIMULATED 分解子项", Requirement:
            new(definition.Source, ["summary"], "子项解释", "原对象", "必需", [], [],
                [new("parent", "PARENT", first.Reference, "原摘要", "", "原依据", [new("summary", "summary", "分解依据")])])));
        await native.CommandAsync(ReviseRequirement(first, first.Body with { Requirement = definition with {
            Decomposition = new(first.Reference, [child.Reference], "SIMULATED 新增分解")
        } }));
        var second = await native.ReadAsync(id);
        var setB = await AdoptIntakeMember(sets, second);

        var prepared = f.Build(await f.PrepareAsync(AfterIntake(initial, accepted)), "2");
        var source = initial.Source with { SourceVersion = "2" };
        var request = prepared with { Source = source,
            SourceBinding = prepared.SourceBinding with { SourceDigest = SourceDigest(f.Source.SourceKey, source) } };
        await f.Provider().ReceiveAsync(f.Caller, await f.PublishAsync(request), default);
        var review = Assert.Single((await native.ReadAsync(id)).Body.Requirement!.SourceReviews!);
        Assert.Equal(second.Reference, review.PreviousRequirement);
        Assert.Equal(new[] { "decomposition" }, review.Fields);
        Assert.Empty(review.ChangedClauseIds);
        Assert.Empty(review.ChangedSourceFields);
        Assert.Empty(review.CriterionIds);
        Assert.Empty(review.RelationIds);
        var a = await sets.ReadAsync(setA);
        var b = await sets.ReadAsync(setB);
        Assert.Equal(first.Reference, Assert.Single(a.Body.Members).Requirement);
        Assert.Equal(second.Reference, Assert.Single(b.Body.Members).Requirement);
        Assert.DoesNotContain("MEMBER_SOURCE_REVIEW_REQUIRED:" + id, a.Missing!);
        Assert.Contains("MEMBER_UNAVAILABLE:" + id, a.Missing!);
        Assert.Contains("MEMBER_SOURCE_REVIEW_REQUIRED:" + id, b.Missing!);
    }

    [CurrentPermissionPostgresFact]
    public Task Wp0514_deleted_then_recreated_criterion_does_not_reach_an_earlier_adopter() =>
        CheckCriterionAdoptionContinuity(rebindSource: false);

    [CurrentPermissionPostgresFact]
    public Task Wp0514_manually_rebound_source_does_not_carry_identical_criterion_bytes() =>
        CheckCriterionAdoptionContinuity(rebindSource: true);

    private async Task CheckCriterionAdoptionContinuity(bool rebindSource)
    {
        await using var h = await Seed();
        using var f = await PrepareIntakeHarnessAsync(h);
        var native = f.Native();
        var sets = await IntakeReviewSets(h, native);
        var initial = f.Build(await f.PrepareAsync());
        await f.Provider().ReceiveAsync(f.Caller, await f.PublishAsync(initial), default);
        var accepted = IntakeResult(await f.OriginalAsync(initial));
        var id = Guid.Parse(accepted.Engineering!.EngineeringRequestId);
        var seed = await native.ReadAsync(id);
        var criterion = new RequirementCriterionV1("same-id", "QUALITATIVE", "成品", "室温", "核对摘要",
            QualitativeBasis: "原摘要", SourceClauseIds: ["summary"]);
        var adopted = seed.Body.Requirement! with { ClauseIds = ["summary"], Interpretation = "第一次解释", Criteria = [criterion] };
        var first = await Revise(seed, adopted);
        var earlySet = await AdoptIntakeMember(sets, first);
        var intervening = adopted with { Criteria = [] };
        if (rebindSource)
        {
            var other = await CreateRequirement(native, new("SOURCE", "SIMULATED 其他来源",
                new("INTERNAL_PROPOSAL", "工程提案", "另一份准确来源", "模拟输入", [new("summary", "独立摘要", "提案第一条")])));
            intervening = adopted with { Source = other.Reference };
        }
        var gap = await Revise(first, intervening);
        var restored = await Revise(gap, adopted);
        var continuousSet = await AdoptIntakeMember(sets, restored);
        var target = await Revise(restored, adopted with { Interpretation = "后继解释" });
        var exactSet = await AdoptIntakeMember(sets, target);

        var changed = JsonNode.Parse(initial.Source.Requirement.GetRawText())!.AsObject();
        changed["summary"] = "SIMULATED 来源摘要变更";
        var source = initial.Source with { SourceVersion = "2", Requirement = JsonSerializer.SerializeToElement(changed, WireJson) };
        var prepared = f.Build(await f.PrepareAsync(AfterIntake(initial, accepted)), "2");
        var request = prepared with { Source = source,
            SourceBinding = prepared.SourceBinding with { SourceDigest = SourceDigest(f.Source.SourceKey, source) } };
        await f.Provider().ReceiveAsync(f.Caller, await f.PublishAsync(request), default);
        var review = Assert.Single((await native.ReadAsync(id)).Body.Requirement!.SourceReviews!);
        Assert.Equal(target.Reference, review.PreviousRequirement);
        Assert.Equal(new[] { "interpretation" }, review.Fields);
        Assert.Equal(new[] { criterion.Id }, review.CriterionIds);
        Assert.Equal(new[] { "summary" }, review.ChangedClauseIds);
        var flag = "MEMBER_SOURCE_REVIEW_REQUIRED:" + id;
        Assert.DoesNotContain(flag, (await sets.ReadAsync(earlySet)).Missing!);
        Assert.Contains(flag, (await sets.ReadAsync(continuousSet)).Missing!);
        Assert.Contains(flag, (await sets.ReadAsync(exactSet)).Missing!);

        async Task<EngineeringRequirementSnapshotV1> Revise(EngineeringRequirementSnapshotV1 previous, RequirementDefinitionV1 next)
        {
            await native.CommandAsync(ReviseRequirement(previous, previous.Body with { Requirement = next }));
            return await native.ReadAsync(id);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_set_successor_reuses_exact_M03_clause_review_and_preserves_unaffected_criterion()
    {
        await using var h = await Seed();
        using var f = await PrepareIntakeHarnessAsync(h);
        await RegisterScope(h);
        await GrantUomProfile(h);
        foreach (var action in new[] { "query", "add", "edit" })
            await EngineeringAction(h, "plm-requirement-set", action);
        EngineeringRequirementService Native() => f.Native();
        var evaluations = new RequirementEvaluationService(h.Db, EvaluationAuthority(h), ScopeFence(h), new("DEMO"), Native());
        var sets = new RequirementSetService(h.Db, SetAuthority(h), evaluations, ScopeFence(h));
        var initial = f.Build(await f.PrepareAsync());
        var first = await Receive(initial);
        var id = Guid.Parse(first.Engineering!.EngineeringRequestId);
        var seed = await Native().ReadAsync(id);
        var lineId = initial.Source.Requirement.GetProperty("lines")[0].GetProperty("lineId").GetString()!;
        var summary = new RequirementCriterionV1("summary-check", "QUALITATIVE", "成品", "自然光", "复核原要求",
            QualitativeBasis: "原摘要内容", SourceClauseIds: ["summary"]);
        var line = summary with { Id = "line-check", QualitativeBasis = "原行数量", SourceClauseIds = [lineId] };
        await Native().CommandAsync(ReviseRequirement(seed, seed.Body with { Requirement = seed.Body.Requirement! with
        {
            Interpretation = "SIMULATED 原解释", Necessity = "必需", ApplicableObject = "成品", Criteria = [summary, line]
        } }));
        var original = await Native().ReadAsync(id);
        var member = new RequirementSetMemberV1(original.Reference, null, null, "INCLUDED", "原工程输入");
        var creation = new RequirementSetCommandV1 {
            OperationId = Guid.NewGuid(), ObjectId = Guid.NewGuid(), Action = "CREATE", Reason = "SIMULATED 工程自然 Case 采用",
            ExpectedAuthorityVersion = (await sets.CreationContextAsync()).AuthorityVersion,
            Body = new("SET", "SIMULATED 需求集", "原客户范围", "逐条核对", [member], [])
        };
        await sets.CommandAsync(creation);
        var selected = await sets.ReadAsync(creation.ObjectId);
        var versionOnly = await Next(initial, first, "2", initial.Source.Requirement);
        var same = await Receive(versionOnly);
        Assert.DoesNotContain("MEMBER_SOURCE_REVIEW_REQUIRED:" + id, (await sets.ReadAsync(creation.ObjectId)).Missing);

        var changed = JsonNode.Parse(initial.Source.Requirement.GetRawText())!.AsObject();
        changed["summary"] = "SIMULATED 改动摘要，原行不变";
        var successor = await Next(versionOnly, same, "3", JsonSerializer.SerializeToElement(changed, WireJson));
        await Receive(successor);
        var revised = await Native().ReadAsync(id);
        var review = Assert.Single(revised.Body.Requirement!.SourceReviews!);
        Assert.Equal(new[] { "summary-check" }, review.CriterionIds);
        Assert.Contains("MEMBER_SOURCE_REVIEW_REQUIRED:" + id, (await sets.ReadAsync(creation.ObjectId)).Missing);
        await sets.CommandAsync(SetRevise(selected, selected.Body with { Members = [member with { Requirement = revised.Reference }] }));
        var result = await sets.ReadAsync(creation.ObjectId);
        var diff = await sets.SuccessorDifferenceAsync(creation.ObjectId, selected.Reference.Version, result.Reference.Version);
        var fact = Assert.Single(diff.Changes, x => x.Area == "SOURCE_REVIEW");
        Assert.Equal(JsonSerializer.Serialize(review, EngineeringProductStoreV1.Json), fact.After);
        Assert.DoesNotContain(diff.Changes, x => x.Area == "CRITERION" && x.Item == "line-check");
        Assert.Equal(selected.OriginalJson, (await sets.ReadAsync(creation.ObjectId, selected.Reference.Version)).OriginalJson);

        async Task<EngineeringIntakeRequestV1> Next(EngineeringIntakeRequestV1 prior, EngineeringIntakeResultV1 result,
            string version, JsonElement requirement)
        {
            var prepared = f.Build(await f.PrepareAsync(AfterIntake(prior, result)), version);
            var source = initial.Source with { SourceVersion = version, Requirement = requirement };
            return prepared with { Source = source, SourceBinding = prepared.SourceBinding with { SourceDigest = SourceDigest(f.Source.SourceKey, source) } };
        }
        async Task<EngineeringIntakeResultV1> Receive(EngineeringIntakeRequestV1 command)
        {
            await f.Provider().ReceiveAsync(f.Caller, await f.PublishAsync(command), default);
            return IntakeResult(await f.OriginalAsync(command));
        }
    }
}
