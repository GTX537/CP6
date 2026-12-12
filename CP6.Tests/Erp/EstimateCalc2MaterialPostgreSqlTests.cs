using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task EstimateCalc2_WP0408_paper_scale_per_lot_and_line_totals_reproduce_all_active_tiers()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var sources = new CalculationSimulation(h.Db);
        var owner = new EstimateSheetPriceOwnerV2(h.Db, fixture.Price, fixture.SourceFixture.Protection, TimeProvider.System, sources);
        var main = await sources.PublishMain(h.Tenant);
        var policy = fixture.Policies[0];
        var area = (await MakeUnit(Units(h), BaseUnit("M2", "AREA", 12))).Reference;
        var job = (await MakeUnit(Units(h), BaseUnit("JOB", "COUNT", 0))).Reference;
        var material = Guid.NewGuid();
        var body = EmptyDraft(fixture.SourceFixture.Day) with
        {
            Profile = "PAPER_SHEET", ProductType = "STANDARD", Quantities = ["100", "200"],
            Paper = new("LAYER_MATERIAL", null, "1000", "500"), MaterialDisposition = "PRESENT",
            Materials = [new(material, new("ESTIMATE_SPECIFICATION", null, "隔离模拟面纸", "模拟纸规格", "调查"),
                "COSTED", null, "NOT_REQUIRED", null, "模拟整档消耗", "F")],
            PricePlan = new("MARKUP", "20", "隔离模拟加成")
        };
        var create = await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", body));
        var mainLookup = await owner.LookupDraftSourceAsync(create.EstimateId,
            new("MAIN", Guid.Parse(main.Reference.Id), main.Reference.Version, null, null, null));
        await owner.BindDraftSourceAsync(create.EstimateId, Guid.NewGuid(), create.ETag,
            new(mainLookup.Context, mainLookup.Candidate.CandidateId, "SIMULATED-MAIN-CALC2"));
        var currency = (await BindCalculationSource(owner, create.EstimateId, "CURRENCY", Guid.Parse(policy.Currency.Id), policy.Currency.Version)).Reference;
        var output = (await BindCalculationSource(owner, create.EstimateId, "UOM", Guid.Parse(policy.OutputUnit.Id), policy.OutputUnit.Version)).Reference;
        var squareMetre = (await BindCalculationSource(owner, create.EstimateId, "UOM", area.Id, area.Version)).Reference;
        var perLot = (await BindCalculationSource(owner, create.EstimateId, "UOM", job.Id, job.Version)).Reference;
        body = body with { Currency = currency, OutputUnit = output };
        await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag, body);
        var coverage = new EstimateMaterialCoverageV2("PAPER_SHEET", "LAYER_MATERIAL", "F", "PAPER_LAYER_ONLY");
        var paper = await Assumption("RATE", "30", new(currency, squareMetre, output, null, null, null), material, coverage);
        var factor = await Assumption("FACTOR", "1.1", null, material, coverage);
        var operation = await Assumption("RATE", "5", new(currency, output, output, null, null, null));
        var preparation = await Assumption("RATE", "200", new(currency, perLot, output, null, null, null));
        body = body with
        {
            CostLines =
            [
                new(Guid.NewGuid(), "面纸", "MATERIAL", "面纸", material, null, "DIMENSIONAL", null, null, squareMetre, null, paper, factor),
                new(Guid.NewGuid(), "加工", "OTHER", "加工", null, null, "PER_OUTPUT", "1", "模拟每件加工", output, null, operation, null),
                new(Guid.NewGuid(), "准备", "OTHER", "准备", null, null, "PER_LOT", "1", "每档一次", perLot, null, preparation, null)
            ]
        };
        await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag, body);
        var head = EstimateSheetPriceOwnerV2.DescribeCalculation(await Draft());
        var directoryOnly = new EstimateSheetPriceOwnerV2(h.Db, fixture.Price, fixture.SourceFixture.Protection,
            TimeProvider.System, sources.MainDirectory);
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            directoryOnly.CalculateFullDraftAsync(create.EstimateId, Guid.NewGuid(), head.ETag, CalculationRequest(head)))).Message);
        Assert.Equal(0, await CountCalcRuns(h.Db, h.Tenant, create.EstimateId));
        var run = (await owner.CalculateFullDraftAsync(create.EstimateId, Guid.NewGuid(), head.ETag, CalculationRequest(head))).Run;
        Assert.Equal(new[] { "2350", "4500" }, run.Result.Tiers.Select(x => x.TotalCost));
        Assert.Equal(new[] { "50", "100" }, run.Result.Tiers.Select(x => x.Area));
        Assert.Equal(new[] { "28.2", "27" }, run.Result.Tiers.Select(x => x.ProposedPrice));
        Assert.Equal(new[] { "2820", "5400" }, run.Result.Tiers.Select(x => x.ProposedAmount));
        Assert.All(run.Result.Tiers, tier => Assert.Equal("16.666667", tier.GrossMarginPercent));
        Assert.Equal(main.SourceHandoff, run.MainSource?.SourceHandoff);
        Assert.Contains(run.Guards, guard => guard.Source == main.Reference);
        Assert.All(run.Result.Tiers, tier =>
        {
            Assert.Equal("1", tier.Lines.Single(x => x.Mode == "PER_LOT").UsageQuantity);
            Assert.Equal(3, tier.Lines.Select(x => x.MeasureUnit).Distinct().Count());
        });
        var wrongRole = body with { Materials = [body.Materials[0] with { PaperRole = "B" }] };
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), head.ETag, wrongRole));
        Assert.Equal("RATE_SELECTOR_STALE", rejected.Message);

        var manualPlan = new EstimateDraftPricePlanV2("MANUAL", null, "隔离模拟逐档提议",
            [new(1, "20", "隔离低于成本的提议"), new(2, "0", "隔离模拟免收政策")]);
        var manual = await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), head.ETag, body with { PricePlan = manualPlan });
        Assert.Equal("EST_DRAFT_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CalculateFullDraftAsync(create.EstimateId, Guid.NewGuid(), head.ETag, CalculationRequest(head)))).Message);
        var current = EstimateSheetPriceOwnerV2.DescribeCalculation(await Draft());
        Assert.Equal(manual.DraftRevision, current.DraftRevision);
        var manualRun = (await owner.CalculateFullDraftAsync(create.EstimateId, Guid.NewGuid(), current.ETag, CalculationRequest(current))).Run;
        Assert.Equal(new[] { "20", "0" }, manualRun.Result.Tiers.Select(x => x.ProposedPrice));
        Assert.Equal(new[] { "-17.5", null }, manualRun.Result.Tiers.Select(x => x.GrossMarginPercent));

        // 模拟存量记录引用了已有 Main 方案，但自身从未取得 Claim。
        var orphan = (await Draft()) with { EstimateId = Guid.NewGuid(), DraftRevision = 1 };
        var legacy = new EstimatePriceDraftCoverageV2(orphan.EstimateId, orphan.LegalEntityKey, orphan.BaseCd,
            null, [], orphan.Body.Quantities) { Full = orphan };
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE cp6_estimate_price_v2.estimate_drafts DISABLE TRIGGER estimate_full_draft_append");
            await new EstimateSheetPriceStoreV2(h.Db).InsertFullDraft(legacy, orphan, h.User, null, false, default);
            await h.Db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE cp6_estimate_price_v2.estimate_drafts ENABLE TRIGGER estimate_full_draft_append");
            await tx.CommitAsync();
        }
        var previous = EstimateSheetPriceOwnerV2.DescribeCalculation(await owner.ReadFullDraftAsync(orphan.EstimateId, null));
        var claimError = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CalculateFullDraftAsync(orphan.EstimateId, Guid.NewGuid(), previous.ETag, CalculationRequest(previous)));
        Assert.Equal("SOURCE_CLAIM_REQUIRED", claimError.Message);
        Assert.Equal(0, await CountCalcRuns(h.Db, h.Tenant, orphan.EstimateId));

        var large = body with { Quantities = ["1000000000"], CostLines = [], PricePlan = new("COST_ONLY", null, null) };
        await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), current.ETag, large);
        var costly = await Assumption("RATE", "100000000000", new(currency, squareMetre, output, null, null, null), material, coverage);
        var largeFactor = await Assumption("FACTOR", "1.1", null, material, coverage);
        large = large with { CostLines = [body.CostLines[0] with { Rate = costly, Factor = largeFactor }] };
        await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag, large);
        var limits = EstimateSheetPriceOwnerV2.DescribeCalculation(await Draft());
        Assert.Equal("AMOUNT_OVERFLOW", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CalculateFullDraftAsync(create.EstimateId, Guid.NewGuid(), limits.ETag, CalculationRequest(limits)))).Message);
        Assert.Equal(2, await CountCalcRuns(h.Db, h.Tenant, create.EstimateId));

        Task<EstimateFullDraftV2> Draft() => owner.ReadFullDraftAsync(create.EstimateId, null);

        async Task<EstimatePriceBindingRefV2> Assumption(string kind, string value, EstimateDraftDependenciesV2? dependencies,
            Guid? materialId = null, EstimateMaterialCoverageV2? materialCoverage = null)
        {
            var previous = await Draft();
            await owner.RecordDraftAssumptionAsync(create.EstimateId, Guid.NewGuid(), previous.ETag,
                new(kind, value, "隔离模拟费率或因子依据", null, dependencies, materialId, materialCoverage));
            return (await Draft()).Bindings.Select(x => x.Reference).Except(previous.Bindings.Select(x => x.Reference)).Single();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateCalc2_WP0408_normalized_usage_closure_rejects_late_bom_revision_without_fallback()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var sources = new CalculationSimulation(h.Db);
        var owner = new EstimateSheetPriceOwnerV2(h.Db, fixture.Price, fixture.SourceFixture.Protection, TimeProvider.System, sources);
        var policy = fixture.Policies[0];
        var kg = (await MakeUnit(Units(h), BaseUnit("KG", "MASS", 6))).Reference;
        var body = EmptyDraft(fixture.SourceFixture.Day) with { ProductType = "STANDARD", Quantities = ["100", "200"] };
        var create = await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", body));
        var id = create.EstimateId;
        var currency = await BindCalculationSource(owner, id, "CURRENCY", Guid.Parse(policy.Currency.Id), policy.Currency.Version);
        var output = await BindCalculationSource(owner, id, "UOM", Guid.Parse(policy.OutputUnit.Id), policy.OutputUnit.Version);
        var weight = await BindCalculationSource(owner, id, "UOM", kg.Id, kg.Version);
        var material = await BindCalculationSource(owner, id, "MATERIAL", Guid.Parse(policy.Material.Id), policy.Material.Version);
        var product = await BindCalculationSource(owner, id, "PRODUCT", Guid.Parse(policy.Material.Id), policy.Material.Version);
        var proof = new EstimatePriceEvidenceRefV2("SIMULATED.WP04-08", "毛用量", new string('a', 64));
        var bom = new EstimatePriceSourceRefV2("SIMULATED.WP04-08.BOM", Guid.NewGuid().ToString("D"), "1", new string('b', 64), "BOM");
        var projection = new EstimateDraftUsageOriginalV2("钢材位置", material.Source!, weight.Source!, output.Source!, "2.5",
            "PER_OUTPUT", body.Quantities, proof, "GROSS_PLANNED_CONSUMPTION", product.Source, bom);
        var usageId = Guid.NewGuid();
        await sources.Publish(usageId, 1, projection);
        var usage = await BindCalculationSource(owner, id, "USAGE", usageId, "1");

        var materialId = Guid.NewGuid();
        body = body with
        {
            Currency = currency.Reference, OutputUnit = output.Reference, Product = product.Reference, MaterialDisposition = "PRESENT",
            Materials = [new(materialId, new("OWNER_REFERENCE", material.Reference, "模拟钢材", null, null),
                "COSTED", null, "REQUIRED", new("OWNER_OCCURRENCE", null, usage.Reference, projection.OccurrenceId), null, null)]
        };
        var draft = await owner.SaveFullDraftAsync(id, Guid.NewGuid(), (await Draft()).ETag, body);
        var roles = new EstimateDraftDependenciesV2(currency.Reference, weight.Reference, output.Reference,
            material.Reference, usage.Reference, null);
        var coverage = new EstimateMaterialCoverageV2("GENERAL_MATERIAL", null, null, "IDENTIFIED_MATERIAL");
        var assumed = await owner.RecordDraftAssumptionAsync(id, Guid.NewGuid(), draft.ETag,
            new("RATE", "8", "模拟有权费率调查", null, roles, materialId, coverage));
        var rate = (await Draft()).Bindings.Single(x => x.Kind == "RATE_ASSUMPTION");
        body = body with { CostLines = [new(Guid.NewGuid(), "钢", "MATERIAL", "钢材", materialId, null, "PER_OUTPUT",
            "2.5", null, weight.Reference, usage.Reference, rate.Reference, null)] };
        await owner.SaveFullDraftAsync(id, Guid.NewGuid(), assumed.ETag, body);
        var head = EstimateSheetPriceOwnerV2.DescribeCalculation(await Draft());
        var run = (await owner.CalculateFullDraftAsync(id, Guid.NewGuid(), head.ETag, CalculationRequest(head))).Run;
        Assert.Equal(new[] { "2000", "4000" }, run.Result.Tiers.Select(x => x.TotalCost));
        Assert.All(run.Result.Tiers, tier => Assert.Equal("OWNER_PROJECTION", tier.Lines.Single().UsageOrigin));
        Assert.Contains(run.Guards, guard => guard.Role == "BOM" && guard.Source == bom);
        await owner.SaveFullDraftAsync(id, Guid.NewGuid(), head.ETag, body with { Title = "材料来源变化后核对" });
        await sources.Publish(usageId, 2, projection with { Bom = bom with { Version = "2" }, GrossUsage = "3" });
        var after = EstimateSheetPriceOwnerV2.DescribeCalculation(await Draft());
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CalculateFullDraftAsync(id, Guid.NewGuid(), after.ETag, CalculationRequest(after)));
        Assert.Equal("EST_SOURCE_STALE", error.Message);
        Assert.Equal(1, await CountCalcRuns(h.Db, h.Tenant, id));

        Task<EstimateFullDraftV2> Draft() => owner.ReadFullDraftAsync(id, null);
    }

    private static async Task<EstimateDraftBindingV2> BindCalculationSource(EstimateSheetPriceOwnerV2 owner, Guid id,
        string kind, Guid sourceId, string version)
    {
        var prior = await owner.ReadFullDraftAsync(id, null);
        var read = await owner.LookupDraftSourceAsync(id, new(kind, sourceId, version, null, null, null));
        await owner.BindDraftSourceAsync(id, Guid.NewGuid(), prior.ETag, new(read.Context, read.Candidate.CandidateId, null));
        return (await owner.ReadFullDraftAsync(id, null)).Bindings
            .Single(x => x.Kind == kind && x.Source == read.Candidate.Reference);
    }

    // 仅隔离夹具登记用量及 BOM 原件。每个租户、原键及修订独立。
    private sealed class CalculationSimulation(CP6Context db) : IEstimateCalculationSourcesV2
    {
        private readonly SimulatedEstimateOriginals mainOriginals = new(db);
        internal IEstimateDraftOriginalsV2 MainDirectory => mainOriginals;

        internal Task<EstimateMainRequestOriginalV2> PublishMain(Guid tenant) => mainOriginals.Seed(tenant, null);

        public async Task Publish(Guid usageId, long revision, EstimateDraftUsageOriginalV2 usage)
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS public."Wp0408SimulatedMaterialUse" (
                  tenant_id uuid, id uuid, revision bigint, body text, PRIMARY KEY(tenant_id,id,revision))
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."Wp0408SimulatedMaterialUse" VALUES
                  ({db.CurrentTenantId},{usageId},{revision},{JsonSerializer.Serialize(usage, CommercialCanonicalV1.Json)})
                """);
        }

        public async Task<EstimateSourceCandidateV2> EngineeringSource(OperationsAccessV1 access, EstimateFullDraftV2 draft,
            string kind, Guid id, string? version, bool current, CancellationToken ct)
        {
            if (!access.OwnsContext(db) || kind != "USAGE") throw new OrderPriceCorrectionException("NOT_FOUND", 404);
            var row = await db.Database.SqlQuery<SimulationRow>($"""
                SELECT revision AS "Revision",body AS "Body" FROM public."Wp0408SimulatedMaterialUse"
                WHERE tenant_id={db.CurrentTenantId} AND id={id} AND ({current} OR revision::text={version})
                ORDER BY revision DESC LIMIT 1
                """).SingleOrDefaultAsync(ct) ?? throw new OrderPriceCorrectionException("NOT_FOUND", 404);
            if (current && version is not null && row.Revision.ToString() != version)
                throw new OrderPriceCorrectionException("EST_SOURCE_STALE", 412);
            using var parsed = JsonDocument.Parse(row.Body);
            var value = parsed.RootElement.Clone();
            return new(Guid.NewGuid(), kind, new("SIMULATED.WP04-08.USAGE", id.ToString("D"), row.Revision.ToString(),
                CommercialCanonicalV1.Digest("SIMULATED-USAGE", value), kind), value, null);
        }

        public async Task<EstimateCalculationGuardV2[]> GuardCalculation(OperationsAccessV1 access, EstimateFullDraftV2 draft,
            EstimateDraftBindingV2? binding, EstimatePriceSourceRefV2 source, string inputDigest, CancellationToken ct)
        {
            Assert.NotNull(db.Database.CurrentTransaction);
            Assert.True(access.HoldsWriteFence && access.OwnsContext(db));
            if (binding is null)
            {
                await db.Database.ExecuteSqlRawAsync("LOCK TABLE public.wp0407_simulated_main_request IN SHARE MODE", ct);
                var request = await MainRequest(access, draft.LegalEntityKey, draft.BaseCd,
                    Guid.Parse(source.Id), source.Version, true, ct);
                Assert.Equal(source, request.Reference);
                return [new(null, source, "MAIN", source.Version, null,
                    CommercialCanonicalV1.Digest("SIMULATED-MAIN-GUARD", new { request, inputDigest }))];
            }
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE public.\"Wp0408SimulatedMaterialUse\" IN SHARE MODE", ct);
            var current = await EngineeringSource(access, draft, "USAGE", Guid.Parse(source.Id), source.Version, true, ct);
            Assert.Equal(source, current.Reference);
            var bom = current.Value.Deserialize<EstimateDraftUsageOriginalV2>(CommercialCanonicalV1.Json)!.Bom!;
            return [Receipt("PRIMARY", source), Receipt("BOM", bom)];

            EstimateCalculationGuardV2 Receipt(string role, EstimatePriceSourceRefV2 member) =>
                new(binding!.Reference, member, role, member.Version, null,
                    CommercialCanonicalV1.Digest("SIMULATED-GUARD", new { role, member, inputDigest }));
        }

        public Task<EstimateMainRequestOriginalV2> MainRequest(OperationsAccessV1 access, string legalEntity, string baseCd,
            Guid id, string? version, bool current, CancellationToken ct) => mainOriginals.MainRequest(access, legalEntity, baseCd, id, version, current, ct);

        public Task<EstimateFullDraftV2> SealedVersion(OperationsAccessV1 access, EstimateFullDraftV2 head,
            EstimateSealedVersionRefV2 version, CancellationToken ct) => throw new OrderPriceCorrectionException("NOT_FOUND", 404);

        private sealed record SimulationRow(long Revision, string Body);
    }
}
