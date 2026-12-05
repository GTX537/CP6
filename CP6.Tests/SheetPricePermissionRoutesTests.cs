using System.Reflection;
using CP6.Core.Auth;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CP6.Tests;

public sealed class SheetPricePermissionRoutesTests
{
    private static readonly HashSet<(string Verb, string Route)> Routes =
    [
        ("POST", "~/api/main/v1/sheet-prices/batches"),
        ("POST", "~/api/main/v1/sheet-prices/query"),
        ("POST", "~/api/main/v1/sheet-prices/{priceId:guid}/control")
    ];

    private static (string Verb, string Route)[] HttpRoutes(MethodInfo method) => method.GetCustomAttributes<HttpMethodAttribute>()
        .SelectMany(route => route.HttpMethods.Select(verb => (verb, route.Template ?? ""))).ToArray();

    // 通用单动作扫描把这三个精确入口交给本组。实际 Owner 按新效果与原回执分别核权。
    internal static bool IsRegistered(MethodInfo method) => method.DeclaringType == typeof(SheetUnitPriceController) &&
        HttpRoutes(method) is [var route] && Routes.Contains(route);

    [Fact]
    public void WP0405_publication_and_query_routes_are_exact_and_require_authenticated_owner_decisions()
    {
        var controller = typeof(SheetUnitPriceController);
        Assert.NotEmpty(controller.GetCustomAttributes<AuthorizeAttribute>());
        Assert.Empty(controller.GetCustomAttributes<AllowAnonymousAttribute>());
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
