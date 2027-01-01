using System.Data.Common;
using System.Net;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Transfer;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_versions_are_separate_from_native_posting()
    {
        await using var h = await Seed();
        var f = await TransferRequestSetup(h);
        var old = await Requests(h, f.Options).CreateAsync(f.Create);
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_transfer_request_v1.managed_versions') IS NOT NULL AS "Value"
            """).SingleAsync());
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_transfer_request_v1.managed_versions
                WHERE tenant_id={h.Tenant} AND id={old.Request.Id}) AS "Value"
            """).SingleAsync());
    }

    // 隔离库只模拟业务规则的外部签发。产品、换算、仓位、权限、审批、份额和原件均走产品入口。
    private sealed class SimulatedTransferRules : ITransferManagedRulesV1
    {
        internal readonly Dictionary<Guid, TransferManagedRuleV1> Rules = [];
        public Task<TransferManagedRuleV1?> CurrentAsync(CP6.Core.EFDbContext.CP6Context db,
            OperationsAccessV1 reader, Guid id, CancellationToken ct)
        {
            Assert.True(reader.OwnsContext(db));
            Assert.NotNull(db.Database.CurrentTransaction);
            return Task.FromResult(Rules.GetValueOrDefault(id));
        }
    }

    private sealed record ManagedFixture(TransferFixture Native, TransferManagedCreateV1 Command, SimulatedTransferRules Rules)
    {
        internal TransferRequestOwnerV1 Service(Harness h) =>
            new(h.Db, InventoryIdentityAuthority(h, managed: true), ScopeFence(h), Options.Create(TransferOptions()), Options.Create(Native.Options),
                new("DEMO"), TransferSources(h), new(h.Db, new WmsSequenceService(h.Db))) { ManagedRules = Rules };
        internal TransferRequestOwnerV1 Approver => Service(Native.Reviewer);
    }

    private async Task<ManagedFixture> ManagedSetup(Harness h, int count = 1)
    {
        var f = await TransferRequestSetup(h);
        foreach (var action in new[] { "managed-stage", "managed-stop", "managed-confirm", "prepare" })
            await EngineeringAction(h, "wms-transfer-request", action);
        await EngineeringAction(h, "wms-stock", "query");
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "wms-stock", ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var input = f.Create.Lines.Single();
        var current = await TransferSources(h).ReadAsync(input.ProductCatalogueRef);
        var unit = current.Product.BaseUomRef;
        var product = await h.Db.ProductMasters.Where(x => x.Id == current.Product.ProductRef.Id).Select(x => x.ProductCd).SingleAsync();
        var profile = await Units(h).ReadAsync(Guid.Parse(unit.Id), null);
        var transit = new Location { WarehouseCd = "TR1", LocationCd = "TRANSIT", LocationName = "模拟在途库位", AreaCd = "C" };
        h.Db.Locations.Add(transit);
        var rules = new SimulatedTransferRules();
        var lines = new List<TransferManagedLineInputV1>();
        var wh = f.Options.WarehouseSites.Single();
        for (var i = 0; i < count; i++)
        {
            var lot = $"LOT-{i}";
            var stock = new Stock { WarehouseCd = "TR1", LocationCd = "FROM", ProductCd = product, LotNo = lot,
                UnitCd = profile.Profile.Code, PhysicalQty = 100, AvailableQty = 100, OwnerType = "SELF", QcStatus = StockQcStatus.Passed,
                UnitPrice = 1.2345m, ReceiveDate = new DateTime(2026, 10, 1), Creator = "price-owner" };
            h.Db.Stocks.Add(stock);
            var root = Guid.NewGuid();
            TransferCoordinateV1 Coord(Guid location) => new(wh.SiteId, wh.WarehouseId, location, root, lot, unit);
            var origin = new EngineeringSourceRefV1("WMS_TRANSFER", Guid.NewGuid(), "1", new string('a', 64));
            var route = new TransferManagedRouteV1(origin, stock.Id, "80.00000000", "50.00000000",
                Coord(input.SourceLocationId), Coord(input.DestinationLocationId), Coord(transit.Id));
            var line = input with { ClientLineKey = $"行-{i:D3}", InputQuantity = "30.00000000" };
            lines.Add(new(line, route));
            rules.Rules.Add(origin.Id, new(h.Tenant, new(ScopeEnvironment, "SIMULATION", TransferSandbox),
                "LOCAL", route, line.ProductCatalogueRef, "30.00000000", [stock.Id], DateTimeOffset.UtcNow.AddHours(1)));
        }
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        return new(f, new(Guid.NewGuid(), "正式草稿", null, [..lines], "模拟本地来源"), rules);
    }

    private static TransferManagedDecisionV1 ManagedCommand(TransferManagedViewV1 v, Guid? stage = null,
        params TransferStageSelectionV1[] lines) =>
        new(Guid.NewGuid(), v.Revision, v.Etag, v.ContentDigest, "核实本地调拨", stage, lines);
    private static TransferStageSelectionV1 SelectRange(TransferManagedViewV1 v, int line, int from, int quantity) =>
        new(v.Lines[line].Request.Id, v.Lines[line].Route.StockId, $"{from}.00000000", $"{quantity}.00000000");
    private static async Task<TransferManagedViewV1> ApprovedManaged(TransferRequestOwnerV1 owner, ManagedFixture f)
    {
        var draft = (await owner.CreateManagedAsync(f.Command)).Request;
        var submitted = (await owner.DecideManagedAsync(draft.Id, "SUBMIT", ManagedCommand(draft))).Request;
        await ManagedFailure("TRANSFER_INDEPENDENT_APPROVER_REQUIRED", () =>
            owner.DecideManagedAsync(draft.Id, "APPROVE", ManagedCommand(submitted)));
        return (await f.Approver.DecideManagedAsync(draft.Id, "APPROVE", ManagedCommand(submitted))).Request;
    }
    private static async Task ManagedFailure(string expected, Func<Task> call)
    {
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(call);
        Assert.Equal(expected, error.Message);
        if (expected == "TRANSFER_NOT_FOUND") Assert.Equal(404, error.Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_unknown_holds_nonzero_demand_until_independent_confirmation()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var o = f.Service(h);
        var v = await ApprovedManaged(o, f);
        Assert.Equal("APPROVED", v.State);
        Assert.Contains("80.00000000", v.Lines[0].Request.BindingOriginalJson);
        async Task<TransferManagedViewV1> Decide(string action, TransferManagedDecisionV1 c) =>
            (await o.DecideManagedAsync(v.Id, action, c)).Request;
        var select = SelectRange(v, 0, 0, 20);
        v = await Decide("ALLOCATE", ManagedCommand(v, null, select));
        var first = Assert.Single(v.Stages);
        var piece = Assert.Single(first.Lines);
        Assert.Equal(("80.00000000", "100.00000000", "50.00000000", "70.00000000"),
            (piece.DemandFrom, piece.DemandTo, piece.RootFrom, piece.RootTo));
        v = await Decide("MARK_UNKNOWN", ManagedCommand(v, first.Id));
        await ManagedFailure("TRANSFER_REQUEST_RANGE_UNAVAILABLE", () => Decide("ALLOCATE", ManagedCommand(v, null, select)));
        await ManagedFailure("TRANSFER_STAGE_UNKNOWN", () => Decide("STOP_STAGE", ManagedCommand(v, first.Id)));
        v = await Decide("ALLOCATE", ManagedCommand(v, null, SelectRange(v, 0, 20, 10)));
        Assert.Equal(("10.00000000", "0.00000000", "20.00000000"), (v.Allocated, v.Completed, v.Unknown));
        await ManagedFailure("TRANSFER_INDEPENDENT_CONFIRMATION_REQUIRED", () => Decide("NO_EFFECT", ManagedCommand(v, first.Id)));
        v = (await f.Approver.DecideManagedAsync(v.Id, "NO_EFFECT", ManagedCommand(v, first.Id))).Request;
        v = await Decide("ALLOCATE", ManagedCommand(v, null, select));
        Assert.Equal("30.00000000", v.Allocated);
        v = await Decide("STOP_STAGE", ManagedCommand(v, v.Stages.Last().Id));
        Assert.Equal("10.00000000", v.Allocated);
        v = await Decide("STOP", ManagedCommand(v));
        Assert.Equal("CLOSED", v.State);
        Assert.Equal("0.00000000", v.Allocated);
        Assert.Equal("CLOSED", await h.Db.Database.SqlQuery<string>($"""
            SELECT state AS "Value" FROM cp6_transfer_local_v1.bindings WHERE tenant_id={h.Tenant} AND request_id={v.Id}
            """).SingleAsync());
        Assert.False(await h.Db.StockTransactions.AnyAsync());
        Assert.Equal(100m, await h.Db.Stocks.SumAsync(x => x.PhysicalQty));
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant}""").SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_two_roots_fail_together_and_unknown_blocks_request_stop_release()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h, 2);
        var o = f.Service(h);
        var v = await ApprovedManaged(o, f);
        var a = SelectRange(v, 0, 0, 20);
        var b = SelectRange(v, 1, 15, 16);
        var bad = ManagedCommand(v, null, a, b);
        await ManagedFailure("TRANSFER_REQUEST_RANGE_UNAVAILABLE", () => o.DecideManagedAsync(v.Id, "ALLOCATE", bad));
        Assert.Empty((await o.ReadManagedAsync(v.Id)).Stages);
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(bad.OperationId));
        var both = ManagedCommand(v, null, SelectRange(v, 1, 20, 10), a);
        v = (await o.DecideManagedAsync(v.Id, "ALLOCATE", both)).Request;
        var stage = Assert.Single(v.Stages);
        Assert.Equal(2, stage.Lines.Length);
        v = (await o.DecideManagedAsync(v.Id, "MARK_UNKNOWN", ManagedCommand(v, stage.Id))).Request;
        v = (await o.DecideManagedAsync(v.Id, "STOP", ManagedCommand(v))).Request;
        Assert.Equal(("STOPPING", "30.00000000"), (v.State, v.Unknown));
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_transfer_local_v1.bindings WHERE tenant_id={h.Tenant} AND state='ACTIVE'
            """).SingleAsync());
        await ManagedFailure("TRANSFER_STATE_CONFLICT", () => o.DecideManagedAsync(v.Id, "ALLOCATE", ManagedCommand(v, null, a)));
        v = (await f.Approver.DecideManagedAsync(v.Id, "NO_EFFECT", ManagedCommand(v, stage.Id))).Request;
        Assert.Equal("CLOSED", v.State);
        Assert.False(await h.Db.StockTransactions.AnyAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_concurrent_aliases_keep_original_201_and_refuse_conflicting_reuse()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var first = f.Service(h);
        var second = f.Service(h with { Db = other });
        var alias = f.Command with { OperationId = Guid.NewGuid() };
        var results = await Task.WhenAll(first.CreateManagedAsync(f.Command), second.CreateManagedAsync(alias));
        var original = results[0];
        Assert.Equal(TransferJson(original), TransferJson(results[1]));
        var changed = (await first.DecideManagedAsync(original.Request.Id, "SUBMIT", ManagedCommand(original.Request))).Request;
        Assert.Equal("SUBMITTED", changed.State);
        foreach (var c in new[] { f.Command, alias, alias with { OperationId = Guid.NewGuid() } })
        {
            Assert.Equal(TransferJson(original), TransferJson(await second.CreateManagedAsync(c)));
            Assert.Equal(TransferJson(original), TransferJson(await first.ManagedOperationAsync(c.OperationId)));
            await ManagedFailure("ORIGINAL_OPERATION_INPUT_CONFLICT", () => first.CreateManagedAsync(c with { Reason = "另一份申请" }));
        }
        await ManagedFailure("TRANSFER_DRAFT_CONFLICT", () => second.CreateManagedAsync(alias with { OperationId = Guid.NewGuid(), Reason = "更改" }));
        await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => second.CreateManagedAsync(alias with { OperationId = Guid.NewGuid(), DraftKey = "重复占用" }));
        Assert.Single(await h.Db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM cp6_transfer_request_v1.managed_versions WHERE tenant_id={h.Tenant} AND revision=1
            """).ToArrayAsync());
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT count(*)=1 AS "Value" FROM cp6_transfer_local_v1.bindings WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        await ManagedFailure("TRANSFER_REQUEST_NOT_FOUND", () => first.PrepareStageAsync(changed.Id,
            new(Guid.NewGuid(), changed.Revision, changed.Etag, changed.ContentDigest, "设备", "扫描",
                [SelectRange(changed, 0, 0, 1)], "不能从旧路执行")));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_coordinates_and_material_links_are_checked_before_any_write()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var o = f.Service(h);
        var input = f.Command.Lines[0];
        var r = input.Route;
        var original = f.Rules.Rules[r.SourceRef.Id];
        var unit = r.Origin.Unit;
        var upper = JsonSerializer.Deserialize<TransferManagedCreateV1>(
            TransferJson(f.Command).Replace(r.Origin.RootId.ToString(), r.Origin.RootId.ToString().ToUpperInvariant()))!;
        Assert.Equal(r, upper.Lines[0].Route);
        foreach (var mutate in new Func<TransferCoordinateV1, TransferCoordinateV1>[] {
            c => c with { Lot = "其他批次" }, c => c with { RootId = Guid.NewGuid() },
            c => c with { Unit = unit with { Version = "2" } }, c => c with { SiteId = Guid.NewGuid() },
            c => c with { WarehouseId = Guid.NewGuid() }, c => c with { LocationId = Guid.NewGuid() } })
        foreach (var changed in new[] { r with { Origin = mutate(r.Origin) }, r with { Destination = mutate(r.Destination) },
            r with { Transit = mutate(r.Transit) } })
            await ManagedFailure("TRANSFER_COORDINATE_MISMATCH", () =>
                o.CreateManagedAsync(f.Command with { Lines = [input with { Route = changed }] }));
        foreach (var reference in new[] { r.SourceRef with { Owner = "PLANNING" }, r.SourceRef with { Id = Guid.Empty },
            r.SourceRef with { Version = "" }, r.SourceRef with { Digest = null! }, null })
            await ManagedFailure("TRANSFER_REFERENCE_INVALID", () => o.CreateManagedAsync(f.Command with {
                Lines = [input with { Route = r with { SourceRef = reference! } }] }));
        await ManagedFailure("TRANSFER_SOURCE_UNAVAILABLE", () => Requests(h, f.Native.Options).CreateManagedAsync(f.Command));
        foreach (var kind in new[] { "WO", "MATERIAL_OBLIGATION", "MAT_ISSUE", "MAT_RETURN" })
        {
            var link = new MatEvidence(new("MES_MAT", "原始批次/领退料/8", "0012"), new string('b', 64));
            f.Rules.Rules[r.SourceRef.Id] = original with { Kind = kind, MatLink = link };
            Assert.Equal(link, await o.ReadManagedMatLinkAsync(r.SourceRef.Id));
            await ManagedFailure("TRANSFER_MAT_REFERENCE_ONLY", () => o.CreateManagedAsync(f.Command));
        }
        f.Rules.Rules[r.SourceRef.Id] = original with { ValidUntil = DateTimeOffset.UtcNow.AddMinutes(-1) };
        await ManagedFailure("TRANSFER_RULE_EXPIRED", () => o.CreateManagedAsync(f.Command));
        f.Rules.Rules[r.SourceRef.Id] = original;
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_transfer_local_v1.budgets WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        var created = (await o.CreateManagedAsync(upper)).Request;
        Assert.Equal(r, created.Lines.Single().Route);
        Assert.False(await h.Db.StockTransactions.AnyAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_lost_ack_retry_and_final_revocation_leave_only_committed_originals()
    {
        var hook = new StartWriteHook();
        var fault = new CommitFault();
        await using var h = await Seed(hook, fault);
        var f = await ManagedSetup(h);
        var o = f.Service(h);
        var attempts = 0;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_transfer_request_v1.managed_versions", StringComparison.Ordinal)) return;
            if (++attempts != 1) return;
            await using var abort = command.Connection!.CreateCommand();
            abort.Transaction = command.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE EXCEPTION USING ERRCODE='40001'; END $$";
            await abort.ExecuteNonQueryAsync();
        };
        fault.Armed = true;
        await ManagedFailure("OPERATIONS_OUTCOME_UNKNOWN", () => o.CreateManagedAsync(f.Command));
        Assert.Equal(2, attempts);
        var found = await o.ManagedOperationAsync(f.Command.OperationId);
        Assert.Equal(TransferJson(found), TransferJson(await o.CreateManagedAsync(f.Command)));
        var v = found.Request;
        var submitted = ManagedCommand(v);
        var changed = false;
        hook.Before = command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal))
                return Task.CompletedTask;
            var id = v.Lines.Single().Route.SourceRef.Id;
            f.Rules.Rules[id] = f.Rules.Rules[id] with { ValidUntil = DateTimeOffset.UtcNow.AddSeconds(-1) };
            changed = true;
            return Task.CompletedTask;
        };
        await ManagedFailure("TRANSFER_RULE_EXPIRED", () => o.DecideManagedAsync(v.Id, "SUBMIT", submitted));
        Assert.True(changed);
        hook.Before = null;
        Assert.Equal("DRAFT", (await o.ReadManagedAsync(v.Id)).State);
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(submitted.OperationId));
        Assert.Equal(TransferJson(found), TransferJson(await o.ManagedOperationAsync(f.Command.OperationId)));
        await RevokeTransferAction(h, "wms-transfer-request", "query");
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(f.Command.OperationId));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(Guid.NewGuid()));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.CreateManagedAsync(f.Command with { Reason = "不同正文" }));
    }

    [TenantManagementPostgresTheory]
    [InlineData("wms-transfer-request", false)]
    [InlineData("wms-stock", false)]
    [InlineData("stock-scope", false)]
    [InlineData("stock-scope", true)]
    public async Task WP1010_managed_approver_read_access_is_required_for_allocation_and_commit(string revoked, bool atCommit)
    {
        var hook = new StartWriteHook();
        var read = new CommandHook();
        await using var h = await Seed(hook, read);
        var f = await ManagedSetup(h);
        var db = h.Db;
        const int role = 73;
        db.Sys_Roles.Add(new() { RoleId = role, RoleName = "独立调拨批准人" });
        foreach (var grant in await db.Sys_RoleActions.AsNoTracking().Where(x => x.RoleId == 72).ToArrayAsync())
            db.Sys_RoleActions.Add(new() { RoleId = role, MenuId = grant.MenuId, ActionCode = grant.ActionCode });
        foreach (var scope in await db.Sys_RoleDataScopes.AsNoTracking().Where(x => x.RoleId == 72).ToArrayAsync())
            db.Sys_RoleDataScopes.Add(new() { RoleId = role, ResourceKey = scope.ResourceKey, ScopeType = scope.ScopeType });
        db.WmsRoleScopes.Add(new() { RoleId = role, WarehouseCd = "TR1", AreaCd = "*" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.Sys_Users.Where(x => x.Id == f.Native.Reviewer.User)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RoleId, role)));

        var owner = f.Service(h);
        var v = await ApprovedManaged(owner, f);
        var cmd = ManagedCommand(v, null, SelectRange(v, 0, 0, 20));
        var stockScope = db.Sys_RoleDataScopes.Where(x => x.RoleId == role && x.ResourceKey == "wms-stock");
        var injected = false;
        int? menu = null;
        if (atCommit)
        {
            // 等日志已写入，再在批准人的库存权限复读处收窄范围，避免仅由公共租约变化挡住。
            var journal = false;
            hook.Before = command =>
            {
                journal |= command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal);
                return Task.CompletedTask;
            };
            read.Before = async command =>
            {
                if (!journal || !command.Parameters.Contains("field_subject") || !command.Parameters.Contains("field_resource")
                    || !Equals(command.Parameters["field_subject"].Value, f.Native.Reviewer.User)
                    || !Equals(command.Parameters["field_resource"].Value, "wms-stock")) return;
                read.Before = null;
                await using var revoke = command.Connection!.CreateCommand();
                revoke.Transaction = command.Transaction;
                revoke.CommandText = """
                    UPDATE public."Sys_RoleDataScope" SET "ScopeType"=1
                    WHERE "TenantId"=@tenant AND "RoleId"=73 AND "ResourceKey"='wms-stock'
                    """;
                revoke.Parameters.Add(new NpgsqlParameter("tenant", h.Tenant));
                Assert.Equal(1, await revoke.ExecuteNonQueryAsync());
                injected = true;
            };
        }
        else if (revoked == "stock-scope")
            Assert.Equal(1, await stockScope.ExecuteUpdateAsync(s => s.SetProperty(x => x.ScopeType, 1)));
        else
        {
            menu = await db.Sys_Menus.Where(x => x.MenuKey == revoked).Select(x => x.MenuId).SingleAsync();
            Assert.Equal(1, await db.Sys_RoleActions.Where(x => x.RoleId == role && x.MenuId == menu && x.ActionCode == "query")
                .ExecuteDeleteAsync());
        }
        if (!atCommit) await ManagedFailure("TRANSFER_NOT_FOUND", () => f.Approver.ReadManagedAsync(v.Id));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => owner.DecideManagedAsync(v.Id, "ALLOCATE", cmd));
        hook.Before = null;
        Assert.Equal(atCommit, injected);
        var unchanged = await owner.ReadManagedAsync(v.Id);
        Assert.Equal(v.Revision, unchanged.Revision);
        Assert.Empty(unchanged.Stages);
        Assert.False(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations
                WHERE tenant_id={h.Tenant} AND operation_id={cmd.OperationId}) AS "Value"
            """).SingleAsync());
        await ManagedFailure("TRANSFER_NOT_FOUND", () => owner.ManagedOperationAsync(cmd.OperationId));
        if (menu is int id)
        {
            db.Sys_RoleActions.Add(new() { RoleId = role, MenuId = id, ActionCode = "query" });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        else if (!atCommit)
            Assert.Equal(1, await stockScope.ExecuteUpdateAsync(s => s.SetProperty(x => x.ScopeType, 5)));
        Assert.Equal(v.Id, (await f.Approver.ReadManagedAsync(v.Id)).Id);
        var retried = await owner.DecideManagedAsync(v.Id, "ALLOCATE", cmd);
        Assert.Single(retried.Request.Stages);
        Assert.Equal(TransferJson(retried), TransferJson(await owner.ManagedOperationAsync(cmd.OperationId)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_unit_id_value_is_stable_across_issuer_creation_and_alias_replay()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var owner = f.Service(h);
        var line = f.Command.Lines.Single();
        var route = line.Route;
        var unit = route.Origin.Unit;
        TransferManagedCreateV1 WithUnit(InventoryCodeRefV1 u) => f.Command with
        {
            Lines = [line with { Route = route with
            {
                Origin = route.Origin with { Unit = u }, Destination = route.Destination with { Unit = u },
                Transit = route.Transit with { Unit = u }
            } }]
        };
        var upper = WithUnit(unit with { Id = unit.Id.ToUpperInvariant() });
        Assert.NotEqual(unit.Id, upper.Lines[0].Route.Origin.Unit.Id);
        var changed = new[] { unit with { Id = Guid.NewGuid().ToString("D") }, unit with { Version = unit.Version + "0" },
            unit with { Id = Guid.Parse(unit.Id).ToString("N") }, unit with { Id = " " + unit.Id } };
        foreach (var other in changed)
            await ManagedFailure("TRANSFER_COORDINATE_MISMATCH", () => owner.CreateManagedAsync(WithUnit(other)));
        var created = await owner.CreateManagedAsync(upper);
        Assert.Equal(route, created.Request.Lines.Single().Route);
        var rule = f.Rules.Rules[route.SourceRef.Id];
        f.Rules.Rules[route.SourceRef.Id] = rule with { Route = upper.Lines[0].Route };
        await owner.DecideManagedAsync(created.Request.Id, "SUBMIT", ManagedCommand(created.Request));
        var alias = f.Command with { OperationId = Guid.NewGuid() };
        foreach (var replay in new[] { f.Command, alias, upper with { OperationId = alias.OperationId } })
            Assert.Equal(TransferJson(created), TransferJson(await owner.CreateManagedAsync(replay)));
        Assert.Equal(TransferJson(created), TransferJson(await owner.ManagedOperationAsync(alias.OperationId)));
        foreach (var other in changed)
        {
            await ManagedFailure("ORIGINAL_OPERATION_INPUT_CONFLICT", () => owner.CreateManagedAsync(WithUnit(other)));
            await ManagedFailure("TRANSFER_DRAFT_CONFLICT", () =>
                owner.CreateManagedAsync(WithUnit(other) with { OperationId = Guid.NewGuid() }));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_concurrent_demands_only_one_can_allocate_the_same_root_range()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var first = f.Service(h);
        var a = await ApprovedManaged(first, f);
        var line = f.Command.Lines.Single();
        var source = line.Route.SourceRef;
        var route = line.Route with { SourceRef = source with { Id = Guid.NewGuid() } };
        f.Rules.Rules.Add(route.SourceRef.Id, f.Rules.Rules[source.Id] with { Route = route });
        var b = await ApprovedManaged(first, f with { Command = f.Command with
        {
            OperationId = Guid.NewGuid(), DraftKey = "并发的另一需求", Lines = [line with { Route = route }]
        } });
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        Assert.NotEqual(((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
            ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID);
        var second = f.Service(h with { Db = other });
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Allocate(TransferRequestOwnerV1 owner, TransferManagedViewV1 view)
        {
            var cmd = ManagedCommand(view, null, SelectRange(view, 0, 0, 20));
            await start.Task;
            try
            {
                var result = await owner.DecideManagedAsync(view.Id, "ALLOCATE", cmd);
                Assert.Equal("20.00000000", result.Request.Allocated);
                return true;
            }
            catch (OrderPriceCorrectionException ex) when (ex.Status == 409 && ex.Message == "TRANSFER_REQUEST_RANGE_UNAVAILABLE")
            {
                await ManagedFailure("TRANSFER_NOT_FOUND", () => owner.ManagedOperationAsync(cmd.OperationId));
                return false;
            }
        }
        var both = Task.WhenAll(Allocate(first, a), Allocate(second, b));
        start.SetResult();
        Assert.Single(await both, won => won);
        var stage = Assert.Single((await first.ReadManagedAsync(a.Id)).Stages.Concat((await second.ReadManagedAsync(b.Id)).Stages));
        var piece = Assert.Single(stage.Lines);
        Assert.Equal(route.Origin.RootId, piece.RootId);
        Assert.Equal(("50.00000000", "70.00000000"), (piece.RootFrom, piece.RootTo));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_exact_etags_source_rollback_and_revoked_approval()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var f = await ManagedSetup(h, 2);
        var o = f.Service(h);
        var one = f.Command with { Lines = [f.Command.Lines[0]] };
        var two = f.Command with { OperationId = Guid.NewGuid(), DraftKey = "其他对象", Lines = [f.Command.Lines[1]] };
        var a = (await o.CreateManagedAsync(one)).Request;
        var b = (await o.CreateManagedAsync(two)).Request;
        foreach (var wrong in new[] { a.Etag, "W/" + b.Etag, b.Etag + "," + b.Etag, "*" })
            await ManagedFailure("TRANSFER_REQUEST_CHANGED", () =>
                o.DecideManagedAsync(b.Id, "SUBMIT", ManagedCommand(b) with { Etag = wrong }));
        b = (await o.DecideManagedAsync(b.Id, "SUBMIT", ManagedCommand(b))).Request;
        b = (await f.Approver.DecideManagedAsync(b.Id, "APPROVE", ManagedCommand(b))).Request;
        await RevokeTransferAction(h, "wms-transfer-request", "approve");
        await ManagedFailure("TRANSFER_NOT_FOUND", () =>
            o.DecideManagedAsync(b.Id, "ALLOCATE", ManagedCommand(b, null, SelectRange(b, 0, 0, 2))));
        Assert.Empty((await o.ReadManagedAsync(b.Id)).Stages);
        var injected = false;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal)) return;
            injected = true;
            await using var revoke = command.Connection!.CreateCommand();
            revoke.Transaction = command.Transaction;
            revoke.CommandText = """
                UPDATE public."Sys_Menus" SET "Enable"=false WHERE "MenuKey"='wms-transfer-request'
                """;
            await revoke.ExecuteNonQueryAsync();
        };
        var submit = ManagedCommand(a);
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.DecideManagedAsync(a.Id, "SUBMIT", submit));
        hook.Before = null;
        Assert.True(injected);
        Assert.Equal("DRAFT", (await o.ReadManagedAsync(a.Id)).State);
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(submit.OperationId));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_http_recovery_hides_missing_foreign_and_revoked_identically()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var original = await f.Service(h).CreateManagedAsync(f.Command);
        var edit = EditDraft(original.Request, f.Command.Lines);
        var equal = await f.Service(h).EditManagedAsync(original.Request.Id, edit);
        var settings = await DocumentHostSettings(new());
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        settings["TransferEnvironment__Mode"] = "SIMULATION";
        settings["TransferEnvironment__SandboxScopeId"] = TransferSandbox.ToString();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings);
        var cookies = await Login(host, h);
        const string root = "/api/wms/transfer/v1/";
        var operation = "operations/" + f.Command.OperationId;
        var request = "requests/" + original.Request.Id;
        async Task<byte[]> Hidden(string route)
        {
            using var r = await host.Send(OperationsRequest(cookies, HttpMethod.Get, root + route));
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.True(r.Headers.CacheControl?.NoStore);
            return await r.Content.ReadAsByteArrayAsync();
        }
        using (var invalid = OperationsRequest(cookies, HttpMethod.Post, root + "requests", f.Command))
        {
            invalid.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
            using var rejected = await host.Send(invalid);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.True(rejected.Headers.CacheControl?.NoStore);
        }
        using var message = OperationsRequest(cookies, HttpMethod.Post, root + "requests", f.Command);
        message.Headers.Add("Idempotency-Key", f.Command.OperationId.ToString("D"));
        using (var replay = await host.Send(message))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.Equal(original.Request.Etag, replay.Headers.ETag?.ToString());
            var body201 = await JsonSerializer.DeserializeAsync<TransferManagedResultV1>(
                await replay.Content.ReadAsStreamAsync(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.Equal(TransferJson(original), TransferJson(Assert.IsType<TransferManagedResultV1>(body201)));
        }
        var submit = ManagedCommand(original.Request);
        foreach (var (action, payload) in new[] { ("SUBMIT", (object)edit), ("EDIT", (object)submit) })
        {
            using var mismatch = OperationsRequest(cookies, HttpMethod.Post, root + request + "/decisions/" + action, payload);
            mismatch.Headers.Add("Idempotency-Key", (action == "EDIT" ? submit.OperationId : edit.OperationId).ToString("D"));
            mismatch.Headers.IfMatch.ParseAdd(original.Request.Etag);
            using var rejection = await host.Send(mismatch);
            Assert.Equal(HttpStatusCode.BadRequest, rejection.StatusCode);
        }
        using var wrong = OperationsRequest(cookies, HttpMethod.Post, root + request + "/decisions/SUBMIT", submit);
        wrong.Headers.Add("Idempotency-Key", submit.OperationId.ToString("D"));
        wrong.Headers.IfMatch.ParseAdd("*");
        using (var rejected = await host.Send(wrong))
            Assert.Equal(HttpStatusCode.PreconditionFailed, rejected.StatusCode);
        var body = await Hidden("operations/" + Guid.NewGuid());
        async Task<byte[]> Edit(TransferManagedEditV1 command, string[] tags, HttpStatusCode status)
        {
            using var m = OperationsRequest(cookies, HttpMethod.Post, root + request + "/decisions/EDIT", command);
            m.Headers.Add("Idempotency-Key", command.OperationId.ToString("D"));
            if (tags.Length > 0) m.Headers.TryAddWithoutValidation("If-Match", tags);
            using var response = await host.Send(m);
            Assert.Equal(status, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }
        await Edit(edit, [], (HttpStatusCode)428);
        foreach (var tags in new[] { new[] { "*" }, new[] { "W/" + edit.Etag }, new[] { edit.Etag, edit.Etag } })
            await Edit(edit, tags, HttpStatusCode.PreconditionFailed);
        var recovered = await Edit(edit, [edit.Etag], HttpStatusCode.OK);
        Assert.Equal(TransferJson(equal), TransferJson(JsonSerializer.Deserialize<TransferManagedResultV1>(
            recovered, new JsonSerializerOptions(JsonSerializerDefaults.Web))!));
        var withdraw = ManagedCommand(original.Request);
        using (var m = OperationsRequest(cookies, HttpMethod.Post, root + request + "/decisions/WITHDRAW", withdraw))
        {
            m.Headers.Add("Idempotency-Key", withdraw.OperationId.ToString("D"));
            m.Headers.IfMatch.ParseAdd(withdraw.Etag);
            using var response = await host.Send(m);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(body, await Hidden("requests/" + Guid.NewGuid()));
        await using var foreign = await Seed();
        var other = await ManagedSetup(foreign);
        var otherResult = await other.Service(foreign).CreateManagedAsync(other.Command);
        Assert.Equal(body, await Hidden("requests/" + otherResult.Request.Id));
        Assert.Equal(body, await Hidden("operations/" + other.Command.OperationId));
        await h.Db.WmsRoleScopes.ExecuteUpdateAsync(x => x.SetProperty(v => v.AreaCd, "A"));
        Assert.Equal(body, await Hidden("operations/" + edit.OperationId));
        Assert.Equal(body, await Hidden("operations/" + withdraw.OperationId));
        Assert.Equal(body, await Edit(edit with { Reason = "不可披露异体" }, [edit.Etag], HttpStatusCode.NotFound));
        Assert.Equal(body, await Hidden(operation));
        Assert.Equal(body, await Hidden(request));
        await h.Db.WmsRoleScopes.ExecuteUpdateAsync(x => x.SetProperty(v => v.AreaCd, "*"));
        await RevokeTransferAction(h, "wms-transfer-request", "query");
        Assert.Equal(body, await Hidden(operation));
        Assert.Equal(body, await Hidden("operations/" + edit.OperationId));
        Assert.Equal(body, await Hidden(request));
        Assert.Equal(body, await Hidden("operations/" + Guid.NewGuid()));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_staged_journal_never_recovers_before_outer_commit()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var o = f.Service(h);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var peer = f.Service(h with { Db = other });
        var draft = (await o.CreateManagedAsync(f.Command)).Request;
        var command = ManagedCommand(draft);
        var op = command.OperationId;
        var staged = new TransferManagedResultV1(op, draft with { Revision = "2", State = "SUBMITTED", SubmitterId = h.User });
        var store = new TransferManagedStoreV1(h.Db, draft.Deployment);
        var observer = new TransferManagedStoreV1(other, draft.Deployment);
        await using (var outer = await h.Db.Database.BeginTransactionAsync())
        {
            async Task Probe()
            {
                await ManagedFailure("AUTHORITY_FENCE_UNAVAILABLE", () => o.ManagedOperationAsync(op));
                Assert.False(await store.Committed(staged, default));
                Assert.Equal("1", (await store.Current(draft.Id, default)).Revision);
                // 外层写日志持有认证根。另一连接在原件层观察提交可见性，不反向等待同一认证根。
                await using var observation = await other.Database.BeginTransactionAsync();
                Assert.False(await observer.Committed(staged, default));
                Assert.Equal("1", (await observer.Current(draft.Id, default)).Revision);
                Assert.Null(await new MainOwnerOperationJournalV1(other).ReadCommitted(TransferManagedStoreV1.JournalOwner, op, default));
                await observation.CommitAsync();
            }
            var journal = new MainOwnerOperationJournalV1(h.Db);
            async Task Stage()
            {
                await store.Append(staged, default);
                await journal.Store(TransferManagedStoreV1.JournalOwner, TransferManagedStoreV1.JournalContract, op, h.User,
                    MainOwnerOperationJournalV1.Encode(command), staged, [draft.Id], new { }, default);
                await Probe();
            }
            await outer.CreateSavepointAsync("before_stage");
            await Stage();
            await outer.RollbackToSavepointAsync("before_stage");
            await Probe();
            await outer.CreateSavepointAsync("second_stage");
            await Stage();
            await outer.ReleaseSavepointAsync("second_stage");
            await Probe();
            await outer.RollbackAsync();
        }
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(op));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => peer.ManagedOperationAsync(op));
        var created = await o.DecideManagedAsync(draft.Id, "SUBMIT", command);
        Assert.Equal(TransferJson(created), TransferJson(await peer.ManagedOperationAsync(op)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_mixed_units_and_last_invalid_rule_abort_all_bindings()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h, 2);
        var o = f.Service(h);
        var second = f.Command.Lines[1];
        var wrong = second.Request with { InputUomRef = second.Request.InputUomRef with { Id = Guid.NewGuid() } };
        await ManagedFailure("TRANSFER_MIXED_UNIT", () => o.CreateManagedAsync(f.Command with {
            Lines = [f.Command.Lines[0], second with { Request = wrong }] }));
        var id = second.Route.SourceRef.Id;
        var rule = f.Rules.Rules[id];
        f.Rules.Rules[id] = rule with { Route = rule.Route with { SourceRef = rule.Route.SourceRef with { Digest = new string('f', 64) } } };
        await ManagedFailure("TRANSFER_COORDINATE_MISMATCH", () => o.CreateManagedAsync(f.Command));
        f.Rules.Rules[id] = rule;
        var other = await o.CreateManagedAsync(f.Command with { OperationId = Guid.NewGuid(), DraftKey = "先占第二区间", Lines = [second] });
        await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => o.CreateManagedAsync(f.Command));
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_transfer_local_v1.budgets WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        await o.DecideManagedAsync(other.Request.Id, "STOP", ManagedCommand(other.Request));
        var result = await o.CreateManagedAsync(f.Command);
        Assert.Equal(2, result.Request.Lines.Length);
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_transfer_local_v1.bindings WHERE tenant_id={h.Tenant} AND state='ACTIVE'
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_stage_preserves_wide_totals_and_normalizes_pair_order()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h, 2);
        var o = f.Service(h);
        const string quantity = "9000000000000.00000000";
        var lines = f.Command.Lines.Select(l => l with { Request = l.Request with { InputQuantity = quantity } }).ToArray();
        foreach (var l in lines)
        {
            var id = l.Route.SourceRef.Id;
            f.Rules.Rules[id] = f.Rules.Rules[id] with { Quantity = quantity };
        }
        f = f with { Command = f.Command with { Lines = lines } };
        var v = await ApprovedManaged(o, f);
        var selections = v.Lines.Select(l => new TransferStageSelectionV1(l.Request.Id, l.Route.StockId, "0.00000000", quantity)).ToArray();
        var command = ManagedCommand(v, null, selections);
        var original = await o.DecideManagedAsync(v.Id, "ALLOCATE", command);
        Assert.Equal("18000000000000.00000000", original.Request.Allocated);
        Assert.Equal(TransferJson(original), TransferJson(await o.DecideManagedAsync(v.Id, "ALLOCATE",
            command with { Lines = selections.Reverse().ToArray() })));
        await ManagedFailure("ORIGINAL_OPERATION_INPUT_CONFLICT", () => o.DecideManagedAsync(v.Id, "ALLOCATE",
            command with { Lines = [selections[0] with { StockId = selections[1].StockId }, selections[1]] }));
        Assert.Single((await o.ReadManagedAsync(v.Id)).Stages);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_distinct_demands_cannot_allocate_the_same_root_twice_or_split_over_limit()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var o = f.Service(h);
        var line = f.Command.Lines[0];
        var oversized = Enumerable.Range(0, 51).Select(i => line with
            { Request = line.Request with { ClientLineKey = $"上限-{i}" } }).ToArray();
        await ManagedFailure("TRANSFER_LINES_INVALID", () => o.CreateManagedAsync(f.Command with { Lines = oversized }));
        var first = await ApprovedManaged(o, f);
        var select = SelectRange(first, 0, 0, 20);
        await ManagedFailure("TRANSFER_COMMAND_INVALID", () => o.DecideManagedAsync(first.Id, "ALLOCATE",
            ManagedCommand(first, null, Enumerable.Repeat(select, 51).ToArray())));
        first = (await o.DecideManagedAsync(first.Id, "ALLOCATE", ManagedCommand(first, null, select))).Request;
        var stageId = Assert.Single(first.Stages).Id;
        first = (await o.DecideManagedAsync(first.Id, "MARK_UNKNOWN", ManagedCommand(first, stageId))).Request;
        var source = line.Route.SourceRef;
        var route = line.Route with { SourceRef = source with { Id = Guid.NewGuid() } };
        f.Rules.Rules.Add(route.SourceRef.Id, f.Rules.Rules[source.Id] with { Route = route });
        var other = f with { Command = f.Command with { OperationId = Guid.NewGuid(), DraftKey = "另一份已签需求",
            Lines = [line with { Route = route }] } };
        var second = await ApprovedManaged(o, other);
        var overlap = ManagedCommand(second, null, SelectRange(second, 0, 10, 10));
        await ManagedFailure("TRANSFER_REQUEST_RANGE_UNAVAILABLE", () => o.DecideManagedAsync(second.Id, "ALLOCATE", overlap));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(overlap.OperationId));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.DecideManagedAsync(second.Id, "STOP_STAGE", ManagedCommand(second, stageId)));
        await f.Approver.DecideManagedAsync(first.Id, "NO_EFFECT", ManagedCommand(first, stageId));
        var released = await o.DecideManagedAsync(second.Id, "ALLOCATE", overlap);
        Assert.Equal("10.00000000", released.Request.Allocated);
        Assert.Equal(TransferJson(released), TransferJson(await o.ManagedOperationAsync(overlap.OperationId)));
        Assert.Empty(await h.Db.StockTransactions.ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_box_conversion_scope_and_environment_are_exact()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var unit = await Units(h).ReadAsync(f.Command.Lines[0].Request.InputUomRef.Id, null);
        var box = await MakeUnit(Units(h), BaseUnit("BOX", scale: 0) with
            { Mode = "RATIO", BaseRef = unit.Reference, Numerator = "12" });
        var line = f.Command.Lines[0];
        var c = f.Command with { Lines = [line with { Request = line.Request with { InputUomRef = box.Reference, InputQuantity = "2.00000000" } }] };
        var id = line.Route.SourceRef.Id;
        var rule = f.Rules.Rules[id] with { Quantity = "24.00000000" };
        var o = f.Service(h);
        f.Rules.Rules[id] = rule with { Deployment = new(ScopeEnvironment, "PRODUCTION", null) };
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.CreateManagedAsync(c));
        f.Rules.Rules[id] = rule with { Tenant = Guid.NewGuid() };
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.CreateManagedAsync(c));
        f.Rules.Rules[id] = rule;
        var v = (await o.CreateManagedAsync(c)).Request;
        Assert.Equal("24.00000000", v.Lines[0].Request.BaseQuantity);
        Assert.Equal(box.Reference, v.Lines[0].Request.Input.InputUomRef);
        await RevokeTransferAction(h, "wms-transfer-request", "add");
        Assert.Equal(v.Id, (await o.CreateManagedAsync(c)).Request.Id);
        Assert.Equal(v.Id, (await o.ManagedOperationAsync(c.OperationId)).Request.Id);
        await h.Db.Sys_RoleDataScopes.Where(x => x.ResourceKey == "wms-transfer-request").ExecuteUpdateAsync(x => x.SetProperty(v => v.ScopeType, 4));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ReadManagedAsync(v.Id));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(c.OperationId));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(Guid.NewGuid()));
    }

    private sealed class ManagedAccessProbe : DbTransactionInterceptor
    {
        internal string? Path;
        internal readonly List<string> Observations = [];
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Path == null) return result;
            await using var cmd = transaction.Connection!.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                SELECT l.mode || ' ' || n.nspname || '.' || c.relname FROM pg_locks l
                JOIN pg_class c ON c.oid=l.relation JOIN pg_namespace n ON n.oid=c.relnamespace
                WHERE l.pid=pg_backend_pid() AND l.granted AND c.relkind IN ('r','p')
                    AND (n.nspname='public' OR n.nspname LIKE 'cp6_%')
                UNION SELECT 'EXECUTE ' || schemaname || '.' || funcname
                    FROM pg_stat_xact_user_functions WHERE calls>0 ORDER BY 1
                """;
            await using var rows = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken)) Observations.Add(Path + " " + rows.GetString(0));
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_forward_only_preserves_originals_and_direct_grantees_across_real_writes()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20270102120000_QuoteDocumentIssueV1");
        await using var prior = await SeedForDatabase(database);
        var native = await TransferRequestSetup(prior);
        var old = await Requests(prior, native.Options).CreateAsync(native.Create);
        var db = prior.Db;
        var originals = new[] {
            "cp6_transfer_request_v1.heads", "cp6_transfer_request_v1.versions", "cp6_transfer_request_v1.events",
            "cp6_transfer_request_v1.stage_occurrences", "cp6_transfer_local_v1.budgets",
            "cp6_transfer_local_v1.demand_versions", "cp6_transfer_local_v1.bindings", "cp6_transfer_local_v1.evidence_ids",
            "cp6_main_owner_v1.operations"
        };
        async Task<string[]> Fingerprints() => await db.Database.SqlQueryRaw<string>(string.Join(" UNION ALL ",
            originals.Select(table => $"""
                SELECT '{table}:' || encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') AS "Value" FROM {table} t
                """))).OrderBy(s => s).ToArrayAsync();
        var before = await Fingerprints();
        Assert.True(before.Length >= 7);
        var (business, masters) = OperationsOwnerV1.GraphTableNames(db, OperationsOwnerV1.TransferRequest, true);
        // 关系名只来自 EF 模型按标识符分隔的固定关系图，验证前不接收调用方表名。
        var grants = $"""
            CREATE ROLE wp1010_writers NOLOGIN;
            CREATE ROLE wp1010_member LOGIN;
            CREATE ROLE wp1010_versions NOLOGIN;
            GRANT wp1010_writers TO wp1010_member;
            DO $setup$
            DECLARE s text;
            BEGIN
              FOR s IN SELECT nspname FROM pg_namespace WHERE nspname LIKE 'cp6_%' OR nspname='public' LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO wp1010_writers',s);
                EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO wp1010_writers',s);
                EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO wp1010_writers',s);
              END LOOP;
            END $setup$;
            GRANT UPDATE ON {string.Join(",", business.Concat(masters).Distinct())},
                cp6_platform_admin_guard_v1.root,cp6_scope_authorization_v1.fences,
                cp6_transfer_local_v1.budgets,cp6_transfer_local_v1.bindings TO wp1010_writers;
            GRANT MAINTAIN ON public."Space_Site",cp6_physical_site_identity_v1.heads,cp6_physical_site_identity_v1.versions,
                cp6_transfer_environment_v1.binding,cp6_transfer_environment_v1.tenants,cp6_transfer_environment_v1.versions,
                cp6_uom_profile_v1.heads,cp6_uom_profile_v1.versions,cp6_uom_profile_v1.product_heads,cp6_uom_profile_v1.product_versions,
                cp6_engineering_product_v1.heads,cp6_engineering_product_v1.versions,
                cp6_engineering_product_v1.mapping_heads,cp6_engineering_product_v1.mapping_versions,
                cp6_inventory_identity_v1.heads,cp6_inventory_identity_v1.versions TO wp1010_writers;
            GRANT INSERT ON cp6_transfer_request_v1.events,cp6_transfer_request_v1.versions,
                cp6_transfer_local_v1.budgets,cp6_transfer_local_v1.bindings,cp6_transfer_local_v1.demand_versions,
                cp6_transfer_local_v1.evidence_ids,cp6_main_owner_v1.operations TO wp1010_writers;
            GRANT USAGE ON SCHEMA cp6_transfer_request_v1 TO wp1010_versions;
            GRANT SELECT ON cp6_transfer_request_v1.versions TO wp1010_versions;
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO wp1010_member;
            """;
        await db.Database.ExecuteSqlRawAsync(grants);
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Fingerprints());
        Assert.Equal(old.Request.Id, (await Requests(prior, native.Options).ReadAsync(old.Request.Id)).Id);
        var direct = await db.Database.SqlQueryRaw<string>("""
            SELECT pg_get_userbyid(a.grantee)||':'||a.privilege_type AS "Value"
            FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid='cp6_transfer_request_v1.managed_versions'::regclass AND a.grantee<>c.relowner
            """).OrderBy(s => s).ToArrayAsync();
        Assert.Equal(new[] { "wp1010_writers:INSERT", "wp1010_writers:SELECT" }, direct);
        Assert.False(await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM public."Sys_RoleAction" a JOIN public."Sys_Menus" m USING ("MenuId")
              WHERE m."MenuKey"='wms-transfer-request' AND a."ActionCode" LIKE 'managed-%') AS "Value"
            """).SingleAsync());
        var probe = new ManagedAccessProbe();
        await using var h = await SeedForDatabase(database, [probe]);
        var f = await ManagedSetup(h);
        var owner = f.Service(h);
        await h.Db.Database.OpenConnectionAsync();
        try
        {
            await h.Db.Database.ExecuteSqlRawAsync("SET track_functions='all'; SET ROLE wp1010_member");
            probe.Path = "CREATE";
            var v = (await owner.CreateManagedAsync(f.Command)).Request;
            probe.Path = "RECOVER";
            Assert.Equal(v.Id, (await owner.ManagedOperationAsync(f.Command.OperationId)).Request.Id);
            probe.Path = "EDIT_EQUAL";
            var equal = await owner.EditManagedAsync(v.Id, EditDraft(v, f.Command.Lines));
            Assert.Equal("NO_CHANGE", equal.Outcome);
            probe.Path = "EDIT_RECOVER";
            Assert.Equal(TransferJson(equal), TransferJson(await owner.ManagedOperationAsync(equal.OperationId)));
            probe.Path = "EDIT";
            v = (await owner.EditManagedAsync(v.Id, EditDraft(v, Portion(f.Command.Lines[0], 20)))).Request;
            Assert.Equal("2", v.Version);
            probe.Path = "WITHDRAW";
            Assert.Equal("CLOSED", (await owner.DecideManagedAsync(v.Id, "WITHDRAW", ManagedCommand(v))).Request.State);
            probe.Path = "CREATE";
            v = (await owner.CreateManagedAsync(f.Command with { DraftKey = "撤稿后", OperationId = Guid.NewGuid() })).Request;
            probe.Path = "SUBMIT";
            Assert.Equal("SUBMITTED", (await owner.DecideManagedAsync(v.Id, "SUBMIT", ManagedCommand(v))).Request.State);
            probe.Path = "STOP";
            var submitted = await owner.ReadManagedAsync(v.Id);
            await owner.DecideManagedAsync(v.Id, "STOP", ManagedCommand(submitted));
            probe.Path = null;
            Assert.NotEmpty(probe.Observations);
            foreach (var row in probe.Observations.Distinct()) output.WriteLine(row);
            Assert.Equal("wp1010_member", await h.Db.Database.SqlQueryRaw<string>("""SELECT current_user::text AS "Value" """).SingleAsync());
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE; REVOKE wp1010_writers FROM wp1010_member; SET ROLE wp1010_member");
            var denied = await Assert.ThrowsAsync<PostgresException>(() =>
                h.Db.Database.ExecuteSqlRawAsync("SELECT 1 FROM cp6_transfer_request_v1.managed_versions"));
            Assert.Equal("42501", denied.SqlState);
            await Assert.ThrowsAnyAsync<Exception>(() => owner.ReadManagedAsync(v.Id));
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE");
            await h.Db.Database.CloseConnectionAsync();
        }
    }
}
