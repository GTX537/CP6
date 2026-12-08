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
    public async Task StockSourceCut_pending_compatibility_quantity_is_unknown_and_rollback_keeps_original()
    {
        await using var h = await Seed();
        await PhysicalReturnSetup(h, originalRoot: false);
        var pool = await AddCompatibilityPool(h.Db, "COMPAT-ROLLBACK");
        var owner = FormalRmaAuthority(h);
        var reads = new StockOperationsService(h.Db, owner);
        var original = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], null);
        var before = await reads.CaptureSourceCutAsync(original);
        Assert.Equal("8.00000000", Assert.Single(before.Facts).Pool!.BookPhysical);
        var pending = original with { CutId = Guid.NewGuid(), PreviousCutId = original.CutId };
        StockSourcePageV1? during = null;

        var rollback = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ExecuteAsync<StockSourcePageV1>(
            OperationsOwnerV1.Stock, "query", true, async (access, ct) =>
            {
                await UpdateCompatibilityPool(h.Db, pool, ct);
                during = await reads.CaptureStockSourceWithinOwnerAsync(access, pending, ct, allowUnexplainedBook: true);
                throw new OrderPriceCorrectionException("SIMULATED_COMPATIBILITY_ROLLBACK", 409);
            }));

        Assert.Equal("SIMULATED_COMPATIBILITY_ROLLBACK", rollback.Message);
        Assert.Equal(8m, await h.Db.Stocks.Where(s => s.Id == pool).Select(s => s.PhysicalQty).SingleAsync());
        var stored = await reads.ReadSourceCutAsync(original.CutId, pool);
        Assert.Equal(before.Digest, stored.Digest);
        Assert.Equal("8.00000000", Assert.Single(stored.Facts).Pool!.BookPhysical);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ReadSourceCutAsync(pending.CutId, pool));
        Assert.Equal(404, missing.Status);
        Assert.NotNull(during);
        AssertPendingBookUnknown(during);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockSourceCut_committed_compatibility_savepoint_becomes_visible_only_in_successor()
    {
        await using var h = await Seed();
        await PhysicalReturnSetup(h, originalRoot: false);
        var pool = await AddCompatibilityPool(h.Db, "COMPAT-COMMIT");
        var owner = FormalRmaAuthority(h);
        var reads = new StockOperationsService(h.Db, owner);
        var original = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], null);
        var before = await reads.CaptureSourceCutAsync(original);
        Assert.Equal("8.00000000", Assert.Single(before.Facts).Pool!.BookPhysical);
        var pending = original with { CutId = Guid.NewGuid(), PreviousCutId = original.CutId };

        var during = await owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (access, ct) =>
        {
            var tx = h.Db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("compat_book", ct);
            await UpdateCompatibilityPool(h.Db, pool, ct);
            await tx.ReleaseSavepointAsync("compat_book", ct);
            return await reads.CaptureStockSourceWithinOwnerAsync(access, pending, ct, allowUnexplainedBook: true);
        });

        var successor = await reads.CaptureSourceCutAsync(original with
        {
            CutId = Guid.NewGuid(), PreviousCutId = pending.CutId
        });
        Assert.Equal(pending.CutId, successor.Manifest.PreviousCutId);
        var newBook = Assert.Single(successor.Facts).Pool!;
        Assert.Equal("UNEXPLAINED", newBook.BookCoverage);
        Assert.Equal("17.00000000", newBook.BookPhysical);
        Assert.Equal("3.00000000", newBook.BookAllocated);
        Assert.Equal(before.Digest, (await reads.ReadSourceCutAsync(original.CutId, pool)).Digest);
        Assert.Equal(during.Digest, (await reads.ReadSourceCutAsync(pending.CutId, pool)).Digest);
        AssertPendingBookUnknown(during);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockSourceCut_revoked_requested_use_is_hidden_while_source_is_still_readable()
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
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, provider);
        var use = new StockRequestedUseV1("RESERVE", new("PRODUCTION", "1"), null, null);
        var request = new StockSourceCutRequestV1(Guid.NewGuid(), [pool], use, 2);
        var first = await reads.CaptureSourceCutAsync(request);
        Assert.Equal("COMPLETE", first.Manifest.Coverage);
        Assert.NotNull(first.NextCursor);
        var allowed = request with { CutId = Guid.NewGuid(), RequestedUse = use with { Action = "PICK" } };
        var other = await reads.CaptureSourceCutAsync(allowed);
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reads.ReadSourceCutAsync(request.CutId, pool, Guid.NewGuid()));
        var absentCapture = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reads.CaptureSourceCutAsync(request with { CutId = Guid.NewGuid(), PoolIds = [Guid.NewGuid()] }));
        Assert.Equal(404, absent.Status);
        var expected = await StockOwnerErrorBody(absent);
        var newRequest = request with { CutId = Guid.NewGuid() };
        provider.RevokedUse = use;

        var otherAfterRevoke = await reads.ReadSourceCutAsync(allowed.CutId, pool);
        Assert.Equal(other.Digest, otherAfterRevoke.Digest);
        Assert.Equal(first.Manifest.NativeFrontier, otherAfterRevoke.Manifest.NativeFrontier);
        var stillAllowed = await reads.CaptureSourceCutAsync(allowed with { CutId = Guid.NewGuid() });
        Assert.Equal(other.Manifest.ContentDigest, stillAllowed.Manifest.ContentDigest);

        foreach (var read in new Func<Task<StockSourcePageV1>>[]
        {
            () => reads.ReadSourceCutAsync(request.CutId, pool, first.NextCursor),
            () => reads.ReadExactSourceCutAsync(request.CutId, pool, first.Manifest.NativeFrontier),
            () => reads.CaptureSourceCutAsync(request),
            () => reads.CaptureSourceCutAsync(newRequest)
        })
        {
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(read);
            Assert.Equal(absent.Status, denied.Status);
            Assert.Equal(expected, await StockOwnerErrorBody(denied));
        }
        var export = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ExportSourceCutAsync(request.CutId, pool));
        Assert.Equal(absent.Status, export.Status);
        Assert.Equal(expected, await StockOwnerErrorBody(export));
        Assert.Equal(absent.Status, absentCapture.Status);
        Assert.Equal(expected, await StockOwnerErrorBody(absentCapture));

        provider.RevokedUse = null;
        var notStored = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.ReadSourceCutAsync(newRequest.CutId, pool));
        Assert.Equal(expected, await StockOwnerErrorBody(notStored));
        Assert.Equal(first.Digest, (await reads.ReadSourceCutAsync(request.CutId, pool)).Digest);
    }

    private static async Task<Guid> AddCompatibilityPool(CP6Context db, string product)
    {
        var pool = new CP6.Entity.DomainModels.Wms.Stock
        {
            WarehouseCd = "W01", LocationCd = "RMA-Q", ProductCd = product,
            PhysicalQty = 8m, AvailableQty = 8m, UnitCd = "EA"
        };
        db.Stocks.Add(pool);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return pool.Id;
    }

    private static async Task UpdateCompatibilityPool(CP6Context db, Guid pool, CancellationToken ct)
    {
        // 在隔离夹具中模拟没有原生登记的兼容账面写入。
        Assert.Equal(1, await db.Stocks.Where(s => s.Id == pool).ExecuteUpdateAsync(row => row
            .SetProperty(stock => stock.PhysicalQty, 17m)
            .SetProperty(stock => stock.AllocatedQty, 3m), ct));
    }

    private static void AssertPendingBookUnknown(StockSourcePageV1 page)
    {
        var book = Assert.Single(page.Facts).Pool!;
        Assert.Null(book.BookPhysical);
        Assert.Null(book.BookAllocated);
        Assert.Equal("UNKNOWN", book.BookCoverage);
        Assert.Equal("UNKNOWN", book.Availability.Status);
        Assert.Null(book.Availability.PhysicalQuantity);
        Assert.Null(book.Availability.FreeForNewClaim);
        Assert.Equal("UNKNOWN", page.Manifest.Coverage);
        Assert.Equal("STOCK_BOOK_PENDING_UNPROVEN", page.Manifest.Reason);
        Assert.Equal(page.Manifest.Reason, book.Availability.Reason);
        Assert.False(StockSourcePageV1.IsComplete(page.Manifest, [page]));
    }
}
