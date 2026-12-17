using System.Reflection;
using CP6.Core.Auth;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CP6.Tests;

public sealed class EstimateDraftPermissionRoutesTests
{
    private static readonly HashSet<(string Verb, string Route)> Routes =
    [
        ("POST", "~/api/main/v2/estimates"),
        ("POST", "~/api/main/v2/estimates/query"),
        ("GET", "~/api/main/v2/estimates/{id:guid}/edit"),
        ("POST", "~/api/main/v2/estimates/{id:guid}/calculations"),
        ("POST", "~/api/main/v2/estimates/{id:guid}/seal-preview"),
        ("POST", "~/api/main/v2/estimates/{id:guid}/versions"),
        ("POST", "~/api/main/v2/estimates/{id:guid}/versions/query"),
        ("GET", "~/api/main/v2/estimates/{id:guid}/versions/{versionNo:long}"),
        ("POST", "~/api/main/v2/estimates/{id:guid}/versions/{versionNo:long}/control"),
        ("GET", "~/api/main/v2/estimates/{id:guid}/calculations/{runId:guid}"),
        ("PUT", "~/api/main/v2/estimates/{id:guid}/draft"),
        ("POST", "~/api/main/v2/estimates/{id:guid}/lookups"),
        ("POST", "~/api/main/v2/estimates/{id:guid}/bindings"),
        ("POST", "~/api/main/v2/estimates/{id:guid}/assumptions"),
        ("POST", "~/api/main/v2/estimates/{id:guid}/copy"),
        ("GET", "~/api/main/v2/estimates/commands/{key:guid}")
    ];

    private static (string Verb, string Route)[] HttpRoutes(MethodInfo method) => method.GetCustomAttributes<HttpMethodAttribute>()
        .SelectMany(route => route.HttpMethods.Select(verb => (verb, route.Template ?? ""))).ToArray();

    internal static bool IsRegistered(MethodInfo method) => method.DeclaringType == typeof(EstimateCalcController) &&
        HttpRoutes(method) is [var route] && Routes.Contains(route);

    [Fact]
    public void EstimateDraft_routes_require_the_authenticated_estimate_owner()
    {
        var controller = typeof(EstimateCalcController);
        Assert.NotEmpty(controller.GetCustomAttributes<AuthorizeAttribute>());
        var registered = controller.GetMethods().Where(IsRegistered).ToArray();
        Assert.Equal(Routes.Order(), registered.SelectMany(HttpRoutes).Order());
        Assert.All(registered, method =>
        {
            Assert.Empty(method.GetCustomAttributes<AllowAnonymousAttribute>());
            Assert.Empty(method.GetCustomAttributes<RequirePermissionAttribute>());
            Assert.Single(method.GetCustomAttributes<OrderOwnerResultAttribute>());
        });
    }
}
