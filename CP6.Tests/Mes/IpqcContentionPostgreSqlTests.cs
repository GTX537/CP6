using System.Text;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0905_current_source_rechecked_after_wait_and_before_commit_in_both_orders()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        f.Source.Mapping = SiteMapping();
        var start = await SendExecution(f, 0, "START");
        await ApplyExecution(f, start);
        await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "40"));
        var authority = ExecutionAuthority(h);
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await peer.Database.OpenConnectionAsync();
        const string pid = "SELECT pg_backend_pid() AS \"Value\"";
        var first = await h.Db.Database.SqlQueryRaw<int>(pid).SingleAsync();
        var other = await peer.Database.SqlQueryRaw<int>(pid).SingleAsync();
        Assert.NotEqual(first, other);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        async Task Blocked(CP6Context owner, int waiting)
        {
            while (!await owner.Database.SqlQuery<bool>($"""
                SELECT pg_backend_pid()=ANY(pg_blocking_pids({waiting})) AS "Value"
                """).SingleAsync(ct)) await Task.Delay(20, ct);
        }
        Task<IpqcExecutionChainV1> Chain(OperationsAccessV1 a, CancellationToken t) =>
            f.Owner.HoldIpqcChain(a, f.Root, start.Fact.Id, "2", true, t);

        await using (var tx = await peer.Database.BeginTransactionAsync(ct))
        {
            await WorkOrderReleaseOwnerV1.HoldExecutionRoot(peer, f.Root, ct);
            var waiting = authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, Chain, ct);
            await Blocked(peer, first);
            Assert.False(waiting.IsCompleted);
            f.Source.Visible = false;
            await tx.CommitAsync(ct);
            await Denied(() => waiting, 404);
        }
        f.Source.Visible = true;
        await using (var tx = await peer.Database.BeginTransactionAsync(ct))
        {
            Task? waiting = null;
            await Denied(() => authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (a, t) =>
            {
                var chain = await Chain(a, t);
                waiting = WorkOrderReleaseOwnerV1.HoldExecutionRoot(peer, f.Root, t);
                await Blocked(h.Db, other);
                Assert.False(waiting.IsCompleted);
                f.Source.Visible = false;
                return chain;
            }, ct), 404);
            await waiting!;
            await tx.CommitAsync(ct);
        }
        f.Source.Visible = true;
        Assert.Equal("40", (await authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, Chain, ct)).Last.Good);
        Assert.Equal(2, await AdoptionCount(h, "decisions"));
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_ipqc_v1.tasks WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0905_explicit_null_400_body_and_uppercase_transport_id()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var start = await SendExecution(f, 0, "START");
        async Task<byte[]> Reject(string field)
        {
            var request = JsonNode.Parse(Bytes(start))!;
            request["event"]!["evidence"]![field] = null;
            var api = new WorkOrderController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            api.Request.Body = new MemoryStream(Bytes(request));
            return await IpqcDenial(api, () => api.AdoptExecution(f.Owner, default), 400);
        }
        var extra = await Reject("unknownField");
        Assert.Equal(Encoding.UTF8.GetBytes("""{"code":400,"message":"WO_EXEC_INVALID"}"""), extra);
        Assert.Equal(extra, await Reject("scopeMapping"));
        Assert.Equal(0, await AdoptionCount(h, "inbox"));
        var upper = Encoding.UTF8.GetString(Bytes(start)).Replace(start.OperationId.ToString("D"),
            start.OperationId.ToString("D").ToUpperInvariant(), StringComparison.Ordinal);
        var result = await f.Owner.WorkOrderFacts.AdoptAsync(Encoding.UTF8.GetBytes(upper));
        Assert.Equal("APPLIED", result.State);
        Assert.Equal(start.OperationId, result.OperationId);
        Assert.Equal(Bytes(result), Bytes(await f.Owner.WorkOrderFacts.AdoptAsync(Bytes(start))));
        Assert.Equal(1, await AdoptionCount(h, "inbox"));
    }
}
