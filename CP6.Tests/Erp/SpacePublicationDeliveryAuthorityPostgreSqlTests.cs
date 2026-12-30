using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 仅隔离库具备此来源。决定和围栏均由另一连接提交，不接受请求体提供的批准。
    private sealed class DeliveryOwner(SealFixture fixture) : IPublicationDeliveryOwner
    {
        public Guid? SandboxId { get; set; } = fixture.Source.SandboxId ?? throw new InvalidOperationException("隔离沙箱缺失");
        public Guid SenderId { get; } = Guid.NewGuid();
        internal int Locks;
        internal Func<Task>? AfterHold;
        internal readonly SimulatedSpacePublisher Protection = new();

        internal async Task Install()
        {
            await fixture.Space.Database.ExecuteSqlRawAsync("""
                CREATE TABLE public.test_delivery_owner(
                    tenant uuid NOT NULL, context_ref text NOT NULL, adapter_ref text NOT NULL,
                    approval bytea NOT NULL, fence bytea NOT NULL,
                    issued xid8 NOT NULL DEFAULT pg_current_xact_id(), changed xid8 NOT NULL DEFAULT pg_current_xact_id());
                CREATE TABLE public.test_delivery_guard(
                    tenant uuid NOT NULL, action_id uuid PRIMARY KEY, execution uuid NOT NULL, request bytea NOT NULL,
                    response bytea NOT NULL, recorded xid8 NOT NULL DEFAULT pg_current_xact_id(), active boolean NOT NULL,
                    guard_epoch text, control_revision text);
                """);
        }

        internal static DeliveryApproval Sign(DeliveryApprovalBody body) =>
            new(new("SPACE-PUB-01", Guid.NewGuid(), "1", Journal.Digest(Journal.Encode(body))), body);

        internal async Task Issue(DeliveryApproval approval, DeliveryFence fence)
        {
            var b = approval.Body.Binding;
            await fixture.Space.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.test_delivery_owner(tenant,context_ref,adapter_ref,approval,fence)
                VALUES({fixture.H.Tenant},{b.ContextRef},{b.AdapterRef},{Journal.Encode(approval)},{Journal.Encode(fence)})
                """);
        }

        internal Task Update(DeliveryApproval approval, DeliveryFence fence) =>
            fixture.Space.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.test_delivery_owner SET approval={Journal.Encode(approval)},fence={Journal.Encode(fence)},
                issued=pg_current_xact_id(),changed=pg_current_xact_id()
                """);

        public async Task<DeliveryAuthorization?> HoldAsync(DbTransaction transaction, Guid tenant, string contextRef,
            string adapterRef, CancellationToken ct)
        {
            var tx = (NpgsqlTransaction)transaction;
            await using var command = new NpgsqlCommand("", tx.Connection, tx);
            command.CommandText = "SELECT current_setting('cp6.test_delivery_held',true)";
            var stamp = Journal.Digest(Journal.Encode(new { tenant, contextRef, adapterRef }));
            var first = !Equals(await command.ExecuteScalarAsync(ct), stamp);
            command.CommandText = """
                SELECT approval,fence,issued::text,changed::text FROM public.test_delivery_owner
                WHERE tenant=$1 AND context_ref=$2 AND adapter_ref=$3
                """ + (first ? " FOR SHARE" : "");
            command.Parameters.AddWithValue(tenant);
            command.Parameters.AddWithValue(contextRef);
            command.Parameters.AddWithValue(adapterRef);
            DeliveryAuthorization result;
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct)) return null;
                result = new(JsonSerializer.Deserialize<DeliveryApproval>((byte[])reader[0])!,
                    JsonSerializer.Deserialize<DeliveryFence>((byte[])reader[1])!, reader.GetString(2), reader.GetString(3));
                if (await reader.ReadAsync(ct)) return null;
            }
            if (first)
            {
                command.Parameters.Clear();
                command.CommandText = "SELECT set_config('cp6.test_delivery_held',$1,true)";
                command.Parameters.AddWithValue(stamp);
                await command.ExecuteNonQueryAsync(ct);
                Locks++;
            }
            if (AfterHold != null) await AfterHold();
            return result;
        }

        public async Task<DeliveryGuard?> HoldOutcomeAsync(DbTransaction transaction, Guid tenant, Guid executionId,
            Guid? actionId, CancellationToken ct)
        {
            var tx = (NpgsqlTransaction)transaction;
            // 同一执行的原回执和当前保护可能指向同一行，按执行一次持有，回退保存点时登记一起失效。
            await using var hold = new NpgsqlCommand("SELECT current_setting('cp6.test_guard_held',true)", tx.Connection, tx);
            var stamp = Journal.Digest(Journal.Encode(new { tenant, executionId }));
            if (!Equals(await hold.ExecuteScalarAsync(ct), stamp))
            {
                hold.CommandText = """
                    SELECT set_config('cp6.test_guard_held',$3,true) FROM public.test_delivery_guard
                    WHERE tenant=$1 AND execution=$2 ORDER BY action_id FOR SHARE
                    """;
                hold.Parameters.AddWithValue(tenant);
                hold.Parameters.AddWithValue(executionId);
                hold.Parameters.AddWithValue(stamp);
                await hold.ExecuteNonQueryAsync(ct);
            }
            await using var cmd = new NpgsqlCommand("""
                SELECT request,response,recorded::text,active,guard_epoch,control_revision FROM public.test_delivery_guard
                WHERE tenant=$1 AND execution=$2 AND (CASE WHEN $3::uuid IS NULL THEN active ELSE action_id=$3 END)
                """, tx.Connection, tx);
            cmd.Parameters.AddWithValue(tenant);
            cmd.Parameters.AddWithValue(executionId);
            cmd.Parameters.AddWithValue((object?)actionId ?? DBNull.Value);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            var row = new DeliveryGuard(JsonSerializer.Deserialize<SpaceGuardRequestV1>((byte[])reader[0])!,
                JsonSerializer.Deserialize<SpaceGuardResponseV1>((byte[])reader[1])!, reader.GetString(2), reader.GetBoolean(3),
                reader[4] as string, reader[5] as string);
            return await reader.ReadAsync(ct) ? null : row;
        }

        public async Task<SpaceGuardResponseV1?> DispatchAsync(SpaceGuardRequestV1 request, CancellationToken ct)
        {
            Assert.Null(fixture.H.Db.Database.CurrentTransaction);
            var result = await Protection.DispatchAsync(request, ct);
            if (result == null) return null;
            await fixture.Space.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.test_delivery_guard(tenant,action_id,execution,request,response,active,guard_epoch,control_revision)
                VALUES({request.TenantId},{request.Action.Id},{request.Binding.Prepare.ExecutionIntentId},
                    {Journal.Encode(request)},{Journal.Encode(result)},{request.Action.Kind == "PREPARE"},
                    {result.Outcome.GuardEpoch},{result.Outcome.ControlRevision}) ON CONFLICT DO NOTHING
                """, ct);
            return result;
        }
    }

    private sealed record DeliverySample(SealFixture Fixture, SpacePublicationParticipant Publisher,
        DeliveryOwner Owner, PublicationDeliveryResult Held, DeliveryApproval Approval, DeliveryFence Fence)
    {
        internal Task<DeliveryTicket> Authorize(Func<DeliveryTicket, Task>? inspect = null)
        {
            var h = Fixture.H;
            return LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
            {
                var ticket = await Publisher.HoldDeliveryOwnedAsync(access, Held.AttemptId, Owner, ct);
                if (inspect != null) await inspect(ticket);
                return ticket;
            }, default);
        }

        internal SpaceTargetAdoptionService Receiver(DeliveryTicket ticket)
        {
            var h = Fixture.H;
            return new(h.Db, LocationDraftAuthority(h), SpaceTargets(h), LocationDrafts(h), ScopeFence(h),
                new PublicationAdoptionSource(Publisher, Owner, ticket));
        }
    }

    private static async Task<DeliverySample> PrepareAuthority(SealFixture f)
    {
        var seal = (await f.Submit()).Result;
        var held = await f.Service.PrepareDeliveryAsync(seal.PublicationId, "hold", DeliveryBody(f, seal), default);
        var h = f.H;
        var publisher = new SpacePublicationParticipant(h.Db, LocationDraftAuthority(h), SpaceTargets(h),
            ScopeFence(h), f.Source);
        var owner = new DeliveryOwner(f);
        await owner.Install();
        var basis = await LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true,
            (access, ct) => publisher.DeliveryBindingOwnedAsync(access, held.AttemptId, owner, ct), default);
        var approval = DeliveryOwner.Sign(new("SPACE-PUB-01", "SOURCE_DELIVER", basis, 4,
            DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1)));
        var fence = new DeliveryFence(approval.Decision, 4, false, h.User, owner.SenderId, h.User,
            SpaceBinAdoptionParticipantV1.Capability, true, DateTimeOffset.UtcNow.AddHours(1));
        return new(f, publisher, owner, held, approval, fence);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_committed_approval_preserves_original_three_seven_and_real_adoption()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        var held = s.Held;
        var w = held.ConsumerLocator.WarehouseId;
        var wire = SealedTransport(held);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize());
        await s.Owner.Issue(s.Approval, s.Fence);
        var ticket = await s.Authorize();
        Assert.Equal(s.Approval.Decision, ticket.Decision);
        Assert.NotEqual(f.Body.SourceDecisionRef.Id, ticket.Decision.Id);
        Assert.Equal(1, s.Owner.Locks);
        var receiver = s.Receiver(ticket);
        s.Owner.SandboxId = Guid.NewGuid();
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => receiver.ReceiveAsync(w, wire));
        s.Owner.SandboxId = f.Source.SandboxId;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => receiver.ReceiveAsync(w, wire with { OperationId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => receiver.ReceiveAsync(w, wire with { Alias = "other" }));
        var received = await receiver.ReceiveAsync(w, wire);
        Assert.Equal("RECEIVED", received.Transport);
        Assert.Null(received.Receipt);
        Assert.Equal(held.SemanticDigest, received.Plan.SemanticDigest);
        Assert.Equal("3", Assert.Single(received.Plan.Members).Revision);
        Assert.Equal("UPDATE", Assert.Single(received.Plan.Members).Change);
        Assert.Equal("7", Assert.Single(SpaceAdoptionWireV1.Decode(wire).Envelope.Publication.Items).Revision);
        Assert.Equal(received.Plan.CanonicalId, (await receiver.ReceiveAsync(w, wire)).Plan.CanonicalId);
        var applied = await receiver.CommandAsync(w, AdoptionCommand(received));
        Assert.Equal("APPLIED", applied.State);
        Assert.Equal(held.SemanticDigest, applied.Receipt!.SemanticDigest);
        Assert.Equal("UPDATE", Assert.Single(applied.Receipt.WriteSet).Action);
        Assert.Equal(3, (await f.H.Db.WmsBins.AsNoTracking().SingleAsync()).Version);
        var protection = Assert.Single(s.Owner.Protection.Guards).Value;
        var guard = protection.Receipt!;
        Task<bool> CurrentGuard() => LocationDraftAuthority(f.H).ExecuteAsync(OperationsOwnerV1.Location,
            "query", true, (access, ct) => s.Publisher.DeliveryGuardOwnedAsync(access, s.Owner, f.H.Tenant,
                applied.Receipt.ExecutionId, held.SemanticDigest, protection.ScopeDigest,
                new(guard.Owner, guard.Id, guard.Version, guard.Digest), ct), default);
        Assert.True(await CurrentGuard());
        await f.Space.Database.ExecuteSqlRawAsync("""
            UPDATE public.test_delivery_guard SET guard_epoch='2',recorded=pg_current_xact_id() WHERE active
            """);
        Assert.False(await CurrentGuard());
        // APPLIED 后只确认原决定，保护代次变化不能导致第二次应用。
        Assert.Equal("CONFIRMED", (await receiver.CommandAsync(w, AdoptionCommand(applied))).PostCommit);
        Assert.Equal(held.Raw, (await f.Service.DeliveryAsync(held.DeliveryId, default)).Raw);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_authority_requires_exact_original_subjects_window_fence_and_capability()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        var good = s.Approval;
        var fence = s.Fence;
        var b = good.Body.Binding;
        await s.Owner.Issue(good, fence);
        var ticket = await s.Authorize();
        var w = s.Held.ConsumerLocator.WarehouseId;
        async Task Reject(DeliveryApproval approval, DeliveryFence current)
        {
            await s.Owner.Update(approval, current);
            var ex = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize());
            Assert.Equal("SPACE_ADOPTION_UNPROVEN", ex.Message);
        }
        var d = good.Decision;
        foreach (var invalid in new[] { d with { Owner = "WMS-MASTER-01" }, d with { Owner = "" },
                     d with { Id = Guid.Empty }, d with { Id = f.Body.SourceDecisionRef.Id },
                     d with { Version = null! }, d with { Version = "" }, d with { Version = "01" },
                     d with { Digest = null! }, d with { Digest = "" }, d with { Digest = new string('d', 64) } })
            await Reject(good with { Decision = invalid }, fence with { Decision = invalid });
        foreach (var invalid in new[] { d with { Id = Guid.NewGuid() }, d with { Version = "2" },
                     d with { Digest = new string('a', 64) }, d with { Owner = "WMS-MASTER-01" } })
            await Reject(good, fence with { Decision = invalid });
        foreach (var invalid in new[] { fence with { Revoked = true }, fence with { Generation = 5 },
                     fence with { RequesterId = Guid.NewGuid() }, fence with { SenderId = Guid.NewGuid() },
                     fence with { Capability = "legacy" }, fence with { ProtectionAvailable = false },
                     fence with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) } })
            await Reject(good, invalid);
        async Task RejectBody(DeliveryApprovalBody body)
        {
            var other = DeliveryOwner.Sign(body);
            await Reject(other, fence with { Decision = other.Decision });
        }
        foreach (var invalid in new[] { good.Body with { Issuer = "WMS-MASTER-01" }, good.Body with { Audience = "SOURCE_FREEZE" },
                     good.Body with { ValidFrom = DateTimeOffset.UtcNow.AddHours(2) },
                     good.Body with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) } })
            await RejectBody(invalid);
        foreach (var invalid in new[] { b with { TenantId = Guid.NewGuid() }, b with { EnvironmentId = Guid.NewGuid() },
                     b with { SandboxId = null }, b with { RequesterId = Guid.NewGuid() }, b with { SenderId = Guid.NewGuid() },
                     b with { ContextRef = "other" }, b with { AdapterRef = "other" }, b with { SiteId = Guid.NewGuid() },
                     b with { PublicationId = Guid.NewGuid() }, b with { BindingId = Guid.NewGuid() },
                     b with { IntentDigest = b.RawSha }, b with { RawSha = b.IntentDigest },
                     b with { SnapshotDigest = "" }, b with { MemberManifestDigest = null! },
                     b with { Predecessor = b.Predecessor with { ReceiptId = Guid.NewGuid() } },
                     b with { Freeze = b.Freeze with { Owner = "WMS-MASTER-01" } } })
            await RejectBody(good.Body with { Binding = invalid });
        await s.Owner.Update(good, fence with { ReceiverId = Guid.NewGuid() });
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Receiver(ticket).ReceiveAsync(w, SealedTransport(s.Held)));
        await s.Owner.Update(good, fence);
        await s.Owner.Issue(good, fence);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize());
        Assert.Single(await Adoptions(f.H).ListAsync(w));
        Assert.Empty(s.Owner.Protection.Calls);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_savepoints_rollback_and_revocation_cannot_authorize_or_escape_the_fence()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        var h = f.H;
        var db = h.Db.Database;
        var b = s.Approval.Body.Binding;
        await LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
        {
            var tx = db.CurrentTransaction!;
            await tx.CreateSavepointAsync("outer_probe", ct);
            await tx.CreateSavepointAsync("issuer", ct);
            await db.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.test_delivery_owner(tenant,context_ref,adapter_ref,approval,fence)
                VALUES({h.Tenant},{b.ContextRef},{b.AdapterRef},{Journal.Encode(s.Approval)},{Journal.Encode(s.Fence)})
                """, ct);
            async Task Denied() => Assert.Equal("SPACE_ADOPTION_UNPROVEN",
                (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    s.Publisher.HoldDeliveryOwnedAsync(access, s.Held.AttemptId, s.Owner, ct))).Message);
            await Denied();
            await tx.ReleaseSavepointAsync("issuer", ct);
            await Denied();
            await tx.RollbackToSavepointAsync("outer_probe", ct);
            await Denied();
            return true;
        }, default);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize());
        await s.Owner.Issue(s.Approval, s.Fence);
        var revoked = s.Fence with { Revoked = true, Generation = 5 };
        // 按两个入口的不同次序触达同一撤销根。回滚到保存点后，事务登记也必须失效。
        foreach (var directFirst in new[] { false, true })
        {
            var initial = s.Owner.Locks;
            await LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
            {
                var tx = db.CurrentTransaction!;
                Task Direct() => s.Owner.HoldAsync(tx.GetDbTransaction(), h.Tenant, b.ContextRef, b.AdapterRef, ct);
                await tx.CreateSavepointAsync("before_owner", ct);
                if (directFirst) await Direct();
                await s.Publisher.HoldDeliveryOwnedAsync(access, s.Held.AttemptId, s.Owner, ct);
                if (!directFirst) await Direct();
                Assert.Equal(initial + 1, s.Owner.Locks);
                await tx.RollbackToSavepointAsync("before_owner", ct);
                await s.Publisher.HoldDeliveryOwnedAsync(access, s.Held.AttemptId, s.Owner, ct);
                return true;
            }, default);
            Assert.Equal(initial + 2, s.Owner.Locks);
        }
        var before = s.Owner.Locks;
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Authorize(async _ =>
        {
            // 另一个连接的撤销写入必须等到外层结束。
            await using var other = await f.Space.Database.BeginTransactionAsync();
            await f.Space.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='250ms'");
            Assert.Equal("55P03", (await Assert.ThrowsAsync<PostgresException>(() => s.Owner.Update(s.Approval, revoked))).SqlState);
            await other.RollbackAsync();
            throw new InvalidOperationException("模拟外层回滚");
        }));
        Assert.Equal(before + 1, s.Owner.Locks);
        var ticket = await s.Authorize();
        await s.Owner.Update(s.Approval, revoked);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize());
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            s.Receiver(ticket).ReceiveAsync(s.Held.ConsumerLocator.WarehouseId, SealedTransport(s.Held)));
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_member_holds_authority_from_the_first_lock_until_commit()
    {
        var member = "wp1309b_" + Guid.NewGuid().ToString("N");
        await using var f = await PrepareSeal(member: member, advanceLegacy: true);
        var s = await PrepareAuthority(f);
        await s.Owner.Issue(s.Approval, s.Fence);
        using var quoting = new NpgsqlCommandBuilder();
        var group = quoting.QuoteIdentifier(member + "_group");
        // 隔离库按 ready() 实际遍历的登记表授予 SHARE 表锁所需权限，不给业务角色任何生产授权。
        var consumers = await f.H.Db.Database.SqlQueryRaw<string>("""
            SELECT string_agg(format('public.%I',table_name),',' ORDER BY table_name) AS "Value"
            FROM cp6_warehouse_draft_v1.consumer_fences
            """).SingleAsync();
        var grants = $"""
            GRANT USAGE ON SCHEMA cp6_space_bin_v1,cp6_scope_authorization_v1,cp6_storage_core TO {group};
            GRANT SELECT ON cp6_space_bin_v1.anchors TO {group};
            GRANT SELECT,UPDATE ON public.test_delivery_owner TO {group};
            GRANT EXECUTE ON FUNCTION cp6_location_draft_v1.ready(),cp6_location_hierarchy_v1.ready() TO {group};
            GRANT UPDATE ON {consumers},public."T_InkLot",public."T_BarcodeAlias",public."T_InboundOrderDetail",
                public."T_InboundReceiptDetail",public."T_RmaDetail" TO {group};
            """;
        await f.H.Db.Database.ExecuteSqlRawAsync(grants);
        await using var scope = f.Provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().CurrentTenantId = f.H.Tenant;
        var local = f.H with { Db = services.GetRequiredService<CP6Context>() };
        var publisher = services.GetRequiredService<SpacePublicationParticipant>();
        var result = await LocationDraftAuthority(local).ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true,
            async (access, ct) =>
            {
                Assert.Equal(member, await local.Db.Database.SqlQueryRaw<string>("""SELECT current_user::text AS "Value" """)
                    .SingleAsync(ct));
                return await publisher.HoldDeliveryOwnedAsync(access, s.Held.AttemptId, s.Owner, ct);
            }, default);
        Assert.Equal(s.Approval.Decision, result.Decision);
        Assert.Equal(1, s.Owner.Locks);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_same_legacy_version_cannot_overwrite_different_bin_content()
    {
        await using var f = await PrepareSeal(deliverySandbox: true);
        var s = await PrepareAuthority(f);
        await s.Owner.Issue(s.Approval, s.Fence);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize());
        Assert.Equal(0, s.Owner.Locks);
        Assert.Empty(s.Owner.Protection.Calls);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_last_wait_expiry_and_changed_generation_do_not_use_old_tickets()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        await s.Owner.Issue(s.Approval, s.Fence);
        var ticket = await s.Authorize();
        var w = s.Held.ConsumerLocator.WarehouseId;
        var wire = SealedTransport(s.Held);
        var renewal = DeliveryOwner.Sign(s.Approval.Body with { Generation = 5 });
        var next = s.Fence with { Decision = renewal.Decision, Generation = 5 };
        await s.Owner.Update(renewal, next);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Receiver(ticket).ReceiveAsync(w, wire));
        var valid = await s.Authorize();
        Assert.Equal(renewal.Decision, valid.Decision);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        await s.Owner.Update(renewal, next with { ExpiresAt = deadline });
        var calls = 0;
        s.Owner.AfterHold = async () =>
        {
            if (++calls != 2) return;
            var delay = deadline - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay + TimeSpan.FromMilliseconds(50));
        };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => s.Authorize());
        Assert.Equal(2, calls);
        Assert.Empty(s.Owner.Protection.Calls);
        Assert.Single(await Adoptions(f.H).ListAsync(w));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_equal_numbers_still_require_the_original_binding_and_native_etag()
    {
        await using var f = await PrepareSeal(advanceLegacy: true, sourceRevision: 3);
        var s = await PrepareAuthority(f);
        await s.Owner.Issue(s.Approval, s.Fence);
        var ticket = await s.Authorize();
        var receiver = s.Receiver(ticket);
        var wire = SealedTransport(s.Held);
        var warehouse = s.Held.ConsumerLocator.WarehouseId;
        var db = f.H.Db.Database;
        var original = await db.SqlQueryRaw<byte[]>("""
            SELECT original AS "Value" FROM cp6_space_publication_v1.source_refs
            """).SingleAsync();
        var entry = JsonSerializer.Deserialize<VersionItemBinding>(original)!;
        Assert.Equal("3", entry.LegacyPublishVersion);
        Assert.Equal("3", entry.Original.Item.SourceLocationRevision);
        await db.ExecuteSqlRawAsync("ALTER TABLE cp6_space_publication_v1.source_refs DISABLE TRIGGER USER");
        async Task Replace(byte[] bytes) => await db.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_space_publication_v1.source_refs SET original={bytes}
            """);
        foreach (var other in new[] { entry with { NativeEtag = "wrong" }, entry with { LogicalId = Guid.NewGuid() },
                     entry with { LegacyPublishVersion = "03" }, entry with { ContentRevision = entry.ContentRevision + 1 },
                     entry with { Original = entry.Original with { OperationId = Guid.NewGuid() } },
                     entry with { Original = entry.Original with { Raw = [] } } })
        {
            await Replace(Journal.Encode(other));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => receiver.ReceiveAsync(warehouse, wire));
        }
        await Replace(original);
        await db.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_space_publication_v1.source_refs ENABLE TRIGGER USER;
            ALTER TABLE cp6_space_publication_v1.source_refs RENAME TO archive_refs;
            CREATE VIEW cp6_space_publication_v1.source_refs AS
                SELECT * FROM cp6_space_publication_v1.archive_refs WHERE false
            """);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => receiver.ReceiveAsync(warehouse, wire));
        Assert.Single(await Adoptions(f.H).ListAsync(warehouse));
        await db.ExecuteSqlRawAsync("""
            CREATE OR REPLACE VIEW cp6_space_publication_v1.source_refs AS
                SELECT * FROM cp6_space_publication_v1.archive_refs
            """);
        Assert.Equal("READY", (await receiver.ReceiveAsync(warehouse, wire)).Check);
    }

    private static SpaceDeliveryV1 SealedTransport(PublicationDeliveryResult result) =>
        new(result.ConsumerLocator.OperationId, result.ConsumerLocator.PrecheckId, result.ConsumerLocator.Alias,
            result.RawSha, [new(1, 1, result.Raw)]);

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_B1_freeze_alone_is_not_authority_for_three_and_seven()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var seal = (await f.Submit()).Result;
        var held = await f.Service.PrepareDeliveryAsync(seal.PublicationId, "hold", DeliveryBody(f, seal), default);
        var wire = SealedTransport(held);
        var warehouse = held.ConsumerLocator.WarehouseId;
        var p = SpaceAdoptionWireV1.Decode(wire).Envelope.Publication;
        Assert.Equal("7", Assert.Single(p.Items).Revision);
        Assert.Equal(3, (await f.H.Db.Space_Locations.AsNoTracking().SingleAsync()).Version);
        Assert.Equal("HOLD_OWNER_GATE", held.TransportState);
        var legacy = new SimulatedSpacePublisher();
        legacy.Approved.Add(held.RawSha, p);
        Assert.Equal("SPACE_ADOPTION_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Adoptions(f.H, legacy).ReceiveAsync(warehouse, wire))).Message);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Adoptions(f.H).ReceiveAsync(warehouse, wire));
        Assert.Equal("SPACE_ADOPTION_UNPROVEN", missing.Message);
        Assert.Equal("1/1/1", await DeliveryCounts(f));
    }
}
