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
    private const string FxApi = "api/fin/fx/v1";
    private const string FxBaselineMigration = "20261201070000_MesExecutionIntent";
    private static readonly string[] FxActions = ["read","source-read","draft","submit","review","release","suspend",
        "retire","restore-request","restore-review","restore-execute","history","resolve","add","edit","del"];

    private sealed record FxBoard(GlClient Maker, GlClient Reviewer, Guid Ledger, Guid Policy, Guid Basis, AuthenticationApiProcess Host);
    private async Task<FxBoard> FxSetup(Harness h, string tag, string? connection = null, bool transactionPurpose = false, string legal = "SIM-LEGAL")
    {
        var actors = await SeedGlBoard(h, tag,legal:legal);
        foreach (var action in FxActions) await GrantLegacyAuthorityAction(h, "erp-fx-rate", action);
        var policy = Guid.NewGuid();
        var basis = Guid.NewGuid();
        var purposes = transactionPurpose ? new[] { "QUOTE_ESTIMATE", "REPORT_DISCLOSURE", "TRANSACTION_FREEZE" }
            : new[] { "QUOTE_ESTIMATE", "REPORT_DISCLOSURE" };
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.policies VALUES({h.Tenant},{actors.Ledger},{policy},'CNY',ARRAY['CNY','USD','EUR'],
              'SIM-RATE',{purposes},ARRAY['SIM-A','SIM-B'],ARRAY[1,1],
              'LATEST_ON_OR_BEFORE',7,true,'[2020-01-01,)'::daterange,true);
            INSERT INTO cp6_fin_fx_v1.bases VALUES({h.Tenant},{actors.Ledger},{policy},{basis},{h.User},'模拟专业依据',true);
            INSERT INTO cp6_fin_fx_v1.source_observations
              SELECT {h.Tenant},{actors.Ledger},{policy},p.key,'USD','SIM-原始观察/'||v.val,{GlBusinessDay},
                v.val::numeric,'2020-01-01T00:00:00Z'::timestamptz,true FROM (VALUES('SIM-A'),('SIM-B')) p(key)
                CROSS JOIN (VALUES('1234567890123456.123456789012'),('0.000000000001')) v(val);
            INSERT INTO cp6_fin_fx_v1.qualifications
              SELECT {h.Tenant},{actors.Ledger},{policy},a.subject,k.action,clock_timestamp()+interval '1 hour'
              FROM (VALUES ({h.User}),({actors.Checker})) a(subject)
              CROSS JOIN (VALUES ('review'),('release'),('restore-review'),('restore-execute')) k(action)
            """);
        var host = await AuthenticationApiProcess.Start(connection ?? h.Db.Database.GetConnectionString()!, GlHostSettings());
        try
        {
            var maker = new GlClient(host, await Login(host, h), FxApi);
            var reviewer = new GlClient(host, await Login(host, "gl-checker-" + tag, "Price1!Password", h.Tenant.ToString("N")), FxApi);
            foreach (var client in new[] { maker, reviewer })
                client.Context = Assert.Single((await client.Read("/options")).GetProperty("choices").EnumerateArray()).GetProperty("contextToken").GetGuid();
            return new(maker, reviewer, actors.Ledger, policy, basis, host);
        }
        catch { await host.DisposeAsync(); throw; }
    }

    private static object FxIdentity(string provider) => new
    {
        baseCurrency = "CNY",
        quoteCurrency = "USD",
        rateType = "SIM-RATE",
        sourceProviderKey = provider,
        quoteConvention = "BASE_PER_ONE_QUOTE",
        code = provider
    };
    private static object FxContent(DateOnly from, bool activate, string rate = "1234567890123456.123456789012",
        string purpose = "QUOTE_ESTIMATE") =>
        new
        {
            rateDate = GlBusinessDay,
            validFrom = from,
            rate,
            sourceObservationRef = "SIM-原始观察/" + rate,
            observedAt = "2020-01-01T00:00:00Z",
            allowedUses = new[] { purpose },
            activateIntent = activate
        };

    private static JsonObject FxInput(JsonElement obs, object? extra = null, Guid? key = null)
    {
        var result = extra == null ? new JsonObject() : JsonSerializer.SerializeToNode(extra)!.AsObject();
        result["commandId"] = key ?? Guid.NewGuid();
        result["observationId"] = obs.GetProperty("observationId").GetGuid();
        result["expectedHeads"] = JsonNode.Parse(obs.GetProperty("expectedHeads").GetRawText());
        result["reason"] = "隔离汇率验收";
        return result;
    }
    private static Task<JsonElement> FxHead(GlClient client, Guid root, string purpose = "CONTENT") =>
        client.Read($"/rates/{root}/workflow-context?purpose={purpose}");
    private static async Task<Guid> FxCreate(FxBoard b, string provider, bool activate = true, string rate = "1234567890123456.123456789012",
        string purpose = "QUOTE_ESTIMATE")
    {
        var identity = FxIdentity(provider);
        var obs = await b.Maker.Write("/rate-creation-contexts", new { seriesIdentity = identity, policyId = b.Policy });
        var command = FxInput(obs, new { seriesIdentity = identity, draft = FxContent(GlBusinessDay, activate, rate, purpose) });
        return (await b.Maker.Write("/rates/drafts", command)).GetProperty("seriesId").GetGuid();
    }

    private static async Task<JsonElement> FxPublish(FxBoard b, Guid root)
    {
        var (preview, decisionId) = await FxReleasePreview(b, root);
        return await b.Reviewer.Write($"/rates/{root}/release", FxInput(preview, new { decisionId }));
    }

    private static async Task<(JsonElement Preview, Guid DecisionId)> FxReleasePreview(FxBoard b, Guid root)
    {
        var obs = await FxHead(b.Maker, root);
        var proposal = obs.GetProperty("detail").GetProperty("proposal").GetProperty("id").GetGuid();
        await b.Maker.Write($"/proposals/{proposal}/submit", FxInput(obs));
        var decision = await b.Reviewer.Write($"/proposals/{proposal}/decisions", FxInput(await FxHead(b.Reviewer, root),
            new { decision = "APPROVE", basisIds = new[] { b.Basis } }));
        var decisionId = decision.GetProperty("decisionId").GetGuid();
        var preview = await b.Reviewer.Write($"/rates/{root}/release-preview", FxInput(await FxHead(b.Reviewer, root), new { decisionId }));
        return (preview, decisionId);
    }

    private static async Task<(Guid Id, Guid Decision, JsonElement Apply)> FxApproveRestore(FxBoard b, Guid root)
    {
        var preparation = await FxHead(b.Maker, root, "RESTORE");
        var command = FxInput(preparation, new { basisIds = new[] { b.Basis } });
        var receipt = await b.Maker.Write($"/rates/{root}/restore-requests", command);
        Assert.Equal(receipt.GetRawText(), (await b.Maker.Write($"/rates/{root}/restore-requests", command)).GetRawText());
        var id = receipt.GetProperty("requestId").GetGuid();
        var listing = await b.Reviewer.Read("/restore-requests");
        Assert.Contains(listing.GetProperty("rows").EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);
        var path = $"/restore-requests/{id}/review-context";
        var self = FxInput(await b.Maker.Read(path), new { decision = "APPROVE", basisIds = new[] { b.Basis } });
        await GlReject(b.Maker, $"/restore-requests/{id}/decisions", self, HttpStatusCode.Forbidden, "INDEPENDENT_REVIEW_REQUIRED");
        var observed = await b.Reviewer.Read(path);
        var accepted = await b.Reviewer.Write($"/restore-requests/{id}/decisions",
            FxInput(observed, new { decision = "APPROVE", basisIds = new[] { b.Basis } }));
        var apply = await b.Maker.Read(path + "?execute=true");
        var decision = apply.GetProperty("detail").GetProperty("decision");
        Assert.Equal("FX_RESTORE", decision.GetProperty("kind").GetString());
        Assert.Equal(decision.GetProperty("requestRef").GetRawText(), decision.GetProperty("subjectRef").GetRawText());
        Assert.Equal(id, decision.GetProperty("requestRef").GetProperty("id").GetGuid());
        return (id, accepted.GetProperty("decisionId").GetGuid(), apply);
    }

    [CurrentPermissionPostgresFact]
    public async Task Fx_publication_paused_successor_invalidates_independent_restore_and_preserves_original()
    {
        await using var h = await Seed();
        var b = await FxSetup(h, "fx-restore");
        await using var host = b.Host;
        var root = await FxCreate(b, "SIM-A");
        var first = await FxPublish(b, root);
        var state = await FxHead(b.Maker, root);
        Assert.Equal("ENABLED", state.GetProperty("detail").GetProperty("control").GetProperty("state").GetString());
        var suspend = FxInput(state, new { action = "SUSPEND" });
        var paused = await b.Maker.Write($"/rates/{root}/control", suspend);
        var old = await FxApproveRestore(b, root);
        await GlReject(b.Maker, $"/rates/{root}/control", FxInput(old.Apply, new { action = "RESTORE", decisionId = first.GetProperty("decisionId") }),
            HttpStatusCode.Conflict, "RESTORE_APPROVAL_REQUIRED");
        await b.Maker.Write($"/rates/{root}/revisions", FxInput(await FxHead(b.Maker, root), new { draft = FxContent(GlBusinessDay.AddDays(2), false, "0.000000000001") }));
        await FxPublish(b, root);
        var changed = await FxHead(b.Maker, root);
        Assert.Equal("SUSPENDED", changed.GetProperty("detail").GetProperty("control").GetProperty("state").GetString());
        Assert.Equal(2, changed.GetProperty("detail").GetProperty("timeline").GetProperty("segments").GetArrayLength());
        var staleRequest = (await b.Reviewer.Read("/restore-requests")).GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == old.Id);
        Assert.Equal("STALE", staleRequest.GetProperty("state").GetString());
        Assert.Equal("APPROVED", staleRequest.GetProperty("originalState").GetString());
        await GlReject(b.Maker, $"/rates/{root}/control", FxInput(old.Apply, new { action = "RESTORE", decisionId = old.Decision }),
            HttpStatusCode.PreconditionFailed, "RESTORE_SUBJECT_STALE");
        var again = await FxApproveRestore(b, root);
        var subject = again.Apply.GetProperty("detail").GetProperty("subject");
        Assert.Equal(2, subject.GetProperty("memberVersionRefs").GetArrayLength());
        var restore = FxInput(again.Apply, new { action = "RESTORE", decisionId = again.Decision });
        var accepted = await b.Maker.Write($"/rates/{root}/control", restore);
        Assert.Equal("ENABLED", accepted.GetProperty("kind").GetString());
        Assert.Equal(paused.GetRawText(), (await b.Maker.Read($"/commands/{suspend["commandId"]!.GetValue<Guid>():D}?originalRouteKey=suspend")).GetRawText());
        Assert.Equal(accepted.GetRawText(), (await b.Maker.Write($"/rates/{root}/control", restore)).GetRawText());
        restore["reason"] = "异体";
        await GlReject(b.Maker, $"/rates/{root}/control", restore, HttpStatusCode.Conflict, "OPERATION_INPUT_CONFLICT");
        var versions = await b.Maker.Read($"/rates/{root}/versions");
        Assert.Equal(2, versions.GetArrayLength());
        await b.Maker.Write($"/rates/{root}/control", FxInput(await FxHead(b.Maker, root), new { action = "RETIRE" }));
        using var after = await b.Maker.Send(HttpMethod.Get, $"/rates/{root}/workflow-context?purpose=RESTORE");
        Assert.Equal(HttpStatusCode.Conflict, after.StatusCode);
    }

    [CurrentPermissionPostgresFact]
    public async Task Fx_publication_only_unique_direct_rate_uses_policy_date_purpose_and_exact_decimal()
    {
        await using var h = await Seed();
        var b = await FxSetup(h, "fx-resolve");
        await using var host = b.Host;
        object Query(string currency, DateOnly day, string purpose = "QUOTE_ESTIMATE", string path = "DIRECT", string basis = "CNY") =>
            new { baseCurrency = basis, quoteCurrency = currency, businessDate = day, purpose, rateType = "SIM-RATE", policyId = b.Policy, path };
        var day = GlBusinessDay;
        await GlReject(b.Maker, "/rate-creation-contexts", new { seriesIdentity = FxIdentity("SIM-A"), policyId = Guid.NewGuid() },
            HttpStatusCode.UnprocessableEntity, "POLICY_UNPROVEN");
        await GlReject(b.Maker, "/resolutions", Query("USD", day), HttpStatusCode.UnprocessableEntity, "MISSING_RATE");
        await GlReject(b.Maker, "/resolutions", Query("", day), HttpStatusCode.UnprocessableEntity, "INVALID_CURRENCY");
        var sameCurrency = await b.Maker.Write("/resolutions", Query("CNY", day));
        Assert.Equal("IDENTITY", sameCurrency.GetProperty("kind").GetString());
        Assert.Equal("1.000000000000", sameCurrency.GetProperty("rateValue").GetString());
        foreach (var path in new[] { "INVERSE", "TRIANGULAR" })
            await GlReject(b.Maker, "/resolutions", Query("USD", day, path: path), HttpStatusCode.UnprocessableEntity, "UNSUPPORTED_RATE_PATH");
        await GlReject(b.Maker, "/resolutions", Query("CNY", day, basis: "USD"), HttpStatusCode.UnprocessableEntity, "UNSUPPORTED_RATE_PATH");
        var root = await FxCreate(b, "SIM-A");
        await FxPublish(b, root);
        var exact = await b.Maker.Write("/resolutions", Query("USD", day.AddDays(7)));
        Assert.Equal("1234567890123456.123456789012", exact.GetProperty("rateValue").GetString());
        Assert.False(exact.GetProperty("isExecutionPermit").GetBoolean());
        var detail = await b.Maker.Read($"/rates/{root}");
        Assert.False(detail.GetProperty("isExecutionPermit").GetBoolean());
        Assert.False(detail.TryGetProperty("observationId", out _));
        var staleRate = FxInput(await FxHead(b.Maker, root), new { action = "SUSPEND" });
        staleRate["observationId"] = exact.GetProperty("resolutionId").GetGuid();
        await GlReject(b.Maker, $"/rates/{root}/control", staleRate, HttpStatusCode.NotFound, "NOT_FOUND_OR_NOT_VISIBLE");
        var observed = await FxHead(b.Maker, root);
        var originalObservation = observed.GetProperty("observationId").GetGuid();
        var expired = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.observations(tenant_id,ledger_id,id,context_id,actor_id,kind,body,expires_at)
            SELECT tenant_id,ledger_id,{expired},context_id,actor_id,kind,body,clock_timestamp()-interval '1 second'
            FROM cp6_fin_fx_v1.observations WHERE tenant_id={h.Tenant} AND ledger_id={b.Ledger} AND id={originalObservation}
            """);
        var staleCommand = FxInput(observed, new { action = "SUSPEND" });
        staleCommand["observationId"] = expired;
        await GlReject(b.Maker, $"/rates/{root}/control", staleCommand, HttpStatusCode.PreconditionFailed, "FX_CONTEXT_STALE");
        await GlReject(b.Maker, "/resolutions", Query("USD", day.AddDays(8)), HttpStatusCode.UnprocessableEntity, "STALE_RATE");
        await GlReject(b.Maker, "/resolutions", Query("USD", day.AddDays(-1)), HttpStatusCode.UnprocessableEntity, "MISSING_RATE");
        await GlReject(b.Maker, "/resolutions", Query("USD", day, "PERIOD_REVALUATION"), HttpStatusCode.UnprocessableEntity, "PURPOSE_UNSUPPORTED");
        var second = await FxCreate(b, "SIM-B");
        await FxPublish(b, second);
        await GlReject(b.Maker, "/resolutions", Query("USD", day), HttpStatusCode.Conflict, "AMBIGUOUS_RATE");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_fx_v1.policies SET available=false WHERE id={b.Policy}");
        await GlReject(b.Maker, "/resolutions", Query("USD", day), HttpStatusCode.ServiceUnavailable, "SOURCE_UNPROVEN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.members SET enabled=false WHERE tenant_id={h.Tenant} AND ledger_id={b.Ledger} AND subject_id={h.User}
            """);
        var unavailable = await b.Maker.Read("/options");
        Assert.Equal("UNPROVEN", unavailable.GetProperty("kind").GetString());
        Assert.Empty(unavailable.GetProperty("choices").EnumerateArray());
    }

    [CurrentPermissionPostgresFact]
    public async Task Fx_publication_competing_restore_and_release_retry_full_commit_and_recover_lost_reply_by_original_key()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var b = await FxSetup(h, "fx-compete");
        await using var host = b.Host;
        var root = await FxCreate(b, "SIM-A", activate: false);
        await FxPublish(b, root);
        Assert.Equal("SUSPENDED", (await FxHead(b.Maker, root)).GetProperty("detail").GetProperty("control").GetProperty("state").GetString());
        var restore = await FxApproveRestore(b, root);
        await b.Maker.Write($"/rates/{root}/revisions", FxInput(await FxHead(b.Maker, root),
            new { draft = FxContent(GlBusinessDay.AddDays(4), false) }));
        var (preview, decisionId) = await FxReleasePreview(b, root);
        var activate = FxInput(restore.Apply, new { action = "RESTORE", decisionId = restore.Decision });
        var publish = FxInput(preview, new { decisionId });
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE cp6_fin_fx_v1.sim_compete_attempt;
            CREATE FUNCTION cp6_fin_fx_v1.sim_compete_abort() RETURNS trigger LANGUAGE plpgsql
              SET search_path=pg_catalog,pg_temp AS $f$ BEGIN
                IF nextval('cp6_fin_fx_v1.sim_compete_attempt')=1 THEN RAISE EXCEPTION '模拟已确认中止' USING ERRCODE='40001'; END IF;
                RETURN NULL;
              END $f$;
            CREATE CONSTRAINT TRIGGER sim_compete AFTER INSERT ON cp6_fin_fx_v1.outbox DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.sim_compete_abort()
            """);
        var sent = await Task.WhenAll(b.Maker.Send(HttpMethod.Post, $"/rates/{root}/control", activate),
            b.Reviewer.Send(HttpMethod.Post, $"/rates/{root}/release", publish));
        // 模拟两份响应正文均未交付。只能从两个原路由和原键重建结果。
        foreach (var response in sent) response.Dispose();
        var enabled = await b.Maker.Read($"/commands/{activate["commandId"]!.GetValue<Guid>():D}?originalRouteKey=restore-execute");
        var released = await b.Reviewer.Read($"/commands/{publish["commandId"]!.GetValue<Guid>():D}?originalRouteKey=release");
        Assert.Single(new[] { enabled, released }, r => r.GetProperty("kind").GetString() == "REJECTED");
        var restored = enabled.GetProperty("kind").GetString() == "ENABLED";
        var workflow = (await FxHead(b.Maker, root)).GetProperty("detail");
        Assert.Equal(restored ? "ENABLED" : "SUSPENDED", workflow.GetProperty("control").GetProperty("state").GetString());
        Assert.Equal(restored ? 1 : 2, workflow.GetProperty("timeline").GetProperty("segments").GetArrayLength());
        var client = restored ? b.Maker : b.Reviewer;
        var original = restored ? activate : publish;
        var path = $"/rates/{root}/" + (restored ? "control" : "release");
        Assert.Equal((restored ? enabled : released).GetRawText(), (await client.Write(path, original)).GetRawText());
        original["reason"] = "改变正文";
        await GlReject(client, path, original, HttpStatusCode.Conflict, "OPERATION_INPUT_CONFLICT");
        Assert.Equal(2L, await h.Db.Database.SqlQueryRaw<long>("SELECT last_value AS \"Value\" FROM cp6_fin_fx_v1.sim_compete_attempt").SingleAsync());
    }
}
