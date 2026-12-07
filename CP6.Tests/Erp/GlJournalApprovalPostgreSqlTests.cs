using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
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
    private static readonly DateOnly GlApprovalDate = new(2026, 11, 5);
    private static readonly EphemeralDataProtectionProvider GlApprovalProtection = new();

    private sealed class SimulatedGlPermission(Guid actor) : ICurrentPermissionContext, IPermissionAggregator
    {
        internal static UserPermissionContext ForUser(Guid id) => new()
        {
            UserId = id, MenuKeys = ["fin-journal"], ActionKeys = ["fin-journal:add", "fin-journal:prepare", "fin-journal:revise",
                "fin-journal:submit", "fin-journal:post", "fin-journal:review-decide", "fin-journal:review-withdraw", "fin-account:view"],
        };

        public Task<UserPermissionContext> GetAsync() => BuildAsync(actor);
        public Task<UserPermissionContext> BuildAsync(Guid id) => Task.FromResult(ForUser(id));
        public Task<UserPermissionContext> BuildAsync(Guid id, CancellationToken ct) => BuildAsync(id);
        public Task<UserPermissionContext> PrewarmAsync(Guid id) => BuildAsync(id);
        public void Invalidate(Guid id) { }
        public void InvalidateByRole(int id) { }
    }

    private sealed class SimulatedGlApprovalSource(GlSourceOriginalV1 original) : IGlSourceOriginalOwnerV1, IGlAccountingPolicyOwnerV1
    {
        public string Owner => "Finance Costing";
        internal bool Readable { get; set; } = true;
        public Task<GlSourceOriginalV1?> ResolveInUowAsync(CP6.Core.EFDbContext.CP6Context db, GlSourceEnvelopeV1 value, CancellationToken ct)
            => Task.FromResult<GlSourceOriginalV1?>(original);
        public Task<bool> CanReadInUowAsync(CP6.Core.EFDbContext.CP6Context db, GlSourceEnvelopeV1 value, Guid actor, CancellationToken ct)
            => Task.FromResult(Readable);
        public Task<GlPolicyAdoptionV1?> PinInUowAsync(CP6.Core.EFDbContext.CP6Context db, Guid ledger,
            GlSourceEnvelopeV1 envelope, GlSourceOriginalV1 input, CancellationToken ct)
            => Task.FromResult<GlPolicyAdoptionV1?>(input == original ? new(_ => Task.FromResult(true)) : null);
    }

    private sealed record GlApprovalFixture(Guid Ledger, Guid Journal, Guid Event, Guid Reviewer, GlApprovalSubmitV1 Submit,
        ApprovalSubmitCommandV2 Original, byte[] Raw, GlSourceApplication Owner, ApprovalIntakeOwnerV2 Intake,
        GlApprovalFactReceiverV1 Receiver, IntakeAuthority SubmitService, IntakeAuthority ReceiptService, SimulatedGlApprovalSource Source);

    private sealed class SimulatedGlSubmissionTransport(GlApprovalFixture fixture) : IToolApprovalDeliveryTransportV1
    {
        internal int Sends { get; private set; }
        internal int Queries { get; private set; }
        public ToolApprovalDeliveryRouteV1? Route(Guid tenant)
        {
            var s = fixture.SubmitService.Identity;
            return tenant == s.Tenant ? new(s.Environment, s.Tenant, s.Principal, s.Client,
                "https://simulated-issuer.invalid", "https://simulated-oa.invalid", "1", "DEMO") : null;
        }

        public async Task<ToolApprovalDeliveryResponseV1> SendAsync(ToolApprovalDeliveryRouteV1 route,
            Guid command, byte[] original, bool query, CancellationToken ct)
        {
            if (!query)
            {
                Sends++;
                await fixture.Intake.SubmitAsync(original, ct);
                throw new HttpRequestException("隔离模拟 OA 提交后回包丢失");
            }
            Queries++;
            try { return new(200, ApprovalCanonicalV2.Bytes(await fixture.Intake.OriginalAsync(command, ct))); }
            catch (ScopeAuthorizationExceptionV1 error) when (error.Status == 404) { return new(404, []); }
        }
    }

    private async Task<GlApprovalFixture> SetupGlApproval(Harness h, PeriodStatus periodStatus = PeriodStatus.Open)
    {
        var (binding, flows, initial) = await PrepareBinding(h);
        var reviewer = Guid.NewGuid();
        h.Db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "隔离模拟 GL 审批角色" });
        h.Db.Sys_Users.Add(new() { Id = reviewer, TenantId = h.Tenant, UserName = "SIMULATED-GL-REVIEWER", RoleId = 73, Enable = true });
        await h.Db.SaveChangesAsync();
        await TaskPermission(h, reviewer);
        await EngineeringAction(h, "oa-inbox", "query");
        foreach (var code in new[] { "prepare", "submit", "post", "review-decide", "review-withdraw" })
            await EngineeringAction(h, "fin-journal", code);
        h.Db.ChangeTracker.Clear();
        var head = await flows.ReadHeadAsync("binding-flow");
        var draft = await flows.CreateNextDraftAsync("binding-flow", NextDraftCommand(head.Version, initial, "gl-next"));
        var edit = await flows.SaveAsync("binding-flow", AuthoringCommand("gl-flow", draft.ResourceVersion, "隔离模拟 GL 审批", StartSchema));
        var published = await flows.PublishAsync("binding-flow", PublicationCommand(await Preview(flows, "binding-flow", edit), "gl-publish"));
        var version = published.Result!.Publication!.VersionId;
        var time = BindingTime();
        var submitter = Guid.NewGuid();
        foreach (var kind in new[] { GlJournalKind, GlReversalKind })
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_approval_binding_v2.registrations(tenant_id,environment_id,biz_type,subject_kind,owner,revision,snapshot_schema,snapshot_fields,enabled,service_principal,audience,fixed_route,evidence_mode)
                VALUES ({h.Tenant},{ScopeEnvironment},{GlBizType},{kind},{GlOwner},{Guid.NewGuid()},{GlSnapshotSchema},'[]',true,{submitter},'CP6.Services',{GlDecisionRoute},'DEMO')
                """);
            var bound = await binding.SaveAsync(null, null, BindingBytes(BindingInput(version, time) with
            { BizType = GlBizType, SubjectKind = kind, DetailRoute = "/fin/journal" }));
            Assert.Equal(GlOwner, bound.Result.Owner);
        }

        var ledger = Guid.NewGuid();
        var scope = new FinanceScopeV1(ScopeEnvironment.ToString("D"), h.Tenant, "SIMULATED-GL-LEGAL", "SIMULATED-GL-LEDGER", "REAL");
        var accounting = new CostPolicyRefV1("FinancePolicy", "SIMULATED-GL-ACCOUNTING", "1", new('b', 64), "ACCOUNTING_POLICY");
        var policy = new GlApprovalPolicyV1(1, 8, "HALF_UP", accounting.Digest);
        var policyPayload = ApprovalCanonicalV2.Bytes(policy);
        var policyHash = ApprovalCanonicalV2.Hash(policyPayload);
        const string policyId = "SIMULATED-GL-APPROVAL";
        var policyRef = new ApprovalPolicyV2(new("FinancePolicy", policyId, "1"), "1", new("sha256", "CANONICAL-JSON-1", policyHash));
        var receiveService = Guid.NewGuid();
        var receiptService = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({h.Tenant},{ledger},{scope.EnvironmentId},'REAL',{scope.LegalEntityKey},{scope.LedgerKey},'CNY',{GlApprovalDate});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({h.Tenant},{ledger},{h.User}),({h.Tenant},{ledger},{reviewer});
            INSERT INTO cp6_gl_approval_v1.policies(environment_id,tenant_id,ledger_id,subject_kind,id,version,payload,digest)
            VALUES ({ScopeEnvironment},{h.Tenant},{ledger},{GlJournalKind},{policyId},'1',{policyPayload},{policyHash});
            INSERT INTO cp6_gl_approval_v1.policy_heads(environment_id,tenant_id,ledger_id,subject_kind,id,version)
            VALUES ({ScopeEnvironment},{h.Tenant},{ledger},{GlJournalKind},{policyId},'1');
            INSERT INTO cp6_gl_approval_fact_v1.registrations(environment_id,tenant_id,principal_id,revision,enabled,can_receive,can_query,evidence_mode)
            VALUES ({ScopeEnvironment},{h.Tenant},{receiveService},{Guid.NewGuid()},true,true,true,'DEMO');
            INSERT INTO cp6_approval_receipt_v2.registrations(environment_id,tenant_id,principal_id,owner,revision,enabled,can_receive,can_query,can_recover,evidence_mode)
            VALUES ({ScopeEnvironment},{h.Tenant},{receiptService},{GlOwner},{Guid.NewGuid()},true,true,true,false,'DEMO');
            """);
        await SimulatedFiscalCalendar.PrepareAsync(h.Db, GlApprovalDate.ToDateTime(TimeOnly.MinValue), status: periodStatus);
        var source = ApprovalSource(scope, accounting, policyRef);
        var owner = new GlSourceApplication(h.Db, GlApprovalProtection, [source.Responder], policyOwner: source.Responder);
        var actor = SimulatedGlPermission.ForUser(h.User);
        var cmd = new GlApprovalSubmitV1(Guid.NewGuid(), 1, "隔离模拟 AUTO 完整计划送审");
        Guid journal;
        Guid evt;
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var received = await owner.ReceiveInUowAsync(new(h.User, scope, source.Responder.Owner), source.Raw, default);
            evt = received.EventId!.Value;
            var book = await owner.OpenLedger(actor, ledger, scope.EnvironmentId, default);
            await owner.PrepareInUowAsync(book, actor, evt, new(Guid.NewGuid(), 0, received.ReceiptId!.Value, accounting, "模拟准确计划"), default);
            var plan = await owner.EventOriginal(book, actor.UserId, evt, default);
            Assert.Equal("READY", plan.Readiness);
            journal = Assert.Single(plan.Legs).JournalId;
            await tx.CommitAsync();
        }

        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var book = await owner.OpenLedger(actor, ledger, scope.EnvironmentId, default);
            var pending = await owner.SubmitApprovalInUowAsync(book, actor, ScopeEnvironment, journal, cmd, default);
            Assert.Equal("PENDING_REVIEW", pending.State);
            await tx.CommitAsync();
        }
        var payload = await h.Db.Database.SqlQuery<byte[]>($"SELECT payload AS \"Value\" FROM cp6_gl_approval_v1.outbox WHERE tenant_id={h.Tenant}").SingleAsync();
        var original = ApprovalSubmissionWireV2.Parse(payload).Value;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_gl_approval_fact_v1.subject_grants(environment_id,tenant_id,principal_id,submission_id,revision,enabled,can_receive,can_query)
            VALUES ({ScopeEnvironment},{h.Tenant},{receiveService},{original.SubmissionId},{Guid.NewGuid()},true,true,true);
            """);
        var submitAuthority = new IntakeAuthority(new(ScopeEnvironment, h.Tenant, submitter, "SIMULATED-GL-SUBMITTER", "CP6.Services", "1", true, "DEMO"));
        var receiveAuthority = new IntakeAuthority(new(ScopeEnvironment, h.Tenant, receiveService, "SIMULATED-OA-DECISION", "CP6.Services", "1", true, "DEMO"));
        var receiptAuthority = new IntakeAuthority(new(ScopeEnvironment, h.Tenant, receiptService, "SIMULATED-GL-RECEIPT", "CP6.Services", "1", true, "DEMO"));
        var fence = ScopeFence(h);
        var proof = new SimulatedGlPermission(h.User);
        var tool = ToolApproval(h);
        var intake = new ApprovalIntakeOwnerV2(h.Db, fence, submitAuthority, tool, flows, new(tool, gl: new(h.Db, fence, owner, proof, proof)))
        { ReceiveClock = () => time.AddSeconds(1) };
        return new(ledger, journal, evt, reviewer, cmd, original, payload, owner, intake,
            new(h.Db, fence, receiveAuthority, new(h.Db, fence), GlApprovalProtection), submitAuthority, receiptAuthority, source.Responder);
    }

    private static (byte[] Raw, SimulatedGlApprovalSource Responder) ApprovalSource(FinanceScopeV1 scope,
        CostPolicyRefV1 accounting, ApprovalPolicyV2 approval)
    {
        var root = new CostPolicyRefV1("Finance Costing", "SIMULATED-GL-FACT", "1", new('e', 64), "SOURCE_FACT");
        var contract = new CostPolicyRefV1("FinancePolicy", "SIMULATED-GL-CONTRACT", "1", new('c', 64), "SOURCE_CONTRACT");
        var rule = new CostPolicyRefV1("FinancePolicy", "SIMULATED-WIP", "1", new('a', 64), "LEG_RULE");
        var map = new CostPolicyRefV1("FinancePolicy", "SIMULATED-WIP-MAP", "1", new('d', 64), "ACCOUNT_MAPPING");
        var amount = new GlSourceAmountV1("KNOWN", "CNY", "10.00000000", [root]);
        var envelope = new GlSourceEnvelopeV1("gl.source/1.0", scope, Guid.NewGuid(), root.Owner, root.Id, "LINE-1", root.Version,
            "隔离模拟单据", "COST_SETTLEMENT", root, [new("LINE-1", root.Version, root, "1.00000000", amount, amount, "ENTERPRISE_OWNED", [root])],
            "COMPLETE", GlApprovalDate, "CNY", accounting, contract, [new("SOURCE_FACT", root)], [], null, null, "");
        var source = JsonSerializer.SerializeToElement(envelope, GlSourceWireV1.Json);
        var payload = source.EnumerateObject().Where(prop => prop.Name != "payloadDigest").ToDictionary(prop => prop.Name, prop => prop.Value);
        var bytes = GlSourceWireV1.Bytes(envelope with { PayloadDigest = GlSourceWireV1.Hash(GlSourceWireV1.Bytes(payload)) });
        var (_, core) = GlSourceWireV1.Envelope(bytes);
        var interval = new FinancePolicyIntervalV1(GlApprovalDate, null);
        var allocation = new GlSourceAllocationV1("SIMULATED-LEG", root, "LINE-1", root.Version, "1.00000000", "10.00000000", "SOURCE_AMOUNT");
        GlPlannedLineV1 Line(string side) => new(side, map, side, "10.00000000", "10.00000000", "CNY", "1.000000000000", root, [allocation], null);
        return (bytes, new(new(core, accounting, contract, new(["COST_SETTLEMENT"], interval, "SIMULATED", "SIMULATED", 8,
            "CNY", 8, 12, "HALF_UP", "LINE", "NO_EFFECT", "OA_DECISION", approval,
            [new("WIP", [], rule, [map], ["SOURCE_FACT"])], [], contract, rule),
            new(root.Owner, "COST-GL-SOURCE-1", ["COST_SETTLEMENT"], interval, ["SOURCE_FACT"]),
            [new("WIP", amount, [map], null, [], [Line("DEBIT"), Line("CREDIT")])])));
    }

    private async Task<ApprovalDecisionWireV2.Parsed> GlVote(Harness h, GlApprovalFixture f, string decision = "reject")
    {
        var accepted = await f.Intake.SubmitAsync(f.Raw);
        Assert.Equal(f.Original.SubmissionId, accepted.Ack.SubmissionId);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_receipt_v2.subject_grants(environment_id,tenant_id,principal_id,submission_id,owner,revision,enabled,can_receive,can_query,can_recover)
            VALUES ({ScopeEnvironment},{h.Tenant},{f.ReceiptService.Identity.Principal},{f.Original.SubmissionId},{GlOwner},{Guid.NewGuid()},true,true,true,false);
            """);
        Assert.Equal("RUNNING", (await Starter(h).RunAsync(h.Tenant)).State);
        var reviewer = DecisionActor(h, f.Reviewer);
        var proof = new SimulatedGlPermission(f.Reviewer);
        var fence = ScopeFence(h);
        var tool = ToolApproval(h);
        var owner = new ApprovalTaskDecisionOwnerV2(h.Db, fence, TaskAuthority(reviewer), tool,
            new(tool, gl: new(h.Db, fence, f.Owner, proof, proof)));
        var task = await h.Db.Wf_FlowTasks.AsNoTracking().SingleAsync(x => x.AssigneeId == f.Reviewer && x.Status == 0);
        var view = await owner.ContextAsync(task.Id);
        var result = await owner.DecideAsync(task.Id, new(Guid.NewGuid(), decision, "隔离模拟审批意见", view.TaskRowVersion,
            view.InstanceRowVersion), null, "\"" + view.TaskRowVersion + "\"");
        Assert.NotNull(result.Result.DecisionId);
        return ApprovalDecisionWireV2.Parse(await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_approval_decision_v2.outbox WHERE tenant_id={h.Tenant} AND consumer_owner={GlOwner}
            """).SingleAsync());
    }

    private static async Task<GlLedgerV1> GlBook(Harness h, GlApprovalFixture f, UserPermissionContext actor) =>
        await f.Owner.OpenLedger(actor, f.Ledger, ScopeEnvironment.ToString("D"), default);

    private static Task<long> GlPosted(Harness h) => h.Db.Database.SqlQuery<long>($"""
        SELECT count(*) AS "Value" FROM cp6_fin_journal_v1.posted_legs WHERE tenant_id={h.Tenant}
        """).SingleAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP1115_actual_OA_reject_receipt_is_applied_without_posting_and_original_is_recoverable()
    {
        var lostCommit = new CommitFault();
        await using var h = await Seed(lostCommit);
        var f = await SetupGlApproval(h);
        var original = f.Original;
        var actor = SimulatedGlPermission.ForUser(h.User);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var book = await GlBook(h, f, actor);
            var replay = await f.Owner.SubmitApprovalInUowAsync(book, actor, ScopeEnvironment, f.Journal, f.Submit, default);
            Assert.Equal("PENDING_REVIEW", replay.State);
            Assert.Equal(replay, await f.Owner.CommandOriginal(book, actor, f.Submit.CommandId, default));
            await tx.CommitAsync();
        }
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_gl_approval_v1.outbox WHERE tenant_id={h.Tenant}").SingleAsync());
        var decision = await GlVote(h, f);
        Assert.Equal(200, (await f.Receiver.ReadAsync(decision.Value.EventId)).Status);
        Assert.Equal(202, (await f.Receiver.ReceiveAsync(decision.Canonical)).Status);
        Assert.Null(await new GlApprovalStoreV1(h.Db, ScopeEnvironment).Decision(original.SubmissionId, default));
        Assert.Equal(0, await GlPosted(h));
        var legacy = new JournalEntryService(h.Db, new FiscalPeriodService(h.Db, 1), new FinSequenceService(h.Db));
        var callback = new JournalApprovalCallback(legacy, h.Db);
        var callbackResult = await Assert.ThrowsAsync<InvalidOperationException>(() => callback.OnApprovedAsync(new()
        { BizType = GlBizType, BizId = f.Journal.ToString("D"), InstanceId = decision.Value.InstanceId, DecidedById = f.Reviewer }));
        Assert.StartsWith("凭证不存在", callbackResult.Message);
        Assert.Equal("E-FIN-130", (await legacy.PostAsync(f.Journal, "隔离模拟旧过账入口", f.Reviewer)).Code);
        var recorded = await f.Receiver.ReadAsync(decision.Value.EventId);
        var ack = Assert.IsType<ApprovalFactAckV2>(recorded.Body);
        Assert.Equal("RECORDED", ack.ReceiveState);
        Assert.Equal("NOT_APPLIED", ack.Application);
        Assert.Equal(0, await GlPosted(h));
        var commit = new GlApprovalApplyV1(Guid.NewGuid(), original.SubmissionId, decision.Value.DecisionId, 1,
            original.BusinessSubmittedRowVersion, "隔离模拟应用拒绝");
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var book = await GlBook(h, f, actor);
            var result = await f.Owner.ApplyApprovalInUowAsync(book, actor, ScopeEnvironment, f.Journal, commit, default);
            Assert.Equal("REJECTED", result.State);
            lostCommit.Armed = true;
            await Assert.ThrowsAsync<IOException>(() => tx.CommitAsync());
        }
        var found = Assert.IsType<ApprovalApplicationFoundV2>(await f.Receiver.ApplicationAsync(ack.ReceiptStreamId!.Value));
        Assert.Equal(("APPLIED", "JOURNAL_REJECTED", "1"), (found.Receipt.Application, found.Receipt.OutcomeCode, found.Receipt.ReceiptRevision));
        Assert.Equal(200, (await new ApprovalReceiptIngestionV2(h.Db, ScopeFence(h), f.ReceiptService)
            .ReceiveAsync(ApprovalCanonicalV2.Bytes(found.Receipt))).Status);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var book = await GlBook(h, f, actor);
            var status = await f.Owner.ApprovalStatus(book, actor, ScopeEnvironment, f.Journal, 1, default);
            Assert.Equal(("REJECTED", "REJECTED", "APPLIED"), (status.ApprovalState, status.BusinessState, status.Application));
            Assert.Equal("REJECTED", (await f.Owner.CommandOriginal(book, actor, commit.CommandId, default)).State);
            await tx.CommitAsync();
        }
        Assert.Equal(0, await GlPosted(h));
        await using var withdraw = await h.Db.Database.BeginTransactionAsync();
        var withdrawalBook = await GlBook(h, f, actor);
        var refused = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.WithdrawApprovalInUowAsync(withdrawalBook,
            actor, ScopeEnvironment, f.Journal, new(Guid.NewGuid(), original.SubmissionId, 1, "模拟应用胜出后撤回"), default));
        Assert.Equal((409, "GL_APPROVAL_WITHDRAW_CONFLICT"), (refused.Status, refused.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1115_second_gl_receipt_first_recovers_the_chain_and_rejection_in_oa()
    {
        await using var h = await Seed();
        var f = await SetupGlApproval(h);
        var decision = await GlVote(h, f);
        Assert.Equal(GlJournalKind, decision.Value.Subject.SubjectKind);
        Assert.Equal(202, (await f.Receiver.ReceiveAsync(decision.Canonical)).Status);
        var ack = Assert.IsType<ApprovalFactAckV2>((await f.Receiver.ReadAsync(decision.Value.EventId)).Body);
        var stream = Assert.IsType<Guid>(ack.ReceiptStreamId);
        var originalPolicy = decision.Value.Policy.Ref;
        const string replacement = "SIMULATED-GL-RECOVERY-POLICY";
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_gl_approval_v1.policies(environment_id,tenant_id,ledger_id,subject_kind,id,version,owner,payload,digest)
            SELECT environment_id,tenant_id,ledger_id,subject_kind,{replacement},version,owner,payload,digest
            FROM cp6_gl_approval_v1.policies WHERE (environment_id,tenant_id,ledger_id,subject_kind,id,version)
            =({ScopeEnvironment},{h.Tenant},{f.Ledger},{GlJournalKind},{originalPolicy.Id},{originalPolicy.Version});
            """);

        await SetPolicy(replacement);
        Assert.Equal("BLOCKED", (await Apply()).State);
        var first = Assert.IsType<ApprovalApplicationFoundV2>(await f.Receiver.ApplicationAsync(stream)).Receipt;
        Assert.Equal(("1", "BLOCKED", (Guid?)null), (first.ReceiptRevision, first.Application, first.PreviousReceiptId));
        await SetPolicy(originalPolicy.Id);
        Assert.Equal("REJECTED", (await Apply()).State);
        var second = Assert.IsType<ApprovalApplicationFoundV2>(await f.Receiver.ApplicationAsync(stream)).Receipt;
        Assert.Equal(("2", "APPLIED", "JOURNAL_REJECTED", (Guid?)first.ReceiptId),
            (second.ReceiptRevision, second.Application, second.OutcomeCode, second.PreviousReceiptId));

        var identity = f.ReceiptService.Identity;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_approval_receipt_v2.registrations SET can_recover=true,revision={Guid.NewGuid()}
            WHERE (environment_id,tenant_id,principal_id)=({ScopeEnvironment},{h.Tenant},{identity.Principal});
            UPDATE cp6_approval_receipt_v2.subject_grants SET can_recover=true,revision={Guid.NewGuid()}
            WHERE (environment_id,tenant_id,principal_id,submission_id)=({ScopeEnvironment},{h.Tenant},{identity.Principal},{f.Original.SubmissionId});
            INSERT INTO cp6_gl_approval_fact_v1.registrations(environment_id,tenant_id,principal_id,revision,enabled,can_receive,can_query,evidence_mode)
            VALUES ({ScopeEnvironment},{h.Tenant},{identity.Principal},{Guid.NewGuid()},true,false,true,'DEMO');
            INSERT INTO cp6_gl_approval_fact_v1.subject_grants(environment_id,tenant_id,principal_id,submission_id,revision,enabled,can_receive,can_query)
            VALUES ({ScopeEnvironment},{h.Tenant},{identity.Principal},{f.Original.SubmissionId},{Guid.NewGuid()},true,false,true);
            """);
        var fence = ScopeFence(h);
        var ingestion = new ApprovalReceiptIngestionV2(h.Db, fence, f.ReceiptService);
        var delivered = await ingestion.ReceiveAsync(ApprovalCanonicalV2.Bytes(second));
        Assert.Equal(202, delivered.Status);
        var pending = Assert.IsType<ApprovalReceiptPendingV2>(delivered.Body);
        Assert.Equal(("0", "1"), (pending.HighestContinuousRevision, pending.ExpectedNextRevision));

        var chainReader = new GlApprovalFactReceiverV1(h.Db, fence, f.ReceiptService, new(h.Db, fence), GlApprovalProtection);
        var route = new ApprovalDecisionDeliveryRouteV2(identity.Environment, identity.Tenant, identity.Principal,
            identity.Client, "https://simulated-issuer.invalid", "https://simulated-gl.invalid", "1", identity.EvidenceMode, GlOwner);
        var transport = new ReceiptChainTransport(route, async (id, after, limit, cursor, ct) =>
        {
            Assert.Null(h.Db.Database.CurrentTransaction);
            var page = await chainReader.ChainAsync(id, after, limit, cursor, ct);
            return new(200, GlApprovalFactReceiverV1.ResponseBytes(page));
        });
        var recovery = new ApprovalReceiptRecoveryV2(h.Db, fence, transport, GlOwner) { PageLimit = 1 };
        Assert.Equal("RECOVERED", (await recovery.RunAsync(h.Tenant)).State);
        Assert.Collection(transport.Queries,
            query => Assert.Equal(("0", (string?)null), query),
            query => { Assert.Equal("0", query.After); Assert.NotNull(query.Cursor); });

        var history = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT receipt_id AS "Value" FROM cp6_approval_receipt_v2.history
            WHERE (environment_id,tenant_id,stream_id)=({ScopeEnvironment},{h.Tenant},{stream}) ORDER BY revision
            """).ToArrayAsync();
        Assert.Equal(new[] { first.ReceiptId, second.ReceiptId }, history);
        var current = await ingestion.CurrentAsync(stream);
        Assert.Equal("2", current.HighestContinuousRevision);
        Assert.False(current.PendingGap);
        Assert.Equal(second, current.Receipt);
        Assert.Equal(0, await GlPosted(h));

        Task SetPolicy(string id) => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_gl_approval_v1.policy_heads SET id={id}
            WHERE (environment_id,tenant_id,ledger_id,subject_kind)=({ScopeEnvironment},{h.Tenant},{f.Ledger},{GlJournalKind});
            """);

        async Task<GlCommandResultV1> Apply()
        {
            var actor = SimulatedGlPermission.ForUser(h.User);
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var book = await GlBook(h, f, actor);
            var command = new GlApprovalApplyV1(Guid.NewGuid(), f.Original.SubmissionId, decision.Value.DecisionId, 1,
                f.Original.BusinessSubmittedRowVersion, "隔离模拟 GL 回执补链");
            var result = await f.Owner.ApplyApprovalInUowAsync(book, actor, ScopeEnvironment, f.Journal, command, default);
            await tx.CommitAsync();
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1115_blocked_receipt_and_withdraw_winner_keep_exact_predecessor_without_posting()
    {
        await using var h = await Seed();
        var f = await SetupGlApproval(h, PeriodStatus.Closed);
        var who = SimulatedGlPermission.ForUser(h.User);
        var decision = await GlVote(h, f, "approve");
        await f.Receiver.ReceiveAsync(decision.Canonical);
        var ack = Assert.IsType<ApprovalFactAckV2>((await f.Receiver.ReadAsync(decision.Value.EventId)).Body);
        var command = new GlApprovalApplyV1(Guid.NewGuid(), f.Original.SubmissionId, decision.Value.DecisionId, 1,
            f.Original.BusinessSubmittedRowVersion, "隔离模拟应用批准");
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var book = await GlBook(h, f, who);
            var result = await f.Owner.ApplyApprovalInUowAsync(book, who, ScopeEnvironment, f.Journal, command, default);
            Assert.Equal("BLOCKED", result.State);
            await tx.CommitAsync();
        }
        var postedStream = ack.ReceiptStreamId!.Value;
        var blocked = Assert.IsType<ApprovalApplicationFoundV2>(await f.Receiver.ApplicationAsync(postedStream)).Receipt;
        Assert.Equal(("1", "BLOCKED", "PERIOD_CLOSED"), (blocked.ReceiptRevision, blocked.Application, blocked.OutcomeCode));
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var book = await GlBook(h, f, who);
            var result = await f.Owner.WithdrawApprovalInUowAsync(book, who, ScopeEnvironment, f.Journal,
                new(Guid.NewGuid(), f.Original.SubmissionId, 1, "隔离模拟撤回先于再应用"), default);
            Assert.Equal("WITHDRAW_PENDING", result.State);
            await tx.CommitAsync();
        }
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var book = await GlBook(h, f, who);
            var result = await f.Owner.ApplyApprovalInUowAsync(book, who, ScopeEnvironment, f.Journal,
                command with { CommandId = Guid.NewGuid() }, default);
            Assert.Equal("STALE", result.State);
            await tx.CommitAsync();
        }
        var page1 = Assert.IsType<ApprovalReceiptChainPageV2>(await f.Receiver.ChainAsync(postedStream, "0", 1, null));
        Assert.Equal(blocked, Assert.Single(page1.Items));
        var page2 = Assert.IsType<ApprovalReceiptChainPageV2>(await f.Receiver.ChainAsync(postedStream, "0", 1, page1.NextCursor));
        var stale = Assert.Single(page2.Items);
        Assert.Equal(("2", "STALE", blocked.ReceiptId), (stale.ReceiptRevision, stale.Application, stale.PreviousReceiptId!.Value));
        Assert.Equal(page1.SnapshotToken, page2.SnapshotToken);
        Assert.Null(page2.NextCursor);
        Assert.Equal(0, await GlPosted(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1115_same_outbox_recovers_lost_dispatch_ack_without_second_submit()
    {
        await using var h = await Seed();
        var f = await SetupGlApproval(h);
        var transport = new SimulatedGlSubmissionTransport(f);
        var sender = new ToolApprovalDeliveryV1(h.Db, ScopeFence(h), transport, GlOwner, GlJournalKind);
        var first = await sender.RunAsync(h.Tenant);
        Assert.Equal("OUTCOME_UNKNOWN", first.State);
        Assert.Equal(f.Original.OwnerOutboxId, first.OutboxId);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_gl_approval_v1.delivery SET next_attempt=clock_timestamp()-interval '1 second'
            WHERE (environment_id,tenant_id,outbox_id)=({ScopeEnvironment},{h.Tenant},{f.Original.OwnerOutboxId})
            """);
        var recovered = await sender.RunAsync(h.Tenant);
        Assert.Equal("RECEIVED", recovered.State);
        Assert.Equal((1, 2), (transport.Sends, transport.Queries));
        Assert.Equal(f.Original.SubmissionId, (await f.Intake.OriginalAsync(f.Original.CommandId)).SubmissionId);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1115_withdrawal_uses_original_submitting_actor_and_OA_native_terminal_proof()
    {
        await using var h = await Seed();
        var f = await SetupGlApproval(h);
        await f.Intake.SubmitAsync(f.Raw);
        Assert.Equal("RUNNING", (await Starter(h).RunAsync(h.Tenant)).State);
        var actor = SimulatedGlPermission.ForUser(h.User);
        var request = new GlApprovalWithdrawV1(Guid.NewGuid(), f.Original.SubmissionId, 1, "隔离模拟撤回送审");
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var book = await GlBook(h, f, actor);
            Assert.Equal("WITHDRAW_PENDING", (await f.Owner.WithdrawApprovalInUowAsync(book, actor, ScopeEnvironment, f.Journal, request, default)).State);
            await tx.CommitAsync();
        }
        var frozen = await new GlApprovalStoreV1(h.Db, ScopeEnvironment).Withdrawal(f.Original.SubmissionId, default);
        Assert.Equal(h.User, frozen!.Value.Fact.Actor.ActualHandlerId);
        var service = f.SubmitService.Identity;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_withdraw_v2.registrations(environment_id,tenant_id,principal_id,owner,fact_owner,revision,enabled,can_query,can_relay,evidence_mode)
            VALUES ({ScopeEnvironment},{h.Tenant},{service.Principal},{GlOwner},{GlWithdrawalOwner},{Guid.NewGuid()},true,true,true,'DEMO');
            INSERT INTO cp6_approval_withdraw_v2.subject_grants(environment_id,tenant_id,principal_id,owner,submission_id,revision,enabled,can_query,can_relay)
            VALUES ({ScopeEnvironment},{h.Tenant},{service.Principal},{GlOwner},{f.Original.SubmissionId},{Guid.NewGuid()},true,true,true)
            """);
        var proof = new SimulatedGlPermission(h.User);
        var fence = ScopeFence(h);
        var tool = ToolApproval(h);
        var native = new ApprovalWithdrawalOwnerV2(h.Db, fence, f.SubmitService,
            new(tool, gl: new(h.Db, fence, f.Owner, proof, proof)));
        var context = await native.ContextAsync(f.Original.SubmissionId);
        var result = await native.WithdrawAsync(f.Original.SubmissionId, "\"" + context.SubmissionRowVersion + "\"", frozen.Canonical);
        Assert.Equal("WITHDRAWN", result.Ack.State);
        var raw = await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_approval_decision_v2.outbox WHERE tenant_id={h.Tenant} AND consumer_owner={GlOwner}
            """).SingleAsync();
        var decision = ApprovalDecisionWireV2.Parse(raw).Value;
        Assert.Equal("SUBMITTER_WITHDRAWAL", decision.TerminalActor.GetProperty("kind").GetString());
        await f.Receiver.ReceiveAsync(raw);
        Assert.Equal("RECORDED", Assert.IsType<ApprovalFactAckV2>((await f.Receiver.ReadAsync(decision.EventId)).Body).ReceiveState);
        Assert.Equal(0, await GlPosted(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1115_manual_freezes_current_master_selections_exact_amount_and_all_makers()
    {
        await using var h = await Seed();
        var f = await SetupGlApproval(h);
        await EngineeringAction(h, "fin-account", "view");
        await EngineeringAction(h, "fin-journal", "add");
        var actor = SimulatedGlPermission.ForUser(h.User);
        var master = NativeMaster(h);
        var owner = new GlSourceApplication(h.Db, GlApprovalProtection, [], master);
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from,policy_revision)
            VALUES ({h.Tenant},{f.Ledger},'CN-GAAP','SIMULATED',ARRAY['REVENUE','EXPENSE'],ARRAY['CNY'],true,{GlApprovalDate},{Guid.NewGuid()})
            """);
        await AddAccount("SIM-APPROVAL-DEBIT", AccountType.Expense);
        await AddAccount("SIM-APPROVAL-CREDIT", AccountType.Revenue);
        var book = await GlBook(h, f, actor);
        var choices = await owner.JournalAccountChoices(book, actor, GlApprovalDate, default);
        const string amount = "9007199254740993.12345678";
        GlDraftLineV1 Line(string side, string code) => new(Guid.NewGuid(), side, amount, "1.000000000000", null,
            new("SELECT", choices.Single(item => item.Code == code).Locator));
        var saved = await owner.SaveDraftInUowAsync(book, actor, null, new(Guid.NewGuid(), 0,
            new(GlApprovalDate, "CNY", "隔离模拟高精度凭证", [Line("DEBIT", "SIM-APPROVAL-DEBIT"), Line("CREDIT", "SIM-APPROVAL-CREDIT")])), default);
        await tx.CommitAsync();

        await using var submit = await h.Db.Database.BeginTransactionAsync();
        book = await GlBook(h, f, actor);
        await owner.SubmitApprovalInUowAsync(book, actor, ScopeEnvironment, saved.JournalId!.Value,
            new(Guid.NewGuid(), 1, "隔离模拟 MANUAL 精确修订"), default);
        var frozen = await new GlApprovalStoreV1(h.Db, ScopeEnvironment).Journal(f.Ledger, saved.JournalId.Value, 1, default);
        var wire = frozen!.Original().Value;
        Assert.Equal([h.User], wire.SeparationSubjectIds);
        using var snapshot = JsonDocument.Parse(Convert.FromBase64String(wire.Snapshot.CanonicalBytesBase64));
        Assert.Equal("MANUAL", snapshot.RootElement.GetProperty("entryKind").GetString());
        Assert.All(snapshot.RootElement.GetProperty("lines").EnumerateArray(), line => Assert.Equal(amount, line.GetProperty("originalAmount").GetString()));
        await submit.CommitAsync();

        async Task AddAccount(string code, AccountType type)
        {
            var id = Guid.NewGuid();
            var release = Guid.NewGuid();
            var decision = Guid.NewGuid();
            var gl = new GlAccountWorkflowStoreV1(h.Db);
            const string empty = "{}";
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.roots(tenant_id,ledger_id,id,code,control_state) VALUES ({h.Tenant},{f.Ledger},{id},{code},'ENABLED')
                """);
            var version = await gl.AppendVersion(f.Ledger, id, actor.UserId,
                new GlAccountContentV1(code, (int)type, 1, null, "POSTABLE", false, null, false, null,
                    new("BASE_ONLY", []), GlApprovalDate, null), default);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.decisions(tenant_id,ledger_id,root_id,id,kind,reviewer,snapshot)
                VALUES ({h.Tenant},{f.Ledger},{id},{decision},'APPROVE',{f.Reviewer},{empty});
                INSERT INTO cp6_fin_gl_v1.timelines(tenant_id,ledger_id,root_id,revision,release_id,version_id,decision_id,release_proof)
                VALUES ({h.Tenant},{f.Ledger},{id},1,{release},{version.Id},{decision},{empty});
                INSERT INTO cp6_fin_gl_v1.segments(tenant_id,ledger_id,root_id,revision,valid_from,version_id,release_id)
                VALUES ({h.Tenant},{f.Ledger},{id},1,{GlApprovalDate},{version.Id},{release});
                UPDATE cp6_fin_gl_v1.roots SET timeline_revision=1 WHERE (tenant_id,ledger_id,id)=({h.Tenant},{f.Ledger},{id});
                """);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1115_uncommitted_decision_cannot_apply_and_conflicting_instance_keeps_first_fact()
    {
        await using var h = await Seed();
        var f = await SetupGlApproval(h);
        var first = await GlVote(h, f);
        var actor = SimulatedGlPermission.ForUser(h.User);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var book = await GlBook(h, f, actor);
            await new GlApprovalStoreV1(h.Db, ScopeEnvironment).Record(first, Guid.NewGuid(), "RECORDED",
                first.Value.DecisionEvidenceDigest!.Value, default);
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.ApplyApprovalInUowAsync(book, actor,
                ScopeEnvironment, f.Journal, new(Guid.NewGuid(), f.Original.SubmissionId, first.Value.DecisionId, 1,
                    f.Original.BusinessSubmittedRowVersion, "隔离模拟未提交决定"), default));
            Assert.Equal(404, error.Status);
            await tx.RollbackAsync();
        }
        var originalBytes = new byte[] { (byte)'\n', (byte)' ' }.Concat(first.Canonical).ToArray();
        Assert.Equal(202, (await f.Receiver.ReceiveAsync(originalBytes)).Status);
        var inbox = await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT raw AS "Value" FROM cp6_gl_approval_fact_v1.inbox
            WHERE (environment_id,tenant_id,event_id)=({ScopeEnvironment},{h.Tenant},{first.Value.EventId})
            """).SingleAsync();
        Assert.Equal(originalBytes, inbox);
        Assert.Equal(409, (await f.Receiver.ReceiveAsync(first.Canonical)).Status);
        Assert.Equal("RECORDED", Assert.IsType<ApprovalFactAckV2>((await f.Receiver.ReadAsync(first.Value.EventId)).Body).ReceiveState);
        var gap = ChangeDecision(first, node => { node["eventId"] = Guid.NewGuid(); node["sequence"] = "2"; });
        Assert.Equal(202, (await f.Receiver.ReceiveAsync(gap.Canonical)).Status);
        var gapResult = await f.Receiver.ReadAsync(gap.Value.EventId);
        var gapAck = Assert.IsType<ApprovalFactAckV2>(gapResult.Body);
        Assert.Equal((202, "GAP", "SEQUENCE_GAP"), (gapResult.Status, gapAck.ReceiveState, gapAck.ErrorCode));
        Assert.Null(gapAck.ReceiptStreamId);
        var conflicting = ChangeDecision(first, node => { node["eventId"] = Guid.NewGuid(); node["decisionId"] = Guid.NewGuid(); node["decision"] = "APPROVED"; });
        Assert.Equal(202, (await f.Receiver.ReceiveAsync(conflicting.Canonical)).Status);
        var conflict = Assert.IsType<ApprovalFactAckV2>((await f.Receiver.ReadAsync(conflicting.Value.EventId)).Body);
        Assert.Equal(("CONFLICT", "DECISION_PAYLOAD_CONFLICT"), (conflict.ReceiveState, conflict.ErrorCode));
        Assert.Equal(first.Value.DecisionId, (await new GlApprovalStoreV1(h.Db, ScopeEnvironment).Decision(f.Original.SubmissionId, default))!.Decision);
        Assert.Equal(0, await GlPosted(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1115_old_revision_is_stale_and_missing_or_revoked_GL_command_returns_same_error()
    {
        await using var h = await Seed();
        var f = await SetupGlApproval(h);
        var decision = await GlVote(h, f, "approve");
        // 模拟已登记的原 Journal 保留历史后出现新修订，验证延迟投递。
        var journalStore = new GlSourceStoreV1(h.Db, GlApprovalProtection);
        await journalStore.AddRevision(f.Ledger, f.Event, f.Journal, 2, 1, new { schema = "gl.journal/1.0", revision = 2 }, default);
        Assert.Equal(202, (await f.Receiver.ReceiveAsync(decision.Canonical)).Status);
        Assert.Equal("STALE_RECEIPT", Assert.IsType<ApprovalFactAckV2>((await f.Receiver.ReadAsync(decision.Value.EventId)).Body).ReceiveState);
        Assert.Equal(0, await GlPosted(h));
        var actor = SimulatedGlPermission.ForUser(h.User);
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        var book = await GlBook(h, f, actor);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.CommandOriginal(book, actor, Guid.NewGuid(), default));
        f.Source.Readable = false;
        var revoked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.CommandOriginal(book, actor, f.Submit.CommandId, default));
        Assert.Equal((missing.Status, missing.Message), (revoked.Status, revoked.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1115_system_terminal_actor_with_empty_human_votes_is_ineligible()
    {
        var approval = new ApprovalPolicyV2(new("FinancePolicy", "SIMULATED", "1"), "1", new("sha256", "CANONICAL-JSON-1", new('a', 64)));
        var scope = new ApprovalScopeV2(ScopeEnvironment.ToString("D"), Guid.NewGuid());
        var subject = new ApprovalSubjectV2(GlOwner, GlBizType, GlJournalKind, Guid.NewGuid().ToString("D"), "1", approval.Digest);
        var submission = new ApprovalSubmitCommandV2("oa.app/2.0", scope, Guid.NewGuid(), Guid.NewGuid(), subject, approval, null, null,
            "AAAAAAAAAAE=", Guid.NewGuid(), approval.Ref, [], new(GlSnapshotSchema, "", approval.Digest, []), null, "模拟", Guid.NewGuid(), DateTimeOffset.UtcNow);
        var decision = new ApprovalDecisionEnvelopeV2("oa.app/2.0", scope, Guid.NewGuid(), Guid.NewGuid(), submission.SubmissionId, "1",
            "Main Workflow", GlOwner, submission.SubmissionId, Guid.NewGuid(), subject, approval, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            null, null, "APPROVED", "HUMAN", DateTimeOffset.UtcNow,
            JsonSerializer.SerializeToElement(new { kind = "SYSTEM_EXECUTION", policyRef = approval.Ref }, ApprovalBindingOwnerV2.Json), approval.Ref,
            approval.Digest, ["gl.journal.human-approvals/1"], null, approval.Ref, approval.Digest);
        var evidence = ApprovalBindingOwnerV2.Serialize(new { profile = "oa.app.decision-evidence/2.0", decision.DecisionId,
            decisionPolicyVersion = approval, votes = Array.Empty<object>() });
        Assert.False(GlApprovalEvidenceV1.ValidActor(submission, new(1, 8, "HALF_EVEN", null), decision, evidence));
        Assert.False(GlApprovalEvidenceV1.ValidActor(submission, new(1, 8, "HALF_EVEN", null), decision with { DecisionMode = "SYSTEM_POLICY" }, evidence));

        var policy = new GlApprovalPolicyV1(1, 8, "HALF_EVEN", null) { SystemRequirementIds = ["FINANCE_REVIEW"] };
        var system = decision with { DecisionMode = "SYSTEM_POLICY", SatisfiedRequirementIds = ["FINANCE_REVIEW"] };
        var systemEvidence = ApprovalBindingOwnerV2.Serialize(new { profile = "oa.app.decision-evidence/2.0", decision.DecisionId,
            decisionPolicyVersion = approval, system.SatisfiedRequirementIds });
        Assert.True(GlApprovalEvidenceV1.ValidActor(submission, policy, system, systemEvidence));
        Assert.False(GlApprovalEvidenceV1.ValidActor(submission, policy, system with { SatisfiedRequirementIds = [] }, systemEvidence));

        await using var h = await Seed();
        var f = await SetupGlApproval(h);
        var native = await GlVote(h, f, "approve");
        var forged = ChangeDecision(native, node =>
        {
            node["eventId"] = Guid.NewGuid();
            node["terminalActor"] = JsonSerializer.SerializeToNode(new
            {
                kind = "SYSTEM_EXECUTION", serviceId = "隔离模拟工作流服务", executionId = Guid.NewGuid(), trigger = "RESUME",
                executionAuthorizationRef = new ApprovalRefV2("Main Workflow", "SIMULATED-UNREGISTERED-EXECUTION", "1"),
                policyRef = native.Value.Policy.Ref, occurredAt = native.Value.DecidedAt,
            }, ApprovalBindingOwnerV2.Json);
        });
        Assert.Equal(202, (await f.Receiver.ReceiveAsync(forged.Canonical)).Status);
        var refused = Assert.IsType<ApprovalFactAckV2>((await f.Receiver.ReadAsync(forged.Value.EventId)).Body);
        Assert.Equal(("CONFLICT", "DECISION_PAYLOAD_CONFLICT"), (refused.ReceiveState, refused.ErrorCode));
        Assert.Null(await new GlApprovalStoreV1(h.Db, ScopeEnvironment).Decision(f.Original.SubmissionId, default));
        Assert.Equal(0, await GlPosted(h));

        var nativeVotes = await h.Db.Database.SqlQuery<string>($"""
            SELECT evidence_json AS "Value" FROM cp6_approval_decision_v2.decisions
            WHERE (environment_id,tenant_id,id)=({ScopeEnvironment},{h.Tenant},{native.Value.DecisionId})
            """).SingleAsync();
        var permission = new SimulatedGlPermission(h.User);
        var noBrowserActor = Moq.Mock.Of<ICurrentPermissionContext>(Moq.MockBehavior.Strict);
        var binding = new ApprovalBusinessEvidenceV2(ToolApproval(h),
            gl: new(h.Db, ScopeFence(h), f.Owner, permission, noBrowserActor));
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        var connectorPolicy = await binding.ConnectorResumePolicy(f.Original, default);
        using var document = JsonDocument.Parse(nativeVotes);
        var votes = document.RootElement.GetProperty("votes").Deserialize<ApprovalVoteV2[]>(ApprovalBindingOwnerV2.Json)!;
        Assert.Throws<ScopeAuthorizationExceptionV1>(() => GlApprovalEvidenceV1.ValidateRequirements(f.Original, connectorPolicy, [], true));
        Assert.Empty(await binding.Requirements(f.Original, connectorPolicy, votes, true, default));
        Assert.True(GlApprovalEvidenceV1.ValidActor(f.Original, (GlApprovalPolicyV1)connectorPolicy.FrozenPolicy, forged.Value, nativeVotes));
        await tx.CommitAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1115_application_checks_row_version_and_recovers_after_current_policy_is_restored()
    {
        await using var h = await Seed();
        var f = await SetupGlApproval(h);
        var decision = await GlVote(h, f);
        await f.Receiver.ReceiveAsync(decision.Canonical);
        var ack = Assert.IsType<ApprovalFactAckV2>((await f.Receiver.ReadAsync(decision.Value.EventId)).Body);
        var stream = ack.ReceiptStreamId!.Value;
        var actor = SimulatedGlPermission.ForUser(h.User);
        var command = new GlApprovalApplyV1(Guid.NewGuid(), f.Original.SubmissionId, decision.Value.DecisionId, 1,
            f.Original.BusinessSubmittedRowVersion, "隔离模拟当前政策复核");
        var wrongVersion = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Apply(command with { ExpectedRowVersion = "AAAAAAAAAAI=" }));
        Assert.Equal((412, "GL_DRAFT_STALE"), (wrongVersion.Status, wrongVersion.Message));
        Assert.IsType<ApprovalApplicationNotAppliedV2>(await f.Receiver.ApplicationAsync(stream));

        var id = "SIMULATED-REPLACEMENT-APPROVAL";
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_gl_approval_v1.policies(environment_id,tenant_id,ledger_id,subject_kind,id,version,owner,payload,digest)
            SELECT environment_id,tenant_id,ledger_id,subject_kind,{id},version,owner,payload,digest
            FROM cp6_gl_approval_v1.policies WHERE (environment_id,tenant_id,ledger_id,subject_kind,id,version)
                =({ScopeEnvironment},{h.Tenant},{f.Ledger},{GlJournalKind},{decision.Value.Policy.Ref.Id},{decision.Value.Policy.Version});
            UPDATE cp6_gl_approval_v1.policy_heads SET id={id}
            WHERE (environment_id,tenant_id,ledger_id,subject_kind)=({ScopeEnvironment},{h.Tenant},{f.Ledger},{GlJournalKind});
            """);
        Assert.Equal("BLOCKED", (await Apply(command)).State);
        var blocked = Assert.IsType<ApprovalApplicationFoundV2>(await f.Receiver.ApplicationAsync(stream)).Receipt;
        Assert.Equal(("1", "BLOCKED", "GL_APPROVAL_POLICY_STALE"), (blocked.ReceiptRevision, blocked.Application, blocked.OutcomeCode));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_gl_approval_v1.policy_heads SET id={decision.Value.Policy.Ref.Id}
            WHERE (environment_id,tenant_id,ledger_id,subject_kind)=({ScopeEnvironment},{h.Tenant},{f.Ledger},{GlJournalKind});
            """);
        var recovery = command with { CommandId = Guid.NewGuid(), Reason = "隔离模拟原政策恢复" };
        Assert.Equal("REJECTED", (await Apply(recovery)).State);
        var applied = Assert.IsType<ApprovalApplicationFoundV2>(await f.Receiver.ApplicationAsync(stream)).Receipt;
        Assert.Equal(("2", "APPLIED", "JOURNAL_REJECTED", blocked.ReceiptId),
            (applied.ReceiptRevision, applied.Application, applied.OutcomeCode, applied.PreviousReceiptId!.Value));
        Assert.Equal(recovery.CommandId.ToString("D"), applied.BusinessResultRef!.Id);
        Assert.Equal(0, await GlPosted(h));

        async Task<GlCommandResultV1> Apply(GlApprovalApplyV1 request)
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var book = await GlBook(h, f, actor);
            var result = await f.Owner.ApplyApprovalInUowAsync(book, actor, ScopeEnvironment, f.Journal, request, default);
            await tx.CommitAsync();
            return result;
        }
    }

    private static ApprovalDecisionWireV2.Parsed ChangeDecision(ApprovalDecisionWireV2.Parsed original, Action<JsonObject> edit)
    {
        var node = JsonNode.Parse(original.Canonical)!.AsObject();
        edit(node);
        node.Remove("payloadDigest");
        node["payloadDigest"] = JsonSerializer.SerializeToNode(ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(node)), ApprovalBindingOwnerV2.Json);
        return ApprovalDecisionWireV2.Parse(ApprovalCanonicalV2.Bytes(node));
    }
}
