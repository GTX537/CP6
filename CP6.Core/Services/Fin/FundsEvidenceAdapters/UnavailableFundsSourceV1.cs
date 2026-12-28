using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CP6.Core.Services.Fin.FundsEvidenceAdapters;

/// <summary>真实来源接入前，生产既不接受其他实现，也不从配置、请求或缓存取得资金原件。</summary>
internal sealed class UnavailableFundsSourceV1 : IFundsSourceV1
{
    public Task<FundsObservationV1?> ReadAsync(FundsLocatorV1 locator, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<FundsObservationV1?>(null);
    }

    internal static void Register(IServiceCollection services)
    {
        services.AddScoped<FundsEvidenceReadGateV1>();
        services.AddSingleton<IFundsSourceV1, UnavailableFundsSourceV1>();
        services.AddHostedService<CheckRegistration>();
        services.AddScoped(sp => new BankFundsVerificationV1(sp.GetRequiredService<FundsEvidenceReadGateV1>(), RequireSource(sp)));
    }

    private static UnavailableFundsSourceV1 RequireSource(IServiceProvider provider)
        => provider.GetServices<IFundsSourceV1>().ToArray() is [UnavailableFundsSourceV1 source]
            ? source : throw new InvalidOperationException("生产资金来源登记不合法。");

    private sealed class CheckRegistration(IServiceScopeFactory scopes) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            using var scope = scopes.CreateScope();
            RequireSource(scope.ServiceProvider);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
