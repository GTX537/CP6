using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public Task Wp0905_B2_retest_approval_ruling_freeze_and_recovery() => ResultFlow(true);

    [CurrentPermissionPostgresFact]
    public Task Wp0905_B2_freeze_without_failure_and_reject_direct_self_review() => ResultFlow(false);

    private async Task ResultFlow(bool retest)
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261229100000_IpqcObservationV1");
        var fault = new ObservationFault();
        var lost = new WorkOrderIntakeLostCommit();
        await using var h = await SeedForDatabase(database, [new ReleasePlans(), fault, lost]);
        var (f, fixture, plan, active) = await RevisionPolicy(h, "IPQC", measurements: true);
        var binding = Assert.Single(fixture.Plan.Bindings);
        var scope = binding.Scope;
        var reviewer = DecisionActor(h, fixture.Professional.First);
        f.Source.IpqcReader = reviewer.User;
        foreach (var action in new[] { "ipqc.resolve", "ipqc.bind", "ipqc.inspect", "ipqc.review",
            "ipqc.propose", "ipqc.approve", "ipqc.freeze" })
            await EngineeringAction(h, OperationsOwnerV1.Quality, action);
        var root = f.Root;
        f.Source.Mapping = SiteMapping() with { UnitRef = scope.PopulationUnit };
        var start = await SendExecution(f, 0, "START");
        await ApplyExecution(f, start);
        await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "2"));
        var source = new IpqcSourceKeyV1(root, "EXEC", start.Fact.Id, "2");
        var site = new ObservationSite();
        IpqcOwnerV1 Service(Harness session)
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
            return new(db, auth, fence, new("DEMO"), f.Other(session), qap, participant, [site])
            {
                ReleaseProjection = (chain, current) => new(binding, active, plan, scope.Site, scope.Purpose, null, false)
            };
        }
        var inspector = Service(h);
        var review = Service(reviewer);
        var resolution = await inspector.ResolveAsync(new(Guid.NewGuid(), source));
        var task = await inspector.BindAsync(new(Guid.NewGuid(), source, resolution.OperationId, resolution.Digest));
        var id = task.Id;
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        async Task<IpqcReadingV1> Capture(IpqcSlotV1 slot, long revision, bool bad = false)
        {
            var eligibility = await inspector.EligibilityAsync(root, id, slot.Id, revision, at);
            var unit = task.Plan.Instructions.Single(r => r.RequirementId == slot.RequirementId).MeasurementUnitRef;
            var numeric = slot.RequirementId == "length";
            var reading = new IpqcReadingV1(slot.Id, numeric ? (bad ? "12.00" : "10.00") : null,
                numeric ? null : "OK", unit, at, ObservationSite.Reference("MES_SITE", Guid.NewGuid().ToString("D")), eligibility.Digest);
            site.Captured.Add(reading.Raw.Id, reading);
            return reading;
        }
        var initial = task.Slots.First(x => x.RequirementId == "length");
        var readings = new List<IpqcReadingV1>();
        foreach (var slot in task.Slots) readings.Add(await Capture(slot, 1, retest && slot == initial));
        var measured = await inspector.ObserveAsync(root, id, new(Guid.NewGuid(), 1, task.Digest, readings.ToArray()));
        var chain = measured.Observations.ToList();
        var first = chain.Single(x => x.Reading.SlotId == initial.Id);
        IpqcReviewV1 Check(long revision, string action, params IpqcObservationV1[] observations) =>
            new(Guid.NewGuid(), revision, task.Digest, observations.Select(x => new IpqcReviewItemV1(x.Reference, action, ["核对实测"])).ToArray());
        var others = chain.Where(x => x != first).ToArray();
        var partial = await review.ReviewAsync(root, id, Check(2, "VERIFY", others));
        var role = await MigrateObservations(h, database, results: true);
        Assert.Equal(Bytes(measured), Bytes(await inspector.ObservationOriginalAsync(root, id, "I09", measured.OperationId)));
        Assert.Equal(Bytes(partial), Bytes(await review.ObservationOriginalAsync(root, id, "I11", partial.OperationId)));
        var episodes = new List<EngineeringSourceRefV1>();
        var rulings = new List<EngineeringSourceRefV1>();
        IpqcFreezeV1 Freeze(long revision) => new(Guid.NewGuid(), revision, task.Digest,
            chain.GroupBy(o => o.Reading.SlotId).Select(g => new IpqcResultItemV1(g.Key, g.Last().Reference)).ToArray(),
            chain.Where(o => o.Outcome == "FAIL").Select(o => o.Reference).ToArray(),
            chain.Where(o => o.Previous != null).Select(o => o.Reference).ToArray(), episodes.ToArray(), rulings.ToArray());
        Task<IpqcObservationResultV1> Seal(IpqcFreezeV1 command) => review.FreezeAsync(root, id, command);
        async Task Rejected(Func<Task> send, string reason, int status = 422)
        {
            var before = await ResultCounts(h);
            Assert.Equal(reason, await Denied(send, status));
            Assert.Equal(before, await ResultCounts(h));
        }
        const string incomplete = "RESULTSET_INCOMPLETE_FAIL_OMITTED";
        await Rejected(() => Seal(Freeze(3)), incomplete);
        await review.ReviewAsync(root, id, Check(3, "RETURN", first));
        await Rejected(() => Seal(Freeze(4)), incomplete);
        var verified = await review.ReviewAsync(root, id, Check(4, "VERIFY", first));
        Assert.Equal("REVIEWED", verified.State);
        await RejectSelfReview(h, task, first, verified);
        if (!retest)
        {
            var pass = await Seal(Freeze(5));
            Assert.Equal("FROZEN", pass.State);
            Assert.All(pass.ResultSet!.Slots, slot => Assert.Equal("PASS", slot.Outcome));
            Assert.Equal(task.Slots.Length, pass.ResultSet.Slots.Length);
            Assert.Empty(pass.ResultSet.Failures);
            Assert.Empty(pass.ResultSet.Episodes);
            return;
        }

        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant }, null, new ReleasePlans());
        var rival = Service(reviewer with { Db = peer });
        var writer = Service(h with { Db = peer });
        await peer.Database.OpenConnectionAsync();
        await h.Db.Database.OpenConnectionAsync();
        using var quote = new NpgsqlCommandBuilder();
        var member = quote.QuoteIdentifier(role.Member);
        var group = quote.QuoteIdentifier(role.Group);
        async Task RoleSql(string sql) => await new NpgsqlCommand(sql,
            (NpgsqlConnection)h.Db.Database.GetDbConnection()).ExecuteNonQueryAsync();
        async Task<IpqcObservationResultV1> AsMember(Func<Task<IpqcObservationResultV1>> send)
        {
            await RoleSql($"SET SESSION AUTHORIZATION {member}");
            try { return await send(); }
            finally { await RoleSql("RESET SESSION AUTHORIZATION"); }
        }
        var pid = ((NpgsqlConnection)peer.Database.GetDbConnection()).ProcessID;
        // 第一笔已写入后再放行另一连接。必须在真实锁等待中观察到第二笔，才允许第一笔提交。
        async Task<IpqcObservationResultV1> Race(Func<Task<IpqcObservationResultV1>> leading, Func<Task> following, string denial)
        {
            Task<string>? conflict = null;
            fault.AfterWrite = async cmd =>
            {
                fault.AfterWrite = null;
                conflict = Denied(following, 409);
                await using var wait = cmd.Connection!.CreateCommand();
                wait.Transaction = cmd.Transaction;
                wait.CommandText = $"SELECT pg_backend_pid()=ANY(pg_blocking_pids({pid}))";
                for (var i = 0; i < 200; i++)
                {
                    if (await wait.ExecuteScalarAsync() is true) return;
                    await Task.Delay(25);
                }
                Assert.Fail("第二条连接未等待第一笔事务");
            };
            var result = await leading();
            Assert.NotNull(conflict);
            Assert.Equal(denial, await conflict);
            return result;
        }
        Task<IpqcObservationResultV1> BeforeSeal(long version, Func<Task<IpqcObservationResultV1>> leading) =>
            Race(leading, () => rival.FreezeAsync(root, id, Freeze(version)), "EXPECTED_MISMATCH");
        var correction = new IpqcCorrectionV1(Guid.NewGuid(), 5, task.Digest, first.Reference,
            await Capture(initial, 5, true), "核查仪器记录后追加");
        var corrected = await BeforeSeal(5, () => inspector.CorrectAsync(root, id, first.Reference.Id, correction));
        var failed = Assert.Single(corrected.Observations);
        chain.Add(failed);
        await Rejected(() => Seal(Freeze(6)), incomplete);
        await BeforeSeal(6, () => review.ReviewAsync(root, id, Check(6, "VERIFY", failed)));
        var approve = await RetestWorkflow(h, reviewer);
        IpqcProposeV1 Proposal(long version) => new(Guid.NewGuid(), version, task.Digest, "按原方法复测",
            [new(initial.Id, failed.Reference, failed.Reading.Raw)]);
        var reason = Proposal(7);
        await Rejected(() => inspector.ProposeAsync(root, id, reason with
            { Targets = [reason.Targets[0] with { Failure = first.Reference }] }), "IPQC_RETEST_TARGET_INVALID");
        var self = await review.ProposeAsync(root, id, reason);
        IpqcActivateV1 Activation(IpqcObservationResultV1 proposed, Guid decision) =>
            new(Guid.NewGuid(), proposed.Revision, task.Digest, proposed.Packet!.Reference, decision);
        var selfBody = Activation(self, Guid.NewGuid());
        await Rejected(() => review.ActivateAsync(root, id, selfBody), "IPQC_APPROVAL_NOT_INDEPENDENT");
        await Rejected(() => inspector.ActivateAsync(root, id, selfBody), "IPQC_APPROVAL_NOT_INDEPENDENT");
        var old = await inspector.ProposeAsync(root, id, Proposal(8));
        var oldApproval = Activation(old, await approve(old.Packet!));
        var next = await inspector.ProposeAsync(root, id, Proposal(9));
        await Rejected(() => review.ActivateAsync(root, id, oldApproval), "EXPECTED_MISMATCH", 409);
        await Rejected(() => review.ActivateAsync(root, id, oldApproval with { ExpectedRevision = 10 }), "EXPECTED_MISMATCH", 409);
        var wrong = Activation(next, oldApproval.DecisionId);
        await Rejected(() => review.ActivateAsync(root, id, wrong), "IPQC_APPROVAL_INVALID");
        var revoked = Activation(next, await approve(next.Packet!));
        var inbox = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "oa-inbox");
        Assert.Equal(1, await h.Db.Sys_RoleActions.Where(r => r.MenuId == inbox.MenuId && r.RoleId == 72 &&
            r.ActionCode == "approve").ExecuteDeleteAsync());
        await Rejected(() => review.ActivateAsync(root, id, revoked), "IPQC_APPROVAL_INVALID");
        await EngineeringAction(h, "oa-inbox", "approve");
        var scopeVersion = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT row_version AS "Value" FROM cp6_scope_authorization_v1.fences
            WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND logical_domain='WF_AUTH'
            """).SingleAsync();
        var disabled = await ScopeAdmin(h).RegisterAsync(new(Guid.NewGuid(), scopeVersion.ToString("D"), false, "撤销审批权限代次"));
        await ScopeAdmin(h).RegisterAsync(new(Guid.NewGuid(), disabled.Mapping.RowVersion.ToString("D"), true, "重启为新代次"));
        await Rejected(() => review.ActivateAsync(root, id, revoked), "IPQC_APPROVAL_INVALID");
        var proposal = Proposal(10);
        var proposed = await AsMember(() => inspector.ProposeAsync(root, id, proposal));
        await RetestStaging(h, database, task, proposed);
        var approved = Activation(proposed, await approve(proposed.Packet!));
        foreach (var bad in new[] { approved.Packet with { Owner = "OTHER" }, approved.Packet with { Digest = "" },
            approved.Packet with { Id = Guid.Empty }, approved.Packet with { Version = "2" }, null })
            await Rejected(() => review.ActivateAsync(root, id, approved with { Packet = bad! }), "IPQC_COMMAND_INVALID", 400);
        var activated = await BeforeSeal(11, () => AsMember(() => review.ActivateAsync(root, id, approved)));
        var episode = activated.Episode!;
        await RejectMixedApproval(h, episode, oldApproval.DecisionId);
        episodes.Add(episode.Reference);
        var extra = Assert.Single(episode.Slots);
        Assert.NotEqual(initial.Id, extra.Id);
        Assert.Equal(initial.Range, extra.Range);
        Assert.Equal("MEASURING", activated.State);
        Assert.Equal(5, (await inspector.ReadAsync(root, id, "12")).Slots.Length);
        Assert.Equal(4, (await inspector.ReadAsync(root, id, "11")).Slots.Length);
        await Rejected(() => Seal(Freeze(12)), incomplete);
        var ruling = new IpqcRuleV1(Guid.NewGuid(), 12, task.Digest, episode.Reference, proposal.Reason, [extra.Id]);
        await Rejected(() => review.RuleAsync(root, id, episode.Reference.Id, ruling with { SlotIds = [initial.Id] }), "IPQC_RULING_INVALID");
        var ruled = await AsMember(() => review.RuleAsync(root, id, episode.Reference.Id, ruling));
        rulings.Add(ruled.Ruling!.Reference);
        var repeat = await inspector.ObserveAsync(root, id, new(Guid.NewGuid(), 13, task.Digest, [await Capture(extra, 13)]));
        var good = Assert.Single(repeat.Observations);
        Assert.Equal("PASS", good.Outcome);
        chain.Add(good);
        await Rejected(() => Seal(Freeze(14)), incomplete);
        await review.ReviewAsync(root, id, Check(14, "VERIFY", good));
        var freeze = Freeze(15);
        foreach (var omitted in new[] { freeze with { Failures = [failed.Reference] }, freeze with { Corrections = [] },
            freeze with { Episodes = [] }, freeze with { Rulings = [] }, freeze with { Slots = freeze.Slots[1..] } })
            await Rejected(() => Seal(omitted), incomplete);
        var pending = await inspector.ProposeAsync(root, id, Proposal(15));
        var lateApproval = Activation(pending, await approve(pending.Packet!));
        var late = correction with { OperationId = Guid.NewGuid(), ExpectedRevision = 16, Previous = failed.Reference,
            Reading = await Capture(initial, 16) };
        var release = Freeze(16);
        var lateReview = Check(16, "RETURN", failed);
        await using var peer2 = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant }, null, new ReleasePlans());
        await using var peer3 = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant }, null, new ReleasePlans());
        await using var peer4 = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant }, null, new ReleasePlans());
        var sessions = new[] { peer, peer2, peer3, peer4 };
        foreach (var session in sessions.Skip(1)) await session.Database.OpenConnectionAsync();
        var pids = sessions.Select(x => ((NpgsqlConnection)x.Database.GetDbConnection()).ProcessID).ToArray();
        var otherReviewer = Service(reviewer with { Db = peer2 });
        var approver = Service(reviewer with { Db = peer3 });
        var duplicate = Service(reviewer with { Db = peer4 });
        fault.Abort = true;
        fault.Attempts = 0;
        lost.Armed = true;
        Task<string>[]? conflicts = null;
        Task<IpqcObservationResultV1>? replay = null;
        fault.AfterWrite = async cmd =>
        {
            if (fault.Attempts == 1) return;
            fault.AfterWrite = null;
            conflicts = [
                Denied(() => writer.CorrectAsync(root, id, first.Reference.Id, late), 409),
                Denied(() => otherReviewer.ReviewAsync(root, id, lateReview), 409),
                Denied(() => approver.ActivateAsync(root, id, lateApproval), 409)
            ];
            replay = duplicate.FreezeAsync(root, id, release);
            await using var wait = cmd.Connection!.CreateCommand();
            wait.Transaction = cmd.Transaction;
            wait.CommandText = $"SELECT bool_and(cardinality(pg_blocking_pids(p))>0) FROM unnest(ARRAY[{string.Join(",", pids)}]) p";
            for (var i = 0; i < 300; i++)
            {
                if (await wait.ExecuteScalarAsync() is true) return;
                await Task.Delay(25);
            }
            Assert.Fail("后到的更正、复核、批准和同号重试必须全部进入锁等待");
        };
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => AsMember(() => Seal(release)), 503));
        Assert.Equal(2, fault.Attempts);
        Assert.NotNull(conflicts);
        Assert.All(await Task.WhenAll(conflicts), code => Assert.Equal("IPQC_RESULT_FROZEN", code));
        Assert.NotNull(replay);
        var frozen = await review.ObservationOriginalAsync(root, id, "I15", release.OperationId);
        Assert.Equal(Bytes(frozen), Bytes(await replay));
        Assert.Equal("FROZEN", frozen.State);
        Assert.Equal(17, frozen.Revision);
        var result = frozen.ResultSet!;
        Assert.Equal(5, result.Slots.Length);
        Assert.Equal(2, result.Requirements.Length);
        Assert.Equal("FAIL", result.Requirements.Single(r => r.RequirementId == "length").Outcome);
        Assert.Equal("FAIL", result.Slots.Single(x => x.Slot.Id == initial.Id).Outcome);
        Assert.Equal("PASS", result.Slots.Single(x => x.Slot.Id == extra.Id).Outcome);
        Assert.Equal(new[] { first.Reference, failed.Reference }, result.Failures.Select(x => x.Reference));
        Assert.Equal(first.Reference, Assert.Single(result.Corrections).Previous);
        Assert.Equal(Bytes(episode), Bytes(Assert.Single(result.Episodes)));
        Assert.Equal(Bytes(ruled.Ruling), Bytes(Assert.Single(result.Rulings)));
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_ipqc_v1.result_sets WHERE task_id={id}
            """).SingleAsync());
        Assert.Equal("REGISTERED", (await review.CheckObservationAsync(root, id, "I15", release.OperationId, 16)).State);
        Assert.Equal("IPQC_RESULT_FROZEN", (await review.CheckObservationAsync(root, id, "I15", Guid.NewGuid(), 17)).Reason);
        await Rejected(() => Seal(release with { Failures = [] }), "ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
        await Rejected(() => inspector.ObserveAsync(root, id, new(Guid.NewGuid(), 17, task.Digest, [good.Reading])), "IPQC_RESULT_FROZEN", 409);
        foreach (var receipt in new[] { proposed, activated, ruled, frozen })
        {
            var service = receipt.ActorId == h.User ? inspector : review;
            var upper = Guid.Parse(receipt.OperationId.ToString("D").ToUpperInvariant());
            Assert.Equal(Bytes(receipt), Bytes(await service.ObservationOriginalAsync(root, id, receipt.Action, upper)));
        }
        await RoleSql($"REVOKE {group} FROM {member}");
        await RoleSql($"SET SESSION AUTHORIZATION {member}");
        try
        {
            var revokedRead = await Assert.ThrowsAsync<PostgresException>(() => RoleSql("SELECT 1 FROM cp6_ipqc_v1.result_sets"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, revokedRead.SqlState);
        }
        finally { await RoleSql("RESET SESSION AUTHORIZATION"); }
        var api = new QualityInspectionController(null!);
        Task<byte[]> HiddenOriginal(IpqcOwnerV1 reader, Guid operation) => IpqcDenial(api,
            () => api.IpqcObservationOriginal(root, id, "I15", operation, reader, default), 404);
        var absent = await HiddenOriginal(review, Guid.NewGuid());
        Assert.Equal(absent, await HiddenOriginal(inspector, frozen.OperationId));
        Assert.Equal(absent, await IpqcDenial(api, () => api.IpqcObservationRevision(root, id, 999, review, default), 404));
        f.Source.Visible = false;
        Assert.Equal(absent, await HiddenOriginal(review, frozen.OperationId));
        Assert.Equal(absent, await IpqcDenial(api, () => api.IpqcFreeze(root, id, release with { Failures = [] }, review, default), 404));
        f.Source.Visible = true;
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == OperationsOwnerV1.Quality);
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.RoleId == 72 && r.ActionCode == "ipqc.freeze").ExecuteDeleteAsync();
        Assert.Equal(absent, await HiddenOriginal(review, frozen.OperationId));
        Assert.Equal(absent, await IpqcDenial(api, () => api.IpqcObservationCheck(root, id, "I15", frozen.OperationId, 16, review, default), 404));
        await using var foreign = await SeedForDatabase(database);
        await RegisterScope(foreign);
        foreach (var resource in new[] { OperationsOwnerV1.Mes, OperationsOwnerV1.Production, OperationsOwnerV1.Quality })
            await EngineeringAction(foreign, resource, "query");
        await EngineeringAction(foreign, OperationsOwnerV1.Quality, "ipqc.freeze");
        Assert.Equal(absent, await HiddenOriginal(Service(foreign), frozen.OperationId));
    }

    private async Task RetestStaging(Harness h, string database, IpqcTaskV1 task, IpqcObservationResultV1 proposed)
    {
        var store = new IpqcStoreV1(h.Db, ScopeEnvironment, "DEMO");
        var root = task.Source.Key.RootId;
        var operation = Guid.NewGuid();
        var packet = IpqcApprovalV1.Freeze(proposed.Packet!.Data with { Id = operation, TaskRevision = proposed.Revision });
        var staged = proposed with { Packet = packet, OperationId = operation, Revision = proposed.Revision + 1 };
        var before = await ResultCounts(h);
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ExecutionAuthority(h).ExecuteAsync<int>(OperationsOwnerV1.Quality, "query", true, async (a, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                async Task Invisible()
                {
                    Assert.Null(await store.ObservationOriginal(root, task.Id, operation, a.ActorId, "I12", ct));
                    Assert.Null(await IpqcApprovalV1.Original(h.Db, ScopeEnvironment, packet.SubmissionId, ct));
                    Assert.False(await peer.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM cp6_ipqc_v1.retest_packets WHERE submission_id={packet.SubmissionId}) AS "Value"
                        """).SingleAsync(ct));
                }
                await tx.CreateSavepointAsync("packet", ct);
                await store.SaveObservation(a, task, Bytes(new { operation }), staged, ct);
                await Invisible();
                await tx.RollbackToSavepointAsync("packet", ct);
                await Invisible();
                await store.SaveObservation(a, task, Bytes(new { operation }), staged, ct);
                await tx.ReleaseSavepointAsync("packet", ct);
                await Invisible();
                throw new InvalidOperationException("整笔回滚");
            }));
        Assert.Equal("整笔回滚", error.Message);
        Assert.Equal(before, await ResultCounts(h));
    }

    private static Task<long[]> ResultCounts(Harness h) => h.Db.Database.SqlQueryRaw<long[]>("""
        SELECT ARRAY[(SELECT count(*) FROM cp6_ipqc_v1.task_revisions),(SELECT count(*) FROM cp6_ipqc_v1.slots),
            (SELECT count(*) FROM cp6_ipqc_v1.retest_packets),(SELECT count(*) FROM cp6_ipqc_v1.approval_evidence),
            (SELECT count(*) FROM cp6_ipqc_v1.retest_episodes),(SELECT count(*) FROM cp6_ipqc_v1.rulings),
            (SELECT count(*) FROM cp6_ipqc_v1.result_sets),(SELECT count(*) FROM cp6_ipqc_v1.result_slots),
            (SELECT count(*) FROM cp6_main_owner_v1.operations)] AS "Value"
        """).SingleAsync();

    private static async Task RejectSelfReview(Harness h, IpqcTaskV1 task, IpqcObservationV1 original, IpqcObservationResultV1 verified)
    {
        var before = await ResultCounts(h);
        var item = verified.Reviews.Single() with { ActorId = original.ActorId, TaskRevision = verified.Revision };
        var forged = verified with { OperationId = Guid.NewGuid(), Revision = verified.Revision + 1,
            ActorId = original.ActorId, Reviews = [item], CurrentReviews = [item] };
        // 绕过业务服务直达存储。命令和复核人完全一致，唯独复核人也是原观察录入人。
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            ExecutionAuthority(h).ExecuteAsync<int>(OperationsOwnerV1.Quality, "query", true, async (a, ct) =>
            {
                await new IpqcStoreV1(h.Db, ScopeEnvironment, "DEMO").SaveObservation(a, task, Bytes(item), forged, ct);
                return 1;
            }));
        var sql = Assert.IsType<PostgresException>(failure.GetBaseException());
        Assert.Equal(PostgresErrorCodes.CheckViolation, sql.SqlState);
        Assert.Equal("IPQC_REVIEW_NOT_INDEPENDENT", sql.MessageText);
        Assert.Equal(before, await ResultCounts(h));
    }

    private static async Task RejectMixedApproval(Harness h, IpqcEpisodeV1 episode, Guid otherDecision)
    {
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        // 同一任务、同一批准人，换入另一份真实决定。必须在唯一键检查前由同事实校验拒绝。
        var error = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_ipqc_v1.approval_evidence(tenant_id,environment_id,mode,root_id,task_id,task_revision,
                approval_owner,approval_id,approval_version,approval_digest,approver,stream_id,decision_id,decision_version,
                packet_id,packet_version,packet_digest,proposer,authority_owner,authority_id,authority_version,authority_digest,body)
            SELECT tenant_id,environment_id,mode,root_id,task_id,task_revision,approval_owner,approval_id,approval_version,
                approval_digest,approver,stream_id,{otherDecision},decision_version,packet_id,packet_version,packet_digest,proposer,
                authority_owner,authority_id,authority_version,authority_digest,body
            FROM cp6_ipqc_v1.approval_evidence WHERE tenant_id={h.Tenant} AND approval_id={episode.Reference.Id}
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal("IPQC_APPROVAL_INVALID", error.MessageText);
        await tx.RollbackAsync();
    }

    // 只为本任务登记隔离审批业务，沿用短例已发布的设计器、真实角色和人票。
    private async Task<Func<IpqcPacketV1, Task<Guid>>> RetestWorkflow(Harness h, Harness reviewer)
    {
        var db = h.Db;
        var flows = Authoring(h);
        var binding = BindingOwner(h, flows);
        var head = await flows.ReadHeadAsync("binding-flow");
        var active = (await flows.ActivationPreviewAsync("binding-flow")).Current;
        var draft = await flows.CreateNextDraftAsync("binding-flow", NextDraftCommand(head.Version, active.PublishedVersionId!.Value, "retest-next"));
        var schema = $$"""
            {"start":"s","nodes":[{"id":"s","type":"start"},{"id":"a","type":"approval","approverStrategy":"Specified","approverUserId":"{{reviewer.User:D}}","countersign":"all"},{"id":"e","type":"end"}],"edges":[{"from":"s","to":"a"},{"from":"a","to":"e"}]}
            """;
        var edit = await flows.SaveAsync("binding-flow", AuthoringCommand("retest-edit", draft.ResourceVersion,
            "隔离复测审批", schema));
        var published = await flows.PublishAsync("binding-flow", PublicationCommand(await Preview(flows, "binding-flow", edit), "retest-publish"));
        var principal = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_binding_v2.registrations(tenant_id,environment_id,biz_type,subject_kind,owner,revision,snapshot_schema,
                snapshot_fields,enabled,service_principal,audience,fixed_route,evidence_mode)
            VALUES ({h.Tenant},{ScopeEnvironment},{IpqcApprovalV1.Biz},{IpqcApprovalV1.Kind},{IpqcApprovalV1.Owner},{Guid.NewGuid()},
                {IpqcApprovalV1.Schema},'[]',true,{principal},'CP6.Services',{IpqcApprovalV1.Route},'DEMO')
            """);
        var at = BindingTime();
        await binding.SaveAsync(null, null, BindingBytes(BindingInput(published.Result!.Publication!.VersionId, at) with {
            BizType = IpqcApprovalV1.Biz, SubjectKind = IpqcApprovalV1.Kind, DetailRoute = "/mes/inspections/{bizId}" }));
        var fence = ScopeFence(h);
        var tool = ToolApproval(h);
        ApprovalBusinessEvidenceV2 Evidence(Harness actor) => new(tool, ipqc: new(db, fence, ExecutionAuthority(actor)));
        var intake = new ApprovalIntakeOwnerV2(db, fence, new IntakeAuthority(new(ScopeEnvironment, h.Tenant, principal,
            "SIMULATED-IPQC", "CP6.Services", "1", true, "DEMO")), tool, flows, Evidence(h)) { ReceiveClock = () => at.AddSeconds(1) };
        return async packet =>
        {
            var accepted = await intake.SubmitAsync(packet.Submission);
            Assert.Equal(packet.SubmissionId, accepted.Ack.SubmissionId);
            var run = await Starter(h).RunAsync(h.Tenant);
            Assert.Equal("RUNNING", run.State);
            var decisions = new ApprovalTaskDecisionOwnerV2(db, fence, TaskAuthority(reviewer), tool, Evidence(reviewer));
            var work = await db.Wf_FlowTasks.AsNoTracking().SingleAsync(x => x.InstanceId == run.InstanceId && x.AssigneeId == reviewer.User);
            var detail = await decisions.ContextAsync(work.Id);
            var outcome = await decisions.DecideAsync(work.Id, new(Guid.NewGuid(), "approve", "核准原包复测范围",
                detail.TaskRowVersion, detail.InstanceRowVersion), null, "\"" + detail.TaskRowVersion + "\"");
            Assert.NotNull(outcome.Result.DecisionId);
            return outcome.Result.DecisionId.Value;
        };
    }
}
