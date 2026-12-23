using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Wms;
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
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0808_before_grant_and_held_with_permanent_inbound_fence_only_return_unused_range()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, [new OutputPolicyFixture()]);
        var output = (await service.DeclareAsync(await PrepareOutput(h, f, service))).Output;
        var inbound = await OutputInbound(h);
        var authority = ExecutionAuthority(h);
        async Task<OutputClosureV1> Fence(OutputGrantCommandV1 request)
        {
            var close = new OutputCloseCommandV1(Guid.NewGuid(), request);
            // 本卡没有注册库存适配器。IN 对尚无计划的原请求以现有读门和原生事务永久禁止派送。
            var pending = await authority.ExecuteAsync(OperationsOwnerV1.Receipt, "query", true, (a, ct) =>
                inbound.Protocol.StartCloseWithinOwnerAsync(a, Guid.Parse(request.Request.Id), close.OperationId,
                    Bytes(close), null!, ct));
            Assert.Equal("UNKNOWN", pending.Status);
            return await service.CloseAsync(close);
        }
        var before = await RequestOutput(inbound, output, "0", "40");
        Assert.Equal("NOT_RESERVED", (await Fence(before)).State);
        await Denied(() => service.GrantAsync(before), 410);
        var held = await RequestOutput(inbound, output, "0", "40");
        var original = await service.GrantAsync(held);
        var closure = await Fence(held);
        Assert.Equal("FENCED_NOT_SENT", closure.State);
        Assert.True(closure.BudgetReleased);
        await Denied(() => service.GrantAsync(held), 410);
        Assert.True(MaterialValuesV1.Equal(original, await service.GrantOriginalAsync(held)));
        var later = await service.GrantAsync(await RequestOutput(inbound, output, "0", "40"));
        Assert.NotEqual(original.Leaf, later.Leaf);
        Assert.Equal(original.Allowance, later.Allowance);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0808_close_lookup_and_replay_check_the_original_area_before_conflict()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, [new OutputPolicyFixture()]);
        var output = (await service.DeclareAsync(await PrepareOutput(h, f, service))).Output;
        var inbound = await OutputInbound(h);
        var other = new Location { WarehouseCd = "FG08", LocationCd = "HOLD-B", AreaCd = "B" };
        h.Db.Locations.Add(other);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        async Task Area(string area) =>
            Assert.Equal(1, await h.Db.WmsRoleScopes.Where(s => s.RoleId == 72 && s.WarehouseCd == "FG08")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, area)));

        await Area("*");
        var first = await RequestOutput(inbound, output, "0", "40");
        var second = await RequestOutput((inbound.Protocol, new("LOCATION", inbound.Place.WarehouseId, other.Id)),
            output, "40", "100");
        await service.GrantAsync(first);
        await service.GrantAsync(second);
        var close = new OutputCloseCommandV1(Guid.NewGuid(), first);
        var mixed = close with { Original = second };
        var receipt = await service.CloseAsync(close);
        var alias = close with { Original = first with { Request = first.Request with { Id = first.Request.Id.ToUpperInvariant() } } };
        Assert.Equal(receipt, await service.CloseOriginalAsync(alias));
        Assert.Equal(receipt, await service.CloseAsync(alias));

        var api = new ProductionResultController(null!);
        async Task<byte[]> ErrorBody(OutputCloseCommandV1 command, bool write, int status)
        {
            var mvc = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
            var executed = new ActionExecutedContext(mvc, [], api);
            var data = JsonSerializer.SerializeToElement(command, MaterialValuesV1.Json);
            await new OrderOwnerResultAttribute().OnActionExecutionAsync(new ActionExecutingContext(mvc, [],
                new Dictionary<string, object?>(), api), async () =>
            {
                try
                {
                    executed.Result = write ? await api.CloseOutputGrant(data, service, default)
                        : await api.OutputClosureOriginal(data, service, default);
                }
                catch (OrderPriceCorrectionException e) { executed.Exception = e; }
                return executed;
            });
            Assert.Equal("no-store", mvc.HttpContext.Response.Headers.CacheControl.ToString());
            var response = Assert.IsType<ObjectResult>(executed.Result);
            Assert.Equal(status, response.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(response.Value, JsonSerializerOptions.Web);
        }

        async Task<int> Rows() => await h.Db.Database.SqlQuery<int>($"""
            SELECT ((SELECT count(*) FROM cp6_mes_output_v1.closures WHERE tenant_id={h.Tenant}) +
                    (SELECT count(*) FROM cp6_mes_output_v1.commands WHERE tenant_id={h.Tenant}) +
                    (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                       AND owner='Main.Mes.FinalOutput.v1'))::int AS "Value"
            """).SingleAsync();

        var before = await Rows();
        var conflict = await ErrorBody(mixed, false, 409);
        Assert.Contains("ORIGINAL_OPERATION_INPUT_CONFLICT", System.Text.Encoding.UTF8.GetString(conflict));
        Assert.Equal(conflict, await ErrorBody(mixed, true, 409));
        await Area("B");
        await Denied(() => service.GrantOriginalAsync(first), 404);
        Assert.Equal("60.00000000", (await service.GrantOriginalAsync(second)).Subject.Range.To);
        var missing = await ErrorBody(new(Guid.NewGuid(), second), false, 404);
        Assert.Equal(missing, await ErrorBody(close, false, 404));
        Assert.Equal(missing, await ErrorBody(mixed, false, 404));
        Assert.Equal(missing, await ErrorBody(close, true, 404));
        Assert.Equal(missing, await ErrorBody(mixed, true, 404));
        Assert.Equal(missing, await ErrorBody(new(Guid.NewGuid(), first), true, 404));
        await Area("NONE");
        Assert.Equal(missing, await ErrorBody(new(Guid.NewGuid(), second), false, 404));
        Assert.Equal(missing, await ErrorBody(mixed, false, 404));
        Assert.Equal(missing, await ErrorBody(close, true, 404));
        Assert.Equal(before, await Rows());
        await Area("*");
        Assert.Equal(receipt, await service.CloseOriginalAsync(close));
    }

    private sealed class OutputFault : DbCommandInterceptor
    {
        internal string? Fail;
        internal int Attempts;
        internal Action? Revoke;
        internal DateTimeOffset? LastAdmission;
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("FROM cp6_mes_wo_exec_v1.decisions WHERE tenant_id=") &&
                command.CommandText.Contains("AND revision>") && !command.CommandText.Contains("writer_xid"))
            {
                await using var now = command.Connection!.CreateCommand();
                now.Transaction = command.Transaction;
                now.CommandText = "SELECT clock_timestamp()";
                LastAdmission = new DateTimeOffset((DateTime)(await now.ExecuteScalarAsync(ct))!);
            }
            return result;
        }
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_mes_output_v1.deliveries")) return result;
            Attempts++;
            Revoke?.Invoke();
            Revoke = null;
            var fail = Fail;
            Fail = null;
            if (fail == "40001")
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
    public async Task Wp0808_plan_window_begins_after_final_source_check_and_cannot_be_renewed_by_replay()
    {
        var hook = new OutputFault();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [hook]);
        var f = await PrepareExecution(h);
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, []);
        var command = await PrepareOutput(h, f, service);
        var saved = (await service.PlanOriginalAsync(f.Root, command.PlanId)).Plan!;
        Assert.NotNull(hook.LastAdmission);
        Assert.True(saved.ExpiresAt >= hook.LastAdmission.Value.AddSeconds(60));
        var delay = saved.ExpiresAt - DateTimeOffset.UtcNow;
        if (delay > TimeSpan.Zero) await Task.Delay(delay + TimeSpan.FromMilliseconds(100));
        var replay = await service.PrepareAsync(new(command.PlanId, f.Root, saved.ExecutionId));
        Assert.Equal(saved.ExpiresAt, replay.Plan!.ExpiresAt);
        Assert.Equal("OUTPUT_PLAN_EXPIRED", await Denied(() => service.DeclareAsync(command), 409));
        Assert.Equal(0, await OutputCount(h));
        var next = await service.PrepareAsync(new(Guid.NewGuid(), f.Root, saved.ExecutionId));
        Assert.Equal("100.00000000", (await service.DeclareAsync(ConfirmOutput(next))).Output.Quantity);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0808_commit_loss_serialization_final_revocation_and_policy_unknown()
    {
        var hook = new OutputFault();
        var lost = new WorkOrderIntakeLostCommit();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [hook, lost]);
        var f = await PrepareExecution(h);
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, []);
        var command = await PrepareOutput(h, f, service);
        hook.Revoke = () => f.Source.Visible = false;
        await Denied(() => service.DeclareAsync(command), 404);
        f.Source.Visible = true;
        Assert.Equal(0, await OutputCount(h));
        hook.Attempts = 0;
        hook.Fail = "40001";
        lost.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => service.DeclareAsync(command), 503));
        Assert.Equal(4, hook.Attempts);
        var original = await service.OriginalAsync(f.Root, command.OperationId);
        Assert.Null(original.Output.Quality.Policy);
        Assert.Equal(1, await OutputCount(h));
        var request = await RequestOutput(await OutputInbound(h), original.Output, "0", "40");
        Assert.Equal("QUALITY_POLICY_UNKNOWN", await Denied(() => service.GrantAsync(request), 409));
        Assert.Equal(1, await OutputCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0808_savepoints_committed_cut_outer_abort_and_root_once_both_orders()
    {
        var hook = new AdoptionInterceptor();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [hook]);
        var f = await PrepareExecution(h);
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, [new OutputPolicyFixture()]);
        var command = await PrepareOutput(h, f, service);
        var authority = ExecutionAuthority(h);
        var ledger = new FinalOutputLedgerV1(h.Db);
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var cut = await peer.Database.SqlQueryRaw<string>("SELECT pg_current_snapshot()::text AS \"Value\"").SingleAsync();
        hook.Roots = 0;
        await Denied(() => authority.ExecuteAsync(OperationsOwnerV1.Mes, "start", true, async (a, ct) =>
        {
            var tx = h.Db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("output", ct);
            await WorkOrderReleaseOwnerV1.HoldExecutionRoot(h.Db, f.Root, ct);
            await service.DeclareWithinAsync(a, command, ct);
            Assert.Equal(1, hook.Roots);
            await Denied(() => ledger.Original<OutputDeclarationReceiptV1>(a, f.Root, command.OperationId, "DECLARE", null, ct), 404);
            await tx.RollbackToSavepointAsync("output", ct);
            Assert.Null(await ledger.Original<OutputDeclarationReceiptV1>(a, f.Root, command.OperationId, "DECLARE", null, ct));
            await WorkOrderReleaseOwnerV1.HoldExecutionRoot(h.Db, f.Root, ct);
            Assert.Equal(2, hook.Roots);
            return true;
        }), 503);
        Assert.Equal(0, await OutputCount(h));
        hook.Roots = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => authority.ExecuteAsync<int>(OperationsOwnerV1.Mes,
            "start", true, async (a, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("output", ct);
                var staged = await service.DeclareWithinAsync(a, command, ct);
                await WorkOrderReleaseOwnerV1.HoldExecutionRoot(h.Db, f.Root, ct);
                Assert.Equal(1, hook.Roots);
                await tx.ReleaseSavepointAsync("output", ct);
                await Denied(() => ledger.Read(f.Root, staged.Output.Id, h.User, ct), 404);
                await Denied(() => ledger.Original<OutputDeclarationReceiptV1>(a, f.Root, command.OperationId, "DECLARE", null, ct), 404);
                throw new InvalidOperationException("模拟外层中止");
            }));
        Assert.Equal(0, await OutputCount(h));
        var result = await service.DeclareAsync(command);
        Assert.False(await peer.Database.SqlQuery<bool>($"""
            SELECT pg_visible_in_snapshot(writer_xid,CAST({cut} AS pg_snapshot)) AS "Value"
            FROM cp6_mes_output_v1.outputs WHERE tenant_id={h.Tenant} AND output_id={result.Output.Id}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0808_competing_sixties_one_winner_second_leaf_aborts_and_lost_grant_recovers()
    {
        var lost = new WorkOrderIntakeLostCommit();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [lost]);
        var f = await PrepareExecution(h);
        var policy = new OutputPolicyFixture();
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, [policy]);
        var command = await PrepareOutput(h, f, service);
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var other = new FinalOutputOwnerV1(peer, f.Other(h with { Db = peer }), [policy]);
        var plan = (await service.PlanOriginalAsync(f.Root, command.PlanId)).Plan!;
        var rival = ConfirmOutput(await service.PrepareAsync(new(Guid.NewGuid(), f.Root, plan.ExecutionId)));
        async Task<FinalOutputV1?> Race(FinalOutputOwnerV1 owner, OutputDeclarationV1 c)
        {
            try { return (await owner.DeclareAsync(c)).Output; }
            catch (OrderPriceCorrectionException e) when (e.Message == "PHYSICAL_OUTPUT_OVERLAP") { return null; }
        }
        var output = Assert.Single((await Task.WhenAll(Race(service, command), Race(other, rival))).OfType<FinalOutputV1>());
        Assert.Equal(1, await OutputCount(h));
        var inbound = await OutputInbound(h);
        var first = await RequestOutput(inbound, output, "0", "60");
        var second = await RequestOutput(inbound, output, "40", "100");
        await Denied(() => ExecutionAuthority(h).ExecuteAsync(OperationsOwnerV1.Mes, "start", true, async (a, ct) =>
        {
            await service.GrantWithinAsync(a, first, ct);
            return await service.GrantWithinAsync(a, second, ct);
        }), 409);
        await Denied(() => service.GrantOriginalAsync(first), 404);
        async Task<OutputGrantV1?> Grant(FinalOutputOwnerV1 owner, OutputGrantCommandV1 c)
        {
            try { return await owner.GrantAsync(c); }
            catch (OrderPriceCorrectionException e) when (e.Message == "OUTPUT_RANGE_RESERVED") { return null; }
        }
        var winner = Assert.Single((await Task.WhenAll(Grant(service, first), Grant(other, second))).OfType<OutputGrantV1>());
        var rest = winner.RequestKey == first.RequestKey ? await RequestOutput(inbound, output, "60", "100")
            : await RequestOutput(inbound, output, "0", "40");
        lost.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => service.GrantAsync(rest), 503));
        Assert.Equal("40.00000000", (await service.GrantOriginalAsync(rest)).Subject.Range.To);
        Assert.Equal(100m, await h.Db.Database.SqlQuery<decimal>($"""
            SELECT sum(end_at-start_at) AS "Value" FROM cp6_mes_output_v1.grants WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0808_hidden_reads_compare_bytes_unknown_child_key_cross_tenant_and_legacy_fence()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        var policy = new OutputPolicyFixture();
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, [policy]);
        var command = await PrepareOutput(h, f, service);
        var api = new ProductionResultController(null!);
        var json = JsonSerializer.Serialize(command, MaterialValuesV1.Json);
        using var bad = JsonDocument.Parse(json[..^1] + ",\"goodQty\":\"200\"}");
        Assert.IsType<BadRequestObjectResult>(await api.DeclareOutput(bad.RootElement, service, default));
        using var doc = JsonDocument.Parse(json.Replace(command.RootId.ToString(), command.RootId.ToString().ToUpperInvariant()));
        var result = Assert.IsType<OutputDeclarationReceiptV1>(Assert.IsType<OkObjectResult>(
            await api.DeclareOutput(doc.RootElement, service, default)).Value);
        var output = result.Output;
        async Task<byte[]> Missing(FinalOutputOwnerV1 source, Guid id, bool original)
        {
            var mvc = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
            var response = new ActionExecutedContext(mvc, [], api);
            await new OrderOwnerResultAttribute().OnActionExecutionAsync(new ActionExecutingContext(mvc, [],
                new Dictionary<string, object?>(), api), async () =>
            {
                try
                {
                    response.Result = original ? await api.OutputOriginal(f.Root, id, source, default)
                        : await api.Output(f.Root, id, source, default);
                }
                catch (Exception e) { response.Exception = e; }
                return response;
            });
            var body = Assert.IsType<ObjectResult>(response.Result);
            Assert.Equal(404, body.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(body.Value, JsonSerializerOptions.Web);
        }
        var absent = await Missing(service, Guid.NewGuid(), false);
        Assert.Equal(absent, await Missing(service, Guid.NewGuid(), true));
        async Task Both(FinalOutputOwnerV1 source)
        {
            Assert.Equal(absent, await Missing(source, output.Id, false));
            Assert.Equal(absent, await Missing(source, command.OperationId, true));
            Assert.Equal(absent, await Missing(source, Guid.NewGuid(), true));
            await Denied(() => source.DeclareAsync(command with { PlanDigest = new string('0',64) }), 404);
        }
        policy.Visible = false;
        await Both(service);
        policy.Visible = true;
        f.Source.Visible = false;
        await Both(service);
        f.Source.Visible = true;
        await PolicyReadScope(h, OperationsOwnerV1.Production, 4);
        await Both(service);
        await PolicyReadScope(h, OperationsOwnerV1.Production, 5);
        await using (var foreign = await SeedForDatabase(database))
        {
            foreach (var resource in new[] { OperationsOwnerV1.Mes, OperationsOwnerV1.Production })
                foreach (var action in new[] { "query", "start", "complete" }) await EngineeringAction(foreign, resource, action);
            await OutputActions(foreign);
            await Both(new(foreign.Db, f.Other(foreign), [policy]));
        }
        var authority = ExecutionAuthority(h);
        var inbound = Inbound(h, authority);
        h.Db.WmsRoleScopes.Add(new() { RoleId = 72, WarehouseCd = "*", AreaCd = "*" });
        await h.Db.SaveChangesAsync();
        var req = ReceiptRequest();
        req.WorkOrderNo = f.No;
        req.SourceType = InboundSourceType.Production;
        Assert.Equal("FINAL_OUTPUT_REQUIRED", await Denied(() => inbound.ConfirmReceiptAsync(req, null), 409));
        Assert.Equal("FINAL_OUTPUT_REQUIRED", await Denied(() => inbound.CreateFinishedGoodsFromWorkOrderAsync(f.No, 200, null), 409));
        Assert.Empty(await h.Db.InboundReceipts.ToArrayAsync());
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == OperationsOwnerV1.Production);
        await h.Db.Sys_Menus.Where(m => m.MenuId == menu.MenuId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
        await Both(service);
        Assert.Equal(1, await OutputCount(h));
    }
}
