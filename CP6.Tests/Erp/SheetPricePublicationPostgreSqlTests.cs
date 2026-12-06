using System.Data.Common;
using System.Net;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pub;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Erp;
using CP6.Entity.DTOs;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0405_actual_http_original_read_gate_and_legacy_batch_upgrade_are_exact()
    {
        await using var h = await Seed();
        var fixture = await SheetPriceFixture(h);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => server.Context(new TenantContext { CurrentTenantId = h.Tenant }));
        services.AddDataProtection().PersistKeysToDbContext<CP6Context>().SetApplicationName("CP6");
        await using var provider = services.BuildServiceProvider();
        var f = fixture with { Protection = provider.GetRequiredService<IDataProtectionProvider>() };
        var preview = await f.Prepare(h.Db, [0]);
        var key = Guid.NewGuid();
        var request = PriceBatch(preview, [preview.Rows[0].RowKey]);
        var saved = await f.Owner(h.Db).CommitAsync(key, request, default);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(55473) });
        var auth = await Login(host, h);

        using var legacy = await host.Send(OperationsRequest(auth, HttpMethod.Put, "api/sheet-unit-prices/batch-update",
            new { importDiv = 1, rows = Array.Empty<object>() }));
        Assert.Equal(HttpStatusCode.Conflict, legacy.StatusCode);
        Assert.Equal("{\"code\":409,\"message\":\"COMPATIBILITY_UPGRADE_REQUIRED\"}"u8.ToArray(), await legacy.Content.ReadAsByteArrayAsync());
        Assert.Empty(await h.Db.SheetUnitPrices.ToArrayAsync());

        var source = saved.Rows[0].Version!;
        using var history = await host.Send(OperationsRequest(auth, HttpMethod.Get,
            $"{PricePreviewApi}/{source.PriceId:D}/versions/{source.VersionNo}"));
        Assert.Equal(source, (await ReadPrice<SheetPriceVersionReadV1>(history)).Version.Reference);
        using var original = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{PricePreviewApi}/commands/{key:D}"));
        Assert.Equal(saved.ReceiptDigest, (await ReadPrice<SheetPriceReceiptV1>(original)).ReceiptDigest);
        using var missing = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{PricePreviewApi}/commands/{Guid.NewGuid():D}"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var missingBody = await missing.Content.ReadAsByteArrayAsync();

        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = SheetPricePreflightV1.Resource, FieldName = "UnitPrice", Access = 3 });
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        using var hidden = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{PricePreviewApi}/commands/{key:D}"));
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(missingBody, await hidden.Content.ReadAsByteArrayAsync());
        using var replay = OperationsRequest(auth, HttpMethod.Post, $"{PricePreviewApi}/batches", request with { Reason = "模拟异正文" });
        replay.Headers.Add("Idempotency-Key", key.ToString("D"));
        using var conflict = await host.Send(replay);
        Assert.Equal(HttpStatusCode.NotFound, conflict.StatusCode);
        Assert.Equal(missingBody, await conflict.Content.ReadAsByteArrayAsync());

        await h.Db.Sys_RoleFieldPerms.Where(x => x.RoleId == 72 && x.ResourceKey == SheetPricePreflightV1.Resource).ExecuteDeleteAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE main_bp.base_grants SET can_read=false,can_manage=false
            WHERE tenant_id={h.Tenant} AND legal_entity_key='PRICE-L' AND base_cd='BPA' AND role_id=72
            """);
        using var narrowed = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{PricePreviewApi}/commands/{key:D}"));
        Assert.Equal(HttpStatusCode.NotFound, narrowed.StatusCode);
        Assert.Equal(missingBody, await narrowed.Content.ReadAsByteArrayAsync());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE main_bp.base_grants SET can_read=true,can_manage=true
            WHERE tenant_id={h.Tenant} AND legal_entity_key='PRICE-L' AND base_cd='BPA' AND role_id=72
            """);
        using var reopened = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{PricePreviewApi}/commands/{key:D}"));
        Assert.Equal(saved.ReceiptDigest, (await ReadPrice<SheetPriceReceiptV1>(reopened)).ReceiptDigest);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0405_selected_rows_commit_once_and_original_key_recovers_an_unknown_reply()
    {
        await using var h = await Seed();
        var f = await SheetPriceFixture(h);
        var preview = await f.Prepare(h.Db, [0, 1, 2]);
        var selected = preview.Rows.Where(x => x.FullKey!.PaperCdB != f.Papers[2]).Select(x => x.RowKey).ToArray();
        var request = PriceBatch(preview, selected);
        var key = Guid.NewGuid();
        var loss = new SheetPriceCommitProbe { LoseReply = true };
        await using var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [loss]);
        var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner(writer).CommitAsync(key, request, default));
        Assert.Equal("COMMIT_UNKNOWN", unknown.Message);
        var owner = f.Owner(h.Db);
        var receipt = await owner.RecoverAsync(key, default);
        Assert.Equal("COMMITTED", receipt.State);
        Assert.Equal(2, receipt.Rows.Length);
        Assert.Equal((2, 2, 2, 1), await SheetPriceCounts(h));
        var same = await owner.CommitAsync(key, request with { SelectedRowIds = selected.Reverse().ToArray() }, default);
        Assert.Equal(receipt.ReceiptDigest, same.ReceiptDigest);
        var different = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommitAsync(key,
            request with { Reason = "不同意图" }, default));
        Assert.Equal("KEY_REUSED_WITH_DIFFERENT_INTENT", different.Message);
        var another = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommitAsync(Guid.NewGuid(), request, default));
        Assert.Equal("PRICE_PREVIEW_ALREADY_COMMITTED", another.Message);

        var query = new SheetPriceQueryRequestV1("PRICE-L", "BPA", SheetPriceImportDiv.Standard, f.Day, null, f.Customer, null);
        Assert.Equal(2, (await owner.QueryAsync(query, default)).Total);
        Assert.Empty((await owner.QueryAsync(query with { ImportDiv = SheetPriceImportDiv.Estimate }, default)).Items);
        Assert.Empty((await owner.QueryAsync(query with { BasisDate = f.Day.AddDays(-1) }, default)).Items);
        Assert.Equal(2, (await owner.QueryAsync(query with { BasisDate = f.Day.AddDays(5) }, default)).Total);
        Assert.Empty((await owner.QueryAsync(query with { BasisDate = f.Day.AddDays(6) }, default)).Items);

        var repeated = await f.Prepare(h.Db, [0, 1]);
        var noChange = await owner.CommitAsync(Guid.NewGuid(), PriceBatch(repeated, repeated.Rows.Select(x => x.RowKey)), default);
        Assert.All(noChange.Rows, row => Assert.Equal("NO_CHANGE", row.Outcome));
        Assert.Equal((2, 2, 2, 2), await SheetPriceCounts(h));

        var reference = receipt.Rows[0].Version!;
        var before = await owner.ReadVersionAsync(reference.PriceId, reference.VersionNo, default);
        var controlKey = Guid.NewGuid();
        var stop = await owner.ControlAsync(reference.PriceId, controlKey, "\"1\"", new("1", "RETIRE", "模拟停用",
            before.Version.Profile.ProfileRef), default);
        Assert.Equal("RETIRED", stop.Control?.State);
        var historical = await owner.ReadVersionAsync(reference.PriceId, reference.VersionNo, default);
        Assert.Equal(before.Version.Reference, historical.Version.Reference);
        Assert.Equal("RETIRED", historical.CurrentControl?.State);
        var restored = await owner.ControlAsync(reference.PriceId, Guid.NewGuid(), "\"2\"", new("2", "RESTORE", "模拟恢复",
            before.Version.Profile.ProfileRef), default);
        Assert.Equal("ACTIVE", restored.Control?.State);

        var menuId = await h.Db.Sys_Menus.Where(x => x.MenuKey == SheetPricePreflightV1.Resource).Select(x => x.MenuId).SingleAsync();
        await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == menuId && x.ActionCode == "edit").ExecuteDeleteAsync();
        Assert.Equal(receipt.ReceiptDigest, (await owner.CommitAsync(key, request, default)).ReceiptDigest);
        var empty = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecoverAsync(Guid.NewGuid(), default));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = SheetPricePreflightV1.Resource, FieldName = "UnitPrice", Access = 3 });
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecoverAsync(key, default));
        var conflictingHidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommitAsync(key,
            request with { Reason = "不可披露的冲突" }, default));
        Assert.Equal((empty.Status, empty.Message), (hidden.Status, hidden.Message));
        Assert.Equal((empty.Status, empty.Message), (conflictingHidden.Status, conflictingHidden.Message));
        await h.Db.Sys_RoleFieldPerms.Where(x => x.RoleId == 72 && x.ResourceKey == SheetPricePreflightV1.Resource).ExecuteDeleteAsync();
        Assert.Equal(receipt.ReceiptDigest, (await owner.RecoverAsync(key, default)).ReceiptDigest);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0405_two_real_connections_race_for_absent_identity_and_stale_dependencies_leave_zero_price_writes()
    {
        await using var h = await Seed();
        var f = await SheetPriceFixture(h);
        var first = await f.Prepare(h.Db, [0]);
        var competing = await f.Prepare(h.Db, [0]);
        Assert.Null(first.Rows[0].ExpectedPublishedHead);
        Assert.Null(competing.Rows[0].ExpectedPublishedHead);
        var gate = new SheetPriceCommitProbe { Hold = true };
        await using var one = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [gate]);
        await using var two = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await one.Database.OpenConnectionAsync();
        await two.Database.OpenConnectionAsync();
        var pid1 = await one.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
        var pid2 = await two.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
        Assert.NotEqual(pid1, pid2);
        var a = f.Owner(one).CommitAsync(Guid.NewGuid(), PriceBatch(first, [first.Rows[0].RowKey]), default);
        var b = Task.FromResult<SheetPriceReceiptV1>(null!);
        try
        {
            await gate.Staged.Task.WaitAsync(TimeSpan.FromSeconds(20));
            b = f.Owner(two).CommitAsync(Guid.NewGuid(), PriceBatch(competing, [competing.Rows[0].RowKey]), default);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!await h.Db.Database.SqlQuery<bool>($"SELECT {pid1}=ANY(pg_blocking_pids({pid2})) AS \"Value\"").SingleAsync(timeout.Token))
                await Task.Delay(25, timeout.Token);
        }
        finally { gate.Release.TrySetResult(); }
        Assert.Equal("COMMITTED", (await a).State);
        var losing = await b;
        Assert.Equal("REJECTED", losing.State);
        Assert.Equal("PREVIEW_STALE", losing.ErrorCode);
        Assert.Equal((1, 1, 1, 2), await SheetPriceCounts(h));

        var stale = await f.Prepare(h.Db, [1, 2]);
        await h.Db.MasterStaffs.Where(x => x.StaffCd == "PRICE").ExecuteUpdateAsync(change => change.SetProperty(x => x.StaffName, "复核后版本"));
        var rejected = await f.Owner(h.Db).CommitAsync(Guid.NewGuid(), PriceBatch(stale, stale.Rows.Select(x => x.RowKey)), default);
        Assert.Equal("PREVIEW_STALE", rejected.ErrorCode);
        Assert.Equal((1, 1, 1, 3), await SheetPriceCounts(h));

        var policyStale = await f.Prepare(h.Db, [1, 2]);
        f.Configuration["SheetPricePreflight:Profiles:0"] = JsonSerializer.Serialize(f.Definition with { ControlRevision = "2" }, PriceWire);
        var rejectedProfile = await f.Owner(h.Db).CommitAsync(Guid.NewGuid(), PriceBatch(policyStale, policyStale.Rows.Select(x => x.RowKey)), default);
        Assert.Equal("PREVIEW_STALE", rejectedProfile.ErrorCode);
        Assert.Equal((1, 1, 1, 4), await SheetPriceCounts(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0405_failure_on_second_selected_price_cannot_leave_any_native_effect()
    {
        await using var h = await Seed();
        var f = await SheetPriceFixture(h);
        var preview = await f.Prepare(h.Db, [0, 1, 2]);
        var rows = preview.Rows.Take(2).Select(x => x.RowKey).ToArray();
        var key = Guid.NewGuid();
        var fault = new SheetPriceSecondVersionFault();
        await using var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [fault]);
        var injected = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Owner(writer).CommitAsync(key, PriceBatch(preview, rows), default));
        Assert.Equal("模拟第二行持久化失败", injected.Message);
        Assert.Equal(2, fault.VersionInsertions);
        Assert.Equal((0, 0, 0, 0), await SheetPriceCounts(h));
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner(h.Db).RecoverAsync(key, default));
        Assert.Equal(404, absent.Status);
        Assert.Equal("COMMITTED", (await f.Owner(h.Db).CommitAsync(key, PriceBatch(preview, rows), default)).State);
        Assert.Equal((2, 2, 2, 1), await SheetPriceCounts(h));
    }

    private static SheetPriceBatchRequestV1 PriceBatch(SheetPricePreviewReadV1 preview, IEnumerable<string> ids)
    {
        var selected = ids.ToArray();
        return new(preview.PreviewId, preview.PreviewDigest, selected,
            SheetPricePublicationV1.SelectionDigest(preview.PreviewId, preview.PreviewDigest, selected), "模拟提交理由");
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0405_existing_legacy_head_changes_entire_selection_and_same_day_missing_control_is_conflict()
    {
        await using var h = await Seed();
        var f = await SheetPriceFixture(h);
        var old = new SheetUnitPrice
        {
            BaseCd = "BPA", CustomerCd = f.Customer, RevisionDate = f.Day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            SalesStaffCd = "PRICE", SheetFlute = "A", PaperCdF = f.Papers[0], PaperCdC = f.Papers[0], PaperCdB = f.Papers[0],
            PrintCdF = "P", PrintCdC = "P", PrintCdB = "P", EmbossCdF = "E", EmbossCdC = "E", EmbossCdB = "E", UnitPrice = 7m
        };
        h.Db.SheetUnitPrices.Add(old);
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        var preview = await f.Prepare(h.Db, [0, 1]);
        Assert.Equal(old.Id, Assert.Single(preview.Rows, x => x.FullKey!.PaperCdB == f.Papers[0]).ExpectedPriceHead?.Id);
        Assert.Equal("CREATE", Assert.Single(preview.Rows, x => x.FullKey!.PaperCdB == f.Papers[1]).Classification);
        await h.Db.SheetUnitPrices.Where(x => x.Id == old.Id).ExecuteUpdateAsync(set => set.SetProperty(x => x.UnitPrice, 7.1m));
        var owner = f.Owner(h.Db);
        var rejected = await owner.CommitAsync(Guid.NewGuid(), PriceBatch(preview, preview.Rows.Select(row => row.RowKey)), default);
        Assert.Equal("PREVIEW_STALE", rejected.ErrorCode);
        Assert.Equal((0, 0, 0, 1), await SheetPriceCounts(h));
        var refreshed = await f.Prepare(h.Db, [0]);
        var adopted = await owner.CommitAsync(Guid.NewGuid(), PriceBatch(refreshed, [refreshed.Rows[0].RowKey]), default);
        var reference = Assert.Single(adopted.Rows).Version!;
        var original = (await owner.ReadVersionAsync(reference.PriceId, reference.VersionNo, default)).Version;
        Assert.Equal("7.1", original.LegacyHead?.UnitPrice);
        Assert.Equal(7.1m, (await h.Db.SheetUnitPrices.AsNoTracking().SingleAsync()).UnitPrice);

        // 模拟已有原件的两个合法同日版本，但缺少准确日期裁决。
        var store = new SheetPricePublicationStoreV1(h.Db, f.Protection);
        var key = SheetPriceIdentityKeyV1.Of(preview.Rows.Single(row => row.FullKey!.PaperCdB == f.Papers[1]), original.Profile);
        var id = Guid.NewGuid();
        await using (var txn = await h.Db.Database.BeginTransactionAsync())
        {
            await store.AddIdentity(id, SheetPricePublishedHeadsV1.KeyDigest(key), key, default);
            var competing = original with { FullKey = key.Composition with { RevisionDate = f.Day }, LegacyHead = null, Reference = new(id, "1", "") };
            var second = competing with { Reference = new(id, "2", ""), UnitPrice = "9.75" };
            await store.AddVersion(competing with { Reference = competing.Reference with { ContentDigest = SheetPricePublicationV1.VersionDigest(competing) } }, 1, default);
            await store.AddVersion(second with { Reference = second.Reference with { ContentDigest = SheetPricePublicationV1.VersionDigest(second) } }, 2, default);
            await store.AddControl(new(id, "1", "ACTIVE", null, null, original.Profile.ProfileRef, "模拟无日期控制", h.User, DateTimeOffset.UtcNow),
                1, null, [], default);
            await txn.CommitAsync();
        }
        var result = await owner.QueryAsync(new("PRICE-L", "BPA", SheetPriceImportDiv.Standard, f.Day, null, f.Customer, null), default);
        var conflict = Assert.Single(result.Items, x => x.PriceId == id);
        Assert.Equal("CONFLICT", conflict.State);
        Assert.Null(conflict.Price);
        Assert.Equal("LEGACY_UNPROVEN", Assert.Single(result.LegacyItems).State);
        var estimate = await owner.QueryAsync(new("PRICE-L", "BPA", SheetPriceImportDiv.Estimate, f.Day, null, f.Customer, null), default);
        Assert.Empty(estimate.Items);
        Assert.Empty(estimate.LegacyItems);
        f.Configuration["SheetPricePreflight:Profiles:1"] = JsonSerializer.Serialize(f.Definition with
        {
            Scope = f.Definition.Scope with { ImportDiv = SheetPriceImportDiv.Estimate }
        }, PriceWire);
        var estimatePreview = await f.Prepare(h.Db, [0], SheetPriceImportDiv.Estimate);
        var newEstimate = await owner.CommitAsync(Guid.NewGuid(), PriceBatch(estimatePreview, [estimatePreview.Rows[0].RowKey]), default);
        Assert.NotEqual(reference.PriceId, Assert.Single(newEstimate.Rows).Version!.PriceId);
        Assert.Equal(reference, (await owner.ReadVersionAsync(reference.PriceId, reference.VersionNo, default)).Version.Reference);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0405_R1_overlapping_explicit_windows_without_ruling_conflict_in_query_and_batch()
    {
        await using var h = await Seed();
        var f = await SheetPriceFixture(h);
        var owner = f.Owner(h.Db);
        var initial = await f.Prepare(h.Db, [0]);
        var receipt = await owner.CommitAsync(Guid.NewGuid(), PriceBatch(initial, [initial.Rows[0].RowKey]), default);
        var reference = Assert.Single(receipt.Rows).Version!;
        var first = (await owner.ReadVersionAsync(reference.PriceId, reference.VersionNo, default)).Version;
        Assert.Equal(f.Day.AddDays(5), first.Applicability.ValidTo);
        var overlapDay = f.Day.AddDays(2);
        // 模拟重叠窗口内的业务时钟，正式 Owner 仍从隔离 PostgreSQL 读取主数据。
        var clock = new SalesControlClock(new DateTimeOffset(overlapDay.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        var ready = await f.Prepare(h.Db, [0, 1], basisDate: overlapDay, clock: clock);
        var secondStart = f.Day.AddDays(1);
        var second = first with
        {
            Reference = new(reference.PriceId, "2", ""),
            BusinessRevisionDate = secondStart,
            FullKey = first.FullKey with { RevisionDate = secondStart },
            Applicability = first.Applicability with { ValidFrom = secondStart },
            UnitPrice = "9.75",
            SupersedesVersion = null
        };
        second = second with { Reference = second.Reference with { ContentDigest = SheetPricePublicationV1.VersionDigest(second) } };

        // 模拟从既有原件读到第二个显式窗口，但其起始日没有选择裁决。
        var store = new SheetPricePublicationStoreV1(h.Db, f.Protection);
        await using (var transaction = await h.Db.Database.BeginTransactionAsync())
        {
            await store.AddVersion(second, 2, default);
            await transaction.CommitAsync();
        }

        var query = new SheetPriceQueryRequestV1("PRICE-L", "BPA", SheetPriceImportDiv.Standard, overlapDay, null, f.Customer, null);
        var item = Assert.Single((await owner.QueryAsync(query, default)).Items);
        Assert.Equal(reference.PriceId, item.PriceId);
        Assert.Equal("CONFLICT", item.State);
        Assert.Null(item.Price);
        Assert.Equal(reference, Assert.Single((await owner.QueryAsync(query with { BasisDate = f.Day }, default)).Items).Price!.Version.Reference);
        Assert.Equal(second.Reference, (await owner.ReadVersionAsync(reference.PriceId, "2", default)).Version.Reference);

        var fresh = await f.Prepare(h.Db, [0], basisDate: overlapDay, expectReady: false, clock: clock);
        Assert.Equal("INVALID", fresh.Status);
        Assert.Contains(Assert.Single(fresh.Rows).Issues, issue => issue.Code == "CONFLICT");
        var before = await SheetPriceCounts(h);
        var command = Guid.NewGuid();
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            f.Owner(h.Db, clock).CommitAsync(command, PriceBatch(ready, ready.Rows.Select(row => row.RowKey)), default));
        Assert.Equal((409, "CONFLICT"), (rejected.Status, rejected.Message));
        Assert.Equal(before, await SheetPriceCounts(h));
        Assert.Null(await store.PreviewCommand(ready.PreviewId, default));

        await using (var transaction = await h.Db.Database.BeginTransactionAsync())
        {
            var ruling = new SheetPriceControlV1(reference.PriceId, "2", "ACTIVE", secondStart, "2",
                second.Profile.ProfileRef, "模拟重叠裁决", h.User, clock.GetUtcNow());
            await store.AddControl(ruling, 2, 2, [first.Reference, second.Reference], default);
            await transaction.CommitAsync();
        }
        var decided = Assert.Single((await owner.QueryAsync(query, default)).Items);
        Assert.Equal("ACTIVE", decided.State);
        Assert.Equal(second.Reference, decided.Price!.Version.Reference);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0405_R1_editor_cannot_publish_or_restore_a_retired_price_identity()
    {
        await using var h = await Seed();
        var f = await SheetPriceFixture(h);
        var owner = f.Owner(h.Db);
        var initial = await f.Prepare(h.Db, [0]);
        var receipt = await owner.CommitAsync(Guid.NewGuid(), PriceBatch(initial, [initial.Rows[0].RowKey]), default);
        var reference = Assert.Single(receipt.Rows).Version!;
        var ready = await f.Prepare(h.Db, [0, 1], unitPrice: "9.75");
        var original = (await owner.ReadVersionAsync(reference.PriceId, reference.VersionNo, default)).Version;
        var retire = await owner.ControlAsync(reference.PriceId, Guid.NewGuid(), "\"1\"",
            new("1", "RETIRE", "模拟停用", original.Profile.ProfileRef), default);
        var retired = Assert.IsType<SheetPriceControlV1>(retire.Control);
        Assert.Equal("RETIRED", retired.State);

        var menuId = await h.Db.Sys_Menus.Where(x => x.MenuKey == SheetPricePreflightV1.Resource).Select(x => x.MenuId).SingleAsync();
        Assert.Equal(1, await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == menuId && x.ActionCode == "control").ExecuteDeleteAsync());
        Assert.True(await h.Db.Sys_RoleActions.AnyAsync(x => x.RoleId == 72 && x.MenuId == menuId && x.ActionCode == "edit"));
        var restore = new SheetPriceControlRequestV1("2", "RESTORE", "模拟恢复", original.Profile.ProfileRef);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ControlAsync(reference.PriceId, Guid.NewGuid(), "\"2\"", restore, default));
        Assert.Equal(404, denied.Status);

        var before = await SheetPriceCounts(h);
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CommitAsync(Guid.NewGuid(), PriceBatch(ready, ready.Rows.Select(row => row.RowKey)), default));
        Assert.Equal((409, "PRICE_IDENTITY_RETIRED"), (rejected.Status, rejected.Message));
        Assert.Equal(before, await SheetPriceCounts(h));
        var store = new SheetPricePublicationStoreV1(h.Db, f.Protection);
        Assert.Null(await store.PreviewCommand(ready.PreviewId, default));
        var fresh = await f.Prepare(h.Db, [0], unitPrice: "9.75", expectReady: false);
        Assert.Equal("INVALID", fresh.Status);
        Assert.Contains(Assert.Single(fresh.Rows).Issues, issue => issue.Code == "PRICE_IDENTITY_RETIRED");
        var query = new SheetPriceQueryRequestV1("PRICE-L", "BPA", SheetPriceImportDiv.Standard, f.Day, null, f.Customer, null);
        var item = Assert.Single((await owner.QueryAsync(query, default)).Items);
        Assert.Equal("RETIRED", item.State);
        Assert.Null(item.Price);
        var historical = await owner.ReadVersionAsync(reference.PriceId, reference.VersionNo, default);
        Assert.Equal(reference, historical.Version.Reference);
        Assert.Equal(retired, historical.CurrentControl);

        await EngineeringAction(h, SheetPricePreflightV1.Resource, "control");
        var restored = await owner.ControlAsync(reference.PriceId, Guid.NewGuid(), "\"2\"", restore, default);
        Assert.Equal("ACTIVE", restored.Control?.State);
        Assert.Equal(reference, Assert.Single((await owner.QueryAsync(query, default)).Items).Price!.Version.Reference);
    }
    [CurrentPermissionPostgresFact]
    public async Task WP0405_R2_hidden_retired_identity_has_the_same_http_body_as_a_missing_original()
    {
        await using var h = await Seed();
        var fixture = await SheetPriceFixture(h);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => server.Context(new TenantContext { CurrentTenantId = h.Tenant }));
        services.AddDataProtection().PersistKeysToDbContext<CP6Context>().SetApplicationName("CP6");
        await using var provider = services.BuildServiceProvider();
        var f = fixture with { Protection = provider.GetRequiredService<IDataProtectionProvider>() };
        var owner = f.Owner(h.Db);
        var manual = await f.Prepare(h.Db, [0, 1]);
        var selected = manual.Rows.Select(row => row.RowKey).ToArray();
        var query = new SheetPriceQueryRequestV1("PRICE-L", "BPA", SheetPriceImportDiv.Standard, f.Day, null, f.Customer, null);
        Assert.Empty((await owner.QueryAsync(query, default)).Items);

        string[] cells = ["PRICE", f.Customer, "A", f.Papers[0], "P", "E", f.Papers[0], "P", "E", f.Papers[0], "P", "E", "6.125"];
        var bytes = SheetPriceWorkbookTests.CreateWorkbook(rows: [SheetUnitPriceService.RequiredColumns, cells]);
        var input = (await ContentInput(h, bytes)) with { FileName = "simulated-price.xlsx" };
        await ContentOwner(h, f.Files, new ContentInspector()).UploadAsync(input, new MemoryStream(bytes));
        var file = await f.PrepareFile(h.Db, input.FileName, bytes);
        var saved = await owner.CommitAsync(Guid.NewGuid(), PriceBatch(file, [Assert.Single(file.Rows).RowKey]), default);
        var reference = Assert.Single(saved.Rows).Version!;
        var staleKey = Guid.NewGuid();
        var stale = await owner.CommitAsync(staleKey, PriceBatch(manual, selected), default);
        Assert.Equal(("REJECTED", "PREVIEW_STALE"), (stale.State, stale.ErrorCode));
        var policy = file.SupplementSnapshot.ProfileSnapshot!.ProfileRef;
        var retired = await owner.ControlAsync(reference.PriceId, Guid.NewGuid(), "\"1\"",
            new("1", "RETIRE", "模拟停用", policy), default);
        Assert.Equal("RETIRED", retired.Control?.State);
        var invalidManual = await f.Prepare(h.Db, [0], expectReady: false);
        Assert.Equal("INVALID", invalidManual.Status);
        Assert.Contains(Assert.Single(invalidManual.Rows).Issues, issue => issue.Code == "PRICE_IDENTITY_RETIRED");

        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(55473) });
        var auth = await Login(host, h);
        var fileMenu = await h.Db.Sys_Menus.Where(x => x.MenuKey == OperationsOwnerV1.FileContent).Select(x => x.MenuId).SingleAsync();
        Assert.Equal(1, await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == fileMenu && x.ActionCode == "query")
            .ExecuteDeleteAsync());
        var before = await SheetPriceCounts(h);
        var store = new SheetPricePublicationStoreV1(h.Db, f.Protection);
        var controlsBefore = await Controls();
        var missingPriceId = Guid.NewGuid();
        using var missingVersion = await host.Send(OperationsRequest(auth, HttpMethod.Get,
            $"{PricePreviewApi}/{missingPriceId:D}/versions/{reference.VersionNo}"));
        Assert.Equal(HttpStatusCode.NotFound, missingVersion.StatusCode);
        var missingBody = await missingVersion.Content.ReadAsByteArrayAsync();
        Assert.Equal("{\"code\":404,\"message\":\"PRICE_ORIGINAL_NOT_FOUND\"}"u8.ToArray(), missingBody);
        using var hiddenVersion = await host.Send(OperationsRequest(auth, HttpMethod.Get,
            $"{PricePreviewApi}/{reference.PriceId:D}/versions/{reference.VersionNo}"));
        await AssertMissing(hiddenVersion);

        var command = Guid.NewGuid();
        using var missingPreview = await Batch(Guid.NewGuid(), manual with { PreviewId = Guid.NewGuid() });
        await AssertMissing(missingPreview);
        using var hiddenBatch = await Batch(command, manual);
        await AssertMissing(hiddenBatch);
        using var hiddenInvalidBatch = await Batch(Guid.NewGuid(), invalidManual);
        await AssertMissing(hiddenInvalidBatch);
        using var hiddenInvalidPreview = await host.Send(OperationsRequest(auth, HttpMethod.Get,
            $"{PricePreviewApi}/imports/{invalidManual.PreviewId:D}"));
        await AssertMissing(hiddenInvalidPreview);
        using var absentReceipt = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{PricePreviewApi}/commands/{command:D}"));
        await AssertMissing(absentReceipt);
        using var hiddenStale = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{PricePreviewApi}/commands/{staleKey:D}"));
        await AssertMissing(hiddenStale);
        using var hiddenStaleReplay = await Batch(staleKey, manual);
        await AssertMissing(hiddenStaleReplay);
        using var hiddenStaleConflict = await Batch(staleKey, manual, "模拟其他理由");
        await AssertMissing(hiddenStaleConflict);

        var hiddenQuery = await owner.QueryAsync(query, default);
        Assert.Equal(0, hiddenQuery.Total);
        Assert.Empty(hiddenQuery.Items);
        var restore = new SheetPriceControlRequestV1("2", "RESTORE", "模拟恢复", policy);
        using var missingControl = await Control(missingPriceId);
        await AssertMissing(missingControl);
        using var hiddenControl = await Control(reference.PriceId);
        await AssertMissing(hiddenControl);
        var observed = await f.Prepare(h.Db, [0, 1]);
        Assert.Equal(manual.Rows.OrderBy(row => row.FullKey!.PaperCdB).Select(ObservedHead),
            observed.Rows.OrderBy(row => row.FullKey!.PaperCdB).Select(ObservedHead));

        await EngineeringAction(h, OperationsOwnerV1.FileContent, "query");
        using var readableBatch = await Batch(command, manual);
        Assert.Equal(HttpStatusCode.Conflict, readableBatch.StatusCode);
        Assert.Equal("{\"code\":409,\"message\":\"PRICE_IDENTITY_RETIRED\"}"u8.ToArray(), await readableBatch.Content.ReadAsByteArrayAsync());
        using var readableStale = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{PricePreviewApi}/commands/{staleKey:D}"));
        Assert.Equal(stale.ReceiptDigest, (await ReadPrice<SheetPriceReceiptV1>(readableStale)).ReceiptDigest);
        Assert.Equal(before, await SheetPriceCounts(h));
        Assert.Equal(controlsBefore, await Controls());
        Assert.Null(await store.PreviewCommand(manual.PreviewId, default));

        async Task<SheetPriceControlV1[]> Controls() =>
            (await store.Controls([reference.PriceId], default)).OrderBy(row => row.Revision).Select(row => row.Control).ToArray();

        async Task AssertMissing(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(missingBody, await response.Content.ReadAsByteArrayAsync());
        }

        async Task<HttpResponseMessage> Batch(Guid key, SheetPricePreviewReadV1 preview, string reason = "模拟提交理由")
        {
            using var request = OperationsRequest(auth, HttpMethod.Post, $"{PricePreviewApi}/batches",
                PriceBatch(preview, preview.Rows.Select(row => row.RowKey)) with { Reason = reason });
            request.Headers.Add("Idempotency-Key", key.ToString("D"));
            return await host.Send(request);
        }

        async Task<HttpResponseMessage> Control(Guid priceId)
        {
            using var request = OperationsRequest(auth, HttpMethod.Post, $"{PricePreviewApi}/{priceId:D}/control", restore);
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
            request.Headers.Add("If-Match", "\"2\"");
            return await host.Send(request);
        }

        static object ObservedHead(SheetPricePreviewRowV1 row) => new
        {
            row.Classification, row.MetadataComparison, row.ExpectedPublishedHead, row.ExpectedControlRevision
        };
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0405_file_ready_keeps_exact_original_and_unselected_rows_without_price_effect()
    {
        await using var h = await Seed();
        var f = await SheetPriceFixture(h);
        string[] Cells(string back) => ["PRICE", f.Customer, "A", f.Papers[0], "P", "E", f.Papers[0], "P", "E", back, "P", "E", "6.125"];
        var bytes = SheetPriceWorkbookTests.CreateWorkbook(rows: [SheetUnitPriceService.RequiredColumns, ..f.Papers.Select(Cells)]);
        var input = (await ContentInput(h, bytes)) with { FileName = "simulated-price.xlsx" };
        await ContentOwner(h, f.Files, new ContentInspector()).UploadAsync(input, new MemoryStream(bytes));
        var original = await f.PrepareFile(h.Db, input.FileName, bytes);
        Assert.Equal(new[] { 17, 18, 19 }, original.Rows.Select(row => row.SourceLine!.Value));
        var key = Guid.NewGuid();
        var request = PriceBatch(original, ["L:17", "L:19"]);
        var result = await f.Owner(h.Db).CommitAsync(key, request, default);
        Assert.Equal(new[] { "L:17", "L:19" }, result.Rows.Select(row => row.RowKey));
        Assert.Equal((2, 2, 2, 1), await SheetPriceCounts(h));
        var reference = result.Rows[0].Version!;
        var history = await f.Owner(h.Db).ReadVersionAsync(reference.PriceId, reference.VersionNo, default);
        Assert.Equal(input.FileId, history.Version.File?.Reference.Id);
        Assert.Equal(input.Digest, history.Version.File?.Reference.Digest);
        Assert.Equal("6.125", history.Version.UnitPrice);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0405_source_share_lock_is_taken_once_and_reacquired_after_savepoint_rollback()
    {
        var probe = new SheetPriceLockCommands();
        await using var db = server.Context(new TenantContext { CurrentTenantId = Guid.NewGuid() }, null, probe);
        await using var transaction = await db.Database.BeginTransactionAsync();
        SheetPriceSourceFenceV1.Enable(db);
        await transaction.CreateSavepointAsync("price_original");
        const string statement = "LOCK TABLE cp6_sheet_price_v1.versions,\"cp6_sheet_price_v1\".\"versions\" IN SHARE MODE";
        Assert.True(await SheetPriceSourceFenceV1.TryShare(db, statement, default));
        Assert.True(await SheetPriceSourceFenceV1.TryShare(db, statement, default));
        Assert.Single(probe.Statements);
        Assert.DoesNotContain(',', probe.Statements[0]);
        await transaction.RollbackToSavepointAsync("price_original");
        Assert.True(await SheetPriceSourceFenceV1.TryShare(db, statement, default));
        Assert.Equal(2, probe.Statements.Count);
        await transaction.RollbackAsync();
    }

    private static async Task<(int Identities, int Versions, int Notices, int Journal)> SheetPriceCounts(Harness h) =>
        (await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_sheet_price_v1.identities WHERE tenant_id={h.Tenant}").SingleAsync(),
         await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_sheet_price_v1.versions WHERE tenant_id={h.Tenant}").SingleAsync(),
         await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_sheet_price_v1.outbox WHERE tenant_id={h.Tenant}").SingleAsync(),
         await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant} AND owner='Main.Erp.SheetPrice.v1'").SingleAsync());

    private sealed class SheetPriceCommitProbe : DbTransactionInterceptor
    {
        internal bool LoseReply { get; init; }
        internal bool Hold { get; init; }
        internal TaskCompletionSource Staged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Hold)
            {
                Staged.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }
            return result;
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => LoseReply ? throw new InvalidOperationException("模拟 COMMIT 成功但返回丢失")
                : Task.CompletedTask;
    }

    private sealed class SheetPriceSecondVersionFault : DbCommandInterceptor
    {
        internal int VersionInsertions { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_sheet_price_v1.versions", StringComparison.Ordinal) && ++VersionInsertions == 2)
                throw new InvalidOperationException("模拟第二行持久化失败");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class SheetPriceLockCommands : DbCommandInterceptor
    {
        internal List<string> Statements { get; } = [];
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("LOCK TABLE ", StringComparison.Ordinal)) Statements.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    private sealed record SheetPriceTestFixture(Harness Harness, IConfigurationRoot Configuration, SheetPriceProfileDefinitionV1 Definition,
        string Customer, string[] Papers, DateOnly Day, IDataProtectionProvider Protection, ContentStore Files)
    {
        private (SheetPricePreflightV1 Preflight, SheetPricePublicationV1 Owner) Services(CP6Context db, TimeProvider? clock = null)
        {
            var catalog = new AuthorizationCatalogStoreV1();
            catalog.RegisterScope(SheetPricePreflightV1.Resource, "模拟板纸价格", [5], 5);
            catalog.RegisterFields(SheetPricePreflightV1.Resource, [new("UnitPrice", "单价")]);
            catalog.RegisterScope(EstimateSheetPriceOwnerV2.Resource, "模拟估算板纸成本", [1, 2, 3, 4, 5], 1);
            catalog.RegisterFields(EstimateSheetPriceOwnerV2.Resource, [new("Amount", "材料金额"), new("UnitPrice", "材料单价")]);
            catalog.RegisterScope(OperationsOwnerV1.BusinessPartner, "模拟伙伴", [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(OperationsOwnerV1.BusinessPartner, BusinessPartnerWorkspaceV1.PermissionFields);
            foreach (var resource in new[] { OperationsOwnerV1.Product, OperationsOwnerV1.CurrencyPolicy, OperationsOwnerV1.UomProfile })
            {
                catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
                catalog.RegisterFields(resource, []);
            }
            foreach (var resource in new[] { OperationsOwnerV1.EngineeringRevision, OperationsOwnerV1.EngineeringProduct, OperationsOwnerV1.FileContent })
            {
                catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
                catalog.RegisterFields(resource, resource == OperationsOwnerV1.FileContent ? [new("Content", "原件"), new("FileName", "文件名")] : []);
            }
            catalog.Seal();
            var http = new DefaultHttpContext { User = Harness.Http.User };
            var authority = new OperationsOwnerV1(db, new OperationsHttp { HttpContext = http }, _ => Task.FromResult(Harness.User), catalog.Capture);
            var partners = UseWorkspace(Harness, db, Protection);
            var files = ContentOwner(Harness, Files, new ContentInspector(), db);
            clock ??= TimeProvider.System;
            var preflight = new SheetPricePreflightV1(db, authority, partners, files, Configuration, Protection, clock, FixtureMaster);
            return (preflight, new(db, authority, preflight, partners, files, Protection, clock));
        }

        internal SheetPricePublicationV1 Owner(CP6Context db, TimeProvider? clock = null) => Services(db, clock).Owner;

        internal async Task<SheetPricePreviewReadV1> Prepare(CP6Context db, int[] indices, SheetPriceImportDiv div = SheetPriceImportDiv.Standard,
            DateOnly? basisDate = null, string unitPrice = "8.75", bool expectReady = true, TimeProvider? clock = null)
        {
            var preflight = Services(db, clock).Preflight;
            var context = new SheetPriceContextRequestV1("PRICE-L", "BPA", basisDate ?? Day, div, "PRICE-13-XLSX-1");
            var metadata = await preflight.MetadataAsync(context, default);
            var rows = indices.Select(i => new SheetPriceManualRowV1(Guid.NewGuid(), "PRICE", Customer, "A", Papers[0], "P", "E",
                Papers[0], "P", "E", Papers[i], "P", "E", unitPrice)).ToArray();
            var selected = new SheetPriceMetadataSelectionV1(metadata.ContextId, metadata.ContextDigest,
                Assert.Single(metadata.Profiles).ProfileRef, []);
            var result = await preflight.ManualAsync(new(context.LegalEntityKey, context.BaseCd, context.BaseDate, context.ImportDiv,
                context.FormatVersion, "模拟人工原因", selected, rows), default);
            if (expectReady)
                Assert.True(result.Status == "READY", string.Join(',', result.Issues.Select(x => x.Path + "/" + x.Code).Distinct()));
            return result;
        }

        internal async Task<SheetPricePreviewReadV1> PrepareFile(CP6Context db, string name, byte[] file)
        {
            var preflight = Services(db).Preflight;
            var context = new SheetPriceContextRequestV1("PRICE-L", "BPA", Day, SheetPriceImportDiv.Standard, "PRICE-13-XLSX-1");
            var metadata = await preflight.MetadataAsync(context, default);
            var selection = new SheetPriceMetadataSelectionV1(metadata.ContextId, metadata.ContextDigest, Assert.Single(metadata.Profiles).ProfileRef, []);
            var result = await preflight.FileAsync(context, selection, name, file.Length, new MemoryStream(file), default);
            Assert.True(result.Status == "READY", string.Join(',', result.Issues.Select(x => x.Path + "/" + x.Code).Distinct()));
            return result;
        }

        private static async Task<SheetPriceMasterEvidenceV1> FixtureMaster(CP6Context db, SheetPriceProfileDefinitionV1 profile,
            DateOnly date, DateTimeOffset now, CancellationToken ct)
        {
            // 只有隔离夹具登记压纹原件。同行的真实担当、楞型、印刷、纸料、伙伴等继续走已交付 Owner。
            var read = await SheetPriceMasterEvidenceV1.ReadAsync(db, profile, date, now, ct);
            var emboss = await db.MasterGenericCodes.AsNoTracking().SingleAsync(x => x.GroupCode == "SIM_PRICE_EMBOSS" && x.Code == "E", ct);
            var body = JsonSerializer.Serialize(new { emboss.Id, emboss.TenantId, emboss.GroupCode, emboss.Code, date }, PriceWire);
            return read with { Emboss = new Dictionary<string, SheetPriceSourceV1> { ["E"] = new("SIMULATED.PriceEmboss", emboss.Id.ToString("D"),
                Convert.ToBase64String(emboss.RowVersion!), SheetPriceProfileCatalogV1.RawDigest(body), body) } };
        }
    }

    private static async Task<SheetPriceTestFixture> SheetPriceFixture(Harness h, int quantityScale = 4)
    {
        await ProvisionWorkspace(h, primaryLegal: "PRICE-L");
        foreach (var action in new[] { "query", "import", "edit", "control" }) await EngineeringAction(h, SheetPricePreflightV1.Resource, action);
        await GrantProductIdentity(h);
        await GrantUomProfile(h);
        await GrantCurrencyPolicy(h);
        var protection = new EphemeralDataProtectionProvider();
        var (_, customer) = await CreateUsePartner(h, protection, legal: "PRICE-L");
        await h.Db.Sys_Tenants.Where(x => x.Id == h.Tenant).ExecuteUpdateAsync(update => update.SetProperty(x => x.TimeZoneId, "UTC"));
        h.Db.MasterStaffs.Add(new() { StaffCd = "PRICE", StaffName = "模拟担当", BaseCd = "BPA" });
        h.Db.MasterGenericCodes.AddRange(new() { GroupCode = "M067", Code = "A", Name = "模拟楞型" },
            new() { GroupCode = "M014", Code = "P", Name = "模拟印刷" },
            new() { GroupCode = "SIM_PRICE_EMBOSS", Code = "E", Name = "隔离夹具模拟压纹" });
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        var unit = await MakeUnit(Units(h), BaseUnit("CASE", "COUNT", quantityScale));
        var currency = await MakeCurrency(Currencies(h), CurrencyInput("USD") with { PriceDigits = 4 });
        var papers = new Dictionary<string, EngineeringSourceRefV1>();
        for (var i = 0; i < 3; i++)
        {
            var id = await SeedIdentityProduct(h, "PRICE" + i);
            var original = await ProductIdentity(h).ReadAsync(id);
            papers.Add(original.MaterialKey.ItemCode, original.Reference);
        }
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var definition = new SheetPriceProfileDefinitionV1("SIMULATED-PAPER", "1", "1", new(h.Tenant, "PRICE-L", "BPA", SheetPriceImportDiv.Standard),
            day, null, ["PRICE-13-XLSX-1"], currency.Reference, currency.Reference, unit.Reference, new("EXACT", unit.Reference, null),
            "COMPOSITION_ONLY", [], "模拟构成政策", new("ALL_POSITIVE", unit.Reference, [], "模拟数量政策"),
            new("BASE_DATE", "FIXED_END", day.AddDays(5)), new(false), papers, ["PRICE"], ["A"], ["P"], ["E"]);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SheetPricePreflight:Profiles:0"] = JsonSerializer.Serialize(definition, PriceWire),
            ["FileContent:PriceWorkbookV1"] = "{\"revision\":\"1\",\"maxParts\":32,\"maxExpandedBytes\":100000,\"maxSheets\":4,\"maxRows\":100,\"maxCells\":1300,\"maxSharedStrings\":200}"
        }).Build();
        return new(h, config, definition, customer, papers.Keys.ToArray(), day, protection, new ContentStore());
    }
}
