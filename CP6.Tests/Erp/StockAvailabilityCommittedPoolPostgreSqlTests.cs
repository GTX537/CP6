using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    private sealed class SimulatedPoolRestrictionUnion(Guid? root) : IStockRestrictionSourceV1
    {
        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 reader,
            StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
        {
            ReturnStockSpanV1[] Range(string first, string last) => root is { } id ? [new(id, first, last)] : [];
            var proof = new FulfilmentRefV1("SIMULATED-RESTRICTION", "五类完整限制覆盖", "1", new string('a', 64));
            return Task.FromResult<StockRestrictionCoverageV1[]>(
            [
                new(StockRestrictionKindV1.Quality, question, cut, proof, Range("20", "45")),
                new(StockRestrictionKindV1.Recall, question, cut, proof, Range("35", "50")),
                new(StockRestrictionKindV1.Stocktake, question, cut, proof, Range("60", "65")),
                new(StockRestrictionKindV1.Technical, question, cut, proof, Range("10", "25")),
                new(StockRestrictionKindV1.Location, question, cut, proof, Range("58", "62"))
            ]);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task StockAvailability_union_and_committed_quantities_during_native_release()
    {
        await using var h = await Seed();
        var scenario = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        var work = await PreparePhysical(scenario, "0", "100");
        await scenario.Owner.CommitPhysicalReturnAsync(scenario.Approval.Application.ApplicationId,
            work.Work.WorkId, Guid.NewGuid(), PhysicalAction(work));
        var grant = await ReservePostedRange(h, scenario.Case.Dimensions, "0", "30");
        var pool = Assert.Single(grant.Pools).PoolId;
        var root = Assert.Single(grant.Changes).Span.RootId;
        var restrictions = new SimulatedPoolRestrictionUnion(root);
        var owner = FormalRmaAuthority(h);
        var operations = new StockOperationsService(h.Db, owner, null, restrictions);
        var original = await operations.AvailabilityAsync(pool);
        Assert.Equal("COMPLETE", original.Status);
        Assert.Equal("57.00000000", original.BlockedUnion);
        Assert.Equal("43.00000000", original.FreeForNewClaim);
        Assert.Equal("32.00000000", original.Overlap);
        Assert.Equal("53.00000000", original.EligibleBeforeClaims);

        var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: owner);
        var release = SimulatePoolControl(grant, scenario.Case.Dimensions, "CLAIM_RELEASE", new(root, "0", "10"), "10");
        var during = await owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (access, ct) =>
        {
            await stock.ApplySourceActionWithinOwnerAsync(access, release.Source, release.Locator, release.Request, release.Command, ct);
            var balance = Assert.IsType<StockClaimBalanceV1>(await StockClaimBalanceV1.Read(h.Db, grant.Subject,
                await StockCommittedCutV1.Capture(h.Db, ct), ct));
            Assert.Equal((30m, 0m), (balance.OpenBacked, balance.ReleasedNet));
            return await access.ReadStockAvailability(pool, restrictions, ct);
        });

        var after = await operations.AvailabilityAsync(pool);
        Assert.Equal("COMPLETE", after.Status);
        Assert.Equal("53.00000000", after.FreeForNewClaim);
        var final = Assert.IsType<StockClaimBalanceV1>(await StockClaimBalanceV1.Read(h.Db, grant.Subject,
            await StockCommittedCutV1.Capture(h.Db, default), default));
        Assert.Equal((30m, 0m, 20m, 0m, 10m),
            (final.Granted, final.Unbacked, final.OpenBacked, final.ConsumedNet, final.ReleasedNet));
        Assert.Equal(original, during);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockAvailability_release_then_allocate_preserves_committed_limit_and_rejects_reuse()
    {
        await using var h = await Seed();
        var scenario = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        var work = await PreparePhysical(scenario, "0", "100");
        await scenario.Owner.CommitPhysicalReturnAsync(scenario.Approval.Application.ApplicationId,
            work.Work.WorkId, Guid.NewGuid(), PhysicalAction(work));
        var dimensions = scenario.Case.Dimensions;
        var releasing = await ReservePostedRange(h, dimensions, "0", "30");
        var reserving = await ReservePostedRange(h, dimensions, "70", "80", "20");
        var pool = Assert.Single(reserving.Pools).PoolId;
        var root = Assert.Single(reserving.Changes).Span.RootId;
        var restrictions = new SimulatedPoolRestrictionUnion(root);
        var owner = FormalRmaAuthority(h);
        var operations = new StockOperationsService(h.Db, owner, null, restrictions);
        var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: owner);
        var before = await operations.AvailabilityAsync(pool);
        Assert.Equal("33.00000000", before.FreeForNewClaim);
        var release = SimulatePoolControl(releasing with { Pools = reserving.Pools }, dimensions,
            "CLAIM_RELEASE", new(root, "0", "10"), "10");
        var reuse = SimulatePoolControl(reserving, dimensions, "CLAIM_BACKING", new(root, "0", "10"), "10");
        var allocate = SimulatePoolControl(reserving, dimensions, "CLAIM_ALLOCATE", new(root, "70", "80"), "10");

        var during = await owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (access, ct) =>
        {
            var cuts = new List<StockPostingSourceCutV1>();
            foreach (var control in new[] { release, reuse, allocate })
            {
                var admitted = Assert.IsType<StockControlAdmissionV1>(
                    await control.Source.ReadAsync(h.Db, access, control.Locator, false, ct));
                cuts.Add(StockQuantityControlV1.Cut(h.Db, access, admitted, control.Request, control.Locator));
            }
            await StockPostingSourceLedgerV1.Precollect(h.Db, cuts, ct);

            var released = await stock.ApplySourceActionWithinOwnerAsync(access, release.Source, release.Locator,
                release.Request, release.Command, ct);
            var afterRelease = await access.ReadStockAvailability(pool, restrictions, ct);
            var refused = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                stock.ApplySourceActionWithinOwnerAsync(access, reuse.Source, reuse.Locator, reuse.AtPools(released.Pools), reuse.Command, ct));
            Assert.Equal("STOCK_RANGE_UNAVAILABLE", refused.Message);
            var allocated = await stock.ApplySourceActionWithinOwnerAsync(access, allocate.Source, allocate.Locator,
                allocate.AtPools(released.Pools), allocate.Command, ct);
            Assert.Equal("ALLOCATED", Assert.Single(allocated.Changes, c => c.Change == 1).Control.State);
            return (afterRelease, afterAllocation: await access.ReadStockAvailability(pool, restrictions, ct));
        });

        var after = await operations.AvailabilityAsync(pool);
        Assert.Equal("43.00000000", after.FreeForNewClaim);
        var cut = await StockCommittedCutV1.Capture(h.Db, default);
        var remaining = Assert.IsType<StockClaimBalanceV1>(await StockClaimBalanceV1.Read(h.Db, releasing.Subject, cut, default));
        var allocatedBalance = Assert.IsType<StockClaimBalanceV1>(await StockClaimBalanceV1.Read(h.Db, reserving.Subject, cut, default));
        Assert.Equal((30m, 0m, 20m, 0m, 10m),
            (remaining.Granted, remaining.Unbacked, remaining.OpenBacked, remaining.ConsumedNet, remaining.ReleasedNet));
        Assert.Equal((20m, 10m, 10m, 0m, 0m), (allocatedBalance.Granted, allocatedBalance.Unbacked,
            allocatedBalance.OpenBacked, allocatedBalance.ConsumedNet, allocatedBalance.ReleasedNet));
        Assert.Equal(before, during.afterRelease);
        Assert.Equal(before, during.afterAllocation);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockAvailability_committed_legacy_pool_without_root_stays_unknown()
    {
        await using var h = await Seed();
        await FormalShipment(h, ship: false, quantity: 100m);
        var legacy = await h.Db.Stocks.AsNoTracking().SingleAsync();
        Assert.Equal(200m, legacy.PhysicalQty);
        var operations = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, new SimulatedPoolRestrictionUnion(null));

        var result = await operations.AvailabilityAsync(legacy.Id);

        Assert.Equal(("UNKNOWN", "STOCK_POOL_COVERAGE_UNKNOWN"), (result.Status, result.Reason));
        Assert.Null(result.FreeForNewClaim);
    }

    private sealed record SimulatedPoolControl(IStockControlSourceV1 Source, StockSourceCanonicalV1 Locator,
        StockActionInputV1 Request, Guid Command)
    {
        internal StockActionInputV1 AtPools(ReturnStockPoolVersionV1[] pools)
        {
            var input = JsonNode.Parse(Request.Input.GetRawText())!.AsObject();
            input["expectedPools"] = JsonSerializer.SerializeToNode(pools, RmaJson);
            return Request with { Input = JsonSerializer.SerializeToElement(input, RmaJson) };
        }
    }

    private static SimulatedPoolControl SimulatePoolControl(StockControlReceiptV1 claim, ReturnStockDimensionsV1 dimensions,
        string kind, ReturnStockSpanV1 span, string quantity)
    {
        const string producer = "SIMULATED-POOL-CONTROL";
        var command = Guid.NewGuid();
        var reference = command.ToString("D");
        var locator = new StockSourceCanonicalV1(producer, reference);
        var decision = new FulfilmentRefV1(producer, reference, "1", RmaFormalStoreV1.Digest(locator));
        var input = new Dictionary<string, object>
        {
            ["expectedPools"] = claim.Pools,
            ["expectedClaimRevision"] = claim.Revision.ToString(CultureInfo.InvariantCulture),
            ["sourceActionRef"] = decision,
            ["quantity"] = quantity,
            ["spans"] = new[] { span },
            ["reason"] = "模拟已批准库存动作"
        };
        if (kind == "CLAIM_ALLOCATE") input["allocationKey"] = reference;
        var request = new StockActionInputV1(kind, claim.Subject, JsonSerializer.SerializeToElement(input, RmaJson));
        var business = StockQuantityActionV1.Project(request, true);
        var definition = new StockActionDefinitionV1("STK-SOURCE-ACTION-1", locator, kind, decision,
            new("CLAIM", claim.Subject.ToString("D")), business, StockPostingBusinessV1.Digest(business),
            new("SITE", decision, decision.Digest), "AUTHORIZED");
        var protection = kind == "CLAIM_RELEASE" ? new StockReleaseProtectionV1(claim.Subject, claim.Revision, decision, true, []) : null;
        var source = new SimulatedControl(definition, claim.Subject, command, decision, quantity,
            dimensions, Assert.Single(claim.Pools).PoolId, command, protection);
        return new(source, locator, request, command);
    }
}
