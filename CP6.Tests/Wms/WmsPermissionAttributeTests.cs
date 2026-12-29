using System.Reflection;
using static CP6.Tests.PermissionHttpEndpoints;
using System.Text.RegularExpressions;
using CP6.Core.Auth;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Mvc;

namespace CP6.Tests.Wms;

/// <summary>检查 WMS 已采用的声明、服务内判权和各读入口所需的动作。</summary>
public class WmsPermissionAttributeTests
{
    private static readonly Regex MenuPattern =
        new("^wms-[a-z0-9-]+$", RegexOptions.Compiled);

    private static readonly HashSet<string> ActionVocabulary = new()
    {
        "view", "query", "add", "edit", "del",
        "adjust", "move",
        "confirm", "cancel", "submit", "approve",
        "allocate", "pick", "ship", "post",
        "count", "generate", "execute",
        "resolve", "dismiss",
        "ingest", "simulate",
        "open", "mix",
        "recall",
        "dispatch", "start", "complete", "fail",
        "receive",
        "dispose",
        "calculate",
        "reserve", "use",
        "event", "judge",
        "scan",
        "maintenance",
        "set",
        "consume", "slit",
        "lend", "return", "expire",
        "analyze", "inspect", "close",
        "assign", "claim",
        "pause", "release", "takeover", "exception",
        "barcode-manage", "device-manage", "analytics",
        "serial-manage", "lpn-manage",
        "label-manage", "label-print",
    };

    private static readonly HashSet<string> ReadOnlyActionVocabulary = new()
    {
        "view", "query",
        "barcode-manage",
        "device-manage",
        "analytics",
        "label-manage",
        "label-print",
    };

    private static IEnumerable<Type> WmsControllers =>
        typeof(StockController).Assembly.GetTypes()
            .Where(t => t.Namespace == "CP6.WebApi.Controllers.Wms"
                        && typeof(ControllerBase).IsAssignableFrom(t)
                        && !t.IsAbstract)
            .OrderBy(t => t.Name);

    private static IEnumerable<MethodInfo> ActionMethods(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName);

    private static (string menu, string action)? ReadPermission(MethodInfo method)
    {
        var data = CustomAttributeData.GetCustomAttributes(method)
            .FirstOrDefault(attribute => attribute.AttributeType == typeof(RequirePermissionAttribute));
        if (data is null)
        {
            return null;
        }

        var arguments = data.ConstructorArguments;
        return ((string)arguments[0].Value!, (string)arguments[1].Value!);
    }

    [Fact]
    public void WmsControllers_AreDiscovered()
    {
        string[] expected =
        [
            nameof(BarcodeAliasesController), nameof(BarcodeProfilesController), nameof(CarrierController),
            nameof(ClientDeviceAdminController), nameof(CrossDockController), nameof(ExpiryController),
            nameof(InboundOrderController), nameof(InboundReceiptController), nameof(InkController),
            nameof(InventoryIdentityController), nameof(IotMonitorController), nameof(KittingController),
            nameof(LabelJobsController), nameof(LocationControlController), nameof(LocationDraftController),
            nameof(LocationHierarchyController), nameof(LocationRuleController), nameof(LocationRuleReferencesController),
            nameof(LocationRuleReviewController), nameof(LocationRuleTimeController), nameof(LotTraceController),
            nameof(LpnsController), nameof(MaterialShortageController), nameof(MobileController),
            nameof(MobileTasksV1Controller), nameof(MobileTasksV2Controller), nameof(OperationalCatalogueController),
            nameof(OutboundOrderController), nameof(OutboundRoutingController), nameof(PalletController),
            nameof(PaperRollController), nameof(PlateMoldController), nameof(QcInspectionController),
            nameof(RemnantController), nameof(ReplenishController), nameof(ReplenishPlanningController),
            nameof(ReportCenterController), nameof(ReturnCorrectionController), nameof(ReturnDispositionController),
            nameof(RmaApplicationController), nameof(RmaCommercialController), nameof(RmaController),
            nameof(RmaFormalController), nameof(SampleStockController), nameof(SerialsController),
            nameof(ShippingController), nameof(SlottingController), nameof(StockController),
            nameof(StockDwellController), nameof(StockQcController), nameof(StockTakeController),
            nameof(TaskAnalyticsController), nameof(TelemetryController), nameof(ToolActualUsageController), nameof(ToolApplicationControllerV2),
            nameof(ToolDispositionApprovalController), nameof(ToolDispositionController), nameof(ToolInstanceController),
            nameof(ToolMaintenanceController), nameof(ToolRegistrationController), nameof(TransferEnvironmentController),
            nameof(TransferManagedRequestController), nameof(TransferRequestController), nameof(TransferSourcesController), nameof(VmiController),
            nameof(WarehouseClockController), nameof(WarehouseController), nameof(WarehouseDraftController),
            nameof(WcsTaskController), nameof(WmsDashboardController), nameof(WmsFeatureFlagChangesController),
            nameof(WmsFeatureFlagsController),
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), WmsControllers.Select(type => type.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryMutatingAction_HasRequirePermission_WithConventionalKey()
    {
        var ownerMethods = OwnerPermissionRoutes.CheckedMethods(WmsControllers, OwnerPermissionRoutes.Wms);
        var offenders = new List<string>();
        foreach (var controller in WmsControllers)
        foreach (var method in ActionMethods(controller).Where(IsMutating))
        {
            if (ownerMethods.Contains(method)) continue;
            var permission = ReadPermission(method);
            if (permission is null)
            {
                offenders.Add(
                    $"{controller.Name}.{method.Name}: mutating action is missing RequirePermission");
                continue;
            }

            if (!MenuPattern.IsMatch(permission.Value.menu))
            {
                offenders.Add(
                    $"{controller.Name}.{method.Name}: menu '{permission.Value.menu}' does not match ^wms-[a-z0-9-]+$");
            }

            if (!ActionVocabulary.Contains(permission.Value.action))
            {
                offenders.Add(
                    $"{controller.Name}.{method.Name}: action '{permission.Value.action}' is not in the permission vocabulary");
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Mutating WMS actions have missing or invalid permissions.\n"
            + string.Join("\n", offenders));
    }

    [Fact]
    public void ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent()
    {
        var ownerMethods = OwnerPermissionRoutes.CheckedMethods(WmsControllers, OwnerPermissionRoutes.Wms);
        var specialReads = OwnerPermissionRoutes.ReadActions(WmsControllers, new()
        {
            ["/api/wms/stock-take/creation-context"] = ("wms-stocktake", "add"),
            ["/api/wms/report-center/monthly-stock/csv"] = ("wms-report-center", "export"),
            ["/api/wms/report-center/abc-analysis/csv"] = ("wms-report-center", "export"),
            ["/api/wms/report-center/dead-stock/csv"] = ("wms-report-center", "export"),
            ["/api/wms/report-center/inbound-history/csv"] = ("wms-report-center", "export"),
            ["/api/wms/report-center/outbound-history/csv"] = ("wms-report-center", "export"),
        });
        var offenders = new List<string>();
        foreach (var controller in WmsControllers)
        foreach (var method in ActionMethods(controller))
        {
            var readOnly = IsGet(method) && !IsMutating(method);
            var permission = ReadPermission(method);
            if (readOnly && ownerMethods.Contains(method)) continue;
            if (readOnly && specialReads.TryGetValue(method, out var specialPermission))
            {
                Assert.Equal(specialPermission, permission);
                continue;
            }
            var ownerResource = controller == typeof(InboundOrderController) ? "wms-inbound-order"
                : controller == typeof(InboundReceiptController) ? "wms-inbound-receipt"
                : controller == typeof(OutboundOrderController) ? "wms-outbound-order"
                : controller == typeof(StockController) ? "wms-stock"
                : controller == typeof(StockTakeController) ? "wms-stocktake"
                : controller == typeof(WmsDashboardController) ? "wms-dashboard" : null;
            if(readOnly && ownerResource != null) Assert.Equal((ownerResource,"query"),permission);
            if (readOnly
                && permission is not null
                && !ReadOnlyActionVocabulary.Contains(permission.Value.action))
            {
                offenders.Add(
                    $"{controller.Name}.{method.Name}: GET permission '{permission.Value.action}' is not an approved read permission");
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Read-only GET actions must declare an approved read or management permission.\n"
            + string.Join("\n", offenders));
    }
}
