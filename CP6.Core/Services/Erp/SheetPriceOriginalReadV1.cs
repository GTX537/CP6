using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pub;
using static CP6.Core.Services.Erp.SheetPricePublicationStoreV1;

namespace CP6.Core.Services.Erp;

internal sealed class SheetPriceOriginalReadV1(CP6Context db, BusinessPartnerWorkspaceV1 partners, FileContentOwnerV1 files)
{
    internal static OrderPriceCorrectionException Missing() => new("PRICE_ORIGINAL_NOT_FOUND", 404);

    internal static bool Hidden(OrderPriceCorrectionException error) => error.Status is 403 or 404 or 412;

    internal async Task RequireVersions(OperationsAccessV1 access, VersionRow[] versions, CancellationToken ct)
    {
        if (versions.Length == 0) throw Missing();
        foreach (var version in versions)
            await RequireVersion(access, version.Version, ct);
    }

    internal async Task RequireVersion(OperationsAccessV1 access, SheetPriceVersionV1 version, CancellationToken ct)
    {
        access.RequirePriceRead();
        var scope = version.FullKey.Scope;
        if (scope.TenantId != db.CurrentTenantId) throw Missing();
        await partners.ObservePriceBaseAsync(access, scope.LegalEntityKey, scope.BaseCd, ct);
        await partners.RequirePriceOriginalCustomerAsync(access, scope.LegalEntityKey, scope.BaseCd, version.Customer, ct);
        await RequireProfile(access, version.Profile, version.SourceMasterRefs, ct);
        if (version.File is { } file) await RequireFile(access, file, ct);
    }

    internal async Task RequireFile(OperationsAccessV1 access, SheetPriceFileSourceV1 file, CancellationToken ct)
    {
        var current = await files.ReadOwnedAsync(access, file.Reference.Id, ct);
        if (current.ContentRef != file.Reference || current.FileName != file.FileName) throw Missing();
    }

    internal async Task RequireProfile(OperationsAccessV1 access, SheetPriceProfileSnapshotV1 profile,
        SheetPriceSourceV1[] dependencies, CancellationToken ct)
    {
        var currency = await access.SourceAsync(OperationsOwnerV1.CurrencyPolicy, ct);
        var units = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        var products = await access.SourceAsync(OperationsOwnerV1.Product, ct);
        foreach (var reference in new[] { profile.Currency.CurrencySourceRef, profile.Currency.PolicySourceRef }.Distinct())
        {
            var exact = await CurrencyPolicyOwnerV1.ReadOwnedAsync(db, currency, reference.Id, CurrencyPolicyValuesV1.Revision(reference.Version), ct);
            if (exact.Reference != reference) throw Missing();
        }
        var unitRefs = dependencies.Where(source => source.Owner == UomProfileValuesV1.Owner)
            .Select(source => new UomProfileRefV1(source.Owner, Guid.Parse(source.Id), source.Version, source.Digest)).Distinct();
        foreach (var reference in unitRefs)
        {
            var exact = await UomProfileOwnerV1.ReadOwnedAsync(db, units, reference.Id, UomProfileValuesV1.Revision(reference.Version), ct);
            if (exact.Reference != reference) throw Missing();
        }
        foreach (var original in dependencies.Where(source => source.Owner == EngineeringProductValuesV1.BusinessOwner))
        {
            var exact = await CommercialProductIdentityReader.ReadOwnedAsync(db, products, Guid.Parse(original.Id),
                long.Parse(original.Version, CultureInfo.InvariantCulture), ct);
            if (exact.Reference.Digest != original.Digest) throw Missing();
        }
        foreach (var original in dependencies.Where(source => source.Owner == "Main.Erp.ProductUnit.v1"))
        {
            var exact = await CommercialProductUnitOwnerV1.ReadOwnedAsync(db, products, Guid.Parse(original.Id), UomProfileValuesV1.Revision(original.Version), ct);
            if (exact.Digest != original.Digest) throw Missing();
        }
    }
}
