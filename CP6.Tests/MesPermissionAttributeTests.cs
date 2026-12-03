using System.Reflection;
using static CP6.Tests.PermissionHttpEndpoints;
using System.Text.RegularExpressions;
using CP6.Core.Auth;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.Tests;

/// <summary>检查 MES 写权限、事务内 Owner 判权、创建准入和独立的查询与导出权限。</summary>
public class MesPermissionAttributeTests
{
    /// <summary>menu 键约定：mes- 前缀 + 小写字母数字连字符。</summary>
    private static readonly Regex MenuPattern = new("^mes-[a-z0-9-]+$", RegexOptions.Compiled);

    private static readonly HashSet<string> ActionVocabulary = new()
    {
        "add", "edit", "del", "issue", "start", "suspend", "complete", "report",
        "status", "downtime", "recalculate", "reschedule", "arrange", "query", "export"
    };

    private static IEnumerable<Type> MesControllers =>
        typeof(WorkOrderController).Assembly.GetTypes()
            .Where(t => t.Namespace == "CP6.WebApi.Controllers.Mes"
                        && typeof(ControllerBase).IsAssignableFrom(t)
                        && !t.IsAbstract)
            .OrderBy(t => t.Name);

    private static IEnumerable<MethodInfo> ActionMethods(Type t) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName);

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
    public void MesControllers_AreDiscovered()
    {
        // 按控制器类型核对发现集合，保证已审查的入口仍在扫描范围内。
        string[] expected =
        [
            nameof(DefectRecordController), nameof(MachineController), nameof(MesDashboardController),
            nameof(OeeController), nameof(PlanAchievementController), nameof(PlanningBoardController),
            nameof(ProcessCostRateController), nameof(ProductionResultController), nameof(QualityInspectionController),
            nameof(QualitySpecificationController), nameof(ResourceAssignmentController), nameof(ResourceCapabilityController),
            nameof(ResourceSourceController), nameof(ResourceTimeController), nameof(ReturnQualityController),
            nameof(SchedulingController), nameof(WorkCenterController), nameof(WorkOrderController),
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), MesControllers.Select(type => type.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryNonGetAction_IsGuarded_WithConventionalKey()
    {
        var ownerMethods = OwnerPermissionRoutes.CheckedMethods(MesControllers, OwnerPermissionRoutes.Mes);
        var methods=MesControllers.SelectMany(c=>ActionMethods(c).Where(IsMutating).Select(m=>(c,m))).ToArray();
        Assert.NotEmpty(methods);
        foreach(var (c,m) in methods)
        {
            if (ownerMethods.Contains(m)) continue;
            var permission=ReadPermission(m);
            Assert.True(permission!=null,$"{Key(c,m)} requires its own action");
            Assert.Matches(MenuPattern,permission!.Value.menu);
            Assert.Contains(permission.Value.action,ActionVocabulary);
        }
    }

    [Fact]
    public void AchievementReadPosts_RequireIndependentQueryAndExport()
    {
        Assert.Equal(("mes-plan-achievement","query"),ReadPermission(typeof(PlanAchievementController).GetMethod("Summary")!));
        Assert.Equal(("mes-plan-achievement","export"),ReadPermission(typeof(PlanAchievementController).GetMethod("ExportCsv")!));
    }

    [Fact]
    public void AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged()
    {
        var creationContexts = OwnerPermissionRoutes.ReadActions(MesControllers, new()
        {
            ["/api/mes/machines/creation-context"] = ("mes-machine", "add"),
            ["/api/mes/work-orders/creation-context"] = ("mes-work-order", "add"),
        });
        // Adopted service Owners require explicit query; untouched legacy endpoints retain their historical contract.
        var offenders = new List<string>();
        foreach (var c in MesControllers)
        foreach (var m in ActionMethods(c))
        {
            var readOnly = IsGet(m) && !IsMutating(m);
            if (readOnly && creationContexts.TryGetValue(m, out var creationPermission))
            {
                Assert.Equal(creationPermission, ReadPermission(m));
                continue;
            }
            if (readOnly && (c == typeof(WorkCenterController) || c == typeof(ProcessCostRateController)))
            {
                var menu = c == typeof(WorkCenterController) ? "mes-work-center" : "mes-process-cost-rate";
                Assert.Equal((menu, "query"), ReadPermission(m));
                continue;
            }
            if(c==typeof(WorkOrderController) && readOnly)
            {
                Assert.Equal(("mes-work-order","query"),ReadPermission(m));
                continue;
            }
            if(c==typeof(ProductionResultController) && readOnly)
            {
                Assert.Equal(("mes-production-result","query"),ReadPermission(m));
                continue;
            }
            if(c==typeof(MesDashboardController) && readOnly)
            {
                Assert.Equal(("mes-dashboard","query"),ReadPermission(m));
                continue;
            }
            if(c==typeof(DefectRecordController) && readOnly)
            {
                Assert.Equal(("mes-defect","query"),ReadPermission(m));
                continue;
            }
            if(c==typeof(QualityInspectionController) && readOnly)
            {
                Assert.Equal(("mes-quality-inspection","query"),ReadPermission(m));
                continue;
            }
            if(c==typeof(MachineController) && readOnly)
            {
                Assert.Equal(("mes-machine","query"),ReadPermission(m));
                continue;
            }
            if(c==typeof(OeeController) && readOnly)
            {
                Assert.Equal(("mes-oee","query"),ReadPermission(m));
                continue;
            }
            if(c==typeof(PlanningBoardController) && readOnly)
            {
                Assert.Equal(("mes-planning-board","query"),ReadPermission(m));
                continue;
            }
            if (readOnly && ReadPermission(m) != null)
                offenders.Add($"{Key(c, m)}：只读 GET 端点误贴 [RequirePermission]");
        }
        Assert.True(offenders.Count == 0, "只读端点误贴权限点:\n" + string.Join("\n", offenders));
    }
}
