using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Plm.EngineeringIntakeWireV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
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
