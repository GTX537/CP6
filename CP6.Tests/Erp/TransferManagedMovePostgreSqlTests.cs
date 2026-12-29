using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms.Transfer;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1010_B1_actions_require_current_authority_stage_and_issuer()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var service = f.Service(h);
        var v = await ApprovedManaged(service, f);
        var source = f.Command.Lines.Single().Route.SourceRef.Id;
        var signed = f.Rules.Rules[source];
        f.Rules.Rules[source] = signed with { Quantity = "31.00000000" };
        await ManagedFailure("TRANSFER_SOURCE_CHANGED", () => service.DecideManagedAsync(v.Id, "ALLOCATE",
            ManagedCommand(v, null, SelectRange(v, 0, 0, 20))));
        f.Rules.Rules[source] = signed;
        var allocated = (await service.DecideManagedAsync(v.Id, "ALLOCATE",
            ManagedCommand(v, null, SelectRange(v, 0, 0, 20)))).Request;
        var stage = Assert.Single(allocated.Stages);
        var issue = ManagedCommand(allocated, stage.Id);
        await ManagedFailure("TRANSFER_NOT_FOUND", () => service.DecideManagedAsync(v.Id, "ISSUE", issue));
        foreach (var action in new[] { "managed-issue", "managed-prepare", "managed-execute" })
            await EngineeringAction(h, "wms-transfer-request", action);
        await ManagedFailure("TRANSFER_NOT_FOUND", () => service.DecideManagedAsync(v.Id, "ISSUE",
            issue with { StageId = Guid.NewGuid() }));
        await ManagedFailure("TRANSFER_INSTRUCTION_UNAVAILABLE", () => service.DecideManagedAsync(v.Id, "ISSUE", issue));
        foreach (var action in new[] { "PREPARE", "EXECUTE" })
            await ManagedFailure("TRANSFER_STATE_CONFLICT", () => service.DecideManagedAsync(v.Id, action, issue));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => service.ManagedOperationAsync(issue.OperationId));
        Assert.Equal(allocated.Etag, (await service.ReadManagedAsync(v.Id)).Etag);
        Assert.False(await h.Db.StockTransactions.AnyAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_B1_forward_catalog_adds_actions_without_assigning_them()
    {
        await using var h = await Seed();
        Assert.Contains("20270106100000_TransferManagedMoveV1", await h.Db.Database.GetAppliedMigrationsAsync());
        var actions = new[] { "managed-issue", "managed-prepare", "managed-execute" };
        Assert.False(await h.Db.Sys_RoleActions.AnyAsync(x => actions.Contains(x.ActionCode)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_B1_migrate_preserves_managed_versions_and_every_earlier_original()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20270105100000_TransferManagedRequestV1");
        await using var h = await SeedForDatabase(database);
        var f = await ManagedSetup(h);
        var service = f.Service(h);
        var v = await ApprovedManaged(service, f);
        var before = await service.DecideManagedAsync(v.Id, "ALLOCATE",
            ManagedCommand(v, null, SelectRange(v, 0, 0, 20), SelectRange(v, 0, 20, 10)));
        var tables = new[] { "cp6_transfer_request_v1.managed_versions", "cp6_transfer_local_v1.budgets",
            "cp6_transfer_local_v1.demand_versions", "cp6_transfer_local_v1.bindings", "cp6_main_owner_v1.operations" };
        Task<string[]> Original() => h.Db.Database.SqlQueryRaw<string>(string.Join(" UNION ALL ", tables.Select(name =>
            $"""SELECT '{name}:' || encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') AS "Value" FROM {name} t""")))
            .OrderBy(x => x).ToArrayAsync();
        var rows = await Original();
        Assert.True(rows.Length > 8);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(rows, await Original());
        Assert.Equal(TransferJson(before), TransferJson(await service.ManagedOperationAsync(before.OperationId)));
        Assert.Equal(3, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM public."Sys_MenuAction" a JOIN public."Sys_Menus" m USING ("MenuId")
            WHERE a."TenantId"={h.Tenant} AND m."MenuKey"='wms-transfer-request'
              AND a."ActionCode" IN ('managed-issue','managed-prepare','managed-execute')
            """).SingleAsync());
        Assert.False(await h.Db.Sys_RoleActions.AnyAsync(x => x.ActionCode == "managed-issue" ||
            x.ActionCode == "managed-prepare" || x.ActionCode == "managed-execute"));
    }

    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task WP1010_B1_all_visited_pools_must_be_readable_even_for_a_disjoint_span()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var prior = await SingleAsync(f, "HISTORY");
            await prior.Post();
            var h = f.H;
            var root = f.Roots[0];
            var birth = await BirthAsync(f, root);
            var target = await TargetAsync(f, "CURRENT");
            var c = await PrepareMoveAsync(f, await MovePlanAsync(f,
                [new(birth, birth.Places.Single(), target, [new(root, "30", "40")])]));
            await h.Db.Locations.Where(l => l.LocationCd == "HISTORY").ExecuteUpdateAsync(s =>
                s.SetProperty(l => l.AreaCd, "B"));
            await h.Db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(g => g.AreaCd, "A"));
            Assert.Equal(404, (await NoChangeAsync(c)).Status);
            await h.Db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(g => g.AreaCd, "*"));
            Assert.Equal("SUCCEEDED", (await c.Post()).Status);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1010_B1_pending_withdrawal_blocks_until_expired_or_revoked()
        {
            var m = Assert.Single(await QualityMoves(false));
            await using var f = m.Fixture;
            var row = m.Row(await TargetAsync(f, "IQC-B1"), "3", "5");
            var c = await m.Prepare(row);
            var pending = await Freeze(m.Leaf, "WITHDRAW", [new("0", "40", "PENDING")]);
            await NoChangeAsync(c);
            foreach (var end in new[] { "EXPIRED", "REVOKED" })
            {
                m.Leaf.Evidence.WithdrawalState = end;
                var from = end == "EXPIRED" ? "6" : "8";
                var next = m.Row(row.To!, from, end == "EXPIRED" ? "7" : "9");
                var resumed = await m.Prepare(next);
                await AssertMoveUse(m, resumed, await resumed.Post(), next.Spans);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1010_B1_expired_commercial_allows_applied_but_not_revoked_qualification()
        {
            var m = Assert.Single(await PrepareQualityMoves(false, false, [], expiredCommercial: true));
            await using var f = m.Fixture;
            var row = m.Row(await TargetAsync(f, "IQC-B1"), "3", "5");
            var c = await m.Prepare(row);
            m.Leaf.Evidence.ChangedDecisionAuthority = true;
            await NoChangeAsync(c);
            m.Leaf.Evidence.ChangedDecisionAuthority = false;
            await AssertMoveUse(m, c, await c.Post(), row.Spans);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1010_B1_rejected_withdrawal_unblocks_the_same_plan()
        {
            var m = Assert.Single(await QualityMoves(false));
            await using var f = m.Fixture;
            var row = m.Row(await TargetAsync(f, "IQC-B1"), "3", "5");
            var c = await m.Prepare(row);
            var pending = await Freeze(m.Leaf, "WITHDRAW", [new("0", "40", "PENDING")]);
            await NoChangeAsync(c);
            var packet = pending.Packet!;
            await m.Leaf.Reviewer.ReviewPacketAsync(Guid.NewGuid(), m.Leaf.Task.Id, pending.Etag,
                new(pending.Revision, packet.Id, packet.Digest, "REJECTED", "核实撤回申请不成立"), default);
            await AssertMoveUse(m, c, await c.Post(), row.Spans);
        }
    }
}
