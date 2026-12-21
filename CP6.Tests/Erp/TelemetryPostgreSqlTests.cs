using System.Net;
using HttpMethod = System.Net.Http.HttpMethod;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 隔离夹具只替代专业发行和采集服务身份。两种模式都不连接设备。
    private sealed record SimulatedTelemetry(TelemetryOwnerV1 Owner, TelemetryAdapterV1 Adapter,
        Guid Stream, TelemetryProfileV1 Profile, DateTimeOffset At)
    {
        internal TelemetryPointV1 Point(string id, string? value, int seconds = 0, string sequence = "1")
            => new(id, Profile.Session, sequence, At.AddSeconds(seconds), value, "C", "CAL-1", "SYNC", "SIMULATED-" + id);
        internal TelemetryBatchV1 Batch(params TelemetryPointV1[] points) =>
            new(Guid.NewGuid(), Stream, Profile.Revision, points);
    }

    private static async Task PublishTelemetry(Harness h, Guid stream, TelemetryProfileV1 profile)
        => await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_telemetry_v1.profiles(tenant,environment,stream,revision,original)
            VALUES({h.Tenant},{ScopeEnvironment},{stream},{long.Parse(profile.Revision)},{MainOwnerOperationJournalV1.Encode(profile)})
            """);

    private static TelemetryOwnerV1 TelemetryOwner(Harness h, TelemetryAdapterV1 adapter) =>
        new(h.Db, ScopeFence(h), _ => Task.FromResult(h.User), _ => Task.FromResult(adapter));

    private static async Task<SimulatedTelemetry> SimulatedSource(Harness h, string mode = "REAL", bool setup = true)
    {
        if (setup)
        {
            await RegisterScope(h);
            foreach (var action in new[] { "read", "history", "recover", "ack", "close" })
                await EngineeringAction(h, "wms-iot", action);
            h.Db.WmsRoleScopes.Add(new() { RoleId = 72, WarehouseCd = "W1", AreaCd = "*" });
        }
        var device = "SIMULATED-" + mode + Guid.NewGuid().ToString("N");
        h.Db.ClientDevices.Add(new() { DeviceId = device, WarehouseCd = "W1", Platform = "Windows",
            PublicKey = "SIMULATED-NON-DEVICE", ActivatedAt = DateTime.UtcNow });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var revision = await h.Db.Database.SqlQuery<string>($"""
            SELECT revision::text AS "Value" FROM cp6_authentication_v1.device_versions
            WHERE tenant_id={h.Tenant} AND device_id={device}
            """).SingleAsync();
        var stream = Guid.NewGuid();
        var adapter = new TelemetryAdapterV1(ScopeEnvironment, h.Tenant, Guid.NewGuid(), "simulated-adapter", "1", mode, true);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_telemetry_v1.streams(tenant,environment,stream,site,warehouse,location,sensor,kind,unit,mode,adapter,principal,device,origin)
            VALUES({h.Tenant},{ScopeEnvironment},{stream},'SITE','W1','L1','S1','TEMP','C',{mode},{adapter.Client},{adapter.Principal},{device},'SIMULATED-FIXTURE')
            """);
        var at = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60);
        var policy = new TelemetryPolicyV1("SIMULATED-POLICY", "1", "C", "2", "8", 2, "0", 600, 10,
            at.AddDays(-1), "SIMULATED-APPROVAL", "SIMULATED-REVIEWER", "HIGH");
        var profile = new TelemetryProfileV1("1", "1", revision, "session-1", at.AddDays(-1),
            at.AddDays(1), "CAL-1", "SIMULATED-QUALIFICATION", true, true, policy);
        await PublishTelemetry(h, stream, profile);
        return new(TelemetryOwner(h, adapter), adapter, stream, profile, at);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1043_Batch_source_identity_late_cut_and_mode()
    {
        await using var h = await Seed();
        var real = await SimulatedSource(h);
        var sim = await SimulatedSource(h, "SIMULATION", false);
        var p = real.Point("a", "8");
        var batch = real.Batch(p, p, p with { Value = "8.1" }, p with { Session = "unknown" },
            real.Point("bad", "1e2"), real.Point("zero", "0", -1), real.Point("missing", null, -2));
        var first = await real.Owner.IngestAsync(batch);
        Assert.Equal(new[] { "ACCEPTED", "DUPLICATE", "EVENT_CONFLICT", "SESSION_UNREGISTERED",
            "VALUE_INVALID", "ACCEPTED", "ACCEPTED" }, first.Items.Select(x => x.State));
        Assert.Equal(first.Items[0].ReadingId, first.Items[1].ReadingId);
        Assert.Equal(first.Items, (await real.Owner.IngestAsync(batch)).Items);
        Assert.Equal(first.Items, (await real.Owner.BatchResultAsync(real.Stream, batch.OperationId)).Items);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => real.Owner.IngestAsync(batch with { Items = [p] }))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => sim.Owner.IngestAsync(batch))).Status);
        var original = await real.Owner.HistoryAsync(real.Stream, limit: 1);
        Assert.Equal(3, original.Total);
        Assert.Empty(Assert.Single(await real.Owner.SensorsAsync("REAL")).Alarms);
        await sim.Owner.IngestAsync(sim.Batch(p with { Value = "8.1" }));
        Assert.Single(Assert.Single(await real.Owner.SensorsAsync("SIMULATION")).Alarms);
        await real.Owner.IngestAsync(real.Batch(real.Point("late", "9", -10)));
        var page = await real.Owner.HistoryAsync(real.Stream, original.Cut, 1);
        Assert.Equal(3, page.Total);
        Assert.Equal("0", page.Items[0].Value);
        Assert.Equal("VALID", page.Items[0].Quality);
        Assert.Null(page.Items[1].Value);
        Assert.Equal("MISSING", page.Items[1].Quality);
        Assert.All(page.Items, x => Assert.True(x.Late));
        var view = Assert.Single(await real.Owner.SensorsAsync("REAL"));
        Assert.Equal(4, view.Count);
        Assert.Equal("8", view.Current!.Value);
        Assert.Empty(view.Alarms);
        var next = real.Profile with { Revision = "2", Session = "session-2" };
        await PublishTelemetry(h, real.Stream, next);
        var reboot = real with { Profile = next };
        await real.Owner.IngestAsync(reboot.Batch(reboot.Point("a", "8.1", 2)));
        Assert.Equal(5, (await real.Owner.HistoryAsync(real.Stream)).Total);
        Assert.Equal("8.1", Assert.Single(await real.Owner.SensorsAsync("REAL")).Current!.Value);
        Assert.Equal("DUPLICATE", Assert.Single((await real.Owner.IngestAsync(real.Batch(p))).Items).State);
        Assert.Empty(await h.Db.IotSensorReadings.ToArrayAsync());
        Assert.Empty(await h.Db.Stocks.ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1043_Alarm_ack_quality_disconnect_clear_and_policy_history()
    {
        await using var h = await Seed();
        var f = await SimulatedSource(h);
        var service = f.Owner;
        async Task<TelemetrySensorV1> Read() => Assert.Single(await service.SensorsAsync("REAL"));
        await service.IngestAsync(f.Batch(f.Point("a", "8"), f.Point("b", "8.1", 1)));
        var alarm = Assert.Single((await Read()).Alarms);
        await service.IngestAsync(f.Batch(f.Point("bad-time", "7", 7200)));
        var suspect = await Read();
        Assert.Equal("8.1", suspect.LastValue);
        Assert.Equal("UNKNOWN", suspect.Knowledge);
        alarm = Assert.Single(suspect.Alarms);
        var ack = new TelemetryDecisionV1(Guid.NewGuid(), f.Stream, alarm.AlarmId, "ACK", alarm.Tag, "已看见");
        var saved = await service.DecideAsync(ack);
        Assert.Equal("ACKNOWLEDGED", saved.Workflow);
        Assert.Equal("ACTIVE", saved.Signal);
        Assert.Equal(saved, await service.DecideAsync(ack));
        Assert.Equal(saved, await service.ResultAsync(f.Stream, ack.OperationId));
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.DecideAsync(ack with { Reason = "异体" }))).Status);
        await service.IngestAsync(f.Batch(f.Point("c", "7", 2), f.Point("d", "7", 3) with { Unit = "F" },
            f.Point("e", "7", 4) with { Calibration = null }, f.Point("future", "7", 3600)));
        var unknown = await Read();
        Assert.Equal("UNKNOWN", unknown.Knowledge);
        Assert.Equal("ACTIVE", Assert.Single(unknown.Alarms).Signal);
        Assert.Equal("SUSPECT", (await service.HistoryAsync(f.Stream)).Items[0].Quality);
        var offline = f.Profile with { Revision = "2", Connected = false };
        await PublishTelemetry(h, f.Stream, offline);
        Assert.Equal("UNKNOWN", (await Read()).Knowledge);
        var online = f.Profile with { Revision = "3" };
        await PublishTelemetry(h, f.Stream, online);
        var next = f with { Profile = online };
        await service.IngestAsync(next.Batch(next.Point("f", "8", 5), next.Point("g", "2", 6)));
        var clear = Assert.Single((await Read()).Alarms);
        Assert.Equal("CLEARED", clear.Signal);
        Assert.Equal("ACKNOWLEDGED", clear.Workflow);
        Assert.NotNull(clear.ClearReading);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.DecideAsync(
            ack with { OperationId = Guid.NewGuid(), Action = "CLOSE", Tag = clear.Tag.Replace(alarm.AlarmId.ToString(), Guid.NewGuid().ToString()) }))).Status);
        var close = await service.DecideAsync(ack with { OperationId = Guid.NewGuid(), Action = "CLOSE", Tag = clear.Tag });
        Assert.Equal("CLOSED", close.Workflow);
        var policy = online.Policy with { Revision = "2", EffectiveFrom = f.At.AddSeconds(7), High = "7" };
        next = f with { Profile = online with { Revision = "4", Policy = policy } };
        await PublishTelemetry(h, f.Stream, next.Profile);
        await service.IngestAsync(next.Batch(next.Point("new", "8", 8), next.Point("old", "7", 3)));
        var both = (await Read()).Alarms;
        Assert.Equal("1", both.Single(x => x.Workflow == "CLOSED").Policy.Revision);
        Assert.Equal("2", both.Single(x => x.Signal == "ACTIVE").Policy.Revision);
        Assert.Equal("1", (await service.HistoryAsync(f.Stream)).Items.Single(x => x.EventId == "old").Policy.Revision);
        Assert.Equal(saved, await service.ResultAsync(f.Stream, ack.OperationId));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1043_Lost_commit_retry_final_authority_and_no_orphans()
    {
        var lost = new CommitFault();
        var abort = new TelemetryAbort();
        await using var h = await Seed(lost, abort);
        var f = await SimulatedSource(h);
        var command = f.Batch(f.Point("alarm", "9"));
        abort.State = "40001";
        lost.Armed = true;
        Assert.Equal("TELEMETRY_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => f.Owner.IngestAsync(command))).Message);
        Assert.Equal(1, abort.Aborts);
        var original = await f.Owner.BatchResultAsync(f.Stream, command.OperationId);
        Assert.Equal(original.Items, (await f.Owner.IngestAsync(command)).Items);
        var checks = 0;
        var gate = new TelemetryOwnerV1(h.Db, ScopeFence(h), _ => Task.FromResult(h.User),
            _ => Task.FromResult(++checks == 1 ? f.Adapter : f.Adapter with { CanSubmit = false }));
        var rejected = f.Batch(f.Point("r1", "4", 1), f.Point("r2", "4", 2));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gate.IngestAsync(rejected));
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => f.Owner.BatchResultAsync(f.Stream, rejected.OperationId))).Status);
        Assert.Equal(1, (await f.Owner.HistoryAsync(f.Stream)).Total);
        var active = Assert.Single(Assert.Single(await f.Owner.SensorsAsync("REAL")).Alarms);
        var ack = new TelemetryDecisionV1(Guid.NewGuid(), f.Stream, active.AlarmId, "ACK", active.Tag, "隔离模拟");
        abort.State = "40P01";
        lost.Armed = true;
        Assert.Equal("TELEMETRY_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => f.Owner.DecideAsync(ack))).Message);
        Assert.Equal(2, abort.Aborts);
        var saved = await f.Owner.ResultAsync(f.Stream, ack.OperationId);
        await h.Db.Sys_RoleActions.Where(x => x.ActionCode == "ack").ExecuteDeleteAsync();
        Assert.Equal(saved, await f.Owner.DecideAsync(ack));
        Assert.False(Assert.Single(await f.Owner.SensorsAsync("REAL")).CanAck);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => f.Owner.DecideAsync(ack with { OperationId = Guid.NewGuid() }))).Status);
        await h.Db.ClientDevices.ExecuteUpdateAsync(x => x.SetProperty(d => d.Status, "Disabled"));
        Assert.Equal("UNKNOWN", Assert.Single(await f.Owner.SensorsAsync("REAL")).Knowledge);
        Assert.Equal(original.Items, (await f.Owner.IngestAsync(command)).Items);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.IngestAsync(rejected));
        Assert.Equal(1, (await f.Owner.HistoryAsync(f.Stream)).Total);
    }

    private sealed class TelemetryAbort : DbTransactionInterceptor
    {
        internal string? State;
        internal int Aborts;
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(System.Data.Common.DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (State == null) return result;
            await using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = State == "40001"
                ? "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$"
                : "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40P01'; END $$";
            State = null;
            Aborts++;
            await command.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1043_Http_disclosure_original_and_absent_keys_are_indistinguishable()
    {
        await using var h = await Seed();
        var f = await SimulatedSource(h);
        await f.Owner.IngestAsync(f.Batch(f.Point("a", "10")));
        await using var foreign = await Seed();
        await SimulatedSource(foreign);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString() });
        var actor = await Login(host, h);
        using var unavailable = await host.Send(OperationsRequest(actor, HttpMethod.Post,
            "api/wms/specials/v1/automation/ingest/readings-batches", f.Batch(f.Point("fake", "0", 3))));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal(1, (await f.Owner.HistoryAsync(f.Stream)).Total);
        const string root = "api/wms/specials/v1/automation/sensors";
        var path = root + "/" + f.Stream.ToString("D").ToUpperInvariant();
        async Task<byte[]> Hidden(string url)
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Get, url));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var absent = await Hidden(root + "/" + Guid.NewGuid() + "/readings");
        Assert.Equal(absent, await Hidden(path + "/readings?cut=" + Guid.NewGuid()));
        Assert.Equal(absent, await Hidden(path + "/operations/" + Guid.NewGuid()));
        using var view = await host.Send(OperationsRequest(actor, HttpMethod.Get, root + "?mode=REAL"));
        var sensor = Assert.Single(await NumberHttpData<TelemetrySensorV1[]>(view));
        var alarm = Assert.Single(sensor.Alarms);
        var operation = Guid.NewGuid();
        HttpRequestMessage Ack(string reason)
        {
            var request = OperationsRequest(actor, HttpMethod.Post, path + "/alarms/" + alarm.AlarmId + "/ack",
                new { operationId = operation, reason });
            request.Headers.TryAddWithoutValidation("If-Match", alarm.Tag);
            return request;
        }
        using var ok = await host.Send(Ack("已核对"));
        var receipt = await NumberHttpData<TelemetryReceiptV1>(ok);
        var result = path + "/operations/" + operation;
        using var original = await host.Send(OperationsRequest(actor, HttpMethod.Get, result));
        Assert.Equal(receipt, await NumberHttpData<TelemetryReceiptV1>(original));
        actor = await Login(host, foreign);
        Assert.Equal(absent, await Hidden(result));
        actor = await Login(host, h);
        await h.Db.WmsRoleScopes.Where(x => x.RoleId == 72).ExecuteDeleteAsync();
        Assert.Equal(absent, await Hidden(path + "/readings"));
        Assert.Equal(absent, await Hidden(result));
        using var conflict = await host.Send(Ack("异体"));
        Assert.Equal(HttpStatusCode.NotFound, conflict.StatusCode);
        Assert.Equal(absent, await conflict.Content.ReadAsByteArrayAsync());
        h.Db.WmsRoleScopes.Add(new() { RoleId = 72, WarehouseCd = "W1", AreaCd = "*" });
        await h.Db.SaveChangesAsync();
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "wms-iot", FieldName = "Value", Access = 3 });
        await h.Db.SaveChangesAsync();
        Assert.Equal(absent, await Hidden(result));
        await h.Db.Sys_RoleFieldPerms.Where(x => x.ResourceKey == "wms-iot").ExecuteDeleteAsync();
        await h.Db.Sys_RoleActions.Where(x => x.ActionCode == "read").ExecuteDeleteAsync();
        Assert.Equal(absent, await Hidden(result));
        Assert.Equal(absent, await Hidden(path + "/readings"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1043_Cut_before_commit_and_savepoint_cannot_publish_staged_sources()
    {
        await using var h = await Seed();
        var f = await SimulatedSource(h);
        await f.Owner.IngestAsync(f.Batch(f.Point("first", "7")));
        var cut = (await f.Owner.HistoryAsync(f.Stream)).Cut;
        await using var db = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("probe");
            await PublishTelemetry(h, f.Stream, f.Profile with { Revision = "2", Connected = false });
            var store = new TelemetryStoreV1(h.Db, ScopeEnvironment);
            Assert.Single(await store.Profiles(f.Stream, default));
            await tx.RollbackToSavepointAsync("probe");
            Assert.Single(await store.Profiles(f.Stream, default));
            await PublishTelemetry(h, f.Stream, f.Profile with { Revision = "2", Connected = false });
            await tx.ReleaseSavepointAsync("probe");
            Assert.Single(await store.Profiles(f.Stream, default));
            Assert.Single(await new TelemetryStoreV1(db, ScopeEnvironment).Profiles(f.Stream, default));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.BatchResultAsync(f.Stream, Guid.NewGuid()));
            await tx.RollbackAsync();
        }
        await TelemetryOwner(h with { Db = db }, f.Adapter).IngestAsync(f.Batch(f.Point("second", "0", -1)));
        Assert.Single((await f.Owner.HistoryAsync(f.Stream, cut)).Items);
        Assert.Equal(2, (await f.Owner.HistoryAsync(f.Stream)).Total);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1043_Concurrent_event_strong_tag_and_session_order()
    {
        var probe = new CommandHook();
        await using var h = await Seed(probe);
        var f = await SimulatedSource(h);
        var g = await SimulatedSource(h, "SIMULATION", false);
        var locks = 0;
        probe.Before = cmd =>
        {
            if (cmd.CommandText.Contains("cp6_scope_authorization_v1.fences") && cmd.CommandText.Contains("FOR UPDATE")) locks++;
            return Task.CompletedTask;
        };
        await using var db = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        var peer = TelemetryOwner(h with { Db = db }, f.Adapter);
        var point = f.Point("one", "9", sequence: "3");
        var saved = await Task.WhenAll(f.Owner.IngestAsync(f.Batch(point)), peer.IngestAsync(f.Batch(point)));
        Assert.Equal(1, locks);
        Assert.Equal(saved[0].Items.Single().ReadingId, saved[1].Items.Single().ReadingId);
        await g.Owner.IngestAsync(g.Batch(g.Point("one", "9")));
        var a = Assert.Single(Assert.Single(await f.Owner.SensorsAsync("REAL")).Alarms);
        var b = Assert.Single(Assert.Single(await f.Owner.SensorsAsync("SIMULATION")).Alarms);
        Assert.Equal(a.Revision, b.Revision);
        var ack = new TelemetryDecisionV1(Guid.NewGuid(), f.Stream, a.AlarmId, "ACK", b.Tag, "隔离测试");
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.DecideAsync(ack))).Status);
        var batch = await f.Owner.IngestAsync(f.Batch(f.Point("earlier", "3", sequence: "2"),
            f.Point("tie", "4", sequence: "3"), f.Point("later", "8", sequence: "4")));
        Assert.True(batch.Items[0].Late);
        Assert.Equal("SUSPECT", batch.Items[1].Quality);
        var view = Assert.Single(await f.Owner.SensorsAsync("REAL"));
        Assert.Equal("8", view.LastValue);
        Assert.Equal("ACTIVE", Assert.Single(view.Alarms).Signal);
        await PublishTelemetry(h, f.Stream, f.Profile with { Revision = "2", Enabled = false, From = f.At.AddSeconds(2) });
        var history = await f.Owner.IngestAsync(f.Batch(f.Point("archived", "8", 1)));
        Assert.True(Assert.Single(history.Items).Late);
        Assert.Equal("UNKNOWN", Assert.Single(await f.Owner.SensorsAsync("REAL")).Knowledge);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1043_Enabled_revision_archives_first_late_reading_only_at_original_time()
    {
        await using var h = await Seed();
        var first = await SimulatedSource(h, "SIMULATION");
        var owner = first.Owner;
        var stream = first.Stream;
        var clock = new TelemetryStoreV1(h.Db, ScopeEnvironment);
        var a = first.Point("A", "7.0000", -120);
        var change = a.ReadAt.AddMinutes(1);
        var second = first.Profile with
        {
            Revision = "2", From = change,
            Policy = first.Profile.Policy with { Revision = "2", EffectiveFrom = change, High = "6" }
        };
        await PublishTelemetry(h, stream, second);
        var next = first with { Profile = second };
        await owner.IngestAsync(next.Batch(next.Point("B", "8.1", sequence: "2")));
        var before = Assert.Single(await owner.SensorsAsync("SIMULATION"));
        var alarm = Assert.Single(before.Alarms);
        Assert.Equal("ACTIVE", alarm.Signal);
        Assert.Equal(second.Policy, alarm.Policy);
        var page = await owner.HistoryAsync(stream);
        var b = Assert.Single(page.Items);
        Assert.Equal("B", b.EventId);
        Assert.Equal(b.ReadingId, page.Cut);

        // 旧版的名义有效期仍有重叠，切换时刻起只能使用新版。
        var start = await clock.Now(default);
        var result = await owner.IngestAsync(first.Batch(a,
            a with { EventId = "early", ReadAt = first.Profile.From.AddTicks(-10) },
            a with { EventId = "at-change", ReadAt = change }));
        var end = await clock.Now(default);
        Assert.Equal(new[] { "ACCEPTED", "BINDING_MISMATCH", "BINDING_MISMATCH" }, result.Items.Select(x => x.State));
        var duplicate = Assert.Single((await owner.IngestAsync(first.Batch(a))).Items);
        Assert.Equal("DUPLICATE", duplicate.State);
        Assert.Equal(result.Items[0].ReadingId, duplicate.ReadingId);
        var history = await owner.HistoryAsync(stream);
        Assert.Equal(2, history.Total);
        var old = Assert.Single(history.Items, r => r.EventId == a.EventId);
        Assert.Equal(duplicate.ReadingId, old.ReadingId);
        Assert.True(old.Late);
        Assert.Equal("VALID", old.Quality);
        Assert.False(old.Violation);
        Assert.Equal("SIMULATION", old.Mode);
        Assert.Equal(first.Profile.Revision, old.BindingRevision);
        Assert.Equal(first.Profile.Policy, old.Policy);
        Assert.Equal((a.Session, a.Sequence, a.ReadAt, a.Value, a.Unit),
            (old.Session, old.Sequence, old.ReadAt, old.Value, old.Unit));
        Assert.InRange(old.ReceivedAt, start, end);
        Assert.Equal(b, Assert.Single((await owner.HistoryAsync(stream, page.Cut)).Items));
        var after = Assert.Single(await owner.SensorsAsync("SIMULATION"));
        Assert.Equal(b, after.Current);
        Assert.Equal(alarm, Assert.Single(after.Alarms));
        Assert.Empty(await owner.SensorsAsync("REAL"));

        await PublishTelemetry(h, stream, second with { Revision = "3", From = first.At.AddSeconds(1) });
        var superseded = await owner.IngestAsync(first.Batch(first.Point("during-second", "7")));
        Assert.Equal("BINDING_MISMATCH", Assert.Single(superseded.Items).State);
        Assert.Equal(2, (await owner.HistoryAsync(stream)).Total);
    }
}
