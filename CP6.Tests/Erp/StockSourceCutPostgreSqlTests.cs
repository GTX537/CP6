using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task StockSourceCut_history_pages_replay_native_facts_and_reject_substituted_pages()
    {
        await using var h = await Seed();
        var scenario = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        var work = await PreparePhysical(scenario, "0", "100");
        await scenario.Owner.CommitPhysicalReturnAsync(scenario.Approval.Application.ApplicationId,
            work.Work.WorkId, Guid.NewGuid(), PhysicalAction(work));
        var claim = await ReservePostedRange(h, scenario.Case.Dimensions, "0", "30");
        var pool = Assert.Single(claim.Pools).PoolId;
        var root = Assert.Single(claim.Changes).Span.RootId;
        var provider = new StockCutRestrictionFixture(root);
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, provider);
        var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool],
            new("RESERVE", new("PRODUCTION", "1"), null, null), 2);
        var first = await reads.CaptureSourceCutAsync(request);
        Assert.Equal("PARTIAL", first.Status);
        Assert.Equal("COMPLETE", first.Manifest.Coverage);
        var pages = new List<StockSourcePageV1> { first };
        while (pages[^1].NextCursor is { } next)
            pages.Add(await reads.ReadSourceCutAsync(request.CutId, pool, next));

        Assert.True(StockSourcePageV1.IsComplete(first.Manifest, pages));
        Assert.False(StockSourcePageV1.IsComplete(first.Manifest, pages.SkipLast(1)));
        Assert.False(StockSourcePageV1.IsComplete(first.Manifest, [pages[^1], .. pages.SkipLast(1)]));
        Assert.Contains(pages.SelectMany(page => page.Facts), fact => fact.Root?.RootId == root);
        Assert.Contains(pages.SelectMany(page => page.Facts), fact => fact.Slice?.Controls.Any(c => c.SubjectId == claim.Subject) == true);
        Assert.Equal("55.00000000", pages.SelectMany(page => page.Facts).Single(fact => fact.Pool is not null).Pool!.Availability.FreeForNewClaim);

        provider.Sequence = 2;
        var successor = await reads.CaptureSourceCutAsync(request with
        {
            CutId = Guid.NewGuid(),
            PreviousCutId = request.CutId
        });
        Assert.Equal(request.CutId, successor.Manifest.PreviousCutId);
        Assert.NotEqual(first.Manifest.ContentDigest, successor.Manifest.ContentDigest);
        Assert.False(StockSourcePageV1.IsComplete(first.Manifest, [successor, .. pages.Skip(1)]));
        Assert.Equal(first.Digest, (await reads.ReadSourceCutAsync(request.CutId, pool)).Digest);
        Assert.Equal(first.Digest, (await reads.CaptureSourceCutAsync(request)).Digest);
        Assert.Equal(first.Digest, (await reads.ReadExactSourceCutAsync(request.CutId, pool, first.Manifest.NativeFrontier)).Digest);
        var wrongVector = first.Manifest.NativeFrontier.Select(p => p with { Sequence = "0" }).ToArray();
        var inconsistent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reads.ReadExactSourceCutAsync(request.CutId, pool, wrongVector));
        Assert.Equal((409, "INCONSISTENT_CUT"), (inconsistent.Status, inconsistent.Message));
        var wrongCut = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reads.ReadSourceCutAsync(successor.Manifest.CutId, pool, first.NextCursor));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reads.ReadSourceCutAsync(request.CutId, pool, Guid.NewGuid()));
        provider.Disclose = false;
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reads.ReadSourceCutAsync(request.CutId, pool, first.NextCursor));
        var hiddenConflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reads.ReadExactSourceCutAsync(request.CutId, pool, wrongVector));
        Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(wrongCut));
        Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(hidden));
        Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(hiddenConflict));
        provider.Disclose = true;
        var anotherTenant = await Seed();
        await using (anotherTenant)
        {
            var outside = new StockOperationsService(anotherTenant.Db, FormalRmaAuthority(anotherTenant), null, provider);
            var foreign = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                outside.ReadSourceCutAsync(request.CutId, pool));
            Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(foreign));
        }
        await RevokePhysicalGrant(h, "wms-stock", "query");
        var revoked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ExportSourceCutAsync(request.CutId, pool));
        Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(revoked));
    }

    [CurrentPermissionPostgresFact]
    public async Task StockSourceCut_same_transaction_excludes_pending_claim_and_historical_cut_keeps_its_amounts()
    {
        await using var h = await Seed();
        var scenario = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        var work = await PreparePhysical(scenario, "0", "100");
        await scenario.Owner.CommitPhysicalReturnAsync(scenario.Approval.Application.ApplicationId, work.Work.WorkId,
            Guid.NewGuid(), PhysicalAction(work));
        var claim = await ReservePostedRange(h, scenario.Case.Dimensions, "0", "30");
        var pool = Assert.Single(claim.Pools).PoolId;
        var root = Assert.Single(claim.Changes).Span.RootId;
        var provider = new StockCutRestrictionFixture(root);
        var owner = FormalRmaAuthority(h);
        var reads = new StockOperationsService(h.Db, owner, null, provider);
        var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: owner);
        var release = SimulatePoolControl(claim, scenario.Case.Dimensions, "CLAIM_RELEASE", new(root, "0", "10"), "10");
        var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], new("RESERVE", new("PRODUCTION", "1"), null, null));
        var before = await reads.CaptureSourceCutAsync(request);
        var during = await owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (access, ct) =>
        {
            await stock.ApplySourceActionWithinOwnerAsync(access, release.Source, release.Locator, release.Request, release.Command, ct);
            return await reads.CaptureStockSourceWithinOwnerAsync(access, request with { CutId = Guid.NewGuid() }, ct);
        });
        Assert.Equal(before.Manifest.ContentDigest, during.Manifest.ContentDigest);
        var after = await reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid() });
        Assert.NotEqual(before.Manifest.ContentDigest, after.Manifest.ContentDigest);
        Assert.Equal("20.00000000", Assert.Single(after.Facts, f => f.Pool is not null).Pool!.Availability.OpenBacked);
        var replay = await reads.ReadSourceCutAsync(during.Manifest.CutId, pool);
        Assert.Equal("30.00000000", Assert.Single(replay.Facts, f => f.Pool is not null).Pool!.Availability.OpenBacked);
        Assert.Equal(during.Digest, replay.Digest);

        var rolledBack = request with { CutId = Guid.NewGuid() };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ExecuteAsync<StockSourcePageV1>(
            OperationsOwnerV1.Stock, "query", false, async (access, ct) =>
            {
                await reads.CaptureStockSourceWithinOwnerAsync(access, rolledBack, ct);
                throw new OrderPriceCorrectionException("SIMULATED_OUTER_ROLLBACK", 409);
            }));
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ReadSourceCutAsync(rolledBack.CutId, pool));
        Assert.Equal(404, absent.Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockSourceCut_unproven_requested_use_and_future_never_produce_zero_or_consume_stock()
    {
        await using var h = await Seed();
        var scenario = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        var work = await PreparePhysical(scenario, "0", "100");
        await scenario.Owner.CommitPhysicalReturnAsync(scenario.Approval.Application.ApplicationId, work.Work.WorkId,
            Guid.NewGuid(), PhysicalAction(work));
        var claim = await ReservePostedRange(h, scenario.Case.Dimensions, "0", "30");
        var pool = Assert.Single(claim.Pools).PoolId;
        var root = Assert.Single(claim.Changes).Span.RootId;
        var provider = new StockCutRestrictionFixture(root) { Complete = false };
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, provider);
        var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], new("CONSUME", new("PRODUCTION", "1"),
            new("SIMULATED-MAT", "订单", "1", new string('b', 64)), null));
        var movementCount = await h.Db.StockTransactions.CountAsync();
        var unknown = await reads.CaptureSourceCutAsync(request);
        Assert.Equal(request.RequestedUse, provider.LastRequest);
        Assert.Equal("UNKNOWN", unknown.Manifest.Coverage);
        Assert.Null(Assert.Single(unknown.Facts, f => f.Pool is not null).Pool!.Availability.FreeForNewClaim);
        Assert.False(StockSourcePageV1.IsComplete(unknown.Manifest, [unknown]));
        provider.Complete = true;
        var planned = await reads.CaptureSourceCutAsync(request with
        {
            CutId = Guid.NewGuid(), Evaluation = "PLANNED", EffectiveAt = DateTimeOffset.UtcNow.AddDays(1)
        });
        Assert.Equal("UNKNOWN", planned.Manifest.Coverage);
        Assert.Null(Assert.Single(planned.Facts, f => f.Pool is not null).Pool!.Availability.FreeForNewClaim);
        Assert.Equal(movementCount, await h.Db.StockTransactions.CountAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task StockSourceCut_confirmed_abort_retries_same_key_and_commit_ack_loss_reads_original()
    {
        var hook = new CommandHook();
        var commit = new CommitFault();
        await using var h = await Seed(hook, commit);
        var scenario = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        var work = await PreparePhysical(scenario, "0", "100");
        await scenario.Owner.CommitPhysicalReturnAsync(scenario.Approval.Application.ApplicationId, work.Work.WorkId,
            Guid.NewGuid(), PhysicalAction(work));
        var claim = await ReservePostedRange(h, scenario.Case.Dimensions, "0", "30");
        var pool = Assert.Single(claim.Pools).PoolId;
        var root = Assert.Single(claim.Changes).Span.RootId;
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, new StockCutRestrictionFixture(root));

        foreach (var state in new[] { "40001", "40P01" })
        {
            var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], new("RESERVE", new("PRODUCTION", "1"), null, null));
            var attempts = 0;
            hook.Before = async query =>
            {
                if (!query.CommandText.Contains("WITH field_subject", StringComparison.Ordinal)) return;
                await using var fault = query.Connection!.CreateCommand();
                fault.Transaction = query.Transaction;
                fault.CommandText = "SELECT EXISTS (SELECT FROM cp6_stock_posting_v1.source_cuts WHERE cut_id=@cut)";
                var key = fault.CreateParameter();
                key.ParameterName = "cut";
                key.Value = request.CutId;
                fault.Parameters.Add(key);
                if (!Equals(await fault.ExecuteScalarAsync(), true) || ++attempts != 1) return;
                fault.CommandText = state == "40001" ? "DO $$ BEGIN RAISE EXCEPTION '模拟事务重试' USING ERRCODE='40001'; END $$"
                    : "DO $$ BEGIN RAISE EXCEPTION '模拟事务重试' USING ERRCODE='40P01'; END $$";
                await fault.ExecuteNonQueryAsync();
            };
            var captured = await reads.CaptureSourceCutAsync(request);
            Assert.Equal(request.CutId, captured.Manifest.CutId);
            Assert.Equal(2, attempts);
            Assert.Equal(captured.Digest, (await reads.ReadSourceCutAsync(request.CutId, pool)).Digest);
        }
        hook.Before = null;
        var original = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], new("RESERVE", new("PRODUCTION", "1"), null, null));
        commit.Armed = true;
        var result = await reads.CaptureSourceCutAsync(original);
        Assert.False(commit.Armed);
        Assert.Equal(original.CutId, result.Manifest.CutId);
        Assert.Equal(result.Digest, (await reads.ReadSourceCutAsync(original.CutId, pool)).Digest);
        Assert.Equal(result.Digest, (await reads.CaptureSourceCutAsync(original)).Digest);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockSourceCut_price_mask_precedes_manifest_and_export_rechecks_current_disclosure()
    {
        await using var h = await Seed();
        var scenario = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        var work = await PreparePhysical(scenario, "0", "100");
        await scenario.Owner.CommitPhysicalReturnAsync(scenario.Approval.Application.ApplicationId, work.Work.WorkId,
            Guid.NewGuid(), PhysicalAction(work));
        var claim = await ReservePostedRange(h, scenario.Case.Dimensions, "0", "30");
        var pool = Assert.Single(claim.Pools).PoolId;
        var root = Assert.Single(claim.Changes).Span.RootId;
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, new StockCutRestrictionFixture(root));
        var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], new("RESERVE", new("PRODUCTION", "1"), null, null));
        var grants = h.Db.Sys_RoleFieldPerms.Where(p => p.RoleId == 72 && p.ResourceKey == OperationsOwnerV1.Stock &&
            p.FieldName == "UnitPrice");
        await grants.ExecuteDeleteAsync();
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = OperationsOwnerV1.Stock, FieldName = "UnitPrice", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var withoutPrice = await reads.CaptureSourceCutAsync(request);
        var maskedMovements = withoutPrice.Facts.Where(f => f.Movement is not null).ToArray();
        Assert.NotEmpty(maskedMovements);
        Assert.All(maskedMovements, f => Assert.Null(f.Movement!.UnitPrice));

        // 模拟原库存流水中存在非零敏感值，验证无权方输出与摘要都不会反映它。
        Assert.True(await h.Db.StockTransactions.Where(t => t.WarehouseCd == "W01" && t.LocationCd == "RMA-Q")
            .ExecuteUpdateAsync(t => t.SetProperty(x => x.UnitPrice, 123.4567m)) > 0);
        var stillMasked = await reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid() });
        Assert.All(stillMasked.Facts.Where(f => f.Movement is not null), f => Assert.Null(f.Movement!.UnitPrice));
        Assert.Equal(withoutPrice.Manifest.ContentDigest, stillMasked.Manifest.ContentDigest);

        Assert.Equal(1, await grants.ExecuteUpdateAsync(fields => fields.SetProperty(p => p.Access, 1)));
        var visible = await reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid() });
        Assert.Contains(visible.Facts, f => f.Movement?.UnitPrice == "123.4567");
        Assert.NotEqual(stillMasked.Manifest.ContentDigest, visible.Manifest.ContentDigest);
        Assert.Equal(1, await grants.ExecuteUpdateAsync(fields => fields.SetProperty(p => p.Access, 3)));
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ExportSourceCutAsync(visible.Manifest.CutId, pool));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ExportSourceCutAsync(Guid.NewGuid(), pool));
        Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(hidden));
    }

    [CurrentPermissionPostgresFact]
    public async Task StockSourceCut_legacy_negative_book_stays_unexplained_and_csv_quotes_fullwidth_formula()
    {
        await using var h = await Seed();
        await PhysicalReturnSetup(h, originalRoot: false);
        var pool = new CP6.Entity.DomainModels.Wms.Stock
        {
            WarehouseCd = "W01", LocationCd = "RMA-Q", ProductCd = "＝1+1", LotNo = "\"批\n次",
            PhysicalQty = -5m, AvailableQty = -5m, UnitCd = "EA"
        };
        var otherUnit = new CP6.Entity.DomainModels.Wms.Stock
        {
            WarehouseCd = "W01", LocationCd = "RMA-Q", ProductCd = "MASS",
            PhysicalQty = 9m, AvailableQty = 9m, UnitCd = "KG"
        };
        h.Db.Stocks.AddRange(pool, otherUnit);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h));
        var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool.Id], null);
        var result = await reads.CaptureSourceCutAsync(request);
        Assert.Equal("UNKNOWN", result.Manifest.Coverage);
        var fact = Assert.Single(result.Facts).Pool!;
        Assert.Equal("UNEXPLAINED", fact.BookCoverage);
        Assert.Equal("-5.00000000", fact.BookPhysical);
        Assert.Null(fact.Availability.FreeForNewClaim);
        var csv = await reads.ExportSourceCutAsync(request.CutId, pool.Id);
        Assert.Contains("\"'＝1+1\",\"\"\"批\n次\"", csv);
        Assert.Contains("-5.00000000", csv);
        Assert.Equal("＝1+1", await h.Db.Stocks.Where(s => s.Id == pool.Id).Select(s => s.ProductCd).SingleAsync());

        var multi = await reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid(), PoolIds = [pool.Id, otherUnit.Id] });
        var report = await reads.ExportSourceCutAsync(multi.Manifest.CutId, multi.Manifest.AnchorPoolId);
        Assert.Contains("\"EA\",-5.00000000", report);
        Assert.Contains("\"KG\",9.00000000", report);
        var wrongPool = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ReadSourceCutAsync(request.CutId, otherUnit.Id));
        var missingCut = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ReadSourceCutAsync(Guid.NewGuid(), otherUnit.Id));
        Assert.Equal(await StockOwnerErrorBody(missingCut), await StockOwnerErrorBody(wrongPool));
    }

    private sealed class StockCutRestrictionFixture(Guid root) : IStockRestrictionCutSourceV1
    {
        internal ReturnStockSpanV1[]? QualitySpans { get; set; }
        internal int Sequence { get; set; } = 1;
        internal bool Disclose { get; set; } = true;
        internal bool Complete { get; set; } = true;
        internal StockRequestedUseV1? RevokedUse { get; set; }
        internal StockRequestedUseV1? LastRequest { get; private set; }

        public Task<bool> CanUseAsync(CP6Context db, OperationsAccessV1 reader, StockRequestedUseV1 use,
            Guid[] poolIds, CancellationToken ct) => Task.FromResult(use != RevokedUse);

        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 reader,
            StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
        {
            Assert.NotNull(question.RequestedUse);
            LastRequest = question.RequestedUse;
            return Task.FromResult(Enum.GetValues<StockRestrictionKindV1>().Where(kind => Complete || kind != StockRestrictionKindV1.Recall).Select(kind =>
            {
                var version = Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var proof = new FulfilmentRefV1("SIMULATED-STOCK-CONTROL", kind.ToString(), version, new string('a', 64));
                var native = new StockNativeSourceHeadV1(proof, "TEST-CONTROL/1", "TEST-CONTROL-DIGEST/1", kind.ToString(), version);
                return new StockRestrictionCoverageV1(kind, question, cut, proof,
                    kind == StockRestrictionKindV1.Quality ? QualitySpans ?? [new(root, "20", Sequence == 1 ? "45" : "50")] : [], native);
            }).ToArray());
        }

        public Task<bool> CanDiscloseAsync(CP6Context db, OperationsAccessV1 reader, StockNativeSourceHeadV1 source,
            CancellationToken ct) => Task.FromResult(Disclose);
    }
}
