using System.Security.Claims;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace CP6.ErpIntegration.SqlTests;

// 只为关系库处理器和重放场景准备预登记权限，沿用原伙伴创建、绑定和报价入口。
internal static class ErpReplayPostgreSqlSetup
{
    private const string Resource = "erp-business-partner";

    public static async Task RegisterPartnerAsync(ErpScenario scenario)
    {
        await using var db = scenario.Db();
        Assert.True(db.Database.IsNpgsql());
        DataScopeRegistry.Register(Resource, "业务伙伴", [1, 2, 3, 4, 5], 1);
        FieldRegistry.Register(Resource, new FieldRegistry.Field("BpName", "伙伴名称"));
        AuthorizationCatalogV1.Seal();

        const int role = 72;
        var actor = Guid.NewGuid();
        var menu = await db.Sys_Menus.SingleOrDefaultAsync(x => x.MenuKey == Resource);
        if (menu is null)
        {
            menu = new() { MenuId = 212, MenuKey = Resource, MenuName = "业务伙伴" };
            db.Sys_Menus.Add(menu);
        }
        if (!await db.Sys_MenuActions.AnyAsync(x => x.MenuId == menu.MenuId && x.ActionCode == "add"))
            db.Sys_MenuActions.Add(new() { MenuId = menu.MenuId, ActionCode = "add", ActionName = "新增" });
        db.Sys_Roles.Add(new() { RoleId = role, RoleName = "伙伴预登记", Enable = true });
        db.Sys_Users.Add(new() { Id = actor, UserName = "erp-staff", RoleId = role, Enable = true });
        db.Sys_RoleActions.Add(new() { RoleId = role, MenuId = menu.MenuId, ActionCode = "add" });
        db.Sys_RoleDataScopes.Add(new() { RoleId = role, ResourceKey = Resource, ScopeType = 1 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, actor.ToString("D")),
            new Claim("tenant_id", scenario.Tenant.ToString("D"))
        ], "test");
        var http = new ActorContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } };
        var owner = new OperationsOwnerV1(db, http, _ => Task.FromResult(actor));
        await new BusinessPartnerService(db, owner).CreateAsync(new()
        {
            BpCd = scenario.PartnerKey, BpName = "ERP SQL customer", BaseCd = "B01", CustomerFlg = true,
            AccountsReceivableCd = "AR001", SalesStaffCd = "S01", BusinessStaffCd = "S02"
        }, "erp-staff", preRegister: true);
        var partner = await db.BusinessPartners.SingleAsync(x => x.BpCd == scenario.PartnerKey);
        Assert.Equal(0, partner.Status);
        Assert.Equal("erp-staff", partner.Creator);
        Assert.Equal(8, ErpScenario.Version(partner).Length);
        await new ErpCommerceAuthority(db, scenario.Clock).SetBusinessPartnerProfileAsync(scenario.PartnerKey,
            new(ErpScenario.Version(partner), scenario.Account, "JPY", false), "erp-staff");
    }

    public static async Task<ErpOrderRequested> ReadyOrderAsync(ErpScenario scenario)
    {
        await RegisterPartnerAsync(scenario);
        await scenario.ConsumeAsync(scenario.Envelope(scenario.PartnerRequest()));
        return await scenario.NewAcceptedQuotationAsync();
    }

    private sealed class ActorContext : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }
}
