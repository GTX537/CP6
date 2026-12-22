using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<WorkOrderExecutionDeliveryV1> SendExecution(ExecutionFixture f, int index,
        string action, string good = "0")
    {
        var executed = await f.Owner.RecordAsync(await f.Next(index, action, good));
        return await f.Owner.WorkOrderDeliveryAsync(f.Root, executed.OperationId,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default);
    }

    private static async Task<WorkOrderExecutionProofV1> ApplyExecution(ExecutionFixture f, WorkOrderExecutionDeliveryV1 d)
    {
        var result = await f.Owner.WorkOrderFacts.AdoptAsync(Bytes(d));
        Assert.Equal("APPLIED", result.State);
        Assert.Equal(d.Fact, result.Proof!.Receipt.Fact);
        return result.Proof;
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0819_two_hundreds_only_the_exact_generating_fact_is_eligible()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var api = new WorkOrderController(null!);
        var wo = f.Owner.WorkOrderFacts;
        var before = await h.Db.Stocks.CountAsync();
        var ends = new List<WorkOrderExecutionProofV1>();
        for (var i = 0; i < 2; i++)
        {
            var start = await SendExecution(f, i, "START");
            var first = await ApplyExecution(f, start);
            Assert.Null(first.Receipt.Previous);
            var report = await SendExecution(f, i, "REPORT", "100");
            var second = await ApplyExecution(f, report);
            Assert.Equal(start.Fact, second.Receipt.Previous);
            Assert.Equal("100", second.Receipt.Good);
            var finish = await SendExecution(f, i, "COMPLETE");
            var applied = await ApplyExecution(f, finish);
            Assert.Equal(report.Fact, applied.Receipt.Previous);
            Assert.Equal(f.Operations[i], applied.Receipt.Scope.OccurrenceId);
            Assert.Equal(finish.Event.Evidence.StableOccurrenceId, applied.Receipt.ActualId);
            Assert.Equal("100", applied.Receipt.Good);
            Assert.Equal("0", applied.Receipt.Meters.Single(m => m.Limit.Unit == "EA").AddedCovered);
            var response = await api.ExecutionFact(f.Root, finish.Fact.Id, finish.Fact.Version, f.Owner, default);
            var proof = Assert.IsType<WorkOrderExecutionProofV1>(Assert.IsType<OkObjectResult>(response).Value);
            Assert.True(MaterialValuesV1.Equal(applied, proof));
            ends.Add(proof);
        }
        Assert.Empty(ends[0].Receipt.Outputs);
        var candidate = Assert.Single(ends[1].Receipt.Outputs);
        Assert.Equal("100", candidate.Quantity);
        Assert.Equal("6", ends[1].Receipt.EvidenceVersion);
        Assert.Equal(before, await h.Db.Stocks.CountAsync());
        Assert.Equal(100m, await h.Db.Database.SqlQuery<decimal>($"""
            SELECT sum((meter->>'addedCovered')::numeric) AS "Value" FROM cp6_mes_wo_exec_v1.notifications n,
              jsonb_array_elements(convert_from(n.body,'UTF8')::jsonb) meter
            WHERE tenant_id={h.Tenant} AND meter->'limit'->>'profile'='REL-UNIT-START-v1'
            """).SingleAsync());
        var authority = ExecutionAuthority(h);
        Task<WorkOrderExecutionProofV1> Hold(EngineeringSourceRefV1 fact, ProductionOutputAllowanceV1 allowance) =>
            authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, (a, ct) =>
                wo.HoldForAdmissionAsync(h.Db, a, f.Root, fact, allowance, ct));
        var exact = ends[1].Receipt.Fact;
        Assert.True(MaterialValuesV1.Equal(ends[1], await Hold(exact, candidate)));
        await Denied(() => Hold(ends[0].Receipt.Fact, candidate), 409);
        await Denied(() => Hold(exact, candidate with { Basis = candidate.Basis with { Owner = "MES_EXEC" } }), 409);
        foreach (var wrong in new[] { exact with { Owner = "" }, exact with { Owner = "MES_SITE" },
            exact with { Digest = new string('0', 64) }, exact with { Version = "1" }, exact with { Id = Guid.NewGuid() } })
            await Denied(() => Hold(wrong, candidate), 404);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0819_gap_alias_conflict_and_original_key_resume_have_one_effect()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        var wo = f.Owner.WorkOrderFacts;
        var start = await SendExecution(f, 0, "START");
        var initial = await ApplyExecution(f, start);
        var report = await SendExecution(f, 0, "REPORT", "100");
        var finish = await SendExecution(f, 0, "COMPLETE");
        Assert.Equal("PENDING", (await wo.AdoptAsync(Bytes(finish))).State);
        await Denied(() => wo.ReadAsync(f.Root, finish.Fact.Id, "3"), 404);
        var old = await wo.ReadAsync(f.Root, start.Fact.Id, "1");
        Assert.True(old.Effective && old.Restricted && old.PendingSuccessor);
        Assert.True(MaterialValuesV1.Equal(initial.Receipt, old.Receipt));
        await ApplyExecution(f, report);
        var result = await wo.ResolveAsync(f.Root, finish.OperationId);
        Assert.Equal("APPLIED", result.State);
        Assert.False(result.Proof!.Restricted);
        Assert.False((await wo.ReadAsync(f.Root, report.Fact.Id, "2")).Effective);
        var alias = finish with { OperationId = Guid.NewGuid(), MessageId = Guid.NewGuid(), EventId = Guid.NewGuid() };
        var raw = System.Text.Encoding.UTF8.GetBytes("  " + JsonSerializer.Serialize(alias, MaterialValuesV1.Json)
            .Replace(alias.Fact.Id.ToString("D"), alias.Fact.Id.ToString("D").ToUpperInvariant()) + "\n");
        var api = new WorkOrderController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        api.Request.Body = new MemoryStream(raw);
        var replay = Assert.IsType<WorkOrderExecutionResultV1>(
            Assert.IsType<OkObjectResult>(await api.AdoptExecution(f.Owner, default)).Value);
        Assert.True(MaterialValuesV1.Equal(result.Proof, replay.Proof));
        Assert.True(MaterialValuesV1.Equal(result.Proof, (await wo.OriginalAsync(f.Root, alias.OperationId)).Proof));
        Assert.Equal(raw, await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_mes_wo_exec_v1.inbox WHERE tenant_id={h.Tenant} AND operation_id={alias.OperationId}
            """).SingleAsync());
        var changed = alias with { Event = alias.Event with { Receipt = alias.Event.Receipt with { Good = "200" } } };
        Assert.Equal("CONFLICT", (await wo.AdoptAsync(Bytes(changed))).State);
        var other = changed with { OperationId = Guid.NewGuid(), MessageId = Guid.NewGuid() };
        Assert.Equal("CONFLICT", (await wo.AdoptAsync(Bytes(other))).State);
        Assert.Equal("CONFLICT", (await wo.OriginalAsync(f.Root, other.OperationId)).State);
        Assert.Equal("CONFLICT", (await wo.ResolveAsync(f.Root, other.OperationId)).State);
        Assert.True(MaterialValuesV1.Equal(result.Proof.Receipt, (await wo.OriginalAsync(f.Root, alias.OperationId)).Proof!.Receipt));
        // 将已提交的第二版原文配上第三版的运输号，不能凭有效的业务内容绕过已收冲突。
        var collision = report with { OperationId = Guid.NewGuid(), MessageId = alias.MessageId, EventId = Guid.NewGuid() };
        Assert.Equal("CONFLICT", (await wo.AdoptAsync(Bytes(collision))).State);
        Assert.Equal("CONFLICT", (await wo.OriginalAsync(f.Root, collision.OperationId)).State);
        Assert.Equal(3, await AdoptionCount(h, "conflicts"));
        Assert.Equal(3, await AdoptionCount(h, "decisions"));
        Assert.Equal(3, await AdoptionCount(h, "notifications"));
    }

    private static Task<int> AdoptionCount(Harness h, string table)
    {
        FormattableString sql = table switch
        {
            "inbox" => $"SELECT count(*)::int AS \"Value\" FROM cp6_mes_wo_exec_v1.inbox WHERE tenant_id={h.Tenant}",
            "decisions" => $"SELECT count(*)::int AS \"Value\" FROM cp6_mes_wo_exec_v1.decisions WHERE tenant_id={h.Tenant}",
            "notifications" => $"SELECT count(*)::int AS \"Value\" FROM cp6_mes_wo_exec_v1.notifications WHERE tenant_id={h.Tenant}",
            "conflicts" => $"SELECT count(*)::int AS \"Value\" FROM cp6_mes_wo_exec_v1.conflicts WHERE tenant_id={h.Tenant}",
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };
        return h.Db.Database.SqlQuery<int>(sql).SingleAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0819_second_participant_abort_serialization_and_lost_commit_restore_original()
    {
        var hook = new AdoptionInterceptor();
        var lost = new WorkOrderIntakeLostCommit();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [hook, lost]);
        var f = await PrepareExecution(h);
        var wo = f.Owner.WorkOrderFacts;
        var start = await SendExecution(f, 0, "START");
        hook.Fail = "PARTICIPANT";
        await Assert.ThrowsAsync<InvalidOperationException>(() => wo.AdoptAsync(Bytes(start)));
        Assert.Equal(1, await AdoptionCount(h, "inbox"));
        Assert.Equal(0, await AdoptionCount(h, "decisions"));
        Assert.Equal(0, await AdoptionCount(h, "notifications"));
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                AND operation_id={start.OperationId}) AS "Value"
            """).SingleAsync());
        Assert.Equal("PENDING", (await wo.OriginalAsync(f.Root, start.OperationId)).State);
        hook.Fail = "40001";
        var result = await wo.ResolveAsync(f.Root, start.OperationId);
        Assert.Equal(3, hook.Attempts);
        Assert.Equal("APPLIED", result.State);
        var report = await SendExecution(f, 0, "REPORT", "100");
        lost.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => wo.AdoptAsync(Bytes(report)), 503));
        Assert.Equal("PENDING", (await wo.OriginalAsync(f.Root, report.OperationId)).State);
        Assert.Equal(1, await AdoptionCount(h, "notifications"));
        lost.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => wo.ResolveAsync(f.Root, report.OperationId), 503));
        var recovered = await wo.OriginalAsync(f.Root, report.OperationId);
        Assert.Equal("100", recovered.Proof!.Receipt.Good);
        Assert.True(MaterialValuesV1.Equal(recovered, await wo.ResolveAsync(f.Root, report.OperationId)));
        Assert.Equal(2, await AdoptionCount(h, "notifications"));
        var finish = await SendExecution(f, 0, "COMPLETE");
        await wo.ReceiveAsync(Bytes(finish));
        hook.OnNotify = () => f.Source.Visible = false;
        await Denied(() => wo.ResolveAsync(f.Root, finish.OperationId), 404);
        f.Source.Visible = true;
        Assert.Equal(2, await AdoptionCount(h, "decisions"));
        Assert.Equal("APPLIED", (await wo.ResolveAsync(f.Root, finish.OperationId)).State);
    }

    private sealed class AdoptionInterceptor : DbCommandInterceptor
    {
        internal string? Fail;
        internal Action? OnNotify;
        internal int Attempts;
        internal int Roots;
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("wo-release-admission")) Roots++;
            if (!command.CommandText.Contains("INSERT INTO cp6_mes_wo_exec_v1.notifications")) return result;
            Attempts++;
            OnNotify?.Invoke();
            OnNotify = null;
            var failure = Fail;
            Fail = null;
            if (failure == "PARTICIPANT") throw new InvalidOperationException("模拟第二参加者中止");
            if (failure == "40001")
            {
                await using var abort = command.Connection!.CreateCommand();
                abort.Transaction = command.Transaction;
                abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001' USING MESSAGE='模拟序列化中止'; END $$";
                await abort.ExecuteNonQueryAsync(ct);
            }
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0819_closed_wire_and_unproven_identity_cannot_create_an_applied_version()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var wo = f.Owner.WorkOrderFacts;
        var start = await SendExecution(f, 0, "START");
        var json = JsonSerializer.Serialize(start, MaterialValuesV1.Json);
        foreach (var text in new[] { """{"ack":true}""", json[..^1] + ",\"extra\":1}",
            json[..^1] + ",\"operationId\":null}", json.Replace("\"owner\":\"MES-EXEC\",", ""),
            json.Replace("\"MES-EXEC\"", "null"), json.Replace("\"MES-EXEC\"", "\"\""),
            json.Replace("\"MES-EXEC\"", "\"MES_SITE\"") })
            await Denied(() => wo.AdoptAsync(System.Text.Encoding.UTF8.GetBytes(text)), 400);
        var e = start.Event.Evidence;
        var s = e.Scope;
        foreach (var bad in new[] { e with { Generation = Guid.NewGuid() }, e with { IdentityDomain = Guid.NewGuid() },
            e with { StableOccurrenceId = Guid.NewGuid() }, e with { Scope = s with { To = "101" } },
            e with { Scope = s with { OccurrenceId = Guid.NewGuid() } }, e with { Scope = s with { SnapshotId = Guid.NewGuid() } },
            e with { Scope = s with { Reservation = s.Reservation with { Version = 2 } } },
            e with { Scope = s with { ReleaseId = Guid.NewGuid() } }, e with { PhysicalFrom = "1" } })
        {
            var changed = start with { OperationId = Guid.NewGuid(), MessageId = Guid.NewGuid(), EventId = Guid.NewGuid(),
                Event = start.Event with { Evidence = bad } };
            Assert.Equal("CONFLICT", (await wo.AdoptAsync(Bytes(changed))).State);
        }
        var missing = start with { Fact = start.Fact with { Id = Guid.NewGuid() } };
        Assert.Equal("PENDING", (await wo.AdoptAsync(Bytes(missing))).State);
        Assert.Equal(0, await AdoptionCount(h, "decisions"));
        Assert.Equal(0, await AdoptionCount(h, "notifications"));
        var meter = e.Meters.Single(m => m.Limit.Unit == "EA");
        var exposure = WorkOrderExecutionAdoptionV1.Measure(meter with { Value = "105" },
            new(meter.Limit, "100", "100", "0", "0"), 40m);
        Assert.Equal(("100", "5", "60"), (exposure.Covered, exposure.UncoveredExposure, exposure.AddedCovered));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0819_read_and_recovery_hide_missing_revoked_foreign_and_zero_scope_identically()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        var start = await SendExecution(f, 0, "START");
        await ApplyExecution(f, start);
        var api = new WorkOrderController(null!);
        async Task<byte[]> Missing(ProductionExecutionOwnerV1 service, Guid root, string? version, Guid command)
        {
            var mvc = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
            var result = new ActionExecutedContext(mvc, [], api);
            await new OrderOwnerResultAttribute().OnActionExecutionAsync(new ActionExecutingContext(mvc, [],
                new Dictionary<string, object?>(), api), async () =>
            {
                try
                {
                    result.Result = version == null ? await api.ExecutionFactOriginal(root, command, service, default)
                        : await api.ExecutionFact(root, start.Fact.Id, version, service, default);
                }
                catch (Exception error) { result.Exception = error; }
                return result;
            });
            var body = Assert.IsType<ObjectResult>(result.Result);
            Assert.Equal(404, body.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(body.Value, JsonSerializerOptions.Web);
        }
        var absent = await Missing(f.Owner, f.Root, "2", default);
        Assert.Equal(absent, await Missing(f.Owner, f.Root, null, Guid.NewGuid()));
        Assert.Equal(absent, await Missing(f.Owner, Guid.NewGuid(), "1", default));
        async Task HiddenBoth(ProductionExecutionOwnerV1 owner)
        {
            Assert.Equal(absent, await Missing(owner, f.Root, "1", default));
            Assert.Equal(absent, await Missing(owner, f.Root, null, start.OperationId));
            Assert.Equal(absent, await Missing(owner, f.Root, null, Guid.NewGuid()));
            await Denied(() => owner.WorkOrderFacts.AdoptAsync(Bytes(start with { EventId = Guid.NewGuid() })), 404);
        }
        f.Source.Visible = false;
        await HiddenBoth(f.Owner);
        f.Source.Visible = true;
        await PolicyReadScope(h, OperationsOwnerV1.Production, 4);
        await HiddenBoth(f.Owner);
        await PolicyReadScope(h, OperationsOwnerV1.Production, 5);
        await using (var foreign = await SeedForDatabase(database))
        {
            foreach (var resource in new[] { OperationsOwnerV1.Mes, OperationsOwnerV1.Production })
                foreach (var action in new[] { "query", "start" }) await EngineeringAction(foreign, resource, action);
            await HiddenBoth(f.Other(foreign));
        }
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == OperationsOwnerV1.Mes);
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.RoleId == 72 && r.ActionCode == "query")
            .ExecuteDeleteAsync();
        await HiddenBoth(f.Owner);
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        await PolicyReadScope(h, OperationsOwnerV1.Mes, 4);
        await HiddenBoth(f.Owner);
        await PolicyReadScope(h, OperationsOwnerV1.Mes, 5);
        await h.Db.Sys_Menus.Where(m => m.MenuId == menu.MenuId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
        await HiddenBoth(f.Owner);
        Assert.Equal(1, await AdoptionCount(h, "decisions"));
        Assert.Equal(0, await AdoptionCount(h, "conflicts"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0819_savepoints_cut_concurrent_aliases_and_root_lock_in_both_orders()
    {
        var hook = new AdoptionInterceptor();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [hook]);
        var f = await PrepareExecution(h);
        var authority = ExecutionAuthority(h);
        var start = await f.Next(0, "START");
        var e = f.Source.Current!;
        var wo = f.Owner.WorkOrderFacts;
        var ledger = new ProductionExecutionLedgerV1(h.Db);
        var staged = new ProductionEventV1(e, new(start.OperationId, start.Intent, "1", "RUNNING", "0", "0",
            "0", "0", [], []), [], "模拟切点", ["WO", "HOURS_REBUILD"]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => authority.ExecuteAsync<int>(OperationsOwnerV1.Mes, "start", true,
            async (a, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("staged", ct);
                await ledger.Append(a, staged, ct);
                Assert.Null(await ledger.ForWorkOrder(h.User, f.Root, e.Generation, 1, ct));
                await tx.ReleaseSavepointAsync("staged", ct);
                Assert.Null(await ledger.ForWorkOrder(h.User, f.Root, e.Generation, 1, ct));
                throw new InvalidOperationException("模拟外层回滚");
            }));
        Assert.Equal(0, await f.Count());
        var executed = await f.Owner.RecordAsync(start);
        var delivery = await f.Owner.WorkOrderDeliveryAsync(f.Root, executed.OperationId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default);
        await wo.ReceiveAsync(Bytes(delivery));
        await Denied(() => authority.ExecuteAsync(OperationsOwnerV1.Mes, "start", true, async (a, ct) =>
        {
            var tx = h.Db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("trial", ct);
            await wo.ResolveWithinAsync(a, f.Root, delivery.OperationId, ct);
            Assert.Null(await wo.Committed(f.Root, e.Generation, 1, ct));
            await tx.RollbackToSavepointAsync("trial", ct);
            Assert.Null(await wo.Committed(f.Root, e.Generation, 1, ct));
            return true;
        }), 503);
        Assert.Equal(0, await AdoptionCount(h, "decisions"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => authority.ExecuteAsync<int>(OperationsOwnerV1.Mes, "start", true,
            async (a, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("release_stage", ct);
                await wo.ResolveWithinAsync(a, f.Root, delivery.OperationId, ct);
                await tx.ReleaseSavepointAsync("release_stage", ct);
                Assert.Null(await wo.Committed(f.Root, e.Generation, 1, ct));
                throw new InvalidOperationException("保存点释放后外层回滚");
            }));
        Assert.Equal("PENDING", (await wo.OriginalAsync(f.Root, delivery.OperationId)).State);
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var other = f.Other(h with { Db = peer }).WorkOrderFacts;
        var cut = await peer.Database.SqlQueryRaw<string>("SELECT pg_current_snapshot()::text AS \"Value\"").SingleAsync();
        var alias = delivery with { OperationId = Guid.NewGuid(), MessageId = Guid.NewGuid(), EventId = Guid.NewGuid() };
        var results = await Task.WhenAll(wo.ResolveAsync(f.Root, delivery.OperationId), other.AdoptAsync(Bytes(alias)));
        Assert.True(MaterialValuesV1.Equal(results[0].Proof, results[1].Proof));
        Assert.Equal(1, await AdoptionCount(h, "notifications"));
        Assert.False(await peer.Database.SqlQuery<bool>($"""
            SELECT pg_visible_in_snapshot(writer_xid,CAST({cut} AS pg_snapshot)) AS "Value"
            FROM cp6_mes_wo_exec_v1.decisions WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        hook.Roots = 0;
        await authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (a, ct) =>
        {
            var tx = h.Db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("locks", ct);
            await wo.ReadWithinAsync(a, f.Root, e.Generation, 1, ct);
            await WorkOrderReleaseOwnerV1.HoldExecutionRoot(h.Db, f.Root, ct);
            Assert.Equal(1, hook.Roots);
            await tx.RollbackToSavepointAsync("locks", ct);
            await WorkOrderReleaseOwnerV1.HoldExecutionRoot(h.Db, f.Root, ct);
            await wo.ReadWithinAsync(a, f.Root, e.Generation, 1, ct);
            Assert.Equal(2, hook.Roots);
            return true;
        });
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0819_late_start_after_machine_stop_retains_meter_without_reopening_execution()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var start = await SendExecution(f, 0, "START");
        var report = await f.Next(0, "REPORT", "40");
        var run = Assert.Single(start.Event.Evidence.Runs);
        var stoppedAt = FactTime("08:02:00");
        Assert.True(start.Event.Evidence.Time.Instant() < stoppedAt.Instant());
        // 与已登记运行相交，实际资源 Owner 保留停机待核并阻止新报工。
        var down = await f.Facts.ReceiveActualAsync(run.Machine.Id, Guid.NewGuid(), new("ACTUAL_DOWN",
            stoppedAt, FactTime("08:45:00"), null, null, "模拟现场停机上报", null, null, []));
        Assert.Equal("PENDING", (await f.Facts.RetryAsync(down.IntentId)).CommandResult!.DecisionOutcome);
        Assert.Equal("EXEC_RESOURCE_UNPROVEN", await Denied(() => f.Owner.RecordAsync(report), 409));
        var late = await ApplyExecution(f, start);
        Assert.True(late.Restricted);
        Assert.Equal(start.Event.Evidence.Time.Normalize().Value, late.Receipt.OccurredAt);
        Assert.Equal("100", late.Receipt.Meters.Single(m => m.Limit.Profile == "REL-UNIT-START-v1").Covered);
        var alias = start with { OperationId = Guid.NewGuid(), EventId = Guid.NewGuid(), MessageId = Guid.NewGuid() };
        Assert.True(MaterialValuesV1.Equal(late, await ApplyExecution(f, alias)));
        Assert.Equal("EXEC_RESOURCE_UNPROVEN", await Denied(() => f.Owner.RecordAsync(report), 409));
        Assert.Equal(1, await AdoptionCount(h, "notifications"));
        Assert.Equal(1, await f.Count());
    }

    [CurrentPermissionPostgresFact(Timeout = 4_500_000)]
    public async Task Wp0819_real_release_late_start_keeps_suspension_and_exact_binding()
    {
        var phaseLog = Path.Combine(Environment.GetEnvironmentVariable(CurrentPermissionPostgresFactAttribute.RootVariable)!,
            "wp0819-phases.tsv");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // 进入下一步前落盘，进程超时仍可从末行定位。各列为 UTC、累计毫秒、即将执行的步骤。
        void Phase(string stage) => File.AppendAllText(phaseLog, $"{DateTimeOffset.UtcNow:O}\t{clock.ElapsedMilliseconds}\t{stage}\n");

        Phase("seed");
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [new ReleasePlans()]);
        Phase("actions");
        foreach (var action in new[] { "query", "start", "report", "complete" })
            await EngineeringAction(h, OperationsOwnerV1.Production, action);
        Phase("createFirstReleaseOrder");
        var (f, orders, original, _) = await CreateFirstReleaseOrder(h, _ => Task.CompletedTask);
        Phase("readSnapshot");
        var snapshot = await orders.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        var operation = Assert.Single(snapshot.Operations);
        var id = operation.Operation.OccurrenceId;
        var root = new WorkOrderReleaseRootV1(snapshot.RootId, snapshot.Id, original.SnapshotDigest, []);
        Phase("registerQuality");
        var (quality, control, _) = await RegisterWorkOrderQuality(h, f, root, snapshot, operation, verifyCreateReplay: false);
        Phase("activateResources");
        var (resources, scope) = await ActivateReleaseResources(h, f, snapshot, operation);
        var authority = ExecutionAuthority(h);
        var evidence = new SimulatedWorkOrderResourceEvidence(h, new("SIMULATED-WP08-19", Guid.NewGuid(), "1", new string('a',64)));
        var release = new WorkOrderReleaseOwnerV1(h.Db, authority, orders, ScopeFence(h), quality, resources,
            Documents(h, f.Files), [], [evidence]);
        Phase("prepareQuality");
        var digest = await release.PrepareQualityAsync(new(root.RootId, root.SnapshotId, root.SnapshotDigest, id, control), default);
        var now = DateTimeOffset.FromUnixTimeSeconds(f.Clock.GetUtcNow().ToUnixTimeSeconds() + 1);
        f.Clock.Current = now;
        var candidate = new WorkOrderResourceCandidateV1(root.RootId, root.SnapshotId, root.SnapshotDigest,
            id, scope.Id, scope.Version, now, now.AddMinutes(20), now.AddMinutes(8));
        Phase("prepareResource");
        var preflight = await release.PrepareResourceAsync(candidate, default);
        Phase("claim");
        var claim = await release.ClaimResourceAsync(new(Guid.NewGuid(), preflight.Id, candidate), default);
        var request = new WorkOrderReleaseCommandV1(Guid.NewGuid(), [root with { Occurrences = [new(id,digest,claim.CommandId)] }]);
        Phase("release");
        await release.ReleaseAsync(request, default);
        var site = new SimulatedSite();
        var service = new ProductionExecutionOwnerV1(h.Db, authority, ScopeFence(h), new("DEMO"), orders, release, resources, quality, [site]);
        Phase("context");
        await service.ContextAsync(original.WorkOrderNo);
        Phase("siteEvidence");
        var binding = site.Scopes[id];
        var time = now.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var measures = snapshot.Reservation.Shares.Select(s =>
            new ProductionMeterV1(s.Limit, s.Limit.Profile == "REL-OPERATION-OCCURRENCE-v1" ? "1" : s.Granted)).ToArray();
        site.Current = new(binding, new("MES_SITE", Guid.NewGuid(), "1", MaterialValuesV1.Digest(time)),
            new("MES_WO", binding.Reservation.Id, "1", binding.Reservation.InputDigest),
            new("MES_SITE", h.User, "1", MaterialValuesV1.Digest(h.User)), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "0", "2", "0", "START", "NONE", "0", "0", new(time, time, "UTC"), [], measures, [], []);
        Phase("contextIntent");
        var start = new ProductionExecutionCommandV1(Guid.NewGuid(), Assert.Single((await service.ContextAsync(original.WorkOrderNo)).Operations).Intent!);
        Phase("record");
        await service.RecordAsync(start);
        Phase("delivery");
        var delivery = await service.WorkOrderDeliveryAsync(snapshot.RootId, start.OperationId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default);
        Phase("suspend");
        var stop = await release.SuspendAsync(new(Guid.NewGuid(), snapshot.RootId, request.OperationId), default);
        Phase("adopt");
        var result = await service.WorkOrderFacts.AdoptAsync(Bytes(delivery));
        Phase("assertProof");
        Assert.Equal("APPLIED", result.State);
        Assert.True(result.Proof!.Restricted && result.Proof.Suspended);
        Assert.Equal(stop.OperationId, result.Proof.SuspensionId);
        Assert.Equal(time, result.Proof.Receipt.OccurredAt);
        Assert.Equal(binding, result.Proof.Receipt.Scope);
        Assert.Equal(claim.CommandId, result.Proof.Receipt.Scope.ClaimId);
        Phase("assertContext");
        Assert.Equal("SUSPENDED", (await release.ContextAsync(snapshot.RootId, snapshot.Id, default)).ExecutionAdmission);
        Phase("finished");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0819_forward_keeps_every_original_and_grants_only_direct_business_roles()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261220210500_TelemetryV1");
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        var start = await SendExecution(f, 0, "START");
        await using var db = await server.LocalCluster.OpenOwnerAsync(database);
        var group = "wo_" + Guid.NewGuid().ToString("N")[..12];
        var member = group + "_login";
        var master = group + "_master";
        var reader = group + "_reader";
        async Task Run(string sql) => await new NpgsqlCommand(sql, db).ExecuteNonQueryAsync();
        async Task<T> Query<T>(string sql) => (T)(await new NpgsqlCommand(sql, db).ExecuteScalarAsync())!;
        await Run($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {master}; CREATE ROLE {reader};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_mes_exec_v1,cp6_mes_work_order_release_v1 TO {group},{master},{reader};
            GRANT SELECT ON public."T_WorkOrder",cp6_main_owner_v1.operations TO {group},{master},{reader};
            GRANT SELECT ON cp6_mes_exec_v1.events,cp6_mes_work_order_release_v1.handoffs TO {group},{reader};
            GRANT INSERT ON cp6_main_owner_v1.operations,cp6_mes_work_order_release_v1.handoffs TO {group};
            GRANT EXECUTE ON FUNCTION cp6_mes_exec_v1.mapped_tenant() TO {group},{reader};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member};
            """);
        const string legacy = """
            SELECT array_agg(encode(sha256(convert_to(data,'UTF8')),'hex') ORDER BY data)
              FROM (SELECT to_jsonb(w)::text AS data FROM public."T_WorkOrder" w UNION ALL
                    SELECT to_jsonb(e)::text FROM cp6_mes_exec_v1.events e UNION ALL
                    SELECT to_jsonb(r)::text FROM cp6_mes_work_order_release_v1.handoffs r UNION ALL
                    SELECT to_jsonb(j)::text FROM cp6_main_owner_v1.operations j) prior
            """;
        var before = await Query<string[]>(legacy);
        Assert.NotEmpty(before);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Query<string[]>(legacy));
        Assert.True(await Query<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_mes_wo_exec_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.oid='cp6_mes_wo_exec_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole))
            AND (SELECT count(*)=4 AND bool_and(relrowsecurity AND relforcerowsecurity
                AND has_table_privilege('{reader}',oid,'SELECT') AND NOT has_table_privilege('{reader}',oid,'INSERT')
                AND has_table_privilege('{member}',oid,'SELECT') AND has_table_privilege('{member}',oid,'INSERT'))
                FROM pg_class WHERE relnamespace='cp6_mes_wo_exec_v1'::regnamespace AND relkind='r')
            """));
        await Run($"""
            CREATE SCHEMA cp6_tenancy_v1;
            CREATE FUNCTION cp6_tenancy_v1.current_tenant_id() RETURNS uuid LANGUAGE sql
            SET search_path=pg_catalog AS $$ SELECT CASE WHEN session_user='{member}' THEN '{h.Tenant:D}'::uuid END $$;
            REVOKE ALL ON FUNCTION cp6_tenancy_v1.current_tenant_id() FROM PUBLIC;
            SET SESSION AUTHORIZATION {member};
            """);
        try
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO cp6_mes_wo_exec_v1.inbox(tenant_id,root_id,actor_id,operation_id,message_id,event_id,
                    generation,revision,body,body_digest,fact_digest)
                VALUES($1,$2,$3,$4,$5,$6,$7,1,$8,encode(sha256($8),'hex'),$9)
                """, db);
            foreach (var arg in new object[] { h.Tenant, f.Root, h.User, start.OperationId, start.MessageId,
                start.EventId, start.Fact.Id, Bytes(start), start.Fact.Digest })
                insert.Parameters.Add(new NpgsqlParameter { Value = arg });
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
            Assert.Equal(1L, await Query<long>("SELECT count(*) FROM cp6_mes_wo_exec_v1.inbox"));
        }
        finally { await Run("RESET SESSION AUTHORIZATION"); }
        await Run($"REVOKE {group} FROM {member}");
        Assert.False(await Query<bool>($"SELECT has_table_privilege('{member}','cp6_mes_wo_exec_v1.inbox','SELECT,INSERT')"));
    }
}
