using System.Data.Common;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using EI = CP6.Core.Services.Wms.ExecutionIntentStoreV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 仅代替外部冻结发布、交付批准和持久保护端。采用、授权和数据库原件均由实际 Owner 执行。
    private sealed class SimulatedSpacePublisher : ISpaceAdoptionSourceV1
    {
        public Guid? SandboxId { get; } = Guid.NewGuid();
        internal readonly Dictionary<string, SpacePublicationV1> Approved = [];
        internal readonly Dictionary<Guid, EI.OwnerOutcome> Guards = [];
        private readonly Dictionary<Guid, SpaceGuardResponseV1> sent = [];
        internal Func<SpaceGuardResponseV1, SpaceGuardResponseV1>? Alter;
        internal readonly HashSet<Guid> Closed = [];
        internal bool Lost, Invalid, Revoked;
        internal Func<Task>? BeforeReply;
        internal readonly List<Guid> Calls = [];
        public Task<SpacePublicationAuthorityV1?> CurrentOwnedAsync(OperationsAccessV1 access,
            Guid tenant, Guid actor, string digest, CancellationToken ct)
        {
            if (Revoked || actor != access.ActorId || !Approved.TryGetValue(digest, out var p) || p.TenantId != tenant)
                return Task.FromResult<SpacePublicationAuthorityV1?>(null);
            return Task.FromResult<SpacePublicationAuthorityV1?>(new(p.TenantId, actor, "WMS-MASTER-01",
                p.Site, p.Definition, p.Approval, p.Partition, digest, DateTimeOffset.UtcNow.AddHours(2)));
        }
        public Task<bool> GuardCurrentOwnedAsync(OperationsAccessV1 access, Guid tenant, Guid executionId,
            string candidateDigest, string scopeDigest, EngineeringSourceRefV1 guard, CancellationToken ct)
            => Task.FromResult(!Revoked && Approved.Values.Any(x => x.TenantId == tenant)
                && Guards.Values.Any(g => !Closed.Contains(g.PrepareRequestKey) && g.ExecutionIntentId == executionId
                    && g.CandidateDigest == candidateDigest && g.ScopeDigest == scopeDigest
                    && g.Receipt == new EI.Evidence(guard.Owner, guard.Id, guard.Version, guard.Digest)));

        public Task<bool> MatchesOutcomeOwnedAsync(OperationsAccessV1 access, SpaceGuardRequestV1 request,
            SpaceGuardResponseV1 response, CancellationToken ct) =>
            Task.FromResult(sent.TryGetValue(request.Action.Id, out var original) && original == response);

        public async Task<SpaceGuardResponseV1?> DispatchAsync(SpaceGuardRequestV1 r, CancellationToken ct)
        {
            var a = r.Action;
            var b = r.Binding;
            var p = b.Prepare;
            var id = p.RequestKey;
            Calls.Add(a.Id);
            if (BeforeReply != null) await BeforeReply();
            var kind = a.Kind;
            if (Closed.Contains(id) && kind == "PREPARE") return null;
            var previous = Guards.GetValueOrDefault(id);
            var state = kind == "PREPARE" ? "PROTECTED" : kind == "CONFIRM_COMMITTED"
                ? "CONFIRMED_TRANSITIONED" : previous == null ? "CLOSED_NO_EFFECT" : "RELEASED";
            var outcome = new EI.OwnerOutcome(a.Id, Digest(Encoding.UTF8.GetBytes(a.Payload)), p.Target.Owner,
                id, b.PrepareDigest, p.ExecutionIntentId, p.Target.ScopeDigest, p.CandidateDigest, state,
                "COMPLETE", id.ToString("D"), "1", "1", new(p.Target.Owner, a.Id, "1", Digest(Encode(new { id, kind }))), 0);
            if (kind == "PREPARE") Guards.TryAdd(id, outcome);
            if (kind == "RELEASE_SEALED") Closed.Add(id);
            sent.TryAdd(a.Id, new(outcome, r.Decision, DateTimeOffset.UtcNow.AddHours(1)));
            if (Lost) return null;
            var result = sent[a.Id];
            if (Invalid) return result with { Outcome = outcome with { Receipt = outcome.Receipt! with { Owner = "WMS-MASTER-01" } } };
            return Alter?.Invoke(result) ?? result;
        }
    }

    private static SpaceTargetAdoptionService Adoptions(Harness h, SimulatedSpacePublisher? source = null) =>
        new(h.Db, LocationDraftAuthority(h), SpaceTargets(h), LocationDrafts(h), ScopeFence(h), source);

    private static async Task AdoptionPermissions(Harness h)
    {
        await RegisterScope(h);
        foreach (var action in new[] { "space-receive", "space-adopt", "space-resume", "space-finalize", "space-abandon" })
            await EngineeringAction(h, "wms-warehouse", action);
    }

    private static SpacePublicationV1 Publication(SpaceBinExecutionV1 p)
    {
        var members = p.Cut.Members.Select(m => m.SourceLocationId).Order().ToArray();
        return new("1", p.TenantId, "SIMULATED", p.PublicationNamespace, p.Site, p.PublicationId, "PUB-" + p.PublicationId,
            "V3", "3", "LAYOUT-3", "INITIAL", null, p.Cut.Definition, p.Protection, null, members, ["RUNTIME-A"],
            "FULL_SNAPSHOT", p.Lines.Select(x => new SpaceManifestItemV1(x.Next.Id, "UPSERT",
                x.Next.Version.ToString(), x.Next.LocationCode, x.Next.PathJson, x.Next.AttrsJson)).ToArray(),
            new string('1', 64), new string('2', 64), new string('3', 64));
    }

    private static SpaceDeliveryV1 Delivery(SimulatedSpacePublisher source, SpacePublicationV1 p, Guid check)
    {
        var original = SpaceAdoptionWireV1.Source(p);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(original, JsonSerializerOptions.Web);
        var digest = Digest(bytes);
        source.Approved[digest] = p;
        var half = bytes.Length / 2;
        return new(Guid.NewGuid(), check, "SIMULATED", digest, [new(1, 2, bytes[..half]), new(2, 2, bytes[half..])]);
    }

    private static SpaceAdoptionCommandV1 AdoptionCommand(SpaceAdoptionViewV1 view, bool abandon = false) =>
        new(Guid.NewGuid(), view.Plan.CanonicalId, view.Plan.SemanticDigest,
            abandon ? view.Abandon! : view.Next!, view.Etag);

    [CurrentPermissionPostgresFact]
    public async Task WP1050_pair_one_commit_lost_acknowledgement_and_confirmation_only_resume()
    {
        var hook = new StartWriteHook();
        var fault = new CommitFault();
        await using var h = await Seed(hook, fault);
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        var w = p.Cut.WarehouseId;
        var delivery = Delivery(source, Publication(p), p.Cut.OperationId);
        var received = await service.ReceiveAsync(w, delivery);
        Assert.Equal(("RECEIVED", "OPEN"), (received.Transport, received.State));
        await NoDirectoryEffects(h);
        var preview = await service.PrecheckAsync(w, received.Plan.CanonicalId);
        Assert.Equal("READY", preview.Check);
        var command = AdoptionCommand(preview);
        var attempts = 0;
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_wms_adoption_v1.decisions")) return;
            Assert.False(await observer.WmsBins.AnyAsync());
            Assert.False(await observer.Locations.IgnoreQueryFilters().AnyAsync(x => x.TenantId == h.Tenant));
            if (++attempts == 1)
            {
                await using var abort = new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                    (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!);
                await abort.ExecuteNonQueryAsync();
            }
            fault.Armed = true;
        };
        var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(w, command));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", lost.Message);
        hook.Before = null;
        Assert.Equal(2, attempts);
        var applied = await service.OperationAsync(w, command.OperationId);
        Assert.Equal(("APPLIED", "CONFIRM_PENDING"), (applied.State, applied.PostCommit));
        Assert.Equal(2, applied.Receipt!.WriteSet.Length);
        Assert.Equal(command, applied.Command);
        Assert.Equal(Encode(applied), Encode(await service.CommandAsync(w, command)));
        Assert.Equal(Encode(applied.Receipt), Encode((await service.ReceiveAsync(w, delivery)).Receipt));
        Assert.Equal(2, await observer.WmsBins.CountAsync(b => !b.IsActive));
        var child = await observer.Locations.IgnoreQueryFilters().SingleAsync(l => l.Id == p.Cut.Members[1].OperationalLocationId);
        Assert.Equal("SIMULATED-PARENT", child.ParentLocationCd);
        Assert.True(child.IsBlocked && child.IsInitializationQuarantined && !child.IsPickable);
        var resume = AdoptionCommand(applied);
        source.Lost = true;
        var pending = await service.CommandAsync(w, resume);
        Assert.Equal("CONFIRM_PENDING", pending.PostCommit);
        source.Lost = false;
        Assert.Equal("RECOVERY_VERSION_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.CommandAsync(w, resume with { OperationId = Guid.NewGuid() }))).Message);
        var confirmed = await service.CommandAsync(w, AdoptionCommand(pending));
        Assert.Equal("CONFIRMED", confirmed.PostCommit);
        Assert.Equal(Encode(applied.Receipt), Encode(confirmed.Receipt));
        Assert.Equal(source.Calls[1], source.Calls[2]);
        Assert.Single(source.Guards);
        Assert.Equal(1, await observer.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_wms_adoption_v1.decisions WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_second_member_and_receipt_failures_rollback_all_effects_before_original_step_continues()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        var w = p.Cut.WarehouseId;
        var view = await service.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId));
        var command = AdoptionCommand(view);
        var entered = 0;
        hook.Before = sql =>
        {
            if (sql.CommandText.Contains("INSERT INTO cp6_location_draft_v1.locations") && ++entered == 2)
                throw new OrderPriceCorrectionException("SIMULATED_SECOND", 409);
            return Task.CompletedTask;
        };
        Assert.Equal("SIMULATED_SECOND", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.CommandAsync(w, command))).Message);
        Assert.Equal(2, entered);
        await NoDirectoryEffects(h);
        var ready = await service.OperationAsync(w, command.OperationId);
        Assert.Equal("READY", ready.State);
        hook.Before = sql => sql.CommandText.Contains("INSERT INTO cp6_wms_adoption_v1.decisions")
            ? throw new OrderPriceCorrectionException("SIMULATED_RECEIPT", 409) : Task.CompletedTask;
        Assert.Equal("SIMULATED_RECEIPT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.CommandAsync(w, AdoptionCommand(ready)))).Message);
        await NoDirectoryEffects(h);
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_wms_adoption_v1.mappings WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        hook.Before = null;
        Assert.Equal("APPLIED", (await service.CommandAsync(w, AdoptionCommand(ready))).State);
        Assert.Single(source.Calls);
    }
}
