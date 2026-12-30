using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using CP6.Space.Application;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<DeliverySample> TransportSample(SealFixture f)
    {
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        await s.Owner.Issue(s.Approval, s.Fence);
        return s;
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_successor_draft_preserves_delivery_but_current_change_does_not()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var model = await f.Space.Models.SingleAsync();
        var draft = SpaceModelVersion.CreateDraft(f.H.Tenant, model.Id, 5, "封存后继草稿", f.Input.VersionId);
        f.Space.Add(draft);
        model.ReserveDraft(draft);
        await f.Space.SaveChangesAsync();
        f.Space.ChangeTracker.Clear();
        var q = await Activate(s);
        Assert.Equal("QUEUED", q.TransportState);
        Assert.Equal(draft.Id, (await f.Space.Models.AsNoTracking().SingleAsync()).ActiveDraftVersionId);
        await f.H.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_Model" SET "CurrentPublishedVersionId"={f.Input.VersionId} WHERE "Id"={model.Id}
            """);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize());
        Assert.Equal("SOURCE_DELIVERY_REVISION_STALE", error.Message);
        var blocked = await Send(s, q);
        Assert.Equal(("PAUSED", error.Message), (blocked.TransportState, blocked.ErrorCode));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_queued_read_has_recovery_revision_without_claiming_receipt()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var queued = await Activate(s);
        var read = await f.Service.DeliveryAsync(queued.DeliveryId, default);
        var body = JsonSerializer.SerializeToElement(read, JsonSerializerOptions.Web);
        Assert.Equal(queued.AttemptRevision, body.GetProperty("expectedAttemptRevision").GetInt64());
        Assert.False(body.GetProperty("originalResultAvailable").GetBoolean());
        Assert.Empty(body.GetProperty("allowedSteps").EnumerateArray());
        Assert.Equal("UNKNOWN", read.WmsAdoption);
        Assert.Equal("20270114100000_SpacePublicationTransportV1",
            (await f.Space.Database.GetAppliedMigrationsAsync()).Last());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_warehouse_control_has_distinct_reason_before_activation()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        await f.Space.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_ctrl_v3.gates(tenant_id,environment_id,warehouse,change_id,operation_id,head,state,
                block_move,block_serial,original)
            VALUES({f.H.Tenant},{s.Approval.Body.Binding.EnvironmentId},'SITE',{Guid.NewGuid()},{Guid.NewGuid()},
                {Guid.NewGuid()},'PREPARED',true,false,{new byte[] { 1 }})
            """);
        var error = await Assert.ThrowsAsync<SpaceProblemException>(() => Activate(s));
        Assert.Equal("SOURCE_DELIVERY_WAREHOUSE_BLOCKED", error.Code);
        Assert.Equal(0, await QueuedCount(f));
    }

    private static async Task<PublicationDeliveryResult> TransportCall(DeliverySample s,
        Func<PublicationDeliveryTransport, Task<PublicationDeliveryResult>> call, Func<DeliveryTicket?, SpaceTargetAdoptionService>? receiver = null)
    {
        await using var scope = s.Fixture.Provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<CP6.Core.Services.Common.ITenantContext>().CurrentTenantId = s.Fixture.H.Tenant;
        var publisher = services.GetRequiredService<SpacePublicationParticipant>();
        return await call(new(publisher, receiver ?? (ticket => ticket == null ? Adoptions(s.Fixture.H) : s.Receiver(ticket))));
    }

    private static Task<PublicationDeliveryResult> Send(DeliverySample s, PublicationDeliveryResult current) =>
        TransportCall(s, t => t.DispatchAsync(current.AttemptId, current.ExpectedAttemptRevision));

    private static Task<PublicationDeliveryResult> Query(DeliverySample s, PublicationDeliveryResult current, Guid? command = null) =>
        TransportCall(s, t => t.QueryOriginalAsync(current.AttemptId, current.ExpectedAttemptRevision, command));

    private static DeliveryTicket TransportTicket(DeliverySample s, PublicationDeliveryResult queued) =>
        new(queued.AttemptId, s.Approval.Decision, s.Fence.Generation, queued.RawSha);

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_only_one_claim_two_connections_and_duplicate_parts_query_same_bytes()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var queued = await Activate(s);
        var w = queued.ConsumerLocator.WarehouseId;
        var calls = 0;
        async Task<PublicationDeliveryResult?> Race()
        {
            try
            {
                return await TransportCall(s, t => t.DispatchAsync(queued.AttemptId, queued.AttemptRevision), ticket =>
                {
                    Interlocked.Increment(ref calls);
                    Assert.Equal(TransportTicket(s, queued), ticket);
                    return s.Receiver(ticket!);
                });
            }
            catch (OrderPriceCorrectionException error) when (error.Status == 412) { return null; }
        }
        var pair = await Task.WhenAll(Race(), Race());
        var received = Assert.Single(pair.OfType<PublicationDeliveryResult>());
        Assert.Equal(1, calls);
        Assert.Equal(("RECEIVED", "OPEN", true), (received.TransportState, received.WmsAdoption, received.OriginalResultAvailable));
        Assert.Null(received.WmsResult!.Receipt);
        Assert.Equal("QUEUED", (await f.Service.LookupDeliveryAsync(queued.TargetKey, "activate", default)).TransportState);
        var wire = PublicationDeliveryTransport.Parts(queued, 371);
        Assert.True(wire.Parts.Length > 1);
        Assert.Equal(queued.Raw, SpaceAdoptionWireV1.Decode(wire).Raw);
        Assert.Equal(queued.Raw, await f.H.Db.Database.SqlQuery<byte[]>($"""
            SELECT raw AS "Value" FROM cp6_wms_adoption_v1.deliveries WHERE operation_id={queued.ConsumerLocator.OperationId}
            """).SingleAsync());
        var warehouse = s.Receiver(TransportTicket(s, queued));
        var original = await warehouse.ReceiveAsync(w, wire);
        Assert.Equal(received.WmsResult.Plan.CanonicalId, original.Plan.CanonicalId);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => warehouse.ReceiveAsync(w,
            wire with { Parts = wire.Parts.Reverse().ToArray() }));
        Assert.Equal(0, await QueuedCount(f));
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, received));
        Assert.Equal(412, stale.Status);
        Assert.Empty(s.Owner.Protection.Calls);
        Assert.Equal("1/2/2", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_revoked_pauses_new_approval_renews_original_and_stop_cannot_pass_claim()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        await s.Owner.Update(s.Approval, s.Fence with { Revoked = true });
        var paused = await Send(s, q);
        Assert.Equal(("PAUSED", "SOURCE_DELIVERY_AUTHORIZATION_INVALID"), (paused.TransportState, paused.ErrorCode));
        Assert.Empty(paused.AllowedSteps);
        Assert.Equal(0, await QueuedCount(f));
        await s.Owner.Update(s.Approval, s.Fence);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => TransportCall(s,
            t => t.RenewAsync(q.AttemptId, paused.ExpectedAttemptRevision, s.Approval.Decision)));
        Assert.Equal("SOURCE_DELIVERY_AUTHORIZATION_INVALID", denied.Message);
        var next = DeliveryOwner.Sign(s.Approval.Body with { Generation = 5 });
        await s.Owner.Update(next, s.Fence with { Generation = 5, Decision = next.Decision });
        var renewed = await TransportCall(s, t => t.RenewAsync(q.AttemptId, paused.ExpectedAttemptRevision, next.Decision));
        Assert.Equal("QUEUED", renewed.TransportState);
        Assert.Equal(1, await QueuedCount(f));
        var received = await Send(s, renewed);
        Assert.Equal(("RECEIVED", q.IntentDigest, q.ConsumerLocator),
            (received.TransportState, received.IntentDigest, received.ConsumerLocator));
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => TransportCall(s,
            t => t.StopAsync(q.AttemptId, received.ExpectedAttemptRevision)))).Status);
        Assert.Equal("1/2/2", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_generation_change_or_missing_owner_never_sends_and_can_stop_explicitly()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var next = DeliveryOwner.Sign(s.Approval.Body with { Generation = 5 });
        await s.Owner.Update(next, s.Fence with { Generation = 5, Decision = next.Decision });
        var paused = await Send(s, q);
        Assert.Equal("PAUSED", paused.TransportState);
        var renewed = await TransportCall(s, t => t.RenewAsync(q.AttemptId, paused.ExpectedAttemptRevision, next.Decision));
        f.Source.Delivery = null;
        var missing = await Send(s, renewed);
        Assert.Equal("PAUSED", missing.TransportState);
        var stopped = await TransportCall(s, t => t.StopAsync(q.AttemptId, missing.ExpectedAttemptRevision));
        Assert.Equal("STOPPED", stopped.TransportState);
        Assert.Empty(stopped.AllowedSteps);
        Assert.Equal("STOPPED", (await f.Service.DeliveryAsync(q.DeliveryId, default)).TransportState);
        Assert.Equal(0, await QueuedCount(f));
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, stopped))).Status);
        Assert.Empty(s.Owner.Protection.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_missing_original_after_claim_is_unknown_even_after_revocation()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var unknown = await TransportCall(s, t => t.DispatchAsync(q.AttemptId, q.AttemptRevision),
            _ => throw new TimeoutException("模拟出站后无回包"));
        Assert.Equal("UNKNOWN", unknown.TransportState);
        Assert.Equal(["QUERY_ORIGINAL"], unknown.AllowedSteps);
        await s.Owner.Update(s.Approval, s.Fence with { Revoked = true });
        var missing = await Query(s, unknown);
        Assert.False(missing.OriginalResultAvailable);
        Assert.Equal(("UNKNOWN", "UNKNOWN", q.ConsumerLocator), (missing.TransportState, missing.WmsAdoption, missing.ConsumerLocator));
        Assert.Equal(["QUERY_ORIGINAL"], missing.AllowedSteps);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, missing))).Status);
        Assert.Equal("QUEUED", (await Activate(s)).TransportState);
        Assert.Equal(0, await QueuedCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_claim_rollback_retry_lost_commit_never_sends_twice()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var calls = 0;
        f.Hook.Before = async cmd =>
        {
            if (!cmd.CommandText.Contains("INSERT INTO cp6_space_publication_v1.delivery_events")) return;
            var tx = (NpgsqlTransaction)cmd.Transaction!;
            if (++calls == 4) { f.Fault.Armed = true; return; }
            var state = calls switch { 1 => "23514", 2 => "40001", _ => "40P01" };
            await using var error = new NpgsqlCommand($"DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='{state}'; END $$",
                tx.Connection, tx);
            await error.ExecuteNonQueryAsync();
        };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, q));
        Assert.Equal(1, await QueuedCount(f));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, q));
        Assert.Equal(4, calls);
        f.Hook.Before = null;
        Assert.False(f.Fault.Armed);
        var recovered = await f.Service.DeliveryAsync(q.DeliveryId, default);
        Assert.Equal("UNKNOWN", recovered.TransportState);
        Assert.Equal(q.AttemptRevision + 1, recovered.ExpectedAttemptRevision);
        Assert.Equal(0, await QueuedCount(f));
        Assert.False((await Query(s, recovered)).OriginalResultAvailable);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_delta_real_owner_receipt_confirmation_and_late_unavailable_are_separate()
    {
        await using var f = await PrepareSeal(advanceLegacy: true, memberCount: 2, delta: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var wire = PublicationDeliveryTransport.Parts(q, 321);
        var p = SpaceAdoptionWireV1.Decode(wire).Envelope.Publication;
        Assert.Equal("DELTA", p.Kind);
        Assert.Equal(2, p.Members.Length);
        Assert.Equal("7", Assert.Single(p.Items).Revision);
        var w = q.ConsumerLocator.WarehouseId;
        var warehouse = s.Receiver(TransportTicket(s, q));
        var received = await Send(s, q);
        var view = await warehouse.PrecheckAsync(w, received.WmsResult!.Plan.CanonicalId);
        Assert.Equal("OPEN", received.WmsAdoption);
        Assert.Equal(["CHECK", "UPDATE"], view.Plan.Members.Select(m => m.Change).Order().ToArray());
        var adopt = AdoptionCommand(view);
        s.Owner.Protection.Lost = true;
        Assert.Equal("PREPARING", (await warehouse.CommandAsync(w, adopt)).State);
        var pending = await Query(s, received, adopt.OperationId);
        Assert.Equal("PREPARING", pending.WmsAdoption);
        s.Owner.Protection.Lost = false;
        var follow = AdoptionCommand(await warehouse.PrecheckAsync(w, view.Plan.CanonicalId));
        var actual = await warehouse.CommandAsync(w, follow);
        Assert.Equal("APPLIED", actual.State);
        // 断开采用应答，重新创建服务按原运输号、Canonical 和实际命令号查回。
        var bad = await Query(s, pending, Guid.NewGuid());
        Assert.False(bad.OriginalResultAvailable);
        Assert.NotEqual("APPLIED", bad.WmsAdoption);
        var observed = await Query(s, bad, follow.OperationId);
        Assert.Equal(("RECEIVED", "APPLIED", "CONFIRM_PENDING"),
            (observed.TransportState, observed.WmsAdoption, observed.WmsResult!.PostCommit));
        Assert.Equal(Journal.Encode(actual.Receipt), Journal.Encode(observed.WmsResult.Receipt));
        Assert.Equal(2, actual.Receipt!.WriteSet.Length);
        Assert.All(actual.Receipt.WriteSet, x => Assert.Equal("REUSED_EXISTING", x.Effect));
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, observed))).Status);
        var confirm = AdoptionCommand(actual);
        Assert.Equal("CONFIRMED", (await warehouse.CommandAsync(w, confirm)).PostCommit);
        var final = await Query(s, observed, confirm.OperationId);
        Assert.Equal("CONFIRMED", final.WmsResult!.PostCommit);
        Assert.Empty(final.AllowedSteps);
        Assert.Equal(q.ConsumerLocator, final.ConsumerLocator);
        Assert.Equal("QUEUED", (await f.Service.LookupDeliveryAsync(q.TargetKey, q.OperationKey, default)).TransportState);
        var current = await f.Service.DeliveryAsync(q.DeliveryId, default);
        Assert.Equal(confirm.OperationId, final.CommandRef!.OperationId);
        Assert.Equal(Journal.Digest(Journal.Encode(confirm)), final.CommandRef.Digest);
        Assert.Equal(Journal.Encode(final.WmsResult), Journal.Encode(current.WmsResult));
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Query(s, pending))).Status);
        Assert.Equal(1, await f.H.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_bin_v1.batches WHERE execution_id={actual.Receipt.ExecutionId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_claimed_receipt_gap_recovery_and_each_write_field_requires_native_evidence()
    {
        await using var f = await PrepareSeal(advanceLegacy: true, memberCount: 2);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var writes = 0;
        f.Hook.Before = cmd =>
        {
            if (cmd.CommandText.Contains("INSERT INTO cp6_space_publication_v1.delivery_events") && ++writes == 2)
                throw new IOException("模拟已接收而源观察回滚");
            return Task.CompletedTask;
        };
        var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, q));
        Assert.IsType<IOException>(lost.GetBaseException());
        f.Hook.Before = null;
        Assert.Equal(2, writes);
        var claimed = await f.Service.DeliveryAsync(q.DeliveryId, default);
        Assert.Equal("UNKNOWN", claimed.TransportState);
        var received = await Query(s, claimed);
        Assert.Equal("RECEIVED", received.TransportState);
        var w = q.ConsumerLocator.WarehouseId;
        var warehouse = s.Receiver(TransportTicket(s, q));
        var adopt = AdoptionCommand(await warehouse.PrecheckAsync(w, received.WmsResult!.Plan.CanonicalId));
        var actual = await warehouse.CommandAsync(w, adopt);
        var receipt = actual.Receipt!;
        Assert.Equal(2, receipt.WriteSet.Length);
        var first = receipt.WriteSet[0];
        var second = receipt.WriteSet[1];
        var digest = new string('e', 64);
        var r = receipt.Reference;
        var db = f.H.Db.Database;
        await db.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_wms_adoption_v1.decisions RENAME TO originals;
            CREATE TABLE public.test_adoption_fault(id uuid PRIMARY KEY, body bytea);
            CREATE VIEW cp6_wms_adoption_v1.decisions AS
              SELECT o.tenant_id,o.canonical_id,o.execution_id,o.target_id,o.receipt_id,o.predecessor,o.state,
                coalesce(f.body,o.body) AS body,encode(sha256(coalesce(f.body,o.body)),'hex') AS digest,
                o.recorded_xact,o.sequence FROM cp6_wms_adoption_v1.originals o
              LEFT JOIN public.test_adoption_fault f ON f.id=o.canonical_id
            """);
        async Task Reject(SpaceAdoptionReceiptV1 changed)
        {
            var forged = Journal.Encode(new SpaceAdoptionDecisionV1(changed, null));
            await db.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.test_adoption_fault VALUES({receipt.CanonicalId},{forged})
                ON CONFLICT(id) DO UPDATE SET body=excluded.body
                """);
            received = await Query(s, received, adopt.OperationId);
            Assert.False(received.OriginalResultAvailable);
            Assert.Equal("RECEIVED", received.TransportState);
            Assert.NotEqual("APPLIED", received.WmsAdoption);
            Assert.Equal(["QUERY_ORIGINAL"], received.AllowedSteps);
        }
        foreach (var invalid in new[] { r with { Owner = "" }, r with { Owner = "SPACE-PUB-01" }, r with { Id = Guid.Empty },
            r with { Id = Guid.NewGuid() }, r with { Version = null! }, r with { Version = "2" },
            r with { Digest = null! }, r with { Digest = digest }, null! })
            await Reject(receipt with { Reference = invalid });
        await Reject(receipt with { CanonicalId = Guid.NewGuid() });
        await Reject(receipt with { ExecutionId = Guid.NewGuid() });
        await Reject(receipt with { SemanticDigest = digest });
        await Reject(receipt with { WriteSetDigest = digest });
        foreach (var bad in new[] { second with { SourceId = first.SourceId }, second with { LocationId = first.LocationId },
            second with { OperationId = Guid.NewGuid() }, second with { Action = "CHECK" }, second with { Effect = "" },
            second with { LocationEtag = first.LocationEtag + "x" }, second with { BinDigest = digest },
            second with { NativeDigest = digest }, null! })
        {
            SpaceAdoptionWriteV1[] set = [first, bad];
            await Reject(receipt with { WriteSet = set, WriteSetDigest = Journal.Digest(Journal.Encode(set)) });
        }
        foreach (var set in new SpaceAdoptionWriteV1[][] { [first], [first, first], [second, first] })
            await Reject(receipt with { WriteSet = set, WriteSetDigest = Journal.Digest(Journal.Encode(set)) });
        await db.ExecuteSqlRawAsync("UPDATE public.test_adoption_fault SET body=null");
        var applied = await Query(s, received, adopt.OperationId);
        Assert.Equal("APPLIED", applied.WmsAdoption);
        var late = await Query(s, applied, Guid.NewGuid());
        Assert.Equal("APPLIED", late.WmsAdoption);
        Assert.Equal(Journal.Encode(receipt), Journal.Encode(late.WmsResult!.Receipt));
        await db.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.delivery_events RENAME TO archive_events;
            CREATE VIEW cp6_space_publication_v1.delivery_events AS
              SELECT * FROM cp6_space_publication_v1.archive_events WHERE false
            """);
        await MissingDeliveryOriginal(() => f.Service.DeliveryAsync(q.DeliveryId, default));
        Assert.Equal("QUEUED", (await Activate(s)).TransportState);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_sealed_no_effect_is_independent_of_release_and_never_applied()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var received = await Send(s, q);
        var w = q.ConsumerLocator.WarehouseId;
        var warehouse = s.Receiver(TransportTicket(s, q));
        var abandon = AdoptionCommand(await warehouse.PrecheckAsync(w, received.WmsResult!.Plan.CanonicalId), abandon: true);
        var closed = await warehouse.CommandAsync(w, abandon);
        Assert.Equal("SEALED_NO_EFFECT", closed.State);
        var pending = await Query(s, received, abandon.OperationId);
        Assert.Equal(("SEALED_NO_EFFECT", "RELEASE_PENDING"), (pending.WmsAdoption, pending.WmsResult!.PostCommit));
        Assert.Equal(closed.Closure, pending.WmsResult.Closure);
        Assert.Null(pending.WmsResult.Receipt);
        var release = AdoptionCommand(closed);
        await warehouse.CommandAsync(w, release);
        var done = await Query(s, pending, release.OperationId);
        Assert.Equal("RELEASED", done.WmsResult!.PostCommit);
        Assert.Empty(done.AllowedSteps);
        Assert.Equal(2, (await f.H.Db.WmsBins.AsNoTracking().SingleAsync()).Version);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_member_claim_query_revocation_and_no_direct_grants()
    {
        var member = "wp1309d_" + Guid.NewGuid().ToString("N");
        await using var f = await PrepareSeal(advanceLegacy: true, member: member);
        var s = await TransportSample(f);
        await GrantDeliveryAuthority(f, member);
        var q = await Activate(s);
        var db = f.H.Db.Database;
        var raced = false;
        s.Owner.AfterHold = async () =>
        {
            if (raced) return;
            raced = true;
            await using var other = await f.Space.Database.BeginTransactionAsync();
            await f.Space.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='250ms'");
            Assert.Equal("55P03", (await Assert.ThrowsAsync<PostgresException>(() =>
                s.Owner.Update(s.Approval, s.Fence with { Revoked = true }))).SqlState);
            await other.RollbackAsync();
        };
        var observed = await Send(s, q);
        Assert.True(raced);
        s.Owner.AfterHold = null;
        Assert.Equal("RECEIVED", observed.TransportState);
        var again = await Query(s, observed);
        Assert.Equal("OPEN", again.WmsAdoption);
        Assert.Equal("OPEN", (await f.Service.DeliveryAsync(q.DeliveryId, default)).WmsAdoption);
        Assert.True(await db.SqlQuery<bool>($"""
            SELECT has_table_privilege({member},'cp6_space_publication_v1.delivery_events','SELECT')
              AND has_column_privilege({member},'cp6_space_publication_v1.delivery_events','body','INSERT')
              AND NOT has_column_privilege({member},'cp6_space_publication_v1.delivery_events','recorded_xact','INSERT')
              AND NOT EXISTS(SELECT FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.oid='cp6_space_publication_v1.delivery_events'::regclass AND a.grantee IN (0,to_regrole({member})))
              AND NOT EXISTS(SELECT FROM pg_attribute b,LATERAL aclexplode(b.attacl) a
                WHERE b.attrelid='cp6_space_publication_v1.delivery_events'::regclass AND a.grantee IN (0,to_regrole({member})))
              AS "Value"
            """).SingleAsync());
        using var quoting = new NpgsqlCommandBuilder();
        var revoke = $"REVOKE {quoting.QuoteIdentifier(member + "_group")} FROM {quoting.QuoteIdentifier(member)}";
        await db.ExecuteSqlRawAsync(revoke);
        Assert.False(await db.SqlQuery<bool>($"""
            SELECT has_table_privilege({member},'cp6_space_publication_v1.delivery_events','SELECT')
              OR has_any_column_privilege({member},'cp6_space_publication_v1.delivery_events','INSERT') AS "Value"
            """).SingleAsync());
        await Assert.ThrowsAsync<SpaceProblemException>(() => f.Service.DeliveryAsync(q.DeliveryId, default));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Query(s, again));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_savepoint_rollback_removes_claim_and_no_uncommitted_delivery_is_visible()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var reads = 0;
        f.Hook.Before = async cmd =>
        {
            var tx = (NpgsqlTransaction)cmd.Transaction!;
            if (cmd.CommandText.Contains("INSERT INTO cp6_space_publication_v1.delivery_events"))
                await tx.SaveAsync("before_event");
            if (!cmd.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations")) return;
            async Task Check()
            {
                await using var read = new NpgsqlCommand("""
                    SELECT count(*) FROM cp6_space_publication_v1.delivery_events
                    WHERE recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
                    """, tx.Connection, tx);
                Assert.Equal(0L, await read.ExecuteScalarAsync());
                Assert.Equal(1, await QueuedCount(f));
                ++reads;
            }
            await tx.SaveAsync("in_progress");
            await Check();
            await tx.ReleaseAsync("in_progress");
            await Check();
            await tx.RollbackAsync("before_event");
            await Check();
        };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, q));
        f.Hook.Before = null;
        Assert.Equal(3, reads);
        Assert.Equal("QUEUED", (await f.Service.DeliveryAsync(q.DeliveryId, default)).TransportState);
        Assert.Equal("RECEIVED", (await Send(s, q)).TransportState);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_expiry_on_last_lock_leaves_no_early_send()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var until = DateTimeOffset.UtcNow.AddSeconds(5);
        await s.Owner.Update(s.Approval, s.Fence with { ExpiresAt = until });
        var q = await Activate(s);
        var holds = 0;
        s.Owner.AfterHold = async () =>
        {
            if (++holds != 2) return;
            var delay = until - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay + TimeSpan.FromMilliseconds(80));
        };
        var ex = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, q));
        Assert.Equal("SOURCE_DELIVERY_AUTHORIZATION_INVALID", ex.Message);
        Assert.Equal(2, holds);
        Assert.Equal(1, await QueuedCount(f));
        s.Owner.AfterHold = null;
        Assert.Equal("PAUSED", (await Send(s, q)).TransportState);
        Assert.Empty(s.Owner.Protection.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_late_open_cannot_replace_applied_and_scope_loss_cannot_read_receipt()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var received = await Send(s, q);
        var w = q.ConsumerLocator.WarehouseId;
        var warehouse = s.Receiver(TransportTicket(s, q));
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = Task.Run(() => TransportCall(s, t => t.QueryOriginalAsync(q.AttemptId, received.ExpectedAttemptRevision),
            ticket =>
            {
                paused.TrySetResult();
                resume.Task.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
                throw new TimeoutException("迟到的未明应答");
            }));
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
        try
        {
            var command = AdoptionCommand(await warehouse.PrecheckAsync(w, received.WmsResult!.Plan.CanonicalId));
            await warehouse.CommandAsync(w, command);
            var applied = await Query(s, received);
            Assert.Equal("APPLIED", applied.WmsAdoption);
            Assert.Equal(command.OperationId, applied.CommandRef!.OperationId);
        }
        finally { resume.TrySetResult(); }
        Assert.Equal("APPLIED", (await late).WmsAdoption);
        Assert.Equal("APPLIED", (await f.Service.DeliveryAsync(q.DeliveryId, default)).WmsAdoption);
        await f.H.Db.WmsRoleScopes.Where(x => x.RoleId == 72).ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, "ONE"));
        foreach (var key in new[] { q.DeliveryId, Guid.NewGuid() })
            Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
                f.Service.DeliveryAsync(key, default))).StatusCode);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B3_large_target_measures_real_claim_collect_receive_and_readback()
    {
        const int count = 128;
        await using var f = await PrepareSeal(advanceLegacy: true, memberCount: count);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan held = default;
        var read = await TransportCall(s, t => t.DispatchAsync(q.AttemptId, q.AttemptRevision), ticket =>
        {
            held = clock.Elapsed;
            return s.Receiver(ticket!);
        });
        var end = clock.Elapsed;
        Assert.Equal("RECEIVED", read.TransportState);
        Assert.Equal(count, read.WmsResult!.Plan.Members.Length);
        Assert.Equal(count, await f.H.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_space_publication_v1.source_refs
            """).SingleAsync());
        output.WriteLine($"完整成员 {count} 项，原件 {q.ByteLength} 字节，含逐行采集的认领至锁释放上界 {held.TotalMilliseconds:F2} 毫秒，含接收和查回 {end.TotalMilliseconds:F2} 毫秒");
    }
}
