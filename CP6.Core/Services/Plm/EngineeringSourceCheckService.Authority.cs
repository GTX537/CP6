using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;
using static CP6.Core.Services.Plm.EngineeringSourceCheckValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringSourceCheckService
{
    private static EngineeringCheckAuthorityV1 Witness(OperationsOwnerV1.Authority a) =>
        new(a.Resource, a.Action, Digest(new { a.Source.SubjectId, a.Source.SourcePermissionVersion,
            a.Source.RegistryVersion, a.Scope, a.OrganizationVersion }));

    private async Task<bool> CheckAuthor(OperationsAccessV1 reader, EngineeringCheckRunV1 saved,
        Evaluation current, CancellationToken ct)
    {
        async Task<bool> Matches(CancellationToken token, bool useObserved)
        {
            try
            {
                if (saved.Authorities == null)
                {
                    // 旧版只保存合计水位。用原主体复建相同来源集合，读取者权限仍独立判断。
                    var primary = await owner.CheckAuthorAuthorityAsync(OperationsOwnerV1.EngineeringRevision, "edit", saved.ActorId, token);
                    var original = new OperationsAccessV1(db, owner, primary);
                    foreach (var resource in current.Resources)
                        original.Authorities.Add(await owner.CheckAuthorAuthorityAsync(resource, "query", saved.ActorId, token));
                    return original.EngineeringAuthorityWatermark() == saved.AuthorityWatermark;
                }
                foreach (var witness in saved.Authorities)
                {
                    var authority = useObserved && reader.ActorId == saved.ActorId
                        ? reader.Authorities.LastOrDefault(a => a.Source.SubjectId == saved.ActorId
                            && a.Resource == witness.Resource && a.Action == witness.Action)
                        : null;
                    authority ??= await owner.CheckAuthorAuthorityAsync(witness.Resource, witness.Action, saved.ActorId, token);
                    if (Witness(authority) != witness) return false;
                }
                return true;
            }
            catch (OrderPriceCorrectionException e) when (e.Status == 403) { return false; }
            catch (CurrentPermissionUnavailableException) { return false; }
        }
        var matches = await Matches(ct, useObserved: true);
        if (matches) reader.AtCommit(async token =>
        {
            if (!await Matches(token, useObserved: false)) throw Error("AUTHORITY_CHANGED", 403);
        });
        return matches;
    }

    private static T Stored<T>(EngineeringSourcePinV1 pin) where T : class =>
        JsonSerializer.Deserialize<T>(pin.OriginalJson, EngineeringProductStoreV1.Json) ?? throw Error("ENGINEERING_CHECK_ORIGINAL_UNAVAILABLE", 503);

    private async Task AuthorizeHistoricalPins(OperationsAccessV1 reader, EngineeringCheckRunV1 saved, Observation current, CancellationToken ct)
    {
        // 来源中断可能提前终止嵌套遍历；只返回当前主体仍有权读取的历史原件。
        var observed = current.Sources.Select(pin => pin.Reference).ToHashSet();
        var missing = saved.Sources.Where(pin => !observed.Contains(pin.Reference)).DistinctBy(pin => pin.Reference).ToArray();
        if (missing.Length == 0) return;
        var authorizedAssociations = new HashSet<EngineeringSourceRefV1>();
        foreach (var binding in saved.Command.Operations?.SelectMany(op => op.Associations).Distinct() ?? [])
        {
            if (!missing.Any(pin => pin.Reference == binding.Association)) continue;
            var links = new ToolAssociationOwnerV1(db, owner);
            foreach (var reference in await links.AuthorizeCheckOriginal(reader, binding, ct)) authorizedAssociations.Add(reference);
        }
        var authorizedFiles = new HashSet<EngineeringSourceRefV1>();
        foreach (var document in saved.Sources.Where(pin => pin.NativeSchema == "cp6_controlled_document_v1").DistinctBy(pin => pin.Reference))
        {
            var original = JsonSerializer.Deserialize<ControlledDocumentStoredV1>(document.OriginalJson, EngineeringProductStoreV1.Json)
                ?? throw Error("ENGINEERING_CHECK_ORIGINAL_UNAVAILABLE", 503);
            if (!observed.Contains(document.Reference))
                await documents.AuthorizeCheckOriginal(reader, document.Reference, original.Body, ct);
            foreach (var member in original.Body.Contents)
                authorizedFiles.Add(new(member.File.Owner, member.File.Id, member.File.Version, member.File.Digest));
        }
        foreach (var pin in missing)
        {
            var reference = pin.Reference;
            if (authorizedAssociations.Contains(reference) || authorizedFiles.Contains(reference)) continue;
            switch (pin.NativeSchema)
            {
                case "cp6_configuration_rule_v1":
                    var rule = await reader.SourceAsync(OperationsOwnerV1.ConfigurationRule, ct);
                    await rule.RequireConfigurationRule(reference.Id, ct);
                    rule.AtCommit(t => rule.RequireConfigurationRule(reference.Id, t));
                    break;
                case "cp6_engineering_product_v1" when reference.Owner == EngineeringProductValuesV1.Owner:
                    var product = await reader.SourceAsync(OperationsOwnerV1.EngineeringProduct, ct);
                    await product.RequireEngineeringProduct(reference.Id, ct);
                    product.AtCommit(t => product.RequireEngineeringProduct(reference.Id, t));
                    break;
                case "cp6_engineering_routing_v1":
                    await new EngineeringRoutingOwnerV1(db, owner, quality).AuthorizeCheckOriginal(reader,
                        Stored<EngineeringRoutingStoredV1>(pin), ct);
                    break;
                case "cp6_engineering_bom_v1":
                    await new EngineeringBomOwnerV1(db, owner, quality).AuthorizeCheckOriginal(reader,
                        Stored<EngineeringBomStoredV1>(pin), ct);
                    break;
                case "cp6_product_identity_v1":
                    var business = await reader.SourceAsync(OperationsOwnerV1.Product, ct);
                    business.RequireProductSourceAccess(db);
                    async Task CheckBusiness(CancellationToken token)
                    {
                        if (!await business.Products(includeDeleted: true).AnyAsync(row => row.Id == reference.Id, token))
                            throw Error("OBJECT_FORBIDDEN", 403);
                    }
                    await CheckBusiness(ct);
                    business.AtCommit(CheckBusiness);
                    break;
                case "cp6_engineering_product_v1":
                    var mapping = Stored<EngineeringMappingStoredV1>(pin);
                    await EngineeringProductMappingService.ReadProductMappingAsync(db, await reader.SourceAsync(OperationsOwnerV1.Product, ct),
                        new(reference.Owner, reference.Id, reference.Version, reference.Digest), mapping.Candidate.BusinessRef
                            ?? throw Error("ENGINEERING_CHECK_ORIGINAL_UNAVAILABLE", 503), ct);
                    break;
                case "cp6_tool_specification_v1":
                    var spec = Stored<ToolSpecificationStoredV1>(pin);
                    await (await reader.SourceAsync(OperationsOwnerV1.ToolSpecification, ct)).RequireSpecificationTool(reference.Id, ct);
                    await AuthorizePlate(spec.Source.Id);
                    var engineering = await reader.SourceAsync(OperationsOwnerV1.EngineeringProduct, ct);
                    await engineering.RequireEngineeringProduct(spec.Requirements.ProductRef.Id, ct);
                    engineering.AtCommit(t => engineering.RequireEngineeringProduct(spec.Requirements.ProductRef.Id, t));
                    break;
                case "cp6_plate_mold_source_v1":
                    await AuthorizePlate(reference.Id);
                    break;
                case "cp6_resource_capability_v1":
                    await AuthorizeResource(Stored<ResourceCapabilityStoredV1>(pin).Kind, reference.Id);
                    break;
                case "cp6_resource_source_v1":
                    var source = saved.Sources.Where(p => p.NativeSchema == "cp6_engineering_routing_v1")
                        .SelectMany(p => Stored<EngineeringRoutingStoredV1>(p).Body.Operations)
                        .SelectMany(step => step.Resources).Distinct().Single(r => r.Id == reference.Id && r.Version == reference.Version
                            && r.Owner == reference.Owner && r.Digest == reference.Digest);
                    await AuthorizeResource(source.Kind, reference.Id);
                    break;
                case "cp6_quality_specification_v1":
                    await quality.AuthorizeCheckOriginal(reader, reference.Id, ct);
                    break;
                case "cp6_physical_site_identity_v1":
                    (await reader.SourceAsync(OperationsOwnerV1.PhysicalSite, ct)).RequirePhysicalSiteSourceAccess(db);
                    break;
                case "cp6_uom_time_v1":
                case "cp6_uom_profile_v1":
                    var unit = await reader.SourceAsync(OperationsOwnerV1.UomProfile, ct);
                    await unit.RequireUomProfile(reference.Id, ct);
                    unit.AtCommit(t => unit.RequireUomProfile(reference.Id, t));
                    break;
                case "cp6_controlled_document_v1":
                    break;
                default:
                    throw Error("ENGINEERING_CHECK_ORIGINAL_ACCESS_UNAVAILABLE", 503);
            }
        }
        async Task AuthorizePlate(Guid id)
        {
            var plate = await reader.SourceAsync(OperationsOwnerV1.PlateMold, ct);
            await plate.RequirePlateMoldSource(db, id, ct);
            plate.AtCommit(t => plate.RequirePlateMoldSource(db, id, t));
        }
        async Task AuthorizeResource(string kind, Guid id)
        {
            var resource = await reader.SourceAsync(ResourceSourceStoreV1.Resource(kind), ct);
            await resource.RequireResourceSource(db, kind, id, ct);
            resource.AtCommit(t => resource.RequireResourceSource(db, kind, id, t));
        }
        foreach (var witness in saved.Authorities ?? [])
            if (witness.Action == "query") await reader.SourceAsync(witness.Resource, ct);
    }
}
