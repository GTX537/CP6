using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;

namespace CP6.WebApi.Services;

// 单独的服务登记。只复用现行服务认证和撤销门，不继承审批业务的任何提交资格。
internal sealed class TelemetryAuthorityV1(ApprovalIntakeRegistryV2 registry, CrmOidcOptions oidc)
{
    internal async Task Bind(HttpContext http, CancellationToken ct)
    {
        var facts = await ApprovalIntakeServiceAuthorityV2.Authenticate(http, registry, oidc, ct);
        http.RequestServices.GetRequiredService<ITenantContext>().CurrentTenantId = facts.Client.Tenant;
    }

    internal TelemetryOwnerV1 Owner(IServiceProvider services)
    {
        var db = services.GetRequiredService<CP6Context>();
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var transport = new ApprovalIntakeServiceAuthorityV2(db, accessor, registry, oidc);
        return new(db, services.GetRequiredService<ScopeAuthorizationFenceV1>(), async ct =>
        {
            var http = accessor.HttpContext ?? throw new ScopeAuthorizationExceptionV1("REAUTH_REQUIRED", 401);
            if (http.User.HasClaim(c => c.Type == "impersonator_id")) throw new ScopeAuthorizationExceptionV1("REAUTH_REQUIRED", 401);
            return await TenantAdministrationHttpV1.Session(http, services).CurrentActor(ct);
        }, async ct =>
        {
            var service = await transport.CurrentAsync(ct);
            return new TelemetryAdapterV1(service.Environment, service.Tenant, service.Principal, service.Client, service.Version,
                service.EvidenceMode == "DEMO" ? "SIMULATION" : service.EvidenceMode, service.CanSubmit);
        });
    }
}
