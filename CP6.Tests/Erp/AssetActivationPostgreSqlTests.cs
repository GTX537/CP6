using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string AssetBase = "api/fin/assets/v1/";
    [CurrentPermissionPostgresFact]
    public async Task WP1152_committed_only_across_savepoints_and_outer_rollback()
    {
        await using var h = await Seed();
        var id = Guid.NewGuid();
        var tx = await h.Db.Database.BeginTransactionAsync();
        await using (tx)
        {
            foreach (var release in new[] { false, true })
            {
                await tx.CreateSavepointAsync("asset_stage");
                await new MainOwnerOperationJournalV1(h.Db).Store("Finance.Asset.Test", "sim", id, h.User, [1],
                    new { simulated = true }, [id], new { simulated = true }, default);
                Assert.False(await Observed());
                if (release) await tx.ReleaseSavepointAsync("asset_stage");
                else await tx.RollbackToSavepointAsync("asset_stage");
                Assert.False(await Observed());
            }
            await tx.RollbackAsync();
        }
        Assert.False(await Observed());

        Task<bool> Observed() => h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations
                WHERE tenant_id={h.Tenant} AND operation_id={id} AND cp6_asset_approval_v1.is_committed(xmin)) AS "Value"
            """).SingleAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1152_registered_writer_keeps_old_originals_and_blocks_direct_activation()
    {
        await using var h = await Seed();
        var assets = await SeedAssets(h, "card-create");
        await GrantLegacyAuthorityAction(h, AssetCardMenu, "edit");
        await GrantLegacyAuthorityAction(h, AssetCardMenu, "activate");
        var (actors, client, _, host) = await ProfessionalBoard(h, "center");
        await using var lifetime = host;
        var before = await DraftSnapshot(h);
        var old = AssetCommand("card-update", assets);
        using (var denied = await client.Send(old.Method, old.Path, old.Body))
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal(before, await DraftSnapshot(h));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_asset_v1.writers(tenant_id,ledger_id,mode) VALUES ({h.Tenant},{actors.Ledger},'CONTROLLED')
            """);
        using var res = await client.Send(HttpMethod.Post, $"api/fin/asset-card/{assets.Card:D}/activate", new JsonObject());
        Assert.Equal(HttpStatusCode.Gone, res.StatusCode);
        using (var gone = await client.Send(old.Method, old.Path, old.Body))
            Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);
        Assert.Equal(before, await DraftSnapshot(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1152_legacy_in_use_metadata_preserves_omitted_financial_fields()
    {
        await using var h = await Seed();
        var assets = await SeedAssets(h, "card-create");
        await GrantLegacyAuthorityAction(h, AssetCardMenu, "edit");
        var (_, client, _, host) = await ProfessionalBoard(h, "center");
        await using var lifetime = host;
        var path = $"api/fin/asset-card/{assets.Card:D}";
        var card = await h.Db.AssetCards.AsNoTracking().SingleAsync(x => x.Id == assets.Card);
        await h.Db.AssetCards.Where(x => x.Id == assets.Card)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.DeprecExpenseAccountId, assets.ExpenseGl));
        var metadata = new { card.Name, card.AssetNo, Custodian = "隔离模拟保管人" };
        using (var saved = await client.Send(HttpMethod.Put, path, metadata))
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var edited = await h.Db.AssetCards.AsNoTracking().SingleAsync(x => x.Id == assets.Card);
        Assert.Equal(metadata.Custodian, edited.Custodian);
        Assert.Equal(card.OriginalValue, edited.OriginalValue);
        Assert.Equal(assets.ExpenseGl, edited.DeprecExpenseAccountId);
        var before = await DraftSnapshot(h);
        foreach (var change in new object[]
        {
            new { card.Name, card.AssetNo, Method = 4 },
            new { card.Name, card.AssetNo, OriginalValue = 0 },
            new { card.Name, card.AssetNo, DeprecExpenseAccountId = (Guid?)null },
        })
        {
            using var denied = await client.Send(HttpMethod.Put, path, change);
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
            Assert.Equal(before, await DraftSnapshot(h));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1152_HTTP_same_bytes_missing_revision_command_and_revoked_read()
    {
        await using var h = await Seed();
        await GrantLegacyAuthorityAction(h, "fin-asset-category", "view");
        await GrantLegacyAuthorityAction(h, "fin-asset-category", "add");
        await GrantLegacyAuthorityAction(h, "fin-asset-category", "edit");
        var (actors, client, _, host) = await ProfessionalBoard(h, "center");
        await using var lifetime = host;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_asset_v1.writers(tenant_id,ledger_id,mode) VALUES({h.Tenant},{actors.Ledger},'CONTROLLED')
            """);
        var route = AssetBase + "category/commands/create";
        var first = await Create("SIM-A");
        var second = await Create("SIM-B");
        var a = await client.Write(route, first);
        var b = await client.Write(route, second);
        var update = second with { CommandId = Guid.NewGuid(), ExpectedHead = a.GetProperty("rv").GetString()! };
        await client.Write(AssetBase + "category/commands/revise", update, HttpStatusCode.PreconditionFailed);
        var original = AssetBase + $"commands/{first.CommandId:D}?originalRouteKey=category/create";
        var history = AssetBase + $"category/history?id={first.Id.ToString("D").ToUpperInvariant()}&revision=";
        var recovered = await client.Read(original);
        Assert.Equal(a.GetRawText(), recovered.GetRawText());
        var missing = await Denied(history + "999");
        Assert.Equal(missing, await Denied(AssetBase + $"commands/{Guid.NewGuid():D}?originalRouteKey=category/create"));
        Assert.Equal(missing, await Denied(AssetBase + $"commands/{first.CommandId:D}?originalRouteKey=category/revise"));
        Assert.Equal(first.Id, (await client.Read(history + "1")).GetProperty("items")[0].GetProperty("id").GetGuid());
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "fin-asset-category");
        await h.Db.Sys_MenuActions.Where(x => x.MenuId == menu.MenuId && x.ActionCode == "view")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ActionCode, "simulated-revoked"));
        Assert.Equal(missing, await Denied(history + "1"));
        Assert.Equal(missing, await Denied(original));
        Assert.NotEqual(a.GetProperty("rv").GetString(), b.GetProperty("rv").GetString());

        async Task<byte[]> Denied(string url)
        {
            using var response = await client.Send(HttpMethod.Get, url);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }
        async Task<AssetCommandV1> Create(string code)
        {
            var creation = await client.Read(AssetBase + "category/creation-contexts");
            var scope = creation.GetProperty("scope").Deserialize<FinanceScopeV1>(JsonSerializerOptions.Web)!;
            return new(Guid.NewGuid(), scope, creation.GetProperty("id").GetGuid(), creation.GetProperty("expectedHead").GetString()!,
                "隔离模拟草稿", new(code, "模拟类别", new(null, 1, 24, "0.1", Guid.NewGuid(), Guid.NewGuid(),
                    Guid.NewGuid(), Guid.NewGuid(), GlBusinessDay), null));
        }
    }
}
