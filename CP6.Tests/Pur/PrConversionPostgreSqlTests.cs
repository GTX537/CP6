using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [Fact]
    public void WP07_02e_A1_no_implicit_convert_or_unscoped_routes()
    {
        const string prefix="/api/pur/pr/v1/requests/{prId:guid}/";
        var endpoints=typeof(PrSourceController).GetMethods().SelectMany(m=>m.GetCustomAttributes(false)
            .OfType<HttpMethodAttribute>()).SelectMany(a=>a.HttpMethods.Select(v=>(v,a.Template))).ToArray();
        Assert.Contains(("POST",prefix+"commercial-resolutions/search"),endpoints);
        Assert.Contains(("GET",prefix+"commercial-resolutions/{resolutionId:guid}"),endpoints);
        Assert.Contains(("POST",prefix+"conversion-previews"),endpoints);
        Assert.Contains(("POST",prefix+"conversion-previews/check"),endpoints);
        Assert.Contains(("POST",prefix+"conversion-batches"),endpoints);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_A2_legacy_convert_never_grants_prepare_or_commercial_read()
    {
        await using var h=await Seed();
        await ConfigurePr(h);
        await EnableMovement(h);
        var menu=await h.Db.Sys_Menus.SingleAsync(m=>m.MenuKey=="pur-pr");
        foreach(var action in new[]{"convert.prepare","commercial.read","convert.execute","convert.recover"})
        {
            Assert.True(await h.Db.Sys_MenuActions.AnyAsync(m=>m.MenuId==menu.MenuId && m.ActionCode==action));
            Assert.False(await h.Db.Sys_RoleActions.AnyAsync(m=>m.MenuId==menu.MenuId && m.ActionCode==action));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_D1_forward_preserves_approval_and_source_originals()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20270119100000_PurchaseRequestMovementsV1");
        await using var h=await SeedForDatabase(database);
        var x=await PrepareDecision(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        Assert.Equal("APPLIED",(await x.Apply(raw)).GetProperty("application").GetString());
        async Task<string[]> Originals()
        {
            var rows=new List<string>();
            foreach(var table in new[]{"pr_heads","pr_revisions","pr_lines","pr_shares","pr_assignments","pr_roots",
                "pr_application_receipts","pr_decision_inbox","pr_submissions","pr_outbox","pr_changes","operations"})
            {
                var sql=$"SELECT encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') AS \"Value\" FROM cp6_main_owner_v1.{table} t ORDER BY 1";
                rows.AddRange(await h.Db.Database.SqlQueryRaw<string>(sql).ToArrayAsync());
            }
            return rows.ToArray();
        }
        var before=await Originals();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before,await Originals());
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_main_owner_v1.pr_conversion_previews') IS NOT NULL AND
                to_regclass('cp6_main_owner_v1.pr_conversion_control') IS NOT NULL AS "Value"
            """).SingleAsync());
    }
}
