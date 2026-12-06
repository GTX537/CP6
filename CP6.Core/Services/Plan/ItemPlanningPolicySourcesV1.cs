using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plan.ItemPlanningPolicyRulesV1;

namespace CP6.Core.Services.Plan;

internal sealed class ItemPlanningPolicySourcesV1(CP6Context db, OperationsAccessV1 products,
    OperationalCatalogueEvidenceAdapter catalogue)
{
    private readonly UomProfileStoreV1 units = new(db);
    private readonly Dictionary<(ItemPlanningPolicyScopeV1 Scope, bool Current), Source> reads = new();
    private Guid? heldProduct;

    internal sealed record Source(string ItemCd, string? Unproven, int QuantityScale = 0);

    private async Task Prepare(Guid productId, CancellationToken ct)
    {
        if (heldProduct is { } held)
        {
            if (held != productId) throw Error(NotVisible, 404);
            return;
        }
        if (!await products.Products(includeDeleted: true).AnyAsync(row => row.Id == productId, ct))
            throw Error(NotVisible, 404);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '10s'", ct);
        var lockedId = await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM public."T_ProductMaster"
            WHERE "TenantId" = {db.CurrentTenantId} AND "Id" = {productId}
            FOR SHARE
            """).SingleOrDefaultAsync(ct);
        if (lockedId == Guid.Empty) throw Error(NotVisible, 404);
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        // 既有来源围栏持锁到事务结束。此路径没有可以释放该锁的保存点回滚。
        if (!EngineeringBaselineSourceFenceV1.Active(db)) throw Error("PLAN_POLICY_SOURCES_UNAVAILABLE", 503);
        await units.Fence(false, ct);
        heldProduct = productId;
    }

    internal async Task<ItemPlanningPolicyBasisV1[]> Choices(Guid productId, string version, CancellationToken ct)
    {
        await Prepare(productId, ct);
        var product = await CommercialProductIdentityReader.ReadOwnedAsync(db, products, productId,
            EngineeringProductValuesV1.Revision(version), ct);
        if (!product.IsCurrent || product.Source.GetProperty("isDeleted").GetBoolean()) return [];
        CommercialProductUnitVersionV1 unit;
        try { unit = await CommercialProductUnitOwnerV1.ReadUnderUnitFenceAsync(db, products, units, product, null, ct); }
        catch (OrderPriceCorrectionException error) when (error.Status is 404 or 412 or 422) { return []; }
        var uom = await products.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        if ((await catalogue.ReadConversionOwnedAsync(uom, new(unit.ProfileRef, unit.ProfileRef), ct)).Evidence == null) return [];
        var (identities, _, _) = await EngineeringProductMappingService.ReadProductFactsAsync(db, products, product.Reference, ct);
        var sites = await products.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
        var choices = new List<ItemPlanningPolicyBasisV1>();
        foreach (var identity in identities)
        {
            var mapping = await EngineeringProductMappingService.ReadProductMappingAsync(db, products, identity.MappingRef, product.Reference, ct);
            if (!mapping.CanAdoptIdentitySite || mapping.ConfirmedTechnicalScope is not { } technical) continue;
            var site = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, sites, identity.SiteRef.Id, ct);
            if (!site.Enabled || site.Reference != identity.SiteRef) continue;
            choices.Add(new(product.ProductCode, site.Code, unit.UnitCode, new(product.Reference, site.Reference,
                mapping.Reference, technical.RevisionRef, technical.ConfigurationRef, unit.ProfileRef, unit.Version,
                unit.Digest, identity.Purpose, "", "")));
        }
        return choices.ToArray();
    }

    internal async Task<Source> Read(ItemPlanningPolicyScopeV1 scope, bool current, CancellationToken ct)
    {
        var key = (scope, current);
        if (reads.TryGetValue(key, out var previouslyRead)) return previouslyRead;
        var source = await ReadOriginals(scope, current, ct);
        reads.Add(key, source);
        return source;
    }

    private async Task<Source> ReadOriginals(ItemPlanningPolicyScopeV1 scope, bool current, CancellationToken ct)
    {
        try
        {
            // 先核每类原件的普通读取资格，再解释准确范围内的缺项和过期。
            var sites = await products.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
            var uom = await products.SourceAsync(OperationsOwnerV1.UomProfile, ct);
            var engineering = await products.SourceAsync(OperationsOwnerV1.EngineeringRevision, ct);
            sites.RequirePhysicalSiteSourceAccess(db);
            await engineering.RequireEngineeringRevision(scope.Revision.Id, ct);
            await uom.RequireUomProfile(scope.Unit.Id, ct);
            await Prepare(scope.Product.Id, ct);

            var product = await CommercialProductIdentityReader.ReadOwnedAsync(db, products, scope.Product.Id,
                EngineeringProductValuesV1.Revision(scope.Product.Version), ct);
            if (product.Reference != scope.Product) throw Error(NotVisible, 404);

            var mapping = await EngineeringProductMappingService.ReadProductMappingAsync(db, products, scope.Mapping, scope.Product, ct);
            if (mapping.ConfirmedIdentitySite is not { } identity || identity.SiteRef != scope.Site || identity.Purpose != scope.Purpose
                || mapping.ConfirmedTechnicalScope is not { } technical
                || technical.RevisionRef != scope.Revision || technical.ConfigurationRef != scope.Configuration)
                throw Error(NotVisible, 404);

            var site = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, sites, scope.Site.Id, ct,
                EngineeringProductValuesV1.Revision(scope.Site.Version));
            if (site.Reference != scope.Site) throw Error(NotVisible, 404);

            CommercialProductUnitVersionV1 binding;
            try
            {
                binding = await CommercialProductUnitOwnerV1.ReadUnderUnitFenceAsync(db, products, units, product,
                    UomProfileValuesV1.Revision(scope.UnitBindingVersion), ct);
            }
            catch (OrderPriceCorrectionException error) when (error.Status == 404 && current)
            {
                return new(product.ProductCode, "PLAN_POLICY_UNIT_UNKNOWN");
            }
            if (binding.ProfileRef != scope.Unit || binding.Version != scope.UnitBindingVersion || binding.Digest != scope.UnitBindingDigest)
                return current ? new(product.ProductCode, "PLAN_POLICY_UNIT_UNKNOWN") : throw Error(NotVisible, 404);

            var unit = await catalogue.ReadConversionOwnedAsync(uom, new(scope.Unit, scope.Unit, RequireCurrent: current), ct);
            if (unit.Evidence?.From.Profile.QuantityScale is not int scale || scale < 0 || current && !binding.CurrentApplicable)
                return current ? new(product.ProductCode, "PLAN_POLICY_UNIT_UNKNOWN") : throw Error(NotVisible, 404);

            if (current && (!mapping.CanAdoptIdentitySite || mapping.TechnicalApplicability != "CONFIRMED"
                    || !site.Enabled || !product.IsCurrent || product.Source.GetProperty("isDeleted").GetBoolean()))
                return new(product.ProductCode, "PLAN_POLICY_SOURCE_CHANGED");
            return new(product.ProductCode, null, scale);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw Error(NotVisible, 404);
        }
    }
}
