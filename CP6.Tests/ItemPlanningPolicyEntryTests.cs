using CP6.WebApi.Controllers.Plan;
using Microsoft.AspNetCore.Mvc;

namespace CP6.Tests;

public sealed class ItemPlanningPolicyEntryTests
{
    [Fact]
    public async Task Legacy_http_writers_leave_original_policy_unchanged()
    {
        await using var db = TestHelper.CreateInMemoryContext();
        var service = new ItemPlanningPolicyService(db);
        var original = new Plan_ItemPlanningPolicy { ItemCd = "SIMULATED-LEGACY", SafetyStock = 15m };
        await service.UpsertAsync(original, "规划测试");
        var controller = new ItemPlanningPolicyController(service);

        Assert.Equal(410, Assert.IsAssignableFrom<ObjectResult>(await controller.Upsert(
            new Plan_ItemPlanningPolicy { ItemCd = original.ItemCd, SafetyStock = 99m })).StatusCode);
        Assert.Equal(410, Assert.IsAssignableFrom<ObjectResult>(await controller.Delete(original.ItemCd)).StatusCode);

        Assert.Equal(15m, (await service.GetPolicyAsync(original.ItemCd)).SafetyStock);
        Assert.False(original.IsDeleted);
    }
}
