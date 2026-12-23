using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels;
using CP6.Entity.DomainModels.Wms;
using CP6.Space.Application;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static SpaceBinAdoptionParticipantV1 DirectoryWriter(Harness h) =>
        new(h.Db, SpaceTargets(h), LocationDrafts(h));

    // 模拟的只有外部批准发布内容与保护来源。租户、主体、目标、控制及仓库都取自隔离库。
    private static async Task<SpaceBinExecutionV1> DirectoryPlan(Harness h, Guid warehouse, Guid[] ids,
        SpaceTargetMappingV1[] mappings, SpaceTargetDefinitionV1? prior = null)
    {
        var target = prior?.TargetId ?? Guid.NewGuid();
        var service = SpaceTargets(h);
        var definition = await service.PublishAsync(warehouse, target,
            new(Guid.NewGuid(), prior?.Definition, ids, mappings));
        var cut = await service.CheckAsync(warehouse, target, new(Guid.NewGuid(), definition.Definition, "ADOPT", ids));
        Assert.Equal("READY", cut.State);
        var code = await h.Db.Warehouses.Where(w => w.Id == warehouse).Select(w => w.WarehouseCd).SingleAsync();
        var lines = new List<SpaceBinMemberV1>();
        foreach (var m in cut.Members)
        {
            var row = await h.Db.WmsBins.AsNoTracking().SingleOrDefaultAsync(b => b.Id == m.BinId);
            var before = await h.Db.Database.SqlQuery<string>($"""
                SELECT to_jsonb(b)::text AS "Value" FROM public."T_WmsBin" b WHERE "Id"={m.BinId} AND "TenantId"={h.Tenant}
                """).SingleOrDefaultAsync();
            var source = await h.Db.Space_Locations.AsNoTracking().SingleAsync(x => x.Id == m.SourceLocationId);
            var time = new DateTime(2026, 12, 20, 11, 0, 0);
            var next = row == null
                ? new SpaceBinImageV1(m.BinId, h.Tenant, code, source.LocationCode!, source.Version,
                    """{"floor":1}""", """{"depth":2}""", false, false, time, "SIMULATED", time, "SIMULATED", null, null)
                : SpaceBinImageV1.From(row);
            if (row != null && row.Version < source.Version)
                next = next with { Version = source.Version, AttrsJson = """{"depth":3}""", Modifier = "SIMULATED", ModifyDate = time };
            lines.Add(new(m.MappingDecision!.Id, before, next));
        }
        var publication = Guid.NewGuid();
        var writer = warehouse;
        var protection = Guid.NewGuid();
        var binding = new EngineeringSourceRefV1("WMS-MASTER-01", writer, "1", Digest(Encode(new { writer, warehouse, h.Tenant })));
        var guard = new EngineeringSourceRefV1("SPACE-PUB-01", protection, "1", Digest(Encode(new { protection, publication, warehouse })));
        return new(Guid.NewGuid(), Guid.NewGuid(), 1, h.Tenant, h.User, definition.Site, code, "SIMULATED/SPACE",
            publication, 3, Digest(Encode(lines)), cut, binding, 1, guard,
            SpaceBinAdoptionParticipantV1.Capability, lines.ToArray());
    }

    private static async Task<SpaceBinExecutionV1> DirectoryPair(Harness h)
    {
        var setup = await LocationDraftSetup(h);
        var ids = await TargetSources(h, setup.Warehouse, 2);
        await h.Db.Space_Locations.Where(x => ids.Contains(x.Id)).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, 1));
        return await DirectoryPlan(h, setup.Warehouse, ids, [Planned(ids[0], "SIMULATED-PARENT"),
            new(ids[1], ids[1], "CREATE", null, new("SIMULATED-CHILD", 2, null, null) { ParentSourceLocationId = ids[0] })]);
    }

    private static Task BindDirectory(Harness h, SpaceBinExecutionV1 plan) =>
        LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.Location, "query", true, async (access, ct) =>
        {
            await DirectoryWriter(h).BindOwnedAsync(access, plan, DateTimeOffset.UtcNow.AddHours(1), ct);
            return true;
        });

    private static Task<LocationAdoptionResultV1[]> WriteDirectory(Harness h, SpaceBinExecutionV1 plan,
        Func<OperationsAccessV1, Task>? after = null) =>
        LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.Location, "query", true, async (access, ct) =>
        {
            var results = await DirectoryWriter(h).EnlistOwnedAsync(access, plan, ct);
            if (after != null) await after(access);
            return results;
        });

    private static async Task NoDirectoryEffects(Harness h)
    {
        Assert.False(await h.Db.WmsBins.IgnoreQueryFilters().AnyAsync(x => x.TenantId == h.Tenant));
        Assert.False(await h.Db.Locations.IgnoreQueryFilters().AnyAsync(x => x.TenantId == h.Tenant));
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT ((SELECT count(*) FROM cp6_space_bin_v1.batches WHERE tenant_id={h.Tenant}) +
              (SELECT count(*) FROM cp6_space_bin_v1.members WHERE tenant_id={h.Tenant}) +
              (SELECT count(*) FROM cp6_space_bin_v1.permits WHERE tenant_id={h.Tenant}) +
              (SELECT count(*) FROM cp6_location_draft_v1.locations WHERE tenant_id={h.Tenant}) +
              (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                AND owner='Main.Wms.LocationInitialization.Space.v1'))::int AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_parent_child_commit_preserves_isolation_and_legacy_writers_cannot_consume()
    {
        await using var h = await Seed();
        var plan = await DirectoryPair(h);
        await BindDirectory(h, plan);
        await NoDirectoryEffects(h);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var result = await WriteDirectory(h, plan, async _ =>
        {
            Assert.False(await observer.WmsBins.AnyAsync());
            Assert.False(await observer.Locations.IgnoreQueryFilters().AnyAsync(l => l.TenantId == h.Tenant));
        });
        Assert.Equal(2, result.Length);
        var bins = await observer.WmsBins.AsNoTracking().ToDictionaryAsync(x => x.Id);
        Assert.Equal(2, bins.Count);
        Assert.Equal(2, await observer.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_bin_v1.members m JOIN public."T_WmsBin" b
              ON m.tenant_id=b."TenantId" AND m.bin_id=b."Id" AND m.actual=to_jsonb(b)
            JOIN cp6_main_owner_v1.operations o ON o.tenant_id=m.tenant_id AND o.operation_id=m.operation_id
              AND o.owner='Main.Wms.LocationInitialization.Space.v1' AND m.result=convert_from(o.result_bytes,'UTF8')::jsonb
            WHERE m.tenant_id={h.Tenant} AND m.execution_id={plan.ExecutionId} AND m.action='INSERT'
            """).SingleAsync());
        foreach (var (m, row) in plan.Cut.Members.Zip(result))
        {
            Assert.Equal("CREATED_QUARANTINED_DRAFT", row.Effect);
            Assert.Equal(m.MappingDecision, row.Decision);
            Assert.Equal(m.OperationalLocationId, row.LocationId);
            Assert.Equal(plan.Lines.Single(x => x.OperationId == row.OperationId).Next, SpaceBinImageV1.From(bins[m.BinId]));
            var view = await LocationDrafts(h).ReadAsync(plan.Cut.WarehouseId, row.LocationId);
            Assert.Equal(m.PlannedCreation!.ParentLocationId, view.ParentId);
            Assert.Equal(("DRAFT", "QUARANTINED", "SPACE_PLAN"), (view.Lifecycle, view.InitializationState, view.SourceKind));
            Assert.Equal(("UNKNOWN", "UNKNOWN", "0"), (view.CapacityKnowledge, view.ReservationKnowledge, view.SelectorRevision));
            Assert.False(view.AdmissionGrant);
            var native = await observer.Locations.IgnoreQueryFilters().SingleAsync(x => x.Id == row.LocationId);
            Assert.True(native.IsBlocked && !native.IsPickable && native.IsInitializationQuarantined);
            Assert.Equal(view.ParentId == null ? null : "SIMULATED-PARENT", native.ParentLocationCd);
        }
        Assert.False(await observer.Locations.AnyAsync());
        Assert.Empty(await SpaceBinDriftScanner.ScanAsync(observer, default));
        var bin = bins.Values.First();
        Assert.Empty(await new WmsStockQuery(observer).GetStockByLocationsAsync([bin.LocationCode]));
        foreach (var native in new object[] {
            new Stock { WarehouseCd = bin.WarehouseCd, LocationCd = bin.LocationCode, ProductCd = "SIMULATED", LotNo = "" },
            new MobileTask { WarehouseCd = bin.WarehouseCd, MobileTaskNo = "SIMULATED", TaskType = "MOVE",
                FromLocationCd = bin.LocationCode, ToLocationCd = bin.LocationCode } })
        {
            h.Db.Add(native);
            var denied = await Assert.ThrowsAsync<DbUpdateException>(() => h.Db.SaveChangesAsync());
            Assert.Equal("WAREHOUSE_NOT_ACTIVATED", Assert.IsType<PostgresException>(denied.GetBaseException()).MessageText);
            h.Db.ChangeTracker.Clear();
        }
        await RejectOldBinWriters(h, bin, plan.Site.Id);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => WriteDirectory(h, plan));
        Assert.Equal(2, await observer.WmsBins.CountAsync());
    }

    private static async Task RejectOldBinWriters(Harness h, WmsBin bin, Guid site)
    {
        foreach (var (id, code) in new[] { (bin.Id, "ALIAS"), (Guid.NewGuid(), bin.LocationCode) })
        {
            var disabled = await new WmsBinDeactivator(h.Db).DeactivateAsync(new()
                { LocationId = id, WarehouseCd = bin.WarehouseCd, LocationCode = code, Version = 10 });
            Assert.False(disabled.Success);
            var published = await new WmsBinConsumer(h.Db).ConsumeAsync(new() { TenantId = h.Tenant, Items = [
                new() { LocationId = id, WarehouseCd = bin.WarehouseCd, LocationCode = code, Version = 1, Op = "UPSERT" },
                new() { LocationId = id, WarehouseCd = bin.WarehouseCd, LocationCode = code, Version = 10, Op = "DEACTIVATE" }] });
            Assert.All(published.Items, x => Assert.Equal("REJECTED", x.Status));
        }
        var evt = new IntegrationEvent { Id = Guid.NewGuid(), SourceModule = "SPACE", TargetModule = "WMS",
            HookName = "OnLocationPublishedAsync", SourceNo = "SIMULATED", Status = IntegrationEventStatus.Failed,
            Attempts = 1, NextRetryAt = DateTime.UtcNow.AddMinutes(5), RetryLeaseId = Guid.NewGuid(), CorrelationId = Guid.NewGuid(),
            PayloadJson = "{}", Creator = "SIMULATED", CreateDate = DateTime.UtcNow };
        h.Db.IntegrationEvents.Add(evt);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var retry = await new WmsBinConsumer(h.Db).ConsumeAsync(new() { TenantId = h.Tenant, Items = [
            new() { LocationId = bin.Id, WarehouseCd = bin.WarehouseCd, LocationCode = bin.LocationCode, Version = 1, Op = "UPSERT" }] },
            new SpaceRetryFence(evt.Id, evt.RetryLeaseId!.Value));
        Assert.False(retry.Success);
        Assert.False((await h.Db.IntegrationEvents.AsNoTracking().SingleAsync(e => e.Id == evt.Id)).RetryCompletionSucceeded);
        await Assert.ThrowsAsync<CP6.WebApi.Localization.BizException>(() => SpaceMasterService.RemoveTombstoneBinsAsync(h.Db, [bin.Id], default));
        var batch = SpaceWmsBatch.Create(new(h.Tenant, site, bin.WarehouseCd, Guid.NewGuid()), Guid.NewGuid(), 1,
            new string('1', 64), [SpaceWmsLocationMutation.Create(1, bin.Id, bin.LocationCode, SpaceWmsLocationAction.Create,
                new SpaceWmsLocationPath("SIMULATED", 1, "Z", "A", "R", 1, 1, 1), version: 4)]);
        var rejection = await Assert.ThrowsAsync<InvalidOperationException>(() => new Cp6SpaceWmsAdapter(h.Db).ApplyBatchAsync(batch));
        Assert.Equal("SPACE_BIN_QUARANTINED", rejection.Message);

        foreach (var sql in new[] {
            """UPDATE public."T_WmsBin" SET "TenantId"=gen_random_uuid(),"WarehouseCd"='OLD' WHERE "Id"={0}""",
            """UPDATE public."T_WmsBin" SET "WarehouseCd"='OLD',"LocationCode"='ALIAS' WHERE "Id"={0}""",
            """UPDATE public."T_WmsBin" SET "IsDeleted"=true WHERE "Id"={0}""",
            """UPDATE public."T_WmsBin" SET "IsActive"=true WHERE "Id"={0}""",
            """UPDATE public."T_WmsBin" SET "Version"="Version"+1 WHERE "Id"={0}""",
            """DELETE FROM public."T_WmsBin" WHERE "Id"={0}""",
            """TRUNCATE public."T_WmsBin" """,
            """DELETE FROM public."T_WmsBin" WHERE "Id"={0}; INSERT INTO public."T_WmsBin" ("Id") VALUES ({0})""" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync(sql, bin.Id));
            Assert.Equal("23514", error.SqlState);
        }
        Assert.Equal(bin.RowVersion, (await h.Db.WmsBins.AsNoTracking().SingleAsync(x => x.Id == bin.Id)).RowVersion);
    }


    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_mixed_reuse_no_change_and_approved_delta_keep_native_predecessor()
    {
        await using var h = await Seed();
        var setup = await LocationDraftSetup(h);
        var location = await LocationDrafts(h).CreateAsync(setup.Warehouse, setup.Command);
        var ids = await TargetSources(h, setup.Warehouse, 2);
        var reuse = new SpaceTargetMappingV1(ids[0], ids[0], "REUSE_EXISTING", location.LocationId, null);
        var mixed = await DirectoryPlan(h, setup.Warehouse, ids, [reuse, Planned(ids[1], "SIMULATED-NEW")]);
        async Task<string> Snapshot() => await h.Db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_array(to_jsonb(l),to_jsonb(d),to_jsonb(c))::text AS "Value"
            FROM public."T_Location" l JOIN cp6_location_draft_v1.locations d ON d.id=l."Id"
            LEFT JOIN cp6_location_control_v1.controls c ON c.location_id=d.id AND c.tenant_id=d.tenant_id
            WHERE d.tenant_id={h.Tenant} AND d.id={location.LocationId}
            """).SingleAsync();
        var before = await Snapshot();
        await BindDirectory(h, mixed);
        var results = await WriteDirectory(h, mixed);
        Assert.Equal(new[] { "REUSED_EXISTING", "CREATED_QUARANTINED_DRAFT" }, results.Select(x => x.Effect));
        var old = await h.Db.WmsBins.AsNoTracking().SingleAsync(x => x.Id == ids[0]);
        var prior = await SpaceTargets(h).ReadAsync(setup.Warehouse, mixed.Cut.TargetId);
        var same = await DirectoryPlan(h, setup.Warehouse, [ids[0]], [reuse], prior);
        await BindDirectory(h, same);
        Assert.Equal("REUSED_EXISTING", Assert.Single(await WriteDirectory(h, same)).Effect);
        Assert.Equal(old.RowVersion, (await h.Db.WmsBins.AsNoTracking().SingleAsync(x => x.Id == ids[0])).RowVersion);
        await h.Db.Space_Locations.Where(l => l.Id == ids[0]).ExecuteUpdateAsync(s => s.SetProperty(l => l.Version, 4));
        var updated = await DirectoryPlan(h, setup.Warehouse, [ids[0]], [reuse],
            await SpaceTargets(h).ReadAsync(setup.Warehouse, same.Cut.TargetId));
        await BindDirectory(h, updated);
        await WriteDirectory(h, updated);
        var changed = await h.Db.WmsBins.AsNoTracking().SingleAsync(x => x.Id == ids[0]);
        Assert.Equal(updated.Lines[0].Next, SpaceBinImageV1.From(changed));
        Assert.NotEqual(old.RowVersion, changed.RowVersion);
        Assert.Equal(before, await Snapshot());
        Assert.Equal(new[] { "CHECK", "INSERT", "UPDATE" }, await h.Db.Database.SqlQuery<string>($"""
            SELECT action AS "Value" FROM cp6_space_bin_v1.members WHERE tenant_id={h.Tenant} AND bin_id={ids[0]}
            """).Order().ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_exact_input_rejects_missing_extra_reordered_mixed_foreign_and_forged_rows()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await BindDirectory(h, p);
        var a = p.Lines[0];
        var b = p.Lines[1];
        var member = p.Cut.Members[0];
        var reference = member.MappingDecision!;
        foreach (var invalid in new[] {
            p with { Lines = [a] }, p with { Lines = [a, b, a] }, p with { Lines = [b, a] }, p with { Lines = [a, a] },
            p with { ExecutionId = Guid.NewGuid() }, p with { CanonicalId = p.Cut.TargetId },
            p with { Generation = 2 }, p with { TenantId = Guid.NewGuid() }, p with { ActorId = Guid.NewGuid() },
            p with { WarehouseCode = "SIMULATED" }, p with { Epoch = 2 }, p with { PublicationVersion = 2 },
            p with { Lines = [a, b with { Next = b.Next with { AttrsJson = "{}" } }] },
            p with { Lines = [a, b with { Next = b.Next with { IsActive = true } }] },
            p with { Lines = [a, b with { Next = b.Next with { Id = Guid.NewGuid() } }] },
            p with { Cut = p.Cut with { OperationId = Guid.NewGuid() } },
            p with { Cut = p.Cut with { WarehouseId = Guid.NewGuid() } },
            p with { Cut = p.Cut with { Members = [member with { PlannedCreation = member.PlannedCreation! with {
                ParentLocationId = Guid.NewGuid() } }, p.Cut.Members[1]] } } })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => WriteDirectory(h, invalid));

        foreach (var bad in new EngineeringSourceRefV1?[] { null, reference with { Owner = "" },
            reference with { Owner = "SPACE-PUB-01" }, reference with { Digest = null! },
            reference with { Version = "" }, reference with { Id = Guid.Empty } })
        {
            var changed = p.Cut with { Members = [member with { MappingDecision = bad }, p.Cut.Members[1]] };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => BindDirectory(h, p with {
                ExecutionId = Guid.NewGuid(), Generation = 2, Cut = changed }));
        }
        await NoDirectoryEffects(h);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.Location, "query", true, async (access, t) =>
        {
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                new SpaceBinAdoptionParticipantV1(other, SpaceTargets(h), LocationDrafts(h)).EnlistOwnedAsync(access, p, t));
            return true;
        });
        var error = await Assert.ThrowsAsync<PostgresException>(() => other.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT set_config('cp6.space_bin_authorized','true',true);
            INSERT INTO public."T_WmsBin" ("Id","TenantId","WarehouseCd","LocationCode","IsActive")
            VALUES ({a.Next.Id},{h.Tenant},{p.WarehouseCode},{a.Next.LocationCode},false)
            """));
        Assert.Equal("WAREHOUSE_NOT_ACTIVATED", error.MessageText);
        await NoDirectoryEffects(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_second_failure_outer_rollback_protection_epoch_and_authority_changes_leave_nothing()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var p = await DirectoryPair(h);
        await BindDirectory(h, p);
        var entered = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("INSERT INTO cp6_location_draft_v1.locations") && ++entered == 2)
                throw new OrderPriceCorrectionException("SIMULATED_SECOND_MEMBER", 409);
            return Task.CompletedTask;
        };
        try
        {
            Assert.Equal("SIMULATED_SECOND_MEMBER",
                (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => WriteDirectory(h, p))).Message);
        }
        finally { hook.Before = null; }
        Assert.Equal(2, entered);
        await NoDirectoryEffects(h);
        foreach (var change in new Func<OperationsAccessV1, Task>[] {
            _ => throw new OrderPriceCorrectionException("SIMULATED_OUTER_ABORT", 409),
            _ => h.Db.Database.ExecuteSqlRawAsync("""ALTER TABLE public."T_WmsBin" DISABLE TRIGGER space_bin_delete"""),
            _ => h.Db.Space_Locations.Where(x => x.Id == p.Lines[0].Next.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, 6)),
            _ => h.Db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, "LOST")),
            _ => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_space_bin_v1.protections(tenant_id,warehouse_id,epoch,binding,protection,expires_at)
                SELECT tenant_id,warehouse_id,epoch+1,binding,protection,expires_at FROM cp6_space_bin_v1.protections
                WHERE tenant_id={h.Tenant}
                """),
            async _ =>
            {
                await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_space_bin_v1.members DISABLE TRIGGER space_bin_immutable");
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM cp6_space_bin_v1.members WHERE tenant_id={h.Tenant} AND operation_id={p.Lines[1].OperationId}
                    """);
                await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_space_bin_v1.members ENABLE TRIGGER space_bin_immutable");
            } })
        {
            var reached = false;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => WriteDirectory(h, p, access =>
            {
                reached = true;
                return change(access);
            }));
            Assert.True(reached);
            await NoDirectoryEffects(h);
        }
        await RevokeTransferAction(h, "wms-location", "add");
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => WriteDirectory(h, p));
        await NoDirectoryEffects(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_savepoint_requires_fresh_pin_and_committed_source_in_both_lock_orders()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var p = await DirectoryPair(h);
        var owner = LocationDraftAuthority(h);
        var writer = DirectoryWriter(h);
        foreach (var release in new[] { false, true })
        {
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ExecuteAsync(
                OperationsOwnerV1.Location, "query", true, async (access, t) =>
                {
                    var tx = h.Db.Database.CurrentTransaction!;
                    await tx.CreateSavepointAsync("uncommitted", t);
                    await writer.BindOwnedAsync(access, p, DateTimeOffset.UtcNow.AddHours(1), t);
                    if (release) await tx.ReleaseSavepointAsync("uncommitted", t);
                    return await writer.EnlistOwnedAsync(access, p, t);
                }));
            await NoDirectoryEffects(h);
        }
        await BindDirectory(h, p);
        foreach (var reverse in new[] { false, true })
        {
            var roots = 0;
            hook.Before = command =>
            {
                if (command.CommandText.Contains("LOCK TABLE public.\"Space_Floor\"")) roots++;
                return Task.CompletedTask;
            };
            var reached = false;
            try
            {
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ExecuteAsync(
                    OperationsOwnerV1.Location, "query", true, async (access, t) =>
                    {
                        var tx = h.Db.Database.CurrentTransaction!;
                        Task Pin() => SpaceTargets(h).PinAdoptionOwnedAsync(access, p.Cut.WarehouseId,
                            p.Cut.TargetId, p.Cut.OperationId, p.Cut.CutDigest!, t);
                        await tx.CreateSavepointAsync("before_pin", t);
                        await Pin();
                        await Pin();
                        Assert.Equal(1, roots);
                        await tx.RollbackToSavepointAsync("before_pin", t);
                        await tx.ReleaseSavepointAsync("before_pin", t);
                        if (reverse) await Pin();
                        await writer.EnlistOwnedAsync(access, p, t);
                        if (!reverse) await new SpaceTargetDefinitionStoreV1(h.Db).Hold(t);
                        Assert.Equal(2, roots);
                        reached = true;
                        return await writer.EnlistOwnedAsync(access, p, t);
                    }));
            }
            finally { hook.Before = null; }
            Assert.True(reached);
            await NoDirectoryEffects(h);
        }
    }


    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_forward_preserves_each_original_and_only_direct_roles_inherit_their_duties()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261222150000_MesWorkOrderExecutionAdoptionV1");
        var hook = new StartWriteHook();
        await using var h = await SeedForDatabase(database, [hook]);
        var p = await DirectoryPair(h);
        h.Db.WmsBins.Add(new() { Id = Guid.NewGuid(), IsActive = false, WarehouseCd = "LEGACY", LocationCode = "OLD" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        async Task<string[]> Originals() => await h.Db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(r::text,'UTF8')),'hex') AS "Value" FROM (
              SELECT to_jsonb(o) r FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant}
              UNION ALL SELECT to_jsonb(w) FROM cp6_warehouse_draft_v1.warehouses w WHERE tenant_id={h.Tenant}
              UNION ALL SELECT to_jsonb(l) FROM public."Space_Location" l WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT to_jsonb(b) FROM public."T_WmsBin" b WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT to_jsonb(d) FROM cp6_wms_space_target_v1.definitions d WHERE tenant_id={h.Tenant}
              UNION ALL SELECT to_jsonb(c) FROM cp6_wms_space_target_v1.prechecks c WHERE tenant_id={h.Tenant}
            ) prior
            """).Order().ToArrayAsync();
        var before = await Originals();
        Assert.NotEmpty(before);
        async Task Raw() => Assert.Equal("WAREHOUSE_NOT_ACTIVATED", (await Assert.ThrowsAsync<PostgresException>(() =>
            h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."T_WmsBin" ("Id","TenantId","WarehouseCd","LocationCode","IsActive")
                VALUES ({p.Lines[0].Next.Id},{h.Tenant},{p.WarehouseCode},'SIMULATED',false)
                """))).MessageText);
        await Raw();
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1057_group;
            CREATE ROLE wp1057_reader;
            CREATE ROLE wp1057_member;
            CREATE ROLE wp1057_master;
            GRANT wp1057_group TO wp1057_member;
            GRANT USAGE ON SCHEMA cp6_wms_space_target_v1, cp6_main_owner_v1 TO wp1057_group, wp1057_reader;
            GRANT SELECT,INSERT ON cp6_wms_space_target_v1.prechecks,cp6_main_owner_v1.operations TO wp1057_group;
            GRANT SELECT ON cp6_wms_space_target_v1.prechecks,cp6_main_owner_v1.operations TO wp1057_reader;
            GRANT SELECT ON public."T_Warehouse" TO wp1057_master;
            GRANT SELECT,INSERT,UPDATE ON public."T_WmsBin" TO wp1057_group;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp1057_member;
            ALTER DEFAULT PRIVILEGES GRANT ALL ON TABLES TO wp1057_member;
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO wp1057_member;
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Originals());
        await Raw();
        await BindDirectory(h, p);
        await h.Db.Database.OpenConnectionAsync();
        try
        {
            await h.Db.Database.ExecuteSqlRawAsync("SET ROLE wp1057_member");
            Assert.Equal(1, await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_space_bin_v1.sources").SingleAsync());
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync(
                "INSERT INTO cp6_space_bin_v1.permits DEFAULT VALUES"))).SqlState);
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync(
                "INSERT INTO cp6_space_bin_v1.sources DEFAULT VALUES"))).SqlState);
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE");
            Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT has_function_privilege('wp1057_member','cp6_space_bin_v1.apply(uuid,uuid,uuid,text)','EXECUTE')
                AND NOT has_function_privilege('wp1057_reader','cp6_space_bin_v1.apply(uuid,uuid,uuid,text)','EXECUTE')
                AND NOT has_table_privilege('wp1057_master','cp6_space_bin_v1.sources','SELECT')
                AND NOT EXISTS (
                  SELECT FROM (
                    SELECT nspacl acl FROM pg_namespace WHERE nspname='cp6_space_bin_v1'
                    UNION ALL SELECT relacl FROM pg_class WHERE relnamespace='cp6_space_bin_v1'::regnamespace
                    UNION ALL SELECT proacl FROM pg_proc WHERE pronamespace='cp6_space_bin_v1'::regnamespace
                  ) grants CROSS JOIN LATERAL aclexplode(acl) a
                  WHERE a.grantee IN (0,'wp1057_member'::regrole)
                ) AS "Value"
                """).SingleAsync());
            var switched = false;
            hook.Before = async command =>
            {
                if (!command.CommandText.Contains("SELECT cp6_space_bin_v1.apply(")) return;
                await using var role = new NpgsqlCommand("SET LOCAL ROLE wp1057_member",
                    (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
                await role.ExecuteNonQueryAsync();
                switched = true;
            };
            await WriteDirectory(h, p, _ => h.Db.Database.ExecuteSqlRawAsync("RESET ROLE"));
            hook.Before = null;
            Assert.True(switched);
            await h.Db.Database.ExecuteSqlRawAsync("REVOKE wp1057_group FROM wp1057_member");
            Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT NOT has_function_privilege('wp1057_member','cp6_space_bin_v1.apply(uuid,uuid,uuid,text)','EXECUTE')
                  AND NOT has_table_privilege('wp1057_member','cp6_space_bin_v1.sources','SELECT') AS "Value"
                """).SingleAsync());
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE");
            await h.Db.Database.CloseConnectionAsync();
        }
        Assert.Equal(2, await h.Db.WmsBins.CountAsync(x => x.WarehouseCd == p.WarehouseCode));
        await SpaceMasterService.RemoveTombstoneBinsAsync(h.Db,
            await h.Db.WmsBins.Where(b => b.WarehouseCd == "LEGACY").Select(b => b.Id).ToListAsync(), default);
        await h.Db.SaveChangesAsync();
        Assert.False(await h.Db.WmsBins.AnyAsync(b => b.WarehouseCd == "LEGACY"));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_rollback_after_actual_writes_cannot_reuse_permission_or_commit_orphan_locations()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var p = await DirectoryPair(h);
        await BindDirectory(h, p);
        var saved = false;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("SELECT cp6_space_bin_v1.apply(") || saved) return;
            await using var sp = new NpgsqlCommand("SAVEPOINT directory_only",
                (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
            await sp.ExecuteNonQueryAsync();
            saved = true;
        };
        var rolled = false;
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => WriteDirectory(h, p, async _ =>
        {
            Assert.True(saved);
            Assert.Equal(2, await h.Db.WmsBins.AsNoTracking().CountAsync());
            await h.Db.Database.ExecuteSqlRawAsync("ROLLBACK TO SAVEPOINT directory_only");
            Assert.Empty(await h.Db.WmsBins.AsNoTracking().ToListAsync());
            var denied = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT cp6_space_bin_v1.apply({h.Tenant},{p.ExecutionId},{h.User},{Digest(Encode(p))})
                """));
            Assert.Equal("SPACE_BIN_FENCE_REQUIRED", denied.MessageText);
            await h.Db.Database.ExecuteSqlRawAsync("ROLLBACK TO SAVEPOINT directory_only; RELEASE SAVEPOINT directory_only");
            rolled = true;
        }));
        hook.Before = null;
        Assert.True(rolled);
        Assert.Equal("SPACE_BIN_EVIDENCE_STALE", error.Message);
        await NoDirectoryEffects(h);
        Assert.Equal(2, (await WriteDirectory(h, p)).Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_serialization_restarts_outer_transaction_and_unknown_recovers_committed_member_keys()
    {
        var hook = new StartWriteHook();
        var fault = new CommitFault();
        await using var h = await Seed(hook, fault);
        var p = await DirectoryPair(h);
        await BindDirectory(h, p);
        var attempts = 0;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("SELECT cp6_space_bin_v1.apply(")) return;
            if (++attempts == 1)
            {
                await using var conflict = new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                    (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
                await conflict.ExecuteNonQueryAsync();
            }
            fault.Armed = true;
        };
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            EngineeringIterationService.RetrySerialization(() => WriteDirectory(h, p), default));
        hook.Before = null;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", error.Message);
        Assert.Equal(2, attempts);
        foreach (var m in p.Cut.Members)
        {
            var operation = m.MappingDecision!.Id;
            var actual = await LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.Location, "query", false,
                (access, ct) => LocationDrafts(h).ReadSpaceOperationOwnedAsync(access, operation, m.MappingDecision, SpaceTargets(h), ct));
            Assert.Equal(m.OperationalLocationId, actual.LocationId);
            Assert.Equal(m.MappingDecision, actual.Decision);
        }
        Assert.Equal(2, await h.Db.WmsBins.CountAsync());
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_bin_v1.batches
            WHERE tenant_id={h.Tenant} AND execution_id={p.ExecutionId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_old_generation_and_cross_warehouse_parent_fail_while_legacy_stays_unmanaged()
    {
        await using var h = await Seed();
        h.Db.Warehouses.Add(new() { WarehouseCd = "LEGACY", WarehouseName = "模拟旧仓" });
        var parent = new Location { WarehouseCd = "LEGACY", LocationCd = "PARENT", CapacityQty = 18, ReservedCapacityQty = 9 };
        h.Db.Locations.Add(parent);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var p = await DirectoryPair(h);
        await BindDirectory(h, p);
        var newer = p with { ExecutionId = Guid.NewGuid(), Generation = 2, Epoch = 2 };
        await BindDirectory(h, newer);
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => WriteDirectory(h, p));
        Assert.Equal("SPACE_BIN_EVIDENCE_STALE", stale.Message);
        Assert.False(await h.Db.WmsBins.AnyAsync());
        Assert.True(await h.Db.Locations.AnyAsync(l => l.Id == parent.Id));
        var source = new CP6.Entity.DomainModels.Space.Space_Location
        {
            Id = Guid.NewGuid(), LocationCode = "SIMULATED-FOREIGN", Version = 3,
            FloorId = await h.Db.Space_Floors.Where(f => f.SiteId == p.Site.Id).Select(f => f.Id).SingleAsync()
        };
        h.Db.Space_Locations.Add(source);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var foreign = new SpaceTargetMappingV1(source.Id, source.Id, "CREATE", null, new("CHILD", 2, parent.Id, null));
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => SpaceTargets(h).PublishAsync(p.Cut.WarehouseId,
            Guid.NewGuid(), new(Guid.NewGuid(), null, [source.Id], [foreign])));
        Assert.Equal(404, hidden.Status);
        var legacy = await h.Db.Warehouses.AsNoTracking().SingleAsync(w => w.WarehouseCd == "LEGACY");
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => LocationDrafts(h).ContextAsync(legacy.Id));
        var legacyId = Guid.NewGuid();
        h.Db.WmsBins.Add(new() { Id = legacyId, WarehouseCd = "LEGACY", LocationCode = "UNMANAGED", Version = 1 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.True((await new WmsBinDeactivator(h.Db).DeactivateAsync(new()
            { LocationId = legacyId, WarehouseCd = "LEGACY", LocationCode = "UNMANAGED", Version = 2 })).Success);
        Assert.Empty(await SpaceBinIsolationV1.FindAsync(h.Db, [(legacyId,"LEGACY","UNMANAGED")], default));
        await SpaceMasterService.RemoveTombstoneBinsAsync(h.Db, [legacyId], default);
        await h.Db.SaveChangesAsync();
        Assert.Empty(await h.Db.WmsBins.AsNoTracking().ToListAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceBinAdoption_final_check_counts_actual_extra_rows_and_rejects_staged_precheck()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await BindDirectory(h, p);
        var extra = false;
        var failed = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => WriteDirectory(h, p, async _ =>
        {
            // 另一个旧仓的写入单独执行合法，但不能混入这笔采用。
            h.Db.WmsBins.Add(new() { WarehouseCd = "LEGACY", LocationCode = "EXTRA", IsActive = false, Version = 3 });
            await h.Db.SaveChangesAsync();
            extra = true;
        }));
        Assert.True(extra);
        Assert.Equal("SPACE_BIN_EVIDENCE_STALE", failed.Message);
        await NoDirectoryEffects(h);

        var staged = p.Cut with { OperationId = Guid.NewGuid() };
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.Location, "query", true, async (access, ct) =>
            {
                var store = new SpaceTargetDefinitionStoreV1(h.Db);
                await store.Store(staged, ct);
                Assert.Null(await store.Precheck(staged.OperationId, null, ct));
                await DirectoryWriter(h).BindOwnedAsync(access,
                    p with { ExecutionId = Guid.NewGuid(), Generation = 2, Cut = staged }, DateTimeOffset.UtcNow.AddMinutes(10), ct);
                return true;
            }));
        Assert.Equal(404, error.Status);
        await NoDirectoryEffects(h);
        var sameId = Guid.Parse(p.ExecutionId.ToString("D").ToUpperInvariant());
        Assert.Equal(2, (await WriteDirectory(h, p with { ExecutionId = sameId })).Length);
    }
}
