using System.Reflection;
using System.Text.RegularExpressions;
using CP6.Core.Auth;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static CP6.Tests.PermissionHttpEndpoints;
using HttpIdentity = (string Verb, string Template);

namespace CP6.Tests;

/// <summary>
/// 扫描采购命名空间的全部控制器。原八个控制器的 24 个写入口继续逐个核对权限种子和特性。
/// 来源控制器由事务内 Owner 对主体、对象、字段和动作授权，全部读写方法与五个机间入口分别按名单核对。
/// 新增端点必须同步登记其权限责任。原种子依据为 docs/seeds/pur-permission-keys.md。
/// </summary>
public class PurPermissionAttributeTests
{
    /// <summary>menu 键约定：pur- 前缀 + 小写字母数字连字符（全仓连字符约定，禁下划线）。</summary>
    private static readonly Regex MenuPattern = new("^pur-[a-z0-9-]+$", RegexOptions.Compiled);

    /// <summary>资源键（menu-key）白名单，共 7（真相源 §二；708 pur-reconcile GET-only 承载 0 action 键，不在内）。</summary>
    private static readonly HashSet<string> MenuKeyWhitelist = new()
    {
        "pur-supplier-price", "pur-po", "pur-gr", "pur-match",
        "pur-pr", "pur-rfq", "pur-subcontract",
    };

    /// <summary>
    /// 真相源 §一 实际使用的 action 集合（从已贴的 24 个 [RequirePermission] 逐词读出，非凭空造）。
    /// **含 view**——本波 view 是**贴点** action（Subcontract.Reconcile 只读 POST 归 view 但已打属性，走核心闸），
    /// 与 MES/OA 波「view 未贴、不入集」不同。逐词相等，多一词/少一词即红；新 action 词须显式加入本集合。
    /// </summary>
    private static readonly HashSet<string> ActionVocabulary = new()
    {
        "add", "delete", "view",                    // 基粒度写（delete=Pur 域删除词，非 WMS 的 del）+ view（reconcile 只读 POST 归 view，已贴）
        "submit", "cancel", "qc", "reject",         // 状态键：PO 送审/取消、GR 检收应用、Match 拒绝（真相源 §3b）
        "convert", "issue", "cost", "release",      // 高危键：PR/RFQ 转单、外注发料/成本入账、Match 超容差放行（真相源 §三；add 亦复用于 gr/match 高危）
        "invite", "quote", "rank", "select", "writeback",  // Rfq 域个性化写（询价→比价全流程按操作分权，真相源 §五.2）
        "consign",                                  // 外注登记支給材（真相源 #21）
    };

    /// <summary>
    /// 键面 oracle（独立写死，誊自真相源 §一表 24 行 / §二汇总）：24 个 "menu-key:action" 资源键。
    /// **零引用生产常量**（PurPermissionSeed.Actions/控制器 [RequirePermission] 字面量）——反向验证的第二道闸：
    /// 任一贴点被误删/误改，收集集与本 oracle 双向相等即破。
    /// </summary>
    private static readonly HashSet<string> ExpectedResourceKeys = new()
    {
        "pur-supplier-price:add", "pur-supplier-price:delete",              // #1-2
        "pur-po:add", "pur-po:submit", "pur-po:cancel",                    // #3-5
        "pur-gr:add", "pur-gr:qc",                                          // #6-7
        "pur-match:add", "pur-match:release", "pur-match:reject",          // #8-10
        "pur-pr:add", "pur-pr:submit", "pur-pr:convert",                   // #11-13
        "pur-rfq:add", "pur-rfq:invite", "pur-rfq:quote", "pur-rfq:rank",  // #14-17
        "pur-rfq:select", "pur-rfq:writeback", "pur-rfq:convert",          // #18-20
        "pur-subcontract:consign", "pur-subcontract:issue",               // #21-22
        "pur-subcontract:cost", "pur-subcontract:view",                   // #23-24 (view = reconcile 只读 POST 贴点)
    };

    private static IEnumerable<Type> PurControllers =>
        typeof(PurchaseOrderController).Assembly.GetTypes()
            .Where(t => t.Namespace == "CP6.WebApi.Controllers.Pur"
                        && typeof(ControllerBase).IsAssignableFrom(t)
                        && !t.IsAbstract)
            .OrderBy(t => t.Name);

    // 新命令、原件和专业服务读采用同事务 Owner。未登记的新出口仍由反射门拒绝。
    private static readonly HashSet<HttpIdentity> OwnerGuardedEndpoints = new()
    {
        ("GET", "/api/pur/pr/v1/options"),
        ("GET", "/api/pur/pr/v1/lookups/manual-create"),
        ("POST", "/api/pur/pr/v1/manual-source-authority/resolve"),
        ("POST", "/api/pur/pr/v1/requests"),
        ("GET", "/api/pur/pr/v1/requests/{prId:guid}/revisions/{revision}"),
        ("GET", "/api/pur/pr/v1/requests/{prId:guid}/validation"),
        ("GET", "/api/pur/pr/v1/requests/{prId:guid}/approval-context"),
        ("GET", "/api/pur/pr/v1/requests/{prId:guid}/approval-view"),
        ("GET", "/api/pur/pr/v1/requests/{prId:guid}/source-ledger"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/commercial-resolutions/search"),
        ("GET", "/api/pur/pr/v1/requests/{prId:guid}/commercial-resolutions/{resolutionId:guid}"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/conversion-previews"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/conversion-previews/check"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/conversion-batches"),
        ("GET", "/api/pur/pr/v1/requests/{prId:guid}/conversion-batches"),
        ("GET", "/api/pur/pr/v1/conversion-batches/{batchId:guid}"),
        ("GET", "/api/pur/pr/v1/conversion-groups/{groupId:guid}"),
        ("POST", "/api/pur/pr/v1/conversion-groups/{groupId:guid}/resume"),
        ("POST", "/api/pur/pr/v1/conversion-groups/{groupId:guid}/end-unclaimed"),
        ("GET", "/api/pur/pr/v1/requests/by-number"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/restructure/preview"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/restructure/confirm"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/cancel"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/withdraw"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/void-round"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/revisions"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/submit"),
        ("POST", "/api/pur/pr/v1/requests/{prId:guid}/commands/{commandId:guid}/check"),
        ("GET", "/api/pur/pr/v1/commands/{commandId:guid}"),
        ("GET", "/api/pur/pr/v1/requests/{prId:guid}"),
        ("POST", "/internal/main-procurement/approval-results/v2"),
        ("GET", "/internal/main-procurement/approval-results/v2/{eventId:guid}"),
        ("GET", "/internal/main-procurement/approval-application-streams/{receiptStreamId:guid}/receipts"),
        ("GET", "/internal/main-procurement/approval-application-streams/{receiptStreamId:guid}/result"),
        ("POST", "/internal/pur/pr/v1/plan-intakes"),
        ("GET", "/internal/pur/pr/v1/plan-intakes/by-request/{convertRequestId:guid}"),
        ("POST", "/internal/pur/pr/v1/plan-intakes/by-source-allocation"),
        ("POST", "/internal/pur/pr/v1/source-registry"),
        ("GET", "/internal/pur/pr/v1/requests/{prId:guid}/source-state")
    };

    private static readonly HashSet<HttpIdentity> GoodsReceiptProviderEndpoints =
    [
        ("GET", "/api/pur/gr/v1/scope"),
        ("POST", "/api/pur/gr/v1/arrivals"),
        ("GET", "/api/pur/gr/v1/arrivals/{id:guid}"),
        ("POST", "/api/pur/gr/v1/receipts"),
        ("GET", "/api/pur/gr/v1/receipts/{id:guid}"),
        ("POST", "/api/pur/gr/v1/receipts/{id:guid}/grant"),
        ("POST", "/api/pur/gr/v1/receipts/{id:guid}/void"),
        ("GET", "/api/pur/gr/v1/commands/{id:guid}"),
        ("GET", "/api/pur/gr/v1/receipts/{id:guid}/acceptance"),
        ("GET", "/api/pur/gr/v1/receipts/{id:guid}/inspection-sources"),
        ("GET", "/api/pur/gr/v1/receipts/{id:guid}/lines/{lineId:guid}/handoff-basis"),
        ("GET", "/api/pur/gr/v1/receipts/{id:guid}/scope-sets/{version:long}"),
        ("POST", "/api/pur/gr/v1/receipts/{id:guid}/acceptance/apply"),
        ("POST", "/api/pur/gr/v1/receipts/{id:guid}/acceptance/resolve"),
        ("GET", "/api/pur/gr/v1/receipts/{id:guid}/acceptance/commands/{key:guid}"),
        ("POST", "/internal/pur/gr/v1/quality-notices"),
        ("POST", "/internal/pur/gr/v1/stock-quality-results"),
        ("GET", "/internal/pur/gr/v1/ingress/{message:guid}"),
        ("POST", "/internal/pur/gr/v1/receipts/{id:guid}/acceptance/resume"),
        ("GET", "/internal/pur/gr/v1/facts/{id:guid}/ACCEPTANCE/{version:long}"),
        ("GET", "/internal/pur/gr/v1/facts/{id:guid}/RECEIPT/{version:long}"),
        ("GET", "/internal/pur/gr/v1/allocation-manifests/{id:guid}/{kind}/{version:long}"),
        ("GET", "/internal/pur/gr/v1/receipts/{id:guid}/supply-acceptance")
    ];

    [Fact]
    public void GoodsReceipt_ProviderRoutes_HoldOriginalAuthorizationInOwner()
    {
        var routes = HttpEndpoints(typeof(GoodsReceiptController))
            .Where(e => e.Identity.Template.StartsWith("/api/pur/gr/v1/", StringComparison.Ordinal) ||
                        e.Identity.Template.StartsWith("/internal/pur/gr/v1/", StringComparison.Ordinal)).ToArray();
        AssertHttpEndpoints(GoodsReceiptProviderEndpoints, routes.Select(e => e.Identity));
        Assert.All(routes, e => Assert.True(e.RequiresAuthorization && !e.AllowsAnonymous));
    }

    private static readonly HashSet<HttpIdentity> RfqRevisionEndpoints =
    [
        ("GET", "/api/pur/rfq/v1/options"),
        ("GET", "/api/pur/rfq/v1/records"),
        ("POST", "/api/pur/rfq/v1/rfqs/search"),
        ("GET", "/api/pur/rfq/v1/rfqs/{id}"),
        ("GET", "/api/pur/rfq/v1/sources"),
        ("GET", "/api/pur/rfq/v1/commands/{id}"),
        ("POST", "/api/pur/rfq/v1/commands/{id}/fence-unobserved"),
        ("GET", "/api/pur/rfq/v1/groups/{id}"),
        ("GET", "/api/pur/rfq/v1/rfq-revisions/{id}"),
        ("GET", "/api/pur/rfq/v1/quote-versions/{id}"),
        ("GET", "/api/pur/rfq/v1/comparisons/{id}"),
        ("GET", "/api/pur/rfq/v1/decisions/{id}"),
        ("GET", "/api/pur/rfq/v1/bases/{id}"),
        ("GET", "/api/pur/rfq/v1/prices/{id}"),
        ("POST", "/api/pur/rfq/v1/prices/search"),
        ("POST", "/api/pur/rfq/v1/prices/{id}/successors"),
        ("POST", "/api/pur/rfq/v1/prices/{id}/publish"),
        ("POST", "/api/pur/rfq/v1/prices/{id}/stop"),
        ("POST", "/api/pur/rfq/v1/rfqs"),
        ("POST", "/api/pur/rfq/v1/rfqs/{id}/revisions"),
        ("PATCH", "/api/pur/rfq/v1/rfq-revisions/{id}"),
        ("POST", "/api/pur/rfq/v1/rfq-revisions/{id}/issue"),
        ("POST", "/api/pur/rfq/v1/rfqs/{id}/quotes"),
        ("PATCH", "/api/pur/rfq/v1/quote-versions/{id}"),
        ("POST", "/api/pur/rfq/v1/quote-versions/{id}/record"),
        ("POST", "/api/pur/rfq/v1/quote-versions/{id}/withdraw"),
        ("POST", "/api/pur/rfq/v1/quote-versions/{id}/successors"),
        ("POST", "/api/pur/rfq/v1/comparisons"),
        ("POST", "/api/pur/rfq/v1/comparisons/preview"),
        ("POST", "/api/pur/rfq/v1/decisions"),
        ("POST", "/api/pur/rfq/v1/approval-intents"),
        ("POST", "/api/pur/rfq/v1/prices/from-decisions/{id}"),
        ("POST", "/api/pur/rfq/v1/bases"),
        ("POST", "/api/pur/rfq/v1/bases/{id}/freeze"),
        ("POST", "/api/pur/rfq/v1/bases/{id}/release"),
        ("POST", "/api/pur/rfq/v1/groups/{id}/submit")
    ];

    private static readonly HashSet<HttpIdentity> PurchaseOrderCommercialEndpoints =
    [
        ("GET", "/api/pur/po/v1/options"),
        ("GET", "/api/pur/po/v1/orders/{id}"),
        ("GET", "/api/pur/po/v1/orders/{id}/fulfilment"),
        ("POST", "/api/pur/po/v1/orders/{id}/fulfilment"),
        ("GET", "/api/pur/po/v1/commands/{id}"),
        ("GET", "/api/pur/po/v1/creation-results/{id}"),
        ("GET", "/api/pur/po/v1/preparations/{id}"),
        ("POST", "/api/pur/po/v1/preparations"),
        ("PATCH", "/api/pur/po/v1/preparations/{id}"),
        ("POST", "/api/pur/po/v1/preparations/{id}/validate"),
        ("POST", "/api/pur/po/v1/groups/{id}/create-order"),
        ("POST", "/api/pur/po/v1/groups/{id}/revoke-before-execution"),
        ("POST", "/api/pur/po/v1/preparations/{id}/create-order"),
        ("POST", "/api/pur/po/v1/approvals"),
        ("POST", "/api/pur/po/v1/orders/{id}/revisions/{revisionId}/release"),
        ("POST", "/api/pur/po/v1/orders/{id}/acknowledgements"),
        ("POST", "/api/pur/po/v1/orders/{id}/confirmations"),
        ("POST", "/api/pur/po/v1/commands/{id}/fence-unobserved")
    ];

    private static readonly HashSet<HttpIdentity> AnonymousMachineEndpoints = new()
    {
        ("POST", "/internal/main-procurement/approval-results/v2"),
        ("GET", "/internal/main-procurement/approval-results/v2/{eventId:guid}"),
        ("GET", "/internal/main-procurement/approval-application-streams/{receiptStreamId:guid}/receipts"),
        ("GET", "/internal/main-procurement/approval-application-streams/{receiptStreamId:guid}/result"),
        ("POST", "/internal/pur/pr/v1/plan-intakes"),
        ("GET", "/internal/pur/pr/v1/plan-intakes/by-request/{convertRequestId:guid}"),
        ("POST", "/internal/pur/pr/v1/plan-intakes/by-source-allocation"),
        ("POST", "/internal/pur/pr/v1/source-registry"),
        ("GET", "/internal/pur/pr/v1/requests/{prId:guid}/source-state")
    };

    private static IEnumerable<MethodInfo> ActionMethods(Type t) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName);

    private static bool IsMutating(MethodInfo m) =>
        m.GetCustomAttributes<HttpPostAttribute>().Any()
        || m.GetCustomAttributes<HttpPutAttribute>().Any()
        || m.GetCustomAttributes<HttpPatchAttribute>().Any()   // X-SWEEP T1：补 PATCH，杜绝未来 [HttpPatch] 写端点静默逃出扫描面
        || m.GetCustomAttributes<HttpDeleteAttribute>().Any();

    private static bool IsGet(MethodInfo m) => m.GetCustomAttributes<HttpGetAttribute>().Any();

    private static string Key(Type c, MethodInfo m) => $"{c.Name}.{m.Name}";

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
    public void PurControllers_AreDiscovered()
    {
        Assert.Equal(10, PurControllers.Count());
        var purchase = HttpEndpoints(typeof(PurchaseOrderController));
        HashSet<HttpIdentity> legacyPurchase =
        [
            ("GET", "/api/pur/po"), ("GET", "/api/pur/po/{poNo}"), ("POST", "/api/pur/po"),
            ("POST", "/api/pur/po/{poNo}/submit"), ("POST", "/api/pur/po/{poNo}/cancel")
        ];
        AssertHttpEndpoints([..legacyPurchase,..PurchaseOrderCommercialEndpoints],purchase.Select(x=>x.Identity));
        Assert.NotNull(typeof(PurchaseOrderController).GetCustomAttribute<AuthorizeAttribute>());
        Assert.All(purchase,x=>{Assert.False(x.AllowsAnonymous);Assert.True(x.InApiExplorer);});
        var rfq = typeof(RfqRevisionController);
        var revisions = HttpEndpoints(rfq);
        Assert.NotNull(rfq.GetCustomAttribute<AuthorizeAttribute>());
        AssertHttpEndpoints(RfqRevisionEndpoints, revisions.Select(x=>x.Identity));
        Assert.All(revisions, x=> { Assert.False(x.AllowsAnonymous); Assert.True(x.InApiExplorer); });
        var source = typeof(PrSourceController);
        var endpoints = HttpEndpoints(source);
        AssertHttpEndpoints(OwnerGuardedEndpoints, endpoints.Select(endpoint => endpoint.Identity));
        Assert.NotNull(source.GetCustomAttribute<AuthorizeAttribute>());
        AssertHttpEndpoints(AnonymousMachineEndpoints, endpoints.Where(endpoint => endpoint.AllowsAnonymous).Select(endpoint => endpoint.Identity));
        AssertHttpEndpoints(OwnerGuardedEndpoints.Except(AnonymousMachineEndpoints).ToHashSet(),
            endpoints.Where(endpoint => endpoint.InApiExplorer).Select(endpoint => endpoint.Identity));
    }

    [Route("owner-test/[controller]")]
    private sealed class RouteAliasProbeController : ControllerBase
    {
        [HttpPost("requests/{id:guid}")]
        [HttpPatch("requests/alias")]
        [AcceptVerbs("DELETE", "OPTIONS", Route = "requests/{id:guid}")]
        public void Receive() { }
    }

    [Fact]
    public void OwnerHttpIdentity_RejectsUnregisteredEndpointsOnSameMethod()
    {
        var endpoints = HttpEndpoints(typeof(RouteAliasProbeController));
        Assert.All(endpoints, endpoint => Assert.Equal(nameof(RouteAliasProbeController.Receive), endpoint.Method.Name));

        HttpIdentity original = ("POST", "/owner-test/RouteAliasProbe/requests/{id:guid}");
        HashSet<HttpIdentity> added =
        [
            ("PATCH", "/owner-test/RouteAliasProbe/requests/alias"),
            ("DELETE", "/owner-test/RouteAliasProbe/requests/{id:guid}"),
            ("OPTIONS", "/owner-test/RouteAliasProbe/requests/{id:guid}")
        ];
        var actual = endpoints.Select(endpoint => endpoint.Identity).ToArray();
        AssertHttpEndpoints([original, .. added], actual);
        var failure = Assert.Throws<Xunit.Sdk.TrueException>(() => AssertHttpEndpoints([original], actual));
        foreach (var identity in added)
            Assert.Contains(identity.ToString(), failure.Message);
    }

    [Fact]
    public void EveryMutatingAction_IsGuarded_WithConventionalKey()
    {
        // 事务内 Owner 的入口由精确名单单独核对。旧写者继续逐个核对权限键。
        var offenders = new List<string>();
        var taggedCount = 0;
        var ownerEndpoints = HttpEndpoints(typeof(PrSourceController)).ToLookup(endpoint => endpoint.Method, endpoint => endpoint.Identity);
        var rfqEndpoints = HttpEndpoints(typeof(RfqRevisionController)).ToLookup(endpoint=>endpoint.Method,endpoint=>endpoint.Identity);
        var purchaseEndpoints=HttpEndpoints(typeof(PurchaseOrderController)).ToLookup(endpoint=>endpoint.Method,endpoint=>endpoint.Identity);
        var receiptEndpoints = HttpEndpoints(typeof(GoodsReceiptController)).ToLookup(endpoint => endpoint.Method, endpoint => endpoint.Identity);

        foreach (var c in PurControllers)
        foreach (var m in ActionMethods(c).Where(IsMutating))
        {
            var key = Key(c, m);
            var perm = ReadPermission(m);
            if (c == typeof(PrSourceController) && ownerEndpoints.Contains(m) && ownerEndpoints[m].All(OwnerGuardedEndpoints.Contains))
                continue;
            if (c == typeof(RfqRevisionController) && rfqEndpoints.Contains(m) && rfqEndpoints[m].All(RfqRevisionEndpoints.Contains))
                continue;
            if (c == typeof(PurchaseOrderController) && purchaseEndpoints.Contains(m) && purchaseEndpoints[m].All(PurchaseOrderCommercialEndpoints.Contains))
                continue;
            if (c == typeof(GoodsReceiptController) && receiptEndpoints.Contains(m) && receiptEndpoints[m].All(GoodsReceiptProviderEndpoints.Contains))
                continue;

            if (perm == null)
            {
                offenders.Add($"{key}：变更端点缺 [RequirePermission]（本波无只读 POST 豁免旁路，reconcile 已贴 view）");
                continue;
            }

            taggedCount++;
            if (!MenuPattern.IsMatch(perm.Value.menu))
                offenders.Add($"{key}：menu '{perm.Value.menu}' 不符约定 ^pur-[a-z0-9-]+$");
            if (!MenuKeyWhitelist.Contains(perm.Value.menu))
                offenders.Add($"{key}：menu '{perm.Value.menu}' 不在 7 键白名单（真相源 §二）");
            if (!ActionVocabulary.Contains(perm.Value.action))
                offenders.Add($"{key}：action '{perm.Value.action}' 不在真相源 action 集（疑似 typo，须显式加入）");
        }

        Assert.True(offenders.Count == 0,
            "变更端点权限点缺失/键不合约定:\n" + string.Join("\n", offenders));

        // 收口断言：贴点精确 24 = 全 24 非GET端点，精确吻合真相源 §七（豁免 0）。
        Assert.Equal(24, taggedCount);
    }

    [Fact]
    public void ResourceKeys_MatchIndependentOracle_Exactly()
    {
        // 键面 oracle 双向相等：从 24 贴点收集的 (menu:action) 集合 == 测试内独立 oracle（24）。
        // 反向验证：误删/误改任一贴点 → 收集集 ≠ oracle → 破（与计数断言双重失败）。
        var collected = new HashSet<string>();
        var dupes = new List<string>();

        foreach (var c in PurControllers)
        foreach (var m in ActionMethods(c).Where(IsMutating))
        {
            var perm = ReadPermission(m);
            if (perm == null) continue;
            var rk = $"{perm.Value.menu}:{perm.Value.action}";
            if (!collected.Add(rk))
                dupes.Add($"{Key(c, m)} → {rk}（资源键跨端点重复，端点↔资源键须 1:1）");
        }

        Assert.True(dupes.Count == 0, "资源键重复:\n" + string.Join("\n", dupes));

        // 双向相等：oracle 里有但源码缺 = 漏贴/改键；源码有但 oracle 缺 = 新增未登记
        var missingInSource = ExpectedResourceKeys.Except(collected).ToList();
        var missingInOracle = collected.Except(ExpectedResourceKeys).ToList();
        Assert.True(missingInSource.Count == 0, "oracle 有但源码缺（漏贴/改键）:\n" + string.Join("\n", missingInSource));
        Assert.True(missingInOracle.Count == 0, "源码有但 oracle 缺（新增未登记）:\n" + string.Join("\n", missingInOracle));

        Assert.Equal(24, collected.Count);
        Assert.Equal(24, ExpectedResourceKeys.Count);

        // 资源键前缀 ∈ 7 键白名单，零下划线
        foreach (var rk in collected)
        {
            var menu = rk[..rk.IndexOf(':')];
            Assert.Contains(menu, MenuKeyWhitelist);
            Assert.DoesNotContain('_', rk);
        }
    }

    [Fact]
    public void NoReadOnlyGetAction_HasRequirePermission()
    {
        // 只读误贴防护：纯 HttpGet（且非变更）端点不应带 [RequirePermission]（本波未给 GET 贴）。
        var offenders = new List<string>();
        foreach (var c in PurControllers)
        foreach (var m in ActionMethods(c))
        {
            var readOnly = IsGet(m) && !IsMutating(m);
            if (readOnly && ReadPermission(m) != null)
                offenders.Add($"{Key(c, m)}：只读 GET 端点误贴 [RequirePermission]");
        }
        Assert.True(offenders.Count == 0, "只读端点误贴权限点:\n" + string.Join("\n", offenders));
    }
}
