using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using static CP6.Core.Services.Plm.EngineeringIntakeWireV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0514_real_M03_reordered_criterion_marks_both_exact_adopters_regardless_of_set_member_order()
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
        var line = initial.Source.Requirement.GetProperty("lines")[0].GetProperty("lineId").GetString()!;
        var k = new RequirementCriterionV1("K", "QUALITATIVE", "部件", "室温", "核对两条原文",
            QualitativeBasis: "据同一对原条款判断", SourceClauseIds: ["summary", line]);
        var body = seed.Body.Requirement! with { Interpretation = "第一份工程解释", ApplicableObject = "", Necessity = "", Criteria = [k] };
        var other = await CreateRequirement(native, seed.Body with { Name = "SIMULATED 独立成员" });
        var a = await Revise(seed, body);
        var b = await Revise(a, body with { Criteria = [k with { SourceClauseIds = [line, "summary"] }] });
        var setA = await Adopt(a, other);
        var swappedA = await Adopt(other, a);
        var setB = await Adopt(other, b);
        var independent = await AdoptIntakeMember(sets, other);
        var repeated = await AdoptRepeatedHistoricalMember();
        var target = await Revise(b, b.Body.Requirement! with { Interpretation = "后继解释，两条判据依据均保留" });
        Assert.Equal(("2", "3", "4"), (a.Reference.Version, b.Reference.Version, target.Reference.Version));

        var changed = JsonNode.Parse(initial.Source.Requirement.GetRawText())!.AsObject();
        changed["summary"] = "SIMULATED 摘要变化，复核原判据";
        var source = initial.Source with { SourceVersion = "2", Requirement = JsonSerializer.SerializeToElement(changed, WireJson) };
        var prepared = f.Build(await f.PrepareAsync(AfterIntake(initial, accepted)), "2");
        var request = prepared with { Source = source,
            SourceBinding = prepared.SourceBinding with { SourceDigest = SourceDigest(f.Source.SourceKey, source) } };
        await f.Provider().ReceiveAsync(f.Caller, await f.PublishAsync(request), default);
        var review = Assert.Single((await native.ReadAsync(id)).Body.Requirement!.SourceReviews!);
        Assert.Equal(target.Reference, review.PreviousRequirement);
        Assert.Equal("REVIEW_REQUIRED", review.Disposition);
        Assert.Equal(new[] { "summary" }, review.ChangedClauseIds);
        Assert.Empty(review.ChangedSourceFields);
        Assert.Equal(new[] { "interpretation" }, review.Fields);
        Assert.Equal(new[] { "K" }, review.CriterionIds);
        Assert.Empty(review.RelationIds);

        const string prefix = "MEMBER_SOURCE_REVIEW_REQUIRED:";
        var observations = new List<RequirementSetSnapshotV1>();
        foreach (var setId in new[] { setA, swappedA, setB, repeated })
        {
            var value = await sets.ReadAsync(setId);
            observations.Add(value);
            Assert.Equal(prefix + id, Assert.Single(value.Missing!, m => m.StartsWith(prefix, StringComparison.Ordinal)));
            Assert.Contains("MEMBER_UNAVAILABLE:" + id, value.Missing!);
        }
        var independentSet = await sets.ReadAsync(independent);
        Assert.DoesNotContain(independentSet.Missing!, m => m.StartsWith(prefix, StringComparison.Ordinal));
        var originalA = await native.ReadAsync(id, a.Reference.Version);
        var originalB = await native.ReadAsync(id, b.Reference.Version);
        Assert.Equal(a.OriginalJson, originalA.OriginalJson);
        Assert.Equal(b.OriginalJson, originalB.OriginalJson);
        var originalCriterion = Assert.Single(originalA.Body.Requirement!.Criteria);
        var reorderedCriterion = Assert.Single(originalB.Body.Requirement!.Criteria);
        Assert.Equal(new[] { "summary", line }, originalCriterion.SourceClauseIds);
        Assert.Equal(new[] { line, "summary" }, reorderedCriterion.SourceClauseIds);
        Assert.Equal(originalCriterion, reorderedCriterion with { SourceClauseIds = originalCriterion.SourceClauseIds });
        Assert.Equal(originalA.Body.Requirement.Source, originalB.Body.Requirement.Source);
        Assert.Equal(originalA.Body.Requirement.ClauseIds, originalB.Body.Requirement.ClauseIds);
        Assert.Equal(originalA.Body.Requirement.Interpretation, originalB.Body.Requirement.Interpretation);
        output.WriteLine(JsonSerializer.Serialize(new {
            aVersion = a.Reference, bVersion = b.Reference, actualReviewTarget = target.Reference, originalCriterion, reorderedCriterion, review,
            sets = observations.Append(independentSet).Select(s => new { s.Reference, members = s.Body.Members.Select(m => m.Requirement), s.Missing })
        }, WireJson));

        async Task<EngineeringRequirementSnapshotV1> Revise(EngineeringRequirementSnapshotV1 previous, RequirementDefinitionV1 next)
        {
            await native.CommandAsync(ReviseRequirement(previous, previous.Body with { Requirement = next }));
            return await native.ReadAsync(id);
        }
        async Task<Guid> Adopt(params EngineeringRequirementSnapshotV1[] selected)
        {
            var set = Guid.NewGuid();
            var members = selected.Select(v => new RequirementSetMemberV1(v.Reference, null, null, "INCLUDED", "固定准确成员")).ToArray();
            await sets.CommandAsync(new RequirementSetCommandV1 {
                OperationId = Guid.NewGuid(), ObjectId = set, Action = "CREATE", Reason = "SIMULATED 成员顺序",
                ExpectedAuthorityVersion = (await sets.CreationContextAsync()).AuthorityVersion,
                Body = new("SET", "模拟需求集", "原客户范围", "按准确成员核对", members, [])
            });
            return set;
        }

        async Task<Guid> AdoptRepeatedHistoricalMember()
        {
            var adopted = (await sets.ReadAsync(setA)).Body;
            var command = new RequirementSetCommandV1 {
                OperationId = Guid.NewGuid(), ObjectId = Guid.NewGuid(), Action = "CREATE", Reason = "SIMULATED 历史原件重复采用同一成员",
                ExpectedAuthorityVersion = (await sets.CreationContextAsync()).AuthorityVersion,
                Body = adopted with { Members = [adopted.Members[1], adopted.Members[0], adopted.Members[0]] }
            };
            var invalid = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => sets.CommandAsync(command));
            Assert.Equal((400, "REQUIREMENT_SET_MEMBER_INVALID"), (invalid.Status, invalid.Message));
            // 单独注入模拟历史原件，验证读取重复成员时同一需求只产生一个重评标记。
            return await SetAuthority(h).ExecuteAsync("plm-requirement-set", "add", true, async (access, ct) =>
            {
                var store = new RequirementSetStoreV1(h.Db);
                await store.Fence(true, ct);
                var ticket = await access.BeginRequirementSetCreation(command.ObjectId, command.ExpectedAuthorityVersion, null, ct);
                var saved = await store.Append(command, access.ActorId, ct);
                await access.CompleteRequirementSetCreation(ticket, ct);
                var result = new RequirementSetResultV1(command.OperationId, saved.Body.Kind, command.ObjectId,
                    saved.Reference.Version, saved.Reference.Digest);
                await new MainOwnerOperationJournalV1(h.Db).Store(RequirementSetValuesV1.Owner, RequirementSetValuesV1.Contract,
                    command.OperationId, access.ActorId, MainOwnerOperationJournalV1.Encode(command), result, [command.ObjectId],
                    new { command.Reason, result }, ct);
                return command.ObjectId;
            });
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Wp0514_final_review_gate_rechecks_permuted_or_changed_basis_after_initial_read(bool equivalent)
    {
        await using var h = await Seed();
        var f = await SetSetup(h);
        var sets = Sets(h);
        var original = f.Member.Definition;
        var incomingSource = await CreateRequirement(EvaluationDrafts(h), SourceBody());
        bool observed = false;
        Task<bool> Commit() => SetAuthority(h).ExecuteAsync("plm-requirement-set", "query", true, async (access, ct) =>
        {
            var held = await sets.ReviewSource(access, f.Set.Reference, true, ct);
            Assert.DoesNotContain("MEMBER_SOURCE_REVIEW_REQUIRED:" + original.Reference.Id, held.Missing!);
            observed = true;
            var store = new EngineeringRequirementStoreV1(h.Db);
            await store.Fence(true, ct);
            var d = original.Body.Requirement!;
            var target = d with { ClauseIds = equivalent ? d.ClauseIds.Reverse().ToArray() : [d.ClauseIds[0]] };
            var second = await Record(ReviseRequirement(original, original.Body with { Requirement = target }));
            var review = new RequirementSourceReviewV1(second.Reference, target.Source, incomingSource.Reference,
                [], [], ["无关", "interpretation", "interpretation"], [], [], "REVIEW_REQUIRED");
            var latest = target with { Source = incomingSource.Reference, SourceReviews = [review] };
            await Record(ReviseRequirement(second, second.Body with { Requirement = latest }));
            return true;

            async Task<EngineeringRequirementSnapshotV1> Record(EngineeringRequirementCommandV1 command)
            {
                var saved = await store.Append(command, access.ActorId, ct);
                var result = new EngineeringRequirementResultV1(command.OperationId, saved.Body.Kind, command.ObjectId,
                    saved.Reference.Version, saved.Reference.Digest);
                await new MainOwnerOperationJournalV1(h.Db).Store(EngineeringRequirementValuesV1.Owner, EngineeringRequirementValuesV1.Contract,
                    command.OperationId, access.ActorId, MainOwnerOperationJournalV1.Encode(command), result, [command.ObjectId],
                    new { command.Reason, result }, ct);
                return saved;
            }
        });
        if (equivalent)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(Commit);
            Assert.Equal((422, "REQUIREMENT_SET_SOURCE_INCOMPLETE"), (error.Status, error.Message));
            Assert.Equal(original.OriginalJson, (await EvaluationDrafts(h).ReadAsync(original.Reference.Id)).OriginalJson);
        }
        else
        {
            Assert.True(await Commit());
            Assert.DoesNotContain("MEMBER_SOURCE_REVIEW_REQUIRED:" + original.Reference.Id, (await sets.ReadAsync(f.Set.Reference.Id)).Missing!);
        }
        Assert.True(observed);
    }
}
