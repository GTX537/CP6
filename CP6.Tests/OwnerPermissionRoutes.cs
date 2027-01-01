using System.Reflection;
using CP6.Core.Auth;
using HttpIdentity = (string Verb, string Template);
using static CP6.Tests.PermissionHttpEndpoints;

namespace CP6.Tests;

/// <summary>只登记由服务 Owner 在事务中判权的入口。MVC 展开别名后逐条核对动词、路由和登录要求。</summary>
internal static class OwnerPermissionRoutes
{
    // 创建准备和报表导出有独立动作，额外的 HTTP 别名也必须逐条登记。
    internal static Dictionary<MethodInfo, (string Menu, string Action)> ReadActions(
        IEnumerable<Type> controllers, Dictionary<string, (string Menu, string Action)> expected)
    {
        var result = new Dictionary<MethodInfo, (string, string)>();
        var seen = new List<HttpIdentity>();
        foreach (var group in HttpEndpoints(controllers.ToArray()).GroupBy(endpoint => endpoint.Method))
        {
            if (!group.Any(endpoint => expected.ContainsKey(endpoint.Identity.Template))) continue;
            foreach (var endpoint in group)
            {
                Assert.Equal("GET", endpoint.Identity.Verb);
                Assert.True(endpoint.RequiresAuthorization && !endpoint.AllowsAnonymous);
                var permission = expected[endpoint.Identity.Template];
                if (result.TryGetValue(group.Key, out var prior)) Assert.Equal(prior, permission);
                result[group.Key] = permission;
                seen.Add(endpoint.Identity);
            }
        }
        AssertHttpEndpoints(expected.Keys.Select(template => ("GET", template)).ToHashSet(), seen);
        return result;
    }

    internal static HashSet<MethodInfo> CheckedMethods(IEnumerable<Type> controllers, HashSet<HttpIdentity> expected)
    {
        var routes = HttpEndpoints(controllers.ToArray()).GroupBy(endpoint => endpoint.Method);
        var methods = new HashSet<MethodInfo>();
        var observed = new List<HttpIdentity>();
        foreach (var aliases in routes)
        {
            if (!aliases.Any(endpoint => expected.Contains(endpoint.Identity))) continue;
            foreach (var endpoint in aliases)
            {
                Assert.Contains(endpoint.Identity, expected);
                Assert.True(endpoint.RequiresAuthorization && !endpoint.AllowsAnonymous, endpoint.Identity.ToString());
                observed.Add(endpoint.Identity);
            }
            Assert.Empty(aliases.Key.GetCustomAttributes<RequirePermissionAttribute>());
            Assert.Empty(aliases.Key.DeclaringType!.GetCustomAttributes<RequirePermissionAttribute>());
            methods.Add(aliases.Key);
        }
        AssertHttpEndpoints(expected, observed);
        return methods;
    }

    internal static readonly HashSet<HttpIdentity> Erp =
    [
        // BusinessPartnerWorkspaceController
        ("POST", "/api/main/v1/bp/account-probes"),
        ("POST", "/api/main/v1/bp/create"),
        ("POST", "/api/main/v1/bp/create-previews"),
        ("POST", "/api/main/v1/bp/export"),
        ("POST", "/api/main/v1/bp/history"),
        ("POST", "/api/main/v1/bp/hold"),
        ("POST", "/api/main/v1/bp/mapping-apply"),
        ("POST", "/api/main/v1/bp/mapping-contexts"),
        ("POST", "/api/main/v1/bp/mapping-correction-contexts"),
        ("POST", "/api/main/v1/bp/mapping-decision-bindings"),
        ("POST", "/api/main/v1/bp/mapping-previews"),
        ("POST", "/api/main/v1/bp/mapping-reconcile"),
        ("POST", "/api/main/v1/bp/mapping-renewals"),
        ("GET", "/api/main/v1/bp/mapping-renewals/{commandId}"),
        ("POST", "/api/main/v1/bp/profile-apply"),
        ("POST", "/api/main/v1/bp/profile-previews"),
        ("POST", "/api/main/v1/bp/query"),
        ("POST", "/api/main/v1/bp/register"),
        ("POST", "/api/main/v1/bp/restore"),
        ("POST", "/api/main/v1/bp/retire"),
        // CommercialProductIdentityController
        ("POST", "/api/products/identity-owner-v1/qualification"),
        // CommercialProductUnitController
        ("POST", "/api/products/identity-owner-v1/unit-bindings/commands"),
        ("POST", "/api/products/identity-owner-v1/unit-bindings/operations/{id:guid}/close"),
        // CurrencyPolicyController
        ("POST", "/api/currency-policies/owner-v1/commands"),
        ("POST", "/api/currency-policies/owner-v1/operations/{id:guid}/close"),
        ("POST", "/api/currency-policies/owner-v1/quantizations"),
        // FxPublicationControllerV1
        ("POST", "/api/fin/fx/v1/proposals/{id:guid}/decisions"),
        ("POST", "/api/fin/fx/v1/proposals/{id:guid}/submit"),
        ("POST", "/api/fin/fx/v1/rate-creation-contexts"),
        ("POST", "/api/fin/fx/v1/rates/drafts"),
        ("POST", "/api/fin/fx/v1/rates/{id:guid}/control"),
        ("POST", "/api/fin/fx/v1/rates/{id:guid}/release"),
        ("POST", "/api/fin/fx/v1/rates/{id:guid}/release-preview"),
        ("POST", "/api/fin/fx/v1/rates/{id:guid}/restore-requests"),
        ("POST", "/api/fin/fx/v1/rates/{id:guid}/revisions"),
        ("POST", "/api/fin/fx/v1/resolutions"),
        ("POST", "/api/fin/fx/v1/restore-requests/{id:guid}/decisions"),
        // OrderController
        ("PUT", "/api/orders/price-correction/commands/v1"),
        // PlateMoldWriteOwnerController
        ("POST", "/api/plate-molds/write-owner-v1/operations/{id:guid}/close"),
        // ToolOrderLinkController
        ("POST", "/api/plate-molds/order-link-owner-v1/commands"),
        ("POST", "/api/plate-molds/order-link-owner-v1/operations/{id:guid}/close"),
        // UomProfileController
        ("POST", "/api/uom-profiles/owner-v1/commands"),
        ("POST", "/api/uom-profiles/owner-v1/conversions"),
        ("POST", "/api/uom-profiles/owner-v1/operations/{id:guid}/close"),
        // UomTimeBasisController
        ("POST", "/api/uom-profiles/owner-v1/time-bases/commands"),
        ("POST", "/api/uom-profiles/owner-v1/time-bases/operations/{id:guid}/close"),
        // SalesOrderDraftController
        ("POST", "/api/main/v1/sales-orders"),
        ("GET", "/api/main/v1/sales-orders/{orderId:guid}"),
        ("GET", "/api/main/v1/sales-orders/{orderId:guid}/draft"),
        ("POST", "/api/main/v1/sales-orders/{orderId:guid}/details/query"),
        ("PUT", "/api/main/v1/sales-orders/{orderId:guid}/draft"),
        ("POST", "/api/main/v1/sales-orders/{orderId:guid}/draft-cancellations"),
        ("POST", "/api/main/v1/sales-orders/command-results/query"),
        ("POST", "/api/main/v1/sales-orders/{orderId:guid}/draft/import-previews"),
        ("POST", "/api/main/v1/sales-orders/{orderId:guid}/draft/import-confirmations"),
    ];

    internal static readonly HashSet<HttpIdentity> Mes =
    [
        // MachineController
        ("POST", "/api/mes/machines/operations"),
        ("POST", "/api/mes/inspections/ipqc/resolutions"),
        ("POST", "/api/mes/inspections/ipqc/tasks"),
        ("POST", "/api/mes/inspections/ipqc/{root:guid}/tasks/{task:guid}/observations"),
        ("POST", "/api/mes/inspections/ipqc/{root:guid}/tasks/{task:guid}/observations/{observation:guid}/corrections"),
        ("POST", "/api/mes/inspections/ipqc/{root:guid}/tasks/{task:guid}/reviews"),
        ("POST", "/api/mes/inspections/ipqc/{root:guid}/tasks/{task:guid}/retest-proposals"),
        ("POST", "/api/mes/inspections/ipqc/{root:guid}/tasks/{task:guid}/retest-episodes"),
        ("POST", "/api/mes/inspections/ipqc/{root:guid}/tasks/{task:guid}/retest-episodes/{episode:guid}/rulings"),
        ("POST", "/api/mes/inspections/ipqc/{root:guid}/tasks/{task:guid}/result-sets"),
        // QualitySpecificationController
        ("POST", "/api/quality-specification/owner-v1/commands"),
        ("POST", "/api/quality-specification/owner-v1/operations/{id:guid}/close"),
        ("POST", "/api/quality-specification/owner-v1/source"),
        // ResourceAssignmentController
        ("POST", "/api/mes/resource-assignments/owner-v1/commands"),
        ("POST", "/api/mes/resource-assignments/owner-v1/operations/{id:guid}/close"),
        // ResourceCapabilityController
        ("POST", "/api/mes/resource-capabilities/owner-v1/{kind}/approvals"),
        ("POST", "/api/mes/resource-capabilities/owner-v1/{kind}/commands"),
        ("POST", "/api/mes/resource-capabilities/owner-v1/{kind}/operations/{id:guid}/close"),
        // ResourceSourceController
        ("POST", "/api/mes/resource-sources/owner-v1/{kind}/commands"),
        ("POST", "/api/mes/resource-sources/owner-v1/{kind}/operations/{id:guid}/close"),
        // ResourceTimeController
        ("POST", "/api/mes/resource-sources/owner-v1/{kind}/{id:guid}/time-values"),
        // ReturnQualityController
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/quality/inspections"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/quality/inspections/{inspectionId:guid}/decisions"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/quality/inspections/{inspectionId:guid}/observations"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/quality/inspections/{inspectionId:guid}/withdrawals"),
        ("POST", "/api/wms/rma/v1/quality/commands/query"),
        // SchedulingController
        ("POST", "/api/mes/scheduling/arrangement-batches/{id:guid}/continue"),
        ("POST", "/api/mes/scheduling/arrangement-batches/{id:guid}/stop"),
        ("POST", "/api/mes/scheduling/arrangement-previews"),
        ("POST", "/api/mes/scheduling/arrangement-previews/{id:guid}/apply"),
        ("POST", "/api/mes/scheduling/change-plans"),
        ("POST", "/api/mes/scheduling/change-plans/{id:guid}/apply"),
        ("POST", "/api/mes/scheduling/queue-plans/{id:guid}/apply"),
        ("POST", "/api/mes/scheduling/rebind-works/{id:guid}/continue"),
        ("POST", "/api/mes/scheduling/rebind-works/{id:guid}/migrate-queue"),
        ("POST", "/api/mes/scheduling/rebind-works/{id:guid}/reconcile"),
        ("POST", "/api/mes/scheduling/rebind-works/{id:guid}/stop"),
        ("POST", "/api/mes/scheduling/resources/{resource:guid}/queue-plans"),
        ("POST", "/api/mes/scheduling/simulation/board-sources"),
        ("POST", "/api/mes/scheduling/simulation/observations"),
        ("POST", "/api/mes/scheduling/simulation/planning-inputs"),
        ("POST", "/api/mes/scheduling/simulation/queue-execution-events"),
        ("POST", "/api/mes/scheduling/simulation/queues/{resource:guid}"),
        ("POST", "/api/mes/scheduling/simulation/rebind-sources"),
        ("POST", "/api/mes/scheduling/simulation/rebind-works/{id:guid}/conserve"),
        ("POST", "/api/mes/scheduling/simulation/rebind-works/{id:guid}/deliver"),
        ("POST", "/api/mes/scheduling/simulation/rebind-works/{id:guid}/execution-resolution"),
        ("POST", "/api/mes/scheduling/simulation/roots"),
        ("POST", "/api/mes/scheduling/works/{id:guid}/reconcile"),
        // WorkOrderController
        ("POST", "/api/mes/work-orders/operations"),
        ("POST", "/api/mes/work-orders/execution-intents/intake"),
        ("POST", "/api/mes/work-orders/execution-intents/intake/original"),
        ("POST", "/api/mes/work-orders/intake/{rootId:guid}/snapshots/{snapshotId:guid}/read"),
        ("POST", "/api/mes/work-orders/release"),
        ("POST", "/api/mes/work-orders/release/quality/prepare"),
        ("POST", "/api/mes/work-orders/release/resources/prepare"),
        ("POST", "/api/mes/work-orders/release/resources/claim"),
        ("POST", "/api/mes/work-orders/release/suspend"),
        ("POST", "/api/mes/work-orders/technical-copies/apply"),
    ];

    internal static readonly HashSet<HttpIdentity> Wms =
    [
        // InboundReceiptController 在原结果服务内执行同一当前读门与最终准入。
        ("POST", "/api/wms/inbound/v1/production-receipts"),
        ("GET", "/api/wms/inbound/v1/production-receipts/{id:guid}"),
        ("POST", "/api/wms/inbound/v1/production-receipts/{id:guid}/prepare"),
        ("GET", "/api/wms/inbound/v1/works/{id:guid}"),
        ("POST", "/api/wms/inbound/v1/receipt-results/query"),
        ("POST", "/api/wms/inbound/v1/purchase-receipts/{id:guid}/prepare"),
        ("POST", "/api/wms/inbound/v1/purchase-receipts/{id:guid}/post"),
        ("GET", "/api/wms/inbound/v1/purchase-receipts/{id:guid}/results/{permit:guid}"),
        // 采购来料检验由 IQC Owner 先复核当前披露，再处理版本和原键。
        ("GET", "/api/wms/qc-inspection/purchase/v1/sites"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/sources"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/sources/{receipt:guid}/{part:guid}"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/operations/{key:guid}"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/assignments"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/start"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/cancellations"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/sampling"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/measurements"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/measurement-batches"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/reviews"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/submissions"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/episodes"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/rulings"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/disposition"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/disposition/deliveries/{message:guid}"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/disposition/decisions/{decision:guid}/scope-proof"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/disposition/packets"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/disposition/reviews"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/disposition/decisions"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/reassessments/options"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/reassessments/versions/{revision:long}"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/reassessments/operations/{key:guid}"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/reassessments/check/{state}"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/reassessments/drafts"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/reassessments/validations"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/reassessments/freezes"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/reassessments/approvals"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/cycles"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/cycles/check"),
        ("GET", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/disposition/stock/{message:guid}"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/disposition/stock/{message:guid}/ingest"),
        ("POST", "/api/wms/qc-inspection/purchase/v1/tasks/{task:guid}/disposition/stock/{message:guid}/resume"),
        // InventoryIdentityController
        ("POST", "/api/inventory-identities/owner-v1/catalogue"),
        ("POST", "/api/inventory-identities/owner-v1/commands"),
        ("POST", "/api/inventory-identities/owner-v1/operations/{id:guid}/close"),
        // LocationControlController
        ("POST", "/api/wms/locations/{location:guid}/local-controls-v1/blocks"),
        ("POST", "/api/wms/locations/{location:guid}/local-controls-v1/operations/{id:guid}/close"),
        ("POST", "/api/wms/locations/{location:guid}/local-controls-v1/release-decisions"),
        ("POST", "/api/wms/locations/{location:guid}/local-controls-v1/releases"),
        // LocationDraftController
        ("POST", "/api/wms/warehouses/{warehouse:guid}/location-drafts-v1"),
        ("POST", "/api/wms/warehouses/{warehouse:guid}/location-drafts-v1/operations/{id:guid}/close"),
        // WarehouseController 的正式 Target Owner 入口
        ("POST", "/api/wms/warehouse/{warehouse:guid}/space-targets-v1/{target:guid}"),
        ("POST", "/api/wms/warehouse/{warehouse:guid}/space-targets-v1/{target:guid}/prechecks"),
        ("POST", "/api/wms/warehouse/{warehouse:guid}/space-adoptions-v1/{canonical:guid}/commands"),
        ("POST", "/api/wms/warehouse/{warehouse:guid}/space-adoptions-v1/{canonical:guid}/resolve"),
        ("POST", "/api/wms/warehouse/{warehouse:guid}/space-adoptions-v1/non-receipts"),
        ("POST", "/api/wms/warehouse/{warehouse:guid}/space-adoptions-v1/non-receipts/resolve"),
        ("GET", "/api/wms/warehouse/{warehouse:guid}/space-adoptions-v1/non-receipts/{operation:guid}"),
        // LocationHierarchyController
        ("POST", "/api/wms/warehouses/{warehouse:guid}/hierarchy-v1/commands"),
        ("POST", "/api/wms/warehouses/{warehouse:guid}/hierarchy-v1/operations/{id:guid}/close"),
        ("POST", "/api/wms/warehouses/{warehouse:guid}/hierarchy-v1/precheck"),
        // LocationRuleController
        ("POST", "/api/wms/locations/{location:guid}/rules-v1"),
        ("POST", "/api/wms/locations/{location:guid}/rules-v1/operations/{id:guid}/close"),
        ("PATCH", "/api/wms/locations/{location:guid}/rules-v1/{id:guid}"),
        ("POST", "/api/wms/locations/{location:guid}/rules-v1/{id:guid}/resolve"),
        ("POST", "/api/wms/locations/{location:guid}/rules-v1/{id:guid}/stock-assessment"),
        ("POST", "/api/wms/locations/{location:guid}/rules-v1/{id:guid}/withdraw"),
        // LocationRuleReferencesController
        ("POST", "/api/wms/warehouses/{warehouse:guid}/rule-references-v1/commands"),
        ("POST", "/api/wms/warehouses/{warehouse:guid}/rule-references-v1/operations/{id:guid}/close"),
        // LocationRuleReviewController
        ("POST", "/api/location-rule/owner-v1/review-binding-operations/{id:guid}/close"),
        ("POST", "/api/location-rule/owner-v1/review-business-grant-operations/{id:guid}/close"),
        ("POST", "/api/location-rule/owner-v1/review-operations/{id:guid}/close"),
        ("POST", "/api/location-rule/owner-v1/review-withdrawal-operations/{id:guid}/close"),
        ("POST", "/api/location-rule/owner-v1/{id:guid}/review-binding"),
        ("POST", "/api/location-rule/owner-v1/{id:guid}/review-business-grants"),
        ("POST", "/api/location-rule/owner-v1/{id:guid}/review-policies"),
        ("POST", "/api/location-rule/owner-v1/{id:guid}/review-submissions"),
        ("POST", "/api/location-rule/owner-v1/{id:guid}/review-submissions/{submission:guid}/withdraw"),
        ("POST", "/api/location-rule/owner-v1/{id:guid}/review-submissions/{submission:guid}/withdrawals/{previous:guid}/reauthorize"),
        // LocationRuleTimeController
        ("POST", "/api/location-rule/owner-v1/locations/{location:guid}/proposals/{id:guid}/time-evaluation"),
        // OperationalCatalogueController
        ("POST", "/api/operational-catalogue/v1/unit-conversion"),
        ("POST", "/api/operational-catalogue/v1/warehouses/{warehouse:guid}/capacity-metric"),
        // ReplenishPlanningController
        ("GET", "/api/wms/replenish/v1/orders/{id:guid}/source-demand"),
        ("GET", "/api/wms/replenish/v1/planning-operations/{key}"),
        ("GET", "/api/wms/replenish/v1/orders/{id:guid}/stock-operations/{key}"),
        ("POST", "/api/wms/replenish/v1/batches"),
        ("POST", "/api/wms/replenish/v1/orders"),
        ("PATCH", "/api/wms/replenish/v1/orders/{id:guid}"),
        ("POST", "/api/wms/replenish/v1/orders/{id:guid}/complete"),
        ("POST", "/api/wms/replenish/v1/orders/{id:guid}/dispatch"),
        ("POST", "/api/wms/replenish/v1/orders/{id:guid}/prepare"),
        ("POST", "/api/wms/replenish/v1/orders/{id:guid}/stop"),
        ("POST", "/api/wms/replenish/v1/orders/{id:guid}/transfer-approve"),
        ("POST", "/api/wms/replenish/v1/orders/{id:guid}/transfer-prepare"),
        ("POST", "/api/wms/replenish/v1/simulation/observations"),
        ("POST", "/api/wms/replenish/v1/simulation/stock-opening"),
        ("POST", "/api/wms/replenish/v1/suggestions"),
        // ReturnCorrectionController
        ("POST", "/api/wms/rma/v1/corrections/applications/{application:guid}/proposals"),
        ("POST", "/api/wms/rma/v1/corrections/applications/{application:guid}/proposals/{proposal:guid}/edit"),
        ("POST", "/api/wms/rma/v1/corrections/applications/{application:guid}/proposals/{proposal:guid}/{operation}"),
        ("POST", "/api/wms/rma/v1/corrections/commands/query"),
        // ReturnDispositionController
        ("POST", "/api/wms/rma/v2/dispositions/{kind}/applications/{application:guid}/works"),
        ("POST", "/api/wms/rma/v2/dispositions/{kind}/applications/{application:guid}/works/{work:guid}/commit"),
        ("POST", "/api/wms/rma/v2/dispositions/{kind}/applications/{application:guid}/works/{work:guid}/seal"),
        ("POST", "/api/wms/rma/v2/dispositions/{kind}/commands/query"),
        // RmaApplicationController
        ("POST", "/api/wms/rma/native-applications-v1"),
        ("POST", "/api/wms/rma/native-applications-v1/operations/{id:guid}/close"),
        ("POST", "/api/wms/rma/native-applications-v1/{id:guid}/submit"),
        // RmaCommercialController
        ("POST", "/api/wms/rma/v1/commercial/applications/{application:guid}/requests"),
        ("POST", "/api/wms/rma/v1/commercial/applications/{application:guid}/requests/{request:guid}/dispatch"),
        ("POST", "/api/wms/rma/v1/commercial/applications/{application:guid}/requests/{request:guid}/refresh"),
        ("POST", "/api/wms/rma/v1/commercial/commands/query"),
        // RmaFormalController
        ("POST", "/api/wms/rma/v1/applications"),
        ("PUT", "/api/wms/rma/v1/applications/{applicationId:guid}"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/authorization/decide"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/authorization/revoke"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/physical/registrations"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/physical/works/{workId:guid}/commit"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/physical/works/{workId:guid}/prepare"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/physical/works/{workId:guid}/seal"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/submit"),
        ("POST", "/api/wms/rma/v1/applications/{applicationId:guid}/withdrawals"),
        ("POST", "/api/wms/rma/v1/authorization/commands/query"),
        ("POST", "/api/wms/rma/v1/commands/query"),
        ("POST", "/api/wms/rma/v1/delivery-evidence/commands/query"),
        ("POST", "/api/wms/rma/v1/delivery-evidence/files/search"),
        ("POST", "/api/wms/rma/v1/delivery-evidence/record"),
        ("POST", "/api/wms/rma/v1/delivery-evidence/search"),
        ("POST", "/api/wms/rma/v1/delivery-evidence/withdrawals"),
        ("POST", "/api/wms/rma/v1/original-fulfilment-options/search"),
        ("POST", "/api/wms/rma/v1/physical/commands/query"),
        ("POST", "/api/wms/rma/v1/policies/commands/query"),
        ("POST", "/api/wms/rma/v1/policies/publish"),
        ("POST", "/api/wms/rma/v1/policies/read"),
        // 固定报表逐次在 Owner 事务内核报表、来源、聚合和导出权。
        ("GET", "/api/wms/report-center/analytics-v1/scope"),
        ("GET", "/api/wms/report-center/analytics-v1/contexts/{cut:guid}/{anchor:guid}"),
        ("POST", "/api/wms/report-center/analytics-v1/reports/{id:guid}"),
        ("GET", "/api/wms/report-center/analytics-v1/reports/{id:guid}"),
        ("POST", "/api/wms/report-center/analytics-v1/reports/{id:guid}/resolve"),
        ("POST", "/api/wms/report-center/analytics-v1/reports/{id:guid}/retire"),
        ("POST", "/api/wms/report-center/analytics-v1/reports/{id:guid}/resume"),
        ("POST", "/api/wms/report-center/analytics-v1/exports/{id:guid}"),
        ("GET", "/api/wms/report-center/analytics-v1/exports/{id:guid}"),
        ("POST", "/api/wms/report-center/analytics-v1/exports/{id:guid}/resolve"),
        ("POST", "/api/wms/report-center/analytics-v1/exports/{id:guid}/retire"),
        ("POST", "/api/wms/report-center/analytics-v1/exports/{id:guid}/resume"),
        ("GET", "/api/wms/report-center/analytics-v1/exports/{id:guid}/download"),
        // StockController
        ("POST", "/api/wms/stock/commands/v1/apply"),
        ("POST", "/api/wms/stock/commands/v1/move"),
        ("POST", "/api/wms/stock/commands/v2/apply"),
        ("POST", "/api/wms/stock/commands/v2/move"),
        ("GET", "/api/wms/stock/creation-context/{operation}"),
        ("GET", "/api/wms/stock/v1/pools/{poolId:guid}/availability"),
        ("POST", "/api/wms/stock/v1/history-snapshots"),
        ("GET", "/api/wms/stock/v1/history-snapshots/{cutId:guid}/pools/{poolId:guid}"),
        ("GET", "/api/wms/stock/v1/history-snapshots/{cutId:guid}/pools/{poolId:guid}/export"),
        // 补货订单上的库存回执由服务重新核对补货、调拨和库存原件的读权。
        ("GET", "/api/wms/stock/profile/v1/orders/{orderId:guid}/operations/{operation:guid}"),
        // StockTakeController
        ("POST", "/api/wms/stock-take/operations"),
        // TelemetryController
        ("POST", "/api/wms/specials/v1/automation/sensors/{stream:guid}/alarms/{alarm:guid}/ack"),
        ("POST", "/api/wms/specials/v1/automation/sensors/{stream:guid}/alarms/{alarm:guid}/close"),
        // ToolActualUsageController
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/actual-evidence"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/actual-recognition-policies"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/maintenance-occurrences/register"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/maintenance-recognition-policies"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/observations"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/observations/{observation:guid}/apply"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/observations/{observation:guid}/recognition-decisions"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/use-occurrences/register"),
        ("POST", "/api/wms/tool-actual-usage/v1/operations/{id:guid}/close"),
        // ToolApplicationControllerV2
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/approval-applications"),
        ("POST", "/api/wms/tool-application/v2/operations/{id:guid}/close"),
        // ToolDispositionApprovalController
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/approval-business-grants"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/approval-submissions"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/approval-submissions/{submission:guid}/withdraw"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/approval-submissions/{submission:guid}/withdrawals/{previous:guid}/reauthorize"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/disposition-policies"),
        ("POST", "/api/wms/tool-approval/v1/business-grant-operations/{id:guid}/close"),
        ("POST", "/api/wms/tool-approval/v1/operations/{id:guid}/close"),
        ("POST", "/api/wms/tool-approval/v1/withdrawal-operations/{id:guid}/close"),
        // ToolDispositionController
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/disposition-requests"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/new-use-blocks"),
        ("POST", "/api/wms/tool-disposition/v1/operations/{id:guid}/close"),
        // ToolInstanceController
        ("POST", "/api/wms/specials/v1/tools/operations/{id:guid}/close"),
        ("PUT", "/api/wms/specials/v1/tools/{id:guid}/profile"),
        // ToolMaintenanceController
        ("POST", "/api/master/tool-maintenance/v1/{id:guid}/{maintenance:guid}/assessments"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/maintenance"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/maintenance-policies"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/maintenance/{maintenance:guid}/complete"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/maintenance/{maintenance:guid}/reports"),
        ("POST", "/api/wms/specials/v1/tools/{id:guid}/maintenance/{maintenance:guid}/reset-applications"),
        ("POST", "/api/wms/tool-maintenance/v1/operations/{id:guid}/close"),
        // ToolRegistrationController
        ("POST", "/api/wms/specials/v1/tools"),
        ("POST", "/api/wms/specials/v1/tools/linked-registration"),
        ("POST", "/api/wms/specials/v1/tools/registration-operations/{id:guid}/close"),
        ("PUT", "/api/wms/specials/v1/tools/{id:guid}/linked-registration"),
        ("PUT", "/api/wms/specials/v1/tools/{id:guid}/registration"),
        // TransferEnvironmentController
        ("POST", "/api/wms/transfer/environment-v1/commands"),
        ("POST", "/api/wms/transfer/environment-v1/operations/{id:guid}/close"),
        // TransferManagedRequestController
        ("POST", "/api/wms/transfer/v1/requests"),
        ("POST", "/api/wms/transfer/v1/requests/{id:guid}/decisions/{actionCode}"),
        // TransferRequestController
        ("POST", "/api/wms/transfer/native-requests-v1"),
        ("POST", "/api/wms/transfer/native-requests-v1/operations/{id:guid}/close"),
        ("POST", "/api/wms/transfer/native-requests-v1/{id:guid}/decisions/{operation}"),
        ("POST", "/api/wms/transfer/native-requests-v1/{id:guid}/edit"),
        ("POST", "/api/wms/transfer/native-requests-v1/{id:guid}/stages"),
        ("POST", "/api/wms/transfer/native-requests-v1/{id:guid}/stages/{stage:guid}/close"),
        ("POST", "/api/wms/transfer/native-requests-v1/{id:guid}/stages/{stage:guid}/execute"),
        // TransferSourcesController
        ("POST", "/api/wms/transfer/sources-v1/product"),
        // WarehouseClockController
        ("POST", "/api/wms/warehouses/{warehouse:guid}/clock-policy-v1/commands"),
        ("POST", "/api/wms/warehouses/{warehouse:guid}/clock-policy-v1/operations/{id:guid}/close"),
        // WarehouseController
        ("PATCH", "/api/wms/warehouse/owner-v1/{kind}/{id:guid}/name"),
        ("POST", "/api/wms/warehouse/owner-v1/{kind}/{id:guid}/operations/{operation:guid}/close"),
        // WarehouseDraftController
        ("POST", "/api/wms/master/drafts-v1/operations/{id:guid}/close"),
        ("POST", "/api/wms/master/drafts-v1/warehouses"),
    ];
    internal static readonly HashSet<HttpIdentity> FinPeriodReads =
    [
        ("GET", "/api/fin/period"),
        ("GET", "/api/fin/period/{id:guid}"),
        ("GET", "/api/fin/period/{id:guid}/operations/{operationId:guid}"),
    ];

    internal static readonly Dictionary<string, (string Menu, string Action)> FinPeriodActionReads = new()
    {
        ["/api/fin/period/{id}/pre-close-check"] = ("fin-period", "close"),
    };

    internal static readonly HashSet<HttpIdentity> FinGlOwner =
    [
        ("GET", "/api/fin/gl/v1/options"),
        ("GET", "/api/fin/gl/v1/journals"),
        ("GET", "/api/fin/gl/v1/journals/{id:guid}"),
        ("GET", "/api/fin/gl/v1/journals/{id:guid}/revisions/{revision:long}"),
        ("GET", "/api/fin/gl/v1/master-selections"),
        ("GET", "/api/fin/gl/v1/events/{id:guid}"),
        ("GET", "/api/fin/gl/v1/sources"),
        ("GET", "/api/fin/gl/v1/sources/{id:guid}"),
        ("GET", "/api/fin/gl/v1/commands/{id:guid}"),
        ("POST", "/api/fin/gl/v1/journals"),
        ("POST", "/api/fin/gl/v1/journals/{id:guid}/revisions"),
        ("POST", "/api/fin/gl/v1/events/{id:guid}/prepare"),
        ("POST", "/api/fin/gl/v1/journals/{id:guid}/submit"),
        ("GET", "/api/fin/gl/v1/journals/{id:guid}/approval"),
        ("POST", "/api/fin/gl/v1/journals/{id:guid}/apply-decision"),
        ("POST", "/api/fin/gl/v1/journals/{id:guid}/withdraw"),
    ];

    internal static readonly HashSet<HttpIdentity> FinGlServiceOwner =
    [
        ("GET", "/internal/finance-gl/sources/v1/{transportEventId:guid}"),
        ("POST", "/internal/finance-gl/sources/v1"),
    ];

    internal static readonly HashSet<HttpIdentity> FinGlApprovalService =
    [
        ("POST", "/internal/finance-gl/approval-results/v2"),
        ("GET", "/internal/finance-gl/approval-results/v2/{eventId:guid}"),
        ("GET", "/internal/finance-gl/approval-application-streams/{stream:guid}/result"),
        ("GET", "/internal/finance-gl/approval-application-streams/{stream:guid}/receipts"),
    ];

    internal static readonly HashSet<HttpIdentity> FinBudgetActualReportOwner =
    [
        ("POST", "/api/fin/budget/v1/actual-copy-snapshots"),
        ("GET", "/api/fin/budget/v1/actual-copy-snapshots/{snapshot:guid}"),
        ("POST", "/api/fin/budget/v1/budgets/{root:guid}/copy-mapping-proposals"),
        ("GET", "/api/fin/budget/v1/budgets/{root:guid}/copy-mapping-proposals/{mapping:guid}"),
    ];

    // 版本创建、明细和原键恢复在涉及实际复制原件时，由 Owner 另核预算报告动作。
    internal static readonly HashSet<HttpIdentity> FinBudgetApprovalService =
    [
        ("POST", "/internal/finance-budget/approval-results/v2"),
        ("GET", "/internal/finance-budget/approval-results/v2/{eventId:guid}"),
        ("GET", "/internal/finance-budget/approval-application-streams/{stream:guid}/result"),
        ("GET", "/internal/finance-budget/approval-application-streams/{stream:guid}/receipts"),
    ];

    internal static readonly HashSet<HttpIdentity> FinBudgetDraftOwner =
    [
        ("GET", "/api/fin/budget/v1/versions/{version:guid}/approval"),
        ("POST", "/api/fin/budget/v1/versions/{version:guid}/submit"),
        ("POST", "/api/fin/budget/v1/versions/{version:guid}/withdraw"),
        ("POST", "/api/fin/budget/v1/versions/{version:guid}/activate"),
        ("GET", "/api/fin/budget/v1/options"),
        ("GET", "/api/fin/budget/v1/creation-contexts"),
        ("GET", "/api/fin/budget/v1/budgets"),
        ("POST", "/api/fin/budget/v1/budgets"),
        ("GET", "/api/fin/budget/v1/budgets/{root:guid}/versions"),
        ("POST", "/api/fin/budget/v1/budgets/{root:guid}/versions"),
        ("GET", "/api/fin/budget/v1/versions/{version:guid}/context"),
        ("GET", "/api/fin/budget/v1/versions/{version:guid}/lines"),
        ("GET", "/api/fin/budget/v1/master-selections"),
        ("POST", "/api/fin/budget/v1/versions/{version:guid}/revisions"),
        ("POST", "/api/fin/budget/v1/versions/{version:guid}/discard"),
        ("POST", "/api/fin/budget/v1/versions/{version:guid}/lines"),
        ("PUT", "/api/fin/budget/v1/versions/{version:guid}/lines/{line:guid}"),
        ("POST", "/api/fin/budget/v1/versions/{version:guid}/lines/{line:guid}/discard"),
        ("GET", "/api/fin/budget/v1/import-template"),
        ("POST", "/api/fin/budget/v1/versions/{version:guid}/import-previews"),
        ("GET", "/api/fin/budget/v1/versions/{version:guid}/import-previews/{preview:guid}"),
        ("POST", "/api/fin/budget/v1/versions/{version:guid}/imports"),
        .. FinBudgetActualReportOwner,
        ("GET", "/api/fin/budget/v1/commands/{route}/{id:guid}"),
        ("GET", "/api/fin/budget/v1/commands/{id:guid}"),
    ];

    internal static readonly HashSet<HttpIdentity> FinCreditOwner =
    [
        ("GET", "/api/fin/credit/v1/options"),
        ("GET", "/api/fin/credit/v1/policies/effective"),
        ("GET", "/api/fin/credit/v1/bindings/uses"),
        ("GET", "/api/fin/credit/v1/partners/{bpId}/credit-context"),
        ("GET", "/api/fin/credit/v1/orders/{orderId}/credit-context"),
        ("GET", "/api/fin/credit/v1/partners/{bpId}/adoption-manifest"),
        ("POST", "/api/fin/credit/v1/evaluations"),
        ("GET", "/api/fin/credit/v1/evaluations/{id}"),
        ("GET", "/api/fin/credit/v1/commands/{commandId}"),
        ("POST", "/api/fin/credit/v1/reservations"),
        ("GET", "/api/fin/credit/v1/reservations/{id}"),
        ("POST", "/api/fin/credit/v1/reservations/{id}/release"),
        ("POST", "/api/fin/credit/v1/exceptions"),
        ("GET", "/api/fin/credit/v1/exceptions/{id}"),
        ("POST", "/api/fin/credit/v1/exceptions/{id}/decisions"),
        ("POST", "/api/fin/credit/v1/exceptions/{id}/revoke"),
        ("POST", "/api/fin/credit/v1/admin/cutover/{step}"),
    ];
}
