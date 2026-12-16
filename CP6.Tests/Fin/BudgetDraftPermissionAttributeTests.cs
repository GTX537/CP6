using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Fin;
using CP6.WebApi.Controllers.Internal;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CP6.Tests.Fin;

public sealed class BudgetDraftPermissionAttributeTests
{
    [Fact]
    public void WP1113_budget_approval_service_routes_are_bound_by_verb_and_template()
    {
        var service = PermissionHttpEndpoints.HttpEndpoints(typeof(BudgetApprovalFactControllerV1)).ToArray();
        PermissionHttpEndpoints.AssertHttpEndpoints(OwnerPermissionRoutes.FinBudgetApprovalService, service.Select(endpoint => endpoint.Identity));
        Assert.All(service, endpoint => Assert.True(endpoint.AllowsAnonymous));
    }

    [Fact]
    public void WP1112_budget_routes_are_registered_by_verb_and_template()
    {
        Type[] controllers = [typeof(BudgetDraftControllerV1)];
        var registered = OwnerPermissionRoutes.CheckedMethods(controllers, OwnerPermissionRoutes.FinBudgetDraftOwner);
        var actions = controllers.SelectMany(type => type.GetMethods())
            .Where(method => method.GetCustomAttributes(typeof(HttpMethodAttribute), false).Length > 0);
        Assert.True(registered.ToHashSet().SetEquals(actions));
        Assert.NotEmpty(typeof(BudgetDraftControllerV1).GetCustomAttributes(typeof(AuthorizeAttribute), false));
    }

    [Fact]
    public void WP1112_actual_report_routes_keep_the_owner_disclosure_filter()
    {
        Type[] controllers = [typeof(BudgetDraftControllerV1)];
        var actualRoutes = OwnerPermissionRoutes.CheckedMethods(controllers, OwnerPermissionRoutes.FinBudgetActualReportOwner);
        Assert.Equal(4, actualRoutes.Count);
        Assert.NotEmpty(controllers[0].GetCustomAttributes(typeof(OrderOwnerResultAttribute), false));
    }

    [Fact]
    public void WP1112_confirm_accepts_only_original_preview_and_expected_head()
    {
        var key = Guid.NewGuid();
        var preview = Guid.NewGuid();
        var rv = BudgetDraftRulesV1.Rv(Guid.NewGuid(), 1);
        using var valid = JsonDocument.Parse($$"""
            {"commandId":"{{key.ToString("D").ToUpperInvariant()}}","previewId":"{{preview:D}}","expectedRv":"{{rv}}"}
            """);
        var parsed = BudgetDraftControllerV1.Parse<BudgetImportConfirmV1>(valid.RootElement);
        Assert.Equal(key, parsed.CommandId);
        Assert.Equal(preview, parsed.PreviewId);
        Assert.Equal(rv, parsed.ExpectedRv);
        foreach (var expression in new[] { "null", "1", "\"" + rv + "\",\"rows\":[]" })
        {
            using var arbitrary = JsonDocument.Parse($$"""
                {"commandId":"{{key:D}}","previewId":"{{preview:D}}","expectedRv":{{expression}}}
                """);
            var error = Assert.Throws<OrderPriceCorrectionException>(() =>
                BudgetDraftControllerV1.Parse<BudgetImportConfirmV1>(arbitrary.RootElement));
            Assert.Equal(400, error.Status);
        }
    }
}
