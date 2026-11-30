using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Pub;
using System.Net;
using CP6.Core.EFDbContext;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.Json;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private async Task<(CheckFixture Source, EngineeringRevisionSnapshotV1 Revision)> InternalFreezeSource(Harness h, bool toolFreeSingleOperation, bool singleOutput = false)
    {
        var (_, revision, route, _, _, input, files) = await PrepareToolOperationCheck(h, toolFreeSingleOperation, singleOutput);

        var policy = await ConfigurationRules(h).ReadAsync(input.Policy.Id, null);
        var source = new CheckFixture(files, input, policy, async () =>
        {
            // 新增评审角色使先前的专业确认失效。由原专业人按当前授权重核同一关系版本。
            var relations = Outputs(h, files);
            var prior = await relations.ReadAsync(input.OutputRelations!.Id);
            var qualifier = Outputs(DecisionActor(h, prior.Qualification!.Body.ActorId), files);
            await relations.CommandAsync(OutputCommand(prior, "WITHDRAW"));
            await qualifier.CommandAsync(OutputCommand(await qualifier.ReadAsync(prior.Version.Reference.Id), "QUALIFY"));
            if (toolFreeSingleOperation) return input;
            var physical = await ToolInstances(h).ReadAsync(await SeedToolInstance(h));
            var link = await ConfirmOperationScope(h, physical, Assert.Single(route.Body.Operations[0].Tools),
                ScopeJson(new { routing = route.Reference, occurrenceIds = route.Body.Operations.Select(x => x.OccurrenceId) }),
                ScopeJson(revision.Draft.Configuration!.Reference));
            return SelectOperationTool(input, link);
        });
        return (source, revision);
    }

    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wp0512_oversized_submission_is_rejected_on_original_key_without_business_effects(bool singleOperation)
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var (source, _) = await InternalFreezeSource(h, singleOperation);
        var settings = await DocumentHostSettings(source.Files);
        settings["RequirementEvaluation__EvidenceMode"] = "DEMO";
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings, requestTimeout: TimeSpan.FromSeconds(90));
        var cookies = await Login(host, h);
        var f = await IterationReviewSetup(h, 1, source: source);
        var reviews = IterationReviews(h, f.Files);
        var command = IterationSubmit(f);
        Task<IterationReviewResultV1> Submit(IterationReviewSubmitV1 body) =>
            reviews.SubmitAsync(f.Context.IterationId, f.Context.Etag, body);
        const string code = "ITERATION_REVIEW_OA_SNAPSHOT_TOO_LARGE";
        const string route = "/api/engineering-iterations/owner-v1";
        using var post = OperationsRequest(cookies, HttpMethod.Post, $"{route}/{command.Iteration.Id}/review-submissions", command);
        post.Headers.TryAddWithoutValidation("If-Match", f.Context.Etag);
        using var rejected = await host.Send(post);
        using var body = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        Assert.Equal((HttpStatusCode.UnprocessableEntity, code), (rejected.StatusCode, body.RootElement.GetProperty("message").GetString()));
        using var query = OperationsRequest(cookies, HttpMethod.Get, $"{route}/review-operations/{command.OperationId}");
        using var reply = await host.Send(query);
        var original = await DocumentHttpData<IterationReviewOperationV1>(reply);
        Assert.Equal(("REJECTED", code, command.Iteration.Id), (original.State, original.ErrorCode, original.IterationId));
        Assert.Null(original.Result);
        Assert.Equal(original, await reviews.OperationAsync(command.OperationId, true));
        Assert.Equal(code, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Submit(command))).Message);
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Submit(command with { Reason = "变更送审理由" }))).Message);
        foreach (var table in new[] { "baselines", "members", "intents" }) Assert.Equal(0, await BaselineCount(h, table));
        var effects = await h.Db.Database.SqlQuery<long>($"""
            SELECT (SELECT count(*) FROM cp6_iteration_review_v1.submissions WHERE tenant_id={h.Tenant})
                 + (SELECT count(*) FROM cp6_iteration_review_v1.outbox WHERE tenant_id={h.Tenant})
                 + (SELECT count(*) FROM cp6_iteration_review_application_v1.receipts WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync();
        Assert.Equal(0, effects);
        Assert.Empty((await reviews.ContextAsync(f.Context.IterationId)).Submissions);
        if (Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT") is { } root)
            await File.WriteAllBytesAsync(Path.Combine(root, $"freeze-preview-rejection-{command.OperationId}.json"),
                EngineeringBaselineValuesV1.Bytes(new { singleOperation, f.Check.Reference, original, status = (int)rejected.StatusCode, effects,
                    baselines = await BaselineCount(h, "baselines"), members = await BaselineCount(h, "members"), intents = await BaselineCount(h, "intents") }));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0512_in_limit_review_freezes_exact_output_recovers_original_and_preserves_parent_after_successor()
    {
        var hook = new ToolAssociationSqlHook();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [hook]);
        var (source, revision) = await InternalFreezeSource(h, true, singleOutput: true);
        var input = source.Command;
        var files = source.Files;
        var fixture = await BaselineSetup(h, source: source, beforeCheck: async () =>
        {
            foreach (var action in new[] { "query", "add" }) await EngineeringAction(h, "mes-work-order", action);
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "mes-work-order", ScopeType = 5 });
            await h.Db.SaveChangesAsync();
        });
        var check = fixture.Review.Source.Check;
        var owner = Baselines(h, files);
        var command = fixture.Command;
        // 在隔离夹具的存储边界替换绑定摘要。即使行级字节哈希相符，延迟约束也必须拒绝整笔提交。
        hook.Before = sql =>
        {
            if (sql.CommandText.Contains("INSERT INTO cp6_engineering_baseline_v1.baselines"))
            {
                var payload = sql.Parameters[sql.Parameters.Count - 2];
                var stored = JsonSerializer.Deserialize<EngineeringBaselineBindingV1>((byte[])payload.Value!, EngineeringProductStoreV1.Json)!;
                var changed = EngineeringBaselineValuesV1.Bytes(stored with { RelationBodyDigest = new string('0', 64) });
                payload.Value = changed;
                sql.Parameters[sql.Parameters.Count - 1].Value = EngineeringBaselineValuesV1.Hash(changed);
            }
            return Task.CompletedTask;
        };
        var mismatch = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.FreezeAsync(command));
        Assert.Equal(("OPERATIONS_OUTCOME_UNKNOWN", 503), (mismatch.Message, mismatch.Status));
        Assert.Contains(new AggregateException(mismatch.InnerException!).Flatten().InnerExceptions,
            failure => failure is Npgsql.PostgresException { SqlState: "P0001", MessageText: "ENGINEERING_BASELINE_BINDING_INVALID" });
        hook.Before = null;
        foreach (var table in new[] { "baselines", "members", "intents" }) Assert.Equal(0, await BaselineCount(h, table));
        Assert.Equal("UNKNOWN", (await owner.OperationAsync(command.OperationId)).State);
        var attempts = 0;
        hook.Before = async sql =>
        {
            if (sql.CommandText.Contains("INSERT INTO cp6_engineering_baseline_v1.intents") && ++attempts == 1)
                await RaiseToolSerialization(sql);
        };
        EngineeringFreezeResultV1? committed = null;
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            committed = await owner.FreezeAsync(command);
            throw new IOException("模拟冻结已提交后响应丢失");
        });
        hook.Before = null;
        Assert.Equal(2, attempts);
        var recovered = await owner.OperationAsync(command.OperationId);
        Assert.Equal("COMMITTED", recovered.State);
        var result = Assert.IsType<EngineeringFreezeResultV1>(recovered.Result);
        Assert.Equal(committed, result);
        var baseline = await owner.ReadAsync(result.Baseline.Id, requireOutputs: true);
        Assert.Equal("FROZEN", baseline.State);
        Assert.Equal("NOT_REQUESTED", baseline.Verification);
        Assert.Equal("NOT_REQUESTED", baseline.Release);
        Assert.Equal(check.Original.Manifest!.OriginalJson, baseline.Original.Manifest.OriginalJson);
        Assert.Equal(check.OriginalJson, baseline.Original.CheckOriginal);
        var relation = await Outputs(h, files).ReadAsync(input.OutputRelations!.Id);
        Assert.Equal(relation.Version.Original.WireOriginal, baseline.Original.OutputRelationsOriginal);
        Assert.Equal(relation.Version.Original.Wire.BodyDigest, baseline.OutputBinding!.RelationBodyDigest);
        Assert.Equal(result.OutputBindingDigest, baseline.OutputBinding.BodyDigest);
        Assert.Single(relation.Version.Original.Wire.Outputs);
        var detail = await IterationReviews(h, files).SubmissionAsync(command.IterationId, command.ReviewSubmissionId);
        var snapshotBytes = System.Text.Encoding.UTF8.GetBytes(detail.OriginalSnapshot);
        Assert.InRange(snapshotBytes.Length, 1, 262144);
        Assert.Equal(command.ApplicationReceiptId, baseline.Original.Review.Receipt.ReceiptId);
        var successor = await owner.SuccessorAsync(new(Guid.NewGuid(), result.Baseline, command.Revision, command.ExpectedEtag, "保留原基线并建立后继"));
        Assert.NotEqual(command.EngineeringCandidate, successor.Candidate);
        var cancelled = await owner.CancelAsync(new(Guid.NewGuid(), command.OperationId, "UNKNOWN", "后继建立后核对原操作"));
        Assert.Equal(result, cancelled.Outcome.Result);
        Assert.Equal(baseline.OriginalJson, (await owner.ReadAsync(result.Baseline.Id, requireOutputs: true)).OriginalJson);
        var mes = ManufacturingCreation(h);
        var wo = await ManufacturingCommand(mes);
        wo.WorkOrder.BaselineId = result.Baseline.Id;
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => mes.CreateCommandAsync(wo));
        Assert.Equal("REL_USE_AUTHORIZATION_REQUIRED", denied.Message);
        if (Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT") is { } evidence)
        {
            await File.WriteAllBytesAsync(Path.Combine(evidence, "internal-freeze-snapshot.json"), snapshotBytes);
            await File.WriteAllBytesAsync(Path.Combine(evidence, "internal-freeze-chain.json"), EngineeringBaselineValuesV1.Bytes(
                new { command, check.Reference, result, recovered, successor, cancelled, application = baseline.Original.Review.Receipt, denied = denied.Message, snapshotBytes = snapshotBytes.Length }));
            await File.WriteAllTextAsync(Path.Combine(evidence, "internal-freeze-manifest.json"), baseline.Original.Manifest.OriginalJson);
            await File.WriteAllTextAsync(Path.Combine(evidence, "internal-freeze-relations.json"), relation.Version.Original.WireOriginal);
            await File.WriteAllTextAsync(Path.Combine(evidence, "internal-freeze-binding.json"), baseline.OutputBindingOriginal!);
            await File.WriteAllBytesAsync(Path.Combine(evidence, "internal-freeze-receipt.json"), EngineeringBaselineValuesV1.Bytes(result));
        }
        Assert.Equal(1, await BaselineCount(h, "baselines"));
        Assert.Equal(revision.Draft.Components.Length, await BaselineCount(h, "members"));
        Assert.Equal(1, await BaselineCount(h, "intents"));
        Assert.Empty(await h.Db.WorkOrders.AsNoTracking().ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0512_release_HTTP_requires_exact_inputs_and_recovers_accepted_dispatch_without_a_permit()
    {
        await using var h = await Seed();
        var settings = await DocumentHostSettings(new ContentStore());
        settings["RequirementEvaluation__EvidenceMode"] = "DEMO";
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings, requestTimeout: TimeSpan.FromSeconds(90));
        var cookies = await Login(host, h);
        var f = await BaselineSetup(h, beforeCheck: () => EngineeringAction(h, "plm-engineering-baseline", "release-request"));
        var contents = f.Review.Source.Files;
        var files = new LocalFileStore(settings["Storage__LocalRoot"]);
        foreach (var entry in contents.Bytes) await files.SaveAsync(new MemoryStream(entry.Value), entry.Key);
        var accepted = await Baselines(h, contents).FreezeAsync(f.Command);
        const string root = "/api/plm-engineering-baselines/owner-v1";
        async Task<T> Read<T>(string path)
        {
            using var response = await host.Send(OperationsRequest(cookies, HttpMethod.Get, root + path));
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await DocumentHttpData<T>(response);
        }
        async Task<HttpResponseMessage> Post(string path, object body, bool csrf = true)
        {
            using var request = OperationsRequest(cookies, HttpMethod.Post, root + path, body);
            if (!csrf) request.Headers.Remove("X-CSRF-Token");
            return await host.Send(request);
        }
        var site = (await Iterations(h, f.Review.Source.Files).SitesAsync()).First(row => row.Enabled).Reference;
        var dispatch = new EngineeringReleaseCommandV1(Guid.NewGuid(), accepted.Baseline, accepted.TechnicalManifestDigest, "TRIAL", [site]);
        var route = "/" + accepted.Baseline.Id + "/release-intents";
        var operation = "/release-operations/" + dispatch.OperationId;
        using (var denied = await Post(route, dispatch, false)) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var supplied = JsonSerializer.SerializeToNode(dispatch, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        supplied["releaseId"] = Guid.NewGuid();
        using (var rejected = await Post(route, supplied)) Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("UNKNOWN", (await Read<EngineeringReleaseOperationV1>(operation)).State);
        using (var response = await Post(route, dispatch))
        {
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(dispatch.OperationId, payload.RootElement.GetProperty("data").GetProperty("operationId").GetGuid());
        }
        Assert.Equal("COMMITTED", (await Read<EngineeringReleaseOperationV1>(operation)).State);
        Assert.Null(Assert.Single(await Read<EngineeringReleaseViewV1[]>(route)).Link);
        using (var response = await Post(operation + "/receipt", new { }))
            Assert.Null((await DocumentHttpData<EngineeringReleaseViewV1>(response)).Link);
        using (var response = await Post(operation + "/close", new { }))
            Assert.Equal(accepted.Baseline, (await DocumentHttpData<EngineeringReleaseOperationV1>(response)).Result!.Baseline);
    }

    private sealed class SimulatedReleaseReader : IEngineeringReleaseReceiptSourceV1
    {
        public string ReleaseOwner => "SIMULATED.PLM.REL.Release";
        public string ReceiptOwner => "SIMULATED.PLM.REL.Receipt";
        public async Task<EngineeringReleaseDisclosureV1?> ReadAuthorizedOriginalAsync(CP6Context db, Guid reader,
            EngineeringReleaseDispatchV1 dispatch, string digest, CancellationToken ct)
        {
            Assert.NotNull(db.Database.CurrentTransaction);
            var payload = await db.Database.SqlQuery<byte[]>($"""
                SELECT payload AS "Value" FROM pg_temp.simulated_rel_receipts WHERE tenant_id={db.CurrentTenantId}
                  AND reader={reader} AND request_key={dispatch.Command.OperationId}
                """).SingleOrDefaultAsync(ct);
            return payload == null ? null : new(JsonSerializer.Deserialize<EngineeringReleaseOwnerLinkV1>(payload)!, ["plm-rel:query"]);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0512_retry_final_revocation_cancel_and_lost_response_arbitrate_original_write_set()
    {
        var hook = new ToolAssociationSqlHook();
        await using var h = await Seed(hook);
        var f = await BaselineSetup(h);
        var cmd = f.Command;
        var owner = Baselines(h, f.Review.Source.Files);
        const string insert = "INSERT INTO cp6_engineering_baseline_v1.intents";
        var attempts = 0;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains(insert)) return;
            attempts++;
            await RaiseToolSerialization(sql);
        };
        var exhausted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.FreezeAsync(cmd));
        Assert.Equal(("TECHNICAL_RETRY", 503), (exhausted.Message, exhausted.Status));
        Assert.Equal(2, attempts);
        attempts = 0;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains(insert)) return;
            if (++attempts == 1) await RaiseToolSerialization(sql);
            await using var revoke = sql.Connection!.CreateCommand();
            revoke.Transaction = sql.Transaction;
            revoke.CommandText = "DELETE FROM public.\"Sys_RoleAction\" WHERE \"ActionCode\"='review-decide'";
            Assert.True(await revoke.ExecuteNonQueryAsync() > 0);
        };
        var revoked = await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => owner.FreezeAsync(cmd));
        Assert.Equal("SCOPE_AUTHORITY_CHANGED", revoked.Message);
        hook.Before = null;
        Assert.Equal(2, attempts);
        Assert.Equal("UNKNOWN", (await owner.OperationAsync(cmd.OperationId)).State);
        foreach (var table in new[] { "baselines", "members", "intents" }) Assert.Equal(0, await BaselineCount(h, table));
        Assert.Equal("CLOSED", (await owner.CancelAsync(new(Guid.NewGuid(), cmd.OperationId, "UNKNOWN", "结果未知后取消原键"))).Outcome.State);
        Assert.Equal("ORIGINAL_OPERATION_CLOSED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.FreezeAsync(cmd))).Message);
        var next = cmd with { OperationId = Guid.NewGuid() };
        var accepted = await owner.FreezeAsync(next);
        var rule = ConfigurationRules(h);
        var policy = await rule.ReadAsync(f.Review.Source.Check.Original.Command.Policy.Id, null);
        await Step(rule, policy, "WITHDRAW");
        var recovered = (await owner.OperationAsync(next.OperationId)).Result;
        Assert.Equal(accepted, recovered);
        var late = await owner.CancelAsync(new(Guid.NewGuid(), next.OperationId, "UNKNOWN", "响应丢失且来源已撤回"));
        Assert.Equal(recovered, late.Outcome.Result);
        Assert.Equal("CHANGED", (await owner.ReadAsync(accepted.Baseline.Id)).SourceStatus);
        Assert.Equal(1, await BaselineCount(h, "baselines"));
        Assert.Equal(1, await BaselineCount(h, "intents"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits()
    {
        var name = await server.CreateIsolatedDatabaseAsync(ReviewSchemaWithNativeIdentity);
        await using var h = await SeedForDatabase(name);
        var f = await BaselineSetup(h, beforeCheck: async () =>
        {
            await EngineeringAction(h, "plm-engineering-baseline", "release-request");
            foreach (var action in new[] { "query", "add" }) await EngineeringAction(h, "mes-work-order", action);
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "mes-work-order", ScopeType = 5 });
            await h.Db.SaveChangesAsync();
            await PhysicalSite(h, "REL-SECOND");
        });
        var original = await Baselines(h, f.Review.Source.Files).FreezeAsync(f.Command);
        var id = original.Baseline.Id;
        var bytes = await h.Db.Database.SqlQuery<byte[]>($"SELECT body AS \"Value\" FROM cp6_engineering_baseline_v1.baselines WHERE baseline_id={id}").SingleAsync();
        var role = "eng_release_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await GrantLegacyReviewLogin(h, role, password, role);
        await h.Db.Database.ExecuteSqlRawAsync($"""
            GRANT SELECT ON cp6_iteration_review_v1.native_identities TO {role};
            REVOKE UPDATE,DELETE ON ALL TABLES IN SCHEMA cp6_engineering_baseline_v1 FROM {role};
            """);
        var conflict = new ToolAssociationSqlHook();
        int attempts = 0;
        void Inject(string statement, int failures)
        {
            attempts = 0;
            conflict.Before = async sql =>
            {
                if (sql.CommandText.Contains(statement, StringComparison.Ordinal) && ++attempts <= failures)
                    await RaiseToolSerialization(sql);
            };
        }
        await using var runtime = ReviewLoginContext(h, role, password, conflict);
        await runtime.Database.OpenConnectionAsync();
        Assert.Equal(role, await runtime.Database.SqlQueryRaw<string>("SELECT session_user::text AS \"Value\"").SingleAsync());
        Assert.Equal(bytes, await runtime.Database.SqlQuery<byte[]>($"SELECT body AS \"Value\" FROM cp6_engineering_baseline_v1.baselines WHERE baseline_id={id}").SingleAsync());
        await h.Db.GetService<IMigrator>().MigrateAsync("20261129232500_EngineeringReleaseIntents");
        var grants = await runtime.Database.SqlQueryRaw<string>("""
            SELECT c.relname||':'||coalesce(r.rolname::text,'PUBLIC')||':'||a.privilege_type||':'||a.is_grantable::text AS "Value"
            FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.relnamespace='cp6_engineering_baseline_v1'::regnamespace AND c.relname IN ('release_intents','release_links')
              AND a.grantee<>c.relowner ORDER BY 1
            """).ToArrayAsync();
        Assert.Equal(new[] { $"release_intents:{role}:INSERT:false", $"release_intents:{role}:SELECT:false",
            $"release_links:{role}:INSERT:false", $"release_links:{role}:SELECT:false" }, grants);
        var business = h with { Db = runtime };
        var owner = Baselines(business, f.Review.Source.Files, new SimulatedReleaseReader());
        await runtime.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE simulated_rel_receipts(tenant_id uuid, reader uuid, request_key uuid, payload bytea, PRIMARY KEY(tenant_id,reader,request_key));
            """);
        var baseline = await owner.ReadAsync(id);
        Assert.Equal(bytes, System.Text.Encoding.UTF8.GetBytes(baseline.OriginalJson));
        Assert.Equal("REQUIRED_OUTPUT_MAPPING", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ReadAsync(id, requireOutputs: true))).Message);
        var sites = await Iterations(h, f.Review.Source.Files).SitesAsync();
        var targets = sites.Where(s => s.Enabled).Take(2).Select(s => s.Reference).ToArray();
        Assert.Equal(2, targets.Length);
        var trial = new EngineeringReleaseCommandV1(Guid.NewGuid(), original.Baseline, original.TechnicalManifestDigest, "TRIAL", [targets[0]]);
        var production = trial with { OperationId = Guid.NewGuid(), Purpose = "PRODUCTION", TargetRefs = [targets[1]] };
        var wrongTarget = production with { TargetRefs = [targets[1] with { Version = "999" }] };
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RequestReleaseAsync(wrongTarget))).Status);
        Assert.Equal("UNKNOWN", (await owner.ReleaseOperationAsync(production.OperationId, false)).State);
        const string dispatchWrite = "INSERT INTO cp6_engineering_baseline_v1.release_intents";
        Inject(dispatchWrite, 2);
        var exhausted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RequestReleaseAsync(trial));
        Assert.Equal(("TECHNICAL_RETRY", 503, 2), (exhausted.Message, exhausted.Status, attempts));
        Assert.Equal("UNKNOWN", (await owner.ReleaseOperationAsync(trial.OperationId, false)).State);
        var closeKey = Guid.NewGuid();
        const string journalWrite = "INSERT INTO cp6_main_owner_v1.operations";
        Inject(journalWrite, 2);
        Assert.Equal("TECHNICAL_RETRY", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ReleaseOperationAsync(closeKey, true))).Message);
        Assert.Equal("UNKNOWN", (await owner.ReleaseOperationAsync(closeKey, false)).State);
        Inject(journalWrite, 1);
        Assert.Equal("CLOSED", (await owner.ReleaseOperationAsync(closeKey, true)).State);
        Assert.Equal(2, attempts);
        Inject(dispatchWrite, 1);
        var accepted = await owner.RequestReleaseAsync(trial);
        Assert.Equal(2, attempts);
        conflict.Before = null;
        _ = await owner.RequestReleaseAsync(production);
        Assert.Equal(accepted, await owner.RequestReleaseAsync(trial));
        Assert.Equal(accepted, (await owner.ReleaseOperationAsync(trial.OperationId, true)).Result);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RequestReleaseAsync(trial with { Purpose = "PILOT" }))).Status);
        Assert.Null((await owner.ReconcileReleaseAsync(trial.OperationId)).Link);

        var link = new EngineeringReleaseOwnerLinkV1(ScopeEnvironment, h.Tenant, trial.OperationId, accepted.DispatchDigest,
            new("SIMULATED.PLM.REL.Release", Guid.NewGuid(), "1", new string('a', 64)),
            new("SIMULATED.PLM.REL.Receipt", Guid.NewGuid(), "1", new string('b', 64)));
        async Task Issue(EngineeringReleaseOwnerLinkV1 evidence) => await runtime.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO pg_temp.simulated_rel_receipts VALUES ({h.Tenant},{h.User},{trial.OperationId},{JsonSerializer.SerializeToUtf8Bytes(evidence)})
            ON CONFLICT (tenant_id,reader,request_key) DO UPDATE SET payload=EXCLUDED.payload
            """);
        await Issue(link with { RequestKey = production.OperationId });
        Assert.Equal("ENGINEERING_RELEASE_RECEIPT_MISMATCH", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ReconcileReleaseAsync(trial.OperationId))).Message);
        await Issue(link with { Release = link.Release with { Owner = "SIMULATED.OTHER" } });
        Assert.Equal("ENGINEERING_RELEASE_RECEIPT_MISMATCH", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ReconcileReleaseAsync(trial.OperationId))).Message);
        await Issue(link);
        const string linkWrite = "INSERT INTO cp6_engineering_baseline_v1.release_links";
        Inject(linkWrite, 2);
        Assert.Equal("TECHNICAL_RETRY", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ReconcileReleaseAsync(trial.OperationId))).Message);
        Assert.Null((await owner.ReleaseIntentsAsync(id, 1)).Single(row => row.Dispatch.Command.OperationId == trial.OperationId).Link);
        Inject(linkWrite, 1);
        Assert.Equal(link, (await owner.ReconcileReleaseAsync(trial.OperationId)).Link);
        Assert.Equal(2, attempts);
        conflict.Before = null;
        Assert.Equal(link, (await owner.ReconcileReleaseAsync(trial.OperationId)).Link);
        var rows = await owner.ReleaseIntentsAsync(id, 1);
        Assert.Equal(link, rows.Single(row => row.Dispatch.Command.OperationId == trial.OperationId).Link);
        Assert.Null(rows.Single(row => row.Dispatch.Command.OperationId == production.OperationId).Link);
        var after = await owner.ReadAsync(id);
        Assert.Equal("REQUESTED", after.Release);
        var usage = await owner.WhereUsedAsync(id);
        var actualUse = Assert.Single(usage, row => row.Status == "VERIFIED_RELEASE_LINK");
        Assert.Equal(link.Release, Assert.Single(actualUse.References));
        Assert.Contains("plm-rel:query", actualUse.ReadActions!);
        Assert.Contains(usage, row => row.Status == "UNKNOWN");
        Assert.Equal(baseline.OriginalJson, after.OriginalJson);
        var mes = ManufacturingCreation(h);
        var request = await ManufacturingCommand(mes);
        request.WorkOrder.BaselineId = id;
        Assert.Equal("REL_USE_AUTHORIZATION_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => mes.CreateCommandAsync(request))).Message);
        Assert.Equal("REL_USE_AUTHORIZATION_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => mes.CreateAsync(request.WorkOrder, null))).Message);
        Assert.Empty(await h.Db.WorkOrders.AsNoTracking().ToArrayAsync());
        Assert.Empty(await h.Db.StockTransactions.AsNoTracking().ToArrayAsync());
        await runtime.Database.ExecuteSqlRawAsync("DELETE FROM pg_temp.simulated_rel_receipts");
        Assert.Equal("ENGINEERING_RELEASE_RECEIPT_UNAVAILABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ReleaseIntentsAsync(id, 1))).Message);
    }
}
