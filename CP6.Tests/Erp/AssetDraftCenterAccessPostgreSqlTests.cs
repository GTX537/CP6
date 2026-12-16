using System.Net;
using System.Text.Json.Nodes;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 同一账套三个日期分别无映射、唯一映射和重叠映射。只在各自的私有库调整登记。
    private sealed record DraftCenterCase(Guid Machine, Guid Category, Guid Center, Guid Ledger, Guid Reviewer);

    private async Task WithDraftCenter(Func<Harness, GlClient, DraftCenterCase, Task> verify)
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var category = await DraftCategory(h);
        var authority = await GrantMachine(h);
        await SeedMachine(h);
        var machine = Assert.Single(await new ResourceSourceOwnerV1(h.Db, authority).ListAsync("MACHINE")).Reference;
        var (actors, client, reviewer, host) = await ProfessionalBoard(h, "center");
        await using var lifetime = host;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.center_sources VALUES({h.Tenant},{actors.Ledger},{machine.Owner},
                {machine.Id},daterange({GlBusinessDay},null,'[)'),true)
            """);
        var source = new FinancialSourceRefV1(machine.Owner, machine.Id, machine.Version, machine.Digest, "COST_ATTRIBUTION");
        var until = GlBusinessDay.AddDays(3);
        var basis = new CostCenterContentV1("预检机器中心", "MACHINE", null, source, null, GlBusinessDay.AddDays(1), until);
        var root = await GlCreate(client, "SIM-ASSET", basis, true);
        await GlRelease(client, reviewer, root);
        var adjacent = await GlCreate(client, "SIM-NEXT", basis with { From = until, ToExclusive = null }, true);
        await GlRelease(client, reviewer, adjacent);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.segments(tenant_id,ledger_id,root_id,revision,valid_from,to_exclusive,version_id,release_id)
            SELECT tenant_id,ledger_id,root_id,revision,{GlBusinessDay.AddDays(2)},{until},version_id,release_id
            FROM cp6_fin_gl_v1.segments WHERE root_id={adjacent} AND valid_from={until}
            """);
        await verify(h, client, new(machine.Id, category.Id, root, actors.Ledger, actors.Checker));
    }

    [TenantManagementPostgresTheory]
    [InlineData("menu")]
    [InlineData("action")]
    [InlineData("scope")]
    public Task AssetDraftPrecheckPostgreSqlTests_center_permission_precedes_head_and_mapping(string revoke) =>
        WithDraftCenter(async (h, client, fixture) =>
        {
            var body = DraftBody(h, fixture.Category);
            body["machineId"] = fixture.Machine;
            body["effectiveDate"] = GlBusinessDay.AddDays(1).ToString("yyyy-MM-dd");
            var absent = body.DeepClone().AsObject();
            absent["categoryId"] = Guid.NewGuid();
            using var missing = await client.Send(HttpMethod.Post, CheckCard, absent);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            var expected = await missing.Content.ReadAsByteArrayAsync();
            Assert.NotEmpty(expected);

            var probes = new List<(string Name, JsonObject Input)>();
            foreach (var path in new[] { "explicit", "derived" })
            {
                var input = body.DeepClone().AsObject();
                if (path == "explicit") input["costCenterId"] = fixture.Center;
                var first = await client.Write(CheckCard, input, (HttpStatusCode)428);
                var valid = first.GetProperty("currentHead").GetString();
                Assert.False(string.IsNullOrWhiteSpace(valid));
                probes.Add(($"{path}/missing", input.DeepClone().AsObject()));
                input["expectedHead"] = "stale";
                await client.Write(CheckCard, input, HttpStatusCode.PreconditionFailed);
                probes.Add(($"{path}/stale", input.DeepClone().AsObject()));
                input["expectedHead"] = valid;
                var observed = await client.Write(CheckCard, input, HttpStatusCode.UnprocessableEntity);
                Assert.Equal(fixture.Center, observed.GetProperty("observedCenterId").GetGuid());
                Assert.False(observed.GetProperty("isExecutionPermit").GetBoolean());
                probes.Add(($"{path}/current", input));
            }
            foreach (var (day, issue) in new[] { (0, "CENTER_SOURCE_UNPROVEN"), (2, "MACHINE_INTERVAL_CONFLICT") })
            {
                var input = body.DeepClone().AsObject();
                input["effectiveDate"] = GlBusinessDay.AddDays(day).ToString("yyyy-MM-dd");
                var first = await client.Write(CheckCard, input, (HttpStatusCode)428);
                input["expectedHead"] = first.GetProperty("currentHead").GetString();
                DraftIssue(await client.Write(CheckCard, input, HttpStatusCode.UnprocessableEntity), issue);
                probes.Add((issue, input));
            }
            var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "fin-account");
            switch (revoke)
            {
                case "menu":
                    menu.Enable = false;
                    break;
                case "action":
                    // 保留角色动作，只撤销菜单动作登记。
                    var action = await h.Db.Sys_MenuActions.SingleAsync(a => a.MenuId == menu.MenuId && a.ActionCode == "center-view");
                    action.ActionCode = "withdrawn-center-view";
                    break;
                case "scope":
                    h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "fin-account", ScopeType = 4 });
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(revoke));
            }
            await h.Db.SaveChangesAsync();
            var before = await DraftSnapshot(h);
            var failures = new List<string>();
            foreach (var (name, input) in probes)
            {
                using var response = await client.Send(HttpMethod.Post, CheckCard, input);
                var actual = await response.Content.ReadAsByteArrayAsync();
                var sameBody = expected.SequenceEqual(actual);
                output.WriteLine($"{revoke}/{name} HTTP {(int)response.StatusCode} 同体={sameBody}");
                if (response.StatusCode != HttpStatusCode.NotFound || !sameBody) failures.Add(name);
            }
            Assert.Equal(before, await DraftSnapshot(h));
            Assert.Empty(failures);
        });

    [OaNativeBrowserPostgresFact]
    public Task AssetDraftPrecheckPostgreSqlTests_chrome_observations_follow_center_access_and_book() =>
        WithDraftCenter(async (h, _, fixture) =>
        {
            var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == AssetCardMenu);
            menu.RoutePath = "/fin/asset-card";
            menu.ParentId = null;
            h.Db.Sys_RoleMenus.Add(new() { RoleId = 72, MenuId = menu.MenuId });
            await h.Db.SaveChangesAsync();
            var other = Guid.NewGuid();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
                  SELECT tenant_id,{other},environment_id,mode,'SIM-OTHER','OTHER-BOOK',currency,business_date
                  FROM cp6_fin_mfg_v1.ledgers WHERE tenant_id={h.Tenant} AND id={fixture.Ledger};
                INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES({h.Tenant},{other},{h.User});
                INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from)
                  SELECT tenant_id,{other},scheme,basis_key,roles,currencies,professional_available,policy_from
                  FROM cp6_fin_gl_v1.books WHERE tenant_id={h.Tenant} AND ledger_id={fixture.Ledger}
                """);
            var user = await h.Db.Sys_Users.AsNoTracking().Where(u => u.Id == h.User).Select(u => u.UserName).SingleAsync();
            var before = await DraftSnapshot(h);
            foreach (var state in new[] { "visible", "denied" })
            {
                if (state == "denied")
                {
                    h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "fin-account", ScopeType = 4 });
                    await h.Db.SaveChangesAsync();
                }
                // 仅本次私有库测试用户，随机值只交给本次浏览器子进程，不写入产物。
                var once = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
                var hash = new CP6.Core.Services.Sys.BCryptPasswordHasher().Hash(once);
                await h.Db.Sys_Users.Where(u => u.Id == h.User).ExecuteUpdateAsync(s => s.SetProperty(u => u.Password, hash));
                using var result = await BrowserScenario(h, fixture.Reviewer, "asset-draft-browser.mjs", "asset-" + state,
                    GlHostSettings(), new()
                    {
                        ["CP6_ASSET_USER"] = user!, ["CP6_ASSET_ONCE"] = once, ["CP6_ASSET_CASE"] = state,
                        ["CP6_ASSET_MACHINE"] = fixture.Machine.ToString("D"), ["CP6_ASSET_CENTER"] = fixture.Center.ToString("D"),
                        ["CP6_ASSET_SINGLE_DAY"] = GlBusinessDay.AddDays(1).ToString("yyyy-MM-dd"),
                        ["CP6_ASSET_OVERLAP_DAY"] = GlBusinessDay.AddDays(2).ToString("yyyy-MM-dd")
                    });
                Assert.Equal(state == "denied" ? 1 : 4, result.RootElement.GetProperty("steps").GetArrayLength());
            }
            Assert.Equal(before, await DraftSnapshot(h));
        });
}
