using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using HttpIdentity = (string Verb, string Template);

namespace CP6.Tests;

internal static class PermissionHttpEndpoints
{
    private static IEnumerable<string> Verbs(MethodInfo method) => method.GetCustomAttributes()
        .OfType<IActionHttpMethodProvider>().SelectMany(provider => provider.HttpMethods);

    internal static bool IsMutating(MethodInfo method) =>
        Verbs(method).Any(verb => verb.ToUpperInvariant() is "POST" or "PUT" or "PATCH" or "DELETE");

    internal static bool IsGet(MethodInfo method) => Verbs(method).Contains("GET", StringComparer.OrdinalIgnoreCase);

    internal sealed record HttpEndpoint(MethodInfo Method, HttpIdentity Identity, bool AllowsAnonymous, bool InApiExplorer, bool RequiresAuthorization);

    private sealed class OnlyControllers(Type[] controllers) : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            foreach (var controller in controllers) feature.Controllers.Add(controller.GetTypeInfo());
        }
    }

    internal static HttpEndpoint[] HttpEndpoints(params Type[] controllers)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddControllers().ConfigureApplicationPartManager(manager =>
        {
            manager.ApplicationParts.Clear();
            manager.FeatureProviders.Add(new OnlyControllers(controllers));
        });
        using var provider = services.BuildServiceProvider();
        var visibleActions = provider.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items
            .SelectMany(group => group.Items)
            .Select(description => description.ActionDescriptor.Id)
            .ToHashSet(StringComparer.Ordinal);
        var actions = provider.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items;

        // 由 MVC 合并控制器与动作路由、展开令牌，并为同一方法的每个 HTTP 选择器生成动作描述。
        return actions.OfType<ControllerActionDescriptor>().SelectMany(action =>
        {
            var template = "/" + (action.AttributeRouteInfo?.Template ?? "<未声明属性路由>");
            var verbs = action.ActionConstraints?.OfType<HttpMethodActionConstraint>()
                .SelectMany(constraint => constraint.HttpMethods).Distinct(StringComparer.OrdinalIgnoreCase) ?? [];
            var anonymous = action.EndpointMetadata.OfType<IAllowAnonymous>().Any();
            return verbs.DefaultIfEmpty("*").Select(verb =>
                new HttpEndpoint(action.MethodInfo, (verb.ToUpperInvariant(), template), anonymous, visibleActions.Contains(action.Id),
                    action.EndpointMetadata.OfType<IAuthorizeData>().Any()));
        }).ToArray();
    }

    internal static void AssertHttpEndpoints(HashSet<HttpIdentity> expected, IEnumerable<HttpIdentity> identities)
    {
        var actual = identities.ToArray();
        Assert.True(expected.SetEquals(actual),
            $"缺少端点 {string.Join(", ", expected.Except(actual))}。未登记端点 {string.Join(", ", actual.Except(expected))}。");
        Assert.Equal(expected.Count, actual.Length);
    }
}
