using System.Net;
using System.Text.Json;
using CP6.Entity.DomainModels.Erp;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Fx_use_original_follows_current_order_menu_and_query_definition()
    {
        // 菜单开关在同一数据库内跨租户共享，因此使用独立数据库。
        await using var harness = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        await GrantOrderWrites(harness);
        var board = await FxSetup(harness, "fx-use-order-read", transactionPurpose: true);
        await using var host = board.Host;
        const string department = "SIM-SALES";
        const string purpose = "TRANSACTION_FREEZE";
        harness.Db.BusinessPartners.Add(new BusinessPartner { BpCd = "C", BpName = "模拟客户", CurrencyCd = "USD", BaseCd = department });
        await harness.Db.SaveChangesAsync();
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.consumer_registrations VALUES ({harness.Tenant},{board.Ledger},{Guid.NewGuid()},
              'order-create',{department},{board.Policy},{purpose},1,true)
            """);
        await FxPublish(board, await FxCreate(board, "SIM-A", purpose: purpose));
        var selection = await board.Maker.Write("/use-selections", new
        {
            policyId = board.Policy, baseCurrency = "CNY", quoteCurrency = "USD", purpose,
            rateType = "SIM-RATE", businessDate = GlBusinessDay, path = "DIRECT"
        });
        var cookies = await Login(host, harness);
        var body = NewOrder(department);
        body.OrderDate = GlBusinessDay.ToDateTime(TimeOnly.MinValue);
        var command = Guid.NewGuid();
        using var create = OperationsRequest(cookies, HttpMethod.Post, "api/orders", body);
        create.Headers.Add("X-Finance-Context", board.Maker.Context.ToString("D"));
        create.Headers.Add("X-Fx-Selection", selection.GetProperty("resolutionId").GetGuid().ToString("D"));
        create.Headers.Add("X-Operation-Key", command.ToString("D"));
        create.Headers.Add("X-Fx-Effect-Key", Guid.NewGuid().ToString("D"));
        using var created = await host.Send(create);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());

        var presentPath = $"/order-uses/{command:D}";
        var missingPath = $"/order-uses/{Guid.NewGuid():D}";
        var original = await board.Maker.Read(presentPath);
        Assert.Equal("USED", original.GetProperty("kind").GetString());
        var orderNo = original.GetProperty("receipt").GetProperty("result").GetProperty("businessKey").GetString();
        var orderPath = $"api/orders/{orderNo}";
        using (var order = await host.Send(BoundRequest(cookies, orderPath)))
            Assert.True(order.IsSuccessStatusCode, await order.Content.ReadAsStringAsync());

        using var missing = await board.Maker.Send(HttpMethod.Get, missingPath);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var expected = await missing.Content.ReadAsByteArrayAsync();
        using var error = JsonDocument.Parse(expected);
        Assert.Equal("NOT_FOUND_OR_NOT_VISIBLE", error.RootElement.GetProperty("message").GetString());

        var menu = harness.Db.Sys_Menus.Where(m => m.MenuKey == "erp-order");
        var menuId = await menu.Select(m => m.MenuId).SingleAsync();
        var definition = harness.Db.Sys_MenuActions.Where(a => a.MenuId == menuId && a.ActionCode == "query");
        var query = await definition.AsNoTracking().SingleAsync();

        Assert.Equal(1, await menu.ExecuteUpdateAsync(set => set.SetProperty(m => m.Enable, false)));
        await AssertDenied();
        Assert.Equal(1, await menu.ExecuteUpdateAsync(set => set.SetProperty(m => m.Enable, true)));
        await AssertRestored();

        Assert.Equal(1, await definition.ExecuteDeleteAsync());
        await AssertDenied();
        harness.Db.Sys_MenuActions.Add(query);
        await harness.Db.SaveChangesAsync();
        await AssertRestored();

        async Task AssertDenied()
        {
            Assert.True(await harness.Db.Sys_RoleActions.AnyAsync(a => a.RoleId == 72 && a.MenuId == menuId && a.ActionCode == "query"));
            using var order = await host.Send(BoundRequest(cookies, orderPath));
            Assert.Equal(HttpStatusCode.Forbidden, order.StatusCode);
            foreach (var path in new[] { presentPath, missingPath })
            {
                using var response = await board.Maker.Send(HttpMethod.Get, path);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                Assert.Equal(expected, await response.Content.ReadAsByteArrayAsync());
            }
        }

        async Task AssertRestored()
        {
            using var order = await host.Send(BoundRequest(cookies, orderPath));
            Assert.True(order.IsSuccessStatusCode, await order.Content.ReadAsStringAsync());
            Assert.Equal(original.GetRawText(), (await board.Maker.Read(presentPath)).GetRawText());
        }
    }
}
