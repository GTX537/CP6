using System.Net;
using System.Net.Http.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SpacePubFreeze_edit_and_seal_serialize_both_directions(bool editFirst)
    {
        await using var f = await PrepareSeal();
        var connection = f.H.Db.Database.GetConnectionString()!;
        await using var observer = new NpgsqlConnection(connection);
        await observer.OpenAsync();
        await using var editor = SpaceDesignContext(connection, new(f.H.Tenant, f.H.User));
        var draft = await editor.Versions.SingleAsync(x => x.Id == f.Input.VersionId);
        draft.TouchContent();
        if (editFirst)
        {
            await using var tx = await editor.Database.BeginTransactionAsync();
            await editor.SaveChangesAsync();
            var sealing = f.Submit();
            await WaitForFence(observer, ((NpgsqlConnection)editor.Database.GetDbConnection()).ProcessID,
                "%Space_ModelVersion%", null, sealing);
            await tx.CommitAsync();
            Assert.Equal(412, (await Assert.ThrowsAsync<SpaceProblemException>(() => sealing)).StatusCode);
            Assert.Equal(SpaceVersionStatus.Draft, (await editor.Versions.AsNoTracking().SingleAsync(x => x.Id == draft.Id)).Status);
            await AssertNoSeal(f);
        }
        else
        {
            Task<int>? edit = null;
            f.Hook.Before = async command =>
            {
                if (!command.CommandText.Contains("INSERT INTO cp6_space_gate_v1.bindings")) return;
                edit = editor.SaveChangesAsync();
                await WaitForFence(observer, ((NpgsqlConnection)command.Connection!).ProcessID,
                    "%Space_ModelVersion%", null, edit);
            };
            var sealedVersion = await f.Submit();
            Assert.True(sealedVersion.Created);
            var failure = await Assert.ThrowsAsync<DbUpdateException>(() => edit!);
            Assert.Equal("SOURCE_VERSION_FROZEN", Assert.IsType<PostgresException>(failure.GetBaseException()).MessageText);
            Assert.Equal(sealedVersion.Result, await f.Recover());
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SpacePubFreeze_approval_revocation_and_seal_have_one_order(bool revokeFirst)
    {
        await using var f = await PrepareSeal();
        var connection = f.H.Db.Database.GetConnectionString()!;
        await using var other = new NpgsqlConnection(connection);
        await using var observer = new NpgsqlConnection(connection);
        await other.OpenAsync();
        await observer.OpenAsync();
        const string sql = "UPDATE public.test_seal_approval SET revoked=true";
        if (revokeFirst)
        {
            await using var tx = await other.BeginTransactionAsync();
            await using var update = new NpgsqlCommand(sql, other, tx);
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
            var attempt = f.Submit();
            await WaitForFence(observer, other.ProcessID, "%test_seal_approval%", null, attempt);
            await tx.CommitAsync();
            Assert.Equal("SOURCE_APPROVAL_INVALID", (await Assert.ThrowsAsync<SpaceProblemException>(() => attempt)).Code);
            await AssertNoSeal(f);
        }
        else
        {
            await using var update = new NpgsqlCommand(sql, other);
            Task<int>? revoke = null;
            f.Hook.Before = async cmd =>
            {
                if (!cmd.CommandText.Contains("INSERT INTO cp6_space_gate_v1.bindings")) return;
                revoke = update.ExecuteNonQueryAsync();
                await WaitForFence(observer, ((NpgsqlConnection)cmd.Connection!).ProcessID, "%test_seal_approval%", null, revoke);
            };
            var sealedVersion = await f.Submit();
            Assert.Equal(1, await revoke!);
            Assert.Equal(sealedVersion.Result, await f.Recover());
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SpacePubFreeze_old_binding_and_publication_compete_for_same_gate(bool oldFirst)
    {
        await using var f = await PrepareSeal();
        var version = await f.Space.Versions.AsNoTracking().SingleAsync(v => v.Id == f.Input.VersionId);
        var legacy = new SpaceFreezeInputV1(f.H.Tenant, f.Input.SiteId, f.Input.ModelId, version.Id,
            version.ContentRevision, version.ContentHash!, version.RuleSetVersion!, version.WmsCapabilityHash!,
            long.Parse(f.Body.ExpectedWriteGateRevision, System.Globalization.CultureInfo.InvariantCulture),
            Guid.NewGuid(), Guid.NewGuid(), 1, [f.Input.TargetDefinitionRef.TargetId], new string('a', 64));
        var connection = f.H.Db.Database.GetConnectionString()!;
        await using var observer = new NpgsqlConnection(connection);
        await observer.OpenAsync();
        if (oldFirst)
        {
            await using var barrier = new NpgsqlConnection(connection);
            await barrier.OpenAsync();
            await using var tx = await barrier.BeginTransactionAsync();
            await using var block = new NpgsqlCommand("LOCK TABLE cp6_space_gate_v1.bindings IN SHARE MODE", barrier, tx);
            await block.ExecuteNonQueryAsync();
            var first = Freezer(f.H).FreezeAsync(legacy);
            var wait = await WaitForFence(observer, barrier.ProcessID, "%bindings%", null, first);
            var second = f.Submit();
            await WaitForFence(observer, wait.Backend, "%", null, second);
            await tx.RollbackAsync();
            Assert.Equal(legacy.PublicationId, (await first).PublicationId);
            Assert.Equal("SOURCE_VERSION_FROZEN", (await Assert.ThrowsAsync<SpaceProblemException>(() => second)).Code);
            await AssertNoSeal(f, 1);
        }
        else
        {
            Task<SpaceFrozenBindingV1>? second = null;
            f.Hook.Before = async cmd =>
            {
                if (!cmd.CommandText.Contains("INSERT INTO cp6_space_gate_v1.bindings")) return;
                second = Freezer(f.H).FreezeAsync(legacy);
                await WaitForFence(observer, ((NpgsqlConnection)cmd.Connection!).ProcessID, "%", null, second);
            };
            var first = await f.Submit();
            Assert.Equal("SOURCE_VERSION_FROZEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => second!)).Message);
            Assert.Equal(first.Result, await f.Recover());
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SpacePubFreeze_old_publish_http_and_seal_cannot_both_commit(bool oldFirst)
    {
        await using var f = await PrepareSeal();
        var connection = f.H.Db.Database.GetConnectionString()!;
        await using var host = await StartPublishSubmissionHost(connection, f.H.Tenant, f.Input.SiteId);
        var actor = await Login(host, f.H);
        var path = $"{SpaceDesignPath}/versions/{f.Input.VersionId:D}";
        using var response = await host.Send(OperationsRequest(actor, HttpMethod.Get, path + "/publish-preview?includeNoOp=true"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await OperationsFailure(response));
        var preview = Assert.IsType<SpacePublishPreviewDto>(await response.Content.ReadFromJsonAsync<SpacePublishPreviewDto>());
        var command = new PublishSubmission(path + "/publish-attempts", Guid.NewGuid().ToString("D"),
            new CreateSpacePublishAttemptRequest(Guid.Parse(f.Input.ExpectedPublishedVersionId), preview.ValidationRunId,
                preview.PlanHash, "旧发布交错", preview.WarningAcknowledgementHash));
        await using var observer = new NpgsqlConnection(connection);
        await observer.OpenAsync();
        if (oldFirst)
        {
            await using var barrier = new NpgsqlConnection(connection);
            await barrier.OpenAsync();
            await using var tx = await HoldUnderlayTable(barrier, "Space_PublishAttempt");
            var publishing = SendPublishSubmission(host, actor, command);
            var wait = await WaitForFence(observer, barrier.ProcessID, "%Space_PublishAttempt%", null, publishing);
            var sealing = f.Submit();
            await WaitForFence(observer, wait.Backend, "%", null, sealing);
            await tx.RollbackAsync();
            using var published = await publishing;
            Assert.True(published.StatusCode == HttpStatusCode.Accepted, await OperationsFailure(published));
            Assert.Equal(412, (await Assert.ThrowsAsync<SpaceProblemException>(() => sealing)).StatusCode);
            await AssertNoSeal(f);
        }
        else
        {
            Task<HttpResponseMessage>? publishing = null;
            f.Hook.Before = async cmd =>
            {
                if (!cmd.CommandText.Contains("INSERT INTO cp6_space_gate_v1.bindings")) return;
                publishing = SendPublishSubmission(host, actor, command);
                await WaitForFence(observer, ((NpgsqlConnection)cmd.Connection!).ProcessID, "%", null, publishing);
            };
            var first = await f.Submit();
            using var rejected = await publishing!;
            Assert.Contains(rejected.StatusCode, new[] { HttpStatusCode.Conflict, HttpStatusCode.PreconditionFailed });
            Assert.Empty(await f.Space.PublishAttempts.AsNoTracking().ToArrayAsync());
            Assert.Equal(first.Result, await f.Recover());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubFreeze_root_registration_reacquires_after_savepoint_and_leaves_no_effect()
    {
        var hook = new StartWriteHook();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [hook]);
        var (site, _, _, _) = await SourceOriginal(h);
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (draft, _, _) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var locks = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("FOR UPDATE") && command.CommandText.Contains("UPDATE cp6_space_gate_v1.heads"))
                locks++;
            return Task.CompletedTask;
        };
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await tx.CreateSavepointAsync("seal_root");
        var first = Freezer(h);
        var second = Freezer(h);
        await first.HoldRootsAsync(site, draft.ModelId, draft.Id, default);
        await second.HoldRootsAsync(site, draft.ModelId, draft.Id, default);
        Assert.Equal(1, locks);
        await tx.RollbackToSavepointAsync("seal_root");
        await second.HoldRootsAsync(site, draft.ModelId, draft.Id, default);
        Assert.Equal(2, locks);
        await tx.RollbackAsync();
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_space_gate_v1.heads WHERE lock_xact=pg_current_xact_id_if_assigned()
            """).SingleAsync());
    }

    private static async Task AssertNoSeal(SealFixture f, int otherBindings = 0)
    {
        Assert.Equal(otherBindings, await f.Space.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_space_gate_v1.bindings
            """).SingleAsync());
        Assert.Equal(0, await f.Space.Database.SqlQueryRaw<int>("""
            SELECT ((SELECT count(*) FROM cp6_space_publication_v1.seals) +
                (SELECT count(*) FROM cp6_space_publication_v1.commands) +
                (SELECT count(*) FROM cp6_space_publication_v1.source_refs) +
                (SELECT count(*) FROM cp6_space_publication_v1.targets) +
                (SELECT count(*) FROM cp6_space_publication_v1.outbox) +
                (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE owner='Main.Space.SourceFreeze.v1'))::int AS "Value"
            """).SingleAsync());
    }
}
