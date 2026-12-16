using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Mes;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string CheckCard = "api/fin/asset-draft/v1/card/precheck";
    private const string CheckCategory = "api/fin/asset-draft/v1/category/precheck";

    private static async Task<AssetCategory> DraftCategory(Harness h)
    {
        await GrantLegacyAuthorityAction(h, AssetCardMenu, "view");
        await GrantLegacyAuthorityAction(h, "fin-asset-category", "view");
        var category = new AssetCategory { Code = "SIM-FA", Name = "模拟设备", DefaultSalvageRate = .1m, DefaultUsefulLifeMonths = 60 };
        h.Db.AssetCategories.Add(category);
        await h.Db.SaveChangesAsync();
        return category;
    }

    private static JsonObject DraftBody(Harness h, Guid category) => new()
    {
        ["scope"] = JsonSerializer.SerializeToNode(new FinanceScopeV1(ScopeEnvironment.ToString("D"), h.Tenant, "SIM-LEGAL", "SIM-BOOK", "REAL"), JsonSerializerOptions.Web),
        ["categoryId"] = category.ToString("D").ToUpperInvariant(), ["registration"] = "NEW_REGISTER",
        ["originalValue"] = "100.00000001", ["currency"] = "CNY", ["acquisitionDate"] = "2026-01-31",
        ["methodMode"] = "INHERIT", ["lifeMode"] = "INHERIT", ["salvageMode"] = "RATE", ["salvageRate"] = "0"
    };

    private static async Task<JsonElement> Diagnose(GlClient client, string path, JsonObject body, int expected)
    {
        var first = await client.Write(path, body, (HttpStatusCode)428);
        var candidate = body.DeepClone().AsObject();
        candidate["expectedHead"] = first.GetProperty("currentHead").GetString();
        var result = await client.Write(path, candidate, (HttpStatusCode)expected);
        Assert.False(result.GetProperty("isExecutionPermit").GetBoolean());
        Assert.False(result.GetProperty("canPublish").GetBoolean());
        Assert.False(result.GetProperty("canActivate").GetBoolean());
        return result;
    }

    private static void DraftIssue(JsonElement result, string issue) =>
        Assert.Contains(issue, result.GetProperty("issues").EnumerateArray().Select(i => i.GetString()));

    [TenantManagementPostgresTheory]
    [InlineData("ASSET-01")]
    [InlineData("ASSET-02")]
    [InlineData("ASSET-04")]
    [InlineData("ASSET-05")]
    [InlineData("ASSET-06")]
    [InlineData("ASSET-07")]
    [InlineData("ASSET-08")]
    [InlineData("ASSET-30")]
    [InlineData("ASSET-31")]
    public async Task AssetDraftPrecheckPostgreSqlTests_rule_subset(string ac)
    {
        await using var h = await Seed();
        var category = await DraftCategory(h);
        var (_, client, _, host) = await ProfessionalBoard(h, "center");
        await using var lifetime = host;
        var body = DraftBody(h, category.Id);
        if (ac == "ASSET-01")
        {
            var tree = new JsonObject { ["scope"] = body["scope"]!.DeepClone(), ["id"] = category.Id, ["parentId"] = category.Id,
                ["method"] = 1, ["lifeMonths"] = 60, ["salvageRate"] = "0" };
            var baseline = await DraftSnapshot(h);
            DraftIssue(await Diagnose(client, CheckCategory, tree, 422), "PARENT_CYCLE");
            tree["parentId"] = Guid.NewGuid();
            using var missingParent = await client.Send(HttpMethod.Post, CheckCategory, tree);
            Assert.Equal(HttpStatusCode.NotFound, missingParent.StatusCode);
            tree["parentId"] = null;
            DraftIssue(await Diagnose(client, CheckCategory, tree, 503), "SHARED_PARTICIPANTS_UNPROVEN");
            Assert.Equal(baseline, await DraftSnapshot(h));
            return;
        }
        if (ac == "ASSET-04") body["assetNo"] = "forged";
        if (ac == "ASSET-06")
        {
            body["registration"] = "OPENING_IMPORT";
            body["opening"] = new JsonObject { ["accumulated"] = "100.00000002" };
        }
        if (ac == "ASSET-31")
        {
            body["calendarId"] = Guid.NewGuid();
            body["startPolicyId"] = Guid.NewGuid();
            body["recognition"] = new JsonObject { ["kind"] = "NO_NEW_ACCOUNTING_POLICY", ["locator"] = "sim-policy" };
        }
        var before = await DraftSnapshot(h);
        var result = await Diagnose(client, CheckCard, body, ac == "ASSET-31" ? 503 : 422);
        switch (ac)
        {
            case "ASSET-02":
                Assert.Equal("0", result.GetProperty("salvageRate").GetString());
                body["salvageMode"] = "INHERIT";
                body.Remove("salvageRate");
                Assert.Equal("0.1", (await Diagnose(client, CheckCard, body, 422)).GetProperty("salvageRate").GetString());
                break;
            case "ASSET-04": DraftIssue(result, "IDENTITY_IMMUTABLE"); break;
            case "ASSET-05": DraftIssue(result, "RECOGNITION_REQUIRED"); break;
            case "ASSET-06":
                DraftIssue(result, "OPENING_EXCEEDS_BASIS");
                DraftIssue(result, "LAST_PERIOD_REQUIRED");
                Assert.Equal("LEGACY_UNPROVEN", result.GetProperty("history").GetString());
                break;
            case "ASSET-07": DraftIssue(result, "SHARED_PARTICIPANTS_UNPROVEN"); break;
            case "ASSET-08":
                DraftIssue(result, "CALENDAR_REQUIRED");
                DraftIssue(result, "START_POLICY_REQUIRED");
                Assert.False(result.TryGetProperty("startPeriod", out _));
                break;
            case "ASSET-30":
                var missing = body.DeepClone().AsObject();
                missing["categoryId"] = Guid.NewGuid();
                async Task<byte[]> Hidden(JsonObject input)
                {
                    using var response = await client.Send(HttpMethod.Post, CheckCard, input);
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                    return await response.Content.ReadAsByteArrayAsync();
                }
                var absent = await Hidden(missing);
                var other = body.DeepClone().AsObject();
                other["scope"]!["ledgerKey"] = "OTHER";
                Assert.Equal(absent, await Hidden(other));
                var head = (await client.Write(CheckCard, body, (HttpStatusCode)428)).GetProperty("currentHead").GetString();
                body["expectedHead"] = head;
                await h.Db.AssetCategories.Where(c => c.Id == category.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "更名"));
                await client.Write(CheckCard, body, HttpStatusCode.PreconditionFailed);
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_mfg_v1.members SET enabled=false WHERE subject_id={h.User}");
                Assert.Equal(absent, await Hidden(body));
                return;
            case "ASSET-31": DraftIssue(result, "SHARED_PARTICIPANTS_UNPROVEN"); break;
        }
        var after = await DraftSnapshot(h);
        Assert.Equal(before, after);
        output.WriteLine("资产、类别、凭证及余额前后相同 " + string.Join(" | ", after));
    }

    [CurrentPermissionPostgresFact]
    public async Task AssetDraftPrecheckPostgreSqlTests_ASSET_03_real_machine_unique_or_blocked()
    {
        await using var h = await Seed();
        var category = await DraftCategory(h);
        var authority = await GrantMachine(h);
        await SeedMachine(h);
        var machine = Assert.Single(await new ResourceSourceOwnerV1(h.Db, authority).ListAsync("MACHINE")).Reference;
        var alias = await SeedAssetDimensions(h, legacyAlias: true);
        await GrantLegacyAuthorityAction(h, "pub-dept", "query");
        var dept = Guid.NewGuid();
        h.Db.Sys_Depts.Add(new() { Id = dept, DeptCode = "SIM-FA", DeptName = "模拟车间", Path = "/" + dept + "/", Enable = true });
        await h.Db.SaveChangesAsync();
        var (actors, client, reviewer, host) = await ProfessionalBoard(h, "center");
        await using var lifetime = host;
        var body = DraftBody(h, category.Id);
        body["machineId"] = machine.Id;
        body["effectiveDate"] = GlBusinessDay.ToString("yyyy-MM-dd");
        DraftIssue(await Diagnose(client, CheckCard, body, 422), "CENTER_SOURCE_UNPROVEN");
        var legacy = body.DeepClone().AsObject();
        legacy["machineId"] = alias.Machine;
        using (var denied = await client.Send(HttpMethod.Post, CheckCard, legacy))
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);

        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.center_sources VALUES({h.Tenant},{actors.Ledger},{machine.Owner},
                {machine.Id},daterange({GlBusinessDay},null,'[)'),true),
                ({h.Tenant},{actors.Ledger},'Main.Iam.Department.v1',{dept},daterange({GlBusinessDay},null,'[)'),true)
            """);
        var choice = Assert.Single((await client.Read($"/professional-options?centerType=DEPARTMENT&date={GlBusinessDay:yyyy-MM-dd}")).EnumerateArray());
        var department = await GlCreate(client, "SIM-DEPT", new CostCenterContentV1("模拟部门", "DEPARTMENT", null,
            choice.GetProperty("source").Deserialize<FinancialSourceRefV1>(JsonSerializerOptions.Web), null, GlBusinessDay, null), true);
        await GlRelease(client, reviewer, department);
        var until = GlBusinessDay.AddDays(6);
        var source = new FinancialSourceRefV1(machine.Owner, machine.Id, machine.Version, machine.Digest, "COST_ATTRIBUTION");
        var basis = new CostCenterContentV1("模拟设备中心", "MACHINE", department, source, null, GlBusinessDay, until);
        var root = await GlCreate(client, "SIM-ROOT", basis, true);
        await GlRelease(client, reviewer, root);
        var snapshot = await DraftSnapshot(h);
        var observed = await Diagnose(client, CheckCard, body, 422);
        Assert.Equal(root, observed.GetProperty("observedCenterId").GetGuid());
        Assert.Equal(snapshot, await DraftSnapshot(h));
        // 在真实财务上下文内故意换用其他账套声明，旧诊断不得跟随。
        var crossed = body.DeepClone().AsObject();
        crossed["scope"]!["ledgerKey"] = "FOREIGN";
        crossed["costCenterId"] = root;
        using (var denied = await client.Send(HttpMethod.Post, CheckCard, crossed))
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        body["costCenterId"] = department;
        DraftIssue(await Diagnose(client, CheckCard, body, 422), "CENTER_SOURCE_UNPROVEN");
        body["costCenterId"] = root;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_gl_v1.center_sources SET enabled=false WHERE source_id={machine.Id}");
        DraftIssue(await Diagnose(client, CheckCard, body, 422), "CENTER_SOURCE_UNPROVEN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_gl_v1.center_sources SET enabled=true,valid_dates=daterange({GlBusinessDay},{until.AddDays(-1)},'[)') WHERE source_id={machine.Id}
            """);
        body["effectiveDate"] = until.AddDays(-1).ToString("yyyy-MM-dd");
        DraftIssue(await Diagnose(client, CheckCard, body, 422), "CENTER_SOURCE_UNPROVEN");
        body["effectiveDate"] = GlBusinessDay.ToString("yyyy-MM-dd");
        await GlStep(client, department, "suspend");
        DraftIssue(await Diagnose(client, CheckCard, body, 422), "PARENT_UNAVAILABLE");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_gl_v1.center_sources SET valid_dates=daterange({GlBusinessDay},null,'[)') WHERE source_id={machine.Id}
            """);
        var restore = await reviewer.Write("/commands", GlInput(await reviewer.Head(department), "approve-restore", department));
        await reviewer.Write("/commands", GlInput(await reviewer.Head(department), "restore", department, decisionId: restore.GetProperty("decisionId").GetGuid()));
        // 用相邻的已发布版本模拟过期投影重叠，保留各自的真实来源身份。
        var duplicate = await GlCreate(client, "SIM-SECOND", basis with { From = until, ToExclusive = null }, true);
        await GlRelease(client, reviewer, duplicate);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.segments(tenant_id,ledger_id,root_id,revision,valid_from,to_exclusive,version_id,release_id)
            SELECT tenant_id,ledger_id,root_id,revision,{GlBusinessDay},{until},version_id,release_id
            FROM cp6_fin_gl_v1.segments WHERE root_id={duplicate} AND valid_from={until}
            """);
        DraftIssue(await Diagnose(client, CheckCard, body, 422), "MACHINE_INTERVAL_CONFLICT");
        body.Remove("costCenterId");
        DraftIssue(await Diagnose(client, CheckCard, body, 422), "MACHINE_INTERVAL_CONFLICT");
    }

    [CurrentPermissionPostgresFact]
    public async Task AssetDraftPrecheckPostgreSqlTests_hidden_before_stale_and_no_backdating()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var category = await DraftCategory(h);
        var second = new AssetCategory { Code = "SIM-SECOND", Name = "第二类别", DefaultUsefulLifeMonths = 60 };
        var legacy = new AssetCard { CategoryId = category.Id, Name = "旧卡", AssetNo = "SIM-OLD", Status = AssetStatus.InUse,
            OriginalValue = 100, AccumulatedDepreciation = 20, IsOpeningImport = true, AcquisitionDate = new(2025, 1, 1) };
        h.Db.AddRange(second, legacy);
        await h.Db.SaveChangesAsync();
        var (_, client, other, host) = await ProfessionalBoard(h, "center");
        await using var lifetime = host;
        var body = DraftBody(h, category.Id);
        body["id"] = legacy.Id;
        var before = await DraftSnapshot(h);
        var check = await Diagnose(client, CheckCard, body, 422);
        Assert.Equal("LEGACY_UNPROVEN", check.GetProperty("history").GetString());
        DraftIssue(check, "FINANCIAL_REVISION_REQUIRED");
        var afterLegacy = await DraftSnapshot(h);
        Assert.Equal(before, afterLegacy);
        output.WriteLine("资产、类别、凭证及余额前后相同 " + string.Join(" | ", afterLegacy));

        var missing = body.DeepClone().AsObject();
        missing["id"] = Guid.NewGuid();
        async Task<byte[]> Hidden(JsonObject data)
        {
            using var reply = await client.Send(HttpMethod.Post, CheckCard, data);
            Assert.Equal(HttpStatusCode.NotFound, reply.StatusCode);
            return await reply.Content.ReadAsByteArrayAsync();
        }
        var absent = await Hidden(missing);
        var first = await client.Write(CheckCard, body, (HttpStatusCode)428);
        body["expectedHead"] = first.GetProperty("currentHead").GetString();
        var swapped = body.DeepClone().AsObject();
        swapped["categoryId"] = second.Id;
        await client.Write(CheckCard, swapped, HttpStatusCode.PreconditionFailed);
        // 主体可见，但子键不存在或属于另一个账套时，旧观察头不得先泄露 412。
        var foreignLedger = Guid.NewGuid();
        var foreignCenter = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
              SELECT tenant_id,{foreignLedger},environment_id,mode,'OTHER-LEGAL','OTHER-BOOK',currency,business_date
              FROM cp6_fin_mfg_v1.ledgers WHERE tenant_id={h.Tenant};
            INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from)
              SELECT tenant_id,{foreignLedger},scheme,basis_key,roles,currencies,professional_available,policy_from
              FROM cp6_fin_gl_v1.books WHERE tenant_id={h.Tenant};
            INSERT INTO cp6_fin_gl_v1.roots(tenant_id,ledger_id,id,code,master_kind)
              VALUES({h.Tenant},{foreignLedger},{foreignCenter},'SIM-OTHER','COST_CENTER')
            """);
        foreach (var center in new[] { foreignCenter, Guid.NewGuid() })
        {
            var linked = body.DeepClone().AsObject();
            linked["costCenterId"] = center;
            linked["effectiveDate"] = GlBusinessDay.ToString("yyyy-MM-dd");
            Assert.Equal(absent, await Hidden(linked));
            linked.Remove("expectedHead");
            Assert.Equal(absent, await Hidden(linked));
        }
        var context = client.Context;
        client.Context = other.Context;
        Assert.Equal(absent, await Hidden(body));
        client.Context = context;
        body["expectedHead"] = "invalid";
        var tenant = body.DeepClone().AsObject();
        tenant["scope"]!["tenantId"] = Guid.NewGuid();
        Assert.Equal(absent, await Hidden(tenant));

        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == AssetCardMenu);
        menu.Enable = false;
        await h.Db.SaveChangesAsync();
        Assert.Equal(absent, await Hidden(body));
        menu.Enable = true;
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = AssetCardMenu, FieldName = "OriginalValue", Access = 3 });
        await h.Db.SaveChangesAsync();
        Assert.Equal(absent, await Hidden(body));
        await h.Db.Sys_RoleFieldPerms.Where(f => f.ResourceKey == AssetCardMenu).ExecuteUpdateAsync(s => s.SetProperty(f => f.Access, 1));
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = AssetCardMenu, ScopeType = 4 });
        await h.Db.SaveChangesAsync();
        Assert.Equal(absent, await Hidden(body));
        await h.Db.Sys_RoleDataScopes.Where(s => s.ResourceKey == AssetCardMenu).ExecuteUpdateAsync(s => s.SetProperty(f => f.ScopeType, 5));
        await client.Write(CheckCard, body, HttpStatusCode.PreconditionFailed);
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.RoleId == 72)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ActionCode, "revoked"));
        Assert.Equal(absent, await Hidden(body));
        Assert.Equal(absent, await Hidden(missing));
    }

    private static async Task<string[]> DraftSnapshot(Harness h)
    {
        await using var connection = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var tables = new NpgsqlCommand("""
            SELECT format('%I.%I',schemaname,tablename) FROM pg_tables
            WHERE (schemaname='public' AND tablename ~ '^Fin_(Asset|Depreciation|Journal|.*Balance|Voucher|BankStatement|GlAccount)')
               OR (schemaname LIKE 'cp6_fin_%' AND tablename ~ '(asset|journal|balance|voucher|entry|posting)')
            ORDER BY 1
            """, connection);
        var names = new List<string>();
        await using (var rows = await tables.ExecuteReaderAsync())
            while (await rows.ReadAsync()) names.Add(rows.GetString(0));
        Assert.Contains("public.\"Fin_AssetCard\"", names);
        Assert.Contains("public.\"Fin_AssetCategory\"", names);
        Assert.Contains("public.\"Fin_JournalEntry\"", names);
        var snapshots = new List<string>();
        foreach (var name in names)
        {
            await using var digest = new NpgsqlCommand($"""
                SELECT count(*),encode(sha256(convert_to(coalesce(jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t))::text,'[]'),'UTF8')),'hex')
                FROM {name} t
                """, connection);
            await using var row = await digest.ExecuteReaderAsync();
            Assert.True(await row.ReadAsync());
            snapshots.Add($"{name} {row.GetInt64(0)} {row.GetString(1)}");
        }
        return snapshots.ToArray();
    }
}
