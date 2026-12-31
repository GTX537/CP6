using System.Reflection;
using static CP6.Tests.PermissionHttpEndpoints;
using System.Text.RegularExpressions;
using CP6.Core.Auth;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CP6.Tests;

/// <summary>
/// 扫描 ERP 控制器的变更动作，校验权限键、只读 POST 和服务内判权的 HTTP 入口。
/// 每个已登记动作的所有 MVC 路由和动词都须匹配，同时验证登录要求和权限特性。
/// </summary>
public class ErpPermissionAttributeTests
{
    /// <summary>menu 键约定：erp- 前缀 + 小写字母数字连字符。</summary>
    private static readonly Regex MenuPattern = new("^erp-[a-z0-9-]+$", RegexOptions.Compiled);

    /// <summary>ERP 已采用的写动作。独立例外另行核对权限菜单、动作和路由。</summary>
    private static readonly HashSet<string> ActionVocabulary = new()
    {
        "add", "edit", "del",          // 四基粒度写（view 未贴，不入集）
        "cancel", "correct",           // 高危键（真相源 §三：erp-order:cancel / erp-order-price-correction:correct）
        "confirm", "issue",            // 状态键：見積確定管理 / 帳票発行
        "import",                      // 状态键：シート単価 Excel 取込
        "close", "split",              // 状态键：欠品残数 关闭 / 拆分新受注
    };

    // 原有十个无副作用的 POST 按 MVC 实际 HTTP 身份登记。
    private static readonly HashSet<(string Verb, string Template)> ReadOnlyPostExemptions =
    [
        ("POST", "/api/credit-note/search"),
        ("POST", "/api/estimate-calcs/calculate"),
        ("POST", "/api/orders/lead-time"),
        ("POST", "/api/orders/calc-product-category"),
        ("POST", "/api/orders/calc-materials"),
        ("POST", "/api/otd-report/summary"),
        ("POST", "/api/otd-report/export-csv"),
        ("POST", "/api/plate-molds/label"),
        ("POST", "/api/orders/unshipped/search"),
        ("POST", "/api/orders/unshipped/export-csv"),
    ];

    private static IEnumerable<Type> ErpControllers =>
        typeof(OrderController).Assembly.GetTypes()
            .Where(t => t.Namespace == "CP6.WebApi.Controllers.Erp"
                        && typeof(ControllerBase).IsAssignableFrom(t)
                        && !t.IsAbstract)
            .OrderBy(t => t.Name);

    private static IEnumerable<MethodInfo> ActionMethods(Type t) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && !SheetPricePermissionRoutesTests.IsRegistered(m));

    private static string Key(Type c, MethodInfo m) => $"{c.Name}.{m.Name}";

    // 逐条约束新报价路由的权限，不扩大其他菜单的动作词表或只读豁免。
    private static readonly Dictionary<(string Verb, string Template), string> QuoteDocuments = new()
    {
        [("POST", "{id:guid}/versions/{versionNo:long}/issues")] = "issue",
        [("POST", "{id:guid}/versions/{versionNo:long}/issues/check")] = "command.read",
        [("POST", "{id:guid}/history/query")] = "audit.read",
        [("GET", "{id:guid}/versions/{versionNo:long}/document")] = "document.read",
        [("GET", "{id:guid}/documents/{documentId:guid}")] = "document.read",
        [("POST", "{id:guid}/documents/{documentId:guid}/download")] = "document.read"
    };

    private static readonly Dictionary<(string Verb, string Template), string> QuoteAcceptance = new()
    {
        [("POST", "{id:guid}/versions/{versionNo:long}/order-source-preview")] = "order-source.preview",
        [("POST", "{id:guid}/versions/{versionNo:long}/order-source-requests")] = "order-source.prepare",
        [("POST", "{id:guid}/versions/{versionNo:long}/order-intents")] = "order-source.prepare",
        [("GET", "{id:guid}/order-intents/{intentId:guid}")] = "order-source.read",
        [("POST", "{id:guid}/order-intents/{intentId:guid}/cancel")] = "order-source.prepare",
        [("POST", "{id:guid}/acceptance-fact-corrections/query")] = "acceptance-fact.correct",
        [("POST", "{id:guid}/acceptance-fact-corrections/preview")] = "acceptance-fact.correct",
        [("POST", "{id:guid}/acceptance-fact-corrections")] = "acceptance-fact.correct",
        [("POST", "{id:guid}/acceptance-fact-corrections/check")] = "command.read",
        [("POST", "{id:guid}/customer-evidence/query")] = "customer.evidence.read",
        [("POST", "{id:guid}/versions/{versionNo:long}/customer-decision-preview")] = "customer.decide",
        [("POST", "{id:guid}/versions/{versionNo:long}/customer-decisions")] = "customer.decide",
        [("POST", "{id:guid}/versions/{versionNo:long}/customer-decisions/check")] = "command.read",
        [("POST", "{id:guid}/versions/{versionNo:long}/control")] = "control",
        [("POST", "{id:guid}/versions/{versionNo:long}/control/check")] = "command.read",
        [("POST", "{id:guid}/versions/{versionNo:long}/negotiations")] = "negotiate",
        [("POST", "{id:guid}/versions/{versionNo:long}/negotiations/check")] = "command.read",
        [("POST", "{id:guid}/readiness/query")] = "query"
    };

    [Fact]
    public void WP0412B3_Preview_requires_its_own_hidden_action_and_supports_original_recovery()
    {
        var method = Assert.Single(ActionMethods(typeof(QuoteAcceptanceController)), m =>
            m.GetCustomAttributes<HttpMethodAttribute>().Any(r => r.HttpMethods.Single() == "POST" &&
                r.Template == "{id:guid}/versions/{versionNo:long}/order-source-preview"));
        Assert.Equal(("erp-quotation", "order-source.preview"), ReadPermission(method));
        var grant = Assert.Single(method.GetCustomAttributes<RequirePermissionAttribute>());
        Assert.True(grant.HideDeniedResource && grant.AllowQuoteRecovery);
    }

    [Fact]
    public void WP0412B2_Intent_routes_require_explicit_actions_and_hide_denials()
    {
        var type = typeof(QuoteAcceptanceController);
        foreach (var (route, action) in QuoteAcceptance.Where(x => x.Value.StartsWith("order-source.")))
        {
            var method = Assert.Single(ActionMethods(type), m => m.GetCustomAttributes<HttpMethodAttribute>()
                .Any(r => r.HttpMethods.Single() == route.Verb && r.Template == route.Template));
            Assert.Equal(("erp-quotation", action), ReadPermission(method));
            var grant = Assert.Single(method.GetCustomAttributes<RequirePermissionAttribute>());
            Assert.True(grant.HideDeniedResource);
            Assert.Equal(route.Verb == "POST", grant.AllowQuoteRecovery);
        }
    }

    [Fact]
    public void WP0411A2_Customer_decision_routes_are_guarded_individually()
    {
        var type = Assert.Single(ErpControllers, t => t.Name == "QuoteAcceptanceController");
        var seen = new HashSet<(string, string)>();
        foreach (var method in ActionMethods(type))
        {
            var action = QuoteDocumentAction(type, method);
            Assert.NotNull(action);
            Assert.Equal(("erp-quotation", action), ReadPermission(method));
            var route = Assert.Single(method.GetCustomAttributes<HttpMethodAttribute>());
            Assert.True(seen.Add((route.HttpMethods.Single(), route.Template!)));
        }
        Assert.True(seen.SetEquals(QuoteAcceptance.Keys));
    }

    private static string? QuoteDocumentAction(Type type, MethodInfo method)
    {
        var actions = type == typeof(QuoteIssueController) ? QuoteDocuments :
            type.Name == "QuoteAcceptanceController" ? QuoteAcceptance : null;
        if (actions == null || !type.GetCustomAttributes<RouteAttribute>()
            .Select(r => r.Template).SequenceEqual(["api/main/v1/quotations"])) return null;
        var routes = method.GetCustomAttributes<HttpMethodAttribute>()
            .SelectMany(r => r.HttpMethods.Select(verb => (verb, r.Template))).ToArray();
        return routes is [(var verb, { } template)] ? actions.GetValueOrDefault((verb, template)) : null;
    }

    [Fact]
    public void Quote_documents_require_exact_actions_without_exemptions()
    {
        var type = typeof(QuoteIssueController);
        var seen = new HashSet<(string, string)>();
        foreach (var method in ActionMethods(type))
        {
            if (QuoteDocumentAction(type, method) is not { } action) continue;
            Assert.Equal(("erp-quotation", action), ReadPermission(method));
            var route = method.GetCustomAttributes<HttpMethodAttribute>().Single();
            Assert.True(seen.Add((route.HttpMethods.Single(), route.Template!)));
        }
        Assert.True(seen.SetEquals(QuoteDocuments.Keys));
    }

    private static bool IsFxUseResolution(Type controller, MethodInfo method) =>
        controller.GetCustomAttributes<RouteAttribute>().Select(route => route.Template).SequenceEqual(["api/fin/fx/v1"])
        && method.GetCustomAttributes<HttpMethodAttribute>()
            .SelectMany(route => route.HttpMethods.Select(verb => (verb, route.Template)))
            .SequenceEqual([("POST", "use-selections")]);

    /// <summary>经 CustomAttributeData 读构造参数 (menu, action)；无特性返回 null。</summary>
    private static (string menu, string action)? ReadPermission(MethodInfo m)
    {
        var data = CustomAttributeData.GetCustomAttributes(m)
            .FirstOrDefault(d => d.AttributeType == typeof(RequirePermissionAttribute));
        if (data == null) return null;
        var args = data.ConstructorArguments;
        return ((string)args[0].Value!, (string)args[1].Value!);
    }

    [Fact]
    public void ErpControllers_AreDiscovered()
    {
        // 检查实际扫描入口，新增控制器数量不应成为失败条件。
        Assert.Contains(typeof(OrderController), ErpControllers);
        Assert.Contains(typeof(OrderTraceController), ErpControllers);
    }

    private static readonly Dictionary<string, string> CommercialServicePosts = new()
    {
        [nameof(CommercialIntakeController.Receive)] = "/internal/main/v1/commercial-intakes/receive",
        [nameof(CommercialIntakeController.Originals)] = "/internal/main/v1/crm-handoff-originals/query",
        [nameof(CommercialIntakeController.Cut)] = "/internal/main/v1/crm-handoff-originals/cuts",
        [nameof(CommercialIntakeController.Page)] = "/internal/main/v1/crm-handoff-originals/cut-pages",
        [nameof(CommercialIntakeController.Recheck)] = "/internal/main/v1/crm-handoff-originals/cut-rechecks",
    };

    private static readonly Dictionary<string, string> CommercialOperatorPosts = new()
    {
        [nameof(CommercialIntakeController.Query)] = "/api/main/v1/commercial-intakes/query",
        [nameof(CommercialIntakeController.Detail)] = "/api/main/v1/commercial-intakes/detail",
        [nameof(CommercialIntakeController.Prepare)] = "/api/main/v1/commercial-intakes/context",
        [nameof(CommercialIntakeController.Decide)] = "/api/main/v1/commercial-intakes/decisions",
    };

    private static HashSet<MethodInfo> CheckedOwnerMethods()
    {
        // 操作员使用登录会话，Owner 在事务内复核当前查询、决定和结果权限。
        var owners = OwnerPermissionRoutes.CheckedMethods(ErpControllers,
            [.. OwnerPermissionRoutes.Erp, .. CommercialOperatorPosts.Values.Select(path => ("POST", path))]);

        // 内部入口由 ServiceAsync 独立认证，Owner 再核服务登记和租户，不能放宽通用登录检查。
        var controller = typeof(CommercialIntakeController);
        Assert.Empty(controller.GetCustomAttributes<RequirePermissionAttribute>());
        var endpoints = HttpEndpoints(ErpControllers.ToArray());
        foreach (var (name, path) in CommercialServicePosts)
        {
            var endpoint = Assert.Single(endpoints, e => e.Identity == ("POST", path));
            Assert.Equal(controller.GetMethod(name), endpoint.Method);
            Assert.Single(endpoints, e => e.Method == endpoint.Method);
            Assert.True(endpoint.RequiresAuthorization && endpoint.AllowsAnonymous && !endpoint.InApiExplorer, path);
            Assert.Empty(endpoint.Method.GetCustomAttributes<RequirePermissionAttribute>());
            Assert.True(owners.Add(endpoint.Method), path);
        }
        return owners;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CommercialIntake_posts_keep_exact_routes_and_identity_sources(bool service)
    {
        var posts = service ? CommercialServicePosts : CommercialOperatorPosts;
        var endpoints = HttpEndpoints(typeof(CommercialIntakeController));
        var owners = CheckedOwnerMethods();
        Assert.All(posts, post =>
        {
            var endpoint = Assert.Single(endpoints, e => e.Method.Name == post.Key);
            Assert.Equal(("POST", post.Value), endpoint.Identity);
            Assert.True(endpoint.RequiresAuthorization);
            Assert.Equal(service, endpoint.AllowsAnonymous);
            Assert.False(endpoint.InApiExplorer);
            Assert.Contains(endpoint.Method, owners);
        });
    }

    [Fact]
    public void WP0411R1C_Mapping_renewals_use_authenticated_owner_routes()
    {
        var routes = HttpEndpoints(typeof(BusinessPartnerWorkspaceController))
            .Where(x => x.Identity.Template.Contains("/mapping-renewals", StringComparison.Ordinal)).ToArray();
        AssertHttpEndpoints([
            ("POST", "/api/main/v1/bp/mapping-renewals"),
            ("GET", "/api/main/v1/bp/mapping-renewals/{commandId}")
        ], routes.Select(x => x.Identity));
        Assert.All(routes, x =>
        {
            Assert.True(x.RequiresAuthorization && !x.AllowsAnonymous);
            Assert.Contains(x.Identity, OwnerPermissionRoutes.Erp);
        });
    }

    [Fact]
    public void EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption()
    {
        var offenders = new List<string>();
        var taggedCount = 0;
        var readOnly = OwnerPermissionRoutes.CheckedMethods(ErpControllers, ReadOnlyPostExemptions);
        var owners = CheckedOwnerMethods();

        foreach (var c in ErpControllers)
        foreach (var m in ActionMethods(c).Where(IsMutating))
        {
            var key = Key(c, m);
            var perm = ReadPermission(m);

            if (owners.Contains(m))
            {
                Assert.NotEmpty(c.GetCustomAttributes<AuthorizeAttribute>());
                Assert.DoesNotContain(m, readOnly);
                continue;
            }

            if (perm == null)
            {
                // 未贴权限：唯有在显式只读 POST 豁免清单内才放行。
                if (!readOnly.Contains(m))
                    offenders.Add($"{key}：变更端点缺 [RequirePermission] 且不在只读 POST 豁免清单");
                continue;
            }

            // 已贴权限却又列入豁免 = 语义冲突（豁免应无键）。
            if (readOnly.Contains(m))
                offenders.Add($"{key}：既贴 [RequirePermission] 又在豁免清单，二者互斥");

            taggedCount++;
            if (!MenuPattern.IsMatch(perm.Value.menu) && !(key == "OrderController.ExportReport" && perm.Value.menu == "order-list" && perm.Value.action == "download"))
                offenders.Add($"{key}：menu '{perm.Value.menu}' 不符约定 ^erp-[a-z0-9-]+$");
            if (!ActionVocabulary.Contains(perm.Value.action) && !(key == "OrderController.ExportReport" && perm.Value.action == "download")
                && !(perm.Value.menu == "erp-quotation" && perm.Value.action == QuoteDocumentAction(c, m))
                && !(perm.Value == ("erp-fx-rate", "resolve") && IsFxUseResolution(c, m))
                && !(key == "OrderController.ClosePriceCorrectionOperation" && perm.Value.menu == "erp-order-price-correction" && perm.Value.action == "query"))
                offenders.Add($"{key}：action '{perm.Value.action}' 不在真相源 action 集（疑似 typo，须显式加入）");
        }

        Assert.True(offenders.Count == 0,
            "变更端点权限点缺失/键不合约定/豁免冲突:\n" + string.Join("\n", offenders));

        Assert.True(taggedCount > 0);
        Assert.Equal(10, readOnly.Count);
    }

    [Theory]
    [InlineData(nameof(ErpCommerceController.SetBusinessPartnerProfile), "PUT", "/api/business-partners/{key}/commerce-profile", "erp-business-partner", "edit")]
    [InlineData(nameof(ErpCommerceController.SetQuotationTerms), "PUT", "/api/quotations/{key}/commerce-terms", "erp-quotation", "edit")]
    [InlineData(nameof(ErpCommerceController.AcceptQuotation), "POST", "/api/quotations/{key}/customer-acceptance", "erp-quotation", "confirm")]
    [InlineData(nameof(ErpCommerceController.WithdrawQuotation), "DELETE", "/api/quotations/{key}/customer-acceptance", "erp-quotation", "confirm")]
    public void C03_commerce_actions_keep_their_explicit_existing_permission_and_route(
        string methodName, string httpMethod, string route, string menu, string action)
    {
        var controller = typeof(ErpCommerceController);
        Assert.Contains(controller, ErpControllers);
        Assert.NotEmpty(controller.GetCustomAttributes<AuthorizeAttribute>());
        Assert.Empty(controller.GetCustomAttributes<AllowAnonymousAttribute>());
        var method = controller.GetMethod(methodName);
        Assert.NotNull(method);
        Assert.True(IsMutating(method));
        Assert.Empty(method.GetCustomAttributes<AllowAnonymousAttribute>());
        var endpoint = Assert.Single(method.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>());
        Assert.Equal(httpMethod, Assert.Single(endpoint.HttpMethods));
        Assert.Equal(route, endpoint.Template);
        Assert.DoesNotContain((httpMethod, route), ReadOnlyPostExemptions);
        var permission = ReadPermission(method);
        Assert.True(permission.HasValue, Key(controller, method) + ": missing RequirePermission");
        Assert.Equal(menu, permission.Value.menu);
        Assert.Equal(action, permission.Value.action);
    }

    [Fact]
    public void ReadOnlyPostExemptions_AreAllStillUntaggedMutatingEndpoints()
    {
        var methods = OwnerPermissionRoutes.CheckedMethods(ErpControllers, ReadOnlyPostExemptions);
        Assert.All(methods, method => Assert.NotEmpty(method.GetCustomAttributes<HttpPostAttribute>()));
        Assert.Equal(10, methods.Count);
        Assert.Equal(10, ReadOnlyPostExemptions.Count);
    }

    [Fact]
    public void Calculate_AllowAnonymousRevoked_RequiresAuth()
    {
        // 2026-07-12 用户裁决（fable终审建议）：撤销 EstimateCalcController.Calculate 的 [AllowAnonymous]。
        // 理由：该接口读真实定价主数据（原紙単価×段成率），API 经公网隧道暴露，匿名可探测成本函数。
        // 撤销后回落到类级 [Authorize]（需登录）；仍是只读计算，不贴 [RequirePermission]，继续留在只读 POST 豁免清单。
        // 本用例防回潮：一旦有人重新给该方法贴回 [AllowAnonymous]，本用例即红。
        var m = typeof(EstimateCalcController).GetMethod(nameof(EstimateCalcController.Calculate));
        Assert.NotNull(m);
        Assert.False(m!.GetCustomAttributes<AllowAnonymousAttribute>().Any(),
            "EstimateCalcController.Calculate 不应再挂 [AllowAnonymous]（2026-07-12 用户裁决已撤销匿名访问，防回潮）。");
        Assert.False(m.GetCustomAttributes<RequirePermissionAttribute>().Any(),
            "Calculate 仍是只读计算，不应贴 [RequirePermission]（登录即可用）。");
        Assert.Contains(("POST", "/api/estimate-calcs/calculate"), ReadOnlyPostExemptions);
    }

    [Fact]
    public void OrderOwnerGets_KeepTheirExplicitReadActions_OtherHistoricalGetsRemainUnchanged()
    {
        // W33/W34 deliberately protect these reads. Keep the exact mapping, not a GET-wide exemption.
        var expected = new Dictionary<string, (string, string)> {
            ["OrderController.GetByHaibaiNo"] = ("erp-order", "query"),
            ["OrderController.Get"] = ("erp-order", "query"),
            ["OrderController.CreditCheck"] = ("erp-order", "query"),
            ["OrderController.ConsignedCheck"] = ("erp-order", "query"),
            ["OrderController.ReadPriceCorrectionOperation"] = ("erp-order-price-correction", "query"),
            ["OrderController.PriceCorrectionOperationScope"] = ("erp-order-price-correction", "query"),
            ["OrderController.SearchList"] = ("order-list", "query"),
            ["OrderController.ExportListCsv"] = ("order-list", "export"),
            ["OrderController.SearchPriceCorrection"] = ("erp-order-price-correction", "query"),
            ["OrderController.CalcAmount"] = ("erp-order-price-correction", "query") };
        var seen = new HashSet<string>();
        var offenders = new List<string>();
        foreach (var c in ErpControllers)
        foreach (var m in ActionMethods(c))
        {
            var readOnly = IsGet(m) && !IsMutating(m);
            if (readOnly && QuoteDocumentAction(c, m) is { } action)
            { Assert.Equal(("erp-quotation", action), ReadPermission(m)); continue; }
            if (readOnly && expected.TryGetValue(Key(c,m), out var required))
            { Assert.Equal(required, ReadPermission(m)); seen.Add(Key(c,m)); continue; }
            if (readOnly && ReadPermission(m) != null)
                offenders.Add($"{Key(c, m)}：只读 GET 端点误贴 [RequirePermission]");
        }
        Assert.Equal(expected.Keys.Order(), seen.Order());
        Assert.True(offenders.Count == 0, "只读端点误贴权限点:\n" + string.Join("\n", offenders));
    }
}
