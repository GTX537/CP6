using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Fin;

namespace CP6.Tests.Fin;

public sealed class CreditPolicyPermissionAttributeTests
{
    [Fact]
    public void WP1105_credit_policy_and_original_use_are_registered_by_route_and_verb()
    {
        var owner = OwnerPermissionRoutes.CheckedMethods([typeof(CreditControlController)], OwnerPermissionRoutes.FinCreditOwner);
        var endpoints = PermissionHttpEndpoints.HttpEndpoints(typeof(CreditControlController));
        var versions = endpoints.Where(endpoint => endpoint.Identity.Template.StartsWith("/api/fin/credit/v1/", StringComparison.Ordinal)).ToArray();
        Assert.True(owner.SetEquals(versions.Select(endpoint => endpoint.Method)));
        Assert.All(versions, endpoint => Assert.NotEmpty(endpoint.Method.GetCustomAttributes(typeof(OrderOwnerResultAttribute), false)));
        var compatibility = Assert.Single(endpoints.Where(endpoint => endpoint.Identity.Template == "/api/fin/ar/credit/check"));
        Assert.Equal("GET", compatibility.Identity.Verb);
        Assert.True(compatibility.RequiresAuthorization);
    }
}
