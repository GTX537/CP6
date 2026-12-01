using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Fx_publication_legacy_unregistered_currencies_keep_the_main_contract()
    {
        await using var h = await Seed();
        var board = await FxSetup(h, "fx-legacy");
        await using var host = board.Host;
        var user = board.Maker;
        const string route = "api/erp/fx-rate";
        var usd = new { currencyCd = "USD", rateDate = GlBusinessDay, rate = 7m };
        var eur = new { id = Guid.NewGuid(), currencyCd = "EUR", rateDate = GlBusinessDay, rate = 1.75m, modifier = "SIM-历史资料" };
        var oldUsd = (await user.Write(route, usd)).GetProperty("data").GetProperty("id").GetGuid();
        await FxPublish(board, await FxCreate(board, "SIM-A"));
        user.Context = Guid.Empty;

        var jpy = await user.Read(route + "/resolve?currencyCd=JPY");
        AssertEnvelope(jpy, 0, "OK", hasData: true);
        Assert.Equal(1m, jpy.GetProperty("data").GetDecimal());
        var missing = await user.Read(route + "/resolve?currencyCd=CAD");
        AssertEnvelope(missing, 0, "OK", hasData: true);
        Assert.Equal(JsonValueKind.Null, missing.GetProperty("data").ValueKind);
        using (var move = await user.Send(HttpMethod.Put, $"{route}/{oldUsd}", eur))
            AssertEnvelope(await GlJson(move, HttpStatusCode.Conflict), 409, "FX_OWNER_REQUIRED");
        using (var remove = await user.Send(HttpMethod.Delete, $"{route}/{oldUsd}"))
            AssertEnvelope(await GlJson(remove, HttpStatusCode.Conflict), 409, "FX_OWNER_REQUIRED");

        // 仅保留老菜单权限，使四个动作通过原 HTTP 授权和原业务服务。
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "erp-fx-rate");
        var grants = h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.RoleId == 72);
        string[] original = ["add", "edit", "del"];
        var professional = FxActions.Except(original).ToArray();
        Assert.Equal(professional.Length, await grants.Where(r => professional.Contains(r.ActionCode)).ExecuteDeleteAsync());
        Assert.Equal(3, await grants.CountAsync(r => original.Contains(r.ActionCode)));

        // 在旧服务和审计均已写完的提交点注入已知中止，核对回滚、重试及同一资料键。
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE cp6_fin_fx_v1.sim_legacy_attempt;
            CREATE FUNCTION cp6_fin_fx_v1.sim_legacy_abort() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN
              IF nextval('cp6_fin_fx_v1.sim_legacy_attempt') <= 4 THEN
                RAISE EXCEPTION '模拟旧资料提交中止' USING ERRCODE='40001';
              END IF;
              RETURN NULL;
            END $f$;
            CREATE CONSTRAINT TRIGGER sim_legacy_abort AFTER INSERT ON public."T_FxRate"
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW."CurrencyCd" = 'EUR')
              EXECUTE FUNCTION cp6_fin_fx_v1.sim_legacy_abort();
            """);
        var exhausted = await user.Write(route, eur, HttpStatusCode.ServiceUnavailable);
        AssertEnvelope(exhausted, 503, "TECHNICAL_RETRY");
        Assert.False(await h.Db.FxRates.AnyAsync(r => r.Id == eur.id));
        var created = await user.Write(route, eur);
        AssertEnvelope(created, 0, "PA-MSG-FX-CREATED", hasData: true);
        var row = created.GetProperty("data");
        var id = row.GetProperty("id").GetGuid();
        Assert.Equal(eur.id, id);
        Assert.Equal(5L, await h.Db.Database.SqlQueryRaw<long>("""SELECT last_value AS "Value" FROM cp6_fin_fx_v1.sim_legacy_attempt""").SingleAsync());
        Assert.Equal(eur.modifier, row.GetProperty("modifier").GetString());
        var list = await user.Read(route + "?currencyCd=EUR");
        AssertEnvelope(list, 0, "OK", hasData: true);
        Assert.Contains(list.GetProperty("data").EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);

        using (var protectedRead = await user.Send(HttpMethod.Get, route + "?currencyCd=USD"))
            AssertEnvelope(await GlJson(protectedRead, HttpStatusCode.Forbidden), 403, "FX_FORBIDDEN");
        using (var protectedWrite = await user.Send(HttpMethod.Put, $"{route}/{id}", usd))
            AssertEnvelope(await GlJson(protectedWrite, HttpStatusCode.Forbidden), 403, "FX_FORBIDDEN");

        using (var update = await user.Send(HttpMethod.Put, $"{route}/{id}", new { currencyCd = "eur", rateDate = GlBusinessDay, rate = 2.5m }))
            AssertEnvelope(await GlJson(update, HttpStatusCode.OK), 0, "PA-MSG-FX-UPDATED");
        var resolved = await user.Read(route + "/resolve?currencyCd=EUR&asOf=" + GlBusinessDay.ToString("yyyy-MM-dd"));
        AssertEnvelope(resolved, 0, "OK", hasData: true);
        Assert.Equal(2.5m, resolved.GetProperty("data").GetDecimal());
        var invalid = await user.Write(route, new { currencyCd = "EUR", rateDate = GlBusinessDay, rate = 0m }, HttpStatusCode.BadRequest);
        AssertEnvelope(invalid, 400, "PA-MSG-FX-003: レートは0より大きい値を入力してください");
        using (var delete = await user.Send(HttpMethod.Delete, $"{route}/{id}"))
            AssertEnvelope(await GlJson(delete, HttpStatusCode.OK), 0, "PA-MSG-FX-DELETED");
        using (var deleted = await user.Send(HttpMethod.Delete, $"{route}/{id}"))
            AssertEnvelope(await GlJson(deleted, HttpStatusCode.BadRequest), 400, "PA-MSG-FX-NOTFOUND: 為替レートが見つかりません");

        var foreign = await user.Write(route, new { tenantId = Guid.NewGuid(), currencyCd = "EUR", rateDate = GlBusinessDay, rate = 1m },
            HttpStatusCode.Forbidden);
        AssertEnvelope(foreign, 403, "FX_FORBIDDEN");
        Assert.Equal(1, await grants.Where(r => r.ActionCode == "add").ExecuteDeleteAsync());
        using var denied = await user.Send(HttpMethod.Post, route, eur);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var remaining = (await user.Read(route + "?currencyCd=EUR")).GetProperty("data");
        Assert.Empty(remaining.EnumerateArray());

        static void AssertEnvelope(JsonElement body, int code, string message, bool hasData = false)
        {
            string[] fields = hasData ? ["code", "data", "message"] : ["code", "message"];
            Assert.Equal(fields, body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(code, body.GetProperty("code").GetInt32());
            Assert.Equal(message, body.GetProperty("message").GetString());
        }
    }
}
