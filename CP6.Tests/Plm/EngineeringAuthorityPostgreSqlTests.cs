using System.Data.Common;
using System.Diagnostics;
using Xunit.Abstractions;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact(Timeout = 30_000)]
    public async Task Bug1420_equivalent_observations_share_final_authority_but_keep_each_object_check()
    {
        var trace = new EngineeringAuthorityTrace();
        await using var h = await Seed(trace);
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        await EngineeringAction(h, OperationsOwnerV1.FileContent, "query");
        var owner = PolicyAuthority(h);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var checks = 0;
            await owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (root, ct) =>
            {
                for (var i = 0; i < 2; i++)
                    await root.EngineeringObservation(async (observation, token) =>
                    {
                        var file = await observation.SourceAsync(OperationsOwnerV1.FileContent, token);
                        file.AtCommit(_ => { checks++; return Task.CompletedTask; });
                        return file.ActorId;
                    }, ct);
                root.AtCommit(_ => { trace.Begin(); return Task.CompletedTask; });
                return root.ActorId;
            }, deadline.Token);
            Assert.Equal(2, checks);
            trace.Report(output, "平台终检");
            Assert.Equal((1, 1), (trace.Count(OperationsOwnerV1.Mes), trace.Count(OperationsOwnerV1.FileContent)));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Bug1420_late_observation_keeps_distinct_actions_and_discards_failed_subtree()
    {
        var trace = new EngineeringAuthorityTrace();
        await using var h = await Seed(trace);
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        foreach (var action in new[] { "query", "edit", "add" })
            await EngineeringAction(h, OperationsOwnerV1.FileContent, action);

        var checks = 0;
        string[] actions = [];
        await PolicyAuthority(h).ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (root, ct) =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => root.EngineeringObservation<bool>(async (failed, t) =>
            {
                var unused = await failed.ActionAsync(OperationsOwnerV1.FileContent, "add", t);
                unused.AtCommit(_ => throw new InvalidOperationException("失败的观察不应参加终检"));
                throw new InvalidOperationException("模拟来源不可用");
            }, ct));
            await root.EngineeringObservation(async (a, t) =>
            {
                await a.SourceAsync(OperationsOwnerV1.FileContent, t);
                a.AtCommit(token => a.EngineeringFinalObservation(async (late, inner) =>
                {
                    var edit = await late.ActionAsync(OperationsOwnerV1.FileContent, "edit", inner);
                    edit.AtCommit(_ => { checks++; return Task.CompletedTask; });
                    return edit.ActorId;
                }, token));
                return a.ActorId;
            }, ct);
            await root.SourceAsync(OperationsOwnerV1.FileContent, ct);
            root.AtCommit(_ =>
            {
                actions = root.Authorities.Where(x => x.Resource == OperationsOwnerV1.FileContent)
                    .Select(x => x.Action).Distinct().Order().ToArray();
                trace.Begin();
                return Task.CompletedTask;
            });
            return root.ActorId;
        });
        Assert.Equal(1, checks);
        trace.Report(output, "跨动作终检");
        Assert.Equal(["edit", "query"], actions);
        Assert.Equal((1, 2), (trace.Count(OperationsOwnerV1.Mes), trace.Count(OperationsOwnerV1.FileContent)));
    }

    [CurrentPermissionPostgresFact]
    public async Task Bug1420_permission_revoked_in_last_object_check_aborts_and_rolls_back()
    {
        await using var h = await Seed();
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        await EngineeringAction(h, OperationsOwnerV1.FileContent, "query");
        var owner = PolicyAuthority(h);
        var fileMenu = h.Db.Sys_Menus.Where(x => x.MenuKey == OperationsOwnerV1.FileContent);
        var checks = 0;
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (root, ct) =>
            {
                for (var i = 0; i < 2; i++)
                    await root.EngineeringObservation(async (observation, token) =>
                    {
                        var file = await observation.SourceAsync(OperationsOwnerV1.FileContent, token);
                        file.AtCommit(async t =>
                        {
                            if (++checks == 2)
                                await fileMenu.ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false), t);
                        });
                        return file.ActorId;
                    }, ct);
                return root.ActorId;
            }));
        Assert.Equal(2, checks);
        Assert.Equal("AUTHORITY_CHANGED", error.Message);
        Assert.Null(h.Db.Database.CurrentTransaction);
        Assert.True(await fileMenu.Select(m => m.Enable).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Bug1420_different_organization_version_cannot_hide_behind_an_equivalent_read()
    {
        await using var h = await Seed();
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            PolicyAuthority(h).ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (root, ct) =>
            {
                await root.EngineeringObservation((observation, _) =>
                {
                    // 模拟另一观察带来的过期组织水位，其他条件均取本次真实授权。
                    var live = observation.Authorities.Single();
                    observation.Authorities.Add(live with { OrganizationVersion = "SIMULATED-STALE" });
                    return Task.FromResult(observation.ActorId);
                }, ct);
                return root.ActorId;
            }));
        Assert.Equal("AUTHORITY_CHANGED", error.Message);
        Assert.Null(h.Db.Database.CurrentTransaction);
    }

    [CurrentPermissionPostgresFact]
    public async Task Bug1420_failed_source_cannot_supply_permissions_to_the_next_observation()
    {
        await using var h = await Seed();
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        await EngineeringAction(h, OperationsOwnerV1.FileContent, "query");
        var menu = h.Db.Sys_Menus.Where(x => x.MenuKey == OperationsOwnerV1.FileContent);
        var reached = false;
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            PolicyAuthority(h).ExecuteAsync(OperationsOwnerV1.Mes, "query", true, (root, ct) =>
                root.ReadEngineeringSources(async (sources, t) =>
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() => sources.EngineeringObservation<bool>(async (failed, token) =>
                    {
                        await failed.SourceAsync(OperationsOwnerV1.FileContent, token);
                        throw new InvalidOperationException("模拟来源中断");
                    }, t));
                    await menu.ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false), t);
                    return await sources.EngineeringObservation(async (next, token) =>
                    {
                        var file = await next.SourceAsync(OperationsOwnerV1.FileContent, token);
                        reached = true;
                        return file.ActorId;
                    }, t);
                }, ct)));
        Assert.False(reached);
        Assert.Equal("ACTION_FORBIDDEN", error.Message);
        Assert.True(await menu.Select(m => m.Enable).SingleAsync());
    }

    [CurrentPermissionPostgresFact(Timeout = 900_000)]
    public async Task Bug1420_single_current_baseline_bounds_authority_reads_including_callbacks()
    {
        var trace = new EngineeringAuthorityTrace();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [trace]);
        var fixture = await SignedReservationSource(h, validity: TimeSpan.FromHours(4));
        await h.Db.Database.OpenConnectionAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        int first = 0, callbacks = 0;
        trace.Begin();
        var current = await PolicyAuthority(h).ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (access, ct) =>
        {
            var original = await Baselines(h, fixture.Files).Source(access, fixture.Request.Baseline, current: true, ct);
            first = trace.Report(output, "初读");
            trace.Begin();
            access.AtCommit(_ =>
            {
                callbacks = trace.Report(output, "对象回调");
                trace.Begin();
                return Task.CompletedTask;
            });
            return original;
        }, deadline.Token);
        var final = trace.Report(output, "平台终检");
        Assert.Equal(fixture.Request.Baseline, current.Reference);
        Assert.Equal("CURRENT", current.SourceStatus);
        // 同一签署夹具原有 6334 次，回调 4830 次。两者至少减半，平台按每个资源的查询动作各核一次。
        Assert.InRange(first + callbacks + final, 1, 6334 / 2);
        Assert.InRange(callbacks, 1, 4830 / 2);
        Assert.Equal(trace.Resources, final);
    }

    private sealed class EngineeringAuthorityTrace : DbCommandInterceptor
    {
        private readonly Stopwatch watch = new();
        private readonly Dictionary<string, int> reads = [];
        private int commands;
        internal int Resources => reads.Count;
        internal int Count(string resource) => reads.GetValueOrDefault(resource);
        internal void Begin()
        {
            reads.Clear();
            commands = 0;
            watch.Restart();
        }
        internal int Report(ITestOutputHelper log, string phase)
        {
            watch.Stop();
            log.WriteLine($"{phase} 授权={reads.Values.Sum()} SQL={commands} 耗时={watch.ElapsedMilliseconds}ms " +
                string.Join(" ", reads.OrderByDescending(p => p.Value).Select(p => $"{p.Key}={p.Value}")));
            return reads.Values.Sum();
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (watch.IsRunning)
            {
                commands++;
                if (command.CommandText.Contains("WITH field_subject AS MATERIALIZED", StringComparison.Ordinal))
                {
                    var resource = (string)command.Parameters["field_resource"].Value!;
                    reads[resource] = Count(resource) + 1;
                }
            }
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (watch.IsRunning) commands++;
            return ValueTask.FromResult(result);
        }
    }
}
