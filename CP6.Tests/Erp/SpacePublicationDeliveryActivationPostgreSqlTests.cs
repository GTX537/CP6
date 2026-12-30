using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using CP6.Space.Application;
using CP6.Space.Domain;
using CP6.WebApi.Controllers.Space;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static PublicationDeliveryRequest ActivationBody(DeliverySample s) =>
        new(s.Held.TargetId, s.Approval.Body.Binding.PublicationDigest, "context-a", "整份交付", "wms-v1");

    private static Task<PublicationDeliveryResult> Activate(DeliverySample s, string key = "activate") =>
        s.Fixture.Service.PrepareDeliveryAsync(s.Held.PublicationId, key, ActivationBody(s), default);

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_group_member_queues_once_and_loses_read_write_after_revoke()
    {
        var member = "wp1309c_" + Guid.NewGuid().ToString("N");
        await using var f = await PrepareSeal(member: member, advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        await s.Owner.Issue(s.Approval, s.Fence);
        await GrantDeliveryAuthority(f, member);
        var result = await Activate(s);
        Assert.Equal("QUEUED", result.TransportState);
        Assert.Equal("QUEUED", (await f.Service.DeliveryAsync(result.DeliveryId, default)).TransportState);
        var db = f.H.Db.Database;
        Assert.True(await db.SqlQuery<bool>($"""
            SELECT has_table_privilege({member},'cp6_space_publication_v1.delivery_queue','SELECT')
                AND NOT has_table_privilege({member},'cp6_space_publication_v1.delivery_activations','UPDATE')
                AND NOT has_column_privilege({member},'cp6_space_publication_v1.delivery_activations','recorded_xact','INSERT')
                AND NOT has_column_privilege({member},'cp6_space_publication_v1.delivery_observations','recorded_xact','INSERT')
                AS "Value"
            """).SingleAsync());
        using var quoting = new NpgsqlCommandBuilder();
        var revoke = $"REVOKE {quoting.QuoteIdentifier(member + "_group")} FROM {quoting.QuoteIdentifier(member)}";
        await db.ExecuteSqlRawAsync(revoke);
        Assert.False(await db.SqlQuery<bool>($"""
            SELECT has_table_privilege({member},'cp6_space_publication_v1.delivery_queue','SELECT')
              OR has_any_column_privilege({member},'cp6_space_publication_v1.delivery_observations','INSERT')
              OR has_any_column_privilege({member},'cp6_space_publication_v1.delivery_activations','INSERT') AS "Value"
            """).SingleAsync());
        await Assert.ThrowsAsync<SpaceProblemException>(() => f.Service.DeliveryAsync(result.DeliveryId, default));
        await Assert.ThrowsAsync<SpaceProblemException>(() => Activate(s, "after-revoke"));
        Assert.Equal("1/2/2", await DeliveryCounts(f));
    }

    private static Task<int> QueuedCount(SealFixture f) => f.H.Db.Database.SqlQueryRaw<int>("""
        SELECT count(*)::int AS "Value" FROM cp6_space_publication_v1.delivery_queue
        """).SingleAsync();

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_forward_only_preserves_old_slot_and_rejects_late_activation()
    {
        await using var f = await PrepareSeal(beforeDelivery: true);
        var seal = (await f.Submit()).Result;
        var db = f.Space.Database;
        await db.GetService<IMigrator>().MigrateAsync("20270110110000_SpacePublicationDeliveryV1");
        var attempt = Guid.NewGuid();
        // 模拟旧安装已写好的等待原件。当前服务不能在缺末项的库上运行。
        await db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.deliveries(tenant_id,publication_id,target_id,delivery_id,
                consumer_operation_id,warehouse_id,precheck_id,consumer_alias,raw,raw_sha,content_digest,semantic_digest,intent_digest)
            SELECT o.tenant_id,o.publication_id,o.target_id,o.delivery_id,gen_random_uuid(),
                {f.Input.TargetDefinitionRef.WarehouseId},{f.Input.TargetDefinitionRef.PrecheckId!.Value},
                {seal.PublicationRef},t.raw,t.raw_sha,t.raw_sha,t.raw_sha,t.raw_sha
            FROM cp6_space_publication_v1.outbox o JOIN cp6_space_publication_v1.targets t
                USING(tenant_id,publication_id,target_id);
            INSERT INTO cp6_space_publication_v1.delivery_attempts(tenant_id,publication_id,target_id,delivery_id,
                operation_key,attempt_id,attempt_revision,actor_id,request,request_digest)
            SELECT tenant_id,publication_id,target_id,delivery_id,'legacy',{attempt},1,{f.H.User},raw,raw_sha
                FROM cp6_space_publication_v1.deliveries
            """);
        Task<string[]> Hashes() => db.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(row_data::text,'UTF8')),'hex') AS "Value" FROM (
                SELECT to_jsonb(o) AS row_data FROM cp6_space_publication_v1.outbox o
                UNION ALL SELECT to_jsonb(d) FROM cp6_space_publication_v1.deliveries d
                UNION ALL SELECT to_jsonb(a) FROM cp6_space_publication_v1.delivery_attempts a
            ) originals ORDER BY 1
            """).ToArrayAsync();
        var before = await Hashes();
        Assert.Equal(3, before.Length);
        await db.MigrateAsync();
        Assert.Equal("20270114100000_SpacePublicationTransportV1", (await db.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(before, await Hashes());
        Assert.Equal(0, await QueuedCount(f));
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.delivery_activations(tenant_id,delivery_id,attempt_id,attempt_revision,
                authorization_bytes,authorization_sha)
            SELECT tenant_id,delivery_id,{attempt},1,raw,raw_sha FROM cp6_space_publication_v1.deliveries
            """))).SqlState);
        Assert.Equal(0, await QueuedCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_approval_rollback_and_last_wait_expiry_leave_only_original()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        await s.Owner.Issue(s.Approval, s.Fence with { ExpiresAt = deadline });
        var calls = 0;
        s.Owner.AfterHold = async () =>
        {
            if (++calls != 2) return;
            var delay = deadline - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay + TimeSpan.FromMilliseconds(50));
        };
        var invalid = await Assert.ThrowsAsync<SpaceProblemException>(() => Activate(s));
        Assert.Equal((409, "SOURCE_DELIVERY_AUTHORIZATION_INVALID", "reauthorize"),
            (invalid.StatusCode, invalid.Code, invalid.RecoveryAction));
        Assert.Equal(2, calls);
        Assert.Equal(0, await QueuedCount(f));
        Assert.Equal("1/1/1", await DeliveryCounts(f));
        await s.Owner.Update(s.Approval, s.Fence);
        s.Owner.AfterHold = null;
        var probes = 0;
        f.Hook.Before = async cmd =>
        {
            var tx = (NpgsqlTransaction)cmd.Transaction!;
            if (cmd.CommandText.Contains("INSERT INTO cp6_space_publication_v1.delivery_attempts"))
                await tx.SaveAsync("before_attempt");
            if (!cmd.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations")) return;
            async Task Invisible()
            {
                await using var read = new NpgsqlCommand(
                    "SELECT count(*) FROM cp6_space_publication_v1.delivery_queue", tx.Connection, tx);
                Assert.Equal(0L, await read.ExecuteScalarAsync());
                Assert.Equal(0, await QueuedCount(f));
                ++probes;
            }
            await tx.SaveAsync("after_observation");
            await Invisible();
            await tx.ReleaseAsync("after_observation");
            await Invisible();
            await tx.RollbackAsync("before_attempt");
            await Invisible();
        };
        await MissingDeliveryOriginal(() => Activate(s));
        Assert.Equal(3, probes);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
        Assert.Equal(0, await QueuedCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_missing_observation_never_falls_back_to_hold()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        await s.Owner.Issue(s.Approval, s.Fence);
        var result = await Activate(s);
        Assert.Equal("QUEUED", result.TransportState);
        await f.H.Db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.delivery_observations RENAME TO archive_observations;
            CREATE VIEW cp6_space_publication_v1.delivery_observations AS
                SELECT * FROM cp6_space_publication_v1.archive_observations WHERE false
            """);
        await MissingDeliveryOriginal(() => Activate(s));
        await MissingDeliveryOriginal(() => Activate(s, "third"));
        await MissingDeliveryOriginal(() => f.Service.DeliveryAsync(result.DeliveryId, default));
        await MissingDeliveryOriginal(() => f.Service.LookupDeliveryAsync(result.TargetKey, "third", default));
        Assert.Equal("1/2/2", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_owner_row_written_in_savepoint_cannot_borrow_old_transaction_numbers()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        await s.Owner.Issue(s.Approval, s.Fence with { Revoked = true });
        var db = f.H.Db.Database;
        await LocationDraftAuthority(f.H).ExecuteAsync(CP6.Core.Services.Integration.OperationsOwnerV1.PhysicalSite,
            "query", true, async (access, ct) =>
            {
                var tx = db.CurrentTransaction!;
                await tx.CreateSavepointAsync("before_change", ct);
                await tx.CreateSavepointAsync("local_fence", ct);
                // 只换围栏内容，故意保留更早的两个已提交事务号。
                await db.ExecuteSqlInterpolatedAsync($"""
                    UPDATE public.test_delivery_owner SET fence={Journal.Encode(s.Fence)}
                    """, ct);
                Task Denied() => Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    s.Publisher.HoldDeliveryOwnedAsync(access, s.Held.AttemptId, s.Owner, ct));
                await Denied();
                await tx.ReleaseSavepointAsync("local_fence", ct);
                await Denied();
                await tx.RollbackToSavepointAsync("before_change", ct);
                await Denied();
                return true;
            }, default);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    private sealed record ScaleSample(PublicationDesign Design, SpaceTargetDefinitionV1 Definition,
        SpaceTargetPrecheckV1 Cut, string WarehouseCode, VersionItemBinding[] Bindings);

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_locked_recheck_of_two_thousand_members_at_wire_limit()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        await s.Owner.Issue(s.Approval, s.Fence);
        var sample = System.Text.Json.JsonSerializer.Deserialize<ScaleSample>(
            await f.H.Db.Database.SqlQueryRaw<byte[]>("""
                SELECT snapshot AS "Value" FROM cp6_space_publication_v1.targets
                """).SingleAsync())!;
        // 只扩容内存原件，不冒充 2000 份真实前检和数据库观察。持有实际发布与授权锁计时。
        var ids = Enumerable.Range(0, 2000).Select(_ => Guid.NewGuid()).Order().ToArray();
        var rows = ids.Select((id, index) => sample.Design.Locations.Single() with
        {
            LogicalId = id, Code = $"S{index}", Path = "[]", Attributes = "{}"
        }).ToArray();
        var members = ids.Select(id => sample.Cut.Members.Single() with
        {
            SourceLocationId = id, BinId = id, OperationalLocationId = Guid.NewGuid(),
            MappingDecision = sample.Cut.Members.Single().MappingDecision! with { Id = Guid.NewGuid() }
        }).ToArray();
        var cut = sample.Cut with { Members = members };
        var definition = sample.Definition with
        {
            MemberIds = ids, Mappings = members.Select(m =>
                new SpaceTargetMappingV1(m.SourceLocationId, m.BinId, m.Mode, m.OperationalLocationId, null)).ToArray()
        };
        var template = sample.Bindings.Single();
        var bindings = rows.Select((row, i) =>
        {
            var item = template.Original.Item with { SourceLocationId = row.LogicalId, LocationCode = row.Code,
                Mapping = new(cut.WarehouseId, cut.TargetId, row.LogicalId, row.LogicalId,
                    members[i].OperationalLocationId, members[i].Mode, members[i].MappingDecision!) };
            return template with { LogicalId = row.LogicalId,
                Original = new(Guid.NewGuid(), 1, item, Journal.Encode(item)) };
        }).ToArray();
        var original = PublicationWire.Read(SealedTransport(s.Held)).Envelope.Publication;
        var proof = new PublicationEnvelopeInput(f.Reservation.ApprovalBinding!.Identity, original.Approval,
            original.SourceRevision, f.Body.ContextRef, f.Body.PreviewDigest, f.Body.Reason);
        PublicationManifest Material(int size)
        {
            rows[0] = rows[0] with { Attributes = "{\"note\":\"" + new string('x', size) + "\"}" };
            var snapshot = Journal.Encode(rows);
            var d = sample.Design with { Locations = rows, Aliases = [], BasedOnVersionId = null,
                CurrentVersionId = null, Snapshot = snapshot, ContentHash = Journal.Digest(snapshot) };
            return PublicationManifest.Assess(d, definition, cut, sample.WarehouseCode, bindings, null).Candidate!;
        }
        var material = Material(PublicationWire.MaxBytes - Material(0).Render(proof).Raw.Length);
        var wire = material.Render(proof);
        Assert.Equal(2097152, wire.Raw.Length);
        var semantic = SpaceAdoptionWireV1.Semantic(wire.Envelope.Publication, cut);
        await s.Authorize(_ =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var stored = System.Text.Json.JsonSerializer.Deserialize<ScaleSample>(material.SourceSnapshot)!;
            var check = PublicationManifest.Assess(stored.Design, stored.Definition, stored.Cut,
                stored.WarehouseCode, stored.Bindings, null).Candidate!;
            var image = PublicationWire.Read(new(s.Held.ConsumerLocator.OperationId, cut.OperationId,
                original.PublicationRef, wire.RawSha, [new(1, 1, wire.Raw)]));
            var p = image.Envelope.Publication;
            var digests = check.ProducerDigests(proof);
            Assert.True(check.SourceSnapshot.AsSpan().SequenceEqual(material.SourceSnapshot));
            Assert.True(check.Items.SequenceEqual(p.Items) && check.Dependencies.SequenceEqual(p.Dependencies));
            Assert.Equal((p.ProducerRequestDigest, p.ProducerIntentDigest), digests);
            Assert.Equal(semantic, SpaceAdoptionWireV1.Semantic(p, stored.Cut));
            clock.Stop();
            output.WriteLine($"持锁重核 {p.Items.Length} 项，{image.Raw.Length} 字节，{clock.Elapsed.TotalMilliseconds:F2} 毫秒");
            return Task.CompletedTask;
        });
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_one_queue_under_race_and_no_unapproved_tail()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        await s.Owner.Issue(s.Approval, s.Fence);
        var execution = new SpaceDesignExecution(f.H.Tenant, f.H.User);
        await using var db = SpaceDesignContext(f.H.Db.Database.GetConnectionString()!, execution);
        var peer = SealService(db, execution, SealSiteAccess(execution, f.Input.SiteId), f.Provider);
        var pair = await Task.WhenAll(Activate(s), peer.PrepareDeliveryAsync(s.Held.PublicationId,
            "activate", ActivationBody(s), default));
        Assert.Equal(pair[0].AttemptId, pair[1].AttemptId);
        Assert.All(pair, result => Assert.Equal("QUEUED", result.TransportState));
        f.Source.Delivery = null;
        Assert.Equal("SOURCE_DELIVERY_PENDING", (await Assert.ThrowsAsync<SpaceProblemException>(
            () => Activate(s, "late"))).Code);
        Assert.Equal("SOURCE_INTENT_CONFLICT", (await Assert.ThrowsAsync<SpaceProblemException>(() =>
            f.Service.PrepareDeliveryAsync(s.Held.PublicationId, "other", ActivationBody(s) with
                { ContextRef = "changed" }, default))).Code);
        Assert.Equal("1/2/2", await DeliveryCounts(f));
        Assert.Equal(1, await QueuedCount(f));
        Assert.Equal(pair[0].AttemptId, (await f.Service.DeliveryAsync(s.Held.DeliveryId, default)).AttemptId);
        Assert.Equal("QUEUED", (await f.Service.LookupDeliveryAsync(
            s.Held.TargetKey.Replace(s.Held.PublicationId.ToString("D"), s.Held.PublicationId.ToString("D").ToUpperInvariant()),
            "activate", default)).TransportState);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_owner_absent_revoked_or_generation_mismatch_cannot_enqueue()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        Assert.Equal("HOLD_OWNER_GATE", (await Activate(s, "absent")).TransportState);
        await s.Owner.Issue(s.Approval, s.Fence with { Revoked = true });
        Assert.Equal("HOLD_OWNER_GATE", (await Activate(s, "revoked")).TransportState);
        await s.Owner.Update(s.Approval, s.Fence with { Generation = 5 });
        Assert.Equal("HOLD_OWNER_GATE", (await Activate(s, "drift")).TransportState);
        await s.Owner.Update(s.Approval, s.Fence with { ProtectionAvailable = false });
        Assert.Equal("HOLD_OWNER_GATE", (await Activate(s, "unprotected")).TransportState);
        Assert.Equal(0, await QueuedCount(f));
        await s.Owner.Update(s.Approval, s.Fence);
        Assert.Equal("HOLD_OWNER_GATE", (await Activate(s, "absent")).TransportState);
        Assert.Equal("QUEUED", (await Activate(s)).TransportState);
        Assert.Equal("1/6/6", await DeliveryCounts(f));
        Assert.Equal(1, await QueuedCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_attempt_observation_audit_rollback_deadlock_retry_and_lost_commit()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        await s.Owner.Issue(s.Approval, s.Fence);
        var calls = 0;
        f.Hook.Before = async cmd =>
        {
            if (!cmd.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations")) return;
            Assert.Equal(0, await QueuedCount(f));
            Assert.Equal("1/1/1", await DeliveryCounts(f));
            calls++;
            if (calls == 4) { f.Fault.Armed = true; return; }
            var state = calls switch { 1 => "23514", 2 => "40P01", _ => "40001" };
            await using var error = new NpgsqlCommand($"DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='{state}'; END $$",
                (NpgsqlConnection)cmd.Connection!, (NpgsqlTransaction)cmd.Transaction!);
            await error.ExecuteNonQueryAsync();
        };
        await MissingDeliveryOriginal(() => Activate(s));
        Assert.Equal(1, calls);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
        Assert.Equal(0, await QueuedCount(f));
        var queued = await Activate(s);
        Assert.Equal(4, calls);
        Assert.False(f.Fault.Armed);
        Assert.Equal("QUEUED", queued.TransportState);
        Assert.Equal(queued.AttemptId, (await Activate(s)).AttemptId);
        Assert.Equal("1/2/2", await DeliveryCounts(f));
        Assert.Equal(1, await QueuedCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_legacy_writer_and_blocked_warehouse_hold_the_whole_target()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        await s.Owner.Issue(s.Approval, s.Fence);
        var seal = (await f.Submit()).Result;
        var plan = SpacePublishPlan.Create(f.H.Tenant, f.Input.SiteId, seal.VersionId, seal.PreviousCurrent,
            seal.ValidationRunId, seal.ContentHash, "cp6-wms-v1", SpaceDesignSampleHash, new string('b', 64), 1, "{}");
        var attempt = SpacePublishAttempt.Create(f.H.Tenant, f.Input.SiteId, plan.Id, seal.VersionId, seal.PreviousCurrent,
            plan.AdapterId, "legacy", plan.PlanHash, f.H.User, null, null, "{}", DateTime.UtcNow, Guid.NewGuid());
        f.Space.AddRange(plan, attempt);
        await f.Space.SaveChangesAsync();
        Assert.Equal("SOURCE_DELIVERY_LEGACY_BUSY", (await Assert.ThrowsAsync<SpaceProblemException>(() => Activate(s))).Code);
        Assert.Equal(0, s.Owner.Locks);
        await f.Space.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_PublishAttempt" SET "OwnsPublishSlot"=false,"Status"=6 WHERE "Id"={attempt.Id};
            INSERT INTO cp6_wms_ctrl_v3.gates(tenant_id,environment_id,warehouse,change_id,operation_id,head,state,
                block_move,block_serial,original)
            VALUES({f.H.Tenant},{s.Approval.Body.Binding.EnvironmentId},'SITE',{Guid.NewGuid()},{Guid.NewGuid()},
                {Guid.NewGuid()},'PREPARED',true,false,{new byte[] { 1 }})
            """);
        Assert.Equal("SOURCE_DELIVERY_WAREHOUSE_BLOCKED", (await Assert.ThrowsAsync<SpaceProblemException>(() => Activate(s))).Code);
        Assert.Equal(0, s.Owner.Locks);
        Assert.Equal(0, await QueuedCount(f));
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_explicit_activation_keeps_old_hold_and_original_locator()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        await s.Owner.Issue(s.Approval, s.Fence);
        var controller = new SpacePublicationController(f.Service, new SpaceDesignExecution(f.H.Tenant, f.H.User),
            new EphemeralDataProtectionProvider()) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        async Task<PublicationDeliveryResult> Post(string key, int status)
        {
            controller.Request.Headers["Idempotency-Key"] = key;
            var response = Assert.IsAssignableFrom<ObjectResult>(
                await controller.PrepareDelivery(s.Held.PublicationId, ActivationBody(s), default));
            Assert.Equal(status, response.StatusCode);
            return Assert.IsType<PublicationDeliveryResult>(response.Value);
        }
        Assert.Equal("HOLD_OWNER_GATE", (await Post("hold", 200)).TransportState);
        var queued = await Post("activate", 202);
        Assert.Equal("QUEUED", queued.TransportState);
        Assert.Equal("UNKNOWN", queued.WmsAdoption);
        Assert.Equal(2, queued.AttemptRevision);
        Assert.Equal(s.Held.DeliveryId, queued.DeliveryId);
        Assert.Equal(s.Held.Raw, queued.Raw);
        Assert.Equal(s.Held.IntentDigest, queued.IntentDigest);
        Assert.Equal(s.Held.ConsumerLocator, queued.ConsumerLocator);
        Assert.Equal(1, s.Owner.Locks);
        await s.Owner.Update(s.Approval, s.Fence with { Revoked = true });
        Assert.Equal(s.Held.AttemptId, (await Post("hold", 200)).AttemptId);
        Assert.Equal(queued.AttemptId, (await Activate(s)).AttemptId);
        Assert.Equal("HOLD_OWNER_GATE", (await f.Service.LookupDeliveryAsync(queued.TargetKey, "hold", default)).TransportState);
        Assert.Equal("QUEUED", (await f.Service.DeliveryAsync(queued.DeliveryId, default)).TransportState);
        Assert.Equal("1/2/2", await DeliveryCounts(f));
        Assert.Empty(s.Owner.Protection.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_internal_damaged_seal_is_unavailable()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        await s.Owner.Issue(s.Approval, s.Fence);
        await ReplaceDeliveryApproval(f, "{"u8.ToArray());
        Assert.Equal("SPACE_DELIVERY_ORIGINAL_UNAVAILABLE",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize())).Message);
        Assert.Equal(0, s.Owner.Locks);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_model_row_change_alone_preserves_the_frozen_binding()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        await s.Owner.Issue(s.Approval, s.Fence);
        await f.H.Db.Database.ExecuteSqlRawAsync("""
            UPDATE public."Space_Model" SET "CurrentPublishedVersionId"="CurrentPublishedVersionId"
            """);
        Assert.Equal(s.Approval.Decision, (await s.Authorize()).Decision);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_null_approval_and_unparseable_database_envelope_are_unavailable()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        await s.Owner.Issue(s.Approval, s.Fence);
        var original = await ReadDeliveryApproval(f);
        async Task Unavailable()
        {
            var ex = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize());
            Assert.Equal((503, "SPACE_DELIVERY_ORIGINAL_UNAVAILABLE"), (ex.Status, ex.Message));
            Assert.Equal(0, s.Owner.Locks);
        }
        await ReplaceDeliveryApproval(f, "null"u8.ToArray());
        await Unavailable();
        await ReplaceDeliveryApproval(f, original);
        foreach (var bytes in new[] { "{"u8.ToArray(), new byte[] { 255 }, "null"u8.ToArray() })
        {
            await f.H.Db.Database.ExecuteSqlInterpolatedAsync($"""
                ALTER TABLE cp6_space_publication_v1.targets DISABLE TRIGGER permanent;
                UPDATE cp6_space_publication_v1.targets SET raw={bytes},raw_sha={Journal.Digest(bytes)};
                ALTER TABLE cp6_space_publication_v1.targets ENABLE TRIGGER permanent
                """);
            await Unavailable();
        }
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B2_two_authorized_keys_compete_for_the_same_queue_head()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        await s.Owner.Issue(s.Approval, s.Fence);
        var execution = new SpaceDesignExecution(f.H.Tenant, f.H.User);
        await using var other = SpaceDesignContext(f.H.Db.Database.GetConnectionString()!, execution);
        var peer = SealService(other, execution, SealSiteAccess(execution, f.Input.SiteId), f.Provider);
        async Task<PublicationDeliveryResult?> Request(Task<PublicationDeliveryResult> command)
        {
            try { return await command; }
            catch (SpaceProblemException e) when (e is { StatusCode: 409, Code: "SOURCE_DELIVERY_PENDING" }) { return null; }
        }
        var results = await Task.WhenAll(Request(Activate(s, "a")), Request(peer.PrepareDeliveryAsync(
            s.Held.PublicationId, "b", ActivationBody(s), default)));
        var winner = Assert.Single(results.OfType<PublicationDeliveryResult>());
        Assert.Equal("QUEUED", winner.TransportState);
        Assert.Equal(winner.AttemptId, (await f.Service.LookupDeliveryAsync(winner.TargetKey,
            winner.OperationKey, default)).AttemptId);
        Assert.Equal("1/2/2", await DeliveryCounts(f));
        Assert.Equal(1, await QueuedCount(f));
        Assert.Equal(1, s.Owner.Locks);
        Assert.Empty(s.Owner.Protection.Calls);
    }
}
