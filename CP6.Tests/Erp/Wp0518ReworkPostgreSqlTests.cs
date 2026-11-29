using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [Fact]
    public async Task Wp0518_R1_unknown_commit_with_a_cleanup_conflict_and_real_authority_failures_keep_their_codes()
    {
        var cleanup = new Npgsql.PostgresException("回滚期间发生冲突", "ERROR", "ERROR", "40001");
        foreach (var original in new[] {
            new OrderPriceCorrectionException("OPERATIONS_OUTCOME_UNKNOWN",503,new AggregateException(new IOException("提交应答丢失"),cleanup)),
            new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE",503),
            new OrderPriceCorrectionException("ACTION_FORBIDDEN",403) })
        {
            var attempts = 0;
            Task<bool> Execute() { attempts++; return Task.FromException<bool>(original); }
            var observed = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => EngineeringIterationService.RetrySerialization(Execute,default));
            Assert.Same(original,observed);
            Assert.Equal(1,attempts);
        }
        var efAttempts = 0;
        Task<bool> EfRead() => ++efAttempts == 1
            ? Task.FromException<bool>(new InvalidOperationException("执行策略保留的数据库错误",cleanup))
            : Task.FromResult(true);
        Assert.True(await EngineeringIterationService.RetrySerialization(EfRead,default));
        Assert.Equal(2,efAttempts);
    }

    private sealed class IterationRollbackHook : DbTransactionInterceptor
    {
        internal Func<Task>? After { get; set; }
        public override async Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            var callback = After;
            After = null;
            if (callback != null) await callback();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_R1_retry_rechecks_current_permissions_after_an_independent_revocation()
    {
        var writer = new StartWriteHook();
        var rollback = new IterationRollbackHook();
        await using var h = await Seed(writer,rollback);
        await RegisterScope(h);
        await GrantIteration(h);
        var service = Iterations(h);
        var command = await NewProject(service,ProjectDraft(h));
        await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var menu = await peer.Sys_Menus.SingleAsync(x => x.MenuKey == "plm-engineering-iteration");
        var writes = 0;
        writer.Before = async statement =>
        {
            if (!statement.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations")) return;
            writes++;
            using var fault = statement.Connection!.CreateCommand();
            fault.Transaction = statement.Transaction;
            fault.CommandText = "DO $$ BEGIN RAISE serialization_failure; END $$";
            await fault.ExecuteNonQueryAsync();
        };
        rollback.After = async () => Assert.True(await peer.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.ActionCode == "add").ExecuteDeleteAsync() > 0);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(command));
        Assert.Equal((403,"ACTION_FORBIDDEN",1), (denied.Status,denied.Message,writes));
        Assert.Equal("UNKNOWN",(await service.OperationAsync(command.OperationId,false)).State);
        Assert.Empty(await service.ListAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_R1_real_HTTP_exposes_retry_after_two_confirmed_rollbacks_then_reuses_the_original_key()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await GrantIteration(h);
        var service = Iterations(h);
        var settings = new Dictionary<string,string> { ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString(), ["RequirementEvaluation__EvidenceMode"] = "DEMO" };
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings);
        var cookies = await Login(host,h);
        using var context = await host.Send(OperationsRequest(cookies,HttpMethod.Get,"api/engineering-iterations/owner-v1/creation-context"));
        context.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await context.Content.ReadAsStringAsync());
        var command = (await NewProject(service,ProjectDraft(h))) with {
            ExpectedAuthorityVersion = json.RootElement.GetProperty("data").GetProperty("authorityVersion").GetString() };
        var wire = JsonSerializer.Serialize(command,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        async Task<HttpResponseMessage> Submit()
        {
            using var request = OperationsRequest(cookies,HttpMethod.Post,"api/engineering-iterations/owner-v1/commands");
            request.Content = new StringContent(wire,Encoding.UTF8,"application/json");
            return await host.Send(request);
        }
        // 延迟约束在真实 MVC 的 COMMIT 阶段触发。夹具序列跨回滚保留计数，仅让前三笔尝试失败。
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SCHEMA wp0518_r1_test;
            CREATE TABLE wp0518_r1_test.selected (id uuid PRIMARY KEY);
            CREATE SEQUENCE wp0518_r1_test.attempts;
            CREATE FUNCTION wp0518_r1_test.fail_attempt() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF EXISTS (SELECT FROM wp0518_r1_test.selected WHERE id=NEW.operation_id) THEN
                    IF nextval('wp0518_r1_test.attempts') <= 3 THEN RAISE serialization_failure; END IF;
                END IF;
                RETURN NEW;
            END $$;
            CREATE CONSTRAINT TRIGGER wp0518_r1_test AFTER INSERT ON cp6_main_owner_v1.operations
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW EXECUTE FUNCTION wp0518_r1_test.fail_attempt();
            """);
        try
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO wp0518_r1_test.selected VALUES ({command.OperationId})");
            using var refused = await Submit();
            Assert.Equal(HttpStatusCode.ServiceUnavailable,refused.StatusCode);
            using var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
            Assert.Equal("TECHNICAL_RETRY",body.RootElement.GetProperty("message").GetString());
            Assert.Equal("UNKNOWN",(await service.OperationAsync(command.OperationId,false)).State);
            Assert.Empty(await service.ListAsync());
            using var accepted = await Submit();
            Assert.Equal(HttpStatusCode.OK,accepted.StatusCode);
            var saved = Assert.Single(await service.ListAsync());
            Assert.Equal(("PRJ0001","1"),(saved.Body.Number,saved.Reference.Version));
            Assert.Equal(saved.Reference.Digest,(await service.OperationAsync(command.OperationId,false)).Result!.Digest);
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER wp0518_r1_test ON cp6_main_owner_v1.operations;
                DROP FUNCTION wp0518_r1_test.fail_attempt();
                DROP TABLE wp0518_r1_test.selected;
                DROP SEQUENCE wp0518_r1_test.attempts;
                DROP SCHEMA wp0518_r1_test;
                """);
        }
    }

    private static async Task<T> CheckIterationSerialization<T>(StartWriteHook hook, string journal, Guid key,
        Func<Task<T>> write, Func<Task<string>> state, string expectedState = "COMMITTED")
    {
        var transactions = new List<long>();
        var remaining = 2;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations")) return;
            var values = command.Parameters.Cast<DbParameter>().Select(p => p.Value).ToArray();
            if (!values.Contains(journal) || !values.Contains(key)) return;
            using var probe = command.Connection!.CreateCommand();
            probe.Transaction = command.Transaction;
            probe.CommandText = "SELECT txid_current()";
            transactions.Add(Convert.ToInt64(await probe.ExecuteScalarAsync()));
            if (remaining-- <= 0) return;
            probe.CommandText = "DO $$ BEGIN RAISE serialization_failure; END $$";
            await probe.ExecuteNonQueryAsync();
        };
        try
        {
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => write());
            Assert.Equal((503, "TECHNICAL_RETRY", "40001"),
                (failure.Status, failure.Message, DatabaseFailureClassifier.Classify(failure).SqlState));
            Assert.Equal(2, transactions.Count);
            Assert.Equal("UNKNOWN", await state());
            remaining = 1;
            var saved = await write();
            Assert.Equal(expectedState, await state());
            await write();
            Assert.Equal(4, transactions.Count);
            Assert.Equal(4, transactions.Distinct().Count());
            return saved;
        }
        finally { hook.Before = null; }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_R1_all_project_iteration_and_task_actions_retry_with_the_original_key_and_current_CAS()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var files = new ContentStore();
        var doc = await DocumentInput(h, files);
        await Documents(h, files).CommandAsync(doc);
        var deliverable = (await Documents(h, files).ReadAsync(doc.DocumentId)).Reference;
        var f = await IterationSetup(h, files, doc.Body.ProductRef);
        var manager = Iterations(h, files);
        var reviewer = Iterations(DecisionActor(h, f.Reviewer), files);
        async Task<EngineeringIterationSnapshotV1> Apply(EngineeringIterationCommandV1 c, EngineeringIterationService? actor = null)
        {
            actor ??= manager;
            var saved = await CheckIterationSerialization(hook, EngineeringIterationValuesV1.Owner, c.OperationId,
                () => actor.CommandAsync(c), async () => (await actor.OperationAsync(c.OperationId, false)).State);
            var snapshot = await manager.ReadAsync(c.ObjectId);
            Assert.Equal(c.ExpectedVersion == null ? 1 : long.Parse(c.ExpectedVersion) + 1, long.Parse(saved.Version));
            Assert.Equal(saved.Digest, snapshot.Reference.Digest);
            return snapshot;
        }
        var definition = f.Project.Body.Project!.Definition;
        var project = await Apply(await NewProject(manager, definition));
        Assert.Equal("PRJ0002", project.Body.Number);
        project = await Apply(IterationChange(project, "EDIT_PROJECT") with { Project = definition with { Name = "返工项目" } });
        project = await Apply(IterationChange(project, "ACTIVATE_PROJECT"));
        var value = await Apply(NewIterationFor(f, new("NEW_PRODUCT", "新品无前版")) with { ProjectId = project.Reference.Id });
        Assert.Equal("ITER0002", value.Body.Number);
        value = await Apply(IterationChange(value, "EDIT_PLAN") with { Plan = value.Body.Iteration!.Plan with { Goal = "核对重试后的准确计划" } });
        value = await Apply(IterationChange(value, "REPLACE_INPUTS") with { RequirementSet = f.Set.Set.Source.Set.Reference });
        var task = IterationTask(h, f.Reviewer);
        var cancelled = IterationTask(h, f.Reviewer);
        value = await Apply(IterationChange(value, "SAVE_TASK") with { Task = task });
        value = await Apply(IterationChange(value, "SAVE_TASK") with { Task = cancelled });
        value = await Apply(IterationChange(value, "CANCEL_TASK") with { TaskId = cancelled.Id });
        value = await Apply(IterationChange(value, "START"));
        value = await Apply(IterationChange(value, "HOLD"));
        value = await Apply(IterationChange(value, "RESUME"));
        value = await Apply(IterationChange(value, "START_TASK") with { TaskId = task.Id });
        value = await Apply(IterationChange(value, "BLOCK_TASK") with { TaskId = task.Id });
        value = await Apply(IterationChange(value, "SUBMIT_TASK") with { TaskId = task.Id, Deliverables = [deliverable] });
        value = await Apply(IterationChange(value, "RETURN_TASK") with { TaskId = task.Id }, reviewer);
        value = await Apply(IterationChange(value, "SUBMIT_TASK") with { TaskId = task.Id, Deliverables = [deliverable] });
        value = await Apply(IterationChange(value, "CONFIRM_TASK") with { TaskId = task.Id }, reviewer);
        Assert.Equal(("100.00", "UNKNOWN", "IN_DESIGN"), (value.Progress!.Percent, value.Verification!.State, value.Body.Iteration!.Stage));
        var close = Guid.NewGuid();
        await CheckIterationSerialization(hook, EngineeringIterationValuesV1.Owner, close, () => manager.OperationAsync(close, true),
            async () => (await manager.OperationAsync(close, false)).State, "CLOSED");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_R1_candidate_submit_review_and_each_original_close_retry_without_duplicate_rounds()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var f = await IterationReviewSetup(h, count: 1);
        var candidates = f.Candidates;
        var c = f.Candidate with { OperationId = Guid.NewGuid(), CandidateId = Guid.NewGuid(), Title = "独立第二方案" };
        async Task<string> CandidateState(Guid id) => (await candidates.OperationAsync(id, false)).State;
        await CheckIterationSerialization(hook, IterationCandidateValuesV1.Owner, c.OperationId,
            () => candidates.CommandAsync(c), () => CandidateState(c.OperationId));
        var first = await candidates.ReadAsync(c.IterationId, c.CandidateId);
        var revise = c with { OperationId = Guid.NewGuid(), Action = "REVISE", ExpectedVersion = "1", ExpectedEtag = first.Original.Etag, Title = "修订第二方案" };
        await CheckIterationSerialization(hook, IterationCandidateValuesV1.Owner, revise.OperationId,
            () => candidates.CommandAsync(revise), () => CandidateState(revise.OperationId));
        var close = Guid.NewGuid();
        await CheckIterationSerialization(hook, IterationCandidateValuesV1.Owner, close, () => candidates.OperationAsync(close, true),
            () => CandidateState(close), "CLOSED");

        var reviews = IterationReviews(h, f.Files);
        async Task<string> ReviewState(Guid id) => (await reviews.OperationAsync(id, false)).State;
        var context = await reviews.ContextAsync(c.IterationId);
        var submit = IterationSubmit(f with { Context = context });
        var receipt = await CheckIterationSerialization(hook, IterationReviewStoreV1.Journal, submit.OperationId,
            () => reviews.SubmitAsync(c.IterationId, context.Etag, submit), () => ReviewState(submit.OperationId));
        Assert.Equal(receipt.Submission!.SubmissionId, Assert.Single((await reviews.ContextAsync(c.IterationId)).Submissions).SubmissionId);
        close = Guid.NewGuid();
        await CheckIterationSerialization(hook, IterationReviewStoreV1.Journal, close, () => reviews.OperationAsync(close, true),
            () => ReviewState(close), "CLOSED");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_R1_successor_only_unit_guards_impact_difference_and_assessment_refresh()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var f = await IterationSetup(h);
        await GrantImpact(h);
        var sets = ImpactSets(h);
        var iterations = Iterations(h);
        var previous = f.Set.Set.Source.Set;
        var definition = f.Set.Set.Source.Member.Definition;
        var unit = await MakeUnit(Units(h), BaseUnit("N", "FORCE"));
        var criterion = new RequirementCriterionV1("force", "QUANTITATIVE", "试件", "室温", "合成测量",
            Lower: "10", LowerInclusive: true, ProposedUnit: "N", UnitBasis: "原条款", Precision: "0.1",
            Evaluation: new("requirement-evaluation/1", unit.Reference, false, true));
        var drafts = EvaluationDrafts(h);
        await drafts.CommandAsync(ReviseRequirement(definition, definition.Body with {
            Requirement = definition.Body.Requirement! with { Criteria = [criterion] } }));
        var revised = await drafts.ReadAsync(definition.Reference.Id);
        var member = previous.Body.Members.Single() with { Requirement = revised.Reference };
        await sets.CommandAsync(SetRevise(previous, previous.Body with { Members = [member] }));
        var candidate = await sets.ReadAsync(previous.Reference.Id);
        var id = f.Iteration.Reference.Id;
        const string unitAction = "erp-uom-profile:query";
        Assert.DoesNotContain(unitAction, (await sets.ReadAsync(previous.Reference.Id, previous.Reference.Version)).RequiredReadActions!);
        Assert.Contains(unitAction, candidate.RequiredReadActions!);
        await sets.RequestImpactAsync(await ImpactRequest(sets, candidate.Reference));
        var impact = await iterations.ImpactAsync(id);
        Assert.Contains(unitAction, impact.RequiredReadActions!);
        var diff = await sets.SuccessorDifferenceAsync(candidate.Reference.Id, previous.Reference.Version, candidate.Reference.Version);
        Assert.Contains(unitAction, diff.RequiredReadActions!);
        Assert.Contains(diff.Changes, x => x.Area == "CRITERION" && x.Item == "force");
        var assessment = ImpactAssessment(Assert.Single(impact.Cases), "KEEP_CURRENT");
        await CheckIterationSerialization(hook, EngineeringIterationValuesV1.Owner, assessment.OperationId,
            () => iterations.AssessImpactAsync(assessment), async () => (await iterations.OperationAsync(assessment.OperationId, false)).State);
        impact = await iterations.ImpactAsync(id);
        Assert.Contains(unitAction, impact.RequiredReadActions!);
        Assert.Single(Assert.Single(impact.Cases).Case!.AssessmentHistory!);

        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "erp-uom-profile");
        Assert.True(await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.ActionCode == "query").ExecuteDeleteAsync() > 0);
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iterations.ImpactAsync(id))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            sets.SuccessorDifferenceAsync(candidate.Reference.Id, previous.Reference.Version, candidate.Reference.Version))).Status);
        Assert.Equal(previous.Reference, (await iterations.ReadAsync(id)).Body.Iteration!.Input.Proof.RequirementSet);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0518_R1_mixed_legacy_rows_preserve_readable_originals_without_inventing_a_product()
    {
        await using var h = await Seed();
        var files = new ContentStore();
        var product = (await DocumentInput(h, files)).Body.ProductRef!;
        var f = await IterationSetup(h, files);
        var iterations = Iterations(h, files);
        await EngineeringAction(h, "plm-engineering-revision", "legacy-register");
        var registered = await Revisions(h).RegisterLegacyAsync(new(Guid.NewGuid(), product, new string('a', 40),
            "合成历史索引", null, new string('b',64), ["项目未采用产品"], "核对旧格式"));
        async Task<EngineeringIterationSnapshotV1> SeedOriginal(EngineeringSourceRefV1 reference)
        {
            var c = NewIterationFor(f, new("LEGACY_REVIEW", LegacyRef: reference));
            return await IterationAuthority(h).ExecuteAsync(OperationsOwnerV1.EngineeringIteration, "add", true, async (access, ct) =>
            {
                var store = new EngineeringIterationStoreV1(h.Db);
                await store.Fence(true, ct);
                var body = f.Iteration.Body with { Number = "旧-" + c.ObjectId.ToString("N"), Iteration = f.Iteration.Body.Iteration! with { Origin = c.Origin! } };
                var saved = await store.Append(new(c.OperationId, c.ObjectId, "CREATE", null, null, c.Reason, body), access.ActorId, ct);
                var receipt = new EngineeringIterationResultV1(c.OperationId, "ITERATION", c.ObjectId, saved.Reference.Version, saved.Reference.Digest);
                await new MainOwnerOperationJournalV1(h.Db).Store(EngineeringIterationValuesV1.Owner, EngineeringIterationValuesV1.Contract,
                    c.OperationId, access.ActorId, MainOwnerOperationJournalV1.Encode(c), receipt, [c.ObjectId], new { c.Reason }, ct);
                return saved;
            }, default);
        }
        var readable = await SeedOriginal(registered.Reference);
        var mismatch = await SeedOriginal(registered.Reference with { Digest = new string('f',64) });
        var missing = await SeedOriginal(registered.Reference with { Id = Guid.NewGuid() });
        var normal = await IterationWrite(iterations, NewIterationFor(f, new("NEW_PRODUCT", "独立新品")));
        var page = await iterations.ListAsync("ITERATION", f.Project.Reference.Id);
        Assert.Equal(new[] { normal.Reference, readable.Reference, f.Iteration.Reference }, page.Select(row => row.Reference));
        var degraded = await iterations.ReadAsync(readable.Reference.Id, readable.Reference.Version);
        Assert.Contains("ENGINEERING_PRODUCT_REQUIRED", degraded.Missing);
        Assert.Equal(("UNKNOWN","UNKNOWN"), (degraded.SourceDrift, degraded.Verification!.State));
        Assert.Equal(readable.OriginalJson, degraded.OriginalJson);
        Assert.Contains("plm-engineering-revision:query", degraded.RequiredReadActions!);
        Assert.Null((await iterations.ReadAsync(f.Project.Reference.Id)).Body.Project!.Definition.Product);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iterations.ReadAsync(mismatch.Reference.Id))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iterations.ReadAsync(missing.Reference.Id))).Status);
        var hold = IterationChange(degraded, "HOLD");
        Assert.Equal("ENGINEERING_PRODUCT_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iterations.CommandAsync(hold))).Message);
        Assert.Equal("UNKNOWN", (await iterations.OperationAsync(hold.OperationId, false)).State);
    }
}
