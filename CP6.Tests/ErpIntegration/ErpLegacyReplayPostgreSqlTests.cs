using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CP6.Tests.ErpIntegration.ErpHttpAuthorizationTests;

namespace CP6.Tests.ErpIntegration;

[Collection("CurrentPermissionPostgres")]
public sealed class ErpLegacyReplayPostgreSqlTests(CurrentPermissionPostgresFixture server)
{
    private const string Order = "SO-FIRST";
    private readonly OpsClock clock = new();

    private async Task<Fixture> Start(ReplayHost mode = ReplayHost.Normal)
    {
        var name = "replay_" + Guid.NewGuid().ToString("N");
        await using var owner = await server.OpenOwnerAsync();
        await CurrentPermissionPostgresFixture.Sql(owner, $"CREATE DATABASE {name}");
        await using var context = server.Context(First, name);
        return await Fixture.StartPostgreSqlAsync(context.Database.GetConnectionString()!, services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
            services.AddSingleton<IErpIntegrationEffectOwnerV1>(new SimulatedEffectOwner());
        }, mode);
    }

    private sealed record Command(string Path, ErpReplayRequest Body);

    private async Task<Command[]> Seed(Fixture host)
    {
        await host.SeedOpsAuthorityAsync();
        var envelope = await host.SeedOpsInbox(clock.GetUtcNow(), First);
        await host.SeedOpsInbox(clock.GetUtcNow(), Second);
        var result = await host.AddOpsCommittedResultAsync(clock);
        await host.AddOpsBridgeAsync(Order, clock, withResult: false);
        await using var db = host.Queue.CreateDbContext();
        var inbox = await db.Inbox.SingleAsync(x => x.MessageId == envelope.MessageId);
        var bridge = await db.OrderBridges.SingleAsync(x => x.OrderKey == Order);
        return
        [
            new($"{ReplayPath}/{inbox.MessageId}/replay", new(Guid.NewGuid(), inbox.RowVersion, inbox.PayloadSha256, "dependency-recovered")),
            new($"{DeliveryReplayPath}/results/{result.Id:D}/replay", new(Guid.NewGuid(), result.RowVersion, result.PayloadSha256, "dependency-recovered")),
            new($"{DeliveryReplayPath}/bridges/{Order}/replay", new(Guid.NewGuid(), bridge.RowVersion,
                ErpDeliveryReplayService.BridgeHash(First, Order), "dependency-recovered"))
        ];
    }

    [CurrentPermissionPostgresFact]
    public async Task Disabled_and_missing_ops_close_both_lists_and_all_three_commands()
    {
        foreach (var mode in new[] { ReplayHost.Disabled, ReplayHost.MissingOps })
        {
            await using var host = await Start(mode);
            Command[] commands = mode == ReplayHost.Disabled
                ? new[] { ReplayPath + "/message/replay", DeliveryReplayPath + $"/results/{Guid.NewGuid():D}/replay",
                    DeliveryReplayPath + "/bridges/" + Order + "/replay" }
                    .Select(path => new Command(path, new(Guid.NewGuid(), new byte[8], new string('a', 64), "dependency-recovered"))).ToArray()
                : await Seed(host);
            var before = await host.CountOps();
            foreach (var path in new[] { ReplayPath, DeliveryReplayPath })
            {
                using var list = await host.OpsRequest(HttpMethod.Get, path);
                await Closed(list, mode);
            }
            foreach (var request in commands)
            {
                using var post = await host.OpsRequest(HttpMethod.Post, request.Path, request.Body);
                await Closed(post, mode);
            }
            Assert.Equal(before, await host.CountOps());
        }

        static async Task Closed(HttpResponseMessage response, ReplayHost mode)
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
            if (mode == ReplayHost.Disabled) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            else
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.Equal("""{"code":"C03_ERP_UNAVAILABLE"}""", await response.Content.ReadAsStringAsync());
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Legacy_lists_require_current_evidence_and_commands_recheck_revocation()
    {
        await using var host = await Start();
        var commands = await Seed(host);
        var before = await host.CountOps();
        var other = Guid.NewGuid();
        await host.ChangeDbAsync(async db =>
        {
            var menu = await db.Sys_Menus.SingleAsync(x => x.MenuKey == "integration-ops");
            const int role = Fixture.IntegrationRole + 1;
            db.Sys_Roles.Add(new() { TenantId = Second, RoleId = role, RoleName = "乙方只读", Enable = true });
            db.Sys_Users.Add(new() { TenantId = Second, Id = other, UserName = "reader-b", RoleId = role, Enable = true });
            foreach (var action in new[] { "query", "evidence" })
            {
                db.Sys_MenuActions.Add(new() { TenantId = Second, MenuId = menu.MenuId, ActionCode = action, ActionName = action });
                db.Sys_RoleActions.Add(new() { TenantId = Second, RoleId = role, MenuId = menu.MenuId, ActionCode = action });
            }
        });
        await using var queue = host.Queue.CreateDbContext();
        foreach (var (tenant, actor, role) in new[] { (First, Operator, "Admin"), (First, Operator, "1"), (Second, other, "Admin") })
        {
            using var list = await host.OpsRequest(HttpMethod.Get, ReplayPath, tenant: tenant, actor: actor, role: role);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.True(list.Headers.CacheControl?.NoStore);
            using var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            var row = await queue.Inbox.SingleAsync(x => x.TenantId == tenant && x.Status == ErpInboxStatus.DeadLettered);
            Assert.Equal(row.MessageId, item.GetProperty("messageId").GetString());
            Assert.Equal(row.RowVersion, item.GetProperty("rowVersion").GetBytesFromBase64());
            Assert.Equal(row.PayloadSha256, item.GetProperty("payloadSha256").GetString());
            Assert.False(item.TryGetProperty("payload", out _));
            Assert.Equal(IntegrationOpsDirectoryV1.SafeCode(row.ErrorCode!), item.GetProperty("errorCode").GetString());
            using var deliveries = await host.OpsRequest(HttpMethod.Get, DeliveryReplayPath, tenant: tenant, actor: actor, role: role);
            Assert.Equal(HttpStatusCode.OK, deliveries.StatusCode);
            using var index = JsonDocument.Parse(await deliveries.Content.ReadAsStringAsync());
            Assert.Equal(tenant == First ? 2 : 0, index.RootElement.GetProperty("items").GetArrayLength());
        }
        await host.RevokeOpsAsync("deliver", "replay");
        foreach (var request in commands)
        {
            using var invalid = await host.OpsRequest(HttpMethod.Post, request.Path, request.Body with { OperationId = Guid.Empty });
            await ExpectOpsError(invalid, HttpStatusCode.BadRequest, "REPLAY_INPUT_INVALID");
            using var denied = await host.OpsRequest(HttpMethod.Post, request.Path, request.Body);
            await ExpectOpsError(denied, HttpStatusCode.Forbidden, "INTEGRATION_ACTION_DENIED");
        }
        await host.MaskOpsFieldsAsync();
        foreach (var path in new[] { ReplayPath, DeliveryReplayPath })
        {
            using var denied = await host.OpsRequest(HttpMethod.Get, path);
            await ExpectOpsError(denied, HttpStatusCode.Forbidden, "INTEGRATION_READ_DENIED");
        }
        Assert.Equal(before, await host.CountOps());
    }

    [CurrentPermissionPostgresFact]
    public async Task Legacy_replay_preserves_origin_rollback_lost_response_and_competing_actors()
    {
        await using var host = await Start();
        var commands = await Seed(host);
        var before = await host.CountOps();
        foreach (var (path, body) in commands)
        {
            using var stale = await host.OpsRequest(HttpMethod.Post, path, body with { RowVersion = new byte[8] });
            await ExpectOpsError(stale, HttpStatusCode.Conflict, "NATIVE_VERSION_CHANGED");
            using var changed = await host.OpsRequest(HttpMethod.Post, path, body with { PayloadSha256 = new string('0', 64) });
            await ExpectOpsError(changed, HttpStatusCode.Conflict, "ORIGINAL_IDENTITY_CONFLICT");
        }
        var (resultPath, result) = commands[1];
        await host.InstallOpsFaultAsync(result.OperationId);
        using (var failed = await host.OpsRequest(HttpMethod.Post, resultPath, result))
        {
            await ExpectOpsError(failed, HttpStatusCode.ServiceUnavailable, "C03_ERP_UNAVAILABLE");
            using var error = JsonDocument.Parse(await failed.Content.ReadAsStringAsync());
            Assert.Equal("UNKNOWN", error.RootElement.GetProperty("status").GetString());
            Assert.Equal(result.OperationId, error.RootElement.GetProperty("operationId").GetGuid());
        }
        Assert.Equal(before, await host.CountOps());
        var lookup = "/api/integration-ops/v1/replays/" + result.OperationId;
        Assert.Equal("NOT_OBSERVED", (await host.OpsJson<ErpIntegrationOpsV1.OperationLookup>(HttpMethod.Get, lookup)).Status);
        await host.ChangeDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM public.fixture_intops_fault"));
        await Assert.ThrowsAnyAsync<HttpRequestException>(async () =>
        {
            using var lost = await host.OpsRequest(HttpMethod.Post, resultPath, result, drop: true);
        });
        Assert.Equal("Scheduled", (await host.OpsJson<ErpIntegrationOpsV1.OperationLookup>(HttpMethod.Get, lookup)).Status);
        var competitor = Guid.NewGuid();
        await host.ChangeDbAsync(db =>
        {
            db.Sys_Users.Add(new() { TenantId = First, Id = competitor, UserName = "operator-b", RoleId = Fixture.IntegrationRole, Enable = true });
            return Task.CompletedTask;
        });
        var (inboxPath, inbox) = commands[0];
        var actors = new[] { Operator, competitor };
        var race = await Task.WhenAll(actors.Select(actor => host.OpsRequest(HttpMethod.Post, inboxPath, inbox, actor: actor)));
        using var a = race[0];
        using var b = race[1];
        var winner = a.StatusCode == HttpStatusCode.Accepted ? 0 : 1;
        Assert.Equal(HttpStatusCode.Accepted, race[winner].StatusCode);
        await ExpectOpsError(race[1 - winner], HttpStatusCode.Conflict, "REPLAY_OPERATION_CONFLICT");
        using var takeover = await host.OpsRequest(HttpMethod.Post, inboxPath, inbox, actor: actors[1 - winner]);
        await ExpectOpsError(takeover, HttpStatusCode.Conflict, "REPLAY_OPERATION_CONFLICT");
        foreach (var (path, body) in commands)
        {
            var actor = path == inboxPath ? actors[winner] : Operator;
            using var first = await host.OpsRequest(HttpMethod.Post, path, body, actor: actor);
            using var again = await host.OpsRequest(HttpMethod.Post, path, body, actor: actor);
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
            Assert.Equal(await first.Content.ReadAsByteArrayAsync(), await again.Content.ReadAsByteArrayAsync());
            var receipt = await first.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(body.OperationId, receipt.GetProperty("operationId").GetGuid());
        }
        Assert.Equal(before with { InboxAudits = 1, DeliveryAudits = 2, Receipts = 3 }, await host.CountOps());
    }
}
