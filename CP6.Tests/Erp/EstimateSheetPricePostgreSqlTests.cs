using System.Data.Common;
using System.Net;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DTOs;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0406_legacy_estimate_calculate_does_not_consume_old_price_table()
    {
        await using var h = await Seed();
        var row = new CP6.Entity.DomainModels.Erp.SheetUnitPriceEstimate
        {
            BaseCd = "BPA", CustomerCd = "SIMULATED", SheetFlute = "A",
            PaperCdF = "F", PrintCdF = "P", EmbossCdF = "E",
            PaperCdC = "C", PrintCdC = "P", EmbossCdC = "E",
            PaperCdB = "B", PrintCdB = "P", EmbossCdB = "E",
            RevisionDate = DateTime.Today, UnitPrice = 999m
        };
        h.Db.SheetUnitPriceEstimates.Add(row);
        await h.Db.SaveChangesAsync();

        var result = await new EstimateCalcService(h.Db).CalculateAsync(new EstimateCalcDto
        {
            CustomerCd = row.CustomerCd, QtnBaseCd = row.BaseCd, SheetFlute = row.SheetFlute,
            PaperCdF = row.PaperCdF, SheetDimW = 1000, SheetDimF = 1000
        });

        Assert.Equal(30m, result.StandardUnitPrice);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0406_complete_material_and_quantity_coverage_adopts_both_originals_and_preserves_history_after_retire()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h);
        var lookup = fixture.Lookups[0];
        var first = await fixture.Estimate.LookupAsync(lookup);
        Assert.Equal(fixture.Versions[0].Reference, first.Original.Reference);
        Assert.Equal("8.75", first.Rate.Amount);
        Assert.Equal(EstimateSheetPriceValuesV2.SelectorDigest(lookup.Criteria), first.Rate.SelectorDigest);
        Assert.Equal(2, first.SourceMembers.Length);
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            fixture.Estimate.LookupAsync(fixture.Lookups[1]));
        Assert.Equal("PAPER_PRICE_COVERAGE_UNPROVEN", rejected.Message);

        var id = Guid.NewGuid();
        var firstLine = EstimateLine(lookup, first, "2");
        var incomplete = new EstimateSheetPriceCalculateV2(lookup.EstimateId,
            fixture.Lookups.Select(x => x.Criteria.Material!.MaterialId).ToArray(), [firstLine]);
        var missingLine = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(id, incomplete));
        Assert.Equal("EST_PRICE_COVERAGE_INCOMPLETE", missingLine.Message);
        await fixture.Price.RecordEstimateCoverage(fixture.Policies[1], default);
        var second = await fixture.Estimate.LookupAsync(fixture.Lookups[1]);
        var request = incomplete with { Materials = [firstLine, EstimateLine(fixture.Lookups[1], second, "0.5")] };
        var fault = new EstimateBindingFault();
        await using (var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [fault]))
        {
            var consumer = new EstimateSheetPriceOwnerV2(writer, fixture.SourceFixture.Owner(writer),
                fixture.SourceFixture.Protection, TimeProvider.System);
            await Assert.ThrowsAsync<InvalidOperationException>(() => consumer.CalculateAsync(id, request));
        }
        Assert.Equal(3, fault.Insertions);
        Assert.Equal(0, await BindingCount());
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.RecoverAsync(id))).Status);

        var run = await fixture.Estimate.CalculateAsync(id, request);
        Assert.Equal(2, run.Materials.Length);
        Assert.All(run.Materials, material => Assert.Equal(["PRICE_COVERAGE_POLICY", "PRIMARY"],
            material.Price.SourceMembers.Select(member => member.Role)));
        Assert.All(run.Materials, material => Assert.All(material.Guards, guard =>
        {
            Assert.Equal("CALCULATE", guard.Operation);
            Assert.Equal(run.BusinessIntentDigest, guard.BusinessIntentDigest);
            Assert.True(guard.HeldUntilTransactionEnd);
        }));
        Assert.Equal(["21.875", "65.625"], run.Tiers.Select(tier => tier.TotalCost));
        Assert.Equal(4, await BindingCount());
        var reversed = request with { Materials = request.Materials.Reverse().ToArray() };
        Assert.Equal(run.BusinessIntentDigest, (await fixture.Estimate.CalculateAsync(id, reversed)).BusinessIntentDigest);

        await fixture.Price.ControlAsync(first.Original.Reference.PriceId, Guid.NewGuid(), "\"1\"",
            new("1", "RETIRE", "模拟停止新采用", first.Original.Profile.ProfileRef), default);
        var retired = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            fixture.Estimate.CalculateAsync(Guid.NewGuid(), request));
        Assert.Equal((409, "PRICE_IDENTITY_RETIRED"), (retired.Status, retired.Message));
        Assert.Equal(JsonSerializer.Serialize(run), JsonSerializer.Serialize(await fixture.Estimate.RecoverAsync(id)));
        Assert.Equal(JsonSerializer.Serialize(run), JsonSerializer.Serialize(await fixture.Estimate.CalculateAsync(id, request)));

        var events = await h.Db.Database.SqlQuery<EstimateNoticeProbe>($"""
            SELECT event_id AS "Id", body AS "Body" FROM cp6_sheet_price_v1.outbox
            WHERE tenant_id={h.Tenant} AND price_id={first.Original.Reference.PriceId}
            ORDER BY control_revision DESC
            """).ToArrayAsync();
        Assert.Equal(2, events.Length);
        Assert.Equal("RECORDED", await fixture.Estimate.ReplaySourceNotice(events[0].Id, events[0].Body));
        Assert.Equal("DUPLICATE", await fixture.Estimate.ReplaySourceNotice(events[0].Id, events[0].Body));
        Assert.Equal("CONFLICT", await fixture.Estimate.ReplaySourceNotice(events[0].Id, [..events[0].Body, (byte)' ']));
        Assert.Equal("RECORDED", await fixture.Estimate.ReplaySourceNotice(events[1].Id, events[1].Body));
        var generations = await fixture.Estimate.ObserveSourceChanges(id);
        Assert.Equal(2, generations[firstLine.BindingId]);
        Assert.Equal(0, generations[request.Materials[1].BindingId]);
        Assert.Equal(JsonSerializer.Serialize(run), JsonSerializer.Serialize(await fixture.Estimate.RecoverAsync(id)));

        Task<int> BindingCount() => h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_estimate_price_v2.source_bindings
            WHERE tenant_id={h.Tenant} AND command_key={id}
            """).SingleAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0406_R1_full_owner_materials_remain_required_after_second_policy_retires()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h);
        await fixture.Price.RecordEstimateCoverage(fixture.Policies[1], default);
        var full = new EstimateSheetPriceCalculateV2(fixture.Lookups[0].EstimateId,
            fixture.Lookups.Select(x => x.Criteria.Material!.MaterialId).ToArray(),
            [EstimateLine(fixture.Lookups[0], await fixture.Estimate.LookupAsync(fixture.Lookups[0]), "1"),
             EstimateLine(fixture.Lookups[1], await fixture.Estimate.LookupAsync(fixture.Lookups[1]), "1")]);
        var fullKey = Guid.NewGuid();
        var run = await fixture.Estimate.CalculateAsync(fullKey, full);
        Assert.Equal(2, run.Materials.Length);
        Assert.Equal(["1", "3"], run.Tiers.Select(x => x.Quantity));

        await fixture.Price.RecordEstimateCoverage(fixture.Policies[1] with { Revision = "2", State = "RETIRED" }, default);
        var retiredKey = Guid.NewGuid();
        var retired = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(retiredKey, full));
        Assert.Equal((422, "PAPER_PRICE_COVERAGE_UNPROVEN"), (retired.Status, retired.Message));

        var narrowed = full with { ExpectedMaterialIds = [full.ExpectedMaterialIds[0]], Materials = [full.Materials[0]] };
        var narrowedKey = Guid.NewGuid();
        var incomplete = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(narrowedKey, narrowed));
        Assert.Equal((422, "EST_PRICE_COVERAGE_INCOMPLETE"), (incomplete.Status, incomplete.Message));
        foreach (var key in new[] { retiredKey, narrowedKey })
            await AssertNoEstimatePriceEffects(h, fixture.Estimate, key);
        Assert.Equal(JsonSerializer.Serialize(run), JsonSerializer.Serialize(await fixture.Estimate.RecoverAsync(fullKey)));
        Assert.Equal(JsonSerializer.Serialize(run), JsonSerializer.Serialize(await fixture.Estimate.CalculateAsync(fullKey, full)));
    }

    private static async Task AssertNoEstimatePriceEffects(Harness h, EstimateSheetPriceOwnerV2 estimate, Guid key)
    {
        var count = await h.Db.Database.SqlQuery<int>($"""
            SELECT (SELECT count(*) FROM cp6_estimate_price_v2.source_bindings WHERE tenant_id={h.Tenant} AND command_key={key})::int
                 + (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant} AND operation_id={key})::int AS "Value"
            """).SingleAsync();
        Assert.Equal(0, count);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => estimate.RecoverAsync(key));
        Assert.Equal((404, "PRICE_ORIGINAL_NOT_FOUND"), (missing.Status, missing.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0406_R1_rejects_extra_material_and_inexact_tiers_and_pins_original_revision()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h);
        await fixture.Price.RecordEstimateCoverage(fixture.Policies[1], default);
        var first = fixture.Lookups[0];
        var second = fixture.Lookups[1];
        var full = new EstimateSheetPriceCalculateV2(first.EstimateId,
            [first.Criteria.Material!.MaterialId, second.Criteria.Material!.MaterialId],
            [EstimateLine(first, await fixture.Estimate.LookupAsync(first), "1"),
             EstimateLine(second, await fixture.Estimate.LookupAsync(second), "1")]);
        var committedKey = Guid.NewGuid();
        var original = await fixture.Estimate.CalculateAsync(committedKey, full);

        // 两张票据曾有效，当前估算已去掉第二项。多提交一项仍须整笔拒绝。
        var revised = fixture.Draft with
        {
            Materials = fixture.Draft.Materials.Where(x => x.MaterialId == first.Criteria.Material!.MaterialId).ToArray()
        };
        Assert.Equal(2, await fixture.Estimate.RecordDraftCoverageAsync(revised, 1));
        await RejectLookup(second);
        await RejectRun(full);
        var firstOnly = full with { ExpectedMaterialIds = [first.Criteria.Material!.MaterialId], Materials = [full.Materials[0]] };

        foreach (var quantities in new[] { new[] { "1" }, new[] { "3", "1" }, new[] { "1", "3", "3.5" }, new[] { "1", "2" } })
        {
            var mismatch = first with { Criteria = first.Criteria with { Quantities = quantities } };
            await RejectLookup(mismatch);
            await RejectRun(firstOnly with { Materials = [firstOnly.Materials[0] with { Lookup = mismatch }] });
        }

        var staleKey = Guid.NewGuid();
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(staleKey, firstOnly));
        Assert.Equal((409, "EST_PRICE_DRAFT_STALE"), (stale.Status, stale.Message));
        await AssertNoEstimatePriceEffects(h, fixture.Estimate, staleKey);
        var current = firstOnly with { Materials = [EstimateLine(first, await fixture.Estimate.LookupAsync(first), "1")] };
        Assert.Single((await fixture.Estimate.CalculateAsync(Guid.NewGuid(), current)).Materials);

        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(await fixture.Estimate.RecoverAsync(committedKey)));
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(await fixture.Estimate.CalculateAsync(committedKey, full)));

        async Task RejectLookup(EstimatePriceLookupV2 lookup)
        {
            var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.LookupAsync(lookup));
            Assert.Equal((422, "EST_PRICE_COVERAGE_INCOMPLETE"), (rejected.Status, rejected.Message));
        }

        async Task RejectRun(EstimateSheetPriceCalculateV2 request)
        {
            var key = Guid.NewGuid();
            var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(key, request));
            Assert.Equal((422, "EST_PRICE_COVERAGE_INCOMPLETE"), (rejected.Status, rejected.Message));
            await AssertNoEstimatePriceEffects(h, fixture.Estimate, key);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0406_precision_selector_and_coverage_policy_changes_fail_closed()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var lookup = fixture.Lookups[0];
        var candidate = await fixture.Estimate.LookupAsync(lookup);
        var criteria = lookup.Criteria;
        var unsupported = lookup with { Criteria = criteria with { Quantities = ["1.0000000000001"] } };
        var precision = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.LookupAsync(unsupported));
        Assert.Equal("EST_PRICE_PRECISION_UNSUPPORTED", precision.Message);
        string[] exact = ["1.000000000001"];
        Assert.Equal(2, await fixture.Estimate.RecordDraftCoverageAsync(fixture.Draft with { Quantities = exact }, 1));
        var accepted = await fixture.Estimate.LookupAsync(lookup with { Criteria = criteria with { Quantities = exact } });
        Assert.NotEqual(candidate.Rate.SelectorDigest, accepted.Rate.SelectorDigest);
        var outside = lookup with { Criteria = criteria with { Quantities = ["1", "4"] } };
        Assert.Equal(3, await fixture.Estimate.RecordDraftCoverageAsync(fixture.Draft with { Quantities = outside.Criteria.Quantities }, 2));
        Assert.Equal("RATE_OUT_OF_QUANTITY_SCOPE",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.LookupAsync(outside))).Message);
        Assert.Equal(4, await fixture.Estimate.RecordDraftCoverageAsync(fixture.Draft, 3));
        candidate = await fixture.Estimate.LookupAsync(lookup);
        var layer = lookup with { Criteria = criteria with { MaterialCoverage = new("PAPER_SHEET", "LAYER_MATERIAL", "F", "PAPER_LAYER_ONLY") } };
        var wrongRole = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.LookupAsync(layer));
        Assert.Equal("PAPER_PRICE_COVERAGE_UNSUPPORTED", wrongRole.Message);
        var wrongBack = lookup with { Criteria = criteria with { PaperComposition = criteria.PaperComposition! with { PaperCdB = "DIFFERENT" } } };
        Assert.Equal("EST_PRICE_COVERAGE_INCOMPLETE",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.LookupAsync(wrongBack))).Message);
        var firstLine = EstimateLine(lookup, candidate, "1");
        var key = Guid.NewGuid();
        var command = new EstimateSheetPriceCalculateV2(lookup.EstimateId, [criteria.Material!.MaterialId], [firstLine]);
        var changedQuantities = firstLine with { Lookup = firstLine.Lookup with { Criteria = criteria with { Quantities = ["3"] } } };
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(key,
            command with { Materials = [changedQuantities] }));
        Assert.Equal("EST_PRICE_COVERAGE_INCOMPLETE", stale.Message);
        var forged = firstLine with { LookupTicket = "FORGED" };
        var noProof = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(key,
            command with { Materials = [forged] }));
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", noProof.Message);
        await fixture.Price.RecordEstimateCoverage(fixture.Policies[0] with { Revision = "2", State = "RETIRED" }, default);
        var stopped = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(key, command));
        Assert.Equal("PAPER_PRICE_COVERAGE_UNPROVEN", stopped.Message);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.RecoverAsync(key))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0406_price_accepts_exact_owner_scale_13_but_estimate_rejects_it_without_conversion()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, quantityScale: 13);
        Assert.Equal(13, fixture.Versions[0].Profile.MeasureUnit.QuantityScale);
        Assert.Equal("8.75", fixture.Versions[0].UnitPrice);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.LookupAsync(fixture.Lookups[0]));
        Assert.Equal((422, "EST_PRICE_PRECISION_UNSUPPORTED"), (denied.Status, denied.Message));
        Assert.Equal(fixture.Versions[0].Reference, (await fixture.Price.ReadVersionAsync(
            fixture.Versions[0].Reference.PriceId, fixture.Versions[0].Reference.VersionNo, default)).Version.Reference);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0406_estimate_held_price_identity_through_real_commit_and_recovers_lost_reply()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var lookup = fixture.Lookups[0];
        var selected = await fixture.Estimate.LookupAsync(lookup);
        var key = Guid.NewGuid();
        var request = new EstimateSheetPriceCalculateV2(lookup.EstimateId, [lookup.Criteria.Material!.MaterialId],
            [EstimateLine(lookup, selected, "1")]);
        var barrier = new SheetPriceCommitProbe { Hold = true, LoseReply = true };
        await using var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [barrier]);
        var consumer = new EstimateSheetPriceOwnerV2(writer, fixture.SourceFixture.Owner(writer),
            fixture.SourceFixture.Protection, TimeProvider.System);
        var pending = consumer.CalculateAsync(key, request);
        try
        {
            await barrier.Staged.Task.WaitAsync(TimeSpan.FromSeconds(12));
            var sourceId = selected.Original.Reference.PriceId;
            var lockAvailable = await h.Db.Database.SqlQuery<bool>($"""
                SELECT pg_catalog.pg_try_advisory_xact_lock(pg_catalog.hashtextextended(
                    'cp6-sheet-price/v1/' || {h.Tenant}::text || '/identity/' || key_digest,0)) AS "Value"
                FROM cp6_sheet_price_v1.identities WHERE tenant_id={h.Tenant} AND id={sourceId}
                """).SingleAsync();
            Assert.False(lockAvailable);
            var draftLockAvailable = await h.Db.Database.SqlQuery<bool>($"""
                SELECT pg_catalog.pg_try_advisory_xact_lock(pg_catalog.hashtextextended(
                    'cp6-sheet-price/v1/' || {h.Tenant}::text || '/estimate-draft/' || {lookup.EstimateId}::text,0)) AS "Value"
                """).SingleAsync();
            Assert.False(draftLockAvailable);
        }
        finally { barrier.Release.TrySetResult(); }
        var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => pending);
        Assert.Equal("COMMIT_UNKNOWN", lost.Message);
        var recovered = await fixture.Estimate.RecoverAsync(key);
        Assert.Equal(key, recovered.CommandKey);
        Assert.Equal(recovered.BusinessIntentDigest, (await fixture.Estimate.CalculateAsync(key, request)).BusinessIntentDigest);

        var retryProbe = new EstimateSerializationFault();
        var rollbackProbe = new EstimateRollbackReplyFault(retryProbe);
        var retryKey = Guid.NewGuid();
        await using (var retryWriter = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [retryProbe, rollbackProbe]))
        {
            var retry = new EstimateSheetPriceOwnerV2(retryWriter, fixture.SourceFixture.Owner(retryWriter),
                fixture.SourceFixture.Protection, TimeProvider.System);
            Assert.Equal(retryKey, (await retry.CalculateAsync(retryKey, request)).CommandKey);
        }
        Assert.True(retryProbe.Injected);
        Assert.True(rollbackProbe.Injected);
        Assert.Equal(retryKey, (await fixture.Estimate.RecoverAsync(retryKey)).CommandKey);

        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == EstimateSheetPriceOwnerV2.Resource);
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.RoleId == 72 && x.ActionCode == "add").ExecuteDeleteAsync();
        Assert.Equal(recovered.BusinessIntentDigest, (await fixture.Estimate.CalculateAsync(key, request)).BusinessIntentDigest);
        var change = request with { Materials = [request.Materials[0] with { Usage = "2" }] };
        Assert.Equal("KEY_REUSED_WITH_DIFFERENT_INTENT",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(key, change))).Message);
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.RoleId == 72 && x.ActionCode == "query").ExecuteDeleteAsync();
        var unreadable = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.CalculateAsync(key, change));
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Estimate.RecoverAsync(Guid.NewGuid()));
        Assert.Equal((absent.Status, absent.Message), (unreadable.Status, unreadable.Message));
    }

    private sealed record EstimateNoticeProbe(Guid Id, byte[] Body);

    [CurrentPermissionPostgresFact]
    public async Task WP0406_price_guard_reacquires_the_identity_after_savepoint_rollback()
    {
        await using var h = await Seed();
        await using var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant });
        var digest = Guid.NewGuid().ToString("N");
        var store = new SheetPricePublicationStoreV1(writer, new EphemeralDataProtectionProvider());
        await using var transaction = await writer.Database.BeginTransactionAsync();
        await transaction.CreateSavepointAsync("estimate_guard");
        await store.Lock("identity", [digest, digest], default);
        Assert.False(await CanLock());
        await transaction.RollbackToSavepointAsync("estimate_guard");
        Assert.True(await CanLock());
        await store.Lock("identity", [digest], default);
        Assert.False(await CanLock());
        await transaction.CommitAsync();
        Assert.True(await CanLock());

        Task<bool> CanLock() => h.Db.Database.SqlQuery<bool>($"""
            SELECT pg_catalog.pg_try_advisory_xact_lock(pg_catalog.hashtextextended(
                  'cp6-sheet-price/v1/' || {h.Tenant}::text || '/identity/' || {digest},0)) AS "Value"
            """).SingleAsync();
    }

    [Theory]
    [InlineData("""{"estimateId":"11111111-1111-1111-1111-111111111111","estimateId":"22222222-2222-2222-2222-222222222222","expectedMaterialIds":[],"materials":[]}""")]
    [InlineData("""{"estimateId":"AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA","expectedMaterialIds":[],"materials":[]}""")]
    [InlineData("""{"estimateId":"11111111-1111-1111-1111-111111111111","materials":[]}""")]
    public void WP0406_request_rejects_duplicate_missing_or_noncanonical_fields(string input)
    {
        using var body = JsonDocument.Parse(input);
        var invalid = Assert.Throws<OrderPriceCorrectionException>(() =>
            EstimateSheetPriceRequestV2.Read<EstimateSheetPriceCalculateV2>(body.RootElement));
        Assert.Equal((400, "EST_PRICE_REQUEST_INVALID"), (invalid.Status, invalid.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0406_http_recovery_checks_read_authority_before_replaying_or_exposing_an_occupied_key()
    {
        await using var h = await Seed();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => server.Context(new TenantContext { CurrentTenantId = h.Tenant }));
        services.AddDataProtection().PersistKeysToDbContext<CP6Context>().SetApplicationName("CP6");
        await using var provider = services.BuildServiceProvider();
        var fixture = await PrepareEstimateSheetPrices(h, provider.GetRequiredService<IDataProtectionProvider>(), materialCount: 1);
        var lookup = fixture.Lookups[0];
        var selected = await fixture.Estimate.LookupAsync(lookup);
        var key = Guid.NewGuid();
        var line = EstimateLine(lookup, selected, "1");
        var command = new EstimateSheetPriceCalculateV2(lookup.EstimateId, [lookup.Criteria.Material!.MaterialId], [line]);
        var original = await fixture.Estimate.CalculateAsync(key, command);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ASPNETCORE_URLS"] = "http://127.0.0.1:55474" });
        var auth = await Login(host, h);
        const string runs = "/api/main/v2/estimate-sheet-prices/runs";
        var missingTier = lookup with { Criteria = lookup.Criteria with { Quantities = ["1"] } };
        using var rejectedLookup = await Lookup(missingTier);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejectedLookup.StatusCode);

        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == EstimateSheetPriceOwnerV2.Resource);
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.RoleId == 72 && x.ActionCode == "add").ExecuteDeleteAsync();
        using var recovered = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{runs}/{key:D}"));
        Assert.Equal(original.BusinessIntentDigest, (await ReadPrice<EstimateSheetPriceRunV2>(recovered)).BusinessIntentDigest);
        using var replay = await Post(command);
        Assert.Equal(original.BusinessIntentDigest, (await ReadPrice<EstimateSheetPriceRunV2>(replay)).BusinessIntentDigest);
        var changed = command with { Materials = [line with { Usage = "2" }] };
        using var conflict = await Post(changed);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = EstimateSheetPriceOwnerV2.Resource, ScopeType = 4 });
        await h.Db.SaveChangesAsync();
        using var missingLookup = await Lookup(lookup with { EstimateId = Guid.NewGuid() });
        using var hiddenLookup = await Lookup(missingTier);
        using var scopedRun = await Post(changed);
        Assert.Equal(HttpStatusCode.NotFound, missingLookup.StatusCode);
        var absentOriginal = await missingLookup.Content.ReadAsByteArrayAsync();
        foreach (var response in new[] { hiddenLookup, scopedRun })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(absentOriginal, await response.Content.ReadAsByteArrayAsync());
        }

        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.RoleId == 72 && x.ActionCode == "query").ExecuteDeleteAsync();
        using var absent = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{runs}/{Guid.NewGuid():D}"));
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        var missing = await absent.Content.ReadAsByteArrayAsync();
        using var hidden = await host.Send(OperationsRequest(auth, HttpMethod.Get, $"{runs}/{key:D}"));
        using var hiddenReplay = await Post(command);
        using var hiddenConflict = await Post(changed);
        foreach (var response in new[] { hidden, hiddenReplay, hiddenConflict })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(missing, await response.Content.ReadAsByteArrayAsync());
        }

        async Task<HttpResponseMessage> Lookup(EstimatePriceLookupV2 input)
        {
            using var request = OperationsRequest(auth, HttpMethod.Post, "/api/main/v2/estimate-sheet-prices/lookup", input);
            return await host.Send(request);
        }

        async Task<HttpResponseMessage> Post(EstimateSheetPriceCalculateV2 input)
        {
            using var request = OperationsRequest(auth, HttpMethod.Post, runs, input);
            request.Headers.Add("Idempotency-Key", key.ToString("D").ToUpperInvariant());
            return await host.Send(request);
        }
    }

    private sealed class EstimateBindingFault : DbCommandInterceptor
    {
        internal int Insertions { get; private set; }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_estimate_price_v2.source_bindings", StringComparison.Ordinal) &&
                ++Insertions == 3) throw new InvalidOperationException("模拟第二个材料的来源绑定写入中止");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class EstimateSerializationFault : DbCommandInterceptor
    {
        internal bool Injected { get; private set; }
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Injected && command.CommandText.Contains("INSERT INTO cp6_estimate_price_v2.source_bindings", StringComparison.Ordinal))
            {
                Injected = true;
                await using var failure = command.Connection!.CreateCommand();
                failure.Transaction = command.Transaction;
                failure.CommandText = "DO $$ BEGIN RAISE EXCEPTION '模拟整笔事务中止' USING ERRCODE='40001'; END $$;";
                await failure.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
    }

    private sealed class EstimateRollbackReplyFault(EstimateSerializationFault serverAbort) : DbTransactionInterceptor
    {
        internal bool Injected { get; private set; }
        public override ValueTask<InterceptionResult> TransactionRollingBackAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (serverAbort.Injected && !Injected)
            {
                Injected = true;
                throw new InvalidOperationException("模拟服务器中止后回滚确认另行丢失");
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed record EstimateSheetPriceFixture(SheetPriceTestFixture SourceFixture, SheetPricePublicationV1 Price,
        EstimateSheetPriceOwnerV2 Estimate, SheetPriceVersionV1[] Versions, EstimatePriceLookupV2[] Lookups,
        EstimatePaperCoveragePolicyV2[] Policies, EstimatePriceDraftCoverageV2 Draft);

    private static async Task<EstimateSheetPriceFixture> PrepareEstimateSheetPrices(Harness h, IDataProtectionProvider? protection = null,
        int quantityScale = 12, int materialCount = 2)
    {
        var fixture = await SheetPriceFixture(h, quantityScale);
        if (protection is not null) fixture = fixture with { Protection = protection };
        await EngineeringAction(h, EstimateSheetPriceOwnerV2.Resource, "query");
        await EngineeringAction(h, EstimateSheetPriceOwnerV2.Resource, "add");
        await EngineeringAction(h, EstimateSheetPriceOwnerV2.Resource, "edit");
        fixture.Configuration["SheetPricePreflight:Profiles:1"] = JsonSerializer.Serialize(fixture.Definition with
        {
            Scope = fixture.Definition.Scope with { ImportDiv = SheetPriceImportDiv.Estimate },
            QuantityPolicy = fixture.Definition.QuantityPolicy with { Mode = "BOUNDED", Intervals = [new("0", "4")] }
        }, PriceWire);
        var price = fixture.Owner(h.Db);
        // 两份合成业务原件走 Main 价格发布和控制。只有压纹映射由隔离夹具提供。
        var prepare = await fixture.Prepare(h.Db, [0, 1], SheetPriceImportDiv.Estimate);
        var published = await price.CommitAsync(Guid.NewGuid(), PriceBatch(prepare, prepare.Rows.Select(x => x.RowKey)), default);
        var lookupId = Guid.NewGuid();
        var versions = new List<SheetPriceVersionV1>();
        var lookups = new List<EstimatePriceLookupV2>();
        var policies = new List<EstimatePaperCoveragePolicyV2>();
        foreach (var sourceRow in prepare.Rows)
        {
            var source = published.Rows.Single(x => x.RowKey == sourceRow.RowKey).Version!;
            var version = (await price.ReadVersionAsync(source.PriceId, source.VersionNo, default)).Version;
            versions.Add(version);
            var profile = version.Profile;
            var currency = profile.Currency.CurrencySourceRef;
            var unit = profile.MeasureUnit.UnitSourceRef;
            var material = fixture.Definition.Papers[version.FullKey.PaperCdB];
            EstimatePriceSourceRefV2 Ref(string owner, Guid id, string ver, string digest, string purpose) =>
                new(owner, id.ToString("D"), ver, digest, purpose);
            EstimatePriceBindingRefV2 Binding(EstimatePriceSourceRefV2 reference) => new(Guid.NewGuid(), reference.Digest);
            var currencySource = Ref(currency.Owner, currency.Id, currency.Version, currency.Digest, "CURRENCY");
            var unitSource = Ref(unit.Owner, unit.Id, unit.Version, unit.Digest, "UOM");
            var materialSource = Ref(material.Owner, material.Id, material.Version, material.Digest, "MATERIAL");
            var currencyBinding = Binding(currencySource);
            var unitBinding = Binding(unitSource);
            var materialBinding = Binding(materialSource);
            var composition = EstimateSheetPriceValuesV2.CompositionOf(version.FullKey);
            var criteria = new EstimatePriceLookupCriteriaV2(null, null, null, "STANDARD", fixture.Day,
                profile.QuantityPolicy.OutputQuantityUnitKey, profile.Currency.Code, profile.MeasureUnit.UnitKey, version.Customer.Id,
                null, null, ["1", "3"], "EST-SELECTOR/2", "PAPER_SHEET",
                new(Guid.NewGuid(), new("OWNER_REFERENCE", materialBinding, "模拟整张资料", null, null), null, null),
                EstimateSheetPriceValuesV2.WholeSheet, composition);
            lookups.Add(new("PRICE-L", "BPA", lookupId, criteria,
                new(currencyBinding, unitBinding, unitBinding, materialBinding, null, null),
                [new(currencyBinding, currencySource), new(unitBinding, unitSource), new(materialBinding, materialSource)]));
            policies.Add(new(Guid.NewGuid(), "1", "ACTIVE", profile.Scope, version.Reference, materialSource, composition,
                currencySource, unitSource, unitSource, fixture.Day, fixture.Day.AddDays(1),
                EstimateSheetPriceValuesV2.CoverageBasis, "模拟价格 Owner 整张覆盖原件"));
        }
        await price.RecordEstimateCoverage(policies[0], default);
        var draft = new EstimatePriceDraftCoverageV2(lookupId, "PRICE-L", "BPA", versions[0].Customer,
            lookups.Zip(policies).Take(materialCount).Select(x =>
                new EstimatePriceDraftMaterialV2(x.First.Criteria.Material!.MaterialId, x.Second.Material, x.Second.Composition)).ToArray(),
            ["1", "3"]);
        var estimate = new EstimateSheetPriceOwnerV2(h.Db, price, fixture.Protection, TimeProvider.System);
        Assert.Equal(1, await estimate.RecordDraftCoverageAsync(draft, 0));
        return new(fixture, price, estimate, versions.ToArray(), lookups.ToArray(), policies.ToArray(), draft);
    }

    private static EstimateSheetPriceLineV2 EstimateLine(EstimatePriceLookupV2 lookup, EstimatePaperPriceReadV2 price, string usage) =>
        new(Guid.NewGuid(), lookup, EstimateSheetPriceValuesV2.WholeSheet, price.LookupTicket, "PER_OUTPUT", usage, "模拟每件毛用量");
}
