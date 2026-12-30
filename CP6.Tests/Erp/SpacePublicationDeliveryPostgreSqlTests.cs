using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using CP6.Space.Application;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_http_race_keeps_one_original_and_hides_revoked_or_missing_keys()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var source = Assert.Single((await f.Service.OriginalAsync(seal.PublicationId, default)).Targets);
        var settings = SpaceDesignSettings(f.H.Tenant, f.Input.SiteId);
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D");
        await using var host = await AuthenticationApiProcess.Start(f.H.Db.Database.GetConnectionString()!, settings);
        var actor = await Login(host, f.H);
        var second = Guid.NewGuid();
        f.H.Db.Sys_Users.Add(new() { Id = second, TenantId = f.H.Tenant, RoleId = 72,
            UserName = "delivery-peer", Enable = true });
        await f.H.Db.SaveChangesAsync();
        var peer = await DocumentReviewerLogin(host, f.H, second);
        var target = $"source-delivery:{seal.PublicationId:D}:{source.TargetId:D}";
        var lookup = $"operations/lookup?operationKind=SOURCE_DELIVER&targetKey={target}&operationKey=";
        var get = $"deliveries/{source.DeliveryId:D}";
        var post = $"publications/{seal.PublicationId:D}/deliveries";
        object Body(string reason = "整份交付", string adapter = "wms-v1") => new
        {
            source.TargetId, expectedPublicationDigest = seal.IntentDigest, contextRef = "context-a",
            reason, adapterRef = adapter
        };
        async Task<byte[]> Call(string path, HttpStatusCode expected, object? body = null, string? key = null)
        {
            using var request = OperationsRequest(key == "delivery-b" ? peer : actor, body == null ? HttpMethod.Get : HttpMethod.Post,
                PublicationPath + path, body);
            if (key != null) request.Headers.Add("Idempotency-Key", key);
            using var response = await host.Send(request);
            Assert.Equal(expected, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var results = await Task.WhenAll(Call(post, HttpStatusCode.OK, Body(), "delivery-a"),
            Call(post, HttpStatusCode.OK, Body("再次登记"), "delivery-b"));
        var attempts = new HashSet<Guid>();
        foreach (var bytes in results)
        {
            var value = JsonSerializer.Deserialize<JsonElement>(bytes);
            Assert.Equal(source.DeliveryId, value.GetProperty("deliveryId").GetGuid());
            Assert.Equal("HOLD_OWNER_GATE", value.GetProperty("transportState").GetString());
            Assert.Equal("UNKNOWN", value.GetProperty("wmsAdoption").GetString());
            Assert.Equal(source.Raw, value.GetProperty("raw").GetBytesFromBase64());
            Assert.Equal(source.Raw.Length, value.GetProperty("byteLength").GetInt32());
            Assert.Equal(source.RawSha, value.GetProperty("rawSha").GetString());
            Assert.True(attempts.Add(value.GetProperty("attemptId").GetGuid()));
        }
        Assert.Equal(results[0], await Call(lookup + "delivery-a", HttpStatusCode.OK));
        Assert.Equal(results[1], await Call(lookup.Replace(source.TargetId.ToString("D"),
            source.TargetId.ToString("D").ToUpperInvariant()) + "delivery-b", HttpStatusCode.OK));
        Assert.Equal(2, JsonSerializer.Deserialize<JsonElement>(await Call(get, HttpStatusCode.OK))
            .GetProperty("attemptRevision").GetInt64());
        Assert.Equal(2, await f.H.Db.Database.SqlQueryRaw<int>("""
            SELECT count(DISTINCT actor_id)::int AS "Value" FROM cp6_space_publication_v1.delivery_attempts
            """).SingleAsync());
        Assert.Equal(results[0], await Call(post, HttpStatusCode.OK, Body(), "delivery-a"));
        await Call(post, HttpStatusCode.Conflict, Body("不同请求"), "delivery-a");
        await Call(post, HttpStatusCode.Conflict, Body(adapter: "different"), "delivery-c");
        var hidden = await Call(lookup + "missing", HttpStatusCode.NotFound);
        Assert.Equal(hidden, await Call($"deliveries/{Guid.NewGuid():D}", HttpStatusCode.NotFound));
        Assert.Equal(hidden, await Call(lookup.Replace(source.TargetId.ToString(), Guid.NewGuid().ToString())
            + "delivery-a", HttpStatusCode.NotFound));
        await RevokeTransferAction(f.H, "space", "source:publish");
        Assert.Equal(results[0], await Call(post, HttpStatusCode.OK, Body(), "delivery-a"));
        Assert.Equal(hidden, await Call(post, HttpStatusCode.NotFound, Body(), "delivery-c"));
        await using var other = await SeedForDatabase(f.Database);
        await GrantSpaceDesignActions(other, "model:read");
        actor = await Login(host, other);
        Assert.Equal(hidden, await Call(lookup + "delivery-a", HttpStatusCode.NotFound));
        Assert.Equal(hidden, await Call(get, HttpStatusCode.NotFound));
        actor = await Login(host, f.H);
        await RevokeTransferAction(f.H, "space", "model:read");
        Assert.Equal(hidden, await Call(lookup + "delivery-a", HttpStatusCode.NotFound));
        Assert.Equal(hidden, await Call(get, HttpStatusCode.NotFound));
        Assert.Equal(hidden, await Call(post, HttpStatusCode.NotFound, Body("不同请求"), "delivery-a"));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_migration_preserves_every_sealed_row_and_rejects_mutation()
    {
        await using var f = await PrepareSeal(beforeDelivery: true);
        await f.Submit();
        var db = f.Space.Database;
        Task<string[]> Originals() => db.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(row_data::text,'UTF8')),'hex') AS "Value" FROM (
              SELECT to_jsonb(r) AS row_data FROM cp6_space_publication_v1.reservations r
              UNION ALL SELECT to_jsonb(s) FROM cp6_space_publication_v1.seals s
              UNION ALL SELECT to_jsonb(t) FROM cp6_space_publication_v1.targets t
              UNION ALL SELECT to_jsonb(o) FROM cp6_space_publication_v1.outbox o
              UNION ALL SELECT to_jsonb(c) FROM cp6_space_publication_v1.commands c
              UNION ALL SELECT to_jsonb(r) FROM cp6_space_publication_v1.source_refs r
              UNION ALL SELECT to_jsonb(b) FROM cp6_space_gate_v1.bindings b
            ) originals ORDER BY 1
            """).ToArrayAsync();
        var before = await Originals();
        Assert.Equal(7, before.Length);
        // 迁移前构造只有版本权、只有只读原件权、纯成员和默认直授四种主体。
        var prefix = "d" + Guid.NewGuid().ToString("N");
        var grants = $"""
            CREATE ROLE {prefix}_reader NOLOGIN;
            CREATE ROLE {prefix}_member LOGIN;
            CREATE ROLE {prefix}_version NOLOGIN;
            GRANT {prefix}_reader TO {prefix}_member;
            GRANT USAGE ON SCHEMA cp6_space_publication_v1 TO {prefix}_reader,{prefix}_version;
            GRANT SELECT ON cp6_space_publication_v1.commands,cp6_space_publication_v1.outbox,
                cp6_space_publication_v1.seals,cp6_space_publication_v1.targets TO {prefix}_reader;
            GRANT SELECT ON public."Space_ModelVersion" TO {prefix}_version;
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {prefix}_member;
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {prefix}_member
            """;
        await db.ExecuteSqlRawAsync(grants);
        await db.MigrateAsync();
        Assert.Equal("20270114100000_SpacePublicationTransportV1", (await db.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(before, await Originals());
        Assert.True(await db.SqlQueryRaw<bool>("""
            SELECT indisvalid AND indisready AND indrelid='cp6_main_owner_v1.operations'::regclass AS "Value"
            FROM pg_index WHERE indexrelid='cp6_main_owner_v1.space_delivery_history'::regclass
            """).SingleAsync());
        foreach (var table in new[] { "deliveries", "delivery_attempts", "delivery_activations",
            "delivery_observations", "delivery_queue", "delivery_events" })
        {
            var name = "cp6_space_publication_v1." + table;
            Assert.True(await db.SqlQuery<bool>($"""
                SELECT has_table_privilege({prefix + "_member"},{name},'SELECT')
                    AND NOT has_any_column_privilege({prefix + "_member"},{name},'INSERT')
                    AND NOT has_table_privilege({prefix + "_version"},{name},'SELECT')
                    AND NOT EXISTS(SELECT FROM pg_class c,LATERAL aclexplode(c.relacl) a
                        WHERE c.oid=to_regclass({name}) AND a.grantee IN (0,to_regrole({prefix + "_member"})))
                    AND NOT EXISTS(SELECT FROM pg_proc p,LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
                        WHERE p.pronamespace='cp6_space_publication_v1'::regnamespace
                        AND a.grantee IN (0,to_regrole({prefix + "_member"}))) AS "Value"
                """).SingleAsync());
            if (table == "delivery_queue") continue;
            foreach (var sql in new[] { "UPDATE " + name + " SET delivery_id=delivery_id", "DELETE FROM " + name,
                         "TRUNCATE " + name + " CASCADE" })
                Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => db.ExecuteSqlRawAsync(sql))).SqlState);
        }
    }

    private static PublicationDeliveryRequest DeliveryBody(SealFixture f, PublicationSealResult seal) =>
        new(f.Input.TargetDefinitionRef.TargetId, seal.IntentDigest, "context-a", "整份交付", "wms-v1");

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_invalid_key_reports_delivery_error_and_accepts_eighty_runes()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var target = SpacePublicationParticipant.DeliveryKey(seal.PublicationId, body.TargetId);
        var key = string.Concat(Enumerable.Repeat("\U00020000", 80));
        foreach (var invalid in new[] { "", key + "a", "a\0b" })
        {
            var post = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                f.Service.PrepareDeliveryAsync(seal.PublicationId, invalid, body, default));
            var get = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                f.Service.LookupDeliveryAsync(target, invalid, default));
            Assert.Equal((400, "SOURCE_DELIVER_INVALID"), (post.StatusCode, post.Code));
            Assert.Equal((post.StatusCode, post.Code), (get.StatusCode, get.Code));
        }
        var accepted = await f.Service.PrepareDeliveryAsync(seal.PublicationId, key, body, default);
        Assert.Equal(1, accepted.AttemptRevision);
        Assert.Equal(accepted.AttemptId, (await f.Service.LookupDeliveryAsync(target, key, default)).AttemptId);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_deferred_commit_rejection_rolls_back_slot_attempt_and_journal()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var db = f.H.Db.Database;
        var target = SpacePublicationParticipant.DeliveryKey(seal.PublicationId, body.TargetId);
        // 仅隔离库。序列推进不随事务回滚，用它区分真正进入提交与更早的失败。
        await db.ExecuteSqlRawAsync("""
            CREATE SEQUENCE public.delivery_commit_probe;
            CREATE FUNCTION public.reject_delivery_commit() RETURNS trigger LANGUAGE plpgsql AS $probe$
            BEGIN
              PERFORM nextval('public.delivery_commit_probe');
              RAISE EXCEPTION 'SIMULATED_COMMIT_REJECTION' USING ERRCODE='23514';
            END $probe$;
            CREATE CONSTRAINT TRIGGER reject_delivery_commit AFTER INSERT ON cp6_space_publication_v1.delivery_attempts
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.reject_delivery_commit()
            """);
        Task<PublicationDeliveryResult> Submit() =>
            f.Service.PrepareDeliveryAsync(seal.PublicationId, "commit", body, default);
        Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(Submit)).StatusCode);
        Assert.True(await db.SqlQueryRaw<bool>("""
            SELECT is_called AND last_value=1 AS "Value" FROM public.delivery_commit_probe
            """).SingleAsync());
        Assert.Equal(0, await db.SqlQueryRaw<int>("""
            SELECT ((SELECT count(*) FROM cp6_space_publication_v1.deliveries) +
                (SELECT count(*) FROM cp6_space_publication_v1.delivery_attempts) +
                (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner='Main.Space.SourceDeliver.v1'))::int AS "Value"
            """).SingleAsync());
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
            f.Service.LookupDeliveryAsync(target, "commit", default))).StatusCode);
        await db.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.delivery_attempts DISABLE TRIGGER reject_delivery_commit
            """);
        var result = await Submit();
        Assert.Equal(1, result.AttemptRevision);
        Assert.Equal(result.AttemptId, (await f.Service.LookupDeliveryAsync(target, "commit", default)).AttemptId);
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => db.ExecuteSqlRawAsync("""
            INSERT INTO cp6_space_publication_v1.delivery_attempts(tenant_id,publication_id,target_id,delivery_id,
                operation_key,attempt_id,attempt_revision,actor_id,request,request_digest,transport_state)
            SELECT tenant_id,publication_id,target_id,delivery_id,'send',gen_random_uuid(),2,actor_id,request,request_digest,
                'QUEUED' FROM cp6_space_publication_v1.delivery_attempts
            """))).SqlState);
        Assert.Equal("23503", (await Assert.ThrowsAsync<PostgresException>(() => db.ExecuteSqlRawAsync("""
            INSERT INTO cp6_space_publication_v1.delivery_attempts(tenant_id,publication_id,target_id,delivery_id,
                operation_key,attempt_id,attempt_revision,actor_id,request,request_digest)
            SELECT tenant_id,publication_id,target_id,delivery_id,'gap',gen_random_uuid(),3,actor_id,request,request_digest
                FROM cp6_space_publication_v1.delivery_attempts
            """))).SqlState);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_reference_requires_exact_owner_id_version_and_digest()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var original = await f.Service.PrepareDeliveryAsync(seal.PublicationId, "ref", body, default);
        var db = f.H.Db.Database;
        var approval = await db.SqlQueryRaw<byte[]>("""
            SELECT approval AS "Value" FROM cp6_space_publication_v1.seals
            """).SingleAsync();
        foreach (var field in new[] { "Owner", "Id", "Version", "Digest" })
        foreach (var value in new string?[] { null, "", "错误引用", "缺失" })
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(approval)!;
            var reference = json["Decision"]!.AsObject();
            if (value == "缺失") Assert.True(reference.Remove(field));
            else reference[field] = field == "Id" && value == "错误引用" ? Guid.NewGuid().ToString("D") : value;
            await db.ExecuteSqlInterpolatedAsync($"""
                ALTER TABLE cp6_space_publication_v1.seals DISABLE TRIGGER permanent;
                UPDATE cp6_space_publication_v1.seals SET approval={JsonSerializer.SerializeToUtf8Bytes(json)};
                ALTER TABLE cp6_space_publication_v1.seals ENABLE TRIGGER permanent
                """);
            Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
                f.Service.LookupDeliveryAsync(original.TargetKey, "ref", default))).StatusCode);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_savepoints_never_disclose_staged_attempts_and_final_check_detects_rollback()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var probes = 0;
        f.Hook.Before = async cmd =>
        {
            var tx = (NpgsqlTransaction)cmd.Transaction!;
            if (cmd.CommandText.Contains("INSERT INTO cp6_space_publication_v1.deliveries"))
                await tx.SaveAsync("before_slot");
            if (!cmd.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations")) return;
            await using var scope = f.Provider.CreateAsyncScope();
            var services = scope.ServiceProvider;
            services.GetRequiredService<ITenantContext>().CurrentTenantId = f.H.Tenant;
            var db = services.GetRequiredService<CP6Context>();
            db.Database.SetDbConnection(cmd.Connection!, contextOwnsConnection: false);
            await using var enlist = await db.Database.UseTransactionAsync(tx);
            var native = services.GetRequiredService<SpacePublicationParticipant>();
            async Task Invisible()
            {
                Assert.Null(await native.LookupDeliveryAsync(f.Input.SiteId, f.Input.ModelId, f.Input.VersionId,
                    seal.PublicationId, body.TargetId, "staged", null, default));
                Assert.Equal("0/0/0", await DeliveryCounts(f));
                ++probes;
            }
            await Invisible();
            await tx.SaveAsync("after_attempt");
            // 在子事务内真实写入待执行的日志。释放保存点也不能让它成为已提交登记。
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
            await Invisible();
            await tx.ReleaseAsync("after_attempt");
            await Invisible();
            await tx.RollbackAsync("before_slot");
            await Invisible();
        };
        var problem = await Assert.ThrowsAsync<SpaceProblemException>(() =>
            f.Service.PrepareDeliveryAsync(seal.PublicationId, "staged", body, default));
        Assert.Equal(503, problem.StatusCode);
        Assert.Equal(4, probes);
        Assert.Equal(0, await f.H.Db.Database.SqlQueryRaw<int>("""
            SELECT ((SELECT count(*) FROM cp6_space_publication_v1.deliveries) +
                (SELECT count(*) FROM cp6_space_publication_v1.delivery_attempts) +
                (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner='Main.Space.SourceDeliver.v1'))::int AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_member_can_register_and_query_until_group_revoked()
    {
        var member = "wp1309_" + Guid.NewGuid().ToString("N");
        await using var f = await PrepareSeal(member: member);
        var seal = (await f.Submit()).Result;
        var source = Assert.Single((await f.Service.OriginalAsync(seal.PublicationId, default)).Targets);
        var body = DeliveryBody(f, seal);
        var service = f.Service;
        var target = SpacePublicationParticipant.DeliveryKey(seal.PublicationId, body.TargetId);
        var original = await service.PrepareDeliveryAsync(seal.PublicationId, "member", body, default);
        Assert.Equal(source.DeliveryId, original.DeliveryId);
        Assert.Equal(source.Raw, original.Raw);
        Assert.Equal(original.AttemptId, (await service.LookupDeliveryAsync(target, "member", default)).AttemptId);
        Assert.Equal(original.AttemptId, (await service.DeliveryAsync(source.DeliveryId, default)).AttemptId);
        var locator = original.ConsumerLocator;
        Assert.Equal(f.Input.TargetDefinitionRef.WarehouseId, locator.WarehouseId);
        Assert.Equal(f.Input.TargetDefinitionRef.PrecheckId, locator.PrecheckId);
        Assert.NotEqual(Guid.Empty, locator.OperationId);
        Assert.NotEqual(source.DeliveryId, locator.OperationId);
        var cut = await f.H.Db.Database.SqlQueryRaw<byte[]>("""
            SELECT snapshot AS "Value" FROM cp6_space_publication_v1.targets
            """).SingleAsync();
        var proof = JsonSerializer.Deserialize<JsonElement>(cut).GetProperty("Cut").Deserialize<SpaceTargetPrecheckV1>()!;
        var image = PublicationWire.Read(new(locator.OperationId, locator.PrecheckId, locator.Alias, source.RawSha,
            [new(1, 2, source.Raw[..100]), new(2, 2, source.Raw[100..])]));
        Assert.Equal(SpaceAdoptionWireV1.Semantic(image.Envelope.Publication, proof), original.SemanticDigest);
        Assert.NotEqual(image.Envelope.Publication.PlanHash, original.SemanticDigest);
        Assert.Equal("HOLD_OWNER_GATE", original.TransportState);
        Assert.Equal("UNKNOWN", original.WmsAdoption);
        Assert.Equal(0, await f.H.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_space_publication_v1.outbox
            WHERE sendable OR state<>'AWAITING_DELIVERY_AUTHORIZATION'
            """).SingleAsync());
        Assert.False(await f.H.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(
              SELECT FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_space_publication_v1'::regnamespace AND a.grantee IN (0,to_regrole({member}))
              UNION ALL SELECT FROM pg_class c JOIN pg_attribute b ON c.oid=b.attrelid,LATERAL aclexplode(b.attacl) a
                WHERE c.relnamespace='cp6_space_publication_v1'::regnamespace AND a.grantee IN (0,to_regrole({member}))
              UNION ALL SELECT FROM pg_proc p,LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
                WHERE p.pronamespace='cp6_space_publication_v1'::regnamespace AND a.grantee IN (0,to_regrole({member})))
            AS "Value"
            """).SingleAsync());
        using var quoting = new NpgsqlCommandBuilder();
        var revoke = "REVOKE " + quoting.QuoteIdentifier(member + "_group") + " FROM " + quoting.QuoteIdentifier(member);
        await f.H.Db.Database.ExecuteSqlRawAsync(revoke);
        Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
            service.LookupDeliveryAsync(target, "member", default))).StatusCode);
        Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
            service.PrepareDeliveryAsync(seal.PublicationId, "blocked", body, default))).StatusCode);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_rollback_retry_commit_loss_and_damaged_original_never_regenerate()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var target = SpacePublicationParticipant.DeliveryKey(seal.PublicationId, body.TargetId);
        Task<PublicationDeliveryResult> Prepare(string key) =>
            f.Service.PrepareDeliveryAsync(seal.PublicationId, key, body, default);
        Task<PublicationDeliveryResult> Lookup() => f.Service.LookupDeliveryAsync(target, "first", default);
        Task<int> Count() => f.Space.Database.SqlQueryRaw<int>("""
            SELECT ((SELECT count(*) FROM cp6_space_publication_v1.deliveries) +
                (SELECT count(*) FROM cp6_space_publication_v1.delivery_attempts) +
                (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner='Main.Space.SourceDeliver.v1'))::int AS "Value"
            """).SingleAsync();
        var calls = 0;
        f.Hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_space_publication_v1.delivery_attempts")) return;
            ++calls;
            await using var failure = new NpgsqlCommand(calls == 1
                ? "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='23514'; END $$"
                : "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!);
            if (calls < 3) await failure.ExecuteNonQueryAsync();
            else f.Fault.Armed = true;
        };
        Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(() => Prepare("first"))).StatusCode);
        Assert.Equal(1, calls);
        Assert.Equal(0, await Count());
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(Lookup)).StatusCode);
        var original = await Prepare("first");
        Assert.Equal(3, calls);
        Assert.False(f.Fault.Armed);
        Assert.Equal(original.AttemptId, (await Lookup()).AttemptId);
        Assert.Equal(3, await Count());
        f.Hook.Before = null;
        var next = await Prepare("next");
        Assert.Equal(original.ConsumerLocator, next.ConsumerLocator);
        Assert.Equal(original.Raw, next.Raw);
        Assert.Equal(2, next.AttemptRevision);
        Assert.Equal(1, (await Lookup()).AttemptRevision);
        Assert.Equal(5, await Count());
        // 隔离库模拟归档介质损坏。即使另算 SHA 并保持原长度，也必须拒绝与封存件不符的内容。
        await f.Space.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.deliveries DISABLE TRIGGER permanent;
            UPDATE cp6_space_publication_v1.deliveries SET raw=set_byte(raw,0,32),
              raw_sha=encode(sha256(set_byte(raw,0,32)),'hex');
            ALTER TABLE cp6_space_publication_v1.deliveries ENABLE TRIGGER permanent
            """);
        async Task Unavailable()
        {
            Assert.Equal("SPACE_DELIVERY_ORIGINAL_UNAVAILABLE", (await Assert.ThrowsAsync<SpaceProblemException>(Lookup)).Code);
            Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(() => Prepare("first"))).StatusCode);
            Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(() => Prepare("third"))).StatusCode);
            Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
                f.Service.DeliveryAsync(original.DeliveryId, default))).StatusCode);
        }
        await Unavailable();
        Assert.Equal(5, await Count());
        await f.Space.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.deliveries RENAME TO archived_deliveries;
            CREATE VIEW cp6_space_publication_v1.deliveries AS
                SELECT * FROM cp6_space_publication_v1.archived_deliveries WHERE false
            """);
        await Unavailable();
        Assert.Equal(5, await f.Space.Database.SqlQueryRaw<int>("""
            SELECT ((SELECT count(*) FROM cp6_space_publication_v1.archived_deliveries) +
                (SELECT count(*) FROM cp6_space_publication_v1.delivery_attempts) +
                (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner='Main.Space.SourceDeliver.v1'))::int AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_serializes_original_key_and_rechecks_current_write_gate()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var target = SpacePublicationParticipant.DeliveryKey(seal.PublicationId, body.TargetId);
        Task<PublicationDeliveryResult> Submit() =>
            f.Service.PrepareDeliveryAsync(seal.PublicationId, "guard", body, default);
        var db = f.H.Db.Database;
        var calls = 0;
        f.Hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_space_publication_v1.delivery_attempts")) return;
            calls++;
            await using var revoke = new NpgsqlCommand("""
                DELETE FROM public."Sys_RoleAction" WHERE "TenantId"=@tenant AND "MenuId"=900
                    AND "RoleId"=72 AND "ActionCode"='model:publish'
                """, (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!);
            revoke.Parameters.AddWithValue("tenant", f.H.Tenant);
            Assert.Equal(1, await revoke.ExecuteNonQueryAsync());
        };
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(Submit)).StatusCode);
        Assert.Equal(1, calls);
        f.Hook.Before = null;
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
            f.Service.LookupDeliveryAsync(target, "guard", default))).StatusCode);
        Assert.Equal(412, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
            f.Service.PrepareDeliveryAsync(seal.PublicationId, "guard",
                body with { ExpectedPublicationDigest = new string('f', 64) }, default))).StatusCode);
        Assert.Equal(400, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
            f.Service.LookupDeliveryAsync(target.Replace("-", ""), "guard", default))).StatusCode);
        var execution = new SpaceDesignExecution(f.H.Tenant, f.H.User);
        await using var other = SpaceDesignContext(db.GetConnectionString()!, execution);
        var peer = SealService(other, execution, SealSiteAccess(execution, f.Input.SiteId), f.Provider);
        var both = await Task.WhenAll(Submit(), peer.PrepareDeliveryAsync(seal.PublicationId, "guard", body, default));
        Assert.Equal(both[0].AttemptId, both[1].AttemptId);
        Assert.Equal(1, await db.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_space_publication_v1.delivery_attempts
            """).SingleAsync());
        await f.H.Db.Sys_Menus.Where(m => m.MenuId == 900).ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(Submit)).StatusCode);
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
            f.Service.LookupDeliveryAsync(target, "guard", default))).StatusCode);
    }
}
