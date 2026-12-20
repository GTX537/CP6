using CP6.Core.EFDbContext;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.WebApi.Services;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.WebApi.BackgroundServices;

internal sealed class AssetApprovalTransportsV1(IConfiguration config, CrmOidcOptions oidc,
    ApprovalIntakeRegistryV2 intake, ApprovalFactReceiverRegistryV2 receiver, IHostEnvironment host) : IDisposable
{
    internal ToolApprovalDeliveryTransportV1 Submission { get; } = new(new(
        config.GetSection("AssetApprovalSubmissionDelivery").Get<ToolApprovalDeliveryOptionsV1>() ?? new(), oidc, intake, host.IsDevelopment()));
    internal ApprovalDecisionDeliveryTransportV2 Decision { get; } = new(new(
        config.GetSection("AssetApprovalDecisionDelivery").Get<ApprovalDecisionDeliveryOptionsV2>() ?? new(), oidc, receiver, host.IsDevelopment(), AssetOwner));
    internal ToolApplicationDeliveryTransportV2 Receipt { get; } = new(
        config.GetSection("AssetApprovalReceiptDelivery").Get<ToolApprovalDeliveryOptionsV1>() ?? new(), oidc, intake, host.IsDevelopment());
    internal ApprovalReceiptChainTransportV2 Recovery { get; } = new(new ApprovalDecisionDeliveryTransportV2(new(
        config.GetSection("AssetApprovalReceiptRecovery").Get<ApprovalDecisionDeliveryOptionsV2>() ?? new(), oidc, receiver, host.IsDevelopment(), AssetOwner)));
    internal ToolWithdrawalTransportV1 Withdrawal { get; } = new(
        config.GetSection("AssetApprovalWithdrawalDelivery").Get<ToolApprovalDeliveryOptionsV1>() ?? new(), oidc, intake, host.IsDevelopment());

    public void Dispose()
    {
        Submission.Dispose();
        Decision.Dispose();
        Receipt.Dispose();
        Recovery.Dispose();
        Withdrawal.Dispose();
    }
}

internal sealed class AssetApprovalWorkerV1(IServiceScopeFactory scopes, AssetApprovalTransportsV1 transports,
    ILogger<AssetApprovalWorkerV1> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var interval = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await interval.WaitForNextTickAsync(ct))
        {
            try { await TenantScopeRunner.ForEachTenantAsync(scopes, RunTenant, logger, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "资产审批投递无法枚举租户"); }
        }
    }

    private async Task RunTenant(IServiceProvider services, Guid tenant, CancellationToken ct)
    {
        var db = services.GetRequiredService<CP6Context>();
        var scope = services.GetRequiredService<ScopeAuthorizationFenceV1>();
        await new ToolApprovalDeliveryV1(db, scope, transports.Submission, AssetOwner, AssetCategoryKind).RunAsync(tenant, ct);
        await new ToolApprovalDeliveryV1(db, scope, transports.Submission, AssetOwner, AssetCardKind).RunAsync(tenant, ct);
        await new ToolWithdrawalDeliveryV1(db, scope, transports.Withdrawal, AssetOwner).RunAsync(tenant, ct);
        await new ApprovalDecisionDeliveryV2(db, scope, transports.Decision, AssetOwner).RunAsync(tenant, ct);
        await new ToolApplicationDeliveryV2(db, scope, transports.Receipt, AssetOwner).RunAsync(tenant, ct);
        await new ApprovalReceiptRecoveryV2(db, scope, transports.Recovery, AssetOwner).RunAsync(tenant, ct);
    }
}
