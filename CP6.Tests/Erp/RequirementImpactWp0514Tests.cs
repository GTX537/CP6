using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class SimulatedImpactOwner(Guid tenant, Guid[] readers, RequirementUseV1 use) : IRequirementImpactParticipantV1
    {
        public string Owner => use.Consumer.Owner;
        internal bool Allowed = true;
        internal bool FailDelivery;
        internal readonly Dictionary<Guid, string> Assessments = [];

        private void Require(CP6Context db, Guid actor)
        {
            Assert.NotNull(db.Database.CurrentTransaction);
            if (!Allowed || db.CurrentTenantId != tenant || !readers.Contains(actor))
                throw new OrderPriceCorrectionException("SIMULATED_CONSUMER_FORBIDDEN", 403);
        }

        public Task<RequirementUseV1[]> CurrentAsync(CP6Context db, Guid actor, EngineeringSourceRefV1 candidate, CancellationToken ct)
        {
            Require(db, actor);
            return Task.FromResult<RequirementUseV1[]>(candidate.Id == use.Adopted.Id ? [use] : []);
        }

        public async Task EnlistAsync(CP6Context db, Guid actor, RequirementHandoffV1 intent, CancellationToken ct)
        {
            Require(db, actor);
            Assert.Equal(use, intent.Adoption);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO wp0514_simulated_inbox(tenant,owner,operation,original)
                VALUES({tenant},{Owner},{intent.OperationId},{EngineeringProductStoreV1.Encode(intent)})
                """, ct);
            if (FailDelivery) throw new OrderPriceCorrectionException("SIMULATED_DELIVERY_FAILURE", 503);
        }

        public async Task<RequirementHandoffReceiptV1?> ReadAsync(CP6Context db, Guid actor, RequirementHandoffV1 intent, CancellationToken ct)
        {
            Require(db, actor);
            var bytes = await db.Database.SqlQuery<byte[]>($"""
                SELECT original AS "Value" FROM wp0514_simulated_inbox WHERE tenant={tenant} AND owner={Owner} AND operation={intent.OperationId}
                """).SingleAsync(ct);
            Assert.Equal(EngineeringProductStoreV1.Encode(intent), bytes);
            if (!Assessments.TryGetValue(intent.OperationId, out var assessment)) return null;
            var receipt = new RequirementProfessionalRefV1(Owner, intent.OperationId.ToString("D"), assessment,
                EngineeringProductStoreV1.Digest(EngineeringProductStoreV1.Encode(new { intent, assessment })));
            return new(intent.OperationId, intent.Adoption, intent.Candidate, receipt, assessment);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_successor_and_approved_original_withdrawal_enlist_exact_ITER_VER_and_active_WO_receipts_atomically()
    {
        await using var h = await Seed();
        var f = await IterationSetup(h);
        await GrantImpact(h);
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS wp0514_simulated_inbox(tenant uuid NOT NULL, owner text NOT NULL, operation uuid NOT NULL,
                original bytea NOT NULL, PRIMARY KEY(tenant,owner,operation));
            CREATE TABLE IF NOT EXISTS wp0514_simulated_execution(tenant uuid PRIMARY KEY, original bytea NOT NULL)
            """);
        var original = f.Set.Set.Source.Set;
        var execution = EngineeringProductStoreV1.Encode(new { original.Reference, WorkOrder = "ACTIVE", Inventory = "2.00001", Verification = "FAIL" });
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO wp0514_simulated_execution VALUES({h.Tenant},{execution})");
        var candidate = await ImpactSuccessor(h, f);
        var verUse = new RequirementUseV1(new("SIMULATED.VER", "验证/17", "R-1", new string('c', 64)), original.Reference, "原验证计划");
        var woUse = new RequirementUseV1(new("SIMULATED.WO", "工单/在制", "W-3", new string('d', 64)), original.Reference, "活动工单");
        var readers = new[] { h.User, f.Set.Set.Source.Member.First, f.Set.Set.Source.Member.Second };
        var ver = new SimulatedImpactOwner(h.Tenant, readers, verUse);
        var wo = new SimulatedImpactOwner(h.Tenant, readers, woUse) { FailDelivery = true };
        RequirementSetService SetsFor(Harness actor) => new(actor.Db, IterationAuthority(actor), Evaluations(actor), ScopeFence(actor), impactParticipants: [ver, wo]);
        RequirementSetReviewOwnerV1 ReviewsFor(Harness actor) => new(actor.Db, IterationAuthority(actor), ScopeFence(actor), SetsFor(actor));
        var owner = SetsFor(h);
        var command = await ImpactRequest(owner, candidate.Reference);
        Assert.Equal("SIMULATED_DELIVERY_FAILURE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RequestImpactAsync(command))).Message);
        Assert.Equal("UNKNOWN", (await owner.OperationAsync(command.OperationId, false)).State);
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM wp0514_simulated_inbox WHERE tenant={h.Tenant}").SingleAsync());
        wo.FailDelivery = false;
        var success = await owner.RequestImpactAsync(command);
        var impacted = await owner.ImpactAsync(candidate.Reference.Id, candidate.Reference.Version);
        Assert.Single(success.Impact!.CreatedCases);
        Assert.Equal(2, impacted.Handoffs!.Length);
        Assert.All(impacted.Handoffs, row => {
            Assert.Null(row.Receipt);
            Assert.Equal(original.Reference, row.Intent.Adoption.Adopted);
            Assert.Contains(row.Intent.Changes, x => x.Area == "SET" && x.Item == "scope");
        });
        await Iterations(h).AssessImpactAsync(ImpactAssessment(Assert.Single(impacted.Consumers), "KEEP_CURRENT"));
        var reviews = new RequirementSetReviewOwnerV1(h.Db, IterationAuthority(h), ScopeFence(h), owner);
        var ready = await reviews.ContextAsync(candidate.Reference.Id);
        var submission = SetSubmit(ready);
        ver.Assessments[command.OperationId] = "BLOCKED";
        wo.Assessments[command.OperationId] = "RECEIVED";
        Assert.Equal("REQUIREMENT_SET_IMPACT_ASSESSMENT_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => reviews.SubmitAsync(candidate.Reference.Id, ready.Etag, submission))).Message);
        ver.Assessments[command.OperationId] = "READY_TO_ADOPT";
        wo.Assessments[command.OperationId] = "KEEP_CURRENT";
        await ApproveImpactSuccessor(h, f, candidate, ReviewsFor);
        Assert.Equal("APPROVED", (await owner.ReadAsync(candidate.Reference.Id)).State);
        var withdrawal = await ImpactRequest(owner, original.Reference, "PROPOSE_WITHDRAWAL");
        await owner.RequestImpactAsync(withdrawal);
        var history = await owner.ImpactAsync(original.Reference.Id, original.Reference.Version);
        Assert.Equal("APPROVED", history.CandidateState);
        Assert.Equal(3, history.Handoffs!.Length);
        Assert.All(history.Handoffs.Where(x => x.Intent.Adoption == woUse || x.Intent.Adoption == verUse), x => Assert.Null(x.Receipt));
        wo.Assessments[withdrawal.OperationId] = "BLOCKED";
        ver.Assessments[withdrawal.OperationId] = "RECEIVED";
        history = await owner.ImpactAsync(original.Reference.Id, original.Reference.Version);
        Assert.Contains(history.Handoffs!, x => x.Intent.Adoption == woUse && x.Receipt!.State == "BLOCKED");
        Assert.Contains(history.Handoffs!, x => x.Intent.Adoption == verUse && x.Receipt!.State == "RECEIVED");
        var received = Assert.Single((await Iterations(h).ImpactAsync(f.Iteration.Reference.Id)).WithdrawalRequests!);
        Assert.Equal("RECEIVED", received.Receipt!.State);
        Assert.Equal(original.Reference, received.Intent.Candidate);
        Assert.Equal(withdrawal.OperationId, received.Intent.OperationId);
        Assert.Equal(f.Iteration.OriginalJson, (await Iterations(h).ReadAsync(f.Iteration.Reference.Id, f.Iteration.Reference.Version)).OriginalJson);
        Assert.Equal(original.OriginalJson, (await owner.ReadAsync(original.Reference.Id, original.Reference.Version)).OriginalJson);
        Assert.Equal(execution, await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM wp0514_simulated_execution WHERE tenant={h.Tenant}
            """).SingleAsync());
        var immutable=await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_engineering_iteration_v1.withdrawal_inbox SET digest=digest
            WHERE tenant_id={h.Tenant} AND operation_id={withdrawal.OperationId}
            """));
        Assert.Equal("REQUIREMENT_IMPACT_DISPATCH_IMMUTABLE",immutable.MessageText);
        wo.Allowed = false;
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.OperationAsync(withdrawal.OperationId, false))).Status);
        wo.Allowed = true;
        Assert.Equal(withdrawal.OperationId, (await owner.RequestImpactAsync(withdrawal)).Impact!.RequestId);
        await using var foreign = await Seed();
        await EngineeringAction(foreign, "plm-requirement-set", "query");
        Assert.Equal("UNKNOWN", (await ImpactSets(foreign).OperationAsync(withdrawal.OperationId, false)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_frozen_ENG_baseline_and_candidate_retain_original_RBS_members_after_an_added_requirement()
    {
        await using var h = await Seed();
        var f = await BaselineSetup(h);
        var baselines = Baselines(h, f.Review.Source.Files);
        var frozen = await baselines.FreezeAsync(f.Command);
        var baseline = await baselines.ReadAsync(frozen.Baseline.Id);
        var adoptedIteration = baseline.Original.Review.Iteration;
        var iterations = Iterations(h);
        var adopted = await iterations.ReadAsync(adoptedIteration.Id, adoptedIteration.Version);
        var input = adopted.Body.Iteration!.Input.Proof.RequirementSet;
        var sets = ImpactSets(h);
        var original = await sets.ReadAsync(input.Id, input.Version);
        var definition = original.MemberStatus!.First().Requirement;
        var additional = await CreateRequirement(EvaluationDrafts(h), definition.Body with { Name = "SIMULATED 新增必需项" });
        var newlyRequired = new RequirementSetMemberV1(additional.Reference, null, null, "INCLUDED", "后继范围新增必需条件");
        await sets.CommandAsync(SetRevise(original, original.Body with { Members = [.. original.Body.Members, newlyRequired] }));
        var successor = await sets.ReadAsync(input.Id);
        await GrantImpact(h);
        await sets.RequestImpactAsync(await ImpactRequest(sets, successor.Reference));
        var changed = await sets.SuccessorDifferenceAsync(input.Id, input.Version, successor.Reference.Version);
        Assert.Contains(changed.Changes, item => item.RequirementId == additional.Reference.Id && item.Area == "MEMBERSHIP" && item.Change == "ADDED");
        Assert.Contains((await sets.ImpactAsync(input.Id, successor.Reference.Version)).Consumers,
            row => row.Iteration.Id == adoptedIteration.Id && row.Adopted == input && row.Case != null);
        var historical = await baselines.ReadAsync(frozen.Baseline.Id);
        Assert.Equal(baseline.OriginalJson, historical.OriginalJson);
        var old = await iterations.ReadAsync(historical.Original.Review.Iteration.Id, historical.Original.Review.Iteration.Version);
        Assert.Equal(input, old.Body.Iteration!.Input.Proof.RequirementSet);
        Assert.Equal(original.OriginalJson, (await sets.ReadAsync(input.Id, input.Version)).OriginalJson);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_two_customer_scopes_preserve_both_originals_and_only_exclude_after_exact_disjoint_decision()
    {
        await using var h = await Seed();
        var f = await ConflictSetup(h, allowDeviation: true, optional: true);
        await EngineeringAction(h, "plm-requirement-set", "exclusion-decide");
        var sets = Sets(h);
        foreach (var (customer, excludedIndex) in new[] { ("A", 1), ("B", 0) })
        {
            var create = new RequirementSetCommandV1 {
                OperationId = Guid.NewGuid(), ObjectId = Guid.NewGuid(), Action = "CREATE",
                ExpectedAuthorityVersion = (await sets.CreationContextAsync()).AuthorityVersion,
                Reason = "SIMULATED 保留双方条款", Body = f.Set.Body with { Scope = "SIMULATED 客户 " + customer }
            };
            await sets.CommandAsync(create);
            var pending = await sets.ReadAsync(create.ObjectId);
            var decision = ConflictDecision(pending);
            var members = decision.Members.ToArray();
            var selected = members[excludedIndex];
            var source = pending.MemberStatus!.Single(x => x.Requirement.Reference == selected.Requirement).Source.Reference;
            members[excludedIndex] = selected with { Disposition = "EXCLUDED",
                Exclusion = new("requirement-member-exclusion/1", source, "SIMULATED 该客户范围经来源确认可排除") };
            var combined = decision with { Members = members };
            Assert.Equal("REQUIREMENT_EXCLUSION_NOT_ALLOWED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => sets.CommandAsync(SetRevise(pending, combined)))).Message);
            await sets.CommandAsync(SetRevise(pending, decision));
            var resolved = await sets.ReadAsync(create.ObjectId);
            await sets.CommandAsync(SetRevise(resolved, combined));
            var scope = await sets.ReadAsync(create.ObjectId);
            Assert.Equal("ACCEPTED", Assert.Single(scope.ExclusionStatus!).State);
            Assert.Equal(resolved.Reference, Assert.Single(scope.ConflictStatus!).DecisionVersion);
            Assert.Equal(pending.Body.Members.Select(x => x.Requirement), scope.Body.Members.Select(x => x.Requirement));
            Assert.Equal("INCLUDED", scope.Body.Members[1 - excludedIndex].Disposition);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_authorized_DEV_applies_only_to_bound_activity_and_keeps_both_required_originals()
    {
        await using var h = await Seed();
        var f = await ConflictSetup(h, "A", allowDeviation: true);
        var body = ConflictDecision(f.Set, "DEV");
        var conflict = Assert.Single(body.Conflicts);
        var source = Assert.Single(f.Set.ConflictStatus!);
        var reference = new RequirementProfessionalRefV1("SIMULATED.DEV", "偏差/13", "R1", new string('a', 64));
        var context = new RequirementConflictCaseV1(ScopeEnvironment, h.Tenant, f.Set.Reference.Id, body.Scope,
            conflict.Id, "DEV", conflict.Left, conflict.Right, source.LeftSource, source.RightSource);
        var provider = new SimulatedConflictOutcome(new(reference, context, "APPROVED_FOR_ACTIVITY", "SIMULATED 单次试制"));
        var owner = new RequirementSetService(h.Db, SetAuthority(h), Evaluations(h), ScopeFence(h), provider);
        await owner.CommandAsync(SetRevise(f.Set, body with { Conflicts = [conflict with { Decision = conflict.Decision! with { Outcome = reference } }] }));
        var observed = await owner.ReadAsync(f.Set.Reference.Id);
        Assert.Equal("DEV_ACTIVITY_ONLY", Assert.Single(observed.ConflictStatus!).State);
        Assert.Contains("CONFLICT_SOURCE_DECISION_REQUIRED", observed.Missing!);
        Assert.Equal(f.Set.Body.Members, observed.Body.Members);
    }
}
