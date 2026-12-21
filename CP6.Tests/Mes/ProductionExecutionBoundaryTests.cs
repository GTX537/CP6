using System.Data;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0807_recovery_unknown_missing_revoked_and_foreign_are_indistinguishable()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        var start = await f.Next(0, "START");
        await f.Owner.RecordAsync(start);
        var api = new ProductionResultController(null!);
        async Task<byte[]> Read(Guid root, Guid key)
        {
            var mvc = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
            var result = new ActionExecutedContext(mvc, [], api);
            await new OrderOwnerResultAttribute().OnActionExecutionAsync(new ActionExecutingContext(mvc, [],
                new Dictionary<string, object?>(), api), async () =>
            {
                try { result.Result = await api.ExecutionOriginal(root, key, f.Owner, default); }
                catch (Exception error) { result.Exception = error; }
                return result;
            });
            var body = Assert.IsType<ObjectResult>(result.Result);
            Assert.Equal(404, body.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(body.Value, JsonSerializerOptions.Web);
        }
        var absent = await Read(f.Root, Guid.NewGuid());
        Assert.Equal(absent, await Read(Guid.NewGuid(), start.OperationId));
        f.Source.Visible = false;
        Assert.Equal(absent, await Read(f.Root, start.OperationId));
        await Denied(() => f.Owner.RecordAsync(start with { Intent = start.Intent with { Good = "10" } }), 404);
        f.Source.Visible = true;
        await using (var foreign = await SeedForDatabase(database))
        {
            foreach (var resource in new[] { OperationsOwnerV1.Mes, OperationsOwnerV1.Production })
                foreach (var action in new[] { "query", "start" }) await EngineeringAction(foreign, resource, action);
            var other = f.Other(foreign);
            await Denied(() => other.OriginalAsync(f.Root, start.OperationId), 404);
            await Denied(() => other.RecordAsync(start), 404);
        }
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == OperationsOwnerV1.Production);
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.RoleId == 72 && r.ActionCode == "start")
            .ExecuteDeleteAsync();
        Assert.Equal(absent, await Read(f.Root, start.OperationId));
        Assert.Equal(absent, await Read(f.Root, Guid.NewGuid()));
        await Denied(() => f.Owner.RecordAsync(start), 404);
        await EngineeringAction(h, OperationsOwnerV1.Production, "start");
        Assert.Equal(start.OperationId, (await f.Owner.OriginalAsync(f.Root, start.OperationId)).OperationId);
        await h.Db.Sys_Menus.Where(m => m.MenuId == menu.MenuId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
        Assert.Equal(absent, await Read(f.Root, start.OperationId));
        Assert.Equal(absent, await Read(f.Root, Guid.NewGuid()));
        await Denied(() => f.Owner.RecordAsync(start), 404);
        Assert.Equal(1, await f.Count());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0807_release_registration_stops_legacy_and_suspended_commands_and_preserves_original()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var start = await f.Next(0, "START");
        var started = await f.Owner.RecordAsync(start);
        var report = await f.Next(0, "REPORT", "40");
        var authority = ExecutionAuthority(h);
        var legacy = new ProductionResultService(h.Db, new MesSequenceService(h.Db), null!, null!, null!, owner: authority);
        var request = new CP6.Entity.DTOs.Mes.ProductionResultRequest
            { WorkOrderNo = f.No, ProcessCd = "OP10", TaskCd = "1", OperatorCd = "DEMO" };
        Assert.Equal("EXEC_CURRENT_BASIS_REQUIRED", await Denied(() => legacy.StartAsync(request, null), 409));
        Assert.Equal("EXEC_CURRENT_BASIS_REQUIRED", await Denied(() => legacy.ReportAsync(request, null), 409));
        Assert.Equal("EXEC_CURRENT_BASIS_REQUIRED", await Denied(() => legacy.CompleteAsync(request, null), 409));
        var control = new WorkOrderReleaseSuspendV1(Guid.NewGuid(), f.Root, report.Intent.ReleaseId);
        await authority.ExecuteAsync(OperationsOwnerV1.Mes, "release", true, async (access, ct) =>
        {
            const string suspension = "Main.Mes.WorkOrderRelease.Suspend.v1";
            const string binding = "Main.Mes.WorkOrderRelease.SuspendRoot.v1";
            var journal = new MainOwnerOperationJournalV1(h.Db);
            var body = MainOwnerOperationJournalV1.Encode(control);
            var result = new WorkOrderReleaseControlReceiptV1(control.OperationId, f.Root,
                control.ReleaseOperationId, report.Intent.SnapshotId, "SUSPENDED",
                [new("EXEC", "PENDING"), new("MAT", "PENDING"), new("SUP", "PENDING")]);
            await journal.Store(suspension, suspension, control.OperationId, h.User, body, result, [f.Root], new { simulation = true }, ct);
            await journal.Store(binding, binding, f.Root, h.User, body, control.OperationId, [f.Root], new { simulation = true }, ct);
            return true;
        });
        var paused = await f.Owner.ContextAsync(f.No);
        Assert.True(paused.Suspended);
        Assert.Equal("RUNNING", paused.Operations[0].State);
        Assert.All(paused.Operations, row => Assert.Null(row.Intent));
        Assert.Equal("WORK_ORDER_EXECUTION_SUSPENDED", await Denied(() => f.Owner.RecordAsync(report), 409));
        Assert.True(MaterialValuesV1.Equal(started, await f.Owner.OriginalAsync(f.Root, started.OperationId)));
        Assert.True(MaterialValuesV1.Equal(started, await f.Owner.RecordAsync(start)));
        var api = new ProductionResultController(null!);
        var json = JsonSerializer.Serialize(report, JsonSerializerOptions.Web);
        foreach (var suffix in new[] { ",\"simulation\":true}", ",\"operationId\":null}" })
        {
            using var invalid = JsonDocument.Parse(json[..^1] + suffix);
            Assert.IsType<BadRequestObjectResult>(await api.Execute(invalid.RootElement, f.Owner, default));
        }
        Assert.Equal(1, await f.Count());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0807_concurrent_commands_one_physical_share_only_once()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        await f.Owner.RecordAsync(await f.Next(0, "START"));
        var report = await f.Next(0, "REPORT", "40");
        await using var other = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var peer = f.Other(h with { Db = other });
        async Task<string> Run(ProductionExecutionOwnerV1 writer)
        {
            try { return (await writer.RecordAsync(report with { OperationId = Guid.NewGuid() })).Good; }
            catch (CP6.Core.Services.Erp.OrderPriceCorrectionException error) when (error.Status == 409) { return error.Message; }
        }
        var result = await Task.WhenAll(Run(f.Owner), Run(peer));
        Assert.Contains("40", result);
        Assert.Contains("EXEC_DUPLICATE_OBSERVATION", result);
        Assert.Equal(2, await f.Count());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0807_committed_cut_savepoints_and_lock_registration_in_both_orders()
    {
        var hook = new ExecAbort();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [hook]);
        var f = await PrepareExecution(h);
        var start = await f.Next(0, "START");
        var a = new ProductionExecutionLedgerV1(h.Db);
        var b = new ProductionExecutionLedgerV1(h.Db);
        hook.Locks = 0;
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("first");
            await a.Hold("basis", start.Intent.ProcessId, default);
            await b.Hold("basis", start.Intent.ProcessId, default);
            Assert.Equal(1, hook.Locks);
            await tx.RollbackToSavepointAsync("first");
            await b.Hold("basis", start.Intent.ProcessId, default);
            await a.Hold("basis", start.Intent.ProcessId, default);
            Assert.Equal(2, hook.Locks);
            await tx.RollbackAsync();
        }
        var command = start.OperationId;
        async Task Stage()
        {
            await new MainOwnerOperationJournalV1(h.Db).Store(ProductionExecutionLedgerV1.Contract,
                ProductionExecutionLedgerV1.Contract, command, h.User, [1], new { simulation = true }, [f.Root], new { }, default);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_mes_exec_v1.events(tenant_id,operation_id,root_id,occurrence_id,generation,revision,
                    domain_id,actual_id,source_id,source_revision,action,good,defect,body,digest,targets)
                VALUES({h.Tenant},{command},{f.Root},{start.Intent.OccurrenceId},{start.Intent.Generation},1,
                    {start.Intent.IdentityDomain},gen_random_uuid(),gen_random_uuid(),'1','START',0,0,''::bytea,encode(sha256(''::bytea),'hex'),ARRAY['WO'])
                """);
        }
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("trial");
            await Stage();
            Assert.Null(await a.Original(h.User, f.Root, command, default));
            await tx.RollbackToSavepointAsync("trial");
            Assert.Null(await a.Original(h.User, f.Root, command, default));
            await tx.CreateSavepointAsync("released");
            await Stage();
            await tx.ReleaseSavepointAsync("released");
            Assert.Null(await b.Original(h.User, f.Root, command, default));
            await tx.RollbackAsync();
        }
        Assert.Equal(0, await f.Count());
        await using var observer = await SeedForDatabase(database);
        await using var snap = await observer.Db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        var cut = await observer.Db.Database.SqlQueryRaw<string>("SELECT pg_current_snapshot()::text AS \"Value\"").SingleAsync();
        await f.Owner.RecordAsync(start);
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT pg_visible_in_snapshot(writer_xid,CAST({cut} AS pg_snapshot)) AS "Value"
            FROM cp6_mes_exec_v1.events WHERE tenant_id={h.Tenant} AND operation_id={command}
            """).SingleAsync());
        await snap.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0807_pending_machine_conflict_blocks_new_report_but_not_committed_start()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var start = await f.Next(0, "START");
        await f.Owner.RecordAsync(start);
        var report = await f.Next(0, "REPORT", "40");
        var run = Assert.Single(f.Source.Current!.Runs);
        var down = await f.Facts.ReceiveActualAsync(run.Machine.Id, Guid.NewGuid(),
            new("ACTUAL_DOWN", FactTime("08:01:00"), FactTime("08:45:00"), null, null, "模拟停机", null, null, []));
        Assert.Equal("PENDING", (await f.Facts.RetryAsync(down.IntentId)).CommandResult!.DecisionOutcome);
        Assert.Equal("EXEC_RESOURCE_UNPROVEN", await Denied(() => f.Owner.RecordAsync(report), 409));
        Assert.Equal(start.OperationId, (await f.Owner.OriginalAsync(f.Root, start.OperationId)).OperationId);
        Assert.Equal(1, await f.Count());
    }
}
