using System.Collections.Immutable;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Space;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using KindJournal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 仅模拟专业批准与字典。原件、持锁、顶层事务号及可见性均由隔离 PostgreSQL 提供。
    private sealed class SimulatedKinds(Guid sandbox) : ILocationKindSourceV1
    {
        public Guid? SandboxId => sandbox;
        public string DecisionOwner => "SIMULATED.Approval";
        public string DictionaryOwner => "SIMULATED.Dictionary";
        internal Func<CP6Context, CancellationToken, Task>? OnHold;
        internal int Reads;

        internal static Task Install(CP6Context db) => db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS public.wp1058_simulated_source(
              tenant uuid NOT NULL, id uuid NOT NULL, body bytea NOT NULL, enabled boolean NOT NULL DEFAULT true,
              writer xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant,id))
            """);

        internal static async Task Approve(CP6Context db, LocationKindCommandV1 command)
        {
            foreach (var change in command.Changes)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO public.wp1058_simulated_source(tenant,id,body)
                    VALUES({db.CurrentTenantId},{change.Decision.Id},{KindJournal.Encode(new LocationKindApprovalV1(command.OperationId, change))})
                    """);
        }

        private sealed record Proof(byte[] Body, string Writer);
        public async Task<LocationKindHeldV1?> HoldAsync(CP6Context db, Guid id, CancellationToken ct)
        {
            Reads++;
            if (OnHold != null) await OnHold(db, ct);
            var row = await db.Database.SqlQuery<Proof>($"""
                SELECT body AS "Body", writer::text AS "Writer" FROM public.wp1058_simulated_source
                WHERE tenant={db.CurrentTenantId} AND id={id} AND enabled FOR SHARE
                """).SingleOrDefaultAsync(ct);
            return row == null ? null : new(JsonSerializer.Deserialize<LocationKindApprovalV1>(row.Body)!,
                db.Database.CurrentTransaction!.TransactionId, row.Writer, row.Writer);
        }
    }

    private sealed record KindSetup(LocationKindAddressV1 A, LocationKindAddressV1 B, SimulatedKinds Source,
        OperationsOwnerV1 Authority, LocationKindOwnerV1 Master);

    private static OperationsOwnerV1 KindAuthority(Harness h, Func<CancellationToken, Task<Guid>>? actor = null,
        IMesCompletionSessionsV1? sessions = null)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var (resource, fields) in new (string, string[])[]
        {
            ("wms-warehouse", ["AddressText","ManagerCd","Remarks","WarehouseName"]),
            ("wms-location", ["Barcode","LocationName"]), ("space-site", []), ("mes-machine", []),
            ("wms-slotting", ["ApproverCd","RecommendationsJson","Remarks"]),
            ("wms-stock", ["UnitPrice"]), ("wms-outbound-order", ["UnitPrice"]),
            ("wms-mobile", ["AssignedTo","ExceptionDescription","Instruction","Remarks"])
        })
        {
            catalog.RegisterScope(resource, resource, resource == "space-site" ? [5] : [1,2,3,4,5], 5);
            catalog.RegisterFields(resource, fields.Select(f => new FieldRegistry.Field(f, f)));
        }
        catalog.Seal();
        return new(h.Db, new OperationsHttp { HttpContext = h.Http }, actor ?? (_ => Task.FromResult(h.User)), catalog.Capture, sessions);
    }

    private static async Task<KindSetup> KindSeed(Harness h)
    {
        await RegisterScope(h);
        var (warehouse, a) = await HierarchySetup(h);
        await EngineeringAction(h, "space-site", "query");
        foreach (var action in new[] { "kind-register", "kind-revoke", "block" })
            await EngineeringAction(h, "wms-location", action);
        var site = new Space_Site { SiteCode = "K-SITE", SiteName = "隔离站点", WarehouseCd = "TREE" };
        var b = new Location { WarehouseCd = "TREE", LocationCd = "B02", AreaCd = "B",
            LocationLevel = 1, IsPickable = true, Creator = "price-owner" };
        h.Db.Space_Sites.Add(site);
        h.Db.Locations.Add(b);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await Hierarchy(h).SaveAsync(warehouse, Policy());
        await SimulatedKinds.Install(h.Db);
        var sandbox = Guid.NewGuid();
        var address = new LocationKindAddressV1(h.Tenant, ScopeEnvironment, sandbox, warehouse, site.Id, a);
        var source = new SimulatedKinds(sandbox);
        var authority = KindAuthority(h);
        return new(address, address with { LocationId = b.Id }, source, authority,
            new(h.Db, authority, ScopeFence(h), sandbox, source));
    }

    private static LocationKindChangeV1 KindChange(LocationKindAddressV1 address, string code = "SIM-A",
        LocationKindVersionV1? prior = null, bool revoke = false)
    {
        var id = Guid.NewGuid();
        return new(address, prior?.Reference, revoke ? "REVOKE" : "REGISTER", code,
            prior?.Change.Dictionary ?? new("SIMULATED.Dictionary", Guid.NewGuid(), "1", KindJournal.Digest(KindJournal.Encode("SIMULATED"))),
            new("SIMULATED.Approval", id, "1", KindJournal.Digest(KindJournal.Encode(id))),
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private static async Task<LocationKindCommandV1> ApprovedKinds(Harness h, params LocationKindChangeV1[] changes)
    {
        var command = new LocationKindCommandV1(Guid.NewGuid(), [.. changes]);
        await SimulatedKinds.Approve(h.Db, command);
        return command;
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_approved_source_roundtrip_holds_committed_dictionary_and_decision()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var c = KindChange(f.A);
        var request = await ApprovedKinds(h, c);
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        var held = await f.Source.HoldAsync(h.Db, c.Decision.Id, default);
        Assert.NotNull(held);
        Assert.Equal(tx.TransactionId, held.TransactionId);
        Assert.True(held.Approval == new LocationKindApprovalV1(request.OperationId, c), "批准原文往返不一致");
        Assert.True(ulong.TryParse(held.DecisionWriter, out var v) && v > 2, "决定写事务无效");
        Assert.True(ulong.TryParse(held.DictionaryWriter, out var d) && d > 2, "字典写事务无效");
        var store = new LocationKindStoreV1(h.Db);
        Assert.True(await store.ValidWindow(c, default), "已批准原件的有效窗不含当前数据库时间");
        Assert.True(await store.CommittedSource(held, default), "未识别到已提交的写事务");
        await tx.RollbackAsync();
        Assert.Equal("NOT_REGISTERED", (await f.Master.CheckAsync(request)).State);
    }

    private static async Task<string> KindHidden(Func<Task> read)
    {
        var ex = await Assert.ThrowsAsync<OrderPriceCorrectionException>(read);
        Assert.Equal(404, ex.Status);
        return JsonSerializer.Serialize(new { ex.Status, ex.Message });
    }

    private static Task<int> KindRows(Harness h) => h.Db.Database.SqlQuery<int>($"""
        SELECT ((SELECT count(*) FROM cp6_location_kind_v1.versions WHERE tenant_id={h.Tenant}) +
          (SELECT count(*) FROM cp6_location_kind_v1.heads WHERE tenant_id={h.Tenant}) +
          (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
            AND owner={LocationKindOwnerV1.Owner}))::int AS "Value"
        """).SingleAsync();

    [CurrentPermissionPostgresFact]
    public async Task Kind58_versions_rename_exact_predecessor_revoke_and_recovery()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var master = f.Master;
        var command = await ApprovedKinds(h, KindChange(f.A), KindChange(f.B, "SIM-B"));
        Assert.Equal("NOT_REGISTERED", (await master.CheckAsync(command)).State);
        var first = await master.ApplyAsync(command);
        Assert.Equal(5, await KindRows(h));
        Assert.Equal(KindJournal.Encode(first), KindJournal.Encode(await master.ApplyAsync(command)));
        Assert.Equal(KindJournal.Encode(first), KindJournal.Encode(await master.RecoverAsync(f.A, command.OperationId)));
        Assert.Equal("REGISTERED", (await master.CheckAsync(command)).State);
        var a = await master.HistoryAsync(f.A, 1);
        var b = await master.HistoryAsync(f.B, 1);
        Assert.NotEqual(a.Reference, b.Reference);
        await h.Db.Locations.Where(l => l.Id == f.A.LocationId).ExecuteUpdateAsync(s => s.SetProperty(l => l.LocationName, "新名称"));
        Assert.Equal(a, (await master.CurrentAsync(f.A)).Current);
        var conflict = command with { Changes = [command.Changes[0] with { Code = "SIM-C" }, command.Changes[1]] };
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => master.ApplyAsync(conflict))).Status);
        var wrong = await ApprovedKinds(h, KindChange(f.A, "SIM-C", b));
        Assert.Equal("REJECTED", (await master.CheckAsync(wrong)).State);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => master.ApplyAsync(wrong))).Status);
        var second = await ApprovedKinds(h, KindChange(f.A, "SIM-C", a));
        var next = Assert.Single((await master.ApplyAsync(second)).Versions);
        Assert.Equal(2, next.Revision);
        Assert.Equal(a, await master.HistoryAsync(f.A, 1));
        await master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A, "SIM-C", next, revoke: true)));
        Assert.Equal("NO_ELIGIBLE_TARGET", (await master.CurrentAsync(f.A)).State);
        Assert.Equal("REVOKE", (await master.HistoryAsync(f.A, 3)).Change.Action);
        Assert.Equal(a, await master.HistoryAsync(f.A, 1));
        Assert.Equal(KindJournal.Encode(first), KindJournal.Encode(await master.ApplyAsync(command)));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_missing_bound_source_expiry_site_and_controls_fail_closed()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var prod = new LocationKindOwnerV1(h.Db, f.Authority, ScopeFence(h));
        var real = f.A with { SandboxId = null };
        Assert.Equal("UNKNOWN", (await prod.CurrentAsync(real)).State);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => prod.ApplyAsync(new(Guid.NewGuid(), [KindChange(real)])));
        var invalid = new LocationKindOwnerV1(h.Db, f.Authority, ScopeFence(h), null, f.Source);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => invalid.ApplyAsync(new(Guid.NewGuid(), [KindChange(real)])));
        var original = KindChange(f.A);
        var command = await ApprovedKinds(h, original);
        foreach (var bad in new[] { original with { Decision = original.Decision with { Owner = "OTHER" } },
            original with { Dictionary = original.Dictionary with { Version = "" } },
            original with { Decision = original.Decision with { Id = Guid.Empty } },
            original with { Decision = original.Decision with { Digest = null! } },
            original with { Code = "other" }, original with { Dictionary = null! } })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(command with { Changes = [bad] }));
        var expired = await ApprovedKinds(h, KindChange(f.B) with { Until = DateTimeOffset.UtcNow.AddHours(-1) });
        Assert.Equal("REJECTED", (await f.Master.CheckAsync(expired)).State);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(expired));
        Assert.Equal(0, await KindRows(h));
        await f.Master.ApplyAsync(command);
        var other = new Space_Site { SiteCode = "AMBIGUOUS", SiteName = "同仓站点", WarehouseCd = "TREE" };
        h.Db.Space_Sites.Add(other);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal("UNKNOWN", (await f.Master.CurrentAsync(f.A)).State);
        await h.Db.Space_Sites.ExecuteUpdateAsync(s => s.SetProperty(x => x.WarehouseCd, (string?)null));
        Assert.Equal("UNKNOWN", (await f.Master.CurrentAsync(f.A)).State);
        await h.Db.Space_Sites.Where(x => x.Id == f.A.SiteId).ExecuteUpdateAsync(s => s.SetProperty(x => x.WarehouseCd, "TREE"));
        var control = await Controls(h).ReadAsync(f.A.LocationId);
        await Controls(h).BlockAsync(f.A.LocationId, control.Etag, Block());
        Assert.Equal("NO_ELIGIBLE_TARGET", (await f.Master.CurrentAsync(f.A)).State);
        Assert.Equal(original, (await f.Master.HistoryAsync(f.A, 1)).Change);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_concurrent_first_version_and_late_replay_apply_only_once()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var left = await ApprovedKinds(h, KindChange(f.A));
        var right = await ApprovedKinds(h, KindChange(f.A, "SIM-B"));
        async Task<int> Write(LocationKindCommandV1 command)
        {
            await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            var other = h with { Db = db };
            var actor = new LocationKindOwnerV1(db, KindAuthority(other), ScopeFence(other), f.A.SandboxId, f.Source);
            try { await actor.ApplyAsync(command); return 200; }
            catch (OrderPriceCorrectionException e) { return e.Status; }
        }
        var results = await Task.WhenAll(Write(left), Write(right));
        Assert.Equal([200, 412], results.Order().ToArray());
        var winner = results[0] == 200 ? left : right;
        var replay = await Task.WhenAll(Write(winner), Write(winner));
        Assert.Equal([200, 200], replay);
        Assert.Equal(3, await KindRows(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_own_approval_savepoint_and_staged_operation_are_never_committed_evidence()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        foreach (var stage in new[] { "direct", "open", "released", "rolled-back" })
        {
            var request = new LocationKindCommandV1(Guid.NewGuid(), [KindChange(f.A)]);
            f.Source.OnHold = async (db, ct) =>
            {
                f.Source.OnHold = null;
                var tx = db.Database.CurrentTransaction!;
                if (stage != "direct") await tx.CreateSavepointAsync("source", ct);
                await SimulatedKinds.Approve(db, request);
                if (stage == "released") await tx.ReleaseSavepointAsync("source", ct);
                if (stage == "rolled-back") await tx.RollbackToSavepointAsync("source", ct);
            };
            var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(request));
            Assert.Equal("LOCATION_KIND_SOURCE_UNPROVEN", rejected.Message);
            Assert.Equal(0, await KindRows(h));
        }
        var command = await ApprovedKinds(h, KindChange(f.A));
        foreach (var stage in new[] { "open", "released", "rolled-back" })
        {
            var staged = false;
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Authority.ExecuteAsync<int>("wms-location", "query", true, async (access, ct) =>
                {
                    var tx = h.Db.Database.CurrentTransaction!;
                    await tx.CreateSavepointAsync("write", ct);
                    await f.Master.ApplyOwnedAsync(access, command, ct);
                    staged = true;
                    if (stage == "released") await tx.ReleaseSavepointAsync("write", ct);
                    if (stage == "rolled-back") await tx.RollbackToSavepointAsync("write", ct);
                    Assert.Null(await new LocationKindStoreV1(h.Db).Committed(command.OperationId, ct));
                    Assert.Null((await f.Master.ResolveOwnedAsync(access, [f.A], ct)).Single().Current);
                    if (stage == "rolled-back") return 1;
                    throw new OrderPriceCorrectionException("OUTER_ROLLBACK", 409);
                }));
            Assert.True(staged, failure.Message);
            Assert.Equal(stage == "rolled-back" ? "LOCATION_KIND_ORIGINAL_UNAVAILABLE" : "OUTER_ROLLBACK", failure.Message);
            Assert.Equal(0, await KindRows(h));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_current_history_once_in_both_orders_and_reacquire_after_savepoint()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var f = await KindSeed(h);
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A)));
        foreach (var historyFirst in new[] { false, true })
        {
            int kinds = 0, sites = 0, hierarchy = 0, controls = 0;
            hook.Before = cmd =>
            {
                if (cmd.CommandText == "SELECT cp6_location_kind_v1.lock_read()") kinds++;
                if (cmd.CommandText.StartsWith("LOCK TABLE public.\"Space_Site\"", StringComparison.Ordinal)) sites++;
                if (cmd.CommandText.StartsWith("LOCK TABLE cp6_location_hierarchy_v1.heads", StringComparison.Ordinal)) hierarchy++;
                if (cmd.CommandText.StartsWith("LOCK TABLE cp6_location_control_v1.controls", StringComparison.Ordinal)) controls++;
                return Task.CompletedTask;
            };
            await f.Authority.ExecuteAsync("wms-location", "query", false, async (access, ct) =>
            {
                async Task Read(bool history)
                {
                    if (history) await f.Master.HistoryOwnedAsync(access, f.A, 1, ct);
                    else Assert.NotNull((await f.Master.ResolveOwnedAsync(access, [f.A], ct)).Single().Current);
                }
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("locks", ct);
                await Read(historyFirst);
                await Read(!historyFirst);
                Assert.Equal((1,1,1,1), (kinds,sites,hierarchy,controls));
                await tx.RollbackToSavepointAsync("locks", ct);
                await Read(!historyFirst);
                await Read(historyFirst);
                return true;
            });
            Assert.Equal((2,2,2,2), (kinds,sites,hierarchy,controls));
            hook.Before = null;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_real_draft_stays_quarantined_and_cannot_receive_a_type()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        var setup = await LocationDraftSetup(h);
        var draft = await LocationDrafts(h).CreateAsync(setup.Warehouse, setup.Command);
        await EngineeringAction(h, "wms-location", "kind-register");
        var source = new SimulatedKinds(Guid.NewGuid());
        await SimulatedKinds.Install(h.Db);
        var master = new LocationKindOwnerV1(h.Db, KindAuthority(h), ScopeFence(h), source.SandboxId, source);
        var location = new LocationKindAddressV1(h.Tenant, ScopeEnvironment, source.SandboxId,
            draft.WarehouseId, draft.SiteId, draft.LocationId);
        var cmd = await ApprovedKinds(h, KindChange(location));
        Assert.Equal("NO_ELIGIBLE_TARGET", (await master.CurrentAsync(location)).State);
        Assert.Equal("LOCATION_KIND_NOT_ELIGIBLE", (await master.CheckAsync(cmd)).Reason);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => master.ApplyAsync(cmd));
        Assert.Equal(0, await KindRows(h));
        var after = await LocationDrafts(h).ReadAsync(setup.Warehouse, draft.LocationId);
        Assert.Equal("QUARANTINED", after.InitializationState);
        Assert.False(after.AdmissionGrant);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_source_must_still_be_current_on_last_hold_and_on_every_read()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var c = await ApprovedKinds(h, KindChange(f.A));
        var id = c.Changes[0].Decision.Id;
        Task Disable(CP6Context db) => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.wp1058_simulated_source SET enabled=false,writer=pg_current_xact_id()
            WHERE tenant={h.Tenant} AND id={id}
            """);
        f.Source.OnHold = (db, _) => f.Source.Reads == 2 ? Disable(db) : Task.CompletedTask;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(c));
        Assert.Equal(0, await KindRows(h));
        f.Source.OnHold = null;
        await f.Master.ApplyAsync(c);
        await Disable(h.Db);
        Assert.Equal("UNKNOWN", (await f.Master.CurrentAsync(f.A)).State);
        Assert.Equal(c.Changes[0], (await f.Master.HistoryAsync(f.A, 1)).Change);
        Assert.Equal("REGISTERED", (await f.Master.CheckAsync(c)).State);
        await RevokeTransferAction(h, "wms-location", "query");
        Assert.Equal(await KindHidden(() => f.Master.RecoverAsync(f.A, c.OperationId)),
            await KindHidden(() => f.Master.HistoryAsync(f.A, 999)));
    }

    private sealed class KindCommitProbe : DbTransactionInterceptor
    {
        internal bool Lose;
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (!Lose) return Task.CompletedTask;
            Lose = false;
            throw new IOException("隔离库已提交，丢失回包");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_second_end_final_rights_rollback_retry_and_lost_commit_reply()
    {
        var probe = new KindCommitProbe();
        await using var h = await Seed(probe);
        var f = await KindSeed(h);
        var command = await ApprovedKinds(h, KindChange(f.A), KindChange(f.B));
        var last = command.Changes[1];
        var failed = command with { Changes = [command.Changes[0], last with { Code = "SIM-WRONG" }] };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(failed));
        Assert.Equal(0, await KindRows(h));
        var holds = 0;
        f.Source.OnHold = async (db, ct) =>
        {
            if (++holds == 3) await db.Sys_RoleActions.Where(x => x.MenuId == 402 && x.ActionCode == "kind-register")
                .ExecuteDeleteAsync(ct);
        };
        await KindHidden(() => f.Master.ApplyAsync(command));
        Assert.Equal(0, await KindRows(h));
        var aborts = 0;
        f.Source.OnHold = async (db, ct) =>
        {
            if (aborts++ == 0) await db.Database.ExecuteSqlRawAsync(
                "DO $$ BEGIN RAISE EXCEPTION USING ERRCODE='40001', MESSAGE='隔离重试'; END $$", ct);
        };
        probe.Lose = true;
        var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(command));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", lost.Message);
        Assert.True(aborts >= 5);
        f.Source.OnHold = null;
        var result = await f.Master.RecoverAsync(f.B, command.OperationId);
        Assert.Equal(KindJournal.Encode(result), KindJournal.Encode(await f.Master.ApplyAsync(command)));
        Assert.Equal(5, await KindRows(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_history_original_current_and_conflict_share_one_disclosure_gate()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var c = await ApprovedKinds(h, KindChange(f.A), KindChange(f.B));
        await f.Master.ApplyAsync(c);
        var hidden = await KindHidden(() => f.Master.HistoryAsync(f.A, 99));
        Assert.Equal(hidden, await KindHidden(() => f.Master.RecoverAsync(f.A, Guid.NewGuid())));
        foreach (var wrong in new[] { f.A with { TenantId = Guid.NewGuid() }, f.A with { EnvironmentId = Guid.NewGuid() },
            f.A with { SandboxId = Guid.NewGuid() }, f.A with { WarehouseId = Guid.NewGuid() },
            f.A with { SiteId = Guid.NewGuid() }, f.A with { LocationId = Guid.NewGuid() } })
        {
            Assert.Equal(hidden, await KindHidden(() => f.Master.HistoryAsync(wrong, 1)));
            Assert.Equal(hidden, await KindHidden(() => f.Master.RecoverAsync(wrong, c.OperationId)));
        }
        await h.Db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, "B"));
        Assert.Equal(hidden, await KindHidden(() => f.Master.RecoverAsync(f.B, c.OperationId)));
        Assert.Equal(hidden, await KindHidden(() => f.Master.HistoryAsync(f.A, 1)));
        Assert.Equal(hidden, await KindHidden(() => f.Master.ApplyAsync(c with { Changes = [c.Changes[1]] })));
        await h.Db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, "*"));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "wms-location", FieldName = "LocationName", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(hidden, await KindHidden(() => f.Master.HistoryAsync(f.A, 1)));
        Assert.Equal(hidden, await KindHidden(() => f.Master.RecoverAsync(f.A, c.OperationId)));
        await h.Db.WmsRoleScopes.ExecuteDeleteAsync();
        Assert.Equal(hidden, await KindHidden(() => f.Master.CheckAsync(c)));
        Assert.Equal(hidden, await KindHidden(() => f.Master.RecoverAsync(f.A, Guid.NewGuid())));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_future_and_expiration_at_last_hold_abort_both_ends()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var future = await ApprovedKinds(h, KindChange(f.A) with { From = DateTimeOffset.UtcNow.AddHours(2) });
        Assert.Equal("LOCATION_KIND_OUTSIDE_WINDOW", (await f.Master.CheckAsync(future)).Reason);
        Assert.Equal("LOCATION_KIND_OUTSIDE_WINDOW",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(future))).Message);
        var until = DateTimeOffset.UtcNow.AddSeconds(3);
        var expiring = await ApprovedKinds(h, KindChange(f.A) with { Until = until }, KindChange(f.B) with { Until = until });
        int held = 0;
        f.Source.OnHold = async (_, ct) =>
        {
            if (++held == 3)
            {
                var delay = until - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(100);
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            }
        };
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(expiring));
        Assert.Equal(3, held);
        Assert.Equal(412, error.Status);
        Assert.Equal(0, await KindRows(h));
        Assert.Equal(await KindHidden(() => f.Master.RecoverAsync(f.A, expiring.OperationId)),
            await KindHidden(() => f.Master.HistoryAsync(f.B, 1)));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_orphan_role_does_not_reactivate_and_admin_has_no_implicit_kind_actions()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var cmd = await ApprovedKinds(h, KindChange(f.A));
        await h.Db.Sys_MenuActions.Where(a => a.MenuId == 402 && a.ActionCode == "kind-register").ExecuteDeleteAsync();
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == 402 && a.ActionCode == "kind-revoke").ExecuteDeleteAsync();
        h.Db.Sys_Roles.Add(new() { RoleId = 1, RoleName = "管理员" });
        h.Db.Sys_UserRoles.Add(new() { UserId = h.User, RoleId = 1 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        CP6.WebApi.Seed.WmsPermissionSeed.EnsureSeeded(h.Db);
        h.Db.ChangeTracker.Clear();
        Assert.False(await h.Db.Sys_MenuActions.AnyAsync(a => a.MenuId == 402 && a.ActionCode == "kind-register"));
        Assert.True(await h.Db.Sys_RoleActions.AnyAsync(a => a.MenuId == 402 && a.RoleId == 72 && a.ActionCode == "kind-register"));
        Assert.False(await h.Db.Sys_RoleActions.AnyAsync(a => a.MenuId == 402 && a.RoleId == 1 &&
            (a.ActionCode == "kind-register" || a.ActionCode == "kind-revoke")));
        var hidden = await KindHidden(() => f.Master.ApplyAsync(cmd));
        Assert.Equal(0, await KindRows(h));
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == 402 && a.ActionCode == "kind-register").ExecuteDeleteAsync();
        CP6.WebApi.Seed.WmsPermissionSeed.EnsureSeeded(h.Db);
        h.Db.ChangeTracker.Clear();
        Assert.Equal(2, await h.Db.Sys_MenuActions.CountAsync(a => a.MenuId == 402 &&
            (a.ActionCode == "kind-register" || a.ActionCode == "kind-revoke")));
        Assert.Equal(hidden, await KindHidden(() => f.Master.ApplyAsync(cmd)));
        await EngineeringAction(h, "wms-location", "kind-register");
        var first = Assert.Single((await f.Master.ApplyAsync(cmd)).Versions);
        var revoke = await ApprovedKinds(h, KindChange(f.A, "SIM-A", first, true));
        Assert.Equal(hidden, await KindHidden(() => f.Master.ApplyAsync(revoke)));
        Assert.Equal(first, (await f.Master.CurrentAsync(f.A)).Current);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_first_end_expires_while_waiting_for_second_final_hold()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var ends = new[] { f.A, f.B }.OrderBy(x => x.LocationId).ToArray();
        var until = DateTimeOffset.UtcNow.AddSeconds(3);
        var cmd = await ApprovedKinds(h, KindChange(ends[0]) with { Until = until }, KindChange(ends[1]));
        int holds = 0;
        f.Source.OnHold = async (db, ct) =>
        {
            if (++holds != 4) return;
            await KindWaitUntilExpired(db, cmd.Changes[0], ct);
        };
        var result = await Record.ExceptionAsync(() => f.Master.ApplyAsync(cmd));
        Assert.Equal(4, holds);
        var rows = await KindRows(h);
        Assert.True(rows == 0, $"第二端最终复核时数据库已确认第一端过期，版本、头、操作合计应为 0，实际 {rows}。");
        var error = Assert.IsType<OrderPriceCorrectionException>(result);
        Assert.Equal((412, "LOCATION_KIND_OUTSIDE_WINDOW"), (error.Status, error.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_expired_first_end_rejected_immediately_and_both_valid_until_final_authority()
    {
        var reads = new CommandHook();
        var writes = new StartWriteHook();
        await using var h = await Seed(reads, writes);
        var f = await KindSeed(h);
        var (service, input, move) = await KindSlot(h, f);
        var ends = new[] { f.A, f.B }.OrderBy(x => x.LocationId).ToArray();
        var expired = await ApprovedKinds(h, KindChange(ends[0]) with { Until = DateTimeOffset.UtcNow.AddHours(-1) },
            KindChange(ends[1]));
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(expired));
        Assert.Equal((422, "LOCATION_KIND_OUTSIDE_WINDOW"), (failure.Status, failure.Message));
        Assert.Equal(1, f.Source.Reads);
        Assert.Equal(0, await KindRows(h));

        var valid = await ApprovedKinds(h, KindChange(ends[0]), KindChange(ends[1], "SIM-B"));
        string last = "";
        reads.Before = writes.Before = cmd => { last = cmd.CommandText; return Task.CompletedTask; };
        var result = await f.Master.ApplyAsync(valid);
        void FinalClock()
        {
            Assert.Equal(2, last.Split("clock_timestamp()", StringSplitOptions.None).Length);
            last = "";
        }
        FinalClock();
        Assert.Equal(2, result.Versions.Length);
        foreach (var version in result.Versions)
        {
            Assert.Equal(version, (await f.Master.CurrentAsync(version.Change.Address)).Current);
            FinalClock();
        }
        var preview = await service.PreviewLocationKindsAsync(f.Master, input, SlotSelection(move), [f.A, f.B]);
        FinalClock();
        Assert.NotNull(preview.Draft);
        var revoke = await ApprovedKinds(h, KindChange(ends[0], "SIM-A", result.Versions[0], true)
            with { Until = DateTimeOffset.UtcNow.AddMinutes(-1) });
        Assert.Equal("LOCATION_KIND_OUTSIDE_WINDOW", (await f.Master.CheckAsync(revoke)).Reason);
        Assert.Equal("LOCATION_KIND_OUTSIDE_WINDOW",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Master.ApplyAsync(revoke))).Message);
        Assert.Equal(5, await KindRows(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_expiration_during_outer_authority_recheck_rolls_back_even_after_all_holds()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var until = DateTimeOffset.UtcNow.AddSeconds(3);
        var command = await ApprovedKinds(h, KindChange(f.A) with { Until = until }, KindChange(f.B));
        var waited = false;
        var owner = KindAuthority(h, async ct =>
        {
            if (f.Source.Reads == 4 && !waited)
            {
                await KindWaitUntilExpired(h.Db, command.Changes[0], ct);
                waited = true;
            }
            return h.User;
        });
        var master = new LocationKindOwnerV1(h.Db, owner, ScopeFence(h), f.A.SandboxId, f.Source);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => master.ApplyAsync(command));
        Assert.True(waited);
        Assert.Equal(412, error.Status);
        Assert.Equal(0, await KindRows(h));
    }

    [CurrentPermissionPostgresFact]
    public Task Kind58_nested_split_root_control() => KindSplitReads(0, false);

    [CurrentPermissionPostgresFact]
    public Task Kind58_nested_short_child_before_long_root() => KindSplitReads(1, false);

    [CurrentPermissionPostgresFact]
    public Task Kind58_nested_long_root_before_short_child() => KindSplitReads(1, true);

    [CurrentPermissionPostgresFact]
    public Task Kind58_nested_grandchild_contributes_to_root() => KindSplitReads(2, false);

    private async Task KindSplitReads(int depth, bool rootFirst)
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        var f = await KindSeed(h);
        await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await peer.Database.OpenConnectionAsync();
        var early = KindChange(f.A) with { Until = DateTimeOffset.UtcNow.AddSeconds(8) };
        await f.Master.ApplyAsync(await ApprovedKinds(h, early, KindChange(f.B, "SIM-B")));
        f.Source.Reads = 0;
        var waited = false;
        var clocks = 0;
        var auth = KindAuthority(h, async ct =>
        {
            if (!waited && f.Source.Reads == 4)
            {
                Assert.NotEqual(((Npgsql.NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                    ((Npgsql.NpgsqlConnection)peer.Database.GetDbConnection()).ProcessID);
                Assert.True(await new LocationKindStoreV1(peer).ValidWindow(early, ct));
                await KindWaitUntilExpired(peer, early, ct);
                waited = true;
            }
            return h.User;
        });
        var master = new LocationKindOwnerV1(h.Db, auth, ScopeFence(h), f.A.SandboxId, f.Source);
        hook.Before = cmd =>
        {
            if (cmd.CommandText.Contains("pg_catalog.clock_timestamp()", StringComparison.Ordinal)) clocks++;
            return Task.CompletedTask;
        };
        var error = await Record.ExceptionAsync(() => auth.ExecuteAsync(OperationsOwnerV1.Location, "query", false,
            async (root, ct) =>
            {
                async Task Read(OperationsAccessV1 access, LocationKindAddressV1 address) =>
                    Assert.Equal("CURRENT", (await master.ResolveOwnedAsync(access, [address], ct)).Single().State);
                if (rootFirst) await Read(root, f.B);
                // 根读取会缓存 query 子树。反序用独立动作，确保子回调排在根的长效回调之后。
                var child = root;
                for (var i = 0; i < depth; i++)
                    child = rootFirst ? await child.ActionAsync(OperationsOwnerV1.Location, "kind-register", ct)
                        : await child.SourceAsync(OperationsOwnerV1.Location, ct);
                await Read(child, f.A);
                if (!rootFirst) await Read(root, f.B);
                return true;
            }));
        hook.Before = null;
        Assert.True(waited);
        Assert.Equal(4, f.Source.Reads);
        Assert.Equal("UNKNOWN", (await master.CurrentAsync(f.A)).State);
        Assert.Equal("CURRENT", (await master.CurrentAsync(f.B)).State);
        var failure = Assert.IsType<OrderPriceCorrectionException>(error);
        Assert.Equal((412, "LOCATION_KIND_OUTSIDE_WINDOW"), (failure.Status, failure.Message));
        Assert.Equal(5, clocks); // 两次初读、两次持有复核、整批一次终检。
    }

    [CurrentPermissionPostgresFact]
    public Task Kind58_nested_writer_expiry_rolls_back_versions_heads_and_operation() => KindNestedWriterExpires(1);

    [CurrentPermissionPostgresFact]
    public Task Kind58_nested_grandchild_writer_expiry_rolls_back_versions_heads_and_operation() => KindNestedWriterExpires(2);

    private async Task KindNestedWriterExpires(int depth)
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var change = KindChange(f.A) with { Until = DateTimeOffset.UtcNow.AddSeconds(5) };
        var command = await ApprovedKinds(h, change);
        var waited = false;
        var auth = KindAuthority(h, async ct =>
        {
            if (!waited && f.Source.Reads == 2)
            {
                Assert.Equal(3, await KindRows(h));
                await KindWaitUntilExpired(h.Db, change, ct);
                waited = true;
            }
            return h.User;
        });
        var master = new LocationKindOwnerV1(h.Db, auth, ScopeFence(h), f.A.SandboxId, f.Source);
        var error = await Record.ExceptionAsync(() => auth.ExecuteAsync(OperationsOwnerV1.Location, "query", true,
            async (root, ct) =>
            {
                var access = root;
                for (var i = 0; i < depth; i++) access = await access.SourceAsync(OperationsOwnerV1.Location, ct);
                return await master.ApplyOwnedAsync(access, command, ct);
            }));
        Assert.True(waited);
        Assert.Equal(2, f.Source.Reads);
        Assert.Equal(0, await KindRows(h));
        var failure = Assert.IsType<OrderPriceCorrectionException>(error);
        Assert.Equal((412, "LOCATION_KIND_OUTSIDE_WINDOW"), (failure.Status, failure.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_nested_valid_writer_recovers_by_original_key()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var command = await ApprovedKinds(h, KindChange(f.A));
        var written = await f.Authority.ExecuteAsync(OperationsOwnerV1.Location, "query", true,
            async (root, ct) => await f.Master.ApplyOwnedAsync(await root.SourceAsync(OperationsOwnerV1.Location, ct), command, ct));
        Assert.Equal(3, await KindRows(h));
        Assert.Equal(KindJournal.Encode(written), KindJournal.Encode(await f.Master.RecoverAsync(f.A, command.OperationId)));
        Assert.Equal("CURRENT", (await f.Master.CurrentAsync(f.A)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_nested_every_linked_access_kind_shares_root_window()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        await EngineeringAction(h, "wms-stock", "query");
        // 逐一核对各派生方式的登记处是否归入同一根事务。真实批准的到期等待由解析和登记用例覆盖。
        var expired = KindChange(f.A) with { Until = DateTimeOffset.UtcNow.AddHours(-1) };
        Task<bool> Register(OperationsAccessV1 access, CancellationToken ct)
        {
            access.RequireLocationKindWindow(expired);
            return Task.FromResult(true);
        }
        async Task<string> Final(string resource, bool snapshot, Func<OperationsAccessV1, CancellationToken, Task> use)
        {
            var error = await Record.ExceptionAsync(() => f.Authority.ExecuteAsync(resource, "query", false,
                async (root, ct) =>
                {
                    root.RequireLocationKindWindow(KindChange(f.B));
                    await use(root, ct);
                    return true;
                }, stockQualitySnapshot: snapshot));
            return error is OrderPriceCorrectionException e ? $"{e.Status} {e.Message}" : error?.ToString() ?? "NONE";
        }
        const string location = OperationsOwnerV1.Location;
        var actual = new Dictionary<string, string>
        {
            ["动作"] = await Final(location, false, async (root, ct) =>
                await Register(await root.ActionAsync(location, "kind-register", ct), ct)),
            ["两层来源"] = await Final(location, false, async (root, ct) =>
                await Register(await (await root.SourceAsync(location, ct)).SourceAsync(OperationsOwnerV1.Warehouse, ct), ct)),
            ["独立观察"] = await Final(location, false, (root, ct) => root.EngineeringObservation(Register, ct)),
            ["终检内观察"] = await Final(location, false, (root, ct) =>
            {
                root.AtCommit(t => root.EngineeringFinalObservation(Register, t));
                return Task.CompletedTask;
            }),
            ["技术来源遍历"] = await Final(location, false, (root, ct) => root.ReadEngineeringSources(Register, ct)),
            ["库存质量快照"] = await Final(OperationsOwnerV1.Stock, true, async (root, ct) =>
                await Register(await root.ForStockQualitySnapshot(ScopeFence(h), ct), ct))
        };
        Assert.All(actual, row => Assert.Equal((row.Key, "412 LOCATION_KIND_OUTSIDE_WINDOW"), (row.Key, row.Value)));
        // 同一 Owner 的下一笔事务不带入上面的过期窗。
        Assert.Equal("NONE", await Final(location, false, (_, _) => Task.CompletedTask));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_nested_access_outside_root_final_is_rejected_before_any_effect()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A)));
        var command = await ApprovedKinds(h, KindChange(f.B, "SIM-B"));
        f.Source.Reads = 0;
        var failures = await f.Authority.ExecuteAsync(OperationsOwnerV1.Location, "query", true, async (root, ct) =>
        {
            // 这两种访问器的对象回调都不随本次根终检执行，登记后没有人再核对有效期。
            var separate = new OperationsAccessV1(h.Db, f.Authority,
                await f.Authority.AuthorityAsync(OperationsOwnerV1.Location, "query", ct)) { HoldsWriteFence = true };
            return new[]
            {
                await Record.ExceptionAsync(() => f.Master.ResolveOwnedAsync(separate, [f.A], ct)),
                await Record.ExceptionAsync(() => f.Master.ResolveOwnedAsync(root.ForStockRead(h.Db), [f.A], ct)),
                await Record.ExceptionAsync(() => f.Master.ApplyOwnedAsync(separate, command, ct))
            };
        });
        Assert.All(failures, KindRootRequired);
        Assert.Equal(0, f.Source.Reads);
        Assert.Equal(3, await KindRows(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_nested_resource_session_rejects_kind_instead_of_skipping_window()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        await f.Master.ApplyAsync(await ApprovedKinds(h, KindChange(f.A)));
        await GrantMachine(h);
        await EngineeringAction(h, "mes-machine", "fact.read");
        f.Source.Reads = 0;
        var sessions = new SimulatedFactSessions(h.User, h.Tenant);
        var owner = KindAuthority(h, sessions: sessions);
        var master = new LocationKindOwnerV1(h.Db, owner, ScopeFence(h), f.A.SandboxId, f.Source);
        var failures = await owner.ExecuteAsync(OperationsOwnerV1.Machine, "fact.read", true, async (root, ct) =>
        {
            var child = await root.SourceAsync(OperationsOwnerV1.Location, ct);
            return new[]
            {
                await Record.ExceptionAsync(() => master.ResolveOwnedAsync(root, [f.A], ct)),
                await Record.ExceptionAsync(() => master.ResolveOwnedAsync(child, [f.A], ct))
            };
        }, resourceFactSnapshot: true, resourceFactSession: _ => Task.FromResult(sessions.Capture(h.User, h.Tenant)));
        Assert.All(failures, KindRootRequired);
        Assert.Equal(0, f.Source.Reads);
    }

    private static void KindRootRequired(Exception? error)
    {
        var failure = Assert.IsType<OrderPriceCorrectionException>(error);
        Assert.Equal((503, "LOCATION_KIND_WINDOW_ROOT_REQUIRED"), (failure.Status, failure.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_nested_retry_after_40001_discards_aborted_window()
    {
        await using var h = await Seed();
        var f = await KindSeed(h);
        var early = KindChange(f.A) with { Until = DateTimeOffset.UtcNow.AddSeconds(6) };
        await f.Master.ApplyAsync(await ApprovedKinds(h, early, KindChange(f.B, "SIM-B")));
        var attempts = new List<Guid>();
        var result = await EngineeringIterationService.RetrySerialization(() =>
            f.Authority.ExecuteAsync(OperationsOwnerV1.Location, "query", false, async (root, ct) =>
            {
                attempts.Add(h.Db.Database.CurrentTransaction!.TransactionId);
                var child = await root.SourceAsync(OperationsOwnerV1.Location, ct);
                var views = await f.Master.ResolveOwnedAsync(child, [f.A, f.B], ct);
                if (attempts.Count == 1)
                {
                    Assert.All(views, view => Assert.Equal("CURRENT", view.State));
                    // 排在子树回调之后，第一笔已登记临期窗，第二笔重读时该端只剩 UNKNOWN。
                    root.AtCommit(async t =>
                    {
                        await KindWaitUntilExpired(h.Db, early, t);
                        await h.Db.Database.ExecuteSqlRawAsync(
                            "DO $$ BEGIN RAISE EXCEPTION USING ERRCODE='40001', MESSAGE='隔离重试'; END $$", t);
                    });
                }
                return views;
            }), default);
        Assert.Equal(2, attempts.Count);
        Assert.NotEqual(attempts[0], attempts[1]);
        Assert.Equal(("UNKNOWN", "CURRENT"), (result[0].State, result[1].State));
    }

    [CurrentPermissionPostgresFact]
    public async Task Kind58_nested_ordinary_query_has_no_extra_sql_after_final_subject()
    {
        var reads = new CommandHook();
        var writes = new StartWriteHook();
        await using var h = await Seed(reads, writes);
        var f = await KindSeed(h);
        int commands = 0, atSubject = 0;
        reads.Before = writes.Before = cmd =>
        {
            commands++;
            Assert.DoesNotContain("pg_catalog.clock_timestamp()", cmd.CommandText);
            return Task.CompletedTask;
        };
        var auth = KindAuthority(h, _ => { atSubject = commands; return Task.FromResult(h.User); });
        await auth.ExecuteAsync(OperationsOwnerV1.Location, "query", false, async (root, ct) =>
        {
            var child = await root.SourceAsync(OperationsOwnerV1.Warehouse, ct);
            return await child.RequireMaster("warehouses", f.A.WarehouseId, ct);
        });
        output.WriteLine($"普通业务 SQL 共 {commands} 次，末次主体读取前 {atSubject} 次。");
        Assert.True(atSubject > 0);
        Assert.Equal(atSubject, commands);
    }

    private static async Task KindWaitUntilExpired(CP6Context db, LocationKindChangeV1 first, CancellationToken ct)
    {
        // 由同一隔离数据库确认跨过右开端点。调用方的时钟只用于估算等待时长。
        var wait = first.Until - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(120);
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
        Assert.False(await new LocationKindStoreV1(db).ValidWindow(first, ct));
    }
}
