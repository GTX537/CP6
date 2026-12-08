using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class ConfigurationSubstitutionService
{
    private sealed record RuleSources(EngineeringBomSnapshotV1 Required, EngineeringBomSnapshotV1 Basis,
        string? CustomerCode, bool SiteCurrent, bool MembersCurrent);

    private async Task<(ConfigurationRuleSnapshotV1 Configuration, EngineeringBomSnapshotV1 Bom, bool SiteCurrent,
        bool CustomerCurrent, bool MaterialsCurrent)> ObserveQuery(OperationsAccessV1 access, SubstitutionResolveV1 query,
        CancellationToken ct, EngineeringSourceCutV1? cut = null)
    {
        var configuration = await Configuration(access, query.Configuration, ct, cut);
        var bom = await boms.ObserveSubstitutionBom(access, query.Required.Bom, ct, cut);
        var site = await Site(access, query.Site, ct, cut);
        var customer = await Customer(access, query.Customer, ct, cut);
        var current = await boms.ObserveSubstitutionMember(access, query.Required.Material, ct, cut);
        foreach (var member in query.Available ?? [])
            current &= await boms.ObserveSubstitutionMember(access, member.Material, ct, cut);
        return (configuration, bom, site, customer is not null, current);
    }

    private async Task<RuleSources> ObserveRule(OperationsAccessV1 access, SubstitutionRuleV1 rule, CancellationToken ct,
        EngineeringSourceCutV1? cut = null)
    {
        var required = await boms.ObserveSubstitutionBom(access, rule.Required.Bom, ct, cut);
        var basis = rule.BasisBom == rule.Required.Bom ? required : await boms.ObserveSubstitutionBom(access, rule.BasisBom, ct, cut);
        var site = await Site(access, rule.Scope.Site, ct, cut);
        var customer = await Customer(access, rule.Scope.Customer, ct, cut);
        var members = await boms.ObserveSubstitutionMember(access, rule.Required.Material, ct, cut);
        foreach (var material in rule.Provided)
            members &= await boms.ObserveSubstitutionMember(access, material, ct, cut);
        if (await boms.ReadSubstitutionBasis(access, basis, rule, null, false, ct, cut) is null) throw Missing();
        return new(required, basis, customer, site, members);
    }

    private async Task<SubstitutionBasisV1?> Basis(OperationsAccessV1 access, ConfigurationRuleSnapshotV1 configuration,
        SubstitutionRuleV1 rule, RuleSources sources, DateTimeOffset? at, CancellationToken ct, EngineeringSourceCutV1? cut = null)
    {
        var required = sources.Required;
        var basis = sources.Basis;
        if (!sources.SiteCurrent || !sources.MembersCurrent || sources.CustomerCode is null ||
            required.Body.SiteRef != rule.Scope.Site || basis.Body.SiteRef != rule.Scope.Site ||
            required.Body.ProductRef != configuration.Body.ProductRef || basis.Body.ProductRef != required.Body.ProductRef ||
            basis.Body.RevisionOrigin != required.Body.RevisionOrigin || !HasDemand(required, rule.Required) ||
            basis.Body.MaterialScope is not { } approvedScope || approvedScope.Rule != configuration.Reference ||
            approvedScope.CustomerCode != sources.CustomerCode ||
            !EngineeringBomValuesV1.SameOptions(approvedScope.Options, rule.Scope.Options) ||
            EngineeringBomValuesV1.MaterialTime(rule.Scope.ValidFrom) < EngineeringBomValuesV1.MaterialTime(approvedScope.ValidFrom) ||
            EngineeringBomValuesV1.MaterialTime(rule.Scope.ValidTo) > EngineeringBomValuesV1.MaterialTime(approvedScope.ValidTo))
            return null;

        // WP05-09 的材料批准只覆盖获准制造范围。其他活动和取整策略需对应专业 Owner 原件。
        if (rule.Scope.Activity != "MANUFACTURE" || rule.Rounding != "EXACT") return null;
        var approved = await boms.ReadSubstitutionBasis(access, basis, rule, at, true, ct, cut);
        if (approved is null) return null;
        var uom = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        var demand = approved[0];
        var requiredConversion = (await units.ReadConversionOwnedAsync(uom, new(demand.From, demand.To, demand.Quantity), ct, cut)).Evidence;
        if (requiredConversion is null || requiredConversion.Base.Reference != demand.Base ||
            requiredConversion.ConvertedQuantity != demand.ConvertedQuantity) return null;
        var members = new List<SubstitutionMeasureV1>();
        foreach (var item in approved.Skip(1))
        {
            var conversion = (await units.ReadConversionOwnedAsync(uom, new(item.From, item.To, item.Quantity), ct, cut)).Evidence;
            if (conversion is null || conversion.Base.Reference != item.Base || conversion.ConvertedQuantity != item.ConvertedQuantity ||
                conversion.From.Profile.Numerator != item.FromNumerator || conversion.From.Profile.Denominator != item.FromDenominator ||
                conversion.To.Profile.Numerator != item.ToNumerator || conversion.To.Profile.Denominator != item.ToDenominator)
                return null;
            members.Add(new(new(item.Item, item.From), item.Quantity, item.Loss, item.To, item.Base,
                conversion.From.Profile, conversion.To.Profile));
        }
        return new(demand.Quantity, requiredConversion.From.Profile, members.ToArray());
    }

    private async Task<bool> Site(OperationsAccessV1 access, EngineeringSourceRefV1 site, CancellationToken ct, EngineeringSourceCutV1? cut)
    {
        var native = await access.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
        var exact = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, native, site.Id, ct, Revision(site.Version), cut: cut);
        if (exact.Reference != site) throw Missing();
        var current = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, native, site.Id, ct, cut: cut);
        return current.Reference == site && current.Enabled;
    }

    private async Task<string?> Customer(OperationsAccessV1 access, BusinessPartnerIdentityRefV1 customer, CancellationToken ct,
        EngineeringSourceCutV1? cut)
    {
        var native = await access.SourceAsync(OperationsOwnerV1.BusinessPartner, ct);
        var exact = await BusinessPartnerIdentityOwnerV1.ReadOwnedAsync(db, native, customer.Id, Revision(customer.Version), ct, cut: cut);
        if (exact.Reference != customer) throw Missing();
        return exact.IsCurrent && exact.SourcePresent && exact.Source.GetProperty("customerFlg").GetBoolean() &&
            !exact.Source.GetProperty("isDeleted").GetBoolean() ? exact.Source.GetProperty("bpCd").GetString() : null;
    }

    private static bool HasDemand(EngineeringBomSnapshotV1 bom, SubstitutionDemandV1 demand) =>
        bom.Body.Occurrences.Any(row => row.OccurrenceId == demand.OccurrenceId &&
            row.ItemRef == demand.Material.Item && row.UnitRef == demand.Material.Unit);
}
