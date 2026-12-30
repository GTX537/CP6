using System.Threading.Channels;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CP6.Core.Services.Pur;

internal readonly record struct GrResumeWakeV1(Guid Tenant, Guid Receipt);

// 提示只缩短延迟。进程停止或队列满时，已提交的收件和更正事件仍由下一轮扫描发现。
internal sealed class GrResumeSignalsV1(IOptions<GrResumeOptionsV1> options)
{
    private readonly Channel<GrResumeWakeV1> queue = Channel.CreateBounded<GrResumeWakeV1>(
        new BoundedChannelOptions(128) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });

    internal void Notify(Guid tenant, Guid receipt)
    {
        if (options.Value.Enabled) queue.Writer.TryWrite(new(tenant, receipt));
    }

    internal ValueTask<GrResumeWakeV1> NextAsync(CancellationToken ct) => queue.Reader.ReadAsync(ct);
}

internal sealed class GoodsReceiptResumeWorkerV1(IServiceScopeFactory scopes, IOptions<GrResumeOptionsV1> options,
    GrResumeSignalsV1 signals, TimeProvider clock, ILogger<GoodsReceiptResumeWorkerV1> log) : BackgroundService
{
    private const int BatchSize = 16;
    private readonly Dictionary<GrResumeTargetV1, Guid?> cursors = [];
    private readonly record struct Retry(int Failures, DateTimeOffset Due, long Events, GrResumeLeaseV1? Lease);
    private readonly Dictionary<(GrResumeTargetV1 Target, Guid? Receipt), Retry> retries = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            log.LogInformation("收货自动续办未启用");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        await ScanAsync(null, stoppingToken);
        var tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
        var wake = signals.NextAsync(stoppingToken).AsTask();
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.WhenAny(tick, wake);
            if (tick.IsCompleted)
            {
                if (!await tick) return;
                await ScanAsync(null, stoppingToken, "周期");
                tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
            }
            else
            {
                await ScanAsync(await wake, stoppingToken, "唤醒");
                wake = signals.NextAsync(stoppingToken).AsTask();
            }
        }
    }

    internal async Task ScanAsync(GrResumeWakeV1? wake, CancellationToken ct, string trigger = "启动")
    {
        if (!options.Value.Enabled) return;
        var targets = options.Value.Targets;
        if (targets.Length == 0) log.LogWarning("收货自动续办未配置服务身份，已跳过");
        foreach (var target in targets.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            if (target is not { Valid: true })
            {
                log.LogWarning("收货自动续办身份或范围配置不完整，已跳过");
                continue;
            }
            if (wake.HasValue && target.TenantId != wake.Value.Tenant) continue;
            if (Backoff(target, null)) continue;
            GrResumeCandidateV1[] ids;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var (owner, identity) = Open(scope.ServiceProvider, target, null);
                ids = await owner.CandidatesAsync(identity, target, wake == null ? cursors.GetValueOrDefault(target) : null,
                    wake?.Receipt, BatchSize, ct);
                if (wake == null) cursors[target] = ids.Length == BatchSize ? ids[^1].Id : null;
                retries.Remove((target, null));
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                Failed(target, null, error);
                continue;
            }

            foreach (var (id, events) in ids)
            {
                ct.ThrowIfCancellationRequested();
                var last = retries.GetValueOrDefault((target, id));
                if (last.Events != events) retries.Remove((target, id));
                if (Backoff(target, id)) continue;
                GoodsReceiptAcceptanceV1? active = null;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var (owner, identity) = Open(scope.ServiceProvider, target, id);
                    active = owner;
                    var result = await owner.ResumeBoundAsync(identity, id, last.Events == events ? last.Lease : null, ct);
                    if (result.Commercial == "UNIT_NOT_EXACT")
                    {
                        Remember(target, id, new(0, DateTimeOffset.MaxValue, events, null));
                        log.LogWarning("收货单 {Receipt} 单位换算不精确，等待范围或检验决定变化", id);
                        continue;
                    }
                    if (result.Commercial == "CONFLICT")
                    {
                        Failed(target, id, new OrderPriceCorrectionException("GR_ACCEPTANCE_CONFLICT", 409), events);
                        continue;
                    }
                    retries.Remove((target, id));
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    Failed(target, id, error, events, active?.ResumeLease);
                }
            }
        }
        log.LogInformation("收货自动续办{Trigger}批次结束", trigger);
    }

    private static (GoodsReceiptAcceptanceV1 Owner, GrResumeIdentityV1 Identity) Open(IServiceProvider services,
        GrResumeTargetV1 target, Guid? receipt)
    {
        if (services.GetService<IHttpContextAccessor>()?.HttpContext != null)
            throw new CurrentPermissionUnavailableException();
        services.GetRequiredService<ITenantContext>().CurrentTenantId = target.TenantId;
        var identity = services.GetRequiredService<GrResumeIdentityV1>();
        identity.Bind(services.GetRequiredService<CP6Context>(), target, receipt);
        return (services.GetRequiredService<GoodsReceiptAcceptanceV1>(), identity);
    }

    private bool Backoff(GrResumeTargetV1 target, Guid? receipt)
    {
        if (!retries.TryGetValue((target, receipt), out var retry) || retry.Due <= clock.GetUtcNow()) return false;
        log.LogInformation("收货自动续办仍在退避期，已跳过");
        return true;
    }

    private void Remember(GrResumeTargetV1 target, Guid? receipt, Retry retry)
    {
        var key = (target, receipt);
        if (retries.Count >= 4096 && !retries.ContainsKey(key))
            retries.Remove(retries.MinBy(pair => pair.Value.Due).Key);
        retries[key] = retry;
    }

    private void Failed(GrResumeTargetV1 target, Guid? receipt, Exception error, long events = 0, GrResumeLeaseV1? lease = null)
    {
        var count = Math.Min(retries.GetValueOrDefault((target, receipt)).Failures + 1, 9);
        var delay = TimeSpan.FromSeconds(Math.Min(3600, 15 << (count - 1)));
        if (error is OrderPriceCorrectionException { Message: "GR_LEASE_STALE" }) lease = null;
        Remember(target, receipt, new(count, clock.GetUtcNow() + delay, events, lease));
        // 不记录原始异常、主体、租户、法人或信封。
        var reason = error switch
        {
            CurrentPermissionUnavailableException or OrderPriceCorrectionException { Status: 401 or 403 or 404 } =>
                "服务身份、权限或原件不可用",
            ScopeAuthorizationExceptionV1 => "环境或范围不可用",
            OrderPriceCorrectionException { Message: "GR_LEASE_STALE" } => "租约已失效",
            OrderPriceCorrectionException { Message: "GR_OUTCOME_UNKNOWN" } => "原编号结果未明",
            OrderPriceCorrectionException { Status: 409 or 412 } => "原件冲突或范围已推进",
            NpgsqlException => "数据库访问失败",
            _ => "处理异常"
        };
        log.LogWarning("收货自动续办{Stage}，收货单 {Receipt}，{Reason}，{Delay} 秒后重试",
            receipt == null ? "扫描失败" : "单条失败", receipt, reason, delay.TotalSeconds);
    }
}
