using System.Data.Common;
using System.Net;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plan;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string SupplyPath = "api/plan/mrp/supply";
    private static SupplyService Supply(Harness h, CP6Context? context = null) =>
        new(context ?? h.Db, PolicyOwner(h, context));

    private static async Task<SupplyWindowV1> SupplyWindow(Harness h)
    {
        var scope = await SimulatedPolicyScope(h);
        var menuId = await h.Db.Sys_Menus.Where(menu => menu.MenuKey == "plan-mrp").Select(menu => menu.MenuId).SingleAsync();
        if (!await h.Db.Sys_RoleMenus.AnyAsync(grant => grant.MenuId == menuId && grant.RoleId == 72))
        {
            h.Db.Sys_RoleMenus.Add(new() { MenuId = menuId, RoleId = 72 });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
        }
        var owner = PolicyOwner(h);
        var draft = await owner.Save(new(Guid.NewGuid(), null, PolicyDraft(scope)), default);
        var frozen = await owner.Freeze(new(Guid.NewGuid(), draft.VersionId, draft.Control!.Value, null), default);
        return new(h.Tenant, scope, frozen.VersionId, frozen.Control!.Value, PolicyStart, PolicyStart.AddDays(10));
    }

    private static SupplyFactV1 SupplyFact(SupplyWindowV1 window, string owner, string stage, decimal quantity,
        SupplyFactV1? parent = null, decimal offset = 0) =>
        new(new(owner, Guid.NewGuid(), Guid.NewGuid(), 1), parent?.Lineage ?? Guid.NewGuid(), stage,
            "SNAPSHOT", quantity, offset, window.Scope.Unit.Id, PolicyStart, PolicyStart.AddMinutes(1),
            PolicyStart.AddDays(1), "SATISFIED", 0, parent?.Native, parent == null ? null : Guid.NewGuid());

    private static SupplySourcePageV1 SourcePage(SupplyWindowV1 window, string owner, params SupplyFactV1[] facts) =>
        new(window, owner, Guid.NewGuid(), 1, 1, 1, facts);

    private static async Task SeedSupply(SupplyService supply, SupplyWindowV1 window, params SupplyFactV1[] facts)
    {
        foreach (var owner in new[] { "PLAN", "PUR", "MES", "WMS" })
            await supply.ReceiveAsync(Guid.NewGuid(), SourcePage(window, owner,
                facts.Where(fact => fact.Native.Owner == owner).ToArray()));
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_H6_converted_PO_stock_once_fixed_pages_replay_and_no_reservation()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var service = Supply(h);
        var plan = SupplyFact(window, "PLAN", "CONVERTED", 100);
        var po = SupplyFact(window, "PUR", "PO", 100, plan);
        var stock = SupplyFact(window, "WMS", "STOCK", 30, po) with { Pegging = new(Guid.NewGuid(), Guid.NewGuid(), 10) };
        await SeedSupply(service, window, plan, po, stock);
        var command = new SupplyCaptureV1(Guid.NewGuid(), window, 1);
        var cut = await service.CaptureAsync(command);
        Assert.Equal("COMPLETE", cut.State);
        var first = await service.ReadMrpAsync(cut.Id, 1);
        var second = await service.ReadMrpAsync(cut.Id, 2);
        Assert.Equal(2, first.PageCount);
        Assert.Equal("100", first.Total);
        Assert.Equal("100", (await service.ReadAtpAsync(cut.Id, 1)).Total);
        Assert.Equal("UNPROVEN", first.Adoption);
        Assert.False(first.ExecutionPermit);
        Assert.NotEqual(first.PageDigest, second.PageDigest);
        Assert.Equal(first.CutDigest, second.CutDigest);
        var rows = first.Rows.Concat(second.Rows).ToArray();
        Assert.Equal(70, rows.Single(row => row.Fact.Native == po.Native).Remaining);
        Assert.Equal(stock.Pegging, rows.Single(row => row.Fact.Native == stock.Native).Fact.Pegging);
        Assert.All(rows, row => Assert.False(row.GrantsReservation));
        Assert.Empty(await h.Db.Peggings.AsNoTracking().ToListAsync());
        var later = SourcePage(window, "WMS", SupplyFact(window, "WMS", "STOCK", 9)) with { Watermark = 2 };
        await service.ReceiveAsync(Guid.NewGuid(), later);
        var again = await service.ReadMrpAsync(cut.Id, 2);
        Assert.Equal("STALE", again.Current);
        Assert.Equal(second.PageDigest, again.PageDigest);
        Assert.Equal(JsonSerializer.Serialize(second.Rows), JsonSerializer.Serialize(again.Rows));
        Assert.Equal(cut.Id, (await service.CaptureAsync(command)).Id);
        var next = await service.CaptureAsync(command with { OperationId = Guid.NewGuid() });
        Assert.Equal("109", (await service.ReadMrpAsync(next.Id, 1)).Total);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_H5_two_sessions_same_intent_one_cut_and_no_company_fallback_after_registration()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var one = Supply(h);
        var two = Supply(h, db);
        await SeedSupply(one, window, SupplyFact(window, "PLAN", "FIRM", 5), SupplyFact(window, "MES", "WO", 7));
        var request = new SupplyCaptureV1(Guid.NewGuid(), window, 10);
        var pair = await Task.WhenAll(one.CaptureAsync(request), two.CaptureAsync(request));
        Assert.Equal(pair[0], pair[1]);
        var page = await one.ReadMrpAsync(pair[0].Id, 1);
        Assert.Equal("12", page.Total);
        Assert.Equal("7", (await two.ReadAtpAsync(pair[0].Id, 1)).Total);
        var old = await Assert.ThrowsAsync<InvalidOperationException>(() => one.GetSupplyAsync(page.ItemCd, PolicyStart.UtcDateTime));
        Assert.Contains("SUPPLY_UNKNOWN", old.Message);
        var policy = PolicyOwner(h);
        var draft = await policy.Save(new(Guid.NewGuid(), window.Control, PolicyDraft(window.Scope)), default);
        await policy.Freeze(new(Guid.NewGuid(), draft.VersionId, draft.Control!.Value, window.PolicyVersion), default);
        var stale = await one.ReadMrpAsync(pair[0].Id, 1);
        Assert.Equal("STALE", stale.Current);
        Assert.Equal(page.PageDigest, stale.PageDigest);
        Assert.Equal(pair[0], await one.OriginalAsync(request.OperationId));
        Assert.Equal("SUPPLY_POLICY_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            one.ReceiveAsync(Guid.NewGuid(), SourcePage(window, "PUR")))).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_H5_later_page_first_gap_original_unknown_then_predecessor_and_native_replay()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var service = Supply(h);
        var original = SupplyFact(window, "WMS", "STOCK", 20);
        var newer = original with { Quantity = 30, Native = original.Native with { Version = 2 }, Previous = original.Native };
        var page = SourcePage(window, "WMS", newer) with { Ordinal = 2, Count = 2 };
        foreach (var owner in new[] { "PUR", "PLAN", "MES" })
            await service.ReceiveAsync(Guid.NewGuid(), SourcePage(window, owner));
        var operation = Guid.NewGuid();
        var accepted = await service.ReceiveAsync(operation, page);
        Assert.Equal(accepted, await service.ReceiveAsync(operation, page));
        var unknown = new SupplyCaptureV1(Guid.NewGuid(), window, 5);
        var old = await service.CaptureAsync(unknown);
        var missing = await service.ReadMrpAsync(old.Id, 1);
        Assert.Equal("UNKNOWN", missing.State);
        Assert.Null(missing.Total);
        Assert.Contains("PAGE_GAP", missing.Reasons);
        Assert.Contains("VERSION_GAP", missing.Reasons);
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CaptureAsync(unknown with { OperationId = Guid.NewGuid() }));
        Assert.Equal(409, conflict.Status);
        var prior = page with { Ordinal = 1, Facts = [original, SupplyFact(window, "WMS", "STOCK", 10) with { Semantics = "DELTA" }] };
        await service.ReceiveAsync(Guid.NewGuid(), prior);
        var next = await service.CaptureAsync(unknown with { OperationId = Guid.NewGuid() });
        Assert.Equal("40", (await service.ReadMrpAsync(next.Id, 1)).Total);
        Assert.Null((await service.ReadMrpAsync(old.Id, 1)).Total);
        await service.ReceiveAsync(Guid.NewGuid(), SourcePage(window, "WMS", newer with { Quantity = 44 }) with { Watermark = 2 });
        var broken = await service.CaptureAsync(unknown with { OperationId = Guid.NewGuid() });
        var result = await service.ReadMrpAsync(broken.Id, 1);
        Assert.Contains("NATIVE_CONFLICT", result.Reasons);
        Assert.Null(result.Total);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_H6_lagging_transfer_unversioned_and_overlapping_slices_are_unknown()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var service = Supply(h);
        var plan = SupplyFact(window, "PLAN", "CONVERTED", 100);
        var po = SupplyFact(window, "PUR", "PO", 100, plan) with { TransferProof = null };
        var stock = SupplyFact(window, "WMS", "STOCK", 30, po);
        var duplicate = SupplyFact(window, "WMS", "STOCK", 10, po, 20);
        var missing = SupplyFact(window, "MES", "WO", 55);
        await SeedSupply(service, window, plan, po, stock, duplicate, missing with { Native = missing.Native with { Version = null } });
        var cut = await service.CaptureAsync(new(Guid.NewGuid(), window, 20));
        var result = await service.ReadAtpAsync(cut.Id, 1);
        Assert.Null(result.Total);
        Assert.Contains("VERSION_GAP", result.Reasons);
        Assert.Contains("TRANSITION_UNRESOLVED", result.Reasons);
        Assert.Contains("SLICE_OVERLAP", result.Reasons);
        Assert.False(result.ExecutionPermit);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_H2_http_hidden_missing_child_original_cross_tenant_and_revoked_are_identical()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var service = Supply(h);
        await SeedSupply(service, window, SupplyFact(window, "PLAN", "FIRM", 10), SupplyFact(window, "MES", "WO", 15));
        var operation = Guid.NewGuid();
        var cut = await service.CaptureAsync(new(operation, window, 1));
        var pagePath = $"{SupplyPath}/cuts/{cut.Id.ToString("D").ToUpperInvariant()}/1";
        var originalPath = $"{SupplyPath}/operations/{operation:D}";
        await using var host = await StartCatalogue(h);
        var session = await Login(host, h);
        async Task<byte[]> Get(string path, HttpStatusCode status = HttpStatusCode.NotFound)
        {
            using var response = await host.Send(OperationsRequest(session, HttpMethod.Get, path));
            Assert.Equal(status, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var first = await Get(pagePath, HttpStatusCode.OK);
        Assert.Contains(cut.Id.ToString("D"), System.Text.Encoding.UTF8.GetString(first));
        var original = await Get(originalPath, HttpStatusCode.OK);
        Assert.Contains(operation.ToString("D"), System.Text.Encoding.UTF8.GetString(original));
        if (Environment.GetEnvironmentVariable("CP6_SUPPLY_BROWSER_DIR") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, $"cuts_{cut.Id:D}_1.json"), first);
            await File.WriteAllBytesAsync(Path.Combine(folder, $"cuts_{cut.Id:D}_2.json"),
                await Get($"{SupplyPath}/cuts/{cut.Id:D}/2", HttpStatusCode.OK));
            await File.WriteAllBytesAsync(Path.Combine(folder, $"operations_{operation:D}.json"), original);
        }
        var missing = await Get($"{SupplyPath}/cuts/{Guid.NewGuid():D}/1");
        Assert.Equal(missing, await Get($"{SupplyPath}/cuts/{cut.Id:D}/3"));
        Assert.Equal(missing, await Get($"{SupplyPath}/operations/{Guid.NewGuid():D}"));
        await using var other = await Seed();
        _ = await SupplyWindow(other);
        var previous = session;
        session = await Login(host, other);
        Assert.Equal(missing, await Get(pagePath));
        Assert.Equal(missing, await Get(originalPath));
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Supply(other).ReceiveAsync(Guid.NewGuid(), SourcePage(window, "WMS")))).Status);
        session = previous;
        // 跨租户请求更换了异步上下文，后续模拟请求重新绑定原用户。
        service = Supply(h);
        var menu = await h.Db.Sys_Menus.Where(row => row.MenuKey == "plan-mrp").Select(row => row.MenuId).SingleAsync();
        await h.Db.Sys_Menus.Where(row => row.MenuId == menu).ExecuteUpdateAsync(update => update.SetProperty(row => row.Enable, false));
        Assert.Equal(missing, await Get(pagePath));
        Assert.Equal(missing, await Get(originalPath));
        await h.Db.Sys_Menus.Where(row => row.MenuId == menu).ExecuteUpdateAsync(update => update.SetProperty(row => row.Enable, true));
        Assert.Equal(first, await Get(pagePath, HttpStatusCode.OK));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "plan-mrp", FieldName = "Supply", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(missing, await Get(pagePath));
        Assert.Equal(missing, await Get(originalPath));
        await h.Db.Sys_RoleFieldPerms.Where(row => row.RoleId == 72 && row.ResourceKey == "plan-mrp").ExecuteDeleteAsync();
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "plan-mrp", ScopeType = 1 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(missing, await Get(pagePath));
        Assert.Equal(missing, await Get(originalPath));
        await h.Db.Sys_RoleDataScopes.Where(row => row.RoleId == 72 && row.ResourceKey == "plan-mrp").ExecuteDeleteAsync();
        Assert.Equal(first, await Get(pagePath, HttpStatusCode.OK));
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == menu && row.ActionCode == "run").ExecuteDeleteAsync();
        Assert.Equal(missing, await Get(pagePath));
        Assert.Equal(missing, await Get(originalPath));
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CaptureAsync(new(operation, window, 7)))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ReceiveAsync(Guid.NewGuid(), SourcePage(window, "WMS")))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_same_intent_serialization_and_lost_commit_recovery()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var service = Supply(h);
        await SeedSupply(service, window);
        var abort = new AbortPolicyCommitOnce();
        await using var retry = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, abort);
        var command = new SupplyCaptureV1(Guid.NewGuid(), window, 10);
        var cut = await Supply(h, retry).CaptureAsync(command);
        Assert.True(abort.Aborted);
        Assert.Equal("0", (await service.ReadMrpAsync(cut.Id, 1)).Total);
        Assert.Equal(cut, await service.OriginalAsync(command.OperationId));
        var lost = new LostPolicyCommitResponse { Armed = true };
        await using var lossy = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, lost);
        var operation = Guid.NewGuid();
        var page = SourcePage(window, "WMS", SupplyFact(window, "WMS", "STOCK", 11)) with { Watermark = 2 };
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Supply(h, lossy).ReceiveAsync(operation, page));
        Assert.Equal("IAM_OPERATION_UNKNOWN", error.Message);
        // 模拟新的原键查询请求，不复用回包丢失的请求上下文。
        service = Supply(h);
        var receipt = await service.OriginalAsync(operation);
        Assert.Equal(receipt, await service.ReceiveAsync(operation, page));
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ReceiveAsync(operation, page with { Count = 3 }))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ReceiveAsync(Guid.NewGuid(), page))).Status);
        Assert.Equal(5, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_plan_supply_v1.pages WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_H1_snapshot_excludes_own_savepoint_and_later_commit_across_connections()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var scope = SupplyStoreV1.Scope(window);
        var page = SourcePage(window, "PLAN");
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var reader = await other.Database.BeginTransactionAsync();
        await using var writer = await h.Db.Database.BeginTransactionAsync();
        var store = new SupplyStoreV1(h.Db);
        var observer = new SupplyStoreV1(other);
        await writer.CreateSavepointAsync("before_page");
        await store.AppendPage(Guid.NewGuid(), "A", page, default);
        Assert.Empty(await store.Pages(scope, await store.Snapshot(default), default));
        var before = await observer.Snapshot(default);
        Assert.Empty(await observer.Pages(scope, before, default));
        await writer.CommitAsync();
        Assert.Empty(await observer.Pages(scope, before, default));
        Assert.Single(await observer.Pages(scope, await observer.Snapshot(default), default));
    }

    private sealed class SupplyFailure(string state) : DbCommandInterceptor
    {
        internal int Inserts;
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations") || ++Inserts > 1) return result;
            await using var fail = command.Connection!.CreateCommand();
            fail.Transaction = command.Transaction;
            fail.CommandText = state == "40P01"
                ? "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40P01'; END $$"
                : "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='23514'; END $$";
            await fail.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_journal_failure_rolls_back_page_deadlock_retries_original_and_final_gate_rejects()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var page = SourcePage(window, "PLAN");
        var operation = Guid.NewGuid();
        var broken = new SupplyFailure("23514");
        await using var failed = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, broken);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Supply(h, failed).ReceiveAsync(operation, page));
        Assert.Equal(1, broken.Inserts);
        Assert.Equal(0, await Count());
        var deadlock = new SupplyFailure("40P01");
        await using var retry = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, deadlock);
        var receipt = await Supply(h, retry).ReceiveAsync(operation, page);
        Assert.Equal(2, deadlock.Inserts);
        Assert.Equal(receipt, await Supply(h).OriginalAsync(operation));
        Assert.Equal(1, await Count());
        var revoke = new RevokeSupplyMenu();
        await using var revoked = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, revoke);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Supply(h, revoked)
            .ReceiveAsync(Guid.NewGuid(), SourcePage(window, "PUR")));
        Assert.Equal(404, denied.Status);
        Assert.Equal(1, revoke.Changed);
        Assert.Equal(1, await Count());
        Assert.Equal(receipt, await Supply(h).OriginalAsync(operation));

        Task<int> Count() => h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_plan_supply_v1.pages WHERE tenant_id={h.Tenant}
            """).SingleAsync();
    }

    private sealed class RevokeSupplyMenu : DbCommandInterceptor
    {
        internal int Changed;
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations")) return result;
            await using var revoke = command.Connection!.CreateCommand();
            revoke.Transaction = command.Transaction;
            revoke.CommandText = """
                UPDATE public."Sys_Menus" SET "Enable"=false WHERE "MenuKey"='plan-mrp'
                """;
            Changed = await revoke.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }
}
