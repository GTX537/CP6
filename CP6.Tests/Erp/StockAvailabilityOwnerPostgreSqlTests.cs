using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class SimulatedRestrictionCoverage(Guid root) : IStockRestrictionSourceV1
    {
        internal bool Complete { get; set; } = true;

        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 reader,
            StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
        {
            var proof = new FulfilmentRefV1("SIMULATED-RESTRICTION", "真实根范围的模拟控制", "1", new string('a', 64));
            var coverage = Enum.GetValues<StockRestrictionKindV1>().Select(kind => new StockRestrictionCoverageV1(
                kind, question, cut, Complete ? proof : null,
                kind == StockRestrictionKindV1.Quality ? [new ReturnStockSpanV1(root, "20", "45")] : [])).ToArray();
            return Task.FromResult(coverage);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task StockAvailability_owner_reads_actual_pool_claim_and_restriction_cut_then_hides_revoked_scope()
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        var work = await PreparePhysical(f, "0", "100");
        await f.Owner.CommitPhysicalReturnAsync(f.Approval.Application.ApplicationId, work.Work.WorkId,
            Guid.NewGuid(), PhysicalAction(work));
        var claim = await ReservePostedRange(h, f.Case.Dimensions, "0", "30");
        var pool = Assert.Single(claim.Pools).PoolId;
        var source = new SimulatedRestrictionCoverage(Assert.Single(claim.Changes).Span.RootId);
        var reads = new StockOperationsService(h.Db, FormalRmaAuthority(h), null, source);

        var available = await reads.AvailabilityAsync(pool);
        Assert.Equal("100.00000000", available.PhysicalQuantity);
        Assert.Equal("30.00000000", available.OpenBacked);
        Assert.Equal("10.00000000", available.Overlap);
        Assert.Equal("55.00000000", available.FreeForNewClaim);

        source.Complete = false;
        var unknown = await reads.AvailabilityAsync(pool);
        Assert.Equal("UNKNOWN", unknown.Status);
        Assert.Null(unknown.FreeForNewClaim);

        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.AvailabilityAsync(Guid.NewGuid()));
        await RevokePhysicalGrant(h, "wms-stock", "query");
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reads.AvailabilityAsync(pool));
        Assert.Equal(404, absent.Status);
        Assert.Equal(await StockOwnerErrorBody(absent), await StockOwnerErrorBody(hidden));
    }

    [CurrentPermissionPostgresFact]
    public async Task StockClaim_missing_claim_revision_and_command_have_same_body_as_revoked_original()
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h, originalRoot: false);
        var work = await PreparePhysical(f, "0", "1");
        await f.Owner.CommitPhysicalReturnAsync(f.Approval.Application.ApplicationId, work.Work.WorkId,
            Guid.NewGuid(), PhysicalAction(work));
        IStockControlSourceV1? authority = null;
        var grant = await ReservePostedRange(h, f.Case.Dimensions, "0", "0.5", captureSource: s => authority = s);
        var owner = FormalRmaAuthority(h);
        var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: owner);
        Task<StockClaimStateV1> State(Guid claim, Guid key, long revision) =>
            owner.ExecuteAsync(OperationsOwnerV1.Rma, "query", false,
                (access, ct) => stock.ReadClaimStateWithinOwnerAsync(access, authority!, claim, key, revision, ct), default);

        Assert.Equal("COMPLETE", (await State(grant.Subject, grant.Command, 1)).Status);
        var missingClaim = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => State(Guid.NewGuid(), grant.Command, 1));
        var missingRevision = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => State(grant.Subject, grant.Command, 2));
        var missingKey = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => State(grant.Subject, Guid.NewGuid(), 1));
        await RevokePhysicalGrant(h, "wms-stock", "query");
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => State(grant.Subject, grant.Command, 1));
        Assert.Equal(404, denied.Status);
        var expected = await StockOwnerErrorBody(denied);
        Assert.Equal(expected, await StockOwnerErrorBody(missingClaim));
        Assert.Equal(expected, await StockOwnerErrorBody(missingRevision));
        Assert.Equal(expected, await StockOwnerErrorBody(missingKey));
    }

    private static async Task<byte[]> StockOwnerErrorBody(OrderPriceCorrectionException error)
    {
        var controller = new object();
        var context = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var executing = new ActionExecutingContext(context, [], new Dictionary<string, object?>(), controller);
        var executed = new ActionExecutedContext(context, [], controller) { Exception = error };
        await new OrderOwnerResultAttribute().OnActionExecutionAsync(executing, () => Task.FromResult(executed));
        var response = Assert.IsType<ObjectResult>(executed.Result);
        Assert.Equal(404, response.StatusCode);
        return JsonSerializer.SerializeToUtf8Bytes(response.Value);
    }
}
