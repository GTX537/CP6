using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using CP6.Space.Application;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpacePubRecovery_two_preview_tickets_and_keys_race_then_archive_gap_never_reissues()
    {
        await using var f = await PrepareSeal();
        var settings = SpaceDesignSettings(f.H.Tenant, f.Input.SiteId);
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D");
        settings["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = "CP6.Tests";
        settings["DOTNET_STARTUP_HOOKS"] = typeof(SealApprovalHostingStartup).Assembly.Location;
        settings[SealApprovalHostingStartup.FixtureSwitch] = "isolated";
        await using var host = await AuthenticationApiProcess.Start(f.H.Db.Database.GetConnectionString()!, settings);
        var actor = await Login(host, f.H);
        async Task<PublicationSealRequest> Preview()
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post, PublicationPath + "previews", f.Input));
            Assert.True(response.StatusCode == HttpStatusCode.OK, await OperationsFailure(response));
            var preview = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(f.Body.PreviewDigest, preview.GetProperty("previewDigest").GetString());
            return f.Body with { PreviewId = preview.GetProperty("previewId").GetString()! };
        }
        async Task<(int Status, PublicationSealResult Result)> Seal(string key, PublicationSealRequest body)
        {
            using var request = OperationsRequest(actor, HttpMethod.Post, PublicationPath + "publications", body);
            request.Headers.Add("Idempotency-Key", key);
            using var response = await host.Send(request);
            Assert.True(response.IsSuccessStatusCode, await OperationsFailure(response));
            return ((int)response.StatusCode, Assert.IsType<PublicationSealResult>(
                await response.Content.ReadFromJsonAsync<PublicationSealResult>()));
        }
        var a = await Preview();
        var b = await Preview();
        Assert.NotEqual(a.PreviewId, b.PreviewId);
        var results = await Task.WhenAll(Seal("one", a), Seal("two", b));
        Assert.Equal(new[] { 200, 201 }, results.Select(x => x.Status).Order().ToArray());
        var original = results[0].Result;
        Assert.Equal(original, results[1].Result);
        Assert.Equal(original, await f.Recover("one"));
        Assert.Equal(original, await f.Recover("two"));
        Assert.Equal(1, await f.Space.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_space_gate_v1.bindings
            """).SingleAsync());
        await f.Reject(409, "SOURCE_INTENT_CONFLICT", "third",
            b with { SourceDecisionRef = b.SourceDecisionRef with { Id = Guid.NewGuid() } });
        // 隔离库只遮住归档后的目标原件，保留历史数据和命令。不得在缺口上再创建决定。
        await f.Space.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.targets RENAME TO archived_targets;
            CREATE VIEW cp6_space_publication_v1.targets AS
                SELECT * FROM cp6_space_publication_v1.archived_targets WHERE false
            """);
        Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(() => f.Recover("one"))).StatusCode);
        await f.Reject(503, key: "one", body: a);
        await f.Reject(503, key: "another", body: a);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubRecovery_ordinary_member_seals_and_recovers_until_group_is_revoked()
    {
        var member = "wp1308_c_" + Guid.NewGuid().ToString("N");
        await using var f = await PrepareSeal(member: member);
        var original = (await f.Submit()).Result;
        Assert.Equal(original, await f.Recover());
        Assert.Equal(original, (await f.Service.OriginalAsync(original.PublicationId, default)).Result);
        using var quoting = new NpgsqlCommandBuilder();
        var revoke = "REVOKE " + quoting.QuoteIdentifier(member + "_group") + " FROM " + quoting.QuoteIdentifier(member);
        await f.H.Db.Database.ExecuteSqlRawAsync(revoke);
        Assert.Equal(503, (await Assert.ThrowsAsync<SpaceProblemException>(() => f.Recover())).StatusCode);
    }

    [TenantManagementPostgresTheory]
    [InlineData(1, 422)]
    [InlineData(2000, 413)]
    public async Task SpacePubFreeze_filtered_preview_cannot_hide_missing_members_or_split_2001(int extra, int status)
    {
        await using var f = await PrepareSeal(approved: false, extraLocations: extra);
        Assert.Null(f.Reservation.ApprovalBinding);
        await f.Reject(status);
        Assert.Equal(0, f.Source.Reads);
        await AssertNoSeal(f);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubFreeze_scenario_and_changed_definition_or_validation_are_rejected_before_approval()
    {
        await using var f = await PrepareSeal();
        var scenario = SpaceModelVersion.CreateInitializingPlanningScenario(f.H.Tenant, f.Input.ModelId, 5,
            "情景版", Guid.Parse(f.Input.ExpectedPublishedVersionId), Guid.NewGuid());
        scenario.CompleteInitialization(0);
        f.Space.Add(scenario);
        await f.Space.SaveChangesAsync();
        f.Space.ChangeTracker.Clear();
        var before = await f.State();
        var denied = await Assert.ThrowsAsync<SpaceProblemException>(() => f.Service.SealAsync("scenario",
            f.Body with { VersionId = scenario.Id }, () => f.Input with { VersionId = scenario.Id }, default));
        Assert.Equal("SPACE_SCENARIO_NOT_ELIGIBLE", denied.Code);
        Assert.Equal(before, await f.State());
        var reference = f.Input.TargetDefinitionRef;
        var service = SpaceTargets(f.H);
        var target = await service.ReadAsync(reference.WarehouseId, reference.TargetId);
        await service.PublishAsync(reference.WarehouseId, reference.TargetId,
            new(Guid.NewGuid(), target.Definition, target.MemberIds, target.Mappings));
        await f.Reject(412);
        Assert.Equal(0, f.Source.Reads);
        await AssertNoSeal(f);
        await using var changed = await PrepareSeal();
        await changed.Space.Database.ExecuteSqlRawAsync("""
            UPDATE public."Space_ValidationRun" SET "RuleSetVersion"='REPLACED'
            """);
        await changed.Reject(412);
        await AssertNoSeal(changed);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubRecovery_original_alias_conflicts_and_read_after_revocation()
    {
        await using var f = await PrepareSeal();
        var version = f.Input.VersionId;
        var before = await f.Space.Versions.AsNoTracking().SingleAsync(v => v.Id == version);
        var model = await f.Space.Models.AsNoTracking().SingleAsync();
        var first = await f.Submit();
        Assert.True(first.Created);
        var result = first.Result;
        Assert.Equal(f.Reservation.Identity.PublicationId, result.PublicationId);
        Assert.NotEqual(Guid.Empty, result.BindingId);
        var after = await f.Space.Versions.AsNoTracking().SingleAsync(v => v.Id == version);
        Assert.Equal(SpaceVersionStatus.Ready, after.Status);
        Assert.Equal((before.ContentRevision, before.ContentHash, before.ValidatedHash),
            (after.ContentRevision, after.ContentHash, after.ValidatedHash));
        var current = await f.Space.Models.AsNoTracking().SingleAsync();
        Assert.Null(current.ActiveDraftVersionId);
        Assert.Equal(model.CurrentPublishedVersionId, current.CurrentPublishedVersionId);
        Assert.NotEqual(model.RowVersion, current.RowVersion);
        Assert.Equal(SpaceVersionStatus.Published, (await f.Space.Versions.AsNoTracking()
            .SingleAsync(v => v.Id == current.CurrentPublishedVersionId)).Status);
        var original = await f.Service.OriginalAsync(result.PublicationId, default);
        Assert.Equal(result, original.Result);
        Assert.Equal("SIMULATED/EXTERNAL", original.Approval.Issuer);
        var target = Assert.Single(original.Targets);
        var image = PublicationWire.Read(new(Guid.NewGuid(), f.Input.TargetDefinitionRef.PrecheckId!.Value,
            "SIMULATED", target.RawSha, [new(1, 1, target.Raw)]));
        Assert.Equal("7", Assert.Single(image.Envelope.Publication.Items).Revision);
        Assert.Equal(1, await f.Space.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_space_publication_v1.outbox
            WHERE state='AWAITING_DELIVERY_AUTHORIZATION' AND NOT sendable
            """).SingleAsync());
        var state = await f.State();
        Assert.Equal(new PublicationSealResponse(false, result), await f.Submit());
        Assert.Equal(result, await f.Recover());
        Assert.Equal(state, await f.State());
        await f.Reject(409, "REQUEST_CONTENT_CONFLICT", body: f.Body with { Reason = "不同正文" });
        var alias = await f.Submit("second/非数字", f.Body with { Reason = "另一说明" });
        Assert.Equal(new PublicationSealResponse(false, result), alias);
        Assert.Equal(result, await f.Recover("second/非数字"));
        await f.Reject(409, "SOURCE_INTENT_CONFLICT", "third",
            f.Body with { SourceDecisionRef = f.Body.SourceDecisionRef with { Id = Guid.NewGuid() } });
        var reads = f.Source.Reads;
        await f.Space.Database.ExecuteSqlRawAsync("UPDATE public.test_seal_approval SET revoked=true");
        await RevokeTransferAction(f.H, "space", "source:publish");
        await RevokeTransferAction(f.H, "space", "model:publish");
        Assert.Equal(result, await f.Service.LookupAsync("SOURCE_FREEZE",
            "source-version:" + version.ToString("D").ToUpperInvariant(), "order-A/07", default));
        Assert.Equal(result, (await f.Service.SealAsync("order-A/07", f.Body,
            () => throw new InvalidOperationException("查原不应重新打开预览。"), default)).Result);
        Assert.Equal(reads, f.Source.Reads);
        await f.Reject(404, key: "new-after-revoke");
        await RevokeTransferAction(f.H, "space", "model:read");
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(() => f.Recover())).StatusCode);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubRecovery_http_unconfigured_source_and_hidden_subkeys_match_byte_for_byte()
    {
        await using var f = await PrepareSeal();
        var settings = SpaceDesignSettings(f.H.Tenant, f.Input.SiteId);
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D");
        await using var host = await AuthenticationApiProcess.Start(f.H.Db.Database.GetConnectionString()!, settings);
        var actor = await Login(host, f.H);
        async Task<byte[]> Read(string path, HttpStatusCode expected = HttpStatusCode.NotFound, object? body = null)
        {
            using var request = OperationsRequest(actor, body == null ? HttpMethod.Get : HttpMethod.Post,
                PublicationPath + path, body);
            if (path == "publications") request.Headers.Add("Idempotency-Key", "order-A/07");
            using var response = await host.Send(request);
            Assert.True(response.StatusCode == expected, await OperationsFailure(response));
            return await response.Content.ReadAsByteArrayAsync();
        }
        var preview = JsonSerializer.Deserialize<JsonElement>(await Read("previews", HttpStatusCode.OK, f.Input));
        var state = await f.State();
        await Read("publications", HttpStatusCode.ServiceUnavailable,
            f.Body with { PreviewId = preview.GetProperty("previewId").GetString()! });
        Assert.Equal(state, await f.State());
        var result = (await f.Submit()).Result;
        var path = "operations/lookup?operationKind=SOURCE_FREEZE&targetKey=" + f.Reservation.TargetKey + "&operationKey=";
        var publication = $"publications/{result.PublicationId:D}";
        var hidden = await Read(path + "missing");
        Assert.Equal(hidden, await Read($"publications/{Guid.NewGuid():D}"));
        Assert.Equal(hidden, await Read(path.Replace(f.Input.VersionId.ToString("D"), Guid.NewGuid().ToString("D")) + "missing"));
        await RevokeTransferAction(f.H, "space", "source:publish");
        await Read(path + "order-A%2F07", HttpStatusCode.OK);
        await Read(publication, HttpStatusCode.OK);
        await using var other = await SeedForDatabase(f.Database);
        await GrantSpaceDesignActions(other, "model:read");
        actor = await Login(host, other);
        Assert.Equal(hidden, await Read(path + "order-A%2F07"));
        Assert.Equal(hidden, await Read(publication));
        actor = await Login(host, f.H);
        await RevokeTransferAction(f.H, "space", "model:read");
        Assert.Equal(hidden, await Read(path + "order-A%2F07"));
        Assert.Equal(hidden, await Read(publication));
        Assert.Equal(hidden, await Read(path + "missing"));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubFreeze_current_model_revision_must_match_and_another_active_draft_is_not_cleared()
    {
        await using var f = await PrepareSeal(false);
        var model = await f.Space.Models.SingleAsync();
        var replacement = SpaceModelVersion.CreateDraft(f.H.Tenant, model.Id, 5, "另一草稿", model.CurrentPublishedVersionId);
        f.Space.Add(replacement);
        model.ReleaseDraft(f.Input.VersionId);
        model.ReserveDraft(replacement);
        await f.Space.SaveChangesAsync();
        f.Space.ChangeTracker.Clear();
        await f.Reject(412);
        var preview = await f.Service.PreviewAsync(f.Input, new(null, null, null, false, 200, null), null, default);
        var context = await f.Service.ReserveAsync(f.Input, preview.PreviewDigest, default);
        Assert.Equal(f.Reservation.Identity, context.Identity);
        Assert.NotEqual(f.Reservation.ExpectedModelRevision, context.ExpectedModelRevision);
        var decision = f.Body.SourceDecisionRef;
        var approval = new PublicationApproval("SIMULATED/EXTERNAL", decision, "SOURCE_FREEZE",
            context.ApprovalBinding!, "SIMULATED/review", "", DateTimeOffset.UtcNow.AddMinutes(-1),
            DateTimeOffset.UtcNow.AddHours(1), false);
        await f.Space.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.test_seal_approval(tenant,id,body)
            VALUES({f.H.Tenant},{decision.Id},{JsonSerializer.SerializeToUtf8Bytes(approval)})
            """);
        var result = await f.Submit("new-preview", f.Body with { PreviewDigest = preview.PreviewDigest,
            ContextRef = context.ContextRef, PreviewId = "preview-B" });
        Assert.Equal(result.Result.ExpectedModelRevision, result.Result.SealedModelRevision);
        Assert.Equal(replacement.Id, (await f.Space.Models.AsNoTracking().SingleAsync()).ActiveDraftVersionId);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubFreeze_missing_uncommitted_expired_revoked_and_mismatched_approval_have_no_effect()
    {
        await using var f = await PrepareSeal(false);
        await f.Reject(422, "SOURCE_APPROVAL_REQUIRED");
        var decision = f.Body.SourceDecisionRef;
        var approval = new PublicationApproval("SIMULATED", decision, "SOURCE_FREEZE",
            f.Reservation.ApprovalBinding!, "SIMULATED/proof", "", DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddHours(1), false);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(approval);
        f.Source.Before = async tx =>
        {
            await using var command = new NpgsqlCommand("""
                SAVEPOINT issue;
                INSERT INTO public.test_seal_approval(tenant,id,body) VALUES(@tenant,@id,@body);
                RELEASE SAVEPOINT issue
                """, tx.Connection, tx);
            command.Parameters.AddWithValue("tenant", f.H.Tenant);
            command.Parameters.AddWithValue("id", decision.Id);
            command.Parameters.AddWithValue("body", bytes);
            await command.ExecuteNonQueryAsync();
            Assert.Equal(0, await f.Space.Database.SqlQueryRaw<int>(
                """SELECT count(*)::int AS "Value" FROM public.test_seal_approval""").SingleAsync());
        };
        await f.Reject(422, "SOURCE_APPROVAL_INVALID");
        f.Source.Before = null;
        await f.Space.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.test_seal_approval(tenant,id,body,expires)
            VALUES({f.H.Tenant},{decision.Id},{bytes},clock_timestamp()-interval '1 second')
            """);
        await f.Reject(422, "SOURCE_APPROVAL_INVALID");
        await f.Space.Database.ExecuteSqlRawAsync("""
            UPDATE public.test_seal_approval SET expires=clock_timestamp()+interval '1 hour',revoked=true
            """);
        await f.Reject(422, "SOURCE_APPROVAL_INVALID");
        var wrong = approval with { Binding = approval.Binding with { PreviewDigest = new string('0', 64) } };
        await f.Space.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.test_seal_approval SET revoked=false,body={JsonSerializer.SerializeToUtf8Bytes(wrong)}
            """);
        await f.Reject(422, "SOURCE_APPROVAL_INVALID");
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubFreeze_current_fence_and_second_target_failure_rollback_every_original()
    {
        await using var f = await PrepareSeal();
        var fired = false;
        f.Hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_space_publication_v1.outbox")) return;
            fired = true;
            await using var revoke = new NpgsqlCommand("""
                DELETE FROM public."Sys_RoleAction" WHERE "TenantId"=@tenant AND "MenuId"=900
                    AND "RoleId"=72 AND "ActionCode"='source:publish'
                """, (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!);
            revoke.Parameters.AddWithValue("tenant", f.H.Tenant);
            Assert.Equal(1, await revoke.ExecuteNonQueryAsync());
        };
        await f.Reject(404);
        Assert.True(fired);
        fired = false;
        f.Hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_space_publication_v1.outbox")) return;
            // 没有分区许可。第一目标已写后，以第二次目标写的唯一冲突注入失败，不提交假分区。
            await using var command = new NpgsqlCommand("""
                INSERT INTO cp6_space_publication_v1.targets(tenant_id,publication_id,target_id,snapshot,raw,raw_sha,metadata)
                SELECT tenant_id,publication_id,target_id,snapshot,raw,raw_sha,metadata FROM cp6_space_publication_v1.targets
                """, (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!);
            fired = true;
            await command.ExecuteNonQueryAsync();
        };
        await f.Reject(503);
        Assert.True(fired);
        f.Hook.Before = null;
        var reads = f.Source.Reads;
        f.Source.Before = async tx =>
        {
            if (f.Source.Reads != reads + 2) return;
            await using var revoke = new NpgsqlCommand("UPDATE public.test_seal_approval SET revoked=true", tx.Connection, tx);
            await revoke.ExecuteNonQueryAsync();
        };
        await f.Reject(422, "SOURCE_APPROVAL_INVALID");
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubRecovery_retry_40001_once_and_lookup_after_commit_ack_loss()
    {
        await using var f = await PrepareSeal();
        var attempts = 0;
        f.Hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_space_publication_v1.commands")) return;
            if (++attempts == 1)
            {
                await using var failure = new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                    (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!);
                await failure.ExecuteNonQueryAsync();
            }
            f.Fault.Armed = true;
        };
        var result = await f.Submit();
        Assert.Equal(2, attempts);
        Assert.Equal(result.Result, await f.Recover());
        Assert.Equal(1, await f.Space.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_space_publication_v1.seals
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubFreeze_rejects_stale_gate_current_source_and_invalid_locator()
    {
        await using var f = await PrepareSeal();
        await f.Reject(400, key: new string('k', 81));
        await f.Reject(412, body: f.Body with { ExpectedWriteGateRevision = "987654" });
        await f.Reject(412, body: f.Body with { ContextRef = new string('0', 64) });
        await f.Reject(412, body: f.Body with { ExpectedContentRevision = f.Input.ExpectedContentRevision + 1 });
        await f.Space.Database.ExecuteSqlRawAsync("""
            UPDATE public."Space_Model" SET "ActiveDraftVersionId"=NULL
            """);
        await f.Reject(412);
        await using var moved = await PrepareSeal();
        await moved.H.Db.Space_Locations.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, 2));
        await moved.Reject(412);
    }
}
