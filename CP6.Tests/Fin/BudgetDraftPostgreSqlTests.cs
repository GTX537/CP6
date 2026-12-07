using System.Text.Json;
using ClosedXML.Excel;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pub;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Sys;
using CP6.Persistence.PostgreSql;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class BudgetDraftPostgreSqlTests(TenantManagementPostgresFixture server)
{
    private const string Simulation = "SIMULATED.WP11-12";
    private readonly EphemeralDataProtectionProvider protection = new();

    [CurrentPermissionPostgresFact]
    public async Task WP1112_distinct_buckets_share_one_real_version_cas_and_history()
    {
        var test = await Seed();
        await using var first = Context(test);
        await using var second = Context(test);
        var store1 = new BudgetDraftStoreV1(first, test.Ledger);
        var store2 = new BudgetDraftStoreV1(second, test.Ledger);
        var root = test.Root;
        var version = test.Version;
        await using var tx1 = await first.Database.BeginTransactionAsync();
        await using var tx2 = await second.Database.BeginTransactionAsync();
        var original1 = (await store1.FindVersion(version, null, default))!;
        var original2 = (await store2.FindVersion(version, null, default))!;
        var firstLine = SimulatedLine(test);
        var secondLine = SimulatedLine(test);
        Assert.NotEqual(firstLine.Bucket.Account.Id, secondLine.Bucket.Account.Id);
        var one = await store1.Revise(original1, test.Actor.UserId, test.Body with { Lines = [firstLine] }, "DRAFT", default);
        var competing = store2.Revise(original2, test.Actor.UserId, test.Body with { Lines = [secondLine] }, "DRAFT", default);
        await tx1.CommitAsync();
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => competing);
        Assert.Equal((412, "BUDGET_VERSION_STALE"), (rejected.Status, rejected.Message));
        await tx2.RollbackAsync();

        var current = (await store2.FindVersion(version, null, default))!;
        var historical = (await store2.FindVersion(version, 1, default))!;
        Assert.Equal(2L, one.Revision);
        Assert.Equal(2L, current.Revision);
        Assert.Equal(root, current.RootId);
        Assert.Equal(firstLine.Id, Assert.Single(JsonSerializer.Deserialize<BudgetVersionBodyV1>(current.Body)!.Lines).Id);
        Assert.Empty(JsonSerializer.Deserialize<BudgetVersionBodyV1>(historical.Body)!.Lines);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1112_failed_attach_rolls_back_new_version_and_root_counter_then_retry_can_create_next_version()
    {
        var test = await Seed();
        await using var db = Context(test);
        var store = new BudgetDraftStoreV1(db, test.Ledger);
        var candidate = Guid.NewGuid();
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await store.CreateVersion(test.Root, candidate, test.Actor.UserId, test.Body, default);
            await transaction.RollbackAsync();
        }
        Assert.Null(await store.FindVersion(candidate, null, default));
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await store.CreateVersion(test.Root, candidate, test.Actor.UserId, test.Body, default);
            await transaction.CommitAsync();
        }
        Assert.Equal(2, (await store.FindVersion(candidate, 1, default))!.VersionNo);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1112_second_command_cannot_create_another_root_for_same_scope_and_calendar()
    {
        var test = await Seed();
        await using var db = Context(test);
        await using var tx = await db.Database.BeginTransactionAsync();
        var owner = Owner(db, test);
        var frame = await owner.Open(test.Actor, test.Ledger, test.Environment, default);
        var calendar = await owner.CreationContext(frame, 2027, default);
        var duplicate = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CreateRoot(frame,
            new(Guid.NewGuid(), "SIMULATED 重复方案", calendar.CalendarId, 2027, calendar.Digest), default));
        Assert.Equal((409, "BUDGET_ROOT_CONFLICT"), (duplicate.Status, duplicate.Message));
        Assert.Equal(test.Root, Assert.Single(await owner.ListRoots(frame, default)).Id);
        await tx.CommitAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1112_an_approved_snapshot_creates_a_draft_and_command_recovery_survives_a_lost_reply()
    {
        var test = await Seed();
        await using (var db = Context(test))
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var store = new BudgetDraftStoreV1(db, test.Ledger);
            var source = (await store.FindVersion(test.Version, null, default))!;
            var line = BudgetDraftRulesV1.Line(Guid.NewGuid(), new(test.Accounts[0], null, null), new("EVEN", "100.00"),
                test.Periods, "SIMULATED 批准预算行", test.Body.Policy);
            await store.Revise(source, Guid.NewGuid(), test.Body with { Lines = [line] }, "APPROVED", default);
            await transaction.CommitAsync();
        }

        var key = Guid.NewGuid();
        var command = new BudgetCreateVersionV1(key, "SIMULATED 新草稿", new(test.Version, 2));
        var loseReply = new LoseCommitReply();
        BudgetCommandResultV1 result;
        await using (var db = Context(test, loseReply))
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var owner = Owner(db, test);
            var frame = await owner.Open(test.Actor, test.Ledger, test.Environment, default);
            result = await owner.CreateVersion(frame, test.Root, command, default);
            await Assert.ThrowsAsync<IOException>(() => transaction.CommitAsync());
        }
        await using var recoveredDb = Context(test);
        await using var recoveredTx = await recoveredDb.Database.BeginTransactionAsync();
        var recoveredOwner = Owner(recoveredDb, test);
        var recoveredFrame = await recoveredOwner.Open(test.Actor, test.Ledger, test.Environment, default);
        Assert.Equal(result, await recoveredOwner.CommandOriginal(recoveredFrame, "versions", key, default));
        Assert.Equal(result, await recoveredOwner.CreateVersion(recoveredFrame, test.Root, command, default));
        var original = (await recoveredFrame.Store.FindVersion(test.Version, 2, default))!;
        Assert.Equal("APPROVED", original.State);
        Assert.NotEqual(test.Actor.UserId, original.MakerId);
        Assert.Equal(test.Body.Calendar.Digest, JsonSerializer.Deserialize<BudgetVersionBodyV1>(original.Body)!.Calendar.Digest);
        var draft = (await recoveredFrame.Store.FindVersion(result.VersionId!.Value, null, default))!;
        Assert.Equal("DRAFT", draft.State);
        Assert.Equal(test.Actor.UserId, draft.MakerId);
        var cloned = JsonSerializer.Deserialize<BudgetVersionBodyV1>(draft.Body)!;
        Assert.Equal(new BudgetVersionStampV1(test.Version, 2), cloned.VersionSource);
        var sourceLine = Assert.Single(JsonSerializer.Deserialize<BudgetVersionBodyV1>(original.Body)!.Lines);
        var targetLine = Assert.Single(cloned.Lines);
        Assert.NotEqual(sourceLine.Id, targetLine.Id);
        Assert.Equal(sourceLine.PeriodAmounts, targetLine.PeriodAmounts);
        Assert.Equal(2, (await recoveredFrame.Store.Versions(test.Root, default)).Length);
        await recoveredTx.CommitAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1112_revoked_or_cross_scope_and_missing_reads_return_identical_errors()
    {
        var test = await Seed();
        await using var db = Context(test);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var owner = Owner(db, test);
        var frame = await owner.Open(test.Actor, test.Ledger, test.Environment, default);
        var originalKey = Guid.NewGuid();
        var original = await owner.CreateVersion(frame, test.Root, new(originalKey, "SIMULATED 原结果"), default);
        Assert.Equal(original, await owner.CommandOriginal(frame, "versions", originalKey, default));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.CommandOriginal(frame, "versions", Guid.NewGuid(), default));
        var otherActor = new UserPermissionContext { UserId = Guid.NewGuid(), ActionKeys = test.Actor.ActionKeys };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id)
            VALUES ({test.Scope.TenantId},{test.Ledger},{otherActor.UserId})
            """);
        var otherFrame = await owner.Open(otherActor, test.Ledger, test.Environment, default);
        var inaccessible = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.CommandOriginal(otherFrame, "versions", originalKey, default));
        Assert.Equal(await Render(missing), await Render(inaccessible));
        var different = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Open(test.Actor, Guid.NewGuid(), test.Environment, default));
        Assert.Equal((missing.Status, missing.Message), (different.Status, different.Message));
        var rejected = new UserPermissionContext { UserId = test.Actor.UserId, ActionKeys = [] };
        var revoked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Open(rejected, test.Ledger, test.Environment, default));
        Assert.Equal((missing.Status, missing.Message), (revoked.Status, revoked.Message));
        var hiddenByField = new UserPermissionContext
        { UserId = test.Actor.UserId, ActionKeys = test.Actor.ActionKeys, FieldPerms = new() { ["fin-budget"] = new() { ["Lines"] = 3 } } };
        var unreadable = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Open(hiddenByField, test.Ledger, test.Environment, default));
        Assert.Equal((missing.Status, missing.Message), (unreadable.Status, unreadable.Message));
        Assert.Equal(await Render(missing), await Render(revoked));
        Assert.Equal(await Render(missing), await Render(unreadable));
    }

    private static async Task<byte[]> Render(OrderPriceCorrectionException error)
    {
        var action = new ActionContext(new Microsoft.AspNetCore.Http.DefaultHttpContext(),
            new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var executing = new ActionExecutingContext(action, [], new Dictionary<string, object?>(), new object());
        var executed = new ActionExecutedContext(action, [], new object()) { Exception = error };
        await new OrderOwnerResultAttribute().OnActionExecutionAsync(executing, () => Task.FromResult(executed));
        var response = Assert.IsType<ObjectResult>(executed.Result);
        Assert.Equal(404, response.StatusCode);
        return JsonSerializer.SerializeToUtf8Bytes(response.Value);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1112_prior_actual_needs_the_committed_cut_and_scope_and_retains_the_snapshot()
    {
        var test = await Seed();
        await using var writer = Context(test);
        var prior = await MakeCalendar(writer, 2026);
        var policy = Ref("实际复制政策");
        var cut = Ref("已提交 Cut");
        var facts = new BudgetActualEvidenceV1(test.Scope, "", "CNY", policy, cut, Ref("凭证全集"), Ref("科目分类"), true,
            [new(Guid.NewGuid(), new(Ref("模拟费用科目"), null, null), "ALL", "ALL",
                prior.Periods.Select((period, index) => new BudgetPeriodValueV1(period, index == 0 ? "100.00" : "0.00")).ToArray(),
                [Ref("原凭证与镜像明细")]),
             new(Guid.NewGuid(), new(Ref("模拟收入科目"), null, null), "ALL", "ALL",
                prior.Periods.Select((period, index) => new BudgetPeriodValueV1(period, index == 0 ? "10.00" : "0.00")).ToArray(),
                [Ref("原凭证与镜像明细")])]);
        await using (var setup = await writer.Database.BeginTransactionAsync())
        {
            var owner = Owner(writer, test);
            var frame = await owner.Open(test.Actor, test.Ledger, test.Environment, default);
            facts = facts with { CalendarDigest = (await owner.CreationContext(frame, 2026, default)).Digest };
            await setup.CommitAsync();
        }
        await using (var publishing = await writer.Database.BeginTransactionAsync())
        {
            await new MainOwnerOperationJournalV1(writer).Store(Simulation, Simulation, cut.Id, test.Actor.UserId,
                [1], facts, [cut.Id], new { simulated = true }, default);
            var unproven = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Capture());
            Assert.Equal("BUDGET_ACTUAL_CUT_UNPROVEN", unproven.Message);
            await publishing.CommitAsync();
        }
        var snapshot = await Capture();
        Assert.Equal(cut, snapshot.Evidence.Cut);
        Assert.Equal("110.00", snapshot.Total);
        Assert.Equal(2026, snapshot.Calendar.FiscalYear);
        Assert.Equal(prior.Periods, snapshot.Calendar.Periods.Select(period => period.Id));
        await using var reader = Context(test);
        await using var transaction = await reader.Database.BeginTransactionAsync();
        var readerOwner = Owner(reader, test, new CommittedSimulation(reader));
        var scope = await readerOwner.Open(test.Actor, test.Ledger, test.Environment, default);
        var unchanged = await readerOwner.ActualSnapshotOriginal(scope, snapshot.Id, default);
        Assert.Equal(snapshot.Evidence.Cut, unchanged.Evidence.Cut);
        Assert.Equal(snapshot.Total, unchanged.Total);
        var periodMapping = prior.Periods.Zip(test.Periods, (source, target) => new BudgetPeriodMappingV1(source, target)).ToArray();
        var dimensionMapping = facts.Buckets.Select((bucket, index) =>
            new BudgetActualDimensionMappingV1(bucket.Id, test.Accounts[index], new("ALL"), new("ALL"))).ToArray();
        var invalidModes = dimensionMapping.Select(map => map with { Center = new("UNKNOWN") }).ToArray();
        await RejectMap(invalidModes, "BUDGET_DIMENSION_UNPROVEN");
        await RejectMap(dimensionMapping.Select(map => map with { Account = test.Accounts[0] }).ToArray(), "BUDGET_MAPPING_DUPLICATE_BUCKET");
        var proposal = await readerOwner.PreviewMapping(scope, test.Root, new(snapshot.Id, periodMapping, dimensionMapping), default);
        Assert.Equal("110.00", proposal.TotalAfter);
        var created = await readerOwner.CreateVersion(scope, test.Root, new(Guid.NewGuid(), "SIMULATED 从实际复制", MappingId: proposal.Id), default);
        Assert.Equal(2, created.Inserted);
        await transaction.CommitAsync();
        await writer.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.ledgers SET business_date={new DateOnly(2027, 1, 2)}
              WHERE tenant_id={test.Scope.TenantId} AND id={test.Ledger}
            """);
        await using var afterChange = await reader.Database.BeginTransactionAsync();
        var staleFrame = await readerOwner.Open(test.Actor, test.Ledger, test.Environment, default);
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => readerOwner.CreateVersion(staleFrame, test.Root,
            new(Guid.NewGuid(), "SIMULATED 旧映射", MappingId: proposal.Id), default));
        Assert.Equal("PREVIEW_STALE", stale.Message);
        Assert.Equal(snapshot.Evidence.Cut, (await readerOwner.ActualSnapshotOriginal(staleFrame, snapshot.Id, default)).Evidence.Cut);

        async Task RejectMap(BudgetActualDimensionMappingV1[] maps, string code)
        {
            var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                readerOwner.PreviewMapping(scope, test.Root, new(snapshot.Id, periodMapping, maps), default));
            Assert.Equal(code, rejected.Message);
        }

        async Task<BudgetActualSnapshotV1> Capture()
        {
            await using var db = Context(test);
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var owner = Owner(db, test, new CommittedSimulation(db));
            var frame = await owner.Open(test.Actor, test.Ledger, test.Environment, default);
            var actual = await owner.SnapshotActual(frame, new(prior.Id, 2026, policy, cut), default);
            await tx.CommitAsync();
            return actual;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1112_prior_actual_requires_report_on_capture_mapping_attach_and_recovery()
    {
        const string report = "fin-budget:report";
        var test = await Seed();
        await using var db = Context(test);
        var owner = Owner(db, test, new CommittedSimulation(db));
        var prior = await MakeCalendar(db, 2026);
        var policy = Ref("模拟实际复制政策");
        var cut = Ref("模拟已提交 Cut");
        var manifest = Ref("模拟凭证全集");
        var bucket = new BudgetActualBucketV1(Guid.NewGuid(), new(test.Accounts[0], null, null), "ALL", "ALL",
            prior.Periods.Select(id => new BudgetPeriodValueV1(id, "1.00")).ToArray(), [manifest]);
        var request = new BudgetActualRequestV1(prior.Id, 2026, policy, cut);
        await using (var publishing = await db.Database.BeginTransactionAsync())
        {
            var frame = await Open();
            var calendar = await owner.CreationContext(frame, 2026, default);
            var facts = new BudgetActualEvidenceV1(test.Scope, calendar.Digest, "CNY", policy, cut, manifest,
                Ref("模拟科目分类"), true, [bucket]);
            await new MainOwnerOperationJournalV1(db).Store(Simulation, Simulation, cut.Id, test.Actor.UserId,
                [1], facts, [cut.Id], new { simulated = true }, default);
            await publishing.CommitAsync();
        }

        Assert.True(test.Actor.ActionKeys.Remove(report));
        byte[] missing;
        await using (var denied = await db.Database.BeginTransactionAsync())
        {
            var frame = await Open();
            missing = await Render(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => owner.CommandOriginal(frame, "versions", Guid.NewGuid(), default)));
            var before = await BudgetState();
            await AssertHidden(() => owner.SnapshotActual(frame, request, default));
            Assert.Equal(before, await BudgetState());
            await denied.CommitAsync();
        }

        Assert.True(test.Actor.ActionKeys.Add(report));
        BudgetActualSnapshotV1 snapshot;
        BudgetMappingRequestV1 mapping;
        BudgetCreateVersionV1 command;
        Guid version;
        await using (var granted = await db.Database.BeginTransactionAsync())
        {
            var frame = await Open();
            snapshot = await owner.SnapshotActual(frame, request, default);
            Assert.Equal(cut, (await owner.ActualSnapshotOriginal(frame, snapshot.Id, default)).Evidence.Cut);
            await AssertHidden(() => owner.ActualSnapshotOriginal(frame, Guid.NewGuid(), default));
            var periods = prior.Periods.Zip(test.Periods, (source, target) => new BudgetPeriodMappingV1(source, target)).ToArray();
            mapping = new(snapshot.Id, periods, [new(bucket.Id, test.Accounts[0], new("ALL"), new("ALL"))]);
            var preview = await owner.PreviewMapping(frame, test.Root, mapping, default);
            Assert.Equal("12.00", (await owner.MappingOriginalView(frame, test.Root, preview.Id, default)).TotalAfter);
            await AssertHidden(() => owner.MappingOriginalView(frame, test.Root, Guid.NewGuid(), default));
            command = new(Guid.NewGuid(), "SIMULATED 上年实际", MappingId: preview.Id);
            var attached = await owner.CreateVersion(frame, test.Root, command, default);
            version = attached.VersionId!.Value;
            Assert.Equal("12.00", Assert.Single((await owner.Detail(frame, version, null, default)).Lines).AnnualAmount);
            Assert.Equal(attached, await owner.CommandOriginal(frame, "versions", command.CommandId, default));
            await granted.CommitAsync();
        }

        Assert.True(test.Actor.ActionKeys.Remove(report));
        await using var revoked = await db.Database.BeginTransactionAsync();
        var revokedFrame = await Open();
        var fresh = command with { CommandId = Guid.NewGuid() };
        var afterGrant = await BudgetState();
        await AssertHidden(() => owner.SnapshotActual(revokedFrame, request, default));
        await AssertHidden(() => owner.ActualSnapshotOriginal(revokedFrame, snapshot.Id, default));
        await AssertHidden(() => owner.PreviewMapping(revokedFrame, test.Root, mapping, default));
        await AssertHidden(() => owner.MappingOriginalView(revokedFrame, test.Root, command.MappingId!.Value, default));
        await AssertHidden(() => owner.CreateVersion(revokedFrame, test.Root, fresh, default));
        await AssertHidden(() => owner.CreateVersion(revokedFrame, test.Root, command, default));
        await AssertHidden(() => owner.CreateVersion(revokedFrame, test.Root, command with { MappingId = null }, default));
        await AssertHidden(() => owner.CommandOriginal(revokedFrame, "versions", command.CommandId, default));
        await AssertHidden(() => owner.Detail(revokedFrame, version, null, default));
        Assert.Empty((await owner.Detail(revokedFrame, test.Version, null, default)).Lines);
        Assert.Null(await new MainOwnerOperationJournalV1(db).Read(revokedFrame.JournalOwner("versions"), fresh.CommandId, default));
        Assert.Equal(afterGrant, await BudgetState());
        await revoked.CommitAsync();

        Task<BudgetDraftOwnerV1.Frame> Open() => owner.Open(test.Actor, test.Ledger, test.Environment, default);

        async Task AssertHidden(Func<Task> act) =>
            Assert.Equal(missing, await Render(await Assert.ThrowsAsync<OrderPriceCorrectionException>(act)));

        Task<string> BudgetState() => db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_array(
                (SELECT last_version FROM cp6_fin_budget_v1.roots
                 WHERE (tenant_id,ledger_id,id)=({test.Scope.TenantId},{test.Ledger},{test.Root})),
                (SELECT count(*) FROM cp6_fin_budget_v1.heads WHERE (tenant_id,ledger_id)=({test.Scope.TenantId},{test.Ledger})),
                (SELECT count(*) FROM cp6_fin_budget_v1.revisions WHERE (tenant_id,ledger_id)=({test.Scope.TenantId},{test.Ledger})),
                (SELECT count(*) FROM cp6_fin_budget_v1.originals WHERE (tenant_id,ledger_id)=({test.Scope.TenantId},{test.Ledger}))
            )::text AS "Value"
            """).SingleAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1112_report_permission_seed_declares_each_tenant_without_granting_roles()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = first });
        foreach (var tenant in new[] { first, second })
            db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = Simulation, Enable = true });
        const int budgetMenu = 622;
        if (!await db.Sys_Menus.AnyAsync(menu => menu.MenuId == budgetMenu))
            db.Sys_Menus.Add(new Sys_Menu { MenuId = budgetMenu, MenuKey = "fin-budget", MenuName = "预算编制", Enable = true });
        await db.SaveChangesAsync();

        BudgetReportPermissionSeedV1.EnsureDeclared(db);
        BudgetReportPermissionSeedV1.EnsureDeclared(db);
        var declared = await db.Sys_MenuActions.IgnoreQueryFilters()
            .Where(action => action.MenuId == budgetMenu && action.ActionCode == "report" &&
                (action.TenantId == first || action.TenantId == second))
            .Select(action => action.TenantId).ToArrayAsync();
        Assert.Equal(new[] { first, second }.Order(), declared.Order());
        Assert.False(await db.Sys_RoleActions.IgnoreQueryFilters().AnyAsync(action =>
            action.MenuId == budgetMenu && action.ActionCode == "report"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1112_import_preserves_unlisted_buckets_and_rejects_changed_file_duplicate_and_unknown_dimensions()
    {
        var test = await Seed();
        var file = new SimulatedFile(test, Workbook(("SIM-A", "ALL", "2.00")));
        await using var db = Context(test);
        var owner = Owner(db, test, file: file);
        var sharedCommand = Guid.NewGuid();
        string Head(long revision) => BudgetDraftRulesV1.Rv(test.Version, revision);
        await InUow(async frame =>
        {
            await owner.SaveLine(frame, test.Version, null, new(sharedCommand, Head(1),
                new(test.Accounts[0], new("ALL"), new("ALL"), new("EVEN", "120.00"))), default);
            await owner.SaveLine(frame, test.Version, null, new(Guid.NewGuid(), Head(2),
                new(test.Accounts[1], new("ALL"), new("ALL"), new("EVEN", "48.00"))), default);
        });
        var rejected = await Preview("INSERT_ONLY");
        Assert.False(rejected.Ready);
        Assert.Equal("BUDGET_BUCKET_ALREADY_EXISTS", Assert.Single(rejected.Rows).Issue);
        var original = await Preview();
        Assert.Equal(("168.00", "72.00"), (original.TotalBefore, original.TotalAfter));
        Assert.Equal("UPDATE", Assert.Single(original.Rows).Action);
        file.ChangeState();
        await InUow(async frame =>
        {
            var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ConfirmImport(frame, test.Version,
                new(Guid.NewGuid(), original.PreviewId, Head(3)), default));
            Assert.Equal("PREVIEW_STALE", stale.Message);
        });
        file = new SimulatedFile(test, Workbook(("SIM-A", "UNKNOWN", "2.00"), ("SIM-B", "ALL", "2.00"), ("SIM-B", "ALL", "3.00")));
        owner = Owner(db, test, file: file);
        var bad = await Preview();
        Assert.False(bad.Ready);
        Assert.Equal(new[] { "MISSING_MASTER", "DUPLICATE_BUCKET_IN_FILE", "DUPLICATE_BUCKET_IN_FILE" }, bad.Rows.Select(row => row.Issue));
        await InUow(async frame =>
        {
            var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ConfirmImport(frame, test.Version,
                new(Guid.NewGuid(), bad.PreviewId, Head(3)), default));
            Assert.Equal("BUDGET_IMPORT_ROWS_INVALID", rejected.Message);
        });
        file = new SimulatedFile(test, Workbook(("SIM-A", "ALL", "2.00")));
        owner = Owner(db, test, file: file);
        var fresh = await Preview();
        await InUow(async frame =>
        {
            var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ConfirmImport(frame, test.Version,
                new(sharedCommand, fresh.PreviewId, BudgetDraftRulesV1.Rv(Guid.NewGuid(), 3)), default));
            Assert.Equal((412, "PREVIEW_STALE"), (stale.Status, stale.Message));
            var confirmation = new BudgetImportConfirmV1(sharedCommand, fresh.PreviewId, fresh.ExpectedRv);
            var receipt = await owner.ConfirmImport(frame, test.Version, confirmation, default);
            Assert.Equal((0, 1, 0), (receipt.Inserted, receipt.Updated, receipt.Unchanged));
            Assert.Equal((Head(3), Head(4)), (receipt.PreviousRv, receipt.Rv));
            Assert.Equal(receipt, await owner.CommandOriginal(frame, "imports", sharedCommand, default));
            Assert.Equal(receipt, await owner.ConfirmImport(frame, test.Version, confirmation, default));
            Assert.Equal(2L, (await owner.CommandOriginal(frame, "lines", sharedCommand, default)).Revision);
            var version = await owner.Detail(frame, test.Version, null, default);
            Assert.Equal(4L, version.Version.Revision);
            Assert.Equal("48.00", Assert.Single(version.Lines, line => line.Bucket.Account == test.Accounts[1]).AnnualAmount);
            Assert.Equal("24.00", Assert.Single(version.Lines, line => line.Bucket.Account == test.Accounts[0]).AnnualAmount);
        });

        async Task<BudgetImportPreviewV1> Preview(string mode = "UPSERT_EXACT")
        {
            BudgetImportPreviewV1? result = null;
            await InUow(async frame => { result = await owner.PreviewImport(frame, test.Version, new(file.Reference, mode, Head(3)), default); });
            return result!;
        }

        async Task InUow(Func<BudgetDraftOwnerV1.Frame, Task> run)
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await run(await owner.Open(test.Actor, test.Ledger, test.Environment, default));
            await tx.CommitAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1112_second_center_batch_failure_rolls_back_the_entire_import()
    {
        var test = await Seed(8);
        var centers = await SeedCentersForImport(test);
        var file = new SimulatedFile(test, Workbook(centers.Select(center => ("SIM-A", center, "0.00000001")).ToArray()));
        var injection = new FailSecondCenterReceipt();
        await using var db = Context(test, injection);
        var owner = Owner(db, test, file: file);
        BudgetImportPreviewV1 preview;
        await using (var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var frame = await owner.Open(test.Actor, test.Ledger, test.Environment, default);
            preview = await owner.PreviewImport(frame, test.Version,
                new(file.Reference, "INSERT_ONLY", BudgetDraftRulesV1.Rv(test.Version, 1)), default);
            Assert.True(preview.Ready, string.Join(", ", preview.Rows.Select(row => row.Issue).Distinct()));
            Assert.Equal(65, preview.Rows.Length);
            Assert.Equal(("0.00000000", "0.00000780"), (preview.TotalBefore, preview.TotalAfter));
            await tx.CommitAsync();
        }

        var request = new BudgetImportConfirmV1(Guid.NewGuid(), preview.PreviewId, preview.ExpectedRv);
        await using (var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var frame = await owner.Open(test.Actor, test.Ledger, test.Environment, default);
            await Assert.ThrowsAsync<IOException>(() => owner.ConfirmImport(frame, test.Version, request, default));
            Assert.Equal((2L, 1L, 0L), await UseCounts());
            await tx.RollbackAsync();
        }
        Assert.Equal((0L, 0L, 0L), await UseCounts());

        await using (var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var frame = await owner.Open(test.Actor, test.Ledger, test.Environment, default);
            var before = await owner.Detail(frame, test.Version, null, default);
            Assert.Equal(1L, before.Version.Revision);
            Assert.Empty(before.Lines);
            var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => owner.CommandOriginal(frame, "imports", request.CommandId, default));
            Assert.Equal(404, missing.Status);
            var receipt = await owner.ConfirmImport(frame, test.Version, request, default);
            Assert.Equal((2L, 65), (receipt.Revision, receipt.Inserted));
            var after = await owner.Detail(frame, test.Version, null, default);
            Assert.Equal(65, after.Lines.Length);
            Assert.All(after.Lines, line => Assert.Equal("0.00000012", line.AnnualAmount));
            await tx.CommitAsync();
        }
        Assert.Equal((2L, 2L, 2L), await UseCounts());

        async Task<(long, long, long)> UseCounts()
        {
            var tenant = test.Scope.TenantId;
            var ledger = test.Ledger;
            return (await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM cp6_fin_gl_v1.use_intents WHERE tenant_id={tenant} AND ledger_id={ledger}").SingleAsync(),
                await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM cp6_fin_gl_v1.use_receipts WHERE tenant_id={tenant} AND ledger_id={ledger}").SingleAsync(),
                await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM cp6_fin_gl_v1.use_results WHERE tenant_id={tenant} AND ledger_id={ledger}").SingleAsync());
        }
    }

    private async Task<string[]> SeedCentersForImport(Fixture test)
    {
        await using var db = Context(test);
        var tenant = test.Scope.TenantId;
        var ledger = test.Ledger;
        var actor = test.Actor.UserId;
        var day = new DateOnly(2027, 1, 1);
        var department = new Sys_Dept
        {
            Id = Guid.NewGuid(), DeptCode = "SIM-BUD", DeptName = "模拟预算部门", Enable = true,
        };
        department.Path = $"/{department.Id:D}/";
        db.Sys_Depts.Add(department);
        const int role = 32761;
        db.Sys_Roles.Add(new Sys_Role { RoleId = role, RoleName = "模拟预算中心使用", Enable = true });
        await db.SaveChangesAsync();
        db.Sys_Users.Add(new Sys_User { Id = actor, UserName = "模拟预算-" + tenant.ToString("N"), RoleId = role, Enable = true });
        var financeMenu = await db.Sys_Menus.SingleAsync(row => row.MenuKey == "fin-account");
        var departmentMenu = await db.Sys_Menus.SingleOrDefaultAsync(row => row.MenuKey == "pub-dept");
        if (departmentMenu is null)
        {
            departmentMenu = new Sys_Menu { MenuId = 32761, MenuKey = "pub-dept", MenuName = "模拟部门菜单", Enable = true };
            db.Sys_Menus.Add(departmentMenu);
        }
        db.Sys_RoleActions.AddRange(
            new Sys_RoleAction { RoleId = role, MenuId = financeMenu.MenuId, ActionCode = "center-view" },
            new Sys_RoleAction { RoleId = role, MenuId = departmentMenu.MenuId, ActionCode = "query" });
        test.Actor.ActionKeys.Add("pub-dept:query");
        await db.SaveChangesAsync();
        var iam = new IamAdministrationV1(db, new SimulatedPermission(test.Actor), protection);
        var version = await iam.Version("dept:" + department.Id.ToString("D"), default);
        Assert.NotEqual("absent", version);
        var digest = GlAccountWorkflowStoreV1.Digest(GlAccountWorkflowStoreV1.Encode(new
        {
            department.Id, department.ParentId, department.DeptCode, department.DeptName, department.Path,
            department.LeaderId, department.Sort, department.Enable, version,
        }));
        var source = new FinancialSourceRefV1("Main.Iam.Department.v1", department.Id, version, digest, "COST_ATTRIBUTION");
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.center_sources(tenant_id,ledger_id,owner_key,source_id,valid_dates,enabled)
            VALUES ({tenant},{ledger},{source.Owner},{department.Id},daterange({day},null,'[)'),true);
            INSERT INTO cp6_fin_gl_v1.use_registrations(tenant_id,ledger_id,id,consumer_owner,service_type,purpose,journal_prefix,result_contract,revision,enabled)
            VALUES ({tenant},{ledger},{Guid.NewGuid()},'SIMULATED.WP11-12.Budget',{typeof(BudgetDraftOwnerV1).FullName},
                {BudgetDraftOwnerV1.CenterUsePurpose},{BudgetDraftOwnerV1.CenterJournalPrefix},{BudgetDraftOwnerV1.CenterResultContract},1,true);
            """);
        var store = new GlAccountWorkflowStoreV1(db, FinanceMasterRulesV1.Center);
        var codes = new List<string>();
        const string proof = "{}";
        var content = new CostCenterContentV1("模拟预算中心", "DEPARTMENT", null, source, null, day, null);
        for (var index = 1; index <= 65; index++)
        {
            var id = Guid.NewGuid();
            var decision = Guid.NewGuid();
            var release = Guid.NewGuid();
            var code = $"SIM-C-{index:D2}";
            codes.Add(code);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.roots(tenant_id,ledger_id,id,code,master_kind,control_state)
                VALUES ({tenant},{ledger},{id},{code},'COST_CENTER','ENABLED')
                """);
            var published = await store.AppendVersion(ledger, id, actor, content, default);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.decisions(tenant_id,ledger_id,root_id,id,kind,reviewer,snapshot)
                VALUES ({tenant},{ledger},{id},{decision},'APPROVE',{Guid.NewGuid()},{proof});
                INSERT INTO cp6_fin_gl_v1.timelines(tenant_id,ledger_id,root_id,revision,release_id,version_id,decision_id,release_proof)
                VALUES ({tenant},{ledger},{id},1,{release},{published.Id},{decision},{proof});
                INSERT INTO cp6_fin_gl_v1.segments(tenant_id,ledger_id,root_id,revision,valid_from,version_id,release_id)
                VALUES ({tenant},{ledger},{id},1,{day},{published.Id},{release});
                UPDATE cp6_fin_gl_v1.roots SET timeline_revision=1 WHERE (tenant_id,ledger_id,id)=({tenant},{ledger},{id})
                """);
        }
        await tx.CommitAsync();
        return codes.ToArray();
    }

    private sealed class FailSecondCenterReceipt : DbCommandInterceptor
    {
        private int receipts;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_fin_gl_v1.use_receipts", StringComparison.Ordinal) && ++receipts == 2)
                throw new IOException("模拟第二批成本中心凭证暂存失败");
            return ValueTask.FromResult(result);
        }
    }

    private static byte[] Workbook(params (string Account, string Center, string Amount)[] rows)
    {
        using var input = new MemoryStream(BudgetWorkbookV1.Blank(2027, "CNY"));
        using var workbook = new XLWorkbook(input);
        var sheet = workbook.Worksheet(1);
        for (var index = 0; index < rows.Length; index++)
        {
            var row = index + 3;
            sheet.Cell(row, 1).Value = rows[index].Account;
            sheet.Cell(row, 2).Value = rows[index].Center;
            sheet.Cell(row, 3).Value = "ALL";
            sheet.Cell(row, 4).Value = "ALL";
            for (var column = 5; column <= 16; column++) sheet.Cell(row, column).Value = rows[index].Amount;
        }
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static BudgetDraftLineV1 SimulatedLine(Fixture test) =>
        BudgetDraftRulesV1.Line(Guid.NewGuid(), new(Ref("模拟科目"), null, null), new("EVEN", "100.00"),
            test.Periods, null, test.Body.Policy);

    private static FinancialSourceRefV1 Ref(string purpose) => new(Simulation, Guid.NewGuid(), "1", new('a', 64), purpose);

    private CP6Context Context(Fixture test, params IInterceptor[] interceptors) =>
        server.Context(new TenantContext { CurrentTenantId = test.Scope.TenantId }, interceptors: interceptors);

    private BudgetDraftOwnerV1 Owner(CP6Context db, Fixture test, IBudgetActualSourceOwnerV1? actual = null,
        IBudgetWorkbookOriginalV1? file = null)
    {
        var permission = new SimulatedPermission(test.Actor);
        var periodRead = new FiscalPeriodReadGateV1(db, permission);
        var iam = new IamAdministrationV1(db, permission, protection);
        var masters = new GlAccountWorkflowOwnerV1(db, iam, new ManufacturingFinanceScopeV1(db, test.Environment));
        IBudgetActualSourceOwnerV1[] providers = actual is null ? [] : [actual];
        return file is null ? new(db, protection, periodRead, masters, null!, providers, [])
            : new(db, protection, periodRead, masters, null!, providers, [], file);
    }

    private async Task<Fixture> Seed(int scale = 2)
    {
        var tenant = Guid.NewGuid();
        var env = Guid.NewGuid().ToString("D");
        var day = new DateOnly(2027, 1, 1);
        var actor = new UserPermissionContext
        {
            UserId = Guid.NewGuid(), MenuKeys = ["fin-period"],
            DataScopes = new() { ["fin-period"] = 5, ["fin-budget"] = 5, ["fin-journal"] = 5 },
            ActionKeys = ["fin-budget:view", "fin-budget:add", "fin-budget:edit", "fin-budget:copy", "fin-budget:import", "fin-account:view",
                "fin-account:center-view", "fin-journal:view", "fin-budget:report"],
        };
        var scope = new FinanceScopeV1(env, tenant, Simulation, Simulation, "REAL");
        var test = new Fixture(scope, Guid.NewGuid(), actor, Guid.NewGuid(), Guid.NewGuid());
        await using var db = Context(test);
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = Simulation, Enable = true });
        await db.SaveChangesAsync();
        await Declare("fin-budget", 622, ["view", "add", "edit", "copy", "import", "report"]);
        await Declare("fin-journal", 602, ["view"]);
        await Declare("fin-period", 604, ["view"]);
        await Declare("fin-account", 601, ["view", "center-view"]);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({tenant},{test.Ledger},{env},'REAL',{scope.LegalEntityKey},{scope.LedgerKey},'CNY',{day});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({tenant},{test.Ledger},{actor.UserId});
            """);
        var calendar = await MakeCalendar(db, 2027);
        await using var tx = await db.Database.BeginTransactionAsync();
        var anchor = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from,policy_revision)
            VALUES ({tenant},{test.Ledger},'CN-GAAP','SIMULATED',ARRAY['REVENUE','EXPENSE'],ARRAY['CNY'],true,{day},{anchor});
            """);
        var policy = new BudgetDraftSourcesV1.PlanningPolicyEvidence(scope, "CNY", scale, "HALF_UP", false);
        await new MainOwnerOperationJournalV1(db).Store(BudgetDraftSourcesV1.PlanningPolicyOwner, BudgetDraftSourcesV1.PlanningPolicyContract,
            anchor, actor.UserId, [1], policy, [test.Ledger, Guid.NewGuid()], new { simulated = true }, default);
        var accounts = new[] { await AddAccount("SIM-A", AccountType.Expense), await AddAccount("SIM-B", AccountType.Revenue) };
        var owner = Owner(db, test);
        var frame = await owner.Open(actor, test.Ledger, env, default);
        var approved = await owner.CreationContext(frame, 2027, default);
        var policyDigest = MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new { anchor, policy }));
        var body = new BudgetVersionBodyV1("SIMULATED 草稿", approved, [], new(scope, "CNY", scale, "HALF_UP", false, policyDigest));
        Assert.True(await frame.Store.CreateRoot(new(test.Root, calendar.Id, 2027, "SIMULATED 预算", "CNY"), default));
        await frame.Store.CreateVersion(test.Root, test.Version, actor.UserId, body, default);
        await tx.CommitAsync();
        return test with { Periods = calendar.Periods, Body = body, Accounts = accounts };

        async Task<FinancialSourceRefV1> AddAccount(string code, AccountType type)
        {
            var id = Guid.NewGuid();
            var release = Guid.NewGuid();
            var decision = Guid.NewGuid();
            var ledger = test.Ledger;
            var gl = new GlAccountWorkflowStoreV1(db);
            const string empty = "{}";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.roots(tenant_id,ledger_id,id,code,control_state)
                VALUES ({tenant},{ledger},{id},{code},'ENABLED')
                """);
            var version = await gl.AppendVersion(ledger, id, actor.UserId,
                new GlAccountContentV1("SIMULATED " + code, (int)type, 1, null, "POSTABLE", false, null, false, null,
                    new("BASE_ONLY", []), day, null), default);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.decisions(tenant_id,ledger_id,root_id,id,kind,reviewer,snapshot)
                VALUES ({tenant},{ledger},{id},{decision},'APPROVE',{Guid.NewGuid()},{empty});
                INSERT INTO cp6_fin_gl_v1.timelines(tenant_id,ledger_id,root_id,revision,release_id,version_id,decision_id,release_proof)
                VALUES ({tenant},{ledger},{id},1,{release},{version.Id},{decision},{empty});
                INSERT INTO cp6_fin_gl_v1.segments(tenant_id,ledger_id,root_id,revision,valid_from,version_id,release_id)
                VALUES ({tenant},{ledger},{id},1,{day},{version.Id},{release});
                UPDATE cp6_fin_gl_v1.roots SET timeline_revision=1 WHERE (tenant_id,ledger_id,id)=({tenant},{ledger},{id});
                """);
            return new("FIN-MASTER", id, version.Id.ToString("D"), version.Digest, "FIN_MASTER_VERSION");
        }

        async Task Declare(string resource, int menuId, string[] actions)
        {
            var menu = await db.Sys_Menus.SingleOrDefaultAsync(row => row.MenuKey == resource);
            if (menu is null)
                db.Sys_Menus.Add(new Sys_Menu { MenuId = menuId, MenuKey = resource, MenuName = resource, Enable = true });
            else
            {
                menuId = menu.MenuId;
                menu.Enable = true;
            }
            foreach (var action in actions)
                if (!await db.Sys_MenuActions.AnyAsync(row => row.MenuId == menuId && row.ActionCode == action))
                    db.Sys_MenuActions.Add(new Sys_MenuAction { TenantId = tenant, MenuId = menuId, ActionCode = action, ActionName = action });
            await db.SaveChangesAsync();
        }
    }

    private static async Task<(Guid Id, Guid[] Periods)> MakeCalendar(CP6Context db, int year)
    {
        var periods = new List<FiscalPeriod>();
        for (var month = 1; month <= 12; month++)
            periods.Add(await SimulatedFiscalCalendar.PrepareAsync(db, new DateTime(year, month, 1)));
        var first = periods[0];
        var calendar = Guid.NewGuid();
        var fact = Guid.NewGuid();
        await using var tx = await db.Database.BeginTransactionAsync();
        await new MainOwnerOperationJournalV1(db).Store(FiscalCalendarOpeningV1.Owner, FiscalCalendarOpeningV1.Contract,
            first.Id, Guid.NewGuid(), [1], new FiscalCalendarOpeningV1.Approval(db.CurrentTenantId, calendar, first.Id,
                DateOnly.FromDateTime(first.PeriodStart), fact), [first.Id, fact], new { simulated = true }, default);
        await tx.CommitAsync();
        return (calendar, periods.Select(period => period.Id).ToArray());
    }

    private sealed record Fixture(FinanceScopeV1 Scope, Guid Ledger, UserPermissionContext Actor, Guid Root, Guid Version)
    {
        internal string Environment => Scope.EnvironmentId;
        internal Guid[] Periods { get; init; } = [];
        internal BudgetVersionBodyV1 Body { get; init; } = null!;
        internal FinancialSourceRefV1[] Accounts { get; init; } = [];
    }

    private sealed class SimulatedPermission(UserPermissionContext actor) : ICurrentPermissionContext
    {
        public Task<UserPermissionContext> GetAsync() => Task.FromResult(actor);
        public Task<UserPermissionContext> PrewarmAsync(Guid userId) => GetAsync();
        public void Invalidate(Guid userId) { }
        public void InvalidateByRole(int roleId) { }
    }

    private sealed class CommittedSimulation(CP6Context db) : IBudgetActualSourceOwnerV1
    {
        public async Task<BudgetActualEvidenceV1?> ReadCommittedAsync(BudgetActualSelectionV1 selection, CancellationToken ct)
        {
            var original = await new MainOwnerOperationJournalV1(db).Read(Simulation, selection.ExactCut!.Id, ct);
            return original is { State: "COMMITTED", Contract: Simulation }
                ? JsonSerializer.Deserialize<BudgetActualEvidenceV1>(original.Result) : null;
        }

        public async Task<bool> CanReadOriginalAsync(BudgetActualSelectionV1 selection, BudgetActualEvidenceV1 original, CancellationToken ct)
            => (await ReadCommittedAsync(selection, ct))?.Cut == original.Cut;
    }

    private sealed class SimulatedFile(Fixture test, byte[] contents) : IBudgetWorkbookOriginalV1
    {
        private Guid etag = Guid.NewGuid();
        public FileContentRefV1 Reference { get; } = new(Simulation, Guid.NewGuid(), "1", "SHA256",
            MainOwnerOperationJournalV1.Digest(contents), contents.Length, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        internal void ChangeState() => etag = Guid.NewGuid();
        public Task<FileContentSnapshotV1> ReadAsync(Guid actor, Guid file, CancellationToken ct)
        {
            if (actor != test.Actor.UserId || file != Reference.Id) throw BudgetDraftRulesV1.Hidden();
            return Task.FromResult(new FileContentSnapshotV1(test.Scope.TenantId, Reference, null!, "SIMULATED.xlsx",
                "1", etag, null!, false, "AVAILABLE", actor, DateTimeOffset.UnixEpoch, "SIMULATED", "SIMULATED", true, Reference.Digest));
        }
        public Task<byte[]?> ReadBytesAsync(FileContentRefV1 file, CancellationToken ct) =>
            Task.FromResult(file == Reference ? contents.ToArray() : null);
    }

    private sealed class LoseCommitReply : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(System.Data.Common.DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => throw new IOException("SIMULATED COMMIT reply lost");
    }
}
