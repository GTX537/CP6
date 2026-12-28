using System.Data.Common;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private async Task<(ExecutionFixture Execution, PolicyFixture Policy, QualityPolicyRefV1 Plan, QualityPolicyRefV1 Active)>
        RevisionPolicy(Harness h, string stage, bool measurements = false)
    {
        var professional = await QualitySetup(h);
        // 文档流已登记范围。先由设备夹具按原编号建立工单菜单，两个所有者复用同一菜单和租户。
        var execution = await PrepareExecutionTargets(h, [Guid.NewGuid()], scopeRegistered: true);
        professional = professional with { Create = professional.Create with
            { Body = professional.Create.Body! with { Stage = stage, Purposes = ["PRODUCTION"] } } };
        if (measurements)
        {
            await GrantUomProfile(h);
            var mm = await MakeUnit(Units(h), BaseUnit("QA-IPQC-MM", "LENGTH", 2));
            var original = professional.Create.Body!;
            var label = original.Requirements.Single() with { Definition = "CODE:OK|NG" };
            var length = label with { Id = "length", Characteristic = "长度", Method = "量具测量",
                Definition = "按批准上下限", LowerLimit = "9.99", UpperLimit = "10.01", Unit = mm.Reference };
            professional = professional with { Create = professional.Create with
                { Body = original with { Requirements = [label, length] } } };
        }
        var spec = await QualityApprove(h, professional);
        foreach (var action in new[] { "query", "add", "edit", "policy-draft", "plan-approve", "policy-approve", "policy-control" })
            await EngineeringAction(h, OperationsOwnerV1.Quality, action);
        if (!measurements) await GrantUomProfile(h);
        var unit = await MakeUnit(Units(h), BaseUnit("QA-IPQC-EA", "COUNT", 0));
        var body = spec.Version.Body;
        var doc = professional.Document.Reference;
        var now = DateTimeOffset.UtcNow;
        var occurrence = FactTime("08:00:00").Instant();
        var from = stage == "IPQC" ? occurrence : now.AddMinutes(-1);
        var scope = new QualityPolicyScopeV1(body.Product, body.Site, stage, stage == "IPQC" ? "OPERATION" : "OUTPUT",
            body.Purposes.Single(), unit.Reference, "1", "100", from, now.AddHours(3), null, doc, null, null, null);
        var rules = body.Requirements.Select(r => new QualityCharacteristicV1(r.Id, "FULL_COUNT", doc, "ALL", [], null)).ToArray();
        var issued = new QualitySourceOriginalV1(scope.Product, scope.Site, scope.Stage, scope.SourceKind, scope.Purpose,
            scope.From, scope.Until, [doc], doc, doc, "NONCONSUMPTIVE", rules, null, scope);
        var na = await PublishedQualitySource(h, "MASTER", "QAP-REQ-TECHNICAL-NA-1", issued);
        var binding = new QualityTechnicalBindingV1(scope, spec.Version.Reference, spec.ControlReference,
            null, na, null, null, NaControl(na, 1, true));
        var terms = await PublishedQualitySource(h, "QUALITY", "QAP-STANDARD-1", issued);
        var input = new QualityPolicyInputV1("制造检验续登", "REQUIRED", [binding], terms, rules, null, null, null);
        var fixture = new PolicyFixture(professional, input, issued, Policies(h, professional.Files),
            Policies(DecisionActor(h, professional.First), professional.Files));
        var plan = await PolicyStep(fixture.Author, await PolicyApproved(fixture, "PLAN", input, verifyCreateReplay: false), "FREEZE");
        var active = await PolicyStep(fixture.Author, await PolicyApproved(fixture, "POLICY",
            input with { ProfessionalTerms = null, Characteristics = null, Plan = plan.Reference }, verifyCreateReplay: false), "ACTIVATE");
        return (execution, fixture, plan.Reference, active.Reference);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0905_late_policy_cannot_bind_an_earlier_committed_completion()
    {
        await using var h = await SeedPolicy(new ReleasePlans());
        var (f, fixture, _, _) = await RevisionPolicy(h, "FQC");
        f.Source.Mapping = SiteMapping();
        var end = (await OutputEnds(f))[1];
        var e = end.Event.Evidence;
        var output = Assert.Single(end.Event.Receipt.Outputs);
        var b = Assert.Single(fixture.Plan.Bindings);
        var s = b.Scope;
        Assert.True(DateTimeOffset.Parse(end.Event.Receipt.Intent.OccurredAt) < s.From);
        Assert.True(s.From <= DateTimeOffset.UtcNow && DateTimeOffset.UtcNow < s.Until);
        // 短夹具以已批准的无技术基线适用证明隔离时间条件，其他策略轴均匹配。
        var binding = new OutputInspectionBindingV1(h.Tenant, ScopeEnvironment, "DEMO", h.User, f.Root, e.Generation,
            e.IdentityDomain, e.StableOccurrenceId, output.OutputId, output.Basis, s.Product, s.Site,
            b.Baseline!, s.Configuration!, s.Purpose, s.Stage, s.PopulationUnit, new("0", "100"), MaterialValuesV1.Digest(e));
        var authority = ExecutionAuthority(h);
        var source = new IpqcOutputPolicyV1(h.Db, authority, ScopeFence(h), new("DEMO"), fixture.Author);
        Assert.Null(await authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true,
            (_, ct) => source.HoldAsync(h.Db, h.User, binding, ct)));
    }

    // 复用短执行夹具的模拟下达。实际工序发生、采纳、来源签发、策略、目录、解析及任务提交均在隔离库运行。
    [CurrentPermissionPostgresFact]
    public Task Wp0905_report_revisions_keep_prior_obligations_and_retry_stale_registration() => RunRevision();

    [CurrentPermissionPostgresFact]
    public Task Wp0905_VerifyA_Legacy_after_registration_before_resolution() => RunRevision(LegacyAt.Registered);

    [CurrentPermissionPostgresFact]
    public Task Wp0905_Legacy_after_resolution_before_first_task() => RunRevision(LegacyAt.Resolved);

    [CurrentPermissionPostgresFact]
    public Task Wp0905_Legacy_after_interrupted_registration_retry() => RunRevision(LegacyAt.Interrupted);

    [CurrentPermissionPostgresFact]
    public Task Wp0905_Legacy_after_task_preserves_originals_and_revision() => RunRevision(LegacyAt.Bound);

    private enum LegacyAt { Registered, Interrupted, Resolved, Bound }

    private sealed class BeforeQualityCommit : DbTransactionInterceptor
    {
        internal Func<DbTransaction, Task>? Wait;

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken ct = default)
        {
            if (Wait is { } wait)
            {
                Wait = null;
                await wait(transaction);
            }
            return result;
        }
    }

    private async Task RunRevision(LegacyAt? legacyAt = null)
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        var beforeMain = new BeforeQualityCommit();
        var beforePeer = new BeforeQualityCommit();
        await using var h = await SeedForDatabase(database, [new ReleasePlans(), beforeMain]);
        var (f, fixture, plan, active) = await RevisionPolicy(h, "IPQC");
        var binding = Assert.Single(fixture.Plan.Bindings);
        var scope = binding.Scope;
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant }, null,
            new ReleasePlans(), beforePeer);
        var other = h with { Db = peer };
        var original = RevisionServices(h, f.Owner);
        var competitor = RevisionServices(other, f.Other(other));

        (IpqcOwnerV1 Owner, IpqcParticipantV1 Participant, QualityPolicyOwnerV1 Qap, ProductionExecutionOwnerV1 Exec,
            OperationsOwnerV1 Access) RevisionServices(Harness session, ProductionExecutionOwnerV1 exec)
        {
            var db = session.Db;
            var auth = ExecutionAuthority(session);
            var fence = ScopeFence(session);
            var participant = new IpqcParticipantV1(db);
            var files = fixture.Professional.Files;
            var baseline = Baselines(session, files);
            var qap = new QualityPolicyOwnerV1(db, auth, fence, new("DEMO"), Specifications(session, files), baseline,
                new(db, auth, fence, baseline, new("DEMO")), Documents(session, files), technicalAuthorities: [new SimulatedMasterNa()],
                populationSources: [participant], familySources: [participant], evidenceSources: [participant], consumerResults: [participant]);
            return (new(db, auth, fence, new("DEMO"), exec, qap, participant), participant, qap, exec, auth);
        }

        async Task<T> At<T>(IpqcSourceKeyV1 key, Func<OperationsAccessV1, IpqcAdmissionV1, CancellationToken, Task<T>> body,
            bool second = false)
        {
            var p = second ? competitor : original;
            return await p.Access.ExecuteAsync(OperationsOwnerV1.Quality, "query", true, async (access, ct) =>
            {
                var chain = await p.Exec.HoldIpqcChain(access, key.RootId, key.SourceId, key.Revision, true, ct);
                var report = chain.Reports[^1];
                var envelope = ProductionExecutionOwnerV1.SignIpqc(chain, active);
                var bytes = Bytes(envelope);
                var head = new EngineeringSourceRefV1(IpqcParticipantV1.Issuer, key.SourceId, key.Revision, MaterialValuesV1.Hash(bytes));
                var mapping = chain.Start.ScopeMapping!;
                var map = new EngineeringSourceRefV1(IpqcParticipantV1.Issuer, IpqcIdentityV1.Derive("MAPPING", mapping.Registration.Id),
                    mapping.Registration.Version, MaterialValuesV1.Digest(mapping));
                var value = new IpqcSourceV1(key, head, map, scope.Site, chain.Snapshot.Source.Baseline, scope.Purpose,
                    chain.Last.OccurredAt, envelope, report.Parts, null, null, [], bytes);
                var admission = await p.Owner.PreparePopulation(access, value, binding, active, plan,
                    report.Scope.Ranges.Select(r => new QualityRangeV1(r.From, r.To)).ToArray(), chain.Last.ActualId, null, ct);
                // 本夹具的真实 QAP 适用依据是专业签发的技术不适用原件，没有采用试制许可。
                admission = admission with { Cut = admission.Cut with { Population = admission.Cut.Population with { RequiresReleaseUse = false } } };
                p.Participant.Admit(access, admission, true);
                return await body(access, admission, ct);
            });
        }

        Task<IpqcResolutionV1> Resolve(IpqcSourceKeyV1 key) => At(key, (a, s, t) =>
            original.Owner.ResolveRegistered(a, new(Guid.NewGuid(), key), s, t));
        Task<QualityFamilyCutV1> Register(IpqcSourceKeyV1 key) => At(key, async (a, s, t) =>
        {
            await original.Owner.Register(a, s, t);
            var row = await new QualityCurrentStoreV1(h.Db, ScopeEnvironment, "DEMO").Directory(s.Family, null, t);
            return QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row!.Body, row.Digest);
        });

        async Task<QualityFamilyCutV1> ConcurrentRegistration(IpqcSourceKeyV1 key)
        {
            await peer.Database.OpenConnectionAsync();
            var pid = await peer.Database.SqlQueryRaw<int>("""SELECT pg_backend_pid() AS "Value" """).SingleAsync();
            Task<QualityFamilyCutV1>? waiting = null;
            var winner = await At(key, async (a, s, t) =>
            {
                // 两连接观察同一已提交前驱。第一笔已写未提交时，另一连接仍只见旧目录。
                await original.Owner.Register(a, s, t);
                var old = await new QualityCurrentStoreV1(peer, ScopeEnvironment, "DEMO").Directory(s.Family, null, t);
                var observed = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(old!.Body, old.Digest);
                waiting = At(key, (access, _, ct) =>
                {
                    var change = competitor.Participant.AuthorizeRegistration(Guid.NewGuid(), observed);
                    return competitor.Qap.CommitFamilyControlAsync(peer, access, IpqcParticipantV1.TaskOwner, change, ct);
                }, second: true);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                while (!await h.Db.Database.SqlQuery<bool>($"""
                    SELECT pg_backend_pid()=ANY(pg_blocking_pids({pid})) AS "Value"
                    """).SingleAsync(deadline.Token))
                {
                    if (waiting.IsCompleted) await waiting;
                    await Task.Delay(20, deadline.Token);
                }
                var row = await new QualityCurrentStoreV1(h.Db, ScopeEnvironment, "DEMO").Directory(s.Family, null, t);
                var cut = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row!.Body, row.Digest);
                Assert.Equal(observed.Revision + 1, cut.Revision);
                return cut;
            });
            Assert.Equal("EXPECTED_MISMATCH", await Denied(() => waiting!, 409));
            await At(key, async (a, s, t) =>
            {
                await competitor.Owner.Register(a, s, t);
                var row = await new QualityCurrentStoreV1(peer, ScopeEnvironment, "DEMO").Directory(s.Family, null, t);
                Assert.Equal(QualityPolicyRules.Digest(winner), row!.Digest);
                return true;
            }, second: true);
            return winner;
        }

        if (legacyAt is { } phase)
        {
            await LegacyBoundary(phase);
            return;
        }

        async Task LegacyBoundary(LegacyAt phase)
        {
            await h.Db.Database.OpenConnectionAsync();
            await peer.Database.OpenConnectionAsync();
            const string backend = """SELECT pg_backend_pid() AS "Value" """;
            var mainPid = await h.Db.Database.SqlQueryRaw<int>(backend).SingleAsync();
            var peerPid = await peer.Database.SqlQueryRaw<int>(backend).SingleAsync();
            Assert.NotEqual(mainPid, peerPid);
            static async Task Blocked(DbTransaction tx, int waiter, Task pending)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await using var probe = tx.Connection!.CreateCommand();
                probe.Transaction = tx;
                probe.CommandText = $"SELECT pg_backend_pid()=ANY(pg_blocking_pids({waiter}))";
                while (await probe.ExecuteScalarAsync(limit.Token) is not true)
                {
                    Assert.False(pending.IsCompleted);
                    await Task.Delay(20, limit.Token);
                }
            }
            f.Source.Mapping = SiteMapping() with { UnitRef = scope.PopulationUnit };
            var start = await SendExecution(f, 0, "START");
            await ApplyExecution(f, start);
            await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "40"));
            var first = new IpqcSourceKeyV1(f.Root, "EXEC", start.Fact.Id, "2");
            await Register(first);
            await Resolve(first);
            await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "70"));
            var next = first with { Revision = "3" };
            var request = new IpqcResolveV1(Guid.NewGuid(), next);
            Task<IpqcResolutionV1> Resume() => At(next, (a, s, t) => original.Owner.ResolveRegistered(a, request, s, t));
            Task<IpqcTaskV1> Bind(IpqcBindV1 c) =>
                At(next, (a, s, t) => original.Owner.BindRegistered(a, c, () => Task.FromResult(s), t));
            Task<string> Counts() => peer.Database.SqlQueryRaw<string>("""
                SELECT concat_ws('/', (SELECT count(*) FROM cp6_ipqc_v1.sources),
                    (SELECT count(*) FROM cp6_ipqc_v1.commands), (SELECT count(*) FROM cp6_ipqc_v1.tasks),
                    (SELECT count(*) FROM cp6_ipqc_v1.slots), (SELECT count(*) FROM cp6_quality_policy_v1.effect_uses),
                    (SELECT count(*) FROM cp6_quality_policy_v1.task_contexts),
                    (SELECT count(*) FROM cp6_quality_policy_v1.family_cuts),
                    (SELECT count(*) FROM cp6_quality_policy_v1.family_outbox)) AS "Value"
                """).SingleAsync();

            await Register(next);
            if (phase == LegacyAt.Interrupted)
            {
                // F04 已独立提交。第二笔在写完解析、外层提交前中断，重试须沿用同一命令。
                var registered = await Counts();
                var interruption = await Assert.ThrowsAsync<InvalidOperationException>(() => At<int>(next, async (a, s, t) =>
                {
                    await original.Owner.ResolveRegistered(a, request, s, t);
                    throw new InvalidOperationException("解析提交前中断");
                }));
                Assert.Equal("解析提交前中断", interruption.Message);
                Assert.Equal(registered, await Counts());
            }
            var resolved = phase is LegacyAt.Resolved or LegacyAt.Bound ? await Resume() : null;
            var command = resolved == null ? null : new IpqcBindV1(Guid.NewGuid(), next, request.OperationId, resolved.Digest);
            var legacy = new QualityInspectionService(peer, new MesSequenceService(peer), owner: competitor.Access, policy: competitor.Qap);
            Task<string> Insert() => legacy.CreateAsync(new CP6.Entity.DTOs.Mes.QualityInspectionDto
            {
                WorkOrderNo = f.No, InspectorCd = "QC", InspectionType = 2, InspectionQty = 70,
                InspectionDate = DateTime.Today, Items = []
            }, "复核");
            Task<string>? waitingInsert = null;
            Task<IpqcTaskV1>? waitingBind = null;
            if (phase == LegacyAt.Bound)
                beforeMain.Wait = tx => Blocked(tx, peerPid, waitingInsert = Insert());
            if (phase == LegacyAt.Resolved)
                beforePeer.Wait = tx => Blocked(tx, mainPid, waitingBind = Bind(command!));
            var before = await Counts();
            var saved = phase == LegacyAt.Bound ? await Bind(command!) : null;
            var no = await (waitingInsert ?? Insert());
            if (phase == LegacyAt.Resolved)
            {
                Assert.NotNull(waitingBind);
                Assert.Equal("FAMILY_PROOF_INCOMPLETE", await Denied(() => waitingBind, 409));
            }
            if (phase == LegacyAt.Bound)
            {
                Assert.NotNull(waitingInsert);
                before = await Counts();
            }
            Assert.True(await h.Db.QualityInspections.AnyAsync(q => q.InspectionNo == no && q.WorkOrderNo == f.No));
            if (resolved == null)
            {
                if (phase == LegacyAt.Interrupted) await Register(next);
                Assert.Equal("FAMILY_PROOF_INCOMPLETE", await Denied(() => Resume(), 409));
            }
            else
            {
                Assert.Equal(Bytes(resolved), Bytes(await Resume()));
                if (saved != null)
                {
                    Assert.Equal(Bytes(saved), Bytes(await Bind(command!)));
                    await At(next, async (a, _, t) =>
                    {
                        var store = new IpqcStoreV1(h.Db, ScopeEnvironment, "DEMO");
                        Assert.Equal(Bytes(saved), Bytes(await store.Original<IpqcTaskV1>(f.Root, command!.OperationId, a.ActorId, "I05", t)));
                        Assert.Equal(Bytes(saved), Bytes(await store.Read(f.Root, saved.Id, false, t)));
                        return true;
                    });
                }
            }
            Assert.Equal(before, await Counts());
        }

        // 第一工序先解析，第二工序只提交首次登记，均在未建任务时继续报工。
        for (var i = 0; i < 2; i++)
        {
            f.Source.Mapping = SiteMapping() with { UnitRef = scope.PopulationUnit };
            var start = await SendExecution(f, i, "START");
            await ApplyExecution(f, start);
            await ApplyExecution(f, await SendExecution(f, i, "REPORT", "40"));
            var first = new IpqcSourceKeyV1(f.Root, "EXEC", start.Fact.Id, "2");
            var initial = await Register(first);
            Assert.Empty(initial.Heads);
            var previous = i == 0 ? await Resolve(first) : null;
            await ApplyExecution(f, await SendExecution(f, i, "REPORT", "80"));
            var next = first with { Revision = "3" };
            var updated = i == 0 ? await ConcurrentRegistration(next) : await Register(next);
            Assert.Equal(initial.Key, updated.Key);
            Assert.NotEqual(initial.MembershipProof, updated.MembershipProof);
            Assert.Equal((previous?.Context.DirectoryRevision ?? initial.Revision) + 1, updated.Revision);
            if (previous != null)
            {
                var prior = Assert.Single(updated.Heads, x => x.FamilyId == previous.Context.FamilyId);
                Assert.Equal("OPEN", Assert.Single(prior.Obligations).State);
                Assert.Equal("40", Assert.Single(prior.Ranges).To);
            }
            Assert.True(await At(next, (a, s, t) => original.Participant.CanReadOriginalAsync(h.Db, h.User,
                ScopeEnvironment, "DEMO", initial.MembershipProof, t)));
            Assert.False(await At(next, (a, s, t) => original.Participant.CanReadOriginalAsync(h.Db, h.User,
                ScopeEnvironment, "DEMO", initial.MembershipProof with { Digest = new string('0', 64) }, t)));
            var current = await Resolve(next);
            var command = new IpqcBindV1(Guid.NewGuid(), next, current.OperationId, current.Digest);
            var task = await At(next, (a, s, t) => original.Owner.BindRegistered(a, command, () => Task.FromResult(s), t));
            Assert.Equal("80", task.Population.PopulationQuantity);
            Assert.Equal(80, task.Slots.Length);
            Assert.Equal("OPEN", task.State);
            await ApplyExecution(f, await SendExecution(f, i, "REPORT", "100"));
            Assert.Equal("FAMILY_PROOF_INCOMPLETE", await Denied(() => Register(next with { Revision = "4" }), 409));
            await ApplyExecution(f, await SendExecution(f, i, "COMPLETE"));
        }
        Assert.Equal(2, await h.Db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM cp6_ipqc_v1.tasks""").SingleAsync());
    }

}
