using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<string> FxForwardLogin(Harness h)
    {
        var role = "fx_runtime_" + Guid.NewGuid().ToString("N");
        var reader = "fx_reader_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await using var connection = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var grant = new NpgsqlCommand($"""
            CREATE ROLE {role} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
            CREATE ROLE {reader} NOLOGIN NOSUPERUSER NOBYPASSRLS;
            DO $r$ DECLARE n text; BEGIN
              FOR n IN SELECT nspname FROM pg_namespace WHERE nspname='public' OR left(nspname,4)='cp6_' LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO {role}',n);
                EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {role}',n);
                -- 身份、会话及原结果使用主线的授权。专业来源单独只读。
                IF n LIKE 'cp6_auth%' OR n IN ('cp6_platform_admin_guard_v1','cp6_main_owner_v1','cp6_scope_authorization_v1') OR n='public' THEN
                  EXECUTE format('GRANT INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA %I TO {role}',n);
                  EXECUTE format('GRANT USAGE ON ALL SEQUENCES IN SCHEMA %I TO {role}',n);
                END IF;
                IF n NOT IN ('cp6_resource_source_v1','cp6_engineering_routing_v1') THEN
                  EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {role}',n);
                END IF;
              END LOOP;
            END $r$;
            REVOKE ALL ON ALL TABLES IN SCHEMA cp6_fin_mfg_v1 FROM {role};
            GRANT SELECT ON cp6_fin_mfg_v1.ledgers,cp6_fin_mfg_v1.members,cp6_fin_mfg_v1.contexts TO {role};
            GRANT INSERT,UPDATE ON cp6_fin_mfg_v1.contexts TO {role};
            GRANT USAGE ON SEQUENCE cp6_storage_core.rowversion_v1 TO {role};
            REVOKE ALL ON public."T_FxRate" FROM {role};
            GRANT SELECT("Id") ON public."T_FxRate" TO {role};
            GRANT USAGE ON SCHEMA cp6_fin_mfg_v1 TO {reader};
            GRANT SELECT ON cp6_fin_mfg_v1.ledgers TO {reader};
            GRANT SELECT("Id") ON public."T_FxRate" TO {reader};
            """, connection);
        await grant.ExecuteNonQueryAsync();
        var old = new CP6.Entity.DomainModels.Erp.FxRate { CurrencyCd = "EUR", RateDate = GlBusinessDay.ToDateTime(TimeOnly.MinValue), Rate = 9.123456m };
        h.Db.FxRates.Add(old);
        await h.Db.SaveChangesAsync();
        await h.Db.GetService<IMigrator>().MigrateAsync("20261201110000_FxRatePublicationV1");
        Assert.Equal(old.Rate, await h.Db.FxRates.AsNoTracking().Where(r => r.Id == old.Id).Select(r => r.Rate).SingleAsync());
        var runtime = new NpgsqlConnectionStringBuilder(connection.ConnectionString) { Username = role, Password = password };
        await using var user = new NpgsqlConnection(runtime.ConnectionString);
        await user.OpenAsync();
        await using var acl = new NpgsqlCommand("""
            SELECT has_function_privilege('cp6_fin_fx_v1.gate(uuid)','EXECUTE')
              AND has_function_privilege('cp6_fin_fx_v1.pin_context(uuid,uuid,uuid,uuid)','EXECUTE')
              AND has_function_privilege('cp6_fin_fx_v1.legacy_registered(uuid,text,text,boolean)','EXECUTE')
              AND NOT has_function_privilege('cp6_fin_fx_v1.guard_legacy()','EXECUTE')
              AND has_table_privilege('cp6_fin_fx_v1.facts','INSERT') AND NOT has_table_privilege('cp6_fin_fx_v1.facts','UPDATE')
              AND NOT has_table_privilege('cp6_fin_fx_v1.bases','INSERT') AND NOT has_table_privilege('cp6_fin_fx_v1.policies','UPDATE')
              AND NOT has_table_privilege('cp6_fin_mfg_v1.ledgers','UPDATE') AND NOT has_table_privilege('public."T_FxRate"','INSERT')
            """, user);
        Assert.Equal(true, await acl.ExecuteScalarAsync());
        await using var readOnly = new NpgsqlCommand("""
            SELECT has_function_privilege(@role,'cp6_fin_fx_v1.gate(uuid)','EXECUTE')
              AND NOT has_function_privilege(@role,'cp6_fin_fx_v1.pin_context(uuid,uuid,uuid,uuid)','EXECUTE')
              AND has_table_privilege(@role,'cp6_fin_fx_v1.series','SELECT')
              AND NOT has_table_privilege(@role,'cp6_fin_fx_v1.series','INSERT')
              AND NOT has_table_privilege(@role,'cp6_fin_fx_v1.observations','INSERT')
              AND NOT has_table_privilege(@role,'cp6_fin_fx_v1.legacy_fences','UPDATE')
            """, connection);
        readOnly.Parameters.AddWithValue("role", reader);
        Assert.Equal(true, await readOnly.ExecuteScalarAsync());
        return runtime.ConnectionString;
    }

    [CurrentPermissionPostgresFact]
    public async Task Fx_publication_forward_minimal_source_login_retries_original_and_rolls_back_rejected_first_root()
    {
        var name = await server.CreateIsolatedDatabaseAsync(FxBaselineMigration);
        await using var h = await SeedForDatabase(name);
        var runtime = await FxForwardLogin(h);
        var b = await FxSetup(h, "fx-forward", runtime);
        await using var host = b.Host;
        var identity = FxIdentity("SIM-A");
        var obs = await b.Maker.Write("/rate-creation-contexts", new { seriesIdentity = identity, policyId = b.Policy });
        Assert.DoesNotContain(obs.GetProperty("expectedHeads").EnumerateArray(), x => x.GetProperty("kind").GetString() == "PERIOD");
        Assert.Equal(2, obs.GetProperty("expectedHeads").EnumerateArray().Count(x => x.GetProperty("presence").GetString() == "ABSENT"));
        var invalid = FxInput(obs, new { seriesIdentity = identity, draft = FxContent(GlBusinessDay, true, "0") });
        await GlReject(b.Maker, "/rates/drafts", invalid, HttpStatusCode.UnprocessableEntity, "INVALID_RATE");
        var rejected = await b.Maker.Read($"/commands/{invalid["commandId"]!.GetValue<Guid>():D}?originalRouteKey=create");
        Assert.Equal("REJECTED", rejected.GetProperty("kind").GetString());
        Assert.Empty((await b.Maker.Read("/rates")).GetProperty("rows").EnumerateArray());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_fx_v1.policies SET available=false WHERE id={b.Policy}");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_fx_v1.policies SET available=true WHERE id={b.Policy}");
        var outdated = FxInput(obs, new { seriesIdentity = identity, draft = FxContent(GlBusinessDay, true) });
        await GlReject(b.Maker, "/rates/drafts", outdated, HttpStatusCode.PreconditionFailed, "HEAD_CHANGED");
        obs = await b.Maker.Write("/rate-creation-contexts", new { seriesIdentity = identity, policyId = b.Policy });
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE cp6_fin_fx_v1.sim_attempt;
            CREATE FUNCTION cp6_fin_fx_v1.sim_abort() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
              SET search_path=pg_catalog,pg_temp AS $f$ BEGIN
              IF nextval('cp6_fin_fx_v1.sim_attempt')<=3 THEN RAISE EXCEPTION '模拟提交中止' USING ERRCODE='40001'; END IF;
              RETURN NULL; END $f$;
            CREATE CONSTRAINT TRIGGER sim_abort AFTER INSERT ON cp6_fin_fx_v1.series DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.sim_abort();
            """);
        var valid = FxInput(obs, new { seriesIdentity = identity, draft = FxContent(GlBusinessDay, true) });
        await GlReject(b.Maker, "/rates/drafts", valid, HttpStatusCode.ServiceUnavailable, "TECHNICAL_RETRY");
        Assert.Equal(3, await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM cp6_fin_fx_v1.sim_attempt").SingleAsync());
        var original = $"/commands/{valid["commandId"]!.GetValue<Guid>():D}?originalRouteKey=create";
        Assert.Equal("NOT_OBSERVED", (await b.Maker.Read(original)).GetProperty("kind").GetString());
        var receipt = await b.Maker.Write("/rates/drafts", valid);
        Assert.Equal(receipt.GetRawText(), (await b.Maker.Read(original)).GetRawText());
        Assert.Equal(receipt.GetRawText(), (await b.Maker.Write("/rates/drafts", valid)).GetRawText());
        var root = receipt.GetProperty("seriesId").GetGuid();
        var release = await FxPublish(b, root);
        Assert.Equal("RELEASED", release.GetProperty("kind").GetString());
        await using var guard = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await guard.OpenAsync();
        await using var change = new NpgsqlCommand("UPDATE cp6_fin_fx_v1.facts SET revision=revision WHERE series_id=@root", guard);
        change.Parameters.AddWithValue("root", root);
        await Assert.ThrowsAsync<PostgresException>(() => change.ExecuteNonQueryAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Fx_publication_absence_race_wrong_root_independence_and_current_authority()
    {
        await using var h = await Seed();
        var b = await FxSetup(h, "fx-cas");
        await using var host = b.Host;
        var identity = FxIdentity("SIM-A");
        var q = new { seriesIdentity = identity, policyId = b.Policy };
        var a = FxInput(await b.Maker.Write("/rate-creation-contexts", q), new { seriesIdentity = identity, draft = FxContent(GlBusinessDay, true) });
        var z = FxInput(await b.Reviewer.Write("/rate-creation-contexts", q), new { seriesIdentity = identity, draft = FxContent(GlBusinessDay, true) });
        var responses = await Task.WhenAll(b.Maker.Send(HttpMethod.Post, "/rates/drafts", a), b.Reviewer.Send(HttpMethod.Post, "/rates/drafts", z));
        using var first = responses[0];
        using var second = responses[1];
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.PreconditionFailed);
        var maker = first.IsSuccessStatusCode ? b.Maker : b.Reviewer;
        var reviewer = first.IsSuccessStatusCode ? b.Reviewer : b.Maker;
        var root = Assert.Single((await maker.Read("/rates")).GetProperty("rows").EnumerateArray()).GetProperty("id").GetGuid();
        const string legacy = "api/erp/fx-rate";
        var legacyRow = new { currencyCd = "USD", rateDate = GlBusinessDay, rate = 7.123456m };
        await GlReject(maker, legacy, legacyRow, HttpStatusCode.Conflict, "FX_OWNER_REQUIRED");
        using (var governed = await maker.Send(HttpMethod.Get, legacy + "/resolve?currencyCd=USD"))
            Assert.Equal(HttpStatusCode.Conflict, governed.StatusCode);
        using (var all = await maker.Send(HttpMethod.Get, legacy + "?currencyCd=%20"))
            Assert.Equal(HttpStatusCode.Conflict, all.StatusCode);
        var saved = await maker.Write(legacy, new { currencyCd = "EUR", rateDate = GlBusinessDay, rate = 9.123456m });
        var oldId = saved.GetProperty("data").GetProperty("id").GetGuid();
        Assert.Equal(9.123456m, (await maker.Read(legacy + "/resolve?currencyCd=EUR&asOf=" + GlBusinessDay.ToString("yyyy-MM-dd"))).GetProperty("data").GetDecimal());
        await using (var connection = new NpgsqlConnection(h.Db.Database.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var move = new NpgsqlCommand("""UPDATE public."T_FxRate" SET "CurrencyCd"='USD' WHERE "Id"=@id""", connection);
            move.Parameters.AddWithValue("id", oldId);
            var guarded = await Assert.ThrowsAsync<PostgresException>(() => move.ExecuteNonQueryAsync());
            Assert.Contains("FX_OWNER_REQUIRED", guarded.MessageText);
        }
        var head = await FxHead(maker, root);
        var proposal = head.GetProperty("detail").GetProperty("proposal").GetProperty("id").GetGuid();
        await maker.Write($"/proposals/{proposal}/submit", FxInput(head));
        await GlReject(maker, $"/proposals/{proposal}/decisions", FxInput(await FxHead(maker, root),
            new { decision = "APPROVE", basisIds = new[] { b.Basis } }), HttpStatusCode.Forbidden, "INDEPENDENT_REVIEW_REQUIRED");
        // 独立依据由实际制作者准备，以便两个首建竞争者都可获胜。
        var verifierBasis = Guid.NewGuid();
        var author = (await FxHead(maker, root)).GetProperty("detail").GetProperty("version").GetProperty("maker").GetGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.bases VALUES({h.Tenant},{b.Ledger},{b.Policy},{verifierBasis},{author},'新依据',true)
            """);
        await GlReject(reviewer, $"/proposals/{proposal}/decisions", FxInput(await FxHead(reviewer, root),
            new { decision = "APPROVE", basisIds = new[] { verifierBasis } }), HttpStatusCode.PreconditionFailed, "APPROVAL_STALE");
        var revised = await maker.Write($"/rates/{root}/revisions", FxInput(await FxHead(maker, root), new { draft = FxContent(GlBusinessDay, true) }));
        proposal = revised.GetProperty("proposalId").GetGuid();
        await maker.Write($"/proposals/{proposal}/submit", FxInput(await FxHead(maker, root)));
        var dec = await reviewer.Write($"/proposals/{proposal}/decisions", FxInput(await FxHead(reviewer, root),
            new { decision = "APPROVE", basisIds = new[] { verifierBasis } }));
        var did = dec.GetProperty("decisionId").GetGuid();
        var preview = await reviewer.Write($"/rates/{root}/release-preview", FxInput(await FxHead(reviewer, root), new { decisionId = did }));
        await GlReject(reviewer, $"/rates/{root}/release", FxInput(preview, new { decisionId = Guid.NewGuid() }),
            HttpStatusCode.PreconditionFailed, "APPROVAL_STALE");
        await GlReject(reviewer, $"/rates/{root}/release", FxInput(preview, new { decisionId = did, draft = FxContent(GlBusinessDay, true, "0.000000000001") }),
            HttpStatusCode.PreconditionFailed, "APPROVAL_STALE");
        var other = Guid.NewGuid();
        await GlReject(reviewer, $"/rates/{other}/release", FxInput(preview, new { decisionId = did }), HttpStatusCode.PreconditionFailed, "OBJECT_CONTEXT_MISMATCH");
        var tenantMenu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "erp-fx-rate");
        var stolen = reviewer.Context;
        reviewer.Context = maker.Context;
        using (var denied = await reviewer.Send(HttpMethod.Get, "/rates")) Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        reviewer.Context = stolen;
        var otherLedger = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            SELECT tenant_id,{otherLedger},environment_id,mode,legal_entity_key,'SIM-OTHER-BOOK',currency,business_date
              FROM cp6_fin_mfg_v1.ledgers WHERE tenant_id={h.Tenant} AND id={b.Ledger};
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id)
            SELECT tenant_id,{otherLedger},subject_id FROM cp6_fin_mfg_v1.members WHERE tenant_id={h.Tenant} AND ledger_id={b.Ledger}
            """);
        var book = (await reviewer.Read("/options")).GetProperty("choices").EnumerateArray()
            .Single(c => c.GetProperty("scope").GetProperty("ledgerKey").GetString() == "SIM-OTHER-BOOK");
        Assert.Equal("POLICY_UNPROVEN", book.GetProperty("policyStatus").GetString());
        reviewer.Context = book.GetProperty("contextToken").GetGuid();
        await GlReject(reviewer, $"/rates/{root}/release", FxInput(preview, new { decisionId = did }),
            HttpStatusCode.NotFound, "NOT_FOUND_OR_NOT_VISIBLE");
        reviewer.Context = stolen;
        foreach (var field in new[] { "owner", "tenantId" })
        {
            var spoof = FxInput(preview, new { decisionId = did });
            spoof[field] = h.User;
            await GlReject(reviewer, $"/rates/{root}/release", spoof, HttpStatusCode.Forbidden, "FX_FORBIDDEN");
        }
        await h.Db.Sys_RoleActions.Where(r => r.RoleId == 72 && r.MenuId == tenantMenu.MenuId && r.ActionCode == "release").ExecuteDeleteAsync();
        await GlReject(reviewer, $"/rates/{root}/release", FxInput(preview, new { decisionId = did }), HttpStatusCode.Forbidden, "FX_FORBIDDEN");
        var current = await FxHead(maker, root);
        Assert.Equal("SUSPENDED", current.GetProperty("detail").GetProperty("control").GetProperty("state").GetString());
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "erp-fx-rate", FieldName = "Rate", Access = 3 });
        await h.Db.SaveChangesAsync();
        using var hidden = await maker.Send(HttpMethod.Get, $"/rates/{root}/workflow-context");
        Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
    }
}
