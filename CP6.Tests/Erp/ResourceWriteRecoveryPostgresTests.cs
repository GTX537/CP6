using System.Data.Common;
using System.Net;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData("40001")]
    [InlineData("40P01")]
    public async Task Wp0801_postgres_confirmed_abort_retries_one_durable_original(string sqlState)
    {
        var interceptor = new ResourceAbortAtCommit(sqlState);
        await using var h = await Seed(interceptor);
        var authority = await GrantMachine(h);
        await SeedMachine(h);
        var id = await h.Db.Machines.Select(row => row.Id).SingleAsync();
        var gate = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), TimeProvider.System);
        var before = await gate.ReadAsync("MACHINE", id);
        var operation = Guid.NewGuid();
        var input = new ResourceMasterPatchV1(Name: JsonSerializer.SerializeToElement("模拟确认回滚后的资料"));
        interceptor.Armed = true;
        var receipt = await gate.PatchMasterAsync("MACHINE", id, operation, input, before.WriteToken);
        Assert.Equal(1, interceptor.Injections);
        Assert.True(receipt.Changed);
        Assert.Equal("2", receipt.Version);
        Assert.Equal(receipt, (await gate.ReadMasterOperationAsync("MACHINE", id, operation)).Result);
        Assert.Equal("模拟确认回滚后的资料", await h.Db.Machines.Select(row => row.MachineName).SingleAsync());
    }

    private sealed class ResourceAbortAtCommit(string sqlState) : DbTransactionInterceptor
    {
        internal bool Armed { get; set; }
        internal int Injections { get; private set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!Armed) return result;
            Armed = false;
            Injections++;
            await using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sqlState == "40001"
                ? "DO $$ BEGIN RAISE EXCEPTION '模拟完整事务冲突' USING ERRCODE='40001'; END $$;"
                : "DO $$ BEGIN RAISE EXCEPTION '模拟完整事务冲突' USING ERRCODE='40P01'; END $$;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_final_gate_holds_sources_against_a_second_connection()
    {
        await using var h = await Seed();
        await GrantMachine(h);
        await SeedMachine(h);
        await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await writer.Database.OpenConnectionAsync();
        var pid = ((NpgsqlConnection)writer.Database.GetDbConnection()).ProcessID;
        await using var readTransaction = await h.Db.Database.BeginTransactionAsync();
        await new ResourceGateStoreV1(h.Db).Fence(default);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var write = writer.Machines.ExecuteUpdateAsync(set => set.SetProperty(row => row.MachineName, "模拟并发后继"), deadline.Token);
        try
        {
            while (!await h.Db.Database.SqlQuery<bool>($"""
                SELECT pg_backend_pid()=ANY(pg_blocking_pids({pid})) AS "Value"
                """).SingleAsync(deadline.Token))
                await Task.Delay(20, deadline.Token);

            Assert.Equal("Machine MC1", await h.Db.Machines.Select(row => row.MachineName).SingleAsync(deadline.Token));
            Assert.False(write.IsCompleted);
        }
        finally { await readTransaction.RollbackAsync(); }
        Assert.Equal(1, await write);
        Assert.Equal("模拟并发后继", await h.Db.Machines.Select(row => row.MachineName).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_lost_commit_recovers_original_and_revocation_matches_absence()
    {
        var fault = new CommitFault();
        await using var h = await Seed(fault);
        var authority = await GrantMachine(h);
        await SeedMachine(h);
        var id = await h.Db.Machines.Select(row => row.Id).SingleAsync();
        var gate = new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), TimeProvider.System);
        var before = await gate.ReadAsync("MACHINE", id);
        var command = Guid.NewGuid();
        var change = new ResourceMasterPatchV1(Name: JsonSerializer.SerializeToElement("模拟未知提交"));
        fault.Armed = true;
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            gate.PatchMasterAsync("MACHINE", id, command, change, before.WriteToken));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", failure.Message);

        await h.Db.Sys_RoleActions.Where(row => row.MenuId == 310 && row.ActionCode == "edit").ExecuteDeleteAsync();
        var original = await gate.ReadMasterOperationAsync("MACHINE", id, command);
        Assert.Equal("COMMITTED", original.State);
        Assert.Equal(original.Result, await gate.PatchMasterAsync("MACHINE", id, command, change, null));
        Assert.Equal(original.Result, (await gate.CloseMasterOperationAsync("MACHINE", id, command)).Result);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            gate.ReadMasterOperationAsync("MACHINE", id, Guid.NewGuid()));
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == 310 && row.ActionCode == "query").ExecuteDeleteAsync();
        var revoked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            gate.ReadMasterOperationAsync("MACHINE", id, command));
        Assert.Equal((missing.Status, missing.Message), (revoked.Status, revoked.Message));
        Assert.Equal("模拟未知提交", await h.Db.Machines.Select(row => row.MachineName).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_fixed_http_rejects_etag_asof_and_multiple_conditions()
    {
        await using var h = await Seed();
        await GrantMachine(h);
        await SeedMachine(h);
        var id = await h.Db.Machines.Select(row => row.Id).SingleAsync();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, new Dictionary<string, string>
        {
            ["Security__ResourceWrite__ActiveKeyId"] = "simulation",
            ["Security__ResourceWrite__Keys__simulation"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
        });
        var cookies = await Login(host, h);
        var path = $"api/mes/res/v1/machines/{id:D}";
        using var detail = await host.Send(OperationsRequest(cookies, HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var document = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var current = document.RootElement.GetProperty("writeToken").GetString()!;
        var commandId = Guid.NewGuid();
        using var etag = Patch(path + "?asOf=2026-12-08T07:30:00Z");
        etag.Headers.TryAddWithoutValidation("If-Match", $"\"{current}\"");
        using var missing = await host.Send(etag);
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        using var repeated = Patch(path);
        repeated.Headers.TryAddWithoutValidation("X-Resource-Write-Token", new[] { current, current });
        using var invalid = await host.Send(repeated);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using var exact = Patch(path);
        exact.Headers.TryAddWithoutValidation("X-Resource-Write-Token", current);
        using var success = await host.Send(exact);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        using var absent = await host.Send(OperationsRequest(cookies, HttpMethod.Get, path + $"/commands/{Guid.NewGuid():D}"));
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == 310 && row.ActionCode == "query").ExecuteDeleteAsync();
        var refreshedCookies = await Login(host, h);
        using var revoked = await host.Send(OperationsRequest(refreshedCookies, HttpMethod.Get, path + $"/commands/{commandId:D}"));
        Assert.Equal(absent.StatusCode, revoked.StatusCode);
        Assert.Equal(await absent.Content.ReadAsByteArrayAsync(), await revoked.Content.ReadAsByteArrayAsync());

        HttpRequestMessage Patch(string address)
        {
            var request = OperationsRequest(cookies, HttpMethod.Patch, address, new { name = "模拟 HTTP 更新" });
            request.Headers.TryAddWithoutValidation("X-Command-Id", commandId.ToString("D"));
            return request;
        }
    }
}
