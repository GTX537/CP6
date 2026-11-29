using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 模拟 VER 对准确文档的专业判断。文档、租户、主体和读取权限使用本轮真实 Owner 事务。
    private sealed class SimulatedIterationVerification(CP6Context db, ControlledDocumentOwnerV1 documents,
        EngineeringSourceRefV1 assessed, string assessedInput, EngineeringSourceRefV1 report) : IterationVerificationSourceV1
    {
        internal override string QueryResource => OperationsOwnerV1.ControlledDocument;
        internal override bool Owns(CP6Context context) => ReferenceEquals(db, context) && documents.Owns(context);
        internal override async Task<Fact?> ReadAsync(OperationsAccessV1 access, Guid environment,
            EngineeringSourceRefV1 iteration, string inputVersion, CancellationToken ct)
        {
            if (iteration.Id != assessed.Id) return null;
            var exact = await documents.ReviewSource(access, report, false, ct);
            return new(environment, db.CurrentTenantId, assessed, assessedInput, "FAIL", exact.Reference);
        }
    }
    private static EngineeringIterationCommandV1 NewIterationFor(IterationFixture fixture, EngineeringRevisionOriginV1 origin) => new()
    {
        OperationId = Guid.NewGuid(),
        ObjectId = Guid.NewGuid(),
        ProjectId = fixture.Project.Reference.Id,
        Action = "CREATE_ITERATION",
        Plan = fixture.Iteration.Body.Iteration!.Plan,
        RequirementSet = fixture.Set.Set.Source.Set.Reference,
        Origin = origin,
        Reason = "核对准确来源后建立下一轮迭代"
    };

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_draft_without_owner_needs_assignment_before_activation()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await GrantIteration(h);
        var iterations = Iterations(h);
        var json = JsonSerializer.SerializeToNode(ProjectDraft(h))!;
        json["OwnerId"] = null;
        var draft = await IterationWrite(iterations, await NewProject(iterations, json.Deserialize<IterationProjectInputV1>()!));
        Assert.Contains("OWNER_REQUIRED", draft.Missing);
        var activate = IterationChange(draft, "ACTIVATE_PROJECT");
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iterations.CommandAsync(activate));
        Assert.Equal(422, denied.Status);
        Assert.Equal("OWNER_REQUIRED", denied.Message);
        Assert.Equal("UNKNOWN", (await iterations.OperationAsync(activate.OperationId, false)).State);
        Assert.Equal(draft.OriginalJson, (await iterations.ReadAsync(draft.Reference.Id)).OriginalJson);
        var assigned = await IterationWrite(iterations, IterationChange(draft, "EDIT_PROJECT") with { Project = ProjectDraft(h) });
        Assert.DoesNotContain("OWNER_REQUIRED", assigned.Missing);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_change_requires_authoritative_ECO_and_legacy_requires_an_exact_readable_original()
    {
        await using var h = await Seed();
        var files = new ContentStore();
        var document = await DocumentInput(h, files);
        var product = document.Body.ProductRef!;
        var f = await IterationSetup(h, files, product);
        var iterations = Iterations(h, files);
        var parent = new EngineeringSourceRefV1("Main.Plm.EngineeringBaseline.v1", Guid.NewGuid(), "1", new string('a', 64));
        var eco = new EngineeringSourceRefV1("PLM-CHG", Guid.NewGuid(), "1", new string('b', 64));
        var change = NewIterationFor(f, new("CHANGE", ParentBaselineRef: parent, ChangeRef: eco));
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iterations.CommandAsync(change));
        Assert.Equal("ENGINEERING_PARENT_CHANGE_OWNER_REQUIRED", denied.Message);
        Assert.Equal("UNKNOWN", (await iterations.OperationAsync(change.OperationId, false)).State);
        await EngineeringAction(h, "plm-engineering-revision", "legacy-register");
        var registration = new EngineeringLegacyRegistrationV1(Guid.NewGuid(), product, new string('a', 40),
            "合成历史档案-18", null, new string('b', 64), ["无历史评审决定"], "登记只读历史出处");
        var legacy = await Revisions(h).RegisterLegacyAsync(registration);
        var create = NewIterationFor(f, new("LEGACY_REVIEW", LegacyRef: legacy.Reference));
        var wrong = create with { Origin = new("LEGACY_REVIEW", LegacyRef: legacy.Reference with { Digest = new string('c',64) }) };
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iterations.CommandAsync(wrong))).Status);
        var result = await iterations.CommandAsync(create);
        var replay = await iterations.CommandAsync(create);
        Assert.Equal(result.ObjectId, replay.ObjectId);
        Assert.Equal(result.Digest, replay.Digest);
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => iterations.CommandAsync(create with { Reason = "另一个载荷" }))).Message);
        var value = await iterations.ReadAsync(result.ObjectId);
        Assert.Equal(legacy.Reference, value.Body.Iteration!.Origin.LegacyRef);
        Assert.Equal("PLANNED", value.Body.Iteration.Stage);
        Assert.Equal(2, await h.Db.Pub_DocSequences.Where(x => x.BizKey == "PLM_ITERATION").Select(x => x.CurrentValue).SingleAsync());

        // 旧版本接受外形完整的改型 Ref。保留其历史字节，验证同一项目的其他迭代仍可读取。
        await IterationAuthority(h).ExecuteAsync(OperationsOwnerV1.EngineeringIteration, "add", true, async (a, ct) =>
        {
            var store = new EngineeringIterationStoreV1(h.Db);
            await store.Fence(true, ct);
            var body = f.Iteration.Body with { Number = "LEGACY-ITER-18", Iteration = f.Iteration.Body.Iteration! with { Origin = change.Origin! } };
            var old = await store.Append(new(change.OperationId, change.ObjectId, "CREATE", null, null, change.Reason, body), a.ActorId, ct);
            var receipt = new EngineeringIterationResultV1(change.OperationId, "ITERATION", change.ObjectId, old.Reference.Version, old.Reference.Digest);
            await new MainOwnerOperationJournalV1(h.Db).Store(EngineeringIterationValuesV1.Owner, EngineeringIterationValuesV1.Contract,
                change.OperationId, a.ActorId, MainOwnerOperationJournalV1.Encode(change), receipt, [change.ObjectId], new { change.Reason }, ct);
            return receipt;
        }, default);
        Assert.Equal("ENGINEERING_PARENT_CHANGE_OWNER_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => iterations.ReadAsync(change.ObjectId))).Message);
        var visible = await iterations.ListAsync("ITERATION", f.Project.Reference.Id);
        Assert.Equal(2, visible.Length);
        Assert.DoesNotContain(visible, x => x.Reference.Id == change.ObjectId);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_resume_rechecks_project_owner_even_when_the_iteration_manager_is_enabled()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var f = await IterationSetup(h);
        var iterations = Iterations(h);
        var planned = await IterationWrite(iterations, IterationChange(f.Iteration, "EDIT_PLAN") with
            { Plan = f.Iteration.Body.Iteration!.Plan with { OwnerId = f.Reviewer } });
        var held = await IterationWrite(iterations, IterationChange(planned, "HOLD"));
        var manager = Iterations(DecisionActor(h, f.Reviewer));
        var resume = IterationChange(held, "RESUME");
        await h.Db.Sys_Users.Where(x => x.Id == h.User).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false));
        Assert.Equal("ITERATION_MEMBER_UNAVAILABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => manager.CommandAsync(resume))).Message);
        Assert.Equal(held.Reference, (await manager.ReadAsync(held.Reference.Id)).Reference);
        Assert.Equal("UNKNOWN", (await manager.OperationAsync(resume.OperationId, false)).State);
        await h.Db.Sys_Users.Where(x => x.Id == h.User).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, true));
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_engineering_iteration_v1.versions")) return;
            using var disable = command.Connection!.CreateCommand();
            disable.Transaction = command.Transaction;
            disable.CommandText = """UPDATE public."Sys_Users" SET "Enable"=false WHERE "Id"=@project_owner""";
            var person = disable.CreateParameter();
            person.ParameterName = "project_owner";
            person.Value = h.User;
            disable.Parameters.Add(person);
            await disable.ExecuteNonQueryAsync();
        };
        var changed = await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => manager.CommandAsync(resume));
        Assert.Equal(("SCOPE_AUTHORITY_CHANGED", 409), (changed.Message, changed.Status));
        hook.Before = null;
        Assert.Equal(held.Reference, (await manager.ReadAsync(held.Reference.Id)).Reference);
        Assert.True(await h.Db.Sys_Users.AnyAsync(x => x.Id == h.User && x.Enable));
        Assert.Equal("NORMAL", (await IterationWrite(manager, resume)).Body.Iteration!.HoldState);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_resume_waits_for_its_withdrawal_ack_after_lost_response()
    {
        await using var h = await Seed();
        var f = await IterationDecisionSetup(h);
        await GrantIterationWithdrawRelay(h, f);
        var id = f.Source.Context.IterationId;
        var reviews = IterationReviews(h, f.Source.Files);
        var context = await reviews.ApplicationAsync(id, f.Submission);
        await reviews.WithdrawAsync(id, f.Submission, "\"" + context.ControlRowVersion + "\"", new(Guid.NewGuid(), "撤回本轮评审"));
        var iterations = Iterations(h, f.Source.Files);
        var held = await IterationWrite(iterations, IterationChange(await iterations.ReadAsync(id), "HOLD"));
        var resume = IterationChange(held, "RESUME");

        async Task AssertPending()
        {
            Assert.Equal("ITERATION_EXTERNAL_REQUEST_PENDING", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => iterations.CommandAsync(resume))).Message);
            Assert.Equal("UNKNOWN", (await iterations.OperationAsync(resume.OperationId, false)).State);
            Assert.Equal(held.Reference, (await iterations.ReadAsync(id)).Reference);
        }
        await AssertPending();
        var transport = new NativeIterationWithdrawalTransport(h, IterationWithdrawals(h, f), f.Source.Principal);
        var delivery = new IterationWithdrawalDeliveryV1(h.Db, ScopeFence(h), transport);
        Assert.Equal("OUTCOME_UNKNOWN", (await delivery.RunAsync(h.Tenant)).State);
        await AssertPending();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_iteration_withdrawal_delivery_v1.delivery SET next_attempt=clock_timestamp()-interval '1 second' WHERE tenant_id={h.Tenant}");
        Assert.Equal("WITHDRAWN", (await delivery.RunAsync(h.Tenant)).State);
        Assert.Equal("NORMAL", (await IterationWrite(iterations, resume)).Body.Iteration!.HoldState);
        Assert.Equal(1, transport.Posts);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_candidate_keeps_exact_iteration_set_member_and_source_without_a_review_policy()
    {
        await using var h = await Seed();
        var f = await IterationReviewSetup(h, count: 1, configurePolicy: false);
        var iteration = f.Context.Iteration;
        var candidate = Assert.Single(f.Context.Candidates);
        var definition = candidate.Original.Definition;
        var adopted = await Iterations(h, f.Files).ReadAsync(definition.Iteration.Id, definition.Iteration.Version);
        Assert.Equal(definition.Iteration, adopted.Reference);
        Assert.Equal(adopted.Body.Iteration!.Input.Proof.RequirementSet, definition.RequirementSet);
        var sets = Sets(h);
        var exact = await sets.ReadAsync(definition.RequirementSet.Id, definition.RequirementSet.Version);
        Assert.Contains("plm-requirement-set:query", exact.RequiredReadActions!);
        Assert.Contains("plm-engineering-requirement:query", exact.RequiredReadActions!);
        Assert.Equal(exact.OriginalJson, adopted.Body.Iteration.Input.RequirementSetOriginal);
        Assert.NotEmpty(exact.Body.Members);
        foreach (var member in exact.Body.Members)
        {
            var observation = Assert.Single(exact.MemberStatus!, x => x.Requirement.Reference == member.Requirement);
            Assert.Equal(observation.Requirement.Body.Requirement!.Source, observation.Source.Reference);
        }

        var reviews = IterationReviews(h, f.Files);
        Assert.Empty(f.Context.Policies);
        var missingPolicy = new EngineeringSourceRefV1(IterationReviewStoreV1.PolicyOwner, Guid.NewGuid(), "1", new string('a',64));
        var submit = new IterationReviewSubmitV1(Guid.NewGuid(), iteration.Reference, iteration.Etag, definition.InputVersion,
            [candidate.Reference], missingPolicy, [f.Iteration.Reviewer], "核对准确候选及输入", "缺少自批隔离策略");
        Assert.Equal("ITERATION_REVIEW_POLICY_UNAVAILABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => reviews.SubmitAsync(iteration.Reference.Id, f.Context.Etag, submit))).Message);
        Assert.Empty((await reviews.ContextAsync(iteration.Reference.Id)).Submissions);
        Assert.Equal("UNKNOWN", (await reviews.OperationAsync(submit.OperationId, false)).State);

        var held = await IterationWrite(Iterations(h, f.Files), IterationChange(iteration, "HOLD"));
        var heldContext = await reviews.ContextAsync(iteration.Reference.Id);
        var retry = submit with { OperationId = Guid.NewGuid(), Iteration = held.Reference, IterationEtag = held.Etag };
        var refusal = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reviews.SubmitAsync(held.Reference.Id, heldContext.Etag, retry));
        Assert.Equal(("ITERATION_HELD", 409), (refusal.Message, refusal.Status));
        Assert.Empty((await reviews.ContextAsync(held.Reference.Id)).Submissions);
        Assert.Equal("UNKNOWN", (await reviews.OperationAsync(retry.OperationId, false)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_fixed_plan_after_weight_change_block_and_cancellation_retains_each_original()
    {
        await using var h = await Seed();
        var f = await IterationSetup(h);
        var owner = Iterations(h);
        var task = IterationTask(h, f.Reviewer, "3");
        var other = IterationTask(h, f.Reviewer, "1");
        var value = await IterationWrite(owner, IterationChange(f.Iteration, "SAVE_TASK") with { Task = task });
        var first = await IterationWrite(owner, IterationChange(value, "SAVE_TASK") with { Task = other });
        value = await IterationWrite(owner, IterationChange(first, "SAVE_TASK") with { Task = other with { Weight = "2" } });
        Assert.Equal("5", value.Progress!.PlannedWeight);
        Assert.Equal("4", value.Body.Iteration!.PlanVersion);
        value = await IterationWrite(owner, IterationChange(value, "START"));
        value = await IterationWrite(owner, IterationChange(value, "BLOCK_TASK") with { TaskId = task.Id });
        Assert.Equal("5", value.Progress!.PlannedWeight);
        value = await IterationWrite(owner, IterationChange(value, "CANCEL_TASK") with { TaskId = other.Id });
        value = await IterationWrite(owner, IterationChange(value, "CANCEL_TASK") with { TaskId = task.Id });
        Assert.Null(value.Progress!.Percent);
        Assert.Equal("IN_DESIGN", value.Body.Iteration!.Stage);
        Assert.Equal("1", value.Body.Iteration.InputVersion);
        var historical = await owner.ReadAsync(value.Reference.Id, first.Reference.Version);
        Assert.Equal("4", historical.Progress!.PlannedWeight);
        Assert.Equal(first.OriginalJson, historical.OriginalJson);
        var projection = JsonSerializer.SerializeToElement(value);
        Assert.Equal("UNKNOWN", projection.GetProperty("Verification").GetProperty("State").GetString());
        var required = projection.GetProperty("RequiredReadActions").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains("plm-engineering-iteration:query", required);
        Assert.Contains("plm-engineering-requirement:query", required);
        Assert.Contains("plm-requirement-set:query", required);
        Assert.Contains("space-site:query", required);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_list_applies_source_permissions_before_paging_and_rejects_foreign_scope()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await GrantIteration(h);
        var iterations = Iterations(h);
        var siteId = await PhysicalSite(h, "ITER-LIST");
        var site = (await iterations.SitesAsync()).Single(x => x.Reference.Id == siteId).Reference;
        var draft = ProjectDraft(h);
        var visible = await IterationWrite(iterations, await NewProject(iterations, draft with { Name = "Z" }));
        var recent = await IterationWrite(iterations, await NewProject(iterations, draft with { Name = "ZZ" }));
        var privateProject = await IterationWrite(iterations, await NewProject(iterations, draft with { Name = "A", Site = site }));
        for (var i = 1; i < 20; i++)
            await iterations.CommandAsync(await NewProject(iterations, draft with { Name = $"A{i}", Site = site }));
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "space-site");
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iterations.ReadAsync(privateProject.Reference.Id))).Status);
        Assert.Equal(new[] { recent.Reference, visible.Reference }, (await iterations.ListAsync("PROJECT")).Select(row => row.Reference));
        Assert.Empty(await iterations.ListAsync("PROJECT", page: 2));
        await using var other = await Seed();
        var foreign = new EngineeringIterationService(h.Db, IterationAuthority(h), Sets(h), Documents(h, new ContentStore()), ScopeFence(other));
        Assert.Equal("AUTHORITY_FENCE_UNAVAILABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => foreign.ScopeAsync())).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_concurrent_iteration_keys_allocate_distinct_numbers_and_input_changes_preserve_the_plan()
    {
        await using var h = await Seed();
        var f = await IterationSetup(h);
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var service = Iterations(h);
        var peer = Iterations(h with { Db = db });
        var first = NewIterationFor(f, new("NEW_PRODUCT", "两条独立工程探索均无父基线"));
        var second = first with { OperationId = Guid.NewGuid(), ObjectId = Guid.NewGuid() };
        var results = await Task.WhenAll(service.CommandAsync(first), peer.CommandAsync(second));
        Assert.NotEqual(results[0].ObjectId, results[1].ObjectId);
        var left = await service.ReadAsync(first.ObjectId);
        var right = await service.ReadAsync(second.ObjectId);
        Assert.NotEqual(left.Body.Number, right.Body.Number);
        Assert.Equal(results[0].Digest, (await peer.CommandAsync(first)).Digest);
        var plan = await IterationWrite(service, IterationChange(left, "EDIT_PLAN") with
            { Plan = left.Body.Iteration!.Plan with { Goal = "调整计划后再次显式采用准确输入" } });
        var changed = await IterationWrite(service, IterationChange(plan, "REPLACE_INPUTS") with { RequirementSet = first.RequirementSet });
        Assert.Equal(("1", "2"), (plan.Body.Iteration!.InputVersion, plan.Body.Iteration.PlanVersion));
        Assert.Equal(("2", "2"), (changed.Body.Iteration!.InputVersion, changed.Body.Iteration.PlanVersion));
        Assert.Equal(plan.OriginalJson, (await peer.ReadAsync(first.ObjectId, plan.Reference.Version)).OriginalJson);
        Assert.Equal(right.OriginalJson, (await service.ReadAsync(second.ObjectId)).OriginalJson);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_same_iteration_key_in_two_tenants_keeps_independent_inputs_and_originals()
    {
        await using var left = await Seed();
        await using var right = await Seed();
        var leftFixture = await IterationSetup(left);
        var rightFixture = await IterationSetup(right);
        var a = Iterations(left);
        var b = Iterations(right);
        var first = NewIterationFor(leftFixture, new("NEW_PRODUCT", "本租户新品"));
        var second = NewIterationFor(rightFixture, new("NEW_PRODUCT", "另一个租户的新品")) with { OperationId = first.OperationId };
        var leftResult = await a.CommandAsync(first);
        Assert.Equal("UNKNOWN", (await b.OperationAsync(first.OperationId, false)).State);
        var rightResult = await b.CommandAsync(second);
        Assert.NotEqual(leftResult.Digest, rightResult.Digest);
        Assert.Equal(leftResult.Digest, (await a.OperationAsync(first.OperationId, false)).Result!.Digest);
        Assert.Equal(rightResult.Digest, (await b.OperationAsync(first.OperationId, false)).Result!.Digest);
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => a.ReadAsync(second.ObjectId))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_serialization_retry_repeats_the_whole_command_with_one_number_and_receipt()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        await RegisterScope(h);
        await GrantIteration(h);
        var iterations = Iterations(h);
        var create = await NewProject(iterations, ProjectDraft(h));
        var writes = 0;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_engineering_iteration_v1.versions") || ++writes != 1) return;
            using var fault = command.Connection!.CreateCommand();
            fault.Transaction = command.Transaction;
            fault.CommandText = "DO $$ BEGIN RAISE serialization_failure; END $$";
            await fault.ExecuteNonQueryAsync();
        };
        var saved = await IterationWrite(iterations, create);
        Assert.Equal(2, writes);
        Assert.Equal("PRJ0001", saved.Body.Number);
        Assert.Equal("1", saved.Reference.Version);
        Assert.Equal(saved.Reference.Digest, (await iterations.OperationAsync(create.OperationId, false)).Result!.Digest);
        Assert.Single(await iterations.ListAsync());
    }
}
