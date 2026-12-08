using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringBomOwnerV1
{
    private async Task MaterialUnit(OperationsAccessV1 root, UomProfileRefV1 reference, CancellationToken ct, EngineeringSourceCutV1? cut = null)
    {
        var access = await root.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        var store = new UomProfileStoreV1(db, cut);
        await store.Fence(false, ct);
        await access.RequireUomProfile(reference.Id, ct);
        access.AtCommit(t => access.RequireUomProfile(reference.Id, t));
        var unit = await store.Read(reference.Id, Revision(reference.Version), ct);
        if (unit.Reference != reference) throw Error("BOM_UNIT_REFERENCE_CHANGED", 412);
    }

    private async Task<BomMaterialQuantityV1> ConvertMaterial(OperationsAccessV1 root, EngineeringSourceRefV1 item,
        UomProfileRefV1 unit, string quantity, string? loss, CancellationToken ct, EngineeringSourceCutV1? cut = null)
    {
        if (item.Owner != BusinessOwner) throw Error("BOM_BUSINESS_MATERIAL_REQUIRED", 422);
        var products = await root.SourceAsync(OperationsOwnerV1.Product, ct);
        var binding = await CommercialProductUnitOwnerV1.ReadOwnedAsync(db, products, item.Id, null, ct, cut);
        if (!binding.CurrentApplicable || item.Version != binding.ProductVersion || item.Digest != binding.ProductDigest)
            throw Error("BOM_MATERIAL_BINDING_CHANGED", 412);
        var units = await root.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        var conversion = catalogue == null ? null : (await catalogue.ReadConversionOwnedAsync(units,
            new(unit, binding.ProfileRef, quantity), ct, cut)).Evidence;
        if (conversion?.ConvertedQuantity == null) throw Error("BOM_CONVERSION_UNKNOWN", 422);
        var from = conversion.From.Profile;
        var to = conversion.To.Profile;
        return new(item, binding.Version, binding.Digest, OperationalCatalogueEvidenceAdapter.NativeSource, unit, binding.ProfileRef, conversion.Base.Reference,
            from.DimensionKey, from.Numerator, from.Denominator, to.Numerator, to.Denominator,
            quantity, conversion.ConvertedQuantity, loss, loss == null ? null : UomProfileValuesV1.ConvertExact(loss, from, to));
    }

    private async Task<BomApprovedOccurrenceV1[]> MaterialEvidence(OperationsAccessV1 root, EngineeringBomSnapshotV1 bom, CancellationToken ct,
        EngineeringSourceCutV1? cut = null)
    {
        var body = bom.Body;
        var scope = body.MaterialScope ?? throw Error("BOM_MATERIAL_SCOPE_REQUIRED", 422);
        await EngineeringProductMappingService.HoldLegacyUsageAsync(db, root, scope.Mapping, body.ProductRef,
            body.SiteRef, body.RevisionOrigin, "BOM_MATERIAL_MAPPING_MISMATCH", ct, cut: cut);
        await new ConfigurationRuleOwnerV1(db, owner).Source(root, scope.Rule, body.ProductRef, true, ct, cut);
        if (!bom.MaterialConfigurationQualified)
            throw Error("BOM_CONFIGURATION_NOT_QUALIFIED", 422);

        // 这里只裁决经营材料清单。原工程冻结、制造映射和工艺资格分别由各 Owner 决定。
        var findings = await Sources(root, body, true, ct, requireCurrentParent: false, cut: cut);
        if (findings.Any(f => f.Split(':', 2)[0] is not ("QUANTITY_APPLICATION_REVIEW_REQUIRED" or "ITEM_TECHNICAL_REVISION_REQUIRED"
            or "SUBSTITUTION_APPROVAL_REQUIRED" or "MANUFACTURING_MAPPING_REVIEW_REQUIRED"
            or "ROUTING_REVIEW_AND_FREEZE_REQUIRED"))) throw Error("BOM_MATERIAL_INPUT_INCOMPLETE", 422);
        if (bom.Legacy != null && !bom.Legacy.Rows.Select(row => row.GetProperty("Id").GetGuid()).ToHashSet()
            .SetEquals(body.Occurrences.Where(row => row.LegacyRowId.HasValue).Select(row => row.LegacyRowId!.Value)))
            throw Error("BOM_LEGACY_COVERAGE_INCOMPLETE", 422);
        var result = new List<BomApprovedOccurrenceV1>();
        var byId = body.Occurrences.ToDictionary(x => x.OccurrenceId);
        var conversions = new Dictionary<(EngineeringSourceRefV1, UomProfileRefV1, string, string?), BomMaterialQuantityV1>();
        async Task<BomMaterialQuantityV1> ConvertOnce(EngineeringSourceRefV1 item, UomProfileRefV1 unit, string quantity, string? loss)
        {
            var key = (item, unit, quantity, loss);
            if (!conversions.TryGetValue(key, out var value))
                conversions[key] = value = await ConvertMaterial(root, item, unit, quantity, loss, ct, cut);
            return value;
        }
        foreach (var row in body.Occurrences)
        {
            if (row.ItemRef == null || row.UnitRef == null || row.Quantity == null
                || row.SubstitutionRequirement != "" && row.Provided == null)
                throw Error("BOM_MATERIAL_INPUT_INCOMPLETE", 422);
            var ancestors = new HashSet<Guid> { scope.BusinessProduct.Id };
            for (var parent = row.ParentOccurrenceId; parent.HasValue; parent = byId[parent.Value].ParentOccurrenceId)
            {
                var ancestor = byId[parent.Value];
                ancestors.Add(ancestor.ItemRef!.Id);
                foreach (var member in ancestor.Provided ?? []) ancestors.Add(member.Item.Id);
            }
            if (ancestors.Contains(row.ItemRef.Id) || row.Provided?.Any(p => ancestors.Contains(p.Item.Id)) == true)
                throw Error("BOM_MATERIAL_CYCLE", 422);
            var required = await ConvertOnce(row.ItemRef, row.UnitRef, row.Quantity, row.Loss);
            var provided = new List<BomMaterialQuantityV1>();
            foreach (var member in row.Provided ?? [])
                provided.Add(await ConvertOnce(member.Item, member.Unit, member.Quantity, member.Loss));
            result.Add(new(row.OccurrenceId, required, row.Provided == null ? [required] : provided.ToArray()));
        }
        return result.ToArray();
    }

    private async Task AuthorizeApproval(OperationsAccessV1 root, EngineeringBomStoreV1 boms, BomMaterialApprovalV1 approval, CancellationToken ct,
        EngineeringSourceCutV1? cut = null)
    {
        var products = await root.SourceAsync(OperationsOwnerV1.Product, ct);
        foreach (var replaced in approval.Replaces)
        {
            var original = await boms.Read(replaced.Id, Revision(replaced.Version), ct);
            if (original.Reference != replaced) throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503);
            await Observe(root, original, ct, cut);
        }
        var materials = approval.Occurrences.SelectMany(row => row.EffectiveMaterials.Prepend(row.Required)).Distinct().ToArray();
        foreach (var material in materials.DistinctBy(x => (x.Item, x.BindingVersion)))
        {
            var binding = await CommercialProductUnitOwnerV1.ReadOwnedAsync(db, products, material.Item.Id,
                Revision(material.BindingVersion), ct, cut);
            if (binding.Digest != material.BindingDigest || binding.ProductDigest != material.Item.Digest
                || binding.ProductVersion != material.Item.Version || binding.ProfileRef != material.To)
                throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503);
        }
        foreach (var unit in materials.SelectMany(x => new[] { x.From, x.To, x.Base }).Distinct())
            await MaterialUnit(root, unit, ct, cut);
    }
}
