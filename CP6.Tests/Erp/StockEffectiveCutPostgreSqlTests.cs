using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<Guid> ReceiveAt(PhysicalReturnFixture f, string from, string to, DateTimeOffset at)
    {
        var app = f.Approval.Application.ApplicationId;
        var input = PhysicalInput(await f.Owner.PhysicalReturnContextAsync(app), from, to);
        input.ReceiptLines[0] = input.ReceiptLines[0] with { OccurredAt = at };
        var work = await f.Owner.RegisterPhysicalReturnAsync(app, Guid.NewGuid(), input);
        var prepared = await f.Owner.PreparePhysicalReturnAsync(app, work.Work.WorkId, Guid.NewGuid(), PhysicalAction(work));
        var result = await f.Owner.CommitPhysicalReturnAsync(app, work.Work.WorkId, Guid.NewGuid(), PhysicalAction(prepared));
        return Guid.Parse(Assert.Single(Assert.Single(result.Results).PhysicalReceipts).MovementRef.Id);
    }

    // 仅模拟误记证据及独立批准，真实退货收货、纠正、数量和历史原件均在 PostgreSQL 中执行。
    private async Task<Guid> CorrectReceipt(Harness h, PhysicalReturnFixture f, Guid movement)
    {
        await EngineeringAction(h, "quality-return-inspection", "query");
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "quality-return-inspection", ScopeType = 5 });
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "wms-inbound-receipt", ScopeType = 5 });
        await CorrectionGrants(h);
        var app = f.Approval.Application.ApplicationId;
        var owner = FormalRmaAuthority(h);
        ReturnCorrectionOwnerV1 Service(ReturnCorrectionSimulationOptionsV1 options) =>
            new(h.Db, owner, QualityReturn(h, f, new()), f.Owner, new(Options.Create(options)),
                new(h.Db, new WmsSequenceService(h.Db), owner: owner), new(h.Db, NullLogger<StockQcService>.Instance, owner));
        var target = (await Service(new()).ContextAsync(app)).Targets.Single(t => t.Target.MovementIds.Contains(movement)).Target;
        var service = Service(CorrectionCases(h, target));
        var choice = (await service.ContextAsync(app)).Targets.Single(t => t.Target.Id == target.Id);
        var draft = await service.DraftAsync(app, Guid.NewGuid(), CorrectionInput(choice, "95", "100"));
        var posted = await AdvanceCorrection(service, app, draft.Value, "submit", "bind-approval", "prepare", "apply");
        return Assert.Single(posted.Result!.StockResult.Result!.RelatedMovementIds);
    }

    private static async Task<List<StockSourcePageV1>> EffectivePages(StockOperationsService reads, StockSourcePageV1 first)
    {
        var pages = new List<StockSourcePageV1> { first };
        while (pages[^1].NextCursor is { } cursor)
            pages.Add(await reads.ReadExactSourceCutAsync(first.Manifest.CutId, first.Manifest.AnchorPoolId,
                first.Manifest.NativeFrontier, cursor));
        Assert.Equal(first.Manifest.FactCount, pages.Sum(p => p.Facts.Length));
        Assert.True(StockSourcePageV1.HasAllPages(first.Manifest, pages));
        Assert.False(StockSourcePageV1.HasAllPages(first.Manifest, pages.SkipLast(1)));
        Assert.False(StockSourcePageV1.IsComplete(first.Manifest, pages));
        return pages;
    }

    [CurrentPermissionPostgresFact]
    public async Task StockEffectiveCut_STK_TC_064_late_receipt_correction_restates_95_without_rewriting_known_100()
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h, originalRoot: false, quantity: 110m);
        var nextMonth = new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.FromHours(8));
        var at = nextMonth.AddTicks(-1);
        var receipt = await ReceiveAt(f, "0", "100", at);
        var pool = await h.Db.Stocks.Where(s => s.LocationCd == "RMA-Q").Select(s => s.Id).SingleAsync();
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, new StockCutRestrictionFixture(Guid.NewGuid()));
        var known = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], null);
        var original = await reads.CaptureSourceCutAsync(known);
        Assert.Equal("100.00000000", original.Facts.Single(fact => fact.Pool != null).Pool!.BookPhysical);
        // 旧切点没有新增字段。按原合同编码的流水必须逐字节往返，否则历史页摘要会改变。
        var saved = original.Facts.Single(x => x.Movement?.MovementId == receipt).Movement!;
        var wire = StockPlanContractV1.Wire;
        var legacy = JsonSerializer.SerializeToUtf8Bytes(new
        {
            saved.MovementId, saved.Sequence, saved.OriginalId, saved.OriginalOwner, saved.Producer, saved.ExecutionKey,
            saved.WriteKind, saved.ResultDigest, saved.DimensionDigest, saved.LineKey, saved.Ordinal, saved.LegKind,
            saved.SignedQuantity, saved.UnitDigest, saved.TransactionAt, saved.UnitPrice, saved.RootRanges
        }, wire);
        Assert.Equal(legacy, JsonSerializer.SerializeToUtf8Bytes(JsonSerializer.Deserialize<StockSourceMovementV1>(legacy, wire), wire));
        Task<byte[]> OriginalBytes() => h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_stock_posting_v1.source_cuts
            WHERE tenant_id={h.Tenant} AND cut_id={known.CutId}
            """).SingleAsync();
        var bytes = await OriginalBytes();
        var correction = await CorrectReceipt(h, f, receipt);
        var later = await ReceiveAt(f, "100", "110", nextMonth);
        Assert.Equal(105m, await h.Db.Stocks.Where(s => s.Id == pool).Select(s => s.PhysicalQty).SingleAsync());

        var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], new("MOVE", new("RETURN", "1"), null, null),
            2, Evaluation: "EFFECTIVE_RESTATED", EffectiveAt: at);
        var restated = await reads.CaptureSourceCutAsync(request);
        var pages = await EffectivePages(reads, restated);
        var facts = pages.SelectMany(p => p.Facts).ToArray();
        var book = Assert.Single(facts, row => row.Pool != null).Pool!;
        Assert.Equal("95.00000000", book.BookPhysical);
        Assert.Equal("COMPLETE", book.BookCoverage);
        Assert.Null(book.BookAllocated);
        Assert.Null(book.Availability.FreeForNewClaim);
        Assert.Equal(later, Assert.Single(restated.Manifest.NativeFrontier).MovementId);
        var position = Assert.Single(facts, row => row.Slice != null).Slice!;
        Assert.Equal("95.00000000", position.Span.To);
        Assert.Equal("UNKNOWN", position.ControlCoverage);
        var legs = facts.Where(x => x.Movement != null).Select(x => x.Movement!).ToArray();
        Assert.Equal(4, legs.Length);
        Assert.DoesNotContain(legs, m => m.MovementId == later);
        var positive = Assert.Single(legs, m => m.MovementId == receipt);
        var inverse = Assert.Single(legs, m => m.MovementId == correction);
        Assert.Equal("-5.00000000", inverse.SignedQuantity);
        Assert.Equal(EffectiveField(positive, "legId"), EffectiveField(inverse, "reversesLegId"));
        Assert.Equal(at, DateTimeOffset.Parse(EffectiveField(inverse, "effectiveAt"), System.Globalization.CultureInfo.InvariantCulture));
        var opposite = Assert.Single(legs, m => m.LegId == inverse.OppositeLegId);
        Assert.Equal(positive.OppositeLegId, EffectiveField(opposite, "reversesLegId"));
        Assert.Equal(bytes, await OriginalBytes());
        Assert.Equal(original.Digest, (await reads.ReadExactSourceCutAsync(known.CutId, pool, original.Manifest.NativeFrontier)).Digest);
        Assert.Equal(restated.Digest, (await reads.CaptureSourceCutAsync(request)).Digest);
    }

    private static string EffectiveField(StockSourceMovementV1 leg, string field) =>
        JsonSerializer.SerializeToElement(leg, StockPlanContractV1.Wire).GetProperty(field).GetString()!;

    [CurrentPermissionPostgresFact]
    public async Task StockEffectiveCut_counterlegs_stay_stable_on_paging_retry_replay_and_commit_recovery()
    {
        var fault = new CommitFault();
        await using var h = await Seed(fault);
        var f = await PhysicalReturnSetup(h, originalRoot: false);
        await EngineeringAction(h, "wms-stock", "edit");
        if (!await h.Db.Database.SqlQueryRaw<bool>(
            """SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment) AS "Value" """).SingleAsync())
            await RegisterScope(h);
        var warehouse = await h.Db.Warehouses.SingleAsync(w => w.WarehouseCd == "W01");
        var location = await h.Db.Locations.SingleAsync(l => l.WarehouseCd == "W01" && l.LocationCd == "RMA-Q");
        var product = await h.Db.OutboundOrderDetails.Where(d => d.Id == Guid.Parse(f.Case.ShipmentLineId))
            .Select(d => d.ProductCd).SingleAsync();
        var owner = FormalRmaAuthority(h);
        var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: owner);
        var source = new SimulatedQuantitySource { AbortOnce = "40001" };
        var dimensions = f.Case.Dimensions;
        var unit = dimensions.BaseUomRef;
        var here = new ReturnStockPlaceV1("LOCATION", warehouse.Id, location.Id);
        var sandbox = Guid.NewGuid();
        var at = new DateTimeOffset(2025, 4, 30, 23, 59, 59, TimeSpan.Zero);
        FulfilmentRefV1 Ref(string name) => new(source.Producer, name, "1", RmaFormalStoreV1.Digest(name));
        var transit = new { kind = "TRANSIT", transitAccountRef = Ref("transit") };
        ReturnStockPoolVersionV1[] expected = [];
        await using var observer = h with { Db = server.Context(new TenantContext { CurrentTenantId = h.Tenant }) };
        (StockCommittedCutV1? Cut, StockCommittedCutV1.PoolRow[] Rows) frozen = default;
        StockSourcePageV1? pending = null;
        var provider = new StockCutRestrictionFixture(Guid.NewGuid());
        var reads = new StockOperationsService(h.Db, owner, null, provider);
        StockSourceCutRequestV1 Restate(Guid poolId) => new(Guid.NewGuid(), [poolId],
            new("MOVE", new("RETURN", "1"), null, null), Evaluation: "EFFECTIVE_RESTATED", EffectiveAt: at);
        async Task<ReturnStockResultV1> Post(string kind, object? sourcePlace, object destination, params ReturnStockSpanV1[] spans)
        {
            var id = Guid.NewGuid();
            var clientLineKey = id.ToString("D");
            var wire = new ReturnStockWireSourceV1(source.Producer, "APPROVED", clientLineKey, "1", clientLineKey, "1");
            var authority = Ref(clientLineKey);
            var allowance = Ref(clientLineKey + "/allowance");
            var use = new ReturnStockUseV1(StockPostingManifestV1.Action(kind), dimensions.OriginPurposeRef, null, null);
            var sourceUse = new ReturnStockSourceUseV1(wire, allowance, unit, null);
            var inputQuantity = kind == "RECEIPT" ? "4" : "1";
            object line = kind switch
            {
                "RECEIPT" => new { clientLineKey, dimensions, destination, inputQuantity, sourceUse,
                    qualityBasis = new ReturnStockQualityV1("EXPLICIT_SKIP", Ref("qa")) },
                "SHIP" or "CONSUME" => new { clientLineKey, spans, sourcePlace, destination, inputQuantity, sourceUse,
                    reservationMode = "AUTHORIZED_FREE", claimSpends = Array.Empty<object>(), freeIssueAuthority = Ref("free") },
                _ => new { clientLineKey, spans, sourcePlace, destination, inputQuantity, sourceUse, retainedClaimIds = Array.Empty<Guid>() }
            };
            var part = new ReturnStockPartV1(clientLineKey, wire, new(source.Producer, clientLineKey, kind),
                inputQuantity, unit, inputQuantity, unit, allowance, StockPostingBusinessV1.Line(line));
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", wire, kind, use.Action, at,
                [part], authority, new("SIMULATED-SITE", Ref("site"), Ref("site").Digest));
            var input = new ReturnStockPlanRequestV1(wire, Ref("manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
                at, use, expected, JsonSerializer.SerializeToElement(new { kind, lines = new[] { line } }, RmaJson), "已批准的模拟数量计划");
            var plan = new ReturnStockPlanRefV1(id, "1", RmaFormalStoreV1.Digest(input));
            source.Plans.Add(id, new(new(h.Tenant, h.User, ScopeEnvironment, "DEMO", null!, sandbox), plan,
                new(source.Producer, clientLineKey), manifest, input, authority,
                [new(clientLineKey, dimensions, product, dimensions.Lot.LotCode ?? "", null, allowance, unit, inputQuantity, use,
                    Ref("purpose"), Ref("qa"), "RELEASED", Ref("free"), null, [],
                    [new(warehouse.Id, location.Id, dimensions.SiteId, Ref("site"))])], new Dictionary<FulfilmentRefV1, StockPostingConversionV1>()));
            var posted = await owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
                async (access, ct) =>
                {
                    var result = await stock.PostSourceWithinOwnerAsync(access, source, plan, id, ct);
                    if (kind == "TRANSIT_RECEIVE")
                    {
                        var poolId = Assert.Single(expected).PoolId;
                        pending = await reads.CaptureStockSourceWithinOwnerAsync(access, Restate(poolId), ct);
                        frozen = await StockCommittedCutV1.CapturePools(observer.Db, observer.Db.Stocks, [poolId], ct, includeHistory: true);
                    }
                    return result;
                }, default);
            expected = posted.Result!.PoolVersions;
            return posted.Result;
        }
        var arrival = await Post("RECEIPT", null, here);
        Assert.Equal(2, source.Decisions);
        var root = Assert.Single(arrival.Roots).RootId;
        await Post("TRANSIT_DISPATCH", here, transit, new ReturnStockSpanV1(root, "0", "1"));
        at = at.AddSeconds(1);
        await Post("TRANSIT_RECEIVE", transit, here, new ReturnStockSpanV1(root, "0", "1"));
        await Post("SHIP", here, new { kind = "EXTERNAL", custodyReceiptRef = Ref("external") }, new ReturnStockSpanV1(root, "1", "2"));
        await Post("CONSUME", here, new { kind = "CONSUMED", consumptionRef = Ref("consumed") }, new ReturnStockSpanV1(root, "2", "3"));
        var pool = Assert.Single(expected).PoolId;
        var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], null, 1);
        fault.Armed = true;
        var first = await reads.CaptureSourceCutAsync(request);
        Assert.False(fault.Armed);
        var pages = await EffectivePages(reads, first);
        var legs = pages.SelectMany(p => p.Facts).Where(x => x.Movement != null).Select(x => x.Movement!).ToArray();
        Assert.Equal(10, legs.Length);
        Assert.Equal(10, legs.Select(m => EffectiveField(m, "legId")).Distinct().Count());
        Assert.All(legs, leg => Assert.Equal("COMPLETE", leg.EffectiveCoverage));
        Assert.Equal(["CONSUMED", "EXTERNAL", "SOURCE", "TRANSIT", "TRANSIT"],
            legs.Where(l => l.LegKind != "LOCATION").Select(l => l.LegKind!).Order().ToArray());
        foreach (var group in legs.GroupBy(l => l.OriginalId))
        {
            var locationLeg = Assert.Single(group, l => l.LegKind == "LOCATION");
            var counter = Assert.Single(group, l => l.LegKind != "LOCATION");
            Assert.Equal(locationLeg.RootRanges, counter.RootRanges);
            Assert.Equal(0m, group.Sum(l => StockRmaPostingV1.Number(l.SignedQuantity!)));
            Assert.Null(counter.UnitPrice);
            Assert.Null(counter.MovementId);
            Assert.Null(counter.Sequence);
            Assert.Equal(EffectiveField(counter, "legId"), locationLeg.OppositeLegId);
            Assert.Equal(EffectiveField(locationLeg, "legId"), counter.OppositeLegId);
            Assert.NotNull(counter.AccountDigest);
        }
        var replay = await EffectivePages(reads, await reads.CaptureSourceCutAsync(request));
        Assert.Equal(pages.Select(p => p.Digest), replay.Select(p => p.Digest));
        var successor = await EffectivePages(reads, await reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid() }));
        Assert.Equal(legs.Select(m => EffectiveField(m, "legId")),
            successor.SelectMany(p => p.Facts).Where(x => x.Movement != null).Select(x => EffectiveField(x.Movement!, "legId")));
        var past = await reads.CaptureSourceCutAsync(new(Guid.NewGuid(), [pool], new("MOVE", new("RETURN", "1"), null, null),
            Evaluation: "EFFECTIVE_RESTATED", EffectiveAt: at.AddTicks(-1)));
        Assert.Equal("3.00000000", past.Facts.Single(x => x.Pool != null).Pool!.BookPhysical);
        Assert.Equal("1.00000000", Assert.Single(past.Facts, x => x.Slice != null).Slice!.Span.From);
        Assert.Equal(4, past.Facts.Count(x => x.Movement != null));
        // 本事务在途的接收，以及另一连接在提交前取得的快照，都只看到已发出的数量。
        Assert.Equal("3.00000000", pending!.Facts.Single(x => x.Pool != null).Pool!.BookPhysical);
        var old = await FormalRmaAuthority(observer).ExecuteAsync(OperationsOwnerV1.Stock, "query", false, (access, ct) =>
            StockSourceFactsV1.Read(observer.Db, access, frozen.Cut!, frozen.Rows!, Restate(pool), provider, false, ct));
        Assert.Equal("3.00000000", old.Facts.Single(x => x.Pool != null).Pool!.BookPhysical);
        Assert.Equal(pending.Manifest.NativeFrontier, old.Frontier);
        Assert.Equal(4, old.Facts.Count(x => x.Movement != null));

        // 模拟发出后旧库位仍重复登记该区间。只在隔离库追加矛盾证据，不改原流水和捕获。
        Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.root_legs
            SELECT r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key,r.ordinal,r.root_id,0.25,0.75,r.account_digest
            FROM cp6_stock_posting_v1.root_legs r
            JOIN cp6_stock_posting_v1.legs l USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
            WHERE r.tenant_id={h.Tenant} AND l.movement_id={arrival.MovementId}
            """));
        var duplicate = await reads.CaptureSourceCutAsync(Restate(pool) with { EffectiveAt = at.AddTicks(-1) });
        var unknown = Assert.Single(duplicate.Facts).Pool!;
        Assert.Equal("UNKNOWN", unknown.BookCoverage);
        Assert.Null(unknown.BookPhysical);
        Assert.Equal(past.Digest, (await reads.ReadSourceCutAsync(past.Manifest.CutId, pool)).Digest);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockEffectiveCut_legacy_without_business_evidence_is_unknown_and_revocation_hides_vector_conflicts()
    {
        await using var h = await Seed();
        await PhysicalReturnSetup(h, originalRoot: false);
        var pool = await AddCompatibilityPool(h.Db, "LEGACY-CUT");
        var provider = new StockCutRestrictionFixture(Guid.NewGuid());
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, provider);
        var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], new("MOVE", new("RETURN", "1"), null, null),
            Evaluation: "EFFECTIVE_RESTATED", EffectiveAt: DateTimeOffset.UnixEpoch);
        var page = await reads.CaptureSourceCutAsync(request);
        Assert.Equal("UNKNOWN", page.Manifest.Coverage);
        var book = Assert.Single(page.Facts).Pool!;
        Assert.Equal("UNKNOWN", book.BookCoverage);
        Assert.Null(book.BookPhysical);
        Assert.Null(book.BookAllocated);
        Assert.Null(Assert.Single(page.Manifest.NativeFrontier).MovementId);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ReadSourceCutAsync(Guid.NewGuid(), pool));
        provider.RevokedUse = request.RequestedUse;
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reads.ReadExactSourceCutAsync(request.CutId, pool, []));
        Assert.Equal(404, denied.Status);
        Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(denied));
    }

    [CurrentPermissionPostgresFact]
    public async Task StockEffectiveCut_disposition_move_and_its_inverse_preserve_both_pool_frontiers_without_duplicating_ranges()
    {
        await using var h = await Seed();
        var fixture = await DispositionSetup(h, originalRoot: false);
        await CorrectionGrants(h);
        var app = fixture.Application;
        var service = Disposition(h, fixture, "REPAIR");
        var work = (await service.PrepareAsync(app, Guid.NewGuid(),
            DispositionInput(await service.ContextAsync(app), "0.2", "0.4"))).Value;
        var posted = (await service.CommitAsync(app, work.Preparation.WorkId, Guid.NewGuid(), DispositionAction(work))).Value;
        var target = (await Correction(h, fixture, new()).ContextAsync(app)).Targets
            .Single(c => c.Target.Id == work.Preparation.WorkId).Target;
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, new StockCutRestrictionFixture(Guid.NewGuid()));
        var pools = new[] { target.SourcePool.PoolId, target.DestinationPool!.PoolId };
        var request = new StockSourceCutRequestV1(Guid.NewGuid(), pools, new("MOVE", new("RETURN", "1"), null, null),
            Evaluation: "EFFECTIVE_RESTATED", EffectiveAt: work.Preparation.Stock.Manifest.OccurredAt);
        var before = await reads.CaptureSourceCutAsync(request);
        var correction = Correction(h, fixture, CorrectionCases(h, target));
        var choice = (await correction.ContextAsync(app)).Targets.Single(c => c.Target.Id == target.Id);
        var draft = await correction.DraftAsync(app, Guid.NewGuid(), CorrectionInput(choice, "0.2", "0.4"));
        var reversed = await AdvanceCorrection(correction, app, draft.Value, "submit", "bind-approval", "prepare", "apply");
        var after = await reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid(), PreviousCutId = request.CutId });
        Assert.Equal("0.80000000", before.Facts.Single(x => x.PoolId == pools[0] && x.Pool != null).Pool!.BookPhysical);
        Assert.Equal("0.20000000", before.Facts.Single(x => x.PoolId == pools[1] && x.Pool != null).Pool!.BookPhysical);
        Assert.Equal("1.00000000", after.Facts.Single(x => x.PoolId == pools[0] && x.Pool != null).Pool!.BookPhysical);
        Assert.Equal("0.00000000", after.Facts.Single(x => x.PoolId == pools[1] && x.Pool != null).Pool!.BookPhysical);
        Assert.Equal(pools[0], Assert.Single(after.Facts, x => x.Slice != null).PoolId);
        Assert.Equal(posted.Result!.StockResult.Result!.RelatedMovementIds.Order(),
            before.Manifest.NativeFrontier.Select(p => p.MovementId!.Value).Order());
        Assert.Equal(reversed.Result!.StockResult.Result!.RelatedMovementIds.Order(),
            after.Manifest.NativeFrontier.Select(p => p.MovementId!.Value).Order());
        var moves = after.Facts.Where(x => x.Movement?.LegKind == "LOCATION" && x.Movement.OriginalOwner != "WMS-IN-01").ToArray();
        Assert.Equal(4, moves.Length);
        foreach (var pool in pools)
        {
            var original = moves.Single(x => x.PoolId == pool && x.Movement!.OriginalId == target.Id).Movement!;
            var inverse = moves.Single(x => x.PoolId == pool && x.Movement!.OriginalId == reversed.Candidate.Id).Movement!;
            Assert.Equal(EffectiveField(original, "legId"), EffectiveField(inverse, "reversesLegId"));
        }
        Assert.Equal(before.Digest, (await reads.ReadExactSourceCutAsync(request.CutId, before.Manifest.AnchorPoolId,
            before.Manifest.NativeFrontier)).Digest);
        var mixed = new[] { before.Manifest.NativeFrontier[0], after.Manifest.NativeFrontier[1] };
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reads.ReadExactSourceCutAsync(after.Manifest.CutId, after.Manifest.AnchorPoolId, mixed));
        Assert.Equal((409, "INCONSISTENT_CUT"), (rejected.Status, rejected.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task StockEffectiveCut_RW1_adjacent_claim_spends_and_whole_reversal_restate_identically_after_migration()
    {
        // 在独立旧库临时安装同一版数量证据表供正式写端生成对照，不改迁移历史。
        var database = await server.CreateIsolatedDatabaseAsync("20261213140000_OaConnectorFailureRecoveryV1");
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var migration = new CP6.Persistence.PostgreSql.Migrations.Core.StockLineEffectsV1();
        var sql = Assert.IsType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>(Assert.Single(migration.UpOperations));
        await using (var install = new Npgsql.NpgsqlCommand(sql.Sql, connection))
            await install.ExecuteNonQueryAsync();
        await using var h = await SeedForDatabase(database);
        var f = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        await EngineeringAction(h, "wms-stock", "edit");
        if (!await h.Db.Database.SqlQueryRaw<bool>(
            """SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment) AS "Value" """).SingleAsync())
            await RegisterScope(h);
        var owner = FormalRmaAuthority(h);
        var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: owner);
        var source = new SimulatedQuantitySource();
        var sandbox = Guid.NewGuid();
        var dimensions = f.Case.Dimensions;
        var unit = dimensions.BaseUomRef;
        var product = await h.Db.OutboundOrderDetails.Where(d => d.Id == Guid.Parse(f.Case.ShipmentLineId))
            .Select(d => d.ProductCd).SingleAsync();
        var warehouse = await h.Db.Warehouses.Where(w => w.WarehouseCd == "W01").Select(w => w.Id).SingleAsync();
        var location = await h.Db.Locations.Where(l => l.WarehouseCd == "W01" && l.LocationCd == "RMA-Q")
            .Select(l => l.Id).SingleAsync();
        var here = new ReturnStockPlaceV1("LOCATION", warehouse, location);
        var at = new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.FromHours(8)).AddTicks(-1);
        FulfilmentRefV1 Proof(string name) => new(source.Producer, name, "1", RmaFormalStoreV1.Digest(name));
        async Task<(ReturnStockPlanRefV1 Plan, ReturnStockResponseV1 Posted)> Post(StockControlReceiptV1? grant = null)
        {
            var id = Guid.NewGuid();
            var key = id.ToString("D");
            var kind = grant == null ? "RECEIPT" : "CONSUME";
            var amount = grant == null ? "100" : "20";
            var wire = new ReturnStockWireSourceV1(source.Producer, "APPROVED", key, "1", key, "1");
            var authority = Proof(key);
            var allowance = Proof(key + "/allowance");
            var use = new ReturnStockUseV1(StockPostingManifestV1.Action(kind), dimensions.OriginPurposeRef, null, null);
            var sourceUse = new ReturnStockSourceUseV1(wire, allowance, unit, null);
            StockPostingClaimV1[] claims = [];
            object line;
            if (grant == null)
                line = new { clientLineKey = key, dimensions, destination = here, inputQuantity = amount, sourceUse,
                    qualityBasis = new ReturnStockQualityV1("EXPLICIT_SKIP", Proof("qa")) };
            else
            {
                var binding = Assert.Single(grant.Changes);
                var grantRoot = binding.Span.RootId;
                ReturnStockSpanV1[] spans = [new(grantRoot, "0", "10"), new(grantRoot, "10", "20")];
                claims = [new(grant.Subject, binding.Control.Binding, "1", spans, "RESERVED")];
                line = new { clientLineKey = key, spans, sourcePlace = here, inputQuantity = amount, sourceUse,
                    destination = new { kind = "CONSUMED", consumptionRef = Proof("consume") },
                    reservationMode = "CONSUME_OWN_CLAIM", freeIssueAuthority = (FulfilmentRefV1?)null,
                    claimSpends = new[] { new { claimId = grant.Subject, bindingId = binding.Control.Binding,
                        expectedClaimRevision = "1", spans } } };
            }
            var part = new ReturnStockPartV1(key, wire, new(source.Producer, key, kind), amount, unit, amount, unit,
                allowance, StockPostingBusinessV1.Line(line));
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", wire, kind, use.Action,
                grant == null ? at.AddDays(-1) : at, [part], authority, new("SIMULATED-SITE", Proof("site"), Proof("site").Digest));
            var input = new ReturnStockPlanRequestV1(wire, Proof("manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
                manifest.OccurredAt, use, grant?.Pools ?? [], JsonSerializer.SerializeToElement(new { kind, lines = new[] { line } }, RmaJson),
                "已批准的相邻段库存过账");
            var plan = new ReturnStockPlanRefV1(id, "1", RmaFormalStoreV1.Digest(input));
            source.Plans.Add(id, new(new(h.Tenant, h.User, ScopeEnvironment, "DEMO", null!, sandbox), plan,
                new(source.Producer, key), manifest, input, authority,
                [new(key, dimensions, product, dimensions.Lot.LotCode ?? "", null, allowance, unit, amount, use,
                    Proof("purpose"), Proof("qa"), "RELEASED", null, null, claims,
                    [new(warehouse, location, dimensions.SiteId, Proof("site"))])], new Dictionary<FulfilmentRefV1, StockPostingConversionV1>()));
            var result = await owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
                (access, ct) => stock.PostSourceWithinOwnerAsync(access, source, plan, id, ct), default);
            return (plan, result);
        }

        var arrival = await Post();
        var root = Assert.Single(arrival.Posted.Result!.Roots).RootId;
        var grant = await ReservePostedRange(h, dimensions, "0", "20", postedRoot: root);
        var pool = Assert.Single(grant.Pools).PoolId;
        var issue = await Post(grant);
        var issued = Assert.Single(issue.Posted.Result!.RelatedMovementIds);
        var reads = new StockOperationsService(h.Db, owner, null, new StockCutRestrictionFixture(root));
        Task<StockSourcePageV1> Capture() => reads.CaptureSourceCutAsync(new(Guid.NewGuid(), [pool],
            new("CONSUME", new("RETURN", "1"), null, null), Evaluation: "EFFECTIVE_RESTATED", EffectiveAt: at));
        var before = await Capture();
        Assert.Equal("80.00000000", before.Facts.Single(x => x.Pool != null).Pool!.BookPhysical);
        var locator = new StockSourceCanonicalV1(source.Producer, "相邻耗用整段纠正");
        var command = Guid.NewGuid();
        source.ClaimCorrection = new(locator, command, issue.Plan, issue.Posted.OperationId, issued, grant.Subject,
            Assert.Single(grant.Changes).Control.Binding, 2, Assert.Single(issue.Posted.Result.PoolVersions),
            new(root, "0", "20"), Proof("已审批纠正"), Proof("恢复原预留"), Proof("来源执行已闭合"));
        var restored = await owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
            (access, ct) => stock.ApplyClaimCorrectionWithinOwnerAsync(access, source, locator, command, ct), default);
        var reversed = Assert.Single(restored.Result!.RelatedMovementIds);
        var live = await Capture();
        Assert.Equal("100.00000000", live.Facts.Single(x => x.Pool != null).Pool!.BookPhysical);
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.claim_spends
            WHERE tenant_id={h.Tenant} AND terminal_id={issue.Posted.OperationId}
            """).SingleAsync());
        var originals = await StockEffectiveCutMigrationPostgreSqlTests.Fingerprint(connection, h.Tenant);
        // 保留新写结果，移走对照表后由 EF 对相同的旧原件前滚两次。
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE SCHEMA stock_effects_comparison;
            ALTER TABLE cp6_stock_posting_v1.line_effects SET SCHEMA stock_effects_comparison
            """);
        await h.Db.Database.MigrateAsync();
        await h.Db.Database.MigrateAsync();
        Assert.Equal(originals, await StockEffectiveCutMigrationPostgreSqlTests.Fingerprint(connection, h.Tenant));
        var rebuilt = await Capture();
        Assert.Equal("100.00000000", rebuilt.Facts.Single(x => x.Pool != null).Pool!.BookPhysical);
        Assert.Equal(live.Manifest.NativeFrontier, rebuilt.Manifest.NativeFrontier);
        Assert.Equal(live.Manifest.ContentDigest, rebuilt.Manifest.ContentDigest);
        var original = rebuilt.Facts.Single(fact => fact.Movement?.MovementId == issued).Movement!;
        var inverse = rebuilt.Facts.Single(fact => fact.Movement?.MovementId == reversed).Movement!;
        Assert.Equal(2, original.RootRanges.Length);
        Assert.Single(inverse.RootRanges);
        Assert.Equal(at, inverse.EffectiveAt);
        Assert.NotNull(original.LegId);
        Assert.Equal(original.LegId, inverse.ReversesLegId);
        Assert.Equal(live.Facts.Single(fact => fact.Movement?.MovementId == issued).Movement!.LegId, original.LegId);
        Assert.Equal(before.Digest, (await reads.ReadSourceCutAsync(before.Manifest.CutId, pool)).Digest);
    }
}
