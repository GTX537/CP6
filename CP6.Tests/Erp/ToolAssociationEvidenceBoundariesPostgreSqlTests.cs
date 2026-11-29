using System.Data.Common;
using System.Net;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0506_forward_migration_preserves_legacy_originals_and_authority_without_inventing_round_evidence()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261128223000_EngineeringBomMaterialsV1");
        await using var h = await SeedForDatabase(database);
        var (command, _, _) = await AssociationSetup(h);
        var specification = (await Specifications(h).ReadAsync(command.Technical.Id)).Specification!;
        var plate = await h.Db.PlateMolds.AsNoTracking().SingleAsync(x => x.Id == command.Technical.Id);
        var subject = new ToolAssociationSubjectV1(h.Tenant, command.ProposalId, "1", command.Technical, specification.Source,
            plate.BaseCd, plate.WdPtnNo, plate.WdRev, command.Physical, specification.Requirements.ProductRef,
            command.Scope, command.Reason, null, h.User, DateTimeOffset.UtcNow);
        var body = EngineeringProductStoreV1.Encode(subject); var digest = EngineeringProductStoreV1.Digest(body);
        var round = Guid.NewGuid();
        var projection = new ToolAssociationProjectionV1(h.Tenant, subject.ProposalId, digest, "1", "1", "1", round,
            "PROPOSED", false, null, null, DateTimeOffset.UtcNow);
        ToolAssociationDecisionRefV1? engineering = null, physical = null;
        ToolAssociationResultV1 original;
        await using (var transaction = await h.Db.Database.BeginTransactionAsync())
        {
            // 按迁移前原 schema 构造合成历史；没有新 round/Inbox/application，不得补造当前证明。
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_tool_association_v1.proposals(tenant_id,proposal_id,physical_id,technical_id,body_bytes,body_digest)
                VALUES({h.Tenant},{subject.ProposalId},{subject.Physical.Id},{subject.Technical.Id},{body},{digest});
                INSERT INTO cp6_tool_association_v1.heads(tenant_id,proposal_id,physical_id,revision,state)
                VALUES({h.Tenant},{subject.ProposalId},{subject.Physical.Id},1,'PROPOSED');
                """);
            for (var revision = 1; revision <= 3; revision++)
            {
                if (revision > 1)
                {
                    var role = revision == 2 ? ToolAssociationStoreV1.EngineeringRole : ToolAssociationStoreV1.PhysicalRole;
                    var producer = revision == 2 ? ToolAssociationStoreV1.EngineeringOwner : ToolAssociationStoreV1.PhysicalOwner;
                    var decision = new ToolAssociationDecisionStoredV1(h.Tenant, subject.ProposalId, round, "1", digest, role,
                        producer, Guid.NewGuid(), "CONFIRM", "合成迁移前现场核实原件", h.User,
                        [new(revision == 2 ? "plm-tool-specification" : "wms-plate-mold", revision == 2 ? "instance-associate" : "engineering-link", "legacy-permission", "legacy-organization")], DateTimeOffset.UtcNow);
                    var decisionBytes = EngineeringProductStoreV1.Encode(decision); var decisionDigest = EngineeringProductStoreV1.Digest(decisionBytes);
                    await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO cp6_tool_association_v1.decisions(tenant_id,proposal_id,receipt_id,role,owner,round_id,subject_digest,body_bytes,body_digest)
                        VALUES({h.Tenant},{subject.ProposalId},{decision.Id},{role},{producer},{round},{digest},{decisionBytes},{decisionDigest})
                        """);
                    var reference = new ToolAssociationDecisionRefV1(producer, decision.Id, "1", decisionDigest);
                    if (revision == 2) engineering = reference; else physical = reference;
                    projection = projection with { Revision = revision.ToString(), State = revision == 3 ? "CONFIRMED" : "UNKNOWN",
                        EverConfirmed = revision == 3, Engineering = engineering, Physical = physical };
                    await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE cp6_tool_association_v1.heads SET revision={revision},state={projection.State}
                        WHERE tenant_id={h.Tenant} AND proposal_id={subject.ProposalId}
                        """);
                }
                var bytes = EngineeringProductStoreV1.Encode(projection); var hash = EngineeringProductStoreV1.Digest(bytes);
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_tool_association_v1.versions(tenant_id,proposal_id,revision,body_bytes,body_digest)
                    VALUES({h.Tenant},{subject.ProposalId},{revision},{bytes},{hash})
                    """);
            }
            original = new(command.OperationId, "TOOL_ASSOCIATION", command.Physical.Id, command.ProposalId, "3",
                EngineeringProductStoreV1.Digest(EngineeringProductStoreV1.Encode(projection)), true, "CONFIRMED", round, "1");
            await new MainOwnerOperationJournalV1(h.Db).Store(ToolAssociationStoreV1.Owner, "Main.ToolInstanceAssociation.commands.v1",
                original.OperationId, h.User, MainOwnerOperationJournalV1.Encode(command), original, [command.Physical.Id, command.ProposalId], new { fixture = "迁移前原件" }, default);
            await transaction.CommitAsync();
        }
        async Task<string[]> Snapshot() => await h.Db.Database.SqlQuery<string>($"""
            SELECT value AS "Value" FROM (
              SELECT 'proposal:'||encode(body_bytes,'hex') value FROM cp6_tool_association_v1.proposals WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'version:'||encode(body_bytes,'hex') FROM cp6_tool_association_v1.versions WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'decision:'||encode(body_bytes,'hex') FROM cp6_tool_association_v1.decisions WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'operation:'||to_jsonb(o)::text FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'grant:'||to_jsonb(a)::text FROM public."Sys_RoleAction" a WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT 'scope:'||to_jsonb(a)::text FROM public."Sys_RoleDataScope" a WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT 'field:'||to_jsonb(a)::text FROM public."Sys_RoleFieldPerm" a WHERE "TenantId"={h.Tenant}
            ) originals ORDER BY value
            """).ToArrayAsync();
        var before = await Snapshot(); await h.Db.Database.MigrateAsync(); Assert.Equal(before, await Snapshot());
        var owner = Associations(h); var after = await owner.ReadAsync(command.ProposalId);
        Assert.Equal("CONFIRMED", after.LastKnownState); Assert.Equal("UNKNOWN", after.State); Assert.True(after.EverConfirmed);
        Assert.Null(after.Application); Assert.Empty((await owner.EvidenceAsync(command.ProposalId)).Items);
        Assert.Equal(original, (await owner.OperationAsync(original.OperationId, false)).Result);
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_tool_association_v1.rounds WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        var renewed = await AssociationDecide(owner, true, after);
        Assert.False(renewed.Applied); Assert.Equal("STALE_OBSERVATION", renewed.Outcome);
        await AssociationDecide(owner, true, await owner.ReadAsync(command.ProposalId));
        await AssociationDecide(owner, false, await owner.ReadAsync(command.ProposalId));
        Assert.Equal("CONFIRMED", (await owner.ReadAsync(command.ProposalId)).State);
        var menu = await h.Db.Sys_Menus.Where(x => x.MenuKey == "plm-tool-specification").Select(x => x.MenuId).SingleAsync();
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu && x.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.OperationAsync(original.OperationId, false))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_evidence_HTTP_checks_current_reads_write_role_tenant_object_csrf_and_closed_input()
    {
        await using var h = await Seed(); var (command, etag, _) = await AssociationSetup(h); var owner = Associations(h);
        await owner.ProposeAsync(command.Physical.Id, etag, command);
        await AssociationDecide(owner, true, await owner.ReadAsync(command.ProposalId));
        var view = await owner.ReadAsync(command.ProposalId);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h); var path = $"/api/tool-associations/owner-v1/{command.ProposalId}/evidence";
        var input = new ToolAssociationRedeliveryV1(Guid.NewGuid(), Guid.NewGuid(), view.Engineering!);
        async Task Check(HttpMethod method, string url, object? body, HttpStatusCode expected, bool csrf = true)
        {
            using var response = await host.Send(OperationsRequest(cookies, method, url, body, csrf));
            Assert.True(response.StatusCode == expected, $"{method} {url}: {response.StatusCode}; {await OperationsFailure(response)}");
            if (expected == HttpStatusCode.OK) Assert.True(response.Headers.CacheControl!.NoStore);
        }
        await Check(HttpMethod.Get, path, null, HttpStatusCode.OK);
        await Check(HttpMethod.Get, path + "?page=0", null, HttpStatusCode.BadRequest);
        await Check(HttpMethod.Post, path + "/redeliver", input, HttpStatusCode.Forbidden, false);
        await Check(HttpMethod.Post, path + "/redeliver", new { input.OperationId, input.DeliveryId, input.Receipt, approved = true }, HttpStatusCode.BadRequest);
        await Check(HttpMethod.Post, path + "/redeliver", input with { Receipt = input.Receipt with { Owner = "Browser.SignedProof" } }, HttpStatusCode.BadRequest);
        await Check(HttpMethod.Post, path + "/redeliver", input with { Receipt = input.Receipt with { Id = Guid.NewGuid() } }, HttpStatusCode.NotFound);
        await Check(HttpMethod.Post, path + "/redeliver", input, HttpStatusCode.OK);
        var actionMenu = await h.Db.Sys_Menus.Where(x => x.MenuKey == "plm-tool-specification").Select(x => x.MenuId).SingleAsync();
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == actionMenu && x.ActionCode == "instance-associate").ExecuteDeleteAsync();
        await Check(HttpMethod.Post, path + "/redeliver", input, HttpStatusCode.OK);
        await Check(HttpMethod.Post, path + "/redeliver", input with { OperationId = Guid.NewGuid() }, HttpStatusCode.Forbidden);
        foreach (var resource in new[] { "wms-plate-mold", "plm-tool-specification", "erp-plate-mold", "plm-engineering-product" })
        {
            var menu = await h.Db.Sys_Menus.Where(x => x.MenuKey == resource).Select(x => x.MenuId).SingleAsync();
            await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu && x.ActionCode == "query").ExecuteDeleteAsync();
            await Check(HttpMethod.Get, path, null, HttpStatusCode.Forbidden);
            await Check(HttpMethod.Post, path + "/redeliver", input, HttpStatusCode.Forbidden);
            await EngineeringAction(h, resource, "query");
        }
        await using var other = await Seed(); await AssociationSetup(other); var otherCookies = await Login(host, other);
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            using var response = await host.Send(OperationsRequest(otherCookies, method, method == HttpMethod.Get ? path : path + "/redeliver", method == HttpMethod.Get ? null : input));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        await h.Db.Sys_RoleDataScopes.Where(x => x.ResourceKey == "erp-plate-mold").ExecuteUpdateAsync(x => x.SetProperty(v => v.ScopeType, 1));
        await h.Db.PlateMolds.Where(x => x.Id == command.Technical.Id).ExecuteUpdateAsync(x => x.SetProperty(v => v.Creator, "另一个责任人"));
        await Check(HttpMethod.Get, path, null, HttpStatusCode.Forbidden);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_inbox_round_and_application_are_immutable_and_missing_participant_fences_writes()
    {
        var database = await server.CreateIsolatedDatabaseAsync(); await using var h = await SeedForDatabase(database);
        var (command, etag, _) = await AssociationSetup(h); var owner = Associations(h);
        await owner.ProposeAsync(command.Physical.Id, etag, command);
        await AssociationDecide(owner, true, await owner.ReadAsync(command.ProposalId));
        await AssociationDecide(owner, false, await owner.ReadAsync(command.ProposalId));
        var view = await owner.ReadAsync(command.ProposalId);
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace,
              LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
            WHERE n.nspname='cp6_tool_association_v1' AND a.grantee=0 AND a.privilege_type='EXECUTE'
            """).SingleAsync());
        foreach (var table in new[] { "rounds", "native_evidence", "evidence_inbox", "applications" })
            Assert.Equal("23514", (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync(
                "UPDATE cp6_tool_association_v1." + table + " SET body_bytes=body_bytes"))).SqlState);
        await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_tool_association_v1.native_evidence DISABLE TRIGGER tool_evidence_validate");
        try
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RedeliverAsync(command.ProposalId, new(Guid.NewGuid(), Guid.NewGuid(), view.Engineering!)));
            Assert.Equal(503, error.Status); Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", error.Message);
        }
        finally { await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_tool_association_v1.native_evidence ENABLE TRIGGER tool_evidence_validate"); }
        Assert.Equal(view.Application, (await owner.ReadAsync(command.ProposalId)).Application);
        Assert.Equal(2, (await owner.EvidenceAsync(command.ProposalId)).Items.Length);
    }

    private sealed class ToolAssociationRollbackHook : DbTransactionInterceptor
    {
        internal Func<Task>? After;
        public override async Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        { var callback = After; After = null; if (callback != null) await callback(); }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0506_both_roles_retry_rechecks_revoked_peer_authority_and_never_applies_old_slots()
    {
        foreach (var engineeringFirst in new[] { true, false })
        {
            var hook = new ToolAssociationSqlHook(); var rollback = new ToolAssociationRollbackHook();
            await using var h = await Seed(hook, rollback); var (command, etag, _) = await AssociationSetup(h); var owner = Associations(h);
            await owner.ProposeAsync(command.Physical.Id, etag, command);
            await AssociationDecide(owner, engineeringFirst, await owner.ReadAsync(command.ProposalId));
            var before = await owner.ReadAsync(command.ProposalId);
            hook.Before = async sql =>
            {
                if (!sql.CommandText.Contains("INSERT INTO cp6_tool_association_v1.applications")) return;
                hook.Before = null; await RaiseToolSerialization(sql);
            };
            rollback.After = async () =>
            {
                await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
                var resource = engineeringFirst ? "plm-tool-specification" : "wms-plate-mold";
                var action = engineeringFirst ? "instance-associate" : "engineering-link";
                var menu = await peer.Sys_Menus.Where(x => x.MenuKey == resource).Select(x => x.MenuId).SingleAsync();
                await peer.Sys_RoleActions.Where(x => x.MenuId == menu && x.ActionCode == action).ExecuteDeleteAsync();
            };
            var result = await AssociationDecide(owner, !engineeringFirst, before);
            Assert.Null(hook.Before); Assert.Null(rollback.After); Assert.False(result.Applied); Assert.Null(result.Application);
            Assert.Equal("STALE_OBSERVATION", result.Outcome);
            var after = await owner.ReadAsync(command.ProposalId);
            Assert.Equal("2", after.Generation); Assert.Equal("UNKNOWN", after.State); Assert.Null(after.Engineering); Assert.Null(after.Physical);
            Assert.Single((await owner.EvidenceAsync(command.ProposalId)).Items);
        }
    }
}
