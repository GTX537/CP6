using System.Net;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using Npgsql;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceFrozen_ready_command_keeps_the_committed_result_and_rejects_new_content()
    {
        await using var writer = await Seed();
        await GrantSpaceDesignActions(writer, "model:edit", "model:read", "model:publish");
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        var (site, _, _, _) = await SourceOriginal(writer);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var space = SpaceDesignContext(connection, execution);
        await space.Database.MigrateAsync();
        var (draft, floor, lease) = await SeedSpaceDesignDraft(space, execution, site);
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(writer.Tenant, site));
        var actor = await Login(host, writer);
        var original = SpaceDesignBusinessInput("element", draft, floor, lease);
        Task<HttpResponseMessage> Send(SpaceDesignInput input)
        {
            var request = OperationsRequest(actor, HttpMethod.Post, input.Path, input.Body);
            request.Headers.Add("Idempotency-Key", input.Key);
            return host.Send(request);
        }

        using var first = await Send(original);
        Assert.True(first.StatusCode == HttpStatusCode.OK, await OperationsFailure(first));
        var input = await ReadyInput(writer, space, site, draft.Id);
        var binding = await Freezer(writer).FreezeAsync(input);
        Assert.Equal(input.WriteGateRevision + 1, binding.WriteGateRevision);
        var ready = await space.Versions.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
        Assert.Equal(SpaceVersionStatus.Ready, ready.Status);
        Assert.Equal(input.ContentRevision, ready.ContentRevision);
        Assert.Equal(input.ContentHash, ready.ValidatedHash);
        var model = await space.Models.AsNoTracking().SingleAsync();
        Assert.Null(model.ActiveDraftVersionId);
        Assert.Equal(draft.BasedOnVersionId, model.CurrentPublishedVersionId);
        Assert.True(await space.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_space_gate_v1.bindings') IS NOT NULL AS "Value"
            """).SingleAsync(), "没有独立的持久冻结原件。");
        var renewed = await space.EditLeases.SingleAsync();
        renewed.Reassign(writer.User, "模拟重新领取", Guid.NewGuid(), DateTime.UtcNow, TimeSpan.FromMinutes(4));
        await space.SaveChangesAsync();
        Assert.NotEqual(lease.LeaseId, renewed.LeaseId);
        var before = await SpaceDesignWriteSet(space);
        using var repeated = await Send(original with
        {
            Path = original.Path.Replace(draft.Id.ToString("D"), draft.Id.ToString("D").ToUpperInvariant())
        });
        Assert.True(repeated.StatusCode == HttpStatusCode.OK, await OperationsFailure(repeated));
        Assert.Contains("idempotentReplay\":true", await repeated.Content.ReadAsStringAsync());
        foreach (var operation in new[] { "element", "layout", "floor" })
        {
            using var next = await Send(SpaceDesignBusinessInput(operation, ready, floor, renewed));
            Assert.Equal(HttpStatusCode.Conflict, next.StatusCode);
            Assert.Contains("SOURCE_VERSION_FROZEN", await next.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, await SpaceDesignWriteSet(space));
        using var asset = await Send(SpaceDesignBusinessInput("asset", ready, floor, renewed));
        Assert.True(asset.StatusCode == HttpStatusCode.Created, await OperationsFailure(asset));
    }
    private static async Task<SpaceFreezeInputV1> ReadyInput(Harness writer, SpaceContext space, Guid site, Guid versionId)
    {
        var version = await space.Versions.SingleAsync(x => x.Id == versionId);
        version.BeginValidation();
        version.MarkReady(SpaceDesignSampleHash, "SIMULATED/rules", SpaceDesignSampleHash);
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();
        var gate = await space.Database.SqlQuery<long>($"""
            SELECT revision AS "Value" FROM cp6_space_gate_v1.heads
            WHERE tenant_id={writer.Tenant} AND version_id={versionId}
            """).SingleAsync();
        // 模拟上游给定的准确发布预留与目标摘要，实际封存、原命令和审计由产品执行。
        return new(writer.Tenant, site, version.ModelId, version.Id, version.ContentRevision, version.ContentHash!,
            version.RuleSetVersion!, version.WmsCapabilityHash!, gate, Guid.NewGuid(), Guid.NewGuid(),
            1, [Guid.NewGuid()], new string('b', 64));
    }

    private static SpaceFrozenWriteGateService Freezer(Harness writer) =>
        new(writer.Db, LocationDraftAuthority(writer));

    [CurrentPermissionPostgresFact]
    public async Task SpaceFrozen_savepoints_do_not_disclose_an_uncommitted_binding_or_keep_a_rolled_back_lock()
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:edit", "model:read", "model:publish");
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        await using var space = SpaceDesignContext(writer.Db.Database.GetConnectionString()!, execution);
        await space.Database.MigrateAsync();
        var (draft, _, _) = await SeedSpaceDesignDraft(space, execution, site);
        var input = await ReadyInput(writer, space, site, draft.Id);
        var freezer = Freezer(writer);
        var owner = LocationDraftAuthority(writer);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            owner.ExecuteAsync<SpaceFrozenBindingV1>(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
            {
                var tx = writer.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("outer_marker", ct);
                await tx.CreateSavepointAsync("inner_marker", ct);
                await freezer.FreezeOwnedAsync(access, input, ct);
                async Task Pending()
                {
                    var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                        freezer.FreezeOwnedAsync(access, input, ct));
                    Assert.Equal("CONTENT_MUTATION_UNRESOLVED", error.Message);
                    Assert.False(await space.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM cp6_space_gate_v1.bindings WHERE tenant_id={writer.Tenant}) AS "Value"
                        """).SingleAsync(ct));
                }
                await Pending();
                await tx.ReleaseSavepointAsync("inner_marker", ct);
                await Pending();
                await tx.RollbackToSavepointAsync("outer_marker", ct);
                var second = await freezer.FreezeOwnedAsync(access, input, ct);
                Assert.Equal(input.VersionId, second.VersionId);
                throw new InvalidOperationException("SIMULATED/rollback");
            }));
        Assert.NotEqual(draft.Id, (await space.Models.AsNoTracking().SingleAsync()).CurrentPublishedVersionId);
        Assert.Equal(draft.Id, (await space.Models.AsNoTracking().SingleAsync()).ActiveDraftVersionId);
        var committed = await freezer.FreezeAsync(input);
        Assert.Equal(committed, await freezer.FreezeAsync(input));
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            freezer.FreezeAsync(input with { PublicationId = Guid.NewGuid() }));
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", conflict.Message);
    }

}
