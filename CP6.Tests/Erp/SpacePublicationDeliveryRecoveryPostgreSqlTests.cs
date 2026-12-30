using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using CP6.Space.Application;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static Task<string> DeliveryCounts(SealFixture f) =>
        f.H.Db.Database.SqlQueryRaw<string>("""
            SELECT concat_ws('/',
                (SELECT count(*) FROM cp6_space_publication_v1.deliveries),
                (SELECT count(*) FROM cp6_space_publication_v1.delivery_attempts),
                (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner='Main.Space.SourceDeliver.v1')) AS "Value"
            """).SingleAsync();

    private static async Task MissingDeliveryOriginal(Func<Task> call)
    {
        var error = await Assert.ThrowsAsync<SpaceProblemException>(call);
        Assert.Equal((503, "SPACE_DELIVERY_ORIGINAL_UNAVAILABLE"), (error.StatusCode, error.Code));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_archive_requires_committed_tail_even_when_slot_and_all_attempts_are_missing()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var target = SpacePublicationParticipant.DeliveryKey(seal.PublicationId, body.TargetId);
        var db = f.H.Db.Database;
        Task<PublicationDeliveryResult> Post(string key) =>
            f.Service.PrepareDeliveryAsync(seal.PublicationId, key, body, default);
        Task<PublicationDeliveryResult> Lookup(string key) => f.Service.LookupDeliveryAsync(target, key, default);
        Assert.Equal("0/0/0", await DeliveryCounts(f));
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(() => Lookup("one"))).StatusCode);
        var first = await Post("one");
        var last = await Post("two");
        Assert.Equal(1, first.AttemptRevision);
        Assert.Equal(2, last.AttemptRevision);
        Assert.Equal(first.AttemptId, (await Lookup("one")).AttemptId);
        Assert.Equal(last.AttemptId, (await f.Service.DeliveryAsync(first.DeliveryId, default)).AttemptId);
        Assert.Equal("1/2/2", await DeliveryCounts(f));

        async Task CheckGap(string counts)
        {
            Assert.Equal(counts, await DeliveryCounts(f));
            await MissingDeliveryOriginal(() => f.Service.DeliveryAsync(first.DeliveryId, default));
            await MissingDeliveryOriginal(() => Lookup("two"));
            await MissingDeliveryOriginal(() => Lookup("one"));
            await MissingDeliveryOriginal(() => Lookup("third"));
            await MissingDeliveryOriginal(() => Post("two"));
            await MissingDeliveryOriginal(() => Post("third"));
            Assert.Equal(counts, await DeliveryCounts(f));
        }

        // 隔离库用归档视图隐藏末次，随后隐藏全部尝试和槽。Main 日志始终保留。
        await db.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.delivery_attempts RENAME TO archive_attempts;
            CREATE VIEW cp6_space_publication_v1.delivery_attempts AS
                SELECT * FROM cp6_space_publication_v1.archive_attempts WHERE attempt_revision=1
            """);
        await CheckGap("1/1/2");
        // 数量和序号仍对得上，但尾行的尝试号已不是日志记录的那一号。
        await db.ExecuteSqlRawAsync("""
            CREATE OR REPLACE VIEW cp6_space_publication_v1.delivery_attempts AS
                SELECT * FROM cp6_space_publication_v1.archive_attempts;
            ALTER TABLE cp6_space_publication_v1.archive_attempts DISABLE TRIGGER permanent;
            UPDATE cp6_space_publication_v1.archive_attempts SET attempt_id=gen_random_uuid() WHERE attempt_revision=2;
            ALTER TABLE cp6_space_publication_v1.archive_attempts ENABLE TRIGGER permanent
            """);
        await CheckGap("1/2/2");
        await db.ExecuteSqlRawAsync("""
            CREATE OR REPLACE VIEW cp6_space_publication_v1.delivery_attempts AS
                SELECT * FROM cp6_space_publication_v1.archive_attempts WHERE false;
            ALTER TABLE cp6_space_publication_v1.deliveries RENAME TO archive_slots;
            CREATE VIEW cp6_space_publication_v1.deliveries AS
                SELECT * FROM cp6_space_publication_v1.archive_slots WHERE false
            """);
        await CheckGap("0/0/2");
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_wrong_target_stays_hidden_when_target_archive_is_missing()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var wrong = body with { TargetId = Guid.NewGuid() };
        var original = await f.Service.PrepareDeliveryAsync(seal.PublicationId, "one", body, default);
        await f.H.Db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.targets RENAME TO archive_targets;
            CREATE VIEW cp6_space_publication_v1.targets AS SELECT * FROM cp6_space_publication_v1.archive_targets WHERE false
            """);
        Task Post(PublicationDeliveryRequest input) => f.Service.PrepareDeliveryAsync(seal.PublicationId, "new", input, default);
        Task Lookup(Guid id) => f.Service.LookupDeliveryAsync(SpacePublicationParticipant.DeliveryKey(seal.PublicationId, id), "one", default);
        await MissingDeliveryOriginal(() => Lookup(body.TargetId));
        await MissingDeliveryOriginal(() => Post(body));
        await MissingDeliveryOriginal(() => f.Service.DeliveryAsync(original.DeliveryId, default));
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(() => Lookup(wrong.TargetId))).StatusCode);
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(() => Post(wrong))).StatusCode);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_slot_without_any_history_is_unavailable_for_all_three_entries()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var original = await f.Service.PrepareDeliveryAsync(seal.PublicationId, "one", body, default);
        await f.H.Db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.delivery_attempts RENAME TO archive_attempts;
            CREATE VIEW cp6_space_publication_v1.delivery_attempts AS
                SELECT * FROM cp6_space_publication_v1.archive_attempts WHERE false;
            ALTER TABLE cp6_main_owner_v1.operations RENAME TO archive_operations;
            CREATE VIEW cp6_main_owner_v1.operations AS
                SELECT *,xmin AS xmin FROM cp6_main_owner_v1.archive_operations WHERE owner <> 'Main.Space.SourceDeliver.v1'
            """);
        await MissingDeliveryOriginal(() => f.Service.DeliveryAsync(original.DeliveryId, default));
        foreach (var key in new[] { "one", "third" })
        {
            await MissingDeliveryOriginal(() => f.Service.LookupDeliveryAsync(original.TargetKey, key, default));
            await MissingDeliveryOriginal(() => f.Service.PrepareDeliveryAsync(seal.PublicationId, key, body, default));
        }
        Assert.Equal("1/0/0", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_archive_checks_snapshot_and_approval_against_sealed_intent_before_first_insert()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var db = f.H.Db.Database;
        Task<PublicationDeliveryResult> Submit() =>
            f.Service.PrepareDeliveryAsync(seal.PublicationId, "first", body, default);
        var original = await db.SqlQueryRaw<byte[]>("""
            SELECT snapshot AS "Value" FROM cp6_space_publication_v1.targets
            """).SingleAsync();
        var metadata = JsonNode.Parse(await db.SqlQueryRaw<byte[]>("""
            SELECT metadata AS "Value" FROM cp6_space_publication_v1.targets
            """).SingleAsync())!;
        async Task ReplaceSnapshot(byte[] bytes)
        {
            metadata["SnapshotDigest"] = MainOwnerOperationJournalV1.Digest(bytes);
            await db.ExecuteSqlInterpolatedAsync($"""
                ALTER TABLE cp6_space_publication_v1.targets DISABLE TRIGGER permanent;
                UPDATE cp6_space_publication_v1.targets SET snapshot={bytes},metadata={JsonSerializer.SerializeToUtf8Bytes(metadata)};
                ALTER TABLE cp6_space_publication_v1.targets ENABLE TRIGGER permanent
                """);
        }
        var snapshot = JsonNode.Parse(original)!;
        snapshot["Cut"]!["OperationId"] = Guid.NewGuid();
        await ReplaceSnapshot(JsonSerializer.SerializeToUtf8Bytes(snapshot));
        await MissingDeliveryOriginal(Submit);
        Assert.Equal("0/0/0", await DeliveryCounts(f));
        await ReplaceSnapshot(original);
        var approval = await ReadDeliveryApproval(f);
        var altered = JsonNode.Parse(approval)!;
        altered["Binding"]!["ContextRef"] = "another-context";
        await ReplaceDeliveryApproval(f, JsonSerializer.SerializeToUtf8Bytes(altered));
        await MissingDeliveryOriginal(Submit);
        Assert.Equal("0/0/0", await DeliveryCounts(f));
        await ReplaceDeliveryApproval(f, approval);
        Assert.Equal(f.Input.TargetDefinitionRef.PrecheckId, (await Submit()).ConsumerLocator.PrecheckId);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    private static Task<byte[]> ReadDeliveryApproval(SealFixture f) =>
        f.H.Db.Database.SqlQueryRaw<byte[]>("""
            SELECT approval AS "Value" FROM cp6_space_publication_v1.seals
            """).SingleAsync();

    private static Task ReplaceDeliveryApproval(SealFixture f, byte[] bytes) =>
        f.H.Db.Database.ExecuteSqlInterpolatedAsync($"""
            ALTER TABLE cp6_space_publication_v1.seals DISABLE TRIGGER permanent;
            UPDATE cp6_space_publication_v1.seals SET approval={bytes};
            ALTER TABLE cp6_space_publication_v1.seals ENABLE TRIGGER permanent
            """);

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_archive_http_distinguishes_readable_damage_from_hidden_targets()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var original = await f.Service.PrepareDeliveryAsync(seal.PublicationId, "registered", body, default);
        var settings = SpaceDesignSettings(f.H.Tenant, f.Input.SiteId);
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D");
        await using var host = await AuthenticationApiProcess.Start(f.H.Db.Database.GetConnectionString()!, settings);
        var actor = await Login(host, f.H);
        var get = $"deliveries/{original.DeliveryId:D}";
        var post = $"publications/{seal.PublicationId:D}/deliveries";
        var lookup = $"operations/lookup?operationKind=SOURCE_DELIVER&targetKey={original.TargetKey}&operationKey=";
        async Task<byte[]> Call(string path, HttpStatusCode expected, PublicationDeliveryRequest? requestBody = null)
        {
            using var request = OperationsRequest(actor, requestBody == null ? HttpMethod.Get : HttpMethod.Post,
                PublicationPath + path, requestBody);
            if (requestBody != null) request.Headers.Add("Idempotency-Key", "registered");
            using var response = await host.Send(request);
            Assert.Equal(expected, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (expected == HttpStatusCode.ServiceUnavailable)
                Assert.Contains("SPACE_DELIVERY_ORIGINAL_UNAVAILABLE", System.Text.Encoding.UTF8.GetString(bytes));
            return bytes;
        }
        var hidden = await Call(lookup + "missing", HttpStatusCode.NotFound);
        var wrong = Guid.NewGuid();
        async Task CheckDamage()
        {
            await Call(get, HttpStatusCode.ServiceUnavailable);
            await Call(lookup + "registered", HttpStatusCode.ServiceUnavailable);
            await Call(post, HttpStatusCode.ServiceUnavailable, body);
            Assert.Equal(hidden, await Call(lookup + "missing", HttpStatusCode.NotFound));
            Assert.Equal(hidden, await Call(lookup.Replace(body.TargetId.ToString(), wrong.ToString()) + "registered",
                HttpStatusCode.NotFound));
            Assert.Equal(hidden, await Call(post, HttpStatusCode.NotFound, body with { TargetId = wrong }));
            Assert.Equal(hidden, await Call($"deliveries/{wrong:D}", HttpStatusCode.NotFound));
            Assert.Equal("1/1/1", await DeliveryCounts(f));
        }
        var approval = await ReadDeliveryApproval(f);
        var damaged = JsonNode.Parse(approval)!;
        damaged["Binding"]!["Targets"]![0]!["TargetId"] = wrong;
        await ReplaceDeliveryApproval(f, JsonSerializer.SerializeToUtf8Bytes(damaged));
        await CheckDamage();
        await ReplaceDeliveryApproval(f, approval);
        await f.H.Db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.outbox RENAME TO archive_outbox;
            CREATE VIEW cp6_space_publication_v1.outbox AS SELECT * FROM cp6_space_publication_v1.archive_outbox WHERE false
            """);
        await CheckDamage();
        await f.H.Db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.targets RENAME TO archive_targets;
            CREATE VIEW cp6_space_publication_v1.targets AS SELECT * FROM cp6_space_publication_v1.archive_targets WHERE false
            """);
        await CheckDamage();
        await RevokeTransferAction(f.H, "space", "model:read");
        Assert.Equal(hidden, await Call(get, HttpStatusCode.NotFound));
        Assert.Equal(hidden, await Call(lookup + "registered", HttpStatusCode.NotFound));
        Assert.Equal(hidden, await Call(post, HttpStatusCode.NotFound, body));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_http_audit_uses_listed_role_for_first_post_retry_and_outcome_recovery()
    {
        await using var f = await PrepareSeal();
        var seal = (await f.Submit()).Result;
        var body = DeliveryBody(f, seal);
        var settings = SpaceDesignSettings(f.H.Tenant, f.Input.SiteId);
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D");
        var db = f.H.Db.Database;
        await using var host = await AuthenticationApiProcess.Start(db.GetConnectionString()!, settings);
        var actor = await Login(host, f.H);
        // 登录建样后只切本隔离库后续连接。夹具不池化，保留管理连接用于故障注入及复原。
        await db.OpenConnectionAsync();
        using var quoting = new NpgsqlCommandBuilder();
        var database = quoting.QuoteIdentifier(f.Database);
        var role = "delivery_http_" + Guid.NewGuid().ToString("N");
        var graph = OperationsOwnerV1.GraphTableNames(f.H.Db, OperationsOwnerV1.PhysicalSite, true);
        var tables = string.Join(",", graph.Business.Concat(graph.Masters).Distinct());
        var grants = $"""
            CREATE ROLE {role} NOLOGIN;
            GRANT USAGE ON SCHEMA public,cp6_space_publication_v1,cp6_space_gate_v1,cp6_main_owner_v1,
                cp6_authentication_v1,cp6_platform_admin_guard_v1 TO {role};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire(),
                public.cp6_cp936_length_v1(text) TO {role};
            GRANT SELECT,UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {role};
            GRANT SELECT ON public."Sys_Users",public."Sys_Tenants",public."Sys_TenantSsoConfigs",public."Sys_RefreshTokens",
                public."Sys_BrowserSessions",public."Sys_Dept",public."Sys_Roles",public."Sys_UserRole",public."Sys_RoleMenus",
                public."Sys_Menus",public."Sys_RoleAction",public."Sys_RoleDataScope",public."Sys_RoleFieldPerm",
                public."Sys_MenuAction",cp6_authentication_v1.access_sessions,cp6_authentication_v1.session_evidence,
                cp6_authentication_v1.interactions,cp6_authentication_v1.identity_admission_revisions,
                cp6_space_publication_v1.seals,cp6_space_publication_v1.targets,cp6_space_publication_v1.outbox,
                cp6_space_publication_v1.source_refs,cp6_space_publication_v1.commands,cp6_space_gate_v1.bindings,
                cp6_space_publication_v1.deliveries,cp6_space_publication_v1.delivery_attempts,
                cp6_space_publication_v1.delivery_activations,cp6_space_publication_v1.delivery_observations TO {role};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {role};
            GRANT SELECT,UPDATE ON {tables},public."Space_Model",public."Space_ModelVersion" TO {role};
            GRANT INSERT(tenant_id,publication_id,target_id,delivery_id,consumer_operation_id,warehouse_id,
                precheck_id,consumer_alias,raw,raw_sha,content_digest,semantic_digest,intent_digest)
                ON cp6_space_publication_v1.deliveries TO {role};
            GRANT INSERT(tenant_id,publication_id,target_id,delivery_id,operation_key,attempt_id,attempt_revision,
                actor_id,request,request_digest) ON cp6_space_publication_v1.delivery_attempts TO {role};
            ALTER TABLE public."Space_AuditEvent" ADD CONSTRAINT audit_role CHECK (current_user='{role}') NOT VALID;
            ALTER DATABASE {database} SET role TO {role}
            """;
        await db.ExecuteSqlRawAsync(grants);
        var post = $"publications/{seal.PublicationId:D}/deliveries";
        var target = SpacePublicationParticipant.DeliveryKey(seal.PublicationId, body.TargetId);
        var lookup = $"operations/lookup?operationKind=SOURCE_DELIVER&targetKey={target}&operationKey=";
        async Task<byte[]> Call(string path, string? key = null, string? failure = null)
        {
            using var request = OperationsRequest(actor, key == null ? HttpMethod.Get : HttpMethod.Post,
                PublicationPath + path, key == null ? null : body);
            if (key != null) request.Headers.Add("Idempotency-Key", key);
            using var response = await host.Send(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.Equal(failure == null ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, response.StatusCode);
            if (failure != null) Assert.Equal(failure, JsonSerializer.Deserialize<JsonElement>(bytes).GetProperty("message").GetString());
            return bytes;
        }
        Task<int> AuditCount() => db.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM public."Space_AuditEvent" WHERE "Action"='space.http.post'
            """).SingleAsync();
        try
        {
            var before = await AuditCount();
            await Call(post, "audit", "SPACE_AUDIT_UNAVAILABLE");
            Assert.Equal("0/0/0", await DeliveryCounts(f));
            var grant = $"GRANT INSERT ON public.\"Space_AuditEvent\" TO {role}";
            await db.ExecuteSqlRawAsync(grant);
            var first = await Call(post, "audit");
            Assert.Equal(first, await Call(post, "audit"));
            Assert.Equal("1/1/1", await DeliveryCounts(f));
            Assert.Equal(before + 4, await AuditCount());
            var revoke = $"REVOKE INSERT ON public.\"Space_AuditEvent\" FROM {role}";
            await db.ExecuteSqlRawAsync(revoke);
            await Call(post, "audit", "SPACE_AUDIT_UNAVAILABLE");
            Assert.Equal(first, await Call(lookup + "audit"));
            var id = JsonSerializer.Deserialize<JsonElement>(first).GetProperty("deliveryId").GetGuid();
            Assert.Equal(first, await Call($"deliveries/{id:D}"));
            Assert.Equal(before + 4, await AuditCount());
            await db.ExecuteSqlRawAsync(grant);
            await db.ExecuteSqlRawAsync("""
                ALTER TABLE public."Space_AuditEvent" ADD CONSTRAINT reject_outcome CHECK ("Outcome"<>'Succeeded') NOT VALID
                """);
            await Call(post, "unknown", "SPACE_OPERATION_OUTCOME_UNKNOWN");
            var recovered = JsonSerializer.Deserialize<JsonElement>(await Call(lookup + "unknown"));
            Assert.Equal(2, recovered.GetProperty("attemptRevision").GetInt64());
            Assert.Equal("1/2/2", await DeliveryCounts(f));
            Assert.Equal(before + 5, await AuditCount());
        }
        finally
        {
            var reset = $"ALTER DATABASE {database} RESET role";
            await db.ExecuteSqlRawAsync(reset);
            await db.CloseConnectionAsync();
        }
    }
}
