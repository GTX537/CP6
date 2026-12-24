using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Space;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<(SlottingService Service, SlottingInputV1 Input, SlottingMoveV1 Move)> KindSlot(
        Harness h, KindSetup f)
    {
        // 两个既有夹具都分配同一仓库范围，只保留 SLOT 夹具建立的一份。
        await h.Db.WmsRoleScopes.Where(g => g.RoleId == 72).ExecuteDeleteAsync();
        await GrantSlotting(h);
        var scope = new SlottingScopeV1(h.Tenant, ScopeEnvironment, "TREE");
        var from = DateTimeOffset.UtcNow.AddDays(-2);
        // 延用 WP10-28 已隔离的上游观察。此处只验证 MASTER 的原件读取和 SLOT 的采用。
        var input = new SlottingInputV1(scope, Guid.NewGuid(), Guid.NewGuid(), from, from.AddDays(1),
            new(scope, from, from.AddDays(1), SlotRef("cut"), SlotRef("occurrence"), SlotRef("correction"),
                "COMPLETE", [SlotRow("one")]));
        var move = SlotMove(input, "one");
        var a = (await f.Master.CurrentAsync(f.A)).LocationRef;
        var b = (await f.Master.CurrentAsync(f.B)).LocationRef;
        var source = move.Stock.Source with { LocationRef = a with { Id = a.Id.ToUpperInvariant() }, KindRef = null };
        return (SlottingServiceFor(h, f.Authority), input, move with
        {
            Stock = move.Stock with { Source = source },
            Target = move.Target with { LocationRef = b, KindRef = null },
            Capacities = [move.Capacities[0] with { TargetRef = b }]
        });
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_slot_freezes_both_real_kinds_preserves_independent_observations_and_has_no_effects()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        Task<SlottingPreviewV1> Preview(SlottingMoveV1 m) =>
            service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(m), [f.B, f.A]);
        Assert.Equal("UNKNOWN", (await Preview(move)).Blocker);
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A), KindChange(f.B, "SIM-B")));
        async Task<int[]> Counts() => [await h.Db.Stocks.CountAsync(), await h.Db.StockTransactions.CountAsync(),
            await h.Db.MobileTaskReservations.CountAsync(), await h.Db.MobileTasks.CountAsync(),
            await h.Db.TaskCommandReceipts.CountAsync(), await h.Db.SlottingPlans.CountAsync(),
            await h.Db.SlottingPlans.CountAsync(p => p.Status == SlottingStatus.Approved), await KindRows(h)];
        var before = await Counts();
        var first = (await Preview(move)).Draft!;
        Assert.NotNull(first);
        var frozen = Assert.Single(first.Moves).Selection;
        var a = await f.Master.HistoryAsync(f.A, 1);
        var b = await f.Master.HistoryAsync(f.B, 1);
        Assert.Equal(a.Reference, frozen.Stock.Source.KindRef);
        Assert.Equal(b.Reference, frozen.Target.KindRef);
        Assert.Equal(f.A.LocationId.ToString("D"), frozen.Stock.Source.LocationRef.Id);
        Assert.Equal(move.Stock.Source.ConditionRef, frozen.Stock.Source.ConditionRef);
        Assert.Equal(move.Target.ConditionRef, frozen.Target.ConditionRef);
        Assert.Equal(move.Stock.Observation, frozen.Stock.Observation);
        Assert.Equal(move.Capacities.Single(), frozen.Capacities.Single());
        Assert.False(first.PhysicalEffect);
        Assert.Equal(first.Digest, (await Preview(frozen)).Draft!.Digest);
        foreach (var gap in new[] { move with { Capacities = [] }, move with { Stock = move.Stock with { Observation = null } },
            move with { Target = move.Target with { ConditionRef = null } },
            move with { Stock = move.Stock with { Source = move.Stock.Source with { ConditionRef = null } } } })
            Assert.Equal("UNKNOWN", (await Preview(gap)).Blocker);
        foreach (var bad in new[] { a.Reference, b.Reference with { Version = "" }, b.Reference with { Owner = "OTHER" },
            b.Reference with { Id = "" }, b.Reference with { Digest = null! }, b.Reference with { DigestDomain = "OTHER" },
            b.Reference with { CodecVersion = "2" } })
            Assert.Null((await Preview(move with { Target = move.Target with { KindRef = bad } })).Draft);
        Assert.Null((await Preview(move with { Target = move.Target with { LocationRef = move.Target.LocationRef with { Owner = "OTHER" } } })).Draft);
        Assert.Equal(before, await Counts());
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.B, "SIM-C", b)));
        Assert.Equal("STALE", (await Preview(frozen)).Blocker);
        Assert.NotEqual(first.Digest, (await Preview(move)).Draft!.Digest);
        Assert.Equal("STALE", (await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B], first)).Blocker);
        var v2 = await f.Master.HistoryAsync(f.B, 2);
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.B, "SIM-C", v2, true)));
        Assert.Equal("NO_ELIGIBLE_TARGET", (await Preview(move)).Blocker);
        Assert.Null((await Preview(frozen)).Draft);
        Assert.Null((await service.PreviewSlottingAsync(input, SlotSelection(frozen))).Draft);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_slot_cannot_infer_or_disclose_source_from_destination_scope()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        var fake = move with { Target = move.Target with { KindRef = SlotRef("PIK", "REPLENISH") } };
        Assert.Null((await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(fake), [f.A, f.B])).Draft);
        var prefix = new Location { WarehouseCd = "TREE", LocationCd = "PIK-01", IsPickable = true, AreaCd = "B" };
        h.Db.Locations.Add(prefix);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal("UNKNOWN", (await f.Master.CurrentAsync(f.B with { LocationId = prefix.Id })).State);
        var command = await ApprovedKinds(h, KindChange(f.A), KindChange(f.B));
        await f.Master.ApplyAsync(command);
        await h.Db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, "B"));
        Assert.NotNull((await f.Master.CurrentAsync(f.B)).Current);
        var denied = await KindHidden(() => service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B]));
        Assert.Equal(denied, await KindHidden(() => service.PreviewLocationKindsAsync(f.Master, input,
            SlotSelection(move), [f.A with { LocationId = Guid.NewGuid() }, f.B])));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_destination_warehouse_only_hides_real_source_and_whole_receipt()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        var warehouse = new Warehouse { WarehouseCd = "SECOND", WarehouseName = "来源仓", Creator = "price-owner" };
        var site = new Space_Site { SiteCode = "SECOND-SITE", SiteName = "来源站点", WarehouseCd = "SECOND" };
        var location = new Location { WarehouseCd = "SECOND", LocationCd = "L03", AreaCd = "B",
            LocationLevel = 1, Creator = "price-owner" };
        h.Db.Warehouses.Add(warehouse);
        h.Db.Space_Sites.Add(site);
        h.Db.Locations.Add(location);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await Hierarchy(h).SaveAsync(warehouse.Id, Policy());
        var a = f.A with { WarehouseId = warehouse.Id, SiteId = site.Id, LocationId = location.Id };
        var original = await ApprovedKinds(h, KindChange(a), KindChange(f.B, "SIM-B"));
        await f.Master.ApplyAsync(original);
        var read = await f.Master.CurrentAsync(a);
        Assert.NotNull(read.Current);
        var source = move.Stock.Source with { LocationRef = read.LocationRef, KindRef = read.Current.Reference };
        var selection = SlotSelection(move with { Stock = move.Stock with { Source = source } });
        await h.Db.WmsRoleScopes.Where(g => g.RoleId == 72).ExecuteUpdateAsync(s => s.SetProperty(g => g.WarehouseCd, "TREE"));
        Assert.NotNull((await f.Master.CurrentAsync(f.B)).Current);
        var hidden = await KindHidden(() => f.Master.HistoryAsync(a, 1));
        Assert.Equal(hidden, await KindHidden(() => f.Master.RecoverAsync(f.B, original.OperationId)));
        Assert.Equal(hidden, await KindHidden(() => f.Master.RecoverAsync(f.B, Guid.NewGuid())));
        Assert.Equal(hidden, await KindHidden(() => service.PreviewLocationKindsAsync(f.Master, input, selection, [a, f.B])));
        Assert.Equal(hidden, await KindHidden(() => service.PreviewLocationKindsAsync(f.Master, input, selection,
            [a with { LocationId = Guid.NewGuid() }, f.B])));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_slot_racing_revoke_waits_then_invalidates_the_frozen_selection()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A), KindChange(f.B)));
        var (service, input, move) = await KindSlot(h, f);
        var revoke = await ApprovedKinds(h, KindChange(f.A, "SIM-A", await f.Master.HistoryAsync(f.A, 1), true));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Source.OnHold = async (_, ct) =>
        {
            f.Source.OnHold = null;
            held.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(8), ct);
        };
        var preview = service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B]);
        await held.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var other = h with { Db = db };
        var writer = new LocationKindOwnerV1(db, KindAuthority(other), ScopeFence(other), f.A.SandboxId, f.Source);
        var write = writer.ApplyAsync(revoke);
        try { await Task.Delay(100); Assert.False(write.IsCompleted); }
        finally { release.TrySetResult(); }
        var accepted = (await preview).Draft!;
        await write;
        var frozen = Assert.Single(accepted.Moves).Selection;
        Assert.Null((await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(frozen), [f.A, f.B])).Draft);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_two_real_previews_overlap_with_shared_kind_locks()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A), KindChange(f.B, "SIM-B")));
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var other = h with { Db = db };
        var auth = KindAuthority(other);
        var master = new LocationKindOwnerV1(db, auth, ScopeFence(other), f.A.SandboxId, f.Source);
        var entered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int second = 0;
        f.Source.OnHold = async (ctx, ct) =>
        {
            var pid = ((NpgsqlConnection)ctx.Database.GetDbConnection()).ProcessID;
            var shared = await ctx.Database.SqlQueryRaw<int>("""
                SELECT count(*)::int AS "Value" FROM pg_locks WHERE pid=pg_backend_pid() AND granted
                AND relation IN ('cp6_location_kind_v1.heads'::regclass,'cp6_location_kind_v1.versions'::regclass)
                AND mode='ShareLock'
                """).SingleAsync(ct);
            Assert.Equal(2, shared);
            if (ReferenceEquals(ctx, h.Db))
            {
                entered.TrySetResult(pid);
                await resume.Task.WaitAsync(TimeSpan.FromSeconds(18), ct);
            }
            else second = pid;
        };
        var left = service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B]);
        SlottingPreviewV1 right;
        try
        {
            var first = await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            right = await SlottingServiceFor(other, auth).PreviewLocationKindsAsync(master, input,
                SlotSelection(move), [f.B, f.A]).WaitAsync(TimeSpan.FromSeconds(7));
            Assert.True(second > 0 && second != first);
            Assert.False(left.IsCompleted);
        }
        finally { resume.TrySetResult(); }
        Assert.NotNull(right.Draft);
        Assert.Equal(right.Draft.Digest, (await left).Draft!.Digest);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_writer_first_real_wait_rejects_old_frozen_draft_after_replacement()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A), KindChange(f.B, "SIM-B")));
        var first = (await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B])).Draft!;
        var change = await ApprovedKinds(h, KindChange(f.A, "SIM-C", await f.Master.HistoryAsync(f.A, 1)));
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var other = h with { Db = db };
        var writer = new LocationKindOwnerV1(db, KindAuthority(other), ScopeFence(other), f.A.SandboxId, f.Source);
        var entered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Source.OnHold = async (ctx, ct) =>
        {
            if (!ReferenceEquals(ctx, db)) return;
            entered.TrySetResult(((NpgsqlConnection)ctx.Database.GetDbConnection()).ProcessID);
            await resume.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
        };
        await h.Db.Database.OpenConnectionAsync();
        var readerPid = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
        var writing = writer.ApplyAsync(change);
        var writerPid = await entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
        var checking = service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B], first);
        bool waited = false;
        try
        {
            await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            for (int n = 0; n < 100 && !checking.IsCompleted; n++)
            {
                waited = await observer.Database.SqlQuery<bool>($"""
                    SELECT {writerPid}=ANY(pg_blocking_pids({readerPid})) AS "Value"
                    """).SingleAsync();
                if (waited) break;
                await Task.Delay(25);
            }
        }
        finally { resume.TrySetResult(); }
        Assert.Equal(2, Assert.Single((await writing).Versions).Revision);
        var result = await checking;
        Assert.True(waited);
        Assert.Null(result.Draft);
        Assert.Equal("STALE", result.Blocker);
        Assert.NotNull((await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B])).Draft);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_disabled_site_and_reenabled_site_preserve_exact_history()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A), KindChange(f.B)));
        var kind = await f.Master.HistoryAsync(f.A, 1);
        var prior = (await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B])).Draft!;
        await h.Db.Space_Sites.Where(x => x.Id == f.A.SiteId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false));
        Assert.Equal("NO_ELIGIBLE_TARGET", (await f.Master.CurrentAsync(f.A)).State);
        Assert.Equal(kind, await f.Master.HistoryAsync(f.A, 1));
        Assert.Null((await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B], prior)).Draft);
        await h.Db.Space_Sites.Where(x => x.Id == f.A.SiteId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, true));
        Assert.Equal(kind, (await f.Master.CurrentAsync(f.A)).Current);
        Assert.Equal("STALE", (await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B], prior)).Blocker);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_legacy_preview_codes_formal_previous_and_uppercase_predecessor()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        var legacy = SlotSelection(SlotMove(input, "one"));
        var isolated = (await service.PreviewSlottingAsync(input, legacy)).Draft!;
        Assert.NotNull(isolated);
        var bad = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.PreviewSlottingAsync(input, legacy, isolated with { Digest = "changed" }));
        Assert.Equal((412, "SLOT_PROPOSAL_STALE"), (bad.Status, bad.Message));
        var invalid = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.PreviewSlottingAsync(input with { PlanId = Guid.Empty }, legacy));
        Assert.Equal((400, "SLOT_PREVIEW_INVALID"), (invalid.Status, invalid.Message));
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A), KindChange(f.B)));
        var prior = (await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B])).Draft!;
        Assert.NotNull(prior);
        Assert.Equal("UNKNOWN", (await service.PreviewSlottingAsync(input, legacy, prior)).Blocker);
        Assert.Equal(isolated.Digest, (await service.PreviewSlottingAsync(input, legacy)).Draft!.Digest);
        var version = await f.Master.HistoryAsync(f.A, 1);
        var replace = await ApprovedKinds(h, KindChange(f.A, "SIM-C", version));
        var alias = replace.Changes[0] with { Previous = version.Reference with { Id = f.A.LocationId.ToString("N").ToUpperInvariant() } };
        var next = await f.Master.ApplyAsync(replace with { Changes = [alias] });
        Assert.Equal(2, Assert.Single(next.Versions).Revision);
        Assert.Equal(next.Versions[0], Assert.Single((await f.Master.ApplyAsync(replace)).Versions));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_warehouse_remarks_mask_keeps_master_projection_but_hides_all_kind_paths()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        var command = await ApprovedKinds(h, KindChange(f.A), KindChange(f.B));
        await f.Master.ApplyAsync(command);
        Assert.NotNull((await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B])).Draft);
        var expected = await KindHidden(() => f.Master.HistoryAsync(f.A, 999));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "wms-warehouse", FieldName = "Remarks", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await f.Authority.ExecuteAsync("wms-location", "query", false, async (access, ct) =>
        {
            var warehouse = await access.SourceAsync(OperationsOwnerV1.Warehouse, ct);
            var w = warehouse.ProjectWarehouse((Warehouse)await warehouse.RequireMaster("warehouses", f.A.WarehouseId, ct));
            var l = await access.ProjectLocation((Location)await access.RequireMaster("locations", f.A.LocationId, ct), ct);
            Assert.False(w.RemarksReadable);
            Assert.True(w.NameReadable && w.ManagerReadable && w.AddressReadable && l.NameReadable && l.BarcodeReadable);
            Assert.Equal(f.A.WarehouseId, l.WarehouseId);
            Assert.Equal(f.A.LocationId, l.Id);
            return true;
        });
        Assert.Equal(expected, await KindHidden(() => f.Master.CurrentAsync(f.A)));
        Assert.Equal(expected, await KindHidden(() => f.Master.HistoryAsync(f.A, 1)));
        Assert.Equal(expected, await KindHidden(() => f.Master.RecoverAsync(f.A, command.OperationId)));
        Assert.Equal(expected, await KindHidden(() => service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B])));
        Assert.NotNull((await service.PreviewSlottingAsync(input, SlotSelection(SlotMove(input, "one")))).Draft);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_preview_first_end_expires_during_last_read()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        var ends = new[] { f.A, f.B }.OrderBy(x => x.LocationId).ToArray();
        var until = DateTimeOffset.UtcNow.AddSeconds(4);
        var cmd = await ApprovedKinds(h, KindChange(ends[0]) with { Until = until }, KindChange(ends[1]));
        await f.Master.ApplyAsync(cmd);
        int holds = 0;
        f.Source.OnHold = async (db, ct) =>
        {
            if (++holds != 4) return;
            await KindWaitUntilExpired(db, cmd.Changes[0], ct);
        };
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B]));
        Assert.Equal((412, "LOCATION_KIND_OUTSIDE_WINDOW"), (error.Status, error.Message));
        Assert.Equal(4, holds);
        Assert.Equal("UNKNOWN", (await f.Master.CurrentAsync(ends[0])).State);
    }
}
