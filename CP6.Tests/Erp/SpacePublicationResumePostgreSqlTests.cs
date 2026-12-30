using System.Net;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Space;
using CP6.Space.Application;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static Task<AuthenticationApiProcess> ResumeHost(SealFixture f, TimeSpan? requestTimeout = null)
    {
        var settings = SpaceDesignSettings(f.H.Tenant, f.Input.SiteId);
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D");
        return AuthenticationApiProcess.Start(f.H.Db.Database.GetConnectionString()!, settings, requestTimeout: requestTimeout);
    }

    private static string ResumeLookup(Guid id, string key) =>
        $"operations/lookup?operationKind=SOURCE_DELIVERY_RESUME&targetKey=source-resume:{id:D}:QUERY_ORIGINAL&operationKey={key}";

    private static object ResumeBody(PublicationDeliveryResult current, string reason = "核实原件",
        string step = "QUERY_ORIGINAL", long? expected = null) => new
    {
        current.AttemptId, expectedAttemptRevision = (expected ?? current.AttemptRevision).ToString(),
        step, contextRef = "space-review", reason
    };

    private static async Task<byte[]> ResumeCall(AuthenticationApiProcess host, Dictionary<string, string> actor,
        string path, HttpStatusCode status = HttpStatusCode.OK, object? body = null, string? key = null)
    {
        using var request = OperationsRequest(actor, body == null ? HttpMethod.Get : HttpMethod.Post, PublicationPath + path, body);
        if (key != null) request.Headers.Add("Idempotency-Key", key);
        using var response = await host.Send(request);
        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await response.Content.ReadAsByteArrayAsync();
    }

    // 只在隔离库的串行化读门注入四次冲突。序列不随回滚撤销，随后可按同一原号重试。
    private static Task ExhaustDeliveryRead(SealFixture f) => f.H.Db.Database.ExecuteSqlRawAsync("""
        CREATE SEQUENCE public.delivery_read_count;
        CREATE FUNCTION public.fail_delivery_read() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF current_setting('transaction_isolation') = 'serializable'
            AND nextval('public.delivery_read_count') <= 4 THEN
            RAISE EXCEPTION 'SIMULATED_READ_CONFLICT' USING ERRCODE='40001';
          END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER fail_delivery_read BEFORE UPDATE ON cp6_platform_admin_guard_v1.root
          FOR EACH ROW EXECUTE FUNCTION public.fail_delivery_read();
        """);

    private static async Task CheckDeliveryRetry(AuthenticationApiProcess host, Dictionary<string, string> actor,
        string path, object body, string key, string lookup)
    {
        var failure = await ResumeCall(host, actor, path, HttpStatusCode.ServiceUnavailable, body, key);
        Assert.Contains("TECHNICAL_RETRY", Encoding.UTF8.GetString(failure));
        Assert.Contains("retry-same-request", Encoding.UTF8.GetString(failure));
        await ResumeCall(host, actor, lookup, HttpStatusCode.NotFound);
        var result = await ResumeCall(host, actor, path, body: body, key: key);
        Assert.Equal(result, await ResumeCall(host, actor, path, body: body, key: key));
        Assert.Equal(result, await ResumeCall(host, actor, lookup));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_G_registration_read_conflict_rolls_back_and_same_key_registers_once()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        await using var host = await ResumeHost(f, TimeSpan.FromSeconds(60));
        var actor = await Login(host, f.H);
        await ExhaustDeliveryRead(f);
        var target = SpacePublicationParticipant.DeliveryKey(seal.PublicationId, body.TargetId);
        await CheckDeliveryRetry(host, actor, $"publications/{seal.PublicationId:D}/deliveries", body, "register-g",
            $"operations/lookup?operationKind=SOURCE_DELIVER&targetKey={target}&operationKey=register-g");
        Assert.Equal(1, await f.H.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_publication_v1.delivery_attempts WHERE publication_id={seal.PublicationId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_G_resume_read_conflict_rolls_back_and_same_key_observes_once()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var r = await Send(s, await Activate(s));
        await using var host = await ResumeHost(f, TimeSpan.FromSeconds(60));
        var actor = await Login(host, f.H);
        await ExhaustDeliveryRead(f);
        await CheckDeliveryRetry(host, actor, $"deliveries/{r.DeliveryId:D}/resume", ResumeBody(r), "resume-g",
            ResumeLookup(r.DeliveryId, "resume-g"));
        // 同一读门用在已经提交的原查上，冲突耗尽绝不能把原操作说成未办理。
        await f.H.Db.Database.ExecuteSqlRawAsync("ALTER SEQUENCE public.delivery_read_count RESTART WITH 1");
        var unavailable = await ResumeCall(host, actor, ResumeLookup(r.DeliveryId, "resume-g"), HttpStatusCode.ServiceUnavailable);
        Assert.Contains("SPACE_PUBLICATION_UNKNOWN", Encoding.UTF8.GetString(unavailable));
        await ResumeCall(host, actor, ResumeLookup(r.DeliveryId, "resume-g"));
        Assert.Equal(r.AttemptRevision + 1, (await f.Service.DeliveryAsync(r.DeliveryId, default)).AttemptRevision);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_G_first_references_only_for_original_reader()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var peer = await DeliveryPeer(f.H);
        await using var host = await ResumeHost(f, TimeSpan.FromSeconds(60));
        var actor = await Login(host, f.H);
        var other = await DocumentReviewerLogin(host, f.H, peer.User);
        var path = $"deliveries/{s.Held.DeliveryId:D}?view=progress";
        var mine = JsonSerializer.Deserialize<JsonElement>(await ResumeCall(host, actor, path));
        var refs = mine.GetProperty("firstRegistration");
        Assert.Equal("context-a", refs.GetProperty("contextRef").GetString());
        Assert.Equal("wms-v1", refs.GetProperty("adapterRef").GetString());
        Assert.Equal(2, refs.EnumerateObject().Count());
        var theirs = JsonSerializer.Deserialize<JsonElement>(await ResumeCall(host, other, path));
        Assert.False(theirs.TryGetProperty("firstRegistration", out _));
        var queued = await Activate(s);
        var active = JsonSerializer.Deserialize<JsonElement>(await ResumeCall(host, actor, path));
        Assert.False(active.TryGetProperty("firstRegistration", out _));
        await PeerTransport(s, peer).StopAsync(queued.AttemptId, queued.AttemptRevision);
        var stopped = JsonSerializer.Deserialize<JsonElement>(await ResumeCall(host, actor, path));
        Assert.True(JsonElement.DeepEquals(refs, stopped.GetProperty("firstRegistration")));
        var handler = JsonSerializer.Deserialize<JsonElement>(await ResumeCall(host, other, path));
        Assert.False(handler.TryGetProperty("firstRegistration", out _));
        await RevokeTransferAction(f.H, "space", "model:read");
        var hidden = await ResumeCall(host, actor, path, HttpStatusCode.NotFound);
        Assert.Equal(hidden, await ResumeCall(host, actor, $"deliveries/{Guid.NewGuid():D}?view=progress", HttpStatusCode.NotFound));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_F_A_two_keys_race_one_observation_and_restart_keeps_both_originals()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var r = await Send(s, q);
        var path = $"deliveries/{q.DeliveryId:D}/resume";
        var keys = new[] { "resume-a", "resume-b" };
        byte[][] results;
        // 两个页面均先取到相同的可办头，再同时提交。请求期限与页面一致。
        await using (var host = await ResumeHost(f, TimeSpan.FromSeconds(60)))
        {
            var actor = await Login(host, f.H);
            foreach (var _ in keys)
            {
                var view = JsonSerializer.Deserialize<JsonElement>(
                    await ResumeCall(host, actor, $"deliveries/{q.DeliveryId:D}?view=progress"));
                Assert.Equal(r.AttemptRevision, view.GetProperty("current").GetProperty("attemptRevision").GetInt64());
                Assert.Equal("QUERY_ORIGINAL", Assert.Single(view.GetProperty("allowedSteps").EnumerateArray()).GetString());
            }
            results = await Task.WhenAll(keys.Select(k => ResumeCall(host, actor, path, body: ResumeBody(r), key: k)));
            for (var i = 0; i < keys.Length; i++)
            {
                var item = JsonSerializer.Deserialize<JsonElement>(results[i]);
                Assert.Equal(keys[i], item.GetProperty("operationKey").GetString());
                Assert.Equal("SOURCE_DELIVERY_RESUME", item.GetProperty("operationKind").GetString());
                Assert.Equal((r.AttemptRevision + 1).ToString(), item.GetProperty("attemptRevision").GetString());
                Assert.Equal("OPEN", item.GetProperty("wmsAdoption").GetString());
                Assert.DoesNotContain("WMSA1:", Encoding.UTF8.GetString(results[i]));
            }
            Assert.Equal(results[0], await ResumeCall(host, actor, path, body: ResumeBody(r), key: keys[0]));
            await ResumeCall(host, actor, path, HttpStatusCode.Conflict, ResumeBody(r, "异体"), keys[0]);
            await ResumeCall(host, actor, path, HttpStatusCode.PreconditionFailed,
                ResumeBody(r, expected: long.MaxValue), "stale");
        }
        Assert.Equal(r.AttemptRevision + 1, (await f.Service.DeliveryAsync(q.DeliveryId, default)).AttemptRevision);
        await using var restarted = await ResumeHost(f);
        var reader = await Login(restarted, f.H);
        for (var i = 0; i < keys.Length; i++)
            Assert.Equal(results[i], await ResumeCall(restarted, reader, ResumeLookup(q.DeliveryId, keys[i])));
        Assert.Equal("HOLD_OWNER_GATE", (await f.Service.LookupDeliveryAsync(q.TargetKey, s.Held.OperationKey, default)).TransportState);
        Assert.Equal("QUEUED", (await f.Service.LookupDeliveryAsync(q.TargetKey, q.OperationKey, default)).TransportState);
        Assert.Equal(0, await QueuedCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_F_B_unknown_without_committed_absence_never_redispatches()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var r = await TransportCall(s, t => t.DispatchAsync(q.AttemptId, q.AttemptRevision),
            _ => throw new TimeoutException());
        await using var host = await ResumeHost(f);
        var actor = await Login(host, f.H);
        var path = $"deliveries/{q.DeliveryId:D}/resume";
        await ResumeCall(host, actor, path, HttpStatusCode.PreconditionFailed,
            ResumeBody(r, step: "REDISPATCH_SAME_CONTENT"), "no-proof");
        var bytes = await ResumeCall(host, actor, path, body: ResumeBody(r), key: "check");
        Assert.Equal("UNKNOWN", JsonSerializer.Deserialize<JsonElement>(bytes).GetProperty("wmsAdoption").GetString());
        var current = await f.Service.DeliveryAsync(q.DeliveryId, default);
        Assert.Equal(["QUERY_ORIGINAL"], current.AllowedSteps);
        Assert.False(current.OriginalResultAvailable);
        Assert.Equal(q.ConsumerLocator, current.ConsumerLocator);
        Assert.Equal(q.Raw, current.Raw);
        Assert.Equal(0, await QueuedCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_F_B_peer_observes_complete_delta_once_without_reapplying_or_disclosing_command()
    {
        await using var f = await PrepareSeal(advanceLegacy: true, memberCount: 2, delta: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var w = q.ConsumerLocator.WarehouseId;
        var r = await Send(s, q);
        var warehouse = s.Receiver(TransportTicket(s, q));
        var use = AdoptionCommand(await warehouse.PrecheckAsync(w, r.WmsResult!.Plan.CanonicalId));
        var actual = await warehouse.CommandAsync(w, use);
        var peer = await DeliveryPeer(f.H);
        await using var host = await ResumeHost(f);
        var actor = await DocumentReviewerLogin(host, f.H, peer.User);
        var path = $"deliveries/{q.DeliveryId:D}/resume";
        var bytes = await ResumeCall(host, actor, path, body: ResumeBody(r), key: "check");
        Assert.Equal("APPLIED", JsonSerializer.Deserialize<JsonElement>(bytes).GetProperty("wmsAdoption").GetString());
        Assert.DoesNotContain(use.OperationId.ToString(), Encoding.UTF8.GetString(bytes));
        var current = await f.Service.DeliveryAsync(q.DeliveryId, default);
        Assert.Equal("CONFIRM_PENDING", current.WmsResult!.PostCommit);
        Assert.Equal("非本人，不披露", current.WmsResult.CommandDisclosure);
        Assert.Equal(2, current.WmsResult.Receipt!.WriteSet.Length);
        Assert.Equal(actual.Receipt!.WriteSetDigest, current.WmsResult.Receipt.WriteSetDigest);
        await CheckHandlers(s, peer.User, "OBSERVE");
        await warehouse.CommandAsync(w, AdoptionCommand(actual));
        await ResumeCall(host, actor, path, body: ResumeBody(current), key: "confirm-check");
        Assert.Equal("CONFIRMED", (await f.Service.DeliveryAsync(q.DeliveryId, default)).WmsResult!.PostCommit);
        Assert.Equal(bytes, await ResumeCall(host, actor, ResumeLookup(q.DeliveryId, "check")));
        Assert.Equal(1, await f.H.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_bin_v1.batches WHERE execution_id={actual.Receipt.ExecutionId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_F_C_hidden_subkeys_and_revocation_precede_conflict_or_stale()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var r = await Send(s, q);
        await using var host = await ResumeHost(f);
        var actor = await Login(host, f.H);
        var path = $"deliveries/{q.DeliveryId:D}/resume";
        var bytes = await ResumeCall(host, actor, path, body: ResumeBody(r), key: "read");
        var hidden = await ResumeCall(host, actor, ResumeLookup(q.DeliveryId, "missing"), HttpStatusCode.NotFound);
        Assert.Equal(hidden, await ResumeCall(host, actor, ResumeLookup(Guid.NewGuid(), "read"), HttpStatusCode.NotFound));
        Assert.Equal(hidden, await ResumeCall(host, actor, path, HttpStatusCode.NotFound,
            ResumeBody(r with { AttemptId = Guid.NewGuid() }), "wrong"));
        await RevokeTransferAction(f.H, "space", "source:publish");
        Assert.Equal(bytes, await ResumeCall(host, actor, path, body: ResumeBody(r), key: "read"));
        Assert.Equal(hidden, await ResumeCall(host, actor, path, HttpStatusCode.NotFound, ResumeBody(r), "other"));
        await RevokeTransferAction(f.H, "space", "model:read");
        Assert.Equal(hidden, await ResumeCall(host, actor, ResumeLookup(q.DeliveryId, "read"), HttpStatusCode.NotFound));
        Assert.Equal(hidden, await ResumeCall(host, actor, path, HttpStatusCode.NotFound, ResumeBody(r, "异体"), "read"));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_F_A_verified_empty_and_hold_are_not_hidden_or_sendable()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var target = Assert.Single((await f.Service.OriginalAsync(seal.PublicationId, default)).Targets);
        await using var host = await ResumeHost(f);
        var actor = await Login(host, f.H);
        var path = $"deliveries/{target.DeliveryId:D}";
        var current = path + "?view=progress";
        var empty = JsonSerializer.Deserialize<JsonElement>(await ResumeCall(host, actor, current));
        Assert.True(empty.GetProperty("canRegister").GetBoolean());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("current").ValueKind);
        var missing = await ResumeCall(host, actor, path, HttpStatusCode.NotFound);
        var post = $"publications/{seal.PublicationId:D}/deliveries";
        var original = await ResumeCall(host, actor, post, body: DeliveryBody(f, seal), key: "first");
        var hold = JsonSerializer.Deserialize<JsonElement>(await ResumeCall(host, actor, current));
        Assert.False(hold.GetProperty("canRegister").GetBoolean());
        Assert.Empty(hold.GetProperty("allowedSteps").EnumerateArray());
        Assert.Equal("HOLD_OWNER_GATE", hold.GetProperty("current").GetProperty("transportState").GetString());
        Assert.Equal(original, await ResumeCall(host, actor,
            $"operations/lookup?operationKind=SOURCE_DELIVER&targetKey=source-delivery:{seal.PublicationId:D}:{target.TargetId:D}&operationKey=first"));
        await RevokeTransferAction(f.H, "space", "model:read");
        Assert.Equal(missing, await ResumeCall(host, actor, current, HttpStatusCode.NotFound));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_F_A_savepoint_rollback_and_lost_commit_recover_only_committed_resume()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var r = await Send(s, q);
        var body = new PublicationResumeRequest(q.AttemptId, r.AttemptRevision.ToString(), "QUERY_ORIGINAL", "facts", "核实");
        Task<PublicationResumeResult> Post() => f.Service.ResumeDeliveryAsync(q.DeliveryId, "probe", body, default);
        Task<PublicationResumeResult> Read() => f.Service.LookupResumeAsync($"source-resume:{q.DeliveryId:D}:QUERY_ORIGINAL", "probe", default);
        var written = 0;
        f.Hook.Before = async sql =>
        {
            var tx = (NpgsqlTransaction)sql.Transaction!;
            if (sql.CommandText.Contains("INSERT INTO cp6_space_publication_v1.delivery_events"))
                await tx.SaveAsync("before_observation");
            if (!sql.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations") || ++written != 3) return;
            await tx.SaveAsync("after_step");
            async Task Invisible()
            {
                await using var probe = new NpgsqlCommand("""
                    SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner='Main.Space.DeliveryStep.v1'
                      AND audit_json->>'TransactionId' IS DISTINCT FROM pg_current_xact_id_if_assigned()::text
                    """, tx.Connection, tx);
                Assert.Equal(0L, await probe.ExecuteScalarAsync());
                Assert.Equal(0, await f.H.Db.Database.SqlQueryRaw<int>("""
                    SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations WHERE owner='Main.Space.DeliveryStep.v1'
                    """).SingleAsync());
            }
            await Invisible();
            await tx.ReleaseAsync("after_step");
            await Invisible();
            await tx.RollbackAsync("before_observation");
            await Invisible();
        };
        Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(Post)).StatusCode);
        Assert.Equal(3, written);
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(Read)).StatusCode);
        var calls = 0;
        f.Hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_space_publication_v1.delivery_events")) return;
            if (++calls == 2) { f.Fault.Armed = true; return; }
            await using var abort = new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!);
            await abort.ExecuteNonQueryAsync();
        };
        var result = await Post();
        Assert.Equal(2, calls);
        Assert.False(f.Fault.Armed);
        f.Hook.Before = null;
        Assert.Equal(result, await Read());
        Assert.Equal((r.AttemptRevision + 1).ToString(), result.AttemptRevision);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_F_C_audit_failure_after_committed_observation_still_has_original()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var r = await Send(s, q);
        await using var host = await ResumeHost(f);
        var actor = await Login(host, f.H);
        await f.H.Db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE public."Space_AuditEvent" ADD CONSTRAINT reject_resume_outcome CHECK ("Outcome"<>'Succeeded') NOT VALID
            """);
        var reply = await ResumeCall(host, actor, $"deliveries/{q.DeliveryId:D}/resume",
            HttpStatusCode.ServiceUnavailable, ResumeBody(r), "audit");
        Assert.Contains("SPACE_OPERATION_OUTCOME_UNKNOWN", Encoding.UTF8.GetString(reply));
        var original = await ResumeCall(host, actor, ResumeLookup(q.DeliveryId, "audit"));
        Assert.Equal("OPEN", JsonSerializer.Deserialize<JsonElement>(original).GetProperty("wmsAdoption").GetString());
        Assert.Equal(r.AttemptRevision + 1, (await f.Service.DeliveryAsync(q.DeliveryId, default)).AttemptRevision);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_F_C_expiry_inside_deferred_commit_is_reauthorization_not_unknown()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        await f.H.Db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION public.delay_activation() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              PERFORM pg_sleep_until((convert_from(NEW.authorization_bytes,'UTF8')::jsonb->'Fence'->>'ExpiresAt')::timestamptz);
              RETURN NULL;
            END $$;
            CREATE CONSTRAINT TRIGGER before_activation_check AFTER INSERT ON cp6_space_publication_v1.delivery_activations
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.delay_activation();
            """);
        await s.Owner.Update(s.Approval, s.Fence with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(5) });
        var error = await Assert.ThrowsAsync<SpaceProblemException>(() => Activate(s));
        Assert.Equal((409, "SOURCE_DELIVERY_AUTHORIZATION_INVALID", "reauthorize"),
            (error.StatusCode, error.Code, error.RecoveryAction));
        Assert.Equal(0, await QueuedCount(f));
        Assert.Equal("HOLD_OWNER_GATE", (await f.Service.DeliveryAsync(s.Held.DeliveryId, default)).TransportState);
    }
}

public sealed class SpacePublicationWireTests
{
    [Fact]
    public void Delivery_revision_is_lossless_and_rejects_extra_fields()
    {
        var options = JsonSerializerOptions.Web;
        var json = """{"attemptId":"aaaaaaaa-aaaa-4aaa-8aaa-000000000007","expectedAttemptRevision":9223372036854775807,"step":"QUERY_ORIGINAL","contextRef":"check","reason":"review"}""";
        var request = JsonSerializer.Deserialize<PublicationResumeRequest>(json, options)!;
        Assert.Equal("9223372036854775807", request.ExpectedAttemptRevision);
        Assert.Equal(request, JsonSerializer.Deserialize<PublicationResumeRequest>(
            JsonSerializer.Serialize(request, options), options));
        foreach (var invalid in new[] { "9223372036854775808", "1.5", "3e1", "1,\"command\":{}" })
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PublicationResumeRequest>(
                json.Replace("9223372036854775807", invalid), options));
    }

    [Fact]
    public void Delivery_web_sample_matches_service_serialization_and_request_digest()
    {
        static Guid Id(int n) => Guid.Parse($"aaaaaaaa-aaaa-4aaa-8aaa-{n:000000000000}");
        var request = new PublicationDeliveryRequest(Id(4), new string('1', 64), "context", "review", "wms-v1");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = "space-source-deliver-request-v1", PublicationId = Id(3), Request = request
        });
        static string Sha(byte[] value) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(value));
        var raw = "fixed"u8.ToArray();
        var result = new PublicationDeliveryResult(Id(3), Id(4), Id(5), Id(7), 1, Id(10).ToString(), Sha(bytes),
            new string('2', 64), new(Id(9), Id(8), Id(11), $"space:{Id(3):D}"),
            $"cp6_space_publication_v1.deliveries/{Id(12):D}/{Id(5):D}", raw, Sha(raw), raw.Length,
            new string('3', 64), new string('4', 64), "HOLD_OWNER_GATE");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "CP6.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var sample = File.ReadAllText(Path.Combine(root.FullName,
            "cp6.web/src/views/space/lifecycle/__tests__/delivery-wire.json"));
        Assert.True(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(sample),
            JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web)));
    }
}
