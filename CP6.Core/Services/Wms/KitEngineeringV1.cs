using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Wms.KitCompositionV1;

namespace CP6.Core.Services.Wms;

public sealed partial class InventoryIdentityOwnerV1
{
    // 历史披露只核原版本和今天的读取资格，不要求该版本仍可用于新订单。
    internal async Task RequireKitOriginal(OperationsAccessV1 a, InventoryIdentityRefV1 reference, CancellationToken ct)
    {
        _ = Authority;
        await Exact(a, await Store(a, false, ct), reference, "PRODUCT", false, ct);
    }
}

internal sealed class KitEngineeringV1(CP6Context db, EngineeringBaselineOwnerV1 baselines,
    InventoryIdentityOwnerV1 inventory, ConfigurationSubstitutionService substitutions) : IKitEngineeringV1
{
    private static EngineeringSourceRefV1 Ref(EngineeringRevisionRefV1 r) => new(r.Owner, r.Id, r.Version, r.Digest);
    private static EngineeringSourceRefV1 Ref(EngineeringProductRefV1 r) => new(r.Owner, r.Id, r.Version, r.Digest);
    private static T Decode<T>(string json) where T : class =>
        JsonSerializer.Deserialize<T>(json, EngineeringProductStoreV1.Json) ?? throw Fail("KIT_ORIGINAL_UNAVAILABLE", 503);

    public async Task DiscloseOption(OperationsAccessV1 reader, InventoryIdentityRefV1 reference, CancellationToken ct) =>
        _ = await inventory.CatalogueSource(reader, reference, ct);

    internal async Task<KitResolutionV1> Choice(OperationsAccessV1 reader, SubstitutionResolveV1 query, CancellationToken ct)
    {
        var cut = new EngineeringSourceCutV1(db, await new ConfigurationSubstitutionStoreV1(db).Snapshot(ct));
        await substitutions.AdoptResolution(reader, cut, query.OperationId, query.Configuration, query.Required,
            query.Site, query.Options, query.RequiredQuantity, ct);
        return new(query.Required.OccurrenceId, query.OperationId);
    }

    public async Task Disclose(OperationsAccessV1 reader, KitRecipeV1 recipe, CancellationToken ct)
    {
        var original = await baselines.Source(reader, recipe.Baseline, false, ct);
        if (original.Original.Manifest.Digest != recipe.ManifestDigest || original.OutputBinding?.BodyDigest != recipe.BindingDigest)
            throw Hidden();
        foreach (var item in recipe.Inputs.Select(x => x.Item).Prepend(recipe.Output.Item))
            await inventory.RequireKitOriginal(reader, item.Catalogue, ct);
        foreach (var line in recipe.Inputs.Where(x => x.Resolution != null))
        {
            var rule = original.Original.Revision.Draft.Configuration?.Input.RuleRef ?? throw Hidden();
            var a = await reader.SourceAsync(OperationsOwnerV1.ConfigurationRule, ct);
            await a.RequireConfigurationRule(rule.Id, ct);
        }
    }

    private Task<KitUnitV1> Unit(OperationsAccessV1 reader, UomProfileRefV1 reference, CancellationToken ct) =>
        ReadUnit(db, reader, reference, true, ct);

    internal static async Task<KitUnitV1> ReadUnit(CP6Context context, OperationsAccessV1 reader,
        UomProfileRefV1 reference, bool current, CancellationToken ct)
    {
        var units = new UomProfileStoreV1(context);
        await units.Fence(false, ct);
        var access = await reader.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        await access.RequireUomProfile(reference.Id, ct);
        access.AtCommit(last => access.RequireUomProfile(reference.Id, last));
        var exact = current ? await UomProfileOwnerV1.CurrentExact(access, units, reference, ct)
            : await units.Read(reference.Id, UomProfileValuesV1.Revision(reference.Version), ct);
        if (exact.Reference != reference) throw Hidden();
        return new(exact.Reference, exact.Profile);
    }

    public async Task<KitRecipeV1> Current(OperationsAccessV1 reader, KitDefinitionV1 selection, CancellationToken ct)
    {
        if (!baselines.Owns(db) || !inventory.Owns(db)) throw Fail("KIT_PROVIDER_UNAVAILABLE", 503);
        var baseline = await baselines.Source(reader, selection.Baseline, true, ct);
        var frozen = baseline.Original;
        var check = frozen.Check;
        if (frozen.Review.Receipt.Application != "APPLIED" || check.State != "PASS" || baseline.State != "FROZEN" ||
            frozen.OutputRelations is not { } relationRef || baseline.OutputBinding is not { } binding ||
            check.PolicyBody?.EngineeringChecks?.Manufacturing != "INTERNAL" || check.Command.Operations is not { Length: > 0 } uses)
            throw Fail("KIT_ENGINEERING_UNPROVEN");
        string Pin(EngineeringSourceRefV1 reference, string schema) =>
            check.Sources.FirstOrDefault(p => p.Reference == reference && p.NativeSchema == schema)?.OriginalJson
            ?? throw Fail("KIT_ENGINEERING_UNPROVEN");
        using var pinned = JsonDocument.Parse(Pin(relationRef, "Main.Plm.EngineeringOutputRelationsSource/1"));
        var relation = Decode<OutputRelationsOriginalV1>(pinned.RootElement.GetProperty("versionOriginalJson").GetString()!);
        var manufacturing = Decode<EngineeringManufacturingStoredV1>(relation.ManufacturingOriginal).Body;
        var bom = Decode<EngineeringBomStoredV1>(Pin(manufacturing.MbomRef, "cp6_engineering_bom_v1")).Body;
        var route = Decode<EngineeringRoutingStoredV1>(Pin(manufacturing.RoutingRef, "cp6_engineering_routing_v1")).Body;
        var configuration = frozen.Command.Configuration;
        var site = manufacturing.SiteRef ?? throw Fail("KIT_SITE_REQUIRED");
        if (bom.Kind != "MBOM" || bom.SiteRef != site || route.SiteRef != site || bom.RoutingRef != manufacturing.RoutingRef ||
            bom.ProductRef != manufacturing.ProductRef || manufacturing.ConfigurationRef != configuration ||
            manufacturing.ProductRef != frozen.Revision.Draft.ProductRef || manufacturing.Outputs is not [var output] ||
            output is not { Role: "PRIMARY", QuantityKind: "FIXED_RATIO", Quantity: not null, Denominator: not null,
                UnitRef: not null, DenominatorUnitRef: not null, GeneratingOperationOccurrenceId: not null } ||
            output.ConfigurationRef != configuration || output.ProductRef != manufacturing.ProductRef ||
            output.FromOutputOccurrenceIds.Length != 0 || relation.Body.Outputs is not [var proof] ||
            proof.OccurrenceId != output.OutputOccurrenceId || relation.Wire.BodyDigest != binding.RelationBodyDigest)
            throw Fail("KIT_OUTPUT_UNPROVEN");

        var steps = route.Operations.Where(x => x.Applicability == "APPLIES").Select(x => x.OccurrenceId).ToHashSet();
        if (!steps.Contains(output.GeneratingOperationOccurrenceId.Value) ||
            steps.Any(id => uses.Count(u => u.OccurrenceId == id && u.Routing == manufacturing.RoutingRef) != 1))
            throw Fail("KIT_OPERATION_UNPROVEN");
        var products = new EngineeringProductStoreV1(db);
        await products.Fence(false, ct);
        var engineering = await reader.SourceAsync(OperationsOwnerV1.EngineeringProduct, ct);
        var choices = new Dictionary<EngineeringSourceRefV1, (InventoryProductCatalogueV1 Catalogue, EngineeringMappingVersionV1 Mapping)>();
        foreach (var selected in selection.Components.Prepend(selection.Product))
        {
            var catalogue = await inventory.CatalogueSource(reader, selected, ct);
            var mapping = catalogue.Sources.Single(x => x.Path == "mapping").Reference;
            var verified = await EngineeringProductMappingService.CurrentExact(engineering, products,
                new(mapping.Owner, mapping.Id, mapping.Version, mapping.Digest), ct);
            if (!verified.CanAdoptIdentitySite || verified.ConfirmedIdentitySite?.SiteRef != site ||
                verified.Candidate.BusinessRef != catalogue.Option.ProductRef ||
                verified.ConfirmedTechnicalScope is { } scope && scope.ConfigurationRef != configuration ||
                !choices.TryAdd(Ref(verified.Candidate.EngineeringRef), (catalogue, verified)))
                throw Fail("KIT_MAPPING_UNPROVEN");
        }

        async Task<KitItemV1> Material(EngineeringSourceRefV1 source, EngineeringSourceRefV1 spec, EngineeringMappingRefV1? mapping)
        {
            if (!choices.Remove(source, out var pair) || mapping != null && mapping != pair.Mapping.Reference)
                throw Fail("KIT_MAPPING_UNPROVEN");
            var option = pair.Catalogue.Option;
            var product = await EngineeringProductOwnerV1.CurrentExact(engineering, products, pair.Mapping.Candidate.EngineeringRef, ct);
            var b = pair.Catalogue.Sources.Single(x => x.Path == "baseUom").Reference;
            var unit = await Unit(reader, new(b.Owner, b.Id, b.Version, b.Digest), ct);
            var tech = option.TechnicalIdentity;
            return new(source, spec, pair.Catalogue.CatalogueRef, pair.Mapping.Reference, product.Product.Category, option.Label,
                StockRef(option.ProductRef), new(tech.Kind, tech.RevisionRef == null ? null : StockRef(tech.RevisionRef),
                    tech.ApplicabilityRef == null ? null : StockRef(tech.ApplicabilityRef)),
                new(option.Owner.Kind, StockRef(option.Owner.Reference)), new(option.OriginPurposeRef.Id, option.OriginPurposeRef.Version),
                new(option.BaseUomRef.Id, option.BaseUomRef.Version), new(option.PrecisionPolicyRef.Id, option.PrecisionPolicyRef.Version), unit);
        }
        var kit = await Material(Ref(manufacturing.ProductRef), proof.Specification, null);
        if (kit.Catalogue != selection.Product || kit.Profile != check.PolicyBody.EngineeringChecks.ProductCategory)
            throw Fail("KIT_OUTPUT_UNPROVEN");
        var cut = new EngineeringSourceCutV1(db, await new ConfigurationSubstitutionStoreV1(db).Snapshot(ct));
        var selectedRules = selection.Substitutions.ToDictionary(x => x.OccurrenceId);
        var inputs = new List<KitIngredientV1>();
        foreach (var occurrence in bom.Occurrences.Where(x => x.Applicability == "APPLIES").OrderBy(x => x.SemanticOrder))
        {
            var id = occurrence.OccurrenceId;
            var input = relation.Body.Inputs.SingleOrDefault(x => x.OccurrenceId == id) ?? throw Fail("KIT_RELATION_INCOMPLETE");
            var operations = manufacturing.Mappings.Where(x => x.MbomOccurrenceIds.Contains(id))
                .SelectMany(x => x.OperationOccurrenceIds).Distinct().Order().ToArray();
            if (occurrence.ParentOccurrenceId != null || occurrence.ItemRef == null || occurrence.UnitRef == null ||
                occurrence.Quantity == null || occurrence.Loss != null && Number(occurrence.Loss, true) != 0 ||
                operations.Any(op => !steps.Contains(op)) || occurrence.RoutingOccurrenceId is { } op && !operations.Contains(op))
                throw Fail("KIT_COMPONENT_UNPROVEN");
            var required = occurrence.ItemRef;
            if (input.ItemMapping != null)
            {
                var current = await EngineeringProductMappingService.CurrentExact(engineering, products, input.ItemMapping, ct);
                if (current.Candidate.BusinessRef != required || current.Candidate.SiteRef != site) throw Fail("KIT_MAPPING_UNPROVEN");
                required = Ref(current.Candidate.EngineeringRef);
            }
            var material = required;
            var qty = occurrence.Quantity;
            var uom = occurrence.UnitRef;
            SubstitutionResolutionV1? resolution = null;
            if (selectedRules.Remove(id, out var selectionRule))
            {
                var config = frozen.Revision.Draft.Configuration?.Input;
                if (config?.RuleRef == null) throw Fail("KIT_SUBSTITUTION_REQUIRED");
                resolution = await substitutions.AdoptResolution(reader, cut, selectionRule.OperationId, config.RuleRef,
                    new(manufacturing.MbomRef, id, new(occurrence.ItemRef, uom)), site, config.Options, qty, ct);
                var chosen = resolution.Candidates.SingleOrDefault(x => x.RuleId == resolution.SelectedRuleId);
                if (chosen?.Consumption is not [var supply] || supply.LossPerUnitNumerator != "0")
                    throw Fail("KIT_SUBSTITUTION_UNPROVEN");
                material = supply.Material.Item;
                uom = supply.Material.Unit;
                qty = supply.Quantity;
            }
            else if (!string.IsNullOrEmpty(occurrence.SubstitutionRequirement)) throw Fail("KIT_SUBSTITUTION_REQUIRED");
            inputs.Add(new(id, await Material(material, input.Specification, resolution == null ? input.ItemMapping : null),
                qty, await Unit(reader, uom, ct), operations, required, resolution));
        }
        if (choices.Count != 0 || selectedRules.Count != 0 || inputs.Count != relation.Body.Inputs.Length)
            throw Fail("KIT_RELATION_INCOMPLETE");
        return new(frozen.TenantId, frozen.EnvironmentId, frozen.EvidenceMode, baseline.Reference, frozen.Manifest.Digest,
            Ref(frozen.Command.Revision), Ref(configuration), site, relationRef, binding.BodyDigest, relation.Body.Manufacturing,
            manufacturing.MbomRef, manufacturing.RoutingRef,
            new(output.OutputOccurrenceId, kit, output.Quantity, await Unit(reader, output.UnitRef, ct),
                output.GeneratingOperationOccurrenceId.Value, output.InputOccurrenceIds, output.Denominator,
                await Unit(reader, output.DenominatorUnitRef, ct), output.QuantityBasis), inputs.ToArray(), "PRODUCTION", "MANUFACTURE",
            uses.Where(x => x.Routing == manufacturing.RoutingRef && steps.Contains(x.OccurrenceId)).OrderBy(x => x.OccurrenceId).ToArray(),
            ReleaseUsePolicy.Required("PRODUCTION"));
    }
}
