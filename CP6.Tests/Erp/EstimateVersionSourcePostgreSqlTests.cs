using System.Data.Common;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task EstimateVersion_WP0409_retired_price_blocks_new_seals()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var owner = fixture.Estimate;
        var policy = fixture.Policies[0];
        var body = EmptyDraft(fixture.SourceFixture.Day) with
        {
            Profile = "PAPER_SHEET", ProductType = "STANDARD", Quantities = ["1", "3"],
            Paper = new("WHOLE_SHEET", policy.Composition, null, null)
        };
        var create = await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", body));
        var customer = await Bind("CUSTOMER", new(fixture.Versions[0].Customer.Owner, fixture.Versions[0].Customer.Id.ToString("D"),
            fixture.Versions[0].Customer.Version, fixture.Versions[0].Customer.Digest, "CUSTOMER"));
        var currency = await Bind("CURRENCY", policy.Currency);
        var unit = await Bind("UOM", policy.MeasureUnit);
        var material = await Bind("MATERIAL", policy.Material);
        var materialId = Guid.NewGuid();
        var identity = new EstimatePriceMaterialIdentityV2("OWNER_REFERENCE", material.Reference, "隔离整张纸原件", null, null);
        body = body with
        {
            Customer = customer.Reference, Currency = currency.Reference, OutputUnit = unit.Reference, MaterialDisposition = "PRESENT",
            Materials = [new(materialId, identity, "COSTED", null, "NOT_REQUIRED", null, "整张使用", "WHOLE_SHEET")],
            CostLines = [new(Guid.NewGuid(), "原整张价", "MATERIAL", "整张纸", materialId, null, "PER_OUTPUT", "1",
                "隔离模拟毛用量", unit.Reference, null, null, null)]
        };
        await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag, body);
        var published = fixture.Lookups[0];
        var lookup = published with
        {
            EstimateId = create.EstimateId,
            Criteria = published.Criteria with { Material = new(materialId, identity, null, null) },
            DependencyRoles = new(currency.Reference, unit.Reference, unit.Reference, material.Reference, null, null),
            Dependencies = new[] { currency, unit, material }.Select(x => new EstimatePriceDependencyV2(x.Reference, x.Source!)).ToArray()
        };
        var roles = new EstimateDraftDependenciesV2(currency.Reference, unit.Reference, unit.Reference, material.Reference, null, null);
        var match = await owner.LookupDraftSourceAsync(create.EstimateId, new("PAPER_PRICE", null, null, lookup, null, roles));
        await owner.BindDraftSourceAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag,
            new(match.Context, match.Candidate.CandidateId, null));
        var rate = (await Draft()).Bindings.Single(x => x.Kind == "PAPER_PRICE");
        body = body with { CostLines = [body.CostLines[0] with { Rate = rate.Reference }] };
        await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag, body);
        var draft = await Draft();
        var run = (await owner.CalculateFullDraftAsync(draft.EstimateId,Guid.NewGuid(),draft.ETag,
            CalculationRequest(EstimateSheetPriceOwnerV2.DescribeCalculation(draft)))).Run;
        var plan = await PrepareSeal(owner,draft,run,"真实整张价");
        var original = (await owner.SealAsync(draft.EstimateId,Guid.NewGuid(),draft.ETag,plan)).Receipt;
        Assert.Equal(1,original.Version.VersionNo);
        var pending = await PrepareSeal(owner,draft,run,"新意图");
        await fixture.Price.RecordEstimateCoverage(policy with { Revision = "2", State = "RETIRED" }, default);
        Assert.Equal("PAPER_PRICE_COVERAGE_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.SealAsync(draft.EstimateId,Guid.NewGuid(),draft.ETag,pending))).Message);
        var read = await owner.ReadVersionAsync(draft.EstimateId,1);
        Assert.Equal(original.Version,read.Version.Reference);
        Assert.Equal(run.Result.Tiers[0].TotalCost,read.Version.Result.Tiers[0].TotalCost);
        Assert.Single((await owner.QueryVersionsAsync(draft.EstimateId,new(null,10))).Items);

        Task<EstimateFullDraftV2> Draft() => owner.ReadFullDraftAsync(create.EstimateId,null);
        Task<EstimateDraftBindingV2> Bind(string kind, EstimatePriceSourceRefV2 source) =>
            BindCalculationSource(owner,create.EstimateId,kind,Guid.Parse(source.Id),source.Version);
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateVersion_WP0409_missing_main_claim_blocks_matching_run()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h,materialCount: 1);
        var sources = new CalculationSimulation(h.Db);
        var owner = new EstimateSheetPriceOwnerV2(h.Db,fixture.Price,fixture.SourceFixture.Protection,TimeProvider.System,sources);
        var main = await sources.PublishMain(h.Tenant);
        var (draft,run) = await SealSource(fixture with { Estimate = owner },main:main.Reference);
        var plan = await PrepareSeal(owner,draft,run,"原受理依据");
        var missing = new MissingEstimateClaim();
        await using (var db = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant },null,[missing]))
        {
            var peer = new EstimateSheetPriceOwnerV2(db,fixture.SourceFixture.Owner(db),fixture.SourceFixture.Protection,
                TimeProvider.System,new CalculationSimulation(db));
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                peer.SealAsync(draft.EstimateId,Guid.NewGuid(),draft.ETag,plan));
            Assert.Equal("SOURCE_CLAIM_REQUIRED",failure.Message);
            Assert.True(missing.Observed);
        }
        Assert.Empty((await owner.QueryVersionsAsync(draft.EstimateId,new(null,10))).Items);
    }

    // 在隔离连接上模拟已存 Run 缺 Claim，无需更改原表保护。
    private sealed class MissingEstimateClaim : DbCommandInterceptor
    {
        internal bool Observed { get; private set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData,InterceptionResult<DbDataReader> result,CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("AND claim_origin",StringComparison.Ordinal))
            {
                command.CommandText = command.CommandText.Replace("AND claim_origin","AND false AND claim_origin",StringComparison.Ordinal);
                Observed = true;
            }
            return ValueTask.FromResult(result);
        }
    }
}
