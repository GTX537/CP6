using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Entity.DomainModels;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1050_strong_tag_is_bound_to_one_target_and_sealing_requires_actual_writer_coverage()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var p = await DirectoryPair(h);
        var w = p.Cut.WarehouseId;
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher { Lost = true };
        var service = Adoptions(h, source);
        var pub = Publication(p);
        var a = await service.ReceiveAsync(w, Delivery(source, pub, p.Cut.OperationId));
        var b = await service.ReceiveAsync(w, Delivery(source, pub with { PublicationVersion = "V4" }, p.Cut.OperationId));
        Assert.Equal(a.Next!.ExecutionRevision, b.Next!.ExecutionRevision);
        var c = AdoptionCommand(b);
        foreach (var tag in new[] { a.Etag, "W/" + b.Etag, b.Etag + "," + b.Etag, "*" })
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                service.CommandAsync(w, c with { Etag = tag }))).Status);
        Assert.Empty(source.Calls);
        var pending = await service.CommandAsync(w, c);
        var close = AdoptionCommand(pending, true);
        var reached = false;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_wms_adoption_v1.decisions")) return;
            await using var drift = new NpgsqlCommand("ALTER TABLE cp6_space_bin_v1.batches DISABLE TRIGGER adoption_batch",
                (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!);
            await drift.ExecuteNonQueryAsync();
            reached = true;
        };
        Assert.Equal("SPACE_ADOPTION_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.CommandAsync(w, close))).Message);
        Assert.True(reached);
        hook.Before = null;
        var after = await service.OperationAsync(w, c.OperationId);
        Assert.Equal("PREPARING", after.State);
        Assert.Null(after.Closure);
        Assert.Equal("SEALED_NO_EFFECT", (await service.CommandAsync(w, close)).State);
        await NoDirectoryEffects(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_confirm_rejects_missing_empty_foreign_and_same_shape_wrong_references()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var w = p.Cut.WarehouseId;
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        var received = await service.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId));
        var applied = await service.CommandAsync(w, AdoptionCommand(received));
        var op = applied.Command!.OperationId;
        foreach (var change in new Func<SpaceGuardResponseV1, SpaceGuardResponseV1>[]
        {
            x => x with { Decision = null },
            x => x with { Decision = x.Decision! with { Owner = "" } },
            x => x with { Decision = x.Decision! with { Version = "2" } },
            x => x with { Decision = x.Decision! with { Id = Guid.NewGuid() } },
            x => x with { Decision = x.Decision! with { Digest = null! } },
            x => x with { Outcome = x.Outcome with { Receipt = null } },
            x => x with { Outcome = x.Outcome with { Receipt = x.Outcome.Receipt! with { Owner = "WMS-MASTER-01" } } },
            x => x with { Outcome = x.Outcome with { Receipt = x.Outcome.Receipt! with { Digest = new string('1', 64) } } },
            x => x with { Outcome = x.Outcome with { ActionKey = Guid.NewGuid() } },
            x => x with { Outcome = x.Outcome with { ScopeDigest = new string('1', 64) } }
        })
        {
            source.Alter = change;
            var latest = await service.OperationAsync(w, op);
            Assert.Equal("CONFIRM_PENDING", latest.PostCommit);
            Assert.Equal(Encode(applied.Receipt), Encode(latest.Receipt));
            Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => service.CommandAsync(w, AdoptionCommand(latest)))).Status);
        }
        source.Alter = null;
        var done = await service.CommandAsync(w, AdoptionCommand(await service.OperationAsync(w, op)));
        Assert.Equal("CONFIRMED", done.PostCommit);
        Assert.Single(source.Calls.Skip(1).Distinct());
        Assert.Equal(Encode(applied.Receipt), Encode(done.Receipt));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_uncommitted_intake_excluded_before_after_release_and_rollback_in_both_connections()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var publisher = new SimulatedSpacePublisher();
        var service = Adoptions(h, publisher);
        var d = Delivery(publisher, Publication(p), p.Cut.OperationId);
        var v = await service.ReceiveAsync(p.Cut.WarehouseId, d);
        var store = new SpaceAdoptionStoreV1(h.Db);
        var existing = await store.Load(p.Cut.WarehouseId, v.Plan.CanonicalId, default);
        await using var second = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var observer = new SpaceAdoptionStoreV1(second);
        var simulated = existing with { Plan = existing.Plan with { CanonicalId = Guid.NewGuid() },
            Envelope = existing.Envelope with { Publication = existing.Envelope.Publication with { PublicationRef = "SIMULATED-NEW" } } };
        var slot = SpaceAdoptionWireV1.Slot(simulated.Envelope.Publication);
        foreach (var release in new[] { true, false })
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            await tx.CreateSavepointAsync("staging");
            await store.Receive(simulated, default);
            Assert.Null(await store.BySlot(slot, default));
            Assert.Null(await observer.BySlot(slot, default));
            if (!release) await tx.RollbackToSavepointAsync("staging");
            await tx.ReleaseSavepointAsync("staging");
            Assert.Null(await store.BySlot(slot, default));
            Assert.Null(await observer.BySlot(slot, default));
            await tx.RollbackAsync();
            Assert.Null(await observer.BySlot(slot, default));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_final_authority_and_epoch_change_rollback_and_old_execution_cannot_bypass_seal()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var p = await DirectoryPair(h);
        var w = p.Cut.WarehouseId;
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        var view = await service.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId));
        var c = AdoptionCommand(view);
        hook.Before = sql =>
        {
            if (sql.CommandText.Contains("INSERT INTO cp6_wms_adoption_v1.decisions")) source.Revoked = true;
            return Task.CompletedTask;
        };
        Assert.Equal("SPACE_ADOPTION_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.CommandAsync(w, c))).Message);
        await NoDirectoryEffects(h);
        source.Revoked = false;
        var ready = await service.OperationAsync(w, c.OperationId);
        var changed = false;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_wms_adoption_v1.decisions")) return;
            changed = true;
            await using var update = new NpgsqlCommand("""
                INSERT INTO cp6_space_bin_v1.protections(tenant_id,warehouse_id,epoch,binding,protection,expires_at)
                SELECT tenant_id,warehouse_id,epoch+1,binding,protection,expires_at FROM cp6_space_bin_v1.protections
                WHERE tenant_id=@t
                """, (NpgsqlConnection)sql.Connection!, (NpgsqlTransaction)sql.Transaction!);
            update.Parameters.AddWithValue("t", h.Tenant);
            await update.ExecuteNonQueryAsync();
        };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(w, AdoptionCommand(ready)));
        Assert.True(changed);
        hook.Before = null;
        await NoDirectoryEffects(h);
        var item = await new SpaceAdoptionStoreV1(h.Db).Load(w, ready.Plan.CanonicalId, default);
        var stored = await LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.Location, "query", false,
            (_, ct) => new MainOwnerOperationJournalV1(h.Db).ReadCommitted(SpaceBinAdoptionParticipantV1.Owner, item.ExecutionId, ct));
        var execution = JsonSerializer.Deserialize<SpaceBinExecutionV1>(stored!.Input!)!;
        var closed = await service.CommandAsync(w, AdoptionCommand(ready, true));
        Assert.Equal("SEALED_NO_EFFECT", closed.State);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => WriteDirectory(h, execution));
        await NoDirectoryEffects(h);
        Assert.Equal(closed.Closure, (await service.OperationAsync(w, c.OperationId)).Closure);
    }
}
