using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData(OperationsOwnerV1.Stock, true)]
    [InlineData(OperationsOwnerV1.EngineeringRevision, false)]
    public async Task Wp0802_postgres_rejects_invalid_fact_parameters_before_owner_retry(string resource, bool snapshot)
    {
        await using var h = await Seed();
        var owner = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http },
            _ => Task.FromResult(h.User), h.Catalog.Capture);

        // 旧重试分支如果丢掉新增参数，会越过校验并进入事务内的动作选择。
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ExecuteAsync<bool>(
            resource, "query", write: true,
            (_, _) => throw new InvalidOperationException("非法参数不应进入业务回调。"),
            actionAtFence: _ => throw new OrderPriceCorrectionException("LEGACY_RETRY_REACHED_FENCE", 409),
            resourceFactSnapshot: snapshot,
            resourceFactSession: snapshot ? null : _ => throw new InvalidOperationException("非法参数不应读取会话。")));

        Assert.Equal(("AUTHORITY_FENCE_UNAVAILABLE", 503), (error.Message, error.Status));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_installs_evidence_intent_and_fact_as_separate_originals()
    {
        await using var h = await Seed();
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT (to_regclass('cp6_resource_fact_v1.evidence') IS NOT NULL
                AND to_regclass('cp6_resource_fact_v1.intents') IS NOT NULL
                AND to_regclass('cp6_resource_fact_v1.decisions') IS NOT NULL) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_202_is_receipt_only_and_worker_recovers_same_intent_once()
    {
        await using var h = await Seed();
        var fixture = await PrepareFacts(h);
        var command = Guid.NewGuid();
        var stageA = await new CP6.WebApi.Controllers.Mes.MachineController(null!)
            .ReceiveResourceFact(fixture.Machine, command, Observation(), fixture.Owner, default);
        var accepted = Assert.IsType<AcceptedResult>(stageA.Result);
        Assert.Equal(202, accepted.StatusCode);
        var first = Assert.IsType<ResourceFactLookupV1>(accepted.Value);
        Assert.Null(first.CommandResult);
        Assert.Empty((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
        Assert.Equal(first, await fixture.Owner.ReceiveActualAsync(fixture.Machine, command, Observation()));
        Assert.Contains(command, await fixture.Worker.PendingCommandsAsync(default));

        await fixture.Worker.ProcessPendingAsync(command, default);
        var terminal = await fixture.Owner.ReadCommandAsync(command);
        Assert.Equal(first.IntentId, terminal.IntentId);
        Assert.Equal("APPLIED", terminal.CommandResult?.DecisionOutcome);
        Assert.Equal(terminal, await fixture.Owner.RetryAsync(first.IntentId));
        Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_fixed_http_original_fact_and_conflict_denial_match_absence_bytes()
    {
        await using var h = await Seed();
        var fixture = await PrepareFacts(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, new Dictionary<string, string>
        {
            ["Security__ResourceWrite__ActiveKeyId"] = "simulation",
            ["Security__ResourceWrite__Keys__simulation"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        });
        var browser = await Login(host, h);
        const string root = "api/mes/res/v1";
        var command = Guid.NewGuid();
        var first = await Register(command, Observation());
        var confirmed = await Resume(first.IntentId);
        var fact = Assert.IsType<ResourceFactReceiptV1>(confirmed.CommandResult);
        Assert.Equal("APPLIED", fact.DecisionOutcome);
        var other = await Register(Guid.NewGuid(), Observation() with { Kind = "ACTUAL_RUN", ReasonRef = null });
        var pending = Assert.IsType<ResourceFactReceiptV1>((await Resume(other.IntentId)).CommandResult);
        Assert.Equal("PENDING", pending.DecisionOutcome);
        string[] absentPaths = [$"{root}/commands/{Guid.NewGuid():D}", $"{root}/facts/{Guid.NewGuid():D}", $"{root}/conflict-sets/{Guid.NewGuid():D}"];
        var absentBodies = new List<byte[]>();
        foreach (var path in absentPaths) absentBodies.Add(await ReadAbsent(path));

        await h.Db.Sys_RoleActions.Where(row => row.MenuId == 310 && row.ActionCode == "fact.read").ExecuteDeleteAsync();
        browser = await Login(host, h);
        string[] revokedPaths = [$"{root}/commands/{command:D}", $"{root}/facts/{fact.FactId:D}", $"{root}/conflict-sets/{pending.ConflictId:D}"];
        for (var i = 0; i < revokedPaths.Length; i++) Assert.Equal(absentBodies[i], await ReadAbsent(revokedPaths[i]));

        async Task<ResourceFactLookupV1> Register(Guid key, ResourceFactObservationV1 observation)
        {
            using var request = OperationsRequest(browser, HttpMethod.Post, $"{root}/machines/{fixture.Machine:D}/facts", observation);
            request.Headers.TryAddWithoutValidation("X-Command-Id", key.ToString("D"));
            using var response = await host.Send(request);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var value = (await response.Content.ReadFromJsonAsync<ResourceFactLookupV1>())!;
            Assert.Null(value.CommandResult);
            return value;
        }

        async Task<ResourceFactLookupV1> Resume(Guid intent)
        {
            using var response = await host.Send(OperationsRequest(browser, HttpMethod.Post, $"{root}/processing-intents/{intent:D}/retry"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ResourceFactLookupV1>())!;
        }

        async Task<byte[]> ReadAbsent(string path)
        {
            using var response = await host.Send(OperationsRequest(browser, HttpMethod.Get, path));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_worker_cannot_replace_revoked_original_actor_and_disclosure_matches_absence()
    {
        await using var h = await Seed();
        var fixture = await PrepareFacts(h);
        var committed = await fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), Observation());
        await fixture.Worker.ProcessPendingAsync(committed.CommandId, default);
        var saved = await fixture.Owner.ReadCommandAsync(committed.CommandId);
        var pending = await fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), Observation());
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == 310 && row.ActionCode == "fact.register").ExecuteDeleteAsync();
        await fixture.Worker.ProcessPendingAsync(pending.CommandId, default);
        Assert.Null((await fixture.Owner.ReadCommandAsync(pending.CommandId)).CommandResult);
        Assert.Equal(saved, await fixture.Owner.ReadCommandAsync(committed.CommandId));
        Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);

        var absent = await ErrorBody(() => fixture.Owner.ReadCommandAsync(Guid.NewGuid()));
        var absentFact = await ErrorBody(() => fixture.Owner.ReadFactAsync(Guid.NewGuid()));
        var absentConflict = await ErrorBody(() => fixture.Owner.ReadConflictAsync(Guid.NewGuid()));
        var absentIntent = await ErrorBody(() => fixture.Owner.RetryAsync(Guid.NewGuid()));
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == 310 && row.ActionCode == "fact.read").ExecuteDeleteAsync();
        Assert.Equal(absent, await ErrorBody(() => fixture.Owner.ReadCommandAsync(committed.CommandId)));
        Assert.Equal(absentFact, await ErrorBody(() => fixture.Owner.ReadFactAsync(saved.CommandResult!.FactId!.Value)));
        Assert.Equal(absentIntent, await ErrorBody(() => fixture.Owner.RetryAsync(pending.IntentId)));
        Assert.Equal(absentConflict, await ErrorBody(() => fixture.Owner.ReadConflictAsync(Guid.NewGuid())));
        var preserved = await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_resource_fact_v1.decisions WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        Assert.Equal(1, preserved);

        static async Task<byte[]> ErrorBody(Func<Task> lookup)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(lookup);
            Assert.Equal(404, error.Status);
            return JsonSerializer.SerializeToUtf8Bytes(new { code = error.Status, message = error.Message });
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_stale_fact_predecessor_and_incomplete_conflict_leave_no_half_effect()
    {
        await using var h = await Seed();
        var fixture = await PrepareFacts(h);
        var first = await fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), Observation());
        await fixture.Owner.RetryAsync(first.IntentId);
        var fact = Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
        var stale = EndRequest(fact) with { ExpectedEffectiveEventId = Guid.NewGuid() };
        var rejected = await fixture.Owner.ReceiveEndAsync(fact.FactId, Guid.NewGuid(), stale);
        Assert.Equal("REJECTED", (await fixture.Owner.RetryAsync(rejected.IntentId)).CommandResult?.Status);
        Assert.Equal(ResourceFactStoreV1.Encode(fact), ResourceFactStoreV1.Encode(
            Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts)));

        var contrary = Observation() with { Kind = "ACTUAL_RUN", Start = FactTime("08:15:00"), End = FactTime("08:30:00"), ReasonRef = null };
        var other = await fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), contrary);
        Assert.Equal("PENDING", (await fixture.Owner.RetryAsync(other.IntentId)).CommandResult?.DecisionOutcome);
        var timeline = await fixture.Owner.ReadTimelineAsync(fixture.Machine);
        Assert.Equal("CONFLICTED", timeline.Currentness);
        var conflict = Assert.Single(timeline.Conflicts);
        var candidate = Assert.Single(timeline.Facts.Where(item => item.CandidateId != null));
        var effective = Assert.Single(timeline.Facts.Where(item => item.Effective != null));
        Assert.Null(candidate.Effective);
        Assert.Equal(ResourceFactStoreV1.Encode(fact.Record), ResourceFactStoreV1.Encode(effective.Effective));
        var incomplete = new ResourceFactResolutionV1(conflict.Version, timeline.TimelineVersion, conflict.MemberDigest,
            [Member(candidate)], "模拟不完整成员", []);
        var group = await fixture.Owner.ReceiveResolutionAsync(conflict.ConflictId, Guid.NewGuid(), incomplete);
        Assert.Equal("REJECTED", (await fixture.Owner.RetryAsync(group.IntentId)).CommandResult?.Status);
        Assert.Equal(timeline.TimelineVersion, (await fixture.Owner.ReadTimelineAsync(fixture.Machine)).TimelineVersion);

        var full = incomplete with { Members = [Member(candidate), Member(effective)] };
        var ordered = full.Members.OrderBy(item => item.FactId).ToArray();
        ordered[1] = ordered[1] with { ExpectedDecisionRevision = "999" };
        var staleSecond = await fixture.Owner.ReceiveResolutionAsync(conflict.ConflictId, Guid.NewGuid(), full with { Members = ordered });
        Assert.Equal("REJECTED", (await fixture.Owner.RetryAsync(staleSecond.IntentId)).CommandResult?.Status);
        var unchanged = await fixture.Owner.ReadTimelineAsync(fixture.Machine);
        Assert.Equal(ResourceFactStoreV1.Encode(timeline), ResourceFactStoreV1.Encode(unchanged));

        var resolution = await fixture.Owner.ReceiveResolutionAsync(conflict.ConflictId, Guid.NewGuid(), full);
        Assert.Equal("APPLIED", (await fixture.Owner.RetryAsync(resolution.IntentId)).CommandResult?.DecisionOutcome);
        var resolved = await fixture.Owner.ReadTimelineAsync(fixture.Machine);
        Assert.True(Assert.Single(resolved.Conflicts).Resolved);
        var kept = Assert.Single(resolved.Facts.Where(item => item.FactId == candidate.FactId));
        Assert.Equal(ResourceFactStoreV1.Encode(candidate.Record), ResourceFactStoreV1.Encode(kept.Record));
        Assert.Null(kept.Effective);
        Assert.NotEqual(candidate.DecisionRevision, kept.DecisionRevision);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_cut_excludes_own_writes_and_later_commit()
    {
        await using var h = await Seed();
        var fixture = await PrepareFacts(h);
        var staged = await fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), Observation());
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var tx = await observer.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var store = new ResourceFactStoreV1(observer);
        var cut = await store.CutAsync(default);
        var original = await store.FindAsync(staged.CommandId, false, cut, default);
        Assert.NotNull(original);
        await tx.CreateSavepointAsync("own_stage");
        var own = original with { CommandId = Guid.NewGuid(), IntentId = Guid.NewGuid(), EvidenceId = Guid.NewGuid() };
        await store.InsertIntentAsync(own, default);
        Assert.Null(await store.FindAsync(own.CommandId, false, cut, default));
        await tx.RollbackToSavepointAsync("own_stage");

        await fixture.Worker.ProcessPendingAsync(staged.CommandId, default);
        Assert.Empty((await store.TimelineAsync(fixture.Machine, cut, default)).Facts);
        await tx.RollbackAsync();
        Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_current_resource_gate_rejects_a_self_written_effect_plan()
    {
        await using var h = await Seed();
        var fixture = await PrepareFacts(h);
        var changed = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            fixture.Authority.ExecuteAsync(OperationsOwnerV1.Machine, "fact.read", true, async (access, ct) =>
            {
                var committed = await fixture.Gate.ReadForFactAsync(access, fixture.Machine, true, ct);
                await new ResourceGateStoreV1(h.Db).AppendEffect("MACHINE", fixture.Machine, Guid.NewGuid(), new("2", committed.Site,
                    [new(FactTime("07:00:00").Instant(), null, "INACTIVE")]), ct);
                return await fixture.Gate.ReadForFactAsync(access, fixture.Machine, true, ct);
            }, resourceFactSnapshot: true));
        Assert.Equal("RESOURCE_COMMITTED_SOURCE_REQUIRED", changed.Message);
        Assert.Equal("1", (await fixture.Gate.ReadAsync("MACHINE", fixture.Machine)).EffectPlan?.Version);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_forward_migration_preserves_resource_original_and_derives_acl_from_direct_owner()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261210134000_PurchaseInspectionOwnerV1");
        await using var h = await SeedForDatabase(database);
        var authority = await GrantMachine(h);
        await SeedMachine(h);
        var resource = new ResourceSourceOwnerV1(h.Db, authority);
        var original = Assert.Single(await resource.ListAsync("MACHINE"));
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var group = "wp0802_owner_" + suffix;
        var login = "wp0802_login_" + suffix;
        var sourceOnly = "wp0802_version_" + suffix;
        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {login} LOGIN; CREATE ROLE {sourceOnly};
            GRANT {group} TO {login};
            GRANT USAGE ON SCHEMA cp6_resource_control_v1 TO {group},{sourceOnly};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {group};
            GRANT SELECT ON cp6_resource_control_v1.effect_plans TO {group},{sourceOnly};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {group};
            GRANT EXECUTE ON FUNCTION cp6_resource_control_v1.mapped_tenant() TO {group};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {login};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {login};
            """);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(original.OriginalJson, (await resource.ReadAsync("MACHINE", original.Reference.Id, original.Reference.Version)).OriginalJson);
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS (SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.oid='cp6_resource_fact_v1'::regnamespace AND a.grantee IN (0,'{login}'::regrole))
              AND NOT EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_resource_fact_v1'::regnamespace AND a.grantee IN (0,'{login}'::regrole))
              AND NOT has_schema_privilege('{sourceOnly}','cp6_resource_fact_v1','USAGE')
              AND has_table_privilege('{login}','cp6_resource_fact_v1.evidence','SELECT, INSERT')
              AND NOT has_table_privilege('{login}','cp6_resource_fact_v1.source_bindings','INSERT')
            """));
        await Execute($"""
            CREATE SCHEMA cp6_tenancy_v1;
            CREATE FUNCTION cp6_tenancy_v1.current_tenant_id() RETURNS uuid LANGUAGE sql
            SET search_path=pg_catalog AS $mapping$
                SELECT CASE WHEN session_user='{login}' THEN '{h.Tenant:D}'::uuid END
            $mapping$;
            REVOKE ALL ON FUNCTION cp6_tenancy_v1.current_tenant_id() FROM PUBLIC;
            SET SESSION AUTHORIZATION {login};
            """);
        try
        {
            string Evidence(Guid tenant) => $"""
                INSERT INTO cp6_resource_fact_v1.evidence(tenant_id,id,body_cipher,request_digest,received_at)
                VALUES('{tenant:D}',gen_random_uuid(),decode('0102','hex'),repeat('a',64),now())
                """;
            await Execute(Evidence(h.Tenant));
            Assert.Equal(1L, await Scalar<long>("SELECT count(*) FROM cp6_resource_fact_v1.evidence"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
                (await Assert.ThrowsAsync<PostgresException>(() => Execute(Evidence(Guid.NewGuid())))).SqlState);
        }
        finally { await Execute("RESET SESSION AUTHORIZATION"); }
        await Execute($"REVOKE {group} FROM {login}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{login}','cp6_resource_fact_v1.evidence','SELECT')"));

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        async Task<T> Scalar<T>(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync())!;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_resource_lock_uses_same_address_once_and_reacquires_after_savepoint()
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        var fixture = await PrepareFacts(h);
        var addresses = new List<long>();
        hook.Before = command =>
        {
            if (command.CommandText.Contains("pg_try_advisory_xact_lock"))
                addresses.Add(Assert.IsType<long>(command.Parameters[0].Value));
            return Task.CompletedTask;
        };
        await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await tx.CreateSavepointAsync("first_resource");
        await ResourceGateLocksV1.Root(h.Db, "MACHINE", fixture.Machine, default);
        await ResourceGateLocksV1.Roots(h.Db, [("MACHINE", fixture.Machine)], default);
        var address = DatabaseResourceLocks.PostgreSqlKey($"cp6-mes-res-v1/{h.Tenant:D}/MACHINE/{fixture.Machine:D}");
        Assert.Equal(new[] { address }, addresses);
        await tx.RollbackToSavepointAsync("first_resource");
        await ResourceGateLocksV1.Root(h.Db, "MACHINE", fixture.Machine, default);
        Assert.Equal(new[] { address, address }, addresses);
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_lost_commit_ack_recovers_original_without_another_fact()
    {
        var fault = new CommitFault();
        await using var h = await Seed(fault);
        var fixture = await PrepareFacts(h);
        fault.Armed = true;
        var staged = await fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), Observation());
        Assert.Equal("IN_PROGRESS", staged.LookupState);
        fault.Armed = true;
        var recovered = await fixture.Owner.RetryAsync(staged.IntentId);
        Assert.Equal("APPLIED", recovered.CommandResult?.DecisionOutcome);
        Assert.Equal(recovered, await fixture.Owner.ReadCommandAsync(staged.CommandId));
        Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_out_of_order_source_keeps_one_lineage_and_preserves_human_end()
    {
        await using var h = await Seed();
        var fixture = await PrepareFacts(h);
        var source = Guid.NewGuid();
        var firstInput = new ResourceFactSourceObservationV1(fixture.Machine, new(source, "SIMULATED-PLC-1", "1", null), Observation());
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Owner.ReceiveSourceAsync(Guid.NewGuid(), firstInput));
        Assert.Equal(404, absent.Status);
        // 仅在本次租户隔离夹具注册模拟采集来源和具体设备。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_fact_v1.source_bindings(tenant_id,source_id,machine_id,actor_id,enabled)
            VALUES({h.Tenant},{source},{fixture.Machine},{h.User},true)
            """);
        var secondInput = firstInput with { Source = firstInput.Source with { SourceRevision = "2", PredecessorSourceRevision = "1" } };
        var secondMessage = Guid.NewGuid();
        var second = await fixture.Owner.ReceiveSourceAsync(secondMessage, secondInput);
        await fixture.Worker.ProcessPendingAsync(second.CommandId, default);
        Assert.Null((await fixture.Owner.ReadCommandAsync(second.CommandId)).CommandResult);
        Assert.Empty((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
        Assert.Equal(second, await fixture.Owner.ReceiveSourceAsync(secondMessage, secondInput));
        Assert.Equal(second, await fixture.Owner.ReceiveSourceAsync(Guid.NewGuid(), secondInput));
        var altered = secondInput with { Observation = secondInput.Observation with { Description = "模拟同源版不同原件" } };
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => fixture.Owner.ReceiveSourceAsync(Guid.NewGuid(), altered))).Status);

        var first = await fixture.Owner.ReceiveSourceAsync(Guid.NewGuid(), firstInput);
        await fixture.Worker.ProcessPendingAsync(first.CommandId, default);
        var open = Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
        var end = await fixture.Owner.ReceiveEndAsync(open.FactId, Guid.NewGuid(), EndRequest(open));
        var confirmedEnd = await fixture.Owner.RetryAsync(end.IntentId);
        Assert.Equal("APPLIED", confirmedEnd.CommandResult?.DecisionOutcome);
        var ended = Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
        Assert.NotNull(ended.Effective?.Observation.End);
        await fixture.Worker.ProcessPendingAsync(second.CommandId, default);
        var timeline = await fixture.Owner.ReadTimelineAsync(fixture.Machine);
        var after = Assert.Single(timeline.Facts);
        Assert.Equal(open.FactId, after.FactId);
        Assert.NotNull(after.CandidateId);
        Assert.Null(after.Record.Observation.End);
        Assert.Equal(ended.Effective!.EventId, after.Effective?.EventId);
        Assert.Equal("SOURCE_BASE_DIVERGED", Assert.Single(timeline.Conflicts).Reason);
        Assert.Equal(confirmedEnd, await fixture.Owner.ReadCommandAsync(end.CommandId));
    }

    [TenantManagementPostgresTheory]
    [InlineData("40001")]
    [InlineData("40P01")]
    public async Task Wp0802_postgres_confirmed_abort_retries_same_original(string sqlState)
    {
        var interceptor = new ResourceAbortAtCommit(sqlState);
        await using var h = await Seed(interceptor);
        var fixture = await PrepareFacts(h);
        interceptor.Armed = true;
        var a = await fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), Observation());
        interceptor.Armed = true;
        var b = await fixture.Owner.RetryAsync(a.IntentId);
        Assert.Equal(2, interceptor.Injections);
        Assert.Equal(a.CommandId, b.CommandId);
        Assert.Equal(a.EvidenceId, b.EvidenceId);
        Assert.Equal("APPLIED", b.CommandResult?.DecisionOutcome);
        Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_foreign_tenant_cannot_stage_or_recover_original()
    {
        await using var first = await Seed();
        var a = await PrepareFacts(first);
        var ready = await a.Owner.ReceiveActualAsync(a.Machine, Guid.NewGuid(), Observation());
        await a.Worker.ProcessPendingAsync(ready.CommandId, default);

        await using var second = await Seed();
        var b = await PrepareFacts(second);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => b.Owner.ReceiveActualAsync(a.Machine, Guid.NewGuid(), Observation()))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => b.Owner.ReadCommandAsync(ready.CommandId))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => b.Owner.RetryAsync(ready.IntentId))).Status);
        Assert.Empty((await b.Owner.ReadTimelineAsync(b.Machine)).Facts);
        Assert.Single((await a.Owner.ReadTimelineAsync(a.Machine)).Facts);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0802_postgres_observation_uses_original_state_vocabulary_and_preserves_private_references()
    {
        await using var h = await Seed();
        var fixture = await PrepareFacts(h);
        var reference = new ResourceFactReferenceV1("SIMULATED-REFERENCE", Guid.NewGuid(), "1");
        var run = Observation() with
        {
            Kind = "ACTUAL_RUN", ReasonRef = null, End = FactTime("08:10:00"),
            OperatorRef = reference, WorkOrderRef = reference, EvidenceRefs = [reference]
        };
        var registered = await fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), run);
        await fixture.Owner.RetryAsync(registered.IntentId);
        var first = Assert.Single((await fixture.Owner.ReadTimelineAsync(fixture.Machine)).Facts);
        Assert.Null(first.Record.Observation.OperatorRef);
        Assert.Null(first.Record.Observation.WorkOrderRef);
        Assert.Null(first.Record.Observation.EvidenceRefs);
        var store = new ResourceFactStoreV1(h.Db);
        var stored = Assert.Single((await store.TimelineAsync(fixture.Machine, await store.CutAsync(default), default)).Facts);
        Assert.Equal(reference, stored.Record.Observation.OperatorRef);
        Assert.Equal(reference, stored.Record.Observation.WorkOrderRef);
        Assert.Equal(reference, Assert.Single(stored.Record.Observation.EvidenceRefs!));

        var observation = run with
        {
            Kind = "STATE_OBSERVATION", End = null, Start = FactTime("08:05:00"), ObservedState = "STOPPED"
        };
        Assert.Equal(400, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), observation with { ObservedState = "DOWN" }))).Status);
        var staged = await fixture.Owner.ReceiveActualAsync(fixture.Machine, Guid.NewGuid(), observation);
        Assert.Equal("PENDING", (await fixture.Owner.RetryAsync(staged.IntentId)).CommandResult?.DecisionOutcome);
        var contested = await fixture.Owner.ReadTimelineAsync(fixture.Machine);
        Assert.Equal("CONFLICTED", contested.Currentness);
        Assert.Equal("STOPPED", Assert.Single(contested.Facts.Where(fact => fact.CandidateId is not null)).Record.Observation.ObservedState);
    }

    private static async Task<(ResourceFactOwnerV1 Owner, ResourceFactOwnerV1 Worker, Guid Machine,
        OperationsOwnerV1 Authority, ResourceWriteGateV1 Gate)> PrepareFacts(Harness h)
    {
        await GrantMachine(h);
        await GrantCost(h);
        await SeedMachine(h);
        await SeedCost(h);
        foreach (var action in new[] { "fact.register", "fact.read", "command.read", "fact.end", "conflict.resolve",
            "assignment-edit", "source.receive", "fact.correct-time", "fact.correct-content", "fact.retract" })
            await EngineeringAction(h, "mes-machine", action);
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var resource in new[] { OperationsOwnerV1.Machine, OperationsOwnerV1.WorkCenter, OperationsOwnerV1.PhysicalSite })
        {
            catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(resource, []);
        }
        catalog.Seal();
        var sessions = new SimulatedFactSessions(h.User, h.Tenant);
        var authority = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http },
            _ => Task.FromResult(h.User), catalog.Capture, sessions);
        var workerAuthority = new OperationsOwnerV1(h.Db, new OperationsHttp(),
            _ => throw new InvalidOperationException("模拟后台没有人类请求身份。"), catalog.Capture, sessions);
        var site = await ResourceTestSite(h, authority);
        var sources = new ResourceSourceOwnerV1(h.Db, authority);
        var machine = Assert.Single(await sources.ListAsync("MACHINE")).Reference;
        var center = Assert.Single(await sources.ListAsync("WORK_CENTER")).Reference;
        var clock = new ResourceGateClock(new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero));
        await new ResourceAssignmentOwnerV1(h.Db, authority).SaveAsync(new(Guid.NewGuid(), "absent",
            new(machine, [new(center, "2026-01-01T00:00:00Z", null)]), "模拟隔离测试归属"));

        // 只在隔离夹具准备 WP08-01 已采用的生效版本。运行和停机事实仍经实际 Owner。
        var resourceStore = new ResourceGateStoreV1(h.Db);
        foreach (var source in new[] { machine, center })
            await resourceStore.AppendEffect(source.Kind, source.Id, Guid.NewGuid(),
                new("1", site, [new(clock.Current.AddDays(-1), null, "ACTIVE")]), default);
        var protector = new EphemeralDataProtectionProvider();
        var gate = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), clock);
        var workerGate = new ResourceWriteGateV1(h.Db, workerAuthority, TestResourceSigning(), clock);
        return (new(h.Db, authority, gate, protector, clock), new(h.Db, workerAuthority, workerGate, protector, clock),
            machine.Id, authority, gate);
    }

    private sealed class SimulatedFactSessions(Guid actor, Guid tenant) : IMesCompletionSessionsV1
    {
        private readonly MesCompletionSessionV1 session = new(actor, "SIMULATED-WP08-02-SESSION", long.MaxValue,
            "SIMULATED-ORIGINAL-ACTOR", false, null, null, null, false);

        public MesCompletionSessionV1 Capture(Guid subject, Guid scope)
        {
            Assert.Equal(actor, subject);
            Assert.Equal(tenant, scope);
            return session;
        }

        public Task RequireCurrentAsync(MesCompletionSessionV1 original, Guid scope, CancellationToken ct)
        {
            Assert.Equal(tenant, scope);
            Assert.Equal(session, original);
            return Task.CompletedTask;
        }
    }

    private static ResourceFactObservationV1 Observation()
        => new("ACTUAL_DOWN", FactTime("08:00:00"), null, null, new("SIM-FAULT", "1"), "模拟停机观察", null, null, []);

    private static ResourceFactTimeV1 FactTime(string value) => new($"2026-12-12T{value}Z", $"2026-12-12 {value} UTC", "UTC");

    private static ResourceFactEndV1 EndRequest(ResourceFactV1 fact) => new(fact.Record.EventId, fact.Record.Revision,
        fact.Effective?.EventId, fact.DecisionRevision, fact.TimelineVersion, FactTime("08:10:00"), null, []);

    private static ResourceFactMemberV1 Member(ResourceFactV1 fact) => new(fact.FactId, fact.Record.EventId, fact.Record.Revision,
        fact.Effective?.EventId, fact.DecisionRevision, fact.TimelineVersion, fact.CandidateId,
        fact.CandidateId is null ? "KEEP" : "REJECT_CANDIDATE");
}
