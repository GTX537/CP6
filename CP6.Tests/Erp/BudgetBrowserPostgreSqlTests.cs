using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [OaNativeBrowserPostgresFact]
    public async Task WP1113_actual_browser_displays_OA_and_activates_only_by_explicit_request()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness);
        await BudgetVote(harness, fixture, "approve");
        await DeliverBudgetDecision(harness, fixture);
        var db = harness.Db;
        foreach (var (key, route, actions) in new (string, string, string[])[]
        {
            ("fin-budget", "/fin/budget", ["view", "activate", "submit", "review-withdraw"]),
            ("fin-account", "/fin/account", ["view"]),
            ("fin-journal", "/fin/journal", ["view"]),
            ("fin-period", "/fin/period", ["view"]),
            ("oa-inbox", "/oa/inbox", ["view", "query"]),
        })
        {
            var menu = await db.Sys_Menus.SingleAsync(item => item.MenuKey == key);
            menu.RoutePath = route;
            menu.Enable = true;
            if (!await db.Sys_RoleMenus.AnyAsync(item => item.RoleId == 72 && item.MenuId == menu.MenuId))
                db.Sys_RoleMenus.Add(new() { RoleId = 72, MenuId = menu.MenuId });
            if (!await db.Sys_RoleDataScopes.AnyAsync(item => item.RoleId == 72 && item.ResourceKey == key))
                db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = key, ScopeType = 5 });
            await db.SaveChangesAsync();
            foreach (var action in actions)
                if (!await db.Sys_RoleActions.AnyAsync(item => item.RoleId == 72 && item.MenuId == menu.MenuId && item.ActionCode == action))
                    await GrantLegacyAuthorityAction(harness, key, action);
        }
        var simulated = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "a!";
        var actor = await db.Sys_Users.SingleAsync(item => item.Id == harness.User);
        actor.Password = new BCryptPasswordHasher().Hash(simulated);
        await db.SaveChangesAsync();
        var settings = GlHostSettings();
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D");
        await using var host = await AuthenticationApiProcess.Start(db.Database.GetConnectionString()!, settings);
        var web = Environment.GetEnvironmentVariable("CP6_OA_BROWSER_WEB_ROOT")!;
        var outputRoot = Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!, "budget-browser");
        Directory.CreateDirectory(outputRoot);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("CP6_OA_BROWSER_NODE")!)
        {
            WorkingDirectory = web, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine(web, "scripts", "budget-approval-browser.mjs"));
        start.Environment["VITE_API_TARGET"] = host.Origin.ToString();
        using var child = Process.Start(start) ?? throw new InvalidOperationException("BUDGET_BROWSER_UNAVAILABLE");
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
        {
            outputRoot, tenant = harness.Tenant.ToString("N"), name = actor.UserName, simulated,
            ledger = fixture.Ledger, root = fixture.Pending.RootId, version = fixture.Version,
        }));
        child.StandardInput.Close();
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(7)); }
        finally
        {
            if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); }
            await Task.WhenAll(output, errors);
        }
        var result = await File.ReadAllTextAsync(Path.Combine(outputRoot, "result.json"));
        Assert.True(child.ExitCode == 0, result);
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_budget_approval_v1.activations
            WHERE tenant_id={harness.Tenant} AND submission_id={fixture.Original.SubmissionId}
            """).SingleAsync());
    }
}
