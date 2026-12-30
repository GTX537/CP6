using System.Net;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using CP6.Space.Application;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<Harness> DeliveryPeer(Harness h, bool authorized = true)
    {
        var id = Guid.NewGuid();
        if (!authorized) h.Db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "交付无权组" });
        h.Db.Sys_Users.Add(new() { Id = id, TenantId = h.Tenant, RoleId = authorized ? 72 : 73, Enable = true,
            UserName = "peer-" + id.ToString("N") });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        return h with { User = id, Http = new DefaultHttpContext { User = CurrentPermissionContextTests.Principal(id, h.Tenant) } };
    }

    private static SpacePublicationParticipant PeerPublisher(DeliverySample s, Harness h) =>
        new(h.Db, LocationDraftAuthority(h), SpaceTargets(h), ScopeFence(h), s.Fixture.Source) { DeliveryProvider = s.Owner };

    private static PublicationDeliveryTransport PeerTransport(DeliverySample s, Harness h) =>
        new(PeerPublisher(s, h), ticket =>
        {
            Assert.Null(ticket);
            return Adoptions(h);
        });

    private static async Task CheckHandlers(DeliverySample s, Guid handler, string kind)
    {
        Assert.True(await s.Fixture.H.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_space_publication_v1.delivery_events e
              JOIN cp6_main_owner_v1.operations j ON j.operation_id=e.event_id AND j.tenant_id=e.tenant_id
              WHERE e.delivery_id={s.Held.DeliveryId} AND e.kind={kind} AND j.actor_id={handler}
                AND j.owner='Main.Space.DeliveryEvent.v1' AND j.input_bytes=e.body
                AND convert_from(e.body,'UTF8')::jsonb->>'RequesterId'={s.Fixture.H.User.ToString("D")}
                AND convert_from(e.body,'UTF8')::jsonb->>'HandlerId'={handler.ToString("D")}) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_R1_handoff_stops_unclaimed_then_only_a_fresh_requester_approval_can_send()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var peer = await DeliveryPeer(f.H);
        var other = PeerTransport(s, peer);
        var denied = PeerTransport(s, await DeliveryPeer(f.H, false));
        foreach (var attempt in new[] { q.AttemptId, Guid.NewGuid() })
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => denied.StopAsync(attempt, q.AttemptRevision));
            Assert.Equal((404, "RESOURCE_NOT_FOUND"), (error.Status, error.Message));
        }
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => other.DispatchAsync(q.AttemptId, q.AttemptRevision));
        await f.H.Db.Sys_Users.Where(x => x.Id == f.H.User).ExecuteUpdateAsync(x => x.SetProperty(u => u.Enable, false));
        var stop = await other.StopAsync(q.AttemptId, q.AttemptRevision);
        Assert.Equal("STOPPED", stop.TransportState);
        await CheckHandlers(s, peer.User, "STOP");
        Assert.Equal(0, await QueuedCount(f));
        var publisher = PeerPublisher(s, peer);
        Task<PublicationDeliveryResult> NewAttempt() => publisher.PrepareDeliveryAsync(peer.User, f.Input.SiteId,
            f.Input.ModelId, f.Input.VersionId, q.PublicationId, "restart", ActivationBody(s), default);
        Assert.Equal("SOURCE_DELIVERY_AUTHORIZATION_INVALID",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(NewAttempt)).Message);
        var binding = s.Approval.Body.Binding with { RequesterId = peer.User };
        var next = DeliveryOwner.Sign(s.Approval.Body with { Binding = binding, Generation = 5 });
        await s.Owner.Update(next, s.Fence with { RequesterId = peer.User, ReceiverId = peer.User,
            Decision = next.Decision, Generation = 5 });
        var again = await NewAttempt();
        Assert.Equal(("QUEUED", q.DeliveryId, q.ConsumerLocator), (again.TransportState, again.DeliveryId, again.ConsumerLocator));
        Assert.NotEqual(q.AttemptId, again.AttemptId);
        Assert.Equal(q.Raw, again.Raw);
        Assert.Equal(1, await QueuedCount(f));
        var transport = new PublicationDeliveryTransport(publisher, ticket =>
            new(peer.Db, LocationDraftAuthority(peer), SpaceTargets(peer), LocationDrafts(peer), ScopeFence(peer),
                new PublicationAdoptionSource(publisher, s.Owner, ticket!)));
        Assert.Equal("RECEIVED", (await transport.DispatchAsync(again.AttemptId, again.AttemptRevision)).TransportState);
        Assert.Equal(0, await QueuedCount(f));
        Assert.Equal("1/3/3", await DeliveryCounts(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_R1_paused_handoff_cannot_renew_or_reuse_any_earlier_approval()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var next = DeliveryOwner.Sign(s.Approval.Body with { Generation = 5 });
        await s.Owner.Update(next, s.Fence with { Decision = next.Decision, Generation = 5 });
        var paused = await Send(s, q);
        var other = PeerTransport(s, await DeliveryPeer(f.H));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            other.RenewAsync(q.AttemptId, paused.AttemptRevision, next.Decision));
        var renewed = await TransportCall(s, t => t.RenewAsync(q.AttemptId, paused.AttemptRevision, next.Decision));
        await s.Owner.Update(s.Approval, s.Fence);
        var blocked = await Send(s, renewed);
        Assert.Equal("PAUSED", blocked.TransportState);
        Assert.Equal("STOPPED", (await other.StopAsync(q.AttemptId, blocked.AttemptRevision)).TransportState);
        foreach (var approval in new[] { s.Approval, next })
        {
            await s.Owner.Update(approval, s.Fence with { Decision = approval.Decision, Generation = approval.Body.Generation });
            Assert.Equal("SOURCE_DELIVERY_AUTHORIZATION_INVALID",
                (await Assert.ThrowsAsync<SpaceProblemException>(() => Activate(s, "fresh"))).Code);
        }
        var fresh = DeliveryOwner.Sign(s.Approval.Body with { Generation = 6 });
        await s.Owner.Update(fresh, s.Fence with { Decision = fresh.Decision, Generation = 6 });
        var again = await Activate(s, "fresh");
        Assert.Equal(again.AttemptId, (await f.Service.DeliveryAsync(q.DeliveryId, default)).AttemptId);
        Assert.Equal(q.AttemptId, (await Activate(s)).AttemptId);
        Assert.Equal("RECEIVED", (await Send(s, again)).TransportState);
        Assert.Equal(0, await QueuedCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_R1_handoff_reads_committed_receipt_without_command_or_sending_grant()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var w = q.ConsumerLocator.WarehouseId;
        var received = await Send(s, q);
        var warehouse = s.Receiver(TransportTicket(s, q));
        var command = AdoptionCommand(await warehouse.PrecheckAsync(w, received.WmsResult!.Plan.CanonicalId));
        var actual = await warehouse.CommandAsync(w, command);
        var peer = await DeliveryPeer(f.H);
        var other = PeerTransport(s, peer);
        var denied = PeerTransport(s, await DeliveryPeer(f.H, false));
        await f.H.Db.Sys_Users.Where(x => x.Id == f.H.User).ExecuteUpdateAsync(x => x.SetProperty(u => u.Enable, false));
        foreach (var id in new[] { q.AttemptId, Guid.NewGuid() })
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => denied.QueryOriginalAsync(id, received.AttemptRevision));
            Assert.Equal((404, "RESOURCE_NOT_FOUND"), (error.Status, error.Message));
        }
        foreach (var id in new[] { command.OperationId, Guid.NewGuid() })
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                Adoptions(peer).OperationAsync(w, id))).Status);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => other.DispatchAsync(q.AttemptId, received.AttemptRevision));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => other.StopAsync(q.AttemptId, received.AttemptRevision));
        var fact = await other.QueryOriginalAsync(q.AttemptId, received.AttemptRevision);
        Assert.Equal("APPLIED", fact.WmsAdoption);
        Assert.Equal(Journal.Encode(actual.Receipt), Journal.Encode(fact.WmsResult!.Receipt));
        Assert.Equal("非本人，不披露", fact.WmsResult.CommandDisclosure);
        await CheckHandlers(s, peer.User, "OBSERVE");
        Assert.Equal(0, await QueuedCount(f));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_R1_last_precheck_after_definition_change_suppresses_stale_step()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var received = await Send(s, q);
        var w = q.ConsumerLocator.WarehouseId;
        var warehouse = s.Receiver(TransportTicket(s, q));
        var command = AdoptionCommand(await warehouse.PrecheckAsync(w, received.WmsResult!.Plan.CanonicalId));
        s.Owner.Protection.Lost = true;
        Assert.Equal("PREPARING", (await warehouse.CommandAsync(w, command)).State);
        var definition = await SpaceTargets(f.H).ReadAsync(w, q.TargetId);
        await SpaceTargets(f.H).PublishAsync(w, q.TargetId, new(Guid.NewGuid(), definition.Definition,
            definition.MemberIds, definition.Mappings));
        var observed = await Query(s, received, command.OperationId);
        Assert.True(observed.OriginalResultAvailable);
        Assert.Equal("STALE", observed.WmsResult!.Check);
        Assert.Equal("STALE", observed.WmsResult.PrecheckStatus);
        Assert.Null(observed.WmsResult.Next);
        Assert.Equal(command, (await warehouse.OperationAsync(w, command.OperationId)).Command);
        Assert.Equal("STALE", (await f.Service.DeliveryAsync(q.DeliveryId, default)).WmsResult!.Check);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_R1_bound_adopt_recovers_another_actors_closure_without_command_number()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var received = await Send(s, q);
        var w = q.ConsumerLocator.WarehouseId;
        var warehouse = s.Receiver(TransportTicket(s, q));
        var command = AdoptionCommand(await warehouse.PrecheckAsync(w, received.WmsResult!.Plan.CanonicalId));
        s.Owner.Protection.Lost = true;
        await warehouse.CommandAsync(w, command);
        var pending = await Query(s, received, command.OperationId);
        var other = Adoptions(await DeliveryPeer(f.H));
        var abandon = AdoptionCommand(await other.PrecheckAsync(w, command.CanonicalId), abandon: true);
        var closed = await other.CommandAsync(w, abandon);
        var observed = await Query(s, pending);
        Assert.Equal("SEALED_NO_EFFECT", observed.WmsAdoption);
        Assert.Equal(closed.Closure, observed.WmsResult!.Closure);
        Assert.Equal("RELEASE_PENDING", observed.WmsResult.PostCommit);
        Assert.Equal(command, (await warehouse.OperationAsync(w, command.OperationId)).Command);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            warehouse.OperationAsync(w, abandon.OperationId))).Status);
        var eventText = await f.H.Db.Database.SqlQuery<string>($"""
            SELECT convert_from(body,'UTF8') AS "Value" FROM cp6_space_publication_v1.delivery_events
              WHERE attempt_id={q.AttemptId} AND revision={observed.AttemptRevision}
            """).SingleAsync();
        Assert.Contains(command.OperationId.ToString("D"), eventText);
        Assert.Contains(Journal.Digest(Journal.Encode(command)), eventText);
        Assert.DoesNotContain(abandon.OperationId.ToString("D"), eventText);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => warehouse.ReadDeliveryProofAsync(w,
            PublicationDeliveryTransport.Parts(q), command.CanonicalId,
            new(command.OperationId, new string('0', 64)), null, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_R1_known_activation_expiry_requests_reauthorization_and_keeps_original_hold()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await PrepareAuthority(f);
        f.Source.Delivery = s.Owner;
        var until = DateTimeOffset.UtcNow.AddSeconds(4);
        await s.Owner.Issue(s.Approval, s.Fence with { ExpiresAt = until });
        var calls = 0;
        s.Owner.AfterHold = async () =>
        {
            if (++calls == 2 && until > DateTimeOffset.UtcNow)
                await Task.Delay(until - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(100));
        };
        var error = await Assert.ThrowsAsync<SpaceProblemException>(() => Activate(s));
        Assert.Equal((409, "SOURCE_DELIVERY_AUTHORIZATION_INVALID", "reauthorize"),
            (error.StatusCode, error.Code, error.RecoveryAction));
        Assert.Contains("重新授权", error.Title);
        Assert.Equal("HOLD_OWNER_GATE", (await f.Service.DeliveryAsync(s.Held.DeliveryId, default)).TransportState);
        Assert.Equal(0, await QueuedCount(f));
        Assert.Equal(404, (await Assert.ThrowsAsync<SpaceProblemException>(() =>
            f.Service.LookupDeliveryAsync(s.Held.TargetKey, "activate", default))).StatusCode);
    }

    private static async Task<string> DeliveryReadGroup(SealFixture f, bool warehouse)
    {
        var role = "delivery_reader_" + Guid.NewGuid().ToString("N");
        var graph = OperationsOwnerV1.GraphTableNames(f.H.Db, OperationsOwnerV1.Location);
        var locked = string.Join(",", graph.Business.Concat(graph.Masters).Distinct());
        var common = $"""
            CREATE ROLE {role} NOLOGIN;
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_authentication_v1,cp6_platform_admin_guard_v1,
                cp6_warehouse_draft_v1,cp6_physical_site_identity_v1,cp6_wms_space_target_v1 TO {role};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire(),
                cp6_physical_site_identity_v1.payload(jsonb) TO {role};
            GRANT SELECT,UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {role};
            GRANT SELECT ON public."Sys_Users",public."Sys_Tenants",public."Sys_Dept",public."Sys_Roles",public."Sys_UserRole",
                public."Sys_RoleMenus",public."Sys_Menus",public."Sys_RoleAction",public."Sys_RoleDataScope",
                public."Sys_RoleFieldPerm",public."Sys_MenuAction",cp6_authentication_v1.identity_admission_revisions,
                public."T_WmsRoleScope",public."T_Warehouse",public."T_Location",cp6_warehouse_draft_v1.warehouses,
                cp6_main_owner_v1.operations,cp6_wms_space_target_v1.definitions TO {role};
            GRANT SELECT,UPDATE ON public."Space_Site",cp6_physical_site_identity_v1.heads,
                cp6_physical_site_identity_v1.versions TO {role};
            """;
        var grants = warehouse ? $"""
            GRANT USAGE ON SCHEMA cp6_execution_v1,cp6_wms_adoption_v1,cp6_space_bin_v1,cp6_location_draft_v1,
                cp6_location_control_v1,cp6_location_hierarchy_v1 TO {role};
            GRANT UPDATE ON {locked} TO {role};
            GRANT SELECT,UPDATE ON public."Space_Floor",public."Space_Location",public."T_WmsBin",
                cp6_location_draft_v1.locations,cp6_location_control_v1.controls TO {role};
            GRANT SELECT ON cp6_wms_adoption_v1.intakes,cp6_wms_adoption_v1.deliveries,cp6_wms_adoption_v1.decisions,
                cp6_wms_adoption_v1.mappings,cp6_wms_space_target_v1.prechecks,cp6_execution_v1.bindings,
                cp6_execution_v1.actions,cp6_space_bin_v1.batches,cp6_space_bin_v1.members TO {role};
            GRANT SELECT,UPDATE(revision) ON cp6_execution_v1.intents TO {role};
            """ : $"""
            GRANT USAGE ON SCHEMA cp6_space_gate_v1,cp6_space_publication_v1 TO {role};
            GRANT SELECT ON public."Sys_TenantSsoConfigs",public."Sys_RefreshTokens",public."Sys_BrowserSessions",
                cp6_authentication_v1.access_sessions,cp6_authentication_v1.session_evidence,cp6_authentication_v1.interactions,
                public."Space_Model",public."Space_ModelVersion",cp6_space_gate_v1.bindings,
                cp6_space_publication_v1.seals,cp6_space_publication_v1.targets,cp6_space_publication_v1.outbox,
                cp6_space_publication_v1.source_refs,cp6_space_publication_v1.commands,cp6_space_publication_v1.deliveries,
                cp6_space_publication_v1.delivery_attempts,cp6_space_publication_v1.delivery_activations,
                cp6_space_publication_v1.delivery_observations,cp6_space_publication_v1.delivery_events TO {role};
            """;
        await f.H.Db.Database.ExecuteSqlRawAsync(common);
        await f.H.Db.Database.ExecuteSqlRawAsync(grants);
        return role;
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_R1_warehouse_read_group_opens_intent_before_and_after_adoption()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var received = await Send(s, q);
        var role = await DeliveryReadGroup(f, true);
        var db = f.H.Db.Database;
        async Task<PublicationDeliveryResult> Read(Guid? operation)
        {
            await db.OpenConnectionAsync();
            try
            {
                var enter = $"SET ROLE {role}";
                await db.ExecuteSqlRawAsync(enter);
                Assert.Equal(role, await db.SqlQueryRaw<string>("""SELECT current_user::text AS "Value" """).SingleAsync());
                return await Query(s, received, operation);
            }
            finally
            {
                await db.ExecuteSqlRawAsync("RESET ROLE");
                await db.CloseConnectionAsync();
            }
        }
        Assert.True((await Read(null)).OriginalResultAvailable);
        var w = q.ConsumerLocator.WarehouseId;
        var warehouse = s.Receiver(TransportTicket(s, q));
        var command = AdoptionCommand(await warehouse.PrecheckAsync(w, received.WmsResult!.Plan.CanonicalId));
        var applied = await warehouse.CommandAsync(w, command);
        var fact = await Read(command.OperationId);
        Assert.Equal("APPLIED", fact.WmsAdoption);
        Assert.Equal(Journal.Encode(applied.Receipt), Journal.Encode(fact.WmsResult!.Receipt));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceDelivery_R1_space_events_journal_and_get_never_copy_personal_commands()
    {
        await using var f = await PrepareSeal(advanceLegacy: true);
        var s = await TransportSample(f);
        var q = await Activate(s);
        var received = await Send(s, q);
        var w = q.ConsumerLocator.WarehouseId;
        var warehouse = s.Receiver(TransportTicket(s, q));
        var adopt = AdoptionCommand(await warehouse.PrecheckAsync(w, received.WmsResult!.Plan.CanonicalId));
        var applied = await warehouse.CommandAsync(w, adopt);
        var progress = await Query(s, received, adopt.OperationId);
        var confirm = AdoptionCommand(applied);
        await warehouse.CommandAsync(w, confirm);
        var result = await Query(s, progress, confirm.OperationId);
        Assert.Equal("CONFIRMED", result.WmsResult!.PostCommit);
        foreach (var command in new[] { adopt, confirm })
            Assert.Equal(command, (await warehouse.OperationAsync(w, command.OperationId)).Command);
        var db = f.H.Db.Database;
        var settings = SpaceDesignSettings(f.H.Tenant, f.Input.SiteId);
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D");
        await using var host = await AuthenticationApiProcess.Start(db.GetConnectionString()!, settings);
        var actor = await Login(host, f.H);
        var peer = await DeliveryPeer(f.H);
        var other = await DocumentReviewerLogin(host, f.H, peer.User);
        var handoff = JsonSerializer.Deserialize<JsonElement>(await ResumeCall(host, other, $"deliveries/{q.DeliveryId:D}"));
        Assert.Equal("非本人，不披露", handoff.GetProperty("wmsResult").GetProperty("commandDisclosure").GetString());
        await db.OpenConnectionAsync();
        using var quoting = new NpgsqlCommandBuilder();
        var database = quoting.QuoteIdentifier(f.Database);
        var role = await DeliveryReadGroup(f, false);
        var events = "events_" + Guid.NewGuid().ToString("N");
        var grant = $"""
            CREATE ROLE {events} NOLOGIN;
            GRANT USAGE ON SCHEMA cp6_space_publication_v1 TO {events};
            GRANT SELECT ON cp6_space_publication_v1.delivery_events TO {events};
            ALTER DATABASE {database} SET role TO {role};
            SET ROLE {events}
            """;
        await db.ExecuteSqlRawAsync(grant);
        string[] bodies;
        try
        {
            bodies = await db.SqlQueryRaw<string>("""
                SELECT convert_from(body,'UTF8') AS "Value" FROM cp6_space_publication_v1.delivery_events
                  WHERE kind='OBSERVE' ORDER BY revision
                """).ToArrayAsync();
            using var request = OperationsRequest(actor, HttpMethod.Get, PublicationPath + $"deliveries/{q.DeliveryId:D}");
            using var response = await host.Send(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var text = await response.Content.ReadAsStringAsync();
            Assert.Contains("CONFIRMED", text);
            Assert.DoesNotContain("WMSA1:", text);
            Assert.DoesNotContain("executionRevision", text);
            var head = JsonSerializer.Deserialize<JsonElement>(
                await ResumeCall(host, actor, $"deliveries/{q.DeliveryId:D}?view=progress"));
            Assert.False(head.GetProperty("canRegister").GetBoolean());
            Assert.Empty(head.GetProperty("allowedSteps").EnumerateArray());
            Assert.Equal("CONFIRMED", head.GetProperty("current").GetProperty("wmsResult").GetProperty("postCommit").GetString());
            await ResumeCall(host, actor, ResumeLookup(q.DeliveryId, "absent"), HttpStatusCode.NotFound);
        }
        finally
        {
            var reset = $"RESET ROLE; ALTER DATABASE {database} RESET role";
            await db.ExecuteSqlRawAsync(reset);
            await db.CloseConnectionAsync();
        }
        Assert.Equal(3, bodies.Length);
        var copies = await db.SqlQueryRaw<string>("""
            SELECT convert_from(input_bytes,'UTF8') || convert_from(result_bytes,'UTF8') || audit_json::text AS "Value"
              FROM cp6_main_owner_v1.operations WHERE owner='Main.Space.DeliveryEvent.v1'
            """).ToArrayAsync();
        Assert.Equal(4, copies.Length);
        foreach (var bytes in bodies.Concat(copies))
        {
            Assert.DoesNotContain("WMSA1:", bytes);
            Assert.DoesNotContain("ExecutionRevision", bytes);
            Assert.DoesNotContain("\"Step\"", bytes);
        }
        foreach (var command in new[] { adopt, confirm })
        {
            Assert.Contains(bodies, text => text.Contains(command.OperationId.ToString("D")) &&
                text.Contains(Journal.Digest(Journal.Encode(command))));
        }
    }
}
