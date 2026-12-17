using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using CP6.Core.Services.Common;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Fin;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static readonly DateOnly BudgetApprovalDate = new(2027, 1, 1);
    private static readonly EphemeralDataProtectionProvider BudgetApprovalProtection = new();

    private sealed class SimulatedBudgetPermission(Guid actor) : ICurrentPermissionContext, IPermissionAggregator
    {
        internal static UserPermissionContext ForUser(Guid id) => new()
        {
            UserId = id, MenuKeys = ["fin-period", "fin-budget", "fin-journal"],
            DataScopes = new() { ["fin-period"] = 5, ["fin-budget"] = 5, ["fin-journal"] = 5 },
            ActionKeys = ["fin-budget:view", "fin-budget:submit", "fin-budget:review", "fin-budget:review-withdraw",
                "fin-budget:activate", "fin-budget:edit", "fin-journal:view", "fin-account:view", "fin-account:center-view"],
        };

        public Task<UserPermissionContext> GetAsync() => BuildAsync(actor);
        public Task<UserPermissionContext> BuildAsync(Guid id) => Task.FromResult(ForUser(id));
        public Task<UserPermissionContext> BuildAsync(Guid id, CancellationToken ct) => BuildAsync(id);
        public Task<UserPermissionContext> PrewarmAsync(Guid id) => BuildAsync(id);
        public void Invalidate(Guid id) { }
        public void InvalidateByRole(int id) { }
    }

    private sealed record BudgetApprovalFixture(Guid Ledger, Guid Version, Guid Reviewer, BudgetSubmitV1 Submit,
        ApprovalSubmitCommandV2 Original, byte[] Raw, BudgetDraftOwnerV1 Owner, ApprovalIntakeOwnerV2 Intake,
        BudgetApprovalFactReceiverV1 Receiver, IntakeAuthority SubmitService, IntakeAuthority ReceiptService,
        IntakeAuthority ReceiveService, BudgetCommandResultV1 Pending);

    private static BudgetDraftOwnerV1 BudgetOwnerFor(CP6Context db, Guid actor)
    {
        var permission = new SimulatedBudgetPermission(actor);
        var iam = new IamAdministrationV1(db, permission, BudgetApprovalProtection);
        var masters = new GlAccountWorkflowOwnerV1(db, iam, new ManufacturingFinanceScopeV1(db, ScopeEnvironment.ToString("D")));
        return new(db, BudgetApprovalProtection, new(db, permission), masters, null!, [], []);
    }

    private async Task<BudgetApprovalFixture> SetupBudgetApproval(Harness h, bool secondExpense = false, bool ytd = false)
    {
        var (binding, flows, initial) = await PrepareBinding(h);
        var reviewer = Guid.NewGuid();
        h.Db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "隔离模拟预算审批角色" });
        h.Db.Sys_Users.Add(new() { Id = reviewer, TenantId = h.Tenant, UserName = "SIMULATED-BUDGET-REVIEWER", RoleId = 73, Enable = true });
        await h.Db.SaveChangesAsync();
        await TaskPermission(h, reviewer);
        await EngineeringAction(h, "oa-inbox", "query");
        foreach (var action in new[] { "view", "submit", "review", "review-withdraw", "activate", "edit" })
            await EngineeringAction(h, "fin-budget", action);
        foreach (var resource in new[] { "fin-journal", "fin-period", "fin-account" })
            await EngineeringAction(h, resource, "view");
        h.Db.ChangeTracker.Clear();
        var head = await flows.ReadHeadAsync("binding-flow");
        var draft = await flows.CreateNextDraftAsync("binding-flow", NextDraftCommand(head.Version, initial, "budget-next"));
        var edit = await flows.SaveAsync("binding-flow", AuthoringCommand("budget-flow", draft.ResourceVersion, "隔离模拟预算审批", StartSchema));
        var published = await flows.PublishAsync("binding-flow", PublicationCommand(await Preview(flows, "binding-flow", edit), "budget-publish"));
        var version = published.Result!.Publication!.VersionId;
        var time = BindingTime();
        var submitter = Guid.NewGuid();
        const string kind = BudgetKind;
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_approval_binding_v2.registrations(tenant_id,environment_id,biz_type,subject_kind,owner,revision,snapshot_schema,snapshot_fields,enabled,service_principal,audience,fixed_route,evidence_mode)
                VALUES ({h.Tenant},{ScopeEnvironment},{BudgetBizType},{kind},{BudgetOwner},{Guid.NewGuid()},{BudgetSnapshotSchema},'[]',true,{submitter},'CP6.Services',{BudgetDecisionRoute},'DEMO')
                """);
            var bound = await binding.SaveAsync(null, null, BindingBytes(BindingInput(version, time) with
            { BizType = BudgetBizType, SubjectKind = kind, DetailRoute = "/fin/budget" }));
            Assert.Equal(BudgetOwner, bound.Result.Owner);
        }

        var ledger = Guid.NewGuid();
        var scope = new FinanceScopeV1(ScopeEnvironment.ToString("D"), h.Tenant, "SIMULATED-BUDGET-LEGAL", "SIMULATED-BUDGET-LEDGER", "REAL");
        var day = BudgetApprovalDate;
        var tenant = h.Tenant;
        var db = h.Db;
        var actor = SimulatedBudgetPermission.ForUser(h.User);
        var anchor = Guid.NewGuid();
        var planning = new BudgetDraftSourcesV1.PlanningPolicyEvidence(scope, "CNY", 2, "HALF_UP", false);
        var policyDigest = MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new { anchor, policy = planning }));
        var policy = new BudgetApprovalPolicyV1(1, 2, "HALF_UP", policyDigest);
        var policyPayload = ApprovalCanonicalV2.Bytes(policy);
        var policyHash = ApprovalCanonicalV2.Hash(policyPayload);
        const string policyId = "SIMULATED-BUDGET-APPROVAL";

        var receiveService = Guid.NewGuid();
        var receiptService = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({h.Tenant},{ledger},{scope.EnvironmentId},'REAL',{scope.LegalEntityKey},{scope.LedgerKey},'CNY',{BudgetApprovalDate});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({h.Tenant},{ledger},{h.User}),({h.Tenant},{ledger},{reviewer});
            INSERT INTO cp6_budget_approval_v1.policies(environment_id,tenant_id,ledger_id,subject_kind,id,version,payload,digest)
            VALUES ({ScopeEnvironment},{h.Tenant},{ledger},{BudgetKind},{policyId},'1',{policyPayload},{policyHash});
            INSERT INTO cp6_budget_approval_v1.policy_heads(environment_id,tenant_id,ledger_id,subject_kind,id,version)
            VALUES ({ScopeEnvironment},{h.Tenant},{ledger},{BudgetKind},{policyId},'1');
            INSERT INTO cp6_budget_approval_fact_v1.registrations(environment_id,tenant_id,principal_id,revision,enabled,can_receive,can_query,evidence_mode)
            VALUES ({ScopeEnvironment},{h.Tenant},{receiveService},{Guid.NewGuid()},true,true,true,'DEMO');
            INSERT INTO cp6_approval_receipt_v2.registrations(environment_id,tenant_id,principal_id,owner,revision,enabled,can_receive,can_query,can_recover,evidence_mode)
            VALUES ({ScopeEnvironment},{h.Tenant},{receiptService},{BudgetOwner},{Guid.NewGuid()},true,true,true,false,'DEMO');
            """);
        var calendar = await MakeBudgetCalendar(db, 2027);
        db.GlAccounts.AddRange(new GlAccount { Code = "SIM-A", Name = "隔离模拟费用", Type = AccountType.Expense,
            StandardScheme = "CN-GAAP", NormalSide = AccountSide.Debit },
            new GlAccount { Code = "SIM-CASH", Name = "隔离模拟现金", Type = AccountType.Asset,
                StandardScheme = "CN-GAAP", NormalSide = AccountSide.Debit });
        if (secondExpense) db.GlAccounts.Add(new GlAccount { Code = "SIM-B", Name = "第二模拟费用",
            Type = AccountType.Expense, StandardScheme = "CN-GAAP", NormalSide = AccountSide.Debit });
        await db.SaveChangesAsync();
        var owner = BudgetOwnerFor(db, h.User);
        var versionId = Guid.NewGuid();
        var root = Guid.NewGuid();
        var cmd = new BudgetSubmitV1(Guid.NewGuid(), BudgetDraftRulesV1.Rv(versionId, 1), "隔离模拟送审");
        BudgetCommandResultV1 pending;
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from,policy_revision)
                VALUES ({tenant},{ledger},'CN-GAAP','SIMULATED',ARRAY['REVENUE','EXPENSE'],ARRAY['CNY'],true,{day},{anchor});
                """);
            await new MainOwnerOperationJournalV1(db).Store(BudgetDraftSourcesV1.PlanningPolicyOwner,
                BudgetDraftSourcesV1.PlanningPolicyContract, anchor, h.User, [1], planning, [ledger, Guid.NewGuid()], new { simulated = true }, default);
            var account = await AddAccount("SIM-A", AccountType.Expense);
            await AddAccount("SIM-CASH", AccountType.Asset);
            var frame = await owner.Open(actor, ledger, scope.EnvironmentId, default);
            var approved = await owner.CreationContext(frame, 2027, default);
            var budgetPolicy = new BudgetPlanningPolicyV1(scope, "CNY", 2, "HALF_UP", false, policyDigest);
            var spread = ytd ? new BudgetSpreadInputV1("MANUAL", PeriodAmounts: calendar.Periods.Select((id, index) =>
                new BudgetPeriodValueV1(id, index == 0 ? "100.00" : "0.00")).ToArray()) : new("EVEN", "1200.00");
            var line = BudgetDraftRulesV1.Line(Guid.NewGuid(), new(account, null, null), spread,
                calendar.Periods, null, budgetPolicy, "BLOCK", ytd ? "YTD" : "PERIOD");
            var lines = new List<BudgetDraftLineV1> { line };
            if (secondExpense)
            {
                var another = await AddAccount("SIM-B", AccountType.Expense);
                lines.Add(line with { Id = Guid.NewGuid(), Bucket = new(another, null, null) });
            }
            var body = new BudgetVersionBodyV1("SIMULATED 草稿", approved, lines.ToArray(), budgetPolicy);
            Assert.True(await frame.Store.CreateRoot(new(root, calendar.Id, 2027, "SIMULATED 预算", "CNY"), default));
            await frame.Store.CreateVersion(root, versionId, h.User, body, default);
            await transaction.CommitAsync();
        }
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var frame = await owner.Open(actor, ledger, scope.EnvironmentId, default);
            pending = await owner.Submit(frame, ScopeEnvironment, versionId, cmd, default);
            Assert.Equal("PENDING_REVIEW", pending.Outcome);
            await transaction.CommitAsync();
        }
        var payload = await h.Db.Database.SqlQuery<byte[]>($"SELECT payload AS \"Value\" FROM cp6_budget_approval_v1.outbox WHERE tenant_id={h.Tenant}").SingleAsync();
        var original = ApprovalSubmissionWireV2.Parse(payload).Value;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_budget_approval_fact_v1.subject_grants(environment_id,tenant_id,principal_id,submission_id,revision,enabled,can_receive,can_query)
            VALUES ({ScopeEnvironment},{h.Tenant},{receiveService},{original.SubmissionId},{Guid.NewGuid()},true,true,true);
            """);
        var submitAuthority = new IntakeAuthority(new(ScopeEnvironment, h.Tenant, submitter, "SIMULATED-BUDGET-SUBMITTER", "CP6.Services", "1", true, "DEMO"));
        var receiveAuthority = new IntakeAuthority(new(ScopeEnvironment, h.Tenant, receiveService, "SIMULATED-OA-DECISION", "CP6.Services", "1", true, "DEMO"));
        var receiptAuthority = new IntakeAuthority(new(ScopeEnvironment, h.Tenant, receiptService, "SIMULATED-BUDGET-RECEIPT", "CP6.Services", "1", true, "DEMO"));
        var fence = ScopeFence(h);
        var proof = new SimulatedBudgetPermission(h.User);
        var tool = ToolApproval(h);
        var intake = new ApprovalIntakeOwnerV2(h.Db, fence, submitAuthority, tool, flows, new(tool, budget: new(h.Db, fence, owner, proof, proof)))
        { ReceiveClock = () => time.AddSeconds(1) };
        return new(ledger, versionId, reviewer, cmd, original, payload, owner, intake,
            new(db, fence, receiveAuthority, new(db, fence), BudgetApprovalProtection), submitAuthority, receiptAuthority, receiveAuthority, pending);

        async Task<FinancialSourceRefV1> AddAccount(string code, AccountType type)
        {
            var id = Guid.NewGuid();
            var release = Guid.NewGuid();
            var decision = Guid.NewGuid();
            var gl = new GlAccountWorkflowStoreV1(db);
            const string empty = "{}";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.roots(tenant_id,ledger_id,id,code,control_state)
                VALUES ({tenant},{ledger},{id},{code},'ENABLED')
                """);
            var version = await gl.AppendVersion(ledger, id, actor.UserId,
                new GlAccountContentV1("SIMULATED " + code, (int)type, 1, null, "POSTABLE", false, null, false, null,
                    new("BASE_ONLY", []), day, null), default);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.decisions(tenant_id,ledger_id,root_id,id,kind,reviewer,snapshot)
                VALUES ({tenant},{ledger},{id},{decision},'APPROVE',{Guid.NewGuid()},{empty});
                INSERT INTO cp6_fin_gl_v1.timelines(tenant_id,ledger_id,root_id,revision,release_id,version_id,decision_id,release_proof)
                VALUES ({tenant},{ledger},{id},1,{release},{version.Id},{decision},{empty});
                INSERT INTO cp6_fin_gl_v1.segments(tenant_id,ledger_id,root_id,revision,valid_from,version_id,release_id)
                VALUES ({tenant},{ledger},{id},1,{day},{version.Id},{release});
                UPDATE cp6_fin_gl_v1.roots SET timeline_revision=1 WHERE (tenant_id,ledger_id,id)=({tenant},{ledger},{id});
                """);
            return new("FIN-MASTER", id, version.Id.ToString("D"), version.Digest, "FIN_MASTER_VERSION");
        }
    }

    private static async Task<(Guid Id, Guid[] Periods)> MakeBudgetCalendar(CP6Context db, int year)
    {
        var periods = new List<FiscalPeriod>();
        for (var month = 1; month <= 12; month++)
            periods.Add(await SimulatedFiscalCalendar.PrepareAsync(db, new DateTime(year, month, 1)));
        var first = periods[0];
        var calendar = Guid.NewGuid();
        var fact = Guid.NewGuid();
        await using var tx = await db.Database.BeginTransactionAsync();
        await new MainOwnerOperationJournalV1(db).Store(FiscalCalendarOpeningV1.Owner, FiscalCalendarOpeningV1.Contract,
            first.Id, Guid.NewGuid(), [1], new FiscalCalendarOpeningV1.Approval(db.CurrentTenantId, calendar, first.Id,
                DateOnly.FromDateTime(first.PeriodStart), fact), [first.Id, fact], new { simulated = true }, default);
        await tx.CommitAsync();
        return (calendar, periods.Select(period => period.Id).ToArray());
    }

    private async Task<ApprovalDecisionWireV2.Parsed> BudgetVote(Harness h, BudgetApprovalFixture f, string decision = "reject")
    {
        var accepted = await f.Intake.SubmitAsync(f.Raw);
        Assert.Equal(f.Original.SubmissionId, accepted.Ack.SubmissionId);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_receipt_v2.subject_grants(environment_id,tenant_id,principal_id,submission_id,owner,revision,enabled,can_receive,can_query,can_recover)
            VALUES ({ScopeEnvironment},{h.Tenant},{f.ReceiptService.Identity.Principal},{f.Original.SubmissionId},{BudgetOwner},{Guid.NewGuid()},true,true,true,false);
            """);
        Assert.Equal("RUNNING", (await Starter(h).RunAsync(h.Tenant)).State);
        var reviewer = DecisionActor(h, f.Reviewer);
        var proof = new SimulatedBudgetPermission(f.Reviewer);
        var fence = ScopeFence(h);
        var tool = ToolApproval(h);
        var owner = new ApprovalTaskDecisionOwnerV2(h.Db, fence, TaskAuthority(reviewer), tool,
            new(tool, budget: new(h.Db, fence, f.Owner, proof, proof)));
        var task = await h.Db.Wf_FlowTasks.AsNoTracking().SingleAsync(x => x.AssigneeId == f.Reviewer && x.Status == 0);
        var view = await owner.ContextAsync(task.Id);
        var result = await owner.DecideAsync(task.Id, new(Guid.NewGuid(), decision, "隔离模拟审批意见", view.TaskRowVersion,
            view.InstanceRowVersion), null, "\"" + view.TaskRowVersion + "\"");
        Assert.NotNull(result.Result.DecisionId);
        return ApprovalDecisionWireV2.Parse(await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_approval_decision_v2.outbox WHERE tenant_id={h.Tenant} AND consumer_owner={BudgetOwner}
                AND submission_id={f.Original.SubmissionId}
            """).SingleAsync());
    }

    private static async Task DeliverBudgetDecision(Harness harness, BudgetApprovalFixture fixture)
    {
        var identity = fixture.ReceiveService.Identity;
        var route = new ApprovalDecisionDeliveryRouteV2(identity.Environment, identity.Tenant, identity.Principal,
            identity.Client, "https://simulated-issuer.invalid", "https://simulated-budget.invalid", "1", "DEMO", BudgetOwner);
        var transport = new DecisionTransport(route, async (id, bytes, query, ct) =>
        {
            Assert.Null(harness.Db.Database.CurrentTransaction);
            var response = query ? await fixture.Receiver.ReadAsync(id, ct) : await fixture.Receiver.ReceiveAsync(bytes, ct);
            return new(response.Status, ApprovalCanonicalV2.Bytes(response.Body));
        });
        var worker = new ApprovalDecisionDeliveryV2(harness.Db, ScopeFence(harness), transport, BudgetOwner);
        Assert.Equal("PENDING_VALIDATION", (await worker.RunAsync(harness.Tenant)).State);
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_approval_delivery_v2.delivery due
            SET lease_until=clock_timestamp()-interval '1 second',next_attempt=clock_timestamp()-interval '1 second'
            FROM cp6_approval_decision_v2.outbox original
            WHERE (original.environment_id,original.tenant_id,original.id)=(due.environment_id,due.tenant_id,due.outbox_id)
              AND due.tenant_id={harness.Tenant} AND original.submission_id={fixture.Original.SubmissionId}
              AND due.state='PENDING_VALIDATION'
            """);
        Assert.Equal("RECEIVED", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal((2, 1), (transport.Queries, transport.Posts));
    }

    private static async Task<BudgetCommandResultV1> ApplyBudget(Harness harness, BudgetApprovalFixture fixture,
        BudgetActivationV1 command, CommitFault? fault = null)
    {
        var actor = SimulatedBudgetPermission.ForUser(harness.User);
        await using var transaction = await harness.Db.Database.BeginTransactionAsync();
        var frame = await fixture.Owner.Open(actor, fixture.Ledger, ScopeEnvironment.ToString("D"), default);
        var result = await fixture.Owner.Apply(frame, ScopeEnvironment, fixture.Version, command, default);
        if (fault is not null) fault.Armed = true;
        await transaction.CommitAsync();
        return result;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_two_approved_versions_compete_for_one_active_head_loser_is_412()
    {
        await using var harness = await Seed();
        var first = await SetupBudgetApproval(harness);
        var firstDecision = await BudgetVote(harness, first, "approve");
        await DeliverBudgetDecision(harness, first);
        var version = Guid.NewGuid();
        var actor = SimulatedBudgetPermission.ForUser(harness.User);
        var db = harness.Db;
        var environment = ScopeEnvironment.ToString("D");
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var frame = await first.Owner.Open(actor, first.Ledger, environment, default);
            var source = await frame.Store.FindVersion(first.Version, first.Pending.Revision, default);
            var body = System.Text.Json.JsonSerializer.Deserialize<BudgetVersionBodyV1>(source!.Body)!;
            await frame.Store.CreateVersion(first.Pending.RootId, version, harness.User, body with { Name = "隔离模拟第二版" }, default);
            await transaction.CommitAsync();
        }
        var submit = new BudgetSubmitV1(Guid.NewGuid(), BudgetDraftRulesV1.Rv(version, 1), "第二版送审");
        BudgetCommandResultV1 pending;
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var frame = await first.Owner.Open(actor, first.Ledger, environment, default);
            pending = await first.Owner.Submit(frame, ScopeEnvironment, version, submit, default);
            await transaction.CommitAsync();
        }
        var store = new BudgetApprovalStoreV1(db, ScopeEnvironment);
        var frozen = await store.Submission(pending.SubmissionId!.Value, default);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_budget_approval_fact_v1.subject_grants(environment_id,tenant_id,principal_id,submission_id,
                revision,enabled,can_receive,can_query)
            VALUES ({ScopeEnvironment},{harness.Tenant},{first.ReceiveService.Identity.Principal},{frozen!.Id},{Guid.NewGuid()},true,true,true)
            """);
        var second = first with { Version = version, Original = frozen.Original().Value, Submit = submit, Pending = pending, Raw = frozen.Payload };
        var secondDecision = await BudgetVote(harness, second, "approve");
        await DeliverBudgetDecision(harness, second);
        var results = await Task.WhenAll(Activate(first, firstDecision.Value.DecisionId), Activate(second, secondDecision.Value.DecisionId));
        Assert.Equal(new[] { 200, 412 }, results.Order().ToArray());
        Assert.Contains((await store.Active(first.Ledger, first.Pending.RootId, default))!.Value,
            new[] { first.Original.SubmissionId, second.Original.SubmissionId });

        async Task<int> Activate(BudgetApprovalFixture fixture, Guid decision)
        {
            await using var participant = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
            await using var transaction = await participant.Database.BeginTransactionAsync();
            var owner = BudgetOwnerFor(participant, harness.User);
            var frame = await owner.Open(actor, fixture.Ledger, environment, default);
            try
            {
                await owner.Apply(frame, ScopeEnvironment, fixture.Version, new(Guid.NewGuid(), fixture.Original.SubmissionId,
                    decision, fixture.Pending.Rv!, null, "模拟竞争"), default);
                await transaction.CommitAsync();
                return 200;
            }
            catch (OrderPriceCorrectionException error) when (error.Message == "BUDGET_ACTIVE_STALE")
            {
                await transaction.RollbackAsync();
                return error.Status;
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_registered_automatic_post_with_unknown_mapping_never_takes_legacy_bypass()
    {
        await using var harness = await Seed();
        var db = harness.Db;
        var debit = new GlAccount { Code = "SIM-D", Name = "隔离模拟费用", Type = AccountType.Expense, IsActive = true };
        var credit = new GlAccount { Code = "SIM-C", Name = "隔离模拟现金", Type = AccountType.Asset, IsActive = true };
        db.GlAccounts.AddRange(debit, credit);
        await db.SaveChangesAsync();
        await SetupBudgetApproval(harness);
        var service = new JournalEntryService(db, new FiscalPeriodService(db, 1), new FinSequenceService(db));
        var entry = new JournalEntry
        {
            Id = Guid.NewGuid(), No = "SIM-BUDGET-AUTO", VoucherDate = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue),
            Source = VoucherSource.AP, Lines = [new() { AccountId = debit.Id, Debit = 60m }, new() { AccountId = credit.Id, Credit = 60m }],
        };
        var result = await service.AutoPostAsync(entry);
        Assert.Equal("BUDGET_LEGACY_SCOPE_UNPROVEN", result.Code);
        Assert.False(await db.JournalEntries.AnyAsync(row => row.Id == entry.Id));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_approval_does_not_activate_and_lost_commit_reply_returns_the_same_receipt()
    {
        var fault = new CommitFault();
        await using var harness = await Seed(fault);
        var fixture = await SetupBudgetApproval(harness);
        var decision = await BudgetVote(harness, fixture, "approve");
        await DeliverBudgetDecision(harness, fixture);
        var actor = SimulatedBudgetPermission.ForUser(harness.User);
        var command = new BudgetActivationV1(Guid.NewGuid(), fixture.Original.SubmissionId, decision.Value.DecisionId,
            fixture.Pending.Rv!, null, "独立激活预算");
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            var frame = await fixture.Owner.Open(actor, fixture.Ledger, ScopeEnvironment.ToString("D"), default);
            var review = await fixture.Owner.Review(frame, ScopeEnvironment, fixture.Version, default);
            Assert.Equal(("APPROVED", "NOT_APPLIED"), (review.Approval, review.Application));
            Assert.Null(review.Active);
            var result = await fixture.Owner.Apply(frame, ScopeEnvironment, fixture.Version, command, default);
            Assert.Equal("BUDGET_ACTIVATED", result.Outcome);
            await transaction.RollbackAsync();
        }
        await Assert.ThrowsAsync<IOException>(() => ApplyBudget(harness, fixture, command, fault));
        var replay = await ApplyBudget(harness, fixture, command);
        await using var read = await harness.Db.Database.BeginTransactionAsync();
        var book = await fixture.Owner.Open(actor, fixture.Ledger, ScopeEnvironment.ToString("D"), default);
        var active = await fixture.Owner.Review(book, ScopeEnvironment, fixture.Version, default);
        Assert.Equal(fixture.Original.SubmissionId, active.Active);
        Assert.Equal("APPLIED", active.Application);
        Assert.NotNull(active.ReceiptId);
        Assert.NotNull(active.AppliedAt);
        Assert.Equal((active.ReceiptId, active.AppliedAt), (replay.ReceiptId, replay.AppliedAt));
        Assert.Equal(replay, await fixture.Owner.CommandOriginal(book, "activate", command.CommandId, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_rejected_decision_second_receipt_first_recovers_the_exact_chain()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness);
        var decision = await BudgetVote(harness, fixture);
        await DeliverBudgetDecision(harness, fixture);
        var fact = await new BudgetApprovalStoreV1(harness.Db, ScopeEnvironment).CommittedDecision(fixture.Original.SubmissionId, default);
        var stream = fact!.Stream;
        var originalPolicy = decision.Value.Policy.Ref;
        const string replacement = "SIMULATED-BUDGET-RECOVERY-POLICY";
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_budget_approval_v1.policies(environment_id,tenant_id,ledger_id,subject_kind,id,version,owner,payload,digest)
            SELECT environment_id,tenant_id,ledger_id,subject_kind,{replacement},version,owner,payload,digest
            FROM cp6_budget_approval_v1.policies WHERE (environment_id,tenant_id,ledger_id,subject_kind,id,version)
            =({ScopeEnvironment},{harness.Tenant},{fixture.Ledger},{BudgetKind},{originalPolicy.Id},{originalPolicy.Version});
            """);

        await SetPolicy(replacement);
        Assert.Equal("BUDGET_APPROVAL_POLICY_STALE", (await Apply()).Outcome);
        var first = Assert.IsType<ApprovalApplicationFoundV2>(await fixture.Receiver.ApplicationAsync(stream)).Receipt;
        Assert.Equal(("1", "BLOCKED", (Guid?)null), (first.ReceiptRevision, first.Application, first.PreviousReceiptId));
        await SetPolicy(originalPolicy.Id);
        Assert.Equal("BUDGET_REJECTED", (await Apply()).Outcome);
        var second = Assert.IsType<ApprovalApplicationFoundV2>(await fixture.Receiver.ApplicationAsync(stream)).Receipt;
        Assert.Equal(("2", "APPLIED", "BUDGET_REJECTED", (Guid?)first.ReceiptId),
            (second.ReceiptRevision, second.Application, second.OutcomeCode, second.PreviousReceiptId));

        var identity = fixture.ReceiptService.Identity;
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_approval_receipt_v2.registrations SET can_recover=true,revision={Guid.NewGuid()}
            WHERE (environment_id,tenant_id,principal_id)=({ScopeEnvironment},{harness.Tenant},{identity.Principal});
            UPDATE cp6_approval_receipt_v2.subject_grants SET can_recover=true,revision={Guid.NewGuid()}
            WHERE (environment_id,tenant_id,principal_id,submission_id)=({ScopeEnvironment},{harness.Tenant},{identity.Principal},{fixture.Original.SubmissionId});
            INSERT INTO cp6_budget_approval_fact_v1.registrations(environment_id,tenant_id,principal_id,revision,enabled,can_receive,can_query,evidence_mode)
            VALUES ({ScopeEnvironment},{harness.Tenant},{identity.Principal},{Guid.NewGuid()},true,false,true,'DEMO');
            INSERT INTO cp6_budget_approval_fact_v1.subject_grants(environment_id,tenant_id,principal_id,submission_id,revision,enabled,can_receive,can_query)
            VALUES ({ScopeEnvironment},{harness.Tenant},{identity.Principal},{fixture.Original.SubmissionId},{Guid.NewGuid()},true,false,true);
            """);
        var fence = ScopeFence(harness);
        var ingestion = new ApprovalReceiptIngestionV2(harness.Db, fence, fixture.ReceiptService);
        var delivered = await ingestion.ReceiveAsync(ApprovalCanonicalV2.Bytes(second));
        Assert.Equal(202, delivered.Status);
        var pending = Assert.IsType<ApprovalReceiptPendingV2>(delivered.Body);
        Assert.Equal(("0", "1"), (pending.HighestContinuousRevision, pending.ExpectedNextRevision));

        var chainReader = new BudgetApprovalFactReceiverV1(harness.Db, fence, fixture.ReceiptService, new(harness.Db, fence), BudgetApprovalProtection);
        var route = new ApprovalDecisionDeliveryRouteV2(identity.Environment, identity.Tenant, identity.Principal,
            identity.Client, "https://simulated-issuer.invalid", "https://simulated-budget.invalid", "1", identity.EvidenceMode, BudgetOwner);
        var transport = new ReceiptChainTransport(route, async (id, after, limit, cursor, ct) =>
        {
            Assert.Null(harness.Db.Database.CurrentTransaction);
            var page = await chainReader.ChainAsync(id, after, limit, cursor, ct);
            return new(200, BudgetApprovalFactReceiverV1.ResponseBytes(page));
        });
        var recovery = new ApprovalReceiptRecoveryV2(harness.Db, fence, transport, BudgetOwner) { PageLimit = 1 };
        Assert.Equal("RECOVERED", (await recovery.RunAsync(harness.Tenant)).State);
        Assert.Collection(transport.Queries,
            query => Assert.Equal(("0", (string?)null), query),
            query => { Assert.Equal("0", query.After); Assert.NotNull(query.Cursor); });

        var history = await harness.Db.Database.SqlQuery<Guid>($"""
            SELECT receipt_id AS "Value" FROM cp6_approval_receipt_v2.history
            WHERE (environment_id,tenant_id,stream_id)=({ScopeEnvironment},{harness.Tenant},{stream}) ORDER BY revision
            """).ToArrayAsync();
        Assert.Equal(new[] { first.ReceiptId, second.ReceiptId }, history);
        var current = await ingestion.CurrentAsync(stream);
        Assert.Equal("2", current.HighestContinuousRevision);
        Assert.False(current.PendingGap);
        Assert.Equal(second, current.Receipt);

        Task SetPolicy(string id) => harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_budget_approval_v1.policy_heads SET id={id}
            WHERE (environment_id,tenant_id,ledger_id,subject_kind)=({ScopeEnvironment},{harness.Tenant},{fixture.Ledger},{BudgetKind});
            """);
        Task<BudgetCommandResultV1> Apply() => ApplyBudget(harness, fixture,
            new(Guid.NewGuid(), fixture.Original.SubmissionId, decision.Value.DecisionId, fixture.Pending.Rv!, null, "回执补链"));
    }
}
