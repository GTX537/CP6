using CP6.WebApi.Controllers.Fin;
using CP6.WebApi.Controllers.Internal;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CP6.Tests.Fin;

public sealed class GlJournalPermissionAttributeTests
{
    [Fact]
    public void WP1115_native_approval_uses_registered_tenant_bound_service_routes()
    {
        var service = PermissionHttpEndpoints.HttpEndpoints(typeof(GlApprovalFactControllerV1)).ToArray();
        PermissionHttpEndpoints.AssertHttpEndpoints(OwnerPermissionRoutes.FinGlApprovalService, service.Select(endpoint => endpoint.Identity));
        Assert.All(service, endpoint => Assert.True(endpoint.AllowsAnonymous));
    }

    [Fact]
    public void WP1114_professional_and_source_routes_use_current_owner_guards()
    {
        Type[] controllers = [typeof(GlJournalControllerV1)];
        var registered = OwnerPermissionRoutes.CheckedMethods(controllers, OwnerPermissionRoutes.FinGlOwner);
        var actions = controllers.SelectMany(type => type.GetMethods())
            .Where(method => method.GetCustomAttributes(typeof(HttpMethodAttribute), false).Length > 0);
        Assert.True(registered.ToHashSet().SetEquals(actions));
        Assert.NotEmpty(typeof(GlJournalControllerV1).GetCustomAttributes(typeof(AuthorizeAttribute), false));

        var service = PermissionHttpEndpoints.HttpEndpoints(typeof(GlSourceIntakeControllerV1)).ToArray();
        PermissionHttpEndpoints.AssertHttpEndpoints(OwnerPermissionRoutes.FinGlServiceOwner, service.Select(endpoint => endpoint.Identity));
        Assert.All(service, endpoint => Assert.True(endpoint.AllowsAnonymous));
    }
}
