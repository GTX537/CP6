using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 仅模拟外部资格和现场采集。当前头、覆盖、权限、期限和原始值都由产品重新比对。
    private sealed class ObservationSite : IIpqcEligibilitySourceV1
    {
        internal readonly Dictionary<Guid, IpqcReadingV1> Captured = [];
        internal Func<IpqcEligibilityFactV1, IpqcEligibilityFactV1>? Change;
        internal Func<Task>? BeforeFinalRead;


        internal static EngineeringSourceRefV1 Reference(string owner, string id) =>
            new(owner, IpqcIdentityV1.Derive(id, Guid.Empty), "1", MaterialValuesV1.Digest(id));

        public async Task<IpqcEligibilityLeaseV1?> ReadAsync(CP6Context db, IpqcEligibilityScopeV1 scope,
            EngineeringSourceRefV1? capture, bool hold, CancellationToken ct)
        {
            if (!hold && capture != null && BeforeFinalRead is { } wait)
            {
                BeforeFinalRead = null;
                await wait();
            }
            var facts = new List<IpqcEligibilityFactV1>();
            foreach (var kind in new[] { "METHOD", "SPECIFICATION", "EQUIPMENT", "CALIBRATION", "ENVIRONMENT", "ACTOR_AUTHORITY" })
            {
                var reference = kind switch
                {
                    "METHOD" => scope.Method,
                    "SPECIFICATION" => scope.Specification,
                    _ => Reference("QA-IPQC-ELIGIBILITY", kind + scope.ActorId)
                };
                var fact = new IpqcEligibilityFactV1(kind, reference, reference,
                    Reference("QA-IPQC-ELIGIBILITY", "authority/" + kind),
                    Reference("QA-IPQC-ELIGIBILITY", "coverage/" + kind), scope, true,
                    scope.ObservedAt.AddHours(-1), scope.ObservedAt.AddHours(1), null);
                facts.Add(Change?.Invoke(fact) ?? fact);
            }
            return new(db.Database.CurrentTransaction!, facts.ToArray(),
                capture == null ? null : Captured.GetValueOrDefault(capture.Id));
        }
    }

    private sealed class ObservationFault : DbCommandInterceptor
    {
        internal bool Abort;
        internal int Attempts;
        internal int Locks;
        internal Func<DbCommand, Task>? AfterWrite;
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("/* ipqc-admission */")) Locks++;
            if (!command.CommandText.Contains("INSERT INTO cp6_ipqc_v1.task_revisions")) return result;
            Attempts++;
            if (AfterWrite != null) await AfterWrite(command);
            if (!Abort) return result;
            Abort = false;
            await using var abort = command.Connection!.CreateCommand();
            abort.Transaction = command.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001' USING MESSAGE='模拟观察整笔重试'; END $$";
            await abort.ExecuteNonQueryAsync(ct);
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0905_B1_measure_correct_review_recover_and_revoke()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261225110000_QuoteIssueAndSourceV1");
        var fault = new ObservationFault();
        var lost = new WorkOrderIntakeLostCommit();
        await using var h = await SeedForDatabase(database, [new ReleasePlans(), fault, lost]);
        var (f, fixture, plan, active) = await RevisionPolicy(h, "IPQC", measurements: true);
        var binding = Assert.Single(fixture.Plan.Bindings);
        var scope = binding.Scope;
        var reviewer = DecisionActor(h, fixture.Professional.First);
        f.Source.IpqcReader = reviewer.User;
        foreach (var action in new[] { "ipqc.resolve", "ipqc.bind", "ipqc.inspect", "ipqc.review" })
            await EngineeringAction(h, OperationsOwnerV1.Quality, action);
        f.Source.Mapping = SiteMapping() with { UnitRef = scope.PopulationUnit };
        var start = await SendExecution(f, 0, "START");
        await ApplyExecution(f, start);
        await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "2"));
        var key = new IpqcSourceKeyV1(f.Root, "EXEC", start.Fact.Id, "2");
        var site = new ObservationSite();
        IpqcOwnerV1 Service(Harness session, bool connected = true)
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
            // 沿用修订短例的模拟下达，真实执行链和冻结策略仍逐次读取。
            return new(db, auth, fence, new("DEMO"), f.Other(session), qap, participant, connected ? [site] : [])
            {
                ReleaseProjection = (chain, source) => new(binding, active, plan, scope.Site, scope.Purpose, null, false)
            };
        }
        var owner = Service(h);
        var review = Service(reviewer);
        var resolved = await owner.ResolveAsync(new(Guid.NewGuid(), key));
        var bind = new IpqcBindV1(Guid.NewGuid(), key, resolved.OperationId, resolved.Digest);
        var task = await owner.BindAsync(bind);
        Assert.Equal(4, task.Slots.Length);
        var role = await MigrateObservations(h, database);
        Assert.Equal(Bytes(task), Bytes(await owner.OriginalAsync(f.Root, bind.OperationId)));
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        var numeric = task.Slots.First(x => x.RequirementId == "length");
        var code = task.Slots.First(x => x.RequirementId != "length");
        var api = new QualityInspectionController(null!);
        Task<IpqcEligibilityV1> Preview(IpqcOwnerV1 service, IpqcSlotV1 slot, long version) =>
            service.EligibilityAsync(f.Root, task.Id, slot.Id, version, at);
        async Task<IpqcReadingV1> Capture(IpqcSlotV1 slot, string? value, string? symbol, long version)
        {
            var eligibility = await Preview(owner, slot, version);
            var unit = task.Plan.Instructions.Single(r => r.RequirementId == slot.RequirementId).MeasurementUnitRef;
            var read = new IpqcReadingV1(slot.Id, value, symbol, unit, at,
                ObservationSite.Reference("MES_SITE", Guid.NewGuid().ToString("D")), eligibility.Digest);
            site.Captured.Add(read.Raw.Id, read);
            return read;
        }
        var expires = DateTimeOffset.UtcNow.AddSeconds(8);
        site.Change = fact => fact.Kind == "METHOD" ? fact with { ValidTo = expires } : fact;
        var expiring = await Capture(numeric, "10", null, 1);
        var stable = await Capture(code, null, "OK", 1);
        site.BeforeFinalRead = async () =>
        {
            var remaining = expires - DateTimeOffset.UtcNow;
            Assert.True(remaining > TimeSpan.Zero);
            await Task.Delay(remaining + TimeSpan.FromMilliseconds(30));
        };
        Assert.Equal("IPQC_INELIGIBLE", await Denied(() => owner.ObserveAsync(f.Root, task.Id,
            new(Guid.NewGuid(), 1, task.Digest, [expiring, stable])), 422));
        Assert.Null(site.BeforeFinalRead);
        Assert.Equal(0, await ObservationCount(h));
        site.Change = null;
        var first = await Capture(numeric, "12.01", null, 1);
        var other = await Capture(code, null, "OK", 1);
        IpqcBatchV1 Batch(params IpqcReadingV1[] values) => new(Guid.NewGuid(), 1, task.Digest, values);
        Task<IpqcObservationResultV1> Send(IpqcBatchV1 request) => owner.ObserveAsync(f.Root, task.Id, request);
        var batch = Batch(first, other);
        Task<IpqcRegistrationV1> Check(Guid operation, long version) =>
            owner.CheckObservationAsync(f.Root, task.Id, "I09", operation, version);
        var unregistered = await Check(batch.OperationId, 1);
        Assert.Equal("NOT_REGISTERED", unregistered.State);
        Assert.Equal("UNDETERMINED", unregistered.Reason);
        Assert.Equal("OWNER_PROTOCOL_NOT_READY", await Denied(() => Preview(Service(h, false), numeric, 1), 409));
        foreach (var kind in new[] { "METHOD", "SPECIFICATION", "EQUIPMENT", "CALIBRATION", "ENVIRONMENT", "ACTOR_AUTHORITY" })
        {
            site.Change = fact => fact.Kind == kind ? fact with { Granted = false } : fact;
            Assert.Equal("IPQC_INELIGIBLE", await Denied(() => Send(batch), 422));
        }
        foreach (var change in new Func<IpqcEligibilityFactV1, IpqcEligibilityFactV1>[]
        {
            x => x with { Head = x.Head with { Version = "2" } },
            x => x with { Authority = null! }, x => x with { Coverage = x.Coverage with { Digest = "" } },
            x => x with { Fact = x.Fact with { Owner = "OTHER" } }, x => x with { Fact = x.Fact with { Id = Guid.Empty } },
            x => x with { Scope = x.Scope with { ActorId = Guid.NewGuid() } }, x => x with { RevokedAt = at }
        })
        {
            site.Change = change;
            Assert.Equal("IPQC_INELIGIBLE", await Denied(() => Preview(owner, numeric, 1), 422));
        }
        site.Change = null;
        foreach (var bad in new[] { other with { Value = "1" }, other with { Code = null }, other with { Code = "GOOD" },
            other with { Unit = other.Unit with { Version = "2" } }, first with { Value = "10.000" },
            first with { Value = null, Code = "OK" } })
        {
            site.Captured[bad.Raw.Id] = bad;
            await Denied(() => Send(Batch(bad.SlotId == first.SlotId ? other : first, bad)), 422);
        }
        site.Captured[first.Raw.Id] = first;
        site.Captured[other.Raw.Id] = other;
        Assert.Equal(0, await ObservationCount(h));
        fault.AfterWrite = _ =>
        {
            site.Change = x => x.Kind == "METHOD" ? x with { RevokedAt = at.AddSeconds(1) } : x;
            return Task.CompletedTask;
        };
        Assert.Equal("IPQC_INELIGIBLE", await Denied(() => Send(batch), 422));
        fault.AfterWrite = null;
        site.Change = null;
        Assert.Equal(0, await ObservationCount(h));
        fault.Abort = true;
        fault.Attempts = 0;
        lost.Armed = true;
        await h.Db.Database.OpenConnectionAsync();
        using var quote = new NpgsqlCommandBuilder();
        var member = quote.QuoteIdentifier(role.Member);
        var group = quote.QuoteIdentifier(role.Group);
        async Task RoleSql(string sql) => await new NpgsqlCommand(sql,
            (NpgsqlConnection)h.Db.Database.GetDbConnection()).ExecuteNonQueryAsync();
        await RoleSql($"SET SESSION AUTHORIZATION {member}");
        try
        {
            Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => Send(batch), 503));
        }
        finally { await h.Db.Database.ExecuteSqlRawAsync("RESET SESSION AUTHORIZATION"); }
        Assert.Equal(2, fault.Attempts);
        await RoleSql($"REVOKE {group} FROM {member}");
        await RoleSql($"SET SESSION AUTHORIZATION {member}");
        try
        {
            var revoked = await Assert.ThrowsAsync<PostgresException>(() => RoleSql("SELECT 1 FROM cp6_ipqc_v1.observations"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, revoked.SqlState);
        }
        finally { await RoleSql("RESET SESSION AUTHORIZATION"); }
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT has_table_privilege({role.Member},'cp6_ipqc_v1.observations','SELECT,INSERT') AS "Value"
            """).SingleAsync());
        Task<IpqcObservationResultV1> Original(Guid operation) => owner.ObservationOriginalAsync(f.Root, task.Id, "I09", operation);
        var saved = await Original(batch.OperationId);
        var upper = System.Text.Json.JsonSerializer.Deserialize<IpqcBatchV1>(
            System.Text.Json.JsonSerializer.Serialize(batch).Replace(batch.OperationId.ToString("D"),
                batch.OperationId.ToString("D").ToUpperInvariant()))!;
        Assert.Equal(Bytes(saved), Bytes(await Send(upper)));
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() => Send(batch with { Readings = [other] }), 409));
        Assert.Equal(2, saved.Revision);
        var check = await Check(batch.OperationId, 1);
        Assert.Equal("REGISTERED", check.State);
        Assert.Equal(Bytes(saved), Bytes(check.Result));
        Assert.Equal("REJECTED_BEFORE_REGISTRATION", (await Check(Guid.NewGuid(), 1)).State);
        Assert.Equal(Bytes(saved), Bytes(await review.ObservationRevisionAsync(f.Root, task.Id, 2)));
        await Denied(() => review.ObservationOriginalAsync(f.Root, task.Id, "I09", batch.OperationId), 404);
        var fail = Assert.Single(saved.Observations, o => o.Outcome == "FAIL");
        Assert.Equal(first, fail.Reading);
        Assert.Equal(other, Assert.Single(saved.Observations, o => o.Outcome == "PASS").Reading);
        Assert.Equal(6, fail.Eligibility.Facts.Length);
        Assert.Equal("INITIAL_ALREADY_RECORDED", await Denied(() => Send(Batch(first) with { ExpectedRevision = 2 }), 409));
        var item = new IpqcReviewItemV1(fail.Reference, "VERIFY", ["原值复核"]);
        var verify = new IpqcReviewV1(Guid.NewGuid(), 2, task.Digest, [item]);
        Assert.Equal("IPQC_REVIEW_NOT_INDEPENDENT", await Denied(() => owner.ReviewAsync(f.Root, task.Id, verify), 422));
        var verified = await review.ReviewAsync(f.Root, task.Id, verify);
        Assert.Equal(3, verified.Revision);
        Assert.Equal(Bytes(verified), Bytes(await review.ObservationOriginalAsync(f.Root, task.Id, "I11", verify.OperationId)));
        await ObservationTransactionProbes(reviewer, database, task, verified, fault);
        var corrected = await Capture(numeric, "10.00", null, 3);
        var fix = new IpqcCorrectionV1(Guid.NewGuid(), 3, task.Digest, fail.Reference, corrected, "录入有误");
        Task<IpqcObservationResultV1> Correct(IpqcCorrectionV1 body) => owner.CorrectAsync(f.Root, task.Id, fail.Reference.Id, body);
        Assert.Equal("EXPECTED_MISMATCH", await Denied(() => Correct(fix with { Previous = fail.Reference with { Version = "2" } }), 409));
        var accepted = await Correct(fix);
        Assert.Equal(Bytes(accepted), Bytes(await owner.ObservationOriginalAsync(f.Root, task.Id, "I10", fix.OperationId)));
        Assert.Equal("PASS", Assert.Single(accepted.Observations).Outcome);
        Assert.Equal("FAIL", (await Original(batch.OperationId)).Observations.Single(x => x.Reference == fail.Reference).Outcome);
        Assert.Empty(accepted.CurrentReviews);
        var latest = new IpqcReviewV1(Guid.NewGuid(), 4, task.Digest,
            [new(accepted.Observations.Single().Reference, "RETURN", ["待核对"])]);
        Assert.Equal("IPQC_REVIEW_NOT_INDEPENDENT", await Denied(() => owner.ReviewAsync(f.Root, task.Id, latest), 422));
        Assert.Equal("EXPECTED_MISMATCH", await Denied(() => review.ReviewAsync(f.Root, task.Id, verify with { OperationId = Guid.NewGuid() }), 409));
        Assert.Equal("EXPECTED_MISMATCH", await Denied(() => review.ReviewAsync(f.Root, task.Id,
            verify with { OperationId = Guid.NewGuid(), ExpectedRevision = 4 }), 409));
        Assert.Equal("4", (await owner.ReadAsync(f.Root, task.Id, "4")).Revision);
        await ObservationRace(h, database, Service(h), Service, task, await Capture(task.Slots.Last(x => x.RequirementId == "length"), "10", null, 4));
        var returned = await review.ReviewAsync(f.Root, task.Id, latest with { ExpectedRevision = 5 });
        Assert.Equal("RETURNED", returned.State);
        Assert.Equal("RETURN", Assert.Single(returned.CurrentReviews).Item.Action);
        await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "3"));
        Assert.Equal("STALE_HEAD", await Denied(() => Send(Batch(other) with { ExpectedRevision = 6 }), 409));
        Assert.Equal(Bytes(saved), Bytes(await Original(batch.OperationId)));
        Task<byte[]> Missing(Guid operation) => IpqcDenial(api, () => api.IpqcObservationOriginal(f.Root, task.Id, "I09", operation, owner, default), 404);
        var absent = await Missing(Guid.NewGuid());
        Assert.Equal(absent, await IpqcDenial(api, () => api.IpqcObservationRevision(f.Root, task.Id, 99, review, default), 404));
        f.Source.Visible = false;
        Assert.Equal(absent, await IpqcDenial(api, () => api.IpqcObservationRevision(f.Root, task.Id, 2, review, default), 404));
        Assert.Equal(absent, await Missing(batch.OperationId));
        f.Source.Visible = true;
        await PolicyReadScope(h, OperationsOwnerV1.Quality, 4);
        Assert.Equal(absent, await Missing(batch.OperationId));
        await PolicyReadScope(h, OperationsOwnerV1.Quality, 5);
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == OperationsOwnerV1.Quality);
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.RoleId == 72 && r.ActionCode == "ipqc.inspect").ExecuteDeleteAsync();
        Assert.Equal(absent, await Missing(batch.OperationId));
        await using var foreign = await SeedForDatabase(database);
        await RegisterScope(foreign);
        foreach (var resource in new[] { OperationsOwnerV1.Mes, OperationsOwnerV1.Production, OperationsOwnerV1.Quality })
            await EngineeringAction(foreign, resource, "query");
        await EngineeringAction(foreign, OperationsOwnerV1.Quality, "ipqc.inspect");
        Assert.Equal(absent, await IpqcDenial(api, () => api.IpqcObservationOriginal(f.Root, task.Id, "I09",
            batch.OperationId, Service(foreign), default), 404));
    }

    private async Task ObservationTransactionProbes(Harness h, string database, IpqcTaskV1 task,
        IpqcObservationResultV1 committed, ObservationFault fault)
    {
        var store = new IpqcStoreV1(h.Db, ScopeEnvironment, "DEMO");
        var second = new IpqcStoreV1(h.Db, ScopeEnvironment, "DEMO");
        var authority = ExecutionAuthority(h);
        var root = task.Source.Key.RootId;
        var operation = Guid.NewGuid();
        var staged = committed with { OperationId = operation, Revision = committed.Revision + 1 };
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var before = await ObservationCount(h);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authority.ExecuteAsync<int>(OperationsOwnerV1.Quality, "query", true, async (a, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                fault.Locks = 0;
                await tx.CreateSavepointAsync("probe", ct);
                await store.Hold("task", task.FamilyId, ct);
                await second.Hold("task", task.FamilyId, ct);
                Assert.Equal(1, fault.Locks);
                async Task Stage()
                {
                    await store.SaveObservation(a, task, Bytes(new { operation }), staged, ct);
                    Assert.Null(await store.ObservationOriginal(root, task.Id, operation, a.ActorId, staged.Action, ct));
                    Assert.False(await peer.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM cp6_ipqc_v1.task_revisions WHERE operation_id={operation}) AS "Value"
                        """).SingleAsync(ct));
                }
                await Stage();
                await tx.RollbackToSavepointAsync("probe", ct);
                Assert.Null(await store.ObservationOriginal(root, task.Id, operation, a.ActorId, staged.Action, ct));
                await second.Hold("task", task.FamilyId, ct);
                await store.Hold("task", task.FamilyId, ct);
                Assert.Equal(2, fault.Locks);
                await Stage();
                await tx.ReleaseSavepointAsync("probe", ct);
                Assert.Null(await store.ObservationOriginal(root, task.Id, operation, a.ActorId, staged.Action, ct));
                throw new InvalidOperationException("外层回滚");
            }));
        Assert.Equal("外层回滚", failure.Message);
        Assert.Equal(before, await ObservationCount(h));
        Assert.False(await peer.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE operation_id={operation}) AS "Value"
            """).SingleAsync());
    }

    private static Task<int> ObservationCount(Harness h) => h.Db.Database.SqlQueryRaw<int>("""
        SELECT ((SELECT count(*) FROM cp6_ipqc_v1.task_revisions) +
            (SELECT count(*) FROM cp6_ipqc_v1.initial_claims) + (SELECT count(*) FROM cp6_ipqc_v1.observations) +
            (SELECT count(*) FROM cp6_ipqc_v1.reviews))::int AS "Value"
        """).SingleAsync();

    private async Task ObservationRace(Harness h, string database, IpqcOwnerV1 first,
        Func<Harness, bool, IpqcOwnerV1> service, IpqcTaskV1 task, IpqcReadingV1 reading)
    {
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant }, null, new ReleasePlans());
        var second = service(h with { Db = peer }, true);
        var request = new IpqcBatchV1(Guid.NewGuid(), 4, task.Digest, [reading]);
        var rival = request with { OperationId = Guid.NewGuid() };
        async Task<string> Race(IpqcOwnerV1 writer, IpqcBatchV1 command)
        {
            try { await writer.ObserveAsync(task.Source.Key.RootId, task.Id, command); return "COMMITTED"; }
            catch (OrderPriceCorrectionException ex) when (ex.Status == 409) { return ex.Message; }
        }
        var outcomes = await Task.WhenAll(Race(first, request), Race(second, rival));
        Assert.Equal(new[] { "COMMITTED", "INITIAL_ALREADY_RECORDED" }, outcomes.Order().ToArray());
        Assert.Equal(1, await peer.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_ipqc_v1.initial_claims WHERE slot_id={reading.SlotId}
            """).SingleAsync());
        Assert.Equal(1, await peer.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
            WHERE operation_id IN ({request.OperationId},{rival.OperationId})
            """).SingleAsync());
    }

    private async Task<(string Group, string Member)> MigrateObservations(Harness h, string database, bool results = false)
    {
        await using var db = await server.LocalCluster.OpenOwnerAsync(database);
        var group = "observation_" + Guid.NewGuid().ToString("N")[..12];
        var member = group + "_member";
        async Task Run(string sql) => await new NpgsqlCommand(sql, db).ExecuteNonQueryAsync();
        var prior = results ? """
                  SELECT to_jsonb(r)::text AS data FROM cp6_ipqc_v1.task_revisions r UNION ALL
                  SELECT to_jsonb(o)::text FROM cp6_ipqc_v1.observations o UNION ALL
                  SELECT to_jsonb(i)::text FROM cp6_ipqc_v1.initial_claims i UNION ALL
                  SELECT to_jsonb(v)::text FROM cp6_ipqc_v1.reviews v UNION ALL
            """ : "";
        async Task<string[]> Snapshots() => (string[])(await new NpgsqlCommand($"""
            SELECT array_agg(encode(sha256(convert_to(data,'UTF8')),'hex') ORDER BY data)
            FROM ({prior} SELECT to_jsonb(t)::text AS data FROM cp6_ipqc_v1.tasks t UNION ALL
                  SELECT to_jsonb(s)::text FROM cp6_ipqc_v1.slots s UNION ALL
                  SELECT to_jsonb(s)::text FROM cp6_ipqc_v1.sources s UNION ALL
                  SELECT to_jsonb(c)::text FROM cp6_ipqc_v1.commands c UNION ALL
                  SELECT to_jsonb(j)::text FROM cp6_main_owner_v1.operations j UNION ALL
                  SELECT to_jsonb(u)::text FROM cp6_quality_policy_v1.effect_uses u) prior
            """, db).ExecuteScalarAsync())!;
        var before = await Snapshots();
        Assert.NotEmpty(before);
        // 仅隔离库中的业务组具备甲段来源查询、原有表锁与命令写权，乙段授权只由迁移给出。
        await Run($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; GRANT {group} TO {member};
            DO $grants$ DECLARE ns text;
            BEGIN
                FOR ns IN SELECT nspname FROM pg_namespace WHERE nspname='public' OR nspname LIKE 'cp6_%' LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA %I TO {group}',ns);
                    EXECUTE format('GRANT SELECT, UPDATE ON ALL TABLES IN SCHEMA %I TO {group}',ns);
                    EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {group}',ns);
                END LOOP;
            END $grants$;
            GRANT INSERT ON cp6_ipqc_v1.tasks,cp6_ipqc_v1.commands,cp6_ipqc_v1.slots,cp6_main_owner_v1.operations TO {group};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            """);
        if (results)
            await Run($"""
                GRANT INSERT ON cp6_ipqc_v1.task_revisions,cp6_ipqc_v1.observations,cp6_ipqc_v1.reviews,
                    cp6_ipqc_v1.initial_claims TO {group};
                CREATE ROLE {group}_reader;
                GRANT USAGE ON SCHEMA cp6_ipqc_v1 TO {group}_reader;
                GRANT SELECT ON cp6_ipqc_v1.tasks,cp6_ipqc_v1.task_revisions TO {group}_reader;
                """);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Snapshots());
        if (results)
        {
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT has_table_privilege({group + "_reader"},'cp6_ipqc_v1.result_sets','SELECT') AS "Value"
                """).SingleAsync());
            Assert.True(await h.Db.Database.SqlQuery<bool>($"""
                SELECT NOT EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                    WHERE p.pronamespace='cp6_ipqc_v1'::regnamespace AND a.grantee IN (0,to_regrole({member}))) AS "Value"
                """).SingleAsync());
        }
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_ipqc_v1'::regnamespace AND a.grantee IN (0,to_regrole({member}))) AS "Value"
            """).SingleAsync());
        await Run($"""
            CREATE SCHEMA cp6_tenancy_v1;
            CREATE FUNCTION cp6_tenancy_v1.current_tenant_id() RETURNS uuid LANGUAGE sql
            SET search_path=pg_catalog AS $$ SELECT CASE WHEN session_user='{member}' THEN '{h.Tenant:D}'::uuid END $$;
            REVOKE ALL ON FUNCTION cp6_tenancy_v1.current_tenant_id() FROM PUBLIC;
            """);
        return (group, member);
    }
}
