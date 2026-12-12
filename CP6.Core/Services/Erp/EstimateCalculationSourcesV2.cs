using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;

namespace CP6.Core.Services.Erp;

// 只有原件 Owner 能取得用量或 Main 受理的当前写者保护。实现必须在所给原生事务内持守全部原件成员。
internal interface IEstimateCalculationSourcesV2 : IEstimateDraftOriginalsV2
{
    Task<EstimateCalculationGuardV2[]> GuardCalculation(OperationsAccessV1 access, EstimateFullDraftV2 draft,
        EstimateDraftBindingV2? binding, EstimatePriceSourceRefV2 source, string inputDigest, CancellationToken ct);
}

public sealed partial class EstimateSheetPriceOwnerV2
{
    private async Task<List<EstimateCalculationGuardV2>> GuardCalculationSources(OperationsAccessV1 access,
        EstimateCalculationInputV2 input, CancellationToken ct)
    {
        var draft = input.Draft;
        var guards = new List<EstimateCalculationGuardV2>();
        var paper = input.Bindings.Where(x => x.Kind == "PAPER_PRICE").Select(binding =>
        {
            var lines = draft.Body.CostLines.Where(x => x.Rate == binding.Reference).ToArray();
            var coverage = binding.PaperCoverageEvidence ?? throw Invalid("PAPER_PRICE_COVERAGE_UNPROVEN");
            var material = draft.Body.Materials.SingleOrDefault(x => x.MaterialId == coverage.Criteria.Material?.MaterialId)
                ?? throw Invalid("EST_PRICE_COVERAGE_INCOMPLETE");
            var reconstructed = EstimateCalculationInputV2.Coverage(draft.Body, material)!;
            if (lines.Length == 0 || lines.Any(x => x.MaterialId != material.MaterialId) ||
                coverage.Criteria.Material!.Identity != material.Identity || coverage.Criteria.Material.Position != material.Position ||
                coverage.Criteria.Material.UsageBinding != lines[0].Usage || !SheetPriceProfileCatalogV1.Digest(binding.OwnerWatermark) ||
                coverage.Criteria.BasisDate != draft.Body.BasisDate || coverage.Criteria.ProductType != draft.Body.ProductType ||
                coverage.Criteria.PaperComposition != draft.Body.Paper?.Composition ||
                coverage.DependencyRoles.Currency != draft.Body.Currency || coverage.DependencyRoles.OutputUnit != draft.Body.OutputUnit)
                throw Invalid("RATE_SELECTOR_STALE");
            var priceDraft = ToCoverage(draft);
            if (coverage.Criteria.CustomerBpId != priceDraft.Customer?.Id ||
                coverage.Criteria.ProductReference != (draft.Body.Product is null ? null : input.Resolve(draft.Body.Product, "PRODUCT").Source))
                throw Invalid("RATE_SELECTOR_STALE");
            var dependencies = binding.Roles?.Members().Select(reference =>
            {
                var original = input.ByBinding[reference.BindingId];
                return new EstimatePriceDependencyV2(reference, original.Source ?? throw Invalid("INPUT_INCOMPLETE"));
            }).ToArray() ?? throw Invalid("EST_RATE_DEPENDENCIES_REQUIRED");
            var lookup = ValidateLookup(new(draft.LegalEntityKey, draft.BaseCd, draft.EstimateId,
                coverage.Criteria, coverage.DependencyRoles, dependencies));
            if (priceDraft.Materials.SingleOrDefault(x => x.MaterialId == material.MaterialId) is not { } savedMaterial ||
                !MatchesDraftLine(priceDraft, savedMaterial, lookup))
                throw Invalid("RATE_SELECTOR_STALE");
            return (binding, lookup, reconstructed);
        }).ToArray();
        guards.AddRange(await prices.GuardCalculationPrices(access, paper, input.Head.InputDigest, ct));

        var sources = input.Bindings.Where(x => x.Source is not null && x.Kind != "PAPER_PRICE")
            .Select(x => (Binding: (EstimateDraftBindingV2?)x, Source: x.Source!)).ToList();
        if (draft.MainSource is { } main) sources.Add((null, main.Reference));
        foreach (var (binding, source) in sources.OrderBy(x => x.Source.Owner, StringComparer.Ordinal)
            .ThenBy(x => x.Source.Id, StringComparer.Ordinal).ThenBy(x => x.Source.Version, StringComparer.Ordinal)
            .ThenBy(x => x.Binding?.Reference.BindingId))
        {
            if (binding is null || binding.Kind == "USAGE")
            {
                if (draftOriginals is not IEstimateCalculationSourcesV2 originalOwner)
                    throw Failure("OWNER_PARTICIPANT_UNPROVEN", 503);
                var receipts = await originalOwner.GuardCalculation(access, draft, binding, source, input.Head.InputDigest, ct);
                if (receipts.Length == 0 || !receipts.Any(x => x.Source == source) || receipts.Any(x =>
                    x.Binding != binding?.Reference || !Reference(x.Source) ||
                    !SheetPriceProfileCatalogV1.Code(x.ControlVersion, 128) || !SheetPriceProfileCatalogV1.Digest(x.EvidenceDigest)))
                    throw Failure("OWNER_PARTICIPANT_UNPROVEN", 503);
                if (binding is { Kind: "USAGE" })
                {
                    var usage = binding.Value.Deserialize<EstimateDraftUsageOriginalV2>(CommercialCanonicalV1.Json)
                        ?? throw Invalid("USAGE_MODEL_UNSUPPORTED");
                    if (!receipts.Any(x => x.Role == "BOM" && x.Source == usage.Bom) ||
                        usage.Route is { } route && !receipts.Any(x => x.Role == "ROUTE" && x.Source == route))
                        throw Failure("OWNER_PARTICIPANT_UNPROVEN", 503);
                }
                guards.AddRange(receipts);
            }
            if (binding is null) continue;
            if (binding.Knowledge != "MATCH" || !Guid.TryParse(source.Id, out var id)) throw Invalid("INPUT_INCOMPLETE");
            var query = new EstimateSourceQueryV2(binding.Kind, id, source.Version, null, null, binding.Roles);
            var current = await ReadSource(access, draft, query, true, binding, ct);
            if (current.Reference != source || CommercialCanonicalV1.Digest("EST-SOURCE-2", current.Value) !=
                CommercialCanonicalV1.Digest("EST-SOURCE-2", binding.Value) ||
                binding.OwnerWatermark is not null && current.OwnerWatermark != binding.OwnerWatermark)
                throw Failure("EST_SOURCE_STALE", 412);
            if (binding.Kind == "USAGE") continue;
            var control = current.OwnerWatermark ?? current.Reference.Version;
            guards.Add(new(binding.Reference, source, binding.Kind, control, null,
                CommercialCanonicalV1.Digest("EST-CALC-GUARD-2", new
                { binding.Reference, source, control, input.Head.InputDigest, draft.EstimateId, draft.DraftRevision })));
            if (binding.Kind is "ENGINEERING" or "ROUTE_STEP")
            {
                // 工程读取同时持有映射、经营产品和工程原件的 Owner 围栏。
                var technical = current.Value.Deserialize<EstimateDraftEngineeringOriginalV2>(CommercialCanonicalV1.Json)
                    ?? throw Failure("OWNER_PARTICIPANT_UNPROVEN", 503);
                var mapping = technical.Mapping;
                var product = technical.EngineeringProduct;
                var business = technical.BusinessProduct;
                guards.Add(TechnicalReceipt("ERP_MAPPING", new(mapping.Owner, mapping.Id.ToString("D"), mapping.Version, mapping.Digest, "ERP_MAPPING")));
                guards.Add(TechnicalReceipt("ENGINEERING_PRODUCT", new(product.Owner, product.Id.ToString("D"), product.Version, product.Digest, "ENGINEERING_PRODUCT")));
                guards.Add(TechnicalReceipt("PRODUCT", new(business.Owner, business.Id.ToString("D"), business.Version, business.Digest, "PRODUCT")));

                EstimateCalculationGuardV2 TechnicalReceipt(string role, EstimatePriceSourceRefV2 member) =>
                    new(binding.Reference, member, role, member.Version, null,
                        CommercialCanonicalV1.Digest("EST-CALC-TECHNICAL-GUARD-2",
                            new { binding.Reference, technical, member, role, input.Head.InputDigest }));
            }
        }
        return guards;
    }

    // 来源保护和草稿锁均已持有时才签发切点。IAM 共享门会更新自己的协调根，
    // 其余关系在本事务中有写入便关闭，防止把同事务新证据（含子事务）当作已提交。
    internal static async Task<string> CaptureCalculationCut(CP6.Core.EFDbContext.CP6Context context, CancellationToken ct)
    {
        var cut = await context.Database.SqlQueryRaw<string>("""
            SELECT pg_catalog.pg_current_snapshot()::text AS "Value"
            WHERE pg_catalog.current_setting('track_counts') = 'on'
              AND NOT EXISTS (
                SELECT FROM pg_catalog.pg_stat_xact_all_tables written
                WHERE written.relid <> 'cp6_platform_admin_guard_v1.root'::regclass
                  AND (written.n_tup_ins > 0 OR written.n_tup_upd > 0 OR written.n_tup_del > 0)
              )
            """).SingleOrDefaultAsync(ct);
        return cut ?? throw Failure("EST_CALCULATION_SOURCE_UNCOMMITTED", 409);
    }
}
